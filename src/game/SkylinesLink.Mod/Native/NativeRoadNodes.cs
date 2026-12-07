using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Collections;
using Colossal.Entities;
using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Application.Buildings;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using Preview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodes;
using UnavailablePreview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesUnavailable;
using NetNode = Game.Net.Node;
using Segment = SkylinesLink.Mod.Native.NativeDefinitionCommands.SplitRoadSegment;
using Course = SkylinesLink.Mod.Native.ObjectDefinitionPayload.CourseDefinition;
using EdgeValidation = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidation;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeRoadNodes
    {
        private readonly World world;
        private NativeSystemRegistration<RoadNodeGenerationSystem>? producer;
        private NativeSystemRegistration<ScopedModificationBarrier>? output;
        private NativeRoadEdges? edges;
        private Entity[]? inputs;
        private NativeEntityBatch? ownedInputs;
        private bool releaseAttempted, released;

        internal NativeRoadNodes(World world) { this.world = world; }
        internal int? ZoningSettledNetAmount => edges?.ZoningSettledNetAmount;
        internal bool MayHaveReaders => producer?.Instance.MayHaveReaders == true || edges?.MayHaveReaders == true;

        internal Preview Read(Segment[] segments, RoadDefinitionQueryV14 query, Func<bool> isCurrent,
            Action<RoadCandidateGraph>? remember)
        {
            if (GeneratePathNodes(segments, isCurrent, out var staged) is { } failure) return Unavailable(failure);
            var entities = world.EntityManager;
            var prefab = segments[0].Creation.m_Prefab;
            var edgeInputs = PlacementDefinitionReadBroker.IncludesEdges(query)
                ? new List<RoadNodeCommands.Draft>(staged.Points.Length + staged.Originals.Count) : null;
            var result = RoadNodeCommands.Read(staged.Commands, entities, prefab, staged.Points, staged.Originals, edgeInputs, remember != null);
            if (edgeInputs != null)
            {
                edges = new NativeRoadEdges(world);
                try { result.Edges = edges.Read(inputs!, edgeInputs, staged.Points, prefab,
                    staged.Objects, staged.Tools, staged.Terrain, query, isCurrent, remember); }
                catch (Exception) { result.Edges = NativeRoadEdges.Unavailable("EDGE_OUTPUT_UNCONFIRMED"); }
            }
            return result;
        }

        internal string? ReadZoning(Course definition, RoadInteriorTopology topology, Func<bool> isCurrent,
            out int? netAmount, Func<Action, string?>? usePrepared)
        {
            netAmount = null;
            var segment = new Segment(definition.Creation, definition.Course, definition.Course.m_Curve, definition.Upgrades);
            if (GeneratePathNodes(new[] { segment }, isCurrent, out var staged, definition.Replacements, topology) is { } failure)
                return failure;
            var drafts = RoadNodeCommands.ReadZoning(staged.Commands, world.EntityManager, topology.Edge);
            edges = new NativeRoadEdges(world);
            return edges.ReadZoning(inputs!, drafts, definition, topology, staged.Objects, staged.Tools, staged.Terrain,
                isCurrent, out netAmount, usePrepared);
        }

        private string? GeneratePathNodes(Segment[] segments, Func<bool> isCurrent,
            out (EntityCommandBuffer Commands, CoursePos[] Points, Dictionary<Entity, float3> Originals,
                GenerateObjectsSystem Objects, ToolSystem Tools, TerrainSystem Terrain) staged,
            SubReplacement[]? replacements = null, RoadInteriorTopology? zoning = null)
        {
            staged = default;
            var entities = world.EntityManager;
            var prefab = segments[0].Creation.m_Prefab;
            if (entities.HasComponent<LocalConnectData>(prefab) ||
                !entities.TryGetComponent<NetGeometryData>(prefab, out var geometry) ||
                !entities.TryGetComponent<NetData>(prefab, out var net) ||
                (net.m_RequiredLayers & (Layer.PowerlineLow | Layer.PowerlineHigh)) != 0)
                return "NODE_GRAPH_UNSUPPORTED";

            var points = RoadNodeCommands.PathPoints(segments);
            if (points == null) return "NODE_GRAPH_UNSUPPORTED";
            if (!isCurrent() || world.GetExistingSystemManaged<RoadNodeGenerationSystem>() != null ||
                world.GetExistingSystemManaged<ScopedModificationBarrier>() != null ||
                world.GetExistingSystemManaged<ToolSystem>() is not { actionMode: GameMode.Game } tools ||
                world.GetExistingSystemManaged<Game.Net.SearchSystem>() is not { } search ||
                world.GetExistingSystemManaged<TerrainSystem>() is not { } terrain ||
                world.GetExistingSystemManaged<GenerateObjectsSystem>() is not { } objects)
                return "NODE_SOURCE_UNAVAILABLE";

            var tree = search.GetNetSearchTree(true, out var treeWriter);
            var map = objects.GetReusedOwnerMap(out var mapWriter);
            if (!tree.IsCreated || !map.IsCreated) return "NODE_SOURCE_UNAVAILABLE";
            if (!treeWriter.IsCompleted || !mapWriter.IsCompleted) return "NODE_SOURCE_BUSY";
            treeWriter.Complete();
            mapWriter.Complete();

            var originalNodes = new Dictionary<Entity, float3>();
            var admitted = new HashSet<Entity>();
            if (!ReadNeighborNodes(entities, points[0], originalNodes, admitted) ||
                !ReadNeighborNodes(entities, points[points.Length - 1], originalNodes, admitted))
                return "NODE_ATTACHMENT_UNSUPPORTED";
            zoning?.IncludeInSearch(admitted);
            // The spatial index returns nodes as well as their neighboring edges.
            admitted.UnionWith(originalNodes.Keys);
            // Stock local-connect search expands by half width, an 8 m zoning allowance and 4 m.
            var bounds = MathUtils.Bounds(segments[0].Curve.xz);
            foreach (var segment in segments) bounds |= MathUtils.Bounds(segment.Curve.xz);
            var guard = new SearchBoundary(MathUtils.Expand(bounds, geometry.m_DefaultWidth * 0.5f + 12f), admitted);
            try { tree.Iterate(ref guard); }
            catch (OutsideBoundary) { return "NODE_CONTEXT_UNSUPPORTED"; }

            if (!Begin(tools, isCurrent, out var reason)) return reason;
            var buffer = Generate(segments.Length, i => new Course(segments[i].Creation, default, segments[i].Course, segments[i].Upgrade, replacements),
                tools, search, terrain, objects, isCurrent);
            staged = (buffer, points, originalNodes, objects, tools, terrain);
            return null;
        }

        internal IReadOnlyCollection<RoadNodeCommands.Draft> ReadAttached(Course[] courses, AttachedRoadNodePlan plan, Func<bool> isCurrent,
            bool prepare = false, bool observeExisting = false)
        {
            if (!NativeConstructionBuild.RoadDefinitions || !isCurrent() ||
                world.GetExistingSystemManaged<ToolSystem>() is not { actionMode: GameMode.Game } tools ||
                world.GetExistingSystemManaged<Game.Net.SearchSystem>() is not { } search ||
                world.GetExistingSystemManaged<TerrainSystem>() is not { } terrain ||
                world.GetExistingSystemManaged<GenerateObjectsSystem>() is not { } objects)
                throw new InvalidOperationException("ATTACHED_NODE_SOURCE_UNAVAILABLE");
            if (!Begin(tools, isCurrent, out var reason)) throw new InvalidOperationException(reason);

            var tree = search.GetNetSearchTree(true, out var treeWriter);
            var map = objects.GetReusedOwnerMap(out var mapWriter);
            if (!tree.IsCreated || !map.IsCreated || !treeWriter.IsCompleted || !mapWriter.IsCompleted)
                throw new InvalidOperationException("ATTACHED_NODE_SOURCE_BUSY");
            treeWriter.Complete(); mapWriter.Complete();
            if (map.ContainsKey(plan.Owner)) throw new InvalidOperationException("ATTACHED_NODE_OWNER_REUSED");

            var entities = world.EntityManager;
            bool hasLocalConnect = false;
            foreach (var course in courses)
            {
                var prefab = course.Creation.m_Prefab;
                if (!NativePlacementAssets.IsRegisteredEntity(entities, prefab) ||
                    !entities.TryGetComponent<NetData>(prefab, out var net) || !net.m_NodeArchetype.Valid ||
                    !entities.TryGetComponent<NetGeometryData>(prefab, out var geometry) ||
                    !math.isfinite(geometry.m_DefaultWidth) || geometry.m_DefaultWidth is < 0f or > 256f)
                    throw new InvalidOperationException("ATTACHED_NODE_PREFAB_UNAVAILABLE");
                hasLocalConnect |= entities.TryGetComponent<LocalConnectData>(prefab, out var local);
                if (!math.isfinite(local.m_SearchDistance) || local.m_SearchDistance is < 0f or > 256f)
                    throw new InvalidOperationException("ATTACHED_NODE_SEARCH_UNSUPPORTED");
                var curve = course.Course.m_Curve;
                var bounds = MathUtils.Bounds(curve);
                bounds |= course.Course.m_StartPosition.m_Position;
                bounds |= course.Course.m_EndPosition.m_Position;
                float radius = geometry.m_DefaultWidth * 0.5f + local.m_SearchDistance + 12f;
                try
                {
                    NativeValidationScan.Scan(tree, MathUtils.Expand(bounds, new float3(radius)),
                        (entity, _) => NativeValidationScan.RequireOwnerPath(entities, entity));
                }
                catch (NativeValidationScan.TooMuchWork) { throw new InvalidOperationException("ATTACHED_NODE_WORK_LIMIT"); }
                catch (NativeValidationScan.Unsupported) { throw new InvalidOperationException("ATTACHED_NODE_SOURCE_GRAPH_UNSUPPORTED"); }
            }
            var buffer = Generate(courses.Length, i => courses[i], tools, search, terrain, objects, isCurrent);
            if (!isCurrent()) throw new InvalidOperationException("ATTACHED_NODE_SOURCE_UNAVAILABLE");
            return RoadNodeCommands.ReadAttached(buffer, entities, plan, prepare, observeExisting && hasLocalConnect);
        }

        internal (int Edges, int Connections) ReadAttachedEdges(Course[] courses, AttachedRoadNodePlan plan, IReadOnlyCollection<RoadNodeCommands.Draft> drafts,
            Func<bool> isCurrent, bool prepare = false)
        {
            if (plan.Segments == 0 && drafts.Count == plan.Prefabs.Count) return (0, 0);
            if (!isCurrent() || inputs == null || edges != null ||
                world.GetExistingSystemManaged<ToolSystem>() is not { actionMode: GameMode.Game } tools ||
                world.GetExistingSystemManaged<TerrainSystem>() is not { } terrain ||
                world.GetExistingSystemManaged<GenerateObjectsSystem>() is not { } objects)
                throw new InvalidOperationException("ATTACHED_EDGE_SOURCE_UNAVAILABLE");
            edges = new NativeRoadEdges(world);
            return edges.ReadAttached(inputs, drafts, plan, courses, objects, tools, terrain, isCurrent, prepare);
        }

        internal RoadCandidateGraph PrepareOwnedPoint(Course[] courses, BuildingRootValidation building, Func<bool> isCurrent)
        {
            if (courses.Length != 1 || AttachedRoadNodePlan.Read(courses, courses[0].Owner) is not { Segments: 0 } plan ||
                plan.Prefabs.Count != 1)
                throw new InvalidOperationException("BUILDING_ATTACHMENT_NOT_A_POINT");
            var drafts = new List<RoadNodeCommands.Draft>(ReadAttached(courses, plan, isCurrent, prepare: true));
            if (drafts.Count != 1 || !drafts[0].Standalone)
                throw new InvalidOperationException("BUILDING_ATTACHMENT_POINT_UNCONFIRMED");
            var root = building.RequireAttachmentOwner(world, plan.Owner);
            edges = new NativeRoadEdges(world);
            return edges.PrepareOwnedPoint(drafts, root, isCurrent);
        }

        internal NativeRoadComposition.AttachedObservation? ReadAttachedNetwork(Course[] courses, AttachedRoadNodePlan plan,
            BuildingRootValidation? building, Func<bool> isCurrent, out int? nodeCount, out (int Edges, int Connections)? edgeRead,
            bool includeLanes, bool includeCost = false, bool prepare = false, FixedUpgradeAreaPlacement? jointAreas = null,
            bool observeExisting = false, bool includeLinkedCost = false)
        {
            nodeCount = null;
            edgeRead = null;
            var nodes = ReadAttached(courses, plan, isCurrent, prepare, observeExisting);
            nodeCount = plan.Prefabs.Count;
            edgeRead = ReadAttachedEdges(courses, plan, nodes, isCurrent, prepare);
            if (building == null) return null;
            if (ExistingRoadConnections is { } connections)
            {
                if (connections.Count != 0)
                    edges!.ReadAttachedJointValidation(building.RequireAttachmentOwner(world, plan.Owner), isCurrent, jointAreas, includeLinkedCost,
                        prepare ? new List<RoadNodeCommands.Draft>(nodes) : null);
                return null;
            }
            if (edgeRead.Value.Edges == 0) return null;
            var root = building.RequireAttachmentOwner(world, plan.Owner);
            return edges!.ReadAttachedComposition(root, plan.Owner, isCurrent, includeLanes, includeCost,
                prepare ? new List<RoadNodeCommands.Draft>(nodes) : null, jointAreas);
        }

        internal IReadOnlyList<RoadEdgeCommands.ExistingRoadConnection>? ExistingRoadConnections => edges?.ExistingRoadConnections;
        internal (EdgeValidation Validation, int ExistingRoads, NativeRoadComposition.LinkedLaneObservation? Lanes,
            NativeRoadQuote.AttachedCost? Cost, RoadCandidateGraph? Prepared)? AttachedJointValidation => edges?.AttachedJointValidation;

        private bool Begin(ToolSystem tools, Func<bool> isCurrent, out string? reason)
        {
            reason = "NODE_SOURCE_UNAVAILABLE";
            if (!isCurrent() || tools.actionMode != GameMode.Game || producer != null || output != null ||
                world.GetExistingSystemManaged<RoadNodeGenerationSystem>() != null || world.GetExistingSystemManaged<ScopedModificationBarrier>() != null)
                return false;
            output = new NativeSystemRegistration<ScopedModificationBarrier>(world, new ScopedModificationBarrier());
            output.Add();
            producer = new NativeSystemRegistration<RoadNodeGenerationSystem>(world, new RoadNodeGenerationSystem());
            producer.Add();
            if (!isCurrent()) return false;
            reason = "NODE_PATCH_UNSUPPORTED";
            return NodeGenerationPatchProbe.Observe(allowMissingHarmony: true).Qualified;
        }

        private EntityCommandBuffer Generate(int count, Func<int, Course> read, ToolSystem tools, Game.Net.SearchSystem search,
            TerrainSystem terrain, GenerateObjectsSystem objects, Func<bool> isCurrent)
        {
            var entities = world.EntityManager;
            inputs = new Entity[count];
            ownedInputs = NativeEntityBatch.ForDefinitions(world, count);
            var archetypes = new EntityArchetype[4];
            for (int i = 0; i < count; i++)
            {
                if (!isCurrent()) throw new InvalidOperationException("NODE_SOURCE_UNAVAILABLE");
                var definition = read(i);
                bool hasOwner = definition.Owner.m_Prefab != Entity.Null;
                int kind = (hasOwner ? 1 : 0) + (definition.Upgrades.HasValue ? 2 : 0);
                if (!archetypes[kind].Valid)
                {
                    var components = new List<ComponentType>(7) { ComponentType.ReadWrite<Disabled>(), ComponentType.ReadWrite<RoadNodeInput>(),
                        ComponentType.ReadWrite<CreationDefinition>(), ComponentType.ReadWrite<NetCourse>(), ComponentType.ReadWrite<Updated>() };
                    if (hasOwner) components.Add(ComponentType.ReadWrite<OwnerDefinition>());
                    if (definition.Upgrades.HasValue) components.Add(ComponentType.ReadWrite<Upgraded>());
                    archetypes[kind] = NativeEntityArchetypes.Create(entities, components.ToArray());
                }
                var entity = ownedInputs.Create(i, archetypes[kind]);
                inputs[i] = entity;
                entities.SetComponentData(entity, definition.Creation);
                entities.SetComponentData(entity, definition.Course);
                if (hasOwner) entities.SetComponentData(entity, definition.Owner);
                if (definition.Upgrades is { } upgrades) entities.SetComponentData(entity, upgrades);
                if (definition.Replacements is { } replacements)
                {
                    var rows = entities.AddBuffer<SubReplacement>(entity);
                    foreach (var replacement in replacements) rows.Add(replacement);
                }
            }
            if (!isCurrent()) throw new InvalidOperationException("NODE_SOURCE_UNAVAILABLE");
            producer!.Instance.Run(inputs, output!.Instance, tools, search, terrain, objects);
            return output.Instance.BorrowSingle();
        }

        internal bool Release()
        {
            if (releaseAttempted) return released;
            if (!world.IsCreated || MayHaveReaders) return false;
            releaseAttempted = true;
            if (edges != null && !edges.Release()) return false;
            try
            {
                try { producer?.Destroy(); }
                finally
                {
                    try { output?.Destroy(); }
                    finally { ownedInputs?.ReleaseBySlot(RequireOwnedInput); }
                }
            }
            catch (Exception) { return false; }
            released = producer?.PhysicalReleased != false && output?.PhysicalReleased != false && ownedInputs?.ResourcesReleased != false &&
                (output?.Instance.CreationStarted != true || output.Instance.DestructionReturned);
            return released;

            void RequireOwnedInput(int slot)
            {
                var entities = world.EntityManager;
                var entity = ownedInputs!.EntityAt(slot);
                if (entities.Exists(entity) && (!entities.HasComponent<RoadNodeInput>(entity) || !entities.HasComponent<Disabled>(entity) ||
                    entities.HasComponent<LinkedEntityGroup>(entity))) throw new InvalidOperationException("NODE_INPUT_RELEASE_UNCONFIRMED");
            }
        }

        internal static UnavailablePreview Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };

        private static bool ReadNeighborNodes(EntityManager entities, CoursePos point, Dictionary<Entity, float3> nodes, HashSet<Entity> edges)
        {
            var original = point.m_Entity;
            if (original == Entity.Null) return true;
            if (RoadMidEdgeAnchor.IsMidEdge(point))
                return RoadMidEdgeAnchor.TryRead(entities, point, out var originalRoad) &&
                    ReadNeighbors(entities, originalRoad.m_Start, nodes, edges) && ReadNeighbors(entities, originalRoad.m_End, nodes, edges);
            return ReadNeighbors(entities, original, nodes, edges, point.m_Position);
        }

        private static bool ReadNeighbors(EntityManager entities, Entity original, Dictionary<Entity, float3> nodes, HashSet<Entity> edges,
            float3? expectedPosition = null)
        {
            if (!ReadNode(entities, original, out var node, out var adjacent) ||
                expectedPosition is { } expected && !node.m_Position.Equals(expected)) return false;
            nodes[original] = node.m_Position;
            foreach (var link in adjacent)
            {
                if (!NativeEntityRead.Published(entities, link.m_Edge) || entities.HasComponent<Owner>(link.m_Edge) ||
                    !entities.TryGetComponent<Edge>(link.m_Edge, out var edge)) return false;
                var other = edge.m_Start == original ? edge.m_End : edge.m_End == original ? edge.m_Start : Entity.Null;
                if (other == original || !ReadNode(entities, other, out var neighbor, out var neighbors)) return false;
                bool registered = false;
                foreach (var reverse in neighbors)
                {
                    if (reverse.m_Edge == link.m_Edge) registered = true;
                    if (!NativeEntityRead.Published(entities, reverse.m_Edge) || !entities.HasComponent<Edge>(reverse.m_Edge) ||
                        !entities.TryGetComponent<PrefabRef>(reverse.m_Edge, out var prefab) ||
                        !entities.HasComponent<NetData>(prefab.m_Prefab)) return false;
                }
                if (!registered) return false;
                nodes[other] = neighbor.m_Position;
                edges.Add(link.m_Edge);
            }
            return true;
        }

        private static bool ReadNode(EntityManager entities, Entity entity, out NetNode node, out DynamicBuffer<ConnectedEdge> edges)
        {
            node = default;
            edges = default;
            return NativeEntityRead.Published(entities, entity) && !entities.HasComponent<Owner>(entity) &&
                entities.TryGetComponent(entity, out node) && math.all(math.isfinite(node.m_Position)) &&
                entities.TryGetBuffer(entity, true, out edges) && edges.Length <= 8;
        }

        private struct SearchBoundary : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
        {
            private readonly Bounds2 bounds;
            private readonly HashSet<Entity> admitted;
            private int visits;
            internal SearchBoundary(Bounds2 bounds, HashSet<Entity> admitted)
            { this.bounds = bounds; this.admitted = admitted; visits = 0; }

            public bool Intersect(QuadTreeBoundsXZ node)
            {
                if (++visits > 512) throw new OutsideBoundary();
                return MathUtils.Intersect(bounds, node.m_Bounds.xz);
            }
            public void Iterate(QuadTreeBoundsXZ item, Entity entity)
            {
                if (++visits > 512 || MathUtils.Intersect(bounds, item.m_Bounds.xz) && !admitted.Contains(entity))
                    throw new OutsideBoundary();
            }
        }

        private sealed class OutsideBoundary : Exception { }
    }

    internal struct RoadNodeInput : IComponentData { }

    [DisableAutoCreation]
    public sealed partial class RoadNodeGenerationSystem : GenerateNodesSystem
    {
        private EntityQuery input, deleted;
        private bool armed;
        internal bool MayHaveReaders { get; private set; }

        protected override void OnCreate()
        {
            Enabled = false;
            input = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<RoadNodeInput>(), ComponentType.ReadOnly<Disabled>(),
                    ComponentType.ReadOnly<CreationDefinition>(), ComponentType.ReadOnly<NetCourse>(), ComponentType.ReadOnly<Updated>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
            deleted = GetEntityQuery(ComponentType.ReadOnly<RoadNodeInput>(), ComponentType.ReadOnly<Deleted>());
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }

        internal void Run(Entity[] owned, ScopedModificationBarrier output, ToolSystem tools, Game.Net.SearchSystem search, TerrainSystem terrain,
            GenerateObjectsSystem objects)
        {
            using var members = input.ToEntityArray(Unity.Collections.Allocator.Temp);
            if (!deleted.IsEmpty || members.Length != owned.Length || tools.actionMode != GameMode.Game)
                throw new InvalidOperationException("Road node inputs changed.");
            foreach (var member in members)
                if (Array.IndexOf(owned, member) < 0) throw new InvalidOperationException("Road node input was not owned.");
            Bind("m_DefinitionQuery", input);
            Bind("m_DeletedQuery", deleted);
            Bind("m_ToolSystem", tools);
            Bind("m_SearchSystem", search);
            Bind("m_TerrainSystem", terrain);
            Bind("m_GenerateObjectsSystem", objects);
            Bind<ModificationBarrier1>("m_ModificationBarrier", output);
            armed = true;
            try { Enabled = true; Update(); }
            finally { Enabled = false; armed = false; }
        }

        protected override void OnUpdate()
        {
            if (!armed) throw new InvalidOperationException("Unexpected road node update.");
            MayHaveReaders = true;
            base.OnUpdate();
            Dependency.Complete();
            MayHaveReaders = false;
        }

        private void Bind<T>(string name, T value)
        {
            var field = typeof(GenerateNodesSystem).GetField(name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(T) || field.IsInitOnly)
                throw new InvalidOperationException("Unrecognized road node ABI.");
            field.SetValue(this, value);
        }
    }
}
