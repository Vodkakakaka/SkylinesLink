using System;
using System.Globalization;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;

namespace SkylinesLink.Application.Operations
{
    public sealed class ZonePaintTarget : OperationTarget
    {
        public const int MaximumCells = 64;

        public ZonePaintTarget(ZonePaintSelection selection, string candidateVersion)
        {
            if (selection == null) throw new ArgumentNullException(nameof(selection));
            if (!ZoneReadBroker.ValidGeneration(selection.Generation)) throw new ArgumentException("Invalid loading generation.");
            AuthorizationState.ValidateHex(candidateVersion);
            Selection = selection;
            CandidateVersion = candidateVersion;
        }

        public ZonePaintSelection Selection { get; }
        public string CandidateVersion { get; }
        internal long Generation => long.Parse(Selection.Generation, NumberStyles.None, CultureInfo.InvariantCulture);
        internal bool MatchesScope(WorldContextSnapshot scope) => scope.State == "ready" &&
            scope.InstanceId == Selection.InstanceId && scope.Generation == Generation;

        internal bool SameIntent(ZonePaintTarget other) =>
            CandidateVersion == other.CandidateVersion && Selection.InstanceId == other.Selection.InstanceId &&
            Selection.Generation == other.Selection.Generation && Selection.SameSelection(other.Selection);
    }

    public sealed class ZonePaintFinished : NativeMutationFinished
    {
        public ZonePaintFinished(string operationId, SubmissionKnowledge submission, string reasonCode,
            int? plannedCells = null, int? verifiedCells = null) : base(operationId, submission, reasonCode)
        {
            if (plannedCells is < 1 or > ZonePaintTarget.MaximumCells ||
                submission == SubmissionKnowledge.NotSubmitted && plannedCells.HasValue ||
                verifiedCells.HasValue && (submission != SubmissionKnowledge.Submitted || !plannedCells.HasValue ||
                    verifiedCells.Value < 0 || verifiedCells.Value > plannedCells.Value))
                throw new ArgumentException("Zone paint evidence must match the native submission.");
            PlannedCells = plannedCells;
            VerifiedCells = verifiedCells;
        }

        public int? PlannedCells { get; }
        public int? VerifiedCells { get; }
        public override string State => VerifiedCells.HasValue && VerifiedCells == PlannedCells ? "succeeded" :
            MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is ZonePaintTarget;
    }
}
