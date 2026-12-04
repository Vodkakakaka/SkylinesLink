using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class ObjectNameHistorySnapshot
    {
        internal ObjectNameHistorySnapshot(ObjectNameChangeRecord value)
        {
            TerminalSequence = value.TerminalSequence;
            Key = new SubmissionKey(value.SubmissionKey.WriteContextId, value.SubmissionKey.RequestId);
            Source = HistoryRecordSnapshot.ReadContext(value.SourceContext);
            Target = new ObjectNameChangeTarget(checked((int)value.Target.RequestedIndex), checked((int)value.Target.RequestedVersion),
                checked((int)value.Target.TargetIndex), checked((int)value.Target.TargetVersion), value.Target.Name);
            var receipt = value.Receipt;
            Receipt = new ObjectNameChangeFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(receipt.SubmissionKnowledge),
                receipt.ReasonCode, receipt.Readback is { } name ? new ObjectNameReadback(name.CustomName, name.NativeLabel) : null);
            if (Source.State != "ready" || Source.Generation <= 0 || !Receipt.Matches(Target))
                throw new ArgumentException("Object naming history facts are invalid.");
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private ObjectNameChangeTarget Target { get; }
        private ObjectNameChangeFinished Receipt { get; }

        internal ObjectNameChangeRecord ToContract() => Create(TerminalSequence, Key, Source, Target, Receipt);

        internal static ObjectNameChangeRecord FromOperationFacts(JournalOperationFacts facts) =>
            Create(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (ObjectNameChangeTarget)facts.Intent.Target, (ObjectNameChangeFinished)facts.MutationFinal!);

        private static ObjectNameChangeRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot source,
            ObjectNameChangeTarget target, ObjectNameChangeFinished receipt) => new ObjectNameChangeRecord {
                TerminalSequence = sequence, OperationId = receipt.OperationId,
                SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
                SourceContext = HistoryRecordSnapshot.WriteContext(source), Target = WriteTarget(target), Receipt = WriteReceipt(receipt)
            };

        internal static ObjectNameChangeRecordTarget WriteTarget(ObjectNameChangeTarget target) => new ObjectNameChangeRecordTarget {
            RequestedIndex = target.RequestedIndex, RequestedVersion = target.RequestedVersion,
            TargetIndex = target.TargetIndex, TargetVersion = target.TargetVersion, Name = target.Name
        };

        internal static ObjectNameChangeRecordReceipt WriteReceipt(ObjectNameChangeFinished result) => new ObjectNameChangeRecordReceipt {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(result.Submission), ReasonCode = result.ReasonCode,
            Readback = result.Readback is { } name ? new ObjectNameChangeReadback { CustomName = name.CustomName, NativeLabel = name.NativeLabel } : null
        };
    }
}
