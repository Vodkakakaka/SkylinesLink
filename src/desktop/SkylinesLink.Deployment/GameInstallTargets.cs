using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace SkylinesLink.Deployment;

[SupportedOSPlatform("windows")]
internal static class GameInstallTargets
{
    private const string Company = "Colossal Order";
    private const string Game = "Cities Skylines II";
    private const string GameData = "Cities2_Data";
    internal const string SteamAppId = "949230";
    private static readonly StringComparer WindowsPath = StringComparer.OrdinalIgnoreCase;

    internal static IDisposable AcquireCreationSlot() => TryAcquireCreationSlot() ??
        throw new InvalidOperationException("SkylinesLink 正在启动游戏或处理本地模组，请在当前操作完成后重试。");

    internal static IDisposable? TryAcquireCreationSlot()
    {
        var slot = new Mutex(false, "SkylinesLink.SteamGameCreation",
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out _);
        try
        {
            if (slot.WaitOne(0)) return new CreationSlot(slot);
            slot.Dispose();
            return null;
        }
        catch (AbandonedMutexException) { return new CreationSlot(slot); }
        catch { slot.Dispose(); throw; }
    }

    private sealed class CreationSlot(Mutex slot) : IDisposable
    {
        public void Dispose()
        {
            try { slot.ReleaseMutex(); }
            finally { slot.Dispose(); }
        }
    }

    internal static IReadOnlyList<GameInstallTarget> Discover() => Discover(DefaultGameData(),
        NormalizeLocalPath(Environment.GetEnvironmentVariable("CSII_USERDATAPATH", EnvironmentVariableTarget.User)),
        RegisteredSteamRoots());

    internal static IReadOnlyList<GameInstallTarget> Discover(string? defaultData, string? toolchainHint, IEnumerable<string> registeredRoots)
    {
        var targets = new List<GameInstallTarget>();
        if (defaultData != null)
        {
            foreach (string root in registeredRoots)
                AddTarget(NormalizeLocalPath(root), defaultData);
            AddTarget(ReadObservedGameRoot(defaultData), defaultData);
        }
        if (toolchainHint != null && !WindowsPath.Equals(toolchainHint, defaultData))
            AddTarget(ReadObservedGameRoot(toolchainHint), toolchainHint);
        return targets;

        void AddTarget(string? game, string data)
        {
            if (game == null || targets.Exists(target =>
                WindowsPath.Equals(target.GameDirectory, game) && WindowsPath.Equals(target.UserDataDirectory, data))) return;
            if (IsGameDirectory(game) && !IsAtOrInside(data, game))
                targets.Add(new GameInstallTarget(game, data));
        }
    }

    internal static GameInstallTarget? Select(string gameDirectory, string userDataDirectory)
    {
        string? game = NormalizeLocalPath(gameDirectory);
        string? data = NormalizeLocalPath(userDataDirectory);
        if (game == null || data == null || IsAtOrInside(data, game) || !IsGameDirectory(game)) return null;
        return WindowsPath.Equals(data, DefaultGameData()) || WindowsPath.Equals(game, ReadObservedGameRoot(data))
            ? new GameInstallTarget(game, data)
            : null;
    }

    internal static GameInstallTarget? ResolveSteamLaunch(bool allowWithoutObservedData = false) =>
        ResolveSteamLaunch(DefaultGameData(), RegisteredSteamRoots(), allowWithoutObservedData);

    internal static GameInstallTarget? ResolveSteamLaunch(string? playerData, IEnumerable<string> registeredRoots,
        bool allowWithoutObservedData = false)
    {
        string? data = NormalizeLocalPath(playerData);
        if (data == null) return null;
        string log = StorageLog(data);
        CorePackage.RejectReparseAncestors(log);
        string? observedGame = ReadObservedGameRoot(data);
        // Only an explicitly visible startup can create the first native evidence.
        if (observedGame == null && (!allowWithoutObservedData || !IsMissing(log))) return null;

        GameInstallTarget? selected = null;
        foreach (string root in registeredRoots)
        {
            string? game = NormalizeLocalPath(root);
            if (game == null || IsAtOrInside(data, game) ||
                (observedGame != null && !WindowsPath.Equals(game, observedGame)) ||
                WindowsPath.Equals(game, selected?.GameDirectory)) continue;
            var target = new GameInstallTarget(game, data);
            CorePackage.RejectReparseAncestors(target.GameExecutable);
            CorePackage.RejectReparseAncestors(Path.Combine(game, GameData, "Managed", "Game.dll"));
            CorePackage.RejectReparseAncestors(Path.Combine(game, GameData, "app.info"));
            if (!IsGameDirectory(game)) continue;
            if (selected != null) return null;
            selected = target;
        }
        return selected;
    }

