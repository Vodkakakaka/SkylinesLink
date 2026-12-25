import { Transform, type Writable, type Readable, type TransformCallback } from 'node:stream';
import { finished } from 'node:stream/promises';
import { StdioServerTransport, serveStdio, type StdioServerHandle } from '@modelcontextprotocol/server/stdio';
import { deserializeMessage } from '@modelcontextprotocol/server';
import { createMcpServerFactory } from '../server.ts';
import { WorkBudget, type HostOptions } from '../../tool-handlers.ts';
import { BoundedTransport } from './bounded-transport.ts';
import { checkRawJson } from '../../shared/json-budget.ts';
import { probeLimits, TransportBudgetError, validateLimits, type TransportLimits } from '../../shared/limits.ts';
import { ControlClassifier, MessageRate } from '../../shared/control-admission.ts';

export class JsonLineBudget extends Transform {
  readonly limits: TransportLimits;
  #buffer: Buffer;
  #length = 0;
  #deadline: NodeJS.Timeout | undefined;
  #rate: MessageRate;

  constructor(limits: TransportLimits, readonly classifier = new ControlClassifier()) {
    validateLimits(limits);
    super({ readableHighWaterMark: limits.messageBytes, writableHighWaterMark: limits.messageBytes });
    this.limits = limits;
    this.#rate = new MessageRate(limits, classifier.enabled);
    this.#buffer = Buffer.allocUnsafe(limits.messageBytes + 1);
  }

  override _transform(chunk: Buffer, _encoding: BufferEncoding, callback: TransformCallback): void {
    try {
      if (chunk.length > this.limits.messageBytes * 2) throw new TransportBudgetError('单次输入块超过上限。');
      for (let offset = 0; offset < chunk.length && !this.destroyed;) {
        if (!this.#deadline) this.#deadline = setTimeout(() => this.destroy(new TransportBudgetError('接收完整消息超时。')), this.limits.receiveDeadlineMs);
        const newline = chunk.indexOf(0x0a, offset);
        const end = newline === -1 ? chunk.length : newline;
        const length = this.#length + end - offset;
        if (length >= this.#buffer.length) throw new TransportBudgetError('输入消息超过上限。');
        chunk.copy(this.#buffer, this.#length, offset, end);
        this.#length = length;
        if (newline === -1) break;

        const text = checkRawJson(this.#buffer.subarray(0, length), this.limits);
        // The official decoder classifies control using the original byte length.
        let control = false;
        try { control = this.classifier.raw(deserializeMessage(text), length) !== undefined; }
        catch (error) {
          if (error instanceof TransportBudgetError) throw error;
          // Malformed ordinary RPC still reaches the SDK's rejection path.
        }
        this.#rate.accept(control);
        // The SDK owns an independent frame while the scratch buffer is reused.
        this.#buffer[length] = 0x0a;
        this.push(Buffer.from(this.#buffer.subarray(0, length + 1)));
        this.#length = 0;
        clearTimeout(this.#deadline);
        this.#deadline = undefined;
        offset = newline + 1;
      }
      callback();
    } catch (error) { callback(error instanceof Error ? error : new TransportBudgetError()); }
  }

  override _flush(callback: TransformCallback): void {
    callback(this.#length === 0 ? undefined : new TransportBudgetError('输入在消息完成前关闭。'));
  }

  override _destroy(error: Error | null, callback: (error: Error | null) => void): void {
    clearTimeout(this.#deadline);
    this.#buffer.fill(0);
    this.#length = 0;
    callback(error);
  }
}

export interface StdioHost {
  handle: StdioServerHandle;
  transport: BoundedTransport;
  closed: Promise<void>;
  close(): Promise<void>;
}

/** Caller transfers both streams; output must support asynchronous writes and actual close. */
export function startStdioHost(options: HostOptions, input: Readable, output: Writable): StdioHost {
  const limits = options.limits ?? probeLimits;
  const classifier = new ControlClassifier(options.capabilities);
  const lines = new JsonLineBudget(limits, classifier);
  const workBudget = options.workBudget ?? new WorkBudget(limits.activeRequests);
  let ownerClose: Promise<void> | undefined;
  const owner = {
    writeEncoded(json: string): Promise<void> {
      return new Promise((resolve, reject) => {
        const settle = (error?: Error | null) => {
          output.off('close', onClose);
          if (error) reject(error); else resolve();
        };
        const onClose = () => settle(new Error('输出连接关闭。'));
        output.once('close', onClose);
        try { output.write(json + '\n', 'utf8', settle); }
        catch (error) { output.off('close', onClose); reject(error); }
      });
    },
    close(): Promise<void> {
      ownerClose ??= (async () => {
        input.unpipe(lines);
        lines.destroy();
        input.destroy();
        output.destroy();
        await Promise.allSettled([finished(input), finished(output), finished(lines)]);
        await options.game.close();
      })();
      return ownerClose;
    },
  };
  const inner = new StdioServerTransport(lines, output, { maxBufferSize: limits.messageBytes + 1 });
  const transport = new BoundedTransport(inner, limits, owner, classifier);
  const createServerForRequest = createMcpServerFactory({ ...options, workBudget, lifecycle: transport.lifecycle });
  const handle = serveStdio(createServerForRequest, { transport, maxSubscriptions: 1, onerror: () => {} });
  let closed: Promise<void> | undefined;
  let resolved!: () => void, rejected!: (error: unknown) => void;
  const completion = new Promise<void>((resolve, reject) => { resolved = resolve; rejected = reject; });
  // Library callers may only await close(); the CLI also observes failures after natural EOF.
  void completion.catch(() => {});
  const close = (): Promise<void> => {
    if (!closed) {
      closed = (async () => {
        const cleanup = await Promise.allSettled([handle.close(), owner.close(), workBudget.waitIdle()]);
        if (cleanup.some(result => result.status === 'rejected')) throw new Error('stdio 连接清理未全部成功。');
      })();
      void closed.then(resolved, rejected);
    }
    return closed;
  };
  const closeAfterEvent = () => { void close().catch(() => {}); };
  lines.on('error', closeAfterEvent);
  input.on('error', closeAfterEvent);
  input.on('end', closeAfterEvent);
  input.on('close', closeAfterEvent);
  output.on('error', closeAfterEvent);
  output.on('close', closeAfterEvent);
  input.pipe(lines);
  return { handle, transport, closed: completion, close };
}
