using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class BuildingServicePolicyTarget : OperationTarget
    {
        public BuildingServicePolicyTarget(int index, int version, string policy, bool expected, bool desired)
        {
            if (index <= 0 || version <= 0 || policy is not ("inactive" or "emptying"))
                throw new ArgumentException("Invalid building service policy target.");
            (Index, Version, Policy, Expected, Desired) = (index, version, policy, expected, desired);
        }

        public int Index { get; }
        public int Version { get; }
        public string Policy { get; }
        public bool Expected { get; }
        public bool Desired { get; }

        internal bool SameIntent(BuildingServicePolicyTarget target) => Index == target.Index && Version == target.Version &&
            Policy == target.Policy && Expected == target.Expected && Desired == target.Desired;

        internal BuildingServicePolicyCommand ToContract() => new() {
            Building = new() { Index = Index, Version = Version }, Policy = Policy, Expected = Expected, Desired = Desired
        };
    }

    public sealed class BuildingServicePolicyFinished : NativeMutationFinished
    {
        public BuildingServicePolicyFinished(string operationId, SubmissionKnowledge submission, string reasonCode, bool? observed = null)
            : base(operationId, submission, reasonCode)
        {
            if (observed.HasValue && submission == SubmissionKnowledge.Unknown)
                throw new ArgumentException("Unconfirmed submission cannot claim verified policy evidence.", nameof(observed));
            Observed = observed;
        }

        public bool? Observed { get; }
        public override string State => Observed.HasValue ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is BuildingServicePolicyTarget policy &&
            (!Observed.HasValue || Observed == policy.Desired && (Submission == SubmissionKnowledge.Submitted || policy.Expected == policy.Desired));

        internal BuildingServicePolicyReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observed
        };
    }

    public sealed class BuildingServicePolicyHistorySnapshot
    {
        internal BuildingServicePolicyHistorySnapshot(BuildingServicePolicyRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext),
                new BuildingServicePolicyTarget(checked((int)row.Target.Building.Index), checked((int)row.Target.Building.Version),
                    row.Target.Policy, row.Target.Expected, row.Target.Desired),
                new BuildingServicePolicyFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, row.Receipt.Observed)) { }

        private BuildingServicePolicyHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            BuildingServicePolicyTarget target, BuildingServicePolicyFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid facility policy history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private BuildingServicePolicyTarget Target { get; }
        private BuildingServicePolicyFinished Receipt { get; }

        internal BuildingServicePolicyRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static BuildingServicePolicyHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (BuildingServicePolicyTarget)facts.Intent.Target, (BuildingServicePolicyFinished)facts.MutationFinal!);
    }
}
