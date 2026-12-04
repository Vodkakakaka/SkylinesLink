using System;
using System.Collections.Generic;
using System.IO;

namespace SkylinesLink.Shared.Installation
{
    /// <summary>当前完整Core的必要角色；桌面准备与同包执行前使用同一集合。</summary>
    internal static class CorePayloadFiles
    {
        private const string HostEntry = "host/host.cjs";
        private const string LegacyHostEntry = "host/host.mjs";
        private static readonly string[] NativeModules = {
            "mod/SkylinesLink.Contracts.dll", "mod/SkylinesLink.Application.dll",
            "mod/SkylinesLink.Infrastructure.dll", "mod/SkylinesLink.Mod.dll"
        };
        private static readonly string[] Required = {
            "LICENSE", "SOURCE.txt", "source/SkylinesLink-source.zip",
            "runtime/node.exe", "runtime/Node.LICENSE.txt",
            "host/host.THIRD_PARTY_NOTICES.txt",
            "mod/managed-components.json",
            "desktop/launcher/SkylinesLink.Launcher.exe", "desktop/launcher/DOTNET.LICENSE.txt",
            "desktop/launcher/DOTNET.THIRD-PARTY-NOTICES.txt", "desktop/launcher/DOTNET.SOURCES.txt",
            "desktop/setup/SkylinesLink.Setup.exe", "desktop/setup/DOTNET.LICENSE.txt",
            "desktop/setup/DOTNET.THIRD-PARTY-NOTICES.txt", "desktop/setup/DOTNET.SOURCES.txt"
        };

        internal static string ResolveHostEntry(Func<string, bool> contains)
        {
            bool current = contains(HostEntry);
            if (current == contains(LegacyHostEntry))
                throw new InvalidDataException("Core must declare exactly one Host entry.");
            return current ? HostEntry : LegacyHostEntry;
        }

        internal static IEnumerable<string> RequiredPaths(Func<string, bool> contains)
        {
            string entry = ResolveHostEntry(contains);
            yield return entry;
            yield return entry + ".LEGAL.txt";
            foreach (string path in Required) yield return path;
            foreach (string path in NativeModules) yield return path;
        }

        internal static bool IsWindowsGameAsset(string path) =>
            Array.Exists(NativeModules, entry => entry.Equals(path, StringComparison.OrdinalIgnoreCase)) ||
            path.Equals("mod/SkylinesLink.Mod_win_x86_64.dll", StringComparison.OrdinalIgnoreCase);
    }
}
