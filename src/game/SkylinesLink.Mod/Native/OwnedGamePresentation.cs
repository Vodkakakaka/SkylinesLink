#if SKYLINESLINK_INTEGRATION_PROBE
using System;
using System.Diagnostics;
using System.Globalization;
using Colossal.Core;
using Game.SceneFlow;
using Newtonsoft.Json.Linq;
using SkylinesLink.Mod.Runtime;
using SkylinesLink.Shared.Processes;
using UnityApplication = UnityEngine.Application;

namespace SkylinesLink.Mod.Native
{
    // Private trial only. This owner has no World, connection or file IO.
    // Its updater belongs to the requested process, including after probe shutdown.
    internal sealed class OwnedGamePresentation
    {
        private const int MaxHandoffAttempts = 3;
        private readonly string runId, processStart;
        private readonly int processId;
        private readonly MenuProbeWindowCloak window;
        private readonly GamePresentationOverrides overrides = new GamePresentationOverrides(GameLaunchMode.HideWindow | GameLaunchMode.LowPower);
        private Guid updater;
        private bool registrationConfirmed;
        private bool modStopped, quitting, runtimePolicyHeld, runtimeVerified, discoveryComplete;
        private int handoffAttempts;
        private string? firstFrameLimitReadbackUtc;
        private int? maintenanceFrame;
        private string? discoveryIssue;
        private string? observationFailure;

        internal OwnedGamePresentation(string runId, int processId, string processStart)
        {
            RequireMainThread();
            if (!IntegrationProbeLaunch.TryReadRunId(Environment.GetCommandLineArgs(), out string launchedRun)
                || launchedRun != runId) throw new InvalidOperationException("PRESENTATION_LAUNCH_IDENTITY");
            using (var process = Process.GetCurrentProcess())
                if (process.Id != processId || Utc(process.StartTime.ToUniversalTime()) != processStart)
                    throw new InvalidOperationException("PRESENTATION_PROCESS_IDENTITY");
            this.runId = runId; this.processId = processId; this.processStart = processStart;
            window = new MenuProbeWindowCloak(processId, () => !ObserveQuitting() && GameManager.instance != null);
        }

        internal void Start()
        {
            RequireMainThread();
            if (updater != Guid.Empty || MainThreadDispatcher.GetUpdaterGuid(Tick) != Guid.Empty)
                throw new InvalidOperationException("PRESENTATION_UPDATER_ALREADY_OWNED");
            try { updater = MainThreadDispatcher.RegisterUpdater(Tick); }
            catch { updater = MainThreadDispatcher.GetUpdaterGuid(Tick); registrationConfirmed = updater != Guid.Empty; throw; }
            if (updater == Guid.Empty)
            {
                updater = MainThreadDispatcher.GetUpdaterGuid(Tick);
                registrationConfirmed = updater != Guid.Empty;
                throw new InvalidOperationException("PRESENTATION_UPDATER_UNCONFIRMED");
            }
            registrationConfirmed = MainThreadDispatcher.GetUpdaterGuid(Tick) == updater;
            if (!registrationConfirmed) throw new InvalidOperationException("PRESENTATION_UPDATER_UNCONFIRMED");
        }

        internal bool Matches(string requestedRun, int requestedPid, string requestedStart) =>
            !modStopped && requestedRun == runId && requestedPid == processId && requestedStart == processStart;
        internal bool QualifiedForExperiment => !quitting && !modStopped && observationFailure == null
            && runtimeVerified && window.Qualified && overrides.Audio!.Qualified && overrides.Graphics!.Qualified;
        internal int WindowCount => discoveryComplete ? window.WindowCount : 0;
        private bool CleanupOutstanding => window.CleanupOutstanding || overrides.CleanupOutstanding;
        private bool HandoffRestorePending => CleanupOutstanding && handoffAttempts < MaxHandoffAttempts;

        internal bool ReadAllNativeWindowsHidden()
        {
            RequireMainThread();
            return !quitting && !window.ForegroundHandoff && observationFailure == null &&
                window.ReadAllNativeHidden(discoveryComplete);
        }

        internal void ModStopped()
        {
            RequireMainThread();
            modStopped = true;
            // A live Mod stop is not a verified player handoff. Retain the owner
            // and its real responsibility; no old settings snapshot is restored.
            try { ObserveQuitting(); }
            catch (Exception) { observationFailure = "presentationObservationUnavailable"; }
        }

        private bool Tick()
        {
            Refresh();
            if (!quitting && (!window.ForegroundHandoff || HandoffRestorePending)) return false;
            Guid actual = MainThreadDispatcher.GetUpdaterGuid(Tick);
            if (actual != Guid.Empty)
            {
                try { MainThreadDispatcher.UnregisterUpdater(actual); }
                catch { if (MainThreadDispatcher.GetUpdaterGuid(Tick) != Guid.Empty) throw; }
            }
            if (MainThreadDispatcher.GetUpdaterGuid(Tick) != Guid.Empty)
                throw new InvalidOperationException("PRESENTATION_UPDATER_RETAINED");
            updater = Guid.Empty; registrationConfirmed = false;
            return false;
        }

