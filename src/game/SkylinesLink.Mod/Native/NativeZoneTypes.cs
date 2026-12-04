using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game;
using Game.Common;
using Game.Prefabs;
using Game.Zones;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeZoneTypes
    {
        private const int MaximumCandidates = 4096;

        internal static string? CheckPaintTarget(World world, ZonePaintSelection selection)
        {
            if (selection.TargetId is not { } id) return null;
            var entities = world.EntityManager;
            var type = new ZoneType { m_Index = (ushort)id };
            var expected = new Entity { Index = selection.TargetPrefabIndex, Version = selection.TargetPrefabVersion };
            if (world.GetExistingSystemManaged<ZoneSystem>() is not { } zoneTypes ||
                world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs || zoneTypes.GetPrefab(type) != expected ||
                !NativePlacementAssets.TryGetRegistered(entities, prefabs, expected, out var registered) ||
                registered is not ZonePrefab { m_AreaType: not AreaType.None } || !entities.HasComponent<UIObjectData>(expected) ||
                !entities.TryGetComponent<ZoneData>(expected, out var zone) || !zone.m_ZoneType.Equals(type))
                return "TARGET_UNAVAILABLE";
            return entities.HasEnabledComponent<Locked>(expected) ? "TARGET_LOCKED" : null;
        }

        internal static ZoneTypesResult Capture(UpdateSystem update, WorldContextSnapshot scope, ZoneTypesQuery query)
        {
            var world = update.World;
            if (NativeMenuBindings.ReadyManager(scope) == null || world is not { IsCreated: true } ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update) ||
                world.GetExistingSystemManaged<ZoneSystem>() is not { } zoneTypes ||
                world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs)
                return new ZoneTypesResultUnavailable { Kind = "unavailable", Reason = "SOURCE_UNAVAILABLE" };

            var entities = world.EntityManager;
            using var zones = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<ZoneData>(), ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<UIObjectData>() },
                None = new[] { ComponentType.ReadOnly<Deleted>() }
            });
            if (zones.CalculateEntityCount() > MaximumCandidates)
                return new ZoneTypesResultUnavailable { Kind = "unavailable", Reason = "CATALOG_LIMIT" };

            using var candidates = zones.ToEntityArray(Allocator.Temp);
            var matches = new List<(ushort Id, Entity Entity, ZoneData Data, ZonePrefab Prefab)>(candidates.Length);
            bool complete = true;
            long after = query.AfterId ?? 0;
            foreach (var entity in candidates)
            {
                var zone = entities.GetComponentData<ZoneData>(entity);
                if (!NativePlacementAssets.TryGetRegistered(entities, prefabs, entity, out var registered) || registered is not ZonePrefab prefab)
                { complete = false; continue; }
                if (prefab.m_AreaType == AreaType.None) continue;
                ushort id = zone.m_ZoneType.m_Index;
                if (id == 0 || zoneTypes.GetPrefab(zone.m_ZoneType) != entity)
                { complete = false; continue; }
                if (id > after) matches.Add((id, entity, zone, prefab));
            }

            matches.Sort((left, right) => left.Id.CompareTo(right.Id));
            int count = Math.Min(matches.Count, ZoneReadBroker.TypePageSize);
            var entries = new List<ZoneTypesResultTypesEntriesItem>(count);
            for (int i = 0; i < count; i++)
            {
                var (id, entity, zone, prefab) = matches[i];
                entries.Add(new ZoneTypesResultTypesEntriesItem {
                    Id = id,
                    Prefab = new ZoneTypesResultTypesEntriesItemPrefab { Index = entity.Index, Version = entity.Version },
                    Name = NativeTextFact.Read(() => prefab.name, 128).Value,
                    Category = Category(zone),
                    Locked = entities.HasEnabledComponent<Locked>(entity)
                });
            }
            return new ZoneTypesResultTypes {
                Kind = "types", Scope = new ZoneTypesResultTypesScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                AfterId = query.AfterId, NextAfterId = count < matches.Count ? entries[count - 1].Id : (long?)null,
                Complete = complete, Entries = entries
            };
        }

        internal static string Category(ZoneData zone) => zone.IsOffice() ? "office" : zone.m_AreaType switch {
            AreaType.Residential => "residential", AreaType.Commercial => "commercial",
            AreaType.Industrial => "industrial", _ => "other"
        };
    }
}
