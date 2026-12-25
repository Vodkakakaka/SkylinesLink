using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using SkylinesLink.Deployment;
using SkylinesLink.Deployment.Generated;

namespace SkylinesLink.Setup;

internal static partial class LocalModInstallation
{
    private const string PreviousDirectory = ".skylineslink-previous";
    private enum LocalUpdateOrigin { Installed, Removed, CoreOnly }

    private static LocalModInstallResult Update(CoreInstallSession session, GameInstallTarget target, string destination,
        string stage, ActivationRecord? active, bool resuming, LocalUpdateOrigin origin, ref string step, ref bool launcherAttempted,
        ref bool activationAttempted, ref bool modAttempted)
    {
        var paths = session.Paths;
        var selected = session.Selected.CreateActivationRecord();
        step = "inspect-local-update";
        if (active == null) throw new InvalidDataException("本地更新缺少活动核心");
        var previous = resuming ? ReadUpdate(paths, session.LocalUpdatePath, selected, destination, out origin) : active;
        if (previous.Version.Equals(selected.Version, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("同版安装内容冲突");
        bool activated = CoreActivation.SameCore(active, selected);
        if (!activated && !CoreActivation.SameCore(active, previous))
            throw new InvalidDataException("活动核心已变化，请核对待恢复的本地更新");

        bool coreOnly = origin == LocalUpdateOrigin.CoreOnly;
        bool fromRemoval = origin == LocalUpdateOrigin.Removed;
        using var old = coreOnly ? null : CorePackage.Open(
            CorePackage.ResolveCorePath(Path.Combine(session.Root, "releases"), previous.Version), previous.CoreManifestSha256);
        if (old != null && !CoreActivation.SameCore(old.CreateActivationRecord(), previous))
            throw new InvalidDataException("更新来源核心版本无效");
        var oldAssets = old?.GetWindowsGameAssets() ?? Array.Empty<CoreManifestFilesItem>();
        var oldIdentity = Encoding.ASCII.GetBytes(old?.ManifestSha256 ?? previous.CoreManifestSha256);
        var assets = session.Selected.GetWindowsGameAssets();
        var identity = Encoding.ASCII.GetBytes(selected.CoreManifestSha256);
        string previousDirectory = Path.Combine(target.UserDataDirectory, PreviousDirectory);
        string removedDirectory = target.RemovedLocalModDirectory;
        if (PreparationFiles.EntryExists(fromRemoval ? previousDirectory : removedDirectory))
            throw new InvalidDataException("本地模组的恢复目录归属冲突");
        string backup = fromRemoval ? removedDirectory : previousDirectory;
        bool hasBackup = PreparationFiles.EntryExists(backup);
        bool hasDestination = PreparationFiles.EntryExists(destination);
        if (coreOnly ? hasBackup : (hasBackup && !resuming && !fromRemoval) || (!hasDestination && !hasBackup))
            throw new InvalidDataException("本地更新缺少可核对的原模组目录");
        bool modsExist = PreparationFiles.EntryExists(target.ModsDirectory);
        if (modsExist)
        {
            paths.HoldDirectory(target.ModsDirectory, create: false);
            EnsureNoOtherCopy(target.ModsDirectory, hasDestination ? destination : null);
        }
        bool newVisible = false;
        if (hasDestination)
        {
            paths.HoldDirectory(destination, create: false, canRename: true);
            using (var marker = paths.OpenRead(Path.Combine(destination, Marker)))
                newVisible = MarkerMatches(marker, identity);
            if (newVisible ? !resuming || PreparationFiles.EntryExists(stage) : hasBackup || coreOnly)
                throw new InvalidDataException("本地模组和暂存目录的更新状态冲突");
            VerifyInstalled(paths, destination, newVisible ? assets : oldAssets, newVisible ? identity : oldIdentity);
        }
        if (hasBackup)
        {
            paths.HoldDirectory(backup, create: false, canRename: true);
            if (!newVisible)
            {
                if (fromRemoval) InspectRemovalForReinstall(paths, backup, oldIdentity, installed: false);
                else VerifyInstalled(paths, backup, oldAssets, oldIdentity);
            }
        }
        if (activated && !newVisible)
            throw new InvalidDataException("已激活的更新缺少对应游戏组件");

        using var stageOwner = newVisible ? null : InspectStage(paths, stage, identity, resuming, ref step);
        CorePreparation.PrepareSelected(session, ref step);
        step = "verify-prepared";
        using var prepared = CorePreparation.OpenPrepared(session);
        if (!newVisible)
        {
            StageMod(paths, prepared, stage, assets, identity, stageOwner != null, ref step);
            stageOwner?.Dispose();
            if (!modsExist)
            {
                paths.HoldDirectory(target.ModsDirectory, create: true);
                EnsureNoOtherCopy(target.ModsDirectory);
            }
        }
        var intent = EncodeUpdate(previous, selected, destination, origin);

        step = "check-local-update-use";
        EnsureGameStopped();
        if (!activated)
        {
            using var probe = paths.OpenRead(session.ActivationPath, exclusive: true);
            if (!CoreActivation.SameCore(CorePackage.ReadActivationRecord(probe), previous))
                throw new InvalidDataException("活动核心在更新前已变化");
        }
        if (!resuming)
        {
            // The original and requested Core identities let the same installer resume
            // between the directory moves, activation and cleanup.
            step = "record-local-update";
            using var next = paths.OpenWritable(Path.Combine(session.Root, "local-update.next"), canRename: true);
            next.SetLength(0);
            next.Write(intent);
            next.Flush(true);
            paths.PublishFile(next, session.LocalUpdatePath);
        }

        LauncherInstallation.InstallPrepared(session, prepared, ref step, ref launcherAttempted);
        if (!newVisible)
        {
            step = "publish-local-update";
            EnsureGameStopped();
            VerifyInstalled(paths, stage, assets, identity);
            modAttempted = true;
            if (hasDestination)
            {
                VerifyInstalled(paths, destination, oldAssets, oldIdentity, exclusive: true);
                paths.PublishDirectory(destination, backup);
                hasBackup = true;
            }
            try { paths.PublishDirectory(stage, destination); }
            catch (Win32Exception failure) when (hasDestination && !PreparationFiles.EntryExists(destination))
            {
                try { paths.PublishDirectory(backup, destination); }
                catch (Exception recovery) { throw new AggregateException(failure, recovery); }
                throw;
            }
            step = "verify-local-update";
            VerifyInstalled(paths, destination, assets, identity);
        }
        if (!activated)
        {
            step = "check-local-update-use";
            EnsureGameStopped();
            CoreActivation.ActivatePrepared(session, prepared, createOnly: false, ref step, ref activationAttempted, expected: previous);
        }

        step = "finish-local-update";
        if (hasBackup) RemoveDetachedAssets(paths, backup, oldAssets, oldIdentity);
        using (var record = paths.OpenRead(session.LocalUpdatePath, forRemoval: true))
        {
            if (!ReadUpdateBytes(record).AsSpan().SequenceEqual(intent)) throw new InvalidDataException("本地更新记录已变化");
            PreparationFiles.RemoveFile(record);
        }
        return new LocalModInstallResult("updated", "activated", destination);
    }

    private static byte[] EncodeUpdate(ActivationRecord previous, ActivationRecord selected, string destination, LocalUpdateOrigin origin) =>
        Encoding.UTF8.GetBytes(string.Join('\n', previous.Version, previous.CoreManifestSha256,
            selected.Version, selected.CoreManifestSha256, destination.ToUpperInvariant()) + (origin switch
            {
                LocalUpdateOrigin.Removed => "\nremoved",
                LocalUpdateOrigin.CoreOnly => "\ncore-only",
                _ => "",
            }));

    private static ActivationRecord ReadUpdate(PreparationFiles paths, string path, ActivationRecord selected, string destination,
        out LocalUpdateOrigin origin)
    {
        using var file = paths.OpenRead(path);
        var fields = Encoding.UTF8.GetString(ReadUpdateBytes(file)).Split('\n');
        if (fields.Length is not (5 or 6) ||
            fields[2] != selected.Version || fields[3] != selected.CoreManifestSha256 ||
            fields[4] != destination.ToUpperInvariant())
            throw new InvalidDataException("请用同一安装包和同一游戏目录重试本地更新");
        origin = fields.Length == 5 ? LocalUpdateOrigin.Installed : fields[5] switch
        {
            "removed" => LocalUpdateOrigin.Removed,
            "core-only" => LocalUpdateOrigin.CoreOnly,
            _ => throw new InvalidDataException("本地更新记录的来源无效"),
        };
        return new ActivationRecord { ProductId = selected.ProductId, Version = fields[0], CoreManifestSha256 = fields[1] };
    }

    private static byte[] ReadUpdateBytes(FileStream file)
    {
        if (file.Length is < 1 or > 8192) throw new InvalidDataException("本地更新记录长度无效");
        byte[] value = new byte[(int)file.Length];
        file.ReadExactly(value);
        return value;
    }

    private static bool RemoveDetachedAssets(PreparationFiles paths, string directory, IReadOnlyList<CoreManifestFilesItem> assets,
        ReadOnlySpan<byte> identity, bool keepMarker = false)
    {
        ValidateFileNames(directory, assets);
        if (keepMarker || PreparationFiles.EntryExists(Path.Combine(directory, Marker))) VerifyMarker(paths, directory, identity);
        bool cleaned = false;
        foreach (var item in assets)
        {
            string path = Path.Combine(directory, Path.GetFileName(item.Path));
            if (!PreparationFiles.EntryExists(path)) continue;
            using var file = paths.OpenRead(path, forRemoval: true);
            if (!CorePreparation.PayloadMatches(file, item)) throw new InvalidDataException("旧模组组件在清理前已变化");
            PreparationFiles.RemoveFile(file);
            cleaned = true;
        }
        if (!keepMarker)
        {
            RemoveOwnershipMarker(paths, directory, identity);
            paths.RemoveDirectory(directory);
        }
        return cleaned;
    }

    private static void RemoveOwnershipMarker(PreparationFiles paths, string directory, ReadOnlySpan<byte> identity)
    {
        string ownership = Path.Combine(directory, Marker);
        if (!PreparationFiles.EntryExists(ownership)) return;
        using var marker = paths.OpenRead(ownership, forRemoval: true);
        if (!MarkerMatches(marker, identity)) throw new InvalidDataException("本地模组目录在清理前已变化");
        PreparationFiles.RemoveFile(marker);
    }
}
