using System;

namespace SkylinesLink.Application.Operations
{
    public sealed class LandPurchaseTarget : OperationTarget
    {
        public const int MaximumSelection = 529;

        public LandPurchaseTarget(string selectionFingerprint, int tileCount, int expectedCost, int expectedUpkeepChange)
        {
            AuthorizationState.ValidateHex(selectionFingerprint);
            if (tileCount < 1 || tileCount > MaximumSelection) throw new ArgumentOutOfRangeException(nameof(tileCount));
            if (expectedCost < 0) throw new ArgumentOutOfRangeException(nameof(expectedCost));
            SelectionFingerprint = selectionFingerprint; TileCount = tileCount;
            ExpectedCost = expectedCost; ExpectedUpkeepChange = expectedUpkeepChange;
        }

        public string SelectionFingerprint { get; }
        public int TileCount { get; }
        public int ExpectedCost { get; }
        public int ExpectedUpkeepChange { get; }

        internal bool SameIntent(LandPurchaseTarget other) => SelectionFingerprint == other.SelectionFingerprint && TileCount == other.TileCount &&
            ExpectedCost == other.ExpectedCost && ExpectedUpkeepChange == other.ExpectedUpkeepChange;
    }

    public readonly struct LandPurchaseEvidence
    {
        public LandPurchaseEvidence(int cashBefore, int cashAfter, int permitsBefore, int permitsAfter, int ownedTiles)
        {
            if (permitsBefore < 0 || permitsAfter < 0 || ownedTiles < 0 || ownedTiles > LandPurchaseTarget.MaximumSelection)
                throw new ArgumentException("Land purchase quantities must be in range.");
            CashBefore = cashBefore; CashAfter = cashAfter; PermitsBefore = permitsBefore; PermitsAfter = permitsAfter; OwnedTiles = ownedTiles;
        }

        public int CashBefore { get; }
        public int CashAfter { get; }
        public int PermitsBefore { get; }
        public int PermitsAfter { get; }
        public int OwnedTiles { get; }

        public bool Confirms(LandPurchaseTarget target) => OwnedTiles == target.TileCount && CashBefore >= target.ExpectedCost &&
            (long)CashBefore - CashAfter == target.ExpectedCost && (long)PermitsBefore - PermitsAfter == target.TileCount;
    }

    public sealed class LandPurchaseFinished : NativeMutationFinished
    {
        public LandPurchaseFinished(string operationId, SubmissionKnowledge submission, string reasonCode,
            LandPurchaseEvidence? evidence = null, bool purchased = false) : base(operationId, submission, reasonCode)
        {
            if (submission == SubmissionKnowledge.NotSubmitted && evidence.HasValue ||
                purchased && (submission != SubmissionKnowledge.Submitted || !evidence.HasValue))
                throw new ArgumentException("Land purchase proof requires a native submission.");
            Evidence = evidence; Purchased = purchased;
        }

        public LandPurchaseEvidence? Evidence { get; }
        public bool Purchased { get; }
        public override string State => Purchased ? "succeeded" : MayHaveApplied ? "unknown" : "failed";

        public static LandPurchaseFinished FromNativeResult(string id, LandPurchaseTarget target, bool returned, LandPurchaseEvidence? evidence)
        {
            // The native purchase notifies achievements after changing cash and tile ownership.
            if (evidence is LandPurchaseEvidence observed && observed.Confirms(target))
                return new LandPurchaseFinished(id, SubmissionKnowledge.Submitted,
                    returned ? "LAND_PURCHASE_VERIFIED" : "LAND_PURCHASE_VERIFIED_AFTER_ERROR", observed, purchased: true);
            return new LandPurchaseFinished(id, returned ? SubmissionKnowledge.Submitted : SubmissionKnowledge.Unknown,
                "LAND_PURCHASE_UNCONFIRMED", evidence);
        }

        internal override bool Matches(OperationTarget target) => target is LandPurchaseTarget land &&
            (Evidence is LandPurchaseEvidence evidence ? evidence.OwnedTiles <= land.TileCount && (!Purchased || evidence.Confirms(land)) : !Purchased);
    }
}
