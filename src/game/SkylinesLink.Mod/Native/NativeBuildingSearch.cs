using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Mathematics;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Tools;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Row = SkylinesLink.Contracts.BuildingSearchResultV2BuildingsBuildingsItem;
using ScanLimit = SkylinesLink.Mod.Native.NativeSpatialSearch.ScanLimit;
using SearchSystem = Game.Objects.SearchSystem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeBuildingSearch
    {
        internal static BuildingSearchResultV2 Capture(World world, EntityReadQuery query, uint frame)
        {
            if (world.GetExistingSystemManaged<SearchSystem>() is not { } search) return Unavailable("SOURCE_UNAVAILABLE");
            var tree = search.GetStaticSearchTree(readOnly: true, out var writes);
            if (!tree.IsCreated) return Unavailable("SOURCE_UNAVAILABLE");
            if (!writes.IsCompleted) return Unavailable("SOURCE_BUSY");
            writes.Complete();

            var bounds = query.Bounds!.Value;
            var visitor = new BuildingVisitor(world.EntityManager, bounds, query.BuildingType!);
            string? partial;
            try { tree.Iterate(ref visitor); partial = visitor.Incomplete ? "SOURCE_INCOMPLETE" : null; }
            catch (ScanLimit limit) { partial = limit.Code; }
            visitor.Rows.Sort((a, b) => a.Building.Index.CompareTo(b.Building.Index));
            return new BuildingSearchResultV2Buildings {
                Kind = "buildings", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Bounds = new() {
                    Min = new() { X = bounds.Min.X, Y = bounds.Min.Y, Z = bounds.Min.Z },
                    Max = new() { X = bounds.Max.X, Y = bounds.Max.Y, Z = bounds.Max.Z }
                },
                BuildingType = query.BuildingType!, SimulationFrame = frame, Buildings = visitor.Rows, PartialReason = partial
            };
        }

        internal static BuildingSearchResultV2Unavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };

        private struct BuildingVisitor : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
        {
            private readonly EntityManager entities;
            private readonly string buildingType;
            private readonly HashSet<Entity> seen;
            private NativeSpatialSearch search;

            internal List<Row> Rows { get; }
            internal bool Incomplete { get; private set; }

            internal BuildingVisitor(EntityManager entities, EntitySearchBounds bounds, string buildingType)
            {
                this.entities = entities;
                this.buildingType = buildingType;
                search = new NativeSpatialSearch(bounds);
                seen = new HashSet<Entity>();
                Rows = new List<Row>(EntityReadBroker.WindowSize);
                Incomplete = false;
            }

            public bool Intersect(QuadTreeBoundsXZ branch) => search.IntersectBranch(branch.m_Bounds);

            public void Iterate(QuadTreeBoundsXZ indexed, Entity entity)
            {
                var box = indexed.m_Bounds;
                if (!search.IntersectItem(box, out bool valid)) { Incomplete |= !valid; return; }
                if (!NativeEntityRead.Published(entities, entity) || entities.HasComponent<Hidden>(entity) ||
                    !entities.HasComponent<Building>(entity) || !Matches(entity) || !seen.Add(entity)) return;
                if (Rows.Count == EntityReadBroker.WindowSize) throw new ScanLimit("BUILDING_LIMIT");
                Rows.Add(new Row {
                    Building = new() { Index = entity.Index, Version = entity.Version },
                    IndexedBounds = new() {
                        Min = new() { X = box.min.x, Y = box.min.y, Z = box.min.z },
                        Max = new() { X = box.max.x, Y = box.max.y, Z = box.max.z }
                    },
                    Service = buildingType == "service" || entities.HasComponent<CityServiceUpkeep>(entity),
                    Garbage = buildingType == "garbage" || entities.HasComponent<GarbageFacility>(entity),
                    Deathcare = buildingType == "deathcare" || entities.HasComponent<DeathcareFacility>(entity)
                });
            }

            private bool Matches(Entity entity) => buildingType switch
            {
                "any" => true,
                "service" => entities.HasComponent<CityServiceUpkeep>(entity),
                "garbage" => entities.HasComponent<GarbageFacility>(entity),
                "deathcare" => entities.HasComponent<DeathcareFacility>(entity),
                "education" => entities.HasComponent<School>(entity),
                "healthcare" => entities.HasComponent<Hospital>(entity),
                "fireStation" => entities.HasComponent<FireStation>(entity),
                "policeStation" => entities.HasComponent<PoliceStation>(entity),
                "prison" => entities.HasComponent<Prison>(entity),
                "welfare" => entities.HasComponent<WelfareOffice>(entity),
                "post" => entities.HasComponent<PostFacility>(entity),
                "telecom" => entities.HasComponent<TelecomFacility>(entity),
                "park" => entities.HasComponent<Park>(entity),
                _ => false
            };
        }
    }
}
