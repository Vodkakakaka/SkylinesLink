import test from 'node:test';
import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';
import { Client, StreamableHTTPClientTransport } from '@modelcontextprotocol/client';
import type { BuildingInfrastructureQuery, BuildingInfrastructureResult, NetworkAssetQuery, NetworkAssetResult,
  IndustryCompanyQuery, IndustryCompanyResult, IndustryResourceQuery, IndustryResourceResult,
  IndustrySupplyQuery, IndustrySupplyResult,
  UtilityEdgeQuery, UtilityEdgeResult, UtilityFacilityQuery, UtilityFacilityResult, UtilityOutsideQuery, UtilityOutsideResult,
  CityDemographicsResult, CityPoliciesQueryV2, EconomyQuery, EconomyBudgetResult, EconomyLoanQuery, EconomyLoanResult,
  EconomyServicesQuery, EconomyServicesResult, EconomyTaxesResult, UtilityOverviewQuery, UtilityOverviewResult,
  BuildingSearchQueryV2, BuildingSearchResultV2,
  BuildingGarbageTransfersQuery, BuildingGarbageTransfersResult,
  BuildingServiceDistrictsQuery, BuildingServiceDistrictsResult,
  DistrictListQuery, DistrictListResult,
  TransportLineListQuery, TransportLineListResultV2, TransportLineWaypointsQuery, TransportLineWaypointsResultV2,
  TransportLineSegmentsQuery, TransportLineSegmentsResult,
  TransportSegmentPathQuery, TransportSegmentPathResult,
  TransportStopLinesQuery, TransportStopLinesResultV3, TransportRoutePreflightQuery, TransportRoutePreflightResultV3,
  TransportLineModesQueryV2, TransportLineModesResultV2,
  TransportLineVehiclesQuery, TransportLineVehiclesResult,
  TransportLineVehicleOptionsQuery, TransportLineVehicleOptionsResultV3,
  TransportLineSettingsQueryV2, TransportLineSettingsResultV2,
  TransportTaxiStandsQuery, TransportTaxiStandsResult,
  PlacementAssetResolveQuery, PlacementAssetResolveResultV3,
  BuildingUpgradeDefinitionQueryV5, BuildingUpgradeDefinitionResultV13, BuildingUpgradePreflightQuery, BuildingUpgradePreflightResult,
  BuildingUpgradesQuery, BuildingUpgradesResult, BuildingServiceStatusQueryV2, BuildingServiceStatusResultV3,
  NetworkEdgeQueryV2, NetworkEdgeResultV4, NetworkEdgeSearchQuery, NetworkEdgeSearchResult, NetworkLaneQuery, NetworkLaneResult,
  NetworkNodeQuery, NetworkNodeResultV3, RoadZoningPreflightQuery, RoadZoningPreflightResultV4, WorkplaceQuery, WorkplaceResultV3 } from '../../contracts/ts/index.ts';
import { entityReadBinding, readEntityQuery, requireEntityReadResult } from '../../src/host/src/game-client/entity-read-result.ts';
import { GameClientError } from '../../src/host/src/game-client/game-client.ts';
import { startHttpHost } from '../../src/host/src/mcp/transports/http.ts';
import { probeLimits } from '../../src/host/src/shared/limits.ts';

const query: NetworkEdgeQueryV2 = { scope: { instanceId: 'edge-fixture', generation: '9' },
  edge: { index: 42, version: 3 }, laneOffset: 16, zoneBlockOffset: 0 };
const sample = {
  kind: 'edge', scope: query.scope, edge: query.edge, simulationFrame: 123,
  startNode: { index: 5, version: 1 }, endNode: { index: 6, version: 2 },
  curve: { controlPoints: [[0, 0, 0], [1, 0, 0], [2, 0, 0], [3, 1, 0]], length: 3.2 },
  roadControls: [
    { endpoint: 'start', turnRestrictions: ['left'], composition: { crosswalk: true, trafficLights: false, allWayStop: true } },
    { endpoint: 'end', turnRestrictions: [], composition: null },
  ],
  laneWindow: { offset: 16, totalSlots: 40, nextOffset: 32,
    entries: [{ slot: 17, lane: { index: 80, version: 4 }, pathMethods: ['pedestrian', 'bicycle'], carUnsafe: null }] },
  zoneBlockWindow: { offset: 0, totalSlots: 20, nextOffset: 16, reason: null,
    zoningToggle: { supportedByAsset: true, enabledSides: 'left' },
    entries: [
      { slot: 0, block: { index: 93, version: 5 }, side: 'right', refreshPending: false },
      { slot: 3, block: { index: 94, version: 1 }, side: null, refreshPending: true },
    ] },
} satisfies NetworkEdgeResultV4;
const zoningQuery: RoadZoningPreflightQuery = { scope: query.scope, edge: query.edge, enabledSides: 'left' };
const noAffectedBlocks = { blockCount: 0, cellCount: 0, occupiedCellCount: 0, occupiedBlockSample: [] };
const zoningSample = {
  kind: 'zoningPreflight', scope: query.scope, edge: query.edge, simulationFrame: 123,
  startNode: sample.startNode, endNode: sample.endNode, currentEnabledSides: 'both', requestedEnabledSides: 'left',
  nativeDefinition: { state: 'prepared', reason: null },
  candidateVersion: 'a'.repeat(64), netAmount: 0,
  left: noAffectedBlocks,
  right: { blockCount: 1, cellCount: 60, occupiedCellCount: 3, occupiedBlockSample: [{ index: 93, version: 5 }] },
  entrances: { connectedBuildingCount: 1, sample: [{ index: 95, version: 4 }] },
} satisfies RoadZoningPreflightResultV4;
const nodeQuery: NetworkNodeQuery = { scope: query.scope, node: { index: 5, version: 1 }, edgeOffset: 0, laneOffset: 16 };
const nodeSample = {
  kind: 'node', scope: nodeQuery.scope, node: nodeQuery.node, simulationFrame: 123, position: [0, 0, 0],
  signalController: { phase: 'extending', groupCount: 16, currentGroup: 1, nextGroup: 16,
    levelCrossing: false, movableBridge: false, secondaryNode: false },
  edgeWindow: { offset: 0, totalSlots: 1, nextOffset: null,
    entries: [{ slot: 0, edge: query.edge, endpointRole: 'start' }] },
  laneWindow: { offset: 16, totalSlots: 17, nextOffset: null,
    entries: [{ slot: 16, lane: { index: 81, version: 2 }, pathMethods: ['road'], carUnsafe: true, master: false, virtual: null,
      startPathNode: { ownerIndex: query.edge.index, laneIndex: 3, curvePosition: 0, secondary: false },
      endPathNode: { ownerIndex: 100, laneIndex: 2, curvePosition: 0, secondary: true },
      edgeAttachments: [{ laneEndpoint: 'start', edge: query.edge, edgeEndpoint: 'start', lane: { index: 80, version: 4 } }],
      signal: { indication: 'safeStop', groups: [1] } }] },
} satisfies NetworkNodeResultV3;
const laneQuery: NetworkLaneQuery = { scope: nodeSample.scope, lane: nodeSample.laneWindow.entries[0]!.lane };
const laneSample = {
  kind: 'lane', scope: laneQuery.scope, lane: laneQuery.lane, simulationFrame: 124,
  owner: { kind: 'node', entity: nodeQuery.node }, curve: sample.curve, edgeSpan: null,
  startPathNode: nodeSample.laneWindow.entries[0]!.startPathNode,
  middlePathNode: { ownerIndex: 5, laneIndex: 9, curvePosition: 0.5, secondary: false },
  endPathNode: null, master: false, virtual: null,
  road: { unsafe: true, twoWay: false, publicOnly: true, bicyclesForbidden: false, forbidden: false,
    movements: ['uTurnRight'] },
  track: true, pedestrian: false, parking: false,
} satisfies NetworkLaneResult;

