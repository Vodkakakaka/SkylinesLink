using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Simulation;
using EconomyTaxObservation = SkylinesLink.Contracts.EconomyTaxObservation;

namespace SkylinesLink.Infrastructure.Operations
{
    internal static partial class JournalFrameCodec
    {
        // The largest stated-intent strings can exceed 62 KiB after JSON escaping.
        internal const int MaximumMetadataPayload = TaskJournalLimits.MaximumMetadataPayload;
        internal const int MaximumMetadataFrame = TaskJournalLimits.MaximumMetadataFrame;

        internal static bool IsTaskMetadata(JournalEntry entry) => entry is TaskCreated || entry is TaskGoalRevised || entry is TaskStopped;

        internal static byte[] Encode(JournalRecord record, out int length)
        {
            return EncodeDocument(EncodeRecord(record), Schema(record.SchemaRevision), (byte)record.SchemaRevision,
                IsTaskMetadata(record.Entry) ? MaximumMetadataPayload : OperationLimits.MaximumRecordPayload, out length);
        }

        private static JObject WriteTaxObservation(EconomyTaxObservation value) => new JObject {
            ["selectedPercent"] = value.SelectedPercent, ["cityPercent"] = value.CityPercent,
            ["residentialPercent"] = value.ResidentialPercent, ["commercialPercent"] = value.CommercialPercent,
            ["industrialPercent"] = value.IndustrialPercent, ["officePercent"] = value.OfficePercent,
            ["residentialByEducation"] = new JArray(value.ResidentialByEducation),
            ["resourceNames"] = new JArray(value.ResourceNames),
            ["commercialByResource"] = new JArray(value.CommercialByResource),
            ["industrialByResource"] = new JArray(value.IndustrialByResource),
            ["officeByResource"] = new JArray(value.OfficeByResource),
        };

        private static EconomyTaxObservation ReadTaxObservation(JObject value) => new() {
            SelectedPercent = (long)value["selectedPercent"]!, CityPercent = (long)value["cityPercent"]!,
            ResidentialPercent = (long)value["residentialPercent"]!, CommercialPercent = (long)value["commercialPercent"]!,
            IndustrialPercent = (long)value["industrialPercent"]!, OfficePercent = (long)value["officePercent"]!,
            ResidentialByEducation = value["residentialByEducation"]!.Values<long>().ToList(),
            ResourceNames = value["resourceNames"]!.Values<string>().ToList()!,
            CommercialByResource = value["commercialByResource"]!.Values<long?>().ToList(),
            IndustrialByResource = value["industrialByResource"]!.Values<long?>().ToList(),
            OfficeByResource = value["officeByResource"]!.Values<long?>().ToList(),
        };

