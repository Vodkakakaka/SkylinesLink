import assert from 'node:assert/strict';
import { createServer } from 'node:net';
import { setTimeout as delay } from 'node:timers/promises';

export async function reservePort() {
  const probe = createServer();
  await new Promise((ok, fail) => {
    probe.once('error', fail);
    probe.listen(0, '127.0.0.1', ok);
  });
  const { port } = probe.address();
  await new Promise((ok, fail) => probe.close(error => error ? fail(error) : ok()));
  return port;
}

export async function waitForHttp(url, child) {
  const deadline = performance.now() + 5000;
  while (child.exitCode === null && child.signalCode === null && performance.now() < deadline) {
    const response = await fetch(url, { redirect: 'error', signal: AbortSignal.timeout(300) }).catch(() => undefined);
    if (response) {
      await response.body?.cancel();
      assert.equal(response.status, 401);
      return;
    }
    await delay(50);
  }
  throw new Error('http-listen-timeout');
}

export async function requireHttpClosed(url, exit) {
  assert.deepEqual(exit, { code: 0, signal: null });
  await assert.rejects(fetch(url, { redirect: 'error', signal: AbortSignal.timeout(500) }));
}
