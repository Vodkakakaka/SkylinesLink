using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game;
using Game.City;
using Game.Prefabs;
using Game.Simulation;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Operations;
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

        internal static EconomyServiceFeeFinished SetFee(UpdateSystem update, WorldContextTracker? context, string id,
            WorldContextSnapshot scope, EconomyServiceFeeTarget target, Action<Action> applyIfCurrent)
        {
            if (NativeMenuBindings.ReadCityMutationContext(update, scope, out var world, out _) is { } blocked)
                return Rejected(blocked);
            if (world.GetExistingSystemManaged<CitySystem>() is not { } citySystem ||
                context?.Read() is not { } currentScope || currentScope.State != "ready" ||
                currentScope.InstanceId != scope.InstanceId || currentScope.Generation != scope.Generation)
                return Rejected("SERVICE_FEE_SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            var service = new Entity { Index = target.Index, Version = target.Version };
            if (!TryServiceData(entities, service, out _) || entities.HasEnabledComponent<Locked>(service))
                return Rejected("SERVICE_UNAVAILABLE_OR_LOCKED");
            var city = citySystem.City;
            if (!NativeEntityRead.Published(entities, city) ||
                !Enum.TryParse(target.Resource, out PlayerResource resource) ||
                resource.ToString() != target.Resource || !CityFee(resource) ||
                !entities.TryGetBuffer<CollectedCityServiceFeeData>(service, true, out var resources) ||
                !entities.TryGetBuffer<ServiceFee>(city, true, out var currentRates) ||
                resources.Length > MaximumEntries || currentRates.Length > MaximumEntries)
                return Rejected("SERVICE_FEE_UNAVAILABLE");

            bool belongsToService = false;
            foreach (var item in resources)
                if (item.m_PlayerResource == (int)resource) { belongsToService = true; break; }
            if (!belongsToService || !TryFeeParameters(entities, out var parameters))
                return Rejected("SERVICE_FEE_UNAVAILABLE");

            var limits = parameters.GetFeeParameters(resource);
            if (!limits.m_Adjustable) return Rejected("SERVICE_FEE_FIXED");
            if (Finite(limits.m_Max) is not double maximum || maximum < target.DesiredRate)
                return Rejected("SERVICE_FEE_OUT_OF_RANGE");
            if (!ServiceFeeSystem.TryGetFee(resource, currentRates, out float current) ||
                Finite(current) == null || current < 0)
                return Rejected("SERVICE_FEE_UNAVAILABLE");
            if (current != target.ExpectedRate) return Rejected("SERVICE_FEE_CHANGED");
            if (current == target.DesiredRate)
                return new(id, SubmissionKnowledge.NotSubmitted, "SERVICE_FEE_UNCHANGED", current);

            bool invoked = false;
            applyIfCurrent(() =>
            {
                invoked = true;
                ServiceFeeSystem.SetFee(resource, entities.GetBuffer<ServiceFee>(city), target.DesiredRate);
            });
            if (!invoked) return Rejected("SERVICE_FEE_COMMIT_REJECTED");
            if (!ServiceFeeSystem.TryGetFee(resource, entities.GetBuffer<ServiceFee>(city, true), out float observed) ||
                observed != target.DesiredRate)
                return new(id, SubmissionKnowledge.Submitted, "SERVICE_FEE_UNCONFIRMED");
            return new(id, SubmissionKnowledge.Submitted, "SERVICE_FEE_APPLIED", observed);

            EconomyServiceFeeFinished Rejected(string reason) => new(id, SubmissionKnowledge.NotSubmitted, reason);
        }

        internal static EconomyServiceBudgetFinished SetBudget(UpdateSystem update, string id, WorldContextSnapshot scope,
            EconomyServiceBudgetTarget target, Action<Action> applyIfCurrent)
        {
            if (NativeMenuBindings.ReadCityMutationContext(update, scope, out var world, out _) is { } blocked)
                return Rejected(blocked);
            if (world.GetExistingSystemManaged<CityServiceBudgetSystem>() is not { } budgets ||
                world.GetExistingSystemManaged<CitySystem>() is not { } city ||
                !NativeEntityRead.Published(world.EntityManager, city.City))
                return Rejected("SERVICE_BUDGET_UNAVAILABLE");

            var entities = world.EntityManager;
            var service = new Entity { Index = target.Index, Version = target.Version };
            if (!TryServiceData(entities, service, out var data) || entities.HasEnabledComponent<Locked>(service))
                return Rejected("SERVICE_UNAVAILABLE_OR_LOCKED");
            if (!data.m_BudgetAdjustable) return Rejected("SERVICE_BUDGET_FIXED");

            int original = budgets.GetServiceBudget(service);
            if (original <= 0) return Rejected("SERVICE_BUDGET_UNAVAILABLE");
            if (original != target.ExpectedPercent) return Rejected("SERVICE_BUDGET_CHANGED");
            if (original == target.DesiredPercent)
                return new(id, SubmissionKnowledge.NotSubmitted, "SERVICE_BUDGET_UNCHANGED", original);

            bool invoked = false;
            applyIfCurrent(() =>
            {
                invoked = true;
                budgets.SetServiceBudget(service, target.DesiredPercent);
            });
            if (!invoked) return Rejected("SERVICE_BUDGET_COMMIT_REJECTED");
            int applied = budgets.GetServiceBudget(service);
            return applied == target.DesiredPercent
                ? new(id, SubmissionKnowledge.Submitted, "SERVICE_BUDGET_APPLIED", applied)
                : new(id, SubmissionKnowledge.Submitted, "SERVICE_BUDGET_UNCONFIRMED");

            EconomyServiceBudgetFinished Rejected(string reason) => new(id, SubmissionKnowledge.NotSubmitted, reason);
        }

        private static bool TryServiceData(EntityManager entities, Entity entry, out ServiceData data)
        {
            data = default;
            return NativeEntityRead.Published(entities, entry) && entities.HasComponent<UIObjectData>(entry) &&
                entities.HasComponent<PrefabData>(entry) && entities.IsComponentEnabled<PrefabData>(entry) &&
                entities.TryGetComponent(entry, out data);
        }

        private static Service? Read(EntityManager entities, CityServiceBudgetSystem budgets, PrefabSystem prefabs, Entity entry)
        {
            if (!TryServiceData(entities, entry, out var data) ||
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

            bool hasParameters = TryFeeParameters(entities, out var parameters);
            var entries = new List<Fee>(resources.Length);
            foreach (var item in resources)
            {
                var resource = (PlayerResource)item.m_PlayerResource;
                if (!CityFee(resource)) continue;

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

        private static bool CityFee(PlayerResource resource) => (uint)resource < (uint)PlayerResource.Count &&
            resource is not (PlayerResource.Parking or PlayerResource.PublicTransport);

        private static bool TryFeeParameters(EntityManager entities, out ServiceFeeParameterData parameters)
        {
            using var lookup = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<ServiceFeeParameterData>() },
                Options = EntityQueryOptions.IncludeSystems
            });
            return lookup.TryGetSingleton(out parameters);
        }

        private static double? Finite(float value) => float.IsNaN(value) || float.IsInfinity(value) ? null : (double?)value;
        internal static EconomyServicesResultUnavailable Unavailable(string reason) =>
            new() { Kind = "unavailable", Reason = reason };
    }
}
