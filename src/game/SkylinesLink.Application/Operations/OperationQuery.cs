using System;
using Newtonsoft.Json.Linq;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public static class OperationQueryService
    {
        public static JToken Execute(OperationAuthority? authority, JToken arguments, GrantSnapshot subject,
            string instanceId, long nowUnixMs)
        {
            var query = ContractCodec.DecodeOperationQueryV3(arguments);
            OperationLookupV34Result result;
            if (query.Source.HasValue && query.Source.Value == "history")
            {
                var selected = ReadHistory(authority, query.Selector, subject);
                result = new OperationLookupV34ResultHistory {
                    Kind = "history", Access = "activeAuthority", Source = selected.Source.FormatVersion == 1
                        ? new OperationHistorySourceLegacy { Kind = "legacy", Checkpoint = selected.Source.ToContract() }
                        : new OperationHistorySourceMixed { Kind = "mixed", Checkpoint = selected.Source.ToContractV2() },
                    AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified", Lookup = HistoryLookup(selected),
                };
            }
            else
            {
                var selected = authority == null ? new OperationLookupSnapshot("unavailable", reason: "JOURNAL_UNAVAILABLE")
                    : query.Selector switch
                    {
                        OperationSelectorOperationId id => authority.Lookup(id.OperationId, subject),
                        OperationSelectorSubmissionKey key =>
                            authority.Lookup(new SubmissionKey(key.SubmissionKey.WriteContextId, key.SubmissionKey.RequestId), subject),
                        _ => throw new InvalidOperationException("Unsupported operation selector."),
                    };
                result = new OperationLookupV34ResultLive { Kind = "live", InstanceId = instanceId, Lookup = LiveLookup(selected) };
            }
            return ContractCodec.EncodeOperationLookupV34(new OperationLookupV34 { Selector = query.Selector, Result = result });
        }

        private static OperationHistoryLookup HistoryLookup(HistorySelection selected) => selected switch
        {
            { LineColor: { } row } => new OperationHistoryLookupTransportLineColorFound {
                Kind = "transportLineColorFound", Record = row.ToContract() },
            { LineDelete: { } row } => new OperationHistoryLookupTransportLineDeleteFound {
                Kind = "transportLineDeleteFound", Record = row.ToContract() },
            { LineVehicleCount: { } row } => new OperationHistoryLookupTransportLineVehicleCountFound {
                Kind = "transportLineVehicleCountFound", Record = row.ToContract() },
            { LineService: { } row } => new OperationHistoryLookupTransportLineServiceFound {
                Kind = "transportLineServiceFound", Record = row.ToContract() },
            { VehicleSelection: { } row } => new OperationHistoryLookupTransportVehicleSelectionFound {
                Kind = "transportVehicleSelectionFound", Record = row.ToContract() },
            { LineFare: { } row } => new OperationHistoryLookupTransportLineFareFound {
                Kind = "transportLineFareFound", Record = row.ToContract() },
            { BuildingServiceDistrict: { } row } => new OperationHistoryLookupBuildingServiceDistrictFound {
                Kind = "buildingServiceDistrictFound", Record = row.ToContract() },
            { BuildingServicePolicy: { } row } => new OperationHistoryLookupBuildingServicePolicyFound {
                Kind = "buildingServicePolicyFound", Record = row.ToContract() },
            { RoadZoning: { } row } => new OperationHistoryLookupRoadZoningFound {
                Kind = "roadZoningFound", Record = row.ToContractV2() },
            { BuildingBuild: { IsFixedUpgrade: true } row } => new OperationHistoryLookupFixedUpgradeFound {
                Kind = "fixedUpgradeFound", Record = row.ToFixedContractV2() },
            { BuildingBuild: { } row } => new OperationHistoryLookupBuildingBuildFound {
                Kind = "buildingBuildFound", Record = row.ToContract() },
            { RoadBuild: { } row } => new OperationHistoryLookupRoadBuildFound {
                Kind = "roadBuildFound", Record = row.ToContractV2() },
            { ZonePaint: { } row } => new OperationHistoryLookupZonePaintFound {
                Kind = "zonePaintFound", Record = row.ToContract() },
            { ObjectName: { } row } => new OperationHistoryLookupObjectNameFound {
                Kind = "objectNameFound", Record = row.ToContract() },
            { GameExit: { } row } => new OperationHistoryLookupGameExitFound {
                Kind = "gameExitFound", Record = row.ToContract() },
            { LandPurchase: { } row } => new OperationHistoryLookupLandPurchaseFound {
                Kind = "landPurchaseFound", Record = row.ToContract() },
            { Development: { } row } => new OperationHistoryLookupDevelopmentUnlockFound {
                Kind = "developmentUnlockFound", Record = row.ToContract() },
            { Milestone: { } row } => new OperationHistoryLookupMilestoneCloseFound {
                Kind = "milestoneCloseFound", Record = row.ToContract() },
            { Advance: { } row } => new OperationHistoryLookupSimulationAdvanceFound {
                Kind = "simulationAdvanceFound", Record = row.ToContract() },
            { Simulation: { } row } => new OperationHistoryLookupSimulationFound {
                Kind = "simulationFound", Record = row.ToContract() },
            { Autosave: { } row } => new OperationHistoryLookupAutosaveFound {
                Kind = "autosaveFound", Record = row.ToContract() },
            { Save: { } row } => new OperationHistoryLookupSaveFound {
                Kind = "saveFound", Record = row.ToContract() },
            { Record: { } row } => new OperationHistoryLookupFound {
                Kind = "found", Record = row.ToContract(),
                ReasonCode = row.ReasonCode is { } reason ? new Optional<string>(reason) : default },
            _ => new OperationHistoryLookupUnavailable { Kind = "unavailable", Reason = "HISTORY_NOT_COVERED" },
        };

        private static OperationLookupV34ResultLiveLookup LiveLookup(OperationLookupSnapshot result)
        {
            string operationId = result.OperationId!, origin = result.OriginInstanceId!;
            string state = result.State!, durability = result.Durability!;
            return result switch
            {
                { LineColor: { } color } => new OperationLookupV34ResultLiveLookupTransportLineColorFound {
                    Kind = "transportLineColorFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(color.Source),
                    Target = color.Target.ToContract(), Receipt = color.Receipt?.ToContract() },
                { LineDelete: { } deletion } => new OperationLookupV34ResultLiveLookupTransportLineDeleteFound {
                    Kind = "transportLineDeleteFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(deletion.Source),
                    Target = deletion.Target.ToContract(), Receipt = deletion.Receipt?.ToContract() },
                { LineVehicleCount: { } count } => new OperationLookupV34ResultLiveLookupTransportLineVehicleCountFound {
                    Kind = "transportLineVehicleCountFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(count.Source),
                    Target = count.Target.ToContract(),
                    Receipt = count.Receipt?.ToContract() },
                { LineService: { } service } => new OperationLookupV34ResultLiveLookupTransportLineServiceFound {
                    Kind = "transportLineServiceFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(service.Source),
                    Target = service.Target.ToContract(),
                    Receipt = service.Receipt?.ToContract() },
                { VehicleSelection: { } selection } => new OperationLookupV34ResultLiveLookupTransportVehicleSelectionFound {
                    Kind = "transportVehicleSelectionFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(selection.Source),
                    Target = selection.Target.ToContract(),
                    Receipt = selection.Receipt?.ToContract() },
                { LineFare: { } fare } => new OperationLookupV34ResultLiveLookupTransportLineFareFound {
                    Kind = "transportLineFareFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(fare.Source),
                    Target = fare.Target.ToContract(),
                    Receipt = fare.Receipt?.ToContract() },
                { ServiceDistrict: { } district } => new OperationLookupV34ResultLiveLookupBuildingServiceDistrictFound {
                    Kind = "buildingServiceDistrictFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(district.Source),
                    Target = district.Target.ToContract(),
                    Receipt = district.Receipt?.ToContract() },
                { ServicePolicy: { } policy } => new OperationLookupV34ResultLiveLookupBuildingServicePolicyFound {
                    Kind = "buildingServicePolicyFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(policy.Source),
                    Target = policy.Target.ToContract(),
                    Receipt = policy.Receipt?.ToContract() },
                { RoadZoning: { } zoning } => new OperationLookupV34ResultLiveLookupRoadZoningFound {
                    Kind = "roadZoningFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(zoning.Source),
                    Target = RoadZoningHistorySnapshot.WriteTargetV2(zoning.Target),
                    Receipt = zoning.Receipt is { } settled ? RoadZoningHistorySnapshot.WriteReceiptV2(settled) : null },
                { BuildingBuildTarget: { IsFixedUpgrade: true } fixedUpgrade } => new OperationLookupV34ResultLiveLookupFixedUpgradeFound {
                    Kind = "fixedUpgradeFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(result.BuildingBuildSource!),
                    Target = fixedUpgrade.ToFixedUpgradeV2(),
                    Receipt = result.BuildingBuild is { } fixedResult ? BuildingBuildHistorySnapshot.WriteFixedReceiptV2(fixedResult) : null },
                { BuildingBuildTarget: { } building } => new OperationLookupV34ResultLiveLookupBuildingBuildFound {
                    Kind = "buildingBuildFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(result.BuildingBuildSource!),
                    Target = building.ToCommand(),
                    Receipt = result.BuildingBuild is { } built ? BuildingBuildHistorySnapshot.WriteReceipt(built) : null },
                { RoadBuildTarget: { } road } => new OperationLookupV34ResultLiveLookupRoadBuildFound {
                    Kind = "roadBuildFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(result.RoadBuildSource!),
                    Target = RoadBuildHistorySnapshot.WriteTarget(road),
                    Receipt = result.RoadBuild is { } builtRoad ? RoadBuildHistorySnapshot.WriteReceiptV2(builtRoad) : null },
                { ZonePaintTarget: { } paint } => new OperationLookupV34ResultLiveLookupZonePaintFound {
                    Kind = "zonePaintFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(result.ZonePaintSource!),
                    Target = ZonePaintHistorySnapshot.WriteTarget(paint),
                    Receipt = result.ZonePaint is { } painted ? ZonePaintHistorySnapshot.WriteReceipt(painted) : null },
                { ObjectNameTarget: { } naming } => new OperationLookupV34ResultLiveLookupObjectNameFound {
                    Kind = "objectNameFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(result.ObjectNameSource!),
                    Target = ObjectNameHistorySnapshot.WriteTarget(naming),
                    Receipt = result.ObjectName is { } renamed ? ObjectNameHistorySnapshot.WriteReceipt(renamed) : null },
                { GameExitTarget: { } exit } => new OperationLookupV34ResultLiveLookupGameExitFound {
                    Kind = "gameExitFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = new GameExitRecordTarget { SaveOperationId = exit.SaveOperationId },
                    Receipt = result.GameExit is { } exited ? new GameExitRecordReceipt {
                        SubmissionKnowledge = HistoryRecordSnapshot.Lower(exited.Submission), ReasonCode = exited.ReasonCode } : null },
                { LandPurchaseTarget: { } land } => new OperationLookupV34ResultLiveLookupLandPurchaseFound {
                    Kind = "landPurchaseFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = LandPurchaseHistorySnapshot.WriteTarget(land),
                    Receipt = result.LandPurchase is { } purchased ? LandPurchaseHistorySnapshot.WriteReceipt(purchased) : null },
                { DevelopmentTarget: { } development } => new OperationLookupV34ResultLiveLookupDevelopmentUnlockFound {
                    Kind = "developmentUnlockFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = DevelopmentUnlockHistorySnapshot.WriteTarget(development),
                    Receipt = result.Development is { } unlocked ? DevelopmentUnlockHistorySnapshot.WriteReceipt(unlocked) : null },
                { MilestoneTarget: { } milestone } => new OperationLookupV34ResultLiveLookupMilestoneCloseFound {
                    Kind = "milestoneCloseFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = MilestoneCloseHistorySnapshot.WriteTarget(milestone),
                    Receipt = result.Milestone is { } closed ? MilestoneCloseHistorySnapshot.WriteReceipt(closed) : null },
                { AdvanceTarget: { } advance } => new OperationLookupV34ResultLiveLookupSimulationAdvanceFound {
                    Kind = "simulationAdvanceFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = SimulationAdvanceHistorySnapshot.WriteTarget(advance),
                    Receipt = result.Advance is { } advanced ? SimulationAdvanceHistorySnapshot.WriteReceipt(advanced) : null },
                { SimulationTarget: { } speed } => new OperationLookupV34ResultLiveLookupSimulationFound {
                    Kind = "simulationFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = new SimulationSpeedRecordTarget { Speed = speed.Speed },
                    Receipt = result.Simulation is { } changed ? SimulationSpeedHistorySnapshot.WriteReceipt(changed) : null },
                { AutosaveTarget: { } autosave } => new OperationLookupV34ResultLiveLookupAutosaveFound {
                    Kind = "autosaveFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = AutosaveHistoryRecordSnapshot.WriteTarget(autosave),
                    Receipt = result.Autosave is { } settings ? AutosaveHistoryRecordSnapshot.WriteReceipt(settings) : null },
                { SaveTarget: { } save } => new OperationLookupV34ResultLiveLookupSaveFound {
                    Kind = "saveFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = SaveHistoryRecordSnapshot.WriteTarget(save),
                    Receipt = result.Save is { } saved ? SaveHistoryRecordSnapshot.WriteReceipt(saved) : null },
                { Kind: "found" } => new OperationLookupV34ResultLiveLookupFound {
                    Kind = "found", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    ReasonCode = result.Reason is { } reason ? new Optional<string>(reason) : default,
                    Load = result.Load is { } load ? new Optional<OperationLookupV34ResultLiveLookupFoundLoad>(new() {
                        PhysicalTaskState = HistoryRecordSnapshot.Lower(load.PhysicalTaskState),
                        TargetMatch = HistoryRecordSnapshot.Lower(load.TargetMatch), LoadReturnValue = load.LoadReturnValue,
                        IsObservationCurrent = result.IsObservationCurrent, CorrelatedTargetReady = load.CorrelatedTargetReady,
                        HistoricalCompletionProven = load.HistoricalCompletionProven, ObservationEnd = HistoryRecordSnapshot.Lower(load.ObservationEnd),
                    }) : default },
                { Kind: "pending" } => new OperationLookupV34ResultLiveLookupPending {
                    Kind = "pending", OperationId = operationId, OriginInstanceId = origin, Durability = durability },
                { Kind: "absent" } => new OperationLookupV34ResultLiveLookupAbsent { Kind = "absent" },
                { Kind: "expired" } => new OperationLookupV34ResultLiveLookupExpired { Kind = "expired" },
                { Kind: "unavailable" } => new OperationLookupV34ResultLiveLookupUnavailable { Kind = "unavailable", Reason = result.Reason! },
                _ => throw new InvalidOperationException("Unsupported operation state."),
            };
        }

        private static HistorySelection ReadHistory(OperationAuthority? authority, OperationSelector selector, GrantSnapshot subject)
        {
            if (authority == null) throw new OperationRejectedException("HISTORY_UNAVAILABLE");
            return selector switch
            {
                OperationSelectorOperationId id => authority.ReadHistory(id.OperationId, subject),
                OperationSelectorSubmissionKey key =>
                    authority.ReadHistory(new SubmissionKey(key.SubmissionKey.WriteContextId, key.SubmissionKey.RequestId), subject),
                _ => throw new InvalidOperationException("Unsupported operation selector."),
            };
        }
    }
}
