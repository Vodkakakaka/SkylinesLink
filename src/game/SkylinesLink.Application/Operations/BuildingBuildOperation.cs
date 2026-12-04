using System;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class BuildingBuildTarget : OperationTarget
    {
        private readonly JObject command;

        public BuildingBuildTarget(BuildingBuildCommand command) : this(
            (JObject)ContractCodec.EncodeBuildingBuildCommand(command ?? throw new ArgumentNullException(nameof(command))),
            command.Asset.Index, command.Asset.Version, command.Scope.InstanceId, command.Scope.Generation, command.Quote.Cost)
        {
            if (command.Relocation.HasValue)
            {
                var original = command.Relocation.Value.Building;
                OriginalBuilding = ((int)original.Index, (int)original.Version);
            }
        }

        public BuildingBuildTarget(FixedUpgradeInstallCommand command) : this(
            (JObject)ContractCodec.EncodeFixedUpgradeInstallCommand(command ?? throw new ArgumentNullException(nameof(command))),
            command.Upgrade.Index, command.Upgrade.Version, command.Scope.InstanceId, command.Scope.Generation, command.Quote.Cost)
        {
            if (command.Upgrade.Index <= 0 || command.Upgrade.Version <= 0)
                throw new ArgumentException("A fixed upgrade requires a registered asset.", nameof(command));
            FixedUpgradeBuilding = ((int)command.Building.Index, (int)command.Building.Version);
        }

        public BuildingBuildTarget(FixedUpgradeInstallCommandV2 command) : this(
            (JObject)ContractCodec.EncodeFixedUpgradeInstallCommandV2(command ?? throw new ArgumentNullException(nameof(command))),
            command.Upgrade.Index, command.Upgrade.Version, command.Scope.InstanceId, command.Scope.Generation, command.Quote.Cost)
        {
            if (command.Upgrade.Index <= 0 || command.Upgrade.Version <= 0)
                throw new ArgumentException("A fixed upgrade requires a registered asset.", nameof(command));
            FixedUpgradeBuilding = ((int)command.Building.Index, (int)command.Building.Version);
        }

        private BuildingBuildTarget(JObject command, long assetIndex, long assetVersion, string instanceId, string generation, long cost)
        {
            this.command = command;
            if ((assetIndex == 0 && assetVersion == 0) ||
                !long.TryParse(generation, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) ||
                parsed <= 0 || generation != parsed.ToString(CultureInfo.InvariantCulture))
                throw new ArgumentException("Building construction requires a current asset and loading generation.", nameof(command));
            InstanceId = instanceId;
            Generation = parsed;
            ExpectedCost = (int)cost;
        }

        public string InstanceId { get; }
        public long Generation { get; }
        public int ExpectedCost { get; }
        internal (int Index, int Version)? OriginalBuilding { get; }
        internal (int Index, int Version)? FixedUpgradeBuilding { get; }
        public bool IsFixedUpgrade => FixedUpgradeBuilding.HasValue;
        public BuildingBuildCommand ToCommand() => ContractCodec.DecodeBuildingBuildCommand(command);
        public FixedUpgradeInstallCommand ToFixedUpgrade() => ContractCodec.DecodeFixedUpgradeInstallCommand(command);
        public FixedUpgradeInstallCommandV2 ToFixedUpgradeV2() => ContractCodec.DecodeFixedUpgradeInstallCommandV2(command);
        public JObject CommandFacts() => (JObject)command.DeepClone();
        internal string IntentFacts() => command.ToString(Formatting.None);
        internal bool MatchesScope(WorldContextSnapshot source) =>
            source.State == "ready" && source.InstanceId == InstanceId && source.Generation == Generation;
        internal bool SameIntent(BuildingBuildTarget other) => JToken.DeepEquals(command, other.command);
    }

    public sealed class BuildingBuildFinished : NativeMutationFinished
    {
        public BuildingBuildFinished(string operationId, SubmissionKnowledge submission, string reasonCode,
            (int Index, int Version)? building = null, int? charge = null, bool notificationQueued = false)
            : this(operationId, submission, reasonCode, building, charge, notificationQueued, false, null, false) { }

        public static BuildingBuildFinished FixedUpgrade(string operationId, SubmissionKnowledge submission, string reasonCode,
            (int Index, int Version)? building = null, (int Index, int Version)? upgrade = null, int? charge = null,
            bool notificationQueued = false, bool registered = false) =>
            new BuildingBuildFinished(operationId, submission, reasonCode, building, charge, notificationQueued, true, upgrade, registered);

        private BuildingBuildFinished(string operationId, SubmissionKnowledge submission, string reasonCode,
            (int Index, int Version)? building, int? charge, bool notificationQueued, bool fixedUpgrade,
            (int Index, int Version)? upgrade, bool registered)
            : base(operationId, submission, reasonCode)
        {
            if (charge == int.MinValue || !fixedUpgrade && charge < 0 ||
                submission == SubmissionKnowledge.NotSubmitted && charge.HasValue ||
                building.HasValue != (submission == SubmissionKnowledge.Submitted) ||
                building is { } built && (built.Index < 1 || built.Version < 1 || !charge.HasValue) ||
                notificationQueued && !building.HasValue ||
                fixedUpgrade && building.HasValue != upgrade.HasValue ||
                upgrade is { } installed && (installed.Index < 1 || installed.Version < 1 || building == upgrade) ||
                registered && !upgrade.HasValue)
                throw new ArgumentException("Building evidence must match the native submission.");
            Building = building;
            Charge = charge;
            NotificationQueued = notificationQueued;
            IsFixedUpgrade = fixedUpgrade;
            Upgrade = upgrade;
            Registered = registered;
        }

        public (int Index, int Version)? Building { get; }
        public int? Charge { get; }
        public bool NotificationQueued { get; }
        public bool IsFixedUpgrade { get; }
        public (int Index, int Version)? Upgrade { get; }
        public bool Registered { get; }
        public override string State => NotificationQueued && (!IsFixedUpgrade || Registered) ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) =>
            target is BuildingBuildTarget expected && expected.IsFixedUpgrade == IsFixedUpgrade &&
            (Charge is not int amount || (expected.ExpectedCost < 0
                ? amount >= expected.ExpectedCost && amount <= 0
                : amount == expected.ExpectedCost)) &&
            (!Building.HasValue || (expected.FixedUpgradeBuilding ?? expected.OriginalBuilding) is not { } parent || Building == parent);
    }
}
