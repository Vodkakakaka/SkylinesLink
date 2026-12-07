using System;
using System.Collections.Generic;
using System.Text.Json;
using SkylinesLink.Deployment.Generated;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Deployment;

internal static partial class HistoryCheckpointV2
{
    internal static (HistorySourceV2 Source, NativeHistoryCaptureV2Result Result) Select(
        byte[] frame, string environment, NativeHistoryQuery query)
    {
        using var document = ValidateDocument(frame, environment, out _);
        var root = BaseDocument(document);
        var result = SelectValidated(root, query);
        // Only independent small DTOs escape the complete validation scope.
        return (DeploymentContract.DecodeHistorySourceV2(root.GetProperty("source")), result);
    }

    private static NativeHistoryCaptureV2Result SelectValidated(JsonElement root, NativeHistoryQuery query) => query switch
        {
            NativeHistoryQueryOperation operation when operation.Kind == "operation" =>
                SelectOperation(root.GetProperty("records"), operation.Selector),
            NativeHistoryQueryTask task when task.Kind == "task" && ValidIdentity(task.TaskId) =>
                SelectTask(root.GetProperty("taskRecords"), task.TaskId),
            NativeHistoryQueryTaskDecision decision when decision.Kind == "taskDecision" && ValidKey(decision.SubmissionKey) =>
                SelectTaskDecision(root.GetProperty("taskRecords"), decision.SubmissionKey),
            NativeHistoryQueryTaskGoal goal when goal.Kind == "taskGoal" =>
                SelectTaskGoal(root.GetProperty("taskRecords"), goal),
            _ => throw InvalidRequest()
        };

    private static NativeHistoryCaptureV2Result SelectOperation(JsonElement records, OperationSelector selector)
    {
        var record = SelectOperationRow(records, selector);
        return record.HasValue ? new NativeHistoryCaptureV2ResultOperation
            { Kind = "operation", Record = DeploymentContract.DecodeHistoryRecord(record.Value) } : NotCovered();
    }

