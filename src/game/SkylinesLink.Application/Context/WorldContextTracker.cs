using System;
using SkylinesLink.Application.Operations;

namespace SkylinesLink.Application.Context
{
    public sealed class WorldContextSnapshot
    {
        public WorldContextSnapshot(string instanceId, long generation, string state, string? cityId)
            : this(instanceId, generation, state, cityId, null) { }

        internal WorldContextSnapshot(string instanceId, long generation, string state, string? cityId,
            string? sourceSaveAssetId, bool requiresLoadBoundary = false, LocalSaveVersion? sourceSaveVersion = null,
            string? sourceSaveProviderId = null)
        {
            InstanceId = instanceId;
            Generation = generation;
            State = state;
            CityId = cityId;
            SourceSaveAssetId = sourceSaveAssetId;
            SourceSaveProviderId = sourceSaveAssetId == null ? null : sourceSaveProviderId;
            SourceSaveVersion = sourceSaveVersion;
            RequiresLoadBoundary = requiresLoadBoundary;
        }

        public string InstanceId { get; }
        public long Generation { get; }
        public string State { get; }
        public string? CityId { get; }
        /// <summary>Live loader source identity. Journal contexts retain their existing identity fields.</summary>
        public string? SourceSaveAssetId { get; }
        public string? SourceSaveProviderId { get; }
        internal bool IsLocalSaveSource => SourceSaveProviderId == "local";
        public LocalSaveVersion? SourceSaveVersion { get; }
        public bool RequiresLoadBoundary { get; }

        // City identity may become known without replacing the loaded scope.
        internal bool SameScope(WorldContextSnapshot other) =>
            InstanceId == other.InstanceId && Generation == other.Generation && State == other.State;
    }

    /// <summary>普通值上下文。原生适配必须显式报告加载边界，不能用 World 指针推断代次。</summary>
    public sealed class WorldContextTracker
    {
        private readonly object sync = new object();
        private WorldContextSnapshot current;
        private bool stopped;

        public WorldContextTracker(string instanceId)
        {
            if (string.IsNullOrWhiteSpace(instanceId) || instanceId.Length > 128) throw new ArgumentException("Instance identity is required.", nameof(instanceId));
            current = new WorldContextSnapshot(instanceId, 0, "menu", null);
        }

        public WorldContextSnapshot Read() { lock (sync) return current; }
        public bool IsStopped { get { lock (sync) return stopped; } }

        public long EnterLoading()
        {
            lock (sync)
            {
                RequireRunning();
                current = new WorldContextSnapshot(current.InstanceId, checked(current.Generation + 1), "loading", null);
                return current.Generation;
            }
        }

        // A late attachment may observe Ready without witnessing the original load.
        // After an identity conflict only a real loading boundary can reopen it.
        public bool ObserveAttachedReady(long expectedGeneration, string? sourceSaveAssetId = null, string? cityId = null,
            string? sourceSaveProviderId = null)
        {
            ValidateCityIdentity(cityId);
            lock (sync)
            {
                if (stopped || current.RequiresLoadBoundary || current.Generation != expectedGeneration ||
                    (current.State != "menu" && current.State != "unavailable")) return false;
                current = new WorldContextSnapshot(current.InstanceId, checked(current.Generation + 1), "ready", cityId, sourceSaveAssetId,
                    sourceSaveProviderId: sourceSaveProviderId);
                return true;
            }
        }

        public bool ObserveReady(long expectedGeneration, string? cityId = null, string? sourceSaveAssetId = null,
            string? sourceSaveProviderId = null)
        {
            ValidateCityIdentity(cityId);
            lock (sync)
            {
                if (stopped || current.Generation != expectedGeneration || current.State != "loading") return false;
                current = new WorldContextSnapshot(current.InstanceId, current.Generation, "ready", cityId, sourceSaveAssetId,
                    sourceSaveProviderId: sourceSaveProviderId);
                return true;
            }
        }

