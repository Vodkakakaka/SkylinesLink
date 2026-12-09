using System.Collections.Generic;
using Colossal.Entities;
using Game.City;
using Game.Policies;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using PolicyRow = SkylinesLink.Contracts.CityPoliciesResultCityPoliciesPoliciesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeCityPolicies
    {
        private const int MaximumDefinitions = 512;
        private const int PageSize = 16;

        internal static CityPoliciesResult Capture(World world, EntityReadQuery query, uint frame)
        {
            if (world.GetExistingSystemManaged<CitySystem>() is not { } city ||
                world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs)
                return Unavailable("SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            if (!NativeEntityRead.Published(entities, city.City) || !entities.HasBuffer<Policy>(city.City))
                return Unavailable("SOURCE_UNAVAILABLE");

            using var state = entities.CreateEntityQuery(ComponentType.ReadOnly<Policy>());
            var writes = state.GetDependency();
            if (!writes.IsCompleted) return Unavailable("SOURCE_BUSY");
            writes.Complete();

            var policies = entities.GetBuffer<Policy>(city.City, isReadOnly: true);
            using var directory = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<PolicyData>() },
                Any = new[] { ComponentType.ReadOnly<CityOptionData>(), ComponentType.ReadOnly<CityModifierData>() }
            });
            if (policies.Length > MaximumDefinitions || directory.CalculateEntityCount() > MaximumDefinitions)
                return Unavailable("WORK_LIMIT");

            int skip = query.PageOffset;
            bool hasMore = false;
            var page = new List<PolicyRow>(PageSize);
            using var definitions = directory.ToEntityArray(Allocator.Temp);
            foreach (var policy in definitions)
            {
                if (!prefabs.TryGetPrefab<PolicyPrefab>(policy, out var prefab))
                    return Unavailable("POLICY_DEFINITION_UNAVAILABLE");
                if (prefab.m_Visibility == PolicyVisibility.HideFromPolicyList) continue;
                if (skip > 0) { skip--; continue; }
                if (page.Count == PageSize) { hasMore = true; break; }
                if (ReadRow(entities, policies, policy, prefab) is not { } row)
                    return Unavailable("POLICY_STATE_UNCONFIRMED");
                page.Add(row);
            }
            return new CityPoliciesResultCityPolicies {
                Kind = "cityPolicies",
                Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                SimulationFrame = frame,
                Offset = query.PageOffset,
                NextOffset = hasMore ? query.PageOffset + page.Count : (long?)null,
                Policies = page
            };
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

        internal static CityPoliciesResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
