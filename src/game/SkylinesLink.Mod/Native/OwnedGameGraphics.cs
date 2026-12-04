using System;
using System.Reflection;
using Game;
using Game.SceneFlow;
using Game.Settings;
using Newtonsoft.Json.Linq;
using UnityEngine.Rendering.HighDefinition;

namespace SkylinesLink.Mod.Native
{
    // The instance presentation owner calls this on the main thread. Apply once
    // per ready period and borrow the native volume only during observations.
    internal sealed class OwnedGameGraphics
    {
        private const QualitySetting.Level Disabled = QualitySetting.Level.Disabled;
        // Game.Settings initializes these components in the first quality
        // profile that supplies them. The default override volume can be empty.
        private static readonly FieldInfo? VolumetricCloudField = NativeField<CloudsQualitySettings>("m_VolumetricClouds");
        private static readonly FieldInfo? SkyField = NativeField<CloudsQualitySettings>("m_VisualEnvironment");
        private static readonly FieldInfo? CloudLayerField = NativeField<CloudsQualitySettings>("m_CloudLayer");
        private static readonly FieldInfo? ShadowsField = NativeField<ShadowsQualitySettings>("m_CascadeShadows");
        private static readonly FieldInfo? AmbientField = NativeField<SSAOQualitySettings>("m_AOComponent");
        private static readonly FieldInfo? IndirectField = NativeField<SSGIQualitySettings>("m_SSGIComponent");
        private static readonly FieldInfo? ReflectionField = NativeField<SSRQualitySettings>("m_SSRComponent");
        private bool attempted;
        private bool? restored;
        private string? failure;
        private int ownedEffects;
        private double nextReadinessCheck;

        internal bool Qualified { get; private set; }
        internal bool CleanupOutstanding => ownedEffects != 0;

        internal void Hold(GameManager? manager)
        {
            if (manager == null || !IsReady(manager))
            {
                attempted = Qualified = false;
                nextReadinessCheck = 0;
                return;
            }
            if (attempted) return;
            double now = UnityEngine.Time.realtimeSinceStartupAsDouble;
            if (now < nextReadinessCheck) return;
            nextReadinessCheck = now + 0.25;
            if (manager.userInterface?.overlayBindings?.currentlyActiveScreen != OverlayScreen.None) return;
            var tasks = Colossal.TaskManager.instance;
            if (tasks == null ||
                !(tasks.GetTaskProgress(Colossal.ProgressTracker.Group.Group1) >= 1f) ||
                !(tasks.GetTaskProgress(Colossal.ProgressTracker.Group.Group2) >= 1f) ||
                !(tasks.GetTaskProgress(Colossal.ProgressTracker.Group.Group3) >= 1f))
                return;
            attempted = true;
            restored = null;
            failure = null;
            GraphicsSettings? settings = manager.settings?.graphics;
            if (settings == null) { failure = "nativeGraphicsUnavailable"; return; }

            QualitySetting?[] pending = Array.Empty<QualitySetting>();
            int touched = 0;
            try
            {
                var before = Observe();
                if (!Available(before)) { failure = "nativeGraphicsEffectsUnavailable"; return; }
                if (AllDisabled(before)) { Qualified = true; return; }

                pending = new QualitySetting?[]
                {
                    before.clouds == true ? null : Prepare(settings, new CloudsQualitySettings()),
                    before.shadows == true ? null : Prepare(settings, new ShadowsQualitySettings()),
                    before.ssao == true ? null : Prepare(settings, new SSAOQualitySettings()),
                    before.ssgi == true ? null : Prepare(settings, new SSGIQualitySettings()),
                    before.ssr == true ? null : Prepare(settings, new SSRQualitySettings())
                };
                while (touched < pending.Length)
                {
                    // Count a setting before Apply, which can fail after writing.
                    var setting = pending[touched++];
                    if (setting == null) continue;
                    ownedEffects |= 1 << (touched - 1);
                    setting.Apply();
                }
                Qualified = AllDisabled(Observe());
                if (!Qualified) failure = "nativeGraphicsReadbackMismatch";
            }
            catch (Exception) { failure = "nativeGraphicsApplyUnavailable"; }

            if (Qualified || touched == 0) return;
            restored = true;
            for (int index = 0; index < touched; index++)
            {
                if (pending[index] is not QualitySetting changed) continue;
                try
                {
                    settings.GetQualitySetting(changed.GetType()).Apply();
                    ownedEffects &= ~(1 << index);
                }
                catch (Exception) { restored = false; }
            }
        }

        internal void Release(GraphicsSettings? settings)
        {
            Qualified = false;
            if (ownedEffects == 0) return;
            try
            {
                var current = Observe();
                ReleaseEffect<CloudsQualitySettings>(0, current.clouds, settings);
                ReleaseEffect<ShadowsQualitySettings>(1, current.shadows, settings);
                ReleaseEffect<SSAOQualitySettings>(2, current.ssao, settings);
                ReleaseEffect<SSGIQualitySettings>(3, current.ssgi, settings);
                ReleaseEffect<SSRQualitySettings>(4, current.ssr, settings);
            }
            catch (Exception) { failure = "nativeGraphicsRestoreUnavailable"; }
            restored = !CleanupOutstanding;
            if (restored == false) failure = "nativeGraphicsRestoreUnavailable";
        }

