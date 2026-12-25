using System;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Core;
using Game;
using Game.SceneFlow;
using Game.Settings;
using Game.UI.InGame;
using Game.UI.Menu;
using Newtonsoft.Json.Linq;
using SkylinesLink.Contracts;
using SkylinesLink.Mod.Connection;
using SkylinesLink.Shared.Processes;
using Unity.Entities;
using UnityEngine;
using UnityApplication = UnityEngine.Application;

namespace SkylinesLink.Mod.Native
{
    internal sealed class GameLaunchPresentationSession
    {
        private readonly IntPtr startup;
        private readonly uint processId;
        private readonly Guid request;
        private readonly Action<string>? report;
        private EventWaitHandle? decision;
        private QuietGameWindow? window;
        private string? attachmentIssue;
        private readonly GamePresentationOverrides overrides;
        private PresentationRead? pendingRead;
        private volatile bool ended;
        private Func<Action, bool>? releaseGrant;
        private volatile string? releaseStatus;
        private bool releaseRequested;
        private GraphicsSettings? observedGraphics;
        private int releaseAttempts;

        private GameLaunchPresentationSession(VerifiedGameLaunch launch, IntPtr startup, uint processId,
            EventWaitHandle? decision, Action<string>? report)
        {
            this.startup = startup; this.processId = processId; request = launch.RequestId; this.decision = decision; this.report = report;
            overrides = new GamePresentationOverrides(launch.Mode);
        }

        internal static GameLaunchPresentationSession? Start(VerifiedGameLaunch? verifiedLaunch, Action<string>? report)
        {
            if (verifiedLaunch is not { } launch || launch.Mode == GameLaunchMode.None) return null;
            EventWaitHandle? signal = null;
            try
            {
                if (!MainThreadDispatcher.isMainThread) throw new InvalidOperationException("Presentation requires the game main thread.");
                var startup = IntPtr.Zero;
                uint pid = 0;
                if ((launch.Mode & GameLaunchMode.HideWindow) != 0)
                {
                    startup = QuietGameWindow.ReadStartupArgument(Environment.GetCommandLineArgs());
                    if (startup == IntPtr.Zero ||
                        !EventWaitHandle.TryOpenExisting(GameLaunchReceipt.AttachmentEventName(launch.RequestId), EventWaitHandleRights.Synchronize, out signal))
                        throw new InvalidOperationException("The hidden window attachment is unavailable.");
                    using var process = Process.GetCurrentProcess();
                    pid = checked((uint)process.Id);
                }
                var session = new GameLaunchPresentationSession(launch, startup, pid, signal, report);
                if (MainThreadDispatcher.RegisterUpdater(session.Tick) != Guid.Empty)
                {
                    signal = null; // the updater owns the wait handle
                    return session;
                }
                Report(report, "SkylinesLink launch presentation unavailable.");
            }
            catch (Exception error) { Report(report, "SkylinesLink launch presentation unavailable: " + error.GetType().Name); }
            finally { signal?.Dispose(); }
            return null;
        }

        internal string RequestRelease(Guid requestId, Func<Action, bool> commit)
        {
            if (requestId != request) return "unavailable";
            if (releaseStatus is string finished) return finished;
            Interlocked.CompareExchange(ref releaseGrant, commit, null);
            if (releaseStatus is string completed)
            {
                Interlocked.Exchange(ref releaseGrant, null);
                return completed;
            }
            return "pending";
        }

        internal DeferredCapabilityRead? RequestRead(Guid requestId)
        {
            if (requestId != request) return null;
            if (ended) return DeferredCapabilityRead.Immediate(Encode(NewResult(releaseStatus!)));
            var read = new PresentationRead(this);
            if (Interlocked.CompareExchange(ref pendingRead, read, null) != null)
                throw new CapabilityFailure("BUSY", "当前启动模式已有待处理采样。");
            if (ended && Interlocked.CompareExchange(ref pendingRead, null, read) == read)
                read.Result.TrySetResult(Encode(NewResult(releaseStatus!)));
            return new DeferredCapabilityRead(read.Result.Task, read);
        }

