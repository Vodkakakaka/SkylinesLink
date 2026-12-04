using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Buildings;
using Game.Common;
using Game.Objects;
using Game.Prefabs;
using Game.Tools;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using Entry = SkylinesLink.Contracts.BuildingUpgradesResultUpgradesEntriesItem;
using FixedPose = SkylinesLink.Contracts.BuildingUpgradePreflightResultUpgradePreflightFixedPose;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeBuildingUpgrades
    {
        internal const int InstalledLimit = 128;

        internal static bool MatchesParent(EntityManager entities, Entity parent, OwnerDefinition definition) =>
            NativeEntityRead.Published(entities, parent) && entities.HasComponent<Building>(parent) &&
            entities.TryGetComponent<PrefabRef>(parent, out var prefab) && prefab.m_Prefab == definition.m_Prefab &&
            entities.TryGetComponent<Transform>(parent, out var transform) &&
            transform.m_Position.Equals(definition.m_Position) && transform.m_Rotation.Equals(definition.m_Rotation);

        internal static BuildingUpgradesResult Capture(World world, Entity building, EntityReadQuery query, uint frame)
        {
            var entities = world.EntityManager;
            if (ReadParentAsset(entities, building, out var parentAsset) is { } failure) return Unavailable(failure);
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs) return Unavailable("SOURCE_UNAVAILABLE");

            var catalogue = new Catalogue(entities, parentAsset);
            if (catalogue.Count > int.MaxValue) return Unavailable("SOURCE_UNAVAILABLE");
            int total = (int)catalogue.Count;
            int offset = query.PageOffset;
            if (offset > total) return Unavailable("OFFSET_OUT_OF_RANGE");

            int count = Math.Min(EntityReadBroker.WindowSize, total - offset);
            int end = offset + count;
            var entries = new List<Entry>(count);
            var installed = ReadInstalled(entities, building, out string coverage);
            for (int i = offset; i < end; i++)
            {
                // Keep the native menu's UI registration gate and page over the
                // underlying slots. There is no sort or global catalogue scan.
                Entity asset = catalogue.At(i, out bool upgrade);
                if (!IsMenuAsset(entities, asset)) continue;
                var extension = ReadExtension(entities, asset);
                var service = ReadService(entities, asset);
                var row = new Entry
                {
                    Slot = i, Source = upgrade ? "upgrade" : "module",
                    Ref = new() { Index = asset.Index, Version = asset.Version },
                    Locked = entities.HasEnabledComponent<Locked>(asset),
                    ExternalLot = extension?.m_External,
                    MaxPerBuilding = upgrade && ForbidMultiple(extension, service) ? 1 : null,
                    ObservedInstalled = upgrade && installed != null ? (installed.TryGetValue(asset, out int amount) ? amount : 0) : null,
                    BaseUpgradeCost = service?.m_UpgradeCost
                };
                if (NativePlacementAssets.TryGetRegistration(prefabs, asset, out var prefab))
                {
                    row.Name = NativeTextFact.Read(() => prefab!.name, 128).Value;
                    row.NativeId = NativePlacementAssets.ReadNativeId(prefabs, prefab!);
                }
                entries.Add(row);
            }
            return new BuildingUpgradesResultUpgrades
            {
                Kind = "upgrades", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Building = new() { Index = building.Index, Version = building.Version }, SimulationFrame = frame,
                Offset = offset, TotalSlots = total, NextOffset = end < total ? end : null,
                InstalledCoverage = coverage, Entries = entries
            };
        }

        internal static BuildingUpgradePreflightResult Preflight(World world, Entity building, EntityReadQuery query, uint frame)
        {
            if (query.RelatedEntity is not { } expected) return PreflightUnavailable("UPGRADE_CHANGED");
            var upgrade = new Entity { Index = expected.Index, Version = expected.Version };
            if (Select(world, building, upgrade, query.PageOffset, query.NativeAssetId!, out var candidate) is { } failure)
                return PreflightUnavailable(failure);
            var point = candidate.Point;
            return new BuildingUpgradePreflightResultUpgradePreflight {
                Kind = "upgradePreflight", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Building = new() { Index = building.Index, Version = building.Version },
                Upgrade = new() { Index = upgrade.Index, Version = upgrade.Version, NativeId = query.NativeAssetId! },
                Slot = query.PageOffset, SimulationFrame = frame, Mode = candidate.Mode, Locked = candidate.Locked,
                LocalLimit = candidate.LocalLimit, CityLimit = candidate.CityLimit,
                FixedPose = point.HasValue ? ProjectFixedPose(point.Value) : null
            };
        }

        internal static string? Select(World world, Entity building, Entity upgradeAsset, int slot, string expectedId, out Selection selection)
        {
            selection = default;
            var entities = world.EntityManager;
            if (!NativeEntityRead.Published(entities, building)) return "ENTITY_UNAVAILABLE";
            if (ReadParentAsset(entities, building, out var parentAsset) is { } reason) return reason;
            if (entities.TryGetComponent<Attached>(building, out var attached) && attached.m_Parent != building)
                return "PARENT_BUILDING_REQUIRED";
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs) return "SOURCE_UNAVAILABLE";

            var catalogue = new Catalogue(entities, parentAsset);
            if (slot < 0 || slot >= catalogue.Count) return "UPGRADE_CHANGED";
            Entity asset = catalogue.At(slot, out bool upgrade);
            if (asset != upgradeAsset) return "UPGRADE_CHANGED";
            if (!IsMenuAsset(entities, asset) || !NativePlacementAssets.TryGetRegistration(prefabs, asset, out var prefab) || prefab == null)
                return "UPGRADE_UNAVAILABLE";
            string? id = NativePlacementAssets.ReadNativeId(prefabs, prefab);
            if (id == null) return "UPGRADE_UNAVAILABLE";
            if (id != expectedId) return "UPGRADE_CHANGED";

            var extension = ReadExtension(entities, asset);
            var service = ReadService(entities, asset);
            bool hasPlacement = entities.TryGetComponent<PlaceableObjectData>(asset, out var placement);
            string mode = !upgrade ? "module" : prefab is ObjectPrefab && prefab.Has<Game.Prefabs.ServiceUpgrade>() && service.HasValue
                ? hasPlacement ? "positioned" : "fixed" : "unknown";
            string localLimit = upgrade ? ReadLocalLimit(entities, building, asset, ForbidMultiple(extension, service)) : "unknown";
            string cityLimit = !upgrade ? "unknown" : !hasPlacement ? "notRestricted" :
                NativeBuildingPlacement.ReadUniqueness(world, asset, placement) switch {
                    "repeatable" => "notRestricted", "notPlaced" => "available", "alreadyPlaced" => "reached", _ => "unknown"
                };
            Transform parentTransform = default;
            ControlPoint? point = mode == "fixed" && entities.HasBuffer<InstalledUpgrade>(building) &&
                entities.TryGetComponent(building, out parentTransform) ? FixedPoint(parentTransform, extension) : null;
            selection = new Selection(parentAsset, mode, entities.HasEnabledComponent<Locked>(asset), localLimit, cityLimit, parentTransform, point);
            return null;
        }

        internal readonly struct Selection
        {
            internal readonly Entity ParentAsset;
            internal readonly string Mode, LocalLimit, CityLimit;
            internal readonly bool Locked;
            internal readonly Transform ParentTransform;
            internal readonly ControlPoint? Point;

            internal Selection(Entity parentAsset, string mode, bool locked, string localLimit, string cityLimit,
                Transform parentTransform, ControlPoint? point)
            {
                ParentAsset = parentAsset; Mode = mode; Locked = locked; LocalLimit = localLimit; CityLimit = cityLimit;
                ParentTransform = parentTransform; Point = point;
            }
        }

        private static ControlPoint? FixedPoint(Transform transform, BuildingExtensionData? extension)
        {
            float4 rotation = transform.m_Rotation.value;
            if (!math.all(math.isfinite(rotation)) || math.any(math.abs(rotation) > 1f) ||
                math.abs(math.lengthsq(rotation) - 1f) > 0.0001f || !math.all(math.isfinite(transform.m_Position)) ||
                math.any(math.abs(transform.m_Position) > 1000000f)) return null;
            // UpgradeToolSystem uses the actual parent pose and transforms the fixed extension offset.
            float3 position = extension.HasValue ? ObjectUtils.LocalToWorld(transform, extension.Value.m_Position) : transform.m_Position;
            if (!math.all(math.isfinite(position)) || math.any(math.abs(position) > 1000000f)) return null;
            return new ControlPoint { m_Position = position, m_Rotation = transform.m_Rotation };
        }

        private static FixedPose ProjectFixedPose(ControlPoint point)
        {
            var position = point.m_Position;
            var rotation = point.m_Rotation.value;
            return new FixedPose { Position = new() { position.x, position.y, position.z },
                Rotation = new() { rotation.x, rotation.y, rotation.z, rotation.w } };
        }

        private static string ReadLocalLimit(EntityManager entities, Entity building, Entity asset, bool forbidMultiple)
        {
            if (!forbidMultiple) return "notRestricted";
            if (!entities.TryGetBuffer<InstalledUpgrade>(building, true, out var installed)) return "unknown";
            int count = Math.Min(installed.Length, InstalledLimit);
            bool complete = count == installed.Length;
            var seen = new HashSet<Entity>();
            for (int i = 0; i < count; i++)
            {
                var member = installed[i].m_Upgrade;
                if (!seen.Add(member) || !TryReadInstalledAsset(entities, building, member, out var current)) complete = false;
                else if (current == asset) return "reached";
            }
            return complete ? "available" : "unknown";
        }

        private static string? ReadParentAsset(EntityManager entities, Entity building, out Entity asset)
        {
            asset = Entity.Null;
            if (!entities.HasComponent<Building>(building)) return "NOT_BUILDING";
            if (entities.HasComponent<Destroyed>(building)) return "ENTITY_UNAVAILABLE";
            if (!entities.TryGetComponent<PrefabRef>(building, out var reference) ||
                !NativePlacementAssets.IsRegisteredEntity(entities, reference.m_Prefab)) return "PREFAB_UNAVAILABLE";
            asset = reference.m_Prefab;
            return null;
        }

        private static bool IsMenuAsset(EntityManager entities, Entity asset) => asset.Index > 0 && asset.Version > 0 &&
            NativePlacementAssets.IsRegisteredEntity(entities, asset) && entities.HasComponent<UIObjectData>(asset);

        private static BuildingExtensionData? ReadExtension(EntityManager entities, Entity asset) =>
            entities.TryGetComponent<BuildingExtensionData>(asset, out var extension) ? extension : null;

        private static ServiceUpgradeData? ReadService(EntityManager entities, Entity asset) =>
            entities.TryGetComponent<ServiceUpgradeData>(asset, out var service) ? service : null;

        private static bool ForbidMultiple(BuildingExtensionData? extension, ServiceUpgradeData? service) =>
            extension.HasValue || service?.m_ForbidMultiple == true;

        private readonly struct Catalogue
        {
            private readonly DynamicBuffer<BuildingUpgradeElement> upgrades;
            private readonly DynamicBuffer<BuildingModule> modules;
            private readonly int upgradeCount;
            internal long Count { get; }

            internal Catalogue(EntityManager entities, Entity asset)
            {
                upgradeCount = entities.TryGetBuffer<BuildingUpgradeElement>(asset, true, out upgrades) ? upgrades.Length : 0;
                Count = (long)upgradeCount + (entities.TryGetBuffer<BuildingModule>(asset, true, out modules) ? modules.Length : 0);
            }

            internal Entity At(int slot, out bool upgrade)
            {
                upgrade = slot < upgradeCount;
                return upgrade ? upgrades[slot].m_Upgrade : modules[slot - upgradeCount].m_Module;
            }
        }

        private static Dictionary<Entity, int>? ReadInstalled(EntityManager entities, Entity building, out string coverage)
        {
            if (!entities.TryGetBuffer<InstalledUpgrade>(building, true, out var buffer))
            { coverage = "missing"; return null; }
            int count = Math.Min(buffer.Length, InstalledLimit);
            coverage = count == buffer.Length ? "complete" : "partial";
            var counts = new Dictionary<Entity, int>();
            var seen = new HashSet<Entity>();
            for (int i = 0; i < count; i++)
            {
                Entity entity = buffer[i].m_Upgrade;
                if (!seen.Add(entity) || !TryReadInstalledAsset(entities, building, entity, out var asset))
                { coverage = "partial"; continue; }
                counts.TryGetValue(asset, out int previous);
                counts[asset] = previous + 1;
            }
            return counts;
        }

        internal static bool TryReadInstalledAsset(EntityManager entities, Entity building, Entity entity, out Entity asset)
        {
            asset = Entity.Null;
            if (!NativeEntityRead.Published(entities, entity) || !entities.HasComponent<Game.Buildings.ServiceUpgrade>(entity) ||
                !entities.TryGetComponent<Owner>(entity, out var owner) || owner.m_Owner != building ||
                !entities.TryGetComponent<PrefabRef>(entity, out var reference))
                return false;
            asset = reference.m_Prefab;
            return NativePlacementAssets.IsRegisteredEntity(entities, asset);
        }

        internal static bool IsRegisteredUpgrade(EntityManager entities, Entity building, Entity upgrade, Entity expectedAsset,
            Transform expectedPlacement)
        {
            if (!NativeEntityRead.Published(entities, building) || entities.HasComponent<Disabled>(building) ||
                !TryReadInstalledAsset(entities, building, upgrade, out var asset) || asset != expectedAsset ||
                !entities.TryGetComponent<Transform>(upgrade, out var placement) || !placement.Equals(expectedPlacement) ||
                entities.HasComponent<Disabled>(upgrade) || !entities.TryGetBuffer<InstalledUpgrade>(building, true, out var installed) ||
                installed.Length > InstalledLimit + 1) return false;
            uint optionMask = entities.TryGetComponent<Building>(upgrade, out var child) ? child.m_OptionMask :
                entities.TryGetComponent<Extension>(upgrade, out var extension) && (extension.m_Flags & ExtensionFlags.Disabled) != 0 ? 2u : 0u;
            bool matched = false;
            for (int i = 0; i < installed.Length; i++)
            {
                if (installed[i].m_Upgrade != upgrade) continue;
                if (matched || installed[i].m_OptionMask != optionMask) return false;
                matched = true;
            }
            return matched;
        }

        internal static BuildingUpgradesResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
        internal static BuildingUpgradePreflightResultUnavailable PreflightUnavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
