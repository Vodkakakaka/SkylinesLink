using System;
using System.Collections.Generic;
using System.Linq;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Application.Operations
{
    public sealed partial class OperationAuthority
    {
        public TaskLookupSnapshot LookupTask(string taskId, GrantSnapshot subject)
        {
            lock (sync)
            {
                Require(grants.TryRead(subject, () =>
                {
                    Require(!journal.Recovery.Incompatible, "TASKS_UNAVAILABLE");
                    ReconcileTasks();
                    if (!tasks.TryGetValue(taskId, out var task))
                    { var missing = Missing(null); return new TaskLookupSnapshot(missing.Kind, taskId, reason: missing.Reason); }
                    return TaskSummarySnapshot(task);
                }, out TaskLookupSnapshot result), "UNAUTHORIZED");
                return result;
            }
        }

        public IReadOnlyList<TaskLookupSnapshot> LookupTasks(GrantSnapshot subject)
        {
            lock (sync)
            {
                Require(grants.TryRead<IReadOnlyList<TaskLookupSnapshot>>(subject, () =>
                {
                    Require(!journal.Recovery.Incompatible, "TASKS_UNAVAILABLE");
                    Require(complete, "JOURNAL_UNAVAILABLE");
                    ReconcileTasks();
                    return Array.AsReadOnly(tasks.Values.OrderBy(task => task.Id, StringComparer.Ordinal)
                        .Select(TaskSummarySnapshot).ToArray());
                }, out var result), "UNAUTHORIZED");
                return result;
            }
        }

        private TaskLookupSnapshot TaskSummarySnapshot(TaskEntry task)
        {
            var facts = task.Facts;
            var last = facts?.Decisions.LastOrDefault();
            var evidence = last == null ? null : byKey[last.Decision.Key].Metadata;
            var position = evidence?.Position;
            return new TaskLookupSnapshot(facts == null ? "pending" : "found", task.Id, task.Origin, task.Owner, facts?.CurrentGoal.Title,
                facts?.GoalRevision, facts?.ControlVersion, facts?.IsStopped ?? false, task.StopRequested,
                task.PersistenceFailed || taskRetentionRisk?.Contains(task) == true ? "unavailable" : facts == null ? "pending" :
                    position == null ? "unavailable" : evidence!.Durability, position,
                task.Ordinary == null ? null : Receipt(task.Ordinary), task.Stop != null ? Receipt(task.Stop) :
                    task.LastStop?.Durability == "unavailable" ? Receipt(task.LastStop) : null);
        }

        public TaskDecisionLookupSnapshot LookupTaskDecision(SubmissionKey key, GrantSnapshot subject)
            => LookupTaskDecision(key, subject, null);

        public TaskDecisionLookupSnapshot LookupTaskCreation(SubmissionKey key, GrantSnapshot subject)
            => LookupTaskDecision(key, subject, "create");

        internal TaskDecisionLookupSnapshot LookupTaskGoalRevision(SubmissionKey key, GrantSnapshot subject)
            => LookupTaskDecision(key, subject, "reviseGoal");

        private TaskDecisionLookupSnapshot LookupTaskDecision(SubmissionKey key, GrantSnapshot subject, string? kind)
        {
            lock (sync)
            {
                Require(grants.TryRead(subject, () =>
                {
                    Require(!journal.Recovery.Incompatible, "TASKS_UNAVAILABLE");
                    ReconcileTasks(); if (!byKey.TryGetValue(key, out var known)) return MissingTaskDecision(key);
                    Require(known.Metadata != null && (kind == null || known.Metadata.Kind == kind), "COMMAND_KIND_MISMATCH");
                    return DecisionSnapshot(known.Metadata!);
                }, out TaskDecisionLookupSnapshot result), "UNAUTHORIZED");
                return result;
            }
        }

        public TaskDecisionLookupSnapshot LookupTaskStopDecision(string taskId, long expectedControlVersion, GrantSnapshot subject)
        {
            lock (sync)
            {
                Require(grants.TryRead(subject, () =>
                {
                    Require(!journal.Recovery.Incompatible, "TASKS_UNAVAILABLE");
                    var selectorKey = TaskCommandHash.StopKey(taskId, expectedControlVersion);
                    ReconcileTasks();
                    // 按实际逻辑决定选择原key；不能把当前命名策略当历史记录的身份。
                    if (tasks.TryGetValue(taskId, out var task) &&
                        task.LastStop?.Record is TaskStopped stopped && stopped.ExpectedControlVersion == expectedControlVersion &&
                        byKey.TryGetValue(stopped.Decision.Key, out var known) && known.Metadata != null &&
                        ReferenceEquals(known.Metadata.Task, task)) return DecisionSnapshot(known.Metadata);
                    if (!complete || !journal.IsHealthy || !journal.Recovery.DurableConfirmed)
                        return new TaskDecisionLookupSnapshot("unavailable", selectorKey, reason: "JOURNAL_UNAVAILABLE");
                    return new TaskDecisionLookupSnapshot("unavailable", selectorKey,
                        reason: task == null && retentionApplied ? "RETENTION_NOT_COVERED" : "STOP_NOT_COVERED");
                }, out TaskDecisionLookupSnapshot result), "UNAUTHORIZED");
                return result;
            }
        }

        public TaskHistorySelection ReadTaskStopHistory(string taskId, long expectedControlVersion, GrantSnapshot subject) =>
            ReadHistory(subject, published => published.SelectTaskStopDecision(taskId, expectedControlVersion));

        internal TaskHistorySelection ReadTaskSubmissionHistory(SubmissionKey key, TaskDecisionKind kind, GrantSnapshot subject) =>
            ReadHistory(subject, published => published.SelectTaskSubmission(key, kind));

        internal (HistorySourceSnapshot Source, TaskGoalPage Page) ReadTaskGoalHistory(string taskId, long goalRevision,
            TaskGoalSection section, int offset, int limit, GrantSnapshot subject) => ReadHistory(subject, published =>
        {
            ValidateGoalWindow(goalRevision, section, offset, limit);
            var goal = published.SelectTaskGoal(taskId, goalRevision);
            var page = goal == null ? new TaskGoalPage("unavailable", taskId, goalRevision, section, offset, reason: "HISTORY_NOT_COVERED")
                : SliceGoal(taskId, goal, section, offset, limit, new JournalTaskReceipt(published.Source.StoreId, goal.Sequence), "durable");
            return (published.Source, page);
        });

        public TaskGoalPage ReadTaskGoal(string taskId, long goalRevision, TaskGoalSection section, int offset, int limit, GrantSnapshot subject)
        {
            lock (sync)
            {
                Require(grants.TryRead(subject, () =>
                {
                    Require(!journal.Recovery.Incompatible, "TASKS_UNAVAILABLE");
                    ValidateGoalWindow(goalRevision, section, offset, limit);
                    ReconcileTasks();
                    if (!tasks.TryGetValue(taskId, out var task))
                    { var missing = Missing(null); return new TaskGoalPage(missing.Kind, taskId, goalRevision, section, offset, reason: missing.Reason); }
                    var facts = task.Facts?.FindGoal(goalRevision);
                    if (facts == null)
                    {
                        string state = task.Ordinary?.GoalRevision == goalRevision && task.Ordinary.Durability == "pending" ? "pending"
                            : task.PersistenceFailed || !complete || !journal.Recovery.DurableConfirmed || !journal.IsHealthy ? "unavailable" : "absent";
                        return new TaskGoalPage(state, taskId, goalRevision, section, offset,
                            reason: state == "unavailable" ? "JOURNAL_UNAVAILABLE" : null);
                    }
                    var receipt = Receipt(byKey[facts.Decision.Key].Metadata!);
                    return SliceGoal(taskId, facts, section, offset, limit, receipt.Journal, receipt.Durability);
                }, out TaskGoalPage result), "UNAUTHORIZED");
                return result;
            }
        }

        private static bool IsGoalText(TaskGoalSection section) => section == TaskGoalSection.Title || section == TaskGoalSection.RequestText;

        private static void ValidateGoalWindow(long revision, TaskGoalSection section, int offset, int limit)
        {
            AuthorizationState.ValidateCounter(revision);
            Require(Enum.IsDefined(typeof(TaskGoalSection), section) &&
                TaskGoalPaging.IsWindowValid(IsGoalText(section), section == TaskGoalSection.Title, offset, limit), "INVALID_ARGUMENT");
        }

        private static TaskGoalPage SliceGoal(string taskId, TaskGoalRevisionFacts facts, TaskGoalSection section, int offset,
            int limit, JournalTaskReceipt? journal, string durability)
        {
            if (IsGoalText(section))
            {
                string value = section == TaskGoalSection.Title ? facts.Goal.Title : facts.Goal.RequestText;
                Require(TaskGoalPaging.TrySliceText(value, offset, limit, out var text, out var nextOffset), "INVALID_ARGUMENT");
                return new TaskGoalPage("found", taskId, facts.GoalRevision, section, offset, nextOffset, text,
                    journal: journal, durability: durability);
            }
            var values = section == TaskGoalSection.ConstraintsText ? facts.Goal.ConstraintsText : facts.Goal.AcceptanceText;
            Require(offset <= values.Count, "INVALID_ARGUMENT");
            int count = Math.Min(limit, values.Count - offset), end = offset + count;
            return new TaskGoalPage("found", taskId, facts.GoalRevision, section, offset, end < values.Count ? end : (int?)null,
                items: values.Skip(offset).Take(count), journal: journal, durability: durability);
        }
    }
}
