using System;
using Colossal.Core;
using Colossal.IO.AssetDatabase;
using Colossal.Serialization.Entities;
using Game;
using Game.Assets;
using Game.SceneFlow;
using Game.Serialization;
using SkylinesLink.Application.Context;
using SkylinesLink.Shared.Tasks;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    /// <summary>观察 OnLoad 交入的原生 World 及当前加载证据。</summary>
    public sealed class NativeWorldContextObserver : IDisposable
    {
        private readonly object sync = new object();
        private readonly UpdateSystem updateSystem;
        private readonly WorldContextTracker context;
        private readonly Action<string>? report;
        private readonly Action<WorldContextSnapshot>? observeReady;
        private GameManager? manager;
        private World? world;
        private LoadGameSystem? loader;
        private bool started, stopRequested, preloadHeld;
        private string? lastIssue;

        public NativeWorldContextObserver(UpdateSystem updateSystem, WorldContextTracker context, Action<string>? report = null,
            Action<WorldContextSnapshot>? observeReady = null)
        {
            this.updateSystem = updateSystem ?? throw new ArgumentNullException(nameof(updateSystem));
            this.context = context ?? throw new ArgumentNullException(nameof(context));
            this.report = report;
            this.observeReady = observeReady;
        }

        public void Start()
        {
            RequireMainThread();
            lock (sync)
            {
                if (stopRequested) throw new InvalidOperationException("The world observer has stopped.");
                if (context.IsStopped) throw new InvalidOperationException("The world context lifetime has stopped.");
                if (started) return;
                try
                {
                    SetUnavailable();
                    manager = GameManager.instance;
                    world = updateSystem.World;
                    if (manager == null || world == null || !world.IsCreated)
                        throw new InvalidOperationException("The native world source is unavailable.");
                    loader = world.GetExistingSystemManaged<LoadGameSystem>();
                    if (!HasCurrentSource()) throw new InvalidOperationException("The native world source does not match.");

                    // Set ownership before attempting registration: failed registration
                    // can leave a callback installed and still needs owned cleanup.
                    preloadHeld = true;
                    manager.onGamePreload += OnPreload;
                    started = true;
                    Advance();
                }
                catch (Exception failure)
                {
                    started = false;
                    stopRequested = true;
                    ReportIssue("WORLD_OBSERVER_START_FAILED");
                    try { ReleaseOwnedResources(); }
                    catch (Exception releaseFailure) { throw new AggregateException(failure, releaseFailure); }
                    throw;
                }
            }
        }

        private void OnPreload(Purpose purpose, GameMode mode)
        {
            // This event precedes replacement of loader.context. It only
            // invalidates the old scope; neither its arguments nor that old
            // context prove which world will become ready.
            lock (sync)
            {
                if (!started || stopRequested || context.IsStopped) return;
                try { context.EnterLoading(); }
                catch (Exception)
                {
                    TrySetUnavailable();
                    ReportIssue("WORLD_OBSERVER_INVALIDATION_FAILED");
                }
            }
        }

        internal void Advance()
        {
            lock (sync)
            {
                if (!started || stopRequested || context.IsStopped) return;
                try
                {
                    RequireMainThread();
                    if (!HasCurrentSource())
                    {
                        SetUnavailable();
                        ReportIssue("WORLD_OBSERVER_SOURCE_UNAVAILABLE");
                        return;
                    }
                    var source = manager!;
                    if (source.isGameLoading && (source.state == GameManager.State.Booting || source.shouldUpdateManager))
                    {
                        if (context.Read().State != "loading") context.EnterLoading();
                    }
                    else if (NativeMenuBindings.IsWorldReady(source))
                    {
                        if (source.gameMode == GameMode.MainMenu)
                        {
                            if (context.Read().State != "menu") context.EnterMenu();
                        }
                        else if (source.gameMode == GameMode.Game) ObserveReady();
                        else SetUnavailable();
                    }
                    else SetUnavailable();
                    lastIssue = null;
                }
                catch (Exception)
                {
                    TrySetUnavailable();
                    ReportIssue("WORLD_OBSERVER_OBSERVATION_FAILED");
                }
            }
        }

        private bool HasCurrentSource() => manager != null && world != null && loader != null && world.IsCreated &&
            ReferenceEquals(manager, GameManager.instance) && ReferenceEquals(updateSystem.World, world) &&
            ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), updateSystem) &&
            ReferenceEquals(loader.World, world) && ReferenceEquals(world.GetExistingSystemManaged<LoadGameSystem>(), loader);

        private void ObserveReady()
        {
            var observed = context.Read();
            if (observed.State == "ready" || observed.RequiresLoadBoundary) return;
            string? cityId = null, sourceSaveAssetId = null, sourceSaveProviderId = null;
            try { (cityId, sourceSaveAssetId, sourceSaveProviderId) = ReadLoadIdentity(loader!.context, loader.dataDescriptor); }
            catch (Exception) { ReportIssue("LOAD_IDENTITY_UNAVAILABLE"); }
            // A late attachment can establish the current scope without having
            // witnessed its historical load. This is not an AI Load receipt.
            bool ready = observed.State == "loading"
                ? context.ObserveReady(observed.Generation, cityId, sourceSaveAssetId, sourceSaveProviderId)
                : context.ObserveAttachedReady(observed.Generation, sourceSaveAssetId, cityId, sourceSaveProviderId);
            if (!ready) return;
            // A failed optional source listener cannot undo authoritative Ready
            // or disable unrelated observations. It receives each new scope once.
            try { observeReady?.Invoke(context.Read()); }
            catch { ReportIssue("WORLD_READY_LISTENER_UNAVAILABLE"); }
        }

        private static (string? CityId, string? SaveAssetId, string? ProviderId) ReadLoadIdentity(
            Colossal.Serialization.Entities.Context loaded, AsyncReadDescriptor descriptor)
        {
            var database = AssetDatabase.global;
            if (database == null || !loaded.instigatorGuid.isValid || descriptor == AsyncReadDescriptor.Invalid) return default;

            var session = Game.PSI.Telemetry.GetCurrentSession();
            if (loaded.purpose == Purpose.LoadGame)
            {
                // Load also accepts raw SaveGameData. Only matching metadata can identify a save.
                var sourceSave = NativeSaveSource.DescribeLoadedSave(loaded.instigatorGuid, descriptor);
                return !sourceSave.Matched ? default : (sourceSave.Session == session ? NativePlaythroughIdentity.FromSession(session) : null,
                    loaded.instigatorGuid.ToString(), sourceSave.ProviderId);
            }

            // A fallback can report NewGame with the old save instigator.
            if (loaded.purpose != Purpose.NewGame || !database.TryGetAsset(loaded.instigatorGuid, out MapMetadata map) ||
                map.target?.mapData is not { } mapData) return default;
            var source = mapData.GetAsyncReadDescriptor();
            return descriptor.Equals(source) && descriptor.packaged == source.packaged
                ? (NativePlaythroughIdentity.FromSession(session), null, null) : default;
        }

        private void SetUnavailable()
        {
            if (context.Read().State != "unavailable") context.MarkUnavailable();
        }

        private void TrySetUnavailable()
        {
            try { SetUnavailable(); }
            catch (Exception) { ReportIssue("WORLD_OBSERVER_INVALIDATION_FAILED"); }
        }

        public void Dispose()
        {
            // Stopping only touches managed state and owned managed callbacks.
            // It must invalidate the scope even if a caller unloads off-thread.
            lock (sync)
            {
                stopRequested = true;
                started = false;
                Exception? invalidationFailure = null;
                try { SetUnavailable(); }
                catch (Exception failure) { invalidationFailure = failure; }
                try { ReleaseOwnedResources(); }
                catch (Exception failure)
                {
                    if (invalidationFailure != null) throw new AggregateException(invalidationFailure, failure);
                    throw;
                }
                if (invalidationFailure != null) throw invalidationFailure;
            }
        }

        private void ReleaseOwnedResources()
        {
            if (!preloadHeld) return;
            try
            {
                if (ReferenceEquals(manager, null)) throw new InvalidOperationException("The preload registration source is unknown.");
                manager!.onGamePreload -= OnPreload;
                preloadHeld = false;
            }
            catch (Exception)
            {
                ReportIssue("WORLD_OBSERVER_RELEASE_FAILED");
                throw;
            }
        }

        private void ReportIssue(string category)
        {
            if (lastIssue == category) return;
            lastIssue = category;
            try { report?.Invoke(category); }
            catch (Exception) { /* Reporting must not interrupt native loading or updates. */ }
        }

        private static void RequireMainThread()
        {
            if (!MainThreadDispatcher.isMainThread) throw new InvalidOperationException("World observation requires the main thread.");
        }
    }
}
