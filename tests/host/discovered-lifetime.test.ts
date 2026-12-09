import { test } from 'node:test';
import assert from 'node:assert/strict';
import { setImmediate as immediate } from 'node:timers/promises';
import { DiscoveredGameClient, type LiveGameConnection } from '../../src/host/src/game-client/discovered-game-client.ts';
import { GameClientError } from '../../src/host/src/game-client/game-client.ts';
import type { PipeConnection } from '../../src/host/src/game-client/named-pipe-client.ts';
import { productVersion } from '../../src/host/src/shared/identity.ts';

const selection = { environment: 'fixture', profile: 'reader', coreManifestSha256: 'a'.repeat(64), userProfile: process.cwd() };
const connection: PipeConnection = { environmentId: 'fixture', profileId: 'reader', profileInstanceId: 'a'.repeat(32),
  authorityEpoch: 2, grantEpoch: 3, instanceId: 'fixture-instance', coreManifestSha256: selection.coreManifestSha256,
  productVersion, contractVersion: '2', pipeName: 'skylineslink-fixture', token: 'f'.repeat(64) };
const cancelled = (error: unknown) => error instanceof GameClientError && error.code === 'CANCELLED';
const signal = () => new AbortController().signal;

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(complete => { resolve = complete; });
  return { promise, resolve };
}

function fixture(phase: 'discovery' | 'connect') {
  const discovered = deferred<PipeConnection>(), authenticated = deferred<LiveGameConnection>();
  let discoveries = 0, connections = 0, calls = 0, closes = 0, connectingSignal: AbortSignal | undefined;
  const live: LiveGameConnection = {
    connection, usage: { closed: false },
    async call(_id, _revision, _args, waiting) {
      if (waiting.aborted) throw new GameClientError('CANCELLED', 'fixture');
      calls++; return { instanceId: connection.instanceId };
    },
    async close() { closes++; live.usage.closed = true; },
  };
  const game = new DiscoveredGameClient(selection, {
    discover: () => { discoveries++; return phase === 'discovery' ? discovered.promise : Promise.resolve(connection); },
    connect: (_connection, waiting) => {
      connections++; connectingSignal = waiting;
      return phase === 'connect' ? authenticated.promise : Promise.resolve(live);
    },
  });
  return { game, release: () => { discovered.resolve(connection); authenticated.resolve(live); },
    counts: () => ({ discoveries, connections, calls, closes }), connectingSignal: () => connectingSignal };
}

