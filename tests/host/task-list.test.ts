import { test } from 'node:test';
import assert from 'node:assert/strict';
import { DiscoveredGameClient } from '../../src/host/src/game-client/discovered-game-client.ts';
import { GameClientError } from '../../src/host/src/game-client/game-client.ts';
import { productVersion } from '../../src/host/src/shared/identity.ts';
import type { TaskListV2 } from '../../contracts/ts/index.ts';

test('任务清单绑定真实会话，保留待确认状态并拒绝重复任务或矛盾回执', async () => {
  const coreManifestSha256 = 'a'.repeat(64);
  const identity = { instanceId: 'instance-a', environmentId: 'probe', profileId: 'reader',
    profileInstanceId: 'b'.repeat(32), authorityEpoch: 1, grantEpoch: 1, pipeName: 'skylineslink-test',
    productVersion, contractVersion: '2' as const, processId: 12 };
  const stopped = { taskId: 'a', origin: { instanceId: 'earlier-instance', generation: '13', cityId: null },
    ownerProfileId: 'controller', ownerProfileInstanceId: 'c'.repeat(32),
    title: 'Move a school', goalRevision: 1, controlVersion: 2, durability: 'durable' as const,
    stopRequested: true, isStopped: true };
  const creating = { ...stopped, taskId: 'b', title: null, goalRevision: null, controlVersion: null,
    durability: 'pending' as const, stopRequested: false, isStopped: false };
  const revised = { ...stopped, taskId: 'c', title: 'Revised goal', goalRevision: 3, controlVersion: 1,
    stopRequested: false, isStopped: false };
  const valid: TaskListV2 = { instanceId: identity.instanceId, tasks: [stopped, creating, revised] };
  let response = valid;
  const game = new DiscoveredGameClient({ environment: 'probe', profile: 'reader', coreManifestSha256, userProfile: 'fixture-only' }, {
    discover: async () => ({ ...identity, coreManifestSha256, token: 'd'.repeat(64) }),
    connect: async () => ({
      connection: { ...identity, coreManifestSha256 },
      usage: { closed: false },
      async call(id, revision, args) {
        assert.equal(id, 'tasks.list'); assert.equal(revision, '2'); assert.deepEqual(args, {});
        return response;
      },
      async close() {},
    }),
  });
  const read = () => game.call('tasks.list', '2', {}, new AbortController().signal);
  try {
    assert.deepEqual(await read(), valid);
    for (const invalid of [
      { ...valid, instanceId: 'old-instance' },
      { ...valid, tasks: [stopped, stopped] },
      { ...valid, tasks: [creating, stopped] },
      { ...valid, tasks: [{ ...creating, controlVersion: 1 }] },
      { ...valid, tasks: [{ ...stopped, stopRequested: false }] },
      { ...valid, tasks: [{ ...stopped, origin: { ...stopped.origin, generation: '0' } }] },
      { ...valid, tasks: [{ ...stopped, origin: { ...stopped.origin, generation: '9223372036854775808' } }] },
    ]) {
      response = invalid;
      await assert.rejects(read(), (error: unknown) => error instanceof GameClientError && error.code === 'INVALID_GAME_RESULT');
    }
  } finally { await game.close(); }
});