    internal static (OperationHistorySource Source, OperationHistoryLookup Lookup) SelectOperationHistory(
        byte[] frame, string environment, OperationSelector selector)
    {
        using var document = ValidateDocument(frame, environment, out var loadReasons);
        var root = BaseDocument(document);
        var source = new OperationHistorySourceMixed { Kind = "mixed", Checkpoint = DeploymentContract.DecodeHistorySourceV2(root.GetProperty("source")) };
        var load = SelectOperationRow(root.GetProperty("records"), selector);
        if (load.HasValue)
        {
            var record = DeploymentContract.DecodeHistoryRecord(load.Value);
            string? reason = null;
            loadReasons?.TryGetValue(record.TerminalSequence, out reason);
            return (source, new OperationHistoryLookupFound { Kind = "found", Record = record, ReasonCode = reason });
        }
        if (document.RootElement.TryGetProperty("saveRecords", out var saves))
        {
            var save = SelectOperationRow(saves, selector);
            if (save.HasValue) return (source, new OperationHistoryLookupSaveFound { Kind = "saveFound", Record = DeploymentContract.DecodeSaveHistoryRecord(save.Value) });
        }
        if (document.RootElement.TryGetProperty("autosaveRecords", out var autosaves))
        {
            var autosave = SelectOperationRow(autosaves, selector);
            if (autosave.HasValue) return (source, new OperationHistoryLookupAutosaveFound { Kind = "autosaveFound", Record = DeploymentContract.DecodeAutosaveHistoryRecord(autosave.Value) });
        }
        if (document.RootElement.TryGetProperty("simulationRecords", out var simulations))
        {
            var simulation = SelectOperationRow(simulations, selector);
            if (simulation.HasValue) return (source, new OperationHistoryLookupSimulationFound { Kind = "simulationFound", Record = DeploymentContract.DecodeSimulationSpeedRecord(simulation.Value) });
        }
        if (document.RootElement.TryGetProperty("advanceRecords", out var advances))
        {
            var advance = SelectOperationRow(advances, selector);
            if (advance.HasValue) return (source, new OperationHistoryLookupSimulationAdvanceFound { Kind = "simulationAdvanceFound", Record = DeploymentContract.DecodeSimulationAdvanceRecord(advance.Value) });
        }
        if (document.RootElement.TryGetProperty("milestoneRecords", out var milestones))
        {
            var milestone = SelectOperationRow(milestones, selector);
            if (milestone.HasValue) return (source, new OperationHistoryLookupMilestoneCloseFound { Kind = "milestoneCloseFound", Record = DeploymentContract.DecodeMilestoneCloseRecord(milestone.Value) });
        }
        if (document.RootElement.TryGetProperty("developmentRecords", out var developments))
        {
            var development = SelectOperationRow(developments, selector);
            if (development.HasValue) return (source, new OperationHistoryLookupDevelopmentUnlockFound { Kind = "developmentUnlockFound", Record = DeploymentContract.DecodeDevelopmentUnlockRecord(development.Value) });
        }
        if (document.RootElement.TryGetProperty("landPurchaseRecords", out var purchases))
        {
            var purchase = SelectOperationRow(purchases, selector);
            if (purchase.HasValue) return (source, new OperationHistoryLookupLandPurchaseFound { Kind = "landPurchaseFound", Record = DeploymentContract.DecodeLandPurchaseRecord(purchase.Value) });
        }
        if (document.RootElement.TryGetProperty("gameExitRecords", out var exits))
        {
            var exit = SelectOperationRow(exits, selector);
            if (exit.HasValue) return (source, new OperationHistoryLookupGameExitFound { Kind = "gameExitFound", Record = DeploymentContract.DecodeGameExitRecord(exit.Value) });
        }
        if (document.RootElement.TryGetProperty("objectNameRecords", out var names))
        {
            var name = SelectOperationRow(names, selector);
            if (name.HasValue) return (source, new OperationHistoryLookupObjectNameFound { Kind = "objectNameFound", Record = DeploymentContract.DecodeObjectNameChangeRecord(name.Value) });
        }
        if (document.RootElement.TryGetProperty("zonePaintRecords", out var paint))
        {
            var row = SelectOperationRow(paint, selector);
            if (row.HasValue) return (source, new OperationHistoryLookupZonePaintFound { Kind = "zonePaintFound", Record = DeploymentContract.DecodeZonePaintRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("roadBuildRecords", out var roads))
        {
            var row = SelectOperationRow(roads, selector);
            if (row.HasValue) return (source, new OperationHistoryLookupRoadBuildFound { Kind = "roadBuildFound", Record = DeploymentContract.DecodeRoadBuildRecordV2(row.Value) });
        }
        if (document.RootElement.TryGetProperty("buildingBuildRecords", out var buildings))
        {
            var row = SelectOperationRow(buildings, selector);
            if (row.HasValue) return (source, new OperationHistoryLookupBuildingBuildFound { Kind = "buildingBuildFound", Record = DeploymentContract.DecodeBuildingBuildRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("fixedUpgradeRecords", out var upgrades))
        {
            var row = SelectOperationRow(upgrades, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupFixedUpgradeFound { Kind = "fixedUpgradeFound", Record = DeploymentContract.DecodeFixedUpgradeRecordV2(row.Value) });
        }
        if (document.RootElement.TryGetProperty("roadZoningRecords", out var zoning))
        {
            var row = SelectOperationRow(zoning, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupRoadZoningFound { Kind = "roadZoningFound", Record = row.Value.GetProperty("target").TryGetProperty("expectedNetAmount", out _)
                    ? DeploymentContract.DecodeRoadZoningRecordV2(row.Value) : ExpandRoadZoning(DeploymentContract.DecodeRoadZoningRecord(row.Value)) });
        }
        if (document.RootElement.TryGetProperty("buildingServicePolicyRecords", out var policies))
        {
            var row = SelectOperationRow(policies, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupBuildingServicePolicyFound { Kind = "buildingServicePolicyFound", Record = DeploymentContract.DecodeBuildingServicePolicyRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("buildingServiceDistrictRecords", out var districts))
        {
            var row = SelectOperationRow(districts, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupBuildingServiceDistrictFound { Kind = "buildingServiceDistrictFound", Record = DeploymentContract.DecodeBuildingServiceDistrictRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("transportLineFareRecords", out var fares))
        {
            var row = SelectOperationRow(fares, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupTransportLineFareFound { Kind = "transportLineFareFound", Record = DeploymentContract.DecodeTransportLineFareRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("transportLineVehicleCountRecords", out var counts))
        {
            var row = SelectOperationRow(counts, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupTransportLineVehicleCountFound { Kind = "transportLineVehicleCountFound", Record = DeploymentContract.DecodeTransportLineVehicleCountRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("transportLineDeleteRecords", out var deletions))
        {
            var row = SelectOperationRow(deletions, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupTransportLineDeleteFound {
                    Kind = "transportLineDeleteFound", Record = DeploymentContract.DecodeTransportLineDeleteRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("transportLineServiceRecords", out var services))
        {
            var row = SelectOperationRow(services, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupTransportLineServiceFound { Kind = "transportLineServiceFound", Record = DeploymentContract.DecodeTransportLineServiceRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("transportVehicleSelectionRecords", out var selections))
        {
            var row = SelectOperationRow(selections, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupTransportVehicleSelectionFound { Kind = "transportVehicleSelectionFound", Record = DeploymentContract.DecodeTransportVehicleSelectionRecord(row.Value) });
        }
        return (source, new OperationHistoryLookupUnavailable { Kind = "unavailable", Reason = "HISTORY_NOT_COVERED" });
    }

    private static RoadZoningRecordV2 ExpandRoadZoning(RoadZoningRecord record) => new() {
        TerminalSequence = record.TerminalSequence, OperationId = record.OperationId, SubmissionKey = record.SubmissionKey,
        SourceContext = record.SourceContext,
        Target = new RoadZoningCommandV2 { Query = record.Target.Query, CandidateVersion = record.Target.CandidateVersion, ExpectedNetAmount = 0 },
        Receipt = new RoadZoningRecordReceiptV2 {
            SubmissionKnowledge = record.Receipt.SubmissionKnowledge, ReasonCode = record.Receipt.ReasonCode,
            ObservedEnabledSides = record.Receipt.ObservedEnabledSides, CellsVerified = record.Receipt.CellsVerified,
            EntrancesVerified = record.Receipt.EntrancesVerified, SettledNetAmount = null
        }
    };

    private static JsonElement? SelectOperationRow(JsonElement records, OperationSelector selector)
    {
        bool valid = selector switch
        {
            OperationSelectorOperationId id => id.Kind == "operationId" && ValidIdentity(id.OperationId),
            OperationSelectorSubmissionKey key => key.Kind == "submissionKey" && ValidKey(key.SubmissionKey),
            _ => false
        };
        if (!valid) throw InvalidRequest();
        foreach (var record in records.EnumerateArray())
        {
            bool matches = selector switch
            {
                OperationSelectorOperationId id => Text(record, "operationId") == id.OperationId,
                OperationSelectorSubmissionKey key => MatchesKey(record.GetProperty("submissionKey"), key.SubmissionKey),
                _ => false
            };
            if (matches) return record;
        }
        return null;
    }

    private static NativeHistoryCaptureV2Result SelectTask(JsonElement records, string taskId)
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
        return new NativeHistoryCaptureV2ResultTask { Kind = "task", Summary =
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

    private static NativeHistoryCaptureV2Result SelectTaskDecision(JsonElement records, OperationSubmissionKey key)
    {
        foreach (var row in records.EnumerateArray())
        {
            var entry = row.GetProperty("entry");
            var decision = entry.GetProperty("decision");
            if (!MatchesKey(decision.GetProperty("submissionKey"), key)) continue;
            return new NativeHistoryCaptureV2ResultTaskDecision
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

    private static NativeHistoryCaptureV2Result SelectTaskGoal(JsonElement records, NativeHistoryQueryTaskGoal query)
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
            return new NativeHistoryCaptureV2ResultTaskGoal { Kind = "taskGoal", Page = page };
        }
        return NotCovered();
    }

    private static long DecisionControlVersion(JsonElement entry) =>
        Number(entry, Text(entry, "kind") == "taskGoalRevised" ? "expectedControlVersion" : "controlVersion");
    private static bool ValidIdentity(string? value) => TaskJournalRules.IsTextValid(value, 128);
    private static bool ValidKey(OperationSubmissionKey? value) =>
        value is not null && ValidIdentity(value.WriteContextId) && ValidIdentity(value.RequestId);
    private static bool MatchesKey(JsonElement value, OperationSubmissionKey key) =>
        Text(value, "writeContextId") == key.WriteContextId && Text(value, "requestId") == key.RequestId;
    private static NativeHistoryCaptureV2Result NotCovered() => new NativeHistoryCaptureV2ResultNotCovered { Kind = "notCovered" };
    private static HistoryReadException InvalidRequest() => new(HistoryReadCode.InvalidRequest);
}
