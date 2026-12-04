using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class DevelopmentUnlockHistorySnapshot
    {
        internal DevelopmentUnlockHistorySnapshot(DevelopmentUnlockRecord value)
        {
            TerminalSequence = value.TerminalSequence;
            Key = new SubmissionKey(value.SubmissionKey.WriteContextId, value.SubmissionKey.RequestId);
            Source = HistoryRecordSnapshot.ReadContext(value.SourceContext);
            var target = value.Target;
            Target = new DevelopmentUnlockTarget(checked((int)target.EntityIndex), checked((int)target.EntityVersion), checked((int)target.ExpectedPointCost));
            var receipt = value.Receipt;
            Receipt = new DevelopmentUnlockFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(receipt.SubmissionKnowledge),
                receipt.ReasonCode, receipt.Points is { } points ? new DevelopmentPointReadback(checked((int)points.Before), checked((int)points.After)) : null,
                receipt.Unlocked);
            if (Source.State != "ready" || Source.Generation <= 0 || !Receipt.Matches(Target))
                throw new ArgumentException("Development unlock history facts are invalid.");
        }

        public long TerminalSequence { get; }
        public string OperationId => Receipt.OperationId;
        public SubmissionKey Key { get; }
        public WorldContextSnapshot Source { get; }
        public DevelopmentUnlockTarget Target { get; }
        public DevelopmentUnlockFinished Receipt { get; }

        internal DevelopmentUnlockRecord ToContract() => Create(TerminalSequence, Key, Source, Target, Receipt);
        internal static DevelopmentUnlockRecord FromOperationFacts(JournalOperationFacts facts) =>
            Create(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (DevelopmentUnlockTarget)facts.Intent.Target, (DevelopmentUnlockFinished)facts.MutationFinal!);

        private static DevelopmentUnlockRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot source,
            DevelopmentUnlockTarget target, DevelopmentUnlockFinished receipt) => new DevelopmentUnlockRecord {
            TerminalSequence = sequence, OperationId = receipt.OperationId,
            SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(source),
            Target = WriteTarget(target), Receipt = WriteReceipt(receipt)
        };

        internal static DevelopmentUnlockRecordTarget WriteTarget(DevelopmentUnlockTarget target) => new DevelopmentUnlockRecordTarget {
            EntityIndex = target.EntityIndex, EntityVersion = target.EntityVersion, ExpectedPointCost = target.ExpectedPointCost
        };

        internal static DevelopmentUnlockRecordReceipt WriteReceipt(DevelopmentUnlockFinished receipt) => new DevelopmentUnlockRecordReceipt {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(receipt.Submission), ReasonCode = receipt.ReasonCode, Unlocked = receipt.Unlocked,
            Points = receipt.Points is DevelopmentPointReadback points ? new DevelopmentUnlockRecordPoints { Before = points.Before, After = points.After } : null
        };
    }
}
