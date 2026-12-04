import { spawn, type ChildProcess } from 'node:child_process';
import type { GameExitProcessObservation } from '@skylineslink/contracts';

export interface ExitProcessWatch {
  readonly ready: Promise<void>;
  readonly done: Promise<void>;
  readonly creationTime: string | undefined;
  readonly observation: GameExitProcessObservation | undefined;
  close(): Promise<void>;
}

/** Opens one candidate using the same fixed Launcher used for read-only history. */
export function startExitProcessWatch(executable: string, processId: number): ExitProcessWatch {
  const input = Buffer.alloc(4);
  input.writeInt32LE(processId);
  let child: ChildProcess | undefined = spawn(executable, ['--observe-game-exit'],
    { windowsHide: true, shell: false, stdio: ['overlapped', 'overlapped', 'ignore'] });
  const frame = Buffer.alloc(13);
  let received = 0;
  let stdoutEnded = false;
  let invalid = false;
  let creationTime: string | undefined;
  let observation: GameExitProcessObservation | undefined;
  let finishReady!: () => void;
  const ready = new Promise<void>(resolve => { finishReady = resolve; });
  let forcedClose: NodeJS.Timeout | undefined;
  const readyDeadline = setTimeout(stop, 750);
  const ownerDeadline = setTimeout(stop, 62000);

  function stop() {
    clearTimeout(readyDeadline);
    finishReady();
    if (!child || forcedClose) return;
    // End the private observation command first. Only this owned helper can be
    // terminated as a fallback if its actual close is delayed.
    forcedClose = setTimeout(() => { try { child?.kill(); } catch { /* Wait for actual close. */ } }, 1000);
    child.stdin?.end();
  }
  function fail() { invalid = true; stop(); }

  const done = new Promise<void>(resolve => {
    const owner = child!;
    owner.once('close', (code, signal) => {
      child = undefined;
      clearTimeout(readyDeadline);
      clearTimeout(ownerDeadline);
      clearTimeout(forcedClose);
      if (!invalid && stdoutEnded && code === 0 && signal === null && creationTime !== undefined && received === frame.length) {
        const flag = frame[8];
        const exitCode = frame.readUInt32LE(9);
        if (flag === 1 || flag === 0 && exitCode === 0)
          observation = { state: 'exited', exitCode: flag === 1 ? exitCode : null };
      }
      finishReady();
      resolve();
    });
    owner.on('error', fail);
    owner.stdout?.once('end', () => { stdoutEnded = true; });
    owner.stdout?.on('error', fail);
    owner.stdout?.on('data', (chunk: Buffer) => {
      if (invalid) return;
      if (received + chunk.length > frame.length) { fail(); return; }
      chunk.copy(frame, received);
      received += chunk.length;
      if (creationTime === undefined && received >= 8) {
        const created = frame.readBigInt64LE();
        if (created <= 0n) { fail(); return; }
        creationTime = created.toString();
        clearTimeout(readyDeadline);
        finishReady();
      }
    });
    owner.stdin?.on('error', fail);
    if (owner.stdin && owner.stdout) owner.stdin.write(input);
    else fail();
  });
  return { ready, done, get creationTime() { return creationTime; }, get observation() { return observation; },
    close() { stop(); return done; } };
}
