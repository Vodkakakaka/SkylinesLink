using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Colossal.Entities;
using Game;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Zones;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using Preview = SkylinesLink.Contracts.RoadZoningPreflightResultV4ZoningPreflight;
using Entrance = SkylinesLink.Contracts.RoadZoningPreflightResultV4ZoningPreflightEntrancesSampleItem;

namespace SkylinesLink.Mod.Native
{
    internal static partial class NativeRoadZoningPreflight
    {
        private const CompositionFlags.Side Disabled = CompositionFlags.Side.ZonesDisabled;
        private const int MaximumBlocks = 64;
        private const int OccupiedSampleSize = 8;

        internal static RoadZoningPreflightResultV4 Capture(UpdateSystem update, WorldContextSnapshot scope, Entity entity,
            EntityReadQuery query, uint frame, NativeRoadDefinition roadDefinitions) =>
            Capture(update, scope, entity, query.ZoningSides!, frame, roadDefinitions, out _, null);

        internal static RoadZoningPreflightResultV4 Capture(UpdateSystem update, WorldContextSnapshot scope, Entity entity,
            string requestedSides, uint frame, NativeRoadDefinition roadDefinitions, out int? settledNetAmount,
            Func<RoadZoningPreflightResultV4, Site, Action, string?>? authorize)
        {
            settledNetAmount = null;
            var world = update.World;
            var entities = world.EntityManager;
            if (!NativeEntityRead.Published(entities, entity) || !entities.HasComponent<Road>(entity) || !entities.TryGetComponent<Edge>(entity, out var edge))
                return Unavailable("NOT_ROAD");
            if (entities.HasComponent<Updated>(entity)) return Unavailable("REFRESH_PENDING");
            if (edge.m_Start == edge.m_End || !NativeEntityRead.Published(entities, edge.m_Start) ||
                !NativeEntityRead.Published(entities, edge.m_End) || !entities.HasComponent<Node>(edge.m_Start) ||
                !entities.HasComponent<Node>(edge.m_End)) return Unavailable("EDGE_DIRECTION_UNAVAILABLE");
            if (!entities.TryGetComponent<PrefabRef>(entity, out var prefab) ||
                !entities.TryGetComponent<NetData>(prefab.m_Prefab, out var roadAsset)) return Unavailable("SOURCE_UNAVAILABLE");

            entities.TryGetComponent<Upgraded>(entity, out var existing);
            var current = NativeEntityRead.ReadZoningToggle(roadAsset.m_SideFlagMask, existing.m_Flags);
            if (!current.SupportedByAsset) return Unavailable("ASSET_TOGGLE_UNSUPPORTED");
            var desired = WithZoningSides(existing.m_Flags, requestedSides);
            var delta = desired ^ existing.m_Flags;
            bool unchanged = delta == default;
            int? netAmount = unchanged ? 0 : null;
            var left = new SideImpact();
            var right = new SideImpact();
            string? candidateVersion = null;
            string? definitionReason = null;
            RoadZoningPreflightResultV4ZoningPreflightEntrances? entrances = null;
            if (!unchanged)
            {
                if (NativeZoneLots.SourceFailure(update, scope, out frame) is { } failure) return Unavailable(failure);
                if (!TryReadDirection(entities, entity, out var chord, out var normal))
                    return Unavailable("EDGE_DIRECTION_UNAVAILABLE");
                bool? leftHandTraffic = world.GetExistingSystemManaged<CityConfigurationSystem>()?.leftHandTraffic;
                if (!entities.TryGetBuffer<SubBlock>(entity, true, out var blocks)) return Unavailable("ZONE_BLOCKS_UNAVAILABLE");
                if (blocks.Length > MaximumBlocks) return Unavailable("WORK_LIMIT");
                using var bytes = new MemoryStream(1024);
                using var evidence = new BinaryWriter(bytes);
                RoadZoningEvidence.WriteRequest(evidence, scope, entity, edge, prefab.m_Prefab, requestedSides);
                evidence.Write(chord.x);
                evidence.Write(chord.y);
                evidence.Write(leftHandTraffic.HasValue);
                if (leftHandTraffic.HasValue) evidence.Write(leftHandTraffic.Value);

                var blockIds = new Entity[blocks.Length];
                var baseline = authorize == null ? null : new Dictionary<Entity, BlockBefore>(blocks.Length);
                for (int i = 0; i < blockIds.Length; i++) blockIds[i] = blocks[i].m_SubBlock;
                Array.Sort(blockIds, RoadZoningEvidence.CompareEntity);
                evidence.Write(blockIds.Length);
                for (int i = 0; i < blockIds.Length; i++)
                {
                    var block = blockIds[i];
                    if ((i > 0 && blockIds[i - 1] == block) || NativeZoneLots.RoadEdge(entities, block) != entity)
                        return Unavailable("ZONE_BLOCKS_UNAVAILABLE");
                    if (NativeZoneLots.ReadBlock(entities, block, out var currentBlock, out var cells) is { } blockFailure)
                        return Unavailable(blockFailure);
                    bool? side = UsesLeftSlot(normal, currentBlock.m_Direction, leftHandTraffic);
                    if (side is not bool leftSide) return Unavailable("ZONE_BLOCK_SIDE_UNAVAILABLE");
                    bool affected = (leftSide ? delta.m_Left : delta.m_Right) != 0;
                    RoadZoningEvidence.WriteEntity(evidence, block);
                    evidence.Write(leftSide);
                    evidence.Write(affected);
                    if (!affected)
                    {
                        baseline?.Add(block, new BlockBefore(leftSide, currentBlock, 0));
                        continue;
                    }
                    RoadZoningEvidence.WriteBlock(evidence, currentBlock, entities.GetComponentData<ValidArea>(block),
                        entities.GetComponentData<Game.Zones.BuildOrder>(block), cells.Length);
                    ref var impact = ref (leftSide ? ref left : ref right);
                    if (!impact.Read(block, cells, evidence, out ulong blocked)) return Unavailable("LOT_REFRESH_PENDING");
                    baseline?.Add(block, new BlockBefore(leftSide, currentBlock, blocked));
                }

                if (ReadEntrances(entities, entity, out var registered) is { } entranceFailure) return Unavailable(entranceFailure);
                evidence.Write(registered.Length);
                var sample = new List<Entrance>(Math.Min(registered.Length, EntityReadBroker.WindowSize));
                foreach (var entrance in registered)
                {
                    RoadZoningEvidence.WriteEntrance(evidence, entrance.Building, entrance.Position);
                    if (sample.Count < EntityReadBroker.WindowSize)
                        sample.Add(new Entrance { Index = entrance.Building.Index, Version = entrance.Building.Version });
                }
                entrances = new() { ConnectedBuildingCount = registered.Length, Sample = sample };
                var topology = RoadInteriorTopology.Read(entities, entity, edge);
                if (topology == null) definitionReason = "ZONING_INTERIOR_CONNECTIONS_UNCONFIRMED";
                else
                {
                    topology.WriteEvidence(evidence);
                    definitionReason = roadDefinitions.CheckZoningUpgrade(scope, topology, prefab.m_Prefab, existing.m_Flags, desired,
                        evidence, out netAmount, out settledNetAmount,
                        authorize == null ? null : write => authorize(CreatePreview(candidateVersion ??= Version()),
                            new Site(topology, prefab.m_Prefab, existing.m_Flags, desired, chord, leftHandTraffic, baseline!, registered), write));
                }
                if (definitionReason == null) candidateVersion ??= Version();

                string Version()
                {
                    evidence.Write(netAmount ?? throw new InvalidOperationException("Zoning candidate has no native price."));
                    return RoadZoningEvidence.Compute(bytes);
                }
            }

            return CreatePreview(definitionReason == null ? candidateVersion : null);

            Preview CreatePreview(string? version) => new() {
                Kind = "zoningPreflight", Scope = new() { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString(CultureInfo.InvariantCulture) },
                Edge = new() { Index = entity.Index, Version = entity.Version }, SimulationFrame = frame,
                StartNode = new() { Index = edge.m_Start.Index, Version = edge.m_Start.Version },
                EndNode = new() { Index = edge.m_End.Index, Version = edge.m_End.Version },
                CurrentEnabledSides = current.EnabledSides, RequestedEnabledSides = requestedSides,
                CandidateVersion = version, NetAmount = netAmount,
                NativeDefinition = new() { State = unchanged ? "unchanged" : definitionReason == null ? "prepared" : "unavailable", Reason = definitionReason },
                Left = new() { BlockCount = left.BlockCount, CellCount = left.CellCount, OccupiedCellCount = left.OccupiedCellCount,
                    OccupiedBlockSample = left.Sample?.ConvertAll(block => new RoadZoningPreflightResultV4ZoningPreflightLeftOccupiedBlockSampleItem {
                        Index = block.Index, Version = block.Version }) ?? new(0) },
                Right = new() { BlockCount = right.BlockCount, CellCount = right.CellCount, OccupiedCellCount = right.OccupiedCellCount,
                    OccupiedBlockSample = right.Sample?.ConvertAll(block => new RoadZoningPreflightResultV4ZoningPreflightRightOccupiedBlockSampleItem {
                        Index = block.Index, Version = block.Version }) ?? new(0) },
                Entrances = entrances
            };
        }

