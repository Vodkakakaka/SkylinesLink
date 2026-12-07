using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Collections;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Application.Buildings;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using Segment = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedSegmentsItem;
using NetNode = Game.Net.Node;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeRoadCourseSplit
    {
        private const int MaxAdjacentEdges = 8;
        private readonly World world;
        private RoadCourseSplitSystem? producer;
        private RoadCourseSplitBuffer? output;
        private NativeRoadNodes? nodes;
        private Entity input;
        private bool releaseAttempted;

        internal NativeRoadCourseSplit(World world) { this.world = world; }

        internal RoadDefinitionResultV17ObservedSplit Read(CreationDefinition creation, NetCourse course, RoadDefinitionQueryV14 query,
            Func<bool> isCurrent, Action<RoadCandidateGraph>? remember)
        {
            var entities = world.EntityManager;
            var start = course.m_StartPosition;
            var end = course.m_EndPosition;
            if (start.m_Entity != Entity.Null && start.m_Entity == end.m_Entity ||
                course.m_Length <= 0 || course.m_Length > 1024 ||
                !entities.TryGetComponent<NetGeometryData>(creation.m_Prefab, out var geometry) ||
                !math.isfinite(geometry.m_DefaultWidth) || geometry.m_DefaultWidth <= 0f || geometry.m_DefaultWidth > 128 ||
                entities.TryGetBuffer<AuxiliaryNet>(creation.m_Prefab, true, out var auxiliary) && auxiliary.Length != 0 ||
                entities.TryGetBuffer<FixedNetElement>(creation.m_Prefab, true, out var fixedElements) && fixedElements.Length != 0)
                return Unavailable("SPLIT_INPUT_UNSUPPORTED");
            if (!isCurrent() || world.GetExistingSystemManaged<RoadCourseSplitSystem>() != null ||
                world.GetExistingSystemManaged<RoadCourseSplitBuffer>() != null ||
                world.GetExistingSystemManaged<ToolSystem>() is not { } tools ||
                world.GetExistingSystemManaged<SearchSystem>() is not { } search ||
                world.GetExistingSystemManaged<TerrainSystem>() is not { } terrain ||
                world.GetExistingSystemManaged<WaterSystem>() is not { } water ||
                world.GetExistingSystemManaged<CityConfigurationSystem>() is not { } city)
                return Unavailable("SPLIT_SOURCE_UNAVAILABLE");
            if (!RoadCourseSplitSystem.PatchesQualified())
                return Unavailable("SPLIT_PATCH_UNSUPPORTED");

            if (!TryReadEndpoint(entities, start, out var startAttachment) || !TryReadEndpoint(entities, end, out var endAttachment))
                return Unavailable("SPLIT_ENDPOINT_UNSUPPORTED");

            var tree = search.GetNetSearchTree(readOnly: true, out var treeWriters);
            var surface = water.GetSurfaceData(out var waterWriters);
            if (!tree.IsCreated || !surface.isCreated || !surface.hasDepths ||
                !NativePlacementSurface.UsableGrid(surface.resolution, surface.scale, surface.offset, surface.depths.Length))
                return Unavailable("SPLIT_SOURCE_UNAVAILABLE");
            if (!treeWriters.IsCompleted || !waterWriters.IsCompleted) return Unavailable("SPLIT_SOURCE_BUSY");
            treeWriters.Complete();
            waterWriters.Complete();
            var guard = new CourseBounds(entities, MathUtils.Expand(MathUtils.Bounds(course.m_Curve.xz), geometry.m_DefaultWidth * 0.5f),
                startAttachment, endAttachment);
            try { tree.Iterate(ref guard); }
            catch (UnboundedCourse) { return Unavailable("SPLIT_CONTEXT_UNSUPPORTED"); }

            if (!isCurrent()) return Unavailable("SPLIT_SOURCE_UNAVAILABLE");
            output = new RoadCourseSplitBuffer();
            world.AddSystemManaged(output);
            producer = new RoadCourseSplitSystem();
            world.AddSystemManaged(producer);
            input = entities.CreateEntity(ComponentType.ReadWrite<Disabled>(), ComponentType.ReadWrite<RoadCourseSplitInput>(),
                ComponentType.ReadWrite<CreationDefinition>(), ComponentType.ReadWrite<NetCourse>(), ComponentType.ReadWrite<Updated>());
            entities.SetComponentData(input, creation);
            entities.SetComponentData(input, course);
            if (!isCurrent()) return Unavailable("SPLIT_SOURCE_UNAVAILABLE");
            producer.Run(input, output, tools, search, terrain, water, city);
            var segments = NativeDefinitionCommands.ReadRoadSplit(output.Read(), input, creation, course);
            var rows = new List<Segment>(segments.Length);
            foreach (var segment in segments)
            {
                var curve = segment.Curve;
                float length = MathUtils.Length(curve);
                if (!math.isfinite(length) || length <= 0f) return Unavailable("SPLIT_OUTPUT_UNCONFIRMED");
                rows.Add(new Segment { Curve = new() { Point(curve.a), Point(curve.b), Point(curve.c), Point(curve.d) }, Length = length });
            }
            var result = new RoadDefinitionResultV17ObservedSplitObserved { Kind = "observed", Segments = rows };
            if (PlacementDefinitionReadBroker.IncludesNodes(query))
            {
                nodes = new NativeRoadNodes(world);
                try { result.Nodes = nodes.Read(segments, query, isCurrent, remember); }
                catch (Exception) { result.Nodes = NativeRoadNodes.Unavailable("NODE_OUTPUT_UNCONFIRMED"); }
            }
            return result;
        }

        internal bool Release()
        {
            if (releaseAttempted || !world.IsCreated || producer?.MayHaveReaders == true) return false;
            releaseAttempted = true;
            try
            {
                bool nodesReleased = nodes == null || nodes.Release();
                bool producerReleased = Detach(world, producer);
                bool outputReleased = Detach(world, output);
                var entities = world.EntityManager;
                if (input != Entity.Null && entities.Exists(input))
                {
                    if (!entities.HasComponent<RoadCourseSplitInput>(input) || !entities.HasComponent<Disabled>(input)) return false;
                    entities.DestroyEntity(input);
                }
                return nodesReleased && producerReleased && outputReleased && (input == Entity.Null || !entities.Exists(input));
            }
            catch (Exception) { return false; }
        }

        internal static bool Detach<T>(World world, T? item) where T : ComponentSystemBase
        {
            if (item == null) return true;
            try
            {
                if (ReferenceEquals(world.GetExistingSystemManaged<T>(), item) && ReferenceEquals(item.World, world))
                    world.DestroySystemManaged(item);
                return item.World == null && !ReferenceEquals(world.GetExistingSystemManaged<T>(), item);
            }
            catch (Exception) { return false; }
        }

        internal static RoadDefinitionResultV17ObservedSplitUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
        private static List<double> Point(float3 p) => new List<double>(3) { p.x, p.y, p.z };

        private static bool TryReadEndpoint(EntityManager entities, CoursePos point, out EndpointAttachment attachment)
        {
            attachment = default;
            var node = point.m_Entity;
            if (node == Entity.Null) return point.m_SplitPosition == 0f;
            if (RoadMidEdgeAnchor.IsMidEdge(point))
            {
                if (!RoadMidEdgeAnchor.TryRead(entities, point, out _)) return false;
                attachment = new EndpointAttachment(node, true, default);
                return true;
            }
            if (point.m_SplitPosition != 0f || !NativeEntityRead.Published(entities, node) ||
                entities.HasComponent<Edge>(node) || entities.HasComponent<Owner>(node) ||
                !entities.TryGetComponent<NetNode>(node, out var data) || !data.m_Position.Equals(point.m_Position) ||
                !entities.TryGetBuffer<ConnectedEdge>(node, true, out var edges) || edges.Length > MaxAdjacentEdges) return false;
            attachment = new EndpointAttachment(node, false, edges);
            return true;
        }

        private readonly struct EndpointAttachment
        {
            private readonly Entity original;
            private readonly bool edge;
            private readonly DynamicBuffer<ConnectedEdge> neighbors;

            internal EndpointAttachment(Entity original, bool edge, DynamicBuffer<ConnectedEdge> neighbors)
            { this.original = original; this.edge = edge; this.neighbors = neighbors; }

            internal bool Touches(Entity entity, Edge endpoints) =>
                original != Entity.Null && (edge ? entity == original : endpoints.m_Start == original || endpoints.m_End == original);

            internal bool IsNode(Entity entity) => !edge && original != Entity.Null && original == entity;

            internal bool Recorded(Entity entity)
            {
                if (edge) return true;
                foreach (var neighbor in neighbors)
                    if (neighbor.m_Edge == entity) return true;
                return false;
            }
        }

        private struct CourseBounds : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
        {
            private readonly EntityManager entities;
            private readonly Bounds2 bounds;
            private readonly EndpointAttachment start, end;
            private int visits, overlaps;
            internal CourseBounds(EntityManager entities, Bounds2 bounds, EndpointAttachment start, EndpointAttachment end)
            {
                this.entities = entities; this.bounds = bounds;
                this.start = start; this.end = end;
                visits = overlaps = 0;
            }

            public bool Intersect(QuadTreeBoundsXZ node)
            {
                if (++visits > 512) throw new UnboundedCourse();
                return MathUtils.Intersect(bounds, node.m_Bounds.xz);
            }
            public void Iterate(QuadTreeBoundsXZ item, Entity entity)
            {
                if (++visits > 512) throw new UnboundedCourse();
                if (!MathUtils.Intersect(bounds, item.m_Bounds.xz)) return;
                if (!NativeEntityRead.Published(entities, entity) || entities.HasComponent<Owner>(entity))
                    throw new UnboundedCourse();
                // The native tree stores both nodes and edges. A declared
                // endpoint is part of the covered topology alongside its edges.
                if (!entities.TryGetComponent<Edge>(entity, out var edge))
                {
                    if (entities.HasComponent<NetNode>(entity) && (start.IsNode(entity) || end.IsNode(entity))) return;
                    throw new UnboundedCourse();
                }
                if (++overlaps > MaxAdjacentEdges) throw new UnboundedCourse();

                bool atStart = start.Touches(entity, edge), atEnd = end.Touches(entity, edge);
                if (atStart == atEnd || !(atStart ? start : end).Recorded(entity)) throw new UnboundedCourse();
            }
        }

        private sealed class UnboundedCourse : Exception { }
    }

    internal struct RoadCourseSplitInput : IComponentData { }

    [DisableAutoCreation]
    public sealed partial class RoadCourseSplitBuffer : ToolReadyBarrier
    {
        protected override void OnCreate()
        {
            base.OnCreate();
            Enabled = false;
        }

        protected override void OnUpdate() => throw new InvalidOperationException("The road split buffer is read-only.");
        internal EntityCommandBuffer Read() => PendingBuffers.Length == 1 && PendingBuffers[0].IsCreated
            ? PendingBuffers[0] : throw new InvalidOperationException("Unexpected road split output.");
    }

    [DisableAutoCreation]
    public sealed partial class RoadCourseSplitSystem : CourseSplitSystem
    {
        private const BindingFlags Fields = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic;
        private EntityQuery input;
        private bool armed;
        internal bool MayHaveReaders { get; private set; }

        protected override void OnCreate()
        {
            Enabled = false;
            input = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<RoadCourseSplitInput>(), ComponentType.ReadOnly<Disabled>(),
                    ComponentType.ReadOnly<CreationDefinition>(), ComponentType.ReadOnly<NetCourse>(), ComponentType.ReadOnly<Updated>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
        }
        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }

        internal void Run(Entity owned, RoadCourseSplitBuffer output, ToolSystem tools, SearchSystem search,
            TerrainSystem terrain, WaterSystem water, CityConfigurationSystem city)
        {
            if (input.CalculateEntityCount() != 1 || input.GetSingletonEntity() != owned)
                throw new InvalidOperationException("Road split input was not isolated.");
            Bind("m_CourseQuery", input);
            Bind("m_ToolSystem", tools);
            Bind<ToolReadyBarrier>("m_ToolReadyBarrier", output);
            Bind("m_SearchSystem", search);
            Bind("m_TerrainSystem", terrain);
            Bind("m_WaterSystem", water);
            Bind("m_CityConfigurationSystem", city);
            armed = true;
            try { Enabled = true; Update(); }
            finally { Enabled = false; armed = false; }
        }

        protected override void OnUpdate()
        {
            if (!armed) throw new InvalidOperationException("Unexpected road split update.");
            MayHaveReaders = true;
            base.OnUpdate();
            Dependency.Complete();
            MayHaveReaders = false;
        }

        private void Bind<T>(string name, T value)
        {
            var field = typeof(CourseSplitSystem).GetField(name, Fields);
            if (field == null || field.FieldType != typeof(T) || field.IsInitOnly)
                throw new InvalidOperationException("Unrecognized road split ABI.");
            field.SetValue(this, value);
        }

        internal static bool PatchesQualified()
        {
            const BindingFlags methods = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static |
                BindingFlags.Public | BindingFlags.NonPublic;
            var type = typeof(CourseSplitSystem);
            var stock = new List<MethodBase>(type.GetMethods(methods));
            foreach (string name in new[] { "CheckCoursesJob", "FindOverlapsJob", "DequeueOverlapsJob",
                "CheckCourseIntersectionsJob", "CheckCourseIntersectionResultsJob", "CourseHeightData" })
            {
                if (type.GetNestedType(name, BindingFlags.NonPublic) is not { } job) return false;
                stock.AddRange(job.GetMethods(methods));
                if (name == "FindOverlapsJob" && job.GetNestedType("OverlapIterator", BindingFlags.NonPublic) is { } iterator)
                    stock.AddRange(iterator.GetMethods(methods));
            }
            return DefinitionProducerPatchProbe.ObserveMethods(stock.ToArray(), type.GetMethod("OnUpdate", Fields) != null,
                "COURSE_SPLIT", allowMissingHarmony: true).Qualified;
        }
    }
}
