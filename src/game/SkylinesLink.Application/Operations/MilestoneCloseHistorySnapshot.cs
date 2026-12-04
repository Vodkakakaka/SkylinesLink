using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class MilestoneCloseHistorySnapshot
    {
        internal MilestoneCloseHistorySnapshot(MilestoneCloseRecord value)
        {
            TerminalSequence = value.TerminalSequence;
            Key = new SubmissionKey(value.SubmissionKey.WriteContextId, value.SubmissionKey.RequestId);
            Source = HistoryRecordSnapshot.ReadContext(value.SourceContext);
            var target = value.Target;
            Target = new MilestoneCloseTarget(checked((int)target.Index), checked((int)target.EntityIndex), checked((int)target.EntityVersion));
            var receipt = value.Receipt;
            Receipt = new MilestoneCloseFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(receipt.SubmissionKnowledge),
                receipt.ReasonCode, receipt.Closed);
            if (Source.State != "ready" || Source.Generation <= 0) throw new ArgumentException("Milestone history requires a loaded city.");
        }

        public long TerminalSequence { get; }
        public string OperationId => Receipt.OperationId;
        public SubmissionKey Key { get; }
        public WorldContextSnapshot Source { get; }
        public MilestoneCloseTarget Target { get; }
        public MilestoneCloseFinished Receipt { get; }

        internal MilestoneCloseRecord ToContract() => Create(TerminalSequence, Key, Source, Target, Receipt);
        internal static MilestoneCloseRecord FromOperationFacts(JournalOperationFacts facts) =>
            Create(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (MilestoneCloseTarget)facts.Intent.Target, (MilestoneCloseFinished)facts.MutationFinal!);

        private static MilestoneCloseRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot source,
            MilestoneCloseTarget target, MilestoneCloseFinished receipt) => new MilestoneCloseRecord {
                TerminalSequence = sequence, OperationId = receipt.OperationId,
                SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
                SourceContext = HistoryRecordSnapshot.WriteContext(source),
                Target = WriteTarget(target), Receipt = WriteReceipt(receipt)
            };

        internal static MilestoneCloseRecordTarget WriteTarget(MilestoneCloseTarget target) => new MilestoneCloseRecordTarget {
            Index = target.Index, EntityIndex = target.EntityIndex, EntityVersion = target.EntityVersion
        };

        internal static MilestoneCloseRecordReceipt WriteReceipt(MilestoneCloseFinished receipt) => new MilestoneCloseRecordReceipt {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(receipt.Submission), ReasonCode = receipt.ReasonCode, Closed = receipt.Closed
        };
    }
}
