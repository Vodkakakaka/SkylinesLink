using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using PathNode = Game.Pathfind.PathNode;
using SecondaryLane = Game.Net.SecondaryLane;
using SubLane = Game.Net.SubLane;

namespace SkylinesLink.Mod.Native
{
    // The lane job reads the attached node's incident road ends and may emit
    // node-archetype lanes owned by the road that contains the middle point.
    internal sealed class RoadLaneConnections
    {
        internal const int MaximumMiddlesPerEdge = 8;
        private readonly Dictionary<int, Host> hosts = new();
        private readonly HashSet<PathNode> generated = new();
        internal readonly List<Row> Rows = new();
        internal int Maximum { get; private set; }

        internal static RoadLaneConnections? Prepare(EntityManager entities, Entity[] edges, Entity building, int remaining, bool joint = false)
        {
            var ordinals = new Dictionary<Entity, int>(edges.Length);
            for (int i = 0; i < edges.Length; i++) ordinals.Add(edges[i], i);
            var plan = new RoadLaneConnections();
            for (int i = 0; i < edges.Length; i++)
            {
                var edge = edges[i];
                var middles = entities.GetBuffer<ConnectedNode>(edge, true);
                if (middles.Length == 0) continue;
                if (middles.Length > MaximumMiddlesPerEdge || !TryLaneRows(entities, edge, out var rows) ||
                    !entities.TryGetComponent<PrefabRef>(edge, out var prefab) ||
                    !entities.TryGetComponent<NetGeometryData>(prefab.m_Prefab, out var geometry)) return null;
                bool single = NetUtils.TryGetCombinedSegmentForLanes(entities.GetComponentData<EdgeGeometry>(edge), geometry, out _);
                var original = joint ? entities.GetComponentData<Temp>(edge).m_Original : Entity.Null;
                var host = new Host(edge, original, single);
                var body = new LaneCapacity();
                foreach (var lane in rows)
                {
                    if (!ReadSource(entities, lane, out var source)) return null;
                    host.Lanes.Add(lane.m_Index);
                    body.Add(lane, source);
                    if (source.Utility != UtilityTypes.None) host.AddUtility(source);
                }
                foreach (var middle in middles)
                {
                    var node = middle.m_Node;
                    bool published = original != Entity.Null && NativeEntityRead.Published(entities, node) &&
                        !entities.HasComponent<Disabled>(node) && !entities.HasComponent<Hidden>(node);
                    if ((!entities.TryGetComponent<Owner>(node, out var owner) || owner.m_Owner != building) && !published ||
                        !entities.TryGetBuffer<ConnectedEdge>(node, true, out var incident) || incident.Length is < 1 or > 8)
                        return null;
                    var other = new LaneCapacity();
                    bool hasEndpoint = false;
                    foreach (var link in incident)
                    {
                        var neighbor = link.m_Edge;
                        if (!entities.TryGetComponent<Edge>(neighbor, out var linked)) return null;
                        bool end = linked.m_End == node;
                        bool endpoint = end || linked.m_Start == node;
                        if (published && neighbor == original && !endpoint) continue;
                        if (!ordinals.TryGetValue(neighbor, out var ordinal))
                        {
                            if (!published || !endpoint || neighbor == original ||
                                !TryReadPublishedPorts(entities, neighbor, end, host, ref other)) return null;
                            hasEndpoint = true;
                            continue;
                        }
                        if (!endpoint) continue;
                        if (neighbor == edge || !TryLaneRows(entities, neighbor, out var branch)) return null;
                        hasEndpoint = true;
                        foreach (var lane in branch)
                        {
                            if (!ReadSource(entities, lane, out var source)) return null;
                            var path = new PathNode(neighbor, lane.m_Index, end ? (byte)4 : (byte)0);
                            if (host.Ports.ContainsKey(path)) return null;
                            host.Ports.Add(path, new Port(ordinal, end, source));
                            other.Add(lane, source);
                        }
                    }
                    if (!hasEndpoint && (!joint || !TryReadMarkerPorts(entities, node, host, ref other))) return null;
                    int limit = MaximumAtMiddle(body.RoadLanes, body.Pedestrian, body.Utility, other.RoadPorts, other.Pedestrian, other.Utility);
                    if (limit > remaining) return null;
                    remaining -= limit;
                    host.Maximum += limit;
                    plan.Maximum += limit;
                }
                plan.hosts.Add(i, host);
            }
            return plan;
        }

