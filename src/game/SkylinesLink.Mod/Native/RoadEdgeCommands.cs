using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using SkylinesLink.Contracts;
using EdgePart = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedPartsItem;
using Edges = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObserved;
using RelatedEdge = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedRelatedItem;
using Replacement = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedReplacementsItem;
using ReplacementPiece = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedReplacementsItemPiecesItem;
using Course = SkylinesLink.Mod.Native.ObjectDefinitionPayload.CourseDefinition;

namespace SkylinesLink.Mod.Native
{
    internal static class RoadEdgeCommands
    {
        internal static Edges Read(EntityCommandBuffer buffer, EntityManager entities, Entity prefab, Entity[] path,
            CoursePos[] points, Dictionary<Entity, Edge> expectedOriginals, Dictionary<Entity, Entity> originalNodes,
            IReadOnlyList<SplitSource> splitSources, List<Draft>? compositionInputs, bool prepare = false)
        {
            int maxEdges = path.Length - 1 + expectedOriginals.Count + splitSources.Count * 2;
            var touched = new HashSet<Entity>();
            var batches = new HashSet<Entity>();
            var drafts = Decode(buffer, entities, maxEdges, (path.Length - 1) * 5, maxEdges * 24 + expectedOriginals.Count * 2,
                expectedOriginals, touched, batches, compositionInputs != null, prepare);
            if (!touched.SetEquals(batches)) throw Failure();
            var result = RequirePath(path, points, prefab, drafts.Values, touched, expectedOriginals, originalNodes, splitSources);
            compositionInputs?.AddRange(drafts.Values);
            return result;
        }

        internal static (Draft[] Edges, int Connections) ReadAttached(EntityCommandBuffer buffer, EntityManager entities, AttachedRoadNodePlan plan,
            Course[] courses, Dictionary<float3, Entity> nodes, bool prepare, Dictionary<Entity, Entity>? originals,
            out List<ExistingRoadConnection>? roadConnections, out List<Draft>? relatedDrafts)
        {
            roadConnections = null;
            relatedDrafts = null;
            var expected = new List<AttachedEdge>(plan.Segments);
            foreach (var input in courses)
            {
                var course = input.Course;
                var start = course.m_StartPosition.m_Position;
                var end = course.m_EndPosition.m_Position;
                if (start.Equals(end)) continue;
                Entity prefab = input.Creation.m_Prefab;
                if (!nodes.TryGetValue(start, out var startNode) || !nodes.TryGetValue(end, out var endNode) ||
                    !entities.TryGetComponent<NetGeometryData>(prefab, out var geometry)) throw Failure();
                if ((geometry.m_Flags & GeometryFlags.StrictNodes) == 0)
                {
                    start.xz = course.m_Curve.a.xz;
                    end.xz = course.m_Curve.d.xz;
                }
                bool straight = (geometry.m_Flags & GeometryFlags.StraightEdges) != 0;
                expected.Add(new AttachedEdge(startNode, endNode, prefab, unchecked((ushort)input.Creation.m_RandomSeed),
                    straight ? NetUtils.StraightCurve(start, end, geometry.m_Hanging) :
                    new Bezier4x3(start, course.m_Curve.b, course.m_Curve.c, end)));
            }
            if (expected.Count != plan.Segments) throw Failure();
            var owned = new HashSet<Entity>(nodes.Values);
            if (originals != null)
            {
                var touched = new HashSet<Entity>();
                var batches = new HashSet<Entity>();
                var cohort = new HashSet<Entity>(owned);
                cohort.UnionWith(originals.Values);
                var related = ReadConnectedRoads(entities, originals, cohort);
                int maxEdges = expected.Count + related.Count;
                var candidates = Decode(buffer, entities, maxEdges, expected.Count * 7, maxEdges * 27, related,
                    touched, batches, true, prepare, plan.Owner, cohort);
                if (!touched.SetEquals(batches)) throw Failure();
                var fresh = new List<Draft>(expected.Count);
                relatedDrafts = new List<Draft>(touched.Count);
                roadConnections = ReadExistingConnections(entities, candidates.Values, originals, related, owned, touched, fresh, relatedDrafts);
                return RequireAttached(plan.Owner, expected, fresh);
            }
            var drafts = Decode(buffer, entities, expected.Count, expected.Count * 7, expected.Count * 26,
                null, null, null, true, prepare, plan.Owner, owned);
            return RequireAttached(plan.Owner, expected, drafts.Values);
        }

