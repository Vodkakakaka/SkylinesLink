using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using Port = SkylinesLink.Contracts.TrafficResultConnectorsEntriesItem;
using Link = SkylinesLink.Contracts.TrafficResultLinksEntriesItem;
using Handle = SkylinesLink.Contracts.TrafficResultPrioritiesEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeTraffic
    {
        private string Overlay()
        {
            var type = TypeOf(provider, "Traffic.CommonData.ActionOverlayData");
            using var query = Entities.CreateEntityQuery(ComponentType.ReadOnly(type), ComponentType.Exclude<Game.Common.Deleted>());
            if (query.CalculateEntityCount() != 1) throw new ModUnavailable("TRAFFIC_OVERLAY_UNAVAILABLE");
            var data = NativeComponentValues.Read(Entities, query.GetSingletonEntity(), type)!;
            var owner = Get<Entity>(data, "entity");
            if (owner != Entity.Null && owner != Node) throw new ModUnavailable("TRAFFIC_SELECTION_CHANGED");
            return Name(data, "mode")!;
        }

        private string Priority => Name(Tool, "ToolSetMode") switch
        {
            "Yield" => "Yield", "Stop" => "Stop", "Priority" => "RightOfWay", "Reset" => "Default",
            _ => throw new ModUnavailable("TRAFFIC_PRIORITY_REQUIRED"),
        };

        // After priority application the provider leaves the intersection itself
        // as the only point while it rebuilds its lane handles.
        private bool HasPick
        {
            get
            {
                var points = Points();
                return points.Length != 0 && (points.Length != 1 || points[0].m_OriginalEntity != Node);
            }
        }

        private bool Temporary => !((EntityQuery)Field(Mode == Connector ? "_tempConnectionQuery" : "_tempPrioritiesQuery")
            .GetValue(Tool)!).IsEmptyIgnoreFilter;

        private static bool Match(Link row, Port from, Port to) =>
            Resolve(row.From) == Resolve(from.Edge) && row.SourceLane == from.Lane &&
            Resolve(row.To) == Resolve(to.Edge) && row.TargetLane == to.Lane;

        private static void CheckMovements(List<Link> all, List<Link> removed)
        {
            var keep = all.Except(removed).Where(l => !l.Forbidden && !l.Unsafe).ToList();
            foreach (var row in removed.Where(l => !l.Forbidden))
                if (!keep.Any(k => Resolve(k.Source) == Resolve(row.Source)) ||
                    !keep.Any(k => Resolve(k.To) == Resolve(row.To) && k.TargetLane == row.TargetLane) ||
                    Resolve(row.From) != Resolve(row.To) && !keep.Any(k => Resolve(k.From) == Resolve(row.From) &&
                        Resolve(k.To) == Resolve(row.To) && k.Method == row.Method))
                    throw new ModUnavailable("TRAFFIC_MOVEMENT_REQUIRED");
        }

        private List<Handle> Affected(List<Handle> rows, Handle pick) =>
            Name(Tool, "ToolOverlayMode") == "Lane" ? new List<Handle> { pick } :
                rows.Where(r => Resolve(r.Edge) == Resolve(pick.Edge) && r.HandleGroup == pick.HandleGroup).ToList();

        private void CheckPair(Port from, Port to, bool adding)
        {
            if (from.Type != "Source" || to.Type != "Target" || Name(Tool, "ToolModifiers") != "AnyConnector")
                throw new ModUnavailable("TRAFFIC_CONNECTOR_UNAVAILABLE");
            if (!adding) return;
            var utils = TypeOf(provider, "Traffic.Systems.Helpers.ConnectionUtils");
            var type = TypeOf(provider, "Traffic.CommonData.VehicleGroup");
            var a = Enum.Parse(type, from.Vehicles!);
            var b = Enum.Parse(type, to.Vehicles!);
            if (Resolve(from.Edge) == Resolve(to.Edge) || Call(utils, "CanConnect", a, b, false) is not true ||
                Call(utils, "ForceUnsafe", a, b) is not false ||
                Convert.ToUInt32(Call(utils, "CalculatePathMethod", a, b, Get<object>(Tool, "ToolModifiers"))) == 0)
                throw new ModUnavailable("TRAFFIC_INCOMPATIBLE_LANES");
        }

        private static T Find<T>(List<T> rows, Entity key, Func<T, ModEntity> id) where T : class =>
            rows.Find(t => Resolve(id(t)) == key) ?? throw new ModUnavailable("TRAFFIC_LANES_CHANGED");

        private static Port PortAt(List<Port> ports, Entity id) => Find(ports, id, p => p.Ref);
        private static Handle HandleAt(List<Handle> rows, Entity id) => Find(rows, id, p => p.Ref);

        private void DescribePreview(Entity node, TrafficResultState state)
        {
            string overlay = Overlay();
            var points = Points();
            bool direct = overlay == "None";
            if (direct && (Mode == Connector ? Phase != "SelectingTargetConnector" || points.Length != 2 :
                Phase != "ChangingPriority" || points.Length != 1)) return;
            var source = direct ? points[0].m_OriginalEntity : Entity.Null;
            if (direct && (source == node || source == Entity.Null)) return;
            var target = direct && Mode == Connector ? points[1].m_OriginalEntity : Entity.Null;
            if (direct && (source == Entity.Null || Mode == Connector && target == Entity.Null)) return;
            state.Preview = direct ? Mode == Connector ? "Connection" : "Priority" : overlay;
            state.Source = source == Entity.Null ? null : Ref(source);
            state.Target = target == Entity.Null ? null : Ref(target);
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write(state.Ticket!);
            writer.Write(Id(node)); writer.Write(Id(source)); writer.Write(Id(target));
            writer.Write(state.Preview);
            var rules = Rules(node);
            foreach (var rule in rules) writer.Write(Key(rule));
            if (Mode == Priorities)
            {
                var handles = Handles(node);
                foreach (var row in handles) writer.Write(Key(row));
                writer.Write(Name(Tool, "ToolSetMode")!); writer.Write(Name(Tool, "ToolOverlayMode")!);
                state.Affected = direct ? Affected(handles, HandleAt(handles, source)).Count :
                    rules.Count(r => r.Priority != null);
            }
            else
            {
                var ports = Ports(node);
                var links = Links(ports);
                writer.Write(Name(Tool, "ToolModifiers")!);
                foreach (var port in ports) writer.Write(Key(port));
                foreach (var link in links) writer.Write(Key(link));
                state.Affected = direct ? 1 : overlay == "ResetToVanilla" ? rules.Count(r => r.Connections != null) :
                    links.Count(l => overlay == "RemoveUTurns" ? Resolve(l.From) == Resolve(l.To) : l.Unsafe);
            }
            if (Allowed && (!direct || Temporary)) state.Digest = Digest(bytes);
        }

        private TrafficResultState Preview(ModEditor editor, ModCall call, Entity node)
        {
            var data = new TrafficResultState { Ticket = editor.Ticket(call.Scope, Tool) };
            if (data.Ticket == null) throw new ModUnavailable("MOD_TOOL_CHANGED");
            DescribePreview(node, data);
            return data;
        }
    }
}
