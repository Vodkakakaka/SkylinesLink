import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawn, ChildProcess } from 'node:child_process';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { PassThrough } from 'node:stream';
import { setImmediate as immediate } from 'node:timers/promises';
import { ReadBuffer, serializeMessage, type Transport } from '@modelcontextprotocol/server';
import { Client } from '@modelcontextprotocol/client';
import { capabilities, requireContract, schemaById, schemaIds, validateContract, type NativeHistoryRequestV3,
  type NativeOperationCapture, type AutosaveHistoryRecord, type OperationLookupV43, type OperationQueryV3,
  type SaveHistoryRecord, type FixedUpgradeRecordV2, type RoadZoningRecordV2 } from '../../contracts/ts/index.ts';
import { NativeHistoryReader, type HistoryReader } from '../../src/host/src/game-client/history-reader.ts';
import { DiscoveredGameClient, type LiveGameConnection } from '../../src/host/src/game-client/discovered-game-client.ts';
import { GameClientError } from '../../src/host/src/game-client/game-client.ts';
import type { PipeConnection } from '../../src/host/src/game-client/named-pipe-client.ts';
import { historyAge, offlineLookup, operationLookupRevision, requireOperationCapture, requireOperationLookup,
  type OperationCapture, type OperationHistoryRequest } from '../../src/host/src/game-client/history-result.ts';
import { requireTaskCapture } from '../../src/host/src/game-client/mixed-history-result.ts';
import { WorkBudget } from '../../src/host/src/tool-handlers.ts';
import { startStdioHost } from '../../src/host/src/mcp/transports/stdio.ts';
import { parseHostOptions } from '../../src/host/src/composition/options.ts';
import { historyCapture, taskCapture, taskRequest, historyQuery, activeLookup, operationCapture } from './history-values.ts';

const signal = () => new AbortController().signal;
const code = (expected: string) => (error: unknown) => error instanceof GameClientError && error.code === expected;
const selection = { environment: 'fixture', profile: 'reader', coreManifestSha256: 'a'.repeat(64), userProfile: resolve('.') };
const connection: PipeConnection = { environmentId: 'fixture', profileId: 'reader', profileInstanceId: 'a'.repeat(32), authorityEpoch: 2, grantEpoch: 3,
  instanceId: 'live-instance', coreManifestSha256: 'a'.repeat(64), productVersion: '0.0.1', contractVersion: '2',
  pipeName: 'skylineslink-fixture', token: 'f'.repeat(64) };
class FakeLive implements LiveGameConnection {
  readonly usage = { closed: false };
  calls: unknown[] = [];
  revisions: string[] = [];
  result: ((query: OperationQueryV3) => unknown) | undefined;
  failure: GameClientError | undefined;
  constructor(readonly connection: PipeConnection) {}
  async call(_id: string, _revision: string, args: unknown, waiting: AbortSignal) {
    waiting.throwIfAborted(); this.calls.push(args); this.revisions.push(_revision);
    if (this.failure) throw this.failure;
    if (this.usage.closed) throw new GameClientError('GAME_DISCONNECTED', 'fixture');
    return this.result ? this.result(args as OperationQueryV3) : activeLookup(args as OperationQueryV3);
  }
  async close() { this.usage.closed = true; }
}
class FakeReader implements HistoryReader {
  requests: OperationHistoryRequest[] = [];
  deadlines: number[] = [];
  next: (request: OperationHistoryRequest, waiting: AbortSignal) => Promise<NativeOperationCapture> = async () => structuredClone(operationCapture);
  async read(request: NativeHistoryRequestV3, waiting: AbortSignal, deadline: number): Promise<OperationCapture> {
    assert.equal(request.query.kind, 'operation');
    const operation = request as OperationHistoryRequest;
    this.requests.push(structuredClone(operation));
    this.deadlines.push(deadline);
    return this.next(operation, waiting);
  }
  async close() {}
}
function setup(reader = new FakeReader(), value = connection) {
  const live = new FakeLive(value); let discoveries = 0, connections = 0;
  const game = new DiscoveredGameClient(selection, { historyReader: reader, discover: async () => { discoveries++; return value; },
    connect: async () => { connections++; return live; }, now: () => 200 });
  return { game, reader, live, counts: () => ({ discoveries, connections }) };
}

test('history显式路由保旧生产者来源，首次主体固定且不绑定无关recordRevision', async () => {
  const { game, reader, counts } = setup();
  try {
    const result = await game.call('operations.get', operationLookupRevision, historyQuery, signal()) as Record<string, unknown>;
    requireContract(schemaIds.OperationLookupV43, result);
    assert.equal((result.result as { kind: string }).kind, 'history');
    assert.deepEqual(counts(), { discoveries: 0, connections: 0 });
    assert.equal(reader.requests[0]?.expectedAuthorityEpoch, null);
    assert.deepEqual(game.subject, { environmentId: 'fixture', profileId: 'reader', authorityEpoch: 2, grantEpoch: 3, profileInstanceId: connection.profileInstanceId });
    reader.next = async () => ({ ...operationCapture, authorizationRecordRevision: 99, lookup: { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' } });
    const missing = await game.call('operations.get', operationLookupRevision, historyQuery, signal()) as { result: { lookup: unknown; source: unknown } };
    assert.deepEqual(missing.result.lookup, { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' });
    assert.equal(reader.requests[1]?.expectedAuthorityEpoch, 2); assert.equal(reader.requests[1]?.expectedGrantEpoch, 3);
    reader.next = async () => ({ ...operationCapture, profileInstanceId: 'b'.repeat(32) });
    await assert.rejects(game.call('operations.get', operationLookupRevision, historyQuery, signal()), code('INVALID_HISTORY_RESULT'));
    assert.equal(game.subject?.profileInstanceId, connection.profileInstanceId);
  } finally { await game.close(); }
});

test('保存查询保留原键、原生结果和文件证据，拒绝串键与假成功', async () => {
  const save: SaveHistoryRecord = { terminalSequence: 5, operationId: 'save-1',
    submissionKey: { writeContextId: 'write-1', requestId: 'save-1' },
    sourceContext: { instanceId: 'live-instance', generation: '1', gameState: 'ready', cityId: null },
    target: { name: '保留本城', maximumBytes: 8192 },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'SAVE_ARTIFACT_VERIFIED', nativeReturnValue: true,
      completionEventSuccess: true, artifact: { metadataAssetId: '1'.repeat(32), dataAssetId: '2'.repeat(32), bytes: 4096, sha256: 'b'.repeat(64) } } };
  const selector = { kind: 'submissionKey', submissionKey: save.submissionKey } as const;
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'saveFound' as const, record: save } } satisfies NativeOperationCapture;
  const { game, reader, live } = setup();
  try {
    reader.next = async () => capture;
    const historical = await game.call('operations.get', operationLookupRevision, { selector, source: 'history' }, signal()) as OperationLookupV43;
    assert.equal(historical.result.kind, 'history');
    assert.deepEqual(historical.result.lookup, { kind: 'saveFound', record: save });
    reader.next = async () => ({ ...capture, lookup: { ...capture.lookup, record: { ...save, submissionKey: { ...save.submissionKey, requestId: 'another' } } } });
    await assert.rejects(game.call('operations.get', operationLookupRevision, { selector, source: 'history' }, signal()), code('INVALID_HISTORY_RESULT'));
    const failedReceipt = { ...save.receipt, completionEventSuccess: false, artifact: null };
    const failure = { selector, result: { kind: 'live', instanceId: connection.instanceId, lookup: {
      kind: 'saveFound', operationId: save.operationId, originInstanceId: connection.instanceId,
      state: 'failed', durability: 'durable', mayHaveApplied: true, target: save.target, receipt: failedReceipt,
    } } } satisfies OperationLookupV43;
    live.result = () => failure;
    assert.deepEqual(await game.call('operations.get', operationLookupRevision, { selector }, signal()), failure);
    live.result = () => ({ ...failure, result: { ...failure.result, lookup: { ...failure.result.lookup, state: 'succeeded' } } });
    await assert.rejects(game.call('operations.get', operationLookupRevision, { selector }, signal()), code('INVALID_GAME_RESULT'));
  } finally { await game.close(); }
});

test('原退出请求在同一客户端断开后仍按原键回读，拒绝缺失身份或错键的历史', async () => {
  const { game, reader, live, counts } = setup();
  const selector = { kind: 'submissionKey', submissionKey: { writeContextId: 'exit-context', requestId: 'exit-1' } } as const;
  const lookup = {
    kind: 'gameExitFound', operationId: 'exit-1', originInstanceId: connection.instanceId,
    state: 'unknown', durability: 'durable', mayHaveApplied: true, target: { saveOperationId: 'save-1' },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'GAME_EXIT_REQUESTED' },
  } as const;
  const response = { selector, result: { kind: 'live', instanceId: connection.instanceId, lookup } } satisfies OperationLookupV43;
  try {
    live.result = () => response;
    assert.deepEqual(await game.call('operations.get', operationLookupRevision, { selector }, signal()), response);
    for (const invalid of [{ ...lookup, state: 'succeeded' }, { ...lookup, state: 'failed', mayHaveApplied: false }]) {
      live.result = () => ({ ...response, result: { ...response.result, lookup: invalid } });
      await assert.rejects(game.call('operations.get', operationLookupRevision, { selector }, signal()), code('INVALID_GAME_RESULT'));
    }
    await live.close();
    const record = {
      terminalSequence: 5, operationId: lookup.operationId, submissionKey: selector.submissionKey,
      sourceContext: { instanceId: lookup.originInstanceId, generation: '4', gameState: 'ready', cityId: 'city-a' },
      target: lookup.target, receipt: lookup.receipt, nativeHost: { processId: 101, creationTime: '123456' },
    } as const;
    const processObservation = { state: 'exited', exitCode: 23 } as const;
    const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
      lookup: { kind: 'gameExitFound', record, processObservation } } satisfies NativeOperationCapture;
    const query = { selector, source: 'history' } as const;
    reader.next = async () => capture;
    const history = await game.call('operations.get', operationLookupRevision, query, signal()) as OperationLookupV43;
    assert.equal(history.result.kind, 'history');
    assert.equal(history.result.access, 'offlineLease');
    assert.deepEqual(history.result.lookup, { kind: 'gameExitFound', record, processObservation });
    assert.equal(reader.requests.at(-1)?.expectedProfileInstanceId, connection.profileInstanceId);
    assert.deepEqual(counts(), { discoveries: 1, connections: 1 });
    for (const invalid of [{ ...record, nativeHost: null }, { ...record, submissionKey: { ...record.submissionKey, requestId: 'unrelated' } }]) {
      reader.next = async () => ({ ...capture, lookup: { ...capture.lookup, record: invalid } });
      await assert.rejects(game.call('operations.get', operationLookupRevision, query, signal()), code('INVALID_HISTORY_RESULT'));
    }
    reader.next = async () => ({ ...capture, lookup: { ...capture.lookup, processObservation: { state: 'gone', exitCode: 23 } } });
    await assert.rejects(game.call('operations.get', operationLookupRevision, query, signal()), code('INVALID_HISTORY_RESULT'));
  } finally { await game.close(); }
});

