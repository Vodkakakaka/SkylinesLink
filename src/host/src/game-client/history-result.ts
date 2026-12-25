import { createHash } from 'node:crypto';
import { productCapability } from '../catalog/catalog.ts';
import { requireContract, schemaIds, type HistoryRecord, type HistorySourceV2,
  type NativeHistoryRequestV3, type NativeOperationCapture, type OperationHistorySource, type OperationLookupV43,
  type TransportLineFareCommand, type TransportLineFareReceipt, type EconomyTaxCommand, type EconomyTaxReceipt,
  type EconomyServiceFeeCommand, type EconomyServiceFeeReceipt,
  type TransportLineVehicleCountCommand, type TransportLineVehicleCountReceipt,
  type TransportLineServiceCommand, type TransportLineServiceReceipt,
  type TransportLineDeleteReceipt, type LineColor, type TransportLineColorCommand, type TransportLineColorReceipt,
  type TransportVehicleSelectionCommand, type TransportVehicleSelectionReceipt,
  type BuildingServicePolicyCommand, type BuildingServicePolicyReceipt,
  type RoadZoningCommandV2, type RoadZoningRecordReceiptV2,
  type OperationQueryV3, type OperationSelector,
  type AutosaveHistoryRecordTarget, type AutosaveHistoryRecordReceipt, type AutosaveHistoryValues,
  type SimulationSpeedRecordTarget, type SimulationSpeedRecordReceipt,
  type SimulationAdvanceRecordTarget, type SimulationAdvanceRecordReceipt,
  type LandPurchaseRecordTarget, type LandPurchaseRecordReceipt,
  type ObjectNameChangeRecordTarget, type ObjectNameChangeRecordReceipt, type HistoryContext,
  type ZonePaintRecordTarget, type ZonePaintRecordReceipt,
  type RoadBuildRecordTarget, type RoadBuildReceiptV2,
  type BuildingBuildCommand, type BuildingBuildRecordReceipt,
  type FixedUpgradeInstallCommandV2, type FixedUpgradeRecordReceiptV2,
  type DevelopmentUnlockRecordTarget, type DevelopmentUnlockRecordReceipt,
  type MilestoneCloseRecordReceipt,
  type SaveHistoryRecordTarget, type SaveHistoryRecordReceipt } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';
import { isLowerHex256 } from './auth-proof.ts';
import { validGeneration } from './read-scope.ts';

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

/** Validate retained facts and associations; never derive a new operation outcome. */
export function requireHistorySelection(source: Pick<HistorySourceV2, 'environmentId' | 'producerCoreManifestSha256' | 'throughSequence'>,
  record: HistoryRecord | null, selector: OperationSelector, environment?: string): void {
  if (environment !== undefined && source.environmentId !== environment || !isLowerHex256(source.producerCoreManifestSha256)) throw invalid();
  if (!record) return;
  if (record.terminalSequence > source.throughSequence || record.load.isObservationCurrent
    || record.sourceContext.instanceId !== record.originInstanceId || !validGeneration(record.sourceContext.generation, true)
    || !(record.sourceContext.gameState === 'ready'
      || record.sourceContext.gameState === 'menu' && record.sourceContext.cityId === null)) throw invalid();
  const observed = record.load.observationContext;
  if (observed !== null && (observed.instanceId !== record.originInstanceId || observed.gameState !== 'ready'
    || !validGeneration(observed.generation, true))) throw invalid();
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
  return scope.gameState === 'ready' && validGeneration(scope.generation) &&
    selection.scope.instanceId === scope.instanceId && selection.scope.generation === scope.generation &&
    isLowerHex256(target.candidateVersion) && (selection.target !== null || !selection.overwrite) &&
    (receipt === null || (receipt.submissionKnowledge !== 'notSubmitted' || receipt.plannedCells === null) &&
      (receipt.verifiedCells === null || receipt.submissionKnowledge === 'submitted' &&
        receipt.plannedCells !== null && receipt.verifiedCells <= receipt.plannedCells));
}

