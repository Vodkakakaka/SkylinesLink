import { GameClientError } from './game-client.ts';

export function validReadScope(scope: { instanceId: string; generation: string }, expectedInstanceId?: string): boolean {
  const { instanceId, generation } = scope;
  return typeof instanceId === 'string' && typeof generation === 'string'
    && (expectedInstanceId === undefined || instanceId === expectedInstanceId)
    && /^[1-9][0-9]{0,18}$/.test(generation)
    && (generation.length < 19 || generation <= '9223372036854775807');
}

export function isMenuScopedRead(capabilityId: string, revision: string): boolean {
  return capabilityId === 'saves.continue.get' && revision === '6'
    || capabilityId === 'saves.list' && revision === '4'
    || capabilityId === 'game.maps.list' && revision === '4'
    || capabilityId === 'saves.local.fingerprint' && revision === '1';
}

// The pipe has already checked the result schema. Bind its observed scope to the authenticated instance.
export function requireMenuReadScope(value: unknown, instanceId: string): void {
  const reply = value as { kind: string; scope?: { instanceId: string; generation: string } } | null | undefined;
  if (reply?.kind !== 'unavailable' && (!reply?.scope || !validReadScope(reply.scope, instanceId)))
    throw new GameClientError('INVALID_GAME_RESULT', '菜单查询回包与已认证的游戏实例或有效加载代次不符。');
}
