import { requireContract, type BuildingInfrastructureQuery, type BuildingInfrastructureResult,
  type BuildingSearchQueryV2, type BuildingSearchResultV2,
  type BuildingServiceStatusQueryV2, type BuildingServiceStatusResultV3,
  type BuildingServiceDistrictsQuery, type BuildingServiceDistrictsResult,
  type DistrictListQuery, type DistrictListResult,
  type BuildingGarbageTransfersQuery, type BuildingGarbageTransfersResult,
  type IndustryCompanyQuery, type IndustryCompanyResult, type IndustryResourceQuery, type IndustryResourceResult,
  type IndustrySupplyQuery, type IndustrySupplyResult,
  type BuildingUpgradePreflightQuery, type BuildingUpgradePreflightResult, type BuildingUpgradesQuery, type BuildingUpgradesResult,
  type NetworkAssetQuery, type NetworkAssetResult, type NetworkEdgeQueryV2,
  type NetworkEdgeSearchQuery, type NetworkEdgeSearchResult,
  type NetworkEdgeResultV4, type NetworkLaneQuery, type NetworkLaneResult, type NetworkNodeQuery, type NetworkNodeResultV3,
  type RoadZoningPreflightQuery, type RoadZoningPreflightResultV4,
  type TransportLineListQuery, type TransportLineListResultV2,
  type TransportLineWaypointsQuery, type TransportLineWaypointsResultV2,
  type TransportLineSegmentsQuery, type TransportLineSegmentsResult,
  type TransportSegmentPathQuery, type TransportSegmentPathResult,
  type TransportStopLinesQuery, type TransportStopLinesResultV3,
  type TransportLineModesQueryV2, type TransportLineModesResultV2,
  type TransportLineVehiclesQuery, type TransportLineVehiclesResult,
  type TransportLineVehicleOptionsQuery, type TransportLineVehicleOptionsResultV3,
  type TransportLineSettingsQueryV2, type TransportLineSettingsResultV2,
  type TransportRoutePreflightQuery, type TransportRoutePreflightResultV3, type TransportOutsideQuery, type TransportOutsideResult, type TransportStopsQuery, type TransportStopsResultV2, type TransportTaxiStandsQuery, type TransportTaxiStandsResult,
  type PlacementAssetResolveQuery, type PlacementAssetResolveResult,
  type CityDemographicsResult, type CityScopeQuery, type CityPoliciesQueryV2, type CityPoliciesResultV2, type EconomyQuery, type EconomyBudgetResult, type EconomyLoanQuery, type EconomyLoanResult,
  type EconomyParkingQuery, type EconomyParkingResultV2, type EconomyServicesQuery, type EconomyServicesResult, type EconomyTaxesResult,
  type UtilityEdgeQuery, type UtilityEdgeResult, type UtilityFacilityQuery, type UtilityFacilityResult,
  type UtilityOutsideQuery, type UtilityOutsideResult, type UtilityOverviewQuery, type UtilityOverviewResult,
  type WorkplaceQuery, type WorkplaceResultV3 } from '@skylineslink/contracts';
import { productCapabilities, type Capability } from '../catalog/catalog.ts';
import { GameClientError } from './game-client.ts';
import { validReadScope } from './read-scope.ts';
import { matchesBuildingUpgradeTarget } from './building-definition-result.ts';

const entityReadIds = new Set([
  'network.asset.get',
  'network.edges.search',
  'buildings.search',
  'network.edge.get',
  'network.road.zoning.preflight',
  'network.node.get',
  'network.lane.get',
  'buildings.infrastructure.get',
  'buildings.service-status.get',
  'buildings.service-districts.get',
  'districts.list',
  'transport.lines.list',
  'transport.line.waypoints.get',
  'transport.line.segments.get',
  'transport.segment.path.get',
  'transport.stop.lines.get',
  'transport.line.modes.list',
  'transport.line.vehicles.get',
  'transport.line.vehicle-options.get',
  'transport.line.settings.get',
  'transport.outside.list',
  'transport.stops.list',
  'transport.route.preflight',
  'transport.taxi.stands.list',
  'assets.placement.resolve',
  'buildings.garbage-transfers.get',
  'buildings.upgrades.list',
  'buildings.upgrades.preflight',
  'workplaces.get',
  'city.demographics.get',
  'city.policies.get',
  'economy.budget.get',
  'economy.loan.get',
  'economy.parking.get',
  'economy.services.get',
  'economy.taxes.get',
  'utilities.overview.get',
  'utilities.edge.get',
  'utilities.facility.get',
  'utilities.outside.list',
  'industry.resources.get',
  'industry.company.get',
  'industry.supply.get',
]);
const entityReadBindings = new Map(productCapabilities.filter(capability => entityReadIds.has(capability.id) && capability.effect === 'read')
  .map(capability => [capability.id, capability]));

type EntityTargetQuery = NetworkAssetQuery | NetworkEdgeSearchQuery | BuildingSearchQueryV2 | NetworkEdgeQueryV2 | NetworkNodeQuery | NetworkLaneQuery |
  BuildingInfrastructureQuery | BuildingServiceStatusQueryV2 | BuildingServiceDistrictsQuery | DistrictListQuery | TransportLineListQuery |
  BuildingGarbageTransfersQuery | BuildingUpgradesQuery | BuildingUpgradePreflightQuery |
  WorkplaceQuery | RoadZoningPreflightQuery | UtilityEdgeQuery | UtilityFacilityQuery | UtilityOutsideQuery |
  IndustryResourceQuery | IndustryCompanyQuery | IndustrySupplyQuery |
  TransportLineWaypointsQuery | TransportLineSegmentsQuery | TransportSegmentPathQuery | TransportStopLinesQuery |
  TransportLineModesQueryV2 | TransportLineVehiclesQuery | TransportLineVehicleOptionsQuery | TransportLineSettingsQueryV2 | TransportRoutePreflightQuery | TransportOutsideQuery | TransportStopsQuery | TransportTaxiStandsQuery | PlacementAssetResolveQuery;
