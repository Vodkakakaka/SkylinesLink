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
                return (source, new OperationHistoryLookupRoadZoningFound { Kind = "roadZoningFound", Record = DeploymentContract.DecodeRoadZoningRecordV2(row.Value) });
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
        if (document.RootElement.TryGetProperty("cityPolicyRecords", out var cityPolicies))
        {
            var row = SelectOperationRow(cityPolicies, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupCityPolicyFound {
                    Kind = "cityPolicyFound", Record = DeploymentContract.DecodeCityPolicyRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("economyServiceBudgetRecords", out var serviceBudgets))
        {
            var row = SelectOperationRow(serviceBudgets, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupEconomyServiceBudgetFound {
                    Kind = "economyServiceBudgetFound", Record = DeploymentContract.DecodeEconomyServiceBudgetRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("economyLoanRecords", out var loans))
        {
            var row = SelectOperationRow(loans, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupEconomyLoanFound {
                    Kind = "economyLoanFound", Record = DeploymentContract.DecodeEconomyLoanRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("economyServiceFeeRecords", out var serviceFees))
        {
            var row = SelectOperationRow(serviceFees, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupEconomyServiceFeeFound {
                    Kind = "economyServiceFeeFound", Record = DeploymentContract.DecodeEconomyServiceFeeRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("economyTaxRecords", out var taxes))
        {
            var row = SelectOperationRow(taxes, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupEconomyTaxFound {
                    Kind = "economyTaxFound", Record = DeploymentContract.DecodeEconomyTaxRecord(row.Value) });
        }
        if (document.RootElement.TryGetProperty("transportLineColorRecords", out var colors))
        {
            var row = SelectOperationRow(colors, selector);
            if (row.HasValue)
                return (source, new OperationHistoryLookupTransportLineColorFound {
                    Kind = "transportLineColorFound", Record = DeploymentContract.DecodeTransportLineColorRecord(row.Value) });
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
