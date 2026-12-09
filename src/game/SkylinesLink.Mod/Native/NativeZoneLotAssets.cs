using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Colossal.Entities;
using Colossal.IO.AssetDatabase;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeZoneLotAssets
    {
        private const int MaximumGroup = 4096;

        internal static ZoneLotAssetsResult Capture(UpdateSystem update, WorldContextSnapshot scope, ZoneLotAssetsQuery query)
        {
            if (NativeZoneLots.SourceFailure(update, scope, out uint frame) is { } sourceFailure) return Failure(sourceFailure);
            var world = update.World;
            if (world.GetExistingSystemManaged<ZoneSystem>() is not { } zones ||
                world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs) return Failure("SOURCE_UNAVAILABLE");
            var entities = world.EntityManager;
            var blockEntity = new Entity { Index = (int)query.Block.Index, Version = (int)query.Block.Version };
            if (NativeZoneLots.BlockFailure(entities, blockEntity, out var block) is { } blockFailure) return Failure(blockFailure);
            if (!entities.HasBuffer<VacantLot>(blockEntity)) return Failure("LOT_CHANGED");
            var requested = query.Lot;
            var area = new int4((int)requested.Column, (int)(requested.Column + requested.WidthCells),
                (int)requested.Row, (int)(requested.Row + requested.DepthCells));
            var type = new ZoneType { m_Index = (ushort)requested.ZoneType };
            if (FindLot(entities.GetBuffer<VacantLot>(blockEntity, true), block, area, type, out var lot) is { } lotFailure)
                return Failure(lotFailure);

            var zoneEntity = zones.GetPrefab(type);
            if (zoneEntity.Index <= 0 || zoneEntity.Version <= 0 ||
                !NativePlacementAssets.TryGetRegistered(entities, prefabs, zoneEntity, out var registeredZone) || registeredZone is not ZonePrefab zonePrefab ||
                !entities.TryGetComponent<ZoneData>(zoneEntity, out var zone) || !zone.m_ZoneType.Equals(type) || zone.m_AreaType == AreaType.None)
                return Failure("ZONE_UNAVAILABLE");
            var size = area.yw - area.xz;
            float allowance = lot.m_Height - ZoneUtils.GetPosition(block, area.xz, area.yw).y;
            if (!(allowance is >= -1100000f and <= 1100000f)) return Failure("BLOCK_DATA_INCOMPLETE");
            bool left = (lot.m_Flags & LotFlags.CornerLeft) != 0 && (zone.m_ZoneFlags & ZoneFlags.SupportLeftCorner) != 0;
            bool right = (lot.m_Flags & LotFlags.CornerRight) != 0 && (zone.m_ZoneFlags & ZoneFlags.SupportRightCorner) != 0;

            using var group = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<BuildingData>(),
                    ComponentType.ReadOnly<SpawnableBuildingData>(), ComponentType.ReadOnly<BuildingSpawnGroupData>(),
                    ComponentType.ReadOnly<ObjectGeometryData>(), ComponentType.ReadOnly<BuildingPropertyData>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<SignatureBuildingData>(),
                    ComponentType.ReadOnly<PlaceholderBuildingData>(), ComponentType.ReadOnly<ServiceUpgradeData>() }
            });
            group.SetSharedComponentFilter(new BuildingSpawnGroupData(type));
            if (group.CalculateEntityCount() > MaximumGroup) return Failure("CATALOG_LIMIT");
            var matches = CollectCompatibleAssets(entities, group, size, allowance);

            string version = MembershipVersion(scope, blockEntity, zoneEntity, area, allowance, left, right, matches);
            if (query.Page != null && query.Page.Version != version) return Failure("CATALOG_CHANGED");
            int offset = (int)(query.Page?.Offset ?? 0);
            if (offset != 0 && offset >= matches.Count) return Failure("PAGE_OUT_OF_RANGE");
            int count = Math.Min(ZoneReadBroker.AssetPageSize, matches.Count - offset);
            var assets = new List<ZoneLotAssetsResultPageAssetsItem>(count);
            for (int i = offset; i < offset + count; i++) assets.Add(ReadAsset(entities, prefabs, matches[i]));
            var road = NativeZoneLots.RoadEdge(entities, blockEntity);
            return new ZoneLotAssetsResultPage {
                Kind = "page", Scope = new ZoneLotAssetsResultPageScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                Block = new ZoneLotAssetsResultPageBlock { Index = blockEntity.Index, Version = blockEntity.Version },
                Lot = new ZoneLotAssetsResultPageLot { Column = area.x, Row = area.z, WidthCells = size.x, DepthCells = size.y, ZoneType = type.m_Index },
                Offset = offset, Total = matches.Count, Version = version, SimulationFrame = frame,
                Next = offset + count < matches.Count ? new ZoneLotAssetsResultPageNext { Offset = offset + count, Version = version } : null,
                Zone = new ZoneLotAssetsResultPageZone { Prefab = new ZoneLotAssetsResultPageZonePrefab { Index = zoneEntity.Index, Version = zoneEntity.Version },
                    Name = NativeTextFact.Read(() => zonePrefab.name, 128).Value, Theme = Theme(zonePrefab), Category = NativeZoneTypes.Category(zone),
                    Density = entities.TryGetComponent<ZonePropertiesData>(zoneEntity, out var properties)
                        ? PropertyUtils.GetZoneDensity(zone, properties) switch { ZoneDensity.Low => "low", ZoneDensity.Medium => "medium", ZoneDensity.High => "high", _ => "unknown" }
                        : "unknown",
                    Locked = entities.HasEnabledComponent<Locked>(zoneEntity), ContentAvailable = Content(entities, prefabs, zoneEntity, zonePrefab) },
                HeightAllowanceMeters = allowance, CornerLeft = left, CornerRight = right,
                RoadInputsReady = road != Entity.Null && entities.HasBuffer<Game.Net.ResourceAvailability>(road) && entities.HasComponent<Game.Net.LandValue>(road),
                Assets = assets
            };
        }

        internal static List<Entity> CollectCompatibleAssets(EntityManager entities, EntityQuery group, int2 size, float allowance)
        {
            var entityType = entities.GetEntityTypeHandle();
            var prefabType = entities.GetComponentTypeHandle<PrefabData>(isReadOnly: true);
            var spawnType = entities.GetComponentTypeHandle<SpawnableBuildingData>(isReadOnly: true);
            var buildingType = entities.GetComponentTypeHandle<BuildingData>(isReadOnly: true);
            var geometryType = entities.GetComponentTypeHandle<ObjectGeometryData>(isReadOnly: true);
            var matches = new List<Entity>();
            using var chunks = group.ToArchetypeChunkArray(Allocator.Temp);
            foreach (var chunk in chunks)
            {
                var candidates = chunk.GetNativeArray(entityType);
                // A chunk can contain both enabled and disabled PrefabData rows.
                var enabled = chunk.GetEnabledMask(ref prefabType);
                var spawns = chunk.GetNativeArray(ref spawnType);
                var buildings = chunk.GetNativeArray(ref buildingType);
                var geometry = chunk.GetNativeArray(ref geometryType);
                for (int i = 0; i < candidates.Length; i++)
                {
                    var entity = candidates[i];
                    if (enabled[i] && entity.Index > 0 && entity.Version > 0 && spawns[i].m_Level == 1 &&
                        Fits(buildings[i].m_LotSize, geometry[i].m_Size.y, size, allowance))
                        matches.Add(entity);
                }
            }
            matches.Sort(new NativePlacementAssets.EntityOrder());
            return matches;
        }

        internal static string? FindLot(DynamicBuffer<VacantLot> source, Block block, int4 area, ZoneType type, out VacantLot lot)
        {
            lot = default;
            if (source.Length > ZoneReadBroker.MaximumLots) return "CATALOG_LIMIT";
            bool found = false;
            foreach (var candidate in source)
            {
                if (!candidate.m_Area.Equals(area) || !candidate.m_Type.Equals(type)) continue;
                if (found) return "LOT_AMBIGUOUS";
                found = true;
                lot = candidate;
            }
            return found && NativeZoneLots.ValidLotArea(block, lot) ? null : "LOT_CHANGED";
        }

        internal static bool Fits(int2 building, float height, int2 lot, float allowance) =>
            math.all(building > 0) && math.all(building <= lot) && height is >= 0 and <= 1000000f && height <= allowance;

        internal static string MembershipVersion(WorldContextSnapshot scope, Entity block, Entity zone, int4 area, float allowance,
            bool left, bool right, List<Entity> matches)
        {
            using var stream = new MemoryStream(50 + 3 * scope.InstanceId.Length + 8 * matches.Count);
            using var writer = new BinaryWriter(stream);
            writer.Write(scope.InstanceId); writer.Write(scope.Generation);
            writer.Write(block.Index); writer.Write(block.Version);
            writer.Write(zone.Index); writer.Write(zone.Version);
            writer.Write(area.x); writer.Write(area.y); writer.Write(area.z); writer.Write(area.w);
            writer.Write(allowance); writer.Write(left); writer.Write(right);
            foreach (var entity in matches) { writer.Write(entity.Index); writer.Write(entity.Version); }
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(stream.GetBuffer(), 0, (int)stream.Length)).Replace("-", "").ToLowerInvariant();
        }

        private static ZoneLotAssetsResultPageAssetsItem ReadAsset(EntityManager entities, PrefabSystem prefabs, Entity entity)
        {
            var building = entities.GetComponentData<BuildingData>(entity);
            NativePlacementAssets.TryGetRegistration(prefabs, entity, out var registered);
            var prefab = registered as BuildingPrefab;
            return new ZoneLotAssetsResultPageAssetsItem {
                Prefab = new ZoneLotAssetsResultPageAssetsItemPrefab { Index = entity.Index, Version = entity.Version },
                Name = NativeTextFact.Read(() => prefab?.name, 128).Value, Theme = prefab == null ? null : Theme(prefab),
                WidthCells = building.m_LotSize.x, DepthCells = building.m_LotSize.y,
                HeightMeters = entities.GetComponentData<ObjectGeometryData>(entity).m_Size.y,
                LeftAccess = (building.m_Flags & Game.Prefabs.BuildingFlags.LeftAccess) != 0,
                RightAccess = (building.m_Flags & Game.Prefabs.BuildingFlags.RightAccess) != 0,
                Storage = entities.HasComponent<WarehouseData>(entity), Locked = entities.HasEnabledComponent<Locked>(entity),
                ContentAvailable = prefab == null ? null : Content(entities, prefabs, entity, prefab)
            };
        }

        private static string? Theme(PrefabBase prefab) => NativeTextFact.Read(() =>
            prefab.TryGet<ThemeObject>(out var theme) ? theme.m_Theme?.name : null, 128).Value;

        private static bool? Content(EntityManager entities, PrefabSystem prefabs, Entity entity, PrefabBase prefab)
        {
            try
            {
                if (entities.TryGetComponent<ContentPrerequisiteData>(entity, out var declaration) && declaration.m_ContentPrerequisite != Entity.Null)
                {
                    if (!NativePlacementAssets.TryGetRegistered(entities, prefabs, declaration.m_ContentPrerequisite, out var registered) ||
                        registered is not ContentPrefab content) return null;
                    if (!content.IsAvailable()) return false;
                }
                else if (prefab.TryGet<ContentPrerequisite>(out _)) return null;
                if (!prefab.isSubscribedMod) return true;
                string? platformId = prefab.asset?.GetMeta().platformID;
                if (string.IsNullOrEmpty(platformId)) return null;
                return (prefab.asset?.database?.dataSource as ParadoxModsDataSource)?.ContainsActiveMod(platformId!);
            }
            catch (Exception) { return null; }
        }

        private static ZoneLotAssetsResult Failure(string reason) => new ZoneLotAssetsResultUnavailable { Kind = "unavailable", Reason = reason };
    }
}
