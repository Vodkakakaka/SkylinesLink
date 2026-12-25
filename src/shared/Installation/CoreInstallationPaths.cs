using System;
using System.IO;

namespace SkylinesLink.Shared.Installation
{
    /// <summary>安装入口共享的环境标识与路径规则，不读取安装记录或拥有文件句柄。</summary>
    internal static class CoreInstallationPaths
    {
        internal static string EnvironmentRoot(string environment)
        {
            environment = NormalizeEnvironment(environment);
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".skylineslink", "environments", environment);
        }

        internal static string StableLauncherPath(string environment) =>
            Path.Combine(EnvironmentRoot(environment), "launcher", "SkylinesLink.Launcher.exe");

        internal static string NormalizeEnvironment(string environment) =>
            DeploymentIdentifier.CanonicalEnvironment(environment) ?? throw new InvalidDataException("环境标识不合法");

        internal static void ValidateReleaseDirectory(string version)
        {
            if (!DeploymentIdentifier.IsValid(version) || DeploymentIdentifier.IsReservedDeviceName(version))
                throw new InvalidDataException("发行目录名不合法");
        }

        internal static string ResolveCorePath(string root, string path)
        {
            if (path.Length == 0 || path.IndexOf('\\') >= 0 || path.IndexOf(':') >= 0 || Path.IsPathRooted(path))
                throw new InvalidDataException("清单路径必须是相对路径");
            foreach (var segment in path.Split('/'))
            {
                if (segment.Length == 0 || segment is "." or ".." || segment.EndsWith(".", StringComparison.Ordinal) || segment.EndsWith(" ", StringComparison.Ordinal)
                    || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidDataException("清单路径不合法");
                if (DeploymentIdentifier.IsReservedDeviceName(segment)) throw new InvalidDataException("清单路径包含保留名称");
            }
            var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var result = Path.GetFullPath(Path.Combine(fullRoot, path));
            if (!result.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("清单路径越界");
            RejectReparseAncestors(result);
            return result;
        }

        internal static void RejectReparseAncestors(string path)
        {
            string? current = Path.GetFullPath(path);
            bool leaf = true;
            while (!string.IsNullOrEmpty(current))
            {
                try
                {
                    // Inspect the link itself even when its target is missing;
                    // Exists can hide a dangling link as an absent path.
                    var attributes = File.GetAttributes(current);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("运行路径包含重解析点");
                    if (!leaf && (attributes & FileAttributes.Directory) == 0)
                        throw new InvalidDataException("运行路径的祖先不是目录");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                leaf = false;
                current = Path.GetDirectoryName(current);
            }
        }
    }
}
