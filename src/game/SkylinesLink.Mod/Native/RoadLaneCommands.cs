using System;
using System.Collections.Generic;
using System.Reflection;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Game.Rendering;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using CarLane = Game.Net.CarLane;
using Lane = Game.Net.Lane;
using TrackLane = Game.Net.TrackLane;
using Preview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreview;
using Observed = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewObserved;
using Part = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewObservedPartsItem;
using Replacement = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewObservedPartsItemReplacement;
using LaneRow = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewObservedPartsItemLanesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class RoadLaneCommands
    {
        private static readonly Type? TypeSetView = typeof(EntityCommandBuffer)
            .GetNestedType("EntityMultipleComponentsCommandView", BindingFlags.NonPublic);
        private static readonly Type? EnabledView = typeof(EntityCommandBuffer)
            .GetNestedType("EntityComponentEnabledCommandView", BindingFlags.NonPublic);

        internal static Preview Read(EntityCommandBuffer buffer, EntityManager entities, IReadOnlyList<Target> targets,
            Dictionary<Entity, NetLaneArchetypeData> prefabTypes, int bodyLanes, List<Draft>? preparation,
            BuildingAnchors? anchors, RoadLaneConnections? connections, out int retainedOriginalLanes, bool includeBody = true,
            List<RebuiltLane>? rebuilt = null)
        {
            retainedOriginalLanes = 0;
            if (TypeSetView == null || EnabledView == null) return NativeRoadLanePreview.Unavailable("LANE_PATCH_UNSUPPORTED");
            var abi = NativeDefinitionCommands.Abi.ForRoadDefinitions();
            var proxy = abi.Constructor.Invoke(new object[] { buffer });
            var commands = (Array)abi.Commands.GetValue(proxy)!;
            int laneLimit = bodyLanes + (connections?.Maximum ?? 0);
            if (commands.Length > laneLimit * 20) return Unconfirmed();

            var drafts = new Dictionary<int, Draft>();
            int? version = null;
            foreach (object command in commands)
            {
                var view = command.GetType();
                string? kind = Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!);
                if (abi.Int(command, "BatchCount") != 1) return Unconfirmed();
                if (view == abi.Create && kind == "CreateEntity")
                {
                    int index = abi.Int(command, "EntityIdentityIndex");
                    var archetype = (EntityArchetype)abi.Value(command, "EntityArchetype", typeof(EntityArchetype));
                    if (index >= 0 || !archetype.Valid || drafts.Count == laneLimit ||
                        drafts.ContainsKey(index)) return Unconfirmed();
                    drafts.Add(index, new Draft(archetype, preparation != null));
                    continue;
                }
                if (view != TypeSetView && view != abi.Component && view != EnabledView) return Unconfirmed();
                var target = (Entity)abi.Value(command, "Entity", typeof(Entity));
                if (target.Index >= 0 || !drafts.TryGetValue(target.Index, out var draft) ||
                    version.HasValue && target.Version != version.Value) return Unconfirmed();
                version = target.Version;
                if (view == TypeSetView && kind == "AddMultipleComponents" && !draft.HasOwnerTemp)
                {
                    var types = (ComponentTypeSet)abi.Value(command, "TypeSet", typeof(ComponentTypeSet));
                    if (types.Length != 2) return Unconfirmed();
                    var first = types.GetTypeIndex(0);
                    var second = types.GetTypeIndex(1);
                    var ownerType = TypeManager.GetTypeIndex<Owner>();
                    var tempType = TypeManager.GetTypeIndex<Temp>();
                    if (!(first == ownerType && second == tempType || first == tempType && second == ownerType)) return Unconfirmed();
                    draft.HasOwnerTemp = true;
                    continue;
                }
                if (view == EnabledView && kind == "SetComponentEnabled" &&
                    (TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex)) == TypeManager.GetTypeIndex<CustomMeshColor>() &&
                    (byte)abi.Value(command, "IsEnabled", typeof(byte)) == 0)
                {
                    draft.DisableCustomColor = true;
                    continue;
                }
                if (view != abi.Component || kind != "SetComponent" ||
                    (bool)abi.Value(command, "ValueRequiresEntityFixup", typeof(bool))) return Unconfirmed();
                var type = (TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex));
                if (!draft.Read(type, abi.Value(command, "ComponentValue", typeof(object)))) return Unconfirmed();
            }

            if (drafts.Count < bodyLanes) return Unconfirmed();
            var parts = new List<Part>(includeBody ? targets.Count : 0);
            var checkedBodies = includeBody ? null : new int[targets.Count];
            if (includeBody) for (int i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                var part = new Part { Lanes = new(target.Count) };
                if (target.Replacement is { } piece)
                    part.Replacement = new Optional<Replacement>(new Replacement {
                        Original = new() { Index = piece.Original.Index, Version = piece.Original.Version }, Piece = piece.Part,
                    });
                parts.Add(part);
            }
            foreach (var draft in drafts.Values)
            {
                int index = FindTarget(targets, draft.Owner);
                if (index < 0 || !draft.HasOwnerTemp ||
                    draft.Temp is not { } temp || !targets[index].AcceptLaneTemp(temp) ||
                    draft.Lane is not { } lane || draft.Curve is not { } curve ||
                    !(draft.Node ? RoadLaneConnections.ValidLength(curve) : curve.m_Length > 0 && curve.m_Length <= 6_000_000) ||
                    !ValidPoint(curve.m_Bezier.a) || !ValidPoint(curve.m_Bezier.b) || !ValidPoint(curve.m_Bezier.c) || !ValidPoint(curve.m_Bezier.d))
                    return Unconfirmed();

                draft.SplitPiece = targets[index].Replacement.HasValue;
                draft.RefreshesExistingOwner = targets[index].OriginalLanes != null;
                if (preparation != null && draft.Parking is { } parking &&
                    !parking.m_AdditionalStartNode.Equals(default(PathNode)) &&
                    !MatchesEnd(parking.m_AdditionalStartNode, draft.Owner, draft.Prefab, anchors)) return Unconfirmed();
                if (draft.Node)
                {
                    if (draft.Edge.HasValue || connections?.TryAdd(entities, index, draft, lane, curve, ReadUses(draft)) != true) return Unconfirmed();
                    continue;
                }
                if (BodyCount(index) == targets[index].Count || !MatchesEdgeLanePath(lane, draft.Owner, draft.Prefab, anchors) ||
                    draft.Edge is not { } edge || !ValidSpan(edge.m_EdgeDelta) || !prefabTypes.TryGetValue(draft.Prefab, out var prefab) ||
                    !draft.Archetype.Equals(draft.Slave ? prefab.m_EdgeSlaveArchetype : draft.Master ? prefab.m_EdgeMasterArchetype : prefab.m_EdgeLaneArchetype))
                    return Unconfirmed();
                if (checkedBodies != null)
                {
                    checkedBodies[index]++;
                    continue;
                }
                var data = entities.GetComponentData<NetLaneData>(draft.Prefab);
                parts[index].Lanes.Add(new LaneRow {
                    Curve = new() { Point(curve.m_Bezier.a), Point(curve.m_Bezier.b), Point(curve.m_Bezier.c), Point(curve.m_Bezier.d) },
                    Length = curve.m_Length, EdgeSpan = new() { edge.m_EdgeDelta.x, edge.m_EdgeDelta.y },
                    Uses = ReadUses(draft), Master = draft.Master, Virtual = (data.m_Flags & LaneFlags.Virtual) != 0,
                    TwoWay = draft.Car.HasValue || draft.Track.HasValue
                        ? (draft.Car.GetValueOrDefault().m_Flags & CarLaneFlags.Twoway) != 0 ||
                            (draft.Track.GetValueOrDefault().m_Flags & TrackLaneFlags.Twoway) != 0 : null,
                    PublicOnly = draft.Car is { } car ? (car.m_Flags & CarLaneFlags.PublicOnly) != 0 : null,
                });
            }
            for (int i = 0; i < targets.Count; i++)
            {
                if (BodyCount(i) != targets[i].Count || targets[i].OriginalLanes is { Count: > 0 }) return Unconfirmed();
                retainedOriginalLanes += targets[i].OriginalLaneCount;
            }
            // ApplyNet discards the staging lanes of an in-place road. Its
            // destination is updated first, then the normal lane system rebuilds it.
            if (preparation != null)
                foreach (var draft in drafts.Values)
                    if (draft.RefreshesExistingOwner) rebuilt?.Add(new RebuiltLane(draft));
                    else preparation.Add(draft);
            return new Observed { Kind = "observed", Parts = parts };

            int BodyCount(int index) => checkedBodies != null ? checkedBodies[index] : parts[index].Lanes.Count;
        }

        private static List<string> ReadUses(Draft draft)
        {
            var uses = new List<string>(5);
            if (draft.Car.HasValue) uses.Add("road");
            if (draft.Track.HasValue) uses.Add("track");
            if (draft.Pedestrian) uses.Add("pedestrian");
            if (draft.Parking.HasValue) uses.Add("parking");
            if (draft.Utility) uses.Add("utility");
            return uses;
        }

        internal static bool MatchesEdgeLanePath(Lane lane, Entity edge, Entity prefab, BuildingAnchors? anchors) =>
            lane.m_MiddleNode.GetOwnerIndex() == edge.Index && MatchesEnd(lane.m_StartNode, edge, prefab, anchors) &&
            MatchesEnd(lane.m_EndNode, edge, prefab, anchors);

        private static bool MatchesEnd(PathNode node, Entity edge, Entity prefab, BuildingAnchors? anchors) =>
            node.GetOwnerIndex() == edge.Index || anchors?.Contains(node, prefab) == true;

        internal sealed class BuildingAnchors
        {
            private readonly Entity building;
            private readonly HashSet<(Entity Prefab, ushort Index)> paths;

            internal BuildingAnchors(Entity building, HashSet<(Entity Prefab, ushort Index)> paths)
            { this.building = building; this.paths = paths; }

            internal bool Contains(PathNode node, Entity prefab)
            {
                ushort index = node.GetLaneIndex();
                return node.Equals(new PathNode(building, index)) && paths.Contains((prefab, index));
            }
        }

        internal static int FindTarget(IReadOnlyList<Target> targets, Entity entity)
        {
            for (int i = 0; i < targets.Count; i++)
                if (targets[i].Edge == entity) return i;
            return -1;
        }

        // The stock lane job does not copy Essential from the owning edge.
        internal static bool MatchesLaneTemp(Temp temp, bool split) => temp.m_Original == Entity.Null &&
            (split ? temp.m_Flags == 0 :
                (temp.m_Flags & (TempFlags.Create | TempFlags.Cancel | TempFlags.Delete)) == TempFlags.Create);

        internal static bool MatchesExistingLaneTemp(Temp temp, TempFlags edgeFlags) =>
            temp.m_Flags == (edgeFlags & TempFlags.Modify) && temp.m_Cost == 0 && temp.m_Value == 0;

        internal readonly struct RebuiltLane
        {
            internal readonly Entity Owner, Original, Prefab;
            internal readonly Lane Path;
            internal readonly byte Kind;

            internal RebuiltLane(Draft draft)
            {
                Owner = draft.Owner; Original = draft.Temp!.Value.m_Original; Prefab = draft.Prefab;
                Path = draft.Lane!.Value; Kind = LaneKind(draft.Node, draft.Master, draft.Slave);
            }

            internal static byte LaneKind(bool node, bool master, bool slave) =>
                (byte)((node ? 1 : 0) | (master ? 2 : 0) | (slave ? 4 : 0));
        }

        internal readonly struct Target
        {
            internal readonly Entity Edge;
            internal readonly PseudoRandomSeed Seed;
            internal readonly BuildOrder? Order;
            internal readonly int Count;
            internal readonly RoadEdgeCommands.SplitPiece? Replacement;
            internal readonly HashSet<Entity>? OriginalLanes;
            internal readonly int OriginalLaneCount;
            private readonly TempFlags edgeFlags;

            internal Target(Entity edge, PseudoRandomSeed seed, int count, RoadEdgeCommands.SplitPiece? replacement,
                HashSet<Entity>? originalLanes = null, TempFlags flags = default, BuildOrder? order = null)
            {
                Edge = edge; Seed = seed; Count = count; Replacement = replacement;
                OriginalLanes = originalLanes; OriginalLaneCount = originalLanes?.Count ?? 0; edgeFlags = flags; Order = order;
            }

            internal bool AcceptLaneTemp(Temp temp) => OriginalLanes == null ? MatchesLaneTemp(temp, Replacement.HasValue) :
                MatchesExistingLaneTemp(temp, edgeFlags) && (temp.m_Original == Entity.Null || OriginalLanes.Remove(temp.m_Original));
        }

        private static bool ValidSpan(float2 span) => math.all(span >= 0f) && math.all(span <= 1f) && span.x != span.y;
        private static bool ValidPoint(float3 point) => math.all(math.abs(point) <= 2_000_000f);
        private static List<double> Point(float3 point) => new(3) { point.x, point.y, point.z };
        private static Preview Unconfirmed() => NativeRoadLanePreview.Unavailable("LANE_OUTPUT_UNCONFIRMED");

        internal static EntityArchetype? PrepareArchetype(EntityManager entities, EntityArchetype archetype)
        {
            using var original = archetype.GetComponentTypes(Allocator.Temp);
            var types = new ComponentType[original.Length + 4];
            var owner = ComponentType.ReadWrite<Owner>();
            var temp = ComponentType.ReadWrite<Temp>();
            var disabled = ComponentType.ReadWrite<Disabled>();
            var prepared = ComponentType.ReadWrite<RoadPreparedLane>();
            for (int i = 0; i < original.Length; i++)
            {
                var type = original[i];
                var index = type.TypeIndex;
                if (index.IsManagedType || index.IsCleanupComponent || index.IsCleanupBufferComponent ||
                    index.IsCleanupSharedComponent || type == owner || type == temp || type == disabled || type == prepared ||
                    index == TypeManager.GetTypeIndex<LinkedEntityGroup>() || index == TypeManager.GetTypeIndex<Deleted>() ||
                    index == TypeManager.GetTypeIndex<Applied>()) return null;
                types[i] = type;
            }
            types[original.Length] = owner;
            types[original.Length + 1] = temp;
            types[original.Length + 2] = disabled;
            types[original.Length + 3] = prepared;
            return NativeEntityArchetypes.Create(entities, types);
        }

        internal sealed class Draft
        {
            internal readonly EntityArchetype Archetype;
            private readonly HashSet<TypeIndex> components = new();
            private readonly List<(TypeIndex Type, object Value)>? assignments;
            internal Entity Prefab, Owner;
            internal Lane? Lane;
            internal EdgeLane? Edge;
            internal Curve? Curve;
            internal Temp? Temp;
            internal CarLane? Car;
            internal TrackLane? Track;
            internal Game.Net.ParkingLane? Parking;
            internal bool HasOwnerTemp, Node, Master, Slave, Pedestrian, Utility, DisableCustomColor, SplitPiece;
            internal bool RefreshesExistingOwner;

            internal Draft(EntityArchetype archetype, bool prepare)
            {
                Archetype = archetype;
                if (prepare) assignments = new();
            }

            internal bool Read(TypeIndex type, object? value)
            {
                if (!components.Add(type)) return false;
                switch (value)
                {
                    case PrefabRef reference: Prefab = reference.m_Prefab; break;
                    case Owner owner: Owner = owner.m_Owner; break;
                    case Lane lane: Lane = lane; break;
                    case EdgeLane edge: Edge = edge; break;
                    case NodeLane _: Node = true; break;
                    case Curve curve: Curve = curve; break;
                    case Temp temp: Temp = temp; break;
                    case CarLane car: Car = car; break;
                    case TrackLane track: Track = track; break;
                    case MasterLane _: Master = true; break;
                    case SlaveLane _: Slave = true; break;
                    case Game.Net.PedestrianLane _: Pedestrian = true; break;
                    case Game.Net.ParkingLane parking: Parking = parking; break;
                    case Game.Net.UtilityLane _: Utility = true; break;
                    case PseudoRandomSeed _:
                    case NetCustomColorVariation _:
                    case HangingLane _: break;
                    default: return false;
                }
                if (assignments != null)
                {
                    ref readonly var info = ref TypeManager.GetTypeInfo(type);
                    if (value.GetType() != TypeManager.GetType(type) || info.Category != TypeManager.TypeCategory.ComponentData ||
                        type.IsManagedType || type.IsCleanupComponent || info.HasBlobAssetRefs || info.WeakAssetRefOffsetCount != 0 ||
                        info.HasUnityObjectRefs || info.EntityOffsetCount != 0 && !(value is PrefabRef || value is Owner ||
                            value is Temp || value is CarLane carLane && carLane.m_AccessRestriction == Entity.Null ||
                            value is TrackLane trackLane && trackLane.m_AccessRestriction == Entity.Null ||
                            value is Game.Net.PedestrianLane pedestrian && pedestrian.m_AccessRestriction == Entity.Null ||
                            value is Game.Net.ParkingLane parkingLane && parkingLane.m_AccessRestriction == Entity.Null))
                        return false;
                    assignments.Add((type, value));
                }
                return true;
            }

            internal bool Initialize(EntityManager entities, Entity lane)
            {
                if (assignments == null) return false;
                foreach (var assignment in assignments)
                {
                    var type = ComponentType.ReadOnly(TypeManager.GetType(assignment.Type));
                    if (!entities.HasComponent(lane, type)) return false;
                    NativeComponentValues.Write(entities, lane, assignment.Type, assignment.Value);
                }
                if (DisableCustomColor) entities.SetComponentEnabled<CustomMeshColor>(lane, false);
                return entities.GetComponentData<Owner>(lane).m_Owner == Owner &&
                    entities.GetComponentData<PrefabRef>(lane).m_Prefab == Prefab &&
                    entities.GetComponentData<Temp>(lane).Equals(Temp!.Value) &&
                    entities.GetComponentData<Game.Net.Lane>(lane).Equals(Lane!.Value) &&
                    entities.GetComponentData<Game.Net.Curve>(lane).Equals(Curve!.Value);
            }
        }
    }

    internal struct RoadPreparedLane : IComponentData { }
}