test('运输线路目录保留当前代次、实际页位置和客货配置', () => {
  const binding = entityReadBinding('transport.lines.list')!;
  const request: TransportLineListQuery = { scope: query.scope, lineOffset: 16 };
  const accepted = readEntityQuery(binding, request);
  const page = {
    kind: 'transportLines', scope: request.scope, simulationFrame: 123, offset: 16, totalSlots: 18, nextOffset: null,
    entries: [
      { slot: 16, line: { index: 52, version: 3 }, nativeLabel: 'River Ferry', number: 4, mode: 'Ferry',
        passenger: true, cargo: false, active: true, visible: false, schedule: 'dayAndNight', color: { red: 240, green: 128, blue: 32, alpha: 255 },
        waypointSlots: 4, segmentSlots: 4, registeredVehicleSlots: 0 },
      { slot: 17, line: { index: 53, version: 2 }, nativeLabel: null, number: null, mode: null,
        passenger: null, cargo: null, active: false, visible: true, schedule: 'night', color: null,
        waypointSlots: 2, segmentSlots: null, registeredVehicleSlots: null },
    ],
  } satisfies TransportLineListResultV2;
  assert.deepEqual(requireEntityReadResult(binding, accepted, page, request.scope.instanceId), page);
  for (const invalid of [
    { ...page, entries: [{ ...page.entries[0], color: { red: 256, green: 128, blue: 32, alpha: 255 } }, page.entries[1]] },
    { ...page, scope: { ...page.scope, generation: '8' } },
    { ...page, offset: 15 },
    { ...page, nextOffset: 18 },
    { ...page, entries: [page.entries[0], { ...page.entries[1], line: page.entries[0]!.line }] },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, accepted, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  }
});

test('线路途经点保留重复停靠和无法确认的原生槽位', () => {
  const binding = entityReadBinding('transport.line.waypoints.get')!;
  const request: TransportLineWaypointsQuery = { scope: query.scope, line: { index: 52, version: 3 }, waypointOffset: 0 };
  const accepted = readEntityQuery(binding, request);
  const stop = { index: 80, version: 2 };
  const arrival = { lane: { index: 75, version: 3 }, curvePosition: 0 };
  const departure = { lane: { index: 76, version: 1 }, curvePosition: 1 };
  const page = {
    kind: 'transportLineWaypoints', scope: request.scope, line: request.line, simulationFrame: 123,
    offset: 0, totalSlots: 3, nextOffset: null, entries: [
      { slot: 0, waypoint: { index: 101, version: 1 }, position: [5, 6, 7], connectionKind: 'transportStop',
        connectedEntity: stop, incomingLane: arrival, outgoingLane: departure },
      { slot: 1, waypoint: null, position: null, connectionKind: 'unresolved',
        connectedEntity: null, incomingLane: null, outgoingLane: null },
      { slot: 2, waypoint: { index: 104, version: 2 }, position: null, connectionKind: 'transportStop',
        connectedEntity: stop, incomingLane: null, outgoingLane: arrival },
    ],
  } satisfies TransportLineWaypointsResultV2;
  assert.deepEqual(requireEntityReadResult(binding, accepted, page, request.scope.instanceId), page);
  for (const invalid of [
    { ...page, line: { ...request.line, version: 4 } },
    { ...page, entries: [page.entries[0], page.entries[2], page.entries[1]] },
    { ...page, entries: [{ ...page.entries[0], connectedEntity: null }, ...page.entries.slice(1)] },
    { ...page, entries: [page.entries[0], { ...page.entries[1], position: [3, 4, 5] }, page.entries[2]] },
    { ...page, entries: [page.entries[0], { ...page.entries[1], incomingLane: arrival }, page.entries[2]] },
    { ...page, entries: [{ ...page.entries[0], outgoingLane: { ...departure, curvePosition: 1.5 } }, ...page.entries.slice(1)] },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, accepted, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  }
});

test('线路路段保留闭环方向与原生寻路状态', () => {
  const binding = entityReadBinding('transport.line.segments.get')!;
  const request: TransportLineSegmentsQuery = { scope: query.scope, line: { index: 52, version: 3 }, segmentOffset: 1 };
  const accepted = readEntityQuery(binding, request);
  const row = { slot: 1, segment: { index: 94, version: 2 }, startWaypoint: { index: 104, version: 2 },
    endWaypoint: { index: 101, version: 1 }, pathState: 'pending', pathFlags: 1, pathSlots: 5 } as const;
  const page = { kind: 'transportLineSegments', scope: request.scope, line: request.line, simulationFrame: 123,
    offset: 1, totalSlots: 2, nextOffset: null, entries: [row] } satisfies TransportLineSegmentsResult;
  assert.deepEqual(requireEntityReadResult(binding, accepted, page, request.scope.instanceId), page);
  for (const invalid of [
    { ...page, line: { ...page.line, version: 4 } },
    { ...page, entries: [{ ...row, segment: null }] },
    { ...page, entries: [{ ...row, pathState: 'available', pathSlots: 0 }] },
    { ...page, entries: [{ ...row, pathFlags: null }] },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, accepted, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  }
});

test('路段路径查询保留反向坐标、重复目标和缺失槽', () => {
  const binding = entityReadBinding('transport.segment.path.get')!;
  const request: TransportSegmentPathQuery = { scope: query.scope, segment: { index: 94, version: 2 }, page: null };
  const accepted = readEntityQuery(binding, request);
  const lane = { index: 50, version: 4 };
  const page = {
    kind: 'transportSegmentPath', scope: request.scope, segment: request.segment, line: { index: 52, version: 3 },
    simulationFrame: 123, pathState: 'stale', pathFlags: 4, pathRevision: 'a'.repeat(80),
    offset: 0, totalSlots: 3, nextOffset: null, entries: [
      { slot: 0, target: lane, targetKind: 'lane', targetDelta: [0.875, 0.125], flags: 16 },
      { slot: 1, target: null, targetKind: 'unresolved', targetDelta: null, flags: 0 },
      { slot: 2, target: lane, targetKind: 'lane', targetDelta: [0.25, 0.75], flags: 0 },
    ],
  } satisfies TransportSegmentPathResult;
  assert.deepEqual(requireEntityReadResult(binding, accepted, page, request.scope.instanceId), page);
  const next = readEntityQuery(binding, { ...request, page: { offset: 16, pathRevision: page.pathRevision } });
  const last = { ...page, offset: 16, totalSlots: 19, entries: page.entries.map(row => ({ ...row, slot: row.slot + 16 })) };
  assert.deepEqual(requireEntityReadResult(binding, next, last), last);
  assert.throws(() => requireEntityReadResult(binding, next, { ...last, pathRevision: 'b'.repeat(80) }),
    error => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  for (const invalid of [
    { ...page, segment: { ...page.segment, version: 3 } },
    { ...page, pathFlags: null },
    { ...page, pathRevision: 'short' },
    { ...page, entries: [{ ...page.entries[0], target: null }, ...page.entries.slice(1)] },
    { ...page, entries: [page.entries[0], page.entries[2]] },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, accepted, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  }
});

test('站点关联保留接入锚点、重复停靠、未确认的反向登记与当前装卸', () => {
  const binding = entityReadBinding('transport.stop.lines.get')!;
  const request: TransportStopLinesQuery = { scope: query.scope, stop: { index: 76, version: 5 }, routeOffset: 0 };
  const accepted = readEntityQuery(binding, request);
  const line = { index: 52, version: 3 };
  const page = {
    kind: 'transportStopLines', scope: request.scope, stop: request.stop, simulationFrame: 123,
    access: { kind: 'anchored', target: { index: 24, version: 6 }, targetKind: 'pedestrianLane', curvePosition: 0.375 },
    boarding: { kind: 'active', vehicle: { index: 11, version: 4 }, service: 'cargo' },
    offset: 0, totalSlots: 3, nextOffset: null, entries: [
      { slot: 0, line, waypoint: { index: 83, version: 3 }, waypointSlot: 2, reason: null },
      { slot: 1, line: null, waypoint: null, waypointSlot: null, reason: 'STOP_ASSOCIATION_CHANGED' },
      { slot: 2, line, waypoint: { index: 95, version: 8 }, waypointSlot: 6, reason: null },
    ],
  } satisfies TransportStopLinesResultV3;
  assert.deepEqual(requireEntityReadResult(binding, accepted, page, request.scope.instanceId), page);
  const withoutAccess = { ...page, access: { kind: "unavailable", reason: "SOURCE_BUSY" } };
  assert.deepEqual(requireEntityReadResult(binding, accepted, withoutAccess, request.scope.instanceId), withoutAccess);
  for (const boarding of [{ kind: 'none' }, { kind: 'unavailable', reason: 'BOARDING_TARGET_UNCONFIRMED' }]) {
    const sampled = { ...page, boarding };
    assert.deepEqual(requireEntityReadResult(binding, accepted, sampled, request.scope.instanceId), sampled);
  }
  for (const invalid of [
    { ...page, stop: { ...page.stop, version: 6 } },
    { ...page, access: { ...page.access, curvePosition: 1.5 } },
    { ...page, access: { ...page.access, targetKind: 'verifiedTransfer' } },
    { ...page, boarding: { ...page.boarding, service: 'testing' } },
    { ...page, boarding: { kind: 'none', vehicle: page.boarding.vehicle } },
    { ...page, entries: [page.entries[0], { ...page.entries[1], line }, page.entries[2]] },
    { ...page, entries: [{ ...page.entries[0], waypointSlot: null }, ...page.entries.slice(1)] },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, accepted, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  }
});

test('原生客货线路模式保留配置、登记和解锁的独立事实', () => {
  const binding = entityReadBinding('transport.line.modes.list')!;
  const request: TransportLineModesQueryV2 = { scope: query.scope, modeOffset: 16 };
  const accepted = readEntityQuery(binding, request);
  const page = {
    kind: 'transportLineModes', scope: request.scope, simulationFrame: 123,
    offset: 16, totalSlots: 21, nextOffset: null, lineAssetOffset: 0, entries: [
      { slot: 16, mode: 'Ferry', service: 'passenger', registeredLinePrefab: true, locked: false, lineAssetCount: 1,
        lineAssets: [{ index: 35, version: 1, nativeId: 'TransportLinePrefab/Ferry', locked: false, snapDistance: 18.5 }] },
      { slot: 17, mode: 'Train', service: 'passenger', registeredLinePrefab: true, locked: true, lineAssetCount: 5,
        lineAssets: [41, 42, 43, 44].map(index => ({ index, version: 1, nativeId: null, locked: true, snapDistance: 25 })) },
      { slot: 18, mode: 'Train', service: 'cargo', registeredLinePrefab: true, locked: true, lineAssetCount: 1,
        lineAssets: [{ index: 46, version: 1, nativeId: null, locked: true, snapDistance: null }] },
      { slot: 19, mode: 'Rocket', service: 'cargo', registeredLinePrefab: false, locked: null, lineAssetCount: 0, lineAssets: [] },
      { slot: 20, mode: null, service: 'cargo', registeredLinePrefab: null, locked: null, lineAssetCount: null, lineAssets: [] },
    ],
  } satisfies TransportLineModesResultV2;
  assert.deepEqual(requireEntityReadResult(binding, accepted, page, request.scope.instanceId), page);
  const next = readEntityQuery(binding, { ...request, lineAssetOffset: 4 });
  const nextPage = { ...page, lineAssetOffset: 4, entries: page.entries.map(row => ({ ...row,
    lineAssets: row.slot === 17 ? [{ index: 45, version: 1, nativeId: null, locked: true, snapDistance: 25 }] : [],
  })) };
  assert.deepEqual(requireEntityReadResult(binding, next, nextPage, request.scope.instanceId), nextPage);
  assert.throws(() => requireEntityReadResult(binding, accepted, nextPage, request.scope.instanceId),
    (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  for (const invalid of [
    { ...page, scope: { ...page.scope, generation: '8' } },
    { ...page, entries: page.entries.slice(1) },
    { ...page, entries: [...page.entries.slice(0, 4), { ...page.entries[4], registeredLinePrefab: false }] },
    { ...page, entries: [{ ...page.entries[0], lineAssetCount: 2 }, ...page.entries.slice(1)] },
    { ...page, entries: [page.entries[0], { ...page.entries[1], lineAssets: Array(4).fill(page.entries[1]!.lineAssets[0]) },
      ...page.entries.slice(2)] },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, accepted, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  }
});

test('线路车型和实际车辆分别回读，登记过期的车辆不携带活动状态', () => {
  const binding = entityReadBinding('transport.line.vehicles.get')!;
  const request: TransportLineVehiclesQuery = {
    scope: query.scope, line: { index: 52, version: 3 }, view: 'selection', vehicleOffset: 0,
  };
  const accepted = readEntityQuery(binding, request);
  const base = { scope: request.scope, line: request.line, simulationFrame: 123, offset: 0, totalSlots: 2, nextOffset: null };
  const primary = { state: 'resolved', prefab: { index: 31, version: 2 }, nativeId: 'TrainPrefab/Freight Engine' } as const;
  const unset = { state: 'unset', prefab: null, nativeId: null } as const;
  const selection = {
    ...base, kind: 'transportVehicleSelection', entries: [
      { slot: 0, primary, secondary: unset },
      { slot: 1, primary: unset, secondary: { state: 'unresolved', prefab: null, nativeId: null } },
    ],
  } satisfies TransportLineVehiclesResult;
  assert.deepEqual(requireEntityReadResult(binding, accepted, selection, request.scope.instanceId), selection);
  const fleet = {
    ...base, kind: 'transportVehicles', entries: [
      { slot: 0, vehicle: { index: 115, version: 4 }, model: primary, passengerActivity: null,
        cargoActivity: { enRoute: true, arriving: false, boarding: false, returning: false, leavingLine: false, testing: true },
        navigation: { kind: 'observed', pathState: 'pending', target: { index: 45, version: 2 },
          waypointSlot: 2, connectedStop: { index: 46, version: 1 } }, reason: null },
      { slot: 1, vehicle: null, model: null, passengerActivity: null, cargoActivity: null, navigation: null,
        reason: 'VEHICLE_ROUTE_CHANGED' },
    ],
  } satisfies TransportLineVehiclesResult;
  const registered = readEntityQuery(binding, { ...request, view: 'registered' });
  assert.deepEqual(requireEntityReadResult(binding, registered, fleet, request.scope.instanceId), fleet);
  const loadRequest = readEntityQuery(binding, { ...request, view: 'load' });
  const load = { ...fleet, entries: [
    { ...fleet.entries[0]!, load: { kind: 'observed', unit: 'resourceUnits', onboard: 0, capacity: 240 } },
    fleet.entries[1]!,
  ] } satisfies TransportLineVehiclesResult;
  assert.deepEqual(requireEntityReadResult(binding, loadRequest, load, request.scope.instanceId), load);
  const busy = { ...fleet, entries: [
    { ...fleet.entries[0]!, load: { kind: 'unavailable', reason: 'SOURCE_BUSY' } },
    fleet.entries[1]!,
  ] } satisfies TransportLineVehiclesResult;
  assert.deepEqual(requireEntityReadResult(binding, loadRequest, busy, request.scope.instanceId), busy);
  assert.throws(() => requireEntityReadResult(binding, loadRequest, fleet, request.scope.instanceId),
    (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  for (const invalid of [
    load,
    selection,
    { ...fleet, line: { ...fleet.line, version: 4 } },
    { ...fleet, entries: [{ ...fleet.entries[0], model: unset }, fleet.entries[1]] },
    { ...fleet, entries: [{ ...fleet.entries[0]!, navigation: null }, fleet.entries[1]] },
    { ...fleet, entries: [
      { ...fleet.entries[0]!, navigation: { ...fleet.entries[0]!.navigation, waypointSlot: null } }, fleet.entries[1],
    ] },
    { ...fleet, entries: [fleet.entries[0], { ...fleet.entries[1], cargoActivity: fleet.entries[0]!.cargoActivity }] },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, registered, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  }
});

test('车型资格绑定确切线路、栏位与页，缺少车辆段时保留零值', () => {
  const binding = entityReadBinding('transport.line.vehicle-options.get')!;
  const request: TransportLineVehicleOptionsQuery = {
    scope: query.scope, line: { index: 52, version: 3 }, column: 'secondary', optionOffset: 16,
  };
  const accepted = readEntityQuery(binding, request);
  const page = {
    kind: 'transportVehicleOptions', scope: request.scope, line: request.line, column: request.column,
    mode: 'Train', service: 'cargo', simulationFrame: 123, matchingDepots: 2, depotFuel: true,
    depotElectricity: false, offset: 16, totalSlots: 18, nextOffset: null, selectionVersion: 'a'.repeat(64), entries: [
      { slot: 16, state: 'locked', prefab: { index: 5, version: 1 }, nativeId: 'TrainPrefab/Carriage',
        passengerCapacity: 0, cargoCapacity: 64 },
      { slot: 17, state: 'unresolved', prefab: null, nativeId: null, passengerCapacity: null, cargoCapacity: null },
    ],
  } satisfies TransportLineVehicleOptionsResultV3;
  assert.deepEqual(requireEntityReadResult(binding, accepted, page, request.scope.instanceId), page);
  const empty = { ...page, matchingDepots: 0, depotFuel: false, offset: 0, totalSlots: 0, entries: [] };
  assert.deepEqual(requireEntityReadResult(binding, { ...request, optionOffset: 0 }, empty, request.scope.instanceId), empty);
  for (const invalid of [
    { ...page, column: 'primary' },
    { ...page, line: { ...page.line, version: 4 } },
    { ...page, totalSlots: 19 },
    { ...page, matchingDepots: 0 },
    { ...page, selectionVersion: 'g'.repeat(64) },
    { ...page, entries: [page.entries[0], { ...page.entries[1], state: 'available' }] },
    { ...page, entries: [page.entries[0], { ...page.entries[1], passengerCapacity: 0 }] },
    { ...page, entries: [{ ...page.entries[0], cargoCapacity: -1 }, page.entries[1]] },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, accepted, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  }
});

test('线路设置保留当前免票、待生效的政策与独立配车调节', () => {
  const binding = entityReadBinding('transport.line.settings.get')!;
  const request: TransportLineSettingsQueryV2 = { scope: query.scope, line: { index: 52, version: 3 } };
  const accepted = readEntityQuery(binding, request);
  const result = {
    kind: 'transportLineSettings', scope: request.scope, line: request.line, simulationFrame: 123,
    active: true, schedule: 'day',
    ticket: { availability: 'available', effectiveAmount: 0, policy: {
      active: true, adjustment: 3, unit: 'money', minimum: 0, maximum: 10, step: 1, defaultAdjustment: 0,
    } },
    vehiclePolicy: { active: false, adjustment: null, unit: 'percentage', minimum: -50, maximum: 50, step: 1, defaultAdjustment: 0 },
    allocation: null,
  } satisfies TransportLineSettingsResultV2;
  assert.deepEqual(requireEntityReadResult(binding, accepted, result, request.scope.instanceId), result);
  const cargo = { ...result, ticket: { availability: 'cargoLine', effectiveAmount: null, policy: null } };
  assert.deepEqual(requireEntityReadResult(binding, accepted, cargo, request.scope.instanceId), cargo);
  const allocationQuery = readEntityQuery(binding, { ...request, includeAllocation: true });
  const allocation = { ...result, allocation: { kind: 'observed', configured: 4, minimum: 2, maximum: 9 } };
  const missing = { ...result, allocation: { kind: 'unavailable', reason: 'ROUTE_PATH_UNCONFIRMED' } };
  assert.deepEqual(requireEntityReadResult(binding, allocationQuery, allocation, request.scope.instanceId), allocation);
  assert.deepEqual(requireEntityReadResult(binding, allocationQuery, missing, request.scope.instanceId), missing);
  for (const invalid of [result, { ...allocation, allocation: { ...allocation.allocation, minimum: 10 } }])
    assert.throws(() => requireEntityReadResult(binding, allocationQuery, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  for (const invalid of [
    allocation,
    { ...result, line: { ...result.line, version: 4 } },
    { ...result, ticket: { ...result.ticket, policy: null } },
    { ...cargo, ticket: { ...cargo.ticket, effectiveAmount: 0 } },
    { ...result, vehiclePolicy: { ...result.vehiclePolicy, minimum: 51 } },
    { ...result, vehiclePolicy: { ...result.vehiclePolicy, active: true } },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, accepted, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  }
});


test('线路站点目录保留确切设施、原生用途和零候客数', () => {
  const binding = entityReadBinding('transport.stops.list')!;
  const request = readEntityQuery(binding, { scope: query.scope, stopOffset: 16 });
  const row = { slot: 16, stop: { index: 55, version: 4 }, owner: { index: 66, version: 2 },
    station: { kind: 'facility', facility: { index: 71, version: 3 } },
    position: [12, 2, -14], mode: 'Train', passenger: true, cargo: false, waitingPassengers: 0, registeredWaypointSlots: 0 };
  const result = { kind: 'transportStops', scope: query.scope, simulationFrame: 12, offset: 16, totalSlots: 17,
    nextOffset: null, entries: [row] };
  assert.deepEqual(requireEntityReadResult(binding, request, result), result);
  assert.throws(() => requireEntityReadResult(binding, request, { ...result, scope: { ...query.scope, generation: '8' } }), GameClientError);
  assert.throws(() => requireEntityReadResult(binding, request, { ...result, entries: [{ ...row, passenger: null }] }), GameClientError);
  const unconfirmed = { ...result, entries: [{ ...row, station: { kind: 'unconfirmed' } }] };
  assert.deepEqual(requireEntityReadResult(binding, request, unconfirmed), unconfirmed);
  assert.throws(() => requireEntityReadResult(binding, request, { ...result, entries: [{ ...row, station: { ...row.station, kind: 'none' } }] }), GameClientError);
});

test('外联目录保留原生运输方式、站点和所附原版路网节点', () => {
  const binding = entityReadBinding('transport.outside.list')!;
  const request = readEntityQuery(binding, { scope: query.scope, offset: 16 });
  const row = { slot: 16, connection: { index: 101, version: 4 }, networkNode: { index: 103, version: 9 },
    modes: ['rail', 'ship'], position: [1000, 10, 128], lineStop: true };
  const result = { kind: 'transportOutside', scope: query.scope, simulationFrame: 14, offset: 16, totalSlots: 17,
    nextOffset: null, entries: [row] };
  assert.deepEqual(requireEntityReadResult(binding, request, result), result);
  const withoutModes = { ...result, entries: [{ ...row, modes: null }] };
  assert.deepEqual(requireEntityReadResult(binding, request, withoutModes), withoutModes);
  for (const invalid of [
    { ...result, offset: 15 },
    { ...result, entries: [{ ...row, modes: ['rail', 'rail'] }] },
    { ...result, entries: [{ ...row, modes: ['electricity'] }] },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, request, invalid), GameClientError);
  }
});

test('线路预检回读原站序、重复停靠和闭环相邻距离', () => {
  const binding = entityReadBinding('transport.route.preflight')!;
  const first = { index: 31, version: 1 }, closed = { index: 48, version: 2 }, third = { index: 62, version: 3 };
  const request: TransportRoutePreflightQuery = { scope: query.scope, lineAsset: { index: 111, version: 2 },
    service: 'passenger', stops: [first, closed, first, third] };
  const frozen = readEntityQuery(binding, request);
  const result = { kind: 'transportRoutePreflight', scope: request.scope, lineAsset: request.lineAsset,
    service: request.service, simulationFrame: 123, mode: 'Bus', minimumWaypointDistance: 20,
    stops: [
      { slot: 0, stop: first, issue: null, position: { x: 1, y: 2, z: 3 }, nextDistance: 10, nextRepeatsStop: false, nextMeetsMinimumDistance: false },
      { slot: 1, stop: closed, issue: 'STOP_CLOSED', position: { x: 11, y: 2, z: 3 }, nextDistance: 10, nextRepeatsStop: false, nextMeetsMinimumDistance: false },
      { slot: 2, stop: first, issue: null, position: { x: 1, y: 2, z: 3 }, nextDistance: 20, nextRepeatsStop: false, nextMeetsMinimumDistance: true },
      { slot: 3, stop: third, issue: null, position: { x: 21, y: 2, z: 3 }, nextDistance: 20, nextRepeatsStop: false, nextMeetsMinimumDistance: true },
    ] } satisfies TransportRoutePreflightResultV3;
  assert.deepEqual(requireEntityReadResult(binding, frozen, result), result);
  assert.throws(() => requireEntityReadResult(binding, frozen, { ...result,
    stops: [result.stops[0], result.stops[2], result.stops[1], result.stops[3]] }), GameClientError);
  assert.throws(() => requireEntityReadResult(binding, frozen, { ...result,
    stops: [...result.stops.slice(0, 3), { ...result.stops[3], nextDistance: null }] }), GameClientError);
  assert.throws(() => requireEntityReadResult(binding, frozen, { ...result,
    stops: [...result.stops.slice(0, 3), { ...result.stops[3], nextMeetsMinimumDistance: false }] }), GameClientError);
  const unlocated = { ...result, stops: [
    ...result.stops.slice(0, 2),
    { ...result.stops[2], nextDistance: null, nextMeetsMinimumDistance: null },
    { ...result.stops[3], position: null, issue: 'STOP_POSITION_UNAVAILABLE', nextDistance: null, nextMeetsMinimumDistance: null },
  ] };
  assert.deepEqual(requireEntityReadResult(binding, frozen, unlocated), unlocated);

  const otherVersion = { ...first, version: 7 };
  const repeatedRequest = { ...request, stops: [first, first, otherVersion, third, first] };
  const repeatedQuery = readEntityQuery(binding, repeatedRequest);
  const repeatedResult = { ...result, stops: repeatedRequest.stops.map((stop, slot) => ({
    slot, stop, issue: 'STOP_POSITION_UNAVAILABLE' as const, position: null, nextDistance: null,
    nextMeetsMinimumDistance: null, nextRepeatsStop: slot === 0 || slot === 4,
  })) };
  assert.deepEqual(requireEntityReadResult(binding, repeatedQuery, repeatedResult), repeatedResult);
  assert.throws(() => requireEntityReadResult(binding, repeatedQuery, { ...repeatedResult, stops: repeatedResult.stops.map(
    (stop, slot) => slot === 1 ? { ...stop, nextRepeatsStop: true } : stop) }), GameClientError);
});

test('出租车候客点保留零候车数、起步费和待确认车辆请求', () => {
  const binding = entityReadBinding('transport.taxi.stands.list')!;
  const request: TransportTaxiStandsQuery = { scope: query.scope, standOffset: 0 };
  const accepted = readEntityQuery(binding, request);
  const page = {
    kind: 'taxiStands', scope: request.scope, simulationFrame: 123,
    offset: 0, totalSlots: 2, nextOffset: null, entries: [
      { slot: 0, stand: { index: 39, version: 2 }, owner: { index: 31, version: 1 }, position: [10, 5, -13],
        waitingPassengers: 0, startingFare: 4, needsVehicles: true, registeredVehicleSlots: 0, dispatchRequestSlots: 0,
        requestState: 'registered', request: { index: 59, version: 5 } },
      { slot: 1, stand: { index: 40, version: 7 }, owner: null, position: null, waitingPassengers: null,
        startingFare: 0, needsVehicles: false, registeredVehicleSlots: null, dispatchRequestSlots: null,
        requestState: 'unresolved', request: null },
    ],
  } satisfies TransportTaxiStandsResult;
  assert.deepEqual(requireEntityReadResult(binding, accepted, page, request.scope.instanceId), page);
  for (const invalid of [
    { ...page, scope: { ...page.scope, generation: '8' } },
    { ...page, entries: [{ ...page.entries[0], request: null }, page.entries[1]] },
    { ...page, entries: [page.entries[0], { ...page.entries[1], stand: { ...page.entries[1]?.stand, index: 39 } }] },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, accepted, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  }
});

test('自动建造的参数页只能来自同一设计、步骤和控件，不能静默截断', () => {
  const binding = entityReadBinding('mods.placemaker.get')!;
  const request = readEntityQuery(binding, { scope: query.scope,
    topic: { kind: 'options', path: '0/2', controlId: 'theme', page: { offset: 6, revision: 18 } } });
  const page = { scope: query.scope, kind: 'options', path: '0/2', controlId: 'theme',
    offset: 6, total: 7, revision: 18, next: null, entries: [{ value: 'pine', labelKey: null, retired: false }] };
  const check = (value: unknown) => requireEntityReadResult(binding, request, value, query.scope.instanceId);
  assert.deepEqual(check(page), page);
  for (const bad of [{ path: '0/1' }, { revision: 19 }, { controlId: 'trees' }, { entries: [] }, { total: 8 }])
    assert.throws(() => check({ ...page, ...bad }),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
});

test('自动建造的独立道路按施工次数回查，拒绝串批、重复边和未发布的连接', () => {
  const binding = entityReadBinding('mods.placemaker.get')!;
  const request = readEntityQuery(binding, { scope: query.scope, topic: { kind: 'networks', build: 3, page: null } });
  const road = { ref: { index: 43, version: 8 }, published: true, linked: true };
  const page = { scope: query.scope, kind: 'networks', offset: 0, total: 1, revision: 3, next: null, entries: [road] };
  const check = (value: unknown) => requireEntityReadResult(binding, request, value, query.scope.instanceId);
  assert.deepEqual(check(page), page);
  for (const bad of [{ revision: 4 }, { entries: [{ ...road, published: false }] }, { total: 2, entries: [road, road] }])
    assert.throws(() => check({ ...page, ...bad }),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
});

test('路端页必须属于请求中的节点版本，网络工具的提交许可不能来自空预览', () => {
  const node = { index: 59, version: 3 };
  const ends = entityReadBinding('mods.nodes.get')!;
  const request = readEntityQuery(ends, { scope: query.scope, topic: { kind: 'ends', node, page: null } });
  const page = { scope: query.scope, kind: 'ends', node, digest: 'a'.repeat(64), offset: 0, total: 0, revision: 1, next: null, entries: [] };
  assert.deepEqual(requireEntityReadResult(ends, request, page, query.scope.instanceId), page);
  assert.throws(() => requireEntityReadResult(ends, request, { ...page, node: { ...node, version: 4 } },
    query.scope.instanceId), (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  assert.throws(() => requireEntityReadResult(ends, request, { ...page, digest: 'x'.repeat(64) },
    query.scope.instanceId), (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  const network = entityReadBinding('mods.networks.get')!;
  const preview = readEntityQuery(network, { scope: query.scope, topic: { kind: 'preview', page: null } });
  const result = { kind: 'preview', scope: query.scope, offset: 0, total: 0, entries: [], revision: 2,
    next: null, digest: 'a'.repeat(64), cost: 0, ready: false, reason: 'NETWORK_PREVIEW_EMPTY' };
  assert.deepEqual(requireEntityReadResult(network, preview, result, query.scope.instanceId), result);
  for (const patch of [{ ready: true, reason: null }, { reason: null }])
    assert.throws(() => requireEntityReadResult(network, preview, { ...result, ...patch },
      query.scope.instanceId), (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
});

test('连接切线必须携带当前控制柄、轴向和原点，不能授权隐藏参数', () => {
  const network = entityReadBinding('mods.networks.get')!;
  const { scope } = query;
  const request = readEntityQuery(network, { scope, topic: { kind: 'parameters', page: null } });
  const handle = { ref: { index: 70, version: 9 }, value: { x: 27, y: 0, z: 4 },
    origin: { x: 17, y: 0, z: 4 }, axis: { x: 1, y: 0, z: 0 } };
  const row = { key: 'connect.curveStartControlPointPosition', type: 'axis', handle,
    name: null, visible: true, editable: true, persistent: false, number: null, value: null,
    scale: null, minimum: null, maximum: null, asset: null };
  const result = { kind: 'parameters', scope, offset: 0, revision: 2, total: 1, next: null, entries: [row] };
  assert.deepEqual(requireEntityReadResult(network, request, result, scope.instanceId), result);
  for (const patch of [{ visible: false }, { handle: null }, { handle: { ...handle, origin: null } },
    { handle: { ...handle, axis: null } }, { type: 'position' }])
    assert.throws(() => requireEntityReadResult(network, request, { ...result, entries: [{ ...row, ...patch }] },
      scope.instanceId), (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
});

test('Anarchy 道路升级不能把另一侧或当前不可用的选项报告为已启用', () => {
  const binding = entityReadBinding('mods.anarchy.get')!;
  const { scope } = query;
  const request = readEntityQuery(binding, { scope, topic: { kind: 'upgrades', channel: 'left', page: null } });
  const row = { name: 'Trees', available: true, enabled: true };
  const result = { kind: 'upgrades', channel: 'left', digest: 'd'.repeat(64), scope,
    offset: 0, revision: 4, total: 1, next: null, entries: [row] };
  assert.deepEqual(requireEntityReadResult(binding, request, result, scope.instanceId), result);
  for (const patch of [{ channel: 'right' }, { entries: [{ ...row, available: false }] }])
    assert.throws(() => requireEntityReadResult(binding, request, { ...result, ...patch }, scope.instanceId),
      (e: unknown) => e instanceof GameClientError && e.code === 'INVALID_GAME_RESULT');
});

test('拆除预览区分当前移除和后续抑制，拒绝错误对象或漏掉抑制范围的回包', () => {
  const binding = entityReadBinding('mods.bulldozer.get')!;
  const { scope } = query;
  const owner = { index: 12, version: 4 }, ref = { index: 15, version: 5 }, prefab = { index: 400, version: 1 };
  const request = readEntityQuery(binding, { scope, topic: { kind: 'preview', ref, page: null } });
  const result = { kind: 'preview', ref, owner, selection: 'Matching', cost: 0, refund: 0, suppressed: 1,
    digest: 'b'.repeat(64), ready: true, reason: null, scope, offset: 0, revision: 3, total: 2, next: null,
    entries: [{ ref: prefab, role: 'suppress', category: 'prefab', prefab, cost: 0 },
      { ref, role: 'remove', category: 'Props', prefab, cost: 0 }] };
  assert.deepEqual(requireEntityReadResult(binding, request, result, scope.instanceId), result);
  for (const patch of [{ ref: owner }, { suppressed: 106 }, { ready: false }])
    assert.throws(() => requireEntityReadResult(binding, request, { ...result, ...patch }, scope.instanceId),
      (e: unknown) => e instanceof GameClientError && e.code === 'INVALID_GAME_RESULT');
});

test('订阅资产的局部道路几何和实建预览分别核对来源、顶点与选择票据', () => {
  const binding = entityReadBinding('mods.placement.get')!;
  const { scope } = query;
  const ref = { index: 51, version: 1 }, prefab = { index: 61, version: 3 };
  const position = { x: 8, y: 0, z: 12 };
  const parts = readEntityQuery(binding, { scope, topic: { kind: 'parts', ref, page: null } });
  const entry = { slot: 0, prefab, name: 'Ramp', type: 'network', flags: 'None', start: 0, end: 1,
    snapStart: true, snapEnd: false, heading: null, geometry: [0, 1, 2, 3].map(y => ({ ...position, y })) };
  const page = { scope, offset: 0, total: 1, revision: 3, next: null };
  const result = { kind: 'parts', ref, ...page, entries: [entry] };
  const invalid = (e: unknown) => e instanceof GameClientError && e.code === 'INVALID_GAME_RESULT';
  assert.deepEqual(requireEntityReadResult(binding, parts, result, scope.instanceId), result);
  for (const patch of [{ ref: prefab }, { entries: [{ ...entry, geometry: entry.geometry.slice(1) }] }])
    assert.throws(() => requireEntityReadResult(binding, parts, { ...result, ...patch }, scope.instanceId), invalid);
  const selection = 'b'.repeat(32);
  const preview = readEntityQuery(binding, { scope, topic: { kind: 'preview', selection, page: null } });
  const row = { ref, prefab, original: null, type: 'decal', name: 'logo', flags: 'Create', start: null, end: null,
    owner: null, geometry: [position], heading: 15, cost: 0, error: false };
  const draft = { kind: 'preview', ...page, selection, prefab, digest: 'd'.repeat(64), ready: true,
    reason: null, cost: 0, refund: 0, target: { position, heading: 15, elevation: 0 }, entries: [row] };
  assert.deepEqual(requireEntityReadResult(binding, preview, draft, scope.instanceId), draft);
  for (const patch of [{ selection: 'a'.repeat(32) }, { entries: [{ ...row, error: true }] }])
    assert.throws(() => requireEntityReadResult(binding, preview, { ...draft, ...patch }, scope.instanceId), invalid);
});

test('Road Builder 预览的单段、共享模板和端点须与直接变更范围一致', () => {
  const binding = entityReadBinding('mods.builder.get')!;
  const { scope } = query;
  const source = { index: 40, version: 2 }, prefab = { index: 88, version: 1 };
  const start = { index: 12, version: 1 }, end = { index: 13, version: 1 };
  const request = readEntityQuery(binding, { scope, topic: { kind: 'impact', page: null } });
  const row = { prefab, ref: source, role: 'direct', start, end, width: 16, lanes: 8, blocks: 2 };
  const result = { kind: 'impact', scope, source, mode: 'derive', draft: 'f'.repeat(64), digest: 'a'.repeat(64),
    instances: 1, refresh: 4, ready: true, reason: null, offset: 0, total: 3, revision: 2, next: null,
    entries: [row, ...[start, end].map(ref => ({ ...row, ref, role: 'endpoint', start: null, end: null, width: null }))] };
  assert.deepEqual(requireEntityReadResult(binding, request, result, scope.instanceId), result);
  const shared = { ...result, mode: 'editTemplate', source: prefab };
  assert.deepEqual(requireEntityReadResult(binding, request, shared, scope.instanceId), shared);
  for (const patch of [{ instances: 2 }, { mode: 'newTemplate' }, { mode: 'editTemplate' }, { source: end }])
    assert.throws(() => requireEntityReadResult(binding, request, { ...result, ...patch }, scope.instanceId),
      (e: unknown) => e instanceof GameClientError && e.code === 'INVALID_GAME_RESULT');
});

test('Move It 选择和预览绑定对象版本，关联道路没有独立平移目标', () => {
  const binding = entityReadBinding('mods.move.get')!;
  const { scope } = query;
  const ref = { index: 32, version: 2 };
  const pose = { x: 2, y: 5.5, z: 1, heading: 0 };
  const item = { ref, identity: 'Node', pose, prefab: null, selected: true, selectable: true, reason: null };
  const request = readEntityQuery(binding, { scope, topic: { kind: 'inspect', ref } });
  const invalid = (e: unknown) => e instanceof GameClientError && e.code === 'INVALID_GAME_RESULT';
  assert.throws(() => requireEntityReadResult(binding, request, {
    scope, kind: 'inspect', item: { ...item, ref: { ...ref, version: 3 } },
  }, scope.instanceId), invalid);
  const motion = { kind: 'transform', x: 0.5, y: 0, z: 0, degrees: 0 };
  const preview = readEntityQuery(binding, { scope, topic: { kind: 'preview', motion, page: null } });
  const result = { kind: 'preview', digest: 'a'.repeat(64), selection: 'e'.repeat(64), ready: true, reason: null,
    scope, total: 2, offset: 0, next: null, revision: 1, entries: [
      { ref, prefab: null, identity: 'Node', role: 'selected', origin: pose, predicted: { ...pose, x: 2.5 }, lanes: 2, related: null },
      { ref: { index: 71, version: 1 }, prefab: null, identity: 'Segment', role: 'connected',
        origin: { ...pose, x: 11, heading: null }, predicted: null, lanes: 4, related: ref },
    ] };
  assert.deepEqual(requireEntityReadResult(binding, preview, result, scope.instanceId), result);
  assert.throws(() => requireEntityReadResult(binding, preview, {
    ...result, entries: result.entries.map(row => ({ ...row, predicted: null })),
  }, scope.instanceId), invalid);
  const compound = { ...result, entries: [
    { ...result.entries[0]!, identity: 'Prop' },
    { ...result.entries[1]!, identity: 'Surface', role: 'child', lanes: 0, predicted: { ...pose, x: 11.5, heading: null } },
  ] };
  assert.deepEqual(requireEntityReadResult(binding, preview, compound, scope.instanceId), compound);
  const child = compound.entries[1]!;
  for (const patch of [{ related: null }, { related: child.ref }, { origin: null }, { role: 'connected' }])
    assert.throws(() => requireEntityReadResult(binding, preview, {
      ...compound, entries: [compound.entries[0], { ...child, ...patch }],
    }, scope.instanceId), invalid);
});

test('Traffic 的连接页只属于所选版本的路口，预览必须绑定工具会话', () => {
  const binding = entityReadBinding('mods.traffic.get')!;
  const { scope } = query;
  const node = { index: 78, version: 3 };
  const request = readEntityQuery(binding, { scope, topic: { kind: 'links', node, page: { offset: 6, revision: 7 } } });
  const data = { kind: 'links', scope, node, offset: 6, total: 7, revision: 7, next: null, entries: [
    { source: { index: 25, version: 2 }, target: null, from: { index: 79, version: 6 }, to: { index: 87, version: 1 },
      sourceLane: 2, targetLane: 3, method: 'Road', unsafe: false, forbidden: true },
  ] };
  assert.deepEqual(requireEntityReadResult(binding, request, data, scope.instanceId), data);
  const invalid = (e: unknown) => e instanceof GameClientError && e.code === 'INVALID_GAME_RESULT';
  for (const override of [{ node: { ...node, version: 4 } }, { revision: 8 }])
    assert.throws(() => requireEntityReadResult(binding, request, { ...data, ...override }, scope.instanceId), invalid);
  const state = readEntityQuery(binding, { scope, topic: { kind: 'state' } });
  assert.throws(() => requireEntityReadResult(binding, state, {
    kind: 'state', scope, node, active: true, ticket: null, mode: 'Priorities', phase: 'ChangingPriority', allowed: true,
    priority: 'Yield', overlay: 'Lane', modifiers: null, preview: 'ResetToVanilla', source: null, target: null,
    affected: 1, digest: 'a'.repeat(64),
  }, scope.instanceId), invalid);
});

test('灯组掩码页绑定节点、灯组和道路或车道范围，四种转向不可缺项', () => {
  const binding = entityReadBinding('mods.lights.get')!;
  const group = { index: 111, version: 3 }, node = { index: 98, version: 1 };
  const request = readEntityQuery(binding, { scope: query.scope, topic: { kind: 'masks', group, node, role: 'lane', page: null } });
  const lane = { ref: { index: 32, version: 1 }, perLane: false, car: [0, 1, 0, 0],
    publicCar: [], track: [0, 0, 0, 0], pedestrians: [0] };
  const page = { scope: query.scope, kind: 'masks', group, node, role: 'lane',
    offset: 0, total: 1, entries: [lane], revision: 5, next: null };
  const check = (value: unknown) => requireEntityReadResult(binding, request, value, query.scope.instanceId);
  assert.deepEqual(check(page), page);
  for (const patch of [{ group: node }, { node: group }, { role: 'edge' }, { entries: [{ ...lane, car: [0] }] }])
    assert.throws(() => check({ ...page, ...patch }),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
});

test('包查询区分已生效依赖、内容要求与 Skyve 建议并绑定原包和版本页', () => {
  const binding = entityReadBinding('mods.catalog.get')!;
  const topic = { kind: 'package', modId: '71111', page: { offset: 6, revision: 39 } };
  const accepted = readEntityQuery(binding, { scope: query.scope, topic });
  const dep = { source: 'paradox', relation: 'RequiredPackages', name: 'A', modId: '71112',
    active: true, loaded: true, action: null };
  const result = { kind: topic.kind, modId: topic.modId, scope: query.scope, ...topic.page, next: null,
    packageRevision: '23', gameVersion: '1.7', restartRequired: false, managed: true, loadError: false,
    total: 9, playset: null, metadata: null, skyve: null, issues: [],
    entries: [dep, { ...dep, relation: 'RequiredDlc', modId: null, loaded: null, active: false },
      { ...dep, source: 'skyve', relation: 'OptionalPackages', action: 'IncludeOther',
        modId: '71113', active: false, loaded: null }] };
  const check = (value: unknown) => requireEntityReadResult(binding, accepted, value, query.scope.instanceId);
  assert.deepEqual(check(result), result);
  for (const bad of [{ modId: '8' }, { revision: 41 }, { offset: 0 }])
    assert.throws(() => check({ ...result, ...bad }), GameClientError);
  for (const bad of [{ modId: null }, { modId: 'foo' }, { action: 'IncludeOther' }, { active: false }])
    assert.throws(() => check({ ...result, entries: [{ ...dep, ...bad }, ...result.entries.slice(1)] }), GameClientError);
});

test('目录详情同时绑定资产 ID 与实体版本，锁定和内容不可用时不能报告可选', () => {
  const binding = entityReadBinding('mods.catalog.get')!;
  const topic = { kind: 'asset', ref: { index: 21, version: 2 }, nativeId: 'AssetStampPrefab/test' };
  const request = readEntityQuery(binding, { scope: query.scope, topic });
  const asset = { ...topic, scope: query.scope, name: 'Test', sourceModId: '128244', type: 'AssetStampPrefab',
    locked: false, available: true, canSelect: true, selectionReason: null, selected: false, selection: null,
    activeTool: 'Default Tool', icon: null, libraryIcon: null, findIt: null };
  const check = (value: unknown) => requireEntityReadResult(binding, request, value, query.scope.instanceId);
  assert.deepEqual(check(asset), asset);
  for (const bad of [{ nativeId: 'other' }, { ref: { index: 21, version: 3 } }, { available: null },
    { locked: true }, { selection: 'b'.repeat(32) }, { selectionReason: 'PLAYER_TOOL_ACTIVE' },
    { libraryIcon: { resource: 'coui://ail/example.svg', active: true } }])
    assert.throws(() => check({ ...asset, ...bad }),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
});

test('订阅目录按实际扫描槽续读，拒绝错包、跨筛选页和错误的 Find It 收藏', () => {
  const binding = entityReadBinding('assets.search')!;
  const request = { scope: query.scope, source: 'subscriptions', modId: '128244', text: null,
    category: null, favoritesOnly: true, page: { offset: 512, membership: 'a'.repeat(64) } };
  const accepted = readEntityQuery(binding, request);
  const page = { scope: query.scope, kind: 'assetSearch', findItReady: true, unavailableSlots: 0,
    offset: 512, scanned: 512, totalSlots: 1200, next: { offset: 1024, membership: request.page.membership }, entries: [] };
  const check = (value: unknown) => requireEntityReadResult(binding, accepted, value, query.scope.instanceId);
  assert.deepEqual(check(page), page);
  const stamp = { slot: 723, ref: { index: 22, version: 1 }, nativeId: 'AssetStampPrefab/test', name: 'Test',
    modId: request.modId, prefabType: 'AssetStampPrefab', itemKind: 'assetStamp', locked: false, contentAvailable: true,
    lotCells: null, findIt: { name: '立交', category: 'Roads', subCategory: 'Intersections', favorite: true } };
  const data = { ...page, entries: [stamp] };
  assert.deepEqual(check(data), data);
  for (const category of ['Any', 'Roads', 'Intersections', 'Favorite']) {
    const filter = readEntityQuery(binding, { ...request, source: 'findIt', category, favoritesOnly: false });
    assert.deepEqual(requireEntityReadResult(binding, filter, data, query.scope.instanceId), data);
    if (category === 'Favorite') {
      const unmarked = { ...stamp, findIt: { ...stamp.findIt, favorite: false } };
      assert.throws(() => requireEntityReadResult(binding, filter, { ...data, entries: [unmarked] },
        query.scope.instanceId), GameClientError);
    }
  }
  for (const bad of [
    { ...page, next: null }, { ...page, next: { ...page.next, membership: 'b'.repeat(64) } },
    { ...data, entries: [{ ...stamp, slot: 1024 }] }, { ...data, entries: [{ ...stamp, modId: '111' }] },
    { ...data, entries: [{ ...stamp, findIt: { ...stamp.findIt, favorite: false } }] },
  ]) assert.throws(() => check(bad), (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
});

test('原生资产重新解析保留当前引用并拒绝同名内容的错误标识', () => {
  const binding = entityReadBinding('assets.placement.resolve')!;
  const request: PlacementAssetResolveQuery = {
    scope: query.scope, nativeId: 'BuildingPrefab/%E6%B8%AF%E5%8C%BA%2B%25/1234567890abcdef1234567890abcdef',
  };
  const accepted = readEntityQuery(binding, request);
  const asset = {
    kind: 'resolvedPlacementAsset', scope: request.scope, itemKind: 'building', locked: true,
    asset: { index: 79, version: 2, nativeId: request.nativeId },
  } satisfies PlacementAssetResolveResultV3;
  assert.deepEqual(requireEntityReadResult(binding, accepted, asset, request.scope.instanceId), asset);
  for (const [prefabType, itemKind] of [['AssetStampPrefab', 'assetStamp'], ['StaticObjectPrefab', 'decal'], ['StaticObjectPrefab', 'object']]) {
    const nativeId = request.nativeId.replace('BuildingPrefab', prefabType!);
    const resolved = { ...asset, itemKind, asset: { ...asset.asset, nativeId } };
    assert.deepEqual(requireEntityReadResult(binding, readEntityQuery(binding, { ...request, nativeId }),
      resolved, request.scope.instanceId), resolved);
  }
  for (const invalid of [
    { ...asset, scope: { ...asset.scope, generation: '8' } },
    { ...asset, asset: { ...asset.asset, nativeId: request.nativeId.slice(0, -33) } },
  ]) {
    assert.throws(() => requireEntityReadResult(binding, accepted, invalid, request.scope.instanceId),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  }
});

test('路网空间查询在认证 MCP 保留高度范围和确切引用', async () => {
  const token = randomBytes(32).toString('hex');
  const query: NetworkEdgeSearchQuery = { scope: { instanceId: 'network-search', generation: '4' },
    bounds: { min: { x: 10, y: 8, z: 20 }, max: { x: 90, y: 14, z: 95 } } };
  const edge = {
    edge: { index: 30, version: 2 }, startNode: { index: 10, version: 1 }, endNode: { index: 11, version: 1 },
    networkKind: 'road',
    indexedBounds: { min: { x: 12, y: 7, z: 30 }, max: { x: 48, y: 12, z: 50 } },
    curve: { controlPoints: [[12, 9, 40], [24, 9, 40], [36, 9, 40], [48, 9, 40]], length: 36 },
  } as const;
  const result: NetworkEdgeSearchResult = { kind: 'edges', ...query, simulationFrame: 123, partialReason: null, edges: [edge] };
  let response: unknown = result;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'network.edges.search'); assert.equal(revision, '1'); assert.deepEqual(args, query);
      return response;
    }, close: async () => {} },
  });
  const client = new Client({ name: 'network-search-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = (args = query) => client.callTool({ name: 'skylines_network_edges_search', arguments: { ...args } });
    assert.deepEqual((await call()).structuredContent, result);
    const upperEdge = { ...edge, indexedBounds: { min: { ...edge.indexedBounds.min, y: 22 }, max: { ...edge.indexedBounds.max, y: 27 } } };
    for (const invalid of [
      { scope: { ...query.scope, generation: '3' } },
      { edges: [upperEdge] }, { edges: [edge, edge] }, { edges: [edge], partialReason: 'EDGE_LIMIT' },
    ]) {
      response = { ...result, ...invalid };
      assert.equal((await call()).isError, true);
    }
    response = { ...result, partialReason: 'WORK_LIMIT', edges: [edge] };
    assert.deepEqual((await call()).structuredContent, response);
    const oversized = { ...query, bounds: { ...query.bounds, max: { ...query.bounds.max, x: 1100 } } };
    assert.equal((await call(oversized)).isError, true);
  } finally {
    await client.close();
    await host.close();
  }
});

test('MCP 人口统计保留原生住宅余额、学历分项和各来源覆盖', async () => {
  const token = randomBytes(32).toString('hex');
  const query = { scope: { instanceId: 'demographics-fixture', generation: '12' } };
  const sample = {
    kind: 'demographics', ...query, simulationFrame: 219,
    residents: {
      movedInHouseholds: 4, movedInResidents: 8, homelessHouseholds: 1, homelessResidents: 1,
      children: 1, teens: 1, adults: 5, seniors: 1, students: 2,
      byEducation: [1, 2, 3, 2, 0], workableResidents: 4, workersWithLocalJob: 3, unemploymentPercent: 25,
    },
    housing: {
      low: { totalDwellings: 2, marketVacancyBalance: -1 },
      medium: { totalDwellings: 0, marketVacancyBalance: 0 },
      high: { totalDwellings: 13, marketVacancyBalance: 5 },
    },
    jobsByEducation: [0, 1, 2, 3, 4].map(level => ({ total: level + 1, available: level })),
  } satisfies CityDemographicsResult;
  let reply: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'city.demographics.get'); assert.equal(revision, '1'); assert.deepEqual(args, query);
      return reply;
    }, close: async () => {} } });
  const client = new Client({ name: 'demographics-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url,
      { requestInit: { headers: { authorization: 'Bearer ' + token } } }));
    const call = () => client.callTool({ name: 'skylines_city_demographics_get', arguments: query });
    assert.deepEqual((await call()).structuredContent, sample);
    reply = { ...sample, housing: null, residents: null };
    assert.deepEqual((await call()).structuredContent, reply);
    for (const invalid of [
      { scope: { ...query.scope, generation: '11' } },
      { jobsByEducation: sample.jobsByEducation.slice(0, 4) },
      { residents: { ...sample.residents, unemploymentPercent: 101 } },
      { residents: null, housing: null, jobsByEducation: null },
    ]) {
      reply = { ...sample, ...invalid };
      assert.equal((await call()).isError, true);
    }
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('MCP 预算明细保留支出方向、零收入和同次加载标识', async () => {
  const token = randomBytes(32).toString('hex');
  const scope = { instanceId: 'budget-fixture', generation: '12' };
  const query: EconomyQuery = { scope };
  const sample = {
    kind: 'budget', scope, simulationFrame: 818,
    incomePerSimulationDay: 60, expensesPerSimulationDay: -82, balancePerSimulationDay: -22,
    income: [
      { source: 'TaxCommercial', amountPerSimulationDay: 60 },
      { source: 'FeeParking', amountPerSimulationDay: 0 },
    ],
    expenses: [
      { source: 'ServiceUpkeep', amountPerSimulationDay: -80 },
      { source: 'LoanInterest', amountPerSimulationDay: -2 },
    ],
  } satisfies EconomyBudgetResult;
  let reply: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'economy.budget.get'); assert.equal(revision, '1'); assert.deepEqual(args, query);
      return reply;
    }, close: async () => {} } });
  const client = new Client({ name: 'budget-fixture', version: '1' }, { capabilities: {} });
  try {
    const headers = { authorization: 'Bearer ' + token };
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers } }));
    const call = () => client.callTool({ name: 'skylines_economy_budget_get', arguments: query });
    assert.deepEqual((await call()).structuredContent, sample);
    reply = { ...sample, scope: { ...scope, instanceId: 'previous-game' } };
    assert.equal((await call()).isError, true);
    reply = { ...sample, expenses: [{ source: 'LoanInterest', amountPerSimulationDay: -2.5 }] };
    assert.equal((await call()).isError, true);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('MCP 贷款报价关联目标本金，保留原版约束及预计偿还额', async () => {
  const token = randomBytes(32).toString('hex');
  const scope = { instanceId: 'loan-fixture', generation: '18' };
  let query: EconomyLoanQuery = { scope, targetPrincipal: 0 };
  const sample = {
    kind: 'loan', scope, simulationFrame: 129, creditLimit: 600000,
    current: { principal: 100000, interestPercentPerSimulationDay: 5, interestPerSimulationDay: 5000 },
    offer: {
      targetPrincipal: 0,
      quoted: { principal: 75000, interestPercentPerSimulationDay: 4, interestPerSimulationDay: 3000 },
      principalChange: -25000,
    }
  } satisfies EconomyLoanResult;
  let reply: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'economy.loan.get'); assert.equal(revision, '1'); assert.deepEqual(args, query);
      return reply;
    }, close: async () => {} } });
  const client = new Client({ name: 'loan-fixture', version: '1' }, { capabilities: {} });
  try {
    const headers = { authorization: 'Bearer ' + token };
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers } }));
    const call = () => client.callTool({ name: 'skylines_economy_loan_get', arguments: query });
    assert.deepEqual((await call()).structuredContent, sample);
    reply = { ...sample, offer: { ...sample.offer, targetPrincipal: 5 } };
    assert.equal((await call()).isError, true);
    reply = { ...sample, offer: { ...sample.offer, principalChange: 75000 } };
    assert.equal((await call()).isError, true);
    reply = { ...sample, offer: null };
    assert.equal((await call()).isError, true);
    query = { scope };
    assert.deepEqual((await call()).structuredContent, reply);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('MCP 全城政策保留原版锁、互斥组和滑块零值，拒绝过期页', async () => {
  const token = randomBytes(32).toString('hex');
  let query: CityPoliciesQueryV2 = { scope: { instanceId: 'policies-fixture', generation: '21' }, offset: 16 };
  const item = {
    policy: { index: 77, version: 3 }, name: 'ExampleCityPolicy', displayName: '示例政策',
    active: false, locked: true, required: false, exclusiveGroup: { index: 18, version: 1 },
    slider: { adjustment: 0, defaultAdjustment: 0, minimum: 0, maximum: 100, step: 5, unit: 'percentage' },
  };
  const sample = { kind: 'cityPolicies', ...query, district: null, simulationFrame: 501, nextOffset: null, policies: [item] };
  let reply: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'city.policies.get'); assert.equal(revision, '2'); assert.deepEqual(args, query);
      return reply;
    }, close: async () => {} } });
  const client = new Client({ name: 'policies-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url,
      { requestInit: { headers: { authorization: 'Bearer ' + token } } }));
    const call = () => client.callTool({ name: 'skylines_city_policies_get', arguments: query });
    assert.deepEqual((await call()).structuredContent, sample);
    for (const invalid of [
      { scope: { ...query.scope, generation: '20' } },
      { offset: 0 },
      { nextOffset: 16 },
      { nextOffset: 30 },
      { district: { index: 19, version: 8, kind: 'overlay' } },
    ]) {
      reply = { ...sample, ...invalid };
      assert.equal((await call()).isError, true);
    }
    const district = { index: 19, version: 8 };
    query = { ...query, district };
    reply = { ...sample, district: { ...district, kind: 'overlay' } };
    assert.deepEqual((await call()).structuredContent, reply);
    reply = { ...sample, district: { ...district, version: 9, kind: 'overlay' } };
    assert.equal((await call()).isError, true);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('MCP 停车收费保留计费范围、免费、禁停和待更新车道并拒绝错绑', async () => {
  const token = randomBytes(32).toString('hex');
  const query = { scope: { instanceId: 'parking-fixture', generation: '21' },
    parkingTarget: { kind: 'road', index: 444, version: 2 } };
  const left = { location: 'left', observedLanes: 1, closedLanes: 0, pendingLanes: 0, minFee: 0, maxFee: 0,
    feeSource: { kind: 'area', district: { index: 71, version: 2 }, overlayDistrict: null } };
  const right = { location: 'right', observedLanes: 0, closedLanes: 1, pendingLanes: 2, minFee: null, maxFee: null, feeSource: null };
  const sample = { kind: 'parking', ...query, simulationFrame: 501, groups: [left, right] };
  let reply: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'economy.parking.get'); assert.equal(revision, '2'); assert.deepEqual(args, query);
      return reply;
    }, close: async () => {} } });
  const client = new Client({ name: 'parking-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url,
      { requestInit: { headers: { authorization: 'Bearer ' + token } } }));
    const call = () => client.callTool({ name: 'skylines_economy_parking_get', arguments: query });
    assert.deepEqual((await call()).structuredContent, sample);
    for (const tampered of [
      { parkingTarget: { ...query.parkingTarget, version: 1 } },
      { groups: [left, { ...right, minFee: 0, maxFee: 0 }] },
      { groups: [left, { ...right, location: 'left' }] },
      { groups: [{ ...left, feeSource: null }, right] },
      { groups: [left, { ...right, feeSource: left.feeSource }] },
    ]) {
      reply = { ...sample, ...tampered };
      assert.equal((await call()).isError, true);
    }
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('MCP 服务预算先发现服务，再按确切同代引用读取收费', async () => {
  const token = randomBytes(32).toString('hex');
  const scope = { instanceId: 'services-fixture', generation: '19' };
  const servicePrefab = { index: 24, version: 2 };
  let query: EconomyServicesQuery = { scope };
  const sample = {
    kind: 'services', scope, simulationFrame: 130, fees: null,
    services: [{ servicePrefab, name: 'Healthcare', category: 'HealthcareAndDeathcare',
      budgetPercent: 105, efficiencyPercent: 104, locked: false, budgetAdjustable: true }],
  } satisfies EconomyServicesResult;
  const fee = { resource: 'Healthcare', rate: 0, minRate: 0, maxRate: 2.5, adjustable: true };
  let reply: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'economy.services.get'); assert.equal(revision, '1'); assert.deepEqual(args, query);
      return reply;
    }, close: async () => {} } });
  const client = new Client({ name: 'services-fixture', version: '1' }, { capabilities: {} });
  try {
    const headers = { authorization: 'Bearer ' + token };
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers } }));
    const call = () => client.callTool({ name: 'skylines_economy_services_get', arguments: query });
    assert.deepEqual((await call()).structuredContent, sample);
    query = { scope, servicePrefab };
    reply = { ...sample, fees: [fee] };
    assert.deepEqual((await call()).structuredContent, reply);
    reply = { ...sample, fees: [{ ...fee, rate: null }] };
    assert.deepEqual((await call()).structuredContent, reply);
    reply = { ...sample, services: [{ ...sample.services[0], servicePrefab: { ...servicePrefab, version: 1 } }] };
    assert.equal((await call()).isError, true);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('MCP 财政税率归属当前加载并保留零税率、负税率和不适用项', async () => {
  const token = randomBytes(32).toString('hex');
  const scope = { instanceId: 'economy-fixture', generation: '9' };
  const query: EconomyQuery = { scope };
  const baseline = { percent: 10, limits: { minPercent: -10, maxPercent: 30 } };
  const sample = {
    kind: 'taxes', scope, simulationFrame: 129,
    city: baseline,
    areas: { residential: baseline, commercial: baseline, industrial: baseline, office: baseline },
    residentialByEducation: [-6, 0, 8, 10, 12],
    educationLimits: baseline.limits, resourceLimits: baseline.limits,
    resources: [{ resource: 'Food', commercialPercent: 0, industrialPercent: -5, officePercent: null }],
  } satisfies EconomyTaxesResult;
  let reply: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'economy.taxes.get'); assert.equal(revision, '1'); assert.deepEqual(args, query);
      return reply;
    }, close: async () => {} } });
  const client = new Client({ name: 'economy-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: 'Bearer ' + token } } }));
    const call = () => client.callTool({ name: 'skylines_economy_taxes_get', arguments: query });
    assert.deepEqual((await call()).structuredContent, sample);
    reply = { ...sample, resources: null };
    assert.deepEqual((await call()).structuredContent, reply);
    reply = { ...sample, scope: { ...scope, generation: '8' } };
    assert.equal((await call()).isError, true);
    reply = { ...sample, residentialByEducation: [0, 8, 10, 12] };
    assert.equal((await call()).isError, true);
    reply = { kind: 'unavailable', reason: 'TAX_PARAMETERS_UNAVAILABLE' };
    assert.deepEqual((await call()).structuredContent, reply);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('公用设施总览经认证 MCP 区分容量、实际满足和外部流量', async () => {
  const token = randomBytes(32).toString('hex');
  const scope = { instanceId: 'utility-fixture', generation: '9' };
  const query: UtilityOverviewQuery = { scope };
  const sample = {
    kind: 'utilities', scope, simulationFrame: 129,
    electricity: { productionCapacityKw: 260.4, demandKw: 305.2, fulfilledKw: 290.8,
      storedKwh: 0, storageCapacityKwh: 320 },
    electricityTrade: { importKw: 30.4, exportKw: 0 },
    water: { freshCapacity: 60000, freshDemand: 62000, freshFulfilled: 61500,
      sewageCapacity: 68000, sewageDemand: 62000, sewageFulfilled: null },
    waterTrade: null,
  } satisfies UtilityOverviewResult;
  let reply: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, rev, args) => {
      assert.equal(id, 'utilities.overview.get'); assert.equal(rev, '1'); assert.deepEqual(args, query);
      return reply;
    }, close: async () => {} } });
  const client = new Client({ name: 'utility-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = () => client.callTool({ name: 'skylines_utility_overview_get', arguments: query });
    assert.deepEqual((await call()).structuredContent, sample);
    for (const invalid of [
      { scope: { ...scope, generation: '8' } },
      { electricityTrade: { importKw: -1, exportKw: 0 } },
      { waterTrade: { freshImport: 0.1, freshExport: 1, sewageExport: 2 } },
      { electricity: null, electricityTrade: null, water: null, waterTrade: null },
    ]) {
      reply = { ...sample, ...invalid };
      assert.equal((await call()).isError, true);
    }
    reply = { kind: 'unavailable', reason: 'LOADING' };
    assert.deepEqual((await call()).structuredContent, reply);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('公用边查询经认证 MCP 保留两端的方向和独立状态', async () => {
  const token = randomBytes(32).toString('hex');
  const electricity: UtilityEdgeQuery = { scope: { instanceId: 'utility-edge', generation: '9' },
    edge: { index: 42, version: 3 }, service: 'electricity' };
  const sample = {
    kind: 'utilityEdge', ...electricity, unit: 'kW', simulationFrame: 129,
    startNode: { index: 7, version: 3 }, endNode: { index: 9, version: 2 },
    atStart: { kind: 'observed', flow: -30.4, capacity: 40000, flags: ['bottleneck'] },
    atEnd: { kind: 'observed', flow: 7.2, capacity: 40000, flags: [] },
  } satisfies UtilityEdgeResult;
  let request = electricity;
  let reply: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, rev, args) => {
      assert.equal(id, 'utilities.edge.get'); assert.equal(rev, '1'); assert.deepEqual(args, request);
      return reply;
    }, close: async () => {} } });
  const client = new Client({ name: 'utility-edge-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = () => client.callTool({ name: 'skylines_utility_edge_get', arguments: { ...request } });
    assert.deepEqual((await call()).structuredContent, sample);
    for (const invalid of [
      { edge: { ...electricity.edge, version: 4 } }, { service: 'sewage' }, { unit: 'm3PerGameMonth' }, { atStart: null },
      { startNode: null }, { atStart: { ...sample.atStart, flags: ['bottleneck', 'bottleneck'] } },
    ]) {
      reply = { ...sample, ...invalid };
      assert.equal((await call()).isError, true);
    }
    request = { ...electricity, service: 'sewage' };
    const water = { ...sample, service: 'sewage', unit: 'm3PerGameMonth',
      atStart: { kind: 'observed', flow: -320, capacity: 4100, flags: ['sewageBackup'] },
      atEnd: { kind: 'unavailable', reason: 'LINK_AMBIGUOUS' } };
    reply = water;
    assert.deepEqual((await call()).structuredContent, water);
    reply = { ...water, atStart: { ...water.atStart, flow: -320.3 } };
    assert.equal((await call()).isError, true);
    reply = { ...water, atStart: null, atEnd: null };
    assert.deepEqual((await call()).structuredContent, reply);
    request = { ...electricity, service: 'freshWater' };
    const shortage = { ...water, service: 'freshWater', atStart: { kind: 'observed', flow: 0,
      capacity: 4100, flags: ['disconnected', 'waterShortage'] } };
    reply = shortage;
    assert.deepEqual((await call()).structuredContent, shortage);
    reply = { ...shortage, atStart: { ...shortage.atStart, flags: ['sewageBackup'] } };
    assert.equal((await call()).isError, true);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('公用设施 MCP 分别保留发电、储能和变电证据', async () => {
  const token = randomBytes(32).toString('hex');
  const query: UtilityFacilityQuery = { scope: { instanceId: 'utility-facility', generation: '7' },
    facility: { index: 13, version: 4 } };
  const sample = {
    kind: 'utilityFacility', ...query, simulationFrame: 127,
    equipment: [
      { kind: 'generator', capacityKw: 271.4, producedKw: 180.3 },
      { kind: 'battery', capacityKwh: 336.1, storedKwh: 100, chargeFlowKw: -41.8 },
      { kind: 'transformer', registeredCapacityKw: 600.2, netToLowVoltageKw: null },
      { kind: 'waterPump', capacity: 3500, supplied: 0 },
      { kind: 'unavailable', equipment: 'sewageOutlet', reason: 'SOURCE_BUSY' },
    ],
  } satisfies UtilityFacilityResult;
  let reply: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, rev, args) => {
      assert.equal(id, 'utilities.facility.get'); assert.equal(rev, '1'); assert.deepEqual(args, query);
      return reply;
    }, close: async () => {} } });
  const client = new Client({ name: 'utility-facility-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = () => client.callTool({ name: 'skylines_utility_facility_get', arguments: { ...query } });
    assert.deepEqual((await call()).structuredContent, sample);
    for (const invalid of [
      { facility: { index: 13, version: 5 } },
      { scope: { ...query.scope, generation: '6' } },
      { equipment: [sample.equipment[0], { kind: 'unavailable', equipment: 'generator', reason: 'SOURCE_BUSY' }] },
      { equipment: [{ kind: 'waterPump', capacity: 20, supplied: 20.1 }] },
    ]) {
      reply = { ...sample, ...invalid };
      assert.equal((await call()).isError, true);
    }
    reply = { ...sample, equipment: [] };
    assert.deepEqual((await call()).structuredContent, reply);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('外部水务连接的分页、进出口与污水外排沿同一加载回读', async () => {
  const token = randomBytes(32).toString('hex');
  const query: UtilityOutsideQuery = { scope: { instanceId: 'outside-fixture', generation: '7' },
    outsideNetwork: 'water', afterNodeIndex: 16 };
  const sample = {
    kind: 'utilityOutside', scope: query.scope, outsideNetwork: 'water', unit: 'm3PerGameMonth', simulationFrame: 145,
    unresolvedOwnerCount: 1, nextAfterNodeIndex: null, nodes: [{
      node: { index: 17, version: 4 }, flows: [
        { direction: 'import', flow: 430, reason: null },
        { direction: 'export', flow: 0, reason: null },
        { direction: 'sewageExport', flow: null, reason: 'LINK_AMBIGUOUS' },
      ],
    }],
  } satisfies UtilityOutsideResult;
  let response: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, rev, args) => {
      assert.equal(id, 'utilities.outside.list'); assert.equal(rev, '1'); assert.deepEqual(args, query);
      return response;
    }, close: async () => {} } });
  const client = new Client({ name: 'utility-outside-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = () => client.callTool({ name: 'skylines_utility_outside_list', arguments: { ...query } });
    assert.deepEqual((await call()).structuredContent, sample);
    const row = sample.nodes[0]!;
    for (const invalid of [
      { outsideNetwork: 'electricity' }, { unit: 'kW' },
      { nodes: [{ ...row, node: { ...row.node, index: 16 } }] },
      { nodes: [row, row] }, { nextAfterNodeIndex: 17 },
      { nodes: [{ ...row, flows: [{ direction: 'export', flow: 430, reason: null }, ...row.flows.slice(1)] }] },
      { nodes: [{ ...row, flows: [...row.flows.slice(0, 2), { direction: 'sewageExport', flow: null, reason: null }] }] },
    ]) {
      response = { ...sample, ...invalid };
      assert.equal((await call()).isError, true);
    }
    response = { ...sample, nodes: Array.from({ length: 16 }, (_, i) => ({ ...row, node: { index: 17 + i, version: 4 } })),
      nextAfterNodeIndex: 32 };
    assert.deepEqual((await call()).structuredContent, response);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('城市生产按原生资源发现或回读，保留存量、平滑统计与净贸易方向', async () => {
  const token = randomBytes(32).toString('hex');
  let query: IndustryResourceQuery = { scope: { instanceId: 'industry-fixture', generation: '24' }, resourceName: null };
  const ore = { resourceName: 'Ore', processingConsumedPerSimulationDay: 85, producedPerSimulationDay: 0,
    reportedCapacityPerSimulationDay: 600, cityStored: null, outsideNetExportPerSimulationDay: -82 };
  const metals = { resourceName: 'Metals', processingConsumedPerSimulationDay: 0, producedPerSimulationDay: 38,
    reportedCapacityPerSimulationDay: 100, cityStored: 0, outsideNetExportPerSimulationDay: 17 };
  const sample = { kind: 'industryResources', scope: query.scope, simulationFrame: 22901,
    quantityUnit: 'nativeResourceUnits', resources: [ore, metals] } satisfies IndustryResourceResult;
  let result: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, arguments_) => {
      assert.equal(id, 'industry.resources.get'); assert.equal(revision, '1'); assert.deepEqual(arguments_, query);
      return result;
    }, close: async () => {} } });
  const client = new Client({ name: 'industry-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = () => client.callTool({ name: 'skylines_industry_resources_get', arguments: { ...query } });
    assert.deepEqual((await call()).structuredContent, sample);
    result = { ...sample, resources: [ore, { ...ore, cityStored: 9 }] };
    assert.equal((await call()).isError, true);
    query = { ...query, resourceName: metals.resourceName };
    result = { ...sample, resources: [ore] };
    assert.equal((await call()).isError, true);
    result = { ...sample, resources: [metals], scope: { ...sample.scope, generation: '23' } };
    assert.equal((await call()).isError, true);
    result = { ...sample, resources: [metals] };
    assert.deepEqual((await call()).structuredContent, result);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('从建筑雇主接续公司查询并核对确切建筑、公司和统计含义', async () => {
  const token = randomBytes(32).toString('hex');
  const scope = { instanceId: 'company-fixture', generation: '10' };
  const building = { index: 128, version: 4 }, company = { index: 684, version: 6 };
  const workplaceRequest = { scope, building, employer: null, offset: 0 } satisfies WorkplaceQuery;
  const workplaces = { kind: 'workplaces', scope, building, simulationFrame: 705, offset: 0, nextOffset: null,
    totalSlots: 1, directEmployer: false, entries: [{ slot: 0, employer: company }] } satisfies WorkplaceResultV3;
  const sample = { kind: 'industryCompany', scope, building, company, simulationFrame: 710, activity: 'processing',
    recipe: { input1: { resourceName: 'Ore', recipeAmount: 2, stored: 0 }, input2: null,
      output: { resourceName: 'Metals', recipeAmount: 1, stored: null }, workPerUnit: 30 },
    buildingEfficiency: 0.75, materialAvailabilityFactor: 0, currentPurchaseCost: 0, lastClosedPurchaseCost: 235,
    lastExtractorDailyEquivalent: null } satisfies IndustryCompanyResult;
  let response: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      if (id === 'workplaces.get') { assert.equal(revision, '3'); assert.deepEqual(args, workplaceRequest); return workplaces; }
      assert.equal(id, 'industry.company.get'); assert.equal(revision, '1'); assert.deepEqual(args, { scope, building, company });
      return response;
    }, close: async () => {} } });
  const client = new Client({ name: 'company-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const employers = await client.callTool({ name: 'skylines_workplaces_get', arguments: workplaceRequest });
    assert.deepEqual(employers.structuredContent, workplaces);
    const result = employers.structuredContent as typeof workplaces;
    const query: IndustryCompanyQuery = { scope: result.scope, building: result.building, company: result.entries[0]!.employer };
    const call = () => client.callTool({ name: 'skylines_industry_company_get', arguments: { ...query } });
    assert.deepEqual((await call()).structuredContent, sample);
    for (const invalid of [{ company: { ...company, version: 5 } }, { building: { ...building, index: 127 } },
      { scope: { ...scope, generation: '9' } }, { lastExtractorDailyEquivalent: 17 }]) {
      response = { ...sample, ...invalid };
      assert.equal((await call()).isError, true);
    }
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('公司采购查询保留找货、待发、返程载荷和历史交易方的独立证据', async () => {
  const token = randomBytes(32).toString('hex');
  let query: IndustrySupplyQuery = { scope: { instanceId: 'supply-fixture', generation: '12' },
    building: { index: 71, version: 3 }, company: { index: 98, version: 4 }, offset: 0 };
  const seller = { index: 720, version: 2 }, sellerBuilding = { index: 31, version: 5 };
  const truck = { slot: 1, vehicle: { index: 1154, version: 2 }, target: query.company, returning: true, cancelled: false,
    pathState: 'noFailureFlag', cargo: [{ resourceName: 'Ore', loaded: 120, plannedPickup: 0 }], cargoReason: null } as const;
  const outboundPickup = { slot: 0, vehicle: { index: 1155, version: 2 }, target: sellerBuilding, returning: false, cancelled: false,
    pathState: 'noFailureFlag', cargo: [{ resourceName: 'Coal', loaded: 0, plannedPickup: 36 }], cargoReason: null } as const;
  const trip = { slot: 4, resourceName: 'Wood', scheduledPickup: 160, seller, sellerBuilding };
  const sample = { kind: 'industrySupply', scope: query.scope, building: query.building, company: query.company, simulationFrame: 8290,
    quantityUnit: 'nativeResourceUnits', lastSeller: { index: 561, version: 1 }, lastSellerBuilding: null,
    purchaseSearch: { resourceName: 'Coal', requested: 36, pathState: 'pending', candidateSeller: null, candidateBuilding: null },
    offset: 0, nextOffset: 16, queuedSlots: 19, vehicleSlots: 2, queuedTrips: [trip], buyingTrucks: [outboundPickup, truck] } satisfies IndustrySupplyResult;
  let response: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'industry.supply.get'); assert.equal(revision, '1'); assert.deepEqual(args, query); return response;
    }, close: async () => {} } });
  const client = new Client({ name: 'supply-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = () => client.callTool({ name: 'skylines_industry_supply_get', arguments: { ...query } });
    assert.deepEqual((await call()).structuredContent, sample);
    for (const invalid of [
      { nextOffset: null }, { vehicleSlots: null }, { queuedTrips: [trip, { ...trip, slot: 19 }] },
      { purchaseSearch: { ...sample.purchaseSearch, candidateSeller: seller } },
      { buyingTrucks: [{ ...truck, cargo: [{ ...truck.cargo[0], plannedPickup: 120 }] }] },
      { buyingTrucks: [{ ...outboundPickup, cancelled: true }] },
    ]) {
      response = { ...sample, ...invalid };
      assert.equal((await call()).isError, true);
    }
    query = { ...query, offset: 16 };
    response = { ...sample, offset: 16, nextOffset: null, queuedTrips: [{ ...trip, slot: 17 }], buyingTrucks: [] };
    assert.deepEqual((await call()).structuredContent, response);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('建筑搜索在认证 MCP 保留设施筛选、空间边界与部分结果', async () => {
  const token = randomBytes(32).toString('hex');
  const query: BuildingSearchQueryV2 = { scope: { instanceId: 'building-search', generation: '6' }, buildingType: 'garbage',
    bounds: { min: { x: 10, y: 8, z: 20 }, max: { x: 90, y: 14, z: 95 } } };
  const row = { building: { index: 17, version: 4 }, service: true, garbage: true, deathcare: false,
    indexedBounds: { min: { x: 12, y: 5, z: 25 }, max: { x: 33, y: 11, z: 60 } } };
  const result: BuildingSearchResultV2 = { kind: 'buildings', ...query, simulationFrame: 45, partialReason: null, buildings: [row] };
  const school = { ...row, garbage: false };
  const schoolStatus = { kind: 'serviceStatus', scope: query.scope, building: school.building, simulationFrame: 46,
    inactivePolicy: false, emptyingPolicy: false, inactiveChange: 'eligible', emptyingChange: 'NOT_LONG_TERM_GARBAGE_STORAGE',
    storage: [], occupancy: [{ unit: 'students', rosterCount: { value: 72, reason: null },
      configuredCapacity: { value: 200, reason: null } }] } satisfies BuildingServiceStatusResultV3;
  let requested = query;
  let response: unknown = result;
  let calls = 0;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      calls++;
      if (id === 'buildings.service-status.get') {
        assert.equal(revision, '3');
        assert.deepEqual(args, { scope: query.scope, building: school.building, includeStorage: false, includeOccupancy: true });
        return schoolStatus;
      }
      assert.equal(id, 'buildings.search'); assert.equal(revision, '2'); assert.deepEqual(args, requested);
      return response;
    }, close: async () => {} },
  });
  const client = new Client({ name: 'facility-search-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = (args = query) => client.callTool({ name: 'skylines_buildings_search', arguments: { ...args } });
    assert.deepEqual((await call()).structuredContent, result);

    const elevated = { ...row.indexedBounds, min: { ...row.indexedBounds.min, y: 15 }, max: { ...row.indexedBounds.max, y: 20 } };
    for (const invalid of [
      { scope: { ...query.scope, generation: '5' } }, { buildingType: 'service' },
      { buildings: [row, row] }, { partialReason: 'BUILDING_LIMIT' },
      { buildings: [{ ...row, garbage: false }] }, { buildings: [{ ...row, indexedBounds: elevated }] },
    ]) {
      response = { ...result, ...invalid };
      assert.equal((await call()).isError, true);
    }
    response = { ...result, partialReason: 'WORK_LIMIT' };
    assert.deepEqual((await call()).structuredContent, response);
    response = { ...result, buildings: [] };
    assert.deepEqual((await call()).structuredContent, response);
    const beforeOversized = calls;
    const oversized = { ...query, bounds: { ...query.bounds, max: { ...query.bounds.max, x: 1100 } } };
    assert.equal((await call(oversized)).isError, true);
    assert.equal(calls, beforeOversized);

    for (const buildingType of ['healthcare', 'fireStation', 'policeStation', 'prison', 'welfare', 'post', 'telecom', 'park'] as const) {
      requested = { ...query, buildingType };
      response = { ...result, buildingType, buildings: [] };
      assert.deepEqual((await call(requested)).structuredContent, response);
    }
    requested = { ...query, buildingType: 'education' };
    response = { ...result, buildingType: 'healthcare', buildings: [school] };
    assert.equal((await call(requested)).isError, true);
    response = { ...result, buildingType: 'education', buildings: [school] };
    const found = (await call(requested)).structuredContent;
    assert.deepEqual(found, response);
    const { scope, buildings } = found as BuildingSearchResultV2 & { kind: 'buildings' };
    const status = await client.callTool({ name: 'skylines_building_service_status_get', arguments: {
      scope, building: buildings[0]!.building, includeStorage: false, includeOccupancy: true,
    } });
    assert.deepEqual(status.structuredContent, schoolStatus);
  } finally {
    await client.close();
    await host.close();
  }
});