        private static Dictionary<Entity, Edge> ReadConnectedRoads(EntityManager entities, Dictionary<Entity, Entity> nodes, HashSet<Entity> cohort)
        {
            var result = new Dictionary<Entity, Edge>();
            foreach (var node in nodes.Keys)
            {
                if (!entities.TryGetBuffer<ConnectedEdge>(node, true, out var links) || links.Length > 16) throw Failure();
                foreach (var link in links)
                {
                    var road = link.m_Edge;
                    if (!entities.TryGetComponent<Edge>(road, out var edge) || (edge.m_Start != node && edge.m_End != node)) continue;
                    if (!nodes.ContainsKey(edge.m_Start) || !nodes.ContainsKey(edge.m_End)) continue;
                    if (result.ContainsKey(road) || !NativeEntityRead.Published(entities, road) || entities.HasComponent<Owner>(road) ||
                        entities.HasComponent<Disabled>(road) || entities.HasComponent<Hidden>(road) ||
                        !entities.TryGetComponent<PrefabRef>(road, out var asset) || !entities.HasComponent<RoadData>(asset.m_Prefab) ||
                        !entities.TryGetBuffer<ConnectedNode>(road, true, out var interior) || interior.Length > 16) continue;
                    foreach (var point in interior)
                    {
                        if (!NativeEntityRead.Published(entities, point.m_Node) || !entities.HasComponent<Game.Net.Node>(point.m_Node))
                            throw Failure();
                        cohort.Add(point.m_Node);
                    }
                    result.Add(road, edge);
                    if (result.Count > 96) throw Failure();
                }
            }
            return result;
        }

        private static List<ExistingRoadConnection> ReadExistingConnections(EntityManager entities, IEnumerable<Draft> drafts,
            Dictionary<Entity, Entity> originals, Dictionary<Entity, Edge> roads, HashSet<Entity> owned, HashSet<Entity> touched,
            List<Draft> fresh, List<Draft> related)
        {
            var seen = new HashSet<Entity>();
            var connections = new List<ExistingRoadConnection>();
            var publicNodes = new Dictionary<Entity, Entity>(originals.Count);
            foreach (var entry in originals) publicNodes.Add(entry.Value, entry.Key);
            foreach (var row in drafts)
            {
                if (row.Temp is not { } temp || row.Connections is not { } points) throw Failure();
                if (temp.m_Original == Entity.Null)
                {
                    foreach (var point in points) if (!owned.Contains(point.m_Node)) throw Failure();
                    fresh.Add(row);
                    continue;
                }
                var road = temp.m_Original;
                if (!touched.Contains(road) || !seen.Add(road) || !roads.TryGetValue(road, out var source) ||
                    row.DefinitionOwner.HasValue || row.Owner.HasValue || row.OutsideConnection ||
                    row.Edge is not { } edge || edge.m_Start != originals[source.m_Start] || edge.m_End != originals[source.m_End] ||
                    !RoadCandidateGraph.ContainsEdgeOnce(entities, source.m_Start, road) || !RoadCandidateGraph.ContainsEdgeOnce(entities, source.m_End, road) ||
                    !entities.TryGetComponent<Curve>(road, out var live) || !MatchesExistingRoad(temp, row.Curve, live) ||
                    !entities.TryGetComponent<PrefabRef>(road, out var asset) || asset.m_Prefab != row.Prefab ||
                    !entities.TryGetBuffer<ConnectedNode>(road, true, out var prior) || prior.Length > 16)
                    throw new InvalidOperationException("ATTACHED_EDGE_EXISTING_INTERACTION");
                int priorSeen = 0;
                foreach (var point in points)
                {
                    if (!owned.Contains(point.m_Node))
                    {
                        var existing = point;
                        if (publicNodes.TryGetValue(point.m_Node, out var published)) existing.m_Node = published;
                        int slot = 0;
                        while (slot < prior.Length && !RoadInteriorTopology.SameSlot(prior[slot], existing)) slot++;
                        if (slot == prior.Length || (priorSeen & (1 << slot)) != 0) throw Failure();
                        priorSeen |= 1 << slot;
                        continue;
                    }
                    var position = MathUtils.Position(live.m_Bezier, point.m_CurvePosition);
                    if (connections.Count == 32 || !entities.HasComponent<LocalConnect>(point.m_Node) ||
                        !entities.TryGetComponent<Game.Net.Node>(point.m_Node, out var node) ||
                        !math.all(math.isfinite(position)) || !math.all(math.abs(position) <= 2000000f)) throw Failure();
                    connections.Add(new ExistingRoadConnection(road, point.m_Node, point.m_CurvePosition, position, node.m_Position));
                }
                if (priorSeen != (1 << prior.Length) - 1) throw Failure();
                related.Add(row);
            }
            if (!touched.SetEquals(seen)) throw Failure();
            return connections;
        }

