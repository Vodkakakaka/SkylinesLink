using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Simulation;

namespace SkylinesLink.Application.Operations
{
    public static class OperationCommandHash
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static string Compute(WorldContextSnapshot source, OperationTarget target, TaskSaveBinding? taskSave = null,
            TaskSaveSource? taskSaveSource = null)
        {
            // 此有限类型只有普通字符串/null；长度前缀避免分隔符碰撞，不推导通用 JSON 规范化。
            string?[] values = target switch
            {
                GameExitTarget exit => new[] { "SkylinesLink/game-exit/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId, exit.SaveOperationId },
                LoadTarget { NewGame: { } settings } start => new[] { "SkylinesLink/new-game/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    start.AssetId, start.ContentVersion, settings.CityName, settings.ThemeId, settings.ModeId,
                    settings.LeftHandTraffic ? "true" : "false", settings.NaturalDisasters ? "true" : "false" },
                LoadTarget load => new[] { "SkylinesLink/single-load/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    load.ProviderId, load.AssetId, load.ContentVersion },
                LocalSaveTarget save when save.Previous is LocalSaveVersion previous => new[] { "SkylinesLink/overwrite-local-save/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    save.Name, save.MaximumBytes.ToString(CultureInfo.InvariantCulture), save.CapturePreview ? "true" : "false",
                    previous.MetadataAssetId, previous.Bytes.ToString(CultureInfo.InvariantCulture), previous.Sha256 },
                LocalSaveTarget save => new[] { save.CapturePreview ? "SkylinesLink/new-local-save-with-preview/1" : "SkylinesLink/new-local-save/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    save.Name, save.MaximumBytes.ToString(CultureInfo.InvariantCulture) },
                AutosaveSettingsChangeTarget settings => new[] { "SkylinesLink/autosave-settings-change/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    settings.Expected.Enabled ? "true" : "false", settings.Expected.IntervalSeconds.ToString(CultureInfo.InvariantCulture),
                    settings.Expected.RetentionCount.ToString(CultureInfo.InvariantCulture), settings.Desired.Enabled ? "true" : "false",
                    settings.Desired.IntervalSeconds.ToString(CultureInfo.InvariantCulture), settings.Desired.RetentionCount.ToString(CultureInfo.InvariantCulture) },
                SimulationSpeedTarget speed => new[] { "SkylinesLink/simulation-speed/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    speed.Speed.ToString(CultureInfo.InvariantCulture) },
                SimulationAdvanceTarget advance => new[] { "SkylinesLink/simulation-advance/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    advance.Speed.ToString(CultureInfo.InvariantCulture), advance.MaximumFrames.ToString(CultureInfo.InvariantCulture),
                    advance.MaximumMilliseconds.ToString(CultureInfo.InvariantCulture) },
                MilestoneCloseTarget milestone => new[] { "SkylinesLink/milestone-close/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    milestone.Index.ToString(CultureInfo.InvariantCulture), milestone.EntityIndex.ToString(CultureInfo.InvariantCulture),
                    milestone.EntityVersion.ToString(CultureInfo.InvariantCulture) },
                LandPurchaseTarget land => new[] { "SkylinesLink/land-purchase/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    land.SelectionFingerprint, land.TileCount.ToString(CultureInfo.InvariantCulture),
                    land.ExpectedCost.ToString(CultureInfo.InvariantCulture), land.ExpectedUpkeepChange.ToString(CultureInfo.InvariantCulture) },
                DevelopmentUnlockTarget development => new[] { "SkylinesLink/development-unlock/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    development.EntityIndex.ToString(CultureInfo.InvariantCulture), development.EntityVersion.ToString(CultureInfo.InvariantCulture),
                    development.ExpectedPointCost.ToString(CultureInfo.InvariantCulture) },
                ObjectNameChangeTarget naming => new[] { "SkylinesLink/object-name-change/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    naming.RequestedIndex.ToString(CultureInfo.InvariantCulture), naming.RequestedVersion.ToString(CultureInfo.InvariantCulture),
                    naming.TargetIndex.ToString(CultureInfo.InvariantCulture), naming.TargetVersion.ToString(CultureInfo.InvariantCulture), naming.Name },
                BuildingServicePolicyTarget policy => new[] { "SkylinesLink/building-service-policy/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    policy.Index.ToString(CultureInfo.InvariantCulture), policy.Version.ToString(CultureInfo.InvariantCulture), policy.Policy,
                    policy.Expected ? "true" : "false", policy.Desired ? "true" : "false" },
                BuildingServiceDistrictTarget district => new[] { "SkylinesLink/building-service-district/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    district.Index.ToString(CultureInfo.InvariantCulture), district.Version.ToString(CultureInfo.InvariantCulture),
                    district.DistrictIndex.ToString(CultureInfo.InvariantCulture), district.DistrictVersion.ToString(CultureInfo.InvariantCulture),
                    district.DistrictType, district.Expected ? "true" : "false", district.Desired ? "true" : "false" },
                TransportLineFareTarget fare => new[] { "SkylinesLink/transport-line-fare/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    fare.Index.ToString(CultureInfo.InvariantCulture), fare.Version.ToString(CultureInfo.InvariantCulture),
                    fare.ExpectedAmount.ToString(CultureInfo.InvariantCulture), fare.DesiredAmount.ToString(CultureInfo.InvariantCulture) },
                CityPolicyTarget policy => new[] { policy.District is { } districtPolicy
                        ? FormattableString.Invariant($"SkylinesLink/district-policy-set/1/{districtPolicy.Index}/{districtPolicy.Version}")
                        : "SkylinesLink/city-policy-set/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    policy.Index.ToString(CultureInfo.InvariantCulture), policy.Version.ToString(CultureInfo.InvariantCulture),
                    policy.Expected.Active ? "true" : "false", policy.Expected.Adjustment?.ToString("R", CultureInfo.InvariantCulture),
                    policy.Desired.Active ? "true" : "false", policy.Desired.Adjustment?.ToString("R", CultureInfo.InvariantCulture),
                    policy.Replaces?.Index.ToString(CultureInfo.InvariantCulture), policy.Replaces?.Version.ToString(CultureInfo.InvariantCulture) },
                EconomyServiceBudgetTarget budget => new[] { "SkylinesLink/economy-service-budget-set/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    budget.Index.ToString(CultureInfo.InvariantCulture), budget.Version.ToString(CultureInfo.InvariantCulture),
                    budget.ExpectedPercent.ToString(CultureInfo.InvariantCulture), budget.DesiredPercent.ToString(CultureInfo.InvariantCulture) },
                EconomyLoanTarget loan => new[] { "SkylinesLink/economy-loan-set/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    loan.ExpectedPrincipal.ToString(CultureInfo.InvariantCulture), loan.DesiredPrincipal.ToString(CultureInfo.InvariantCulture) },
                EconomyServiceFeeTarget fee => new[] { "SkylinesLink/economy-service-fee-set/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId, fee.Resource,
                    fee.Index.ToString(CultureInfo.InvariantCulture), fee.Version.ToString(CultureInfo.InvariantCulture),
                    BitConverter.DoubleToInt64Bits(fee.ExpectedRate).ToString(CultureInfo.InvariantCulture),
                    BitConverter.DoubleToInt64Bits(fee.DesiredRate).ToString(CultureInfo.InvariantCulture) },
                EconomyTaxTarget tax => new[] { "SkylinesLink/economy-tax-set/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId, tax.Area,
                    tax.EducationLevel?.ToString(CultureInfo.InvariantCulture) ?? "", tax.Resource ?? "",
                    tax.ExpectedPercent.ToString(CultureInfo.InvariantCulture), tax.DesiredPercent.ToString(CultureInfo.InvariantCulture) },
                ModActionTarget mod => new[] { "SkylinesLink/mod-action/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    mod.ActionId, mod.Subject, mod.ParametersSha256 },
                TransportLineColorTarget color => new[] { "SkylinesLink/transport-line-color/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    color.Index.ToString(CultureInfo.InvariantCulture), color.Version.ToString(CultureInfo.InvariantCulture),
                    color.Expected.ToString(CultureInfo.InvariantCulture), color.Desired.ToString(CultureInfo.InvariantCulture) },
                TransportLineDeleteTarget deletion => new[] { "SkylinesLink/transport-line-delete/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    deletion.Index.ToString(CultureInfo.InvariantCulture), deletion.Version.ToString(CultureInfo.InvariantCulture) },
                TransportLineVehicleCountTarget count => new[] { "SkylinesLink/transport-line-vehicle-count/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    count.Index.ToString(CultureInfo.InvariantCulture), count.Version.ToString(CultureInfo.InvariantCulture),
                    count.ExpectedCount.ToString(CultureInfo.InvariantCulture), count.DesiredCount.ToString(CultureInfo.InvariantCulture) },
                TransportLineServiceTarget service => new[] { "SkylinesLink/transport-line-service/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    service.Index.ToString(CultureInfo.InvariantCulture), service.Version.ToString(CultureInfo.InvariantCulture),
                    service.Kind, service.Expected, service.Desired },
                TransportVehicleSelectionTarget selection => new[] { "SkylinesLink/transport-line-vehicle-selection/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    selection.Index.ToString(CultureInfo.InvariantCulture), selection.Version.ToString(CultureInfo.InvariantCulture),
                    selection.Column, selection.ExpectedVersion, selection.DesiredVersion },
                ZonePaintTarget paint => new[] { "SkylinesLink/zone-paint/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    paint.CandidateVersion, paint.Selection.IntentFingerprint() },
                RoadBuildTarget road => new[] { "SkylinesLink/road-build/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    road.CandidateVersion, road.IntentFacts() },
                RoadZoningTarget zoning => new[] { "SkylinesLink/road-zoning/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId,
                    zoning.EdgeIndex.ToString(CultureInfo.InvariantCulture), zoning.EdgeVersion.ToString(CultureInfo.InvariantCulture),
                    zoning.EnabledSides, zoning.CandidateVersion },
                BuildingBuildTarget building => new[] { "SkylinesLink/building-build/1", source.InstanceId,
                    source.Generation.ToString(CultureInfo.InvariantCulture), source.State, source.CityId, building.IntentFacts() },
                _ => throw new ArgumentException("Unsupported operation target.", nameof(target))
            };
            if (target is RoadZoningTarget { ExpectedNetAmount: not 0 } pricedZoning)
            {
                int count = values.Length;
                Array.Resize(ref values, count + 1);
                values[count] = pricedZoning.ExpectedNetAmount.ToString(CultureInfo.InvariantCulture);
            }
            if (taskSave != null)
            {
                int count = values.Length;
                Array.Resize(ref values, count + 4);
                values[count] = "SkylinesLink/task-save/1";
                values[count + 1] = taskSave.TaskId;
                values[count + 2] = taskSave.GoalRevision.ToString(CultureInfo.InvariantCulture);
                values[count + 3] = taskSave.ControlVersion.ToString(CultureInfo.InvariantCulture);
            }
            if (taskSaveSource != null)
            {
                int count = values.Length;
                Array.Resize(ref values, count + 5);
                values[count] = "SkylinesLink/task-save-source/1";
                values[count + 1] = taskSaveSource.OperationId;
                values[count + 2] = taskSaveSource.Version.MetadataAssetId;
                values[count + 3] = taskSaveSource.Version.Bytes.ToString(CultureInfo.InvariantCulture);
                values[count + 4] = taskSaveSource.Version.Sha256;
            }
            var lengths = new int[values.Length];
            int total = values.Length;
            for (int field = 0; field < values.Length; field++)
            {
                if (values[field] is not string value) continue;
                lengths[field] = Utf8.GetByteCount(value);
                total = checked(total + sizeof(int) + lengths[field]);
            }

            var bytes = new byte[total];
            int offset = 0;
            for (int field = 0; field < values.Length; field++)
            {
                string? value = values[field];
                bytes[offset++] = (byte)(value != null ? 1 : 0);
                if (value == null) continue;
                int length = lengths[field];
                for (int shift = 0; shift != 32; shift += 8) bytes[offset++] = (byte)(length >> shift);
                offset += Utf8.GetBytes(value, 0, value.Length, bytes, offset);
            }
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
    }
}
