using System;
using Colossal.Entities;
using Game.Simulation;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeFlowLinks
    {
        internal readonly struct Match<T> where T : unmanaged, IComponentData
        {
            internal Match(T edge) { Edge = edge; Reason = null; }
            internal Match(string reason) { Edge = null; Reason = reason; }
            internal T? Edge { get; }
            internal string? Reason { get; }
        }

        // Scan the shared node's registrations once for the ordered incoming and outgoing links.
        internal static (Match<T> Incoming, Match<T> Outgoing) Read<T>(EntityManager entities, Entity before, Entity node, Entity after,
            Func<T, (Entity Start, Entity End)> endpoints, ref int remaining) where T : unmanaged, IComponentData
        {
            bool incomingUsable = before != Entity.Null && before != node;
            bool outgoingUsable = after != Entity.Null && after != node;
            if (node == Entity.Null || !incomingUsable && !outgoingUsable || !entities.TryGetBuffer<ConnectedFlowEdge>(node, true, out var links))
                return (new Match<T>("GRAPH_UNAVAILABLE"), new Match<T>("GRAPH_UNAVAILABLE"));
            remaining -= links.Length;
            if (remaining < 0) return (new Match<T>("WORK_LIMIT"), new Match<T>("WORK_LIMIT"));

            T? incoming = null, outgoing = null;
            bool incomingAmbiguous = false, outgoingAmbiguous = false;
            foreach (var item in links)
            {
                if (!NativeEntityRead.Published(entities, item.m_Edge) || !entities.TryGetComponent<T>(item.m_Edge, out var edge)) continue;
                var pair = endpoints(edge);
                if (incomingUsable && pair.Start == before && pair.End == node)
                {
                    incomingAmbiguous |= incoming.HasValue;
                    incoming = edge;
                }
                else if (outgoingUsable && pair.Start == node && pair.End == after)
                {
                    outgoingAmbiguous |= outgoing.HasValue;
                    outgoing = edge;
                }
            }
            return (Finish(incomingUsable, incomingAmbiguous, incoming), Finish(outgoingUsable, outgoingAmbiguous, outgoing));

            static Match<T> Finish(bool usable, bool ambiguous, T? edge) => !usable ? new Match<T>("GRAPH_UNAVAILABLE") :
                ambiguous ? new Match<T>("LINK_AMBIGUOUS") : edge.HasValue ? new Match<T>(edge.Value) : new Match<T>("LINK_NOT_REGISTERED");
        }
    }
}
