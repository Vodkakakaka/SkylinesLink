using Colossal.Entities;
using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using NetNode = Game.Net.Node;

namespace SkylinesLink.Mod.Native
{
    internal static class RoadMidEdgeAnchor
    {
        internal static bool IsMidEdge(CoursePos point) => point.m_Entity != Entity.Null && point.m_SplitPosition is > 0f and < 1f;

        internal static bool IsReplacementNode(Temp candidate) => candidate.m_Original != Entity.Null &&
            candidate.m_CurvePosition is > 0f and < 1f && (candidate.m_Flags & TempFlags.Replace) != 0 &&
            (candidate.m_Flags & ~(TempFlags.Replace | TempFlags.Essential | TempFlags.IsLast)) == 0;

        internal static bool MatchReplacement(CoursePos point, Temp candidate, float3 position) =>
            IsMidEdge(point) && candidate.m_Original == point.m_Entity && candidate.m_CurvePosition == point.m_SplitPosition &&
            (candidate.m_Flags & (TempFlags.Replace | TempFlags.Cancel | TempFlags.Delete)) == TempFlags.Replace &&
            math.distancesq(point.m_Position, position) <= 0.0025f;

        internal static bool TryRead(EntityManager entities, CoursePos point, out Edge edge)
        {
            edge = default;
            Entity original = point.m_Entity;
            return IsMidEdge(point) && NativeEntityRead.Published(entities, original) &&
                !entities.HasComponent<Disabled>(original) && !entities.HasComponent<Hidden>(original) &&
                !RoadGeometrySystem.HasUncopiedConnections(entities, original) &&
                !entities.HasComponent<Fixed>(original) && !entities.HasComponent<NetNode>(original) &&
                entities.TryGetComponent<Edge>(original, out edge) && edge.m_Start != edge.m_End &&
                entities.TryGetComponent<Curve>(original, out var curve) && math.isfinite(curve.m_Length) && curve.m_Length > 0f &&
                math.distancesq(MathUtils.Position(curve.m_Bezier, point.m_SplitPosition), point.m_Position) <= 0.0025f &&
                entities.TryGetComponent<PrefabRef>(original, out var prefab) &&
                NativePlacementAssets.IsRegisteredEntity(entities, prefab.m_Prefab) &&
                entities.HasComponent<NetData>(prefab.m_Prefab) && entities.HasComponent<NetGeometryData>(prefab.m_Prefab) &&
                entities.TryGetBuffer<ConnectedNode>(original, true, out var attached) && attached.Length == 0 &&
                (!entities.TryGetBuffer<SubReplacement>(original, true, out var replacements) || replacements.Length == 0) &&
                RegisteredAt(entities, edge.m_Start, original) && RegisteredAt(entities, edge.m_End, original);
        }

        private static bool RegisteredAt(EntityManager entities, Entity node, Entity edge)
        {
            if (!NativeEntityRead.Published(entities, node) || !entities.HasComponent<NetNode>(node) ||
                !entities.TryGetBuffer<ConnectedEdge>(node, true, out var adjacent) || adjacent.Length > 8) return false;
            int count = 0;
            foreach (var link in adjacent) if (link.m_Edge == edge) count++;
            return count == 1;
        }
    }
}
