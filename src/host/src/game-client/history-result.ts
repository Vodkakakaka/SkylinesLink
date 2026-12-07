import { createHash } from 'node:crypto';
import { requireContract, schemaIds, type HistoryRecord, type HistorySource, type HistorySourceV2, type NativeHistoryCapture,
  type NativeHistoryRequestV3, type NativeOperationHistoryCaptureV13, type NativeOperationHistoryCaptureV14, type OperationHistorySource,
  type NativeOperationHistoryCaptureV15, type NativeOperationHistoryCaptureV16, type NativeOperationHistoryCaptureV17,
  type NativeOperationHistoryCaptureV18, type NativeOperationHistoryCaptureV19, type NativeOperationHistoryCaptureV20, type NativeOperationHistoryCaptureV21,
  type NativeOperationHistoryCaptureV22, type NativeOperationHistoryCaptureV23, type OperationLookupV28, type OperationLookupV29,
  type TransportLineFareCommand, type TransportLineFareRecord, type TransportLineFareReceipt,
  type NativeOperationHistoryCaptureV24, type OperationLookupV30, type NativeOperationHistoryCaptureV25, type OperationLookupV31,
  type TransportLineServiceCommand, type TransportLineServiceRecord, type TransportLineServiceReceipt,
  type TransportVehicleSelectionCommand, type TransportVehicleSelectionRecord, type TransportVehicleSelectionReceipt,
  type OperationLookupV24, type OperationLookupV25, type OperationLookupV26, type OperationLookupV27,
  type BuildingServiceDistrictRecord, type BuildingServicePolicyRecord, type BuildingServicePolicyCommand, type BuildingServicePolicyReceipt,
  type RoadZoningCommand, type RoadZoningRecord, type RoadZoningRecordReceipt,
  type RoadZoningCommandV2, type RoadZoningRecordV2, type RoadZoningRecordReceiptV2,
  type OperationQueryV3, type OperationSelector, type SaveHistoryRecord,
  type AutosaveHistoryRecord, type AutosaveHistoryRecordTarget, type AutosaveHistoryRecordReceipt, type AutosaveHistoryValues,
  type SimulationSpeedRecord, type SimulationSpeedRecordTarget, type SimulationSpeedRecordReceipt,
  type SimulationAdvanceRecord, type SimulationAdvanceRecordTarget, type SimulationAdvanceRecordReceipt,
  type LandPurchaseRecord, type LandPurchaseRecordTarget, type LandPurchaseRecordReceipt,
  type GameExitRecord, type GameExitProcessObservation, type ObjectNameChangeRecord,
  type ObjectNameChangeRecordTarget, type ObjectNameChangeRecordReceipt, type HistoryContext,
  type ZonePaintRecord, type ZonePaintRecordTarget, type ZonePaintRecordReceipt,
  type RoadBuildRecordV2, type RoadBuildRecordTarget, type RoadBuildReceiptV2,
  type BuildingBuildCommand, type BuildingBuildRecord, type BuildingBuildRecordReceipt,
  type FixedUpgradeInstallCommandV2, type FixedUpgradeRecord, type FixedUpgradeRecordV2, type FixedUpgradeRecordReceiptV2,
  type DevelopmentUnlockRecord, type DevelopmentUnlockRecordTarget, type DevelopmentUnlockRecordReceipt,
  type MilestoneCloseRecord, type MilestoneCloseRecordReceipt,
  type SaveHistoryRecordTarget, type SaveHistoryRecordReceipt } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';
import { isLowerHex256 } from './auth-proof.ts';

export interface ConnectionSubject {
  readonly environmentId: string;
  readonly profileId: string;
  readonly authorityEpoch: number;
  readonly grantEpoch: number;
  readonly profileInstanceId: string;
}

export function sameSubject(a: ConnectionSubject, b: ConnectionSubject): boolean {
  return a.environmentId === b.environmentId && a.profileId === b.profileId
    && a.authorityEpoch === b.authorityEpoch && a.grantEpoch === b.grantEpoch
    && a.profileInstanceId === b.profileInstanceId;
}

export function copySelector(value: OperationSelector): OperationSelector {
  return value.kind === 'operationId' ? { kind: 'operationId', operationId: value.operationId }
    : { kind: 'submissionKey', submissionKey: { ...value.submissionKey } };
}

export function sameSelector(a: OperationSelector, b: OperationSelector): boolean {
  return a.kind === 'operationId' ? b.kind === 'operationId' && a.operationId === b.operationId
    : b.kind === 'submissionKey' && a.submissionKey.writeContextId === b.submissionKey.writeContextId
      && a.submissionKey.requestId === b.submissionKey.requestId;
}

const invalid = () => new GameClientError('INVALID_HISTORY_RESULT', '历史来源或查询关联未满足契约。');
const generation = (value: string): boolean => /^(0|[1-9][0-9]{0,18})$/.test(value) && BigInt(value) <= 9223372036854775807n;

/** Validate retained facts and associations; never derive a new operation outcome. */
export function requireHistorySelection(source: Pick<HistorySource, 'environmentId' | 'producerCoreManifestSha256' | 'throughSequence'>,
  record: HistoryRecord | null, selector: OperationSelector, environment?: string): void {
  if (environment !== undefined && source.environmentId !== environment || !isLowerHex256(source.producerCoreManifestSha256)) throw invalid();
  if (!record) return;
  if (record.terminalSequence > source.throughSequence || record.load.isObservationCurrent
    || record.sourceContext.instanceId !== record.originInstanceId || !generation(record.sourceContext.generation)
    || !(record.sourceContext.gameState === 'ready'
      || record.sourceContext.gameState === 'menu' && record.sourceContext.cityId === null)) throw invalid();
  const observed = record.load.observationContext;
  if (observed !== null && (observed.instanceId !== record.originInstanceId || observed.gameState !== 'ready'
    || !generation(observed.generation))) throw invalid();
  if (!matchesOperation(record, selector)) throw invalid();
}

