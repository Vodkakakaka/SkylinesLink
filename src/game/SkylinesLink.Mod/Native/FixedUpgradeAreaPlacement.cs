using System;
using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Areas;
using Game.Common;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using AreaNode = Game.Areas.Node;
using GeneratedArea = SkylinesLink.Mod.Native.AttachedAreaOutput.GeneratedArea;

namespace SkylinesLink.Mod.Native
{
    internal sealed class FixedUpgradeAreaPlacement
    {
        private readonly World world;
        private readonly Entity upgrade;
        private readonly (GeneratedArea Area, int Parent)[] members;
        private readonly int roots;
        private readonly NativeEntityBatch stage;
        private readonly Dictionary<Entity, int> index;
        private readonly bool[] registeredParts;
        private bool activationEntered;
        internal int MemberCount => members.Length;

        internal FixedUpgradeAreaPlacement(World world, Entity upgrade, GeneratedArea[] roots)
        {
            this.world = world;
            this.upgrade = upgrade;
            this.roots = roots.Length;
            var entries = new List<(GeneratedArea, int)>(roots.Length);
            foreach (var root in roots)
            {
                int parent = entries.Count;
                entries.Add((root, -1));
                if (root.Children == null) continue;
                foreach (var child in root.Children) entries.Add((child, parent));
            }
            members = entries.ToArray();
            stage = NativeEntityBatch.ForDefinitions(world, members.Length);
            index = new Dictionary<Entity, int>(members.Length);
            registeredParts = new bool[members.Length];
        }

        internal void Stage(Action guard)
        {
            guard();
            var entities = world.EntityManager;
            var archetypes = new Dictionary<Entity, EntityArchetype>();
            for (int i = 0; i < members.Length; i++)
            {
                guard();
                var (part, parent) = members[i];
                Require(CanUse(entities, part),
                    "BUILDING_UPGRADE_AREA_INPUT_UNSUPPORTED");
                var owner = OwnerAt(i);
                Require(entities.Exists(owner) && entities.HasBuffer<Game.Areas.SubArea>(owner) &&
                    entities.GetBuffer<Game.Areas.SubArea>(owner, true).Length == 0, "BUILDING_UPGRADE_AREA_OWNER_UNAVAILABLE");

                if (!archetypes.TryGetValue(part.Prefab, out var archetype))
                    archetypes.Add(part.Prefab, archetype = CreateDisabledArchetype(entities, part.Archetype));
                var entity = stage.Create(i, archetype);
                index.Add(entity, i);
                entities.SetComponentData(entity, new PrefabRef { m_Prefab = part.Prefab });
                entities.SetComponentData(entity, part.Area!.Value);
                entities.AddComponentData(entity, new Owner(owner));
                entities.AddComponentData(entity, part.Temp!.Value);
                if (part.Seed is { } seed) entities.SetComponentData(entity, seed);
                if (parent < 0)
                {
                    Require(part.Geometry?.Nodes is { Length: >= 3 }, "BUILDING_UPGRADE_AREA_GEOMETRY_UNAVAILABLE");
                    entities.GetBuffer<AreaNode>(entity).CopyFrom(part.Geometry!.Value.Nodes!);
                    if (part.ValidationTriangles is { } triangles) entities.GetBuffer<Triangle>(entity).CopyFrom(triangles);
                }
            }
            RequireCurrent();
        }

        internal static bool IsUnpricedNewArea(Temp temp) => temp.m_Original == Entity.Null &&
            temp.m_Flags == TempFlags.Create && temp.m_Cost == 0 && temp.m_Value == 0;

        internal static bool CanPrepare(World world, Entity upgrade, GeneratedArea[] areas)
        {
            var entities = world.EntityManager;
            if (world.GetExistingSystemManaged<SubAreaReferencesSystem>() is not { Enabled: true } ||
                !entities.TryGetBuffer<Game.Areas.SubArea>(upgrade, true, out var existing) || existing.Length != 0) return false;
            foreach (var area in areas)
            {
                if (!CanUse(entities, area)) return false;
                if (area.Children == null) continue;
                foreach (var child in area.Children)
                    if (!CanUse(entities, child)) return false;
            }
            return true;
        }

        private static bool CanUse(EntityManager entities, GeneratedArea part) =>
            part.Temp is { } temp && IsUnpricedNewArea(temp) && part.Area.HasValue &&
            !entities.HasComponent<StorageAreaData>(part.Prefab) && NativePlacementAssets.IsRegisteredEntity(entities, part.Prefab);

        internal void RequireCurrent()
        {
            var entities = world.EntityManager;
            for (int i = 0; i < members.Length; i++)
            {
                var entity = stage.EntityAt(i);
                Require(MatchesPart(entities, i, entity) && entities.HasComponent<Disabled>(entity) &&
                    entities.TryGetComponent<Temp>(entity, out var temp) && IsUnpricedNewArea(temp) &&
                    entities.TryGetComponent<Area>(entity, out var area) && area.Equals(members[i].Area.Area!.Value),
                    "BUILDING_UPGRADE_AREA_CHANGED");
            }
        }

