import { requireContract, schemaIds, type DevelopmentNodePage, type DevelopmentNodeQuery } from '@skylineslink/contracts';
import { validReadScope } from './read-scope.ts';
import { GameClientError } from './game-client.ts';

export function copyDevelopmentNodeQuery(value: unknown): DevelopmentNodeQuery {
  const invalid = () => new GameClientError('INVALID_ARGUMENT', '发展树查询的加载代次或分页参数无效。');
  try { requireContract(schemaIds.DevelopmentNodeQuery, value); } catch { throw invalid(); }
  const query = value as DevelopmentNodeQuery;
  if (!validReadScope(query.scope)) throw invalid();
  return { scope: { ...query.scope }, afterEntityIndex: query.afterEntityIndex, limit: query.limit };
}

export function requireDevelopmentNodePage(query: DevelopmentNodeQuery, value: unknown, instanceId?: string): DevelopmentNodePage {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '发展树响应的加载代次、资格或分页位置不一致。');
  try { requireContract(schemaIds.DevelopmentNodePage, value); } catch { throw invalid(); }
  const result = value as DevelopmentNodePage;
  if (result.kind === 'unavailable') return result;
  const { scope, entries, availablePoints, nextAfterEntityIndex } = result;
  if (!validReadScope(scope, instanceId) || scope.instanceId !== query.scope.instanceId || scope.generation !== query.scope.generation
    || entries.length > query.limit) throw invalid();
  let previous = query.afterEntityIndex ?? -1;
  for (const node of entries) {
    if (node.entityIndex <= previous) throw invalid();
    previous = node.entityIndex;
    if (node.availability === 'eligible' || node.availability === 'insufficientPoints') {
      if (node.pointCost < 0 || availablePoints === null ||
        (node.availability === 'eligible') !== (availablePoints >= node.pointCost)) throw invalid();
    }
    if (node.availability === 'serviceLocked' && node.service === null ||
      node.availability === 'prerequisitesLocked' && node.prerequisiteAlternatives?.length === 0 ||
      node.availability === 'unsupportedCost' && node.pointCost >= 0) throw invalid();
  }
  if (nextAfterEntityIndex !== null && (entries.length !== query.limit || nextAfterEntityIndex !== previous)) throw invalid();
  return result;
}
