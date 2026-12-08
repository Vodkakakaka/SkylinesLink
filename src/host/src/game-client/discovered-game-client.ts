import { discoverConnection, type DiscoverySelection } from './discovery.ts';
import { NamedPipeGameClient, type PipeConnection } from './named-pipe-client.ts';
import { GameClientError, type GameClient, type GameClosing } from './game-client.ts';
import { capabilities, requireContract, schemaIds, type OperationQueryV3, type TaskGoalQuery, type TaskGoalReviseQuery, type TaskStopDecisionQuery,
  type TaskStopSelector, type NativeHistoryRequestV3, type NativeHistoryQueryV3, type ModuleRuntimeQuery, type TaskSubmissionDecisionQuery,
  type GameExitQuery, type GameLaunchQuery, type GameLaunchReceiptQuery,
  } from '@skylineslink/contracts';
import type { HistoryReader } from './history-reader.ts';
import { offlineLookup, requireOperationCapture, requireOperationLookup, sameSubject, copySelector, operationLookupRevision,
  type ConnectionSubject, type OperationCapture, type OperationHistoryRequest } from './history-result.ts';
import { copyStopSelector, requireStopResult, requireStopDecisionLookup, offlineStopLookup } from './task-stop-result.ts';
import { requireTaskCapture } from './mixed-history-result.ts';
import { copyModuleRuntimeQuery, requireModuleRuntimePage } from './module-runtime-result.ts';
import { requireCityOverview } from './city-overview-result.ts';
import { requireSimulationProgress } from './simulation-progress-result.ts';
import { requireMilestoneState } from './milestone-state-result.ts';
import { requireProgression } from './progression-result.ts';
import { copyDevelopmentNodeQuery, requireDevelopmentNodePage } from './development-node-result.ts';
import { copyBuildingInspectionQuery, requireBuildingInspection } from './building-inspection-result.ts';
import { readObjectNameQuery, requireObjectNameResult } from './object-name-result.ts';
import { clonePlacementAssetsQuery, copyPlacementAssetsQuery, requirePlacementAssetsPage } from './placement-assets-result.ts';
import { cloneBuildingPlacementQuery, readBuildingPlacementQuery, requireBuildingPlacementPreflight } from './building-placement-result.ts';
import { cloneBuildingDefinitionQuery, readBuildingDefinitionQuery, requireBuildingDefinitionResult,
  readBuildingRelocationQuery, requireBuildingRelocationResult, readBuildingUpgradeQuery, requireBuildingUpgradeDefinition } from './building-definition-result.ts';
import { readRoadDefinitionQuery, requireRoadDefinitionResult } from './road-definition-result.ts';
import { cloneEntityQuery, entityReadBinding, readEntityQuery, requireEntityReadResult } from './entity-read-result.ts';
import { requireTaskList } from './task-list-result.ts';
import { copyTaskSubmissionQuery, offlineTaskCreationLookup, offlineTaskRevisionDecision, requireTaskCreationLookup,
  requireTaskRevisionDecision } from './task-submission-result.ts';
import { copyTaskGoalQuery, offlineTaskGoalLookup, requireTaskGoalLookup } from './task-goal-result.ts';
import { isTaskGoalWindow } from './task-goal-window.ts';
import { isMenuScopedRead, requireMenuReadScope } from './read-scope.ts';
import type { ExitProcessWatch } from './exit-process-watch.ts';
import type { GameLaunchClient } from './game-launch-client.ts';

