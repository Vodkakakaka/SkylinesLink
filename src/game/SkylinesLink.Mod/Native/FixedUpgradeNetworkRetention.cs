using System;
using System.Collections.Generic;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    // Fixed upgrade installation keeps these published entities in place.
    // The definition batch must refer to their existing geometry and connection roles.
    internal sealed class FixedUpgradeNetworkRetention
    {
        private const int MaxLinksPerNode = 32;
        private const int MaxLinks = 2048;
        private readonly Dictionary<Entity, (Identity Source, Node Pose, Entity[] Links)> nodes = new();
        private readonly Dictionary<Entity, (Identity Source, Edge Ends, Curve Shape, Elevation? Height, Upgraded? Upgrade,
            Composition? Composition, RoadInteriorTopology? Interior)> edges = new();
        private int linkCount;

        internal bool Read(EntityManager entities, Entity member, NetCourse course)
        {
            if (entities.TryGetComponent<Edge>(member, out var ends))
            {
                if (!Identity.TryRead(entities, member, out var source) ||
                    !entities.TryGetComponent<Curve>(member, out var shape) || !MatchesEdgeCourse(course, ends, shape) ||
                    !ReadNode(entities, ends.m_Start) || !ReadNode(entities, ends.m_End) ||
                    Array.IndexOf(nodes[ends.m_Start].Links, member) < 0 || Array.IndexOf(nodes[ends.m_End].Links, member) < 0)
                    return false;
                RoadInteriorTopology? interior = null;
                if (entities.HasBuffer<ConnectedNode>(member) && (interior = RoadInteriorTopology.Read(entities, member, ends)) == null)
                    return false;
                edges.Add(member, (source, ends, shape, Read<Elevation>(entities, member),
                    Read<Upgraded>(entities, member), Read<Composition>(entities, member), interior));
                return true;
            }
            return ReadNode(entities, member) && MatchesPointCourse(course, member, nodes[member].Pose);
        }

        internal bool ExpectedEndpoint(Entity node, Entity owner)
        {
            if (!nodes.TryGetValue(node, out var state)) return false;
            foreach (var link in state.Links)
                if (edges.TryGetValue(link, out var edge) && edge.Source.Owner == owner &&
                    (edge.Ends.m_Start == node || edge.Ends.m_End == node))
                    return true;
            return false;
        }

        internal bool MatchesLive(EntityManager entities)
        {
            foreach (var entry in edges)
            {
                var member = entry.Key;
                var expected = entry.Value;
                if (!expected.Source.Matches(entities, member) ||
                    !entities.TryGetComponent<Edge>(member, out var ends) || !ends.Equals(expected.Ends) ||
                    !entities.TryGetComponent<Curve>(member, out var shape) || !shape.Equals(expected.Shape) ||
                    !Nullable.Equals(Read<Elevation>(entities, member), expected.Height) ||
                    !Nullable.Equals(Read<Upgraded>(entities, member), expected.Upgrade) ||
                    !Nullable.Equals(Read<Composition>(entities, member), expected.Composition) ||
                    (expected.Interior is { } interior ? !interior.MatchesLive(entities) : entities.HasBuffer<ConnectedNode>(member)))
                    return false;
            }
            foreach (var entry in nodes)
            {
                var member = entry.Key;
                var expected = entry.Value;
                if (!expected.Source.Matches(entities, member) ||
                    !entities.TryGetComponent<Node>(member, out var pose) || !pose.Equals(expected.Pose) ||
                    !entities.TryGetBuffer<ConnectedEdge>(member, true, out var links) || links.Length != expected.Links.Length)
                    return false;
                uint seen = 0;
                foreach (var row in links)
                {
                    var linked = row.m_Edge;
                    int slot = Array.IndexOf(expected.Links, linked);
                    if (slot < 0 || (seen & (1u << slot)) != 0 || !NativeEntityRead.Published(entities, linked))
                        return false;
                    seen |= 1u << slot;
                }
            }
            return true;
        }

        private bool ReadNode(EntityManager entities, Entity member)
        {
            if (nodes.ContainsKey(member)) return true;
            if (!Identity.TryRead(entities, member, out var source) ||
                !entities.TryGetComponent<Node>(member, out var pose) || !math.all(math.isfinite(pose.m_Position)) ||
                !math.all(math.isfinite(pose.m_Rotation.value)) ||
                !entities.TryGetBuffer<ConnectedEdge>(member, true, out var links) ||
                links.Length > MaxLinksPerNode || links.Length > MaxLinks - linkCount)
                return false;
            var adjacent = links.Length == 0 ? Array.Empty<Entity>() : new Entity[links.Length];
            for (int i = 0; i < links.Length; i++)
            {
                var link = links[i].m_Edge;
                if (!NativeEntityRead.Published(entities, link) || !entities.HasComponent<Edge>(link) ||
                    Array.IndexOf(adjacent, link, 0, i) >= 0) return false;
                adjacent[i] = link;
            }
            linkCount += adjacent.Length;
            nodes.Add(member, (source, pose, adjacent));
            return true;
        }

        internal static bool MatchesEdgeCourse(NetCourse proposal, Edge ends, Curve shape)
        {
            var curve = shape.m_Bezier;
            return ends.m_Start != ends.m_End && proposal.m_FixedIndex == -1 && proposal.m_Elevation.Equals(default(float2)) &&
                proposal.m_Curve.Equals(curve) && proposal.m_Length.Equals(MathUtils.Length(curve)) &&
                SameEnd(proposal.m_StartPosition, ends.m_Start, curve.a, NetUtils.GetNodeRotation(MathUtils.StartTangent(curve)), 0f) &&
                SameEnd(proposal.m_EndPosition, ends.m_End, curve.d, NetUtils.GetNodeRotation(MathUtils.EndTangent(curve)), 1f);
        }

        internal static bool MatchesPointCourse(NetCourse proposal, Entity member, Node pose)
        {
            var point = pose.m_Position;
            var curve = proposal.m_Curve;
            return proposal.m_FixedIndex == -1 && proposal.m_Elevation.Equals(default(float2)) && proposal.m_Length == 0f &&
                curve.a.Equals(point) && curve.b.Equals(point) && curve.c.Equals(point) && curve.d.Equals(point) &&
                SameEnd(proposal.m_StartPosition, member, point, pose.m_Rotation, 0f) &&
                SameEnd(proposal.m_EndPosition, member, point, pose.m_Rotation, 1f);
        }

        private static bool SameEnd(CoursePos end, Entity member, float3 position, quaternion rotation, float delta) =>
            end.m_Entity == member && end.m_Position.Equals(position) && end.m_Rotation.Equals(rotation) &&
            end.m_CourseDelta == delta && end.m_ParentMesh == -1 && end.m_Flags == 0 &&
            end.m_SplitPosition == 0f && end.m_Elevation.Equals(default(float2));

        private static T? Read<T>(EntityManager entities, Entity entity) where T : unmanaged, IComponentData =>
            entities.TryGetComponent<T>(entity, out var value) ? value : (T?)null;

        private readonly struct Identity
        {
            internal readonly Entity Owner;
            private readonly Entity prefab;

            private Identity(Entity owner, Entity prefab) { Owner = owner; this.prefab = prefab; }

            internal static bool TryRead(EntityManager entities, Entity member, out Identity source)
            {
                source = default;
                if (!NativeEntityRead.Published(entities, member) || entities.HasComponent<Disabled>(member) ||
                    entities.HasComponent<Hidden>(member) || entities.HasComponent<Fixed>(member) ||
                    entities.HasComponent<Game.Tools.EditorContainer>(member) || !entities.TryGetComponent<PrefabRef>(member, out var asset) ||
                    !NativePlacementAssets.IsRegisteredEntity(entities, asset.m_Prefab)) return false;
                entities.TryGetComponent<Owner>(member, out var owner);
                source = new Identity(owner.m_Owner, asset.m_Prefab);
                return true;
            }

            internal bool Matches(EntityManager entities, Entity member) =>
                TryRead(entities, member, out var current) && current.Owner == Owner && current.prefab == prefab;
        }
    }
}
