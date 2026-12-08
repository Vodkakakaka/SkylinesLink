using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using SkylinesLink.Deployment;
using SkylinesLink.Deployment.Generated;

namespace SkylinesLink.Setup;

internal static class CorePreparation
{
    public static string Prepare(string source, string environment)
    {
        var step = "verify-source";
        try { return PrepareCore(source, environment, ref step); }
        catch (Exception error) { throw new PreparationException(step, error); }
    }

    private static string PrepareCore(string source, string environment, ref string step)
    {
        using var session = CoreInstallSession.Open(source, environment, createEnvironment: true, requireComplete: false, ref step);
        return PrepareSelected(session, ref step);
    }

    internal static string PrepareSelected(CoreInstallSession session, ref string step)
    {
        var package = session.Selected;
        var paths = session.Paths;
        var root = session.Root;
        step = "inspect-release";
        var releases = Path.Combine(root, "releases");
        paths.HoldDirectory(releases, true);
        var destination = CorePackage.ResolveCorePath(releases, package.Manifest.Version);
        paths.HoldDirectory(destination, true);
        var publishedManifest = Path.Combine(destination, "core-manifest.json");
        if (File.Exists(publishedManifest))
        {
            ValidateTree(destination, package, paths, preparing: false);
            using var existing = CorePackage.Open(destination, package.ManifestSha256);
            return "already-prepared";
        }

        // 自报清单不能扩大恢复归属；仅允许本次已核源清单中的路径。
        step = "inspect-preparation";
        string preparationPath = Path.Combine(destination, CorePackage.PreparationManifestName);
        bool hasPreparation = File.Exists(preparationPath);
        if (hasPreparation) ValidateTree(destination, package, paths, preparing: true);
        else PreparationFiles.RequireUnpublishedDirectory(destination, CorePackage.PreparationSlotName);

        step = "write-preparation-manifest";
        string workingPath = hasPreparation ? preparationPath : Path.Combine(destination, CorePackage.PreparationSlotName);
        using var manifest = paths.OpenWritable(workingPath, canRename: true);
        if (!hasPreparation)
        {
            manifest.SetLength(0);
            package.CopyManifestTo(manifest);
            manifest.Flush(true);
            paths.PublishFile(manifest, preparationPath);
        }
        else if (manifest.Length > CorePackage.MaximumManifestBytes || !HashMatches(manifest, package.ManifestSha256))
            throw new InvalidDataException("准备清单损坏或不匹配");

        foreach (var file in package.Manifest.Files)
        {
            step = "copy-payload";
            var target = CorePackage.ResolveCorePath(destination, file.Path);
            CopyPayloadFile(package, paths, target, file);
        }
        step = "verify-preparation";
        ValidateTree(destination, package, paths, preparing: true);
        using var verified = CorePackage.OpenPreparing(destination, manifest, package.ManifestSha256);
        // 完成标记最后发布。所有载荷 pins 和原准备清单句柄贯穿此步骤，不移动载荷目录。
        step = "publish-manifest";
        paths.PublishFile(manifest, publishedManifest);
        step = "verify-ready-tree";
        ValidateTree(destination, package, paths, preparing: false);
        return "prepared";
    }

    internal static void CopyPayloadFile(CorePackage package, PreparationFiles paths, string target, CoreManifestFilesItem file)
    {
        using var output = paths.OpenWritable(target);
        if (PayloadMatches(output, file)) return;
        output.SetLength(0);
        output.Position = 0;
        package.CopyFileTo(file.Path, output);
        output.Flush(true);
    }

    internal static bool PayloadMatches(FileStream stream, CoreManifestFilesItem file) =>
        stream.Length == file.Size && HashMatches(stream, file.Sha256);

    internal static CorePackage OpenPrepared(CoreInstallSession session) => OpenPrepared(session.Root, session.Selected, session.Paths);

    internal static CorePackage OpenPrepared(string root, CorePackage selected, PreparationFiles paths)
    {
        string directory = CorePackage.ResolveCorePath(Path.Combine(root, "releases"), selected.Manifest.Version);
        paths.HoldDirectory(directory, false);
        ValidateTree(directory, selected, paths, preparing: false);
        var prepared = CorePackage.Open(directory, selected.ManifestSha256);
        try
        {
            prepared.RequireCompletePayload();
            if (prepared.Manifest.Version != selected.Manifest.Version) throw new InvalidDataException("准备目录版本不匹配");
            return prepared;
        }
        catch { prepared.Dispose(); throw; }
    }

    internal static bool HashMatches(FileStream file, string expected)
    {
        file.Position = 0;
        return Convert.ToHexStringLower(SHA256.HashData(file)).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    internal static void ValidateTree(string root, CorePackage package, PreparationFiles paths, bool preparing,
        List<string>? removalDirectories = null)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { preparing ? CorePackage.PreparationManifestName : "core-manifest.json" };
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in package.Manifest.Files)
        {
            files.Add(file.Path.Replace('/', Path.DirectorySeparatorChar));
            var parent = Path.GetDirectoryName(file.Path.Replace('/', Path.DirectorySeparatorChar));
            while (!string.IsNullOrEmpty(parent))
            {
                directories.Add(parent);
                parent = Path.GetDirectoryName(parent);
            }
        }
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            paths.HoldDirectory(directory, false, canRename: removalDirectories != null);
            removalDirectories?.Add(directory);
            foreach (var item in Directory.EnumerateFileSystemEntries(directory))
            {
                var relative = Path.GetRelativePath(root, item);
                var attributes = File.GetAttributes(item);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("准备路径含重解析点");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!directories.Remove(relative)) throw new InvalidDataException("核心目录存在额外内容");
                    pending.Push(item);
                }
                else if (!files.Remove(relative)) throw new InvalidDataException("核心目录存在额外内容");
            }
        }
    }
}

internal sealed class PreparationException : Exception
{
    public PreparationException(string step, Exception cause) : base("Core preparation failed.", cause) => Step = step;
    public string Step { get; }
}