export type EntityQuery = EntityTargetQuery | CityScopeQuery | CityPoliciesQueryV2 | EconomyQuery | EconomyLoanQuery | EconomyParkingQuery | EconomyServicesQuery | UtilityOverviewQuery;
type EntityReadResult = NetworkAssetResult | NetworkEdgeSearchResult | BuildingSearchResultV2 | NetworkEdgeResultV4 | NetworkNodeResultV3 |
  NetworkLaneResult | BuildingInfrastructureResult | BuildingServiceStatusResultV3 | BuildingServiceDistrictsResult | DistrictListResult | BuildingGarbageTransfersResult |
  BuildingUpgradesResult | BuildingUpgradePreflightResult | WorkplaceResultV3 | RoadZoningPreflightResultV4 |
  CityDemographicsResult | CityPoliciesResultV2 | EconomyBudgetResult | EconomyLoanResult | EconomyParkingResultV2 | EconomyServicesResult | EconomyTaxesResult | UtilityOverviewResult | UtilityEdgeResult | UtilityFacilityResult | UtilityOutsideResult | TransportLineListResultV2 |
  IndustryResourceResult | IndustryCompanyResult | IndustrySupplyResult |
  TransportLineWaypointsResultV2 | TransportLineSegmentsResult | TransportSegmentPathResult | TransportStopLinesResultV3 |
  TransportLineModesResultV2 | TransportLineVehiclesResult | TransportLineVehicleOptionsResultV3 | TransportLineSettingsResultV2 | TransportRoutePreflightResultV3 | TransportOutsideResult | TransportStopsResultV2 | TransportTaxiStandsResult | PlacementAssetResolveResult;

export function entityReadBinding(id: string, revision?: string): Capability | undefined {
  const binding = entityReadBindings.get(id);
  return revision === undefined || binding?.schemaRevision === revision ? binding : undefined;
}

export function readEntityQuery(binding: Capability, value: unknown): EntityQuery {
  requireContract(binding.inputId, value);
  const query = value as EntityQuery;
  if (!validReadScope(query.scope) || 'asset' in query && query.asset.index === 0 && query.asset.version === 0)
    throw new GameClientError('INVALID_ARGUMENT', '需要有效加载代次及确切实体引用。');
  if ('bounds' in query && !validSearchBounds(query.bounds))
    throw new GameClientError('INVALID_ARGUMENT', '世界范围需要有效的三维边界，X/Z 各最多 1024 米。');
  return cloneEntityQuery(query);
}

export function cloneEntityQuery(query: EntityQuery): EntityQuery {
  const scope = { ...query.scope };
  if ('lineAsset' in query) return { ...query, scope, lineAsset: { ...query.lineAsset }, stops: query.stops.map(stop => ({ ...stop })) };
  if ('district' in query && query.district) return { ...query, scope, district: { ...query.district } };
  if ('parkingTarget' in query) return { ...query, scope, parkingTarget: { ...query.parkingTarget } };
  if ('servicePrefab' in query && query.servicePrefab) return { ...query, scope, servicePrefab: { ...query.servicePrefab } };
  if ('asset' in query) return { ...query, scope, asset: { ...query.asset } };
  if ('bounds' in query) return { ...query, scope, bounds: { min: { ...query.bounds.min }, max: { ...query.bounds.max } } };
  if ('node' in query) return { ...query, scope, node: { ...query.node } };
  if ('lane' in query) return { ...query, scope, lane: { ...query.lane } };
  if ('employer' in query) return { ...query, scope, building: { ...query.building }, employer: query.employer && { ...query.employer } };
  if ('upgrade' in query) return { ...query, scope, building: { ...query.building }, upgrade: { ...query.upgrade } };
  if ('company' in query) return { ...query, scope, building: { ...query.building }, company: { ...query.company } };
  if ('building' in query) return { ...query, scope, building: { ...query.building } };
  if ('facility' in query) return { ...query, scope, facility: { ...query.facility } };
  if ('line' in query) return { ...query, scope, line: { ...query.line } };
  if ('segment' in query) return { ...query, scope, segment: { ...query.segment }, page: query.page && { ...query.page } };
  if ('stop' in query) return { ...query, scope, stop: { ...query.stop } };
  if ('edge' in query) return { ...query, scope, edge: { ...query.edge } };
  return { ...query, scope };
}

