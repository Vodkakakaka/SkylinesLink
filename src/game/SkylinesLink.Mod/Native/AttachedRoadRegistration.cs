using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using LaneKey = System.ValueTuple<Game.Net.Lane, Unity.Entities.Entity, byte>;
using PathNode = Game.Pathfind.PathNode;
using SecondaryLane = Game.Net.SecondaryLane;
using SubLane = Game.Net.SubLane;
using SubNet = Game.Net.SubNet;

namespace SkylinesLink.Mod.Native
{
    internal sealed class AttachedRoadRegistration
    {
        private readonly Entity owner;
        private readonly IReadOnlyList<Entity> nodes, edges, lanes;
        private readonly List<(Entity Edge, ConnectedNode[] Points)>? middles;
        private readonly List<(Entity Lane, PathNode Start, PathNode Middle, PathNode End)>? connectors;
        private readonly Dictionary<Entity, Dictionary<LaneKey, Entity>>? rebuilt;

        private AttachedRoadRegistration(RoadCandidateGraph graph, IReadOnlyList<RoadLaneCommands.Draft> laneDrafts,
            Dictionary<Entity, Dictionary<LaneKey, Entity>>? rebuilt)
        {
            owner = graph.AttachmentOwner; nodes = graph.AttachedNodes(); edges = graph.Path; lanes = graph.Lanes;
            this.rebuilt = rebuilt;
            for (int i = 0; i < graph.Edges.Count; i++)
            {
                var original = graph.Drafts[i].OriginalEdge;
                if (graph.Drafts[i].Connections is { } points && (points.Length != 0 || original != Entity.Null))
                    (middles ??= new()).Add((original == Entity.Null ? graph.Edges[i] : original, points));
            }
            for (int i = 0; i < lanes.Count; i++)
                if (laneDrafts[i].Node && laneDrafts[i].Lane is { } lane)
                    (connectors ??= new()).Add((lanes[i], lane.m_StartNode, lane.m_MiddleNode, lane.m_EndNode));
        }

        internal static AttachedRoadRegistration? Create(RoadCandidateGraph graph, IReadOnlyList<RoadLaneCommands.Draft> laneDrafts,
            List<RoadLaneCommands.RebuiltLane>? rebuilt)
        {
            if (!graph.HasLinkedAttachment) return new AttachedRoadRegistration(graph, laneDrafts, null);
            if (rebuilt == null) return null;
            var originals = new Dictionary<int, (Entity Staged, Entity Road)>();
            var byRoad = new Dictionary<Entity, Dictionary<LaneKey, Entity>>();
            for (int i = graph.Path.Count; i < graph.Edges.Count; i++)
            {
                var original = graph.Drafts[i].OriginalEdge;
                var staged = graph.Edges[i];
                if (original == Entity.Null || byRoad.ContainsKey(original) || originals.ContainsKey(staged.Index)) return null;
                originals.Add(staged.Index, (staged, original));
                byRoad.Add(original, new Dictionary<LaneKey, Entity>());
            }
            foreach (var candidate in rebuilt)
            {
                if (!originals.TryGetValue(candidate.Owner.Index, out var pair) || candidate.Owner != pair.Staged) return null;
                var path = candidate.Path;
                Bind(ref path.m_StartNode);
                Bind(ref path.m_MiddleNode);
                Bind(ref path.m_EndNode);
                var key = Key(path, candidate.Prefab, candidate.Kind);
                var lanes = byRoad[pair.Road];
                if (lanes.ContainsKey(key)) return null;
                lanes.Add(key, candidate.Original);
            }
            return new AttachedRoadRegistration(graph, laneDrafts, byRoad);

            void Bind(ref PathNode node)
            {
                if (originals.TryGetValue(node.GetOwnerIndex(), out var pair)) node.ReplaceOwner(pair.Staged, pair.Road);
            }
        }