test('路网窗口按原生位置推进，保留稀疏槽并拒绝错绑和错误游标', () => {
  const binding = entityReadBinding('network.edge.get')!;
  assert.equal(requireEntityReadResult(binding, query, sample, 'edge-fixture'), sample);
  const invalid = (value: unknown, scope = 'edge-fixture') =>
    assert.throws(() => requireEntityReadResult(binding, query, value, scope),
      error => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  invalid(sample, 'other-game');
  invalid({ ...sample, scope: { ...sample.scope, generation: '10' } });
  invalid({ ...sample, edge: { ...sample.edge, version: 8 } });
  invalid({ ...sample, laneWindow: { ...sample.laneWindow, nextOffset: 33 } });
  invalid({ ...sample, laneWindow: { ...sample.laneWindow, entries: [{ ...sample.laneWindow.entries[0], slot: 32 }] } });
  invalid({ ...sample, laneWindow: { ...sample.laneWindow, entries: sample.laneWindow.entries.concat(sample.laneWindow.entries) } });
  invalid({ ...sample, zoneBlockWindow: null });
  invalid({ ...sample, zoneBlockWindow: undefined });
  invalid({ ...sample, zoneBlockWindow: { ...sample.zoneBlockWindow, nextOffset: 15 } });
  invalid({ ...sample, zoneBlockWindow: { ...sample.zoneBlockWindow,
    entries: [{ ...sample.zoneBlockWindow.entries[1]!, side: 'left' }] } });
  invalid({ ...sample, endNode: null, roadControls: sample.roadControls.slice(0, 1) });
  invalid({ ...sample, zoneBlockWindow: { ...sample.zoneBlockWindow, zoningToggle: undefined } });
  const pending = { ...sample, zoneBlockWindow: { offset: 0, totalSlots: null, nextOffset: null,
    entries: [], reason: 'REFRESH_PENDING', zoningToggle: null } };
  assert.equal(requireEntityReadResult(binding, query, pending), pending);
  invalid({ ...pending, zoneBlockWindow: { ...pending.zoneBlockWindow, zoningToggle: sample.zoneBlockWindow.zoningToggle } });
  assert.throws(() => readEntityQuery(binding, { ...query, scope: { ...query.scope, generation: '01' } }),
    error => error instanceof GameClientError && error.code === 'INVALID_ARGUMENT');
});

test('路口的边与车道窗口独立核对，原生端点保留来源与丢失字段', () => {
  const binding = entityReadBinding('network.node.get')!;
  assert.equal(requireEntityReadResult(binding, nodeQuery, nodeSample, 'edge-fixture'), nodeSample);
  const invalid = (value: unknown) => assert.throws(() => requireEntityReadResult(binding, nodeQuery, value),
    error => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
  invalid(sample);
  invalid({ ...nodeSample, node: { ...nodeSample.node, version: 3 } });
  invalid({ ...nodeSample, edgeWindow: { ...nodeSample.edgeWindow, offset: 16, entries: [] } });
  invalid({ ...nodeSample, laneWindow: { ...nodeSample.laneWindow, offset: 0 } });
  const row = nodeSample.laneWindow.entries[0]!;
  const attachment = row.edgeAttachments[0]!;
  for (const edgeAttachments of [[attachment, attachment], [{ ...attachment, laneEndpoint: 'end' }],
    [{ ...attachment, edge: { ...attachment.edge, version: 999 } }], [{ ...attachment, edgeEndpoint: 'end' }],
    [{ ...attachment, lane: row.lane }]])
    invalid({ ...nodeSample, laneWindow: { ...nodeSample.laneWindow, entries: [{ ...row, edgeAttachments }] } });
  const noEdgePage = { ...nodeSample, edgeWindow: null };
  assert.equal(requireEntityReadResult(binding, nodeQuery, noEdgePage), noEdgePage);
  const unmapped = { ...nodeSample, laneWindow: { ...nodeSample.laneWindow, entries: [{ ...row, edgeAttachments: [] }] } };
  assert.equal(requireEntityReadResult(binding, nodeQuery, unmapped), unmapped);
});

test('道路分区预检按确切道路和计划侧核对现有占用与入口', () => {
  const binding = entityReadBinding('network.road.zoning.preflight')!;
  assert.deepEqual(readEntityQuery(binding, zoningQuery), zoningQuery);
  assert.equal(requireEntityReadResult(binding, zoningQuery, zoningSample, query.scope.instanceId), zoningSample);
  const unchanged = { ...zoningSample, currentEnabledSides: 'left', right: noAffectedBlocks, entrances: null, candidateVersion: null,
    nativeDefinition: { state: 'unchanged', reason: null } };
  assert.equal(requireEntityReadResult(binding, zoningQuery, unchanged), unchanged);
  const parallel = { ...zoningSample, candidateVersion: null, netAmount: null,
    nativeDefinition: { state: 'unavailable', reason: 'ROAD_ENDPOINTS_UNCONFIRMED' } };
  assert.equal(requireEntityReadResult(binding, zoningQuery, parallel), parallel);
  const priced = { ...parallel, netAmount: 50, nativeDefinition: { state: 'unavailable', reason: 'ZONING_COST_NOT_ZERO' } };
  assert.equal(requireEntityReadResult(binding, zoningQuery, priced), priced);
  const refund = { ...priced, netAmount: -24 };
  assert.equal(requireEntityReadResult(binding, zoningQuery, refund), refund);
  for (const netAmount of [23, -24]) {
    const prepared = { ...zoningSample, netAmount };
    assert.equal(requireEntityReadResult(binding, zoningQuery, prepared), prepared);
  }
  for (const invalid of [
    { ...zoningSample, requestedEnabledSides: 'right' },
    { ...zoningSample, edge: { ...zoningSample.edge, version: 4 } },
    { ...zoningSample, scope: { ...zoningSample.scope, generation: '10' } },
    { ...zoningSample, left: zoningSample.right },
    { ...zoningSample, right: { ...zoningSample.right, occupiedCellCount: 61 } },
    { ...zoningSample, entrances: { ...zoningSample.entrances, sample: [] } },
    { ...zoningSample, nativeDefinition: { state: 'unavailable', reason: null } },
    { ...zoningSample, candidateVersion: null },
    { ...zoningSample, candidateVersion: 'g'.repeat(64) },
    { ...unchanged, netAmount: 23 },
    { ...zoningSample, netAmount: -2147483648 },
    { ...zoningSample, netAmount: null },
    { ...priced, netAmount: null },
    { ...priced, netAmount: 0 },
    { ...parallel, candidateVersion: zoningSample.candidateVersion },
    { ...unchanged, nativeDefinition: zoningSample.nativeDefinition },
  ]) assert.throws(() => requireEntityReadResult(binding, zoningQuery, invalid), error => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
});

test('普通 MCP 工具共享路网读取并拒绝其他实体的回包', { timeout: 8000 }, async () => {
  const token = randomBytes(32).toString('hex');
  let returned: NetworkEdgeResultV4 = sample;
  let returnedNode: NetworkNodeResultV3 = nodeSample;
  let returnedLane: NetworkLaneResult = laneSample;
  const assetQuery: NetworkAssetQuery = { scope: query.scope, asset: { index: 90, version: 2, nativeId: 'RoadPrefab/双车道' } };
  const assetSample = { kind: 'asset', ...assetQuery, networkKind: 'road', locked: false, requiresContent: true, trackModes: null,
    layers: { required: ['road'], connect: ['road', 'tram'], localConnect: [] },
    geometry: { defaultWidthMetres: 16, elevatedWidthMetres: null, maxSlopeRatio: 0.2, edgeLengthMetres: { min: 8, max: 200 } },
    placement: { onGround: true, floating: false, upgrade: false, upgradeOnly: false, allowParallel: true,
      relativeElevationMetres: { min: -20, max: 40 } },
    groundStraightDefinition: 'availableForAsset',
  } satisfies NetworkAssetResult;
  let returnedAsset: NetworkAssetResult = assetSample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      if (id === 'network.road.zoning.preflight') {
        assert.equal(revision, '4');
        assert.deepEqual(args, zoningQuery);
        return zoningSample;
      }
      if (id === 'network.node.get') {
        assert.equal(revision, '3');
        assert.deepEqual(args, nodeQuery);
        return returnedNode;
      }
      if (id === 'network.lane.get') {
        assert.equal(revision, '1');
        assert.deepEqual(args, laneQuery);
        return returnedLane;
      }
      if (id === 'network.asset.get') {
        assert.equal(revision, '1');
        assert.deepEqual(args, assetQuery);
        return returnedAsset;
      }
      assert.equal(id, 'network.edge.get'); assert.equal(revision, '4'); assert.deepEqual(args, query); return returned;
    }, close: async () => {} } });
  const client = new Client({ name: 'edge-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const name = 'skylines_network_edge_get';
    const tools = (await client.listTools()).tools;
    const zoningTool = 'skylines_road_zoning_preflight';
    assert.equal(tools.find(entry => entry.name === zoningTool)?.annotations?.readOnlyHint, true);
    assert.deepEqual((await client.callTool({ name: zoningTool, arguments: zoningQuery })).structuredContent, zoningSample);
    const tool = tools.find(entry => entry.name === name);
    assert.equal(tool?.annotations?.readOnlyHint, true);
    const nodeName = 'skylines_network_node_get';
    assert.equal(tools.find(entry => entry.name === nodeName)?.annotations?.readOnlyHint, true);
    const call = () => client.callTool({ name, arguments: { ...query } });
    assert.deepEqual((await call()).structuredContent, sample);
    returned = { ...sample, edge: { ...sample.edge, version: 9 } };
    assert.equal((await call()).isError, true);
    returned = { ...sample, roadControls: [...sample.roadControls].reverse() };
    assert.equal((await call()).isError, true);
    returned = { ...sample, roadControls: [{ ...sample.roadControls[0]!, turnRestrictions: null }, sample.roadControls[1]!] };
    assert.deepEqual((await call()).structuredContent, returned);
    const callNode = () => client.callTool({ name: nodeName, arguments: { ...nodeQuery } });
    assert.deepEqual((await callNode()).structuredContent, nodeSample);
    returnedNode = { ...nodeSample, laneWindow: { ...nodeSample.laneWindow,
      entries: [{ ...nodeSample.laneWindow.entries[0]!, startPathNode: { ...nodeSample.laneWindow.entries[0]!.startPathNode, curvePosition: 2 } }] } };
    assert.equal((await callNode()).isError, true);
    returnedNode = { ...nodeSample, signalController: { ...nodeSample.signalController, currentGroup: 0 } };
    assert.equal((await callNode()).isError, true);
    returnedNode = { ...nodeSample, signalController: null };
    assert.deepEqual((await callNode()).structuredContent, returnedNode);
    const laneName = 'skylines_network_lane_get';
    assert.equal(tools.find(entry => entry.name === laneName)?.annotations?.readOnlyHint, true);
    const callLane = () => client.callTool({ name: laneName, arguments: { ...laneQuery } });
    assert.deepEqual((await callLane()).structuredContent, laneSample);
    returnedLane = { ...laneSample, lane: { ...laneSample.lane, version: 17 } };
    assert.equal((await callLane()).isError, true);
    returnedLane = { ...laneSample, scope: { ...laneSample.scope, generation: '10' } };
    assert.equal((await callLane()).isError, true);
    returnedLane = { ...laneSample, middlePathNode: { ...laneSample.middlePathNode, curvePosition: -1 } };
    assert.equal((await callLane()).isError, true);
    returnedLane = { kind: 'unavailable', reason: 'ENTITY_UNAVAILABLE' };
    assert.deepEqual((await callLane()).structuredContent, returnedLane);
    const assetName = 'skylines_network_asset_get';
    assert.equal(tools.find(entry => entry.name === assetName)?.annotations?.readOnlyHint, true);
    const callAsset = () => client.callTool({ name: assetName, arguments: { ...assetQuery } });
    assert.deepEqual((await callAsset()).structuredContent, assetSample);
    for (const invalid of [
      { asset: { ...assetSample.asset, nativeId: 'RoadPrefab/同名旧资产' } },
      { scope: { ...assetSample.scope, generation: '10' } },
      { locked: true },
      { placement: { ...assetSample.placement, relativeElevationMetres: { min: 12, max: 2 } } },
    ]) {
      returnedAsset = { ...assetSample, ...invalid };
      assert.equal((await callAsset()).isError, true);
    }
    returnedAsset = { ...assetSample, trackModes: ['train'], networkKind: 'track', placement: null, geometry: null,
      groundStraightDefinition: 'unsupportedAsset' };
    assert.deepEqual((await callAsset()).structuredContent, returnedAsset);
  } finally {
    await client.close();
    await host.close();
  }
});