function matchesOperation(record: Pick<HistoryRecord, 'operationId' | 'submissionKey'>, selector: OperationSelector): boolean {
  return selector.kind === 'operationId' ? record.operationId === selector.operationId
    : record.submissionKey.writeContextId === selector.submissionKey.writeContextId
      && record.submissionKey.requestId === selector.submissionKey.requestId;
}

const assetId = (value: string): boolean => /^[0-9a-f]{32}$/.test(value) && value !== '0'.repeat(32);

function validSaveFacts(target: SaveHistoryRecordTarget, receipt: SaveHistoryRecordReceipt | null): boolean {
  if (/^\p{White_Space}+$/u.test(target.name)) return false;
  if (receipt === null) return true;
  const artifact = receipt.artifact;
  if (receipt.submissionKnowledge !== 'submitted')
    return receipt.nativeReturnValue === null && receipt.completionEventSuccess === null && artifact === null;
  return artifact === null || receipt.nativeReturnValue === true && receipt.completionEventSuccess === true
    && artifact.metadataAssetId !== artifact.dataAssetId && assetId(artifact.metadataAssetId) && assetId(artifact.dataAssetId)
    && isLowerHex256(artifact.sha256) && artifact.bytes <= target.maximumBytes;
}

function sameSettings(a: AutosaveHistoryValues, b: AutosaveHistoryValues): boolean {
  return a.enabled === b.enabled && a.intervalSeconds === b.intervalSeconds && a.retentionCount === b.retentionCount;
}

function validAutosaveFacts(target: AutosaveHistoryRecordTarget, receipt: AutosaveHistoryRecordReceipt | null): boolean {
  if (target.desired.intervalSeconds <= 0 || target.desired.retentionCount < 0 || sameSettings(target.expected, target.desired)) return false;
  if (receipt === null) return true;
  if (receipt.submissionKnowledge !== 'submitted') return receipt.applied === null && receipt.persisted === null;
  return receipt.persisted === null || receipt.applied !== null && sameSettings(receipt.applied, target.desired);
}

function validSimulationFacts(target: SimulationSpeedRecordTarget, receipt: SimulationSpeedRecordReceipt | null): boolean {
  return [0, 1, 2, 4].includes(target.speed) && (receipt === null || receipt.selectedSpeed === null ||
    receipt.submissionKnowledge === 'submitted' && receipt.selectedSpeed === target.speed);
}

function validAdvanceFacts(target: SimulationAdvanceRecordTarget, receipt: SimulationAdvanceRecordReceipt | null): boolean {
  if (![1, 2, 4].includes(target.speed)) return false;
  if (receipt === null) return true;
  const evidence = receipt.evidence;
  const submitted = receipt.submissionKnowledge === 'submitted';
  if (evidence === null) return !submitted || receipt.reasonCode === 'SIMULATION_ADVANCE_UNVERIFIED';
  const advanced = (evidence.endFrame - evidence.startFrame) >>> 0;
  return submitted && advanced <= target.maximumFrames &&
    (receipt.reasonCode !== 'SIMULATION_FRAME_BUDGET' || advanced + 2 * target.speed > target.maximumFrames) &&
    (receipt.reasonCode !== 'SIMULATION_DEADLINE' || evidence.elapsedMilliseconds >= target.maximumMilliseconds);
}

export function requireCapture(value: unknown, selection: { environment: string; profile: string }, selector: OperationSelector): NativeHistoryCapture {
  try { requireContract(schemaIds.NativeHistoryCapture, value); } catch { throw invalid(); }
  const capture = value as NativeHistoryCapture;
  if (capture.environmentId !== selection.environment || capture.profileId !== selection.profile
    || capture.authorityEpoch > capture.authorizationRecordRevision || capture.grantEpoch > capture.authorizationRecordRevision) throw invalid();
  requireHistorySelection(capture.source, capture.record, selector, selection.environment);
  return capture;
}

export function historyAge(publishedAtUnixMs: number, now: number): number | null {
  const age = now - publishedAtUnixMs;
  return Number.isSafeInteger(now) && Number.isSafeInteger(age) && age >= 0 ? age : null;
}

export type OperationHistoryRequest = NativeHistoryRequestV3 & { query: { kind: 'operation'; selector: OperationSelector } };

export function requireMixedHistoryRange(source: HistorySourceV2): void {
  if (source.throughSequence > 129 || source.throughBytes < 45 * source.throughSequence) throw invalid();
}

function validMilestoneClose(receipt: MilestoneCloseRecordReceipt | null): boolean {
  return !receipt?.closed || receipt.submissionKnowledge === 'submitted';
}

function validDevelopmentUnlock(target: DevelopmentUnlockRecordTarget, receipt: DevelopmentUnlockRecordReceipt | null): boolean {
  if (receipt === null) return true;
  const { points, submissionKnowledge, unlocked } = receipt;
  if (submissionKnowledge === 'notSubmitted' && points !== null) return false;
  return !unlocked || submissionKnowledge === 'submitted' && points !== null &&
    points.before >= target.expectedPointCost && points.before - points.after === target.expectedPointCost;
}

