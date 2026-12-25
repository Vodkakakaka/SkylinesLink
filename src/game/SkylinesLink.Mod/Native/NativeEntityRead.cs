using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using CompositionFlags = Game.Prefabs.CompositionFlags;
using LaneFlags = Game.Prefabs.LaneFlags;
using NetLaneData = Game.Prefabs.NetLaneData;
using NetCompositionData = Game.Prefabs.NetCompositionData;
using NetData = Game.Prefabs.NetData;
using PathMethod = Game.Pathfind.PathMethod;
using PathNode = Game.Pathfind.PathNode;
using PrefabRef = Game.Prefabs.PrefabRef;
using SubBlock = Game.Zones.SubBlock;
using ZoneCurvePosition = Game.Zones.CurvePosition;
using ZoneWindow = SkylinesLink.Contracts.NetworkEdgeResultV4EdgeZoneBlockWindow;
using ZoneEntry = SkylinesLink.Contracts.NetworkEdgeResultV4EdgeZoneBlockWindowEntriesItem;
using ZoneToggle = SkylinesLink.Contracts.NetworkEdgeResultV4EdgeZoneBlockWindowZoningToggle;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeEntityRead
    {
        private static readonly (PathMethod Mask, string Name)[] PathMethods =
        {
            (PathMethod.Pedestrian, "pedestrian"), (PathMethod.Road, "road"), (PathMethod.Parking, "parking"),
            (PathMethod.PublicTransportDay, "publicTransportDay"), (PathMethod.Track, "track"), (PathMethod.Taxi, "taxi"),
            (PathMethod.CargoTransport, "cargoTransport"), (PathMethod.CargoLoading, "cargoLoading"), (PathMethod.Flying, "flying"),
            (PathMethod.PublicTransportNight, "publicTransportNight"), (PathMethod.Boarding, "boarding"), (PathMethod.Offroad, "offroad"),
            (PathMethod.SpecialParking, "specialParking"), (PathMethod.MediumRoad, "mediumRoad"),
            (PathMethod.Bicycle, "bicycle"), (PathMethod.BicycleParking, "bicycleParking")
        };
        private static readonly (CarLaneFlags Mask, string Name)[] RoadMovements =
        {
            (CarLaneFlags.Forward, "forward"), (CarLaneFlags.TurnLeft, "left"), (CarLaneFlags.TurnRight, "right"),
            (CarLaneFlags.GentleTurnLeft, "gentleLeft"), (CarLaneFlags.GentleTurnRight, "gentleRight"),
            (CarLaneFlags.UTurnLeft, "uTurnLeft"), (CarLaneFlags.UTurnRight, "uTurnRight")
        };

        internal static List<T> ReadPage<T>(EntityManager entities, EntityQuery directory, int offset, int length,
            Func<Entity, int, T> readEntry)
        {
            var entries = new List<T>(length);
            ScanPage(entities, directory, offset, length, (entity, slot) => {
                entries.Add(readEntry(entity, slot));
                return true;
            });
            return entries;
        }

        internal static int ScanPage(EntityManager entities, EntityQuery directory, int offset, int length,
            Func<Entity, int, bool> visit)
        {
            if (length == 0) return 0;
            using var chunks = directory.ToArchetypeChunkArray(Allocator.Temp);
            var entityType = entities.GetEntityTypeHandle();
            int skip = offset, scanned = 0;
            foreach (var chunk in chunks)
            {
                if (skip >= chunk.Count)
                {
                    skip -= chunk.Count;
                    continue;
                }
                var chunkEntities = chunk.GetNativeArray(entityType);
                for (int i = skip; i < chunkEntities.Length && scanned < length; i++)
                {
                    bool more = visit(chunkEntities[i], offset + scanned);
                    ++scanned;
                    if (!more) return scanned;
                }
                if (scanned == length) break;
                skip = 0;
            }
            return scanned;
        }

        internal static EntityReadCapture Capture(UpdateSystem update, WorldContextSnapshot scope, EntityReadQuery query,
            NativeRoadDefinition roadDefinitions, NativeModActions modActions)
        {
            var manager = NativeMenuBindings.ReadyManager(scope);
            var world = update.World;
            if (manager == null || world == null || !world.IsCreated ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update))
                return Unavailable("SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            var entity = new Entity { Index = query.Index, Version = query.Version };
            if (query.Kind == EntityReadKind.NetworkAsset)
                return new EntityReadCapture(scope, NativeNetworkAsset.Read(world, entity, query));
            if (query.Kind == EntityReadKind.ModInspection)
                return modActions.Read(world, scope, query.Inspection!);
            if (query.Kind == EntityReadKind.ActiveMods)
                return new EntityReadCapture(scope, NativeActiveMods.Capture(query));
            if (query.Kind == EntityReadKind.AssetSearch)
                return new EntityReadCapture(scope, NativeAssetSearch.Capture(world, query));
            if (query.Kind == EntityReadKind.PlacementAssetResolve)
                return new EntityReadCapture(scope, NativePlacementAssets.Resolve(world, query));
            if (world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation)
                return Unavailable("SOURCE_UNAVAILABLE");
            if (query.Kind == EntityReadKind.NetworkEdgeSearch)
                return new EntityReadCapture(scope, NativeNetworkSearch.Capture(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.BuildingSearch)
                return new EntityReadCapture(scope, NativeBuildingSearch.Capture(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.DistrictList)
                return new EntityReadCapture(scope, NativeDistrictDirectory.Capture(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.TransportLineList)
                return new EntityReadCapture(scope, NativeTransportLines.Capture(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.TransportLineModes)
                return new EntityReadCapture(scope, NativeTransportLines.CaptureModes(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.TransportRoutePreflight)
                return new EntityReadCapture(scope, NativeTransportRoutePreflight.Capture(entities, entity, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.TransportOutside)
                return new EntityReadCapture(scope, NativeTransportOutside.Capture(entities, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.TransportStops)
                return new EntityReadCapture(scope, NativeTransportStops.Capture(entities, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.TransportTaxiStands)
                return new EntityReadCapture(scope, NativeTaxiStands.Capture(entities, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.CityDemographics)
                return new EntityReadCapture(scope, NativeCityDemographics.Capture(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.CityPolicies)
                return new EntityReadCapture(scope, NativeCityPolicies.Capture(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.EconomyBudget)
                return new EntityReadCapture(scope, NativeEconomyBudget.Capture(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.EconomyLoan)
                return new EntityReadCapture(scope, NativeEconomyLoan.Capture(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.EconomyServices)
                return new EntityReadCapture(scope, NativeEconomyServices.Capture(world, query, entity, simulation.frameIndex));
            if (query.Kind == EntityReadKind.EconomyTaxes)
                return new EntityReadCapture(scope, NativeEconomyTaxes.Capture(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.UtilityOverview)
                return new EntityReadCapture(scope, NativeUtilityOverview.Capture(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.UtilityOutside)
                return new EntityReadCapture(scope, NativeUtilityOutside.Capture(world, query, simulation.frameIndex));
            if (query.Kind == EntityReadKind.IndustryResources)
                return new EntityReadCapture(scope, NativeIndustryResources.Capture(world, query, simulation.frameIndex));
            if (!Published(entities, entity)) return Unavailable("ENTITY_UNAVAILABLE");

            uint frame = simulation.frameIndex;
            return query.Kind switch
            {
                EntityReadKind.TransportLineWaypoints => new EntityReadCapture(scope, NativeTransportLines.CaptureWaypoints(entities, entity, query, frame)),
                EntityReadKind.TransportLineSegments => new EntityReadCapture(scope, NativeTransportLines.CaptureSegments(entities, entity, query, frame)),
                EntityReadKind.TransportSegmentPath => new EntityReadCapture(scope, NativeTransportLines.CaptureSegmentPath(entities, entity, query, frame)),
                EntityReadKind.TransportStopLines => new EntityReadCapture(scope, NativeTransportLines.CaptureStopLines(entities, entity, query, frame)),
                EntityReadKind.TransportLineVehicles => new EntityReadCapture(scope, NativeTransportVehicles.Capture(world, entity, query, frame)),
                EntityReadKind.TransportLineVehicleOptions => new EntityReadCapture(scope, NativeTransportVehicleOptions.Capture(update, world, entity, query, frame)),
                EntityReadKind.TransportLineSettings => new EntityReadCapture(scope, NativeTransportLineSettings.Capture(world, entity, query, frame)),
                EntityReadKind.Node => entities.HasComponent<Node>(entity)
                    ? new EntityReadCapture(scope, ReadNode(entities, entity, query, frame))
                    : Unavailable("NOT_NETWORK_NODE"),
                EntityReadKind.Lane => entities.HasComponent<Lane>(entity)
                    ? new EntityReadCapture(scope, ReadLane(entities, entity, query, frame))
                    : Unavailable("NOT_NETWORK_LANE"),
                EntityReadKind.RoadParking or EntityReadKind.FacilityParking => new EntityReadCapture(scope, NativeParkingFees.Read(entities, entity, query, frame)),
                EntityReadKind.UtilityEdge => new EntityReadCapture(scope, NativeUtilityEdge.Capture(entities, entity, query, frame)),
                EntityReadKind.UtilityFacility => new EntityReadCapture(scope, NativeUtilityFacility.Capture(entities, entity, query, frame)),
                EntityReadKind.IndustryCompany => new EntityReadCapture(scope, NativeIndustryCompany.Capture(entities, entity, query, frame)),
                EntityReadKind.IndustrySupply => new EntityReadCapture(scope, NativeIndustrySupply.Capture(entities, entity, query, frame)),
                EntityReadKind.BuildingInfrastructure => new EntityReadCapture(scope, NativeBuildingInfrastructure.Capture(entities, entity, query, frame)),
                EntityReadKind.BuildingServiceStatus => new EntityReadCapture(scope, NativeBuildingServiceStatus.Capture(world, entity, query, frame)),
                EntityReadKind.BuildingServiceDistricts => new EntityReadCapture(scope, NativeServiceDistricts.Capture(entities, entity, query, frame)),
                EntityReadKind.BuildingGarbageTransfers => new EntityReadCapture(scope, NativeGarbageTransfers.Capture(entities, entity, query, frame)),
                EntityReadKind.BuildingUpgrades => new EntityReadCapture(scope, NativeBuildingUpgrades.Capture(world, entity, query, frame)),
                EntityReadKind.BuildingUpgradePreflight => new EntityReadCapture(scope, NativeBuildingUpgrades.Preflight(world, entity, query, frame)),
                EntityReadKind.RoadZoningPreflight => new EntityReadCapture(scope,
                    NativeRoadZoningPreflight.Capture(update, scope, entity, query, frame, roadDefinitions)),
                EntityReadKind.Workplace => new EntityReadCapture(scope, NativeWorkplaceRead.Capture(entities, entity, query, frame)),
                _ => entities.HasComponent<Edge>(entity)
                    ? new EntityReadCapture(scope, ReadEdge(update, scope, entity, query, frame))
                    : Unavailable("NOT_NETWORK_EDGE")
            };

            EntityReadCapture Unavailable(string reason) => query.Kind switch
            {
                EntityReadKind.Node => new EntityReadCapture(scope, new NetworkNodeResultV3Unavailable { Kind = "unavailable", Reason = reason }),
                EntityReadKind.Lane => new EntityReadCapture(scope, new NetworkLaneResultUnavailable { Kind = "unavailable", Reason = reason }),
                EntityReadKind.BuildingInfrastructure => new EntityReadCapture(scope, new BuildingInfrastructureResultUnavailable { Kind = "unavailable", Reason = reason }),
                EntityReadKind.BuildingServiceStatus => new EntityReadCapture(scope, NativeBuildingServiceStatus.Unavailable(reason)),
                EntityReadKind.BuildingServiceDistricts => new EntityReadCapture(scope, NativeServiceDistricts.Unavailable(reason)),
                EntityReadKind.DistrictList => new EntityReadCapture(scope, NativeDistrictDirectory.Unavailable(reason)),
                EntityReadKind.TransportLineList => new EntityReadCapture(scope, NativeTransportLines.Unavailable(reason)),
                EntityReadKind.TransportLineWaypoints => new EntityReadCapture(scope, NativeTransportLines.WaypointsUnavailable(reason)),
                EntityReadKind.TransportLineSegments => new EntityReadCapture(scope, NativeTransportLines.SegmentsUnavailable(reason)),
                EntityReadKind.TransportSegmentPath => new EntityReadCapture(scope, NativeTransportLines.PathUnavailable(reason)),
                EntityReadKind.TransportStopLines => new EntityReadCapture(scope, NativeTransportLines.StopLinesUnavailable(reason)),
                EntityReadKind.TransportLineModes => new EntityReadCapture(scope, NativeTransportLines.ModesUnavailable(reason)),
                EntityReadKind.TransportLineVehicles => new EntityReadCapture(scope, NativeTransportVehicles.Unavailable(reason)),
                EntityReadKind.TransportLineVehicleOptions => new EntityReadCapture(scope, NativeTransportVehicleOptions.Unavailable(reason)),
                EntityReadKind.TransportLineSettings => new EntityReadCapture(scope, NativeTransportLineSettings.Unavailable(reason)),
                EntityReadKind.TransportRoutePreflight => new EntityReadCapture(scope, NativeTransportRoutePreflight.Unavailable(reason)),
                EntityReadKind.ModInspection => NativeModActions.Unavailable(scope, query.Inspection!, reason),
                EntityReadKind.ActiveMods => new EntityReadCapture(scope, NativeActiveMods.Unavailable(reason)),
                EntityReadKind.AssetSearch => new EntityReadCapture(scope, NativeAssetSearch.Unavailable(reason)),
                EntityReadKind.TransportOutside => new EntityReadCapture(scope, NativeTransportOutside.Unavailable(reason)),
                EntityReadKind.TransportStops => new EntityReadCapture(scope, NativeTransportStops.Unavailable(reason)),
                EntityReadKind.TransportTaxiStands => new EntityReadCapture(scope, NativeTaxiStands.Unavailable(reason)),
                EntityReadKind.PlacementAssetResolve => new EntityReadCapture(scope, NativePlacementAssets.ResolveUnavailable(reason)),
                EntityReadKind.BuildingGarbageTransfers => new EntityReadCapture(scope, NativeGarbageTransfers.Unavailable(reason)),
                EntityReadKind.BuildingUpgrades => new EntityReadCapture(scope, NativeBuildingUpgrades.Unavailable(reason)),
                EntityReadKind.BuildingUpgradePreflight => new EntityReadCapture(scope, NativeBuildingUpgrades.PreflightUnavailable(reason)),
                EntityReadKind.RoadZoningPreflight => new EntityReadCapture(scope, NativeRoadZoningPreflight.Unavailable(reason)),
                EntityReadKind.Workplace => new EntityReadCapture(scope, NativeWorkplaceRead.Unavailable(reason)),
                EntityReadKind.NetworkAsset => new EntityReadCapture(scope, NativeNetworkAsset.Unavailable(reason)),
                EntityReadKind.NetworkEdgeSearch => new EntityReadCapture(scope, NativeNetworkSearch.Unavailable(reason)),
                EntityReadKind.BuildingSearch => new EntityReadCapture(scope, NativeBuildingSearch.Unavailable(reason)),
                EntityReadKind.CityDemographics => new EntityReadCapture(scope, NativeCityDemographics.Unavailable(reason)),
                EntityReadKind.CityPolicies => new EntityReadCapture(scope, NativeCityPolicies.Unavailable(reason)),
                EntityReadKind.EconomyBudget => new EntityReadCapture(scope, NativeEconomyBudget.Unavailable(reason)),
                EntityReadKind.EconomyLoan => new EntityReadCapture(scope, NativeEconomyLoan.Unavailable(reason)),
                EntityReadKind.RoadParking or EntityReadKind.FacilityParking => new EntityReadCapture(scope, NativeParkingFees.Unavailable(reason)),
                EntityReadKind.EconomyServices => new EntityReadCapture(scope, NativeEconomyServices.Unavailable(reason)),
                EntityReadKind.EconomyTaxes => new EntityReadCapture(scope, NativeEconomyTaxes.Unavailable(reason)),
                EntityReadKind.UtilityOverview => new EntityReadCapture(scope, NativeUtilityOverview.Unavailable(reason)),
                EntityReadKind.UtilityEdge => new EntityReadCapture(scope, NativeUtilityEdge.Unavailable(reason)),
                EntityReadKind.UtilityFacility => new EntityReadCapture(scope, NativeUtilityFacility.Unavailable(reason)),
                EntityReadKind.UtilityOutside => new EntityReadCapture(scope, NativeUtilityOutside.Unavailable(reason)),
                EntityReadKind.IndustryResources => new EntityReadCapture(scope, NativeIndustryResources.Unavailable(reason)),
                EntityReadKind.IndustryCompany => new EntityReadCapture(scope, NativeIndustryCompany.Unavailable(reason)),
                EntityReadKind.IndustrySupply => new EntityReadCapture(scope, NativeIndustrySupply.Unavailable(reason)),
                _ => new EntityReadCapture(scope, new NetworkEdgeResultV4Unavailable { Kind = "unavailable", Reason = reason })
            };
        }

        private static NetworkEdgeResultV4Edge ReadEdge(UpdateSystem update, WorldContextSnapshot scope, Entity entity, EntityReadQuery query, uint frame)
        {
            var world = update.World;
            var entities = world.EntityManager;
            var edge = entities.GetComponentData<Edge>(entity);
            var result = new NetworkEdgeResultV4Edge
            {
                Kind = "edge",
                Scope = new NetworkEdgeResultV4EdgeScope { InstanceId = query.InstanceId, Generation = query.Generation },
                Edge = new NetworkEdgeResultV4EdgeEdge { Index = entity.Index, Version = entity.Version },
                SimulationFrame = frame,
                StartNode = Published(entities, edge.m_Start) && entities.HasComponent<Node>(edge.m_Start)
                    ? new NetworkEdgeResultV4EdgeStartNode { Index = edge.m_Start.Index, Version = edge.m_Start.Version } : null,
                EndNode = Published(entities, edge.m_End) && entities.HasComponent<Node>(edge.m_End)
                    ? new NetworkEdgeResultV4EdgeEndNode { Index = edge.m_End.Index, Version = edge.m_End.Version } : null,
                Curve = ReadCurve(entities, entity) is { } curve
                    ? new NetworkEdgeResultV4EdgeCurve { Length = curve.Length, ControlPoints = curve.Points } : null
            };
            bool road = entities.HasComponent<Road>(entity);
            var upgrades = road && entities.TryGetComponent<Upgraded>(entity, out var upgrade) ? upgrade.m_Flags : default;
            bool hasStart = result.StartNode != null, hasEnd = result.EndNode != null;
            if (road) result.RoadControls = ReadRoadControls(world, entities, entity, upgrades, hasStart, hasEnd);
            if (query.LaneOffset is int offset &&
                ReadWindow<SubLane, NetworkEdgeResultV4EdgeLaneWindowEntriesItem>(entities, entity, offset, ReadEdgeLane) is { } window)
                result.LaneWindow = new NetworkEdgeResultV4EdgeLaneWindow
                { Offset = offset, TotalSlots = window.Total, NextOffset = window.Next, Entries = window.Entries };
            if (query.ZoneBlockOffset is int blockOffset)
                result.ZoneBlockWindow = ReadZoneBlockWindow(update, scope, entity, blockOffset, road, hasStart && hasEnd, upgrades);
            return result;
        }

        private static ZoneWindow ReadZoneBlockWindow(UpdateSystem update, WorldContextSnapshot scope, Entity edge, int offset,
            bool road, bool directionKnown, CompositionFlags upgrades)
        {
            var entities = update.World.EntityManager;
            var result = new ZoneWindow { Offset = offset };
            bool refreshPending = road && entities.HasComponent<Updated>(edge);
            result.Reason = !road ? "NOT_ROAD" : refreshPending ? "REFRESH_PENDING"
                : NativeZoneLots.SourceFailure(update, scope, out _);
            if (road && directionKnown && !refreshPending && entities.TryGetComponent<PrefabRef>(edge, out var prefab) &&
                entities.TryGetComponent<NetData>(prefab.m_Prefab, out var net))
                result.ZoningToggle = ReadZoningToggle(net.m_SideFlagMask, upgrades);
            if (result.Reason == null && ReadWindow<SubBlock, ZoneEntry>(entities, edge, offset, ReadZoneBlock) is { } window)
            {
                result.TotalSlots = window.Total;
                result.NextOffset = window.Next;
                result.Entries = window.Entries;
                return result;
            }
            result.Reason ??= "SOURCE_UNAVAILABLE";
            result.Entries = new List<ZoneEntry>(0);
            return result;
        }

        internal static ZoneToggle ReadZoningToggle(CompositionFlags.Side prefabSides, CompositionFlags upgrades)
        {
            const CompositionFlags.Side disabled = CompositionFlags.Side.ZonesDisabled;
            bool left = (upgrades.m_Left & disabled) == 0;
            bool right = (upgrades.m_Right & disabled) == 0;
            return new ZoneToggle {
                SupportedByAsset = (prefabSides & disabled) != 0,
                EnabledSides = (left, right) switch { (true, true) => "both", (true, false) => "left", (false, true) => "right", _ => "neither" }
            };
        }

        private static ZoneEntry? ReadZoneBlock(EntityManager entities, Entity edge, SubBlock row, int slot)
        {
            var block = row.m_SubBlock;
            if (!Published(entities, block) || NativeZoneLots.RoadEdge(entities, block) != edge) return null;
            string? failure = NativeZoneLots.BlockFailure(entities, block, out _);
            bool pending = failure == "LOT_REFRESH_PENDING";
            if (failure != null && !pending) return null;
            return new ZoneEntry
            {
                Slot = slot, Block = new NetworkEdgeResultV4EdgeZoneBlockWindowEntriesItemBlock { Index = block.Index, Version = block.Version },
                Side = !pending && entities.HasComponent<ZoneCurvePosition>(block)
                    ? ReadZoneBlockSide(entities.GetComponentData<ZoneCurvePosition>(block).m_CurvePosition) : null,
                RefreshPending = pending
            };
        }

        internal static string? ReadZoneBlockSide(float2 span)
        {
            // BlockSystem writes the right span in descending order and inverts it for the left.
            // Equal positions describe junction blocks without an edge-side assignment.
            if (!math.all(math.isfinite(span)) || math.any(span < 0f) || math.any(span > 1f) || span.x == span.y) return null;
            return span.x > span.y ? "right" : "left";
        }

        internal static CompositionFlags.General? ReadNodeFlags(EntityManager entities, Entity composition) =>
            Published(entities, composition) && entities.TryGetComponent<NetCompositionData>(composition, out var data)
                ? data.m_Flags.m_General : null;

        private static List<NetworkEdgeResultV4EdgeRoadControlsItem> ReadRoadControls(
            World world, EntityManager entities, Entity road, CompositionFlags upgrade, bool startPublished, bool endPublished)
        {
            var composition = entities.HasComponent<Composition>(road) ? entities.GetComponentData<Composition>(road) : default;
            bool? leftHandTraffic = world.GetExistingSystemManaged<CityConfigurationSystem>()?.leftHandTraffic;
            var controls = new List<NetworkEdgeResultV4EdgeRoadControlsItem>(2);
            if (startPublished) controls.Add(ReadEnd("start", true, composition.m_StartNode));
            if (endPublished) controls.Add(ReadEnd("end", false, composition.m_EndNode));
            return controls;

            NetworkEdgeResultV4EdgeRoadControlsItem ReadEnd(string endpoint, bool isStart, Entity nativeComposition)
            {
                var entry = new NetworkEdgeResultV4EdgeRoadControlsItem { Endpoint = endpoint };
                if (leftHandTraffic is bool leftHanded)
                {
                    // Native directional upgrades store the selected end in the left or right slot, depending on traffic handedness.
                    var side = NativeRoadTurnScope.UsesLeftSlot(isStart, leftHanded) ? upgrade.m_Left : upgrade.m_Right;
                    var turns = new List<string>();
                    if ((side & CompositionFlags.Side.ForbidLeftTurn) != 0) turns.Add("left");
                    if ((side & CompositionFlags.Side.ForbidStraight) != 0) turns.Add("straight");
                    if ((side & CompositionFlags.Side.ForbidRightTurn) != 0) turns.Add("right");
                    entry.TurnRestrictions = turns;
                }
                if (ReadNodeFlags(entities, nativeComposition) is { } flags)
                {
                    entry.Composition = new NetworkEdgeResultV4EdgeRoadControlsItemComposition
                    {
                        Crosswalk = (flags & CompositionFlags.General.Crosswalk) != 0,
                        TrafficLights = (flags & CompositionFlags.General.TrafficLights) != 0,
                        AllWayStop = (flags & CompositionFlags.General.AllWayStop) != 0
                    };
                }
                return entry;
            }
        }

        private static NetworkLaneResultLane ReadLane(EntityManager entities, Entity entity, EntityReadQuery query, uint frame)
        {
            var lane = entities.GetComponentData<Lane>(entity);
            var owner = entities.HasComponent<Owner>(entity) ? entities.GetComponentData<Owner>(entity).m_Owner : Entity.Null;
            bool ownerPublished = Published(entities, owner);
            bool ownerIsEdge = ownerPublished && entities.HasComponent<Edge>(owner);
            var start = ReadPathNode(lane.m_StartNode);
            var middle = ReadPathNode(lane.m_MiddleNode);
            var end = ReadPathNode(lane.m_EndNode);
            return new NetworkLaneResultLane
            {
                Kind = "lane",
                Scope = new NetworkLaneResultLaneScope { InstanceId = query.InstanceId, Generation = query.Generation },
                Lane = new NetworkLaneResultLaneLane { Index = entity.Index, Version = entity.Version },
                SimulationFrame = frame,
                Owner = ownerPublished ? new NetworkLaneResultLaneOwner
                {
                    Kind = ownerIsEdge ? "edge" : entities.HasComponent<Node>(owner) ? "node" : "other",
                    Entity = new NetworkLaneResultLaneOwnerEntity { Index = owner.Index, Version = owner.Version }
                } : null,
                Curve = ReadCurve(entities, entity) is { } curve
                    ? new NetworkLaneResultLaneCurve { Length = curve.Length, ControlPoints = curve.Points } : null,
                EdgeSpan = ownerIsEdge ? ReadEdgeSpan(entities, entity) : null,
                StartPathNode = start is { } a ? new NetworkLaneResultLaneStartPathNode
                { OwnerIndex = a.Owner, LaneIndex = a.Lane, CurvePosition = a.Position, Secondary = a.Secondary } : null,
                MiddlePathNode = middle is { } b ? new NetworkLaneResultLaneMiddlePathNode
                { OwnerIndex = b.Owner, LaneIndex = b.Lane, CurvePosition = b.Position, Secondary = b.Secondary } : null,
                EndPathNode = end is { } c ? new NetworkLaneResultLaneEndPathNode
                { OwnerIndex = c.Owner, LaneIndex = c.Lane, CurvePosition = c.Position, Secondary = c.Secondary } : null,
                Master = entities.HasComponent<MasterLane>(entity),
                Virtual = ReadVirtual(entities, entity),
                Road = entities.HasComponent<CarLane>(entity) ? ReadRoad(entities.GetComponentData<CarLane>(entity).m_Flags) : null,
                Track = entities.HasComponent<TrackLane>(entity),
                Pedestrian = entities.HasComponent<PedestrianLane>(entity),
                Parking = entities.HasComponent<ParkingLane>(entity)
            };
        }

        private static List<double>? ReadEdgeSpan(EntityManager entities, Entity lane)
        {
            if (!entities.HasComponent<EdgeLane>(lane)) return null;
            var span = entities.GetComponentData<EdgeLane>(lane).m_EdgeDelta;
            return math.all(math.isfinite(span)) && math.all(span >= 0f) && math.all(span <= 1f)
                ? new List<double>(2) { span.x, span.y } : null;
        }

        private static NetworkLaneResultLaneRoad ReadRoad(CarLaneFlags flags)
        {
            var movements = new List<string>();
            foreach (var (mask, name) in RoadMovements)
                if ((flags & mask) != 0) movements.Add(name);
            return new NetworkLaneResultLaneRoad
            {
                Unsafe = (flags & CarLaneFlags.Unsafe) != 0,
                TwoWay = (flags & CarLaneFlags.Twoway) != 0,
                PublicOnly = (flags & CarLaneFlags.PublicOnly) != 0,
                BicyclesForbidden = (flags & CarLaneFlags.ForbidBicycles) != 0,
                Forbidden = (flags & CarLaneFlags.Forbidden) != 0,
                Movements = movements
            };
        }

        private static NetworkNodeResultV3Node ReadNode(EntityManager entities, Entity entity, EntityReadQuery query, uint frame)
        {
            var position = entities.GetComponentData<Node>(entity).m_Position;
            var result = new NetworkNodeResultV3Node
            {
                Kind = "node",
                Scope = new NetworkNodeResultV3NodeScope { InstanceId = query.InstanceId, Generation = query.Generation },
                Node = new NetworkNodeResultV3NodeNode { Index = entity.Index, Version = entity.Version },
                SimulationFrame = frame,
                Position = math.all(math.isfinite(position)) ? Point(position) : null,
                SignalController = ReadSignalController(entities, entity)
            };
            if (query.EdgeOffset is int edgeOffset &&
                ReadWindow<ConnectedEdge, NetworkNodeResultV3NodeEdgeWindowEntriesItem>(entities, entity, edgeOffset, ReadIncidentEdge) is { } edges)
                result.EdgeWindow = new NetworkNodeResultV3NodeEdgeWindow
                { Offset = edgeOffset, TotalSlots = edges.Total, NextOffset = edges.Next, Entries = edges.Entries };
            if (query.LaneOffset is int laneOffset)
            {
                var attachments = new NativeNodeLaneAttachments(entities, entity);
                if (ReadWindow<SubLane, NetworkNodeResultV3NodeLaneWindowEntriesItem>(entities, entity, laneOffset,
                    (source, node, row, slot) => ReadNodeLane(source, row, slot, attachments)) is { } lanes)
                {
                    attachments.Resolve();
                    result.LaneWindow = new NetworkNodeResultV3NodeLaneWindow
                    { Offset = laneOffset, TotalSlots = lanes.Total, NextOffset = lanes.Next, Entries = lanes.Entries };
                }
            }
            return result;
        }

        private static NetworkNodeResultV3NodeSignalController? ReadSignalController(EntityManager entities, Entity node)
        {
            if (!entities.HasComponent<TrafficLights>(node)) return null;
            var lights = entities.GetComponentData<TrafficLights>(node);
            int count = lights.m_SignalGroupCount;
            return new NetworkNodeResultV3NodeSignalController
            {
                Phase = lights.m_State switch
                {
                    TrafficLightState.None => "inactive",
                    TrafficLightState.Beginning => "beginning",
                    TrafficLightState.Ongoing => "ongoing",
                    TrafficLightState.Ending => "ending",
                    TrafficLightState.Changing => "changing",
                    TrafficLightState.Extending => "extending",
                    TrafficLightState.Extended => "extended",
                    _ => "unknown"
                },
                GroupCount = count <= 16 ? count : (long?)null,
                CurrentGroup = SignalGroup(lights.m_CurrentSignalGroup, count),
                NextGroup = SignalGroup(lights.m_NextSignalGroup, count),
                LevelCrossing = (lights.m_Flags & TrafficLightFlags.LevelCrossing) != 0,
                MovableBridge = (lights.m_Flags & TrafficLightFlags.MoveableBridge) != 0,
                SecondaryNode = (lights.m_Flags & TrafficLightFlags.IsSubNode) != 0
            };
        }

        private static long? SignalGroup(byte group, int count) =>
            group > 0 && group <= count && count <= 16 ? group : (long?)null;

        internal static (int Total, long? Next, List<TResult> Entries)? ReadWindow<TBuffer, TResult>(
            EntityManager entities, Entity owner, int offset, Func<EntityManager, Entity, TBuffer, int, TResult?> read)
            where TBuffer : unmanaged, IBufferElementData where TResult : class
        {
            if (!entities.HasBuffer<TBuffer>(owner)) return null;
            var buffer = entities.GetBuffer<TBuffer>(owner, true);
            int total = buffer.Length;
            int count = Math.Min(EntityReadBroker.WindowSize, Math.Max(0, total - offset));
            var entries = new List<TResult>(count);
            int end = offset + count;
            for (int slot = offset; slot < end; slot++)
                if (read(entities, owner, buffer[slot], slot) is { } entry) entries.Add(entry);
            return (total, end < total ? (long?)end : null, entries);
        }

        private static NetworkNodeResultV3NodeEdgeWindowEntriesItem? ReadIncidentEdge(
            EntityManager entities, Entity node, ConnectedEdge row, int slot)
        {
            var edge = row.m_Edge;
            if (!Published(entities, edge) || !entities.HasComponent<Edge>(edge)) return null;
            var endpoints = entities.GetComponentData<Edge>(edge);
            bool start = endpoints.m_Start == node, end = endpoints.m_End == node;
            return new NetworkNodeResultV3NodeEdgeWindowEntriesItem
            {
                Slot = slot,
                Edge = new NetworkNodeResultV3NodeEdgeWindowEntriesItemEdge { Index = edge.Index, Version = edge.Version },
                EndpointRole = start ? end ? "both" : "start" : end ? "end" : "unverified"
            };
        }

        private static NetworkEdgeResultV4EdgeLaneWindowEntriesItem? ReadEdgeLane(EntityManager entities, Entity owner, SubLane row, int slot)
        {
            var lane = row.m_SubLane;
            if (!Published(entities, lane) || !entities.HasComponent<Lane>(lane)) return null;
            return new NetworkEdgeResultV4EdgeLaneWindowEntriesItem
            {
                Slot = slot,
                Lane = new NetworkEdgeResultV4EdgeLaneWindowEntriesItemLane { Index = lane.Index, Version = lane.Version },
                PathMethods = ReadPathMethods(row.m_PathMethods),
                CarUnsafe = ReadCarUnsafe(entities, lane)
            };
        }

        private static NetworkNodeResultV3NodeLaneWindowEntriesItem? ReadNodeLane(EntityManager entities, SubLane row, int slot,
            NativeNodeLaneAttachments attachments)
        {
            var lane = row.m_SubLane;
            if (!Published(entities, lane) || !entities.HasComponent<Lane>(lane)) return null;
            var native = entities.GetComponentData<Lane>(lane);
            var start = ReadPathNode(native.m_StartNode);
            var end = ReadPathNode(native.m_EndNode);
            var result = new NetworkNodeResultV3NodeLaneWindowEntriesItem
            {
                Slot = slot,
                Lane = new NetworkNodeResultV3NodeLaneWindowEntriesItemLane { Index = lane.Index, Version = lane.Version },
                PathMethods = ReadPathMethods(row.m_PathMethods),
                StartPathNode = start is { } a ? new NetworkNodeResultV3NodeLaneWindowEntriesItemStartPathNode
                { OwnerIndex = a.Owner, LaneIndex = a.Lane, CurvePosition = a.Position, Secondary = a.Secondary } : null,
                EndPathNode = end is { } b ? new NetworkNodeResultV3NodeLaneWindowEntriesItemEndPathNode
                { OwnerIndex = b.Owner, LaneIndex = b.Lane, CurvePosition = b.Position, Secondary = b.Secondary } : null,
                CarUnsafe = ReadCarUnsafe(entities, lane),
                Master = entities.HasComponent<MasterLane>(lane),
                Virtual = ReadVirtual(entities, lane),
                Signal = ReadLaneSignal(entities, lane), EdgeAttachments = new()
            };
            attachments.Request(lane, native, result);
            return result;
        }

        private static NetworkNodeResultV3NodeLaneWindowEntriesItemSignal? ReadLaneSignal(EntityManager entities, Entity lane)
        {
            if (!entities.HasComponent<LaneSignal>(lane)) return null;
            var native = entities.GetComponentData<LaneSignal>(lane);
            var groups = new List<long>();
            for (int mask = native.m_GroupMask, group = 1; mask != 0; mask >>= 1, group++)
                if ((mask & 1) != 0) groups.Add(group);
            return new NetworkNodeResultV3NodeLaneWindowEntriesItemSignal
            {
                Indication = native.m_Signal switch
                {
                    LaneSignalType.None => "none",
                    LaneSignalType.Stop => "stop",
                    LaneSignalType.SafeStop => "safeStop",
                    LaneSignalType.Yield => "yield",
                    LaneSignalType.Go => "go",
                    _ => "unknown"
                },
                Groups = groups
            };
        }

        private static (int Owner, ushort Lane, float Position, bool Secondary)? ReadPathNode(PathNode source)
        {
            int owner = source.GetOwnerIndex();
            float position = source.GetCurvePos();
            return owner > 0 && position >= 0 && position <= 1
                ? (owner, source.GetLaneIndex(), position, source.IsSecondary()) : ((int, ushort, float, bool)?)null;
        }

        private static bool? ReadVirtual(EntityManager entities, Entity lane)
        {
            if (!entities.HasComponent<PrefabRef>(lane)) return null;
            var prefab = entities.GetComponentData<PrefabRef>(lane).m_Prefab;
            return Published(entities, prefab) && entities.HasComponent<NetLaneData>(prefab)
                ? (entities.GetComponentData<NetLaneData>(prefab).m_Flags & LaneFlags.Virtual) != 0 : (bool?)null;
        }

        private static bool? ReadCarUnsafe(EntityManager entities, Entity lane) => entities.HasComponent<CarLane>(lane)
            ? (entities.GetComponentData<CarLane>(lane).m_Flags & CarLaneFlags.Unsafe) != 0 : (bool?)null;

        private static List<string> ReadPathMethods(PathMethod methods)
        {
            var names = new List<string>();
            foreach (var (mask, name) in PathMethods)
                if ((methods & mask) != 0) names.Add(name);
            return names;
        }

        internal static bool Published(EntityManager entities, Entity entity) => entity.Index > 0 && entity.Version > 0 &&
            entities.Exists(entity) && !entities.HasComponent<Deleted>(entity) && !entities.HasComponent<Temp>(entity);

        internal static bool Linked(EntityManager entities, Entity node, Entity edge)
        {
            if (!Published(entities, node) ||
                !entities.TryGetBuffer<ConnectedEdge>(node, true, out var connections)) return false;
            foreach (var connection in connections)
                if (connection.m_Edge == edge) return true;
            return false;
        }

        internal static (float Length, List<List<double>> Points)? ReadCurve(EntityManager entities, Entity entity)
        {
            if (!entities.HasComponent<Curve>(entity)) return null;
            var curve = entities.GetComponentData<Curve>(entity);
            var bezier = curve.m_Bezier;
            if (!math.isfinite(curve.m_Length) || curve.m_Length < 0 || !math.all(math.isfinite(bezier.a)) ||
                !math.all(math.isfinite(bezier.b)) || !math.all(math.isfinite(bezier.c)) || !math.all(math.isfinite(bezier.d))) return null;
            return (curve.m_Length, new List<List<double>>(4) { Point(bezier.a), Point(bezier.b), Point(bezier.c), Point(bezier.d) });
        }

        private static List<double> Point(float3 value) => new List<double>(3) { value.x, value.y, value.z };
    }
}
