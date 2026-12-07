using System.Collections.Generic;
using Colossal.Entities;
using Game.Prefabs;
using Game.Vehicles;
using Unity.Entities;
using Load = SkylinesLink.Contracts.TransportLineVehiclesResultTransportVehiclesEntriesItemLoad;
using ObservedLoad = SkylinesLink.Contracts.TransportLineVehiclesResultTransportVehiclesEntriesItemLoadObserved;
using UnavailableLoad = SkylinesLink.Contracts.TransportLineVehiclesResultTransportVehiclesEntriesItemLoadUnavailable;
using Pet = Game.Creatures.Pet;
using Resources = Game.Economy.Resources;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeTransportVehicleLoads
    {
        internal const int PageWorkLimit = 8192;
        private const int MaximumLayoutMembers = 64;

        internal static string? Prepare(EntityManager entities, Entity line, out bool cargo)
        {
            cargo = false;
            using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.ReadOnly<TransportLineData>(), ComponentType.ReadOnly<LayoutElement>(),
                ComponentType.ReadOnly<Controller>(), ComponentType.ReadOnly<Passenger>(), ComponentType.ReadOnly<Pet>(),
                ComponentType.ReadOnly<Resources>(), ComponentType.ReadOnly<PublicTransportVehicleData>(),
                ComponentType.ReadOnly<CargoTransportVehicleData>());
            var writers = source.GetDependency();
            if (!writers.IsCompleted) return "SOURCE_BUSY";
            writers.Complete();
            if (!entities.TryGetComponent<PrefabRef>(line, out var prefab) ||
                !NativePlacementAssets.IsRegisteredEntity(entities, prefab.m_Prefab) ||
                !entities.TryGetComponent<TransportLineData>(prefab.m_Prefab, out var data) ||
                (!data.m_PassengerTransport && !data.m_CargoTransport))
                return "LINE_MODE_UNAVAILABLE";
            cargo = data.m_CargoTransport;
            return null;
        }

        internal static Load Capture(EntityManager entities, Entity vehicle, bool cargo, ref int remaining)
        {
            if (entities.TryGetComponent<Controller>(vehicle, out var controller) &&
                controller.m_Controller != Entity.Null && controller.m_Controller != vehicle)
                return Unavailable("LAYOUT_UNAVAILABLE");

            bool hasLayout = entities.TryGetBuffer<LayoutElement>(vehicle, true, out var layout);
            int members = hasLayout ? layout.Length : 1;
            if (members == 0) return Unavailable("LAYOUT_UNAVAILABLE");
            if (members > MaximumLayoutMembers || members > remaining) return Unavailable("LOAD_WORK_LIMIT");
            remaining -= members;

            // LayoutElement owns the native member order. Count each confirmed member once.
            var seen = members > 1 ? new HashSet<Entity>() : null;
            var total = new Totals();
            for (int index = 0; index < members; index++)
            {
                Entity member = hasLayout ? layout[index].m_Vehicle : vehicle;
                if (member != vehicle && (members == 1 || !NativeEntityRead.Published(entities, member) ||
                    !entities.TryGetComponent<Controller>(member, out var owner) || owner.m_Controller != vehicle))
                    return Unavailable("LAYOUT_UNAVAILABLE");
                if (seen != null && !seen.Add(member)) return Unavailable("LAYOUT_UNAVAILABLE");
                if (Accumulate(entities, member, cargo, ref remaining, ref total) is { } reason)
                    return Unavailable(reason);
            }

            if (seen != null && !seen.Contains(vehicle)) return Unavailable("LAYOUT_UNAVAILABLE");
            return total.Capacity is long capacity
                ? new ObservedLoad { Kind = "observed", Unit = cargo ? "resourceUnits" : "passengers",
                    Onboard = total.Onboard, Capacity = capacity }
                : Unavailable("LOAD_UNAVAILABLE");
        }

        private static string? Accumulate(EntityManager entities, Entity member, bool cargo, ref int remaining, ref Totals total)
        {
            if (!entities.TryGetComponent<PrefabRef>(member, out var prefab) ||
                !NativePlacementAssets.IsRegisteredEntity(entities, prefab.m_Prefab))
                return "LOAD_UNAVAILABLE";

            int? capacity = cargo
                ? entities.TryGetComponent<CargoTransportVehicleData>(prefab.m_Prefab, out var freight) ? freight.m_CargoCapacity : null
                : entities.TryGetComponent<PublicTransportVehicleData>(prefab.m_Prefab, out var transit) ? transit.m_PassengerCapacity : null;
            if (capacity is < 0) return "LOAD_UNAVAILABLE";
            if (capacity is int known) total.Capacity = (total.Capacity ?? 0) + known;

            if (cargo && entities.TryGetBuffer<Resources>(member, true, out var resources))
            {
                if (resources.Length > remaining) return "LOAD_WORK_LIMIT";
                remaining -= resources.Length;
                foreach (var resource in resources)
                {
                    if (resource.m_Amount < 0) return "LOAD_UNAVAILABLE";
                    total.Onboard += resource.m_Amount;
                }
                return null;
            }
            if (!cargo && entities.TryGetBuffer<Passenger>(member, true, out var passengers))
            {
                if (passengers.Length > remaining) return "LOAD_WORK_LIMIT";
                remaining -= passengers.Length;
                foreach (var passenger in passengers)
                {
                    if (!entities.Exists(passenger.m_Passenger)) return "LOAD_UNAVAILABLE";
                    if (!entities.HasComponent<Pet>(passenger.m_Passenger)) total.Onboard++;
                }
                return null;
            }
            return capacity is > 0 ? "LOAD_UNAVAILABLE" : null;
        }

        internal static UnavailableLoad Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };

        private struct Totals
        {
            internal long Onboard;
            internal long? Capacity;
        }
    }
}
