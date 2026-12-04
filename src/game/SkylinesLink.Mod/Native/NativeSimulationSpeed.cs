using System;
using System.Reflection;
using System.Threading.Tasks;
using Colossal.UI.Binding;
using Game;
using Game.SceneFlow;
using Game.Simulation;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Infrastructure.Runtime;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeSimulationSpeed
    {
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        private static readonly FieldInfo? HasFocus = typeof(TimeUISystem).GetField("m_HasFocus", PrivateInstance);
        private static readonly FieldInfo? ResumePending = typeof(TimeUISystem).GetField("m_UnpausedBeforeForcedPause", PrivateInstance);
        private static readonly FieldInfo? SimulationLoading = typeof(SimulationSystem).GetField("m_IsLoading", PrivateInstance);
        private static readonly FieldInfo? SpeedMode = typeof(TimeUISystem).GetField("m_SimulationSpeedModeBarrierBinding", PrivateInstance);

        internal static SimulationProgressPoint? Observe(UpdateSystem update, WorldContextSnapshot scope)
        {
            if (scope.State != "ready" || NativeMenuBindings.ReadyManager(scope) == null ||
                update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update)) return null;
            var simulation = ProgressSource(world);
            if (simulation == null) return null;
            int? renderedFrames;
            try { renderedFrames = UnityEngine.Time.renderedFrameCount; }
            catch (Exception) { renderedFrames = null; }
            return new SimulationProgressPoint(simulation.frameIndex, simulation.selectedSpeed, renderedFrames, ProcessResources.ReadCpuTimeTicks());
        }

        internal static float? ObserveSelectedSpeed(World world)
        {
            float? speed = ProgressSource(world)?.selectedSpeed;
            return speed is float value && value >= 0 && !float.IsInfinity(value) ? value : (float?)null;
        }

        private static SimulationSystem? ProgressSource(World world)
        {
            var simulation = world.GetExistingSystemManaged<SimulationSystem>();
            return simulation != null && SimulationLoading?.GetValue(simulation) is false ? simulation : null;
        }

        internal static async Task<SimulationSpeedFinished> ApplyAsync(UpdateSystem update, string operationId,
            WorldContextSnapshot scope, SimulationSpeedTarget target, Action<Action> applyIfCurrent)
        {
            var manager = scope.State == "ready" ? NativeMenuBindings.ReadyManager(scope) : null;
            if (manager == null) return NotSubmitted("SIMULATION_CONTEXT_UNAVAILABLE");
            bool invoked = false;
            try
            {
                return await NativeSaveLoadQueue.RunAsync(() => Task.FromResult(ApplyInQueue()),
                    _ => NotSubmitted("SIMULATION_SAVE_LOAD_BARRIER")).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return invoked ? new SimulationSpeedFinished(operationId, SubmissionKnowledge.Submitted, "SIMULATION_READBACK_UNCONFIRMED")
                    : NotSubmitted("SIMULATION_BINDING_UNAVAILABLE");
            }

            SimulationSpeedFinished ApplyInQueue()
            {
                var reason = Resolve(update, scope, manager, target.Speed, target.Speed == 0, out var controls);
                if (reason != null) return NotSubmitted(reason);
                applyIfCurrent(() => { invoked = true; controls!.Select(); });
                if (!invoked) return NotSubmitted("SIMULATION_COMMIT_GUARD_REJECTED");
                return controls!.Simulation.selectedSpeed == target.Speed
                    ? new SimulationSpeedFinished(operationId, SubmissionKnowledge.Submitted, "SIMULATION_SELECTED_SPEED_VERIFIED", target.Speed)
                    : new SimulationSpeedFinished(operationId, SubmissionKnowledge.Submitted, "SIMULATION_READBACK_UNCONFIRMED");
            }

            SimulationSpeedFinished NotSubmitted(string reason) => new SimulationSpeedFinished(operationId, SubmissionKnowledge.NotSubmitted, reason);
        }

        internal static string? Resolve(UpdateSystem update, WorldContextSnapshot scope, GameManager manager,
            int speed, bool needsPause, out TimeControl? controls)
        {
            controls = null;
            if (!ReferenceEquals(manager, NativeMenuBindings.ReadyManager(scope)) || update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update)) return "SIMULATION_CONTEXT_UNAVAILABLE";
            var time = world.GetExistingSystemManaged<TimeUISystem>();
            var simulation = world.GetExistingSystemManaged<SimulationSystem>();
            var screen = world.GetExistingSystemManaged<GameScreenUISystem>();
            var milestone = NativeMilestones.PendingBinding(world);
            var bindings = manager.userInterface?.bindings.bindings;
            if (time == null || simulation == null || screen == null || milestone == null || bindings == null)
                return "SIMULATION_BINDING_UNAVAILABLE";

            EventBinding<bool>? barrier = null;
            TriggerBinding<bool>? pause = null;
            TriggerBinding<int>? select = null;
            foreach (var candidate in bindings)
            {
                if (candidate is not BindingBase binding || binding.group != "time") continue;
                if (binding.name == "simulationPausedBarrier")
                {
                    if (barrier != null || binding is not EventBinding<bool> actual) return "SIMULATION_BINDING_UNAVAILABLE";
                    barrier = actual;
                }
                else if (binding.name == "setSimulationPaused" && needsPause)
                {
                    if (pause != null || binding is not TriggerBinding<bool> actual) return "SIMULATION_BINDING_UNAVAILABLE";
                    pause = actual;
                }
                else if (binding.name == "setSimulationSpeed" && speed > 0)
                {
                    if (select != null || binding is not TriggerBinding<int> actual) return "SIMULATION_BINDING_UNAVAILABLE";
                    select = actual;
                }
            }

            var stop = Callback(pause, time, "SetSimulationPaused");
            var start = Callback(select, time, "SetSimulationSpeed");
            var speedMode = SpeedMode?.GetValue(time) as EventBinding<bool>;
            if (barrier?.attached != true || SpeedMode != null && speedMode?.attached != true ||
                needsPause && stop == null || speed > 0 && start == null)
                return "SIMULATION_BINDING_UNAVAILABLE";
            controls = new TimeControl(time, simulation, screen, milestone, barrier, speedMode, select, pause, start, stop, speed);
            return controls.CheckBarrier();
        }

        private static Action<T>? Callback<T>(TriggerBinding<T>? binding, TimeUISystem time, string method) =>
            binding?.attached == true && binding.active && TriggerCallback<T>.Field?.GetValue(binding) is Action<T> action &&
            ReferenceEquals(action.Target, time) && action.Method.DeclaringType == typeof(TimeUISystem) && action.Method.Name == method ? action : null;

        internal sealed class TimeControl
        {
            private readonly TimeUISystem time;
            private readonly GameScreenUISystem screen;
            private readonly ValueBinding<Entity> milestone;
            private readonly EventBinding<bool> barrier;
            private readonly EventBinding<bool>? speedMode;
            private readonly TriggerBinding<int>? select;
            private readonly TriggerBinding<bool>? pause;
            private readonly Action<int>? start;
            private readonly Action<bool>? stop;
            private readonly int speed;

            internal TimeControl(TimeUISystem time, SimulationSystem simulation, GameScreenUISystem screen,
                ValueBinding<Entity> milestone, EventBinding<bool> barrier, EventBinding<bool>? speedMode,
                TriggerBinding<int>? select, TriggerBinding<bool>? pause, Action<int>? start, Action<bool>? stop, int speed)
            { this.time = time; Simulation = simulation; this.screen = screen; this.milestone = milestone;
                this.barrier = barrier; this.speedMode = speedMode; this.select = select; this.pause = pause;
                this.start = start; this.stop = stop; this.speed = speed; }

            internal SimulationSystem Simulation { get; }

            internal string? CheckBarrier()
            {
                if (!milestone.attached || !barrier.attached || speedMode is { attached: false } ||
                    select != null && (!select.attached || !select.active) ||
                    pause != null && (!pause.attached || !pause.active) || HasFocus?.GetValue(time) is not bool focused ||
                    ResumePending?.GetValue(time) is not bool resuming || SimulationLoading?.GetValue(Simulation) is not bool loading)
                    return "SIMULATION_BINDING_UNAVAILABLE";
                if (loading) return "SIMULATION_SAVE_LOAD_BARRIER";
                if (screen.isMenuActive) return "SIMULATION_MENU_BARRIER";
                if (milestone.value != Entity.Null) return "SIMULATION_MILESTONE_PENDING";
                if (!focused) return "SIMULATION_FOCUS_BLOCKED";
                if (speedMode is { observerCount: > 0 }) return "SIMULATION_PLAYER_TAKEOVER";
                return barrier.observerCount != 0 || resuming ? "SIMULATION_PAUSE_BARRIER" : null;
            }

            internal void Select()
            {
                if (speed == 0) Pause();
                else start!(speed == 1 ? 0 : speed == 2 ? 1 : 2);
            }

            internal void Pause() => stop!(true);
        }

        private static class TriggerCallback<T>
        {
            internal static readonly FieldInfo? Field = typeof(TriggerBinding<T>).GetField("m_Callback", PrivateInstance);
        }
    }
}
