using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Colossal.Core;
using Colossal.IO.AssetDatabase;
using Colossal.Localization;
using Game;
using Game.Modding;
using Game.SceneFlow;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Modules;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Buildings;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;
using SkylinesLink.Infrastructure.Installation;
using SkylinesLink.Infrastructure.Operations;
using SkylinesLink.Mod.Runtime;
using SkylinesLink.Mod.Settings;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Mod.Native
{
    /// <summary>普通模组装配根。SDK资源与重建只在主线程，IO归现有连接寿命。</summary>
    public sealed partial class NormalModSession
    {
        private readonly object sync = new object();
        private readonly IMod mod;
        private readonly UpdateSystem updateSystem;
        private readonly Action<string>? report;
        private readonly string environment;
        private volatile GameLaunchPresentationSession? presentation;
        private readonly bool readPreferences;
        private readonly Func<bool> updater;
        private readonly LocalSaveExecutor saveExecutor;
        private readonly SavedGameLoadExecutor loadExecutor;
        private readonly SimulationSpeedExecutor simulationExecutor;
        private readonly NativeSimulationAdvance simulationAdvance;
        private readonly SimulationAdvanceExecutor simulationAdvanceExecutor;
        private readonly MilestoneCloseExecutor milestoneCloseExecutor;
        private readonly NativeDevelopmentUnlock developmentUnlock;
        private readonly DevelopmentUnlockExecutor developmentUnlockExecutor;
        private readonly NativeObjectNameChanges objectNameChanges;
        private readonly ObjectNameChangeExecutor objectNameChangeExecutor;
        private readonly NativePolicyChanges policyChanges;
        private readonly BuildingServicePolicyExecutor buildingServicePolicyExecutor;
        private readonly TransportLineFareExecutor transportLineFareExecutor;
        private readonly TransportVehicleSelectionExecutor transportVehicleSelectionExecutor;
        private readonly TransportLineServiceExecutor transportLineServiceExecutor;
        private readonly TransportLineVehicleCountExecutor transportLineVehicleCountExecutor;
        private readonly NativeLineDeletion lineDeletion;
        private readonly NativeLineColorChanges lineColorChanges;
        private readonly TransportLineColorExecutor transportLineColorExecutor;
        private readonly TransportLineDeleteExecutor transportLineDeleteExecutor;
        private readonly BuildingServiceDistrictExecutor buildingServiceDistrictExecutor;
        private readonly LandPurchaseExecutor landPurchaseExecutor;
        private readonly ZonePaintExecutor zonePaintExecutor;
        private readonly RoadBuildExecutor roadBuildExecutor;
        private readonly RoadZoningExecutor roadZoningExecutor;
        private readonly BuildingBuildExecutor buildingBuildExecutor;
        private readonly Func<WorldContextSnapshot, SimulationProgressPoint?> sampleSimulation;
        private static readonly AutosaveSettingsExecutor AutosaveExecutor = NativeAutosaveSettings.ApplyAsync;
        private readonly LoadedManagedComponent[] components;
        private readonly NativeModuleRuntimeCollector collector = new NativeModuleRuntimeCollector();
        private readonly NativeSaveList saveListCollector = new NativeSaveList();
        private readonly NativeNewGameMaps newGameMapsCollector = new NativeNewGameMaps();
        private readonly NativeBuildingDefinition definitionCollector;
        private readonly NativeRoadDefinition roadDefinitionCollector;
        private NativeCityOverviewCollector? cityOverviewCollector;
        private NativeBuildingInspectionCollector? buildingCollector;
        private readonly List<ConnectionLocaleSource> sources = new List<ConnectionLocaleSource>();
        private InstalledGameConnection? connection;
        private NativeWorldContextObserver? observer;
        private LocalizationManager? localization;
        private ConnectionSettings? settings;
        private Task? action;
        private Task<bool>? drain;
        private ApplyRequest? pending, replacement, configuring;
        private bool stopping, busy = true, updaterMayBeHeld, settingsMayBeHeld, cleanupFailed;
        private bool preferencesUnavailable;
        private ConnectionNotice status = ConnectionNotice.Starting;
        private string localeId = "en-US";
        private ModBundleOrigin? bundledOrigin;
        private LoadedModSource loadedModSource;
#if SKYLINESLINK_INTEGRATION_PROBE
        private int acceptedConfigurationRequests;
#endif

        public NormalModSession(IMod mod, UpdateSystem updateSystem, Action<string>? report = null)
            : this(mod, updateSystem, report, "default", true) { }

        private NormalModSession(IMod mod, UpdateSystem updateSystem, Action<string>? report, string environment, bool readPreferences)
        {
            this.mod = mod ?? throw new ArgumentNullException(nameof(mod));
            this.updateSystem = updateSystem ?? throw new ArgumentNullException(nameof(updateSystem));
            definitionCollector = new NativeBuildingDefinition(updateSystem);
            roadDefinitionCollector = new NativeRoadDefinition(updateSystem);
            this.report = report;
            this.environment = AuthorizationState.NormalizeEnvironment(environment);
            this.readPreferences = readPreferences;
            updater = Tick;
            saveExecutor = (id, target, enter) => NativeCitySave.QueueAsync(updateSystem, id, target, enter, report);
            loadExecutor = (target, requirePreparationCurrent, enter) =>
                NativeCityLoad.LoadAsync(updateSystem, target, requirePreparationCurrent, enter, RefreshWorldContext, report);
            simulationExecutor = (id, source, target, enter) => NativeSimulationSpeed.ApplyAsync(updateSystem, id, source, target, enter);
            simulationAdvance = new NativeSimulationAdvance(updateSystem);
            simulationAdvanceExecutor = simulationAdvance.RunAsync;
            milestoneCloseExecutor = (id, scope, target, applyIfCurrent) => NativeMilestones.Apply(updateSystem, id, scope, target, applyIfCurrent);
            developmentUnlock = new NativeDevelopmentUnlock(updateSystem);
            developmentUnlockExecutor = developmentUnlock.RunAsync;
            objectNameChanges = new NativeObjectNameChanges(updateSystem);
            objectNameChangeExecutor = objectNameChanges.RunAsync;
            policyChanges = new NativePolicyChanges(updateSystem);
            buildingServiceDistrictExecutor = (id, scope, change, apply) => NativeServiceDistrictChange.Run(updateSystem, id, scope, change, apply);
            buildingServicePolicyExecutor = policyChanges.SetBuildingAsync;
            transportLineFareExecutor = policyChanges.SetFareAsync;
            transportLineServiceExecutor = policyChanges.SetLineServiceAsync;
            transportLineVehicleCountExecutor = policyChanges.SetVehicleCountAsync;
            lineDeletion = new NativeLineDeletion(updateSystem);
            transportLineDeleteExecutor = lineDeletion.RunAsync;
            lineColorChanges = new NativeLineColorChanges(updateSystem);
            transportLineColorExecutor = lineColorChanges.SetAsync;
            transportVehicleSelectionExecutor = (id, scope, target, apply) =>
                NativeTransportVehicleOptions.ReplaceSelection(this.updateSystem, id, scope, target, apply);
            landPurchaseExecutor = (id, scope, target, applyIfCurrent) =>
                NativeLand.Purchase(updateSystem, connection?.Context, id, scope, target, applyIfCurrent);
            zonePaintExecutor = (id, scope, target, applyIfCurrent) =>
                ScopedZoneApplyJob.Apply(updateSystem, id, scope, target, applyIfCurrent);
            roadBuildExecutor = (id, scope, target, applyIfCurrent) =>
                connection?.Context is { } context
                    ? roadDefinitionCollector.ScheduleRoad(id, context, scope, target, applyIfCurrent)
                    : Task.FromResult(new RoadBuildFinished(id, SubmissionKnowledge.NotSubmitted, "ROAD_BUILD_CONTEXT_UNAVAILABLE"));
            roadZoningExecutor = (id, scope, target, applyIfCurrent) =>
                connection?.Context is { } context
                    ? roadDefinitionCollector.SubmitZoning(id, context, scope, target, applyIfCurrent)
                    : Task.FromResult(new RoadZoningFinished(id, SubmissionKnowledge.NotSubmitted, "ROAD_ZONING_CONTEXT_UNAVAILABLE"));
            buildingBuildExecutor = (id, scope, target, applyIfCurrent) =>
                connection?.Context is { } context
                    ? definitionCollector.Submit(id, context, scope, target, applyIfCurrent)
                    : Task.FromResult(target.IsFixedUpgrade
                        ? BuildingBuildFinished.FixedUpgrade(id, SubmissionKnowledge.NotSubmitted, "BUILDING_BUILD_CONTEXT_UNAVAILABLE")
                        : new BuildingBuildFinished(id, SubmissionKnowledge.NotSubmitted, "BUILDING_BUILD_CONTEXT_UNAVAILABLE"));
            sampleSimulation = scope => NativeSimulationSpeed.Observe(updateSystem, scope);
            // These four actual type anchors describe the loaded cohort, regardless
            // of its market/cache path. No AppDomain-first or path fallback.
            components = new[] {
                LoadedManagedComponent.Capture(typeof(global::SkylinesLink.Mod.Mod).Assembly),
                LoadedManagedComponent.Capture(typeof(OperationJournal).Assembly),
                LoadedManagedComponent.Capture(typeof(LoadTransition).Assembly),
                LoadedManagedComponent.Capture(typeof(ContractCodec).Assembly)
            };
        }



        public void Start()
        {
            RequireMainThread();
            try
            {
                ThrowIfStopping();
                var sourceChannel = LoadedModSource.Unknown;
                bool duplicate = false;
                try { bundledOrigin = NativeOwnBundleLocator.Capture(mod, out sourceChannel, out duplicate); }
                catch (Exception) { bundledOrigin = null; }
                lock (sync) loadedModSource = sourceChannel;
                if (duplicate) SetStatus(ConnectionNotice.DuplicateModCopy, true);
                localization = GameManager.instance?.localizationManager ??
                    throw new InvalidOperationException("The native localization manager is unavailable.");
                localization.onActiveDictionaryChanged += RefreshLocale;
                RefreshLocale();
                if (!duplicate)
                {
                    updaterMayBeHeld = true;
                    if (MainThreadDispatcher.RegisterUpdater(updater) == Guid.Empty)
                        throw new InvalidOperationException("The connection updater was not registered.");
                }
                string information = Array.Find(components, item => item.Name == "SkylinesLink.Mod")!.InformationalVersion;
                int sourceSuffix = information.IndexOf('+');
                var page = new ConnectionSettings(mod, RequestApply, ReadStatus, IsBusy, ReadLocale,
                    sourceSuffix < 0 ? information : information.Substring(0, sourceSuffix), environment);
                lock (sync)
                {
                    settings = page;
                    if (stopping) page.Detach();
                }
                ThrowIfStopping();
                page.SetDefaults();
                try { if (readPreferences) AssetDatabase.global.LoadSettings(nameof(ConnectionSettings), page); }
                catch (Exception)
                {
                    // Preferences are drafts, not authorization. Keep the settings
                    // page usable without rewriting a corrupt preference file.
                    page.SetDefaults(); preferencesUnavailable = true;
                }
                foreach (var source in ConnectionLocaleSource.Create(page))
                {
                    lock (sync)
                    {
                        if (stopping) { source.Deactivate(); throw new OperationCanceledException(); }
                        sources.Add(source); // Own partial SDK registration before the call.
                    }
                    localization.AddSource(source.LocaleId, source);
                }
                ThrowIfStopping();
                settingsMayBeHeld = true;
                page.RegisterInOptionsUI();
                ThrowIfStopping();
                if (!duplicate) StartLifetime(null);
            }
            finally
            {
                bool stopped;
                lock (sync) stopped = stopping;
                // Stop may have arrived before settings/source publication. Do
                // not depend on a later frame to detach that partial startup.
                if (stopped) ReleaseNative();
            }
        }

        private void ThrowIfStopping()
        { lock (sync) if (stopping) throw new OperationCanceledException(); }

        private string ReadStatus(string profile)
        {
            lock (sync)
            {
                ConnectionNotice current = status;
                var preparation = !stopping && action != null ? connection?.ReadPreparation() : null;
                if (preparation != null && preparation.Phase != "Completed")
                    current = preparation.CleanupPending ? ConnectionNotice.StoppingPreparation :
                        preparation.Phase == "InspectingSource" ? ConnectionNotice.CheckingFiles :
                        preparation.Phase == "VerifyingInstallation" ? ConnectionNotice.CheckingConnectionFiles :
                        preparation.Phase == "Closing" ? ConnectionNotice.FinishingPreparation : ConnectionNotice.Preparing;
                bool connected = current is ConnectionNotice.ProfileApplied or ConnectionNotice.ServiceRunning;
                string? gameState = connected ? connection?.Context.Read().State : null;
                var text = ConnectionSettingsText.FormatStatus(current, localeId, gameState, preferencesUnavailable, loadedModSource);
                return connected ? text + "\n" + ConnectionSettingsText.ProfileAccess(connection?.ReadProfileAccess(profile), localeId) : text;
            }
        }
        private string ReadLocale() { lock (sync) return localeId; }
        private void RefreshLocale()
        {
            RequireMainThread();
            string? current;
            try { current = localization?.activeLocaleId; }
            catch (Exception) { return; }
            if (!string.IsNullOrWhiteSpace(current)) lock (sync) if (!stopping) localeId = current!;
        }
        public bool IsBusy() { lock (sync) return stopping || busy; }
        private void SetStatus(ConnectionNotice value, bool isBusy = false)
        {
            lock (sync)
            {
                status = value;
                // A finishing status update cannot reopen the button over a
                // concurrently accepted request or another owned work item.
                busy = isBusy || pending != null || replacement != null || action != null || drain != null;
            }
        }

        private void RequestApply(string profile, bool cityChanges, bool? localHttp)
        {
            // Settings callbacks may run off-thread. Only a bounded ordinary-value
            // request crosses here; loading preferences never invokes this action.
            lock (sync)
            {
                if (stopping || busy || pending != null) return;
                try { AuthorizationState.ValidateIdentifier(profile); }
                catch (ArgumentException)
                {
                    status = ConnectionNotice.InvalidProfile;
                    return;
                }
                pending = new ApplyRequest(profile, cityChanges, localHttp);
#if SKYLINESLINK_INTEGRATION_PROBE
                acceptedConfigurationRequests++;
#endif
                busy = true;
                status = ConnectionNotice.Applying;
            }
        }

        private void StartLifetime(ApplyRequest? request)
        {
            RequireMainThread();
            lock (sync) if (stopping) return;
            Guid launch = request == null ? GameLaunchReceipt.ReadRequestArgument(Environment.GetCommandLineArgs()) : Guid.Empty;
            var created = new InstalledGameConnection(environment, components, request?.Profile,
                request?.CityChanges ?? false, bundledOrigin, NativeCitySave.RecoverInterruptedAsync, request?.LocalHttp, launch,
                launch == Guid.Empty && presentation == null ? null :
                    (id, commit) => presentation?.RequestRelease(id, commit) ?? "unavailable",
                launch == Guid.Empty && presentation == null ? null : id => presentation?.RequestRead(id),
                requireBundledMatch: loadedModSource == LoadedModSource.ParadoxMods);
            connection = created;
            cityOverviewCollector = new NativeCityOverviewCollector(updateSystem, created.Context);
            buildingCollector = new NativeBuildingInspectionCollector(updateSystem, created.Context);
            buildingCollector.ObserveSelectionScope(created.Context.Read());
            lock (sync) if (stopping) { created.RequestStop(); return; }
            observer = new NativeWorldContextObserver(updateSystem, created.Context, report, buildingCollector.ObserveSelectionScope);
            try { observer.Start(); }
            catch { created.RequestStop(); throw; }
            configuring = request;
            action = created.StartAsync();
            SetStatus(request == null ? ConnectionNotice.CheckingInstalled : ConnectionNotice.Applying, true);
        }

        private WorldContextTracker? RefreshWorldContext()
        {
            observer?.Advance();
            return connection?.Context;
        }

        private bool Tick()
        {
            try
            {
                RequireMainThread();
                bool stopped;
                lock (sync) stopped = stopping;
                if (stopped)
                {
                    if (!cleanupFailed) ReleaseNative();
                    // Preserve the old failure policy for other native cleanup,
                    // but keep retrying this newly owned selection detach.
                    else ReleaseBuildingSelection();
                    // ReleaseNative already confirms removal of our exact Guid.
                    // Returning true would request a redundant native removal.
                    return false;
                }
                observer?.Advance();
                simulationAdvance.ObserveScope(connection?.Context);
                developmentUnlock.Observe(connection?.Context);
                objectNameChanges.Observe(connection?.Context);
                policyChanges.Observe(connection?.Context);
                lineDeletion.Observe(connection?.Context);
                lineColorChanges.Observe(connection?.Context);
                definitionCollector.ObserveUpgradeRegistration(connection?.Context);
                roadDefinitionCollector.ObserveRoadCommit();
                roadDefinitionCollector.ObserveZoningReadback(connection?.Context);
                FinishAction();
                FinishReplacement();
                ApplyRequest? request;
                lock (sync) { request = pending; pending = null; }
                if (request != null) ApplyOnMainThread(request);
                connection?.AdvanceScheduledOperation(saveExecutor, loadExecutor, AutosaveExecutor, simulationExecutor, simulationAdvanceExecutor,
                    milestoneCloseExecutor, developmentUnlockExecutor, landPurchaseExecutor, GameExit, objectNameChangeExecutor,
                    zonePaintExecutor, roadBuildExecutor, buildingBuildExecutor, roadZoningExecutor, buildingServicePolicyExecutor, buildingServiceDistrictExecutor, transportLineFareExecutor, transportVehicleSelectionExecutor,
                    transportLineServiceExecutor, transportLineVehicleCountExecutor, transportLineDeleteExecutor, transportLineColorExecutor);
                connection?.SimulationProgress.Observe(sampleSimulation);
                CaptureModules();
                CaptureCityOverview();
                CaptureMilestones();
                CaptureProgression();
                CaptureLand();
                CaptureEntityRead();
                CaptureZones();
                CaptureObjectName();
                CaptureDevelopmentNodes();
                CaptureBuilding();
                CapturePlacementAssets();
                CaptureBuildingPlacement();
                CapturePlacementDefinition();
                CaptureSaveList();
                CaptureContinueGame();
                CaptureNewGameMaps();
                CaptureSaveFingerprint();
                CaptureAutosaveSettings();
            }
            catch (Exception error)
            {
                developmentUnlock.Stop();
                objectNameChanges.Stop();
                policyChanges.Stop();
                lineDeletion.Stop();
                lineColorChanges.Stop();
                definitionCollector.StopUpgradeRegistration();
                roadDefinitionCollector.StopRoadCommit();
                roadDefinitionCollector.StopZoningReadback();
                // Preserve the diagnostic category in the existing private log,
                // while the settings page uses a localized player-facing message.
                try { report?.Invoke("SkylinesLink connection update unavailable: " + error.GetType().Name); }
                catch (Exception) { /* Logging cannot replace the original cleanup responsibility. */ }
                connection?.RequestStop();
                bool stopped;
                lock (sync) stopped = stopping;
                SetStatus(stopped ? ConnectionNotice.CleanupIncomplete : ConnectionNotice.Unavailable, stopped);
            }
            return false;
        }

        private void FinishAction()
        {
            if (action == null || !action.IsCompleted) return;
            bool failed = action.IsFaulted || action.IsCanceled;
            if (action.IsFaulted) _ = action.Exception;
            action = null;
            var applied = configuring;
            configuring = null;
            var observed = connection?.Read();
            if (failed)
            {
                connection?.RequestStop();
                SetStatus(ConnectionNotice.ConfigurationFailed);
            }
            else if (observed?.Phase == GameConnectionPhase.Active && connection != null)
            {
                if (applied == null && presentation == null) presentation = GameLaunchPresentationSession.Start(connection.Launch, report);
                if (applied != null) settings?.ConfirmHttpChange(applied.Profile, applied.LocalHttp);
                SetStatus(applied != null ? ConnectionNotice.ProfileApplied : ConnectionNotice.ServiceRunning);
            }
            else
                SetStatus(ConnectionSettingsText.StartupFailure(observed?.FailureCode, connection?.ProductVersion != null,
                    connection?.PreparationResult));
        }

        private void ApplyOnMainThread(ApplyRequest request)
        {
            lock (sync) if (stopping) return;
            if (action != null || drain != null) { SetStatus(ConnectionNotice.WorkFinishing, true); return; }
            if (connection?.Read().Phase == GameConnectionPhase.Active)
            {
                configuring = request;
                action = connection.ConfigureAsync(request.Profile, request.CityChanges, request.LocalHttp);
                return;
            }
            // A terminal context is never reused. Native callbacks leave first;
            // only a confirmed complete close permits a fresh instance below.
            observer?.Dispose(); observer = null;
            replacement = request;
            drain = connection?.CloseAsync() ?? Task.FromResult(true);
        }

        private void FinishReplacement()
        {
            if (drain == null || !drain.IsCompleted) return;
            bool released = drain.Status == TaskStatus.RanToCompletion && drain.Result;
            if (drain.IsFaulted) _ = drain.Exception;
            if (!released)
            {
                // Existing close-failure behavior is unchanged. Only a
                // successful drain can wait for the new selection obligation.
                drain = null; replacement = null;
                SetStatus(ConnectionNotice.CleanupIncomplete); return;
            }
            if (!ReleaseBuildingSelection()) { SetStatus(ConnectionNotice.CleanupIncomplete, true); return; }
            // Consume the accepted replacement only after its old listener is
            // physically detached. A failed detach keeps this completed drain.
            drain = null;
            var request = replacement; replacement = null;
            connection = null;
            if (request != null) StartLifetime(request);
        }

        private void CaptureModules()
        {
            var source = connection;
            if (source == null || !source.Modules.TryClaim(out var work, source.Context)) return;
            ModuleRegistryCapture capture;
            try { capture = collector.Capture(); }
            catch (ModuleRegistryReadFailure error) { source.Modules.Fail(work!, error.Code); return; }
            catch (Exception) { source.Modules.Fail(work!, "CAPTURE_FAILED"); return; }
            source.Modules.Complete(work!, capture);
        }

        private void CaptureCityOverview()
        {
            var source = connection;
            if (source == null || !source.CityOverview.TryClaim(out var work)) return;
            CityOverviewCapture capture;
            try { capture = cityOverviewCollector!.Capture(work!.Scope); }
            catch (CityOverviewReadFailure error) { source.CityOverview.Fail(work!, error.Code); return; }
            catch (Exception) { source.CityOverview.Fail(work!, "CAPTURE_FAILED"); return; }
            source.CityOverview.Complete(work!, capture);
        }

        private void CaptureBuilding()
        {
            var source = connection;
            if (source == null || !source.Buildings.TryClaim(out var work)) return;
            BuildingInspectionCapture capture;
            try { capture = buildingCollector!.Capture(work!.Scope, work.Query); }
            catch (BuildingInspectionReadFailure error) { source.Buildings.Fail(work!, error.Code); return; }
            catch (Exception) { source.Buildings.Fail(work!, "CAPTURE_FAILED"); return; }
            source.Buildings.Complete(work!, capture);
        }

        private void CapturePlacementAssets()
        {
            var source = connection?.PlacementAssets;
            if (source == null || !source.TryClaim(out var work)) return;
            if (!PlacementAssetReadBroker.MatchesScope(work!.Query, work.Scope)) { source.Fail(work, "SCOPE_CHANGED"); return; }
            PlacementAssetsPageV2 page;
            try { page = NativePlacementAssets.Capture(updateSystem, work.Scope, work.Query); }
            catch (Exception) { source.Fail(work, "CAPTURE_FAILED"); return; }
            source.Complete(work, new PlacementAssetReadBroker.Sample(work.Scope, page));
        }

        private void CaptureBuildingPlacement()
        {
            var source = connection?.BuildingPlacement;
            if (source == null || !source.TryClaim(out var work)) return;
            if (!BuildingPlacementReadBroker.MatchesScope(work!.Query, work.Scope)) { source.Fail(work, "SCOPE_CHANGED"); return; }
            BuildingPlacementPreflightV2 result;
            try { result = NativeBuildingPlacement.Capture(updateSystem, work.Scope, work.Query); }
            catch (Exception) { source.Fail(work, "CAPTURE_FAILED"); return; }
            source.Complete(work, new BuildingPlacementReadBroker.Sample(work.Scope, result));
        }

        private void CapturePlacementDefinition()
        {
            var owner = connection;
            if (owner == null || !owner.BuildingDefinition.TryClaim(out var work)) return;
            var source = owner.BuildingDefinition;
            if (!work!.Query.MatchesScope(work.Scope)) { source.Fail(work, "SCOPE_CHANGED"); return; }
            PlacementDefinitionReadBroker.Sample sample;
            try
            {
                sample = work.Query switch
                {
                    { Road: { } road } => new PlacementDefinitionReadBroker.Sample(work.Scope, roadDefinitionCollector.Capture(owner.Context, work.Scope, road)),
                    { Relocation: { } relocation } => new PlacementDefinitionReadBroker.Sample(work.Scope, definitionCollector.CaptureRelocation(owner.Context, work.Scope, relocation)),
                    { Upgrade: { } upgrade } => new PlacementDefinitionReadBroker.Sample(work.Scope, definitionCollector.CaptureUpgrade(owner.Context, work.Scope, upgrade)),
                    _ => new PlacementDefinitionReadBroker.Sample(work.Scope, definitionCollector.Capture(owner.Context, work.Scope, work.Query.Building!))
                };
            }
            catch (Exception) { source.Fail(work, "CAPTURE_FAILED"); return; }
            source.Complete(work, sample);
        }

        private void CaptureSaveList()
        {
            var saves = connection?.SaveList;
            if (saves == null || !saves.TryClaim(out var work)) return;
            SaveListCapture? capture;
            string failure;
            try { capture = saveListCollector.Capture(work!.Scope, work.Query, out failure); }
            catch (Exception) { saves.Fail(work!, "CAPTURE_FAILED"); return; }
            if (capture == null) saves.Fail(work!, failure);
            else saves.Complete(work!, capture);
        }

        private void CaptureContinueGame()
        {
            var source = connection?.ContinueGame;
            if (source == null || !source.TryClaim(out var work)) return;
            ContinueGameResultV6? result;
            try { result = NativeContinueGame.Capture(updateSystem, work!.Scope); }
            catch (Exception) { source.Fail(work!, "CAPTURE_FAILED"); return; }
            if (result == null) source.Fail(work!, "SOURCE_UNAVAILABLE");
            else source.Complete(work!, new ContinueGameCapture(work!.Scope, result));
        }

        private void CaptureNewGameMaps()
        {
            var source = connection?.NewGameMaps;
            if (source == null || !source.TryClaim(out var work)) return;
            NewGameMapCapture? capture;
            string failure;
            try { capture = newGameMapsCollector.Capture(updateSystem, work!.Scope, work.Query, out failure); }
            catch (Exception) { source.Fail(work!, "CAPTURE_FAILED"); return; }
            if (capture == null) source.Fail(work!, failure);
            else source.Complete(work!, capture);
        }

        private void CaptureMilestones()
        {
            var milestones = connection?.Milestones;
            if (milestones == null || !milestones.TryClaim(out var work)) return;
            MilestoneCapture? capture;
            try { capture = NativeMilestones.Capture(updateSystem, work!.Scope); }
            catch (Exception) { milestones.Fail(work!, "CAPTURE_FAILED"); return; }
            if (capture == null) milestones.Fail(work!, "SOURCE_UNAVAILABLE");
            else milestones.Complete(work!, capture);
        }

        private void CaptureProgression()
        {
            var progression = connection?.Progression;
            if (progression == null || !progression.TryClaim(out var work)) return;
            ProgressionCapture? capture;
            try { capture = NativeProgression.Capture(updateSystem, work!.Scope); }
            catch (Exception) { progression.Fail(work!, "CAPTURE_FAILED"); return; }
            if (capture == null) progression.Fail(work!, "SOURCE_UNAVAILABLE");
            else progression.Complete(work!, capture);
        }

        private void CaptureLand()
        {
            var source = connection?.Land;
            if (source == null || !source.TryClaim(out var work)) return;
            if (!LandReadBroker.MatchesScope(work!.Query, work.Scope)) { source.Fail(work, "SCOPE_CHANGED"); return; }
            LandStateV2 result;
            try { result = NativeLand.Capture(updateSystem, work.Scope, work.Query); }
            catch (Exception) { source.Fail(work, "CAPTURE_FAILED"); return; }
            source.Complete(work, new LandCapture(work.Scope, result));
        }

        private void CaptureEntityRead()
        {
            var source = connection?.EntityReads;
            if (source == null || !source.TryClaim(out var work)) return;
            if (!work!.Query.MatchesScope(work.Scope)) { source.Fail(work, "SCOPE_CHANGED"); return; }
            EntityReadCapture capture;
            try { capture = NativeEntityRead.Capture(updateSystem, work.Scope, work.Query, roadDefinitionCollector); }
            catch (Exception) { source.Fail(work, "CAPTURE_FAILED"); return; }
            source.Complete(work, capture);
        }

        private void CaptureZones()
        {
            var source = connection?.ZoneReads;
            if (source == null || !source.TryClaim(out var work)) return;
            if (!work!.Query.MatchesScope(work.Scope)) { source.Fail(work, "SCOPE_CHANGED"); return; }
            ZoneReadBroker.Sample capture;
            try
            {
                capture = work.Query switch
                {
                    { Cells: { } cells } => new ZoneReadBroker.Sample(work.Scope, NativeZoneCells.Capture(updateSystem, work.Scope, cells)),
                    { Lots: { } lots } => new ZoneReadBroker.Sample(work.Scope, NativeZoneLots.Capture(updateSystem, work.Scope, lots)),
                    { Assets: { } assets } => new ZoneReadBroker.Sample(work.Scope, NativeZoneLotAssets.Capture(updateSystem, work.Scope, assets)),
                    { Site: { } site } => new ZoneReadBroker.Sample(work.Scope, NativeZoneLotBuildings.Capture(updateSystem, work.Scope, site)),
                    { Demand: { } demand } => new ZoneReadBroker.Sample(work.Scope, NativeCityDemand.Capture(updateSystem, work.Scope, demand)),
                    { Paint: { } paint } => new ZoneReadBroker.Sample(work.Scope, paint, NativeZoneCells.Assess(updateSystem, work.Scope, paint)),
                    _ => new ZoneReadBroker.Sample(work.Scope, NativeZoneTypes.Capture(updateSystem, work.Scope, work.Query.Types!))
                };
            }
            catch (Exception) { source.Fail(work, "CAPTURE_FAILED"); return; }
            source.Complete(work, capture);
        }

        private void CaptureObjectName()
        {
            var source = connection?.ObjectNames;
            if (source == null || !source.TryClaim(out var work)) return;
            if (!ObjectNameReadBroker.MatchesScope(work!.Query, work.Scope)) { source.Fail(work, "SCOPE_CHANGED"); return; }
            ObjectNameResultV2 result;
            try { result = NativeObjectNames.Capture(updateSystem, work.Scope, work.Query); }
            catch (Exception) { source.Fail(work, "CAPTURE_FAILED"); return; }
            source.Complete(work, new ObjectNameReadBroker.Sample(work.Scope, result));
        }

        private void CaptureDevelopmentNodes()
        {
            var source = connection?.DevelopmentNodes;
            if (source == null || !source.TryClaim(out var work)) return;
            if (!DevelopmentNodeReadBroker.MatchesScope(work!.Query, work.Scope)) { source.Fail(work, "SCOPE_CHANGED"); return; }
            DevelopmentNodeCapture? capture;
            try { capture = NativeDevelopmentNodes.Capture(updateSystem, work.Scope, work.Query); }
            catch (Exception) { source.Fail(work, "CAPTURE_FAILED"); return; }
            if (capture == null) source.Fail(work, "SOURCE_UNAVAILABLE");
            else source.Complete(work, capture);
        }

        private void CaptureAutosaveSettings()
        {
            var settings = connection?.AutosaveSettings;
            if (settings == null || !settings.TryClaim(out var work)) return;
            AutosaveSettingsCapture? capture;
            try { capture = NativeAutosaveSettings.Capture(work!.Scope); }
            catch (Exception) { settings.Fail(work!, "CAPTURE_FAILED"); return; }
            if (capture == null) settings.Fail(work!, "SOURCE_UNAVAILABLE");
            else settings.Complete(work!, capture);
        }

        private void CaptureSaveFingerprint()
        {
            var fingerprints = connection?.SaveFingerprints;
            if (fingerprints == null || !fingerprints.TryClaim(out var work)) return;
            LocalSaveFingerprintCapture? capture;
            try { capture = NativeSaveSource.CaptureFingerprint(work!.Scope, work.Query); }
            catch (Exception) { fingerprints.Fail(work!, "CAPTURE_FAILED"); return; }
            if (capture == null) fingerprints.Fail(work!, "SOURCE_UNAVAILABLE");
            else fingerprints.Complete(work!, capture);
        }

        private static readonly GameExitExecutor GameExit = (operationId, source, requestIfCurrent) =>
        {
            if (NativeMenuBindings.ReadyManager(source) == null)
                return new GameExitFinished(operationId, SubmissionKnowledge.NotSubmitted, "GAME_EXIT_UNAVAILABLE");
            return requestIfCurrent(GameManager.QuitGame)
                ? new GameExitFinished(operationId, SubmissionKnowledge.Submitted, "GAME_EXIT_REQUESTED")
                : new GameExitFinished(operationId, SubmissionKnowledge.NotSubmitted, "GAME_EXIT_GUARD_REJECTED");
        };

        public void RequestStop()
        {
            bool firstStop;
            lock (sync)
            {
                firstStop = !stopping;
                stopping = true; pending = null; replacement = null; busy = true; status = ConnectionNotice.Stopping;
                settings?.Detach();
                foreach (var source in sources) source.Deactivate();
            }
            bool gameQuitting = MainThreadDispatcher.isMainThread && GameManager.instance?.state == GameManager.State.Quitting;
            var closingConnection = connection;
            Task<bool>? close = closingConnection?.CloseAsync(gameQuitting);
            buildingCollector?.StopSelectionSource();
            if (!MainThreadDispatcher.isMainThread)
            {
                // Without an updater (for example, a startup conflict), use
                // the same native main-thread dispatcher for the one cleanup.
                if (firstStop && !updaterMayBeHeld) MainThreadDispatcher.RunOnMainThread(() => Tick());
                return;
            }
            cleanupFailed = false;
            try { ReleaseNative(); }
            finally
            {
                if (close != null && gameQuitting)
                    JoinNativeQuitDrain(closingConnection!, close);
            }
        }

        private void JoinNativeQuitDrain(InstalledGameConnection closingConnection, Task<bool> close)
        {
            if (close.Status == TaskStatus.RanToCompletion && close.Result) return;
            // The game awaits its task registry within the native quit deadline.
            // Only the existing connection close belongs here; no world work or extra delay.
            try { _ = Colossal.TaskManager.instance.SharedTask("SkylinesLink.ConnectionClose", ObserveClose); }
            catch (Exception) { ReportDrainIssue("QUIT_DRAIN_REGISTRATION_UNAVAILABLE"); }

            async Task ObserveClose()
            {
                try { if (await close.ConfigureAwait(false)) return; }
                catch (Exception) { /* The existing close task retains its error. */ }
                ReportDrainIssue(close.Status == TaskStatus.RanToCompletion && closingConnection.OnlyNativeLeaseRetained
                    ? "QUIT_NATIVE_LEASE_RETAINED"
                    : "QUIT_DRAIN_INCOMPLETE");
            }

            void ReportDrainIssue(string reason)
            {
                try { report?.Invoke(reason); }
                catch (Exception) { /* Diagnostics cannot fault the native quit wait. */ }
            }
        }

        private void ReleaseNative()
        {
            RequireMainThread();
            var failures = new List<Exception>();
            bool advanceReleased = simulationAdvance.Stop();
            bool definitionsReleased = definitionCollector.Release() & roadDefinitionCollector.Release();
            developmentUnlock.Stop();
            objectNameChanges.Stop();
            policyChanges.Stop();
            lineDeletion.Stop();
            lineColorChanges.Stop();
            definitionCollector.StopUpgradeRegistration();
            roadDefinitionCollector.StopRoadCommit();
            roadDefinitionCollector.StopZoningReadback();
            // Always continue releasing the root's other native resources. A
            // failed optional detach stays visible as its own retained owner.
            bool selectionReleased = ReleaseBuildingSelection();
            try { observer?.Dispose(); observer = null; } catch (Exception error) { failures.Add(error); }
            settings?.Detach();
            if (settingsMayBeHeld)
                try { settings!.UnregisterInOptionsUI(); settingsMayBeHeld = false; } catch (Exception error) { failures.Add(error); }
            bool localeEventReleased = localization == null;
            if (localization != null)
                try { localization.onActiveDictionaryChanged -= RefreshLocale; localeEventReleased = true; }
                catch (Exception error) { failures.Add(error); }
            for (int i = sources.Count - 1; i >= 0; i--)
            {
                var source = sources[i]; source.Deactivate();
                try
                {
                    localization!.RemoveSource(source.LocaleId, source);
                    lock (sync) sources.RemoveAt(i);
                }
                catch (Exception error) { failures.Add(error); }
            }
            if (localeEventReleased && sources.Count == 0) localization = null;
            if (updaterMayBeHeld && failures.Count == 0 && selectionReleased && advanceReleased && definitionsReleased)
                try
                {
                    Guid owned = MainThreadDispatcher.GetUpdaterGuid(updater);
                    if (owned != Guid.Empty)
                    {
                        try { MainThreadDispatcher.UnregisterUpdater(owned); }
                        catch { if (MainThreadDispatcher.GetUpdaterGuid(updater) != Guid.Empty) throw; }
                    }
                    if (MainThreadDispatcher.GetUpdaterGuid(updater) != Guid.Empty)
                        throw new InvalidOperationException("The connection updater remains registered.");
                    updaterMayBeHeld = false;
                }
                catch (Exception error) { failures.Add(error); }
            cleanupFailed = failures.Count != 0;
            if (cleanupFailed) throw new AggregateException("Native connection cleanup was not confirmed.", failures);
        }

        private bool ReleaseBuildingSelection()
        {
            if (buildingCollector == null) return true;
            if (!buildingCollector.ReleaseSelectionSource()) return false;
            buildingCollector = null;
            return true;
        }

        public bool IsFullyReleased
        {
            get
            {
                lock (sync) if (!stopping) return false;
                if (updaterMayBeHeld || settingsMayBeHeld || observer != null || localization != null ||
                    buildingCollector != null && !buildingCollector.IsSelectionSourceReleased) return false;
                if (connection == null) return true;
                var closed = connection.CloseAsync();
                return closed.Status == TaskStatus.RanToCompletion && closed.Result;
            }
        }

        private static void RequireMainThread()
        { if (!MainThreadDispatcher.isMainThread) throw new InvalidOperationException("The connection root requires the main thread."); }
        private sealed class ApplyRequest
        {
            internal ApplyRequest(string profile, bool cityChanges, bool? localHttp)
            { Profile = profile; CityChanges = cityChanges; LocalHttp = localHttp; }
            internal string Profile { get; }
            internal bool CityChanges { get; }
            internal bool? LocalHttp { get; }
        }
    }
}
