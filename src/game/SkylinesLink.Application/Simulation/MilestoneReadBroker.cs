using System;
using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Operations;

namespace SkylinesLink.Application.Simulation
{
    public sealed class PendingMilestone
    {
        public PendingMilestone(int index, int entityIndex, int entityVersion, string? blockedBy)
        { Index = index; EntityIndex = entityIndex; EntityVersion = entityVersion; BlockedBy = blockedBy; }

        internal int Index { get; }
        internal int EntityIndex { get; }
        internal int EntityVersion { get; }
        public string? BlockedBy { get; }

        public bool Matches(MilestoneCloseTarget target) => Index == target.Index &&
            EntityIndex == target.EntityIndex && EntityVersion == target.EntityVersion;
    }

    public sealed class MilestoneCapture
    {
        public MilestoneCapture(WorldContextSnapshot scope, int achievedMilestone, int currentXp, bool unlockAll, PendingMilestone? pending)
        { Scope = scope; AchievedMilestone = achievedMilestone; CurrentXp = currentXp; UnlockAll = unlockAll; Pending = pending; }

        internal WorldContextSnapshot Scope { get; }
        internal int AchievedMilestone { get; }
        internal int CurrentXp { get; }
        internal bool UnlockAll { get; }
        public PendingMilestone? Pending { get; }
    }

    public sealed class MilestoneReadBroker : ScopedReadBroker<ValueTuple, MilestoneCapture>
    {
        public MilestoneReadBroker(WorldContextTracker context) : base(context, null) { }

        public ReadLease Capture() => Request(default);

        private protected override WorldContextSnapshot ScopeOf(MilestoneCapture capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "state";
        private protected override JToken Unavailable(string reason) => CityOverviewQueryService.Unavailable(reason);

        private protected override JToken Encode(MilestoneCapture capture, CaptureWork work) => new JObject {
            ["kind"] = "state",
            ["scope"] = new JObject {
                ["instanceId"] = capture.Scope.InstanceId,
                ["generation"] = capture.Scope.Generation.ToString(CultureInfo.InvariantCulture)
            },
            ["achievedMilestone"] = capture.AchievedMilestone,
            ["currentXp"] = capture.CurrentXp,
            ["unlockAll"] = capture.UnlockAll,
            ["pending"] = capture.Pending is { } pending ? new JObject {
                ["index"] = pending.Index,
                ["entityIndex"] = pending.EntityIndex,
                ["entityVersion"] = pending.EntityVersion,
                ["close"] = pending.BlockedBy ?? "AVAILABLE"
            } : JValue.CreateNull()
        };
    }
}
