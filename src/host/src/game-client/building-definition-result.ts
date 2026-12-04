import { requireContract, schemaIds, type BuildingDefinitionQueryV4, type BuildingDefinitionResultV5,
  type BuildingRelocationDefinitionV2, type BuildingRelocationQueryV2, type BuildingUpgradeDefinitionQueryV5, type BuildingUpgradeDefinitionResultV13,
  type BuildingUpgradePreflightQuery } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';
import { validReadScope } from './read-scope.ts';

export function readBuildingDefinitionQuery(value: unknown): BuildingDefinitionQueryV4 {
  requireContract(schemaIds.BuildingDefinitionQueryV4, value);
  const query = value as BuildingDefinitionQueryV4;
  if (!validReadScope(query.scope) || query.asset.index === 0 && query.asset.version === 0)
    throw new GameClientError('INVALID_ARGUMENT', '原生定义需要当前加载的确切资产引用。');
  return cloneBuildingDefinitionQuery(query);
}

export function cloneBuildingDefinitionQuery(query: BuildingDefinitionQueryV4): BuildingDefinitionQueryV4 {
  return { scope: { ...query.scope }, asset: { ...query.asset }, pose: { ...query.pose },
    ...(query.includeRootValidation !== undefined ? { includeRootValidation: query.includeRootValidation } : {}),
    ...(query.includeAreaValidation !== undefined ? { includeAreaValidation: query.includeAreaValidation } : {}),
    ...(query.includeNetworkValidation !== undefined ? { includeNetworkValidation: query.includeNetworkValidation } : {}) };
}

export function requireBuildingDefinitionResult(query: BuildingDefinitionQueryV4, value: unknown, instanceId?: string): BuildingDefinitionResultV5 {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '原生定义与原资产、姿态或加载范围不符。');
  try { requireContract(schemaIds.BuildingDefinitionResultV5, value); }
  catch { throw invalid(); }
  const result = value as BuildingDefinitionResultV5;
  if (result.kind === 'unavailable') return result;
  const { scope, asset, pose, position, rotation, areaNodes, areaDefinitions, definitionBounds, areaValidation, networkValidation, netCourses } = result;
  if (!validReadScope(scope, instanceId) || scope.instanceId !== query.scope.instanceId || scope.generation !== query.scope.generation ||
      (result.rootValidation !== undefined) !== (query.includeRootValidation === true) ||
      (areaValidation !== undefined) !== (query.includeAreaValidation === true) ||
      (networkValidation !== undefined) !== (query.includeNetworkValidation === true) ||
      (networkValidation?.kind === 'observed' && !matchesNetworkValidation(netCourses, networkValidation)) ||
      (areaValidation?.kind === 'observed' && (areaValidation.areasChecked !== areaDefinitions ||
        areaValidation.trianglesChecked > Math.max(0, areaNodes - 3 * areaDefinitions) ||
        !matchesAreaIssues(areaDefinitions, areaValidation.issues))) ||
      asset.index !== query.asset.index || asset.version !== query.asset.version || asset.nativeId !== query.asset.nativeId ||
      pose.x !== query.pose.x || pose.z !== query.pose.z || pose.headingDegrees !== query.pose.headingDegrees ||
      position[0] !== Math.fround(pose.x) || position[2] !== Math.fround(pose.z) ||
      (areaDefinitions === 0 ? areaNodes !== 0 : areaNodes < areaDefinitions * 2) ||
      position.some((coordinate, axis) => definitionBounds.min[axis]! > coordinate || definitionBounds.max[axis]! < coordinate) ||
      !matchesHeading(rotation, query.pose.headingDegrees))
    throw invalid();
  return result;
}

export function readBuildingRelocationQuery(value: unknown): BuildingRelocationQueryV2 {
  requireContract(schemaIds.BuildingRelocationQueryV2, value);
  const query = value as BuildingRelocationQueryV2;
  if (!validReadScope(query.scope)) throw new GameClientError('INVALID_ARGUMENT', '建筑迁移定义需要当前加载代次。');
  return structuredClone(query);
}

export function requireBuildingRelocationResult(query: BuildingRelocationQueryV2, value: unknown, instanceId?: string): BuildingRelocationDefinitionV2 {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '迁移定义与原建筑、目的姿态或加载范围不符。');
  try { requireContract(schemaIds.BuildingRelocationDefinitionV2, value); }
  catch { throw invalid(); }
  const result = value as BuildingRelocationDefinitionV2;
  if (result.kind === 'unavailable') return result;
  const { scope, building, pose, from, to, rootValidation } = result;
  if (!validReadScope(scope, instanceId) || scope.instanceId !== query.scope.instanceId || scope.generation !== query.scope.generation ||
      building.index !== query.building.index || building.version !== query.building.version ||
      pose.x !== query.pose.x || pose.z !== query.pose.z || pose.headingDegrees !== query.pose.headingDegrees ||
      to.position[0] !== Math.fround(pose.x) || to.position[2] !== Math.fround(pose.z) ||
      (rootValidation !== undefined) !== (query.includeRootValidation === true) ||
      !unitRotation(from.rotation) || !matchesHeading(to.rotation, pose.headingDegrees)) throw invalid();
  return result;
}

