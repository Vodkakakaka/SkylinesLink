using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Colossal.Entities;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.SceneFlow;
using Game.UI.InGame;
using SkylinesLink.Application.Buildings;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Placement = Game.Net.PlacementFlags;
using NetNode = Game.Net.Node;
using NetEdge = Game.Net.Edge;
using CurveMath = Colossal.Mathematics.MathUtils;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeRoadDefinition
    {
        private readonly UpdateSystem update;
        private (World World, RoadDefinitionReader Reader)? retained;
        private NativeRoadCourseSplit? retainedSplit;
        private NativeRoadNodes? retainedZoning;
        private bool destructionAttempted;

        internal NativeRoadDefinition(UpdateSystem update) { this.update = update; }

        internal RoadDefinitionResultV17 Capture(WorldContextTracker context, WorldContextSnapshot scope, RoadDefinitionQueryV14 query) =>
            Capture(context, scope, query, null);

        private RoadBuildFinished SubmitRoad(string operationId, WorldContextTracker context, WorldContextSnapshot scope,
            RoadBuildTarget target, Action<Action> applyIfCurrent)
        {
            bool entered = false;
            RoadBuiltEdge[]? published = null;
            RoadSplitEvidence[]? splits = null;
            int? charge = null;
            var rejection = InspectPreparedRoad(context, scope, target.ToQuery(), target.CandidateVersion, (observation, graph, cost) => {
                if (!RoadApplyReady(graph.World, scope)) return "ROAD_APPLY_UI_OR_SAVE_BUSY";
                try
                {
                    return graph.Publish(observation, cost, write => applyIfCurrent(() => {
                        entered = true;
                        write();
                    }));
                }
                finally
                {
                    if (graph.ChargeConfirmed) charge = cost;
                    published = graph.PublishedEdges;
                    splits = graph.PublishedSplits;
                }
            });
            if (published != null) return new RoadBuildFinished(operationId, SubmissionKnowledge.Submitted, rejection ?? "ROAD_PUBLISHED", published, charge, splits);
            return new RoadBuildFinished(operationId, entered ? SubmissionKnowledge.Unknown : SubmissionKnowledge.NotSubmitted,
                rejection ?? "ROAD_APPLY_UNCONFIRMED", charge: charge);
        }

        private static bool RoadApplyReady(World world, WorldContextSnapshot scope) =>
            NativeMenuBindings.ReadyManager(scope) is { } manager &&
            world.GetExistingSystemManaged<GameScreenUISystem>()?.activeScreen == GameScreenUISystem.GameScreen.Main &&
            manager.userInterface?.overlayBindings?.currentlyActiveScreen == OverlayScreen.None &&
            Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted &&
            world.GetExistingSystemManaged<ToolOutputBarrier>() is { } barrier && NativeEndFrame.QueueEmpty(barrier);

        // The inspection runs synchronously while the rebuilt graph is owned by
        // this capture. Only ordinary values may outlive it.
        internal string? InspectPreparedRoad(WorldContextTracker context, WorldContextSnapshot scope, RoadDefinitionQueryV14 query,
            string expectedVersion, Func<RoadDefinitionResultV17Observed, RoadCandidateGraph, int, string?> inspect)
        {
            if (!PlacementDefinitionReadBroker.IncludesCandidateVersion(query)) return "ROAD_CANDIDATE_UNCONFIRMED";
            string? rejection = "ROAD_CANDIDATE_UNCONFIRMED";
            var result = Capture(context, scope, query, (observed, graph, current) => {
                rejection = RoadCandidateVersion.Recheck(query, observed, expectedVersion);
                if (rejection != null) return;
                if (!current()) { rejection = "SCOPE_CHANGED"; return; }
                if (graph is not { } candidate) { rejection = "ROAD_BUILD_GRAPH_UNAVAILABLE"; return; }
                rejection = candidate.PrepareMembers(observed, out int cost);
                if (rejection != null) return;
                if (!current()) { rejection = "SCOPE_CHANGED"; return; }
                rejection = inspect(observed, candidate, cost);
            });
            return result is RoadDefinitionResultV17Unavailable unavailable ? unavailable.Reason : rejection;
        }

        private RoadDefinitionResultV17 Capture(WorldContextTracker context, WorldContextSnapshot scope, RoadDefinitionQueryV14 query,
            Action<RoadDefinitionResultV17Observed, RoadCandidateGraph?, Func<bool>>? inspect)
        {
            if (retained != null || retainedSplit != null || retainedZoning != null) return Missing("RESOURCE_RELEASE_UNCONFIRMED");
            if (!NativeConstructionBuild.RoadDefinitions) return Missing("SDK_UNSUPPORTED");
            if (scope.InstanceId != query.Scope.InstanceId || scope.Generation.ToString(CultureInfo.InvariantCulture) != query.Scope.Generation)
                return Missing("SCOPE_CHANGED");
            var manager = NativeMenuBindings.ReadyManager(scope);
            var world = update.World;
            if (manager == null || world is not { IsCreated: true } ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update) ||
                world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs ||
                world.GetExistingSystemManaged<TerrainSystem>() is not { } terrain ||
                world.GetExistingSystemManaged<RoadDefinitionReader>() != null)
                return Missing("SOURCE_UNAVAILABLE");

            RoadDefinitionResultV17 result;
            try
            {
                if (!StillCurrent()) return Missing("SCOPE_CHANGED");
                var reader = AttachReader(world);
                if (reader == null)
                    result = Missing("SOURCE_UNAVAILABLE");
                else if (!StillCurrent()) result = Missing("SCOPE_CHANGED");
                else
                {
                    result = reader.Run(prefabs, terrain, query);
                    if (result is RoadDefinitionResultV17Observed observed && reader.CapturedForSplit is { } input)
                    {
                        var split = new NativeRoadCourseSplit(world);
                        retainedSplit = split;
                        if (inspect == null) observed.Split = ReadSplit(null);
                        else
                        {
                            RoadCandidateGraph? graph = null;
                            observed.Split = ReadSplit(candidate => graph = candidate);
                            inspect(observed, graph, StillCurrent);
                        }

                        RoadDefinitionResultV17ObservedSplit ReadSplit(Action<RoadCandidateGraph>? remember)
                        {
                            try { return split.Read(input.Creation, input.Course, query, StillCurrent, remember); }
                            catch (Exception) { return NativeRoadCourseSplit.Unavailable("SPLIT_OUTPUT_UNCONFIRMED"); }
                        }
                    }
                }
            }
            catch (Exception) { result = Missing("CAPTURE_FAILED"); }
            finally { Release(); }
            if (retained != null || retainedSplit != null) return Missing("RESOURCE_RELEASE_UNCONFIRMED");
            return StillCurrent() ? result : Missing("SCOPE_CHANGED");

            bool StillCurrent() => context.AllowsWorld(scope.InstanceId, scope.Generation) &&
                ReferenceEquals(NativeMenuBindings.ReadyManager(scope), manager) && world.IsCreated &&
                ReferenceEquals(update.World, world) && ReferenceEquals(world.GetExistingSystemManaged<PrefabSystem>(), prefabs) &&
                ReferenceEquals(world.GetExistingSystemManaged<TerrainSystem>(), terrain);
        }

        private RoadDefinitionReader? AttachReader(World world)
        {
            var reader = new RoadDefinitionReader();
            retained = (world, reader);
            world.AddSystemManaged(reader);
            return ReferenceEquals(world.GetExistingSystemManaged<RoadDefinitionReader>(), reader) ? reader : null;
        }

        internal bool Release()
        {
            if (retainedZoning?.Release() == true) retainedZoning = null;
            if (retainedSplit?.Release() == true) retainedSplit = null;
            if (retained is not { } owner) return retainedSplit == null && retainedZoning == null;
            try
            {
                if (!owner.World.IsCreated) return false;
                var registered = owner.World.GetExistingSystemManaged<RoadDefinitionReader>();
                if (ReferenceEquals(registered, owner.Reader) && ReferenceEquals(owner.Reader.World, owner.World))
                {
                    if (destructionAttempted) return false;
                    destructionAttempted = true;
                    owner.World.DestroySystemManaged(owner.Reader);
                }
                if (owner.Reader.World != null || ReferenceEquals(owner.World.GetExistingSystemManaged<RoadDefinitionReader>(), owner.Reader))
                    return false;
                retained = null;
                destructionAttempted = false;
                return retainedSplit == null && retainedZoning == null;
            }
            catch (Exception) { return false; }
        }

        internal static RoadDefinitionResultV17Unavailable Missing(string reason) => new() { Kind = "unavailable", Reason = reason };
    }

    [DisableAutoCreation]
    public sealed partial class RoadDefinitionReader : SystemBase
    {
        private Action? capture;
        internal (CreationDefinition Creation, NetCourse Course)? CapturedForSplit { get; private set; }
        protected override void OnCreate() { Enabled = false; }

        internal RoadDefinitionResultV17 Run(PrefabSystem prefabs, TerrainSystem terrain, RoadDefinitionQueryV14 query) =>
            RunCapture<RoadDefinitionResultV17?>(() => Read(prefabs, terrain, query), null) ?? NativeRoadDefinition.Missing("SOURCE_UNAVAILABLE");

        private T RunCapture<T>(Func<T> read, T fallback)
        {
            T result = fallback;
            capture = () => result = read();
            try
            {
                Enabled = true;
                Update();
                return result;
            }
            finally { Enabled = false; capture = null; }
        }

        protected override void OnUpdate() => capture?.Invoke();

        private RoadDefinitionResultV17 Read(PrefabSystem prefabs, TerrainSystem terrain, RoadDefinitionQueryV14 query)
        {
            var entities = EntityManager;
            var asset = new Entity { Index = (int)query.Asset.Index, Version = (int)query.Asset.Version };
            var (startAnchor, endAnchor) = PlacementDefinitionReadBroker.RoadEndpoints(query);
            var tangent = PlacementDefinitionReadBroker.Tangent(query);
            // Bind the native producer's lookups for the selected endpoint modes.
            var locked = GetComponentLookup<Locked>(true);
            var net = GetComponentLookup<NetData>(true);
            ComponentLookup<Elevation> elevations = default;
            var job = new NetToolSystem.CreateDefinitionsJob {
                m_Mode = tangent == null ? NetToolSystem.Mode.Straight : NetToolSystem.Mode.SimpleCurve,
                m_NetPrefab = asset,
                m_OwnerData = GetComponentLookup<Owner>(true),
                m_TransformData = GetComponentLookup<Game.Objects.Transform>(true),
                m_CurveData = GetComponentLookup<Game.Net.Curve>(true),
                m_NetGeometryData = GetComponentLookup<NetGeometryData>(true),
                m_PlaceableData = GetComponentLookup<PlaceableNetData>(true),
                m_PrefabSubObjects = GetBufferLookup<SubObject>(true)
            };
            if (startAnchor.IsAttached || endAnchor.IsAttached)
            {
                job.m_NodeData = GetComponentLookup<NetNode>(true);
                job.m_EdgeData = GetComponentLookup<NetEdge>(true);
                job.m_PrefabRefData = GetComponentLookup<PrefabRef>(true);
                elevations = GetComponentLookup<Elevation>(true);
            }
            if (!Dependency.IsCompleted) return NativeRoadDefinition.Missing("SOURCE_BUSY");
            Dependency.Complete();
            if (!NativePlacementAssets.TryGetRegistered(entities, prefabs, asset, out var prefab))
                return NativeRoadDefinition.Missing("ASSET_UNAVAILABLE");
            if (NativePlacementAssets.ReadNativeId(prefabs, prefab!) != query.Asset.NativeId)
                return NativeRoadDefinition.Missing("ASSET_ID_CHANGED");
            if (locked.HasComponent(asset) && locked.IsComponentEnabled(asset))
                return NativeRoadDefinition.Missing("ROAD_LOCKED");
            if (!net.TryGetComponent(asset, out var data) ||
                !job.m_NetGeometryData.TryGetComponent(asset, out var geometry) ||
                !job.m_PlaceableData.TryGetComponent(asset, out var placement) ||
                !SupportsGroundRoad(prefab!, data, geometry, placement) ||
                job.m_PrefabSubObjects.TryGetBuffer(asset, out var children) && !SupportsCourseObjects(children))
                return NativeRoadDefinition.Missing("ROAD_MODE_UNAVAILABLE");

            string? rejected = CheckOffset(startAnchor.ElevationOffset, placement, asset) ??
                CheckOffset(endAnchor.ElevationOffset, placement, asset);
            if (rejected != null) return NativeRoadDefinition.Missing(rejected);
            var height = terrain.GetHeightData();
            if (!height.isCreated || !NativePlacementSurface.UsableGrid(height.resolution, height.scale, height.offset, height.heights.Length))
                return NativeRoadDefinition.Missing("TERRAIN_UNAVAILABLE");
            WaterSurfaceData<SurfaceWater> water = default;
            if (startAnchor.ElevationOffset > 0f || endAnchor.ElevationOffset > 0f)
            {
                if (World.GetExistingSystemManaged<WaterSystem>() is not { } waterSystem)
                    return NativeRoadDefinition.Missing("ELEVATION_WATER_UNAVAILABLE");
                water = waterSystem.GetSurfaceData(out var writer);
                if (!water.isCreated || !water.hasDepths ||
                    !NativePlacementSurface.UsableGrid(water.resolution, water.scale, water.offset, water.depths.Length))
                    return NativeRoadDefinition.Missing("ELEVATION_WATER_UNAVAILABLE");
                if (!writer.IsCompleted) return NativeRoadDefinition.Missing("SOURCE_BUSY");
                writer.Complete();
            }
            rejected = ReadPoint(startAnchor, out var start);
            if (rejected != null) return NativeRoadDefinition.Missing(rejected);
            rejected = ReadPoint(endAnchor, out var end);
            if (rejected != null) return NativeRoadDefinition.Missing(rejected);
            if (start.m_Position.xz.Equals(end.m_Position.xz))
                return NativeRoadDefinition.Missing("ROAD_LENGTH_OUT_OF_RANGE");
            if (geometry.m_MaxSlopeSteepness == 0f && start.m_Position.y != end.m_Position.y &&
                (startAnchor.ElevationOffset != 0f || endAnchor.ElevationOffset != 0f))
                return NativeRoadDefinition.Missing("ELEVATION_REQUIRES_LEVEL_ROAD");
            if (endAnchor.IsAttached && geometry.m_MaxSlopeSteepness == 0f && start.m_Position.y != end.m_Position.y)
                return NativeRoadDefinition.Missing(endAnchor.IsEdge ? "EDGE_ELEVATION_UNSUPPORTED" : "NODE_ELEVATION_UNSUPPORTED");
            ControlPoint middle = default;
            if (tangent != null)
            {
                if (!math.isfinite(geometry.m_DefaultWidth) || geometry.m_DefaultWidth <= 0f)
                    return NativeRoadDefinition.Missing("ROAD_MODE_UNAVAILABLE");
                if (!TryPoint(ref height, (float)tangent.X, (float)tangent.Z, out middle))
                    return NativeRoadDefinition.Missing("TERRAIN_UNAVAILABLE");
                if (middle.m_Position.xz.Equals(start.m_Position.xz) || middle.m_Position.xz.Equals(end.m_Position.xz))
                    return NativeRoadDefinition.Missing("TANGENT_DEGENERATE");
            }
            if (!DefinitionProducerPatchProbe.Observe(allowMissingHarmony: true).Qualified)
                return NativeRoadDefinition.Missing("PATCH_UNSUPPORTED");

            using var points = new NativeList<ControlPoint>(tangent == null ? 2 : 3, Allocator.Temp);
            using var upgrades = new NativeList<NetToolSystem.UpgradeState>(0, Allocator.Temp);
            using var commands = new EntityCommandBuffer(Allocator.Temp);
            points.Add(start);
            if (tangent != null) points.Add(middle);
            points.Add(end);
            job.m_ControlPoints = points;
            job.m_UpgradeStates = upgrades;
            job.m_CommandBuffer = commands;
            job.m_TerrainHeightData = height;
            job.Execute(); // Synchronous, no scheduled borrower of these inputs.
            if (geometry.m_MaxSlopeSteepness == 0f) end.m_Position.y = start.m_Position.y;
            (CreationDefinition Creation, NetCourse Course) candidate;
            try { candidate = NativeDefinitionCommands.ReadRoad(commands, asset, start, end); }
            catch (Exception) { return NativeRoadDefinition.Missing("NATIVE_COMMANDS_INVALID"); }
            if (PlacementDefinitionReadBroker.IncludesSplit(query)) CapturedForSplit = candidate;
            var course = candidate.Course;
            var curve = course.m_Curve;
            var from = course.m_StartPosition;
            var to = course.m_EndPosition;
            return new RoadDefinitionResultV17Observed {
                Kind = "observed", Scope = new() { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                Asset = new() { Index = query.Asset.Index, Version = query.Asset.Version, NativeId = query.Asset.NativeId },
                StartAttachment = startAnchor.IsAttached ? new() {
                    Index = from.m_Entity.Index, Version = from.m_Entity.Version, CurvePosition = startAnchor.IsEdge ? from.m_SplitPosition : (double?)null } : null,
                EndAttachment = endAnchor.IsAttached ? new() {
                    Index = to.m_Entity.Index, Version = to.m_Entity.Version, CurvePosition = endAnchor.IsEdge ? to.m_SplitPosition : (double?)null } : null,
                TangentIntersection = tangent == null ? null : new() { X = tangent.X, Z = tangent.Z },
                StartElevationOffset = from.m_Elevation.x, EndElevationOffset = to.m_Elevation.x,
                Curve = new() { Vector(curve.a), Vector(curve.b), Vector(curve.c), Vector(curve.d) }, Length = course.m_Length
            };

            string? ReadPoint(PlacementDefinitionReadBroker.RoadEnd anchor, out ControlPoint point)
            {
                if (!anchor.IsAttached)
                {
                    if (!TryPoint(ref height, (float)anchor.X, (float)anchor.Z, out point)) return "TERRAIN_UNAVAILABLE";
                    float offset = anchor.ElevationOffset;
                    if (offset == 0f) return null;
                    float depth = 0f;
                    if (offset > 0f && !NativePlacementSurface.TrySampleDepth(ref water, point.m_Position, out depth))
                        return "ELEVATION_WATER_UNAVAILABLE";
                    return ApplyElevation(ref point, offset, depth, placement.m_MinWaterElevation);
                }

                point = default;
                var entity = new Entity { Index = anchor.Index, Version = anchor.Version };
                bool edge = anchor.IsEdge;
                if (!NativeEntityRead.Published(entities, entity))
                    return edge ? "EDGE_UNAVAILABLE" : "NODE_UNAVAILABLE";
                if (job.m_OwnerData.HasComponent(entity) ||
                    !job.m_PrefabRefData.TryGetComponent(entity, out var anchorPrefab) ||
                    !NativePlacementAssets.IsRegisteredEntity(entities, anchorPrefab.m_Prefab) ||
                    !net.TryGetComponent(anchorPrefab.m_Prefab, out var anchorNet) || !NetUtils.CanConnect(data, anchorNet) ||
                    !job.m_NetGeometryData.TryGetComponent(anchorPrefab.m_Prefab, out var anchorGeometry) ||
                    (anchorGeometry.m_Flags & GeometryFlags.Marker) != 0 ||
                    edge && ((geometry.m_Flags | anchorGeometry.m_Flags) & GeometryFlags.NoEdgeConnection) != 0)
                    return edge ? "EDGE_INCOMPATIBLE" : "NODE_INCOMPATIBLE";
                if (elevations.TryGetComponent(entity, out var heightOffset) && !heightOffset.m_Elevation.Equals(float2.zero))
                    return edge ? "EDGE_ELEVATION_UNSUPPORTED" : "NODE_ELEVATION_UNSUPPORTED";

                float3 position;
                quaternion rotation;
                float split = (float)anchor.CurvePosition.GetValueOrDefault();
                if (edge)
                {
                    if (job.m_NodeData.HasComponent(entity) || !job.m_EdgeData.HasComponent(entity) ||
                        !job.m_CurveData.TryGetComponent(entity, out var edgeCurve))
                        return "EDGE_UNAVAILABLE";
                    position = CurveMath.Position(edgeCurve.m_Bezier, split);
                    rotation = NetUtils.GetNodeRotation(CurveMath.Tangent(edgeCurve.m_Bezier, split));
                }
                else
                {
                    if (job.m_EdgeData.HasComponent(entity) || !job.m_NodeData.TryGetComponent(entity, out var node))
                        return "NODE_UNAVAILABLE";
                    position = node.m_Position;
                    rotation = node.m_Rotation;
                }
                if (!math.all(math.isfinite(position)) || !math.all(math.isfinite(rotation.value)) ||
                    !TryPoint(ref height, position.x, position.z, out point))
                    return "TERRAIN_UNAVAILABLE";
                point.m_OriginalEntity = entity;
                point.m_CurvePosition = split;
                point.m_Position = position;
                point.m_Rotation = rotation;
                point.m_Direction = math.normalizesafe(math.mul(rotation, new float3(0, 0, 1)).xz);
                return null;
            }
        }

        internal static string? CheckOffset(float offset, PlaceableNetData placement, Entity asset)
        {
            if (offset < 0f && placement.m_UndergroundPrefab != Entity.Null && placement.m_UndergroundPrefab != asset)
                return "ELEVATION_ASSET_VARIANT_REQUIRED";
            return offset < placement.m_ElevationRange.min || offset > placement.m_ElevationRange.max
                ? "ELEVATION_OUT_OF_RANGE" : null;
        }

        internal static string? ApplyElevation(ref ControlPoint point, float offset, float depth, float minimumOverWater)
        {
            // Positive heights follow the stock snap base. Negative heights start at terrain.
            if (offset > 0f && depth >= 0.2f && (!math.isfinite(minimumOverWater) || offset < minimumOverWater))
                return "ELEVATION_WATER_CLEARANCE";
            float elevation = point.m_Position.y + (offset > 0f ? depth : 0f) + offset;
            if (!math.isfinite(elevation) || math.abs(elevation) > 2_000_000f) return "ELEVATION_OUT_OF_RANGE";
            point.m_Position.y = elevation;
            point.m_Elevation = offset;
            return null;
        }

        internal static bool SupportsGroundRoad(PrefabBase prefab, NetData data, NetGeometryData geometry, PlaceableNetData placement)
        {
            const Placement allowed = Placement.OnGround | Placement.AllowParallel |
                Placement.DisallowZoneOverlay | Placement.DisallowPlacementOverride;
            return prefab is RoadPrefab { m_RoadType: RoadType.Normal } &&
                (data.m_RequiredLayers & Game.Net.Layer.Road) != 0 &&
                (placement.m_PlacementFlags & Placement.OnGround) != 0 && (placement.m_PlacementFlags & ~allowed) == 0 &&
                placement.m_SetUpgradeFlags.Equals(default(CompositionFlags)) && placement.m_UnsetUpgradeFlags.Equals(default(CompositionFlags)) &&
                math.isfinite(placement.m_ElevationRange.min) && math.isfinite(placement.m_ElevationRange.max) &&
                placement.m_ElevationRange.min <= 0 && placement.m_ElevationRange.max >= 0 &&
                math.isfinite(geometry.m_MaxSlopeSteepness) && geometry.m_MaxSlopeSteepness >= 0 &&
                math.isfinite(geometry.m_EdgeLengthRange.min) && math.isfinite(geometry.m_EdgeLengthRange.max) &&
                geometry.m_EdgeLengthRange.min >= 0 && geometry.m_EdgeLengthRange.max > 0 &&
                geometry.m_EdgeLengthRange.min <= geometry.m_EdgeLengthRange.max;
        }

        internal static bool SupportsCourseObjects(DynamicBuffer<SubObject> buffer)
        {
            if (buffer.Length > 64) return false;
            foreach (var child in buffer)
                if ((child.m_Flags & (SubObjectFlags.MakeOwner | SubObjectFlags.CoursePlacement)) != 0) return false;
            return true;
        }

        private static bool TryPoint(ref TerrainHeightData height, float x, float z, out ControlPoint point)
        {
            point = default;
            var position = new float3(x, 0f, z);
            if (!NativePlacementSurface.InGrid(TerrainUtils.ToHeightmapSpace(ref height, position).xz, height.resolution)) return false;
            position.y = TerrainUtils.SampleHeight(ref height, position, out var normal);
            if (!math.isfinite(position.y) || !math.all(math.isfinite(normal))) return false;
            point = NativePlacementSurface.GroundControlPoint(position, normal, position.y, quaternion.identity);
            return true;
        }

        private static List<double> Vector(float3 value) => new List<double>(3) { value.x, value.y, value.z };
    }
}
