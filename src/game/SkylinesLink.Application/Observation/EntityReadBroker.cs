using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Observation
{
    public enum EntityReadKind
    {
        Edge, Node, Lane, BuildingInfrastructure, Workplace, NetworkAsset, NetworkEdgeSearch,
        BuildingUpgrades, BuildingUpgradePreflight, RoadZoningPreflight, BuildingServiceStatus, BuildingServiceDistricts,
        BuildingGarbageTransfers, BuildingSearch, DistrictList, CityDemographics, CityPolicies, EconomyBudget, EconomyLoan, RoadParking, FacilityParking, EconomyServices, EconomyTaxes, UtilityOverview, UtilityEdge, UtilityFacility, UtilityOutside,
        IndustryResources, IndustryCompany, IndustrySupply,
        TransportLineList, TransportLineWaypoints, TransportLineSegments, TransportSegmentPath, TransportStopLines, TransportStops, TransportLineModes,
        TransportLineVehicles, TransportLineVehicleOptions, TransportLineSettings, TransportTaxiStands, TransportRoutePreflight, PlacementAssetResolve, TransportOutside
    }

    public readonly struct EntitySearchBounds
    {
        public EntitySearchBounds((double X, double Y, double Z) min, (double X, double Y, double Z) max)
        { Min = min; Max = max; }

        public (double X, double Y, double Z) Min { get; }
        public (double X, double Y, double Z) Max { get; }
        public bool IsValid => (float)Max.X > (float)Min.X && (float)Max.Z > (float)Min.Z && Max.Y >= Min.Y &&
            Max.X - Min.X <= 1024 && Max.Z - Min.Z <= 1024;
    }

    public readonly struct EntityReadQuery
    {
        internal EntityReadQuery(NetworkEdgeQueryV2 query)
            : this(EntityReadKind.Edge, query.Scope.InstanceId, query.Scope.Generation, query.Edge.Index, query.Edge.Version,
                null, Offset(query.LaneOffset), zoneBlockOffset: Offset(query.ZoneBlockOffset)) { }

        internal EntityReadQuery(RoadZoningPreflightQuery query)
            : this(EntityReadKind.RoadZoningPreflight, query.Scope.InstanceId, query.Scope.Generation, query.Edge.Index, query.Edge.Version,
                null, null, zoningSides: query.EnabledSides) { }

        internal EntityReadQuery(NetworkNodeQuery query)
            : this(EntityReadKind.Node, query.Scope.InstanceId, query.Scope.Generation, query.Node.Index, query.Node.Version,
                Offset(query.EdgeOffset), Offset(query.LaneOffset)) { }

        internal EntityReadQuery(NetworkLaneQuery query)
            : this(EntityReadKind.Lane, query.Scope.InstanceId, query.Scope.Generation, query.Lane.Index, query.Lane.Version,
                null, null) { }
        internal EntityReadQuery(BuildingInfrastructureQuery query)
            : this(EntityReadKind.BuildingInfrastructure, query.Scope.InstanceId, query.Scope.Generation, query.Building.Index,
                query.Building.Version, null, null) { }
        internal EntityReadQuery(BuildingServiceStatusQueryV2 query)
            : this(EntityReadKind.BuildingServiceStatus, query.Scope.InstanceId, query.Scope.Generation, query.Building.Index,
                query.Building.Version, null, null, includeStorage: query.IncludeStorage,
                includeOccupancy: query.IncludeOccupancy.HasValue && query.IncludeOccupancy.Value) { }
        internal EntityReadQuery(BuildingServiceDistrictsQuery query)
            : this(EntityReadKind.BuildingServiceDistricts, query.Scope.InstanceId, query.Scope.Generation, query.Building.Index,
                query.Building.Version, null, null, checked((int)query.Offset), districtType: query.DistrictType) { }
        internal EntityReadQuery(DistrictListQuery query)
            : this(EntityReadKind.DistrictList, query.Scope.InstanceId, query.Scope.Generation, 0, 0,
                null, null, checked((int)query.Offset), districtType: query.DistrictType) { }
        internal EntityReadQuery(TransportLineListQuery query)
            : this(EntityReadKind.TransportLineList, query.Scope.InstanceId, query.Scope.Generation, 0, 0,
                null, null, checked((int)query.LineOffset)) { }
        internal EntityReadQuery(TransportLineWaypointsQuery query)
            : this(EntityReadKind.TransportLineWaypoints, query.Scope.InstanceId, query.Scope.Generation, query.Line.Index, query.Line.Version,
                null, null, checked((int)query.WaypointOffset)) { }
        internal EntityReadQuery(TransportLineSegmentsQuery query)
            : this(EntityReadKind.TransportLineSegments, query.Scope.InstanceId, query.Scope.Generation, query.Line.Index, query.Line.Version,
                null, null, checked((int)query.SegmentOffset)) { }
        internal EntityReadQuery(TransportSegmentPathQuery query)
            : this(EntityReadKind.TransportSegmentPath, query.Scope.InstanceId, query.Scope.Generation, query.Segment.Index, query.Segment.Version,
                null, null, checked((int)(query.Page?.Offset ?? 0)), pageRevision: query.Page?.PathRevision) { }
        internal EntityReadQuery(TransportStopLinesQuery query)
            : this(EntityReadKind.TransportStopLines, query.Scope.InstanceId, query.Scope.Generation, query.Stop.Index, query.Stop.Version,
                null, null, checked((int)query.RouteOffset)) { }
        internal EntityReadQuery(TransportLineModesQueryV2 query)
            : this(EntityReadKind.TransportLineModes, query.Scope.InstanceId, query.Scope.Generation, 0, 0,
                null, null, checked((int)query.ModeOffset), lineAssetOffset: Offset(query.LineAssetOffset) ?? 0) { }
        internal EntityReadQuery(TransportLineVehiclesQuery query)
            : this(EntityReadKind.TransportLineVehicles, query.Scope.InstanceId, query.Scope.Generation, query.Line.Index, query.Line.Version,
                null, null, checked((int)query.VehicleOffset), transportView: query.View) { }
        internal EntityReadQuery(TransportLineVehicleOptionsQuery query)
            : this(EntityReadKind.TransportLineVehicleOptions, query.Scope.InstanceId, query.Scope.Generation, query.Line.Index,
                query.Line.Version, null, null, checked((int)query.OptionOffset), transportView: query.Column) { }
        internal EntityReadQuery(TransportLineSettingsQueryV2 query)
            : this(EntityReadKind.TransportLineSettings, query.Scope.InstanceId, query.Scope.Generation, query.Line.Index, query.Line.Version,
                null, null, includeAllocation: query.IncludeAllocation.HasValue && query.IncludeAllocation.Value) { }
        internal EntityReadQuery(TransportRoutePreflightQuery query)
            : this(EntityReadKind.TransportRoutePreflight, query.Scope.InstanceId, query.Scope.Generation,
                query.LineAsset.Index, query.LineAsset.Version, null, null, transportView: query.Service)
        {
            RouteStops = query.Stops.ConvertAll(stop => (checked((int)stop.Index), checked((int)stop.Version))).AsReadOnly();
        }

        internal EntityReadQuery(TransportOutsideQuery query)
            : this(EntityReadKind.TransportOutside, query.Scope.InstanceId, query.Scope.Generation, 0, 0,
                null, null, checked((int)query.Offset)) { }

        internal EntityReadQuery(TransportStopsQuery query)
            : this(EntityReadKind.TransportStops, query.Scope.InstanceId, query.Scope.Generation, 0, 0,
                null, null, checked((int)query.StopOffset)) { }
        internal EntityReadQuery(TransportTaxiStandsQuery query)
            : this(EntityReadKind.TransportTaxiStands, query.Scope.InstanceId, query.Scope.Generation, 0, 0,
                null, null, checked((int)query.StandOffset)) { }
        internal EntityReadQuery(CityScopeQuery query)
            : this(EntityReadKind.CityDemographics, query.Scope.InstanceId, query.Scope.Generation, 0, 0, null, null) { }
        internal EntityReadQuery(CityPoliciesQueryV2 query)
            : this(EntityReadKind.CityPolicies, query.Scope.InstanceId, query.Scope.Generation,
                query.District.HasValue ? query.District.Value.Index : 0, query.District.HasValue ? query.District.Value.Version : 0,
                null, null, checked((int)query.Offset)) { }

        internal EntityReadQuery(EconomyParkingQuery query)
            : this(query.ParkingTarget.Kind == "road" ? EntityReadKind.RoadParking : EntityReadKind.FacilityParking,
                query.Scope.InstanceId, query.Scope.Generation, query.ParkingTarget.Index, query.ParkingTarget.Version, null, null) { }

        internal EntityReadQuery(EconomyServicesQuery query)
            : this(EntityReadKind.EconomyServices, query.Scope.InstanceId, query.Scope.Generation,
                query.ServicePrefab.HasValue ? query.ServicePrefab.Value.Index : 0,
                query.ServicePrefab.HasValue ? query.ServicePrefab.Value.Version : 0, null, null) { }

        internal EntityReadQuery(EconomyLoanQuery query)
            : this(EntityReadKind.EconomyLoan, query.Scope.InstanceId, query.Scope.Generation, 0, 0, null, null)
        { TargetPrincipal = Offset(query.TargetPrincipal); }

        internal EntityReadQuery(EntityReadKind kind, EconomyQuery query)
            : this(kind, query.Scope.InstanceId, query.Scope.Generation, 0, 0, null, null) { }

        internal EntityReadQuery(UtilityOverviewQuery query)
            : this(EntityReadKind.UtilityOverview, query.Scope.InstanceId, query.Scope.Generation, 0, 0, null, null) { }
        internal EntityReadQuery(IndustryResourceQuery query)
            : this(EntityReadKind.IndustryResources, query.Scope.InstanceId, query.Scope.Generation, 0, 0, null, null,
                resourceName: query.ResourceName) { }
        internal EntityReadQuery(IndustryCompanyQuery query)
            : this(EntityReadKind.IndustryCompany, query.Scope.InstanceId, query.Scope.Generation, query.Building.Index,
                query.Building.Version, null, null, relatedEntity: (checked((int)query.Company.Index), checked((int)query.Company.Version))) { }
        internal EntityReadQuery(IndustrySupplyQuery query)
            : this(EntityReadKind.IndustrySupply, query.Scope.InstanceId, query.Scope.Generation, query.Building.Index,
                query.Building.Version, null, null, checked((int)query.Offset), (checked((int)query.Company.Index), checked((int)query.Company.Version))) { }
        internal EntityReadQuery(UtilityEdgeQuery query)
            : this(EntityReadKind.UtilityEdge, query.Scope.InstanceId, query.Scope.Generation, query.Edge.Index,
                query.Edge.Version, null, null, utilityService: query.Service) { }
        internal EntityReadQuery(UtilityFacilityQuery query)
            : this(EntityReadKind.UtilityFacility, query.Scope.InstanceId, query.Scope.Generation, query.Facility.Index,
                query.Facility.Version, null, null) { }
        internal EntityReadQuery(UtilityOutsideQuery query)
            : this(EntityReadKind.UtilityOutside, query.Scope.InstanceId, query.Scope.Generation, 0, 0, null, null,
                checked((int)(query.AfterNodeIndex ?? 0)), utilityService: query.OutsideNetwork) { }
        internal EntityReadQuery(BuildingGarbageTransfersQuery query)
            : this(EntityReadKind.BuildingGarbageTransfers, query.Scope.InstanceId, query.Scope.Generation, query.Building.Index,
                query.Building.Version, null, null, checked((int)query.Offset), visitingVehicles: query.Fleet == "visiting") { }
        internal EntityReadQuery(BuildingUpgradesQuery query)
            : this(EntityReadKind.BuildingUpgrades, query.Scope.InstanceId, query.Scope.Generation, query.Building.Index,
                query.Building.Version, null, null, checked((int)query.Offset)) { }
        internal EntityReadQuery(BuildingUpgradePreflightQuery query)
            : this(EntityReadKind.BuildingUpgradePreflight, query.Scope.InstanceId, query.Scope.Generation, query.Building.Index,
                query.Building.Version, null, null, checked((int)query.Slot),
                (checked((int)query.Upgrade.Index), checked((int)query.Upgrade.Version)), query.Upgrade.NativeId) { }
        internal EntityReadQuery(WorkplaceQuery query)
            : this(EntityReadKind.Workplace, query.Scope.InstanceId, query.Scope.Generation, query.Building.Index,
                query.Building.Version, null, null, checked((int)query.Offset),
                query.Employer is { } employer ? (checked((int)employer.Index), checked((int)employer.Version)) : ((int, int)?)null) { }
        internal EntityReadQuery(NetworkAssetQuery query)
            : this(EntityReadKind.NetworkAsset, query.Scope.InstanceId, query.Scope.Generation, query.Asset.Index,
                query.Asset.Version, null, null, nativeAssetId: query.Asset.NativeId) { }
        internal EntityReadQuery(PlacementAssetResolveQuery query)
            : this(EntityReadKind.PlacementAssetResolve, query.Scope.InstanceId, query.Scope.Generation, 0,
                0, null, null, nativeAssetId: query.NativeId) { }
        public EntityReadQuery(NetworkEdgeSearchQuery query)
            : this(EntityReadKind.NetworkEdgeSearch, query.Scope.InstanceId, query.Scope.Generation, 0, 0,
                null, null, bounds: new EntitySearchBounds((query.Bounds.Min.X, query.Bounds.Min.Y, query.Bounds.Min.Z),
                    (query.Bounds.Max.X, query.Bounds.Max.Y, query.Bounds.Max.Z))) { }
        public EntityReadQuery(BuildingSearchQueryV2 query)
            : this(EntityReadKind.BuildingSearch, query.Scope.InstanceId, query.Scope.Generation, 0, 0,
                null, null, bounds: new EntitySearchBounds((query.Bounds.Min.X, query.Bounds.Min.Y, query.Bounds.Min.Z),
                    (query.Bounds.Max.X, query.Bounds.Max.Y, query.Bounds.Max.Z)), buildingType: query.BuildingType) { }

        private EntityReadQuery(EntityReadKind kind, string instanceId, string generation, long index, long version,
            int? edgeOffset, int? laneOffset, int pageOffset = 0, (int Index, int Version)? relatedEntity = null, string? nativeAssetId = null,
            EntitySearchBounds? bounds = null, int? zoneBlockOffset = null, string? zoningSides = null,
            bool includeStorage = false, bool visitingVehicles = false, string? buildingType = null, string? districtType = null,
            bool includeOccupancy = false, string? utilityService = null, string? resourceName = null, string? transportView = null,
            int lineAssetOffset = 0, bool includeAllocation = false, string? pageRevision = null)
        {
            Kind = kind; InstanceId = instanceId; Generation = generation;
            Index = checked((int)index); Version = checked((int)version); EdgeOffset = edgeOffset; LaneOffset = laneOffset;
            PageOffset = pageOffset; PageRevision = pageRevision; RelatedEntity = relatedEntity; NativeAssetId = nativeAssetId; Bounds = bounds;
            ZoneBlockOffset = zoneBlockOffset;
            ZoningSides = zoningSides;
            IncludeStorage = includeStorage;
            IncludeOccupancy = includeOccupancy;
            VisitingVehicles = visitingVehicles;
            BuildingType = buildingType;
            DistrictType = districtType;
            UtilityService = utilityService;
            ResourceName = resourceName;
            TransportView = transportView;
            LineAssetOffset = lineAssetOffset;
            IncludeAllocation = includeAllocation;
            RouteStops = null;
            TargetPrincipal = null;
        }

        public EntityReadKind Kind { get; }
        public string InstanceId { get; }
        public string Generation { get; }
        public int Index { get; }
        public int Version { get; }
        public int? EdgeOffset { get; }
        public int? LaneOffset { get; }
        public int? ZoneBlockOffset { get; }
        public string? ZoningSides { get; }
        public bool IncludeStorage { get; }
        public bool IncludeOccupancy { get; }
        public bool VisitingVehicles { get; }
        public int PageOffset { get; }
        public string? PageRevision { get; }
        public (int Index, int Version)? RelatedEntity { get; }
        public string? NativeAssetId { get; }
        public EntitySearchBounds? Bounds { get; }
        public string? BuildingType { get; }
        public string? DistrictType { get; }
        public string? UtilityService { get; }
        public string? ResourceName { get; }
        public string? TransportView { get; }
        public int LineAssetOffset { get; }
        public int? TargetPrincipal { get; }
        public bool ParkingOnRoad => Kind == EntityReadKind.RoadParking;
        public bool IncludeAllocation { get; }
        public IReadOnlyList<(int Index, int Version)>? RouteStops { get; }

        public bool MatchesScope(WorldContextSnapshot scope) =>
            InstanceId == scope.InstanceId && Generation == scope.Generation.ToString(CultureInfo.InvariantCulture);

        internal bool MatchesReference(string instanceId, string generation, long index, long version) =>
            InstanceId == instanceId && Generation == generation && Index == index && Version == version;

        private static int? Offset(Optional<long> value) => value.HasValue ? checked((int)value.Value) : (int?)null;
    }

    public sealed class EntityReadCapture
    {
        public EntityReadCapture(WorldContextSnapshot scope, NetworkEdgeResultV4 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, RoadZoningPreflightResultV4 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, NetworkNodeResultV3 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, NetworkLaneResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, BuildingInfrastructureResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, BuildingServiceStatusResultV3 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, BuildingServiceDistrictsResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, DistrictListResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportLineListResultV2 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportLineWaypointsResultV2 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportLineSegmentsResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportSegmentPathResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportStopLinesResultV3 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportLineModesResultV2 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportLineVehiclesResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportLineVehicleOptionsResultV3 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportLineSettingsResultV2 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportRoutePreflightResultV3 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportOutsideResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportStopsResultV2 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, TransportTaxiStandsResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, PlacementAssetResolveResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, BuildingGarbageTransfersResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, BuildingUpgradesResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, BuildingUpgradePreflightResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, WorkplaceResultV2 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, NetworkAssetResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, NetworkEdgeSearchResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, BuildingSearchResultV2 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, EconomyBudgetResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, EconomyLoanResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, EconomyParkingResultV2 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, CityDemographicsResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, CityPoliciesResultV2 result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, EconomyServicesResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, EconomyTaxesResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, UtilityOverviewResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, UtilityEdgeResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, UtilityFacilityResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, UtilityOutsideResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, IndustryResourceResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, IndustryCompanyResult result) : this(scope, (object)result) { }
        public EntityReadCapture(WorldContextSnapshot scope, IndustrySupplyResult result) : this(scope, (object)result) { }
        private EntityReadCapture(WorldContextSnapshot scope, object result)
        { Scope = scope; Result = result ?? throw new ArgumentNullException(nameof(result)); }

        internal WorldContextSnapshot Scope { get; }
        internal object Result { get; }
    }

    public sealed class EntityReadBroker : ScopedReadBroker<EntityReadQuery, EntityReadCapture>
    {
        public const int WindowSize = 16;
        public EntityReadBroker(WorldContextTracker context) : base(context, null) { }

        public ReadLease Capture(NetworkEdgeQueryV2 query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(RoadZoningPreflightQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(NetworkNodeQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(NetworkLaneQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(BuildingInfrastructureQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(BuildingServiceStatusQueryV2 query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(BuildingServiceDistrictsQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(DistrictListQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportLineListQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportLineWaypointsQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportLineSegmentsQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportSegmentPathQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportStopLinesQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportLineModesQueryV2 query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportLineVehiclesQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportLineVehicleOptionsQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportLineSettingsQueryV2 query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportRoutePreflightQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportOutsideQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportStopsQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(TransportTaxiStandsQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(PlacementAssetResolveQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(BuildingGarbageTransfersQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(BuildingUpgradesQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(BuildingUpgradePreflightQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(WorkplaceQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(NetworkAssetQuery query) => Request(new EntityReadQuery(query));
        public ReadLease CaptureBudget(EconomyQuery query) => Request(new EntityReadQuery(EntityReadKind.EconomyBudget, query));
        public ReadLease Capture(EconomyLoanQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(EconomyParkingQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(CityScopeQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(CityPoliciesQueryV2 query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(EconomyServicesQuery query) => Request(new EntityReadQuery(query));
        public ReadLease CaptureTaxes(EconomyQuery query) => Request(new EntityReadQuery(EntityReadKind.EconomyTaxes, query));
        public ReadLease Capture(UtilityOverviewQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(UtilityEdgeQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(UtilityFacilityQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(UtilityOutsideQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(IndustryResourceQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(IndustryCompanyQuery query) => Request(new EntityReadQuery(query));
        public ReadLease Capture(IndustrySupplyQuery query) => Request(new EntityReadQuery(query));
        public ReadLease CaptureSearch(EntityReadQuery query) => Request(query);

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeNetworkEdgeResultV4(
            new NetworkEdgeResultV4Unavailable { Kind = "unavailable", Reason = reason });

        private protected override bool SameQuery(EntityReadQuery current, EntityReadQuery requested) =>
            current.Kind == requested.Kind &&
            current.MatchesReference(requested.InstanceId, requested.Generation, requested.Index, requested.Version) &&
            current.EdgeOffset == requested.EdgeOffset && current.LaneOffset == requested.LaneOffset && current.ZoneBlockOffset == requested.ZoneBlockOffset &&
            current.PageOffset == requested.PageOffset && current.PageRevision == requested.PageRevision && current.RelatedEntity == requested.RelatedEntity &&
            current.NativeAssetId == requested.NativeAssetId && current.ZoningSides == requested.ZoningSides &&
            current.IncludeStorage == requested.IncludeStorage && current.IncludeOccupancy == requested.IncludeOccupancy &&
            current.VisitingVehicles == requested.VisitingVehicles &&
            current.BuildingType == requested.BuildingType && current.DistrictType == requested.DistrictType &&
            current.UtilityService == requested.UtilityService && current.ResourceName == requested.ResourceName &&
            current.TransportView == requested.TransportView && current.LineAssetOffset == requested.LineAssetOffset &&
            current.IncludeAllocation == requested.IncludeAllocation &&
            (current.RouteStops == null ? requested.RouteStops == null
                : requested.RouteStops != null && current.RouteStops.SequenceEqual(requested.RouteStops)) &&
            current.Bounds?.Min == requested.Bounds?.Min && current.Bounds?.Max == requested.Bounds?.Max;

        private static bool MatchesRouteStops(IReadOnlyList<(int Index, int Version)> requested,
            IReadOnlyList<TransportRoutePreflightResultV3TransportRoutePreflightStopsItem> observed)
        {
            if (requested.Count != observed.Count) return false;
            for (int i = 0; i < observed.Count; i++)
            {
                var row = observed[i];
                if (row.Slot != i || row.Stop.Index != requested[i].Index || row.Stop.Version != requested[i].Version) return false;
            }
            return true;
        }

        private protected override bool MatchesCapture(EntityReadQuery query, EntityReadCapture capture) =>
            query.MatchesScope(capture.Scope) && (capture.Result switch
            {
                NetworkEdgeResultV4Unavailable _ => query.Kind == EntityReadKind.Edge,
                RoadZoningPreflightResultV4Unavailable _ => query.Kind == EntityReadKind.RoadZoningPreflight,
                NetworkNodeResultV3Unavailable _ => query.Kind == EntityReadKind.Node,
                NetworkLaneResultUnavailable _ => query.Kind == EntityReadKind.Lane,
                BuildingInfrastructureResultUnavailable _ => query.Kind == EntityReadKind.BuildingInfrastructure,
                BuildingServiceStatusResultV3Unavailable _ => query.Kind == EntityReadKind.BuildingServiceStatus,
                BuildingServiceDistrictsResultUnavailable _ => query.Kind == EntityReadKind.BuildingServiceDistricts,
                DistrictListResultUnavailable _ => query.Kind == EntityReadKind.DistrictList,
                TransportLineListResultV2Unavailable _ => query.Kind == EntityReadKind.TransportLineList,
                TransportLineWaypointsResultV2Unavailable _ => query.Kind == EntityReadKind.TransportLineWaypoints,
                TransportLineSegmentsResultUnavailable _ => query.Kind == EntityReadKind.TransportLineSegments,
                TransportSegmentPathResultUnavailable _ => query.Kind == EntityReadKind.TransportSegmentPath,
                TransportStopLinesResultV3Unavailable _ => query.Kind == EntityReadKind.TransportStopLines,
                TransportLineModesResultV2Unavailable _ => query.Kind == EntityReadKind.TransportLineModes,
                TransportLineVehiclesResultUnavailable _ => query.Kind == EntityReadKind.TransportLineVehicles,
                TransportLineVehicleOptionsResultV3Unavailable _ => query.Kind == EntityReadKind.TransportLineVehicleOptions,
                TransportLineSettingsResultV2Unavailable _ => query.Kind == EntityReadKind.TransportLineSettings,
                TransportRoutePreflightResultV3Unavailable _ => query.Kind == EntityReadKind.TransportRoutePreflight,
                TransportOutsideResultUnavailable _ => query.Kind == EntityReadKind.TransportOutside,
                TransportStopsResultV2Unavailable _ => query.Kind == EntityReadKind.TransportStops,
                TransportTaxiStandsResultUnavailable _ => query.Kind == EntityReadKind.TransportTaxiStands,
                PlacementAssetResolveResultUnavailable _ => query.Kind == EntityReadKind.PlacementAssetResolve,
                BuildingGarbageTransfersResultUnavailable _ => query.Kind == EntityReadKind.BuildingGarbageTransfers,
                BuildingUpgradesResultUnavailable _ => query.Kind == EntityReadKind.BuildingUpgrades,
                BuildingUpgradePreflightResultUnavailable _ => query.Kind == EntityReadKind.BuildingUpgradePreflight,
                WorkplaceResultV2Unavailable _ => query.Kind == EntityReadKind.Workplace,
                NetworkAssetResultUnavailable _ => query.Kind == EntityReadKind.NetworkAsset,
                NetworkEdgeSearchResultUnavailable _ => query.Kind == EntityReadKind.NetworkEdgeSearch,
                BuildingSearchResultV2Unavailable _ => query.Kind == EntityReadKind.BuildingSearch,
                EconomyBudgetResultUnavailable _ => query.Kind == EntityReadKind.EconomyBudget,
                EconomyLoanResultUnavailable _ => query.Kind == EntityReadKind.EconomyLoan,
                EconomyParkingResultV2Unavailable _ => query.Kind is EntityReadKind.RoadParking or EntityReadKind.FacilityParking,
                CityDemographicsResultUnavailable _ => query.Kind == EntityReadKind.CityDemographics,
                CityPoliciesResultV2Unavailable _ => query.Kind == EntityReadKind.CityPolicies,
                EconomyServicesResultUnavailable _ => query.Kind == EntityReadKind.EconomyServices,
                EconomyTaxesResultUnavailable _ => query.Kind == EntityReadKind.EconomyTaxes,
                UtilityOverviewResultUnavailable _ => query.Kind == EntityReadKind.UtilityOverview,
                UtilityEdgeResultUnavailable _ => query.Kind == EntityReadKind.UtilityEdge,
                UtilityFacilityResultUnavailable _ => query.Kind == EntityReadKind.UtilityFacility,
                UtilityOutsideResultUnavailable _ => query.Kind == EntityReadKind.UtilityOutside,
                IndustryResourceResultUnavailable _ => query.Kind == EntityReadKind.IndustryResources,
                IndustryCompanyResultUnavailable _ => query.Kind == EntityReadKind.IndustryCompany,
                IndustrySupplyResultUnavailable _ => query.Kind == EntityReadKind.IndustrySupply,
                NetworkEdgeResultV4Edge edge => query.Kind == EntityReadKind.Edge &&
                    query.MatchesReference(edge.Scope.InstanceId, edge.Scope.Generation, edge.Edge.Index, edge.Edge.Version) &&
                    (edge.LaneWindow == null || edge.LaneWindow.Offset == query.LaneOffset) &&
                    edge.ZoneBlockWindow?.Offset == query.ZoneBlockOffset,
                RoadZoningPreflightResultV4ZoningPreflight zoning => query.Kind == EntityReadKind.RoadZoningPreflight &&
                    zoning.RequestedEnabledSides == query.ZoningSides && query.MatchesReference(zoning.Scope.InstanceId,
                        zoning.Scope.Generation, zoning.Edge.Index, zoning.Edge.Version),
                NetworkNodeResultV3Node node => query.Kind == EntityReadKind.Node &&
                    query.MatchesReference(node.Scope.InstanceId, node.Scope.Generation, node.Node.Index, node.Node.Version) &&
                    (node.EdgeWindow == null || node.EdgeWindow.Offset == query.EdgeOffset) &&
                    (node.LaneWindow == null || node.LaneWindow.Offset == query.LaneOffset),
                NetworkLaneResultLane lane => query.Kind == EntityReadKind.Lane &&
                    query.MatchesReference(lane.Scope.InstanceId, lane.Scope.Generation, lane.Lane.Index, lane.Lane.Version),
                BuildingInfrastructureResultInfrastructure infrastructure => query.Kind == EntityReadKind.BuildingInfrastructure &&
                    query.MatchesReference(infrastructure.Scope.InstanceId, infrastructure.Scope.Generation,
                        infrastructure.Building.Index, infrastructure.Building.Version),
                BuildingServiceStatusResultV3ServiceStatus service => query.Kind == EntityReadKind.BuildingServiceStatus &&
                    (query.IncludeStorage || service.Storage.Count == 0) && query.IncludeOccupancy == service.Occupancy.HasValue &&
                    query.MatchesReference(service.Scope.InstanceId,
                        service.Scope.Generation, service.Building.Index, service.Building.Version),
                BuildingServiceDistrictsResultServiceDistricts districts => query.Kind == EntityReadKind.BuildingServiceDistricts &&
                    districts.Offset == query.PageOffset && districts.DistrictType == query.DistrictType &&
                    query.MatchesReference(districts.Scope.InstanceId, districts.Scope.Generation,
                        districts.Building.Index, districts.Building.Version),
                DistrictListResultDistricts districts => query.Kind == EntityReadKind.DistrictList &&
                    districts.Offset == query.PageOffset && districts.DistrictType == query.DistrictType &&
                    districts.Scope.InstanceId == query.InstanceId && districts.Scope.Generation == query.Generation,
                TransportLineListResultV2TransportLines lines => query.Kind == EntityReadKind.TransportLineList &&
                    lines.Offset == query.PageOffset &&
                    lines.Scope.InstanceId == query.InstanceId && lines.Scope.Generation == query.Generation,
                TransportLineWaypointsResultV2TransportLineWaypoints waypoints => query.Kind == EntityReadKind.TransportLineWaypoints &&
                    waypoints.Offset == query.PageOffset && query.MatchesReference(waypoints.Scope.InstanceId, waypoints.Scope.Generation,
                        waypoints.Line.Index, waypoints.Line.Version),
                TransportLineSegmentsResultTransportLineSegments segments => query.Kind == EntityReadKind.TransportLineSegments &&
                    segments.Offset == query.PageOffset && query.MatchesReference(segments.Scope.InstanceId, segments.Scope.Generation,
                        segments.Line.Index, segments.Line.Version),
                TransportSegmentPathResultTransportSegmentPath path => query.Kind == EntityReadKind.TransportSegmentPath &&
                    path.Offset == query.PageOffset && (query.PageRevision == null || path.PathRevision == query.PageRevision) &&
                    query.MatchesReference(path.Scope.InstanceId, path.Scope.Generation,
                        path.Segment.Index, path.Segment.Version),
                TransportStopLinesResultV3TransportStopLines stop => query.Kind == EntityReadKind.TransportStopLines &&
                    stop.Offset == query.PageOffset && query.MatchesReference(stop.Scope.InstanceId, stop.Scope.Generation,
                        stop.Stop.Index, stop.Stop.Version),
                TransportLineModesResultV2TransportLineModes modes => query.Kind == EntityReadKind.TransportLineModes &&
                    modes.Offset == query.PageOffset && modes.LineAssetOffset == query.LineAssetOffset &&
                    modes.Scope.InstanceId == query.InstanceId && modes.Scope.Generation == query.Generation,
                TransportLineVehiclesResultTransportVehicleSelection selection => query.Kind == EntityReadKind.TransportLineVehicles &&
                    query.TransportView == "selection" && selection.Offset == query.PageOffset && query.MatchesReference(selection.Scope.InstanceId,
                        selection.Scope.Generation, selection.Line.Index, selection.Line.Version),
                TransportLineVehiclesResultTransportVehicles vehicles => query.Kind == EntityReadKind.TransportLineVehicles &&
                    query.TransportView is "registered" or "load" && vehicles.Offset == query.PageOffset &&
                    query.MatchesReference(vehicles.Scope.InstanceId, vehicles.Scope.Generation, vehicles.Line.Index, vehicles.Line.Version) &&
                    vehicles.Entries.TrueForAll(row => (row.Navigation != null) == (row.Vehicle != null) &&
                        row.Load.HasValue == (query.TransportView == "load" && row.Vehicle != null)),
                TransportLineVehicleOptionsResultV3TransportVehicleOptions options => query.Kind == EntityReadKind.TransportLineVehicleOptions &&
                    options.Column == query.TransportView && options.Offset == query.PageOffset && query.MatchesReference(options.Scope.InstanceId,
                        options.Scope.Generation, options.Line.Index, options.Line.Version),
                TransportLineSettingsResultV2TransportLineSettings settings => query.Kind == EntityReadKind.TransportLineSettings &&
                    query.IncludeAllocation == (settings.Allocation != null) && query.MatchesReference(settings.Scope.InstanceId, settings.Scope.Generation, settings.Line.Index, settings.Line.Version),
                TransportRoutePreflightResultV3TransportRoutePreflight route => query.Kind == EntityReadKind.TransportRoutePreflight &&
                    query.MatchesReference(route.Scope.InstanceId, route.Scope.Generation, route.LineAsset.Index, route.LineAsset.Version) &&
                    route.Service == query.TransportView && MatchesRouteStops(query.RouteStops!, route.Stops),
                TransportOutsideResultTransportOutside outside => query.Kind == EntityReadKind.TransportOutside &&
                    outside.Offset == query.PageOffset && outside.Scope.InstanceId == query.InstanceId && outside.Scope.Generation == query.Generation,
                TransportStopsResultV2TransportStops stops => query.Kind == EntityReadKind.TransportStops &&
                    stops.Offset == query.PageOffset && stops.Scope.InstanceId == query.InstanceId && stops.Scope.Generation == query.Generation,
                TransportTaxiStandsResultTaxiStands stands => query.Kind == EntityReadKind.TransportTaxiStands &&
                    stands.Offset == query.PageOffset && stands.Scope.InstanceId == query.InstanceId && stands.Scope.Generation == query.Generation,
                PlacementAssetResolveResultResolvedPlacementAsset placement => query.Kind == EntityReadKind.PlacementAssetResolve &&
                    placement.Scope.InstanceId == query.InstanceId && placement.Scope.Generation == query.Generation &&
                    placement.Asset.NativeId == query.NativeAssetId,
                BuildingGarbageTransfersResultGarbageTransfers fleet => query.Kind == EntityReadKind.BuildingGarbageTransfers &&
                    fleet.Offset == query.PageOffset && fleet.Fleet == (query.VisitingVehicles ? "visiting" : "owned") &&
                    query.MatchesReference(fleet.Scope.InstanceId, fleet.Scope.Generation, fleet.Building.Index, fleet.Building.Version),
                BuildingUpgradesResultUpgrades upgrades => query.Kind == EntityReadKind.BuildingUpgrades &&
                    query.PageOffset == upgrades.Offset && query.MatchesReference(upgrades.Scope.InstanceId,
                        upgrades.Scope.Generation, upgrades.Building.Index, upgrades.Building.Version),
                BuildingUpgradePreflightResultUpgradePreflight preflight => query.Kind == EntityReadKind.BuildingUpgradePreflight &&
                    query.PageOffset == preflight.Slot && query.NativeAssetId == preflight.Upgrade.NativeId &&
                    query.RelatedEntity is { } asset && asset.Index == preflight.Upgrade.Index && asset.Version == preflight.Upgrade.Version &&
                    query.MatchesReference(preflight.Scope.InstanceId, preflight.Scope.Generation, preflight.Building.Index, preflight.Building.Version),
                WorkplaceResultV2Workplaces employers => query.Kind == EntityReadKind.Workplace && query.RelatedEntity == null &&
                    query.PageOffset == employers.Offset && query.MatchesReference(employers.Scope.InstanceId,
                        employers.Scope.Generation, employers.Building.Index, employers.Building.Version),
                WorkplaceResultV2Workplace workplace => query.Kind == EntityReadKind.Workplace && query.RelatedEntity is { } employer &&
                    employer.Index == workplace.Employer.Index && employer.Version == workplace.Employer.Version &&
                    query.PageOffset == workplace.Offset && query.MatchesReference(workplace.Scope.InstanceId,
                        workplace.Scope.Generation, workplace.Building.Index, workplace.Building.Version),
                NetworkAssetResultAsset asset => query.Kind == EntityReadKind.NetworkAsset &&
                    query.NativeAssetId == asset.Asset.NativeId &&
                    query.MatchesReference(asset.Scope.InstanceId, asset.Scope.Generation, asset.Asset.Index, asset.Asset.Version),
                NetworkEdgeSearchResultEdges result => query.Kind == EntityReadKind.NetworkEdgeSearch && query.Bounds is { } bounds &&
                    result.Scope.InstanceId == query.InstanceId && result.Scope.Generation == query.Generation &&
                    bounds.Min == (result.Bounds.Min.X, result.Bounds.Min.Y, result.Bounds.Min.Z) &&
                    bounds.Max == (result.Bounds.Max.X, result.Bounds.Max.Y, result.Bounds.Max.Z),
                BuildingSearchResultV2Buildings result => query.Kind == EntityReadKind.BuildingSearch && query.Bounds is { } bounds &&
                    result.Scope.InstanceId == query.InstanceId && result.Scope.Generation == query.Generation &&
                    query.BuildingType == result.BuildingType &&
                    bounds.Min == (result.Bounds.Min.X, result.Bounds.Min.Y, result.Bounds.Min.Z) &&
                    bounds.Max == (result.Bounds.Max.X, result.Bounds.Max.Y, result.Bounds.Max.Z),
                EconomyBudgetResultBudget budget => query.Kind == EntityReadKind.EconomyBudget &&
                    budget.Scope.InstanceId == query.InstanceId && budget.Scope.Generation == query.Generation,
                EconomyLoanResultLoan loan => query.Kind == EntityReadKind.EconomyLoan &&
                    loan.Scope.InstanceId == query.InstanceId && loan.Scope.Generation == query.Generation &&
                    loan.Offer?.TargetPrincipal == query.TargetPrincipal,
                EconomyParkingResultV2Parking parking => (query.Kind is EntityReadKind.RoadParking or EntityReadKind.FacilityParking) &&
                    query.ParkingOnRoad == (parking.ParkingTarget.Kind == "road") &&
                    query.MatchesReference(parking.Scope.InstanceId, parking.Scope.Generation, parking.ParkingTarget.Index, parking.ParkingTarget.Version),
                CityDemographicsResultDemographics stats => query.Kind == EntityReadKind.CityDemographics &&
                    stats.Scope.InstanceId == query.InstanceId && stats.Scope.Generation == query.Generation,
                CityPoliciesResultV2CityPolicies policies => query.Kind == EntityReadKind.CityPolicies &&
                    query.MatchesReference(policies.Scope.InstanceId, policies.Scope.Generation,
                        policies.District?.Index ?? 0, policies.District?.Version ?? 0) &&
                    policies.Offset == query.PageOffset && (!policies.NextOffset.HasValue ||
                        policies.Policies.Count != 0 && policies.NextOffset == policies.Offset + policies.Policies.Count),
                EconomyServicesResultServices services => query.Kind == EntityReadKind.EconomyServices &&
                    services.Scope.InstanceId == query.InstanceId && services.Scope.Generation == query.Generation &&
                    (query.Index == 0 ? services.Fees == null : services.Services.Count == 1 &&
                        services.Services[0].ServicePrefab.Index == query.Index && services.Services[0].ServicePrefab.Version == query.Version),
                EconomyTaxesResultTaxes taxes => query.Kind == EntityReadKind.EconomyTaxes &&
                    taxes.Scope.InstanceId == query.InstanceId && taxes.Scope.Generation == query.Generation,
                UtilityOverviewResultUtilities utilities => query.Kind == EntityReadKind.UtilityOverview &&
                    utilities.Scope.InstanceId == query.InstanceId && utilities.Scope.Generation == query.Generation,
                UtilityEdgeResultUtilityEdge utilityEdge => query.Kind == EntityReadKind.UtilityEdge && utilityEdge.Service == query.UtilityService &&
                    query.MatchesReference(utilityEdge.Scope.InstanceId, utilityEdge.Scope.Generation, utilityEdge.Edge.Index, utilityEdge.Edge.Version),
                UtilityFacilityResultUtilityFacility facility => query.Kind == EntityReadKind.UtilityFacility &&
                    query.MatchesReference(facility.Scope.InstanceId, facility.Scope.Generation, facility.Facility.Index, facility.Facility.Version),
                UtilityOutsideResultUtilityOutside outside => query.Kind == EntityReadKind.UtilityOutside &&
                    outside.Scope.InstanceId == query.InstanceId && outside.Scope.Generation == query.Generation &&
                    outside.OutsideNetwork == query.UtilityService && (outside.Nodes.Count == 0 || outside.Nodes[0].Node.Index > query.PageOffset),
                IndustryResourceResultIndustryResources industry => query.Kind == EntityReadKind.IndustryResources &&
                    industry.Scope.InstanceId == query.InstanceId && industry.Scope.Generation == query.Generation &&
                    (query.ResourceName == null || industry.Resources.Count == 1 && industry.Resources[0].ResourceName == query.ResourceName),
                IndustryCompanyResultIndustryCompany company => query.Kind == EntityReadKind.IndustryCompany &&
                    query.RelatedEntity is { } expected && (company.Company.Index, company.Company.Version) == ((long)expected.Index, (long)expected.Version) &&
                    query.MatchesReference(company.Scope.InstanceId, company.Scope.Generation, company.Building.Index, company.Building.Version),
                IndustrySupplyResultIndustrySupply supply => query.Kind == EntityReadKind.IndustrySupply && supply.Offset == query.PageOffset &&
                    query.RelatedEntity is { } supplier && supply.Company.Index == supplier.Index && supply.Company.Version == supplier.Version &&
                    query.MatchesReference(supply.Scope.InstanceId, supply.Scope.Generation, supply.Building.Index, supply.Building.Version),
                _ => false
            });

        private protected override WorldContextSnapshot ScopeOf(EntityReadCapture capture) => capture.Scope;
        // The entity read contract gives every successful result a load scope.
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);
        private protected override JToken Encode(EntityReadCapture capture, CaptureWork work) => capture.Result switch
        {
            NetworkEdgeResultV4 edge => ContractCodec.EncodeNetworkEdgeResultV4(edge),
            RoadZoningPreflightResultV4 zoning => ContractCodec.EncodeRoadZoningPreflightResultV4(zoning),
            NetworkNodeResultV3 node => ContractCodec.EncodeNetworkNodeResultV3(node),
            NetworkLaneResult lane => ContractCodec.EncodeNetworkLaneResult(lane),
            BuildingInfrastructureResult infrastructure => ContractCodec.EncodeBuildingInfrastructureResult(infrastructure),
            BuildingServiceStatusResultV3 service => ContractCodec.EncodeBuildingServiceStatusResultV3(service),
            BuildingServiceDistrictsResult districts => ContractCodec.EncodeBuildingServiceDistrictsResult(districts),
            DistrictListResult districts => ContractCodec.EncodeDistrictListResult(districts),
            TransportLineListResultV2 lines => ContractCodec.EncodeTransportLineListResultV2(lines),
            TransportLineWaypointsResultV2 waypoints => ContractCodec.EncodeTransportLineWaypointsResultV2(waypoints),
            TransportLineSegmentsResult segments => ContractCodec.EncodeTransportLineSegmentsResult(segments),
            TransportSegmentPathResult path => ContractCodec.EncodeTransportSegmentPathResult(path),
            TransportStopLinesResultV3 stop => ContractCodec.EncodeTransportStopLinesResultV3(stop),
            TransportLineModesResultV2 modes => ContractCodec.EncodeTransportLineModesResultV2(modes),
            TransportLineVehiclesResult vehicles => ContractCodec.EncodeTransportLineVehiclesResult(vehicles),
            TransportLineVehicleOptionsResultV3 options => ContractCodec.EncodeTransportLineVehicleOptionsResultV3(options),
            TransportLineSettingsResultV2 settings => ContractCodec.EncodeTransportLineSettingsResultV2(settings),
            TransportRoutePreflightResultV3 route => ContractCodec.EncodeTransportRoutePreflightResultV3(route),
            TransportOutsideResult outside => ContractCodec.EncodeTransportOutsideResult(outside),
            TransportStopsResultV2 stops => ContractCodec.EncodeTransportStopsResultV2(stops),
            TransportTaxiStandsResult stands => ContractCodec.EncodeTransportTaxiStandsResult(stands),
            PlacementAssetResolveResult placement => ContractCodec.EncodePlacementAssetResolveResult(placement),
            BuildingGarbageTransfersResult transfers => ContractCodec.EncodeBuildingGarbageTransfersResult(transfers),
            BuildingUpgradesResult upgrades => ContractCodec.EncodeBuildingUpgradesResult(upgrades),
            BuildingUpgradePreflightResult preflight => ContractCodec.EncodeBuildingUpgradePreflightResult(preflight),
            WorkplaceResultV2 workplace => ContractCodec.EncodeWorkplaceResultV2(workplace),
            NetworkAssetResult asset => ContractCodec.EncodeNetworkAssetResult(asset),
            NetworkEdgeSearchResult search => ContractCodec.EncodeNetworkEdgeSearchResult(search),
            BuildingSearchResultV2 search => ContractCodec.EncodeBuildingSearchResultV2(search),
            EconomyBudgetResult budget => ContractCodec.EncodeEconomyBudgetResult(budget),
            EconomyLoanResult loan => ContractCodec.EncodeEconomyLoanResult(loan),
            EconomyParkingResultV2 parking => ContractCodec.EncodeEconomyParkingResultV2(parking),
            CityDemographicsResult stats => ContractCodec.EncodeCityDemographicsResult(stats),
            CityPoliciesResultV2 policies => ContractCodec.EncodeCityPoliciesResultV2(policies),
            EconomyServicesResult services => ContractCodec.EncodeEconomyServicesResult(services),
            EconomyTaxesResult taxes => ContractCodec.EncodeEconomyTaxesResult(taxes),
            UtilityOverviewResult utilities => ContractCodec.EncodeUtilityOverviewResult(utilities),
            UtilityEdgeResult utilityEdge => ContractCodec.EncodeUtilityEdgeResult(utilityEdge),
            UtilityFacilityResult facility => ContractCodec.EncodeUtilityFacilityResult(facility),
            UtilityOutsideResult outside => ContractCodec.EncodeUtilityOutsideResult(outside),
            IndustryResourceResult industry => ContractCodec.EncodeIndustryResourceResult(industry),
            IndustryCompanyResult company => ContractCodec.EncodeIndustryCompanyResult(company),
            IndustrySupplyResult supply => ContractCodec.EncodeIndustrySupplyResult(supply),
            _ => throw new InvalidOperationException("Unsupported entity observation.")
        };
    }
}
