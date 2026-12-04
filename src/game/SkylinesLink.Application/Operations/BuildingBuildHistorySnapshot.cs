using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class BuildingBuildHistorySnapshot
    {
        private readonly WorldContextSnapshot source;
        private readonly BuildingBuildTarget target;
        private readonly BuildingBuildFinished receipt;

        internal BuildingBuildHistorySnapshot(BuildingBuildRecord record)
        {
            TerminalSequence = record.TerminalSequence;
            Key = new SubmissionKey(record.SubmissionKey.WriteContextId, record.SubmissionKey.RequestId);
            source = HistoryRecordSnapshot.ReadContext(record.SourceContext);
            target = new BuildingBuildTarget(record.Target);
            var native = record.Receipt;
            receipt = new BuildingBuildFinished(record.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(native.SubmissionKnowledge),
                native.ReasonCode, native.Building is { } built ? ((int)built.Index, (int)built.Version) : null,
                (int?)native.Charge, native.NotificationQueued);
            RequireMatch();
        }

        internal BuildingBuildHistorySnapshot(FixedUpgradeRecord record)
        {
            TerminalSequence = record.TerminalSequence;
            Key = new SubmissionKey(record.SubmissionKey.WriteContextId, record.SubmissionKey.RequestId);
            source = HistoryRecordSnapshot.ReadContext(record.SourceContext);
            target = new BuildingBuildTarget(record.Target);
            var native = record.Receipt;
            receipt = BuildingBuildFinished.FixedUpgrade(record.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(native.SubmissionKnowledge),
                native.ReasonCode, native.Building is { } parent ? ((int)parent.Index, (int)parent.Version) : null,
                native.Upgrade is { } added ? ((int)added.Index, (int)added.Version) : null,
                (int?)native.Charge, native.NotificationQueued, native.Registered);
            RequireMatch();
        }

        internal BuildingBuildHistorySnapshot(FixedUpgradeRecordV2 record) : this(
            record.TerminalSequence, new SubmissionKey(record.SubmissionKey.WriteContextId, record.SubmissionKey.RequestId),
            HistoryRecordSnapshot.ReadContext(record.SourceContext), new BuildingBuildTarget(record.Target),
            BuildingBuildFinished.FixedUpgrade(record.OperationId,
                HistoryRecordSnapshot.Parse<SubmissionKnowledge>(record.Receipt.SubmissionKnowledge), record.Receipt.ReasonCode,
                record.Receipt.Building is { } parent ? ((int)parent.Index, (int)parent.Version) : null,
                record.Receipt.Upgrade is { } added ? ((int)added.Index, (int)added.Version) : null,
                (int?)record.Receipt.Charge, record.Receipt.NotificationQueued, record.Receipt.Registered)) { }

        private BuildingBuildHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            BuildingBuildTarget target, BuildingBuildFinished receipt)
        {
            TerminalSequence = sequence;
            Key = key;
            this.source = source;
            this.target = target;
            this.receipt = receipt;
            RequireMatch();
        }

        private void RequireMatch()
        {
            if (!target.MatchesScope(source) || !receipt.Matches(target))
                throw new ArgumentException("Building history does not match the submitted candidate.");
        }

        internal long TerminalSequence { get; }
        internal SubmissionKey Key { get; }
        internal string OperationId => receipt.OperationId;
        public bool IsFixedUpgrade => target.IsFixedUpgrade;
        internal BuildingBuildRecord ToContract() => Create(TerminalSequence, Key, source, target, receipt);
        internal FixedUpgradeRecord ToFixedContract() => CreateFixed(TerminalSequence, Key, source, target, receipt);
        internal static BuildingBuildRecord FromOperationFacts(JournalOperationFacts facts) =>
            Create(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (BuildingBuildTarget)facts.Intent.Target, (BuildingBuildFinished)facts.MutationFinal!);
        internal bool HasSignedQuote => target.IsFixedUpgrade && target.ExpectedCost < 0;
        internal static BuildingBuildHistorySnapshot FromFixedFacts(JournalOperationFacts facts) =>
            new BuildingBuildHistorySnapshot(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (BuildingBuildTarget)facts.Intent.Target, (BuildingBuildFinished)facts.MutationFinal!);

        internal FixedUpgradeRecordV2 ToFixedContractV2() => new() {
            TerminalSequence = TerminalSequence, OperationId = receipt.OperationId,
            SubmissionKey = new OperationSubmissionKey { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(source), Target = target.ToFixedUpgradeV2(), Receipt = WriteFixedReceiptV2(receipt),
        };

        internal static FixedUpgradeRecordReceiptV2 WriteFixedReceiptV2(BuildingBuildFinished result) => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(result.Submission), ReasonCode = result.ReasonCode,
            Charge = result.Charge, NotificationQueued = result.NotificationQueued, Registered = result.Registered,
            Building = result.Building is { } parent ? new() { Index = parent.Index, Version = parent.Version } : null,
            Upgrade = result.Upgrade is { } added ? new() { Index = added.Index, Version = added.Version } : null,
        };

        private static BuildingBuildRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot scope,
            BuildingBuildTarget command, BuildingBuildFinished result) => new() {
                TerminalSequence = sequence, OperationId = result.OperationId,
                SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
                SourceContext = HistoryRecordSnapshot.WriteContext(scope), Target = command.ToCommand(), Receipt = WriteReceipt(result),
            };

        internal static BuildingBuildRecordReceipt WriteReceipt(BuildingBuildFinished result) => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(result.Submission), ReasonCode = result.ReasonCode,
            Charge = result.Charge, NotificationQueued = result.NotificationQueued,
            Building = result.Building is { } built ? new BuildingBuildRecordReceiptBuilding { Index = built.Index, Version = built.Version } : null,
        };

        private static FixedUpgradeRecord CreateFixed(long sequence, SubmissionKey key, WorldContextSnapshot scope,
            BuildingBuildTarget command, BuildingBuildFinished result) => new() {
                TerminalSequence = sequence, OperationId = result.OperationId,
                SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
                SourceContext = HistoryRecordSnapshot.WriteContext(scope), Target = command.ToFixedUpgrade(), Receipt = WriteFixedReceipt(result),
            };

        internal static FixedUpgradeRecordReceipt WriteFixedReceipt(BuildingBuildFinished result) => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(result.Submission), ReasonCode = result.ReasonCode,
            Charge = result.Charge, NotificationQueued = result.NotificationQueued, Registered = result.Registered,
            Building = result.Building is { } parent ? new() { Index = parent.Index, Version = parent.Version } : null,
            Upgrade = result.Upgrade is { } added ? new() { Index = added.Index, Version = added.Version } : null,
        };
    }
}
