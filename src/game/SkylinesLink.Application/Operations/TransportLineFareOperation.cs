using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class TransportLineFareTarget : OperationTarget
    {
        public TransportLineFareTarget(int index, int version, int expectedAmount, int desiredAmount)
        {
            if (index <= 0 || version <= 0 || expectedAmount < 0 || desiredAmount < 0)
                throw new ArgumentException("Invalid transport line fare target.");
            (Index, Version, ExpectedAmount, DesiredAmount) = (index, version, expectedAmount, desiredAmount);
        }

        public int Index { get; }
        public int Version { get; }
        public int ExpectedAmount { get; }
        public int DesiredAmount { get; }

        internal bool SameIntent(TransportLineFareTarget other) => Index == other.Index && Version == other.Version &&
            ExpectedAmount == other.ExpectedAmount && DesiredAmount == other.DesiredAmount;

        internal TransportLineFareCommand ToContract() => new() {
            Line = new() { Index = Index, Version = Version }, ExpectedAmount = ExpectedAmount, DesiredAmount = DesiredAmount
        };
    }

    public sealed class TransportLineFareFinished : NativeMutationFinished
    {
        public TransportLineFareFinished(string operationId, SubmissionKnowledge submission, string reason, int? observed = null)
            : base(operationId, submission, reason)
        {
            if (observed is < 0 || observed.HasValue && submission == SubmissionKnowledge.Unknown)
                throw new ArgumentException("Invalid fare policy evidence.", nameof(observed));
            Observed = observed;
        }

        public int? Observed { get; }
        public override string State => Observed.HasValue ? "succeeded" : MayHaveApplied ? "unknown" : "failed";

        internal override bool Matches(OperationTarget target) => target is TransportLineFareTarget fare &&
            (!Observed.HasValue || Observed == fare.DesiredAmount &&
                (Submission == SubmissionKnowledge.Submitted || fare.ExpectedAmount == fare.DesiredAmount));

        internal TransportLineFareReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observed
        };
    }

    public sealed class TransportLineFareHistorySnapshot
    {
        internal TransportLineFareHistorySnapshot(TransportLineFareRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext),
                new TransportLineFareTarget(checked((int)row.Target.Line.Index), checked((int)row.Target.Line.Version),
                    checked((int)row.Target.ExpectedAmount), checked((int)row.Target.DesiredAmount)),
                new TransportLineFareFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, checked((int?)row.Receipt.Observed))) { }

        private TransportLineFareHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            TransportLineFareTarget target, TransportLineFareFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid transport line fare history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private TransportLineFareTarget Target { get; }
        private TransportLineFareFinished Receipt { get; }

        internal TransportLineFareRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static TransportLineFareHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (TransportLineFareTarget)facts.Intent.Target, (TransportLineFareFinished)facts.MutationFinal!);
    }
}