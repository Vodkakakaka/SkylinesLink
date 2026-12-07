import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawn, ChildProcess } from 'node:child_process';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { PassThrough } from 'node:stream';
import { setImmediate as immediate } from 'node:timers/promises';
import { ReadBuffer, serializeMessage, type Transport } from '@modelcontextprotocol/server';
import { Client } from '@modelcontextprotocol/client';
import { capabilities, requireContract, schemaById, schemaIds, validateContract, type NativeHistoryCapture, type NativeHistoryRequest, type NativeOperationHistoryCaptureV13,
  type AutosaveHistoryRecord, type OperationLookupV18, type OperationLookupV23, type OperationQueryV3, type SaveHistoryRecord,
  type FixedUpgradeRecord, type NativeOperationHistoryCaptureV17, type NativeOperationHistoryCaptureV18,
  type OperationLookupV24, type RoadZoningRecord, type NativeOperationHistoryCaptureV22 } from '../../contracts/ts/index.ts';
import { NativeHistoryReader, type OperationHistoryReader } from '../../src/host/src/game-client/history-reader.ts';
import { DiscoveredGameClient, type LiveGameConnection } from '../../src/host/src/game-client/discovered-game-client.ts';
import { GameClientError } from '../../src/host/src/game-client/game-client.ts';
import type { PipeConnection } from '../../src/host/src/game-client/named-pipe-client.ts';
import { historyAge, offlineLookup, requireCapture, requireOperationCapture, requireOperationLookup,
  type OperationCapture, type OperationHistoryRequest, type OperationLookupRevision } from '../../src/host/src/game-client/history-result.ts';
import { WorkBudget } from '../../src/host/src/mcp/server.ts';
import { startStdioHost } from '../../src/host/src/mcp/transports/stdio.ts';
import { parseHostOptions } from '../../src/host/src/composition/options.ts';
import { historyCapture, historyCaptureV2, historyRequestV2, historyCaptureV3, historyRequestV3, historyQuery, activeLookup, operationCapture } from './history-values.ts';

