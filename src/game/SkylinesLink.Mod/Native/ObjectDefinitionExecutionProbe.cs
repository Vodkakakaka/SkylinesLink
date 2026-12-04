#if SKYLINESLINK_INTEGRATION_PROBE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Colossal.Core;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Newtonsoft.Json.Linq;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using AgeMask = Game.Tools.AgeMask;
using PlacementFlags = Game.Objects.PlacementFlags;
using GeometryObserved = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObserved;
using GeometryUnavailable = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryUnavailable;
using LanePreviewObserved = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewObserved;
using LanePreviewUnavailable = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewUnavailable;
using EdgeValidation = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidation;
using EdgeValidationObserved = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObserved;
using EdgeValidationUnavailable = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationUnavailable;
using EdgeValidationSource = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemSourceCandidate;
using EdgeValidationAgainstCandidate = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemAgainstCandidate;
using EdgeValidationAgainstExisting = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemAgainstExisting;

namespace SkylinesLink.Mod.Native
{
    // One explicitly owned native definition call. No playback, tool activation,
    // retries, persistent scheduler, or inference about city construction.
    internal sealed class ObjectDefinitionExecutionProbe
    {
        private World? source;
        private NativeProbeSourceProtection? protection;
        private NativeDefinitionCapture? capture;
        private ObjectDefinitionBarrier? barrier => capture?.Barrier;
        private ObjectDefinitionProducer? producer => capture?.Producer;
        private DefinitionProducerPatchProbe patch = new DefinitionProducerPatchProbe();
        private JObject? commands;
        private JObject? generatedRoot;
        private string? rootGenerationFailure;
        private JObject? rootValidation;
        private JObject? rootApply;
        private BuildingRootValidation? validationRoot;
        private bool? rootValidationReleased;
        private ObjectDefinitionPayload? payload;
        private AreaGenerationExecution? areaGeneration;
        private NativeRoadNodes? attachedNodes;
        private JObject? attachedNetwork;
        private RelocationDefinitionPayload? relocationPayload;
        private bool ran, finished, nativeBuildQualified, patchRechecked, commandInspectionPassed, inputRevalidated;
        private bool barrierCreated, barrierDestroyed, producerCreated, producerDestroyed;
        private bool barrierCreationStarted, barrierDestructionStarted, producerCreationStarted, producerDestructionStarted;
        private bool nativeCallStarted, nativeCallReturned, completionObserved, parameterAllocationUnconfirmed, parametersCreated;
        private bool unknown, resourcesReleased = true;
        private bool inputObserved;
        private int inputNets, inputAreas, inputCommands, inputAreaNodes;
        private string? inputPurpose, failureCode, exceptionType;
        private double elapsedMilliseconds;
        private float placementOffsetY;
        private bool groundPoseVerified, relocationSourceUnchanged;

        internal bool Finished => finished;
        internal string? FailureCode => failureCode;
        internal float3 PlacementPosition { get; private set; }
        internal float PlacementOffsetY => placementOffsetY;
        internal bool ChecksPassed => finished && commandInspectionPassed && failureCode == null && ResourcesReleased
            && ProtectionPassed;
        internal bool RelocationPassed => ChecksPassed && relocationSourceUnchanged && relocationPayload != null;
        internal bool ResourcesReleased => resourcesReleased && !UnknownNativeResponsibility;
        internal bool UnknownNativeResponsibility => unknown || NativeWorkMayReadSource || parameterAllocationUnconfirmed ||
            areaGeneration?.NativeStateUncertain == true || validationRoot != null || attachedNodes != null;
        internal bool NativeWorkMayReadSource => nativeCallStarted && !completionObserved ||
            areaGeneration?.NativeWorkMayReadSource == true || attachedNodes?.MayHaveReaders == true;
        private bool ProtectionPassed => protection?.Passed == true;