        internal void Refresh(bool allowMaintenance = true)
        {
            RequireMainThread();
            // GameManager sets Quitting before disposing Mods/Worlds. From that
            // boundary onward no Show/Hide/cloak/uncloak/runtime restore occurs.
            try
            {
                if (ObserveQuitting() || window.ForegroundHandoff && (!allowMaintenance || !HandoffRestorePending)) return;
                if (!registrationConfirmed || MainThreadDispatcher.GetUpdaterGuid(Tick) != updater)
                {
                    runtimeVerified = false;
                    observationFailure = "presentationUpdaterUnconfirmed";
                    return;
                }
                int frame = UnityEngine.Time.frameCount;
                bool maintenance = allowMaintenance && maintenanceFrame != frame;
                if (window.ForegroundHandoff)
                {
                    if (maintenance) RestoreHandoff(frame);
                    return;
                }
                observationFailure = null;
                if (maintenance)
                {
                    // Frame identity coalesces scheduling only. It does not make
                    // Win32 observations atomic or grant a time-based validity.
                    maintenanceFrame = frame;
                    discoveryComplete = window.Discover(out discoveryIssue);
                }
                window.Observe(discoveryComplete, discoveryIssue, maintenance, !modStopped);
                if (ObserveQuitting()) return;
                if (window.ForegroundHandoff)
                {
                    RestoreHandoff(frame);
                    return;
                }
                if (maintenance)
                {
                    runtimeVerified = false; runtimePolicyHeld = true;
                    overrides.Hold(GameManager.instance);
                }
                if (!discoveryComplete) observationFailure = discoveryIssue;
                runtimeVerified = runtimePolicyHeld && overrides.FramePolicyApplied;
                if (runtimeVerified && firstFrameLimitReadbackUtc == null)
                    firstFrameLimitReadbackUtc = Utc(DateTime.UtcNow);
            }
            catch (Exception)
            {
                // Presentation diagnostics do not cancel native drain or deny
                // normal Quit. In particular, a read failure does not Release a
                // healthy native-visible cloaked window back to SW_HIDE.
                runtimeVerified = false;
                discoveryComplete = false; discoveryIssue = "presentationObservationUnavailable";
                observationFailure = "presentationObservationUnavailable";
            }
        }

        private void RestoreHandoff(int frame)
        {
            handoffAttempts++;
            maintenanceFrame = frame;
            runtimeVerified = runtimePolicyHeld = false;
            bool unavailable = false;
            try { window.RestoreForegroundStyle(); }
            catch (Exception) { unavailable = true; }
            try { overrides.Release(GameManager.instance, foregroundFrameRate: 80); }
            catch (Exception) { unavailable = true; }
            observationFailure = unavailable ? "foregroundRestoreUnavailable" : CleanupOutstanding ? "foregroundRestoreIncomplete" : null;
        }

        private bool ObserveQuitting()
        {
            if (quitting) return true;
            var manager = GameManager.instance;
            if (manager != null && (manager.state == GameManager.State.Quitting || manager.state == GameManager.State.Terminated))
                quitting = true;
            return quitting;
        }

        internal JObject Read()
        {
            RequireMainThread();
            JObject value = window.Read();
            if (quitting) value["state"] = "quitting";
            else if (window.ForegroundHandoff) value["state"] = "foregroundHandoff";
            else if (observationFailure != null) value["state"] = "unavailable";
            else if (modStopped) value["state"] = "retainedAfterModStop";
            else if (window.Qualified && (!runtimeVerified || !overrides.Audio!.Qualified || !overrides.Graphics!.Qualified)) value["state"] = "policyPending";
            value["lifetimeScope"] = "ownedGameInstancePrivateTrial";
            value["experimentQualified"] = QualifiedForExperiment;
            value["instancePolicyRetained"] = !window.ForegroundHandoff;
            value["updaterRetained"] = updater != Guid.Empty;
            value["modStopped"] = modStopped;
            value["normalQuitObserved"] = quitting;
            value["runtimePolicyHeld"] = runtimePolicyHeld;
            value["firstFrameLimitReadbackUtc"] = (JToken?)firstFrameLimitReadbackUtc;
            if (!quitting)
            {
                value["unityRenderedFrames"] = UnityEngine.Time.renderedFrameCount;
                value["unityRealtimeSeconds"] = UnityEngine.Time.realtimeSinceStartupAsDouble;
            }
            value["audio"] = overrides.Audio!.Read();
            value["graphics"] = overrides.Graphics!.Read(!quitting);
            value["discoveryComplete"] = discoveryComplete;
            value["maintenanceFrame"] = maintenanceFrame.HasValue ? new JValue(maintenanceFrame.Value) : JValue.CreateNull();
            value["cleanupOutstanding"] = CleanupOutstanding;
            value["observationFailure"] = observationFailure == null ? JValue.CreateNull() : new JValue(observationFailure);
            return value;
        }

        private static string Utc(DateTime value) => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        private static void RequireMainThread()
        { if (!MainThreadDispatcher.isMainThread) throw new InvalidOperationException("Presentation requires the game main thread."); }

    }
}
#endif
