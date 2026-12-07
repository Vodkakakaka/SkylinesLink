import {
  McpServer,
  fromJsonSchema,
  type JsonSchemaType,
  type jsonSchemaValidator,
  type CallToolResult,
  type RequestId,
} from '@modelcontextprotocol/server';
import type { AutosaveSettingsQuery, CapabilityDescription, LocalSaveFingerprintQuery, LocalSaveFingerprintResult, SaveListQuery, SaveListResultV4, NewGameMapListQuery, NewGameMapListResult, NewGameQuery, OperationSelector, OperationQueryV3, SaveContinueQuery, SaveCreateQueryV3, SaveCreateResult, SaveOverwriteQueryV2, SaveOverwriteRecoveryQuery, SaveOverwriteRecoveryResult, SaveReopenQueryV5, SimulationSpeedQuery, TaskCreateQuery, TaskCreateResult, TaskGoalQuery, TaskGoalReviseQuery, TaskSubmissionDecisionQuery,
  SimulationAdvanceQuery, SimulationAdvanceCancelQuery, SimulationAdvanceCancelResult, MilestoneCloseQuery, LandPurchaseQuery, LandQuery, LandStateV2, DevelopmentUnlockQuery, DevelopmentNodeQuery, TaskResumeQuery, TaskResumeEvidenceV6, TaskWriteContext, TaskWriteContextQuery, ContinueGameResultV6, GameExitQuery, RoadBuildQuery, RoadZoningCommitQueryV2, BuildingBuildQuery, BuildingRelocationWriteQuery, FixedUpgradeInstallQueryV2, ZonePaintCommitQuery, ZoneLotsQuery, ZoneLotsResult, ZoneLotAssetsQuery, ZoneLotAssetsResult } from '@skylineslink/contracts';
import { copySelector, requireOperationLookup, operationLookupRevision } from '../game-client/history-result.ts';
import { productCapabilities, type Capability } from '../catalog/catalog.ts';
import { GameClientError, type GameClient } from '../game-client/game-client.ts';
import { measureJson } from '../shared/json-budget.ts';
import { probeLimits, TransportBudgetError, validateLimits, type TransportLimits } from '../shared/limits.ts';
import { LocalReads } from '../guidance/local-reads.ts';
import { productVersion as defaultProductVersion } from '../shared/identity.ts';
import { ControlClassifier, LaneBudget, type RequestLifecycle } from '../shared/control-admission.ts';
import { copyStopSelector, requireStopResult, requireStopDecisionLookup } from '../game-client/task-stop-result.ts';
import { copyTaskSubmissionQuery, requireTaskCreationLookup, requireTaskRevisionDecision } from '../game-client/task-submission-result.ts';
import { copyTaskGoalQuery, requireTaskGoalLookup } from '../game-client/task-goal-result.ts';
import { isTaskGoalWindow } from '../game-client/task-goal-window.ts';
import { copyModuleRuntimeQuery, requireModuleRuntimePage } from '../game-client/module-runtime-result.ts';
import { requireCityOverview } from '../game-client/city-overview-result.ts';
import { requireSimulationProgress } from '../game-client/simulation-progress-result.ts';
import { requireMilestoneState } from '../game-client/milestone-state-result.ts';
import { requireProgression } from '../game-client/progression-result.ts';
import { copyLandQuery, requireLandState } from '../game-client/land-result.ts';
import { copyDevelopmentNodeQuery, requireDevelopmentNodePage } from '../game-client/development-node-result.ts';
import { copyBuildingInspectionQuery, requireBuildingInspection } from '../game-client/building-inspection-result.ts';
import { readObjectNameQuery, requireObjectNameResult, copyObjectNameChangeQuery } from '../game-client/object-name-result.ts';
import { clonePlacementAssetsQuery, copyPlacementAssetsQuery, requirePlacementAssetsPage } from '../game-client/placement-assets-result.ts';
import { cloneBuildingPlacementQuery, readBuildingPlacementQuery, requireBuildingPlacementPreflight } from '../game-client/building-placement-result.ts';
import { cloneBuildingDefinitionQuery, readBuildingDefinitionQuery, requireBuildingDefinitionResult,
  readBuildingRelocationQuery, requireBuildingRelocationResult, readBuildingUpgradeQuery, requireBuildingUpgradeDefinition } from '../game-client/building-definition-result.ts';
import { readRoadDefinitionQuery, requireRoadDefinitionResult } from '../game-client/road-definition-result.ts';
import { cloneEntityQuery, entityReadKind, readEntityQuery, requireEntityReadResult,
  type EntityQuery } from '../game-client/entity-read-result.ts';