test('预先观察的退出码只附给原实例和原进程身份', async () => {
  const reader = new FakeReader();
  const live = new FakeLive({ ...connection, processId: 101 });
  const ready = Promise.resolve();
  const game = new DiscoveredGameClient(selection, { historyReader: reader, discover: async () => live.connection,
    connect: async () => live, observeExit: processId => {
      assert.equal(processId, 101);
      return { ready, done: ready, creationTime: '123456', observation: { state: 'exited', exitCode: 23 }, close: () => ready };
    } });
  const submissionKey = { writeContextId: 'exit-context', requestId: 'held-exit' };
  const selector = { kind: 'submissionKey', submissionKey } as const;
  try {
    await game.call('game.exit', '1', { submissionKey, saveOperationId: null }, signal());
    await live.close();
    const record = { terminalSequence: 5, operationId: 'held-exit', submissionKey,
      sourceContext: { instanceId: connection.instanceId, generation: '4', gameState: 'ready', cityId: null },
      target: { saveOperationId: null }, receipt: { submissionKnowledge: 'submitted', reasonCode: 'GAME_EXIT_REQUESTED' },
      nativeHost: { processId: 101, creationTime: '123456' } } as const;
    const gone = { state: 'gone', exitCode: null } as const;
    const query = { selector, source: 'history' } as const;
    for (const candidate of [{ ...record, nativeHost: { ...record.nativeHost, creationTime: '654321' } },
      { ...record, sourceContext: { ...record.sourceContext, instanceId: 'other-instance' } }, record]) {
      reader.next = async () => ({ ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
        lookup: { kind: 'gameExitFound', record: candidate, processObservation: gone } });
      const value = await game.call('operations.get', operationLookupRevision, query, signal()) as OperationLookupV43;
      assert.equal(value.result.kind, 'history');
      assert.deepEqual(value.result.lookup, { kind: 'gameExitFound', record: candidate,
        processObservation: candidate === record ? { state: 'exited', exitCode: 23 } : gone });
    }
  } finally { await game.close(); }
});

test('退出观察入口不可用时仍提交用户已授权的原退出请求', async () => {
  const live = new FakeLive({ ...connection, processId: 101 });
  const game = new DiscoveredGameClient(selection, { discover: async () => live.connection, connect: async () => live,
    observeExit: () => { throw new Error('fixture observer unavailable'); } });
  try {
    const request = { submissionKey: { writeContextId: 'exit-context', requestId: 'no-observer' }, saveOperationId: null };
    await game.call('game.exit', '1', request, signal());
    assert.deepEqual(live.calls, [request]);
  } finally { await game.close(); }
});

test('自动档查询保留应用值和文件值，拒绝矛盾回执和冒用原键', async () => {
  const expected = { enabled: false, intervalSeconds: 600, retentionCount: 3 };
  const desired = { enabled: true, intervalSeconds: 120, retentionCount: 2 };
  const settings: AutosaveHistoryRecord = { terminalSequence: 5, operationId: 'autosave-1',
    submissionKey: { writeContextId: 'write-1', requestId: 'settings-1' },
    sourceContext: { instanceId: 'live-instance', generation: '1', gameState: 'menu', cityId: null },
    target: { expected, desired }, receipt: { submissionKnowledge: 'submitted', reasonCode: 'SETTINGS_VERIFIED',
      applied: desired, persisted: desired } };
  const selector = { kind: 'submissionKey', submissionKey: settings.submissionKey } as const;
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'autosaveFound' as const, record: settings } } satisfies NativeOperationCapture;
  const { game, reader, live } = setup();
  try {
    reader.next = async () => capture;
    const history = await game.call('operations.get', operationLookupRevision, { selector, source: 'history' }, signal()) as OperationLookupV43;
    assert.deepEqual(history.result.lookup, { kind: 'autosaveFound', record: settings });
    reader.next = async () => ({ ...capture, lookup: { ...capture.lookup, record: { ...settings, receipt: { ...settings.receipt, applied: expected } } } });
    await assert.rejects(game.call('operations.get', operationLookupRevision, { selector, source: 'history' }, signal()), code('INVALID_HISTORY_RESULT'));
    const liveResult = { selector, result: { kind: 'live', instanceId: connection.instanceId, lookup: {
      kind: 'autosaveFound', operationId: settings.operationId, originInstanceId: connection.instanceId,
      state: 'unknown', durability: 'durable', mayHaveApplied: true, target: settings.target,
      receipt: { ...settings.receipt, reasonCode: 'SETTINGS_PERSISTENCE_UNCONFIRMED', persisted: expected },
    } } } satisfies OperationLookupV43;
    live.result = () => liveResult;
    assert.deepEqual(await game.call('operations.get', operationLookupRevision, { selector }, signal()), liveResult);
    live.result = () => ({ ...liveResult, result: { ...liveResult.result, lookup: { ...liveResult.result.lookup, state: 'succeeded' } } });
    await assert.rejects(game.call('operations.get', operationLookupRevision, { selector }, signal()), code('INVALID_GAME_RESULT'));
  } finally { await game.close(); }
});

test('缺省source仅live；实时失败当次不回退，真实关闭后的下一次显式history可只读', async () => {
  const { game, reader, live, counts } = setup();
  try {
    await game.call('operations.get', operationLookupRevision, { selector: historyQuery.selector }, signal());
    assert.equal(reader.requests.length, 0);
    live.failure = new GameClientError('UNAUTHORIZED', 'fixture');
    await assert.rejects(game.call('operations.get', operationLookupRevision, historyQuery, signal()), code('UNAUTHORIZED'));
    assert.equal(reader.requests.length, 0);
    live.failure = undefined; await live.close();
    await game.call('operations.get', operationLookupRevision, historyQuery, signal());
    assert.equal(reader.requests.length, 1);
    reader.next = async () => { throw new GameClientError('HISTORY_AUTHORITY_BUSY', 'fixture'); };
    await assert.rejects(game.call('operations.get', operationLookupRevision, historyQuery, signal()), code('GAME_DISCONNECTED'));
    assert.deepEqual(counts(), { discoveries: 1, connections: 1 });
  } finally { await game.close(); }
});

test('操作查询固定受理时的selector和来源，跨发现与历史回读保持原身份', async () => {
  const active = setup();
  const selected = { kind: 'submissionKey' as const, submissionKey: { writeContextId: 'write-context', requestId: 'first' } };
  try {
    const original = structuredClone(selected);
    const pending = active.game.call('operations.get', operationLookupRevision, { selector: selected }, signal());
    selected.submissionKey.requestId = 'different';
    const result = await pending as OperationLookupV43;
    assert.deepEqual(result.selector, original);
    assert.deepEqual(active.live.calls[0], { selector: original });
    active.live.result = forwarded => {
      assert.equal(forwarded.selector.kind, 'submissionKey');
      Object.assign(forwarded.selector.submissionKey, { requestId: 'changed-by-live-adapter' });
      return activeLookup(forwarded);
    };
    await assert.rejects(active.game.call('operations.get', operationLookupRevision, { selector: original }, signal()), code('INVALID_GAME_RESULT'));
  } finally { await active.game.close(); }

  const historical = setup();
  const args = { ...structuredClone(historyQuery) };
  try {
    const pending = historical.game.call('operations.get', operationLookupRevision, args, signal());
    args.selector = { kind: 'operationId', operationId: 'different' };
    args.source = 'live';
    const result = await pending as OperationLookupV43;
    assert.deepEqual(result.selector, historyQuery.selector);
    assert.equal(result.result.kind, 'history');
    assert.deepEqual(historical.reader.requests[0]?.query.selector, historyQuery.selector);
    historical.reader.next = async request => {
      Object.assign(request.query.selector, { operationId: 'changed-by-history-reader' });
      return { ...operationCapture, lookup: { ...operationCapture.lookup, record: { ...operationCapture.lookup.record, operationId: 'changed-by-history-reader' } } };
    };
    await assert.rejects(historical.game.call('operations.get', operationLookupRevision, historyQuery, signal()), code('INVALID_HISTORY_RESULT'));
  } finally { await historical.game.close(); }
});


test('并发首次历史与同主体认证都以完整身份核对，复用已固定主体', async () => {
  const reader = new FakeReader(); let capture!: (value: NativeOperationCapture) => void, authenticate!: (game: LiveGameConnection) => void;
  reader.next = () => new Promise(resolve => { capture = resolve; });
  const live = new FakeLive(connection);
  const game = new DiscoveredGameClient(selection, { historyReader: reader, discover: async () => live.connection,
    connect: () => new Promise(resolve => { authenticate = resolve; }) });
  try {
    const historical = game.call('operations.get', operationLookupRevision, historyQuery, signal());
    const realtime = game.call('operations.get', operationLookupRevision, { selector: historyQuery.selector }, signal());
    await immediate(); capture(structuredClone(operationCapture)); await historical;
    const bound = game.subject;
    assert.equal(bound?.profileInstanceId, connection.profileInstanceId);
    authenticate(live); await realtime;
    assert.equal(game.subject, bound);
    assert.equal(game.subject?.profileInstanceId, connection.profileInstanceId);
    assert.equal(game.subject?.authorityEpoch, operationCapture.authorityEpoch);
    assert.equal(game.subject?.grantEpoch, operationCapture.grantEpoch);
    assert.deepEqual(live.revisions, [operationLookupRevision]);
  } finally { await game.close(); }
});

