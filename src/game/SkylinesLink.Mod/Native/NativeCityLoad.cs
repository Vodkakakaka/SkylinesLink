using System;
using System.IO;
using System.Threading.Tasks;
using Colossal.Core;
using Colossal.IO.AssetDatabase;
using Colossal.PSI.Common;
using Colossal.Serialization.Entities;
using Game;
using Game.Assets;
using Game.City;
using Game.Prefabs.Modes;
using Game.SceneFlow;
using Game.Serialization;
using Game.UI;
using Game.UI.Menu;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Mod.Runtime;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Mod.Native
{
    internal static partial class NativeCityLoad
    {
        internal static async Task<LoadReadyObservation?> LoadAsync(UpdateSystem update, LoadTarget target,
            Action requirePreparationCurrent, Func<INativeLoadPort, bool> tryInvoke, Func<WorldContextTracker?> refreshContext,
            Action<string>? report)
        {
            if (!MainThreadDispatcher.isMainThread) throw new OperationRejectedException("LOAD_CONTEXT_CHANGED");
            requirePreparationCurrent();
            bool continuing = target.IsNativeContinue;
            string? cloudStorage = target.CloudStorage;
            var newGame = target.NewGame;
            var manager = GameManager.instance;
            var world = update.World;
            if (!SourceReady()) throw new OperationRejectedException("LOAD_CONTEXT_CHANGED");
            var metadataId = new Colossal.Hash128(target.AssetId);
            if (!metadataId.isValid || metadataId.ToString() != target.AssetId) throw new OperationRejectedException("LOAD_TARGET_UNAVAILABLE");
            return await NativeSaveLoadQueue.RunAsync(LoadInQueueAsync,
                failed => throw new OperationRejectedException(failed ? "LOAD_QUEUE_UNAVAILABLE" : "LOAD_QUEUE_BUSY"));

            async Task<LoadReadyObservation?> LoadInQueueAsync()
            {
                requirePreparationCurrent();
                if (!SourceReady()) throw new OperationRejectedException("LOAD_CONTEXT_CHANGED");
                if (newGame != null || cloudStorage != null || target.IsReferenceSave) return await LoadBoundAsync(target);

                SaveGameMetadata metadata;
                AsyncReadDescriptor descriptor;
                Colossal.Hash128 dataId;
                if (continuing)
                {
                    metadata = manager!.settings.userState.lastSaveGameMetadata;
                    if (metadata == null) throw new OperationRejectedException("LOAD_TARGET_UNAVAILABLE");
                    var info = NativeSaveSource.ObserveInfo(metadata);
                    if (info == null || !MatchesContinue(metadata, info, out descriptor)) throw new OperationRejectedException("LOAD_TARGET_CHANGED");
                    dataId = info.saveGameData.id.guid;
                    // Cloud and other native sources retain their original load path.
                    if (!ReferenceEquals(metadata.database, AssetDatabase.user) ||
                        !NativeSaveSource.TryResolveLocal(metadataId, out var localMetadata, out var localDescriptor))
                        return await LoadBoundAsync(target, metadata, descriptor, dataId);
                    if (!ReferenceEquals(metadata, localMetadata) || !SameDescriptor(descriptor, localDescriptor) ||
                        localMetadata.target.saveGameData.id.guid != dataId)
                        throw new OperationRejectedException("LOAD_TARGET_CHANGED");
                }
                else
                {
                    if (target.ProviderId != "local" || !NativeSaveSource.TryResolveLocal(metadataId, out metadata, out descriptor))
                        throw new OperationRejectedException("LOAD_TARGET_UNAVAILABLE");
                    dataId = metadata.target.saveGameData.id.guid;
                }
                bool exact = target.TryReadLocalSaveVersion(out string sha256, out long bytes);
                if (!continuing && target.ContentVersion != null && !exact) throw new OperationRejectedException("LOAD_TARGET_UNAVAILABLE");
                string path = Path.GetFullPath(descriptor.path);
                string dataAssetId = dataId.ToString();
                // Take the writer-excluding lease only after the native queue
                // admits the load, and hold it until this use of the package ends.
                (FileStream? File, long Bytes, string? Sha256) observed;
                try
                {
                    observed = await Task.Run(() => NativeSavePackage.OpenForLoad(path, target.AssetId, dataAssetId,
                        descriptor.offset, descriptor.size, exact ? bytes : (long?)null, exact ? sha256 : null, requirePreparationCurrent));
                }
                catch (FileNotFoundException) { throw new OperationRejectedException("LOAD_TARGET_UNAVAILABLE"); }
                catch (DirectoryNotFoundException) { throw new OperationRejectedException("LOAD_TARGET_UNAVAILABLE"); }
                catch (Exception error) when (continuing && NativeSavePackage.CanContinueWithoutFingerprint(error))
                {
                    // Only the checkpoint proof is optional. Continue still verifies the selected candidate.
                    return await LoadBoundAsync(target, metadata, descriptor, dataId);
                }
                catch (Exception error) when (error is IOException || error is InvalidDataException ||
                    error is UnauthorizedAccessException || error is ICSharpCode.SharpZipLib.Zip.ZipException)
                { throw new OperationRejectedException("LOAD_PACKAGE_UNREADABLE"); }
                using var file = observed.File;
                if (!SourceReady()) throw new OperationRejectedException("LOAD_CONTEXT_CHANGED");
                if (file == null) throw new OperationRejectedException("LOAD_VERSION_MISMATCH");
                var bound = continuing ? target : LoadTarget.ExactLocalSave(target.AssetId, observed.Sha256!, observed.Bytes);
                var continueVersion = continuing ? new LocalSaveVersion(target.AssetId, observed.Bytes, observed.Sha256!) : null;
                return await LoadBoundAsync(bound, metadata, descriptor, dataId, continueVersion);
            }

            bool MatchesContinue(SaveGameMetadata current, SaveInfo info, out AsyncReadDescriptor descriptor)
            {
                descriptor = AsyncReadDescriptor.Invalid;
                return current.id.guid == metadataId && target.ContentVersion != null && NativeSaveSource.CanContinue(current, info) &&
                    NativeSaveSource.CandidateVersion(current, info, out descriptor, requireDisplayedVersion: true) == target.ContentVersion;
            }

            async Task<LoadReadyObservation?> LoadBoundAsync(LoadTarget boundTarget, SaveGameMetadata? selectedSave = null,
                AsyncReadDescriptor expected = default, Colossal.Hash128 selectedDataId = default, LocalSaveVersion? continueVersion = null)
            {
                requirePreparationCurrent();
                if (!SourceReady()) throw new OperationRejectedException("LOAD_CONTEXT_CHANGED");
                IAssetData asset;
                MapInfo? selectedMap = null;
                SaveInfo? info = null;
                if (newGame != null)
                {
                    selectedMap = NativeNewGameMaps.Select(manager!, metadataId, target.ContentVersion!);
                    if (selectedMap == null) throw new OperationRejectedException("LOAD_TARGET_CHANGED");
                    if (selectedMap.locked) throw new OperationRejectedException("NEW_GAME_MAP_LOCKED");
                    asset = selectedMap.metaData;
                    expected = selectedMap.mapData.GetAsyncReadDescriptor();
                    if (expected == AsyncReadDescriptor.Invalid) throw new OperationRejectedException("LOAD_TARGET_UNAVAILABLE");
                }
                else if (cloudStorage != null)
                {
                    // No package is pinned up front for an explicit cloud load. Bind
                    // the current native candidate once, in the stock save/load queue.
                    if (!NativeSaveSource.TryResolveCloud(metadataId, cloudStorage, out var cloud) ||
                        NativeSaveSource.ObserveInfo(cloud) is not { } cloudInfo ||
                        NativeSaveSource.CandidateVersion(cloud, cloudInfo, out expected) is not { } cloudVersion)
                        throw new OperationRejectedException("LOAD_TARGET_UNAVAILABLE");
                    if (target.ContentVersion != null && target.ContentVersion != cloudVersion)
                        throw new OperationRejectedException("LOAD_TARGET_CHANGED");
                    boundTarget = LoadTarget.SelectedCloudSave(target.AssetId, cloudStorage, cloudVersion);
                    selectedSave = cloud;
                    info = cloudInfo;
                    asset = cloud;
                }
                else if (target.IsReferenceSave)
                {
                    if (target.ContentVersion == null ||
                        NativeSaveSource.SelectReference(manager!, metadataId, target.ContentVersion) is not { } reference)
                        throw new OperationRejectedException("LOAD_TARGET_CHANGED");
                    (selectedSave, info, expected) = reference;
                    asset = reference.Metadata;
                }
                else
                {
                    if (selectedSave == null || NativeSaveSource.ObserveInfo(selectedSave) is not { } currentInfo ||
                        !MatchesCurrentSave(selectedSave, currentInfo)) throw new OperationRejectedException("LOAD_TARGET_CHANGED");
                    info = currentInfo;
                    asset = selectedSave;
                }

                bool MatchesCurrentSave(SaveGameMetadata selected, SaveInfo currentInfo)
                {
                    if (continuing)
                        return ReferenceEquals(selected, manager!.settings.userState.lastSaveGameMetadata) &&
                            MatchesContinue(selected, currentInfo, out var currentContinue) && SameDescriptor(expected, currentContinue);
                    return NativeSaveSource.TryResolveLocal(metadataId, out var currentMetadata, out var currentDescriptor) &&
                        ReferenceEquals(selected, currentMetadata) && SameDescriptor(expected, currentDescriptor) &&
                        currentMetadata.target.saveGameData.id.guid == selectedDataId;
                }

                var loader = world.GetExistingSystemManaged<LoadGameSystem>();
                var map = world.GetExistingSystemManaged<MapMetadataSystem>();
                var configuration = world.GetExistingSystemManaged<CityConfigurationSystem>();
                var modes = world.GetExistingSystemManaged<GameModeSystem>();
                var menu = world.GetExistingSystemManaged<MenuUISystem>();
                var platform = PlatformManager.instance;
                var quickSaveBinding = NativeMenuBindings.FindQuickSaveName(manager!);
                if (loader == null || map == null || configuration == null || modes == null || menu == null || platform == null ||
                    quickSaveBinding == null)
                    throw new OperationRejectedException("LOAD_PREPARATION_UNAVAILABLE");
                if (!manager.ArePrerequisitesMet(selectedMap != null ? selectedMap.contentPrerequisites : info!.contentPrerequisites))
                    throw new OperationRejectedException("LOAD_PREREQUISITES_MISSING");

                string? saveProvider = selectedSave == null ? null : NativeSaveSource.ProviderId(selectedSave, info!);
                Guid saveSession = info?.sessionGuid ?? Guid.Empty;
                string? quickSaveStorage = saveProvider is null or "local" ? null : cloudStorage ?? NativeSaveSource.CloudStorage(selectedSave!);
                string? quickSaveName = (saveProvider == "local" || quickSaveStorage != null) &&
                    info is { autoSave: false, isReadonly: false } ? info.displayName : null;
                var newGameInputs = newGame == null ? null : NewGameInputs.Prepare(world, configuration, modes, selectedMap!, newGame);
                var purpose = newGame != null ? Purpose.NewGame : Purpose.LoadGame;
                string? mapName = selectedMap != null ? selectedMap.displayName : info!.mapName;
                var references = selectedMap != null ? selectedMap.prefabReferences : info!.prefabReferences;
                string? modeName = newGame != null ? newGame.ModeId : info!.gameMode;
                int preloads = 0, deserializations = 0;
                bool matching = false, prepared = false, invoked = false, matchingPreload = false;
                bool achievementsEnabled = newGame != null || !info!.isReadonly;
                string? oldMap = null, oldMode = null;
                PrefabAsset[]? oldReferences = null;
                bool oldAchievements = false;
                Task<bool>? actual = null;
                string? transition = null;
                LoadReadyObservation? confirmed = null;
                manager!.onGamePreload += OnPreload;
                loader.onOnSaveGameLoaded += OnDeserialized;
                try
                {
                    var source = refreshContext()?.Read();
                    if (source == null) throw new OperationRejectedException("LOAD_CONTEXT_CHANGED");
                    if (!tryInvoke(new NativeLoadGate(source.InstanceId, Invoke))) return null;
                    if (!await actual! || !ReadyToInvoke() || manager.gameMode != GameMode.Game || !matching ||
                        !matchingPreload || preloads != 1 || deserializations != 1 ||
                        !ReferenceEquals(world.GetExistingSystemManaged<LoadGameSystem>(), loader)) return null;
                    var tracker = refreshContext();
                    var ready = tracker?.Read();
                    if (ready?.State != "ready" || ready.InstanceId != source.InstanceId || ready.Generation <= source.Generation) return null;
                    if (selectedSave != null)
                    {
                        // The original call and descriptor have matched. The
                        // native loader may have unloaded the selected metadata.
                        if (!NativePlaythroughIdentity.TryConfirmLoadedCity(saveSession,
                                Game.PSI.Telemetry.GetCurrentSession(), ready.CityId, out var cityId))
                            throw new OperationRejectedException("LOADED_PLAYTHROUGH_MISMATCH");
                        ready = tracker!.ObserveLoadedSave(source, ready.Generation, target.AssetId, saveProvider, cityId);
                        if (ready == null) return null;
                    }
                    else if (ready.SourceSaveAssetId != null || !newGameInputs!.MatchesCity(world, modes)) return null;

                    confirmed = new LoadReadyObservation(ready, boundTarget, transition, continueVersion);
                    return confirmed;
                }
                finally
                {
                    loader.onOnSaveGameLoaded -= OnDeserialized;
                    manager.onGamePreload -= OnPreload;
                    if (prepared && OwnsNativeSource())
                    {
                        // The engine can enter Loading before it reaches preload.
                        // An early failure still owns its staged inputs in that World.
                        bool readyForCleanup = ReadyToInvoke();
                        bool rejectedAtSource = preloads == 0 || readyForCleanup && newGameInputs != null && matchingPreload &&
                            preloads == 1 && manager.gameMode == GameMode.MainMenu;
                        if (rejectedAtSource)
                        {
                            if (map.mapName == mapName) map.mapName = oldMap;
                            if (ReferenceEquals(map.prefabReferences, references)) map.prefabReferences = oldReferences;
                            if (modes.overrideMode == modeName) modes.overrideMode = oldMode;
                            if (platform.achievementsEnabled == achievementsEnabled) platform.achievementsEnabled = oldAchievements;
                        }
                        if (newGameInputs != null && (rejectedAtSource || readyForCleanup && preloads == 1 && deserializations == 1 && matching))
                            newGameInputs.Release();

                        // Quick Save shares this queue. Keep the old destination until a replacement has deserialized.
                        if (readyForCleanup && matchingPreload && preloads == 1 && deserializations == 1 && manager.gameMode == GameMode.Game)
                        {
                            string? name = confirmed == null ? null : quickSaveName;
                            NativeMenuBindings.SetQuickSaveTarget(menu, quickSaveBinding, name,
                                name == null ? null : quickSaveStorage, report, "LOAD_QUICK_TARGET_UNAVAILABLE");
                        }
                    }
                }

                NativeLoadInvocation Invoke(LoadIntent intent)
                {
                    // The stock menu retains the last name after consuming the option flag.
                    if (!SourceReady() || configuration.overrideLoadedOptions ||
                        configuration.overrideThemeName != null || modes.overrideMode != null)
                        return NativeLoadInvocation.NotStarted();
                    transition = intent.TransitionId;
                    oldMap = map.mapName;
                    oldReferences = map.prefabReferences;
                    oldMode = modes.overrideMode;
                    oldAchievements = platform.achievementsEnabled;
                    prepared = true;
                    try
                    {
                        map.mapName = mapName;
                        map.prefabReferences = references;
                        modes.overrideMode = modeName;
                        platform.achievementsEnabled = achievementsEnabled;
                        newGameInputs?.Stage();
                    }
                    catch (Exception) { return NativeLoadInvocation.NotStarted(); }
                    invoked = true;
                    actual = manager.Load(GameMode.Game, purpose, asset);
                    return NativeLoadInvocation.Started(actual, boundTarget);
                }

                void OnPreload(Purpose observedPurpose, GameMode mode)
                {
                    if (invoked && ++preloads == 1)
                        matchingPreload = observedPurpose == purpose && mode == GameMode.Game;
                }

                void OnDeserialized(Colossal.Serialization.Entities.Context source)
                {
                    if (!invoked) return;
                    ++deserializations;
                    matching = source.purpose == purpose && source.instigatorGuid == metadataId &&
                        SameDescriptor(expected, loader.dataDescriptor);
                }
            }

            bool SourceReady() => ReadyToInvoke() && (!continuing && newGame == null || manager!.gameMode == GameMode.MainMenu);

            bool ReadyToInvoke() => OwnsNativeSource() && NativeMenuBindings.IsWorldReady(manager!) &&
                (manager!.gameMode == GameMode.Game || manager.gameMode == GameMode.MainMenu);

            bool OwnsNativeSource() => MainThreadDispatcher.isMainThread && manager != null && ReferenceEquals(manager, GameManager.instance) &&
                world != null && world.IsCreated &&
                ReferenceEquals(update.World, world) && ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update);
        }

        private static bool SameDescriptor(AsyncReadDescriptor expected, AsyncReadDescriptor actual) =>
            expected.Equals(actual) && expected.packaged == actual.packaged;
    }
}