function validLandPurchase(target: LandPurchaseRecordTarget, receipt: LandPurchaseRecordReceipt | null): boolean {
  if (!isLowerHex256(target.selectionFingerprint)) return false;
  if (receipt === null) return true;
  const { evidence, submissionKnowledge, purchased } = receipt;
  if (evidence === null) return !purchased;
  if (submissionKnowledge === 'notSubmitted' || evidence.ownedTiles > target.tileCount) return false;
  return !purchased || submissionKnowledge === 'submitted' && evidence.ownedTiles === target.tileCount &&
    evidence.cashBefore >= target.expectedCost && evidence.cashBefore - evidence.cashAfter === target.expectedCost &&
    evidence.permitsBefore - evidence.permitsAfter === target.tileCount;
}

function validNamingFacts(target: ObjectNameChangeRecordTarget, receipt: ObjectNameChangeRecordReceipt | null): boolean {
  const name = target.name;
  const evidence = receipt?.readback;
  return (target.requestedIndex !== 0 || target.requestedVersion !== 0) &&
    (target.targetIndex !== 0 || target.targetVersion !== 0) &&
    (name === null || name.length <= 64 && /\P{White_Space}/u.test(name) && !/[\r\n]/.test(name)) &&
    (!evidence || receipt?.submissionKnowledge !== 'unknown' && evidence.customName === name &&
      (name === null || evidence.nativeLabel === name));
}

function validZonePaintFacts(target: ZonePaintRecordTarget, scope: HistoryContext, receipt: ZonePaintRecordReceipt | null): boolean {
  const selection = target.selection;
  return scope.gameState === 'ready' && scope.generation !== '0' && generation(scope.generation) &&
    selection.scope.instanceId === scope.instanceId && selection.scope.generation === scope.generation &&
    isLowerHex256(target.candidateVersion) && (selection.target !== null || !selection.overwrite) &&
    (receipt === null || (receipt.submissionKnowledge !== 'notSubmitted' || receipt.plannedCells === null) &&
      (receipt.verifiedCells === null || receipt.submissionKnowledge === 'submitted' &&
        receipt.plannedCells !== null && receipt.verifiedCells <= receipt.plannedCells));
}

function validRoadBuildFacts(target: RoadBuildRecordTarget, scope: HistoryContext, receipt: RoadBuildReceiptV2 | null): boolean {
  const { query } = target;
  if (scope.gameState !== 'ready' || scope.generation === '0' || !generation(scope.generation) ||
      query.scope.instanceId !== scope.instanceId || query.scope.generation !== scope.generation ||
      !isLowerHex256(target.candidateVersion) || query.asset.index === 0 && query.asset.version === 0) return false;
  if (receipt === null) return true;
  const { replacements, edges, charge, submissionKnowledge } = receipt;
  if (submissionKnowledge !== 'submitted')
    return replacements === undefined && edges.length === 0 && (charge === null || submissionKnowledge === 'unknown');
  const indices = new Set(edges.map(edge => edge.index));
  if (charge === null || edges.length === 0 || indices.size !== edges.length) return false;
  if (replacements === undefined) return true;
  const expected = new Map<number, number>();
  for (const endpoint of [query.start, query.end]) {
    if (endpoint.kind !== 'edge') continue;
    if (expected.has(endpoint.index)) return false;
    expected.set(endpoint.index, endpoint.version);
  }
  for (const split of replacements) {
    if (expected.get(split.original.index) !== split.original.version) return false;
    expected.delete(split.original.index);
    for (const id of [split.original, split.junction, split.before, split.after]) {
      if (indices.has(id.index)) return false;
      indices.add(id.index);
    }
  }
  return expected.size === 0;
}

function validBuildingBuildFacts(target: BuildingBuildCommand, source: HistoryContext, receipt: BuildingBuildRecordReceipt | null): boolean {
  if (source.gameState !== 'ready' || source.generation === '0' || !generation(source.generation) ||
      target.scope.generation !== source.generation || target.scope.instanceId !== source.instanceId ||
      target.asset.index === 0 && target.asset.version === 0) return false;
  if (receipt === null) return true;
  const original = target.relocation?.building;
  if (original && receipt.building &&
      (receipt.building.index !== original.index || receipt.building.version !== original.version)) return false;
  const built = receipt.building !== null;
  return built === (receipt.submissionKnowledge === 'submitted') &&
    (!built || receipt.charge !== null) && (!receipt.notificationQueued || built) &&
    (receipt.charge === null || receipt.submissionKnowledge !== 'notSubmitted' && receipt.charge === target.quote.cost);
}

function validFixedUpgradeFacts(target: FixedUpgradeInstallCommandV2, source: HistoryContext, receipt: FixedUpgradeRecordReceiptV2 | null): boolean {
  if (source.gameState !== 'ready' || source.generation === '0' || !generation(source.generation) ||
      target.scope.generation !== source.generation || target.scope.instanceId !== source.instanceId ||
      target.upgrade.index < 1 || target.upgrade.version < 1) return false;
  if (receipt === null) return true;
  const built = receipt.submissionKnowledge === 'submitted';
  const approved = target.quote.cost;
  const amount = receipt.charge;
  return built === (receipt.building !== null) && built === (receipt.upgrade !== null) &&
    (!built || amount !== null) && (!receipt.notificationQueued && !receipt.registered || built) &&
    (amount === null || receipt.submissionKnowledge !== 'notSubmitted' &&
      (approved < 0 ? amount >= approved && amount <= 0 : amount === approved)) &&
    (!receipt.building || receipt.building.index === target.building.index && receipt.building.version === target.building.version) &&
    (!receipt.upgrade || receipt.upgrade.index !== target.building.index || receipt.upgrade.version !== target.building.version);
}