test('只有明确authority busy可一次live；失败发现不因历史请求重置', async () => {
  const reader = new FakeReader(); reader.next = async () => { throw new GameClientError('HISTORY_UNAVAILABLE', 'fixture'); };
  const first = setup(reader);
  try {
    await assert.rejects(first.game.call('operations.get', operationLookupRevision, historyQuery, signal()), code('HISTORY_UNAVAILABLE'));
    assert.equal(first.counts().discoveries, 0);
    reader.next = async () => { throw new GameClientError('HISTORY_AUTHORITY_BUSY', 'fixture'); };
    await first.game.call('operations.get', operationLookupRevision, historyQuery, signal());
    assert.deepEqual(first.counts(), { discoveries: 1, connections: 1 });
  } finally { await first.game.close(); }
  let discoveries = 0;
  const failed = new DiscoveredGameClient(selection, { historyReader: reader, discover: async () => { discoveries++; throw new GameClientError('GAME_UNAVAILABLE', 'fixture'); } });
  try {
    await assert.rejects(failed.call('system.context', '1', {}, signal()), code('GAME_UNAVAILABLE'));
    await assert.rejects(failed.call('operations.get', operationLookupRevision, historyQuery, signal()), code('GAME_UNAVAILABLE'));
    assert.equal(discoveries, 1);
  } finally { await failed.close(); }
});

test('离线历史固定授权，游戏随后上线时可以首次连接，不能换用同名的新授权', async () => {
  for (const changed of [false, true]) {
    const live = new FakeLive(changed ? { ...connection, grantEpoch: connection.grantEpoch + 1 } : connection);
    let published = false;
    const game = new DiscoveredGameClient(selection, { historyReader: new FakeReader(),
      discover: async () => {
        if (!published) throw new GameClientError('GAME_UNAVAILABLE', 'fixture');
        return live.connection;
      }, connect: async () => live });
    const read = () => game.call('operations.get', operationLookupRevision, { selector: historyQuery.selector }, signal());
    try {
      await assert.rejects(read(), code('GAME_UNAVAILABLE'));
      await game.call('operations.get', operationLookupRevision, historyQuery, signal());
      const subject = game.subject;
      assert.equal(subject?.grantEpoch, connection.grantEpoch);
      published = true;
      if (changed) await assert.rejects(read(), code('SUBJECT_CHANGED'));
      else await read();
      assert.equal(game.subject, subject);
      assert.equal(live.calls.length, changed ? 0 : 1);
    } finally { await game.close(); }
  }
});

test('并发首次Native/live捕获CAS拒另一主体，不把同名profile升级', async () => {
  const reader = new FakeReader(); let complete!: (value: NativeOperationCapture) => void;
  reader.next = () => new Promise(resolve => { complete = resolve; });
  const { game } = setup(reader, { ...connection, profileInstanceId: 'c'.repeat(32) });
  try {
    const history = game.call('operations.get', operationLookupRevision, historyQuery, signal());
    const rejected = assert.rejects(history, code('SUBJECT_CHANGED'));
    await game.call('operations.get', operationLookupRevision, { selector: historyQuery.selector }, signal());
    complete(structuredClone(operationCapture)); await rejected;
    assert.equal(game.subject?.profileInstanceId, 'c'.repeat(32));
  } finally { await game.close(); }
});

test('Native先完成的并发CAS同样拒迟到live主体，并关闭未采用连接', async () => {
  const reader = new FakeReader(); let capture!: (value: NativeOperationCapture) => void, authenticate!: (game: LiveGameConnection) => void;
  reader.next = () => new Promise(resolve => { capture = resolve; });
  const live = new FakeLive({ ...connection, authorityEpoch: 3 });
  const game = new DiscoveredGameClient(selection, { historyReader: reader, discover: async () => live.connection,
    connect: () => new Promise(resolve => { authenticate = resolve; }) });
  try {
    const historical = game.call('operations.get', operationLookupRevision, historyQuery, signal());
    const realtime = assert.rejects(game.call('operations.get', operationLookupRevision, { selector: historyQuery.selector }, signal()), code('SUBJECT_CHANGED'));
    await immediate(); capture(structuredClone(operationCapture)); await historical;
    authenticate(live); await realtime;
    assert.equal(game.subject?.authorityEpoch, 2); assert.equal(live.usage.closed, true);
    assert.equal(live.calls.length, 0, 'losing subject must never execute the pending operation query');
  } finally { await game.close(); }
});

test('definite busy转live保同一个请求期限，连接尝试由Host寿命持有', async () => {
  const reader = new FakeReader(); let nativeSignal: AbortSignal | undefined, connectSignal: AbortSignal | undefined, querySignal: AbortSignal | undefined;
  reader.next = async (_request, waiting) => { nativeSignal = waiting; await immediate(); throw new GameClientError('HISTORY_AUTHORITY_BUSY', 'fixture'); };
  const live = new FakeLive(connection);
  const call = live.call.bind(live);
  live.call = async (id, revision, args, waiting) => { querySignal = waiting; return call(id, revision, args, waiting); };
  const game = new DiscoveredGameClient(selection, { historyReader: reader, discover: async () => connection,
    connect: async (_connection, waiting) => { connectSignal = waiting; return live; } });
  try {
    await game.call('operations.get', operationLookupRevision, historyQuery, signal());
    assert.equal(nativeSignal, querySignal); assert.notEqual(nativeSignal, connectSignal);
    assert.equal(connectSignal?.aborted, false); assert.equal(reader.deadlines.length, 1);
  } finally { await game.close(); }
});

test('history期限到达不冒充共享认证结束，真实结束后报超时且不发RPC', async t => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const reader = new FakeReader();
  reader.next = async () => { throw new GameClientError('HISTORY_AUTHORITY_BUSY', 'fixture'); };
  const live = new FakeLive(connection);
  let authenticate!: (game: LiveGameConnection) => void, connectingSignal: AbortSignal | undefined, settled = false;
  const game = new DiscoveredGameClient(selection, { historyReader: reader, discover: async () => connection,
    connect: (_connection, waiting) => { connectingSignal = waiting; return new Promise(resolve => { authenticate = resolve; }); } });
  const pending = game.call('operations.get', operationLookupRevision, historyQuery, signal()).finally(() => { settled = true; });
  const rejected = assert.rejects(pending, code('HISTORY_TIMEOUT'));
  try {
    await immediate(); t.mock.timers.tick(5001); await immediate();
    assert.equal(settled, false, 'timeout is not shared authentication completion');
    assert.equal(connectingSignal?.aborted, false); assert.equal(live.calls.length, 0);
    authenticate(live); await rejected;
    assert.equal(live.calls.length, 0); assert.equal(reader.deadlines.length, 1);
  } finally { authenticate?.(live); await game.close(); await Promise.allSettled([pending]); }
});

test('历史读取转到活动连接后，超过同一截止时间的回包不能当作成功', async t => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const { game, reader, live } = setup();
  reader.next = async () => { throw new GameClientError('HISTORY_AUTHORITY_BUSY', 'fixture'); };
  live.result = query => { t.mock.timers.tick(5001); return activeLookup(query); };
  try {
    await assert.rejects(game.call('operations.get', operationLookupRevision, historyQuery, signal()), code('HISTORY_TIMEOUT'));
    assert.equal(live.calls.length, 1);
    assert.equal(reader.requests.length, 1);
  } finally { await game.close(); }
});

for (const failedOwner of ['live', 'history']) {
  test(`真实关闭等待活动与历史owner，保留 ${failedOwner} 清理失败`, async () => {
    const reader = new FakeReader();
    const { game, live } = setup(reader);
    const slow = Promise.withResolvers<void>();
    const failure = new Error(failedOwner + ' cleanup fixture');
    live.close = async () => { if (failedOwner === 'live') throw failure; await slow.promise; };
    reader.close = async () => { if (failedOwner === 'history') throw failure; await slow.promise; };
    await game.call('operations.get', operationLookupRevision, { ...historyQuery, source: 'live' }, signal());
    const closing = game.close();
    assert.equal(game.close(), closing);
    let finished = false;
    const result = closing.then(() => { finished = true; }, error => { finished = true; return error; });
    await immediate();
    const settledWhileBusy = finished;
    slow.resolve();
    assert.equal(await result, failure);
    assert.equal(settledWhileBusy, false);
  });
}

test('关闭碰到认证交回的连接时，交接清理失败仍计入本次关闭', async () => {
  const authenticate = Promise.withResolvers<LiveGameConnection>();
  const live = new FakeLive(connection);
  const failure = new Error('late connection cleanup fixture');
  let cleanupCalls = 0;
  live.close = async () => { cleanupCalls++; throw failure; };
  const game = new DiscoveredGameClient(selection, { discover: async () => connection, connect: () => authenticate.promise });
  const pending = assert.rejects(game.call('operations.get', operationLookupRevision, { ...historyQuery, source: 'live' }, signal()), code('CANCELLED'));
  await immediate();
  const closing = game.close();
  const result = closing.then(() => undefined, error => error);
  authenticate.resolve(live);
  assert.equal(await result, failure);
  await pending;
  assert.equal(cleanupCalls, 1);
});

test('没有固定reader依赖的standalone组合不从PATH或discovery猜历史入口', async () => {
  let discoveries = 0;
  const game = new DiscoveredGameClient(selection, { discover: async () => { discoveries++; return connection; } });
  try { await assert.rejects(game.call('operations.get', operationLookupRevision, historyQuery, signal()), code('HISTORY_READER_UNAVAILABLE')); assert.equal(discoveries, 0); }
  finally { await game.close(); }
  const args = ['--profile', 'reader', '--environment', 'fixture', '--core-manifest-sha256', 'a'.repeat(64), '--stdio-relay', 'a'.repeat(32)];
  assert.equal(parseHostOptions(args).historyReader, undefined);
  assert.throws(() => parseHostOptions([...args, '--history-reader', 'PATH-program']));
});

const request: OperationHistoryRequest = { formatVersion: 3, environmentId: 'fixture', profileId: 'reader',
  expectedAuthorityEpoch: null, expectedGrantEpoch: null, expectedProfileInstanceId: null,
  query: { kind: 'operation', selector: historyQuery.selector } };

