using System;
using System.Diagnostics;
using System.Reflection;
using Game.Modding;
using SkylinesLink.Application.Modules;
using SkylinesLink.Application.Simulation;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeProgressionProviders
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly Guid ReviewedTiles = new Guid("978d0eef10024557911a296c4b2cb0e0");
        private static readonly Guid ReviewedFixer = new Guid("5dc768efbd3b480ba42bac56699b8bdb");
        private static readonly Guid EarlierFixer = new Guid("550ef98f46dd44c99660b5f854c02776");
        private static readonly (string Property, string Mode)[] TileModes = {
            ("UnlockNone", "noExtraUnlocks"), ("UnlockAll", "unlockAll"),
            ("ExtraTilesAtStart", "extraPermitsAtStart"), ("ExtraTilesAtEnd", "extraPermitsAtFinalMilestone"),
            ("AssignToMilestones", "spreadPermitRewards")
        };

        internal static (ProgressionProvider Tiles, TileExpansionSettings? Settings, ComponentType? CustomMilestone,
            ProgressionProvider Fixer, bool? Monitoring) Capture(ModManager? manager, World world)
        {
            var (tiles, fixer) = FindLoaded(manager);
            var tileProvider = Describe(tiles, ReviewedTiles);
            var fixerProvider = Describe(fixer, ReviewedFixer, EarlierFixer);
            TileExpansionSettings? settings = null;
            ComponentType? customMilestone = null;
            bool? monitoring = null;
            if (tileProvider.ReviewedBuild && tiles.Instance is { } mod)
            {
                try
                {
                    var type = mod.GetType().Assembly.GetType("FiveTwentyNineTiles.FiveTwentyNineSystem+CustomMilestone");
                    if (type != null) customMilestone = ComponentType.ReadOnly(type);
                }
                catch (Exception) { /* The load-time grant remains unverified. */ }
                try { settings = ReadTileSettings(mod); }
                catch (Exception) { /* Preserve independent loader and world facts. */ }
            }
            if (fixerProvider.ReviewedBuild && fixer.Instance is { } fixerMod)
            {
                try
                {
                    var type = fixerMod.GetType().Assembly.GetType("AchievementFixer.AchievementFixerSystem");
                    if (type != null) monitoring = world.GetExistingSystemManaged(type)?.Enabled;
                }
                catch (Exception) { /* Keep independent loader and platform facts. */ }
            }
            return (tileProvider, settings, customMilestone, fixerProvider, monitoring);
        }

        private static (Candidate Tiles, Candidate Fixer) FindLoaded(ModManager? manager)
        {
            if (manager == null || !manager.isInitialized) return Unavailable("REGISTRY_UNAVAILABLE");
            var tiles = default(Candidate);
            var fixer = default(Candidate);
            var timer = Stopwatch.StartNew();
            int visited = 0;
            try
            {
                foreach (var info in manager)
                {
                    if (++visited >= ModuleRegistryCapture.MaxVisited || timer.Elapsed.TotalMilliseconds >= ModuleRegistryCapture.SliceMilliseconds)
                        return Unavailable("REGISTRY_BUDGET");
                    if (info == null || info.state != ModManager.ModInfo.State.Loaded) continue;
                    foreach (var instance in info.instances)
                    {
                        if (timer.Elapsed.TotalMilliseconds >= ModuleRegistryCapture.SliceMilliseconds)
                            return Unavailable("REGISTRY_BUDGET");
                        switch (instance?.GetType().FullName)
                        {
                            case "FiveTwentyNineTiles.Mod": tiles = tiles.Add(info, instance!); break;
                            case "AchievementFixer.Mod": fixer = fixer.Add(info, instance!); break;
                        }
                    }
                }
            }
            catch (Exception) { return Unavailable("REGISTRY_UNAVAILABLE"); }
            return (tiles, fixer);

            static (Candidate, Candidate) Unavailable(string reason) =>
                (new Candidate(null, null, reason), new Candidate(null, null, reason));
        }

        private static ProgressionProvider Describe(Candidate candidate, Guid reviewed, Guid? previous = null)
        {
            if (candidate.Reason != null) return ProgressionProvider.Unavailable(candidate.Reason);
            if (candidate.Instance == null) return default;
            try
            {
                var assembly = candidate.Instance.GetType().Assembly;
                var asset = candidate.Info?.asset;
                string? version = assembly.GetName().Version?.ToString();
                string? id = asset?.id.guid.ToString();
                if (asset == null || !asset.isMod || !ReferenceEquals(asset.assembly, assembly) ||
                    !Guid.TryParseExact(id, "N", out var guid) || guid == Guid.Empty || version == null || version.Length > 32)
                    return ProgressionProvider.Unavailable("IDENTITY_UNAVAILABLE");
                var module = assembly.ManifestModule.ModuleVersionId;
                return new ProgressionProvider(guid.ToString("N"), version, module == reviewed || module == previous);
            }
            catch (Exception) { return ProgressionProvider.Unavailable("IDENTITY_UNAVAILABLE"); }
        }

        private static TileExpansionSettings? ReadTileSettings(IMod mod)
        {
            // The reviewed getters read the mod's registered configuration. Its load-time settings
            // do not establish the current city's effective permits, rewards or tile ownership.
            var settings = mod.GetType().GetProperty("ActiveSettings", PrivateInstance)?.GetValue(mod);
            if (settings == null) return null;
            var type = settings.GetType();
            string? mode = null;
            foreach (var item in TileModes)
            {
                if (type.GetProperty(item.Property)?.GetValue(settings) is not bool enabled) return null;
                if (!enabled) continue;
                if (mode != null) return null;
                mode = item.Mode;
            }
            if (mode == null || type.GetProperty("NoStartingTiles")?.GetValue(settings) is not bool noStartingTiles ||
                type.GetProperty("RelockAllTiles")?.GetValue(settings) is not bool relockAllTiles) return null;
            double? multiplier = type.GetProperty("UpkeepMultiplier")?.GetValue(settings) is float ratio && ratio >= 0 && ratio <= 2
                ? ratio : (double?)null;
            return new TileExpansionSettings(mode, noStartingTiles, relockAllTiles, multiplier);
        }

        private readonly struct Candidate
        {
            internal Candidate(ModManager.ModInfo? info, IMod? instance, string? reason)
            { Info = info; Instance = instance; Reason = reason; }
            internal ModManager.ModInfo? Info { get; }
            internal IMod? Instance { get; }
            internal string? Reason { get; }
            internal Candidate Add(ModManager.ModInfo info, IMod instance) => Info == null && Reason == null
                ? new Candidate(info, instance, null)
                : new Candidate(null, null, "AMBIGUOUS_PROVIDER");
        }
    }
}
