using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Entities;
using Game.Common;
using Game.Prefabs;
using Game.SceneFlow;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Entry = SkylinesLink.Contracts.AssetSearchResultAssetSearchEntriesItem;
using IndexEntry = SkylinesLink.Contracts.AssetSearchResultAssetSearchEntriesItemFindIt;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeAssetSearch
    {
        internal static AssetSearchResult Capture(World world, EntityReadQuery query)
        {
            if (query.AssetFilter is not { } filter || world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs)
                return Unavailable("SOURCE_UNAVAILABLE");
            if (filter.ModId != null && !NativeActiveMods.IsId(filter.ModId)) return Unavailable("INVALID_MOD_ID");

            var index = FindItIndex.Open();
            bool needsIndex = filter.Source == "findIt" || filter.Category != null || filter.FavoritesOnly;
            if (needsIndex && index == null) return Unavailable("FIND_IT_UNAVAILABLE");
            bool favorites = filter.FavoritesOnly || string.Equals(filter.Category, "Favorite", StringComparison.OrdinalIgnoreCase);
            var category = string.Equals(filter.Category, "Any", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(filter.Category, "Favorite", StringComparison.OrdinalIgnoreCase) ? null : filter.Category;
            var entities = world.EntityManager;
            int offset = query.PageOffset, unavailable = 0;
            var entries = new List<Entry>(6);
            string? locale = GameManager.instance.localizationManager?.activeLocaleId;
            var group = category == null ? null : index!.Group(category);
            if (category != null && group == null) return Unavailable("FIND_IT_CATEGORY_UNAVAILABLE");
            var favoriteList = favorites ? index!.Group("Favorite") : null;
            int? favoriteRevision = favoriteList == null ? null : ModApi.Get<int>(favoriteList, "Version");
            if (favorites && favoriteRevision == null) return Unavailable("FAVORITES_UNAVAILABLE");
            string Version(int size, string order) => NativePlacementAssets.ScopedMembership(query.InstanceId, query.Generation,
                FormattableString.Invariant($"assets:{order}:{size}:{locale}:{index?.Count}:{filter.Source}:{filter.ModId}:{filter.FavoritesOnly}:{favoriteRevision}:{filter.Category?.Length}:{filter.Category}:{filter.Text}"));

            bool Visit(Entity entity, int slot, object? indexed)
            {
                if (!NativePlacementAssets.TryGetRegistered(entities, prefabs, entity, out var asset) || asset == null ||
                    indexed != null && !ReferenceEquals(index!.Row(entity, asset), indexed))
                {
                    ++unavailable;
                    return true;
                }
                string? modId = NativeTextFact.Read(() => asset.asset?.GetMeta().platformID, 16).Value;
                if (!NativeActiveMods.IsId(modId)) modId = null;
                if (filter.ModId != null && modId != filter.ModId || filter.Source == "subscriptions" && modId == null)
                    return true;

                var found = index?.Read(indexed ?? index.Row(entity, asset));
                if (needsIndex && found == null || favorites && found?.Favorite != true ||
                    category != null && !string.Equals(category, found?.Category, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(category, found?.SubCategory, StringComparison.OrdinalIgnoreCase))
                    return true;

                string? name = NativeTextFact.Read(() => asset.name, 128).Value;
                if (indexed == null && filter.Text != null && !Contains(name, filter.Text) && !Contains(found?.Name, filter.Text)) return true;
                // Zoning and manual placement are distinct qualifications. A growable can also
                // have PlaceableObjectData, especially with an extended tool catalogue.
                var kind = NativePlacementAssets.Growable(entities, entity)
                    ? "growable" : NativePlacementAssets.PlaceableKind(entities, entity, asset, entities.HasComponent<PlaceableNetData>(entity));
                var entry = new Entry {
                    Slot = slot, Ref = new() { Index = entity.Index, Version = entity.Version },
                    NativeId = NativePlacementAssets.ReadNativeId(prefabs, asset), Name = name, ModId = modId,
                    PrefabType = NativeTextFact.Read(() => asset.GetType().Name, 96).Value ?? "unknown",
                    ItemKind = kind ?? (asset is ZonePrefab ? "zone" : asset is RenderPrefabBase ? "mesh" : "other"),
                    Locked = entities.HasEnabledComponent<Locked>(entity),
                    ContentAvailable = NativePlacementAssets.ContentAvailable(entities, prefabs, entity, asset),
                    FindIt = found,
                };
                if (entities.TryGetComponent<BuildingData>(entity, out var building) &&
                    building.m_LotSize.x > 0 && building.m_LotSize.y > 0)
                    entry.LotCells = new() { Width = building.m_LotSize.x, Depth = building.m_LotSize.y };
                entries.Add(entry);
                return entries.Count < 6;
            }

            int slots, scanned;
            string membership;
            if (filter.Source == "findIt")
            {
                try
                {
                    var source = favoriteList ?? group ?? index!.Group("Any");
                    if (source == null) return Unavailable("FIND_IT_CATEGORY_UNAVAILABLE");
                    var view = index!.View(filter.Text, source);
                    slots = view.Ordered.Count;
                    membership = Version(slots, view.Version);
                    if (query.PageRevision != null && query.PageRevision != membership) return Unavailable("CATALOG_CHANGED");
                    if (offset > slots) return Unavailable("PAGE_OUT_OF_RANGE");
                    scanned = 0;
                    while (scanned < 512 && offset + scanned < slots)
                    {
                        int slot = offset + scanned++;
                        var row = view.Ordered[slot];
                        if (row == null) { unavailable++; continue; }
                        if (view.Accept != null && !view.Accept(row)) continue;
                        if (index.Prefab(row) is not { } asset || !prefabs.TryGetEntity(asset, out var id))
                        { unavailable++; continue; }
                        if (!Visit(id, slot, row)) break;
                    }
                }
                catch (ModUnavailable error) { return Unavailable(error.Message); }
                catch (TargetInvocationException) { return Unavailable("FIND_IT_SEARCH_UNAVAILABLE"); }
            }
            else
            {
                var prefab = ComponentType.ReadOnly<PrefabData>();
                using var directory = entities.CreateEntityQuery(new EntityQueryDesc {
                    // The enabled bit is checked for each registration during the scan.
                    Options = EntityQueryOptions.IgnoreComponentEnabledState,
                    All = filter.Source == "subscriptions" || filter.ModId != null
                        ? new[] { prefab, ComponentType.ReadOnly<ModPrerequisiteData>() } : new[] { prefab },
                    None = new[] { ComponentType.ReadOnly<Deleted>() },
                });
                slots = directory.CalculateEntityCount();
                membership = Version(slots, directory.GetCombinedComponentOrderVersion(false).ToString());
                if (query.PageRevision != null && query.PageRevision != membership) return Unavailable("CATALOG_CHANGED");
                if (offset > slots) return Unavailable("PAGE_OUT_OF_RANGE");
                scanned = NativeEntityRead.ScanPage(entities, directory, offset, Math.Min(slots - offset, 512),
                    (id, slot) => Visit(id, slot, null));
            }
            int end = offset + scanned;
            if (end < slots && scanned == 0) return Unavailable("CATALOG_CHANGED");
            return new AssetSearchResultAssetSearch {
                Kind = "assetSearch", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Offset = offset, TotalSlots = slots, Scanned = scanned, Entries = entries,
                FindItReady = index != null, UnavailableSlots = unavailable,
                Next = end < slots ? new() { Offset = end, Membership = membership } : null,
            };
        }

        private static bool Contains(string? name, string text) =>
            name != null && name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;

        internal static AssetSearchResult Unavailable(string reason) =>
            new AssetSearchResultUnavailable { Kind = "unavailable", Reason = reason };

        // Read Find It's published index without using the player's category, search text,
        // cached search or selection. Entity indices may be reused after a load.
        internal sealed class FindItIndex
        {
            private readonly IDictionary items;
            private readonly PropertyInfo prefab, name, category, subCategory, favorite;
            internal Type Api { get; }
            private FindItIndex(IDictionary items, Type type, Type api)
            {
                Api = api;
                this.items = items;
                PropertyInfo Readable(string key) => type.GetProperty(key, BindingFlags.Instance | BindingFlags.Public)
                    ?? throw new MissingMemberException(type.Name, key);
                prefab = Readable("Prefab");
                name = Readable("Name");
                category = Readable("Category");
                subCategory = Readable("SubCategory");
                favorite = Readable("IsFavorited");
            }

            internal int Count => items.Count;

            internal object Settings => ModApi.Get<object>(ModApi.TypeOf(Api.Assembly, "FindIt.Mod"), "Settings");

            internal IEnumerable<(string Category, string SubCategory, object List)> Groups()
            {
                foreach (DictionaryEntry category in ModApi.Get<IDictionary>(Api, "CategorizedPrefabs"))
                    foreach (DictionaryEntry list in (IDictionary)category.Value)
                        yield return (category.Key.ToString(), list.Key.ToString(), list.Value);
            }

            internal object? Group(string key)
            {
                // Every category publishes its own Any list. Other keys are qualified by Find It.
                foreach (var (category, subCategory, list) in Groups())
                    if (string.Equals(subCategory == "Any" ? category : subCategory, key, StringComparison.OrdinalIgnoreCase))
                        return list;
                return null;
            }

            // Use the same ordered list and predicates as ProcessSearch with a
            // private filter, leaving the UI selection and cached results intact.
            internal (IList Ordered, string Version, Predicate<object>? Accept) View(
                string? text, object group)
            {
                var ordered = ModApi.Get<IList>(group, "OrderedList");
                var settings = Settings;
                string version = $"{ModApi.Get<int>(group, "Version")}:{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(ordered)}:" +
                    $"{ModApi.Get<bool>(settings, "StrictSearch")}:{ModApi.Get<bool>(settings, "LinguisticSearch")}";
                if (text == null) return (ordered, version, null);

                var type = ModApi.TypeOf(Api.Assembly, "FindIt.Domain.Filters");
                if (ModApi.Read(type, "GetCustomSearchFunction") != null)
                    throw new ModUnavailable("FIND_IT_CUSTOM_SEARCH_UNSUPPORTED");
                var filters = Activator.CreateInstance(type)!;
                type.GetProperty("CurrentSearch")!.SetValue(filters, text);
                var tests = new List<Delegate>();
                foreach (Delegate test in (IEnumerable)ModApi.Call(filters, "GetFilterList")!) tests.Add(test);
                var argument = new object[1];
                bool Accept(object row)
                {
                    argument[0] = row;
                    foreach (var test in tests) if (test.DynamicInvoke(argument) is not true) return false;
                    return true;
                }
                return (ordered, version, Accept);
            }

            internal PrefabBase? Prefab(object row) => prefab.GetValue(row) as PrefabBase;

            internal static FindItIndex? Open()
            {
                try
                {
                    var assembly = NativeActiveMods.Loaded("77240", "FindIt", "2.0.3.0", "a264a266b90f4f68bed8d7ac6f356a45");
                    var util = assembly?.GetType("FindIt.Utilities.FindItUtil");
                    if (util?.GetProperty("IsReady")?.GetValue(null) is not true ||
                        util.GetProperty("AllPrefabs")?.GetValue(null) is not IDictionary rows ||
                        assembly?.GetType("FindIt.Domain.PrefabIndex") is not Type type) return null;
                    return new FindItIndex(rows, type, util);
                }
                catch (Exception) { return null; }
            }

            internal object? Row(Entity entity, PrefabBase asset)
            {
                object? row = items[entity.Index];
                return row != null && ReferenceEquals(prefab.GetValue(row), asset) ? row : null;
            }

            internal IndexEntry? Read(object? row)
            {
                if (row == null) return null;
                return new IndexEntry {
                    Name = NativeTextFact.Read(() => name.GetValue(row) as string, 128).Value,
                    Category = NativeTextFact.Read(() => category.GetValue(row)?.ToString(), 80).Value,
                    SubCategory = NativeTextFact.Read(() => subCategory.GetValue(row)?.ToString(), 80).Value,
                    Favorite = (bool)favorite.GetValue(row),
                };
            }
        }
    }
}
