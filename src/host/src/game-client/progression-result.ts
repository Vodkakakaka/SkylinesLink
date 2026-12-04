import { requireContract, schemaIds, type ProgressionStateV2 } from '@skylineslink/contracts';
import { validReadScope } from './read-scope.ts';
import { GameClientError } from './game-client.ts';

export function requireProgression(value: unknown, expectedInstanceId?: string): ProgressionStateV2 {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '进度观测或加载代次不一致。');
  try { requireContract(schemaIds.ProgressionStateV2, value); } catch { throw invalid(); }
  const result = value as ProgressionStateV2;
  if (result.kind === 'unavailable') return result;
  const { land, milestoneRewards, tileExpansion, achievements } = result;
  const tileDetails = tileExpansion.settings !== null || tileExpansion.grantedStartingPermits !== null;
  if (!validReadScope(result.scope, expectedInstanceId)
    || land && (land.ownedTiles > land.registeredTiles || land.startTiles > land.registeredTiles)
    || tileDetails && (tileExpansion.provider.kind !== 'loaded' || !tileExpansion.provider.reviewedBuild)
    || achievements.fixerMonitoring !== null && (achievements.fixer.kind !== 'loaded' || !achievements.fixer.reviewedBuild)
    || milestoneRewards?.some((reward, i) => i > 0 && reward.index <= milestoneRewards[i - 1]!.index)) throw invalid();
  return result;
}
