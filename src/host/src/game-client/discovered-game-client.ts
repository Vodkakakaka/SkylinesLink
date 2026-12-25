import { discoverConnection, type DiscoverySelection } from './discovery.ts';
import { NamedPipeGameClient, type PipeConnection } from './named-pipe-client.ts';
import { GameClientError, type GameClient, type GameClosing } from './game-client.ts';
import { productCapability } from '../catalog/catalog.ts';
import { requireContract, schemaIds, type OperationQueryV3, type TaskGoalQuery, type TaskGoalReviseQuery, type TaskStopDecisionQuery,
  type TaskStopSelector, type NativeHistoryRequestV3, type NativeHistoryQueryV3, type TaskSubmissionDecisionQuery,
  type GameExitQuery, type GameLaunchQuery, type GameLaunchReceiptQuery,
  } from '@skylineslink/contracts';
import type { HistoryReader } from './history-reader.ts';
import { offlineLookup, requireOperationCapture, requireOperationLookup, sameSubject, copySelector, operationLookupRevision,
  type ConnectionSubject, type OperationCapture } from './history-result.ts';
import { copyStopSelector, requireStopResult, requireStopDecisionLookup, offlineStopLookup } from './task-stop-result.ts';
import { requireTaskCapture } from './mixed-history-result.ts';
import { requireTaskList } from './task-list-result.ts';
import { copyTaskSubmissionQuery, offlineTaskCreationLookup, offlineTaskRevisionDecision, requireTaskCreationLookup,
  requireTaskRevisionDecision } from './task-submission-result.ts';
import { copyTaskGoalQuery, offlineTaskGoalLookup, requireTaskGoalLookup } from './task-goal-result.ts';
import { isTaskGoalWindow } from './task-goal-window.ts';
import type { ExitProcessWatch } from './exit-process-watch.ts';
import type { GameLaunchClient } from './game-launch-client.ts';

const launchStart = productCapability('game.launch')!;
const launchReceipt = productCapability('game.launch.get')!;
const launchPresentation = productCapability('game.launch.presentation.get')!;

export interface LiveGameConnection extends GameClient {
  readonly connection: Readonly<Omit<PipeConnection, 'token'>>;
  readonly usage: { closed: boolean };
}

export interface DiscoveredGameDependencies {
  launch?: GameLaunchClient;
  httpGrant?: Pick<PipeConnection, 'profileInstanceId' | 'grantEpoch'> & { externalHttpToken: string };
  historyReader?: HistoryReader;
  observeExit?: (processId: number) => ExitProcessWatch;
  discover?: typeof discoverConnection;
  connect?: (connection: PipeConnection, signal: AbortSignal, notifyClosing: (reason: GameClosing) => void) => Promise<LiveGameConnection>;
  now?: () => number;
}

interface ExitWatchOwner {
  watch: ExitProcessWatch;
  instanceId: string;
  processId: number;
  admissions: number;
  mayHaveApplied: boolean;
}

/** A Host can discover its first instance after startup; an authenticated instance never changes. */
export class DiscoveredGameClient implements GameClient {
  #attempt: Promise<LiveGameConnection> | undefined;
  #attemptState: 'pending' | 'missing' | 'settled' = 'settled';
  #game: LiveGameConnection | undefined;
  #subject: Readonly<ConnectionSubject> | undefined;
  #admissionClose: Promise<void> | undefined;
  #closing: Promise<void> | undefined;
  #gameClosing: GameClosing | undefined;
  #closingListeners: Set<(reason: GameClosing) => void> | undefined;
  #exitWatch: ExitWatchOwner | undefined;
  #closed = false;
  #lifetime = new AbortController();
  constructor(private readonly selection: DiscoverySelection, private readonly dependencies: DiscoveredGameDependencies = {}) {}

