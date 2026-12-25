import {
  schemaIds,
  type OperationSelector, type OperationQueryV3, type SaveCreateResult,
  type SaveOverwriteRecoveryQuery, type SaveOverwriteRecoveryResult, type SimulationAdvanceQuery,
  type SimulationAdvanceCancelQuery, type SimulationAdvanceCancelResult, type SimulationSpeedQuery,
  type TaskCreateQuery, type TaskCreateResult, type TaskGoalQuery, type TaskGoalReviseQuery,
  type TaskStopSelector, type TaskSubmissionDecisionQuery,
  type TaskWriteContext, type TaskWriteContextQuery,
} from '@skylineslink/contracts';
import { copySelector, requireOperationLookup, operationLookupRevision } from './game-client/history-result.ts';
import { productCapabilities, type Capability } from './catalog/catalog.ts';
import { GameClientError, type GameClient } from './game-client/game-client.ts';
import { probeLimits, validateLimits, type TransportLimits } from './shared/limits.ts';
import { LocalReads } from './guidance/local-reads.ts';
import { productVersion as defaultProductVersion } from './shared/identity.ts';
import { ControlClassifier, LaneBudget, type RequestId, type RequestLifecycle } from './shared/control-admission.ts';
import { copyStopSelector, requireStopResult, requireStopDecisionLookup } from './game-client/task-stop-result.ts';
import { copyTaskSubmissionQuery, requireTaskCreationLookup, requireTaskRevisionDecision } from './game-client/task-submission-result.ts';
import { copyTaskGoalQuery, requireTaskGoalLookup } from './game-client/task-goal-result.ts';
import { isTaskGoalWindow } from './game-client/task-goal-window.ts';
import { bindGameRead } from './game-client/game-read.ts';

export interface HostOptions {
  game: GameClient;
  capabilities?: readonly Capability[];
  limits?: TransportLimits;
  productVersion?: string;
  workBudget?: WorkBudget;
  lifecycle?: RequestLifecycle;
  historyOnly?: () => boolean;
}

