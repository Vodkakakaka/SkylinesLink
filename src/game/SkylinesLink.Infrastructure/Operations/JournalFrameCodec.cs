using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;

namespace SkylinesLink.Infrastructure.Operations
{
    internal sealed class UnsupportedJournalVersionException : IOException
    { internal UnsupportedJournalVersionException() : base("Operation journal format is incompatible.") { } }

    internal static partial class JournalFrameCodec
    {
        private const int HeaderBytes = 12, DigestBytes = 32;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static byte[] EncodeDocument(JObject document, string schemaId, byte version, int maximumPayload, out int length)
        {
            if (!ContractCatalog.Validate(schemaId, document).Valid) throw new InvalidDataException("Journal record contract invalid.");
            using var target = new FrameBuffer(maximumPayload);
            try
            {
                using (var text = new StreamWriter(target, Utf8, 256, true))
                using (var json = new JsonTextWriter(text) { CloseOutput = false, Formatting = Formatting.None })
                { document.WriteTo(json); json.Flush(); text.Flush(); }
                int payloadEnd = checked((int)target.Length);
                byte[] frame = target.GetBuffer();
                frame[0] = (byte)'S'; frame[1] = (byte)'L'; frame[2] = (byte)'J'; frame[3] = (byte)'O'; frame[4] = version;
                uint size = checked((uint)(payloadEnd - HeaderBytes));
                for (int i = 0; i < 4; i++) frame[8 + i] = (byte)(size >> (8 * i));
                using (var sha = SHA256.Create()) Buffer.BlockCopy(sha.ComputeHash(frame, 0, payloadEnd), 0, frame, payloadEnd, DigestBytes);
                length = payloadEnd + DigestBytes;
                return frame;
            }
            catch { Array.Clear(target.GetBuffer(), 0, target.Capacity); throw; }
        }

        private sealed class FrameBuffer : MemoryStream
        {
            private readonly int limit;

            internal FrameBuffer(int maximumPayload) : base(1024)
            {
                limit = HeaderBytes + maximumPayload + DigestBytes;
                Position = HeaderBytes;
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                int required = checked((int)Position + count + DigestBytes);
                if (required > limit) throw new InvalidDataException("Journal frame length exceeds its payload budget.");
                if (required > Capacity)
                {
                    byte[] previous = GetBuffer();
                    Capacity = Math.Min(limit, Math.Max(required, Capacity * 2));
                    Array.Clear(previous, 0, previous.Length);
                }
                base.Write(buffer, offset, count);
            }
        }

