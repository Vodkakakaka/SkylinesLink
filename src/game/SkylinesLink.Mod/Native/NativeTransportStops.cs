using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Routes;
using Game.Tools;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using PrefabRef = Game.Prefabs.PrefabRef;
using StopData = Game.Prefabs.TransportStopData;
using Transform = Game.Objects.Transform;
using StopEntry = SkylinesLink.Contracts.TransportStopsResultTransportStopsEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeTransportStops
    {
        internal static TransportStopsResult Capture(EntityManager entities, EntityReadQuery request, uint frame)
        {
            // Match the published TransportStopSystem membership and leave standalone taxi stands to their directory.
            using var directory = entities.CreateEntityQuery(ComponentType.ReadOnly<TransportStop>(),
                ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<TaxiStand>());
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<StopData>(),
                ComponentType.ReadOnly<ConnectedRoute>(), ComponentType.ReadOnly<WaitingPassengers>(),
                ComponentType.ReadOnly<Position>(), ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<Owner>());
            var directoryWriters = directory.GetDependency();
            var factWriters = facts.GetDependency();
            if (!directoryWriters.IsCompleted || !factWriters.IsCompleted) return Unavailable("SOURCE_BUSY");
            directoryWriters.Complete();
            factWriters.Complete();

            int offset = request.PageOffset;
            int total = directory.CalculateEntityCount();
            if (offset > total) return Unavailable("TRANSPORT_STOP_WINDOW_CHANGED");
            int length = Math.Min(EntityReadBroker.WindowSize, total - offset);
            return new TransportStopsResultTransportStops {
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
            if (entities.TryGetComponent<Owner>(stop, out var owner) && NativeEntityRead.Published(entities, owner.m_Owner))
                entry.Owner = new() { Index = owner.m_Owner.Index, Version = owner.m_Owner.Version };
            if (ReadPosition(entities, stop) is float3 point)
                entry.Position = new List<double> { point.x, point.y, point.z };
            return entry;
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

        internal static TransportStopsResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}