test('认证只读 MCP 返回建筑道路核对和三种独立服务观测', { timeout: 8000 }, async () => {
  const token = randomBytes(32).toString('hex');
  const query: BuildingInfrastructureQuery = { scope: { instanceId: 'infrastructure-fixture', generation: '3' },
    building: { index: 71, version: 4 } };
  const sample = { kind: 'infrastructure', ...query, simulationFrame: 24,
    road: { state: 'LINKED', edge: { index: 42, version: 3 } },
    services: [
      { service: 'electricity', reading: { kind: 'observed', nativeConnectionFlag: true, wanted: 0, fulfilled: 0 } },
      { service: 'freshWater', reading: { kind: 'observed', nativeConnectionFlag: false, wanted: 14, fulfilled: 5 } },
      { service: 'sewage', reading: { kind: 'unavailable', reason: 'INVALID_QUANTITY' } },
    ] } satisfies BuildingInfrastructureResult;
  let returned: BuildingInfrastructureResult = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'buildings.infrastructure.get'); assert.equal(revision, '1'); assert.deepEqual(args, query);
      return returned;
    }, close: async () => {} } });
  const client = new Client({ name: 'infrastructure-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const name = 'skylines_building_infrastructure_get';
    const call = () => client.callTool({ name, arguments: { ...query } });
    assert.deepEqual((await call()).structuredContent, sample);
    for (const invalid of [
      { ...sample, building: { ...sample.building, version: 5 } },
      { ...sample, scope: { ...sample.scope, generation: '4' } },
      { ...sample, road: { state: 'LINKED' as const, edge: null } },
      { ...sample, services: [sample.services[0]!, sample.services[0]!, sample.services[2]!] },
    ]) {
      returned = invalid;
      assert.equal((await call()).isError, true);
    }
    returned = { kind: 'unavailable', reason: 'SOURCE_BUSY' };
    assert.deepEqual((await call()).structuredContent, returned);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('MCP 在当前建筑读取设施政策和可选存量、名册及容量', { timeout: 8000 }, async () => {
  const token = randomBytes(32).toString('hex');
  const target: BuildingServiceStatusQueryV2 = { scope: { instanceId: 'service-fixture', generation: '7' },
    building: { index: 66, version: 5 }, includeStorage: true };
  const garbage = { unit: 'garbage', amount: { value: 0, reason: null },
    capacity: { value: null, reason: 'INCOMPLETE_STORAGE' },
    ratedProcessingPerDay: { value: 250, reason: null }, reportedProcessingPerDay: { value: 0, reason: null } } as const;
  const sample = { kind: 'serviceStatus', scope: target.scope, building: target.building, simulationFrame: 41,
    inactivePolicy: false, emptyingPolicy: true, inactiveChange: 'eligible', emptyingChange: 'eligible',
    storage: [garbage] } satisfies BuildingServiceStatusResultV3;
  let requested = target;
  let returned: BuildingServiceStatusResultV3 = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'buildings.service-status.get'); assert.equal(revision, '3'); assert.deepEqual(args, requested);
      return returned;
    }, close: async () => {} } });
  const client = new Client({ name: 'service-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = () => client.callTool({ name: 'skylines_building_service_status_get', arguments: { ...requested } });
    assert.deepEqual((await call()).structuredContent, sample);
    returned = { ...sample, building: { index: 66, version: 6 } };
    assert.equal((await call()).isError, true);
    returned = { ...sample, storage: [garbage, garbage] };
    assert.equal((await call()).isError, true);
    returned = { ...sample, storage: [{ ...garbage, amount: { value: 0, reason: 'SOURCE_BUSY' } }] };
    assert.equal((await call()).isError, true);
    returned = { ...sample, storage: [{ ...garbage, amount: { value: null, reason: null } }] };
    assert.equal((await call()).isError, true);
    requested = { ...target, includeStorage: false };
    returned = sample;
    assert.equal((await call()).isError, true);
    returned = { ...sample, storage: [] };
    assert.deepEqual((await call()).structuredContent, returned);

    const patients = { unit: 'patients', rosterCount: { value: 0, reason: null },
      configuredCapacity: { value: 100, reason: null } } as const;
    const students = { unit: 'students', rosterCount: { value: null, reason: 'ROSTER_UNAVAILABLE' },
      configuredCapacity: { value: 300, reason: null } } as const;
    const occupancy = { ...sample, storage: [], occupancy: [students, patients] };
    returned = occupancy;
    assert.equal((await call()).isError, true);
    requested = { ...requested, includeOccupancy: true };
    assert.deepEqual((await call()).structuredContent, occupancy);
    returned = { ...occupancy, occupancy: [] };
    assert.deepEqual((await call()).structuredContent, returned);
    returned = { ...sample, storage: [] };
    assert.equal((await call()).isError, true);
    returned = { ...occupancy, occupancy: [students, students] };
    assert.equal((await call()).isError, true);
    returned = { ...occupancy, occupancy: [{ ...patients, rosterCount: { value: null, reason: null } }] };
    assert.equal((await call()).isError, true);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('MCP 地区目录保留同名地区及引用，并拒绝过期或缺损页', { timeout: 8000 }, async () => {
  const token = randomBytes(32).toString('hex');
  const query: DistrictListQuery = { scope: { instanceId: 'district-catalogue', generation: '7' }, districtType: 'district', offset: 0 };
  const first: DistrictListResult = { kind: 'districts', ...query, simulationFrame: 44, totalSlots: 17, nextOffset: 16,
    entries: Array.from({ length: 16 }, (_, slot) => ({
      slot, district: { index: 80 + slot, version: 2 }, nativeLabel: { value: '河畔区', reason: null }, center: { x: slot * 50, y: 4, z: 60 },
    })) };
  let requested = query;
  let response: unknown = first;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'districts.list'); assert.equal(revision, '1'); assert.deepEqual(args, requested);
      return response;
    }, close: async () => {} },
  });
  const client = new Client({ name: 'district-directory-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = () => client.callTool({ name: 'skylines_districts_list', arguments: { ...requested } });
    assert.deepEqual((await call()).structuredContent, first);
    requested = { ...query, offset: 16 };
    const last = { ...first, ...requested, simulationFrame: 47, nextOffset: null,
      entries: [{ slot: 16, district: { index: 300, version: 4 }, nativeLabel: { value: null, reason: 'READ_FAILED' }, center: null }] };
    response = last;
    assert.deepEqual((await call()).structuredContent, last);
    for (const unequal of [
      { districtType: 'overlay' }, { scope: { ...query.scope, generation: '8' } }, { offset: 0 },
      { nextOffset: 17 }, { totalSlots: 15 }, { entries: [] },
      { entries: [{ ...last.entries[0], nativeLabel: { value: null, reason: null } }] },
    ]) {
      response = { ...last, ...unequal };
      assert.equal((await call()).isError, true);
    }
    requested = { ...query, districtType: 'overlay' };
    response = { ...first, ...requested, totalSlots: 0, nextOffset: null, entries: [] };
    assert.deepEqual((await call()).structuredContent, response);
    response = { kind: 'unavailable', reason: 'DISTRICT_WINDOW_CHANGED' };
    assert.deepEqual((await call()).structuredContent, response);
  } finally {
    await client.close();
    await host.close();
  }
});

