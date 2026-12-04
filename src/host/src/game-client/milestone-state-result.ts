import { requireContract, schemaIds, type MilestoneState } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';
import { validReadScope } from './read-scope.ts';

export function requireMilestoneState(value: unknown, expectedInstanceId?: string): MilestoneState {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '里程碑状态或加载代次不一致。');
  try { requireContract(schemaIds.MilestoneState, value); } catch { throw invalid(); }
  const result = value as MilestoneState;
  if (result.kind === 'state') {
    if (!validReadScope(result.scope, expectedInstanceId)
      || result.pending?.close === 'AVAILABLE' && (result.unlockAll || result.pending.index > result.achievedMilestone)) throw invalid();
  }
  return result;
}