        private static JObject EncodeRecord(JournalRecord record)
        {
            JObject body;
            switch (record.Entry)
            {
                case BuildingServicePolicyFinished policy:
                    body = new JObject { ["kind"] = "buildingServicePolicyTerminal", ["operationId"] = policy.OperationId,
                        ["submissionKnowledge"] = Word(policy.Submission), ["reasonCode"] = policy.ReasonCode,
                        ["observed"] = (JToken?)policy.Observed };
                    break;
                case TransportLineFareFinished fare:
                    body = new JObject { ["kind"] = "transportLineFareTerminal", ["operationId"] = fare.OperationId,
                        ["submissionKnowledge"] = Word(fare.Submission), ["reasonCode"] = fare.ReasonCode,
                        ["observed"] = (JToken?)fare.Observed };
                    break;
                case TransportLineVehicleCountFinished count:
                    body = new JObject { ["kind"] = "transportLineVehicleCountTerminal", ["operationId"] = count.OperationId,
                        ["submissionKnowledge"] = Word(count.Submission), ["reasonCode"] = count.ReasonCode,
                        ["observed"] = count.Observed is int observed ? new JValue(observed) : JValue.CreateNull() };
                    break;
                case ModActionFinished action:
                    body = new JObject { ["kind"] = "modActionTerminal", ["operationId"] = action.OperationId,
                        ["submissionKnowledge"] = Word(action.Submission), ["reasonCode"] = action.ReasonCode,
                        ["observed"] = action.Result == null ? JValue.CreateNull() : (JToken)new JObject {
                            ["result"] = action.Result,
                            ["reference"] = action.Reference == null ? JValue.CreateNull() : new JValue(action.Reference),
                            ["affected"] = action.Affected } };
                    break;
                case CityPolicyFinished policy:
                    body = new JObject { ["kind"] = "cityPolicyTerminal", ["operationId"] = policy.OperationId,
                        ["submissionKnowledge"] = Word(policy.Submission), ["reasonCode"] = policy.ReasonCode,
                        ["observed"] = policy.Observed is { } setting ? (JToken)WriteCityPolicyValue(setting) : JValue.CreateNull() };
                    break;
                case EconomyServiceBudgetFinished budget:
                    body = new JObject { ["kind"] = "economyServiceBudgetTerminal", ["operationId"] = budget.OperationId,
                        ["submissionKnowledge"] = Word(budget.Submission), ["reasonCode"] = budget.ReasonCode,
                        ["observed"] = budget.Observed is int percent ? new JValue(percent) : JValue.CreateNull() };
                    break;
                case EconomyLoanFinished loan:
                    body = new JObject { ["kind"] = "economyLoanTerminal", ["operationId"] = loan.OperationId,
                        ["submissionKnowledge"] = Word(loan.Submission), ["reasonCode"] = loan.ReasonCode,
                        ["observed"] = loan.Observed is int principal ? new JValue(principal) : JValue.CreateNull() };
                    break;
                case EconomyServiceFeeFinished serviceFee:
                    body = new JObject { ["kind"] = "economyServiceFeeTerminal", ["operationId"] = serviceFee.OperationId,
                        ["submissionKnowledge"] = Word(serviceFee.Submission), ["reasonCode"] = serviceFee.ReasonCode,
                        ["observed"] = serviceFee.Observed is double rate ? new JValue(rate) : JValue.CreateNull() };
                    break;
                case EconomyTaxFinished tax:
                    body = new JObject { ["kind"] = "economyTaxTerminal", ["operationId"] = tax.OperationId,
                        ["submissionKnowledge"] = Word(tax.Submission), ["reasonCode"] = tax.ReasonCode,
                        ["observed"] = tax.Observed is { } taxes ? WriteTaxObservation(taxes) : JValue.CreateNull() };
                    break;
                case TransportLineColorFinished color:
                    body = new JObject { ["kind"] = "transportLineColorTerminal", ["operationId"] = color.OperationId,
                        ["submissionKnowledge"] = Word(color.Submission), ["reasonCode"] = color.ReasonCode,
                        ["observed"] = color.Observed is uint rgba ? new JObject {
                            ["color"] = WriteLineColor(rgba), ["registeredVehicles"] = (JToken?)color.RegisteredVehicles,
                            ["matchingVehicles"] = (JToken?)color.MatchingVehicles,
                        } : JValue.CreateNull() };
                    break;
                case TransportLineDeleteFinished deletion:
                    body = new JObject { ["kind"] = "transportLineDeleteTerminal", ["operationId"] = deletion.OperationId,
                        ["submissionKnowledge"] = Word(deletion.Submission), ["reasonCode"] = deletion.ReasonCode,
                        ["observed"] = deletion.Observed is { } proof ? new JObject {
                            ["lineRemoved"] = proof.LineRemoved, ["waypointsRemaining"] = proof.WaypointsRemaining,
                            ["segmentsRemaining"] = proof.SegmentsRemaining, ["stopsMissing"] = proof.StopsMissing,
                            ["lineLinksRemaining"] = proof.LineLinksRemaining, ["otherLinksMissing"] = proof.OtherLinksMissing
                        } : JValue.CreateNull() };
                    break;
                case TransportLineServiceFinished service:
                    body = new JObject { ["kind"] = "transportLineServiceTerminal", ["operationId"] = service.OperationId,
                        ["submissionKnowledge"] = Word(service.Submission), ["reasonCode"] = service.ReasonCode,
                        ["observed"] = service.Observed is { } state ? new JValue(state) : JValue.CreateNull() };
                    break;
                case TransportVehicleSelectionFinished selection:
                    body = new JObject { ["kind"] = "transportVehicleSelectionTerminal", ["operationId"] = selection.OperationId,
                        ["submissionKnowledge"] = Word(selection.Submission), ["reasonCode"] = selection.ReasonCode,
                        ["observed"] = selection.Observed is { } version ? new JValue(version) : JValue.CreateNull() };
                    break;
                case BuildingServiceDistrictFinished district:
                    body = new JObject { ["kind"] = "buildingServiceDistrictTerminal", ["operationId"] = district.OperationId,
                        ["submissionKnowledge"] = Word(district.Submission), ["reasonCode"] = district.ReasonCode,
                        ["observed"] = (JToken?)district.Observed };
                    break;
                case BuildingBuildFinished building:
                    body = new JObject { ["kind"] = "buildingBuildTerminal", ["operationId"] = building.OperationId,
                        ["submissionKnowledge"] = Word(building.Submission), ["reasonCode"] = building.ReasonCode,
                        ["charge"] = building.Charge, ["notificationQueued"] = building.NotificationQueued,
                        ["building"] = building.Building is { } built
                            ? new JObject { ["index"] = built.Index, ["version"] = built.Version } : (JToken)JValue.CreateNull() };
                    if (building.IsFixedUpgrade)
                    {
                        body["kind"] = "fixedUpgradeTerminal";
                        body["upgrade"] = building.Upgrade is { } added
                            ? new JObject { ["index"] = added.Index, ["version"] = added.Version } : (JToken)JValue.CreateNull();
                        body["registered"] = building.Registered;
                    }
                    break;
                case RoadBuildFinished road:
                    body = new JObject { ["kind"] = "roadBuildTerminal", ["operationId"] = road.OperationId,
                        ["submissionKnowledge"] = Word(road.Submission), ["reasonCode"] = road.ReasonCode,
                        ["charge"] = road.Charge,
                        ["edges"] = new JArray(road.Edges.Select(edge => new JObject { ["index"] = edge.Index, ["version"] = edge.Version })) };
                    if (road.Replacements.Count != 0) body["replacements"] = RoadBuildHistorySnapshot.WriteReplacementRows(road);
                    break;
                case ZonePaintFinished paint:
                    body = new JObject { ["kind"] = "zonePaintTerminal", ["operationId"] = paint.OperationId,
                        ["submissionKnowledge"] = Word(paint.Submission), ["reasonCode"] = paint.ReasonCode,
                        ["plannedCells"] = paint.PlannedCells, ["verifiedCells"] = paint.VerifiedCells };
                    break;
                case RoadZoningFinished zoning:
                    body = new JObject { ["kind"] = "roadZoningTerminal", ["operationId"] = zoning.OperationId,
                        ["submissionKnowledge"] = Word(zoning.Submission), ["reasonCode"] = zoning.ReasonCode,
                        ["observedEnabledSides"] = zoning.ObservedEnabledSides == null
                            ? JValue.CreateNull() : new JValue(zoning.ObservedEnabledSides),
                        ["cellsVerified"] = zoning.CellsVerified, ["entrancesVerified"] = zoning.EntrancesVerified };
                    if (zoning.SettledNetAmount is int settled) body["settledNetAmount"] = settled;
                    break;
                case ObjectNameChangeFinished naming:
                    body = new JObject { ["kind"] = "objectNameChangeTerminal", ["operationId"] = naming.OperationId,
                        ["submissionKnowledge"] = Word(naming.Submission), ["reasonCode"] = naming.ReasonCode,
                        ["readback"] = naming.Readback is { } observedName ? new JObject {
                            ["customName"] = observedName.CustomName == null ? JValue.CreateNull() : new JValue(observedName.CustomName),
                            ["nativeLabel"] = observedName.NativeLabel } : (JToken)JValue.CreateNull() };
                    break;
                case GameExitFinished exit:
                    body = new JObject { ["kind"] = "gameExitTerminal", ["operationId"] = exit.OperationId,
                        ["submissionKnowledge"] = Word(exit.Submission), ["reasonCode"] = exit.ReasonCode };
                    break;
                case LandPurchaseFinished land:
                    body = new JObject { ["kind"] = "landPurchaseTerminal", ["operationId"] = land.OperationId,
                        ["submissionKnowledge"] = Word(land.Submission), ["reasonCode"] = land.ReasonCode,
                        ["evidence"] = land.Evidence is LandPurchaseEvidence readback ? new JObject {
                            ["cashBefore"] = readback.CashBefore, ["cashAfter"] = readback.CashAfter,
                            ["permitsBefore"] = readback.PermitsBefore, ["permitsAfter"] = readback.PermitsAfter,
                            ["ownedTiles"] = readback.OwnedTiles } : (JToken)JValue.CreateNull(),
                        ["purchased"] = land.Purchased };
                    break;
                case DevelopmentUnlockFinished development:
                    body = new JObject { ["kind"] = "developmentUnlockTerminal", ["operationId"] = development.OperationId,
                        ["submissionKnowledge"] = Word(development.Submission), ["reasonCode"] = development.ReasonCode,
                        ["points"] = development.Points is DevelopmentPointReadback points ?
                            new JObject { ["before"] = points.Before, ["after"] = points.After } : (JToken)JValue.CreateNull(),
                        ["unlocked"] = development.Unlocked };
                    break;
                case MilestoneCloseFinished milestone:
                    body = new JObject { ["kind"] = "milestoneCloseTerminal", ["operationId"] = milestone.OperationId,
                        ["submissionKnowledge"] = Word(milestone.Submission), ["reasonCode"] = milestone.ReasonCode, ["closed"] = milestone.Closed };
                    break;
                case SimulationSpeedFinished speed:
                    body = new JObject { ["kind"] = "simulationSpeedTerminal", ["operationId"] = speed.OperationId,
                        ["submissionKnowledge"] = Word(speed.Submission), ["reasonCode"] = speed.ReasonCode,
                        ["selectedSpeed"] = (JToken?)speed.SelectedSpeed };
                    break;
                case SimulationAdvanceFinished advance:
                    body = new JObject { ["kind"] = "simulationAdvanceTerminal", ["operationId"] = advance.OperationId,
                        ["submissionKnowledge"] = Word(advance.Submission), ["reasonCode"] = advance.ReasonCode,
                        ["evidence"] = advance.Evidence is SimulationAdvanceEvidence evidence ? new JObject {
                            ["startFrame"] = evidence.StartFrame, ["endFrame"] = evidence.EndFrame,
                            ["elapsedMilliseconds"] = evidence.ElapsedMilliseconds } : (JToken)JValue.CreateNull() };
                    break;
                case SaveOverwriteOriginalVerified verified:
                    body = new JObject { ["kind"] = "overwriteOriginalVerified", ["operationId"] = verified.OperationId }; break;
                case SaveOperationFinished saved:
                    body = new JObject { ["kind"] = "saveTerminal", ["operationId"] = saved.OperationId,
                        ["submissionKnowledge"] = Word(saved.Submission), ["reasonCode"] = saved.ReasonCode,
                        ["nativeReturnValue"] = (JToken?)saved.NativeReturnValue, ["completionEventSuccess"] = (JToken?)saved.CompletionEventSuccess,
                        ["artifact"] = saved.Artifact == null ? JValue.CreateNull() : new JObject {
                            ["metadataAssetId"] = saved.Artifact.MetadataAssetId, ["dataAssetId"] = saved.Artifact.DataAssetId,
                            ["bytes"] = saved.Artifact.Bytes, ["sha256"] = saved.Artifact.Sha256 } };
                    break;
                case AutosaveSettingsFinished settings:
                    body = new JObject { ["kind"] = "autosaveTerminal", ["operationId"] = settings.OperationId,
                        ["submissionKnowledge"] = Word(settings.Submission), ["reasonCode"] = settings.ReasonCode,
                        ["applied"] = settings.Applied.HasValue ? Settings(settings.Applied.Value) : (JToken)JValue.CreateNull(),
                        ["persisted"] = settings.Persisted.HasValue ? Settings(settings.Persisted.Value) : (JToken)JValue.CreateNull() };
                    break;
                case TaskCreated created:
                    body = new JObject { ["kind"] = "taskCreated", ["taskId"] = created.TaskId, ["goalRevision"] = 1,
                        ["controlVersion"] = 1, ["decision"] = Decision(created.Decision), ["goal"] = Goal(created.Goal) };
                    break;
                case TaskGoalRevised revised:
                    body = new JObject { ["kind"] = "taskGoalRevised", ["taskId"] = revised.TaskId,
                        ["expectedGoalRevision"] = revised.ExpectedGoalRevision, ["goalRevision"] = revised.GoalRevision,
                        ["expectedControlVersion"] = revised.ExpectedControlVersion, ["decision"] = Decision(revised.Decision), ["goal"] = Goal(revised.Goal) };
                    if (revised.ResumeSource is { } resume) body["taskSaveSource"] = TaskSourceProof(resume);
                    break;
                case TaskStopped stopped:
                    body = new JObject { ["kind"] = "taskStopped", ["taskId"] = stopped.TaskId,
                        ["expectedControlVersion"] = stopped.ExpectedControlVersion, ["controlVersion"] = stopped.ControlVersion,
                        ["decision"] = Decision(stopped.Decision) };
                    break;
                default:
                    body = EncodeOrdinaryEntry(record.Entry);
                    if (record.Entry is OperationAccepted accepted)
                        body["actorIdentity"] = accepted.Intent.ProfileInstanceId == null
                            ? new JObject { ["kind"] = "legacyUnrecorded" }
                            : new JObject { ["kind"] = "recorded", ["profileInstanceId"] = accepted.Intent.ProfileInstanceId };
                    break;
            }
            return new JObject { ["sequence"] = record.Sequence, ["environmentId"] = record.EnvironmentId, ["entry"] = body };

        }