test('操作回读核对真正来源、原选择器和已保留的加载事实', () => {
  const record = historyCapture.record;
  const unknownCity = { ...operationCapture, lookup: { ...operationCapture.lookup, record: { ...record,
    sourceContext: { ...record.sourceContext, gameState: 'ready', cityId: null },
    load: { ...record.load, observationContext: { ...record.load.observationContext!, cityId: null } } } } };
  assert.deepEqual(requireOperationCapture(unknownCity, request).lookup, unknownCity.lookup);
  for (const mutate of [
    (v: any) => { v.lookup.record.operationId = 'wrong'; },
    (v: any) => { v.lookup.record.load.isObservationCurrent = true; },
    (v: any) => { v.lookup.record.sourceContext.generation = '01'; },
    (v: any) => { v.lookup.record.sourceContext.cityId = 'unexpected-menu-city'; },
    (v: any) => { v.lookup.record.load.observationContext.gameState = 'loading'; },
    (v: any) => { v.lookup.record.load.observationContext.generation = '9223372036854775808'; },
    (v: any) => { v.lookup.record.terminalSequence = v.source.checkpoint.throughSequence + 1; },
    (v: any) => { v.lookup.record.originInstanceId = 'wrong'; },
    (v: any) => { v.source.checkpoint.environmentId = 'other'; },
  ]) {
    const value = structuredClone(operationCapture); mutate(value);
    assert.throws(() => requireOperationCapture(value, request), code('INVALID_HISTORY_RESULT'));
  }
  assert.equal(historyAge(100, 99), null); assert.equal(historyAge(100, 200), 100); assert.equal(historyAge(1, Number.MAX_VALUE), null);
});

function native(mode: string) {
  let child: ChildProcess | undefined, closed = false;
  const reader = new NativeHistoryReader(resolve('fixture-reader.exe'), (_path, args, options) => {
    assert.deepEqual(args, ['--capture-history']); assert.deepEqual(options.stdio, ['overlapped', 'overlapped', 'ignore']);
    assert.equal(options.shell, false); assert.equal(options.windowsHide, true);
    child = spawn(process.execPath, [fileURLToPath(new URL('./history-reader-fixture.mjs', import.meta.url)), mode], options);
    child.once('close', () => { closed = true; }); return child;
  });
  return { reader, isClosed: () => closed, getChild: () => child };
}

test('历史子进程只接受完整 JSON 和正常退出，拒绝未知退出码、超限与坏 UTF-8', { timeout: 10000 }, async () => {
  for (const [mode, expected] of [['normal', undefined], ['busy', 'HISTORY_AUTHORITY_BUSY'], ['unknown', 'HISTORY_READER_UNAVAILABLE'],
    ['invalid', 'INVALID_HISTORY_RESPONSE'], ['utf8', 'INVALID_HISTORY_RESPONSE'], ['large', 'BUDGET_EXCEEDED'], ['nonzero', 'HISTORY_IO_UNAVAILABLE']] as const) {
    const { reader, isClosed } = native(mode);
    try {
      const result = reader.read(request, signal(), performance.now() + 2000);
      if (expected) await assert.rejects(result, code(expected)); else assert.deepEqual(await result, operationCapture);
      assert.equal(isClosed(), true); assert.deepEqual(reader.usage, { readers: 0, reservedPayloadBytes: 0 });
    } finally { await reader.close(); }
  }
});

test('任务历史关联实际发出的选择器，并能返回完整八项名单', { timeout: 10000 }, async () => {
  const normal = native('normal'), mutable = structuredClone(taskRequest);
  try {
    const pending = normal.reader.read(mutable, signal(), performance.now() + 2000);
    Object.assign(mutable, { query: { kind: 'task', taskId: 'changed-after-send' } });
    assert.deepEqual(await pending, taskCapture);
    assert.equal(normal.isClosed(), true);
  } finally { await normal.reader.close(); }
  const expanded = native('eight-large');
  try {
    const value = requireTaskCapture(await expanded.reader.read(taskRequest, signal(), performance.now() + 2000), taskRequest);
    assert.equal(value.result.kind === 'tasks' && value.result.tasks.length, 8);
    assert.equal(value.source.producerInstanceId, '\u{1F680}'.repeat(128));
    assert.equal(expanded.isClosed(), true);
  } finally { await expanded.reader.close(); }
  const oversized = native('large');
  try { await assert.rejects(oversized.reader.read(taskRequest, signal(), performance.now() + 2000), code('BUDGET_EXCEEDED')); }
  finally { await oversized.reader.close(); }
});

for (const [name, input, outputBytes] of [['操作', request, 32768], ['任务', taskRequest, 49152]] as const) {
  test(`${name}历史收到完整回包仍持有子进程，另一请求不能提前占用`, { timeout: 5000 }, async () => {
    const { reader, getChild, isClosed } = native('hold');
    const controller = new AbortController(); let settled = false;
    const pending = reader.read(input, controller.signal, performance.now() + 2000);
    const rejected = assert.rejects(pending, code('CANCELLED')).finally(() => { settled = true; });
    try {
      await new Promise<void>(resolveData => getChild()!.stdout!.once('data', () => resolveData()));
      await immediate(); assert.equal(settled, false);
      assert.deepEqual(reader.usage, { readers: 1, reservedPayloadBytes: 4096 + outputBytes });
      await assert.rejects(reader.read(input === request ? taskRequest : request, signal(), performance.now() + 1000), code('BUSY'));
      if (input === request) await reader.close(); else controller.abort();
      await rejected; assert.equal(isClosed(), true);
      assert.deepEqual(reader.usage, { readers: 0, reservedPayloadBytes: 0 });
    } finally { controller.abort(); await Promise.allSettled([pending, reader.close()]); }
  });
}

test('历史子进程先退出时，实际关闭两个管道才释放资源', { timeout: 3000 }, async () => {
  const input = new PassThrough({ autoDestroy: false }), output = new PassThrough({ autoDestroy: false });
  const child = new ChildProcess();
  Object.defineProperties(child, { stdin: { value: input }, stdout: { value: output } });
  const reader = new NativeHistoryReader(resolve('fixture-reader.exe'), () => child);
  let settled = false;
  const pending = reader.read(request, signal(), performance.now() + 2000).finally(() => { settled = true; });
  try {
    input.resume(); output.end(JSON.stringify(operationCapture));
    await immediate(); child.emit('close', 0, null); await immediate();
    assert.equal(settled, false, 'process close and completed stdin write do not prove stdio close');
    assert.equal(reader.usage.readers, 1);
    input.destroy(); await immediate(); assert.equal(settled, false, 'stdout must independently close');
    output.destroy(); assert.deepEqual(await pending, operationCapture);
    assert.deepEqual(reader.usage, { readers: 0, reservedPayloadBytes: 0 });
  } finally { input.destroy(); output.destroy(); await Promise.allSettled([pending, reader.close()]); }
});

test('绝对deadline和spawn失败均等待实际owner完成，不留新的reader槽', { timeout: 5000 }, async () => {
  const { reader, isClosed } = native('hold');
  try { await assert.rejects(reader.read(request, signal(), performance.now() + 300), code('HISTORY_TIMEOUT')); assert.equal(isClosed(), true); }
  finally { await reader.close(); }
  const missing = new NativeHistoryReader(resolve('definitely-absent-history-reader.exe'));
  try { await assert.rejects(missing.read(request, signal(), performance.now() + 1000), code('HISTORY_READER_UNAVAILABLE')); assert.equal(missing.usage.readers, 0); }
  finally { await missing.close(); }
});

const retainedCapability = capabilities.find(capability => capability.id === 'operations.get')!;

test('道路发布未知时保留已确认扣款，未提交回执不能有扣款', () => {
  const selector = { kind: 'submissionKey', submissionKey: { writeContextId: 'road-ctx', requestId: 'road-1' } } as const;
  const scope = { instanceId: connection.instanceId, generation: '2' };
  const lookup = {
    kind: 'roadBuildFound', operationId: 'road-op', originInstanceId: scope.instanceId,
    state: 'unknown', durability: 'durable', mayHaveApplied: true,
    sourceContext: { ...scope, gameState: 'ready', cityId: null },
    target: { candidateVersion: 'a'.repeat(64), query: { scope, asset: { index: 17, version: 1, nativeId: 'Small Road' },
      start: { kind: 'ground', x: 0, z: 11, elevationOffset: 0 }, end: { kind: 'ground', x: 50, z: 11, elevationOffset: 0 }, tangentIntersection: null } },
    receipt: { submissionKnowledge: 'unknown', reasonCode: 'ROAD_APPLY_UNCONFIRMED', charge: 740, edges: [] },
  };
  const response = { selector, result: { kind: 'live', instanceId: scope.instanceId, lookup } };
  assert.equal(requireOperationLookup({ selector }, response), response);
  const invalid = { ...lookup, state: 'failed', mayHaveApplied: false,
    receipt: { ...lookup.receipt, submissionKnowledge: 'notSubmitted' } };
  assert.throws(() => requireOperationLookup({ selector }, { ...response, result: { ...response.result, lookup: invalid } }),
    code('INVALID_GAME_RESULT'));
});

test('按原键回读旧边拆分时保留有向两段，拒绝串旧边、实体冲突和不完整拆分', () => {
  const selector = { kind: 'submissionKey', submissionKey: { writeContextId: 'road-ctx', requestId: 'road-split' } } as const;
  const scope = { instanceId: connection.instanceId, generation: '2' };
  const end = { kind: 'edge', index: 27, version: 3, curvePosition: 0.5 };
  const query = { scope, asset: { index: 17, version: 1, nativeId: 'Small Road' },
    start: { kind: 'ground', x: 0, z: 11, elevationOffset: 0 }, end, tangentIntersection: null };
  const split = { original: { index: 27, version: 3 }, junction: { index: 56, version: 4 },
    before: { index: 61, version: 5 }, after: { index: 44, version: 7 } };
  const built = { index: 82, version: 4 };
  const receipt = { submissionKnowledge: 'submitted', reasonCode: 'ROAD_PUBLISHED', charge: 740,
    edges: [built], replacements: [split] };
  const response = { selector, result: { kind: 'live', instanceId: scope.instanceId, lookup: {
    kind: 'roadBuildFound', operationId: 'road-op', originInstanceId: scope.instanceId,
    state: 'succeeded', durability: 'durable', mayHaveApplied: true,
    sourceContext: { ...scope, gameState: 'ready', cityId: null }, target: { candidateVersion: 'a'.repeat(64), query }, receipt,
  } } };
  const check = (lookup: unknown = response.result.lookup) => requireOperationLookup({ selector },
    { ...response, result: { ...response.result, lookup } });
  assert.deepEqual(check(), response);
  for (const replacement of [{ ...split, original: { ...split.original, version: 2 } }, { ...split, after: split.before },
    { ...split, junction: built }]) {
    assert.throws(() => check({ ...response.result.lookup, receipt: { ...receipt, replacements: [replacement] } }),
      code('INVALID_GAME_RESULT'));
  }
  assert.throws(() => check({ ...response.result.lookup, target: { ...response.result.lookup.target,
    query: { ...query, start: { ...end, index: 34 } } } }), code('INVALID_GAME_RESULT'));
});

