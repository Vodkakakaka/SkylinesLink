using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    // Move It owns the selection and a shared, finite edit queue. A controller
    // lives only for the ticket that opened the tool with an empty selection.
    internal sealed partial class NativeMove
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly World world;
        private readonly Assembly provider;
        private readonly ToolBaseSystem tool;
        private readonly object ui, queue, filters;
        private readonly Type actions, definition;
        private readonly MethodInfo identity, valid;
        private EntityManager Entities => world.EntityManager;
        private object Selection => Get<object>(tool, "Selection");
        private object Current => Get<object>(queue, "Current");
        private string Status => Name(tool, "MITState")!;
        private string Phase => Name(actions, "Phase")!;
        private bool Active => ReferenceEquals(ModEditor.Tools(world).activeTool, tool);
        private bool Manipulating => Get<bool>(tool, "IsManipulating");
        private string Mode => (bool)Field(tool, "m_MarqueeSelect") ? "marquee" : "single";
        private bool Filtering => (bool)Property(filters, "Active");
        private bool QueuedRedo => (bool)Call(queue, "CanRedo")!;
        private bool QueuedUndo => (bool)Call(queue, "CanUndo")!;

        private NativeMove(World world)
        {
            this.world = world;
            provider = NativeActiveMods.Loaded("74324", "MoveIt", "0.5.16.0", "fd61d311813544baab7997e7f56f07d5")
                ?? throw new ModUnavailable("MOVE_IT_NOT_LOADED_OR_UNSUPPORTED");
            tool = (ToolBaseSystem)SystemOf(world, provider, "MoveIt.Tool.MIT");
            ui = SystemOf(world, provider, "MoveIt.Systems.MIT_UISystem");
            queue = Field(tool, "Queue");
            filters = Field(tool, "Filtering");
            actions = TypeOf(provider, "MoveIt.Actions.Action");
            definition = TypeOf(provider, "MoveIt.Moveables.MVDefinition");
            identity = TypeOf(provider, "MoveIt.QTypes").GetMethod("GetEntityIdentity", new[] { typeof(EntityManager), typeof(Entity) })
                ?? throw new MissingMethodException();
            valid = tool.GetType().GetMethod("IsValid", Instance, null, new[] { typeof(Entity) }, null)
                ?? throw new MissingMethodException();
        }

        private static object Field(object owner, string name) =>
            owner.GetType().GetField(name, Instance)?.GetValue(owner) ?? throw new MissingFieldException(name);
        private static object Property(object owner, string name) =>
            owner.GetType().GetProperty(name, Instance)?.GetValue(owner) ?? throw new MissingMemberException(name);
        private static MethodInfo Method(object owner, string name) =>
            owner.GetType().GetMethod(name, Instance) ?? throw new MissingMethodException(name);
        private T Trigger<T>(string name) where T : Delegate => Callback<T>(provider, "MoveIt", name, ui);
        private Action Toggle() => Trigger<Action>("MIT_EnableToggle");
        private Action Button(string id)
        {
            var handler = Trigger<Action<string, string>>("MIT_PanelButtonPress");
            return () => handler("toprow", id);
        }

        private Entity[] Selected() => Items(Get<object>(Selection, "Definitions"))
            .Select(d => Get<Entity>(d, "m_Entity")).OrderBy(e => e.Index).ThenBy(e => e.Version).ToArray();

        private static string SelectionId(IEnumerable<Entity> references)
        {
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            foreach (var item in references) { writer.Write(item.Index); writer.Write(item.Version); }
            return Digest(data);
        }

        private List<string> Filters()
        {
            var section = Method(ui, "GetFilterState").Invoke(ui, null)!;
            return Items(Field(section, "m_Entries")).Where(f => (bool)Property(f, "Active"))
                .Select(f => (string)Field(f, "m_Id")).ToList();
        }

        private static NativeMove Bind(ModEditor editor, World world, WorldContextSnapshot scope)
        {
            editor.CheckOwnership(scope);
            return editor.Controller as NativeMove ?? new NativeMove(world);
        }

        internal static MoveResult Read(ModEditor editor, World world, WorldContextSnapshot scope, MoveQuery query)
        {
            var api = Bind(editor, world, scope);
            var ticket = editor.Ticket(scope, api.tool);
            var selected = api.Selected();
            switch (query.Topic)
            {
                case MoveQueryTopicState:
                    var idle = ticket != null && api.Status == "Default" && api.Phase == "None" && !api.Manipulating;
                    return new MoveResultState {
                        Kind = "state", Scope = query.Scope, Active = api.Active, Ticket = ticket, Status = api.Status,
                        Phase = api.Phase, Manipulating = api.Manipulating, Mode = api.Mode,
                        Filtering = api.Filtering, Filters = api.Filters(), Selection = SelectionId(selected),
                        Selected = selected.Length, Full = Get<int>(api.Selection, "CountFull"),
                        Center = selected.Length == 0 ? null : Pose(Get<float3>(api.Selection, "Center")),
                        QueuedUndo = api.QueuedUndo, QueuedRedo = api.QueuedRedo,
                        Undo = idle && api.CanNavigate(false) ? api.last!.Digest : null,
                        Redo = idle && api.CanNavigate(true) ? api.last!.Digest : null,
                    };
                case MoveQueryTopicInspect t:
                    return new MoveResultInspect { Kind = "inspect", Scope = query.Scope,
                        Item = api.Item(Resolve(t.Ref), selected, api.Mask()) };
                case MoveQueryTopicSelection t:
                    var key = SelectionId(selected);
                    var page = new Window(t.Page, Revision(new[] { key }), selected.Length);
                    var mask = api.Mask();
                    return new MoveResultSelection {
                        Kind = "selection", Scope = query.Scope, Selection = key,
                        Offset = page.Offset, Total = selected.Length, Revision = Revision(new[] { key }), Next = page.Next,
                        Entries = selected.Skip(page.Offset).Take(page.End - page.Offset).Select(x => api.Item(x, selected, mask)).ToList(),
                    };
                case MoveQueryTopicSearch t: return api.Search(query.Scope, t, selected);
                case MoveQueryTopicPreview t when ticket != null:
                    api.Idle();
                    return api.Preview(query.Scope, ticket, selected, t);
                default: throw new ModUnavailable("MOVE_SELECTION_REQUIRED");
            }
        }

        private void Idle()
        {
            if (Status != "Default" || Phase != "None" || Manipulating) throw new ModUnavailable("MOVE_TOOL_BUSY");
        }

        internal static void Apply(ModEditor editor, ModCall call, MoveApplyQueryTarget target)
        {
            var api = Bind(editor, call.World, call.Scope);
            api.Idle();
            if (target is MoveApplyQueryTargetOpen)
            {
                if (Get<bool>(api.Selection, "Any")) throw new ModUnavailable("MOVE_PLAYER_SELECTION");
                var current = api.Current;
                editor.Open(call, api.Toggle(), t => ReferenceEquals(t, api.tool),
                    () => !Get<bool>(api.Selection, "Any") && ReferenceEquals(current, api.Current), api);
                return;
            }
            if (target is MoveApplyQueryTargetRelease close)
            {
                var toggle = api.Toggle();
                editor.Release(call, api.tool, close.Ticket, () =>
                {
                    if (Get<bool>(api.Selection, "Any")) Call(api.Selection, "Clear");
                    toggle();
                }, () => !Get<bool>(api.Selection, "Any"));
                return;
            }
            var ticket = target switch {
                MoveApplyQueryTargetMode t => t.Ticket, MoveApplyQueryTargetFiltering t => t.Ticket,
                MoveApplyQueryTargetFilter t => t.Ticket, MoveApplyQueryTargetSelect t => t.Ticket,
                MoveApplyQueryTargetApply t => t.Ticket, MoveApplyQueryTargetUndo t => t.Ticket,
                MoveApplyQueryTargetRedo t => t.Ticket, _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            editor.Require(call, api.tool, ticket);
            switch (target)
            {
                case MoveApplyQueryTargetSelect select: api.Select(editor, call, select); return;
                case MoveApplyQueryTargetApply apply: api.Commit(editor, call, apply); return;
                case MoveApplyQueryTargetUndo undo: api.Navigate(editor, call, undo.Digest, false); return;
                case MoveApplyQueryTargetRedo redo: api.Navigate(editor, call, redo.Digest, true); return;
                default: api.Configure(call, target); return;
            }
        }

        private void Configure(ModCall call, MoveApplyQueryTarget target)
        {
            void Set(Action action, Func<bool> confirmed)
            {
                call.Submit(action);
                if (confirmed()) call.Finish("MOVE_OPTION_CONFIRMED", "changed");
                else call.Fail("MOVE_OPTION_UNCONFIRMED");
            }
            switch (target)
            {
                case MoveApplyQueryTargetMode t:
                    if (Change(call, Mode, t.Expected, t.Desired)) Set(Button(t.Desired), () => Mode == t.Desired);
                    break;
                case MoveApplyQueryTargetFiltering t:
                    if (!Change(call, Filtering, t.Expected, t.Desired)) break;
                    var panel = Trigger<Action<string, string, int>>("MIT_PanelLabelMouseUp");
                    Set(() => panel("filters", "filtersAll", 0), () => Filtering == t.Desired);
                    break;
                case MoveApplyQueryTargetFilter t:
                    if (!Change(call, Filters().Contains(t.Name), t.Expected, t.Desired)) break;
                    var check = Trigger<Action<string, string, bool>>("MIT_PanelCheckboxChange");
                    Set(() => check("filters", t.Name, t.Desired), () => Filters().Contains(t.Name) == t.Desired);
                    break;
                default: throw new ModUnavailable("MOD_ACTION_UNAVAILABLE");
            }
        }

        private void Track(ModEditor editor, Entity[] selection)
        {
            var current = Current;
            editor.Track(() => ReferenceEquals(current, Current) && Selected().SequenceEqual(selection));
        }
    }
}
