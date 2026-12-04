using System;
using System.Globalization;
using Colossal.IO.AssetDatabase;
using Game;
using Game.Assets;
using Game.City;
using Game.SceneFlow;
using Game.UI;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeContinueGame
    {
        internal static ContinueGameResultV6? Capture(UpdateSystem update, WorldContextSnapshot scope)
        {
            var manager = NativeMenuBindings.ReadyManager(scope);
            if (manager == null) return null;
            string generation = scope.Generation.ToString(CultureInfo.InvariantCulture);
            if (scope.State == "menu") return CaptureMenu(manager, scope.InstanceId, generation);

            if (update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update)) return null;
            double? selectedSpeed = null;
            try { selectedSpeed = NativeSimulationSpeed.ObserveSelectedSpeed(world); }
            catch (Exception) { /* The city identity remains usable without a speed sample. */ }
            return new ContinueGameResultV6RunningGame
            {
                Kind = "runningGame",
                Scope = new ContinueGameResultV6RunningGameScope { InstanceId = scope.InstanceId, Generation = generation, GameState = "ready" },
                CityId = scope.CityId,
                CityName = NativeMenuBindings.DisplayText(world.GetExistingSystemManaged<CityConfigurationSystem>()?.cityName),
                MapName = NativeMenuBindings.DisplayText(world.GetExistingSystemManaged<MapMetadataSystem>()?.mapName),
                SourceSaveAssetId = scope.SourceSaveAssetId,
                SourceSaveProviderId = scope.SourceSaveProviderId,
                SelectedSimulationSpeed = selectedSpeed
            };
        }

        private static ContinueGameResultV6 CaptureMenu(GameManager manager, string instanceId, string generation)
        {
            var metadata = manager.settings.userState.lastSaveGameMetadata;
            var info = metadata != null && metadata.id.guid.isValid ? NativeSaveSource.ObserveInfo(metadata) : null;
            if (metadata == null || info == null)
            {
                if (metadata != null && metadata.id.guid.isValid && metadata.state != LoadState.Full &&
                    metadata.database?.dataSource?.isRemoteStorageSource == true)
                    return new ContinueGameResultV6Unavailable { Kind = "unavailable", Reason = "SOURCE_UNAVAILABLE" };
                return new ContinueGameResultV6None
                {
                    Kind = "none",
                    Scope = new ContinueGameResultV6NoneScope { InstanceId = instanceId, Generation = generation, GameState = "menu" },
                    Reason = metadata == null ? "NO_LAST_SAVE" : "LAST_SAVE_INVALID"
                };
            }

            var source = metadata.database?.dataSource;
            string storage = source?.isRemoteStorageSource == true ? "cloud" :
                source is FileSystemDataSource && ReferenceEquals(metadata.database, AssetDatabase.user) ? "local" : "unknown";

            var nativeDate = info.simulationDate;
            // The stock menu stores DayOfYear - 1 in the SDK member named month.
            var simulationDate = nativeDate.year is >= 1 and <= 9999 && nativeDate.month >= 0 &&
                nativeDate.month < (DateTime.IsLeapYear(nativeDate.year) ? 366 : 365) &&
                nativeDate.hour is >= 0 and <= 23 && nativeDate.minute is >= 0 and <= 59
                ? new ContinueGameResultV6SavedGameSaveSimulationDate { Year = nativeDate.year, DayOfYear = nativeDate.month + 1,
                    Hour = nativeDate.hour, Minute = nativeDate.minute }
                : null;
            bool? contentReady = null;
            try { contentReady = manager.ArePrerequisitesMet(info.contentPrerequisites); }
            catch (Exception) { /* The candidate is still identified when the content check is unavailable. */ }
            string? candidateVersion = null;
            string versionUnavailableReason = info.isReadonly ? "LAST_SAVE_READ_ONLY" : "LAST_SAVE_INVALID";
            if (!info.isReadonly)
            {
                try
                {
                    if (NativeSaveSource.CanContinue(metadata, info))
                    {
                        versionUnavailableReason = "CANDIDATE_VERSION_UNAVAILABLE";
                        candidateVersion = NativeSaveSource.CandidateVersion(metadata, info, out _, requireDisplayedVersion: true);
                    }
                }
                catch (Exception) { /* Saved facts remain available when candidate validation fails. */ }
            }
            return new ContinueGameResultV6SavedGame
            {
                Kind = "savedGame",
                Scope = new ContinueGameResultV6SavedGameScope { InstanceId = instanceId, Generation = generation, GameState = "menu" },
                Save = new ContinueGameResultV6SavedGameSave
                {
                    MetadataAssetId = metadata.id.guid.ToString(),
                    CityId = NativePlaythroughIdentity.FromSession(info.sessionGuid),
                    DisplayName = NativeMenuBindings.DisplayText(info.displayName),
                    CityName = NativeMenuBindings.DisplayText(info.cityName),
                    MapName = NativeMenuBindings.DisplayText(info.mapName),
                    GameMode = NativeMenuBindings.DisplayText(info.gameMode),
                    AutoSave = info.autoSave,
                    ReadOnly = info.isReadonly,
                    Storage = storage,
                    CloudStorage = NativeSaveSource.CloudStorage(metadata),
                    LastModified = NativeMenuBindings.FormatSaveModifiedTime(info.lastModified),
                    Population = info.population < 0 ? null : info.population,
                    Treasury = info.money,
                    SimulationDate = simulationDate,
                    ContentReady = contentReady,
                    CandidateVersion = candidateVersion,
                    VersionUnavailableReason = candidateVersion == null ? versionUnavailableReason : null
                }
            };
        }
    }
}
