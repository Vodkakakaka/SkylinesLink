using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using NodePoint = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedPointsItem;
using Nodes = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObserved;
using RelatedNode = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedRelatedItem;
using NetNode = Game.Net.Node;
using Segment = SkylinesLink.Mod.Native.NativeDefinitionCommands.SplitRoadSegment;

namespace SkylinesLink.Mod.Native
{
    internal static class RoadNodeCommands
    {
        internal static CoursePos[]? PathPoints(Segment[] segments)
        {
            // Stock NodeKey uses exact 3D position for fresh nodes and original
            // identity for attachments. Two cuts of the same original are separate work.
            var points = new CoursePos[segments.Length + 1];
            points[0] = segments[0].Course.m_StartPosition;
            var positions = new HashSet<float3>();
            var originals = new HashSet<Entity>();
            if (!Add(points[0])) return null;
            for (int i = 0; i < segments.Length; i++)
            {
                var course = segments[i].Course;
                if (!points[i].m_Position.Equals(course.m_StartPosition.m_Position) ||
                    points[i].m_Entity != course.m_StartPosition.m_Entity ||
                    points[i].m_SplitPosition != course.m_StartPosition.m_SplitPosition || !Add(course.m_EndPosition) ||
                    math.distancesq(segments[i].Curve.a, course.m_StartPosition.m_Position) > 0.0025f ||
                    math.distancesq(segments[i].Curve.d, course.m_EndPosition.m_Position) > 0.0025f) return null;
                points[i + 1] = course.m_EndPosition;
            }
            return points;

            bool Add(CoursePos point) => math.all(math.isfinite(point.m_Position)) &&
                (point.m_Entity == Entity.Null ? positions.Add(point.m_Position) : originals.Add(point.m_Entity));
        }

        internal static Nodes Read(EntityCommandBuffer buffer, EntityManager entities, Entity roadPrefab,
            CoursePos[] points, Dictionary<Entity, float3> expectedOriginals, List<Draft>? edgeInputs, bool prepare = false)
        {
            var touched = new HashSet<Entity>();
            int maxNodes = points.Length + expectedOriginals.Count;
            var drafts = Decode(buffer, maxNodes, points.Length * 4, maxNodes * 18 + expectedOriginals.Count * 3,
                original => expectedOriginals.ContainsKey(original) || MidEdgePoint(points, original).HasValue,
                touched, prepare, edgeInputs != null);
            var nodes = new List<(Temp Temp, float3 Position)>(drafts.Count);
            foreach (var draft in drafts.Values)
            {
                if (draft.Node is not { } node || draft.Temp is not { } temp || (temp.m_Flags & TempFlags.Delete) != 0 ||
                    temp.m_Original == Entity.Null && (draft.Prefab != roadPrefab || (temp.m_Flags & TempFlags.Create) == 0) ||
                    !NativeNodeArchetype(entities, draft)) throw Failure();
                nodes.Add((temp, node.m_Position));
            }
            var result = RequirePath(points, expectedOriginals, nodes, touched);
            edgeInputs?.AddRange(drafts.Values);
            return result;
        }

        internal static IReadOnlyCollection<Draft> ReadAttached(EntityCommandBuffer buffer, EntityManager entities, AttachedRoadNodePlan plan,
            bool prepare, bool observeExisting)
        {
            int maxNodes = plan.Prefabs.Count + (observeExisting ? 64 : 0);
            var touched = observeExisting ? new HashSet<Entity>() : null;
            Func<Entity, bool>? admit = observeExisting ? node => IsPublishedRoadNode(entities, node) : null;
            var drafts = Decode(buffer, maxNodes, plan.Prefabs.Count * 6, maxNodes * 22, admit, touched, prepare, true, plan.Owner);
            if (touched is not { Count: > 0 })
            {
                RequireAttached(plan, drafts.Values);
                foreach (var draft in drafts.Values) if (!NativeNodeArchetype(entities, draft)) throw Failure();
                return drafts.Values;
            }
            var fresh = new List<Draft>(plan.Prefabs.Count);
            HashSet<Entity>? existing = null;
            foreach (var draft in drafts.Values)
            {
                if (!NativeNodeArchetype(entities, draft)) throw Failure();
                if (draft.Temp is not { } temp) throw Failure();
                if (temp.m_Original == Entity.Null) { fresh.Add(draft); continue; }
                if (touched?.Contains(temp.m_Original) != true || !(existing ??= new()).Add(temp.m_Original) ||
                    !entities.TryGetComponent<NetNode>(temp.m_Original, out var live) ||
                    !entities.TryGetComponent<PrefabRef>(temp.m_Original, out var asset)) throw Failure();
                entities.TryGetComponent<Elevation>(temp.m_Original, out var elevation);
                entities.TryGetComponent<Upgraded>(temp.m_Original, out var upgrade);
                if (draft.DefinitionOwner.HasValue || temp.m_Cost != 0 || temp.m_Value != 0 ||
                    !MatchesZoningNode(draft, live, asset.m_Prefab, elevation, upgrade)) throw Failure();
            }
            if (touched.Count != (existing?.Count ?? 0)) throw Failure();
            RequireAttached(plan, fresh);
            return drafts.Values;
        }