        internal void RunOnce(ObjectDefinitionInputProbe.Result input, Entity theme, bool leftHandTraffic,
            GroundPreviewSite site, RandomSeed seed, AgeMask ages, Action requireCurrentScope,
            RelocationDefinitionSource? relocation = null, bool requireArea = false)
        {
            if (ran) { Fail("OBJECT_EXECUTION_ALREADY_RAN"); return; }
            ran = true;
            var timer = Stopwatch.StartNew();
            try
            {
                Check(MainThreadDispatcher.isMainThread, "OBJECT_EXECUTION_MAIN_THREAD_REQUIRED");
                if (requireCurrentScope == null) throw new CheckFailure("OBJECT_EXECUTION_SCOPE_ASSERTION_REQUIRED");
                if (input == null) throw new CheckFailure("OBJECT_EXECUTION_INPUT_UNQUALIFIED");
                source = input.Source;
                var selected = ObserveInput(input, requireArea);
                nativeBuildQualified = requireArea && relocation == null
                    ? NativeConstructionBuild.ObjectDefinitions && NativeConstructionBuild.AttachedAreaGeneration
                    : NativeConstructionBuild.Game(typeof(ObjectToolBaseSystem).Module) && NativeConstructionBuild.Entities(typeof(World).Module);
                Check(nativeBuildQualified, "OBJECT_EXECUTION_NATIVE_BUILD_UNQUALIFIED");
                patch = ObjectDefinitionPatchProbe.Observe(); Check(patch.Qualified, patch.Reason);
                requireCurrentScope();
                CaptureBaseline();
                RequireFreshRoot(input, selected, requireArea);

                capture = new NativeDefinitionCapture(source!);
                capture.AddBarrier();
                requireCurrentScope();
                RequireProtectionWithOwnedSystems(expectBarrier: true, expectProducer: false);
                capture.AddProducer();
                requireCurrentScope();
                RequireProtectionWithOwnedSystems(expectBarrier: true, expectProducer: true);
                patch = ObjectDefinitionPatchProbe.Observe(); patchRechecked = true;
                Check(patch.Qualified, patch.Reason);
                // Add's callbacks can also mutate prefab buffers in place. A
                // stable World/Root identity and scalar values are insufficient
                // to carry the pre-creation graph's allocation bound forward.
                var prefabs = source!.GetExistingSystemManaged<PrefabSystem>();
                var configuration = source.GetExistingSystemManaged<Game.City.CityConfigurationSystem>();
                Check(prefabs != null && configuration != null, "OBJECT_EXECUTION_DEPENDENCY_CHANGED");
                Entity expectedRoot = input.Root;
                input = ObjectDefinitionInputProbe.RevalidateExact(source, prefabs!, configuration!, expectedRoot, input.Purpose);
                Check(input.Complete && input.Root == expectedRoot, "OBJECT_EXECUTION_INPUT_SELECTION_CHANGED");
                selected = ObserveInput(input, requireArea);
                inputRevalidated = true;
                RequireFreshRoot(input, selected, requireArea);
                Check(configuration!.defaultTheme == theme && configuration.leftHandTraffic == leftHandTraffic,
                    "OBJECT_EXECUTION_CITY_CONFIGURATION_CHANGED");
                // Add's SystemCreated listeners can start a load without
                // replacing World or old prefab entities. The single caller's
                // synchronous Ready/instance/generation assertion closes that gap.
                requireCurrentScope();
                ControlPoint point = site.RequireCurrent(source, input.Root, requireCurrentScope, out placementOffsetY);
                if (relocation != null)
                {
                    relocation.RequireUnchanged(source, input.Root, requireCurrentScope);
                    Check(relocation.AcceptsSite(point.m_Position.xz) && point.m_Rotation.Equals(relocation.RootTransform.m_Rotation),
                        "RELOCATION_DEFINITION_SITE_CHANGED");
                }
                producer!.CaptureOnce(barrier!, input.Root, theme, leftHandTraffic, point, seed, ages, relocation?.Root ?? Entity.Null);
                ObserveProducer();
                Check(nativeCallStarted && nativeCallReturned && completionObserved, "OBJECT_PRODUCER_COMPLETION_UNCONFIRMED");
                RequireProtectionWithOwnedSystems(expectBarrier: true, expectProducer: true);
                if (relocation == null)
                {
                    commands = ObjectDefinitionCommandProbe.Capture(producer!, input, point, out payload);
                    requireCurrentScope();
                    VerifyGroundDefinition(point, requireArea);
                    var areaOwner = requireArea && NativeConstructionBuild.DirectObjectGeneration
                        ? ObserveGeneratedRoot(seed, requireCurrentScope) : null;
                    if (payload is { Areas: { Length: > 0 } })
                    {
                        Check(capture.Release(), "OBJECT_DEFINITION_RELEASE_UNCONFIRMED");
                        requireCurrentScope();
                        RequireProtectionWithOwnedSystems(expectBarrier: false, expectProducer: false);
                        if (payload.Courses.Length != 0) ObserveAttachedNodes(payload, areaOwner, requireCurrentScope);
                        areaGeneration = new AreaGenerationExecution(payload, 1);
                        areaGeneration.Run(payload, requireCurrentScope, areaOwner);
                        Check(areaGeneration.ResourcesReleased, "AREA_GENERATION_RELEASE_UNCONFIRMED");
                    }
                }
                else
                {
                    relocation.RequireUnchanged(source, input.Root, requireCurrentScope);
                    commands = ObjectDefinitionCommandProbe.CaptureRelocation(producer!, relocation, point, out relocationPayload);
                    PlacementPosition = point.m_Position;
                    groundPoseVerified = true;
                }
                commandInspectionPassed = true;
            }
            catch (CheckFailure failure) { Fail(failure.Code); }
            catch (NativeDefinitionCapture.CaptureFailure failure) { Fail(failure.Message); }
            catch (GroundPreviewSite.Rejection failure) { Fail(failure.Code); }
            catch (RelocationDefinitionSource.Rejection failure) { Fail(failure.Code); }
            catch (PreviewCommitExecution.Rejection failure) { Fail(failure.Code); }
            catch (ScopedAreaGenerator.Rejection failure) { Fail(failure.Message); }
            catch (Exception error) { Fail("OBJECT_DEFINITION_EXECUTION_FAILED"); exceptionType = ShortType(error); }
            finally
            {
                try
                {
                    // Readout failures and physical resource cleanup remain independent.
                    bool released;
                    try { released = capture?.Release() ?? true; }
                    finally
                    {
                        if (validationRoot != null && areaGeneration?.ResourcesReleased != false && attachedNodes == null)
                        {
                            rootValidationReleased = validationRoot.Release();
                            if (rootValidationReleased == true) validationRoot = null;
                        }
                    }
                    ObserveProducer();
                    unknown = !released;
                    AuditAfterRelease();
                    resourcesReleased = released && !UnknownNativeResponsibility;
                    if (!resourcesReleased) Fail("OBJECT_DEFINITION_RELEASE_UNCONFIRMED");
                    if (protection != null && !ProtectionPassed) Fail("OBJECT_DEFINITION_PROTECTION_CHANGED");
                }
                catch (Exception error)
                {
                    unknown = true; resourcesReleased = false;
                    Fail("OBJECT_DEFINITION_CLEANUP_OBSERVATION_FAILED"); exceptionType ??= ShortType(error);
                }
                finally { timer.Stop(); elapsedMilliseconds = timer.Elapsed.TotalMilliseconds; finished = true; }
            }
            if (relocation != null && completionObserved && ResourcesReleased)
            {
                try
                {
                    relocation.RequireUnchanged(source!, input.Root, requireCurrentScope!);
                    relocationSourceUnchanged = true;
                }
                catch (RelocationDefinitionSource.Rejection failure) { Fail(failure.Code); }
                catch (PreviewCommitExecution.Rejection failure) { Fail(failure.Code); }
                catch (Exception error) { Fail("RELOCATION_DEFINITION_POST_RELEASE_CHECK_FAILED"); exceptionType ??= ShortType(error); }
            }
        }