export class WorkBudget {
  #lanes: LaneBudget;
  #idleWaiters = new Set<() => void>();
  readonly maximum: number;
  constructor(maximum: number) {
    if (!Number.isSafeInteger(maximum) || maximum < 1) throw new Error('工作额度必须为有限正整数。');
    this.maximum = maximum;
    this.#lanes = new LaneBudget(maximum);
  }
  get active(): number { return this.#lanes.active; }
  acquire(controlKey?: string): () => void {
    const release = this.#lanes.acquire(controlKey);
    let released = false;
    return () => { if (!released) { released = true; release(); if (this.active === 0) { for (const wake of this.#idleWaiters) wake(); this.#idleWaiters.clear(); } } };
  }
  waitIdle(): Promise<void> { return this.active === 0 ? Promise.resolve() : new Promise((resolve) => this.#idleWaiters.add(resolve)); }
}

function failure(code: string, message: string, mayHaveApplied: boolean | undefined, operationId?: string, selector?: OperationSelector, source?: 'live' | 'history', taskSelector?: TaskStopSelector) {
  return { error: { code, message, ...(mayHaveApplied === undefined ? {} : { mayHaveApplied }), ...(operationId ? { operationId } : {}), ...(selector ? { selector } : {}), ...(taskSelector ? { taskSelector } : {}), ...(source ? { source } : {}) } };
}

interface ToolInvocation {
  mcpReq: { id: RequestId; signal: AbortSignal };
  http?: { authInfo?: { scopes: string[] } };
}

export function createToolHandlers<Result>(options: Omit<HostOptions, 'game'> & { game: Pick<GameClient, 'call' | 'instanceId'> },
  present: (body: Record<string, unknown>, isError: boolean, capability: Capability, limits: TransportLimits) => Result) {
  const limits = options.limits ?? probeLimits;
  validateLimits(limits);
  const work = options.workBudget ?? new WorkBudget(limits.activeRequests);
  const productVersion = options.productVersion ?? defaultProductVersion;
  const catalog = options.capabilities ?? productCapabilities;
  const classifier = new ControlClassifier(catalog);
  const localReads = new LocalReads(catalog, productVersion);
  return (capability: Capability) => {
    const localRead = localReads.resolve(capability);
    const writing = capability.effect === 'write';
    const gameRead = !writing && !localRead ? bindGameRead(capability) : undefined;
    const method = capability.id + '@' + capability.schemaRevision;
    const launchReceipt = capability.id === 'game.launch.get';
    const permission = writing || launchReceipt || capability.id === 'game.launch.presentation.get' ? 'control' : 'read';
    const returnsReceipt = writing && capability.outputId === schemaIds.SaveCreateResult;
    const lookup = method === 'operations.get@' + operationLookupRevision;
    const selectedWrite = method === 'saves.overwrite.recover@1' || method === 'simulation.advance.cancel@1';
    const stop = method === 'tasks.stop@1';
    const stopRead = method === 'tasks.stop.get@1';
    const create = method === 'tasks.create@1';
    const creationRead = method === 'tasks.create.get@2';
    const revisionRead = method === 'tasks.goal.revise.get@1';

    return async (args: Record<string, unknown>, { mcpReq, http }: ToolInvocation): Promise<Result> => {
      const { id, signal } = mcpReq;
      let release: (() => void) | undefined;
      let operationId: string | undefined;
      let selector: OperationSelector | undefined;
      let source: 'live' | 'history' | undefined;
      let taskSelector: TaskStopSelector | undefined;
      let submitted = false;
      const fail = (code: string, message: string, mayHaveApplied?: boolean) =>
        present(failure(code, message, mayHaveApplied, operationId, selector, source, taskSelector), true, capability, limits);

      options.lifecycle?.handlerStarted(id, signal);
      try {
        // Keep just the original identity needed for a receipt or an interrupted wait.
        const revision = method === 'tasks.goal.revise@1' ? args as TaskGoalReviseQuery : undefined;
        const target = revision && { taskId: revision.taskId, expectedGoalRevision: revision.expectedGoalRevision,
          expectedControlVersion: revision.expectedControlVersion };
        const taskContext = method === 'tasks.context.issue@1' ? { ...args as TaskWriteContextQuery } : undefined;
        const decision = creationRead || revisionRead ? copyTaskSubmissionQuery(args as TaskSubmissionDecisionQuery) : undefined;
        const goal = method === 'tasks.goal.get@1' ? copyTaskGoalQuery(args as TaskGoalQuery) : undefined;
        const key = returnsReceipt || create || revision
          ? { ...(args as SaveCreateResult | TaskCreateQuery | TaskGoalReviseQuery).submissionKey } : decision?.submissionKey;
        if (lookup) {
          selector = copySelector((args as OperationQueryV3).selector);
          if (selector.kind === 'operationId') operationId = selector.operationId;
          source = (args as OperationQueryV3).source ?? 'live';
        } else if (selectedWrite) {
          operationId = (args as SaveOverwriteRecoveryQuery | SimulationAdvanceCancelQuery).operationId;
          selector = { kind: 'operationId', operationId };
          source = 'live';
        } else if (stop || stopRead) {
          taskSelector = copyStopSelector(args as TaskStopSelector);
          source = stopRead && args.source === 'history' ? 'history' : 'live';
        } else if (key || goal) {
          if (key) selector = { kind: 'submissionKey', submissionKey: key };
          if (returnsReceipt || decision || goal) source = decision?.source ?? goal?.source ?? 'live';
        }

        if (http && !localRead) {
          if (!http.authInfo?.scopes.includes(permission))
            return fail('UNAUTHORIZED', '当前连接没有相应权限。');
          if (options.historyOnly?.() && !launchReceipt && (writing || source !== 'history'))
            return fail('HOST_DRAINING', '游戏正在退出，当前连接只接受启动回执与已发布历史查询。', writing ? false : undefined);
        }
        if (goal && !isTaskGoalWindow(goal.selector)) throw new GameClientError('INVALID_ARGUMENT', '任务目标分页窗口超出字段范围。');
        if (method === 'simulation.speed.set@1' && ![0, 1, 2, 4].includes((args as SimulationSpeedQuery).speed))
          throw new GameClientError('INVALID_ARGUMENT', '模拟档位须为暂停、1×、2× 或 4×。');
        if (method === 'simulation.advance@1' && ![1, 2, 4].includes((args as SimulationAdvanceQuery).speed))
          throw new GameClientError('INVALID_ARGUMENT', '推进档位须为 1×、2× 或 4×。');
        signal.throwIfAborted();
        release = work.acquire(classifier.capability(capability.id, capability.schemaRevision, args));
        if (localRead) {
          const result = localRead(args);
          signal.throwIfAborted();
          if (!capability.validateOutput(result).valid)
            return fail('INVALID_LOCAL_RESULT', 'Bundled product data did not satisfy its declared contract.');
          return present(result as Record<string, unknown>, false, capability, limits);
        }
        if (gameRead) {
          const result = await gameRead(options.game, args, signal);
          return present(result as Record<string, unknown>, false, capability, limits);
        }

        // Connection discovery may suspend before encoding a nested build, task or save request.
        const request = structuredClone(args);
        submitted = true;
        const result = await options.game.call(capability.id, capability.schemaRevision, request, signal);
        if (writing && !returnsReceipt && !selectedWrite && typeof result === 'object' && result !== null &&
            'operationId' in result && typeof result.operationId === 'string' && result.operationId.length <= 128)
          operationId = result.operationId;

        if (goal) requireTaskGoalLookup(goal, result);
        else if (decision) {
          if (creationRead) requireTaskCreationLookup(decision, result);
          else requireTaskRevisionDecision(decision, result);
        } else if (target && key) requireTaskRevisionDecision({ submissionKey: key }, result, { target });
        else if (taskSelector) {
          if (stop) requireStopResult(taskSelector, result);
          else requireStopDecisionLookup({ ...taskSelector, source: source ?? 'live' }, result);
        } else if (lookup && selector) {
          const body = requireOperationLookup({ selector, source: source ?? 'live' }, result).result;
          if (body.kind === 'history') {
            if ('record' in body.lookup) operationId = body.lookup.record.operationId;
          } else if ('operationId' in body.lookup) operationId = body.lookup.operationId;
        } else if (!capability.validateOutput(result).valid)
          return fail('INVALID_GAME_RESULT', '游戏返回结果未满足契约，请按原身份查询操作状态。', writing ? true : undefined);
        else if (selectedWrite && (result as SaveOverwriteRecoveryResult | SimulationAdvanceCancelResult).operationId !== operationId)
          throw new GameClientError('INVALID_GAME_RESULT', '写入回执与原操作 ID 不符。', true);
        else if (taskContext) {
          const issued = result as TaskWriteContext;
          const instanceId = options.game.instanceId;
          if (issued.instanceId !== taskContext.instanceId || issued.generation !== taskContext.generation ||
              instanceId !== undefined && issued.instanceId !== instanceId)
            throw new GameClientError('INVALID_GAME_RESULT', '写入上下文与请求的游戏实例或加载代次不符。');
        } else if ((create || returnsReceipt) && key) {
          const echoed = (result as TaskCreateResult | SaveCreateResult).submissionKey;
          if (echoed.writeContextId !== key.writeContextId || echoed.requestId !== key.requestId)
            throw new GameClientError('INVALID_GAME_RESULT', '受理回执与原提交键不符。', true);
          if (returnsReceipt) operationId = (result as SaveCreateResult).operationId;
        }
        return present(result as Record<string, unknown>, false, capability, limits);
      } catch (error) {
        if (error instanceof GameClientError)
          return fail(error.code, lookup ? error.message + ' 本次读取未确认原操作结果。' : error.message, writing ? error.mayHaveApplied : undefined);
        if (signal.aborted) return localRead ? fail('CANCELLED', 'The public product-data read was cancelled.')
          : fail('CANCELLED', '本次等待已取消，已受理操作仍须按原身份查询。', writing ? submitted : undefined);
        if (localRead) return fail('LOCAL_READ_FAILURE', 'Bundled product data could not be read within the current limits.');
        return fail('HOST_FAILURE', '连接处理未完成，请检查连接状态并查询原操作。', writing ? submitted : undefined);
      } finally {
        release?.();
        options.lifecycle?.handlerDone(id, signal);
      }
    };
  };
}