        private static bool TryReadPublishedPorts(EntityManager entities, Entity road, bool end, Host host, ref LaneCapacity capacity)
        {
            // A settled neighbor supplies port addresses from its published
            // SubLane buffer. Its composition rows only validate producer input.
            if (!NativeEntityRead.Published(entities, road) || entities.HasComponent<Hidden>(road) ||
                entities.HasComponent<Disabled>(road) || entities.HasComponent<Owner>(road) ||
                !RoadBoundaryEdge.TryReadGeometry(entities, road, out _, out _, out _) ||
                !entities.TryGetComponent<PrefabRef>(road, out var prefab) || !entities.HasComponent<NetGeometryData>(prefab.m_Prefab) ||
                !entities.TryGetComponent<Composition>(road, out var composition) ||
                !entities.HasComponent<NetCompositionData>(composition.m_Edge) ||
                !entities.HasComponent<NetCompositionData>(end ? composition.m_EndNode : composition.m_StartNode) ||
                !entities.HasBuffer<NetCompositionPiece>(composition.m_Edge) ||
                !entities.TryGetBuffer<NetCompositionLane>(composition.m_Edge, true, out var rows) || rows.Length > 32 ||
                !entities.TryGetBuffer<SubLane>(road, true, out var lanes) || lanes.Length is < 1 or > 128)
                return false;
            foreach (var row in rows)
                if (!ReadSource(entities, row, out _)) return false;

            int count = 0;
            foreach (var row in lanes)
            {
                var lane = row.m_SubLane;
                if (!entities.TryGetComponent<EdgeLane>(lane, out var edge) || entities.HasComponent<SecondaryLane>(lane) ||
                    !TryPublishedPort(edge, end, out bool atLaneEnd)) continue;
                if (!NativeEntityRead.Published(entities, lane) || entities.HasComponent<Hidden>(lane) ||
                    entities.HasComponent<Disabled>(lane) || !entities.TryGetComponent<Owner>(lane, out var owner) || owner.m_Owner != road ||
                    !entities.TryGetComponent<Lane>(lane, out var path) || !entities.TryGetComponent<Curve>(lane, out var curve) ||
                    !ValidLength(curve) || !RoadBoundaryEdge.Finite(curve.m_Bezier) || !entities.TryGetComponent<PrefabRef>(lane, out var asset) ||
                    !entities.TryGetComponent<NetLaneData>(asset.m_Prefab, out var data) ||
                    !MatchesPublishedPort(path, road, end, atLaneEnd, out var address)) return false;
                var flags = data.m_Flags;
                if ((flags & LaneFlags.Track) != 0 && !entities.HasComponent<TrackLaneData>(asset.m_Prefab)) return false;
                if ((flags & LaneFlags.Utility) != 0)
                {
                    if (!entities.TryGetComponent<UtilityLaneData>(asset.m_Prefab, out var utility)) return false;
                    capacity.Utility |= utility.m_UtilityTypes;
                }
                if (host.Ports.ContainsKey(address)) return false;
                host.Ports.Add(address, new Port(-1, end, default, published: true));
                count++;
                if ((flags & (LaneFlags.Road | LaneFlags.Pedestrian)) != 0) capacity.RoadPorts += 2;
                if ((flags & LaneFlags.Pedestrian) != 0) capacity.Pedestrian++;
            }
            return count > 0;
        }

        private static bool TryPublishedPort(EdgeLane lane, bool end, out bool atLaneEnd)
        {
            float endpoint = end ? 1f : 0f;
            atLaneEnd = lane.m_EdgeDelta.y == endpoint;
            return atLaneEnd || lane.m_EdgeDelta.x == endpoint;
        }

        private static bool MatchesPublishedPort(Lane lane, Entity road, bool end, bool atLaneEnd, out PathNode address)
        {
            address = new PathNode(road, (byte)lane.m_MiddleNode.GetLaneIndex(), end ? (byte)4 : (byte)0);
            var endpoint = atLaneEnd ? lane.m_EndNode : lane.m_StartNode;
            return lane.m_MiddleNode.GetOwnerIndex() == road.Index && endpoint.EqualsIgnoreCurvePos(address);
        }