function roadZoningVerified(receipt: RoadZoningRecordReceipt): boolean {
  return receipt.observedEnabledSides !== null && receipt.cellsVerified && receipt.entrancesVerified;
}

function validRoadZoningFacts(target: RoadZoningCommand | RoadZoningCommandV2, source: HistoryContext,
  receipt: RoadZoningRecordReceipt | RoadZoningRecordReceiptV2 | null): boolean {
  if (source.gameState !== 'ready' || source.generation === '0' || !generation(source.generation) ||
      target.query.scope.generation !== source.generation || target.query.scope.instanceId !== source.instanceId ||
      !/^[0-9a-f]{64}$/.test(target.candidateVersion)) return false;
  if (receipt === null) return true;
  const expected = 'expectedNetAmount' in target ? target.expectedNetAmount : 0;
  const settled = 'settledNetAmount' in receipt ? receipt.settledNetAmount : null;
  if (settled !== null && (receipt.submissionKnowledge === 'notSubmitted' ||
      (expected >= 0 ? settled !== expected : settled < expected || settled > 0))) return false;
  if (receipt.submissionKnowledge !== 'submitted')
    return receipt.observedEnabledSides === null && !receipt.cellsVerified && !receipt.entrancesVerified;
  return !roadZoningVerified(receipt) || receipt.observedEnabledSides === target.query.enabledSides &&
    (expected === 0 || settled !== null);
}

type SettingTarget = Pick<BuildingServicePolicyCommand, 'expected' | 'desired'> | TransportLineFareCommand |
  TransportVehicleSelectionCommand | TransportLineServiceCommand;
type SettingReceipt = BuildingServicePolicyReceipt | TransportLineFareReceipt | TransportVehicleSelectionReceipt | TransportLineServiceReceipt;

function validSetting(target: SettingTarget, source: HistoryContext, receipt: SettingReceipt | null): boolean {
  if (source.gameState !== 'ready' || source.generation === '0' || !generation(source.generation)) return false;
  if ('expectedVersion' in target) {
    if (!/^[0-9a-f]{64}$/.test(target.expectedVersion)) return false;
    const sorted = [...target.models].sort((left, right) => left.index - right.index || left.version - right.version);
    const bytes = Buffer.allocUnsafe(sorted.length * 8);
    for (const [slot, model] of sorted.entries()) {
      const previous = sorted[slot - 1];
      if (previous?.index === model.index && previous.version === model.version) return false;
      bytes.writeInt32LE(model.index, slot * 8);
      bytes.writeInt32LE(model.version, slot * 8 + 4);
    }
    return observedSetting(receipt, target.expectedVersion, createHash('sha256').update(bytes).digest('hex'));
  }
  const expected = 'expectedAmount' in target ? target.expectedAmount : target.expected;
  const desired = 'desiredAmount' in target ? target.desiredAmount : target.desired;
  return observedSetting(receipt, expected, desired);
}

function observedSetting(receipt: SettingReceipt | null, expected: number | boolean | string, desired: typeof expected): boolean {
  return receipt === null || receipt.observed === null || receipt.observed === desired &&
    (receipt.submissionKnowledge === 'submitted' || receipt.submissionKnowledge === 'notSubmitted' && expected === desired);
}

