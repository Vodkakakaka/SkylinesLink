using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Colossal.Entities;
using Game;
using Game.Buildings;
using Game.Prefabs;
using Game.Simulation;
using Game.Policies;
using Game.SceneFlow;
using Game.UI;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativePolicyChanges
    {
        private const int MaximumPolicies = 256;
        private const string BuildingReason = "SERVICE_POLICY_";
        private const string Fare = "TRANSPORT_FARE_";
        private const string CityReason = "CITY_POLICY_";
        private const string LineService = "TRANSPORT_LINE_SERVICE_";
        private const string VehicleCount = "TRANSPORT_LINE_VEHICLE_COUNT_";
        private const string Applied = "APPLIED";
        private readonly UpdateSystem update;
        private Attempt? active;

        internal NativePolicyChanges(UpdateSystem update) => this.update = update;

        internal async Task<BuildingServicePolicyFinished> SetBuildingAsync(string id, WorldContextSnapshot scope,
            BuildingServicePolicyTarget change, Action<Action> applyIfCurrent)
        {
            if (OpenContext(scope, out var world, out var manager) is { } unavailable) return Reject(BuildingReason + unavailable);
            var entities = world.EntityManager;
            var target = new Entity { Index = change.Index, Version = change.Version };
            if (!NativeEntityRead.Published(entities, target) || !entities.HasComponent<Building>(target))
                return Reject("SERVICE_POLICY_BUILDING_UNAVAILABLE");
            bool inactive = change.Policy == "inactive";
            var choices = NativeBuildingServiceStatus.ReadEligibility(world, target);
            var choice = inactive ? choices.Inactive : choices.Emptying;
            var option = inactive ? BuildingOption.Inactive : BuildingOption.Empty;
            if (choice.Asset == Entity.Null) return Reject(choice.Status);
            if (ReadBuilding(entities, target, choice.Asset, option) is not bool current)
                return Reject("SERVICE_POLICY_STATE_UNCONFIRMED");
            if (current != change.Expected) return Reject("SERVICE_POLICY_STATE_CHANGED");
            if (current == change.Desired) return new(id, SubmissionKnowledge.NotSubmitted, "SERVICE_POLICY_UNCHANGED", current);

            var result = await Submit(scope, world, manager, target, choice.Asset, change.Desired, null, applyIfCurrent,
                observed => ReadBuilding(observed, target, choice.Asset, option) == change.Desired ? Applied : null).ConfigureAwait(false);
            return new(id, result.Submission, BuildingReason + result.Reason, result.Verified ? change.Desired : (bool?)null);

            BuildingServicePolicyFinished Reject(string reason) => new(id, SubmissionKnowledge.NotSubmitted, reason);
        }

        internal async Task<CityPolicyFinished> SetCityOrDistrictAsync(string id, WorldContextSnapshot scope,
            CityPolicyTarget change, Action<Action> applyIfCurrent)
        {
            if (OpenContext(scope, out var world, out var manager) is { } unavailable) return Reject(unavailable);
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs) return Reject("SOURCE_UNAVAILABLE");
            if (NativeCityPolicies.FindTarget(world, change.District, out var target, out bool overlay) is { } invalidTarget)
                return Reject(invalidTarget);

            var entities = world.EntityManager;
            var policy = new Entity { Index = change.Index, Version = change.Version };
            bool district = change.District.HasValue;
            if (!NativeEntityRead.Published(entities, policy) || !entities.HasComponent<PolicyData>(policy) ||
                !prefabs.TryGetPrefab<PolicyPrefab>(policy, out var prefab) ||
                prefab.m_Visibility == PolicyVisibility.HideFromPolicyList || entities.HasEnabledComponent<Locked>(policy))
                return Reject("UNAVAILABLE_OR_LOCKED");
            bool applies = district
                ? (overlay || entities.HasComponent<DistrictOptionData>(policy) || entities.HasBuffer<DistrictModifierData>(policy)) &&
                    NativeCityPolicies.FitsDistrictKind(entities, policy, overlay, NativeCityPolicies.OverlayMask(entities, target, overlay))
                : entities.HasComponent<CityOptionData>(policy) || entities.HasBuffer<CityModifierData>(policy);
            if (!applies) return Reject("POLICY_SCOPE_MISMATCH");
            if (NativeCityPolicies.ReadBuffer(entities, target, out var policies) is { } blocked) return Reject(blocked);

            PolicySliderData? slider = entities.TryGetComponent<PolicySliderData>(policy, out var limits) ? limits : (PolicySliderData?)null;
            if (slider.HasValue && !NativePolicyState.ValidSlider(slider.Value) ||
                ReadPolicyValue(policies, policy, slider) is not { } current)
                return Reject("STATE_UNCONFIRMED");
            if (current != change.Expected) return Reject("STATE_CHANGED");
            if (!change.HasChange) return new(id, SubmissionKnowledge.NotSubmitted, CityReason + "UNCHANGED", current);

            entities.TryGetComponent<ExclusivePolicyData>(policy, out var exclusive);
            if (!change.Desired.Active && exclusive.m_Required) return Reject("REQUIRED");
            if (change.Desired.Adjustment.HasValue != slider.HasValue ||
                slider is { } range && (change.Desired.Adjustment!.Value < range.m_Range.min ||
                    change.Desired.Adjustment.Value > range.m_Range.max))
                return Reject("ADJUSTMENT_OUT_OF_RANGE");
            if (!change.Desired.Active && change.Desired.Adjustment != current.Adjustment)
                return Reject("ADJUSTMENT_REQUIRES_ACTIVE");

            var expectedPeer = change.Replaces is { } peer ? new Entity { Index = peer.Index, Version = peer.Version } : Entity.Null;
            if (change.Desired.Active && ActivePolicyPeer(entities, policies, policy, exclusive.m_Group) != expectedPeer)
                return Reject("EXCLUSIVE_STATE_CHANGED");

            float amount = (float)(change.Desired.Adjustment ?? 0);
            var result = await Submit(scope, world, manager, target, policy, change.Desired.Active, amount, applyIfCurrent,
                Observe, cityPolicy: !district).ConfigureAwait(false);
            return new(id, result.Submission, CityReason + result.Reason,
                result.Verified ? change.Desired : ((bool, double?)?)null);

            CityPolicyFinished Reject(string reason) => new(id, SubmissionKnowledge.NotSubmitted, CityReason + reason);

            string? Observe(EntityManager observed)
            {
                if (NativeCityPolicies.FindTarget(world, change.District, out var currentTarget, out bool currentOverlay) != null ||
                    currentTarget != target || currentOverlay != overlay ||
                    NativeCityPolicies.ReadBuffer(observed, target, out var actual) != null ||
                    ReadPolicyValue(actual, policy, slider) != change.Desired)
                    return null;
                return !change.Desired.Active || ActivePolicyPeer(observed, actual, policy, exclusive.m_Group) == Entity.Null
                    ? Applied : null;
            }
        }


        private static (bool Active, double? Adjustment)? ReadPolicyValue(DynamicBuffer<Policy> policies, Entity policy,
            PolicySliderData? slider) => NativePolicyState.Read(policies, policy) is { } value
                ? (value.Active, slider.HasValue ? value.Adjustment ?? slider.Value.m_Default : (double?)null)
                : ((bool, double?)?)null;

        private static Entity? ActivePolicyPeer(EntityManager entities, DynamicBuffer<Policy> policies, Entity policy, Entity group)
        {
            Entity peer = Entity.Null;
            if (group == Entity.Null) return peer;
            foreach (var item in policies)
            {
                if (item.m_Policy == policy || (item.m_Flags & PolicyFlags.Active) == 0 ||
                    !entities.TryGetComponent<ExclusivePolicyData>(item.m_Policy, out var member) || member.m_Group != group)
                    continue;
                if (peer != Entity.Null || !NativeEntityRead.Published(entities, item.m_Policy)) return null;
                peer = item.m_Policy;
            }
            return peer;
        }

        internal async Task<TransportLineFareFinished> SetFareAsync(string id, WorldContextSnapshot scope,
            TransportLineFareTarget change, Action<Action> applyIfCurrent)
        {
            if (OpenContext(scope, out var world, out var manager) is { } unavailable) return Reject(unavailable);
            var target = new Entity { Index = change.Index, Version = change.Version };
            if (NativeTransportLineSettings.ReadFareForChange(world, target, out var setting) is { } reason) return Reject(reason);
            if (setting.Amount != change.ExpectedAmount) return Reject("STATE_CHANGED");
            if (setting.Amount == change.DesiredAmount)
                return new(id, SubmissionKnowledge.NotSubmitted, Fare + "UNCHANGED", setting.Amount);
            if (setting.Adjustment(change.DesiredAmount) is not float adjustment) return Reject("AMOUNT_OUT_OF_RANGE");
            if (world.GetExistingSystemManaged<SelectedInfoUISystem>() is { Enabled: true } info && info.selectedEntity == target)
                return Reject("PLAYER_SELECTION");

            var result = await Submit(scope, world, manager, target, setting.Policy, change.DesiredAmount > 0, adjustment, applyIfCurrent,
                observed => NativeTransportLineSettings.ObserveFare(observed, target, setting.Policy) == change.DesiredAmount ? Applied : null).ConfigureAwait(false);
            return new(id, result.Submission, Fare + result.Reason, result.Verified ? change.DesiredAmount : (int?)null);

            TransportLineFareFinished Reject(string code) => new(id, SubmissionKnowledge.NotSubmitted, Fare + code);
        }

        internal async Task<TransportLineServiceFinished> SetLineServiceAsync(string id, WorldContextSnapshot scope,
            TransportLineServiceTarget change, Action<Action> applyIfCurrent)
        {
            if (OpenContext(scope, out var world, out var manager) is { } unavailable) return Reject(unavailable);
            var target = new Entity { Index = change.Index, Version = change.Version };
            bool schedule = change.Kind == "schedule";
            if (NativeTransportLineSettings.ReadServiceForChange(world, target, schedule, out var setting) is { } reason)
                return Reject(reason);
            if (setting.Current != change.Expected) return Reject("STATE_CHANGED");
            if (setting.Current == change.Desired)
                return new(id, SubmissionKnowledge.NotSubmitted, LineService + "UNCHANGED", setting.Current);
            if (world.GetExistingSystemManaged<SelectedInfoUISystem>() is { Enabled: true } info && info.selectedEntity == target)
                return Reject("PLAYER_SELECTION");

            var result = await Submit(scope, world, manager, target, setting.First,
                schedule ? change.Desired == "night" : change.Desired == "inactive", 0f, applyIfCurrent,
                entities => NativeTransportLineSettings.ObserveService(entities, target, setting.First, setting.Second) == change.Desired ? Applied : null,
                schedule ? (setting.Second, change.Desired == "day") : ((Entity, bool)?)null).ConfigureAwait(false);
            return new(id, result.Submission, LineService + result.Reason, result.Verified ? change.Desired : null);

            TransportLineServiceFinished Reject(string code) => new(id, SubmissionKnowledge.NotSubmitted, LineService + code);
        }

        internal async Task<TransportLineVehicleCountFinished> SetVehicleCountAsync(string id, WorldContextSnapshot scope,
            TransportLineVehicleCountTarget change, Action<Action> applyIfCurrent)
        {
            if (OpenContext(scope, out var world, out var manager) is { } unavailable) return Reject(unavailable);
            var target = new Entity { Index = change.Index, Version = change.Version };
            var reason = NativeTransportLineSettings.ReadAllocationForChange(world, target, change.ExpectedCount, change.DesiredCount,
                out var setting);
            if (reason == "UNCHANGED") return new(id, SubmissionKnowledge.NotSubmitted, VehicleCount + reason, change.DesiredCount);
            if (reason != null) return Reject(reason);
            if (world.GetExistingSystemManaged<SelectedInfoUISystem>() is { Enabled: true } info && info.selectedEntity == target)
                return Reject("PLAYER_SELECTION");

            var result = await Submit(scope, world, manager, target, setting.Policy, true, setting.Adjustment, applyIfCurrent,
                entities =>
                {
                    if (NativeTransportLineSettings.ObserveAppliedCount(entities, target, setting.Policy, setting.Adjustment,
                        setting.Snapshot, change.DesiredCount) is not int actual) return null;
                    return actual == change.DesiredCount ? Applied : "ROUTE_STATE_CHANGED";
                }).ConfigureAwait(false);
            return new(id, result.Submission, VehicleCount + result.Reason, result.Verified ? change.DesiredCount : (int?)null);

            TransportLineVehicleCountFinished Reject(string code) => new(id, SubmissionKnowledge.NotSubmitted, VehicleCount + code);
        }

        private string? OpenContext(WorldContextSnapshot scope, out World world, out GameManager manager)
        {
            if (active == null) return NativeMenuBindings.ReadCityMutationContext(update, scope, out world, out manager);
            world = null!;
            manager = null!;
            return "BUSY";
        }

        private Task<PolicyResult> Submit(WorldContextSnapshot scope, World world, GameManager manager, Entity target, Entity policy,
            bool enabled, float? adjustment, Action<Action> applyIfCurrent, Func<EntityManager, string?> observe,
            (Entity Policy, bool Enabled)? secondPolicy = null, bool cityPolicy = false)
        {
            if (world.GetExistingSystemManaged<PoliciesUISystem>() is not { Enabled: true } policies ||
                world.GetExistingSystemManaged<ModifiedSystem>() is not { Enabled: true } ||
                world.GetExistingSystemManaged<EndFrameBarrier>() is not { } barrier ||
                NativeEndFrame.OpenQueueClock(world, barrier) is not Stopwatch clock ||
                NativeEndFrame.PendingCount(world, barrier) is not int before)
                return Task.FromResult(new PolicyResult(SubmissionKnowledge.NotSubmitted, "QUEUE_UNAVAILABLE"));

            var frame = new NativeFrameProgress(clock);
            bool invoked = false;
            try
            {
                applyIfCurrent(() => {
                    invoked = true;
                    if (cityPolicy) policies.SetCityPolicy(policy, enabled, adjustment ?? 0);
                    else if (adjustment is float amount) policies.SetPolicy(target, policy, enabled, amount);
                    else policies.SetPolicy(target, policy, enabled);
                    if (secondPolicy is { } second) policies.SetPolicy(target, second.Policy, second.Enabled, 0);
                });
                if (!invoked) return Task.FromResult(new PolicyResult(SubmissionKnowledge.NotSubmitted, "COMMIT_GUARD_REJECTED"));
                if (NativeEndFrame.PendingCount(world, barrier) != (long)before + (secondPolicy.HasValue ? 2 : 1))
                    return Task.FromResult(new PolicyResult(SubmissionKnowledge.Unknown, "UNCONFIRMED"));
                active = new Attempt(scope, world, manager, barrier, target, policy, frame, observe);
                return active.Completion.Task;
            }
            catch (Exception)
            {
                return Task.FromResult(invoked ? new PolicyResult(SubmissionKnowledge.Unknown, "UNCONFIRMED")
                    : new PolicyResult(SubmissionKnowledge.NotSubmitted, "COMMIT_GUARD_REJECTED"));
            }
        }

        internal void Observe(WorldContextTracker? context)
        {
            if (active is not { } attempt) return;
            var scope = context?.Read();
            if (scope == null || scope.InstanceId != attempt.Scope.InstanceId || scope.Generation != attempt.Scope.Generation || !attempt.World.IsCreated ||
                !ReferenceEquals(NativeMenuBindings.ReadyManager(scope), attempt.Manager) ||
                !ReferenceEquals(attempt.World.GetExistingSystemManaged<EndFrameBarrier>(), attempt.Barrier)) { Stop(); return; }
            try
            {
                // An unrelated producer can enqueue after this event has played back.
                if (attempt.Frame.HasAdvanced())
                {
                    var entities = attempt.World.EntityManager;
                    if (!NativeEntityRead.Published(entities, attempt.Target) || !NativeEntityRead.Published(entities, attempt.Policy))
                    { Stop(); return; }
                    if (attempt.Observe(entities) is { } reason)
                    {
                        Finish(new PolicyResult(SubmissionKnowledge.Submitted, reason, verified: reason == Applied));
                        return;
                    }
                }
                if (Stopwatch.GetTimestamp() - attempt.StartedAt >= 2 * Stopwatch.Frequency) Stop();
            }
            catch (Exception) { Stop(); }
        }

        private static bool? ReadBuilding(EntityManager entities, Entity target, Entity policy, BuildingOption option)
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

        internal void Stop() => Finish(new PolicyResult(SubmissionKnowledge.Submitted, "UNCONFIRMED"));

        private void Finish(PolicyResult receipt)
        {
            var attempt = active;
            active = null;
            attempt?.Completion.TrySetResult(receipt);
        }

        private readonly struct PolicyResult
        {
            internal PolicyResult(SubmissionKnowledge submission, string reason, bool verified = false) =>
                (Submission, Reason, Verified) = (submission, reason, verified);
            internal SubmissionKnowledge Submission { get; }
            internal string Reason { get; }
            internal bool Verified { get; }
        }

        private sealed class Attempt
        {
            internal Attempt(WorldContextSnapshot scope, World world, GameManager manager, EndFrameBarrier barrier,
                Entity target, Entity policy, NativeFrameProgress frame, Func<EntityManager, string?> observe)
            {
                (Scope, World, Manager, Barrier, Target, Policy, Frame, Observe) =
                    (scope, world, manager, barrier, target, policy, frame, observe);
            }

            internal readonly WorldContextSnapshot Scope;
            internal readonly World World;
            internal readonly GameManager Manager;
            internal readonly EndFrameBarrier Barrier;
            internal readonly Entity Target, Policy;
            internal readonly NativeFrameProgress Frame;
            internal readonly Func<EntityManager, string?> Observe;
            internal readonly long StartedAt = Stopwatch.GetTimestamp();
            internal readonly TaskCompletionSource<PolicyResult> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
