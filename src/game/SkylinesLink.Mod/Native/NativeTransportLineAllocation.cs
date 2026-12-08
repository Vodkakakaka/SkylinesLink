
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
            TransportLineData asset, Entity policy, PolicySliderData limits, float? currentAdjustment) =>
            Read(entities, prefabs, line, asset, policy, limits, currentAdjustment, out var settings) is { } reason
                ? Unavailable(reason)
                : new AllocationObserved { Kind = "observed", Configured = settings.Configured,
                    Minimum = settings.Minimum, Maximum = settings.Maximum };

        internal static string? Read(EntityManager entities, PrefabSystem prefabs, Entity line, TransportLineData asset,
            Entity policy, PolicySliderData limits, float? currentAdjustment, out Snapshot settings)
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
            RouteModifierData? definition = null;
            foreach (var modifier in policyModifiers)
            {
                if (modifier.m_Type != RouteModifierType.VehicleInterval) continue;
                if (definition.HasValue) return "POLICY_UNAVAILABLE";
                definition = modifier;
            }
            if (definition is not RouteModifierData countPolicy) return "POLICY_UNAVAILABLE";

            var sliders = prefabs.GetComponentLookup<PolicySliderData>(true);
            var otherModifiers = ReadIntervalModifier(modifiers);
            if (currentAdjustment is float applied &&
                !RemoveCountPolicy(ref otherModifiers, countPolicy, policy, applied, sliders))
                return "POLICY_UNAVAILABLE";

            float interval = asset.m_DefaultVehicleInterval;
            int? low = CountAt(interval, duration, otherModifiers, countPolicy, policy, limits.m_Range.min, sliders);
            int? high = CountAt(interval, duration, otherModifiers, countPolicy, policy, limits.m_Range.max, sliders);
            if (low is not int from || high is not int to) return "POLICY_UNAVAILABLE";

            settings = new Snapshot(interval, duration, configured, math.min(from, to), math.max(from, to), countPolicy, otherModifiers);
            return null;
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
                RouteModifierData definition, RouteModifier otherModifiers) =>
                (DefaultInterval, Duration, Configured, Minimum, Maximum, Definition, OtherModifiers) =
                (defaultInterval, duration, configured, minimum, maximum, definition, otherModifiers);

            internal float DefaultInterval { get; }
            internal float Duration { get; }
            internal int Configured { get; }
            internal int Minimum { get; }
            internal int Maximum { get; }
            private RouteModifierData Definition { get; }
            private RouteModifier OtherModifiers { get; }

            internal float? Adjustment(int desired, Entity policy, PolicySliderData limits,
                ComponentLookup<PolicySliderData> sliders)
            {
                if (desired < Minimum || desired > Maximum) return null;
                float interval = TransportLineSystem.CalculateVehicleInterval(Duration, desired);
                if (DeltaForInterval(DefaultInterval, OtherModifiers, Definition, interval) is not float delta) return null;
                float adjustment = ModifierData.GetPolicyAdjustmentFromModifierDelta(Definition, delta, limits);
                return math.isfinite(adjustment) &&
                    CountAt(DefaultInterval, Duration, OtherModifiers, Definition, policy, adjustment, sliders) == desired
                    ? adjustment : (float?)null;
            }

            internal bool MatchesRequestedModifier(DynamicBuffer<RouteModifier> modifiers, int desired) =>
                ConfiguredCount(modifiers, DefaultInterval, Duration) == desired;
        }

        private static bool RemoveCountPolicy(ref RouteModifier other, RouteModifierData definition, Entity policy,
            float adjustment, ComponentLookup<PolicySliderData> sliders)
        {
            var applied = default(RouteModifier);
            ModifierData.AddModifierData(ref applied, definition, ModifierData.GetModifierDelta(definition, adjustment, policy, sliders));
            float factor = 1f + applied.m_Delta.y;
            if (factor == 0f) return false;
            other.m_Delta.x -= applied.m_Delta.x;
            other.m_Delta.y = (other.m_Delta.y - applied.m_Delta.y) / factor;
            return math.all(math.isfinite(other.m_Delta));
        }

        private static float? DeltaForInterval(float defaultInterval, RouteModifier other, RouteModifierData definition, float desiredInterval)
        {
            // Native refresh adds absolute deltas and multiplies relative factors.
            float absolute = defaultInterval + other.m_Delta.x;
            float relative = 1f + other.m_Delta.y;
            if (relative == 0f) return null;

            float unscaledInterval = desiredInterval / relative;
            var request = default(RouteModifier);
            switch (definition.m_Mode)
            {
                case ModifierValueMode.Absolute:
                    request.m_Delta.x = unscaledInterval - absolute;
                    break;
                case ModifierValueMode.Relative or ModifierValueMode.InverseRelative when absolute != 0f:
                    request.m_Delta.y = unscaledInterval / absolute - 1f;
                    break;
                default:
                    return null;
            }
            if (!math.all(math.isfinite(request.m_Delta))) return null;
            float delta = ModifierData.GetDeltaFromModifier(request, definition);
            return math.isfinite(delta) ? delta : (float?)null;
        }

        private static int? CountAt(float interval, float duration, RouteModifier other, RouteModifierData definition,
            Entity policy, float adjustment, ComponentLookup<PolicySliderData> sliders)
        {
            ModifierData.AddModifierData(ref other, definition, ModifierData.GetModifierDelta(definition, adjustment, policy, sliders));
            return VehicleCount(ApplyInterval(interval, other), duration);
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