        private void ObserveAttachedNodes(ObjectDefinitionPayload input, BuildingRootValidation? owner, Action requireScope)
        {
            var courseOwner = input.Courses[0].Owner;
            var plan = AttachedRoadNodePlan.Read(input.Courses, courseOwner);
            if (plan == null)
            {
                attachedNetwork = new JObject { ["kind"] = "unavailable", ["reason"] = "ATTACHED_NODE_INPUT_UNSUPPORTED" };
                return;
            }
            var execution = new NativeRoadNodes(input.Source);
            attachedNodes = execution;
            int? nodeCount = null;
            (int Edges, int Connections)? edges = null;
            NativeRoadComposition.AttachedObservation? composition = null;
            string? failure = null;
            try
            {
                composition = execution.ReadAttachedNetwork(input.Courses, plan, owner, StillCurrent, out nodeCount, out edges, includeLanes: true);
            }
            catch (CheckFailure) { throw; }
            catch (InvalidOperationException error)
            {
                failure = error.Message.StartsWith("ATTACHED_", StringComparison.Ordinal) ||
                    error.Message.StartsWith("EDGE_", StringComparison.Ordinal) || error.Message.StartsWith("COMPOSITION_", StringComparison.Ordinal)
                    ? error.Message : Unconfirmed();
            }
            catch (Exception) { failure = Unconfirmed(); }
            finally { if (execution.Release()) attachedNodes = null; }
            Check(attachedNodes == null, "ATTACHED_NODE_RELEASE_UNCONFIRMED");
            requireScope();
            RequireProtectionWithOwnedSystems(expectBarrier: false, expectProducer: false);

            if (edges is { } observed)
            {
                attachedNetwork = new JObject { ["kind"] = "observed", ["nodes"] = nodeCount, ["segmentDefinitions"] = plan.Segments,
                    ["edgesObserved"] = observed.Edges, ["interiorConnections"] = observed.Connections };
                if (observed.Edges > 0) attachedNetwork["composition"] = composition is { } result ? SnapshotAttachedComposition(result) :
                    new JObject { ["kind"] = "unavailable", ["reason"] = failure ?? "ATTACHED_COMPOSITION_OWNER_UNAVAILABLE" };
            }
            else attachedNetwork = new JObject { ["kind"] = "unavailable", ["reason"] = failure, ["nodes"] = nodeCount,
                ["segmentDefinitions"] = plan.Segments };

            bool StillCurrent() { requireScope(); return true; }
            string Unconfirmed() => edges.HasValue ? "COMPOSITION_OUTPUT_UNCONFIRMED" :
                nodeCount.HasValue ? "ATTACHED_EDGE_OUTPUT_UNCONFIRMED" : "ATTACHED_NODE_OUTPUT_UNCONFIRMED";
        }

