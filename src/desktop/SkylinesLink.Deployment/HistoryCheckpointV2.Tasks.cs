using System;
using System.Collections.Generic;
using System.Text.Json;
using SkylinesLink.Deployment.Generated;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Deployment;

internal static partial class HistoryCheckpointV2
{
    internal static (HistorySourceV2 Source, NativeTaskCaptureResult Result) SelectTaskHistory(
        byte[] frame, string environment, NativeHistoryQueryV3 query)
    {
        using var document = ValidateDocument(frame, environment, out _);
        var root = BaseDocument(document);
        var records = root.GetProperty("taskRecords");
        NativeTaskCaptureResult result = query switch
        {
            NativeHistoryQueryV3Tasks tasks when tasks.Kind == "tasks" => SelectTasks(records),
            NativeHistoryQueryV3TaskStopDecision stop when stop.Kind == "taskStopDecision" =>
                SelectTaskStopDecision(records, stop),
            NativeHistoryQueryV3Task single when single.Kind == "task" && ValidIdentity(single.TaskId) =>
                SelectTask(records, single.TaskId),
            NativeHistoryQueryV3TaskDecision decision when decision.Kind == "taskDecision" && ValidKey(decision.SubmissionKey) =>
                SelectTaskDecision(records, decision.SubmissionKey),
            NativeHistoryQueryV3TaskGoal goal when goal.Kind == "taskGoal" => SelectTaskGoal(records, goal),
            _ => throw InvalidRequest()
        };
        return (DeploymentContract.DecodeHistorySourceV2(root.GetProperty("source")), result);
    }

    private static NativeTaskCaptureResult SelectTasks(JsonElement records)
    {
        var tasks = new Dictionary<string, TaskSummaryRows>(StringComparer.Ordinal);
        foreach (var row in records.EnumerateArray())
        {
            var entry = row.GetProperty("entry");
            string taskId = Text(entry, "taskId"), kind = Text(entry, "kind");
            if (!tasks.TryGetValue(taskId, out var task))
            {
                if (tasks.Count >= TaskJournalRules.MaximumTasks) throw Corrupt();
                tasks.Add(taskId, task = new TaskSummaryRows());
            }
            if (kind == "taskCreated") task.Created = row;
            if (kind == "taskCreated" || kind == "taskGoalRevised") task.Goal = row;
            task.Last = row;
        }
        var ids = new List<string>(tasks.Keys);
        ids.Sort(StringComparer.Ordinal);
        var summaries = new List<TaskHistorySummary>(ids.Count);
        foreach (var id in ids)
        {
            var task = tasks[id];
            if (!task.Created.HasValue || !task.Goal.HasValue || !task.Last.HasValue) throw Corrupt();
            summaries.Add(BuildTaskSummary(id, task.Created.Value, task.Goal.Value, task.Last.Value));
        }
        return new NativeTaskCaptureResultTasks { Kind = "tasks", Tasks = summaries };
    }

    private static NativeTaskCaptureResult SelectTaskStopDecision(JsonElement records, NativeHistoryQueryV3TaskStopDecision query)
    {
        if (!ValidIdentity(query.TaskId) || query.ExpectedControlVersion < 1 || query.ExpectedControlVersion > TaskJournalRules.MaximumCounter)
            throw InvalidRequest();
        foreach (var row in records.EnumerateArray())
        {
            var entry = row.GetProperty("entry");
            if (Text(entry, "kind") != "taskStopped" || Text(entry, "taskId") != query.TaskId ||
                Number(entry, "expectedControlVersion") != query.ExpectedControlVersion) continue;
            // The persisted key is authoritative, including recovered keys from
            // an older naming policy. A miss never proves current absence.
            return new NativeTaskCaptureResultTaskDecision { Kind = "taskDecision", Receipt = BuildTaskDecisionReceipt(row) };
        }
        return new NativeTaskCaptureResultNotCovered { Kind = "notCovered" };
    }

    // At most eight borrowed row triples, disposed with the complete validated
    // document. Only copied summary values escape SelectV3.
    private sealed class TaskSummaryRows
    {
        internal JsonElement? Created, Goal, Last;
    }

    private static NativeTaskCaptureResult SelectTask(JsonElement records, string taskId)
    {
        JsonElement? created = null, goal = null, last = null;
        foreach (var row in records.EnumerateArray())
        {
            var entry = row.GetProperty("entry");
            if (Text(entry, "taskId") != taskId) continue;
            string kind = Text(entry, "kind");
            if (kind == "taskCreated") created = row;
            if (kind == "taskCreated" || kind == "taskGoalRevised") goal = row;
            last = row;
        }
        if (!created.HasValue) return NotCovered();
        if (!goal.HasValue || !last.HasValue) throw Corrupt();
        return new NativeTaskCaptureResultTask { Kind = "task", Summary =
            BuildTaskSummary(taskId, created.Value, goal.Value, last.Value) };
    }

