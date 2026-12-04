using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class RoadZoningHistorySnapshot
    {
        internal RoadZoningHistorySnapshot(RoadZoningRecord value)
            : this(value.TerminalSequence, ReadKey(value.SubmissionKey), HistoryRecordSnapshot.ReadContext(value.SourceContext),
                new RoadZoningTarget(value.Target.Query, value.Target.CandidateVersion),
                new RoadZoningFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(value.Receipt.SubmissionKnowledge),
                    value.Receipt.ReasonCode, value.Receipt.ObservedEnabledSides, value.Receipt.CellsVerified, value.Receipt.EntrancesVerified)) { }

        internal RoadZoningHistorySnapshot(RoadZoningRecordV2 value)
            : this(value.TerminalSequence, ReadKey(value.SubmissionKey), HistoryRecordSnapshot.ReadContext(value.SourceContext),
                new RoadZoningTarget(value.Target.Query, value.Target.CandidateVersion, checked((int)value.Target.ExpectedNetAmount)),
                new RoadZoningFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(value.Receipt.SubmissionKnowledge),
                    value.Receipt.ReasonCode, value.Receipt.ObservedEnabledSides, value.Receipt.CellsVerified, value.Receipt.EntrancesVerified,
                    checked((int?)value.Receipt.SettledNetAmount))) { }

        private RoadZoningHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source, RoadZoningTarget target, RoadZoningFinished receipt)
        {
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
            if (!Target.MatchesScope(Source) || !Receipt.Matches(Target))
                throw new ArgumentException("Road zoning history must retain its submitted scope, sides and settlement.");
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private RoadZoningTarget Target { get; }
        private RoadZoningFinished Receipt { get; }
        internal bool HasSettlementEvidence => Target.ExpectedNetAmount != 0 || Receipt.SettledNetAmount.HasValue;

        internal RoadZoningRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId, SubmissionKey = WriteKey(),
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = WriteTarget(Target), Receipt = WriteReceipt(Receipt)
        };

        internal RoadZoningRecordV2 ToContractV2() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId, SubmissionKey = WriteKey(),
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = WriteTargetV2(Target), Receipt = WriteReceiptV2(Receipt)
        };

        internal static RoadZoningHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (RoadZoningTarget)facts.Intent.Target, (RoadZoningFinished)facts.MutationFinal!);

        private static SubmissionKey ReadKey(OperationSubmissionKey key) => new(key.WriteContextId, key.RequestId);
        private OperationSubmissionKey WriteKey() => new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId };

        internal static RoadZoningCommand WriteTarget(RoadZoningTarget target)
        {
            if (target.ExpectedNetAmount != 0) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
            return new RoadZoningCommand { CandidateVersion = target.CandidateVersion, Query = target.ToQuery() };
        }

        internal static RoadZoningRecordReceipt WriteReceipt(RoadZoningFinished receipt)
        {
            if (receipt.SettledNetAmount.HasValue) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
            return new RoadZoningRecordReceipt {
                SubmissionKnowledge = HistoryRecordSnapshot.Lower(receipt.Submission), ReasonCode = receipt.ReasonCode,
                ObservedEnabledSides = receipt.ObservedEnabledSides, CellsVerified = receipt.CellsVerified,
                EntrancesVerified = receipt.EntrancesVerified
            };
        }

        internal static RoadZoningCommandV2 WriteTargetV2(RoadZoningTarget target) => new() {
            CandidateVersion = target.CandidateVersion, Query = target.ToQuery(), ExpectedNetAmount = target.ExpectedNetAmount
        };

        internal static RoadZoningRecordReceiptV2 WriteReceiptV2(RoadZoningFinished receipt) => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(receipt.Submission), ReasonCode = receipt.ReasonCode,
            ObservedEnabledSides = receipt.ObservedEnabledSides, CellsVerified = receipt.CellsVerified,
            EntrancesVerified = receipt.EntrancesVerified, SettledNetAmount = receipt.SettledNetAmount
        };
    }
}
