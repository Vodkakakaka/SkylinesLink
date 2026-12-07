using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Collections;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using AreaItem = Game.Areas.AreaSearchItem;
using NetValidation = Game.Net.ValidationHelpers;
using static SkylinesLink.Mod.Native.NativeValidationScan;
using Preview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidation;
using Observed = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObserved;
using UnavailablePreview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationUnavailable;
using Issue = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItem;
using Source = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemSource;
using SourceCandidate = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemSourceCandidate;
using SourceExisting = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemSourceExisting;
using SourceReplacement = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemSourceReplacement;
using AgainstCandidate = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemAgainstCandidate;
using AgainstExisting = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemAgainstExisting;
using AgainstReplacement = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemAgainstReplacement;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeRoadEdgeValidation
    {
        private const int IssueLimit = 64;
        private const int SurfaceSampleBudget = 65536;
        private const TempFlags Unchecked = TempFlags.Delete | TempFlags.Select | TempFlags.Duplicate;

        internal static Preview Read(RoadGeometrySystem carrier, TerrainSystem terrain, IReadOnlyList<RoadEdgeCommands.Draft> drafts,
            Entity[] edges, Entity[] path, Dictionary<Entity, Entity>? originalNodes, Func<bool> isCurrent,
            BuildingRootValidation.AttachmentOwner owner = default, FixedUpgradeAreaPlacement? jointAreas = null)
        {
            var world = carrier.World;
            if (!isCurrent() || world.GetExistingSystemManaged<Game.Net.SearchSystem>() is not { } net ||
                world.GetExistingSystemManaged<Game.Objects.SearchSystem>() is not { } objects ||
                world.GetExistingSystemManaged<Game.Areas.SearchSystem>() is not { } areas ||
                world.GetExistingSystemManaged<WaterSystem>() is not { } water)
                return Unavailable("EDGE_VALIDATION_SOURCE_UNAVAILABLE");
            var entities = world.EntityManager;
            bool attached = owner.Direct != Entity.Null;
            bool joint = attached && originalNodes != null;
            if (jointAreas != null && !attached) return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
            if (attached && (!owner.Matches(entities) || !joint && !ReferenceEquals(edges, path)))
                return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
            using (var visibleTemps = entities.CreateEntityQuery(ComponentType.ReadOnly<Temp>()))
                if (!visibleTemps.IsEmptyIgnoreFilter) return Unavailable("EDGE_VALIDATION_SOURCE_BUSY");
            if (!PatchesQualified()) return Unavailable("EDGE_VALIDATION_PATCH_UNSUPPORTED");

            var netTree = net.GetNetSearchTree(true, out var netWriter);
            var objectTree = objects.GetStaticSearchTree(true, out var objectWriter);
            var areaTree = areas.GetSearchTree(true, out var areaWriter);
            var surface = water.GetSurfaceData(out var waterWriter);
            var height = terrain.GetHeightData(false);
            if (!netTree.IsCreated || !objectTree.IsCreated || !areaTree.IsCreated || !surface.isCreated || !surface.hasDepths ||
                !NativePlacementSurface.UsableGrid(surface.resolution, surface.scale, surface.offset, surface.depths.Length) ||
                !NativePlacementSurface.TerrainReady(height))
                return Unavailable("EDGE_VALIDATION_SOURCE_UNAVAILABLE");
            if (!netWriter.IsCompleted || !objectWriter.IsCompleted || !areaWriter.IsCompleted || !waterWriter.IsCompleted)
                return Unavailable("EDGE_VALIDATION_SOURCE_BUSY");
            netWriter.Complete(); objectWriter.Complete(); areaWriter.Complete(); waterWriter.Complete();

            var replaced = new HashSet<Entity>();
            HashSet<Entity>? splitSources = null;
            var bounds = new List<ValidationSystem.BoundsData>(edges.Length);
            var envelope = new Bounds3(new float3(float.MaxValue), new float3(float.MinValue));
            float sampleInterval = WaterUtils.GetSampleInterval(ref surface);
            if (!math.isfinite(sampleInterval) || sampleInterval <= 0f) return Unavailable("EDGE_VALIDATION_SOURCE_UNAVAILABLE");
            int samples = SurfaceSampleBudget;
            for (int i = 0; i < edges.Length; i++)
            {
                var entity = edges[i];
                var temp = entities.GetComponentData<Temp>(entity);
                var original = drafts[i].OriginalEdge;
                if (attached && (!AdmitAttachedEdge(entities, entity, temp, original, owner.Direct, joint) ||
                    entities.HasComponent<Game.Buildings.ServiceUpgrade>(entity) || !entities.HasBuffer<ConnectedNode>(entity)))
                    return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
                var selection = entities.GetComponentData<Composition>(entity);
                if (!AdmitAreas(entities, selection.m_Edge) || !AdmitAreas(entities, selection.m_StartNode) ||
                    !AdmitAreas(entities, selection.m_EndNode)) return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
                if (original != Entity.Null &&
                    (!entities.TryGetBuffer<ConnectedNode>(original, true, out var oldNodes) || !joint && oldNodes.Length != 0 ||
                        !replaced.Add(original) && drafts[i].SplitOriginal == Entity.Null))
                    return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
                if (drafts[i].Replacement.HasValue) (splitSources ??= new HashSet<Entity>()).Add(original);
                var shape = entities.GetComponentData<EdgeGeometry>(entity);
                var start = entities.GetComponentData<StartNodeGeometry>(entity).m_Geometry;
                var end = entities.GetComponentData<EndNodeGeometry>(entity).m_Geometry;
                var box = shape.m_Bounds | start.m_Bounds | end.m_Bounds;
                if (!NativePlacementSurface.ValidBounds(box)) return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
                if ((temp.m_Flags & Unchecked) == 0)
                {
                    if (MaySampleSurface(entities, drafts[i].Prefab, temp) &&
                        (!ReserveSamples(shape.m_Start, sampleInterval, ref samples) || !ReserveSamples(shape.m_End, sampleInterval, ref samples) ||
                         !ReserveSamples(start.m_Left, sampleInterval, ref samples) || !ReserveSamples(start.m_Right, sampleInterval, ref samples) ||
                         !ReserveSamples(end.m_Left, sampleInterval, ref samples) || !ReserveSamples(end.m_Right, sampleInterval, ref samples)))
                        return Unavailable("EDGE_VALIDATION_WORK_LIMIT");
                    bounds.Add(new ValidationSystem.BoundsData { m_Entity = entity, m_Bounds = box });
                    envelope |= box;
                }
            }
            if (!attached) foreach (var entity in path)
            {
                var temp = entities.GetComponentData<Temp>(entity);
                if (!RoadEdgeCommands.IsEssentialNewEdge(temp) || (temp.m_Flags & Unchecked) != 0)
                    return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
            }
            bool byZ = envelope.max.z - envelope.min.z > envelope.max.x - envelope.min.x;
            bounds.Sort((a, b) => (byZ ? a.m_Bounds.min.z : a.m_Bounds.min.x).CompareTo(byZ ? b.m_Bounds.min.z : b.m_Bounds.min.x));
            // ValidateEdge infers the sweep axis from the first and last row.
            // Attached siblings share the same non-upgrade building, so its
            // native owner rule treats them as one object before pair testing.
            if ((!attached || joint) && !ConsistentSweep(bounds, byZ)) return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");

            HashSet<Entity>? hiddenObjects = null;
            if (!attached && originalNodes != null && replaced.Count != 0 &&
                (splitSources == null || replaced.Count == 1 && originalNodes.Count == 2 && RoadEdgeCommands.IsSinglePrefabSplit(drafts)))
            {
                // Stock preview hides secondary objects of the exact roads and nodes being regenerated.
                // Mirror that visibility in the private search index without changing the live objects.
                hiddenObjects = new HashSet<Entity>();
                foreach (var original in replaced)
                    if (!RoadGeometrySystem.ReadOwnedSecondaryObjects(entities, original, hiddenObjects))
                        return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
                foreach (var original in originalNodes.Keys)
                    if (!RoadGeometrySystem.ReadOwnedSecondaryObjects(entities, original, hiddenObjects))
                        return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
            }
            using var ownedNetwork = replaced.Count == 0 ? (NativeQuadTree<Entity, QuadTreeBoundsXZ>?)null
                : new NativeQuadTree<Entity, QuadTreeBoundsXZ>(4f, Allocator.Temp);
            using var ownedObjects = hiddenObjects is not { Count: > 0 } ? (NativeQuadTree<Entity, QuadTreeBoundsXZ>?)null
                : new NativeQuadTree<Entity, QuadTreeBoundsXZ>(4f, Allocator.Temp);
            using var ownedAreas = jointAreas == null ? (NativeQuadTree<AreaItem, QuadTreeBoundsXZ>?)null
                : new NativeQuadTree<AreaItem, QuadTreeBoundsXZ>(4f, Allocator.Temp);
            var subset = ownedNetwork.GetValueOrDefault();
            var objectSubset = ownedObjects.GetValueOrDefault();
            var areaSubset = ownedAreas.GetValueOrDefault();
            try
            {
                Scan(netTree, envelope, (entity, indexed) => {
                    if (replaced.Contains(entity)) return;
                    RequireOwnerPath(entities, entity);
                    if (subset.IsCreated && !subset.TryAdd(entity, indexed)) throw new Unsupported();
                });
                Scan(objectTree, envelope, (entity, indexed) => {
                    if (hiddenObjects?.Contains(entity) == true) return;
                    RequireOwnerPath(entities, entity);
                    if (objectSubset.IsCreated && !objectSubset.TryAdd(entity, indexed)) throw new Unsupported();
                });
                Scan(areaTree, envelope, (item, indexed) => {
                    RequireOwnerPath(entities, item.m_Area);
                    if (areaSubset.IsCreated && !areaSubset.TryAdd(item, indexed)) throw new Unsupported();
                });
                if (jointAreas?.AddToValidationIndex(areaSubset) == false) return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
            }
            catch (TooMuchWork) { return Unavailable("EDGE_VALIDATION_WORK_LIMIT"); }
            catch (Unsupported) { return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED"); }
            if (!isCurrent()) return Unavailable("EDGE_VALIDATION_SOURCE_UNAVAILABLE");

            // Standalone candidates may need an empty native buffer. Attached
            // candidates keep the actual rationalized middle references.
            if (!attached) foreach (var entity in edges)
                if (!entities.HasBuffer<ConnectedNode>(entity)) entities.AddBuffer<ConnectedNode>(entity);
            if (originalNodes != null) foreach (var entry in originalNodes)
            {
                // The geometry jobs are finished. Restore only the exact live
                // identity of this still-private candidate for collision lookup.
                if (!NativeEntityRead.Published(entities, entry.Key) || !entities.HasComponent<Node>(entry.Key) ||
                    !entities.HasComponent<RoadEdgeNode>(entry.Value) || !entities.HasComponent<Disabled>(entry.Value) ||
                    !entities.TryGetComponent<Temp>(entry.Value, out var temp) || !RestoreNodeIdentity(ref temp, entry.Key))
                    return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
                entities.SetComponentData(entry.Value, temp);
            }

            using var batch = new NativeList<ValidationSystem.BoundsData>(bounds.Count, Allocator.Temp);
            foreach (var row in bounds) batch.Add(row);
            using var errors = new NativeQueue<ErrorData>(Allocator.Temp);
            using var tempNodes = new NativeList<ConnectedNode>(Allocator.Temp);
            var data = carrier.ReadValidationLookups();
            var issues = new List<Issue>();
            foreach (var row in bounds)
            {
                var entity = row.m_Entity;
                if (!entities.TryGetComponent<Fixed>(entity, out var fixedElement)) fixedElement.m_Index = -1;
                entities.TryGetComponent<Owner>(entity, out var actualOwner);
                NetValidation.ValidateEdge(entity, entities.GetComponentData<Temp>(entity), actualOwner, fixedElement,
                    entities.GetComponentData<Edge>(entity), entities.GetComponentData<EdgeGeometry>(entity),
                    entities.GetComponentData<StartNodeGeometry>(entity), entities.GetComponentData<EndNodeGeometry>(entity),
                    entities.GetComponentData<Composition>(entity), entities.GetComponentData<PrefabRef>(entity), false,
                    data, batch, objectSubset.IsCreated ? objectSubset : objectTree, subset.IsCreated ? subset : netTree,
                    areaSubset.IsCreated ? areaSubset : areaTree, surface, height, errors.AsParallelWriter(), tempNodes);
                if (errors.Count > IssueLimit - issues.Count) return Unavailable("EDGE_VALIDATION_WORK_LIMIT");
                while (errors.TryDequeue(out var error))
                {
                    if (ReadIssue(entities, drafts, edges, path, splitSources, error, entity, owner, jointAreas) is not { } issue)
                        return Unavailable("EDGE_VALIDATION_OUTPUT_UNCONFIRMED");
                    issues.Add(issue);
                }
            }
            if (jointAreas != null && issues.Count == 0)
            {
                using var proposed = new NativeQuadTree<Entity, QuadTreeBoundsXZ>(4f, Allocator.Temp);
                foreach (var row in bounds)
                    if (!proposed.TryAdd(row.m_Entity, new QuadTreeBoundsXZ(row.m_Bounds)))
                        return Unavailable("EDGE_VALIDATION_INPUT_UNSUPPORTED");
                if (jointAreas.ValidateAgainstRoads(data, proposed, surface, height) is { } collision)
                {
                    var area = collision.m_TempEntity;
                    var edge = collision.m_PermanentEntity;
                    if (!jointAreas.OwnsRoot(area) || Array.IndexOf(edges, edge) < 0)
                        return Unavailable("EDGE_VALIDATION_OUTPUT_UNCONFIRMED");
                    collision.m_TempEntity = edge;
                    collision.m_PermanentEntity = area;
                    if (ReadIssue(entities, drafts, edges, path, splitSources, collision, edge, owner, jointAreas) is not { } issue)
                        return Unavailable("EDGE_VALIDATION_OUTPUT_UNCONFIRMED");
                    issues.Add(issue);
                }
            }
            return isCurrent() ? new Observed { Kind = "observed", Issues = issues } : Unavailable("EDGE_VALIDATION_SOURCE_UNAVAILABLE");
        }

        private static bool RestoreNodeIdentity(ref Temp isolated, Entity original)
        {
            if (isolated.m_Original != Entity.Null ||
                (isolated.m_Flags & (TempFlags.Cancel | TempFlags.Delete | TempFlags.Replace | TempFlags.Create)) != 0) return false;
            isolated.m_Original = original;
            return true;
        }

        internal static bool AdmitAttachedTemp(Temp temp) => RoadEdgeCommands.IsFreshAttachedTemp(temp) &&
            (temp.m_Flags & (Unchecked | TempFlags.Hidden)) == 0;

        private static bool AdmitAttachedEdge(EntityManager entities, Entity edge, Temp temp, Entity original, Entity owner, bool joint)
        {
            if (original == Entity.Null)
                return AdmitAttachedTemp(temp) && entities.TryGetComponent<Owner>(edge, out var actual) && actual.m_Owner == owner;
            return joint && temp.m_Original == original && (temp.m_Flags & (Unchecked | TempFlags.Hidden)) == 0 &&
                !entities.HasComponent<Owner>(edge) && entities.TryGetComponent<Curve>(edge, out var candidate) &&
                entities.TryGetComponent<Curve>(original, out var current) && RoadEdgeCommands.MatchesExistingRoad(temp, candidate, current);
        }

        internal static bool ConsistentSweep(List<ValidationSystem.BoundsData> sorted, bool byZ)
        {
            if (sorted.Count < 2) return true;
            var nativeExtent = sorted[sorted.Count - 1].m_Bounds.max - sorted[0].m_Bounds.min;
            return (nativeExtent.z > nativeExtent.x) == byZ;
        }

        private static bool MaySampleSurface(EntityManager entities, Entity prefab, Temp temp)
        {
            const PlacementFlags surface = PlacementFlags.Floating | PlacementFlags.OnGround | PlacementFlags.DisallowOnWater | PlacementFlags.RequireGroundContact;
            return (temp.m_Flags & (TempFlags.Create | TempFlags.Modify)) != 0 &&
                entities.TryGetComponent<PlaceableNetData>(prefab, out var placement) && (placement.m_PlacementFlags & surface) != 0 &&
                ((temp.m_Flags & TempFlags.Essential) != 0 || entities.TryGetComponent<NetGeometryData>(prefab, out var profile) &&
                    (profile.m_Flags & GeometryFlags.FlattenTerrain) != 0);
        }

        internal static bool ReserveSamples(Segment segment, float interval, ref int remaining)
        {
            // A Bezier's difference is itself a Bezier. The largest control
            // point separation bounds the cross-section sampled by the game.
            var left = segment.m_Left;
            var right = segment.m_Right;
            double width = math.max(math.max(math.distance(left.a, right.a), math.distance(left.b, right.b)),
                math.max(math.distance(left.c, right.c), math.distance(left.d, right.d)));
            float length = segment.middleLength;
            if (!math.isfinite(length) || length < 0f || !math.isfinite(width) || !math.isfinite(interval) || interval <= 0f) return false;
            double cost = Math.Ceiling(length / interval) * (Math.Ceiling(width / interval) + 1);
            if (cost > remaining) return false;
            remaining -= (int)cost;
            return true;
        }

        private static bool AdmitAreas(EntityManager entities, Entity composition) =>
            entities.TryGetBuffer<NetCompositionArea>(composition, true, out var rows) && rows.Length <= 256;

        internal static Issue? ReadIssue(EntityManager entities, IReadOnlyList<RoadEdgeCommands.Draft> drafts,
            Entity[] edges, Entity[] path, HashSet<Entity>? splitSources, ErrorData error, Entity checkedEdge,
            BuildingRootValidation.AttachmentOwner owner, FixedUpgradeAreaPlacement? jointAreas = null)
        {
            var pos = error.m_Position;
            if (error.m_TempEntity != checkedEdge || !KnownType(error.m_ErrorType) || Severity(error.m_ErrorSeverity) is not { } severity ||
                !math.all(math.isfinite(pos)) || !math.all(math.abs(pos) <= 2000000f)) return null;
            if (Identify(checkedEdge, stagedOnly: true) is not { } source) return null;
            var issue = new Issue {
                Source = IssueSource(source), Code = error.m_ErrorType.ToString(), Severity = severity,
                Position = new() { pos.x, pos.y, pos.z },
            };
            var target = BuildingRootValidation.PublicReference(error.m_PermanentEntity, owner.ShadowParent, owner.Parent);
            if (jointAreas?.OwnsRoot(target) == true)
            {
                issue.Code = "OverlapProposedArea";
                return issue;
            }
            if (target == Entity.Null) return issue;
            if (Identify(target, stagedOnly: false) is not { } against || against == source) return null;
            issue.Against = against switch {
                (_, var original, int piece) => new AgainstReplacement { Kind = "replacement", Piece = piece,
                    Original = new() { Index = original.Index, Version = original.Version } },
                (int part, _, _) => new AgainstCandidate { Kind = "candidate", Part = part },
                (_, var original, _) => new AgainstExisting { Kind = "existing", Index = original.Index, Version = original.Version },
            };
            return issue;

            (int? Part, Entity Original, int? Piece)? Identify(Entity entity, bool stagedOnly)
            {
                int candidate = Array.IndexOf(path, entity);
                if (candidate >= 0) return (candidate, Entity.Null, null);
                int edge = Array.IndexOf(edges, entity);
                if (edge >= 0 && drafts[edge].Replacement is { } replacement)
                    return (null, replacement.Original, replacement.Part);
                if (edge < 0 && stagedOnly) return null;
                var original = edge >= 0 ? drafts[edge].OriginalEdge : entity;
                return original.Index <= 0 || original.Version < 0 || splitSources?.Contains(original) == true ||
                    !NativeEntityRead.Published(entities, original) ? null : (null, original, null);
            }
        }

        private static Source IssueSource((int? Part, Entity Original, int? Piece) edge) => edge switch {
            (_, var original, int piece) => new SourceReplacement { Kind = "replacement", Piece = piece,
                Original = new() { Index = original.Index, Version = original.Version } },
            (int part, _, _) => new SourceCandidate { Kind = "candidate", Part = part },
            (_, var original, _) => new SourceExisting { Kind = "existing", Index = original.Index, Version = original.Version },
        };

        internal static bool PatchesQualified()
        {
            const BindingFlags declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var native = typeof(NetValidation);
            var methods = PatchSites(native,
                typeof(NetUtils).GetMethod(nameof(NetUtils.GetCollisionMask), new[] { typeof(NetCompositionData), typeof(bool) }),
                typeof(WaterUtils).GetMethod(nameof(WaterUtils.GetSampleInterval), new[] { typeof(WaterSurfaceData<SurfaceWater>).MakeByRefType() }),
                typeof(Game.Objects.ValidationHelpers).GetMethod(nameof(Game.Objects.ValidationHelpers.ValidateWorldBounds), declared));
            return methods != null && DefinitionProducerPatchProbe.ObserveMethods(methods, native.GetMethod(nameof(NetValidation.ValidateEdge)) != null,
                "ROAD_EDGE_VALIDATION", allowMissingHarmony: true).Qualified;
        }

        internal static UnavailablePreview Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