        private static bool IsPublishedRoadNode(EntityManager entities, Entity node) =>
            NativeEntityRead.Published(entities, node) && !entities.HasComponent<Disabled>(node) &&
            !entities.HasComponent<Hidden>(node) && !entities.HasComponent<Owner>(node) && entities.HasComponent<NetNode>(node);

        internal static IReadOnlyCollection<Draft> ReadZoning(EntityCommandBuffer buffer, EntityManager entities, Edge source)
        {
            var touched = new HashSet<Entity>();
            var drafts = Decode(buffer, 2, 8, 42, node => node == source.m_Start || node == source.m_End, touched, false, true);
            if (drafts.Count != 2 || !touched.Contains(source.m_Start) || !touched.Contains(source.m_End)) throw Failure();
            var seen = new HashSet<Entity>();
            foreach (var draft in drafts.Values)
            {
                if (draft.Temp is not { } temp || !touched.Contains(temp.m_Original) || !seen.Add(temp.m_Original) ||
                    !entities.TryGetComponent<NetNode>(temp.m_Original, out var native) ||
                    !entities.TryGetComponent<PrefabRef>(temp.m_Original, out var prefab)) throw Failure();
                entities.TryGetComponent<Elevation>(temp.m_Original, out var elevation);
                entities.TryGetComponent<Upgraded>(temp.m_Original, out var upgraded);
                if (!MatchesZoningNode(draft, native, prefab.m_Prefab, elevation, upgraded) ||
                    !NativeNodeArchetype(entities, draft)) throw Failure();
            }
            return drafts.Values;
        }

        internal static bool MatchesZoningNode(Draft draft, NetNode live, Entity prefab, Elevation elevation, Upgraded upgraded) =>
            draft.Temp is { } temp && temp.m_Original != Entity.Null &&
            (temp.m_Flags & (TempFlags.Create | TempFlags.Replace | TempFlags.Delete | TempFlags.Combine | TempFlags.Cancel)) == 0 &&
            draft.Node is { } node && node.m_Position.Equals(live.m_Position) && node.m_Rotation.Equals(live.m_Rotation) &&
            draft.Prefab == prefab && (draft.Elevation ?? default).m_Elevation.Equals(elevation.m_Elevation) &&
            (draft.Upgrade ?? default).m_Flags == upgraded.m_Flags && draft.Owner == null && !draft.LocalConnect && !draft.Standalone;

        internal static void RequireAttached(AttachedRoadNodePlan plan, IEnumerable<Draft> drafts)
        {
            var seen = new HashSet<float3>();
            foreach (var draft in drafts)
            {
                if (draft.Node is not { } node || !plan.Prefabs.TryGetValue(node.m_Position, out var expectedPrefab) ||
                    draft.Prefab != expectedPrefab || !seen.Add(node.m_Position) || draft.Temp is not { } temp ||
                    temp.m_Original != Entity.Null || (temp.m_Flags & TempFlags.Create) == 0 ||
                    (temp.m_Flags & (TempFlags.Delete | TempFlags.Replace | TempFlags.Cancel)) != 0 ||
                    draft.Owner is not { } owner || owner.m_Owner != Entity.Null ||
                    draft.DefinitionOwner is not { } definition || !definition.Equals(plan.Owner)) throw Failure();
            }
            if (seen.Count != plan.Prefabs.Count) throw Failure();
        }

        private static bool NativeNodeArchetype(EntityManager entities, Draft draft) =>
            NativePlacementAssets.IsRegisteredEntity(entities, draft.Prefab) &&
            entities.TryGetComponent<NetData>(draft.Prefab, out var data) && data.m_NodeArchetype.Equals(draft.Archetype);

