using System;
using System.Collections.Generic;
using System.IO;
using SkylinesLink.Deployment;

namespace SkylinesLink.Setup;

internal static class CoreRemoval
{
    internal static string Remove(string source, string environment)
    {
        string step = "verify-source";
        try
        {
            using var session = CoreInstallSession.Open(source, environment, createEnvironment: false, requireComplete: true, ref step);
            session.RequireNoPendingLocalUpdate();
            var paths = session.Paths;
            var selected = session.Selected;
            string directory = CorePackage.ResolveCorePath(Path.Combine(session.Root, "releases"), selected.Manifest.Version);
            if (!Exists(directory)) return "not-installed";
            if (string.Equals(directory, selected.Root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请使用版本仓之外的完整原包核对清理归属");

            step = "protect-core-references";
            using var activation = CoreInitialization.TryOpenActivation(session);
            if (activation != null && string.Equals(CorePackage.ReadActivationRecord(activation).Version,
                selected.Manifest.Version, StringComparison.OrdinalIgnoreCase))
                return "retained-active";
            string launcherPath = CorePackage.StableLauncherPath(session.EnvironmentId);
            using var launcher = Exists(launcherPath) ? paths.OpenRead(launcherPath) : null;
            if (launcher != null && LauncherInstallation.Matches(selected, launcher))
                return "retained-launcher";

            step = "verify-core-removal";
            var directories = new List<string>();
            CorePreparation.ValidateTree(directory, selected, paths, preparing: false, removalDirectories: directories);
            string manifestPath = Path.Combine(directory, "core-manifest.json");
            if (!Exists(manifestPath))
            {
                // The completion marker is removed last. A retry may find only the empty root.
                using var entries = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
                if (entries.MoveNext()) throw new InvalidDataException("版本缺少可核对的清理清单");
                paths.RemoveDirectory(directory);
                return "removed";
            }

            using (var manifest = paths.OpenRead(manifestPath, forRemoval: true))
            {
                if (manifest.Length > CorePackage.MaximumManifestBytes || !CorePreparation.HashMatches(manifest, selected.ManifestSha256))
                    throw new InvalidDataException("待清理版本的清单与原包不同");

                var files = new List<FileStream>(selected.Manifest.Files.Count);
                try
                {
                    foreach (var item in selected.Manifest.Files)
                    {
                        string path = CorePackage.ResolveCorePath(directory, item.Path);
                        if (!Exists(path)) continue;
                        var file = paths.OpenRead(path, forRemoval: true);
                        files.Add(file);
                        if (!CorePreparation.PayloadMatches(file, item))
                            throw new InvalidDataException("待清理文件与原包不同");
                    }
                    step = "remove-core-files";
                    foreach (var file in files) PreparationFiles.RemoveFile(file);
                }
                finally
                {
                    foreach (var file in files) file.Dispose();
                }
                for (int i = directories.Count - 1; i > 0; i--) paths.RemoveDirectory(directories[i]);
                PreparationFiles.RemoveFile(manifest);
            }
            paths.RemoveDirectory(directory);
            return "removed";
        }
        catch (Exception error) { throw new PreparationException(step, error); }
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
