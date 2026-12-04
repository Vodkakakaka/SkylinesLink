using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Game;
using Game.Buildings;
using Game.Policies;
using Game.SceneFlow;
using Game.UI;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeBuildingServicePolicy
    {
        private const int MaximumPolicies = 256;
        private const string Unconfirmed = "SERVICE_POLICY_UNCONFIRMED";
        private readonly UpdateSystem update;
        private Attempt? active;

        internal NativeBuildingServicePolicy(UpdateSystem update) => this.update = update;

        internal Task<BuildingServicePolicyFinished> RunAsync(string id, WorldContextSnapshot scope,
            BuildingServicePolicyTarget change, Action<Action> applyIfCurrent)
        {
            if (active != null) return Reject("SERVICE_POLICY_BUSY");
            if (NativeMenuBindings.ReadyManager(scope) is not { } manager || update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update))
                return Reject("SERVICE_POLICY_CONTEXT_UNAVAILABLE");
            if (world.GetExistingSystemManaged<GameScreenUISystem>()?.activeScreen != GameScreenUISystem.GameScreen.Main ||
                manager.userInterface?.overlayBindings?.currentlyActiveScreen != OverlayScreen.None)
                return Reject("SERVICE_POLICY_UI_BARRIER");
            if (!Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted)
                return Reject("SERVICE_POLICY_SAVE_LOAD_BUSY");

            var entities = world.EntityManager;
            var target = new Entity { Index = change.Index, Version = change.Version };
            if (!NativeEntityRead.Published(entities, target) || !entities.HasComponent<Building>(target))
                return Reject("SERVICE_POLICY_BUILDING_UNAVAILABLE");
            bool inactive = change.Policy == "inactive";
            var choices = NativeBuildingServiceStatus.ReadEligibility(world, target);
            var choice = inactive ? choices.Inactive : choices.Emptying;
            var option = inactive ? BuildingOption.Inactive : BuildingOption.Empty;
            if (choice.Asset == Entity.Null) return Reject(choice.Status);
            if (ReadApplied(entities, target, choice.Asset, option) is not bool current)
                return Reject("SERVICE_POLICY_STATE_UNCONFIRMED");
            if (current != change.Expected) return Reject("SERVICE_POLICY_STATE_CHANGED");
            if (current == change.Desired) return Task.FromResult(new BuildingServicePolicyFinished(id,
                SubmissionKnowledge.NotSubmitted, "SERVICE_POLICY_UNCHANGED", current));

            if (world.GetExistingSystemManaged<PoliciesUISystem>() is not { Enabled: true } policies ||
                world.GetExistingSystemManaged<ModifiedSystem>() is not { Enabled: true } ||
                world.GetExistingSystemManaged<EndFrameBarrier>() is not { } barrier ||
                NativeEndFrame.OpenQueueClock(world, barrier) is not Stopwatch clock ||
                NativeEndFrame.PendingCount(world, barrier) is not int before)
                return Reject("SERVICE_POLICY_QUEUE_UNAVAILABLE");

            var frame = new NativeFrameProgress(clock);
            bool invoked = false;
            try
            {
                applyIfCurrent(() => {
                    invoked = true;
                    policies.SetPolicy(target, choice.Asset, change.Desired);
                });
                if (!invoked) return Reject("SERVICE_POLICY_COMMIT_GUARD_REJECTED");
                if (NativeEndFrame.PendingCount(world, barrier) != (long)before + 1)
                    return Task.FromResult(new BuildingServicePolicyFinished(id, SubmissionKnowledge.Unknown, Unconfirmed));
                active = new Attempt(id, scope, world, manager, barrier, target, choice.Asset, option, change.Desired, frame);
                return active.Completion.Task;
            }
            catch (Exception)
            {
                return invoked ? Task.FromResult(new BuildingServicePolicyFinished(id, SubmissionKnowledge.Unknown, Unconfirmed))
                    : Reject("SERVICE_POLICY_COMMIT_GUARD_REJECTED");
            }

            Task<BuildingServicePolicyFinished> Reject(string reason) =>
                Task.FromResult(new BuildingServicePolicyFinished(id, SubmissionKnowledge.NotSubmitted, reason));
        }

        internal void Observe(WorldContextTracker? context)
        {
            if (active is not { } attempt) return;
            var scope = context?.Read();
            if (scope == null || scope.InstanceId != attempt.Scope.InstanceId || scope.Generation != attempt.Scope.Generation || !attempt.World.IsCreated ||
                !ReferenceEquals(NativeMenuBindings.ReadyManager(scope), attempt.Manager)) { Stop(); return; }
            try
            {
                int? pending = NativeEndFrame.PendingCount(attempt.World, attempt.Barrier);
                if (!pending.HasValue) { Stop(); return; }
                if (pending == 0 && attempt.Frame.HasAdvanced())
                {
                    var entities = attempt.World.EntityManager;
                    if (!NativeEntityRead.Published(entities, attempt.Target) || !NativeEntityRead.Published(entities, attempt.Policy))
                    { Stop(); return; }
                    if (ReadApplied(entities, attempt.Target, attempt.Policy, attempt.Option) == attempt.Desired)
                    {
                        Finish(new BuildingServicePolicyFinished(attempt.Id, SubmissionKnowledge.Submitted,
                            "SERVICE_POLICY_APPLIED", attempt.Desired));
                        return;
                    }
                }
                if (Stopwatch.GetTimestamp() - attempt.StartedAt >= 2 * Stopwatch.Frequency) Stop();
            }
            catch (Exception) { Stop(); }
        }

        private static bool? ReadApplied(EntityManager entities, Entity target, Entity policy, BuildingOption option)
        {
            using var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<Policy>());
            var writers = readers.GetDependency();
            if (!writers.IsCompleted) return null;
            writers.Complete();
            if (!entities.HasComponent<Building>(target) || !entities.HasBuffer<Policy>(target)) return null;
            var policies = entities.GetBuffer<Policy>(target, isReadOnly: true);
            if (policies.Length > MaximumPolicies) return null;
            bool found = false, registered = false;
            foreach (var item in policies)
            {
                if (item.m_Policy != policy) continue;
                if (found) return null;
                found = true;
                registered = (item.m_Flags & PolicyFlags.Active) != 0;
            }
            bool applied = BuildingUtils.CheckOption(entities.GetComponentData<Building>(target), option);
            return applied == registered ? applied : (bool?)null;
        }

        internal void Stop()
        {
            if (active is { } attempt)
                Finish(new BuildingServicePolicyFinished(attempt.Id, SubmissionKnowledge.Submitted, Unconfirmed));
        }

        private void Finish(BuildingServicePolicyFinished receipt)
        {
            var attempt = active;
            active = null;
            attempt?.Completion.TrySetResult(receipt);
        }

        private sealed class Attempt
        {
            internal Attempt(string id, WorldContextSnapshot scope, World world, GameManager manager, EndFrameBarrier barrier,
                Entity target, Entity policy, BuildingOption option, bool desired, NativeFrameProgress frame)
            {
                (Id, Scope, World, Manager, Barrier, Target, Policy, Option, Desired, Frame) =
                    (id, scope, world, manager, barrier, target, policy, option, desired, frame);
            }

            internal readonly string Id;
            internal readonly WorldContextSnapshot Scope;
            internal readonly World World;
            internal readonly GameManager Manager;
            internal readonly EndFrameBarrier Barrier;
            internal readonly Entity Target, Policy;
            internal readonly BuildingOption Option;
            internal readonly bool Desired;
            internal readonly NativeFrameProgress Frame;
            internal readonly long StartedAt = Stopwatch.GetTimestamp();
            internal readonly TaskCompletionSource<BuildingServicePolicyFinished> Completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
