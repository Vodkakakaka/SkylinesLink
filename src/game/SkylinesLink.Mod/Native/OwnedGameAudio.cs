using System;
using Colossal.Core;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SkylinesLink.Mod.Native
{
    // The per-launch owner holds only Unity's output gain. Native mixer
    // preferences and DSP time continue on their normal paths.
    internal sealed class OwnedGameAudio
    {
        private float? readback;
        private float? replacedGain;
        private string? lastError;

        internal bool Qualified => readback == 0f;
        internal bool CleanupOutstanding => replacedGain.HasValue;

        internal void Hold()
        {
            readback = null;
            if (!MainThreadDispatcher.isMainThread) { lastError = "mainThreadRequired"; return; }
            try
            {
                float volume = AudioListener.volume;
                if (volume != 0f)
                {
                    if (!(volume >= 0f && volume <= 1f)) { lastError = "listenerVolumeUnavailable"; return; }
                    replacedGain = volume;
                    AudioListener.volume = 0f;
                    volume = AudioListener.volume;
                }
                if (volume >= 0f && volume <= 1f) readback = volume;
                lastError = Qualified ? null : "listenerVolumeReadbackMismatch";
            }
            catch (Exception) { lastError = "audioControlUnavailable"; }
        }

        internal void Release()
        {
            readback = null;
            if (!replacedGain.HasValue) return;
            try
            {
                if (AudioListener.volume == 0f)
                {
                    AudioListener.volume = replacedGain.Value;
                    if (AudioListener.volume != replacedGain.Value) { lastError = "listenerRestoreReadbackMismatch"; return; }
                }
                replacedGain = null;
                lastError = null;
            }
            catch (Exception) { lastError = "audioRestoreUnavailable"; }
        }

        internal JObject Read() => new JObject
        {
            ["kind"] = "unityListenerVolume", ["held"] = Qualified, ["qualified"] = Qualified,
            ["requested"] = 0,
            ["readback"] = readback.HasValue ? new JValue(readback.Value) : JValue.CreateNull(),
            ["lastError"] = lastError == null ? JValue.CreateNull() : new JValue(lastError)
        };
    }
}
