import test from 'node:test';
import { operationLookupRevision } from '../../src/host/src/game-client/history-result.ts';
import assert from 'node:assert/strict';
import { resolve } from 'node:path';
import type { NativeTaskCapture, NativeHistoryRequestV3, TaskStopDecisionLookup, TaskStopDecisionQuery } from '../../contracts/ts/index.ts';
import { DiscoveredGameClient, type LiveGameConnection } from '../../src/host/src/game-client/discovered-game-client.ts';
import type { PipeConnection } from '../../src/host/src/game-client/named-pipe-client.ts';
import { GameClientError } from '../../src/host/src/game-client/game-client.ts';
import { offlineStopLookup, requireStopDecisionLookup } from '../../src/host/src/game-client/task-stop-result.ts';
import { operationCapture, taskCapture, historyQuery } from './history-values.ts';

const selection = { environment: 'fixture', profile: 'reader', coreManifestSha256: 'a'.repeat(64), userProfile: resolve('.') };
const connection: PipeConnection = { environmentId: 'fixture', profileId: 'reader', profileInstanceId: 'a'.repeat(32),
  authorityEpoch: 2, grantEpoch: 3, instanceId: 'live-instance', coreManifestSha256: selection.coreManifestSha256,
  productVersion: '0.0.1', contractVersion: '2', pipeName: 'skylineslink-fixture', token: 'f'.repeat(64) };
const query: TaskStopDecisionQuery = { taskId: 'task-1', expectedControlVersion: 1, source: 'history' };
const waiting = () => new AbortController().signal;
const code = (name: string) => (error: unknown) => error instanceof GameClientError && error.code === name;
const capture = (request: NativeHistoryRequestV3): NativeTaskCapture => ({ ...structuredClone(taskCapture), query: request.query,
  result: { kind: 'taskDecision', receipt: { taskId: query.taskId, decisionKind: 'stop', goalRevision: null,
    controlVersion: 2, sequence: 5, decision: { submissionKey: { writeContextId: 'old-context', requestId: 'original noncanonical stop' },
      commandHash: 'c'.repeat(64), source: { instanceId: 'origin', generation: '1', gameState: 'menu', cityId: null },
      actor: { profileId: 'former-planner', profileInstanceId: 'b'.repeat(32), authorityEpoch: 1, grantEpoch: 1 } } } } });

test('Stop来源只记录观察，ready未知城市仍可查询；非ready不能携带城市身份', () => {
  const original = capture({ formatVersion: 3, environmentId: 'fixture', profileId: 'reader', expectedAuthorityEpoch: null,
    expectedGrantEpoch: null, expectedProfileInstanceId: null,
    query: { kind: 'taskStopDecision', taskId: query.taskId, expectedControlVersion: query.expectedControlVersion } });
  if (original.result.kind !== 'taskDecision') throw new Error('Expected decision selection.');
  const prior = original.result.receipt;
  const receipt = { ...prior, decision: { ...prior.decision, source: { ...prior.decision.source, gameState: 'ready' as const } } };
  const value: NativeTaskCapture = { ...original, result: { kind: 'taskDecision', receipt } };
  const historical = offlineStopLookup(query, value, 200);
  assert.equal(historical.result.kind, 'history');
  const liveReceipt = { taskId: receipt.taskId, decisionKind: 'stop' as const, goalRevision: null,
    controlVersion: receipt.controlVersion, decision: receipt.decision, persistenceAttempted: true,
    journal: { sequence: receipt.sequence, storeId: value.source.storeId } };
  const live: TaskStopDecisionLookup = { selector: { taskId: query.taskId, expectedControlVersion: query.expectedControlVersion },
    result: { kind: 'live', instanceId: connection.instanceId, lookup: { kind: 'found', receipt: liveReceipt } } };
  assert.equal(requireStopDecisionLookup({ ...query, source: 'live' }, live), live);
  const invalidDecision = { ...receipt.decision,
    source: { ...receipt.decision.source, gameState: 'menu' as const, cityId: 'unexpected-menu-city' } };
  assert.throws(() => offlineStopLookup(query, { ...value,
    result: { kind: 'taskDecision', receipt: { ...receipt, decision: invalidDecision } } }, 200), code('INVALID_GAME_RESULT'));
  assert.throws(() => requireStopDecisionLookup({ ...query, source: 'live' }, { ...live,
    result: { kind: 'live', instanceId: connection.instanceId,
      lookup: { kind: 'found', receipt: { ...liveReceipt, decision: invalidDecision } } } }), code('INVALID_GAME_RESULT'));
});

