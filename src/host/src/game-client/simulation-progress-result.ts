import { requireContract, schemaIds, type SimulationProgressV3 } from '@skylineslink/contracts';
import { GameClientError } from './game-client.ts';
import { validReadScope } from './read-scope.ts';

export function requireSimulationProgress(value: unknown, expectedInstanceId?: string): SimulationProgressV3 {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '模拟帧采样或加载代次不一致。');
  try { requireContract(schemaIds.SimulationProgressV3, value); } catch { throw invalid(); }
  const result = value as SimulationProgressV3;
  if (result.kind === 'observed') {
    if (!validReadScope(result.scope, expectedInstanceId)
      || result.advancedFrames !== ((result.endFrame - result.startFrame) >>> 0)) throw invalid();
  }
  return result;
}