        private static JObject SnapshotAttachedComposition(NativeRoadComposition.AttachedObservation result)
        {
            var parts = new JArray();
            foreach (var part in result.Parts) parts.Add(new JObject {
                ["edgeWidth"] = part.Edge, ["startWidth"] = part.Start, ["endWidth"] = part.End
            });
            var snapshot = new JObject { ["kind"] = "observed", ["parts"] = parts, ["interiorConnections"] = result.Connections,
                ["geometry"] = SnapshotAttachedGeometry(result.Geometry) };
            if (result.ConnectionLanes != null) snapshot["middleConnectionLanes"] = SnapshotConnectionLanes(result.ConnectionLanes);
            return snapshot;
        }

        private static JArray SnapshotConnectionLanes(IReadOnlyList<RoadLaneConnections.Row> rows)
        {
            var links = new JArray();
            foreach (var lane in rows)
            {
                var curve = lane.Curve.m_Bezier;
                links.Add(new JObject {
                    ["edge"] = lane.Edge, ["neighbor"] = lane.Neighbor, ["neighborAtEnd"] = lane.NeighborAtEnd, ["intoEdge"] = lane.IntoEdge,
                    ["edgeLane"] = lane.EdgeLane, ["neighborLane"] = lane.NeighborLane, ["segment"] = lane.Segment, ["position"] = lane.Position,
                    ["uses"] = new JArray(lane.Uses), ["length"] = lane.Curve.m_Length,
                    ["curve"] = new JArray(Point(curve.a), Point(curve.b), Point(curve.c), Point(curve.d))
                });
            }
            return links;

            JArray Point(float3 point) => new(point.x, point.y, point.z);
        }

        private static JObject SnapshotAttachedGeometry(RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometry geometry)
        {
            if (geometry is GeometryUnavailable unavailable)
                return new JObject { ["kind"] = "unavailable", ["reason"] = unavailable.Reason };
            var parts = new JArray();
            var observed = (GeometryObserved)geometry;
            foreach (var part in observed.Parts)
                parts.Add(new JObject { ["min"] = new JArray(part.Min), ["max"] = new JArray(part.Max) });
            var snapshot = new JObject { ["kind"] = "observed", ["parts"] = parts };
            if (observed.EdgeValidation != null) snapshot["edgeValidation"] = SnapshotAttachedEdgeValidation(observed.EdgeValidation);
            if (observed.LanePreview is LanePreviewUnavailable reason)
                snapshot["lanePreview"] = new JObject { ["kind"] = "unavailable", ["reason"] = reason.Reason };
            if (observed.LanePreview is LanePreviewObserved lanes)
            {
                var laneParts = new JArray();
                foreach (var part in lanes.Parts)
                {
                    var rows = new JArray();
                    foreach (var lane in part.Lanes)
                    {
                        var curve = new JArray();
                        foreach (var point in lane.Curve) curve.Add(new JArray(point));
                        rows.Add(new JObject { ["curve"] = curve, ["length"] = lane.Length, ["edgeSpan"] = new JArray(lane.EdgeSpan),
                            ["uses"] = new JArray(lane.Uses), ["master"] = lane.Master, ["virtual"] = lane.Virtual,
                            ["twoWay"] = lane.TwoWay, ["publicOnly"] = lane.PublicOnly });
                    }
                    laneParts.Add(new JObject { ["lanes"] = rows });
                }
                snapshot["lanePreview"] = new JObject { ["kind"] = "observed", ["parts"] = laneParts };
            }
            return snapshot;
        }

