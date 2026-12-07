using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class TransportLineColorTarget : OperationTarget
    {
        public TransportLineColorTarget(int index, int version, uint expected, uint desired)
        {
            if (index <= 0 || version <= 0) throw new ArgumentException("Invalid transport line reference.");
            (Index, Version, Expected, Desired) = (index, version, expected, desired);
        }

        public int Index { get; }
        public int Version { get; }
        public uint Expected { get; }
        public uint Desired { get; }

        internal bool SameIntent(TransportLineColorTarget other) => Index == other.Index && Version == other.Version &&
            Expected == other.Expected && Desired == other.Desired;

        public static uint Pack(LineColor color) => Pack(checked((byte)color.Red), checked((byte)color.Green),
            checked((byte)color.Blue), checked((byte)color.Alpha));

        public static uint Pack(byte red, byte green, byte blue, byte alpha) =>
            (uint)red << 24 | (uint)green << 16 | (uint)blue << 8 | alpha;

        internal static LineColor Unpack(uint color) => new() {
            Red = color >> 24, Green = color >> 16 & 255, Blue = color >> 8 & 255, Alpha = color & 255,
        };

        internal static TransportLineColorTarget FromContract(TransportLineColorCommand value) =>
            new(checked((int)value.Line.Index), checked((int)value.Line.Version), Pack(value.Expected), Pack(value.Desired));

        internal TransportLineColorCommand ToContract() => new() {
            Line = new() { Index = Index, Version = Version }, Expected = Unpack(Expected), Desired = Unpack(Desired),
        };
    }

    public sealed class TransportLineColorFinished : NativeMutationFinished
    {
        public const string ReasonPrefix = "TRANSPORT_LINE_COLOR_";
        public const int MaximumRegisteredVehicles = 1024;

        public TransportLineColorFinished(string operationId, SubmissionKnowledge submission, string reason,
            uint? observed = null, int? registeredVehicles = null, int? matchingVehicles = null) : base(operationId, submission, reason)
        {
            bool hasFleet = registeredVehicles.HasValue;
            if (hasFleet != matchingVehicles.HasValue || registeredVehicles is < 0 or > MaximumRegisteredVehicles ||
                matchingVehicles < 0 || matchingVehicles > registeredVehicles ||
                hasFleet && (!observed.HasValue || submission != SubmissionKnowledge.Submitted) ||
                observed.HasValue && submission == SubmissionKnowledge.Unknown ||
                (reason == ReasonPrefix + "UNCHANGED") != (observed.HasValue && submission == SubmissionKnowledge.NotSubmitted) ||
                reason == ReasonPrefix + "VERIFIED" && (!hasFleet || matchingVehicles != registeredVehicles))
                throw new ArgumentException("Invalid transport line color evidence.");
            (Observed, RegisteredVehicles, MatchingVehicles) = (observed, registeredVehicles, matchingVehicles);
        }

        public uint? Observed { get; }
        public int? RegisteredVehicles { get; }
        public int? MatchingVehicles { get; }
        public override string State => ReasonCode is ReasonPrefix + "VERIFIED" or ReasonPrefix + "UNCHANGED"
            ? "succeeded" : MayHaveApplied ? "unknown" : "failed";

        internal override bool Matches(OperationTarget target) => target is TransportLineColorTarget color &&
            (Submission != SubmissionKnowledge.Submitted || color.Expected != color.Desired) &&
            (ReasonCode == ReasonPrefix + "VERIFIED") ==
                (Submission == SubmissionKnowledge.Submitted && Observed == color.Desired && RegisteredVehicles.HasValue && RegisteredVehicles == MatchingVehicles) &&
            (ReasonCode != ReasonPrefix + "UNCHANGED" || Observed == color.Desired && color.Expected == color.Desired);

        internal LineColorObservation? Observation() => Observed is uint value ? new() {
            Color = TransportLineColorTarget.Unpack(value), RegisteredVehicles = RegisteredVehicles, MatchingVehicles = MatchingVehicles,
        } : null;

        internal TransportLineColorReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observation(),
        };

        internal static TransportLineColorFinished FromContract(string id, string submission, string reason, LineColorObservation? observation) =>
            new(id, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(submission), reason,
                observation == null ? null : TransportLineColorTarget.Pack(observation.Color),
                checked((int?)observation?.RegisteredVehicles), checked((int?)observation?.MatchingVehicles));
    }

    public sealed class TransportLineColorHistorySnapshot
    {
        internal TransportLineColorHistorySnapshot(TransportLineColorRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext), TransportLineColorTarget.FromContract(row.Target),
                TransportLineColorFinished.FromContract(row.OperationId, row.Receipt.SubmissionKnowledge, row.Receipt.ReasonCode, row.Receipt.Observed)) { }

        private TransportLineColorHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            TransportLineColorTarget target, TransportLineColorFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid transport line color history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private TransportLineColorTarget Target { get; }
        private TransportLineColorFinished Receipt { get; }

        internal TransportLineColorRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract(),
        };

        internal static TransportLineColorHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (TransportLineColorTarget)facts.Intent.Target, (TransportLineColorFinished)facts.MutationFinal!);
    }
}
