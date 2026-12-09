using System;
using System.IO;
using System.Threading.Tasks;
using Colossal;
using Colossal.Core;
using Colossal.IO.AssetDatabase;
using Colossal.UI;
using Game;
using Game.Assets;
using Game.Rendering;
using Game.SceneFlow;
using Game.UI;
using Game.UI.Menu;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace SkylinesLink.Mod.Native
{
    /// <summary>One explicitly requested local save through the ordinary game queue.</summary>
    internal static class NativeCitySave
    {
        private const GraphicsFormat PreviewFormat = GraphicsFormat.R8G8B8A8_UNorm;

        internal static async Task<SaveOperationFinished> QueueAsync(UpdateSystem update, string operationId, LocalSaveTarget target,
            SaveCommitPort commit, Action<string>? report)
        {
            string name = target.Name;
            if (!MainThreadDispatcher.isMainThread)
                return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_REQUEST_INVALID");

            var manager = GameManager.instance;
            var world = update.World;
            SaveOverwriteProtection? protection = null;
            bool recoveryUnconfirmed = false;
            try
            {
                var receipt = await NativeSaveLoadQueue.RunAsync(SaveInQueueAsync, failed =>
                    new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted,
                        failed ? "SAVE_QUEUE_UNAVAILABLE" : "SAVE_QUEUE_BUSY")).ConfigureAwait(false);
                if (protection == null || !protection.HasRecovery || receipt.ReasonCode == "SAVE_OVERWRITE_RECOVERY_RETAINED") return receipt;
                if (receipt.Artifact != null || receipt.Submission != SubmissionKnowledge.Unknown &&
                    !recoveryUnconfirmed && protection.OriginalsMatch())
                {
                    if (protection.DropRecovery()) return receipt;
                    return WithReason(receipt, "SAVE_OVERWRITE_RECOVERY_CLEANUP_INCOMPLETE");
                }
                return WithReason(receipt, "SAVE_OVERWRITE_RECOVERY_RETAINED");
            }
            catch (Exception)
            {
                return new SaveOperationFinished(operationId, SubmissionKnowledge.Unknown,
                    protection?.HasRecovery == true ? "SAVE_OVERWRITE_RECOVERY_RETAINED" : "SAVE_EXECUTION_UNCONFIRMED");
            }
            finally { protection?.Dispose(); }

            async Task<SaveOperationFinished> SaveInQueueAsync()
            {
                ILocalAssetDatabase database;
                MenuUISystem? menu;
                SaveInfo info;
                AssetDataPath assetPath;
                string path;
                (AsyncReadDescriptor Descriptor, string DataId, string OuterId)? original = null;
                try
                {
                    if (!IsOriginalWorld())
                        return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_CONTEXT_CHANGED");
                    menu = world.GetExistingSystemManaged<MenuUISystem>();
                    database = AssetDatabase.user;
                    if (menu == null || database?.dataSource is not FileSystemDataSource files || files.isRemoteStorageSource)
                        return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_LOCAL_SOURCE_UNAVAILABLE");
                    assetPath = SaveHelpers.GetAssetDataPath<SaveGameMetadata>(database, name);
                    var localPath = LocalPackagePath(files, assetPath);
                    if (localPath == null || target.Previous == null &&
                        (database.Exists<PackageAsset>(assetPath, out _) || Occupied(localPath) || Occupied(localPath + ".cid")))
                        return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_TARGET_CONFLICT");
                    path = localPath;
                }
                catch (Exception) { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_PREPARATION_FAILED"); }

                var events = new SaveEvents(name);
                bool nativeReturn;
                ScreenCaptureHelper.AsyncRequest? preview = null;
                NativeArray<byte> pixels = default;
                try
                {
                    if (target.CapturePreview)
                    {
                        try { commit.RequirePreparationCurrent(); RequirePreviewDevice(); }
                        catch (OperationRejectedException error)
                        { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, error.Code); }
                        catch (OutOfMemoryException)
                        { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_PREVIEW_ALLOCATION_FAILED"); }
                        catch (Exception)
                        { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_PREVIEW_UNAVAILABLE"); }
                    }
                    if (target.Previous is LocalSaveVersion previous)
                    {
                        try
                        {
                            commit.RequirePreparationCurrent();
                            original = BindOverwrite(database, assetPath, path, previous);
                            if (original is not { } selected)
                                return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_TARGET_CONFLICT");
                            var recovery = new SaveOverwriteRecovery(selected.DataId, selected.OuterId,
                                selected.Descriptor.offset, selected.Descriptor.size);
                            protection = await Task.Run(() => SaveOverwriteProtection.OpenOriginal(operationId, path, previous, recovery,
                                commit.RequirePreparationCurrent));
                            if (!IsOriginalWorld())
                                return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_CONTEXT_CHANGED");
                            if (!await commit.RecordRecoveryAsync(recovery))
                                return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "COMMIT_NOT_CONFIRMED");
                            if (!IsOriginalWorld())
                                return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_CONTEXT_CHANGED");
                            await Task.Run(() =>
                            {
                                commit.RequirePreparationCurrent();
                                protection.CreateRecovery();
                            });
                            if (!IsOriginalWorld())
                                return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_CONTEXT_CHANGED");
                        }
                        catch (OperationRejectedException error)
                        { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, error.Code); }
                        catch (InvalidDataException)
                        { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_TARGET_CONFLICT"); }
                        catch (Exception)
                        { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_OVERWRITE_PROTECTION_UNAVAILABLE"); }
                    }
                    if (target.CapturePreview)
                    {
                        try
                        {
                            commit.RequirePreparationCurrent();
                            preview = await CapturePreviewAsync(world);
                            pixels = preview.result;
                            // Keep the pixels alive until the native importer and save task finish.
                            preview.result = pixels.GetSubArray(0, pixels.Length);
                            if (!IsOriginalWorld())
                                return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_CONTEXT_CHANGED");
                        }
                        catch (OperationRejectedException error)
                        { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, error.Code); }
                        catch (OutOfMemoryException)
                        { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_PREVIEW_ALLOCATION_FAILED"); }
                        catch (Exception)
                        { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_PREVIEW_UNAVAILABLE"); }
                    }

                    try
                    {
                        // Recovery pins file bytes, while their original names can be replaced.
                        // Check the destination after the last async preparation, including GPU readback.
                        bool conflict = original is { } selected && target.Previous is LocalSaveVersion expected
                            ? !SameOverwriteBinding(selected, BindOverwrite(database, assetPath, path, expected)) ||
                                !protection!.OriginalsMatch() || !protection.RecoveryMatches()
                            : target.CapturePreview && (database.Exists<PackageAsset>(assetPath, out _) || Occupied(path) || Occupied(path + ".cid"));
                        if (conflict) return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_TARGET_CONFLICT");
                    }
                    catch (InvalidDataException) when (original != null)
                    { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_TARGET_CONFLICT"); }
                    catch (Exception)
                    { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted,
                        original == null ? "SAVE_PREVIEW_UNAVAILABLE" : "SAVE_OVERWRITE_PROTECTION_UNAVAILABLE"); }

                    try
                    {
                        commit.RequirePreparationCurrent();
                        info = menu.GetSaveInfo(autoSave: false);
                    }
                    catch (OperationRejectedException error)
                    { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, error.Code); }
                    catch (Exception)
                    { return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_PREPARATION_FAILED"); }

                    manager!.onGameSaveLoad += events.Observe;
                    Task<bool>? native;
                    try
                    {
                        native = commit.Invoke(() => manager.Save(name, info, database, preview)
                            ?? throw new InvalidOperationException("The native save did not return a task."));
                    }
                    catch (Exception) { return new SaveOperationFinished(operationId, SubmissionKnowledge.Unknown, "SAVE_NATIVE_CALL_UNCONFIRMED"); }
                    finally { events.EndInvocation(); }
                    if (native == null)
                        return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_COMMIT_GUARD_REJECTED");
                    try { nativeReturn = await native; }
                    catch (Exception)
                    {
                        var failed = new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted,
                            native.IsCanceled ? "SAVE_NATIVE_CANCELLED" : "SAVE_NATIVE_FAULTED", completionEventSuccess: events.Result);
                        return await RestoreFailedOverwriteAsync(failed);
                    }
                }
                finally
                {
                    if (manager != null) manager.onGameSaveLoad -= events.Observe;
                    if (pixels.IsCreated) pixels.Dispose();
                }

                bool? eventSuccess = events.Result;
                if (eventSuccess == false)
                {
                    var failed = new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted, "SAVE_NATIVE_EVENT_FAILED", nativeReturn, false);
                    return await RestoreFailedOverwriteAsync(failed);
                }
                if (!nativeReturn || eventSuccess != true)
                    return new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted, "SAVE_NATIVE_COMPLETION_UNCONFIRMED", nativeReturn, eventSuccess);
                try
                {
                    if (!MainThreadDispatcher.isMainThread || !ReferenceEquals(manager, GameManager.instance))
                        return new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted, "SAVE_ARTIFACT_UNBOUND", nativeReturn, true);
                    var marker = manager.settings.userState.lastSaveGameMetadata;
                    if (marker == null || !ReferenceEquals(marker.target, info) || info.saveGameData == null ||
                        !database.Exists<PackageAsset>(assetPath, out var package))
                        return new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted, "SAVE_ARTIFACT_UNBOUND", nativeReturn, true);
                    var descriptor = package.GetAsyncReadDescriptor();
                    if (descriptor == AsyncReadDescriptor.Invalid || descriptor.packaged || descriptor.offset != 0 ||
                        !string.Equals(path, Path.GetFullPath(descriptor.path), PathComparison))
                        return new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted, "SAVE_ARTIFACT_UNBOUND", nativeReturn, true);
                    string metadataId = marker.id.guid.ToString(), dataId = info.saveGameData.id.guid.ToString();
                    string outerId = package.id.guid.ToString();
                    // Keep the original native queue through proof and the selector update.
                    // Both file leases stay open until the verified update has settled.
                    using var file = NativeSavePackage.OpenReadLease(path, FileShare.Read);
                    using var cid = NativeSavePackage.OpenReadLease(path + ".cid", FileShare.Read);
                    var receipt = await Task.Run(() => Verify(operationId, file, cid, outerId, metadataId, dataId, target));
                    if (receipt.Artifact != null) UpdateQuickSaveTarget(menu);
                    return receipt;
                }
                catch (Exception) { return new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted, "SAVE_ARTIFACT_UNAVAILABLE", nativeReturn, true); }

                async Task<SaveOperationFinished> RestoreFailedOverwriteAsync(SaveOperationFinished failure)
                {
                    var retained = protection;
                    if (retained == null || original is not { } selected || target.Previous is not LocalSaveVersion previous ||
                        !IsOriginalWorld() || !ReferenceEquals(database, AssetDatabase.user) ||
                        database.dataSource is not FileSystemDataSource files || files.isRemoteStorageSource) return failure;
                    try
                    {
                        if (retained.OriginalsMatch()) return failure;
                        recoveryUnconfirmed = true;
                        if (HasDifferentPackage(database, assetPath, selected.OuterId) || !await Task.Run(retained.TryRestoreMissing) || !IsOriginalWorld() ||
                            !ReferenceEquals(database, AssetDatabase.user) || !ReferenceEquals(database.dataSource, files) ||
                            !retained.OriginalsMatch() || !RegisterOriginal(database, files, assetPath, selected.OuterId, IsRegistered)) return failure;
                        if (!retained.OriginalsMatch()) return failure;
                        recoveryUnconfirmed = false;
                        return WithReason(failure, "SAVE_OVERWRITE_ORIGINAL_RESTORED");
                    }
                    catch (Exception) { return failure; }

                    bool IsRegistered() => SameOverwriteBinding(selected, BindOverwrite(database, assetPath, path, previous));
                }
            }

            void UpdateQuickSaveTarget(MenuUISystem menu)
            {
                try
                {
                    if (!commit.IsSourceWorldCurrent() || !IsOriginalWorld() ||
                        !ReferenceEquals(world.GetExistingSystemManaged<MenuUISystem>(), menu)) return;
                    var binding = NativeMenuBindings.FindQuickSaveName(manager!);
                    if (binding != null)
                    {
                        NativeMenuBindings.SetQuickSaveTarget(menu, binding, name, null, report, "SAVE_QUICK_TARGET_UNAVAILABLE");
                        return;
                    }
                }
                catch (Exception) { /* Retain the independently acquired package proof. */ }
                try { report?.Invoke("SAVE_QUICK_TARGET_UNAVAILABLE"); }
                catch (Exception) { /* Reporting cannot replace the save result. */ }
            }

            bool IsOriginalWorld() => MainThreadDispatcher.isMainThread && manager != null && ReferenceEquals(manager, GameManager.instance) &&
                NativeMenuBindings.IsWorldReady(manager) && manager.gameMode == GameMode.Game &&
                world != null && world.IsCreated && ReferenceEquals(update.World, world) &&
                ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update);
        }

        internal static Task<bool> RecoverInterruptedAsync(string operationId, LocalSaveTarget target, SaveOverwriteRecovery evidence,
            WorldContextSnapshot scope, Func<bool> isCurrent)
        {
            var manager = NativeMenuBindings.ReadyManager(scope);
            if (manager == null || target.Previous is not LocalSaveVersion previous) return Task.FromResult(false);
            return NativeSaveLoadQueue.RunAsync(RecoverAsync, _ => false);

            async Task<bool> RecoverAsync()
            {
                if (!StillReady() || AssetDatabase.user is not ILocalAssetDatabase database ||
                    database.dataSource is not FileSystemDataSource files || files.isRemoteStorageSource) return false;
                var assetPath = SaveHelpers.GetAssetDataPath<SaveGameMetadata>(database, target.Name);
                var path = LocalPackagePath(files, assetPath);
                if (path == null || HasDifferentPackage(database, assetPath, evidence.OuterCid)) return false;

                using var point = await Task.Run(() => SaveOverwriteProtection.Reopen(operationId, path, previous, evidence, RequireCurrent));
                if (!StillBound() || HasDifferentPackage(database, assetPath, evidence.OuterCid) ||
                    !await Task.Run(() => isCurrent() && point.TryRestoreMissing()) || !StillBound() ||
                    !point.OriginalsMatch() || !RegisterOriginal(database, files, assetPath, evidence.OuterCid, IsRegistered)) return false;
                return await Task.Run(() => point.OriginalsMatch() && point.DropRecovery());

                bool StillBound() => StillReady() && ReferenceEquals(database, AssetDatabase.user) && ReferenceEquals(files, database.dataSource);
                bool IsRegistered() => BindOverwrite(database, assetPath, path, previous) is { } found &&
                    found.DataId == evidence.DataAssetId && found.OuterId == evidence.OuterCid &&
                    found.Descriptor.offset == evidence.DataOffset && found.Descriptor.size == evidence.DataBytes;
            }

            void RequireCurrent()
            {
                if (!isCurrent()) throw new OperationCanceledException();
            }

            bool StillReady() => isCurrent() && ReferenceEquals(manager, NativeMenuBindings.ReadyManager(scope));
        }

        private static string? LocalPackagePath(FileSystemDataSource files, AssetDataPath assetPath)
        {
            var root = Path.GetFullPath(files.rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var path = Path.GetFullPath(Path.Combine(root, assetPath.ToPath(new FileSystemDataSource.PathEscapePolicy()) + PackageAsset.kExtension));
            return path.StartsWith(root + Path.DirectorySeparatorChar, PathComparison) ? path : null;
        }

        private static bool HasDifferentPackage(ILocalAssetDatabase database, AssetDataPath assetPath, string outerId) =>
            database.Exists<PackageAsset>(assetPath, out var currentPackage) && currentPackage.id.guid.ToString() != outerId;

        private static bool RegisterOriginal(ILocalAssetDatabase database, FileSystemDataSource files, AssetDataPath assetPath,
            string outerId, Func<bool> isRegistered)
        {
            if (HasDifferentPackage(database, assetPath, outerId)) return false;
            if (isRegistered()) return true;
            using (AssetDatabase.global.DisableNotificationsScoped()) files.AddEntry(assetPath, typeof(PackageAsset));
            return isRegistered();
        }

        private static (AsyncReadDescriptor Descriptor, string DataId, string OuterId)? BindOverwrite(ILocalAssetDatabase database,
            AssetDataPath assetPath, string path, LocalSaveVersion previous)
        {
            if (!MainThreadDispatcher.isMainThread || !ReferenceEquals(database, AssetDatabase.user) ||
                !NativeSaveSource.TryResolveLocal(new Colossal.Hash128(previous.MetadataAssetId), out var metadata, out var descriptor,
                    requireWritable: true) ||
                !string.Equals(path, Path.GetFullPath(descriptor.path), PathComparison) ||
                !database.Exists<PackageAsset>(assetPath, out var package) || package.id.guid != metadata.GetMeta().package)
                return null;
            return (descriptor, metadata.target.saveGameData.id.guid.ToString(), package.id.guid.ToString());
        }

        private static bool SameOverwriteBinding((AsyncReadDescriptor Descriptor, string DataId, string OuterId) expected,
            (AsyncReadDescriptor Descriptor, string DataId, string OuterId)? actual) =>
            actual is { } found && expected.Descriptor.Equals(found.Descriptor) && expected.Descriptor.packaged == found.Descriptor.packaged &&
            expected.DataId == found.DataId && expected.OuterId == found.OuterId;

        private static SaveOperationFinished WithReason(SaveOperationFinished value, string reason) =>
            new SaveOperationFinished(value.OperationId, value.Submission, reason, value.NativeReturnValue, value.CompletionEventSuccess, value.Artifact);

        internal static bool SupportsPreviewReadback() =>
            SystemInfo.supportsAsyncGPUReadback && SystemInfo.IsFormatSupported(PreviewFormat, FormatUsage.Render) &&
            SystemInfo.IsFormatSupported(PreviewFormat, FormatUsage.ReadPixels);

        private static void RequirePreviewDevice()
        {
            if (!SupportsPreviewReadback()) throw new OperationRejectedException("SAVE_PREVIEW_DEVICE_UNSUPPORTED");
        }

        private static async Task<ScreenCaptureHelper.AsyncRequest> CapturePreviewAsync(World world)
        {
            const int width = 680, height = 383;
            var camera = Camera.main;
            var ui = UIManager.defaultUISystem;
            var renderer = world.GetExistingSystemManaged<RenderingSystem>();
            if (camera == null || ui == null || renderer == null || !ReferenceEquals(world, World.DefaultGameObjectInjectionWorld))
                throw new InvalidOperationException("The native save preview is unavailable.");

            const string outlines = "Outlines Pass";
            var previousTarget = camera.targetTexture;
            var previousActive = RenderTexture.active;
            var cameraData = camera.GetComponent<HDAdditionalCameraData>();
            bool nativeChangesUpscaling = cameraData != null && cameraData.allowDynamicResolution && cameraData.allowDeepLearningSuperSampling;
            var previousAntialiasing = nativeChangesUpscaling ? cameraData!.antialiasing : default;
            bool previousForce = camera.forceIntoRenderTexture, previousOverlay = renderer.hideOverlay;
            bool previousUi = ui.enabled, previousOutline = CustomPassCache.IsPassEnabled(outlines, false);
            // Same format and size as the stock thumbnail. Own the object before Create can fail.
            var target = new RenderTexture(width, height, 0, PreviewFormat, 0);
            try
            {
                target.name = "SkylinesLink Save Preview";
                target.hideFlags = HideFlags.HideAndDontSave;
                if (!target.Create()) throw new OperationRejectedException("SAVE_PREVIEW_TARGET_UNAVAILABLE");
                try { ScreenCaptureHelper.CaptureScreenshot(camera, target, new MenuHelpers.SaveGamePreviewSettings()); }
                finally
                {
                    camera.targetTexture = previousTarget;
                    camera.forceIntoRenderTexture = previousForce;
                    RenderTexture.active = previousActive;
                    renderer.hideOverlay = previousOverlay;
                    ui.enabled = previousUi;
                    CustomPassCache.SetPassEnabled(outlines, previousOutline);
                    // The stock capture restores these only after all camera renders return.
                    if (nativeChangesUpscaling && cameraData != null)
                    {
                        if (!cameraData.allowDynamicResolution) cameraData.allowDynamicResolution = true;
                        if (cameraData.antialiasing != previousAntialiasing) cameraData.antialiasing = previousAntialiasing;
                    }
                }

                var request = new ScreenCaptureHelper.AsyncRequest(target);
                try
                {
                    if (request.Complete() is not Task<bool> readback || !await readback || !request.result.IsCreated)
                        throw new InvalidOperationException("The native save preview readback was incomplete.");
                    return request;
                }
                catch (Exception)
                {
                    await request.Dispose();
                    throw;
                }
            }
            finally { UnityEngine.Object.Destroy(target); }
        }

        private static StringComparison PathComparison => Path.DirectorySeparatorChar == '\\'
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private static bool Occupied(string path)
        {
            try { File.GetAttributes(path); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private static SaveOperationFinished Verify(string operationId, FileStream file, FileStream cid, string outerId,
            string metadataId, string dataId, LocalSaveTarget target)
        {
            try
            {
                NativeSavePackage.VerifyOuterCid(cid, outerId);
                string sha256 = NativeSavePackage.Verify(file, metadataId, dataId, target.MaximumBytes, out long bytes, out var preview);
                if (target.Previous is { } previous && bytes == previous.Bytes && sha256 == previous.Sha256)
                    return new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted, "SAVE_OVERWRITE_RECOVERY_RETAINED", true, true);
                string reason = preview switch
                {
                    SavePreviewStatus.Omitted => "SAVE_ARTIFACT_VERIFIED_WITHOUT_PREVIEW",
                    SavePreviewStatus.Present => "SAVE_ARTIFACT_VERIFIED_WITH_PREVIEW",
                    _ => "SAVE_ARTIFACT_VERIFIED_PREVIEW_UNCONFIRMED"
                };
                return new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted, reason, true, true,
                    new SaveArtifactProof(metadataId, dataId, bytes, sha256));
            }
            catch (Exception) { return new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted, "SAVE_ARTIFACT_UNVERIFIED", true, true); }
        }

        private sealed class SaveEvents
        {
            private readonly string name;
            private bool invoking = true, started, conflict;
            private bool? completion;
            internal SaveEvents(string name) { this.name = name; }
            internal bool? Result { get { lock (this) return conflict ? null : completion; } }
            internal void EndInvocation() { lock (this) invoking = false; }
            internal void Observe(string actual, string previewUri, bool start, bool success)
            {
                lock (this)
                {
                    if (!string.Equals(actual, name, StringComparison.Ordinal)) { conflict = true; return; }
                    if (start && invoking && !started) started = true;
                    else if (!start && started && !completion.HasValue) completion = success;
                    else conflict = true;
                }
            }
        }
    }
}
