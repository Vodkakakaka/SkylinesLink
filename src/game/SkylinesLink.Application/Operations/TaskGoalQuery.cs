using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public static class TaskGoalQueryService
    {
        public static JToken Execute(OperationAuthority? authority, JToken arguments, GrantSnapshot subject,
            string instanceId, long nowUnixMs)
        {
            if (authority == null) throw new OperationRejectedException("TASKS_UNAVAILABLE");
            var query = ContractCodec.DecodeTaskGoalQuery(arguments);
            var selector = query.Selector;
            var section = selector.Section switch
            {
                "title" => TaskGoalSection.Title,
                "requestText" => TaskGoalSection.RequestText,
                "constraintsText" => TaskGoalSection.ConstraintsText,
                "acceptanceText" => TaskGoalSection.AcceptanceText,
                _ => throw new OperationRejectedException("INVALID_ARGUMENT")
            };
            int offset = (int)selector.Offset, limit = (int)selector.Limit;
            TaskGoalLookupSource source;
            TaskGoalPage page;
            if (query.Source.HasValue && query.Source.Value == "history")
            {
                var selected = authority.ReadTaskGoalHistory(selector.TaskId, selector.GoalRevision, section, offset, limit, subject);
                source = new TaskGoalLookupSourceHistory { Kind = "history", Access = "activeAuthority",
                    Checkpoint = selected.Source.ToContractV2(), AgeMs = selected.Source.AgeAt(nowUnixMs), Integrity = "sha256Verified" };
                page = selected.Page;
            }
            else
            {
                source = new TaskGoalLookupSourceLive { Kind = "live", InstanceId = instanceId };
                page = authority.ReadTaskGoal(selector.TaskId, selector.GoalRevision, section, offset, limit, subject);
            }
            return ContractCodec.EncodeTaskGoalLookup(new TaskGoalLookup { Selector = selector, Source = source, Result = Result(page) });
        }

        private static TaskGoalLookupResult Result(TaskGoalPage page)
        {
            switch (page.Kind)
            {
                case "pending": return new TaskGoalLookupResultPending { Kind = "pending" };
                case "absent": return new TaskGoalLookupResultAbsent { Kind = "absent" };
                case "unavailable": return new TaskGoalLookupResultUnavailable { Kind = "unavailable", Reason = page.Reason! };
                case "found":
                    var journal = page.Journal == null ? null : new TaskJournalReceipt
                        { StoreId = page.Journal.StoreId, Sequence = page.Journal.Sequence };
                    if (page.Text != null)
                        return new TaskGoalLookupResultText { Kind = "text", Text = page.Text, NextOffset = page.NextOffset,
                            Journal = journal, Durability = page.Durability };
                    return new TaskGoalLookupResultItems { Kind = "items", Items = page.Items.ToList(), NextOffset = page.NextOffset,
                        Journal = journal, Durability = page.Durability };
                default: throw new InvalidOperationException("Unexpected task goal result.");
            }
        }
    }
}
