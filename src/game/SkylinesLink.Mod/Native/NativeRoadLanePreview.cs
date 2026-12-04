using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Observed = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewObserved;
using Preview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreview;
using UnavailablePreview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewUnavailable;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeRoadLanePreview
    {
        internal static Preview Read(RoadGeometrySystem reader, TerrainSystem terrain, IReadOnlyList<RoadEdgeCommands.Draft> drafts,
            Entity[] edges, Entity[] path, Func<bool> isCurrent, List<RoadLaneCommands.Draft>? preparation,
            out IReadOnlyList<RoadLaneConnections.Row>? connectionRows, out int retainedOriginalLanes, Entity building = default,
            bool linked = false, List<RoadLaneCommands.RebuiltLane>? rebuilt = null)
        {
            const int LaneBudget = 128;
            connectionRows = null;
            retainedOriginalLanes = 0;
            var world = reader.World;
            if (!isCurrent() || world.GetExistingSystemManaged<CityConfigurationSystem>() is not { } city)
                return Unavailable("LANE_SOURCE_UNAVAILABLE");
            if (RoadEdgeLaneJob.Current is not { } job || !job.PatchesQualified()) return Unavailable("LANE_PATCH_UNSUPPORTED");

            var entities = world.EntityManager;
            using var buildings = entities.CreateEntityQuery(ComponentType.ReadOnly<BuildingConfigurationData>());
            using var spawnable = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<GlobalSpawnableFilterData>() }, Options = EntityQueryOptions.IncludeSystems,
            });
            if (buildings.CalculateEntityCount() != 1 || spawnable.CalculateEntityCount() != 1)
                return Unavailable("LANE_SOURCE_UNAVAILABLE");

            var targets = new List<RoadLaneCommands.Target>(path.Length);
            var prefabTypes = new Dictionary<Entity, NetLaneArchetypeData>();
            bool attached = building != Entity.Null;
            if (attached && !ReferenceEquals(path, edges)) return Unavailable("LANE_INPUT_UNSUPPORTED");
            bool anchorRequested = false, hasMiddles = false;
            int maximumLanes = 0;
            for (int i = 0; i < path.Length; i++)
            {
                var edge = path[i];
                if (attached)
                {
                    if ((!linked || drafts[i].OriginalEdge == Entity.Null) &&
                        (!entities.TryGetComponent<Owner>(edge, out var owner) || owner.m_Owner != building) ||
                        !entities.TryGetBuffer<ConnectedNode>(edge, true, out var links)) return Unavailable("LANE_INPUT_UNSUPPORTED");
                    hasMiddles |= links.Length != 0;
                }
                int index = attached ? i : Array.IndexOf(edges, edge);
                if (index < 0 || drafts[index].Replacement.HasValue || !Admit(edge, drafts[index]))
                    return Unavailable("LANE_INPUT_UNSUPPORTED");
            }
            // Keep the new-road rows when an affected piece cannot be admitted.
            // Passage through Admit is required before any private lane input is staged.
            if (!attached)
                for (int i = 0; i < drafts.Count; i++)
                    if (drafts[i].Replacement.HasValue) _ = Admit(edges[i], drafts[i]);

            RoadLaneCommands.BuildingAnchors? anchors = null;
            if (attached && anchorRequested && !TryReadBuildingAnchors(entities, building, out anchors))
                return Unavailable("LANE_ANCHOR_INPUT_UNSUPPORTED");
            RoadLaneConnections? connections = null;
            if (hasMiddles && (connections = RoadLaneConnections.Prepare(entities, edges, building, LaneBudget - maximumLanes, linked)) == null)
                return Unavailable("LANE_MIDDLE_CONNECTION_INPUT_UNSUPPORTED");

            // Native reuse reads an original owner's lane buffer. Every staged
            // owner gets a fresh buffer so no published lane enters the write query.
            foreach (var target in targets)
            {
                var edge = target.Edge;
                entities.AddComponent<RoadLaneInput>(edge);
                entities.AddComponentData(edge, target.Seed);
                if (target.Order is { } order) entities.AddComponentData(edge, order);
                entities.AddBuffer<Game.Net.SubLane>(edge);
                if (!attached) entities.AddBuffer<ConnectedNode>(edge);
            }
            using var input = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<RoadLaneInput>(), ComponentType.ReadOnly<RoadCompositionInput>(),
                    ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<EdgeGeometry>(),
                    ComponentType.ReadOnly<PseudoRandomSeed>(), ComponentType.ReadOnly<Game.Net.SubLane>(),
                    ComponentType.ReadOnly<ConnectedNode>(), ComponentType.ReadOnly<Composition>(), ComponentType.ReadOnly<Curve>(),
                    ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<Temp>() },
                Options = EntityQueryOptions.IncludeDisabledEntities,
            });
            using var members = input.ToEntityArray(Allocator.Temp);
            if (!isCurrent() || members.Length != targets.Count) return Unavailable("LANE_SOURCE_UNAVAILABLE");
            foreach (var member in members)
                if (RoadLaneCommands.FindTarget(targets, member) < 0) return Unavailable("LANE_INPUT_UNSUPPORTED");

            using var output = new EntityCommandBuffer(Allocator.TempJob);
            using var skip = new NativeQueue<Lane>(Allocator.TempJob);
            job.Run(reader, input, city, terrain.GetHeightData(false), buildings.GetSingleton<BuildingConfigurationData>(),
                spawnable.GetSingleton<GlobalSpawnableFilterData>(), output, skip);
            if (skip.Count != 0 || !isCurrent()) return Unavailable("LANE_OUTPUT_UNCONFIRMED");
            var preview = RoadLaneCommands.Read(output, entities, targets, prefabTypes, maximumLanes, preparation, anchors, connections,
                out retainedOriginalLanes, includeBody: !linked, rebuilt: rebuilt);
            if (preview is Observed) connectionRows = connections?.Rows;
            return preview;

            bool Admit(Entity edge, RoadEdgeCommands.Draft draft)
            {
                var temp = entities.GetComponentData<Temp>(edge);
                bool existing = linked && draft.OriginalEdge != Entity.Null;
                bool fresh = attached ? RoadEdgeCommands.IsFreshAttachedTemp(temp) : draft.Replacement.HasValue
                    ? RoadEdgeCommands.IsSplitPiece(temp) : RoadEdgeCommands.IsEssentialNewEdge(temp);
                HashSet<Entity>? originals = null;
                if (existing && !TryReadOriginalLanes(entities, edge, temp, out originals)) return false;
                if (draft.Seed is not { } seed || linked && !draft.Order.HasValue ||
                    !existing && !fresh ||
                    entities.HasComponent<RoadLaneInput>(edge) || entities.HasComponent<PseudoRandomSeed>(edge) ||
                    entities.HasBuffer<Game.Net.SubLane>(edge) || !attached && entities.HasBuffer<ConnectedNode>(edge)) return false;
                var composition = entities.GetComponentData<Composition>(edge).m_Edge;
                if (!entities.TryGetBuffer<NetCompositionLane>(composition, true, out var lanes) || lanes.Length > 32 ||
                    !entities.TryGetComponent<NetGeometryData>(draft.Prefab, out var geometryData)) return false;
                bool single = NetUtils.TryGetCombinedSegmentForLanes(entities.GetComponentData<EdgeGeometry>(edge), geometryData, out _);
                int count = (single ? 1 : 2) * lanes.Length;
                if (maximumLanes + count > LaneBudget) return false;
                foreach (var lane in lanes)
                {
                    if (!AdmitLane(entities, lane, prefabTypes)) return false;
                    anchorRequested |= (lane.m_Flags & LaneFlags.FindAnchor) != 0;
                }
                maximumLanes += count;
                targets.Add(new RoadLaneCommands.Target(edge, seed, count, draft.Replacement, originals, temp.m_Flags,
                    linked ? draft.Order : null));
                return true;
            }
        }

        private static bool TryReadOriginalLanes(EntityManager entities, Entity edge, Temp temp, out HashSet<Entity> originals)
        {
            originals = new HashSet<Entity>();
            var road = temp.m_Original;
            if (!NativeEntityRead.Published(entities, road) || entities.HasComponent<Owner>(edge) ||
                (temp.m_Flags & (TempFlags.Select | TempFlags.Hidden | TempFlags.Duplicate)) != 0 ||
                !entities.TryGetComponent<Curve>(road, out var shape) ||
                !entities.TryGetComponent<Curve>(edge, out var candidate) || !RoadEdgeCommands.MatchesExistingRoad(temp, candidate, shape) ||
                !entities.HasComponent<EdgeGeometry>(road) || !entities.HasComponent<StartNodeGeometry>(road) ||
                !entities.HasComponent<EndNodeGeometry>(road) ||
                !entities.TryGetBuffer<Game.Net.SubLane>(road, true, out var lanes) || lanes.Length > 128) return false;
            foreach (var row in lanes)
            {
                var lane = row.m_SubLane;
                if (!NativeEntityRead.Published(entities, lane) || entities.HasComponent<Hidden>(lane) || entities.HasComponent<Disabled>(lane)) return false;
                if (entities.HasComponent<Game.Net.SecondaryLane>(lane)) continue;
                if (!entities.TryGetComponent<Owner>(lane, out var owner) || owner.m_Owner != road || !entities.HasComponent<Game.Net.Lane>(lane) ||
                    !entities.HasComponent<PrefabRef>(lane) || !originals.Add(lane)) return false;
            }
            return true;
        }

        private static bool TryReadBuildingAnchors(EntityManager entities, Entity building, out RoadLaneCommands.BuildingAnchors? anchors)
        {
            anchors = null;
            if (!entities.TryGetComponent<PrefabRef>(building, out var prefab) ||
                !entities.HasComponent<Game.Objects.Transform>(building) || !entities.HasComponent<Disabled>(building)) return false;
            if (!entities.TryGetBuffer<Game.Prefabs.SubLane>(prefab.m_Prefab, true, out var lanes) || lanes.Length == 0) return true;
            if (lanes.Length > 64) return false;
            var paths = new HashSet<(Entity Prefab, ushort Index)>();
            foreach (var lane in lanes)
            {
                if (math.any(lane.m_NodeIndex < 0) || math.any(lane.m_NodeIndex > ushort.MaxValue) ||
                    !NativePlacementAssets.IsRegisteredEntity(entities, lane.m_Prefab) ||
                    !math.all(math.isfinite(lane.m_Curve.a)) || !math.all(math.isfinite(lane.m_Curve.d))) return false;
                paths.Add((lane.m_Prefab, (ushort)lane.m_NodeIndex.x));
                paths.Add((lane.m_Prefab, (ushort)lane.m_NodeIndex.y));
            }
            anchors = new RoadLaneCommands.BuildingAnchors(building, paths);
            return true;
        }

        private static bool AdmitLane(EntityManager entities, NetCompositionLane lane, Dictionary<Entity, NetLaneArchetypeData> types)
        {
            if (!math.all(math.isfinite(lane.m_Position)) || (lane.m_Flags & LaneFlags.HasAuxiliary) != 0) return false;
            var prefab = lane.m_Lane;
            var flags = lane.m_Flags;
            if ((flags & LaneFlags.Utility) != 0 && !entities.HasComponent<UtilityLaneData>(prefab)) return false;
            if ((flags & (LaneFlags.Master | LaneFlags.Road | LaneFlags.Track)) == (LaneFlags.Master | LaneFlags.Road | LaneFlags.Track))
            {
                if (!entities.TryGetComponent<CarLaneData>(prefab, out var car)) return false;
                prefab = car.m_NotTrackLanePrefab;
            }
            if (!types.TryGetValue(prefab, out var archetypes))
            {
                if (!NativePlacementAssets.IsRegisteredEntity(entities, prefab) || entities.HasBuffer<PlaceholderObjectElement>(prefab) ||
                    !entities.TryGetComponent<NetLaneData>(prefab, out var data) || !math.isfinite(data.m_Width) || data.m_Width < 0f ||
                    !entities.TryGetComponent<NetLaneArchetypeData>(prefab, out archetypes)) return false;
                types.Add(prefab, archetypes);
            }
            return ((flags & LaneFlags.Slave) != 0 ? archetypes.m_EdgeSlaveArchetype :
                (flags & LaneFlags.Master) != 0 ? archetypes.m_EdgeMasterArchetype : archetypes.m_EdgeLaneArchetype).Valid;
        }

        internal static UnavailablePreview Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }

    internal struct RoadLaneInput : IComponentData { }
}
