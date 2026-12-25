using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using SkylinesLink.Deployment.Generated;
using SkylinesLink.Shared.Operations;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Deployment;

/// <summary>Validates the complete mixed checkpoint before any bounded selection can escape.</summary>
[SupportedOSPlatform("windows")]
internal static partial class HistoryCheckpointV2
{
    internal const int CurrentRevision = PrivateHistoryLimits.CurrentMixedRevision;
    internal const int MaximumFileBytes = PrivateHistoryLimits.MaximumFileBytes;
    internal const int MaximumPayloadBytes = MaximumFileBytes - 44;
    private const int MaximumJournalFrames = 129;
    private const int FixedProjectionAllowance = PrivateHistoryLimits.FixedProjectionAllowance;

    // The caller owns the returned document and must dispose it after copying
    // its selected bounded result. No whole-document DTO tree is materialized.
    internal static JsonDocument ValidateDocument(byte[] frame, string environment, out Dictionary<long, string>? loadReasons)
    {
        loadReasons = null;
        if (frame is null || frame.Length < 45 || !frame.AsSpan(0, 4).SequenceEqual("SLHC"u8)) throw Corrupt();
        int revision = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(4, 2));
        if (revision != CurrentRevision)
            throw new HistoryReadException(HistoryReadCode.Incompatible);
        if (frame.Length > MaximumFileBytes || BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(6, 2)) != 0) throw Corrupt();
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(8, 4));
        if (length is 0 or > MaximumPayloadBytes || frame.Length != checked((int)length + 44)) throw Corrupt();
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(frame.AsSpan(0, frame.Length - 32), digest);
        if (!CryptographicOperations.FixedTimeEquals(digest, frame.AsSpan(frame.Length - 32))) throw Corrupt();

        var document = DeploymentContract.ParseCurrentHistoryCheckpoint(frame.AsMemory(12, checked((int)length)));
        try
        {
            var payload = document.RootElement;
            var root = BaseDocument(document);
            var source = root.GetProperty("source");
            if (CorePackage.NormalizeEnvironment(environment) != environment || Text(source, "environmentId") != environment ||
                !HistoryReader.IsLowerHex(Text(source, "producerCoreManifestSha256"))) throw Corrupt();
            long through = Number(source, "throughSequence"), throughBytes = Number(source, "throughBytes");
            if (through > MaximumJournalFrames || throughBytes < 45 * through ||
                frame.Length > 3 * throughBytes + FixedProjectionAllowance) throw Corrupt();

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var keys = new HashSet<(string Context, string Request)>();
            var sequences = new HashSet<long>();
            bool hasResumeProofs = payload.TryGetProperty("taskResumeProofs", out var resumeRows) && resumeRows.GetArrayLength() != 0;
            var resumeSaves = hasResumeProofs ? new Dictionary<string, JsonElement>(StringComparer.Ordinal) : null;
            if (payload.TryGetProperty("loadReasons", out var reasonRows) && reasonRows.GetArrayLength() != 0)
            {
                loadReasons = new Dictionary<long, string>();
                foreach (var item in reasonRows.EnumerateArray())
                    if (!loadReasons.TryAdd(Number(item, "terminalSequence"), Text(item, "reasonCode"))) throw Corrupt();
            }
            var records = root.GetProperty("records");
            int reasonsMatched = 0;
            foreach (var record in records.EnumerateArray())
            {
                RequireOperationIdentity(record);
                ValidateLoad(record);
                if (loadReasons?.ContainsKey(Number(record, "terminalSequence")) == true) reasonsMatched++;
            }
            if (loadReasons?.Count > reasonsMatched) throw Corrupt();
            int operationCount = records.GetArrayLength();
            if (payload.TryGetProperty("saveRecords", out var saves))
            {
                operationCount += saves.GetArrayLength();
                foreach (var record in saves.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateSave(record);
                    resumeSaves?.Add(Text(record, "operationId"), record);
                }
            }
            if (payload.TryGetProperty("autosaveRecords", out var settings))
            {
                operationCount += settings.GetArrayLength();
                foreach (var record in settings.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateAutosave(record);
                }
            }
            if (payload.TryGetProperty("simulationRecords", out var simulations))
            {
                operationCount += simulations.GetArrayLength();
                foreach (var record in simulations.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateSimulationSpeed(record);
                }
            }
            if (payload.TryGetProperty("advanceRecords", out var advances))
            {
                operationCount += advances.GetArrayLength();
                foreach (var record in advances.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateSimulationAdvance(record);
                }
            }
            if (payload.TryGetProperty("milestoneRecords", out var milestones))
            {
                operationCount += milestones.GetArrayLength();
                foreach (var record in milestones.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    var context = record.GetProperty("sourceContext");
                    var receipt = record.GetProperty("receipt");
                    if (ReadSource(context).State != "ready" || Text(context, "generation") == "0" ||
                        receipt.GetProperty("closed").GetBoolean() && Text(receipt, "submissionKnowledge") != "submitted") throw Corrupt();
                }
            }
            if (payload.TryGetProperty("developmentRecords", out var developments))
            {
                operationCount += developments.GetArrayLength();
                foreach (var record in developments.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateDevelopmentUnlock(record);
                }
            }
            if (payload.TryGetProperty("landPurchaseRecords", out var landPurchases))
            {
                operationCount += landPurchases.GetArrayLength();
                foreach (var record in landPurchases.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateLandPurchase(record);
                }
            }
            if (payload.TryGetProperty("gameExitRecords", out var exits))
            {
                operationCount += exits.GetArrayLength();
                foreach (var record in exits.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateGameExit(record);
                }
            }
            if (payload.TryGetProperty("objectNameRecords", out var names))
            {
                operationCount += names.GetArrayLength();
                foreach (var record in names.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateObjectName(record);
                }
            }
            if (payload.TryGetProperty("zonePaintRecords", out var paint))
            {
                operationCount += paint.GetArrayLength();
                foreach (var record in paint.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateZonePaint(record);
                }
            }
            if (payload.TryGetProperty("roadBuildRecords", out var roads))
            {
                operationCount += roads.GetArrayLength();
                foreach (var record in roads.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateRoadBuild(record);
                }
            }
            if (payload.TryGetProperty("buildingBuildRecords", out var buildings))
            {
                operationCount += buildings.GetArrayLength();
                foreach (var record in buildings.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateBuildingBuild(record);
                }
            }
            if (payload.TryGetProperty("fixedUpgradeRecords", out var upgrades))
            {
                operationCount += upgrades.GetArrayLength();
                foreach (var record in upgrades.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateBuildingBuild(record, fixedUpgrade: true);
                }
            }
            if (payload.TryGetProperty("roadZoningRecords", out var zoning))
            {
                operationCount += zoning.GetArrayLength();
                foreach (var record in zoning.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    ValidateRoadZoning(record);
                }
            }
            if (payload.TryGetProperty("buildingServicePolicyRecords", out var buildingServicePolicyRecords)) CheckSettingRows(buildingServicePolicyRecords);
            if (payload.TryGetProperty("buildingServiceDistrictRecords", out var buildingServiceDistrictRecords)) CheckSettingRows(buildingServiceDistrictRecords);
            if (payload.TryGetProperty("transportLineFareRecords", out var transportLineFareRecords)) CheckSettingRows(transportLineFareRecords, ("expectedAmount", "desiredAmount"));
            if (payload.TryGetProperty("modActionRecords", out var modActionRecords)) CheckModActions(modActionRecords);
            if (payload.TryGetProperty("transportVehicleSelectionRecords", out var transportVehicleSelectionRecords)) CheckVehicleSelectionRows(transportVehicleSelectionRecords);
            if (payload.TryGetProperty("transportLineServiceRecords", out var transportLineServiceRecords)) CheckSettingRows(transportLineServiceRecords);
            if (payload.TryGetProperty("transportLineVehicleCountRecords", out var transportLineVehicleCountRecords)) CheckSettingRows(transportLineVehicleCountRecords, ("expectedCount", "desiredCount"));
            if (payload.TryGetProperty("transportLineDeleteRecords", out var transportLineDeleteRecords)) CheckLineDeletions(transportLineDeleteRecords);
            if (payload.TryGetProperty("transportLineColorRecords", out var transportLineColorRecords)) CheckLineColors(transportLineColorRecords);
            if (payload.TryGetProperty("economyTaxRecords", out var economyTaxRecords)) CheckEconomyTaxes(economyTaxRecords);
            if (payload.TryGetProperty("economyServiceFeeRecords", out var serviceFeeRecords))
                CheckFiscalAmounts(serviceFeeRecords, "expectedRate", "desiredRate", serviceFee: true);
            if (payload.TryGetProperty("economyLoanRecords", out var loanRecords))
                CheckFiscalAmounts(loanRecords, "expectedPrincipal", "desiredPrincipal");
            if (payload.TryGetProperty("economyServiceBudgetRecords", out var serviceBudgetRecords))
                CheckFiscalAmounts(serviceBudgetRecords, "expectedPercent", "desiredPercent");
            if (payload.TryGetProperty("cityPolicyRecords", out var cityPolicies)) CheckCityPolicies(cityPolicies);
            if (operationCount > 32) throw Corrupt();

            void CheckCityPolicies(JsonElement rows)
            {
                operationCount += rows.GetArrayLength();
                foreach (var record in rows.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    var scope = record.GetProperty("sourceContext");
                    if (ReadSource(scope).State != "ready" || Text(scope, "generation") == "0") throw Corrupt();
                    var target = record.GetProperty("target");
                    var expected = CityPolicyState(target.GetProperty("expected"));
                    var desired = CityPolicyState(target.GetProperty("desired"));
                    var replacement = target.GetProperty("replaces");
                    bool replaces = replacement.ValueKind != JsonValueKind.Null;
                    if (replaces && (!desired.Active || SameReference(replacement, target.GetProperty("policy")))) throw Corrupt();
                    bool changed = expected != desired || replaces;
                    var receipt = record.GetProperty("receipt");
                    var observed = receipt.GetProperty("observed");
                    string submission = Text(receipt, "submissionKnowledge");
                    if (!changed && submission == "submitted" || observed.ValueKind != JsonValueKind.Null &&
                        (submission != (changed ? "submitted" : "notSubmitted") || CityPolicyState(observed) != desired))
                        throw Corrupt();
                }

                static (bool Active, double? Adjustment) CityPolicyState(JsonElement row)
                {
                    var value = row.GetProperty("adjustment");
                    double? amount = value.ValueKind == JsonValueKind.Null ? null : value.GetDouble();
                    if (amount is double adjustment && (adjustment != (float)adjustment || !double.IsFinite(adjustment))) throw Corrupt();
                    return (row.GetProperty("active").GetBoolean(), amount);
                }

                static bool SameReference(JsonElement first, JsonElement second) =>
                    Number(first, "index") == Number(second, "index") && Number(first, "version") == Number(second, "version");
            }

            void CheckFiscalAmounts(JsonElement rows, string expectedField, string desiredField, bool serviceFee = false)
            {
                operationCount += rows.GetArrayLength();
                foreach (var record in rows.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    var scope = record.GetProperty("sourceContext");
                    var target = record.GetProperty("target");
                    if (ReadSource(scope).State != "ready" || Text(scope, "generation") == "0" ||
                        serviceFee && string.IsNullOrWhiteSpace(Text(target, "resource"))) throw Corrupt();
                    double expected = serviceFee ? (float)target.GetProperty(expectedField).GetDouble() : Number(target, expectedField);
                    double desired = serviceFee ? (float)target.GetProperty(desiredField).GetDouble() : Number(target, desiredField);
                    var receipt = record.GetProperty("receipt");
                    var observed = receipt.GetProperty("observed");
                    string submission = Text(receipt, "submissionKnowledge");
                    if (expected == desired && submission == "submitted" ||
                        observed.ValueKind != JsonValueKind.Null &&
                        (submission != (expected == desired ? "notSubmitted" : "submitted") || observed.GetDouble() != desired))
                        throw Corrupt();
                }
            }

            void CheckEconomyTaxes(JsonElement rows)
            {
                operationCount += rows.GetArrayLength();
                foreach (var record in rows.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    var context = record.GetProperty("sourceContext");
                    if (ReadSource(context).State != "ready" || Text(context, "generation") == "0") throw Corrupt();
                    var target = record.GetProperty("target");
                    string area = Text(target, "area");
                    var education = target.GetProperty("educationLevel");
                    var resource = target.GetProperty("resource");
                    if (education.ValueKind != JsonValueKind.Null && area != "residential" ||
                        resource.ValueKind != JsonValueKind.Null && area is "city" or "residential") throw Corrupt();

                    var receipt = record.GetProperty("receipt");
                    var observed = receipt.GetProperty("observed");
                    string knowledge = Text(receipt, "submissionKnowledge");
                    bool same = Number(target, "expectedPercent") == Number(target, "desiredPercent");
                    if (knowledge == "submitted" && same) throw Corrupt();
                    if (observed.ValueKind == JsonValueKind.Null) continue;
                    if (knowledge != (same ? "notSubmitted" : "submitted") ||
                        Number(target, "desiredPercent") != Number(observed, "selectedPercent")) throw Corrupt();

                    var names = observed.GetProperty("resourceNames");
                    int count = names.GetArrayLength();
                    if (count != observed.GetProperty("commercialByResource").GetArrayLength() ||
                        count != observed.GetProperty("industrialByResource").GetArrayLength() ||
                        count != observed.GetProperty("officeByResource").GetArrayLength()) throw Corrupt();

                    long? selected;
                    if (education.ValueKind != JsonValueKind.Null)
                        selected = observed.GetProperty("residentialByEducation")[education.GetInt32()].GetInt64();
                    else if (resource.ValueKind != JsonValueKind.Null)
                    {
                        string? name = resource.GetString();
                        int index = 0;
                        while (index < count && !names[index].ValueEquals(name)) index++;
                        if (index == count) throw Corrupt();
                        var rate = observed.GetProperty(area + "ByResource")[index];
                        selected = rate.ValueKind == JsonValueKind.Null ? null : rate.GetInt64();
                    }
                    else selected = Number(observed, area + "Percent");
                    if (selected != Number(observed, "selectedPercent")) throw Corrupt();
                }
            }

            void CheckLineColors(JsonElement records)
            {
                operationCount += records.GetArrayLength();
                foreach (var record in records.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    var context = record.GetProperty("sourceContext");
                    if (ReadSource(context).State != "ready" || Text(context, "generation") == "0") throw Corrupt();
                    var target = record.GetProperty("target");
                    var expected = Color(target.GetProperty("expected"));
                    var desired = Color(target.GetProperty("desired"));
                    var receipt = record.GetProperty("receipt");
                    var knowledge = Text(receipt, "submissionKnowledge");
                    var reason = Text(receipt, "reasonCode");
                    var observation = receipt.GetProperty("observed");
                    bool hasObservation = observation.ValueKind != JsonValueKind.Null;
                    bool verified = false, unchanged = false;
                    if (knowledge == "submitted" && expected == desired) throw Corrupt();
                    if (hasObservation)
                    {
                        var color = Color(observation.GetProperty("color"));
                        var total = NullOrNumber(observation.GetProperty("registeredVehicles"));
                        var matched = NullOrNumber(observation.GetProperty("matchingVehicles"));
                        if (total.HasValue != matched.HasValue || matched > total || knowledge == "unknown" ||
                            total.HasValue && knowledge != "submitted") throw Corrupt();
                        verified = knowledge == "submitted" && color == desired && total.HasValue && total == matched;
                        unchanged = knowledge == "notSubmitted" && color == desired && expected == desired;
                        if (knowledge == "notSubmitted" && !unchanged) throw Corrupt();
                    }
                    if (verified != (reason == "TRANSPORT_LINE_COLOR_VERIFIED") ||
                        unchanged != (reason == "TRANSPORT_LINE_COLOR_UNCHANGED")) throw Corrupt();
                }

                static (long Red, long Green, long Blue, long Alpha) Color(JsonElement value) =>
                    (Number(value, "red"), Number(value, "green"), Number(value, "blue"), Number(value, "alpha"));
                static long? NullOrNumber(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetInt64();
            }

            void CheckLineDeletions(JsonElement deletions)
            {
                operationCount += deletions.GetArrayLength();
                foreach (var record in deletions.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    var context = record.GetProperty("sourceContext");
                    if (ReadSource(context).State != "ready" || Text(context, "generation") == "0") throw Corrupt();
                    var receipt = record.GetProperty("receipt");
                    var observed = receipt.GetProperty("observed");
                    bool hasObservation = observed.ValueKind != JsonValueKind.Null;
                    bool verified = hasObservation && observed.GetProperty("lineRemoved").GetBoolean() &&
                        Number(observed, "waypointsRemaining") == 0 && Number(observed, "segmentsRemaining") == 0 &&
                        Number(observed, "stopsMissing") == 0 && Number(observed, "lineLinksRemaining") == 0 &&
                        Number(observed, "otherLinksMissing") == 0;
                    if (hasObservation && Text(receipt, "submissionKnowledge") != "submitted" ||
                        verified != (Text(receipt, "reasonCode") == "TRANSPORT_LINE_DELETE_VERIFIED")) throw Corrupt();
                }
            }

            void CheckModActions(JsonElement records)
            {
                operationCount += records.GetArrayLength();
                foreach (var record in records.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    var context = record.GetProperty("sourceContext");
                    if (ReadSource(context).State != "ready" || Text(context, "generation") == "0" ||
                        !HistoryReader.IsLowerHex(Text(record.GetProperty("target"), "parametersSha256"))) throw Corrupt();
                    var receipt = record.GetProperty("receipt");
                    var observed = receipt.GetProperty("observed");
                    if (observed.ValueKind == JsonValueKind.Null) continue;
                    bool unchanged = Text(observed, "result") == "unchanged";
                    if (Text(receipt, "submissionKnowledge") != (unchanged ? "notSubmitted" : "submitted") ||
                        unchanged && observed.GetProperty("affected").ValueKind != JsonValueKind.Null && Number(observed, "affected") != 0)
                        throw Corrupt();
                }
            }

            void CheckVehicleSelectionRows(JsonElement records)
            {
                operationCount += records.GetArrayLength();
                foreach (var record in records.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    var context = record.GetProperty("sourceContext");
                    if (ReadSource(context).State != "ready" || Text(context, "generation") == "0") throw Corrupt();
                    var target = record.GetProperty("target");
                    var expected = Text(target, "expectedVersion");
                    if (!TransportVehicleSelectionIdentity.IsVersion(expected)) throw Corrupt();
                    var values = target.GetProperty("models");
                    var models = new List<(int Index, int Version)>(values.GetArrayLength());
                    var seen = new HashSet<(int Index, int Version)>();
                    foreach (var model in values.EnumerateArray())
                    {
                        var reference = (checked((int)Number(model, "index")), checked((int)Number(model, "version")));
                        if (!seen.Add(reference)) throw Corrupt();
                        models.Add(reference);
                    }
                    var receipt = record.GetProperty("receipt");
                    if (receipt.GetProperty("observed").ValueKind == JsonValueKind.Null) continue;
                    var desired = TransportVehicleSelectionIdentity.Compute(models);
                    var knowledge = Text(receipt, "submissionKnowledge");
                    if (Text(receipt, "observed") != desired || knowledge == "unknown" ||
                        knowledge == "notSubmitted" && expected != desired) throw Corrupt();
                }
            }

            void CheckSettingRows(JsonElement records, (string Expected, string Desired)? fields = null)
            {
                operationCount += records.GetArrayLength();
                foreach (var record in records.EnumerateArray())
                {
                    RequireOperationIdentity(record);
                    var context = record.GetProperty("sourceContext");
                    if (ReadSource(context).State != "ready" || Text(context, "generation") == "0") throw Corrupt();
                    var receipt = record.GetProperty("receipt");
                    var observed = receipt.GetProperty("observed");
                    if (observed.ValueKind == JsonValueKind.Null) continue;
                    var target = record.GetProperty("target");
                    string submission = Text(receipt, "submissionKnowledge");
                    if (submission == "unknown") throw Corrupt();
                    bool matches;
                    if (fields is { } numeric)
                    {
                        long desired = Number(target, numeric.Desired);
                        matches = Number(receipt, "observed") == desired &&
                            (submission != "notSubmitted" || Number(target, numeric.Expected) == desired);
                    }
                    else if (observed.ValueKind == JsonValueKind.String)
                    {
                        string desired = Text(target, "desired");
                        matches = observed.GetString() == desired &&
                            (submission != "notSubmitted" || Text(target, "expected") == desired);
                    }
                    else
                    {
                        bool desired = target.GetProperty("desired").GetBoolean();
                        matches = observed.GetBoolean() == desired &&
                            (submission != "notSubmitted" || target.GetProperty("expected").GetBoolean() == desired);
                    }
                    if (!matches) throw Corrupt();
                }
            }
            // Metadata is the complete retained Task chain, but omitted Load
            // stages leave legal gaps in this shared journal sequence.
            var tasks = new Dictionary<string, TaskStateView>(StringComparer.Ordinal);
            var resumeProofs = hasResumeProofs ? new Dictionary<long, TaskResumeProofView>() : null;
            if (resumeProofs != null)
                foreach (var row in resumeRows.EnumerateArray())
                {
                    var proof = row.GetProperty("source");
                    var version = proof.GetProperty("version");
                    if (!resumeProofs.TryAdd(Number(row, "sequence"), new TaskResumeProofView(Text(proof, "operationId"),
                        Text(version, "metadataAssetId"), Number(version, "bytes"), Text(version, "sha256")))) throw Corrupt();
                }
            long previousMetadataSequence = 1;
            foreach (var row in root.GetProperty("taskRecords").EnumerateArray())
            {
                long sequence = Number(row, "sequence");
                if (Text(row, "environmentId") != environment || sequence <= previousMetadataSequence ||
                    !AddSequence(sequences, sequence, through)) throw Corrupt();
                previousMetadataSequence = sequence;

                var entry = row.GetProperty("entry");
                var decision = entry.GetProperty("decision");
                if (!AddKey(keys, decision.GetProperty("submissionKey"))) throw Corrupt();
                string taskId = Text(entry, "taskId");
                bool found = tasks.TryGetValue(taskId, out var current);
                TaskResumeProofView? resume = null;
                if (resumeProofs != null && resumeProofs.Remove(sequence, out var proof))
                {
                    if (Text(entry, "kind") != "taskGoalRevised" || ids.Contains(proof.OperationId) &&
                        (!resumeSaves!.TryGetValue(proof.OperationId, out var save) || !MatchesResumeSave(save, sequence, proof))) throw Corrupt();
                    resume = proof;
                }
                var input = ReadTransition(entry, decision, taskId, resume);
                if (input.Kind == TaskDecisionKind.Create && tasks.Count >= TaskJournalRules.MaximumTasks ||
                    !TaskJournalRules.TryTransition(found ? current : null, input, out var next)) throw Corrupt();
                tasks[taskId] = next;
            }
            if (resumeProofs?.Count > 0) throw Corrupt();
            return document;

            void RequireOperationIdentity(JsonElement record)
            {
                if (!AddSequence(sequences, Number(record, "terminalSequence"), through) ||
                    !ids.Add(Text(record, "operationId")) || !AddKey(keys, record.GetProperty("submissionKey"))) throw Corrupt();
            }
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private static JsonElement BaseDocument(JsonDocument document) =>
        document.RootElement.GetProperty("base");

    private static void ValidateBuildingBuild(JsonElement record, bool fixedUpgrade = false)
    {
        var source = record.GetProperty("sourceContext");
        var target = record.GetProperty("target");
        var scope = target.GetProperty("scope");
        var asset = target.GetProperty(fixedUpgrade ? "upgrade" : "asset");
        long assetIndex = Number(asset, "index"), assetVersion = Number(asset, "version");
        if (ReadSource(source).State != "ready" || Text(source, "generation") == "0" || Text(scope, "instanceId") != Text(source, "instanceId") ||
            Text(scope, "generation") != Text(source, "generation") ||
            (fixedUpgrade ? assetIndex <= 0 || assetVersion <= 0 : assetIndex == 0 && assetVersion == 0)) throw Corrupt();
        var receipt = record.GetProperty("receipt");
        var submission = Text(receipt, "submissionKnowledge");
        var building = receipt.GetProperty("building");
        bool built = building.ValueKind != JsonValueKind.Null;
        var charge = receipt.GetProperty("charge");
        bool charged = charge.ValueKind != JsonValueKind.Null;
        long expected = Number(target.GetProperty("quote"), "cost");
        long actual = charged ? charge.GetInt64() : 0;
        if (built != (submission == "submitted") || built && !charged ||
            receipt.GetProperty("notificationQueued").GetBoolean() && !built ||
            charged && (submission == "notSubmitted" || (expected < 0 ? actual < expected || actual > 0 : actual != expected)))
            throw Corrupt();
        if (fixedUpgrade)
        {
            var upgrade = receipt.GetProperty("upgrade");
            if (built != (upgrade.ValueKind != JsonValueKind.Null) || receipt.GetProperty("registered").GetBoolean() && !built ||
                built && (!SameEntity(building, target.GetProperty("building")) || SameEntity(building, upgrade)))
                throw Corrupt();
        }
        else if (built && target.TryGetProperty("relocation", out var relocation) &&
                 !SameEntity(building, relocation.GetProperty("building")))
        {
            throw Corrupt();
        }

        static bool SameEntity(JsonElement left, JsonElement right) =>
            Number(left, "index") == Number(right, "index") && Number(left, "version") == Number(right, "version");
    }

    private static void ValidateRoadBuild(JsonElement record)
    {
        var source = record.GetProperty("sourceContext");
        var target = record.GetProperty("target");
        var query = target.GetProperty("query");
        var scope = query.GetProperty("scope");
        var asset = query.GetProperty("asset");
        if (ReadSource(source).State != "ready" || Text(source, "generation") == "0" ||
            Text(scope, "instanceId") != Text(source, "instanceId") || Text(scope, "generation") != Text(source, "generation") ||
            !HistoryReader.IsLowerHex(Text(target, "candidateVersion")) ||
            Number(asset, "index") == 0 && Number(asset, "version") == 0) throw Corrupt();

        var receipt = record.GetProperty("receipt");
        var edges = receipt.GetProperty("edges");
        bool hasCharge = receipt.GetProperty("charge").ValueKind != JsonValueKind.Null;
        string submission = Text(receipt, "submissionKnowledge");
        if (submission == "submitted")
        {
            if (edges.GetArrayLength() == 0 || !hasCharge) throw Corrupt();
            var indices = new HashSet<long>();
            foreach (var edge in edges.EnumerateArray())
                if (!indices.Add(Number(edge, "index"))) throw Corrupt();
            if (receipt.TryGetProperty("replacements", out var replacements))
            {
                var pending = new HashSet<(long Index, long Version)>();
                AddEndpoint(query.GetProperty("start"));
                AddEndpoint(query.GetProperty("end"));
                foreach (var replacement in replacements.EnumerateArray())
                {
                    var original = replacement.GetProperty("original");
                    if (!pending.Remove((Number(original, "index"), Number(original, "version"))) || !indices.Add(Number(original, "index")) ||
                        !indices.Add(Number(replacement.GetProperty("junction"), "index")) ||
                        !indices.Add(Number(replacement.GetProperty("before"), "index")) ||
                        !indices.Add(Number(replacement.GetProperty("after"), "index"))) throw Corrupt();
                }
                if (pending.Count != 0) throw Corrupt();

                void AddEndpoint(JsonElement endpoint)
                {
                    if (Text(endpoint, "kind") == "edge" && !pending.Add((Number(endpoint, "index"), Number(endpoint, "version")))) throw Corrupt();
                }
            }
        }
        else if (edges.GetArrayLength() != 0 || hasCharge && submission == "notSubmitted" || receipt.TryGetProperty("replacements", out _)) throw Corrupt();
    }

    private static void ValidateRoadZoning(JsonElement record)
    {
        var source = record.GetProperty("sourceContext");
        var target = record.GetProperty("target");
        var query = target.GetProperty("query");
        var scope = query.GetProperty("scope");
        if (ReadSource(source).State != "ready" || Text(source, "generation") == "0" ||
            Text(scope, "instanceId") != Text(source, "instanceId") || Text(scope, "generation") != Text(source, "generation") ||
            !HistoryReader.IsLowerHex(Text(target, "candidateVersion"))) throw Corrupt();

        var receipt = record.GetProperty("receipt");
        string? observed = receipt.GetProperty("observedEnabledSides").GetString();
        bool cells = receipt.GetProperty("cellsVerified").GetBoolean();
        bool entrances = receipt.GetProperty("entrancesVerified").GetBoolean();
        bool succeeded = observed != null && cells && entrances;
        string submission = Text(receipt, "submissionKnowledge");
        int expected = target.GetProperty("expectedNetAmount").GetInt32();
        var payment = receipt.GetProperty("settledNetAmount");
        int? settled = payment.ValueKind != JsonValueKind.Null
            ? payment.GetInt32() : null;
        if (submission != "submitted" && (observed != null || cells || entrances) ||
            settled is int amount && (submission == "notSubmitted" ||
                (expected >= 0 ? amount != expected : amount < expected || amount > 0)) ||
            succeeded && (observed != Text(query, "enabledSides") || expected != 0 && !settled.HasValue)) throw Corrupt();
    }

    private static void ValidateZonePaint(JsonElement record)
    {
        var source = record.GetProperty("sourceContext");
        var target = record.GetProperty("target");
        var selection = target.GetProperty("selection");
        var scope = selection.GetProperty("scope");
        if (ReadSource(source).State != "ready" || Text(source, "generation") == "0" ||
            Text(scope, "instanceId") != Text(source, "instanceId") || Text(scope, "generation") != Text(source, "generation") ||
            !HistoryReader.IsLowerHex(Text(target, "candidateVersion")) ||
            selection.GetProperty("target").ValueKind == JsonValueKind.Null && selection.GetProperty("overwrite").GetBoolean()) throw Corrupt();

        var receipt = record.GetProperty("receipt");
        string submitted = Text(receipt, "submissionKnowledge");
        var planned = receipt.GetProperty("plannedCells");
        var verified = receipt.GetProperty("verifiedCells");
        if (submitted == "notSubmitted" && planned.ValueKind != JsonValueKind.Null ||
            verified.ValueKind != JsonValueKind.Null && (submitted != "submitted" || planned.ValueKind == JsonValueKind.Null ||
                verified.GetInt64() > planned.GetInt64())) throw Corrupt();
    }

    private static void ValidateObjectName(JsonElement record)
    {
        var source = record.GetProperty("sourceContext");
        if (ReadSource(source).State != "ready" || Text(source, "generation") == "0") throw Corrupt();
        var target = record.GetProperty("target");
        string? name = target.GetProperty("name").GetString();
        if (Number(target, "requestedIndex") == 0 && Number(target, "requestedVersion") == 0 ||
            Number(target, "targetIndex") == 0 && Number(target, "targetVersion") == 0 ||
            name != null && (name.Length > 64 || string.IsNullOrWhiteSpace(name) || name.Contains('\r') || name.Contains('\n'))) throw Corrupt();
        var receipt = record.GetProperty("receipt");
        var readback = receipt.GetProperty("readback");
        if (readback.ValueKind == JsonValueKind.Null) return;
        if (Text(receipt, "submissionKnowledge") == "unknown" || readback.GetProperty("customName").GetString() != name ||
            name != null && Text(readback, "nativeLabel") != name) throw Corrupt();
    }

    private static void ValidateGameExit(JsonElement record)
    {
        var scope = ReadSource(record.GetProperty("sourceContext"));
        var save = record.GetProperty("target").GetProperty("saveOperationId");
        if (scope.State is not ("ready" or "menu") || (scope.State == "menu" && save.ValueKind != JsonValueKind.Null))
            throw Corrupt();
        var host = record.GetProperty("nativeHost");
        if (host.ValueKind == JsonValueKind.Null)
        {
            if (Text(record.GetProperty("receipt"), "submissionKnowledge") != "notSubmitted") throw Corrupt();
            return;
        }
        string creation = Text(host, "creationTime");
        if (!long.TryParse(creation, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) || ticks <= 0 ||
            ticks.ToString(CultureInfo.InvariantCulture) != creation) throw Corrupt();
    }

    private static void ValidateSimulationAdvance(JsonElement record)
    {
        var scope = ReadSource(record.GetProperty("sourceContext"));
        var target = record.GetProperty("target");
        long speed = Number(target, "speed");
        if (scope.State != "ready" || Text(record.GetProperty("sourceContext"), "generation") == "0" ||
            speed is not (1 or 2 or 4)) throw Corrupt();
        var receipt = record.GetProperty("receipt");
        string reason = Text(receipt, "reasonCode");
        bool submitted = Text(receipt, "submissionKnowledge") == "submitted";
        var evidence = receipt.GetProperty("evidence");
        if (evidence.ValueKind == JsonValueKind.Null)
        {
            if (submitted && reason != "SIMULATION_ADVANCE_UNVERIFIED") throw Corrupt();
            return;
        }
        uint advanced = unchecked((uint)(Number(evidence, "endFrame") - Number(evidence, "startFrame")));
        long maximumFrames = Number(target, "maximumFrames");
        if (!submitted || advanced > maximumFrames || reason == "SIMULATION_FRAME_BUDGET" && advanced + 2 * speed <= maximumFrames ||
            reason == "SIMULATION_DEADLINE" && Number(evidence, "elapsedMilliseconds") < Number(target, "maximumMilliseconds"))
            throw Corrupt();
    }

    private static void ValidateLandPurchase(JsonElement record)
    {
        var context = record.GetProperty("sourceContext");
        var target = record.GetProperty("target");
        if (ReadSource(context).State != "ready" || Text(context, "generation") == "0" ||
            !HistoryReader.IsLowerHex(Text(target, "selectionFingerprint"))) throw Corrupt();
        var receipt = record.GetProperty("receipt");
        var evidence = receipt.GetProperty("evidence");
        string submission = Text(receipt, "submissionKnowledge");
        bool purchased = receipt.GetProperty("purchased").GetBoolean();
        if (evidence.ValueKind == JsonValueKind.Null)
        {
            if (purchased) throw Corrupt();
            return;
        }
        long count = Number(target, "tileCount"), owned = Number(evidence, "ownedTiles");
        if (submission == "notSubmitted" || owned > count) throw Corrupt();
        if (!purchased) return;
        long cost = Number(target, "expectedCost"), before = Number(evidence, "cashBefore");
        if (submission != "submitted" || owned != count || before < cost || before - Number(evidence, "cashAfter") != cost ||
            Number(evidence, "permitsBefore") - Number(evidence, "permitsAfter") != count) throw Corrupt();
    }

    private static void ValidateDevelopmentUnlock(JsonElement record)
    {
        var context = record.GetProperty("sourceContext");
        if (ReadSource(context).State != "ready" || Text(context, "generation") == "0") throw Corrupt();
        var receipt = record.GetProperty("receipt");
        var points = receipt.GetProperty("points");
        bool hasPoints = points.ValueKind != JsonValueKind.Null;
        string submission = Text(receipt, "submissionKnowledge");
        if (submission == "notSubmitted" && hasPoints) throw Corrupt();
        if (!receipt.GetProperty("unlocked").GetBoolean()) return;
        if (submission != "submitted" || !hasPoints) throw Corrupt();
        long cost = Number(record.GetProperty("target"), "expectedPointCost"), before = Number(points, "before");
        if (before < cost || before - Number(points, "after") != cost) throw Corrupt();
    }

    private static void ValidateSave(JsonElement record)
    {
        var target = record.GetProperty("target");
        if (ReadSource(record.GetProperty("sourceContext")).State != "ready" || string.IsNullOrWhiteSpace(Text(target, "name")))
            throw Corrupt();
        var receipt = record.GetProperty("receipt");
        var nativeReturn = receipt.GetProperty("nativeReturnValue").ValueKind;
        var completion = receipt.GetProperty("completionEventSuccess").ValueKind;
        var artifact = receipt.GetProperty("artifact");
        if (Text(receipt, "submissionKnowledge") != "submitted" &&
            (nativeReturn != JsonValueKind.Null || completion != JsonValueKind.Null || artifact.ValueKind != JsonValueKind.Null))
            throw Corrupt();
        if (artifact.ValueKind == JsonValueKind.Null) return;
        var metadataId = Text(artifact, "metadataAssetId");
        var dataId = Text(artifact, "dataAssetId");
        const string emptyId = "00000000000000000000000000000000";
        if (nativeReturn != JsonValueKind.True || completion != JsonValueKind.True || metadataId == dataId ||
            metadataId == emptyId || dataId == emptyId || !HistoryReader.IsLowerHex(metadataId, 32) || !HistoryReader.IsLowerHex(dataId, 32) ||
            !HistoryReader.IsLowerHex(Text(artifact, "sha256")) || Number(artifact, "bytes") > Number(target, "maximumBytes"))
            throw Corrupt();
    }

    private static void ValidateAutosave(JsonElement record)
    {
        var source = ReadSource(record.GetProperty("sourceContext"));
        if (source.State != "ready" && (source.State != "menu" || source.CityId != null)) throw Corrupt();
        var target = record.GetProperty("target");
        var expected = ReadSettings(target.GetProperty("expected"));
        var desired = ReadSettings(target.GetProperty("desired"));
        if (desired.Interval <= 0 || desired.Retention < 0 || expected == desired) throw Corrupt();
        var receipt = record.GetProperty("receipt");
        var applied = receipt.GetProperty("applied");
        var persisted = receipt.GetProperty("persisted");
        bool hasApplied = applied.ValueKind != JsonValueKind.Null;
        bool hasPersisted = persisted.ValueKind != JsonValueKind.Null;
        if (Text(receipt, "submissionKnowledge") != "submitted" && (hasApplied || hasPersisted) ||
            hasPersisted && (!hasApplied || ReadSettings(applied) != desired))
            throw Corrupt();
    }

    private static void ValidateSimulationSpeed(JsonElement record)
    {
        var speed = Number(record.GetProperty("target"), "speed");
        var receipt = record.GetProperty("receipt");
        var selected = receipt.GetProperty("selectedSpeed");
        if (ReadSource(record.GetProperty("sourceContext")).State != "ready" || speed is not (0 or 1 or 2 or 4) ||
            selected.ValueKind != JsonValueKind.Null && (Text(receipt, "submissionKnowledge") != "submitted" || selected.GetDouble() != speed))
            throw Corrupt();
    }

    private static (bool Enabled, long Interval, long Retention) ReadSettings(JsonElement value) =>
        (value.GetProperty("enabled").GetBoolean(), Number(value, "intervalSeconds"), Number(value, "retentionCount"));

    private static bool MatchesResumeSave(JsonElement save, long decisionSequence, TaskResumeProofView proof)
    {
        var artifact = save.GetProperty("receipt").GetProperty("artifact");
        return Number(save, "terminalSequence") < decisionSequence && artifact.ValueKind == JsonValueKind.Object &&
            Text(artifact, "metadataAssetId") == proof.MetadataAssetId && Number(artifact, "bytes") == proof.Bytes &&
            Text(artifact, "sha256") == proof.Sha256;
    }

    private static TaskTransitionInput ReadTransition(JsonElement entry, JsonElement decision, string taskId, TaskResumeProofView? resume)
    {
        var actor = decision.GetProperty("actor");
        var owner = new TaskOwnerView(Text(actor, "profileId"), Text(actor, "profileInstanceId"),
            Number(actor, "authorityEpoch"), Number(actor, "grantEpoch"));
        var source = ReadSource(decision.GetProperty("source"));
        string hash = Text(decision, "commandHash");
        switch (Text(entry, "kind"))
        {
            case "taskCreated":
                return new TaskTransitionInput(TaskDecisionKind.Create, taskId, owner, source, hash,
                    0, Number(entry, "goalRevision"), 0, Number(entry, "controlVersion"), ReadGoal(entry.GetProperty("goal")));
            case "taskGoalRevised":
                long expectedControl = Number(entry, "expectedControlVersion");
                return new TaskTransitionInput(TaskDecisionKind.ReviseGoal, taskId, owner, source, hash,
                    Number(entry, "expectedGoalRevision"), Number(entry, "goalRevision"), expectedControl, expectedControl,
                    ReadGoal(entry.GetProperty("goal")), resume);
            case "taskStopped":
                return new TaskTransitionInput(TaskDecisionKind.Stop, taskId, owner, source, hash,
                    0, 0, Number(entry, "expectedControlVersion"), Number(entry, "controlVersion"), null);
            default: throw Corrupt();
        }
    }

    private static TaskSourceView ReadSource(JsonElement value)
    {
        string generationText = Text(value, "generation");
        if (!long.TryParse(generationText, NumberStyles.None, CultureInfo.InvariantCulture, out long generation) || generation < 0 ||
            generation.ToString(CultureInfo.InvariantCulture) != generationText) throw Corrupt();
        var city = value.GetProperty("cityId");
        return new TaskSourceView(Text(value, "instanceId"), generation, Text(value, "gameState"),
            city.ValueKind == JsonValueKind.Null ? null : city.GetString());
    }

    // Decode each Goal string/list once. These temporary borrowed views are
    // validated and hashed by Shared.Tasks; only the small resulting state stays.
    private static TaskGoalView ReadGoal(JsonElement value) => new(Text(value, "title"), Text(value, "requestText"),
        ReadTextList(value.GetProperty("constraintsText")), ReadTextList(value.GetProperty("acceptanceText")));
    private static string[] ReadTextList(JsonElement value)
    {
        var result = new string[value.GetArrayLength()];
        int index = 0;
        foreach (var item in value.EnumerateArray()) result[index++] = item.GetString()!;
        return result;
    }
    private static bool AddSequence(HashSet<long> values, long sequence, long through) =>
        sequence > 1 && sequence <= through && values.Add(sequence);
    private static bool AddKey(HashSet<(string Context, string Request)> values, JsonElement key) =>
        values.Add((Text(key, "writeContextId"), Text(key, "requestId")));
    private static string Text(JsonElement value, string name) => value.GetProperty(name).GetString()!;
    // Match the generated finite-profile numeric semantics, including accepted
    // integral exponent notation, rather than imposing a second integer parser.
    private static long Number(JsonElement value, string name) => checked((long)value.GetProperty(name).GetDouble());
    private static HistoryReadException Corrupt() => new(HistoryReadCode.CorruptStore);
}
