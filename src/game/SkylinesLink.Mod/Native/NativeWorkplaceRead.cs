using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Buildings;
using Game.Citizens;
using Game.Companies;
using Game.Common;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using EmployeeRow = SkylinesLink.Contracts.WorkplaceResultV2WorkplaceEntriesItem;
using TripResident = Game.Creatures.Resident;
using EmployerRow = SkylinesLink.Contracts.WorkplaceResultV2WorkplacesEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeWorkplaceRead
    {
        internal static WorkplaceResultV2 Capture(EntityManager entities, Entity building, EntityReadQuery query, uint frame)
        {
            if (!entities.HasComponent<Building>(building)) return Unavailable("NOT_BUILDING");

            // These queries only observe component writers. They never enumerate entities.
            using var sources = query.RelatedEntity.HasValue
                ? entities.CreateEntityQuery(ComponentType.ReadOnly<WorkProvider>(), ComponentType.ReadOnly<PropertyRenter>(),
                    ComponentType.ReadOnly<Employee>(), ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<Worker>(),
                    ComponentType.ReadOnly<CurrentBuilding>())
                : entities.CreateEntityQuery(ComponentType.ReadOnly<Renter>(), ComponentType.ReadOnly<WorkProvider>(),
                    ComponentType.ReadOnly<PropertyRenter>());
            var writers = sources.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();

            if (query.RelatedEntity is { } selected)
            {
                var employer = new Entity { Index = selected.Index, Version = selected.Version };
                if (!NativeEntityRead.Published(entities, employer)) return Unavailable("EMPLOYER_UNAVAILABLE");
                if (!entities.TryGetComponent<WorkProvider>(employer, out var provider)) return Unavailable("NOT_EMPLOYER");
                if (WorkplaceBuilding(entities, employer) != building) return Unavailable("EMPLOYER_MOVED");
                return ReadEmployees(entities, query, building, employer, provider, frame);
            }
            return ReadEmployers(entities, query, building, frame);
        }

        private static WorkplaceResultV2Workplaces ReadEmployers(EntityManager entities, EntityReadQuery query, Entity building, uint frame)
        {
            int offset = query.PageOffset;
            var result = new WorkplaceResultV2Workplaces {
                Kind = "workplaces",
                Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Building = new() { Index = building.Index, Version = building.Version },
                SimulationFrame = frame,
                DirectEmployer = entities.HasComponent<WorkProvider>(building) && WorkplaceBuilding(entities, building) == building,
                Offset = offset,
                Entries = new List<EmployerRow>()
            };
            if (!entities.HasBuffer<Renter>(building)) return result;

            var renters = entities.GetBuffer<Renter>(building, isReadOnly: true);
            result.TotalSlots = renters.Length;
            int end = WindowEnd(offset, renters.Length);
            if (end < renters.Length) result.NextOffset = end;
            for (int slot = offset; slot < end; slot++)
            {
                var employer = renters[slot].m_Renter;
                if (employer == building || !NativeEntityRead.Published(entities, employer) ||
                    !entities.HasComponent<WorkProvider>(employer) || WorkplaceBuilding(entities, employer) != building) continue;
                result.Entries.Add(new EmployerRow {
                    Slot = slot, Employer = new() { Index = employer.Index, Version = employer.Version }
                });
            }
            return result;
        }

        private static WorkplaceResultV2Workplace ReadEmployees(EntityManager entities, EntityReadQuery query, Entity building,
            Entity employer, WorkProvider provider, uint frame)
        {
            int offset = query.PageOffset;
            var result = new WorkplaceResultV2Workplace {
                Kind = "workplace",
                Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Building = new() { Index = building.Index, Version = building.Version },
                Employer = new() { Index = employer.Index, Version = employer.Version },
                SimulationFrame = frame,
                MaximumWorkers = provider.m_MaxWorkers >= 0 ? provider.m_MaxWorkers : (long?)null,
                Offset = offset,
                Entries = new List<EmployeeRow>()
            };
            if (!entities.HasBuffer<Employee>(employer)) return result;

            var employees = entities.GetBuffer<Employee>(employer, isReadOnly: true);
            result.TotalSlots = employees.Length;
            int end = WindowEnd(offset, employees.Length);
            if (end < employees.Length) result.NextOffset = end;
            bool observeWorkActivity = end > offset && WorkActivityReady(entities);
            for (int slot = offset; slot < end; slot++)
            {
                var citizen = employees[slot].m_Worker;
                var row = new EmployeeRow { Slot = slot };
                if (NativeEntityRead.Published(entities, citizen) && entities.TryGetComponent<Citizen>(citizen, out var resident))
                {
                    row.Citizen = new() { Index = citizen.Index, Version = citizen.Version };
                    int education = resident.GetEducationLevel();
                    if (education is >= 0 and <= 4) row.WorkerEducationLevel = education;
                    if (entities.TryGetComponent<Worker>(citizen, out var worker) &&
                        NativeEntityRead.Published(entities, worker.m_Workplace))
                    {
                        row.AssignedToEmployer = worker.m_Workplace == employer;
                        if (row.AssignedToEmployer == true && worker.m_Level <= 4) row.JobEducationLevel = worker.m_Level;
                    }
                    if (entities.TryGetComponent<CurrentBuilding>(citizen, out var presence) &&
                        NativeEntityRead.Published(entities, presence.m_CurrentBuilding) &&
                        entities.HasComponent<Building>(presence.m_CurrentBuilding))
                        row.InEmployerBuilding = presence.m_CurrentBuilding == building;
                    if (observeWorkActivity && row.AssignedToEmployer == true)
                        row.WorkActivity = ReadWorkActivity(entities, citizen, employer, building, row.InEmployerBuilding == true);
                }
                result.Entries.Add(row);
            }
            return result;
        }

        private static bool WorkActivityReady(EntityManager entities)
        {
            using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<TravelPurpose>(), ComponentType.ReadOnly<Arrived>(),
                ComponentType.ReadOnly<CurrentTransport>(), ComponentType.ReadOnly<TripResident>(), ComponentType.ReadOnly<Target>());
            var writers = source.GetDependency();
            if (!writers.IsCompleted) return false;
            writers.Complete();
            return true;
        }

        private static string? ReadWorkActivity(EntityManager entities, Entity citizen, Entity employer, Entity building, bool inBuilding)
        {
            if (!entities.TryGetComponent<TravelPurpose>(citizen, out var travel)) return null;
            if (travel.m_Purpose == Purpose.Working) return inBuilding ? "workingAtEmployer" : null;
            if (travel.m_Purpose != Purpose.GoingToWork) return null;
            if (inBuilding && entities.HasComponent<Arrived>(citizen) && entities.IsComponentEnabled<Arrived>(citizen))
                return "arrivedAtEmployer";

            if (entities.TryGetComponent<CurrentTransport>(citizen, out var transport) &&
                NativeEntityRead.Published(entities, transport.m_CurrentTransport) &&
                entities.TryGetComponent<TripResident>(transport.m_CurrentTransport, out var trip) && trip.m_Citizen == citizen &&
                entities.TryGetComponent<Target>(transport.m_CurrentTransport, out var target) &&
                (target.m_Target == building || target.m_Target == employer))
                return "travellingToEmployer";
            return "workTripPurpose";
        }

        private static Entity WorkplaceBuilding(EntityManager entities, Entity employer) =>
            entities.TryGetComponent<PropertyRenter>(employer, out var renter) ? renter.m_Property :
            entities.HasComponent<Building>(employer) ? employer : Entity.Null;

        private static int WindowEnd(int offset, int total) =>
            offset + Math.Min(EntityReadBroker.WindowSize, Math.Max(0, total - offset));

        internal static WorkplaceResultV2Unavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
