using System;
using System.Threading.Tasks;
using SkylinesLink.Application.Context;

namespace SkylinesLink.Application.Operations
{
    // The native adapter enters synchronously at the physical SDK call.
    public sealed class SaveCommitPort
    {
        private readonly Func<Func<Task<bool>>, Task<bool>?> invoke;
        private readonly Func<SaveOverwriteRecovery, Task<bool>>? recordRecovery;
        private readonly Func<bool> canPrepare;
        private readonly Func<bool> sourceWorldCurrent;

        internal SaveCommitPort(Func<Func<Task<bool>>, Task<bool>?> invoke, Func<SaveOverwriteRecovery, Task<bool>>? recordRecovery,
            Func<bool> canPrepare, Func<bool> sourceWorldCurrent)
        {
            this.invoke = invoke; this.recordRecovery = recordRecovery; this.canPrepare = canPrepare;
            this.sourceWorldCurrent = sourceWorldCurrent;
        }

        public Task<bool>? Invoke(Func<Task<bool>> action) => invoke(action);
        public bool IsSourceWorldCurrent() => sourceWorldCurrent();

        public void RequirePreparationCurrent()
        {
            if (!canPrepare()) throw new OperationRejectedException("SAVE_COMMIT_GUARD_REJECTED");
        }
        public Task<bool> RecordRecoveryAsync(SaveOverwriteRecovery recovery) =>
            recordRecovery?.Invoke(recovery) ?? Task.FromResult(false);
    }

    public delegate Task<SaveOperationFinished> LocalSaveExecutor(string operationId, LocalSaveTarget target, SaveCommitPort commit);
    public delegate Task<AutosaveSettingsFinished> AutosaveSettingsExecutor(string operationId, WorldContextSnapshot source,
        AutosaveSettingsChangeTarget target, Action<Action> applyIfCurrent);
    public delegate Task<SimulationSpeedFinished> SimulationSpeedExecutor(string operationId, WorldContextSnapshot source,
        SimulationSpeedTarget target, Action<Action> applyIfCurrent);
    public delegate Task<SimulationAdvanceFinished> SimulationAdvanceExecutor(string operationId, WorldContextSnapshot source,
        SimulationAdvanceTarget target, Func<Action, bool> enterBatch);
    public delegate MilestoneCloseFinished MilestoneCloseExecutor(string operationId, WorldContextSnapshot source,
        MilestoneCloseTarget target, Action<Action> applyIfCurrent);
    public delegate LandPurchaseFinished LandPurchaseExecutor(string operationId, WorldContextSnapshot source,
        LandPurchaseTarget target, Action<Action> applyIfCurrent);
    public delegate Task<DevelopmentUnlockFinished> DevelopmentUnlockExecutor(string operationId, WorldContextSnapshot source,
        DevelopmentUnlockTarget target, Action<Action> applyIfCurrent);
    public delegate Task<ObjectNameChangeFinished> ObjectNameChangeExecutor(string operationId, WorldContextSnapshot source,
        ObjectNameChangeTarget target, Action<Action> applyIfCurrent);
    public delegate Task<BuildingServicePolicyFinished> BuildingServicePolicyExecutor(string operationId, WorldContextSnapshot source,
        BuildingServicePolicyTarget target, Action<Action> applyIfCurrent);
    public delegate Task<TransportLineFareFinished> TransportLineFareExecutor(string operationId, WorldContextSnapshot source,
        TransportLineFareTarget target, Action<Action> applyIfCurrent);
    public delegate Task<TransportLineVehicleCountFinished> TransportLineVehicleCountExecutor(string operationId, WorldContextSnapshot source,
        TransportLineVehicleCountTarget target, Action<Action> applyIfCurrent);
    public delegate EconomyTaxFinished EconomyTaxExecutor(string operationId, WorldContextSnapshot source,
        EconomyTaxTarget target, Action<Action> applyIfCurrent);
    public delegate Task<EconomyLoanFinished> EconomyLoanExecutor(string operationId, WorldContextSnapshot source,
        EconomyLoanTarget target, Action<Action> applyIfCurrent);
    public delegate EconomyServiceFeeFinished EconomyServiceFeeExecutor(string operationId, WorldContextSnapshot source,
        EconomyServiceFeeTarget target, Action<Action> applyIfCurrent);
    public delegate Task<ModActionFinished> ModActionExecutor(string operationId, WorldContextSnapshot source,
        ModActionTarget target, Action<Action> applyIfCurrent);
    public delegate Task<CityPolicyFinished> CityPolicyExecutor(string operationId, WorldContextSnapshot source,
        CityPolicyTarget target, Action<Action> applyIfCurrent);
    public delegate EconomyServiceBudgetFinished EconomyServiceBudgetExecutor(string operationId, WorldContextSnapshot source,
        EconomyServiceBudgetTarget target, Action<Action> applyIfCurrent);
    public delegate Task<TransportLineColorFinished> TransportLineColorExecutor(string operationId, WorldContextSnapshot source,
        TransportLineColorTarget target, Action<Action> applyIfCurrent);
    public delegate Task<TransportLineDeleteFinished> TransportLineDeleteExecutor(string operationId, WorldContextSnapshot source,
        TransportLineDeleteTarget target, Action<Action> applyIfCurrent);
    public delegate Task<TransportLineServiceFinished> TransportLineServiceExecutor(string operationId, WorldContextSnapshot source,
        TransportLineServiceTarget target, Action<Action> applyIfCurrent);
    public delegate TransportVehicleSelectionFinished TransportVehicleSelectionExecutor(string operationId, WorldContextSnapshot source,
        TransportVehicleSelectionTarget target, Action<Action> applyIfCurrent);
    public delegate BuildingServiceDistrictFinished BuildingServiceDistrictExecutor(string operationId, WorldContextSnapshot source,
        BuildingServiceDistrictTarget target, Action<Action> applyIfCurrent);
    public delegate GameExitFinished GameExitExecutor(string operationId, WorldContextSnapshot source, Func<Action, bool> requestIfCurrent);

