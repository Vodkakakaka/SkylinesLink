using System;
using System.Diagnostics;
using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;

namespace SkylinesLink.Application.Simulation
{
    public readonly struct SimulationProgressPoint
    {
        public SimulationProgressPoint(uint frame, float selectedSpeed, int? renderFrameCount = null, long? processCpuTicks = null)
        {
            if (float.IsNaN(selectedSpeed) || float.IsInfinity(selectedSpeed) || selectedSpeed < 0)
                throw new ArgumentOutOfRangeException(nameof(selectedSpeed));
            Frame = frame;
            SelectedSpeed = selectedSpeed;
            RenderFrameCount = renderFrameCount >= 0 ? renderFrameCount : null;
            ProcessCpuTicks = processCpuTicks >= 0 ? processCpuTicks : null;
        }

        public uint Frame { get; }
        public float SelectedSpeed { get; }
        internal int? RenderFrameCount { get; }
        internal long? ProcessCpuTicks { get; }
    }

    public sealed class SimulationProgressCapture
    {
        internal SimulationProgressCapture(WorldContextSnapshot scope, SimulationProgressPoint start,
            SimulationProgressPoint end, long elapsedMicroseconds)
        {
            Scope = scope;
            Start = start;
            End = end;
            ElapsedMicroseconds = elapsedMicroseconds;
        }

        internal WorldContextSnapshot Scope { get; }
        internal SimulationProgressPoint Start { get; }
        internal SimulationProgressPoint End { get; }
        internal long ElapsedMicroseconds { get; }
        internal int? RenderedFrames => Start.RenderFrameCount is int first && End.RenderFrameCount is int last && last >= first
            ? last - first : (int?)null;
        internal long? ProcessCpuMicroseconds
        {
            get
            {
                if (Start.ProcessCpuTicks is not long first || End.ProcessCpuTicks is not long last || last < first) return null;
                long microseconds = (last - first) / 10;
                return microseconds <= 9_007_199_254_740_991 ? microseconds : (long?)null;
            }
        }
    }

    public sealed class SimulationProgressReadBroker : ScopedReadBroker<ValueTuple, SimulationProgressCapture>
    {
        private const long MinimumMicroseconds = 250_000, MaximumMicroseconds = 5_000_000;
        private readonly WorldContextTracker context;
        // The game thread alone holds a first observation. It is a value, with
        // no outstanding native work or scheduled callback to cancel.
        private CaptureWork? sampling;
        private SimulationProgressPoint start;
        private long startedAt;

        public SimulationProgressReadBroker(WorldContextTracker context) : base(context, null) => this.context = context;

        public ReadLease Capture() => Request(default);

        public void Observe(Func<WorldContextSnapshot, SimulationProgressPoint?> sample)
        {
            var pending = PendingCapture;
            if (pending == null) { sampling = null; return; }
            if (!pending.Scope.SameScope(context.Read()))
            {
                sampling = null;
                // The shared broker publishes the scope failure.
                if (TryClaim(pending, out var changed)) Fail(changed!, "SCOPE_CHANGED");
                return;
            }

            long timestamp = Stopwatch.GetTimestamp();
            if (!ReferenceEquals(sampling, pending))
            {
                var point = ReadPoint(sample, pending.Scope);
                if (!point.HasValue)
                {
                    sampling = null;
                    if (TryClaim(pending, out var unavailable)) Fail(unavailable!, "SOURCE_UNAVAILABLE");
                    return;
                }
                sampling = pending;
                start = point.Value;
                startedAt = timestamp;
                return;
            }

            long elapsed = (long)((timestamp - startedAt) * (1_000_000.0 / Stopwatch.Frequency));
            if (elapsed >= 0 && elapsed < MinimumMicroseconds) return;
            sampling = null;
            if (!TryClaim(pending, out var work)) return;
            if (elapsed < 0 || elapsed > MaximumMicroseconds) { Fail(work!, "CAPTURE_FAILED"); return; }
            var end = ReadPoint(sample, work!.Scope);
            if (!end.HasValue) { Fail(work, "SOURCE_UNAVAILABLE"); return; }
            Complete(work, new SimulationProgressCapture(work.Scope, start, end.Value, elapsed));
        }

        private static SimulationProgressPoint? ReadPoint(Func<WorldContextSnapshot, SimulationProgressPoint?> sample, WorldContextSnapshot scope)
        {
            try { return sample(scope); }
            catch (Exception) { return null; }
        }

        private protected override WorldContextSnapshot ScopeOf(SimulationProgressCapture capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "observed";
        private protected override JToken Encode(SimulationProgressCapture capture, CaptureWork work) => new JObject {
            ["kind"] = "observed",
            ["scope"] = new JObject {
                ["instanceId"] = capture.Scope.InstanceId,
                ["generation"] = capture.Scope.Generation.ToString(CultureInfo.InvariantCulture)
            },
            ["elapsedMicroseconds"] = capture.ElapsedMicroseconds,
            ["startFrame"] = capture.Start.Frame,
            ["endFrame"] = capture.End.Frame,
            ["advancedFrames"] = unchecked(capture.End.Frame - capture.Start.Frame),
            ["renderedFrames"] = (JToken?)capture.RenderedFrames ?? JValue.CreateNull(),
            ["processCpuMicroseconds"] = (JToken?)capture.ProcessCpuMicroseconds ?? JValue.CreateNull(),
            ["startSelectedSpeed"] = (double)capture.Start.SelectedSpeed,
            ["endSelectedSpeed"] = (double)capture.End.SelectedSpeed
        };

        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);
        public static JObject UnavailableResult(string reason) => CityOverviewQueryService.Unavailable(reason);
    }
}
