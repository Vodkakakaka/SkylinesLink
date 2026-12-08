using Colossal.Entities;
using Game.Policies;
using Game.Prefabs;
using Game.Routes;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeTransportLineSettings
    {
        private const int MaximumPolicies = 256;

        internal static TransportLineSettingsResultV2 Capture(World world, Entity line, EntityReadQuery request, uint frame)
        {
            var entities = world.EntityManager;
            if (!NativeTransportLines.IsTransportLine(entities, line)) return Unavailable("NOT_TRANSPORT_LINE");
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<Route>(), ComponentType.ReadOnly<TransportLine>(),
                ComponentType.ReadOnly<TransportLineData>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<Policy>(),
                ComponentType.ReadOnly<PolicySliderData>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();

            var service = NativeTransportLines.ReadService(entities.GetComponentData<Route>(line));
            var actual = entities.GetComponentData<TransportLine>(line);
            TransportLineData asset = default;
            bool knownPrefab = entities.TryGetComponent<PrefabRef>(line, out var prefab) &&
                NativeEntityRead.Published(entities, prefab.m_Prefab) && entities.TryGetComponent(prefab.m_Prefab, out asset);
            var ticket = new TransportLineSettingsResultV2TransportLineSettingsTicket {
                Availability = knownPrefab && asset.m_CargoTransport ? "cargoLine" : "sourceUnavailable",
                EffectiveAmount = knownPrefab && !asset.m_CargoTransport ? actual.m_TicketPrice : (long?)null,
            };
            var result = new TransportLineSettingsResultV2TransportLineSettings {
                Kind = "transportLineSettings", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                Line = new() { Index = line.Index, Version = line.Version }, SimulationFrame = frame,
                Active = service.Active, Schedule = service.Schedule, Ticket = ticket,
            };
            var prefabs = world.GetExistingSystemManaged<PrefabSystem>();
            if (prefabs != null && entities.TryGetBuffer<Policy>(line, true, out var policies) && policies.Length <= MaximumPolicies &&
                NativeTransportLines.ReadConfiguration(entities, prefabs) is { } config)
            {
                if (knownPrefab && !asset.m_CargoTransport && ReadSlider(entities, prefabs, config.m_TicketPricePolicy, policies) is { } fare)
                {
                    ticket.Availability = "available";
                    ticket.Policy = new() { Active = fare.Active, Adjustment = fare.Adjustment, Unit = fare.Unit,
                        Minimum = fare.Limits.m_Range.min, Maximum = fare.Limits.m_Range.max,
                        Step = fare.Limits.m_Step, DefaultAdjustment = fare.Limits.m_Default };
                }
                if (ReadSlider(entities, prefabs, config.m_VehicleCountPolicy, policies) is { } vehicles)
                {
                    result.VehiclePolicy = new() { Active = vehicles.Active, Adjustment = vehicles.Adjustment, Unit = vehicles.Unit,
                        Minimum = vehicles.Limits.m_Range.min, Maximum = vehicles.Limits.m_Range.max,
                        Step = vehicles.Limits.m_Step, DefaultAdjustment = vehicles.Limits.m_Default };
                    if (request.IncludeAllocation && knownPrefab)
                        result.Allocation = NativeTransportLineAllocation.Capture(entities, prefabs, line, asset, vehicles.Entity,
                            vehicles.Limits, vehicles.Active ? (float?)vehicles.Adjustment : null);
                }
            }
            if (request.IncludeAllocation && result.Allocation == null)
                result.Allocation = NativeTransportLineAllocation.Unavailable(knownPrefab ? "POLICY_UNAVAILABLE" : "LINE_PREFAB_UNAVAILABLE");
            return result;
        }

        internal static string? ReadServiceForChange(World world, Entity line, bool schedule,
            out (Entity First, Entity Second, string Current) setting)
        {
            setting = default;
            var entities = world.EntityManager;
            if (!NativeEntityRead.Published(entities, line) || !NativeTransportLines.IsTransportLine(entities, line))
                return "NOT_TRANSPORT_LINE";
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs ||
                NativeTransportLines.ReadConfiguration(entities, prefabs) is not { } config)
                return "POLICY_UNAVAILABLE";

            Entity first = Resolve(schedule ? config.m_NightRoutePolicy : config.m_OutOfServicePolicy);
            Entity day = schedule ? Resolve(config.m_DayRoutePolicy) : Entity.Null;
            if (first == Entity.Null || schedule && (day == Entity.Null || first == day))
                return "POLICY_UNAVAILABLE";
            if (ObserveService(entities, line, first, day) is not { } current)
                return "STATE_UNCONFIRMED";
            setting = (first, day, current);
            return null;

            Entity Resolve(PolicyPrefab? prefab) =>
                prefab != null && prefabs.TryGetEntity(prefab, out var entity) && NativeEntityRead.Published(entities, entity)
                    ? entity : Entity.Null;
        }

        internal static string? ObserveService(EntityManager entities, Entity line, Entity first, Entity day)
        {
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<Route>(), ComponentType.ReadOnly<Policy>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return null;
            writers.Complete();
            if (!NativeEntityRead.Published(entities, line) || !NativeTransportLines.IsTransportLine(entities, line) ||
                !NativeEntityRead.Published(entities, first) || !entities.TryGetBuffer<Policy>(line, true, out var policies) ||
                policies.Length > MaximumPolicies || ReadSetting(policies, first) is not { } firstPolicy)
                return null;
            var route = entities.GetComponentData<Route>(line);
            if (day == Entity.Null)
            {
                bool inactive = RouteUtils.CheckOption(route, RouteOption.Inactive);
                return inactive == firstPolicy.Active ? inactive ? "inactive" : "active" : null;
            }

            if (!NativeEntityRead.Published(entities, day) || ReadSetting(policies, day) is not { } dayPolicy)
                return null;
            bool dayOnly = RouteUtils.CheckOption(route, RouteOption.Day);
            bool nightOnly = RouteUtils.CheckOption(route, RouteOption.Night);
            if (dayOnly != dayPolicy.Active || nightOnly != firstPolicy.Active || dayOnly && nightOnly) return null;
            return dayOnly ? "day" : nightOnly ? "night" : "dayAndNight";
        }

        internal static string? ReadFareForChange(World world, Entity line, out FareSetting setting)
        {
            setting = default;
            var entities = world.EntityManager;
            if (!NativeTransportLines.IsTransportLine(entities, line)) return "NOT_TRANSPORT_LINE";
            using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<TransportLineData>(),
                ComponentType.ReadOnly<Policy>(), ComponentType.ReadOnly<PolicySliderData>());
            var writers = source.GetDependency();
            if (!writers.IsCompleted) return "SOURCE_BUSY";
            writers.Complete();
            if (!entities.TryGetComponent<PrefabRef>(line, out var prefab) || !NativeEntityRead.Published(entities, prefab.m_Prefab) ||
                !entities.TryGetComponent<TransportLineData>(prefab.m_Prefab, out var asset))
                return "LINE_PREFAB_UNAVAILABLE";
            if (asset.m_CargoTransport) return "CARGO_LINE";
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs ||
                !entities.TryGetBuffer<Policy>(line, true, out var policies) || policies.Length > MaximumPolicies)
                return "POLICY_UNAVAILABLE";
            var config = NativeTransportLines.ReadConfiguration(entities, prefabs);
            if (ReadSlider(entities, prefabs, config?.m_TicketPricePolicy, policies) is not { Unit: "money" } fare ||
                ConfiguredAmount(fare.Active, fare.Adjustment) is not int current)
                return "POLICY_UNAVAILABLE";
            setting = new FareSetting(fare.Entity, current, fare.Limits);
            return null;
        }

        internal static string? ReadAllocationForChange(World world, Entity line, int expected, int desired,
            out (Entity Policy, NativeTransportLineAllocation.Snapshot Snapshot, float Adjustment) change)
        {
            change = default;
            var entities = world.EntityManager;
            if (!NativeTransportLines.IsTransportLine(entities, line)) return "NOT_TRANSPORT_LINE";
            using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<TransportLineData>(),
                ComponentType.ReadOnly<Policy>(), ComponentType.ReadOnly<PolicySliderData>());
            var writers = source.GetDependency();
            if (!writers.IsCompleted) return "SOURCE_BUSY";
            writers.Complete();
            if (!entities.TryGetComponent<PrefabRef>(line, out var prefab) || !NativeEntityRead.Published(entities, prefab.m_Prefab) ||
                !entities.TryGetComponent<TransportLineData>(prefab.m_Prefab, out var asset))
                return "LINE_PREFAB_UNAVAILABLE";
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs ||
                !entities.TryGetBuffer<Policy>(line, true, out var policies) || policies.Length > MaximumPolicies ||
                ReadSlider(entities, prefabs, NativeTransportLines.ReadConfiguration(entities, prefabs)?.m_VehicleCountPolicy, policies)
                    is not { } slider)
                return "POLICY_UNAVAILABLE";
            if (NativeTransportLineAllocation.Read(entities, prefabs, line, asset, slider.Entity, slider.Limits,
                slider.Active ? (float?)slider.Adjustment : null, out var snapshot) is { } reason)
                return reason;
            if (snapshot.Configured != expected) return "STATE_CHANGED";
            if (snapshot.Configured == desired) return "UNCHANGED";
            if (desired < snapshot.Minimum || desired > snapshot.Maximum) return "COUNT_OUT_OF_RANGE";
            if (snapshot.Adjustment(desired, slider.Entity, slider.Limits, prefabs.GetComponentLookup<PolicySliderData>(true))
                is not float adjustment)
                return "COUNT_UNREPRESENTABLE";
            change = (slider.Entity, snapshot, adjustment);
            return null;
        }

        internal static int? ObserveAppliedCount(EntityManager entities, Entity line, Entity policy, float adjustment,
            NativeTransportLineAllocation.Snapshot snapshot, int desired)
        {
            using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<Policy>(), ComponentType.ReadOnly<RouteModifier>(),
                ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<TransportLineData>());
            var writers = source.GetDependency();
            if (!writers.IsCompleted) return null;
            writers.Complete();
            if (!NativeTransportLines.IsTransportLine(entities, line) ||
                !entities.TryGetBuffer<Policy>(line, true, out var policies) || policies.Length > MaximumPolicies ||
                ReadSetting(policies, policy) is not { Active: true, Adjustment: double observed } || observed != adjustment ||
                !entities.TryGetBuffer<RouteModifier>(line, true, out var modifiers) || !snapshot.MatchesRequestedModifier(modifiers, desired))
                return null;

            // The old duration gates modifier publication. The receipt uses the
            // current line and path, which can change before the native update.
            if (!entities.TryGetComponent<PrefabRef>(line, out var prefab) || !NativeEntityRead.Published(entities, prefab.m_Prefab) ||
                !entities.TryGetComponent<TransportLineData>(prefab.m_Prefab, out var asset) ||
                NativeTransportLineAllocation.ReadDuration(entities, line, asset.m_StopDuration, out float duration) != null)
                return null;
            return NativeTransportLineAllocation.ConfiguredCount(modifiers, asset.m_DefaultVehicleInterval, duration);
        }

        internal static int? ObserveFare(EntityManager entities, Entity line, Entity policy)
        {
            if (!NativeTransportLines.IsTransportLine(entities, line)) return null;
            using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<Policy>());
            var writers = source.GetDependency();
            if (!writers.IsCompleted) return null;
            writers.Complete();
            if (!entities.TryGetBuffer<Policy>(line, true, out var policies) || policies.Length > MaximumPolicies ||
                ReadSetting(policies, policy) is not { } actual) return null;
            return ConfiguredAmount(actual.Active, actual.Adjustment);
        }

        private static int? ConfiguredAmount(bool active, double? adjustment)
        {
            if (!active) return 0;
            return adjustment is double amount && amount > 0 && amount <= int.MaxValue && amount == System.Math.Truncate(amount)
                ? (int)amount : (int?)null;
        }

        internal readonly struct FareSetting
        {
            internal FareSetting(Entity policy, int amount, PolicySliderData limits) => (Policy, Amount, Limits) = (policy, amount, limits);
            internal Entity Policy { get; }
            internal int Amount { get; }
            private PolicySliderData Limits { get; }

            internal float? Adjustment(int desired)
            {
                // The stock setter clamps, and disables the policy for zero.
                if (desired == 0) return math.clamp(0f, Limits.m_Range.min, Limits.m_Range.max);
                float adjustment = desired;
                return (double)adjustment == desired && adjustment >= Limits.m_Range.min && adjustment <= Limits.m_Range.max
                    ? adjustment : (float?)null;
            }
        }

        private static (Entity Entity, bool Active, double? Adjustment, string Unit, PolicySliderData Limits)? ReadSlider(EntityManager entities,
            PrefabSystem prefabs, PolicyPrefab? policy, DynamicBuffer<Policy> policies)
        {
            if (policy == null || !prefabs.TryGetEntity(policy, out var entity) || !NativeEntityRead.Published(entities, entity) ||
                !entities.TryGetComponent<PolicySliderData>(entity, out var limits) ||
                !math.all(math.isfinite(new float4(limits.m_Range.min, limits.m_Range.max, limits.m_Step, limits.m_Default))) ||
                limits.m_Range.min > limits.m_Range.max || limits.m_Step < 0)
                return null;
            string? unit = (PolicySliderUnit)limits.m_Unit switch {
                PolicySliderUnit.money => "money",
                PolicySliderUnit.percentage => "percentage",
                PolicySliderUnit.integer => "integer",
                _ => null,
            };
            if (unit == null || ReadSetting(policies, entity) is not { } value) return null;
            return (entity, value.Active, value.Adjustment, unit, limits);
        }

        private static (bool Active, double? Adjustment)? ReadSetting(DynamicBuffer<Policy> policies, Entity entity)
        {
            bool active = false;
            double? adjustment = null;
            foreach (var value in policies)
            {
                if (value.m_Policy != entity) continue;
                if (adjustment.HasValue || !math.isfinite(value.m_Adjustment)) return null;
                adjustment = value.m_Adjustment;
                active = (value.m_Flags & PolicyFlags.Active) != 0;
            }
            return (active, adjustment);
        }

        internal static TransportLineSettingsResultV2Unavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
