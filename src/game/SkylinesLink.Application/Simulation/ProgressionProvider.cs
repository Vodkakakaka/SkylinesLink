using Newtonsoft.Json.Linq;

namespace SkylinesLink.Application.Simulation
{
    public readonly struct ProgressionProvider
    {
        public ProgressionProvider(string assetGuid, string assemblyVersion, bool reviewedBuild)
        { AssetGuid = assetGuid; AssemblyVersion = assemblyVersion; ReviewedBuild = reviewedBuild; Reason = null; }

        private ProgressionProvider(string reason)
        { AssetGuid = null; AssemblyVersion = null; ReviewedBuild = false; Reason = reason; }

        public string? AssetGuid { get; }
        public string? AssemblyVersion { get; }
        public bool ReviewedBuild { get; }
        public string? Reason { get; }

        public static ProgressionProvider Unavailable(string reason) => new ProgressionProvider(reason);

        internal JObject ToResult() => AssetGuid != null
            ? new JObject { ["kind"] = "loaded", ["assetGuid"] = AssetGuid,
                ["assemblyVersion"] = AssemblyVersion, ["reviewedBuild"] = ReviewedBuild }
            : Reason != null ? new JObject { ["kind"] = "unavailable", ["reason"] = Reason }
                : new JObject { ["kind"] = "notLoaded" };
    }

    public readonly struct TileExpansionSettings
    {
        public TileExpansionSettings(string configuredUnlockMode, bool noStartingTiles, bool relockAllTiles, double? upkeepMultiplier)
        {
            ConfiguredUnlockMode = configuredUnlockMode; NoStartingTiles = noStartingTiles;
            RelockAllTiles = relockAllTiles; UpkeepMultiplier = upkeepMultiplier;
        }

        public string ConfiguredUnlockMode { get; }
        public bool NoStartingTiles { get; }
        public bool RelockAllTiles { get; }
        public double? UpkeepMultiplier { get; }
    }
}
