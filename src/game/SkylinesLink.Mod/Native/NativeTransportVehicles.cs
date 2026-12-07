using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Pathfind;
using Game.Prefabs;
using Game.Routes;
using Game.Vehicles;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using CargoTransport = Game.Vehicles.CargoTransport;
using PublicTransport = Game.Vehicles.PublicTransport;
using FleetEntry = SkylinesLink.Contracts.TransportLineVehiclesResultTransportVehiclesEntriesItem;
using Navigation = SkylinesLink.Contracts.TransportLineVehiclesResultTransportVehiclesEntriesItemNavigation;
using ObservedNavigation = SkylinesLink.Contracts.TransportLineVehiclesResultTransportVehiclesEntriesItemNavigationObserved;
using UnavailableNavigation = SkylinesLink.Contracts.TransportLineVehiclesResultTransportVehiclesEntriesItemNavigationUnavailable;
using SelectionEntry = SkylinesLink.Contracts.TransportLineVehiclesResultTransportVehicleSelectionEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeTransportVehicles
    {
        internal static TransportLineVehiclesResult Capture(World world, Entity line, EntityReadQuery request, uint frame)
        {
            var entities = world.EntityManager;
            if (!NativeTransportLines.IsTransportLine(entities, line)) return Unavailable("NOT_TRANSPORT_LINE");
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs) return Unavailable("SOURCE_UNAVAILABLE");
            return request.TransportView == "selection"
                ? CaptureSelection(entities, prefabs, line, request, frame)
                : CaptureRegistered(entities, prefabs, line, request, frame);
        }

        private static TransportLineVehiclesResult CaptureSelection(EntityManager entities, PrefabSystem prefabs, Entity line,
            EntityReadQuery request, uint frame)
        {
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<VehicleModel>(), ComponentType.ReadOnly<PrefabData>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();
            if (!entities.TryGetBuffer<VehicleModel>(line, true, out var models)) return Unavailable("VEHICLE_SELECTION_UNAVAILABLE");

            int offset = request.PageOffset;
            if (offset > models.Length) return Unavailable("TRANSPORT_VEHICLE_WINDOW_CHANGED");
            int end = offset + Math.Min(EntityReadBroker.WindowSize, models.Length - offset);
            var entries = new List<SelectionEntry>(end - offset);
            // The native selection panel reads the two columns independently.
            for (int slot = offset; slot < end; slot++)
            {
                var model = models[slot];
                var primary = ReadModel(entities, prefabs, model.m_PrimaryPrefab, allowUnset: true);
                var secondary = ReadModel(entities, prefabs, model.m_SecondaryPrefab, allowUnset: true);
                entries.Add(new SelectionEntry {
                    Slot = slot,
                    Primary = new() { State = primary.State, NativeId = primary.NativeId,
                        Prefab = primary.Prefab is { } p ? new() { Index = p.Index, Version = p.Version } : null },
                    Secondary = new() { State = secondary.State, NativeId = secondary.NativeId,
                        Prefab = secondary.Prefab is { } s ? new() { Index = s.Index, Version = s.Version } : null },
                });
            }
            return new TransportLineVehiclesResultTransportVehicleSelection {
                Kind = "transportVehicleSelection", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                Line = new() { Index = line.Index, Version = line.Version }, SimulationFrame = frame, Offset = offset,
                TotalSlots = models.Length, NextOffset = end < models.Length ? end : (long?)null, Entries = entries
            };
        }

        private static TransportLineVehiclesResult CaptureRegistered(EntityManager entities, PrefabSystem prefabs, Entity line,
            EntityReadQuery request, uint frame)
        {
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<RouteVehicle>(), ComponentType.ReadOnly<CurrentRoute>(),
                ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<PublicTransport>(),
                ComponentType.ReadOnly<CargoTransport>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();
            if (!entities.TryGetBuffer<RouteVehicle>(line, true, out var roster)) return Unavailable("VEHICLE_ROSTER_UNAVAILABLE");

            int offset = request.PageOffset;
            if (offset > roster.Length) return Unavailable("TRANSPORT_VEHICLE_WINDOW_CHANGED");
            int end = offset + Math.Min(EntityReadBroker.WindowSize, roster.Length - offset);
            var entries = new List<FleetEntry>(end - offset);
            bool navigationReady = offset < end && PrepareNavigation(entities);
            DynamicBuffer<RouteWaypoint> waypoints = default;
            if (navigationReady) entities.TryGetBuffer<RouteWaypoint>(line, true, out waypoints);
            bool includeLoad = request.TransportView == "load";
            bool cargo = false;
            int loadBudget = NativeTransportVehicleLoads.PageWorkLimit;
            string? loadBlocked = includeLoad && offset < end ? NativeTransportVehicleLoads.Prepare(entities, line, out cargo) : null;
            for (int slot = offset; slot < end; slot++)
            {
                Entity vehicle = roster[slot].m_Vehicle;
                var entry = ReadVehicle(entities, prefabs, line, vehicle, slot);
                if (entry.Vehicle != null)
                {
                    entry.Navigation = navigationReady ? ReadNavigation(entities, line, vehicle, waypoints)
                        : new UnavailableNavigation { Kind = "unavailable", Reason = "SOURCE_BUSY" };
                    if (includeLoad)
                        entry.Load = new(loadBlocked != null ? NativeTransportVehicleLoads.Unavailable(loadBlocked)
                            : NativeTransportVehicleLoads.Capture(entities, vehicle, cargo, ref loadBudget));
                }
                entries.Add(entry);
            }
            return new TransportLineVehiclesResultTransportVehicles {
                Kind = "transportVehicles", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                Line = new() { Index = line.Index, Version = line.Version }, SimulationFrame = frame, Offset = offset,
                TotalSlots = roster.Length, NextOffset = end < roster.Length ? end : (long?)null, Entries = entries
            };
        }

        private static bool PrepareNavigation(EntityManager entities)
        {
            using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<Target>(), ComponentType.ReadOnly<PathOwner>(),
                ComponentType.ReadOnly<RouteWaypoint>(), ComponentType.ReadOnly<Waypoint>(), ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<Connected>());
            var writers = source.GetDependency();
            if (!writers.IsCompleted) return false;
            writers.Complete();
            return true;
        }

        private static Navigation ReadNavigation(EntityManager entities, Entity line, Entity vehicle, DynamicBuffer<RouteWaypoint> waypoints)
        {
            string? pathState = entities.TryGetComponent<PathOwner>(vehicle, out var path) ? NativePathState.Describe(path.m_State) : null;
            Entity target = entities.TryGetComponent<Target>(vehicle, out var destination) &&
                NativeEntityRead.Published(entities, destination.m_Target) ? destination.m_Target : Entity.Null;
            if (pathState == null && target == Entity.Null)
                return new UnavailableNavigation { Kind = "unavailable", Reason = "NAVIGATION_UNAVAILABLE" };

            var result = new ObservedNavigation { Kind = "observed", PathState = pathState,
                Target = target == Entity.Null ? null : new() { Index = target.Index, Version = target.Version } };
            // A generic native target can point outside the route. Only its exact
            // registered waypoint can identify a stop, even on a repeated loop.
            if (target != Entity.Null && waypoints.IsCreated &&
                entities.TryGetComponent<Waypoint>(target, out var waypoint) &&
                (uint)waypoint.m_Index < (uint)waypoints.Length && waypoints[waypoint.m_Index].m_Waypoint == target &&
                entities.TryGetComponent<Owner>(target, out var owner) && owner.m_Owner == line)
            {
                result.WaypointSlot = waypoint.m_Index;
                if (entities.TryGetComponent<Connected>(target, out var connection) &&
                    NativeEntityRead.Published(entities, connection.m_Connected) &&
                    (entities.HasComponent<Game.Routes.TransportStop>(connection.m_Connected) || entities.HasComponent<Game.Routes.WorkStop>(connection.m_Connected)))
                    result.ConnectedStop = new() { Index = connection.m_Connected.Index, Version = connection.m_Connected.Version };
            }
            return result;
        }

        private static FleetEntry ReadVehicle(EntityManager entities, PrefabSystem prefabs, Entity line, Entity vehicle, int slot)
        {
            if (!NativeEntityRead.Published(entities, vehicle))
                return new FleetEntry { Slot = slot, Reason = "VEHICLE_UNAVAILABLE" };
            // The simulation removes entries whose current route no longer matches.
            if (!entities.TryGetComponent<CurrentRoute>(vehicle, out var route) || route.m_Route != line)
                return new FleetEntry { Slot = slot, Reason = "VEHICLE_ROUTE_CHANGED" };

            entities.TryGetComponent<PrefabRef>(vehicle, out var prefab);
            var model = ReadModel(entities, prefabs, prefab.m_Prefab, allowUnset: false);
            var entry = new FleetEntry {
                Slot = slot, Vehicle = new() { Index = vehicle.Index, Version = vehicle.Version },
                Model = new() { State = model.State, NativeId = model.NativeId,
                    Prefab = model.Prefab is { } p ? new() { Index = p.Index, Version = p.Version } : null }
            };
            if (entities.TryGetComponent<PublicTransport>(vehicle, out var passenger))
            {
                var state = passenger.m_State;
                entry.PassengerActivity = new() {
                    EnRoute = (state & PublicTransportFlags.EnRoute) != 0, Arriving = (state & PublicTransportFlags.Arriving) != 0,
                    Boarding = (state & PublicTransportFlags.Boarding) != 0, Returning = (state & PublicTransportFlags.Returning) != 0,
                    LeavingLine = (state & PublicTransportFlags.AbandonRoute) != 0, Testing = (state & PublicTransportFlags.Testing) != 0,
                };
            }
            if (entities.TryGetComponent<CargoTransport>(vehicle, out var cargo))
            {
                var state = cargo.m_State;
                entry.CargoActivity = new() {
                    EnRoute = (state & CargoTransportFlags.EnRoute) != 0, Arriving = (state & CargoTransportFlags.Arriving) != 0,
                    Boarding = (state & CargoTransportFlags.Boarding) != 0, Returning = (state & CargoTransportFlags.Returning) != 0,
                    LeavingLine = (state & CargoTransportFlags.AbandonRoute) != 0, Testing = (state & CargoTransportFlags.Testing) != 0,
                };
            }
            return entry;
        }

        internal static (string State, Entity? Prefab, string? NativeId) ReadModel(EntityManager entities, PrefabSystem prefabs,
            Entity entity, bool allowUnset)
        {
            if (allowUnset && entity == Entity.Null) return ("unset", null, null);
            if (!NativePlacementAssets.IsRegisteredEntity(entities, entity) ||
                !NativePlacementAssets.TryGetRegistration(prefabs, entity, out var prefab) || prefab is not VehiclePrefab)
                return ("unresolved", null, null);
            return ("resolved", entity, NativePlacementAssets.ReadNativeId(prefabs, prefab));
        }

        internal static TransportLineVehiclesResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
