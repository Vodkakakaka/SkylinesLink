using System.Collections.Generic;
using Colossal.Entities;
using Game.Prefabs;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    // The selector can ask the stock create job to expand a missing piece list.
    // Bound that work before running either job, including repeated DAG rows.
    internal sealed class RoadCompositionBudget
    {
        private const int TableLimit = 256;
        private const int PieceLimit = 16384;
        private readonly EntityManager entities;
        private readonly HashSet<Entity> prefabs = new();
        private readonly Dictionary<Entity, int> sections = new();
        private readonly HashSet<Entity> active = new();
        private int rowsRemaining = 4096;
        private int maximumPieces;

        internal RoadCompositionBudget(EntityManager entities) { this.entities = entities; }

        internal bool Admit(Entity prefab)
        {
            if (prefabs.Contains(prefab)) return true;
            if (!NativePlacementAssets.IsRegisteredEntity(entities, prefab) ||
                !entities.HasComponent<NetGeometryData>(prefab) || !entities.HasComponent<NetData>(prefab) ||
                !Read(prefab, true, out DynamicBuffer<NetGeometryComposition> _) ||
                !Read(prefab, false, out DynamicBuffer<NetGeometryEdgeState> _) ||
                !Read(prefab, false, out DynamicBuffer<NetGeometryNodeState> _) ||
                !Read(prefab, true, out DynamicBuffer<NetGeometrySection> roots)) return false;
            int pieces = 0;
            foreach (var root in roots)
            {
                int count = Section(root.m_Section, 0);
                if (count < 0 || count > PieceLimit - pieces) return false;
                pieces += count;
            }
            prefabs.Add(prefab);
            if (pieces > maximumPieces) maximumPieces = pieces;
            return true;
        }

        // Each edge may need its own composition and a variant at either end.
        internal bool Fits(int edgeCount) => (long)edgeCount * 3 * maximumPieces <= PieceLimit;

        private int Section(Entity section, int depth)
        {
            if (depth == 32) return -1;
            if (sections.TryGetValue(section, out int maximum)) return maximum;
            if (sections.Count + active.Count >= TableLimit || !active.Add(section)) return -1;
            try
            {
                if (!NativePlacementAssets.IsRegisteredEntity(entities, section) ||
                    !Read(section, true, out DynamicBuffer<NetSectionPiece> pieces) ||
                    !Read(section, true, out DynamicBuffer<NetSubSection> children)) return -1;
                maximum = pieces.Length;
                foreach (var piece in pieces)
                    if (!NativePlacementAssets.IsRegisteredEntity(entities, piece.m_Piece)) return -1;
                foreach (var child in children)
                {
                    int count = Section(child.m_SubSection, depth + 1);
                    if (count < 0) return -1;
                    if (count > maximum) maximum = count;
                }
                sections.Add(section, maximum);
                return maximum;
            }
            finally { active.Remove(section); }
        }

        private bool Read<T>(Entity entity, bool required, out DynamicBuffer<T> rows) where T : unmanaged, IBufferElementData
        {
            if (!entities.TryGetBuffer(entity, true, out rows)) return !required;
            if (rows.Length > TableLimit || rows.Length > rowsRemaining) return false;
            rowsRemaining -= rows.Length;
            return true;
        }
    }
}
