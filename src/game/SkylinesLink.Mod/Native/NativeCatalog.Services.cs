using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using FindItIndex = SkylinesLink.Mod.Native.NativeAssetSearch.FindItIndex;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeCatalog
    {
        private static Type? Translator() => NativeActiveMods.Loaded("75426", "I18NEverywhere", "1.0.0.0", "4462cebd614144fabc323f867cdf0896")
            ?.GetType("I18NEverywhere.I18NEverywhere");

        private static Type? Importer() => NativeActiveMods.Loaded("80529", "ExtraAssetsImporter", "1.0.0.0", "9a98fa555684451ca9f6244dc6eeff02")
            ?.GetType("ExtraAssetsImporter.AssetImporter.AssetsImporterManager");
        private static Assembly? IconLibrary() =>
            NativeActiveMods.Loaded("79634", "AssetIconLibrary", "4.1.1.0", "74c22fcee2884fb1abaaf21597ee8601");

        // GetAvailableIcons can start an import and register UI hosts. Use only
        // the completed provider map and the same key order as IconReplacerSystem.
        private static Dictionary<string, string>? ReadyIcons(Assembly icons)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var source = icons.GetType("AssetIconLibrary.Utilities.IconLibraryUtil");
            return source?.GetProperty("IconsLoaded", flags)?.GetValue(null) is true
                ? source.GetField("cache", flags)?.GetValue(null) as Dictionary<string, string> : null;
        }

        private static CatalogResultAssetLibraryIcon? LookupIcon(PrefabBase prefab, string? active)
        {
            if (IconLibrary() is not { } library || ReadyIcons(library) is not { } icons) return null;
            string? resource = null;
            if (icons.TryGetValue(prefab.name, out var value) ||
                icons.TryGetValue(prefab.GetType().Name + "." + prefab.name, out value)) resource = Icon(value);
            return new() { Resource = resource, Active = resource != null && resource == active };
        }

        private CatalogResult Services(World world, ModScope scope, ToolSystem tools)
        {
            var result = new CatalogResultServices {
                Kind = "services", Scope = scope, ActiveTool = tools.activeTool?.toolID,
                Selection = selection?.Ticket, Locale = GameManager.instance.localizationManager?.activeLocaleId,
            };
            if (FindItIndex.Open() is { } index)
            {
                var settings = index.Settings;
                var order = TypeOf(index.Api.Assembly, "FindIt.Domain.IndexedPrefabList");
                result.FindIt = new() {
                    Ready = true, Count = index.Count, Categories = Count(index.Api, "CategorizedPrefabs"),
                    Category = Name(index.Api, "CurrentCategory"), SubCategory = Name(index.Api, "CurrentSubCategory"),
                    Sorting = Name(order, "Sorting"), Descending = Get<bool>(order, "SortingDescending"),
                    Strict = Get<bool>(settings, "StrictSearch"), Linguistic = Get<bool>(settings, "LinguisticSearch"),
                    HideRandom = Get<bool>(settings, "HideRandomAssets"), HideBrandsFromAny = Get<bool>(settings, "HideBrandsFromAny"),
                };
            }
            if (Translator() is { } i18n && ModApi.Read(i18n, "Instance") is { } instance &&
                ModApi.Read(i18n, "Setting") is { } language)
                result.Translator = new() {
                    Initialized = Get<bool>(instance, "GameLoaded"), Current = Count(i18n, "CurrentLocaleDictionary"),
                    Fallback = Count(i18n, "FallbackLocaleDictionary"), FallbackMods = Count(i18n, "ModsFallbackDictionary"),
                    Overwrite = Get<bool>(language, "Overwrite"), Restrict = Get<bool>(language, "Restrict"),
                    LoadLanguagePacks = Get<bool>(language, "LoadLanguagePacks"),
                };
            if (NativeActiveMods.Loaded("75724", "ExtraLib", "1.0.0.0", "a1281ffd69064077b2cb4e74e8a712c9")?.GetType("ExtraLib.EL") is { } el)
            {
                bool InWorld(string member) => ModApi.Read(el, member) is ComponentSystemBase system &&
                    ReferenceEquals(system.World, world);
                result.ExtraLib = new() {
                    PrefabService = InWorld("m_PrefabSystem") && ReferenceEquals(ModApi.Read(el, "m_PrefabSystem"),
                        world.GetExistingSystemManaged<PrefabSystem>()),
                    Toolbar = InWorld("m_ToolbarUISystem"), Notifications = InWorld("m_NotificationUISystem"),
                };
            }
            if (Importer() is { } manager)
            {
                var database = TypeOf(manager.Assembly, "ExtraAssetsImporter.Database.EAIDatabaseManager");
                var live = ModApi.Read(database, "eaiDatabase");
                result.Importer = new() {
                    Importing = Get<bool>(manager, "IsImporting"), Finished = Call(manager, "AreImportersFinished") is true,
                    PreImporters = Count(manager, "PreImporters"), Importers = Count(manager, "Importers"),
                    ComponentImporters = Count(manager, "ComponentImporters"), Database = live != null,
                    DatabaseVersion = Get<int>(live ?? database, "DatabaseVersion"),
                    Imported = live == null ? null : Count(live, "AssetsDatabase"),
                };
            }
            if (NativeActiveMods.Loaded("75804", "Skyve Mod", "1.4.1.0", "47b39603b556413899f19e7b58c79c2c")?.GetType("Skyve.Mod.CS2.SkyveMod") is { } skyve)
            {
                object?[] state = { false, false };
                Call(skyve, "CheckIfInstalled", state);
                result.Skyve = new() { Installed = state[0] is true, Current = state[1] is true };
            }
            if (NativeActiveMods.Loaded("74417", "UnifiedIconLibrary", "1.0.15.0", "3b25ca2a96b44945bfc56276c34ba0c4")?.GetType("UnifiedIconLibrary.Mod") is { } uil)
                result.UnifiedIcons = ModApi.Read(uil, "Instance") != null;
            if (IconLibrary() is { } icons)
            {
                result.AssetIconLibrary = world.GetExistingSystemManaged(TypeOf(icons, "AssetIconLibrary.IconReplacerSystem")) != null;
                var map = ReadyIcons(icons);
                if (ModApi.Read(TypeOf(icons, "AssetIconLibrary.Mod"), "Settings") is { } settings)
                    result.IconPack = new() {
                        Ready = map != null, Count = map?.Count, Style = Label(settings, "IconsStyle"),
                        Overwrite = Get<bool>(settings, "OverwriteIcons"),
                    };
            }
            return result;
        }

        private static CatalogResult Language(ModScope scope, string key)
        {
            var manager = GameManager.instance.localizationManager ?? throw new ModUnavailable("LOCALE_UNAVAILABLE");
            var translator = Translator();
            string? Text(string? value) => string.IsNullOrEmpty(value) ? null : value!.Length <= 768
                ? value : throw new ModUnavailable("TRANSLATION_TOO_LONG");
            string? Lookup(string dictionary) => translator != null &&
                Get<IDictionary<string, string>>(translator, dictionary).TryGetValue(key, out var text) ? Text(text) : null;
            string? active = manager.activeDictionary.TryGetValue(key, out var value) ? Text(value) : null;
            string? current = Lookup("CurrentLocaleDictionary");
            return new CatalogResultLanguage {
                Kind = "language", Scope = scope, Key = key, Locale = manager.activeLocaleId,
                Active = active, Current = current, Fallback = Lookup("FallbackLocaleDictionary"),
                Differs = current != null && active != current,
            };
        }

        private static CatalogResult Categories(ModScope scope, ModPage? page)
        {
            var index = FindItIndex.Open() ?? throw new ModUnavailable("FIND_IT_UNAVAILABLE");
            var rows = new List<CatalogResultCategoriesEntriesItem>();
            foreach (var (category, subCategory, list) in index.Groups())
                rows.Add(new() { Category = category, SubCategory = subCategory, Assets = Get<int>(list, "Count") });
            int revision = Revision(rows.Select(row => $"{row.Category}/{row.SubCategory}/{row.Assets}"));
            var window = new Window(page, revision, rows.Count);
            return new CatalogResultCategories {
                Kind = "categories", Scope = scope, Total = rows.Count, Revision = revision, Offset = window.Offset,
                Next = window.Next, Entries = rows.GetRange(window.Offset, window.End - window.Offset),
            };
        }

        private static CatalogResult Importers(ModScope scope, ModPage? page)
        {
            var api = Importer() ?? throw new ModUnavailable("IMPORTER_UNAVAILABLE");
            var rows = new List<CatalogResultImportersEntriesItem>();
            foreach (var phase in new[] { "Pre", "", "Component" })
                foreach (DictionaryEntry entry in Get<IDictionary>(api, phase + "Importers"))
                    rows.Add(new() {
                        Phase = phase == "" ? "Main" : phase, Importer = ((Type)entry.Key).Name,
                        Id = phase == "Component" ? null : Label(entry.Value, "ImporterId"),
                        Suffix = phase == "Component" ? null : Label(entry.Value, "AssetEndName"),
                    });
            int revision = Revision(rows.Select(row => $"{row.Phase}/{row.Importer}/{row.Id}/{row.Suffix}"));
            var window = new Window(page, revision, rows.Count);
            return new CatalogResultImporters {
                Kind = "importers", Scope = scope, Total = rows.Count, Revision = revision, Offset = window.Offset,
                Next = window.Next, Entries = rows.GetRange(window.Offset, window.End - window.Offset),
            };
        }

        private static CatalogResult Tags(ModScope scope, Asset asset, CatalogQueryTopicTags query)
        {
            var row = asset.Row ?? throw new ModUnavailable("ASSET_NOT_INDEXED");
            var tags = new List<CatalogResultTagsEntriesItem>();
            foreach (bool creator in new[] { true, false })
                if (ModApi.Read(row, creator ? "CreatorTags" : "Tags") is IEnumerable<string> list)
                    foreach (string tag in list)
                    {
                        if (string.IsNullOrEmpty(tag) || tag.Length > 256) throw new ModUnavailable("INVALID_INDEX_TAG");
                        tags.Add(new() { Creator = creator, Value = tag });
                    }
            int revision = Revision(tags.Select(tag => $"{tag.Creator}/{tag.Value}").Prepend(query.NativeId));
            var window = new Window(query.Page, revision, tags.Count);
            return new CatalogResultTags {
                Kind = "tags", Scope = scope, Ref = query.Ref, NativeId = query.NativeId, Total = tags.Count,
                Revision = revision, Offset = window.Offset, Next = window.Next,
                Entries = tags.GetRange(window.Offset, window.End - window.Offset),
            };
        }
    }
}
