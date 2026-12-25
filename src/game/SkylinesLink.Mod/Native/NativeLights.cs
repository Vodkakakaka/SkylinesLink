using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Colossal.Entities;
using Game;
using Game.Net;
using Game.Tools;
using Game.UI;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using Phase = SkylinesLink.Contracts.LightsResultPhasesEntriesItem;
using Member = SkylinesLink.Contracts.LightsResultMembersEntriesItem;
using Mask = SkylinesLink.Contracts.LightsResultMasksEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeLights
    {
        private const string Components = "TrafficLightManager.Code.Components.";
        private const string Payloads = "TrafficLightManager.Code.Systems.UI.UITypes+";
        private readonly Assembly provider;
        private readonly ToolBaseSystem tool;
        private readonly object ui;
        private readonly EntityManager entities;
        private Entity Selected => Get<Entity>(ui, "m_SelectedTrafficLightGroupEntity");
        private object Mode => Call(ui, "GetToolState")!;
        private bool Active => ReferenceEquals(ModEditor.Tools(tool.World).activeTool, tool) && tool.Enabled;

        private NativeLights(World world)
        {
            provider = NativeActiveMods.Loaded("139487", "TrafficLightManager.Code", "1.7.12.0", "90d09885b59f4a378011d584d9a7551a")
                ?? throw new ModUnavailable("LIGHT_MANAGER_NOT_LOADED_OR_UNSUPPORTED");
            ui = SystemOf(world, provider, "TrafficLightManager.Code.Systems.UI.UISystem");
            tool = (ToolBaseSystem)SystemOf(world, provider, "TrafficLightManager.Code.Systems.Tool.ToolSystem");
            entities = world.EntityManager;
        }

        private object? Component(Entity subject, string type) =>
            NativeComponentValues.Read(entities, subject, TypeOf(provider, Components + type));
        private object[] Buffer(Entity subject, string type) =>
            Items(NativeComponentValues.Buffer(entities, subject, TypeOf(provider, Components + type))).ToArray();

        private Entity GroupOf(Entity node) =>
            Component(node, "CustomTrafficLights") is { } value ? Get<Entity>(value, "m_TrafficLightGroupEntity") : Entity.Null;

        private Entity[] Members(Entity group)
        {
            if (!NativeEntityRead.Published(entities, group) || Component(group, "TrafficLightGroup") == null)
                throw new ModUnavailable("LIGHT_GROUP_UNAVAILABLE");
            var members = Buffer(group, "TrafficLightsMemberRef").Select(row => Get<Entity>(row, "m_Entity")).ToArray();
            if (members.Length == 0 || members.Distinct().Count() != members.Length ||
                members.Any(node => !NativeEntityRead.Published(entities, node) || GroupOf(node) != group))
                throw new ModUnavailable("LIGHT_MEMBERS_CHANGED");
            return members;
        }

        private string? GroupName(Entity group)
        {
            var names = tool.World.GetExistingSystemManaged<NameSystem>() ?? throw new ModUnavailable("NAME_SYSTEM_UNAVAILABLE");
            return names.TryGetCustomName(group, out var name) && !string.IsNullOrWhiteSpace(name) ? name : null;
        }

        private static string? Text(object item, string field)
        {
            var value = Name(item, field);
            return string.IsNullOrEmpty(value) ? null : value;
        }

        private static Phase PhaseAt(object value, int index)
        {
            var options = Get<Enum>(value, "m_Options");
            bool Has(string bit) => options.HasFlag((Enum)Enum.Parse(options.GetType(), bit));
            return new Phase {
                Index = index, Name = Text(value, "m_Name"), Template = Text(value, "m_BindTemplate"),
                Bound = Has("BindWithTemplate"), MinimumDuration = Get<ushort>(value, "m_MinimumDuration"),
                MaximumDuration = Get<ushort>(value, "m_MaximumDuration"), Priority = Get<int>(value, "m_Priority"),
                TurnsSinceLastRun = Get<ushort>(value, "m_TurnsSinceLastRun"), CarLaneOccupied = Get<ushort>(value, "m_CarLaneOccupied"),
                PublicCarLaneOccupied = Get<ushort>(value, "m_PublicCarLaneOccupied"), TrackLaneOccupied = Get<ushort>(value, "m_TrackLaneOccupied"),
                PedestrianLaneOccupied = Get<ushort>(value, "m_PedestrianLaneOccupied"),
                TargetDurationMultiplier = Get<float>(value, "m_TargetDurationMultiplier"),
                CarLaneOccupiedMultiplier = Get<float>(value, "m_CarLaneOccupiedMultiplier"),
                TrackLaneOccupiedMultiplier = Get<float>(value, "m_TrackLaneOccupiedMultiplier"),
                PedestrianLaneOccupiedMultiplier = Get<float>(value, "m_PedestrianLaneOccupiedMultiplier"),
                IntervalFactor = Get<float>(value, "m_IntervalFactor"), PrioritiseTrack = Has("PrioritiseTrack"),
                PrioritisePublicCar = Has("PrioritisePublicCar"), PrioritisePedestrian = Has("PrioritisePedestrian"),
                LinkedWithNextPhase = Has("LinkedWithNextPhase"),
            };
        }

        private List<Phase> Phases(Entity group)
        {
            var values = Buffer(group, "CustomPhaseData");
            if (values.Length > 16) throw new ModUnavailable("LIGHT_PHASE_LIMIT_EXCEEDED");
            return values.Select(PhaseAt).ToList();
        }

        private static Mask MaskAt(object value, bool lane)
        {
            long Bits(object owner, string name) => Get<ushort>(Get<object>(owner, name), "m_GoGroupMask");
            List<long> Turns(string name)
            {
                var turn = Get<object>(value, name);
                return new() { Bits(turn, "m_Left"), Bits(turn, "m_Straight"), Bits(turn, "m_Right"), Bits(turn, "m_UTurn") };
            }
            var subject = Get<Entity>(value, lane ? "m_SubLane" : "m_Edge");
            if (subject == Entity.Null) throw new ModUnavailable("LIGHT_MASK_UNBOUND");
            return new Mask
            {
                Ref = Ref(subject), PerLane = !lane && (Convert.ToUInt32(ModApi.Read(value, "m_Options")) & 1u) != 0,
                Car = Turns("m_Car"), PublicCar = lane ? new() : Turns("m_PublicCar"), Track = Turns("m_Track"),
                Pedestrians = lane ? new() { Bits(value, "m_Pedestrian") } :
                    new() { Bits(value, "m_PedestrianStopLine"), Bits(value, "m_PedestrianNonStopLine") },
            };
        }

        // Only editing inputs belong in the digest. Timers, live demand and the
        // current phase continue to change while the simulation runs.
        private string Signature(Entity group, Entity[] members, List<Phase> phases)
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write(Id(group));
            writer.Write(GroupName(group) ?? "");
            writer.Write(phases.Count);
            foreach (var phase in phases)
            {
                writer.Write(phase.Name ?? ""); writer.Write(phase.Template ?? ""); writer.Write(phase.Bound);
                writer.Write(phase.MinimumDuration); writer.Write(phase.MaximumDuration); writer.Write(phase.TargetDurationMultiplier);
                writer.Write(phase.CarLaneOccupiedMultiplier); writer.Write(phase.TrackLaneOccupiedMultiplier);
                writer.Write(phase.PedestrianLaneOccupiedMultiplier); writer.Write(phase.IntervalFactor);
                writer.Write(phase.PrioritiseTrack); writer.Write(phase.PrioritisePublicCar);
                writer.Write(phase.PrioritisePedestrian); writer.Write(phase.LinkedWithNextPhase);
            }
            foreach (var member in members)
            {
                writer.Write(Id(member));
                void Record(bool lane)
                {
                    var masks = Buffer(member, lane ? "SubLaneGroupMask" : "EdgeGroupMask");
                    writer.Write(masks.Length);
                    foreach (var item in masks)
                    {
                        var mask = MaskAt(item, lane);
                        writer.Write(Id(Resolve(mask.Ref))); writer.Write(mask.PerLane);
                        foreach (long value in mask.Car) writer.Write(value);
                        foreach (long value in mask.PublicCar) writer.Write(value);
                        foreach (long value in mask.Track) writer.Write(value);
                        foreach (long value in mask.Pedestrians) writer.Write(value);
                    }
                }
                Record(false);
                Record(true);
            }
            return Digest(bytes);
        }

        internal static LightsResult Read(ModEditor editor, World world, WorldContextSnapshot scope, LightsQuery query)
        {
            var api = new NativeLights(world);
            var source = query.Scope;
            if (query.Topic is LightsQueryTopicState)
                return new LightsResultState
                {
                    Kind = "state", Scope = source, Active = api.Active, Mode = api.Mode.ToString()!,
                    Ticket = editor.Ticket(scope, api.tool), Group = api.Selected == Entity.Null ? null : Ref(api.Selected),
                    Display = (int)Call(api.ui, "GetDisplayPhaseIndex")!,
                };
            if (query.Topic is LightsQueryTopicNode n)
            {
                var node = Resolve(n.Ref);
                if (!NativeEntityRead.Published(api.entities, node) || !api.entities.HasComponent<Node>(node))
                    throw new ModUnavailable("NODE_UNAVAILABLE");
                var current = api.GroupOf(node);
                return new LightsResultNode
                {
                    Kind = "node", Scope = source, Ref = n.Ref,
                    Signal = api.entities.HasComponent<TrafficLights>(node),
                    Selectable = api.Active && Call(api.tool, "IsValidEntity", node) is true,
                    Group = current == Entity.Null ? null : Ref(current),
                };
            }

            var key = query.Topic switch
            {
                LightsQueryTopicGroup q => q.Group, LightsQueryTopicMembers q => q.Group,
                LightsQueryTopicPhases q => q.Group, LightsQueryTopicMasks q => q.Group,
                _ => throw new ModUnavailable("MOD_QUERY_UNAVAILABLE"),
            };
            var group = Resolve(key);
            var members = api.Members(group);
            if (query.Topic is LightsQueryTopicMembers m)
            {
                int rev = Revision(members.Select(Id).Prepend(Id(group)));
                var window = new Window(m.Page, rev, members.Length);
                var rows = new List<Member>();
                for (int i = window.Offset; i < window.End; i++)
                {
                    var node = members[i];
                    rows.Add(new Member {
                        Ref = Ref(node), Signal = api.entities.HasComponent<TrafficLights>(node),
                        Edges = api.entities.TryGetBuffer<ConnectedEdge>(node, true, out var edges) ? edges.Length : 0,
                        Lanes = api.entities.TryGetBuffer<SubLane>(node, true, out var lanes) ? lanes.Length : 0,
                    });
                }
                return new LightsResultMembers {
                    Kind = "members", Scope = source, Group = key, Revision = rev, Offset = window.Offset,
                    Total = members.Length, Next = window.Next, Entries = rows,
                };
            }
            if (query.Topic is LightsQueryTopicMasks masks)
            {
                var node = Resolve(masks.Node);
                if (!members.Contains(node)) throw new ModUnavailable("LIGHT_MEMBERS_CHANGED");
                bool lane = masks.Role == "lane";
                var values = api.Buffer(node, lane ? "SubLaneGroupMask" : "EdgeGroupMask");
                var rows = values.Select(e => MaskAt(e, lane)).ToList();
                int rev = Revision(rows.Select(x => Id(Resolve(x.Ref)) + "/" + x.PerLane + "/" +
                    string.Join(",", x.Car.Concat(x.PublicCar).Concat(x.Track).Concat(x.Pedestrians)))
                    .Prepend(Id(group) + "/" + Id(node) + "/" + masks.Role));
                var window = new Window(masks.Page, rev, rows.Count);
                return new LightsResultMasks {
                    Kind = "masks", Scope = source, Group = key, Node = masks.Node, Role = masks.Role,
                    Offset = window.Offset, Total = rows.Count, Revision = rev, Next = window.Next,
                    Entries = rows.GetRange(window.Offset, window.End - window.Offset),
                };
            }
            var phases = api.Phases(group);
            var digest = api.Signature(group, members, phases);
            if (query.Topic is LightsQueryTopicPhases p)
            {
                int rev = Revision(new[] { digest });
                var window = new Window(p.Page, rev, phases.Count);
                return new LightsResultPhases
                {
                    Kind = "phases", Scope = source, Group = key, Revision = rev, Total = phases.Count,
                    Offset = window.Offset, Next = window.Next, Entries = phases.GetRange(window.Offset, window.End - window.Offset),
                };
            }
            var record = api.Component(group, "TrafficLightGroup")!;
            var system = SystemOf(world, api.provider, "TrafficLightManager.Code.Systems.Simulation.TrafficLightGroupSystem");
            return new LightsResultGroup
            {
                Kind = "group", Scope = source, Group = key, Digest = digest, Name = api.GroupName(group),
                Members = members.Length, Phases = phases.Count, Timer = Get<uint>(record, "m_Timer"),
                Target = Get<float>(record, "m_TargetDuration"), Current = Get<byte>(record, "m_CurrentSignalGroup") - 1,
                Manual = Get<byte>(record, "m_ManualSignalGroup") - 1,
                UpdateInterval = (int)Call(system, "GetUpdateInterval", SystemUpdatePhase.GameSimulation)!,
            };
        }
    }
}
