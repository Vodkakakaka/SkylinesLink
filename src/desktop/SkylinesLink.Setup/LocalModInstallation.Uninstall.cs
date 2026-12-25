using System;
using System.IO;
using System.Text;
using SkylinesLink.Deployment;

namespace SkylinesLink.Setup;

internal static partial class LocalModInstallation
{
    internal static LocalModRemovalResult Uninstall(GameInstallTarget target, string environment)
    {
        string step = "acquire-game-creation-slot";
        bool removed = false;
        try
        {
            using var creationSlot = GameInstallTargets.AcquireCreationSlot();
            step = "check-game";
            EnsureGameStopped();
            string destination = Path.Combine(target.ModsDirectory, LocalDirectory);
            string detached = target.RemovedLocalModDirectory;
            step = "inspect-local-removal";
            if (GameInstallTargets.Select(target.GameDirectory, target.UserDataDirectory) == null)
                throw new InvalidDataException("游戏安装目标在卸载前无法重新确认");
            bool installed = PreparationFiles.EntryExists(destination), removing = PreparationFiles.EntryExists(detached);
            if (PreparationFiles.EntryExists(Path.Combine(target.UserDataDirectory, StageDirectory)) ||
                PreparationFiles.EntryExists(Path.Combine(target.UserDataDirectory, PreviousDirectory)) || installed && removing)
                throw new InvalidDataException("请先用同一安装包完成进行中的安装或更新");
            if (!installed && !removing) return new LocalModRemovalResult("not-installed", destination);

            // 卸载按已激活清单核验整包和游戏模块，旧包的许可文件布局可以与当前发行不同。
            using var session = CoreInstallSession.Open(source: null, environment, createEnvironment: false,
                requireComplete: false, ref step);
            session.RequireNoPendingLocalUpdate();
            var paths = session.Paths;
            var assets = session.Selected.GetWindowsGameAssets();
            var identity = Encoding.ASCII.GetBytes(session.Selected.ManifestSha256);
            paths.HoldDirectory(target.UserDataDirectory, create: false);
            if (GameInstallTargets.Select(target.GameDirectory, target.UserDataDirectory) == null)
                throw new InvalidDataException("游戏安装目标在卸载前已变化");

            step = "detach-local-mod";
            if (installed)
            {
                paths.HoldDirectory(destination, create: false, canRename: true);
                VerifyInstalled(paths, destination, assets, identity, exclusive: true);
                EnsureGameStopped();
                removed = true;
                paths.PublishDirectory(destination, detached);
            }
            else
                paths.HoldDirectory(detached, create: false);

            step = "clean-local-mod";
            bool cleaned = RemoveDetachedAssets(paths, detached, assets, identity, keepMarker: true);
            return new LocalModRemovalResult(installed || cleaned ? "uninstalled" : "already-uninstalled", destination);
        }
        catch (Exception failure)
        {
            throw new LocalModInstallException(step, launcherAttempted: false, activationAttempted: false, modAttempted: removed, failure);
        }
    }

    private static void InspectRemovalForReinstall(PreparationFiles paths, string directory, ReadOnlySpan<byte> identity, bool installed)
    {
        paths.HoldDirectory(directory, create: false, canRename: true);
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            if (!string.Equals(Path.GetFileName(entry), Marker, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请先完成本地模组卸载，再重新安装");
        if (PreparationFiles.EntryExists(Path.Combine(directory, Marker))) VerifyMarker(paths, directory, identity);
        else if (!installed) throw new InvalidDataException("无法确认卸载记录的 Core 归属");
    }
}

internal readonly record struct LocalModRemovalResult(string Status, string ModDirectory);