        private static JObject SnapshotAttachedEdgeValidation(EdgeValidation validation)
        {
            if (validation is EdgeValidationUnavailable unavailable)
                return new JObject { ["kind"] = "unavailable", ["reason"] = unavailable.Reason };

            var issues = new JArray();
            foreach (var issue in ((EdgeValidationObserved)validation).Issues)
            {
                if (issue.Source is not EdgeValidationSource source)
                    return Unconfirmed();
                var row = new JObject { ["source"] = new JObject { ["kind"] = "candidate", ["part"] = source.Part },
                    ["code"] = issue.Code, ["severity"] = issue.Severity, ["position"] = new JArray(issue.Position) };
                switch (issue.Against)
                {
                    case null: break;
                    case EdgeValidationAgainstCandidate candidate:
                        row["against"] = new JObject { ["kind"] = "candidate", ["part"] = candidate.Part };
                        break;
                    case EdgeValidationAgainstExisting existing:
                        row["against"] = new JObject { ["kind"] = "existing", ["index"] = existing.Index, ["version"] = existing.Version };
                        break;
                    default: return Unconfirmed();
                }
                issues.Add(row);
            }
            return new JObject { ["kind"] = "observed", ["issues"] = issues };

            JObject Unconfirmed() => new() { ["kind"] = "unavailable", ["reason"] = "EDGE_VALIDATION_OUTPUT_UNCONFIRMED" };
        }

        private BuildingRootValidation? ObserveGeneratedRoot(RandomSeed seed, Action requireScope)
        {
            var preparation = new List<NativeBuildingRootCommands.Command>(12);
            NativeBuildingRootCommands.Result generated;
            try
            {
                var generation = BuildingRootGeneration.Current ??
                    throw new InvalidOperationException("BUILDING_ROOT_JOB_UNAVAILABLE");
                generated = generation.Generate(producer!, payload!.RootCreation, payload.RootObject, seed, requireScope, preparation.Add);
                generatedRoot = ObjectGenerationCommandProbe.Snapshot(generated);
            }
            catch (Exception error)
            {
                rootGenerationFailure = error is InvalidOperationException ? error.Message :
                    "BUILDING_ROOT_EXECUTION_FAILED/" + ShortType(error.GetBaseException());
                return null;
            }
            var owner = new BuildingRootValidation(source!);
            validationRoot = owner;
            try
            {
                var failure = owner.Stage(generated, requireScope, out var root, preparation);
                generatedRoot!["preparedRoot"] = failure == null;
                var result = failure == null ? owner.Read(producer!, generated, root, requireScope) :
                    BuildingRootValidation.Unavailable(failure);
                if (result is BuildingDefinitionResultV5ObservedRootValidationObserved observed)
                {
                    rootValidation = new JObject { ["kind"] = "observed", ["issues"] = observed.Issues.Count,
                        ["initialRootCost"] = observed.InitialRootCost, ["treasury"] = observed.Treasury };
                    if (observed.Issues.Count == 0) ObserveRootApply(root, generated, requireScope);
                    return owner;
                }
                rootValidation = new JObject { ["kind"] = "unavailable",
                    ["reason"] = ((BuildingDefinitionResultV5ObservedRootValidationUnavailable)result).Reason };
            }
            catch (Exception error)
            {
                rootValidation = new JObject { ["kind"] = "unavailable", ["reason"] = "ROOT_VALIDATION_FAILED",
                    ["exceptionType"] = ShortType(error.GetBaseException()) };
            }
            return null;
        }