const signal = () => new AbortController().signal;
const code = (expected: string) => (error: unknown) => error instanceof GameClientError && error.code === expected;
const selection = { environment: 'fixture', profile: 'reader', coreManifestSha256: 'a'.repeat(64), userProfile: resolve('.') };
const connection: PipeConnection = { environmentId: 'fixture', profileId: 'reader', profileInstanceId: 'a'.repeat(32), authorityEpoch: 2, grantEpoch: 3,
  instanceId: 'live-instance', coreManifestSha256: 'a'.repeat(64), productVersion: '0.1.0-dev.0', contractVersion: '2',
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
class FakeReader implements OperationHistoryReader {
  requests: OperationHistoryRequest[] = [];
  deadlines: number[] = [];
  next: (request: OperationHistoryRequest, waiting: AbortSignal) => Promise<NativeOperationHistoryCaptureV13> = async () => structuredClone(operationCapture);
  async readOperation(request: OperationHistoryRequest, waiting: AbortSignal, deadline: number, revision: OperationLookupRevision = '20'): Promise<OperationCapture> {
    this.requests.push(structuredClone(request)); this.deadlines.push(deadline);
    const capture = await this.next(request, waiting);
    if (revision === '33' || revision === '32' || revision === '31') {
      const published = { ...capture, roadBuildRecord: null, buildingBuildRecord: null,
        fixedUpgradeRecord: null, roadZoningRecord: null, buildingServicePolicyRecord: null,
        buildingServiceDistrictRecord: null, transportLineFareRecord: null, transportVehicleSelectionRecord: null };
      if (revision === '33') return { ...published, formatVersion: 29, transportLineServiceRecord: null, transportLineVehicleCountRecord: null };
      return revision === '32'
        ? { ...published, formatVersion: 28, transportLineServiceRecord: null }
        : { ...published, formatVersion: 27 };
    }
    if (revision === '30') return { ...capture, formatVersion: 26 as const, roadBuildRecord: null, buildingBuildRecord: null,
      fixedUpgradeRecord: null, roadZoningRecord: null, buildingServicePolicyRecord: null,
      buildingServiceDistrictRecord: null, transportLineFareRecord: null };
    if (revision === '29') return { ...capture, formatVersion: 25 as const, roadBuildRecord: null, buildingBuildRecord: null,
      fixedUpgradeRecord: null, roadZoningRecord: null, buildingServicePolicyRecord: null, buildingServiceDistrictRecord: null };
    if (revision === '28') return { ...capture, formatVersion: 24 as const, roadBuildRecord: null, buildingBuildRecord: null,
      fixedUpgradeRecord: null, roadZoningRecord: null, buildingServicePolicyRecord: null };
    if (revision === '27') return { ...capture, formatVersion: 23 as const, roadBuildRecord: null, buildingBuildRecord: null, fixedUpgradeRecord: null, roadZoningRecord: null };
    if (revision === '26') return { ...capture, formatVersion: 22 as const, roadBuildRecord: null, buildingBuildRecord: null, fixedUpgradeRecord: null, roadZoningRecord: null };
    if (revision === '23') return { ...capture, formatVersion: 19 as const, roadBuildRecord: null, buildingBuildRecord: null };
    if (revision === '24') return { ...capture, formatVersion: 20 as const, roadBuildRecord: null, buildingBuildRecord: null, fixedUpgradeRecord: null };
    if (revision === '25') return { ...capture, formatVersion: 21 as const, roadBuildRecord: null, buildingBuildRecord: null, fixedUpgradeRecord: null, roadZoningRecord: null };
    if (revision === '22') return { ...capture, formatVersion: 18 as const, roadBuildRecord: null, buildingBuildRecord: null };
    return revision === '21' ? { ...capture, formatVersion: 17 as const, roadBuildRecord: null } : capture;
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
    const result = await game.call('operations.get', '20', historyQuery, signal()) as Record<string, unknown>;
    requireContract(schemaIds.OperationLookupV18, result);
    assert.equal((result.result as { kind: string }).kind, 'history');
    assert.deepEqual(counts(), { discoveries: 0, connections: 0 });
    assert.equal(reader.requests[0]?.expectedAuthorityEpoch, null);
    assert.deepEqual(game.subject, { environmentId: 'fixture', profileId: 'reader', authorityEpoch: 2, grantEpoch: 3, profileInstanceId: connection.profileInstanceId });
    reader.next = async () => ({ ...operationCapture, authorizationRecordRevision: 99, record: null });
    const missing = await game.call('operations.get', '20', historyQuery, signal()) as { result: { lookup: unknown; source: unknown } };
    assert.deepEqual(missing.result.lookup, { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' });
    assert.equal(reader.requests[1]?.expectedAuthorityEpoch, 2); assert.equal(reader.requests[1]?.expectedGrantEpoch, 3);
    reader.next = async () => ({ ...operationCapture, profileInstanceId: 'b'.repeat(32) });
    await assert.rejects(game.call('operations.get', '20', historyQuery, signal()), code('INVALID_HISTORY_RESULT'));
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
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
    record: null, saveRecord: save } satisfies NativeOperationHistoryCaptureV13;
  const { game, reader, live } = setup();
  try {
    reader.next = async () => capture;
    const historical = await game.call('operations.get', '20', { selector, source: 'history' }, signal()) as OperationLookupV18;
    assert.equal(historical.result.kind, 'history');
    assert.deepEqual(historical.result.lookup, { kind: 'saveFound', record: save });
    reader.next = async () => ({ ...capture, saveRecord: { ...save, submissionKey: { ...save.submissionKey, requestId: 'another' } } });
    await assert.rejects(game.call('operations.get', '20', { selector, source: 'history' }, signal()), code('INVALID_HISTORY_RESULT'));
    const failedReceipt = { ...save.receipt, completionEventSuccess: false, artifact: null };
    const failure = { selector, result: { kind: 'live', instanceId: connection.instanceId, lookup: {
      kind: 'saveFound', operationId: save.operationId, originInstanceId: connection.instanceId,
      state: 'failed', durability: 'durable', mayHaveApplied: true, target: save.target, receipt: failedReceipt,
    } } } satisfies OperationLookupV18;
    live.result = () => failure;
    assert.deepEqual(await game.call('operations.get', '20', { selector }, signal()), failure);
    live.result = () => ({ ...failure, result: { ...failure.result, lookup: { ...failure.result.lookup, state: 'succeeded' } } });
    await assert.rejects(game.call('operations.get', '20', { selector }, signal()), code('INVALID_GAME_RESULT'));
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
  const response = { selector, result: { kind: 'live', instanceId: connection.instanceId, lookup } } satisfies OperationLookupV18;
  try {
    live.result = () => response;
    assert.deepEqual(await game.call('operations.get', '20', { selector }, signal()), response);
    for (const invalid of [{ ...lookup, state: 'succeeded' }, { ...lookup, state: 'failed', mayHaveApplied: false }]) {
      live.result = () => ({ ...response, result: { ...response.result, lookup: invalid } });
      await assert.rejects(game.call('operations.get', '20', { selector }, signal()), code('INVALID_GAME_RESULT'));
    }
    await live.close();
    const record = {
      terminalSequence: 5, operationId: lookup.operationId, submissionKey: selector.submissionKey,
      sourceContext: { instanceId: lookup.originInstanceId, generation: '4', gameState: 'ready', cityId: 'city-a' },
      target: lookup.target, receipt: lookup.receipt, nativeHost: { processId: 101, creationTime: '123456' },
    } as const;
    const processObservation = { state: 'exited', exitCode: 23 } as const;
    const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
      record: null, gameExitRecord: record, processObservation } satisfies NativeOperationHistoryCaptureV13;
    const query = { selector, source: 'history' } as const;
    reader.next = async () => capture;
    const history = await game.call('operations.get', '20', query, signal()) as OperationLookupV18;
    assert.equal(history.result.kind, 'history');
    assert.equal(history.result.access, 'offlineLease');
    assert.deepEqual(history.result.lookup, { kind: 'gameExitFound', record, processObservation });
    assert.equal(reader.requests.at(-1)?.expectedProfileInstanceId, connection.profileInstanceId);
    assert.deepEqual(counts(), { discoveries: 1, connections: 1 });
    for (const invalid of [{ ...record, nativeHost: null }, { ...record, submissionKey: { ...record.submissionKey, requestId: 'unrelated' } }]) {
      reader.next = async () => ({ ...capture, gameExitRecord: invalid });
      await assert.rejects(game.call('operations.get', '20', query, signal()), code('INVALID_HISTORY_RESULT'));
    }
    reader.next = async () => ({ ...capture, processObservation: { state: 'gone', exitCode: 23 } });
    await assert.rejects(game.call('operations.get', '20', query, signal()), code('INVALID_HISTORY_RESULT'));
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
      reader.next = async () => ({ ...operationCapture, selector, source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
        record: null, gameExitRecord: candidate, processObservation: gone });
      const value = await game.call('operations.get', '20', query, signal()) as OperationLookupV18;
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
  const capture = { ...operationCapture, selector, source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
    record: null, autosaveRecord: settings } satisfies NativeOperationHistoryCaptureV13;
  const { game, reader, live } = setup();
  try {
    reader.next = async () => capture;
    const history = await game.call('operations.get', '20', { selector, source: 'history' }, signal()) as OperationLookupV18;
    assert.deepEqual(history.result.lookup, { kind: 'autosaveFound', record: settings });
    reader.next = async () => ({ ...capture, autosaveRecord: { ...settings, receipt: { ...settings.receipt, applied: expected } } });
    await assert.rejects(game.call('operations.get', '20', { selector, source: 'history' }, signal()), code('INVALID_HISTORY_RESULT'));
    const liveResult = { selector, result: { kind: 'live', instanceId: connection.instanceId, lookup: {
      kind: 'autosaveFound', operationId: settings.operationId, originInstanceId: connection.instanceId,
      state: 'unknown', durability: 'durable', mayHaveApplied: true, target: settings.target,
      receipt: { ...settings.receipt, reasonCode: 'SETTINGS_PERSISTENCE_UNCONFIRMED', persisted: expected },
    } } } satisfies OperationLookupV18;
    live.result = () => liveResult;
    assert.deepEqual(await game.call('operations.get', '20', { selector }, signal()), liveResult);
    live.result = () => ({ ...liveResult, result: { ...liveResult.result, lookup: { ...liveResult.result.lookup, state: 'succeeded' } } });
    await assert.rejects(game.call('operations.get', '20', { selector }, signal()), code('INVALID_GAME_RESULT'));
  } finally { await game.close(); }
});

test('缺省source仅live；实时失败当次不回退，真实关闭后的下一次显式history可只读', async () => {
  const { game, reader, live, counts } = setup();
  try {
    await game.call('operations.get', '20', { selector: historyQuery.selector }, signal());
    assert.equal(reader.requests.length, 0);
    live.failure = new GameClientError('UNAUTHORIZED', 'fixture');
    await assert.rejects(game.call('operations.get', '20', historyQuery, signal()), code('UNAUTHORIZED'));
    assert.equal(reader.requests.length, 0);
    live.failure = undefined; await live.close();
    await game.call('operations.get', '20', historyQuery, signal());
    assert.equal(reader.requests.length, 1);
    reader.next = async () => { throw new GameClientError('HISTORY_AUTHORITY_BUSY', 'fixture'); };
    await assert.rejects(game.call('operations.get', '20', historyQuery, signal()), code('GAME_DISCONNECTED'));
    assert.deepEqual(counts(), { discoveries: 1, connections: 1 });
  } finally { await game.close(); }
});

test('操作查询固定受理时的selector和来源，跨发现与历史回读保持原身份', async () => {
  const active = setup();
  const selected = { kind: 'submissionKey' as const, submissionKey: { writeContextId: 'write-context', requestId: 'first' } };
  try {
    const original = structuredClone(selected);
    const pending = active.game.call('operations.get', '20', { selector: selected }, signal());
    selected.submissionKey.requestId = 'different';
    const result = await pending as OperationLookupV18;
    assert.deepEqual(result.selector, original);
    assert.deepEqual(active.live.calls[0], { selector: original });
    active.live.result = forwarded => {
      assert.equal(forwarded.selector.kind, 'submissionKey');
      Object.assign(forwarded.selector.submissionKey, { requestId: 'changed-by-live-adapter' });
      return activeLookup(forwarded);
    };
    await assert.rejects(active.game.call('operations.get', '20', { selector: original }, signal()), code('INVALID_GAME_RESULT'));
  } finally { await active.game.close(); }

  const historical = setup();
  const args = { ...structuredClone(historyQuery) };
  try {
    const pending = historical.game.call('operations.get', '20', args, signal());
    args.selector = { kind: 'operationId', operationId: 'different' };
    args.source = 'live';
    const result = await pending as OperationLookupV18;
    assert.deepEqual(result.selector, historyQuery.selector);
    assert.equal(result.result.kind, 'history');
    assert.deepEqual(historical.reader.requests[0]?.query.selector, historyQuery.selector);
    historical.reader.next = async request => {
      Object.assign(request.query.selector, { operationId: 'changed-by-history-reader' });
      return { ...operationCapture, record: { ...operationCapture.record!, operationId: 'changed-by-history-reader' } };
    };
    await assert.rejects(historical.game.call('operations.get', '20', historyQuery, signal()), code('INVALID_HISTORY_RESULT'));
  } finally { await historical.game.close(); }
});


test('并发首次历史与同主体认证都以完整身份核对，复用已固定主体', async () => {
  const reader = new FakeReader(); let capture!: (value: NativeOperationHistoryCaptureV13) => void, authenticate!: (game: LiveGameConnection) => void;
  reader.next = () => new Promise(resolve => { capture = resolve; });
  const live = new FakeLive(connection);
  const game = new DiscoveredGameClient(selection, { historyReader: reader, discover: async () => live.connection,
    connect: () => new Promise(resolve => { authenticate = resolve; }) });
  try {
    const historical = game.call('operations.get', '20', historyQuery, signal());
    const realtime = game.call('operations.get', '20', { selector: historyQuery.selector }, signal());
    await immediate(); capture(structuredClone(operationCapture)); await historical;
    const bound = game.subject;
    assert.equal(bound?.profileInstanceId, connection.profileInstanceId);
    authenticate(live); await realtime;
    assert.equal(game.subject, bound);
    assert.equal(game.subject?.profileInstanceId, connection.profileInstanceId);
    assert.equal(game.subject?.authorityEpoch, operationCapture.authorityEpoch);
    assert.equal(game.subject?.grantEpoch, operationCapture.grantEpoch);
    assert.deepEqual(live.revisions, ['20']);
  } finally { await game.close(); }
});

test('只有明确authority busy可一次live；失败发现不因历史请求重置', async () => {
  const reader = new FakeReader(); reader.next = async () => { throw new GameClientError('HISTORY_UNAVAILABLE', 'fixture'); };
  const first = setup(reader);
  try {
    await assert.rejects(first.game.call('operations.get', '20', historyQuery, signal()), code('HISTORY_UNAVAILABLE'));
    assert.equal(first.counts().discoveries, 0);
    reader.next = async () => { throw new GameClientError('HISTORY_AUTHORITY_BUSY', 'fixture'); };
    await first.game.call('operations.get', '20', historyQuery, signal());
    assert.deepEqual(first.counts(), { discoveries: 1, connections: 1 });
  } finally { await first.game.close(); }
  let discoveries = 0;
  const failed = new DiscoveredGameClient(selection, { historyReader: reader, discover: async () => { discoveries++; throw new GameClientError('GAME_UNAVAILABLE', 'fixture'); } });
  try {
    await assert.rejects(failed.call('system.context', '1', {}, signal()), code('GAME_UNAVAILABLE'));
    await assert.rejects(failed.call('operations.get', '20', historyQuery, signal()), code('GAME_UNAVAILABLE'));
    assert.equal(discoveries, 1);
  } finally { await failed.close(); }
});

test('并发首次Native/live捕获CAS拒另一主体，不把同名profile升级', async () => {
  const reader = new FakeReader(); let complete!: (value: NativeOperationHistoryCaptureV13) => void;
  reader.next = () => new Promise(resolve => { complete = resolve; });
  const { game } = setup(reader, { ...connection, profileInstanceId: 'c'.repeat(32) });
  try {
    const history = game.call('operations.get', '20', historyQuery, signal());
    const rejected = assert.rejects(history, code('SUBJECT_CHANGED'));
    await game.call('operations.get', '20', { selector: historyQuery.selector }, signal());
    complete(structuredClone(operationCapture)); await rejected;
    assert.equal(game.subject?.profileInstanceId, 'c'.repeat(32));
  } finally { await game.close(); }
});

test('Native先完成的并发CAS同样拒迟到live主体，并关闭未采用连接', async () => {
  const reader = new FakeReader(); let capture!: (value: NativeOperationHistoryCaptureV13) => void, authenticate!: (game: LiveGameConnection) => void;
  reader.next = () => new Promise(resolve => { capture = resolve; });
  const live = new FakeLive({ ...connection, authorityEpoch: 3 });
  const game = new DiscoveredGameClient(selection, { historyReader: reader, discover: async () => live.connection,
    connect: () => new Promise(resolve => { authenticate = resolve; }) });
  try {
    const historical = game.call('operations.get', '20', historyQuery, signal());
    const realtime = assert.rejects(game.call('operations.get', '20', { selector: historyQuery.selector }, signal()), code('SUBJECT_CHANGED'));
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
    await game.call('operations.get', '20', historyQuery, signal());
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
  const pending = game.call('operations.get', '20', historyQuery, signal()).finally(() => { settled = true; });
  const rejected = assert.rejects(pending, code('HISTORY_TIMEOUT'));
  try {
    await immediate(); t.mock.timers.tick(5001); await immediate();
    assert.equal(settled, false, 'timeout is not shared authentication completion');
    assert.equal(connectingSignal?.aborted, false); assert.equal(live.calls.length, 0);
    authenticate(live); await rejected;
    assert.equal(live.calls.length, 0); assert.equal(reader.deadlines.length, 1);
  } finally { authenticate?.(live); await game.close(); await Promise.allSettled([pending]); }
});

for (const failedOwner of ['live', 'history']) {
  test(`真实关闭等待活动与历史owner，保留 ${failedOwner} 清理失败`, async () => {
    const reader = new FakeReader();
    const { game, live } = setup(reader);
    const slow = Promise.withResolvers<void>();
    const failure = new Error(failedOwner + ' cleanup fixture');
    live.close = async () => { if (failedOwner === 'live') throw failure; await slow.promise; };
    reader.close = async () => { if (failedOwner === 'history') throw failure; await slow.promise; };
    await game.call('operations.get', '20', { ...historyQuery, source: 'live' }, signal());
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
  const pending = assert.rejects(game.call('operations.get', '20', { ...historyQuery, source: 'live' }, signal()), code('CANCELLED'));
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
  try { await assert.rejects(game.call('operations.get', '20', historyQuery, signal()), code('HISTORY_READER_UNAVAILABLE')); assert.equal(discoveries, 0); }
  finally { await game.close(); }
  const args = ['--profile', 'reader', '--environment', 'fixture', '--core-manifest-sha256', 'a'.repeat(64), '--stdio-relay', 'a'.repeat(32)];
  assert.equal(parseHostOptions(args).historyReader, undefined);
  assert.throws(() => parseHostOptions([...args, '--history-reader', 'PATH-program']));
});

test('有限capture保current=false、canonical generation及selector关联；age仅墙钟差', () => {
  const record = historyCapture.record!;
  const unknownCity: NativeHistoryCapture = { ...historyCapture, record: { ...record,
    sourceContext: { ...record.sourceContext, gameState: 'ready', cityId: null },
    load: { ...record.load, observationContext: { ...record.load.observationContext!, cityId: null } } } };
  assert.equal(requireCapture(unknownCity, selection, historyQuery.selector), unknownCity);
  for (const mutate of [
    (v: any) => { v.record.operationId = 'wrong'; },
    (v: any) => { v.record.load.isObservationCurrent = true; },
    (v: any) => { v.record.sourceContext.generation = '01'; },
    (v: any) => { v.record.sourceContext.cityId = 'unexpected-menu-city'; },
    (v: any) => { v.record.load.observationContext.gameState = 'loading'; },
    (v: any) => { v.record.load.observationContext.generation = '9223372036854775808'; },
    (v: any) => { v.record.terminalSequence = v.source.throughSequence + 1; },
    (v: any) => { v.record.originInstanceId = 'wrong'; },
    (v: any) => { v.source.environmentId = 'other'; },
  ]) {
    const value = structuredClone(historyCapture); mutate(value);
    assert.throws(() => requireCapture(value, selection, historyQuery.selector), code('INVALID_HISTORY_RESULT'));
  }
  assert.equal(historyAge(100, 99), null); assert.equal(historyAge(100, 200), 100); assert.equal(historyAge(1, Number.MAX_VALUE), null);
});

const request: NativeHistoryRequest = { formatVersion: 1, environmentId: 'fixture', profileId: 'reader', expectedAuthorityEpoch: null,
  expectedGrantEpoch: null, selector: historyQuery.selector };
function native(mode: string, version: 1 | 2 | 3 = 1) {
  let child: ChildProcess | undefined, closed = false;
  const reader = new NativeHistoryReader(resolve('fixture-reader.exe'), (_path, args, options) => {
    assert.deepEqual(args, [version === 1 ? '--read-history' : version === 2 ? '--read-history-v2' : '--read-history-v3']); assert.deepEqual(options.stdio, ['overlapped', 'overlapped', 'ignore']);
    assert.equal(options.shell, false); assert.equal(options.windowsHide, true);
    child = spawn(process.execPath, [fileURLToPath(new URL('./history-reader-fixture.mjs', import.meta.url)), mode], options);
    child.once('close', () => { closed = true; }); return child;
  });
  return { reader, isClosed: () => closed, getChild: () => child };
}

test('真实短命协议进程仅完整JSON+exit0+close成功，未知/超额/坏UTF8拒绝', { timeout: 10000 }, async () => {
  for (const [mode, expected] of [['normal', undefined], ['busy', 'HISTORY_AUTHORITY_BUSY'], ['unknown', 'HISTORY_READER_UNAVAILABLE'],
    ['invalid', 'INVALID_HISTORY_RESPONSE'], ['utf8', 'INVALID_HISTORY_RESPONSE'], ['large', 'BUDGET_EXCEEDED'], ['nonzero', 'HISTORY_IO_UNAVAILABLE']] as const) {
    const { reader, isClosed } = native(mode);
    try {
      const result = reader.read(request, signal(), performance.now() + 2000);
      if (expected) await assert.rejects(result, code(expected)); else assert.deepEqual(await result, historyCapture);
      assert.equal(isClosed(), true); assert.deepEqual(reader.usage, { readers: 0, reservedPayloadBytes: 0 });
    } finally { await reader.close(); }
  }
});

test('Native2使用显式命令和typed契约，关联本次发送快照而非等待期间改过的原对象', { timeout: 6000 }, async () => {
  const { reader, isClosed } = native('normal', 2);
  const mutable = structuredClone(historyRequestV2);
  try {
    const pending = reader.readV2(mutable, signal(), performance.now() + 2000);
    Object.assign(mutable, { query: { kind: 'task', taskId: 'changed-after-send' } });
    assert.deepEqual(await pending, historyCaptureV2);
    assert.equal(isClosed(), true); assert.deepEqual(reader.usage, { readers: 0, reservedPayloadBytes: 0 });
  } finally { await reader.close(); }
  for (const [mode, expected] of [['wrong-version', 'INVALID_HISTORY_RESPONSE'], ['large', 'BUDGET_EXCEEDED'], ['busy', 'HISTORY_AUTHORITY_BUSY']] as const) {
    const fixture = native(mode, 2);
    try {
      await assert.rejects(fixture.reader.readV2(historyRequestV2, signal(), performance.now() + 2000), code(expected));
      assert.equal(fixture.isClosed(), true); assert.equal(fixture.reader.usage.readers, 0);
    } finally { await fixture.reader.close(); }
  }
});

test('完整响应后进程仍活不能成功；单reader到真实关闭后才退额度', { timeout: 5000 }, async () => {
  const { reader, getChild, isClosed } = native('hold'); let settled = false;
  const pending = reader.read(request, signal(), performance.now() + 2000);
  const rejected = assert.rejects(pending, code('CANCELLED')).finally(() => { settled = true; });
  try {
    await new Promise<void>(resolve => getChild()!.stdout!.once('data', () => resolve()));
    await immediate(); assert.equal(settled, false); assert.equal(reader.usage.readers, 1);
    await assert.rejects(reader.read(request, signal(), performance.now() + 1000), code('BUSY'));
    await assert.rejects(reader.readV2(historyRequestV2, signal(), performance.now() + 1000), code('BUSY'));
    const closing = reader.close(); assert.equal(reader.usage.readers, 1);
    await closing; await rejected;
    assert.equal(isClosed(), true); assert.deepEqual(reader.usage, { readers: 0, reservedPayloadBytes: 0 });
  } finally { await reader.close(); }
});

test('Native2与旧read共用一个owner，外部取消和原绝对期限都等实际进程关闭', { timeout: 5000 }, async () => {
  const { reader, getChild, isClosed } = native('hold', 2);
  const controller = new AbortController(); let settled = false;
  const pending = reader.readV2(historyRequestV2, controller.signal, performance.now() + 2000);
  const rejected = assert.rejects(pending, code('CANCELLED')).finally(() => { settled = true; });
  try {
    await new Promise<void>(resolve => getChild()!.stdout!.once('data', () => resolve()));
    await immediate(); assert.equal(settled, false);
    assert.deepEqual(reader.usage, { readers: 1, reservedPayloadBytes: 4096 + 32768 });
    await assert.rejects(reader.read(request, signal(), performance.now() + 1000), code('BUSY'));
    controller.abort(); await rejected;
    assert.equal(isClosed(), true); assert.deepEqual(reader.usage, { readers: 0, reservedPayloadBytes: 0 });
    await reader.close();
    await assert.rejects(reader.read(request, signal(), performance.now() + 1000), code('CANCELLED'));
  } finally { controller.abort(); await Promise.allSettled([pending, reader.close()]); }
  const deadline = native('hold', 2);
  try {
    await assert.rejects(deadline.reader.readV2(historyRequestV2, signal(), performance.now() + 300), code('HISTORY_TIMEOUT'));
    assert.equal(deadline.isClosed(), true); assert.deepEqual(deadline.reader.usage, { readers: 0, reservedPayloadBytes: 0 });
  } finally { await deadline.reader.close(); }
});

test('Native3显式48KiB档保原发送快照，旧协议仍32KiB，完整8项可超过32KiB', { timeout: 10000 }, async () => {
  const normal = native('normal', 3), mutable = structuredClone(historyRequestV3);
  try {
    const pending = normal.reader.readV3(mutable, signal(), performance.now() + 2000);
    Object.assign(mutable, { query: { kind: 'task', taskId: 'changed-after-send' } });
    assert.deepEqual(await pending, historyCaptureV3);
    assert.equal(normal.isClosed(), true); assert.deepEqual(normal.reader.usage, { readers: 0, reservedPayloadBytes: 0 });
  } finally { await normal.reader.close(); }
  const expanded = native('eight-large', 3);
  try {
    const value = await expanded.reader.readV3(historyRequestV3, signal(), performance.now() + 2000);
    assert.equal(value.result.kind === 'tasks' && value.result.tasks.length, 8);
    assert.equal(value.source.producerInstanceId, '\u{1F680}'.repeat(128));
    assert.equal(expanded.isClosed(), true);
  } finally { await expanded.reader.close(); }
  for (const [mode, expected] of [['wrong-version', 'INVALID_HISTORY_RESPONSE'], ['large', 'BUDGET_EXCEEDED'], ['busy', 'HISTORY_AUTHORITY_BUSY']] as const) {
    const fixture = native(mode, 3);
    try { await assert.rejects(fixture.reader.readV3(historyRequestV3, signal(), performance.now() + 2000), code(expected));
      assert.equal(fixture.isClosed(), true); assert.deepEqual(fixture.reader.usage, { readers: 0, reservedPayloadBytes: 0 });
    } finally { await fixture.reader.close(); }
  }
});

test('Native3与两旧版本共用实际owner，取消/截止仍等child和两个stdio关闭', { timeout: 6000 }, async () => {
  const fixture = native('hold', 3), controller = new AbortController(); let settled = false;
  const pending = fixture.reader.readV3(historyRequestV3, controller.signal, performance.now() + 2000);
  const rejected = assert.rejects(pending, code('CANCELLED')).finally(() => { settled = true; });
  try {
    await new Promise<void>(resolveData => fixture.getChild()!.stdout!.once('data', () => resolveData()));
    await immediate(); assert.equal(settled, false);
    assert.deepEqual(fixture.reader.usage, { readers: 1, reservedPayloadBytes: 4096 + 49152 });
    await assert.rejects(fixture.reader.read(request, signal(), performance.now() + 1000), code('BUSY'));
    await assert.rejects(fixture.reader.readV2(historyRequestV2, signal(), performance.now() + 1000), code('BUSY'));
    controller.abort(); await rejected; assert.equal(fixture.isClosed(), true);
    assert.deepEqual(fixture.reader.usage, { readers: 0, reservedPayloadBytes: 0 });
  } finally { controller.abort(); await Promise.allSettled([pending, fixture.reader.close()]); }
  const timeout = native('hold', 3);
  try {
    await assert.rejects(timeout.reader.readV3(historyRequestV3, signal(), performance.now() + 300), code('HISTORY_TIMEOUT'));
    assert.equal(timeout.isClosed(), true); assert.equal(timeout.reader.usage.readers, 0);
  } finally { await timeout.reader.close(); }
});

for (const version of [1, 2, 3] as const) test(`Native${version} child close先于stdio close仍持reader，两个流独立关闭才完成`, { timeout: 3000 }, async () => {
  const input = new PassThrough({ autoDestroy: false }), output = new PassThrough({ autoDestroy: false });
  const child = new ChildProcess();
  Object.defineProperties(child, { stdin: { value: input }, stdout: { value: output } });
  const reader = new NativeHistoryReader(resolve('fixture-reader.exe'), () => child);
  let settled = false;
  const pending = (version === 1 ? reader.read(request, signal(), performance.now() + 2000)
    : version === 2 ? reader.readV2(historyRequestV2, signal(), performance.now() + 2000)
    : reader.readV3(historyRequestV3, signal(), performance.now() + 2000)).finally(() => { settled = true; });
  const expected = version === 1 ? historyCapture : version === 2 ? historyCaptureV2 : historyCaptureV3;
  try {
    input.resume(); output.end(JSON.stringify(expected));
    await immediate(); child.emit('close', 0, null); await immediate();
    assert.equal(settled, false, 'process close and completed stdin write do not prove stdio close');
    assert.equal(reader.usage.readers, 1);
    input.destroy(); await immediate(); assert.equal(settled, false, 'stdout must independently close');
    output.destroy(); assert.deepEqual(await pending, expected);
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
  assert.equal(requireOperationLookup({ selector }, response, {}, '22'), response);
  const invalid = { ...lookup, state: 'failed', mayHaveApplied: false,
    receipt: { ...lookup.receipt, submissionKnowledge: 'notSubmitted' } };
  assert.throws(() => requireOperationLookup({ selector }, { ...response, result: { ...response.result, lookup: invalid } }, {}, '22'),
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
    { ...response, result: { ...response.result, lookup } }, {}, '23');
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
  const capture = { ...operationCapture, formatVersion: 18, selector, source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
    record: null, roadBuildRecord: null, buildingBuildRecord: record };
  const value = offlineLookup(requireOperationCapture(capture, request, '22'), 200);
  assert.equal(value.result.kind, 'history');
  assert.deepEqual(value.result.lookup, { kind: 'buildingBuildFound', record });
  const live = { selector, result: { kind: 'live', instanceId: scope.instanceId, lookup: {
    kind: 'buildingBuildFound', operationId: record.operationId, originInstanceId: scope.instanceId,
    state: 'unknown', durability: 'durable', mayHaveApplied: true, target: record.target,
    sourceContext: record.sourceContext, receipt: record.receipt,
  } } };
  assert.equal(requireOperationLookup({ selector }, live, {}, '22'), live);
  assert.throws(() => requireOperationCapture({ ...capture, buildingBuildRecord: { ...record,
    submissionKey: { ...record.submissionKey, requestId: 'another' } } }, request, '22'), code('INVALID_HISTORY_RESULT'));
  for (const receipt of [{ ...record.receipt, charge: 741 }, { ...record.receipt, notificationQueued: true }]) {
    assert.throws(() => requireOperationLookup({ selector },
      { ...live, result: { ...live.result, lookup: { ...live.result.lookup, receipt } } }, {}, '22'), code('INVALID_GAME_RESULT'));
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

function retainedMissing(query: OperationQueryV3): OperationLookupV18 {
  return { selector: query.selector, result: { kind: 'live', instanceId: connection.instanceId,
    lookup: { kind: 'unavailable', reason: 'RETENTION_NOT_COVERED' } } };
}

test('查询直接读取新未覆盖原因，保原revision与选择器；不可变旧schema不扩展枚举', async () => {
  const { game, live, reader, counts } = setup();
  live.result = retainedMissing;
  try {
    for (const selector of [historyQuery.selector, { kind: 'submissionKey' as const,
      submissionKey: { writeContextId: 'ctx-retired', requestId: 'req-retired' } }]) {
      const query = { selector };
      assert.deepEqual(await game.call('operations.get', '20', query, signal()), retainedMissing(query));
      assert.equal(validateContract(schemaIds.OperationLookupV3, retainedMissing(query)).valid, false);
      requireOperationLookup(query, retainedMissing(query));
    }
    assert.deepEqual(live.revisions, ['20', '20']);
    assert.equal(reader.requests.length, 0); assert.deepEqual(counts(), { discoveries: 1, connections: 1 });
    const invalid = retainedMissing({ selector: historyQuery.selector });
    assert.throws(() => requireOperationLookup({ selector: historyQuery.selector }, { ...invalid,
      result: { ...invalid.result, instanceId: 'other-instance' } }, { instanceId: connection.instanceId }), code('INVALID_GAME_RESULT'));
  } finally { await game.close(); }
});

test('查询使用统一Native历史读取、固定主体和唯一definite-busy活来源，不因读取失败改源', async () => {
  const { game, reader, live, counts } = setup();
  try {
    const historical = await game.call('operations.get', '20', historyQuery, signal());
    requireContract(schemaIds.OperationLookupV18, historical);
    assert.deepEqual(counts(), { discoveries: 0, connections: 0 });
    assert.equal(reader.requests[0]?.formatVersion, 3);
    assert.deepEqual(reader.requests[0]?.query.selector, historyQuery.selector);
    reader.next = async () => { throw new GameClientError('SUBJECT_CHANGED', 'fixture'); };
    await assert.rejects(game.call('operations.get', '20', historyQuery, signal()), code('SUBJECT_CHANGED'));
    reader.next = async () => { throw new GameClientError('HISTORY_AUTHORITY_BUSY', 'fixture'); };
    requireContract(schemaIds.OperationLookupV18, await game.call('operations.get', '20', historyQuery, signal()));
    assert.deepEqual(live.revisions, ['20']); assert.deepEqual(counts(), { discoveries: 1, connections: 1 });
    const nativeRequests = reader.requests.length;
    live.failure = new GameClientError('UNAUTHORIZED', 'fixture');
    await assert.rejects(game.call('operations.get', '20', historyQuery, signal()), code('UNAUTHORIZED'));
    assert.equal(reader.requests.length, nativeRequests);
    assert.deepEqual(live.revisions, ['20', '20']);
  } finally { await game.close(); }
});

test('活动查询使用生成绑定，旧修订不静默映射', () => {
  assert.equal(retainedCapability.schemaRevision, '33');
  assert.equal(retainedCapability.inputId, schemaIds.OperationQueryV3);
  assert.equal(retainedCapability.outputId, schemaIds.OperationLookupV32);
  assert.equal(validateContract(schemaIds.WireRequest, { kind: 'request', requestId: 'current-operation',
    capabilityId: 'operations.get', schemaRevision: '33', arguments: historyQuery }).valid, true);
  for (const schemaRevision of ['32', '31', '30', '29', '28', '27', '26', '25', '24', '23', '22', '21', '20', '19', '18', '17', '16', '15', '14', '13', '12', '11', '10', '9', '8', '7', '6', '5', '4', '3']) assert.equal(validateContract(schemaIds.WireRequest,
    { kind: 'request', requestId: 'inactive-operation-revision', capabilityId: 'operations.get', schemaRevision, arguments: historyQuery }).valid, false);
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
  assert.deepEqual(requireOperationLookup(query, response, { access: 'offlineLease' }, '28'), response);
  for (const wrong of [
    { ...record, receipt: { ...record.receipt, observed: false } },
    { ...record, receipt: { ...record.receipt, submissionKnowledge: 'notSubmitted' } },
    { ...record, submissionKey: { ...record.submissionKey, requestId: 'other-request' } },
  ]) assert.throws(() => requireOperationLookup(query,
    { ...response, result: { ...response.result, lookup: { ...response.result.lookup, record: wrong } } },
    { access: 'offlineLease' }, '28'), code('INVALID_HISTORY_RESULT'));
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
  const request: OperationHistoryRequest = { ...historyRequestV3, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, formatVersion: 25, selector,
    source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
    record: null, roadBuildRecord: null, buildingBuildRecord: null, fixedUpgradeRecord: null, roadZoningRecord: null,
    buildingServicePolicyRecord: null, buildingServiceDistrictRecord: record } satisfies NativeOperationHistoryCaptureV22;
  const query = { selector, source: 'history' } as const;
  const offline = offlineLookup(requireOperationCapture(capture, request, '29'), 100);
  assert.deepEqual(offline.result.lookup, { kind: 'buildingServiceDistrictFound', record });
  assert.deepEqual(requireOperationLookup(query, offline, { access: 'offlineLease' }, '29'), offline);
  const live = { selector, result: { kind: 'live', instanceId: record.sourceContext.instanceId,
    lookup: { kind: 'buildingServiceDistrictFound', operationId: record.operationId, originInstanceId: record.sourceContext.instanceId,
      sourceContext: record.sourceContext, target: record.target, receipt: record.receipt, state: 'succeeded',
      mayHaveApplied: true, durability: 'durable' } } };
  assert.deepEqual(requireOperationLookup({ selector }, live, {}, '29'), live);
  for (const receipt of [
    { ...record.receipt, observed: true },
    { ...record.receipt, submissionKnowledge: 'unknown' },
    { ...record.receipt, submissionKnowledge: 'notSubmitted' },
  ]) assert.throws(() => requireOperationCapture({ ...capture, buildingServiceDistrictRecord: { ...record, receipt } }, request, '29'),
    code('INVALID_HISTORY_RESULT'));
  assert.throws(() => requireOperationLookup(query, offline, {}, '28'), code('INVALID_GAME_RESULT'));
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
  const request: OperationHistoryRequest = { ...historyRequestV3, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, formatVersion: 27, selector, source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
    record: null, roadBuildRecord: null, buildingBuildRecord: null, fixedUpgradeRecord: null, roadZoningRecord: null,
    buildingServicePolicyRecord: null, buildingServiceDistrictRecord: null, transportLineFareRecord: null,
    transportVehicleSelectionRecord: record };
  const query = { selector, source: 'history' } as const;
  const offline = offlineLookup(requireOperationCapture(capture, request, '31'), 100);
  assert.deepEqual(offline.result.lookup, { kind: 'transportVehicleSelectionFound', record });
  assert.deepEqual(requireOperationLookup(query, offline, { access: 'offlineLease' }, '31'), offline);
  for (const bad of [
    { ...record, receipt: { ...record.receipt, observed: 'b'.repeat(64) } },
    { ...record, receipt: { ...record.receipt, submissionKnowledge: 'notSubmitted' } },
    { ...record, target: { ...record.target, models: [{ index: 71, version: 1 }, { index: 71, version: 1 }] } },
  ]) assert.throws(() => requireOperationCapture({ ...capture, transportVehicleSelectionRecord: bad }, request, '31'),
    code('INVALID_HISTORY_RESULT'));
  assert.throws(() => requireOperationLookup(query, offline, {}, '30'), code('INVALID_GAME_RESULT'));
});

test('线路时段回执拒绝错配的生效状态和未经提交的变化', () => {
  const record = {
    terminalSequence: 5, operationId: 'line-schedule', submissionKey: { writeContextId: 'scope-a', requestId: 'switch-night' },
    sourceContext: { instanceId: 'instance-a', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { kind: 'schedule', line: { index: 44, version: 3 }, expected: 'day', desired: 'night' },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'TRANSPORT_LINE_SERVICE_APPLIED', observed: 'night' },
  } as const;
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const request: OperationHistoryRequest = { ...historyRequestV3, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, formatVersion: 28, selector, source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
    record: null, roadBuildRecord: null, buildingBuildRecord: null, fixedUpgradeRecord: null, roadZoningRecord: null,
    buildingServicePolicyRecord: null, buildingServiceDistrictRecord: null, transportLineFareRecord: null,
    transportVehicleSelectionRecord: null, transportLineServiceRecord: record };
  const query = { selector, source: 'history' } as const;
  const offline = offlineLookup(requireOperationCapture(capture, request, '32'), 100);
  assert.deepEqual(offline.result.lookup, { kind: 'transportLineServiceFound', record });
  assert.deepEqual(requireOperationLookup(query, offline, { access: 'offlineLease' }, '32'), offline);
  for (const receipt of [
    { ...record.receipt, observed: 'day' },
    { ...record.receipt, submissionKnowledge: 'unknown' },
    { ...record.receipt, submissionKnowledge: 'notSubmitted' },
  ]) assert.throws(() => requireOperationCapture({ ...capture, transportLineServiceRecord: { ...record, receipt } }, request, '32'),
    code('INVALID_HISTORY_RESULT'));
  assert.throws(() => requireOperationLookup(query, offline, {}, '31'), code('INVALID_GAME_RESULT'));
});

test('线路配车回执验证目标数量并拒绝同次选择的其他终态', () => {
  const record = {
    terminalSequence: 5, operationId: 'line-count', submissionKey: { writeContextId: 'scope-a', requestId: 'increase-count' },
    sourceContext: { instanceId: 'instance-a', generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { line: { index: 44, version: 3 }, expectedCount: 1, desiredCount: 2 },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'TRANSPORT_LINE_VEHICLE_COUNT_APPLIED', observed: 2 },
  } as const;
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const request: OperationHistoryRequest = { ...historyRequestV3, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, formatVersion: 29, selector, source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
    record: null, roadBuildRecord: null, buildingBuildRecord: null, fixedUpgradeRecord: null, roadZoningRecord: null,
    buildingServicePolicyRecord: null, buildingServiceDistrictRecord: null, transportLineFareRecord: null,
    transportVehicleSelectionRecord: null, transportLineServiceRecord: null, transportLineVehicleCountRecord: record };
  const offline = offlineLookup(requireOperationCapture(capture, request, '33'), 100);
  assert.deepEqual(offline.result.lookup, { kind: 'transportLineVehicleCountFound', record });
  assert.throws(() => requireOperationLookup({ selector, source: 'history' }, offline, {}, '32'), code('INVALID_GAME_RESULT'));
  for (const receipt of [{ ...record.receipt, observed: 1 }, { ...record.receipt, submissionKnowledge: 'notSubmitted' }])
    assert.throws(() => requireOperationCapture({ ...capture, transportLineVehicleCountRecord: { ...record, receipt } }, request, '33'),
      code('INVALID_HISTORY_RESULT'));
  assert.throws(() => requireOperationCapture({ ...capture, record: operationCapture.record }, request, '33'), code('INVALID_HISTORY_RESULT'));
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
  const request: OperationHistoryRequest = { ...historyRequestV3, query: { kind: 'operation', selector } };
  const capture = { ...operationCapture, formatVersion: 26, selector, source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
    record: null, roadBuildRecord: null, buildingBuildRecord: null, fixedUpgradeRecord: null, roadZoningRecord: null,
    buildingServicePolicyRecord: null, buildingServiceDistrictRecord: null, transportLineFareRecord: record };
  const query = { selector, source: 'history' } as const;
  const offline = offlineLookup(requireOperationCapture(capture, request, '30'), 100);
  assert.deepEqual(offline.result.lookup, { kind: 'transportLineFareFound', record });
  assert.deepEqual(requireOperationLookup(query, offline, { access: 'offlineLease' }, '30'), offline);
  for (const receipt of [{ ...record.receipt, observed: 5 }, { ...record.receipt, submissionKnowledge: 'unknown' },
    { ...record.receipt, submissionKnowledge: 'notSubmitted' }]) {
    assert.throws(() => requireOperationCapture({ ...capture, transportLineFareRecord: { ...record, receipt } }, request, '30'),
      code('INVALID_HISTORY_RESULT'));
  }
  assert.throws(() => requireOperationLookup(query, offline, {}, '29'), code('INVALID_GAME_RESULT'));
});

test('固定升级只在已发布并登记后成功，离线回读核对原建筑和提交键', async () => {
  const fixedUpgrade: FixedUpgradeRecord = {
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
  const capture = { ...operationCapture, formatVersion: 20, selector, source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
    record: null, roadBuildRecord: null, buildingBuildRecord: null, fixedUpgradeRecord: fixedUpgrade } satisfies NativeOperationHistoryCaptureV17;
  const reader = new FakeReader();
  let next = capture;
  reader.readOperation = async () => next;
  const { game, live } = setup(reader);
  try {
    const history = await game.call('operations.get', '24', { selector, source: 'history' }, signal()) as OperationLookupV23;
    assert.deepEqual(history.result.lookup, { kind: 'fixedUpgradeFound', record: fixedUpgrade });
    next = { ...capture, fixedUpgradeRecord: { ...fixedUpgrade, receipt: { ...fixedUpgrade.receipt, building: { index: 99, version: 1 } } } };
    await assert.rejects(game.call('operations.get', '24', { selector, source: 'history' }, signal()), code('INVALID_HISTORY_RESULT'));

    const refunded = { ...fixedUpgrade, target: { ...fixedUpgrade.target, quote: { ...fixedUpgrade.target.quote, cost: -100 } },
      receipt: { ...fixedUpgrade.receipt, charge: -40 } };
    const refundCapture = { ...capture, formatVersion: 23 as const, fixedUpgradeRecord: refunded, roadZoningRecord: null };
    reader.readOperation = async () => refundCapture;
    const args = { selector, source: 'history' } as const;
    const refund = requireOperationLookup(args, await game.call('operations.get', '27', args, signal()), { access: 'offlineLease' }, '27');
    assert.deepEqual(refund.result.lookup, { kind: 'fixedUpgradeFound', record: refunded });
    for (const charge of [1, -101]) {
      reader.readOperation = async () => ({ ...refundCapture, fixedUpgradeRecord: { ...refunded, receipt: { ...refunded.receipt, charge } } });
      await assert.rejects(game.call('operations.get', '27', args, signal()), code('INVALID_HISTORY_RESULT'));
    }

    live.result = query => ({ selector: query.selector, result: { kind: 'live', instanceId: connection.instanceId,
      lookup: { kind: 'fixedUpgradeFound', operationId: fixedUpgrade.operationId, originInstanceId: connection.instanceId,
        state: 'succeeded', mayHaveApplied: true, durability: 'durable', sourceContext: fixedUpgrade.sourceContext,
        target: fixedUpgrade.target, receipt: { ...fixedUpgrade.receipt, registered: false } } } });
    await assert.rejects(game.call('operations.get', '24', { selector }, signal()), code('INVALID_GAME_RESULT'));
  } finally { await game.close(); }
});

test('道路分区服从原加载和提交键，格子及入口齐备才返回成功', async () => {
  const record: RoadZoningRecord = {
    terminalSequence: 5, operationId: 'zoning-a',
    submissionKey: { writeContextId: 'write-zoning', requestId: 'zoning-left' },
    sourceContext: { instanceId: connection.instanceId, generation: '7', gameState: 'ready', cityId: 'city-a' },
    target: { candidateVersion: 'a'.repeat(64), query: { scope: { instanceId: connection.instanceId, generation: '7' },
      edge: { index: 41, version: 7 }, enabledSides: 'left' } },
    receipt: { submissionKnowledge: 'submitted', reasonCode: 'ROAD_ZONING_APPLIED',
      observedEnabledSides: 'left', cellsVerified: true, entrancesVerified: true }
  };
  const selector = { kind: 'submissionKey', submissionKey: record.submissionKey } as const;
  const capture = { ...operationCapture, formatVersion: 21, selector, source: { kind: 'mixed', checkpoint: historyCaptureV2.source },
    record: null, roadBuildRecord: null, buildingBuildRecord: null, fixedUpgradeRecord: null,
    roadZoningRecord: record } satisfies NativeOperationHistoryCaptureV18;
  const reader = new FakeReader();
  let next = capture;
  reader.readOperation = async () => next;
  const { game, live } = setup(reader);
  try {
    const args = { selector, source: 'history' } as const;
    const history = await game.call('operations.get', '25', args, signal()) as OperationLookupV24;
    assert.deepEqual(history.result.lookup, { kind: 'roadZoningFound', record });
    next = { ...capture, roadZoningRecord: { ...record, receipt: { ...record.receipt, observedEnabledSides: 'right' } } };
    await assert.rejects(game.call('operations.get', '25', args, signal()), code('INVALID_HISTORY_RESULT'));
    next = { ...capture, roadZoningRecord: { ...record, submissionKey: { ...record.submissionKey, requestId: 'wrong-request' } } };
    await assert.rejects(game.call('operations.get', '25', args, signal()), code('INVALID_HISTORY_RESULT'));

    const refunded = { ...record, target: { ...record.target, expectedNetAmount: -100 },
      receipt: { ...record.receipt, submissionKnowledge: 'unknown', observedEnabledSides: null,
        cellsVerified: false, entrancesVerified: false, settledNetAmount: -40 } } as const;
    const settled = { ...capture, formatVersion: 22 as const, roadZoningRecord: refunded };
    reader.readOperation = async () => settled;
    const lookup = requireOperationLookup(args, await game.call('operations.get', '26', args, signal()), { access: 'offlineLease' }, '26');
    assert.deepEqual(lookup.result.lookup, { kind: 'roadZoningFound', record: refunded });
    reader.readOperation = async () => ({ ...settled, roadZoningRecord: { ...refunded,
      receipt: { ...refunded.receipt, settledNetAmount: -101 } } });
    await assert.rejects(game.call('operations.get', '26', args, signal()), code('INVALID_HISTORY_RESULT'));

    live.result = query => ({ selector: query.selector, result: { kind: 'live', instanceId: connection.instanceId,
      lookup: { kind: 'roadZoningFound', operationId: record.operationId, originInstanceId: connection.instanceId,
        state: 'succeeded', mayHaveApplied: true, durability: 'durable', sourceContext: record.sourceContext,
        target: record.target, receipt: { ...record.receipt, entrancesVerified: false } } } });
    await assert.rejects(game.call('operations.get', '25', { selector }, signal()), code('INVALID_GAME_RESULT'));

    live.result = query => ({ selector: query.selector, result: { kind: 'live', instanceId: connection.instanceId,
      lookup: { kind: 'roadZoningFound', operationId: record.operationId, originInstanceId: connection.instanceId,
        state: 'succeeded', mayHaveApplied: true, durability: 'durable', sourceContext: record.sourceContext,
        target: refunded.target, receipt: { ...record.receipt, settledNetAmount: null } } } });
    await assert.rejects(game.call('operations.get', '26', { selector }, signal()), code('INVALID_GAME_RESULT'));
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
