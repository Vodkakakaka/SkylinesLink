import { spawn } from 'node:child_process';
import { randomBytes, randomUUID } from 'node:crypto';
import { mkdir, rmdir, unlink } from 'node:fs/promises';
import { resolve, dirname } from 'node:path';
import { createInterface } from 'node:readline';
import { homedir } from 'node:os';
import assert from 'node:assert/strict';

/** Directional peaks are independent measurements, never a simultaneous sum. */
function checkPayloadMetrics(value: Record<string, unknown>): void {
  assert.equal(value.payloadUsageSnapshotKind, 'directionalSamples');
  assert.equal(value.maximumOwnedPayloadCount, 8);
  assert.equal(value.maximumOwnedPayloadCapacity, 512 * 1024);
  for (const name of ['ownedPayloadCount', 'ownedPayloadCapacity', 'peakIngressPayloadCount', 'peakIngressPayloadCapacity',
    'peakEgressPayloadCount', 'peakEgressPayloadCapacity']) {
    assert.equal(Number.isSafeInteger(value[name]), true, name);
    assert.ok(Number(value[name]) >= 0, name);
  }
  assert.ok(Number(value.ownedPayloadCount) <= Number(value.maximumOwnedPayloadCount));
  assert.ok(Number(value.ownedPayloadCapacity) <= Number(value.maximumOwnedPayloadCapacity));
  for (const direction of ['Ingress', 'Egress']) {
    assert.ok(Number(value[`peak${direction}PayloadCount`]) <= Number(value.maximumOwnedPayloadCount) / 2);
    assert.ok(Number(value[`peak${direction}PayloadCapacity`]) <= Number(value.maximumOwnedPayloadCapacity) / 2);
  }
  assert.equal('peakOwnedPayloadCount' in value || 'peakOwnedPayloadCapacity' in value, false);
}

/** Isolated direct-spawn .NET fixture only; never resolves or launches a game/Steam process. */
export async function startRuntimeFixture(options: { operationProbe?: boolean; nativeHistory?: boolean } = {}) {
  const base = options.nativeHistory ? homedir() : resolve('../../artifacts/host-fixtures', randomUUID());
  const environment = options.nativeHistory ? `probe-${randomBytes(12).toString('hex')}` : 'probe';
  const environmentRoot = resolve(base, '.skylineslink/environments', environment);
  const directory = resolve(environmentRoot, 'connection');
  const cleanupRoot = options.nativeHistory ? environmentRoot : base;
  await mkdir(dirname(environmentRoot), { recursive: true });
  await mkdir(environmentRoot);
  const token = randomBytes(32).toString('hex'); const coreManifestSha256 = 'a'.repeat(64);
  const child = spawn(resolve('../../artifacts/dotnet/bin/SkylinesLink.RuntimeProbe/debug/SkylinesLink.RuntimeProbe.exe'), ['--serve', '--trace-startup'], { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
  child.stdin.on('error', () => { child.kill(); });
  let stderr = ''; child.stderr.on('data', (chunk: Buffer) => { stderr += chunk.toString('utf8'); if (stderr.length > 8192) child.kill(); });
  const lines = createInterface({ input: child.stdout }); const iterator = lines[Symbol.asyncIterator]();
  const exit = new Promise<number | null>((done) => { child.once('exit', done); child.once('error', () => done(null)); });
  const closed = new Promise<void>((done) => child.once('close', () => done()));
  const failureStages = () => stderr.split(/\r?\n/).filter(line =>
    /^Probe startup: (?:entry|serve-[a-z-]+)$|^Runtime probe failed: [A-Za-z0-9_.-]+:[A-Za-z0-9_.-]+$|^Stage method: [A-Za-z0-9_.-]+$|^IO HRESULT: 0x[0-9A-F]{8}$/.test(line)).join('; ');
  const next = async (phase: 'ready' | 'response' | 'shutdown', timeout = 5000): Promise<Record<string, unknown>> => {
    let timer: NodeJS.Timeout | undefined;
    try {
      const deadline = new Promise<never>((_, reject) => {
        timer = setTimeout(() => {
          const diagnostic = failureStages();
          child.kill();
          reject(new Error('Runtime fixture timed out during ' + phase + '. ' + (diagnostic || 'No probe startup stage was emitted.')));
        }, timeout);
      });
      const line = await Promise.race([iterator.next(), deadline]);
      if (line.done) {
        await Promise.race([closed, deadline]);
        assert.equal(stderr.includes(token), false);
        assert.fail(failureStages() || 'Runtime fixture exited before expected response');
      }
      assert.equal(line.value!.includes(token), false, 'fixture stdout must not disclose credentials');
      const value = JSON.parse(line.value!) as Record<string, unknown>;
      if (value.kind === 'metrics') checkPayloadMetrics(value);
      return value;
    } finally { clearTimeout(timer); }
  };
  let ending: Promise<Record<string, unknown>> | undefined;
  const finish = (reason: 'stop' | 'quitting' = 'stop') => ending ??= (async () => {
    child.stdin.write(reason + '\n');
    const reply = await next('shutdown');
    assert.equal(reply.kind, 'stopped'); assert.equal(reply.connected, 0);
    assert.equal(reply.ownedPayloadCount, 0); assert.equal(reply.ownedPayloadCapacity, 0);
    return reply;
  })();
  let stopped = false;
  const stop = async () => {
    if (stopped) return; stopped = true;
    try {
      if (ending) await ending;
      else if (child.exitCode === null && !child.killed) await finish();
      const code = await exit;
      assert.equal(stderr.includes(token), false);
      assert.equal(code, 0, failureStages() || 'Runtime fixture failed without a public diagnostic.');
    } finally {
      child.stdin.end(); if (child.exitCode === null && !child.killed) child.kill(); await exit; lines.close();
      for (const file of ['authorization.json', 'discovery.json', 'authority.lock', 'operations.journal', 'operations.history']) { try { await unlink(resolve(directory, file)); } catch (error) { if (!(error instanceof Error && 'code' in error && error.code === 'ENOENT')) throw error; } }
      for (let current = directory; ; current = dirname(current)) { try { await rmdir(current); } catch (error) { if (!(error instanceof Error && 'code' in error && error.code === 'ENOENT')) throw error; } if (current === cleanupRoot) break; }
    }
  };
  try {
    child.stdin.write(JSON.stringify({ initialize: true, operationProbe: options.operationProbe === true, internalToken: token, externalHttpToken: null, profileId: 'probe', environmentId: environment, coreManifestSha256, privateDirectory: directory, deadlineMilliseconds: 3000 }) + '\n');
    const ready = await next('ready', 10000); assert.equal(ready.kind, 'ready');
    return { base, directory, environment, token, coreManifestSha256, ready, stop, finish, exit, async command(command: 'metrics' | 'revoke' | 'load-generation' | 'load-known-city' | { command: 'context' } | { command: 'submit' | 'submit-lost-ack' | 'submit-complete-false'; writeContextId: string; requestId: string }) { child.stdin.write((typeof command === 'string' ? command : JSON.stringify(command)) + '\n'); return next('response'); } };
  } catch (error) { try { await stop(); } catch { /* preserve the initial setup failure */ } throw error; }
}
