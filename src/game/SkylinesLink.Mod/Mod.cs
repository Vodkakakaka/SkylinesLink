using System;
using Colossal.Logging;
using Game;
using Game.Modding;

namespace SkylinesLink.Mod
{
    /// <summary>原生装配入口。普通接入先核实际已载发行，开发探针另由编译符号隔离。</summary>
    public sealed class Mod : IMod
    {
        private static readonly ILog Log = LogManager.GetLogger("SkylinesLink.Mod").SetShowsErrorsInUI(false);
#if SKYLINESLINK_INTEGRATION_PROBE
        private Native.MenuProbeSession? menuProbe;
        // The explicitly requested instance policy survives the probe drain.
        private static Native.OwnedGamePresentation? presentation;
#else
        private Native.NormalModSession? session;
#endif

        public void OnLoad(UpdateSystem updateSystem)
        {
#if SKYLINESLINK_INTEGRATION_PROBE
            if (presentation != null || menuProbe != null && !menuProbe.IsFullyReleased)
            {
                Log.Info("SkylinesLink load ignored while its previous lifetime is still held.");
                return;
            }
            // 游戏以 GetUninitializedObject 装配 IMod，必须在 OnLoad 显式创建会话。
            menuProbe = Native.MenuProbeSession.TryCreate(this, updateSystem, message => Log.Info(message));
            try
            {
                menuProbe?.Start();
                Log.Info(menuProbe == null ? "SkylinesLink integration probe inactive; no per-launch request." :
                    "SkylinesLink integration probe loaded; bounded per-launch experiment.");
            }
            catch (Exception error)
            {
                // Keep the root even when registration returned no Guid. Stop
                // and determine actual ownership before invoking any logger.
                try { menuProbe?.RequestStop(); }
                catch (Exception closeError) { Log.Info("SkylinesLink probe cleanup incomplete: " + closeError.GetType().Name); }
                Log.Info("SkylinesLink probe startup unavailable: " + error.GetType().Name);
            }
#else
            if (session != null && !session.IsFullyReleased)
            {
                Log.Info("SkylinesLink load ignored while its previous lifetime is still held.");
                return;
            }
            // IMod can be created without its constructor. Own a fully constructed
            // root before SDK registration so partial startup is still releasable.
            session = new Native.NormalModSession(this, updateSystem, message => Log.Info(message));
            try
            {
                session.Start();
                Log.Info("SkylinesLink normal connection root loaded; readiness is available in mod settings.");
            }
            catch (Exception error)
            {
                try { session.RequestStop(); }
                catch (Exception closeError) { Log.Info("SkylinesLink cleanup incomplete: " + closeError.GetType().Name); }
                Log.Info("SkylinesLink connection startup unavailable: " + error.GetType().Name);
            }
#endif
        }

#if SKYLINESLINK_INTEGRATION_PROBE
        internal Native.OwnedGamePresentation AcquireProbePresentation(string runId, int processId, string processStart)
        {
            if (presentation == null)
            {
                presentation = new Native.OwnedGamePresentation(runId, processId, processStart);
            }
            else if (!presentation.Matches(runId, processId, processStart))
                throw new InvalidOperationException("PRESENTATION_ALREADY_OWNED");
            return presentation;
        }
#endif

        public void OnDispose()
        {
#if SKYLINESLINK_INTEGRATION_PROBE
            Exception? presentationStopError = null;
            try { presentation?.ModStopped(); }
            catch (Exception error) { presentationStopError = error; }
            // A pending worker, native owner or uncertain registration keeps
            // this root. A later OnLoad may replace it only after real release.
            try { menuProbe?.RequestStop(); }
            catch (Exception error) { Log.Info("SkylinesLink probe stop incomplete: " + error.GetType().Name); }
            if (presentationStopError != null)
                Log.Info("SkylinesLink instance observation unavailable: " + presentationStopError.GetType().Name);
#else
            try { session?.RequestStop(); }
            catch (Exception error)
            {
                Log.Info("SkylinesLink connection stop incomplete: " + error.GetType().Name);
            }
#endif
            Log.Info("SkylinesLink stop requested; pending work retains its own lifetime.");
        }
    }
}