    private static TaskHistorySummary BuildTaskSummary(string taskId, JsonElement first, JsonElement goal, JsonElement lastRow)
    {
        // Complete-chain validation has already established these rows and CAS.
        var firstDecision = DeploymentContract.DecodeTaskDecision(first.GetProperty("entry").GetProperty("decision"));
        // The V2/V3 summary contract requires a persistent city ID. The
        // checkpoint still supports original decisions, goals and operations.
        string cityId = firstDecision.Source.CityId ?? throw new HistoryReadException(HistoryReadCode.Incompatible);
        var goalEntry = goal.GetProperty("entry");
        var lastEntry = lastRow.GetProperty("entry");
        bool stopped = Text(lastEntry, "kind") == "taskStopped";
        return new TaskHistorySummary
        {
            TaskId = taskId, CityId = cityId, Owner = firstDecision.Actor,
            Title = Text(goalEntry.GetProperty("goal"), "title"), GoalRevision = Number(goalEntry, "goalRevision"),
            ControlVersion = DecisionControlVersion(lastEntry), IsStopped = stopped,
            CreatedSequence = Number(first, "sequence"), LastDecisionSequence = Number(lastRow, "sequence")
        };
    }

    private static NativeTaskCaptureResult SelectTaskDecision(JsonElement records, OperationSubmissionKey key)
    {
        foreach (var row in records.EnumerateArray())
        {
            var entry = row.GetProperty("entry");
            var decision = entry.GetProperty("decision");
            if (!MatchesKey(decision.GetProperty("submissionKey"), key)) continue;
            return new NativeTaskCaptureResultTaskDecision
            { Kind = "taskDecision", Receipt = BuildTaskDecisionReceipt(row) };
        }
        return NotCovered();
    }

    private static TaskHistoryDecisionReceipt BuildTaskDecisionReceipt(JsonElement row)
    {
        var entry = row.GetProperty("entry");
        string kind = Text(entry, "kind");
        return new TaskHistoryDecisionReceipt
        {
            TaskId = Text(entry, "taskId"), DecisionKind = kind switch
            { "taskCreated" => "create", "taskGoalRevised" => "reviseGoal", "taskStopped" => "stop", _ => throw Corrupt() },
            GoalRevision = kind == "taskStopped" ? null : Number(entry, "goalRevision"),
            ControlVersion = DecisionControlVersion(entry), Sequence = Number(row, "sequence"),
            Decision = DeploymentContract.DecodeTaskDecision(entry.GetProperty("decision"))
        };
    }

    private static NativeTaskCaptureResult SelectTaskGoal(JsonElement records, NativeHistoryQueryV3TaskGoal query)
    {
        bool text = query.Section is "title" or "requestText";
        bool items = query.Section is "constraintsText" or "acceptanceText";
        if (!ValidIdentity(query.TaskId) || query.GoalRevision < 1 || query.GoalRevision > TaskJournalRules.MaximumCounter ||
            (!text && !items) || !TaskGoalPaging.IsWindowValid(text, query.Section == "title", query.Offset, query.Limit)) throw InvalidRequest();
        foreach (var row in records.EnumerateArray())
        {
            var entry = row.GetProperty("entry");
            if (Text(entry, "taskId") != query.TaskId || Text(entry, "kind") == "taskStopped" ||
                Number(entry, "goalRevision") != query.GoalRevision) continue;
            var goal = entry.GetProperty("goal");
            TaskHistoryGoalPage page;
            if (text)
            {
                if (!TaskGoalPaging.TrySliceText(Text(goal, query.Section), (int)query.Offset, (int)query.Limit, out var content, out var next))
                    throw InvalidRequest();
                page = new TaskHistoryGoalPageText
                {
                    Kind = "text", TaskId = query.TaskId, GoalRevision = query.GoalRevision, Section = query.Section,
                    Offset = query.Offset, NextOffset = next, Text = content, Sequence = Number(row, "sequence")
                };
            }
            else
            {
                var values = goal.GetProperty(query.Section);
                int total = values.GetArrayLength(), offset = checked((int)query.Offset);
                if (offset > total) throw InvalidRequest();
                int end = Math.Min(total, offset + checked((int)query.Limit));
                var selected = new List<string>(end - offset);
                for (int index = offset; index < end; index++) selected.Add(values[index].GetString()!);
                page = new TaskHistoryGoalPageItems
                {
                    Kind = "items", TaskId = query.TaskId, GoalRevision = query.GoalRevision, Section = query.Section,
                    Offset = query.Offset, NextOffset = end < total ? (long?)end : null, Items = selected, Sequence = Number(row, "sequence")
                };
            }
            return new NativeTaskCaptureResultTaskGoal { Kind = "taskGoal", Page = page };
        }
        return NotCovered();
    }

    private static long DecisionControlVersion(JsonElement entry) =>
        Number(entry, Text(entry, "kind") == "taskGoalRevised" ? "expectedControlVersion" : "controlVersion");
    private static NativeTaskCaptureResult NotCovered() => new NativeTaskCaptureResultNotCovered { Kind = "notCovered" };
}
