using System;
using System.Linq;
using System.Reflection;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Jobs;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeTraffic
    {
        private void Edit(ModEditor editor, ModCall call, Entity node, TrafficApplyQueryTarget target)
        {
            if (target is TrafficApplyQueryTargetApply commit)
            {
                Commit(editor, call, node, commit);
                return;
            }
            if (target is TrafficApplyQueryTargetCancel)
            {
                var overlay = Overlay();
                if (overlay == "None" && !HasPick) { call.Finish("MOD_ALREADY_SET", "unchanged"); return; }
                if (editor.Preview == null) throw new ModUnavailable("TRAFFIC_SELECTION_CHANGED");
                if (overlay == "None") SetPoints(call, false);
                else call.Submit(InvokeOption("setActionOverlayPreview", "ActionOverlayPreview", "None"));
                editor.Preview = null;
                call.Follow(5, () =>
                {
                    if (Node == node && Overlay() == "None" && !HasPick && !Temporary)
                        call.Finish("TRAFFIC_PREVIEW_CLEARED", "cancelled", Id(node));
                });
                return;
            }
            if (!Allowed || Overlay() != "None" || HasPick)
                throw new ModUnavailable("TRAFFIC_PREVIEW_BUSY");
            CheckIntersection(node);
            switch (target)
            {
                case TrafficApplyQueryTargetPreview t:
                {
                    if (Mode == Priorities && t.Action != "ResetToVanilla")
                        throw new ModUnavailable("TRAFFIC_RESET_UNAVAILABLE");
                    if (t.Action != "ResetToVanilla")
                    {
                        var links = Links(Ports(node));
                        var affected = links.Where(l => t.Action == "RemoveUTurns" ?
                            Resolve(l.From) == Resolve(l.To) : l.Unsafe).ToList();
                        if (affected.Count == 0) { call.Finish("MOD_ALREADY_SET", "unchanged"); return; }
                        CheckMovements(links, affected);
                    }
                    else if (!Rules(node).Any(r => Mode == Priorities ? r.Priority != null : r.Connections != null))
                    {
                        call.Finish("MOD_ALREADY_SET", "unchanged");
                        return;
                    }
                    call.Submit(InvokeOption("setActionOverlayPreview", "ActionOverlayPreview", t.Action));
                    break;
                }
                case TrafficApplyQueryTargetPriority t when Mode == Priorities:
                {
                    if (t.Desired != Name(Tool, "ToolSetMode") || t.Overlay != Name(Tool, "ToolOverlayMode"))
                        throw new ModUnavailable("TRAFFIC_MODE_CHANGED");
                    var rows = Handles(node);
                    var handle = HandleAt(rows, Resolve(t.Handle));
                    if (handle.Current != t.Expected) throw new ModUnavailable("MOD_VALUE_CHANGED");
                    if (Affected(rows, handle).All(h => h.Current == Priority))
                    {
                        call.Finish("MOD_ALREADY_SET", "unchanged");
                        return;
                    }
                    SetPoints(call, false, Resolve(t.Handle));
                    break;
                }
                case TrafficApplyQueryTargetConnection t when Mode == Connector:
                {
                    var ports = Ports(node);
                    var from = PortAt(ports, Resolve(t.Source));
                    var to = PortAt(ports, Resolve(t.Target));
                    CheckPair(from, to, t.Desired);
                    var links = Links(ports);
                    var affected = links.Where(l => Match(l, from, to)).ToList();
                    if (!Change(call, affected.Count != 0, t.Expected, t.Desired)) return;
                    if (!t.Desired) CheckMovements(links, affected);
                    SetPoints(call, false, Resolve(t.Source), Resolve(t.Target));
                    break;
                }
                default: throw new ModUnavailable("TRAFFIC_MODE_CHANGED");
            }
            var current = Tool;
            call.Follow(6, () =>
            {
                if (current != Tool || node != Node) throw new ModUnavailable("TRAFFIC_SELECTION_CHANGED");
                if (Overlay() == "None" && !Temporary) return;
                var proof = Preview(editor, call, node);
                if (proof.Digest == null) return;
                editor.Preview = proof.Digest;
                call.Finish("TRAFFIC_PREVIEW_READY", "prepared", proof.Digest, (int)proof.Affected);
            });
        }

        // Feed the installed tool's definition job with an explicit, reviewed
        // selection. Only its own validated temporary entities can be applied.
        private void SetPoints(ModCall call, bool apply, params Entity[] selection)
        {
            var points = Points();
            var active = Tool;
            var update = Handler("UpdateDefinitions");
            var state = Field("_state");
            var next = Enum.Parse(state.FieldType, Mode == Priorities ? "ChangingPriority" :
                selection.Length == 2 ? "SelectingTargetConnector" : "SelectingSourceConnector");
            var last = Field("_lastControlPoint");
            var phase = world.GetExistingSystemManaged<ModToolPhase>() ?? throw new ModUnavailable("MOD_TOOL_PHASE_UNAVAILABLE");
            var requested = apply ? ApplyMode.Apply : ApplyMode.Clear;
            if (apply && (!Allowed || !Temporary)) throw new ModUnavailable("TRAFFIC_PREVIEW_NOT_READY");
            call.Submit(() =>
            {
                points.Clear();
                last.SetValue(active, default(ControlPoint));
                foreach (var id in selection) points.Add(new ControlPoint { m_OriginalEntity = id });
                state.SetValue(active, next);
                ModToolPhase.SetMode(active, requested);
                // Traffic can leave the previous output mode unchanged if no pointer
                // hit follows the definition job. Never replay our apply next frame.
                phase.Schedule(() =>
                {
                    if (active.Enabled && active.applyMode == requested && tools.activeTool == active &&
                        ((ControlPoint)last.GetValue(active)!).Equals(default(ControlPoint)))
                        ModToolPhase.SetMode(active, ApplyMode.None);
                });
                ((JobHandle)update.Invoke(active, new object[] { default(JobHandle), apply })!).Complete();
            });
        }

        private void Commit(ModEditor editor, ModCall call, Entity node, TrafficApplyQueryTargetApply request)
        {
            var proof = Preview(editor, call, node);
            if (proof.Preview != request.Action || editor.Preview != request.Digest || proof.Digest != request.Digest ||
                proof.Affected < 1)
                throw new ModUnavailable("PREVIEW_CHANGED");
            CheckIntersection(node);
            var active = Tool;
            Func<bool> confirmed;
            switch (proof.Preview)
            {
                case "Priority":
                {
                    var rows = Handles(node);
                    var expected = Priority;
                    var changes = Affected(rows, HandleAt(rows, Resolve(proof.Source!)));
                    confirmed = () =>
                    {
                        var applied = Rules(node);
                        return changes.All(h => (applied.FirstOrDefault(r => r.Priority != null && r.Lane == h.Lane &&
                            Resolve(r.Edge) == Resolve(h.Edge))?.Priority ?? "Default") == expected);
                    };
                    SetPoints(call, true);
                    break;
                }
                case "Connection":
                {
                    var ports = Ports(node);
                    var from = PortAt(ports, Resolve(proof.Source!));
                    var to = PortAt(ports, Resolve(proof.Target!));
                    var original = Links(ports);
                    var remove = original.Where(l => Match(l, from, to)).ToList();
                    CheckPair(from, to, remove.Count == 0);
                    CheckMovements(original, remove);
                    confirmed = () =>
                    {
                        var updated = Ports(node);
                        bool Exists(TrafficResultConnectorsEntriesItem pick) => updated.Any(p =>
                            p.Lane == pick.Lane && p.Type == pick.Type && Resolve(p.Edge) == Resolve(pick.Edge));
                        if (!Exists(from) || !Exists(to)) return false;
                        var links = Links(updated);
                        return links.Count > 0 && links.Any(l => Match(l, from, to)) == (remove.Count == 0);
                    };
                    SetPoints(call, true);
                    break;
                }
                default:
                {
                    var priorities = Mode == Priorities;
                    bool MatchReset(SkylinesLink.Contracts.TrafficResultLinksEntriesItem row) =>
                        proof.Preview == "RemoveUTurns" ? Resolve(row.From) == Resolve(row.To) : row.Unsafe;
                    if (proof.Preview != "ResetToVanilla")
                    {
                        var links = Links(Ports(node));
                        CheckMovements(links, links.Where(MatchReset).ToList());
                    }
                    confirmed = () => proof.Preview == "ResetToVanilla"
                        ? !Rules(node).Any(r => priorities ? r.Priority != null : r.Connections != null)
                        : Links(Ports(node)) is { Count: > 0 } current && !current.Any(MatchReset);
                    call.Submit(Callback<Action>(provider, "Traffic", "applyToolActionPreview", ui));
                    break;
                }
            }
            editor.Preview = null;
            call.Follow(8, () =>
            {
                if (active != Tool || node != Node) throw new ModUnavailable("TRAFFIC_SELECTION_CHANGED");
                if (Name(Tool, "ToolMode") == "Default" && confirmed())
                    call.Finish("TRAFFIC_RULES_CONFIRMED", "changed", Id(node), (int)proof.Affected);
            });
        }
    }
}
