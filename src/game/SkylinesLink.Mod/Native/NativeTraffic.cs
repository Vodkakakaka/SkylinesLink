using System;
using System.Linq;
using System.Reflection;
using Colossal.Entities;
using Game.Net;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using static SkylinesLink.Mod.Native.ModApi;
using CompositionFlags = Game.Prefabs.CompositionFlags;
using LaneFlags = Game.Prefabs.LaneFlags;
using NetCompositionLane = Game.Prefabs.NetCompositionLane;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeTraffic
    {
        private const string Connector = "LaneConnector";
        private const string Priorities = "Priorities";
        private const string Ui = "Traffic.UISystems.ModUISystem";
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly World world;
        private readonly Assembly provider;
        private readonly ToolSystem tools;
        private readonly object ui;
        private readonly ToolBaseSystem connector;
        private readonly ToolBaseSystem priorities;
        private ToolBaseSystem Tool => tools.activeTool;
        private string? Mode => Tool == connector ? Connector : Tool == priorities ? Priorities : null;
        private Entity Node => Mode == null ? Entity.Null : Get<Entity>(Get<object>(ui, "SelectedIntersection"), "entity");
        private string? Phase => Mode == null ? null : Name(Tool, "ToolState");
        private bool Allowed => Mode != null && Tool.Enabled && !tools.ignoreErrors && Name(Tool, "ToolMode") == "Default" &&
            Handler("IsApplyAllowed").Invoke(Tool, new object[] { false }) is true;

        private NativeTraffic(World world)
        {
            this.world = world;
            provider = NativeActiveMods.Loaded("80095", "Traffic", "0.2.14.2", "64dc4c371d4344b99c682aa762e2d6ae")
                ?? throw new ModUnavailable("TRAFFIC_NOT_LOADED_OR_UNSUPPORTED");
            tools = ModEditor.Tools(world);
            ui = SystemOf(world, provider, Ui);
            connector = (ToolBaseSystem)SystemOf(world, provider, "Traffic.Tools.LaneConnectorToolSystem");
            priorities = (ToolBaseSystem)SystemOf(world, provider, "Traffic.Tools.PriorityToolSystem");
        }

        private MethodInfo Handler(string name) =>
            Tool.GetType().GetMethod(name, Private | BindingFlags.DeclaredOnly) is { } method &&
            method.DeclaringType?.Assembly == provider ? method : throw new ModUnavailable("TRAFFIC_API_UNAVAILABLE");

        private NativeList<ControlPoint> Points()
        {
            var args = new object[] { default(JobHandle) };
            var points = (NativeList<ControlPoint>)Call(Tool, "GetControlPoints", args)!;
            ((JobHandle)args[0]).Complete();
            return points;
        }

        private Action InvokeOption(string name, string type, string option)
        {
            var callback = Callback<Delegate>(provider, "Traffic", name, ui);
            var value = Enum.Parse(TypeOf(provider, Ui + "+" + type), option);
            return () => callback.DynamicInvoke(value);
        }

        private TrafficResultState State(ModEditor editor, WorldContextSnapshot scope, ModScope source)
        {
            var node = Node;
            var data = new TrafficResultState {
                Kind = "state", Scope = source, Active = Mode != null, Mode = Mode, Allowed = Allowed, Phase = Phase,
                Ticket = Mode == null ? null : editor.Ticket(scope, Tool), Node = node == Entity.Null ? null : Ref(node),
                Priority = Mode == Priorities ? Name(Tool, "ToolSetMode") : null,
                Overlay = Mode == Priorities ? Name(Tool, "ToolOverlayMode") : null,
                Modifiers = Mode == Connector ? Name(Tool, "ToolModifiers") : null,
            };
            if (node != Entity.Null && data.Ticket != null) DescribePreview(node, data);
            if (data.Digest != editor.Preview) data.Digest = null;
            return data;
        }

        internal static void Apply(ModEditor editor, ModCall call, TrafficApplyQueryTarget target)
        {
            var api = new NativeTraffic(call.World);
            if (target is TrafficApplyQueryTargetOpen open)
            {
                var activate = api.InvokeOption("toggleTool", "ModTool", open.Mode);
                editor.Open(call, activate, t => t == (open.Mode == Connector ? api.connector : api.priorities),
                    () => api.Node == Entity.Null);
                return;
            }
            if (target is TrafficApplyQueryTargetRelease release)
            {
                if (api.Mode == null || Name(api.Tool, "ToolMode") != "Default")
                    throw new ModUnavailable("TRAFFIC_TOOL_INACTIVE_OR_BUSY");
                editor.Release(call, api.Tool, release.Ticket, api.InvokeOption("toggleTool", "ModTool", "None"));
                return;
            }
            string ticket = target switch
            {
                TrafficApplyQueryTargetSelect t => t.Ticket,
                TrafficApplyQueryTargetPriorityMode t => t.Ticket,
                TrafficApplyQueryTargetOverlay t => t.Ticket,
                TrafficApplyQueryTargetPreview t => t.Ticket,
                TrafficApplyQueryTargetCancel t => t.Ticket,
                TrafficApplyQueryTargetApply t => t.Ticket,
                TrafficApplyQueryTargetConnection t => t.Ticket,
                TrafficApplyQueryTargetPriority t => t.Ticket,
                _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            editor.Require(call, api.Mode == null ? null : api.Tool, ticket);
            if (Name(api.Tool, "ToolMode") != "Default") throw new ModUnavailable("TRAFFIC_BUSY");
            switch (target)
            {
                case TrafficApplyQueryTargetSelect t:
                    api.Select(editor, call, Resolve(t.Node));
                    return;
                case TrafficApplyQueryTargetPriorityMode t:
                    api.SetMode(call, "ToolSetMode", "toolMode", t.Expected, t.Desired);
                    return;
                case TrafficApplyQueryTargetOverlay t:
                    api.SetMode(call, "ToolOverlayMode", "overlayMode", t.Expected, t.Desired);
                    return;
            }
            var node = target switch
            {
                TrafficApplyQueryTargetPreview t => Resolve(t.Node),
                TrafficApplyQueryTargetCancel t => Resolve(t.Node),
                TrafficApplyQueryTargetApply t => Resolve(t.Node),
                TrafficApplyQueryTargetConnection t => Resolve(t.Node),
                TrafficApplyQueryTargetPriority t => Resolve(t.Node),
                _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            if (node == Entity.Null || api.Node != node) throw new ModUnavailable("TRAFFIC_SELECTION_CHANGED");
            ModEditor.RequireRoadNode(call.World, node);
            api.Edit(editor, call, node, target);
        }

        private void SetMode(ModCall call, string key, string binding, string expected, string desired)
        {
            if (Mode != Priorities || Overlay() != "None" || HasPick)
                throw new ModUnavailable("PRIORITY_MODE_UNAVAILABLE");
            var option = Get<object>(Tool, key);
            if (!Change(call, option.ToString(), expected, desired)) return;
            int value = EnumIndex(option, desired);
            var apply = Callback<Action<int>>(provider, "Traffic", binding, ui);
            call.Submit(() => apply(value));
            if (Name(Tool, key) == desired) call.Finish("TRAFFIC_MODE_CONFIRMED", "changed", desired);
            else call.Fail("TRAFFIC_MODE_UNCONFIRMED");
        }

        private void CheckIntersection(Entity node)
        {
            ModEditor.RequireRoadNode(world, node);
            if (Entities.HasComponent<Roundabout>(node)) throw new ModUnavailable("TRAFFIC_ROUNDABOUT_UNSUPPORTED");
            if (Mode == Connector && Handler("IsCompatibleRaycastResult").Invoke(Tool, new object[] { node }) is not true)
                throw new ModUnavailable("TRAFFIC_INCOMPATIBLE_NODE");
            int roads = 0;
            foreach (var item in Entities.GetBuffer<ConnectedEdge>(node, true))
            {
                var key = item.m_Edge;
                if (!NativeEntityRead.Published(Entities, key) || !Entities.TryGetComponent<Edge>(key, out var edge) ||
                    edge.m_Start != node && edge.m_End != node) throw new ModUnavailable("TRAFFIC_LANES_CHANGED");
                // The provider clears these restrictions as a side effect of entering its editor.
                if (Mode == Connector && Entities.TryGetComponent<Upgraded>(key, out var flags))
                {
                    var side = edge.m_Start == node ? flags.m_Flags.m_Left : flags.m_Flags.m_Right;
                    if ((side & (CompositionFlags.Side.ForbidLeftTurn | CompositionFlags.Side.ForbidRightTurn |
                        CompositionFlags.Side.ForbidStraight)) != 0) throw new ModUnavailable("TRAFFIC_TURN_RESTRICTIONS_PRESENT");
                }
                if (Mode != Priorities || !Entities.TryGetComponent<Composition>(key, out var composition) ||
                    !Entities.TryGetBuffer<NetCompositionLane>(composition.m_Edge, true, out var lanes)) continue;
                foreach (var lane in lanes)
                    if ((lane.m_Flags & LaneFlags.Road) != 0) { roads++; break; }
            }
            if (Mode == Priorities && roads < 3) throw new ModUnavailable("TRAFFIC_ROAD_JUNCTION_REQUIRED");
        }

        private FieldInfo Field(string name) => Tool.GetType().GetField(name, Private | BindingFlags.DeclaredOnly)
            ?? throw new ModUnavailable("TRAFFIC_API_UNAVAILABLE");

        private void Select(ModEditor editor, ModCall call, Entity node)
        {
            if (!Allowed || Phase != "Default" || Node != Entity.Null)
                throw new ModUnavailable("TRAFFIC_SELECT_UNAVAILABLE");
            CheckIntersection(node);
            var points = Points();
            var state = Field("_state");
            var value = Enum.Parse(state.FieldType, Mode == Connector ? "SelectingSourceConnector" : "ChangingPriority");
            var select = Handler("SelectIntersectionNode");
            var active = Tool;
            call.Submit(() =>
            {
                points.Clear();
                state.SetValue(active, value);
                // The provider can switch the selection before its helper job fails.
                // Keep release available for this exact selection only.
                editor.Track(() => Node == node);
                ((JobHandle)select.Invoke(active, new object[] { default(JobHandle), node })!).Complete();
            });
            call.Follow(8, () =>
            {
                if (Tool != active || Node != node) throw new ModUnavailable("TRAFFIC_SELECTION_CHANGED");
                int count = Mode == Connector ? Ports(node).Count : Handles(node).Count;
                if (count > 0) call.Finish("TRAFFIC_INTERSECTION_SELECTED", "prepared", Id(node), count);
            });
        }
    }
}