function requireOperationHistorySelection(source: OperationHistorySource, record: HistoryRecord | null, save: SaveHistoryRecord | null,
  autosave: AutosaveHistoryRecord | null, simulation: SimulationSpeedRecord | null, advance: SimulationAdvanceRecord | null,
  milestone: MilestoneCloseRecord | null, development: DevelopmentUnlockRecord | null, land: LandPurchaseRecord | null,
  exit: GameExitRecord | null, naming: ObjectNameChangeRecord | null, paint: ZonePaintRecord | null,
  road: RoadBuildRecordV2 | null, building: BuildingBuildRecord | null, selector: OperationSelector, environment?: string,
  fixedUpgrade: FixedUpgradeRecord | FixedUpgradeRecordV2 | null = null, zoning: RoadZoningRecord | RoadZoningRecordV2 | null = null,
  setting: BuildingServicePolicyRecord | BuildingServiceDistrictRecord | TransportLineFareRecord |
    TransportVehicleSelectionRecord | TransportLineServiceRecord | null = null): void {
  if (source.kind === 'mixed') {
    requireMixedHistoryRange(source.checkpoint);
    if (record && record.terminalSequence <= 1) throw invalid();
  }
  requireHistorySelection(source.checkpoint, record, selector, environment);
  if (save && (record || source.kind !== 'mixed' || save.terminalSequence <= 1 || save.terminalSequence > source.checkpoint.throughSequence
    || save.sourceContext.gameState !== 'ready' || !generation(save.sourceContext.generation)
    || !matchesOperation(save, selector) || !validSaveFacts(save.target, save.receipt))) throw invalid();
  if (autosave && (record || save || source.kind !== 'mixed' || autosave.terminalSequence <= 1
    || autosave.terminalSequence > source.checkpoint.throughSequence || !generation(autosave.sourceContext.generation)
    || !(autosave.sourceContext.gameState === 'ready' || autosave.sourceContext.gameState === 'menu' && autosave.sourceContext.cityId === null)
    || !matchesOperation(autosave, selector) || !validAutosaveFacts(autosave.target, autosave.receipt))) throw invalid();
  if (simulation && (record || save || autosave || source.kind !== 'mixed' || simulation.terminalSequence <= 1
    || simulation.terminalSequence > source.checkpoint.throughSequence || simulation.sourceContext.gameState !== 'ready'
    || !generation(simulation.sourceContext.generation) || !matchesOperation(simulation, selector)
    || !validSimulationFacts(simulation.target, simulation.receipt))) throw invalid();
  if (advance && (record || save || autosave || simulation || source.kind !== 'mixed' || advance.terminalSequence <= 1
    || advance.terminalSequence > source.checkpoint.throughSequence || advance.sourceContext.gameState !== 'ready'
    || advance.sourceContext.generation === '0' || !generation(advance.sourceContext.generation)
    || !matchesOperation(advance, selector) || !validAdvanceFacts(advance.target, advance.receipt))) throw invalid();
  if (milestone && (record || save || autosave || simulation || advance || source.kind !== 'mixed' || milestone.terminalSequence <= 1
    || milestone.terminalSequence > source.checkpoint.throughSequence || milestone.sourceContext.gameState !== 'ready'
    || milestone.sourceContext.generation === '0' || !generation(milestone.sourceContext.generation)
    || !matchesOperation(milestone, selector) || !validMilestoneClose(milestone.receipt))) throw invalid();
  if (development && (record || save || autosave || simulation || advance || milestone || source.kind !== 'mixed'
    || development.terminalSequence <= 1 || development.terminalSequence > source.checkpoint.throughSequence
    || development.sourceContext.gameState !== 'ready' || development.sourceContext.generation === '0'
    || !generation(development.sourceContext.generation) || !matchesOperation(development, selector)
    || !validDevelopmentUnlock(development.target, development.receipt))) throw invalid();
  if (land && (record || save || autosave || simulation || advance || milestone || development || source.kind !== 'mixed'
    || land.terminalSequence <= 1 || land.terminalSequence > source.checkpoint.throughSequence || land.sourceContext.gameState !== 'ready'
    || land.sourceContext.generation === '0' || !generation(land.sourceContext.generation) || !matchesOperation(land, selector)
    || !validLandPurchase(land.target, land.receipt))) throw invalid();
  if (exit) {
    const scope = exit.sourceContext;
    const host = exit.nativeHost;
    if (record || save || autosave || simulation || advance || milestone || development || land || source.kind !== 'mixed' ||
        exit.terminalSequence <= 1 || exit.terminalSequence > source.checkpoint.throughSequence || !matchesOperation(exit, selector) ||
        !generation(scope.generation) || !(scope.gameState === 'ready' ||
          scope.gameState === 'menu' && scope.cityId === null && exit.target.saveOperationId === null) ||
        (host ? !/^[1-9][0-9]{0,18}$/.test(host.creationTime) || BigInt(host.creationTime) > 9223372036854775807n
          : exit.receipt.submissionKnowledge !== 'notSubmitted')) throw invalid();
  }
  if (naming && (record || save || autosave || simulation || advance || milestone || development || land || exit ||
      source.kind !== 'mixed' || naming.terminalSequence <= 1 || naming.terminalSequence > source.checkpoint.throughSequence ||
      naming.sourceContext.gameState !== 'ready' || naming.sourceContext.generation === '0' || !generation(naming.sourceContext.generation) ||
      !matchesOperation(naming, selector) || !validNamingFacts(naming.target, naming.receipt))) throw invalid();
  if (paint && (record || save || autosave || simulation || advance || milestone || development || land || exit || naming ||
      source.kind !== 'mixed' || paint.terminalSequence <= 1 || paint.terminalSequence > source.checkpoint.throughSequence ||
      !matchesOperation(paint, selector) || !validZonePaintFacts(paint.target, paint.sourceContext, paint.receipt))) throw invalid();
  if (road && (record || save || autosave || simulation || advance || milestone || development || land || exit || naming || paint ||
      source.kind !== 'mixed' || road.terminalSequence <= 1 || road.terminalSequence > source.checkpoint.throughSequence ||
      !matchesOperation(road, selector) || !validRoadBuildFacts(road.target, road.sourceContext, road.receipt))) throw invalid();
  if (building && (record || save || autosave || simulation || advance || milestone || development || land || exit || naming || paint || road ||
      source.kind !== 'mixed' || building.terminalSequence <= 1 || building.terminalSequence > source.checkpoint.throughSequence ||
      !matchesOperation(building, selector) || !validBuildingBuildFacts(building.target, building.sourceContext, building.receipt))) throw invalid();
  if (fixedUpgrade && (record || save || autosave || simulation || advance || milestone || development || land || exit || naming || paint || road || building ||
      source.kind !== 'mixed' || fixedUpgrade.terminalSequence <= 1 || fixedUpgrade.terminalSequence > source.checkpoint.throughSequence ||
      !matchesOperation(fixedUpgrade, selector) || !validFixedUpgradeFacts(fixedUpgrade.target, fixedUpgrade.sourceContext, fixedUpgrade.receipt)))
    throw invalid();
  if (zoning && (record || save || autosave || simulation || advance || milestone || development || land || exit || naming || paint || road || building || fixedUpgrade ||
      source.kind !== 'mixed' || zoning.terminalSequence <= 1 || zoning.terminalSequence > source.checkpoint.throughSequence ||
      !matchesOperation(zoning, selector) || !validRoadZoningFacts(zoning.target, zoning.sourceContext, zoning.receipt)))
    throw invalid();
  if (setting && (record || save || autosave || simulation || advance || milestone || development || land || exit || naming || paint || road || building ||
      fixedUpgrade || zoning || source.kind !== 'mixed' || setting.terminalSequence <= 1 || setting.terminalSequence > source.checkpoint.throughSequence ||
      !matchesOperation(setting, selector) || !validSetting(setting.target, setting.sourceContext, setting.receipt))) throw invalid();
}