        private void ObserveRootApply(Entity root, NativeBuildingRootCommands.Result generated, Action requireScope)
        {
            try
            {
                var apply = BuildingRootApply.Current ?? throw new InvalidOperationException("BUILDING_ROOT_APPLY_SDK_UNSUPPORTED");
                using var output = new EntityCommandBuffer(Allocator.TempJob);
                var (commands, trigger) = apply.Prepare(producer!, root, generated, output, requireScope);
                rootApply = new JObject { ["kind"] = "observed", ["commands"] = commands, ["priorInstances"] = trigger.m_Value };
            }
            catch (Exception error)
            {
                rootApply = new JObject { ["kind"] = "unavailable", ["reason"] = error is InvalidOperationException
                    ? error.Message : "BUILDING_ROOT_APPLY_CAPTURE_FAILED", ["exceptionType"] = ShortType(error) };
            }
        }

        private ObjectDefinitionInputProbe.CandidateStatistics ObserveInput(ObjectDefinitionInputProbe.Result input, bool requireArea)
        {
            Check(input.Complete && input.Source != null && input.Source.IsCreated && ReferenceEquals(input.Source, source)
                && input.Root != Entity.Null && (requireArea || input.Purpose == ObjectDefinitionInputProbe.Purpose.WindPower)
                && input.Candidates.Count <= 128, "OBJECT_EXECUTION_INPUT_UNQUALIFIED");
            ObjectDefinitionInputProbe.CandidateStatistics? selected = null;
            foreach (var candidate in input.Candidates)
                if (candidate.RootIndex == input.Root.Index && candidate.RootVersion == input.Root.Version)
                {
                    Check(selected == null, "OBJECT_EXECUTION_INPUT_AMBIGUOUS"); selected = candidate;
                }
            Check(selected != null && selected.Eligible && selected.Complete && selected.InspectedReferencesComplete
                && selected.Purpose == input.Purpose, "OBJECT_EXECUTION_INPUT_UNQUALIFIED");
            inputPurpose = input.Purpose.ToString(); inputNets = selected!.RootSubNetCount; inputAreas = selected.RootSubAreaCount;
            inputCommands = selected.CommandUpperBound; inputAreaNodes = selected.AreaOutputNodeUpperBound;
            Check(inputNets >= 0 && inputNets <= 256 && inputAreas >= 0 && inputAreas <= 256
                && (!requireArea || inputAreas > 0)
                && inputCommands == 4 + 6 * inputNets + 5 * inputAreas && inputAreaNodes >= 0 && inputAreaNodes <= 4096,
                "OBJECT_EXECUTION_INPUT_BUDGET");
            inputObserved = true;
            return selected;
        }

        private void CaptureBaseline()
        {
            protection = new NativeProbeSourceProtection(source!);
            Check(!protection.Contains<ObjectDefinitionBarrier>() && !protection.Contains<ObjectDefinitionProducer>(),
                "OBJECT_DEFINITION_OWNER_ALREADY_PRESENT");
        }
        private void RequireFreshRoot(ObjectDefinitionInputProbe.Result input, ObjectDefinitionInputProbe.CandidateStatistics selected, bool requireArea)
        {
            Check(ReferenceEquals(input.Source, source) && source != null && source.IsCreated, "OBJECT_EXECUTION_SOURCE_CHANGED");
            var entities = source!.EntityManager;
            Check(entities.Exists(input.Root) && entities.HasComponent<PrefabData>(input.Root)
                && entities.IsComponentEnabled<PrefabData>(input.Root) && !entities.HasComponent<Deleted>(input.Root)
                && entities.HasComponent<PlaceableObjectData>(input.Root)
                && (!entities.HasComponent<Locked>(input.Root) || !entities.IsComponentEnabled<Locked>(input.Root)), "OBJECT_EXECUTION_ROOT_CHANGED");
            PlaceableObjectData placeable = entities.GetComponentData<PlaceableObjectData>(input.Root);
            Check(placeable.m_ConstructionCost == selected.RootConstructionCost && placeable.m_ConstructionCost > 0 &&
                placeable.m_ConstructionCost <= int.MaxValue, "OBJECT_EXECUTION_ROOT_FACTS_CHANGED");
            if (requireArea) return;
            Check(entities.HasComponent<WindPoweredData>(input.Root), "OBJECT_EXECUTION_ROOT_CHANGED");
            WindPoweredData wind = entities.GetComponentData<WindPoweredData>(input.Root);
            Check(selected.WindNominalProductionRaw == wind.m_Production
                && selected.WindMaximumWindRaw == wind.m_MaximumWind && wind.m_Production > 0 && wind.m_MaximumWind > 0,
                "OBJECT_EXECUTION_ROOT_FACTS_CHANGED");
        }

