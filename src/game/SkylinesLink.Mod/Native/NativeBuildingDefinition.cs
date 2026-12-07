using System;
using System.Collections.Generic;
using System.Globalization;
using Colossal.Entities;
using Game;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Buildings;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using AgeMask = Game.Tools.AgeMask;
using PlacementFlags = Game.Objects.PlacementFlags;
using Transform = Game.Objects.Transform;
using AreaValidation = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedAreaValidation;
using AreaObserved = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedAreaValidationObserved;
using AreaUnavailable = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedAreaValidationUnavailable;
using AreaIssue = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedAreaValidationObservedIssuesItem;
using ExistingEntity = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedAreaValidationObservedIssuesItemExistingEntity;
using NetworkValidation = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedNetworkValidation;
using NetworkObserved = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedNetworkValidationObserved;
using NetworkUnavailable = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedNetworkValidationUnavailable;
using NetworkIssue = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedNetworkValidationObservedIssuesItem;
using NetworkCandidate = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedNetworkValidationObservedIssuesItemAgainstCandidate;
using NetworkExisting = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedNetworkValidationObservedIssuesItemAgainstExisting;
using EdgeValidation = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidation;
using EdgeObserved = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObserved;
using EdgeIssue = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItem;
using EdgeUnavailable = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationUnavailable;
using EdgeSource = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemSourceCandidate;
using EdgeCandidate = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemAgainstCandidate;
using EdgeExisting = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemAgainstExisting;
using EdgeSourceExisting = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemSourceExisting;
using RoadGeometry = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObserved;
using RoadGeometryUnavailable = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryUnavailable;
using UpgradeCost = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNativeCost;
using UpgradeCostObserved = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNativeCostObserved;
using UpgradeCostUnavailable = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNativeCostUnavailable;
using UpgradeSite = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedObjectSite;
using UpgradeSiteObserved = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedObjectSiteObserved;
using UpgradeSiteUnavailable = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedObjectSiteUnavailable;
using UpgradeSiteIssue = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedObjectSiteObservedIssuesItem;
using UpgradeAreas = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedAreaValidation;
using UpgradeAreasObserved = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedAreaValidationObserved;
using UpgradeAreasUnavailable = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedAreaValidationUnavailable;
using UpgradeAreaIssue = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedAreaValidationObservedIssuesItem;
using UpgradeNetwork = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidation;
using UpgradeExistingConnections = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnections;
using UpgradeExistingConnection = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsConnectionsItem;
using JointValidation = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidation;
using JointObserved = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObserved;
using JointUnavailable = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationUnavailable;
using JointIssue = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedIssuesItem;
using JointSourceCandidate = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedIssuesItemSourceCandidate;
using JointSourceExisting = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedIssuesItemSourceExisting;
using JointAgainstCandidate = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedIssuesItemAgainstCandidate;
using JointAgainstExisting = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedIssuesItemAgainstExisting;
using JointLanes = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedLaneValidation;
using JointLanesObserved = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedLaneValidationObserved;
using JointLanesUnavailable = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedLaneValidationUnavailable;
using JointLaneConnection = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedLaneValidationObservedConnectionsItem;
using JointLaneCandidate = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedLaneValidationObservedConnectionsItemEndpointCandidate;
using JointLaneMarker = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedLaneValidationObservedConnectionsItemEndpointMarker;
using LinkedPrice = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedConstructionQuoteObservedLinkedNetwork;
using LinkedRoadPrice = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedConstructionQuoteObservedLinkedNetworkExistingRoadsItem;
using UpgradeNetworkObserved = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationObserved;
using UpgradeNetworkUnavailable = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationUnavailable;
using UpgradeNetworkIssue = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationObservedIssuesItem;
using UpgradeNetworkCandidate = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationObservedIssuesItemAgainstCandidate;
using UpgradeNetworkExisting = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationObservedIssuesItemAgainstExisting;
using UpgradeQuote = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedConstructionQuote;
using UpgradeQuoteObserved = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedConstructionQuoteObserved;
using UpgradeQuoteUnavailable = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedConstructionQuoteUnavailable;
using Course = SkylinesLink.Mod.Native.ObjectDefinitionPayload.CourseDefinition;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeBuildingDefinition
    {
        private readonly UpdateSystem update;
        private NativeDefinitionCapture? retained;
        private BuildingRootValidation? retainedValidation;
        private AreaGenerationExecution? retainedAreas;
        private NativeRoadNodes? retainedNetwork;
        private StandaloneBuildingSubmission? retainedSubmission;
        private FixedUpgradeAreaPlacement? retainedPreviewAreas;

        internal NativeBuildingDefinition(UpdateSystem update) { this.update = update; }

        internal bool Release()
        {
            if (retainedSubmission?.WorkJoined == false || retainedNetwork?.MayHaveReaders == true) return false;
            if (retainedNetwork?.Release() == true) retainedNetwork = null;
            if (retainedNetwork != null) return false;
            if (retainedPreviewAreas?.Release() == true) retainedPreviewAreas = null;
            if (retainedPreviewAreas != null) return false;
            if (retainedSubmission != null)
            {
                if (!retainedSubmission.Release()) return false;
                retainedSubmission = null;
            }
            if (retainedAreas?.ResourcesReleased == true) retainedAreas = null;
            if (retainedAreas == null && retainedNetwork == null && retainedValidation?.Release() == true) retainedValidation = null;
            if (retained?.Release() == true) retained = null;
            return retainedAreas == null && retainedNetwork == null && retainedValidation == null && retained == null;
        }

        internal BuildingDefinitionResultV5 Capture(WorldContextTracker context, WorldContextSnapshot scope, BuildingDefinitionQueryV4 query) =>
            CaptureNew(context, scope, query) ?? Unavailable("CAPTURE_FAILED");

        internal BuildingBuildFinished SubmitStandalone(string operationId, WorldContextTracker context, WorldContextSnapshot scope,
            BuildingBuildTarget target, Action<Action> applyIfCurrent)
        {
            if (target.IsFixedUpgrade) throw new ArgumentException("Expected a standalone building target.", nameof(target));
            if (scope.InstanceId != target.InstanceId || scope.Generation != target.Generation)
                return new BuildingBuildFinished(operationId, SubmissionKnowledge.NotSubmitted, "SCOPE_CHANGED");
            var command = target.ToCommand();
            var quote = (Position(command.Quote.Position), Rotation(command.Quote.Rotation), target.ExpectedCost);
            Entity original = default;
            Transform? expectedOriginal = null;
            if (command.Relocation.HasValue)
            {
                var source = command.Relocation.Value;
                original = new Entity { Index = (int)source.Building.Index, Version = (int)source.Building.Version };
                expectedOriginal = new Transform { m_Position = Position(source.Position), m_Rotation = Rotation(source.Rotation) };
            }
            var submission = new StandaloneBuildingSubmission(quote, applyIfCurrent, expectedOriginal);
            var (_, error) = CaptureDefinition<object>(context, scope,
                new Entity { Index = (int)command.Asset.Index, Version = (int)command.Asset.Version }, command.Asset.NativeId,
                original, new float2((float)command.Pose.X, (float)command.Pose.Z), (float)command.Pose.HeadingDegrees,
                (manager, producer, point, graph, _, _, requireScope) =>
                {
                    ApplyStandalone(producer.World, manager, producer, point, graph, requireScope, submission);
                    return null;
                }, expectedOriginal);
            var receipt = submission.Result(error);
            return new BuildingBuildFinished(operationId, receipt.State, receipt.Reason,
                receipt.Building == Entity.Null ? null : (receipt.Building.Index, receipt.Building.Version), receipt.Charge, receipt.NotificationQueued);

            static float3 Position(List<double> value) => new((float)value[0], (float)value[1], (float)value[2]);
            static quaternion Rotation(List<double> value) => new((float)value[0], (float)value[1], (float)value[2], (float)value[3]);
        }

        private BuildingDefinitionResultV5? CaptureNew(WorldContextTracker context, WorldContextSnapshot scope, BuildingDefinitionQueryV4 query)
        {
            if (scope.InstanceId != query.Scope.InstanceId || scope.Generation.ToString(CultureInfo.InvariantCulture) != query.Scope.Generation)
                return Unavailable("SCOPE_CHANGED");
            var (result, error) = CaptureDefinition<BuildingDefinitionResultV5>(context, scope,
                new Entity { Index = (int)query.Asset.Index, Version = (int)query.Asset.Version }, query.Asset.NativeId,
                default, new float2((float)query.Pose.X, (float)query.Pose.Z), (float)query.Pose.HeadingDegrees,
                (_, producer, point, graph, _, _, requireScope) => ReadOutput(producer.World.EntityManager, producer, query, point, graph, requireScope));
            return error == null ? result : Unavailable(error);
        }

        internal BuildingRelocationDefinitionV2 CaptureRelocation(WorldContextTracker context, WorldContextSnapshot scope, BuildingRelocationQueryV2 query)
        {
            if (scope.InstanceId != query.Scope.InstanceId || scope.Generation.ToString(CultureInfo.InvariantCulture) != query.Scope.Generation)
                return UnavailableRelocation("SCOPE_CHANGED");
            var building = new Entity { Index = (int)query.Building.Index, Version = (int)query.Building.Version };
            var (result, error) = CaptureDefinition<BuildingRelocationDefinitionV2>(context, scope, default, null, building,
                new float2((float)query.Pose.X, (float)query.Pose.Z), (float)query.Pose.HeadingDegrees,
                (_, producer, point, _, original, _, requireScope) =>
                {
                    var root = ReadRelocationOutput(producer, point);
                    bool includeValidation = PlacementDefinitionReadBroker.IncludesRootValidation(query);
                    return new BuildingRelocationDefinitionV2Observed {
                        Kind = "observed",
                        Scope = new BuildingRelocationDefinitionV2ObservedScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                        Building = new BuildingRelocationDefinitionV2ObservedBuilding { Index = building.Index, Version = building.Version },
                        Pose = new BuildingRelocationDefinitionV2ObservedPose { X = query.Pose.X, Z = query.Pose.Z, HeadingDegrees = query.Pose.HeadingDegrees },
                        From = new BuildingRelocationDefinitionV2ObservedFrom { Position = Vector(original.m_Position), Rotation = QuaternionVector(original.m_Rotation) },
                        To = new BuildingRelocationDefinitionV2ObservedTo { Position = Vector(root.Object.m_Position), Rotation = QuaternionVector(root.Object.m_Rotation) },
                        RootValidation = includeValidation ? new(PrepareRoot(producer, root, requireScope, includeValidation: true, out _)!) : default
                    };
                });
            return result ?? UnavailableRelocation(error ?? "CAPTURE_FAILED");
        }

        internal BuildingUpgradeDefinitionResultV13 CaptureUpgrade(WorldContextTracker context, WorldContextSnapshot scope, BuildingUpgradeDefinitionQueryV5 query)
        {
            if (scope.InstanceId != query.Scope.InstanceId || scope.Generation.ToString(CultureInfo.InvariantCulture) != query.Scope.Generation)
                return new BuildingUpgradeDefinitionResultV13Unavailable { Kind = "unavailable", Reason = "SCOPE_CHANGED" };
            var asset = new Entity { Index = (int)query.Upgrade.Index, Version = (int)query.Upgrade.Version };
            var (result, error) = CaptureDefinition<BuildingUpgradeDefinitionResultV13>(context, scope, asset, query.Upgrade.NativeId,
                default, default, 0, (_, producer, point, graph, _, layout, requireScope) =>
                {
                    bool includeCost = PlacementDefinitionReadBroker.IncludesCost(query);
                    bool includeSite = PlacementDefinitionReadBroker.IncludesObjectSite(query);
                    bool includeAreas = PlacementDefinitionReadBroker.IncludesAreaValidation(query);
                    bool includeNetwork = PlacementDefinitionReadBroker.IncludesNetworkValidation(query);
                    bool includeQuote = PlacementDefinitionReadBroker.IncludesQuote(query);
                    bool quoteEligible = includeQuote && graph.Objects == 0 &&
                        graph.Placeholders == 0 && graph.DeferredContent == 0;
                    var (parent, upgrade, existing, networks, areas, nodes, areaInputs, courseInputs) =
                        ReadUpgradeCommands(layout!, producer, point, graph, includeAreas || quoteEligible,
                            (includeNetwork || quoteEligible) && NativeConstructionBuild.RoadDefinitions, quoteEligible);
                    bool price = quoteEligible && layout!.PreservesExistingLayout;
                    bool readAreas = includeAreas || price;
                    bool readNetwork = includeNetwork || price;
                    requireScope();
                    bool stageAreas = readAreas && areas != 0 && AreaValidationInputFailure(areas, nodes) == null;
                    bool stageNetwork = readNetwork && networks != 0 && NetworkInputFailure(networks) == null;
                    var world = producer.World;
                    bool checkApply = price && includeSite && IsSupportedRootLayout(graph) &&
                        (networks == 0 || includeNetwork);
                    var preparation = checkApply ? new List<NativeBuildingRootCommands.Command>() : null;
                    bool stageSite = includeSite || stageAreas || stageNetwork;
                    var preview = includeCost || stageSite || price ? GenerateUpgradePreview(producer, upgrade, requireScope, preparation) : default;
                    var parentPreparation = checkApply && preview.Object.HasValue
                        ? GenerateUpgradeParent(producer, parent, upgrade.Owner, requireScope) : null;
                    var staged = stageSite ? StageUpgradePreview(producer, upgrade.Owner, preview, requireScope, preparation, parentPreparation) : default;
                    var site = includeSite ? ReadUpgradeSite(producer, preview.Object, staged, requireScope) : null;
                    string? objectApplication = null;
                    if (checkApply)
                    {
                        objectApplication = "unavailable";
                        if (site is UpgradeSiteObserved observed)
                        {
                            if (observed.Issues.Count != 0) objectApplication = "site-blocked";
                            else if (staged.Owner != null && parentPreparation is { } candidate && preview.Object is { } generated &&
                                CanPrepareUpgradeApplication(producer, staged.Owner, generated, upgrade, candidate.Generated, requireScope))
                                objectApplication = "prepared";
                        }
                    }
                    bool areaReady = areas == 0;
                    bool joint = areas != 0 && networks != 0 && objectApplication == "prepared";
                    Action<AttachedAreaOutput.GeneratedArea[]>? checkAreas = areas != 0 && objectApplication == "prepared"
                        ? roots => {
                            if (!FixedUpgradeAreaPlacement.CanPrepare(world, staged.Root, roots)) return;
                            if (joint)
                            {
                                retainedPreviewAreas = new FixedUpgradeAreaPlacement(world, staged.Root, roots);
                                retainedPreviewAreas.Stage(requireScope);
                            }
                            areaReady = true;
                        } : null;
                    var area = readAreas ? CaptureAreaValidation(world, upgrade, areas, nodes,
                        () => areaInputs!.ToArray(), staged.Owner, requireScope, checkAreas, keepTriangles: joint) : default;
                    bool networkReady = networks == 0;
                    Action<RoadCandidateGraph>? checkNetwork = networks != 0 && objectApplication == "prepared" && areaReady
                        ? candidate => networkReady = candidate.Composition.PrepareAttachedApply(candidate) == null : null;
                    var network = readNetwork ? CaptureNetworkValidation(world, networks,
                        () => courseInputs!.ToArray(), staged.Owner, requireScope, price, checkNetwork,
                        jointAreas: areaReady ? retainedPreviewAreas : null, observeExisting: includeNetwork, requireJointAreas: areas != 0) : default;
                    var constructionQuote = includeQuote ? price ? ReadUpgradeQuote(world, preview, area.Cost, network.Cost, network.Existing?.Price) :
                        QuoteUnavailable("LAYOUT_UNSUPPORTED") : null;
                    if (objectApplication == "prepared" && (!areaReady || !networkReady ||
                        constructionQuote is not UpgradeQuoteObserved))
                        objectApplication = "unavailable";
                    requireScope();
                    return new BuildingUpgradeDefinitionResultV13Observed {
                        Kind = "observed", Scope = new() { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                        Building = new() { Index = query.Building.Index, Version = query.Building.Version },
                        Upgrade = new() { Index = asset.Index, Version = asset.Version, NativeId = query.Upgrade.NativeId },
                        Slot = query.Slot, Position = Vector(upgrade.Object.m_Position), Rotation = QuaternionVector(upgrade.Object.m_Rotation),
                        ExistingUpgrades = existing, NewNetworkCourses = networks, NewAreas = areas,
                        NativeCost = includeCost ? new(ReadUpgradeCost(preview)) : default,
                        ObjectSite = site != null ? new(site) : default,
                        AreaValidation = includeAreas ? new(ReadUpgradeAreas(area)) : default,
                        NetworkValidation = includeNetwork ? new(ProjectUpgradeNetwork(networks, network)) : default,
                        ConstructionQuote = constructionQuote != null ? new(constructionQuote) : default,
                        ObjectApplication = objectApplication != null ? new(objectApplication) : default
                    };
                }, fixedUpgrade: query);
            return result ?? new BuildingUpgradeDefinitionResultV13Unavailable { Kind = "unavailable", Reason = error ?? "CAPTURE_FAILED" };
        }

        private static (NativeDefinitionCommands.Target Parent, NativeDefinitionCommands.Target Upgrade, int Existing, int Networks, int Areas, int Nodes,
            List<ObjectDefinitionPayload.AreaDefinition>? AreaInputs, List<Course>? CourseInputs) ReadUpgradeCommands(NativeFixedUpgradeDefinition layout,
            ObjectDefinitionProducer producer, ControlPoint point, NativeBuildingDefinitionGraph.Facts graph,
            bool includeAreas, bool includeNetwork, bool inspectRetention)
        {
            try { return layout.ReadOutput(producer, point, graph, includeAreas, includeNetwork, inspectRetention); }
            catch (Exception) { throw new Rejection("NATIVE_COMMANDS_INVALID"); }
        }

        private static (NativeBuildingRootCommands.Result Generated, List<NativeBuildingRootCommands.Command> Commands)? GenerateUpgradeParent(
            ObjectDefinitionProducer producer, NativeDefinitionCommands.Target parent, OwnerDefinition owner, Action requireScope)
        {
            if (BuildingRootGeneration.Current is not { } generator) return null;
            var commands = new List<NativeBuildingRootCommands.Command>();
            try { return (generator.GenerateFixedUpgradeParent(producer, parent, owner, requireScope, commands.Add), commands); }
            catch (Rejection) { throw; }
            catch (Exception) { return null; }
        }

        private static (NativeBuildingRootCommands.Result? Object, uint Frame, string? Failure) GenerateUpgradePreview(
            ObjectDefinitionProducer producer, NativeDefinitionCommands.Target upgrade, Action requireScope,
            List<NativeBuildingRootCommands.Command>? preparation)
        {
            requireScope();
            if (BuildingRootGeneration.Current is not { } generator) return (null, 0, "SDK_UNSUPPORTED");
            var world = producer.World;
            if (world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation) return (null, 0, "SOURCE_UNAVAILABLE");
            uint frame = simulation.frameIndex;
            try
            {
                Action<NativeBuildingRootCommands.Command>? observe = preparation == null ? null : preparation.Add;
                var result = generator.GenerateFixedUpgrade(producer, upgrade, requireScope, observe);
                requireScope();
                if (!ReferenceEquals(world.GetExistingSystemManaged<SimulationSystem>(), simulation) || simulation.frameIndex != frame)
                    return (null, frame, "GENERATION_UNCONFIRMED");
                return (result, frame, null);
            }
            catch (Rejection) { throw; }
            catch (Exception) { return (null, frame, "GENERATION_UNCONFIRMED"); }
        }

        private static UpgradeCost ReadUpgradeCost((NativeBuildingRootCommands.Result? Object, uint Frame, string? Failure) preview) =>
            preview.Object is { } generated
                ? new UpgradeCostObserved { Kind = "observed", InitialObjectCost = generated.Temp.m_Cost, SimulationFrame = preview.Frame }
                : new UpgradeCostUnavailable { Kind = "unavailable", Reason = preview.Failure is "SDK_UNSUPPORTED" or "SOURCE_UNAVAILABLE"
                    ? preview.Failure : "VALUE_UNCONFIRMED" };

        private static UpgradeQuote ReadUpgradeQuote(World world,
            (NativeBuildingRootCommands.Result? Object, uint Frame, string? Failure) preview, long? areas, long? network,
            NativeRoadQuote.AttachedCost? linked)
        {
            if (preview.Object is not { } generated) return QuoteUnavailable("OBJECT_COST_UNCONFIRMED");
            if (world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation ||
                world.GetExistingSystemManaged<CitySystem>() is not { } city ||
                !world.EntityManager.TryGetComponent<PlayerMoney>(city.City, out var funds))
                return QuoteUnavailable("SOURCE_UNAVAILABLE");
            if (simulation.frameIndex != preview.Frame) return QuoteUnavailable("SOURCE_CHANGED");
            if (funds.m_Unlimited) return QuoteUnavailable("UNLIMITED_MONEY");
            return ComposeUpgradeQuote(generated.Temp.m_Cost, areas, network, funds.money, preview.Frame, linked);
        }

        internal static UpgradeQuote ComposeUpgradeQuote(int objectCost, long? areaCost, long? networkCost, int treasury, uint frame,
            NativeRoadQuote.AttachedCost? linked = null)
        {
            if (areaCost is not { } area || area < 0 || area > int.MaxValue) return QuoteUnavailable("AREA_COST_UNCONFIRMED");
            if (networkCost is not { } network || network < -int.MaxValue || network > int.MaxValue ||
                (linked is { } price ? price.Net != network || price.RelatedRoads is not { Count: > 0 } : network < 0))
                return QuoteUnavailable("NETWORK_COST_UNCONFIRMED");
            long maximumDebit = (long)objectCost + area + (linked?.Debits ?? network);
            long total = (long)objectCost + area + network;
            if (objectCost < 0 || maximumDebit > int.MaxValue || total > int.MaxValue) return QuoteUnavailable("VALUE_UNCONFIRMED");
            return new UpgradeQuoteObserved { Kind = "observed", ObjectCost = objectCost, AreaCost = area,
                NetworkCost = network, TotalCost = total, Treasury = treasury, Covered = Math.Max(0, treasury) >= total,
                SimulationFrame = frame, LinkedNetwork = linked is { } breakdown ? new(ProjectLinkedPrice(breakdown)) : default };
        }

        private static LinkedPrice ProjectLinkedPrice(NativeRoadQuote.AttachedCost price)
        {
            var roads = new List<LinkedRoadPrice>(price.RelatedRoads!.Count);
            foreach (var row in price.RelatedRoads)
                roads.Add(new() { Road = new() { Index = row.Edge.Index, Version = row.Edge.Version }, Amount = row.Amount });
            return new() { NewSegmentsCost = price.NewSegments, ExistingRoads = roads };
        }

        private static UpgradeQuoteUnavailable QuoteUnavailable(string reason) => new() { Kind = "unavailable", Reason = reason };

        private (BuildingRootValidation? Owner, Entity Root, string? Failure) StageUpgradePreview(
            ObjectDefinitionProducer producer, OwnerDefinition parent,
            (NativeBuildingRootCommands.Result? Object, uint Frame, string? Failure) preview, Action requireScope,
            IReadOnlyList<NativeBuildingRootCommands.Command>? preparation,
            (NativeBuildingRootCommands.Result Generated, List<NativeBuildingRootCommands.Command> Commands)? parentPreparation,
            bool verifyReferences = true)
        {
            if (preview.Object is not { } generated) return (null, Entity.Null, preview.Failure ?? "GENERATION_UNCONFIRMED");
            try
            {
                var owner = new BuildingRootValidation(producer.World, fixedUpgrade: true,
                    verifyReferences: verifyReferences && preparation != null);
                retainedValidation = owner;
                var failure = owner.StageFixedUpgrade(generated, producer.CapturedFixedUpgradeOwner, parent, requireScope, out var staged,
                    preparation, parentPreparation);
                return failure == null ? (owner, staged, null) : (null, Entity.Null, failure);
            }
            catch (Rejection) { throw; }
            catch (Exception) { return (null, Entity.Null, "CAPTURE_FAILED"); }
        }

        private static bool CanPrepareUpgradeApplication(ObjectDefinitionProducer producer, BuildingRootValidation owner,
            NativeBuildingRootCommands.Result generated, NativeDefinitionCommands.Target definition,
            NativeBuildingRootCommands.Result generatedParent, Action requireScope)
        {
            if (!owner.NativeParentStaged || BuildingRootApply.Current is not { } apply) return false;
            try
            {
                var binding = owner.RequireAttachmentOwner(producer.World, new OwnerDefinition {
                    m_Prefab = generated.Prefab, m_Position = definition.Object.m_Position, m_Rotation = definition.Object.m_Rotation
                });
                using var parentOutput = new EntityCommandBuffer(Allocator.TempJob);
                apply.PrepareUpgradeParent(producer, binding.ShadowParent, generatedParent, parentOutput, requireScope);
                using var output = new EntityCommandBuffer(Allocator.TempJob);
                apply.Prepare(producer, binding.Direct, generated, output, requireScope, binding);
                owner.VerifyUpgradeReferences(apply, producer, generated, binding, requireScope);
                return true;
            }
            catch (Rejection) { throw; }
            catch (Exception) { return false; }
        }

        private static UpgradeSite ReadUpgradeSite(ObjectDefinitionProducer producer, NativeBuildingRootCommands.Result? generated,
            (BuildingRootValidation? Owner, Entity Root, string? Failure) staged, Action requireScope)
        {
            if (generated is not { } root || staged.Owner == null) return UnavailableSite(staged.Failure ?? "CAPTURE_FAILED");
            try
            {
                var validation = staged.Owner.Read(producer, root, staged.Root, requireScope);
                if (validation is BuildingDefinitionResultV5ObservedRootValidationUnavailable missing) return UnavailableSite(missing.Reason);
                var input = (BuildingDefinitionResultV5ObservedRootValidationObserved)validation;
                var issues = new List<UpgradeSiteIssue>(input.Issues.Count);
                foreach (var issue in input.Issues)
                {
                    var mapped = new UpgradeSiteIssue { Code = issue.Code, Severity = issue.Severity, Position = issue.Position };
                    if (issue.Against.HasValue)
                    {
                        var against = issue.Against.Value;
                        mapped.Against = new(new() { Index = against.Index, Version = against.Version });
                    }
                    issues.Add(mapped);
                }
                return new UpgradeSiteObserved { Kind = "observed", Issues = issues };
            }
            catch (Rejection) { throw; }
            catch (Exception) { return UnavailableSite("CAPTURE_FAILED"); }

            static UpgradeSiteUnavailable UnavailableSite(string reason) => new() { Kind = "unavailable", Reason = reason };
        }

        private (T? Result, string? Error) CaptureDefinition<T>(WorldContextTracker context, WorldContextSnapshot scope,
            Entity asset, string? expectedId, Entity original, float2 destination, float heading,
            Func<GameManager, ObjectDefinitionProducer, ControlPoint, NativeBuildingDefinitionGraph.Facts, Transform, NativeFixedUpgradeDefinition?, Action, T?> consume,
            Transform? expectedOriginal = null, BuildingUpgradeDefinitionQueryV5? fixedUpgrade = null)
            where T : class
        {
            if (retained != null || retainedValidation != null || retainedAreas != null || retainedNetwork != null ||
                retainedSubmission != null || retainedPreviewAreas != null)
                return (null, "RESOURCE_RELEASE_UNCONFIRMED");
            var manager = NativeMenuBindings.ReadyManager(scope);
            var world = update.World;
            if (manager == null || world is not { IsCreated: true } ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update) ||
                world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs ||
                world.GetExistingSystemManaged<CityConfigurationSystem>() is not { } configuration ||
                world.GetExistingSystemManaged<ToolSystem>() is not { } tools ||
                world.GetExistingSystemManaged<Game.Objects.SearchSystem>() == null ||
                world.GetExistingSystemManaged<TerrainSystem>() == null ||
                world.GetExistingSystemManaged<WaterSystem>() == null)
                return (null, "SOURCE_UNAVAILABLE");
            if (!ObjectDefinitionProducer.Supported || fixedUpgrade != null && !NativeConstructionBuild.FixedUpgradeDefinitions)
                return (null, "SDK_UNSUPPORTED");

            var entities = world.EntityManager;
            var activeTool = tools.activeTool;
            var selected = tools.selected;
            int selectedIndex = tools.selectedIndex;
            var theme = configuration.defaultTheme;
            bool leftHandTraffic = configuration.leftHandTraffic;
            T? result = null;
            string? failure = null;
            Transform originalTransform = default;
            var fixedOwner = fixedUpgrade == null ? Entity.Null : new Entity { Index = (int)fixedUpgrade.Building.Index, Version = (int)fixedUpgrade.Building.Version };
            NativeBuildingUpgrades.Selection upgradeSelection = default;
            NativeFixedUpgradeDefinition? layout = null;
            try
            {
                RequireScope();
                if (original != Entity.Null)
                {
                    var (originalAsset, transform) = ReadOriginal(entities, original);
                    Require(asset == Entity.Null || asset == originalAsset, "ASSET_ID_CHANGED");
                    Require(!expectedOriginal.HasValue || expectedOriginal.Value.Equals(transform), "BUILDING_RELOCATION_SOURCE_CHANGED");
                    asset = originalAsset;
                    originalTransform = transform;
                }
                if (fixedUpgrade == null) ReadPlacement();
                else ReadFixedUpgrade();
                if (!ObjectDefinitionPatchProbe.Observe(allowMissingHarmony: true).Qualified) return (null, "PATCH_UNSUPPORTED");
                var capture = new NativeDefinitionCapture(world);
                retained = capture;
                capture.AddBarrier();
                RequireScope();
                capture.AddProducer();
                RequireScope();
                if (!ObjectDefinitionPatchProbe.Observe(allowMissingHarmony: true).Qualified) throw new Rejection("PATCH_UNSUPPORTED");
                // Registration callbacks can change prefab buffers without changing the asset ID.
                RequireOriginalUnchanged();
                var placement = fixedUpgrade == null ? ReadPlacement() : default;
                if (fixedUpgrade != null)
                {
                    upgradeSelection = ReadFixedUpgrade();
                    layout = NativeFixedUpgradeDefinition.ReadLayout(entities, fixedOwner, upgradeSelection) ??
                        throw new Rejection("PARENT_LAYOUT_UNAVAILABLE");
                }
                var graph = new NativeBuildingDefinitionGraph(entities, prefabs).Read(asset, requireQualifiedContent: true);
                Require(graph.Failure == null, "TEMPLATE_UNAVAILABLE");
                if (original != Entity.Null) Require(IsStandalone(graph), "BUILDING_NOT_RELOCATABLE");
                var point = upgradeSelection.Point ?? GroundPoint(world, entities, asset, placement, destination, heading);
                RequireScope();
                capture.Producer!.CaptureOnce(capture.Barrier!, asset, theme, leftHandTraffic, point, default,
                    fixedUpgrade == null ? AgeMask.Sapling : AgeMask.None, original, fixedOwner);
                RequireScope();
                result = consume(manager, capture.Producer, point, graph, originalTransform, layout, RequireScope);
            }
            catch (Rejection error) { failure = error.Message; }
            catch (NativeDefinitionCapture.CaptureFailure error) when (error.Message == "SOURCE_UNAVAILABLE")
            { failure = "SOURCE_UNAVAILABLE"; }
            catch (Exception) { failure = "CAPTURE_FAILED"; }
            finally { Release(); }
            if (retained != null || retainedValidation != null || retainedAreas != null || retainedNetwork != null ||
                retainedSubmission != null || retainedPreviewAreas != null)
                return (null, "RESOURCE_RELEASE_UNCONFIRMED");
            if (!StillCurrent()) return (null, "SCOPE_CHANGED");
            if (original != Entity.Null && result != null)
            {
                try { RequireOriginalUnchanged(); }
                catch (Rejection error) { return (null, error.Message); }
            }
            if (fixedUpgrade != null && result != null)
            {
                try
                {
                    var current = ReadFixedUpgrade();
                    var point = current.Point!.Value;
                    var captured = upgradeSelection.Point!.Value;
                    Require(point.m_Position.Equals(captured.m_Position) && point.m_Rotation.Equals(captured.m_Rotation) &&
                        layout!.MatchesMembership(entities, current), "UPGRADE_CHANGED");
                }
                catch (Rejection error) { return (null, error.Message); }
            }
            return (result, failure);

            bool StillCurrent() => context.AllowsWorld(scope.InstanceId, scope.Generation) &&
                ReferenceEquals(NativeMenuBindings.ReadyManager(scope), manager) && ReferenceEquals(update.World, world) && world.IsCreated &&
                ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update) &&
                ReferenceEquals(world.GetExistingSystemManaged<PrefabSystem>(), prefabs) &&
                ReferenceEquals(world.GetExistingSystemManaged<CityConfigurationSystem>(), configuration) &&
                ReferenceEquals(world.GetExistingSystemManaged<ToolSystem>(), tools) &&
                ReferenceEquals(tools.activeTool, activeTool) && tools.selected == selected && tools.selectedIndex == selectedIndex &&
                configuration.defaultTheme == theme && configuration.leftHandTraffic == leftHandTraffic;

            void RequireScope() => Require(StillCurrent(), "SCOPE_CHANGED");

            void RequireOriginalUnchanged()
            {
                if (original == Entity.Null) return;
                var (currentAsset, currentTransform) = ReadOriginal(entities, original);
                Require(currentAsset == asset && currentTransform.Equals(originalTransform), "BUILDING_CHANGED");
            }

            NativeBuildingUpgrades.Selection ReadFixedUpgrade()
            {
                Require(tools.actionMode == GameMode.Game, "SOURCE_UNAVAILABLE");
                var selection = RequireFixedSelection(world, fixedOwner, asset, (int)fixedUpgrade!.Slot, fixedUpgrade.Upgrade.NativeId);
                Require(entities.TryGetComponent<ObjectData>(asset, out var data) && data.m_Archetype.Valid &&
                    !entities.HasComponent<AssetStampData>(asset) && !entities.HasComponent<NetObjectData>(asset) &&
                    (!entities.TryGetBuffer<PlaceholderObjectElement>(asset, true, out var variants) || variants.Length == 0),
                    "TEMPLATE_UNAVAILABLE");
                return selection;
            }

            PlaceableObjectData ReadPlacement()
            {
                if (!NativePlacementAssets.TryGetRegistered(entities, prefabs, asset, out var prefab)) throw new Rejection("ASSET_UNAVAILABLE");
                var id = NativePlacementAssets.ReadNativeId(prefabs, prefab!);
                Require(id != null, "ASSET_UNAVAILABLE");
                Require(expectedId == null || id == expectedId, "ASSET_ID_CHANGED");
                Require(NativePlacementAssets.BuildingKind(entities, asset, prefab!) == "building" &&
                    entities.TryGetComponent<ObjectData>(asset, out var data) && data.m_Archetype.Valid &&
                    !entities.HasComponent<MovingObjectData>(asset) && !entities.HasComponent<CreatureSpawnData>(asset) &&
                    !entities.HasComponent<NetObjectData>(asset), "ASSET_NOT_STANDALONE");
                Require(!entities.HasEnabledComponent<Locked>(asset), "BUILDING_LOCKED");
                Require(!entities.TryGetBuffer<PlaceholderObjectElement>(asset, true, out var variants) || variants.Length == 0,
                    "TEMPLATE_UNAVAILABLE");
                var placement = entities.GetComponentData<PlaceableObjectData>(asset);
                Require(NativePlacementSurface.SupportsGround(entities, asset, placement), "PLACEMENT_MODE_UNAVAILABLE");
                return placement;
            }
        }

        private static (Entity Asset, Transform Transform) ReadOriginal(EntityManager entities, Entity entity)
        {
            if (!entities.Exists(entity) || !entities.HasComponent<Building>(entity) ||
                !entities.TryGetComponent<PrefabRef>(entity, out var prefab) || !entities.TryGetComponent<Transform>(entity, out var transform) ||
                entities.HasComponent<Temp>(entity) || entities.HasComponent<Deleted>(entity) ||
                entities.HasComponent<Hidden>(entity) || entities.HasComponent<Disabled>(entity))
                throw new Rejection("BUILDING_UNAVAILABLE");
            if (entities.HasComponent<Owner>(entity) || entities.HasComponent<Game.Objects.Attached>(entity) ||
                entities.HasComponent<Game.Objects.Attachment>(entity) || entities.HasComponent<Destroyed>(entity) ||
                entities.HasComponent<Game.Buildings.ServiceUpgrade>(entity) || entities.HasComponent<Game.Routes.TransportStop>(entity) ||
                entities.HasComponent<PlaceholderBuildingData>(prefab.m_Prefab) ||
                entities.HasComponent<SpawnableBuildingData>(prefab.m_Prefab) && !entities.HasComponent<SignatureBuildingData>(prefab.m_Prefab) ||
                HasEntries<Game.Objects.SubObject>() || HasEntries<Game.Net.SubNet>() || HasEntries<Game.Areas.SubArea>() ||
                HasEntries<InstalledUpgrade>() || !math.all(math.isfinite(transform.m_Position)) ||
                math.any(math.abs(transform.m_Position) > 1000000f) || !math.all(math.isfinite(transform.m_Rotation.value)) ||
                math.any(math.abs(transform.m_Rotation.value) > 1f) ||
                math.abs(math.lengthsq(transform.m_Rotation.value) - 1f) > 0.0001f)
                throw new Rejection("BUILDING_NOT_RELOCATABLE");
            return (prefab.m_Prefab, transform);

            bool HasEntries<TBuffer>() where TBuffer : unmanaged, IBufferElementData =>
                entities.TryGetBuffer<TBuffer>(entity, true, out var entries) && entries.Length != 0;
        }

        private static bool IsStandalone(NativeBuildingDefinitionGraph.Facts graph) =>
            IsSupportedRootLayout(graph) && graph.RootNets == 0 && graph.RootAreas == 0 && graph.RootOutputNodes == 0;

        private static bool IsSupportedRootLayout(NativeBuildingDefinitionGraph.Facts graph) =>
            graph.RootObjects == 0 &&
            graph.Requirements == 0 && graph.Placeholders == 0 && graph.DeferredContent == 0;

        private void ApplyStandalone(World world, GameManager manager, ObjectDefinitionProducer producer, ControlPoint point,
            NativeBuildingDefinitionGraph.Facts graph, Action requireScope, StandaloneBuildingSubmission submission)
        {
            bool ownedPoint = producer.CapturedOriginal == Entity.Null && graph.RootNets == 1 && graph.RootAreas == 0 &&
                graph.RootOutputNodes == 0 && IsSupportedRootLayout(graph);
            Require(IsStandalone(graph) || ownedPoint, "BUILDING_ATTACHMENTS_UNSUPPORTED");
            NativeDefinitionCommands.NewPlacement? placement = producer.CapturedOriginal == Entity.Null
                ? ReadPlacementOutput(producer, point, graph, copyAreaNodes: false) : null;
            var root = placement?.Root ?? ReadRelocationOutput(producer, point);
            if (BuildingRootGeneration.Current is not { } generation)
                throw new Rejection("SDK_UNSUPPORTED");
            var commands = new List<NativeBuildingRootCommands.Command>(12);
            var generated = generation.Generate(producer, root.Creation, root.Object, default, requireScope, commands.Add);
            Require(submission.MatchesQuote(generated), "BUILDING_QUOTE_CHANGED");
            var owner = new BuildingRootValidation(world);
            retainedValidation = owner;
            if (owner.Stage(generated, requireScope, out var staged, commands) is { } reason) throw new Rejection(reason);
            retainedSubmission = submission;
            RoadCandidateGraph? network = null;
            if (ownedPoint)
            {
                var attachment = new NativeRoadNodes(world);
                retainedNetwork = attachment;
                try { network = attachment.PrepareOwnedPoint(placement!.Value.CopyCourses(), owner, () => { requireScope(); return true; }); }
                catch (InvalidOperationException error) { throw new Rejection(NetworkReason(error.Message)); }
            }
            submission.Run(producer, owner, staged, generated, manager, requireScope, network: network);
        }

        private static ControlPoint GroundPoint(World world, EntityManager entities, Entity asset, PlaceableObjectData placement,
            float2 destination, float heading)
        {
            var flags = placement.m_Flags;
            if (world.GetExistingSystemManaged<TerrainSystem>() is not { } terrainSystem) throw new Rejection("TERRAIN_UNAVAILABLE");
            var terrain = terrainSystem.GetHeightData();
            Require(terrain.isCreated && NativePlacementSurface.UsableGrid(terrain.resolution, terrain.scale, terrain.offset, terrain.heights.Length),
                "TERRAIN_UNAVAILABLE");
            var position = new float3(destination.x, 0f, destination.y);
            float height = GroundHeight(ref terrain, position, out var normal);
            position.y = height;
            var rotation = quaternion.RotateY(math.radians(heading));
            if ((flags & PlacementFlags.RoadSide) != 0 && entities.TryGetComponent<BuildingData>(asset, out var building))
                height = GroundHeight(ref terrain, BuildingUtils.CalculateFrontPosition(new Transform(position, rotation), building.m_LotSize.y), out _);

            float offset = placement.m_PlacementOffset.y;
            if ((flags & PlacementFlags.Floating) != 0)
            {
                if (world.GetExistingSystemManaged<WaterSystem>() is not { } waterSystem) throw new Rejection("TERRAIN_UNAVAILABLE");
                var water = waterSystem.GetSurfaceData(out var writers);
                Require(writers.IsCompleted, "TERRAIN_UNAVAILABLE");
                writers.Complete();
                Require(water.isCreated && water.hasDepths &&
                    NativePlacementSurface.UsableGrid(water.resolution, water.scale, water.offset, water.depths.Length) &&
                    NativePlacementSurface.TrySampleDepth(ref water, position, out _), "TERRAIN_UNAVAILABLE");
                _ = WaterUtils.SampleHeight(ref water, ref terrain, position, out float depth);
                Require(math.isfinite(depth) && depth >= 0f && depth < 0.2f, "PLACEMENT_MODE_UNAVAILABLE");
                offset = 0f;
            }
            float y = height + offset;
            Require(math.isfinite(y) && math.abs(y) <= 1000000f, "TERRAIN_UNAVAILABLE");
            return NativePlacementSurface.GroundControlPoint(position, normal, y, rotation);
        }

        private static float GroundHeight(ref TerrainHeightData terrain, float3 pos, out float3 normal)
        {
            Require(NativePlacementSurface.InGrid(TerrainUtils.ToHeightmapSpace(ref terrain, pos).xz, terrain.resolution), "TERRAIN_UNAVAILABLE");
            float height = TerrainUtils.SampleHeight(ref terrain, pos, out normal);
            Require(math.isfinite(height) && math.all(math.isfinite(normal)) && normal.y > 0f, "TERRAIN_UNAVAILABLE");
            return height;
        }

        private BuildingDefinitionResultV5 ReadOutput(EntityManager entities, ObjectDefinitionProducer producer,
            BuildingDefinitionQueryV4 query, ControlPoint point, NativeBuildingDefinitionGraph.Facts graph, Action requireScope)
        {
            bool includeRoot = PlacementDefinitionReadBroker.IncludesRootValidation(query);
            bool includeAreas = PlacementDefinitionReadBroker.IncludesAreaValidation(query);
            bool includeNetwork = PlacementDefinitionReadBroker.IncludesNetworkValidation(query);
            bool canReadAreas = includeAreas && NativeConstructionBuild.AttachedAreaHeights && graph.RootAreas != 0;
            var placement = ReadPlacementOutput(producer, point, graph, copyAreaNodes: canReadAreas);
            var bounds = new DefinitionBounds(point.m_Position);
            foreach (var row in placement.Commands.Targets.Values)
            {
                Require(NativePlacementAssets.IsRegisteredEntity(entities, row.Prefab), "NATIVE_COMMANDS_INVALID");
                if (ReferenceEquals(row, placement.Root)) continue;
                if (row.Types.Contains(typeof(NetCourse)))
                {
                    var curve = row.Course.m_Curve;
                    // A cubic stays within the hull of its control points.
                    bounds.Add(curve.a); bounds.Add(curve.b); bounds.Add(curve.c); bounds.Add(curve.d);
                }
                else
                {
                    bounds.Add(row.Area.Min); bounds.Add(row.Area.Max);
                }
            }
            var definition = placement.Root.Object;
            float4 r = definition.m_Rotation.value;
            bool rootBoundsIncluded = TryIncludeRoot(entities, placement.Root.Prefab, definition, ref bounds);
            var world = producer.World;
            BuildingRootValidation? owner = null;
            var root = includeRoot || canReadAreas && placement.Areas > 0 && placement.AreaNodes - placement.Areas <= 256 ||
                includeNetwork && NativeConstructionBuild.RoadDefinitions && placement.Nets is > 0 and <= AttachedRoadNodePlan.CourseLimit
                ? PrepareRoot(producer, placement.Root, requireScope, includeRoot, out owner) : null;
            var areas = includeAreas ? ReadAreaValidation(world, placement, owner, requireScope) : null;
            var network = includeNetwork ? ReadNetworkValidation(world, placement, owner, requireScope) : null;
            return new BuildingDefinitionResultV5Observed {
                Kind = "observed",
                Scope = new BuildingDefinitionResultV5ObservedScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                Asset = new BuildingDefinitionResultV5ObservedAsset { Index = query.Asset.Index, Version = query.Asset.Version, NativeId = query.Asset.NativeId },
                Pose = new BuildingDefinitionResultV5ObservedPose { X = query.Pose.X, Z = query.Pose.Z, HeadingDegrees = query.Pose.HeadingDegrees },
                Position = Vector(definition.m_Position), Rotation = new List<double> { r.x, r.y, r.z, r.w },
                NetCourses = placement.Nets, AreaDefinitions = placement.Areas, AreaNodes = placement.AreaNodes,
                DefinitionBounds = new BuildingDefinitionResultV5ObservedDefinitionBounds {
                    Min = Vector(bounds.Min), Max = Vector(bounds.Max), RootBoundsIncluded = rootBoundsIncluded
                },
                RootValidation = includeRoot ? new(root!) : default,
                AreaValidation = areas == null ? default : new(areas),
                NetworkValidation = network == null ? default : new(network)
            };
        }

        private static NativeDefinitionCommands.NewPlacement ReadPlacementOutput(ObjectDefinitionProducer producer, ControlPoint point,
            NativeBuildingDefinitionGraph.Facts graph, bool copyAreaNodes)
        {
            try
            {
                return NativeDefinitionCommands.ReadNew(producer, point, graph.RootNets, graph.RootAreas, graph.RootOutputNodes,
                    copyAreaNodes: copyAreaNodes);
            }
            catch (Exception) { throw new Rejection("NATIVE_COMMANDS_INVALID"); }
        }

        private static NativeDefinitionCommands.Target ReadRelocationOutput(ObjectDefinitionProducer producer, ControlPoint point)
        {
            try { return NativeDefinitionCommands.ReadRelocationRoot(producer, point); }
            catch (Exception) { throw new Rejection("NATIVE_COMMANDS_INVALID"); }
        }

        private AreaValidation ReadAreaValidation(World world, NativeDefinitionCommands.NewPlacement placement,
            BuildingRootValidation? owner, Action requireScope)
        {
            var (areas, triangles, input, failure, _) = CaptureAreaValidation(world, placement.Root, placement.Areas,
                placement.AreaNodes, placement.CopyAreas, owner, requireScope);
            if (failure != null) return new AreaUnavailable { Kind = "unavailable", Reason = failure };
            var issues = new List<AreaIssue>(input.Count);
            foreach (var issue in input) issues.Add(new AreaIssue {
                Area = issue.Area, Role = issue.Role, Code = issue.Code.ToString(), Severity = issue.Severity,
                Position = issue.Position is { } position ? new(Vector(position)) : default,
                ExistingEntity = issue.ExistingEntity != Entity.Null ? new(new ExistingEntity {
                    Index = issue.ExistingEntity.Index, Version = issue.ExistingEntity.Version
                }) : default
            });
            return new AreaObserved { Kind = "observed", AreasChecked = areas, TrianglesChecked = triangles, Issues = issues };
        }

        private static UpgradeAreas ReadUpgradeAreas(
            (int Areas, int Triangles, IReadOnlyList<NativeAttachedAreaValidation.Issue> Issues, string? Failure, long? Cost) capture)
        {
            if (capture.Failure != null) return new UpgradeAreasUnavailable { Kind = "unavailable", Reason = capture.Failure };
            var issues = new List<UpgradeAreaIssue>(capture.Issues.Count);
            foreach (var issue in capture.Issues) issues.Add(new UpgradeAreaIssue {
                Area = issue.Area, Role = issue.Role, Code = issue.Code.ToString(), Severity = issue.Severity,
                Position = issue.Position is { } position ? new(Vector(position)) : default,
                ExistingEntity = issue.ExistingEntity != Entity.Null ? new(new() {
                    Index = issue.ExistingEntity.Index, Version = issue.ExistingEntity.Version
                }) : default
            });
            return new UpgradeAreasObserved { Kind = "observed", AreasChecked = capture.Areas, TrianglesChecked = capture.Triangles, Issues = issues };
        }

        private static string? AreaValidationInputFailure(int areas, int nodes) =>
            !NativeConstructionBuild.AttachedAreaHeights ? "SDK_UNSUPPORTED" : nodes - areas > 256 ? "WORK_LIMIT" : null;

        private (int Areas, int Triangles, IReadOnlyList<NativeAttachedAreaValidation.Issue> Issues, string? Failure, long? Cost) CaptureAreaValidation(
            World world, NativeDefinitionCommands.Target root, int areas, int nodes,
            Func<ObjectDefinitionPayload.AreaDefinition[]> copyAreas, BuildingRootValidation? owner, Action requireScope,
            Action<AttachedAreaOutput.GeneratedArea[]>? observeValidated = null, bool keepTriangles = false)
        {
            var empty = Array.Empty<NativeAttachedAreaValidation.Issue>();
            if (areas == 0) return (0, 0, empty, null, 0);
            if (AreaValidationInputFailure(areas, nodes) is { } inputFailure) return (0, 0, empty, inputFailure, null);
            if (owner == null) return (0, 0, empty, "ROOT_UNAVAILABLE", null);
            try
            {
                var payload = new ObjectDefinitionPayload(world, root.Creation, root.Object, copyAreas());
                var execution = GenerateAttachedAreas(payload, owner, requireScope, observeValidated, keepTriangles: keepTriangles);
                if (execution.SiteValidation is { } site && site.AreasChecked == areas)
                    return (site.AreasChecked, site.TrianglesChecked, site.Issues, null, execution.Observed?.Cost);
            }
            catch (Rejection) { throw; }
            catch (ScopedAreaGenerator.Rejection error)
            {
                string reason = error.Message switch {
                    "AREA_VALIDATION_AREA_UNSUPPORTED" => "AREA_INPUT_UNSUPPORTED",
                    "AREA_VALIDATION_WORK_LIMIT" or "AREA_HEIGHT_WORK_LIMIT" or "AREA_GENERATION_OUTPUT_LIMIT" or
                        "AREA_VALIDATION_ISSUE_LIMIT" => "WORK_LIMIT",
                    "AREA_HEIGHT_TERRAIN_UNAVAILABLE" or "AREA_HEIGHT_WATER_UNAVAILABLE" or "AREA_VALIDATION_SOURCE_BUSY" or
                        "AREA_VALIDATION_SOURCE_UNAVAILABLE" or "AREA_VALIDATION_INDEX_UNAVAILABLE" or
                        "AREA_GENERATION_PATCH_UNQUALIFIED" or "AREA_HEIGHT_PATCH_OR_SDK_UNSUPPORTED" => "SOURCE_UNAVAILABLE",
                    _ => "CAPTURE_FAILED"
                };
                return (0, 0, empty, reason, null);
            }
            catch (Exception) { }
            return (0, 0, empty, "CAPTURE_FAILED", null);
        }

        private AreaGenerationExecution GenerateAttachedAreas(ObjectDefinitionPayload payload, BuildingRootValidation owner,
            Action requireScope, Action<AttachedAreaOutput.GeneratedArea[]>? useValidated = null, bool keepDefinition = false, bool keepTriangles = false)
        {
            if (!keepDefinition) ReleaseDefinition();
            requireScope();
            var execution = new AreaGenerationExecution(payload, 1);
            retainedAreas = execution;
            execution.Run(payload, requireScope, owner, useValidated, keepTriangles);
            return execution;
        }

        private void ReleaseDefinition()
        {
            if (retained != null && !retained.Release()) throw new Rejection("RESOURCE_RELEASE_UNCONFIRMED");
            retained = null;
        }

        private NetworkValidation ReadNetworkValidation(World world, NativeDefinitionCommands.NewPlacement placement,
            BuildingRootValidation? owner, Action requireScope)
        {
            var (nodes, segments, validation, failure, _, _) = CaptureNetworkValidation(world, placement.Nets, placement.CopyCourses, owner, requireScope);
            return failure != null ? NetworkFailure(failure) : ProjectNetwork(placement.Nets, nodes, segments, validation);
        }

        private static string? NetworkInputFailure(int courses)
        {
            if (!NativeConstructionBuild.RoadDefinitions) return "SDK_UNSUPPORTED";
            return courses > AttachedRoadNodePlan.CourseLimit ? "WORK_LIMIT" : null;
        }

        private (int Nodes, int Segments, EdgeValidation? Validation, string? Failure, long? Cost,
            (IReadOnlyList<RoadEdgeCommands.ExistingRoadConnection> Connections, int Roads, bool IncludesAreas,
                NativeRoadComposition.LinkedLaneObservation? Lanes, NativeRoadQuote.AttachedCost? Price)? Existing) CaptureNetworkValidation(
            World world, int courseCount, Func<Course[]> copyCourses, BuildingRootValidation? owner, Action requireScope, bool price = false,
            Action<RoadCandidateGraph>? usePrepared = null, bool keepPrepared = false, FixedUpgradeAreaPlacement? jointAreas = null,
            bool observeExisting = false, bool requireJointAreas = false)
        {
            if (courseCount == 0) return (0, 0, null, null, 0, null);
            if (NetworkInputFailure(courseCount) is { } inputFailure) return (0, 0, null, inputFailure, null, null);
            if (owner == null) return (0, 0, null, "ROOT_UNAVAILABLE", null, null);
            if (retainedAreas?.ResourcesReleased == false) throw new Rejection("RESOURCE_RELEASE_UNCONFIRMED");

            var courses = copyCourses();
            if (courses.Length != courseCount) return (0, 0, null, "NETWORK_INPUT_UNSUPPORTED", null, null);
            var plan = AttachedRoadNodePlan.Read(courses, courses[0].Owner);
            if (plan == null) return (0, 0, null, "NETWORK_INPUT_UNSUPPORTED", null, null);
            if (!keepPrepared) ReleaseDefinition();
            requireScope();
            var execution = new NativeRoadNodes(world);
            retainedNetwork = execution;
            try
            {
                var composition = execution.ReadAttachedNetwork(courses, plan, owner, StillCurrent, out var nodes, out var edges,
                    includeLanes: false, includeCost: price, prepare: usePrepared != null, jointAreas: jointAreas, observeExisting: observeExisting,
                    includeLinkedCost: price && (!requireJointAreas || jointAreas != null));
                requireScope();
                if (nodes is not { } count || edges is not { } observed || count != plan.Prefabs.Count || observed.Edges != plan.Segments)
                    return (0, 0, null, "CAPTURE_FAILED", null, null);
                if (execution.ExistingRoadConnections is { } related)
                {
                    var joint = execution.AttachedJointValidation;
                    if (joint?.Prepared is { } preparedJoint) usePrepared!(preparedJoint);
                    return (count, observed.Edges, joint?.Validation, joint?.Prepared != null ? null : "NETWORK_INPUT_UNSUPPORTED", joint?.Cost?.Net,
                        (related, joint?.ExistingRoads ?? 0, jointAreas != null, joint?.Lanes, joint?.Cost));
                }
                if (composition?.Geometry is RoadGeometryUnavailable geometry) return (0, 0, null, NetworkReason(geometry.Reason), null, null);
                if (composition?.Prepared is { } prepared) usePrepared!(prepared);
                return (count, observed.Edges, (composition?.Geometry as RoadGeometry)?.EdgeValidation, null, composition?.Cost, null);
            }
            catch (Rejection) { throw; }
            catch (InvalidOperationException error) { return (0, 0, null, NetworkReason(error.Message), null, null); }
            catch (Exception) { return (0, 0, null, "CAPTURE_FAILED", null, null); }
            finally
            {
                if (!keepPrepared && execution.Release()) retainedNetwork = null;
            }

            bool StillCurrent() { requireScope(); return true; }
        }

        internal static NetworkValidation ProjectNetwork(int courses, int nodes, int segments, EdgeValidation? validation)
        {
            var issues = new List<NetworkIssue>();
            if (ProjectNetworkIssues(segments, validation, issues, static (issue, part) => new NetworkIssue {
                Segment = part, Code = issue.Code, Severity = issue.Severity, Position = issue.Position,
                Against = issue.Against switch {
                    EdgeCandidate other => new(new NetworkCandidate { Kind = "candidate", Segment = other.Part }),
                    EdgeExisting existing => new(new NetworkExisting { Kind = "existing", Index = existing.Index, Version = existing.Version }),
                    _ => default
                }
            }) is { } failure) return NetworkFailure(failure);
            return new NetworkObserved { Kind = "observed", CoursesObserved = courses, NodesObserved = nodes, SegmentsChecked = segments, Issues = issues };
        }

        private static UpgradeNetwork ProjectUpgradeNetwork(int courses,
            (int Nodes, int Segments, EdgeValidation? Validation, string? Failure, long? Cost,
                (IReadOnlyList<RoadEdgeCommands.ExistingRoadConnection> Connections, int Roads, bool IncludesAreas,
                    NativeRoadComposition.LinkedLaneObservation? Lanes, NativeRoadQuote.AttachedCost? Price)? Existing) capture)
        {
            if (capture.Existing is { } existing && existing.Connections.Count != 0)
            {
                var connections = new List<UpgradeExistingConnection>(existing.Connections.Count);
                foreach (var row in existing.Connections) connections.Add(new UpgradeExistingConnection {
                    Road = new() { Index = row.Road.Index, Version = row.Road.Version }, CurvePosition = row.CurvePosition,
                    RoadPosition = Vector(row.RoadPosition), AttachedNodePosition = Vector(row.NodePosition),
                    NativeReferenceRetained = row.NativeReferenceRetained is { } retained ? new(retained) : default
                });
                return new UpgradeExistingConnections {
                    Kind = "existingConnections", CoursesObserved = courses, Connections = connections,
                    JointValidation = new(ProjectJointValidation(capture.Validation, capture.Segments, existing.Roads, existing.IncludesAreas,
                        existing.Lanes))
                };
            }
            if (capture.Failure != null) return new UpgradeNetworkUnavailable { Kind = "unavailable", Reason = capture.Failure };
            var issues = new List<UpgradeNetworkIssue>();
            if (ProjectNetworkIssues(capture.Segments, capture.Validation, issues, static (issue, part) => new UpgradeNetworkIssue {
                Segment = part, Code = issue.Code, Severity = issue.Severity, Position = issue.Position,
                Against = issue.Against switch {
                    EdgeCandidate other => new(new UpgradeNetworkCandidate { Kind = "candidate", Segment = other.Part }),
                    EdgeExisting existing => new(new UpgradeNetworkExisting { Kind = "existing", Index = existing.Index, Version = existing.Version }),
                    _ => default
                }
            }) is { } failure) return new UpgradeNetworkUnavailable { Kind = "unavailable", Reason = failure };
            return new UpgradeNetworkObserved { Kind = "observed", CoursesObserved = courses,
                NodesObserved = capture.Nodes, SegmentsChecked = capture.Segments, Issues = issues };
        }

        private static JointValidation ProjectJointValidation(EdgeValidation? validation, int segments, int roads, bool includesAreas,
            NativeRoadComposition.LinkedLaneObservation? lanes)
        {
            if (validation is not EdgeObserved observed || roads <= 0)
                return Unavailable(validation is EdgeUnavailable unavailable ? NetworkReason(unavailable.Reason) : "CAPTURE_FAILED");
            var issues = new List<JointIssue>(observed.Issues.Count);
            foreach (var row in observed.Issues)
            {
                var issue = new JointIssue { Code = row.Code, Severity = row.Severity, Position = row.Position };
                switch (row.Source)
                {
                    case EdgeSource candidate when candidate.Part >= 0 && candidate.Part < segments:
                        issue.Source = new JointSourceCandidate { Kind = "candidate", Part = candidate.Part }; break;
                    case EdgeSourceExisting existing:
                        issue.Source = new JointSourceExisting { Kind = "existing", Index = existing.Index, Version = existing.Version }; break;
                    default: return Unavailable("CAPTURE_FAILED");
                }
                switch (row.Against)
                {
                    case null: break;
                    case EdgeCandidate candidate when candidate.Part >= 0 && candidate.Part < segments:
                        issue.Against = new(new JointAgainstCandidate { Kind = "candidate", Part = candidate.Part }); break;
                    case EdgeExisting existing:
                        issue.Against = new(new JointAgainstExisting { Kind = "existing", Index = existing.Index, Version = existing.Version }); break;
                    default: return Unavailable("CAPTURE_FAILED");
                }
                issues.Add(issue);
            }
            return new JointObserved { Kind = "observed", NewSegmentsChecked = segments, ExistingRoadsChecked = roads,
                ProposedAreasIncluded = includesAreas, Issues = issues,
                LaneValidation = lanes is { } laneObservation ? new(ProjectLinkedLanes(laneObservation)) : default };

            static JointUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
        }

        private static JointLanes ProjectLinkedLanes(NativeRoadComposition.LinkedLaneObservation observation)
        {
            if (observation.Connections is not { } observed)
                return new JointLanesUnavailable { Kind = "unavailable", Reason = observation.Failure ?? "LANE_OUTPUT_UNCONFIRMED" };
            var connections = new List<JointLaneConnection>(observed.Count);
            foreach (var item in observed)
            {
                var row = item.Row;
                connections.Add(new() {
                    Road = new() { Index = item.Road.Index, Version = item.Road.Version }, RoadLane = row.EdgeLane,
                    AttachedLane = row.NeighborLane, Direction = row.IntoEdge ? "intoRoad" : "outOfRoad", Uses = row.Uses,
                    Endpoint = item.MarkerPosition is { } position
                        ? new JointLaneMarker { Kind = "marker", Position = Vector(position) }
                        : new JointLaneCandidate { Kind = "candidate", Part = row.Neighbor, AtEnd = row.NeighborAtEnd }
                });
            }
            return new JointLanesObserved { Kind = "observed", RetainedOriginalLanes = observation.Retained, Connections = connections };
        }

        private static string? ProjectNetworkIssues<T>(int segments, EdgeValidation? validation, List<T> issues, Func<EdgeIssue, long, T> project)
        {
            if (segments == 0) return null;
            if (validation is not EdgeObserved observed)
                return validation is EdgeUnavailable unavailable ? NetworkReason(unavailable.Reason) : "CAPTURE_FAILED";
            foreach (var issue in observed.Issues)
            {
                if (issue.Source is not EdgeSource source || source.Part < 0 || source.Part >= segments) return "CAPTURE_FAILED";
                bool valid = issue.Against switch {
                    null => true,
                    EdgeCandidate other => other.Part >= 0 && other.Part < segments && other.Part != source.Part,
                    EdgeExisting existing => existing.Index > 0 && existing.Version > 0,
                    _ => false
                };
                if (!valid) return "CAPTURE_FAILED";
                issues.Add(project(issue, source.Part));
            }
            return null;
        }

        private static NetworkUnavailable NetworkFailure(string reason) => new() { Kind = "unavailable", Reason = reason };

        private static string NetworkReason(string reason)
        {
            if (reason is "BUILDING_ATTACHMENT_NOT_A_POINT" or "BUILDING_ATTACHMENT_POINT_UNCONFIRMED" or
                "BUILDING_ATTACHMENT_OWNER_UNCONFIRMED" or "BUILDING_ATTACHMENT_COST_UNCONFIRMED") return reason;
            if (reason.EndsWith("WORK_LIMIT", StringComparison.Ordinal)) return "WORK_LIMIT";
            if (reason.EndsWith("SOURCE_BUSY", StringComparison.Ordinal)) return "SOURCE_BUSY";
            if (reason.EndsWith("SOURCE_UNAVAILABLE", StringComparison.Ordinal) || reason == "COMPOSITION_NOT_INITIALIZED") return "SOURCE_UNAVAILABLE";
            if (reason.EndsWith("PATCH_UNSUPPORTED", StringComparison.Ordinal)) return "SDK_UNSUPPORTED";
            if (reason.EndsWith("UNSUPPORTED", StringComparison.Ordinal) ||
                reason is "ATTACHED_EDGE_EXISTING_INTERACTION" or "ATTACHED_NODE_EXISTING_INTERACTION" ||
                reason.EndsWith("OWNER_REUSED", StringComparison.Ordinal)) return "NETWORK_INPUT_UNSUPPORTED";
            return "CAPTURE_FAILED";
        }

        private BuildingDefinitionResultV5ObservedRootValidation? PrepareRoot(ObjectDefinitionProducer producer,
            NativeDefinitionCommands.Target root, Action requireScope, bool includeValidation, out BuildingRootValidation? owner)
        {
            owner = null;
            if (BuildingRootGeneration.Current is not { } generation)
                return BuildingRootValidation.Unavailable("SDK_UNSUPPORTED");
            NativeBuildingRootCommands.Result generated;
            try { generated = generation.Generate(producer, root.Creation, root.Object, default, requireScope); }
            catch (Rejection) { throw; }
            catch (Exception) { return BuildingRootValidation.Unavailable("GENERATION_UNCONFIRMED"); }

            retainedValidation = new BuildingRootValidation(producer.World);
            try
            {
                if (retainedValidation.Stage(generated, requireScope, out var staged) is { } reason)
                    return BuildingRootValidation.Unavailable(reason);
                owner = retainedValidation;
                return includeValidation ? owner.Read(producer, generated, staged, requireScope) : null;
            }
            catch (Rejection) { throw; }
            catch (Exception) { return BuildingRootValidation.Unavailable("CAPTURE_FAILED"); }
        }

        private static bool TryIncludeRoot(EntityManager entities, Entity prefab, ObjectDefinition definition, ref DefinitionBounds bounds)
        {
            if (!entities.TryGetComponent<ObjectGeometryData>(prefab, out var geometry) || math.any(definition.m_Scale <= 0f)) return false;
            var local = geometry.m_Bounds;
            if (!math.all(math.isfinite(local.min)) || !math.all(math.isfinite(local.max)) || !math.all(local.min <= local.max))
                return false;
            float3 center = (local.min + local.max) * (0.5f * definition.m_Scale);
            float3 half = (local.max - local.min) * (0.5f * definition.m_Scale);
            var rotation = new float3x3(definition.m_Rotation);
            float3 position = definition.m_Position + math.mul(rotation, center);
            float3 radius = math.abs(rotation.c0) * half.x + math.abs(rotation.c1) * half.y + math.abs(rotation.c2) * half.z;
            bounds.Add(position - radius); bounds.Add(position + radius);
            return true;
        }

        private struct DefinitionBounds
        {
            internal float3 Min, Max;
            internal DefinitionBounds(float3 origin) { Min = Max = origin; }

            internal void Add(float3 position)
            {
                Require(math.all(math.isfinite(position)) && math.all(math.abs(position) <= 2000000f), "NATIVE_COMMANDS_INVALID");
                Min = math.min(Min, position); Max = math.max(Max, position);
            }
        }

        private static List<double> Vector(float3 value) => new List<double> { value.x, value.y, value.z };
        private static List<double> QuaternionVector(quaternion value) => new List<double> { value.value.x, value.value.y, value.value.z, value.value.w };

        private static BuildingDefinitionResultV5 Unavailable(string reason) => new BuildingDefinitionResultV5Unavailable { Kind = "unavailable", Reason = reason };
        private static BuildingRelocationDefinitionV2 UnavailableRelocation(string reason) => new BuildingRelocationDefinitionV2Unavailable { Kind = "unavailable", Reason = reason };
        private static void Require(bool ok, string reason) { if (!ok) throw new Rejection(reason); }
        private sealed class Rejection : InvalidOperationException { internal Rejection(string reason) : base(reason) { } }
    }
}
