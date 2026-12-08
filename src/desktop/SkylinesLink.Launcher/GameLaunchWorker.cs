using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SkylinesLink.Deployment;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Launcher;

// The caller runs this outside the Host Job.
internal static class GameLaunchWorker
{
    internal static void RunInstalled(GameLaunchIdentity identity, string token, GameLaunchMode mode, Action<GameLaunchReply> acknowledge)
    {
        if (GameInstallTargets.IsGameRunning())
        {
            acknowledge(new(GameLaunchState.GameAlreadyRunning));
            return;
        }
        bool hide = (mode & GameLaunchMode.HideWindow) != 0;
        var installation = GameInstallTargets.ResolveSteamLaunch(allowWithoutObservedData: !hide);
        if (installation == null)
        {
            acknowledge(new(GameLaunchState.GameTargetUnverified));
            return;
        }
        Run(identity, token, mode, installation.GameExecutable, installation.GameDirectory,
            hide ? ["--noSplash"] : [], installation, acknowledge);
    }

    internal static (bool Attached, bool HandedOff, uint? ExitCode) Run(GameLaunchIdentity identity,
        string token, GameLaunchMode mode, string executable, string directory, IReadOnlyList<string> arguments) =>
        Run(identity, token, mode, executable, directory, arguments, null, null);

    private static (bool Attached, bool HandedOff, uint? ExitCode) Run(GameLaunchIdentity identity,
        string token, GameLaunchMode mode, string executable, string directory, IReadOnlyList<string> arguments,
        GameInstallTarget? installation, Action<GameLaunchReply>? acknowledge)
    {
        bool hide = (mode & GameLaunchMode.HideWindow) != 0;
        using var decision = hide ? CreateSignal(EventResetMode.ManualReset, GameLaunchReceipt.AttachmentEventName(identity.RequestId)) : null;
        using var handoff = hide ? CreateSignal(EventResetMode.AutoReset, GameLaunchReceipt.HandoffEventName(identity.RequestId)) : null;
        GameWindowStartup? startup = null;
        WindowsProcessObservation? visible = null;
        FileStream? attachmentWriter = null;
        FileStream? verifiedPlayer = null;
        uint visiblePid = 0;
        try
        {
            using (var target = installation == null ? null : SteamGameLaunchTarget.Open(installation))
            using (var creationSlot = target == null ? null : GameInstallTargets.AcquireCreationSlot())
            {
                if (installation?.HasLocalRemovalRecord() == true)
                {
                    acknowledge?.Invoke(new(GameLaunchState.LocalModRemoved));
                    return default;
                }
                CorePackage.RequireNoPendingLocalUpdate(CorePackage.EnvironmentRoot(identity.Environment));
                using var package = CorePackage.OpenActive(identity.Environment);
                if (target?.IsGameStoppedInSameSession() == false)
                {
                    acknowledge?.Invoke(new(GameLaunchState.GameAlreadyRunning));
                    return default;
                }
                using var authority = GameLaunchAuthority.Claim(package, identity, token, mode);
                if (hide)
                {
                    verifiedPlayer = target?.OpenVerifiedHiddenPlayer();
                    if (target != null && verifiedPlayer == null)
                    {
                        authority.RecordNotStarted();
                        acknowledge?.Invoke(new(GameLaunchState.HiddenStartupUnavailable));
                        return (false, false, null);
                    }
                    try { startup = new GameWindowStartup(); }
                    catch
                    {
                        authority.RecordNotStarted();
                        throw;
                    }
                    startup.StartClaimed(authority, executable, directory, arguments, target?.EnvironmentBlock);
                    attachmentWriter = authority.TakeAttachmentReceipt();
                }
                else
                {
                    var command = IndependentProcess.GameCommand(executable, arguments, authority.RequestId);
                    visible = IndependentProcess.StartClaimed(authority, executable, directory, command, out visiblePid,
                        environmentBlock: target?.EnvironmentBlock);
                    authority.RecordReleased();
                }
            }
            acknowledge?.Invoke(new GameLaunchReply(GameLaunchState.Created, startup?.ProcessId ?? visiblePid,
                startup?.CreationTime ?? visible!.CreationTime));
            if (startup == null) return (false, false, null);
            bool candidateOffered = false;
            while (!startup.WaitForExit(0))
            {
                var attachment = startup.ObserveAttachment();
                if (attachment == GameLaunchAttachment.Unconfirmed)
                {
                    if (!candidateOffered && startup.AttachedWindow != IntPtr.Zero)
                    {
                        decision!.Set();
                        candidateOffered = true;
                    }
                    if (startup.WaitForExit(125)) break;
                    continue;
                }
                // Unity has either created its window or supplied a terminal startup outcome.
                verifiedPlayer?.Dispose();
                verifiedPlayer = null;
                RecordAttachment(ref attachmentWriter, attachment);
                if (startup.AttachedWindow != IntPtr.Zero)
                {
                    bool handedOff = startup.WaitForHandoffOrExit(decision!, handoff!);
                    return (attachment == GameLaunchAttachment.Attached, handedOff, handedOff ? null : startup.ReadExit().ExitCode);
                }
                if (attachment == GameLaunchAttachment.VisibleStartupWindow) startup.TryCloseStartupErrorDialog();
                decision!.Set();
                startup.WaitForExit(Timeout.Infinite);
                return (false, false, startup.ReadExit().ExitCode);
            }
            // A queued show event can outlive the window and even the process.
            // Preserve its observed outcome before dropping the last handle.
            RecordAttachment(ref attachmentWriter, startup.ObserveAttachment());
            decision!.Set();
            return (false, false, startup.ReadExit().ExitCode);
        }
        catch (Exception error)
        {
            decision?.Set();
            if (startup is { ProcessId: > 0 } || visiblePid != 0 || error is IndependentProcess.UnconfirmedCreationException)
            {
                acknowledge?.Invoke(GameLaunchReply.Unknown);
                if (startup is { ProcessId: > 0 }) startup.WaitForExit(Timeout.Infinite);
            }
            throw;
        }
        finally
        {
            using (startup)
            using (visible)
            using (verifiedPlayer)
                attachmentWriter?.Dispose();
        }
    }

    private static void RecordAttachment(ref FileStream? receipt, GameLaunchAttachment attachment)
    {
        if (receipt == null || attachment == GameLaunchAttachment.Unconfirmed) return;
        using var writer = receipt;
        receipt = null;
        try
        {
            GameLaunchReceipt.WriteAttachment(writer, attachment);
            writer.Flush(flushToDisk: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A missing observation must not prevent the native handoff.
        }
    }

    private static EventWaitHandle CreateSignal(EventResetMode mode, string name)
    {
        var signal = new EventWaitHandle(false, mode, name,
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out bool created);
        if (created) return signal;
        signal.Dispose();
        throw new InvalidOperationException("A launch event already exists.");
    }
}
