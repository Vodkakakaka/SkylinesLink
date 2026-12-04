using Colossal.Entities;
using Game.Buildings;
using Game.Companies;
using Game.Economy;
using Game.Prefabs;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using ExtractorCompany = Game.Companies.ExtractorCompany;
using ProcessingCompany = Game.Companies.ProcessingCompany;
using Recipe = SkylinesLink.Contracts.IndustryCompanyResultIndustryCompanyRecipe;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeIndustryCompany
    {
        private const int MaximumBufferEntries = 64;

        internal static IndustryCompanyResult Capture(EntityManager entities, Entity building, EntityReadQuery query, uint frame)
        {
            if (!entities.HasComponent<Building>(building)) return Unavailable("NOT_BUILDING");
            var selected = query.RelatedEntity!.Value;
            var company = new Entity { Index = selected.Index, Version = selected.Version };
            if (!NativeEntityRead.Published(entities, company)) return Unavailable("COMPANY_UNAVAILABLE");

            // Observe the native writers without enumerating companies or waiting for a running job.
            using var sources = entities.CreateEntityQuery(ComponentType.ReadOnly<PropertyRenter>(), ComponentType.ReadOnly<ProcessingCompany>(),
                ComponentType.ReadOnly<ExtractorCompany>(), ComponentType.ReadOnly<ServiceAvailable>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.ReadOnly<IndustrialProcessData>(), ComponentType.ReadOnly<Resources>(), ComponentType.ReadOnly<Efficiency>(),
                ComponentType.ReadOnly<CompanyStatisticData>());
            var writers = sources.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();

            bool extractor = entities.HasComponent<ExtractorCompany>(company);
            if (!extractor && !entities.HasComponent<ProcessingCompany>(company)) return Unavailable("NOT_PRODUCING_COMPANY");
            if (!entities.TryGetComponent<PropertyRenter>(company, out var renter) || renter.m_Property != building)
                return Unavailable("COMPANY_MOVED");
            string activity = extractor ? "extraction" : entities.HasComponent<ServiceAvailable>(company) ? "commercialProcessing" : "processing";

            bool hasEfficiency = entities.TryGetBuffer<Efficiency>(building, true, out var efficiency) && efficiency.Length <= MaximumBufferEntries;
            bool hasStats = entities.TryGetComponent<CompanyStatisticData>(company, out var statistics);
            return new IndustryCompanyResultIndustryCompany {
                Kind = "industryCompany", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Building = new() { Index = building.Index, Version = building.Version },
                Company = new() { Index = company.Index, Version = company.Version }, SimulationFrame = frame, Activity = activity,
                Recipe = ReadRecipe(entities, company),
                BuildingEfficiency = hasEfficiency ? Ratio(BuildingUtils.GetEfficiency(buffer: efficiency)) : null,
                MaterialAvailabilityFactor = hasEfficiency && !extractor ? Ratio(BuildingUtils.GetEfficiencyFactor(efficiency, EfficiencyFactor.LackResources)) : null,
                CurrentPurchaseCost = hasStats ? Quantity(statistics.m_CurrentCostOfBuyingResources) : null,
                LastClosedPurchaseCost = hasStats ? Quantity(statistics.m_MonthlyCostBuyingResources) : null,
                LastExtractorDailyEquivalent = hasStats && extractor ? Quantity(statistics.m_LastUpdateProduce) : null
            };
        }

        private static Recipe? ReadRecipe(EntityManager entities, Entity company)
        {
            if (!entities.TryGetComponent<PrefabRef>(company, out var prefab) ||
                !entities.TryGetComponent<IndustrialProcessData>(prefab.m_Prefab, out var data) || data.m_Output.m_Resource == Resource.NoResource)
                return null;
            bool hasStock = entities.TryGetBuffer<Resources>(company, true, out var stock) && stock.Length <= MaximumBufferEntries;
            return new Recipe {
                Input1 = data.m_Input1.m_Resource == Resource.NoResource ? null : new() {
                    ResourceName = data.m_Input1.m_Resource.ToString(), RecipeAmount = Quantity(data.m_Input1.m_Amount), Stored = Stored(data.m_Input1.m_Resource)
                },
                Input2 = data.m_Input2.m_Resource == Resource.NoResource ? null : new() {
                    ResourceName = data.m_Input2.m_Resource.ToString(), RecipeAmount = Quantity(data.m_Input2.m_Amount), Stored = Stored(data.m_Input2.m_Resource)
                },
                Output = new() {
                    ResourceName = data.m_Output.m_Resource.ToString(), RecipeAmount = Quantity(data.m_Output.m_Amount), Stored = Stored(data.m_Output.m_Resource)
                },
                WorkPerUnit = Quantity(data.m_WorkPerUnit)
            };

            long? Stored(Resource resource) => hasStock ? Quantity(EconomyUtils.GetResources(resource, stock)) : null;
        }

        private static long? Quantity(int value) => value >= 0 ? value : (long?)null;
        private static double? Ratio(float value) => value >= 0f && !float.IsInfinity(value) ? value : (double?)null;
        internal static IndustryCompanyResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
