using System;
using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Entities;
using Colossal.Mathematics;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using ObjectSearch = Game.Objects.SearchSystem;
using Transform = Game.Objects.Transform;
using UnderConstruction = Game.Objects.UnderConstruction;
using Row = SkylinesLink.Contracts.ZoneLotBuildingsResultSiteBuildingsItem;
using Point = SkylinesLink.Contracts.ZoneLotBuildingsResultSiteCornersItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeZoneLotBuildings
    {
        private const int MaximumNodes = 512, MaximumItems = 256, MaximumBuildings = 16;

        internal static ZoneLotBuildingsResult Capture(UpdateSystem update, WorldContextSnapshot scope, ZoneLotBuildingsQuery query)
        {
            if (NativeZoneLots.SourceFailure(update, scope, out uint frame) is { } failure) return Unavailable(failure);
            var world = update.World;
            var entities = world.EntityManager;
            var blockEntity = new Entity { Index = (int)query.Block.Index, Version = (int)query.Block.Version };
            if (NativeZoneLots.BlockFailure(entities, blockEntity, out var block) is { } blockFailure) return Unavailable(blockFailure);

            var lot = query.Lot;
            var area = new int4((int)lot.Column, (int)(lot.Column + lot.WidthCells), (int)lot.Row, (int)(lot.Row + lot.DepthCells));
            var locator = new VacantLot { m_Area = area, m_Type = new ZoneType { m_Index = (ushort)lot.ZoneType } };
            if (!NativeZoneLots.ValidLotArea(block, locator)) return Unavailable("SITE_CHANGED");
            var corners = ZoneUtils.CalculateCorners(block, new ValidArea { m_Area = area });
            if (!MatchesCorners(corners, query.Corners)) return Unavailable("SITE_CHANGED");

            if (world.GetExistingSystemManaged<ObjectSearch>() is not { } search) return Unavailable("SOURCE_UNAVAILABLE");
            var tree = search.GetStaticSearchTree(readOnly: true, out var writers);
            if (!tree.IsCreated) return Unavailable("SOURCE_UNAVAILABLE");
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();

            var (buildings, partial) = ObserveRegisteredBuildings(tree, entities, corners);
            var points = new List<Point>(4);
            foreach (var point in query.Corners) points.Add(new Point { X = point.X, Z = point.Z });
            return new ZoneLotBuildingsResultSite {
                Kind = "site", Scope = new ZoneLotBuildingsResultSiteScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                Block = new ZoneLotBuildingsResultSiteBlock { Index = blockEntity.Index, Version = blockEntity.Version },
                Lot = new ZoneLotBuildingsResultSiteLot { Column = lot.Column, Row = lot.Row, WidthCells = lot.WidthCells,
                    DepthCells = lot.DepthCells, ZoneType = lot.ZoneType },
                Corners = points, SimulationFrame = frame, PartialReason = partial, Buildings = buildings
            };
        }

        internal static bool MatchesCorners(Quad2 corners, List<ZoneLotBuildingsQueryCornersItem> points) => points.Count == 4 &&
            SamePoint(corners.a, points[0]) && SamePoint(corners.b, points[1]) && SamePoint(corners.c, points[2]) && SamePoint(corners.d, points[3]);

        private static bool SamePoint(float2 native, ZoneLotBuildingsQueryCornersItem supplied) => native.x == (float)supplied.X && native.y == (float)supplied.Z;

        internal static (List<Row> Buildings, string? PartialReason) ObserveRegisteredBuildings(
            NativeQuadTree<Entity, QuadTreeBoundsXZ> tree, EntityManager entities, Quad2 site)
        {
            var visitor = new SiteVisitor(entities, site);
            string? partial;
            try { tree.Iterate(ref visitor); partial = visitor.Incomplete ? "SOURCE_INCOMPLETE" : null; }
            catch (SiteLimit error) { partial = error.Code; }
            visitor.Rows.Sort((a, b) => a.Entity.Index.CompareTo(b.Entity.Index));
            return (visitor.Rows, partial);
        }

        private static ZoneLotBuildingsResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };

        private struct SiteVisitor : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
        {
            private readonly EntityManager entities;
            private readonly Quad2 site;
            private readonly Bounds2 bounds;
            private int nodes, items;
            internal bool Incomplete { get; private set; }
            internal List<Row> Rows { get; }

            internal SiteVisitor(EntityManager entities, Quad2 site)
            {
                this.entities = entities; this.site = site; bounds = MathUtils.Bounds(site);
                nodes = items = 0; Incomplete = false; Rows = new List<Row>(4);
            }

            public bool Intersect(QuadTreeBoundsXZ node)
            {
                if (++nodes > MaximumNodes) throw new SiteLimit("WORK_LIMIT");
                return MathUtils.Intersect(node.m_Bounds.xz, bounds);
            }

            public void Iterate(QuadTreeBoundsXZ candidate, Entity item)
            {
                if (++items > MaximumItems) throw new SiteLimit("WORK_LIMIT");
                if (!MathUtils.Intersect(candidate.m_Bounds.xz, bounds) || !entities.Exists(item) ||
                    !entities.TryGetComponent<Building>(item, out var building) || entities.HasComponent<Deleted>(item) ||
                    entities.HasComponent<Hidden>(item) || entities.HasComponent<Temp>(item)) return;
                if (!entities.TryGetComponent<Transform>(item, out var pose) ||
                    !math.all(math.abs(pose.m_Position) <= 1_000_000f) ||
                    !(math.abs(math.lengthsq(pose.m_Rotation.value) - 1f) < 0.001f) ||
                    !entities.TryGetComponent<PrefabRef>(item, out var reference) ||
                    !entities.TryGetComponent<BuildingData>(reference.m_Prefab, out var prefab) ||
                    !math.all(prefab.m_LotSize > 0))
                { Incomplete = true; return; }
                var footprint = BuildingUtils.CalculateCorners(pose, prefab.m_LotSize).xz;
                // The quad test requires positive overlap, including for adjacent lots sharing an edge.
                if (!MathUtils.Intersect(site, footprint)) return;
                if (Rows.Count == MaximumBuildings) throw new SiteLimit("BUILDING_LIMIT");

                var road = building.m_RoadEdge;
                var roadRef = entities.Exists(road) && entities.HasComponent<Game.Net.Edge>(road) &&
                    !entities.HasComponent<Deleted>(road) && !entities.HasComponent<Temp>(road)
                    ? new ZoneLotBuildingsResultSiteBuildingsItemRoadEdge { Index = road.Index, Version = road.Version } : null;
                long? zone = entities.TryGetComponent<SpawnableBuildingData>(reference.m_Prefab, out var spawn) &&
                    entities.TryGetComponent<ZoneData>(spawn.m_ZonePrefab, out var declaration) && declaration.m_ZoneType.m_Index != 0
                    ? declaration.m_ZoneType.m_Index : null;
                Rows.Add(new Row {
                    Entity = new ZoneLotBuildingsResultSiteBuildingsItemEntity { Index = item.Index, Version = item.Version },
                    Prefab = new ZoneLotBuildingsResultSiteBuildingsItemPrefab { Index = reference.m_Prefab.Index, Version = reference.m_Prefab.Version },
                    BaseY = pose.m_Position.y, UnderConstruction = entities.HasComponent<UnderConstruction>(item),
                    RoadEdge = roadRef, DeclaredZoneType = zone
                });
            }
        }

        private sealed class SiteLimit : Exception
        {
            internal SiteLimit(string code) { Code = code; }
            internal string Code { get; }
        }
    }
}
