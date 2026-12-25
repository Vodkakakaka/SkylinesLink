using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using Option = SkylinesLink.Contracts.AnarchyResultUpgradesEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeAnarchy
    {
        private const string Mod = "Anarchy.AnarchyMod";
        private readonly Assembly provider;
        private readonly ToolSystem tools;
        private readonly object settings, ui, roads, refresh;
        private readonly string? selection;

        private static Assembly? Provider => NativeActiveMods.Loaded("74604", "Anarchy", "1.8.1.0", "6db3c8f2ffb54c4c860e0096d02e1bfe");

        private NativeAnarchy(NativeCatalog catalog, World world, WorldContextSnapshot scope)
        {
            provider = Provider ?? throw new ModUnavailable("ANARCHY_NOT_LOADED_OR_UNSUPPORTED");
            settings = ProviderSettings(provider, Mod);
            tools = ModEditor.Tools(world);
            ui = SystemOf(world, provider, "Anarchy.Systems.Common.AnarchyUISystem");
            roads = SystemOf(world, provider, "Anarchy.Systems.NetworkAnarchy.NetworkAnarchyUISystem");
            refresh = SystemOf(world, provider, "Anarchy.Systems.OverridePrevention.PreventCullingSystem");
            selection = catalog.CurrentTicket(scope);
        }

        internal static bool AutomaticBulldozer => Provider is { } provider &&
            Get<bool>(ProviderSettings(provider, Mod), "AnarchicBulldozer");

        internal static bool Bypassing(World world)
        {
            if (Provider is not { } provider) return false;
            var system = SystemOf(world, provider, "Anarchy.Systems.Common.AnarchyUISystem");
            return Get<bool>(system, "AnarchyEnabled") || Items(Call(system, "GetAllowableErrorTypes")!).Any();
        }

        private bool ObjectOptions => tools.activeTool is ObjectToolSystem && (bool)Bound(ui, "m_ShowElevationSettingsOption") &&
            (bool)Bound(ui, "m_ObjectToolValidMode") && !(bool)Bound(ui, "m_IsInappropriatePrefab");
        private bool NetworkOptions => tools.activeTool is NetToolSystem &&
            (Get<bool>(settings, "NetworkUpgradesToolOptions") || Get<bool>(settings, "NetworkAnarchyToolOptions"));
        private bool Enabled => Get<bool>(ui, "AnarchyEnabled");
        private bool Multiple => Get<bool>(settings, "AllowPlacingMultipleUniqueBuildings");
        private bool Pending => Get<bool>(refresh, "RunNow");
        private float Level(bool variance) => (float)Bound(ui, variance ? "m_ElevationVariance" : "m_ElevationValue");
        private float Step(bool variance) => (float)Bound(ui, variance ? "m_ElevationVarianceStep" : "m_ElevationStep");

        private HashSet<string> Disabled() =>
            new(Items(Call(ui, "GetAllowableErrorTypes")!).Select(item => item.ToString()!), StringComparer.Ordinal);

        internal static AnarchyResult Read(NativeCatalog catalog, World world, WorldContextSnapshot scope, AnarchyQuery query)
        {
            var api = new NativeAnarchy(catalog, world, scope);
            var source = query.Scope;
            if (query.Topic is AnarchyQueryTopicUpgrades u) return api.Upgrades(source, u.Channel, u.Page);
            var disabled = api.Disabled();
            if (query.Topic is AnarchyQueryTopicChecks c)
            {
                var rows = Items(Bound(api.ui, "m_ErrorChecksBinding")).Select(check =>
                {
                    var name = Call(check, "GetErrorType")!.ToString()!;
                    return new AnarchyResultChecksEntriesItem { Name = name, Disabled = disabled.Contains(name),
                        Policy = Call(check, "GetDisableState")!.ToString()! };
                }).ToList();
                var revision = Revision(rows.Select(r => r.Name + r.Policy + r.Disabled));
                var window = new Window(c.Page, revision, rows.Count);
                return new AnarchyResultChecks { Kind = "checks", Scope = source, Next = window.Next,
                    Total = rows.Count, Offset = window.Offset, Revision = revision,
                    Entries = rows.GetRange(window.Offset, window.End - window.Offset) };
            }
            return new AnarchyResultState
            {
                Kind = "state", Scope = source, Selection = api.selection, ActiveTool = api.tools.activeTool?.toolID,
                Enabled = api.Enabled, IgnoreErrors = api.tools.ignoreErrors, MultipleUniques = api.Multiple,
                AutomaticBulldozer = Get<bool>(api.settings, "AnarchicBulldozer"), DisabledChecks = disabled.Count,
                ObjectOptions = api.ObjectOptions, NetworkOptions = api.NetworkOptions,
                Elevation = api.Level(false), Variance = api.Level(true), Step = api.Step(false),
                VarianceStep = api.Step(true), Locked = Get<bool>(api.ui, "LockElevation"),
                ReplaceLeft = Get<bool>(api.roads, "ReplaceLeftUpgrade"), ReplaceRight = Get<bool>(api.roads, "ReplaceRightUpgrade"),
                ReplaceComposition = Get<bool>(api.roads, "ReplaceComposition"),
                PreventCulling = Get<bool>(api.settings, "PreventAccidentalPropCulling"), RefreshPending = api.Pending,
                RefreshFrames = Get<int>(api.settings, "PropRefreshFrequency"),
            };
        }

        private static readonly (string Channel, string Binding, string Member, string Mask)[] Channels = {
            ("left", "LeftUpgrade", "LeftUpgrade", "m_LeftShowUpgrade"),
            ("right", "RightUpgrade", "RightUpgrade", "m_RightShowUpgrade"),
            ("composition", "Composition", "NetworkComposition", "m_ShowComposition"),
        };

        // One click can remove an incompatible setting on another side. Bind
        // the request to the full configuration, including currently hidden bits.
        private (string Digest, List<Option> Rows) Options(string channel)
        {
            if (!NetworkOptions) throw new ModUnavailable("NETWORK_ASSET_REQUIRED");
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write(selection ?? "");
            var rows = new List<Option>();
            foreach (var entry in Channels)
            {
                int available = Convert.ToInt32(Bound(roads, entry.Mask));
                var effective = Get<object>(roads, entry.Member);
                int enabled = Convert.ToInt32(effective);
                writer.Write(available);
                writer.Write(Convert.ToInt32(Bound(roads, "m_" + entry.Binding)));
                writer.Write(Get<bool>(roads, "Replace" + entry.Binding));
                if (entry.Channel != channel) continue;
                foreach (var value in Enum.GetValues(effective.GetType()))
                {
                    int flag = Convert.ToInt32(value);
                    if (flag == 0 || (flag & (flag - 1)) != 0) continue;
                    rows.Add(new Option { Name = value.ToString()!, Enabled = (enabled & flag) != 0,
                        Available = (available & flag) != 0 });
                }
            }
            return (Digest(bytes), rows);
        }

        private AnarchyResultUpgrades Upgrades(ModScope scope, string channel, ModPage? page)
        {
            var (digest, rows) = Options(channel);
            var rev = Revision(new[] { digest, channel });
            var window = new Window(page, rev, rows.Count);
            return new AnarchyResultUpgrades { Kind = "upgrades", Scope = scope, Channel = channel, Digest = digest,
                Total = rows.Count, Offset = window.Offset, Revision = rev, Next = window.Next,
                Entries = rows.GetRange(window.Offset, window.End - window.Offset) };
        }

        internal static void Apply(NativeCatalog catalog, ModCall call, AnarchyApplyQueryTarget target)
        {
            var api = new NativeAnarchy(catalog, call.World, call.Scope);
            if (target is AnarchyApplyQueryTargetRefresh)
            {
                if (api.Pending) { call.Finish("PROP_REFRESH_PENDING", "unchanged"); return; }
                // The provider skips updates with no matching props. RunNow would
                // stay armed indefinitely, including for unrelated future props.
                if (api.refresh.GetType().GetField("m_CullingInfoQuery", BindingFlags.NonPublic | BindingFlags.Instance)
                    ?.GetValue(api.refresh) is not EntityQuery props || !((ComponentSystemBase)api.refresh).Enabled)
                    throw new ModUnavailable("REFRESH_UNAVAILABLE");
                if (props.IsEmptyIgnoreFilter) { call.Finish("PROP_REFRESH_NO_TARGET", "unchanged", affected: 0); return; }
                var request = api.settings.GetType().GetProperty("RefreshProps") ??
                    throw new ModUnavailable("REFRESH_UNAVAILABLE");
                call.Submit(() => request.SetValue(api.settings, true));
                if (!api.Pending) { call.Fail("REFRESH_UNCONFIRMED"); return; }
                call.Follow(5, () =>
                {
                    if (!api.Pending) call.Finish("PROP_REFRESH_CONSUMED", "requested");
                });
                return;
            }
            var selection = target switch
            {
                AnarchyApplyQueryTargetElevation t => t.Selection,
                AnarchyApplyQueryTargetVariance t => t.Selection,
                AnarchyApplyQueryTargetStep t => t.Selection,
                AnarchyApplyQueryTargetLock t => t.Selection,
                AnarchyApplyQueryTargetUpgrade t => t.Selection,
                _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            if (api.selection != selection) throw new ModUnavailable("SELECTION_CHANGED");
            if (api.tools.ignoreErrors || api.Enabled || api.Disabled().Count != 0 || api.Multiple)
                throw new ModUnavailable("NORMAL_COLLISIONS_REQUIRED");
            if (target is AnarchyApplyQueryTargetUpgrade u) api.Upgrade(call, u);
            else if (api.ObjectOptions) api.ObjectAction(call, target);
            else throw new ModUnavailable("OBJECT_ELEVATION_UNAVAILABLE");
        }

        private void Upgrade(ModCall call, AnarchyApplyQueryTargetUpgrade t)
        {
            var (digest, rows) = Options(t.Channel);
            if (digest != t.Digest) throw new ModUnavailable("MOD_VALUE_CHANGED");
            var row = rows.Find(r => r.Name == t.Name && r.Available) ??
                throw new ModUnavailable("NETWORK_OPTION_UNAVAILABLE");
            if (!Change(call, row.Enabled, t.Expected, t.Desired)) return;
            var entry = Channels.Single(c => c.Channel == t.Channel);
            var value = EnumIndex(Get<object>(roads, entry.Member), row.Name);
            var toggle = Callback<Action<int>>(provider, "Anarchy", entry.Binding, roads);
            call.Submit(() => toggle(value));
            if (Options(t.Channel).Rows.Any(r => r.Name == row.Name && r.Available && r.Enabled == t.Desired))
                call.Finish("NETWORK_OPTION_CONFIRMED", "changed", t.Channel + "." + row.Name);
            else call.Fail("NETWORK_OPTION_UNCONFIRMED");
        }

        private void ObjectAction(ModCall call, AnarchyApplyQueryTarget target)
        {
            void Set(string name, Func<bool> confirmed)
            {
                call.Submit(Callback<Action>(provider, "Anarchy", name, ui));
                if (confirmed()) call.Finish("OBJECT_ELEVATION_CONFIRMED", "changed", name);
                else call.Fail("OBJECT_ELEVATION_UNCONFIRMED");
            }
            void Adjust(bool variance, float expected, float desired, float step)
            {
                if (!Change(call, Level(variance), expected, desired)) return;
                if (Step(variance) != step) throw new ModUnavailable("MOD_VALUE_CHANGED");
                string name = variance ? "ElevationVariance" : "Elevation";
                if (desired == 0) name = variance ? "ResetElevationVariance" : "ResetElevationToggled";
                else if (desired == expected + step) name = "Increase" + name;
                else if (desired == expected - step && (!variance || desired > 0)) name = "Decrease" + name;
                else throw new ModUnavailable("ONE_ELEVATION_STEP_OR_RESET");
                Set(name, () => Level(variance) == desired);
            }

            switch (target)
            {
                case AnarchyApplyQueryTargetElevation t:
                    Adjust(false, (float)t.Expected, (float)t.Desired, (float)t.Step);
                    break;
                case AnarchyApplyQueryTargetVariance t:
                    Adjust(true, (float)t.Expected, (float)t.Desired, (float)t.Step);
                    break;
                case AnarchyApplyQueryTargetLock t:
                    if ((bool)Bound(ui, "m_DisableElevationLock")) throw new ModUnavailable("ELEVATION_LOCK_UNAVAILABLE");
                    if (Change(call, Get<bool>(ui, "LockElevation"), t.Expected, t.Desired))
                        Set("LockElevationToggled", () => Get<bool>(ui, "LockElevation") == t.Desired);
                    break;
                case AnarchyApplyQueryTargetStep t:
                    var step = Step(t.Variance);
                    if (!Change(call, step, (float)t.Expected, (float)t.Desired)) return;
                    float next = step switch { 10 => 2.5f, 2.5f => 1, 1 => 0.1f, _ => 10 };
                    if (next != (float)t.Desired) throw new ModUnavailable("INVALID_NEXT_STEP");
                    Set(t.Variance ? "ElevationVarianceStep" : "ElevationStep", () => Step(t.Variance) == next);
                    break;
                default: throw new ModUnavailable("MOD_ACTION_UNAVAILABLE");
            }
        }
    }
}
