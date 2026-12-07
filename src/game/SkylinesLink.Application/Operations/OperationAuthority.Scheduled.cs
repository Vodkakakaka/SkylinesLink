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

        public void AdvanceScheduledOperation(LocalSaveExecutor save, SavedGameLoadExecutor? load = null,
            AutosaveSettingsExecutor? autosave = null, SaveOverwriteRecoveryExecutor? recover = null,
            SimulationSpeedExecutor? simulation = null, SimulationAdvanceExecutor? simulationAdvance = null,
            MilestoneCloseExecutor? milestoneClose = null, DevelopmentUnlockExecutor? developmentUnlock = null,
            LandPurchaseExecutor? landPurchase = null, GameExitExecutor? gameExit = null, ObjectNameChangeExecutor? objectName = null,
            ZonePaintExecutor? zonePaint = null, RoadBuildExecutor? roadBuild = null, BuildingBuildExecutor? buildingBuild = null,
            RoadZoningExecutor? roadZoning = null, BuildingServicePolicyExecutor? servicePolicy = null,
            BuildingServiceDistrictExecutor? serviceDistrict = null, TransportLineFareExecutor? lineFare = null,
            TransportVehicleSelectionExecutor? vehicleSelection = null, TransportLineServiceExecutor? lineService = null,
            TransportLineVehicleCountExecutor? lineVehicleCount = null)
        {
            if (recover != null) AdvanceSaveRecovery(recover);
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
                if (pending.Intent.Target is AutosaveSettingsChangeTarget && autosave == null)
                {
                    FinishUnstarted(pending, "SETTINGS_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is LoadTarget)
                {
                    if (load == null) { FinishUnstarted(pending, "LOAD_UNAVAILABLE"); return; }
                    loading = new TaskCompletionSource<Task<LoadReadyObservation?>>(TaskCreationOptions.RunContinuationsAsynchronously);
                    pending.PreparationWork = ObserveScheduledLoadAsync(pending, loading.Task);
                }
                if (pending.Intent.Target is SimulationSpeedTarget && simulation == null)
                {
                    FinishUnstarted(pending, "SIMULATION_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is SimulationAdvanceTarget && simulationAdvance == null)
                {
                    FinishUnstarted(pending, "SIMULATION_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is MilestoneCloseTarget && milestoneClose == null)
                {
                    FinishUnstarted(pending, "MILESTONE_CLOSE_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is LandPurchaseTarget && landPurchase == null)
                {
                    FinishUnstarted(pending, "LAND_PURCHASE_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is GameExitTarget && gameExit == null)
                {
                    FinishUnstarted(pending, "GAME_EXIT_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is DevelopmentUnlockTarget && developmentUnlock == null)
                {
                    FinishUnstarted(pending, "DEVELOPMENT_UNLOCK_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is ObjectNameChangeTarget && objectName == null)
                {
                    FinishUnstarted(pending, "OBJECT_NAME_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is BuildingServicePolicyTarget && servicePolicy == null)
                {
                    FinishUnstarted(pending, "SERVICE_POLICY_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is BuildingServiceDistrictTarget && serviceDistrict == null)
                {
                    FinishUnstarted(pending, "SERVICE_DISTRICT_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is TransportLineFareTarget && lineFare == null)
                {
                    FinishUnstarted(pending, "TRANSPORT_FARE_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is TransportLineVehicleCountTarget && lineVehicleCount == null)
                {
                    FinishUnstarted(pending, "TRANSPORT_LINE_VEHICLE_COUNT_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is TransportLineServiceTarget && lineService == null)
                {
                    FinishUnstarted(pending, "TRANSPORT_LINE_SERVICE_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is TransportVehicleSelectionTarget && vehicleSelection == null)
                {
                    FinishUnstarted(pending, "TRANSPORT_VEHICLE_SELECTION_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is ZonePaintTarget && zonePaint == null)
                {
                    FinishUnstarted(pending, "ZONE_PAINT_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is RoadBuildTarget && roadBuild == null)
                {
                    FinishUnstarted(pending, "ROAD_BUILD_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is RoadZoningTarget && roadZoning == null)
                {
                    FinishUnstarted(pending, "ROAD_ZONING_UNAVAILABLE");
                    return;
                }
                if (pending.Intent.Target is BuildingBuildTarget && buildingBuild == null)
                {
                    FinishUnstarted(pending, "BUILDING_BUILD_UNAVAILABLE");
                    return;
                }
            }
            if (pending.Intent.Target is AutosaveSettingsChangeTarget) TryCommitAutosaveAtSafePoint(pending, autosave!);
            else if (pending.Intent.Target is SimulationSpeedTarget) TryCommitSimulationSpeedAtSafePoint(pending, simulation!);
            else if (pending.Intent.Target is SimulationAdvanceTarget) TryCommitSimulationAdvanceAtSafePoint(pending, simulationAdvance!);
            else if (pending.Intent.Target is MilestoneCloseTarget) TryCommitMilestoneCloseAtSafePoint(pending, milestoneClose!);
            else if (pending.Intent.Target is LandPurchaseTarget) TryCommitLandPurchaseAtSafePoint(pending, landPurchase!);
            else if (pending.Intent.Target is GameExitTarget) TryCommitGameExitAtSafePoint(pending, gameExit!);
            else if (pending.Intent.Target is DevelopmentUnlockTarget) TryCommitDevelopmentUnlockAtSafePoint(pending, developmentUnlock!);
            else if (pending.Intent.Target is ObjectNameChangeTarget) TryCommitObjectNameAtSafePoint(pending, objectName!);
            else if (pending.Intent.Target is BuildingServicePolicyTarget) TryCommitBuildingServicePolicyAtSafePoint(pending, servicePolicy!);
            else if (pending.Intent.Target is BuildingServiceDistrictTarget) TryCommitBuildingServiceDistrictAtSafePoint(pending, serviceDistrict!);
            else if (pending.Intent.Target is TransportLineFareTarget) TryCommitTransportLineFareAtSafePoint(pending, lineFare!);
            else if (pending.Intent.Target is TransportLineVehicleCountTarget) TryCommitTransportLineVehicleCountAtSafePoint(pending, lineVehicleCount!);
            else if (pending.Intent.Target is TransportLineServiceTarget) TryCommitTransportLineServiceAtSafePoint(pending, lineService!);
            else if (pending.Intent.Target is TransportVehicleSelectionTarget) TryCommitTransportVehicleSelectionAtSafePoint(pending, vehicleSelection!);
            else if (pending.Intent.Target is ZonePaintTarget) TryCommitZonePaintAtSafePoint(pending, zonePaint!);
            else if (pending.Intent.Target is RoadBuildTarget) TryCommitRoadBuildAtSafePoint(pending, roadBuild!);
            else if (pending.Intent.Target is RoadZoningTarget) TryCommitRoadZoningAtSafePoint(pending, roadZoning!);
            else if (pending.Intent.Target is BuildingBuildTarget) TryCommitBuildingBuildAtSafePoint(pending, buildingBuild!);
            else if (loading == null) TryCommitSaveAtSafePoint(pending.Intent.OperationId, save, pending);
            else
            {
                try
                {
                    loading.SetResult(load!((LoadTarget)pending.Intent.Target, () => RequireLoadPreparationCurrent(pending),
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
