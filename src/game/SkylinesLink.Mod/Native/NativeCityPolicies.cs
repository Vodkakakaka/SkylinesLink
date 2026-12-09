using System.Collections.Generic;
using Colossal.Entities;
using Game.Areas;
using Game.City;
using Game.Policies;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using PolicyRow = SkylinesLink.Contracts.CityPoliciesResultV2CityPoliciesPoliciesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeCityPolicies
    {
        private const int MaximumDefinitions = 512;
        private const int PageSize = 16;

        internal static CityPoliciesResultV2 Capture(World world, EntityReadQuery query, uint frame)
        {
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs)
                return Unavailable("SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            (int, int)? district = query.Index != 0 ? (query.Index, query.Version) : ((int, int)?)null;
            bool districtRead = district.HasValue;
            if (FindTarget(world, district, out var target, out bool overlay) is { } invalidTarget)
                return Unavailable(invalidTarget);
            if (ReadBuffer(entities, target, out var policies) is { } unavailable)
                return Unavailable(unavailable);

            using var directory = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<PolicyData>() },
                Any = districtRead
                    ? new[] { ComponentType.ReadOnly<DistrictOptionData>(), ComponentType.ReadOnly<DistrictModifierData>(),
                        ComponentType.ReadOnly<OverlayDistrictPolicyData>() }
                    : new[] { ComponentType.ReadOnly<CityOptionData>(), ComponentType.ReadOnly<CityModifierData>() }
            });
            if (directory.CalculateEntityCount() > MaximumDefinitions)
                return Unavailable("WORK_LIMIT");

            uint overlayMask = OverlayMask(entities, target, overlay);
            int skip = query.PageOffset;
            bool hasMore = false;
            var page = new List<PolicyRow>(PageSize);
            using var definitions = directory.ToEntityArray(Allocator.Temp);
            foreach (var policy in definitions)
            {
                if (!prefabs.TryGetPrefab<PolicyPrefab>(policy, out var prefab))
                    return Unavailable("POLICY_DEFINITION_UNAVAILABLE");
                if (prefab.m_Visibility == PolicyVisibility.HideFromPolicyList) continue;
                if (districtRead && !FitsDistrictKind(entities, policy, overlay, overlayMask)) continue;
                if (skip > 0) { skip--; continue; }
                if (page.Count == PageSize) { hasMore = true; break; }
                if (ReadRow(entities, policies, policy, prefab) is not { } row)
                    return Unavailable("POLICY_STATE_UNCONFIRMED");
                page.Add(row);
            }
            return new CityPoliciesResultV2CityPolicies {
                Kind = "cityPolicies",
                Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                SimulationFrame = frame,
                District = districtRead ? new() { Index = target.Index, Version = target.Version, Kind = overlay ? "overlay" : "district" } : null,
                Offset = query.PageOffset,
                NextOffset = hasMore ? query.PageOffset + page.Count : (long?)null,
                Policies = page
            };
        }

        internal static string? FindTarget(World world, (int Index, int Version)? district, out Entity target, out bool overlay)
        {
            overlay = false;
            if (district is { } area)
            {
                target = new Entity { Index = area.Index, Version = area.Version };
                var entities = world.EntityManager;
                if (!NativeEntityRead.Published(entities, target)) return "DISTRICT_UNAVAILABLE";
                overlay = entities.HasComponent<OverlayDistrict>(target);
                return overlay || entities.HasComponent<District>(target) ? null : "NOT_DISTRICT";
            }
            target = world.GetExistingSystemManaged<CitySystem>()?.City ?? Entity.Null;
            return target == Entity.Null ? "SOURCE_UNAVAILABLE" : null;
        }

        // PoliciesUISystem uses bit 0 for the leisure overlay district.
        internal static uint OverlayMask(EntityManager entities, Entity district, bool overlay) =>
            overlay && entities.HasComponent<LeisureDistrict>(district) ? 1u : 0u;

        internal static bool FitsDistrictKind(EntityManager entities, Entity policy, bool overlay, uint mask)
        {
            bool overlayPolicy = entities.TryGetComponent<OverlayDistrictPolicyData>(policy, out var definition);
            return overlayPolicy == overlay && (!overlay || definition.m_TypeMask == 0 || (definition.m_TypeMask & mask) != 0);
        }

        internal static string? ReadBuffer(EntityManager entities, Entity target, out DynamicBuffer<Policy> policies)
        {
            policies = default;
            if (!NativeEntityRead.Published(entities, target) || !entities.HasBuffer<Policy>(target)) return "SOURCE_UNAVAILABLE";

            using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<Policy>());
            var writers = source.GetDependency();
            if (!writers.IsCompleted) return "SOURCE_BUSY";
            writers.Complete();
            policies = entities.GetBuffer<Policy>(target, isReadOnly: true);
            return policies.Length <= MaximumDefinitions ? null : "WORK_LIMIT";
        }

        private static PolicyRow? ReadRow(EntityManager entities, DynamicBuffer<Policy> policies, Entity policy, PolicyPrefab prefab)
        {
            if (prefab.name.Length is 0 or > 256 || NativePolicyState.Read(policies, policy) is not { } value)
                return null;

            string? displayName = null;
            if (GameManager.instance.localizationManager?.activeDictionary.TryGetValue(
                $"Policy.TITLE[{prefab.name}]", out var title) == true)
                displayName = NativeMenuBindings.DisplayText(title);

            entities.TryGetComponent<ExclusivePolicyData>(policy, out var exclusive);
            var row = new PolicyRow {
                Policy = new() { Index = policy.Index, Version = policy.Version },
                Name = prefab.name,
                DisplayName = displayName,
                Active = value.Active,
                Locked = entities.HasEnabledComponent<Locked>(policy),
                Required = exclusive.m_Required,
                ExclusiveGroup = exclusive.m_Group == Entity.Null ? null : new() {
                    Index = exclusive.m_Group.Index, Version = exclusive.m_Group.Version
                }
            };
            if (entities.TryGetComponent<PolicySliderData>(policy, out var slider))
            {
                if (!NativePolicyState.ValidSlider(slider)) return null;
                row.Slider = new() {
                    Adjustment = value.Adjustment ?? slider.m_Default,
                    DefaultAdjustment = slider.m_Default,
                    Minimum = slider.m_Range.min,
                    Maximum = slider.m_Range.max,
                    Step = slider.m_Step,
                    Unit = NativePolicyState.Unit(slider)
                };
            }
            return row;
        }

        internal static CityPoliciesResultV2Unavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