test('资源采样只接受当前认证实例，拒绝错绑后同一连接仍可读', async () => {
  const sample = {
    instanceId: connection.instanceId, sampledAtUnixMs: 1700000000000,
    systemLogicalProcessors: 32, processAffinityLogicalProcessors: null,
    physicalTotalBytes: 34359738368, physicalAvailableBytes: 0,
    systemCommitLimitBytes: 42949672960, systemCommittedBytes: 23622320128,
    systemCommitAvailableBytes: 19327352832, processCommitAvailableBytes: 19327352832,
    processVirtualAvailableBytes: 140737488355328, processPrivateCommitBytes: 1073741824,
    processWorkingSetBytes: 536870912,
    graphics: { api: 'Direct3D11', observedAtUnixMs: 1699999999800,
      approximateMemoryMB: 8192, savePreviewReadbackSupported: true },
  };
  let result = { ...sample, instanceId: 'previous-game' };
  let calls = 0;
  const game = new DiscoveredGameClient(selection, {
    discover: async () => connection,
    connect: async () => ({ connection, usage: { closed: false }, async call() { calls++; return result; }, async close() {} }),
  });
  try {
    await assert.rejects(game.call('system.resources.get', '2', {}, signal()),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
    result = sample;
    assert.equal(await game.call('system.resources.get', '2', {}, signal()), sample);
    assert.equal(calls, 2);
  } finally { await game.close(); }
});

test('同进程接管走当前认证连接，必须返回原启动 ID', async () => {
  const requestId = 'c'.repeat(32);
  let receipt = { requestId: 'd'.repeat(32), status: 'released' };
  const game = new DiscoveredGameClient(selection, {
    discover: async () => connection,
    connect: async () => ({ connection, usage: { closed: false }, async call(id, revision, args) {
      assert.deepEqual([id, revision, args], ['game.launch.release', '1', { requestId }]);
      return receipt;
    }, async close() {} }),
  });
  try {
    await assert.rejects(game.call('game.launch.release', '1', { requestId }, signal()),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_RESPONSE' && error.mayHaveApplied);
    receipt = { requestId, status: 'pending' };
    assert.deepEqual(await game.call('game.launch.release', '1', { requestId }, signal()), receipt);
    receipt = { requestId, status: 'released' };
    assert.deepEqual(await game.call('game.launch.release', '1', { requestId }, signal()), receipt);
  } finally { await game.close(); }
});

test('静默模式读取核对原启动 ID，保留音量零和未采到的数据', async () => {
  const requestId = 'b'.repeat(32);
  const sample = { requestId, stage: 'holding', attachmentIssue: null, hideWindowRequested: true, lowPowerRequested: true,
    sampledAtUnixMs: 1700000000000, windowHidden: true, listenerVolume: 0, runInBackground: true,
    targetFrameRate: 30, vSyncCount: 0, cloudsOff: null, cascadeShadowsOff: null, ssaoOff: null, ssgiOff: null, ssrOff: null };
  let receipt: unknown = { ...sample, requestId: 'c'.repeat(32) };
  const game = new DiscoveredGameClient(selection, {
    discover: async () => connection,
    connect: async () => ({ connection, usage: { closed: false }, async call(id, revision, args) {
      assert.deepEqual([id, revision, args], ['game.launch.presentation.get', '2', { requestId }]);
      return receipt;
    }, async close() {} }),
  });
  try {
    await assert.rejects(game.call('game.launch.presentation.get', '2', { requestId }, signal()),
      (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_RESPONSE' && !error.mayHaveApplied);
    receipt = sample;
    assert.deepEqual(await game.call('game.launch.presentation.get', '2', { requestId }, signal()), sample);
    const rejected = { ...sample, stage: 'unavailable', attachmentIssue: 'CandidateThreadMismatch', sampledAtUnixMs: null,
      windowHidden: null, listenerVolume: null, runInBackground: null, targetFrameRate: null, vSyncCount: null };
    receipt = rejected;
    assert.deepEqual(await game.call('game.launch.presentation.get', '2', { requestId }, signal()), rejected);
  } finally { await game.close(); }
});

for (const phase of ['discovery', 'connect'] as const) {
  test(`取消首次${phase}等待不取消其他消费者或毒化后续查询`, async () => {
    const f = fixture(phase), first = new AbortController();
    const cancelledFirst = assert.rejects(f.game.call('system.context', '6', {}, first.signal), cancelled);
    const sibling = f.game.call('system.context', '6', {}, signal());
    const pending = Promise.allSettled([cancelledFirst, sibling]);
    try {
      await immediate(); first.abort(); f.release();
      await cancelledFirst;
      assert.deepEqual(await sibling, { instanceId: connection.instanceId });
      assert.deepEqual(await f.game.call('system.context', '6', {}, signal()), { instanceId: connection.instanceId });
      assert.equal(f.connectingSignal()?.aborted, false);
      assert.deepEqual(f.counts(), { discoveries: 1, connections: 1, calls: 2, closes: 0 });
    } finally { f.release(); await pending; await f.game.close(); }
    assert.equal(f.counts().closes, 1);
  });
}

test('预取消不创建共享尝试；全部消费者取消仍不取消Host拥有的连接', async () => {
  const f = fixture('discovery'), first = new AbortController(), second = new AbortController();
  first.abort();
  try {
    await assert.rejects(f.game.call('system.context', '6', {}, first.signal), cancelled);
    assert.equal(f.counts().discoveries, 0);
    const a = new AbortController();
    const rejectedA = assert.rejects(f.game.call('system.context', '6', {}, a.signal), cancelled);
    const rejectedB = assert.rejects(f.game.call('system.context', '6', {}, second.signal), cancelled);
    a.abort(); second.abort(); f.release();
    await Promise.all([rejectedA, rejectedB]);
    await f.game.call('system.context', '6', {}, signal());
    assert.deepEqual(f.counts(), { discoveries: 1, connections: 1, calls: 1, closes: 0 });
  } finally { f.release(); await f.game.close(); }
});

test('管道失败原因未知时不让后续调用改接另一实例', async () => {
  let discoveries = 0, connections = 0;
  const game = new DiscoveredGameClient(selection, {
    discover: async () => ({ ...connection, instanceId: `instance-${++discoveries}` }),
    connect: async () => {
      connections++;
      throw new GameClientError('GAME_UNAVAILABLE', 'fixture connection failed for an unknown reason');
    },
  });
  const unavailable = (error: unknown) => error instanceof GameClientError && error.code === 'GAME_UNAVAILABLE';
  try {
    await assert.rejects(game.call('system.context', '6', {}, signal()), unavailable);
    await assert.rejects(game.call('system.context', '6', {}, signal()), unavailable);
    assert.deepEqual({ discoveries, connections }, { discoveries: 1, connections: 1 });
  } finally { await game.close(); }
});

test('继续、选档、指纹和地图读取绑定已认证实例和原生代次', async () => {
  const menu = { instanceId: connection.instanceId, generation: '3', gameState: 'menu' };
  const ready = { ...menu, generation: '9223372036854775807', gameState: 'ready' };
  const metadataAssetId = 'b'.repeat(32);
  const list = { kind: 'page', scope: menu, offset: 0, listVersion: 'a'.repeat(32), nextCursor: null, entries: [] };
  const cases = [
    ['saves.continue.get', '6', {}, { kind: 'none', scope: menu, reason: 'NO_LAST_SAVE' }],
    ['saves.continue.get', '6', {}, { kind: 'runningGame', scope: ready, cityId: null, cityName: null, mapName: null,
      sourceSaveAssetId: null, sourceSaveProviderId: null, selectedSimulationSpeed: 0 }],
    ['saves.list', '4', { cursor: null, limit: 16 }, { kind: 'page', scope: ready, offset: 0, nextCursor: null,
      listVersion: 'a'.repeat(32), entries: [] }],
    ['saves.local.fingerprint', '1', { metadataAssetId, maximumBytes: 1024 },
      { kind: 'found', scope: menu, metadataAssetId, fingerprint: { bytes: 1024, sha256: 'c'.repeat(64) } }],
    ['game.maps.list', '4', { cursor: null, limit: 16 }, { ...list, filter: 'custom', selectedModeId: 'Normal' }],
  ] as const;
  let result: unknown;
  let connections = 0, calls = 0;
  const game = new DiscoveredGameClient(selection, {
    discover: async () => connection,
    connect: async () => {
      connections++;
      return { connection, usage: { closed: false }, async call() { calls++; return result; }, async close() {} };
    },
  });
  const invalid = (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT';
  try {
    for (const [id, revision, args, reply] of cases) {
      result = reply;
      assert.equal(await game.call(id, revision, args, signal()), reply);
      result = { ...reply, scope: { ...reply.scope, instanceId: 'another-instance' } };
      await assert.rejects(game.call(id, revision, args, signal()), invalid);
      for (const generation of ['0', '03', '1e1', '9223372036854775808']) {
        result = { ...reply, scope: { ...reply.scope, generation } };
        await assert.rejects(game.call(id, revision, args, signal()), invalid);
      }
      result = { kind: 'unavailable', reason: 'SCOPE_CHANGED' };
      assert.equal(await game.call(id, revision, args, signal()), result);
    }
    assert.equal(connections, 1);
    assert.equal(calls, cases.length * 7);
  } finally { await game.close(); }
});

for (const phase of ['discovery', 'connect'] as const) {
  test(`Host关闭等待真实${phase}终结，迟到连接不执行查询`, async () => {
    const f = fixture(phase);
    const rejected = assert.rejects(f.game.call('system.context', '6', {}, signal()), cancelled);
    let closed = false;
    await immediate();
    const closing = f.game.close().then(() => { closed = true; });
    try {
      await immediate(); assert.equal(closed, false);
      if (phase === 'connect') assert.equal(f.connectingSignal()?.aborted, true);
      f.release(); await Promise.all([rejected, closing]);
      assert.deepEqual(f.counts(), { discoveries: 1, connections: phase === 'connect' ? 1 : 0,
        calls: 0, closes: phase === 'connect' ? 1 : 0 });
      await assert.rejects(f.game.call('system.context', '6', {}, signal()), cancelled);
    } finally { f.release(); await Promise.allSettled([rejected, closing]); }
  });
}
