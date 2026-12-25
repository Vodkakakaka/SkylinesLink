using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Colossal.Entities;
using Game;
using Game.Prefabs;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeBulldozer
    {
        private readonly World world;
        private readonly Assembly provider;
        private readonly object ui, settings;
        private readonly ToolSystem tools;
        private readonly BulldozeToolSystem main;
        private readonly ToolBaseSystem parts;
        private readonly PrefabSystem prefabs;
        private EntityManager Entities => world.EntityManager;
        private string? Mode => tools.activeTool == main ? "main" : tools.activeTool == parts ? "parts" : null;
        private string Target => Name(ui, "SelectedRaycastTarget")!;
        private string Selection => Name(ui, "ActiveSelectionMode")!;
        private bool Upgrade => Get<bool>(ui, "UpgradeIsMain");
        private object Flags => Get<object>(ui, "SelectedVanillaFilters");
        private bool Filter(string name) => (Convert.ToInt32(Flags) & EnumIndex(Flags, name)) != 0;
        private ModToolPhase? Phase => world.GetExistingSystemManaged<ModToolPhase>();
        private Entity Selected => Phase?.Target(main)?.m_OriginalEntity ?? Entity.Null;

        private NativeBulldozer(World world)
        {
            this.world = world;
            provider = NativeActiveMods.Loaded("75250", "BetterBulldozer", "1.3.19.0", "e495c09f3f0845e7b67786438ffec533")
                ?? throw new ModUnavailable("BETTER_BULLDOZER_NOT_LOADED_OR_UNSUPPORTED");
            ui = SystemOf(world, provider, "Better_Bulldozer.Systems.BetterBulldozerUISystem");
            settings = ProviderSettings(provider, "Better_Bulldozer.BetterBulldozerMod");
            tools = ModEditor.Tools(world);
            main = world.GetExistingSystemManaged<BulldozeToolSystem>() ?? throw new ModUnavailable("TOOL_SYSTEM_UNAVAILABLE");
            parts = (ToolBaseSystem)SystemOf(world, provider, "Better_Bulldozer.Tools.SubElementBulldozerTool");
            prefabs = world.GetExistingSystemManaged<PrefabSystem>() ?? throw new ModUnavailable("PREFABS_UNAVAILABLE");
        }

        internal static BulldozerResult Read(ModEditor editor, World world, WorldContextSnapshot scope, BulldozerQuery query)
        {
            var api = new NativeBulldozer(world);
            var source = query.Scope;
            var ticket = api.Mode == null ? null : editor.Ticket(scope, api.tools.activeTool);
            return query.Topic switch
            {
                BulldozerQueryTopicState => new BulldozerResultState {
                    Kind = "state", Scope = source, Mode = api.Mode, Target = api.Target, Selection = api.Selection,
                    Ticket = ticket, Active = api.Mode != null,
                    Selected = ticket != null && api.Selected != Entity.Null ? Ref(api.Selected) : null,
                    Filters = Enum.GetNames(api.Flags.GetType()).Where(api.Filter).ToList(),
                    Areas = Name(api.ui, "AreasFilter"), Markers = Name(api.ui, "MarkersFilter"),
                    UpgradeIsMain = api.Upgrade, BypassConfirmation = api.main.debugBypassBulldozeConfirmation,
                    IgnoreErrors = api.tools.ignoreErrors || NativeAnarchy.Bypassing(world),
                    AutomaticAnarchy = NativeAnarchy.AutomaticBulldozer,
                    AllowNetworks = Get<bool>(api.settings, "AllowRemovingSubElementNetworks"),
                    AllowExtensions = Get<bool>(api.settings, "AllowRemovingExtensions"),
                    AutoBranding = Get<bool>(api.settings, "AutomaticRemovalBrandingObjects"),
                    AutoFences = Get<bool>(api.settings, "AutomaticRemovalFencesAndHedges"),
                    AutoGrass = Get<bool>(api.settings, "AutomaticRemovalManicuredGrass"),
                },
                BulldozerQueryTopicMembers t => api.Members(source, t.Owner, t.Page),
                BulldozerQueryTopicSuppressed t => api.Suppressed(source, t.Owner, t.Page),
                BulldozerQueryTopicPreview t when ticket != null => api.Preview(source, t, ticket),
                _ => throw new ModUnavailable("BULLDOZER_SELECT_TOOL_FIRST"),
            };
        }

        private BulldozePrefab ToolbarItem()
        {
            using var root = Entities.CreateEntityQuery(ComponentType.ReadOnly<UIToolbarGroupData>(),
                ComponentType.ReadOnly<UIGroupElement>(), ComponentType.ReadOnly<PrefabData>());
            using var groups = root.ToEntityArray(Allocator.Temp);
            foreach (var group in groups)
                foreach (var row in Entities.GetBuffer<UIGroupElement>(group, true))
                    if (NativePlacementAssets.TryGetRegistered(Entities, prefabs, row.m_Prefab, out var asset) &&
                        asset is BulldozePrefab prefab && !Entities.HasEnabledComponent<Locked>(row.m_Prefab))
                        return prefab;
            throw new ModUnavailable("BULLDOZER_PREFAB_UNAVAILABLE");
        }

        private Action Trigger(string name) => Callback<Action>(provider, "BetterBulldozer", name, ui);
        private Action Trigger(string name, int value)
        {
            var handler = Callback<Action<int>>(provider, "BetterBulldozer", name, ui);
            return () => handler(value);
        }

        private void Normal()
        {
            ModEditor.Normal(tools);
            if (main.debugBypassBulldozeConfirmation || NativeAnarchy.AutomaticBulldozer || NativeAnarchy.Bypassing(world))
                throw new ModUnavailable("NORMAL_BULLDOZER_REQUIRED");
        }

        private void Open(ModEditor editor, ModCall call, string mode)
        {
            Normal();
            var prefab = ToolbarItem();
            var toggle = Trigger("SubElementBulldozerButton");
            editor.Open(call, () =>
            {
                if (!tools.ActivatePrefabTool(prefab) || Mode == null)
                    throw new ModUnavailable("TOOL_REFUSED_ASSET");
                if (Mode != mode) toggle();
            }, t => Mode == mode && ReferenceEquals(t.GetPrefab(), prefab));
        }

        internal static void Apply(ModEditor editor, ModCall call, BulldozerApplyQueryTarget target)
        {
            var api = new NativeBulldozer(call.World);
            if (target is BulldozerApplyQueryTargetOpen open)
            {
                api.Open(editor, call, open.Mode);
                return;
            }
            if (api.Mode == null) throw new ModUnavailable("BULLDOZER_INACTIVE");
            var tool = api.tools.activeTool;
            if (target is BulldozerApplyQueryTargetRelease release)
            {
                editor.Release(call, tool, release.Ticket, () =>
                {
                    if (api.Selected != Entity.Null) api.Phase!.ClearTarget();
                    if (api.Mode == "parts") api.Trigger("SubElementBulldozerButton")();
                    api.tools.ActivatePrefabTool(null);
                });
                return;
            }
            var ticket = target switch
            {
                BulldozerApplyQueryTargetTarget t => t.Ticket,
                BulldozerApplyQueryTargetFilter t => t.Ticket,
                BulldozerApplyQueryTargetOption t => t.Ticket,
                BulldozerApplyQueryTargetUpgrade t => t.Ticket,
                BulldozerApplyQueryTargetSelect t => t.Ticket,
                BulldozerApplyQueryTargetApply t => t.Ticket,
                _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            editor.Require(call, tool, ticket);
            api.Normal();
            if (target is BulldozerApplyQueryTargetApply request) api.Commit(call, request);
            else if (api.Selected != Entity.Null) throw new ModUnavailable("BULLDOZER_PREVIEW_ACTIVE");
            else if (target is BulldozerApplyQueryTargetSelect pick) api.Select(editor, call, pick);
            else api.Edit(call, target);
        }

        private void Edit(ModCall call, BulldozerApplyQueryTarget target)
        {
            void Set(Action change, Func<bool> observed)
            {
                call.Submit(change);
                if (observed()) call.Finish("BULLDOZER_OPTION_CONFIRMED", "changed");
                else call.Fail("BULLDOZER_OPTION_UNCONFIRMED");
            }
            switch (target)
            {
                case BulldozerApplyQueryTargetTarget t:
                    if (!Change(call, Target, t.Expected, t.Desired)) return;
                    var option = t.Desired == "Vanilla" ? Target : t.Desired;
                    if (Mode == "parts" && option != "Markers") throw new ModUnavailable("BULLDOZER_MAIN_REQUIRED");
                    Set(Trigger(option switch {
                        "Areas" => "RaycastAreasButton", "Markers" => "RaycastMarkersButton",
                        "Lanes" => "RaycastLanesButton", _ => throw new ModUnavailable("BULLDOZER_TARGET_UNAVAILABLE"),
                    }), () => Target == t.Desired);
                    return;
                case BulldozerApplyQueryTargetFilter t when Target == "Vanilla" && Mode == "main":
                    if (!Change(call, Filter(t.Name), t.Expected, t.Desired)) return;
                    var toggle = Trigger("ChangeVanillaFilter", EnumIndex(Flags, t.Name));
                    // The provider's All button clears a mixed set on the first click.
                    var mixed = t.Name == "All" && t.Desired && Convert.ToInt32(Flags) != 0;
                    Set(() => { toggle(); if (mixed && Convert.ToInt32(Flags) == 0) toggle(); },
                        () => Filter(t.Name) == t.Desired);
                    return;
                case BulldozerApplyQueryTargetUpgrade t when Mode == "parts":
                    if (Change(call, Upgrade, t.Expected, t.Desired))
                        Set(Trigger(t.Desired ? "UpgradeIsMain" : "SubElementsOfMainElement"), () => Upgrade == t.Desired);
                    return;
                case BulldozerApplyQueryTargetOption t when t.Field == "selection" && Mode == "parts":
                    if (!Change(call, Selection, t.Expected, t.Desired)) return;
                    Set(Trigger("ChangeSelectionMode", EnumIndex(Get<object>(ui, "ActiveSelectionMode"), t.Desired)),
                        () => Selection == t.Desired);
                    return;
                case BulldozerApplyQueryTargetOption t:
                    string? ReadOption() => Name(ui, t.Field == "areas" ? "AreasFilter" : "MarkersFilter");
                    if (!Change(call, ReadOption(), t.Expected, t.Desired)) return;
                    string name = (Target, t.Field, t.Desired) switch
                    {
                        ("Areas", "areas", "Surfaces") => "SurfacesFilterButton",
                        ("Areas", "areas", "Spaces") => "SpacesFilterButton",
                        ("Markers", "markers", "StaticObjects") => "StaticObjectsFilterButton",
                        ("Markers", "markers", "Net") => "NetworksFilterButton",
                        _ => throw new ModUnavailable("BULLDOZER_OPTION_UNAVAILABLE"),
                    };
                    Set(Trigger(name), () => ReadOption() == t.Desired);
                    return;
                default: throw new ModUnavailable("BULLDOZER_OPTION_UNAVAILABLE");
            }
        }
    }
}