        private static Dictionary<int, Draft> Decode(EntityCommandBuffer buffer, int maxNodes, int minCommands, int maxCommands,
            Func<Entity, bool>? admitOriginal,
            HashSet<Entity>? touched, bool prepare, bool readEdgeState, OwnerDefinition? expectedOwner = null)
        {
            var abi = NativeDefinitionCommands.Abi.ForRoadDefinitions();
            object proxy = abi.Constructor.Invoke(new object[] { buffer });
            var commands = (Array)abi.Commands.GetValue(proxy)!;
            if (commands.Length < minCommands || commands.Length > maxCommands)
                throw Failure();
            var drafts = new Dictionary<int, Draft>();
            int? version = null;
            foreach (object command in commands)
            {
                string kind = Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!) ?? "";
                Type view = command.GetType();
                if (abi.Int(command, "SortKey") != int.MaxValue || abi.Int(command, "BatchCount") != 1) throw Failure();
                if (kind == "CreateEntity" && view == abi.Create)
                {
                    int index = abi.Int(command, "EntityIdentityIndex");
                    var archetype = (EntityArchetype)abi.Value(command, "EntityArchetype", typeof(EntityArchetype));
                    if (index >= 0 || !archetype.Valid || drafts.Count == maxNodes || drafts.ContainsKey(index)) throw Failure();
                    drafts.Add(index, new Draft(archetype, prepare));
                    continue;
                }
                if (view != abi.Component || (kind != "AddComponent" && kind != "SetComponent" && kind != "RemoveComponent"))
                    throw Failure();
                var entity = (Entity)abi.Value(command, "Entity", typeof(Entity));
                var typeIndex = (TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex));
                Type type = TypeManager.GetType(typeIndex);
                object? value = abi.Value(command, "ComponentValue", typeof(object));
                if (entity.Index >= 0)
                {
                    if (admitOriginal == null) throw new InvalidOperationException("ATTACHED_NODE_EXISTING_INTERACTION");
                    if (!admitOriginal(entity) || kind != "AddComponent" || value != null ||
                        type != typeof(Hidden) && type != typeof(BatchesUpdated) && type != typeof(Updated))
                        throw Failure();
                    touched!.Add(entity);
                    continue;
                }
                if (!drafts.TryGetValue(entity.Index, out var draft) || version.HasValue && entity.Version != version) throw Failure();
                version = entity.Version;
                if (type == typeof(NetNode) && kind == "SetComponent" && !draft.Node.HasValue && value is NetNode node)
                    draft.Node = node;
                else if (type == typeof(Temp) && kind == "AddComponent" && !draft.Temp.HasValue && value is Temp temp)
                    draft.Temp = temp;
                else if (type == typeof(PrefabRef) && kind == "SetComponent" && draft.Prefab == Entity.Null &&
                    value is PrefabRef prefab && prefab.m_Prefab != Entity.Null)
                    draft.Prefab = prefab.m_Prefab;
                else if (expectedOwner.HasValue && type == typeof(Owner) && kind == "AddComponent" && !draft.Owner.HasValue &&
                    (value == null || value is Owner { m_Owner: var parent } && parent == Entity.Null))
                    draft.Owner = default(Owner);
                else if (expectedOwner.HasValue && type == typeof(OwnerDefinition) && kind == "AddComponent" &&
                    !draft.DefinitionOwner.HasValue && value is OwnerDefinition definition && definition.Equals(expectedOwner.Value))
                    draft.DefinitionOwner = definition;
                else if (readEdgeState && type == typeof(Elevation) && kind == "AddComponent" && value is Elevation elevation)
                    draft.Elevation = elevation;
                else if (readEdgeState && type == typeof(Upgraded) && kind == "AddComponent" && value is Upgraded upgraded)
                    draft.Upgrade = upgraded;
                else if (readEdgeState && type == typeof(LocalConnect) && kind == "AddComponent")
                    draft.LocalConnect = true;
                else if (expectedOwner.HasValue && type == typeof(Standalone) && kind == "AddComponent" && value == null)
                    draft.Standalone = true;
                else if (!NodeState(type, kind, value))
                    throw Failure();
                else draft.Initialization?.Record(typeIndex, kind, value,
                    (bool)abi.Value(command, "ValueRequiresEntityFixup", typeof(bool)));
            }
            return drafts;
        }

        internal static Nodes RequirePath(CoursePos[] points, Dictionary<Entity, float3> expectedOriginals,
            List<(Temp Temp, float3 Position)> nodes, HashSet<Entity> touched)
        {
            var existing = new Dictionary<Entity, float3>();
            var fresh = new HashSet<float3>();
            foreach (var node in nodes)
            {
                if (!math.all(math.isfinite(node.Position))) throw Failure();
                Entity original = node.Temp.m_Original;
                if (original == Entity.Null)
                {
                    if (!fresh.Add(node.Position)) throw Failure();
                }
                else
                {
                    var split = MidEdgePoint(points, original);
                    bool matches = split is { } anchor ? RoadMidEdgeAnchor.MatchReplacement(anchor, node.Temp, node.Position) :
                        expectedOriginals.TryGetValue(original, out var position) && position.Equals(node.Position) &&
                        (node.Temp.m_Flags & (TempFlags.Replace | TempFlags.Delete | TempFlags.Cancel)) == 0;
                    if (!matches || existing.ContainsKey(original)) throw Failure();
                    existing.Add(original, node.Position);
                }
            }
            if (!touched.SetEquals(existing.Keys)) throw Failure();
            var ordered = new List<NodePoint>(points.Length);
            foreach (var point in points)
            {
                var original = point.m_Entity;
                var position = point.m_Position;
                if (original == Entity.Null)
                {
                    if (!fresh.Remove(position)) throw Failure();
                }
                else
                {
                    if (!existing.TryGetValue(original, out var actual) ||
                        !RoadMidEdgeAnchor.IsMidEdge(point) && !position.Equals(actual) || !existing.Remove(original)) throw Failure();
                    position = actual;
                }
                ordered.Add(new NodePoint {
                    Position = new List<double>(3) { position.x, position.y, position.z },
                    Original = original == Entity.Null || RoadMidEdgeAnchor.IsMidEdge(point) ? null :
                        new() { Index = original.Index, Version = original.Version }
                });
            }
            if (fresh.Count != 0 || existing.Count > 16) throw Failure();
            var related = new List<RelatedNode>(existing.Count);
            foreach (var entity in existing.Keys) related.Add(new RelatedNode { Index = entity.Index, Version = entity.Version });
            related.Sort((a, b) => a.Index.CompareTo(b.Index));
            return new Nodes { Kind = "observed", Points = ordered, Related = related };
        }

        private static CoursePos? MidEdgePoint(CoursePos[] points, Entity entity)
        {
            var start = points[0];
            if (start.m_Entity == entity && RoadMidEdgeAnchor.IsMidEdge(start)) return start;
            var end = points[points.Length - 1];
            return end.m_Entity == entity && RoadMidEdgeAnchor.IsMidEdge(end) ? end : null;
        }

        // These native assignments remain in the private command buffer. Only
        // position, checked original identity and prefab facts leave this read.
        private static bool NodeState(Type type, string kind, object? value) =>
            type == typeof(PseudoRandomSeed) || type == typeof(Orphan) || type == typeof(Standalone) ||
            type == typeof(Upgraded) || type == typeof(Elevation) || type == typeof(Fixed) ||
            type == typeof(LocalConnect) || type == typeof(Game.Net.OutsideConnection) || type == typeof(Game.Common.Native) ||
            type == typeof(Game.Buildings.ServiceUpgrade) || type == typeof(NetCondition) ||
            type == typeof(Road) && kind == "SetComponent" && value is Road ||
            type == typeof(Updated) || type == typeof(Created);

        private static InvalidOperationException Failure() => new("ROAD_NODE_COMMANDS_UNQUALIFIED");

        internal sealed class Draft
        {
            internal readonly EntityArchetype Archetype;
            internal readonly RoadDraftInitialization? Initialization;
            internal Entity Prefab;
            internal NetNode? Node;
            internal Temp? Temp;
            internal Elevation? Elevation;
            internal Upgraded? Upgrade;
            internal Owner? Owner;
            internal OwnerDefinition? DefinitionOwner;
            internal bool LocalConnect;
            internal bool Standalone;
            internal Draft(EntityArchetype archetype, bool prepare = false)
            { Archetype = archetype; Initialization = prepare ? new RoadDraftInitialization() : null; }
        }
    }
}