const launchStart = capabilities.find(capability => capability.id === 'game.launch')!;
const launchReceipt = capabilities.find(capability => capability.id === 'game.launch.get')!;
const launchPresentation = capabilities.find(capability => capability.id === 'game.launch.presentation.get')!;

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
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, { requestId }, combined);
      this.#checkOpen(combined);
      const release = id === 'game.launch.release';
      requireContract(release ? schemaIds.GameLaunchReleaseResult : schemaIds.GameLaunchPresentationResult, result);
      if ((result as GameLaunchReceiptQuery).requestId !== requestId)
        throw new GameClientError('INVALID_RESPONSE', '回包与本次启动请求不符。', release);
      return result;
    }
    const entityBinding = entityReadBinding(id, revision);
    if (entityBinding) {
      const query = readEntityQuery(entityBinding, args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, cloneEntityQuery(query), combined);
      this.#checkOpen(combined);
      return requireEntityReadResult(entityBinding, query, result, game.connection.instanceId);
    }
    if (id === 'progression.development.list' && revision === '1') {
      const query = copyDevelopmentNodeQuery(args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, { ...query, scope: { ...query.scope } }, combined);
      this.#checkOpen(combined);
      return requireDevelopmentNodePage(query, result, game.connection.instanceId);
    }
    if (id === 'buildings.inspect' && revision === '2') {
      const query = copyBuildingInspectionQuery(args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, copyBuildingInspectionQuery(query), combined);
      this.#checkOpen(combined);
      return requireBuildingInspection(query, result, game.connection.instanceId);
    }
    if (id === 'buildings.placement.definition.get' && revision === '5') {
      const query = readBuildingDefinitionQuery(args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, cloneBuildingDefinitionQuery(query), combined);
      this.#checkOpen(combined);
      return requireBuildingDefinitionResult(query, result, game.connection.instanceId);
    }
    if (id === 'buildings.relocation.definition.get' && revision === '2') {
      const query = readBuildingRelocationQuery(args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, structuredClone(query), combined);
      this.#checkOpen(combined);
      return requireBuildingRelocationResult(query, result, game.connection.instanceId);
    }
    if (id === 'buildings.upgrades.definition.get' && revision === '13') {
      const query = readBuildingUpgradeQuery(args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, structuredClone(query), combined);
      this.#checkOpen(combined);
      return requireBuildingUpgradeDefinition(query, result, game.connection.instanceId);
    }
    if (id === 'network.road.definition.get' && revision === '17') {
      const query = readRoadDefinitionQuery(args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, structuredClone(query), combined);
      this.#checkOpen(combined);
      return requireRoadDefinitionResult(query, result, game.connection.instanceId);
    }
    if (id === 'buildings.placement.preflight' && revision === '2') {
      const query = readBuildingPlacementQuery(args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, cloneBuildingPlacementQuery(query), combined);
      this.#checkOpen(combined);
      return requireBuildingPlacementPreflight(query, result, game.connection.instanceId);
    }
    if (id === 'assets.placement.list' && revision === '2') {
      const query = copyPlacementAssetsQuery(args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, clonePlacementAssetsQuery(query), combined);
      this.#checkOpen(combined);
      return requirePlacementAssetsPage(query, result, game.connection.instanceId);
    }
    if (id === 'objects.name.get' && revision === '2') {
      const query = readObjectNameQuery(args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, { scope: { ...query.scope }, object: { ...query.object } }, combined);
      this.#checkOpen(combined);
      return requireObjectNameResult(query, result, game.connection.instanceId);
    }
    const cityOverview = id === 'city.overview' && revision === '2';
    const simulationProgress = id === 'simulation.progress.get' && revision === '3';
    const milestones = id === 'milestones.get' && revision === '1';
    const progression = id === 'progression.get' && revision === '2';
    if (cityOverview || simulationProgress || milestones || progression) {
      requireContract(schemaIds.Empty, args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, {}, combined);
      this.#checkOpen(combined);
      if (cityOverview) return requireCityOverview(result, game.connection.instanceId);
      if (simulationProgress) return requireSimulationProgress(result, game.connection.instanceId);
      if (milestones) return requireMilestoneState(result, game.connection.instanceId);
      return requireProgression(result, game.connection.instanceId);
    }
    if (id === 'system.modules.get' && revision === '1') {
      requireContract(schemaIds.ModuleRuntimeQuery, args);
      const query = copyModuleRuntimeQuery(args as ModuleRuntimeQuery);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, copyModuleRuntimeQuery(query), combined);
      this.#checkOpen(combined);
      return requireModuleRuntimePage(query, result, game.connection.instanceId);
    }
    if (id === 'tasks.stop' && revision === '1') {
      requireContract(schemaIds.TaskStopQuery, args);
      const query = copyStopSelector(args as TaskStopSelector);
      const game = await this.#live(combined); this.#checkOpen(combined);
      return requireStopResult(query, await game.call(id, revision, copyStopSelector(query), combined));
    }
    if (id === 'tasks.list' && revision === '2') {
      requireContract(schemaIds.Empty, args);
      const game = await this.#live(combined); this.#checkOpen(combined);
      const result = await game.call(id, revision, {}, combined);
      this.#checkOpen(combined);
      return requireTaskList(result, game.connection.instanceId);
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
      const game = await this.#live(combined); this.#checkOpen(combined);
      const value = await game.call(id, revision, copyTaskSubmissionQuery(query), combined);
      const expected = {
        environment: this.selection.environment, instanceId: game.connection.instanceId,
        ...(query.source === 'history' ? { access: 'activeAuthority' as const } : {}),
      };
      this.#checkOpen(combined);
      return createLookup ? requireTaskCreationLookup(query, value, expected) : requireTaskRevisionDecision(query, value, expected);
    }
    if (id === 'tasks.goal.revise' && revision === '1') {
      requireContract(schemaIds.TaskGoalReviseQuery, args);
      const input = args as TaskGoalReviseQuery;
      const { taskId, expectedGoalRevision, expectedControlVersion } = input;
      const query = { submissionKey: { ...input.submissionKey } };
      const game = await this.#live(combined); this.#checkOpen(combined);
      const value = await game.call(id, revision, { ...input, submissionKey: { ...query.submissionKey } }, combined);
      return requireTaskRevisionDecision(query, value, { instanceId: game.connection.instanceId,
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
      const game = await this.#live(combined); this.#checkOpen(combined);
      const page = await game.call(id, revision, copyTaskGoalQuery(query), combined);
      this.#checkOpen(combined);
      return requireTaskGoalLookup(query, page, { instanceId: game.connection.instanceId,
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
      const game = await this.#live(combined);
      const response = game.call(id, revision, args, combined);
      const menuScoped = isMenuScopedRead(id, revision);
      const resourceSample = id === 'system.resources.get' && revision === '1';
      if (!menuScoped && !resourceSample) return response;
      const result = await response;
      this.#checkOpen(combined);
      if (menuScoped) requireMenuReadScope(result, game.connection.instanceId);
      else if ((result as { instanceId?: string } | null)?.instanceId !== game.connection.instanceId)
        throw new GameClientError('INVALID_GAME_RESULT', '资源读数与已认证的游戏实例不符。');
      return result;
    }
    requireContract(schemaIds.OperationQueryV3, args);
    const input = args as OperationQueryV3;
    const selector = copySelector(input.selector);
    const query: OperationQueryV3 = input.source === undefined ? { selector } : { selector, source: input.source };
    if ((query.source ?? 'live') === 'live') return this.#queryLive(query, combined);
    // One deadline covers Native capture and the single definite-busy live route.
    const deadline = performance.now() + 5000;
    const timeout = new AbortController();
    const timer = setTimeout(() => timeout.abort(), Math.max(0, deadline - performance.now()));
    const waiting = AbortSignal.any([combined, timeout.signal]);
    try {
      // A request that chose live never changes to disk after that call fails.
      if (this.#hasLiveRoute()) return await this.#queryLive(query, waiting);
      const reader = this.dependencies.historyReader;
      if (!reader) throw new GameClientError('HISTORY_READER_UNAVAILABLE', '此连接没有由固定发行入口提供的历史读取依赖。');
      const expected = this.#subject;
      const request: OperationHistoryRequest = { formatVersion: 3, environmentId: this.selection.environment,
        profileId: this.selection.profile, expectedAuthorityEpoch: expected?.authorityEpoch ?? null,
        expectedGrantEpoch: expected?.grantEpoch ?? null, expectedProfileInstanceId: expected?.profileInstanceId ?? null,
        query: { kind: 'operation', selector: copySelector(query.selector) } };
      let capture;
      try {
        capture = await reader.read({ ...request, query: { kind: 'operation', selector: copySelector(query.selector) } }, waiting, deadline);
      } catch (error) {
        if (this.#gameClosing || !(error instanceof GameClientError) || error.code !== 'HISTORY_AUTHORITY_BUSY') throw error;
        this.#checkOpen(waiting);
        // History uses the existing connection attempt when one has already been made.
        return await this.#queryLive(query, waiting);
      }
      this.#checkOpen(waiting);
      const checked = requireOperationCapture(capture, request);
      this.#bind(checked);
      const exit = checked.lookup.kind === 'gameExitFound' ? checked.lookup : undefined;
      const retained = this.#exitWatch && exit ? await this.#retainedExitObservation(exit, waiting) : undefined;
      this.#checkOpen(waiting);
      return offlineLookup(retained && exit ? { ...checked, lookup: { ...exit, processObservation: retained } } : checked, (this.dependencies.now ?? Date.now)());
    } catch (error) {
      if (timeout.signal.aborted && !combined.aborted) throw new GameClientError('HISTORY_TIMEOUT', '历史读取期限已到。');
      throw error;
    } finally { clearTimeout(timer); }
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
      const game = await this.#live(signal); this.#checkOpen(signal);
      return requireStopDecisionLookup(query, await game.call('tasks.stop.get', '1', { ...query }, signal), {
        environment: this.selection.environment, instanceId: game.connection.instanceId,
        ...(query.source === 'history' ? { access: 'activeAuthority' as const } : {}),
      });
    }
    const capture = await this.#readTaskHistory({ kind: 'taskStopDecision', ...copyStopSelector(query) }, signal);
    return offlineStopLookup(query, capture, (this.dependencies.now ?? Date.now)());
  }

  #hasLiveRoute(): boolean {
    return this.#gameClosing === undefined && (this.#game !== undefined && !this.#game.usage.closed || this.#attemptState === 'pending');
  }

  async #readTaskHistory(query: NativeHistoryQueryV3, signal: AbortSignal) {
    const reader = this.dependencies.historyReader;
    if (!reader) throw new GameClientError('HISTORY_READER_UNAVAILABLE', '此连接没有固定发行入口的Task历史读取依赖。');
    const deadline = performance.now() + 5000;
    const timeout = new AbortController();
    const timer = setTimeout(() => timeout.abort(), Math.max(0, deadline - performance.now()));
    const waiting = AbortSignal.any([signal, timeout.signal]);
    try {
      const expected = this.#subject;
      const request: NativeHistoryRequestV3 = { formatVersion: 3, environmentId: this.selection.environment,
        profileId: this.selection.profile, expectedAuthorityEpoch: expected?.authorityEpoch ?? null,
        expectedGrantEpoch: expected?.grantEpoch ?? null, expectedProfileInstanceId: expected?.profileInstanceId ?? null,
        query };
      const capture = requireTaskCapture(await reader.read({ ...request, query: structuredClone(query) }, waiting, deadline), request);
      this.#checkOpen(waiting); this.#bind(capture);
      return capture;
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
    if (!this.#attempt || (retryUnavailableEndpoint && this.#attemptState === 'missing' && !this.#subject)) {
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

  async #queryLive(query: OperationQueryV3, signal: AbortSignal): Promise<unknown> {
    const game = await this.#live(signal, query.source !== 'history');
    this.#checkOpen(signal);
    const value = await game.call('operations.get', operationLookupRevision, { ...query, selector: copySelector(query.selector) }, signal);
    return requireOperationLookup(query, value, { environment: this.selection.environment, instanceId: game.connection.instanceId,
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
