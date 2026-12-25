import type { NetworkEdgeSearchQuery, NetworkNodeResultV3, RoadZoningPreflightQuery } from '@skylineslink/contracts';
import { type EntityChecks, invalidResult, requireSameEntity, requireWindow } from './entity-checks.ts';

export const spatialChecks = {
  'network.asset.get'(query, result) {
    if (result.asset.index !== query.asset.index || result.asset.version !== query.asset.version || result.asset.nativeId !== query.asset.nativeId)
      throw invalidResult();
    const edge = result.geometry?.edgeLengthMetres;
    const elevation = result.placement?.relativeElevationMetres;
    if (edge && (edge.min < 0 || edge.min > edge.max) || elevation && elevation.min > elevation.max ||
        result.groundStraightDefinition === 'availableForAsset' &&
        (result.locked || result.networkKind !== 'road' || !result.geometry || !result.placement?.onGround || result.placement.upgradeOnly))
      throw invalidResult();
  },

  'network.edges.search'({ bounds }, result) {
    if (!sameSearchBounds(result.bounds, bounds) ||
        result.partialReason === 'EDGE_LIMIT' && result.edges.length !== 16)
      throw invalidResult();
    let last = 0;
    for (const { edge, indexedBounds, startNode, endNode } of result.edges) {
      if (edge.index <= last || !intersectsSearchBounds(indexedBounds, bounds) ||
          result.partialReason === null && (startNode === null || endNode === null))
        throw invalidResult();
      last = edge.index;
    }
  },

  'buildings.search'(query, result) {
    const { buildingType } = query;
    if (result.buildingType !== buildingType ||
        !sameSearchBounds(result.bounds, query.bounds) || result.partialReason === 'BUILDING_LIMIT' && result.buildings.length !== 16)
      throw invalidResult();
    const reportedFlag = buildingType === 'service' || buildingType === 'garbage' || buildingType === 'deathcare' ? buildingType : undefined;
    let last = 0;
    for (const row of result.buildings) {
      if (row.building.index <= last || !intersectsSearchBounds(row.indexedBounds, query.bounds) ||
          reportedFlag && !row[reportedFlag]) throw invalidResult();
      last = row.building.index;
    }
  },

  'network.edge.get'(query, result) {
    requireSameEntity(query.edge, result.edge);
    if (result.roadControls !== null) {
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
    const blocks = result.zoneBlockWindow;
    if (blocks === undefined || (query.zoneBlockOffset === undefined) !== (blocks === null) ||
        blocks && ((blocks.totalSlots === null) !== (blocks.reason !== null) ||
          blocks.zoningToggle === undefined ||
          blocks.zoningToggle !== null && (result.roadControls === null || result.startNode === null || result.endNode === null ||
            blocks.reason === 'NOT_ROAD' || blocks.reason === 'REFRESH_PENDING') ||
          blocks.entries.some(entry => entry.refreshPending && entry.side !== null))) throw invalidResult();
    requireWindow(blocks, query.zoneBlockOffset);
    requireWindow(result.laneWindow, query.laneOffset);
  },

  'network.road.zoning.preflight'(query, result) {
    if (result.edge.index !== query.edge.index || result.edge.version !== query.edge.version ||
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

    function allows(mode: RoadZoningPreflightQuery['enabledSides'], side: 'left' | 'right'): boolean {
      return mode === 'both' || mode === side;
    }

    function duplicateEntities(entities: readonly { index: number; version: number }[]): boolean {
      return new Set(entities.map(entity => `${entity.index}:${entity.version}`)).size !== entities.length;
    }
  },

  'network.node.get'(query, result) {
    requireSameEntity(query.node, result.node);
    requireWindow(result.edgeWindow, query.edgeOffset);
    requireWindow(result.laneWindow, query.laneOffset);
    requireNodeAttachments(result);
  },

  'network.lane.get'(query, result) {
    requireSameEntity(query.lane, result.lane);
  },

  'assets.placement.resolve'(query, result) {
    if (result.asset.nativeId !== query.nativeId)
      throw invalidResult();
  },
} satisfies EntityChecks;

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

export function validSearchBounds({ min, max }: SearchBounds): boolean {
  return Math.fround(max.x) > Math.fround(min.x) && Math.fround(max.z) > Math.fround(min.z) &&
    max.y >= min.y && max.x - min.x <= 1024 && max.z - min.z <= 1024;
}

function sameSearchBounds(a: SearchBounds, b: SearchBounds): boolean {
  return axes.every(axis => a.min[axis] === b.min[axis] && a.max[axis] === b.max[axis]);
}

function intersectsSearchBounds(indexed: SearchBounds, requested: SearchBounds): boolean {
  return axes.every(axis => indexed.min[axis] <= indexed.max[axis] &&
    indexed.min[axis] <= Math.fround(requested.max[axis]) && Math.fround(requested.min[axis]) <= indexed.max[axis]);
}
