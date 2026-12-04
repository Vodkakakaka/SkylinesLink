using Game.Net;
using Game.Tools;
using Unity.Entities;
using CompositionFlags = Game.Prefabs.CompositionFlags;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeRoadTurnScope
    {
        internal static bool UsesLeftSlot(bool atStart, bool leftHandTraffic) => atStart != leftHandTraffic;

        internal static bool HasUniqueConnection(EntityManager entities, Entity road, Entity from, Entity to)
        {
            if (from == Entity.Null || to == Entity.Null || from == to || !entities.HasBuffer<ConnectedEdge>(from)) return false;
            var edges = entities.GetBuffer<ConnectedEdge>(from, true);
            bool found = false;
            for (int i = 0; i < edges.Length; i++)
            {
                var connected = edges[i].m_Edge;
                if (!entities.Exists(connected) || !entities.HasComponent<Edge>(connected)) return false;
                var edge = entities.GetComponentData<Edge>(connected);
                if (!(edge.m_Start == from && edge.m_End == to || edge.m_Start == to && edge.m_End == from)) continue;
                if (connected != road || found) return false;
                found = true;
            }
            return found;
        }

        internal static bool TryExpectedFlags(NetToolSystem.UpgradeState state, CompositionFlags original,
            bool atStart, bool leftHandTraffic, CompositionFlags.Side movement, bool remove, out CompositionFlags expected)
        {
            expected = original;
            if (!state.m_IsUpgrading || state.m_SkipFlags || state.m_SubReplacementType != SubReplacementType.None ||
                state.m_SubReplacementPrefab != Entity.Null ||
                movement is not (CompositionFlags.Side.ForbidLeftTurn or CompositionFlags.Side.ForbidStraight or CompositionFlags.Side.ForbidRightTurn))
                return false;

            var mask = UsesLeftSlot(atStart, leftHandTraffic)
                ? new CompositionFlags(default, movement, default)
                : new CompositionFlags(default, default, movement);
            if (state.m_AddFlags != (remove ? default : mask) || state.m_RemoveFlags != (remove ? mask : default)) return false;
            expected = remove ? original & ~mask : original | mask;
            var native = (original & ~state.m_RemoveFlags) | (state.m_AddFlags & ~state.m_OldFlags);
            return expected != original && expected == native;
        }
    }
}
