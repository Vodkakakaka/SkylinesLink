using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class EconomyServiceFeeTarget : OperationTarget
    {
        public EconomyServiceFeeTarget(int index, int version, string resource, double expectedRate, double desiredRate)
        {
            if (index <= 0 || version <= 0 || string.IsNullOrWhiteSpace(resource) || resource.Length > 80 ||
                !ValidRate(expectedRate) || !ValidRate(desiredRate))
                throw new ArgumentException("Invalid service fee target.");
            (Index, Version, Resource, ExpectedRate, DesiredRate) =
                (index, version, resource, Normalize(expectedRate), Normalize(desiredRate));
        }

        internal EconomyServiceFeeTarget(EconomyServiceFeeCommand command)
            : this(checked((int)command.ServicePrefab.Index), checked((int)command.ServicePrefab.Version),
                command.Resource, command.ExpectedRate, command.DesiredRate) { }

        public int Index { get; }
        public int Version { get; }
        public string Resource { get; }
        public float ExpectedRate { get; }
        public float DesiredRate { get; }

        private static float Normalize(double rate) => rate == 0 ? 0f : (float)rate;
        private static bool ValidRate(double value) => value >= 0 && value <= float.MaxValue;
        internal bool SameIntent(EconomyServiceFeeTarget other) => Index == other.Index && Version == other.Version &&
            Resource == other.Resource && ExpectedRate == other.ExpectedRate && DesiredRate == other.DesiredRate;
        internal EconomyServiceFeeCommand ToContract() => new() {
            ServicePrefab = new() { Index = Index, Version = Version }, Resource = Resource,
            ExpectedRate = ExpectedRate, DesiredRate = DesiredRate
        };
    }

    public sealed class EconomyServiceFeeFinished : NativeMutationFinished
    {
        public EconomyServiceFeeFinished(string id, SubmissionKnowledge submission, string reason, double? observed = null)
            : base(id, submission, reason)
        {
            if (observed is double rate &&
                (submission == SubmissionKnowledge.Unknown || rate < 0 || rate > float.MaxValue || (double)(float)rate != rate))
                throw new ArgumentException("Invalid service fee readback.", nameof(observed));
            Observed = observed;
        }

        public double? Observed { get; }
        public override string State => Observed.HasValue ? "succeeded" : MayHaveApplied ? "unknown" : "failed";

        internal override bool Matches(OperationTarget target) => target is EconomyServiceFeeTarget fee &&
            (Submission != SubmissionKnowledge.Submitted || fee.ExpectedRate != fee.DesiredRate) &&
            (!Observed.HasValue || Observed == fee.DesiredRate &&
                (Submission == SubmissionKnowledge.Submitted || fee.ExpectedRate == fee.DesiredRate));

        internal EconomyServiceFeeReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observed
        };
    }

    public sealed class EconomyServiceFeeHistorySnapshot
    {
        internal EconomyServiceFeeHistorySnapshot(EconomyServiceFeeRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext), new EconomyServiceFeeTarget(row.Target),
                new EconomyServiceFeeFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, row.Receipt.Observed)) { }

        private EconomyServiceFeeHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            EconomyServiceFeeTarget target, EconomyServiceFeeFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid service fee history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private EconomyServiceFeeTarget Target { get; }
        private EconomyServiceFeeFinished Receipt { get; }

        internal EconomyServiceFeeRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static EconomyServiceFeeHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (EconomyServiceFeeTarget)facts.Intent.Target, (EconomyServiceFeeFinished)facts.MutationFinal!);
    }
}