        internal bool Matches(EntityManager entities)
        {
            entities.CompleteDependencyBeforeRO<SubNet>();
            if (!entities.TryGetBuffer<SubNet>(owner, true, out var links) || links.Length != nodes.Count + edges.Count) return false;
            var registered = new HashSet<Entity>();
            foreach (var link in links)
            {
                var member = link.m_SubNet;
                if (!NativeEntityRead.Published(entities, member) || !registered.Add(member) ||
                    !entities.TryGetComponent<Owner>(member, out var ownership) || ownership.m_Owner != owner) return false;
            }
            foreach (var node in nodes) if (!registered.Contains(node) || !entities.HasComponent<Node>(node)) return false;
            entities.CompleteDependencyBeforeRO<SubLane>();
            var remaining = new HashSet<Entity>(lanes);
            foreach (var edge in edges)
            {
                if (!registered.Contains(edge) || !entities.HasComponent<Edge>(edge) ||
                    !entities.TryGetBuffer<SubLane>(edge, true, out var children) || children.Length > 128) return false;
                foreach (var child in children)
                    if (remaining.Remove(child.m_SubLane) && (!NativeEntityRead.Published(entities, child.m_SubLane) ||
                        !entities.TryGetComponent<Owner>(child.m_SubLane, out var ownership) || ownership.m_Owner != edge)) return false;
            }
            if (remaining.Count != 0) return false;

            if (middles != null)
            {
                entities.CompleteDependencyBeforeRO<ConnectedNode>();
                entities.CompleteDependencyBeforeRO<ConnectedEdge>();
                foreach (var (edge, points) in middles)
                {
                    if (!entities.TryGetBuffer<ConnectedNode>(edge, true, out var actual) || !RoadCandidateGraph.MatchInteriorRows(actual, points)) return false;
                    foreach (var point in points)
                        if (!RoadCandidateGraph.ContainsEdgeOnce(entities, point.m_Node, edge)) return false;
                }
            }
            if (connectors != null)
            {
                entities.CompleteDependencyBeforeRO<Lane>();
                foreach (var (lane, start, middle, end) in connectors)
                    if (!entities.HasComponent<NodeLane>(lane) || !entities.TryGetComponent<Lane>(lane, out var actual) ||
                        !actual.m_StartNode.EqualsIgnoreCurvePos(start) || !actual.m_MiddleNode.EqualsIgnoreCurvePos(middle) ||
                        !actual.m_EndNode.EqualsIgnoreCurvePos(end)) return false;
            }
            return rebuilt == null || MatchesRebuilt(entities);
        }

        private bool MatchesRebuilt(EntityManager entities)
        {
            entities.CompleteDependencyBeforeRO<Lane>();
            var seen = new HashSet<LaneKey>();
            foreach (var pair in rebuilt!)
            {
                var road = pair.Key;
                if (!NativeEntityRead.Published(entities, road) || entities.HasComponent<Disabled>(road) ||
                    entities.HasComponent<Owner>(road) ||
                    !entities.TryGetBuffer<SubLane>(road, true, out var lanes) || lanes.Length > 128) return false;
                seen.Clear();
                foreach (var row in lanes)
                {
                    var lane = row.m_SubLane;
                    if (entities.HasComponent<SecondaryLane>(lane)) continue;
                    if (!NativeEntityRead.Published(entities, lane) || entities.HasComponent<Hidden>(lane) ||
                        entities.HasComponent<Disabled>(lane) || !entities.TryGetComponent<Owner>(lane, out var ownership) ||
                        ownership.m_Owner != road || !entities.TryGetComponent<PrefabRef>(lane, out var prefab) ||
                        !entities.TryGetComponent<Lane>(lane, out var path)) return false;
                    var kind = RoadLaneCommands.RebuiltLane.LaneKind(entities.HasComponent<NodeLane>(lane),
                        entities.HasComponent<MasterLane>(lane), entities.HasComponent<SlaveLane>(lane));
                    if (!MatchRebuiltLane(pair.Value, seen, Key(path, prefab.m_Prefab, kind), lane)) return false;
                }
                if (seen.Count != pair.Value.Count) return false;
            }
            return true;
        }

        private static bool MatchRebuiltLane(Dictionary<LaneKey, Entity> expected, HashSet<LaneKey> seen, LaneKey key, Entity actual) =>
            expected.TryGetValue(key, out var original) && (original == Entity.Null || original == actual) && seen.Add(key);

        private static LaneKey Key(Lane path, Entity prefab, byte kind)
        {
            // LaneReferences refreshes curve positions. Direction, owner, lane
            // index and segment address still identify the published movement.
            path.m_StartNode = path.m_StartNode.StripCurvePos();
            path.m_MiddleNode = path.m_MiddleNode.StripCurvePos();
            path.m_EndNode = path.m_EndNode.StripCurvePos();
            return (path, prefab, kind);
        }
    }
}