export function requireEntityReadResult(binding: Capability, input: EntityQuery, value: unknown, instanceId?: string): EntityReadResult {
  if (!binding.validateOutput(value).valid) throw invalidResult();
  const query = input as EntityTargetQuery;
  const isDistrictList = 'districtType' in query && !('building' in query);
  const isUpgrade = 'building' in query && 'offset' in query && !('employer' in query) && !('fleet' in query) && !('districtType' in query);
  const result = value as EntityReadResult;
  if (result.kind === 'unavailable') return result;
  if (!validReadScope(result.scope, instanceId) ||
      result.scope.instanceId !== input.scope.instanceId || result.scope.generation !== input.scope.generation)
    throw invalidResult();
  if (binding.id === 'city.demographics.get') {
    if (result.kind !== 'demographics' || !(result.residents || result.housing || result.jobsByEducation))
      throw invalidResult();
    return result;
  }
  if (binding.id === 'city.policies.get') {
    const requested = input as CityPoliciesQueryV2;
    if (result.kind !== 'cityPolicies' || result.offset !== requested.offset ||
        (requested.district ? result.district?.index !== requested.district.index ||
          result.district.version !== requested.district.version : result.district !== null) ||
        result.nextOffset !== null && (result.policies.length === 0 || result.nextOffset !== result.offset + result.policies.length))
      throw invalidResult();
    return result;
  }
  if (binding.id === 'economy.budget.get') {
    if (result.kind !== 'budget') throw invalidResult();
    return result;
  }
  if (binding.id === 'economy.loan.get') {
    if (result.kind !== 'loan' || result.offer?.targetPrincipal !== (input as EconomyLoanQuery).targetPrincipal ||
        (result.offer && result.offer.principalChange !== result.offer.quoted.principal - result.current.principal)) throw invalidResult();
    return result;
  }
  if (binding.id === 'economy.parking.get') {
    const target = (input as EconomyParkingQuery).parkingTarget;
    if (result.kind !== 'parking' || result.parkingTarget.kind !== target.kind ||
        result.parkingTarget.index !== target.index || result.parkingTarget.version !== target.version) throw invalidResult();
    const locations = new Set<string>();
    let lanes = 0;
    for (const row of result.groups) {
      const count = row.observedLanes + row.closedLanes + row.pendingLanes;
      if (count === 0 || locations.has(row.location) || (row.location === 'facility') !== (target.kind === 'facility') ||
          (row.minFee === null) !== (row.observedLanes === 0) || (row.maxFee === null) !== (row.observedLanes === 0) ||
          (row.feeSource === null) !== (row.observedLanes === 0) ||
          row.minFee !== null && row.maxFee !== null && row.minFee > row.maxFee) throw invalidResult();
      lanes += count;
      locations.add(row.location);
    }
    if (lanes > 1024) throw invalidResult();
    return result;
  }
  if (binding.id === 'economy.services.get') {
    const target = (input as EconomyServicesQuery).servicePrefab;
    if (result.kind !== 'services') throw invalidResult();
    if (target ? result.services.length !== 1 || result.services[0]!.servicePrefab.index !== target.index ||
        result.services[0]!.servicePrefab.version !== target.version : result.fees !== null) throw invalidResult();
    return result;
  }
  if (binding.id === 'economy.taxes.get') {
    if (result.kind !== 'taxes') throw invalidResult();
    return result;
  }
  if (binding.id === 'utilities.overview.get') {
    if (result.kind !== 'utilities' || !(result.electricity || result.electricityTrade || result.water || result.waterTrade))
      throw invalidResult();
    return result;
  }
  if ('lineAsset' in query) {
    if (result.kind !== 'transportRoutePreflight' || result.lineAsset.index !== query.lineAsset.index ||
        result.lineAsset.version !== query.lineAsset.version || result.service !== query.service ||
        result.stops.length !== query.stops.length || result.stops.some((row, slot) => {
          const expected = query.stops[slot]!;
          const nextSlot = (slot + 1) % result.stops.length;
          const next = query.stops[nextSlot]!;
          return row.slot !== slot || row.stop.index !== expected.index || row.stop.version !== expected.version ||
            row.nextRepeatsStop !== (expected.index === next.index && expected.version === next.version) ||
            (row.nextDistance === null) !== (row.position === null || result.stops[nextSlot]!.position === null) ||
            row.nextMeetsMinimumDistance !== (row.nextDistance === null ? null : row.nextDistance >= result.minimumWaypointDistance);
        }))
      throw invalidResult();
    return result;
  }
  if ('service' in query) return requireUtilityEdge(query, result);
  if ('outsideNetwork' in query) return requireUtilityOutside(query, result);
  if ('resourceName' in query) {
    if (result.kind !== 'industryResources' ||
        query.resourceName !== null && (result.resources.length !== 1 || result.resources[0]?.resourceName !== query.resourceName) ||
        new Set(result.resources.map(row => row.resourceName)).size !== result.resources.length)
      throw invalidResult();
    return result;
  }
  if ('company' in query) {
    if ((result.kind !== 'industryCompany' && result.kind !== 'industrySupply') ||
        result.building.index !== query.building.index || result.building.version !== query.building.version ||
        result.company.index !== query.company.index || result.company.version !== query.company.version)
      throw invalidResult();
    if ('offset' in query) return requireIndustrySupply(query, result);
    if (result.kind !== 'industryCompany' ||
        (result.activity === 'extraction' ? result.materialAvailabilityFactor !== null : result.lastExtractorDailyEquivalent !== null)) throw invalidResult();
    return result;
  }
  if ('facility' in query) {
    if (result.kind !== 'utilityFacility' || result.facility.index !== query.facility.index ||
        result.facility.version !== query.facility.version ||
        new Set(result.equipment.map(row => row.kind === 'unavailable' ? row.equipment : row.kind)).size !== result.equipment.length)
      throw invalidResult();
    return result;
  }
  if ('includeStorage' in query) {
    if (result.kind !== 'serviceStatus' || result.building.index !== query.building.index ||
        result.building.version !== query.building.version || !query.includeStorage && result.storage.length !== 0 ||
        (query.includeOccupancy === true) !== (result.occupancy !== undefined) ||
        result.storage.length === 2 && result.storage[0]?.unit === result.storage[1]?.unit ||
        result.occupancy?.length === 2 && result.occupancy[0]?.unit === result.occupancy[1]?.unit ||
        result.occupancy?.some(({ rosterCount, configuredCapacity }) =>
          [rosterCount, configuredCapacity].some(fact => (fact.value === null) === (fact.reason === null))) ||
        result.storage.some(({ amount, capacity, ratedProcessingPerDay, reportedProcessingPerDay }) =>
          [amount, capacity, ratedProcessingPerDay, reportedProcessingPerDay].some(fact => (fact.value === null) === (fact.reason === null))))
      throw invalidResult();
    return result;
  }
  if ('employer' in query) return requireWorkplace(query, result);
  if ('lineOffset' in query) {
    if (result.kind !== 'transportLines' ||
        new Set(result.entries.map(row => row.line.index)).size !== result.entries.length)
      throw invalidResult();
    requireCompleteWindow(result, query.lineOffset);
    return result;
  }
  if ('waypointOffset' in query) {
    if (result.kind !== 'transportLineWaypoints' || result.line.index !== query.line.index ||
        result.line.version !== query.line.version)
      throw invalidResult();
    requireCompleteWindow(result, query.waypointOffset);
    for (const row of result.entries) {
      const linked = row.connectionKind !== 'notConnected' && row.connectionKind !== 'unresolved';
      if (linked !== (row.connectedEntity !== null) ||
          row.waypoint === null && (row.position !== null || row.connectionKind !== 'unresolved' ||
          row.incomingLane !== null || row.outgoingLane !== null))
        throw invalidResult();
    }
    return result;
  }
  if ('segmentOffset' in query) {
    if (result.kind !== 'transportLineSegments' || result.line.index !== query.line.index ||
        result.line.version !== query.line.version)
      throw invalidResult();
    requireCompleteWindow(result, query.segmentOffset);
    for (const { segment, startWaypoint, endWaypoint, pathState, pathSlots, pathFlags } of result.entries) {
      if (segment === null && (startWaypoint !== null || endWaypoint !== null || pathSlots !== null || pathFlags !== null) ||
          pathState !== 'unresolved' && pathFlags === null ||
          pathState === 'available' && !(pathSlots !== null && pathSlots > 0) ||
          pathState === 'empty' && pathSlots !== 0)
        throw invalidResult();
    }
    return result;
  }
  if ('segment' in query) {
    if (result.kind !== 'transportSegmentPath' || result.segment.index !== query.segment.index ||
        result.segment.version !== query.segment.version ||
        query.page !== null && result.pathRevision !== query.page.pathRevision ||
        result.pathState !== 'unresolved' && result.pathFlags === null ||
        result.pathState === 'available' && result.totalSlots === 0 ||
        result.pathState === 'empty' && result.totalSlots !== 0 ||
        result.entries.some(row => (row.targetKind === 'unresolved') !== (row.target === null)))
      throw invalidResult();
    requireCompleteWindow(result, query.page?.offset ?? 0);
    return result;
  }
  if ('routeOffset' in query) {
    if (result.kind !== 'transportStopLines' || result.stop.index !== query.stop.index ||
        result.stop.version !== query.stop.version) throw invalidResult();
    requireCompleteWindow(result, query.routeOffset);
    for (const { line, waypoint, waypointSlot, reason } of result.entries) {
      const missing = reason !== null;
      if (missing !== (line === null) || missing !== (waypoint === null) || missing !== (waypointSlot === null))
        throw invalidResult();
    }
    return result;
  }
  if ('modeOffset' in query) {
    const assetOffset = query.lineAssetOffset ?? 0;
    if (result.kind !== 'transportLineModes' || result.lineAssetOffset !== assetOffset) throw invalidResult();
    requireCompleteWindow(result, query.modeOffset);
    for (const row of result.entries) {
      const count = row.lineAssetCount;
      if ((row.mode === null) !== (count === null) ||
          row.registeredLinePrefab !== (count === null ? null : count > 0) ||
          row.lineAssets.length !== Math.min(Math.max(0, (count ?? 0) - assetOffset), 4) ||
          new Set(row.lineAssets.map(asset => `${asset.index}:${asset.version}`)).size !== row.lineAssets.length)
        throw invalidResult();
    }
    return result;
  }
  if ('vehicleOffset' in query) {
    const expected = query.view === 'selection' ? 'transportVehicleSelection' : 'transportVehicles';
    if (result.kind !== expected || result.line.index !== query.line.index || result.line.version !== query.line.version)
      throw invalidResult();
    requireCompleteWindow(result, query.vehicleOffset);
    if (result.kind === 'transportVehicleSelection') {
      if (result.entries.some(({ primary, secondary }) => !validTransportModel(primary) || !validTransportModel(secondary)))
        throw invalidResult();
    } else {
      for (const { vehicle, model, passengerActivity, cargoActivity, reason, load, navigation } of result.entries) {
        if ((load !== undefined) !== (query.view === 'load' && vehicle !== null)) throw invalidResult();
        if (vehicle === null) {
          if (reason === null || model !== null || passengerActivity !== null || cargoActivity !== null || navigation !== null)
            throw invalidResult();
          continue;
        }
        if (reason !== null || model === null || model.state === 'unset' || !validTransportModel(model) || navigation === null)
          throw invalidResult();
        if (navigation.kind === 'observed' &&
            (navigation.pathState === null && navigation.target === null ||
             navigation.target === null && navigation.waypointSlot !== null ||
             navigation.waypointSlot === null && navigation.connectedStop !== null))
          throw invalidResult();
      }
    }
    return result;
  }
  if ('optionOffset' in query) {
    if (result.kind !== 'transportVehicleOptions' || result.column !== query.column || !/^[0-9a-f]{64}$/.test(result.selectionVersion) ||
        result.line.index !== query.line.index || result.line.version !== query.line.version ||
        result.matchingDepots === 0 && (result.depotFuel || result.depotElectricity) ||
        result.entries.some(({ state, prefab, nativeId, passengerCapacity, cargoCapacity }) => state === 'unresolved'
          ? prefab !== null || nativeId !== null || passengerCapacity !== null || cargoCapacity !== null
          : prefab === null)) throw invalidResult();
    requireCompleteWindow(result, query.optionOffset);
    return result;
  }
  if ('line' in query) {
    if (result.kind !== 'transportLineSettings' || result.line.index !== query.line.index || result.line.version !== query.line.version)
      throw invalidResult();
    const { availability, effectiveAmount, policy } = result.ticket;
    if ((query.includeAllocation === true) !== (result.allocation !== null) ||
        result.allocation?.kind === 'observed' && result.allocation.minimum > result.allocation.maximum)
      throw invalidResult();
    if (availability === 'available' ? policy === null || effectiveAmount === null : policy !== null)
      throw invalidResult();
    if (availability === 'cargoLine' && effectiveAmount !== null) throw invalidResult();
    for (const slider of [policy, result.vehiclePolicy]) {
      if (slider && (slider.minimum > slider.maximum || (slider.active && slider.adjustment === null)))
        throw invalidResult();
    }
    return result;
  }
  if (binding.id === 'transport.outside.list') {
    if (result.kind !== 'transportOutside' || new Set(result.entries.map(row => row.connection.index)).size !== result.entries.length ||
        result.entries.some(row => row.modes && new Set(row.modes).size !== row.modes.length)) throw invalidResult();
    requireCompleteWindow(result, (input as TransportOutsideQuery).offset);
    return result;
  }
  if ('stopOffset' in query) {
    if (result.kind !== 'transportStops' || new Set(result.entries.map(row => row.stop.index)).size !== result.entries.length ||
        result.entries.some(row => (row.passenger === null) !== (row.cargo === null) || row.mode !== null && row.passenger === null))
      throw invalidResult();
    requireCompleteWindow(result, query.stopOffset);
    return result;
  }
  if ('standOffset' in query) {
    if (result.kind !== 'taxiStands' || new Set(result.entries.map(row => row.stand.index)).size !== result.entries.length ||
        result.entries.some(row => (row.requestState === 'registered') !== (row.request !== null)))
      throw invalidResult();
    requireCompleteWindow(result, query.standOffset);
    return result;
  }
  if ('nativeId' in query) {
    if (result.kind !== 'resolvedPlacementAsset' || result.asset.nativeId !== query.nativeId)
      throw invalidResult();
    return result;
  }
  if (isDistrictList) {
    if (result.kind !== 'districts' || result.districtType !== query.districtType ||
        new Set(result.entries.map(row => row.district.index)).size !== result.entries.length ||
        result.entries.some(({ nativeLabel }) => (nativeLabel.value === null) === (nativeLabel.reason === null)))
      throw invalidResult();
    requireCompleteWindow(result, query.offset);
    return result;
  }
  if ('districtType' in query) {
    if (result.kind !== 'serviceDistricts' || result.districtType !== query.districtType ||
        result.building.index !== query.building.index || result.building.version !== query.building.version) throw invalidResult();
    const slots = result.totalSlots ?? 0;
    if (result.offset > slots || result.entries.length !== Math.min(16, slots - result.offset)) throw invalidResult();
    requireWindow(result, query.offset);
    return result;
  }
  if ('fleet' in query) {
    if (result.kind !== 'garbageTransfers' || result.fleet !== query.fleet ||
        result.building.index !== query.building.index || result.building.version !== query.building.version ||
        result.offset > result.totalSlots) throw invalidResult();
    requireWindow(result, query.offset);
    for (const entry of result.entries) {
      if (entry.kind !== 'transfer') continue;
      const owned = entry.owner.index === query.building.index && entry.owner.version === query.building.version;
      const cargoKnown = entry.cargoReason === null;
      if (owned !== (query.fleet === 'owned') ||
          cargoKnown !== (entry.loadedGarbage !== null) || cargoKnown !== (entry.plannedPickupGarbage !== null)) throw invalidResult();
    }
    return result;
  }
  if ('upgrade' in query) {
    if (result.kind !== 'upgradePreflight' || !matchesBuildingUpgradeTarget(query, result) ||
        result.fixedPose && (result.mode !== 'fixed' || Math.abs(result.fixedPose.rotation.reduce((sum, q) => sum + q * q, 0) - 1) > 0.000101) ||
        result.mode === 'module' && (result.localLimit !== 'unknown' || result.cityLimit !== 'unknown'))
      throw invalidResult();
    return result;
  }
  if (isUpgrade) {
    if (result.kind !== 'upgrades' || result.building.index !== query.building.index ||
        result.building.version !== query.building.version || result.offset > result.totalSlots ||
        result.entries.some(row => (row.observedInstalled === null) !==
          (row.source === 'module' || result.installedCoverage === 'missing') ||
          row.source === 'module' && row.maxPerBuilding !== null))
      throw invalidResult();
    requireWindow(result, query.offset);
    return result;
  }
  if ('enabledSides' in query) return requireRoadZoning(query, result);
  if ('buildingType' in query) return requireBuildingSearch(query, result);
  if ('bounds' in query) return requireEdgeSearch(query.bounds, result);
  if ('asset' in query) {
    if (result.kind !== 'asset' ||
        result.asset.index !== query.asset.index || result.asset.version !== query.asset.version || result.asset.nativeId !== query.asset.nativeId)
      throw invalidResult();
    const edge = result.geometry?.edgeLengthMetres;
    const elevation = result.placement?.relativeElevationMetres;
    if (edge && (edge.min < 0 || edge.min > edge.max) || elevation && elevation.min > elevation.max ||
        result.groundStraightDefinition === 'availableForAsset' &&
        (result.locked || result.networkKind !== 'road' || !result.geometry || !result.placement?.onGround || result.placement.upgradeOnly))
      throw invalidResult();
    return result;
  }
  if (result.kind !== 'edge' && result.kind !== 'node' && result.kind !== 'lane' && result.kind !== 'infrastructure')
    throw invalidResult();

  const [kind, expected] = 'node' in query ? ['node', query.node]
    : 'lane' in query ? ['lane', query.lane]
    : 'building' in query ? ['infrastructure', query.building]
    : 'edge' in query ? ['edge', query.edge] : [];
  if (!expected || result.kind !== kind) throw invalidResult();

  const actual = result.kind === 'node' ? result.node : result.kind === 'lane' ? result.lane
    : result.kind === 'infrastructure' ? result.building : result.edge;
  if (actual.index !== expected.index || actual.version !== expected.version) throw invalidResult();
  if (result.kind === 'infrastructure') {
    const { road, services } = result;
    if (road.state === 'NO_STORED_EDGE' ? road.edge !== null : road.state !== 'EDGE_UNAVAILABLE' && road.edge === null)
      throw invalidResult();
    if (services[0]?.service !== 'electricity' || services[1]?.service !== 'freshWater' || services[2]?.service !== 'sewage')
      throw invalidResult();
    return result;
  }
  if (result.kind === 'edge' && result.roadControls !== null) {
    const controls = result.roadControls;
    let endIndex = 0;
    if (result.startNode !== null) {
      if (controls[0]?.endpoint !== 'start') throw invalidResult();
      endIndex = 1;
    }
    if (result.endNode !== null) {
      if (controls[endIndex]?.endpoint !== 'end') throw invalidResult();
      endIndex++;
    }
    if (controls.length !== endIndex) throw invalidResult();
  }
  if (result.kind === 'node' && 'node' in query) {
    requireWindow(result.edgeWindow, query.edgeOffset);
    requireNodeAttachments(result);
  }
  if (result.kind === 'edge' && 'edge' in query) {
    const blocks = result.zoneBlockWindow;
    if (blocks === undefined || (query.zoneBlockOffset === undefined) !== (blocks === null) ||
        blocks && ((blocks.totalSlots === null) !== (blocks.reason !== null) ||
          blocks.zoningToggle === undefined ||
          blocks.zoningToggle !== null && (result.roadControls === null || result.startNode === null || result.endNode === null ||
            blocks.reason === 'NOT_ROAD' || blocks.reason === 'REFRESH_PENDING') ||
          blocks.entries.some(entry => entry.refreshPending && entry.side !== null))) throw invalidResult();
    requireWindow(blocks, query.zoneBlockOffset);
  }
  if (result.kind !== 'lane' && ('edge' in query || 'node' in query)) requireWindow(result.laneWindow, query.laneOffset);
  return result;
}