        private void VerifyGroundDefinition(ControlPoint point, bool requireArea)
        {
            Check(payload != null, "GROUND_PREVIEW_PAYLOAD_UNAVAILABLE");
            var actual = payload!.RootObject;
            Check(actual.m_Position.Equals(point.m_Position) && actual.m_Rotation.Equals(point.m_Rotation)
                && actual.m_Elevation == point.m_Elevation, "GROUND_PREVIEW_NATIVE_POSE_CHANGED");
            if (requireArea) Check(payload.Areas.Length > 0, "AREA_GENERATION_FIXTURE_EMITTED_NO_AREAS");
            else
            {
                var manager = source!.EntityManager;
                var network = payload.CourseCreation.m_Prefab;
                Check(manager.Exists(network) && manager.HasComponent<NetGeometryData>(network)
                    && !manager.HasComponent<OutsideConnectionData>(network)
                    && (manager.GetComponentData<NetGeometryData>(network).m_Flags & Game.Net.GeometryFlags.OnWater) == 0,
                    "GROUND_PREVIEW_SPECIAL_SUBNET");
            }
            PlacementPosition = actual.m_Position;
            groundPoseVerified = true;
        }

        private void RequireProtectionWithOwnedSystems(bool expectBarrier, bool expectProducer)
        {
            ObserveProtection(expectBarrier, expectProducer);
            Check(ProtectionPassed, "OBJECT_DEFINITION_PROTECTION_CHANGED");
        }

        private void ObserveProtection(bool expectBarrier, bool expectProducer)
        {
            if (expectBarrier && expectProducer) protection!.Observe(barrier!, producer!);
            else if (expectBarrier) protection!.Observe(barrier!);
            else if (expectProducer) protection!.Observe(producer!);
            else protection!.Observe();
        }
        private void ObserveProducer()
        {
            if (producer != null)
            {
                producerCreationStarted = producer.CreationStarted; producerDestructionStarted = producer.DestructionStarted;
                producerCreated = producer.CreationReturned; producerDestroyed = producer.DestructionReturned;
                nativeCallStarted = producer.NativeCallStarted; nativeCallReturned = producer.NativeCallReturned;
                completionObserved = producer.CompletionObserved;
                parameterAllocationUnconfirmed = producer.ParameterAllocationUnconfirmed; parametersCreated = producer.ParametersCreated;
            }
            if (barrier != null)
            {
                barrierCreationStarted = barrier.CreationStarted; barrierDestructionStarted = barrier.DestructionStarted;
                barrierCreated = barrier.CreationReturned; barrierDestroyed = barrier.DestructionReturned;
            }
        }

        private void AuditAfterRelease() { protection?.Observe(); }

        internal ObjectDefinitionPayload RequirePayload(World expectedSource)
        {
            Check(MainThreadDispatcher.isMainThread && ChecksPassed && payload != null && payload.IsSinglePointCourse && source != null
                && source.IsCreated && ReferenceEquals(source, expectedSource), "OBJECT_DEFINITION_PAYLOAD_UNAVAILABLE");
            return payload!;
        }

        internal RelocationDefinitionPayload RequireRelocationPayload(World expectedSource)
        {
            Check(MainThreadDispatcher.isMainThread && RelocationPassed && source != null && source.IsCreated
                && ReferenceEquals(source, expectedSource), "RELOCATION_DEFINITION_PAYLOAD_UNAVAILABLE");
            return relocationPayload!;
        }

        internal JObject RelocationSnapshot() => new JObject {
            ["passed"] = RelocationPassed, ["resourcesReleased"] = ResourcesReleased,
            ["nativeWorkMayReadSource"] = NativeWorkMayReadSource, ["nativeCompleted"] = completionObserved,
            ["sourceUnchanged"] = relocationSourceUnchanged, ["observed"] = commands?.DeepClone(), ["failureCode"] = Value(failureCode)
        };

