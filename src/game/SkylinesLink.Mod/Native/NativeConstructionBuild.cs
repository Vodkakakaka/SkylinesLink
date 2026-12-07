using System.Reflection;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    // Reviewed SDK identities for the independent native construction stages.
    // Each consumer still verifies its fields, signatures, queries and patches.
    // Module identity is neither file integrity nor game/runtime qualification.
    internal static class NativeConstructionBuild
    {
        private static readonly Module game = typeof(global::Game.GameSystemBase).Module;
        private static readonly Module entities = typeof(World).Module;
        private static readonly Module collections = typeof(Unity.Collections.NativeList<int>).Module;
        private static readonly Module colossalCollections = typeof(Colossal.Collections.CollectionUtils).Module;
        private static readonly Module mathematics = typeof(Colossal.Mathematics.MathUtils).Module;
        private static readonly bool reviewed = Matches(
            "e15551e93dea48558dde1da3cea7d7ef", "3d6b23aeb28144a6a5f4cbd5fd3d75e6",
            "f4ddbc30cb47406191074a184ca0481e", "0e5688e687474130b7127b3c25780e8b", "26c1af9d8d9740058d0326fb5ad00f64")
            || Matches(
            "46198354d4f94d23bf327e3c085d8b92", "bfb47e8c9b6e4acf8c6dc80a7bff1c41",
            "4951ab8144ac480a9dbcbef7fda2a8c4", "1817618d5b2d40eb99041021cd3b6e28", "47506b756d9c4ea7a027823f03022cb2");
        private static readonly bool parkAdventures = Matches(
            NativeGameBuild.ParkAdventures.ToString("N"), "448ca7c52c89423097335ec411e01f75",
            "3d53097a63224d8facf3df3270f29e6e", "12137c2681c546c7b64bba0413e55577", "307c3f89eb554b96bb47e1e68fd5d850");

        // Each call site admits only the native stage reviewed for this SDK.
        internal static bool RequiresObjectSpawnableFilter => parkAdventures;
        internal static bool ObjectDefinitions => reviewed || parkAdventures;
        internal static bool FixedUpgradeDefinitions => parkAdventures;
        internal static bool RoadDefinitions => parkAdventures;
        internal static bool NetCost => reviewed || parkAdventures;
        internal static bool ToolPayment => reviewed || parkAdventures;
        internal static bool NetApply => reviewed || parkAdventures;
        internal static bool DirectObjectApply => parkAdventures;
        internal static bool DirectObjectGeneration => parkAdventures;
        internal static bool AttachedAreaGeneration => reviewed || parkAdventures;
        internal static bool AttachedAreaHeights => parkAdventures;
        internal static bool ZoneApply => reviewed || parkAdventures;
#if SKYLINESLINK_INTEGRATION_PROBE
        internal static bool RouteOutputPlayback => parkAdventures;
#endif

        internal static bool Game(Module module) => reviewed && ReferenceEquals(module, game);
        internal static bool Entities(Module module) => reviewed && ReferenceEquals(module, entities);
        internal static bool Collections(Module module) => reviewed && ReferenceEquals(module, collections);
        internal static bool ColossalCollections(Module module) => reviewed && ReferenceEquals(module, colossalCollections);
        internal static bool Mathematics(Module module) => reviewed && ReferenceEquals(module, mathematics);

        private static bool Matches(string gameId, string entitiesId, string collectionsId,
            string colossalCollectionsId, string mathematicsId) =>
            game.ModuleVersionId.ToString("N") == gameId && entities.ModuleVersionId.ToString("N") == entitiesId
            && collections.ModuleVersionId.ToString("N") == collectionsId
            && colossalCollections.ModuleVersionId.ToString("N") == colossalCollectionsId
            && mathematics.ModuleVersionId.ToString("N") == mathematicsId;
    }
}