        private static bool TryReadMarkerPorts(EntityManager entities, Entity node, Host host, ref LaneCapacity capacity)
        {
            if (!entities.TryGetComponent<Node>(node, out var pose) || !math.all(math.isfinite(pose.m_Position)) ||
                !entities.TryGetComponent<PrefabRef>(node, out var asset) || !entities.HasComponent<NetGeometryData>(asset.m_Prefab)) return false;
            if (!entities.TryGetBuffer<DefaultNetLane>(asset.m_Prefab, true, out var lanes)) return true;
            if (lanes.Length > 32) return false;
            foreach (var input in lanes)
            {
                var lane = new NetCompositionLane(input);
                if ((lane.m_Flags & LaneFlags.Utility) == 0) continue;
                var path = new PathNode(node, lane.m_Index, 0);
                if (!ReadSource(entities, lane, out var source) || host.Ports.ContainsKey(path)) return false;
                host.Ports.Add(path, new Port(-1, false, source, node));
                capacity.Add(lane, source);
            }
            return true;
        }

        // A vehicle port may connect to each compatible road row once. Two-way
        // and cycle-capable path rows may contribute a port in each direction.
        // A pedestrian target produces at most one path, as does each utility type.
        internal static int MaximumAtMiddle(int roadLanes, int pedestrianLanes, UtilityTypes utility,
            int roadPorts, int pedestrianPorts, UtilityTypes remoteUtility)
        {
            int maximum = roadLanes * roadPorts + (pedestrianLanes == 0 ? 0 : pedestrianPorts);
            for (int shared = (byte)(utility & remoteUtility); shared != 0; shared &= shared - 1) maximum++;
            return maximum;
        }

        private static bool TryLaneRows(EntityManager entities, Entity edge, out DynamicBuffer<NetCompositionLane> rows)
        {
            rows = default;
            return entities.HasComponent<Updated>(edge) && !entities.HasComponent<Hidden>(edge) &&
                entities.TryGetComponent<Composition>(edge, out var composition) &&
                entities.TryGetBuffer<NetCompositionLane>(composition.m_Edge, true, out rows) && rows.Length <= 32;
        }

        private static bool ReadSource(EntityManager entities, NetCompositionLane row, out Source source)
        {
            source = default;
            Entity lane = row.m_Lane, bicycle = Entity.Null;
            var utility = default(UtilityLaneData);
            var flags = row.m_Flags;
            if ((flags & LaneFlags.HasAuxiliary) != 0 || !AdmitPrefab(entities, lane) ||
                (flags & LaneFlags.Road) != 0 && !entities.HasComponent<CarLaneData>(lane) ||
                (flags & LaneFlags.Track) != 0 && !entities.HasComponent<TrackLaneData>(lane)) return false;
            if ((flags & LaneFlags.Pedestrian) != 0 && entities.TryGetComponent<PedestrianLaneData>(lane, out var pedestrian))
            {
                bicycle = pedestrian.m_NotWalkLanePrefab;
                if (bicycle != Entity.Null && (!AdmitPrefab(entities, bicycle) || !entities.HasComponent<CarLaneData>(bicycle))) return false;
            }
            if ((flags & LaneFlags.Utility) != 0)
            {
                if (!entities.TryGetComponent<UtilityLaneData>(lane, out utility) || !math.isfinite(utility.m_VisualCapacity) ||
                    !AdmitUtility(entities, utility.m_LocalConnectionPrefab) || !AdmitUtility(entities, utility.m_LocalConnectionPrefab2)) return false;
            }
            source = new Source(lane, bicycle, utility);
            return true;
        }

        private static bool AdmitPrefab(EntityManager entities, Entity prefab) =>
            NativePlacementAssets.IsRegisteredEntity(entities, prefab) && !entities.HasBuffer<PlaceholderObjectElement>(prefab) &&
            entities.TryGetComponent<NetLaneData>(prefab, out var data) && math.isfinite(data.m_Width) && data.m_Width >= 0f &&
            entities.HasComponent<NetLaneArchetypeData>(prefab);

