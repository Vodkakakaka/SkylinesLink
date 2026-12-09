using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.City;
using Game.Prefabs;
using Game.Simulation;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Fee = SkylinesLink.Contracts.EconomyServicesResultServicesFeesItem;
using Service = SkylinesLink.Contracts.EconomyServicesResultServicesServicesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeEconomyServices
    {
        private const int MaximumEntries = 64;

        internal static EconomyServicesResult Capture(World world, EntityReadQuery query, Entity target, uint frame)
        {
            if (world.GetExistingSystemManaged<CityServiceBudgetSystem>() is not { } budgets ||
                world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs ||
                world.GetExistingSystemManaged<CitySystem>() is not { } city)
                return Unavailable("SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            if (!NativeEntityRead.Published(entities, city.City)) return Unavailable("SOURCE_UNAVAILABLE");

            List<Service> services;
            List<Fee>? fees = null;
            if (query.Index > 0)
            {
                var service = Read(entities, budgets, prefabs, target);
                if (service == null) return Unavailable("SERVICE_UNAVAILABLE");
                services = new List<Service>(1) { service };
                fees = ReadFees(entities, city.City, target);
            }
            else
            {
                using var directory = entities.CreateEntityQuery(ComponentType.ReadOnly<PrefabData>(),
                    ComponentType.ReadOnly<UIObjectData>(), ComponentType.ReadOnly<ServiceData>());
                int count = directory.CalculateEntityCount();
                if (count > MaximumEntries) return Unavailable("WORK_LIMIT");

                services = new List<Service>(count);
                using var entries = directory.ToEntityArray(Allocator.Temp);
                foreach (var entry in entries)
                {
                    var service = Read(entities, budgets, prefabs, entry);
                    if (service == null) return Unavailable("SERVICE_CATALOG_UNAVAILABLE");
                    services.Add(service);
                }
                services.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
            }

            return new EconomyServicesResultServices {
                Kind = "services",
                Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                SimulationFrame = frame,
                Services = services,
                Fees = fees,
            };
        }

        private static Service? Read(EntityManager entities, CityServiceBudgetSystem budgets, PrefabSystem prefabs, Entity entry)
        {
            if (!NativeEntityRead.Published(entities, entry) || !entities.HasComponent<UIObjectData>(entry) ||
                !entities.HasComponent<PrefabData>(entry) || !entities.IsComponentEnabled<PrefabData>(entry) ||
                !entities.TryGetComponent<ServiceData>(entry, out var data) ||
                !prefabs.TryGetPrefab<PrefabBase>(entry, out var prefab) || prefab.name.Length is 0 or > 256)
                return null;

            int percent = budgets.GetServiceBudget(entry);
            return new Service {
                ServicePrefab = new() { Index = entry.Index, Version = entry.Version },
                Name = prefab.name,
                Category = data.m_Service.ToString(),
                Locked = entities.HasEnabledComponent<Locked>(entry),
                BudgetAdjustable = data.m_BudgetAdjustable,
                BudgetPercent = percent,
                EfficiencyPercent = budgets.GetServiceEfficiency(entry, percent),
            };
        }

        private static List<Fee>? ReadFees(EntityManager entities, Entity city, Entity service)
        {
            if (!entities.TryGetBuffer<CollectedCityServiceFeeData>(service, true, out var resources) ||
                resources.Length > MaximumEntries ||
                !entities.TryGetBuffer<ServiceFee>(city, true, out var rates) || rates.Length > MaximumEntries)
                return null;

            using var lookup = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<ServiceFeeParameterData>() },
                Options = EntityQueryOptions.IncludeSystems
            });
            bool hasParameters = lookup.TryGetSingleton<ServiceFeeParameterData>(out var parameters);
            var entries = new List<Fee>(resources.Length);
            foreach (var item in resources)
            {
                int index = item.m_PlayerResource;
                if ((uint)index >= (uint)PlayerResource.Count) continue;
                var resource = (PlayerResource)index;
                if (resource is PlayerResource.Parking or PlayerResource.PublicTransport) continue;

                var limits = parameters.GetFeeParameters(resource);
                double? maximum = hasParameters ? Finite(limits.m_Max) : null;
                double? rate = ServiceFeeSystem.TryGetFee(resource, rates, out float configured) ? Finite(configured) : null;
                entries.Add(new Fee {
                    Resource = resource.ToString(),
                    Rate = rate,
                    MinRate = maximum.HasValue ? 0.0 : null,
                    MaxRate = maximum,
                    Adjustable = maximum.HasValue ? limits.m_Adjustable : null,
                });
            }
            return entries;
        }

        private static double? Finite(float value) => float.IsNaN(value) || float.IsInfinity(value) ? null : (double?)value;
        internal static EconomyServicesResultUnavailable Unavailable(string reason) =>
            new() { Kind = "unavailable", Reason = reason };
    }
}
