using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using SkylinesLink.Application.Operations;
using SkylinesLink.Deployment;
using SkylinesLink.Shared.Installation;
using SkylinesLink.Shared.Processes;
using static SkylinesLink.Launcher.LauncherDiagnostics;

namespace SkylinesLink.Launcher;

internal static class LocalAccessCommand
{
    internal static async Task<int> RunAsync(string environment, string profile, string[] args)
    {
        AccessAction? action = args switch
        {
            ["authorize-local-read"] => AccessAction.FirstRead,
            ["authorize-local-control"] => AccessAction.FirstControl,
            ["set-local-access", "read"] => AccessAction.Read,
            ["set-local-access", "control"] => AccessAction.Control,
            ["set-local-access", "revoke"] => AccessAction.Revoke,
            ["reconnect"] => AccessAction.Reconnect,
            _ => null,
        };
        if (action is null && args is not ["connection-status"])
            return Failure(2, "arguments", "INVALID_ARGUMENTS",
                "Select the profile and environment before the command. Only set-local-access accepts read, control or revoke.");

        try
        {
            using var package = CorePackage.OpenActive(environment);
            if (action is null)
            {
                package.RequireSupportedContract();
                return await ConnectionStatusAsync(package, environment, profile);
            }
            return await ApplyAsync(package, environment, profile, action.Value);
        }
        catch (Exception error) when (IsInstallationError(error))
        {
            return InstallationFailure("installation", error);
        }
    }

