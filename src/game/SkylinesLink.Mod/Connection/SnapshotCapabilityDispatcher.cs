using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Modules;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Buildings;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;
using SkylinesLink.Infrastructure.Runtime;
using BuildingInspectionQuery = SkylinesLink.Application.Buildings.BuildingInspectionQuery;
using static SkylinesLink.Mod.Connection.DeferredCapabilityRead;

namespace SkylinesLink.Mod.Connection
{
    // Stop只有这个精确端口能受理；普通Execute仍只读取有限普通值。
    public interface ITaskStopCapabilityDispatcher
    {
        void ValidateTaskStop(TaskStopSelector selector, GrantSnapshot subject);
        TaskDecisionLookupSnapshot BeginTaskStop(TaskStopSelector selector, GrantSnapshot subject);
        JToken RefreshTaskStop(TaskStopSelector selector, SubmissionKey key, GrantSnapshot subject);
    }

    public interface IWriteAdmissionCapabilityDispatcher
    {
        JToken ExecuteWriteAdmission(string capabilityId, JToken arguments, GrantSnapshot subject);
    }

    /// <summary>同Authority的普通值读取与任务控制；不接触 Game/Unity。</summary>
    public sealed class SnapshotCapabilityDispatcher : IReadOnlyCapabilityDispatcher, ITaskStopCapabilityDispatcher,
        IWriteAdmissionCapabilityDispatcher, IDeferredReadCapabilityDispatcher
    {
        private static readonly CapabilityDeclaration OperationLookup =
            ContractCatalog.GetCapability("operations.get");
        private static readonly CapabilityDeclaration LaunchPresentation =
            ContractCatalog.GetCapability("game.launch.presentation.get");
        private readonly WorldContextTracker context;
        private readonly string productVersion;
        private readonly OperationAuthority? operations;
        private readonly ModuleRuntimeObservationBroker? modules;
        private readonly CityOverviewReadBroker? cityOverview;
        private readonly SimulationProgressReadBroker? simulationProgress;
        private readonly MilestoneReadBroker? milestones;
        private readonly ProgressionReadBroker? progression;
        private readonly DevelopmentNodeReadBroker? developmentNodes;
        private readonly LandReadBroker? land;
        private readonly BuildingInspectionReadBroker? buildings;
        private readonly PlacementAssetReadBroker? placementAssets;
        private readonly BuildingPlacementReadBroker? buildingPlacement;
        private readonly PlacementDefinitionReadBroker? buildingDefinition;
        private readonly EntityReadBroker? entityReads;
        private readonly ZoneReadBroker? zoneReads;
        private readonly ObjectNameReadBroker? objectNames;
        private readonly SaveListReadBroker? saveList;
        private readonly ReferenceSaveReadBroker? referenceSave;
        private readonly LocalSaveFingerprintReadBroker? saveFingerprints;
        private readonly ContinueGameReadBroker? continueGame;
        private readonly NewGameMapReadBroker? newGameMaps;
        private readonly AutosaveSettingsReadBroker? autosaveSettings;
        private readonly SystemResourcesResultV2Graphics? graphicsResources;
        private readonly bool enableSaves;
        private readonly Func<Guid, GrantSnapshot, string>? releasePresentation;
        private readonly Func<Guid, DeferredCapabilityRead?>? readPresentation;
        public SnapshotCapabilityDispatcher(WorldContextTracker context, string productVersion, OperationAuthority? operations = null,
            ModuleRuntimeObservationBroker? modules = null, CityOverviewReadBroker? cityOverview = null, BuildingInspectionReadBroker? buildings = null,
            bool enableSaves = false, SaveListReadBroker? saveList = null, AutosaveSettingsReadBroker? autosaveSettings = null,
            LocalSaveFingerprintReadBroker? saveFingerprints = null, SimulationProgressReadBroker? simulationProgress = null,
            MilestoneReadBroker? milestones = null, ProgressionReadBroker? progression = null, DevelopmentNodeReadBroker? developmentNodes = null,
            LandReadBroker? land = null, ContinueGameReadBroker? continueGame = null, NewGameMapReadBroker? newGameMaps = null,
            EntityReadBroker? entityReads = null, Func<Guid, GrantSnapshot, string>? releasePresentation = null,
            Func<Guid, DeferredCapabilityRead?>? readPresentation = null, ObjectNameReadBroker? objectNames = null,
            PlacementAssetReadBroker? placementAssets = null, BuildingPlacementReadBroker? buildingPlacement = null,
            PlacementDefinitionReadBroker? buildingDefinition = null, ZoneReadBroker? zoneReads = null,
            SystemResourcesResultV2Graphics? graphicsResources = null, ReferenceSaveReadBroker? referenceSave = null)
        {
            this.context = context ?? throw new ArgumentNullException(nameof(context)); this.operations = operations;
            this.releasePresentation = releasePresentation;
            this.readPresentation = readPresentation;
            AuthorizationState.ValidateIdentifier(productVersion);
            this.productVersion = productVersion;
            if (modules != null && modules.InstanceId != context.Read().InstanceId) throw new ArgumentException("Module source instance mismatch.");
            this.modules = modules;
            this.cityOverview = cityOverview;
            this.simulationProgress = simulationProgress;
            this.milestones = milestones;
            this.progression = progression;
            this.developmentNodes = developmentNodes;
            this.land = land;
            this.buildings = buildings;
            this.placementAssets = placementAssets;
            this.buildingPlacement = buildingPlacement;
            this.buildingDefinition = buildingDefinition;
            this.entityReads = entityReads;
            this.zoneReads = zoneReads;
            this.objectNames = objectNames;
            this.saveList = saveList;
            this.referenceSave = referenceSave;
            this.saveFingerprints = saveFingerprints;
            this.continueGame = continueGame;
            this.newGameMaps = newGameMaps;
            this.autosaveSettings = autosaveSettings;
            this.enableSaves = enableSaves;
            this.graphicsResources = graphicsResources;
        }
        private static DeferredCapabilityRead EntityResult(EntityReadBroker.ReadLease? read) => read == null
            ? Immediate(EntityReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"))
            : new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);

        public DeferredCapabilityRead BeginRead(string capabilityId, string revision, JToken arguments, GrantSnapshot subject)
        {
            if (capabilityId == LaunchPresentation.Id && revision == LaunchPresentation.SchemaRevision)
            {
                Guid id = ReadLaunchRequestId(arguments);
                return readPresentation?.Invoke(id) ?? Immediate(ContractCodec.EncodeGameLaunchPresentationResult(
                    new GameLaunchPresentationResult { RequestId = id.ToString("N"), Stage = "unavailable" }));
            }
            if (capabilityId == "buildings.placement.definition.get" && revision == "5")
            {
                var query = ContractCodec.DecodeBuildingDefinitionQueryV4(arguments);
                if (!PlacementDefinitionReadBroker.ValidQuery(query))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "原生定义需要当前加载的确切资产引用。");
                if (buildingDefinition == null) return Immediate(PlacementDefinitionReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = buildingDefinition.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "buildings.relocation.definition.get" && revision == "2")
            {
                var query = ContractCodec.DecodeBuildingRelocationQueryV2(arguments);
                if (!PlacementDefinitionReadBroker.ValidQuery(query))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "建筑迁移定义需要当前加载代次和确切建筑引用。");
                if (buildingDefinition == null) return Immediate(PlacementDefinitionReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = buildingDefinition.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "buildings.upgrades.definition.get" && revision == "13")
            {
                var query = ContractCodec.DecodeBuildingUpgradeDefinitionQueryV5(arguments);
                if (!PlacementDefinitionReadBroker.ValidQuery(query))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "建筑升级定义需要当前加载代次和确切升级引用。");
                if (buildingDefinition == null) return Immediate(PlacementDefinitionReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = buildingDefinition.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "network.road.definition.get" && revision == "17")
            {
                var query = ContractCodec.DecodeRoadDefinitionQueryV14(arguments);
                if (!PlacementDefinitionReadBroker.ValidQuery(query))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "道路需要当前加载的确切资产、两个不同端点及有效边中参数。");
                if (buildingDefinition == null) return Immediate(PlacementDefinitionReadBroker.RoadUnavailableResult("SOURCE_UNAVAILABLE"));
                var read = buildingDefinition.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "buildings.placement.preflight" && revision == "2")
            {
                var query = ContractCodec.DecodeBuildingPlacementQuery(arguments);
                if (!BuildingPlacementReadBroker.ValidQuery(query))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "前置检查需要当前加载的确切资产引用。");
                if (buildingPlacement == null) return Immediate(BuildingPlacementReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = buildingPlacement.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "assets.placement.list" && revision == "4")
            {
                var query = ContractCodec.DecodePlacementAssetsQuery(arguments);
                if (!PlacementAssetReadBroker.ValidQuery(query))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "资产目录需要有效的加载代次与组引用。");
                if (placementAssets == null) return Immediate(PlacementAssetReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = placementAssets.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if ((capabilityId, revision) is ("network.edges.search", "1") or ("buildings.search", "2"))
            {
                var query = capabilityId == "buildings.search"
                    ? new EntityReadQuery(ContractCodec.DecodeBuildingSearchQueryV2(arguments))
                    : new EntityReadQuery(ContractCodec.DecodeNetworkEdgeSearchQuery(arguments));
                if (query.Bounds is not { IsValid: true })
                    throw new CapabilityFailure("INVALID_ARGUMENT", "世界范围需要有效的三维边界，X/Z 各最多 1024 米。");
                if (entityReads == null) return Immediate(EntityReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = entityReads.CaptureSearch(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            switch ((capabilityId, revision))
            {
                case ("network.node.get", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeNetworkNodeQuery(arguments)));
                case ("network.edge.get", "4"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeNetworkEdgeQueryV2(arguments)));
                case ("network.road.zoning.preflight", "4"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeRoadZoningPreflightQuery(arguments)));
                case ("network.lane.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeNetworkLaneQuery(arguments)));
                case ("buildings.infrastructure.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeBuildingInfrastructureQuery(arguments)));
                case ("buildings.service-status.get", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeBuildingServiceStatusQueryV2(arguments)));
                case ("buildings.upgrades.list", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeBuildingUpgradesQuery(arguments)));
                case ("buildings.upgrades.preflight", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeBuildingUpgradePreflightQuery(arguments)));
                case ("buildings.service-districts.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeBuildingServiceDistrictsQuery(arguments)));
                case ("buildings.garbage-transfers.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeBuildingGarbageTransfersQuery(arguments)));
                case ("districts.list", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeDistrictListQuery(arguments)));
                case ("transport.lines.list", "2"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportLineListQuery(arguments)));
                case ("transport.line.waypoints.get", "2"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportLineWaypointsQuery(arguments)));
                case ("transport.line.segments.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportLineSegmentsQuery(arguments)));
                case ("transport.segment.path.get", "2"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportSegmentPathQuery(arguments)));
                case ("transport.stop.lines.get", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportStopLinesQuery(arguments)));
                case ("transport.line.modes.list", "2"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportLineModesQueryV2(arguments)));
                case ("transport.line.vehicles.get", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportLineVehiclesQuery(arguments)));
                case ("transport.line.vehicle-options.get", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportLineVehicleOptionsQuery(arguments)));
                case ("transport.line.settings.get", "2"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportLineSettingsQueryV2(arguments)));
                case ("transport.route.preflight", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportRoutePreflightQuery(arguments)));
                case ("transport.outside.list", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportOutsideQuery(arguments)));
                case ("transport.stops.list", "2"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportStopsQuery(arguments)));
                case ("transport.taxi.stands.list", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTransportTaxiStandsQuery(arguments)));
                case ("mods.catalog.get", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeCatalogQuery(arguments)));
                case ("mods.nodes.get", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeNodesQuery(arguments)));
                case ("mods.networks.get", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeNetworksQuery(arguments)));
                case ("mods.lights.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeLightsQuery(arguments)));
                case ("mods.traffic.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeTrafficQuery(arguments)));
                case ("mods.anarchy.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeAnarchyQuery(arguments)));
                case ("mods.bulldozer.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeBulldozerQuery(arguments)));
                case ("mods.move.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeMoveQuery(arguments)));
                case ("mods.builder.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeBuilderQuery(arguments)));
                case ("mods.placement.get", "2"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodePlacementQuery(arguments)));
                case ("mods.placemaker.get", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodePlacemakerQuery(arguments)));
                case ("mods.active.list", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeActiveModsQuery(arguments)));
                case ("assets.search", "2"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeAssetSearchQuery(arguments)));
                case ("assets.placement.resolve", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodePlacementAssetResolveQuery(arguments)));
                case ("workplaces.get", "3"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeWorkplaceQuery(arguments)));
                case ("network.asset.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeNetworkAssetQuery(arguments)));
                case ("economy.budget.get", "1"):
                    return EntityResult(entityReads?.CaptureBudget(ContractCodec.DecodeEconomyQuery(arguments)));
                case ("economy.loan.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeEconomyLoanQuery(arguments)));
                case ("economy.parking.get", "2"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeEconomyParkingQuery(arguments)));
                case ("city.demographics.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeCityScopeQuery(arguments)));
                case ("city.policies.get", "2"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeCityPoliciesQueryV2(arguments)));
                case ("economy.services.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeEconomyServicesQuery(arguments)));
                case ("economy.taxes.get", "1"):
                    return EntityResult(entityReads?.CaptureTaxes(ContractCodec.DecodeEconomyQuery(arguments)));
                case ("utilities.overview.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeUtilityOverviewQuery(arguments)));
                case ("utilities.edge.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeUtilityEdgeQuery(arguments)));
                case ("utilities.facility.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeUtilityFacilityQuery(arguments)));
                case ("utilities.outside.list", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeUtilityOutsideQuery(arguments)));
                case ("industry.resources.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeIndustryResourceQuery(arguments)));
                case ("industry.company.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeIndustryCompanyQuery(arguments)));
                case ("industry.supply.get", "1"):
                    return EntityResult(entityReads?.Capture(ContractCodec.DecodeIndustrySupplyQuery(arguments)));
            }
            if (capabilityId == "zoning.cells.get" && revision == "1")
            {
                var query = ContractCodec.DecodeZoneCellsQuery(arguments);
                if (!ZoneReadBroker.ValidQuery(query))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "分区格查询需要有效加载代次和每轴不超过 256 米的正范围。");
                if (zoneReads == null) return Immediate(ZoneReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = zoneReads.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "zoning.types.list" && revision == "1")
            {
                var query = ContractCodec.DecodeZoneTypesQuery(arguments);
                if (!ZoneReadBroker.ValidQuery(query))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "分区类型查询需要有效加载代次。");
                if (zoneReads == null) return Immediate(ZoneReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = zoneReads.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "zoning.lots.get" && revision == "1")
            {
                var query = ContractCodec.DecodeZoneLotsQuery(arguments);
                if (!ZoneReadBroker.ValidQuery(query))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "空置地块查询需要有效加载代次和互不重复的格块引用。");
                if (zoneReads == null) return Immediate(ZoneReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = zoneReads.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "zoning.paint.preflight" && revision == "2")
            {
                var query = ContractCodec.DecodeZonePaintQuery(arguments);
                if (!ZoneReadBroker.ValidGeneration(query.Scope.Generation) || ZonePaintSelection.Create(query) is not { } selection)
                    throw new CapabilityFailure("INVALID_ARGUMENT", "分区预检需要有效加载代次，以及每轴不超过 256 米的非自交多边形。");
                if (zoneReads == null) return Immediate(ZoneReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = zoneReads.Capture(selection);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "zoning.lot.assets.list" && revision == "1")
            {
                var query = ContractCodec.DecodeZoneLotAssetsQuery(arguments);
                if (!ZoneReadBroker.ValidQuery(query))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "可生长资产查询需要有效加载代次和原页游标。");
                if (zoneReads == null) return Immediate(ZoneReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = zoneReads.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "zoning.lot.buildings.get" && revision == "1")
            {
                var query = ContractCodec.DecodeZoneLotBuildingsQuery(arguments);
                if (!ZoneReadBroker.ValidGeneration(query.Scope.Generation))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "地块建筑查询需要有效加载代次。");
                if (zoneReads == null) return Immediate(ZoneReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = zoneReads.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "city.demand.get" && revision == "1")
            {
                var query = ContractCodec.DecodeCityDemandQuery(arguments);
                if (!ZoneReadBroker.ValidGeneration(query.Scope.Generation))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "需求查询需要有效加载代次。");
                if (zoneReads == null) return Immediate(ZoneReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = zoneReads.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "objects.name.get" && revision == "2")
            {
                var query = ContractCodec.DecodeObjectNameQuery(arguments);
                if (!ObjectNameReadBroker.ValidReference(query))
                    throw new CapabilityFailure("INVALID_ARGUMENT", "命名读取需要有效的实体引用与加载代次。");
                if (objectNames == null) return Immediate(ObjectNameReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = objectNames.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "game.maps.list" && revision == "4")
            {
                var query = ContractCodec.DecodeNewGameMapListQuery(arguments);
                if (newGameMaps == null) return Immediate(NewGameMapReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = newGameMaps.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "saves.continue.get" && revision == "6")
            {
                if (continueGame == null) return Immediate(ContinueGameReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = continueGame.Capture();
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "saves.autosave.get" && revision == "1")
            {
                if (autosaveSettings == null) return Immediate(AutosaveSettingsReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = autosaveSettings.Capture();
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "saves.reference.get" && revision == "1")
            {
                var query = ContractCodec.DecodeReferenceSaveQuery(arguments);
                if (referenceSave == null) return Immediate(ReferenceSaveReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = referenceSave.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "saves.list" && revision == "4")
            {
                var query = ContractCodec.DecodeSaveListQuery(arguments);
                if (saveList == null) return Immediate(SaveListReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = saveList.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "saves.local.fingerprint" && revision == "1")
            {
                var query = ContractCodec.DecodeLocalSaveFingerprintQuery(arguments);
                if (saveFingerprints == null) return Immediate(LocalSaveFingerprintReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = saveFingerprints.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "buildings.inspect" && revision == "2")
            {
                BuildingInspectionQuery query;
                try { query = BuildingInspectionQuery.Parse(arguments); }
                catch (ArgumentException) { throw new CapabilityFailure("INVALID_ARGUMENT", "建筑读取参数或加载代次不符合契约。"); }
                if (buildings == null) return Immediate(BuildingInspectionQueryService.Unavailable("SOURCE_UNAVAILABLE"));
                var read = buildings.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "city.overview" && revision == "2")
            {
                if (!ContractCatalog.Validate("urn:skylineslink:contract:empty:1", arguments).Valid)
                    throw new CapabilityFailure("INVALID_ARGUMENT", "当前读取参数不符合契约。");
                if (cityOverview == null) return Immediate(CityOverviewQueryService.Unavailable("SOURCE_UNAVAILABLE"));
                var read = cityOverview.Capture();
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "simulation.progress.get" && revision == "3")
            {
                if (simulationProgress == null) return Immediate(SimulationProgressReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = simulationProgress.Capture();
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "milestones.get" && revision == "1")
            {
                if (milestones == null) return Immediate(CityOverviewQueryService.Unavailable("SOURCE_UNAVAILABLE"));
                var read = milestones.Capture();
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "progression.get" && revision == "2")
            {
                if (progression == null) return Immediate(CityOverviewQueryService.Unavailable("SOURCE_UNAVAILABLE"));
                var read = progression.Capture();
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "progression.land.get" && revision == "2")
            {
                var query = ContractCodec.DecodeLandQuery(arguments);
                if (land == null) return Immediate(LandReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = land.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "progression.development.list" && revision == "1")
            {
                var query = ContractCodec.DecodeDevelopmentNodeQuery(arguments);
                if (developmentNodes == null) return Immediate(DevelopmentNodeReadBroker.UnavailableResult("SOURCE_UNAVAILABLE"));
                var read = developmentNodes.Capture(query);
                return new DeferredCapabilityRead(read.Completion, read, read.GetCurrentResult);
            }
            if (capabilityId == "system.modules.get" && revision == "1")
            {
                var checkedInput = ContractCatalog.Validate("urn:skylineslink:contract:module-runtime-query:1", arguments);
                if (!checkedInput.Valid) throw new CapabilityFailure("INVALID_ARGUMENT", "当前读取参数不符合契约。");
                if (modules == null) return Immediate(ModuleRuntimeQueryService.Unavailable("SOURCE_UNAVAILABLE"));
                var read = (string?)arguments["kind"] == "capture" ? modules.Capture(subject.ProfileInstanceId) :
                    modules.Page(subject.ProfileInstanceId, (string)arguments["snapshotId"]!, (int)arguments["offset"]!);
                return new DeferredCapabilityRead(read.Completion, read);
            }
            return Immediate(Execute(capabilityId, revision, arguments, subject));
        }
        private static Guid ReadLaunchRequestId(JToken arguments)
        {
            var query = ContractCodec.DecodeGameLaunchReceiptQuery(arguments);
            if (!Guid.TryParseExact(query.RequestId, "N", out Guid id) || id == Guid.Empty)
                throw new CapabilityFailure("INVALID_ARGUMENT", "启动请求 ID 无效。");
            return id;
        }
        public JToken Execute(string capabilityId, string revision, JToken arguments, GrantSnapshot subject)
        {
            if (capabilityId == "system.resources.get" && revision == "2")
                return ContractCodec.EncodeSystemResourcesResultV2(ProcessResources.Read(context.Read().InstanceId, graphicsResources));
            if (capabilityId == "tasks.list" && revision == "2")
            {
                try
                {
                    if (operations == null) throw new OperationRejectedException("TASKS_UNAVAILABLE");
                    var tasks = operations.LookupTasks(subject);
                    var result = new TaskListV2 { InstanceId = context.Read().InstanceId, Tasks = new List<TaskListV2TasksItem>(tasks.Count) };
                    foreach (var task in tasks)
                    {
                        var origin = task.Origin!;
                        result.Tasks.Add(new TaskListV2TasksItem
                        {
                            TaskId = task.TaskId,
                            Origin = new TaskListV2TasksItemOrigin { InstanceId = origin.InstanceId,
                                Generation = origin.Generation.ToString(CultureInfo.InvariantCulture), CityId = origin.CityId },
                            OwnerProfileId = task.Owner!.ProfileId,
                            OwnerProfileInstanceId = task.Owner.ProfileInstanceId,
                            Title = task.Title,
                            GoalRevision = task.GoalRevision,
                            ControlVersion = task.ControlVersion,
                            Durability = task.Durability,
                            StopRequested = task.StopRequested,
                            IsStopped = task.IsStopped
                        });
                    }
                    return ContractCodec.EncodeTaskListV2(result);
                }
                catch (OperationRejectedException error) { throw Failure(error); }
            }
            if (capabilityId == "tasks.stop.get" && revision == "1")
            {
                try { return TaskStopQueryService.Execute(operations, arguments, subject, context.Read().InstanceId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); }
                catch (OperationRejectedException error) { throw Failure(error); }
            }
            if (capabilityId == "tasks.create.get" && revision == "2")
                return TaskSubmissionQueryService.ReadCreation(operations, arguments, subject, context.Read().InstanceId,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (capabilityId == "tasks.goal.revise.get" && revision == "1")
                return TaskSubmissionQueryService.ReadRevision(operations, arguments, subject, context.Read().InstanceId,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (capabilityId == "tasks.goal.get" && revision == "1")
                return TaskGoalQueryService.Execute(operations, arguments, subject, context.Read().InstanceId,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (capabilityId == "tasks.resume.get" && revision == "6")
            {
                var query = ContractCodec.DecodeTaskResumeQuery(arguments);
                try
                {
                    if (operations == null) throw new OperationRejectedException("TASKS_UNAVAILABLE");
                    return ContractCodec.EncodeTaskResumeEvidenceV6(operations.ReadTaskResume(query.TaskId,
                        query.SaveOperationId.HasValue ? query.SaveOperationId.Value : null, subject,
                        query.CheckpointPage.HasValue ? query.CheckpointPage.Value : null));
                }
                catch (OperationRejectedException error) { throw Failure(error); }
            }
            if (capabilityId == OperationLookup.Id && revision == OperationLookup.SchemaRevision)
            {
                try
                {
                    return OperationQueryService.Execute(operations, arguments, subject,
                        context.Read().InstanceId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                }
                catch (OperationRejectedException error)
                {
                    // 请求进入后仍可能同时撤权；保留领域原因，不把普通拒绝变成管道异常。
                    if (error.Code == "UNAUTHORIZED") throw new CapabilityFailure(error.Code, "当前读取授权已失效。");
                    if (error.Code == "HISTORY_UNAVAILABLE") throw new CapabilityFailure(error.Code, "尚无可核验的历史检查点。");
                    if (error.Code == "COMMAND_KIND_MISMATCH") throw new CapabilityFailure(error.Code, "此请求标识不属于操作查询。");
                    throw;
                }
            }
            if (capabilityId != "system.context" || revision != "6") throw new CapabilityFailure("CAPABILITY_UNAVAILABLE", "能力尚未实现。");
            var snapshot = context.Read();
            return ContractCodec.EncodeContextV6(new ContextV6 { ProductVersion = productVersion, ContractVersion = "6",
                InstanceId = snapshot.InstanceId, GameState = snapshot.State, CatalogRevision = "1",
                MenuGeneration = snapshot.State == "menu" ? snapshot.Generation.ToString(CultureInfo.InvariantCulture) : null,
                World = snapshot.State != "ready" ? null : new ContextV6World { CityId = snapshot.CityId,
                    Generation = snapshot.Generation.ToString(CultureInfo.InvariantCulture), SourceSaveAssetId = snapshot.SourceSaveAssetId,
                    SourceSaveProviderId = snapshot.SourceSaveProviderId,
                    SourceSaveFingerprint = snapshot.SourceSaveVersion is { } version
                        ? new ContextV6WorldSourceSaveFingerprint { Bytes = version.Bytes, Sha256 = version.Sha256 } : null } });
        }

        public JToken ExecuteWriteAdmission(string capabilityId, JToken arguments, GrantSnapshot subject)
        {
            if (capabilityId == "game.launch.release")
            {
                Guid id = ReadLaunchRequestId(arguments);
                return ContractCodec.EncodeGameLaunchReleaseResult(new GameLaunchReleaseResult
                {
                    RequestId = id.ToString("N"), Status = releasePresentation?.Invoke(id, subject) ?? "unavailable"
                });
            }
            if (capabilityId == "progression.land.purchase")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("LAND_PURCHASE_UNAVAILABLE");
                var query = ContractCodec.DecodeLandPurchaseQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                LandPurchaseTarget target;
                try
                {
                    target = new LandPurchaseTarget(query.SelectionFingerprint, checked((int)query.TileCount),
                        checked((int)query.ExpectedCost), checked((int)query.ExpectedUpkeepChange));
                }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_ARGUMENT"); }
                var key = query.SubmissionKey;
                var receipt = operations.BeginLandPurchase(new SubmissionKey(key.WriteContextId, key.RequestId), target, subject,
                    query.Scope.InstanceId, generation);
                return WriteAcceptance(key, receipt);
            }
            if (capabilityId == "zoning.paint")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("ZONE_PAINT_UNAVAILABLE");
                var query = ContractCodec.DecodeZonePaintCommitQuery(arguments);
                RequireLoadedGeneration(query.Selection.Scope.Generation);
                if (ZonePaintSelection.Create(query.Selection) is not { } selection)
                    throw new OperationRejectedException("INVALID_ARGUMENT");
                var key = query.SubmissionKey;
                ZonePaintTarget target;
                try { target = new ZonePaintTarget(selection, query.CandidateVersion); }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_ARGUMENT"); }
                return WriteAcceptance(key, operations.BeginZonePaint(new SubmissionKey(key.WriteContextId, key.RequestId), target, subject));
            }
            if (capabilityId == "network.road.build")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("ROAD_BUILD_UNAVAILABLE");
                var query = ContractCodec.DecodeRoadBuildQuery(arguments);
                RoadBuildTarget target;
                try
                {
                    query.Candidate.IncludeCandidateVersion = new Optional<bool>(true);
                    target = new RoadBuildTarget(query.Candidate, query.CandidateVersion);
                }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_ARGUMENT"); }
                var key = query.SubmissionKey;
                return WriteAcceptance(key, operations.BeginRoadBuild(new SubmissionKey(key.WriteContextId, key.RequestId), target, subject));
            }
            if (capabilityId == "network.road.zoning.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("ROAD_ZONING_UNAVAILABLE");
                var query = ContractCodec.DecodeRoadZoningCommitQueryV2(arguments);
                RoadZoningTarget target;
                try { target = new RoadZoningTarget(query.Candidate, query.CandidateVersion, checked((int)query.ExpectedNetAmount)); }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_ARGUMENT"); }
                var key = query.SubmissionKey;
                return WriteAcceptance(key, operations.BeginRoadZoning(new SubmissionKey(key.WriteContextId, key.RequestId), target, subject));
            }
            if (capabilityId is "buildings.build" or "buildings.relocate" or "buildings.upgrades.install")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("BUILDING_BUILD_UNAVAILABLE");
                BuildingBuildTarget target;
                OperationSubmissionKey key;
                try
                {
                    if (capabilityId == "buildings.build")
                    {
                        var query = ContractCodec.DecodeBuildingBuildQuery(arguments);
                        (target, key) = (new BuildingBuildTarget(query.Command), query.SubmissionKey);
                    }
                    else if (capabilityId == "buildings.relocate")
                    {
                        var query = ContractCodec.DecodeBuildingRelocationWriteQuery(arguments);
                        (target, key) = (new BuildingBuildTarget(query.Command), query.SubmissionKey);
                    }
                    else
                    {
                        var query = ContractCodec.DecodeFixedUpgradeInstallQueryV2(arguments);
                        (target, key) = (new BuildingBuildTarget(query.Command), query.SubmissionKey);
                    }
                }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_ARGUMENT"); }
                return WriteAcceptance(key, operations.BeginBuildingBuild(new SubmissionKey(key.WriteContextId, key.RequestId), target, subject));
            }
            if (capabilityId == "progression.development.unlock")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("DEVELOPMENT_UNLOCK_UNAVAILABLE");
                var query = ContractCodec.DecodeDevelopmentUnlockQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var key = query.SubmissionKey;
                var target = new DevelopmentUnlockTarget(checked((int)query.EntityIndex), checked((int)query.EntityVersion), checked((int)query.ExpectedPointCost));
                var receipt = operations.BeginDevelopmentUnlock(new SubmissionKey(key.WriteContextId, key.RequestId), target, subject,
                    query.Scope.InstanceId, generation);
                return WriteAcceptance(key, receipt);
            }
            if (capabilityId == "economy.loan.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("LOAN_CHANGE_UNAVAILABLE");
                var query = ContractCodec.DecodeEconomyLoanSetQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var target = new EconomyLoanTarget((int)query.Target.ExpectedPrincipal, (int)query.Target.DesiredPrincipal);
                var key = query.SubmissionKey;
                return WriteAcceptance(key, operations.BeginEconomyLoan(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            static string EntityId(ModEntity entity) => FormattableString.Invariant($"{entity.Index}:{entity.Version}");
            JToken BeginMod(ModScope scope, OperationSubmissionKey key, ModActionTarget target)
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE");
                return WriteAcceptance(key, operations.BeginModAction(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, scope.InstanceId, RequireLoadedGeneration(scope.Generation)));
            }
            if (capabilityId == "mods.catalog.apply")
            {
                var query = ContractCodec.DecodeCatalogApplyQuery(arguments);
                var (action, reference) = query.Target switch
                {
                    CatalogApplyQueryTargetFavorite t => (t.Kind, EntityId(t.Ref)),
                    CatalogApplyQueryTargetTag t => (t.Kind, EntityId(t.Ref)),
                    CatalogApplyQueryTargetSelect t => (t.Kind, EntityId(t.Ref)),
                    CatalogApplyQueryTargetRelease t => (t.Kind, t.Selection),
                    _ => throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE"),
                };
                return BeginMod(query.Scope, query.SubmissionKey, new PendingModAction<CatalogApplyQuery>(
                    "catalog." + action, reference, query, value => ContractCodec.EncodeCatalogApplyQuery(value)));
            }
            if (capabilityId == "mods.nodes.apply")
            {
                var query = ContractCodec.DecodeNodesApplyQuery(arguments);
                var (action, reference) = query.Target switch
                {
                    NodesApplyQueryTargetOpen t => (t.Kind, "NodeController"),
                    NodesApplyQueryTargetSelect t => (t.Kind, EntityId(t.Node)),
                    NodesApplyQueryTargetStyle t => (t.Kind, EntityId(t.Node)),
                    NodesApplyQueryTargetNodeMode t => (t.Kind, EntityId(t.Node)),
                    NodesApplyQueryTargetEndMode t => (t.Kind, EntityId(t.Edge)),
                    NodesApplyQueryTargetNodeShift t => (t.Kind, EntityId(t.Node)),
                    NodesApplyQueryTargetResetNode t => (t.Kind, EntityId(t.Node)),
                    NodesApplyQueryTargetResetEnd t => (t.Kind, EntityId(t.Edge)),
                    NodesApplyQueryTargetAllCrosswalks t => (t.Kind, EntityId(t.Node)),
                    NodesApplyQueryTargetAdjust t => (t.Kind, EntityId(t.Edge)),
                    NodesApplyQueryTargetOption t => (t.Kind, EntityId(t.Edge)),
                    NodesApplyQueryTargetCrosswalk t => (t.Kind, EntityId(t.Edge)),
                    NodesApplyQueryTargetRelease t => (t.Kind, t.Ticket),
                    _ => throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE"),
                };
                return BeginMod(query.Scope, query.SubmissionKey, new PendingModAction<NodesApplyQuery>(
                    "nodes." + action, reference, query, value => ContractCodec.EncodeNodesApplyQuery(value)));
            }
            if (capabilityId == "mods.networks.apply")
            {
                var query = ContractCodec.DecodeNetworksApplyQuery(arguments);
                var (action, reference) = query.Target switch
                {
                    NetworksApplyQueryTargetOpen t => (t.Kind, t.Mode),
                    NetworksApplyQueryTargetNumber t => (t.Kind, t.Key),
                    NetworksApplyQueryTargetOption t => (t.Kind, t.Key),
                    NetworksApplyQueryTargetChoice t => (t.Kind, t.Key),
                    NetworksApplyQueryTargetHandle t => (t.Kind, EntityId(t.Ref)),
                    NetworksApplyQueryTargetAsset t => (t.Kind, EntityId(t.Ref)),
                    NetworksApplyQueryTargetFilter t => (t.Kind, t.Field + "." + t.Name),
                    NetworksApplyQueryTargetPoint t => (t.Kind, t.Ticket),
                    NetworksApplyQueryTargetUndoPoint t => (t.Kind, t.Ticket),
                    NetworksApplyQueryTargetSplit t => (t.Kind, EntityId(t.Edge)),
                    NetworksApplyQueryTargetMerge t => (t.Kind, EntityId(t.Node)),
                    NetworksApplyQueryTargetSelect t => (t.Kind, EntityId(t.Ref)),
                    NetworksApplyQueryTargetBack t => (t.Kind, EntityId(t.Ref)),
                    NetworksApplyQueryTargetApply t => (t.Kind, t.Digest),
                    NetworksApplyQueryTargetRelease t => (t.Kind, t.Ticket),
                    _ => throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE"),
                };
                return BeginMod(query.Scope, query.SubmissionKey, new PendingModAction<NetworksApplyQuery>(
                    "networks." + action, reference, query, value => ContractCodec.EncodeNetworksApplyQuery(value)));
            }
            if (capabilityId == "mods.lights.apply")
            {
                var query = ContractCodec.DecodeLightsApplyQuery(arguments);
                var (action, reference) = query.Target switch
                {
                    LightsApplyQueryTargetOpen t => (t.Kind, "TrafficLightManager"),
                    LightsApplyQueryTargetSelect t => (t.Kind, EntityId(t.Node)),
                    LightsApplyQueryTargetMember t => (t.Kind, EntityId(t.Node)),
                    LightsApplyQueryTargetRename t => (t.Kind, EntityId(t.Group)),
                    LightsApplyQueryTargetDisplay t => (t.Kind, EntityId(t.Group)),
                    LightsApplyQueryTargetGenerate t => (t.Kind, EntityId(t.Group)),
                    LightsApplyQueryTargetAppend t => (t.Kind, EntityId(t.Group)),
                    LightsApplyQueryTargetCopy t => (t.Kind, EntityId(t.Group)),
                    LightsApplyQueryTargetRemove t => (t.Kind, EntityId(t.Group)),
                    LightsApplyQueryTargetSwap t => (t.Kind, EntityId(t.Group)),
                    LightsApplyQueryTargetDuration t => (t.Kind, EntityId(t.Group)),
                    LightsApplyQueryTargetWeight t => (t.Kind, EntityId(t.Group)),
                    LightsApplyQueryTargetOption t => (t.Kind, EntityId(t.Group)),
                    LightsApplyQueryTargetPhaseName t => (t.Kind, EntityId(t.Group)),
                    LightsApplyQueryTargetMask t => (t.Kind, EntityId(t.Ref)),
                    LightsApplyQueryTargetPerLane t => (t.Kind, EntityId(t.Edge)),
                    LightsApplyQueryTargetRelease t => (t.Kind, t.Ticket),
                    LightsApplyQueryTargetCreate t => (t.Kind, EntityId(t.Node)),
                    _ => throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE"),
                };
                return BeginMod(query.Scope, query.SubmissionKey, new PendingModAction<LightsApplyQuery>(
                    "lights." + action, reference, query, value => ContractCodec.EncodeLightsApplyQuery(value)));
            }
            if (capabilityId == "mods.traffic.apply")
            {
                var query = ContractCodec.DecodeTrafficApplyQuery(arguments);
                var (action, reference) = query.Target switch
                {
                    TrafficApplyQueryTargetOpen t => (t.Kind, t.Mode),
                    TrafficApplyQueryTargetSelect t => (t.Kind, EntityId(t.Node)),
                    TrafficApplyQueryTargetPriorityMode t => (t.Kind, t.Desired),
                    TrafficApplyQueryTargetOverlay t => (t.Kind, t.Desired),
                    TrafficApplyQueryTargetPreview t => (t.Kind, EntityId(t.Node)),
                    TrafficApplyQueryTargetPriority t => (t.Kind, EntityId(t.Handle)),
                    TrafficApplyQueryTargetConnection t => (t.Kind, EntityId(t.Source) + ">" + EntityId(t.Target)),
                    TrafficApplyQueryTargetCancel t => (t.Kind, EntityId(t.Node)),
                    TrafficApplyQueryTargetApply t => (t.Kind, EntityId(t.Node)),
                    TrafficApplyQueryTargetRelease t => (t.Kind, t.Ticket),
                    _ => throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE"),
                };
                return BeginMod(query.Scope, query.SubmissionKey, new PendingModAction<TrafficApplyQuery>(
                    "traffic." + action, reference, query, value => ContractCodec.EncodeTrafficApplyQuery(value)));
            }
            if (capabilityId == "mods.anarchy.apply")
            {
                var query = ContractCodec.DecodeAnarchyApplyQuery(arguments);
                var (action, reference) = query.Target switch
                {
                    AnarchyApplyQueryTargetRefresh t => (t.Kind, "props"),
                    AnarchyApplyQueryTargetElevation t => (t.Kind, t.Selection),
                    AnarchyApplyQueryTargetVariance t => (t.Kind, t.Selection),
                    AnarchyApplyQueryTargetStep t => (t.Kind, t.Selection),
                    AnarchyApplyQueryTargetLock t => (t.Kind, t.Selection),
                    AnarchyApplyQueryTargetUpgrade t => (t.Kind, t.Channel + "." + t.Name),
                    _ => throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE"),
                };
                return BeginMod(query.Scope, query.SubmissionKey, new PendingModAction<AnarchyApplyQuery>(
                    "anarchy." + action, reference, query, value => ContractCodec.EncodeAnarchyApplyQuery(value)));
            }
            if (capabilityId == "mods.bulldozer.apply")
            {
                var query = ContractCodec.DecodeBulldozerApplyQuery(arguments);
                var (action, reference) = query.Target switch
                {
                    BulldozerApplyQueryTargetOpen t => (t.Kind, t.Mode),
                    BulldozerApplyQueryTargetTarget t => (t.Kind, t.Desired),
                    BulldozerApplyQueryTargetFilter t => (t.Kind, t.Name),
                    BulldozerApplyQueryTargetOption t => (t.Kind, t.Field),
                    BulldozerApplyQueryTargetUpgrade t => (t.Kind, t.Ticket),
                    BulldozerApplyQueryTargetSelect t => (t.Kind, EntityId(t.Ref)),
                    BulldozerApplyQueryTargetApply t => (t.Kind, EntityId(t.Ref)),
                    BulldozerApplyQueryTargetRelease t => (t.Kind, t.Ticket),
                    _ => throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE"),
                };
                return BeginMod(query.Scope, query.SubmissionKey, new PendingModAction<BulldozerApplyQuery>(
                    "bulldozer." + action, reference, query, value => ContractCodec.EncodeBulldozerApplyQuery(value)));
            }
            if (capabilityId == "mods.move.apply")
            {
                var query = ContractCodec.DecodeMoveApplyQuery(arguments);
                var (action, reference) = query.Target switch
                {
                    MoveApplyQueryTargetOpen t => (t.Kind, "MoveIt"),
                    MoveApplyQueryTargetMode t => (t.Kind, t.Desired),
                    MoveApplyQueryTargetFiltering t => (t.Kind, "filters"),
                    MoveApplyQueryTargetFilter t => (t.Kind, t.Name),
                    MoveApplyQueryTargetSelect t => (t.Kind, t.Selection),
                    MoveApplyQueryTargetApply t => (t.Kind, t.Digest),
                    MoveApplyQueryTargetUndo t => (t.Kind, t.Digest),
                    MoveApplyQueryTargetRedo t => (t.Kind, t.Digest),
                    MoveApplyQueryTargetRelease t => (t.Kind, t.Ticket),
                    _ => throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE"),
                };
                return BeginMod(query.Scope, query.SubmissionKey, new PendingModAction<MoveApplyQuery>(
                    "move." + action, reference, query, value => ContractCodec.EncodeMoveApplyQuery(value)));
            }
            if (capabilityId == "mods.builder.apply")
            {
                var query = ContractCodec.DecodeBuilderApplyQuery(arguments);
                var (action, reference) = query.Target switch
                {
                    BuilderApplyQueryTargetOpen t => (t.Kind, EntityId(t.Ref)),
                    BuilderApplyQueryTargetRename t => (t.Kind, t.Draft),
                    BuilderApplyQueryTargetOption t => (t.Kind, t.Draft),
                    BuilderApplyQueryTargetDuplicate t => (t.Kind, t.Draft),
                    BuilderApplyQueryTargetLayout t => (t.Kind, t.Draft),
                    BuilderApplyQueryTargetApply t => (t.Kind, t.Digest),
                    BuilderApplyQueryTargetRelease t => (t.Kind, t.Ticket),
                    _ => throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE"),
                };
                return BeginMod(query.Scope, query.SubmissionKey, new PendingModAction<BuilderApplyQuery>(
                    "builder." + action, reference, query, value => ContractCodec.EncodeBuilderApplyQuery(value)));
            }
            if (capabilityId == "mods.placement.apply")
            {
                var query = ContractCodec.DecodePlacementApplyQuery(arguments);
                var (action, reference) = query.Target switch
                {
                    PlacementApplyQueryTargetTarget t => (t.Kind, t.Selection),
                    PlacementApplyQueryTargetApply t => (t.Kind, t.Digest),
                    PlacementApplyQueryTargetClear t => (t.Kind, t.Selection),
                    _ => throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE"),
                };
                return BeginMod(query.Scope, query.SubmissionKey, new PendingModAction<PlacementApplyQuery>(
                    "placement." + action, reference, query, value => ContractCodec.EncodePlacementApplyQuery(value)));
            }
            if (capabilityId == "mods.placemaker.apply")
            {
                var query = ContractCodec.DecodePlacemakerApplyQuery(arguments);
                var (action, reference) = query.Target switch
                {
                    PlacemakerApplyQueryTargetOpen t => (t.Kind, "Placemaker"),
                    PlacemakerApplyQueryTargetOutline t => (t.Kind, t.RecipeId),
                    PlacemakerApplyQueryTargetBlock t => (t.Kind, t.RecipeId),
                    PlacemakerApplyQueryTargetNumber t => (t.Kind, t.ControlId),
                    PlacemakerApplyQueryTargetChoice t => (t.Kind, t.ControlId),
                    PlacemakerApplyQueryTargetToggle t => (t.Kind, t.ControlId),
                    PlacemakerApplyQueryTargetMarker t => (t.Kind, t.Step),
                    PlacemakerApplyQueryTargetBuild t => (t.Kind, t.Preview),
                    PlacemakerApplyQueryTargetCancel t => (t.Kind, t.Ticket),
                    PlacemakerApplyQueryTargetRenameGroup t => (t.Kind, t.GroupId.ToString(CultureInfo.InvariantCulture)),
                    _ => throw new OperationRejectedException("MOD_ACTION_UNAVAILABLE"),
                };
                return BeginMod(query.Scope, query.SubmissionKey, new PendingModAction<PlacemakerApplyQuery>(
                    "placemaker." + action, reference, query, value => ContractCodec.EncodePlacemakerApplyQuery(value)));
            }
            if (capabilityId == "city.policies.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("CITY_POLICY_UNAVAILABLE");
                var query = ContractCodec.DecodeCityPolicySetQueryV2(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var target = new CityPolicyTarget(query.Target);
                var key = query.SubmissionKey;
                return WriteAcceptance(key, operations.BeginCityPolicy(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "economy.services.budget.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("SERVICE_BUDGET_UNAVAILABLE");
                var query = ContractCodec.DecodeEconomyServiceBudgetSetQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var target = new EconomyServiceBudgetTarget((int)query.Target.ServicePrefab.Index, (int)query.Target.ServicePrefab.Version,
                    (int)query.Target.ExpectedPercent, (int)query.Target.DesiredPercent);
                var key = query.SubmissionKey;
                return WriteAcceptance(key, operations.BeginEconomyServiceBudget(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "economy.services.fee.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("SERVICE_FEE_UNAVAILABLE");
                var query = ContractCodec.DecodeEconomyServiceFeeSetQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                EconomyServiceFeeTarget target;
                try { target = new EconomyServiceFeeTarget((int)query.Target.ServicePrefab.Index, (int)query.Target.ServicePrefab.Version,
                    query.Target.Resource, query.Target.ExpectedRate, query.Target.DesiredRate); }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_SERVICE_FEE"); }
                var key = query.SubmissionKey;
                return WriteAcceptance(key, operations.BeginEconomyServiceFee(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "economy.taxes.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("TAX_CHANGE_UNAVAILABLE");
                var query = ContractCodec.DecodeEconomyTaxSetQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                EconomyTaxTarget target;
                try
                {
                    target = new EconomyTaxTarget(query.Target.Area, checked((int?)query.Target.EducationLevel), query.Target.Resource,
                        checked((int)query.Target.ExpectedPercent), checked((int)query.Target.DesiredPercent));
                }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_TAX_SELECTOR"); }
                var key = query.SubmissionKey;
                return WriteAcceptance(key, operations.BeginEconomyTax(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "transport.line.fare.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("TRANSPORT_FARE_UNAVAILABLE");
                var query = ContractCodec.DecodeTransportLineFareSetQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var target = new TransportLineFareTarget((int)query.Target.Line.Index, (int)query.Target.Line.Version,
                    (int)query.Target.ExpectedAmount, (int)query.Target.DesiredAmount);
                var key = new OperationSubmissionKey { WriteContextId = query.SubmissionKey.WriteContextId, RequestId = query.SubmissionKey.RequestId };
                return WriteAcceptance(key, operations.BeginTransportLineFare(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "transport.line.vehicle-count.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("TRANSPORT_LINE_VEHICLE_COUNT_UNAVAILABLE");
                var query = ContractCodec.DecodeTransportLineVehicleCountSetQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var target = new TransportLineVehicleCountTarget((int)query.Target.Line.Index, (int)query.Target.Line.Version,
                    (int)query.Target.ExpectedCount, (int)query.Target.DesiredCount);
                var key = new OperationSubmissionKey { WriteContextId = query.SubmissionKey.WriteContextId, RequestId = query.SubmissionKey.RequestId };
                return WriteAcceptance(key, operations.BeginTransportLineVehicleCount(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "transport.line.color.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException(TransportLineColorFinished.ReasonPrefix + "UNAVAILABLE");
                var query = ContractCodec.DecodeTransportLineColorSetQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var target = new TransportLineColorTarget((int)query.Target.Line.Index, (int)query.Target.Line.Version,
                    TransportLineColorTarget.Pack(query.Target.Expected), TransportLineColorTarget.Pack(query.Target.Desired));
                var key = query.SubmissionKey;
                return WriteAcceptance(key, operations.BeginTransportLineColor(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "transport.line.delete")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("TRANSPORT_LINE_DELETE_UNAVAILABLE");
                var query = ContractCodec.DecodeTransportLineDeleteQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var target = new TransportLineDeleteTarget((int)query.Target.Line.Index, (int)query.Target.Line.Version);
                var key = query.SubmissionKey;
                return WriteAcceptance(key, operations.BeginTransportLineDelete(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "transport.line.service.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("TRANSPORT_LINE_SERVICE_UNAVAILABLE");
                var query = ContractCodec.DecodeTransportLineServiceSetQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var key = new OperationSubmissionKey { WriteContextId = query.SubmissionKey.WriteContextId, RequestId = query.SubmissionKey.RequestId };
                return WriteAcceptance(key, operations.BeginTransportLineService(new SubmissionKey(key.WriteContextId, key.RequestId),
                    new TransportLineServiceTarget(query.Target), subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "transport.line.vehicle-selection.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("TRANSPORT_VEHICLE_SELECTION_UNAVAILABLE");
                var query = ContractCodec.DecodeTransportLineVehicleSelectionSetQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                TransportVehicleSelectionTarget target;
                try { target = new TransportVehicleSelectionTarget(query.Target); }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_ARGUMENT"); }
                var key = new OperationSubmissionKey { WriteContextId = query.SubmissionKey.WriteContextId, RequestId = query.SubmissionKey.RequestId };
                return WriteAcceptance(key, operations.BeginTransportVehicleSelection(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "buildings.service-policy.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("SERVICE_POLICY_UNAVAILABLE");
                var query = ContractCodec.DecodeBuildingServicePolicySetQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var target = new BuildingServicePolicyTarget((int)query.Target.Building.Index, (int)query.Target.Building.Version,
                    query.Target.Policy, query.Target.Expected, query.Target.Desired);
                var key = new OperationSubmissionKey { WriteContextId = query.SubmissionKey.WriteContextId, RequestId = query.SubmissionKey.RequestId };
                return WriteAcceptance(key, operations.BeginBuildingServicePolicy(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "buildings.service-district.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("SERVICE_DISTRICT_UNAVAILABLE");
                var query = ContractCodec.DecodeBuildingServiceDistrictSetQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var target = new BuildingServiceDistrictTarget((int)query.Target.Building.Index, (int)query.Target.Building.Version,
                    (int)query.Target.District.Index, (int)query.Target.District.Version, query.Target.DistrictType, query.Target.Expected, query.Target.Desired);
                var key = new OperationSubmissionKey { WriteContextId = query.SubmissionKey.WriteContextId, RequestId = query.SubmissionKey.RequestId };
                return WriteAcceptance(key, operations.BeginBuildingServiceDistrict(new SubmissionKey(key.WriteContextId, key.RequestId),
                    target, subject, query.Scope.InstanceId, generation));
            }
            if (capabilityId == "objects.name.set")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("OBJECT_NAME_UNAVAILABLE");
                var query = ContractCodec.DecodeObjectNameChangeQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                ObjectNameChangeTarget change;
                try
                {
                    change = new ObjectNameChangeTarget(checked((int)query.Object.Index), checked((int)query.Object.Version),
                        checked((int)query.ExpectedTarget.Index), checked((int)query.ExpectedTarget.Version), query.Name);
                }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_ARGUMENT"); }
                var key = new OperationSubmissionKey { WriteContextId = query.SubmissionKey.WriteContextId, RequestId = query.SubmissionKey.RequestId };
                return WriteAcceptance(key, operations.BeginObjectNameChange(new SubmissionKey(key.WriteContextId, key.RequestId), change, subject,
                    query.Scope.InstanceId, generation));
            }
            if (capabilityId == "milestones.close")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("MILESTONE_CLOSE_UNAVAILABLE");
                var query = ContractCodec.DecodeMilestoneCloseQuery(arguments);
                long generation = RequireLoadedGeneration(query.Scope.Generation);
                var key = query.SubmissionKey;
                var target = new MilestoneCloseTarget(checked((int)query.Index), checked((int)query.EntityIndex), checked((int)query.EntityVersion));
                var receipt = operations.BeginMilestoneClose(new SubmissionKey(key.WriteContextId, key.RequestId), target, subject,
                    query.Scope.InstanceId, generation);
                return WriteAcceptance(key, receipt);
            }
            if (capabilityId == "simulation.advance.cancel")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("SIMULATION_UNAVAILABLE");
                var query = ContractCodec.DecodeSimulationAdvanceCancelQuery(arguments);
                bool requested = operations.RequestSimulationAdvanceStop(query.OperationId, subject);
                return ContractCodec.EncodeSimulationAdvanceCancelResult(new SimulationAdvanceCancelResult {
                    OperationId = query.OperationId, Status = requested ? "requested" : "finished" });
            }
            if (capabilityId == "saves.overwrite.recover")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("SAVE_UNAVAILABLE");
                var query = ContractCodec.DecodeSaveOverwriteRecoveryQuery(arguments);
                return ContractCodec.EncodeSaveOverwriteRecoveryResult(new SaveOverwriteRecoveryResult {
                    OperationId = query.OperationId,
                    Status = operations.BeginOverwriteRecovery(query.OperationId, query.WriteContextId, subject) });
            }
            if (capabilityId == "game.exit")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("GAME_EXIT_UNAVAILABLE");
                var query = ContractCodec.DecodeGameExitQuery(arguments);
                GameExitTarget target;
                try { target = new GameExitTarget(query.SaveOperationId); }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_ARGUMENT"); }
                var key = query.SubmissionKey;
                return WriteAcceptance(key, operations.BeginGameExit(new SubmissionKey(key.WriteContextId, key.RequestId), target, subject));
            }
            if (capabilityId is "saves.continue" or "game.new")
            {
                if (operations == null || !enableSaves) throw new OperationRejectedException("LOAD_UNAVAILABLE");
                OperationSubmissionKey key;
                LoadTarget target;
                try
                {
                    if (capabilityId == "game.new")
                    {
                        var query = ContractCodec.DecodeNewGameQuery(arguments);
                        key = query.SubmissionKey;
                        var config = query.Configuration;
                        target = LoadTarget.NativeNewGame(query.MetadataAssetId, query.DataAssetId,
                            new NewGameConfiguration(config.CityName, config.ThemeId, config.ModeId, config.LeftHandTraffic, config.NaturalDisasters));
                    }
                    else
                    {
                        var query = ContractCodec.DecodeSaveContinueQuery(arguments);
                        key = query.SubmissionKey;
                        target = LoadTarget.NativeContinue(query.MetadataAssetId, query.CandidateVersion);
                    }
                }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_ARGUMENT"); }
                return WriteAcceptance(key, operations.BeginScheduledOperation(new SubmissionKey(key.WriteContextId, key.RequestId), target, subject));
            }
            bool isSimulation = capabilityId == "simulation.speed.set" || capabilityId == "simulation.advance";
            if (capabilityId == "saves.create" || capabilityId == "saves.reopen" || capabilityId == "saves.autosave.set" ||
                capabilityId == "saves.overwrite" || isSimulation)
            {
                if (operations == null || !enableSaves)
                    throw new OperationRejectedException(isSimulation ? "SIMULATION_UNAVAILABLE" : "SAVE_UNAVAILABLE");
                OperationSubmissionKey key;
                OperationTarget target;
                TaskSaveBinding? taskSave = null;
                bool allowPruning = false;
                try
                {
                    if (capabilityId == "simulation.speed.set")
                    {
                        var query = ContractCodec.DecodeSimulationSpeedQuery(arguments);
                        key = query.SubmissionKey;
                        target = new SimulationSpeedTarget(checked((int)query.Speed));
                    }
                    else if (capabilityId == "simulation.advance")
                    {
                        var query = ContractCodec.DecodeSimulationAdvanceQuery(arguments);
                        key = query.SubmissionKey;
                        target = new SimulationAdvanceTarget(checked((int)query.Speed), checked((int)query.MaximumFrames),
                            checked((int)query.MaximumMilliseconds));
                    }
                    else if (capabilityId == "saves.create")
                    {
                        var query = ContractCodec.DecodeSaveCreateQueryV3(arguments);
                        key = query.SubmissionKey;
                        target = new LocalSaveTarget(query.Name, query.MaximumBytes, query.CapturePreview.HasValue && query.CapturePreview.Value);
                        if (query.Task.HasValue)
                            taskSave = new TaskSaveBinding(query.Task.Value.TaskId, query.Task.Value.GoalRevision, query.Task.Value.ControlVersion);
                    }
                    else if (capabilityId == "saves.overwrite")
                    {
                        var query = ContractCodec.DecodeSaveOverwriteQueryV2(arguments);
                        key = query.SubmissionKey;
                        target = new LocalSaveTarget(query.Name, query.MaximumBytes, query.CapturePreview.HasValue && query.CapturePreview.Value,
                            new LocalSaveVersion(query.MetadataAssetId, query.Fingerprint.Bytes, query.Fingerprint.Sha256));
                        if (query.Task.HasValue)
                            taskSave = new TaskSaveBinding(query.Task.Value.TaskId, query.Task.Value.GoalRevision, query.Task.Value.ControlVersion);
                    }
                    else if (capabilityId == "saves.reopen")
                    {
                        var query = ContractCodec.DecodeSaveReopenQueryV5(arguments);
                        key = query.SubmissionKey;
                        if (query.ReferenceCandidateVersion.HasValue)
                        {
                            if (query.Fingerprint != null || query.CloudStorage.HasValue || query.CloudCandidateVersion.HasValue)
                                throw new ArgumentException("Reference selection takes only its native candidate version.");
                            target = LoadTarget.SelectedReferenceSave(query.MetadataAssetId, query.ReferenceCandidateVersion.Value);
                        }
                        else if (query.CloudStorage.HasValue)
                        {
                            if (query.Fingerprint != null) throw new ArgumentException("Cloud selection takes the native storage provider.");
                            target = LoadTarget.SelectedCloudSave(query.MetadataAssetId, query.CloudStorage.Value,
                                query.CloudCandidateVersion.HasValue ? query.CloudCandidateVersion.Value : null);
                        }
                        else
                        {
                            if (query.CloudCandidateVersion.HasValue) throw new ArgumentException("A cloud version needs the native storage provider.");
                            target = query.Fingerprint == null ? LoadTarget.SelectedLocalSave(query.MetadataAssetId) :
                                LoadTarget.ExactLocalSave(query.MetadataAssetId, query.Fingerprint.Sha256, query.Fingerprint.Bytes);
                        }
                    }
                    else
                    {
                        var query = ContractCodec.DecodeAutosaveSettingsQuery(arguments);
                        key = query.SubmissionKey;
                        target = AutosaveHistoryRecordSnapshot.ReadTarget(query.Expected, query.Desired);
                        allowPruning = query.AllowPruning.HasValue && query.AllowPruning.Value;
                    }
                }
                catch (ArgumentException) { throw new OperationRejectedException("INVALID_ARGUMENT"); }
                var submission = new SubmissionKey(key.WriteContextId, key.RequestId);
                var receipt = target is LocalSaveTarget save ? operations.BeginScheduledSave(submission, save, taskSave, subject) :
                    operations.BeginScheduledOperation(submission, target, subject, allowPruning: allowPruning);
                return WriteAcceptance(key, receipt);
            }
            if (operations == null) throw new OperationRejectedException("TASKS_UNAVAILABLE");
            if (capabilityId == "tasks.context.issue")
            {
                var query = ContractCodec.DecodeTaskWriteContextQuery(arguments);
                if (!long.TryParse(query.Generation, NumberStyles.None, CultureInfo.InvariantCulture, out long generation) ||
                    generation.ToString(CultureInfo.InvariantCulture) != query.Generation)
                    throw new OperationRejectedException("INVALID_ARGUMENT");
                string id = operations.IssueTaskWriteContext(subject, query.InstanceId, generation);
                return ContractCodec.EncodeTaskWriteContext(new TaskWriteContext { WriteContextId = id,
                    InstanceId = query.InstanceId, Generation = query.Generation });
            }
            if (capabilityId == "tasks.create")
            {
                var create = ContractCodec.DecodeTaskCreateQuery(arguments);
                var key = new SubmissionKey(create.SubmissionKey.WriteContextId, create.SubmissionKey.RequestId);
                return TaskSubmissionQueryService.CreationResult(operations.BeginCreateTask(key, ReadStatedGoal(create.Goal), subject));
            }
            if (capabilityId == "tasks.goal.revise")
            {
                var revise = ContractCodec.DecodeTaskGoalReviseQuery(arguments);
                var key = new SubmissionKey(revise.SubmissionKey.WriteContextId, revise.SubmissionKey.RequestId);
                var accepted = operations.BeginReviseTaskGoal(key, revise.TaskId, revise.ExpectedGoalRevision,
                    revise.ExpectedControlVersion, ReadStatedGoal(revise.Goal), subject);
                return TaskSubmissionQueryService.RevisionResult(accepted, context.Read().InstanceId);
            }
            throw new OperationRejectedException("UNSUPPORTED_CAPABILITY");
        }

        private static TaskStatedGoal ReadStatedGoal(TaskStatedIntent value)
        {
            try { return new TaskStatedGoal(value.Title, value.RequestText, value.ConstraintsText, value.AcceptanceText); }
            catch (ArgumentException) { throw new OperationRejectedException("INVALID_ARGUMENT"); }
        }

        private static long RequireLoadedGeneration(string value)
        {
            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long generation) ||
                generation <= 0 || generation.ToString(CultureInfo.InvariantCulture) != value)
                throw new OperationRejectedException("INVALID_ARGUMENT");
            return generation;
        }

        private static JToken WriteAcceptance(OperationSubmissionKey key, OperationLookupSnapshot receipt) =>
            ContractCodec.EncodeSaveCreateResult(new SaveCreateResult { SubmissionKey = key, OperationId = receipt.OperationId!,
                Acceptance = receipt.Durability == "unavailable" ? "unavailable" : receipt.Kind == "pending" ? "pending" : "confirmed" });

        public void ValidateTaskStop(TaskStopSelector selector, GrantSnapshot subject)
        {
            if (operations == null) throw new OperationRejectedException("TASKS_UNAVAILABLE");
            operations.ValidateTaskStop(selector.TaskId, selector.ExpectedControlVersion, subject);
        }
        public TaskDecisionLookupSnapshot BeginTaskStop(TaskStopSelector selector, GrantSnapshot subject)
        {
            if (operations == null) throw new OperationRejectedException("TASKS_UNAVAILABLE");
            return operations.BeginStopTask(selector.TaskId, selector.ExpectedControlVersion, subject);
        }
        public JToken RefreshTaskStop(TaskStopSelector selector, SubmissionKey key, GrantSnapshot subject)
        {
            if (operations == null) return TaskStopQueryService.CompactUnavailable(selector, "TASKS_UNAVAILABLE");
            return TaskStopQueryService.Compact(selector, operations.RefreshTaskStopReceipt(key, subject));
        }
        private static CapabilityFailure Failure(OperationRejectedException error) => new CapabilityFailure(error.Code, "当前请求不可用或授权已失效。");
    }
}
