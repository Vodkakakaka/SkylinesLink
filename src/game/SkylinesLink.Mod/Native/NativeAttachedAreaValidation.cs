using System;
using System.Collections.Generic;
using System.Reflection;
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
using Unity.Jobs;
using Unity.Mathematics;
using AreaNode = Game.Areas.Node;
using Validation = Game.Areas.ValidationHelpers;
using static SkylinesLink.Mod.Native.NativeValidationScan;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeAttachedAreaValidation
    {
        private const int IssueLimit = 16;
        private static readonly Lazy<MethodBase[]?> sites = new(() => PatchSites(typeof(Validation),
            typeof(AreaUtils).GetMethod(nameof(AreaUtils.GetBounds), new[] { typeof(Triangle), typeof(Triangle3), typeof(AreaGeometryData) }),
            typeof(AreaUtils).GetMethod(nameof(AreaUtils.GetTriangle3), new[] { typeof(DynamicBuffer<AreaNode>), typeof(Triangle) })));
        private readonly EntityManager entities;
        private readonly ValidationSystem.EntityData data;
        private readonly NativeQuadTree<Entity, QuadTreeBoundsXZ> objects, networks;
        private readonly NativeQuadTree<AreaSearchItem, QuadTreeBoundsXZ> areas;
        private readonly TerrainHeightData terrain;
        private readonly WaterSurfaceData<SurfaceWater> water;
        private int remainingNodes = 256;

        internal NativeAttachedAreaValidation(ScopedAreaGenerator carrier, NativeAreaHeights heights)
        {
            var world = carrier.World;
            if (sites.Value is not { } patchSites || !DefinitionProducerPatchProbe.ObserveMethods(
                patchSites, true, "ATTACHED_AREA_VALIDATION", allowMissingHarmony: true).Qualified ||
                world.GetExistingSystemManaged<ToolSystem>()?.actionMode != Game.GameMode.Game ||
                world.GetExistingSystemManaged<Game.Objects.SearchSystem>() is not { } objectSource ||
                world.GetExistingSystemManaged<Game.Net.SearchSystem>() is not { } networkSource ||
                world.GetExistingSystemManaged<Game.Areas.SearchSystem>() is not { } areaSource)
                throw Reject("AREA_VALIDATION_SOURCE_UNAVAILABLE");
            entities = world.EntityManager;
            using (var active = entities.CreateEntityQuery(ComponentType.ReadOnly<Temp>()))
                if (!active.IsEmptyIgnoreFilter) throw Reject("AREA_VALIDATION_SOURCE_BUSY");

            objects = objectSource.GetStaticSearchTree(true, out var objectWriter);
            networks = networkSource.GetNetSearchTree(true, out var networkWriter);
            areas = areaSource.GetSearchTree(true, out var areaWriter);
            if (!objects.IsCreated || !networks.IsCreated || !areas.IsCreated ||
                !objectWriter.IsCompleted || !networkWriter.IsCompleted || !areaWriter.IsCompleted)
                throw Reject("AREA_VALIDATION_INDEX_UNAVAILABLE");
            objectWriter.Complete(); networkWriter.Complete(); areaWriter.Complete();
            terrain = heights.Terrain;
            water = heights.ReadWater();
            data = new ValidationSystem.EntityData(carrier);
            carrier.CompleteValidationReads();
        }

        internal int AreasChecked { get; private set; }
        internal int TrianglesChecked { get; private set; }
        internal List<Issue> Issues { get; } = new();

        internal readonly struct Issue
        {
            internal readonly int Area;
            internal readonly ErrorType Code;
            internal readonly string Severity, Role;
            internal readonly float3? Position;
            internal readonly Entity ExistingEntity;

            internal Issue(int area, ErrorType code, string severity, string role, float3? position, Entity existingEntity)
            { Area = area; Code = code; Severity = severity; Role = role; Position = position; ExistingEntity = existingEntity; }
        }

        internal void Read(int ordinal, Entity slot, BuildingRootValidation.AttachmentOwner areaOwner,
            AttachedAreaOutput.GeneratedArea root,
            DynamicBuffer<AreaNode> nodes, DynamicBuffer<Triangle> triangles, bool counterClockwise, Action guard)
        {
            remainingNodes -= nodes.Length;
            if (remainingNodes < 0) throw Reject("AREA_VALIDATION_WORK_LIMIT");
            var area = root.Area!.Value;
            if (area.m_Flags != AreaFlags.Complete || nodes.Length < 3 ||
                !NativePlacementAssets.IsRegisteredEntity(entities, root.Prefab) ||
                !entities.TryGetComponent<AreaGeometryData>(root.Prefab, out var geometry) ||
                entities.HasComponent<StorageAreaData>(root.Prefab))
                throw Reject("AREA_VALIDATION_AREA_UNSUPPORTED");

            // FindOwnersSystem resolves the direct owner before area validation.
            var owner = new Owner { m_Owner = areaOwner.Direct };
            var prefab = new PrefabRef { m_Prefab = root.Prefab };
            var temp = root.Temp!.Value;
            if (counterClockwise) area.m_Flags |= AreaFlags.CounterClockwise;
            if (triangles.Length == 0) area.m_Flags |= AreaFlags.NoTriangles;
            else RequireBoundedIndexes(geometry, nodes, triangles);
            guard();
            entities.SetComponentData(slot, area);
            entities.SetComponentData(slot, owner);
            entities.SetComponentData(slot, prefab);
            entities.SetComponentData(slot, temp);

            using var errors = new NativeQueue<ErrorData>(Allocator.Temp);
            var writer = errors.AsParallelWriter();
            Validation.ValidateArea(false, slot, temp, owner, area, default, default, nodes, prefab, data,
                objects, networks, areas, water, terrain, writer);
            for (int i = 0; i < triangles.Length; i++)
            {
                if (errors.Count + Issues.Count > IssueLimit) throw Reject("AREA_VALIDATION_ISSUE_LIMIT");
                Validation.ValidateTriangle(false, false, counterClockwise, slot, temp, owner, triangles[i], data,
                    objects, networks, areas, water, terrain, writer);
            }
            guard();
            if (errors.Count + Issues.Count > IssueLimit) throw Reject("AREA_VALIDATION_ISSUE_LIMIT");
            while (errors.TryDequeue(out var error)) Issues.Add(Project(ordinal, slot, areaOwner, error));
            AreasChecked++;
            TrianglesChecked += triangles.Length;
        }

        private void RequireBoundedIndexes(AreaGeometryData geometry, DynamicBuffer<AreaNode> nodes, DynamicBuffer<Triangle> triangles)
        {
            var bounds = new Bounds3(new float3(float.PositiveInfinity), new float3(float.NegativeInfinity));
            foreach (var triangle in triangles)
            {
                if (math.any(triangle.m_Indices < 0) || math.any(triangle.m_Indices >= nodes.Length))
                    throw Reject("AREA_VALIDATION_TRIANGLE_INVALID");
                var box = AreaUtils.GetBounds(triangle, AreaUtils.GetTriangle3(nodes, triangle), geometry);
                bounds.min = math.min(bounds.min, box.min);
                bounds.max = math.max(bounds.max, box.max);
            }
            if (!NativePlacementSurface.ValidBounds(bounds)) throw Reject("AREA_VALIDATION_BOUNDS_INVALID");
            try
            {
                Scan(objects, bounds, (entity, _) => RequireOwnerPath(entities, entity));
                Scan(networks, bounds, (entity, _) => RequireOwnerPath(entities, entity));
                Scan(areas, bounds, (item, _) => {
                    RequireOwnerPath(entities, item.m_Area);
                    if (!entities.TryGetBuffer<Triangle>(item.m_Area, true, out var indexed) || (uint)item.m_Triangle >= (uint)indexed.Length)
                        throw new Unsupported();
                });
            }
            catch (TooMuchWork) { throw Reject("AREA_VALIDATION_WORK_LIMIT"); }
            catch (Unsupported) { throw Reject("AREA_VALIDATION_SOURCE_GRAPH_UNSUPPORTED"); }
        }

        private Issue Project(int ordinal, Entity slot, BuildingRootValidation.AttachmentOwner owner, ErrorData error)
        {
            var severity = Severity(error.m_ErrorSeverity);
            var (role, published) = IssueTarget(slot, owner.Direct, error.m_TempEntity, error.m_PermanentEntity, owner.ShadowParent, owner.Parent);
            var position = error.m_Position;
            bool hasPosition = math.all(math.isfinite(position)) && math.all(math.abs(position) <= 2000000f);
            if (!KnownType(error.m_ErrorType) || severity == null || (!hasPosition && !math.all(math.isnan(position))) ||
                (error.m_TempEntity != slot && (error.m_ErrorSeverity != ErrorSeverity.Warning ||
                    error.m_ErrorType is not (ErrorType.OverlapExisting or ErrorType.ExceedsCityLimits))) ||
                (published != Entity.Null && !NativeEntityRead.Published(entities, published)))
                throw Reject("AREA_VALIDATION_OUTPUT_UNCONFIRMED");
            return new Issue(ordinal, error.m_ErrorType, severity, role, hasPosition ? position : null, published);
        }

        internal static (string Role, Entity Published) IssueTarget(Entity slot, Entity direct, Entity target, Entity against,
            Entity shadowParent = default, Entity parent = default)
        {
            if (target == slot && against != slot)
                return against == direct ? ("areaAgainstOwner", Entity.Null) :
                    ("area", BuildingRootValidation.PublicReference(against, shadowParent, parent));
            if (target != Entity.Null && target != slot && target != direct && target != shadowParent &&
                (against == direct || (shadowParent != Entity.Null && against == shadowParent)))
                return ("existingAreaAgainstBuilding", target);
            throw Reject("AREA_VALIDATION_OUTPUT_UNCONFIRMED");
        }

        private static ScopedAreaGenerator.Rejection Reject(string code) => new(code);
    }
}