function requireExitObservation(record: GameExitRecord | null, observation: GameExitProcessObservation | null, offline: boolean): void {
  const required = offline && record !== null && record.receipt.submissionKnowledge !== 'notSubmitted';
  if (required !== (observation !== null) || (observation && observation.state !== 'exited' && observation.exitCode !== null))
    throw invalid();
}

const operationContracts = {
  '20': { capture: schemaIds.NativeOperationHistoryCaptureV13, lookup: schemaIds.OperationLookupV19 },
  '21': { capture: schemaIds.NativeOperationHistoryCaptureV14, lookup: schemaIds.OperationLookupV20 },
  '22': { capture: schemaIds.NativeOperationHistoryCaptureV15, lookup: schemaIds.OperationLookupV21 },
  '23': { capture: schemaIds.NativeOperationHistoryCaptureV16, lookup: schemaIds.OperationLookupV22 },
  '24': { capture: schemaIds.NativeOperationHistoryCaptureV17, lookup: schemaIds.OperationLookupV23 },
  '25': { capture: schemaIds.NativeOperationHistoryCaptureV18, lookup: schemaIds.OperationLookupV24 },
  '26': { capture: schemaIds.NativeOperationHistoryCaptureV19, lookup: schemaIds.OperationLookupV25 },
  '27': { capture: schemaIds.NativeOperationHistoryCaptureV20, lookup: schemaIds.OperationLookupV26 },
  '28': { capture: schemaIds.NativeOperationHistoryCaptureV21, lookup: schemaIds.OperationLookupV27 },
  '29': { capture: schemaIds.NativeOperationHistoryCaptureV22, lookup: schemaIds.OperationLookupV28 },
  '30': { capture: schemaIds.NativeOperationHistoryCaptureV23, lookup: schemaIds.OperationLookupV29 },
  '31': { capture: schemaIds.NativeOperationHistoryCaptureV24, lookup: schemaIds.OperationLookupV30 },
  '32': { capture: schemaIds.NativeOperationHistoryCaptureV25, lookup: schemaIds.OperationLookupV31 },
} as const;
export type OperationLookupRevision = keyof typeof operationContracts;

export function isOperationLookupRevision(value: string): value is OperationLookupRevision {
  return Object.hasOwn(operationContracts, value);
}
export type OperationCapture = NativeOperationHistoryCaptureV13 | NativeOperationHistoryCaptureV14 | NativeOperationHistoryCaptureV15 |
  NativeOperationHistoryCaptureV16 | NativeOperationHistoryCaptureV17 | NativeOperationHistoryCaptureV18 |
  NativeOperationHistoryCaptureV19 | NativeOperationHistoryCaptureV20 | NativeOperationHistoryCaptureV21 |
  NativeOperationHistoryCaptureV22 | NativeOperationHistoryCaptureV23 | NativeOperationHistoryCaptureV24 | NativeOperationHistoryCaptureV25;

export function requireOperationCapture(value: unknown, request: OperationHistoryRequest, revision: OperationLookupRevision = '20'): OperationCapture {
  try { requireContract(operationContracts[revision].capture, value); }
  catch { throw invalid(); }
  const capture = value as OperationCapture;
  if (capture.environmentId !== request.environmentId || capture.profileId !== request.profileId
    || !/^[a-f0-9]{32}$/.test(capture.profileInstanceId)
    || capture.authorityEpoch > capture.authorizationRecordRevision || capture.grantEpoch > capture.authorizationRecordRevision
    || request.expectedAuthorityEpoch !== null && (capture.authorityEpoch !== request.expectedAuthorityEpoch
      || capture.grantEpoch !== request.expectedGrantEpoch || capture.profileInstanceId !== request.expectedProfileInstanceId)
    || !sameSelector(capture.selector, request.query.selector)) throw invalid();
  const policy = 'buildingServicePolicyRecord' in capture ? capture.buildingServicePolicyRecord : null;
  const district = 'buildingServiceDistrictRecord' in capture ? capture.buildingServiceDistrictRecord : null;
  const fare = 'transportLineFareRecord' in capture ? capture.transportLineFareRecord : null;
  const selection = 'transportVehicleSelectionRecord' in capture ? capture.transportVehicleSelectionRecord : null;
  const service = 'transportLineServiceRecord' in capture ? capture.transportLineServiceRecord : null;
  if ([policy, district, fare, selection, service].filter(value => value !== null).length > 1) throw invalid();
  requireOperationHistorySelection(capture.source, capture.record, capture.saveRecord, capture.autosaveRecord,
    capture.simulationRecord, capture.advanceRecord, capture.milestoneRecord, capture.developmentRecord, capture.landPurchaseRecord,
    capture.gameExitRecord, capture.objectNameRecord, capture.zonePaintRecord,
    'roadBuildRecord' in capture ? capture.roadBuildRecord : null, 'buildingBuildRecord' in capture ? capture.buildingBuildRecord : null,
    request.query.selector, request.environmentId, 'fixedUpgradeRecord' in capture ? capture.fixedUpgradeRecord : null,
    'roadZoningRecord' in capture ? capture.roadZoningRecord : null,
    policy ?? district ?? fare ?? selection ?? service);
  if (capture.loadReasonCode !== null && (capture.record === null || capture.source.kind !== 'mixed')) throw invalid();
  requireExitObservation(capture.gameExitRecord, capture.processObservation, true);
  return capture;
}

