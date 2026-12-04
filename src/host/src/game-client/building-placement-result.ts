import { requireContract, schemaIds, type BuildingPlacementPreflightV2, type BuildingPlacementQuery } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';
import { validReadScope } from './read-scope.ts';

export function readBuildingPlacementQuery(value: unknown): BuildingPlacementQuery {
  requireContract(schemaIds.BuildingPlacementQuery, value);
  const query = value as BuildingPlacementQuery;
  if (!validReadScope(query.scope) || query.asset.index === 0 && query.asset.version === 0)
    throw new GameClientError('INVALID_ARGUMENT', '前置检查需要当前加载的确切资产引用。');
  return cloneBuildingPlacementQuery(query);
}

export function cloneBuildingPlacementQuery(query: BuildingPlacementQuery): BuildingPlacementQuery {
  return { scope: { ...query.scope }, asset: { ...query.asset }, point: { ...query.point } };
}

export function requireBuildingPlacementPreflight(query: BuildingPlacementQuery, value: unknown, instanceId?: string): BuildingPlacementPreflightV2 {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '建造前置事实与原资产、场址或加载范围不符。');
  try { requireContract(schemaIds.BuildingPlacementPreflightV2, value); }
  catch { throw invalid(); }
  const result = value as BuildingPlacementPreflightV2;
  if (result.kind === 'unavailable') return result;

  const { scope, asset, point, tile, terrain } = result;
  const tileFound = tile.state === 'owned' || tile.state === 'unpurchased';
  const terrainValid = terrain.state === 'sampled'
    ? terrain.height !== null && terrain.normal !== null && terrain.normal.y > 0
    : terrain.height === null && terrain.normal === null;
  if (!validReadScope(scope, instanceId) || scope.instanceId !== query.scope.instanceId || scope.generation !== query.scope.generation ||
      asset.index !== query.asset.index || asset.version !== query.asset.version || asset.nativeId !== query.asset.nativeId ||
      point.x !== query.point.x || point.z !== query.point.z ||
      (tileFound ? !tile.ref || tile.ref.index === 0 && tile.ref.version === 0 : tile.ref !== null) || !terrainValid)
    throw invalid();
  return result;
}