    public sealed partial class OperationAuthority
    {
        public Task<OperationLookupSnapshot> SubmitLocalSaveAsync(SubmissionKey key, LocalSaveTarget target, GrantSnapshot subject)
            => SubmitOperationAsync(key, target, subject);

        public bool TryCommitSaveAtSafePoint(string operationId, LocalSaveExecutor execute)
            => TryCommitSaveAtSafePoint(operationId, execute, null);

        private bool TryCommitSaveAtSafePoint(string operationId, LocalSaveExecutor execute, Entry? expected)
        {
            if (execute == null) throw new ArgumentNullException(nameof(execute));
            return TryCommitMutationAtSafePoint<LocalSaveTarget, SaveOperationFinished>(operationId, expected,
                (entry, target) => execute(operationId, target, new SaveCommitPort(invoke =>
                {
                    Task<bool>? work = null;
                    InvokeMutationIfCurrent(entry, () => work = invoke());
                    return work;
                }, target.Previous == null ? null : recovery => RecordOverwriteIntentAsync(entry, recovery),
                    () => CanPrepareSave(entry),
                    () => context.AllowsWorld(entry.Intent.Source.InstanceId, entry.Intent.Source.Generation))));
        }

        private bool CanPrepareSave(Entry entry)
        {
            lock (sync) return !entry.MayHaveApplied && entry.FinalWork == null && IsScheduledPreparationCurrent(entry);
        }

        private async Task<bool> RecordOverwriteIntentAsync(Entry entry, SaveOverwriteRecovery recovery)
        {
            Task work;
            lock (sync)
            {
                if (entry.CommitWork != null || !entry.Started || entry.Finished || entry.MutationFinal != null ||
                    entry.Reservation == null || entry.Intent.Target is not LocalSaveTarget target ||
                    recovery == null || !recovery.Matches(target.Previous) || !CanStartScheduled(entry)) return false;
                work = BeginCommitIntent(entry, recovery);
            }
            await work.ConfigureAwait(false);
            lock (sync) return entry.CommitDurable;
        }

