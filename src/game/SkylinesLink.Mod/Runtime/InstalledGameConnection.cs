using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Modules;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Buildings;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using SkylinesLink.Infrastructure.Installation;
using SkylinesLink.Infrastructure.Connection;
using SkylinesLink.Mod.Connection;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Mod.Runtime
{
    /// <summary>一个已安装接入寿命的装配与资源归属；原生观察器由主线程根持有。</summary>
    public sealed class InstalledGameConnection
    {
        private readonly object sync = new object();
        private readonly string environment;
        private readonly LoadedManagedComponent[] components;
        private readonly string? initialProfile;
        private readonly GrantScope? initialScope;
        private readonly bool firstUseOnly;
        private readonly bool? initialLocalHttp;
        private readonly ModBundleOrigin? bundledOrigin;
        private readonly bool requireBundledMatch;
        private readonly ScheduledOperationExecutors? scheduledOperations;
        private readonly Guid launchRequest;
        private readonly Func<Guid, Func<Action, bool>, string>? releasePresentation;
        private readonly Func<Guid, DeferredCapabilityRead?>? readPresentation;
        private readonly GameConnectionLifecycle lifecycle;
        private readonly SystemResourcesResultV2Graphics? graphicsResources;
        private InstalledCoreBinding? binding;
        private Task<bool>? closing;
        private Task? configuration;
        private string? version;
        private SetupInitializationRun? preparation;
        private SetupInitializationResult? preparationResult;

        public InstalledGameConnection(string environment, IReadOnlyCollection<LoadedManagedComponent> components,
            string? initialProfile = null, GrantScope? initialScope = null, ModBundleOrigin? bundledOrigin = null,
            ScheduledOperationExecutors? scheduledOperations = null, bool? localHttp = null, Guid launchRequest = default,
            Func<Guid, Func<Action, bool>, string>? releasePresentation = null,
            Func<Guid, DeferredCapabilityRead?>? readPresentation = null, bool requireBundledMatch = false,
            SystemResourcesResultV2Graphics? graphicsResources = null, bool firstUseOnly = false)
        {
            this.environment = AuthorizationState.NormalizeEnvironment(environment);
            if (components == null) throw new ArgumentNullException(nameof(components));
            this.components = components.ToArray();
            if (initialProfile != null) AuthorizationState.ValidateIdentifier(initialProfile);
            this.initialProfile = initialProfile;
            if (initialScope == GrantScope.None) throw new ArgumentException("Startup cannot revoke a profile.", nameof(initialScope));
            this.initialScope = initialScope;
            this.firstUseOnly = firstUseOnly;
            initialLocalHttp = localHttp;
            this.bundledOrigin = bundledOrigin;
            this.requireBundledMatch = requireBundledMatch;
            this.scheduledOperations = scheduledOperations;
            this.launchRequest = launchRequest;
            this.releasePresentation = releasePresentation;
            this.readPresentation = readPresentation;
            this.graphicsResources = graphicsResources;
            Context = new WorldContextTracker(Guid.NewGuid().ToString("N"));
            Context.MarkUnavailable();
            Modules = new ModuleRuntimeObservationBroker(Context.Read().InstanceId);
            CityOverview = new CityOverviewReadBroker(Context);
            SimulationProgress = new SimulationProgressReadBroker(Context);
            Milestones = new MilestoneReadBroker(Context);
            Progression = new ProgressionReadBroker(Context);
            DevelopmentNodes = new DevelopmentNodeReadBroker(Context);
            Land = new LandReadBroker(Context);
            Buildings = new BuildingInspectionReadBroker(Context);
            PlacementAssets = new PlacementAssetReadBroker(Context);
            BuildingPlacement = new BuildingPlacementReadBroker(Context);
            BuildingDefinition = new PlacementDefinitionReadBroker(Context);
            EntityReads = new EntityReadBroker(Context);
            ZoneReads = new ZoneReadBroker(Context);
            ObjectNames = new ObjectNameReadBroker(Context);
            SaveList = new SaveListReadBroker(Context);
            ReferenceSave = new ReferenceSaveReadBroker(Context);
            SaveFingerprints = new LocalSaveFingerprintReadBroker(Context);
            ContinueGame = new ContinueGameReadBroker(Context);
            NewGameMaps = new NewGameMapReadBroker(Context);
            AutosaveSettings = new AutosaveSettingsReadBroker(Context);
            lifecycle = new GameConnectionLifecycle(CreateAsync);
        }

        public WorldContextTracker Context { get; }
        public ModuleRuntimeObservationBroker Modules { get; }
        public CityOverviewReadBroker CityOverview { get; }
        public SimulationProgressReadBroker SimulationProgress { get; }
        public MilestoneReadBroker Milestones { get; }
        public ProgressionReadBroker Progression { get; }
        public DevelopmentNodeReadBroker DevelopmentNodes { get; }
        public LandReadBroker Land { get; }
        public BuildingInspectionReadBroker Buildings { get; }
        public PlacementAssetReadBroker PlacementAssets { get; }
        public BuildingPlacementReadBroker BuildingPlacement { get; }
        public PlacementDefinitionReadBroker BuildingDefinition { get; }
        public EntityReadBroker EntityReads { get; }
        public ZoneReadBroker ZoneReads { get; }
        public ObjectNameReadBroker ObjectNames { get; }
        public SaveListReadBroker SaveList { get; }
        public ReferenceSaveReadBroker ReferenceSave { get; }
        public LocalSaveFingerprintReadBroker SaveFingerprints { get; }
        public ContinueGameReadBroker ContinueGame { get; }
        public NewGameMapReadBroker NewGameMaps { get; }
        public AutosaveSettingsReadBroker AutosaveSettings { get; }
        public GameConnectionLifecycleSnapshot Read() => lifecycle.Read();

        internal (GrantScope Scope, bool HttpAuthorized)? ReadProfileAccess(string profile)
        {
            var owner = lifecycle.Owner;
            var grant = owner is { IsActive: true } ? owner.Authority.State.Find(profile) : null;
            return grant == null ? null : (grant.Scope, grant.ExternalHttpToken != null);
        }

        internal bool OnlyNativeLeaseRetained
        {
            get
            {
                var state = lifecycle.Read();
                lock (sync)
                    return binding == null && state is
                        { Phase: GameConnectionPhase.Stopped, NativeLeaseRetained: true, FailureCode: null };
            }
        }
        internal void AdvanceScheduledOperation()
        {
            if (scheduledOperations != null)
                lifecycle.Owner?.Operations.AdvanceScheduledOperation(scheduledOperations);
        }
        public string? ProductVersion { get { lock (sync) return version; } }
        internal VerifiedGameLaunch? Launch => lifecycle.Owner?.Launch;
        internal SetupInitializationSnapshot? ReadPreparation()
        { lock (sync) return preparation?.Read(); }
        internal SetupInitializationResult? PreparationResult { get { lock (sync) return preparationResult; } }

        private DeferredCapabilityRead? ReadPresentation(Guid requestId)
        {
            var live = readPresentation?.Invoke(requestId);
            if (live != null) return live;
            if (Launch is not { } launch || launch.RequestId != requestId) return null;
            return DeferredCapabilityRead.Immediate(ContractCodec.EncodeGameLaunchPresentationResult(new GameLaunchPresentationResult
            {
                RequestId = requestId.ToString("N"),
                Stage = launch.Mode == GameLaunchMode.None ? "not-requested" : "unavailable",
                HideWindowRequested = (launch.Mode & GameLaunchMode.HideWindow) != 0,
                LowPowerRequested = (launch.Mode & GameLaunchMode.LowPower) != 0
            }));
        }

        public async Task<bool> StartAsync()
        {
            bool active = await lifecycle.StartAsync().ConfigureAwait(false);
            // ENVIRONMENT_BUSY is retryable with this same instance. All other
            // failures consume the lifetime, including failures before Owner exists.
            if (!active && lifecycle.Read().FailureCode != "ENVIRONMENT_BUSY") RequestStop();
            return active;
        }

        private async Task<ConnectionAuthorityOwner?> CreateAsync(CancellationToken cancellation)
        {
            // Lifecycle invokes the factory on its worker, including its first IO.
            var requiredBundle = requireBundledMatch
                ? bundledOrigin ?? throw new InvalidDataException("The loaded marketplace bundle origin is unavailable.")
                : null;
            InstalledCoreBinding opened;
            try { opened = InstalledCoreBinding.Open(environment, components, cancellation, requiredBundle); }
            catch (MissingCoreActivationException) when (bundledOrigin != null)
            {
                // Only this precise record-absence boundary may initiate bundled
                // preparation. Authorization, payload or cohort failures never do.
                cancellation.ThrowIfCancellationRequested();
                var run = SetupInitializationRun.Start(bundledOrigin, components, environment);
                lock (sync) preparation = run;
                SetupInitializationResult prepared;
                using (cancellation.Register(run.RequestStop))
                    prepared = await run.Completion.ConfigureAwait(false);
                lock (sync) preparationResult = prepared;
                // Stop may have arrived after the child published successfully.
                // Preserve that fact but do not create a connection or grant.
                cancellation.ThrowIfCancellationRequested();
                if (!prepared.Ready) throw new InvalidOperationException("BUNDLED_CORE_PREPARATION_FAILED");
                // Revalidate the actual current selection. A completed readback
                // is evidence, never a lease handed to the connection authority.
                opened = InstalledCoreBinding.Open(environment, components, cancellation, requiredBundle);
            }
            lock (sync) { binding = opened; version = opened.Version; }
            var owner = await ConnectionAuthorityOwner.CreateAsync(opened.ConnectionDirectory, opened.EnvironmentId,
                opened.CoreManifestSha256, opened.Version,
                new PipeLimits(4, 65536, 32, 8192, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)),
                Context, (operations, context, productVersion) => new SnapshotCapabilityDispatcher(context, productVersion, operations,
                    Modules, CityOverview, Buildings, enableSaves: true, saveList: SaveList, referenceSave: ReferenceSave, autosaveSettings: AutosaveSettings,
                    saveFingerprints: SaveFingerprints, simulationProgress: SimulationProgress, milestones: Milestones, progression: Progression,
                    developmentNodes: DevelopmentNodes, land: Land, continueGame: ContinueGame, newGameMaps: NewGameMaps,
                    entityReads: EntityReads, objectNames: ObjectNames, placementAssets: PlacementAssets,
                    buildingPlacement: BuildingPlacement, buildingDefinition: BuildingDefinition, zoneReads: ZoneReads,
                    releasePresentation: releasePresentation == null ? null : (id, subject) =>
                        releasePresentation(id, decide => lifecycle.Owner?.Authority.TryCommit(subject, GrantScope.Control, decide) == true),
                    readPresentation: readPresentation == null ? null : ReadPresentation, graphicsResources: graphicsResources),
                initializeEmpty: initialProfile != null, cancellationToken: cancellation, recoverLocalSaves: scheduledOperations?.SupportsSaveRecovery == true,
                launchRequest: launchRequest, firstUseOnly: firstUseOnly).ConfigureAwait(false);
            if (owner == null)
            {
                // A rejected lease attempt must not pin another cohort across retry.
                opened.Dispose();
                lock (sync) binding = null;
                return null;
            }
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if (initialProfile != null)
                    await owner.Authority.EnsureProfileAsync(initialProfile, initialScope, initialLocalHttp, HandshakeProof.RandomHex).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                return owner;
            }
            catch (Exception failure)
            {
                // The lifecycle has not received this Owner yet. Preserve its
                // actual close responsibility if explicit configuration fails.
                try { await owner.CloseAsync().ConfigureAwait(false); }
                catch { throw new ConnectionInitializationException(failure, false, owner.NativeLeaseRetained); }
                if (!owner.FullyReleased)
                    throw new ConnectionInitializationException(failure, false, owner.NativeLeaseRetained);
                throw;
            }
        }

        public Task ConfigureAsync(string profile, GrantScope? scope, bool? localHttp = null)
        {
            AuthorizationState.ValidateIdentifier(profile);
            // Reuse an active authority: repeated equal configuration must not
            // disconnect clients or create another authority epoch.
            lock (sync)
            {
                if (closing != null || lifecycle.StopRequested || (configuration != null && !configuration.IsCompleted))
                    throw new InvalidOperationException("Connection configuration is unavailable.");
                return configuration = Task.Run(async () =>
                {
                    var owner = lifecycle.Owner;
                    if (owner == null || !owner.IsActive || lifecycle.StopRequested)
                        throw new InvalidOperationException("The connection is not active.");
                    if (scope == GrantScope.None) await owner.Authority.RevokeAsync(profile).ConfigureAwait(false);
                    else await owner.Authority.EnsureProfileAsync(profile, scope, localHttp, HandshakeProof.RandomHex).ConfigureAwait(false);
                });
            }
        }

        public void RequestStop(bool gameQuitting = false)
        {
            Context.Stop();
            Modules.Stop();
            CityOverview.Stop();
            SimulationProgress.Stop();
            Milestones.Stop();
            Progression.Stop();
            DevelopmentNodes.Stop();
            Land.Stop();
            Buildings.Stop();
            EntityReads.Stop();
            ZoneReads.Stop();
            ObjectNames.Stop();
            PlacementAssets.Stop();
            BuildingPlacement.Stop();
            BuildingDefinition.Stop();
            SaveList.Stop();
            ReferenceSave.Stop();
            SaveFingerprints.Stop();
            ContinueGame.Stop();
            NewGameMaps.Stop();
            AutosaveSettings.Stop();
            lifecycle.RequestStop(gameQuitting);
            lock (sync) if (closing == null) closing = Task.Run(CloseCoreAsync);
        }

        public Task<bool> CloseAsync(bool gameQuitting = false)
        { RequestStop(gameQuitting); lock (sync) return closing!; }

        private async Task<bool> CloseCoreAsync()
        {
            Task? configured;
            lock (sync) configured = configuration;
            if (configured != null)
                try { await configured.ConfigureAwait(false); }
                catch { /* The configuration caller owns its result; still join the real work. */ }
            bool released = await lifecycle.CloseAsync().ConfigureAwait(false);
            // Stop precedes WhenIdle. A claimed native capture must still be
            // completed/failed by its main-thread owner before this task can end.
            await Modules.WhenIdle.ConfigureAwait(false);
            await CityOverview.WhenIdle.ConfigureAwait(false);
            await SimulationProgress.WhenIdle.ConfigureAwait(false);
            await Milestones.WhenIdle.ConfigureAwait(false);
            await Progression.WhenIdle.ConfigureAwait(false);
            await DevelopmentNodes.WhenIdle.ConfigureAwait(false);
            await Land.WhenIdle.ConfigureAwait(false);
            await Buildings.WhenIdle.ConfigureAwait(false);
            await EntityReads.WhenIdle.ConfigureAwait(false);
            await ZoneReads.WhenIdle.ConfigureAwait(false);
            await ObjectNames.WhenIdle.ConfigureAwait(false);
            await PlacementAssets.WhenIdle.ConfigureAwait(false);
            await BuildingPlacement.WhenIdle.ConfigureAwait(false);
            await BuildingDefinition.WhenIdle.ConfigureAwait(false);
            await SaveList.WhenIdle.ConfigureAwait(false);
            await ReferenceSave.WhenIdle.ConfigureAwait(false);
            await SaveFingerprints.WhenIdle.ConfigureAwait(false);
            await ContinueGame.WhenIdle.ConfigureAwait(false);
            await NewGameMaps.WhenIdle.ConfigureAwait(false);
            await AutosaveSettings.WhenIdle.ConfigureAwait(false);
            if (lifecycle.Read().FailureCode == "CLOSE_FAILED") return false;
            InstalledCoreBinding? owned;
            lock (sync) owned = binding;
            try { owned?.Dispose(); }
            catch { return false; }
            lock (sync) binding = null;
            // A retained native fence keeps its minimal environment lease;
            // current producers no longer consume Core files after this drain.
            return released;
        }
    }
}