        // The dispatcher owns this updater while the game owns its presentation.
        // True tells the dispatcher to remove this registration after the callback.
        private bool Tick()
        {
            var manager = GameManager.instance;
            bool complete = Advance(manager);
            var read = Volatile.Read(ref pendingRead);
            if (read != null && Interlocked.CompareExchange(ref pendingRead, null, read) == read && !read.Result.Task.IsCompleted)
            {
                try { read.Result.TrySetResult(Encode(Capture(manager))); }
                catch (Exception error)
                {
                    Report(report, "SkylinesLink presentation sample unavailable: " + error.GetType().Name);
                    read.Result.TrySetResult(Encode(NewResult("unavailable")));
                }
            }
            return complete;
        }

        private bool Advance(GameManager? manager)
        {
            if (manager?.state == GameManager.State.Quitting || manager?.state == GameManager.State.Terminated)
                return Complete("unavailable");
            if (releaseAttempts == 0)
            {
                ObserveAttachment();
                try
                {
                    if (startup == IntPtr.Zero && overrides.Graphics != null && !releaseRequested && observedGraphics == null &&
                        manager?.settings?.graphics is { } graphics)
                    {
                        graphics.onSettingsApplied += OnGraphicsApplied;
                        observedGraphics = graphics;
                    }
                    // Do not release while the worker can still observe the initial show.
                    // If its window has gone, the game still owns the cloaked HWND and can release it.
                    if (decision == null && Volatile.Read(ref releaseGrant) != null &&
                        (window == null || !QuietGameWindow.StartupObservationPending(startup)))
                    {
                        var grant = Interlocked.Exchange(ref releaseGrant, null);
                        if (startup != IntPtr.Zero && window?.OnWindowThread != true)
                            grant?.Invoke(() => releaseStatus = "unavailable");
                        else grant?.Invoke(() => releaseRequested = true);
                    }
                }
                catch (Exception error) { Report(report, "SkylinesLink presentation release admission failed: " + error.GetType().Name); }
                try
                {
                    // Start this launch's process-local policy while the worker
                    // still owns the window decision. A failed attachment takes
                    // the same restoration path as a lost hidden window.
                    if (!releaseRequested && (decision != null || startup == IntPtr.Zero || window?.IsStillHidden() == true))
                    {
                        overrides.Hold(manager);
                        return false;
                    }
                }
                catch (Exception error) { Report(report, "SkylinesLink quiet presentation stopped: " + error.GetType().Name); }
            }

            releaseAttempts++;
            try
            {
                overrides.Release(manager);
                if (!overrides.CleanupOutstanding)
                {
                    if (!releaseRequested) return Complete("unavailable", notifyDetached: true);
                    if (window == null) return Complete("released");
                    if (window.TryHandoff()) return Complete("released", notifyDetached: true);
                    return Complete(window.HandoffAttempted ? "outcome-unknown" : "unavailable", notifyDetached: true);
                }
            }
            catch (Exception error)
            {
                if (window?.HandoffAttempted == true)
                {
                    Report(report, "SkylinesLink window handoff failed: " + error.GetType().Name);
                    return Complete("outcome-unknown", notifyDetached: true);
                }
            }
            if (releaseAttempts < 3) return false;
            Report(report, "SkylinesLink presentation restore incomplete.");
            return Complete("restore-incomplete", notifyDetached: true);
        }

        private void OnGraphicsApplied(Setting setting)
        {
            // The native event precedes the actual setting writes. Only mark
            // the release here; the next updater runs after that apply.
            try
            {
                var manager = GameManager.instance;
                if (!MainThreadDispatcher.isMainThread || !UnityApplication.isFocused ||
                    manager is not { state: GameManager.State.WorldReady, isGameLoading: false } ||
                    !ReferenceEquals(setting, manager.settings?.graphics) ||
                    World.DefaultGameObjectInjectionWorld is not { IsCreated: true } world)
                    return;

                if (manager.gameMode == GameMode.MainMenu
                    ? world.GetExistingSystemManaged<MenuUISystem>()?.activeScreen == MenuUISystem.MenuScreen.Options
                    : world.GetExistingSystemManaged<GameScreenUISystem>()?.activeScreen == GameScreenUISystem.GameScreen.Options)
                    releaseRequested = true;
            }
            catch (Exception error) { Report(report, "SkylinesLink graphics handoff observation failed: " + error.GetType().Name); }
        }

