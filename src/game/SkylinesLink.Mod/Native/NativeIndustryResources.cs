using System.Collections.Generic;
using Colossal.Entities;
using Game.Economy;
using Game.Prefabs;
using Game.Simulation;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Row = SkylinesLink.Contracts.IndustryResourceResultIndustryResourcesResourcesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeIndustryResources
    {
        private const int MaximumResources = 64;

        internal static IndustryResourceResult Capture(World world, EntityReadQuery query, uint frame)
        {
            if (EconomyUtils.ResourceCount > MaximumResources) return Unavailable("WORK_LIMIT");
            if (world.GetExistingSystemManaged<ResourceSystem>() is not { } system) return Unavailable("SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            var stats = world.GetExistingSystemManaged<CityProductionStatisticSystem>();
            var stocks = world.GetExistingSystemManaged<CountCityStoredResourceSystem>();
            var capacity = world.GetExistingSystemManaged<CityProductionCapacityCalculationSystem>();
            var produced = stats != null ? stats.GetConsumptionProductions() : default;
            var trade = stats != null ? stats.GetCityResourceUsages() : default;
            var stored = stocks != null ? stocks.GetCityStoredResources() : default;
            if (!produced.IsCreated && !trade.IsCreated && !stored.IsCreated) return Unavailable("SOURCE_UNAVAILABLE");

            var prefabs = system.GetPrefabs();
            var rows = new List<Row>(query.ResourceName == null ? EconomyUtils.ResourceCount : 1);
            var resources = ResourceIterator.GetIterator();
            while (resources.Next())
            {
                var resource = resources.resource;
                var prefab = prefabs[resource];
                if (!NativeEntityRead.Published(entities, prefab) || !entities.TryGetComponent<ResourceData>(prefab, out var data) ||
                    !(data.m_IsMaterial || data.m_IsProduceable || data.m_IsLeisure)) continue;
                var name = resource.ToString();
                if (query.ResourceName != null && query.ResourceName != name) continue;

                int index = EconomyUtils.GetResourceIndex(resource);
                bool hasProduction = produced.IsCreated && index < produced.Length;
                rows.Add(new Row {
                    ResourceName = name,
                    ProcessingConsumedPerSimulationDay = hasProduction ? Quantity(produced[index].x) : null,
                    ProducedPerSimulationDay = hasProduction ? Quantity(produced[index].y) : null,
                    ReportedCapacityPerSimulationDay = hasProduction && capacity != null ? Quantity(capacity.GetProductionCapacity(resource)) : null,
                    CityStored = stored.IsCreated && index < stored.Length ? Quantity(stored[index]) : null,
                    OutsideNetExportPerSimulationDay = trade.IsCreated && index < trade.Length
                        ? trade[index].m_ImportExport : (long?)null
                });
                if (query.ResourceName != null) break;
            }
            if (rows.Count == 0) return Unavailable(query.ResourceName == null ? "SOURCE_UNAVAILABLE" : "RESOURCE_NOT_FOUND");
            return new IndustryResourceResultIndustryResources {
                Kind = "industryResources", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                SimulationFrame = frame, QuantityUnit = "nativeResourceUnits", Resources = rows
            };
        }

        private static long? Quantity(int quantity) => quantity >= 0 ? quantity : (long?)null;
        internal static IndustryResourceResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