function requireUtilityEdge(query: UtilityEdgeQuery, result: EntityReadResult): UtilityEdgeResult {
  const electricity = query.service === 'electricity';
  if (result.kind !== 'utilityEdge' || result.service !== query.service ||
      result.edge.index !== query.edge.index || result.edge.version !== query.edge.version ||
      result.unit !== (electricity ? 'kW' : 'm3PerGameMonth') ||
      (result.atStart === null) !== (result.atEnd === null) ||
      result.atStart?.kind === 'observed' && result.startNode === null || result.atEnd?.kind === 'observed' && result.endNode === null)
    throw invalidResult();
  for (const port of [result.atStart, result.atEnd]) {
    if (port?.kind !== 'observed') continue;
    if (!electricity && (!Number.isInteger(port.flow) || !Number.isInteger(port.capacity)) ||
        port.flags.some((flag, index, flags) => flags.indexOf(flag) !== index || flag !== 'disconnected' &&
          (electricity ? flag !== 'bottleneck' && flag !== 'beyondBottleneck' :
            flag !== (query.service === 'freshWater' ? 'waterShortage' : 'sewageBackup'))))
      throw invalidResult();
  }
  return result;
}

function requireUtilityOutside(query: UtilityOutsideQuery, result: EntityReadResult): UtilityOutsideResult {
  const water = query.outsideNetwork === 'water';
  if (result.kind !== 'utilityOutside' || result.outsideNetwork !== query.outsideNetwork ||
      result.unit !== (water ? 'm3PerGameMonth' : 'kW') ||
      result.nextAfterNodeIndex !== null && (result.nodes.length !== 16 || result.nodes[15]?.node.index !== result.nextAfterNodeIndex))
    throw invalidResult();
  let last = query.afterNodeIndex ?? 0;
  for (const row of result.nodes) {
    if (row.node.index <= last || row.flows.length !== (water ? 3 : 2) ||
        row.flows[0]?.direction !== 'import' || row.flows[1]?.direction !== 'export' ||
        water && row.flows[2]?.direction !== 'sewageExport' ||
        row.flows.some(({ flow, reason }) => (flow === null) === (reason === null) || water && flow !== null && !Number.isInteger(flow)))
      throw invalidResult();
    last = row.node.index;
  }
  return result;
}

