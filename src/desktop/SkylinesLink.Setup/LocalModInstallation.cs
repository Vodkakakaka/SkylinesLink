using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using SkylinesLink.Deployment;
using SkylinesLink.Deployment.Generated;

namespace SkylinesLink.Setup;

[SupportedOSPlatform("windows")]
internal static partial class LocalModInstallation
{
    private const string Marker = ".core-sha256";
    private const string LocalDirectory = "SkylinesLink";
    private const string StageDirectory = ".skylineslink-install";

    internal static LocalModInstallResult Install(string source, GameInstallTarget target, string environment)
    {
        string step = "acquire-game-creation-slot";
        bool launcherAttempted = false, activationAttempted = false, modAttempted = false;
        try
        {
            using var creationSlot = GameInstallTargets.AcquireCreationSlot();
            step = "check-game";
            EnsureGameStopped();
            using var session = CoreInstallSession.Open(source, environment, createEnvironment: true, requireComplete: true, ref step);
            var paths = session.Paths;
            var assets = session.Selected.GetWindowsGameAssets();
            var identity = Encoding.ASCII.GetBytes(session.Selected.ManifestSha256);
            string destination = Path.Combine(target.ModsDirectory, LocalDirectory);
            string stage = Path.Combine(target.UserDataDirectory, StageDirectory);

            step = "inspect-local-target";
            paths.HoldDirectory(target.UserDataDirectory, create: true);
            if (GameInstallTargets.Select(target.GameDirectory, target.UserDataDirectory) == null)
                throw new InvalidDataException("游戏安装目标在写入前无法重新确认");
            bool installed = Exists(destination);
            bool pending = Exists(session.LocalUpdatePath);
            string detached = target.RemovedLocalModDirectory;
            bool removed = Exists(detached);
            using var activeFile = CoreInitialization.TryOpenActivation(session);
            var active = activeFile == null ? null : CorePackage.ReadActivationRecord(activeFile);
            bool matchesActive = active != null && CoreActivation.SameCore(active, session.Selected.CreateActivationRecord());
            if (pending || active != null && !matchesActive)
            {
                // Update obtains its own exclusive probe before publishing.
                activeFile?.Dispose();
                var origin = removed ? LocalUpdateOrigin.Removed : installed ? LocalUpdateOrigin.Installed : LocalUpdateOrigin.CoreOnly;
                return Update(session, target, destination, stage, active, pending, origin,
                    ref step, ref launcherAttempted, ref activationAttempted, ref modAttempted);
            }
            if (removed)
            {
                step = "inspect-local-removal";
                if (!matchesActive) throw new InvalidDataException("请先恢复卸载记录对应的活动 Core");
                InspectRemovalForReinstall(paths, detached, identity, installed);
            }
            if (installed)
                VerifyInstalled(paths, destination, assets, identity);
            else
            {
                step = "inspect-local-stage";
                if (Exists(Path.Combine(target.UserDataDirectory, PreviousDirectory)))
                    throw new InvalidDataException("存在未收尾的旧本地模组目录，请先完成原更新");
            }
            if (Exists(target.ModsDirectory))
            {
                step = "inspect-local-conflicts";
                paths.HoldDirectory(target.ModsDirectory, create: false);
                EnsureNoOtherCopy(target.ModsDirectory, installed ? destination : null);
            }
            using var stageOwner = installed ? null : InspectStage(paths, stage, identity, requireOwnedStage: false, ref step);
            using var prepared = CoreInitialization.PrepareSelected(session, active, ref step);
            if (!installed)
            {
                StageMod(paths, prepared, stage, assets, identity, stageOwner != null, ref step);
                stageOwner?.Dispose();
                paths.HoldDirectory(target.ModsDirectory, create: true);
            }
            string coreStatus = CoreInitialization.PublishSelected(session, prepared, active != null, ref step,
                ref launcherAttempted, ref activationAttempted);
            if (!installed)
            {
                step = "publish-local-mod";
                EnsureGameStopped();
                VerifyInstalled(paths, stage, assets, identity);
                modAttempted = true;
                paths.PublishDirectory(stage, destination);
                step = "verify-local-mod";
                VerifyInstalled(paths, destination, assets, identity);
            }
            if (removed)
            {
                step = "finish-local-reinstall";
                RemoveOwnershipMarker(paths, detached, identity);
                paths.RemoveDirectory(detached);
            }
            return new LocalModInstallResult(installed ? "already-installed" : "installed", coreStatus, destination);
        }
        catch (Exception failure)
        {
            throw new LocalModInstallException(step, launcherAttempted, activationAttempted, modAttempted, failure);
        }
    }

