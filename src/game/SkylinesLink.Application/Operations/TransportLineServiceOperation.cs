using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class TransportLineServiceTarget : OperationTarget
    {
        public TransportLineServiceTarget(TransportLineServiceCommand command)
            : this(command switch {
                TransportLineServiceCommandActivation activation => (activation.Line.Index, activation.Line.Version, activation.Kind,
                    activation.Expected, activation.Desired),
                TransportLineServiceCommandSchedule schedule => (schedule.Line.Index, schedule.Line.Version, schedule.Kind,
                    schedule.Expected, schedule.Desired),
                _ => throw new ArgumentException("Invalid transport line service command.", nameof(command))
            }) { }

        private TransportLineServiceTarget((long Index, long Version, string Kind, string Expected, string Desired) value)
            : this(checked((int)value.Index), checked((int)value.Version), value.Kind, value.Expected, value.Desired) { }

        public TransportLineServiceTarget(int index, int version, string kind, string expected, string desired)
        {
            if (index <= 0 || version <= 0 || !IsValue(kind, expected) || !IsValue(kind, desired))
                throw new ArgumentException("Invalid transport line service target.");
            (Index, Version, Kind, Expected, Desired) = (index, version, kind, expected, desired);
        }

        public int Index { get; }
        public int Version { get; }
        public string Kind { get; }
        public string Expected { get; }
        public string Desired { get; }

        private static bool IsValue(string kind, string value) => kind switch {
            "activation" => value is "active" or "inactive",
            "schedule" => value is "day" or "night" or "dayAndNight",
            _ => false
        };

        internal bool SameIntent(TransportLineServiceTarget other) => Index == other.Index && Version == other.Version &&
            Kind == other.Kind && Expected == other.Expected && Desired == other.Desired;

        internal TransportLineServiceCommand ToContract() => Kind == "activation"
            ? new TransportLineServiceCommandActivation { Kind = Kind, Line = new() { Index = Index, Version = Version },
                Expected = Expected, Desired = Desired }
            : new TransportLineServiceCommandSchedule { Kind = Kind, Line = new() { Index = Index, Version = Version },
                Expected = Expected, Desired = Desired };
    }

    public sealed class TransportLineServiceFinished : NativeMutationFinished
    {
        public TransportLineServiceFinished(string operationId, SubmissionKnowledge submission, string reason, string? observed = null)
            : base(operationId, submission, reason)
        {
            if (observed != null && (submission == SubmissionKnowledge.Unknown ||
                observed is not ("active" or "inactive" or "day" or "night" or "dayAndNight")))
                throw new ArgumentException("Invalid transport line service evidence.", nameof(observed));
            Observed = observed;
        }

        public string? Observed { get; }
        public override string State => Observed != null ? "succeeded" : MayHaveApplied ? "unknown" : "failed";

        internal override bool Matches(OperationTarget target) => target is TransportLineServiceTarget service &&
            (Observed == null || Observed == service.Desired &&
                (Submission == SubmissionKnowledge.Submitted || service.Expected == service.Desired));

        internal TransportLineServiceReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observed
        };
    }

    public sealed class TransportLineServiceHistorySnapshot
    {
        internal TransportLineServiceHistorySnapshot(TransportLineServiceRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext), new TransportLineServiceTarget(row.Target),
                new TransportLineServiceFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, row.Receipt.Observed)) { }

        private TransportLineServiceHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            TransportLineServiceTarget target, TransportLineServiceFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid transport line service history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private TransportLineServiceTarget Target { get; }
        private TransportLineServiceFinished Receipt { get; }

        internal TransportLineServiceRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static TransportLineServiceHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (TransportLineServiceTarget)facts.Intent.Target, (TransportLineServiceFinished)facts.MutationFinal!);
    }
}