test('Stop显式离线history复用同一历史进程，保原停止键/生产者且不自动发现或回退', async () => {
  const requests: NativeHistoryRequestV3[] = []; let closed = 0, discoveries = 0;
  let fail: GameClientError | undefined;
  let changeForwardedTask = false;
  const reader = { read: async (request: NativeHistoryRequestV3) => {
    requests.push(structuredClone(request)); if (fail) throw fail;
    if (changeForwardedTask) {
      Object.assign(request.query, { taskId: 'changed-by-history-reader' });
      return { ...capture(request), result: { kind: 'notCovered' as const } };
    }
    return capture(request);
  }, close: async () => { closed++; } };
  const game = new DiscoveredGameClient(selection, { historyReader: reader,
    discover: async () => { discoveries++; throw new GameClientError('GAME_UNAVAILABLE', 'fixture'); }, now: () => 200 });
  try {
    const result = await game.call('tasks.stop.get', '1', query, waiting()) as TaskStopDecisionLookup;
    assert.equal(result.result.kind, 'history');
    if (result.result.kind !== 'history' || result.result.lookup.kind !== 'found') throw new Error('Expected history selection.');
    assert.equal(result.result.access, 'offlineLease'); assert.equal(result.result.ageMs, 100);
    assert.equal(result.result.source.producerInstanceId, taskCapture.source.producerInstanceId);
    assert.deepEqual(result.result.lookup.receipt.decision.submissionKey, { writeContextId: 'old-context', requestId: 'original noncanonical stop' });
    assert.deepEqual(requests[0], { formatVersion: 3, environmentId: 'fixture', profileId: 'reader', expectedAuthorityEpoch: null,
      expectedGrantEpoch: null, expectedProfileInstanceId: null, query: { kind: 'taskStopDecision', taskId: query.taskId, expectedControlVersion: 1 } });
    assert.equal(game.subject?.profileInstanceId, connection.profileInstanceId);
    fail = new GameClientError('HISTORY_AUTHORITY_BUSY', 'fixture');
    await assert.rejects(game.call('tasks.stop.get', '1', query, waiting()), code('HISTORY_AUTHORITY_BUSY'));
    assert.equal(discoveries, 0, 'a busy history selection does not switch route');
    assert.equal(requests.at(-1)?.expectedProfileInstanceId, connection.profileInstanceId);
    fail = undefined; changeForwardedTask = true;
    await assert.rejects(game.call('tasks.stop.get', '1', query, waiting()), code('INVALID_HISTORY_RESULT'));
  } finally { await game.close(); }
  assert.equal(closed, 1);
});

test('操作历史绑定完整身份，停止历史同样用该身份执行lease/CAS', async () => {
  let finish!: (value: NativeTaskCapture) => void;
  const requests: NativeHistoryRequestV3[] = [];
  const reader = { read: async (request: NativeHistoryRequestV3) => {
    if (request.query.kind === "operation") return structuredClone(operationCapture);
    requests.push(structuredClone(request)); return new Promise<NativeTaskCapture>(resolve => { finish = resolve; });
  }, close: async () => {} };
  const game = new DiscoveredGameClient(selection, { historyReader: reader });
  try {
    await game.call('operations.get', operationLookupRevision, historyQuery, waiting());
    const bound = game.subject!;
    const pending = game.call('tasks.stop.get', '1', query, waiting());
    assert.equal(requests[0]?.expectedAuthorityEpoch, bound.authorityEpoch);
    assert.equal(requests[0]?.expectedGrantEpoch, bound.grantEpoch);
    assert.equal(requests[0]?.expectedProfileInstanceId, connection.profileInstanceId);
    finish({ ...capture(requests[0]!), profileInstanceId: 'c'.repeat(32) });
    await assert.rejects(pending, code('INVALID_HISTORY_RESULT'));
    assert.equal(game.subject, bound);
    const retry = game.call('tasks.stop.get', '1', query, waiting());
    finish(capture(requests[1]!)); await retry;
    assert.equal(game.subject, bound);
  } finally { await game.close(); }
});

test('取消停止决定查询后，迟到的有效回包不能恢复本次等待', async () => {
  const controller = new AbortController();
  const selector = { taskId: query.taskId, expectedControlVersion: query.expectedControlVersion };
  const game = new DiscoveredGameClient(selection, { discover: async () => connection,
    connect: async () => ({ connection, usage: { closed: false }, close: async () => {}, call: async () => {
      controller.abort();
      return { selector, result: { kind: 'live', instanceId: connection.instanceId,
        lookup: { kind: 'unavailable', receipt: null, reason: 'TASKS_UNAVAILABLE' } } };
    } }) });
  try {
    await assert.rejects(game.call('tasks.stop.get', '1', selector, controller.signal), code('CANCELLED'));
  } finally { await game.close(); }
});

test('Stop缺省仅live；已有live的显式history仍走同权威，失败不换离线历史', async () => {
  let diskReads = 0, changeForwardedTask = false;
  const calls: TaskStopDecisionQuery[] = [];
  const live: LiveGameConnection = { connection, usage: { closed: false }, close: async () => {}, call: async (id, _rev, args) => {
    const input = args as TaskStopDecisionQuery; calls.push(structuredClone(input));
    if (input.source === 'history') throw new GameClientError('UNAUTHORIZED', 'fixture');
    if (changeForwardedTask) Object.assign(input, { taskId: 'changed-task', expectedControlVersion: 2 });
    const selector = { taskId: input.taskId, expectedControlVersion: input.expectedControlVersion };
    if (id === 'tasks.stop') return { selector, lookup: { kind: 'unavailable', receipt: null, reason: 'TASKS_UNAVAILABLE' } };
    return { selector,
      result: { kind: 'live', instanceId: connection.instanceId, lookup: { kind: 'unavailable', receipt: null, reason: 'TASKS_UNAVAILABLE' } } };
  } };
  const game = new DiscoveredGameClient(selection, { discover: async () => connection, connect: async () => live,
    historyReader: { read: async request => { diskReads++; return capture(request); }, close: async () => {} } });
  try {
    const result = await game.call('tasks.stop.get', '1', { taskId: query.taskId, expectedControlVersion: 1 }, waiting()) as TaskStopDecisionLookup;
    assert.equal(result.result.kind, 'live');
    await assert.rejects(game.call('tasks.stop.get', '1', query, waiting()), code('UNAUTHORIZED'));
    changeForwardedTask = true;
    await assert.rejects(game.call('tasks.stop.get', '1', { taskId: query.taskId, expectedControlVersion: 1 }, waiting()), code('INVALID_GAME_RESULT'));
    await assert.rejects(game.call('tasks.stop', '1', { taskId: query.taskId, expectedControlVersion: 1 }, waiting()),
      error => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT' && error.mayHaveApplied === true);
    assert.equal(diskReads, 0); assert.equal(calls[0]?.source, undefined); assert.equal(calls[1]?.source, 'history');
  } finally { await game.close(); }
});