        // Snapshot reads captured ordinary facts only, including after the
        // source has gone away. No activePrefab/GetPrefab/World getter is used.
        internal JObject Snapshot() => new JObject {
            ["finished"] = Finished, ["checksPassed"] = ChecksPassed, ["resourcesReleased"] = ResourcesReleased,
            ["unknownNativeResponsibility"] = UnknownNativeResponsibility, ["nativeWorkMayReadSource"] = NativeWorkMayReadSource,
            ["nativeBuildQualified"] = nativeBuildQualified, ["patchRechecked"] = patchRechecked,
            ["inputRevalidatedAfterCreation"] = inputRevalidated,
            ["patchQualified"] = patch.Qualified, ["patchReason"] = patch.Reason,
            ["methodsChecked"] = patch.MethodsChecked, ["methodSetSha256"] = patch.MethodSetSha256,
            ["input"] = new JObject { ["observed"] = inputObserved, ["purpose"] = Value(inputPurpose), ["rootSubNetCount"] = inputNets,
                ["rootSubAreaCount"] = inputAreas, ["commandUpperBound"] = inputCommands, ["areaOutputNodeUpperBound"] = inputAreaNodes },
            ["nativeCallStarted"] = nativeCallStarted, ["nativeCallReturned"] = nativeCallReturned, ["completionObserved"] = completionObserved,
            ["parametersCreated"] = parametersCreated, ["parameterAllocationUnconfirmed"] = parameterAllocationUnconfirmed,
            ["producer"] = new JObject { ["addAttempted"] = capture?.Producer != null, ["addReturned"] = capture?.ProducerAdded == true,
                ["creationStarted"] = producerCreationStarted, ["creationReturned"] = producerCreated, ["destroyAttempted"] = capture?.ProducerDestroyAttempted == true,
                ["destructionStarted"] = producerDestructionStarted,
                ["destroyReturned"] = capture?.ProducerDestroyReturned == true, ["destructionReturned"] = producerDestroyed,
                ["released"] = capture?.ProducerReleased != false, ["failureCode"] = Value(capture?.ProducerReleaseFailure) },
            ["barrier"] = new JObject { ["addAttempted"] = capture?.Barrier != null, ["addReturned"] = capture?.BarrierAdded == true,
                ["creationStarted"] = barrierCreationStarted, ["creationReturned"] = barrierCreated, ["destroyAttempted"] = capture?.BarrierDestroyAttempted == true,
                ["destructionStarted"] = barrierDestructionStarted,
                ["destroyReturned"] = capture?.BarrierDestroyReturned == true, ["destructionReturned"] = barrierDestroyed,
                ["released"] = capture?.BarrierReleased != false, ["failureCode"] = Value(capture?.BarrierReleaseFailure) },
            ["protection"] = protection == null ? new JObject { ["observed"] = false } : protection.Snapshot(),
            ["commandInspectionPassed"] = commandInspectionPassed, ["commands"] = commands == null ? JValue.CreateNull() : commands.DeepClone(),
            ["materializationInputSupported"] = payload != null,
            ["areaGeneration"] = areaGeneration == null ? JValue.CreateNull() : (JToken)areaGeneration.Snapshot(),
            ["attachedNetwork"] = attachedNetwork?.DeepClone(),
            ["generatedRoot"] = generatedRoot == null ? JValue.CreateNull() : (JToken)generatedRoot.DeepClone(),
            ["rootGenerationFailure"] = rootGenerationFailure,
            ["rootValidation"] = rootValidation?.DeepClone(),
            ["rootApply"] = rootApply?.DeepClone(),
            ["rootValidationReleased"] = rootValidationReleased,
            ["groundPoseVerified"] = groundPoseVerified, ["placementOffsetY"] = placementOffsetY,
            ["elapsedMilliseconds"] = elapsedMilliseconds, ["failureCode"] = Value(failureCode), ["exceptionType"] = Value(exceptionType),
            ["playbackCalled"] = false,
            ["scope"] = "One native definition job with an observed ground pose. Placement legality, fees and construction remain unqualified."
        };

        private void Fail(string code) { failureCode ??= code; }
        private static JToken Value(string? value) => value == null ? JValue.CreateNull() : new JValue(value);
        private static string ShortType(Exception error)
        { string value = error.GetType().FullName ?? error.GetType().Name; return value.Length <= 128 ? value : value.Substring(0, 128); }
        private static void Check(bool condition, string code) { if (!condition) throw new CheckFailure(code); }
        private sealed class CheckFailure : Exception
        { internal readonly string Code; internal CheckFailure(string code) { Code = code; } }
    }
}
#endif
