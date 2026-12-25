using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Colossal.Entities;
using Game.Net;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;
using Row = SkylinesLink.Contracts.NodesResultEndsEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeNodes
    {
        private readonly Assembly provider;
        private readonly ToolBaseSystem tool;
        private readonly EntityManager entities;
        private Entity Selected => Get<Entity>(tool, "SelectedNode");
        private object Manager => Get<object>(tool, "Manager");
        private object Data => Get<IDictionary>(Manager, "Nodes")[Selected]
            ?? throw new ModUnavailable("NODE_DATA_UNAVAILABLE");
        private object[] Ends => Selected == Entity.Null ? Array.Empty<object>() :
            Items(Call(Manager, "GetSegmentEnds", Selected) ?? throw new ModUnavailable("NODE_ENDS_UNAVAILABLE")).ToArray();

        private NativeNodes(World world)
        {
            provider = NativeActiveMods.Loaded("138523", "NodeController", "1.0.0.0", "53116d83af514f02bb1c848bc8ccd1f5")
                ?? throw new ModUnavailable("NODE_CONTROLLER_NOT_LOADED_OR_UNSUPPORTED");
            tool = (ToolBaseSystem)SystemOf(world, provider, "NodeController.Main.Tools.NodeControllerTool");
            entities = world.EntityManager;
        }

        private T Trigger<T>(string action) where T : Delegate =>
            Callback<T>(provider, "NodeController", "TRIGGER:" + action,
                SystemOf(tool.World, provider, "NodeController.Main.UISystems.NCUISystem"));

        private List<string> Styles()
        {
            var data = Data;
            var style = Get<object>(data, "StyleType");
            return Items(Enum.GetValues(style.GetType())).Where(x => Call(data, "IsPossibleType", x) is true)
                .Select(x => x.ToString()!).ToList();
        }

        private List<string> Geometries()
        {
            var style = Get<object>(Data, "Style");
            var modes = new List<string>(3);
            if (Get<bool>(style, "SupportsFlat")) modes.Add("Flat");
            if (Get<bool>(style, "SupportsSlope") && Name(style, "SupportSlope") != "None") modes.Add("Slope");
            if (Get<bool>(style, "SupportsFreeForm")) modes.Add("FreeForm");
            return modes;
        }

        private List<string> Controls()
        {
            var style = Get<object>(Data, "Style");
            bool Has(string property) => Name(style, property) != "None";
            var result = new List<string> { "offset", "rotate", "crosswalk" };
            if (Has("SupportShift")) result.Add("shift");
            if (Has("SupportStretch")) result.Add("stretch");
            if (Has("SupportSlope")) { result.Add("slope"); result.Add("twist"); }
            if (Has("SupportFollowMainSlope")) result.Add("followSlope");
            if (Has("SupportDeltaHeight")) result.Add("deltaHeight");
            if (Has("SupportCornerFlatEnd")) { result.Add("leftFlatEnd"); result.Add("rightFlatEnd"); }
            return result;
        }

        internal static NodesResult Read(ModEditor editor, World world, WorldContextSnapshot scope, NodesQuery query)
        {
            var api = new NativeNodes(world);
            var active = ReferenceEquals(ModEditor.Tools(world).activeTool, api.tool);
            var node = active ? api.Selected : Entity.Null;
            var ends = active ? api.Ends : Array.Empty<object>();
            if (query.Topic is NodesQueryTopicState)
            {
                var data = node == Entity.Null ? null : api.Data;
                return new NodesResultState
                {
                    Kind = "state", Scope = query.Scope, Active = active, Ticket = editor.Ticket(scope, api.tool),
                    Node = data == null ? null : Ref(node), Mode = active ? Name(api.tool, "CurrentModeType") : null,
                    Style = Name(data, "StyleType"), Geometry = Name(data, "Mode"), Ends = ends.Length,
                    Geometries = data == null ? new() : api.Geometries(), NodeShift = data == null ? null : Get<float>(data, "Shift"),
                    Styles = data == null ? new() : api.Styles(), Supports = data == null ? new() : api.Controls(),
                    Crosswalks = ends.Length == 0 ? new() : Enum.GetNames(Get<object>(ends[0], "CrosswalkMode").GetType()).ToList(),
                };
            }
            if (query.Topic is not NodesQueryTopicEnds q || node != Resolve(q.Node))
                throw new ModUnavailable("NODE_SELECTION_CHANGED");
            var rows = ends.Select(api.Describe).ToList();
            var digest = api.EndsDigest(rows);
            var rev = Revision(new[] { digest });
            var window = new Window(q.Page, rev, ends.Length);
            return new NodesResultEnds
            {
                Kind = "ends", Scope = query.Scope, Node = q.Node, Digest = digest, Offset = window.Offset, Revision = rev,
                Total = ends.Length, Next = window.Next, Entries = rows.GetRange(window.Offset, window.End - window.Offset),
            };
        }

        // Include the measured curves, not only the slider values. Restoring a
        // numeric offset can leave a different endpoint from the original one.
        private string EndsDigest(List<Row> rows)
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write(Id(Selected));
            writer.Write(Name(Data, "StyleType")!);
            writer.Write(Name(Data, "Mode")!);
            writer.Write(Get<float>(Data, "Shift"));
            writer.Write(Newtonsoft.Json.JsonConvert.SerializeObject(rows));
            return Digest(bytes);
        }

        // Node Controller's whole-node reset removes components shared by both
        // ends of an edge. Protect an unrelated edit at the opposite node.
        private bool OppositeOverrides(Entity edge, bool start)
        {
            object? Component(string name) => NativeComponentValues.Read(entities, edge,
                TypeOf(provider, "NodeController.Domain.Components." + name));
            string side = start ? "End" : "Start";
            if (Component("NcStretch") is { } stretch && Get<float>(stretch, "M" + side + "Stretch") != 1f ||
                Component("NcTwist") is { } twist && Get<float>(twist, "M" + side + "Twist") != 0f) return true;
            if (Component("NcCompositionOverride") is not { } composition) return false;
            if (Get<Entity>(composition, "MCustom" + side) != Entity.Null) return true;
            // Twisting one end snapshots BOTH originals. A reset writes both
            // back, so block only when it could overwrite a different value.
            var original = Get<Entity>(composition, "MOriginal" + side);
            return original != Entity.Null && (!entities.TryGetComponent<Composition>(edge, out var live) ||
                (start ? live.m_EndNode : live.m_StartNode) != original);
        }

        private bool? HasCrosswalk(Entity edge, bool start)
        {
            if (!entities.TryGetComponent<Composition>(edge, out var live) ||
                NativeEntityRead.ReadNodeFlags(entities, start ? live.m_StartNode : live.m_EndNode) is not { } flags)
                return null;
            return (flags & Game.Prefabs.CompositionFlags.General.Crosswalk) != 0;
        }

        private Row Describe(object end)
        {
            var edge = Get<Entity>(end, "SegmentEntity");
            bool start = Get<bool>(end, "IsStartNode");
            if (!NativeEntityRead.Published(entities, edge) || !entities.TryGetComponent<Edge>(edge, out var link) ||
                (start ? link.m_Start : link.m_End) != Selected || !entities.TryGetComponent<Curve>(edge, out var curve))
                throw new ModUnavailable("ROAD_END_CHANGED");
            float Number(string member) => Get<float>(end, member);
            return new Row
            {
                Edge = Ref(edge), Start = start, Main = Get<bool>(end, "IsMainRoad"),
                Protected = IsProtected(end, edge), HasCrosswalk = HasCrosswalk(edge, start),
                Modified = Get<bool>(end, "IsModified"), Crosswalk = Name(end, "CrosswalkMode")!,
                Offset = Number("RawOffsetValue"), MinOffset = Number("MinOffset"), MaxOffset = Number("MaxOffset"),
                Shift = Number("RawShiftValue"), Rotate = Number("RawRotateValue"),
                MinRotate = Number("MinRotateAngle"), MaxRotate = Number("MaxRotateAngle"), Width = Number("Width"),
                Stretch = Number("Stretch"), Twist = Number("Twist"), Slope = Number("SlopeAngle"),
                DeltaHeight = Number("DeltaHeight"), FollowSlope = ModApi.Read(end, "FollowSlope") is not false,
                LeftFlatEnd = ModApi.Read(end, "LeftFlatEnd") is true, RightFlatEnd = ModApi.Read(end, "RightFlatEnd") is true,
                Geometry = Name(end, "Mode")!, KeepDefaults = Get<bool>(end, "KeepDefaults"),
                Endpoint = Vector(start ? curve.m_Bezier.a : curve.m_Bezier.d),
                ControlPoint = Vector(start ? curve.m_Bezier.b : curve.m_Bezier.c),
                OriginalEndpoint = Vector(Get<float3>(end, "OriginalEndpoint")),
                OriginalControlPoint = Vector(Get<float3>(end, "OriginalControlPoint")),
                OppositeOverrides = OppositeOverrides(edge, start),
                Length = curve.m_Length, Lanes = entities.TryGetBuffer<SubLane>(edge, true, out var lanes) ? lanes.Length : 0,
            };
        }

        internal static void Apply(ModEditor editor, ModCall call, NodesApplyQueryTarget target)
        {
            var api = new NativeNodes(call.World);
            switch (target)
            {
                case NodesApplyQueryTargetOpen:
                    editor.Open(call, api.Trigger<Action>("selectTool"), t => t == api.tool, () => api.Selected == Entity.Null);
                    return;
                case NodesApplyQueryTargetRelease q:
                    editor.Release(call, api.tool, q.Ticket, () =>
                    {
                        if (api.Selected != Entity.Null) Call(api.tool, "DeselectNode");
                        Call(api.tool, "Disable");
                    }, () => api.Selected == Entity.Null);
                    return;
                case NodesApplyQueryTargetSelect q:
                    editor.Require(call, api.tool, q.Ticket);
                    var selected = Resolve(q.Node);
                    if (api.Selected != Entity.Null) throw new ModUnavailable("NODE_SELECTION_CHANGED");
                    api.Admit(selected);
                    call.Submit(() =>
                    {
                        Call(api.tool, "SelectNode", selected);
                        editor.Track(() => api.Selected == selected);
                        Call(api.tool, "SetDefaultMode");
                    });
                    call.Follow(6, () =>
                    {
                        if (editor.Ticket(call.Scope, api.tool) == q.Ticket &&
                            Name(api.tool, "CurrentModeType") == "Edit" && api.Ends.Length > 0)
                            call.Finish("NODE_SELECTED", "prepared", Id(selected));
                    });
                    return;
                case NodesApplyQueryTargetStyle q:
                    api.Require(editor, call, q.Ticket, q.Node);
                    if (!Change(call, Name(api.Data, "StyleType"), q.Expected, q.Desired)) return;
                    if (!api.Styles().Contains(q.Desired)) throw new ModUnavailable("NODE_STYLE_UNAVAILABLE");
                    var change = api.Trigger<Action<string>>("setNodeStyleType");
                    call.Submit(() => change(q.Desired));
                    api.Verify(call, editor, q.Ticket, api.Selected, () => Name(api.Data, "StyleType") == q.Desired);
                    return;
                case NodesApplyQueryTargetAdjust q:
                    api.Adjust(call, editor, q);
                    return;
                case NodesApplyQueryTargetOption q:
                    var option = api.End(editor, call, q.Ticket, q.Node, q.Edge, q.Field);
                    string key = q.Field switch
                    {
                        "followSlope" => "FollowSlope", "leftFlatEnd" => "LeftFlatEnd", "rightFlatEnd" => "RightFlatEnd",
                        _ => throw new ModUnavailable("NODE_OPTION_UNAVAILABLE"),
                    };
                    bool Value() => ModApi.Read(option.End, key) as bool? ?? key == "FollowSlope";
                    if (!Change(call, Value(), q.Expected, q.Desired)) return;
                    var set = api.Trigger<Action<int, bool>>("set" + key);
                    call.Submit(() => set(option.Index, q.Desired));
                    api.Verify(call, editor, q.Ticket, Resolve(q.Edge), () => api.Ends.Contains(option.End) && Value() == q.Desired);
                    return;
                case NodesApplyQueryTargetCrosswalk q:
                    var ends = api.Require(editor, call, q.Ticket, q.Node);
                    int index = Array.FindIndex(ends, e => Get<Entity>(e, "SegmentEntity") == Resolve(q.Edge));
                    if (index < 0) throw new ModUnavailable("ROAD_END_CHANGED");
                    if (Name(ends[index], "CrosswalkMode") != q.Expected) throw new ModUnavailable("MOD_VALUE_CHANGED");
                    api.SetCrosswalks(call, editor, q.Ticket, ends, ends.Select(api.Describe).ToList(), q.Desired, index);
                    return;
                default:
                    api.ApplyGeometry(editor, call, target);
                    return;
            }
        }

        private HashSet<Entity> Admit(Entity node)
        {
            ModEditor.RequireRoadNode(tool.World, node);
            var roads = new HashSet<Entity>();
            foreach (var link in entities.GetBuffer<ConnectedEdge>(node, true))
            {
                var edge = link.m_Edge;
                if (!NativeEntityRead.Published(entities, edge) || entities.HasComponent<Game.Common.Owner>(edge) ||
                    !entities.HasComponent<Road>(edge) || !entities.HasComponent<Curve>(edge) ||
                    !entities.TryGetComponent<Edge>(edge, out var data) || (data.m_Start == node) == (data.m_End == node) ||
                    !roads.Add(edge)) throw new ModUnavailable("NODE_CONNECTION_UNSUPPORTED");
            }
            return roads;
        }

        private bool IsProtected(object end, Entity edge) =>
            Get<bool>(end, "IsUntouchable") || entities.HasComponent<Game.Common.Owner>(edge);

        private object[] Require(ModEditor editor, ModCall call, string ticket, ModEntity node)
        {
            editor.Require(call, tool, ticket);
            if (Selected != Resolve(node) || Name(tool, "CurrentModeType") != "Edit")
                throw new ModUnavailable("NODE_SELECTION_CHANGED");
            var roads = Admit(Selected);
            var ends = Ends;
            foreach (var end in ends)
            {
                var edge = Get<Entity>(end, "SegmentEntity");
                if (!roads.Remove(edge) || IsProtected(end, edge) ||
                    (entities.GetComponentData<Edge>(edge).m_Start == Selected) != Get<bool>(end, "IsStartNode"))
                    throw new ModUnavailable("NODE_CONNECTION_CHANGED");
            }
            if (roads.Count != 0) throw new ModUnavailable("NODE_CONNECTION_CHANGED");
            return ends;
        }

        private (object End, int Index, Row Row) End(ModEditor editor, ModCall call, string ticket, ModEntity node,
            ModEntity edge, string field)
        {
            var ends = Require(editor, call, ticket, node);
            int index = Array.FindIndex(ends, e => Get<Entity>(e, "SegmentEntity") == Resolve(edge));
            if (index < 0) throw new ModUnavailable("ROAD_END_CHANGED");
            if (!Controls().Contains(field)) throw new ModUnavailable("NODE_OPTION_UNAVAILABLE");
            return (ends[index], index, Describe(ends[index]));
        }

        private void Adjust(ModCall call, ModEditor editor, NodesApplyQueryTargetAdjust q)
        {
            var (end, index, r) = End(editor, call, q.Ticket, q.Node, q.Edge, q.Field);
            var (key, member, min, max) = q.Field switch
            {
                "offset" => ("setOffset", "RawOffsetValue", r.MinOffset, r.MaxOffset),
                "shift" => ("setShift", "RawShiftValue", -64d, 64d),
                "rotate" => ("setRotate", "RawRotateValue", Math.Max(-80d, r.MinRotate), Math.Min(80d, r.MaxRotate)),
                "stretch" => ("setStretch", "Stretch", 0.01d, 5d),
                "twist" => ("setTwist", "Twist", -60d, 60d),
                "slope" => ("setSlope", "SlopeAngle", -60d, 60d),
                "deltaHeight" => ("setDeltaHeight", "DeltaHeight", -10d, 10d),
                _ => throw new ModUnavailable("NODE_OPTION_UNAVAILABLE"),
            };
            if (!(q.Desired >= min && q.Desired <= max)) throw new ModUnavailable("NODE_VALUE_OUT_OF_RANGE");
            var desired = (float)q.Desired;
            if (!Change(call, Get<float>(end, member), (float)q.Expected, desired)) return;
            var adjust = Trigger<Action<int, float>>(key);
            call.Submit(() => adjust(index, desired));
            Verify(call, editor, q.Ticket, Resolve(q.Edge), () => Ends.Contains(end) && Get<float>(end, member) == desired);
        }

        private void Verify(ModCall call, ModEditor editor, string ticket, Entity subject, Func<bool> observed, int affected = 1)
        {
            call.Follow(6, () =>
            {
                if (editor.Ticket(call.Scope, tool) != ticket || !NativeEntityRead.Published(entities, subject))
                    throw new ModUnavailable("NODE_SELECTION_CHANGED");
                if (observed()) call.Finish("NODE_PARAMETER_CONFIRMED", "changed", Id(subject), affected);
            });
        }
    }
}
