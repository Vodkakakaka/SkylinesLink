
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
            TransportLineData asset, Entity policy, PolicySliderData limits) =>
            Read(entities, prefabs, line, asset, policy, limits, out var settings) is { } reason
                ? Unavailable(reason)
                : new AllocationObserved { Kind = "observed", Configured = settings.Configured,
                    Minimum = settings.Minimum, Maximum = settings.Maximum };

        internal static string? Read(EntityManager entities, PrefabSystem prefabs, Entity line, TransportLineData asset,
            Entity policy, PolicySliderData limits, out Snapshot settings)
        {
            settings = default;
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<RouteModifier>(), ComponentType.ReadOnly<RouteModifierData>(),
                ComponentType.ReadOnly<PolicySliderData>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return "SOURCE_BUSY";
            writers.Complete();
            if (!entities.TryGetBuffer<RouteModifier>(line, true, out var modifiers) ||
                !entities.TryGetBuffer<RouteModifierData>(policy, true, out var policyModifiers) ||
                !math.isfinite(asset.m_DefaultVehicleInterval) || asset.m_DefaultVehicleInterval <= 0f ||
                !math.isfinite(asset.m_StopDuration) || asset.m_StopDuration < 0f)
                return "POLICY_UNAVAILABLE";
            if (ReadDuration(entities, line, asset.m_StopDuration, out float duration) is { } reason) return reason;
            if (ConfiguredCount(modifiers, asset.m_DefaultVehicleInterval, duration) is not int configured)
                return "ROUTE_TIMING_UNAVAILABLE";
            foreach (var modifier in policyModifiers)
            {
                if (modifier.m_Type != RouteModifierType.VehicleInterval) continue;
                var sliders = prefabs.GetComponentLookup<PolicySliderData>(true);
                int? low = CountAt(limits.m_Range.min, modifier, sliders);
                int? high = CountAt(limits.m_Range.max, modifier, sliders);
                if (low is not int from || high is not int to) break;
                settings = new Snapshot(asset.m_DefaultVehicleInterval, duration, configured,
                    math.min(from, to), math.max(from, to), modifier, ReadIntervalModifier(modifiers));
                return null;
            }
            return "POLICY_UNAVAILABLE";

            int? CountAt(float adjustment, RouteModifierData modifier, ComponentLookup<PolicySliderData> sliders)
            {
                float delta = ModifierData.GetModifierDelta(modifier, adjustment, policy, sliders);
                var value = default(RouteModifier);
                ModifierData.AddModifierData(ref value, modifier, delta);
                return VehicleCount(ApplyInterval(asset.m_DefaultVehicleInterval, value), duration);
            }
        }

        internal static string? ReadDuration(EntityManager entities, Entity line, float stopDuration, out float duration)
        {
            duration = 0f;
            if (!math.isfinite(stopDuration) || stopDuration < 0f) return "ROUTE_TIMING_UNAVAILABLE";
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<RouteWaypoint>(), ComponentType.ReadOnly<RouteSegment>(),
                ComponentType.ReadOnly<Waypoint>(), ComponentType.ReadOnly<Segment>(), ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<Position>(), ComponentType.ReadOnly<PathTargets>(), ComponentType.ReadOnly<PathInformation>(),
                ComponentType.ReadOnly<VehicleTiming>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return "SOURCE_BUSY";
            writers.Complete();
            if (!entities.TryGetBuffer<RouteWaypoint>(line, true, out var waypoints) ||
                !entities.TryGetBuffer<RouteSegment>(line, true, out var segments) || waypoints.Length < 2 ||
                waypoints.Length != segments.Length)
                return "ROUTE_UNAVAILABLE";
            if (waypoints.Length > MaximumWaypoints) return "ROUTE_TOO_LARGE";

            // Accumulate in the stock panel's cyclic order, starting at its first timed waypoint.
            int first = 0;
            for (int slot = 0; slot < waypoints.Length; slot++)
                if (entities.HasComponent<VehicleTiming>(waypoints[slot].m_Waypoint)) { first = slot; break; }

            int index = first;
            for (int slot = 0; slot < waypoints.Length; slot++)
            {
                if (NativeTransportLines.ReadCurrentDuration(entities, line, segments[index].m_Segment, waypoints, index) is not float travel)
                    return "ROUTE_PATH_UNCONFIRMED";
                duration += travel;
                index = index + 1 == waypoints.Length ? 0 : index + 1;
                if (entities.HasComponent<VehicleTiming>(waypoints[index].m_Waypoint)) duration += stopDuration;
            }
            if (!math.isfinite(duration) || duration <= 0f) return "ROUTE_TIMING_UNAVAILABLE";
            return null;
        }

        internal static int? ConfiguredCount(DynamicBuffer<RouteModifier> modifiers, float defaultInterval, float duration)
        {
            if (!math.isfinite(defaultInterval) || defaultInterval <= 0f) return null;
            float interval = defaultInterval;
            RouteUtils.ApplyModifier(ref interval, modifiers, RouteModifierType.VehicleInterval);
            return VehicleCount(interval, duration);
        }

        internal readonly struct Snapshot
        {
            internal Snapshot(float defaultInterval, float duration, int configured, int minimum, int maximum,
                RouteModifierData definition, RouteModifier current) =>
                (DefaultInterval, Duration, Configured, Minimum, Maximum, Definition, Current) =
                (defaultInterval, duration, configured, minimum, maximum, definition, current);

            internal float DefaultInterval { get; }
            internal float Duration { get; }
            internal int Configured { get; }
            internal int Minimum { get; }
            internal int Maximum { get; }
            private RouteModifierData Definition { get; }
            private RouteModifier Current { get; }

            internal float? Adjustment(int desired, Entity policy, PolicySliderData limits, float? previous,
                ComponentLookup<PolicySliderData> sliders)
            {
                if (desired < Minimum || desired > Maximum) return null;
                float interval = TransportLineSystem.CalculateVehicleInterval(Duration, desired);
                var request = default(RouteModifier);
                if (Definition.m_Mode == ModifierValueMode.Absolute) request.m_Delta.x = interval - DefaultInterval;
                else request.m_Delta.y = (interval - DefaultInterval) / DefaultInterval;
                float delta = ModifierData.GetDeltaFromModifier(request, Definition);
                float adjustment = ModifierData.GetPolicyAdjustmentFromModifierDelta(Definition, delta, limits);
                if (!math.isfinite(adjustment)) return null;

                // Remove the known count policy's contribution from the current aggregate before testing its replacement.
                // Native refresh adds absolute values and multiplies relative factors.
                var projected = Current;
                if (previous is float oldAdjustment)
                {
                    var old = default(RouteModifier);
                    ModifierData.AddModifierData(ref old, Definition, ModifierData.GetModifierDelta(Definition, oldAdjustment, policy, sliders));
                    if (Definition.m_Mode == ModifierValueMode.Absolute) projected.m_Delta.x -= old.m_Delta.x;
                    else
                    {
                        float factor = 1f + old.m_Delta.y;
                        if (factor == 0f) return null;
                        projected.m_Delta.y = (projected.m_Delta.y - old.m_Delta.y) / factor;
                    }
                }
                ModifierData.AddModifierData(ref projected, Definition,
                    ModifierData.GetModifierDelta(Definition, adjustment, policy, sliders));
                return VehicleCount(ApplyInterval(DefaultInterval, projected), Duration) == desired ? adjustment : (float?)null;
            }

            internal bool MatchesRequestedModifier(DynamicBuffer<RouteModifier> modifiers, int desired) =>
                ConfiguredCount(modifiers, DefaultInterval, Duration) == desired;
        }

        private static RouteModifier ReadIntervalModifier(DynamicBuffer<RouteModifier> modifiers) =>
            modifiers.Length > (int)RouteModifierType.VehicleInterval ? modifiers[(int)RouteModifierType.VehicleInterval] : default;

        private static float ApplyInterval(float interval, RouteModifier modifier)
        {
            interval += modifier.m_Delta.x;
            return interval + interval * modifier.m_Delta.y;
        }

        private static int? VehicleCount(float interval, float duration) =>
            math.isfinite(interval) && duration / (double)math.max(1f, interval) < int.MaxValue
                ? TransportLineSystem.CalculateVehicleCount(interval, duration) : (int?)null;

        internal static AllocationUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}