test('建筑扣款已确认但未确认发布时可按原键查询，拒绝串键与矛盾付款', () => {
  const selector = { kind: 'submissionKey', submissionKey: { writeContextId: 'build-ctx', requestId: 'station' } } as const;
  const scope = { instanceId: connection.instanceId, generation: '2' };
  const record = {
    terminalSequence: 5, operationId: 'build-operation', submissionKey: selector.submissionKey,
    sourceContext: { ...scope, gameState: 'ready', cityId: null },
    target: { scope, asset: { index: 3, version: 1, nativeId: 'BuildingPrefab:Station' },
      pose: { x: 15, z: 20, headingDegrees: 0 }, quote: { position: [15, 9, 20], rotation: [0, 0, 0, 1], cost: 740 } },
    receipt: { submissionKnowledge: 'unknown', reasonCode: 'BUILDING_APPLY_UNCONFIRMED', charge: 740, building: null, notificationQueued: false },
  };
  const request: OperationHistoryRequest = {
    formatVersion: 3, environmentId: selection.environment, profileId: selection.profile,
    expectedAuthorityEpoch: null, expectedGrantEpoch: null, expectedProfileInstanceId: null, query: { kind: 'operation', selector },
  };
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'buildingBuildFound' as const, record: record } };
  const value = offlineLookup(requireOperationCapture(capture, request), 200);
  assert.equal(value.result.kind, 'history');
  assert.deepEqual(value.result.lookup, { kind: 'buildingBuildFound', record });
  const live = { selector, result: { kind: 'live', instanceId: scope.instanceId, lookup: {
    kind: 'buildingBuildFound', operationId: record.operationId, originInstanceId: scope.instanceId,
    state: 'unknown', durability: 'durable', mayHaveApplied: true, target: record.target,
    sourceContext: record.sourceContext, receipt: record.receipt,
  } } };
  assert.equal(requireOperationLookup({ selector }, live), live);
  assert.throws(() => requireOperationCapture({ ...capture, buildingBuildRecord: { ...record,
    submissionKey: { ...record.submissionKey, requestId: 'another' } } }, request), code('INVALID_HISTORY_RESULT'));
  for (const receipt of [{ ...record.receipt, charge: 741 }, { ...record.receipt, notificationQueued: true }]) {
    assert.throws(() => requireOperationLookup({ selector },
      { ...live, result: { ...live.result, lookup: { ...live.result.lookup, receipt } } }), code('INVALID_GAME_RESULT'));
  }
});

for (const modern of [false, true]) test(`官方SDK ${modern ? '2026' : '2025'}活动查询保历史source/selector和只读错误事实`, async () => {
  const { game, reader } = setup();
  const budget = new WorkBudget(8);
  const input = new PassThrough(), output = new PassThrough();
  const parser = new ReadBuffer({ maxBufferSize: 65537 });
  const clientTransport: Transport = { start: async () => {}, send: async value => { input.write(serializeMessage(value)); }, close: async () => { input.end(); } };
  output.once('close', () => clientTransport.onclose?.());
  output.on('data', (chunk: Buffer) => { parser.append(chunk); for (let value = parser.readMessage(); value !== null; value = parser.readMessage()) clientTransport.onmessage?.(value); });
  const host = startStdioHost({ game, workBudget: budget, capabilities: [retainedCapability] }, input, output);
  const client = new Client({ name: 'history-fixture', version: '1' }, { capabilities: {}, versionNegotiation: { mode: modern ? { pin: '2026-07-28' } : 'legacy' } });
  try {
    await client.connect(clientTransport);
    const success = await client.callTool({ name: 'skylines_operation_get', arguments: historyQuery });
    assert.notEqual(success.isError, true); requireContract(retainedCapability.outputId, success.structuredContent);
    reader.next = async () => { throw new GameClientError('HISTORY_UNAVAILABLE', '历史记录不可用。'); };
    const rejected = await client.callTool({ name: 'skylines_operation_get', arguments: historyQuery });
    const error = (rejected.structuredContent as { error: Record<string, unknown> }).error;
    assert.equal(rejected.isError, true); assert.equal(error.source, 'history'); assert.deepEqual(error.selector, historyQuery.selector);
    assert.equal(error.operationId, 'operation-1'); assert.equal(Object.hasOwn(error, 'mayHaveApplied'), false);
    assert.deepEqual((await client.listTools()).tools.find(tool => tool.name === retainedCapability.toolName)?.outputSchema,
      schemaById[retainedCapability.outputId]);
  } finally { await client.close(); await host.close(); await game.close(); assert.equal(budget.active, 0); }
});

function retainedMissing(query: OperationQueryV3): OperationLookupV43 {
  return { selector: query.selector, result: { kind: 'live', instanceId: connection.instanceId,
    lookup: { kind: 'unavailable', reason: 'RETENTION_NOT_COVERED' } } };
}

test('查询直接读取未覆盖原因，保现行修订与原选择器', async () => {
  const { game, live, reader, counts } = setup();
  live.result = retainedMissing;
  try {
    for (const selector of [historyQuery.selector, { kind: 'submissionKey' as const,
      submissionKey: { writeContextId: 'ctx-retired', requestId: 'req-retired' } }]) {
      const query = { selector };
      assert.deepEqual(await game.call('operations.get', operationLookupRevision, query, signal()), retainedMissing(query));
      requireOperationLookup(query, retainedMissing(query));
    }
    assert.deepEqual(live.revisions, [operationLookupRevision, operationLookupRevision]);
    assert.equal(reader.requests.length, 0); assert.deepEqual(counts(), { discoveries: 1, connections: 1 });
    const invalid = retainedMissing({ selector: historyQuery.selector });
    assert.throws(() => requireOperationLookup({ selector: historyQuery.selector }, { ...invalid,
      result: { ...invalid.result, instanceId: 'other-instance' } }, { instanceId: connection.instanceId }), code('INVALID_GAME_RESULT'));
  } finally { await game.close(); }
});

test('查询使用统一Native历史读取、固定主体和唯一definite-busy活来源，不因读取失败改源', async () => {
  const { game, reader, live, counts } = setup();
  try {
    const historical = await game.call('operations.get', operationLookupRevision, historyQuery, signal());
    requireContract(schemaIds.OperationLookupV43, historical);
    assert.deepEqual(counts(), { discoveries: 0, connections: 0 });
    assert.equal(reader.requests[0]?.formatVersion, 3);
    assert.deepEqual(reader.requests[0]?.query.selector, historyQuery.selector);
    reader.next = async () => { throw new GameClientError('SUBJECT_CHANGED', 'fixture'); };
    await assert.rejects(game.call('operations.get', operationLookupRevision, historyQuery, signal()), code('SUBJECT_CHANGED'));
    reader.next = async () => { throw new GameClientError('HISTORY_AUTHORITY_BUSY', 'fixture'); };
    requireContract(schemaIds.OperationLookupV43, await game.call('operations.get', operationLookupRevision, historyQuery, signal()));
    assert.deepEqual(live.revisions, [operationLookupRevision]); assert.deepEqual(counts(), { discoveries: 1, connections: 1 });
    const nativeRequests = reader.requests.length;
    live.failure = new GameClientError('UNAUTHORIZED', 'fixture');
    await assert.rejects(game.call('operations.get', operationLookupRevision, historyQuery, signal()), code('UNAUTHORIZED'));
    assert.equal(reader.requests.length, nativeRequests);
    assert.deepEqual(live.revisions, [operationLookupRevision, operationLookupRevision]);
  } finally { await game.close(); }
});

test('活动查询使用生成绑定，旧修订不静默映射', () => {
  assert.equal(retainedCapability.schemaRevision, operationLookupRevision);
  assert.equal(retainedCapability.inputId, schemaIds.OperationQueryV3);
  assert.equal(retainedCapability.outputId, schemaIds.OperationLookupV43);
  assert.equal(validateContract(schemaIds.WireRequest, { kind: 'request', requestId: 'current-operation',
    capabilityId: 'operations.get', schemaRevision: operationLookupRevision, arguments: historyQuery }).valid, true);
  for (const schemaRevision of ['40', '39', '38', '37', '36', '35', '34', '33', '32', '31', '30', '29', '28', '27', '26', '25', '24', '23', '22', '21', '20', '19', '18', '17', '16', '15', '14', '13', '12', '11', '10', '9', '8', '7', '6', '5', '4', '3']) assert.equal(validateContract(schemaIds.WireRequest,
    { kind: 'request', requestId: 'inactive-operation-revision', capabilityId: 'operations.get', schemaRevision, arguments: historyQuery }).valid, false);
});