        internal static CompositionFlags WithZoningSides(CompositionFlags current, string requested)
        {
            (bool left, bool right) = requested switch {
                "both" => (true, true), "left" => (true, false), "right" => (false, true),
                "neither" => (false, false), _ => throw new ArgumentException("Invalid zoning sides.", nameof(requested))
            };
            current.m_Left = left ? current.m_Left & ~Disabled : current.m_Left | Disabled;
            current.m_Right = right ? current.m_Right & ~Disabled : current.m_Right | Disabled;
            return current;
        }

        internal static bool? UsesLeftSlot(float2 normal, float2 blockDirection, bool? leftHandTraffic)
        {
            // ZoneToggleJob classifies by the road's chord, including the junction fallback.
            float side = math.dot(normal, blockDirection);
            return side > 0.01f ? true : side < -0.01f ? false : leftHandTraffic;
        }

        private static bool TryReadDirection(EntityManager entities, Entity edge, out float2 chord, out float2 normal)
        {
            chord = normal = default;
            if (!entities.TryGetComponent<EdgeGeometry>(edge, out var geometry)) return false;
            var start = (geometry.m_Start.m_Left.a + geometry.m_Start.m_Right.a) * 0.5f;
            var end = (geometry.m_End.m_Left.d + geometry.m_End.m_Right.d) * 0.5f;
            chord = end.xz - start.xz;
            if (!math.all(math.isfinite(chord)) || !math.any(chord)) return false;
            normal = math.normalize(new float2(chord.y, -chord.x));
            return math.all(math.isfinite(normal));
        }

