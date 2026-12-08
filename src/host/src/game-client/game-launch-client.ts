import { createConnection } from 'node:net';
import type { GameLaunchQuery, GameLaunchReceiptResult, GameLaunchReceiptResultV4 } from '@skylineslink/contracts';
import { readAuthorizationProfile, type DiscoverySelection } from './discovery.ts';
import { GameClientError } from './game-client.ts';

type ReceiptGrant = { profileInstanceId: string; grantEpoch: number; externalHttpToken?: string };
const unavailable = () => new GameClientError('LAUNCH_LOOKUP_UNAVAILABLE', '启动回执暂时无法确认，请按原请求 ID 复查。');
const startUnavailable = () => new GameClientError('LAUNCH_START_UNAVAILABLE', '本次启动请求未能派发。可用原请求 ID 回查。');
const cancelled = () => new GameClientError('CANCELLED', '本次等待已取消。');
const lookupHeader = 2;
const replyBytes = 14;

export class GameLaunchClient {
  #pending: Promise<void> | undefined;

  constructor(private readonly pipe: string, private readonly selection: DiscoverySelection) {}

  waitForIdle(): Promise<void> | undefined { return this.#pending; }

  lookup(requestId: string, signal: AbortSignal, expected?: ReceiptGrant): Promise<GameLaunchReceiptResultV4> {
    return this.#request(lookupHeader, requestId, signal, expected);
  }

  async start(query: GameLaunchQuery, signal: AbortSignal, expected?: ReceiptGrant): Promise<GameLaunchReceiptResult> {
    const header = 1 | (query.hideWindow ? 0x10 : 0) | (query.lowPower ? 0x20 : 0);
    const { requestId, result } = await this.#request(header, query.requestId, signal, expected);
    if (result.kind === 'not-started')
      throw new GameClientError('GAME_LAUNCH_NOT_STARTED', '本次请求未启动游戏。可按原请求 ID 回查，并检查游戏是否已运行及当前 Steam 会话。');
    if (result.kind !== 'created') return { requestId, result };
    const { kind, pid, createdAtUtc, processState } = result;
    return { requestId, result: { kind, pid, createdAtUtc, processState } };
  }

  async #request(header: number, requestId: string, signal: AbortSignal, expected?: ReceiptGrant): Promise<GameLaunchReceiptResultV4> {
    const start = header !== lookupHeader;
    const unavailableHere = start ? startUnavailable : unavailable;
    if (requestId === '00000000000000000000000000000000')
      throw new GameClientError('INVALID_ARGUMENT', '启动请求 ID 必须为非零。');
    if (!/^\\\\\.\\pipe\\skylineslink-launch-host-[0-9a-f]{32}$/.test(this.pipe)) throw unavailableHere();
    const bounded = AbortSignal.any([signal, AbortSignal.timeout(start ? 22000 : 5000)]);
    // Each outer Launcher serves one request at a time. Only active calls own this queue.
    const previous = this.#pending;
    const result = (async () => {
      await previous;
      if (signal.aborted) throw cancelled();
      if (bounded.aborted) throw unavailableHere();
      return this.#exchange(header, requestId, signal, bounded, expected);
    })();
    const pending = result.then(() => {}, () => {});
    this.#pending = pending;
    try { return await result; }
    finally { if (this.#pending === pending) this.#pending = undefined; }
  }

  async #exchange(header: number, requestId: string, signal: AbortSignal, bounded: AbortSignal, expected?: ReceiptGrant): Promise<GameLaunchReceiptResultV4> {
    const start = header !== lookupHeader;
    const unavailableHere = start ? startUnavailable : unavailable;
    let reply: Buffer;
    let writeStarted = false;
    try {
      const { snapshot, profile } = await readAuthorizationProfile(this.selection);
      if ((profile.scopeMask & 4) === 0) throw new GameClientError('UNAUTHORIZED', '当前连接没有 Control 授权。');
      if (expected && (profile.profileInstanceId !== expected.profileInstanceId || profile.grantEpoch !== expected.grantEpoch ||
        expected.externalHttpToken !== undefined && profile.externalHttpToken !== expected.externalHttpToken))
        throw new GameClientError('SUBJECT_CHANGED', '授权主体已变化，请重新建立客户端会话。');
      bounded.throwIfAborted();
      const request = Buffer.alloc(81);
      // Same order as GameLaunchWire. The broker adds the selected environment, profile and Core.
      request[0] = header;
      request.write(requestId, 1, 16, 'hex');
      request.write(profile.profileInstanceId, 17, 16, 'hex');
      request.writeBigInt64LE(BigInt(snapshot.authorityEpoch), 33);
      request.writeBigInt64LE(BigInt(profile.grantEpoch), 41);
      request.write(profile.internalToken, 49, 32, 'hex');
      try {
        reply = await exchange(this.pipe, request, bounded, () => { writeStarted = true; });
        bounded.throwIfAborted();
      } finally { request.fill(0); }
    } catch (error) {
      if (start && writeStarted) return { requestId, result: { kind: 'outcome-unknown' } };
      if (signal.aborted) throw cancelled();
      if (start && error instanceof GameClientError && error.code === 'CONNECTION_NOT_CONFIGURED')
        throw new GameClientError(error.code, '尚未配置所选连接。在全新连接中，获得玩家授权后可用同源固定 Launcher 的 --cli authorize-local-control 进行首次配置。已有连接的档案可在游戏设置中管理。');
      if (error instanceof GameClientError) throw error;
      throw unavailableHere();
    }
    return { requestId, result: readReply(reply, start) };
  }
}

function exchange(pipe: string, request: Buffer, signal: AbortSignal, onWrite: () => void): Promise<Buffer> {
  return new Promise((resolve, reject) => {
    const reply = Buffer.alloc(replyBytes);
    let length = 0;
    const socket = createConnection({ path: pipe, signal });
    socket.once('connect', () => { onWrite(); socket.write(request); });
    socket.once('error', () => { socket.destroy(); });
    socket.on('data', (bytes: Buffer) => {
      if (bytes.length > reply.length - length) { length = -1; socket.destroy(); return; }
      length += bytes.copy(reply, length);
      if (length === reply.length) socket.destroy();
    });
    socket.once('close', () => { if (length === reply.length) resolve(reply); else reject(new Error('Incomplete launcher reply.')); });
  });
}

function readReply(reply: Buffer, start: boolean): GameLaunchReceiptResultV4['result'] {
  const pid = reply.readUInt32LE(1);
  const ticks = reply.readBigInt64LE(5);
  const states = reply.readUInt8(13);
  const processState = (['unconfirmed', 'running', 'not-running'] as const)[states & 0x0f];
  const windowAttachment = ([
    'unconfirmed', 'not-requested', 'attached', 'visible-startup-window', undefined, 'rejected',
    'visibility-unverified', 'window-state-changed', 'window-offer-failed', 'attachment-timed-out',
  ] as const)[states >> 4];
  if (reply[0] === 2 && pid > 0 && pid <= 2147483647 && ticks > 0n && processState && windowAttachment) {
    const unixTicks = ticks - 116444736000000000n;
    if (unixTicks >= 0n && unixTicks <= 2534023007999999999n) {
      const milli = new Date(Number(unixTicks / 10000n)).toISOString();
      const createdAtUtc = milli.slice(0, -1) + (unixTicks % 10000n).toString().padStart(4, '0') + 'Z';
      return { kind: 'created', pid, createdAtUtc, processState, windowAttachment };
    }
  }
  if (pid === 0 && ticks === 0n && states === 0) {
    if (reply[0] === 3) return { kind: 'outcome-unknown' };
    if (!start && reply[0] === 5) return { kind: 'no-receipt' };
    if (reply[0] === 1) return { kind: 'not-started' };
    if (start && (reply[0] === 4 || reply[0] === 6)) throw startUnavailable();
    if (start) {
      switch (reply[0]) {
        case 7: throw new GameClientError('LAUNCH_NATIVE_HIDE_UNAVAILABLE', '本次未创建游戏进程。当前游戏播放器的原生隐藏能力尚未确认。');
        case 8: throw new GameClientError('GAME_ALREADY_RUNNING', '检测到现有 Cities2 进程。查询当前游戏状态，或等原进程退出后重新发起启动。');
        case 9: throw new GameClientError('GAME_TARGET_UNVERIFIED', '无法将当前用户的原生游戏数据记录与 Steam 登记的游戏安装匹配。');
        case 10: throw new GameClientError('GAME_LOCAL_MOD_REMOVED', '当前游戏数据目录有本地模组卸载记录。请用安装包恢复本地模组。');
      }
    }
  }
  if (start) return { kind: 'outcome-unknown' };
  throw unavailable();
}
