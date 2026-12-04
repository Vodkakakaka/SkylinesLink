import { requireContract, schemaIds, type NativeHistoryCaptureV3, type TaskGoalLookup,
  type TaskGoalQuery } from '@skylineslink/contracts';
import { isLowerHex256 } from './auth-proof.ts';
import { GameClientError } from './game-client.ts';
import { historyAge, requireMixedHistoryRange } from './history-result.ts';
import { isTaskGoalWindow, matchesTaskGoalPage, sameTaskGoalWindow } from './task-goal-window.ts';

export function copyTaskGoalQuery(query: TaskGoalQuery): TaskGoalQuery {
  return { selector: { ...query.selector }, ...(query.source === undefined ? {} : { source: query.source }) };
}

interface ExpectedGoalSource {
  environment?: string;
  instanceId?: string;
  access?: 'activeAuthority' | 'offlineLease';
}

export function requireTaskGoalLookup(query: TaskGoalQuery, value: unknown, expected: ExpectedGoalSource = {}): TaskGoalLookup {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '任务目标页与原修订、分页窗口或查询来源不一致。');
  try { requireContract(schemaIds.TaskGoalLookup, value); } catch { throw invalid(); }
  const lookup = value as TaskGoalLookup;
  const { source, result } = lookup;
  if (!isTaskGoalWindow(query.selector) || !sameTaskGoalWindow(query.selector, lookup.selector) || source.kind !== (query.source ?? 'live'))
    throw invalid();
  if (source.kind === 'history') {
    const checkpoint = source.checkpoint;
    if (expected.access !== undefined && source.access !== expected.access ||
      expected.environment !== undefined && checkpoint.environmentId !== expected.environment || !isLowerHex256(checkpoint.producerCoreManifestSha256))
      throw invalid();
    requireMixedHistoryRange(checkpoint);
    if (result.kind === 'unavailable') {
      if (result.reason !== 'HISTORY_NOT_COVERED') throw invalid();
    } else if (result.kind === 'pending' || result.kind === 'absent' || result.durability !== 'durable' ||
      result.journal?.storeId !== checkpoint.storeId || result.journal.sequence > checkpoint.throughSequence) throw invalid();
  } else if (expected.instanceId !== undefined && source.instanceId !== expected.instanceId ||
    result.kind === 'unavailable' && result.reason === 'HISTORY_NOT_COVERED') throw invalid();
  if (result.kind === 'text' || result.kind === 'items') {
    if (!matchesTaskGoalPage(query.selector, result) || result.journal !== null && result.journal.sequence <= 1 ||
      result.durability === 'durable' && result.journal === null) throw invalid();
  }
  return lookup;
}

export function offlineTaskGoalLookup(query: TaskGoalQuery, capture: NativeHistoryCaptureV3, now: number): TaskGoalLookup {
  const selected = capture.result;
  const source = { kind: 'history', access: 'offlineLease', checkpoint: capture.source,
    ageMs: historyAge(capture.source.publishedAtUnixMs, now), integrity: 'sha256Verified' } as const;
  let result: TaskGoalLookup['result'];
  if (selected.kind === 'notCovered') result = { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' };
  else if (selected.kind === 'taskGoal') {
    const { page } = selected;
    const proof = { nextOffset: page.nextOffset, journal: { storeId: capture.source.storeId, sequence: page.sequence }, durability: 'durable' as const };
    result = page.kind === 'text' ? { kind: 'text', text: page.text, ...proof } : { kind: 'items', items: page.items, ...proof };
  } else throw new GameClientError('INVALID_HISTORY_RESULT', '历史结果不包含该任务目标页。');
  return requireTaskGoalLookup(query, { selector: query.selector, source, result }, { access: 'offlineLease', environment: capture.environmentId });
}