        private static string? ReadEntrances(EntityManager entities, Entity edge, out RegisteredEntrance[] entrances)
        {
            entrances = Array.Empty<RegisteredEntrance>();
            using var types = entities.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<ConnectedBuilding>());
            var writer = types.GetDependency();
            if (!writer.IsCompleted) return "SOURCE_BUSY";
            writer.Complete();

            if (!entities.TryGetBuffer<ConnectedBuilding>(edge, true, out var buildings) || buildings.Length == 0) return null;
            if (buildings.Length > NativeBuildingInfrastructure.RoadBackReferenceLimit) return "WORK_LIMIT";
            var connected = new RegisteredEntrance[buildings.Length];
            for (int i = 0; i < connected.Length; i++)
            {
                var building = buildings[i].m_Building;
                if (!NativeEntityRead.Published(entities, building) ||
                    !entities.TryGetComponent<Building>(building, out var registered) || registered.m_RoadEdge != edge ||
                    !math.isfinite(registered.m_CurvePosition) || entities.HasComponent<RoadConnectionUpdated>(building))
                    return "ENTRANCE_SOURCE_UNAVAILABLE";
                connected[i] = new RegisteredEntrance(building, registered.m_CurvePosition);
            }
            Array.Sort(connected, (a, b) => RoadZoningEvidence.CompareEntity(a.Building, b.Building));
            for (int i = 1; i < connected.Length; i++)
                if (connected[i - 1].Building == connected[i].Building) return "ENTRANCE_SOURCE_UNAVAILABLE";
            entrances = connected;
            return null;
        }

        private struct SideImpact
        {
            internal int BlockCount, CellCount, OccupiedCellCount;
            internal List<Entity>? Sample;

            internal bool Read(Entity entity, DynamicBuffer<Cell> cells, BinaryWriter evidence, out ulong blocked)
            {
                blocked = 0;
                int occupied = 0;
                for (int i = 0; i < cells.Length; i++)
                {
                    var cell = cells[i];
                    var flags = cell.m_State;
                    if ((flags & CellFlags.Updating) != 0) return false;
                    RoadZoningEvidence.WriteCell(evidence, cell);
                    if ((flags & CellFlags.Blocked) != 0) blocked |= 1UL << i;
                    if ((flags & CellFlags.Occupied) != 0) occupied++;
                }
                BlockCount++;
                CellCount += cells.Length;
                OccupiedCellCount += occupied;
                if (occupied > 0)
                {
                    Sample ??= new(OccupiedSampleSize);
                    if (Sample.Count < OccupiedSampleSize) Sample.Add(entity);
                }
                return true;
            }
        }

        internal static RoadZoningPreflightResultV4Unavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
