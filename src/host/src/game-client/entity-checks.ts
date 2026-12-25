import type { CapabilityContracts } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';

// Schema validation and unavailable results are handled at the shared read boundary.
// A null entry needs only the shared checks.
export type EntityChecks = {
  [K in keyof CapabilityContracts]?: ((query: CapabilityContracts[K][0],
    result: Exclude<CapabilityContracts[K][1], { kind: 'unavailable' }>) => void) | null;
};

type Entity = { index: number; version: number };

export function requireSameEntity(requested: Entity, actual: Entity): void {
  if (actual.index !== requested.index || actual.version !== requested.version) throw invalidResult();
}

export function requireCompleteWindow(window: { offset: number; totalSlots: number; nextOffset: number | null;
  entries: readonly { slot: number }[] }, requested: number): void {
  if (window.offset > window.totalSlots ||
      window.entries.length !== Math.min(16, window.totalSlots - window.offset)) throw invalidResult();
  requireWindow(window, requested);
}

export function requireWindow(window: { offset: number; totalSlots: number | null; nextOffset: number | null;
  entries: readonly { slot: number }[] } | null, requested?: number): void {
  if (window == null) return;
  const { offset, totalSlots, entries, nextOffset } = window;
  if (totalSlots === null) {
    if (offset !== requested || nextOffset !== null || entries.length !== 0) throw invalidResult();
    return;
  }
  const end = offset + Math.min(16, Math.max(0, totalSlots - offset));
  if (offset !== requested || nextOffset !== (end < totalSlots ? end : null)) throw invalidResult();
  let previous = offset - 1;
  for (const entry of entries) {
    if (entry.slot <= previous || entry.slot >= end) throw invalidResult();
    previous = entry.slot;
  }
}

export function invalidResult(): GameClientError {
  return new GameClientError('INVALID_GAME_RESULT', '实体回包与原引用、加载代次或读取位置不符。');
}
