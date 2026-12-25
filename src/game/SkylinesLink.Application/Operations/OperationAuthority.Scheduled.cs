using System;
using System.Linq;
using System.Threading.Tasks;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public delegate Task<LoadReadyObservation?> SavedGameLoadExecutor(LoadTarget target, Action requirePreparationCurrent,
        Func<INativeLoadPort, bool> tryInvoke);
    public delegate ZonePaintFinished ZonePaintExecutor(string operationId, WorldContextSnapshot source, ZonePaintTarget target,
        Action<Action> applyIfCurrent);
    public delegate Task<RoadBuildFinished> RoadBuildExecutor(string operationId, WorldContextSnapshot source, RoadBuildTarget target,
        Action<Action> applyIfCurrent);
    // Capture current zoning evidence on the same game-thread turn as the guarded native call.
    public delegate Task<RoadZoningFinished> RoadZoningExecutor(string operationId, WorldContextSnapshot source, RoadZoningTarget target,
        Func<RoadZoningPreflightResultV4, Action, string?> applyIfCurrent);
    public delegate Task<BuildingBuildFinished> BuildingBuildExecutor(string operationId, WorldContextSnapshot source, BuildingBuildTarget target,
        Action<Action> applyIfCurrent);

    public sealed partial class OperationAuthority
    {
        private volatile Entry? scheduledOperation;

        public OperationLookupSnapshot BeginScheduledOperation(SubmissionKey key, OperationTarget target, GrantSnapshot subject, bool allowPruning = false)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, allowPruning: allowPruning));
        }

        public OperationLookupSnapshot BeginScheduledSave(SubmissionKey key, LocalSaveTarget target, TaskSaveBinding? taskSave, GrantSnapshot subject)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, taskSave: taskSave));
        }

        public OperationLookupSnapshot BeginMilestoneClose(SubmissionKey key, MilestoneCloseTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginDevelopmentUnlock(SubmissionKey key, DevelopmentUnlockTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginLandPurchase(SubmissionKey key, LandPurchaseTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginObjectNameChange(SubmissionKey key, ObjectNameChangeTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginZonePaint(SubmissionKey key, ZonePaintTarget target, GrantSnapshot subject)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true,
                expectedScope: (target.Selection.InstanceId, target.Generation)));
        }

        public OperationLookupSnapshot BeginBuildingServicePolicy(SubmissionKey key, BuildingServicePolicyTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginBuildingServiceDistrict(SubmissionKey key, BuildingServiceDistrictTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginTransportLineFare(SubmissionKey key, TransportLineFareTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginTransportLineVehicleCount(SubmissionKey key, TransportLineVehicleCountTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginEconomyLoan(SubmissionKey key, EconomyLoanTarget target,
            GrantSnapshot subject, string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginEconomyServiceFee(SubmissionKey key, EconomyServiceFeeTarget target,
            GrantSnapshot subject, string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }
        public OperationLookupSnapshot BeginModAction(SubmissionKey key, ModActionTarget target,
            GrantSnapshot subject, string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginCityPolicy(SubmissionKey key, CityPolicyTarget target,
            GrantSnapshot subject, string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginEconomyServiceBudget(SubmissionKey key, EconomyServiceBudgetTarget target,
            GrantSnapshot subject, string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginEconomyTax(SubmissionKey key, EconomyTaxTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginTransportLineColor(SubmissionKey key, TransportLineColorTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginTransportLineDelete(SubmissionKey key, TransportLineDeleteTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginTransportLineService(SubmissionKey key, TransportLineServiceTarget target, GrantSnapshot subject,
            string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginTransportVehicleSelection(SubmissionKey key, TransportVehicleSelectionTarget target,
            GrantSnapshot subject, string instanceId, long generation)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true, expectedScope: (instanceId, generation)));
        }

        public OperationLookupSnapshot BeginRoadBuild(SubmissionKey key, RoadBuildTarget target, GrantSnapshot subject)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true,
                expectedScope: (target.InstanceId, target.Generation)));
        }

        public OperationLookupSnapshot BeginRoadZoning(SubmissionKey key, RoadZoningTarget target, GrantSnapshot subject)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true,
                expectedScope: (target.InstanceId, target.Generation)));
        }

        public OperationLookupSnapshot BeginBuildingBuild(SubmissionKey key, BuildingBuildTarget target, GrantSnapshot subject)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true,
                expectedScope: (target.InstanceId, target.Generation)));
        }

        public void AdvanceScheduledOperation(ScheduledOperationExecutors executors)
        {
            if (executors.Recover != null) AdvanceSaveRecovery(executors.Recover);
            var pending = scheduledOperation;
            if (pending == null || pending.PreparationWork != null) return;
            TaskCompletionSource<Task<LoadReadyObservation?>>? loading = null;
            lock (sync)
            {
                if (stopping || !ReferenceEquals(scheduledOperation, pending) || !pending.Accepted ||
                    pending.FinalWork != null || pending.PreparationWork != null || pending.CommitWork?.IsCompleted == false) return;
                if (pending.SimulationAdvanceCancelled)
                {
                    FinishUnstarted(pending, SimulationAdvanceFinished.Cancelled);
                    return;
                }
                if (pending.CommitFailed || (pending.CommitWork == null && !CanStartScheduled(pending)))
                {
                    FinishUnstarted(pending, pending.CommitFailed ? "COMMIT_NOT_CONFIRMED" : "COMMIT_GUARD_REJECTED");
                    return;
                }
                if (pending.Intent.Target is not LocalSaveTarget { Previous: not null })
                {
                    if (pending.CommitWork == null) BeginCommitIntent(pending);
                    if (!pending.CommitDurable) return;
                }
                string? unavailable = pending.Intent.Target switch
                {
                    LoadTarget when executors.Load == null => "LOAD_UNAVAILABLE",
                    AutosaveSettingsChangeTarget when executors.Autosave == null => "SETTINGS_UNAVAILABLE",
                    SimulationSpeedTarget when executors.Simulation == null => "SIMULATION_UNAVAILABLE",
                    SimulationAdvanceTarget when executors.SimulationAdvance == null => "SIMULATION_UNAVAILABLE",
                    MilestoneCloseTarget when executors.MilestoneClose == null => "MILESTONE_CLOSE_UNAVAILABLE",
                    LandPurchaseTarget when executors.LandPurchase == null => "LAND_PURCHASE_UNAVAILABLE",
                    GameExitTarget when executors.GameExit == null => "GAME_EXIT_UNAVAILABLE",
                    DevelopmentUnlockTarget when executors.DevelopmentUnlock == null => "DEVELOPMENT_UNLOCK_UNAVAILABLE",
                    ObjectNameChangeTarget when executors.ObjectName == null => "OBJECT_NAME_UNAVAILABLE",
                    BuildingServicePolicyTarget when executors.ServicePolicy == null => "SERVICE_POLICY_UNAVAILABLE",
                    BuildingServiceDistrictTarget when executors.ServiceDistrict == null => "SERVICE_DISTRICT_UNAVAILABLE",
                    TransportLineFareTarget when executors.LineFare == null => "TRANSPORT_FARE_UNAVAILABLE",
                    TransportLineVehicleCountTarget when executors.LineVehicleCount == null => "TRANSPORT_LINE_VEHICLE_COUNT_UNAVAILABLE",
                    EconomyTaxTarget when executors.EconomyTax == null => "TAX_CHANGE_UNAVAILABLE",
                    EconomyServiceFeeTarget when executors.EconomyServiceFee == null => "SERVICE_FEE_UNAVAILABLE",
                    ModActionTarget when executors.ModAction == null => "MOD_ACTION_UNAVAILABLE",
                    CityPolicyTarget when executors.CityPolicy == null => "CITY_POLICY_UNAVAILABLE",
                    EconomyServiceBudgetTarget when executors.EconomyServiceBudget == null => "SERVICE_BUDGET_UNAVAILABLE",
                    EconomyLoanTarget when executors.EconomyLoan == null => "LOAN_CHANGE_UNAVAILABLE",
                    TransportLineColorTarget when executors.LineColor == null => TransportLineColorFinished.ReasonPrefix + "UNAVAILABLE",
                    TransportLineDeleteTarget when executors.LineDelete == null => "TRANSPORT_LINE_DELETE_UNAVAILABLE",
                    TransportLineServiceTarget when executors.LineService == null => "TRANSPORT_LINE_SERVICE_UNAVAILABLE",
                    TransportVehicleSelectionTarget when executors.VehicleSelection == null => "TRANSPORT_VEHICLE_SELECTION_UNAVAILABLE",
                    ZonePaintTarget when executors.ZonePaint == null => "ZONE_PAINT_UNAVAILABLE",
                    RoadBuildTarget when executors.RoadBuild == null => "ROAD_BUILD_UNAVAILABLE",
                    RoadZoningTarget when executors.RoadZoning == null => "ROAD_ZONING_UNAVAILABLE",
                    BuildingBuildTarget when executors.BuildingBuild == null => "BUILDING_BUILD_UNAVAILABLE",
                    _ => null,
                };
                if (unavailable != null)
                {
                    FinishUnstarted(pending, unavailable);
                    return;
                }
                if (pending.Intent.Target is LoadTarget)
                {
                    loading = new TaskCompletionSource<Task<LoadReadyObservation?>>(TaskCreationOptions.RunContinuationsAsynchronously);
                    pending.PreparationWork = ObserveScheduledLoadAsync(pending, loading.Task);
                }
            }
            if (pending.Intent.Target is AutosaveSettingsChangeTarget) TryCommitAutosaveAtSafePoint(pending, executors.Autosave!);
            else if (pending.Intent.Target is SimulationSpeedTarget) TryCommitSimulationSpeedAtSafePoint(pending, executors.Simulation!);
            else if (pending.Intent.Target is SimulationAdvanceTarget) TryCommitSimulationAdvanceAtSafePoint(pending, executors.SimulationAdvance!);
            else if (pending.Intent.Target is MilestoneCloseTarget) TryCommitMilestoneCloseAtSafePoint(pending, executors.MilestoneClose!);
            else if (pending.Intent.Target is LandPurchaseTarget) TryCommitLandPurchaseAtSafePoint(pending, executors.LandPurchase!);
            else if (pending.Intent.Target is GameExitTarget) TryCommitGameExitAtSafePoint(pending, executors.GameExit!);
            else if (pending.Intent.Target is DevelopmentUnlockTarget) TryCommitDevelopmentUnlockAtSafePoint(pending, executors.DevelopmentUnlock!);
            else if (pending.Intent.Target is ObjectNameChangeTarget) TryCommitObjectNameAtSafePoint(pending, executors.ObjectName!);
            else if (pending.Intent.Target is BuildingServicePolicyTarget) TryCommitBuildingServicePolicyAtSafePoint(pending, executors.ServicePolicy!);
            else if (pending.Intent.Target is BuildingServiceDistrictTarget) TryCommitBuildingServiceDistrictAtSafePoint(pending, executors.ServiceDistrict!);
            else if (pending.Intent.Target is TransportLineFareTarget) TryCommitTransportLineFareAtSafePoint(pending, executors.LineFare!);
            else if (pending.Intent.Target is TransportLineVehicleCountTarget) TryCommitTransportLineVehicleCountAtSafePoint(pending, executors.LineVehicleCount!);
            else if (pending.Intent.Target is EconomyTaxTarget) TryCommitEconomyTaxAtSafePoint(pending, executors.EconomyTax!);
            else if (pending.Intent.Target is EconomyServiceFeeTarget) TryCommitEconomyServiceFeeAtSafePoint(pending, executors.EconomyServiceFee!);
            else if (pending.Intent.Target is ModActionTarget) TryCommitModActionAtSafePoint(pending, executors.ModAction!);
            else if (pending.Intent.Target is CityPolicyTarget) TryCommitCityPolicyAtSafePoint(pending, executors.CityPolicy!);
            else if (pending.Intent.Target is EconomyServiceBudgetTarget) TryCommitEconomyServiceBudgetAtSafePoint(pending, executors.EconomyServiceBudget!);
            else if (pending.Intent.Target is EconomyLoanTarget) TryCommitEconomyLoanAtSafePoint(pending, executors.EconomyLoan!);
            else if (pending.Intent.Target is TransportLineColorTarget) TryCommitTransportLineColorAtSafePoint(pending, executors.LineColor!);
            else if (pending.Intent.Target is TransportLineDeleteTarget) TryCommitTransportLineDeleteAtSafePoint(pending, executors.LineDelete!);
            else if (pending.Intent.Target is TransportLineServiceTarget) TryCommitTransportLineServiceAtSafePoint(pending, executors.LineService!);
            else if (pending.Intent.Target is TransportVehicleSelectionTarget) TryCommitTransportVehicleSelectionAtSafePoint(pending, executors.VehicleSelection!);
            else if (pending.Intent.Target is ZonePaintTarget) TryCommitZonePaintAtSafePoint(pending, executors.ZonePaint!);
            else if (pending.Intent.Target is RoadBuildTarget) TryCommitRoadBuildAtSafePoint(pending, executors.RoadBuild!);
            else if (pending.Intent.Target is RoadZoningTarget) TryCommitRoadZoningAtSafePoint(pending, executors.RoadZoning!);
            else if (pending.Intent.Target is BuildingBuildTarget) TryCommitBuildingBuildAtSafePoint(pending, executors.BuildingBuild!);
            else if (loading == null) TryCommitSaveAtSafePoint(pending.Intent.OperationId, executors.Save, pending);
            else
            {
                try
                {
                    loading.SetResult(executors.Load!((LoadTarget)pending.Intent.Target, () => RequireLoadPreparationCurrent(pending),
                        port => CommitScheduledLoad(pending, port)));
                }
                catch (Exception error) { loading.SetException(error); }
            }
        }

        private bool CanStartScheduled(Entry entry) => IsScheduledPreparationCurrent(entry) &&
            !entries.Values.Any(other => !ReferenceEquals(entry, other) && Fenced(other));

        private bool IsScheduledPreparationCurrent(Entry entry) => !stopping && complete && journal.IsHealthy &&
            entry.Intent.Source.SameScope(context.Read()) && grants.Allows(entry.Subject!, GrantScope.Control) && TaskSaveStillCurrent(entry);

        private void RequireLoadPreparationCurrent(Entry entry)
        {
            // This may run on an IO worker. The physical call still goes through the atomic native guard.
            lock (sync)
            {
                if (stopping) throw new OperationRejectedException("OWNER_STOPPED");
                if (!ReferenceEquals(scheduledOperation, entry) || entry.Started || entry.FinalWork != null ||
                    !complete || !journal.IsHealthy)
                    throw new OperationRejectedException("COMMIT_GUARD_REJECTED");
                if (!entry.Intent.Source.SameScope(context.Read())) throw new OperationRejectedException("LOAD_CONTEXT_CHANGED");
                if (!grants.Allows(entry.Subject!, GrantScope.Control)) throw new OperationRejectedException("COMMIT_GUARD_REJECTED");
            }
        }

        private bool CommitScheduledLoad(Entry entry, INativeLoadPort port)
        {
            lock (sync)
                return !stopping && ReferenceEquals(scheduledOperation, entry) && !entry.Started && entry.FinalWork == null &&
                    TryCommitAtSafePoint(entry.Intent.OperationId, port);
        }

        private async Task ObserveScheduledLoadAsync(Entry entry, Task<Task<LoadReadyObservation?>> completion)
        {
            LoadReadyObservation? ready = null;
            string? rejection = null;
            try
            {
                ready = await (await completion.ConfigureAwait(false)).ConfigureAwait(false);
                // Ready and native completion flow through independent continuations.
                if (ready != null && entry.Transition is { Submission: LoadSubmission.Submitted } transition)
                    await transition.NativeObservationCompletion.ConfigureAwait(false);
            }
            catch (OperationRejectedException error) { rejection = error.Code; }
            catch (Exception) { rejection = "LOAD_PREPARATION_UNAVAILABLE"; }
            lock (sync)
            {
                if (entry.FinalWork == null)
                {
                    if (entry.Transition == null)
                        FinishUnstarted(entry, rejection ?? "LOAD_PREPARATION_REJECTED",
                            rejection is "OWNER_STOPPED" or "COMMIT_GUARD_REJECTED" ? "cancelled" : "failed");
                    else
                    {
                        if (ready != null) entry.Transition.ObserveReady(ready);
                        if (rejection == "LOADED_PLAYTHROUGH_MISMATCH") entry.LoadReasonCode = rejection;
                        if (!entry.Transition.Read(context.Read()).HistoricalCompletionProven)
                            entry.Transition.EndObservation(LoadObservationEnd.Interrupted);
                        MarkVolatile(entry);
                        TryFinishObserved(entry);
                    }
                }
                if (ReferenceEquals(scheduledOperation, entry)) scheduledOperation = null;
            }
        }

        private void FinishUnstarted(Entry entry, string reason, string loadState = "failed")
        {
            entry.FinalWork = entry.Intent.Target is LoadTarget
                ? FinishAsync(entry, loadState, false, SubmissionKnowledge.NotSubmitted, reason)
                : FinishMutationAsync(entry, UnobservedMutation(entry, SubmissionKnowledge.NotSubmitted, reason));
        }
    }
}
