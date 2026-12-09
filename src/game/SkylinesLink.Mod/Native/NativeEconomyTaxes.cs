using System.Collections.Generic;
using Colossal.Entities;
using Game.Economy;
using Game.Prefabs;
using Game.Simulation;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using ResourceTax = SkylinesLink.Contracts.EconomyTaxesResultTaxesResourcesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeEconomyTaxes
    {
        private const int EducationLevelCount = 5;
        private const int MaximumResources = 64;

        internal static EconomyTaxesResult Capture(World world, EntityReadQuery query, uint frame) =>
            Capture(world, query.InstanceId, query.Generation, frame);

        internal static EconomyTaxesResult Capture(World world, string instanceId, string generation, uint frame)
        {
            if (world.GetExistingSystemManaged<TaxSystem>() is not { } taxes || !taxes.GetTaxRates().IsCreated)
                return Unavailable("SOURCE_UNAVAILABLE");

            var limits = taxes.GetTaxParameterData();
            if (limits.Equals(default(TaxParameterData)))
                return Unavailable("TAX_PARAMETERS_UNAVAILABLE");

            var byEducation = new List<long>(EducationLevelCount);
            for (int level = 0; level < EducationLevelCount; level++)
                byEducation.Add(taxes.GetResidentialTaxRate(level));

            return new EconomyTaxesResultTaxes {
                Kind = "taxes",
                Scope = new() { InstanceId = instanceId, Generation = generation },
                SimulationFrame = frame,
                City = new() {
                    Percent = taxes.TaxRate,
                    Limits = new() { MinPercent = limits.m_TotalTaxLimits.x, MaxPercent = limits.m_TotalTaxLimits.y }
                },
                Areas = new() {
                    Residential = new() {
                        Percent = taxes.GetTaxRate(TaxAreaType.Residential),
                        Limits = new() { MinPercent = limits.m_ResidentialTaxLimits.x, MaxPercent = limits.m_ResidentialTaxLimits.y }
                    },
                    Commercial = new() {
                        Percent = taxes.GetTaxRate(TaxAreaType.Commercial),
                        Limits = new() { MinPercent = limits.m_CommercialTaxLimits.x, MaxPercent = limits.m_CommercialTaxLimits.y }
                    },
                    Industrial = new() {
                        Percent = taxes.GetTaxRate(TaxAreaType.Industrial),
                        Limits = new() { MinPercent = limits.m_IndustrialTaxLimits.x, MaxPercent = limits.m_IndustrialTaxLimits.y }
                    },
                    Office = new() {
                        Percent = taxes.GetTaxRate(TaxAreaType.Office),
                        Limits = new() { MinPercent = limits.m_OfficeTaxLimits.x, MaxPercent = limits.m_OfficeTaxLimits.y }
                    },
                },
                ResidentialByEducation = byEducation,
                EducationLimits = new() { MinPercent = limits.m_JobLevelTaxLimits.x, MaxPercent = limits.m_JobLevelTaxLimits.y },
                ResourceLimits = new() { MinPercent = limits.m_ResourceTaxLimits.x, MaxPercent = limits.m_ResourceTaxLimits.y },
                Resources = ReadResources(world, taxes)
            };
        }

        private static List<ResourceTax>? ReadResources(World world, TaxSystem taxes)
        {
            if (EconomyUtils.ResourceCount > MaximumResources ||
                world.GetExistingSystemManaged<ResourceSystem>() is not { } system)
                return null;

            var entities = world.EntityManager;
            var prefabs = system.GetPrefabs();
            var rates = new List<ResourceTax>();
            bool hasCatalog = false;
            var resources = ResourceIterator.GetIterator();
            while (resources.Next())
            {
                var resource = resources.resource;
                var prefab = prefabs[resource];
                if (!NativeEntityRead.Published(entities, prefab)) continue;
                hasCatalog = true;
                if (!entities.TryGetComponent<TaxableResourceData>(prefab, out var taxable)) continue;

                bool commercial = taxable.Contains(TaxAreaType.Commercial);
                bool industrial = taxable.Contains(TaxAreaType.Industrial);
                bool office = taxable.Contains(TaxAreaType.Office);
                if (!commercial && !industrial && !office) continue;

                rates.Add(new ResourceTax {
                    Resource = resource.ToString(),
                    CommercialPercent = commercial ? taxes.GetCommercialTaxRate(resource) : (long?)null,
                    IndustrialPercent = industrial ? taxes.GetIndustrialTaxRate(resource) : (long?)null,
                    OfficePercent = office ? taxes.GetOfficeTaxRate(resource) : (long?)null
                });
            }
            return hasCatalog ? rates : null;
        }

        internal static EconomyTaxesResultUnavailable Unavailable(string reason) =>
            new() { Kind = "unavailable", Reason = reason };
    }
}
