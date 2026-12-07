using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Entities;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Application.Buildings;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Part = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedPartsItem;
using Preview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedComposition;
using Observed = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObserved;
using UnavailablePreview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionUnavailable;
using RoadDefinitionGeometry = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometry;
using RoadDefinitionGeometryObserved = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObserved;
using RoadGeometryUnavailable = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryUnavailable;
using RoadBodyCost = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedRoadBodyCostObserved;
using LanePreview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreview;
using LaneObserved = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewObserved;
using LaneUnavailable = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewUnavailable;
using EdgeValidation = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidation;
using EdgeObserved = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObserved;
using NetNode = Game.Net.Node;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeRoadComposition
    {
        private readonly World world;
        private NativeSystemRegistration<RoadCompositionSystem>? producer;
        private NativeSystemRegistration<RoadCompositionOutput>? output;
        private RoadCompositionPreview? coldPreview;
        private NativeSystemRegistration<RoadNodeAlignmentSystem>? alignment;
        private NativeSystemRegistration<RoadPreviewReferenceSystem>? references;
        private NativeSystemRegistration<RoadGeometrySystem>? geometry;
        private RoadCostSystem? costing;
        private ConstructionPaymentSystem? payment;
        private ConstructionApplyOutput? applyOutput;
        private RoadApplyTriggerSink? applyTriggers;
        private RoadNetApplySystem? netApply;
        private ActivationStage activation;
        private Entity[]? edges;
        private NativeEntityBatch? ownedEdges;
        private Entity[]? boundaryEdges;
        private List<Entity>? preparedLanes;
        private bool releaseAttempted;

        internal NativeRoadComposition(World world) { this.world = world; }
        internal bool ChargeConfirmed => payment?.ChargeConfirmed == true;
        internal bool MayHaveReaders => producer?.Instance.MayHaveReaders == true || coldPreview?.MayHaveReaders == true ||
            alignment?.Instance.MayHaveReaders == true ||
            references?.Instance.MayHaveReaders == true ||
            geometry?.Instance.MayHaveReaders == true || costing?.MayHaveReaders == true || payment?.NativeWorkMayReadSource == true ||
            netApply?.NativeWorkMayReadSource == true;

        internal Preview Read(List<RoadEdgeCommands.Draft> drafts, List<RoadNodeCommands.Draft> nodeDrafts, Entity[] ownedNodes, Entity[] path,
            Dictionary<Entity, Entity> originalNodes, bool splitsExistingEdge,
            TerrainSystem terrain, RoadDefinitionQueryV14 query, Func<bool> isCurrent, Action<RoadCandidateGraph>? remember)
        {
            if (!isCurrent() || world.GetExistingSystemManaged<RoadCompositionSystem>() != null ||
                world.GetExistingSystemManaged<RoadCompositionOutput>() != null ||
                world.GetExistingSystemManaged<CityConfigurationSystem>() is not { } city)
                return Unavailable("COMPOSITION_SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            if (!AdmitGraph(entities, drafts, ownedNodes, path, originalNodes, out var boundary))
                return Unavailable("COMPOSITION_GRAPH_UNSUPPORTED");
            HashSet<Entity>? connectedNodes = null;
            foreach (var draft in drafts)
                if (draft.Connections is not { } rows || rows.Length != 0 &&
                    !RoadEdgeCommands.BindConnections(rows, draft.Edge!.Value, connectedNodes ??= new HashSet<Entity>(ownedNodes), originalNodes))
                    return Unavailable("COMPOSITION_GRAPH_UNSUPPORTED");
            bool hasMiddleConnections = connectedNodes != null;

            if (Begin(isCurrent) is { } reason) return Unavailable(reason);
            var pathEdges = new Entity[path.Length - 1];
            StageGraph(entities, drafts, ownedNodes, isCurrent, path, pathEdges);
            if (boundary.Count != 0 || splitsExistingEdge)
                InstallBoundary(entities, drafts, originalNodes, boundary, splitsExistingEdge);
            if (!isCurrent()) return Unavailable("COMPOSITION_SOURCE_UNAVAILABLE");
            var widths = new Dictionary<Entity, (float Width, bool Node)>();
            if (Select(city) is { } selectionFailure)
            {
                // The edge decoder already verifies both pieces against the same native source.
                bool isolatedSplit = splitsExistingEdge && pathEdges.Length == 1 && originalNodes.Count == 2 &&
                    RoadEdgeCommands.IsSinglePrefabSplit(drafts);
                if (selectionFailure != "COMPOSITION_NOT_INITIALIZED" || boundary.Count != 0 || hasMiddleConnections ||
                    drafts.Count == 0 || (splitsExistingEdge ? !isolatedSplit : originalNodes.Count != 0))
                    return Unavailable(selectionFailure);
                var prefab = drafts[0].Prefab;
                foreach (var draft in drafts)
                    if (draft.Prefab != prefab || draft.Upgrade.HasValue ||
                        draft.OriginalEdge != Entity.Null && (!isolatedSplit || !draft.Replacement.HasValue))
                        return Unavailable(selectionFailure);
                coldPreview = new RoadCompositionPreview(world);
                try
                {
                    if (!coldPreview.Prepare(output!.Instance.BorrowPending(), prefab, edges!, isCurrent, widths, preparePublication: remember != null))
                        return Unavailable("COMPOSITION_OUTPUT_UNCONFIRMED");
                }
                catch (Exception) { return Unavailable("COMPOSITION_OUTPUT_UNCONFIRMED"); }
            }

            var parts = new List<Part>(pathEdges.Length);
            foreach (var pathEdge in pathEdges)
            {
                if ((entities.GetComponentData<Temp>(pathEdge).m_Flags & TempFlags.Cancel) != 0)
                    return Unavailable("COMPOSITION_OUTPUT_UNCONFIRMED");
                var value = entities.GetComponentData<Composition>(pathEdge);
                if (!TryWidth(entities, widths, value.m_Edge, false, out var edgeWidth) ||
                    !TryWidth(entities, widths, value.m_StartNode, true, out var startWidth) ||
                    !TryWidth(entities, widths, value.m_EndNode, true, out var endWidth)) return Unavailable("COMPOSITION_OUTPUT_UNCONFIRMED");
                parts.Add(new Part { EdgeWidth = edgeWidth, StartWidth = startWidth, EndWidth = endWidth });
            }
            var observed = new Observed { Kind = "observed", Parts = parts };
            if (PlacementDefinitionReadBroker.IncludesCost(query))
            {
                RoadBodyCost? body = null;
                try { observed.ConstructionQuote = NativeRoadQuote.Read(world, edges!, drafts, ownedNodes, originalNodes.Keys,
                    pathEdges, () => isCurrent() && RunCost(ownedNodes, edges!), out body); }
                catch (Exception) { observed.ConstructionQuote = NativeRoadQuote.Unavailable("QUOTE_VALUE_UNCONFIRMED"); }
                if (costing?.MayHaveReaders == true) return Unavailable("COMPOSITION_OUTPUT_UNCONFIRMED");
                try { observed.RoadBodyCost = body ?? NativeRoadBodyCost.Read(entities, pathEdges); }
                catch (Exception) { observed.RoadBodyCost = NativeRoadBodyCost.Unavailable("COST_VALUE_UNCONFIRMED"); }
            }
            if (PlacementDefinitionReadBroker.IncludesGeometry(query))
            {
                try { observed.Geometry = ReadGeometry(terrain, drafts, ownedNodes, pathEdges, originalNodes, widths,
                    boundary, query, isCurrent, hasMiddleConnections); }
                catch (Exception) { observed.Geometry = RoadGeometrySystem.Unavailable("GEOMETRY_OUTPUT_UNCONFIRMED"); }
            }
            if (remember != null && observed.Geometry is RoadDefinitionGeometryObserved { LanePreview: LaneObserved })
            {
                // The preview supplies lane geometry for candidate comparison.
                // Published roads get their actual lanes from the stock update.
                remember(new RoadCandidateGraph(this, world, ownedNodes, edges!, pathEdges, nodeDrafts, drafts));
            }
            return observed;
        }

        internal RoadCandidateGraph PrepareOwnedPoint(Entity[] nodes, IReadOnlyList<RoadNodeCommands.Draft> drafts,
            BuildingRootValidation.AttachmentOwner owner, Func<bool> isCurrent)
        {
            var entities = world.EntityManager;
            if (!isCurrent() || !owner.Matches(entities) ||
                !entities.TryGetComponent<Owner>(nodes[0], out var link) || link.m_Owner != Entity.Null)
                throw new InvalidOperationException("BUILDING_ATTACHMENT_OWNER_UNCONFIRMED");
            entities.SetComponentData(nodes[0], new Owner(owner.Direct));
            entities.AddBuffer<ConnectedEdge>(nodes[0]);
            AlignAttachedNodes(nodes, isCurrent, drafts);
            var empty = Array.Empty<Entity>();
            if (!NativeRoadQuote.ConfirmOwnedPointCost(entities, nodes[0], () => isCurrent() && RunCost(nodes, empty)))
                throw new InvalidOperationException("BUILDING_ATTACHMENT_COST_UNCONFIRMED");
            var prepared = new RoadCandidateGraph(this, world, nodes, empty, empty, drafts, Array.Empty<RoadEdgeCommands.Draft>(),
                attachmentOwner: owner.Direct);
            if (prepared.PrepareAttachedMembers() is { } reason) throw new InvalidOperationException(reason);
            return prepared;
        }

        internal AttachedObservation ReadAttached(IReadOnlyList<RoadEdgeCommands.Draft> drafts,
            Entity[] nodes, BuildingRootValidation.AttachmentOwner ownerBinding, OwnerDefinition owner, Func<bool> isCurrent, bool includeLanes,
            bool includeCost, IReadOnlyList<RoadNodeCommands.Draft>? prepare, FixedUpgradeAreaPlacement? jointAreas)
        {
            if (!isCurrent() || world.GetExistingSystemManaged<RoadPreviewReferenceSystem>() != null ||
                world.GetExistingSystemManaged<CityConfigurationSystem>() is not { } city)
                throw new InvalidOperationException("ATTACHED_COMPOSITION_SOURCE_UNAVAILABLE");
            var entities = world.EntityManager;
            if (Begin(isCurrent) is { } reason) throw new InvalidOperationException(reason);
            if (!isCurrent()) throw new InvalidOperationException("ATTACHED_COMPOSITION_SOURCE_UNAVAILABLE");
            if (!ValidAttachedTopology(drafts, nodes, owner) ||
                !AdmitGraph(entities, drafts, nodes, Array.Empty<Entity>(), new Dictionary<Entity, Entity>(), out _))
                throw new InvalidOperationException("ATTACHED_COMPOSITION_GRAPH_UNSUPPORTED");
            var direct = ownerBinding.Direct;
            int connections = StageAttachedReferences(drafts, nodes, ownerBinding, isCurrent);
            AlignAttachedNodes(nodes, isCurrent, prepare);
            if (!isCurrent()) throw new InvalidOperationException("ATTACHED_COMPOSITION_SOURCE_UNAVAILABLE");
            if (Select(city) != null) throw new InvalidOperationException("COMPOSITION_NOT_INITIALIZED");
            if (!isCurrent()) throw new InvalidOperationException("ATTACHED_COMPOSITION_SOURCE_UNAVAILABLE");
            var widths = new Dictionary<Entity, (float Width, bool Node)>();
            var parts = new List<(float Edge, float Start, float End)>(edges!.Length);
            foreach (var entity in edges)
            {
                var asset = entities.GetComponentData<PrefabRef>(entity).m_Prefab;
                var temp = entities.GetComponentData<Temp>(entity);
                var selected = entities.GetComponentData<Composition>(entity);
                if ((temp.m_Flags & (TempFlags.Cancel | TempFlags.Delete)) != 0 ||
                    !HasSource(selected.m_Edge) || !HasSource(selected.m_StartNode) || !HasSource(selected.m_EndNode) ||
                    !TryWidth(entities, widths, selected.m_Edge, false, out var edgeWidth) ||
                    !TryWidth(entities, widths, selected.m_StartNode, true, out var startWidth) ||
                    !TryWidth(entities, widths, selected.m_EndNode, true, out var endWidth))
                    throw new InvalidOperationException("COMPOSITION_OUTPUT_UNCONFIRMED");
                parts.Add((edgeWidth, startWidth, endWidth));

                bool HasSource(Entity item) => entities.TryGetComponent<PrefabRef>(item, out var source) && source.m_Prefab == asset;
            }
            var terrain = world.GetExistingSystemManaged<TerrainSystem>();
            var bounds = RunGeometry(terrain, nodes, edges, widths, isCurrent, ownerBinding);
            IReadOnlyList<RoadLaneConnections.Row>? connectionLanes = null;
            List<RoadLaneCommands.Draft>? laneDrafts = null;
            if (bounds is RoadDefinitionGeometryObserved observed && terrain != null)
            {
                observed.EdgeValidation = ReadEdgeValidation(terrain, drafts, edges, isCurrent, owner: ownerBinding, jointAreas: jointAreas);
                if (prepare != null && observed.EdgeValidation is EdgeObserved { Issues: { Count: 0 } } &&
                    CanPrepareAttachedNetwork(entities, direct))
                    laneDrafts = new List<RoadLaneCommands.Draft>();
                if (includeLanes || laneDrafts != null)
                    observed.LanePreview = ReadLanes(terrain, drafts, edges, isCurrent, laneDrafts, out connectionLanes, direct);
            }
            long? cost = null;
            if (includeCost && bounds is RoadDefinitionGeometryObserved && isCurrent())
            {
                try { cost = NativeRoadQuote.ReadAttachedCost(world, nodes, edges, () => RunCost(nodes, edges))?.Net; }
                catch (Exception) when (costing?.MayHaveReaders != true) { }
            }
            RoadCandidateGraph? prepared = null;
            if (prepare != null && laneDrafts != null && cost.HasValue && isCurrent() &&
                bounds is RoadDefinitionGeometryObserved { LanePreview: LaneObserved })
                prepared = PrepareAttachedGraph(direct, nodes, edges, prepare, drafts, laneDrafts);
            return new AttachedObservation(parts, connections, bounds, connectionLanes, cost, prepared);
        }

        internal EdgeValidation ReadAttachedJointValidation(IReadOnlyList<RoadEdgeCommands.Draft> drafts, int newSegments, Entity[] nodes,
            Dictionary<Entity, Entity> originals, BuildingRootValidation.AttachmentOwner owner,
            List<RoadEdgeCommands.ExistingRoadConnection> connections, Func<bool> isCurrent, FixedUpgradeAreaPlacement? jointAreas,
            bool includeCost, IReadOnlyList<RoadNodeCommands.Draft>? prepare, out LinkedLaneObservation? lanes,
            out NativeRoadQuote.AttachedCost? cost, out RoadCandidateGraph? prepared)
        {
            lanes = null;
            cost = null;
            prepared = null;
            var entities = world.EntityManager;
            if (!isCurrent() || world.GetExistingSystemManaged<RoadPreviewReferenceSystem>() != null ||
                !owner.Matches(entities)) return NativeRoadEdgeValidation.Unavailable("EDGE_VALIDATION_SOURCE_UNAVAILABLE");
            if (!AdmitGraph(entities, drafts, nodes, Array.Empty<Entity>(), originals, out var boundary))
                return NativeRoadEdgeValidation.Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");

            StageAttachedReferences(drafts, nodes, owner, isCurrent, originals, boundary);
            if (!isCurrent()) throw new InvalidOperationException("ATTACHED_COMPOSITION_SOURCE_UNAVAILABLE");

            var staged = new Dictionary<Entity, (Entity Candidate, RoadInteriorTopology? Published)>(drafts.Count - newSegments);
            bool publishedTopologyReady = true;
            for (int i = 0; i < drafts.Count; i++)
            {
                var road = drafts[i].OriginalEdge;
                if (road == Entity.Null) continue;
                var snapshot = RoadInteriorTopology.Read(entities, road, entities.GetComponentData<Edge>(road), allowEndRatios: true);
                staged.Add(road, (edges![i], snapshot));
                publishedTopologyReady &= snapshot != null;
            }
            for (int i = 0; i < connections.Count; i++)
            {
                var connection = connections[i];
                var rows = entities.GetBuffer<ConnectedNode>(staged[connection.Road].Candidate, true);
                bool retained = false;
                foreach (var row in rows)
                {
                    if (row.m_Node != connection.StagedNode) continue;
                    if (row.m_CurvePosition != connection.CurvePosition || retained)
                        throw new InvalidOperationException("ATTACHED_NETWORK_REFERENCES_UNCONFIRMED");
                    retained = true;
                }
                connections[i] = connection.WithNativeReference(retained);
            }

            if (!publishedTopologyReady) return NativeRoadEdgeValidation.Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");

            if (world.GetExistingSystemManaged<CityConfigurationSystem>() is not { } city ||
                world.GetExistingSystemManaged<TerrainSystem>() is not { } terrain)
                return NativeRoadEdgeValidation.Unavailable("EDGE_VALIDATION_SOURCE_UNAVAILABLE");
            if (Begin(isCurrent) is { } failure) return NativeRoadEdgeValidation.Unavailable(failure);
            AlignAttachedNodes(nodes, isCurrent);
            if (!isCurrent() || Select(city) != null) return NativeRoadEdgeValidation.Unavailable("EDGE_VALIDATION_OUTPUT_UNCONFIRMED");
            var widths = new Dictionary<Entity, (float Width, bool Node)>();
            foreach (var edge in edges!)
                if (!AdmitWidths(entities.GetComponentData<Composition>(edge)))
                    return NativeRoadEdgeValidation.Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
            for (int i = 0; i < boundary.Count; i++)
                if (!AdmitWidths(boundary[i].Composition) || !boundary[i].CopyGeometry(entities, boundaryEdges![i]))
                    return NativeRoadEdgeValidation.Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");

            var path = new Entity[newSegments];
            Array.Copy(edges!, path, path.Length);
            if (RunGeometry(terrain, nodes, path, widths, isCurrent, owner, originals) is RoadGeometryUnavailable unavailable)
                return NativeRoadEdgeValidation.Unavailable(unavailable.Reason);

            // Geometry consumes private adjacency. Collision checks also need old interior slots
            // for identity exemptions, so copy the verified published rows after the write jobs.
            foreach (var road in staged.Values)
            {
                if (road.Published is not { } topology || !topology.MatchesLive(entities, requireExactOrder: true))
                    return NativeRoadEdgeValidation.Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
                topology.AppendTo(entities.GetBuffer<ConnectedNode>(road.Candidate));
            }
            var validation = ReadEdgeValidation(terrain, drafts, path, isCurrent, originals, boundary, owner, jointAreas);
            if (validation is EdgeObserved { Issues: { Count: 0 } })
            {
                var laneDrafts = prepare != null && includeCost && CanPrepareAttachedNetwork(entities, owner.Direct)
                    ? new List<RoadLaneCommands.Draft>() : null;
                var rebuilt = laneDrafts != null ? new List<RoadLaneCommands.RebuiltLane>() : null;
                lanes = ReadLinkedLanes(terrain, drafts, newSegments, owner.Direct, isCurrent, laneDrafts, rebuilt);
                if (includeCost && lanes is { Connections: not null } && isCurrent() && CoversAttachedNodes(connections))
                {
                    try { cost = NativeRoadQuote.ReadAttachedCost(world, nodes, edges!, () => RunCost(nodes, edges!), originals); }
                    catch (Exception) when (costing?.MayHaveReaders != true) { }
                    if (cost.HasValue && prepare != null && laneDrafts != null && isCurrent() &&
                        CaptureAlignedAttachedNodes(entities, nodes, prepare))
                    {
                        // Carry the rationalized new slots and preserved old ones.
                        // The read-only connection report keeps the original proposal.
                        for (int i = newSegments; i < drafts.Count; i++)
                        {
                            var actual = entities.GetBuffer<ConnectedNode>(edges![i], true);
                            var slots = new ConnectedNode[actual.Length];
                            for (int j = 0; j < slots.Length; j++) slots[j] = actual[j];
                            drafts[i].Connections = slots;
                        }
                        prepared = PrepareAttachedGraph(owner.Direct, nodes, path, prepare, drafts, laneDrafts, rebuilt);
                    }
                }
            }
            return validation;

            bool AdmitWidths(Composition selected) => TryWidth(entities, widths, selected.m_Edge, false, out _) &&
                TryWidth(entities, widths, selected.m_StartNode, true, out _) && TryWidth(entities, widths, selected.m_EndNode, true, out _);
        }

        private bool CanPrepareAttachedNetwork(EntityManager entities, Entity direct) =>
            world.GetExistingSystemManaged<SubNetReferencesSystem>() is { Enabled: true } &&
            world.GetExistingSystemManaged<LaneReferencesSystem>() is { Enabled: true } &&
            entities.TryGetBuffer<Game.Net.SubNet>(direct, true, out var registered) && registered.Length == 0;

        private RoadCandidateGraph? PrepareAttachedGraph(Entity direct, Entity[] nodes, Entity[] path,
            IReadOnlyList<RoadNodeCommands.Draft> nodeDrafts, IReadOnlyList<RoadEdgeCommands.Draft> drafts,
            List<RoadLaneCommands.Draft> laneDrafts, List<RoadLaneCommands.RebuiltLane>? rebuilt = null)
        {
            if (!FreshBuildOrder(path)) return null;
            preparedLanes = new List<Entity>(laneDrafts.Count);
            var candidate = new RoadCandidateGraph(this, world, nodes, edges!, path, nodeDrafts, drafts, laneDrafts, preparedLanes, direct);
            if (candidate.PrepareAttachedMembers() != null) return null;
            AttachmentRegistration = AttachedRoadRegistration.Create(candidate, laneDrafts, rebuilt);
            return AttachmentRegistration != null ? candidate : null;
        }

        internal AttachedRoadRegistration? AttachmentRegistration { get; private set; }

        private static bool CaptureAlignedAttachedNodes(EntityManager entities, Entity[] nodes, IReadOnlyList<RoadNodeCommands.Draft> drafts)
        {
            if (nodes.Length != drafts.Count) return false;
            for (int i = 0; i < nodes.Length; i++)
            {
                var adjusted = entities.GetComponentData<NetNode>(nodes[i]);
                var original = drafts[i].Temp!.Value.m_Original;
                if (original != Entity.Null &&
                    (!entities.TryGetComponent<NetNode>(original, out var live) || !adjusted.Equals(live))) return false;
                drafts[i].Node = adjusted;
            }
            return true;
        }

        private static bool CoversAttachedNodes(IReadOnlyList<RoadEdgeCommands.ExistingRoadConnection> connections)
        {
            var unmatched = new HashSet<Entity>();
            foreach (var connection in connections) unmatched.Add(connection.StagedNode);
            foreach (var connection in connections)
                if (connection.NativeReferenceRetained == true) unmatched.Remove(connection.StagedNode);
            return connections.Count != 0 && unmatched.Count == 0;
        }

        private LinkedLaneObservation ReadLinkedLanes(TerrainSystem terrain, IReadOnlyList<RoadEdgeCommands.Draft> drafts,
            int newSegments, Entity building, Func<bool> isCurrent, List<RoadLaneCommands.Draft>? preparation,
            List<RoadLaneCommands.RebuiltLane>? rebuilt)
        {
            LanePreview preview;
            IReadOnlyList<RoadLaneConnections.Row>? rows;
            int retained;
            try
            {
                preview = NativeRoadLanePreview.Read(geometry!.Instance, terrain, drafts, edges!, edges!, isCurrent, preparation,
                    out rows, out retained, building, linked: true, rebuilt: rebuilt);
            }
            catch (Exception) { return new("LANE_OUTPUT_UNCONFIRMED"); }
            if (preview is LaneUnavailable unavailable) return new(unavailable.Reason);
            var connections = new List<LinkedLaneConnection>();
            var entities = world.EntityManager;
            if (rows != null) foreach (var row in rows)
            {
                if (row.Edge < newSegments || row.Existing) continue;
                float3? markerPosition = null;
                if (row.Marker != Entity.Null)
                {
                    if (NativeEntityRead.Published(entities, row.Marker)) continue;
                    var pose = entities.GetComponentData<NetNode>(row.Marker).m_Position;
                    if (!math.all(math.isfinite(pose)) || !math.all(math.abs(pose) <= 2000000f)) return new("LANE_OUTPUT_UNCONFIRMED");
                    markerPosition = pose;
                }
                else if (row.Neighbor < 0 || row.Neighbor >= newSegments) return new("LANE_OUTPUT_UNCONFIRMED");
                if (row.Uses.Count == 0) return new("LANE_OUTPUT_UNCONFIRMED");
                connections.Add(new(drafts[row.Edge].OriginalEdge, row, markerPosition));
            }
            return new(retained, connections);
        }

        internal readonly struct LinkedLaneObservation
        {
            internal readonly int Retained;
            internal readonly List<LinkedLaneConnection>? Connections;
            internal readonly string? Failure;
            internal LinkedLaneObservation(int retained, List<LinkedLaneConnection> connections)
            { Retained = retained; Connections = connections; Failure = null; }
            internal LinkedLaneObservation(string failure) { Retained = 0; Connections = null; Failure = failure; }
        }

        internal readonly struct LinkedLaneConnection
        {
            internal readonly Entity Road;
            internal readonly RoadLaneConnections.Row Row;
            internal readonly float3? MarkerPosition;
            internal LinkedLaneConnection(Entity road, RoadLaneConnections.Row row, float3? markerPosition)
            { Road = road; Row = row; MarkerPosition = markerPosition; }
        }

        private void AlignAttachedNodes(Entity[] nodes, Func<bool> isCurrent, IReadOnlyList<RoadNodeCommands.Draft>? prepare = null)
        {
            if (!isCurrent() || alignment != null || world.GetExistingSystemManaged<RoadNodeAlignmentSystem>() != null)
                throw new InvalidOperationException("ATTACHED_COMPOSITION_SOURCE_UNAVAILABLE");
            alignment = new NativeSystemRegistration<RoadNodeAlignmentSystem>(world, new RoadNodeAlignmentSystem());
            alignment.Add();
            alignment.Instance.Run(nodes);
            var entities = world.EntityManager;
            for (int i = 0; i < nodes.Length; i++)
            {
                var adjusted = entities.GetComponentData<NetNode>(nodes[i]);
                if (!math.all(math.isfinite(adjusted.m_Position)) || !math.all(math.isfinite(adjusted.m_Rotation.value)))
                    throw new InvalidOperationException("ATTACHED_NODE_ALIGNMENT_UNCONFIRMED");
                if (prepare != null) prepare[i].Node = adjusted;
            }
        }

        private int StageAttachedReferences(IReadOnlyList<RoadEdgeCommands.Draft> drafts, Entity[] nodes,
            BuildingRootValidation.AttachmentOwner owner, Func<bool> isCurrent, Dictionary<Entity, Entity>? originals = null,
            List<RoadBoundaryEdge>? boundary = null)
        {
            var entities = world.EntityManager;
            if (!isCurrent() || !owner.Matches(entities)) throw new InvalidOperationException("ATTACHED_COMPOSITION_OWNER_UNAVAILABLE");
            HashSet<Entity>? localNodes = null;
            if (originals != null)
            {
                localNodes = new HashSet<Entity>(nodes);
                localNodes.ExceptWith(originals.Values);
            }
            StageGraph(entities, drafts, nodes, isCurrent, attachedLocalNodes: localNodes);
            if (boundary is { Count: > 0 }) InstallBoundary(entities, drafts, originals!, boundary, splitsExistingEdge: false);

            // FindOwnersSystem2 resolves the direct owner before native references and node alignment.
            foreach (var node in nodes)
            {
                if (localNodes != null && !localNodes.Contains(node)) continue;
                if (!entities.TryGetComponent<Owner>(node, out var link) || link.m_Owner != Entity.Null)
                    throw new InvalidOperationException("ATTACHED_COMPOSITION_OWNER_UNAVAILABLE");
                entities.SetComponentData(node, new Owner(owner.Direct));
            }
            for (int i = 0; i < edges!.Length; i++)
                if (drafts[i].Owner.HasValue) entities.SetComponentData(edges[i], new Owner(owner.Direct));

            references = new NativeSystemRegistration<RoadPreviewReferenceSystem>(world, new RoadPreviewReferenceSystem());
            references.Add();
            if (!isCurrent()) throw new InvalidOperationException("ATTACHED_COMPOSITION_SOURCE_UNAVAILABLE");
            references.Instance.Run(edges);
            return RequireReciprocalLinks(entities, nodes, edges, boundary?.Count ?? 0);
        }

        internal readonly struct AttachedObservation
        {
            internal readonly IReadOnlyList<(float Edge, float Start, float End)> Parts;
            internal readonly int Connections;
            internal readonly RoadDefinitionGeometry Geometry;
            internal readonly IReadOnlyList<RoadLaneConnections.Row>? ConnectionLanes;
            internal readonly long? Cost;
            internal readonly RoadCandidateGraph? Prepared;

            internal AttachedObservation(IReadOnlyList<(float Edge, float Start, float End)> parts, int connections, RoadDefinitionGeometry geometry,
                IReadOnlyList<RoadLaneConnections.Row>? connectionLanes, long? cost, RoadCandidateGraph? prepared)
            { Parts = parts; Connections = connections; Geometry = geometry; ConnectionLanes = connectionLanes; Cost = cost; Prepared = prepared; }
        }

        private static int RequireReciprocalLinks(EntityManager entities, Entity[] nodes, Entity[] edges, int boundaryLinks)
        {
            var owned = new HashSet<Entity>(nodes);
            int connections = 0, nodeLinks = 0;
            foreach (var node in nodes) nodeLinks += entities.GetBuffer<ConnectedEdge>(node, true).Length;
            foreach (var entity in edges)
            {
                var edge = entities.GetComponentData<Edge>(entity);
                RequireLink(edge.m_Start, entity);
                RequireLink(edge.m_End, entity);
                foreach (var point in entities.GetBuffer<ConnectedNode>(entity, true))
                {
                    if (!math.isfinite(point.m_CurvePosition) || point.m_CurvePosition is < 0f or > 1f ||
                        point.m_Node == edge.m_Start || point.m_Node == edge.m_End) throw Unconfirmed();
                    RequireLink(point.m_Node, entity);
                    connections++;
                }
            }
            if (nodeLinks != 2 * edges.Length + connections + boundaryLinks) throw Unconfirmed();
            return connections;

            void RequireLink(Entity node, Entity edge)
            {
                if (!owned.Contains(node)) throw Unconfirmed();
                foreach (var link in entities.GetBuffer<ConnectedEdge>(node, true))
                    if (link.m_Edge == edge) return;
                throw Unconfirmed();
            }

            InvalidOperationException Unconfirmed() => new("ATTACHED_NETWORK_REFERENCES_UNCONFIRMED");
        }

        internal static bool ValidAttachedTopology(IReadOnlyCollection<RoadEdgeCommands.Draft> drafts, Entity[] nodes, OwnerDefinition owner)
        {
            if (drafts.Count == 0 || nodes.Length == 0) return false;
            var owned = new HashSet<Entity>(nodes);
            if (owned.Count != nodes.Length || owned.Contains(Entity.Null)) return false;
            foreach (var draft in drafts)
            {
                if (draft.OutsideConnection || draft.Edge is not { } edge || edge.m_Start == edge.m_End ||
                    !owned.Contains(edge.m_Start) || !owned.Contains(edge.m_End) ||
                    draft.Temp is not { } temp || temp.m_Original != Entity.Null || (temp.m_Flags & TempFlags.Create) == 0 ||
                    draft.Owner is not { } link || link.m_Owner != Entity.Null || draft.DefinitionOwner is not { } defined ||
                    !defined.Equals(owner) || draft.Connections == null) return false;
                foreach (var connection in draft.Connections)
                    if (!owned.Contains(connection.m_Node) || connection.m_Node == edge.m_Start || connection.m_Node == edge.m_End) return false;
            }
            return true;
        }

        private string? Begin(Func<bool> isCurrent)
        {
            if (!isCurrent() || producer != null || output != null || world.GetExistingSystemManaged<RoadCompositionSystem>() != null ||
                world.GetExistingSystemManaged<RoadCompositionOutput>() != null) return "COMPOSITION_SOURCE_UNAVAILABLE";
            output = new NativeSystemRegistration<RoadCompositionOutput>(world, new RoadCompositionOutput());
            output.Add();
            producer = new NativeSystemRegistration<RoadCompositionSystem>(world, new RoadCompositionSystem());
            producer.Add();
            if (!isCurrent()) return "COMPOSITION_SOURCE_UNAVAILABLE";
            return CompositionSelectionPatchProbe.Observe(allowMissingHarmony: true).Qualified ? null : "COMPOSITION_PATCH_UNSUPPORTED";
        }

        private void StageGraph(EntityManager entities, IReadOnlyCollection<RoadEdgeCommands.Draft> drafts, Entity[] nodes,
            Func<bool> isCurrent, Entity[]? path = null, Entity[]? pathEdges = null, bool includeInterior = true,
            HashSet<Entity>? attachedLocalNodes = null)
        {
            foreach (var node in nodes)
            {
                // Private adjacency includes all continuations. Avoid a second traversal of original links.
                var temp = entities.GetComponentData<Temp>(node);
                if (temp.m_Original != Entity.Null && entities.HasBuffer<ConnectedEdge>(temp.m_Original))
                {
                    temp.m_Original = Entity.Null;
                    entities.SetComponentData(node, temp);
                }
                entities.AddBuffer<ConnectedEdge>(node);
            }
            edges = new Entity[drafts.Count];
            ownedEdges = NativeEntityBatch.ForDefinitions(world, drafts.Count);
            var types = new List<ComponentType>(10) { ComponentType.ReadWrite<Disabled>(), ComponentType.ReadWrite<RoadCompositionInput>(),
                ComponentType.ReadWrite<Updated>(), ComponentType.ReadWrite<Edge>(), ComponentType.ReadWrite<Curve>(),
                ComponentType.ReadWrite<PrefabRef>(), ComponentType.ReadWrite<Composition>(), ComponentType.ReadWrite<Temp>() };
            if (path == null)
            {
                types.Add(ComponentType.ReadWrite<ConnectedNode>());
                if (attachedLocalNodes == null) types.Add(ComponentType.ReadWrite<Owner>());
            }
            var archetype = NativeEntityArchetypes.Create(entities, types.ToArray());
            int slot = 0;
            foreach (var draft in drafts)
            {
                if (!isCurrent()) throw new InvalidOperationException("COMPOSITION_SOURCE_UNAVAILABLE");
                var edge = draft.Edge!.Value;
                var entity = ownedEdges.Create(slot, archetype);
                edges[slot++] = entity;
                entities.SetComponentData(entity, edge);
                entities.SetComponentData(entity, draft.Curve!.Value);
                entities.SetComponentData(entity, new PrefabRef { m_Prefab = draft.Prefab });
                entities.SetComponentData(entity, draft.Composition!.Value);
                entities.SetComponentData(entity, draft.Temp!.Value);
                if (draft.Elevation is { } elevation) entities.AddComponentData(entity, elevation);
                if (draft.Upgrade is { } upgrade) entities.AddComponentData(entity, upgrade);
                if (draft.Fixed is { } fixedData) entities.AddComponentData(entity, fixedData);
                if (draft.Aggregate is { } aggregate) entities.AddComponentData(entity, aggregate);
                if (path == null)
                {
                    if (attachedLocalNodes != null && draft.Owner.HasValue) entities.AddComponentData(entity, draft.Owner.Value);
                    var middle = entities.GetBuffer<ConnectedNode>(entity);
                    if (attachedLocalNodes == null) middle.CopyFrom(draft.Connections!);
                    else
                    {
                        // ReferencesSystem updates both sides of a connection. Only the new,
                        // already staged nodes enter that pass. Published slots stay untouched.
                        foreach (var point in draft.Connections!)
                            if (attachedLocalNodes.Contains(point.m_Node)) middle.Add(point);
                        var link = new ConnectedEdge(entity);
                        entities.GetBuffer<ConnectedEdge>(edge.m_Start).Add(link);
                        entities.GetBuffer<ConnectedEdge>(edge.m_End).Add(link);
                    }
                    using var components = draft.Archetype.GetComponentTypes(Allocator.Temp);
                    var surfaceType = TypeManager.GetTypeIndex<SurfaceConnection>();
                    foreach (var component in components)
                        if (component.TypeIndex == surfaceType) { entities.AddComponent<SurfaceConnection>(entity); break; }
                }
                else
                {
                    var link = new ConnectedEdge(entity);
                    entities.GetBuffer<ConnectedEdge>(edge.m_Start).Add(link);
                    entities.GetBuffer<ConnectedEdge>(edge.m_End).Add(link);
                    if (includeInterior && draft.Connections is { Length: > 0 } middle)
                    {
                        entities.AddBuffer<ConnectedNode>(entity).CopyFrom(middle);
                        foreach (var connection in middle) entities.GetBuffer<ConnectedEdge>(connection.m_Node).Add(link);
                    }
                    if (draft.OriginalEdge == Entity.Null)
                        pathEdges![Math.Min(Array.IndexOf(path, edge.m_Start), Array.IndexOf(path, edge.m_End))] = entity;
                }
            }
        }

        private string? Select(CityConfigurationSystem city)
        {
            producer!.Instance.Run(edges!, output!.Instance, city);
            return output.Instance.SelectionFailure;
        }

        private RoadDefinitionGeometry ReadGeometry(TerrainSystem terrain, List<RoadEdgeCommands.Draft> drafts,
            Entity[] nodes, Entity[] path, Dictionary<Entity, Entity> originalNodes,
            Dictionary<Entity, (float Width, bool Node)> widths, List<RoadBoundaryEdge> boundary,
            RoadDefinitionQueryV14 query, Func<bool> isCurrent, bool hasMiddleConnections)
        {
            if (!isCurrent()) return RoadGeometrySystem.Unavailable("GEOMETRY_SOURCE_UNAVAILABLE");
            var entities = world.EntityManager;
            foreach (var original in originalNodes.Keys)
                if (RoadGeometrySystem.HasUncopiedConnections(entities, original))
                    return RoadGeometrySystem.Unavailable("GEOMETRY_GRAPH_UNSUPPORTED");
            for (int i = 0; i < edges!.Length; i++)
            {
                var original = drafts[i].OriginalEdge;
                var edge = edges[i];
                var selected = entities.GetComponentData<Composition>(edge);
                if (drafts[i].OutsideConnection || original != Entity.Null && RoadGeometrySystem.HasUncopiedConnections(entities, original) ||
                    (entities.GetComponentData<Temp>(edge).m_Flags & TempFlags.Cancel) != 0 ||
                    !TryWidth(entities, widths, selected.m_Edge, false, out _) ||
                    !TryWidth(entities, widths, selected.m_StartNode, true, out _) ||
                    !TryWidth(entities, widths, selected.m_EndNode, true, out _))
                    return RoadGeometrySystem.Unavailable("GEOMETRY_GRAPH_UNSUPPORTED");
            }
            for (int i = 0; i < boundary.Count; i++)
            {
                var input = boundary[i];
                var selected = input.Composition;
                if (!TryWidth(entities, widths, selected.m_Edge, false, out _) ||
                    !TryWidth(entities, widths, selected.m_StartNode, true, out _) ||
                    !TryWidth(entities, widths, selected.m_EndNode, true, out _) ||
                    !input.CopyGeometry(entities, boundaryEdges![i]))
                    return RoadGeometrySystem.Unavailable("GEOMETRY_GRAPH_UNSUPPORTED");
            }
            var result = RunGeometry(terrain, nodes, path, widths, isCurrent);
            if (result is not RoadDefinitionGeometryObserved observed) return result;
            if (PlacementDefinitionReadBroker.IncludesLanes(query))
                observed.LanePreview = hasMiddleConnections
                    ? NativeRoadLanePreview.Unavailable("LANE_INPUT_UNSUPPORTED")
                    : ReadLanes(terrain, drafts, path, isCurrent, null, out _);
            if (PlacementDefinitionReadBroker.IncludesEdgeValidation(query))
                observed.EdgeValidation = ReadEdgeValidation(terrain, drafts, path, isCurrent, originalNodes, boundary);
            return result;
        }

        private EdgeValidation ReadEdgeValidation(TerrainSystem terrain, IReadOnlyList<RoadEdgeCommands.Draft> drafts, Entity[] path,
            Func<bool> isCurrent, Dictionary<Entity, Entity>? originalNodes = null, List<RoadBoundaryEdge>? boundary = null,
            BuildingRootValidation.AttachmentOwner owner = default, FixedUpgradeAreaPlacement? jointAreas = null)
        {
            try
            {
                // Validation resolves live originals for collision identity.
                // The private copies must not also appear in that traversal.
                if (boundary != null) RemoveBoundaryLinks(world.EntityManager, boundary);
                return NativeRoadEdgeValidation.Read(geometry!.Instance, terrain, drafts, edges!, path, originalNodes, isCurrent, owner, jointAreas);
            }
            catch (Exception) { return NativeRoadEdgeValidation.Unavailable("EDGE_VALIDATION_OUTPUT_UNCONFIRMED"); }
        }

        private LanePreview ReadLanes(TerrainSystem terrain, IReadOnlyList<RoadEdgeCommands.Draft> drafts,
            Entity[] path, Func<bool> isCurrent, List<RoadLaneCommands.Draft>? preparation,
            out IReadOnlyList<RoadLaneConnections.Row>? connectionRows, Entity building = default)
        {
            try { return NativeRoadLanePreview.Read(geometry!.Instance, terrain, drafts, edges!, path, isCurrent, preparation, out connectionRows, out _, building); }
            catch (Exception)
            {
                connectionRows = null;
                return NativeRoadLanePreview.Unavailable("LANE_OUTPUT_UNCONFIRMED");
            }
        }

        private RoadDefinitionGeometry RunGeometry(TerrainSystem? terrain, Entity[] nodes, Entity[] path,
            Dictionary<Entity, (float Width, bool Node)> widths, Func<bool> isCurrent, BuildingRootValidation.AttachmentOwner owner = default,
            Dictionary<Entity, Entity>? originals = null)
        {
            if (!isCurrent() || terrain == null || !ReferenceEquals(world.GetExistingSystemManaged<TerrainSystem>(), terrain) ||
                geometry != null || world.GetExistingSystemManaged<RoadGeometrySystem>() != null)
                return RoadGeometrySystem.Unavailable("GEOMETRY_SOURCE_UNAVAILABLE");

            geometry = new NativeSystemRegistration<RoadGeometrySystem>(world, new RoadGeometrySystem());
            try { geometry.Add(); }
            catch (Exception) { return RoadGeometrySystem.Unavailable("GEOMETRY_SOURCE_UNAVAILABLE"); }
            if (!isCurrent() || !ReferenceEquals(world.GetExistingSystemManaged<TerrainSystem>(), terrain) ||
                !NativePlacementSurface.TerrainReady(terrain.GetHeightData(false)))
                return RoadGeometrySystem.Unavailable("GEOMETRY_SOURCE_UNAVAILABLE");
            if (!NodeGeometryPatchProbe.Observe(allowMissingHarmony: true).Qualified)
                return RoadGeometrySystem.Unavailable("GEOMETRY_PATCH_UNSUPPORTED");

            var entities = world.EntityManager;
            if (!RoadGeometrySystem.AdmitBuffers(entities, widths) ||
                owner.Direct != Entity.Null && !AdmitAttachedGeometry(entities, nodes, edges!, owner, widths, originals))
                return RoadGeometrySystem.Unavailable("GEOMETRY_GRAPH_UNSUPPORTED");
            RoadDefinitionGeometry result;
            try { result = geometry.Instance.Run(terrain, edges!, nodes, path); }
            catch (Exception) { return RoadGeometrySystem.Unavailable("GEOMETRY_OUTPUT_UNCONFIRMED"); }
            return isCurrent() ? result : RoadGeometrySystem.Unavailable("GEOMETRY_SOURCE_UNAVAILABLE");
        }

        private bool AdmitAttachedGeometry(EntityManager entities, Entity[] nodes, Entity[] edges, BuildingRootValidation.AttachmentOwner owner,
            Dictionary<Entity, (float Width, bool Node)> widths, Dictionary<Entity, Entity>? originals)
        {
            // The native geometry follows ConnectedEdge, and for pending nodes
            // can follow Temp.Original. At this stage every traversed link must
            // stay inside the preview. Surface shaping and node decorations
            // have their own native producers earlier in the live pipeline.
            if (!owner.Matches(entities) || entities.HasComponent<Edge>(owner.Direct)) return false;
            var ownedEdges = new HashSet<Entity>(edges);
            var ownedNodes = new HashSet<Entity>(nodes);
            if (boundaryEdges != null) ownedEdges.UnionWith(boundaryEdges);
            HashSet<Entity>? copiedNodes = null;
            if (originals != null)
            {
                copiedNodes = new HashSet<Entity>(originals.Values);
                foreach (var original in originals.Keys)
                    if (RoadGeometrySystem.HasUncopiedConnections(entities, original)) return false;
            }
            foreach (var entity in edges)
                if ((!Owned(entity) && !CopiedRoad(entity)) || !entities.TryGetComponent<Edge>(entity, out var edge) ||
                    !ownedNodes.Contains(edge.m_Start) || !ownedNodes.Contains(edge.m_End) || edge.m_Start == edge.m_End ||
                    !entities.TryGetComponent<Composition>(entity, out var composition) ||
                    !Admitted(composition.m_Edge, false) || !Admitted(composition.m_StartNode, true) || !Admitted(composition.m_EndNode, true) ||
                    entities.HasComponent<SurfaceConnection>(entity) || entities.HasComponent<Game.Net.OutsideConnection>(entity) ||
                    entities.TryGetBuffer<Game.Net.SubNet>(entity, true, out var attachments) && attachments.Length != 0) return false;
            foreach (var node in nodes)
            {
                if ((!Owned(node) && copiedNodes?.Contains(node) != true) || !entities.TryGetComponent<PrefabRef>(node, out var prefab) ||
                    entities.TryGetBuffer<Game.Prefabs.SubObject>(prefab.m_Prefab, true, out var decorations) && decorations.Length != 0 ||
                    entities.TryGetBuffer<Game.Objects.SubObject>(node, true, out var children) && children.Length != 0 ||
                    !entities.TryGetBuffer<ConnectedEdge>(node, true, out var links) || links.Length is < 1 or > 8) return false;
                bool endpoint = false;
                foreach (var link in links)
                {
                    if (!ownedEdges.Contains(link.m_Edge)) return false;
                    var edge = entities.GetComponentData<Edge>(link.m_Edge);
                    endpoint |= edge.m_Start == node || edge.m_End == node;
                }
                if (!endpoint && (originals == null || !entities.HasComponent<LocalConnect>(node))) return false;
            }
            return true;

            bool Owned(Entity entity) => entities.TryGetComponent<Owner>(entity, out var actualOwner) && actualOwner.m_Owner == owner.Direct &&
                entities.TryGetComponent<Temp>(entity, out var temp) && RoadEdgeCommands.IsFreshAttachedTemp(temp);
            bool CopiedRoad(Entity entity) => originals != null && !entities.HasComponent<Owner>(entity) &&
                entities.TryGetComponent<Temp>(entity, out var temp) &&
                NativeEntityRead.Published(entities, temp.m_Original) && !RoadGeometrySystem.HasUncopiedConnections(entities, temp.m_Original) &&
                entities.TryGetComponent<Curve>(temp.m_Original, out var original) &&
                entities.TryGetComponent<Curve>(entity, out var staged) && RoadEdgeCommands.MatchesExistingRoad(temp, staged, original);
            bool Admitted(Entity composition, bool node) => widths.TryGetValue(composition, out var value) && value.Node == node;
        }

        internal static bool TryWidth(EntityManager entities, Dictionary<Entity, (float Width, bool Node)> widths,
            Entity composition, bool node, out float width)
        {
            if (widths.TryGetValue(composition, out var previous))
            {
                width = previous.Width;
                return previous.Node == node;
            }
            width = 0f;
            if (!NativeEntityRead.Published(entities, composition) ||
                !entities.TryGetComponent<NetCompositionData>(composition, out var value) ||
                !entities.TryGetComponent<PrefabRef>(composition, out var source) ||
                !NativePlacementAssets.IsRegisteredEntity(entities, source.m_Prefab) ||
                !entities.TryGetBuffer<NetGeometryComposition>(source.m_Prefab, true, out var rows) || rows.Length > 256 ||
                ((value.m_Flags.m_General & CompositionFlags.General.Node) != 0) != node) return false;
            bool found = false;
            foreach (var row in rows)
            {
                if (row.m_Composition != composition) continue;
                if (found || row.m_Mask != value.m_Flags) return false;
                found = true;
            }
            width = value.m_Width;
            if (!found || !ValidWidth(width, node)) return false;
            widths.Add(composition, (width, node));
            return true;
        }

        internal static bool ValidWidth(float width, bool node) =>
            math.isfinite(width) && (node ? width >= 0f : width > 0f) && width <= 2048f;

        private static bool AdmitGraph(EntityManager entities, IReadOnlyCollection<RoadEdgeCommands.Draft> drafts, Entity[] ownedNodes,
            Entity[] path, Dictionary<Entity, Entity> originalNodes, out List<RoadBoundaryEdge> boundary)
        {
            boundary = new List<RoadBoundaryEdge>();
            var oldEdges = new HashSet<Entity>();
            var budget = new RoadCompositionBudget(entities);
            foreach (var draft in drafts)
            {
                if (draft.Composition == null || draft.Edge is not { } edge ||
                    Array.IndexOf(ownedNodes, edge.m_Start) < 0 || Array.IndexOf(ownedNodes, edge.m_End) < 0 ||
                    !budget.Admit(draft.Prefab)) return false;
                if (draft.OriginalEdge != Entity.Null) oldEdges.Add(draft.OriginalEdge);
            }
            foreach (var node in ownedNodes)
            {
                if (!entities.HasComponent<RoadEdgeNode>(node) || !entities.HasComponent<Disabled>(node) ||
                    entities.HasBuffer<ConnectedEdge>(node) ||
                    !entities.TryGetComponent<Temp>(node, out var temp) || !CanIsolateNode(temp) ||
                    temp.m_Original != Entity.Null && entities.HasComponent<Edge>(temp.m_Original) &&
                        entities.HasBuffer<ConnectedEdge>(temp.m_Original) ||
                    !entities.TryGetComponent<PrefabRef>(node, out var prefab) || !budget.Admit(prefab.m_Prefab))
                    return false;
            }
            var contextEdges = new HashSet<Entity>();
            foreach (var pair in originalNodes)
            {
                if (!entities.TryGetBuffer<ConnectedEdge>(pair.Key, true, out var links) || links.Length > 8) return false;
                for (int i = 0; i < links.Length; i++)
                {
                    var entity = links[i].m_Edge;
                    for (int earlier = 0; earlier < i; earlier++)
                        if (links[earlier].m_Edge == entity) return false;
                    if (oldEdges.Contains(entity)) continue;
                    // One-hop continuations may border an affected edge. Every
                    // road at an explicit attachment must instead have a candidate.
                    if (Array.IndexOf(path, pair.Value) >= 0 || boundary.Count == 64 || !contextEdges.Add(entity) ||
                        !RoadBoundaryEdge.TryRead(entities, entity, pair.Key, pair.Value, originalNodes, budget, out var input))
                        return false;
                    boundary.Add(input);
                }
            }
            return budget.Fits(drafts.Count);
        }

        private void InstallBoundary(EntityManager entities, IReadOnlyList<RoadEdgeCommands.Draft> drafts,
            Dictionary<Entity, Entity> originalNodes, List<RoadBoundaryEdge> boundary, bool splitsExistingEdge)
        {
            var copies = IndexCandidateLinks(drafts, edges!, originalNodes.Values);
            boundaryEdges = new Entity[boundary.Count];
            var boundaryNodes = splitsExistingEdge ? null : new HashSet<Entity>();
            for (int i = 0; i < boundary.Count; i++)
            {
                var input = boundary[i];
                var proxy = entities.CreateEntity(ComponentType.ReadWrite<Disabled>(), ComponentType.ReadWrite<RoadCompositionContext>(),
                    ComponentType.ReadWrite<Edge>(), ComponentType.ReadWrite<Curve>(),
                    ComponentType.ReadWrite<PrefabRef>(), ComponentType.ReadWrite<Composition>());
                boundaryEdges[i] = proxy;
                input.Fill(entities, proxy);
                copies.Add((input.Original, input.StagedNode), proxy);
                boundaryNodes?.Add(input.StagedNode);
            }
            foreach (var pair in originalNodes)
            {
                if (boundaryNodes != null && !boundaryNodes.Contains(pair.Value)) continue;
                var original = entities.GetBuffer<ConnectedEdge>(pair.Key, true);
                var staged = entities.GetBuffer<ConnectedEdge>(pair.Value);
                int expected = staged.Length;
                int kept = 0;
                foreach (var connection in staged)
                {
                    var temp = entities.GetComponentData<Temp>(connection.m_Edge);
                    var edge = entities.GetComponentData<Edge>(connection.m_Edge);
                    // Original adjacency only indexes the two endpoint slots.
                    // Middle links here were generated inside this candidate.
                    if (edge.m_Start != pair.Value && edge.m_End != pair.Value ||
                        temp.m_Original == Entity.Null && (temp.m_Flags & TempFlags.Create) != 0)
                        staged[kept++] = connection;
                }
                staged.ResizeUninitialized(kept);
                int candidates = kept;
                foreach (var link in original)
                {
                    var copy = copies[(link.m_Edge, pair.Value)];
                    if (entities.HasComponent<RoadCompositionInput>(copy)) candidates++;
                    staged.Add(new ConnectedEdge(copy));
                }
                if (candidates != expected) throw new InvalidOperationException("Road preview omitted an affected continuation.");
            }
        }

        internal static Dictionary<(Entity Edge, Entity Node), Entity> IndexCandidateLinks(
            IReadOnlyList<RoadEdgeCommands.Draft> drafts, Entity[] proxies, ICollection<Entity> originalNodes)
        {
            // Two split pieces share a new node. Only the two old nodes have
            // a live adjacency slot to replace, each with a different piece.
            var targets = new HashSet<Entity>(originalNodes);
            var copies = new Dictionary<(Entity Edge, Entity Node), Entity>();
            for (int i = 0; i < drafts.Count; i++)
            {
                var draft = drafts[i];
                Entity original = draft.OriginalEdge;
                if (original == Entity.Null) continue;
                var edge = draft.Edge!.Value;
                bool atStart = targets.Contains(edge.m_Start);
                bool atEnd = targets.Contains(edge.m_End);
                if (draft.SplitOriginal != Entity.Null ? atStart == atEnd : !atStart || !atEnd)
                    throw new InvalidOperationException("Road preview cannot bind a candidate to its original adjacency.");
                if (atStart) copies.Add((original, edge.m_Start), proxies[i]);
                if (atEnd) copies.Add((original, edge.m_End), proxies[i]);
            }
            return copies;
        }

        private void RemoveBoundaryLinks(EntityManager entities, List<RoadBoundaryEdge> boundary)
        {
            for (int i = 0; i < boundary.Count; i++)
            {
                var links = entities.GetBuffer<ConnectedEdge>(boundary[i].StagedNode);
                int slot = 0;
                while (slot < links.Length && links[slot].m_Edge != boundaryEdges![i]) slot++;
                if (slot == links.Length) throw new InvalidOperationException("Road preview adjacency changed.");
                links.RemoveAt(slot);
            }
        }

        internal static bool CanIsolateNode(Temp value) =>
            (value.m_Flags & (TempFlags.Cancel | TempFlags.Delete)) == 0 &&
            (value.m_Original == Entity.Null || (value.m_Flags & (TempFlags.Upgrade | TempFlags.Parent)) != (TempFlags.Upgrade | TempFlags.Parent));

        private bool RunCost(Entity[] nodes, Entity[] edges)
        {
            if (costing != null || world.GetExistingSystemManaged<RoadCostSystem>() != null) return false;
            costing = new RoadCostSystem();
            world.AddSystemManaged(costing);
            return ReferenceEquals(world.GetExistingSystemManaged<RoadCostSystem>(), costing) && costing.Run(nodes, edges);
        }

        internal RoadBuiltEdge[]? PublishedEdges { get; private set; }
        internal RoadSplitEvidence[]? PublishedSplits { get; private set; }
        internal bool MembersActivated => activation == ActivationStage.Activated;

        internal string? Apply(RoadCandidateGraph candidate, RoadDefinitionResultV17Observed observation, int cost, Action<Action> applyIfCurrent)
        {
            bool attached = candidate.HasOriginalNodes;
            if (PrepareApply(candidate, attached) is { } rejection) return rejection;
            if (!attached)
                return netApply!.Run(candidate) ?? Publish(candidate, observation, cost, applyIfCurrent);

            string? outcome = "ROAD_APPLY_WRITE_NOT_ADMITTED";
            applyIfCurrent(() => outcome = RunRoadApply(candidate, () => Publish(candidate, observation, cost, write => write())));
            return outcome;
        }

        internal string? RunRoadApply(RoadCandidateGraph candidate, Func<string?> afterCommands)
        {
            try { return netApply!.Run(candidate) ?? afterCommands(); }
            finally
            {
                if (activation == ActivationStage.Staged && netApply is { NativeJoined: true, Scope: { } scope })
                {
                    try { scope.RestoreReferences(world.EntityManager); }
                    catch { activation = ActivationStage.Activating; throw; }
                }
            }
        }

        private string? PrepareApply(RoadCandidateGraph candidate, bool allowOriginals) =>
            OpenApply(edgeOnly: false) ?? netApply!.Prepare(candidate, allowOriginals);

        private string? OpenApply(bool edgeOnly, ConstructionApplyOutput? shared = null)
        {
            if (applyOutput != null || !ReferenceEquals(world.GetExistingSystemManaged<ConstructionApplyOutput>(), shared) ||
                world.GetExistingSystemManaged<RoadApplyTriggerSink>() != null || world.GetExistingSystemManaged<RoadNetApplySystem>() != null)
                return "ROAD_APPLY_SOURCE_UNAVAILABLE";
            if (shared == null)
            {
                applyOutput = new ConstructionApplyOutput();
                world.AddSystemManaged(applyOutput);
            }
            applyTriggers = new RoadApplyTriggerSink();
            world.AddSystemManaged(applyTriggers);
            netApply = new RoadNetApplySystem { EdgeOnly = edgeOnly };
            world.AddSystemManaged(netApply);
            return null;
        }

        internal string? PrepareAttachedApply(RoadCandidateGraph candidate, ConstructionApplyOutput? output = null)
        {
            var unavailable = OpenApply(edgeOnly: false, shared: output) ??
                netApply!.Prepare(candidate, allowOriginals: candidate.HasLinkedAttachment);
            if (unavailable != null) return unavailable;
            // A linked graph is prepared here. Only the submitted operation
            // enters the stock reference job for already-published roads.
            return candidate.HasLinkedAttachment ? null : netApply!.Run(candidate);
        }

        internal bool MatchesAttachedPayment(RoadCandidateGraph candidate, EntityQuery query, Entity root)
        {
            var entities = world.EntityManager;
            if (netApply?.Scope is not { } scope || query.CalculateEntityCount() != candidate.Edges.Count + 1 ||
                !candidate.OwnedPointOnly && !FreshBuildOrder(candidate.Path) || !scope.MatchesRecentState(entities, applied: false)) return false;
            using var actual = query.ToEntityArray(Allocator.Temp);
            int roots = 0;
            foreach (var member in actual)
            {
                if (member == root) { roots++; continue; }
                if (!scope.Members.TryGetValue(member, out var paid) || !entities.HasComponent<Edge>(member) ||
                    !entities.TryGetComponent<Temp>(member, out var temp) || !temp.Equals(paid) || !EligiblePaymentEdge(entities, member) ||
                    (paid.m_Original == Entity.Null
                        ? !entities.TryGetComponent<Owner>(member, out var owner) || owner.m_Owner != root
                        : entities.HasComponent<Owner>(member))) return false;
            }
            return roots == 1;
        }

        internal void PlayAttached(EntityCommandBuffer commands, RoadCandidateGraph candidate, NativeArray<Entity> members)
        {
            var entities = world.EntityManager;
            var scope = netApply!.Scope!;
            if (scope.Originals != null) activation = ActivationStage.Activating;
            commands.Playback(entities);
            RequireApplied(entities, members);
            RetireOriginals(entities, candidate, scope);
        }

        internal void BeginAttachedActivation(NativeArray<Entity> nodes, NativeArray<Entity> edges, NativeArray<Entity> lanes)
        {
            activation = ActivationStage.Activating;
            RemoveMarkers(world.EntityManager, nodes, edges, lanes);
        }

        internal void ConfirmAttachedActivation(RoadCandidateGraph candidate, NativeArray<Entity> members)
        {
            var entities = world.EntityManager;
            ConfirmActivated(entities, members);
            if (!candidate.MatchesPublishedGraph(entities, netApply!.Scope!))
                throw new InvalidOperationException("ROAD_PUBLISHED_PATH_UNCONFIRMED");
        }

        private string? Publish(RoadCandidateGraph candidate, RoadDefinitionResultV17Observed observation, int cost,
            Action<Action> applyIfCurrent)
        {
            if (activation != ActivationStage.Staged ||
                applyOutput is not { PendingCount: 1 } output ||
                netApply?.Scope is not { } scope ||
                !ReferenceEquals(world.GetExistingSystemManaged<ConstructionApplyOutput>(), output) ||
                !ReferenceEquals(candidate.World, world))
                return "ROAD_PAYMENT_NOT_READY";
            if (!FreshBuildOrder(candidate.Path)) return "ROAD_BUILD_ORDER_CHANGED";
            if (!OpenPayment()) return "ROAD_PAYMENT_NOT_READY";
            int newNodes = candidate.Nodes.Count - scope.OriginalNodeCount;
            int newEdges = candidate.Path.Count + 2 * (scope.Splits?.Count ?? 0);
            using var all = new NativeArray<Entity>(newNodes + newEdges + candidate.Lanes.Count, Allocator.Temp);
            var nodes = all.GetSubArray(0, newNodes);
            var edges = all.GetSubArray(nodes.Length, newEdges);
            var lanes = all.GetSubArray(nodes.Length + edges.Length, candidate.Lanes.Count);
            int nodeSlot = 0;
            foreach (var node in candidate.Nodes) if (scope.Destination(node) == node) nodes[nodeSlot++] = node;
            if (nodeSlot != nodes.Length) return "ROAD_APPLY_MEMBERS_CHANGED";
            int edgeSlot = 0;
            foreach (var edge in candidate.Edges) if (scope.Destination(edge) == edge) edges[edgeSlot++] = edge;
            if (edgeSlot != edges.Length) return "ROAD_APPLY_MEMBERS_CHANGED";
            Fill(lanes, candidate.Lanes);
            var failure = payment!.Pay(cost, Verify, applyIfCurrent, () => Activate(output.Borrow(0), candidate, scope, all, nodes, edges, lanes));
            return failure switch
            {
                "TOOL_PAYMENT_OUTPUT_UNAVAILABLE" => "ROAD_PAYMENT_OUTPUT_UNAVAILABLE",
                "TOOL_PAYMENT_NATIVE_UNQUALIFIED" => "ROAD_PAYMENT_NATIVE_UNQUALIFIED",
                "TOOL_PAYMENT_UNCONFIRMED" => "ROAD_PAYMENT_UNCONFIRMED",
                _ => failure,
            };

            string? Verify(EntityQuery query)
            {
                if (!ExactEdges(query, candidate.Edges)) return "ROAD_PAYMENT_MEMBERS_CHANGED";
                if (!scope.MatchesRecentState(world.EntityManager, applied: false)) return "ROAD_APPLY_REFUND_UNCONFIRMED";
                if (coldPreview != null && !coldPreview.CanPublish()) return "ROAD_COMPOSITION_PUBLICATION_UNAVAILABLE";
                string? rejection = NativeRoadQuote.VerifyPreparedCost(candidate, observation, out int current);
                return rejection ?? (current == cost ? null : "ROAD_COST_QUOTE_CHANGED");
            }

            static void Fill(NativeArray<Entity> target, IReadOnlyList<Entity> source)
            {
                for (int i = 0; i < target.Length; i++) target[i] = source[i];
            }
        }

        private bool OpenPayment()
        {
            if (payment != null || world.GetExistingSystemManaged<ConstructionPaymentSystem>() != null) return false;
            payment = new ConstructionPaymentSystem();
            payment.Configure(ComponentType.ReadOnly<RoadCompositionInput>(), ComponentType.ReadOnly<Edge>());
            world.AddSystemManaged(payment);
            return ReferenceEquals(world.GetExistingSystemManaged<ConstructionPaymentSystem>(), payment);
        }

        internal static bool EligiblePaymentEdge(EntityManager entities, Entity edge) =>
            !entities.HasComponent<Warning>(edge) && !entities.HasComponent<Override>(edge) &&
            !entities.HasComponent<Error>(edge) && !entities.HasComponent<Deleted>(edge);

        private bool ExactEdges(EntityQuery query, IReadOnlyList<Entity> expected)
        {
            if (expected.Count is < 1 or > 96 || query.CalculateEntityCount() != expected.Count) return false;
            using var actual = query.ToEntityArray(Allocator.Temp);
            if (actual.Length != expected.Count) return false;
            var owned = new HashSet<Entity>(expected);
            var entities = world.EntityManager;
            foreach (var edge in actual)
                if (!owned.Remove(edge) || !EligiblePaymentEdge(entities, edge)) return false;
            return owned.Count == 0;
        }

        private bool FreshBuildOrder(IReadOnlyList<Entity> path)
        {
            if (world.GetExistingSystemManaged<GenerateEdgesSystem>() is not { } generator) return false;
            var counter = generator.GetBuildOrder();
            if (!counter.IsCreated) return false;
            uint current = counter.value;
            var entities = world.EntityManager;
            using var pending = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<BuildOrder>(), ComponentType.ReadOnly<Temp>() },
                None = new[] { ComponentType.ReadOnly<Deleted>() },
            });
            if (!pending.IsEmpty) return false;
            using var created = entities.CreateEntityQuery(ComponentType.ReadOnly<Edge>(),
                ComponentType.ReadOnly<BuildOrder>(), ComponentType.ReadOnly<Created>());
            if (created.CalculateEntityCount() > 256) return false;
            using var publishedOrders = created.ToComponentDataArray<BuildOrder>(Allocator.Temp);
            foreach (var order in publishedOrders)
                if (order.m_End >= current) return false;
            foreach (var piece in path)
                if (!entities.TryGetComponent<BuildOrder>(piece, out var order) ||
                    order.m_Start < current || order.m_End == uint.MaxValue || order.m_End < order.m_Start) return false;
            return true;
        }

        private void Activate(EntityCommandBuffer native, RoadCandidateGraph candidate, RoadApplyScope scope, NativeArray<Entity> all,
            NativeArray<Entity> nodes, NativeArray<Entity> edges, NativeArray<Entity> lanes)
        {
            var entities = world.EntityManager;
            if (scope.Originals != null || scope.Splits != null) activation = ActivationStage.Activating;
            native.Playback(entities);
            RequireApplied(entities, all);
            // From here on cleanup cannot assume the members still belong to staging.
            activation = ActivationStage.Activating;
            // Keep the raw declarations for the stock modification pipeline.
            // Point the inactive edges at the shared entries before activation.
            coldPreview?.Publish(output!.Instance.BorrowPending());
            RetireOriginals(entities, candidate, scope);
            RemoveMarkers(entities, nodes, edges, lanes);
            entities.RemoveComponent<Disabled>(all);
            ConfirmActivated(entities, all);
            var published = candidate.ReadPublishedPath(entities, scope) ?? throw new InvalidOperationException("ROAD_PUBLISHED_PATH_UNCONFIRMED");
            PublishedSplits = scope.ReadSplitPublication(entities, candidate.Path);
            PublishedEdges = published;
        }

        private static void RetireOriginals(EntityManager entities, RoadCandidateGraph candidate, RoadApplyScope scope)
        {
            if (scope.Originals is not { } originals) return;
            if (!scope.MatchesRecentState(entities, applied: true)) throw new InvalidOperationException("ROAD_APPLY_REFUND_UNCONFIRMED");
            foreach (var pair in originals)
                if (!NativeEntityRead.Published(entities, pair.Key) || !entities.HasComponent<Applied>(pair.Key) ||
                    !entities.HasComponent<Updated>(pair.Key) || !entities.HasComponent<Deleted>(pair.Value) ||
                    !entities.HasComponent<Disabled>(pair.Value) || entities.HasComponent<LinkedEntityGroup>(pair.Value))
                    throw new InvalidOperationException("ROAD_ORIGINAL_UPDATES_UNCONFIRMED");
            if (candidate.HasLinkedAttachment) scope.RemoveRetiredAttachmentLinks(entities, candidate);
            foreach (var edge in candidate.Edges) if (scope.Destination(edge) != edge) entities.DestroyEntity(edge);
            foreach (var node in candidate.Nodes) if (scope.Destination(node) != node) entities.DestroyEntity(node);
        }

        private static void RequireApplied(EntityManager entities, NativeArray<Entity> all)
        {
            foreach (var member in all)
                if (!entities.Exists(member) || !entities.HasComponent<Applied>(member) ||
                    !entities.HasComponent<Created>(member) || !entities.HasComponent<Disabled>(member) ||
                    entities.HasComponent<Temp>(member))
                    throw new InvalidOperationException("ROAD_APPLY_STATE_UNCONFIRMED");
        }

        private static void RemoveMarkers(EntityManager entities, NativeArray<Entity> nodes, NativeArray<Entity> edges, NativeArray<Entity> lanes)
        {
            entities.RemoveComponent<RoadEdgeNode>(nodes);
            var edgeMarkers = new ComponentTypeSet(ComponentType.ReadWrite<RoadCompositionInput>(), ComponentType.ReadWrite<RoadLaneInput>());
            entities.RemoveComponent(edges, in edgeMarkers);
            entities.RemoveComponent<RoadPreparedLane>(lanes);
        }

        private void ConfirmActivated(EntityManager entities, NativeArray<Entity> all)
        {
            foreach (var member in all)
                if (!NativeEntityRead.Published(entities, member) || entities.HasComponent<Disabled>(member))
                    throw new InvalidOperationException("ROAD_ACTIVATION_UNCONFIRMED");
            activation = ActivationStage.Activated;
        }

        internal bool Release()
        {
            if (releaseAttempted || !world.IsCreated || MayHaveReaders) return false;
            releaseAttempted = true;
            bool paymentReleased = NativeRoadCourseSplit.Detach(world, payment);
            bool netReleased = NativeRoadCourseSplit.Detach(world, netApply);
            bool triggersReleased = NativeRoadCourseSplit.Detach(world, applyTriggers);
            bool applyOutputReleased = NativeRoadCourseSplit.Detach(world, applyOutput);
            bool costReleased = NativeRoadCourseSplit.Detach(world, costing);
            bool geometryReleased = ReleaseRegistration(geometry);
            bool producerReleased = ReleaseRegistration(producer);
            bool outputReleased = ReleaseRegistration(output);
            bool alignmentReleased = ReleaseRegistration(alignment);
            bool referencesReleased = ReleaseRegistration(references);
            var entities = world.EntityManager;
            bool lanesReleased = MembersActivated || activation == ActivationStage.Staged && ReleaseMembers<RoadPreparedLane>(entities, preparedLanes);
            bool contextReleased = ReleaseMembers<RoadCompositionContext>(entities, boundaryEdges);
            bool candidatesReleased = false;
            if (lanesReleased)
            {
                try
                {
                    if (MembersActivated) ownedEdges?.ReleaseSlots();
                    else ownedEdges?.ReleaseBySlot(slot => {
                        var edge = ownedEdges.EntityAt(slot);
                        if (entities.Exists(edge) && (!entities.HasComponent<RoadCompositionInput>(edge) ||
                            !entities.HasComponent<Disabled>(edge) || entities.HasComponent<LinkedEntityGroup>(edge)))
                            throw new InvalidOperationException("COMPOSITION_EDGE_RELEASE_UNCONFIRMED");
                    });
                    candidatesReleased = MembersActivated ? ownedEdges?.StorageReleased != false : ownedEdges?.ResourcesReleased != false;
                }
                catch (Exception) { candidatesReleased = false; }
            }
            bool compositionsReleased = coldPreview == null || candidatesReleased && coldPreview.Release();
            return contextReleased && candidatesReleased && compositionsReleased && paymentReleased && netReleased && triggersReleased && applyOutputReleased &&
                costReleased && geometryReleased && producerReleased && outputReleased && alignmentReleased && referencesReleased;
        }

        private static bool ReleaseRegistration<T>(NativeSystemRegistration<T>? registration) where T : ComponentSystemBase
        {
            try { registration?.Destroy(); }
            catch (Exception) { return false; }
            return registration?.PhysicalReleased != false;
        }

        private static bool ReleaseMembers<T>(EntityManager entities, IReadOnlyList<Entity>? owned) where T : unmanaged, IComponentData
        {
            if (owned == null) return true;
            bool released = true;
            foreach (var member in owned)
            {
                try
                {
                    if (member == Entity.Null || !entities.Exists(member)) continue;
                    if (entities.HasComponent<T>(member) && entities.HasComponent<Disabled>(member)) entities.DestroyEntity(member);
                    released &= !entities.Exists(member);
                }
                catch (Exception) { released = false; }
            }
            return released;
        }

        internal static UnavailablePreview Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };

        private enum ActivationStage { Staged, Activating, Activated }
    }

    // The preview remains the owner after these members receive the native
    // prefab components. Publication must explicitly transfer that ownership.
    internal readonly struct RoadCandidateGraph
    {
        private readonly NativeRoadComposition owner;
        private readonly IReadOnlyList<RoadNodeCommands.Draft> nodeDrafts;
        private readonly IReadOnlyList<RoadLaneCommands.Draft>? laneDrafts;
        private readonly List<Entity>? preparedLanes;
        internal World World { get; }
        internal IReadOnlyList<Entity> Nodes { get; }
        internal IReadOnlyList<Entity> Edges { get; }
        internal IReadOnlyList<Entity> Path { get; }
        internal IReadOnlyList<Entity> Lanes => (IReadOnlyList<Entity>?)preparedLanes ?? Array.Empty<Entity>();
        internal IReadOnlyList<RoadEdgeCommands.Draft> Drafts { get; }
        internal Entity AttachmentOwner { get; }
        internal bool HasLinkedAttachment => AttachmentOwner != Entity.Null && Path.Count < Edges.Count;
        internal bool OwnedPointOnly => AttachmentOwner != Entity.Null && Nodes.Count == 1 && Edges.Count == 0 &&
            Path.Count == 0 && Lanes.Count == 0;
        internal NativeRoadComposition Composition => owner;

        internal IReadOnlyList<Entity> AttachedNodes()
        {
            if (!HasLinkedAttachment) return Nodes;
            var fresh = new List<Entity>(Nodes.Count);
            for (int i = 0; i < Nodes.Count; i++)
                if (nodeDrafts[i].Temp!.Value.m_Original == Entity.Null) fresh.Add(Nodes[i]);
            return fresh;
        }

        internal RoadCandidateGraph(NativeRoadComposition owner, World world, Entity[] nodes, Entity[] edges, Entity[] path,
            IReadOnlyList<RoadNodeCommands.Draft> nodeDrafts, IReadOnlyList<RoadEdgeCommands.Draft> drafts,
            IReadOnlyList<RoadLaneCommands.Draft>? laneDrafts = null, List<Entity>? preparedLanes = null, Entity attachmentOwner = default)
        {
            this.owner = owner; World = world; Nodes = nodes; Edges = edges; Path = path; this.nodeDrafts = nodeDrafts; Drafts = drafts;
            this.laneDrafts = laneDrafts; this.preparedLanes = preparedLanes;
            AttachmentOwner = attachmentOwner;
        }

        internal string? PrepareMembers(RoadDefinitionResultV17Observed observation, out int cost)
        {
            cost = 0;
            if (AttachmentOwner != Entity.Null || Path.Count is < 1 or > 32 || Edges.Count < Path.Count || Edges.Count > 96 ||
                Nodes.Count < Path.Count + 1 || Nodes.Count > 51 ||
                new HashSet<Entity>(Path).Count != Path.Count) return "ROAD_DRAFT_GRAPH_UNSUPPORTED";
            return PrepareStructure() ?? NativeRoadQuote.VerifyPreparedCost(this, observation, out cost);
        }

        internal string? PrepareAttachedMembers()
        {
            if (OwnedPointOnly) return PrepareStructure();
            if (AttachmentOwner == Entity.Null || laneDrafts == null || preparedLanes == null ||
                Path.Count is < 1 or > AttachedRoadNodePlan.CourseLimit ||
                Path.Count > Edges.Count || Drafts.Count != Edges.Count ||
                Nodes.Count < 2 || Nodes.Count + Edges.Count + laneDrafts.Count > RoadNetApplySystem.MaximumMembers)
                return "ROAD_DRAFT_GRAPH_UNSUPPORTED";
            for (int i = 0; i < Edges.Count; i++)
                if (i < Path.Count ? Path[i] != Edges[i] || Drafts[i].OriginalEdge != Entity.Null :
                    Drafts[i].OriginalEdge == Entity.Null)
                    return "ROAD_DRAFT_GRAPH_UNSUPPORTED";
            return PrepareStructure() ?? PrepareLanes(World.EntityManager, laneDrafts, preparedLanes);
        }

        private string? PrepareStructure()
        {
            if (Nodes.Count != nodeDrafts.Count || Edges.Count != Drafts.Count || !World.IsCreated) return "ROAD_DRAFT_GRAPH_UNSUPPORTED";
            var entities = World.EntityManager;
            bool attached = AttachmentOwner != Entity.Null;
            var planned = new List<(Entity Member, EntityArchetype Archetype, RoadDraftInitialization Initialization)>(Nodes.Count + Edges.Count);
            var nodeSet = new HashSet<Entity>(Nodes);
            if (nodeSet.Count != Nodes.Count) return "ROAD_DRAFT_GRAPH_UNSUPPORTED";

            for (int i = 0; i < Nodes.Count; i++)
            {
                var entity = Nodes[i];
                var draft = nodeDrafts[i];
                if (draft.Temp is not { } source || !Supported(source) && !RoadMidEdgeAnchor.IsReplacementNode(source) ||
                    !MatchesDraft<RoadEdgeNode>(entities, entity, draft.Prefab, source) ||
                    draft.Initialization is not { } initialization ||
                    !entities.TryGetComponent<NetNode>(entity, out var node) || !node.Equals(draft.Node!.Value))
                    return "ROAD_DRAFT_NODE_UNSUPPORTED";
                if (initialization.PrepareArchetype(entities, entity, draft.Archetype) is not { } archetype)
                    return "ROAD_DRAFT_ARCHETYPE_UNSUPPORTED";
                planned.Add((entity, archetype, initialization));
            }
            for (int i = 0; i < Edges.Count; i++)
            {
                var entity = Edges[i];
                var draft = Drafts[i];
                bool preservesOriginal = HasLinkedAttachment && i >= Path.Count;
                if (draft.OutsideConnection || draft.Connections is not { } connections || draft.Temp is not { } source ||
                    !(draft.Replacement.HasValue ? RoadEdgeCommands.IsSplitPiece(source) : Supported(source)) ||
                    !MatchesDraft<RoadCompositionInput>(entities, entity, draft.Prefab, source) ||
                    draft.Initialization is not { } initialization ||
                    !entities.TryGetComponent<Edge>(entity, out var edge) || !edge.Equals(draft.Edge!.Value) ||
                    !entities.TryGetComponent<Curve>(entity, out var curve) || !curve.Equals(draft.Curve!.Value) ||
                    edge.m_Start == edge.m_End || !nodeSet.Contains(edge.m_Start) || !nodeSet.Contains(edge.m_End) ||
                    !entities.TryGetBuffer<ConnectedNode>(entity, true, out var nodes) ||
                    (attached ? !MatchInteriorRows(nodes, connections) : connections.Length != 0 || nodes.Length != 0))
                    return "ROAD_DRAFT_EDGE_UNSUPPORTED";
                foreach (var point in connections)
                    if (!RoadInteriorTopology.ValidInterior(point, edge, allowEndRatios: preservesOriginal) ||
                        !nodeSet.Contains(point.m_Node) && (!preservesOriginal || !NativeEntityRead.Published(entities, point.m_Node) ||
                            !entities.HasComponent<NetNode>(point.m_Node)))
                        return "ROAD_DRAFT_EDGE_UNSUPPORTED";
                if (initialization.PrepareArchetype(entities, entity, draft.Archetype) is not { } archetype)
                    return "ROAD_DRAFT_ARCHETYPE_UNSUPPORTED";
                planned.Add((entity, archetype, initialization));
            }
            foreach (var member in planned)
                if (!member.Initialization.Apply(entities, member.Member, member.Archetype))
                    return "ROAD_DRAFT_INITIALIZATION_UNCONFIRMED";
            return null;
        }

        internal RoadBuiltEdge[]? PublishedEdges => owner.PublishedEdges;
        internal RoadSplitEvidence[]? PublishedSplits => owner.PublishedSplits;
        internal bool ChargeConfirmed => owner.ChargeConfirmed;
        internal bool HasOriginalNodes
        {
            get
            {
                foreach (var draft in nodeDrafts) if (draft.Temp!.Value.m_Original != Entity.Null) return true;
                return false;
            }
        }

        internal string? Publish(RoadDefinitionResultV17Observed observation, int cost, Action<Action> applyIfCurrent) =>
            owner.Apply(this, observation, cost, applyIfCurrent);

        internal RoadBuiltEdge[]? ReadPublishedPath(EntityManager entities, RoadApplyScope scope)
        {
            if (!MatchesPublishedGraph(entities, scope)) return null;
            // Only the proven entities enter the receipt, in the native course order.
            var result = new RoadBuiltEdge[Path.Count];
            for (int i = 0; i < Path.Count; i++) result[i] = new RoadBuiltEdge(Path[i].Index, Path[i].Version);
            return result;
        }

        internal bool MatchesPublishedGraph(EntityManager entities, RoadApplyScope scope)
        {
            bool attached = AttachmentOwner != Entity.Null;
            for (int i = 0; i < Nodes.Count; i++)
                if (!entities.TryGetComponent<NetNode>(scope.Destination(Nodes[i]), out var node) ||
                    !node.Equals(nodeDrafts[i].Node!.Value)) return false;

            for (int i = 0; i < Edges.Count; i++)
            {
                var member = scope.Destination(Edges[i]);
                var draft = Drafts[i];
                var expected = draft.Edge!.Value;
                if (!entities.TryGetComponent<Edge>(member, out var edge) || edge.m_Start != scope.Destination(expected.m_Start) ||
                    edge.m_End != scope.Destination(expected.m_End) ||
                    !entities.TryGetComponent<Curve>(member, out var curve) || !curve.Equals(draft.Curve!.Value) ||
                    !entities.TryGetComponent<PrefabRef>(member, out var prefab) || prefab.m_Prefab != draft.Prefab ||
                    !attached && (!entities.TryGetBuffer<ConnectedNode>(member, true, out var middle) || middle.Length != 0 ||
                        !ContainsEdgeOnce(entities, edge.m_Start, member) || !ContainsEdgeOnce(entities, edge.m_End, member))) return false;
            }
            return !attached || (HasLinkedAttachment ? scope.VerifyPublishedAttachment(entities, this) : MatchesAttachedReferences(entities));
        }

        internal bool MatchesAttachedReferences(EntityManager entities)
        {
            if (AttachmentOwner == Entity.Null || Edges.Count != Drafts.Count) return false;
            int actual = 0, expected = 0;
            foreach (var node in Nodes)
            {
                if (!entities.TryGetComponent<Owner>(node, out var owner) || owner.m_Owner != AttachmentOwner ||
                    !entities.TryGetBuffer<ConnectedEdge>(node, true, out var links) ||
                    (OwnedPointOnly ? links.Length != 0 || !entities.HasComponent<Standalone>(node) : links.Length is < 1 or > 10)) return false;
                actual += links.Length;
            }
            for (int i = 0; i < Edges.Count; i++)
            {
                var member = Edges[i];
                var draft = Drafts[i];
                if (draft.Connections is not { } slots || !entities.TryGetComponent<Owner>(member, out var owner) || owner.m_Owner != AttachmentOwner ||
                    !entities.TryGetComponent<Edge>(member, out var edge) || !edge.Equals(draft.Edge!.Value) ||
                    !entities.TryGetBuffer<ConnectedNode>(member, true, out var middle) || !MatchInteriorRows(middle, slots) ||
                    !ContainsEdgeOnce(entities, edge.m_Start, member) || !ContainsEdgeOnce(entities, edge.m_End, member)) return false;
                foreach (var slot in slots) if (!ContainsEdgeOnce(entities, slot.m_Node, member)) return false;
                expected += 2 + slots.Length;
            }
            // Every required reverse link occurs once, and the totals rule out extra links.
            return actual == expected;
        }

        internal static bool MatchInteriorRows(DynamicBuffer<ConnectedNode> actual, IReadOnlyList<ConnectedNode> expected)
        {
            if (actual.Length != expected.Count || actual.Length > RoadLaneConnections.MaximumMiddlesPerEdge) return false;
            int matched = 0;
            foreach (var row in actual)
                if (!RoadInteriorTopology.TryMatchSlot(expected, row, ref matched)) return false;
            return true;
        }

        internal static bool ContainsEdgeOnce(EntityManager entities, Entity node, Entity edge)
        {
            if (!entities.TryGetBuffer<ConnectedEdge>(node, true, out var links)) return false;
            int count = 0;
            foreach (var link in links)
                if (link.m_Edge == edge) count++;
            return count == 1;
        }

        private static string? PrepareLanes(EntityManager entities, IReadOnlyList<RoadLaneCommands.Draft> laneDrafts, List<Entity> preparedLanes)
        {
            var archetypes = new Dictionary<EntityArchetype, EntityArchetype>();
            using var slots = new NativeArray<Entity>(laneDrafts.Count, Allocator.Temp);
            int index = 0;
            foreach (var draft in laneDrafts)
            {
                var temp = draft.Temp!.Value;
                if (!entities.Exists(draft.Owner) || !entities.HasComponent<RoadCompositionInput>(draft.Owner) ||
                    !entities.HasComponent<Disabled>(draft.Owner) ||
                    !RoadLaneCommands.MatchesLaneTemp(temp, draft.SplitPiece) || temp.m_Cost != 0 || temp.m_Value != 0)
                    return "ROAD_DRAFT_LANE_UNSUPPORTED";
                if (!archetypes.TryGetValue(draft.Archetype, out var archetype))
                {
                    if (RoadLaneCommands.PrepareArchetype(entities, draft.Archetype) is not { } prepared)
                        return "ROAD_DRAFT_LANE_UNSUPPORTED";
                    archetypes.Add(draft.Archetype, archetype = prepared);
                }
                var output = slots.GetSubArray(index++, 1);
                try { entities.CreateEntity(archetype, output); }
                finally
                {
                    // CreateEntity writes the slot before ending the structural change.
                    if (output[0] != Entity.Null) preparedLanes.Add(output[0]);
                }
                if (output[0] == Entity.Null || !draft.Initialize(entities, output[0]))
                    return "ROAD_DRAFT_LANE_UNCONFIRMED";
            }
            return null;
        }

        private static bool MatchesDraft<T>(EntityManager entities, Entity entity, Entity asset, Temp source) where T : unmanaged, IComponentData =>
            entities.Exists(entity) && entities.HasComponent<Disabled>(entity) && entities.HasComponent<T>(entity) &&
            entities.TryGetComponent<Temp>(entity, out var temp) && temp.m_Original == source.m_Original &&
            temp.m_Flags == source.m_Flags && temp.m_CurvePosition == source.m_CurvePosition &&
            entities.TryGetComponent<PrefabRef>(entity, out var prefab) && prefab.m_Prefab == asset;

        internal static bool Supported(Temp temp) => temp.m_Original == Entity.Null
            ? (temp.m_Flags & TempFlags.Create) != 0 && (temp.m_Flags & ~(TempFlags.Create | TempFlags.Essential | TempFlags.IsLast)) == 0
            : (temp.m_Flags & ~(TempFlags.Essential | TempFlags.IsLast | TempFlags.Modify | TempFlags.Regenerate)) == 0;
    }

    internal struct RoadCompositionInput : IComponentData { }

    [DisableAutoCreation]
    public sealed partial class RoadCompositionOutput : ModificationBarrier3
    {
        protected override void OnCreate() { base.OnCreate(); Enabled = false; }
        protected override void OnUpdate() => throw new InvalidOperationException("Road composition preview must not play back.");
        internal string? SelectionFailure => PendingBuffers.Length != 1 || !PendingBuffers[0].IsCreated ? "COMPOSITION_OUTPUT_UNCONFIRMED"
            : PendingBuffers[0].IsEmpty ? null : "COMPOSITION_NOT_INITIALIZED";
        internal EntityCommandBuffer BorrowPending() => PendingBuffers[0];
    }

    [DisableAutoCreation]
    public sealed partial class RoadCompositionSystem : CompositionSelectSystem
    {
        private EntityQuery input;
        private bool armed;
        internal bool MayHaveReaders { get; private set; }

        protected override void OnCreate()
        {
            Enabled = false;
            input = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<RoadCompositionInput>(), ComponentType.ReadOnly<Disabled>(),
                    ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<Updated>(),
                    ComponentType.ReadWrite<Composition>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }

        internal void Run(Entity[] owned, RoadCompositionOutput output, CityConfigurationSystem city)
        {
            using var members = input.ToEntityArray(Allocator.Temp);
            if (members.Length != owned.Length) throw new InvalidOperationException("Road composition inputs changed.");
            foreach (var member in members)
                if (Array.IndexOf(owned, member) < 0) throw new InvalidOperationException("Road composition input was not owned.");
            Bind("m_UpdatedQuery", input);
            Bind("m_AllQuery", input);
            Bind("m_CityConfigurationSystem", city);
            Bind<ModificationBarrier3>("m_ModificationBarrier", output);
            armed = true;
            try { Enabled = true; Update(); }
            finally { Enabled = false; armed = false; }
        }

        protected override void OnUpdate()
        {
            if (!armed) throw new InvalidOperationException("Unexpected road composition update.");
            MayHaveReaders = true;
            base.OnUpdate();
            Dependency.Complete();
            MayHaveReaders = false;
        }

        private void Bind<T>(string name, T value)
        {
            var field = typeof(CompositionSelectSystem).GetField(name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(T) || field.IsInitOnly)
                throw new InvalidOperationException("Unrecognized road composition ABI.");
            field.SetValue(this, value);
        }
    }
}
