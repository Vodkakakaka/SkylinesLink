using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Game;
using Game.SceneFlow;
using Game.Simulation;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeSimulationAdvance
    {
        private readonly UpdateSystem update;
        private Attempt? active;

        internal NativeSimulationAdvance(UpdateSystem update) => this.update = update;

        internal Task<SimulationAdvanceFinished> RunAsync(string operationId, WorldContextSnapshot scope,
            SimulationAdvanceTarget target, Func<Action, bool> enterBatch)
        {
            if (!NativeGameBuild.SupportsSimulationBatches(typeof(SimulationSystem).Module.ModuleVersionId))
                return Refuse("SIMULATION_BATCH_UNSUPPORTED");
            if (active != null) return Refuse("SIMULATION_ADVANCE_BUSY");
            if (scope.State != "ready" || NativeMenuBindings.ReadyManager(scope) is not { } manager)
                return Refuse("SIMULATION_CONTEXT_UNAVAILABLE");
            var reason = NativeSimulationSpeed.Resolve(update, scope, manager, target.Speed, needsPause: true, out var controls);
            if (reason != null) return Refuse(reason);
            if (controls!.Simulation.selectedSpeed != 0) return Refuse("SIMULATION_PLAYER_RUNNING");

            var world = update.World;
            var before = world.GetExistingSystemManaged<SimulationAdvanceBeforeBatch>();
            if (before == null)
            {
                update.UpdateBefore<SimulationAdvanceBeforeBatch, SimulationSystem>(SystemUpdatePhase.LateUpdate);
                before = world.GetExistingSystemManaged<SimulationAdvanceBeforeBatch>();
                before.Registered = true;
            }
            var after = world.GetExistingSystemManaged<SimulationAdvanceAfterBatch>();
            if (after == null)
            {
                update.UpdateAfter<SimulationAdvanceAfterBatch, SimulationSystem>(SystemUpdatePhase.LateUpdate);
                after = world.GetExistingSystemManaged<SimulationAdvanceAfterBatch>();
                after.Registered = true;
            }
            if (!before.Registered || !after.Registered || before.Active != null || after.Active != null)
                return Refuse("SIMULATION_BATCH_UNAVAILABLE");
            var attempt = new Attempt(this, operationId, scope, target, manager, controls, enterBatch, before, after);
            active = before.Active = after.Active = attempt;
            try { before.Enabled = after.Enabled = true; }
            catch (Exception) { attempt.Stop(SimulationAdvanceFinished.Unverified); }
            return attempt.Completion;

            Task<SimulationAdvanceFinished> Refuse(string code) =>
                Task.FromResult(new SimulationAdvanceFinished(operationId, SubmissionKnowledge.NotSubmitted, code));
        }

        internal void ObserveScope(WorldContextTracker? tracker)
        {
            var attempt = active;
            if (attempt == null) return;
            var current = tracker?.Read();
            if (current == null || current.State != "ready" ||
                current.InstanceId != attempt.Scope.InstanceId || current.Generation != attempt.Scope.Generation)
                attempt.ScopeLost();
        }

        internal bool Stop()
        {
            active?.Stop(SimulationAdvanceFinished.Cancelled);
            return active == null;
        }

        internal sealed class Attempt
        {
            private readonly NativeSimulationAdvance owner;
            private readonly string operationId;
            private readonly SimulationAdvanceTarget target;
            private readonly GameManager manager;
            private readonly NativeSimulationSpeed.TimeControl controls;
            private readonly Func<Action, bool> enterBatch;
            private readonly Action openBatch;
            private readonly SimulationAdvanceBeforeBatch before;
            private readonly SimulationAdvanceAfterBatch after;
            private readonly SimulationAdvanceWindow window;
            private readonly TaskCompletionSource<SimulationAdvanceFinished> completion =
                new TaskCompletionSource<SimulationAdvanceFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
            private bool submitted, batchOpen;
            private string? stopAfterBatch;

            internal Attempt(NativeSimulationAdvance owner, string operationId, WorldContextSnapshot scope,
                SimulationAdvanceTarget target, GameManager manager, NativeSimulationSpeed.TimeControl controls, Func<Action, bool> enterBatch,
                SimulationAdvanceBeforeBatch before, SimulationAdvanceAfterBatch after)
            {
                this.owner = owner; this.operationId = operationId; Scope = scope; this.target = target; this.manager = manager;
                this.controls = controls; this.enterBatch = enterBatch; this.before = before; this.after = after;
                window = new SimulationAdvanceWindow(target, controls.Simulation.frameIndex, Stopwatch.GetTimestamp());
                openBatch = OpenBatch;
            }

            internal WorldContextSnapshot Scope { get; }
            internal Task<SimulationAdvanceFinished> Completion => completion.Task;

            internal void Before()
            {
                try
                {
                    if (batchOpen)
                    {
                        Stop(SimulationAdvanceFinished.Unverified);
                        return;
                    }
                    var reason = !ReferenceEquals(NativeMenuBindings.ReadyManager(Scope), manager) ? "SIMULATION_CONTEXT_UNAVAILABLE" :
                        controls.CheckBarrier();
                    if (reason == null && !Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted)
                        reason = "SIMULATION_SAVE_LOAD_BARRIER";
                    if (reason == null && controls.Simulation.selectedSpeed != 0)
                        reason = "SIMULATION_PLAYER_TAKEOVER";
                    reason ??= window.CheckBeforeBatch(controls.Simulation.frameIndex, Stopwatch.GetTimestamp());
                    if (reason != null) { Finish(reason); return; }
                    if (!enterBatch(openBatch)) { Finish(SimulationAdvanceFinished.Cancelled); return; }
                    if (controls.Simulation.selectedSpeed != target.Speed) stopAfterBatch = SimulationAdvanceFinished.Unverified;
                }
                catch (Exception)
                {
                    if (batchOpen) stopAfterBatch = SimulationAdvanceFinished.Unverified;
                    else Finish(SimulationAdvanceFinished.Unverified);
                }
            }

            private void OpenBatch()
            {
                submitted = batchOpen = true;
                controls.Select();
            }

            internal void After()
            {
                if (!batchOpen) return;
                try
                {
                    var simulation = controls.Simulation;
                    if (!ReferenceEquals(NativeMenuBindings.ReadyManager(Scope), manager) || simulation.World is not { IsCreated: true })
                    { ScopeLost(); return; }
                    string? reason = stopAfterBatch;
                    if (simulation.selectedSpeed == target.Speed)
                    {
                        controls.Pause();
                        if (simulation.selectedSpeed == target.Speed)
                        {
                            stopAfterBatch = SimulationAdvanceFinished.Unverified;
                            return;
                        }
                        if (simulation.selectedSpeed != 0) reason = "SIMULATION_PLAYER_TAKEOVER";
                    }
                    // An externally selected pause also ends this operation.
                    else reason ??= "SIMULATION_PLAYER_TAKEOVER";

                    batchOpen = false;
                    if (!window.CompleteBatch(simulation.frameIndex)) Finish(SimulationAdvanceFinished.Unverified);
                    else
                    {
                        reason ??= window.CheckBeforeBatch(simulation.frameIndex, Stopwatch.GetTimestamp());
                        if (reason != null) Finish(reason);
                    }
                }
                catch (Exception) { stopAfterBatch = SimulationAdvanceFinished.Unverified; }
            }

            internal void Stop(string reason)
            {
                if (batchOpen) { stopAfterBatch = reason; After(); }
                else Finish(reason);
            }

            internal void WorldDestroyed() => Finish(batchOpen ? SimulationAdvanceFinished.Unverified :
                "SIMULATION_CONTEXT_UNAVAILABLE", destroyed: true);

            internal void ScopeLost() => Finish(batchOpen ? SimulationAdvanceFinished.Unverified : "SIMULATION_CONTEXT_UNAVAILABLE");

            private void Finish(string reason, bool destroyed = false)
            {
                if (!ReferenceEquals(owner.active, this)) return;
                owner.active = null;
                before.Active = after.Active = null;
                var submittedState = submitted ? SubmissionKnowledge.Submitted : SubmissionKnowledge.NotSubmitted;
                try { if (!destroyed) before.Enabled = after.Enabled = false; }
                finally
                {
                    completion.TrySetResult(new SimulationAdvanceFinished(operationId, submittedState, reason,
                        submitted ? window.EvidenceAt(Stopwatch.GetTimestamp()) : null));
                }
            }
        }
    }

    [DisableAutoCreation]
    public sealed partial class SimulationAdvanceBeforeBatch : GameSystemBase
    {
        internal bool Registered;
        internal NativeSimulationAdvance.Attempt? Active;
        protected override void OnCreate() { base.OnCreate(); Enabled = false; }
        protected override void OnUpdate() => Active?.Before();
        protected override void OnDestroy() { Active?.WorldDestroyed(); base.OnDestroy(); }
    }

    [DisableAutoCreation]
    public sealed partial class SimulationAdvanceAfterBatch : GameSystemBase
    {
        internal bool Registered;
        internal NativeSimulationAdvance.Attempt? Active;
        protected override void OnCreate() { base.OnCreate(); Enabled = false; }
        protected override void OnUpdate() => Active?.After();
        protected override void OnDestroy() { Active?.WorldDestroyed(); base.OnDestroy(); }
    }
}
