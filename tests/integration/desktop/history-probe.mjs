import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import schemaIdentities from '../../../contracts/schema-identities.generated.json' with { type: 'json' };

export const currentMixedHistoryRevision = Math.max(...Object.keys(schemaIdentities)
  .map(id => Number(/^urn:skylineslink:contract:operation-history-checkpoint:(\d+)$/.exec(id)?.[1] ?? 0)));
assert.ok(currentMixedHistoryRevision > 2 && currentMixedHistoryRevision <= 255, 'current checkpoint revision must fit the frame');

// The reader enforces its own 5s protocol deadline after CLR startup. The
// parent also owns process setup and pipe drain; it must not kill at that same 5s.
// Writer fixtures perform multiple separately bounded durable appends, rather
// than one read request. Their complete setup has a separate finite budget.
// A forced parent timeout remains a failure, never a normal close.
export async function runHistoryProbe(executable, args, input, { maximum = 32768, overlapped = false, secret = '' } = {}) {
  const isWriter = args[0] === '--mixed-history-probe';
  const deadlineMilliseconds = isWriter ? 30000 : 10000;
  const startedAt = performance.now();
  const pipe = overlapped ? 'overlapped' : 'pipe';
  const child = spawn(executable, args, { windowsHide: true, stdio: [pipe, pipe, 'pipe'] });
  let failure, exited = false, inputBytes = 0, outputBytes = 0, errorBytes = 0;
  const chunks = [], diagnostics = [], streams = [child.stdin, child.stdout, child.stderr];
  const mode = ['--mixed-history-probe', '--capture-history', 'task-rules'].includes(args[0]) ? args[0] : 'unknown';
  const diagnostic = () => JSON.stringify({ mode, deadlineMilliseconds,
    elapsedMilliseconds: Math.round(performance.now() - startedAt), exitObserved: exited,
    stdinClosed: child.stdin.closed, stdinEnded: child.stdin.writableEnded, stdinFinished: child.stdin.writableFinished,
    stdoutClosed: child.stdout.closed, stdoutEnded: child.stdout.readableEnded,
    stderrClosed: child.stderr.closed, stderrEnded: child.stderr.readableEnded,
    inputBytes, stdoutBytes: outputBytes, stderrBytes: errorBytes });
  const fail = message => {
    // Freeze only bounded state before our kill/destroy changes the evidence.
    failure ??= new Error(`${message} ${diagnostic()}`);
    if (!exited) child.kill();
    for (const stream of streams) stream.destroy();
  };
  const closed = streams.map(stream => new Promise(done => stream.once('close', done)));
  for (const stream of streams) stream.on('error', () => fail('Mixed history owned pipe failed.'));
  child.on('error', () => fail('Mixed history owned process failed.'));
  child.stdout.on('data', chunk => {
    outputBytes += chunk.length;
    if (outputBytes > maximum) fail('Mixed history output exceeded its bound.'); else chunks.push(chunk);
  });
  child.stderr.on('data', chunk => {
    const available = 256 - errorBytes;
    if (isWriter && available > 0) diagnostics.push(chunk.subarray(0, available));
    errorBytes += chunk.length;
    if (!isWriter && errorBytes > 256) fail('Mixed history diagnostics exceeded their bound.');
  });
  const exit = new Promise(done => child.once('close', (code, signal) => done({ code, signal })));
  child.once('exit', () => { exited = true; if (!child.stdin.writableEnded) child.stdin.end(); });
  const timer = setTimeout(() => fail('Mixed history owned deadline exceeded.'), deadlineMilliseconds);
  const payload = typeof input === 'string' ? input : JSON.stringify(input);
  inputBytes = typeof payload === 'string' ? Buffer.byteLength(payload) : 0;
  child.stdin.end(payload);
  try {
    const [result] = await Promise.all([exit, ...closed]);
    if (failure) throw failure;
    assert.equal(result.signal, null);
    if (isWriter && result.code !== 0) {
      const stage = /^Runtime probe failed: ([a-z0-9-]+:[A-Za-z0-9]+)\r?$/m.exec(Buffer.concat(diagnostics).toString('utf8'))?.[1];
      throw new Error(`Mixed history writer exited with code ${result.code}. ${stage ?? diagnostic()}`);
    }
    assert.equal(errorBytes, 0, 'history probe must close without diagnostics');
    const bytes = Buffer.concat(chunks);
    assert.ok(!secret || !bytes.includes(secret), 'owned output must not expose the synthetic credential');
    return { code: result.code, bytes, value: result.code === 0 ? JSON.parse(bytes.toString('utf8')) : null };
  } finally { clearTimeout(timer); }
}