        internal static JournalRecord? Read(Stream source)
        {
            var header = new byte[12];
            int first = source.ReadByte();
            if (first < 0) return null;
            header[0] = checked((byte)first); ReadExactly(source, header, 1, 11);
            if (header[0] != 'S' || header[1] != 'L' || header[2] != 'J' || header[3] != 'O' || header[5] != 0 || header[6] != 0 || header[7] != 0)
                throw new InvalidDataException("Journal frame header invalid.");
            byte version = header[4];
            string schema = Schema(version);
            uint size = (uint)header[8] | ((uint)header[9] << 8) | ((uint)header[10] << 16) | ((uint)header[11] << 24);
            int maximumPayload = version == 3 || version == 17 ? MaximumMetadataPayload : OperationLimits.MaximumRecordPayload;
            if (size == 0 || size > maximumPayload) throw new InvalidDataException("Journal frame length invalid.");
            var frame = new byte[checked((int)size + 44)];
            try
            {
                Buffer.BlockCopy(header, 0, frame, 0, header.Length); ReadExactly(source, frame, 12, checked((int)size + 32));
                using (var sha = SHA256.Create())
                {
                    var hash = sha.ComputeHash(frame, 0, checked((int)size + 12));
                    int different = 0;
                    for (int i = 0; i < 32; i++) different |= hash[i] ^ frame[12 + (int)size + i];
                    if (different != 0) throw new InvalidDataException("Journal frame digest invalid.");
                }
                var value = (JObject)ContractCatalog.ParseAndValidate(schema, Utf8.GetString(frame, 12, (int)size));
                var record = DecodeRecord(value, version);
                if (!IsTaskMetadata(record.Entry) && size > OperationLimits.MaximumRecordPayload)
                    throw new InvalidDataException("Operation frame exceeds its own payload budget.");
                return record;
            }
            finally { Array.Clear(frame, 0, frame.Length); }
        }
        private static string Schema(int revision) => revision switch
        {
            3 => SchemaIds.OperationJournalRecordV3,
            4 => SchemaIds.OperationJournalRecordV4,
            5 => SchemaIds.OperationJournalRecordV5,
            6 => SchemaIds.OperationJournalRecordV6,
            7 => SchemaIds.OperationJournalRecordV7,
            8 => SchemaIds.OperationJournalRecordV8,
            9 => SchemaIds.OperationJournalRecordV9,
            10 => SchemaIds.OperationJournalRecordV10,
            11 => SchemaIds.OperationJournalRecordV11,
            12 => SchemaIds.OperationJournalRecordV12,
            13 => SchemaIds.OperationJournalRecordV13,
            14 => SchemaIds.OperationJournalRecordV14,
            15 => SchemaIds.OperationJournalRecordV15,
            16 => SchemaIds.OperationJournalRecordV16,
            17 => SchemaIds.OperationJournalRecordV17,
            18 => SchemaIds.OperationJournalRecordV18,
            19 => SchemaIds.OperationJournalRecordV19,
            20 => SchemaIds.OperationJournalRecordV20,
            21 => SchemaIds.OperationJournalRecordV21,
            22 => SchemaIds.OperationJournalRecordV22,
            23 => SchemaIds.OperationJournalRecordV23,
            24 => SchemaIds.OperationJournalRecordV24,
            25 => SchemaIds.OperationJournalRecordV25,
            26 => SchemaIds.OperationJournalRecordV26,
            27 => SchemaIds.OperationJournalRecordV27,
            28 => SchemaIds.OperationJournalRecordV28,
            29 => SchemaIds.OperationJournalRecordV29,
            30 => SchemaIds.OperationJournalRecordV30,
            31 => SchemaIds.OperationJournalRecordV31,
            32 => SchemaIds.OperationJournalRecordV32,
            33 => SchemaIds.OperationJournalRecordV33,
            34 => SchemaIds.OperationJournalRecordV34,
            35 => SchemaIds.OperationJournalRecordV35,
            36 => SchemaIds.OperationJournalRecordV36,
            37 => SchemaIds.OperationJournalRecordV37,
            38 => SchemaIds.OperationJournalRecordV38,
            39 => SchemaIds.OperationJournalRecordV39,
            40 => SchemaIds.OperationJournalRecordV40,
            41 => SchemaIds.OperationJournalRecordV41,
            42 => SchemaIds.OperationJournalRecordV42,
            43 => SchemaIds.OperationJournalRecordV43,
            _ => throw new UnsupportedJournalVersionException()
        };
        private static void ReadExactly(Stream stream, byte[] value, int offset, int length)
        {
            while (length != 0)
            { int read = stream.Read(value, offset, length); if (read == 0) throw new EndOfStreamException(); offset += read; length -= read; }
        }