        private bool TryCommitAutosaveAtSafePoint(Entry expected, AutosaveSettingsExecutor execute)
        {
            var intent = expected.Intent;
            return TryCommitMutationAtSafePoint<AutosaveSettingsChangeTarget, AutosaveSettingsFinished>(intent.OperationId, expected,
                (entry, target) => execute(intent.OperationId, intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke)));
        }

        private bool TryCommitSimulationSpeedAtSafePoint(Entry expected, SimulationSpeedExecutor execute)
        {
            var intent = expected.Intent;
            return TryCommitMutationAtSafePoint<SimulationSpeedTarget, SimulationSpeedFinished>(intent.OperationId, expected,
                (entry, target) => execute(intent.OperationId, intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke)));
        }

        private bool TryCommitSimulationAdvanceAtSafePoint(Entry expected, SimulationAdvanceExecutor execute)
        {
            var intent = expected.Intent;
            return TryCommitMutationAtSafePoint<SimulationAdvanceTarget, SimulationAdvanceFinished>(intent.OperationId, expected,
                (entry, target) => execute(intent.OperationId, intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke, repeat: true)));
        }

        private bool TryCommitMilestoneCloseAtSafePoint(Entry expected, MilestoneCloseExecutor execute)
        {
            var intent = expected.Intent;
            return TryCommitMutationAtSafePoint<MilestoneCloseTarget, MilestoneCloseFinished>(intent.OperationId, expected,
                (entry, target) => Task.FromResult(execute(intent.OperationId, intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke))));
        }

        private bool TryCommitDevelopmentUnlockAtSafePoint(Entry expected, DevelopmentUnlockExecutor execute)
        {
            var intent = expected.Intent;
            return TryCommitMutationAtSafePoint<DevelopmentUnlockTarget, DevelopmentUnlockFinished>(intent.OperationId, expected,
                (entry, target) => execute(intent.OperationId, intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke)));
        }

        private bool TryCommitLandPurchaseAtSafePoint(Entry expected, LandPurchaseExecutor execute)
        {
            var intent = expected.Intent;
            return TryCommitMutationAtSafePoint<LandPurchaseTarget, LandPurchaseFinished>(intent.OperationId, expected,
                (entry, target) => Task.FromResult(execute(intent.OperationId, intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke))));
        }

        private bool TryCommitGameExitAtSafePoint(Entry expected, GameExitExecutor execute) =>
            TryCommitMutationAtSafePoint<GameExitTarget, GameExitFinished>(expected.Intent.OperationId, expected,
                (entry, _) => Task.FromResult(execute(entry.Intent.OperationId, entry.Intent.Source, invoke => InvokeMutationIfCurrent(entry, invoke))));

        private bool TryCommitObjectNameAtSafePoint(Entry expected, ObjectNameChangeExecutor execute) =>
            TryCommitMutationAtSafePoint<ObjectNameChangeTarget, ObjectNameChangeFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke)));

        private bool TryCommitBuildingServicePolicyAtSafePoint(Entry expected, BuildingServicePolicyExecutor execute) =>
            TryCommitMutationAtSafePoint<BuildingServicePolicyTarget, BuildingServicePolicyFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke)));

        private bool TryCommitBuildingServiceDistrictAtSafePoint(Entry expected, BuildingServiceDistrictExecutor execute) =>
            TryCommitMutationAtSafePoint<BuildingServiceDistrictTarget, BuildingServiceDistrictFinished>(expected.Intent.OperationId, expected,
                (entry, target) => Task.FromResult(execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke))));

        private bool TryCommitTransportLineFareAtSafePoint(Entry expected, TransportLineFareExecutor execute) =>
            TryCommitMutationAtSafePoint<TransportLineFareTarget, TransportLineFareFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke)));

        private bool TryCommitTransportLineVehicleCountAtSafePoint(Entry expected, TransportLineVehicleCountExecutor execute) =>
            TryCommitMutationAtSafePoint<TransportLineVehicleCountTarget, TransportLineVehicleCountFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke)));

        private bool TryCommitEconomyLoanAtSafePoint(Entry expected, EconomyLoanExecutor execute) =>
            TryCommitMutationAtSafePoint<EconomyLoanTarget, EconomyLoanFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke)));

        private bool TryCommitEconomyServiceFeeAtSafePoint(Entry expected, EconomyServiceFeeExecutor execute) =>
            TryCommitMutationAtSafePoint<EconomyServiceFeeTarget, EconomyServiceFeeFinished>(expected.Intent.OperationId, expected,
                (entry, target) => Task.FromResult(execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke))));
        private bool TryCommitModActionAtSafePoint(Entry expected, ModActionExecutor execute) =>
            TryCommitMutationAtSafePoint<ModActionTarget, ModActionFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke)));

        private bool TryCommitCityPolicyAtSafePoint(Entry expected, CityPolicyExecutor execute) =>
            TryCommitMutationAtSafePoint<CityPolicyTarget, CityPolicyFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke)));

        private bool TryCommitEconomyServiceBudgetAtSafePoint(Entry expected, EconomyServiceBudgetExecutor execute) =>
            TryCommitMutationAtSafePoint<EconomyServiceBudgetTarget, EconomyServiceBudgetFinished>(expected.Intent.OperationId, expected,
                (entry, target) => Task.FromResult(execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke))));

        private bool TryCommitEconomyTaxAtSafePoint(Entry expected, EconomyTaxExecutor execute) =>
            TryCommitMutationAtSafePoint<EconomyTaxTarget, EconomyTaxFinished>(expected.Intent.OperationId, expected,
                (entry, target) => Task.FromResult(execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke))));

        private bool TryCommitTransportLineColorAtSafePoint(Entry expected, TransportLineColorExecutor execute) =>
            TryCommitMutationAtSafePoint<TransportLineColorTarget, TransportLineColorFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke)));

        private bool TryCommitTransportLineDeleteAtSafePoint(Entry expected, TransportLineDeleteExecutor execute) =>
            TryCommitMutationAtSafePoint<TransportLineDeleteTarget, TransportLineDeleteFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke)));

        private bool TryCommitTransportLineServiceAtSafePoint(Entry expected, TransportLineServiceExecutor execute) =>
            TryCommitMutationAtSafePoint<TransportLineServiceTarget, TransportLineServiceFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target, invoke => InvokeMutationIfCurrent(entry, invoke)));

        private bool TryCommitTransportVehicleSelectionAtSafePoint(Entry expected, TransportVehicleSelectionExecutor execute) =>
            TryCommitMutationAtSafePoint<TransportVehicleSelectionTarget, TransportVehicleSelectionFinished>(expected.Intent.OperationId, expected,
                (entry, target) => Task.FromResult(execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke))));

        private bool TryCommitZonePaintAtSafePoint(Entry expected, ZonePaintExecutor execute) =>
            TryCommitMutationAtSafePoint<ZonePaintTarget, ZonePaintFinished>(expected.Intent.OperationId, expected,
                (entry, target) => Task.FromResult(execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke))));

        private bool TryCommitRoadBuildAtSafePoint(Entry expected, RoadBuildExecutor execute) =>
            TryCommitMutationAtSafePoint<RoadBuildTarget, RoadBuildFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke)));

        private bool TryCommitRoadZoningAtSafePoint(Entry expected, RoadZoningExecutor execute) =>
            TryCommitMutationAtSafePoint<RoadZoningTarget, RoadZoningFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    (current, invoke) => target.Recheck(current) ??
                        (InvokeMutationIfCurrent(entry, invoke) ? null : "COMMIT_GUARD_REJECTED")));

        private bool TryCommitBuildingBuildAtSafePoint(Entry expected, BuildingBuildExecutor execute) =>
            TryCommitMutationAtSafePoint<BuildingBuildTarget, BuildingBuildFinished>(expected.Intent.OperationId, expected,
                (entry, target) => execute(entry.Intent.OperationId, entry.Intent.Source, target,
                    invoke => InvokeMutationIfCurrent(entry, invoke)));

        public bool RequestSimulationAdvanceStop(string operationId, GrantSnapshot subject)
        {
            lock (sync)
            {
                Require(grants.Allows(subject, GrantScope.Control), "UNAUTHORIZED");
                var entry = Find(operationId);
                var intent = entry.Intent;
                Require(intent.Target is SimulationAdvanceTarget && intent.ProfileId == subject.ProfileId &&
                    intent.ProfileInstanceId == subject.ProfileInstanceId && intent.AuthorityEpoch == subject.AuthorityEpoch &&
                    intent.GrantEpoch == subject.Epoch, "NOT_CANCELLABLE");
                Require(!stopping && !entry.RecoveredFence, "OPERATION_UNAVAILABLE");
                if (entry.MutationFinal != null || entry.FinalWork != null || entry.Finished) return false;
                Require(entry.Subject != null, "NOT_CANCELLABLE");
                entry.SimulationAdvanceCancelled = true;
                return true;
            }
        }

        private bool TryCommitMutationAtSafePoint<TTarget, TReceipt>(string operationId, Entry? expected, Func<Entry, TTarget, Task<TReceipt>> execute)
            where TTarget : OperationTarget where TReceipt : NativeMutationFinished
        {
            Entry entry;
            TTarget target;
            TaskCompletionSource<Task<TReceipt>> execution;
            lock (sync)
            {
                if (expected != null && (stopping || !ReferenceEquals(scheduledOperation, expected) || expected.FinalWork != null)) return false;
                entry = expected ?? Find(operationId);
                bool prepareOverwrite = entry.CommitWork == null && entry.Intent.Target is LocalSaveTarget { Previous: not null };
                Require(entry.Accepted && entry.Intent.Target is TTarget && (entry.CommitDurable || prepareOverwrite) && entry.Reservation != null &&
                    !entry.Started && !entry.Finished && entry.FinalWork == null, "NOT_COMMITTABLE");
                target = (TTarget)entry.Intent.Target;
                if (!CanStartScheduled(entry))
                {
                    FinishUnstarted(entry, "COMMIT_GUARD_REJECTED");
                    return false;
                }
                entry.Started = true;
                if (ReferenceEquals(scheduledOperation, entry)) scheduledOperation = null;
                entry.State = "running";
                MarkVolatile(entry);
                // Register lifetime ownership before releasing the lock. Queue preparation may run
                // synchronously on the caller's game thread and must not hold the authority lock.
                execution = new TaskCompletionSource<Task<TReceipt>>(TaskCreationOptions.RunContinuationsAsynchronously);
                entry.NativeWork = ObserveMutationAsync(entry, execution.Task);
            }
            try { execution.SetResult(execute(entry, target)); }
            catch (Exception error) { execution.SetException(error); }
            return true;
        }

        private bool InvokeMutationIfCurrent(Entry entry, Action invoke, bool repeat = false)
        {
            lock (sync)
            {
                if (stopping || !journal.IsHealthy || !entry.CommitDurable || !repeat && entry.MayHaveApplied ||
                    entry.SimulationAdvanceCancelled || entry.MutationFinal != null || !TaskSaveStillCurrent(entry) ||
                    entry.Intent.Target is LocalSaveTarget { Previous: not null } && entry.OverwriteRecovery == null) return false;
                var source = entry.Intent.Source;
                if (entry.Intent.Target is GameExitTarget exit && !ExitSaveConfirmed(exit, source)) return false;
                bool invoked = false;
                grants.TryCommit(entry.Subject!, GrantScope.Control, () => invoked = context.CommitInScope(source, () =>
                {
                    entry.MayHaveApplied = true;
                    invoke();
                }));
                return invoked;
            }
        }

        private async Task ObserveMutationAsync<TReceipt>(Entry entry, Task<Task<TReceipt>> execution) where TReceipt : NativeMutationFinished
        {
            NativeMutationFinished? receipt;
            try { receipt = await (await execution.ConfigureAwait(false)).ConfigureAwait(false); }
            catch (Exception) { receipt = null; }
            Task persist;
            lock (sync)
            {
                var intent = entry.Intent;
                if (receipt == null || receipt.OperationId != intent.OperationId ||
                    receipt.MayHaveApplied != entry.MayHaveApplied ||
                    !receipt.Matches(intent.Target))
                    receipt = UnobservedMutation(entry,
                        entry.MayHaveApplied ? SubmissionKnowledge.Unknown : SubmissionKnowledge.NotSubmitted,
                        intent.Target switch {
                            LocalSaveTarget => "SAVE_EXECUTION_UNCONFIRMED",
                            SimulationSpeedTarget => "SIMULATION_COMMIT_UNCONFIRMED",
                            SimulationAdvanceTarget => SimulationAdvanceFinished.Unverified,
                            MilestoneCloseTarget => "MILESTONE_CLOSE_UNCONFIRMED",
                            DevelopmentUnlockTarget => "DEVELOPMENT_UNLOCK_UNCONFIRMED",
                            LandPurchaseTarget => "LAND_PURCHASE_UNCONFIRMED",
                            GameExitTarget => "GAME_EXIT_UNCONFIRMED",
                            ObjectNameChangeTarget => "OBJECT_NAME_UNCONFIRMED",
                            BuildingServicePolicyTarget => "SERVICE_POLICY_UNCONFIRMED",
                            BuildingServiceDistrictTarget => "SERVICE_DISTRICT_UNCONFIRMED",
                            TransportLineFareTarget => "TRANSPORT_FARE_UNCONFIRMED",
                            TransportLineVehicleCountTarget => "TRANSPORT_LINE_VEHICLE_COUNT_UNCONFIRMED",
                            EconomyTaxTarget => "TAX_CHANGE_UNCONFIRMED",
                            EconomyServiceFeeTarget => "SERVICE_FEE_UNCONFIRMED",
                            ModActionTarget => "MOD_ACTION_UNCONFIRMED",
                            CityPolicyTarget => "CITY_POLICY_UNCONFIRMED",
                            EconomyServiceBudgetTarget => "SERVICE_BUDGET_UNCONFIRMED",
                            EconomyLoanTarget => "LOAN_CHANGE_UNCONFIRMED",
                            TransportLineColorTarget => TransportLineColorFinished.ReasonPrefix + "UNCONFIRMED",
                            TransportLineDeleteTarget => "TRANSPORT_LINE_DELETE_UNCONFIRMED",
                            TransportVehicleSelectionTarget => "TRANSPORT_VEHICLE_SELECTION_UNCONFIRMED",
                            TransportLineServiceTarget => "TRANSPORT_LINE_SERVICE_UNCONFIRMED",
                            ZonePaintTarget => "ZONE_PAINT_UNCONFIRMED",
                            RoadBuildTarget => "ROAD_BUILD_UNCONFIRMED",
                            RoadZoningTarget => "ROAD_ZONING_UNCONFIRMED",
                            BuildingBuildTarget => "BUILDING_BUILD_UNCONFIRMED",
                            _ => "SETTINGS_COMMIT_UNCONFIRMED"
                        });
                entry.FinalWork = persist = FinishMutationAsync(entry, receipt);
            }
            await persist.ConfigureAwait(false);
        }

        private static NativeMutationFinished UnobservedMutation(Entry entry, SubmissionKnowledge submission, string reason) =>
            entry.Intent.Target switch {
                LocalSaveTarget => new SaveOperationFinished(entry.Intent.OperationId, submission, reason),
                SimulationSpeedTarget => new SimulationSpeedFinished(entry.Intent.OperationId, submission, reason),
                SimulationAdvanceTarget => new SimulationAdvanceFinished(entry.Intent.OperationId, submission, reason),
                MilestoneCloseTarget => new MilestoneCloseFinished(entry.Intent.OperationId, submission, reason),
                DevelopmentUnlockTarget => new DevelopmentUnlockFinished(entry.Intent.OperationId, submission, reason),
                LandPurchaseTarget => new LandPurchaseFinished(entry.Intent.OperationId, submission, reason),
                GameExitTarget => new GameExitFinished(entry.Intent.OperationId, submission, reason),
                ObjectNameChangeTarget => new ObjectNameChangeFinished(entry.Intent.OperationId, submission, reason),
                BuildingServicePolicyTarget => new BuildingServicePolicyFinished(entry.Intent.OperationId, submission, reason),
                BuildingServiceDistrictTarget => new BuildingServiceDistrictFinished(entry.Intent.OperationId, submission, reason),
                TransportLineFareTarget => new TransportLineFareFinished(entry.Intent.OperationId, submission, reason),
                TransportLineVehicleCountTarget => new TransportLineVehicleCountFinished(entry.Intent.OperationId, submission, reason),
                EconomyTaxTarget => new EconomyTaxFinished(entry.Intent.OperationId, submission, reason),
                EconomyServiceFeeTarget => new EconomyServiceFeeFinished(entry.Intent.OperationId, submission, reason),
                ModActionTarget => new ModActionFinished(entry.Intent.OperationId, submission, reason),
                CityPolicyTarget => new CityPolicyFinished(entry.Intent.OperationId, submission, reason),
                EconomyServiceBudgetTarget => new EconomyServiceBudgetFinished(entry.Intent.OperationId, submission, reason),
                EconomyLoanTarget => new EconomyLoanFinished(entry.Intent.OperationId, submission, reason),
                TransportLineColorTarget => new TransportLineColorFinished(entry.Intent.OperationId, submission, reason),
                TransportLineDeleteTarget => new TransportLineDeleteFinished(entry.Intent.OperationId, submission, reason),
                TransportVehicleSelectionTarget => new TransportVehicleSelectionFinished(entry.Intent.OperationId, submission, reason),
                TransportLineServiceTarget => new TransportLineServiceFinished(entry.Intent.OperationId, submission, reason),
                ZonePaintTarget => new ZonePaintFinished(entry.Intent.OperationId, submission, reason),
                RoadBuildTarget => new RoadBuildFinished(entry.Intent.OperationId, submission, reason),
                RoadZoningTarget => new RoadZoningFinished(entry.Intent.OperationId, submission, reason),
                BuildingBuildTarget { IsFixedUpgrade: true } => BuildingBuildFinished.FixedUpgrade(entry.Intent.OperationId, submission, reason),
                BuildingBuildTarget => new BuildingBuildFinished(entry.Intent.OperationId, submission, reason),
                _ => new AutosaveSettingsFinished(entry.Intent.OperationId, submission, reason)
            };

        private Task FinishMutationAsync(Entry entry, NativeMutationFinished receipt)
        {
            SetMutationFinal(entry, receipt);
            return PersistTerminalAsync(entry, receipt);
        }

        private static void SetMutationFinal(Entry entry, NativeMutationFinished receipt)
        {
            entry.MutationFinal = receipt;
            entry.State = receipt.State;
            entry.Submission = receipt.Submission;
            entry.MayHaveApplied = receipt.MayHaveApplied;
            entry.NativeEnded = receipt.Submission != SubmissionKnowledge.Unknown && !(receipt is GameExitFinished && receipt.MayHaveApplied);
        }
    }
}
