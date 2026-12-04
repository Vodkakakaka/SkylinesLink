import { requireContract, schemaIds, type NativeHistoryCaptureV3, type TaskCreateDecisionLookup,
  type TaskGoalReviseQuery, type TaskGoalRevisionDecision, type TaskSubmissionDecisionQuery } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';
import { isLowerHex256 } from './auth-proof.ts';
import { historyAge, requireMixedHistoryRange } from './history-result.ts';
import { requireHistoryDecisionReceipt } from './mixed-history-result.ts';

export function copyTaskSubmissionQuery(query: TaskSubmissionDecisionQuery): TaskSubmissionDecisionQuery {
  return { submissionKey: { ...query.submissionKey }, ...(query.source === undefined ? {} : { source: query.source }) };
}

interface ExpectedLookup {
  instanceId?: string;
  environment?: string;
  access?: 'activeAuthority' | 'offlineLease';
}

type DecisionKind = 'create' | 'reviseGoal';
type RevisionTarget = Pick<TaskGoalReviseQuery, 'taskId' | 'expectedGoalRevision' | 'expectedControlVersion'>;

export function requireTaskCreationLookup(query: TaskSubmissionDecisionQuery, value: unknown, expected: ExpectedLookup = {}): TaskCreateDecisionLookup {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '任务创建决定与原提交键或查询来源不符。');
  try { requireContract(schemaIds.TaskCreateDecisionLookup, value); } catch { throw invalid(); }
  const lookup = value as TaskCreateDecisionLookup;
  requireBinding(query, lookup, 'create', expected, invalid);
  return lookup;
}

export function requireTaskRevisionDecision(query: TaskSubmissionDecisionQuery, value: unknown,
  expected: ExpectedLookup & { target?: RevisionTarget } = {}): TaskGoalRevisionDecision {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '任务修订决定与原提交键、版本或查询来源不符。', expected.target !== undefined);
  try { requireContract(schemaIds.TaskGoalRevisionDecision, value); } catch { throw invalid(); }
  const decision = value as TaskGoalRevisionDecision;
  requireBinding(query, decision, 'reviseGoal', expected, invalid);
  if (decision.result.kind === 'live') {
    const { lookup } = decision.result;
    if ('receipt' in lookup && lookup.receipt !== null) {
      const { receipt } = lookup;
      if (lookup.kind === 'found' && receipt.journal === null || lookup.kind === 'pending' && receipt.journal !== null ||
        receipt.journal !== null && receipt.journal.sequence <= 1) throw invalid();
      const target = expected.target;
      if (target !== undefined && (receipt.taskId !== target.taskId || receipt.goalRevision !== target.expectedGoalRevision + 1 ||
        receipt.controlVersion !== target.expectedControlVersion)) throw invalid();
    }
  }
  return decision;
}

function requireBinding(query: TaskSubmissionDecisionQuery, lookup: TaskCreateDecisionLookup | TaskGoalRevisionDecision,
  kind: DecisionKind, expected: ExpectedLookup, invalid: () => GameClientError): void {
  const key = query.submissionKey;
  const matchesKey = (candidate: typeof key) => candidate.writeContextId === key.writeContextId && candidate.requestId === key.requestId;
  if (!matchesKey(lookup.submissionKey) || lookup.result.kind !== (query.source ?? 'live')) throw invalid();
  const result = lookup.result;
  if (result.kind === 'live') {
    if (expected.instanceId !== undefined && result.instanceId !== expected.instanceId) throw invalid();
  } else {
    const source = result.source;
    if (expected.access !== undefined && result.access !== expected.access ||
      expected.environment !== undefined && source.environmentId !== expected.environment || !isLowerHex256(source.producerCoreManifestSha256)) throw invalid();
    requireMixedHistoryRange(source);
    if (result.lookup.kind === 'found') {
      const { receipt } = result.lookup;
      if (receipt.decisionKind !== kind || kind === 'create' && receipt.controlVersion !== 1 || !matchesKey(receipt.decision.submissionKey)) throw invalid();
      requireHistoryDecisionReceipt(receipt, sequence => sequence > 1 && sequence <= source.throughSequence);
    }
  }
}

export function offlineTaskCreationLookup(query: TaskSubmissionDecisionQuery, capture: NativeHistoryCaptureV3, now: number): TaskCreateDecisionLookup {
  return requireTaskCreationLookup(query, published(query, capture, now, 'create'), { environment: capture.environmentId, access: 'offlineLease' });
}

export function offlineTaskRevisionDecision(query: TaskSubmissionDecisionQuery, capture: NativeHistoryCaptureV3, now: number): TaskGoalRevisionDecision {
  return requireTaskRevisionDecision(query, published(query, capture, now, 'reviseGoal'), { environment: capture.environmentId, access: 'offlineLease' });
}

function published(query: TaskSubmissionDecisionQuery, capture: NativeHistoryCaptureV3, now: number, kind: DecisionKind) {
  const result = capture.result;
  if (result.kind !== 'taskDecision' && result.kind !== 'notCovered')
    throw new GameClientError('INVALID_HISTORY_RESULT', '历史结果不包含可关联的任务决定。');
  if (result.kind === 'taskDecision' && result.receipt.decisionKind !== kind)
    throw new GameClientError('COMMAND_KIND_MISMATCH', '原提交键属于其他任务决定。');
  return { submissionKey: query.submissionKey, result: {
    kind: 'history', access: 'offlineLease', source: capture.source, ageMs: historyAge(capture.source.publishedAtUnixMs, now),
    integrity: 'sha256Verified', lookup: result.kind === 'taskDecision' ? { kind: 'found', receipt: result.receipt }
      : { kind: 'unavailable', reason: 'HISTORY_NOT_COVERED' },
  } };
}
