using System;

namespace SkylinesLink.Application.Operations
{
    public sealed class MilestoneCloseTarget : OperationTarget
    {
        public MilestoneCloseTarget(int index, int entityIndex, int entityVersion)
        {
            if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
            if (entityIndex < 0) throw new ArgumentOutOfRangeException(nameof(entityIndex));
            Index = index; EntityIndex = entityIndex; EntityVersion = entityVersion;
        }

        public int Index { get; }
        public int EntityIndex { get; }
        public int EntityVersion { get; }

        internal bool SameIdentity(MilestoneCloseTarget other) => Index == other.Index &&
            EntityIndex == other.EntityIndex && EntityVersion == other.EntityVersion;
    }

    public sealed class MilestoneCloseFinished : NativeMutationFinished
    {
        public MilestoneCloseFinished(string operationId, SubmissionKnowledge submission, string reasonCode, bool closed = false)
            : base(operationId, submission, reasonCode)
        {
            if (closed && submission != SubmissionKnowledge.Submitted)
                throw new ArgumentException("A verified close requires a native submission.", nameof(closed));
            Closed = closed;
        }

        public bool Closed { get; }
        public override string State => Closed ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is MilestoneCloseTarget;
    }
}