        internal static bool MatchesExistingRoad(Temp temp, Curve? candidate, Curve live) => temp.m_Original != Entity.Null &&
            (temp.m_Flags & (TempFlags.Create | TempFlags.Replace | TempFlags.Delete | TempFlags.Combine | TempFlags.Cancel)) == 0 &&
            candidate is { } shape && FiniteCurve(shape) && shape.Equals(live);

        internal readonly struct ExistingRoadConnection
        {
            internal readonly Entity Road, StagedNode;
            internal readonly float CurvePosition;
            internal readonly float3 RoadPosition, NodePosition;
            internal readonly bool? NativeReferenceRetained;

            internal ExistingRoadConnection(Entity road, Entity stagedNode, float curvePosition, float3 roadPosition, float3 nodePosition,
                bool? nativeReferenceRetained = null)
            {
                Road = road; StagedNode = stagedNode; CurvePosition = curvePosition; RoadPosition = roadPosition;
                NodePosition = nodePosition; NativeReferenceRetained = nativeReferenceRetained;
            }

            internal ExistingRoadConnection WithNativeReference(bool retained) =>
                new(Road, StagedNode, CurvePosition, RoadPosition, NodePosition, retained);
        }

        internal static (Draft[] Edges, int Connections) RequireAttached(OwnerDefinition owner, IReadOnlyList<AttachedEdge> expected, IEnumerable<Draft> drafts)
        {
            var ordered = new Draft[expected.Count];
            int accepted = 0, connections = 0;
            foreach (var row in drafts)
            {
                if (row.Edge is not { } edge || row.Curve is not { } curve || row.Temp is not { } temp ||
                    row.Owner is not { } link || link.m_Owner != Entity.Null || row.DefinitionOwner is not { } definition ||
                    !definition.Equals(owner) || row.Seed is not { } seed || !FiniteCurve(curve) ||
                    !IsFreshAttachedTemp(temp)) throw Failure();
                int slot = -1;
                for (int i = 0; i < expected.Count; i++)
                {
                    var item = expected[i];
                    if (edge.m_Start != item.Start || edge.m_End != item.End || row.Prefab != item.Prefab ||
                        seed.m_Seed != item.Seed || !NearCurve(curve.m_Bezier, item.Curve)) continue;
                    if (slot >= 0 || ordered[i] != null) throw Failure();
                    slot = i;
                }
                if (slot < 0) throw Failure();
                ordered[slot] = row;
                if (row.Connections != null)
                    foreach (var connection in row.Connections)
                    {
                        if (connection.m_Node == edge.m_Start || connection.m_Node == edge.m_End) throw Failure();
                        connections++;
                    }
                accepted++;
            }
            if (accepted != expected.Count) throw Failure();
            return (ordered, connections);
        }

        internal static Draft RequireZoning(EntityCommandBuffer buffer, EntityManager entities, Course definition, RoadInteriorTopology topology,
            Entity start, Entity end)
        {
            var road = topology.Road;
            var touched = new HashSet<Entity>();
            var updates = new HashSet<Entity>();
            var drafts = Decode(buffer, entities, 1, 5, 48, new Dictionary<Entity, Edge> { [road] = topology.Edge }, touched, updates,
                readComposition: true, prepare: false, zoningReplacements: definition.Replacements ?? throw Failure());
            if (drafts.Count != 1 || !touched.Contains(road) || !updates.Contains(road)) throw Failure();
            foreach (var draft in drafts.Values)
            {
                if (!MatchesZoningEdge(draft, definition, start, end) || draft.Connections is not { } connections ||
                    !topology.MatchesCandidate(connections)) throw Failure();
                return draft;
            }
            throw Failure();
        }