export function readBuildingUpgradeQuery(value: unknown): BuildingUpgradeDefinitionQueryV5 {
  requireContract(schemaIds.BuildingUpgradeDefinitionQueryV5, value);
  const query = value as BuildingUpgradeDefinitionQueryV5;
  if (!validReadScope(query.scope)) throw new GameClientError('INVALID_ARGUMENT', '建筑升级定义需要当前加载代次。');
  return structuredClone(query);
}

export function matchesBuildingUpgradeTarget(query: BuildingUpgradePreflightQuery, result: BuildingUpgradePreflightQuery): boolean {
  return query.building.index === result.building.index && query.building.version === result.building.version &&
    query.slot === result.slot && query.upgrade.index === result.upgrade.index && query.upgrade.version === result.upgrade.version &&
    query.upgrade.nativeId === result.upgrade.nativeId;
}

export function requireBuildingUpgradeDefinition(query: BuildingUpgradeDefinitionQueryV5, value: unknown, instanceId?: string): BuildingUpgradeDefinitionResultV13 {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '升级定义与原主体、升级资产或加载范围不符。');
  try { requireContract(schemaIds.BuildingUpgradeDefinitionResultV13, value); }
  catch { throw invalid(); }
  const result = value as BuildingUpgradeDefinitionResultV13;
  if (result.kind === 'unavailable') return result;
  const { scope, areaValidation, newAreas, networkValidation, newNetworkCourses, objectSite, constructionQuote: quote,
    nativeCost, objectApplication } = result;
  const issues = objectSite?.kind === 'observed' ? objectSite.issues.length : undefined;
  if (!validReadScope(scope, instanceId) || scope.instanceId !== query.scope.instanceId || scope.generation !== query.scope.generation ||
      !matchesBuildingUpgradeTarget(query, result) || !unitRotation(result.rotation) ||
      (result.nativeCost !== undefined) !== (query.includeCost === true) ||
      (result.objectSite !== undefined) !== (query.includeObjectSite === true) ||
      (areaValidation !== undefined) !== (query.includeAreaValidation === true) ||
      (networkValidation !== undefined) !== (query.includeNetworkValidation === true) ||
      (quote !== undefined) !== (query.includeQuote === true) ||
      (objectApplication !== undefined && (query.includeObjectSite !== true || query.includeQuote !== true ||
        (newNetworkCourses !== 0 && query.includeNetworkValidation !== true) ||
        (objectApplication === 'prepared' && (issues !== 0 || quote?.kind !== 'observed' ||
          (newAreas !== 0 && (quote.areaCost !== 0 ||
            areaValidation !== undefined && (areaValidation.kind !== 'observed' ||
              areaValidation.issues.length !== 0 || areaValidation.trianglesChecked === 0))) ||
          (newNetworkCourses !== 0 && (networkValidation?.kind !== 'observed' ||
            networkValidation.segmentsChecked === 0 || networkValidation.issues.length !== 0)))) ||
        (objectApplication === 'site-blocked' && (issues === undefined || issues === 0)) ||
        (objectApplication === 'unavailable' && issues !== undefined && issues > 0))) ||
      (quote?.kind === 'observed' && (quote.totalCost !== quote.objectCost + quote.areaCost + quote.networkCost ||
        quote.covered !== (Math.max(0, quote.treasury) >= quote.totalCost) ||
        (newAreas === 0 && quote.areaCost !== 0) || (newNetworkCourses === 0 && quote.networkCost !== 0) ||
        !matchesLinkedQuote(result, quote) ||
        (nativeCost !== undefined && (nativeCost.kind !== 'observed' ||
          quote.objectCost !== nativeCost.initialObjectCost || quote.simulationFrame !== nativeCost.simulationFrame)))) ||
      (networkValidation?.kind === 'observed' && !matchesNetworkValidation(newNetworkCourses, networkValidation)) ||
      (networkValidation?.kind === 'existingConnections' && !matchesJointNetwork(newNetworkCourses, newAreas, networkValidation)) ||
      (areaValidation?.kind === 'observed' && (areaValidation.areasChecked !== newAreas ||
        (newAreas === 0 && areaValidation.trianglesChecked !== 0) ||
        !matchesAreaIssues(newAreas, areaValidation.issues)))) throw invalid();
  return result;
}