        internal void AppendApply(EntityCommandBuffer commands)
        {
            RequireCurrent();
            var applied = new ComponentTypeSet(ComponentType.ReadWrite<Applied>(), ComponentType.ReadWrite<Created>(), ComponentType.ReadWrite<Updated>());
            for (int i = 0; i < members.Length; i++)
            {
                var entity = stage.EntityAt(i);
                // The reviewed ApplyAreasSystem.Create branch only plays these commands.
                commands.RemoveComponent<Temp>(entity);
                commands.AddComponent(entity, in applied);
            }
        }

        internal void CopyMembers(NativeArray<Entity> destination)
        {
            for (int i = 0; i < members.Length; i++) destination[i] = stage.EntityAt(i);
        }

        internal bool OwnsRoot(Entity entity) => index.TryGetValue(entity, out var slot) && members[slot].Parent < 0;

        internal bool AddToValidationIndex(NativeQuadTree<AreaSearchItem, QuadTreeBoundsXZ> tree)
        {
            var entities = world.EntityManager;
            RequireCurrent();
            for (int i = 0; i < members.Length; i++)
            {
                var (part, parent) = members[i];
                if (parent >= 0) continue;
                var entity = stage.EntityAt(i);
                if (!entities.TryGetComponent<AreaGeometryData>(part.Prefab, out var geometry) ||
                    !entities.TryGetBuffer<Triangle>(entity, true, out var triangles) ||
                    part.ValidationTriangles is not { Length: > 0 } checkedTriangles || checkedTriangles.Length != triangles.Length)
                    return false;
                var nodes = entities.GetBuffer<AreaNode>(entity, true);
                for (int j = 0; j < triangles.Length; j++)
                {
                    var triangle = triangles[j];
                    if (!triangle.Equals(checkedTriangles[j]) || math.any(triangle.m_Indices < 0) || math.any(triangle.m_Indices >= nodes.Length))
                        return false;
                    var bounds = AreaUtils.GetBounds(triangle, AreaUtils.GetTriangle3(nodes, triangle), geometry);
                    if (!NativePlacementSurface.ValidBounds(bounds) ||
                        !tree.TryAdd(new AreaSearchItem(entity, j), new QuadTreeBoundsXZ(bounds))) return false;
                }
            }
            return true;
        }

        internal ErrorData? ValidateAgainstRoads(ValidationSystem.EntityData data, NativeQuadTree<Entity, QuadTreeBoundsXZ> roads,
            WaterSurfaceData<SurfaceWater> water, TerrainHeightData terrain)
        {
            var entities = world.EntityManager;
            using var emptyObjects = new NativeQuadTree<Entity, QuadTreeBoundsXZ>(4f, Allocator.Temp);
            using var emptyAreas = new NativeQuadTree<AreaSearchItem, QuadTreeBoundsXZ>(4f, Allocator.Temp);
            using var errors = new NativeQueue<ErrorData>(Allocator.Temp);
            for (int i = 0; i < members.Length; i++)
            {
                if (members[i].Parent >= 0) continue;
                Entity entity = stage.EntityAt(i);
                var temp = entities.GetComponentData<Temp>(entity);
                var owner = new Owner(upgrade);
                bool counterClockwise = GeometrySystem.Area(entities.GetBuffer<AreaNode>(entity, true)) > 0f;
                foreach (var triangle in entities.GetBuffer<Triangle>(entity, true))
                {
                    Game.Areas.ValidationHelpers.ValidateTriangle(false, false, counterClockwise, entity, temp, owner, triangle,
                        data, emptyObjects, roads, emptyAreas, water, terrain, errors.AsParallelWriter());
                    if (errors.TryDequeue(out var issue)) return issue;
                }
            }
            return null;
        }

        internal void RequireApplied()
        {
            var entities = world.EntityManager;
            for (int i = 0; i < members.Length; i++)
            {
                var entity = stage.EntityAt(i);
                Require(MatchesPart(entities, i, entity) && entities.HasComponent<Disabled>(entity) &&
                    !entities.HasComponent<Temp>(entity) && entities.HasComponent<Applied>(entity) &&
                    entities.HasComponent<Created>(entity) && entities.HasComponent<Updated>(entity),
                    "BUILDING_UPGRADE_AREA_APPLY_UNCONFIRMED");
            }
        }

        internal void BeginActivation() => activationEntered = true;
        internal void ConfirmPublished(Action guard) => stage.ConfirmWorldTransfer(guard);

