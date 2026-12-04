import { requireContract, schemaIds, type TaskListV2 } from '@skylineslink/contracts';
import { isDeploymentIdentifier } from '../shared/identifiers.ts';
import { GameClientError } from './game-client.ts';

export function requireTaskList(value: unknown, instanceId: string): TaskListV2 {
  const invalid = () => new GameClientError('INVALID_GAME_RESULT', '任务清单与当前连接或已确认的任务状态不一致。');
  try { requireContract(schemaIds.TaskListV2, value); } catch { throw invalid(); }
  const result = value as TaskListV2;
  if (result.instanceId !== instanceId) throw invalid();
  let previousId: string | undefined;
  for (const task of result.tasks) {
    const pending = task.goalRevision === null;
    if (previousId !== undefined && previousId >= task.taskId ||
      !isDeploymentIdentifier(task.ownerProfileId) || !/^[a-f0-9]{32}$/.test(task.ownerProfileInstanceId) ||
      !/^(0|[1-9][0-9]{0,18})$/.test(task.origin.generation) || BigInt(task.origin.generation) > 9223372036854775807n ||
      task.origin.cityId === null && task.origin.generation === '0' ||
      pending !== (task.controlVersion === null) || pending !== (task.title === null) ||
      (pending ? task.durability === 'durable' || task.stopRequested || task.isStopped
        : task.durability === 'pending' || task.isStopped && !task.stopRequested)) throw invalid();
    previousId = task.taskId;
  }
  return result;
}