        internal static bool MatchesZoningEdge(Draft draft, Course definition, Entity start, Entity end) =>
            draft.Temp is { } temp && temp.m_Original == definition.Creation.m_Original &&
            temp.m_Flags == (TempFlags.Upgrade | TempFlags.Parent | TempFlags.Essential) &&
            draft.Edge is { } edge && edge.m_Start == start && edge.m_End == end &&
            draft.Curve is { } curve && curve.m_Bezier.Equals(definition.Course.m_Curve) && FiniteCurve(curve) &&
            draft.Prefab == definition.Creation.m_Prefab && (draft.Fixed?.m_Index ?? -1) == definition.Course.m_FixedIndex &&
            definition.Upgrades is { } desired && (draft.Upgrade?.m_Flags ?? default) == desired.m_Flags &&
            draft.ZoningReplacements == (definition.Replacements is { Length: > 0 }) &&
            draft.Owner == null && !draft.OutsideConnection;

        internal readonly struct AttachedEdge
        {
            internal readonly Entity Start, End, Prefab;
            internal readonly ushort Seed;
            internal readonly Bezier4x3 Curve;
            internal AttachedEdge(Entity start, Entity end, Entity prefab, ushort seed, Bezier4x3 curve)
            { Start = start; End = end; Prefab = prefab; Seed = seed; Curve = curve; }
        }