        private void ReleaseEffect<T>(int index, bool? disabled, GraphicsSettings? settings) where T : QualitySetting
        {
            int bit = 1 << index;
            if ((ownedEffects & bit) == 0 || !disabled.HasValue) return;
            if (disabled.Value)
            {
                try
                {
                    var configured = settings?.GetQualitySetting<T>();
                    if (configured == null) return;
                    configured.Apply();
                }
                catch (Exception) { return; }
            }
            ownedEffects &= ~bit;
        }

        private static T Prepare<T>(GraphicsSettings settings, T detached) where T : QualitySetting
        {
            var configured = settings.GetQualitySetting<T>();
            if (configured == null) throw new InvalidOperationException("Native quality setting is unavailable.");
            detached.TransferValuesFrom(configured);
            detached.SetLevel(Disabled, apply: false);
            if (detached.GetLevel() != Disabled) throw new InvalidOperationException("Native disabled level is unavailable.");
            return detached;
        }

        private static FieldInfo? NativeField<T>(string name) where T : QualitySetting =>
            typeof(T).GetField(name, BindingFlags.NonPublic | BindingFlags.Static);

        private static bool IsReady(GameManager manager) =>
            manager.state == GameManager.State.WorldReady && !manager.isGameLoading && manager.gameMode != GameMode.Other;

        internal (bool? clouds, bool? shadows, bool? ssao, bool? ssgi, bool? ssr) ReadEffective(GameManager? manager)
        {
            if (!attempted || manager == null || !IsReady(manager)) return default;
            try { return Observe(); }
            catch (Exception) { return default; }
        }

        private static (bool? clouds, bool? shadows, bool? ssao, bool? ssgi, bool? ssr) Observe()
        {
            var clouds = VolumetricCloudField?.GetValue(null) as VolumetricClouds;
            var sky = SkyField?.GetValue(null) as VisualEnvironment;
            var layer = CloudLayerField?.GetValue(null) as CloudLayer;
            var shadows = ShadowsField?.GetValue(null) as HDShadowSettings;
            var ambient = AmbientField?.GetValue(null) as ScreenSpaceAmbientOcclusion;
            var indirect = IndirectField?.GetValue(null) as GlobalIllumination;
            var reflections = ReflectionField?.GetValue(null) as ScreenSpaceReflection;
            return (
                clouds == null || sky == null || layer == null ? (bool?)null
                    : !clouds.enable.value && !clouds.shadows.value && sky.cloudType.value == 0 && !layer.layerA.castShadows.value,
                shadows == null ? (bool?)null : !shadows.active,
                ambient == null ? (bool?)null : ambient.intensity.overrideState && ambient.intensity.value == 0f,
                indirect == null ? (bool?)null : !indirect.enable.value,
                reflections == null ? (bool?)null : !reflections.enabled.value && !reflections.enabledTransparent.value);
        }

        private static bool Available((bool? clouds, bool? shadows, bool? ssao, bool? ssgi, bool? ssr) effects) =>
            effects.clouds.HasValue && effects.shadows.HasValue && effects.ssao.HasValue && effects.ssgi.HasValue && effects.ssr.HasValue;

        private static bool AllDisabled((bool? clouds, bool? shadows, bool? ssao, bool? ssgi, bool? ssr) effects) =>
            effects.clouds == true && effects.shadows == true && effects.ssao == true && effects.ssgi == true && effects.ssr == true;

        internal JObject Read(bool allowObservation)
        {
            (bool? clouds, bool? shadows, bool? ssao, bool? ssgi, bool? ssr) effects = default;
            string? issue = attempted ? failure : null;
            try
            {
                if (allowObservation && attempted) effects = Observe();
            }
            catch (Exception) { issue = "nativeGraphicsObservationUnavailable"; }
            return new JObject
            {
                ["requestedLevel"] = "disabled",
                ["attemptedForReadyPeriod"] = attempted,
                ["qualifiedAtApply"] = Qualified,
                ["allSelectedEffectsVerifiedOff"] = AllDisabled(effects),
                ["cloudsOff"] = (JToken?)effects.clouds,
                ["cascadeShadowsOff"] = (JToken?)effects.shadows,
                ["ssaoOff"] = (JToken?)effects.ssao,
                ["ssgiOff"] = (JToken?)effects.ssgi,
                ["ssrOff"] = (JToken?)effects.ssr,
                ["restoreCompleted"] = attempted ? (JToken?)restored : JValue.CreateNull(),
                ["failure"] = (JToken?)issue
            };
        }
    }
}