export function offlineLookup(capture: OperationCapture, now: number) {
  return { selector: copySelector(capture.selector), result: { kind: 'history', access: 'offlineLease', source: capture.source,
    ageMs: historyAge(capture.source.checkpoint.publishedAtUnixMs, now), integrity: 'sha256Verified',
    lookup: 'transportLineServiceRecord' in capture && capture.transportLineServiceRecord
      ? { kind: 'transportLineServiceFound', record: capture.transportLineServiceRecord } :
      'transportVehicleSelectionRecord' in capture && capture.transportVehicleSelectionRecord
      ? { kind: 'transportVehicleSelectionFound', record: capture.transportVehicleSelectionRecord } :
      'transportLineFareRecord' in capture && capture.transportLineFareRecord
      ? { kind: 'transportLineFareFound', record: capture.transportLineFareRecord } :
      'buildingServiceDistrictRecord' in capture && capture.buildingServiceDistrictRecord
      ? { kind: 'buildingServiceDistrictFound', record: capture.buildingServiceDistrictRecord } :
      'buildingServicePolicyRecord' in capture && capture.buildingServicePolicyRecord
      ? { kind: 'buildingServicePolicyFound', record: capture.buildingServicePolicyRecord } :
      'roadZoningRecord' in capture && capture.roadZoningRecord ? { kind: 'roadZoningFound', record: capture.roadZoningRecord } :
      'fixedUpgradeRecord' in capture && capture.fixedUpgradeRecord ? { kind: 'fixedUpgradeFound', record: capture.fixedUpgradeRecord } :
      'buildingBuildRecord' in capture && capture.buildingBuildRecord ? { kind: 'buildingBuildFound', record: capture.buildingBuildRecord } :
      'roadBuildRecord' in capture && capture.roadBuildRecord ? { kind: 'roadBuildFound', record: capture.roadBuildRecord } :
      capture.zonePaintRecord ? { kind: 'zonePaintFound', record: capture.zonePaintRecord } :
      capture.objectNameRecord ? { kind: 'objectNameFound', record: capture.objectNameRecord } :
      capture.gameExitRecord ? { kind: 'gameExitFound', record: capture.gameExitRecord,
      ...(capture.processObservation === null ? {} : { processObservation: capture.processObservation }) } :
      capture.landPurchaseRecord ? { kind: 'landPurchaseFound', record: capture.landPurchaseRecord } :
      capture.developmentRecord ? { kind: 'developmentUnlockFound', record: capture.developmentRecord } :
      capture.milestoneRecord ? { kind: 'milestoneCloseFound', record: capture.milestoneRecord } :
      capture.advanceRecord ? { kind: 'simulationAdvanceFound', record: capture.advanceRecord } :
      capture.simulationRecord ? { kind: 'simulationFound', record: capture.simulationRecord } :
      capture.autosaveRecord ? { kind: 'autosaveFound', record: capture.autosaveRecord } :
      capture.saveRecord ? { kind: 'saveFound', record: capture.saveRecord } : capture.record
      ? { kind: 'found', record: capture.record, ...(capture.loadReasonCode === null ? {} : { reasonCode: capture.loadReasonCode }) }
      : { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' } } } as const;
}

interface LookupExpectation {
  environment?: string;
  instanceId?: string;
  access?: 'activeAuthority' | 'offlineLease';
}

export function requireOperationLookup(query: OperationQueryV3, value: unknown, expected: LookupExpectation = {},
  revision: OperationLookupRevision = '20'): OperationLookupV24 | OperationLookupV25 | OperationLookupV26 | OperationLookupV27 | OperationLookupV28 | OperationLookupV29 | OperationLookupV30 | OperationLookupV31 {
  const invalidLookup = () => new GameClientError('INVALID_GAME_RESULT', '操作查询响应或关联未满足当前契约。');
  try { requireContract(operationContracts[revision].lookup, value); }
  catch { throw invalidLookup(); }
  const result = value as OperationLookupV24 | OperationLookupV25 | OperationLookupV26 | OperationLookupV27 | OperationLookupV28 | OperationLookupV29 | OperationLookupV30 | OperationLookupV31;
  if (!sameSelector(query.selector, result.selector) || result.result.kind !== (query.source ?? 'live')) throw invalidLookup();
  if (result.result.kind === 'history') {
    if (expected.access !== undefined && result.result.access !== expected.access) throw invalid();
    const lookup = result.result.lookup;
    if (lookup.kind === 'found' && lookup.reasonCode !== undefined && result.result.source.kind !== 'mixed') throw invalid();
    requireOperationHistorySelection(result.result.source, lookup.kind === 'found' ? lookup.record : null,
      lookup.kind === 'saveFound' ? lookup.record : null, lookup.kind === 'autosaveFound' ? lookup.record : null,
      lookup.kind === 'simulationFound' ? lookup.record : null, lookup.kind === 'simulationAdvanceFound' ? lookup.record : null,
      lookup.kind === 'milestoneCloseFound' ? lookup.record : null,
      lookup.kind === 'developmentUnlockFound' ? lookup.record : null,
      lookup.kind === 'landPurchaseFound' ? lookup.record : null,
      lookup.kind === 'gameExitFound' ? lookup.record : null,
      lookup.kind === 'objectNameFound' ? lookup.record : null,
      lookup.kind === 'zonePaintFound' ? lookup.record : null,
      lookup.kind === 'roadBuildFound' ? lookup.record : null, lookup.kind === 'buildingBuildFound' ? lookup.record : null,
      query.selector, expected.environment, lookup.kind === 'fixedUpgradeFound' ? lookup.record : null,
      lookup.kind === 'roadZoningFound' ? lookup.record : null,
      lookup.kind === 'buildingServicePolicyFound' || lookup.kind === 'buildingServiceDistrictFound' ||
      lookup.kind === 'transportLineFareFound' || lookup.kind === 'transportVehicleSelectionFound' ||
      lookup.kind === 'transportLineServiceFound' ? lookup.record : null);
    if (lookup.kind === 'gameExitFound')
      requireExitObservation(lookup.record, lookup.processObservation ?? null, result.result.access === 'offlineLease');
  } else {
    if (expected.instanceId !== undefined && result.result.instanceId !== expected.instanceId) throw invalidLookup();
    const lookup = result.result.lookup;
    if (query.selector.kind === 'operationId' && (lookup.kind === 'expired' || lookup.kind === 'unavailable' && lookup.reason === 'CONTEXT_UNKNOWN'
      || ('operationId' in lookup && lookup.operationId !== query.selector.operationId))) throw invalidLookup();
    if (lookup.kind === 'buildingServicePolicyFound' || lookup.kind === 'buildingServiceDistrictFound' ||
        lookup.kind === 'transportLineFareFound' || lookup.kind === 'transportVehicleSelectionFound' ||
        lookup.kind === 'transportLineServiceFound') {
      const receipt = lookup.receipt;
      if (lookup.sourceContext.instanceId !== lookup.originInstanceId ||
          !validSetting(lookup.target, lookup.sourceContext, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.observed !== null ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'fixedUpgradeFound') {
      const receipt = lookup.receipt;
      if (lookup.sourceContext.instanceId !== lookup.originInstanceId ||
          !validFixedUpgradeFacts(lookup.target, lookup.sourceContext, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.notificationQueued && receipt.registered ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'roadZoningFound') {
      const receipt = lookup.receipt;
      if (lookup.sourceContext.instanceId !== lookup.originInstanceId ||
          !validRoadZoningFacts(lookup.target, lookup.sourceContext, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = roadZoningVerified(receipt) ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'buildingBuildFound') {
      const receipt = lookup.receipt;
      if (lookup.sourceContext.instanceId !== lookup.originInstanceId ||
          !validBuildingBuildFacts(lookup.target, lookup.sourceContext, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.notificationQueued ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'roadBuildFound') {
      const receipt = lookup.receipt;
      if (lookup.sourceContext.instanceId !== lookup.originInstanceId ||
          !validRoadBuildFacts(lookup.target, lookup.sourceContext, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.submissionKnowledge === 'submitted' ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'zonePaintFound') {
      const receipt = lookup.receipt;
      if (lookup.sourceContext.instanceId !== lookup.originInstanceId ||
          !validZonePaintFacts(lookup.target, lookup.sourceContext, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.verifiedCells !== null && receipt.verifiedCells === receipt.plannedCells
          ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'objectNameFound') {
      const scope = lookup.sourceContext;
      const receipt = lookup.receipt;
      if (scope.instanceId !== lookup.originInstanceId || scope.gameState !== 'ready' ||
          scope.generation === '0' || !generation(scope.generation) || !validNamingFacts(lookup.target, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.readback ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'gameExitFound' && lookup.receipt !== null) {
      const mayHaveApplied = lookup.receipt.submissionKnowledge !== 'notSubmitted';
      if (lookup.state !== (mayHaveApplied ? 'unknown' : 'failed') || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
    }
    if (lookup.kind === 'saveFound') {
      const receipt = lookup.receipt;
      if (!validSaveFacts(lookup.target, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.artifact ? 'succeeded' : receipt.completionEventSuccess === false || !mayHaveApplied ? 'failed' : 'unknown';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'autosaveFound') {
      const receipt = lookup.receipt;
      if (!validAutosaveFacts(lookup.target, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = !mayHaveApplied ? 'failed' : receipt.applied && receipt.persisted
          && sameSettings(receipt.applied, receipt.persisted) ? 'succeeded' : 'unknown';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'simulationFound') {
      const receipt = lookup.receipt;
      if (!validSimulationFacts(lookup.target, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.selectedSpeed !== null ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'simulationAdvanceFound') {
      const receipt = lookup.receipt;
      if (!validAdvanceFacts(lookup.target, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded' || lookup.state === 'cancelled') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const reason = receipt.reasonCode;
        const state = receipt.submissionKnowledge === 'unknown' || reason === 'SIMULATION_ADVANCE_UNVERIFIED' ? 'unknown' :
          reason === 'SIMULATION_ADVANCE_CANCELLED' ? 'cancelled' :
          reason === 'SIMULATION_FRAME_BUDGET' || reason === 'SIMULATION_DEADLINE' ? 'succeeded' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'landPurchaseFound') {
      const receipt = lookup.receipt;
      if (!validLandPurchase(lookup.target, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded' || lookup.state === 'cancelled') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.purchased ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'developmentUnlockFound') {
      const receipt = lookup.receipt;
      if (!validDevelopmentUnlock(lookup.target, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded' || lookup.state === 'cancelled') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.unlocked ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'milestoneCloseFound') {
      const receipt = lookup.receipt;
      if (!validMilestoneClose(receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded' || lookup.state === 'cancelled') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.closed ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
  }
  return result;
}
