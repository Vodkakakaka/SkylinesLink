using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class EconomyServiceBudgetTarget : OperationTarget
    {
        public EconomyServiceBudgetTarget(int index, int version, int expectedPercent, int desiredPercent)
        {
            if (index <= 0 || version <= 0 || expectedPercent <= 0 || desiredPercent is < 50 or > 150)
                throw new ArgumentException("Invalid service budget setting.");
            (Index, Version, ExpectedPercent, DesiredPercent) = (index, version, expectedPercent, desiredPercent);
        }

        internal EconomyServiceBudgetTarget(EconomyServiceBudgetCommand command)
            : this(checked((int)command.ServicePrefab.Index), checked((int)command.ServicePrefab.Version),
                checked((int)command.ExpectedPercent), checked((int)command.DesiredPercent)) { }

        public int Index { get; }
        public int Version { get; }
        public int ExpectedPercent { get; }
        public int DesiredPercent { get; }
        internal bool SameIntent(EconomyServiceBudgetTarget other) => Index == other.Index && Version == other.Version &&
            ExpectedPercent == other.ExpectedPercent && DesiredPercent == other.DesiredPercent;
        internal EconomyServiceBudgetCommand ToContract() => new() {
            ServicePrefab = new() { Index = Index, Version = Version }, ExpectedPercent = ExpectedPercent, DesiredPercent = DesiredPercent
        };
    }

    public sealed class EconomyServiceBudgetFinished : NativeMutationFinished
    {
        public EconomyServiceBudgetFinished(string id, SubmissionKnowledge submission, string reason, int? observed = null)
            : base(id, submission, reason)
        {
            if (observed is < 50 or > 150 || observed.HasValue && submission == SubmissionKnowledge.Unknown)
                throw new ArgumentException("Invalid service budget readback.", nameof(observed));
            Observed = observed;
        }

        public int? Observed { get; }
        public override string State => Observed.HasValue ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is EconomyServiceBudgetTarget budget &&
            (Submission != SubmissionKnowledge.Submitted || budget.ExpectedPercent != budget.DesiredPercent) &&
            (!Observed.HasValue || Observed == budget.DesiredPercent &&
                (Submission == SubmissionKnowledge.Submitted || budget.ExpectedPercent == budget.DesiredPercent));
        internal EconomyServiceBudgetReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observed
        };
    }

    public sealed class EconomyServiceBudgetHistorySnapshot
    {
        internal EconomyServiceBudgetHistorySnapshot(EconomyServiceBudgetRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext), new EconomyServiceBudgetTarget(row.Target),
                new EconomyServiceBudgetFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, checked((int?)row.Receipt.Observed))) { }

        private EconomyServiceBudgetHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            EconomyServiceBudgetTarget target, EconomyServiceBudgetFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid service budget history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private EconomyServiceBudgetTarget Target { get; }
        private EconomyServiceBudgetFinished Receipt { get; }

        internal EconomyServiceBudgetRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static EconomyServiceBudgetHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (EconomyServiceBudgetTarget)facts.Intent.Target, (EconomyServiceBudgetFinished)facts.MutationFinal!);
    }
}
