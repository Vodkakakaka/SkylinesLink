using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Entities;
using Game;
using Game.City;
using Game.Prefabs;
using Game.Simulation;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeDevelopmentNodes
    {
        private const int MaximumRegistryEntries = 4096, MaximumAlternatives = 16;
        private static readonly FieldInfo? Registry = typeof(DevTreeUISystem).GetField("m_DevTreeNodeQuery",
            BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        private static readonly Func<Entity, ComponentLookup<Locked>, bool>? CheckService =
            Bind<Func<Entity, ComponentLookup<Locked>, bool>>("CheckService", typeof(Entity));
        private static readonly Func<DynamicBuffer<DevTreeNodeRequirement>, ComponentLookup<Locked>, bool>? CheckRequirements =
            Bind<Func<DynamicBuffer<DevTreeNodeRequirement>, ComponentLookup<Locked>, bool>>("CheckRequirements", typeof(DynamicBuffer<DevTreeNodeRequirement>));

        internal static DevelopmentNodeCapture? Capture(UpdateSystem update, WorldContextSnapshot scope, DevelopmentNodeQuery request)
        {
            if (NativeMenuBindings.ReadyManager(scope) == null || update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update)) return null;
            var ui = world.GetExistingSystemManaged<DevTreeUISystem>();
            var tree = world.GetExistingSystemManaged<DevTreeSystem>();
            var city = world.GetExistingSystemManaged<CitySystem>();
            var prefabs = world.GetExistingSystemManaged<PrefabSystem>();
            if (ui == null || tree == null || city == null || prefabs == null || Registry?.GetValue(ui) is not EntityQuery registry ||
                registry.CalculateEntityCount() > MaximumRegistryEntries) return null;

            var entities = world.EntityManager;
            if (!entities.Exists(city.City)) return null;
            int? points = ReadPoints(entities, city.City, tree);
            entities.CompleteDependencyBeforeRO<Locked>();
            var locked = tree.GetComponentLookup<Locked>(true);
            using var registryEntities = registry.ToEntityArray(Allocator.Temp);
            registryEntities.Sort(new IndexOrder());
            int offset = 0;
            long after = request.AfterEntityIndex ?? -1;
            while (offset < registryEntities.Length && registryEntities[offset].Index <= after) offset++;
            int count = Math.Min((int)request.Limit, registryEntities.Length - offset);
            var rows = new List<DevelopmentNodePagePageEntriesItem>(count);
            for (int i = 0; i < count; i++) rows.Add(CaptureNode(registryEntities[offset + i], entities, prefabs, locked, points));
            long? next = offset + count < registryEntities.Length ? rows[rows.Count - 1].EntityIndex : (long?)null;
            return new DevelopmentNodeCapture(scope, request.AfterEntityIndex, points, rows, next);
        }

        internal static int? ReadPoints(EntityManager entities, Entity city, DevTreeSystem tree)
        {
            if (!entities.HasComponent<DevTreePoints>(city)) return null;
            entities.CompleteDependencyBeforeRO<DevTreePoints>();
            return tree.points;
        }

        internal static DevelopmentNodePagePageEntriesItem CaptureNode(Entity node, EntityManager entities, PrefabSystem prefabs,
            ComponentLookup<Locked> locked, int? points)
        {
            var data = entities.GetComponentData<DevTreeNodeData>(node);
            bool named = prefabs.TryGetPrefab<DevTreeNodePrefab>(node, out var prefab) && prefab != null;
            bool hasRequirements = entities.HasBuffer<DevTreeNodeRequirement>(node);
            var requirements = hasRequirements ? entities.GetBuffer<DevTreeNodeRequirement>(node, true) : default;
            var alternatives = new List<DevelopmentNodePagePageEntriesItemPrerequisiteAlternativesItem>();
            int alternativeCount = 0;
            bool validRequirements = true;
            if (hasRequirements && requirements.Length <= MaximumRegistryEntries)
            {
                for (int i = 0; i < requirements.Length; i++)
                {
                    Entity prerequisite = requirements[i].m_Node;
                    if (prerequisite == Entity.Null) continue;
                    if (!entities.Exists(prerequisite)) validRequirements = false;
                    if (++alternativeCount <= MaximumAlternatives)
                        alternatives.Add(new DevelopmentNodePagePageEntriesItemPrerequisiteAlternativesItem {
                            EntityIndex = prerequisite.Index, EntityVersion = prerequisite.Version
                        });
                }
            }
            else if (hasRequirements) validRequirements = false;

            bool hasService = data.m_Service != Entity.Null;
            string availability;
            if (!locked.HasEnabledComponent(node)) availability = "unlocked";
            else if (!named || !validRequirements || hasService && !entities.Exists(data.m_Service) ||
                CheckService == null || CheckRequirements == null || !points.HasValue) availability = "sourceUnavailable";
            else if (data.m_Cost < 0) availability = "unsupportedCost";
            else if (!CheckService(data.m_Service, locked)) availability = "serviceLocked";
            else if (hasRequirements && !CheckRequirements(requirements, locked)) availability = "prerequisitesLocked";
            else availability = data.m_Cost <= points.Value ? "eligible" : "insufficientPoints";

            string? name = named ? prefab!.name : null;
            return new DevelopmentNodePagePageEntriesItem {
                EntityIndex = node.Index, EntityVersion = node.Version, PointCost = data.m_Cost, Availability = availability,
                PrefabName = name is { Length: > 0 and <= 128 } ? name : null,
                Service = hasService ? new DevelopmentNodePagePageEntriesItemService { EntityIndex = data.m_Service.Index, EntityVersion = data.m_Service.Version } : null,
                PrerequisiteAlternatives = validRequirements && alternativeCount <= MaximumAlternatives ? alternatives : null
            };
        }

        private static T? Bind<T>(string name, Type argument) where T : Delegate
        {
            var method = typeof(DevTreeSystem).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly,
                null, new[] { argument, typeof(ComponentLookup<Locked>) }, null);
            return method?.ReturnType == typeof(bool) ? (T?)Delegate.CreateDelegate(typeof(T), method, false) : null;
        }

        private readonly struct IndexOrder : IComparer<Entity>
        {
            public int Compare(Entity left, Entity right) => left.Index.CompareTo(right.Index);
        }
    }
}
