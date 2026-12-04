import { requireContract, schemaIds, type ObjectNameChangeQuery, type ObjectNameQuery, type ObjectNameResultV2 } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';
import { validReadScope } from './read-scope.ts';

export function readObjectNameQuery(value: unknown): ObjectNameQuery {
  requireContract(schemaIds.ObjectNameQuery, value);
  const query = value as ObjectNameQuery;
  if (!validReadScope(query.scope) || isNullRef(query.object))
    throw new GameClientError('INVALID_ARGUMENT', '命名读取需要有效的实体引用与加载代次。');
  return { scope: { ...query.scope }, object: { ...query.object } };
}

export function copyObjectNameChangeQuery(value: unknown): ObjectNameChangeQuery {
  requireContract(schemaIds.ObjectNameChangeQuery, value);
  const query = value as ObjectNameChangeQuery;
  return { ...query, scope: { ...query.scope }, object: { ...query.object }, expectedTarget: { ...query.expectedTarget },
    submissionKey: { ...query.submissionKey } };
}

export function requireObjectNameResult(query: ObjectNameQuery, value: unknown, instanceId?: string): ObjectNameResultV2 {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '命名回包与原对象、加载代次或作用范围不符。');
  try { requireContract(schemaIds.ObjectNameResultV2, value); }
  catch { throw invalid(); }
  const result = value as ObjectNameResultV2;
  if (result.kind === 'unavailable') return result;
  const { scope, requested, target, targetType, streetSegmentSlots, customName, nativeLabel } = result;
  if (!validReadScope(scope, instanceId) || scope.instanceId !== query.scope.instanceId || scope.generation !== query.scope.generation ||
      requested.index !== query.object.index || requested.version !== query.object.version || isNullRef(target) ||
      (targetType === 'street') !== (streetSegmentSlots !== null) ||
      targetType !== 'street' && targetType !== 'vehicle' && (target.index !== requested.index || target.version !== requested.version) ||
      (customName.value === null) !== (customName.reason !== null) || (nativeLabel.value === null) !== (nativeLabel.reason !== null) ||
      customName.value !== null && nativeLabel.value !== customName.value) throw invalid();
  return result;
}

function isNullRef(ref: { index: number; version: number }): boolean {
  return ref.index === 0 && ref.version === 0;
}
