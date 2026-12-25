using System;
using System.Collections.Generic;
using System.Linq;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeBuilder
    {
        private Entity source, initialPrefab;
        private string mode = "", original = "", version = "";
        private object draft = null!;

        private bool Current() => Stage == Editing && ReferenceEquals(Field(ui, "workingConfig"), draft) &&
            Identity(draft) == version;

        private void Show(object config)
        {
            var stage = Enum.Parse(Get<object>(ui, "Mode").GetType(), Editing);
            Call(ui, "SetWorkingPrefab", config, stage);
            draft = config;
            version = Identity(config);
        }

        private void Close()
        {
            Call(ui, "CancelActionPopup");
            Call(ui, "ClearTool");
        }

        private void Open(ModEditor editor, ModCall call, BuilderApplyQueryTargetOpen t)
        {
            ModEditor.Idle(ModEditor.Tools(world));
            if (Stage != "None" || !Normal) throw new ModUnavailable("BUILDER_NORMAL_TOOL_REQUIRED");
            source = Resolve(t.Ref);
            var (config, prefab, edge, custom) = Inspect(source);
            if (t.Mode == "derive" && !edge || t.Mode == "editTemplate" && (!custom || edge))
                throw new ModUnavailable("BUILDER_WRONG_SOURCE");
            if (Identity(config) != t.Original) throw new ModUnavailable("BUILDER_SOURCE_CHANGED");
            original = t.Original;
            initialPrefab = prefab;
            mode = t.Mode;
            var copy = Copy(config);
            Set(copy, "ID", "");
            Set(copy, "OriginalID", null);
            if (custom && mode != "editTemplate")
            {
                var playset = Label(TypeOf(provider, "RoadBuilder.Utilities.PdxModsUtil"), "CurrentPlayset");
                Set(copy, "Playsets", playset == null ? new List<string>() : new List<string> { playset });
                Set(copy, "Version", (ushort)5);
                Set(copy, "Type", copy.GetType().Name);
            }
            editor.Open(call, () =>
            {
                Call(ui, "ToggleTool", true);
                Call(ui, "CancelActionPopup");
                Show(copy);
            }, value => ReferenceEquals(value, tool), Current, this);
        }

        private void Layout(object config, BuilderApplyQueryTargetLayout t)
        {
            // Existing indices refer to config slots, while the submitted sequence
            // is display order. Let the provider handle edge rules and left traffic.
            var binder = TypeOf(provider, "RoadBuilder.Domain.UI.RoadLaneUIBinder");
            var array = Array.CreateInstance(binder, t.Lanes.Count);
            var used = new HashSet<long>();
            var choices = Sections.ToDictionary(s => (Name(s, "PrefabName"), Get<bool>(s, "IsGroup")));
            int position = 0;
            foreach (var row in t.Lanes)
            {
                var item = Activator.CreateInstance(binder)!;
                switch (row)
                {
                    case BuilderApplyQueryTargetLayoutLanesItemExisting keep when
                        keep.Index < Lanes(config).Count && used.Add(keep.Index):
                        binder.GetField("Index")!.SetValue(item, (int)keep.Index);
                        break;
                    case BuilderApplyQueryTargetLayoutLanesItemAdd add when
                        choices.TryGetValue((add.Key, add.Group), out var section) && !Get<bool>(section, "IsRestricted"):
                        binder.GetField("Index")!.SetValue(item, -1);
                        binder.GetField("SectionPrefabName")!.SetValue(item, add.Key);
                        binder.GetField("IsGroup")!.SetValue(item, add.Group);
                        break;
                    default: throw new ModUnavailable("BUILDER_INVALID_LAYOUT");
                }
                array.SetValue(item, position++);
            }
            Invoke("UpdateLaneOrder", config, array);
        }

        private void Option(object config, BuilderApplyQueryTargetOption t)
        {
            var entry = Options(t.Lane).SingleOrDefault(e => e.Section == t.Section && e.Id == t.Id);
            if (entry == null || entry.Disabled || (t.Step != 0) != entry.Adjustable)
                throw new ModUnavailable("BUILDER_OPTION_UNAVAILABLE");
            if (t.Lane is { } lane)
                Invoke("LaneOptionClicked", config, (int)lane, (int)t.Section, (int)t.Id, (int)t.Step);
            else Invoke("RoadOptionClicked", config, (int)t.Section, (int)t.Id, (int)t.Step);
        }

        private void Edit(ModCall call, BuilderApplyQueryTarget action)
        {
            var config = Copy(draft);
            switch (action)
            {
                case BuilderApplyQueryTargetRename t when !string.IsNullOrWhiteSpace(t.Name) && !t.Name.Any(char.IsControl):
                    Set(config, "Name", t.Name);
                    break;
                case BuilderApplyQueryTargetOption t: Option(config, t); break;
                case BuilderApplyQueryTargetDuplicate t when t.Index < Lanes(config).Count && Lanes(config).Count < 64:
                    Invoke("DuplicateLane", config, (int)t.Index);
                    break;
                case BuilderApplyQueryTargetLayout t: Layout(config, t); break;
                default: throw new ModUnavailable("BUILDER_INVALID_EDIT");
            }
            var next = Identity(config);
            if (next == version)
            {
                call.Finish("MOD_ALREADY_SET", "unchanged", version);
                return;
            }
            call.Submit(() => Show(config));
            if (Current() && version == next) call.Finish("BUILDER_DRAFT_UPDATED", "prepared", version);
            else call.Fail("BUILDER_DRAFT_CHANGED");
        }

        internal static void Apply(ModEditor editor, ModCall call, BuilderApplyQueryTarget target)
        {
            var api = Bind(editor, call.World, call.Scope);
            switch (target)
            {
                case BuilderApplyQueryTargetOpen open: api.Open(editor, call, open); return;
                case BuilderApplyQueryTargetRelease release:
                    editor.Release(call, api.tool, release.Ticket, api.Close, () => api.Stage == "None");
                    return;
            }
            var (ticket, expected) = target switch {
                BuilderApplyQueryTargetRename t => (t.Ticket, t.Draft),
                BuilderApplyQueryTargetOption t => (t.Ticket, t.Draft),
                BuilderApplyQueryTargetDuplicate t => (t.Ticket, t.Draft),
                BuilderApplyQueryTargetLayout t => (t.Ticket, t.Draft),
                BuilderApplyQueryTargetApply t => (t.Ticket, null),
                _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            editor.Require(call, api.tool, ticket);
            if (!api.Normal) throw new ModUnavailable("BUILDER_NORMAL_TOOL_REQUIRED");
            if (target is BuilderApplyQueryTargetApply publish) api.Publish(call, publish);
            else
            {
                if (api.version != expected) throw new ModUnavailable("BUILDER_DRAFT_CHANGED");
                api.Edit(call, target);
            }
        }
    }
}
