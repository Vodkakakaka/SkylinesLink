using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class LandPurchaseHistorySnapshot
    {
        internal LandPurchaseHistorySnapshot(LandPurchaseRecord value)
        {
            TerminalSequence = value.TerminalSequence;
            Key = new SubmissionKey(value.SubmissionKey.WriteContextId, value.SubmissionKey.RequestId);
            Source = HistoryRecordSnapshot.ReadContext(value.SourceContext);
            var target = value.Target;
            Target = new LandPurchaseTarget(target.SelectionFingerprint, checked((int)target.TileCount), checked((int)target.ExpectedCost),
                checked((int)target.ExpectedUpkeepChange));
            var receipt = value.Receipt;
            var evidence = receipt.Evidence;
            Receipt = new LandPurchaseFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(receipt.SubmissionKnowledge),
                receipt.ReasonCode, evidence == null ? null : new LandPurchaseEvidence(checked((int)evidence.CashBefore), checked((int)evidence.CashAfter),
                    checked((int)evidence.PermitsBefore), checked((int)evidence.PermitsAfter), checked((int)evidence.OwnedTiles)), receipt.Purchased);
            if (Source.State != "ready" || Source.Generation <= 0 || !Receipt.Matches(Target))
                throw new ArgumentException("Land purchase history facts are invalid.");
        }

        public long TerminalSequence { get; }
        public string OperationId => Receipt.OperationId;
        public SubmissionKey Key { get; }
        public WorldContextSnapshot Source { get; }
        public LandPurchaseTarget Target { get; }
        public LandPurchaseFinished Receipt { get; }

        internal LandPurchaseRecord ToContract() => Create(TerminalSequence, Key, Source, Target, Receipt);
        internal static LandPurchaseRecord FromOperationFacts(JournalOperationFacts facts) =>
            Create(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (LandPurchaseTarget)facts.Intent.Target, (LandPurchaseFinished)facts.MutationFinal!);

        private static LandPurchaseRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot source,
            LandPurchaseTarget target, LandPurchaseFinished receipt) => new LandPurchaseRecord {
            TerminalSequence = sequence, OperationId = receipt.OperationId,
            SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(source),
            Target = WriteTarget(target), Receipt = WriteReceipt(receipt)
        };

        internal static LandPurchaseRecordTarget WriteTarget(LandPurchaseTarget target) => new LandPurchaseRecordTarget {
            SelectionFingerprint = target.SelectionFingerprint, TileCount = target.TileCount, ExpectedCost = target.ExpectedCost,
            ExpectedUpkeepChange = target.ExpectedUpkeepChange
        };

        internal static LandPurchaseRecordReceipt WriteReceipt(LandPurchaseFinished receipt) => new LandPurchaseRecordReceipt {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(receipt.Submission), ReasonCode = receipt.ReasonCode, Purchased = receipt.Purchased,
            Evidence = receipt.Evidence is LandPurchaseEvidence evidence ? new LandPurchaseRecordEvidence {
                CashBefore = evidence.CashBefore, CashAfter = evidence.CashAfter, PermitsBefore = evidence.PermitsBefore,
                PermitsAfter = evidence.PermitsAfter, OwnedTiles = evidence.OwnedTiles } : null
        };
    }
}
