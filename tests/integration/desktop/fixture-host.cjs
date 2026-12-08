const { spawn } = require('node:child_process');
const { createConnection } = require('node:net');
const { writeFile, rename } = require('node:fs/promises');
const { resolve, join } = require('node:path');
const { parseArgs } = require('node:util');

// Synthetic byte endpoint for the real native Launcher. It never connects to a game.
async function main() {
  const { values, positionals } = parseArgs({ allowPositionals: true, options: Object.fromEntries(['transport', 'profile', 'environment', 'core-manifest-sha256', 'history-reader', 'stdio-relay'].map(name => [name, { type: 'string' }])) });
  if (values.transport === 'cli' && positionals.join(' ') === 'large-result') {
    await new Promise(resolve => process.stdout.write(JSON.stringify({ ok: true, value: 'a'.repeat(192 * 1024) }) + '\n', resolve));
    process.exit(0);
  }
  if (values.transport === 'cli' && values.profile === 'Probe.GameLaunch' && positionals[0] === 'call') {
    console.log(JSON.stringify({ launchBridge: Boolean(process.env.SKYLINESLINK_LAUNCH_PIPE) }));
    return;
  }
  const nonce = values['stdio-relay'];
  if (values.transport !== 'stdio' || !/^[a-f0-9]{32}$/.test(nonce ?? '')) throw new Error('Explicit relay required');
  const input = createConnection(`\\\\.\\pipe\\skylineslink-stdio-${nonce}-in`);
  const output = createConnection(`\\\\.\\pipe\\skylineslink-stdio-${nonce}-out`);
  const connected = stream => new Promise((resolve, reject) => { stream.once('connect', resolve); stream.once('error', reject); });
  await Promise.all([connected(input), connected(output)]);
  const directory = resolve(__dirname, '../../..');
  async function evidence(name, value) {
    const target = join(directory, name);
    const temporary = target + '.tmp';
    await writeFile(temporary, JSON.stringify(value));
    await rename(temporary, target);
  }
  const grandchild = spawn(process.execPath, ['-e', 'setInterval(()=>{},1000)'], { stdio: 'ignore', windowsHide: true });
  grandchild.unref();
  const launchPipe = values.profile === 'Probe.GameLaunch' ? process.env.SKYLINESLINK_LAUNCH_PIPE : undefined;
  await evidence('fixture-ready.json', { pid: process.pid, grandchild: grandchild.pid, args: process.argv.slice(2), launchPipe });
  input.on('error', () => {});
  output.on('error', () => {});
  if (values.profile === 'Probe.SlowReader') {
    let started = false;
    input.on('data', () => {
      if (started) return;
      started = true;
      const payload = Buffer.alloc(65536, 0x53);
      let completed = 0;
      for (let i = 0; i < 8; i++) output.write(payload, () => { completed++; });
      setTimeout(() => { void evidence('fixture-backpressure.json', { timerExecuted: true, requestedBytes: 8 * payload.length, completedWrites: completed, pendingBytes: output.writableLength }); }, 40);
    });
    output.once('close', () => { input.destroy(); process.exitCode = 0; });
  } else {
    if (launchPipe) {
      void (async () => {
        const request = Buffer.alloc(81);
        let received = 0;
        for await (const chunk of input) {
          for (let offset = 0; offset < chunk.length;) {
            const copied = chunk.copy(request, received, offset, offset + request.length - received);
            offset += copied;
            received += copied;
            if (received !== request.length) continue;
            const pipe = createConnection(launchPipe);
            try {
              const reply = [];
              let size = 0;
              pipe.write(request);
              for await (const bytes of pipe) {
                reply.push(bytes);
                size += bytes.length;
                if (size >= 14) break;
              }
              output.write(Buffer.concat(reply));
            } finally { pipe.destroy(); }
            received = 0;
          }
        }
      })();
    } else input.pipe(output, { end: false });
    input.once('end', () => {
      output.end(() => { input.destroy(); output.destroy(); process.exitCode = 23; });
    });
  }
}
main().catch(error => {
  process.stderr.write(error.message + '\n');
  process.exitCode = 1;
});