        private static bool AdmitUtility(EntityManager entities, Entity prefab) =>
            !entities.TryGetComponent<UtilityLaneData>(prefab, out var utility) ||
            math.isfinite(utility.m_VisualCapacity) && AdmitPrefab(entities, prefab);

        internal bool TryAdd(EntityManager entities, int ordinal, RoadLaneCommands.Draft draft, Lane lane, Curve curve, List<string> uses)
        {
            if (!hosts.TryGetValue(ordinal, out var host) || host.Count == host.Maximum ||
                !TryReadPath(lane, host.Edge, host.Single, host.Lanes, out var other, out var edgeLane, out var segment, out var position, out var incoming) ||
                !host.Ports.TryGetValue(other, out var port) ||
                !(port.Published ? RetainsPublishedConnector(entities, host, draft, lane) : MatchesPrefab(entities, host, port.Source, draft)) ||
                !entities.TryGetComponent<NetLaneArchetypeData>(draft.Prefab, out var prefab) ||
                !draft.Archetype.Equals(draft.Slave ? prefab.m_NodeSlaveArchetype : draft.Master ? prefab.m_NodeMasterArchetype : prefab.m_NodeLaneArchetype) ||
                !generated.Add(lane.m_MiddleNode)) return false;

            host.Count++;
            Rows.Add(new Row(ordinal, port.Ordinal, port.End, incoming, edgeLane, (byte)other.GetLaneIndex(), segment, position, curve, uses,
                port.Marker, draft.Temp!.Value.m_Original != Entity.Null));
            return true;
        }

        private static bool RetainsPublishedConnector(EntityManager entities, Host host, RoadLaneCommands.Draft draft, Lane lane)
        {
            // The lane command reader already consumed this exact old entity from
            // the host's SubLane buffer. Here verify the stock lane key itself.
            var original = draft.Temp!.Value.m_Original;
            return original != Entity.Null && entities.HasComponent<NodeLane>(original) &&
                entities.TryGetComponent<PrefabRef>(original, out var prefab) && prefab.m_Prefab == draft.Prefab &&
                entities.HasComponent<MasterLane>(original) == draft.Master && entities.HasComponent<SlaveLane>(original) == draft.Slave &&
                entities.TryGetComponent<Lane>(original, out var before) && MatchesRetainedPath(lane, host.Edge, host.Original, before);
        }

        private static bool MatchesRetainedPath(Lane candidate, Entity stagedRoad, Entity publishedRoad, Lane original)
        {
            candidate.m_StartNode.ReplaceOwner(stagedRoad, publishedRoad);
            candidate.m_MiddleNode.ReplaceOwner(stagedRoad, publishedRoad);
            candidate.m_EndNode.ReplaceOwner(stagedRoad, publishedRoad);
            return candidate.Equals(original);
        }

        private static bool MatchesPrefab(EntityManager entities, Host host, Source source, RoadLaneCommands.Draft draft)
        {
            if (!draft.Utility) return draft.Prefab == source.Prefab || draft.Car.HasValue && draft.Prefab == source.Bicycle;
            return (source.MatchesUtility(draft.Prefab) || host.UtilityPrefabs.Contains(draft.Prefab)) &&
                entities.TryGetComponent<UtilityLaneData>(draft.Prefab, out var utility) &&
                (utility.m_UtilityTypes & source.Utility & host.Utility) != UtilityTypes.None;
        }

        // Native connectors can join coincident ports. A zero-length curve is
        // still a connection when all control points coincide and both paths match.
        internal static bool ValidLength(Curve curve) => curve.m_Length > 0 && curve.m_Length <= 6_000_000 ||
            curve.m_Length == 0 && curve.m_Bezier.a.Equals(curve.m_Bezier.b) && curve.m_Bezier.a.Equals(curve.m_Bezier.c) &&
            curve.m_Bezier.a.Equals(curve.m_Bezier.d);