        private static Dictionary<int, Draft> Decode(EntityCommandBuffer buffer, EntityManager entities,
            int maxEdges, int minCommands, int maxCommands, Dictionary<Entity, Edge>? expectedOriginals,
            HashSet<Entity>? touched, HashSet<Entity>? batchUpdates, bool readComposition, bool prepare,
            OwnerDefinition? expectedOwner = null, HashSet<Entity>? ownedNodes = null, SubReplacement[]? zoningReplacements = null)
        {
            var abi = NativeDefinitionCommands.Abi.ForRoadDefinitions();
            object proxy = abi.Constructor.Invoke(new object[] { buffer });
            var commands = (Array)abi.Commands.GetValue(proxy)!;
            if (commands.Length < minCommands || commands.Length > maxCommands)
                throw Failure();
            var drafts = new Dictionary<int, Draft>();
            var connections = readComposition ? new NativeDefinitionCommands.BufferCommandLayout<ConnectedNode>(abi) : null;
            int remainingConnections = 256;
            int? version = null;
            foreach (object command in commands)
            {
                string kind = Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!) ?? "";
                Type view = command.GetType();
                if (abi.Int(command, "BatchCount") != 1) throw Failure();
                if (kind == "CreateEntity" && view == abi.Create)
                {
                    int index = abi.Int(command, "EntityIdentityIndex");
                    var archetype = (EntityArchetype)abi.Value(command, "EntityArchetype", typeof(EntityArchetype));
                    if (index >= 0 || !archetype.Valid || drafts.Count == maxEdges || drafts.ContainsKey(index)) throw Failure();
                    drafts.Add(index, new Draft(archetype, prepare));
                    continue;
                }
                if (view != abi.Component && view != abi.Buffer) throw Failure();
                var entity = (Entity)abi.Value(command, "Entity", typeof(Entity));
                var typeIndex = (TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex));
                Type type = TypeManager.GetType(typeIndex);
                if (entity.Index >= 0)
                {
                    if (expectedOriginals == null) throw new InvalidOperationException("ATTACHED_EDGE_EXISTING_INTERACTION");
                    if (!expectedOriginals.ContainsKey(entity) || view != abi.Component || kind != "AddComponent" ||
                        type != typeof(Hidden) && type != typeof(BatchesUpdated) ||
                        abi.Value(command, "ComponentValue", typeof(object)) != null) throw Failure();
                    if (!(type == typeof(Hidden) ? touched! : batchUpdates!).Add(entity)) throw Failure();
                    continue;
                }
                if (!drafts.TryGetValue(entity.Index, out var draft) || version.HasValue && version.Value != entity.Version)
                    throw Failure();
                version = entity.Version;
                if (view == abi.Buffer)
                {
                    if (zoningReplacements is { Length: > 0 } && kind == "AddBuffer" &&
                        type == typeof(SubReplacement) && !draft.ZoningReplacements)
                    {
                        NativeDefinitionCommands.RequireRoadReplacements(command, abi.Int(command, "TotalSizeInBytes"), abi, zoningReplacements);
                        draft.ZoningReplacements = true;
                        continue;
                    }
                    if (kind != "SetBuffer" || type != typeof(ConnectedNode) || draft.ConnectedNodes) throw Failure();
                    draft.ConnectedNodes = true;
                    if (connections != null)
                    {
                        draft.Connections = ReadConnections(connections.BorrowHeader(command,
                            abi.Int(command, "TotalSizeInBytes"), abi, allowEntityReferences: true), ownedNodes,
                            remainingConnections, connections.InlineCapacity, connections.Stride);
                        remainingConnections -= draft.Connections.Length;
                    }
                    continue;
                }
                if (kind != "AddComponent" && kind != "SetComponent" && kind != "RemoveComponent") throw Failure();
                object? value = abi.Value(command, "ComponentValue", typeof(object));
                if (type == typeof(Edge) && kind == "SetComponent" && !draft.Edge.HasValue && value is Edge edge)
                    draft.Edge = edge;
                else if (type == typeof(Curve) && kind == "SetComponent" && !draft.Curve.HasValue && value is Curve curve)
                    draft.Curve = curve;
                else if (type == typeof(Temp) && kind == "AddComponent" && !draft.Temp.HasValue && value is Temp temp)
                    draft.Temp = temp;
                else if (type == typeof(PrefabRef) && kind == "SetComponent" && draft.Prefab == Entity.Null &&
                    value is PrefabRef reference && reference.m_Prefab != Entity.Null)
                    draft.Prefab = reference.m_Prefab;
                else if (expectedOwner.HasValue && type == typeof(Owner) && kind == "AddComponent" && !draft.Owner.HasValue &&
                    (value == null || value is Owner { m_Owner: var parent } && parent == Entity.Null))
                    draft.Owner = default(Owner);
                else if (expectedOwner.HasValue && type == typeof(OwnerDefinition) && kind == "AddComponent" &&
                    !draft.DefinitionOwner.HasValue && value is OwnerDefinition definition && definition.Equals(expectedOwner.Value))
                    draft.DefinitionOwner = definition;
                else if (readComposition && type == typeof(Composition) && value is Composition composition)
                    draft.Composition = composition;
                else if (readComposition && type == typeof(Elevation) && value is Elevation elevation)
                    draft.Elevation = elevation;
                else if (readComposition && type == typeof(Upgraded) && value is Upgraded upgrade)
                    draft.Upgrade = upgrade;
                else if (readComposition && type == typeof(Fixed) && value is Fixed fixedData)
                    draft.Fixed = fixedData;
                else if (readComposition && type == typeof(Aggregated) && value is Aggregated aggregate)
                    draft.Aggregate = aggregate;
                else if (readComposition && type == typeof(PseudoRandomSeed) && value is PseudoRandomSeed seed)
                    draft.Seed = seed;
                else if (readComposition && type == typeof(Game.Net.OutsideConnection) && kind != "RemoveComponent")
                    draft.OutsideConnection = true;
                else if (EdgeState(type, kind) || !expectedOwner.HasValue && type == typeof(Owner) && kind == "AddComponent" &&
                    value is Owner owner && owner.m_Owner == Entity.Null)
                {
                    if (readComposition && value is BuildOrder order) draft.Order = order;
                    draft.Initialization?.Record(typeIndex, kind, value,
                        (bool)abi.Value(command, "ValueRequiresEntityFixup", typeof(bool)));
                }
                else throw Failure();
            }

