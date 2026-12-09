using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class EconomyLoanTarget : OperationTarget
    {
        public EconomyLoanTarget(int expectedPrincipal, int desiredPrincipal)
        {
            if (expectedPrincipal < 0) throw new ArgumentOutOfRangeException(nameof(expectedPrincipal));
            if (desiredPrincipal < 0) throw new ArgumentOutOfRangeException(nameof(desiredPrincipal));
            (ExpectedPrincipal, DesiredPrincipal) = (expectedPrincipal, desiredPrincipal);
        }

        public int ExpectedPrincipal { get; }
        public int DesiredPrincipal { get; }
        internal bool SameIntent(EconomyLoanTarget other) => ExpectedPrincipal == other.ExpectedPrincipal && DesiredPrincipal == other.DesiredPrincipal;
        internal EconomyLoanCommand ToContract() => new() { ExpectedPrincipal = ExpectedPrincipal, DesiredPrincipal = DesiredPrincipal };
    }

    public sealed class EconomyLoanFinished : NativeMutationFinished
    {
        public EconomyLoanFinished(string id, SubmissionKnowledge submission, string reason, int? observed = null)
            : base(id, submission, reason)
        {
            if (observed is < 0 || observed.HasValue && submission == SubmissionKnowledge.Unknown)
                throw new ArgumentException("Invalid loan principal readback.", nameof(observed));
            Observed = observed;
        }

        public int? Observed { get; }
        public override string State => Observed.HasValue ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is EconomyLoanTarget loan &&
            (Submission != SubmissionKnowledge.Submitted || loan.ExpectedPrincipal != loan.DesiredPrincipal) &&
            (!Observed.HasValue || Observed == loan.DesiredPrincipal &&
                (Submission == SubmissionKnowledge.Submitted || loan.ExpectedPrincipal == loan.DesiredPrincipal));
        internal TransportLineFareReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observed
        };
    }

    public sealed class EconomyLoanHistorySnapshot
    {
        internal EconomyLoanHistorySnapshot(EconomyLoanRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext), new EconomyLoanTarget(checked((int)row.Target.ExpectedPrincipal),
                    checked((int)row.Target.DesiredPrincipal)),
                new EconomyLoanFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, checked((int?)row.Receipt.Observed))) { }

        private EconomyLoanHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            EconomyLoanTarget target, EconomyLoanFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid loan history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private EconomyLoanTarget Target { get; }
        private EconomyLoanFinished Receipt { get; }

        internal EconomyLoanRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static EconomyLoanHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (EconomyLoanTarget)facts.Intent.Target, (EconomyLoanFinished)facts.MutationFinal!);
    }
}
