using System;
using Colossal.Entities;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Objects;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using Game.Triggers;
using Game.UI.InGame;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using ServiceUpgrade = Game.Buildings.ServiceUpgrade;

namespace SkylinesLink.Mod.Native
{
    public struct StandaloneBuildingInput : IComponentData { }

    internal sealed class StandaloneBuildingSubmission
    {
        private readonly (float3 Position, quaternion Rotation, int Cost) expected;
        private readonly Transform? expectedOriginal;
        private readonly Action<Action> applyIfCurrent;
        private NativeSystemRegistration<ConstructionApplyOutput>? output;
        private NativeSystemRegistration<ConstructionPaymentSystem>? payment;
        internal FixedUpgradeAreaPlacement? Areas { get; private set; }
        internal bool WorkJoined => payment?.Instance.NativeWorkMayReadSource != true;
        private Entity published;
        private bool admitted, notificationQueued;
        private int? charged;
        private string? rejection;

        internal StandaloneBuildingSubmission((float3 Position, quaternion Rotation, int Cost) expected, Action<Action> applyIfCurrent,
            Transform? expectedOriginal = null)
        {
            this.expected = expected;
            this.applyIfCurrent = applyIfCurrent;
            this.expectedOriginal = expectedOriginal;
        }

        internal (SubmissionKnowledge State, string Reason, Entity Building, int? Charge, bool NotificationQueued) Result(
            string? unavailable, bool upgrading = false)
        {
            var state = published != Entity.Null ? SubmissionKnowledge.Submitted :
                admitted ? SubmissionKnowledge.Unknown : SubmissionKnowledge.NotSubmitted;
            var reason = unavailable ?? rejection ?? (notificationQueued
                ? upgrading ? "FIXED_UPGRADE_PUBLISHED" : expectedOriginal.HasValue ? "BUILDING_RELOCATED" : "BUILDING_PUBLISHED"
                : "BUILDING_APPLY_UNCONFIRMED");
            return (state, reason, published, charged, notificationQueued);
        }

        internal void PrepareAreas(World world, Entity root, AttachedAreaOutput.GeneratedArea[] regions, Action requireScope)
        {
            Areas = new FixedUpgradeAreaPlacement(world, root, regions);
            Areas.Stage(requireScope);
        }

