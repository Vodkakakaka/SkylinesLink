using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Routes;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using StandEntry = SkylinesLink.Contracts.TransportTaxiStandsResultTaxiStandsEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeTaxiStands
    {
        internal static TransportTaxiStandsResult Capture(EntityManager entities, EntityReadQuery request, uint frame)
        {
            // Match the published stand membership used by TaxiStandSystem.
            using var directory = entities.CreateEntityQuery(ComponentType.ReadOnly<TaxiStand>(), ComponentType.ReadOnly<TransportStop>(),
                ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<WaitingPassengers>(), ComponentType.ReadOnly<RouteVehicle>(),
                ComponentType.ReadOnly<DispatchedRequest>(), ComponentType.ReadOnly<TaxiRequest>(), ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<Position>());
            var directoryWriters = directory.GetDependency();
            var factWriters = facts.GetDependency();
            if (!directoryWriters.IsCompleted || !factWriters.IsCompleted) return Unavailable("SOURCE_BUSY");
            directoryWriters.Complete();
            factWriters.Complete();

            int offset = request.PageOffset;
            int total = directory.CalculateEntityCount();
            if (offset > total) return Unavailable("TAXI_STAND_WINDOW_CHANGED");
            int length = Math.Min(EntityReadBroker.WindowSize, total - offset);
            return new TransportTaxiStandsResultTaxiStands {
                Kind = "taxiStands", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                SimulationFrame = frame, Offset = offset, TotalSlots = total,
                NextOffset = offset + length < total ? offset + length : (long?)null,
                Entries = NativeEntityRead.ReadPage(entities, directory, offset, length, (stand, slot) => ReadStand(entities, stand, slot))
            };
        }

        private static StandEntry ReadStand(EntityManager entities, Entity stand, int slot)
        {
            var data = entities.GetComponentData<TaxiStand>(stand);
            var entry = new StandEntry {
                Slot = slot, Stand = new() { Index = stand.Index, Version = stand.Version },
                StartingFare = data.m_StartingFee, NeedsVehicles = (data.m_Flags & TaxiStandFlags.RequireVehicles) != 0,
                WaitingPassengers = entities.TryGetComponent<WaitingPassengers>(stand, out var waiting) && waiting.m_Count >= 0
                    ? waiting.m_Count : (long?)null,
                RegisteredVehicleSlots = entities.TryGetBuffer<RouteVehicle>(stand, true, out var vehicles) ? vehicles.Length : (long?)null,
                DispatchRequestSlots = entities.TryGetBuffer<DispatchedRequest>(stand, true, out var dispatched) ? dispatched.Length : (long?)null,
                RequestState = "none",
            };
            if (entities.TryGetComponent<Owner>(stand, out var owner) && NativeEntityRead.Published(entities, owner.m_Owner))
                entry.Owner = new() { Index = owner.m_Owner.Index, Version = owner.m_Owner.Version };
            if (entities.TryGetComponent<Position>(stand, out var position) &&
                math.all(math.isfinite(position.m_Position)) && math.all(math.abs(position.m_Position) <= 2000000))
                entry.Position = new List<double> { position.m_Position.x, position.m_Position.y, position.m_Position.z };
            var request = data.m_TaxiRequest;
            if (request == Entity.Null) return entry;
            entry.RequestState = "unresolved";
            if (NativeEntityRead.Published(entities, request) && entities.TryGetComponent<TaxiRequest>(request, out var registered) &&
                registered.m_Seeker == stand && registered.m_Type == TaxiRequestType.Stand)
            {
                entry.RequestState = "registered";
                entry.Request = new() { Index = request.Index, Version = request.Version };
            }
            return entry;
        }

        internal static TransportTaxiStandsResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
