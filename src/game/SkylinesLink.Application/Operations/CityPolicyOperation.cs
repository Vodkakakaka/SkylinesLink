using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class CityPolicyTarget : OperationTarget
    {
        public CityPolicyTarget(int index, int version, (bool Active, double? Adjustment) expected,
            (bool Active, double? Adjustment) desired, (int Index, int Version)? replaces,
            (int Index, int Version)? district = null)
        {
            if (index <= 0 || version <= 0 || replaces is { } peer &&
                (peer.Index <= 0 || peer.Version <= 0 || peer == (index, version) || !desired.Active) ||
                district is { } area && (area.Index <= 0 || area.Version <= 0))
                throw new ArgumentException("Invalid city policy reference.");
            Index = index;
            Version = version;
            Expected = Normalize(expected);
            Desired = Normalize(desired);
            Replaces = replaces;
            District = district;
        }

        public CityPolicyTarget(CityPolicyCommand command)
            : this(checked((int)command.Policy.Index), checked((int)command.Policy.Version),
                (command.Expected.Active, command.Expected.Adjustment), (command.Desired.Active, command.Desired.Adjustment),
                command.Replaces is { } peer ? (checked((int)peer.Index), checked((int)peer.Version)) : ((int, int)?)null,
                command.District.HasValue
                    ? (checked((int)command.District.Value.Index), checked((int)command.District.Value.Version))
                    : ((int, int)?)null) { }

        public int Index { get; }
        public int Version { get; }
        public (bool Active, double? Adjustment) Expected { get; }
        public (bool Active, double? Adjustment) Desired { get; }
        public (int Index, int Version)? Replaces { get; }
        public (int Index, int Version)? District { get; }
        public bool HasChange => Expected != Desired || Replaces.HasValue;

        internal bool SameIntent(CityPolicyTarget other) => Index == other.Index && Version == other.Version &&
            Expected == other.Expected && Desired == other.Desired && Replaces == other.Replaces && District == other.District;

        internal CityPolicyCommand ToContract() => new() {
            Policy = new() { Index = Index, Version = Version },
            District = District is { } district ? new(new CityPolicyCommandDistrict { Index = district.Index, Version = district.Version }) : default,
            Expected = ToState(Expected),
            Desired = ToState(Desired),
            Replaces = Replaces is { } peer ? new() { Index = peer.Index, Version = peer.Version } : null
        };

        internal static CityPolicyState ToState((bool Active, double? Adjustment) value) =>
            new() { Active = value.Active, Adjustment = value.Adjustment };

        private static (bool Active, double? Adjustment) Normalize((bool Active, double? Adjustment) value)
        {
            if (!value.Adjustment.HasValue) return value;
            float native = (float)value.Adjustment.Value;
            if (float.IsNaN(native) || float.IsInfinity(native))
                throw new ArgumentException("Policy adjustment cannot be represented by the game.");
            return (value.Active, native);
        }
    }

    public sealed class CityPolicyFinished : NativeMutationFinished
    {
        public CityPolicyFinished(string id, SubmissionKnowledge submission, string reason,
            (bool Active, double? Adjustment)? observed = null) : base(id, submission, reason)
        {
            if (observed.HasValue && (submission == SubmissionKnowledge.Unknown ||
                observed.Value.Adjustment is double amount && (double.IsNaN(amount) || double.IsInfinity(amount) ||
                    amount != (float)amount)))
                throw new ArgumentException("Invalid city policy readback.", nameof(observed));
            Observed = observed;
        }

        public (bool Active, double? Adjustment)? Observed { get; }
        public override string State => Observed.HasValue ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is CityPolicyTarget policy &&
            (Submission != SubmissionKnowledge.Submitted || policy.HasChange) &&
            (!Observed.HasValue || Observed.Value == policy.Desired &&
                (Submission == SubmissionKnowledge.Submitted || !policy.HasChange));
        internal CityPolicyReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission),
            ReasonCode = ReasonCode,
            Observed = Observed is { } value ? CityPolicyTarget.ToState(value) : null
        };
    }

    public sealed class CityPolicyHistorySnapshot
    {
        internal CityPolicyHistorySnapshot(CityPolicyRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext), new CityPolicyTarget(row.Target),
                new CityPolicyFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, row.Receipt.Observed is { } state
                        ? (state.Active, state.Adjustment) : ((bool, double?)?)null)) { }

        private CityPolicyHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            CityPolicyTarget target, CityPolicyFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid city policy history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private CityPolicyTarget Target { get; }
        private CityPolicyFinished Receipt { get; }
        internal CityPolicyRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static CityPolicyHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (CityPolicyTarget)facts.Intent.Target, (CityPolicyFinished)facts.MutationFinal!);
    }
}