        internal void Run(ObjectDefinitionProducer producer, BuildingRootValidation owner, Entity root,
            NativeBuildingRootCommands.Result generated, GameManager manager, Action requireScope,
            (BuildingRootValidation.AttachmentOwner Owner, NativeBuildingRootCommands.Result Parent, Action RequireCurrent)? upgrade = null,
            RoadCandidateGraph? network = null)
        {
            requireScope();
            var world = producer.World;
            bool moving = expectedOriginal.HasValue;
            bool upgrading = upgrade.HasValue;
            var binding = upgrade?.Owner ?? default;
            if (moving && MatchesOriginal(generated.Transform))
            {
                rejection = "BUILDING_RELOCATION_UNCHANGED";
                return;
            }
            var triggers = moving ? null : world.GetExistingSystemManaged<TriggerSystem>();
            if (BuildingRootApply.Current is not { } apply ||
                world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation ||
                !moving && triggers is not { Enabled: true } ||
                moving != (generated.Temp.m_Original != Entity.Null) ||
                network is { } graph && ((!upgrading && !graph.OwnedPointOnly) || graph.AttachmentOwner != root) ||
                upgrading && (moving || !owner.NativeParentStaged || binding.Direct != root || !BuildingRootApply.UpgradeOwnerPatchQualified ||
                    world.EntityManager.HasComponent<Disabled>(binding.Parent)) ||
                world.GetExistingSystemManaged<ToolSystem>() is not { ignoreErrors: false } tools ||
                world.GetExistingSystemManaged<ConstructionApplyOutput>() != null ||
                world.GetExistingSystemManaged<ConstructionPaymentSystem>() != null ||
                !IsReady(world, manager))
            {
                rejection = "BUILDING_APPLY_NOT_READY";
                return;
            }

            var barrier = new ConstructionApplyOutput();
            output = new NativeSystemRegistration<ConstructionApplyOutput>(world, barrier);
            output.Add();
            requireScope();
            var debit = new ConstructionPaymentSystem();
            debit.Configure(ComponentType.ReadOnly<StandaloneBuildingInput>(), network.HasValue ? (ComponentType?)null :
                upgrading ? ComponentType.ReadOnly<ServiceUpgrade>() : ComponentType.ReadOnly<Building>());
            payment = new NativeSystemRegistration<ConstructionPaymentSystem>(world, debit);
            payment.Add();
            requireScope();

            var entities = world.EntityManager;
            entities.AddComponent<StandaloneBuildingInput>(root);
            requireScope();
            var validation = owner.Read(producer, generated, root, requireScope);
            if (validation is not BuildingDefinitionResultV5ObservedRootValidationObserved { Issues: { Count: 0 } })
            {
                rejection = validation is BuildingDefinitionResultV5ObservedRootValidationUnavailable missing
                    ? missing.Reason : "BUILDING_SITE_NOT_VALIDATED";
                return;
            }

            if (network is { } attached)
            {
                foreach (var edge in attached.Edges) entities.AddComponent<StandaloneBuildingInput>(edge);
                requireScope();
                if (attached.Composition.PrepareAttachedApply(attached, barrier) is { } failure) { rejection = failure; return; }
            }

            uint frame = simulation.frameIndex;
            using var objectCommands = network.HasValue ? new EntityCommandBuffer(Allocator.TempJob) : (EntityCommandBuffer?)null;
            var native = objectCommands ?? barrier.CreateCommandBuffer();
            using var parentNative = upgrading ? new EntityCommandBuffer(Allocator.TempJob) : (EntityCommandBuffer?)null;
            int areaCount = Areas?.MemberCount ?? 0;
            var attachedNodes = network?.AttachedNodes();
            int roadCount = network is { } graphMembers ? attachedNodes!.Count + graphMembers.Path.Count + graphMembers.Lanes.Count : 0;
            int firstRoad = 1 + areaCount;
            using var activation = areaCount + roadCount == 0 ? default : new NativeArray<Entity>(firstRoad + roadCount, Allocator.Temp);
            NativeArray<Entity> nodes = default, edges = default, lanes = default;
            if (activation.IsCreated)
            {
                var rootSlot = activation.GetSubArray(0, 1);
                rootSlot[0] = root;
                Areas?.CopyMembers(activation.GetSubArray(1, areaCount));
                if (network is { } staged)
                {
                    nodes = Copy(attachedNodes!, firstRoad);
                    edges = Copy(staged.Path, firstRoad + nodes.Length);
                    lanes = Copy(staged.Lanes, firstRoad + nodes.Length + edges.Length);
                }
            }
            BuildingRootApply.Relocation? relocation = null;
            TriggerAction action = default;
            if (moving)
            {
                var plan = apply.PrepareRelocation(producer, root, generated, native, requireScope);
                if (!MatchesOriginal(plan.From)) { rejection = "BUILDING_RELOCATION_SOURCE_CHANGED"; return; }
                relocation = plan;
            }
            else
            {
                if (upgrade is { } plan)
                    apply.PrepareUpgradeParent(producer, binding.ShadowParent, plan.Parent, parentNative!.Value, requireScope);
                (_, action) = apply.Prepare(producer, root, generated, native, requireScope, binding);
                Areas?.AppendApply(native);
            }
            try
            {
                if (network is { HasLinkedAttachment: true } linked)
                {
                    rejection = "BUILDING_APPLY_NOT_ADMITTED";
                    Admit(() => {
                        if (!ReadyForPayment()) { rejection = "BUILDING_APPLY_NOT_READY"; return; }
                        upgrade?.RequireCurrent();
                        rejection = linked.Composition.RunRoadApply(linked,
                            () => debit.Pay(expected.Cost, Verify, write => write(), Publish, allowRefund: true));
                    });
                }
                else rejection = debit.Pay(expected.Cost, Verify, Admit, Publish);
            }
            finally { charged = debit.SettledNetAmount; }

            NativeArray<Entity> Copy(System.Collections.Generic.IReadOnlyList<Entity> source, int offset)
            {
                var part = activation.GetSubArray(offset, source.Count);
                for (int i = 0; i < part.Length; i++) part[i] = source[i];
                return part;
            }

            string? Verify(EntityQuery members)
            {
                if (!ReadyForPayment()) return "BUILDING_APPLY_NOT_READY";
                bool exact = network is { } attached ? attached.Composition.MatchesAttachedPayment(attached, members, root) : upgrading
                    ? members.TryGetSingletonEntity<ServiceUpgrade>(out var upgradeCandidate) && upgradeCandidate == root
                    : members.TryGetSingletonEntity<Building>(out var buildingCandidate) && buildingCandidate == root;
                if (!exact ||
                    entities.HasComponent<Warning>(root) || entities.HasComponent<Override>(root) ||
                    entities.HasComponent<Error>(root) || entities.HasEnabledComponent<Locked>(generated.Prefab))
                    return "BUILDING_PAYMENT_MEMBER_CHANGED";
                if (relocation is { } plan) plan.RequireCurrent(entities, generated);
                else BuildingRootApply.RequireRoot(entities, root, generated, owner: binding);
                upgrade?.RequireCurrent();
                Areas?.RequireCurrent();
                return null;
            }

            bool ReadyForPayment()
            {
                requireScope();
                return IsReady(world, manager) && simulation.frameIndex == frame && !tools.ignoreErrors &&
                    (moving || ReferenceEquals(world.GetExistingSystemManaged<TriggerSystem>(), triggers) && triggers?.Enabled == true);
            }

            void Admit(Action write) => applyIfCurrent(() => {
                admitted = true;
                write();
            });

            void Publish()
            {
                requireScope();
                if (relocation is { } plan) plan.RequireCurrent(entities, generated);
                upgrade?.RequireCurrent();
                int? parentObjects = null;
                bool rebinding = false;
                try
                {
                    if (upgrading)
                    {
                        if (entities.TryGetBuffer<Game.Objects.SubObject>(binding.Parent, true, out var children))
                            parentObjects = children.Length;
                        rebinding = true;
                        owner.TrackLiveUpgradeReference(possiblyPresent: true);
                        apply.PatchUpgradeOwner(producer, generated, binding, requireScope);
                        if (parentObjects is int previous &&
                            (!entities.TryGetBuffer<Game.Objects.SubObject>(binding.Parent, true, out children) ||
                            children.Length != previous + 1 || children[previous].m_SubObject != root))
                            throw new InvalidOperationException("BUILDING_UPGRADE_PARENT_REFERENCE_UNCONFIRMED");
                        parentNative!.Value.Playback(entities);
                        requireScope();
                        if (!entities.HasComponent<Updated>(binding.Parent) || !entities.HasComponent<Deleted>(binding.ShadowParent))
                            throw new InvalidOperationException("BUILDING_UPGRADE_PARENT_APPLY_UNCONFIRMED");
                    }
                    PublishRoot();
                }
                finally
                {
                    if (rebinding && published == Entity.Null)
                    {
                        requireScope();
                        // A still-disabled input must not leave a live parent buffer pointing to it.
                        // A visible entity has left our preview ownership and is left for readback.
                        if (!entities.Exists(root) || entities.HasComponent<Disabled>(root))
                        {
                            if (entities.TryGetBuffer<Game.Objects.SubObject>(binding.Parent, false, out var children))
                                for (int i = children.Length - 1; i >= 0; i--)
                                    if (children[i].m_SubObject == root) children.RemoveAt(i);
                            if (entities.Exists(root) && entities.TryGetComponent<Owner>(root, out var ownerLink) &&
                                ownerLink.m_Owner == binding.Parent)
                                entities.SetComponentData(root, new Owner(binding.ShadowParent));
                            owner.TrackLiveUpgradeReference(possiblyPresent: false);
                        }
                    }
                }
            }

            void PublishRoot()
            {
                native.Playback(entities);
                requireScope();
                if (relocation is { } moved)
                {
                    if (!moved.Applied(entities)) throw new InvalidOperationException("BUILDING_RELOCATION_APPLY_UNCONFIRMED");
                    published = moved.Original;
                    notificationQueued = true;
                    return;
                }
                if (!Applied(enableConfirmed: false)) throw new InvalidOperationException("BUILDING_APPLY_STATE_UNCONFIRMED");
                Areas?.RequireApplied();
                var roadMembers = network.HasValue ? activation.GetSubArray(firstRoad, roadCount) : default;
                if (network is { } appliedNetwork) appliedNetwork.Composition.PlayAttached(barrier.Borrow(0), appliedNetwork, roadMembers);
                entities.RemoveComponent<StandaloneBuildingInput>(root);
                if (network.HasValue) entities.RemoveComponent<StandaloneBuildingInput>(edges);
                requireScope();
                Areas?.BeginActivation();
                network?.Composition.BeginAttachedActivation(nodes, edges, lanes);
                try { owner.EnableAppliedRoot(root, activation); }
                finally
                {
                    requireScope();
                    if (Applied(enableConfirmed: true))
                    {
                        published = root;
                        try
                        {
                            owner.ConfirmPublished(requireScope);
                            Areas?.ConfirmPublished(requireScope);
                        }
                        finally
                        {
                            if (network is { } attached) attached.Composition.ConfirmAttachedActivation(attached, roadMembers);
                        }
                    }
                }
                if (published == Entity.Null) throw new InvalidOperationException("BUILDING_PUBLICATION_UNCONFIRMED");
                if (!ReferenceEquals(world.GetExistingSystemManaged<TriggerSystem>(), triggers) || triggers?.Enabled != true)
                    throw new InvalidOperationException("BUILDING_TRIGGER_UNAVAILABLE");
                triggers.CreateActionBuffer().Enqueue(action);
                notificationQueued = true;
            }

            bool Applied(bool enableConfirmed)
            {
                if (!NativeEntityRead.Published(entities, root) || entities.HasComponent<Disabled>(root) != !enableConfirmed ||
                    !(upgrading ? entities.HasComponent<ServiceUpgrade>(root) : entities.HasComponent<Building>(root)) ||
                    !entities.HasComponent<Applied>(root) ||
                    !entities.HasComponent<Created>(root) || !entities.HasComponent<Updated>(root) ||
                    (upgrading ? !entities.TryGetComponent<Owner>(root, out var ownership) || ownership.m_Owner != binding.Parent :
                        entities.HasComponent<Owner>(root)) || entities.HasComponent<Attached>(root) ||
                    !entities.TryGetComponent<PrefabRef>(root, out var prefab) || prefab.m_Prefab != generated.Prefab ||
                    !entities.TryGetComponent<Transform>(root, out var pose) || !pose.Equals(generated.Transform))
                    return false;
                bool hasRecent = entities.TryGetComponent<Recent>(root, out var recent);
                return generated.Temp.m_Cost == 0 ? !hasRecent :
                    hasRecent && recent.m_ModificationFrame == frame && recent.m_ModificationCost == generated.Temp.m_Cost;
            }
        }

