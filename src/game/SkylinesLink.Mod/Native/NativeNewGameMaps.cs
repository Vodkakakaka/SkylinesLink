using System;
using System.Collections.Generic;
using System.Globalization;
using Game;
using Game.Assets;
using Game.Common;
using Game.Prefabs;
using Game.Prefabs.Modes;
using Game.SceneFlow;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeNewGameMaps
    {
        private readonly NativeMenuListVersion<MapInfo> versions = new NativeMenuListVersion<MapInfo>();

        private static List<MapInfo>? ReadList(GameManager manager) =>
            NativeMenuBindings.Find<List<MapInfo>>(manager, "maps")?.value;

        internal static MapInfo? Select(GameManager manager, Colossal.Hash128 metadataId, string dataAssetId)
        {
            var maps = ReadList(manager);
            if (maps == null) return null;
            MapInfo? selected = null;
            foreach (var map in maps)
            {
                if (map?.metaData == null || map.metaData.id.guid != metadataId) continue;
                var data = map.mapData;
                if (selected != null || data == null || !data.isValid || !data.id.guid.isValid ||
                    data.id.guid.ToString() != dataAssetId) return null;
                selected = map;
            }
            return selected;
        }

        internal static int ResolveStartingYear(int declaredYear, int localYear) =>
            declaredYear == -1 ? localYear : declaredYear;

        internal static EntityQuery LoadableThemes(World world) =>
            world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<ThemeData>(), ComponentType.Exclude<Locked>());

        internal NewGameMapCapture? Capture(UpdateSystem update, WorldContextSnapshot scope, NewGameMapListQuery query, out string failure)
        {
            var cursor = query.Cursor;
            if (cursor != null && (cursor.InstanceId != scope.InstanceId || cursor.Generation != scope.Generation.ToString(CultureInfo.InvariantCulture)))
            {
                failure = "SCOPE_CHANGED";
                return null;
            }
            failure = "SOURCE_UNAVAILABLE";
            var manager = NativeMenuBindings.ReadyManager(scope);
            if (manager == null) return null;
            var maps = ReadList(manager);
            if (maps == null) return null;
            string version = versions.Read(maps);
            bool includeOptions = NewGameMapReadBroker.IncludesOptions(query);
            failure = "LIST_CHANGED";
            if (cursor != null && (!cursor.ListVersion.StartsWith(version, StringComparison.Ordinal) ||
                (cursor.ListVersion.Length > version.Length) != includeOptions)) return null;

            int start = (int)(cursor?.Offset ?? 0);
            long until = start + NewGameMapReadBroker.WindowSize(query);
            int total = maps.Count;
            Optional<NewGameMapListResultPageOptions> options = default;
            if (includeOptions)
            {
                var page = new NewGameMapListResultPageOptions();
                if (update.World is { IsCreated: true } world && ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update))
                {
                    var observed = CaptureOptions(world, start, until, page);
                    total = Math.Max(total, observed.Count);
                    version += observed.Suffix;
                }
                else version += "-x-x";
                options = new Optional<NewGameMapListResultPageOptions>(page);
            }
            if (cursor != null && cursor.ListVersion != version) return null;
            var filters = NativeMenuBindings.Find<HashSet<int>>(manager, "availableMapFilters")?.value;
            string filter = filters == null ? "unknown" : filters.Count <= 1 ? "all" :
                NativeMenuBindings.Find<int>(manager, "selectedMapFilter")?.value switch
                {
                    < 0 => "all", 0 => "default", 1 => "custom", _ => "unknown"
                };

            int end = (int)Math.Min(maps.Count, until);
            var entries = new List<NewGameMapListResultPageEntriesItem>(Math.Max(0, end - start));
            int localYear = DateTime.Now.Year;
            for (int index = start; index < end; index++)
            {
                var map = maps[index];
                var metadata = map?.metaData;
                if (map == null || metadata == null || !metadata.id.guid.isValid) continue;
                var data = map.mapData;
                int startingYear = ResolveStartingYear(map.startingYear, localYear);
                bool? contentReady = null;
                try { contentReady = manager.ArePrerequisitesMet(map.contentPrerequisites); }
                catch (Exception) { /* Preserve the published map when content availability is unknown. */ }
                entries.Add(new NewGameMapListResultPageEntriesItem
                {
                    MetadataAssetId = metadata.id.guid.ToString(),
                    DataAssetId = data != null && data.isValid && data.id.guid.isValid ? data.id.guid.ToString() : null,
                    DisplayName = NativeMenuBindings.DisplayText(map.displayName),
                    DefaultThemeId = ExactId(map.theme),
                    StartingYear = startingYear is >= 1 and <= 9999 ? startingYear : null,
                    Locked = map.locked, ContentReady = contentReady
                });
            }
            string? mode = NativeMenuBindings.Find<string?>(manager, "gameMode")?.value;
            return new NewGameMapCapture(scope, new NewGameMapListResultPage
            {
                Kind = "page", Filter = filter, SelectedModeId = ExactId(mode), ListVersion = version,
                Offset = start, Entries = entries, Options = options
            }, until < total ? until : (long?)null);
        }

        private static (int Count, string Suffix) CaptureOptions(World world, int offset, long until, NewGameMapListResultPageOptions result)
        {
            int total = 0;
            string modeVersion = "x", themeVersion = "x";
            var prefabs = world.GetExistingSystemManaged<PrefabSystem>();
            if (prefabs == null) return (0, "-x-x");
            try
            {
                if (world.GetExistingSystemManaged<GameModeSystem>() != null)
                {
                    using var query = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<GameModeInfoData>());
                    var modes = ReadOptions<GameModeInfoPrefab>(prefabs, query, offset, until, mode => mode.m_ModeSetting?.prefab.name);
                    result.ModeIds = modes.Ids;
                    modeVersion = modes.Version;
                    total = modes.Count;
                }
            }
            catch (Exception) { /* An unavailable mode list leaves the other menu data usable. */ }
            try
            {
                using var query = LoadableThemes(world);
                var themes = ReadOptions<ThemePrefab>(prefabs, query, offset, until, theme => theme.name);
                result.ThemeIds = themes.Ids;
                themeVersion = themes.Version;
                total = Math.Max(total, themes.Count);
            }
            catch (Exception) { /* An unavailable theme list leaves the other menu data usable. */ }
            return (total, "-" + modeVersion + "-" + themeVersion);
        }

        private static (List<string> Ids, string Version, int Count) ReadOptions<T>(PrefabSystem prefabs, EntityQuery query,
            int offset, long until, Func<T, string?> identify) where T : PrefabBase
        {
            using var entities = query.ToEntityArray(Allocator.Temp);
            int end = (int)Math.Min(entities.Length, until);
            var ids = new List<string>(Math.Max(0, end - offset));
            // Hash the ordered membership of the native array already used by this request.
            // In particular, changes in enableable Locked state can change the theme list without a structural edit.
            ulong hash = 14695981039346656037UL;
            for (int index = 0; index < entities.Length; index++)
            {
                var entity = entities[index];
                ulong key = (ulong)(uint)entity.Index << 32 | (uint)entity.Version;
                hash = unchecked((hash ^ key) * 1099511628211UL);
                if (index >= offset && index < end && prefabs.TryGetPrefab<T>(entity, out var prefab) &&
                    ExactId(identify(prefab)) is { } id) ids.Add(id);
            }
            return (ids, hash.ToString("x16", CultureInfo.InvariantCulture), entities.Length);
        }

        private static string? ExactId(string? id) => NativeMenuBindings.DisplayText(id) == id ? id : null;
    }
}
