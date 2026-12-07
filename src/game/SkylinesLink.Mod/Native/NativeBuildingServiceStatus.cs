using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Areas;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Economy;
using Game.Policies;
using Game.Prefabs;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using DeathcareFacility = Game.Buildings.DeathcareFacility;
using GarbageFacility = Game.Buildings.GarbageFacility;
using Hospital = Game.Buildings.Hospital;
using PrefabRef = Game.Prefabs.PrefabRef;
using School = Game.Buildings.School;
using ServiceArea = Game.Areas.SubArea;
using Occupancy = SkylinesLink.Contracts.BuildingServiceStatusResultV3ServiceStatusOccupancyItem;
using Stock = SkylinesLink.Contracts.BuildingServiceStatusResultV3ServiceStatusStorageItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeBuildingServiceStatus
    {
        private const int MaximumMembers = 256;
        private const string SourceBusy = "SOURCE_BUSY";
        private const string WorkLimit = "WORK_LIMIT";
        private const string InvalidQuantity = "INVALID_QUANTITY";
        private const string PrefabUnavailable = "PREFAB_UNAVAILABLE";
        private const string IncompleteStorage = "INCOMPLETE_STORAGE";

        internal static BuildingServiceStatusResultV3 Capture(World world, Entity entity, EntityReadQuery query, uint frame)
        {
            var entities = world.EntityManager;
            if (!entities.HasComponent<Building>(entity)) return Unavailable("NOT_BUILDING");
            using var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<Building>());
            if (!Ready(readers)) return Unavailable(SourceBusy);

            var building = entities.GetComponentData<Building>(entity);
            var (inactive, emptying) = ReadEligibility(world, entity);
            var storage = new List<Stock>();
            if (query.IncludeStorage)
            {
                if (entities.HasComponent<GarbageFacility>(entity)) storage.Add(ReadGarbage(entities, entity));
                if (entities.HasComponent<DeathcareFacility>(entity)) storage.Add(ReadBodies(entities, entity));
            }
            return new BuildingServiceStatusResultV3ServiceStatus {
                Kind = "serviceStatus",
                Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Building = new() { Index = entity.Index, Version = entity.Version },
                SimulationFrame = frame,
                InactivePolicy = BuildingUtils.CheckOption(building, BuildingOption.Inactive),
                EmptyingPolicy = BuildingUtils.CheckOption(building, BuildingOption.Empty),
                InactiveChange = inactive.Status,
                EmptyingChange = emptying.Status,
                Storage = storage,
                Occupancy = query.IncludeOccupancy ? new(ReadOccupancies(entities, entity)) : default,
            };
        }

        private static List<Occupancy> ReadOccupancies(EntityManager entities, Entity building)
        {
            var result = new List<Occupancy>();
            if (entities.HasComponent<School>(building))
                result.Add(ReadOccupancy<Student, SchoolData>(entities, building, "students", static data => data.m_StudentCapacity));
            if (entities.HasComponent<Hospital>(building))
                result.Add(ReadOccupancy<Patient, HospitalData>(entities, building, "patients", static data => data.m_PatientCapacity));
            return result;
        }

        private static Occupancy ReadOccupancy<TMember, TData>(EntityManager entities, Entity building, string unit,
            Func<TData, int> capacity) where TMember : unmanaged, IBufferElementData
            where TData : unmanaged, IComponentData, ICombineData<TData>
        {
            using var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<TMember>(), ComponentType.ReadOnly<TData>(),
                ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<InstalledUpgrade>());
            if (!Ready(readers)) return new() {
                Unit = unit, RosterCount = new() { Reason = SourceBusy }, ConfiguredCapacity = new() { Reason = SourceBusy }
            };

            // The original facility panel uses the registered roster, which also includes people away from the facility.
            int? count = entities.TryGetBuffer<TMember>(building, true, out var roster) ? roster.Length : (int?)null;
            var data = ReadData<TData>(entities, building, ReadPrefab(entities, building), out var capacityIssue);
            int places = capacity(data);
            if (places < 0) capacityIssue ??= InvalidQuantity;
            return new() {
                Unit = unit,
                RosterCount = new() { Value = count, Reason = count.HasValue ? null : "ROSTER_UNAVAILABLE" },
                ConfiguredCapacity = new() { Value = capacityIssue == null ? places : (long?)null, Reason = capacityIssue },
            };
        }

        internal static (PolicyChoice Inactive, PolicyChoice Emptying) ReadEligibility(World world, Entity building)
        {
            var entities = world.EntityManager;
            if (!entities.HasBuffer<Policy>(building)) return (new("NO_POLICY_BUFFER"), new("NO_POLICY_BUFFER"));
            using var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.ReadOnly<GarbageFacilityData>(), ComponentType.ReadOnly<BuildingOptionData>());
            if (!Ready(readers)) return (new(SourceBusy), new(SourceBusy));

            bool supportsInactive = entities.HasComponent<CityServiceUpkeep>(building) && entities.HasBuffer<Efficiency>(building);
            var prefab = ReadPrefab(entities, building);
            // The normal building action checks the main prefab for long-term storage.
            bool supportsEmptying = prefab != Entity.Null &&
                entities.TryGetComponent<GarbageFacilityData>(prefab, out var garbage) && garbage.m_LongTermStorage;
            PolicyPrefab? inactiveAsset = null, emptyingAsset = null;
            // ActionsSection resolves these definitions from the current UI policy registry.
            if ((supportsInactive || supportsEmptying) && world.GetExistingSystemManaged<UIInitializeSystem>()?.policies is { } policies)
            {
                foreach (var policy in policies)
                {
                    if (policy == null) continue;
                    if (supportsInactive && policy.name == "Out of Service") inactiveAsset = policy;
                    if (supportsEmptying && policy.name == "Empty") emptyingAsset = policy;
                }
            }

            var prefabs = world.GetExistingSystemManaged<PrefabSystem>();
            var inactive = supportsInactive ? ReadPolicy(entities, prefabs, inactiveAsset, BuildingOption.Inactive)
                : new PolicyChoice("NOT_SERVICE_FACILITY");
            var emptying = supportsEmptying ? ReadPolicy(entities, prefabs, emptyingAsset, BuildingOption.Empty)
                : new PolicyChoice(prefab == Entity.Null ? PrefabUnavailable : "NOT_LONG_TERM_GARBAGE_STORAGE");
            return (inactive, emptying);
        }

        private static PolicyChoice ReadPolicy(EntityManager entities, PrefabSystem? prefabs, PolicyPrefab? policy, BuildingOption option) =>
            prefabs != null && policy != null && prefabs.TryGetEntity(policy, out var entity) && NativeEntityRead.Published(entities, entity) &&
                entities.HasComponent<PolicyData>(entity) && entities.TryGetComponent<BuildingOptionData>(entity, out var data) &&
                (data.m_OptionMask & (1u << (int)option)) != 0
                ? new PolicyChoice("eligible", entity) : new PolicyChoice("POLICY_UNAVAILABLE");

        internal readonly struct PolicyChoice
        {
            internal PolicyChoice(string status, Entity asset = default) { Status = status; Asset = asset; }
            internal string Status { get; }
            internal Entity Asset { get; }
        }

        private static Stock ReadGarbage(EntityManager entities, Entity building)
        {
            const string unit = "garbage";
            using var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<GarbageFacility>(),
                ComponentType.ReadOnly<Resources>(), ComponentType.ReadOnly<ServiceArea>(), ComponentType.ReadOnly<Storage>(),
                ComponentType.ReadOnly<Geometry>(), ComponentType.ReadOnly<Owner>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.ReadOnly<GarbageFacilityData>(), ComponentType.ReadOnly<InstalledUpgrade>(),
                ComponentType.ReadOnly<StorageAreaData>());
            if (!Ready(readers)) return WithUnreadStock(unit, SourceBusy);

            string? amountIssue = null;
            long amount = 0;
            if (!entities.TryGetBuffer<Resources>(building, true, out var resources)) amountIssue = IncompleteStorage;
            else if (resources.Length > MaximumMembers) amountIssue = WorkLimit;
            else amount = EconomyUtils.GetResources(Resource.Garbage, resources);
            if (amount < 0) amountIssue = InvalidQuantity;

            var prefab = ReadPrefab(entities, building);
            var data = ReadData<GarbageFacilityData>(entities, building, prefab, out var configurationIssue);
            var (areaAmount, areaCapacity, stockIssue, capacityIssue) = ReadStorageAreas(entities, building);
            var reportedRate = entities.GetComponentData<GarbageFacility>(building).m_ProcessingRate;
            if (data.m_GarbageCapacity < 0) capacityIssue ??= InvalidQuantity;
            return MakeStock(unit, amount + areaAmount, amountIssue ?? stockIssue, data.m_GarbageCapacity + areaCapacity,
                configurationIssue ?? capacityIssue, data.m_ProcessingSpeed, configurationIssue, reportedRate, null);
        }

        private static (long Amount, long Capacity, string? AmountIssue, string? CapacityIssue) ReadStorageAreas(
            EntityManager entities, Entity building)
        {
            if (!entities.TryGetBuffer<ServiceArea>(building, true, out var areas)) return default;
            if (areas.Length > MaximumMembers) return (0, 0, WorkLimit, WorkLimit);
            long amount = 0, capacity = 0;
            string? amountIssue = null, capacityIssue = null;
            var counted = areas.Length > 1 ? new HashSet<Entity>() : null;
            foreach (var member in areas)
            {
                var area = member.m_Area;
                if (!NativeEntityRead.Published(entities, area)) return (0, 0, IncompleteStorage, IncompleteStorage);
                if (!entities.TryGetComponent<Storage>(area, out var stock)) continue;
                if (counted?.Add(area) == false || entities.TryGetComponent<Owner>(area, out var owner) && owner.m_Owner != building ||
                    !entities.TryGetComponent<StorageAreaData>(ReadPrefab(entities, area), out var storage))
                    return (0, 0, IncompleteStorage, IncompleteStorage);
                amount += stock.m_Amount;
                if (stock.m_Amount < 0) amountIssue = InvalidQuantity;
                if (!entities.TryGetComponent<Geometry>(area, out var geometry)) capacityIssue = IncompleteStorage;
                else if (geometry.m_SurfaceArea < 0 || float.IsNaN(geometry.m_SurfaceArea) || float.IsInfinity(geometry.m_SurfaceArea) ||
                    storage.m_Capacity < 0) capacityIssue = InvalidQuantity;
                else
                {
                    int areaCapacity = AreaUtils.CalculateStorageCapacity(geometry, storage);
                    if (areaCapacity < 0) capacityIssue = InvalidQuantity;
                    else capacity += areaCapacity;
                }
            }
            return (amount, capacity, amountIssue, capacityIssue);
        }

        private static Stock ReadBodies(EntityManager entities, Entity building)
        {
            const string unit = "bodies";
            using var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<DeathcareFacility>(), ComponentType.ReadOnly<Patient>(),
                ComponentType.ReadOnly<Efficiency>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<InstalledUpgrade>(),
                ComponentType.ReadOnly<DeathcareFacilityData>());
            if (!Ready(readers)) return WithUnreadStock(unit, SourceBusy);

            int stored = entities.GetComponentData<DeathcareFacility>(building).m_LongTermStoredCount;
            int queued = entities.TryGetBuffer<Patient>(building, true, out var patients) ? patients.Length : 0;
            var data = ReadData<DeathcareFacilityData>(entities, building, ReadPrefab(entities, building), out var configurationIssue);
            string? rateIssue = configurationIssue;
            float reportedRate = 0;
            if (!entities.TryGetBuffer<Efficiency>(building, true, out var efficiency)) rateIssue ??= "EFFICIENCY_UNAVAILABLE";
            else if (efficiency.Length > MaximumMembers) rateIssue ??= WorkLimit;
            else if (rateIssue == null) reportedRate = data.m_ProcessingRate * BuildingUtils.GetEfficiency(buffer: efficiency);
            return MakeStock(unit, (long)stored + queued, stored < 0 ? InvalidQuantity : null, data.m_StorageCapacity,
                configurationIssue, data.m_ProcessingRate, configurationIssue, reportedRate, rateIssue);
        }

        private static Entity ReadPrefab(EntityManager entities, Entity entity) =>
            entities.TryGetComponent<PrefabRef>(entity, out var prefab) && NativeEntityRead.Published(entities, prefab.m_Prefab)
                ? prefab.m_Prefab : Entity.Null;

        private static T ReadData<T>(EntityManager entities, Entity building, Entity prefab, out string? issue)
            where T : unmanaged, IComponentData, ICombineData<T>
        {
            issue = null;
            if (prefab == Entity.Null) issue = PrefabUnavailable;
            else if (entities.TryGetBuffer<InstalledUpgrade>(building, true, out var upgrades) && upgrades.Length > MaximumMembers)
                issue = WorkLimit;
            else if (UpgradeUtils.TryGetCombinedComponent<T>(entities, building, prefab, out var data)) return data;
            else issue = PrefabUnavailable;
            return default;
        }

        private static Stock WithUnreadStock(string unit, string issue) => MakeStock(unit, 0, issue, 0, issue, 0, issue, 0, issue);

        private static Stock MakeStock(string unit, long amount, string? amountIssue, long capacity, string? capacityIssue,
            double rated, string? ratedIssue, double reported, string? reportedIssue)
        {
            if (capacity < 0) capacityIssue ??= InvalidQuantity;
            if (!ValidRate(rated)) ratedIssue ??= InvalidQuantity;
            if (!ValidRate(reported)) reportedIssue ??= InvalidQuantity;
            return new Stock {
                Unit = unit,
                Amount = new() { Value = amountIssue == null ? amount : (long?)null, Reason = amountIssue },
                Capacity = new() { Value = capacityIssue == null ? capacity : (long?)null, Reason = capacityIssue },
                RatedProcessingPerDay = new() { Value = ratedIssue == null ? rated : (double?)null, Reason = ratedIssue },
                ReportedProcessingPerDay = new() { Value = reportedIssue == null ? reported : (double?)null, Reason = reportedIssue }
            };
        }

        private static bool ValidRate(double value) => value >= 0 && value <= 9007199254740991L;

        private static bool Ready(EntityQuery query)
        {
            var dependency = query.GetDependency();
            if (!dependency.IsCompleted) return false;
            dependency.Complete();
            return true;
        }

        internal static BuildingServiceStatusResultV3Unavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
