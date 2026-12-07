using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Collections;
using Colossal.Entities;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Application.Buildings;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Preview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdges;
using UnavailablePreview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesUnavailable;
using NetNode = Game.Net.Node;
using Course = SkylinesLink.Mod.Native.ObjectDefinitionPayload.CourseDefinition;
using EdgeValidation = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidation;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeRoadEdges
    {
        private readonly World world;
        private NativeSystemRegistration<RoadEdgeGenerationSystem>? producer;
        private NativeSystemRegistration<RoadEdgeOutput>? output;
        private NativeRoadComposition? composition;
        private RoadEdgeCommands.Draft[]? attachedDrafts;
        private List<RoadEdgeCommands.Draft>? relatedAttachedDrafts;
        private Dictionary<Entity, Entity>? attachedOriginalNodes;
        private List<RoadEdgeCommands.ExistingRoadConnection>? existingRoadConnections;
        private Entity[]? nodes;
        private NativeEntityBatch? ownedNodes;
        private bool releaseAttempted, released;

        internal NativeRoadEdges(World world) { this.world = world; }
        internal int? ZoningSettledNetAmount => composition?.ZoningSettledNetAmount;
        internal bool MayHaveReaders => producer?.Instance.MayHaveReaders == true || composition?.MayHaveReaders == true;
        internal IReadOnlyList<RoadEdgeCommands.ExistingRoadConnection>? ExistingRoadConnections => existingRoadConnections;
        internal (EdgeValidation Validation, int ExistingRoads, NativeRoadComposition.LinkedLaneObservation? Lanes,
            NativeRoadQuote.AttachedCost? Cost, RoadCandidateGraph? Prepared)? AttachedJointValidation { get; private set; }

        internal Preview Read(Entity[] definitions, List<RoadNodeCommands.Draft> drafts, CoursePos[] points, Entity prefab,
            GenerateObjectsSystem objects, ToolSystem tools, TerrainSystem terrain, RoadDefinitionQueryV14 query, Func<bool> isCurrent,
            Action<RoadCandidateGraph>? remember)
        {
            var status = Begin(objects, tools, terrain, isCurrent, out var water, out uint buildOrder);
            if (status != null) return Unavailable(status);
            var entities = world.EntityManager;
            bool includeComposition = PlacementDefinitionReadBroker.IncludesComposition(query);
            var originals = new Dictionary<Entity, Entity>();
            var path = new Entity[points.Length];
            var neighbors = AdmitGraph(entities, drafts, points);
            if (neighbors == null) return Unavailable("EDGE_GRAPH_UNSUPPORTED");

            StageNodes(drafts, includeComposition, isCurrent);
            for (int i = 0; i < drafts.Count; i++)
            {
                var draft = drafts[i];
                var node = draft.Node!.Value;
                var temp = draft.Temp!.Value;
                var entity = nodes![i];
                if (temp.m_Original != Entity.Null && entities.HasComponent<NetNode>(temp.m_Original))
                    originals.Add(temp.m_Original, entity);
                for (int p = 0; p < points.Length; p++)
                    if (RoadMidEdgeAnchor.IsMidEdge(points[p])
                        ? RoadMidEdgeAnchor.MatchReplacement(points[p], temp, node.m_Position)
                        : points[p].m_Entity == temp.m_Original && points[p].m_Position.Equals(node.m_Position))
                        path[p] = entity;
            }
            foreach (var node in path)
                if (node == Entity.Null) return Unavailable("EDGE_GRAPH_UNSUPPORTED");
            if (!isCurrent()) return Unavailable("EDGE_SOURCE_UNAVAILABLE");
            List<RoadEdgeCommands.SplitSource>? splitSources = null;
            if (!BindSplit(points[0], path[0]) || !BindSplit(points[points.Length - 1], path[path.Length - 1]))
                return Unavailable("EDGE_GRAPH_UNSUPPORTED");

            var commands = Generate(definitions, tools, terrain, water!, objects, buildOrder);
            var compositionInputs = includeComposition
                ? new List<RoadEdgeCommands.Draft>(path.Length - 1 + neighbors.Count + (splitSources?.Count ?? 0) * 2) : null;
            var result = RoadEdgeCommands.Read(commands, entities, prefab, path, points, neighbors, originals,
                (IReadOnlyList<RoadEdgeCommands.SplitSource>?)splitSources ?? Array.Empty<RoadEdgeCommands.SplitSource>(), compositionInputs,
                remember != null);
            if (compositionInputs != null)
            {
                composition = new NativeRoadComposition(world);
                try { result.Composition = composition.Read(compositionInputs, drafts, nodes!, path, originals,
                    splitSources != null, terrain, query, isCurrent, remember); }
                catch (Exception) { result.Composition = NativeRoadComposition.Unavailable("COMPOSITION_OUTPUT_UNCONFIRMED"); }
            }
            return result;

            bool BindSplit(CoursePos point, Entity middle)
            {
                if (!RoadMidEdgeAnchor.IsMidEdge(point)) return true;
                if (!neighbors.TryGetValue(point.m_Entity, out var oldEdge) ||
                    !originals.TryGetValue(oldEdge.m_Start, out var start) ||
                    !originals.TryGetValue(oldEdge.m_End, out var end) ||
                    !entities.TryGetComponent<Curve>(point.m_Entity, out var curve) ||
                    !entities.TryGetComponent<PrefabRef>(point.m_Entity, out var asset) ||
                    !entities.TryGetComponent<NetGeometryData>(asset.m_Prefab, out var geometry) || geometry.m_Hanging != 0f ||
                    !entities.TryGetComponent<NetNode>(middle, out var junction) ||
                    !entities.TryGetComponent<PrefabRef>(middle, out var junctionAsset) ||
                    !entities.TryGetComponent<NetData>(asset.m_Prefab, out var sourceNet) ||
                    !entities.TryGetComponent<NetData>(junctionAsset.m_Prefab, out var junctionNet) ||
                    entities.HasComponent<Game.Tools.EditorContainer>(point.m_Entity) || entities.HasBuffer<SubReplacement>(point.m_Entity))
                    return false;
                bool sameWaterwayLayer = ((sourceNet.m_RequiredLayers ^ junctionNet.m_RequiredLayers) & Layer.Waterway) == 0;
                neighbors.Remove(point.m_Entity);
                (splitSources ??= new List<RoadEdgeCommands.SplitSource>(2)).Add(
                    new RoadEdgeCommands.SplitSource(point, asset.m_Prefab, start, middle, end, curve, geometry,
                        sameWaterwayLayer ? junction.m_Position.y : null));
                return true;
            }
        }

        internal (int Edges, int Connections) ReadAttached(Entity[] definitions, IReadOnlyCollection<RoadNodeCommands.Draft> drafts,
            AttachedRoadNodePlan plan, Course[] courses, GenerateObjectsSystem objects, ToolSystem tools, TerrainSystem terrain, Func<bool> isCurrent, bool prepare)
        {
            var status = Begin(objects, tools, terrain, isCurrent, out var water, out uint buildOrder, plan.Owner);
            if (status != null) throw new InvalidOperationException(status);
            StageNodes(drafts, includeUpgrades: true, isCurrent);
            var entities = world.EntityManager;
            var positions = new Dictionary<float3, Entity>(plan.Prefabs.Count);
            Dictionary<Entity, Entity>? originals = null;
            int index = 0;
            foreach (var draft in drafts)
            {
                var node = nodes![index++];
                if (draft.Temp!.Value.m_Original is var live && live != Entity.Null) (originals ??= new()).Add(live, node);
                else positions.Add(draft.Node!.Value.m_Position, node);
            }
            if (!isCurrent()) throw new InvalidOperationException("EDGE_SOURCE_UNAVAILABLE");
            var commands = Generate(definitions, tools, terrain, water!, objects, buildOrder);
            if (!isCurrent()) throw new InvalidOperationException("EDGE_SOURCE_UNAVAILABLE");
            var read = RoadEdgeCommands.ReadAttached(commands, entities, plan, courses, positions, prepare, originals,
                out existingRoadConnections, out relatedAttachedDrafts);
            attachedDrafts = read.Edges;
            attachedOriginalNodes = originals;
            return (read.Edges.Length, read.Connections);
        }

        internal RoadCandidateGraph PrepareOwnedPoint(IReadOnlyList<RoadNodeCommands.Draft> drafts,
            BuildingRootValidation.AttachmentOwner owner, Func<bool> isCurrent)
        {
            StageNodes(drafts, includeUpgrades: true, isCurrent);
            composition = new NativeRoadComposition(world);
            return composition.PrepareOwnedPoint(nodes!, drafts, owner, isCurrent);
        }

        internal void ReadAttachedJointValidation(BuildingRootValidation.AttachmentOwner owner, Func<bool> isCurrent,
            FixedUpgradeAreaPlacement? jointAreas, bool includeCost, IReadOnlyList<RoadNodeCommands.Draft>? prepare)
        {
            if (composition != null || nodes == null || attachedDrafts == null || relatedAttachedDrafts == null || attachedOriginalNodes == null ||
                existingRoadConnections is not { Count: > 0 } connections) return;
            var drafts = new List<RoadEdgeCommands.Draft>(attachedDrafts.Length + relatedAttachedDrafts.Count);
            drafts.AddRange(attachedDrafts);
            drafts.AddRange(relatedAttachedDrafts);
            composition = new NativeRoadComposition(world);
            var validation = composition.ReadAttachedJointValidation(drafts, attachedDrafts.Length, nodes, attachedOriginalNodes,
                owner, connections, isCurrent, jointAreas, includeCost, prepare, out var lanes, out var cost, out var prepared);
            AttachedJointValidation = (validation, relatedAttachedDrafts.Count, lanes, cost, prepared);
        }

        internal NativeRoadComposition.AttachedObservation ReadAttachedComposition(BuildingRootValidation.AttachmentOwner ownerBinding,
            OwnerDefinition owner, Func<bool> isCurrent, bool includeLanes, bool includeCost, IReadOnlyList<RoadNodeCommands.Draft>? prepare,
            FixedUpgradeAreaPlacement? jointAreas)
        {
            if (composition != null || attachedDrafts == null || nodes == null) throw new InvalidOperationException("ATTACHED_COMPOSITION_SOURCE_UNAVAILABLE");
            composition = new NativeRoadComposition(world);
            return composition.ReadAttached(attachedDrafts, nodes, ownerBinding, owner, isCurrent, includeLanes, includeCost, prepare, jointAreas);
        }

        internal string? ReadZoning(Entity[] definitions, IReadOnlyCollection<RoadNodeCommands.Draft> drafts, Course definition,
            RoadInteriorTopology topology, GenerateObjectsSystem objects, ToolSystem tools, TerrainSystem terrain, Func<bool> isCurrent,
            out int? netAmount, Func<Action, string?>? usePrepared)
        {
            netAmount = null;
            if (Begin(objects, tools, terrain, isCurrent, out var water, out uint buildOrder) is { } failure) return failure;
            StageNodes(drafts, includeUpgrades: true, isCurrent);
            var entities = world.EntityManager;
            var source = topology.Edge;
            Entity start = Entity.Null, end = Entity.Null;
            foreach (var node in nodes!)
            {
                var original = entities.GetComponentData<Temp>(node).m_Original;
                if (original == source.m_Start) start = node;
                else if (original == source.m_End) end = node;
            }
            if (start == Entity.Null || end == Entity.Null || !isCurrent()) return "EDGE_SOURCE_UNAVAILABLE";
            var commands = Generate(definitions, tools, terrain, water!, objects, buildOrder);
            if (!isCurrent()) return "EDGE_SOURCE_UNAVAILABLE";
            var draft = RoadEdgeCommands.RequireZoning(commands, entities, definition, topology, start, end);
            composition = new NativeRoadComposition(world);
            return composition.PrepareZoning(draft, nodes, topology, isCurrent, out netAmount, usePrepared);
        }

        private string? Begin(GenerateObjectsSystem objects, ToolSystem tools, TerrainSystem terrain, Func<bool> isCurrent,
            out WaterSystem? water, out uint buildOrder, OwnerDefinition? owner = null)
        {
            buildOrder = 0;
            water = world.GetExistingSystemManaged<WaterSystem>();
            if (!isCurrent() || world.GetExistingSystemManaged<RoadEdgeGenerationSystem>() != null ||
                world.GetExistingSystemManaged<RoadEdgeOutput>() != null ||
                world.GetExistingSystemManaged<GenerateEdgesSystem>() is not { } liveEdges || water == null ||
                !ReferenceEquals(world.GetExistingSystemManaged<GenerateObjectsSystem>(), objects) ||
                !ReferenceEquals(world.GetExistingSystemManaged<ToolSystem>(), tools) ||
                !ReferenceEquals(world.GetExistingSystemManaged<TerrainSystem>(), terrain)) return "EDGE_SOURCE_UNAVAILABLE";
            output = new NativeSystemRegistration<RoadEdgeOutput>(world, new RoadEdgeOutput());
            output.Add();
            producer = new NativeSystemRegistration<RoadEdgeGenerationSystem>(world, new RoadEdgeGenerationSystem());
            producer.Add();
            if (!isCurrent()) return "EDGE_SOURCE_UNAVAILABLE";
            if (!RoadEdgeGenerationSystem.PatchesQualified()) return "EDGE_PATCH_UNSUPPORTED";
            var surface = water.GetSurfaceData(out var waterWriter);
            var map = objects.GetReusedOwnerMap(out var mapWriter);
            if (!surface.isCreated || !surface.hasDepths || !map.IsCreated ||
                !NativePlacementSurface.UsableGrid(surface.resolution, surface.scale, surface.offset, surface.depths.Length))
                return "EDGE_SOURCE_UNAVAILABLE";
            if (!waterWriter.IsCompleted || !mapWriter.IsCompleted) return "EDGE_SOURCE_BUSY";
            waterWriter.Complete(); mapWriter.Complete();
            if (owner is { } definedOwner && map.ContainsKey(definedOwner)) return "ATTACHED_EDGE_OWNER_REUSED";
            var orderSource = liveEdges.GetBuildOrder();
            if (!orderSource.IsCreated) return "EDGE_SOURCE_UNAVAILABLE";
            buildOrder = orderSource.value;
            return null;
        }

        private void StageNodes(IReadOnlyCollection<RoadNodeCommands.Draft> drafts, bool includeUpgrades, Func<bool> isCurrent)
        {
            var entities = world.EntityManager;
            var archetype = NativeEntityArchetypes.Create(entities, new[] { ComponentType.ReadWrite<Disabled>(), ComponentType.ReadWrite<RoadEdgeNode>(),
                ComponentType.ReadWrite<NetNode>(), ComponentType.ReadWrite<PrefabRef>(), ComponentType.ReadWrite<Temp>(), ComponentType.ReadWrite<Updated>() });
            nodes = new Entity[drafts.Count];
            ownedNodes = NativeEntityBatch.ForDefinitions(world, drafts.Count);
            int i = 0;
            foreach (var draft in drafts)
            {
                if (!isCurrent() || draft.Node is not { } node || draft.Temp is not { } temp ||
                    !math.all(math.isfinite(node.m_Position)) || !math.all(math.isfinite(node.m_Rotation.value)) ||
                    draft.Elevation is { } elevation && !math.all(math.isfinite(elevation.m_Elevation)))
                    throw new InvalidOperationException("EDGE_GRAPH_UNSUPPORTED");
                var entity = ownedNodes.Create(i, archetype);
                nodes[i++] = entity;
                entities.SetComponentData(entity, node);
                entities.SetComponentData(entity, new PrefabRef { m_Prefab = draft.Prefab });
                entities.SetComponentData(entity, temp);
                if (draft.Elevation is { } height) entities.AddComponentData(entity, height);
                if (includeUpgrades && draft.Upgrade is { } upgrade) entities.AddComponentData(entity, upgrade);
                if (draft.Owner is { } owner) entities.AddComponentData(entity, owner);
                if (draft.LocalConnect) entities.AddComponent<LocalConnect>(entity);
                if (draft.Standalone) entities.AddComponent<Standalone>(entity);
            }
        }

        private EntityCommandBuffer Generate(Entity[] definitions, ToolSystem tools, TerrainSystem terrain, WaterSystem water,
            GenerateObjectsSystem objects, uint buildOrder)
        {
            producer!.Instance.Run(definitions, nodes!, output!.Instance, tools, terrain, water, objects, buildOrder);
            return output.Instance.Read();
        }

        private static Dictionary<Entity, Edge>? AdmitGraph(EntityManager entities, List<RoadNodeCommands.Draft> drafts, CoursePos[] points)
        {
            var originals = new HashSet<Entity>();
            foreach (var draft in drafts)
            {
                if (draft.LocalConnect || entities.HasComponent<LocalConnectData>(draft.Prefab) || draft.Node is not { } node ||
                    !math.all(math.isfinite(node.m_Rotation.value)) ||
                    draft.Elevation is { } elevation && !math.all(math.isfinite(elevation.m_Elevation))) return null;
                var original = draft.Temp!.Value.m_Original;
                if (original != Entity.Null && entities.HasComponent<NetNode>(original)) originals.Add(original);
                else if (original != Entity.Null &&
                    !RoadMidEdgeAnchor.MatchReplacement(points[0], draft.Temp.Value, node.m_Position) &&
                    !RoadMidEdgeAnchor.MatchReplacement(points[points.Length - 1], draft.Temp.Value, node.m_Position)) return null;
            }
            var edges = new Dictionary<Entity, Edge>();
            foreach (var node in originals)
            {
                if (!NativeEntityRead.Published(entities, node) || !entities.TryGetBuffer<ConnectedEdge>(node, true, out var links) ||
                    links.Length > 8) return null;
                foreach (var link in links)
                {
                    if (!NativeEntityRead.Published(entities, link.m_Edge) || !entities.TryGetComponent<Edge>(link.m_Edge, out var edge) ||
                        edge.m_Start != node && edge.m_End != node) return null;
                    if (!originals.Contains(edge.m_Start) || !originals.Contains(edge.m_End) || edges.ContainsKey(link.m_Edge)) continue;
                    if (edges.Count == 64 || entities.HasComponent<Owner>(link.m_Edge) ||
                        !entities.HasComponent<BuildOrder>(link.m_Edge) || !entities.HasComponent<PseudoRandomSeed>(link.m_Edge) ||
                        !entities.TryGetComponent<Curve>(link.m_Edge, out var curve) || !math.isfinite(curve.m_Length) || curve.m_Length <= 0 ||
                        !entities.TryGetComponent<PrefabRef>(link.m_Edge, out var prefab) ||
                        !NativePlacementAssets.IsRegisteredEntity(entities, prefab.m_Prefab) ||
                        !entities.TryGetComponent<NetData>(prefab.m_Prefab, out var net) || !net.m_EdgeArchetype.Valid ||
                        !entities.TryGetBuffer<ConnectedNode>(link.m_Edge, true, out var connectedNodes) || connectedNodes.Length > 16 ||
                        entities.TryGetBuffer<SubReplacement>(link.m_Edge, true, out var replacements) && replacements.Length != 0)
                        return null;
                    foreach (var connectedNode in connectedNodes)
                        if (!NativeEntityRead.Published(entities, connectedNode.m_Node) ||
                            !entities.HasComponent<NetNode>(connectedNode.m_Node)) return null;
                    edges.Add(link.m_Edge, edge);
                }
            }
            return edges;
        }

        internal bool Release()
        {
            if (releaseAttempted) return released;
            if (!world.IsCreated || MayHaveReaders) return false;
            releaseAttempted = true;
            if (composition != null && !composition.Release()) return false;
            bool membersActivated = composition?.MembersActivated == true;
            try
            {
                try { producer?.Destroy(); }
                finally
                {
                    try { output?.Destroy(); }
                    finally
                    {
                        if (membersActivated) ownedNodes?.ReleaseSlots();
                        else ownedNodes?.ReleaseBySlot(RequireOwned);
                    }
                }
            }
            catch (Exception) { return false; }
            released = producer?.PhysicalReleased != false && output?.PhysicalReleased != false &&
                (membersActivated ? ownedNodes?.StorageReleased != false : ownedNodes?.ResourcesReleased != false);
            return released;

            void RequireOwned(int slot)
            {
                var entities = world.EntityManager;
                var candidate = ownedNodes!.EntityAt(slot);
                if (entities.Exists(candidate) && (!entities.HasComponent<RoadEdgeNode>(candidate) || !entities.HasComponent<Disabled>(candidate) ||
                    entities.HasComponent<LinkedEntityGroup>(candidate))) throw new InvalidOperationException("EDGE_NODE_RELEASE_UNCONFIRMED");
            }
        }

        internal static UnavailablePreview Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }

    internal struct RoadEdgeNode : IComponentData { }
    internal struct RoadEdgeExcluded : IComponentData { }

    [DisableAutoCreation]
    public sealed partial class RoadEdgeOutput : ModificationBarrier2
    {
        protected override void OnCreate() { base.OnCreate(); Enabled = false; }
        protected override void OnUpdate() => throw new InvalidOperationException("Road edge preview must not play back.");
        internal EntityCommandBuffer Read() => PendingBuffers.Length == 1 && PendingBuffers[0].IsCreated
            ? PendingBuffers[0] : throw new InvalidOperationException("Unexpected road edge buffer.");
    }

    [DisableAutoCreation]
    public sealed partial class RoadEdgeGenerationSystem : GenerateEdgesSystem
    {
        private EntityQuery input, empty;
        private NativeValue<uint> buildOrder;
        private bool armed;
        internal bool MayHaveReaders { get; private set; }

        protected override void OnCreate()
        {
            Enabled = false;
            input = GetEntityQuery(
                new EntityQueryDesc {
                    All = new[] { ComponentType.ReadOnly<RoadNodeInput>(), ComponentType.ReadOnly<Disabled>(),
                        ComponentType.ReadOnly<CreationDefinition>(), ComponentType.ReadOnly<NetCourse>(), ComponentType.ReadOnly<Updated>() },
                    Options = EntityQueryOptions.IncludeDisabledEntities
                },
                new EntityQueryDesc {
                    All = new[] { ComponentType.ReadOnly<RoadEdgeNode>(), ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<NetNode>(),
                        ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Updated>() },
                    Options = EntityQueryOptions.IncludeDisabledEntities
                });
            empty = GetEntityQuery(ComponentType.ReadOnly<RoadEdgeExcluded>());
            buildOrder = new NativeValue<uint>(Allocator.Persistent);
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { if (buildOrder.IsCreated) buildOrder.Dispose(); }

        internal void Run(Entity[] definitions, Entity[] ownedNodes, RoadEdgeOutput output, ToolSystem tools, TerrainSystem terrain,
            WaterSystem water, GenerateObjectsSystem objects, uint order)
        {
            using var members = input.ToEntityArray(Allocator.Temp);
            if (!empty.IsEmpty || members.Length != definitions.Length + ownedNodes.Length || tools.actionMode != GameMode.Game)
                throw new InvalidOperationException("Road edge inputs changed.");
            foreach (var member in members)
                if (Array.IndexOf(definitions, member) < 0 && Array.IndexOf(ownedNodes, member) < 0)
                    throw new InvalidOperationException("Road edge input was not owned.");
            buildOrder.value = order;
            Bind("m_CreatedEdgesQuery", empty);
            Bind("m_DefinitionQuery", input);
            Bind("m_DeletedQuery", empty);
            Bind("m_ToolSystem", tools);
            Bind("m_TerrainSystem", terrain);
            Bind("m_WaterSystem", water);
            Bind("m_GenerateObjectsSystem", objects);
            Bind<ModificationBarrier2>("m_TempEdgesBarrier", output);
            Bind("m_BuildOrder", buildOrder);
            armed = true;
            try { Enabled = true; Update(); }
            finally { Enabled = false; armed = false; }
        }

        protected override void OnUpdate()
        {
            if (!armed) throw new InvalidOperationException("Unexpected road edge update.");
            MayHaveReaders = true;
            base.OnUpdate();
            Dependency.Complete();
            MayHaveReaders = false;
        }

        internal static bool PatchesQualified()
        {
            const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static |
                BindingFlags.Public | BindingFlags.NonPublic;
            var type = typeof(GenerateEdgesSystem);
            var methods = new List<MethodBase>(type.GetMethods(flags));
            foreach (string name in new[] { "CheckNodesJob", "FillOldEdgesJob", "CheckDefinitionsJob", "CollectLocalConnectItemsJob",
                "GenerateEdgesJob", "NodeMapKey", "OldEdgeKey", "LocalConnectItem", "TypeHandle" })
            {
                if (type.GetNestedType(name, BindingFlags.NonPublic) is not { } part) return false;
                methods.AddRange(part.GetMethods(flags));
                methods.AddRange(part.GetConstructors(flags));
            }
            foreach (string name in new[] { "GetReusedOwnerMap", "AddOwnerMapReader" })
            {
                if (typeof(GenerateObjectsSystem).GetMethod(name, BindingFlags.Public | BindingFlags.Instance) is not { } method) return false;
                methods.Add(method);
            }
            return DefinitionProducerPatchProbe.ObserveMethods(methods.ToArray(), type.GetMethod("OnUpdate", flags) != null,
                "ROAD_EDGE_GENERATION", allowMissingHarmony: true).Qualified;
        }

        private void Bind<T>(string name, T value)
        {
            var field = typeof(GenerateEdgesSystem).GetField(name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(T) || field.IsInitOnly)
                throw new InvalidOperationException("Unrecognized road edge ABI.");
            field.SetValue(this, value);
        }
    }
}
