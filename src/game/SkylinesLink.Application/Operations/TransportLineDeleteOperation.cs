using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class TransportLineDeleteTarget : OperationTarget
    {
        public TransportLineDeleteTarget(int index, int version)
        {
            if (index <= 0 || version <= 0) throw new ArgumentException("Invalid transport line reference.");
            (Index, Version) = (index, version);
        }

        public int Index { get; }
        public int Version { get; }
        internal bool SameIntent(TransportLineDeleteTarget other) => Index == other.Index && Version == other.Version;
        internal TransportLineDeleteCommand ToContract() => new() { Line = new() { Index = Index, Version = Version } };
    }

    public sealed class TransportLineDeleteEvidence
    {
        public const int MaximumCount = 8192;

        public TransportLineDeleteEvidence(bool lineRemoved, int waypointsRemaining, int segmentsRemaining,
            int stopsMissing, int lineLinksRemaining, int otherLinksMissing)
        {
            if ((uint)waypointsRemaining > MaximumCount || (uint)segmentsRemaining > MaximumCount ||
                (uint)stopsMissing > MaximumCount || (uint)lineLinksRemaining > MaximumCount || (uint)otherLinksMissing > MaximumCount)
                throw new ArgumentException("Transport line deletion evidence exceeds its bounds.");
            (LineRemoved, WaypointsRemaining, SegmentsRemaining, StopsMissing, LineLinksRemaining, OtherLinksMissing) =
                (lineRemoved, waypointsRemaining, segmentsRemaining, stopsMissing, lineLinksRemaining, otherLinksMissing);
        }

        public bool LineRemoved { get; }
        public int WaypointsRemaining { get; }
        public int SegmentsRemaining { get; }
        public int StopsMissing { get; }
        public int LineLinksRemaining { get; }
        public int OtherLinksMissing { get; }
        public bool Verified => LineRemoved && WaypointsRemaining == 0 && SegmentsRemaining == 0 &&
            StopsMissing == 0 && LineLinksRemaining == 0 && OtherLinksMissing == 0;

        internal LineDeleteObservation ToContract() => new() {
            LineRemoved = LineRemoved, WaypointsRemaining = WaypointsRemaining, SegmentsRemaining = SegmentsRemaining,
            StopsMissing = StopsMissing, LineLinksRemaining = LineLinksRemaining, OtherLinksMissing = OtherLinksMissing
        };

        internal static TransportLineDeleteEvidence FromContract(LineDeleteObservation value) => new(
            value.LineRemoved, checked((int)value.WaypointsRemaining), checked((int)value.SegmentsRemaining),
            checked((int)value.StopsMissing), checked((int)value.LineLinksRemaining), checked((int)value.OtherLinksMissing));
    }

    public sealed class TransportLineDeleteFinished : NativeMutationFinished
    {
        public TransportLineDeleteFinished(string operationId, SubmissionKnowledge submission, string reason,
            TransportLineDeleteEvidence? observed = null) : base(operationId, submission, reason)
        {
            if (observed != null && submission != SubmissionKnowledge.Submitted ||
                (reason == "TRANSPORT_LINE_DELETE_VERIFIED") != (observed?.Verified == true))
                throw new ArgumentException("Deletion evidence does not match its submission and result.", nameof(observed));
            Observed = observed;
        }

        public TransportLineDeleteEvidence? Observed { get; }
        public override string State => Observed?.Verified == true ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is TransportLineDeleteTarget;
        internal TransportLineDeleteReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observed?.ToContract()
        };
    }

    public sealed class TransportLineDeleteHistorySnapshot
    {
        internal TransportLineDeleteHistorySnapshot(TransportLineDeleteRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext),
                new TransportLineDeleteTarget(checked((int)row.Target.Line.Index), checked((int)row.Target.Line.Version)),
                new TransportLineDeleteFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, row.Receipt.Observed is { } evidence ? TransportLineDeleteEvidence.FromContract(evidence) : null)) { }

        private TransportLineDeleteHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            TransportLineDeleteTarget target, TransportLineDeleteFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0) throw new ArgumentException("Invalid transport line deletion source.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private TransportLineDeleteTarget Target { get; }
        private TransportLineDeleteFinished Receipt { get; }
        internal TransportLineDeleteRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = Receipt.OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static TransportLineDeleteHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (TransportLineDeleteTarget)facts.Intent.Target, (TransportLineDeleteFinished)facts.MutationFinal!);
    }
}