function requireRoadZoning(query: RoadZoningPreflightQuery, result: EntityReadResult): EntityReadResult {
  if (result.kind !== 'zoningPreflight' || result.edge.index !== query.edge.index || result.edge.version !== query.edge.version ||
    result.requestedEnabledSides !== query.enabledSides ||
    result.startNode.index === result.endNode.index && result.startNode.version === result.endNode.version) throw invalidResult();

  const unchanged = result.currentEnabledSides === query.enabledSides;
  const definition = result.nativeDefinition;
  if ((definition.state === 'unchanged') !== unchanged || (definition.reason !== null) !== (definition.state === 'unavailable') ||
    unchanged && result.netAmount !== 0 ||
    definition.state === 'prepared' && (result.netAmount === null || result.netAmount === -2147483648) ||
    definition.reason === 'ZONING_COST_NOT_ZERO' && (result.netAmount === null || result.netAmount === 0) ||
    (result.candidateVersion !== null) !== (definition.state === 'prepared') ||
    result.candidateVersion !== null && !/^[0-9a-f]{64}$/.test(result.candidateVersion))
    throw invalidResult();
  if ((result.entrances === null) !== unchanged || result.left.blockCount + result.right.blockCount > 64) throw invalidResult();
  if (result.entrances && (result.entrances.sample.length !== Math.min(result.entrances.connectedBuildingCount, 16) ||
    duplicateEntities(result.entrances.sample))) throw invalidResult();

  for (const side of ['left', 'right'] as const) {
    const effect = result[side];
    const changed = allows(result.currentEnabledSides, side) !== allows(query.enabledSides, side);
    if (!changed && effect.blockCount !== 0 || effect.cellCount > effect.blockCount * 60 ||
      effect.cellCount < effect.blockCount || effect.occupiedCellCount > effect.cellCount ||
      effect.occupiedBlockSample.length > Math.min(effect.occupiedCellCount, effect.blockCount) ||
      (effect.occupiedBlockSample.length === 0) !== (effect.occupiedCellCount === 0) ||
      duplicateEntities(effect.occupiedBlockSample)) throw invalidResult();
  }
  return result;

  function allows(mode: RoadZoningPreflightQuery['enabledSides'], side: 'left' | 'right'): boolean {
    return mode === 'both' || mode === side;
  }

  function duplicateEntities(entities: readonly { index: number; version: number }[]): boolean {
    return new Set(entities.map(entity => `${entity.index}:${entity.version}`)).size !== entities.length;
  }
}

