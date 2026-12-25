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
            OperationLookupV43Result result;
            if (query.Source.HasValue && query.Source.Value == "history")
            {
                var selected = ReadHistory(authority, query.Selector, subject);
                result = new OperationLookupV43ResultHistory {
                    Kind = "history", Access = "activeAuthority",
                    Source = new OperationHistorySource { Kind = "mixed", Checkpoint = selected.Source.ToContractV2() },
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
                result = new OperationLookupV43ResultLive { Kind = "live", InstanceId = instanceId, Lookup = LiveLookup(selected) };
            }
            return ContractCodec.EncodeOperationLookupV43(new OperationLookupV43 { Selector = query.Selector, Result = result });
        }

        private static OperationHistoryLookup HistoryLookup(HistorySelection selected) => selected switch
        {
            { ModAction: { } row } => new OperationHistoryLookupModActionFound {
                Kind = "modActionFound", Record = row.ToContract() },
            { CityPolicy: { } row } => new OperationHistoryLookupCityPolicyFound {
                Kind = "cityPolicyFound", Record = row.ToContract() },
            { EconomyServiceBudget: { } row } => new OperationHistoryLookupEconomyServiceBudgetFound {
                Kind = "economyServiceBudgetFound", Record = row.ToContract() },
            { EconomyLoan: { } row } => new OperationHistoryLookupEconomyLoanFound {
                Kind = "economyLoanFound", Record = row.ToContract() },
            { EconomyServiceFee: { } row } => new OperationHistoryLookupEconomyServiceFeeFound {
                Kind = "economyServiceFeeFound", Record = row.ToContract() },
            { EconomyTax: { } row } => new OperationHistoryLookupEconomyTaxFound {
                Kind = "economyTaxFound", Record = row.ToContract() },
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

        private static OperationLookupV43ResultLiveLookup LiveLookup(OperationLookupSnapshot result)
        {
            string operationId = result.OperationId!, origin = result.OriginInstanceId!;
            string state = result.State!, durability = result.Durability!;
            return result switch
            {
                { ModAction: { } action } => new OperationLookupV43ResultLiveLookupModActionFound {
                    Kind = "modActionFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(action.Source),
                    Target = action.Target.ToContract(), Receipt = action.Receipt?.ToContract() },
                { CityPolicy: { } policy } => new OperationLookupV43ResultLiveLookupCityPolicyFound {
                    Kind = "cityPolicyFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(policy.Source),
                    Target = policy.Target.ToContract(), Receipt = policy.Receipt?.ToContract() },
                { EconomyServiceBudget: { } budget } => new OperationLookupV43ResultLiveLookupEconomyServiceBudgetFound {
                    Kind = "economyServiceBudgetFound", OperationId = operationId, OriginInstanceId = origin,
                    State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                    Target = budget.Target.ToContract(), SourceContext = HistoryRecordSnapshot.WriteContext(budget.Source),
                    Receipt = budget.Receipt?.ToContract() },
                { EconomyLoan: { } loan } => new OperationLookupV43ResultLiveLookupEconomyLoanFound {
                    Kind = "economyLoanFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(loan.Source),
                    Target = loan.Target.ToContract(), Receipt = loan.Receipt?.ToContract() },
                { EconomyServiceFee: { } fee } => new OperationLookupV43ResultLiveLookupEconomyServiceFeeFound {
                    Kind = "economyServiceFeeFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(fee.Source),
                    Target = fee.Target.ToContract(), Receipt = fee.Receipt?.ToContract() },
                { EconomyTax: { } tax } => new OperationLookupV43ResultLiveLookupEconomyTaxFound {
                    Kind = "economyTaxFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(tax.Source),
                    Target = tax.Target.ToContract(), Receipt = tax.Receipt?.ToContract() },
                { LineColor: { } color } => new OperationLookupV43ResultLiveLookupTransportLineColorFound {
                    Kind = "transportLineColorFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(color.Source),
                    Target = color.Target.ToContract(), Receipt = color.Receipt?.ToContract() },
                { LineDelete: { } deletion } => new OperationLookupV43ResultLiveLookupTransportLineDeleteFound {
                    Kind = "transportLineDeleteFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(deletion.Source),
                    Target = deletion.Target.ToContract(), Receipt = deletion.Receipt?.ToContract() },
                { LineVehicleCount: { } count } => new OperationLookupV43ResultLiveLookupTransportLineVehicleCountFound {
                    Kind = "transportLineVehicleCountFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(count.Source),
                    Target = count.Target.ToContract(),
                    Receipt = count.Receipt?.ToContract() },
                { LineService: { } service } => new OperationLookupV43ResultLiveLookupTransportLineServiceFound {
                    Kind = "transportLineServiceFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(service.Source),
                    Target = service.Target.ToContract(),
                    Receipt = service.Receipt?.ToContract() },
                { VehicleSelection: { } selection } => new OperationLookupV43ResultLiveLookupTransportVehicleSelectionFound {
                    Kind = "transportVehicleSelectionFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(selection.Source),
                    Target = selection.Target.ToContract(),
                    Receipt = selection.Receipt?.ToContract() },
                { LineFare: { } fare } => new OperationLookupV43ResultLiveLookupTransportLineFareFound {
                    Kind = "transportLineFareFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(fare.Source),
                    Target = fare.Target.ToContract(),
                    Receipt = fare.Receipt?.ToContract() },
                { ServiceDistrict: { } district } => new OperationLookupV43ResultLiveLookupBuildingServiceDistrictFound {
                    Kind = "buildingServiceDistrictFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(district.Source),
                    Target = district.Target.ToContract(),
                    Receipt = district.Receipt?.ToContract() },
                { ServicePolicy: { } policy } => new OperationLookupV43ResultLiveLookupBuildingServicePolicyFound {
                    Kind = "buildingServicePolicyFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(policy.Source),
                    Target = policy.Target.ToContract(),
                    Receipt = policy.Receipt?.ToContract() },
                { RoadZoning: { } zoning } => new OperationLookupV43ResultLiveLookupRoadZoningFound {
                    Kind = "roadZoningFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(zoning.Source),
                    Target = RoadZoningHistorySnapshot.WriteTargetV2(zoning.Target),
                    Receipt = zoning.Receipt is { } settled ? RoadZoningHistorySnapshot.WriteReceiptV2(settled) : null },
                { BuildingBuildTarget: { IsFixedUpgrade: true } fixedUpgrade } => new OperationLookupV43ResultLiveLookupFixedUpgradeFound {
                    Kind = "fixedUpgradeFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(result.BuildingBuildSource!),
                    Target = fixedUpgrade.ToFixedUpgradeV2(),
                    Receipt = result.BuildingBuild is { } fixedResult ? BuildingBuildHistorySnapshot.WriteFixedReceiptV2(fixedResult) : null },
                { BuildingBuildTarget: { } building } => new OperationLookupV43ResultLiveLookupBuildingBuildFound {
                    Kind = "buildingBuildFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(result.BuildingBuildSource!),
                    Target = building.ToCommand(),
                    Receipt = result.BuildingBuild is { } built ? BuildingBuildHistorySnapshot.WriteReceipt(built) : null },
                { RoadBuildTarget: { } road } => new OperationLookupV43ResultLiveLookupRoadBuildFound {
                    Kind = "roadBuildFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(result.RoadBuildSource!),
                    Target = RoadBuildHistorySnapshot.WriteTarget(road),
                    Receipt = result.RoadBuild is { } builtRoad ? RoadBuildHistorySnapshot.WriteReceiptV2(builtRoad) : null },
                { ZonePaintTarget: { } paint } => new OperationLookupV43ResultLiveLookupZonePaintFound {
                    Kind = "zonePaintFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(result.ZonePaintSource!),
                    Target = ZonePaintHistorySnapshot.WriteTarget(paint),
                    Receipt = result.ZonePaint is { } painted ? ZonePaintHistorySnapshot.WriteReceipt(painted) : null },
                { ObjectNameTarget: { } naming } => new OperationLookupV43ResultLiveLookupObjectNameFound {
                    Kind = "objectNameFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    SourceContext = HistoryRecordSnapshot.WriteContext(result.ObjectNameSource!),
                    Target = ObjectNameHistorySnapshot.WriteTarget(naming),
                    Receipt = result.ObjectName is { } renamed ? ObjectNameHistorySnapshot.WriteReceipt(renamed) : null },
                { GameExitTarget: { } exit } => new OperationLookupV43ResultLiveLookupGameExitFound {
                    Kind = "gameExitFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = new GameExitRecordTarget { SaveOperationId = exit.SaveOperationId },
                    Receipt = result.GameExit is { } exited ? new GameExitRecordReceipt {
                        SubmissionKnowledge = HistoryRecordSnapshot.Lower(exited.Submission), ReasonCode = exited.ReasonCode } : null },
                { LandPurchaseTarget: { } land } => new OperationLookupV43ResultLiveLookupLandPurchaseFound {
                    Kind = "landPurchaseFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = LandPurchaseHistorySnapshot.WriteTarget(land),
                    Receipt = result.LandPurchase is { } purchased ? LandPurchaseHistorySnapshot.WriteReceipt(purchased) : null },
                { DevelopmentTarget: { } development } => new OperationLookupV43ResultLiveLookupDevelopmentUnlockFound {
                    Kind = "developmentUnlockFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = DevelopmentUnlockHistorySnapshot.WriteTarget(development),
                    Receipt = result.Development is { } unlocked ? DevelopmentUnlockHistorySnapshot.WriteReceipt(unlocked) : null },
                { MilestoneTarget: { } milestone } => new OperationLookupV43ResultLiveLookupMilestoneCloseFound {
                    Kind = "milestoneCloseFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = MilestoneCloseHistorySnapshot.WriteTarget(milestone),
                    Receipt = result.Milestone is { } closed ? MilestoneCloseHistorySnapshot.WriteReceipt(closed) : null },
                { AdvanceTarget: { } advance } => new OperationLookupV43ResultLiveLookupSimulationAdvanceFound {
                    Kind = "simulationAdvanceFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = SimulationAdvanceHistorySnapshot.WriteTarget(advance),
                    Receipt = result.Advance is { } advanced ? SimulationAdvanceHistorySnapshot.WriteReceipt(advanced) : null },
                { SimulationTarget: { } speed } => new OperationLookupV43ResultLiveLookupSimulationFound {
                    Kind = "simulationFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = new SimulationSpeedRecordTarget { Speed = speed.Speed },
                    Receipt = result.Simulation is { } changed ? SimulationSpeedHistorySnapshot.WriteReceipt(changed) : null },
                { AutosaveTarget: { } autosave } => new OperationLookupV43ResultLiveLookupAutosaveFound {
                    Kind = "autosaveFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = AutosaveHistoryRecordSnapshot.WriteTarget(autosave),
                    Receipt = result.Autosave is { } settings ? AutosaveHistoryRecordSnapshot.WriteReceipt(settings) : null },
                { SaveTarget: { } save } => new OperationLookupV43ResultLiveLookupSaveFound {
                    Kind = "saveFound", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    Target = SaveHistoryRecordSnapshot.WriteTarget(save),
                    Receipt = result.Save is { } saved ? SaveHistoryRecordSnapshot.WriteReceipt(saved) : null },
                { Kind: "found" } => new OperationLookupV43ResultLiveLookupFound {
                    Kind = "found", OperationId = operationId, OriginInstanceId = origin,
                    State = state, MayHaveApplied = result.MayHaveApplied, Durability = durability,
                    ReasonCode = result.Reason is { } reason ? new Optional<string>(reason) : default,
                    Load = result.Load is { } load ? new Optional<OperationLookupV43ResultLiveLookupFoundLoad>(new() {
                        PhysicalTaskState = HistoryRecordSnapshot.Lower(load.PhysicalTaskState),
                        TargetMatch = HistoryRecordSnapshot.Lower(load.TargetMatch), LoadReturnValue = load.LoadReturnValue,
                        IsObservationCurrent = result.IsObservationCurrent, CorrelatedTargetReady = load.CorrelatedTargetReady,
                        HistoricalCompletionProven = load.HistoricalCompletionProven, ObservationEnd = HistoryRecordSnapshot.Lower(load.ObservationEnd),
                    }) : default },
                { Kind: "pending" } => new OperationLookupV43ResultLiveLookupPending {
                    Kind = "pending", OperationId = operationId, OriginInstanceId = origin, Durability = durability },
                { Kind: "absent" } => new OperationLookupV43ResultLiveLookupAbsent { Kind = "absent" },
                { Kind: "expired" } => new OperationLookupV43ResultLiveLookupExpired { Kind = "expired" },
                { Kind: "unavailable" } => new OperationLookupV43ResultLiveLookupUnavailable { Kind = "unavailable", Reason = result.Reason! },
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
