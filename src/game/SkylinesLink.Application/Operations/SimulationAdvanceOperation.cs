using System;
using System.Diagnostics;

namespace SkylinesLink.Application.Operations
{
    public sealed class SimulationAdvanceTarget : OperationTarget
    {
        public const int FrameLimit = 16_777_216, WallLimitMilliseconds = 600_000;

        public SimulationAdvanceTarget(int speed, int maximumFrames, int maximumMilliseconds)
        {
            if (speed != 1 && speed != 2 && speed != 4) throw new ArgumentOutOfRangeException(nameof(speed));
            if (maximumFrames < 1 || maximumFrames > FrameLimit) throw new ArgumentOutOfRangeException(nameof(maximumFrames));
            if (maximumMilliseconds < 1 || maximumMilliseconds > WallLimitMilliseconds)
                throw new ArgumentOutOfRangeException(nameof(maximumMilliseconds));
            Speed = speed;
            MaximumFrames = maximumFrames;
            MaximumMilliseconds = maximumMilliseconds;
        }

        public int Speed { get; }
        public int MaximumFrames { get; }
        public int MaximumMilliseconds { get; }
    }

    public sealed class SimulationAdvanceEvidence
    {
        public SimulationAdvanceEvidence(uint startFrame, uint endFrame, long elapsedMilliseconds)
        {
            if (elapsedMilliseconds < 0 || elapsedMilliseconds > 9007199254740991L)
                throw new ArgumentOutOfRangeException(nameof(elapsedMilliseconds));
            StartFrame = startFrame;
            EndFrame = endFrame;
            ElapsedMilliseconds = elapsedMilliseconds;
        }

        public uint StartFrame { get; }
        public uint EndFrame { get; }
        public uint AdvancedFrames => unchecked(EndFrame - StartFrame);
        public long ElapsedMilliseconds { get; }
    }

    public sealed class SimulationAdvanceFinished : NativeMutationFinished
    {
        public const string FrameBudget = "SIMULATION_FRAME_BUDGET", Deadline = "SIMULATION_DEADLINE",
            Cancelled = "SIMULATION_ADVANCE_CANCELLED", Unverified = "SIMULATION_ADVANCE_UNVERIFIED";

        public SimulationAdvanceFinished(string operationId, SubmissionKnowledge submission, string reasonCode,
            SimulationAdvanceEvidence? evidence = null) : base(operationId, submission, reasonCode)
        {
            if (evidence != null && submission != SubmissionKnowledge.Submitted ||
                submission == SubmissionKnowledge.Submitted && evidence == null && reasonCode != Unverified)
                throw new ArgumentException("Evidence must describe a submitted simulation interval.", nameof(evidence));
            Evidence = evidence;
        }

        public SimulationAdvanceEvidence? Evidence { get; }
        public override string State =>
            Submission == SubmissionKnowledge.Unknown || ReasonCode == Unverified ? "unknown" :
            ReasonCode == Cancelled ? "cancelled" :
            ReasonCode == FrameBudget || ReasonCode == Deadline ? "succeeded" : "failed";

        internal override bool Matches(OperationTarget target)
        {
            if (target is not SimulationAdvanceTarget advance) return false;
            if (Evidence == null) return true;
            if (Evidence.AdvancedFrames > advance.MaximumFrames) return false;
            if (ReasonCode == FrameBudget) return Evidence.AdvancedFrames + 2 * advance.Speed > advance.MaximumFrames;
            return ReasonCode != Deadline || Evidence.ElapsedMilliseconds >= advance.MaximumMilliseconds;
        }
    }

    /// <summary>The frame and wall limits are evaluated against real completed native batches.</summary>
    public sealed class SimulationAdvanceWindow
    {
        private readonly SimulationAdvanceTarget target;
        private readonly uint firstFrame;
        private readonly long startTimestamp;
        private readonly long durationTicks;
        private uint lastFrame;

        public SimulationAdvanceWindow(SimulationAdvanceTarget target, uint frame, long startTimestamp)
        {
            this.target = target ?? throw new ArgumentNullException(nameof(target));
            firstFrame = lastFrame = frame;
            this.startTimestamp = startTimestamp;
            durationTicks = (target.MaximumMilliseconds * Stopwatch.Frequency + 999) / 1000;
        }

        public string? CheckBeforeBatch(uint observedFrame, long timestamp)
        {
            if (observedFrame != lastFrame || timestamp < startTimestamp) return SimulationAdvanceFinished.Unverified;
            if (timestamp - startTimestamp >= durationTicks) return SimulationAdvanceFinished.Deadline;
            // The supported native update caps one batch to twice the selected
            // speed (at most eight). Reserve all of that room before entering.
            return unchecked(lastFrame - firstFrame) + 2 * target.Speed > target.MaximumFrames
                ? SimulationAdvanceFinished.FrameBudget : null;
        }

        public bool CompleteBatch(uint frame)
        {
            if (unchecked(frame - lastFrame) > 2 * target.Speed) return false;
            lastFrame = frame;
            return true;
        }

        public SimulationAdvanceEvidence EvidenceAt(long timestamp) =>
            new SimulationAdvanceEvidence(firstFrame, lastFrame, ElapsedMilliseconds(timestamp));

        private long ElapsedMilliseconds(long timestamp)
        {
            long ticks = Math.Max(0, timestamp - startTimestamp), frequency = Stopwatch.Frequency;
            return ticks / frequency * 1000 + ticks % frequency * 1000 / frequency;
        }
    }
}