type UpgradeDefinition = Extract<BuildingUpgradeDefinitionResultV13, { kind: 'observed' }>;

function matchesLinkedQuote(result: UpgradeDefinition, quote: Extract<NonNullable<UpgradeDefinition['constructionQuote']>, { kind: 'observed' }>): boolean {
  const { networkValidation: network, newAreas } = result;
  const detail = quote.linkedNetwork;
  if (network?.kind !== 'existingConnections') return detail === undefined && quote.networkCost >= 0;
  const joint = network.jointValidation;
  if (detail === undefined || joint?.kind !== 'observed' || joint.issues.length !== 0 ||
    joint.laneValidation?.kind !== 'observed' || (newAreas !== 0 && !joint.proposedAreasIncluded) ||
    detail.existingRoads.length !== joint.existingRoadsChecked || (joint.newSegmentsChecked === 0 && detail.newSegmentsCost !== 0)) return false;
  const roads = new Set<string>();
  let debits = detail.newSegmentsCost;
  let credits = 0;
  for (const { road, amount } of detail.existingRoads) {
    roads.add(roadKey(road));
    if (amount >= 0) debits += amount;
    else credits -= amount;
  }
  return roads.size === detail.existingRoads.length && network.connections.some(row => row.nativeReferenceRetained === true) &&
    network.connections.every(({ road }) => roads.has(roadKey(road))) && debits - credits === quote.networkCost &&
    credits <= 2147483647 && debits + quote.objectCost + quote.areaCost <= 2147483647;
}

function roadKey(road: { index: number; version: number }): string { return `${road.index}:${road.version}`; }

function matchesJointNetwork(courses: number, areas: number,
  network: Extract<NonNullable<Extract<BuildingUpgradeDefinitionResultV13, { kind: 'observed' }>['networkValidation']>,
    { kind: 'existingConnections' }>): boolean {
  if (network.coursesObserved !== courses) return false;
  const joint = network.jointValidation;
  if (joint?.kind !== 'observed') return true;
  const roads = new Set(network.connections.map(({ road }) => roadKey(road)));
  if (joint.newSegmentsChecked > courses || joint.proposedAreasIncluded && areas === 0 || roads.size > joint.existingRoadsChecked ||
    !joint.issues.every(({ source, against }) => (source.kind !== 'candidate' || source.part < joint.newSegmentsChecked) &&
      (against?.kind !== 'candidate' || (against.part < joint.newSegmentsChecked &&
        (source.kind !== 'candidate' || against.part !== source.part))))) return false;
  const lanes = joint.laneValidation;
  if (lanes === undefined) return true;
  if (joint.issues.length !== 0) return false;
  if (lanes.kind !== 'observed') return true;
  const retained = new Set(network.connections.filter(row => row.nativeReferenceRetained === true).map(({ road }) => roadKey(road)));
  return lanes.connections.every(({ road, endpoint }) => retained.has(roadKey(road)) &&
    (endpoint.kind !== 'candidate' || endpoint.part < joint.newSegmentsChecked));
}

function matchesAreaIssues(count: number, issues: readonly { area: number; role: string; existingEntity?: object }[]): boolean {
  return issues.every(issue => issue.area < count &&
    (issue.role !== 'areaAgainstOwner' || issue.existingEntity === undefined) &&
    (issue.role !== 'existingAreaAgainstBuilding' || issue.existingEntity !== undefined));
}

function matchesNetworkValidation(courses: number,
  network: Extract<NonNullable<Extract<BuildingDefinitionResultV5, { kind: 'observed' }>['networkValidation']>, { kind: 'observed' }>): boolean {
  const { coursesObserved, nodesObserved, segmentsChecked, issues } = network;
  return coursesObserved === courses && segmentsChecked <= courses && nodesObserved <= courses * 2 &&
    nodesObserved >= (segmentsChecked > 0 ? 2 : courses > 0 ? 1 : 0) &&
    issues.every(issue => issue.segment < segmentsChecked &&
      (issue.against?.kind !== 'candidate' || (issue.against.segment < segmentsChecked && issue.against.segment !== issue.segment)));
}

function unitRotation(rotation: readonly number[]): boolean {
  return Math.abs(rotation.reduce((sum, v) => sum + v * v, 0) - 1) <= 0.0001;
}

function matchesHeading(rotation: readonly number[], heading: number): boolean {
  const halfAngle = heading * Math.PI / 360;
  const dot = rotation[1]! * Math.sin(halfAngle) + rotation[3]! * Math.cos(halfAngle);
  return unitRotation(rotation) && Math.abs(Math.abs(dot) - 1) <= 0.00001;
}