test('模组操作把部分完成和已请求保留为待核实，拒绝误报成功和无效命令摘要', () => {
  const record = {
    terminalSequence: 5, operationId: 'pm-build', submissionKey: { writeContextId: 'write-a', requestId: 'build-a' },
    sourceContext: { instanceId: 'instance-a', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { action: 'placemaker.build', subject: 'preview-1', parametersSha256: '9'.repeat(64) },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'PARTIAL_BUILD',
      observed: { result: 'partial', reference: 'group-1', affected: 3 } },
  } as const;
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const request: OperationHistoryRequest = { ...taskRequest, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'modActionFound', record } } satisfies NativeOperationCapture;
  const offline = offlineLookup(requireOperationCapture(capture, request), 100);
  assert.deepEqual(requireOperationLookup({ selector, source: 'history' }, offline), offline);
  const lookup = { kind: 'modActionFound', operationId: record.operationId, originInstanceId: record.sourceContext.instanceId,
    sourceContext: record.sourceContext, target: record.target, receipt: record.receipt, state: 'unknown',
    mayHaveApplied: true, durability: 'durable' };
  const check = (row: unknown) => requireOperationLookup({ selector }, { selector,
    result: { kind: 'live', instanceId: record.sourceContext.instanceId, lookup: row } });
  for (const result of ['partial', 'requested']) {
    const row = { ...lookup, receipt: { ...record.receipt, observed: { ...record.receipt.observed, result } } };
    check(row);
    assert.throws(() => check({ ...row, state: 'succeeded' }), code('INVALID_GAME_RESULT'));
  }
  assert.throws(() => check({ ...lookup, target: { ...record.target, parametersSha256: 'z'.repeat(64) } }),
    code('INVALID_GAME_RESULT'));
});

test('全城政策回执保持原生数值和同组替换证据', () => {
  const record = {
    terminalSequence: 5, operationId: 'city-policy',
    submissionKey: { writeContextId: 'scope-a', requestId: 'policy-a' },
    sourceContext: { instanceId: 'instance-a', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { policy: { index: 51, version: 4 }, replaces: { index: 66, version: 3 },
      expected: { active: false, adjustment: Math.fround(0.1) }, desired: { active: true, adjustment: Math.fround(0.2) } },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'CITY_POLICY_APPLIED',
      observed: { active: true, adjustment: Math.fround(0.2) } },
  } as const;
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const request: OperationHistoryRequest = { ...taskRequest, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'cityPolicyFound', record } } satisfies NativeOperationCapture;
  const query = { selector, source: 'history' } as const;
  const offline = offlineLookup(requireOperationCapture(capture, request), 100);
  assert.deepEqual(requireOperationLookup(query, offline, { access: 'offlineLease' }), offline);
  const live = { selector, result: { kind: 'live', instanceId: record.sourceContext.instanceId,
    lookup: { kind: 'cityPolicyFound', operationId: record.operationId, originInstanceId: record.sourceContext.instanceId,
      sourceContext: record.sourceContext, target: record.target, receipt: record.receipt, state: 'succeeded',
      mayHaveApplied: true, durability: 'durable' } } };
  assert.deepEqual(requireOperationLookup({ selector }, live), live);
  const wrong = [
    { ...record, target: { ...record.target, replaces: record.target.policy } },
    { ...record, receipt: { ...record.receipt, observed: { active: true, adjustment: 0.2 } } },
    { ...record, receipt: { ...record.receipt, submissionKnowledge: 'unknown' } },
  ];
  for (const bad of wrong) assert.throws(() => requireOperationLookup(query,
    { ...offline, result: { ...offline.result, lookup: { kind: 'cityPolicyFound', record: bad } } },
    { access: 'offlineLease' }), code('INVALID_HISTORY_RESULT'));
});

test('设施政策的历史回执保留原键并拒绝矛盾回读', () => {
  const record = {
    terminalSequence: 5, operationId: 'empty-landfill', submissionKey: { writeContextId: 'write-a', requestId: 'empty-1' },
    sourceContext: { instanceId: 'live-instance', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { building: { index: 44, version: 3 }, policy: 'emptying', expected: false, desired: true },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'SERVICE_POLICY_APPLIED', observed: true },
  } as const;
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const query = { selector, source: 'history' } as const;
  const mixed = { kind: 'mixed', checkpoint: { formatVersion: 2, productId: 'skylineslink', environmentId: 'fixture',
    storeId: 'store-a', throughSequence: 6, producerVersion: '0.1.0-fixture', producerInstanceId: 'live-instance',
    producerCoreManifestSha256: 'a'.repeat(64), journalSchemaRevision: 3, publishedAtUnixMs: 1,
    selection: 'confirmedTaskMetadataAndOperationTerminals', throughBytes: 1_500 } } as const;
  const response = { selector, result: { kind: 'history', access: 'offlineLease', source: mixed, ageMs: 10, integrity: 'sha256Verified',
    lookup: { kind: 'buildingServicePolicyFound', record } } };
  assert.deepEqual(requireOperationLookup(query, response, { access: 'offlineLease' }), response);
  for (const wrong of [
    { ...record, receipt: { ...record.receipt, observed: false } },
    { ...record, receipt: { ...record.receipt, submissionKnowledge: 'notSubmitted' } },
    { ...record, submissionKey: { ...record.submissionKey, requestId: 'other-request' } },
  ]) assert.throws(() => requireOperationLookup(query,
    { ...response, result: { ...response.result, lookup: { ...response.result.lookup, record: wrong } } },
    { access: 'offlineLease' }), code('INVALID_HISTORY_RESULT'));
});

test('设施改配原键在线与离线回读保留原地区、所见值和实际成员状态', () => {
  const record = {
    terminalSequence: 5, operationId: 'facility-district',
    submissionKey: { writeContextId: 'scope-a', requestId: 'assign-a' },
    sourceContext: { instanceId: 'instance-a', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { building: { index: 44, version: 3 }, district: { index: 18, version: 2 },
      districtType: 'overlay', expected: true, desired: false },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'SERVICE_DISTRICT_APPLIED', observed: false },
  } as const;
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const request: OperationHistoryRequest = { ...taskRequest, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, selector,
    source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'buildingServiceDistrictFound' as const, record: record } } satisfies NativeOperationCapture;
  const query = { selector, source: 'history' } as const;
  const offline = offlineLookup(requireOperationCapture(capture, request), 100);
  assert.deepEqual(offline.result.lookup, { kind: 'buildingServiceDistrictFound', record });
  assert.deepEqual(requireOperationLookup(query, offline, { access: 'offlineLease' }), offline);
  const live = { selector, result: { kind: 'live', instanceId: record.sourceContext.instanceId,
    lookup: { kind: 'buildingServiceDistrictFound', operationId: record.operationId, originInstanceId: record.sourceContext.instanceId,
      sourceContext: record.sourceContext, target: record.target, receipt: record.receipt, state: 'succeeded',
      mayHaveApplied: true, durability: 'durable' } } };
  assert.deepEqual(requireOperationLookup({ selector }, live), live);
  for (const receipt of [
    { ...record.receipt, observed: true },
    { ...record.receipt, submissionKnowledge: 'unknown' },
    { ...record.receipt, submissionKnowledge: 'notSubmitted' },
  ]) assert.throws(() => requireOperationCapture({ ...capture, buildingServiceDistrictRecord: { ...record, receipt } }, request),
    code('INVALID_HISTORY_RESULT'));
});

test('市级费率历史只接受实际单精度回读', () => {
  const submissionKey = { writeContextId: 'scope-a', requestId: 'water-fee' };
  const selector = { kind: 'submissionKey', submissionKey } as const;
  const request: OperationHistoryRequest = { ...taskRequest, query: { kind: 'operation', selector } };
  const record = {
    terminalSequence: 5, operationId: 'water-fee-operation', submissionKey,
    sourceContext: { instanceId: 'instance-a', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { servicePrefab: { index: 14, version: 2 }, resource: 'Water', expectedRate: 0, desiredRate: Math.fround(0.1) },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'SERVICE_FEE_APPLIED', observed: Math.fround(0.1) },
  } as const;
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'economyServiceFeeFound', record } } satisfies NativeOperationCapture;
  assert.deepEqual(offlineLookup(requireOperationCapture(capture, request), 100).result.lookup, capture.lookup);
  const inconsistent = { ...record, receipt: { ...record.receipt, observed: 0.1 } };
  assert.throws(() => requireOperationCapture({ ...capture, lookup: { ...capture.lookup, record: inconsistent } }, request),
    code('INVALID_HISTORY_RESULT'));
});

test('税率历史回执关联原选择器并校验归一化后的实际分项', () => {
  const submissionKey = { writeContextId: 'scope-a', requestId: 'food-tax' };
  const selector = { kind: 'submissionKey', submissionKey } as const;
  const request: OperationHistoryRequest = { ...taskRequest, query: { kind: 'operation', selector } };
  const observed = {
    selectedPercent: 14, cityPercent: 10, residentialPercent: 10, commercialPercent: 11,
    industrialPercent: 10, officePercent: 10, residentialByEducation: [10, 10, 10, 10, 10],
    resourceNames: ['Food', 'Software'], commercialByResource: [14, null],
    industrialByResource: [10, null], officeByResource: [null, 10],
  };
  const record = {
    terminalSequence: 5, operationId: 'food-tax-operation', submissionKey,
    sourceContext: { instanceId: 'instance-a', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { area: 'commercial', educationLevel: null, resource: 'Food', expectedPercent: 10, desiredPercent: 14 },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'TAX_RATE_APPLIED', observed },
  } as const;
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'economyTaxFound', record } } satisfies NativeOperationCapture;
  assert.deepEqual(offlineLookup(requireOperationCapture(capture, request), 100).result.lookup, capture.lookup);
  for (const commercialByResource of [[10, null], [14]]) {
    const receipt = { ...record.receipt, observed: { ...observed, commercialByResource } };
    assert.throws(() => requireOperationCapture({ ...capture,
      lookup: { ...capture.lookup, record: { ...record, receipt } } }, request), code('INVALID_HISTORY_RESULT'));
  }
});

test('清空车型栏回执验证原生自动选择，拒绝重写原键的选项证据', () => {
  const emptySelection = 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855';
  const record = {
    terminalSequence: 5, operationId: 'line-models', submissionKey: { writeContextId: 'scope-a', requestId: 'clear-primary' },
    sourceContext: { instanceId: 'instance-a', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { line: { index: 44, version: 3 }, column: 'primary', expectedVersion: 'a'.repeat(64), models: [] },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'TRANSPORT_VEHICLE_SELECTION_VERIFIED', observed: emptySelection },
  } as const;
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const request: OperationHistoryRequest = { ...taskRequest, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'transportVehicleSelectionFound' as const, record: record } };
  const query = { selector, source: 'history' } as const;
  const offline = offlineLookup(requireOperationCapture(capture, request), 100);
  assert.deepEqual(offline.result.lookup, { kind: 'transportVehicleSelectionFound', record });
  assert.deepEqual(requireOperationLookup(query, offline, { access: 'offlineLease' }), offline);
  for (const bad of [
    { ...record, receipt: { ...record.receipt, observed: 'b'.repeat(64) } },
    { ...record, receipt: { ...record.receipt, submissionKnowledge: 'notSubmitted' } },
    { ...record, target: { ...record.target, models: [{ index: 71, version: 1 }, { index: 71, version: 1 }] } },
  ]) assert.throws(() => requireOperationCapture({ ...capture, lookup: { ...capture.lookup, record: bad } }, request),
    code('INVALID_HISTORY_RESULT'));
});

