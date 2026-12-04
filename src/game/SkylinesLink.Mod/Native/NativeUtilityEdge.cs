using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Net;
using Game.Simulation;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeUtilityEdge
    {
        private const int MaximumLinks = 256;

        internal static UtilityEdgeResult Capture(EntityManager entities, Entity edge, EntityReadQuery query, uint frame)
        {
            if (!entities.HasComponent<Edge>(edge)) return Unavailable("NOT_NETWORK_EDGE");
            return query.UtilityService == "electricity"
                ? Capture<ElectricityNodeConnection, ElectricityFlowNode, ElectricityFlowEdge>(entities, edge, query, frame,
                    entities.HasComponent<ElectricityConnection>(edge), "kW", static value => value.m_ElectricityNode,
                    static link => (link.m_Start, link.m_End), ReadElectricity)
                : Capture<WaterPipeNodeConnection, WaterPipeNode, WaterPipeEdge>(entities, edge, query, frame,
                    entities.HasComponent<WaterPipeConnection>(edge), "m3PerGameMonth", static value => value.m_WaterPipeNode,
                    static link => (link.m_Start, link.m_End), query.UtilityService == "freshWater" ? ReadFreshWater : ReadSewage);
        }

        private static UtilityEdgeResult Capture<TConnection, TNode, TLink>(EntityManager entities, Entity edge, EntityReadQuery query,
            uint frame, bool carriesService, string unit, Func<TConnection, Entity> connectionNode,
            Func<TLink, (Entity Start, Entity End)> linkNodes, Func<TLink, Reading> read)
            where TConnection : unmanaged, IComponentData where TNode : unmanaged, IComponentData where TLink : unmanaged, IComponentData
        {
            using var types = carriesService
                ? entities.CreateEntityQuery(ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<TConnection>(),
                    ComponentType.ReadOnly<ConnectedFlowEdge>(), ComponentType.ReadOnly<TLink>())
                : entities.CreateEntityQuery(ComponentType.ReadOnly<Edge>());
            var writers = types.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();

            var physical = entities.GetComponentData<Edge>(edge);
            var start = NativeEntityRead.Published(entities, physical.m_Start) && entities.HasComponent<Node>(physical.m_Start)
                ? physical.m_Start : Entity.Null;
            var end = NativeEntityRead.Published(entities, physical.m_End) && entities.HasComponent<Node>(physical.m_End)
                ? physical.m_End : Entity.Null;
            var result = new UtilityEdgeResultUtilityEdge {
                Kind = "utilityEdge", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Edge = new() { Index = edge.Index, Version = edge.Version },
                StartNode = start == Entity.Null ? null : new() { Index = start.Index, Version = start.Version },
                EndNode = end == Entity.Null ? null : new() { Index = end.Index, Version = end.Version },
                Service = query.UtilityService!, Unit = unit, SimulationFrame = frame
            };
            if (!carriesService) return result;

            int remaining = MaximumLinks;
            var (incoming, outgoing) = NativeFlowLinks.Read(entities, GraphNode(start), GraphNode(edge), GraphNode(end), linkNodes, ref remaining);
            var atStart = incoming.Edge is { } fromStart ? read(fromStart) : new Reading(incoming.Reason!);
            var atEnd = outgoing.Edge is { } towardEnd ? read(towardEnd) : new Reading(outgoing.Reason!);
            result.AtStart = atStart.Reason is { } startReason ? new UtilityEdgeResultUtilityEdgeAtStartUnavailable { Kind = "unavailable", Reason = startReason }
                : new UtilityEdgeResultUtilityEdgeAtStartObserved { Kind = "observed", Flow = atStart.Flow, Capacity = atStart.Capacity, Flags = atStart.Flags! };
            result.AtEnd = atEnd.Reason is { } endReason ? new UtilityEdgeResultUtilityEdgeAtEndUnavailable { Kind = "unavailable", Reason = endReason }
                : new UtilityEdgeResultUtilityEdgeAtEndObserved { Kind = "observed", Flow = atEnd.Flow, Capacity = atEnd.Capacity, Flags = atEnd.Flags! };
            return result;

            Entity GraphNode(Entity source)
            {
                if (source == Entity.Null || !entities.TryGetComponent<TConnection>(source, out var connection)) return Entity.Null;
                var node = connectionNode(connection);
                return NativeEntityRead.Published(entities, node) && entities.HasComponent<TNode>(node) ? node : Entity.Null;
            }
        }

        private static Reading ReadElectricity(ElectricityFlowEdge link)
        {
            if (link.m_Capacity < 0) return new Reading("INVALID_CAPACITY");
            var flags = new List<string>();
            if (link.isDisconnected) flags.Add("disconnected");
            if (link.isBottleneck) flags.Add("bottleneck");
            if (link.isBeyondBottleneck) flags.Add("beyondBottleneck");
            return new Reading(NativeUtilityOverview.ElectricPanelUnits(link.m_Flow),
                NativeUtilityOverview.ElectricPanelUnits(link.m_Capacity), flags);
        }

        private static Reading ReadFreshWater(WaterPipeEdge link) => ReadWater(link.m_FreshFlow, link.m_FreshCapacity,
            (link.m_Flags & WaterPipeEdgeFlags.WaterDisconnected) != 0, (link.m_Flags & WaterPipeEdgeFlags.WaterShortage) != 0, "waterShortage");

        private static Reading ReadSewage(WaterPipeEdge link) => ReadWater(link.m_SewageFlow, link.m_SewageCapacity,
            (link.m_Flags & WaterPipeEdgeFlags.SewageDisconnected) != 0, (link.m_Flags & WaterPipeEdgeFlags.SewageBackup) != 0, "sewageBackup");

        private static Reading ReadWater(int flow, int capacity, bool disconnected, bool limited, string limitFlag)
        {
            if (capacity < 0) return new Reading("INVALID_CAPACITY");
            var flags = new List<string>();
            if (disconnected) flags.Add("disconnected");
            if (limited) flags.Add(limitFlag);
            return new Reading(flow, capacity, flags);
        }

        private readonly struct Reading
        {
            internal Reading(string reason) { Reason = reason; Flow = 0; Capacity = 0; Flags = null; }
            internal Reading(double flow, double capacity, List<string> flags) { Reason = null; Flow = flow; Capacity = capacity; Flags = flags; }
            internal string? Reason { get; }
            internal double Flow { get; }
            internal double Capacity { get; }
            internal List<string>? Flags { get; }
        }

        internal static UtilityEdgeResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
