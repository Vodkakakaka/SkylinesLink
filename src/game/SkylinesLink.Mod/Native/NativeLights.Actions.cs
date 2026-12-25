using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Colossal.Entities;
using Game.Net;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using Phase = SkylinesLink.Contracts.LightsResultPhasesEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeLights
    {
        private T ActionFor<T>(string name) where T : Delegate => Callback<T>(provider, "TrafficLightManager", name, ui);

        private Action Switch(string name)
        {
            var change = ActionFor<Func<int, int>>("SetToolState");
            int value = EnumIndex(Mode, name);
            return () => change(value);
        }

        internal static void Apply(ModEditor editor, ModCall call, LightsApplyQueryTarget target)
        {
            var api = new NativeLights(call.World);
            switch (target)
            {
                case LightsApplyQueryTargetOpen:
                    if (api.Mode.ToString() != "Disabled" || api.Selected != Entity.Null)
                        throw new ModUnavailable("PLAYER_TOOL_ACTIVE");
                    editor.Open(call, api.Switch("ChooseGroup"), t => t == api.tool,
                        () => api.Selected == Entity.Null && api.Mode.ToString() == "ChooseGroup");
                    return;
                case LightsApplyQueryTargetRelease q:
                    editor.Release(call, api.tool, q.Ticket, api.Switch("Disabled"),
                        () => api.Mode.ToString() == "Disabled" && api.Selected == Entity.Null);
                    return;
                case LightsApplyQueryTargetSelect q:
                    api.Choose(editor, call, q.Ticket, Resolve(q.Node), Resolve(q.Group));
                    return;
                case LightsApplyQueryTargetCreate q:
                    api.Choose(editor, call, q.Ticket, Resolve(q.Node), Entity.Null);
                    return;
            }
            var (ticket, reference, digest) = target switch
            {
                LightsApplyQueryTargetMember q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetRename q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetDisplay q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetGenerate q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetAppend q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetCopy q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetRemove q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetSwap q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetDuration q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetWeight q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetOption q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetPhaseName q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetMask q => (q.Ticket, q.Group, q.Digest),
                LightsApplyQueryTargetPerLane q => (q.Ticket, q.Group, q.Digest),
                _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            editor.Require(call, api.tool, ticket);
            var group = Resolve(reference);
            if (api.Selected != group || api.Mode.ToString() is not ("Choosed" or "Editing"))
                throw new ModUnavailable("LIGHT_GROUP_CHANGED");
            var members = api.Members(group);
            var phases = api.Phases(group);
            if (api.Signature(group, members, phases) != digest) throw new ModUnavailable("LIGHT_GROUP_CHANGED");
            foreach (var node in members) api.CheckNode(node);
            api.Edit(call, group, members, phases, target);
        }

        private void CheckNode(Entity node)
        {
            ModEditor.RequireRoadNode(tool.World, node);
            if (!entities.TryGetComponent<TrafficLights>(node, out var signal) ||
                (signal.m_Flags & TrafficLightFlags.MoveableBridge) != 0)
                throw new ModUnavailable("TRAFFIC_SIGNAL_REQUIRED");
        }

        private void Choose(ModEditor editor, ModCall call, string ticket, Entity node, Entity expected)
        {
            editor.Require(call, tool, ticket);
            CheckNode(node);
            if (Mode.ToString() != "ChooseGroup" || Selected != Entity.Null || GroupOf(node) != expected ||
                Call(tool, "IsValidEntity", node) is not true)
                throw new ModUnavailable("LIGHT_SELECTION_CHANGED");
            if (expected != Entity.Null && (!Members(expected).Contains(node) ||
                Get<byte>(Component(expected, "TrafficLightGroup")!, "m_ManualSignalGroup") != 0))
                throw new ModUnavailable("LIGHT_GROUP_CHANGED");
            call.Submit(() =>
            {
                Call(ui, "ChangeSelectedTrafficLightGroupEntity", node);
                var selected = Selected;
                editor.Track(() => Selected == selected);
            });
            call.Follow(8, () =>
            {
                var group = Selected;
                if (!Active || group == Entity.Null || expected != Entity.Null && group != expected ||
                    GroupOf(node) != group || !Members(group).Contains(node)) return;
                call.Finish(expected == Entity.Null ? "LIGHT_GROUP_CREATED" : "LIGHT_GROUP_SELECTED",
                    expected == Entity.Null ? "changed" : "prepared", Id(group));
            });
        }

        private static void ValidName(string? text, int bytes)
        {
            if (text != null && (text.Trim().Length == 0 || text.Any(char.IsControl) || Encoding.UTF8.GetByteCount(text) > bytes))
                throw new ModUnavailable("LIGHT_NAME_INVALID");
        }

        private void Edit(ModCall call, Entity group, Entity[] members, List<Phase> phases, LightsApplyQueryTarget target)
        {
            void Run(Action submit, Func<bool> check, string reason = "LIGHT_CONFIGURATION_CONFIRMED", string result = "changed")
            {
                call.Submit(submit);
                call.Follow(10, () =>
                {
                    if (!Active || Selected != group) throw new ModUnavailable("LIGHT_GROUP_CHANGED");
                    if (check()) call.Finish(reason, result, Id(group));
                });
            }

            int count = phases.Count;
            if (target is LightsApplyQueryTargetAppend or LightsApplyQueryTargetCopy && count >= 16)
                throw new ModUnavailable("LIGHT_PHASE_LIMIT_EXCEEDED");
            if (target is LightsApplyQueryTargetGenerate or LightsApplyQueryTargetAppend or
                LightsApplyQueryTargetCopy or LightsApplyQueryTargetRemove or LightsApplyQueryTargetSwap &&
                (int)Call(ui, "GetDisplayPhaseIndex")! != -1)
                throw new ModUnavailable("CLEAR_PHASE_DISPLAY_FIRST");
            switch (target)
            {
                case LightsApplyQueryTargetMember q:
                    var node = Resolve(q.Node);
                    CheckNode(node);
                    bool adding = q.Action == "add";
                    if (adding ? GroupOf(node) != Entity.Null || Component(node, "CustomTrafficLights") != null :
                        !members.Contains(node) || members.Length == 1)
                        throw new ModUnavailable("LIGHT_MEMBER_CHANGE_UNAVAILABLE");
                    var enter = Switch(adding ? "AddTrafficLights" : "RemoveTrafficLights");
                    var finish = Switch("Choosed");
                    Run(() =>
                    {
                        enter();
                        try
                        {
                            if (Call(tool, "IsValidEntity", node) is not true) throw new ModUnavailable("LIGHT_MEMBER_INVALID");
                            Call(ui, adding ? "AddTrafficLights" : "RemoveTrafficLights", node);
                        }
                        finally { if (Selected == group) finish(); }
                    }, () => Members(group).Contains(node) == adding && GroupOf(node) == (adding ? group : Entity.Null));
                    break;
                case LightsApplyQueryTargetRename q:
                    ValidName(q.Desired, 128);
                    if (!Change(call, GroupName(group), q.Expected, q.Desired)) return;
                    var rename = ActionFor<Func<string, int>>("SetTrafficLightGroupName");
                    Run(() => rename(q.Desired ?? ""), () => GroupName(group) == q.Desired);
                    break;
                case LightsApplyQueryTargetDisplay q:
                    if (q.Index >= count) throw new ModUnavailable("LIGHT_PHASE_UNAVAILABLE");
                    if ((int)Call(ui, "GetDisplayPhaseIndex")! == q.Index) { call.Finish("MOD_ALREADY_SET", "unchanged"); return; }
                    var display = ActionFor<Func<int, int>>("SetDisplayPhaseIndex");
                    Run(() => display((int)q.Index), () => (int)Call(ui, "GetDisplayPhaseIndex")! == q.Index,
                        "LIGHT_DISPLAY_CONFIRMED", "prepared");
                    break;
                case LightsApplyQueryTargetAppend:
                    var add = ActionFor<Func<string, int>>("AddCustomPhase");
                    Run(() => add(""), () => Phases(group).Count == count + 1);
                    break;
                case LightsApplyQueryTargetGenerate:
                    if (count != 0) throw new ModUnavailable("LIGHT_PHASES_ALREADY_DEFINED");
                    var generate = ActionFor<Func<int, int>>("GeneratePhases");
                    Run(() => generate(0), () => Phases(group).Count > 0);
                    break;
                case LightsApplyQueryTargetCopy q when q.Index < count:
                    var copy = ActionFor<Func<int, int>>("CopyPhase");
                    Run(() => copy((int)q.Index), () => Phases(group).Count == count + 1);
                    break;
                case LightsApplyQueryTargetRemove q when q.Index < count:
                    var remove = ActionFor<Func<int, int>>("RemoveCustomPhase");
                    Run(() => remove((int)q.Index), () => Phases(group).Count == count - 1);
                    break;
                case LightsApplyQueryTargetMask q:
                    EditMask(call, group, members, Resolve(q.Node), Resolve(q.Ref), q.Role == "lane", q);
                    break;
                case LightsApplyQueryTargetPerLane q:
                    EditMask(call, group, members, Resolve(q.Node), Resolve(q.Edge), false, q);
                    break;
                default:
                    EditPhase(call, group, phases, target);
                    break;
            }
        }
    }
}
