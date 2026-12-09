using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Routes;
using Game.Tools;
using Game.Vehicles;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using PrefabRef = Game.Prefabs.PrefabRef;
using StopData = Game.Prefabs.TransportStopData;
using Transform = Game.Objects.Transform;
using StopEntry = SkylinesLink.Contracts.TransportStopsResultV2TransportStopsEntriesItem;
using Station = SkylinesLink.Contracts.TransportStopsResultV2TransportStopsEntriesItemStation;
using FacilityStation = SkylinesLink.Contracts.TransportStopsResultV2TransportStopsEntriesItemStationFacility;
using NoStation = SkylinesLink.Contracts.TransportStopsResultV2TransportStopsEntriesItemStationNone;
using UnconfirmedStation = SkylinesLink.Contracts.TransportStopsResultV2TransportStopsEntriesItemStationUnconfirmed;
using TransportStation = Game.Buildings.TransportStation;
using Access = SkylinesLink.Contracts.TransportStopLinesResultV3TransportStopLinesAccess;
using AnchoredAccess = SkylinesLink.Contracts.TransportStopLinesResultV3TransportStopLinesAccessAnchored;
using EmptyAccess = SkylinesLink.Contracts.TransportStopLinesResultV3TransportStopLinesAccessNone;
using UnavailableAccess = SkylinesLink.Contracts.TransportStopLinesResultV3TransportStopLinesAccessUnavailable;
using Boarding = SkylinesLink.Contracts.TransportStopLinesResultV3TransportStopLinesBoarding;
using ActiveBoarding = SkylinesLink.Contracts.TransportStopLinesResultV3TransportStopLinesBoardingActive;
using EmptyBoarding = SkylinesLink.Contracts.TransportStopLinesResultV3TransportStopLinesBoardingNone;
using UnavailableBoarding = SkylinesLink.Contracts.TransportStopLinesResultV3TransportStopLinesBoardingUnavailable;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeTransportStops
    {
        private const int MaximumOwnerDepth = 8;

        internal static TransportStopsResultV2 Capture(EntityManager entities, EntityReadQuery request, uint frame)
        {
            // Match the published TransportStopSystem membership and leave standalone taxi stands to their directory.
            using var directory = entities.CreateEntityQuery(ComponentType.ReadOnly<TransportStop>(),
                ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<TaxiStand>());
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<StopData>(),
                ComponentType.ReadOnly<ConnectedRoute>(), ComponentType.ReadOnly<WaitingPassengers>(),
                ComponentType.ReadOnly<Position>(), ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<TransportStation>());
            var directoryWriters = directory.GetDependency();
            var factWriters = facts.GetDependency();
            if (!directoryWriters.IsCompleted || !factWriters.IsCompleted) return Unavailable("SOURCE_BUSY");
            directoryWriters.Complete();
            factWriters.Complete();

            int offset = request.PageOffset;
            int total = directory.CalculateEntityCount();
            if (offset > total) return Unavailable("TRANSPORT_STOP_WINDOW_CHANGED");
            int length = Math.Min(EntityReadBroker.WindowSize, total - offset);
            return new TransportStopsResultV2TransportStops {
                Kind = "transportStops", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                SimulationFrame = frame, Offset = offset, TotalSlots = total,
                NextOffset = offset + length < total ? offset + length : (long?)null,
                Entries = NativeEntityRead.ReadPage(entities, directory, offset, length, (stop, slot) => ReadStop(entities, stop, slot))
            };
        }

        private static StopEntry ReadStop(EntityManager entities, Entity stop, int slot)
        {
            var entry = new StopEntry {
                Slot = slot, Stop = new() { Index = stop.Index, Version = stop.Version },
                WaitingPassengers = entities.TryGetComponent<WaitingPassengers>(stop, out var waiting) && waiting.m_Count >= 0
                    ? waiting.m_Count : (long?)null,
                RegisteredWaypointSlots = entities.TryGetBuffer<ConnectedRoute>(stop, true, out var routes) ? routes.Length : (long?)null
            };
            if (TryReadData(entities, stop, out var data))
            {
                entry.Mode = NativeTransportLines.ModeName(data.m_TransportType);
                entry.Passenger = data.m_PassengerTransport;
                entry.Cargo = data.m_CargoTransport;
            }
            var owner = entities.TryGetComponent<Owner>(stop, out var direct) ? direct.m_Owner : Entity.Null;
            if (NativeEntityRead.Published(entities, owner))
                entry.Owner = new() { Index = owner.Index, Version = owner.Version };
            entry.Station = ReadStation(entities, owner);
            if (ReadPosition(entities, stop) is float3 point)
                entry.Position = new List<double> { point.x, point.y, point.z };
            return entry;
        }

        private static Station ReadStation(EntityManager entities, Entity owner)
        {
            for (int depth = 0; owner != Entity.Null && depth < MaximumOwnerDepth; depth++)
            {
                if (!NativeEntityRead.Published(entities, owner)) return new UnconfirmedStation { Kind = "unconfirmed" };
                var parent = entities.TryGetComponent<Owner>(owner, out var relation) ? relation.m_Owner : Entity.Null;
                if (entities.HasComponent<TransportStation>(owner))
                {
                    // The native stop system prefers the parent if both are transport stations.
                    if (parent != Entity.Null && entities.HasComponent<TransportStation>(parent)) owner = parent;
                    return NativeEntityRead.Published(entities, owner) ? new FacilityStation {
                        Kind = "facility", Facility = new() { Index = owner.Index, Version = owner.Version }
                    } : new UnconfirmedStation { Kind = "unconfirmed" };
                }
                owner = parent;
            }
            return owner == Entity.Null ? new NoStation { Kind = "none" } : new UnconfirmedStation { Kind = "unconfirmed" };
        }

        internal static Access ReadAccess(EntityManager entities, Entity stop)
        {
            if (!entities.HasComponent<AccessLane>(stop)) return Unavailable("ACCESS_NOT_TRACKED");
            using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<AccessLane>(), ComponentType.ReadOnly<PedestrianLane>(),
                ComponentType.ReadOnly<Lane>(), ComponentType.ReadOnly<Game.Objects.SpawnLocation>(), ComponentType.ReadOnly<Updated>(),
                ComponentType.ReadOnly<PathfindUpdated>());
            var writers = source.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();

            var anchor = entities.GetComponentData<AccessLane>(stop);
            if (entities.HasComponent<Updated>(stop) || entities.HasComponent<PathfindUpdated>(stop)) return Unavailable("ACCESS_UPDATING");
            if (anchor.m_Lane == Entity.Null) return new EmptyAccess { Kind = "none" };
            if (!NativeEntityRead.Published(entities, anchor.m_Lane) || !math.isfinite(anchor.m_CurvePos) || anchor.m_CurvePos is < 0f or > 1f)
                return Unavailable("ACCESS_TARGET_UNCONFIRMED");
            if (entities.HasComponent<Updated>(anchor.m_Lane) || entities.HasComponent<PathfindUpdated>(anchor.m_Lane)) return Unavailable("ACCESS_UPDATING");

            string? kind = entities.HasComponent<PedestrianLane>(anchor.m_Lane) ? "pedestrianLane" :
                entities.HasComponent<Game.Objects.SpawnLocation>(anchor.m_Lane) ? "spawnLocation" :
                entities.HasComponent<Lane>(anchor.m_Lane) ? "lane" : null;
            return kind == null ? Unavailable("ACCESS_TARGET_UNCONFIRMED") : new AnchoredAccess {
                Kind = "anchored", TargetKind = kind, CurvePosition = anchor.m_CurvePos,
                Target = new() { Index = anchor.m_Lane.Index, Version = anchor.m_Lane.Version }
            };

            static UnavailableAccess Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
        }

        internal static Boarding ReadBoarding(EntityManager entities, Entity stop)
        {
            using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<BoardingVehicle>(), ComponentType.ReadOnly<Target>(),
                ComponentType.ReadOnly<Connected>(), ComponentType.ReadOnly<PublicTransport>(), ComponentType.ReadOnly<CargoTransport>());
            var writers = source.GetDependency();
            if (!writers.IsCompleted) return new UnavailableBoarding { Kind = "unavailable", Reason = "SOURCE_BUSY" };
            writers.Complete();

            if (!entities.TryGetComponent<BoardingVehicle>(stop, out var boarding))
                return new UnavailableBoarding { Kind = "unavailable", Reason = "BOARDING_NOT_TRACKED" };
            var vehicle = boarding.m_Vehicle;
            if (vehicle == Entity.Null) return new EmptyBoarding { Kind = "none" };
            if (!NativeEntityRead.Published(entities, vehicle) || !entities.TryGetComponent<Target>(vehicle, out var target) ||
                (target.m_Target != stop && (!NativeEntityRead.Published(entities, target.m_Target) ||
                !entities.TryGetComponent<Connected>(target.m_Target, out var connection) || connection.m_Connected != stop)))
                return new UnavailableBoarding { Kind = "unavailable", Reason = "BOARDING_TARGET_UNCONFIRMED" };

            bool passenger = entities.TryGetComponent<PublicTransport>(vehicle, out var transit) &&
                (transit.m_State & PublicTransportFlags.Boarding) != 0;
            bool cargo = entities.TryGetComponent<CargoTransport>(vehicle, out var freight) &&
                (freight.m_State & CargoTransportFlags.Boarding) != 0;
            if (!passenger && !cargo)
                return new UnavailableBoarding { Kind = "unavailable", Reason = "BOARDING_STATE_UNCONFIRMED" };
            return new ActiveBoarding { Kind = "active", Vehicle = new() { Index = vehicle.Index, Version = vehicle.Version },
                Service = passenger && cargo ? "both" : passenger ? "passenger" : "cargo" };
        }

        internal static bool TryReadData(EntityManager entities, Entity stop, out StopData data)
        {
            data = default;
            return entities.TryGetComponent<PrefabRef>(stop, out var prefab) && NativeEntityRead.Published(entities, prefab.m_Prefab) &&
                entities.TryGetComponent(prefab.m_Prefab, out data);
        }

        internal static float3? ReadPosition(EntityManager entities, Entity stop)
        {
            float3? position = entities.TryGetComponent<Position>(stop, out var routePosition) ? routePosition.m_Position :
                entities.TryGetComponent<Transform>(stop, out var transform) ? transform.m_Position : (float3?)null;
            return position is float3 point && math.all(math.isfinite(point)) && math.all(math.abs(point) <= 2000000)
                ? point : (float3?)null;
        }

        internal static TransportStopsResultV2Unavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}