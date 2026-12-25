using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Entities;
using Game.Net;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using PathNode = Game.Pathfind.PathNode;
using static SkylinesLink.Mod.Native.ModApi;
using Port = SkylinesLink.Contracts.TrafficResultConnectorsEntriesItem;
using Link = SkylinesLink.Contracts.TrafficResultLinksEntriesItem;
using Handle = SkylinesLink.Contracts.TrafficResultPrioritiesEntriesItem;
using Rule = SkylinesLink.Contracts.TrafficResultRulesEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeTraffic
    {
        private const string Lanes = "Traffic.Components.LaneConnections.";
        private const string Signs = "Traffic.Components.PrioritySigns.";
        private EntityManager Entities => world.EntityManager;

        private IEnumerable<object> Rows(Entity owner, string type) =>
            NativeComponentValues.Buffer(Entities, owner, TypeOf(provider, type)).Cast<object>();

        // Helpers exist only while the corresponding tool is editing this node.
        private IEnumerable<(Entity key, object value)> Helpers(Entity node, string type)
        {
            var component = TypeOf(provider, type);
            using var query = Entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly(component) },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Game.Common.Deleted>() },
            });
            using var keys = query.ToEntityArray(Allocator.Temp);
            var output = new List<(Entity, object)>();
            foreach (var key in keys)
            {
                if (NativeComponentValues.Read(Entities, key, component) is { } value && Get<Entity>(value, "node") == node)
                    output.Add((key, value));
            }
            output.Sort((a, b) => a.Item1.Index.CompareTo(b.Item1.Index));
            return output;
        }

        private List<Port> Ports(Entity node)
        {
            var rows = new List<Port>();
            foreach (var (key, helper) in Helpers(node, Lanes + "Connector"))
            {
                var indices = Get<int2>(helper, "carriagewayAndGroupIndex");
                var point = Get<float3>(helper, "position");
                rows.Add(new Port {
                    Ref = Ref(key), Edge = Ref(Get<Entity>(helper, "edge")), Type = Name(helper, "connectorType")!,
                    Lane = Get<int>(helper, "laneIndex"), Group = indices.y, Carriageway = indices.x,
                    Vehicles = Name(helper, "vehicleGroup"), Position = new ModPoint { X = point.x, Z = point.z },
                });
            }
            return rows;
        }

        private List<Link> Links(List<Port> ports)
        {
            var output = new List<Link>();
            var targets = ports.Where(p => p.Type == "Target").ToLookup(t => (Resolve(t.Edge), t.Lane));
            foreach (var port in ports.Where(p => p.Type == "Source"))
            foreach (var item in Rows(Resolve(port.Ref), Lanes + "LaneConnection"))
            foreach (var link in Rows(Get<Entity>(item, "connection"), Lanes + "Connection"))
            {
                var from = Get<Entity>(link, "sourceEdge");
                var to = Get<Entity>(link, "targetEdge");
                long start = Get<PathNode>(link, "sourceNode").GetLaneIndex() & 255;
                long end = Get<PathNode>(link, "targetNode").GetLaneIndex() & 255;
                if (from != Resolve(port.Edge) || start != port.Lane) throw new ModUnavailable("TRAFFIC_LANES_CHANGED");
                var matches = targets[(to, end)].Take(2).ToArray();
                output.Add(new Link {
                    Source = port.Ref, Target = matches.Length == 1 ? matches[0].Ref : null,
                    From = Ref(from), To = Ref(to), SourceLane = start, TargetLane = end,
                    Method = Name(link, "method"), Unsafe = Get<bool>(link, "isUnsafe"), Forbidden = Get<bool>(link, "isForbidden"),
                });
            }
            return output;
        }

        private List<Handle> Handles(Entity node)
        {
            var rows = new List<Handle>();
            foreach (var (key, helper) in Helpers(node, Signs + "LaneHandle"))
            {
                var lane = Get<int3>(helper, "laneIndex");
                rows.Add(new Handle {
                    Ref = Ref(key), Edge = Ref(Get<Entity>(helper, "edge")), Lane = lane.x, Group = lane.y,
                    Carriageway = lane.z, HandleGroup = Get<int>(helper, "handleGroup"),
                    Current = Name(helper, "priority")!, Original = Name(helper, "originalPriority")!,
                });
            }
            return rows;
        }

        private List<Rule> Rules(Entity node)
        {
            var rows = new List<Rule>();
            foreach (var edge in Entities.GetBuffer<ConnectedEdge>(node, true))
            {
                var key = edge.m_Edge;
                if (!Entities.TryGetComponent<Edge>(key, out var data)) continue;
                bool start = data.m_Start == node;
                foreach (var row in Rows(key, Signs + "LanePriority"))
                    if (Get<bool>(row, "isEnd") != start)
                        rows.Add(new Rule { Edge = Ref(key), Start = start, Lane = Get<int3>(row, "laneIndex").x,
                            Priority = Name(row, "priority") });
            }
            foreach (var row in Rows(node, Lanes + "ModifiedLaneConnections"))
            {
                var road = Get<Entity>(row, "edgeEntity");
                var owner = Get<Entity>(row, "modifiedConnections");
                if (!Entities.TryGetComponent<Edge>(road, out var data) || !Entities.Exists(owner))
                    throw new ModUnavailable("TRAFFIC_LANES_CHANGED");
                rows.Add(new Rule { Edge = Ref(road), Start = data.m_Start == node, Lane = Get<int>(row, "laneIndex"),
                    Connections = Rows(owner, Lanes + "GeneratedConnection").Count() });
            }
            return rows;
        }

        private static string Key(Port p) => $"{Id(Resolve(p.Ref))}/{Id(Resolve(p.Edge))}/{p.Lane}/{p.Type}/{p.Vehicles}/{p.Group}/{p.Carriageway}/{p.Position.X:R}/{p.Position.Z:R}";
        private static string Key(Link l) => $"{Id(Resolve(l.Source))}/{(l.Target == null ? "-" : Id(Resolve(l.Target)))}/{Id(Resolve(l.From))}/{Id(Resolve(l.To))}/{l.SourceLane}/{l.TargetLane}/{l.Method}/{l.Unsafe}/{l.Forbidden}";
        private static string Key(Handle h) => $"{Id(Resolve(h.Ref))}/{Id(Resolve(h.Edge))}/{h.Lane}/{h.Group}/{h.Carriageway}/{h.HandleGroup}/{h.Current}/{h.Original}";
        private static string Key(Rule r) => $"{Id(Resolve(r.Edge))}/{r.Start}/{r.Lane}/{r.Priority}/{r.Connections}";

        internal static TrafficResult Read(ModEditor editor, World world, WorldContextSnapshot scope, TrafficQuery query)
        {
            var api = new NativeTraffic(world);
            if (query.Topic is TrafficQueryTopicState) return api.State(editor, scope, query.Scope);
            var key = query.Topic switch
            {
                TrafficQueryTopicConnectors q => q.Node,
                TrafficQueryTopicLinks q => q.Node,
                TrafficQueryTopicPriorities q => q.Node,
                TrafficQueryTopicRules q => q.Node,
                _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            var node = Resolve(key);
            if (!NativeEntityRead.Published(api.Entities, node) || !api.Entities.HasBuffer<ConnectedEdge>(node))
                throw new ModUnavailable("ROAD_NODE_UNAVAILABLE");
            if (query.Topic is not TrafficQueryTopicRules && (api.Node != node ||
                api.Mode != (query.Topic is TrafficQueryTopicPriorities ? Priorities : Connector)))
                throw new ModUnavailable("TRAFFIC_NODE_NOT_SELECTED");
            switch (query.Topic)
            {
                case TrafficQueryTopicConnectors p:
                {
                    var rows = api.Ports(node);
                    int revision = Revision(rows.Select(Key).Prepend(Id(node)));
                    var window = new Window(p.Page, revision, rows.Count);
                    return new TrafficResultConnectors {
                        Kind = p.Kind, Scope = query.Scope, Node = key, Revision = revision, Total = rows.Count,
                        Offset = window.Offset, Next = window.Next, Entries = rows.GetRange(window.Offset, window.End - window.Offset),
                    };
                }
                case TrafficQueryTopicLinks p:
                {
                    var rows = api.Links(api.Ports(node));
                    int revision = Revision(rows.Select(Key).Prepend(Id(node)));
                    var window = new Window(p.Page, revision, rows.Count);
                    return new TrafficResultLinks {
                        Kind = p.Kind, Scope = query.Scope, Node = key, Revision = revision, Total = rows.Count,
                        Offset = window.Offset, Next = window.Next, Entries = rows.GetRange(window.Offset, window.End - window.Offset),
                    };
                }
                case TrafficQueryTopicPriorities p:
                {
                    var rows = api.Handles(node);
                    int revision = Revision(rows.Select(Key).Prepend(Id(node)));
                    var window = new Window(p.Page, revision, rows.Count);
                    return new TrafficResultPriorities {
                        Kind = p.Kind, Scope = query.Scope, Node = key, Revision = revision, Total = rows.Count,
                        Offset = window.Offset, Next = window.Next, Entries = rows.GetRange(window.Offset, window.End - window.Offset),
                    };
                }
                case TrafficQueryTopicRules p:
                {
                    var rows = api.Rules(node);
                    int revision = Revision(rows.Select(Key).Prepend(Id(node)));
                    var window = new Window(p.Page, revision, rows.Count);
                    return new TrafficResultRules {
                        Kind = p.Kind, Scope = query.Scope, Node = key, Revision = revision, Total = rows.Count,
                        Offset = window.Offset, Next = window.Next, Entries = rows.GetRange(window.Offset, window.End - window.Offset),
                    };
                }
                default: throw new ModUnavailable("MOD_ACTION_UNAVAILABLE");
            }
        }
    }
}