  get instanceId(): string | undefined { return this.#game?.connection.instanceId; }
  get subject(): Readonly<ConnectionSubject> | undefined { return this.#subject; }

  async open(connection: PipeConnection, signal: AbortSignal): Promise<void> {
    this.#assertSubject(connection);
    await this.#live(signal, false, connection);
  }

  onGameClosing(listener: (reason: GameClosing) => void): () => void {
    if (this.#gameClosing) {
      listener(this.#gameClosing);
      return () => {};
    }
    const listeners = this.#closingListeners ??= new Set();
    listeners.add(listener);
    return () => { listeners.delete(listener); };
  }

  #notifyClosing(reason: GameClosing): void {
    if (this.#closed || this.#gameClosing) return;
    this.#gameClosing = reason;
    const listeners = this.#closingListeners;
    this.#closingListeners = undefined;
    listeners?.forEach(listener => listener(reason));
  }

  async call(id: string, revision: string, args: unknown, signal: AbortSignal): Promise<unknown> {
    const combined = AbortSignal.any([signal, this.#lifetime.signal]);
    this.#checkOpen(combined);
    if (id === launchStart.id && revision === launchStart.schemaRevision) {
      requireContract(schemaIds.GameLaunchQuery, args);
      if (!this.dependencies.launch)
        throw new GameClientError('LAUNCH_START_UNAVAILABLE', '当前 Launcher 未提供启动通道。');
      return this.dependencies.launch.start(args as GameLaunchQuery, combined, this.dependencies.httpGrant ?? this.#subject);
    }
    if (id === launchReceipt.id && revision === launchReceipt.schemaRevision) {
      requireContract(schemaIds.GameLaunchReceiptQuery, args);
      if (!this.dependencies.launch)
        throw new GameClientError('LAUNCH_LOOKUP_UNAVAILABLE', '当前 Launcher 未提供启动回执通道。');
      return this.dependencies.launch.lookup((args as GameLaunchReceiptQuery).requestId, combined, this.dependencies.httpGrant ?? this.#subject);
    }
    if (id === 'game.launch.release' && revision === '1' ||
        id === launchPresentation.id && revision === launchPresentation.schemaRevision) {
      requireContract(schemaIds.GameLaunchReceiptQuery, args);
      const { requestId } = args as GameLaunchReceiptQuery;
      const { value: result } = await this.#callLive(id, revision, { requestId }, combined);
      const release = id === 'game.launch.release';
      requireContract(release ? schemaIds.GameLaunchReleaseResult : schemaIds.GameLaunchPresentationResult, result);
      if ((result as GameLaunchReceiptQuery).requestId !== requestId)
        throw new GameClientError('INVALID_RESPONSE', '回包与本次启动请求不符。', release);
      return result;
    }
    if (id === 'tasks.stop' && revision === '1') {
      requireContract(schemaIds.TaskStopQuery, args);
      const query = copyStopSelector(args as TaskStopSelector);
      const { value } = await this.#callLive(id, revision, copyStopSelector(query), combined);
      return requireStopResult(query, value);
    }
    if (id === 'tasks.list' && revision === '2') {
      requireContract(schemaIds.Empty, args);
      const { value, instanceId } = await this.#callLive(id, revision, {}, combined);
      return requireTaskList(value, instanceId);
    }
    if (id === 'tasks.stop.get' && revision === '1') {
      requireContract(schemaIds.TaskStopDecisionQuery, args);
      const input = args as TaskStopDecisionQuery;
      const query: TaskStopDecisionQuery = { ...copyStopSelector(input), ...(input.source === undefined ? {} : { source: input.source }) };
      return this.#stopDecision(query, combined);
    }
    const createLookup = id === 'tasks.create.get' && revision === '2';
    if (createLookup || id === 'tasks.goal.revise.get' && revision === '1') {
      requireContract(createLookup ? schemaIds.TaskCreateLookupQueryV2 : schemaIds.TaskSubmissionDecisionQuery, args);
      const query = copyTaskSubmissionQuery(args as TaskSubmissionDecisionQuery);
      if (query.source === 'history' && !this.#hasLiveRoute()) {
        const capture = await this.#readTaskHistory({ kind: 'taskDecision', submissionKey: { ...query.submissionKey } }, combined);
        const now = (this.dependencies.now ?? Date.now)();
        return createLookup ? offlineTaskCreationLookup(query, capture, now) : offlineTaskRevisionDecision(query, capture, now);
      }
      const { value, instanceId } = await this.#callLive(id, revision, copyTaskSubmissionQuery(query), combined);
      const expected = {
        environment: this.selection.environment, instanceId,
        ...(query.source === 'history' ? { access: 'activeAuthority' as const } : {}),
      };
      return createLookup ? requireTaskCreationLookup(query, value, expected) : requireTaskRevisionDecision(query, value, expected);
    }
    if (id === 'tasks.goal.revise' && revision === '1') {
      requireContract(schemaIds.TaskGoalReviseQuery, args);
      const input = args as TaskGoalReviseQuery;
      const { taskId, expectedGoalRevision, expectedControlVersion } = input;
      const query = { submissionKey: { ...input.submissionKey } };
      const request = { ...input, submissionKey: { ...query.submissionKey } };
      const { value, instanceId } = await this.#callLive(id, revision, request, combined);
      return requireTaskRevisionDecision(query, value, { instanceId,
        target: { taskId, expectedGoalRevision, expectedControlVersion } });
    }
    if (id === 'tasks.goal.get' && revision === '1') {
      requireContract(schemaIds.TaskGoalQuery, args);
      const query = copyTaskGoalQuery(args as TaskGoalQuery);
      if (!isTaskGoalWindow(query.selector)) throw new GameClientError('INVALID_ARGUMENT', '任务目标分页窗口超出字段范围。');
      if (query.source === 'history' && !this.#hasLiveRoute()) {
        const capture = await this.#readTaskHistory({ kind: 'taskGoal', ...query.selector }, combined);
        return offlineTaskGoalLookup(query, capture, (this.dependencies.now ?? Date.now)());
      }
      const { value, instanceId } = await this.#callLive(id, revision, copyTaskGoalQuery(query), combined);
      return requireTaskGoalLookup(query, value, { instanceId,
        environment: this.selection.environment, access: 'activeAuthority' });
    }
    if (id === 'game.exit' && revision === '1' && this.dependencies.observeExit) {
      requireContract(schemaIds.GameExitQuery, args);
      const input = args as GameExitQuery;
      return this.#requestGameExit({ submissionKey: { ...input.submissionKey }, saveOperationId: input.saveOperationId }, combined);
    }
    if (id === 'operations.get' && revision !== operationLookupRevision)
      throw new GameClientError('CAPABILITY_UNAVAILABLE', '操作查询请使用当前工具契约。');
    if (id !== 'operations.get') {
      const { value: result, instanceId } = await this.#callLive(id, revision, args, combined);
      if ((id === 'system.resources.get' || id === 'system.context') &&
          (result as { instanceId?: string } | null)?.instanceId !== instanceId)
        throw new GameClientError('INVALID_GAME_RESULT', '游戏读数与已认证的实例不符。');
      return result;
    }
    requireContract(schemaIds.OperationQueryV3, args);
    const input = args as OperationQueryV3;
    const selector = copySelector(input.selector);
    const query: OperationQueryV3 = input.source === undefined ? { selector } : { selector, source: input.source };
    if ((query.source ?? 'live') === 'live') return this.#queryLive(query, combined);
    return this.#withHistoryDeadline(combined, async (waiting, deadline) => {
      // Once a request chose the live authority, a failure cannot switch it to disk.
      if (this.#hasLiveRoute()) return this.#queryLive(query, waiting);
      const { reader, request } = this.#historyRequest({ kind: 'operation', selector });
      let capture;
      try {
        capture = await reader.read(structuredClone(request), waiting, deadline);
      } catch (error) {
        if (this.#gameClosing || !(error instanceof GameClientError) || error.code !== 'HISTORY_AUTHORITY_BUSY') throw error;
        this.#checkOpen(waiting);
        // History uses the existing connection attempt when one has already been made.
        return this.#queryLive(query, waiting);
      }
      const checked = requireOperationCapture(capture, request);
      this.#bind(checked);
      const exit = checked.lookup.kind === 'gameExitFound' ? checked.lookup : undefined;
      const retained = this.#exitWatch && exit ? await this.#retainedExitObservation(exit, waiting) : undefined;
      this.#checkOpen(waiting);
      return offlineLookup(retained && exit ? { ...checked, lookup: { ...exit, processObservation: retained } } : checked, (this.dependencies.now ?? Date.now)());
    });
  }

  async #requestGameExit(query: GameExitQuery, signal: AbortSignal): Promise<unknown> {
    const game = await this.#live(signal);
    this.#checkOpen(signal);
    const { instanceId, processId } = game.connection;
    if (!this.#exitWatch && processId !== undefined && Number.isInteger(processId) && processId > 0 && processId <= 2147483647) {
      try {
        const watch = this.dependencies.observeExit!(processId);
        this.#exitWatch = { watch, instanceId, processId, admissions: 0, mayHaveApplied: false };
      } catch { /* An unavailable observer cannot prevent an authorized exit. */ }
    }
    const owner = this.#exitWatch;
    if (!owner) return game.call('game.exit', '1', query, signal);
    owner.admissions++;
    try {
      await owner.watch.ready;
      this.#checkOpen(signal);
      const accepted = await game.call('game.exit', '1', query, signal);
      owner.mayHaveApplied = true;
      return accepted;
    } catch (error) {
      if (error instanceof GameClientError && error.mayHaveApplied) owner.mayHaveApplied = true;
      throw error;
    } finally {
      if (--owner.admissions === 0 && !owner.mayHaveApplied) {
        // Keep the slot until the private pipes and child actually close.
        void owner.watch.close().then(() => {
          if (this.#exitWatch === owner && owner.admissions === 0 && !owner.mayHaveApplied) this.#exitWatch = undefined;
        });
      }
    }
  }

  async #retainedExitObservation(lookup: Extract<OperationCapture['lookup'], { kind: 'gameExitFound' }>, signal: AbortSignal) {
    const owner = this.#exitWatch;
    const exit = lookup.record;
    // Discovery supplies only a candidate PID. The authenticated, durable
    // operation supplies the instance and creation time that prove attribution.
    if (!owner || !exit?.nativeHost || exit.receipt.submissionKnowledge === 'notSubmitted' ||
        exit.sourceContext.instanceId !== owner.instanceId || exit.nativeHost.processId !== owner.processId ||
        exit.nativeHost.creationTime !== owner.watch.creationTime) return undefined;
    const observedNow = lookup.processObservation;
    if (observedNow?.state === 'exited' && observedNow.exitCode !== null) return undefined;
    if (!owner.watch.observation && observedNow?.state === 'gone' && !signal.aborted) {
      // The read-only handle can close just before its child-close event is
      // delivered. Join that bounded handoff using the original query deadline.
      let abort!: () => void;
      const cancelled = new Promise<void>(resolve => { abort = resolve; });
      const timer = setTimeout(abort, 150);
      signal.addEventListener('abort', abort, { once: true });
      try { await Promise.race([owner.watch.done, cancelled]); }
      finally { clearTimeout(timer); signal.removeEventListener('abort', abort); }
    }
    return owner.watch.observation;
  }

  async #stopDecision(query: TaskStopDecisionQuery, signal: AbortSignal): Promise<unknown> {
    if ((query.source ?? 'live') === 'live' || this.#hasLiveRoute()) {
      const { value, instanceId } = await this.#callLive('tasks.stop.get', '1', { ...query }, signal);
      return requireStopDecisionLookup(query, value, {
        environment: this.selection.environment, instanceId,
        ...(query.source === 'history' ? { access: 'activeAuthority' as const } : {}),
      });
    }
    const capture = await this.#readTaskHistory({ kind: 'taskStopDecision', ...copyStopSelector(query) }, signal);
    return offlineStopLookup(query, capture, (this.dependencies.now ?? Date.now)());
  }

  #hasLiveRoute(): boolean {
    return this.#gameClosing === undefined && (this.#game !== undefined && !this.#game.usage.closed || this.#attemptState === 'pending');
  }

  #historyRequest<const Q extends NativeHistoryQueryV3>(query: Q) {
    const reader = this.dependencies.historyReader;
    if (!reader) throw new GameClientError('HISTORY_READER_UNAVAILABLE', '此连接没有由固定发行入口提供的历史读取依赖。');
    const expected = this.#subject;
    const request: NativeHistoryRequestV3 & { query: Q } = { formatVersion: 3, environmentId: this.selection.environment,
      profileId: this.selection.profile, expectedAuthorityEpoch: expected?.authorityEpoch ?? null,
      expectedGrantEpoch: expected?.grantEpoch ?? null, expectedProfileInstanceId: expected?.profileInstanceId ?? null,
      query };
    return { reader, request };
  }

  #readTaskHistory(query: NativeHistoryQueryV3, signal: AbortSignal) {
    return this.#withHistoryDeadline(signal, async (waiting, deadline) => {
      const { reader, request } = this.#historyRequest(query);
      const value = await reader.read(structuredClone(request), waiting, deadline);
      this.#checkOpen(waiting);
      const capture = requireTaskCapture(value, request);
      this.#bind(capture);
      return capture;
    });
  }

