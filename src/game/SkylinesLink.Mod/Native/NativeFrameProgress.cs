using System.Diagnostics;

namespace SkylinesLink.Mod.Native
{
    // EndFrameBarrier resets this running clock at the start of each playback.
    internal readonly struct NativeFrameProgress
    {
        private readonly Stopwatch clock;
        private readonly long latestStart;

        internal NativeFrameProgress(Stopwatch clock)
        {
            this.clock = clock;
            long elapsed = clock.ElapsedTicks;
            // ElapsedTicks samples the counter before this timestamp.
            latestStart = Stopwatch.GetTimestamp() - elapsed;
        }

        internal bool HasAdvanced()
        {
            if (!clock.IsRunning) return false;
            long beforeElapsedRead = Stopwatch.GetTimestamp();
            // Only separated bounds prove a restart. Same-frame sampling delays can vary.
            return beforeElapsedRead - clock.ElapsedTicks > latestStart;
        }
    }
}
