using Game.SceneFlow;
using SkylinesLink.Shared.Processes;
using UnityApplication = UnityEngine.Application;

namespace SkylinesLink.Mod.Native
{
    // Both presentation entry points use these process-local overrides.
    internal sealed class GamePresentationOverrides
    {
        private const int BackgroundFrameRate = 30;
        internal readonly OwnedGameAudio? Audio;
        internal readonly OwnedGameGraphics? Graphics;
        private bool backgroundOverridden, vSyncOverridden;
        private int? frameRateBeforeOverride;

        internal GamePresentationOverrides(GameLaunchMode mode)
        {
            if ((mode & GameLaunchMode.HideWindow) != 0) Audio = new OwnedGameAudio();
            if ((mode & GameLaunchMode.LowPower) != 0) Graphics = new OwnedGameGraphics();
        }

        internal bool FramePolicyApplied => UnityApplication.runInBackground &&
            UnityEngine.QualitySettings.vSyncCount == 0 && UnityApplication.targetFrameRate == BackgroundFrameRate;

        internal bool CleanupOutstanding => backgroundOverridden || SettingsCleanupOutstanding;
        private bool SettingsCleanupOutstanding => Audio?.CleanupOutstanding == true || Graphics?.CleanupOutstanding == true ||
            vSyncOverridden || frameRateBeforeOverride.HasValue;

        internal void Hold(GameManager? manager)
        {
            Audio?.Hold();
            if (Audio != null && !UnityApplication.runInBackground)
            {
                backgroundOverridden = true;
                UnityApplication.runInBackground = true;
            }
            if (Graphics == null) return;
            if (UnityEngine.QualitySettings.vSyncCount != 0)
            {
                vSyncOverridden = true;
                UnityEngine.QualitySettings.vSyncCount = 0;
            }
            int frameRate = UnityApplication.targetFrameRate;
            if (frameRate != BackgroundFrameRate)
            {
                frameRateBeforeOverride = frameRate;
                UnityApplication.targetFrameRate = BackgroundFrameRate;
            }
            Graphics.Hold(manager);
        }

        internal void Release(GameManager? manager, int? foregroundFrameRate = null)
        {
            var settings = manager?.settings?.graphics;
            Audio?.Release();
            Graphics?.Release(settings);
            if (frameRateBeforeOverride.HasValue)
            {
                if (UnityApplication.targetFrameRate == BackgroundFrameRate)
                    UnityApplication.targetFrameRate = foregroundFrameRate ?? frameRateBeforeOverride.Value;
                if (UnityApplication.targetFrameRate != BackgroundFrameRate) frameRateBeforeOverride = null;
            }
            if (vSyncOverridden)
            {
                if (UnityEngine.QualitySettings.vSyncCount != 0)
                    vSyncOverridden = false;
                else if (settings != null)
                {
                    int configured = settings.vSync ? 1 : 0;
                    if (configured != 0) UnityEngine.QualitySettings.vSyncCount = configured;
                    vSyncOverridden = UnityEngine.QualitySettings.vSyncCount != configured;
                }
            }
            if (backgroundOverridden && !SettingsCleanupOutstanding)
            {
                if (UnityApplication.runInBackground) UnityApplication.runInBackground = false;
                backgroundOverridden = UnityApplication.runInBackground;
            }
        }
    }
}
