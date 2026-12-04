import type { TaskGoalSelector } from '@skylineslink/contracts';

type GoalSlice = { kind: 'text'; text: string; nextOffset: number | null }
  | { kind: 'items'; items: readonly string[]; nextOffset: number | null };

const isText = (section: TaskGoalSelector['section']) => section === 'title' || section === 'requestText';
const maximumOffset = (section: TaskGoalSelector['section']) => isText(section) ? section === 'title' ? 128 : 2048 : 16;

export function isTaskGoalWindow(selector: TaskGoalSelector): boolean {
  return selector.offset <= maximumOffset(selector.section) && selector.limit <= (isText(selector.section) ? 512 : 4);
}

export function sameTaskGoalWindow(a: TaskGoalSelector, b: TaskGoalSelector): boolean {
  return a.taskId === b.taskId && a.goalRevision === b.goalRevision && a.section === b.section && a.offset === b.offset && a.limit === b.limit;
}

export function matchesTaskGoalPage(selector: TaskGoalSelector, page: GoalSlice): boolean {
  if (isText(selector.section) !== (page.kind === 'text')) return false;
  let count = 0;
  if (page.kind === 'text') { for (const _ of page.text) count++; }
  else count = page.items.length;
  const end = selector.offset + count, maximum = maximumOffset(selector.section);
  return count <= selector.limit && end <= maximum && (page.nextOffset === null ||
    count === selector.limit && page.nextOffset === end && page.nextOffset < maximum);
}
