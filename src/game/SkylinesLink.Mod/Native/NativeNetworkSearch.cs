using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Row = SkylinesLink.Contracts.NetworkEdgeSearchResultEdgesEdgesItem;
using ScanLimit = SkylinesLink.Mod.Native.NativeSpatialSearch.ScanLimit;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeNetworkSearch
    {
        private const int EdgeLimit = 16;

        internal static NetworkEdgeSearchResult Capture(World world, EntityReadQuery query, uint frame)
        {
            if (world.GetExistingSystemManaged<SearchSystem>() is not { } search)
                return Unavailable("SOURCE_UNAVAILABLE");
            var tree = search.GetNetSearchTree(readOnly: true, out var writes);
            if (!tree.IsCreated) return Unavailable("SOURCE_UNAVAILABLE");
            if (!writes.IsCompleted) return Unavailable("SOURCE_BUSY");
            writes.Complete();

            var requested = query.Bounds!.Value;
            var min = requested.Min;
            var max = requested.Max;
            var visitor = new EdgeVisitor(world.EntityManager, requested);
            string? partial;
            try { tree.Iterate(ref visitor); partial = visitor.Incomplete ? "SOURCE_INCOMPLETE" : null; }
            catch (ScanLimit limit) { partial = limit.Code; }
            visitor.Rows.Sort((a, b) => a.Edge.Index.CompareTo(b.Edge.Index));
            return new NetworkEdgeSearchResultEdges {
                Kind = "edges", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Bounds = new() { Min = new() { X = min.X, Y = min.Y, Z = min.Z }, Max = new() { X = max.X, Y = max.Y, Z = max.Z } },
                SimulationFrame = frame, Edges = visitor.Rows, PartialReason = partial
            };
        }

        internal static NetworkEdgeSearchResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };

        internal static string NetworkKind(Layer required)
        {
            if ((required & (Layer.Road | Layer.PublicTransportRoad)) != 0) return "road";
            if ((required & (Layer.TrainTrack | Layer.TramTrack | Layer.SubwayTrack)) != 0) return "track";
            if ((required & (Layer.Pathway | Layer.MarkerPathway)) != 0) return "pathway";
            return (required & Layer.Waterway) != 0 ? "waterway" : "other";
        }

        private struct EdgeVisitor : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
        {
            private readonly EntityManager entities;
            private NativeSpatialSearch search;
            private readonly HashSet<Entity> seen;
            internal bool Incomplete { get; private set; }
            internal List<Row> Rows { get; }

            internal EdgeVisitor(EntityManager entities, EntitySearchBounds bounds)
            {
                this.entities = entities;
                search = new NativeSpatialSearch(bounds);
                Incomplete = false;
                seen = new HashSet<Entity>();
                Rows = new List<Row>(EdgeLimit);
            }

            public bool Intersect(QuadTreeBoundsXZ branch) => search.IntersectBranch(branch.m_Bounds);

            public void Iterate(QuadTreeBoundsXZ indexed, Entity entity)
            {
                var box = indexed.m_Bounds;
                if (!search.IntersectItem(box, out bool valid)) { Incomplete |= !valid; return; }
                if (!NativeEntityRead.Published(entities, entity) || entities.HasComponent<Hidden>(entity) ||
                    !entities.TryGetComponent<Edge>(entity, out var edge) || seen.Contains(entity)) return;
                if (!entities.TryGetComponent<PrefabRef>(entity, out var prefab) ||
                    !entities.TryGetComponent<NetData>(prefab.m_Prefab, out var net) ||
                    NativeEntityRead.ReadCurve(entities, entity) is not { } curve)
                {
                    Incomplete = true;
                    return;
                }
                if (Rows.Count == EdgeLimit) throw new ScanLimit("EDGE_LIMIT");
                seen.Add(entity);
                bool knowsStart = IsNode(edge.m_Start);
                bool knowsEnd = IsNode(edge.m_End);
                if (!knowsStart || !knowsEnd) Incomplete = true;
                Rows.Add(new Row {
                    Edge = new() { Index = entity.Index, Version = entity.Version },
                    StartNode = knowsStart ? new() { Index = edge.m_Start.Index, Version = edge.m_Start.Version } : null,
                    EndNode = knowsEnd ? new() { Index = edge.m_End.Index, Version = edge.m_End.Version } : null,
                    NetworkKind = NetworkKind(net.m_RequiredLayers),
                    IndexedBounds = new() {
                        Min = new() { X = box.min.x, Y = box.min.y, Z = box.min.z },
                        Max = new() { X = box.max.x, Y = box.max.y, Z = box.max.z }
                    },
                    Curve = new() { ControlPoints = curve.Points, Length = curve.Length }
                });
            }

            private bool IsNode(Entity entity) => NativeEntityRead.Published(entities, entity) && entities.HasComponent<Node>(entity);
        }

    }
}
