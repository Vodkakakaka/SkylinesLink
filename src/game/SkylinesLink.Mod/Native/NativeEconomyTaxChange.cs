using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Colossal.UI.Binding;
using Game;
using Game.SceneFlow;
using Game.Economy;
using Game.Prefabs;
using Game.Simulation;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using AreaType = Game.Zones.AreaType;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeEconomyTaxChange
    {
        internal static EconomyTaxFinished Apply(UpdateSystem update, WorldContextTracker? context, string id,
            WorldContextSnapshot scope, EconomyTaxTarget target, Action<Action> applyIfCurrent)
        {
            if (NativeMenuBindings.ReadCityMutationContext(update, scope, out var world, out _) is { } blocked)
                return Rejected(blocked);
            if (!ScopeCurrent() ||
                world.GetExistingSystemManaged<TaxSystem>() is not { } taxes ||
                world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation)
                return Rejected("TAX_SOURCE_UNAVAILABLE");

            var area = target.Area switch {
                "residential" => TaxAreaType.Residential,
                "commercial" => TaxAreaType.Commercial,
                "industrial" => TaxAreaType.Industrial,
                "office" => TaxAreaType.Office,
                _ => TaxAreaType.None
            };
            if (area != TaxAreaType.None && ReadZoneAvailability(world.EntityManager, area) is { } unavailable)
                return Rejected(unavailable);

            Resource resource = Resource.NoResource;
            if (target.Resource != null &&
                (!Enum.TryParse(target.Resource, out resource) || resource.ToString() != target.Resource))
                return Rejected("TAX_RESOURCE_UNAVAILABLE");

            if (Capture() is not EconomyTaxesResultTaxes before || before.Resources == null)
                return Rejected("TAX_SOURCE_UNAVAILABLE");
            if (!FitsReceipt(before.Resources)) return Rejected("TAX_READBACK_LIMIT");
            if (ReadSelected(before, target) is not long current)
                return Rejected("TAX_SELECTOR_UNAVAILABLE");
            if (current != target.ExpectedPercent) return Rejected("TAX_RATE_CHANGED");
            if (current == target.DesiredPercent)
                return new(id, SubmissionKnowledge.NotSubmitted, "TAX_RATE_UNCHANGED", Evidence(before, current));

            var limits = taxes.GetTaxParameterData();
            var range = target.EducationLevel.HasValue ? limits.m_JobLevelTaxLimits :
                target.Resource != null ? limits.m_ResourceTaxLimits : area switch {
                    TaxAreaType.Residential => limits.m_ResidentialTaxLimits,
                    TaxAreaType.Commercial => limits.m_CommercialTaxLimits,
                    TaxAreaType.Industrial => limits.m_IndustrialTaxLimits,
                    TaxAreaType.Office => limits.m_OfficeTaxLimits,
                    _ => limits.m_TotalTaxLimits,
                };
            if (target.DesiredPercent < range.x || target.DesiredPercent > range.y)
                return Rejected("TAX_RATE_OUT_OF_RANGE");

            // The native taxation panel also joins jobs reading the tax array before writing it.
            taxes.Readers.Complete();

            bool invoked = false, nativeError = false;
            try
            {
                applyIfCurrent(() =>
                {
                    invoked = true;
                    SetRate(taxes, target, area, resource);
                });
            }
            catch (Exception)
            {
                if (!invoked) return Rejected("TAX_COMMIT_REJECTED");
                nativeError = true;
            }

            if (!invoked) return Rejected("TAX_COMMIT_REJECTED");
            if (!ScopeCurrent() || NativeMenuBindings.ReadyManager(scope) is not { } manager)
                return new(id, SubmissionKnowledge.Submitted, "TAX_CHANGE_UNCONFIRMED");

            bool panelError = false;
            try { RefreshTaxPanel(manager); }
            catch (Exception) { panelError = true; }

            if (Capture() is not EconomyTaxesResultTaxes after || after.Resources == null ||
                !FitsReceipt(after.Resources) || ReadSelected(after, target) != target.DesiredPercent)
                return new(id, SubmissionKnowledge.Submitted, "TAX_CHANGE_UNCONFIRMED");

            string reason = nativeError ? "TAX_RATE_APPLIED_AFTER_NATIVE_ERROR" :
                panelError ? "TAX_RATE_APPLIED_PANEL_REFRESH_FAILED" : "TAX_RATE_APPLIED";
            return new(id, SubmissionKnowledge.Submitted, reason, Evidence(after, target.DesiredPercent));

            bool ScopeCurrent() => context?.Read() is { } currentScope && currentScope.State == "ready" &&
                currentScope.InstanceId == scope.InstanceId && currentScope.Generation == scope.Generation;
            EconomyTaxFinished Rejected(string reason) => new(id, SubmissionKnowledge.NotSubmitted, reason);
            EconomyTaxesResult Capture() => NativeEconomyTaxes.Capture(world, scope.InstanceId,
                scope.Generation.ToString(CultureInfo.InvariantCulture), simulation.frameIndex);
        }

        private static void RefreshTaxPanel(GameManager manager)
        {
            if (manager.userInterface?.bindings.bindings is not { } bindings) return;
            foreach (var binding in bindings)
                if (binding is BindingBase { group: "taxation", name: "taxRate" or "areaTaxRates" or
                    "resourceTaxRates" or "areaResourceTaxRanges" } && binding is IUpdateBinding update)
                    update.Update();
        }

        private static string? ReadZoneAvailability(EntityManager entities, TaxAreaType area)
        {
            using var eligible = entities.CreateEntityQuery(ComponentType.ReadOnly<ZoneData>(), ComponentType.Exclude<Locked>());
            if (eligible.CalculateEntityCount() > 4096) return "TAX_ZONE_WORK_LIMIT";
            var zoneType = entities.GetComponentTypeHandle<ZoneData>(isReadOnly: true);
            using var chunks = eligible.ToArchetypeChunkArray(Allocator.Temp);
            foreach (var chunk in chunks)
                foreach (var zone in chunk.GetNativeArray(ref zoneType))
                    if (area switch {
                        TaxAreaType.Residential => zone.m_AreaType == AreaType.Residential,
                        TaxAreaType.Commercial => zone.m_AreaType == AreaType.Commercial,
                        TaxAreaType.Industrial => zone.m_AreaType == AreaType.Industrial,
                        TaxAreaType.Office => (zone.m_ZoneFlags & ZoneFlags.Office) != 0,
                        _ => false,
                    }) return null;
            return "TAX_AREA_LOCKED";
        }

        private static void SetRate(TaxSystem system, EconomyTaxTarget target, TaxAreaType area, Resource resource)
        {
            int percent = target.DesiredPercent;
            if (target.EducationLevel is int education) system.SetResidentialTaxRate(education, percent);
            else if (resource == Resource.NoResource)
            {
                if (area == TaxAreaType.None) system.TaxRate = percent;
                else system.SetTaxRate(area, percent);
            }
            else
            {
                switch (area)
                {
                    case TaxAreaType.Commercial: system.SetCommercialTaxRate(resource, percent); break;
                    case TaxAreaType.Industrial: system.SetIndustrialTaxRate(resource, percent); break;
                    case TaxAreaType.Office: system.SetOfficeTaxRate(resource, percent); break;
                }
            }
        }

        private static long? ReadSelected(EconomyTaxesResultTaxes value, EconomyTaxTarget target)
        {
            if (target.EducationLevel is int education) return value.ResidentialByEducation[education];
            if (target.Resource != null)
            {
                foreach (var row in value.Resources!)
                    if (row.Resource == target.Resource)
                        return target.Area switch {
                            "commercial" => row.CommercialPercent,
                            "industrial" => row.IndustrialPercent,
                            "office" => row.OfficePercent,
                            _ => null
                        };
                return null;
            }
            return target.Area switch {
                "residential" => value.Areas.Residential.Percent,
                "commercial" => value.Areas.Commercial.Percent,
                "industrial" => value.Areas.Industrial.Percent,
                "office" => value.Areas.Office.Percent,
                _ => value.City.Percent
            };
        }

        private static bool FitsReceipt(List<EconomyTaxesResultTaxesResourcesItem> rates)
        {
            // Allow for the envelope, baselines and education. Each product contributes one
            // quoted native identifier and at most three signed 32-bit integers with delimiters.
            int bytes = 768;
            foreach (var rate in rates) bytes += Encoding.UTF8.GetByteCount(rate.Resource) + 39;
            return bytes <= OperationLimits.MaximumRecordPayload;
        }

        private static EconomyTaxObservation Evidence(EconomyTaxesResultTaxes value, long selected)
        {
            var resources = value.Resources!;
            var result = new EconomyTaxObservation {
                SelectedPercent = selected, CityPercent = value.City.Percent,
                ResidentialPercent = value.Areas.Residential.Percent, CommercialPercent = value.Areas.Commercial.Percent,
                IndustrialPercent = value.Areas.Industrial.Percent, OfficePercent = value.Areas.Office.Percent,
                ResidentialByEducation = value.ResidentialByEducation,
                ResourceNames = new(resources.Count),
                CommercialByResource = new(resources.Count),
                IndustrialByResource = new(resources.Count),
                OfficeByResource = new(resources.Count),
            };
            foreach (var row in resources)
            {
                result.ResourceNames.Add(row.Resource);
                result.CommercialByResource.Add(row.CommercialPercent);
                result.IndustrialByResource.Add(row.IndustrialPercent);
                result.OfficeByResource.Add(row.OfficePercent);
            }
            return result;
        }
    }
}