import { toolAnnotations, toolPage } from './tool-pages.ts';
import type { BuildingDefinitionQueryV4, BuildingInspectionQuery, BuildingPlacementQuery, CityDemandQuery, CityDemandResult, ObjectNameQuery, PlacementAssetsQuery, ZoneLotBuildingsQuery, ZoneLotBuildingsResult } from '@skylineslink/contracts';
import { validReadScope } from '../game-client/read-scope.ts';
import type { ModuleRuntimeQuery } from '@skylineslink/contracts';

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

function schemaAdapter(schema: Capability['inputSchema'], validate: Capability['validateInput']) {
  const validator: jsonSchemaValidator = {
    getValidator<T>() {
      return (data: unknown) => {
        const checked = validate(data);
        return checked.valid
          ? { valid: true as const, data: data as T, errorMessage: undefined }
          : { valid: false as const, data: undefined, errorMessage: checked.issues.map((i) => `${i.path}: ${i.code}`).join('; ') };
      };
    },
  };
  return fromJsonSchema<Record<string, unknown>>(schema as JsonSchemaType, validator);
}

function failure(code: string, message: string, mayHaveApplied: boolean | undefined, operationId?: string, selector?: OperationSelector, source?: 'live' | 'history', taskSelector?: { taskId: string; expectedControlVersion: number }): CallToolResult {
  const error = { code, message, ...(mayHaveApplied === undefined ? {} : { mayHaveApplied }), ...(operationId ? { operationId } : {}), ...(selector ? { selector } : {}), ...(taskSelector ? { taskSelector } : {}), ...(source ? { source } : {}) };
  return { isError: true, structuredContent: { error }, content: [{ type: 'text', text: JSON.stringify({ error }) }] };
}

interface ToolInvocation {
  mcpReq: { id: RequestId; signal: AbortSignal };
  http?: { authInfo?: { scopes: string[] } };
}

