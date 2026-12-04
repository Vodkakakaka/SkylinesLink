using System.Collections.Generic;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using Node = Game.Net.Node;

namespace SkylinesLink.Mod.Native
{
    // A permanent continuation is a lookup input, never part of a native write query.
    internal readonly struct RoadBoundaryEdge
    {
        internal readonly Entity Original, StagedNode;
        internal readonly Composition Composition;
        private readonly Edge endpoints;
        private readonly Curve curve;
        private readonly PrefabRef prefab;
        private readonly Elevation? elevation;
        private readonly Upgraded? upgrade;
        private readonly Fixed? fixedElement;

        private RoadBoundaryEdge(Entity original, Entity stagedNode, Edge endpoints, Curve curve,
            PrefabRef prefab, Composition composition, Elevation? elevation, Upgraded? upgrade, Fixed? fixedElement)
        {
            Original = original; StagedNode = stagedNode; this.endpoints = endpoints;
            this.curve = curve; this.prefab = prefab; Composition = composition; this.elevation = elevation;
            this.upgrade = upgrade; this.fixedElement = fixedElement;
        }

        internal static bool TryRead(EntityManager entities, Entity original, Entity originalNode, Entity stagedNode,
            Dictionary<Entity, Entity> originals, RoadCompositionBudget budget, out RoadBoundaryEdge input)
        {
            input = default;
            if (!Stable(entities, original) || RoadGeometrySystem.HasUncopiedConnections(entities, original) ||
                !entities.TryGetComponent<Edge>(original, out var edge) ||
                !TryRebase(edge, originalNode, stagedNode, out var endpoints, out var far) || originals.ContainsKey(far) ||
                !Stable(entities, far) || !entities.TryGetComponent<Node>(far, out var farNode) ||
                !math.all(math.isfinite(farNode.m_Position)) ||
                !entities.TryGetBuffer<ConnectedEdge>(far, true, out var reverse) || reverse.Length > 8 ||
                !ListedOnce(reverse, original) ||
                !entities.TryGetComponent<Curve>(original, out var curve) || !ValidCurve(curve) ||
                !entities.TryGetComponent<PrefabRef>(original, out var prefab) || !budget.Admit(prefab.m_Prefab) ||
                !entities.TryGetComponent<Composition>(original, out var composition) ||
                !entities.TryGetBuffer<ConnectedNode>(original, true, out var connections) || connections.Length != 0 ||
                !SamePose(entities, originalNode, stagedNode)) return false;
            var elevation = Read<Elevation>(entities, original);
            var farElevation = Read<Elevation>(entities, far);
            var nodeElevation = Read<Elevation>(entities, originalNode);
            if (!ValidElevation(elevation) || !ValidElevation(farElevation) || !ValidElevation(nodeElevation)) return false;
            var fixedElement = Read<Fixed>(entities, original);
            if (fixedElement is { } piece &&
                (!entities.TryGetBuffer<FixedNetElement>(prefab.m_Prefab, true, out var pieces) ||
                    pieces.Length > 256 || piece.m_Index < 0 || piece.m_Index >= pieces.Length)) return false;
            input = new RoadBoundaryEdge(original, stagedNode, endpoints, curve, prefab, composition,
                elevation, Read<Upgraded>(entities, original), fixedElement);
            return true;
        }

        internal static bool TryRebase(Edge edge, Entity originalNode, Entity stagedNode, out Edge result, out Entity far)
        {
            result = edge;
            far = Entity.Null;
            if (originalNode == Entity.Null || stagedNode == Entity.Null || originalNode == stagedNode ||
                edge.m_Start == edge.m_End || edge.m_Start == stagedNode || edge.m_End == stagedNode) return false;
            if (edge.m_Start == originalNode)
            {
                result.m_Start = stagedNode;
                far = edge.m_End;
            }
            else if (edge.m_End == originalNode)
            {
                result.m_End = stagedNode;
                far = edge.m_Start;
            }
            return far != Entity.Null;
        }

        internal void Fill(EntityManager entities, Entity proxy)
        {
            entities.SetComponentData(proxy, endpoints);
            entities.SetComponentData(proxy, curve);
            entities.SetComponentData(proxy, prefab);
            entities.SetComponentData(proxy, Composition);
            if (elevation is { } height) entities.AddComponentData(proxy, height);
            if (upgrade is { } upgraded) entities.AddComponentData(proxy, upgraded);
            if (fixedElement is { } piece) entities.AddComponentData(proxy, piece);
        }

        internal bool CopyGeometry(EntityManager entities, Entity proxy)
        {
            if (!TryReadGeometry(entities, Original, out var edge, out var start, out var end)) return false;
            entities.AddComponentData(proxy, edge);
            entities.AddComponentData(proxy, start);
            entities.AddComponentData(proxy, end);
            return true;
        }

        internal static bool TryReadGeometry(EntityManager entities, Entity road,
            out EdgeGeometry edge, out StartNodeGeometry start, out EndNodeGeometry end)
        {
            edge = default;
            start = default;
            end = default;
            // Geometry jobs read these cached values through the adjacency lookup.
            // A pending rebuild can make the published shape lag behind its curve.
            return !entities.HasComponent<Updated>(road) &&
                entities.TryGetComponent(road, out edge) && NativePlacementSurface.ValidBounds(edge.m_Bounds) &&
                ValidSegment(edge.m_Start) && ValidSegment(edge.m_End) &&
                entities.TryGetComponent(road, out start) && ValidNodeGeometry(start.m_Geometry) &&
                entities.TryGetComponent(road, out end) && ValidNodeGeometry(end.m_Geometry);
        }

        private static bool ListedOnce(DynamicBuffer<ConnectedEdge> edges, Entity expected)
        {
            int count = 0;
            foreach (var edge in edges) if (edge.m_Edge == expected) count++;
            return count == 1;
        }

        private static bool SamePose(EntityManager entities, Entity original, Entity staged) =>
            Stable(entities, original) && !RoadGeometrySystem.HasUncopiedConnections(entities, original) &&
            entities.TryGetComponent<Node>(original, out var actual) && entities.TryGetComponent<Node>(staged, out var pending) &&
            actual.m_Position.Equals(pending.m_Position) && actual.m_Rotation.Equals(pending.m_Rotation) &&
            Read<Elevation>(entities, original).GetValueOrDefault().m_Elevation.Equals(
                Read<Elevation>(entities, staged).GetValueOrDefault().m_Elevation) &&
            Read<Upgraded>(entities, original).GetValueOrDefault().m_Flags.Equals(
                Read<Upgraded>(entities, staged).GetValueOrDefault().m_Flags);

        private static bool Stable(EntityManager entities, Entity entity) => NativeEntityRead.Published(entities, entity) &&
            !entities.HasComponent<Disabled>(entity) && !entities.HasComponent<Hidden>(entity);

        private static bool ValidElevation(Elevation? value) => !value.HasValue || math.all(math.isfinite(value.Value.m_Elevation));

        private static bool ValidCurve(Curve value) => math.isfinite(value.m_Length) && value.m_Length > 0 && Finite(value.m_Bezier);

        private static bool ValidSegment(Segment value) =>
            math.all(math.isfinite(value.m_Length)) && Finite(value.m_Left) && Finite(value.m_Right);

        private static bool ValidNodeGeometry(EdgeNodeGeometry value) =>
            ValidSegment(value.m_Left) && ValidSegment(value.m_Right) && Finite(value.m_Middle) &&
            math.all(math.isfinite(value.m_Bounds.min)) && math.all(math.isfinite(value.m_Bounds.max)) &&
            math.all(value.m_Bounds.min <= value.m_Bounds.max) && math.isfinite(value.m_MiddleRadius);

        internal static bool Finite(Bezier4x3 curve) => math.all(math.isfinite(curve.a)) && math.all(math.isfinite(curve.b)) &&
            math.all(math.isfinite(curve.c)) && math.all(math.isfinite(curve.d));

        private static T? Read<T>(EntityManager entities, Entity entity) where T : unmanaged, IComponentData =>
            entities.TryGetComponent<T>(entity, out var value) ? value : null;
    }

    internal struct RoadCompositionContext : IComponentData { }
}