        internal static bool TryReadPath(Lane lane, Entity edge, bool single, HashSet<byte> lanes, out PathNode other,
            out byte edgeLane, out byte segment, out float position, out bool incoming)
        {
            incoming = lane.m_EndNode.GetOwnerIndex() == edge.Index;
            var onEdge = incoming ? lane.m_EndNode : lane.m_StartNode;
            other = incoming ? lane.m_StartNode : lane.m_EndNode;
            edgeLane = (byte)onEdge.GetLaneIndex();
            segment = (byte)(onEdge.GetLaneIndex() >> 8);
            position = onEdge.GetCurvePos();
            return onEdge.GetOwnerIndex() == edge.Index && other.GetOwnerIndex() != edge.Index &&
                lane.m_MiddleNode.Equals(new PathNode(edge, lane.m_MiddleNode.GetLaneIndex())) && lanes.Contains(edgeLane) &&
                onEdge.EqualsIgnoreCurvePos(new PathNode(edge, edgeLane, segment)) && (single ? segment == 2 : segment is 1 or 3);
        }

        private sealed class Host
        {
            internal readonly Entity Edge, Original;
            internal readonly bool Single;
            internal readonly HashSet<byte> Lanes = new();
            internal readonly Dictionary<PathNode, Port> Ports = new();
            internal readonly HashSet<Entity> UtilityPrefabs = new();
            internal UtilityTypes Utility;
            internal int Maximum, Count;

            internal Host(Entity edge, Entity original, bool single) { Edge = edge; Original = original; Single = single; }
            internal void AddUtility(Source source)
            {
                Utility |= source.Utility;
                UtilityPrefabs.Add(source.Prefab);
                if (source.Utility1 != Entity.Null) UtilityPrefabs.Add(source.Utility1);
                if (source.Utility2 != Entity.Null) UtilityPrefabs.Add(source.Utility2);
            }
        }

        private readonly struct Port
        {
            internal readonly int Ordinal;
            internal readonly bool End, Published;
            internal readonly Source Source;
            internal readonly Entity Marker;
            internal Port(int ordinal, bool end, Source source, Entity marker = default, bool published = false)
            { Ordinal = ordinal; End = end; Source = source; Marker = marker; Published = published; }
        }

        private readonly struct Source
        {
            internal readonly Entity Prefab, Bicycle, Utility1, Utility2;
            internal readonly UtilityTypes Utility;
            internal Source(Entity prefab, Entity bicycle, UtilityLaneData utility)
            { Prefab = prefab; Bicycle = bicycle; Utility1 = utility.m_LocalConnectionPrefab; Utility2 = utility.m_LocalConnectionPrefab2; Utility = utility.m_UtilityTypes; }
            internal bool MatchesUtility(Entity prefab) => prefab != Entity.Null &&
                (prefab == Prefab || prefab == Utility1 || prefab == Utility2);
        }

        private struct LaneCapacity
        {
            internal int RoadLanes, RoadPorts, Pedestrian;
            internal UtilityTypes Utility;
            internal void Add(NetCompositionLane lane, Source source)
            {
                bool road = (lane.m_Flags & LaneFlags.Road) != 0;
                if (road) RoadLanes++;
                if (road || source.Bicycle != Entity.Null)
                    RoadPorts += (lane.m_Flags & (LaneFlags.Twoway | LaneFlags.Pedestrian | LaneFlags.Utility)) != 0 ? 2 : 1;
                if ((lane.m_Flags & LaneFlags.Pedestrian) != 0) Pedestrian++;
                Utility |= source.Utility;
            }
        }

        internal readonly struct Row
        {
            internal readonly int Edge, Neighbor;
            internal readonly bool NeighborAtEnd, IntoEdge;
            internal readonly byte EdgeLane, NeighborLane, Segment;
            internal readonly float Position;
            internal readonly Curve Curve;
            internal readonly List<string> Uses;
            internal readonly Entity Marker;
            internal readonly bool Existing;

            internal Row(int edge, int neighbor, bool neighborAtEnd, bool intoEdge, byte edgeLane, byte neighborLane,
                byte segment, float position, Curve curve, List<string> uses, Entity marker, bool existing)
            {
                Edge = edge; Neighbor = neighbor; NeighborAtEnd = neighborAtEnd; IntoEdge = intoEdge;
                EdgeLane = edgeLane; NeighborLane = neighborLane; Segment = segment; Position = position; Curve = curve; Uses = uses;
                Marker = marker; Existing = existing;
            }
        }
    }
}
