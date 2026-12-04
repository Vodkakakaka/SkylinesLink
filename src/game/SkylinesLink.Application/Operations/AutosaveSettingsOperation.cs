using System;
using SkylinesLink.Application.Simulation;

namespace SkylinesLink.Application.Operations
{
    public sealed class AutosaveSettingsChangeTarget : OperationTarget
    {
        public AutosaveSettingsChangeTarget(AutosaveSettingsValues expected, AutosaveSettingsValues desired)
        {
            if (desired.IntervalSeconds <= 0 || desired.RetentionCount < 0 || desired.Equals(expected))
                throw new ArgumentException("An explicit autosave settings change is required.", nameof(desired));
            Expected = expected;
            Desired = desired;
        }
        public AutosaveSettingsValues Expected { get; }
        public AutosaveSettingsValues Desired { get; }
        public bool MayPrune => Desired.RetentionCount > 0 &&
            (Expected.Enabled != Desired.Enabled || Expected.RetentionCount <= 0 || Desired.RetentionCount < Expected.RetentionCount);
    }

    public sealed class AutosaveSettingsFinished : NativeMutationFinished
    {
        public AutosaveSettingsFinished(string operationId, SubmissionKnowledge submission, string reasonCode,
            AutosaveSettingsValues? applied = null, AutosaveSettingsValues? persisted = null) : base(operationId, submission, reasonCode)
        {
            if (submission != SubmissionKnowledge.Submitted && (applied.HasValue || persisted.HasValue) ||
                persisted.HasValue && !applied.HasValue)
                throw new ArgumentException("Inconsistent autosave settings receipt.");
            Applied = applied;
            Persisted = persisted;
        }
        public AutosaveSettingsValues? Applied { get; }
        public AutosaveSettingsValues? Persisted { get; }
        public override string State => Persisted.HasValue && Nullable.Equals(Applied, Persisted) ? "succeeded" :
            MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is AutosaveSettingsChangeTarget change &&
            (!Persisted.HasValue || Applied.GetValueOrDefault().Equals(change.Desired));
    }
}
