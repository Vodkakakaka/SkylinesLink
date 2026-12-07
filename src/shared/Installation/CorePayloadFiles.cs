using System;
using System.Collections.Generic;

namespace SkylinesLink.Shared.Installation
{
    /// <summary>当前完整Core的必要角色；桌面准备与同包执行前使用同一集合。</summary>
    internal static class CorePayloadFiles
    {
        internal const string HostEntry = "host/host.cjs";
        private static readonly string[] NativeModules = {
            "mod/SkylinesLink.Contracts.dll", "mod/SkylinesLink.Application.dll",
            "mod/SkylinesLink.Infrastructure.dll", "mod/SkylinesLink.Mod.dll"
        };
        private static readonly string[] Required = {
            "LICENSE", "SOURCE.txt",
            "runtime/node.exe", "runtime/Node.LICENSE.txt",
            HostEntry, HostEntry + ".LEGAL.txt", "host/host.THIRD_PARTY_NOTICES.txt",
            "mod/managed-components.json",
            "desktop/DOTNET.LICENSE.txt", "desktop/DOTNET.THIRD-PARTY-NOTICES.txt",
            "desktop/launcher/SkylinesLink.Launcher.exe", "desktop/setup/SkylinesLink.Setup.exe"
        };

        internal static IEnumerable<string> RequiredPaths()
        {
            foreach (string path in Required) yield return path;
            foreach (string path in NativeModules) yield return path;
        }

        internal static int FileCount => Required.Length + NativeModules.Length;

        internal static bool IsWindowsGameAsset(string path)
        {
            foreach (var entry in NativeModules)
                if (entry.Equals(path, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
