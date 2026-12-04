using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using Game;
using Game.City;
using Game.Common;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeDevelopmentUnlock
    {
        private const string Unconfirmed = "DEVELOPMENT_UNLOCK_UNCONFIRMED";
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        private static readonly FieldInfo? BarrierField = typeof(DevTreeSystem).GetField("m_EndFrameBarrier", PrivateInstance);
        private readonly UpdateSystem update;
        private Attempt? active;

        internal NativeDevelopmentUnlock(UpdateSystem update) => this.update = update;

        internal Task<DevelopmentUnlockFinished> RunAsync(string operationId, WorldContextSnapshot scope,
            DevelopmentUnlockTarget target, Action<Action> applyIfCurrent)
        {
            if (!NativeEndFrame.Supported)
                return Reject("DEVELOPMENT_UNLOCK_UNSUPPORTED");
            if (active != null) return Reject("DEVELOPMENT_UNLOCK_BUSY");
            if (NativeMenuBindings.ReadyManager(scope) is not { } manager || update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update)) return Reject("DEVELOPMENT_CONTEXT_UNAVAILABLE");
            if (world.GetExistingSystemManaged<GameScreenUISystem>()?.activeScreen != GameScreenUISystem.GameScreen.Main ||
                manager.userInterface?.overlayBindings?.currentlyActiveScreen != OverlayScreen.None ||
                NativeMilestones.PendingBinding(world)?.value != Entity.Null ||
                !Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted) return Reject("DEVELOPMENT_UI_BARRIER");

            var tree = world.GetExistingSystemManaged<DevTreeSystem>();
            var city = world.GetExistingSystemManaged<CitySystem>();
            var prefabs = world.GetExistingSystemManaged<PrefabSystem>();
            if (tree == null || city == null || prefabs == null || world.GetExistingSystemManaged<UnlockSystem>()?.Enabled != true ||
                BarrierField?.GetValue(tree) is not EndFrameBarrier barrier ||
                NativeEndFrame.OpenQueueClock(world, barrier) is not Stopwatch clock) return Reject("DEVELOPMENT_QUEUE_UNAVAILABLE");

            var entities = world.EntityManager;
            var entity = new Entity { Index = target.EntityIndex, Version = target.EntityVersion };
            if (!entities.Exists(city.City) || !entities.Exists(entity) || !entities.HasComponent<DevTreeNodeData>(entity) ||
                !entities.HasComponent<PrefabData>(entity) || !entities.IsComponentEnabled<PrefabData>(entity) ||
                entities.HasComponent<Temp>(entity) || entities.HasComponent<Deleted>(entity) || entities.HasComponent<Disabled>(entity))
                return Reject("DEVELOPMENT_TARGET_CHANGED");

            var before = NativeDevelopmentNodes.ReadPoints(entities, city.City, tree);
            entities.CompleteDependencyBeforeRO<Locked>();
            var node = NativeDevelopmentNodes.CaptureNode(entity, entities, prefabs, tree.GetComponentLookup<Locked>(true), before);
            if (node.PointCost != target.ExpectedPointCost) return Reject("DEVELOPMENT_COST_CHANGED");
            if (node.Availability != "eligible" || !before.HasValue) return Reject("DEVELOPMENT_NOT_ELIGIBLE");

            bool invoked = false;
            if (NativeEndFrame.PendingCount(world, barrier) is not int previousBuffers)
                return Reject("DEVELOPMENT_QUEUE_UNAVAILABLE");
            var frame = new NativeFrameProgress(clock);
            DevelopmentPointReadback? points = null;
            try
            {
                applyIfCurrent(() => {
                    invoked = true;
                    try { tree.Purchase(entity); }
                    finally
                    {
                        var after = NativeDevelopmentNodes.ReadPoints(entities, city.City, tree);
                        if (after.HasValue) points = new DevelopmentPointReadback(before.Value, after.Value);
                    }
                });
                if (!invoked) return Reject("DEVELOPMENT_COMMIT_GUARD_REJECTED");
                if (points?.Spent != target.ExpectedPointCost || NativeEndFrame.PendingCount(world, barrier) != (long)previousBuffers + 1)
                    return Task.FromResult(new DevelopmentUnlockFinished(operationId, SubmissionKnowledge.Unknown, Unconfirmed, points));

                active = new Attempt(operationId, scope, manager, world, barrier, entity, points!.Value, frame);
                return active.Completion.Task;
            }
            catch (Exception)
            {
                return invoked ? Task.FromResult(new DevelopmentUnlockFinished(operationId, SubmissionKnowledge.Unknown, Unconfirmed, points))
                    : Reject("DEVELOPMENT_COMMIT_GUARD_REJECTED");
            }

            Task<DevelopmentUnlockFinished> Reject(string code) => Task.FromResult(new DevelopmentUnlockFinished(operationId,
                SubmissionKnowledge.NotSubmitted, code));
        }

        internal void Observe(WorldContextTracker? context)
        {
            var attempt = active;
            if (attempt == null) return;
            var current = context?.Read();
            if (current == null || current.InstanceId != attempt.Scope.InstanceId || current.Generation != attempt.Scope.Generation ||
                !attempt.World.IsCreated || !ReferenceEquals(NativeMenuBindings.ReadyManager(current), attempt.Manager)) { Stop(); return; }
            try
            {
                // Sample the native playback boundary after MainLoop, then read
                // the exact node. A new loop alone does not prove an unlock.
                int? pending = NativeEndFrame.PendingCount(attempt.World, attempt.Barrier);
                if (!pending.HasValue) { Stop(); return; }
                if (attempt.Frame.HasAdvanced())
                {
                    var entities = attempt.World.EntityManager;
                    bool unlocked = entities.Exists(attempt.Node) && entities.HasComponent<Locked>(attempt.Node) &&
                        !entities.IsComponentEnabled<Locked>(attempt.Node);
                    var outcome = unlocked || pending == 0 ? SubmissionKnowledge.Submitted : SubmissionKnowledge.Unknown;
                    Finish(outcome, unlocked);
                }
                else if (Stopwatch.GetTimestamp() - attempt.StartedAt >= 2 * Stopwatch.Frequency) Stop();
            }
            catch (Exception) { Stop(); }
        }

        internal void Stop() => Finish(SubmissionKnowledge.Unknown, false);

        private void Finish(SubmissionKnowledge submission, bool unlocked)
        {
            var attempt = active;
            if (attempt == null) return;
            active = null;
            attempt.Completion.TrySetResult(new DevelopmentUnlockFinished(attempt.OperationId, submission,
                unlocked ? "DEVELOPMENT_UNLOCK_VERIFIED" : Unconfirmed, attempt.Points, unlocked));
        }

        private sealed class Attempt
        {
            internal Attempt(string operationId, WorldContextSnapshot scope, GameManager manager, World world,
                EndFrameBarrier barrier, Entity node, DevelopmentPointReadback points, NativeFrameProgress frame)
            {
                OperationId = operationId; Scope = scope; Manager = manager; World = world; Barrier = barrier; Node = node;
                Points = points; Frame = frame;
            }

            internal readonly string OperationId;
            internal readonly WorldContextSnapshot Scope;
            internal readonly GameManager Manager;
            internal readonly World World;
            internal readonly EndFrameBarrier Barrier;
            internal readonly Entity Node;
            internal readonly DevelopmentPointReadback Points;
            internal readonly NativeFrameProgress Frame;
            internal readonly long StartedAt = Stopwatch.GetTimestamp();
            internal readonly TaskCompletionSource<DevelopmentUnlockFinished> Completion =
                new TaskCompletionSource<DevelopmentUnlockFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
