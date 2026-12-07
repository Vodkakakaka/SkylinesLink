using System;
using Newtonsoft.Json.Linq;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public static class OperationQueryService
    {
        public static JToken Execute(OperationAuthority? authority, JToken arguments, GrantSnapshot subject,
            string instanceId, long nowUnixMs, bool includeLoadReason = false, bool includeHistoryLoadReason = false,
            bool includeGameExit = false, bool includeGameExitHistory = false, bool includeObjectName = false,
            bool includeZonePaint = false, bool includeRoadBuild = false, bool includeBuildingBuild = false,
            bool includeRoadReplacements = false, bool includeFixedUpgrade = false, bool includeRoadZoning = false,
            bool includeRoadZoningSettlement = false, bool includeSignedUpgrade = false, bool includeBuildingServicePolicy = false,
            bool includeBuildingServiceDistrict = false, bool includeTransportLineFare = false, bool includeVehicleSelection = false,
            bool includeLineService = false, bool includeLineVehicleCount = false)
        {
            var query = ContractCodec.DecodeOperationQueryV3(arguments);
            if (query.Source.HasValue && query.Source.Value == "history")
            {
                var selected = ReadHistory(authority, query.Selector, subject);
                OperationHistorySource source = selected.Source.FormatVersion == 1
                    ? (OperationHistorySource)new OperationHistorySourceLegacy { Kind = "legacy", Checkpoint = selected.Source.ToContract() }
                    : new OperationHistorySourceMixed { Kind = "mixed", Checkpoint = selected.Source.ToContractV2() };
                if (selected.LineVehicleCount is { } countHistory)
                {
                    if (!includeLineVehicleCount) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    return ContractCodec.EncodeOperationLookupV32(new OperationLookupV32 { Selector = query.Selector,
                        Result = new OperationLookupV32ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV32ResultHistoryLookupTransportLineVehicleCountFound {
                                Kind = "transportLineVehicleCountFound", Record = countHistory.ToContract() } } });
                }
                if (selected.LineService is { } serviceHistory)
                {
                    if (!includeLineService) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    return ContractCodec.EncodeOperationLookupV31(new OperationLookupV31 { Selector = query.Selector,
                        Result = new OperationLookupV31ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV31ResultHistoryLookupTransportLineServiceFound {
                                Kind = "transportLineServiceFound", Record = serviceHistory.ToContract() } } });
                }
                if (selected.VehicleSelection is { } selectionHistory)
                {
                    if (!includeVehicleSelection) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    return ContractCodec.EncodeOperationLookupV30(new OperationLookupV30 { Selector = query.Selector,
                        Result = new OperationLookupV30ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV30ResultHistoryLookupTransportVehicleSelectionFound {
                                Kind = "transportVehicleSelectionFound", Record = selectionHistory.ToContract() } } });
                }
                if (selected.LineFare is { } fareHistory)
                {
                    if (!includeTransportLineFare) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    return ContractCodec.EncodeOperationLookupV29(new OperationLookupV29 { Selector = query.Selector,
                        Result = new OperationLookupV29ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV29ResultHistoryLookupTransportLineFareFound {
                                Kind = "transportLineFareFound", Record = fareHistory.ToContract() } } });
                }
                if (selected.BuildingServiceDistrict is { } districtHistory)
                {
                    if (!includeBuildingServiceDistrict) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    return ContractCodec.EncodeOperationLookupV28(new OperationLookupV28 { Selector = query.Selector,
                        Result = new OperationLookupV28ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV28ResultHistoryLookupBuildingServiceDistrictFound {
                                Kind = "buildingServiceDistrictFound", Record = districtHistory.ToContract() } } });
                }
                if (selected.BuildingServicePolicy is { } policyHistory)
                {
                    if (!includeBuildingServicePolicy) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    return ContractCodec.EncodeOperationLookupV27(new OperationLookupV27 { Selector = query.Selector,
                        Result = new OperationLookupV27ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV27ResultHistoryLookupBuildingServicePolicyFound {
                                Kind = "buildingServicePolicyFound", Record = policyHistory.ToContract() } } });
                }
                if (selected.RoadZoning is { } zoningHistory)
                {
                    if (includeRoadZoningSettlement)
                        return ContractCodec.EncodeOperationLookupV25(new OperationLookupV25 { Selector = query.Selector,
                            Result = new OperationLookupV25ResultHistory { Kind = "history", Access = "activeAuthority",
                                Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                                Lookup = new OperationLookupV25ResultHistoryLookupRoadZoningFound {
                                    Kind = "roadZoningFound", Record = zoningHistory.ToContractV2() } } });
                    if (!includeRoadZoning) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    return ContractCodec.EncodeOperationLookupV24(new OperationLookupV24 { Selector = query.Selector,
                        Result = new OperationLookupV24ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV24ResultHistoryLookupRoadZoningFound {
                                Kind = "roadZoningFound", Record = zoningHistory.ToContract() } } });
                }
                if (selected.BuildingBuild is { } buildingHistory)
                {
                    if (buildingHistory.IsFixedUpgrade)
                    {
                        if (includeSignedUpgrade)
                            return ContractCodec.EncodeOperationLookupV26(new OperationLookupV26 { Selector = query.Selector,
                                Result = new OperationLookupV26ResultHistory { Kind = "history", Access = "activeAuthority",
                                    Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                                    Lookup = new OperationLookupV26ResultHistoryLookupFixedUpgradeFound {
                                        Kind = "fixedUpgradeFound", Record = buildingHistory.ToFixedContractV2() } } });
                        if (!includeFixedUpgrade || buildingHistory.HasSignedQuote)
                            throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                        return ContractCodec.EncodeOperationLookupV23(new OperationLookupV23 { Selector = query.Selector,
                            Result = new OperationLookupV23ResultHistory { Kind = "history", Access = "activeAuthority",
                                Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                                Lookup = new OperationLookupV23ResultHistoryLookupFixedUpgradeFound {
                                    Kind = "fixedUpgradeFound", Record = buildingHistory.ToFixedContract() } } });
                    }
                    if (!includeBuildingBuild) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    return ContractCodec.EncodeOperationLookupV21(new OperationLookupV21 { Selector = query.Selector,
                        Result = new OperationLookupV21ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV21ResultHistoryLookupBuildingBuildFound {
                                Kind = "buildingBuildFound", Record = buildingHistory.ToContract() } } });
                }
                if (selected.RoadBuild is { } roadHistory)
                {
                    if (!includeRoadBuild) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    var roadResult = ContractCodec.EncodeOperationLookupV20(new OperationLookupV20 { Selector = query.Selector,
                        Result = new OperationLookupV20ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV20ResultHistoryLookupRoadBuildFound { Kind = "roadBuildFound", Record = roadHistory.ToContract() } } });
                    if (includeRoadReplacements && roadHistory.HasReplacements)
                        roadResult["result"]!["lookup"]!["record"]!["receipt"]!["replacements"] = roadHistory.WriteReplacementRows();
                    return roadResult;
                }
                if (selected.ZonePaint is { } paintHistory)
                {
                    if (!includeZonePaint) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    return ContractCodec.EncodeOperationLookupV19(new OperationLookupV19 { Selector = query.Selector,
                        Result = new OperationLookupV19ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV19ResultHistoryLookupZonePaintFound { Kind = "zonePaintFound", Record = paintHistory.ToContract() } } });
                }
                if (selected.ObjectName is { } nameHistory)
                {
                    if (!includeObjectName) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    return ContractCodec.EncodeOperationLookupV18(new OperationLookupV18 { Selector = query.Selector,
                        Result = new OperationLookupV18ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV18ResultHistoryLookupObjectNameFound { Kind = "objectNameFound", Record = nameHistory.ToContract() } } });
                }
                if (includeGameExitHistory && selected.GameExit is { } exitHistory)
                    return ContractCodec.EncodeOperationLookupV16(new OperationLookupV16 { Selector = query.Selector,
                        Result = new OperationLookupV16ResultHistory { Kind = "history", Access = "activeAuthority",
                            Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                            Lookup = new OperationLookupV16ResultHistoryLookupGameExitFound { Kind = "gameExitFound", Record = exitHistory.ToContract() } } });
                OperationLookupV12ResultHistoryLookup lookup;
                if (selected.LandPurchase != null)
                    lookup = new OperationLookupV12ResultHistoryLookupLandPurchaseFound { Kind = "landPurchaseFound", Record = selected.LandPurchase.ToContract() };
                else if (selected.Development != null)
                    lookup = new OperationLookupV12ResultHistoryLookupDevelopmentUnlockFound { Kind = "developmentUnlockFound", Record = selected.Development.ToContract() };
                else if (selected.Milestone != null)
                    lookup = new OperationLookupV12ResultHistoryLookupMilestoneCloseFound { Kind = "milestoneCloseFound", Record = selected.Milestone.ToContract() };
                else if (selected.Advance != null)
                    lookup = new OperationLookupV12ResultHistoryLookupSimulationAdvanceFound { Kind = "simulationAdvanceFound", Record = selected.Advance.ToContract() };
                else if (selected.Simulation != null)
                    lookup = new OperationLookupV12ResultHistoryLookupSimulationFound { Kind = "simulationFound", Record = selected.Simulation.ToContract() };
                else if (selected.Autosave != null)
                    lookup = new OperationLookupV12ResultHistoryLookupAutosaveFound { Kind = "autosaveFound", Record = selected.Autosave.ToContract() };
                else if (selected.Save != null)
                    lookup = new OperationLookupV12ResultHistoryLookupSaveFound { Kind = "saveFound", Record = selected.Save.ToContract() };
                else if (selected.Record != null)
                    lookup = new OperationLookupV12ResultHistoryLookupFound { Kind = "found", Record = selected.Record.ToContract() };
                else
                    lookup = new OperationLookupV12ResultHistoryLookupUnavailable { Kind = "unavailable", Reason = "HISTORY_NOT_COVERED" };
                var document = ContractCodec.EncodeOperationLookupV12(new OperationLookupV12 { Selector = query.Selector,
                    Result = new OperationLookupV12ResultHistory { Kind = "history", Access = "activeAuthority",
                        Source = source, AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified",
                        Lookup = lookup } });
                if (includeHistoryLoadReason && selected.Record?.ReasonCode is string reason)
                    document["result"]!["lookup"]!["reasonCode"] = reason;
                return document;
            }

            OperationLookupSnapshot result;
            if (authority == null) result = new OperationLookupSnapshot("unavailable", reason: "JOURNAL_UNAVAILABLE");
            else if (query.Selector is OperationSelectorOperationId id) result = authority.Lookup(id.OperationId, subject);
            else if (query.Selector is OperationSelectorSubmissionKey key)
                result = authority.Lookup(new SubmissionKey(key.SubmissionKey.WriteContextId, key.SubmissionKey.RequestId), subject);
            else throw new InvalidOperationException("Unsupported operation selector.");
            if (result.LineVehicleCount is { } count)
            {
                if (!includeLineVehicleCount) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                return ContractCodec.EncodeOperationLookupV32(new OperationLookupV32 { Selector = query.Selector,
                    Result = new OperationLookupV32ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV32ResultLiveLookupTransportLineVehicleCountFound {
                            Kind = "transportLineVehicleCountFound", OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            SourceContext = HistoryRecordSnapshot.WriteContext(count.Source),
                            Target = count.Target.ToContract(), Receipt = count.Receipt?.ToContract() } } });
            }
            if (result.LineService is { } service)
            {
                if (!includeLineService) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                return ContractCodec.EncodeOperationLookupV31(new OperationLookupV31 { Selector = query.Selector,
                    Result = new OperationLookupV31ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV31ResultLiveLookupTransportLineServiceFound {
                            Kind = "transportLineServiceFound", OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            SourceContext = HistoryRecordSnapshot.WriteContext(service.Source),
                            Target = service.Target.ToContract(), Receipt = service.Receipt?.ToContract() } } });
            }
            if (result.VehicleSelection is { } selection)
            {
                if (!includeVehicleSelection) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                return ContractCodec.EncodeOperationLookupV30(new OperationLookupV30 { Selector = query.Selector,
                    Result = new OperationLookupV30ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV30ResultLiveLookupTransportVehicleSelectionFound {
                            Kind = "transportVehicleSelectionFound", OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            SourceContext = HistoryRecordSnapshot.WriteContext(selection.Source),
                            Target = selection.Target.ToContract(), Receipt = selection.Receipt?.ToContract() } } });
            }
            if (result.LineFare is { } fare)
            {
                if (!includeTransportLineFare) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                return ContractCodec.EncodeOperationLookupV29(new OperationLookupV29 { Selector = query.Selector,
                    Result = new OperationLookupV29ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV29ResultLiveLookupTransportLineFareFound { Kind = "transportLineFareFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!, State = result.State!,
                            MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            SourceContext = HistoryRecordSnapshot.WriteContext(fare.Source),
                            Target = fare.Target.ToContract(), Receipt = fare.Receipt?.ToContract() } } });
            }
            if (result.ServiceDistrict is { } district)
            {
                if (!includeBuildingServiceDistrict) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                return ContractCodec.EncodeOperationLookupV28(new OperationLookupV28 { Selector = query.Selector,
                    Result = new OperationLookupV28ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV28ResultLiveLookupBuildingServiceDistrictFound { Kind = "buildingServiceDistrictFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!, State = result.State!,
                            MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            SourceContext = HistoryRecordSnapshot.WriteContext(district.Source),
                            Target = district.Target.ToContract(), Receipt = district.Receipt?.ToContract() } } });
            }
            if (result.ServicePolicy is { } policy)
            {
                if (!includeBuildingServicePolicy) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                return ContractCodec.EncodeOperationLookupV27(new OperationLookupV27 { Selector = query.Selector,
                    Result = new OperationLookupV27ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV27ResultLiveLookupBuildingServicePolicyFound { Kind = "buildingServicePolicyFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!, State = result.State!,
                            MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            SourceContext = HistoryRecordSnapshot.WriteContext(policy.Source),
                            Target = policy.Target.ToContract(), Receipt = policy.Receipt?.ToContract() } } });
            }
            if (result.RoadZoning is { } zoning)
            {
                if (includeRoadZoningSettlement)
                    return ContractCodec.EncodeOperationLookupV25(new OperationLookupV25 { Selector = query.Selector,
                        Result = new OperationLookupV25ResultLive { Kind = "live", InstanceId = instanceId,
                            Lookup = new OperationLookupV25ResultLiveLookupRoadZoningFound { Kind = "roadZoningFound",
                                OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                                SourceContext = HistoryRecordSnapshot.WriteContext(zoning.Source),
                                State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                                Target = RoadZoningHistorySnapshot.WriteTargetV2(zoning.Target),
                                Receipt = zoning.Receipt is { } settled ? RoadZoningHistorySnapshot.WriteReceiptV2(settled) : null } } });
                if (!includeRoadZoning) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                return ContractCodec.EncodeOperationLookupV24(new OperationLookupV24 { Selector = query.Selector,
                    Result = new OperationLookupV24ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV24ResultLiveLookupRoadZoningFound { Kind = "roadZoningFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            SourceContext = HistoryRecordSnapshot.WriteContext(zoning.Source),
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = RoadZoningHistorySnapshot.WriteTarget(zoning.Target),
                            Receipt = zoning.Receipt is { } receipt ? RoadZoningHistorySnapshot.WriteReceipt(receipt) : null } } });
            }
            if (result.BuildingBuildTarget is { } building)
            {
                if (building.IsFixedUpgrade)
                {
                    if (includeSignedUpgrade)
                        return ContractCodec.EncodeOperationLookupV26(new OperationLookupV26 { Selector = query.Selector,
                            Result = new OperationLookupV26ResultLive { Kind = "live", InstanceId = instanceId,
                                Lookup = new OperationLookupV26ResultLiveLookupFixedUpgradeFound { Kind = "fixedUpgradeFound",
                                    OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                                    SourceContext = HistoryRecordSnapshot.WriteContext(result.BuildingBuildSource!),
                                    State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                                    Target = building.ToFixedUpgradeV2(),
                                    Receipt = result.BuildingBuild is { } fixedResult ? BuildingBuildHistorySnapshot.WriteFixedReceiptV2(fixedResult) : null } } });
                    if (!includeFixedUpgrade || building.ExpectedCost < 0)
                        throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                    return ContractCodec.EncodeOperationLookupV23(new OperationLookupV23 { Selector = query.Selector,
                        Result = new OperationLookupV23ResultLive { Kind = "live", InstanceId = instanceId,
                            Lookup = new OperationLookupV23ResultLiveLookupFixedUpgradeFound { Kind = "fixedUpgradeFound",
                                OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                                SourceContext = HistoryRecordSnapshot.WriteContext(result.BuildingBuildSource!),
                                State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                                Target = building.ToFixedUpgrade(),
                                Receipt = result.BuildingBuild is { } fixedReceipt ? BuildingBuildHistorySnapshot.WriteFixedReceipt(fixedReceipt) : null } } });
                }
                if (!includeBuildingBuild) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                return ContractCodec.EncodeOperationLookupV21(new OperationLookupV21 { Selector = query.Selector,
                    Result = new OperationLookupV21ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV21ResultLiveLookupBuildingBuildFound { Kind = "buildingBuildFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            SourceContext = HistoryRecordSnapshot.WriteContext(result.BuildingBuildSource!),
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = building.ToCommand(),
                            Receipt = result.BuildingBuild is { } receipt ? BuildingBuildHistorySnapshot.WriteReceipt(receipt) : null } } });
            }
            if (result.RoadBuildTarget is { } road)
            {
                if (!includeRoadBuild) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                var roadResult = ContractCodec.EncodeOperationLookupV20(new OperationLookupV20 { Selector = query.Selector,
                    Result = new OperationLookupV20ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV20ResultLiveLookupRoadBuildFound { Kind = "roadBuildFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            SourceContext = HistoryRecordSnapshot.WriteContext(result.RoadBuildSource!),
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = RoadBuildHistorySnapshot.WriteTarget(road),
                            Receipt = result.RoadBuild is { } receipt ? RoadBuildHistorySnapshot.WriteReceipt(receipt) : null } } });
                if (includeRoadReplacements && result.RoadBuild is { Replacements: { Count: > 0 } } splitResult)
                    roadResult["result"]!["lookup"]!["receipt"]!["replacements"] = RoadBuildHistorySnapshot.WriteReplacementRows(splitResult);
                return roadResult;
            }
            if (result.ZonePaintTarget is { } paint)
            {
                if (!includeZonePaint) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                return ContractCodec.EncodeOperationLookupV19(new OperationLookupV19 { Selector = query.Selector,
                    Result = new OperationLookupV19ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV19ResultLiveLookupZonePaintFound { Kind = "zonePaintFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            SourceContext = HistoryRecordSnapshot.WriteContext(result.ZonePaintSource!),
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = ZonePaintHistorySnapshot.WriteTarget(paint),
                            Receipt = result.ZonePaint is { } receipt ? ZonePaintHistorySnapshot.WriteReceipt(receipt) : null } } });
            }
            if (result.ObjectNameTarget is { } naming)
            {
                if (!includeObjectName) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                return ContractCodec.EncodeOperationLookupV18(new OperationLookupV18 { Selector = query.Selector,
                    Result = new OperationLookupV18ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV18ResultLiveLookupObjectNameFound { Kind = "objectNameFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            SourceContext = HistoryRecordSnapshot.WriteContext(result.ObjectNameSource!),
                            Target = ObjectNameHistorySnapshot.WriteTarget(naming),
                            Receipt = result.ObjectName == null ? null : ObjectNameHistorySnapshot.WriteReceipt(result.ObjectName) } } });
            }
            if (result.GameExitTarget is GameExitTarget exit)
            {
                if (!includeGameExit) throw new OperationRejectedException("LOOKUP_REVISION_UNAVAILABLE");
                return ContractCodec.EncodeOperationLookupV15(new OperationLookupV15 { Selector = query.Selector,
                    Result = new OperationLookupV15ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV15ResultLiveLookupGameExitFound { Kind = "gameExitFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = new GameExitRecordTarget { SaveOperationId = exit.SaveOperationId },
                            Receipt = result.GameExit is not { } receipt ? null : new GameExitRecordReceipt {
                                SubmissionKnowledge = Word(receipt.Submission), ReasonCode = receipt.ReasonCode } } } });
            }
            if (result.LandPurchaseTarget is LandPurchaseTarget land)
                return ContractCodec.EncodeOperationLookupV12(new OperationLookupV12 { Selector = query.Selector,
                    Result = new OperationLookupV12ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV12ResultLiveLookupLandPurchaseFound { Kind = "landPurchaseFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = LandPurchaseHistorySnapshot.WriteTarget(land),
                            Receipt = result.LandPurchase == null ? null : LandPurchaseHistorySnapshot.WriteReceipt(result.LandPurchase) } } });
            if (result.DevelopmentTarget is DevelopmentUnlockTarget development)
                return ContractCodec.EncodeOperationLookupV12(new OperationLookupV12 { Selector = query.Selector,
                    Result = new OperationLookupV12ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV12ResultLiveLookupDevelopmentUnlockFound { Kind = "developmentUnlockFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = DevelopmentUnlockHistorySnapshot.WriteTarget(development),
                            Receipt = result.Development == null ? null : DevelopmentUnlockHistorySnapshot.WriteReceipt(result.Development) } } });
            if (result.MilestoneTarget is MilestoneCloseTarget milestone)
                return ContractCodec.EncodeOperationLookupV12(new OperationLookupV12 { Selector = query.Selector,
                    Result = new OperationLookupV12ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV12ResultLiveLookupMilestoneCloseFound { Kind = "milestoneCloseFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = MilestoneCloseHistorySnapshot.WriteTarget(milestone),
                            Receipt = result.Milestone == null ? null : MilestoneCloseHistorySnapshot.WriteReceipt(result.Milestone) } } });
            if (result.AdvanceTarget is SimulationAdvanceTarget advance)
                return ContractCodec.EncodeOperationLookupV12(new OperationLookupV12 { Selector = query.Selector,
                    Result = new OperationLookupV12ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV12ResultLiveLookupSimulationAdvanceFound { Kind = "simulationAdvanceFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = SimulationAdvanceHistorySnapshot.WriteTarget(advance),
                            Receipt = result.Advance == null ? null : SimulationAdvanceHistorySnapshot.WriteReceipt(result.Advance) } } });
            if (result.SimulationTarget is SimulationSpeedTarget speed)
                return ContractCodec.EncodeOperationLookupV12(new OperationLookupV12 { Selector = query.Selector,
                    Result = new OperationLookupV12ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV12ResultLiveLookupSimulationFound { Kind = "simulationFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = new SimulationSpeedRecordTarget { Speed = speed.Speed },
                            Receipt = result.Simulation == null ? null : SimulationSpeedHistorySnapshot.WriteReceipt(result.Simulation) } } });
            if (result.AutosaveTarget is AutosaveSettingsChangeTarget autosave)
                return ContractCodec.EncodeOperationLookupV12(new OperationLookupV12 { Selector = query.Selector,
                    Result = new OperationLookupV12ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV12ResultLiveLookupAutosaveFound { Kind = "autosaveFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = AutosaveHistoryRecordSnapshot.WriteTarget(autosave),
                            Receipt = result.Autosave == null ? null : AutosaveHistoryRecordSnapshot.WriteReceipt(result.Autosave) } } });
            if (result.SaveTarget is LocalSaveTarget target)
                return ContractCodec.EncodeOperationLookupV12(new OperationLookupV12 { Selector = query.Selector,
                    Result = new OperationLookupV12ResultLive { Kind = "live", InstanceId = instanceId,
                        Lookup = new OperationLookupV12ResultLiveLookupSaveFound { Kind = "saveFound",
                            OperationId = result.OperationId!, OriginInstanceId = result.OriginInstanceId!,
                            State = result.State!, MayHaveApplied = result.MayHaveApplied, Durability = result.Durability!,
                            Target = SaveHistoryRecordSnapshot.WriteTarget(target),
                            Receipt = result.Save == null ? null : SaveHistoryRecordSnapshot.WriteReceipt(result.Save) } } });
            var output = new JObject { ["selector"] = arguments["selector"]!.DeepClone(), ["result"] = new JObject {
                ["kind"] = "live", ["instanceId"] = instanceId, ["lookup"] = LookupObject(result, includeLoadReason) } };
            return output;
        }

        private static HistorySelection ReadHistory(OperationAuthority? authority, OperationSelector selector, GrantSnapshot subject)
        {
            if (authority == null) throw new OperationRejectedException("HISTORY_UNAVAILABLE");
            if (selector is OperationSelectorOperationId id) return authority.ReadHistory(id.OperationId, subject);
            if (selector is OperationSelectorSubmissionKey key)
                return authority.ReadHistory(new SubmissionKey(key.SubmissionKey.WriteContextId, key.SubmissionKey.RequestId), subject);
            throw new InvalidOperationException("Unsupported operation selector.");
        }

        private static JObject LookupObject(OperationLookupSnapshot value, bool includeLoadReason)
        {
            var lookup = new JObject { ["kind"] = value.Kind };
            if (value.Kind == "found" || value.Kind == "pending")
            {
                lookup["operationId"] = value.OperationId; lookup["originInstanceId"] = value.OriginInstanceId;
                lookup["durability"] = value.Durability;
            }
            if (value.Kind == "unavailable") lookup["reason"] = value.Reason;
            if (value.Kind == "found")
            {
                lookup["state"] = value.State; lookup["mayHaveApplied"] = value.MayHaveApplied;
                if (includeLoadReason && value.Reason != null) lookup["reasonCode"] = value.Reason;
                if (value.Load != null) lookup["load"] = new JObject { ["physicalTaskState"] = Word(value.Load.PhysicalTaskState), ["targetMatch"] = Word(value.Load.TargetMatch),
                    ["loadReturnValue"] = value.Load.LoadReturnValue.HasValue ? new JValue(value.Load.LoadReturnValue.Value) : JValue.CreateNull(),
                    ["isObservationCurrent"] = value.IsObservationCurrent, ["correlatedTargetReady"] = value.Load.CorrelatedTargetReady,
                    ["historicalCompletionProven"] = value.Load.HistoricalCompletionProven, ["observationEnd"] = Word(value.Load.ObservationEnd) };
            }
            return lookup;
        }
        private static string Word<T>(T value) => char.ToLowerInvariant(value!.ToString()![0]) + value.ToString()!.Substring(1);
    }
}
