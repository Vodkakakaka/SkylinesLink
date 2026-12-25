import { test } from 'node:test';
import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { mkdir, writeFile, unlink, rmdir } from 'node:fs/promises';
import { createServer, type Socket } from 'node:net';
import { dirname, resolve } from 'node:path';
import { GameLaunchClient } from '../../src/host/src/game-client/game-launch-client.ts';
import { GameClientError } from '../../src/host/src/game-client/game-client.ts';

test('启动私有帧保留玩家所选模式，发送后中断保留原 ID 与未知结果', { timeout: 6000 }, async () => {
  const base = resolve('../../artifacts/host-fixtures', randomUUID());
  const connection = resolve(base, '.skylineslink/environments/fixture/connection');
  const authorizationPath = resolve(connection, 'authorization.json');
  const profile = { profileId: 'Codex', profileInstanceId: 'a'.repeat(32), grantEpoch: 3, scopeMask: 4,
    internalToken: randomBytes(32).toString('hex'), externalHttpToken: null };
  await mkdir(connection, { recursive: true });
  const pipe = '\\\\.\\pipe\\skylineslink-launch-host-' + randomBytes(16).toString('hex');
  const selection = { environment: 'fixture', profile: 'Codex', coreManifestSha256: 'b'.repeat(64), userProfile: base };
  const launch = new GameLaunchClient(pipe, selection);
  const observed: { header: number; requestId: string }[] = [];
  const sockets = new Set<Socket>();
  const signal = new AbortController();
  const interrupted = new AbortController();
  let admissionFailure: number | undefined;
  const server = createServer(socket => {
    sockets.add(socket);
    socket.once('close', () => { sockets.delete(socket); });
    let input = Buffer.alloc(0);
    socket.on('data', chunk => {
      if (typeof chunk === 'string') assert.fail('Launcher request must be binary.');
      input = Buffer.concat([input, chunk]);
      if (input.length < 81) return;
      assert.equal(input.length, 81);
      observed.push({ header: input[0]!, requestId: input.subarray(1, 17).toString('hex') });
      assert.equal(input.subarray(17, 33).toString('hex'), profile.profileInstanceId);
      assert.equal(input.readBigInt64LE(33), 2n);
      assert.equal(input.readBigInt64LE(41), 3n);
      assert.ok(input.subarray(49).equals(Buffer.from(profile.internalToken, 'hex')));
      input.fill(0);
      if (observed.length === 6) { interrupted.abort(); return; }
      const result = Buffer.alloc(14);
      if (admissionFailure !== undefined) {
        result[0] = admissionFailure;
        admissionFailure = undefined;
        socket.write(result);
        return;
      }
      result[0] = observed.length === 5 ? 7 : observed.length === 7 ? 3 : 1;
      if (observed.length >= 8) {
        result[0] = 2;
        result.writeUInt32LE(128, 1);
        result.writeBigInt64LE(133864000000000000n, 5);
        result[13] = ((observed.length - 2) << 4) | 2;
      }
      socket.write(result);
    });
  });
  try {
    const ready = once(server, 'listening');
    server.listen(pipe);
    await ready;
    await assert.rejects(launch.start({ requestId: randomBytes(16).toString('hex'), hideWindow: true, lowPower: true }, signal.signal),
      error => error instanceof GameClientError && error.code === 'CONNECTION_NOT_CONFIGURED' && !error.mayHaveApplied &&
        error.message.includes('--cli authorize-local-control'));
    await writeFile(authorizationPath, JSON.stringify({ formatVersion: 2, productId: 'skylineslink', environmentId: 'fixture',
      recordRevision: 1, authorityEpoch: 1, profiles: [{ ...profile, grantEpoch: 1, scopeMask: 1 }] }));
    const readOnlyId = randomBytes(16).toString('hex');
    const noControl = (error: unknown) => error instanceof GameClientError && error.code === 'UNAUTHORIZED' && !error.mayHaveApplied;
    await assert.rejects(launch.start({ requestId: readOnlyId, hideWindow: true, lowPower: true }, signal.signal), noControl);
    await assert.rejects(launch.lookup(readOnlyId, signal.signal), noControl);
    assert.equal(observed.length, 0);
    await writeFile(authorizationPath, JSON.stringify({ formatVersion: 2, productId: 'skylineslink', environmentId: 'fixture',
      recordRevision: 3, authorityEpoch: 2, profiles: [profile] }));
    for (const [hideWindow, lowPower] of [[false, false], [true, false], [false, true], [true, true]] as const) {
      const requestId = randomBytes(16).toString('hex');
      await assert.rejects(launch.start({ requestId, hideWindow, lowPower }, signal.signal),
        error => error instanceof GameClientError && error.code === 'GAME_LAUNCH_NOT_STARTED' && !error.mayHaveApplied);
      assert.equal(observed.at(-1)?.requestId, requestId);
    }
    assert.deepEqual(observed.map(value => value.header), [1, 0x11, 0x21, 0x31]);

    const displayRequestId = randomBytes(16).toString('hex');
    await assert.rejects(launch.start({ requestId: displayRequestId, hideWindow: true, lowPower: true }, signal.signal),
      error => error instanceof GameClientError && error.code === 'LAUNCH_NATIVE_HIDE_UNAVAILABLE' && !error.mayHaveApplied);
    assert.deepEqual(observed[4], { header: 0x31, requestId: displayRequestId });

    const requestId = randomBytes(16).toString('hex');
    const original = { requestId, result: { kind: 'outcome-unknown' } };
    assert.deepEqual(await launch.start({ requestId, hideWindow: true, lowPower: true }, interrupted.signal), original);
    assert.equal(observed.length, 6);
    assert.deepEqual(await launch.lookup(requestId, signal.signal), original);
    assert.deepEqual(observed.slice(5), [{ header: 0x31, requestId }, { header: 2, requestId }]);
    for (const reason of ['visibility-unverified', 'window-state-changed', 'window-offer-failed', 'attachment-timed-out']) {
      const { result } = await launch.lookup(requestId, signal.signal);
      assert.equal(result.kind, 'created');
      assert.equal(result.processState, 'not-running');
      assert.equal(result.windowAttachment, reason);
    }
    for (const [status, code] of [
      [8, 'GAME_ALREADY_RUNNING'],
      [9, 'GAME_TARGET_UNVERIFIED'],
      [10, 'GAME_LOCAL_MOD_REMOVED'],
    ] as const) {
      admissionFailure = status;
      await assert.rejects(launch.start({ requestId, hideWindow: true, lowPower: true }, signal.signal),
        error => error instanceof GameClientError && error.code === code && !error.mayHaveApplied);
    }
    admissionFailure = 8;
    await assert.rejects(launch.lookup(requestId, signal.signal),
      error => error instanceof GameClientError && error.code === 'LAUNCH_LOOKUP_UNAVAILABLE');
  } finally {
    signal.abort(); interrupted.abort();
    for (const socket of sockets) socket.destroy();
    await new Promise<void>(resolveClose => server.close(() => resolveClose()));
    await unlink(authorizationPath).catch(error => { if (error.code !== 'ENOENT') throw error; });
    for (let current = connection; ; current = dirname(current)) { await rmdir(current); if (current === base) break; }
  }
});
