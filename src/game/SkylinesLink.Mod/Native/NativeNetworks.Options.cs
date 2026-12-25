using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Entities;
using Game.Common;
using Game.Prefabs;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using FilterRow = SkylinesLink.Contracts.NetworksResultFiltersEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeNetworks
    {
        private (object selected, int available, string binding) Options(string field)
        {
            var key = field switch
            {
                "snaps" => "Snaps", "targets" => "Targets", "views" => "Views",
                _ => throw new ModUnavailable("NETWORK_OPTION_UNAVAILABLE"),
            };
            return (Get<object>(Tool, "Selected" + key), Convert.ToInt32(ModApi.Read(Tool, "Available" + key)),
                "TRIGGER:SELECTED_" + key.ToUpperInvariant());
        }

        private NetworksResultFilters Filters(ModScope scope, NetworksQueryTopicFilters request)
        {
            var (selected, available, _) = Options(request.Field);
            int flags = Convert.ToInt32(selected);
            var rows = new List<FilterRow>();
            foreach (var name in Enum.GetNames(selected.GetType()))
            {
                int bit = EnumIndex(selected, name);
                if (bit > 0 && (bit & (bit - 1)) == 0 && (bit & available) == bit)
                    rows.Add(new FilterRow { Name = name, Enabled = (flags & bit) != 0 });
            }
            int rev = Revision(rows.Select(r => r.Name + "/" + r.Enabled).Prepend(Mode + "/" + request.Field));
            var window = new Window(request.Page, rev, rows.Count);
            return new NetworksResultFilters {
                Kind = "filters", Scope = scope, Field = request.Field, Revision = rev,
                Offset = window.Offset, Total = rows.Count, Next = window.Next,
                Entries = rows.GetRange(window.Offset, window.End - window.Offset),
            };
        }

        private void Filter(ModCall call, NetworksApplyQueryTargetFilter request)
        {
            var (selected, available, binding) = Options(request.Field);
            int bit = EnumIndex(selected, request.Name);
            if (bit <= 0 || (bit & (bit - 1)) != 0 || (available & bit) == 0)
                throw new ModUnavailable("NETWORK_OPTION_UNAVAILABLE");
            int flags = Convert.ToInt32(selected);
            if (!Change(call, (flags & bit) != 0, request.Expected, request.Desired)) return;
            var apply = Callback<Action<int>>(provider, "NetworkTools", binding);
            int next = request.Desired ? flags | bit : flags & ~bit;
            call.Submit(() => apply(next));
            if (Convert.ToInt32(Options(request.Field).selected) == next)
                call.Finish("NETWORK_FILTER_CONFIRMED", "changed", request.Name, 1);
            else call.Fail("NETWORK_FILTER_UNCONFIRMED");
        }

        private void SelectAsset(ModCall call, NetworksApplyQueryTargetAsset request)
        {
            var parameter = Parameter(request.Key);
            var row = Row(parameter, ActiveMask);
            if (row.Type != "asset" || !row.Editable) throw new ModUnavailable("NETWORK_PARAMETER_INACTIVE");
            var asset = Resolve(request.Ref);
            var manager = world.EntityManager;
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs ||
                !NativePlacementAssets.TryGetRegistered(manager, prefabs, asset, out var prefab) ||
                prefab == null || NativePlacementAssets.ReadNativeId(prefabs, prefab) != request.NativeId)
                throw new ModUnavailable("ASSET_CHANGED");
            if (manager.HasEnabledComponent<Locked>(asset)) throw new ModUnavailable("ASSET_LOCKED");
            if (NativePlacementAssets.ContentAvailable(manager, prefabs, asset, prefab) != true)
                throw new ModUnavailable("CONTENT_UNAVAILABLE");
            if (prefab is not (RoadPrefab or PathwayPrefab or TrackPrefab or WaterwayPrefab) ||
                !manager.HasComponent<PlaceableNetData>(asset))
                throw new ModUnavailable("NETWORK_ASSET_REQUIRED");
            if (!Change(call, row.Asset == null ? Entity.Null : Resolve(row.Asset),
                request.Expected == null ? Entity.Null : Resolve(request.Expected), asset)) return;
            var selector = SystemOf(world, provider, "NetworkTools.Systems.UI.NT_PrefabSelectionUISystem");
            var select = Callback<Action<string, Entity>>(provider, "NetworkTools", "TRIGGER:PS:SELECT", selector);
            call.Submit(() => select(row.Key, asset));
            if (Get<Entity>(parameter, "NetPrefabEntity") == asset && ReferenceEquals(ModApi.Read(parameter, "Prefab"), prefab))
                call.Finish("NETWORK_ASSET_CONFIRMED", "changed", Id(asset), 1);
            else call.Fail("NETWORK_ASSET_UNCONFIRMED");
        }
    }
}
