using System;
using Colossal.Entities;
using Game.Net;
using Game.Tools;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class RoadReferenceBuffers
    {
        internal const string RestoreUnconfirmed = "ROAD_CONNECTION_RESTORE_UNCONFIRMED";

        internal static bool TryCopyReverse(EntityManager entities, Entity node, int maximum,
            out ConnectedEdge[] copy, bool allowInterior = false)
        {
            copy = Array.Empty<ConnectedEdge>();
            if (!entities.TryGetBuffer<ConnectedEdge>(node, true, out var links) || links.Length > maximum) return false;
            for (int i = 0; i < links.Length; i++)
            {
                var road = links[i].m_Edge;
                if (!NativeEntityRead.Published(entities, road) || entities.HasComponent<Disabled>(road) ||
                    entities.HasComponent<Hidden>(road) || !entities.TryGetComponent<Edge>(road, out var edge) ||
                    !allowInterior && edge.m_Start != node && edge.m_End != node)
                    return false;
                for (int j = 0; j < i; j++) if (links[j].m_Edge == road) return false;
            }
            if (links.Length != 0)
            {
                copy = new ConnectedEdge[links.Length];
                for (int i = 0; i < links.Length; i++) copy[i] = links[i];
            }
            return true;
        }

        internal static bool CanRestoreReverse(EntityManager entities, Entity node) =>
            NativeEntityRead.Published(entities, node) && entities.HasComponent<Node>(node) && entities.HasBuffer<ConnectedEdge>(node);

        internal static bool TryMatchReverse(ConnectedEdge[] expected, ConnectedEdge actual, ref int seen)
        {
            int slot = Array.IndexOf(expected, actual);
            if (slot < 0 || (seen & (1 << slot)) != 0) return false;
            seen |= 1 << slot;
            return true;
        }

        internal static void RestoreReverse(EntityManager entities, Entity node, ConnectedEdge[] rows)
        {
            if (!MatchesReverseOrder(entities, node, rows)) entities.GetBuffer<ConnectedEdge>(node).CopyFrom(rows);
        }

        internal static bool MatchesReverseOrder(EntityManager entities, Entity node, ConnectedEdge[] rows)
        {
            var current = entities.GetBuffer<ConnectedEdge>(node, true);
            if (current.Length != rows.Length) return false;
            for (int i = 0; i < rows.Length; i++)
                if (current[i].m_Edge != rows[i].m_Edge) return false;
            return true;
        }
    }
}
