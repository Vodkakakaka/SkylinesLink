using System;

namespace SkylinesLink.Application.Operations
{
    public sealed class DevelopmentUnlockTarget : OperationTarget
    {
        public DevelopmentUnlockTarget(int entityIndex, int entityVersion, int expectedPointCost)
        {
            if (entityIndex < 0) throw new ArgumentOutOfRangeException(nameof(entityIndex));
            if (expectedPointCost < 0) throw new ArgumentOutOfRangeException(nameof(expectedPointCost));
            EntityIndex = entityIndex; EntityVersion = entityVersion; ExpectedPointCost = expectedPointCost;
        }

        public int EntityIndex { get; }
        public int EntityVersion { get; }
        public int ExpectedPointCost { get; }

        internal bool SameIntent(DevelopmentUnlockTarget other) => EntityIndex == other.EntityIndex &&
            EntityVersion == other.EntityVersion && ExpectedPointCost == other.ExpectedPointCost;
    }

    public readonly struct DevelopmentPointReadback
    {
        public DevelopmentPointReadback(int before, int after) { Before = before; After = after; }
        public int Before { get; }
        public int After { get; }
        public long Spent => (long)Before - After;
    }

    public sealed class DevelopmentUnlockFinished : NativeMutationFinished
    {
        public DevelopmentUnlockFinished(string operationId, SubmissionKnowledge submission, string reasonCode,
            DevelopmentPointReadback? points = null, bool unlocked = false) : base(operationId, submission, reasonCode)
        {
            if (submission == SubmissionKnowledge.NotSubmitted && points.HasValue ||
                unlocked && (submission != SubmissionKnowledge.Submitted || !points.HasValue))
                throw new ArgumentException("Development unlock proof requires a native submission.");
            Points = points; Unlocked = unlocked;
        }

        public DevelopmentPointReadback? Points { get; }
        public bool Unlocked { get; }
        public override string State => Unlocked ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is DevelopmentUnlockTarget development &&
            (!Unlocked || Points is DevelopmentPointReadback points && points.Before >= development.ExpectedPointCost &&
                points.Spent == development.ExpectedPointCost);
    }
}
