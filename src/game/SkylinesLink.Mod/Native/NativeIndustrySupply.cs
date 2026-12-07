using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Companies;
using Game.Economy;
using Game.Pathfind;
using Game.Vehicles;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Freight = SkylinesLink.Contracts.IndustrySupplyResultIndustrySupplyBuyingTrucksItemCargoItem;
using Search = SkylinesLink.Contracts.IndustrySupplyResultIndustrySupplyPurchaseSearch;
using Trip = SkylinesLink.Contracts.IndustrySupplyResultIndustrySupplyQueuedTripsItem;
using Truck = SkylinesLink.Contracts.IndustrySupplyResultIndustrySupplyBuyingTrucksItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeIndustrySupply
    {
        internal static IndustrySupplyResult Capture(EntityManager entities, Entity building, EntityReadQuery query, uint frame)
        {
            if (!entities.HasComponent<Building>(building)) return Unavailable("NOT_BUILDING");
            var selected = query.RelatedEntity!.Value;
            var company = new Entity { Index = selected.Index, Version = selected.Version };
            if (!NativeEntityRead.Published(entities, company)) return Unavailable("COMPANY_UNAVAILABLE");

            using var sources = entities.CreateEntityQuery(ComponentType.ReadOnly<BuyingCompany>(), ComponentType.ReadOnly<PropertyRenter>(),
                ComponentType.ReadOnly<ResourceBuyer>(), ComponentType.ReadOnly<PathInformation>(), ComponentType.ReadOnly<TripNeeded>(),
                ComponentType.ReadOnly<OwnedVehicle>(), ComponentType.ReadOnly<Owner>(), ComponentType.ReadOnly<DeliveryTruck>(),
                ComponentType.ReadOnly<Controller>(), ComponentType.ReadOnly<LayoutElement>(), ComponentType.ReadOnly<ReturnLoad>(),
                ComponentType.ReadOnly<PathOwner>(), ComponentType.ReadOnly<Target>());
            var writers = sources.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();

            if (!entities.TryGetComponent<BuyingCompany>(company, out var buyer)) return Unavailable("NOT_BUYING_COMPANY");
            if (!entities.TryGetComponent<PropertyRenter>(company, out var renter) || renter.m_Property != building)
                return Unavailable("COMPANY_MOVED");

            int offset = query.PageOffset;
            var queue = NativeEntityRead.ReadWindow<TripNeeded, Trip>(entities, company, offset, ReadTrip);
            var fleet = NativeEntityRead.ReadWindow<OwnedVehicle, Truck>(entities, company, offset, ReadTruck);
            int total = Math.Max(queue?.Total ?? 0, fleet?.Total ?? 0);
            if (offset > total) return Unavailable("SUPPLY_WINDOW_CHANGED");

            var (seller, sellerBuilding) = SellerLocation(entities, buyer.m_LastTradePartner);
            return new IndustrySupplyResultIndustrySupply {
                Kind = "industrySupply", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Building = new() { Index = building.Index, Version = building.Version },
                Company = new() { Index = company.Index, Version = company.Version }, SimulationFrame = frame, QuantityUnit = "nativeResourceUnits",
                LastSeller = seller == Entity.Null ? null : new() { Index = seller.Index, Version = seller.Version },
                LastSellerBuilding = sellerBuilding == Entity.Null ? null : new() { Index = sellerBuilding.Index, Version = sellerBuilding.Version },
                PurchaseSearch = ReadSearch(entities, company),
                Offset = offset, NextOffset = queue?.Next ?? fleet?.Next, QueuedSlots = queue?.Total, VehicleSlots = fleet?.Total,
                QueuedTrips = queue?.Entries ?? new(), BuyingTrucks = fleet?.Entries ?? new()
            };
        }

        private static Search? ReadSearch(EntityManager entities, Entity company)
        {
            if (!entities.TryGetComponent<ResourceBuyer>(company, out var request) || request.m_Payer != company ||
                request.m_ResourceNeeded == Resource.NoResource || request.m_AmountNeeded <= 0) return null;
            string pathState = "unavailable";
            Entity seller = Entity.Null, building = Entity.Null;
            if (entities.TryGetComponent<PathInformation>(company, out var path))
            {
                pathState = NativeDeliveryTruck.PathState(path.m_State);
                if (pathState == "noFailureFlag")
                {
                    if (path.m_TotalCost < 0f) pathState = "failed";
                    else (seller, building) = SellerLocation(entities, path.m_Destination);
                }
            }
            return new Search {
                ResourceName = request.m_ResourceNeeded.ToString(), Requested = request.m_AmountNeeded, PathState = pathState,
                CandidateSeller = seller == Entity.Null ? null : new() { Index = seller.Index, Version = seller.Version },
                CandidateBuilding = building == Entity.Null ? null : new() { Index = building.Index, Version = building.Version }
            };
        }

        private static Trip? ReadTrip(EntityManager entities, Entity company, TripNeeded trip, int slot)
        {
            if ((trip.m_Purpose != Purpose.Shopping && trip.m_Purpose != Purpose.CompanyShopping) ||
                trip.m_Data <= 0 || trip.m_Resource == Resource.NoResource) return null;
            var (seller, building) = SellerLocation(entities, trip.m_TargetAgent);
            return new Trip {
                Slot = slot, ResourceName = trip.m_Resource.ToString(), ScheduledPickup = trip.m_Data,
                Seller = seller == Entity.Null ? null : new() { Index = seller.Index, Version = seller.Version },
                SellerBuilding = building == Entity.Null ? null : new() { Index = building.Index, Version = building.Version }
            };
        }

        private static (Entity Seller, Entity Building) SellerLocation(EntityManager entities, Entity seller)
        {
            if (!NativeEntityRead.Published(entities, seller)) return (Entity.Null, Entity.Null);
            var building = entities.TryGetComponent<PropertyRenter>(seller, out var renter) ? renter.m_Property : seller;
            return (seller, NativeEntityRead.Published(entities, building) && entities.HasComponent<Building>(building) ? building : Entity.Null);
        }

        private static Truck? ReadTruck(EntityManager entities, Entity company, OwnedVehicle row, int slot)
        {
            var vehicle = row.m_Vehicle;
            if (!NativeEntityRead.Published(entities, vehicle) || !entities.TryGetComponent<DeliveryTruck>(vehicle, out var truck) ||
                (truck.m_State & DeliveryTruckFlags.DummyTraffic) != 0 ||
                !entities.TryGetComponent<Owner>(vehicle, out var owner) || owner.m_Owner != company) return null;
            if (entities.TryGetComponent<Controller>(vehicle, out var controller) && controller.m_Controller != vehicle) return null;

            bool buying = (truck.m_State & DeliveryTruckFlags.Buying) != 0;
            bool returning = (truck.m_State & DeliveryTruckFlags.Returning) != 0;
            bool cancelled = (truck.m_State & DeliveryTruckFlags.TransactionCancelled) != 0;
            bool allowPickup = !returning && !cancelled;
            if (!buying && !allowPickup) return null;

            var cargo = new Cargo(buying, allowPickup);
            string? cargoReason = NativeDeliveryTruck.ReadCargo(entities, vehicle, truck, ref cargo) ?? cargo.Reason;
            if (!buying && !cargo.HasReturnPickup) return null;
            bool targetKnown = entities.TryGetComponent<Target>(vehicle, out var target) && NativeEntityRead.Published(entities, target.m_Target);
            return new Truck {
                Slot = slot, Vehicle = new() { Index = vehicle.Index, Version = vehicle.Version },
                Target = targetKnown ? new() { Index = target.m_Target.Index, Version = target.m_Target.Version } : null,
                Returning = returning, Cancelled = cancelled,
                PathState = entities.TryGetComponent<PathOwner>(vehicle, out var path) ? NativeDeliveryTruck.PathState(path.m_State) : "unavailable",
                Cargo = cargoReason == null ? cargo.Rows ?? new() : new(), CargoReason = cargoReason
            };
        }

        private struct Cargo : NativeDeliveryTruck.ICargoReader
        {
            // Keep the existing result revision's resource bound across the whole assembly.
            private const int MaximumResources = 16;
            private readonly bool buying;
            private readonly bool allowPickup;
            internal List<Freight>? Rows;
            internal bool HasReturnPickup;
            internal string? Reason;

            internal Cargo(bool buying, bool allowPickup)
            {
                this.buying = buying;
                this.allowPickup = allowPickup;
                Rows = null;
                HasReturnPickup = false;
                Reason = null;
            }

            public void Read(EntityManager entities, Entity vehicle, DeliveryTruck truck)
            {
                bool loaded = (truck.m_State & DeliveryTruckFlags.Loaded) != 0;
                if (buying && (loaded || allowPickup)) Add(truck.m_Resource, truck.m_Amount, loaded);

                // The native delivery transition consumes ReturnLoad after unloading each member.
                if (!loaded || !allowPickup || !entities.TryGetComponent<ReturnLoad>(vehicle, out var pickup) ||
                    pickup.m_Resource == Resource.NoResource || pickup.m_Amount == 0) return;
                HasReturnPickup = true;
                Add(pickup.m_Resource, pickup.m_Amount, loaded: false);
            }

            private void Add(Resource resource, int amount, bool loaded)
            {
                if (resource == Resource.NoResource || amount == 0 || Reason != null) return;
                if (amount < 0) { Reason = "INVALID_QUANTITY"; return; }

                var rows = Rows ??= new();
                var name = resource.ToString();
                int index = 0;
                while (index < rows.Count && rows[index].ResourceName != name) index++;
                if (index == rows.Count)
                {
                    if (rows.Count == MaximumResources) { Reason = "CARGO_RESOURCE_LIMIT"; return; }
                    rows.Add(new Freight { ResourceName = name });
                }
                if (loaded) rows[index].Loaded += amount;
                else rows[index].PlannedPickup += amount;
            }
        }

        internal static IndustrySupplyResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