test('线路时段回执拒绝错配的生效状态和未经提交的变化', () => {
  const record = {
    terminalSequence: 5, operationId: 'line-schedule', submissionKey: { writeContextId: 'scope-a', requestId: 'switch-night' },
    sourceContext: { instanceId: 'instance-a', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { kind: 'schedule', line: { index: 44, version: 3 }, expected: 'day', desired: 'night' },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'TRANSPORT_LINE_SERVICE_APPLIED', observed: 'night' },
  } as const;
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const request: OperationHistoryRequest = { ...taskRequest, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'transportLineServiceFound' as const, record: record } };
  const query = { selector, source: 'history' } as const;
  const offline = offlineLookup(requireOperationCapture(capture, request), 100);
  assert.deepEqual(offline.result.lookup, { kind: 'transportLineServiceFound', record });
  assert.deepEqual(requireOperationLookup(query, offline, { access: 'offlineLease' }), offline);
  for (const receipt of [
    { ...record.receipt, observed: 'day' },
    { ...record.receipt, submissionKnowledge: 'unknown' },
    { ...record.receipt, submissionKnowledge: 'notSubmitted' },
  ]) assert.throws(() => requireOperationCapture({ ...capture, transportLineServiceRecord: { ...record, receipt } }, request),
    code('INVALID_HISTORY_RESULT'));
});

test('线路配车回执验证目标数量并拒绝同次选择的其他终态', () => {
  const record = {
    terminalSequence: 5, operationId: 'line-count', submissionKey: { writeContextId: 'scope-a', requestId: 'increase-count' },
    sourceContext: { instanceId: 'instance-a', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { line: { index: 44, version: 3 }, expectedCount: 1, desiredCount: 2 },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'TRANSPORT_LINE_VEHICLE_COUNT_APPLIED', observed: 2 },
  } as const;
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const request: OperationHistoryRequest = { ...taskRequest, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'transportLineVehicleCountFound' as const, record: record } };
  const offline = offlineLookup(requireOperationCapture(capture, request), 100);
  assert.deepEqual(offline.result.lookup, { kind: 'transportLineVehicleCountFound', record });
  for (const receipt of [{ ...record.receipt, observed: 1 }, { ...record.receipt, submissionKnowledge: 'notSubmitted' }])
    assert.throws(() => requireOperationCapture({ ...capture, transportLineVehicleCountRecord: { ...record, receipt } }, request),
      code('INVALID_HISTORY_RESULT'));
  assert.throws(() => requireOperationCapture({ ...capture, extraRecord: operationCapture.lookup.record }, request), code('INVALID_HISTORY_RESULT'));
});

test('线路零票价回执按原键回查并拒绝矛盾结果', () => {
  const record = {
    terminalSequence: 5, operationId: 'line-fare',
    submissionKey: { writeContextId: 'scope-a', requestId: 'disable-fare' },
    sourceContext: { instanceId: 'instance-a', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { line: { index: 44, version: 3 }, expectedAmount: 5, desiredAmount: 0 },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'TRANSPORT_FARE_APPLIED', observed: 0 },
  } as const;
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const request: OperationHistoryRequest = { ...taskRequest, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'transportLineFareFound' as const, record: record } };
  const query = { selector, source: 'history' } as const;
  const offline = offlineLookup(requireOperationCapture(capture, request), 100);
  assert.deepEqual(offline.result.lookup, { kind: 'transportLineFareFound', record });
  assert.deepEqual(requireOperationLookup(query, offline, { access: 'offlineLease' }), offline);
  for (const receipt of [{ ...record.receipt, observed: 5 }, { ...record.receipt, submissionKnowledge: 'unknown' },
    { ...record.receipt, submissionKnowledge: 'notSubmitted' }]) {
    assert.throws(() => requireOperationCapture({ ...capture, transportLineFareRecord: { ...record, receipt } }, request),
      code('INVALID_HISTORY_RESULT'));
  }
});

test('固定升级只在已发布并登记后成功，离线回读核对原建筑和提交键', async () => {
  const fixedUpgrade: FixedUpgradeRecordV2 = {
    terminalSequence: 5, operationId: 'install-annex',
    submissionKey: { writeContextId: 'write-1', requestId: 'annex-1' },
    sourceContext: { instanceId: 'live-instance', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { scope: { instanceId: 'live-instance', generation: '7' }, building: { index: 28, version: 6 },
      upgrade: { index: 19, version: 2, nativeId: 'annex' }, slot: 3,
      quote: { position: [18, 9, 20], rotation: [0, 0, 0, 1], cost: 230 } },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'FIXED_UPGRADE_REGISTERED', charge: 230,
      building: { index: 28, version: 6 }, upgrade: { index: 36, version: 1 }, notificationQueued: true, registered: true }
  };
  const selector = { kind: 'submissionKey', submissionKey: fixedUpgrade.submissionKey } as const;
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'fixedUpgradeFound' as const, record: fixedUpgrade } } satisfies NativeOperationCapture;
  const reader = new FakeReader();
  let next = capture;
  reader.read = async () => next;
  const { game, live } = setup(reader);
  try {
    const history = await game.call('operations.get', operationLookupRevision, { selector, source: 'history' }, signal()) as OperationLookupV43;
    assert.deepEqual(history.result.lookup, { kind: 'fixedUpgradeFound', record: fixedUpgrade });
    next = { ...capture, lookup: { ...capture.lookup, record: { ...fixedUpgrade, receipt: { ...fixedUpgrade.receipt, building: { index: 99, version: 1 } } } } };
    await assert.rejects(game.call('operations.get', operationLookupRevision, { selector, source: 'history' }, signal()), code('INVALID_HISTORY_RESULT'));

    const refunded = { ...fixedUpgrade, target: { ...fixedUpgrade.target, quote: { ...fixedUpgrade.target.quote, cost: -100 } },
      receipt: { ...fixedUpgrade.receipt, charge: -40 } };
    const refundCapture = { ...capture, lookup: { ...capture.lookup, record: refunded } };
    reader.read = async () => refundCapture;
    const args = { selector, source: 'history' } as const;
    const refund = requireOperationLookup(args, await game.call('operations.get', operationLookupRevision, args, signal()), { access: 'offlineLease' });
    assert.deepEqual(refund.result.lookup, { kind: 'fixedUpgradeFound', record: refunded });
    for (const charge of [1, -101]) {
      reader.read = async () => ({ ...refundCapture, lookup: { ...refundCapture.lookup, record: { ...refunded, receipt: { ...refunded.receipt, charge } } } });
      await assert.rejects(game.call('operations.get', operationLookupRevision, args, signal()), code('INVALID_HISTORY_RESULT'));
    }

    live.result = query => ({ selector: query.selector, result: { kind: 'live', instanceId: connection.instanceId,
      lookup: { kind: 'fixedUpgradeFound', operationId: fixedUpgrade.operationId, originInstanceId: connection.instanceId,
        state: 'succeeded', mayHaveApplied: true, durability: 'durable', sourceContext: fixedUpgrade.sourceContext,
        target: fixedUpgrade.target, receipt: { ...fixedUpgrade.receipt, registered: false } } } });
    await assert.rejects(game.call('operations.get', operationLookupRevision, { selector }, signal()), code('INVALID_GAME_RESULT'));
  } finally { await game.close(); }
});

test('已删除但共线关联缺失的回执沿原键保持未知', () => {
  const target = { line: { index: 88, version: 2 } };
  const scope = { instanceId: connection.instanceId, generation: '4', gameState: 'ready', cityId: null } as const;
  const submissionKey = { writeContextId: 'line-delete', requestId: 'remove-route' };
  const selector = { kind: 'submissionKey', submissionKey } as const;
  const observed = { lineRemoved: true, waypointsRemaining: 0, segmentsRemaining: 0,
    stopsMissing: 0, lineLinksRemaining: 0, otherLinksMissing: 1 };
  const receipt = { submissionKnowledge: 'submitted', reasonCode: 'TRANSPORT_LINE_DELETE_UNCONFIRMED', observed } as const;
  const record = { terminalSequence: 5, operationId: 'deleted-line', submissionKey, sourceContext: scope, target, receipt };
  const request: OperationHistoryRequest = { formatVersion: 3, environmentId: selection.environment, profileId: selection.profile,
    expectedAuthorityEpoch: null, expectedGrantEpoch: null, expectedProfileInstanceId: null, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'transportLineDeleteFound', record } } satisfies NativeOperationCapture;
  assert.deepEqual(offlineLookup(requireOperationCapture(capture, request), 200).result.lookup, capture.lookup);
  assert.throws(() => requireOperationCapture({ ...capture, lookup: { ...capture.lookup,
    record: { ...record, receipt: { ...receipt, reasonCode: 'TRANSPORT_LINE_DELETE_VERIFIED' } } } }, request),
  code('INVALID_HISTORY_RESULT'));
  const live = { selector, result: { kind: 'live', instanceId: scope.instanceId, lookup: {
    kind: 'transportLineDeleteFound', operationId: record.operationId, originInstanceId: scope.instanceId,
    sourceContext: scope, state: 'unknown', mayHaveApplied: true, durability: 'durable', target, receipt } } };
  assert.deepEqual(requireOperationLookup({ selector }, live), live);
  assert.throws(() => requireOperationLookup({ selector }, { ...live, result: { ...live.result,
    lookup: { ...live.result.lookup, state: 'succeeded' } } }), code('INVALID_GAME_RESULT'));
});