        internal bool IsRegistered(EntityManager entities)
        {
            Array.Clear(registeredParts, 0, registeredParts.Length);
            if (!MatchesRegistration(upgrade, -1, roots)) return false;
            for (int i = 0; i < members.Length; i++)
            {
                var entity = stage.EntityAt(i);
                if (!MatchesPart(entities, i, entity) || entities.HasComponent<Disabled>(entity) ||
                    entities.HasComponent<Temp>(entity) || !registeredParts[i] ||
                    !entities.TryGetBuffer<Triangle>(entity, true, out var triangles) || triangles.Length == 0 ||
                    members[i].Parent >= 0 && !MatchesNodes(entities, entity, members[members[i].Parent].Area.Geometry!.Value.Nodes!) ||
                    members[i].Area.Children is { Count: > 0 } children && !MatchesRegistration(entity, i, children.Count))
                    return false;
            }
            return true;

            bool MatchesRegistration(Entity owner, int parent, int expected)
            {
                if (!entities.TryGetBuffer<Game.Areas.SubArea>(owner, true, out var registered) || registered.Length != expected)
                    return false;
                foreach (var row in registered)
                {
                    if (!index.TryGetValue(row.m_Area, out int slot) || members[slot].Parent != parent || registeredParts[slot])
                        return false;
                    registeredParts[slot] = true;
                }
                return true;
            }
        }

        internal bool Release()
        {
            if (stage.ResourcesReleased) return true;
            if (!world.IsCreated) return false;
            var entities = world.EntityManager;
            if (activationEntered)
            {
                for (int i = 0; i < members.Length; i++)
                {
                    var entity = stage.EntityAt(i);
                    if (entities.Exists(entity) && !entities.HasComponent<Disabled>(entity)) return false;
                }
            }
            stage.ReleaseBySlot(slot => {
                var entity = stage.EntityAt(slot);
                Require(!entities.Exists(entity) || entities.HasComponent<Disabled>(entity) &&
                    !entities.HasBuffer<LinkedEntityGroup>(entity), "BUILDING_UPGRADE_AREA_RELEASE_UNCONFIRMED");
            });
            return stage.ResourcesReleased;
        }

        private bool MatchesPart(EntityManager entities, int index, Entity entity)
        {
            var part = members[index].Area;
            if (!entities.Exists(entity) || entities.HasComponent<Deleted>(entity) ||
                !entities.TryGetComponent<Owner>(entity, out var owner) || owner.m_Owner != OwnerAt(index) ||
                !entities.TryGetComponent<PrefabRef>(entity, out var prefab) || prefab.m_Prefab != part.Prefab ||
                !entities.TryGetComponent<Area>(entity, out var area) ||
                (area.m_Flags & (AreaFlags.Complete | AreaFlags.Slave)) != part.Area!.Value.m_Flags ||
                part.Seed is { } expectedSeed &&
                    (!entities.TryGetComponent<PseudoRandomSeed>(entity, out var seed) || seed.m_Seed != expectedSeed.m_Seed))
                return false;
            return part.Geometry?.Nodes is not { } expected || MatchesNodes(entities, entity, expected);
        }

        private static bool MatchesNodes(EntityManager entities, Entity entity, AreaNode[] expected)
        {
            if (!entities.TryGetBuffer<AreaNode>(entity, true, out var actual) || actual.Length != expected.Length) return false;
            for (int i = 0; i < actual.Length; i++)
                if (!actual[i].m_Position.Equals(expected[i].m_Position) || !actual[i].m_Elevation.Equals(expected[i].m_Elevation)) return false;
            return true;
        }

        private Entity OwnerAt(int slot) => members[slot].Parent < 0 ? upgrade : stage.EntityAt(members[slot].Parent);

        private static EntityArchetype CreateDisabledArchetype(EntityManager entities, EntityArchetype source)
        {
            using var native = source.GetComponentTypes(Allocator.Temp);
            var types = new ComponentType[native.Length + 1];
            for (int i = 0; i < native.Length; i++)
            {
                var type = native[i].TypeIndex;
                Require(!type.IsManagedType && !type.IsCleanupComponent && !type.IsCleanupBufferComponent &&
                    !type.IsCleanupSharedComponent && type != TypeManager.GetTypeIndex<Disabled>() &&
                    type != TypeManager.GetTypeIndex<Temp>() && type != TypeManager.GetTypeIndex<Owner>() &&
                    type != TypeManager.GetTypeIndex<LinkedEntityGroup>(), "BUILDING_UPGRADE_AREA_ARCHETYPE_UNSUPPORTED");
                types[i] = native[i];
            }
            types[native.Length] = ComponentType.ReadWrite<Disabled>();
            return NativeEntityArchetypes.Create(entities, types);
        }

        private static void Require(bool allowed, string reason)
        {
            if (!allowed) throw new InvalidOperationException(reason);
        }
    }
}
