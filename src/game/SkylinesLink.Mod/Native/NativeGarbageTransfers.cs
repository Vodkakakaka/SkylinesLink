using System.Collections.Generic;
using Colossal.Entities;
using Game.Buildings;
using Game.Common;
using Game.Economy;
using Game.Pathfind;
using Game.Vehicles;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Entry = SkylinesLink.Contracts.BuildingGarbageTransfersResultGarbageTransfersEntriesItem;
using Transfer = SkylinesLink.Contracts.BuildingGarbageTransfersResultGarbageTransfersEntriesItemTransfer;
using MissingEntry = SkylinesLink.Contracts.BuildingGarbageTransfersResultGarbageTransfersEntriesItemUnavailable;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeGarbageTransfers
    {
        internal static BuildingGarbageTransfersResult Capture(EntityManager entities, Entity building, EntityReadQuery query, uint frame)
        {
            if (!entities.HasComponent<Building>(building) || !entities.HasComponent<GarbageFacility>(building))
                return Unavailable("NOT_GARBAGE_FACILITY");
            using var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<Owner>(), ComponentType.ReadOnly<Target>(),
                ComponentType.ReadOnly<DeliveryTruck>(), ComponentType.ReadOnly<LayoutElement>(), ComponentType.ReadOnly<ReturnLoad>(),
                ComponentType.ReadOnly<Controller>(), ComponentType.ReadOnly<PathOwner>(),
                query.VisitingVehicles ? ComponentType.ReadOnly<GuestVehicle>() : ComponentType.ReadOnly<OwnedVehicle>());
            var dependency = readers.GetDependency();
            if (!dependency.IsCompleted) return Unavailable("SOURCE_BUSY");
            dependency.Complete();

            int offset = query.PageOffset;
            var page = query.VisitingVehicles
                ? NativeEntityRead.ReadWindow<GuestVehicle, Entry>(entities, building, offset, ReadVisiting)
                    ?? (0, (long?)null, new List<Entry>())
                : NativeEntityRead.ReadWindow<OwnedVehicle, Entry>(entities, building, offset, ReadOwned);
            if (page is not { } window) return Unavailable("ROSTER_UNAVAILABLE");
            if (offset > window.Total) return Unavailable("FLEET_WINDOW_CHANGED");
            return new BuildingGarbageTransfersResultGarbageTransfers {
                Kind = "garbageTransfers",
                Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Building = new() { Index = building.Index, Version = building.Version },
                Fleet = query.VisitingVehicles ? "visiting" : "owned",
                SimulationFrame = frame,
                Offset = offset,
                TotalSlots = window.Total,
                NextOffset = window.Next,
                Entries = window.Entries
            };
        }

        private static Entry? ReadOwned(EntityManager entities, Entity building, OwnedVehicle row, int slot) =>
            ReadVehicle(entities, building, row.m_Vehicle, slot, visiting: false);

        private static Entry? ReadVisiting(EntityManager entities, Entity building, GuestVehicle row, int slot) =>
            ReadVehicle(entities, building, row.m_Vehicle, slot, visiting: true);

        private static Entry? ReadVehicle(EntityManager entities, Entity building, Entity vehicle, int slot, bool visiting)
        {
            if (!NativeEntityRead.Published(entities, vehicle)) return Missing(slot, "VEHICLE_UNAVAILABLE");
            if (!entities.TryGetComponent<DeliveryTruck>(vehicle, out var truck) ||
                (truck.m_State & DeliveryTruckFlags.DummyTraffic) != 0) return null;
            if (entities.TryGetComponent<Controller>(vehicle, out var controller) && controller.m_Controller != vehicle)
                return Missing(slot, "VEHICLE_IS_LAYOUT_MEMBER");

            var cargo = new Cargo();
            cargo.Reason = NativeDeliveryTruck.ReadCargo(entities, vehicle, truck, ref cargo) ?? cargo.Reason;
            if (!cargo.ContainsGarbage) return cargo.Reason == null ? null : Missing(slot, cargo.Reason);
            if (!entities.TryGetComponent<Owner>(vehicle, out var owner) || !NativeEntityRead.Published(entities, owner.m_Owner) ||
                (owner.m_Owner == building) == visiting)
                return Missing(slot, "VEHICLE_OWNER_UNCONFIRMED");

            bool targetKnown = entities.TryGetComponent<Target>(vehicle, out var target) &&
                NativeEntityRead.Published(entities, target.m_Target);
            return new Transfer {
                Kind = "transfer",
                Slot = slot,
                Vehicle = new() { Index = vehicle.Index, Version = vehicle.Version },
                Owner = new() { Index = owner.m_Owner.Index, Version = owner.m_Owner.Version },
                Target = targetKnown ? new() { Index = target.m_Target.Index, Version = target.m_Target.Version } : null,
                Returning = (truck.m_State & DeliveryTruckFlags.Returning) != 0,
                Cancelled = (truck.m_State & DeliveryTruckFlags.TransactionCancelled) != 0,
                PathState = entities.TryGetComponent<PathOwner>(vehicle, out var path) ? NativeDeliveryTruck.PathState(path.m_State) : "unavailable",
                LoadedGarbage = cargo.Reason == null ? cargo.Loaded : (long?)null,
                PlannedPickupGarbage = cargo.Reason == null ? cargo.Planned : (long?)null,
                CargoReason = cargo.Reason
            };
        }

        private struct Cargo : NativeDeliveryTruck.ICargoReader
        {
            internal bool ContainsGarbage;
            internal long Loaded, Planned;
            internal string? Reason;

            public void Read(EntityManager entities, Entity vehicle, DeliveryTruck truck)
            {
                if ((truck.m_Resource & Resource.Garbage) != Resource.NoResource)
                {
                    ContainsGarbage = true;
                    if (truck.m_Amount < 0) Reason = "INVALID_QUANTITY";
                    else if ((truck.m_State & DeliveryTruckFlags.Loaded) != 0) Loaded += truck.m_Amount;
                }
                if (entities.TryGetComponent<ReturnLoad>(vehicle, out var pickup) &&
                    (pickup.m_Resource & Resource.Garbage) != Resource.NoResource)
                {
                    ContainsGarbage = true;
                    if (pickup.m_Amount < 0) Reason = "INVALID_QUANTITY";
                    else Planned += pickup.m_Amount;
                }
            }
        }

        private static MissingEntry Missing(int slot, string reason) => new() { Kind = "unavailable", Slot = slot, Reason = reason };

        internal static BuildingGarbageTransfersResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