test('线路颜色回执区分车队部分生效、确认生效和原值已一致', () => {
  const expected = { red: 0, green: 12, blue: 64, alpha: 255 };
  const desired = { red: 248, green: 173, blue: 0, alpha: 255 };
  const scope = { instanceId: 'game-origin', generation: '7', gameState: 'ready', cityId: 'fixture-city' } as const;
  const target = { line: { index: 44, version: 3 }, expected, desired };
  const query = { selector: { kind: 'operationId', operationId: 'color-1' } } as const;
  const lookup = { kind: 'transportLineColorFound', operationId: query.selector.operationId, originInstanceId: scope.instanceId,
    mayHaveApplied: true, state: 'unknown', durability: 'durable', target, sourceContext: scope,
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'TRANSPORT_LINE_COLOR_UNCONFIRMED',
      observed: { color: desired, registeredVehicles: 3, matchingVehicles: 2 } } } as const;
  const reply = (value: unknown) => ({ selector: query.selector, result: { kind: 'live', instanceId: scope.instanceId, lookup: value } });
  const partial = reply(lookup);
  assert.equal(requireOperationLookup(query, partial, {}), partial);
  assert.throws(() => requireOperationLookup(query, reply({ ...lookup, state: 'succeeded' }), {}), code('INVALID_GAME_RESULT'));
  const observedWithoutRoster = { color: desired, registeredVehicles: null, matchingVehicles: null };
  const lineOnly = reply({ ...lookup, receipt: { ...lookup.receipt, observed: observedWithoutRoster } });
  assert.equal(requireOperationLookup(query, lineOnly, {}), lineOnly);
  assert.throws(() => requireOperationLookup(query, reply({ ...lookup, state: 'succeeded',
    receipt: { ...lookup.receipt, reasonCode: 'TRANSPORT_LINE_COLOR_VERIFIED', observed: observedWithoutRoster } }), {}),
  code('INVALID_GAME_RESULT'));
  const verified = reply({ ...lookup, state: 'succeeded', receipt: { ...lookup.receipt, reasonCode: 'TRANSPORT_LINE_COLOR_VERIFIED',
    observed: { ...lookup.receipt.observed, matchingVehicles: 3 } } });
  assert.equal(requireOperationLookup(query, verified, {}), verified);
  const unchanged = reply({ ...lookup, mayHaveApplied: false, state: 'succeeded', target: { ...target, expected: desired },
    receipt: { submissionKnowledge: 'notSubmitted', reasonCode: 'TRANSPORT_LINE_COLOR_UNCHANGED',
      observed: { color: desired, registeredVehicles: null, matchingVehicles: null } } });
  assert.equal(requireOperationLookup(query, unchanged, {}), unchanged);
});

test('道路分区服从原加载和提交键，格子及入口齐备才返回成功', async () => {
  const record: RoadZoningRecordV2 = {
    terminalSequence: 5, operationId: 'zoning-a',
    submissionKey: { writeContextId: 'write-zoning', requestId: 'zoning-left' },
    sourceContext: { instanceId: connection.instanceId, generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { candidateVersion: 'a'.repeat(64), expectedNetAmount: 0, query: { scope: { instanceId: connection.instanceId, generation: '7' },
      edge: { index: 41, version: 7 }, enabledSides: 'left' } },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'ROAD_ZONING_APPLIED',
      observedEnabledSides: 'left', cellsVerified: true, entrancesVerified: true, settledNetAmount: null }
  };
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: taskCapture.source },
    lookup: { kind: 'roadZoningFound' as const, record: record } } satisfies NativeOperationCapture;
  const reader = new FakeReader();
  let next = capture;
  reader.read = async () => next;
  const { game, live } = setup(reader);
  try {
    const args = { selector, source: 'history' } as const;
    const history = await game.call('operations.get', operationLookupRevision, args, signal()) as OperationLookupV43;
    assert.deepEqual(history.result.lookup, { kind: 'roadZoningFound', record });
    next = { ...capture, lookup: { ...capture.lookup, record: { ...record, receipt: { ...record.receipt, observedEnabledSides: 'right' } } } };
    await assert.rejects(game.call('operations.get', operationLookupRevision, args, signal()), code('INVALID_HISTORY_RESULT'));
    next = { ...capture, lookup: { ...capture.lookup, record: { ...record, submissionKey: { ...record.submissionKey, requestId: 'wrong-request' } } } };
    await assert.rejects(game.call('operations.get', operationLookupRevision, args, signal()), code('INVALID_HISTORY_RESULT'));

    const refunded = { ...record, target: { ...record.target, expectedNetAmount: -100 },
      receipt: { ...record.receipt, submissionKnowledge: 'unknown', observedEnabledSides: null,
        cellsVerified: false, entrancesVerified: false, settledNetAmount: -40 } } as const;
    const settled = { ...capture, lookup: { ...capture.lookup, record: refunded } };
    reader.read = async () => settled;
    const lookup = requireOperationLookup(args, await game.call('operations.get', operationLookupRevision, args, signal()), { access: 'offlineLease' });
    assert.deepEqual(lookup.result.lookup, { kind: 'roadZoningFound', record: refunded });
    reader.read = async () => ({ ...settled, roadZoningRecord: { ...refunded,
      receipt: { ...refunded.receipt, settledNetAmount: -101 } } });
    await assert.rejects(game.call('operations.get', operationLookupRevision, args, signal()), code('INVALID_HISTORY_RESULT'));

    live.result = query => ({ selector: query.selector, result: { kind: 'live', instanceId: connection.instanceId,
      lookup: { kind: 'roadZoningFound', operationId: record.operationId, originInstanceId: connection.instanceId,
        state: 'succeeded', mayHaveApplied: true, durability: 'durable', sourceContext: record.sourceContext,
        target: record.target, receipt: { ...record.receipt, entrancesVerified: false } } } });
    await assert.rejects(game.call('operations.get', operationLookupRevision, { selector }, signal()), code('INVALID_GAME_RESULT'));

    live.result = query => ({ selector: query.selector, result: { kind: 'live', instanceId: connection.instanceId,
      lookup: { kind: 'roadZoningFound', operationId: record.operationId, originInstanceId: connection.instanceId,
        state: 'succeeded', mayHaveApplied: true, durability: 'durable', sourceContext: record.sourceContext,
        target: refunded.target, receipt: { ...record.receipt, settledNetAmount: null } } } });
    await assert.rejects(game.call('operations.get', operationLookupRevision, { selector }, signal()), code('INVALID_GAME_RESULT'));
  } finally { await game.close(); }
});

for (const modern of [false, true]) test(`官方SDK ${modern ? '2026' : '2025'}活动查询保未覆盖结果及source/selector错误关联`, async () => {
  let next: (query: OperationQueryV3) => unknown = retainedMissing;
  const requests: string[] = [];
  const game = { call: async (id: string, revision: string, args: unknown) => {
    assert.equal(id, 'operations.get'); requests.push(revision); return next(args as OperationQueryV3);
  }, close: async () => {} };
  const budget = new WorkBudget(8), input = new PassThrough(), output = new PassThrough();
  const parser = new ReadBuffer({ maxBufferSize: 65537 });
  const transport: Transport = { start: async () => {}, send: async value => { input.write(serializeMessage(value)); }, close: async () => { input.end(); } };
  output.once('close', () => transport.onclose?.());
  output.on('data', (chunk: Buffer) => { parser.append(chunk); for (let value = parser.readMessage(); value !== null; value = parser.readMessage()) transport.onmessage?.(value); });
  const host = startStdioHost({ game, workBudget: budget, capabilities: [retainedCapability] }, input, output);
  const client = new Client({ name: 'retention-consumer-fixture', version: '1' }, { capabilities: {}, versionNegotiation: { mode: modern ? { pin: '2026-07-28' } : 'legacy' } });
  try {
    await client.connect(transport);
    for (const selector of [historyQuery.selector, { kind: 'submissionKey' as const,
      submissionKey: { writeContextId: 'retired-context', requestId: 'retired-request' } }]) {
      const query = { selector };
      const result = await client.callTool({ name: retainedCapability.toolName, arguments: query });
      assert.notEqual(result.isError, true); assert.deepEqual(result.structuredContent, retainedMissing(query));
      requireContract(retainedCapability.outputId, result.structuredContent);
      assert.deepEqual(JSON.parse((result.content[0] as { text: string }).text), result.structuredContent);
    }
    for (const [query, make] of [
      [{ selector: historyQuery.selector }, (query: OperationQueryV3) => ({ ...retainedMissing(query), selector: { kind: 'operationId', operationId: 'other-id' } })],
      [{ selector: historyQuery.selector }, (query: OperationQueryV3) => activeLookup({ ...query, source: 'history' })],
      [{ selector: { kind: 'submissionKey' as const, submissionKey: { writeContextId: 'original-context', requestId: 'original-request' } } },
        (query: OperationQueryV3) => {
          assert.equal(query.selector.kind, 'submissionKey');
          Object.assign(query.selector.submissionKey, { requestId: 'different-request' });
          return retainedMissing(query);
        }],
      [{ selector: historyQuery.selector }, (query: OperationQueryV3) => {
        Object.assign(query, { source: 'history' });
        return activeLookup(query);
      }],
      [{ selector: historyQuery.selector }, (query: OperationQueryV3) => ({ ...retainedMissing(query), result: { kind: 'live', instanceId: connection.instanceId, lookup: { kind: 'expired' } } })],
      [historyQuery, (query: OperationQueryV3) => {
        const value = activeLookup(query); if (value.result.kind !== 'history' || value.result.lookup.kind !== 'found') throw new Error('History fixture');
        return { ...value, result: { ...value.result, lookup: { kind: 'found', record: { ...value.result.lookup.record, operationId: 'other-id' } } } };
      }],
    ] as const) {
      next = make;
      const result = await client.callTool({ name: retainedCapability.toolName, arguments: query });
      const error = (result.structuredContent as { error: Record<string, unknown> }).error;
      assert.equal(result.isError, true); assert.match(String(error.code), /^INVALID_(GAME|HISTORY)_RESULT$/);
      assert.deepEqual(error.selector, query.selector); assert.equal(error.source, 'source' in query ? query.source : 'live');
      assert.equal(error.operationId, query.selector.kind === 'operationId' ? query.selector.operationId : undefined);
      assert.equal(Object.hasOwn(error, 'mayHaveApplied'), false);
    }
    assert(requests.every(revision => revision === retainedCapability.schemaRevision));
  } finally { await client.close(); await host.close(); assert.equal(budget.active, 0); }
});
