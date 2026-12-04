using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class AutosaveHistoryRecordSnapshot
    {
        internal AutosaveHistoryRecordSnapshot(AutosaveHistoryRecord value)
        {
            TerminalSequence = value.TerminalSequence;
            Key = new SubmissionKey(value.SubmissionKey.WriteContextId, value.SubmissionKey.RequestId);
            SourceContext = HistoryRecordSnapshot.ReadContext(value.SourceContext);
            Target = ReadTarget(value.Target.Expected, value.Target.Desired);
            var receipt = value.Receipt;
            Receipt = new AutosaveSettingsFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(receipt.SubmissionKnowledge),
                receipt.ReasonCode, receipt.Applied == null ? (AutosaveSettingsValues?)null : ReadValues(receipt.Applied),
                receipt.Persisted == null ? (AutosaveSettingsValues?)null : ReadValues(receipt.Persisted));
            if (!(SourceContext.State == "ready" || SourceContext.State == "menu" && SourceContext.CityId == null) || !Receipt.Matches(Target))
                throw new ArgumentException("Autosave settings history facts invalid.", nameof(value));
        }

        public long TerminalSequence { get; }
        public string OperationId => Receipt.OperationId;
        public SubmissionKey Key { get; }
        public WorldContextSnapshot SourceContext { get; }
        public AutosaveSettingsChangeTarget Target { get; }
        public AutosaveSettingsFinished Receipt { get; }

        internal AutosaveHistoryRecord ToContract() => Create(TerminalSequence, Key, SourceContext, Target, Receipt);
        internal static AutosaveHistoryRecord FromOperationFacts(JournalOperationFacts operation) =>
            Create(operation.FinalSequence!.Value, operation.Intent.Key, operation.Intent.Source,
                (AutosaveSettingsChangeTarget)operation.Intent.Target, (AutosaveSettingsFinished)operation.MutationFinal!);

        private static AutosaveHistoryRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot source,
            AutosaveSettingsChangeTarget target, AutosaveSettingsFinished receipt) => new AutosaveHistoryRecord
        {
            TerminalSequence = sequence,
            SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
            OperationId = receipt.OperationId,
            SourceContext = HistoryRecordSnapshot.WriteContext(source),
            Target = WriteTarget(target),
            Receipt = WriteReceipt(receipt)
        };

        public static AutosaveSettingsChangeTarget ReadTarget(AutosaveHistoryValues expected, AutosaveHistoryValues desired) =>
            new AutosaveSettingsChangeTarget(ReadValues(expected), ReadValues(desired));

        internal static AutosaveHistoryRecordTarget WriteTarget(AutosaveSettingsChangeTarget target) =>
            new AutosaveHistoryRecordTarget { Expected = WriteValues(target.Expected), Desired = WriteValues(target.Desired) };

        internal static AutosaveHistoryRecordReceipt WriteReceipt(AutosaveSettingsFinished receipt) => new AutosaveHistoryRecordReceipt
        {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(receipt.Submission), ReasonCode = receipt.ReasonCode,
            Applied = receipt.Applied.HasValue ? WriteValues(receipt.Applied.Value) : null,
            Persisted = receipt.Persisted.HasValue ? WriteValues(receipt.Persisted.Value) : null
        };

        private static AutosaveHistoryValues WriteValues(AutosaveSettingsValues value) =>
            new AutosaveHistoryValues { Enabled = value.Enabled, IntervalSeconds = value.IntervalSeconds, RetentionCount = value.RetentionCount };
        private static AutosaveSettingsValues ReadValues(AutosaveHistoryValues value) =>
            new AutosaveSettingsValues(value.Enabled, checked((int)value.IntervalSeconds), checked((int)value.RetentionCount));
    }
}
