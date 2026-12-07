
using Colossal.Entities;
using Game.Common;
using Game.Pathfind;
using Game.Policies;
using Game.Prefabs;
using Game.Routes;
using Game.Simulation;
using Unity.Entities;
using Unity.Mathematics;
using Allocation = SkylinesLink.Contracts.TransportLineSettingsResultV2TransportLineSettingsAllocation;
using AllocationObserved = SkylinesLink.Contracts.TransportLineSettingsResultV2TransportLineSettingsAllocationObserved;
using AllocationUnavailable = SkylinesLink.Contracts.TransportLineSettingsResultV2TransportLineSettingsAllocationUnavailable;
using ModifierData = Game.Policies.RouteModifierInitializeSystem.RouteModifierRefreshData;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeTransportLineAllocation
    {
        private const int MaximumWaypoints = 4096;

        internal static Allocation Capture(EntityManager entities, PrefabSystem prefabs, Entity line,
            TransportLineData asset, Entity policy, PolicySliderData limits)
        {
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<RouteWaypoint>(), ComponentType.ReadOnly<RouteSegment>(),
                ComponentType.ReadOnly<Waypoint>(), ComponentType.ReadOnly<Segment>(), ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<Position>(), ComponentType.ReadOnly<PathTargets>(), ComponentType.ReadOnly<PathInformation>(),
                ComponentType.ReadOnly<VehicleTiming>(), ComponentType.ReadOnly<RouteModifier>(), ComponentType.ReadOnly<RouteModifierData>(),
                ComponentType.ReadOnly<PolicySliderData>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();
            if (!entities.TryGetBuffer<RouteWaypoint>(line, true, out var waypoints) ||
                !entities.TryGetBuffer<RouteSegment>(line, true, out var segments) || waypoints.Length < 2 ||
                waypoints.Length != segments.Length)
                return Unavailable("ROUTE_UNAVAILABLE");
            if (waypoints.Length > MaximumWaypoints) return Unavailable("ROUTE_TOO_LARGE");
            if (!entities.TryGetBuffer<RouteModifier>(line, true, out var modifiers) ||
                !entities.TryGetBuffer<RouteModifierData>(policy, true, out var policyModifiers) ||
                !math.isfinite(asset.m_DefaultVehicleInterval) || asset.m_DefaultVehicleInterval <= 0f ||
                !math.isfinite(asset.m_StopDuration) || asset.m_StopDuration < 0f)
                return Unavailable("POLICY_UNAVAILABLE");

            // Accumulate in the stock panel's cyclic order, starting at its first timed waypoint.
            int first = 0;
            for (int slot = 0; slot < waypoints.Length; slot++)
                if (entities.HasComponent<VehicleTiming>(waypoints[slot].m_Waypoint)) { first = slot; break; }

            float duration = 0f;
            int index = first;
            for (int slot = 0; slot < waypoints.Length; slot++)
            {
                if (NativeTransportLines.ReadCurrentDuration(entities, line, segments[index].m_Segment, waypoints, index) is not float travel)
                    return Unavailable("ROUTE_PATH_UNCONFIRMED");
                duration += travel;
                index = index + 1 == waypoints.Length ? 0 : index + 1;
                if (entities.HasComponent<VehicleTiming>(waypoints[index].m_Waypoint)) duration += asset.m_StopDuration;
            }
            if (!math.isfinite(duration) || duration <= 0f) return Unavailable("ROUTE_TIMING_UNAVAILABLE");

            float interval = asset.m_DefaultVehicleInterval;
            RouteUtils.ApplyModifier(ref interval, modifiers, RouteModifierType.VehicleInterval);
            if (VehicleCount(interval, duration) is not int configured) return Unavailable("ROUTE_TIMING_UNAVAILABLE");
            foreach (var modifier in policyModifiers)
            {
                if (modifier.m_Type != RouteModifierType.VehicleInterval) continue;
                var sliders = prefabs.GetComponentLookup<PolicySliderData>(true);
                int? low = CountAt(limits.m_Range.min, modifier, sliders);
                int? high = CountAt(limits.m_Range.max, modifier, sliders);
                if (low is not int from || high is not int to) break;
                return new AllocationObserved { Kind = "observed", Configured = configured,
                    Minimum = math.min(from, to), Maximum = math.max(from, to) };
            }
            return Unavailable("POLICY_UNAVAILABLE");

            int? CountAt(float adjustment, RouteModifierData modifier, ComponentLookup<PolicySliderData> sliders)
            {
                float delta = ModifierData.GetModifierDelta(modifier, adjustment, policy, sliders);
                var value = default(RouteModifier);
                ModifierData.AddModifierData(ref value, modifier, delta);
                float adjusted = asset.m_DefaultVehicleInterval + value.m_Delta.x;
                return VehicleCount(adjusted + adjusted * value.m_Delta.y, duration);
            }
        }

        private static int? VehicleCount(float interval, float duration) =>
            math.isfinite(interval) && duration / (double)math.max(1f, interval) < int.MaxValue
                ? TransportLineSystem.CalculateVehicleCount(interval, duration) : (int?)null;

        internal static AllocationUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}