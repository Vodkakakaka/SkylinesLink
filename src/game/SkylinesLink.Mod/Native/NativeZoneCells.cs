using System;
using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.Zones;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using ZoneSearch = Game.Zones.SearchSystem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeZoneCells
    {
        private const int MaximumCells = 64, MaximumNodes = 512, MaximumBlocks = 128;
        private const int ZoneNameUnits = 512;

        internal static ZoneCellsResult Capture(UpdateSystem update, WorldContextSnapshot scope, ZoneCellsQuery query)
        {
            if (ReadSource(update, scope, out var tree, out uint frame) is { } failure)
                return new ZoneCellsResultUnavailable { Kind = "unavailable", Reason = failure };

            var bounds = query.Bounds;
            var result = new ZoneCellsResultCells
            {
                Kind = "cells",
                Scope = new ZoneCellsResultCellsScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                Bounds = new ZoneCellsResultCellsBounds { MinX = bounds.MinX, MinZ = bounds.MinZ, MaxX = bounds.MaxX, MaxZ = bounds.MaxZ },
                SimulationFrame = frame,
                CellSize = (int)ZoneUtils.CELL_SIZE,
                ZoneTypes = new List<ZoneCellsResultCellsZoneTypesItem>(4),
                Cells = new List<ZoneCellsResultCellsCellsItem>(16)
            };
            var visitor = new ZoneVisitor(update.World, (bounds.MinX, bounds.MinZ, bounds.MaxX, bounds.MaxZ), result);
            result.PartialReason = ReadSelection(tree, ref visitor);
            return result;
        }

        internal static ZonePaintPreflightV2 Assess(UpdateSystem update, WorldContextSnapshot scope, ZonePaintSelection selection)
        {
            string? failure = ReadSource(update, scope, out var tree, out uint frame) ?? NativeZoneTypes.CheckPaintTarget(update.World, selection);
            if (failure != null) return new ZonePaintPreflightV2Unavailable { Kind = "unavailable", Reason = failure };
            var result = NewAssessment(selection, frame);
            var visitor = new ZoneVisitor(update.World, (selection.MinX, selection.MinZ, selection.MaxX, selection.MaxZ), null, selection, result);
            result.PartialReason = ReadSelection(tree, ref visitor);
            selection.FinishAssessment(result);
            return result;
        }

        internal static ZonePaintPreflightV2Assessment NewAssessment(ZonePaintSelection selection, uint frame) =>
            new ZonePaintPreflightV2Assessment
            {
                Kind = "assessment",
                Scope = new ZonePaintPreflightV2AssessmentScope { InstanceId = selection.InstanceId, Generation = selection.Generation },
                SimulationFrame = frame, Overwrite = selection.Overwrite,
                Target = selection.TargetId is { } id ? new ZonePaintPreflightV2AssessmentTarget {
                    Id = id, Prefab = new ZonePaintPreflightV2AssessmentTargetPrefab { Index = selection.TargetPrefabIndex, Version = selection.TargetPrefabVersion }
                } : null,
                Cells = new List<ZonePaintPreflightV2AssessmentCellsItem>(16)
            };

        internal static ZonePaintPreflightV2AssessmentCellsItem ObservePaintCell(ZonePaintSelection selection, Entity entity,
            Block block, Cell cell, int column, int row, float3 center, bool blockUnavailable)
        {
            var (before, decision) = PaintDecision(selection, cell, blockUnavailable);
            return new ZonePaintPreflightV2AssessmentCellsItem
            {
                Block = new ZonePaintPreflightV2AssessmentCellsItemBlock { Index = entity.Index, Version = entity.Version },
                Column = column, Row = row, X = center.x, Z = center.z,
                DirectionX = block.m_Direction.x, DirectionZ = block.m_Direction.y, Before = before,
                Decision = decision
            };
        }

        internal static (long? Before, string Decision) PaintDecision(ZonePaintSelection selection, Cell cell, bool blockUnavailable)
        {
            long? before = cell.m_Zone.m_Index == 0 ? null : (long?)cell.m_Zone.m_Index;
            return (before, selection.Decide(before, !blockUnavailable && (cell.m_State & CellFlags.Visible) != 0,
                (cell.m_State & CellFlags.Occupied) != 0, (cell.m_State & CellFlags.Blocked) != 0,
                (cell.m_State & CellFlags.Overridden) != 0, (cell.m_State & CellFlags.Updating) != 0));
        }

        private static string? ReadSelection(NativeQuadTree<Entity, Bounds2> tree, ref ZoneVisitor visitor)
        {
            try { tree.Iterate(ref visitor); }
            catch (CaptureLimit limit) { return limit.Code; }
            return visitor.Incomplete ? "SOURCE_INCOMPLETE" : null;
        }

        private static string? ReadSource(UpdateSystem update, WorldContextSnapshot scope, out NativeQuadTree<Entity, Bounds2> tree, out uint frame)
        {
            tree = default;
            frame = 0;
            var world = update.World;
            if (NativeMenuBindings.ReadyManager(scope) == null || world is not { IsCreated: true } ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update) ||
                world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation ||
                world.GetExistingSystemManaged<ZoneSearch>() is not { } search)
                return "SOURCE_UNAVAILABLE";

            tree = search.GetSearchTree(readOnly: true, out var writers);
            if (!writers.IsCompleted) return "SOURCE_BUSY";
            // Read synchronously on the game thread, after the tree writer completes.
            writers.Complete();
            frame = simulation.frameIndex;
            return tree.IsCreated ? null : "SOURCE_UNAVAILABLE";
        }

        private struct ZoneVisitor : INativeQuadTreeIterator<Entity, Bounds2>
        {
            private readonly EntityManager entities;
            private readonly ZoneSystem? zoneTypes;
            private readonly PrefabSystem? prefabs;
            private readonly (double MinX, double MinZ, double MaxX, double MaxZ) bounds;
            private readonly ZoneCellsResultCells? result;
            private readonly ZonePaintSelection? selection;
            private readonly ZonePaintPreflightV2Assessment? assessment;
            private readonly HashSet<ushort>? seenZones;
            private int nodes, blocks, count, nameUnits;
            internal bool Incomplete { get; private set; }

            internal ZoneVisitor(World world, (double MinX, double MinZ, double MaxX, double MaxZ) bounds,
                ZoneCellsResultCells? result, ZonePaintSelection? selection = null, ZonePaintPreflightV2Assessment? assessment = null)
            {
                entities = world.EntityManager;
                zoneTypes = result == null ? null : world.GetExistingSystemManaged<ZoneSystem>();
                prefabs = result == null ? null : world.GetExistingSystemManaged<PrefabSystem>();
                this.bounds = bounds;
                this.result = result;
                this.selection = selection;
                this.assessment = assessment;
                seenZones = result == null ? null : new HashSet<ushort>();
                nodes = blocks = count = nameUnits = 0;
                Incomplete = false;
            }

            public bool Intersect(Bounds2 bounds)
            {
                if (++nodes > MaximumNodes) throw new CaptureLimit("WORK_LIMIT");
                return Overlaps(bounds);
            }

            public void Iterate(Bounds2 bounds, Entity item)
            {
                if (++blocks > MaximumBlocks) throw new CaptureLimit("WORK_LIMIT");
                if (!Overlaps(bounds)) return;
                if (!entities.Exists(item) || entities.HasComponent<Deleted>(item) || entities.HasComponent<Temp>(item)) return;
                if (!entities.HasComponent<Block>(item) || !entities.HasBuffer<Cell>(item))
                { Incomplete = true; return; }

                var block = entities.GetComponentData<Block>(item);
                var cells = entities.GetBuffer<Cell>(item, isReadOnly: true);
                if (block.m_Size.x < 1 || block.m_Size.x > ZoneUtils.MAX_ZONE_WIDTH ||
                    block.m_Size.y < 1 || block.m_Size.y > ZoneUtils.MAX_ZONE_DEPTH ||
                    cells.Length != block.m_Size.x * block.m_Size.y ||
                    !math.all(math.isfinite(block.m_Direction)) || math.any(math.abs(block.m_Direction) > 1.001f))
                { Incomplete = true; return; }

                bool unavailable = assessment != null && (entities.HasComponent<Hidden>(item) || entities.HasComponent<Disabled>(item));
                for (int i = 0; i < cells.Length; i++)
                {
                    int column = i % block.m_Size.x, row = i / block.m_Size.x;
                    var center = ZoneUtils.GetCellPosition(block, new int2(column, row));
                    if (!math.isfinite(center.x) || !math.isfinite(center.z))
                    { Incomplete = true; continue; }
                    if (selection != null ? !selection.Contains(center.x, center.z) :
                        center.x < this.bounds.MinX || center.x > this.bounds.MaxX ||
                        center.z < this.bounds.MinZ || center.z > this.bounds.MaxZ) continue;
                    if (++count > MaximumCells) throw new CaptureLimit("CELL_LIMIT");

                    var cell = cells[i];
                    if (assessment != null)
                    {
                        assessment.Cells.Add(ObservePaintCell(selection!, item, block, cell, column, row, center, unavailable));
                        continue;
                    }
                    ushort zone = cell.m_Zone.m_Index;
                    long? zoneId = zone == 0 ? null : (long?)zone;
                    bool visible = (cell.m_State & CellFlags.Visible) != 0, occupied = (cell.m_State & CellFlags.Occupied) != 0,
                        blocked = (cell.m_State & CellFlags.Blocked) != 0, overridden = (cell.m_State & CellFlags.Overridden) != 0,
                        updating = (cell.m_State & CellFlags.Updating) != 0;
                    if (zone != 0 && seenZones!.Add(zone)) AddZoneType(cell.m_Zone);
                    result!.Cells.Add(new ZoneCellsResultCellsCellsItem
                    {
                        Block = new ZoneCellsResultCellsCellsItemBlock { Index = item.Index, Version = item.Version },
                        Column = column, Row = row, X = center.x, Z = center.z,
                        DirectionX = block.m_Direction.x, DirectionZ = block.m_Direction.y,
                        ZoneType = zoneId, Visible = visible, Occupied = occupied, Blocked = blocked,
                        Overridden = overridden, Updating = updating
                    });
                }
            }

            private bool Overlaps(Bounds2 candidate) => candidate.max.x >= bounds.MinX && candidate.min.x <= bounds.MaxX &&
                candidate.max.y >= bounds.MinZ && candidate.min.y <= bounds.MaxZ;

            private void AddZoneType(ZoneType zone)
            {
                var types = zoneTypes;
                var catalog = prefabs;
                var fact = NativeTextFact.Read(() => ReadZoneName(types, catalog, zone), 128);
                string? name = fact.Value, reason = fact.Reason;
                if (name != null && name.Length > ZoneNameUnits - nameUnits) { name = null; reason = "NAME_BUDGET"; }
                nameUnits += name?.Length ?? 0;
                result!.ZoneTypes.Add(new ZoneCellsResultCellsZoneTypesItem { Id = zone.m_Index, Name = name, NameReason = reason });
            }

            private static string? ReadZoneName(ZoneSystem? zoneTypes, PrefabSystem? prefabs, ZoneType zone)
            {
                var entity = zoneTypes?.GetPrefab(zone) ?? Entity.Null;
                if (entity == Entity.Null || prefabs == null || !prefabs.TryGetPrefab<ZonePrefab>(entity, out var prefab)) return null;
                return prefab?.name;
            }
        }

        private sealed class CaptureLimit : Exception
        {
            internal CaptureLimit(string code) { Code = code; }
            internal string Code { get; }
        }
    }
}