    internal static bool IsMissing(string path)
    {
        try { _ = File.GetAttributes(path); return false; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }
    }

    internal static bool IsGameRunning() => GameProcessIds().Length != 0;

    internal static int[] GameProcessIds()
    {
        var games = Process.GetProcessesByName("Cities2");
        try { return Array.ConvertAll(games, static game => game.Id); }
        finally { foreach (var game in games) game.Dispose(); }
    }

    private static bool IsAtOrInside(string path, string directory) =>
        WindowsPath.Equals(path, directory) ||
        path.StartsWith(Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static bool IsGameDirectory(string root)
    {
        string data = Path.Combine(root, GameData);
        if (!File.Exists(Path.Combine(root, "Cities2.exe")) || !File.Exists(Path.Combine(data, "Managed", "Game.dll"))) return false;
        var lines = ReadPrefix(Path.Combine(data, "app.info"), 256).AsSpan().EnumerateLines();
        return lines.MoveNext() && lines.Current.SequenceEqual(Company) &&
            lines.MoveNext() && lines.Current.SequenceEqual(Game);
    }

    private static string? ReadObservedGameRoot(string userData)
    {
        const string userDataLabel = "User data path: ";
        const string gameDataLabel = "Game data path: ";
        var lines = ReadPrefix(StorageLog(userData), 32768).AsSpan().EnumerateLines();
        while (lines.MoveNext())
        {
            if (!lines.Current.EndsWith("  Storage info:", StringComparison.Ordinal)) continue;
            if (!lines.MoveNext()) return null;
            ReadOnlySpan<char> data = lines.Current.TrimStart();
            if (!data.StartsWith(userDataLabel, StringComparison.Ordinal) ||
                !WindowsPath.Equals(userData, NormalizeLocalPath(data[userDataLabel.Length..].ToString()))) return null;
            if (!lines.MoveNext()) return null;
            ReadOnlySpan<char> game = lines.Current.TrimStart();
            if (!game.StartsWith(gameDataLabel, StringComparison.Ordinal)) return null;
            string? root = NormalizeLocalPath(game[gameDataLabel.Length..].ToString());
            return root != null && WindowsPath.Equals(Path.GetFileName(root), GameData) ? Path.GetDirectoryName(root) : null;
        }
        return null;
    }

    private static string StorageLog(string userData) => Path.Combine(userData, "Logs", "FileSystem.log");

    private static string ReadPrefix(string path, int limit)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file, Encoding.UTF8);
            char[] prefix = new char[(int)Math.Min(file.Length, limit)];
            return new string(prefix, 0, reader.ReadBlock(prefix));
        }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    internal static string? NormalizeLocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            Path.GetPathRoot(path)?.Length != 3 || path.AsSpan(2).Contains(':')) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (ArgumentException) { return null; }
        catch (PathTooLongException) { return null; }
    }

    private static IEnumerable<string> RegisteredSteamRoots()
    {
        const string steamGame = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App " + SteamAppId;
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var registration = machine.OpenSubKey(steamGame);
            if (registration?.GetValue("InstallLocation") is string root) yield return root;
        }
    }

    private static string? DefaultGameData()
    {
        // Windows Player resolves its persistent directory through LocalAppDataLow.
        Guid folder = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");
        int result = SHGetKnownFolderPath(in folder, 0x4000, IntPtr.Zero, out IntPtr path);
        try
        {
            string? baseDirectory = result == 0 ? Marshal.PtrToStringUni(path) :
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string? root = NormalizeLocalPath(baseDirectory);
            return root == null ? null : Path.Combine(root, Company, Game);
        }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr token, out IntPtr path);
}

internal sealed record GameInstallTarget(string GameDirectory, string UserDataDirectory)
{
    internal string GameExecutable => Path.Combine(GameDirectory, "Cities2.exe");
    internal string ModsDirectory => Path.Combine(UserDataDirectory, "Mods");
    internal string RemovedLocalModDirectory => Path.Combine(UserDataDirectory, ".skylineslink-removed");

    [SupportedOSPlatform("windows")]
    internal bool HasLocalRemovalRecord() => !GameInstallTargets.IsMissing(RemovedLocalModDirectory);
}
