using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Colossal.Entities;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Objects;
using Game.Prefabs;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeBuildingDefinition
    {
        private UpgradeRegistration? pendingUpgradeRegistration;

        internal Task<BuildingBuildFinished> Submit(string operationId, WorldContextTracker context, WorldContextSnapshot scope,
            BuildingBuildTarget target, Action<Action> applyIfCurrent) =>
            target.IsFixedUpgrade ? SubmitFixedUpgrade(operationId, context, scope, target, applyIfCurrent) :
                Task.FromResult(SubmitStandalone(operationId, context, scope, target, applyIfCurrent));

        private Task<BuildingBuildFinished> SubmitFixedUpgrade(string operationId, WorldContextTracker context, WorldContextSnapshot scope,
            BuildingBuildTarget target, Action<Action> applyIfCurrent)
        {
            if (pendingUpgradeRegistration != null) return Reject("BUILDING_WRITE_BUSY");
            if (scope.InstanceId != target.InstanceId || scope.Generation != target.Generation) return Reject("SCOPE_CHANGED");

            var command = target.ToFixedUpgradeV2();
            var query = new BuildingUpgradeDefinitionQueryV5 {
                Scope = new() { InstanceId = command.Scope.InstanceId, Generation = command.Scope.Generation },
                Building = new() { Index = command.Building.Index, Version = command.Building.Version },
                Upgrade = new() { Index = command.Upgrade.Index, Version = command.Upgrade.Version, NativeId = command.Upgrade.NativeId },
                Slot = command.Slot
            };
            var building = new Entity { Index = (int)command.Building.Index, Version = (int)command.Building.Version };
            var asset = new Entity { Index = (int)command.Upgrade.Index, Version = (int)command.Upgrade.Version };
            var quote = command.Quote;
            var position = new float3((float)quote.Position[0], (float)quote.Position[1], (float)quote.Position[2]);
            var rotation = new quaternion((float)quote.Rotation[0], (float)quote.Rotation[1], (float)quote.Rotation[2], (float)quote.Rotation[3]);
            var submission = new StandaloneBuildingSubmission((position, rotation, target.ExpectedCost), applyIfCurrent);
            World? source = null;
            NativeFixedUpgradeDefinition? submittedLayout = null;
            AttachedRoadRegistration? submittedNetwork = null;
            NativeFrameProgress submittedFrame = default;
            Transform submittedPlacement = default;
            var (_, error) = CaptureDefinition<object>(context, scope, asset, command.Upgrade.NativeId, default, default, 0,
                (manager, producer, point, graph, _, layout, requireScope) =>
                {
                    Require(layout != null, "BUILDING_UPGRADE_LAYOUT_UNSUPPORTED");
                    var (parent, upgrade, _, networks, areas, areaNodes, areaInputs, courses) =
                        ReadUpgradeCommands(layout!, producer, point, graph, includeAreas: true, includeNetwork: true, inspectRetention: true);
                    Require(layout!.PreservesExistingLayout && IsFixedUpgradeApplicationLayout(graph),
                        "BUILDING_UPGRADE_LAYOUT_UNSUPPORTED");

                    var world = producer.World;
                    var barrier = world.GetExistingSystemManaged<EndFrameBarrier>();
                    if (!NativeEndFrame.Supported || world.GetExistingSystemManaged<ServiceUpgradeReferencesSystem>() is not { Enabled: true } ||
                        NativeEndFrame.OpenQueueClock(world, barrier) is not Stopwatch clock)
                        throw new Rejection("BUILDING_UPGRADE_REGISTRATION_UNAVAILABLE");

                    var preparation = new List<NativeBuildingRootCommands.Command>();
                    var preview = GenerateUpgradePreview(producer, upgrade, requireScope, preparation);
                    if (preview.Object is not { } generated) throw new Rejection(preview.Failure ?? "BUILDING_UPGRADE_GENERATION_UNAVAILABLE");
                    if (networks == 0) Require(submission.MatchesQuote(generated), "BUILDING_QUOTE_CHANGED");
                    var preparedParent = GenerateUpgradeParent(producer, parent, upgrade.Owner, requireScope) ??
                        throw new Rejection("BUILDING_UPGRADE_PARENT_UNCONFIRMED");
                    var staged = StageUpgradePreview(producer, upgrade.Owner, preview, requireScope, preparation, preparedParent,
                        verifyReferences: false);
                    var owner = staged.Owner ?? throw new Rejection(staged.Failure ?? "BUILDING_UPGRADE_STAGE_UNAVAILABLE");
                    var binding = owner.RequireAttachmentOwner(world, new Game.Tools.OwnerDefinition {
                        m_Prefab = asset, m_Position = generated.Transform.m_Position, m_Rotation = generated.Transform.m_Rotation
                    });
                    retainedSubmission = submission;
                    if (areas != 0)
                    {
                        if (AreaValidationInputFailure(areas, areaNodes) is { } failure) throw new Rejection(failure);
                        if (world.GetExistingSystemManaged<Game.Areas.SubAreaReferencesSystem>() is not { Enabled: true })
                            throw new Rejection("BUILDING_UPGRADE_AREA_REGISTRATION_UNAVAILABLE");
                        var payload = new ObjectDefinitionPayload(world, upgrade.Creation, upgrade.Object, areaInputs!.ToArray());
                        try
                        {
                            GenerateAttachedAreas(payload, owner, requireScope,
                                roots => submission.PrepareAreas(world, staged.Root, roots, requireScope), keepDefinition: true, keepTriangles: networks != 0);
                            Require(submission.Areas != null, "BUILDING_UPGRADE_AREA_NOT_VALIDATED");
                        }
                        catch (ScopedAreaGenerator.Rejection reason) { throw new Rejection(reason.Message); }
                    }
                    RoadCandidateGraph? network = null;
                    if (networks != 0)
                    {
                        var prepared = CaptureNetworkValidation(world, networks, () => courses!.ToArray(), owner, requireScope,
                            price: true, usePrepared: graph => network = graph, keepPrepared: true, jointAreas: submission.Areas,
                            observeExisting: true, requireJointAreas: areas != 0);
                        Require(network.HasValue && prepared.Cost.HasValue, prepared.Failure ?? "BUILDING_UPGRADE_NETWORK_NOT_VALIDATED");
                        var attached = network!.Value;
                        Require(submission.MatchesQuote(generated, prepared.Cost!.Value, attached.HasLinkedAttachment), "BUILDING_QUOTE_CHANGED");
                        submittedNetwork = attached.Composition.AttachmentRegistration;
                        Require(submittedNetwork != null, "BUILDING_UPGRADE_NETWORK_NOT_VALIDATED");
                    }
                    source = world;
                    submittedLayout = layout;
                    submittedFrame = new NativeFrameProgress(clock);
                    submittedPlacement = generated.Transform;
                    submission.Run(producer, owner, staged.Root, generated, manager, requireScope,
                        (binding, preparedParent.Generated, RequireCurrent), network);
                    return null;

                    void RequireCurrent()
                    {
                        requireScope();
                        var current = RequireFixedSelection(world, building, asset, (int)command.Slot, command.Upgrade.NativeId);
                        var currentPoint = current.Point!.Value;
                        Require(currentPoint.m_Position.Equals(point.m_Position) && currentPoint.m_Rotation.Equals(point.m_Rotation) &&
                            layout!.MatchesMembership(world.EntityManager, current), "UPGRADE_CHANGED");
                    }
                }, fixedUpgrade: query);
            var native = submission.Result(error, upgrading: true);
            var receipt = BuildingBuildFinished.FixedUpgrade(operationId, native.State, native.Reason,
                native.State == SubmissionKnowledge.Submitted ? (building.Index, building.Version) : null,
                native.State == SubmissionKnowledge.Submitted ? (native.Building.Index, native.Building.Version) : null,
                native.Charge, native.NotificationQueued);
            if (native.State != SubmissionKnowledge.Submitted || source == null || submittedLayout == null) return Task.FromResult(receipt);
            pendingUpgradeRegistration = new UpgradeRegistration(receipt, scope, source, building, native.Building, asset,
                submittedFrame, submittedLayout, submittedPlacement, submission.Areas, submittedNetwork);
            return pendingUpgradeRegistration.Completion.Task;

            Task<BuildingBuildFinished> Reject(string reason) =>
                Task.FromResult(BuildingBuildFinished.FixedUpgrade(operationId, SubmissionKnowledge.NotSubmitted, reason));
        }

        private static NativeBuildingUpgrades.Selection RequireFixedSelection(World world, Entity building, Entity asset, int slot, string nativeId)
        {
            if (NativeBuildingUpgrades.Select(world, building, asset, slot, nativeId, out var selection) is { } reason)
                throw new Rejection(reason);
            Require(selection.Mode == "fixed", "UPGRADE_MODE_UNSUPPORTED");
            Require(!selection.Locked, "UPGRADE_LOCKED");
            Require(selection.LocalLimit != "reached" && selection.CityLimit != "reached", "UPGRADE_LIMIT_REACHED");
            Require(selection.LocalLimit != "unknown" && selection.CityLimit != "unknown", "UPGRADE_LIMIT_UNCONFIRMED");
            Require(selection.Point.HasValue, "PARENT_LAYOUT_UNAVAILABLE");
            return selection;
        }

        internal void ObserveUpgradeRegistration(WorldContextTracker? context)
        {
            if (pendingUpgradeRegistration is not { } pending) return;
            try
            {
                if (context == null || !context.AllowsWorld(pending.Scope.InstanceId, pending.Scope.Generation) ||
                    !ReferenceEquals(update.World, pending.World) || !pending.World.IsCreated ||
                    NativeMenuBindings.ReadyManager(pending.Scope) == null)
                {
                    StopUpgradeRegistration();
                    return;
                }
                if (pending.Frame.HasAdvanced())
                {
                    var entities = pending.World.EntityManager;
                    entities.CompleteDependencyBeforeRO<InstalledUpgrade>();
                    if (NativeBuildingUpgrades.IsRegisteredUpgrade(entities, pending.Parent, pending.Child, pending.Asset, pending.Placement) &&
                        pending.Layout.MatchesMembership(entities, pending.Child) && pending.Areas?.IsRegistered(entities) != false &&
                        pending.Network?.Matches(entities) != false)
                    {
                        FinishUpgradeRegistration(registered: true);
                        return;
                    }
                }
                if (Stopwatch.GetTimestamp() - pending.StartedAt >= 2 * Stopwatch.Frequency) StopUpgradeRegistration();
            }
            catch (Exception) { StopUpgradeRegistration(); }
        }

        internal void StopUpgradeRegistration() => FinishUpgradeRegistration(registered: false);

        private void FinishUpgradeRegistration(bool registered)
        {
            if (pendingUpgradeRegistration is not { } pending) return;
            pendingUpgradeRegistration = null;
            var receipt = pending.Receipt;
            string reason = receipt.ReasonCode == "FIXED_UPGRADE_PUBLISHED"
                ? registered ? "FIXED_UPGRADE_REGISTERED" : "FIXED_UPGRADE_REGISTRATION_UNCONFIRMED"
                : receipt.ReasonCode;
            pending.Completion.TrySetResult(BuildingBuildFinished.FixedUpgrade(receipt.OperationId, receipt.Submission,
                reason, receipt.Building, receipt.Upgrade, receipt.Charge, receipt.NotificationQueued, registered));
        }

        private sealed class UpgradeRegistration
        {
            internal readonly BuildingBuildFinished Receipt;
            internal readonly WorldContextSnapshot Scope;
            internal readonly World World;
            internal readonly Entity Parent, Child, Asset;
            internal readonly NativeFrameProgress Frame;
            internal readonly NativeFixedUpgradeDefinition Layout;
            internal readonly Transform Placement;
            internal readonly FixedUpgradeAreaPlacement? Areas;
            internal readonly AttachedRoadRegistration? Network;
            internal readonly long StartedAt = Stopwatch.GetTimestamp();
            internal readonly TaskCompletionSource<BuildingBuildFinished> Completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            internal UpgradeRegistration(BuildingBuildFinished receipt, WorldContextSnapshot scope, World world,
                Entity parent, Entity child, Entity asset, NativeFrameProgress frame, NativeFixedUpgradeDefinition layout,
                Transform placement, FixedUpgradeAreaPlacement? areas, AttachedRoadRegistration? network)
            {
                Receipt = receipt; Scope = scope; World = world; Parent = parent; Child = child; Asset = asset;
                Frame = frame; Layout = layout; Placement = placement; Areas = areas; Network = network;
            }
        }
    }
}