        private void ObserveAttachment()
        {
            var pending = decision;
            if (pending == null) return;
            try
            {
                if (!pending.WaitOne(0)) return;
                decision = null;
                window = QuietGameWindow.TryHold(startup, processId, out var rejection);
                if (QuietGameWindow.ReadStartupOutcome(startup) == GameLaunchAttachment.VisibleStartupWindow)
                {
                    attachmentIssue = nameof(GameLaunchAttachment.VisibleStartupWindow);
                    Report(report, "SkylinesLink observed a visible top-level window during startup.");
                }
                else if (window == null)
                {
                    attachmentIssue = rejection;
                    Report(report, "SkylinesLink attachment ended without a verified game window: " + rejection + ".");
                }
            }
            catch (Exception error)
            {
                decision = null;
                attachmentIssue = "AttachmentObservationFailed";
                Report(report, "SkylinesLink quiet presentation unavailable: " + error.GetType().Name);
            }
            finally { if (decision == null) pending.Dispose(); }
        }

        private bool Complete(string status, bool notifyDetached = false)
        {
            if (observedGraphics != null)
            {
                observedGraphics.onSettingsApplied -= OnGraphicsApplied;
                observedGraphics = null;
            }
            decision?.Dispose();
            decision = null;
            releaseStatus = status;
            ended = true;
            Interlocked.Exchange(ref releaseGrant, null);
            try
            {
                if (notifyDetached && window?.IsReleased() == true &&
                    EventWaitHandle.TryOpenExisting(GameLaunchReceipt.HandoffEventName(request), EventWaitHandleRights.Modify, out var signal))
                {
                    using (signal) signal!.Set();
                }
            }
            catch (Exception error) { Report(report, "SkylinesLink window handoff notification unavailable: " + error.GetType().Name); }
            return true;
        }

        private GameLaunchPresentationResult Capture(GameManager? manager)
        {
            if (ended) return NewResult(releaseStatus!);
            var result = NewResult(releaseAttempts != 0 ? "restoring" : decision != null ? "attaching" : "holding");
            result.SampledAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            result.WindowHidden = window != null ? window.ReadHidden() :
                QuietGameWindow.ReadVisibleTopLevelWindow(processId) == true ? false : (bool?)null;
            if (overrides.Audio != null)
            {
                try
                {
                    result.RunInBackground = UnityApplication.runInBackground;
                    float volume = AudioListener.volume;
                    if (volume >= 0f && volume <= 1f) result.ListenerVolume = volume;
                }
                catch (Exception error) { Report(report, "SkylinesLink audio sample unavailable: " + error.GetType().Name); }
            }
            if (overrides.Graphics != null)
            {
                try
                {
                    result.TargetFrameRate = UnityApplication.targetFrameRate;
                    int vSync = QualitySettings.vSyncCount;
                    if (vSync >= 0) result.VSyncCount = vSync;
                }
                catch (Exception error) { Report(report, "SkylinesLink frame policy sample unavailable: " + error.GetType().Name); }
                (result.CloudsOff, result.CascadeShadowsOff, result.SsaoOff, result.SsgiOff, result.SsrOff) =
                    overrides.Graphics.ReadEffective(manager);
            }
            return result;
        }

        private GameLaunchPresentationResult NewResult(string stage) => new GameLaunchPresentationResult
        {
            RequestId = request.ToString("N"),
            Stage = stage,
            AttachmentIssue = attachmentIssue,
            HideWindowRequested = overrides.Audio != null,
            LowPowerRequested = overrides.Graphics != null
        };

        private static JToken Encode(GameLaunchPresentationResult result) => ContractCodec.EncodeGameLaunchPresentationResult(result);

        private sealed class PresentationRead : IDisposable
        {
            private readonly GameLaunchPresentationSession owner;
            internal readonly TaskCompletionSource<JToken> Result =
                new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal PresentationRead(GameLaunchPresentationSession owner) { this.owner = owner; }
            public void Dispose()
            {
                Interlocked.CompareExchange(ref owner.pendingRead, null, this);
                Result.TrySetCanceled();
            }
        }

        private static void Report(Action<string>? report, string message)
        {
            try { report?.Invoke(message); }
            catch (Exception) { }
        }
    }
}