    // Keep an existing marker pinned while the Core is prepared and the stage is resumed.
    private static FileStream? InspectStage(PreparationFiles paths, string stage, ReadOnlySpan<byte> identity,
        bool requireOwnedStage, ref string step)
    {
        step = "inspect-local-stage";
        if (Exists(stage))
        {
            paths.HoldDirectory(stage, create: false, canRename: true);
            string markerPath = Path.Combine(stage, Marker);
            if (Exists(markerPath))
            {
                var marker = paths.OpenRead(markerPath);
                try
                {
                    if (!MarkerMatches(marker, identity)) throw new InvalidDataException("本地模组目录属于不同 Core");
                    return marker;
                }
                catch { marker.Dispose(); throw; }
            }
            using var entries = Directory.EnumerateFileSystemEntries(stage).GetEnumerator();
            if (entries.MoveNext()) throw new InvalidDataException("暂存目录非空且缺少 Core 归属");
        }
        if (requireOwnedStage)
            throw new InvalidDataException("本地更新缺少本次暂存目录的归属记录");
        return null;
    }

    private static void StageMod(PreparationFiles paths, CorePackage package, string stage,
        IReadOnlyList<CoreManifestFilesItem> assets, ReadOnlySpan<byte> identity, bool resuming, ref string step)
    {
        step = "stage-local-mod";
        paths.HoldDirectory(stage, create: true, canRename: true);
        if (!resuming)
        {
            // Core preparation can outlast an external writer's directory creation.
            using var entries = Directory.EnumerateFileSystemEntries(stage).GetEnumerator();
            if (entries.MoveNext()) throw new InvalidDataException("暂存目录非空且缺少 Core 归属");
            using var marker = paths.OpenWritable(Path.Combine(stage, Marker), createNew: true);
            marker.Write(identity);
            marker.Flush(true);
        }
        ValidateFileNames(stage, assets);
        foreach (var item in assets)
            CorePreparation.CopyPayloadFile(package, paths, Path.Combine(stage, Path.GetFileName(item.Path)), item);
    }

    private static void VerifyInstalled(PreparationFiles paths, string directory,
        IReadOnlyList<CoreManifestFilesItem> assets, ReadOnlySpan<byte> identity, bool exclusive = false)
    {
        paths.HoldDirectory(directory, create: false);
        VerifyMarker(paths, directory, identity);
        ValidateFileNames(directory, assets);
        foreach (var item in assets)
        {
            using var content = paths.OpenRead(Path.Combine(directory, Path.GetFileName(item.Path)), exclusive: exclusive);
            if (!CorePreparation.PayloadMatches(content, item)) throw new InvalidDataException("游戏组件字节与所选 Core 不符");
        }
    }

    private static void VerifyMarker(PreparationFiles paths, string directory, ReadOnlySpan<byte> identity)
    {
        using var marker = paths.OpenRead(Path.Combine(directory, Marker));
        if (!MarkerMatches(marker, identity)) throw new InvalidDataException("本地模组目录属于不同 Core");
    }

    private static bool MarkerMatches(FileStream marker, ReadOnlySpan<byte> identity)
    {
        if (marker.Length != identity.Length) return false;
        Span<byte> actual = stackalloc byte[64];
        marker.ReadExactly(actual);
        return identity.SequenceEqual(actual);
    }

    private static void ValidateFileNames(string directory, IReadOnlyList<CoreManifestFilesItem> assets)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Marker };
        foreach (var item in assets) names.Add(Path.GetFileName(item.Path));
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            if (!names.Remove(Path.GetFileName(entry)) ||
                (File.GetAttributes(entry) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException("本地模组目录含有未知条目或非普通文件");
        }
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void EnsureNoOtherCopy(string modsDirectory, string? ownedDirectory = null)
    {
        var pending = new Stack<string>();
        pending.Push(modsDirectory);
        while (pending.TryPop(out var directory))
        {
            if (Exists(Path.Combine(directory, "SkylinesLink.Mod.dll")))
                throw new InvalidDataException("Mods 中已有另一份 SkylinesLink：" + directory);
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                string name = Path.GetFileName(child);
                if (name.StartsWith('.') || name.StartsWith('~')) continue;
                if (string.Equals(child, ownedDirectory, StringComparison.OrdinalIgnoreCase)) continue;
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
            }
        }
    }

    private static void EnsureGameStopped()
    {
        if (GameInstallTargets.IsGameRunning()) throw new GameNotStoppedException();
    }
}

internal sealed class GameNotStoppedException() : InvalidOperationException("请先正常退出游戏");
internal readonly record struct LocalModInstallResult(string Status, string CoreStatus, string ModDirectory);

internal sealed class LocalModInstallException(string step, bool launcherAttempted, bool activationAttempted,
    bool modAttempted, Exception cause) : Exception("Local mod installation failed.", cause)
{
    internal string Step { get; } = step;
    internal bool LauncherAttempted { get; } = launcherAttempted;
    internal bool ActivationAttempted { get; } = activationAttempted;
    internal bool ModAttempted { get; } = modAttempted;
}
