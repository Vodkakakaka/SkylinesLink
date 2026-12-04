import { requireContract, schemaIds, type BuildingInfrastructureQuery, type BuildingInfrastructureResult,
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
  type UtilityEdgeQuery, type UtilityEdgeResult, type UtilityFacilityQuery, type UtilityFacilityResult,
  type UtilityOutsideQuery, type UtilityOutsideResult, type UtilityOverviewQuery, type UtilityOverviewResult,
  type WorkplaceQuery, type WorkplaceResult } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';
import { validReadScope } from './read-scope.ts';
import { matchesBuildingUpgradeTarget } from './building-definition-result.ts';

const querySchemas = {
  asset: schemaIds.NetworkAssetQuery,
  edgeSearch: schemaIds.NetworkEdgeSearchQuery,
  buildingSearch: schemaIds.BuildingSearchQueryV2,
  edge: schemaIds.NetworkEdgeQueryV2,
  roadZoning: schemaIds.RoadZoningPreflightQuery,
  node: schemaIds.NetworkNodeQuery,
  lane: schemaIds.NetworkLaneQuery,
  infrastructure: schemaIds.BuildingInfrastructureQuery,
  serviceStatus: schemaIds.BuildingServiceStatusQueryV2,
  serviceDistricts: schemaIds.BuildingServiceDistrictsQuery,
  districtList: schemaIds.DistrictListQuery,
  garbageTransfers: schemaIds.BuildingGarbageTransfersQuery,
  upgrades: schemaIds.BuildingUpgradesQuery,
  upgradePreflight: schemaIds.BuildingUpgradePreflightQuery,
  workplace: schemaIds.WorkplaceQuery,
  utilityOverview: schemaIds.UtilityOverviewQuery,
  utilityEdge: schemaIds.UtilityEdgeQuery,
  utilityFacility: schemaIds.UtilityFacilityQuery,
  utilityOutside: schemaIds.UtilityOutsideQuery,
  industryResources: schemaIds.IndustryResourceQuery,
  industryCompany: schemaIds.IndustryCompanyQuery,
  industrySupply: schemaIds.IndustrySupplyQuery,
} as const;
type EntityReadKind = keyof typeof querySchemas;
type EntityTargetQuery = NetworkAssetQuery | NetworkEdgeSearchQuery | BuildingSearchQueryV2 | NetworkEdgeQueryV2 | NetworkNodeQuery | NetworkLaneQuery |
  BuildingInfrastructureQuery | BuildingServiceStatusQueryV2 | BuildingServiceDistrictsQuery | DistrictListQuery |
  BuildingGarbageTransfersQuery | BuildingUpgradesQuery | BuildingUpgradePreflightQuery |
  WorkplaceQuery | RoadZoningPreflightQuery | UtilityEdgeQuery | UtilityFacilityQuery | UtilityOutsideQuery |
  IndustryResourceQuery | IndustryCompanyQuery | IndustrySupplyQuery;
export type EntityQuery = EntityTargetQuery | UtilityOverviewQuery;
type EntityReadResult = NetworkAssetResult | NetworkEdgeSearchResult | BuildingSearchResultV2 | NetworkEdgeResultV4 | NetworkNodeResultV3 |
  NetworkLaneResult | BuildingInfrastructureResult | BuildingServiceStatusResultV3 | BuildingServiceDistrictsResult | DistrictListResult | BuildingGarbageTransfersResult |
  BuildingUpgradesResult | BuildingUpgradePreflightResult | WorkplaceResult | RoadZoningPreflightResultV4 |
  UtilityOverviewResult | UtilityEdgeResult | UtilityFacilityResult | UtilityOutsideResult |
  IndustryResourceResult | IndustryCompanyResult | IndustrySupplyResult;

export function entityReadKind(capability: string, revision: string): EntityReadKind | undefined {
  if (capability === 'network.asset.get' && revision === '1') return 'asset';
  if (capability === 'network.edges.search' && revision === '1') return 'edgeSearch';
  if (capability === 'buildings.search' && revision === '2') return 'buildingSearch';
  if (capability === 'network.edge.get' && revision === '4') return 'edge';
  if (capability === 'network.road.zoning.preflight' && revision === '4') return 'roadZoning';
  if (capability === 'network.node.get' && revision === '3') return 'node';
  if (capability === 'network.lane.get' && revision === '1') return 'lane';
  if (capability === 'buildings.infrastructure.get' && revision === '1') return 'infrastructure';
  if (capability === 'buildings.service-status.get' && revision === '3') return 'serviceStatus';
  if (capability === 'buildings.service-districts.get' && revision === '1') return 'serviceDistricts';
  if (capability === 'districts.list' && revision === '1') return 'districtList';
  if (capability === 'buildings.garbage-transfers.get' && revision === '1') return 'garbageTransfers';
  if (capability === 'buildings.upgrades.list' && revision === '1') return 'upgrades';
  if (capability === 'buildings.upgrades.preflight' && revision === '1') return 'upgradePreflight';
  if (capability === 'workplaces.get' && revision === '1') return 'workplace';
  if (capability === 'utilities.overview.get' && revision === '1') return 'utilityOverview';
  if (capability === 'utilities.edge.get' && revision === '1') return 'utilityEdge';
  if (capability === 'utilities.facility.get' && revision === '1') return 'utilityFacility';
  if (capability === 'utilities.outside.list' && revision === '1') return 'utilityOutside';
  if (capability === 'industry.resources.get' && revision === '1') return 'industryResources';
  if (capability === 'industry.company.get' && revision === '1') return 'industryCompany';
  if (capability === 'industry.supply.get' && revision === '1') return 'industrySupply';
  return undefined;
}

