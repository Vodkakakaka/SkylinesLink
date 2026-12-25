import type { TaskResumeQuery, TaskResumeEvidenceV6 } from '@skylineslink/contracts';
import { isLowerHex256 } from './auth-proof.ts';
import { GameClientError } from './game-client.ts';
import { validGeneration } from './read-scope.ts';

export function requireTaskResume(query: TaskResumeQuery, evidence: TaskResumeEvidenceV6, instanceId?: string): void {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '接续证据与当前连接、所选任务或保存回执不符。');
  if (evidence.taskId !== query.taskId) throw invalid();
  if (evidence.kind === 'unavailable') return;

  const { current, save, latestSaveOperationId: latest, goalRevision, loadBinding } = evidence;
  const ready = current.state === 'ready';
  if (instanceId !== undefined && current.instanceId !== instanceId ||
      !validGeneration(current.generation, current.state === 'menu') ||
      ready === (evidence.taskOriginRelation === 'notReady') ||
      loadBinding !== 'needsRecheck' && (!ready || evidence.taskOriginRelation === 'differentCity') ||
      loadBinding === 'verifiedCheckpoint' && evidence.activity !== 'open') throw invalid();

  if (save?.kind === 'verified' && (!isLowerHex256(save.fingerprint.sha256) ||
      ready === (save.currentVersionMatch === 'notReady') ||
      (save.boundGoalRevision === null ? query.saveOperationId === undefined : save.boundGoalRevision > goalRevision))) throw invalid();

  // A requested historical receipt can differ from the package currently loaded.
  // Automatic selection can prefer an earlier matching save over the latest one.
  if (query.saveOperationId !== undefined) {
    if (save?.operationId !== query.saveOperationId) throw invalid();
  } else {
    const matches = ready && evidence.taskOriginRelation !== 'differentCity' && save?.kind === 'verified' &&
      (save.currentVersionMatch === 'exact' || save.currentVersionMatch === 'assetOnly');
    if ((save?.operationId ?? null) !== latest && !(latest !== null && matches)) throw invalid();
    if (loadBinding === 'verifiedCheckpoint' && (!matches || save.currentVersionMatch !== 'exact' ||
        save.boundGoalRevision !== goalRevision)) throw invalid();
  }

  const page = evidence.checkpointPage;
  if ((page !== undefined) !== (query.checkpointPage !== undefined)) throw invalid();
  if (!page) return;
  const after = query.checkpointPage?.afterOperationId ?? '';
  const { items, nextAfterOperationId: next } = page;
  if (next !== null && (items.length !== 8 || next !== items.at(-1)?.operationId) ||
      items.some((item, index) => item.goalRevision > goalRevision || !isLowerHex256(item.fingerprint.sha256) ||
        item.operationId <= (index === 0 ? after : items[index - 1]!.operationId)))
    throw new GameClientError('INVALID_GAME_RESULT', '检查点页与任务修订或查询范围不符。');
  if (save?.kind === 'verified' && save.boundGoalRevision !== null && save.operationId > after &&
      (next === null || save.operationId <= next) && !items.some(item => item.operationId === save.operationId &&
        item.goalRevision === save.boundGoalRevision && item.metadataAssetId === save.metadataAssetId &&
        item.fingerprint.bytes === save.fingerprint.bytes && item.fingerprint.sha256 === save.fingerprint.sha256))
    throw new GameClientError('INVALID_GAME_RESULT', '检查点页与所选保存回执不符。');
}
