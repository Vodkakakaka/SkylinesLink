#if SKYLINESLINK_INTEGRATION_PROBE
using System;
using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Mathematics;
using Game.Buildings;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;
using UnderConstruction = Game.Objects.UnderConstruction;

namespace SkylinesLink.Mod.Native
{
    internal static class ScopedZoneApplyProbe
    {
        internal static JObject Run(World scratch, ref EntityCommandBuffer output, bool clear)
        {
            Require(!output.IsCreated);
            var owner = scratch.GetOrCreateSystemManaged<ZoneApplyProbeLookups>();
            var entities = scratch.EntityManager;
            var initial = new[] {
                MakeCell(0, CellFlags.Visible, 30), MakeCell(16, CellFlags.Visible | CellFlags.Roadside, 31),
                MakeCell(9, CellFlags.Visible | CellFlags.Overridden, 32), MakeCell(8, CellFlags.Visible | CellFlags.Occupied, 33),
                MakeCell(12, CellFlags.Visible, 34), MakeCell(13, CellFlags.Visible, 35),
                MakeCell(14, CellFlags.Visible, 36), MakeCell(15, CellFlags.Visible, 37)
            };
            Entity original = CreateOriginal(entities, initial), other = CreateOriginal(entities, initial);
            var selection = FirstRow(entities.GetComponentData<Block>(original), clear);
            var assessment = ReadAssessment(entities, original, selection);
            Require(assessment.CandidateVersion != null && assessment.Cells.Count == 4);

            RejectChanged(() => ScopedZoneApplyJob.PrepareInputs(entities, selection, assessment, new string('0', 64)));
            int selected = clear ? 1 : 0;
            ushort target = clear ? (ushort)0 : (ushort)17;
            var changed = initial[selected];
            changed.m_State |= CellFlags.Occupied;
            var originalCells = entities.GetBuffer<Cell>(original);
            originalCells[selected] = changed;
            RejectChanged(() => ScopedZoneApplyJob.PrepareInputs(entities, selection, assessment, assessment.CandidateVersion!));
            originalCells = entities.GetBuffer<Cell>(original);
            originalCells[selected] = initial[selected];
            using (var staged = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<ScopedZoneApplyJob.Input>() },
                None = new[] { ComponentType.ReadOnly<Deleted>() }, Options = EntityQueryOptions.IncludeDisabledEntities
            })) Require(staged.CalculateEntityCount() == 0);

            // The unrelated preview refers to the same original block.
            Entity foreign = CreateForeignPreview(entities, original, initial.Length);
            var foreignCells = entities.GetBuffer<Cell>(foreign);
            foreignCells[selected] = MakeCell(4, CellFlags.Selected, 0);
            bool overlapsRefused = false;
            try { ScopedZoneApplyJob.PrepareInputs(entities, selection, assessment, assessment.CandidateVersion!); }
            catch (InvalidOperationException error) when (error.Message == "ZONE_PAINT_PREVIEW_CONFLICT") { overlapsRefused = true; }
            Require(overlapsRefused && OriginalUnchanged(entities, original, initial));
            foreignCells = entities.GetBuffer<Cell>(foreign);
            foreignCells[selected] = default;
            var membership = ScopedZoneApplyJob.PrepareInputs(entities, selection, assessment, assessment.CandidateVersion!);
            Require(membership.Count == 1);
            Entity owned = default;
            foreach (var member in membership)
            {
                owned = member.Key;
                Require(member.Value == (original, 1UL << selected));
            }
            var stagedCells = entities.GetBuffer<Cell>(owned, true);
            Require(stagedCells.Length == initial.Length);
            for (int index = 0; index < stagedCells.Length; index++)
                Require(index == selected ? Matches(stagedCells[index], target, CellFlags.Selected, 0)
                    : Matches(stagedCells[index], 0, 0, 0));

            entities.AddComponent<ScopedZoneApplyJob.Input>(foreign);
            entities.AddComponent<Disabled>(foreign);
            output = new EntityCommandBuffer(Allocator.TempJob, PlaybackPolicy.SinglePlayback);
            bool refused = false;
            try { ScopedZoneApplyJob.Prepare(owner, membership, output); }
            catch (InvalidOperationException error) when (error.Message == "ZONE_APPLY_COMMANDS_UNQUALIFIED") { refused = true; }
            Require(refused && OriginalUnchanged(entities, original, initial) && OriginalUnchanged(entities, other, initial));
            entities.RemoveComponent<ScopedZoneApplyJob.Input>(foreign);
            entities.RemoveComponent<Disabled>(foreign);

            // An otherwise valid command set must not paint a second cell.
            using (var wrong = new EntityCommandBuffer(Allocator.TempJob, PlaybackPolicy.SinglePlayback))
            {
                var cells = wrong.SetBuffer<Cell>(original);
                for (int i = 0; i < initial.Length; i++)
                {
                    var cell = initial[i];
                    if (i == selected || i == 4) cell.m_Zone = new ZoneType { m_Index = target };
                    cells.Add(cell);
                }
                wrong.AddComponent<Updated>(original);
                wrong.AddComponent<Deleted>(owned);
                bool mismatched = false;
                try { ScopedZoneApplyJob.VerifyCommands(entities, wrong, membership, target); }
                catch (InvalidOperationException error) when (error.Message == "ZONE_PAINT_BUFFER_MISMATCH") { mismatched = true; }
                Require(mismatched && OriginalUnchanged(entities, original, initial));
            }

            ScopedZoneApplyJob.Prepare(owner, membership, output);
            ScopedZoneApplyJob.VerifyCommands(entities, output, membership, target);
            Require(OriginalUnchanged(entities, original, initial) && OriginalUnchanged(entities, other, initial) &&
                !entities.HasComponent<Deleted>(owned) && !entities.HasComponent<Deleted>(foreign));

            // Playback only inside the fixture's private World.
            output.Playback(entities);
            Require(ScopedZoneApplyJob.CountVerified(entities, selection, assessment) == 1);
            var applied = entities.GetBuffer<Cell>(original, true);
            Require(applied.Length == initial.Length);
            for (int index = 0; index < applied.Length; index++)
                Require(Matches(applied[index], index == selected ? target : initial[index].m_Zone.m_Index,
                    initial[index].m_State, initial[index].m_Height));
            Require(entities.HasComponent<Updated>(original) && entities.HasComponent<Deleted>(owned) &&
                OriginalUnchanged(entities, other, initial) && !entities.HasComponent<Deleted>(foreign) &&
                entities.GetComponentData<Temp>(foreign).m_Original == original &&
                Matches(entities.GetBuffer<Cell>(foreign, true)[2], 4, CellFlags.Selected, 0));
            CheckLotObservation(entities, original);
            CheckBuildingsOnLot(entities);
            return new JObject {
                ["exactMembersRequired"] = true, ["stagedWithoutMutation"] = true, ["onlyIntendedDestinations"] = true,
                ["rejectsUnselectedCellWrite"] = true,
                ["rejectsStaleAndChangedCell"] = true, ["appliedZoneType"] = target, ["unselectedAndOverriddenPreserved"] = true,
                ["originalMarkedForRefresh"] = true, ["foreignPreviewPreserved"] = true, ["overlappingPreviewRefused"] = true,
                ["lotProjectionChecked"] = true, ["lotBuildingsChecked"] = true
            };
        }

        private static void CheckLotObservation(EntityManager entities, Entity block)
        {
            int remaining = 2;
            Require(NativeZoneLots.ObserveBlock(entities, block, ref remaining) is ZoneLotsResultLotsBlocksItemObservationRefreshPending);
            entities.RemoveComponent<Updated>(block);
            entities.AddComponent<ValidArea>(block);
            entities.AddComponent<BuildOrder>(block);
            Require(NativeZoneLots.ObserveBlock(entities, block, ref remaining) is ZoneLotsResultLotsBlocksItemObservationObserved { Lots: { Count: 0 } });
            var buffer = entities.AddBuffer<VacantLot>(block);
            buffer.Add(new VacantLot(new int2(-2, 0), new int2(5, 2), new ZoneType { m_Index = 17 }, 64, LotFlags.CornerLeft));
            buffer.Add(new VacantLot(new int2(0, 1), new int2(3, 1), new ZoneType { m_Index = 17 }, short.MaxValue, 0));
            var result = NativeZoneLots.ObserveBlock(entities, block, ref remaining) as ZoneLotsResultLotsBlocksItemObservationObserved;
            Require(result is { Lots: { Count: 1 }, PartialReason: "SOURCE_INCOMPLETE" } && remaining == 0);
            var lot = result!.Lots[0];
            Require(lot is { Column: -2, Row: 0, WidthCells: 7, DepthCells: 2, ZoneType: 17, CeilingY: 64, CornerLeft: true, CornerRight: false } &&
                math.distance(new float2((float)lot.Corners[0].X, (float)lot.Corners[0].Z),
                    new float2((float)lot.Corners[1].X, (float)lot.Corners[1].Z)) == 56);
            Require(NativeZoneLots.ObserveBlock(entities, block, ref remaining) is ZoneLotsResultLotsBlocksItemObservationObserved
                { Lots: { Count: 0 }, PartialReason: "LOT_LIMIT" });
            var definition = entities.GetComponentData<Block>(block);
            var expected = new int4(-2, 5, 0, 2);
            var zone = new ZoneType { m_Index = 17 };
            Require(NativeZoneLotAssets.FindLot(buffer, definition, expected, zone, out var selected) == null && selected.m_Height == 64);
            Require(NativeZoneLotAssets.FindLot(buffer, definition, expected, new ZoneType { m_Index = 18 }, out _) == "LOT_CHANGED");
            buffer = entities.GetBuffer<VacantLot>(block);
            buffer.Add(selected);
            Require(NativeZoneLotAssets.FindLot(buffer, definition, expected, zone, out _) == "LOT_AMBIGUOUS");
            var size = new int2(7, 2);
            Require(NativeZoneLotAssets.Fits(size, 64, size, 64) && !NativeZoneLotAssets.Fits(new int2(8, 2), 30, size, 64) &&
                !NativeZoneLotAssets.Fits(size, 64.01f, size, 64) && !NativeZoneLotAssets.Fits(size, float.NaN, size, 64));
            var members = new List<Entity> { new Entity { Index = 51, Version = 4 } };
            var zonePrefab = new Entity { Index = 12, Version = 1 };
            var scope = new WorldContextSnapshot("lot-assets-fixture", 1, "ready", null);
            string page = NativeZoneLotAssets.MembershipVersion(scope, block, zonePrefab, expected, 64, true, false, members);
            Require(page != NativeZoneLotAssets.MembershipVersion(scope, block, zonePrefab, expected, 63, true, false, members));
            var reloaded = new WorldContextSnapshot(scope.InstanceId, 2, "ready", null);
            Require(page != NativeZoneLotAssets.MembershipVersion(reloaded, block, zonePrefab, expected, 64, true, false, members));

            using var assets = entities.CreateEntityQuery(
                ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<SpawnableBuildingData>(),
                ComponentType.ReadOnly<BuildingData>(), ComponentType.ReadOnly<ObjectGeometryData>());
            var enabled = AddCandidate(30);
            var disabled = AddCandidate(30);
            _ = AddCandidate(65);
            entities.SetComponentEnabled<PrefabData>(disabled, false);
            var compatible = NativeZoneLotAssets.CollectCompatibleAssets(entities, assets, size, 64);
            Require(compatible.Count == 1 && compatible[0] == enabled);

            Entity AddCandidate(float height)
            {
                var entity = entities.CreateEntity(
                    ComponentType.ReadWrite<PrefabData>(), ComponentType.ReadWrite<SpawnableBuildingData>(),
                    ComponentType.ReadWrite<BuildingData>(), ComponentType.ReadWrite<ObjectGeometryData>());
                entities.SetComponentData(entity, new SpawnableBuildingData { m_Level = 1 });
                entities.SetComponentData(entity, new BuildingData { m_LotSize = size });
                entities.SetComponentData(entity, new ObjectGeometryData { m_Size = new float3(4, height, 4) });
                return entity;
            }
        }

        private static void CheckBuildingsOnLot(EntityManager entities)
        {
            var block = new Block { m_Direction = new float2(0, 1), m_Size = new int2(1, 1) };
            var site = ZoneUtils.CalculateCorners(block);
            var points = new List<ZoneLotBuildingsQueryCornersItem>(4);
            foreach (var point in new[] { site.a, site.b, site.c, site.d })
                points.Add(new ZoneLotBuildingsQueryCornersItem { X = point.x, Z = point.y });
            Require(NativeZoneLotBuildings.MatchesCorners(site, points));
            points[0].X += 1;
            Require(!NativeZoneLotBuildings.MatchesCorners(site, points));

            using var tree = new NativeQuadTree<Entity, QuadTreeBoundsXZ>(1f, Allocator.Temp);
            var prefab = entities.CreateEntity();
            entities.AddComponentData(prefab, new BuildingData { m_LotSize = new int2(1, 1) });
            var building = AddToTree(new float3(0, 13, 0), quaternion.identity);
            entities.AddComponent<UnderConstruction>(building);
            AddToTree(new float3(8, 13, 0), quaternion.identity);
            // Its index bounds overlap the lot but the rotated footprint misses the corner.
            AddToTree(new float3(9, 13, 9), quaternion.RotateY(math.PI / 4));
            var temporary = AddToTree(new float3(0, 13, 0), quaternion.identity);
            entities.AddComponent<Temp>(temporary);

            var (rows, partial) = NativeZoneLotBuildings.ObserveRegisteredBuildings(tree, entities, site);
            Require(partial == null && rows is { Count: 1 } && rows[0].Entity.Index == building.Index &&
                rows[0].BaseY == 13 && rows[0].UnderConstruction && rows[0].RoadEdge == null);
            CheckBuildingInfrastructure(entities, building, temporary);

            Entity AddToTree(float3 position, quaternion rotation)
            {
                var entity = entities.CreateEntity(ComponentType.ReadWrite<Building>(), ComponentType.ReadWrite<Transform>(), ComponentType.ReadWrite<PrefabRef>());
                entities.SetComponentData(entity, new Transform(position, rotation));
                entities.SetComponentData(entity, new PrefabRef { m_Prefab = prefab });
                var extent = new float3(6, 1, 6);
                tree.Add(entity, new QuadTreeBoundsXZ { m_Bounds = new Bounds3(position - extent, position + extent) });
                return entity;
            }
        }

        private static void CheckBuildingInfrastructure(EntityManager entities, Entity building, Entity other)
        {
            Require(NativeBuildingInfrastructure.ReadRoad(entities, building, Entity.Null).State == "NO_STORED_EDGE");
            var edge = entities.CreateEntity();
            entities.AddComponent<Game.Net.Edge>(edge);
            Require(NativeBuildingInfrastructure.ReadRoad(entities, building, edge).State == "BACK_REFERENCE_UNAVAILABLE");
            var links = entities.AddBuffer<ConnectedBuilding>(edge);
            links.Add(new ConnectedBuilding(other));
            Require(NativeBuildingInfrastructure.ReadRoad(entities, building, edge).State == "BACK_REFERENCE_MISSING");
            links.Add(new ConnectedBuilding(building));
            Require(NativeBuildingInfrastructure.ReadRoad(entities, building, edge).State == "LINKED");
            links.Clear();
            for (int i = 0; i < 256; i++) links.Add(new ConnectedBuilding(other));
            links.Add(new ConnectedBuilding(building));
            Require(NativeBuildingInfrastructure.ReadRoad(entities, building, edge).State == "WORK_LIMIT");
            entities.DestroyEntity(edge);
            Require(NativeBuildingInfrastructure.ReadRoad(entities, building, edge).State == "EDGE_UNAVAILABLE");

            Require(NativeBuildingInfrastructure.ReadConsumption(true, true, 0, 0) is
                BuildingInfrastructureResultInfrastructureServicesItemReadingObserved { NativeConnectionFlag: true, Wanted: 0, Fulfilled: 0 });
            Require(NativeBuildingInfrastructure.ReadConsumption(true, false, 15, 6) is
                BuildingInfrastructureResultInfrastructureServicesItemReadingObserved { NativeConnectionFlag: false, Wanted: 15, Fulfilled: 6 });
            Require(NativeBuildingInfrastructure.ReadConsumption(false, false, 0, 0) is
                BuildingInfrastructureResultInfrastructureServicesItemReadingUnavailable { Reason: "NO_CONSUMER" });
            Require(NativeBuildingInfrastructure.ReadConsumption(true, false, 14, -1) is
                BuildingInfrastructureResultInfrastructureServicesItemReadingUnavailable { Reason: "INVALID_QUANTITY" });
        }

        private static ZonePaintSelection FirstRow(Block block, bool clear)
        {
            var start = ZoneUtils.GetCellPosition(block, new int2(0, 0));
            var end = ZoneUtils.GetCellPosition(block, new int2(block.m_Size.x - 1, 0));
            double minX = Math.Min(start.x, end.x) - 1, maxX = Math.Max(start.x, end.x) + 1;
            double minZ = Math.Min(start.z, end.z) - 1, maxZ = Math.Max(start.z, end.z) + 1;
            return ZonePaintSelection.Create(new ZonePaintQuery
            {
                Scope = new ZonePaintQueryScope { InstanceId = "owned-zone-fixture", Generation = "1" },
                Target = clear ? null : new ZonePaintQueryTarget { Id = 17, Prefab = new ZonePaintQueryTargetPrefab { Index = 1, Version = 1 } },
                Points = new List<ZonePaintQueryPointsItem> {
                    new ZonePaintQueryPointsItem { X = minX, Z = minZ }, new ZonePaintQueryPointsItem { X = maxX, Z = minZ },
                    new ZonePaintQueryPointsItem { X = maxX, Z = maxZ }, new ZonePaintQueryPointsItem { X = minX, Z = maxZ }
                }
            }) ?? throw new InvalidOperationException("ZONE_APPLY_FIXTURE_SELECTION");
        }

        private static ZonePaintPreflightV2Assessment ReadAssessment(EntityManager entities, Entity original, ZonePaintSelection selection)
        {
            var result = NativeZoneCells.NewAssessment(selection, 0);
            var block = entities.GetComponentData<Block>(original);
            var cells = entities.GetBuffer<Cell>(original, true);
            for (int index = 0; index < cells.Length; index++)
            {
                int column = index % block.m_Size.x, row = index / block.m_Size.x;
                var center = ZoneUtils.GetCellPosition(block, new int2(column, row));
                if (selection.Contains(center.x, center.z))
                    result.Cells.Add(NativeZoneCells.ObservePaintCell(selection, original, block, cells[index],
                        column, row, center, blockUnavailable: false));
            }
            selection.FinishAssessment(result);
            return result;
        }

        private static Entity CreateOriginal(EntityManager entities, Cell[] initial)
        {
            Entity entity = entities.CreateEntity(ComponentType.ReadWrite<Block>(), ComponentType.ReadWrite<Cell>());
            entities.SetComponentData(entity, new Block { m_Size = new int2(4, 2), m_Direction = new float2(0, 1) });
            var cells = entities.GetBuffer<Cell>(entity);
            foreach (var cell in initial) cells.Add(cell);
            return entity;
        }

        private static Entity CreateForeignPreview(EntityManager entities, Entity original, int length)
        {
            Entity entity = entities.CreateEntity(ComponentType.ReadWrite<Block>(), ComponentType.ReadWrite<Cell>(), ComponentType.ReadWrite<Temp>());
            entities.SetComponentData(entity, entities.GetComponentData<Block>(original));
            entities.SetComponentData(entity, new Temp(original, 0));
            var cells = entities.GetBuffer<Cell>(entity);
            cells.ResizeUninitialized(length);
            for (int index = 0; index < length; index++) cells[index] = default;
            cells[2] = MakeCell(4, CellFlags.Selected, 0);
            return entity;
        }

        private static bool OriginalUnchanged(EntityManager entities, Entity original, Cell[] initial)
        {
            var cells = entities.GetBuffer<Cell>(original, true);
            if (entities.HasComponent<Updated>(original) || cells.Length != initial.Length) return false;
            for (int index = 0; index < cells.Length; index++)
                if (!Matches(cells[index], initial[index].m_Zone.m_Index, initial[index].m_State, initial[index].m_Height)) return false;
            return true;
        }

        private static void RejectChanged(Action prepare)
        {
            try { prepare(); }
            catch (InvalidOperationException error) when (error.Message == "ZONE_PAINT_CANDIDATE_CHANGED") { return; }
            throw new InvalidOperationException("ZONE_APPLY_FIXTURE_ACCEPTED_CHANGED_CANDIDATE");
        }

        private static Cell MakeCell(ushort type, CellFlags state, short height) =>
            new Cell { m_Zone = new ZoneType { m_Index = type }, m_State = state, m_Height = height };
        private static bool Matches(Cell cell, ushort type, CellFlags state, short height) =>
            cell.m_Zone.m_Index == type && cell.m_State == state && cell.m_Height == height;
        private static void Require(bool condition)
        { if (!condition) throw new InvalidOperationException("ZONE_APPLY_FIXTURE_MISMATCH"); }
    }

    [DisableAutoCreation]
    public sealed partial class ZoneApplyProbeLookups : SystemBase
    {
        protected override void OnUpdate() => throw new InvalidOperationException("ZONE_APPLY_FIXTURE_LOOKUPS_ONLY");
    }
}
#endif
