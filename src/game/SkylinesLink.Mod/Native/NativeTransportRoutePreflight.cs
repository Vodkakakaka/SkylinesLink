using System.Collections.Generic;
using Colossal.Entities;
using Game.Prefabs;
using Game.Routes;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using StopEntry = SkylinesLink.Contracts.TransportRoutePreflightResultV3TransportRoutePreflightStopsItem;
using RouteStop = Game.Routes.TransportStop;
using Transform = Game.Objects.Transform;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeTransportRoutePreflight
    {
        internal static TransportRoutePreflightResultV3 Capture(EntityManager entities, Entity lineAsset, EntityReadQuery request, uint frame)
        {
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<RouteData>(), ComponentType.ReadOnly<TransportLineData>(),
                ComponentType.ReadOnly<Locked>(), ComponentType.ReadOnly<RouteStop>(), ComponentType.ReadOnly<ConnectedRoute>(),
                ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<TransportStopData>(), ComponentType.ReadOnly<Position>(),
                ComponentType.ReadOnly<Transform>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();

            if (!NativeEntityRead.Published(entities, lineAsset) ||
                !entities.TryGetComponent<RouteData>(lineAsset, out var route) || route.m_Type != RouteType.TransportLine ||
                !entities.TryGetComponent<TransportLineData>(lineAsset, out var line) ||
                NativeTransportLines.ModeName(line.m_TransportType) is not { } mode)
                return Unavailable("LINE_ASSET_UNAVAILABLE");
            if (entities.HasEnabledComponent<Locked>(lineAsset)) return Unavailable("LINE_ASSET_LOCKED");
            bool cargo = request.TransportView == "cargo";
            if (cargo ? !line.m_CargoTransport : !line.m_PassengerTransport) return Unavailable("LINE_ASSET_SERVICE_MISMATCH");

            float minimumDistance = RouteUtils.GetMinWaypointDistance(route);
            if (!math.isfinite(minimumDistance) || minimumDistance < 0 || minimumDistance > 1000000)
                return Unavailable("LINE_ASSET_DISTANCE_UNAVAILABLE");

            var requested = request.RouteStops!;
            var stops = new List<StopEntry>(requested.Count);
            float3? first = null, previous = null;
            for (int i = 0; i < requested.Count; i++)
            {
                var reference = requested[i];
                var stop = new Entity { Index = reference.Index, Version = reference.Version };
                string? issue = ReadStop(entities, stop, line.m_TransportType, cargo, out var position);
                if (i == 0) first = position;
                else SetNextLeg(stops[i - 1], reference, previous, position, minimumDistance);
                previous = position;
                stops.Add(new StopEntry {
                    Slot = i, Stop = new() { Index = reference.Index, Version = reference.Version }, Issue = issue,
                    Position = position is float3 point ? new() { X = point.x, Y = point.y, Z = point.z } : null,
                });
            }
            SetNextLeg(stops[stops.Count - 1], requested[0], previous, first, minimumDistance);
            return new TransportRoutePreflightResultV3TransportRoutePreflight {
                Kind = "transportRoutePreflight", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                LineAsset = new() { Index = lineAsset.Index, Version = lineAsset.Version }, Service = request.TransportView!, Mode = mode,
                SimulationFrame = frame, MinimumWaypointDistance = minimumDistance, Stops = stops
            };
        }

        private static void SetNextLeg(StopEntry stop, (int Index, int Version) next,
            float3? from, float3? to, float minimumDistance)
        {
            stop.NextRepeatsStop = (stop.Stop.Index, stop.Stop.Version) == next;
            if (from is not float3 start || to is not float3 end) return;
            float distance = math.distance(start, end);
            stop.NextDistance = distance;
            stop.NextMeetsMinimumDistance = distance >= minimumDistance;
        }

        private static string? ReadStop(EntityManager entities, Entity stop, TransportType mode, bool cargo, out float3? position)
        {
            position = null;
            if (!NativeEntityRead.Published(entities, stop)) return "STOP_MISSING";
            if (!entities.TryGetComponent<RouteStop>(stop, out var native) || entities.HasComponent<TaxiStand>(stop))
                return "NOT_TRANSPORT_STOP";

            position = NativeTransportStops.ReadPosition(entities, stop);
            if (!entities.HasBuffer<ConnectedRoute>(stop)) return "STOP_NOT_REGISTERED";
            if (!NativeTransportStops.TryReadData(entities, stop, out var prefab)) return "STOP_DATA_UNAVAILABLE";
            if (prefab.m_TransportType != mode) return "STOP_MODE_MISMATCH";
            if (cargo ? !prefab.m_CargoTransport : !prefab.m_PassengerTransport) return "STOP_SERVICE_MISMATCH";
            if ((native.m_Flags & StopFlags.Active) == 0 || entities.HasComponent<Disabled>(stop)) return "STOP_CLOSED";
            return position.HasValue ? null : "STOP_POSITION_UNAVAILABLE";
        }

        internal static TransportRoutePreflightResultV3Unavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
