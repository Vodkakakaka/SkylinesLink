using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using ElectricityOutside = Game.Objects.ElectricityOutsideConnection;
using WaterOutside = Game.Objects.WaterPipeOutsideConnection;
using Row = SkylinesLink.Contracts.UtilityOutsideResultUtilityOutsideNodesItem;
using Flow = SkylinesLink.Contracts.UtilityOutsideResultUtilityOutsideNodesItemFlowsItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeUtilityOutside
    {
        private const int MaximumMarkers = 256;
        private const int MaximumPageLinks = 512;

        internal static UtilityOutsideResult Capture(World world, EntityReadQuery query, uint frame)
        {
            if (query.UtilityService == "electricity")
                return world.GetExistingSystemManaged<ElectricityFlowSystem>() is { } electricity
                    ? Capture<ElectricityOutside, ElectricityNodeConnection, ElectricityFlowNode, ElectricityFlowEdge>(world.EntityManager,
                        query, frame, electricity.sourceNode, electricity.sinkNode, "kW", static value => value.m_ElectricityNode,
                        static edge => (edge.m_Start, edge.m_End), ReadElectricity)
                    : Unavailable("SOURCE_UNAVAILABLE");
            return world.GetExistingSystemManaged<WaterPipeFlowSystem>() is { } water
                ? Capture<WaterOutside, WaterPipeNodeConnection, WaterPipeNode, WaterPipeEdge>(world.EntityManager,
                    query, frame, water.sourceNode, water.sinkNode, "m3PerGameMonth", static value => value.m_WaterPipeNode,
                    static edge => (edge.m_Start, edge.m_End), ReadWater)
                : Unavailable("SOURCE_UNAVAILABLE");
        }

        private static UtilityOutsideResult Capture<TMarker, TRegistration, TNode, TLink>(EntityManager entities,
            EntityReadQuery query, uint frame, Entity source, Entity sink, string unit, Func<TRegistration, Entity> readNode,
            Func<TLink, (Entity Start, Entity End)> endpoints, Func<NativeFlowLinks.Match<TLink>, NativeFlowLinks.Match<TLink>, List<Flow>> readFlows)
            where TMarker : unmanaged, IComponentData where TRegistration : unmanaged, IComponentData
            where TNode : unmanaged, IComponentData where TLink : unmanaged, IComponentData
        {
            using var directory = entities.CreateEntityQuery(ComponentType.ReadOnly<TMarker>(), ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
            using var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<Owner>(), ComponentType.ReadOnly<TRegistration>(),
                ComponentType.ReadOnly<ConnectedFlowEdge>(), ComponentType.ReadOnly<TLink>());
            var directoryWriters = directory.GetDependency();
            var graphWriters = readers.GetDependency();
            if (!directoryWriters.IsCompleted || !graphWriters.IsCompleted) return Unavailable("SOURCE_BUSY");
            directoryWriters.Complete();
            graphWriters.Complete();
            if (directory.CalculateEntityCount() > MaximumMarkers) return Unavailable("WORK_LIMIT");

            using var markers = directory.ToEntityArray(Allocator.Temp);
            var owners = new HashSet<Entity>();
            int unresolved = 0;
            foreach (var marker in markers)
            {
                if (!entities.TryGetComponent<Owner>(marker, out var owner) ||
                    !NativeEntityRead.Published(entities, owner.m_Owner) || !entities.HasComponent<Node>(owner.m_Owner))
                    unresolved++;
                else if (owner.m_Owner.Index > query.PageOffset)
                    owners.Add(owner.m_Owner);
            }

            var nodes = new List<Entity>(owners);
            nodes.Sort(static (left, right) => left.Index.CompareTo(right.Index));
            int count = Math.Min(EntityReadBroker.WindowSize, nodes.Count);
            var rows = new List<Row>(count);
            int remaining = MaximumPageLinks;
            source = IsNode(source) ? source : Entity.Null;
            sink = IsNode(sink) ? sink : Entity.Null;
            for (int i = 0; i < count; i++)
            {
                var node = nodes[i];
                var trade = entities.TryGetComponent<TRegistration>(node, out var registration) ? readNode(registration) : Entity.Null;
                if (!IsNode(trade) || !entities.HasComponent<TradeNode>(trade)) trade = Entity.Null;
                var (incoming, outgoing) = remaining < 0
                    ? (new NativeFlowLinks.Match<TLink>("WORK_LIMIT"), new NativeFlowLinks.Match<TLink>("WORK_LIMIT"))
                    : NativeFlowLinks.Read(entities, source, trade, sink, endpoints, ref remaining);
                rows.Add(new Row { Node = new() { Index = node.Index, Version = node.Version }, Flows = readFlows(incoming, outgoing) });
            }
            return new UtilityOutsideResultUtilityOutside {
                Kind = "utilityOutside", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                OutsideNetwork = query.UtilityService!, Unit = unit, SimulationFrame = frame, UnresolvedOwnerCount = unresolved,
                NextAfterNodeIndex = nodes.Count > count ? nodes[count - 1].Index : (long?)null, Nodes = rows
            };

            bool IsNode(Entity node) => NativeEntityRead.Published(entities, node) && entities.HasComponent<TNode>(node);
        }

        private static List<Flow> ReadElectricity(NativeFlowLinks.Match<ElectricityFlowEdge> incoming, NativeFlowLinks.Match<ElectricityFlowEdge> outgoing) => new(2) {
            MakeFlow("import", incoming.Edge?.m_Flow, incoming.Reason, true), MakeFlow("export", outgoing.Edge?.m_Flow, outgoing.Reason, true)
        };

        // The native source edge represents fresh-water imports and sewage exports in separate solver channels.
        private static List<Flow> ReadWater(NativeFlowLinks.Match<WaterPipeEdge> incoming, NativeFlowLinks.Match<WaterPipeEdge> outgoing) => new(3) {
            MakeFlow("import", incoming.Edge?.m_FreshFlow, incoming.Reason, false),
            MakeFlow("export", outgoing.Edge?.m_FreshFlow, outgoing.Reason, false),
            MakeFlow("sewageExport", incoming.Edge?.m_SewageFlow, incoming.Reason, false)
        };

        private static Flow MakeFlow(string direction, int? value, string? reason, bool electricity) => value is int flow && flow >= 0
            ? new Flow { Direction = direction, Flow = electricity ? NativeUtilityOverview.ElectricPanelUnits(flow) : flow, Reason = null }
            : new Flow { Direction = direction, Flow = null, Reason = reason ?? "INVALID_FLOW" };

        internal static UtilityOutsideResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