        private static JournalRecord DecodeRecord(JObject value, int revision)
        {
            var body = (JObject)value["entry"]!;
            string kind = (string)body["kind"]!;
            JournalEntry entry;
            switch (kind)
            {
                case "buildingServicePolicyTerminal":
                    entry = new BuildingServicePolicyFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, (bool?)body["observed"]);
                    break;
                case "transportLineFareTerminal":
                    entry = new TransportLineFareFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, (int?)body["observed"]);
                    break;
                case "transportLineVehicleCountTerminal":
                    entry = new TransportLineVehicleCountFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, (int?)body["observed"]);
                    break;
                case "modActionTerminal":
                    var report = body["observed"] as JObject;
                    entry = new ModActionFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        (string?)report?["result"], (string?)report?["reference"], (int?)report?["affected"]);
                    break;
                case "cityPolicyTerminal":
                    entry = new CityPolicyFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        body["observed"] is JObject observed ? ReadCityPolicyValue(observed) : ((bool, double?)?)null);
                    break;
                case "economyServiceBudgetTerminal":
                    entry = new EconomyServiceBudgetFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, (int?)body["observed"]);
                    break;
                case "economyLoanTerminal":
                    entry = new EconomyLoanFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, (int?)body["observed"]);
                    break;
                case "economyServiceFeeTerminal":
                    entry = new EconomyServiceFeeFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, (double?)body["observed"]);
                    break;
                case "economyTaxTerminal":
                    entry = new EconomyTaxFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        body["observed"] is JObject taxes ? ReadTaxObservation(taxes) : null);
                    break;
                case "transportLineColorTerminal":
                    var color = body["observed"] as JObject;
                    entry = new TransportLineColorFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        color == null ? null : ReadLineColor(color["color"]!), (int?)color?["registeredVehicles"], (int?)color?["matchingVehicles"]);
                    break;
                case "transportLineDeleteTerminal":
                    entry = new TransportLineDeleteFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        body["observed"] is JObject proof ? new TransportLineDeleteEvidence((bool)proof["lineRemoved"]!,
                            (int)proof["waypointsRemaining"]!, (int)proof["segmentsRemaining"]!, (int)proof["stopsMissing"]!,
                            (int)proof["lineLinksRemaining"]!, (int)proof["otherLinksMissing"]!) : null);
                    break;
                case "transportLineServiceTerminal":
                    entry = new TransportLineServiceFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, (string?)body["observed"]);
                    break;
                case "transportVehicleSelectionTerminal":
                    entry = new TransportVehicleSelectionFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, (string?)body["observed"]);
                    break;
                case "buildingServiceDistrictTerminal":
                    entry = new BuildingServiceDistrictFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, (bool?)body["observed"]);
                    break;
                case "fixedUpgradeTerminal":
                    entry = BuildingBuildFinished.FixedUpgrade((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        body["building"] is JObject parent ? ((int)parent["index"]!, (int)parent["version"]!) : ((int, int)?)null,
                        body["upgrade"] is JObject upgrade ? ((int)upgrade["index"]!, (int)upgrade["version"]!) : ((int, int)?)null,
                        (int?)body["charge"], (bool)body["notificationQueued"]!, (bool)body["registered"]!);
                    break;
                case "buildingBuildTerminal":
                    entry = new BuildingBuildFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        body["building"] is JObject built ? ((int)built["index"]!, (int)built["version"]!) : ((int, int)?)null,
                        (int?)body["charge"], (bool)body["notificationQueued"]!);
                    break;
                case "roadBuildTerminal":
                    entry = new RoadBuildFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        ((JArray)body["edges"]!).Select(ReadEdge).ToArray(),
                        (int?)body["charge"], (body["replacements"] as JArray)?.Select(row => new RoadSplitEvidence(
                            ReadEdge(row["original"]!), ((int)row["junction"]!["index"]!, (int)row["junction"]!["version"]!),
                            ReadEdge(row["before"]!), ReadEdge(row["after"]!))).ToArray());
                    break;
                case "zonePaintTerminal":
                    entry = new ZonePaintFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        (int?)body["plannedCells"], (int?)body["verifiedCells"]);
                    break;
                case "roadZoningTerminal":
                    entry = new RoadZoningFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        (string?)body["observedEnabledSides"], (bool)body["cellsVerified"]!, (bool)body["entrancesVerified"]!,
                        (int?)body["settledNetAmount"]);
                    break;
                case "objectNameChangeTerminal":
                    entry = new ObjectNameChangeFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        body["readback"] is JObject naming ? new ObjectNameReadback((string?)naming["customName"],
                            (string)naming["nativeLabel"]!) : null);
                    break;
                case "gameExitTerminal":
                    entry = new GameExitFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!);
                    break;
                case "landPurchaseTerminal":
                    entry = new LandPurchaseFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        body["evidence"] is JObject readback ? new LandPurchaseEvidence((int)readback["cashBefore"]!,
                            (int)readback["cashAfter"]!, (int)readback["permitsBefore"]!, (int)readback["permitsAfter"]!,
                            (int)readback["ownedTiles"]!) : null, (bool)body["purchased"]!);
                    break;
                case "developmentUnlockTerminal":
                    entry = new DevelopmentUnlockFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        body["points"] is JObject points ? new DevelopmentPointReadback((int)points["before"]!, (int)points["after"]!) : null,
                        (bool)body["unlocked"]!);
                    break;
                case "milestoneCloseTerminal":
                    entry = new MilestoneCloseFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, (bool)body["closed"]!);
                    break;
                case "simulationSpeedTerminal":
                    entry = new SimulationSpeedFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, (int?)body["selectedSpeed"]);
                    break;
                case "simulationAdvanceTerminal":
                    entry = new SimulationAdvanceFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        body["evidence"] is JObject evidence ? new SimulationAdvanceEvidence((uint)evidence["startFrame"]!,
                            (uint)evidence["endFrame"]!, (long)evidence["elapsedMilliseconds"]!) : null);
                    break;
                case "overwriteOriginalVerified": entry = new SaveOverwriteOriginalVerified((string)body["operationId"]!); break;
                case "saveTerminal":
                    var artifact = body["artifact"] as JObject;
                    entry = new SaveOperationFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        (bool?)body["nativeReturnValue"], (bool?)body["completionEventSuccess"],
                        artifact == null ? null : new SaveArtifactProof((string)artifact["metadataAssetId"]!, (string)artifact["dataAssetId"]!,
                            (long)artifact["bytes"]!, (string)artifact["sha256"]!));
                    break;
                case "autosaveTerminal":
                    entry = new AutosaveSettingsFinished((string)body["operationId"]!,
                        EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!,
                        body["applied"] is JObject applied ? Settings(applied) : (AutosaveSettingsValues?)null,
                        body["persisted"] is JObject persisted ? Settings(persisted) : (AutosaveSettingsValues?)null);
                    break;
                case "taskCreated": entry = new TaskCreated((string)body["taskId"]!, Decision((JObject)body["decision"]!), Goal((JObject)body["goal"]!)); break;
                case "taskGoalRevised": entry = new TaskGoalRevised((string)body["taskId"]!, (long)body["expectedGoalRevision"]!,
                    (long)body["goalRevision"]!, (long)body["expectedControlVersion"]!, Decision((JObject)body["decision"]!), Goal((JObject)body["goal"]!),
                    body["taskSaveSource"] is JObject resume ? TaskSourceProof(resume) : null); break;
                case "taskStopped": entry = new TaskStopped((string)body["taskId"]!, (long)body["expectedControlVersion"]!,
                    (long)body["controlVersion"]!, Decision((JObject)body["decision"]!)); break;
                case "accepted":
                    var identity = (JObject)body["actorIdentity"]!;
                    entry = ReadAccepted(body, revision, (string)identity["kind"]! == "recorded" ? (string)identity["profileInstanceId"]! : null);
                    break;
                default: entry = DecodeOrdinaryEntry(body, revision); break;
            }
            return new JournalRecord((long)value["sequence"]!, (string)value["environmentId"]!, entry, revision);
        }

        private static RoadBuiltEdge ReadEdge(JToken value) => new((int)value["index"]!, (int)value["version"]!);

        private static JObject Settings(AutosaveSettingsValues value) => new JObject
        {
            ["enabled"] = value.Enabled, ["intervalSeconds"] = value.IntervalSeconds, ["retentionCount"] = value.RetentionCount
        };
        private static AutosaveSettingsValues Settings(JObject value) => new AutosaveSettingsValues(
            (bool)value["enabled"]!, (int)value["intervalSeconds"]!, (int)value["retentionCount"]!);

        private static JObject Decision(TaskDecision value) => new JObject {
            ["submissionKey"] = new JObject { ["writeContextId"] = value.Key.WriteContextId, ["requestId"] = value.Key.RequestId },
            ["actor"] = new JObject { ["profileId"] = value.Actor.ProfileId, ["profileInstanceId"] = value.Actor.ProfileInstanceId,
                ["authorityEpoch"] = value.Actor.AuthorityEpoch, ["grantEpoch"] = value.Actor.GrantEpoch },
            ["source"] = Source(value.Source), ["commandHash"] = value.CommandHash };
        private static TaskDecision Decision(JObject value)
        {
            var key = (JObject)value["submissionKey"]!; var actor = (JObject)value["actor"]!;
            return new TaskDecision(new SubmissionKey((string)key["writeContextId"]!, (string)key["requestId"]!),
                new TaskActor((string)actor["profileId"]!, (string)actor["profileInstanceId"]!, (long)actor["authorityEpoch"]!, (long)actor["grantEpoch"]!),
                Source((JObject)value["source"]!), (string)value["commandHash"]!);
        }
        private static JObject Goal(TaskStatedGoal value) => new JObject { ["kind"] = "statedIntent", ["title"] = value.Title,
            ["requestText"] = value.RequestText, ["constraintsText"] = new JArray(value.ConstraintsText), ["acceptanceText"] = new JArray(value.AcceptanceText) };
        private static TaskStatedGoal Goal(JObject value) => new TaskStatedGoal((string)value["title"]!, (string)value["requestText"]!,
            ((JArray)value["constraintsText"]!).Select(item => (string)item!).ToArray(), ((JArray)value["acceptanceText"]!).Select(item => (string)item!).ToArray());
        private static JObject WriteCityPolicyValue((bool Active, double? Adjustment) value) => new() {
            ["active"] = value.Active,
            ["adjustment"] = value.Adjustment is double amount ? new JValue(amount) : JValue.CreateNull()
        };

        private static (bool Active, double? Adjustment) ReadCityPolicyValue(JToken value) =>
            ((bool)value["active"]!, (double?)value["adjustment"]);
    }
}