        private static JObject EncodeOrdinaryEntry(JournalEntry entry)
        {
            JObject body;
            switch (entry)
            {
                case StoreOpened header: body = new JObject { ["kind"] = "header", ["storeId"] = header.StoreId }; break;
                case OperationAccepted accepted:
                    var intent = accepted.Intent;
                    body = new JObject { ["kind"] = "accepted", ["operationId"] = intent.OperationId, ["originInstanceId"] = intent.OriginInstanceId,
                        ["writeContextId"] = intent.Key.WriteContextId, ["requestId"] = intent.Key.RequestId, ["commandHash"] = intent.CommandHash,
                        ["profileId"] = intent.ProfileId, ["authorityEpoch"] = intent.AuthorityEpoch, ["grantEpoch"] = intent.GrantEpoch,
                        ["source"] = Source(intent.Source), ["target"] = Target(intent.Target, taskSave: intent.TaskSave != null) };
                    if (intent.TaskSave is { } binding)
                        body["taskSave"] = new JObject { ["taskId"] = binding.TaskId, ["goalRevision"] = binding.GoalRevision,
                            ["controlVersion"] = binding.ControlVersion };
                    if (intent.TaskSaveSource is { } taskSource) body["taskSaveSource"] = TaskSourceProof(taskSource);
                    break;
                case CommitIntended commit:
                    body = new JObject { ["kind"] = "commitIntent", ["operationId"] = commit.OperationId, ["target"] = Target(commit.Target),
                        ["nativeHost"] = new JObject { ["processId"] = commit.NativeHost.ProcessId, ["creationTime"] = commit.NativeHost.CreationTime.ToString(CultureInfo.InvariantCulture) } };
                    if (commit.OverwriteRecovery is SaveOverwriteRecovery recovery)
                        body["overwriteRecovery"] = new JObject { ["dataAssetId"] = recovery.DataAssetId, ["outerCid"] = recovery.OuterCid,
                            ["dataOffset"] = recovery.DataOffset, ["dataBytes"] = recovery.DataBytes };
                    break;
                case NativeTerminated terminal:
                    body = new JObject { ["kind"] = "nativeTerminal", ["operationId"] = terminal.OperationId, ["physicalTaskState"] = Word(terminal.State),
                        ["loadReturnValue"] = terminal.LoadReturnValue.HasValue ? new JValue(terminal.LoadReturnValue.Value) : JValue.CreateNull(),
                        ["boundTarget"] = terminal.BoundTarget == null ? JValue.CreateNull() : Target(terminal.BoundTarget, includeNewGame: false) }; break;
                case OperationFinished final:
                    body = new JObject { ["kind"] = "terminal", ["operationId"] = final.OperationId, ["state"] = final.State,
                        ["mayHaveApplied"] = final.MayHaveApplied, ["submissionKnowledge"] = Word(final.Submission), ["reasonCode"] = final.ReasonCode,
                        ["load"] = Facts(final.Load) }; break;
                default: throw new InvalidDataException("Unsupported journal entry.");
            }
            return body;
        }
        private static JournalEntry DecodeOrdinaryEntry(JObject body, int revision)
        {
            string kind = (string)body["kind"]!;
            JournalEntry entry;
            switch (kind)
            {
                case "header": entry = new StoreOpened((string)body["storeId"]!); break;
                case "commitIntent":
                    var native = (JObject)body["nativeHost"]!;
                    var recovery = body["overwriteRecovery"] as JObject;
                    entry = new CommitIntended((string)body["operationId"]!, Target((JObject)body["target"]!, revision),
                        new NativeHostIdentity((int)native["processId"]!, CanonicalNumber((string)native["creationTime"]!)),
                        recovery == null ? null : new SaveOverwriteRecovery((string)recovery["dataAssetId"]!, (string)recovery["outerCid"]!,
                            (long)recovery["dataOffset"]!, (long)recovery["dataBytes"]!)); break;
                case "nativeTerminal": entry = new NativeTerminated((string)body["operationId"]!, EnumValue<NativeLoadTaskState>((string)body["physicalTaskState"]!),
                    (bool?)body["loadReturnValue"],
                    body["boundTarget"]!.Type == JTokenType.Null ? null : ReadLoadTarget((JObject)body["boundTarget"]!)); break;
                case "terminal": entry = new OperationFinished((string)body["operationId"]!, (string)body["state"]!, (bool)body["mayHaveApplied"]!,
                    EnumValue<SubmissionKnowledge>((string)body["submissionKnowledge"]!), (string)body["reasonCode"]!, Facts((JObject)body["load"]!)); break;
                default: throw new InvalidDataException("Unsupported journal entry.");
            }
            return entry;
        }
        private static OperationAccepted ReadAccepted(JObject body, int revision, string? profileInstanceId)
        {
            var binding = body["taskSave"] as JObject;
            var taskSource = body["taskSaveSource"] as JObject;
            return new OperationAccepted(new OperationIntent((string)body["operationId"]!, (string)body["originInstanceId"]!,
                new SubmissionKey((string)body["writeContextId"]!, (string)body["requestId"]!), (string)body["commandHash"]!,
                (string)body["profileId"]!, (long)body["authorityEpoch"]!, (long)body["grantEpoch"]!,
                Source((JObject)body["source"]!), Target((JObject)body["target"]!, revision), profileInstanceId,
                binding == null ? null : new TaskSaveBinding((string)binding["taskId"]!, (long)binding["goalRevision"]!, (long)binding["controlVersion"]!),
                taskSource == null ? null : TaskSourceProof(taskSource)));
        }
        private static JObject TaskSourceProof(TaskSaveSource value) => new JObject { ["operationId"] = value.OperationId, ["version"] = Version(value.Version) };
        private static TaskSaveSource TaskSourceProof(JObject value) => new TaskSaveSource((string)value["operationId"]!, Version((JObject)value["version"]!));
        private static JObject Version(LocalSaveVersion value) => new JObject { ["metadataAssetId"] = value.MetadataAssetId,
            ["bytes"] = value.Bytes, ["sha256"] = value.Sha256 };
        private static LocalSaveVersion Version(JObject value) => new LocalSaveVersion((string)value["metadataAssetId"]!,
            (long)value["bytes"]!, (string)value["sha256"]!);
        private static JObject Source(WorldContextSnapshot value) => new JObject { ["instanceId"] = value.InstanceId,
            ["generation"] = value.Generation.ToString(CultureInfo.InvariantCulture), ["gameState"] = value.State, ["cityId"] = value.CityId == null ? JValue.CreateNull() : new JValue(value.CityId) };
        private static WorldContextSnapshot Source(JObject value) => new WorldContextSnapshot((string)value["instanceId"]!,
            CanonicalNumber((string)value["generation"]!), (string)value["gameState"]!, (string?)value["cityId"]);
        private static JObject Target(OperationTarget value, bool taskSave = false, bool includeNewGame = true)
        {
            if (value is BuildingServicePolicyTarget policy)
                return new JObject { ["building"] = new JObject { ["index"] = policy.Index, ["version"] = policy.Version },
                    ["policy"] = policy.Policy, ["expected"] = policy.Expected, ["desired"] = policy.Desired };
            if (value is TransportLineFareTarget fare)
                return new JObject { ["line"] = new JObject { ["index"] = fare.Index, ["version"] = fare.Version },
                    ["expectedAmount"] = fare.ExpectedAmount, ["desiredAmount"] = fare.DesiredAmount };
            if (value is TransportLineVehicleCountTarget count)
                return new JObject { ["line"] = new JObject { ["index"] = count.Index, ["version"] = count.Version },
                    ["expectedCount"] = count.ExpectedCount, ["desiredCount"] = count.DesiredCount };
            if (value is TransportLineDeleteTarget deletion)
                return new JObject { ["line"] = new JObject { ["index"] = deletion.Index, ["version"] = deletion.Version } };
            if (value is ModActionTarget action)
                return new JObject { ["action"] = action.ActionId, ["subject"] = action.Subject,
                    ["parametersSha256"] = action.ParametersSha256 };
            if (value is CityPolicyTarget cityPolicy)
            {
                var command = new JObject {
                    ["policy"] = new JObject { ["index"] = cityPolicy.Index, ["version"] = cityPolicy.Version },
                    ["expected"] = WriteCityPolicyValue(cityPolicy.Expected), ["desired"] = WriteCityPolicyValue(cityPolicy.Desired),
                    ["replaces"] = cityPolicy.Replaces is { } peer
                        ? (JToken)new JObject { ["index"] = peer.Index, ["version"] = peer.Version } : JValue.CreateNull()
                };
                if (cityPolicy.District is { } area)
                    command["district"] = new JObject { ["index"] = area.Index, ["version"] = area.Version };
                return command;
            }
            if (value is EconomyServiceBudgetTarget budget)
                return new JObject { ["servicePrefab"] = new JObject { ["index"] = budget.Index, ["version"] = budget.Version },
                    ["expectedPercent"] = budget.ExpectedPercent, ["desiredPercent"] = budget.DesiredPercent };
            if (value is EconomyLoanTarget loan)
                return new JObject { ["expectedPrincipal"] = loan.ExpectedPrincipal, ["desiredPrincipal"] = loan.DesiredPrincipal };
            if (value is EconomyServiceFeeTarget serviceFee)
                return new JObject { ["servicePrefab"] = new JObject { ["index"] = serviceFee.Index, ["version"] = serviceFee.Version },
                    ["resource"] = serviceFee.Resource, ["expectedRate"] = (double)serviceFee.ExpectedRate, ["desiredRate"] = (double)serviceFee.DesiredRate };
            if (value is EconomyTaxTarget tax)
                return new JObject { ["area"] = tax.Area, ["educationLevel"] = (JToken?)tax.EducationLevel,
                    ["resource"] = (JToken?)tax.Resource, ["expectedPercent"] = tax.ExpectedPercent, ["desiredPercent"] = tax.DesiredPercent };
            if (value is TransportLineColorTarget color)
                return new JObject { ["line"] = new JObject { ["index"] = color.Index, ["version"] = color.Version },
                    ["expected"] = WriteLineColor(color.Expected), ["desired"] = WriteLineColor(color.Desired) };
            if (value is TransportLineServiceTarget service)
                return new JObject { ["kind"] = service.Kind, ["line"] = new JObject { ["index"] = service.Index, ["version"] = service.Version },
                    ["expected"] = service.Expected, ["desired"] = service.Desired };
            if (value is TransportVehicleSelectionTarget selection)
                return new JObject { ["line"] = new JObject { ["index"] = selection.Index, ["version"] = selection.Version },
                    ["column"] = selection.Column, ["expectedVersion"] = selection.ExpectedVersion,
                    ["models"] = new JArray(selection.Models.Select(model =>
                        new JObject { ["index"] = model.Index, ["version"] = model.Version })) };
            if (value is BuildingServiceDistrictTarget district)
                return new JObject { ["building"] = new JObject { ["index"] = district.Index, ["version"] = district.Version },
                    ["district"] = new JObject { ["index"] = district.DistrictIndex, ["version"] = district.DistrictVersion },
                    ["districtType"] = district.DistrictType, ["expected"] = district.Expected, ["desired"] = district.Desired };
            if (value is BuildingBuildTarget building) return building.CommandFacts();
            if (value is RoadBuildTarget road) return new JObject {
                ["candidateVersion"] = road.CandidateVersion, ["query"] = road.QueryFacts() };
            if (value is RoadZoningTarget zoning)
            {
                var zoningTarget = new JObject {
                    ["candidateVersion"] = zoning.CandidateVersion, ["query"] = ContractCodec.EncodeRoadZoningPreflightQuery(zoning.ToQuery()) };
                if (zoning.ExpectedNetAmount != 0) zoningTarget["expectedNetAmount"] = zoning.ExpectedNetAmount;
                return zoningTarget;
            }
            if (value is ZonePaintTarget paint) return new JObject {
                ["candidateVersion"] = paint.CandidateVersion, ["selection"] = ContractCodec.EncodeZonePaintQuery(paint.Selection.ToQuery()) };
            if (value is ObjectNameChangeTarget naming) return new JObject {
                ["requestedIndex"] = naming.RequestedIndex, ["requestedVersion"] = naming.RequestedVersion,
                ["targetIndex"] = naming.TargetIndex, ["targetVersion"] = naming.TargetVersion,
                ["name"] = naming.Name == null ? JValue.CreateNull() : new JValue(naming.Name) };
            if (value is GameExitTarget exit) return new JObject {
                ["saveOperationId"] = exit.SaveOperationId == null ? JValue.CreateNull() : new JValue(exit.SaveOperationId) };
            if (value is SimulationSpeedTarget speed) return new JObject { ["speed"] = speed.Speed };
            if (value is SimulationAdvanceTarget advance) return new JObject { ["speed"] = advance.Speed,
                ["maximumFrames"] = advance.MaximumFrames, ["maximumMilliseconds"] = advance.MaximumMilliseconds };
            if (value is MilestoneCloseTarget milestone) return new JObject { ["index"] = milestone.Index,
                ["entityIndex"] = milestone.EntityIndex, ["entityVersion"] = milestone.EntityVersion };
            if (value is LandPurchaseTarget land) return new JObject { ["selectionFingerprint"] = land.SelectionFingerprint,
                ["tileCount"] = land.TileCount, ["expectedCost"] = land.ExpectedCost, ["expectedUpkeepChange"] = land.ExpectedUpkeepChange };
            if (value is DevelopmentUnlockTarget development) return new JObject { ["entityIndex"] = development.EntityIndex,
                ["entityVersion"] = development.EntityVersion, ["expectedPointCost"] = development.ExpectedPointCost };
            if (value is LocalSaveTarget save)
            {
                var destination = new JObject { ["name"] = save.Name, ["maximumBytes"] = save.MaximumBytes };
                if (save.Previous is LocalSaveVersion previous)
                {
                    destination["capturePreview"] = save.CapturePreview;
                    destination["previous"] = Version(previous);
                }
                else if (taskSave)
                {
                    destination["capturePreview"] = save.CapturePreview;
                    destination["previous"] = JValue.CreateNull();
                }
                else if (save.CapturePreview) destination["preview"] = "capture";
                return destination;
            }
            if (value is AutosaveSettingsChangeTarget settings)
                return new JObject { ["expected"] = Settings(settings.Expected), ["desired"] = Settings(settings.Desired) };
            var load = (LoadTarget)value;
            var target = new JObject { ["providerId"] = load.ProviderId, ["assetId"] = load.AssetId,
                ["contentVersion"] = load.ContentVersion == null ? JValue.CreateNull() : new JValue(load.ContentVersion) };
            if (includeNewGame && load.NewGame is { } options)
                target["newGame"] = new JObject {
                    ["cityName"] = options.CityName == null ? JValue.CreateNull() : new JValue(options.CityName),
                    ["themeId"] = options.ThemeId == null ? JValue.CreateNull() : new JValue(options.ThemeId),
                    ["modeId"] = options.ModeId, ["leftHandTraffic"] = options.LeftHandTraffic,
                    ["naturalDisasters"] = options.NaturalDisasters };
            return target;
        }
        private static LoadTarget ReadLoadTarget(JObject value) =>
            new LoadTarget((string)value["providerId"]!, (string)value["assetId"]!, (string?)value["contentVersion"]);
        private static LoadTarget ReadNewGameTarget(JObject value)
        {
            var options = (JObject)value["newGame"]!;
            return LoadTarget.NativeNewGame((string)value["assetId"]!, (string)value["contentVersion"]!,
                new NewGameConfiguration((string?)options["cityName"], (string?)options["themeId"], (string)options["modeId"]!,
                    (bool)options["leftHandTraffic"]!, (bool)options["naturalDisasters"]!));
        }
        private static OperationTarget Target(JObject value, int revision) => revision switch
        {
            4 or 6 => new LocalSaveTarget((string)value["name"]!, (long)value["maximumBytes"]!, capturePreview: revision == 6),
            7 or 8 or 15 or 16 => new LocalSaveTarget((string)value["name"]!, (long)value["maximumBytes"]!, (bool)value["capturePreview"]!,
                value["previous"] is JObject previous ? Version(previous) : null),
            5 => new AutosaveSettingsChangeTarget(Settings((JObject)value["expected"]!), Settings((JObject)value["desired"]!)),
            10 => new SimulationSpeedTarget((int)value["speed"]!),
            11 => new SimulationAdvanceTarget((int)value["speed"]!, (int)value["maximumFrames"]!, (int)value["maximumMilliseconds"]!),
            12 => new MilestoneCloseTarget((int)value["index"]!, (int)value["entityIndex"]!, (int)value["entityVersion"]!),
            14 => new LandPurchaseTarget((string)value["selectionFingerprint"]!, (int)value["tileCount"]!,
                (int)value["expectedCost"]!, (int)value["expectedUpkeepChange"]!),
            13 => new DevelopmentUnlockTarget((int)value["entityIndex"]!, (int)value["entityVersion"]!, (int)value["expectedPointCost"]!),
            18 => ReadNewGameTarget(value),
            19 => new GameExitTarget((string?)value["saveOperationId"]),
            20 => new ObjectNameChangeTarget((int)value["requestedIndex"]!, (int)value["requestedVersion"]!,
                (int)value["targetIndex"]!, (int)value["targetVersion"]!, (string?)value["name"]),
            21 => new ZonePaintTarget(ZonePaintSelection.Create(ContractCodec.DecodeZonePaintQuery(value["selection"]!))
                ?? throw new InvalidDataException("Zone paint selection is invalid."), (string)value["candidateVersion"]!),
            22 => new RoadBuildTarget(ContractCodec.DecodeRoadDefinitionQueryV14(value["query"]!), (string)value["candidateVersion"]!),
            23 => new BuildingBuildTarget(ContractCodec.DecodeBuildingBuildCommand(value)),
            25 => new BuildingBuildTarget(ContractCodec.DecodeFixedUpgradeInstallCommand(value)),
            28 => new BuildingBuildTarget(ContractCodec.DecodeFixedUpgradeInstallCommandV2(value)),
            29 => new BuildingServicePolicyTarget((int)value["building"]!["index"]!, (int)value["building"]!["version"]!,
                (string)value["policy"]!, (bool)value["expected"]!, (bool)value["desired"]!),
            30 => new BuildingServiceDistrictTarget((int)value["building"]!["index"]!, (int)value["building"]!["version"]!,
                (int)value["district"]!["index"]!, (int)value["district"]!["version"]!, (string)value["districtType"]!,
                (bool)value["expected"]!, (bool)value["desired"]!),
            31 => new TransportLineFareTarget((int)value["line"]!["index"]!, (int)value["line"]!["version"]!,
                (int)value["expectedAmount"]!, (int)value["desiredAmount"]!),
            32 => ReadVehicleSelection(value),
            33 => new TransportLineServiceTarget((int)value["line"]!["index"]!, (int)value["line"]!["version"]!,
                (string)value["kind"]!, (string)value["expected"]!, (string)value["desired"]!),
            34 => new TransportLineVehicleCountTarget((int)value["line"]!["index"]!, (int)value["line"]!["version"]!,
                (int)value["expectedCount"]!, (int)value["desiredCount"]!),
            35 => new TransportLineDeleteTarget((int)value["line"]!["index"]!, (int)value["line"]!["version"]!),
            43 => new ModActionTarget((string)value["action"]!, (string)value["subject"]!, (string)value["parametersSha256"]!),
            41 or 42 => new CityPolicyTarget((int)value["policy"]!["index"]!, (int)value["policy"]!["version"]!,
                ReadCityPolicyValue(value["expected"]!), ReadCityPolicyValue(value["desired"]!),
                value["replaces"] is JObject peer ? ((int)peer["index"]!, (int)peer["version"]!) : ((int, int)?)null,
                value["district"] is JObject area ? ((int)area["index"]!, (int)area["version"]!) : ((int, int)?)null),
            40 => new EconomyServiceBudgetTarget((int)value["servicePrefab"]!["index"]!, (int)value["servicePrefab"]!["version"]!,
                (int)value["expectedPercent"]!, (int)value["desiredPercent"]!),
            39 => new EconomyLoanTarget((int)value["expectedPrincipal"]!, (int)value["desiredPrincipal"]!),
            38 => new EconomyServiceFeeTarget((int)value["servicePrefab"]!["index"]!, (int)value["servicePrefab"]!["version"]!,
                (string)value["resource"]!, (double)value["expectedRate"]!, (double)value["desiredRate"]!),
            37 => new EconomyTaxTarget((string)value["area"]!, (int?)value["educationLevel"], (string?)value["resource"],
                (int)value["expectedPercent"]!, (int)value["desiredPercent"]!),
            36 => new TransportLineColorTarget((int)value["line"]!["index"]!, (int)value["line"]!["version"]!,
                ReadLineColor(value["expected"]!), ReadLineColor(value["desired"]!)),
            26 or 27 => new RoadZoningTarget(ContractCodec.DecodeRoadZoningPreflightQuery(value["query"]!),
                (string)value["candidateVersion"]!, (int?)value["expectedNetAmount"] ?? 0),
            _ => ReadLoadTarget(value)
        };
        private static TransportVehicleSelectionTarget ReadVehicleSelection(JToken value)
        {
            var command = new TransportVehicleSelectionCommand {
                Line = new() { Index = (int)value["line"]!["index"]!, Version = (int)value["line"]!["version"]! },
                Column = (string)value["column"]!, ExpectedVersion = (string)value["expectedVersion"]!, Models = new()
            };
            foreach (var model in value["models"]!)
                command.Models.Add(new() { Index = (int)model["index"]!, Version = (int)model["version"]! });
            return new TransportVehicleSelectionTarget(command);
        }

