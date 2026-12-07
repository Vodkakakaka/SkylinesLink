using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using Game;
using Game.SceneFlow;
using Game.UI;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Operations;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeObjectNameChanges
    {
        private const string Unconfirmed = "OBJECT_NAME_UNCONFIRMED";
        private static readonly FieldInfo? BarrierField = typeof(NameSystem).GetField("m_EndFrameBarrier",
            BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        private readonly UpdateSystem update;
        private Attempt? active;

        internal NativeObjectNameChanges(UpdateSystem update) => this.update = update;

        internal Task<ObjectNameChangeFinished> RunAsync(string operationId, WorldContextSnapshot scope,
            ObjectNameChangeTarget change, Action<Action> applyIfCurrent)
        {
            if (!NativeEndFrame.Supported) return Reject("OBJECT_NAME_UNSUPPORTED");
            if (active != null) return Reject("OBJECT_NAME_BUSY");
            if (NativeMenuBindings.ReadyManager(scope) is not { } manager ||
                update.World is not { IsCreated: true } world || !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update))
                return Reject("OBJECT_NAME_CONTEXT_UNAVAILABLE");
            if (world.GetExistingSystemManaged<GameScreenUISystem>()?.activeScreen != GameScreenUISystem.GameScreen.Main ||
                manager.userInterface?.overlayBindings?.currentlyActiveScreen != OverlayScreen.None)
                return Reject("OBJECT_NAME_UI_BARRIER");
            if (!Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted)
                return Reject("OBJECT_NAME_SAVE_LOAD_BUSY");

            var requested = new Entity { Index = change.RequestedIndex, Version = change.RequestedVersion };
            var target = new Entity { Index = change.TargetIndex, Version = change.TargetVersion };
            var entities = world.EntityManager;
            var resolution = NativeObjectNames.Resolve(entities, requested);
            if (resolution.Failure != null) return Reject(resolution.Failure);
            if (resolution.Target != target) return Reject("OBJECT_NAME_TARGET_CHANGED");
            if (world.GetExistingSystemManaged<NameSystem>() is not { Enabled: true } names ||
                world.GetExistingSystemManaged<SelectedInfoUISystem>() is not { Enabled: true } info ||
                BarrierField?.GetValue(names) is not EndFrameBarrier barrier ||
                NativeEndFrame.OpenQueueClock(world, barrier) is not Stopwatch clock)
                return Reject("OBJECT_NAME_QUEUE_UNAVAILABLE");

            var current = ReadMatching(entities, names, target, change.Name);
            if (current != null)
                return Task.FromResult(new ObjectNameChangeFinished(operationId, SubmissionKnowledge.NotSubmitted,
                    "OBJECT_NAME_UNCHANGED", current));

            // The setter handles one controller redirect. A road segment's aggregate is
            // supplied explicitly, while a vehicle's original entity is passed unchanged.
            Entity setterTarget = resolution.Type == "street" ? target : requested;
            var frame = new NativeFrameProgress(clock);
            if (NativeEndFrame.PendingCount(world, barrier) is not int before)
                return Reject("OBJECT_NAME_QUEUE_UNAVAILABLE");
            bool invoked = false;
            bool queued = false;
            try
            {
                applyIfCurrent(() => {
                    invoked = true;
                    names.SetCustomName(setterTarget, change.Name!);
                    queued = NativeEndFrame.PendingCount(world, barrier) == (long)before + 1;
                    info.RequestUpdate();
                });
            }
            catch (Exception)
            {
                // An already queued name still has its own playback and readback.
                if (!queued) return invoked ? Task.FromResult(Unobserved(operationId)) : Reject("OBJECT_NAME_COMMIT_GUARD_REJECTED");
            }
            if (!invoked) return Reject("OBJECT_NAME_COMMIT_GUARD_REJECTED");
            if (!queued) return Task.FromResult(Unobserved(operationId));
            active = new Attempt(operationId, scope, world, manager, names, barrier, requested, target, change.Name, frame);
            return active.Completion.Task;

            Task<ObjectNameChangeFinished> Reject(string reason) =>
                Task.FromResult(new ObjectNameChangeFinished(operationId, SubmissionKnowledge.NotSubmitted, reason));
        }

        internal void Observe(WorldContextTracker? context)
        {
            var attempt = active;
            if (attempt == null) return;
            var scope = context?.Read();
            if (scope == null || scope.InstanceId != attempt.Scope.InstanceId || scope.Generation != attempt.Scope.Generation || !attempt.World.IsCreated ||
                !ReferenceEquals(NativeMenuBindings.ReadyManager(scope), attempt.Manager)) { Stop(); return; }

            try
            {
                if (!ReferenceEquals(attempt.World.GetExistingSystemManaged<EndFrameBarrier>(), attempt.Barrier) ||
                    !ReferenceEquals(attempt.World.GetExistingSystemManaged<NameSystem>(), attempt.Names)) { Stop(); return; }
                bool expired = Stopwatch.GetTimestamp() - attempt.StartedAt >= 2 * Stopwatch.Frequency;
                if (attempt.Frame.HasAdvanced())
                {
                    // Observe this name after the frame boundary. Other systems
                    // can already have queued work for the current frame.
                    var entities = attempt.World.EntityManager;
                    var resolution = NativeObjectNames.Resolve(entities, attempt.Requested);
                    var evidence = resolution.Failure == null && resolution.Target == attempt.Target
                        ? ReadMatching(entities, attempt.Names, attempt.Target, attempt.Desired) : null;
                    if (evidence != null || expired && NativeEndFrame.PendingCount(attempt.World, attempt.Barrier) == 0)
                    {
                        Finish(new ObjectNameChangeFinished(attempt.OperationId, SubmissionKnowledge.Submitted,
                            evidence == null ? Unconfirmed : "OBJECT_NAME_VERIFIED", evidence));
                        return;
                    }
                }
                if (expired) Stop();
            }
            catch (Exception) { Stop(); }
        }

        internal void Stop()
        {
            if (active is { } attempt) Finish(Unobserved(attempt.OperationId));
        }

        private void Finish(ObjectNameChangeFinished receipt)
        {
            var attempt = active;
            active = null;
            attempt?.Completion.TrySetResult(receipt);
        }

        private static ObjectNameChangeFinished Unobserved(string id) =>
            new ObjectNameChangeFinished(id, SubmissionKnowledge.Unknown, Unconfirmed);

        private static ObjectNameReadback? ReadMatching(EntityManager entities, NameSystem names, Entity target, string? desired)
        {
            bool hasName = names.TryGetCustomName(target, out var observed);
            if (hasName != (desired != null) || hasName && observed != desired || entities.HasComponent<CustomName>(target) != hasName)
                return null;
            var label = NativeTextFact.Read(() => names.GetRenderedLabelName(target), 128);
            return label.Value == null || hasName && label.Value != observed ? null :
                new ObjectNameReadback(hasName ? observed : null, label.Value);
        }

        private sealed class Attempt
        {
            internal Attempt(string operationId, WorldContextSnapshot scope, World world, GameManager manager, NameSystem names,
                EndFrameBarrier barrier, Entity requested, Entity target, string? desired, NativeFrameProgress frame)
            {
                OperationId = operationId; Scope = scope; World = world; Manager = manager; Names = names;
                Barrier = barrier; Requested = requested; Target = target; Desired = desired; Frame = frame;
            }

            internal readonly string OperationId;
            internal readonly WorldContextSnapshot Scope;
            internal readonly World World;
            internal readonly GameManager Manager;
            internal readonly NameSystem Names;
            internal readonly EndFrameBarrier Barrier;
            internal readonly Entity Requested, Target;
            internal readonly string? Desired;
            internal readonly NativeFrameProgress Frame;
            internal readonly long StartedAt = Stopwatch.GetTimestamp();
            internal readonly TaskCompletionSource<ObjectNameChangeFinished> Completion =
                new TaskCompletionSource<ObjectNameChangeFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
