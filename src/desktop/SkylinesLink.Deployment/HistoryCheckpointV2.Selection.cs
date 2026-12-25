using System;
using System.Collections.Generic;
using System.Text.Json;
using SkylinesLink.Deployment.Generated;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Deployment;

internal static partial class HistoryCheckpointV2
{
    internal static (OperationHistorySource Source, OperationHistoryLookup Lookup) SelectOperationHistory(
        byte[] frame, string environment, OperationSelector selector)
    {
        using var document = ValidateDocument(frame, environment, out var loadReasons);
        var root = BaseDocument(document);
        var source = new OperationHistorySource { Kind = "mixed", Checkpoint = DeploymentContract.DecodeHistorySourceV2(root.GetProperty("source")) };
        var load = SelectOperationRow(root.GetProperty("records"), selector);
        if (load.HasValue)
        {
            var record = DeploymentContract.DecodeHistoryRecord(load.Value);
            string? reason = null;
            loadReasons?.TryGetValue(record.TerminalSequence, out reason);
            return (source, new OperationHistoryLookupFound { Kind = "found", Record = record, ReasonCode = reason });
        }
        var match = DeploymentContract.SelectMixedOperation(document.RootElement, rows => SelectOperationRow(rows, selector));
        return (source, match ?? new OperationHistoryLookupUnavailable { Kind = "unavailable", Reason = "HISTORY_NOT_COVERED" });
    }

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
    private static bool ValidIdentity(string? value) => TaskJournalRules.IsTextValid(value, 128);
    private static bool ValidKey(OperationSubmissionKey? value) =>
        value is not null && ValidIdentity(value.WriteContextId) && ValidIdentity(value.RequestId);
    private static bool MatchesKey(JsonElement value, OperationSubmissionKey key) =>
        Text(value, "writeContextId") == key.WriteContextId && Text(value, "requestId") == key.RequestId;
    private static HistoryReadException InvalidRequest() => new(HistoryReadCode.InvalidRequest);
}