function validRoadBuildFacts(target: RoadBuildRecordTarget, scope: HistoryContext, receipt: RoadBuildReceiptV2 | null): boolean {
  const { query } = target;
  if (scope.gameState !== 'ready' || !validGeneration(scope.generation) ||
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
  if (source.gameState !== 'ready' || !validGeneration(source.generation) ||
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
  if (source.gameState !== 'ready' || !validGeneration(source.generation) ||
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

function roadZoningVerified(receipt: RoadZoningRecordReceiptV2): boolean {
  return receipt.observedEnabledSides !== null && receipt.cellsVerified && receipt.entrancesVerified;
}

function validRoadZoningFacts(target: RoadZoningCommandV2, source: HistoryContext,
  receipt: RoadZoningRecordReceiptV2 | null): boolean {
  if (source.gameState !== 'ready' || !validGeneration(source.generation) ||
      target.query.scope.generation !== source.generation || target.query.scope.instanceId !== source.instanceId ||
      !/^[0-9a-f]{64}$/.test(target.candidateVersion)) return false;
  if (receipt === null) return true;
  const expected = target.expectedNetAmount;
  const settled = receipt.settledNetAmount;
  if (settled !== null && (receipt.submissionKnowledge === 'notSubmitted' ||
      (expected >= 0 ? settled !== expected : settled < expected || settled > 0))) return false;
  if (receipt.submissionKnowledge !== 'submitted')
    return receipt.observedEnabledSides === null && !receipt.cellsVerified && !receipt.entrancesVerified;
  return !roadZoningVerified(receipt) || receipt.observedEnabledSides === target.query.enabledSides &&
    (expected === 0 || settled !== null);
}

type SettingTarget = Pick<BuildingServicePolicyCommand, 'expected' | 'desired'> | TransportLineFareCommand |
  TransportVehicleSelectionCommand | TransportLineServiceCommand | TransportLineVehicleCountCommand;
type SettingReceipt = BuildingServicePolicyReceipt | TransportLineFareReceipt | TransportVehicleSelectionReceipt |
  TransportLineServiceReceipt | TransportLineVehicleCountReceipt;

function validSetting(target: SettingTarget, source: HistoryContext, receipt: SettingReceipt | null): boolean {
  if (source.gameState !== 'ready' || !validGeneration(source.generation)) return false;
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
  const expected = 'expectedAmount' in target ? target.expectedAmount : 'expectedCount' in target ? target.expectedCount : target.expected;
  const desired = 'desiredAmount' in target ? target.desiredAmount : 'desiredCount' in target ? target.desiredCount : target.desired;
  return observedSetting(receipt, expected, desired);
}

function observedSetting(receipt: SettingReceipt | null, expected: number | boolean | string, desired: typeof expected): boolean {
  return receipt === null || receipt.observed === null || receipt.observed === desired &&
    (receipt.submissionKnowledge === 'submitted' || receipt.submissionKnowledge === 'notSubmitted' && expected === desired);
}

function deletionVerified(receipt: TransportLineDeleteReceipt): boolean {
  const observed = receipt.observed;
  return observed !== null && observed.lineRemoved && observed.waypointsRemaining === 0 &&
    observed.segmentsRemaining === 0 && observed.stopsMissing === 0 && observed.lineLinksRemaining === 0 &&
    observed.otherLinksMissing === 0;
}

function validDeletionReceipt(receipt: TransportLineDeleteReceipt): boolean {
  return (receipt.observed === null || receipt.submissionKnowledge === 'submitted') &&
    deletionVerified(receipt) === (receipt.reasonCode === 'TRANSPORT_LINE_DELETE_VERIFIED');
}

function colorReceiptState(target: TransportLineColorCommand, receipt: TransportLineColorReceipt): string | null {
  const sameColor = (a: LineColor, b: LineColor) =>
    a.red === b.red && a.green === b.green && a.blue === b.blue && a.alpha === b.alpha;
  const { submissionKnowledge, observed, reasonCode } = receipt;
  const desiredIsExpected = sameColor(target.desired, target.expected);
  const submitted = submissionKnowledge === 'submitted';
  const unchanged = reasonCode === 'TRANSPORT_LINE_COLOR_UNCHANGED';
  const verified = reasonCode === 'TRANSPORT_LINE_COLOR_VERIFIED';
  if (submitted && desiredIsExpected) return null;
  if (observed === null) return verified || unchanged ? null : submissionKnowledge === 'notSubmitted' ? 'failed' : 'unknown';
  const { registeredVehicles: total, matchingVehicles: matched, color } = observed;
  if (submissionKnowledge === 'notSubmitted') {
    return unchanged && total === null && matched === null && desiredIsExpected && sameColor(color, target.desired)
      ? 'succeeded' : null;
  }
  if (!submitted || unchanged || (total === null) !== (matched === null) ||
      total !== null && matched !== null && matched > total) return null;
  const complete = total !== null && sameColor(color, target.desired) && total === matched;
  if (verified !== complete) return null;
  return complete ? 'succeeded' : 'unknown';
}

function validServiceFeeReceipt(target: EconomyServiceFeeCommand, receipt: EconomyServiceFeeReceipt | null): boolean {
  return target.resource.trim().length > 0 &&
    validNumericReceipt(Math.fround(target.expectedRate), Math.fround(target.desiredRate), receipt);
}

function validNumericReceipt(expected: number, desired: number,
  receipt: Pick<EconomyServiceFeeReceipt, 'submissionKnowledge' | 'observed'> | null): boolean {
  if (receipt === null) return true;
  const same = expected === desired;
  return !(same && receipt.submissionKnowledge === 'submitted') &&
    (receipt.observed === null ||
      receipt.submissionKnowledge === (same ? 'notSubmitted' : 'submitted') && receipt.observed === desired);
}

function validTaxReceipt(target: EconomyTaxCommand, receipt: EconomyTaxReceipt | null): boolean {
  const { area, educationLevel, resource, expectedPercent, desiredPercent } = target;
  if (educationLevel !== null && area !== 'residential' ||
      resource !== null && (area === 'city' || area === 'residential')) return false;
  if (receipt === null) return true;

  const same = expectedPercent === desiredPercent;
  if (receipt.submissionKnowledge === 'submitted' && same) return false;
  const observed = receipt.observed;
  if (observed === null) return true;
  if (receipt.submissionKnowledge !== (same ? 'notSubmitted' : 'submitted') ||
      observed.selectedPercent !== desiredPercent) return false;

  const { resourceNames, commercialByResource, industrialByResource, officeByResource } = observed;
  if ([commercialByResource, industrialByResource, officeByResource].some(column => column.length !== resourceNames.length))
    return false;
  if (educationLevel !== null) return observed.residentialByEducation[educationLevel] === desiredPercent;
  if (resource !== null) {
    const index = resourceNames.indexOf(resource);
    const rates = area === 'commercial' ? commercialByResource : area === 'industrial' ? industrialByResource : officeByResource;
    return index >= 0 && rates[index] === desiredPercent;
  }
  return observed[area === 'city' ? 'cityPercent' : area === 'residential' ? 'residentialPercent' :
    area === 'commercial' ? 'commercialPercent' : area === 'industrial' ? 'industrialPercent' : 'officePercent'] === desiredPercent;
}

function requireHistoricalLookup(source: OperationHistorySource, lookup: OperationCapture['lookup'],
  selector: OperationSelector, environment: string | undefined, offline: boolean): void {
  requireMixedHistoryRange(source.checkpoint);
  requireHistorySelection(source.checkpoint, lookup.kind === 'found' ? lookup.record : null, selector, environment);
  if (lookup.kind === 'unavailable') return;
  if (lookup.kind === 'found') {
    if (lookup.record.terminalSequence <= 1) throw invalid();
    return;
  }

  const { kind, record } = lookup;
  if (source.kind !== 'mixed' || record.terminalSequence <= 1 || record.terminalSequence > source.checkpoint.throughSequence ||
      !matchesOperation(record, selector)) throw invalid();
  const scope = record.sourceContext;
  const ready = scope.gameState === 'ready' && validGeneration(scope.generation, true);
  const playing = ready && scope.generation !== '0';
  let valid: boolean;
  switch (kind) {
    case 'saveFound':
      valid = ready && validSaveFacts(record.target, record.receipt); break;
    case 'autosaveFound':
      valid = (ready || scope.gameState === 'menu' && scope.cityId === null && validGeneration(scope.generation, true)) &&
        validAutosaveFacts(record.target, record.receipt); break;
    case 'simulationFound':
      valid = ready && validSimulationFacts(record.target, record.receipt); break;
    case 'simulationAdvanceFound':
      valid = playing && validAdvanceFacts(record.target, record.receipt); break;
    case 'milestoneCloseFound':
      valid = playing && validMilestoneClose(record.receipt); break;
    case 'developmentUnlockFound':
      valid = playing && validDevelopmentUnlock(record.target, record.receipt); break;
    case 'landPurchaseFound':
      valid = playing && validLandPurchase(record.target, record.receipt); break;
    case 'gameExitFound': {
      const host = record.nativeHost;
      const observation = lookup.processObservation;
      const submitted = record.receipt.submissionKnowledge !== 'notSubmitted';
      valid = (ready || scope.gameState === 'menu' && scope.cityId === null && record.target.saveOperationId === null &&
        validGeneration(scope.generation, true)) &&
        (host ? /^[1-9][0-9]{0,18}$/.test(host.creationTime) && BigInt(host.creationTime) <= 9223372036854775807n : !submitted) &&
        (offline && submitted) === (observation !== undefined) &&
        (observation === undefined || observation.state === 'exited' || observation.exitCode === null);
      break;
    }
    case 'objectNameFound':
      valid = playing && validNamingFacts(record.target, record.receipt); break;
    case 'zonePaintFound':
      valid = validZonePaintFacts(record.target, scope, record.receipt); break;
    case 'roadBuildFound':
      valid = validRoadBuildFacts(record.target, scope, record.receipt); break;
    case 'buildingBuildFound':
      valid = validBuildingBuildFacts(record.target, scope, record.receipt); break;
    case 'fixedUpgradeFound':
      valid = validFixedUpgradeFacts(record.target, scope, record.receipt); break;
    case 'roadZoningFound':
      valid = validRoadZoningFacts(record.target, scope, record.receipt); break;
    case 'transportLineDeleteFound':
      valid = playing && validDeletionReceipt(record.receipt); break;
    case 'economyServiceFeeFound':
      valid = playing && validServiceFeeReceipt(record.target, record.receipt); break;
    case 'modActionFound':
      valid = playing && validModActionReceipt(record.target, record.receipt); break;
    case 'cityPolicyFound':
      valid = playing && validCityPolicyReceipt(record.target, record.receipt); break;
    case 'economyServiceBudgetFound':
      valid = playing && validNumericReceipt(record.target.expectedPercent, record.target.desiredPercent, record.receipt); break;
    case 'economyLoanFound':
      valid = playing && validNumericReceipt(record.target.expectedPrincipal, record.target.desiredPrincipal, record.receipt); break;
    case 'economyTaxFound':
      valid = playing && validTaxReceipt(record.target, record.receipt); break;
    case 'transportLineColorFound':
      valid = playing && colorReceiptState(record.target, record.receipt) !== null; break;
    case 'buildingServicePolicyFound':
    case 'buildingServiceDistrictFound':
    case 'transportLineFareFound':
    case 'transportVehicleSelectionFound':
    case 'transportLineServiceFound':
    case 'transportLineVehicleCountFound':
      valid = validSetting(record.target, scope, record.receipt); break;
  }
  if (!valid) throw invalid();
}

export const operationLookupRevision = productCapability('operations.get')!.schemaRevision;
export type OperationCapture = NativeOperationCapture;

export function requireOperationCapture(value: unknown, request: OperationHistoryRequest): OperationCapture {
  try { requireContract(schemaIds.NativeOperationCapture, value); }
  catch { throw invalid(); }
  const capture = value as OperationCapture;
  if (capture.environmentId !== request.environmentId || capture.profileId !== request.profileId
    || !/^[a-f0-9]{32}$/.test(capture.profileInstanceId)
    || capture.authorityEpoch > capture.authorizationRecordRevision || capture.grantEpoch > capture.authorizationRecordRevision
    || request.expectedAuthorityEpoch !== null && (capture.authorityEpoch !== request.expectedAuthorityEpoch
      || capture.grantEpoch !== request.expectedGrantEpoch || capture.profileInstanceId !== request.expectedProfileInstanceId)
    || !sameSelector(capture.selector, request.query.selector)) throw invalid();
  requireHistoricalLookup(capture.source, capture.lookup, request.query.selector, request.environmentId, true);
  return capture;
}

export function offlineLookup(capture: OperationCapture, now: number) {
  return { selector: copySelector(capture.selector), result: { kind: 'history', access: 'offlineLease', source: capture.source,
    ageMs: historyAge(capture.source.checkpoint.publishedAtUnixMs, now), integrity: 'sha256Verified', lookup: capture.lookup } } as const;
}

interface LookupExpectation {
  environment?: string;
  instanceId?: string;
  access?: 'activeAuthority' | 'offlineLease';
}

type LiveLookup = Extract<OperationLookupV43['result'], { kind: 'live' }>['lookup'];
type CityPolicyReceiptRow = Extract<LiveLookup, { kind: 'cityPolicyFound' }>;
type ModActionRow = Extract<LiveLookup, { kind: 'modActionFound' }>;

function validModActionReceipt(target: ModActionRow['target'], receipt: ModActionRow['receipt']): boolean {
  if (!isLowerHex256(target.parametersSha256)) return false;
  if (!receipt?.observed) return true;
  const { result, affected } = receipt.observed;
  return result === 'unchanged'
    ? receipt.submissionKnowledge === 'notSubmitted' && !affected
    : receipt.submissionKnowledge === 'submitted';
}

function validCityPolicyReceipt(target: CityPolicyReceiptRow['target'], receipt: CityPolicyReceiptRow['receipt']): boolean {
  const { expected, desired, policy, replaces } = target;
  const sameState = (a: typeof expected, b: typeof expected) => a.active === b.active && a.adjustment === b.adjustment;
  const nativeAmount = (amount: number | null) => amount === null || Number.isFinite(amount) && Math.fround(amount) === amount;
  if (!nativeAmount(expected.adjustment) || !nativeAmount(desired.adjustment) ||
      replaces !== null && (!desired.active || replaces.index === policy.index && replaces.version === policy.version)) return false;
  const changed = !sameState(expected, desired) || replaces !== null;
  if (!receipt) return true;
  if (!changed && receipt.submissionKnowledge === 'submitted') return false;
  return receipt.observed === null ||
    receipt.submissionKnowledge === (changed ? 'submitted' : 'notSubmitted') && sameState(receipt.observed, desired);
}

export function requireOperationLookup(query: OperationQueryV3, value: unknown, expected: LookupExpectation = {}): OperationLookupV43 {
  const invalidLookup = () => new GameClientError('INVALID_GAME_RESULT', '操作查询响应或关联未满足当前契约。');
  try { requireContract(schemaIds.OperationLookupV43, value); }
  catch { throw invalidLookup(); }
  const result = value as OperationLookupV43;
  if (!sameSelector(query.selector, result.selector) || result.result.kind !== (query.source ?? 'live')) throw invalidLookup();
  if (result.result.kind === 'history') {
    if (expected.access !== undefined && result.result.access !== expected.access) throw invalid();
    requireHistoricalLookup(result.result.source, result.result.lookup, query.selector, expected.environment,
      result.result.access === 'offlineLease');
  } else {
    if (expected.instanceId !== undefined && result.result.instanceId !== expected.instanceId) throw invalidLookup();
    const lookup = result.result.lookup;
    if (query.selector.kind === 'operationId' && (lookup.kind === 'expired' || lookup.kind === 'unavailable' && lookup.reason === 'CONTEXT_UNKNOWN'
      || ('operationId' in lookup && lookup.operationId !== query.selector.operationId))) throw invalidLookup();
    if (lookup.kind === 'modActionFound') {
      const { sourceContext: scope, receipt } = lookup;
      if (scope.instanceId !== lookup.originInstanceId || scope.gameState !== 'ready' ||
          !validGeneration(scope.generation) || !validModActionReceipt(lookup.target, receipt)) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const observed = receipt.observed?.result;
        const state = observed && observed !== 'partial' && observed !== 'requested'
          ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'economyTaxFound' || lookup.kind === 'economyServiceFeeFound' ||
        lookup.kind === 'economyLoanFound' || lookup.kind === 'economyServiceBudgetFound' || lookup.kind === 'cityPolicyFound') {
      const { sourceContext: scope, receipt } = lookup;
      const matches = lookup.kind === 'economyTaxFound'
        ? validTaxReceipt(lookup.target, lookup.receipt)
        : lookup.kind === 'economyServiceFeeFound'
          ? validServiceFeeReceipt(lookup.target, lookup.receipt)
          : lookup.kind === 'economyLoanFound'
            ? validNumericReceipt(lookup.target.expectedPrincipal, lookup.target.desiredPrincipal, lookup.receipt)
            : lookup.kind === 'economyServiceBudgetFound'
              ? validNumericReceipt(lookup.target.expectedPercent, lookup.target.desiredPercent, lookup.receipt)
              : validCityPolicyReceipt(lookup.target, lookup.receipt);
      if (scope.instanceId !== lookup.originInstanceId || scope.gameState !== 'ready' ||
          !validGeneration(scope.generation) || !matches) throw invalidLookup();
      if (receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = receipt.submissionKnowledge !== 'notSubmitted';
        const state = receipt.observed !== null ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed';
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'transportLineDeleteFound' || lookup.kind === 'transportLineColorFound') {
      const { sourceContext: scope } = lookup;
      if (scope.instanceId !== lookup.originInstanceId || scope.gameState !== 'ready' ||
          !validGeneration(scope.generation)) throw invalidLookup();
      if (lookup.receipt === null) {
        if (lookup.state === 'succeeded') throw invalidLookup();
      } else {
        const mayHaveApplied = lookup.receipt.submissionKnowledge !== 'notSubmitted';
        const state = lookup.kind === 'transportLineColorFound'
          ? colorReceiptState(lookup.target, lookup.receipt)
          : validDeletionReceipt(lookup.receipt)
            ? deletionVerified(lookup.receipt) ? 'succeeded' : mayHaveApplied ? 'unknown' : 'failed'
            : null;
        if (lookup.state !== state || lookup.mayHaveApplied !== mayHaveApplied) throw invalidLookup();
      }
    }
    if (lookup.kind === 'buildingServicePolicyFound' || lookup.kind === 'buildingServiceDistrictFound' ||
        lookup.kind === 'transportLineFareFound' || lookup.kind === 'transportVehicleSelectionFound' ||
        lookup.kind === 'transportLineServiceFound' || lookup.kind === 'transportLineVehicleCountFound') {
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
          !validGeneration(scope.generation) || !validNamingFacts(lookup.target, receipt)) throw invalidLookup();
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