    private static async Task<int> ApplyAsync(CorePackage package, string environment, string profile, AccessAction action)
    {
        LocalAccessSetup.Outcome setup;
        int processId;
        try
        {
            setup = LocalAccessSetup.Prepare(package, environment, profile,
                Environment.ProcessPath ?? throw new InvalidOperationException(), action.RequestedScope(), action.IsFirstUse(), out processId);
        }
        catch (ProfileLimitException) { return ProfileLimit(); }
        catch (HistoryReadException error) when (error.Code == HistoryReadCode.AuthorityBusy)
        {
            return Busy();
        }
        catch (HistoryReadException)
        {
            return Failure(1, "connection", "CONNECTION_UNAVAILABLE", "Check --cli connection-status and preserve the original records.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return await VerifyAsync(package, environment, profile, action, acknowledged: false);
        }
        switch (setup)
        {
            case LocalAccessSetup.Outcome.Busy: return Busy();
            case LocalAccessSetup.Outcome.UpdateIncomplete: return IncompleteUpdate();
            case LocalAccessSetup.Outcome.CoreMismatch:
                return Failure(1, "installation", "CORE_MISMATCH", "Use the fixed Launcher from the active Core release.");
            case LocalAccessSetup.Outcome.MultipleGames:
                return Failure(1, "connection", "GAME_AMBIGUOUS", "Identify the intended game before changing access.");
            case LocalAccessSetup.Outcome.NotRunning:
                return Failure(1, "connection", "GAME_NOT_RUNNING", "This command requires the running game with SkylinesLink loaded.");
            case LocalAccessSetup.Outcome.SetupRequired:
                return Failure(1, "connection", "CONNECTION_NOT_CONFIGURED", "Check --cli connection-status before requesting initial access.");
            case LocalAccessSetup.Outcome.CheckJournal:
                return Failure(1, "connection", "JOURNAL_CHECK_REQUIRED",
                    "Preserve the existing records. The matching game mod must check them during first-use setup.");
            case LocalAccessSetup.Outcome.PendingFirstUse:
                return Failure(1, "connection", "FIRST_USE_PENDING", "Select the existing first profile. Other profiles can be added after the first game connection.");
            case LocalAccessSetup.Outcome.ExistingConnection:
                return Existing();
            case LocalAccessSetup.Outcome.Applied:
                return await VerifyAsync(package, environment, profile, action, acknowledged: true);
            case LocalAccessSetup.Outcome.GameRunning:
                var reply = await SendAsync(environment, processId, "Cities2.exe", action, profile);
                switch (reply)
                {
                    case AccessResult.AlreadyConfigured: return Existing();
                    case AccessResult.Busy: return Busy();
                    case AccessResult.ProfileLimit: return ProfileLimit();
                    case AccessResult.Denied:
                        return Failure(1, "connection", "CONNECTION_DENIED", "Check the installed Launcher and the loaded mod version.");
                    case AccessResult.NotConnected:
                        return Failure(1, "connection", "CONNECTION_UNAVAILABLE", action == AccessAction.Reconnect
                            ? "Verify that the matching mod is loaded for this environment before reconnecting."
                            : "Check the loaded mod and run --cli reconnect before changing access.");
                    default: return await VerifyAsync(package, environment, profile, action, reply == AccessResult.Applied);
                }
            default: throw new InvalidOperationException("Unknown local access outcome.");
        }
    }

    // A lost reply can leave the requested grant on disk. Surface that observation
    // without claiming what caused it, resubmitting or treating the service as live.
    internal static async Task<int> VerifyAsync(CorePackage package, string environment, string profile,
        AccessAction action, bool acknowledged)
    {
        LocalAccessStatus observed;
        try { observed = await LocalAccessSetup.InspectAsync(package, environment, profile); }
        catch (Exception error) when (IsAccessReadError(error)) { return Unconfirmed(); }
        if (!acknowledged) return Unconfirmed(observed);
        GrantScope? requested = action.RequestedScope();
        if (action == AccessAction.Reconnect && observed.Status != "configured")
            return Failure(1, "connection", "PROFILE_NOT_AUTHORIZED", "Check --cli connection-status. Reconnecting grants no access.");
        if (requested.HasValue && (observed.Scope != requested.Value || action.IsFirstUse() && observed.Http ||
            requested == GrantScope.None && observed.Status is not ("revoked" or "profile_missing"))) return Unconfirmed(observed);
        Emit(json =>
        {
            json.WriteBoolean("ok", true);
            json.WriteStartObject("result");
            json.WriteString("status", action == AccessAction.Reconnect ? "service_running" : "applied");
            if (requested.HasValue)
                json.WriteString("scope", requested switch { GrantScope.Read => "read", GrantScope.None => "revoked", _ => "control" });
            json.WriteEndObject();
        });
        return 0;
    }

    private static int ProfileLimit() => Failure(1, "connection", "PROFILE_LIMIT",
        $"This environment already has {AuthorizationState.MaximumProfiles} profiles. Select an existing profile.");

    private static int Busy() => Failure(1, "connection", "CONNECTION_BUSY", "Wait for the current launch, installation or connection change to finish.");

    private static int Existing() => Failure(1, "connection", "CONNECTION_EXISTS",
        "First-use setup preserves existing authorization. Run --cli connection-status for the selected profile.");

    private static int Unconfirmed(LocalAccessStatus? observed = null) => Failure(1, "connection", "ACCESS_UNCONFIRMED",
        "Check --cli connection-status and system.context before requesting another change.", observed);

    internal static async Task<AccessResult> SendAsync(string environment, int processId, string expectedImage, AccessAction action, string profile)
    {
        bool submitted = false;
        try
        {
            using var game = WindowsProcessObservation.OpenCandidate(processId);
            if (game == null || !string.Equals(Path.GetFileName(game.ReadImagePath()), expectedImage, StringComparison.OrdinalIgnoreCase))
                return AccessResult.Denied;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            using var pipe = new NamedPipeClientStream(".", LocalAccessProtocol.PipeName(environment, processId), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(2000, timeout.Token);
            if (!GameLaunchWire.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server) ||
                server != processId || game.HasExited != false)
                return AccessResult.Denied;
            submitted = true;
            await pipe.WriteAsync(LocalAccessProtocol.Encode(action, profile), timeout.Token);
            byte[] reply = new byte[1];
            await pipe.ReadExactlyAsync(reply, timeout.Token);
            return (AccessResult)reply[0];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException)
        {
            return submitted ? AccessResult.Unconfirmed : AccessResult.NotConnected;
        }
    }
}