        // The native Load adapter may have stronger source evidence than the
        // general ready observer after the game's load releases metadata.
        public WorldContextSnapshot? ObserveLoadedSave(WorldContextSnapshot source, long readyGeneration,
            string assetId, string? providerId, string? cityId)
        {
            ValidateCityIdentity(cityId);
            lock (sync)
            {
                if (stopped || current.State != "ready" || current.InstanceId != source.InstanceId ||
                    current.Generation != readyGeneration || readyGeneration <= source.Generation ||
                    current.SourceSaveAssetId != null && current.SourceSaveAssetId != assetId ||
                    providerId != null && current.SourceSaveProviderId != null && current.SourceSaveProviderId != providerId ||
                    cityId != null && current.CityId != null && current.CityId != cityId) return null;

                providerId ??= current.SourceSaveProviderId;
                cityId ??= current.CityId;
                if (current.SourceSaveAssetId != assetId || current.SourceSaveProviderId != providerId || current.CityId != cityId)
                    current = new WorldContextSnapshot(current.InstanceId, readyGeneration, "ready", cityId, assetId,
                        sourceSaveVersion: current.SourceSaveVersion, sourceSaveProviderId: providerId);
                return current;
            }
        }

        // Trusted native observation may enrich the same loaded scope after a first save.
        // A conflicting identity needs a real loading boundary, never silent reassignment.
        public bool ObserveCityIdentity(long expectedGeneration, string cityId)
        {
            if (cityId == null) throw new ArgumentNullException(nameof(cityId));
            ValidateCityIdentity(cityId);
            lock (sync)
            {
                if (stopped || current.Generation != expectedGeneration || current.State != "ready") return false;
                if (current.CityId == cityId) return true;
                if (current.CityId != null)
                {
                    current = new WorldContextSnapshot(current.InstanceId, checked(current.Generation + 1),
                        "unavailable", null, null, requiresLoadBoundary: true);
                    return false;
                }
                current = new WorldContextSnapshot(current.InstanceId, current.Generation, current.State, cityId,
                    current.SourceSaveAssetId, sourceSaveVersion: current.SourceSaveVersion, sourceSaveProviderId: current.SourceSaveProviderId);
                return true;
            }
        }

        internal void ObserveLocalSaveVersion(WorldContextSnapshot loaded, LocalSaveVersion version)
        {
            lock (sync)
            {
                if (stopped || current.State != "ready" || !loaded.SameScope(current) ||
                    !current.IsLocalSaveSource || current.SourceSaveAssetId != version.MetadataAssetId || current.SourceSaveVersion != null) return;
                current = new WorldContextSnapshot(current.InstanceId, current.Generation, current.State, current.CityId,
                    current.SourceSaveAssetId, sourceSaveVersion: version, sourceSaveProviderId: current.SourceSaveProviderId);
            }
        }

        private static void ValidateCityIdentity(string? cityId)
        {
            if (cityId != null && (string.IsNullOrWhiteSpace(cityId) || cityId.Length > 128))
                throw new ArgumentException("A known city identity must be nonempty and bounded.", nameof(cityId));
        }

        public void EnterMenu()
        {
            lock (sync)
            {
                RequireRunning();
                current = new WorldContextSnapshot(current.InstanceId, checked(current.Generation + 1), "menu", null, null, current.RequiresLoadBoundary);
            }
        }

        public void MarkUnavailable()
        {
            lock (sync)
            {
                if (stopped) return;
                current = new WorldContextSnapshot(current.InstanceId, checked(current.Generation + 1), "unavailable", null, null, current.RequiresLoadBoundary);
            }
        }

        // A service lifetime cannot be revived by a late native observation.
        // Temporary loading/unavailability uses the ordinary transitions above.
        public void Stop()
        {
            lock (sync)
            {
                if (stopped) return;
                stopped = true;
                current = new WorldContextSnapshot(current.InstanceId, checked(current.Generation + 1), "unavailable", null);
            }
        }

        private void RequireRunning()
        {
            if (stopped) throw new InvalidOperationException("The world context lifetime has stopped.");
        }

        public bool AllowsWorld(string instanceId, long generation)
        {
            lock (sync) return MatchesWorld(instanceId, generation);
        }

        // Invalidation and the synchronous native entry share one boundary.
        internal bool CommitInScope(WorldContextSnapshot expected, Action invoke)
        {
            lock (sync)
            {
                if (stopped || !expected.SameScope(current)) return false;
                invoke();
                return true;
            }
        }

        private bool MatchesWorld(string instanceId, long generation) =>
            current.State == "ready" && current.InstanceId == instanceId && current.Generation == generation;
    }
}
