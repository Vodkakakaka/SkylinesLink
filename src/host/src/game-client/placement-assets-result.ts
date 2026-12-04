import { requireContract, schemaIds, type PlacementAssetsPageV2, type PlacementAssetsQuery } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';
import { validReadScope } from './read-scope.ts';

export function copyPlacementAssetsQuery(value: unknown): PlacementAssetsQuery {
  requireContract(schemaIds.PlacementAssetsQuery, value);
  const query = value as PlacementAssetsQuery;
  if (!validReadScope(query.scope) || query.group?.index === 0 && query.group.version === 0)
    throw new GameClientError('INVALID_ARGUMENT', '资产目录需要有效的加载代次与组引用。');
  return clonePlacementAssetsQuery(query);
}

export function clonePlacementAssetsQuery(query: PlacementAssetsQuery): PlacementAssetsQuery {
  return { scope: { ...query.scope }, group: query.group && { ...query.group }, page: query.page && { ...query.page } };
}

export function requirePlacementAssetsPage(query: PlacementAssetsQuery, value: unknown, instanceId?: string): PlacementAssetsPageV2 {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '资产目录回包与原加载、组引用或页范围不符。');
  try { requireContract(schemaIds.PlacementAssetsPageV2, value); }
  catch { throw invalid(); }
  const result = value as PlacementAssetsPageV2;
  if (result.kind === 'unavailable') return result;

  const { scope, group, offset, totalSlots, entries, next } = result;
  const end = offset + entries.length;
  if (!validReadScope(scope, instanceId) || scope.instanceId !== query.scope.instanceId || scope.generation !== query.scope.generation ||
      group?.index !== query.group?.index || group?.version !== query.group?.version ||
      offset !== (query.page?.offset ?? 0) || end > totalSlots ||
      (next ? entries.length === 0 || end >= totalSlots || next.offset !== end ||
        query.page !== null && next.membership !== query.page.membership : end !== totalSlots))
    throw invalid();
  return result;
}
