using Game.Assets;
using Game.City;
using Game.Common;
using Game.Prefabs;
using Game.Prefabs.Modes;
using Game.Simulation;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Simulation;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static partial class NativeCityLoad
    {
        private sealed class NewGameInputs
        {
            private readonly CityConfigurationSystem city;
            private readonly TimeSystem time;
            private readonly PrefabSystem? prefabs;
            private readonly NewGameConfiguration options;
            private readonly int startingYear;
            private readonly int previousYear;
            private readonly (string? CityName, bool Traffic, bool Disasters, bool UnlockAll, bool UnlimitedMoney, bool UnlockTiles) previous;
            private bool staged;

            private NewGameInputs(CityConfigurationSystem city, TimeSystem time, PrefabSystem? prefabs,
                NewGameConfiguration options, int startingYear)
            {
                this.city = city;
                this.time = time;
                this.prefabs = prefabs;
                this.options = options;
                this.startingYear = startingYear;
                previousYear = time.startingYear;
                previous = (city.overrideCityName, city.overrideLeftHandTraffic, city.overrideNaturalDisasters, city.overrideUnlockAll,
                    city.overrideUnlimitedMoney, city.overrideUnlockMapTiles);
            }

            internal static NewGameInputs Prepare(World world, CityConfigurationSystem city, GameModeSystem modes,
                MapInfo map, NewGameConfiguration options)
            {
                var time = world.GetExistingSystemManaged<TimeSystem>();
                if (time == null) throw new OperationRejectedException("LOAD_PREPARATION_UNAVAILABLE");
                if (modes.GetModeSetting(options.ModeId) == null) throw new OperationRejectedException("NEW_GAME_MODE_UNAVAILABLE");
                PrefabSystem? prefabs = null;
                if (options.ThemeId is { } theme)
                {
                    prefabs = world.GetExistingSystemManaged<PrefabSystem>();
                    if (prefabs == null || !HasLoadableTheme(world, prefabs, theme))
                        throw new OperationRejectedException("NEW_GAME_THEME_UNAVAILABLE");
                }
                int year = NativeNewGameMaps.ResolveStartingYear(map.startingYear, System.DateTime.Now.Year);
                if (year < 1 || year > 9999) throw new OperationRejectedException("NEW_GAME_STARTING_YEAR_INVALID");
                return new NewGameInputs(city, time, prefabs, options, year);
            }

            private static bool HasLoadableTheme(World world, PrefabSystem prefabs, string name)
            {
                // Match the theme candidates used by CityConfigurationSystem.PostDeserialize.
                using var query = NativeNewGameMaps.LoadableThemes(world);
                using var candidates = query.ToEntityArray(Allocator.Temp);
                foreach (var entity in candidates)
                    if (prefabs.TryGetPrefab<ThemePrefab>(entity, out var theme) && theme.name == name) return true;
                return false;
            }

            internal void Stage()
            {
                staged = true;
                city.overrideCityName = options.CityName;
                city.overrideThemeName = options.ThemeId;
                city.overrideLeftHandTraffic = options.LeftHandTraffic;
                city.overrideNaturalDisasters = options.NaturalDisasters;
                city.overrideUnlockAll = false;
                city.overrideUnlimitedMoney = false;
                city.overrideUnlockMapTiles = false;
                time.startingYear = startingYear;
                city.overrideLoadedOptions = true;
            }

            internal bool MatchesCity(World world, GameModeSystem modes)
            {
                if (city.overrideLoadedOptions || modes.overrideMode != null || modes.currentModeName != options.ModeId ||
                    city.leftHandTraffic != options.LeftHandTraffic || city.naturalDisasters != options.NaturalDisasters ||
                    city.unlockAll || city.unlimitedMoney || city.unlockMapTiles ||
                    options.CityName != null && city.cityName != options.CityName) return false;
                if (options.ThemeId != null && (city.defaultTheme == Entity.Null ||
                    !prefabs!.TryGetPrefab<ThemePrefab>(city.defaultTheme, out var theme) || theme.name != options.ThemeId)) return false;

                var entities = world.EntityManager;
                using var clock = entities.CreateEntityQuery(ComponentType.ReadOnly<TimeData>());
                return clock.TryGetSingletonEntity<TimeData>(out var entity) &&
                    entities.GetComponentData<TimeData>(entity).m_StartingYear == startingYear;
            }

            internal void Release()
            {
                if (!staged) return;
                if (city.overrideCityName == options.CityName) city.overrideCityName = previous.CityName;
                if (city.overrideThemeName == options.ThemeId) city.overrideThemeName = null;
                if (city.overrideLeftHandTraffic == options.LeftHandTraffic) city.overrideLeftHandTraffic = previous.Traffic;
                if (city.overrideNaturalDisasters == options.NaturalDisasters) city.overrideNaturalDisasters = previous.Disasters;
                if (!city.overrideUnlockAll) city.overrideUnlockAll = previous.UnlockAll;
                if (!city.overrideUnlimitedMoney) city.overrideUnlimitedMoney = previous.UnlimitedMoney;
                if (!city.overrideUnlockMapTiles) city.overrideUnlockMapTiles = previous.UnlockTiles;
                if (time.startingYear == startingYear) time.startingYear = previousYear;
                if (city.overrideLoadedOptions) city.overrideLoadedOptions = false;
            }
        }
    }
}
