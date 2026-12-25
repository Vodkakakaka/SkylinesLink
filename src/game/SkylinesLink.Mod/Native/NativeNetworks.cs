using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Prefabs;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using Pick = SkylinesLink.Contracts.NetworksResultSelectionEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeNetworks
    {
        private readonly Assembly provider;
        private readonly World world;
        private readonly ToolSystem tools;
        private readonly Type baseTool;
        private readonly ToolBaseSystem? active;
        private ToolBaseSystem Tool => active ?? throw new ModUnavailable("NETWORK_TOOL_INACTIVE");
        private string? Mode => active == null ? null : Label(active.GetPrefab(), "Id");
        private bool RoadShape => Mode is "ShapeCurve" or "ShapeSlope";
        private bool Path => RoadShape || Mode == "Parallel";
        private bool Selectable => Path || Mode is "Connect" or "SuperNode";
        private bool Manual => Selectable || NodeMode || Mode == "Generate";
        private Entity[] Selected => Selectable ? (Entity[])Call(Tool, "GetSelectedNodes")! : Array.Empty<Entity>();
        private bool Anarchy => tools.ignoreErrors || active != null && Get<bool>(active, "AnarchyEnabled");
        private bool Allowed => active != null && !Anarchy && Call(active, "GetAllowApply") is true;
        private bool NodeMode => Mode is "AddNode" or "RemoveNode";
        private bool Ready => Allowed && !WrongTemplate && (NodeMode ? Pinned.HasValue :
            Manual && Name(Tool, "Phase") == "Ready" && Get<bool>(Tool, "CanApply") &&
            Selected.Length >= Get<int>(Tool, "ApplyMinNodeCount"));

        private NativeNetworks(World world)
        {
            this.world = world;
            provider = NativeActiveMods.Loaded("133736", "NetworkTools", "1.7.0.0", "cccba776d2144c1da0bfa18b2fa184a7")
                ?? throw new ModUnavailable("NETWORK_TOOLS_NOT_LOADED_OR_UNSUPPORTED");
            tools = ModEditor.Tools(world);
            baseTool = TypeOf(provider, "NetworkTools.Systems.Tools.NT_BaseToolSystem");
            if (baseTool.IsInstanceOfType(tools.activeTool) && tools.activeTool.GetType().Assembly == provider &&
                tools.activeTool.Enabled) active = tools.activeTool;
        }

        private T Trigger<T>(string key) where T : Delegate =>
            Callback<T>(provider, "NetworkTools", "TRIGGER:" + key,
                SystemOf(world, provider, "NetworkTools.Systems.UI.NT_UISystem"));

        private bool Eligible(Entity entity) =>
            NativeEntityRead.Published(world.EntityManager, entity) && world.EntityManager.HasComponent(entity,
                ComponentType.ReadOnly(TypeOf(provider, "NetworkTools.Components.NT_Eligible")));

        internal static NetworksResult Read(ModEditor editor, World world, WorldContextSnapshot scope, NetworksQuery query)
        {
            var api = new NativeNetworks(world);
            var source = query.Scope;
            if (query.Topic is NetworksQueryTopicModes)
            {
                var names = new[] { "AddNode", "RemoveNode", "SlideNode", "SuperNode", "ShapeSlope", "ShapeCurve",
                    "Connect", "Parallel", "Generate" };
                return new NetworksResultModes { Kind = "modes", Scope = source,
                    Entries = names.Select(mode => new NetworksResultModesEntriesItem {
                        Mode = mode, Available = api.FindMode(mode) is { } prefab && Get<bool>(prefab, "Active"),
                    }).ToList() };
            }
            if (query.Topic is NetworksQueryTopicState)
            {
                var current = api.active;
                return new NetworksResultState
                {
                    Kind = "state", Scope = source, Active = current != null, Ticket = editor.Ticket(scope, current),
                    Mode = api.Mode, Phase = Name(current, "Phase"), Selection = api.Selected.Length,
                    PathNodes = api.Path ? Get<int>(api.Tool, "PathNodeCount") : 0,
                    PathEdges = api.Path ? Get<int>(api.Tool, "PathEdgeCount") : 0,
                    Parameters = current == null ? 0 : api.Parameters.Length,
                    Snaps = Name(current, "SelectedSnaps"), AvailableSnaps = Name(current, "AvailableSnaps"),
                    Targets = Name(current, "SelectedTargets"), AvailableTargets = Name(current, "AvailableTargets"),
                    Views = Name(current, "SelectedViews"), AvailableViews = Name(current, "AvailableViews"),
                    Anarchy = api.Anarchy, Manual = api.Manual, Allowed = api.Allowed, Ready = api.Ready,
                };
            }
            if (api.active == null) throw new ModUnavailable("NETWORK_TOOL_INACTIVE");
            return query.Topic switch
            {
                NetworksQueryTopicParameters q => api.Describe(source, q.Page),
                NetworksQueryTopicFilters q => api.Filters(source, q),
                NetworksQueryTopicPoints => api.ControlPoints(source),
                NetworksQueryTopicChoices q => api.Choices(source, q.Key, q.Page),
                NetworksQueryTopicSelection q => api.Selection(source, q.Page),
                NetworksQueryTopicEligible q => new NetworksResultEligible
                {
                    Kind = "eligible", Scope = source, Ref = q.Ref,
                    Eligible = api.Eligible(Resolve(q.Ref)), Selected = api.Selected.Contains(Resolve(q.Ref)),
                },
                NetworksQueryTopicPreview q => api.Preview(source, q.Page),
                _ => throw new ModUnavailable("MOD_QUERY_UNAVAILABLE"),
            };
        }

        private NetworksResultSelection Selection(ModScope scope, ModPage? page)
        {
            var rows = new List<Pick>();
            void Add(Entity[] values, string role) => rows.AddRange(values.Select(e => new Pick { Role = role, Ref = Ref(e) }));
            Add(Selected, "selected");
            if (Path)
            {
                Add((Entity[])Call(Tool, "GetPathNodes")!, "node");
                Add((Entity[])Call(Tool, "GetPathEdges")!, "edge");
            }
            var revision = Revision(rows.Select(x => x.Role + Id(Resolve(x.Ref))).Prepend(Mode!));
            var window = new Window(page, revision, rows.Count);
            return new NetworksResultSelection
            {
                Kind = "selection", Scope = scope, Total = rows.Count, Offset = window.Offset, Revision = revision,
                Next = window.Next, Entries = rows.GetRange(window.Offset, window.End - window.Offset),
            };
        }

        private PrefabBase? FindMode(string mode) =>
            world.GetExistingSystemManaged<PrefabSystem>() is { } prefabs &&
            prefabs.TryGetPrefab(new PrefabID("NT_ToolPrefab", mode), out var prefab) &&
            prefab.GetType().Assembly == provider && Label(prefab, "Id") == mode ? prefab : null;

        internal static void Apply(ModEditor editor, ModCall call, NetworksApplyQueryTarget target)
        {
            var api = new NativeNetworks(call.World);
            if (target is NetworksApplyQueryTargetOpen open)
            {
                var select = api.Trigger<Action<string>>("SELECT_TOOL");
                if (api.FindMode(open.Mode) is not { } prefab)
                    throw new ModUnavailable("NETWORK_MODE_UNAVAILABLE");
                // 1.7 also registers an inactive SlideNode prefab with no tool implementation.
                if (!Get<bool>(prefab, "Active")) throw new ModUnavailable("NETWORK_MODE_DISABLED");
                editor.Open(call, () => select(open.Mode), t => api.baseTool.IsInstanceOfType(t) &&
                    ReferenceEquals(t.GetPrefab(), prefab));
                return;
            }
            if (target is NetworksApplyQueryTargetRelease release)
            {
                if (Name(api.Tool, "Phase") == "Applying") throw new ModUnavailable("NETWORK_APPLYING");
                editor.Release(call, api.Tool, release.Ticket, () =>
                {
                    if (api.NodeMode) api.Phase?.ClearTarget();
                    Call(api.Tool, "RequestDisable");
                });
                return;
            }
            var ticket = target switch
            {
                NetworksApplyQueryTargetNumber q => q.Ticket,
                NetworksApplyQueryTargetOption q => q.Ticket,
                NetworksApplyQueryTargetChoice q => q.Ticket,
                NetworksApplyQueryTargetHandle q => q.Ticket,
                NetworksApplyQueryTargetFilter q => q.Ticket,
                NetworksApplyQueryTargetAsset q => q.Ticket,
                NetworksApplyQueryTargetPoint q => q.Ticket,
                NetworksApplyQueryTargetUndoPoint q => q.Ticket,
                NetworksApplyQueryTargetSplit q => q.Ticket,
                NetworksApplyQueryTargetMerge q => q.Ticket,
                NetworksApplyQueryTargetSelect q => q.Ticket,
                NetworksApplyQueryTargetBack q => q.Ticket,
                NetworksApplyQueryTargetApply q => q.Ticket,
                _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            editor.Require(call, api.Tool, ticket);
            if (api.Anarchy) throw new ModUnavailable("NORMAL_COLLISIONS_REQUIRED");
            if (Name(api.Tool, "Phase") == "Applying") throw new ModUnavailable("NETWORK_APPLYING");
            if (api.baseTool.GetField("m_HandleInputState", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(api.Tool)?.ToString() != "Idle") throw new ModUnavailable("NETWORK_HANDLE_IN_USE");
            if (api.NodeMode && api.Pinned.HasValue && target is not NetworksApplyQueryTargetApply)
                throw new ModUnavailable("NETWORK_PREVIEW_ACTIVE");
            switch (target)
            {
                case NetworksApplyQueryTargetFilter q: api.Filter(call, q); break;
                case NetworksApplyQueryTargetHandle q: api.SetHandle(call, q); break;
                case NetworksApplyQueryTargetAsset q: api.SelectAsset(call, q); break;
                case NetworksApplyQueryTargetPoint q: api.PlacePoint(call, editor, q.Point, q.Previous, false); break;
                case NetworksApplyQueryTargetUndoPoint q: api.PlacePoint(call, editor, q.Point, null, true); break;
                case NetworksApplyQueryTargetSplit q: api.Split(call, editor, Resolve(q.Edge), (float)q.Fraction); break;
                case NetworksApplyQueryTargetMerge q: api.Merge(call, editor, Resolve(q.Node)); break;
                case NetworksApplyQueryTargetSelect q:
                    api.PickNode(call, editor, Resolve(q.Ref), q.Previous == null ? Entity.Null : Resolve(q.Previous), false);
                    break;
                case NetworksApplyQueryTargetBack q:
                    api.PickNode(call, editor, Resolve(q.Ref), Entity.Null, true);
                    break;
                case NetworksApplyQueryTargetApply q: api.Commit(call, editor, q); break;
                default: api.Edit(call, target); break;
            }
        }

        // Use the tool's own eligible-node path and selection callbacks. No input
        // events, simulated raycasts, debug placement or direct component writes.
        private MethodInfo Handler(string name) =>
            Tool.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic) is { } method &&
            method.DeclaringType?.Assembly == provider ? method : throw new ModUnavailable("NETWORK_HANDLER_UNAVAILABLE");

        private void PickNode(ModCall call, ModEditor editor, Entity node, Entity previous, bool remove)
        {
            if (!Selectable) throw new ModUnavailable("NETWORK_MODE_REQUIRES_DIFFERENT_TARGET");
            var before = Selected;
            var last = before.LastOrDefault();
            if (remove ? last != node : last != previous || before.Contains(node))
                throw new ModUnavailable("NETWORK_SELECTION_CHANGED");
            if (!remove)
            {
                if (!Eligible(node)) throw new ModUnavailable("NETWORK_NODE_INELIGIBLE");
                ModEditor.RequireRoadNode(world, node);
            }
            var handle = Handler(remove ? "HandleRemoveNode" : "HandleAddNode");
            var path = !remove && Path && last != Entity.Null ? Handler("HandlePathUpdate") : null;
            var dirty = baseTool.GetField("m_UpdateNeeded", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new ModUnavailable("NETWORK_HANDLER_UNAVAILABLE");
            var expected = remove ? before.Take(before.Length - 1).ToArray() : before.Append(node).ToArray();
            call.Submit(() =>
            {
                path?.Invoke(Tool, new object[] { new ControlPoint { m_OriginalEntity = node } });
                if (handle.Invoke(Tool, remove ? null : new object[] { node }) is not true)
                    throw new ModUnavailable("NETWORK_SELECTION_REFUSED");
                dirty.SetValue(Tool, true);
                editor.Track(() => Selected.SequenceEqual(expected));
            });
            call.Follow(6, () =>
            {
                if (ReferenceEquals(tools.activeTool, Tool) && Selected.SequenceEqual(expected))
                    call.Finish(remove ? "NETWORK_NODE_REMOVED_FROM_SELECTION" : "NETWORK_NODE_SELECTED", "prepared", Id(node));
            });
        }
    }
}
