using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SkylinesLink.Deployment;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Launcher;

// Holds the selected game and Steam session for process creation.
internal sealed class SteamGameLaunchTarget : IDisposable
{
    private const string SteamKey = @"Software\Valve\Steam";
    private static readonly string[] SystemEnvironment =
    [
        "ALLUSERSPROFILE", "CommonProgramFiles", "CommonProgramFiles(x86)", "CommonProgramW6432",
        "HOMEDRIVE", "HOMEPATH", "NUMBER_OF_PROCESSORS", "OS", "PATHEXT", "PROCESSOR_ARCHITECTURE",
        "PROCESSOR_IDENTIFIER", "PROCESSOR_LEVEL", "PROCESSOR_REVISION", "ProgramData", "ProgramFiles", "ProgramFiles(x86)",
        "ProgramW6432", "PUBLIC", "SystemDrive", "TEMP", "TMP", "USERDOMAIN", "USERNAME"
    ];
    private readonly WindowsProcessObservation steam;
    private readonly SteamSession session;
    private readonly FileStream gameFile;

    private SteamGameLaunchTarget(WindowsProcessObservation steam, SteamSession session, FileStream gameFile, string environmentBlock)
    {
        this.steam = steam;
        this.session = session;
        this.gameFile = gameFile;
        EnvironmentBlock = environmentBlock;
    }

    internal string EnvironmentBlock { get; }

    internal static SteamGameLaunchTarget Open(GameInstallTarget installation)
    {
        SteamSession session = ReadSession();
        var steam = WindowsProcessObservation.OpenCandidate(session.ProcessId) ??
            throw new InvalidOperationException("The registered Steam client cannot be observed.");
        FileStream? gameFile = null;
        try
        {
            if (steam.HasExited != false || !StringComparer.OrdinalIgnoreCase.Equals(session.Executable, steam.ReadImagePath()) ||
                !IsCurrentWindowsSession(steam) || steam.HasExited != false)
                throw new InvalidOperationException("The registered Steam session is not the player's running Steam client.");

            CorePackage.RejectReparseAncestors(installation.GameExecutable);
            gameFile = new FileStream(installation.GameExecutable, FileMode.Open, FileAccess.Read, FileShare.Read);
            CorePackage.RejectReparseAncestors(gameFile.Name);
            string environment = BuildEnvironment(installation.GameDirectory, Path.GetDirectoryName(session.Executable)!);
            return new SteamGameLaunchTarget(steam, session, gameFile, environment);
        }
        catch
        {
            gameFile?.Dispose();
            steam.Dispose();
            throw;
        }
    }

    internal FileStream? OpenVerifiedHiddenPlayer()
    {
        // Unity 2022.3.71f1 from the verified Windows game build. Its separate
        // -hideWindow path hides the first main window without parent-mode preference writes.
        const string verifiedSha256 = "1da82d19c9b19b8b923e6018f2caab0d416e84916efba02eb58de9171b40529f";
        string path = Path.Combine(Path.GetDirectoryName(gameFile.Name)!, "UnityPlayer.dll");
        FileStream? player = null;
        try
        {
            CorePackage.RejectReparseAncestors(path);
            player = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            CorePackage.RejectReparseAncestors(player.Name);
            if (Convert.ToHexStringLower(SHA256.HashData(player)) != verifiedSha256) return null;
            var verified = player;
            player = null;
            return verified;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
        finally { player?.Dispose(); }
    }

    internal void RequireSameSessionAndStoppedGame()
    {
        SteamSession current = ReadSession();
        if (steam.HasExited != false || current.ProcessId != session.ProcessId || current.Account != session.Account ||
            !StringComparer.OrdinalIgnoreCase.Equals(current.Executable, session.Executable))
            throw new InvalidOperationException("The Steam session changed before game creation.");
        if (GameInstallTargets.IsGameRunning())
            throw new InvalidOperationException("Cities: Skylines II is already running.");
    }

    private static SteamSession ReadSession()
    {
        using var steam = Registry.CurrentUser.OpenSubKey(SteamKey);
        using var active = steam?.OpenSubKey("ActiveProcess");
        string? executable = GameInstallTargets.NormalizeLocalPath(steam?.GetValue("SteamExe") as string);
        if (executable == null || !Path.GetFileName(executable).Equals("steam.exe", StringComparison.OrdinalIgnoreCase) ||
            active?.GetValue("pid") is not int processId || processId <= 0 ||
            active.GetValue("ActiveUser") is not int account || account == 0)
            throw new InvalidOperationException("An active logged-in Steam session is required.");
        CorePackage.RejectReparseAncestors(executable);
        return new SteamSession(executable, processId, account);
    }

    private static bool IsCurrentWindowsSession(WindowsProcessObservation process)
    {
        using var token = process.OpenUserToken();
        using var owner = new WindowsIdentity(token.DangerousGetHandle());
        using var current = WindowsIdentity.GetCurrent();
        return owner.User is { } ownerSid && current.User is { } currentSid && ownerSid.Equals(currentSid) &&
            ReadSessionId(token) == ReadSessionId(current.AccessToken);
    }

    private static uint ReadSessionId(SafeAccessTokenHandle token)
    {
        const int tokenSessionId = 12;
        if (!GetTokenInformation(token, tokenSessionId, out uint sessionId, sizeof(uint), out _))
            throw new Win32Exception();
        return sessionId;
    }

    internal static string BuildEnvironment(string gameDirectory, string steamDirectory)
    {
        var values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in SystemEnvironment)
        {
            string? value = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrWhiteSpace(value)) values.Add(key, value);
        }
        values["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        values["windir"] = values["SystemRoot"];
        values["USERPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        values["LOCALAPPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        values["APPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (string key in new[] { "SystemRoot", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "TEMP", "TMP" })
            if (!values.TryGetValue(key, out string? value) || string.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException("The Windows game environment is incomplete.");

        string windows = values["SystemRoot"];
        values["PATH"] = string.Join(';', gameDirectory, steamDirectory, Path.Combine(windows, "System32"),
            windows, Path.Combine(windows, "System32", "Wbem"));
        values["SteamAppId"] = GameInstallTargets.SteamAppId;
        values["SteamGameId"] = GameInstallTargets.SteamAppId;
        var block = new System.Text.StringBuilder();
        foreach (var entry in values) block.Append(entry.Key).Append('=').Append(entry.Value).Append('\0');
        return block.Append('\0').ToString();
    }

    public void Dispose()
    {
        try { gameFile.Dispose(); }
        finally { steam.Dispose(); }
    }

    private readonly record struct SteamSession(string Executable, int ProcessId, int Account);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out uint information, uint size, out uint returned);
}
