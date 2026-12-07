using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class TransportLineVehicleCountTarget : OperationTarget
    {
        public TransportLineVehicleCountTarget(int index, int version, int expectedCount, int desiredCount)
        {
            if (index <= 0 || version <= 0 || expectedCount < 1 || desiredCount < 1)
                throw new ArgumentException("Invalid transport line vehicle count target.");
            (Index, Version, ExpectedCount, DesiredCount) = (index, version, expectedCount, desiredCount);
        }

        public int Index { get; }
        public int Version { get; }
        public int ExpectedCount { get; }
        public int DesiredCount { get; }

        internal bool SameIntent(TransportLineVehicleCountTarget other) => Index == other.Index && Version == other.Version &&
            ExpectedCount == other.ExpectedCount && DesiredCount == other.DesiredCount;

        internal TransportLineVehicleCountCommand ToContract() => new() {
            Line = new() { Index = Index, Version = Version }, ExpectedCount = ExpectedCount, DesiredCount = DesiredCount
        };
    }

    public sealed class TransportLineVehicleCountFinished : NativeMutationFinished
    {
        public TransportLineVehicleCountFinished(string operationId, SubmissionKnowledge submission, string reason, int? observed = null)
            : base(operationId, submission, reason)
        {
            if (observed is < 1 || observed.HasValue && submission == SubmissionKnowledge.Unknown)
                throw new ArgumentException("Invalid vehicle-count policy evidence.", nameof(observed));
            Observed = observed;
        }

        public int? Observed { get; }
        public override string State => Observed.HasValue ? "succeeded" : MayHaveApplied ? "unknown" : "failed";

        internal override bool Matches(OperationTarget target) => target is TransportLineVehicleCountTarget count &&
            (!Observed.HasValue || Observed == count.DesiredCount &&
                (Submission == SubmissionKnowledge.Submitted || count.ExpectedCount == count.DesiredCount));

        internal TransportLineVehicleCountReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observed
        };
    }

    public sealed class TransportLineVehicleCountHistorySnapshot
    {
        internal TransportLineVehicleCountHistorySnapshot(TransportLineVehicleCountRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext),
                new TransportLineVehicleCountTarget(checked((int)row.Target.Line.Index), checked((int)row.Target.Line.Version),
                    checked((int)row.Target.ExpectedCount), checked((int)row.Target.DesiredCount)),
                new TransportLineVehicleCountFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, checked((int?)row.Receipt.Observed))) { }

        private TransportLineVehicleCountHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            TransportLineVehicleCountTarget target, TransportLineVehicleCountFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid transport line vehicle count history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private TransportLineVehicleCountTarget Target { get; }
        private TransportLineVehicleCountFinished Receipt { get; }

        internal TransportLineVehicleCountRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static TransportLineVehicleCountHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (TransportLineVehicleCountTarget)facts.Intent.Target, (TransportLineVehicleCountFinished)facts.MutationFinal!);
    }
}