function requireNodeAttachments(result: Extract<NetworkNodeResultV3, { kind: 'node' }>): void {
  for (const row of result.laneWindow?.entries ?? []) {
    let previous = -1;
    for (const attachment of row.edgeAttachments) {
      const start = attachment.laneEndpoint === 'start';
      const order = start ? 0 : 1;
      const path = start ? row.startPathNode : row.endPathNode;
      if (order <= previous || path?.ownerIndex !== attachment.edge.index ||
          attachment.edge.index === result.node.index || attachment.lane.index === row.lane.index ||
          attachment.lane.index === attachment.edge.index || attachment.lane.index === result.node.index)
        throw invalidResult();
      const incident = result.edgeWindow?.entries.find(entry => entry.edge.index === attachment.edge.index);
      if (incident && (incident.edge.version !== attachment.edge.version ||
          incident.endpointRole !== 'both' && incident.endpointRole !== attachment.edgeEndpoint)) throw invalidResult();
      previous = order;
    }
  }
}

type SearchBounds = NetworkEdgeSearchQuery['bounds'];
const axes = ['x', 'y', 'z'] as const;

function validSearchBounds({ min, max }: SearchBounds): boolean {
  return Math.fround(max.x) > Math.fround(min.x) && Math.fround(max.z) > Math.fround(min.z) &&
    max.y >= min.y && max.x - min.x <= 1024 && max.z - min.z <= 1024;
}

