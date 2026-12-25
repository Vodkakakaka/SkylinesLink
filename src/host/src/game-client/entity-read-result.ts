import { requireContract, type CapabilityContracts } from '@skylineslink/contracts';
import { productCapability, type Capability } from '../catalog/catalog.ts';
import { GameClientError } from './game-client.ts';
import { validReadScope } from './read-scope.ts';
import { invalidResult } from './entity-checks.ts';
import { buildingChecks } from './building-read-result.ts';
import { cityChecks } from './city-read-result.ts';
import { spatialChecks, validSearchBounds } from './spatial-read-result.ts';
import { transportChecks } from './transport-read-result.ts';
import { modChecks } from './mod-read-result.ts';

const checks = { ...buildingChecks, ...cityChecks, ...spatialChecks, ...transportChecks, ...modChecks };
type EntityId = keyof typeof checks;
export type EntityQuery = CapabilityContracts[EntityId][0];
type EntityReadResult = CapabilityContracts[EntityId][1];

export function entityReadBinding(id: string, revision?: string): Capability | undefined {
  const binding = Object.hasOwn(checks, id) ? productCapability(id, revision) : undefined;
  return binding?.effect === 'read' ? binding : undefined;
}

export function readEntityQuery(binding: Capability, value: unknown): EntityQuery {
  requireContract(binding.inputId, value);
  const query = value as EntityQuery;
  if (!validReadScope(query.scope) || 'asset' in query && query.asset.index === 0 && query.asset.version === 0)
    throw new GameClientError('INVALID_ARGUMENT', '需要有效加载代次及确切实体引用。');
  if ('bounds' in query && !validSearchBounds(query.bounds))
    throw new GameClientError('INVALID_ARGUMENT', '世界范围需要有效的三维边界，X/Z 各最多 1024 米。');
  return structuredClone(query);
}

export function requireEntityReadResult(binding: Capability, input: EntityQuery, value: unknown, instanceId?: string): EntityReadResult {
  if (!binding.validateOutput(value).valid) throw invalidResult();
  const result = value as EntityReadResult;
  if (result.kind === 'unavailable') return result;
  if (!validReadScope(result.scope, instanceId, input.scope)) throw invalidResult();
  // Both values have passed the schemas of this binding. Only the public id
  // determines the domain check, even when two requests share the same fields.
  const check = checks[binding.id as EntityId] as ((query: EntityQuery, result: EntityReadResult) => void) | null;
  check?.(input, result);
  return result;
}