  // The native read and any permitted handoff share one deadline. Wait for real I/O to settle.
  async #withHistoryDeadline<T>(signal: AbortSignal, read: (waiting: AbortSignal, deadline: number) => Promise<T>): Promise<T> {
    const deadline = performance.now() + 5000;
    const timeout = new AbortController();
    const timer = setTimeout(() => timeout.abort(), Math.max(0, deadline - performance.now()));
    const waiting = AbortSignal.any([signal, timeout.signal]);
    try {
      const result = await read(waiting, deadline);
      this.#checkOpen(waiting);
      return result;
    } catch (error) {
      if (timeout.signal.aborted && !signal.aborted) throw new GameClientError('HISTORY_TIMEOUT', '历史读取期限已到。');
      throw error;
    } finally { clearTimeout(timer); }
  }

  #checkOpen(signal: AbortSignal): void {
    if (this.#closed || signal.aborted) throw new GameClientError('CANCELLED', '本次等待已取消。');
  }

  #assertSubject(subject: ConnectionSubject): void {
    const httpGrant = this.dependencies.httpGrant;
    if (subject.environmentId !== this.selection.environment || subject.profileId !== this.selection.profile
      || httpGrant && (httpGrant.profileInstanceId !== subject.profileInstanceId || httpGrant.grantEpoch !== subject.grantEpoch)
      || this.#subject && !sameSubject(this.#subject, subject))
      throw new GameClientError('SUBJECT_CHANGED', '连接授权主体已改变，请重新建立客户端会话。');
  }

  #bind(subject: ConnectionSubject): void {
    this.#assertSubject(subject);
    if (!this.#subject)
      this.#subject = Object.freeze({ environmentId: subject.environmentId, profileId: subject.profileId,
        authorityEpoch: subject.authorityEpoch, grantEpoch: subject.grantEpoch,
        profileInstanceId: subject.profileInstanceId });
  }

  async #live(signal: AbortSignal, retryUnavailableEndpoint = true, prepared?: PipeConnection): Promise<LiveGameConnection> {
    this.#checkOpen(signal);
    // Discovery/authentication belongs to this Host session. Cancelling one
    // consumer must not cancel its siblings or poison the one shared attempt.
    const lifetime = this.#lifetime.signal;
    // An offline subject pins the grant, not a game instance. Only a later explicit live call can retry a missing endpoint.
    if (!this.#attempt || (retryUnavailableEndpoint && this.#attemptState === 'missing')) {
      let missingCode = 'GAME_UNAVAILABLE';
      this.#attemptState = 'pending';
      this.#attempt = (async () => {
        const connection = prepared ?? await (this.dependencies.discover ?? discoverConnection)(this.selection);
        this.#checkOpen(lifetime);
        this.#assertSubject(connection);
        missingCode = 'GAME_ENDPOINT_MISSING';
        const connect = this.dependencies.connect ?? ((value, stop, notify) => NamedPipeGameClient.connect(value, undefined, stop, notify));
        const game = await connect(connection, lifetime, reason => this.#notifyClosing(reason));
        try {
          this.#checkOpen(lifetime);
          if (!sameSubject(connection, game.connection))
            throw new GameClientError('SUBJECT_CHANGED', '实际连接授权主体与发现记录不符。');
          if (connection.instanceId !== game.connection.instanceId || connection.processId !== game.connection.processId ||
              connection.coreManifestSha256 !== game.connection.coreManifestSha256)
            throw new GameClientError('INSTANCE_CHANGED', '实际连接与发现的游戏实例或发行不符，请重新确认目标。');
          this.#bind(game.connection);
        }
        catch (error) {
          this.#admissionClose = Promise.resolve().then(() => game.close());
          await this.#admissionClose;
          throw error;
        }
        this.#game = game;
        return game;
      })().then(game => {
        this.#attemptState = 'settled';
        return game;
      }, (error: unknown) => {
        this.#attemptState = error instanceof GameClientError && error.code === missingCode ? 'missing' : 'settled';
        throw error;
      });
    }
    // Keep this consumer's credit until the actual shared IO settles. Its own
    // cancellation/deadline still prevents a later RPC, including generic reads.
    try { return await this.#attempt; }
    finally { this.#checkOpen(signal); }
  }

  async #callLive(id: string, revision: string, args: unknown, signal: AbortSignal, retryMissing = true) {
    const game = await this.#live(signal, retryMissing);
    this.#checkOpen(signal);
    const value = await game.call(id, revision, args, signal);
    // A late cancellation invalidates a read. A confirmed write still needs its receipt.
    if (productCapability(id, revision)?.effect === 'read') this.#checkOpen(signal);
    return { value, instanceId: game.connection.instanceId };
  }

  async #queryLive(query: OperationQueryV3, signal: AbortSignal): Promise<unknown> {
    const { value, instanceId } = await this.#callLive('operations.get', operationLookupRevision,
      { ...query, selector: copySelector(query.selector) }, signal, query.source !== 'history');
    return requireOperationLookup(query, value, { environment: this.selection.environment, instanceId,
      ...((query.source ?? 'live') === 'history' ? { access: 'activeAuthority' as const } : {}) });
  }

  close(): Promise<void> {
    this.#closed = true;
    this.#closingListeners = undefined;
    this.#lifetime.abort();
    return this.#closing ??= (async () => {
      const live = this.#attempt?.then(game => game.close(), () => this.#admissionClose);
      const results = await Promise.allSettled([live, (async () => this.dependencies.historyReader?.close())(),
        this.#exitWatch?.watch.close(), this.dependencies.launch?.waitForIdle()]);
      const failed = results.find(result => result.status === 'rejected');
      if (failed) throw failed.reason;
    })();
  }
}