            foreach (var draft in drafts.Values)
            {
                if (!draft.ConnectedNodes || !NativePlacementAssets.IsRegisteredEntity(entities, draft.Prefab) ||
                    !entities.TryGetComponent<NetData>(draft.Prefab, out var data) || !data.m_EdgeArchetype.Equals(draft.Archetype))
                    throw Failure();
            }
            return drafts;
        }

        internal static ConnectedNode[] ReadConnections(IntPtr header, HashSet<Entity>? owned, int remaining, int inlineCapacity, int stride)
        {
            var allocation = Marshal.ReadIntPtr(header);
            int length = Marshal.ReadInt32(header, 8), capacity = Marshal.ReadInt32(header, 12);
            if (length < 0 || length > remaining || owned != null && length > owned.Count ||
                (allocation == IntPtr.Zero ? length > inlineCapacity || capacity != inlineCapacity :
                    capacity < length || capacity <= inlineCapacity || capacity > 256 || (allocation.ToInt64() & 3) != 0)) throw Failure();
            if (length == 0) return Array.Empty<ConnectedNode>();
            var data = allocation == IntPtr.Zero ? IntPtr.Add(header, NativeDefinitionCommands.BufferCommandLayout<ConnectedNode>.HeaderSize) : allocation;
            var result = new ConnectedNode[length];
            var seen = new HashSet<Entity>();
            for (int i = 0; i < length; i++)
            {
                var node = Marshal.PtrToStructure<ConnectedNode>(IntPtr.Add(data, i * stride));
                if (owned != null && !owned.Contains(node.m_Node)) throw new InvalidOperationException("ATTACHED_EDGE_EXISTING_INTERACTION");
                if (node.m_Node.Index <= 0 || node.m_Node.Version <= 0 || !math.isfinite(node.m_CurvePosition) ||
                    node.m_CurvePosition is < 0f or > 1f || !seen.Add(node.m_Node)) throw Failure();
                result[i] = node;
            }
            return result;
        }

        internal static bool BindConnections(ConnectedNode[] rows, Edge edge, HashSet<Entity> stagedNodes,
            IReadOnlyDictionary<Entity, Entity> originalNodes)
        {
            var seen = new HashSet<Entity>();
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (!stagedNodes.Contains(row.m_Node))
                {
                    if (!originalNodes.TryGetValue(row.m_Node, out var staged) || !stagedNodes.Contains(staged)) return false;
                    row.m_Node = staged;
                }
                if (row.m_Node == edge.m_Start || row.m_Node == edge.m_End || !seen.Add(row.m_Node)) return false;
                rows[i] = row;
            }
            return true;
        }

        internal static Edges RequirePath(Entity[] path, CoursePos[] points, Entity prefab, IEnumerable<Draft> evidence,
            HashSet<Entity> touched, Dictionary<Entity, Edge> originalEdges, Dictionary<Entity, Entity> originalNodes,
            IReadOnlyList<SplitSource> splitSources)
        {
            var ordinals = new Dictionary<Entity, int>(path.Length);
            for (int i = 0; i < path.Length; i++) ordinals.Add(path[i], i);
            var parts = new EdgePart[path.Length - 1];
            var related = new HashSet<Entity>();
            var relatedRows = new List<RelatedEdge>();
            foreach (var row in evidence)
            {
                if (row.Edge is not { } edge || row.Curve is not { } curve || row.Temp is not { } temp ||
                    (temp.m_Flags & (TempFlags.Delete | TempFlags.Cancel)) != 0 ||
                    !FiniteCurve(curve)) throw Failure();
                if (temp.m_Original != Entity.Null)
                {
                    if (!originalEdges.TryGetValue(temp.m_Original, out var original) ||
                        !originalNodes.TryGetValue(original.m_Start, out var expectedStart) ||
                        !originalNodes.TryGetValue(original.m_End, out var expectedEnd) ||
                        edge.m_Start != expectedStart || edge.m_End != expectedEnd || !related.Add(temp.m_Original)) throw Failure();
                    relatedRows.Add(Reference(temp.m_Original));
                    continue;
                }
                // SplitEdge emits Essential pieces with no Temp.m_Original.
                // A new course edge has Create. The two cases must never share a row.
                if (IsSplitPiece(temp))
                {
                    row.Replacement = ReadReplacement(row.Prefab, edge, curve, splitSources);
                    continue;
                }
                if (row.Prefab != prefab || (temp.m_Flags & TempFlags.Create) == 0 ||
                    !ordinals.TryGetValue(edge.m_Start, out int start) || !ordinals.TryGetValue(edge.m_End, out int end) ||
                    Math.Abs(start - end) != 1 || parts[Math.Min(start, end)] != null ||
                    !MatchesEndpoint(curve.m_Bezier.a, points[start]) || !MatchesEndpoint(curve.m_Bezier.d, points[end]))
                    throw Failure();
                parts[Math.Min(start, end)] = new EdgePart {
                    StartNode = start, EndNode = end, Length = curve.m_Length,
                    Curve = new() { Point(curve.m_Bezier.a), Point(curve.m_Bezier.b), Point(curve.m_Bezier.c), Point(curve.m_Bezier.d) }
                };
            }
            foreach (var part in parts)
                if (part == null) throw Failure();
            if (!related.SetEquals(touched)) throw Failure();
            var replacements = splitSources.Count == 0 ? null : new List<Replacement>(splitSources.Count);
            for (int i = 0; i < splitSources.Count; i++)
            {
                var source = splitSources[i];
                relatedRows.Add(Reference(source.Original));
                replacements!.Add(source.Complete());
            }
            relatedRows.Sort((a, b) => a.Index.CompareTo(b.Index));
            return new Edges {
                Kind = "observed", Parts = new List<EdgePart>(parts), Related = relatedRows,
                Replacements = replacements != null ? new Optional<List<Replacement>>(replacements) : default
            };
        }

        private static SplitPiece ReadReplacement(Entity prefab, Edge edge, Curve curve, IReadOnlyList<SplitSource> sources)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                int part = sources[i].Observe(prefab, edge, curve);
                if (part >= 0) return new SplitPiece(sources[i].Original, part);
            }
            throw Failure();
        }

        internal static bool IsSinglePrefabSplit(IReadOnlyList<Draft> drafts)
        {
            if (drafts.Count != 3) return false;
            var prefab = drafts[0].Prefab;
            Entity original = Entity.Null;
            int pieces = 0;
            foreach (var draft in drafts)
            {
                if (draft.Prefab != prefab) return false;
                if (draft.Replacement is { } replacement)
                {
                    if (original != Entity.Null && original != replacement.Original) return false;
                    original = replacement.Original;
                    pieces++;
                }
                else if (draft.OriginalEdge != Entity.Null) return false;
            }
            return original != Entity.Null && pieces == 2;
        }

        internal readonly struct SplitPiece
        {
            internal readonly Entity Original;
            internal readonly int Part;
            internal SplitPiece(Entity original, int part) { Original = original; Part = part; }
        }

        private static RelatedEdge Reference(Entity entity) => new() { Index = entity.Index, Version = entity.Version };

        internal sealed class SplitSource
        {
            internal readonly Entity Original;
            private readonly Entity asset, start, split, end;
            private readonly Bezier4x3 firstCurve, lastCurve;
            private ReplacementPiece? first, last;

            internal SplitSource(CoursePos point, Entity asset, Entity start, Entity split, Entity end, Curve original,
                NetGeometryData geometry, float? junctionHeight)
            {
                Original = point.m_Entity;
                this.asset = asset;
                this.start = start;
                this.split = split;
                this.end = end;
                var curve = original.m_Bezier;
                if ((geometry.m_Flags & GeometryFlags.StraightEdges) != 0)
                {
                    var middle = MathUtils.Position(curve, point.m_SplitPosition);
                    middle.y = junctionHeight ?? middle.y;
                    firstCurve = NetUtils.StraightCurve(curve.a, middle, geometry.m_Hanging);
                    lastCurve = NetUtils.StraightCurve(middle, curve.d, geometry.m_Hanging);
                }
                else
                {
                    MathUtils.Divide(curve, out var firstPart, out var lastPart, point.m_SplitPosition);
                    if (junctionHeight is float height)
                    {
                        firstPart.d.y = height;
                        lastPart.a.y = height;
                    }
                    firstCurve = firstPart;
                    lastCurve = lastPart;
                }
            }

            internal int Observe(Entity prefab, Edge edge, Curve curve)
            {
                if (prefab != asset) return -1;
                if (edge.m_Start == start && edge.m_End == split)
                {
                    if (first != null) throw Failure();
                    first = ReadPiece(curve, firstCurve);
                    return 0;
                }
                if (edge.m_Start == split && edge.m_End == end)
                {
                    if (last != null) throw Failure();
                    last = ReadPiece(curve, lastCurve);
                    return 1;
                }
                return -1;
            }

            internal Replacement Complete() => first != null && last != null
                ? new() { Original = new() { Index = Original.Index, Version = Original.Version }, Pieces = new() { first, last } }
                : throw Failure();

            private static ReplacementPiece ReadPiece(Curve curve, Bezier4x3 expected)
            {
                var b = curve.m_Bezier;
                if (!NearCurve(b, expected)) throw Failure();
                return new ReplacementPiece { Length = curve.m_Length, Curve = new() { Point(b.a), Point(b.b), Point(b.c), Point(b.d) } };
            }
        }

        private static bool MatchesEndpoint(float3 position, CoursePos point) =>
            (point.m_Entity == Entity.Null ? math.distancesq(position.xz, point.m_Position.xz) :
                math.distancesq(position, point.m_Position)) <= 0.0025f;

        // These native commands only affect newly staged edges. They are never played back.
        private static bool EdgeState(Type type, string kind) =>
            type == typeof(Composition) || type == typeof(BuildOrder) || type == typeof(PseudoRandomSeed) ||
            type == typeof(Elevation) || type == typeof(Upgraded) || type == typeof(Road) || type == typeof(NetCondition) ||
            type == typeof(Aggregated) || type == typeof(TramTrack) || type == typeof(NetCustomColorVariation) ||
            type == typeof(Game.Common.Native) || type == typeof(Game.Net.ElectricityConnection) ||
            type == typeof(ZoneGridHighlighted) || type == typeof(Fixed) || type == typeof(Game.Net.OutsideConnection) ||
            type == typeof(Game.Buildings.ServiceUpgrade) && kind == "RemoveComponent";

        private static List<double> Point(float3 point) => new(3) { point.x, point.y, point.z };
        private static bool FiniteCurve(Curve curve) => curve.m_Length > 0f && math.isfinite(curve.m_Length) &&
            math.all(math.isfinite(curve.m_Bezier.a)) && math.all(math.isfinite(curve.m_Bezier.b)) &&
            math.all(math.isfinite(curve.m_Bezier.c)) && math.all(math.isfinite(curve.m_Bezier.d));
        private static bool NearCurve(Bezier4x3 a, Bezier4x3 b) => math.lengthsq(a.a - b.a) <= 0.0025f &&
            math.lengthsq(a.b - b.b) <= 0.0025f && math.lengthsq(a.c - b.c) <= 0.0025f && math.lengthsq(a.d - b.d) <= 0.0025f;
        private static InvalidOperationException Failure() => new("ROAD_EDGE_COMMANDS_UNQUALIFIED");

        internal static bool IsEssentialNewEdge(Temp temp) => temp.m_Original == Entity.Null &&
            (temp.m_Flags & (TempFlags.Create | TempFlags.Essential | TempFlags.Cancel | TempFlags.Delete)) ==
            (TempFlags.Create | TempFlags.Essential);

        internal static bool IsFreshAttachedTemp(Temp temp) => temp.m_Original == Entity.Null &&
            (temp.m_Flags & TempFlags.Create) != 0 && (temp.m_Flags & (TempFlags.Cancel | TempFlags.Delete | TempFlags.Replace)) == 0;

        internal static bool IsSplitPiece(Temp temp) =>
            temp.m_Original == Entity.Null && temp.m_Flags == TempFlags.Essential;

        internal sealed class Draft
        {
            internal readonly EntityArchetype Archetype;
            internal readonly RoadDraftInitialization? Initialization;
            internal Entity Prefab;
            // SplitEdge's native Temp intentionally has no original reference.
            internal SplitPiece? Replacement;
            internal Edge? Edge;
            internal Curve? Curve;
            internal Temp? Temp;
            internal Composition? Composition;
            internal Elevation? Elevation;
            internal Upgraded? Upgrade;
            internal Fixed? Fixed;
            internal Aggregated? Aggregate;
            internal BuildOrder? Order;
            internal PseudoRandomSeed? Seed;
            internal Owner? Owner;
            internal OwnerDefinition? DefinitionOwner;
            internal bool ConnectedNodes;
            internal bool ZoningReplacements;
            internal ConnectedNode[]? Connections;
            internal bool OutsideConnection;
            internal Entity SplitOriginal => Replacement?.Original ?? Entity.Null;
            internal Entity OriginalEdge => Replacement?.Original ?? Temp!.Value.m_Original;
            internal Draft(EntityArchetype archetype, bool prepare = false)
            { Archetype = archetype; Initialization = prepare ? new RoadDraftInitialization() : null; }
        }
    }
}