function requireEdgeSearch(bounds: SearchBounds, result: EntityReadResult): NetworkEdgeSearchResult {
  if (result.kind !== 'edges' || !sameSearchBounds(result.bounds, bounds) ||
      result.partialReason === 'EDGE_LIMIT' && result.edges.length !== 16)
    throw invalidResult();
  let last = 0;
  for (const { edge, indexedBounds, startNode, endNode } of result.edges) {
    if (edge.index <= last || !intersectsSearchBounds(indexedBounds, bounds) ||
        result.partialReason === null && (startNode === null || endNode === null))
      throw invalidResult();
    last = edge.index;
  }
  return result;
}

function requireBuildingSearch(query: BuildingSearchQueryV2, result: EntityReadResult): BuildingSearchResultV2 {
  const { buildingType } = query;
  if (result.kind !== 'buildings' || result.buildingType !== buildingType ||
      !sameSearchBounds(result.bounds, query.bounds) || result.partialReason === 'BUILDING_LIMIT' && result.buildings.length !== 16)
    throw invalidResult();
  const reportedFlag = buildingType === 'service' || buildingType === 'garbage' || buildingType === 'deathcare' ? buildingType : undefined;
  let last = 0;
  for (const row of result.buildings) {
    if (row.building.index <= last || !intersectsSearchBounds(row.indexedBounds, query.bounds) ||
        reportedFlag && !row[reportedFlag]) throw invalidResult();
    last = row.building.index;
  }
  return result;
}

