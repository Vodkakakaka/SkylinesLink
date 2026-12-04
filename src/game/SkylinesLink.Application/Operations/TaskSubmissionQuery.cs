using System;
using Newtonsoft.Json.Linq;
using SkylinesLink.Contracts;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Application.Operations
{
    public static class TaskSubmissionQueryService
    {
        public static JToken ReadCreation(OperationAuthority? authority, JToken arguments, GrantSnapshot subject,
            string instanceId, long nowUnixMs)
        {
            var query = ContractCodec.DecodeTaskCreateLookupQueryV2(arguments);
            if (authority == null) throw new OperationRejectedException("TASKS_UNAVAILABLE");
            var key = new SubmissionKey(query.SubmissionKey.WriteContextId, query.SubmissionKey.RequestId);
            TaskCreateDecisionLookupResult result;
            if (query.Source.HasValue && query.Source.Value == "history")
            {
                var selected = authority.ReadTaskSubmissionHistory(key, TaskDecisionKind.Create, subject);
                result = new TaskCreateDecisionLookupResultHistory { Kind = "history", Access = "activeAuthority",
                    Source = selected.Source.ToContractV2(), AgeMs = selected.Source.AgeAt(nowUnixMs),
                    Integrity = "sha256Verified", Lookup = PublishedLookup(selected.Record) };
            }
            else result = new TaskCreateDecisionLookupResultLive { Kind = "live", InstanceId = instanceId,
                Lookup = CreationLookup(authority.LookupTaskCreation(key, subject)) };
            return ContractCodec.EncodeTaskCreateDecisionLookup(new TaskCreateDecisionLookup { SubmissionKey = query.SubmissionKey, Result = result });
        }

        public static JToken ReadRevision(OperationAuthority? authority, JToken arguments, GrantSnapshot subject,
            string instanceId, long nowUnixMs)
        {
            var query = ContractCodec.DecodeTaskSubmissionDecisionQuery(arguments);
            if (authority == null) throw new OperationRejectedException("TASKS_UNAVAILABLE");
            var key = new SubmissionKey(query.SubmissionKey.WriteContextId, query.SubmissionKey.RequestId);
            if (!query.Source.HasValue || query.Source.Value == "live")
                return RevisionResult(authority.LookupTaskGoalRevision(key, subject), instanceId);
            var selected = authority.ReadTaskSubmissionHistory(key, TaskDecisionKind.ReviseGoal, subject);
            return ContractCodec.EncodeTaskGoalRevisionDecision(new TaskGoalRevisionDecision { SubmissionKey = query.SubmissionKey,
                Result = new TaskGoalRevisionDecisionResultHistory { Kind = "history", Access = "activeAuthority",
                    Source = selected.Source.ToContractV2(), AgeMs = selected.Source.AgeAt(nowUnixMs),
                    Integrity = "sha256Verified", Lookup = PublishedLookup(selected.Record) } });
        }

        public static JToken CreationResult(TaskDecisionLookupSnapshot result) =>
            ContractCodec.EncodeTaskCreateResult(new TaskCreateResult
                { Lookup = CreationLookup(result), SubmissionKey = Key(result.Key) });

        public static JToken RevisionResult(TaskDecisionLookupSnapshot result, string instanceId)
        {
            var decision = result.Receipt;
            TaskGoalRevisionReceipt? receipt = null;
            if (decision != null)
            {
                if (decision.Kind != "reviseGoal" || !decision.GoalRevision.HasValue || !decision.Decision.Key.Equals(result.Key))
                    throw new InvalidOperationException("Revision lookup returned a different task decision.");
                receipt = new TaskGoalRevisionReceipt { TaskId = decision.TaskId, GoalRevision = decision.GoalRevision.Value,
                    ControlVersion = decision.ControlVersion, Journal = Position(decision.Journal) };
            }
            TaskGoalRevisionDecisionResultLiveLookup lookup = result.Kind switch
            {
                "found" when receipt?.Journal != null => new TaskGoalRevisionDecisionResultLiveLookupFound { Kind = "found", Receipt = receipt },
                "pending" when receipt != null && receipt.Journal == null => new TaskGoalRevisionDecisionResultLiveLookupPending { Kind = "pending", Receipt = receipt },
                "absent" => new TaskGoalRevisionDecisionResultLiveLookupAbsent { Kind = "absent" },
                "expired" => new TaskGoalRevisionDecisionResultLiveLookupExpired { Kind = "expired" },
                "unavailable" => new TaskGoalRevisionDecisionResultLiveLookupUnavailable { Kind = "unavailable", Receipt = receipt, Reason = result.Reason! },
                _ => throw new InvalidOperationException("Unexpected task revision result.")
            };
            return ContractCodec.EncodeTaskGoalRevisionDecision(new TaskGoalRevisionDecision { SubmissionKey = Key(result.Key),
                Result = new TaskGoalRevisionDecisionResultLive { Kind = "live", InstanceId = instanceId, Lookup = lookup } });
        }

        private static TaskCreateResultLookup CreationLookup(TaskDecisionLookupSnapshot result)
        {
            var receipt = result.Receipt;
            switch (result.Kind)
            {
                case "found": return new TaskCreateResultLookupFound { Kind = "found", TaskId = receipt!.TaskId,
                    Journal = Position(receipt.Journal)! };
                case "pending": return new TaskCreateResultLookupPending { Kind = "pending", TaskId = receipt!.TaskId };
                case "absent": return new TaskCreateResultLookupAbsent { Kind = "absent" };
                case "expired": return new TaskCreateResultLookupExpired { Kind = "expired" };
                case "unavailable": return new TaskCreateResultLookupUnavailable
                    { Kind = "unavailable", TaskId = receipt?.TaskId, Reason = result.Reason! };
                default: throw new InvalidOperationException("Unexpected task creation result.");
            }
        }

        private static OperationSubmissionKey Key(SubmissionKey key) => new OperationSubmissionKey
            { WriteContextId = key.WriteContextId, RequestId = key.RequestId };

        private static TaskJournalReceipt? Position(JournalTaskReceipt? journal) => journal == null ? null : new TaskJournalReceipt
            { StoreId = journal.StoreId, Sequence = journal.Sequence };

        private static TaskDecisionHistoryLookup PublishedLookup(JournalRecord? row)
        {
            if (row == null) return new TaskDecisionHistoryLookupUnavailable { Kind = "unavailable", Reason = "HISTORY_NOT_COVERED" };
            var (taskId, kind, goal, control, decision) = row.Entry switch
            {
                TaskCreated created => (created.TaskId, "create", 1L, 1L, created.Decision),
                TaskGoalRevised revised => (revised.TaskId, "reviseGoal", revised.GoalRevision, revised.ExpectedControlVersion, revised.Decision),
                _ => throw new InvalidOperationException("Unexpected task submission in checkpoint.")
            };
            return new TaskDecisionHistoryLookupFound { Kind = "found", Receipt = new TaskHistoryDecisionReceipt
                { TaskId = taskId, DecisionKind = kind, GoalRevision = goal, ControlVersion = control, Sequence = row.Sequence,
                    Decision = TaskHistoryContractMapper.WriteDecision(decision) } };
        }
    }
}
