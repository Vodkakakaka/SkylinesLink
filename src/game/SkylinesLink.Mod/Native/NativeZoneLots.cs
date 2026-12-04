using System.Collections.Generic;
using Game;
using Game.Common;
using Game.Simulation;
using Game.Tools;
using Game.Zones;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using Lot = SkylinesLink.Contracts.ZoneLotsResultLotsBlocksItemObservationObservedLotsItem;
using Point = SkylinesLink.Contracts.ZoneLotsResultLotsBlocksItemObservationObservedLotsItemCornersItem;
using Edge = Game.Net.Edge;
using ZoneUpdates = Game.Zones.UpdateCollectSystem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeZoneLots
    {
        internal static ZoneLotsResult Capture(UpdateSystem update, WorldContextSnapshot scope, ZoneLotsQuery query)
        {
            if (SourceFailure(update, scope, out uint frame) is { } failure)
                return new ZoneLotsResultUnavailable { Kind = "unavailable", Reason = failure };

            int remaining = ZoneReadBroker.MaximumLots;
            var entities = update.World.EntityManager;
            var rows = new List<ZoneLotsResultLotsBlocksItem>(query.Blocks.Count);
            foreach (var requested in query.Blocks)
            {
                var block = new Entity { Index = (int)requested.Index, Version = (int)requested.Version };
                rows.Add(new ZoneLotsResultLotsBlocksItem {
                    Block = new ZoneLotsResultLotsBlocksItemBlock { Index = requested.Index, Version = requested.Version },
                    Observation = ObserveBlock(entities, block, ref remaining)
                });
            }
            return new ZoneLotsResultLots {
                Kind = "lots", Scope = new ZoneLotsResultLotsScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                SimulationFrame = frame, Blocks = rows
            };
        }

        internal static string? SourceFailure(UpdateSystem update, WorldContextSnapshot scope, out uint frame)
        {
            frame = 0;
            if (NativeMenuBindings.ReadyManager(scope) == null || update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update) ||
                world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation ||
                world.GetExistingSystemManaged<CellCheckSystem>() is not { Enabled: true } ||
                world.GetExistingSystemManaged<ZoneUpdates>() is not { } updates ||
                world.GetExistingSystemManaged<ModificationBarrier5>() is not { } barrier) return "SOURCE_UNAVAILABLE";

            // The final bounds writer depends on the lot job. Buffer adds and
            // removals belong to the same native phase and are visible after Barrier5.
            _ = updates.GetUpdatedBounds(readOnly: true, out var writer);
            if (!writer.IsCompleted || !NativeEndFrame.QueueEmpty(barrier)) return "SOURCE_BUSY";
            writer.Complete();
            frame = simulation.frameIndex;
            return null;
        }

        internal static string? BlockFailure(EntityManager entities, Entity entity, out Block block)
        {
            if (ReadBlock(entities, entity, out block, out var cells) is { } failure) return failure;
            for (int i = 0; i < cells.Length; i++)
                if ((cells[i].m_State & CellFlags.Updating) != 0) return "LOT_REFRESH_PENDING";
            return null;
        }

        internal static string? ReadBlock(EntityManager entities, Entity entity, out Block block, out DynamicBuffer<Cell> cells)
        {
            block = default;
            cells = default;
            if (!entities.Exists(entity) || entities.HasComponent<Deleted>(entity) || entities.HasComponent<Temp>(entity) ||
                entities.HasComponent<Hidden>(entity) || entities.HasComponent<Disabled>(entity) || !entities.HasComponent<Block>(entity))
                return "BLOCK_UNAVAILABLE";
            if (entities.HasComponent<Updated>(entity)) return "LOT_REFRESH_PENDING";
            block = entities.GetComponentData<Block>(entity);
            if (!entities.HasComponent<ValidArea>(entity) || !entities.HasComponent<BuildOrder>(entity) || !entities.HasBuffer<Cell>(entity) ||
                block.m_Size.x is < 1 or > ZoneUtils.MAX_ZONE_WIDTH || block.m_Size.y is < 1 or > ZoneUtils.MAX_ZONE_DEPTH ||
                !math.all(math.isfinite(block.m_Position)) || !(math.lengthsq(block.m_Direction) is > 0.999f and < 1.001f))
                return "BLOCK_DATA_INCOMPLETE";

            cells = entities.GetBuffer<Cell>(entity, true);
            return cells.Length != block.m_Size.x * block.m_Size.y ? "BLOCK_DATA_INCOMPLETE" : null;
        }

        internal static Entity RoadEdge(EntityManager entities, Entity entity)
        {
            var road = entities.HasComponent<Owner>(entity) ? entities.GetComponentData<Owner>(entity).m_Owner : Entity.Null;
            return road.Index > 0 && road.Version > 0 && entities.Exists(road) && entities.HasComponent<Edge>(road) &&
                !entities.HasComponent<Temp>(road) && !entities.HasComponent<Deleted>(road) ? road : Entity.Null;
        }

        internal static ZoneLotsResultLotsBlocksItemObservation ObserveBlock(EntityManager entities, Entity entity, ref int remaining)
        {
            if (BlockFailure(entities, entity, out var block) is { } failure)
                return failure == "LOT_REFRESH_PENDING" ? Pending() : Unavailable(failure);
            var road = RoadEdge(entities, entity);
            var observed = new ZoneLotsResultLotsBlocksItemObservationObserved { Kind = "observed", Lots = new List<Lot>() };
            if (road != Entity.Null)
                observed.RoadEdge = new ZoneLotsResultLotsBlocksItemObservationObservedRoadEdge { Index = road.Index, Version = road.Version };

            // The native producer removes this buffer when the block has no candidates.
            if (!entities.HasBuffer<VacantLot>(entity)) return observed;
            var lots = entities.GetBuffer<VacantLot>(entity, true);
            // Only the bounded prefix is inspected, even if a mod extended the buffer.
            int count = math.min(lots.Length, remaining);
            observed.Lots.Capacity = count;
            for (int i = 0; i < count; i++)
            {
                if (Project(block, lots[i]) is not { } lot)
                { observed.PartialReason = "SOURCE_INCOMPLETE"; continue; }
                observed.Lots.Add(lot);
            }
            remaining -= count;
            if (count < lots.Length) observed.PartialReason = "LOT_LIMIT";
            return observed;
        }

        private static Lot? Project(Block block, VacantLot lot)
        {
            var area = lot.m_Area;
            if (!ValidLotArea(block, lot)) return null;
            var corners = ZoneUtils.CalculateCorners(block, new ValidArea { m_Area = area });
            if (!InRange(corners.a) || !InRange(corners.b) || !InRange(corners.c) || !InRange(corners.d)) return null;
            return new Lot {
                Column = area.x, Row = area.z, WidthCells = area.y - area.x, DepthCells = area.w - area.z,
                ZoneType = lot.m_Type.m_Index, Corners = new List<Point>(4) { PointAt(corners.a), PointAt(corners.b), PointAt(corners.c), PointAt(corners.d) },
                CeilingY = lot.m_Height == short.MaxValue ? null : (long?)lot.m_Height,
                CornerLeft = (lot.m_Flags & LotFlags.CornerLeft) != 0, CornerRight = (lot.m_Flags & LotFlags.CornerRight) != 0
            };
        }

        internal static bool ValidLotArea(Block block, VacantLot lot)
        {
            var area = lot.m_Area;
            // Lot generation can extend by six cells into neighbouring blocks.
            return area.x >= -6 && area.y <= block.m_Size.x + 6 && area.z >= 0 && area.w <= block.m_Size.y + 6 &&
                area.x < area.y && area.z < area.w && lot.m_Type.m_Index != 0;
        }

        private static Point PointAt(float2 point) => new Point { X = point.x, Z = point.y };
        private static bool InRange(float2 point) => math.all(math.abs(point) <= 1_000_000f);
        private static ZoneLotsResultLotsBlocksItemObservation Pending() =>
            new ZoneLotsResultLotsBlocksItemObservationRefreshPending { Kind = "refreshPending" };
        private static ZoneLotsResultLotsBlocksItemObservation Unavailable(string reason) =>
            new ZoneLotsResultLotsBlocksItemObservationUnavailable { Kind = "unavailable", Reason = reason };
    }
}