        internal bool Release()
        {
            return WorkJoined && Release(payment) && Release(output) && Areas?.Release() != false;

            static bool Release<T>(NativeSystemRegistration<T>? registration) where T : ComponentSystemBase
            {
                if (registration == null) return true;
                if (registration.PhysicalReleased && (!registration.DestroyAttempted || registration.DestroyReturned)) return true;
                try { registration.Destroy(); }
                catch (Exception) { return false; }
                return registration.PhysicalReleased;
            }
        }

        internal bool MatchesQuote(NativeBuildingRootCommands.Result generated, long networkCost = 0, bool linkedNetwork = false) =>
            generated.Temp.m_Cost >= 0 && (networkCost >= 0 || linkedNetwork) &&
            generated.Temp.m_Cost + networkCost == expected.Cost && generated.Transform.m_Position.Equals(expected.Position) &&
            generated.Transform.m_Rotation.Equals(expected.Rotation);

        internal bool MatchesOriginal(Transform value) => expectedOriginal is { } original && original.Equals(value);

        private static bool IsReady(World world, GameManager manager) =>
            world.GetExistingSystemManaged<GameScreenUISystem>()?.activeScreen == GameScreenUISystem.GameScreen.Main &&
            manager.userInterface?.overlayBindings?.currentlyActiveScreen == OverlayScreen.None &&
            Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted &&
            world.GetExistingSystemManaged<ToolOutputBarrier>() is { } barrier && NativeEndFrame.QueueEmpty(barrier);
    }
}
