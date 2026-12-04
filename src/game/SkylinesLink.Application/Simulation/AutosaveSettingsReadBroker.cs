using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Simulation
{
    public readonly struct AutosaveSettingsValues : IEquatable<AutosaveSettingsValues>
    {
        public AutosaveSettingsValues(bool enabled, int intervalSeconds, int retentionCount)
        {
            Enabled = enabled;
            IntervalSeconds = intervalSeconds;
            RetentionCount = retentionCount;
        }

        public bool Enabled { get; }
        public int IntervalSeconds { get; }
        public int RetentionCount { get; }

        public bool Equals(AutosaveSettingsValues other) => Enabled == other.Enabled &&
            IntervalSeconds == other.IntervalSeconds && RetentionCount == other.RetentionCount;
        public override bool Equals(object? value) => value is AutosaveSettingsValues other && Equals(other);
        public override int GetHashCode() => (Enabled, IntervalSeconds, RetentionCount).GetHashCode();
    }

    public sealed class AutosaveSettingsCapture
    {
        public AutosaveSettingsCapture(WorldContextSnapshot scope, AutosaveSettingsValues values,
            List<long> availableIntervals, List<long> availableRetentionCounts)
        {
            Scope = scope;
            Values = values;
            AvailableIntervals = availableIntervals;
            AvailableRetentionCounts = availableRetentionCounts;
        }

        public WorldContextSnapshot Scope { get; }
        internal AutosaveSettingsValues Values { get; }
        internal List<long> AvailableIntervals { get; }
        internal List<long> AvailableRetentionCounts { get; }
    }

    public sealed class AutosaveSettingsReadBroker : ScopedReadBroker<ValueTuple, AutosaveSettingsCapture>
    {
        public AutosaveSettingsReadBroker(WorldContextTracker context) : base(context, null, allowMenu: true) { }

        public ReadLease Capture() => Request(default);

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeAutosaveSettingsResult(
            new AutosaveSettingsResultUnavailable { Kind = "unavailable", Reason = reason });

        private protected override WorldContextSnapshot ScopeOf(AutosaveSettingsCapture capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "settings";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);

        private protected override JToken Encode(AutosaveSettingsCapture capture, CaptureWork work) => ContractCodec.EncodeAutosaveSettingsResult(
            new AutosaveSettingsResultSettings
            {
                Kind = "settings", SettingsScope = "user", Enabled = capture.Values.Enabled,
                IntervalSeconds = capture.Values.IntervalSeconds, RetentionCount = capture.Values.RetentionCount,
                AvailableIntervals = capture.AvailableIntervals, AvailableRetentionCounts = capture.AvailableRetentionCounts,
                Scope = new AutosaveSettingsResultSettingsScope { InstanceId = capture.Scope.InstanceId,
                    Generation = capture.Scope.Generation.ToString(CultureInfo.InvariantCulture), GameState = capture.Scope.State }
            });
    }
}
