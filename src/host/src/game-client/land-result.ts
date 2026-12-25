import type { LandQuery, LandStateV2 } from '@skylineslink/contracts';
import { isLowerHex256 } from './auth-proof.ts';
import { GameClientError } from './game-client.ts';

export function requireLandState(query: LandQuery, result: LandStateV2): void {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '地块或报价与查询不一致。');
  if (result.kind === 'unavailable') return;
  if (result.kind !== query.kind) throw invalid();

  if (result.kind === 'tiles' && query.kind === 'tiles') {
    const { entries, nextAfterEntityIndex } = result;
    if (entries.length > query.limit) throw invalid();
    let previous = query.afterEntityIndex ?? -1;
    for (const tile of entries) {
      if (tile.entityIndex <= previous) throw invalid();
      previous = tile.entityIndex;
    }
    if (nextAfterEntityIndex !== null && (entries.length !== query.limit || nextAfterEntityIndex !== previous)) throw invalid();
  } else if (result.kind === 'quote') {
    if (!isLowerHex256(result.selectionFingerprint)) throw invalid();
    let previous = -1;
    for (const tile of result.selection) {
      if (tile.entityIndex <= previous) throw invalid();
      previous = tile.entityIndex;
    }
    const { cost, upkeepChange, remainingPermits, cash, restrictions } = result;
    if ((cost === null) !== (upkeepChange === null) || remainingPermits === 0 && cost !== null ||
      new Set(restrictions).size !== restrictions.length) throw invalid();
    if (restrictions.length === 0 && (cost === null || cost < 0 || cash < cost || remainingPermits < result.selection.length))
      throw invalid();
  }
}