function sameSearchBounds(a: SearchBounds, b: SearchBounds): boolean {
  return axes.every(axis => a.min[axis] === b.min[axis] && a.max[axis] === b.max[axis]);
}

function intersectsSearchBounds(indexed: SearchBounds, requested: SearchBounds): boolean {
  return axes.every(axis => indexed.min[axis] <= indexed.max[axis] &&
    indexed.min[axis] <= Math.fround(requested.max[axis]) && Math.fround(requested.min[axis]) <= indexed.max[axis]);
}

function requireWorkplace(query: WorkplaceQuery, result: EntityReadResult): WorkplaceResultV3 {
  if (result.kind !== 'workplaces' && result.kind !== 'workplace') throw invalidResult();
  if (result.building.index !== query.building.index || result.building.version !== query.building.version)
    throw invalidResult();
  if (result.kind === 'workplace') {
    if (!query.employer || result.employer.index !== query.employer.index || result.employer.version !== query.employer.version)
      throw invalidResult();
    const observedRows = Math.min(16, Math.max(0, (result.totalSlots ?? 0) - query.offset));
    if (result.entries.length !== observedRows ||
        result.entries.some(row =>
          (row.citizen === null && (row.assignedToEmployer !== null || row.inEmployerBuilding !== null || row.workerEducationLevel !== null)) ||
          (row.assignedToEmployer !== true && (row.jobEducationLevel !== null || row.workActivity !== null)) ||
          (row.workTravel !== null && row.workActivity !== 'travellingToEmployer') ||
          ((row.workActivity === 'arrivedAtEmployer' || row.workActivity === 'workingAtEmployer') && row.inEmployerBuilding !== true)))
      throw invalidResult();
  } else if (query.employer !== null) throw invalidResult();
  requireWindow(result, query.offset);
  return result;
}

function requireIndustrySupply(query: IndustrySupplyQuery, result: EntityReadResult): IndustrySupplyResult {
  if (result.kind !== 'industrySupply') throw invalidResult();
  const { offset, queuedSlots, vehicleSlots, queuedTrips, buyingTrucks, purchaseSearch } = result;
  const queueNext = checkPage(queuedSlots, queuedTrips);
  const fleetNext = checkPage(vehicleSlots, buyingTrucks);
  if (offset > Math.max(queuedSlots ?? 0, vehicleSlots ?? 0) || result.nextOffset !== (queueNext ?? fleetNext) ||
      (result.lastSeller == null && result.lastSellerBuilding != null) ||
      (purchaseSearch?.candidateSeller != null && purchaseSearch.pathState !== 'noFailureFlag') ||
      (purchaseSearch?.candidateSeller == null && purchaseSearch?.candidateBuilding != null) ||
      queuedTrips.some(row => row.seller == null && row.sellerBuilding != null) ||
      buyingTrucks.some(row => (row.cargoReason != null && row.cargo.length > 0) ||
        new Set(row.cargo.map(cargo => cargo.resourceName)).size !== row.cargo.length ||
        ((row.returning || row.cancelled) && row.cargo.some(cargo => cargo.plannedPickup > 0)))) throw invalidResult();
  return result;

  function checkPage(totalSlots: number | null, entries: readonly { slot: number }[]) {
    const nextOffset = totalSlots != null && offset + 16 < totalSlots ? offset + 16 : null;
    requireWindow({ offset, totalSlots, entries, nextOffset }, query.offset);
    return nextOffset;
  }
}

function validTransportModel(model: { state: string; prefab: object | null; nativeId: string | null }): boolean {
  return model.state === 'resolved' ? model.prefab !== null : model.prefab === null && model.nativeId === null;
}

function requireCompleteWindow(window: { offset: number; totalSlots: number; nextOffset: number | null;
  entries: readonly { slot: number }[] }, requested: number): void {
  if (window.offset > window.totalSlots ||
      window.entries.length !== Math.min(16, window.totalSlots - window.offset)) throw invalidResult();
  requireWindow(window, requested);
}

function requireWindow(window: { offset: number; totalSlots: number | null; nextOffset: number | null;
  entries: readonly { slot: number }[] } | null, requested?: number): void {
  if (window == null) return;
  const { offset, totalSlots, entries, nextOffset } = window;
  if (totalSlots === null) {
    if (offset !== requested || nextOffset !== null || entries.length !== 0) throw invalidResult();
    return;
  }
  const end = offset + Math.min(16, Math.max(0, totalSlots - offset));
  if (offset !== requested || nextOffset !== (end < totalSlots ? end : null)) throw invalidResult();
  let previous = offset - 1;
  for (const entry of entries) {
    if (entry.slot <= previous || entry.slot >= end) throw invalidResult();
    previous = entry.slot;
  }
}

function invalidResult(): GameClientError {
  return new GameClientError('INVALID_GAME_RESULT', '实体回包与原引用、加载代次或读取位置不符。');
}
