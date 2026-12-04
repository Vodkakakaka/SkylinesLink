using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;

namespace SkylinesLink.Application.Simulation
{
    public readonly struct LandProgress
    {
        public LandProgress(int registeredTiles, int ownedTiles, int startTiles, int remainingPermits, bool unlockMapTiles)
        { RegisteredTiles = registeredTiles; OwnedTiles = ownedTiles; StartTiles = startTiles; RemainingPermits = remainingPermits; UnlockMapTiles = unlockMapTiles; }
        public int RegisteredTiles { get; }
        public int OwnedTiles { get; }
        public int StartTiles { get; }
        public int RemainingPermits { get; }
        public bool UnlockMapTiles { get; }
    }

    public readonly struct MilestoneReward
    {
        public MilestoneReward(int index, int requiredXp, int money, int developmentPoints, int mapTilePermits, int increaseInLoanLimit, bool unlocked)
        {
            Index = index; RequiredXp = requiredXp; Money = money; DevelopmentPoints = developmentPoints;
            MapTilePermits = mapTilePermits; IncreaseInLoanLimit = increaseInLoanLimit; Unlocked = unlocked;
        }
        public int Index { get; }
        public int RequiredXp { get; }
        public int Money { get; }
        public int DevelopmentPoints { get; }
        public int MapTilePermits { get; }
        public int IncreaseInLoanLimit { get; }
        public bool Unlocked { get; }
    }

    public sealed class ProgressionCapture
    {
        public const int MaximumMilestones = 64;

        public ProgressionCapture(WorldContextSnapshot scope, int achievedMilestone, int currentXp, bool unlockAll,
            int? developmentPoints, LandProgress? land, MilestoneReward[]? milestoneRewards,
            ProgressionProvider? tiles529 = null, TileExpansionSettings? tileSettings = null, int? grantedStartingPermits = null,
            bool? gameAchievementsEnabled = null, ProgressionProvider? achievementFixer = null, bool? fixerMonitoring = null)
        {
            Scope = scope; AchievedMilestone = achievedMilestone; CurrentXp = currentXp; UnlockAll = unlockAll;
            DevelopmentPoints = developmentPoints; Land = land;
            MilestoneRewards = milestoneRewards == null ? null : Array.AsReadOnly((MilestoneReward[])milestoneRewards.Clone());
            Tiles529 = tiles529 ?? ProgressionProvider.Unavailable("REGISTRY_UNAVAILABLE");
            TileSettings = tileSettings; GrantedStartingPermits = grantedStartingPermits;
            GameAchievementsEnabled = gameAchievementsEnabled;
            AchievementFixer = achievementFixer ?? ProgressionProvider.Unavailable("REGISTRY_UNAVAILABLE");
            FixerMonitoring = fixerMonitoring;
        }
        internal WorldContextSnapshot Scope { get; }
        internal int AchievedMilestone { get; }
        internal int CurrentXp { get; }
        internal bool UnlockAll { get; }
        internal int? DevelopmentPoints { get; }
        internal ProgressionProvider Tiles529 { get; }
        internal TileExpansionSettings? TileSettings { get; }
        internal int? GrantedStartingPermits { get; }
        internal bool? GameAchievementsEnabled { get; }
        internal ProgressionProvider AchievementFixer { get; }
        internal bool? FixerMonitoring { get; }
        internal LandProgress? Land { get; }
        internal System.Collections.Generic.IReadOnlyList<MilestoneReward>? MilestoneRewards { get; }
    }

    public sealed class ProgressionReadBroker : ScopedReadBroker<ValueTuple, ProgressionCapture>
    {
        public ProgressionReadBroker(WorldContextTracker context) : base(context, null) { }

        public ReadLease Capture() => Request(default);

        private protected override WorldContextSnapshot ScopeOf(ProgressionCapture capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "state";
        private protected override JToken Unavailable(string reason) => CityOverviewQueryService.Unavailable(reason);

        private protected override JToken Encode(ProgressionCapture capture, CaptureWork work) => new JObject {
            ["kind"] = "state",
            ["scope"] = new JObject {
                ["instanceId"] = capture.Scope.InstanceId,
                ["generation"] = capture.Scope.Generation.ToString(CultureInfo.InvariantCulture)
            },
            ["achievedMilestone"] = capture.AchievedMilestone,
            ["currentXp"] = capture.CurrentXp,
            ["unlockAll"] = capture.UnlockAll,
            ["developmentPoints"] = new JValue(capture.DevelopmentPoints),
            ["land"] = capture.Land is LandProgress land ? new JObject {
                ["registeredTiles"] = land.RegisteredTiles,
                ["ownedTiles"] = land.OwnedTiles,
                ["startTiles"] = land.StartTiles,
                ["remainingPermits"] = land.RemainingPermits,
                ["unlockMapTiles"] = land.UnlockMapTiles
            } : JValue.CreateNull(),
            ["tileExpansion"] = new JObject {
                ["provider"] = capture.Tiles529.ToResult(),
                ["settings"] = capture.TileSettings is TileExpansionSettings settings ? new JObject {
                    ["configuredUnlockMode"] = settings.ConfiguredUnlockMode,
                    ["noStartingTiles"] = settings.NoStartingTiles,
                    ["relockAllTiles"] = settings.RelockAllTiles,
                    ["upkeepMultiplier"] = new JValue(settings.UpkeepMultiplier)
                } : JValue.CreateNull(),
                ["grantedStartingPermits"] = new JValue(capture.GrantedStartingPermits)
            },
            ["achievements"] = new JObject {
                ["gameEnabled"] = new JValue(capture.GameAchievementsEnabled),
                ["fixer"] = capture.AchievementFixer.ToResult(),
                ["fixerMonitoring"] = new JValue(capture.FixerMonitoring)
            },
            ["milestoneRewards"] = capture.MilestoneRewards == null ? JValue.CreateNull() :
                new JArray(capture.MilestoneRewards.Select(reward => new JObject {
                    ["index"] = reward.Index,
                    ["requiredXp"] = reward.RequiredXp,
                    ["money"] = reward.Money,
                    ["developmentPoints"] = reward.DevelopmentPoints,
                    ["mapTilePermits"] = reward.MapTilePermits,
                    ["increaseInLoanLimit"] = reward.IncreaseInLoanLimit,
                    ["unlocked"] = reward.Unlocked
                }))
        };
    }
}