test('MCP 设施辖区保留原生槽位、空名单及不存在的名单', { timeout: 8000 }, async () => {
  const token = randomBytes(32).toString('hex');
  const query: BuildingServiceDistrictsQuery = { scope: { instanceId: 'districts-city', generation: '7' },
    building: { index: 20, version: 3 }, districtType: 'district', offset: 16 };
  const sample: BuildingServiceDistrictsResult = { kind: 'serviceDistricts', ...query, simulationFrame: 44,
    totalSlots: 18, nextOffset: null, entries: [{ slot: 16, district: { index: 21, version: 4 } }, { slot: 17, district: null }] };
  let requested = query;
  let response: unknown = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'buildings.service-districts.get'); assert.equal(revision, '1'); assert.deepEqual(args, requested);
      return response;
    }, close: async () => {} },
  });
  const client = new Client({ name: 'facility-district-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = () => client.callTool({ name: 'skylines_building_service_districts_get', arguments: { ...requested } });
    assert.deepEqual((await call()).structuredContent, sample);
    for (const invalid of [
      { building: { ...query.building, version: 2 } }, { scope: { ...query.scope, generation: '6' } },
      { districtType: 'overlay' }, { offset: 0 }, { totalSlots: 15 }, { nextOffset: 18 },
      { entries: sample.entries.slice(0, 1) }, { entries: [sample.entries[0], sample.entries[0]] },
      { totalSlots: null, entries: [] },
    ]) {
      response = { ...sample, ...invalid };
      assert.equal((await call()).isError, true);
    }
    requested = { ...query, districtType: 'overlay', offset: 0 };
    for (const totalSlots of [null, 0]) {
      response = { ...sample, ...requested, totalSlots, entries: [] };
      assert.deepEqual((await call()).structuredContent, response);
    }
    response = { kind: 'unavailable', reason: 'DISTRICT_WINDOW_CHANGED' };
    assert.deepEqual((await call()).structuredContent, response);
  } finally {
    await client.close();
    await host.close();
  }
});

