using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class BuildingServiceDistrictTarget : OperationTarget
    {
        public BuildingServiceDistrictTarget(int index, int version, int districtIndex, int districtVersion, string districtType, bool expected, bool desired)
        {
            if (index <= 0 || version <= 0 || districtIndex <= 0 || districtVersion <= 0 || districtType is not ("district" or "overlay"))
                throw new ArgumentException("Invalid building service district target.");
            (Index, Version, DistrictIndex, DistrictVersion, DistrictType, Expected, Desired) =
                (index, version, districtIndex, districtVersion, districtType, expected, desired);
        }

        public int Index { get; }
        public int Version { get; }
        public int DistrictIndex { get; }
        public int DistrictVersion { get; }
        public string DistrictType { get; }
        public bool Expected { get; }
        public bool Desired { get; }

        internal bool SameIntent(BuildingServiceDistrictTarget target) => Index == target.Index && Version == target.Version &&
            DistrictIndex == target.DistrictIndex && DistrictVersion == target.DistrictVersion &&
            DistrictType == target.DistrictType && Expected == target.Expected && Desired == target.Desired;

        internal BuildingServiceDistrictCommand ToContract() => new() {
            Building = new() { Index = Index, Version = Version }, District = new() { Index = DistrictIndex, Version = DistrictVersion },
            DistrictType = DistrictType, Expected = Expected, Desired = Desired
        };
    }

    public sealed class BuildingServiceDistrictFinished : NativeMutationFinished
    {
        public BuildingServiceDistrictFinished(string operationId, SubmissionKnowledge submission, string reasonCode, bool? observed = null)
            : base(operationId, submission, reasonCode)
        {
            if (observed.HasValue && submission == SubmissionKnowledge.Unknown)
                throw new ArgumentException("Unconfirmed submission cannot claim verified assignment evidence.", nameof(observed));
            Observed = observed;
        }

        public bool? Observed { get; }
        public override string State => Observed.HasValue ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is BuildingServiceDistrictTarget change &&
            (!Observed.HasValue || Observed == change.Desired && (Submission == SubmissionKnowledge.Submitted || change.Expected == change.Desired));

        internal BuildingServicePolicyReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observed
        };
    }

    public sealed class BuildingServiceDistrictHistorySnapshot
    {
        internal BuildingServiceDistrictHistorySnapshot(BuildingServiceDistrictRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext),
                new BuildingServiceDistrictTarget(checked((int)row.Target.Building.Index), checked((int)row.Target.Building.Version),
                    checked((int)row.Target.District.Index), checked((int)row.Target.District.Version),
                    row.Target.DistrictType, row.Target.Expected, row.Target.Desired),
                new BuildingServiceDistrictFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, row.Receipt.Observed)) { }

        private BuildingServiceDistrictHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            BuildingServiceDistrictTarget target, BuildingServiceDistrictFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid facility assignment history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private BuildingServiceDistrictTarget Target { get; }
        private BuildingServiceDistrictFinished Receipt { get; }

        internal BuildingServiceDistrictRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static BuildingServiceDistrictHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (BuildingServiceDistrictTarget)facts.Intent.Target, (BuildingServiceDistrictFinished)facts.MutationFinal!);
    }
}