export function readEntityQuery(kind: EntityReadKind, value: unknown): EntityQuery {
  requireContract(querySchemas[kind], value);
  const query = value as EntityQuery;
  if (!validReadScope(query.scope) || 'asset' in query && query.asset.index === 0 && query.asset.version === 0)
    throw new GameClientError('INVALID_ARGUMENT', '需要有效加载代次及确切实体引用。');
  if ('bounds' in query && !validSearchBounds(query.bounds))
    throw new GameClientError('INVALID_ARGUMENT', '世界范围需要有效的三维边界，X/Z 各最多 1024 米。');
  return cloneEntityQuery(query);
}

export function cloneEntityQuery(query: EntityQuery): EntityQuery {
  const scope = { ...query.scope };
  if ('asset' in query) return { ...query, scope, asset: { ...query.asset } };
  if ('bounds' in query) return { ...query, scope, bounds: { min: { ...query.bounds.min }, max: { ...query.bounds.max } } };
  if ('node' in query) return { ...query, scope, node: { ...query.node } };
  if ('lane' in query) return { ...query, scope, lane: { ...query.lane } };
  if ('employer' in query) return { ...query, scope, building: { ...query.building }, employer: query.employer && { ...query.employer } };
  if ('upgrade' in query) return { ...query, scope, building: { ...query.building }, upgrade: { ...query.upgrade } };
  if ('company' in query) return { ...query, scope, building: { ...query.building }, company: { ...query.company } };
  if ('building' in query) return { ...query, scope, building: { ...query.building } };
  if ('facility' in query) return { ...query, scope, facility: { ...query.facility } };
  if ('edge' in query) return { ...query, scope, edge: { ...query.edge } };
  return { ...query, scope };
}

export function requireEntityReadResult(input: EntityQuery, value: unknown, instanceId?: string): EntityReadResult {
  // The scope-only utility query matches none of the targeted branches below.
  const query = input as EntityTargetQuery;
  const isDistrictList = 'districtType' in query && !('building' in query);
  const isUpgrade = 'offset' in query && !('employer' in query) && !('fleet' in query) && !('districtType' in query);
  const schema = 'asset' in query ? schemaIds.NetworkAssetResult :
    'buildingType' in query ? schemaIds.BuildingSearchResultV2 : 'bounds' in query ? schemaIds.NetworkEdgeSearchResult :
    'node' in query ? schemaIds.NetworkNodeResultV3 : 'upgrade' in query ? schemaIds.BuildingUpgradePreflightResult :
    'includeStorage' in query ? schemaIds.BuildingServiceStatusResultV3 :
    'districtType' in query ? isDistrictList ? schemaIds.DistrictListResult : schemaIds.BuildingServiceDistrictsResult :
    'fleet' in query ? schemaIds.BuildingGarbageTransfersResult :
    'enabledSides' in query ? schemaIds.RoadZoningPreflightResultV4 :
    'service' in query ? schemaIds.UtilityEdgeResult :
    'facility' in query ? schemaIds.UtilityFacilityResult :
    'outsideNetwork' in query ? schemaIds.UtilityOutsideResult :
    'resourceName' in query ? schemaIds.IndustryResourceResult :
    'company' in query ? 'offset' in query ? schemaIds.IndustrySupplyResult : schemaIds.IndustryCompanyResult :
    isUpgrade ? schemaIds.BuildingUpgradesResult :
    'edge' in query || 'lane' in query || 'building' in query ? undefined : schemaIds.UtilityOverviewResult;
  if (schema) {
    try { requireContract(schema, value); }
    catch { throw invalidResult(); }
  }
  const result = value as EntityReadResult;
  if (result.kind === 'unavailable') return result;
  if (!validReadScope(result.scope, instanceId) ||
      result.scope.instanceId !== input.scope.instanceId || result.scope.generation !== input.scope.generation)
    throw invalidResult();
  if (schema === schemaIds.UtilityOverviewResult) {
    if (result.kind !== 'utilities' || !(result.electricity || result.electricityTrade || result.water || result.waterTrade))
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
  if (isDistrictList) {
    if (result.kind !== 'districts' || result.districtType !== query.districtType ||
        result.offset > result.totalSlots || result.entries.length !== Math.min(16, result.totalSlots - result.offset) ||
        new Set(result.entries.map(row => row.district.index)).size !== result.entries.length ||
        result.entries.some(({ nativeLabel }) => (nativeLabel.value === null) === (nativeLabel.reason === null)))
      throw invalidResult();
    requireWindow(result, query.offset);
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
    : 'lane' in query ? ['lane', query.lane] : 'building' in query ? ['infrastructure', query.building] : ['edge', query.edge];
  if (result.kind !== kind) throw invalidResult();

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

function requireWorkplace(query: WorkplaceQuery, result: EntityReadResult): WorkplaceResult {
  if (result.kind !== 'workplaces' && result.kind !== 'workplace') throw invalidResult();
  if (result.building.index !== query.building.index || result.building.version !== query.building.version)
    throw invalidResult();
  if (result.kind === 'workplace') {
    if (!query.employer || result.employer.index !== query.employer.index || result.employer.version !== query.employer.version)
      throw invalidResult();
    const observedRows = Math.min(16, Math.max(0, (result.totalSlots ?? 0) - query.offset));
    if (result.entries.length !== observedRows ||
        result.entries.some(row => row.citizen === null && (row.assignedToEmployer !== null || row.inEmployerBuilding !== null)))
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