test('MCP 垃圾转运读取绑定车辆登记页，保留载荷、计划和未知槽位', { timeout: 8000 }, async () => {
  const token = randomBytes(32).toString('hex');
  const owned: BuildingGarbageTransfersQuery = { scope: { instanceId: 'transfer-fixture', generation: '7' },
    building: { index: 66, version: 5 }, fleet: 'owned', offset: 16 };
  const truck = { kind: 'transfer', slot: 18, vehicle: { index: 84, version: 2 }, owner: owned.building,
    target: { index: 101, version: 4 }, returning: false, cancelled: false, pathState: 'pending',
    loadedGarbage: 0, plannedPickupGarbage: 220, cargoReason: null } as const;
  const missing = { kind: 'unavailable', slot: 19, reason: 'VEHICLE_UNAVAILABLE' } as const;
  const page = { kind: 'garbageTransfers', ...owned, simulationFrame: 222, totalSlots: 40, nextOffset: 32,
    entries: [truck, missing] } satisfies BuildingGarbageTransfersResult;
  let query = owned;
  let returned: BuildingGarbageTransfersResult = page;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'buildings.garbage-transfers.get'); assert.equal(revision, '1'); assert.deepEqual(args, query);
      return returned;
    }, close: async () => {} } });
  const client = new Client({ name: 'transfer-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = () => client.callTool({ name: 'skylines_building_garbage_transfers_get', arguments: { ...query } });
    assert.deepEqual((await call()).structuredContent, page);
    for (const wrong of [
      { ...page, fleet: 'visiting' as const },
      { ...page, nextOffset: 33 },
      { ...page, entries: [missing, truck] },
      { ...page, entries: [{ ...truck, owner: { index: 66, version: 6 } }] },
      { ...page, entries: [{ ...truck, cargoReason: 'LAYOUT_UNAVAILABLE' }] },
    ]) {
      returned = wrong;
      assert.equal((await call()).isError, true);
    }
    query = { ...owned, fleet: 'visiting', offset: 0 };
    returned = { ...page, ...query, nextOffset: null, totalSlots: 1, entries: [
      { ...truck, slot: 0, owner: truck.target, target: owned.building, cargoReason: 'LAYOUT_UNAVAILABLE',
        loadedGarbage: null, plannedPickupGarbage: null },
    ] };
    assert.deepEqual((await call()).structuredContent, returned);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('MCP 按建筑分页读取升级，保留安装覆盖范围并拒绝错配响应', { timeout: 8000 }, async () => {
  const token = randomBytes(32).toString('hex');
  const query: BuildingUpgradesQuery = { scope: { instanceId: 'upgrade-fixture', generation: '3' },
    building: { index: 71, version: 4 }, offset: 16 };
  const upgrade = { slot: 17, source: 'upgrade', ref: { index: 21, version: 2 }, name: 'Extension',
    nativeId: 'upgrade:extension', locked: true, externalLot: true, maxPerBuilding: 1,
    observedInstalled: 1, baseUpgradeCost: 2500 } as const;
  const module = { slot: 23, source: 'module', ref: { index: 22, version: 1 }, name: null,
    nativeId: null, locked: false, externalLot: null, maxPerBuilding: null,
    observedInstalled: null, baseUpgradeCost: null } as const;
  const sample = { kind: 'upgrades', ...query, simulationFrame: 39, totalSlots: 40, nextOffset: 32,
    installedCoverage: 'partial', entries: [upgrade, module] } satisfies BuildingUpgradesResult;
  let returned: BuildingUpgradesResult = sample;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'buildings.upgrades.list'); assert.equal(revision, '1'); assert.deepEqual(args, query);
      return returned;
    }, close: async () => {} } });
  const client = new Client({ name: 'upgrade-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const name = 'skylines_building_upgrades_list';
    const call = () => client.callTool({ name, arguments: { ...query } });
    assert.equal((await client.listTools()).tools.find(tool => tool.name === name)?.annotations?.readOnlyHint, true);
    assert.deepEqual((await call()).structuredContent, sample);
    returned = { ...sample, installedCoverage: 'missing', entries: [{ ...upgrade, observedInstalled: null }, module] };
    assert.deepEqual((await call()).structuredContent, returned);
    for (const invalid of [
      { ...sample, building: { ...query.building, version: 5 } },
      { ...sample, scope: { ...query.scope, generation: '4' } },
      { ...sample, offset: 0 },
      { ...sample, nextOffset: 31 },
      { ...sample, entries: [module, upgrade] },
      { ...sample, entries: [upgrade, { ...module, observedInstalled: 0 }] },
      { ...sample, installedCoverage: 'missing' as const },
    ]) {
      returned = invalid;
      assert.equal((await call()).isError, true);
    }
    returned = { kind: 'unavailable', reason: 'OFFSET_OUT_OF_RANGE' };
    assert.deepEqual((await call()).structuredContent, returned);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('MCP 按同一登记槽读取升级预检与原生定义，校验确切来源', { timeout: 8000 }, async () => {
  const token = randomBytes(32).toString('hex');
  const query: BuildingUpgradePreflightQuery = { scope: { instanceId: 'upgrade-preflight-fixture', generation: '3' },
    building: { index: 71, version: 4 }, upgrade: { index: 12, version: 1, nativeId: 'upgrade:garage' }, slot: 3 };
  const sample = { kind: 'upgradePreflight', ...query, simulationFrame: 40, mode: 'fixed', locked: false,
    localLimit: 'reached', cityLimit: 'notRestricted', fixedPose: { position: [64, 32, 16], rotation: [0, 1, 0, 0] },
  } satisfies BuildingUpgradePreflightResult;
  const defined = { kind: 'observed', ...query, ...sample.fixedPose, existingUpgrades: 1, newNetworkCourses: 2, newAreas: 0,
  } satisfies BuildingUpgradeDefinitionResultV13;
  let returned: BuildingUpgradePreflightResult = sample;
  let definition: BuildingUpgradeDefinitionResultV13 = defined;
  let requestDefinition: BuildingUpgradeDefinitionQueryV5 = query;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    limits: { ...probeLimits, messagesPerWindow: 96 },
    game: { call: async (id, revision, args) => {
      if (id === 'buildings.upgrades.definition.get') {
        assert.equal(revision, '13'); assert.deepEqual(args, requestDefinition);
        return definition;
      }
      assert.equal(revision, '1'); assert.deepEqual(args, query);
      assert.equal(id, 'buildings.upgrades.preflight');
      return returned;
    }, close: async () => {} } });
  const client = new Client({ name: 'upgrade-preflight-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const call = () => client.callTool({ name: 'skylines_building_upgrade_preflight', arguments: { ...query } });
    assert.deepEqual((await call()).structuredContent, sample);
    returned = { ...sample, mode: 'positioned', fixedPose: null, localLimit: 'unknown', cityLimit: 'reached' };
    assert.deepEqual((await call()).structuredContent, returned);
    for (const invalid of [
      { ...sample, slot: 4 },
      { ...sample, scope: { ...sample.scope, generation: '4' } },
      { ...sample, upgrade: { ...sample.upgrade, nativeId: 'upgrade:other' } },
      { ...sample, mode: 'positioned' as const },
      { ...sample, fixedPose: { ...sample.fixedPose, rotation: [0, 0, 0, 0] } },
      { ...sample, mode: 'module' as const, fixedPose: null },
    ]) {
      returned = invalid;
      assert.equal((await call()).isError, true);
    }
    returned = { kind: 'unavailable', reason: 'UPGRADE_CHANGED' };
    assert.deepEqual((await call()).structuredContent, returned);

    const readDefinition = () => client.callTool({ name: 'skylines_building_upgrade_definition_get', arguments: { ...requestDefinition } });
    assert.deepEqual((await readDefinition()).structuredContent, defined);
    for (const invalid of [
      { ...defined, building: { ...defined.building, version: 5 } },
      { ...defined, upgrade: { ...defined.upgrade, nativeId: 'upgrade:other' } },
      { ...defined, slot: 2 },
      { ...defined, scope: { ...defined.scope, generation: '4' } },
      { ...defined, rotation: [0, 0, 0, 0] },
    ]) {
      definition = invalid;
      assert.equal((await readDefinition()).isError, true);
    }
    definition = { kind: 'unavailable', reason: 'UPGRADE_MODE_UNSUPPORTED' };
    assert.deepEqual((await readDefinition()).structuredContent, definition);

    const cost = { kind: 'observed', initialObjectCost: 0, simulationFrame: 245 } as const;
    definition = { ...defined, nativeCost: cost };
    assert.equal((await readDefinition()).isError, true);
    requestDefinition = { ...query, includeCost: true };
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    definition = { ...defined, nativeCost: { kind: 'unavailable', reason: 'VALUE_UNCONFIRMED' } };
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    definition = defined;
    assert.equal((await readDefinition()).isError, true);

    const site = { kind: 'observed', issues: [{ code: 'OverlapExisting', severity: 'error', against: query.building }] } as const;
    requestDefinition = { ...query, includeObjectSite: true };
    definition = { ...defined, objectSite: { kind: site.kind, issues: [...site.issues] } };
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    requestDefinition = { ...requestDefinition, includeCost: true };
    assert.equal((await readDefinition()).isError, true);
    definition = { ...definition, nativeCost: cost };
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    requestDefinition = { ...requestDefinition, includeAreaValidation: true };
    assert.equal((await readDefinition()).isError, true);
    const area = { kind: 'observed', areasChecked: 1, trianglesChecked: 2,
      issues: [{ area: 0, role: 'area', code: 'OverlapExisting', severity: 'error', existingEntity: query.building }] } as const;
    const withArea = { ...definition, newAreas: 1, areaValidation: { ...area, issues: [...area.issues] } };
    definition = withArea;
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    for (const invalid of [
      { ...withArea, newAreas: 2 },
      { ...withArea, areaValidation: { ...withArea.areaValidation, issues: [{ ...area.issues[0], area: 1 }] } },
      { ...withArea, areaValidation: { ...withArea.areaValidation, issues: [{ ...area.issues[0], role: 'areaAgainstOwner' as const }] } },
    ]) {
      definition = invalid;
      assert.equal((await readDefinition()).isError, true);
    }
    requestDefinition = { ...requestDefinition, includeNetworkValidation: true };
    definition = withArea;
    assert.equal((await readDefinition()).isError, true);
    const network = { kind: 'observed', coursesObserved: 2, nodesObserved: 3, segmentsChecked: 2, issues: [
      { segment: 0, code: 'OverlapExisting', severity: 'error', position: [64, 32, 16],
        against: { kind: 'existing', ...query.building } },
    ] } satisfies Extract<NonNullable<Extract<BuildingUpgradeDefinitionResultV13, { kind: 'observed' }>['networkValidation']>, { kind: 'observed' }>;
    definition = { ...withArea, networkValidation: network };
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    definition = { ...withArea, networkValidation: { ...network, coursesObserved: 3 } };
    assert.equal((await readDefinition()).isError, true);
    definition = { ...withArea, networkValidation: { ...network, issues: [
      { ...network.issues[0]!, against: { kind: 'candidate', segment: 0 } },
    ] } };
    assert.equal((await readDefinition()).isError, true);
    definition = { ...withArea, networkValidation: { kind: 'unavailable', reason: 'NETWORK_INPUT_UNSUPPORTED' } };
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    requestDefinition = { ...requestDefinition, includeNetworkValidation: false };
    assert.equal((await readDefinition()).isError, true);
    const quote = { kind: 'observed', objectCost: 0, areaCost: 0, networkCost: 75,
      totalCost: 75, treasury: 70, covered: false, simulationFrame: cost.simulationFrame } as const;
    definition = { ...withArea, constructionQuote: quote };
    assert.equal((await readDefinition()).isError, true);
    requestDefinition = { ...requestDefinition, includeQuote: true };
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    definition = withArea;
    assert.equal((await readDefinition()).isError, true);
    for (const invalid of [
      { ...quote, totalCost: 74 },
      { ...quote, covered: true },
      { ...quote, simulationFrame: quote.simulationFrame + 1 },
    ]) {
      definition = { ...withArea, constructionQuote: invalid };
      assert.equal((await readDefinition()).isError, true);
    }
    definition = { ...withArea, constructionQuote: { kind: 'unavailable', reason: 'LAYOUT_UNSUPPORTED' } };
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    requestDefinition = { ...query, includeQuote: true, includeObjectSite: true };
    const bare = { ...defined, newAreas: 0, newNetworkCourses: 0,
      objectSite: { kind: 'observed', issues: [] },
      constructionQuote: { ...quote, objectCost: 75, networkCost: 0 },
      objectApplication: 'prepared',
    } satisfies BuildingUpgradeDefinitionResultV13;
    definition = bare;
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    const preparedAreas = { ...bare, newAreas: 2 } satisfies BuildingUpgradeDefinitionResultV13;
    definition = preparedAreas;
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    requestDefinition = { ...requestDefinition, includeAreaValidation: true };
    const groupedAreas = { kind: 'observed', areasChecked: 2, trianglesChecked: 4, issues: [] } as const;
    definition = { ...preparedAreas, areaValidation: { ...groupedAreas, issues: [] } };
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    definition = { ...preparedAreas, areaValidation: { ...groupedAreas, trianglesChecked: 0, issues: [] } };
    assert.equal((await readDefinition()).isError, true);
    definition = { ...preparedAreas, areaValidation: { ...groupedAreas, issues: [...area.issues] } };
    assert.equal((await readDefinition()).isError, true);
    requestDefinition = { ...query, includeQuote: true, includeObjectSite: true };
    for (const invalid of [
      { ...preparedAreas, constructionQuote: { ...bare.constructionQuote, areaCost: 1, totalCost: 76 } },
      { ...bare, constructionQuote: { kind: 'unavailable', reason: 'SOURCE_UNAVAILABLE' } as const },
      { ...bare, newNetworkCourses: 1 },
      { ...bare, objectSite: { kind: site.kind, issues: [...site.issues] } },
      { ...bare, objectApplication: 'site-blocked' as const },
    ]) {
      definition = invalid;
      assert.equal((await readDefinition()).isError, true);
    }
    requestDefinition = { ...requestDefinition, includeNetworkValidation: true };
    const preparedNetwork = { ...bare, newNetworkCourses: 2, constructionQuote: quote,
      networkValidation: { ...network, issues: [] } } satisfies BuildingUpgradeDefinitionResultV13;
    definition = preparedNetwork;
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    definition = { ...preparedNetwork, networkValidation: network };
    assert.equal((await readDefinition()).isError, true);
    requestDefinition = { ...requestDefinition, includeAreaValidation: true };
    const preparedJoint = { ...preparedNetwork, newAreas: 2, areaValidation: { ...groupedAreas, issues: [] } } satisfies BuildingUpgradeDefinitionResultV13;
    definition = preparedJoint;
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    definition = { ...preparedJoint, networkValidation: { ...network, issues: [{ segment: 0,
      code: 'OverlapProposedArea', severity: 'error', position: [64, 32, 16] }] } };
    assert.equal((await readDefinition()).isError, true);
    const connectionPoint = { road: { index: 300, version: 5 }, curvePosition: 0.4,
      roadPosition: [12, 0, 90], attachedNodePosition: [12, 0, 105] };
    const jointValidation = { kind: 'observed', newSegmentsChecked: 2, existingRoadsChecked: 3, proposedAreasIncluded: true,
      issues: [{ source: { kind: 'existing', index: 301, version: 5 }, against: { kind: 'candidate', part: 1 },
        code: 'OverlapExisting', severity: 'error', position: [12, 0, 90] }],
    } as const;
    const existingRoad = { ...preparedJoint, objectApplication: 'unavailable',
      constructionQuote: { kind: 'unavailable', reason: 'NETWORK_COST_UNCONFIRMED' },
      networkValidation: { kind: 'existingConnections', coursesObserved: 2, connections: [connectionPoint,
        { ...connectionPoint, road: { index: 301, version: 5 }, nativeReferenceRetained: true },
        { ...connectionPoint, road: { index: 302, version: 5 }, nativeReferenceRetained: false },
      ], jointValidation },
    } satisfies BuildingUpgradeDefinitionResultV13;
    definition = existingRoad;
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    definition = { ...existingRoad, newNetworkCourses: 1 };
    assert.equal((await readDefinition()).isError, true);
    for (const invalidJoint of [
      { ...jointValidation, newSegmentsChecked: 1 },
      { ...jointValidation, existingRoadsChecked: 2 },
    ]) {
      definition = { ...existingRoad, networkValidation: { ...existingRoad.networkValidation, jointValidation: invalidJoint } };
      assert.equal((await readDefinition()).isError, true);
    }
    const laneConnection = { road: { index: 301, version: 5 }, roadLane: 6, attachedLane: 2,
      direction: 'intoRoad', uses: ['road'], endpoint: { kind: 'candidate', part: 1, atEnd: true },
    } as const;
    const clearJoint = { ...jointValidation, issues: [], laneValidation: { kind: 'observed', retainedOriginalLanes: 8,
      connections: [laneConnection],
    } } as const;
    definition = { ...existingRoad, networkValidation: { ...existingRoad.networkValidation, jointValidation: clearJoint } };
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    const linkedPrice = { ...existingRoad, networkValidation: { ...existingRoad.networkValidation, jointValidation: clearJoint },
      constructionQuote: { kind: 'observed', objectCost: 75, areaCost: 0, networkCost: -90, totalCost: -15,
        treasury: -20, covered: true, simulationFrame: 12,
        linkedNetwork: { newSegmentsCost: 40, existingRoads: [
          { road: { index: 300, version: 5 }, amount: -150 },
          { road: { index: 301, version: 5 }, amount: 20 },
          { road: { index: 302, version: 5 }, amount: 0 },
        ] },
      },
    } satisfies BuildingUpgradeDefinitionResultV13;
    definition = linkedPrice;
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    const detail = linkedPrice.constructionQuote.linkedNetwork;
    for (const existingRoads of [
      [{ ...detail.existingRoads[0]!, amount: -149 }, ...detail.existingRoads.slice(1)],
      [detail.existingRoads[0]!, { ...detail.existingRoads[1]!, road: detail.existingRoads[0]!.road }, detail.existingRoads[2]!],
      [detail.existingRoads[0]!, { ...detail.existingRoads[1]!, road: { index: 301, version: 6 } }, detail.existingRoads[2]!],
    ]) {
      definition = { ...linkedPrice, constructionQuote: { ...linkedPrice.constructionQuote, linkedNetwork: { ...detail, existingRoads } } };
      assert.equal((await readDefinition()).isError, true);
    }
    definition = { ...linkedPrice, networkValidation: { ...linkedPrice.networkValidation, jointValidation: { ...clearJoint, proposedAreasIncluded: false } } };
    assert.equal((await readDefinition()).isError, true);
    const wrongRoad = { ...laneConnection, road: { index: 302, version: 5 } };
    definition = { ...existingRoad, networkValidation: { ...existingRoad.networkValidation, jointValidation: {
      ...clearJoint, laneValidation: { ...clearJoint.laneValidation, connections: [wrongRoad] },
    } } };
    assert.equal((await readDefinition()).isError, true);
    definition = { ...existingRoad, constructionQuote: quote };
    assert.equal((await readDefinition()).isError, true);
    definition = { ...existingRoad, objectApplication: 'prepared' };
    assert.equal((await readDefinition()).isError, true);
    requestDefinition = { ...query, includeQuote: true, includeObjectSite: true };
    definition = { ...bare, objectApplication: 'site-blocked', objectSite: { kind: site.kind, issues: [...site.issues] } };
    assert.deepEqual((await readDefinition()).structuredContent, definition);
    requestDefinition = { ...query, includeQuote: true };
    definition = bare;
    assert.equal((await readDefinition()).isError, true);
    definition = { ...defined, nativeCost: cost };
    assert.equal((await readDefinition()).isError, true);
  } finally { try { await client.close(); } finally { await host.close(); } }
});

test('只读 MCP 区分同楼的不同雇主，回包保留实时窗口和缺失名册', { timeout: 8000 }, async () => {
  const token = randomBytes(32).toString('hex');
  const scope = { instanceId: 'workplace-fixture', generation: '4' };
  const building = { index: 82, version: 3 };
  const employer = { index: 91, version: 4 };
  const otherEmployer = { index: 92, version: 1 };
  const query: WorkplaceQuery = { scope, building, employer: null, offset: 0 };
  const workplaces = {
    kind: 'workplaces', scope, building, simulationFrame: 100,
    directEmployer: false, offset: 0, totalSlots: 32, nextOffset: 16,
    entries: [{ slot: 1, employer }, { slot: 3, employer: otherEmployer }],
  } satisfies WorkplaceResultV3;
  const employees = {
    kind: 'workplace', scope, building, employer, simulationFrame: 101,
    maximumWorkers: 6, offset: 0, totalSlots: 3, nextOffset: null, entries: [
      { slot: 0, citizen: { index: 7, version: 3 }, assignedToEmployer: false, inEmployerBuilding: true,
        workerEducationLevel: 4, jobEducationLevel: null, workActivity: null, workTravel: null },
      { slot: 1, citizen: null, assignedToEmployer: null, inEmployerBuilding: null,
        workerEducationLevel: null, jobEducationLevel: null, workActivity: null, workTravel: null },
      { slot: 2, citizen: { index: 9, version: 1 }, assignedToEmployer: true, inEmployerBuilding: true,
        workerEducationLevel: 3, jobEducationLevel: 2, workActivity: 'workingAtEmployer', workTravel: null },
    ],
  } satisfies WorkplaceResultV3;
  let returned: unknown = workplaces;
  let expected: WorkplaceQuery = query;
  const host = await startHttpHost({ port: 0, authorization: { token, profileId: 'reader', scopes: ['read'] },
    game: { call: async (id, revision, args) => {
      assert.equal(id, 'workplaces.get'); assert.equal(revision, '3'); assert.deepEqual(args, expected);
      return returned;
    }, close: async () => {} } });
  const client = new Client({ name: 'workplace-fixture', version: '1' }, { capabilities: {} });
  try {
    await client.connect(new StreamableHTTPClientTransport(host.url, { requestInit: { headers: { authorization: `Bearer ${token}` } } }));
    const name = 'skylines_workplaces_get';
    const call = () => client.callTool({ name, arguments: { ...expected } });
    assert.equal((await client.listTools()).tools.find(tool => tool.name === name)?.annotations?.readOnlyHint, true);
    assert.deepEqual((await call()).structuredContent, workplaces);

    expected = { ...query, employer };
    returned = employees;
    assert.deepEqual((await call()).structuredContent, employees);
    returned = { ...employees, entries: [...employees.entries.slice(0, 2), {
      ...employees.entries[2]!, inEmployerBuilding: false, workActivity: 'travellingToEmployer',
      workTravel: { kind: 'pedestrianLane', lane: { index: 18, version: 2 } },
    }] };
    assert.deepEqual((await call()).structuredContent, returned);
    for (const totalSlots of [null, 0]) {
      returned = { ...employees, totalSlots, entries: [] };
      assert.deepEqual((await call()).structuredContent, returned);
    }
    for (const invalid of [
      { ...employees, employer: otherEmployer },
      { ...employees, scope: { ...scope, generation: '3' } },
      { ...employees, entries: employees.entries.slice(0, 1) },
      { ...employees, totalSlots: null, nextOffset: 16, entries: [] },
      { ...employees, entries: [employees.entries[0]!, { ...employees.entries[1]!, inEmployerBuilding: true }, employees.entries[2]!] },
      { ...employees, entries: [{ ...employees.entries[0]!, workActivity: 'arrivedAtEmployer' }, ...employees.entries.slice(1)] },
      { ...employees, entries: [...employees.entries.slice(0, 2), { ...employees.entries[2]!, workTravel: { kind: 'pedestrianLane', lane: { index: 18, version: 2 } } }] },
      { ...employees, entries: [...employees.entries.slice(0, 2), { ...employees.entries[2]!, inEmployerBuilding: false }] },
    ]) {
      returned = invalid;
      assert.equal((await call()).isError, true);
    }
  } finally { try { await client.close(); } finally { await host.close(); } }
});
