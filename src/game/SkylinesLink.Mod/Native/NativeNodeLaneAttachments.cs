using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Tools;
using Unity.Entities;
using PathNode = Game.Pathfind.PathNode;
using Row = SkylinesLink.Contracts.NetworkNodeResultV3NodeLaneWindowEntriesItem;
using Attachment = SkylinesLink.Contracts.NetworkNodeResultV3NodeLaneWindowEntriesItemEdgeAttachmentsItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeNodeLaneAttachments
    {
        private const int IncidentLimit = 64, TotalLaneLimit = 512;
        private readonly EntityManager entities;
        private readonly Entity node;
        private readonly List<(Row Result, PathNode Start, PathNode End)> rows = new();
        private readonly HashSet<int> owners = new();
        private readonly HashSet<PathNode> requested = new();

        internal NativeNodeLaneAttachments(EntityManager entities, Entity node)
        { this.entities = entities; this.node = node; }

        internal void Request(Entity lane, Lane native, Row row)
        {
            if (!entities.TryGetComponent<Owner>(lane, out var owner) || owner.m_Owner != node ||
                entities.HasComponent<Hidden>(lane)) return;
            Request(native.m_StartNode);
            Request(native.m_EndNode);
            rows.Add((row, native.m_StartNode, native.m_EndNode));
        }

        private void Request(PathNode path)
        {
            int owner = path.GetOwnerIndex();
            if (owner <= 0 || owner == node.Index) return;
            owners.Add(owner);
            requested.Add(path);
        }

        internal void Resolve()
        {
            if (owners.Count == 0 || !entities.TryGetBuffer<ConnectedEdge>(node, true, out var connections) ||
                connections.Length > IncidentLimit) return;
            var matches = new Dictionary<PathNode, (Entity Edge, Entity Lane, string Endpoint)?>(requested.Count);
            int remaining = TotalLaneLimit;
            foreach (var link in connections)
            {
                if (owners.Count == 0) break;
                var edge = link.m_Edge;
                if (!owners.Contains(edge.Index) || !NativeEntityRead.Published(entities, edge) ||
                    entities.HasComponent<Hidden>(edge) || !entities.TryGetComponent<Edge>(edge, out var geometry) ||
                    geometry.m_Start != node && geometry.m_End != node) continue;
                owners.Remove(edge.Index);
                if (!entities.TryGetBuffer<SubLane>(edge, true, out var subLanes) || subLanes.Length > remaining) continue;
                remaining -= subLanes.Length;
                foreach (var item in subLanes)
                {
                    var lane = item.m_SubLane;
                    if (!NativeEntityRead.Published(entities, lane) || entities.HasComponent<Hidden>(lane) ||
                        !entities.TryGetComponent<Owner>(lane, out var owner) || owner.m_Owner != edge ||
                        !entities.TryGetComponent<Lane>(lane, out var native) || !entities.TryGetComponent<EdgeLane>(lane, out var span))
                        continue;
                    Record(matches, native.m_StartNode, edge, lane, Endpoint(geometry, node, span.m_EdgeDelta.x));
                    Record(matches, native.m_EndNode, edge, lane, Endpoint(geometry, node, span.m_EdgeDelta.y));
                }
            }

            foreach (var row in rows)
            {
                if (matches.TryGetValue(row.Start, out var a) && a is { } start) row.Result.EdgeAttachments.Add(Project(start, "start"));
                if (matches.TryGetValue(row.End, out var b) && b is { } end) row.Result.EdgeAttachments.Add(Project(end, "end"));
            }
        }

        internal static string? Endpoint(Edge edge, Entity node, float delta) =>
            delta == 0f && edge.m_Start == node ? "start" : delta == 1f && edge.m_End == node ? "end" : null;

        private void Record(Dictionary<PathNode, (Entity Edge, Entity Lane, string Endpoint)?> matches,
            PathNode address, Entity edge, Entity lane, string? endpoint)
        {
            if (endpoint == null || address.GetOwnerIndex() != edge.Index || !requested.Contains(address)) return;
            var match = (edge, lane, endpoint);
            if (!matches.TryGetValue(address, out var previous)) matches.Add(address, match);
            else if (previous != match) matches[address] = null;
        }

        private static Attachment Project((Entity Edge, Entity Lane, string Endpoint) match, string end) => new() {
            LaneEndpoint = end, EdgeEndpoint = match.Endpoint,
            Edge = new() { Index = match.Edge.Index, Version = match.Edge.Version },
            Lane = new() { Index = match.Lane.Index, Version = match.Lane.Version },
        };
    }
}