        private static JObject WriteLineColor(uint color) => new JObject {
            ["red"] = color >> 24, ["green"] = color >> 16 & 255, ["blue"] = color >> 8 & 255, ["alpha"] = color & 255,
        };

        private static uint ReadLineColor(JToken value) => TransportLineColorTarget.Pack(
            checked((byte)(int)value["red"]!), checked((byte)(int)value["green"]!),
            checked((byte)(int)value["blue"]!), checked((byte)(int)value["alpha"]!));

        private static JObject Facts(PersistedLoadFacts value) => new JObject { ["physicalTaskState"] = Word(value.PhysicalTaskState),
            ["loadReturnValue"] = value.LoadReturnValue.HasValue ? new JValue(value.LoadReturnValue.Value) : JValue.CreateNull(), ["targetMatch"] = Word(value.TargetMatch),
            ["correlatedTargetReady"] = value.CorrelatedTargetReady, ["historicalCompletionProven"] = value.HistoricalCompletionProven,
            ["observationEnd"] = Word(value.ObservationEnd), ["observationContext"] = value.ObservationContext == null ? JValue.CreateNull() : Source(value.ObservationContext) };
        private static PersistedLoadFacts Facts(JObject value) => new PersistedLoadFacts(EnumValue<NativeLoadTaskState>((string)value["physicalTaskState"]!),
            (bool?)value["loadReturnValue"],
            EnumValue<LoadTargetMatch>((string)value["targetMatch"]!), (bool)value["correlatedTargetReady"]!, (bool)value["historicalCompletionProven"]!,
            EnumValue<LoadObservationEnd>((string)value["observationEnd"]!), value["observationContext"]!.Type == JTokenType.Null ? null : Source((JObject)value["observationContext"]!));
        internal static string Word<T>(T value) => char.ToLowerInvariant(value!.ToString()![0]) + value.ToString()!.Substring(1);
        private static T EnumValue<T>(string value) where T : struct => Enum.TryParse<T>(value, true, out var result) ? result : throw new InvalidDataException("Invalid journal enum.");
        private static long CanonicalNumber(string value)
        {
            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long result) || result < 0 || result.ToString(CultureInfo.InvariantCulture) != value)
                throw new InvalidDataException("Invalid journal numeric identity.");
            return result;
        }
    }
}
