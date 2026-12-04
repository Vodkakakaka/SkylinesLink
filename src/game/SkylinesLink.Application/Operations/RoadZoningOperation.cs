using System;
using System.Globalization;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class RoadZoningTarget : OperationTarget
    {
        public RoadZoningTarget(RoadZoningPreflightQuery query, string candidateVersion, int expectedNetAmount = 0)
        {
            if (query?.Scope == null || query.Edge == null || string.IsNullOrWhiteSpace(query.Scope.InstanceId) ||
                query.Scope.InstanceId.Length > 128 || !ZoneReadBroker.ValidGeneration(query.Scope.Generation) ||
                query.Edge.Index is <= 0 or > int.MaxValue || query.Edge.Version is <= 0 or > int.MaxValue ||
                !ValidSides(query.EnabledSides)) throw new ArgumentException("Invalid road zoning target.", nameof(query));
            if (expectedNetAmount == int.MinValue) throw new ArgumentOutOfRangeException(nameof(expectedNetAmount));
            AuthorizationState.ValidateHex(candidateVersion);
            InstanceId = query.Scope.InstanceId;
            Generation = long.Parse(query.Scope.Generation, NumberStyles.None, CultureInfo.InvariantCulture);
            EdgeIndex = (int)query.Edge.Index;
            EdgeVersion = (int)query.Edge.Version;
            EnabledSides = query.EnabledSides;
            CandidateVersion = candidateVersion;
            ExpectedNetAmount = expectedNetAmount;
        }

        public string InstanceId { get; }
        public long Generation { get; }
        public int EdgeIndex { get; }
        public int EdgeVersion { get; }
        public string EnabledSides { get; }
        public string CandidateVersion { get; }
        public int ExpectedNetAmount { get; }

        public RoadZoningPreflightQuery ToQuery() => new() {
            Scope = new() { InstanceId = InstanceId, Generation = Generation.ToString(CultureInfo.InvariantCulture) },
            Edge = new() { Index = EdgeIndex, Version = EdgeVersion },
            EnabledSides = EnabledSides
        };

        internal bool MatchesScope(WorldContextSnapshot scope) => scope.State == "ready" &&
            scope.InstanceId == InstanceId && scope.Generation == Generation;

        internal bool SameIntent(RoadZoningTarget other) => InstanceId == other.InstanceId && Generation == other.Generation &&
            EdgeIndex == other.EdgeIndex && EdgeVersion == other.EdgeVersion && EnabledSides == other.EnabledSides &&
            CandidateVersion == other.CandidateVersion && ExpectedNetAmount == other.ExpectedNetAmount;

        internal string? Recheck(RoadZoningPreflightResultV4 current)
        {
            if (current is RoadZoningPreflightResultV4Unavailable unavailable) return unavailable.Reason;
            if (current is not RoadZoningPreflightResultV4ZoningPreflight observed || observed.NativeDefinition.State != "prepared" ||
                observed.NetAmount != ExpectedNetAmount ||
                observed.CandidateVersion != CandidateVersion || observed.Scope.InstanceId != InstanceId ||
                observed.Scope.Generation != Generation.ToString(CultureInfo.InvariantCulture) || observed.Edge.Index != EdgeIndex ||
                observed.Edge.Version != EdgeVersion || observed.RequestedEnabledSides != EnabledSides || observed.CurrentEnabledSides == EnabledSides)
                return "ROAD_ZONING_PREVIEW_CHANGED";

            if ((Allows(observed.CurrentEnabledSides, "left") && !Allows(EnabledSides, "left") && observed.Left.OccupiedCellCount > 0) ||
                (Allows(observed.CurrentEnabledSides, "right") && !Allows(EnabledSides, "right") && observed.Right.OccupiedCellCount > 0))
                return "ROAD_ZONING_OCCUPIED";
            return null;
        }

        internal static bool ValidSides(string? value) => value is "both" or "left" or "right" or "neither";
        private static bool Allows(string mode, string side) => mode == "both" || mode == side;
    }

    public sealed class RoadZoningFinished : NativeMutationFinished
    {
        public RoadZoningFinished(string operationId, SubmissionKnowledge submission, string reasonCode,
            string? observedEnabledSides = null, bool cellsVerified = false, bool entrancesVerified = false,
            int? settledNetAmount = null)
            : base(operationId, submission, reasonCode)
        {
            if (observedEnabledSides != null && !RoadZoningTarget.ValidSides(observedEnabledSides) ||
                submission != SubmissionKnowledge.Submitted && (observedEnabledSides != null || cellsVerified || entrancesVerified) ||
                settledNetAmount == int.MinValue || submission == SubmissionKnowledge.NotSubmitted && settledNetAmount.HasValue)
                throw new ArgumentException("Road zoning readback must match the native submission.");
            ObservedEnabledSides = observedEnabledSides;
            CellsVerified = cellsVerified;
            EntrancesVerified = entrancesVerified;
            SettledNetAmount = settledNetAmount;
        }

        public string? ObservedEnabledSides { get; }
        public bool CellsVerified { get; }
        public bool EntrancesVerified { get; }
        public int? SettledNetAmount { get; }
        public override string State => ObservedEnabledSides != null && CellsVerified && EntrancesVerified ? "succeeded" :
            MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is RoadZoningTarget zoning &&
            (SettledNetAmount is not int amount || (zoning.ExpectedNetAmount >= 0
                ? amount == zoning.ExpectedNetAmount : amount >= zoning.ExpectedNetAmount && amount <= 0)) &&
            (State != "succeeded" || ObservedEnabledSides == zoning.EnabledSides &&
                (zoning.ExpectedNetAmount == 0 || SettledNetAmount.HasValue));
    }

    public sealed class RoadZoningOperationSnapshot
    {
        internal RoadZoningOperationSnapshot(WorldContextSnapshot source, RoadZoningTarget target, RoadZoningFinished? receipt)
        { Source = source; Target = target; Receipt = receipt; }

        public WorldContextSnapshot Source { get; }
        public RoadZoningTarget Target { get; }
        public RoadZoningFinished? Receipt { get; }
    }
}
