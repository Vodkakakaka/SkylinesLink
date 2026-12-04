using System;
using System.Collections.Generic;
using System.IO;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    internal sealed class RoadInteriorTopology
    {
        private const int MaximumInteriorNodes = 16, MaximumNodeEdges = 8;
        private static readonly IComparer<Entity> EntityOrder = Comparer<Entity>.Create(RoadZoningEvidence.CompareEntity);
        private readonly ConnectedNode[] interior;
        private readonly ConnectedEdge[][] adjacent;
        internal readonly Entity Road;
        internal readonly Edge Edge;

        private RoadInteriorTopology(Entity road, Edge edge, ConnectedNode[] interior, ConnectedEdge[][] adjacent)
        { Road = road; Edge = edge; this.interior = interior; this.adjacent = adjacent; }

        internal static RoadInteriorTopology? Read(EntityManager entities, Entity road, Edge edge, bool allowEndRatios = false,
            Dictionary<Entity, ConnectedEdge[]>? reverseSnapshots = null)
        {
            if (!entities.TryGetBuffer<ConnectedNode>(road, true, out var rows) || rows.Length > MaximumInteriorNodes) return null;
            if (rows.Length == 0) return new(road, edge, Array.Empty<ConnectedNode>(), Array.Empty<ConnectedEdge[]>());
            var interior = new ConnectedNode[rows.Length];
            var adjacent = new ConnectedEdge[rows.Length][];
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                var node = row.m_Node;
                if (!ValidInterior(row, edge, allowEndRatios) || !StableNode(entities, node)) return null;
                if (reverseSnapshots == null || !reverseSnapshots.TryGetValue(node, out var links))
                {
                    if (!RoadReferenceBuffers.TryCopyReverse(entities, node, MaximumNodeEdges, out links, allowInterior: true)) return null;
                    reverseSnapshots?.Add(node, links);
                }
                if (Array.IndexOf(links, new ConnectedEdge(road)) < 0) return null;
                for (int j = 0; j < i; j++) if (interior[j].m_Node == node) return null;
                interior[i] = row;
                adjacent[i] = links;
            }
            return new(road, edge, interior, adjacent);
        }

        internal void IncludeInSearch(HashSet<Entity> search)
        {
            foreach (var links in adjacent)
                foreach (var link in links) search.Add(link.m_Edge);
        }

        internal void WriteEvidence(BinaryWriter writer)
        {
            writer.Write(interior.Length);
            if (interior.Length == 0) return;
            var ordered = new Entity[MaximumNodeEdges];
            for (int i = 0; i < interior.Length; i++)
            {
                RoadZoningEvidence.WriteEntity(writer, interior[i].m_Node);
                writer.Write(interior[i].m_CurvePosition);
                var links = adjacent[i];
                for (int j = 0; j < links.Length; j++) ordered[j] = links[j].m_Edge;
                Array.Sort(ordered, 0, links.Length, EntityOrder);
                writer.Write(links.Length);
                for (int j = 0; j < links.Length; j++) RoadZoningEvidence.WriteEntity(writer, ordered[j]);
            }
        }

        internal bool MatchesCandidate(ConnectedNode[] candidate)
        {
            if (candidate.Length != interior.Length) return false;
            int seen = 0;
            foreach (var row in candidate)
                if (!TryMatchSlot(interior, row, ref seen)) return false;
            return true;
        }

        internal bool PreservesSlots(IReadOnlyList<ConnectedNode> candidate, Predicate<Entity> newNode)
        {
            int seen = 0;
            foreach (var row in candidate)
                if (!TryMatchSlot(interior, row, ref seen) && !newNode(row.m_Node)) return false;
            return seen == (1 << interior.Length) - 1;
        }

        internal void CopyTo(DynamicBuffer<ConnectedNode> destination) => destination.CopyFrom(interior);

        internal void AppendTo(DynamicBuffer<ConnectedNode> destination)
        {
            foreach (var row in interior) destination.Add(row);
        }

        internal bool MatchesRoadBuffer(EntityManager entities, Entity road)
        {
            if (!entities.TryGetBuffer<ConnectedNode>(road, true, out var rows) || rows.Length != interior.Length) return false;
            for (int i = 0; i < rows.Length; i++) if (!SameSlot(interior[i], rows[i])) return false;
            return true;
        }

        internal bool MatchesLive(EntityManager entities, bool requireExactOrder = false)
        {
            if (!MatchesRoadBuffer(entities, Road)) return false;
            for (int i = 0; i < interior.Length; i++)
            {
                var node = interior[i].m_Node;
                var expected = adjacent[i];
                if (!StableNode(entities, node) || !entities.TryGetBuffer<ConnectedEdge>(node, true, out var links) || links.Length != expected.Length)
                    return false;
                int seen = 0;
                for (int j = 0; j < links.Length; j++)
                {
                    var link = links[j];
                    if (!NativeEntityRead.Published(entities, link.m_Edge)) return false;
                    if (requireExactOrder)
                    {
                        if (link.m_Edge != expected[j].m_Edge) return false;
                        continue;
                    }
                    if (!RoadReferenceBuffers.TryMatchReverse(expected, link, ref seen)) return false;
                }
            }
            return true;
        }

        internal void RestoreBeforePlayback(EntityManager entities)
        {
            // The joined job can clear the live road buffer before replacing the
            // reverse references. Restoration must work for an incomplete result.
            if (!CanRestoreRoad(entities)) throw RestoreUnconfirmed();
            foreach (var row in interior)
                if (!RoadReferenceBuffers.CanRestoreReverse(entities, row.m_Node)) throw RestoreUnconfirmed();

            RestoreRoad(entities);
            for (int i = 0; i < interior.Length; i++) RoadReferenceBuffers.RestoreReverse(entities, interior[i].m_Node, adjacent[i]);
            if (!MatchesLive(entities, requireExactOrder: true)) throw RestoreUnconfirmed();
        }

        internal bool CanRestoreRoad(EntityManager entities) => NativeEntityRead.Published(entities, Road) &&
            entities.TryGetComponent<Edge>(Road, out var original) && original.Equals(Edge) && entities.HasBuffer<ConnectedNode>(Road);

        internal void RestoreRoad(EntityManager entities)
        {
            if (!MatchesRoadBuffer(entities, Road)) CopyTo(entities.GetBuffer<ConnectedNode>(Road));
        }

        private static InvalidOperationException RestoreUnconfirmed() => new(RoadReferenceBuffers.RestoreUnconfirmed);

        internal static bool ValidInterior(ConnectedNode row, Edge edge, bool allowEndRatios = false) => row.m_Node.Index > 0 && row.m_Node.Version > 0 &&
            row.m_Node != edge.m_Start && row.m_Node != edge.m_End && math.isfinite(row.m_CurvePosition) &&
            (allowEndRatios ? row.m_CurvePosition is >= 0f and <= 1f : row.m_CurvePosition is > 0f and < 1f);

        internal static bool SameSlot(ConnectedNode expected, ConnectedNode actual) =>
            expected.m_Node == actual.m_Node && expected.m_CurvePosition == actual.m_CurvePosition;

        internal static bool TryMatchSlot(IReadOnlyList<ConnectedNode> expected, ConnectedNode row, ref int seen)
        {
            int index = 0;
            while (index < expected.Count && !SameSlot(expected[index], row)) index++;
            if (index == expected.Count || (seen & (1 << index)) != 0) return false;
            seen |= 1 << index;
            return true;
        }

        private static bool StableNode(EntityManager entities, Entity node) => NativeEntityRead.Published(entities, node) &&
            entities.TryGetComponent<Node>(node, out var pose) && math.all(math.isfinite(pose.m_Position)) && !entities.HasComponent<Updated>(node) &&
            !entities.HasComponent<Hidden>(node) && !entities.HasComponent<Disabled>(node);

    }
}