export function createToolHandlers(options: HostOptions) {
  const limits = options.limits ?? probeLimits;
  validateLimits(limits);
  const work = options.workBudget ?? new WorkBudget(limits.activeRequests);
  const productVersion = options.productVersion ?? defaultProductVersion;
  const catalog = options.capabilities ?? productCapabilities;
  const classifier = new ControlClassifier(catalog);
  const localReads = new LocalReads(catalog, productVersion);
  return (capability: Capability) => {
    const localRead = localReads.resolve(capability);
    return async (args: Record<string, unknown>, context: ToolInvocation): Promise<CallToolResult> => {
      options.lifecycle?.handlerStarted(context.mcpReq.id, context.mcpReq.signal);
      let release: (() => void) | undefined;
      let operationId: string | undefined;
      let selector: OperationSelector | undefined;
      let source: 'live' | 'history' | undefined;
      const isStop = capability.id === 'tasks.stop' && capability.schemaRevision === '1';
      const isStopRead = capability.id === 'tasks.stop.get' && capability.schemaRevision === '1';
      const isTaskCreate = capability.id === 'tasks.create' && capability.schemaRevision === '1';
      const isLaunchReceipt = capability.id === 'game.launch.get' && capability.schemaRevision === '3';
      const isPresentationRead = capability.id === 'game.launch.presentation.get' && capability.schemaRevision === '1';
      const simulationSpeed = capability.id === 'simulation.speed.set' && capability.schemaRevision === '1' ? args as SimulationSpeedQuery : undefined;
      const simulationAdvance = capability.id === 'simulation.advance' && capability.schemaRevision === '1' ? args as SimulationAdvanceQuery : undefined;
      const scopedWrite = capability.schemaRevision === '1' &&
        (capability.id === 'milestones.close' || capability.id === 'progression.development.unlock' || capability.id === 'progression.land.purchase')
        ? args as MilestoneCloseQuery | DevelopmentUnlockQuery | LandPurchaseQuery : undefined;
      const nameChange = capability.id === 'objects.name.set' && capability.schemaRevision === '1'
        ? copyObjectNameChangeQuery(args) : undefined;
      const settingChange = (capability.id === 'buildings.service-policy.set' || capability.id === 'buildings.service-district.set' ||
          capability.id === 'transport.line.fare.set' || capability.id === 'transport.line.vehicle-selection.set' ||
          capability.id === 'transport.line.service.set' || capability.id === 'transport.line.vehicle-count.set' ||
          capability.id === 'transport.line.delete' || capability.id === 'transport.line.color.set') &&
          capability.schemaRevision === '1'
        ? structuredClone(args as import('@skylineslink/contracts').BuildingServicePolicySetQuery |
            import('@skylineslink/contracts').BuildingServiceDistrictSetQuery |
            import('@skylineslink/contracts').TransportLineFareSetQuery |
            import('@skylineslink/contracts').TransportLineVehicleSelectionSetQuery |
            import('@skylineslink/contracts').TransportLineServiceSetQuery |
            import('@skylineslink/contracts').TransportLineVehicleCountSetQuery) : undefined;
      const candidateWrite = (capability.schemaRevision === '1' &&
        (capability.id === 'zoning.paint' || capability.id === 'network.road.build' || capability.id === 'buildings.build' ||
          capability.id === 'buildings.relocate') ||
        capability.schemaRevision === '2' && (capability.id === 'network.road.zoning.set' || capability.id === 'buildings.upgrades.install'))
        ? structuredClone(args as ZonePaintCommitQuery | RoadBuildQuery | RoadZoningCommitQueryV2 | BuildingBuildQuery | BuildingRelocationWriteQuery | FixedUpgradeInstallQueryV2) : undefined;
      const scheduledWrite = simulationSpeed ?? simulationAdvance ?? nameChange ?? settingChange ?? candidateWrite ?? (scopedWrite && { ...scopedWrite, scope: { ...scopedWrite.scope } }) ?? ((
        (capability.id === 'saves.autosave.set' || capability.id === 'saves.continue' || capability.id === 'game.new' || capability.id === 'game.exit') && capability.schemaRevision === '1' ||
        capability.id === 'saves.overwrite' && capability.schemaRevision === '2' ||
        capability.id === 'saves.create' && capability.schemaRevision === '3' ||
        capability.id === 'saves.reopen' && capability.schemaRevision === '5')
        ? args as SaveCreateQueryV3 | SaveOverwriteQueryV2 | SaveReopenQueryV5 | SaveContinueQuery | NewGameQuery | GameExitQuery | AutosaveSettingsQuery : undefined);
      const operationKey = scheduledWrite && { ...scheduledWrite.submissionKey };
      if (scheduledWrite && operationKey) {
        source = 'live';
        args = { ...scheduledWrite, submissionKey: { ...operationKey } };
      }
      const recoverSave = capability.id === 'saves.overwrite.recover' && capability.schemaRevision === '1'
        ? args as SaveOverwriteRecoveryQuery : undefined;
      const cancelAdvance = capability.id === 'simulation.advance.cancel' && capability.schemaRevision === '1'
        ? { operationId: (args as SimulationAdvanceCancelQuery).operationId } : undefined;
      const selectedWrite = recoverSave ?? cancelAdvance;
      if (selectedWrite) { operationId = selectedWrite.operationId; source = 'live'; }
      if (cancelAdvance) args = { ...cancelAdvance };
      const menuQuery = (capability.id === 'game.maps.list' && capability.schemaRevision === '4') ||
        (capability.id === 'saves.list' && capability.schemaRevision === '4')
        ? args as NewGameMapListQuery | SaveListQuery : undefined;
      const menuWindow = menuQuery && { ...menuQuery, cursor: menuQuery.cursor && { ...menuQuery.cursor } };
      const saveFingerprint = capability.id === 'saves.local.fingerprint' && capability.schemaRevision === '1'
        ? { ...args } as LocalSaveFingerprintQuery : undefined;
      const isSimulationProgressRead = capability.id === 'simulation.progress.get' && capability.schemaRevision === '3';
      const isMilestoneRead = capability.id === 'milestones.get' && capability.schemaRevision === '1';
      const isProgressionRead = capability.id === 'progression.get' && capability.schemaRevision === '2';
      const isLandRead = capability.id === 'progression.land.get' && capability.schemaRevision === '2';
      const isDevelopmentRead = capability.id === 'progression.development.list' && capability.schemaRevision === '1';
      const isCreationRead = capability.id === 'tasks.create.get' && capability.schemaRevision === '2';
      const isRevisionRead = capability.id === 'tasks.goal.revise.get' && capability.schemaRevision === '1';
      const submissionQuery = isCreationRead || isRevisionRead ? copyTaskSubmissionQuery(args as TaskSubmissionDecisionQuery) : undefined;
      const revise = capability.id === 'tasks.goal.revise' && capability.schemaRevision === '1' ? args as TaskGoalReviseQuery : undefined;
      const revisionTarget = revise && { taskId: revise.taskId, expectedGoalRevision: revise.expectedGoalRevision,
        expectedControlVersion: revise.expectedControlVersion };
      const taskContext = capability.id === 'tasks.context.issue' && capability.schemaRevision === '1'
        ? { ...(args as TaskWriteContextQuery) } : undefined;
      const taskKey = isTaskCreate || revise ? { ...(args as TaskCreateQuery | TaskGoalReviseQuery).submissionKey } : submissionQuery?.submissionKey;
      if (submissionQuery) {
        source = submissionQuery.source ?? 'live';
        args = copyTaskSubmissionQuery(submissionQuery) as Record<string, unknown>;
      }
      const goalQuery = capability.id === 'tasks.goal.get' && capability.schemaRevision === '1' ? copyTaskGoalQuery(args as TaskGoalQuery) : undefined;
      const taskResume = capability.id === 'tasks.resume.get' && capability.schemaRevision === '6'
        ? { ...(args as TaskResumeQuery) } : undefined;
      const checkpointRequest = taskResume?.checkpointPage;
      const checkpointAfter = checkpointRequest?.afterOperationId;
      if (goalQuery) {
        source = goalQuery.source ?? 'live';
        args = copyTaskGoalQuery(goalQuery) as Record<string, unknown>;
      }
      const moduleQuery = capability.id === 'system.modules.get' && capability.schemaRevision === '1'
        ? copyModuleRuntimeQuery(args as ModuleRuntimeQuery) : undefined;
      if (moduleQuery) args = copyModuleRuntimeQuery(moduleQuery) as Record<string, unknown>;
      const taskSelector = isStop || isStopRead ? copyStopSelector(args as { taskId: string; expectedControlVersion: number }) : undefined;
      if (taskSelector) {
        source = isStopRead && args.source === 'history' ? 'history' : 'live';
        args = { ...taskSelector, ...(isStopRead && args.source !== undefined ? { source: args.source } : {}) };
      }
      // SDK 已用同源 validator 验证输入；保存声明字段，后续连接失败也不丢失原查询身份。
      if (capability.id === 'operations.get' && capability.schemaRevision === operationLookupRevision) {
        selector = copySelector((args as OperationQueryV3).selector);
        if (selector.kind === 'operationId') operationId = selector.operationId;
        source = (args as OperationQueryV3).source ?? 'live';
      }
      const key = operationKey ?? taskKey;
      const errorSelector: OperationSelector | undefined = selector ?? (selectedWrite
        ? { kind: 'operationId', operationId: selectedWrite.operationId } : key && { kind: 'submissionKey', submissionKey: key });
      const writeUncertainty = capability.effect === 'write' ? true : undefined;
      let buildingQuery: BuildingInspectionQuery | undefined;
      let objectNameQuery: ObjectNameQuery | undefined;
      let placementAssetsQuery: PlacementAssetsQuery | undefined;
      let buildingPlacementQuery: BuildingPlacementQuery | undefined;
      let buildingDefinitionQuery: BuildingDefinitionQueryV4 | undefined;
      let buildingRelocationQuery: ReturnType<typeof readBuildingRelocationQuery> | undefined;
      let buildingUpgradeQuery: ReturnType<typeof readBuildingUpgradeQuery> | undefined;
      let roadDefinitionQuery: ReturnType<typeof readRoadDefinitionQuery> | undefined;
      let entityQuery: EntityQuery | undefined;
      let landQuery: LandQuery | undefined;
      let developmentQuery: DevelopmentNodeQuery | undefined;
      const lotQuery = capability.id === 'zoning.lots.get' && capability.schemaRevision === '1'
        ? structuredClone(args as ZoneLotsQuery) : undefined;
      const lotAssetsQuery = capability.id === 'zoning.lot.assets.list' && capability.schemaRevision === '1'
        ? structuredClone(args as ZoneLotAssetsQuery) : undefined;
      const lotBuildingsQuery = capability.id === 'zoning.lot.buildings.get' && capability.schemaRevision === '1'
        ? structuredClone(args as ZoneLotBuildingsQuery) : undefined;
      const demandScope = capability.id === 'city.demand.get' && capability.schemaRevision === '1'
        ? { ...(args as CityDemandQuery).scope } : undefined;
      try {
        if (context.http && !localRead) {
          const required = capability.effect === 'write' || isLaunchReceipt || isPresentationRead ? 'control' : 'read';
          if (!context.http.authInfo?.scopes.includes(required))
            return failure('UNAUTHORIZED', '当前连接没有相应权限。', undefined, undefined, errorSelector, source, taskSelector);
          if (options.historyOnly?.() && !isLaunchReceipt && (capability.effect !== 'read' || source !== 'history'))
            return failure('HOST_DRAINING', '游戏正在退出，当前连接只接受启动回执与已发布历史查询。',
              capability.effect === 'write' ? false : undefined, operationId, errorSelector, source, taskSelector);
        }
        if (goalQuery && !isTaskGoalWindow(goalQuery.selector)) throw new GameClientError('INVALID_ARGUMENT', '任务目标分页窗口超出字段范围。');
        if (demandScope && !validReadScope(demandScope))
          throw new GameClientError('INVALID_ARGUMENT', '需求查询需要有效加载代次。');
        if (lotBuildingsQuery && !validReadScope(lotBuildingsQuery.scope))
          throw new GameClientError('INVALID_ARGUMENT', '地块建筑查询需要有效加载代次。');
        if (simulationSpeed && ![0, 1, 2, 4].includes(simulationSpeed.speed))
          throw new GameClientError('INVALID_ARGUMENT', '模拟档位须为暂停、1×、2× 或 4×。', false);
        if (simulationAdvance && ![1, 2, 4].includes(simulationAdvance.speed))
          throw new GameClientError('INVALID_ARGUMENT', '推进档位须为 1×、2× 或 4×。', false);
        if (capability.id === 'buildings.inspect' && capability.schemaRevision === '2') {
          buildingQuery = copyBuildingInspectionQuery(args);
          args = copyBuildingInspectionQuery(buildingQuery) as Record<string, unknown>;
        }
        if (capability.id === 'buildings.placement.definition.get' && capability.schemaRevision === '5') {
          buildingDefinitionQuery = readBuildingDefinitionQuery(args);
          args = cloneBuildingDefinitionQuery(buildingDefinitionQuery);
        }
        if (capability.id === 'buildings.relocation.definition.get' && capability.schemaRevision === '2') {
          buildingRelocationQuery = readBuildingRelocationQuery(args);
          args = structuredClone(buildingRelocationQuery);
        }
        if (capability.id === 'buildings.upgrades.definition.get' && capability.schemaRevision === '13') {
          buildingUpgradeQuery = readBuildingUpgradeQuery(args);
          args = structuredClone(buildingUpgradeQuery);
        }
        if (capability.id === 'network.road.definition.get' && capability.schemaRevision === '17') {
          roadDefinitionQuery = readRoadDefinitionQuery(args);
          args = structuredClone(roadDefinitionQuery);
        }
        if (capability.id === 'buildings.placement.preflight' && capability.schemaRevision === '2') {
          buildingPlacementQuery = readBuildingPlacementQuery(args);
          args = cloneBuildingPlacementQuery(buildingPlacementQuery);
        }
        if (capability.id === 'assets.placement.list' && capability.schemaRevision === '2') {
          placementAssetsQuery = copyPlacementAssetsQuery(args);
          args = clonePlacementAssetsQuery(placementAssetsQuery);
        }
        if (capability.id === 'objects.name.get' && capability.schemaRevision === '2') {
          objectNameQuery = readObjectNameQuery(args);
          args = { scope: { ...objectNameQuery.scope }, object: { ...objectNameQuery.object } };
        }
        const entityKind = entityReadKind(capability.id, capability.schemaRevision);
        if (entityKind) {
          entityQuery = readEntityQuery(entityKind, args);
          args = cloneEntityQuery(entityQuery) as Record<string, unknown>;
        }
        if (isLandRead) {
          landQuery = copyLandQuery(args as LandQuery);
          args = { ...landQuery, scope: { ...landQuery.scope } };
        }
        if (isDevelopmentRead) {
          developmentQuery = copyDevelopmentNodeQuery(args);
          args = { ...developmentQuery, scope: { ...developmentQuery.scope } };
        }
        if (isStop || cancelAdvance) context.mcpReq.signal.throwIfAborted();
        release = work.acquire(classifier.capability(capability.id, capability.schemaRevision, args));
        // 撤权与实际游戏资格仍由执行边界判断，tool annotations 不是权限。
        if (localRead) context.mcpReq.signal.throwIfAborted();
        const result = localRead ? localRead(args)
          : await options.game.call(capability.id, capability.schemaRevision, args, context.mcpReq.signal);
        if (localRead) context.mcpReq.signal.throwIfAborted();
        if (capability.effect === 'write' && !scheduledWrite && !selectedWrite) operationId = typeof result === 'object' && result !== null && 'operationId' in result
          && typeof result.operationId === 'string' && result.operationId.length <= 128 ? result.operationId : undefined;
        if (goalQuery) requireTaskGoalLookup(goalQuery, result);
        else if (submissionQuery) {
          if (isCreationRead) requireTaskCreationLookup(submissionQuery, result);
          else requireTaskRevisionDecision(submissionQuery, result);
        }
        else if (revisionTarget && taskKey) requireTaskRevisionDecision({ submissionKey: taskKey }, result, { target: revisionTarget });
        else if (!capability.validateOutput(result).valid) {
          return localRead ? failure('INVALID_LOCAL_RESULT', 'Bundled product data did not satisfy its declared contract.', undefined)
            : failure('INVALID_GAME_RESULT', '游戏返回结果未满足契约，请按原身份查询操作状态。', writeUncertainty, operationId, errorSelector, source, taskSelector);
        }
        if (selectedWrite && (result as SaveOverwriteRecoveryResult | SimulationAdvanceCancelResult).operationId !== selectedWrite.operationId)
          throw new GameClientError('INVALID_GAME_RESULT', '写入回执与原操作 ID 不符。', true);
        if (menuWindow) {
          const page = result as NewGameMapListResult | SaveListResultV4;
          if (page.kind === 'page') {
            const includeOptions = 'includeOptions' in menuWindow && menuWindow.includeOptions === true;
            const limit = includeOptions ? Math.min(8, menuWindow.limit) : menuWindow.limit;
            const options = 'options' in page ? page.options : undefined;
            const { offset, scope, listVersion, nextCursor, entries } = page;
            const matchesPage = (cursor: NonNullable<SaveListQuery['cursor']>) =>
              cursor.instanceId === scope.instanceId && cursor.generation === scope.generation && cursor.listVersion === listVersion;
            if (offset !== (menuWindow.cursor?.offset ?? 0) || entries.length > limit ||
                (options !== undefined) !== includeOptions || (options?.modeIds?.length ?? 0) > limit ||
                (options?.themeIds?.length ?? 0) > limit ||
                menuWindow.cursor && !matchesPage(menuWindow.cursor) ||
                nextCursor && (!matchesPage(nextCursor) || nextCursor.offset <= offset || nextCursor.offset > offset + limit))
              throw new GameClientError('INVALID_GAME_RESULT', '菜单列表的返回内容与加载代次、列表版本或请求位置不符。');
          }
        }
        if (saveFingerprint) {
          const read = result as LocalSaveFingerprintResult;
          if (read.kind === 'found' && (read.metadataAssetId !== saveFingerprint.metadataAssetId ||
            read.fingerprint.bytes > saveFingerprint.maximumBytes || !/^[0-9a-f]{64}$/.test(read.fingerprint.sha256)))
            throw new GameClientError('INVALID_GAME_RESULT', '存档指纹与所选资产或读取额度不符。');
        }
        if (capability.id === 'saves.continue.get' && capability.schemaRevision === '6') {
          const preview = result as ContinueGameResultV6;
          if (preview.kind === 'savedGame') {
            const { cloudStorage, storage, candidateVersion, versionUnavailableReason, readOnly } = preview.save;
            if (cloudStorage !== null && storage !== 'cloud')
              throw new GameClientError('INVALID_GAME_RESULT', '继续候选的存储来源与云存储名称不符。');
            if ((candidateVersion === null) !== (versionUnavailableReason !== null) ||
                readOnly !== (versionUnavailableReason === 'LAST_SAVE_READ_ONLY') ||
                candidateVersion !== null && !/^[0-9a-f]{64}$/.test(candidateVersion))
              throw new GameClientError('INVALID_GAME_RESULT', '继续候选的版本与原生资格不符。');
          }
        }
        if (taskResume) {
          const evidence = result as TaskResumeEvidenceV6;
          const requestedSave = taskResume.saveOperationId;
          const selected = evidence.kind === 'found' ? evidence.save : null;
          const latest = evidence.kind === 'found' ? evidence.latestSaveOperationId : null;
          const loadedCheckpoint = requestedSave === undefined && evidence.kind === 'found' && evidence.current.state === 'ready' &&
            latest !== null && selected?.kind === 'verified' &&
            (selected.currentVersionMatch === 'exact' || selected.currentVersionMatch === 'assetOnly');
          if (evidence.taskId !== taskResume.taskId ||
              evidence.kind === 'found' && (
                evidence.loadBinding !== 'needsRecheck' && (evidence.current.state !== 'ready' || evidence.taskOriginRelation === 'differentCity') ||
                evidence.loadBinding === 'verifiedCheckpoint' && evidence.activity !== 'open' ||
                selected?.operationId !== (requestedSave ?? latest ?? undefined) && !loadedCheckpoint ||
                selected?.kind === 'verified' && (selected.boundGoalRevision === null
                  ? requestedSave === undefined : selected.boundGoalRevision > evidence.goalRevision)))
            throw new GameClientError('INVALID_GAME_RESULT', '接续证据与所选任务或保存回执不符。');
          if (evidence.kind === 'found') {
            const page = evidence.checkpointPage;
            if ((page !== undefined) !== (checkpointRequest !== undefined))
              throw new GameClientError('INVALID_GAME_RESULT', '检查点页与请求不符。');
            if (page) {
              const { items, nextAfterOperationId: next } = page;
              if (next !== null && (items.length !== 8 || next !== items.at(-1)?.operationId) ||
                  items.some((item, index) => item.goalRevision > evidence.goalRevision ||
                    !/^[0-9a-f]{64}$/.test(item.fingerprint.sha256) ||
                    item.operationId <= (index === 0 ? checkpointAfter ?? '' : items[index - 1]!.operationId)))
                throw new GameClientError('INVALID_GAME_RESULT', '检查点页与任务修订或查询范围不符。');
              if (selected?.kind === 'verified' && selected.boundGoalRevision !== null &&
                  selected.operationId > (checkpointAfter ?? '') && (next === null || selected.operationId <= next) &&
                  !items.some(item => item.operationId === selected.operationId &&
                    item.goalRevision === selected.boundGoalRevision && item.metadataAssetId === selected.metadataAssetId &&
                    item.fingerprint.bytes === selected.fingerprint.bytes && item.fingerprint.sha256 === selected.fingerprint.sha256))
                throw new GameClientError('INVALID_GAME_RESULT', '检查点页与所选保存回执不符。');
            }
          }
        }
        if (taskContext) {
          const issued = result as TaskWriteContext;
          if (issued.instanceId !== taskContext.instanceId || issued.generation !== taskContext.generation)
            throw new GameClientError('INVALID_GAME_RESULT', '写入上下文与请求的游戏实例或加载代次不符。');
        }
        if ((isTaskCreate || scheduledWrite) && key) {
          const echoed = (result as TaskCreateResult | SaveCreateResult).submissionKey;
          if (echoed.writeContextId !== key.writeContextId || echoed.requestId !== key.requestId)
            throw new GameClientError('INVALID_GAME_RESULT', '受理回执与原提交键不符。', true);
          if (scheduledWrite) operationId = (result as SaveCreateResult).operationId;
        }
        if (isStop) requireStopResult(taskSelector!, result);
        if (isStopRead) requireStopDecisionLookup({ ...taskSelector!, source: source ?? 'live' }, result);
        if (moduleQuery) requireModuleRuntimePage(moduleQuery, result);
        if (capability.id === 'city.overview' && capability.schemaRevision === '2') requireCityOverview(result);
        if (demandScope) {
          const demand = result as CityDemandResult;
          if (demand.kind === 'demand' && (demand.scope.instanceId !== demandScope.instanceId || demand.scope.generation !== demandScope.generation))
            throw new GameClientError('INVALID_GAME_RESULT', '建筑需求回包与本次加载不符。');
        }
        if (isSimulationProgressRead) requireSimulationProgress(result);
        if (isMilestoneRead) requireMilestoneState(result);
        if (isProgressionRead) requireProgression(result);
        if (landQuery) requireLandState(landQuery, result as LandStateV2);
        if (developmentQuery) requireDevelopmentNodePage(developmentQuery, result);
        if (buildingQuery) requireBuildingInspection(buildingQuery, result);
        if (objectNameQuery) requireObjectNameResult(objectNameQuery, result);
        if (placementAssetsQuery) requirePlacementAssetsPage(placementAssetsQuery, result);
        if (buildingPlacementQuery) requireBuildingPlacementPreflight(buildingPlacementQuery, result);
        if (buildingDefinitionQuery) requireBuildingDefinitionResult(buildingDefinitionQuery, result);
        if (buildingRelocationQuery) requireBuildingRelocationResult(buildingRelocationQuery, result);
        if (buildingUpgradeQuery) requireBuildingUpgradeDefinition(buildingUpgradeQuery, result);
        if (roadDefinitionQuery) requireRoadDefinitionResult(roadDefinitionQuery, result);
        if (entityQuery) requireEntityReadResult(entityQuery, result);
        if (lotQuery) {
          const lots = result as ZoneLotsResult;
          if (lots.kind === 'lots' && (lots.scope.instanceId !== lotQuery.scope.instanceId ||
            lots.scope.generation !== lotQuery.scope.generation || lots.blocks.length !== lotQuery.blocks.length ||
            lots.blocks.some(({ block }, index) => block.index !== lotQuery.blocks[index]!.index || block.version !== lotQuery.blocks[index]!.version) ||
            lots.blocks.reduce((count, { observation }) => count + (observation.kind === 'observed' ? observation.lots.length : 0), 0) > 64))
            throw new GameClientError('INVALID_GAME_RESULT', '空置地块回包与本次加载、格块或读取额度不符。');
        }
        if (lotAssetsQuery) {
          const page = result as ZoneLotAssetsResult;
          if (page.kind === 'page') {
            const { scope, block, lot } = lotAssetsQuery;
            const offset = lotAssetsQuery.page?.offset ?? 0;
            const end = offset + page.assets.length;
            if (page.scope.instanceId !== scope.instanceId || page.scope.generation !== scope.generation ||
                page.block.index !== block.index || page.block.version !== block.version || page.lot.column !== lot.column ||
                page.lot.row !== lot.row || page.lot.zoneType !== lot.zoneType || page.lot.widthCells !== lot.widthCells ||
                page.lot.depthCells !== lot.depthCells || page.offset !== offset || (offset > 0 && page.total <= offset) ||
                page.assets.length !== Math.min(16, page.total - offset) || !/^[0-9a-f]{64}$/.test(page.version) ||
                lotAssetsQuery.page && lotAssetsQuery.page.version !== page.version ||
                (end < page.total ? page.next?.offset !== end || page.next.version !== page.version : page.next !== null) ||
                page.assets.some((asset, index) => asset.prefab.index <= (page.assets[index - 1]?.prefab.index ?? 0) ||
                  asset.widthCells > lot.widthCells || asset.depthCells > lot.depthCells || asset.heightMeters > page.heightAllowanceMeters))
              throw new GameClientError('INVALID_GAME_RESULT', '可生长资产回包与本次地块、尺寸或分页不符。');
          }
        }
        if (lotBuildingsQuery) {
          const site = result as ZoneLotBuildingsResult;
          const { scope, block, lot, corners } = lotBuildingsQuery;
          if (site.kind === 'site' && (site.scope.instanceId !== scope.instanceId || site.scope.generation !== scope.generation ||
            site.block.index !== block.index || site.block.version !== block.version ||
            site.lot.column !== lot.column || site.lot.row !== lot.row || site.lot.widthCells !== lot.widthCells ||
            site.lot.depthCells !== lot.depthCells || site.lot.zoneType !== lot.zoneType ||
            site.corners.some((point, i) => point.x !== corners[i]!.x || point.z !== corners[i]!.z) ||
            site.buildings.some(({ entity }, i) => entity.index <= (site.buildings[i - 1]?.entity.index ?? 0))))
            throw new GameClientError('INVALID_GAME_RESULT', '地块建筑回包与本次位置、加载或建筑引用不符。');
        }
        if (selector) {
          const checked = requireOperationLookup({ selector, source: source ?? 'live' }, result);
          const body = checked.result;
          if (body.kind === 'history') { if ('record' in body.lookup) operationId = body.lookup.record.operationId; }
          else if ('operationId' in body.lookup) operationId = body.lookup.operationId;
        }
        const structuredContent = result as Record<string, unknown>;
        const text = { type: 'text' as const, text: '' };
        const response: CallToolResult = { structuredContent, content: [text] };
        const fixedBytes = measureJson(response, limits);
        if (capability.id === 'capabilities.describe' && capability.schemaRevision === '1' && localRead) {
          const { capabilityId, schemaRevision, inputSchema, outputSchema } = result as CapabilityDescription;
          text.text = JSON.stringify({ capabilityId, schemaRevision, inputSchemaId: inputSchema.$id, outputSchemaId: outputSchema.$id });
        } else {
          text.text = JSON.stringify(structuredContent);
        }
        // The envelope already accounts for an empty JSON string (two quotes).
        if (Buffer.byteLength(JSON.stringify(text.text), 'utf8') - 2 > limits.messageBytes - fixedBytes)
          throw new TransportBudgetError('输出超过字节上限。');
        return response;
      } catch (error) {
        if (error instanceof GameClientError) return failure(error.code, selector ? `${error.message} 本次读取未确认原操作结果。` : error.message,
          capability.effect === 'write' ? error.mayHaveApplied : undefined, operationId, errorSelector, source, taskSelector);
        if (context.mcpReq.signal.aborted) return localRead ? failure('CANCELLED', 'The public product-data read was cancelled.', undefined)
          : failure('CANCELLED', '本次等待已取消，已受理操作仍须按原身份查询。', writeUncertainty, operationId, errorSelector, source, taskSelector);
        if (localRead) return failure('LOCAL_READ_FAILURE', 'Bundled product data could not be read within the current limits.', undefined);
        return failure('HOST_FAILURE', '连接处理未完成，请检查连接状态并查询原操作。', writeUncertainty, operationId, errorSelector, source, taskSelector);
      } finally {
        release?.();
        options.lifecycle?.handlerDone(context.mcpReq.id, context.mcpReq.signal);
      }
    };
  };
}

export function createMcpServer(options: HostOptions): McpServer {
  const catalog = options.capabilities ?? productCapabilities;
  const server = new McpServer({ name: 'SkylinesLink', version: options.productVersion ?? defaultProductVersion });
  const handlers = createToolHandlers(options);
  const names = new Set<string>();
  for (const capability of catalog) {
    if (names.has(capability.toolName)) throw new Error('能力目录中存在重复工具名。');
    names.add(capability.toolName);
    server.registerTool(capability.toolName, {
      description: capability.description,
      inputSchema: schemaAdapter(capability.inputSchema, capability.validateInput),
      outputSchema: schemaAdapter(capability.outputSchema, capability.validateOutput),
      annotations: toolAnnotations(capability.effect),
    }, handlers(capability));
  }
  if (catalog.length > 0) server.server.setRequestHandler('tools/list', request => toolPage(catalog, request.params?.cursor));
  return server;
}
