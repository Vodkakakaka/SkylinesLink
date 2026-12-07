using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Prefabs;
using Game.Routes;
using Game.Tools;
using Game.Vehicles;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using SkylinesLink.Shared.Operations;
using Unity.Collections;
using Unity.Entities;
using VehicleOption = SkylinesLink.Contracts.TransportLineVehicleOptionsResultV3TransportVehicleOptionsEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal static partial class NativeTransportVehicleOptions
    {
        // This is an on-demand UI-equivalent query. Bound the native selector's
        // source set before allocating or running a list for a large mod catalog.
        private const int MaximumSources = 4096;

        internal static TransportLineVehicleOptionsResultV3 Capture(UpdateSystem update, World world, Entity line,
            EntityReadQuery request, uint frame)
        {
            var entities = world.EntityManager;
            bool secondaryColumn = request.TransportView == "secondary";
            if (ReadSelected(entities, line, secondaryColumn, false, out var lineData, out var selected) is { } unavailable)
                return Unavailable(unavailable);
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs) return Unavailable("SOURCE_UNAVAILABLE");

            using var primary = new NativeList<Entity>(Allocator.Temp);
            using var secondary = new NativeList<Entity>(Allocator.Temp);
            if (ReadCandidates(update, world, lineData, primary, secondary, out var matchingDepots, out var energy) is { } reason)
                return Unavailable(reason);

            var candidates = secondaryColumn ? secondary : primary;
            int offset = request.PageOffset;
            if (offset > candidates.Length) return Unavailable("TRANSPORT_OPTION_WINDOW_CHANGED");
            int end = offset + Math.Min(EntityReadBroker.WindowSize, candidates.Length - offset);
            var entries = new List<VehicleOption>(end - offset);
            for (int slot = offset; slot < end; slot++)
            {
                var candidate = candidates[slot];
                var model = NativeTransportVehicles.ReadModel(entities, prefabs, candidate, allowUnset: false);
                entries.Add(new VehicleOption { Slot = slot,
                    State = model.Prefab == null ? "unresolved" :
                        entities.HasEnabledComponent<Locked>(candidate) ? "locked" : "available",
                    Prefab = model.Prefab is { } p ? new() { Index = p.Index, Version = p.Version } : null,
                    NativeId = model.NativeId,
                    PassengerCapacity = model.Prefab != null &&
                        entities.TryGetComponent<PublicTransportVehicleData>(candidate, out var passenger) &&
                        passenger.m_PassengerCapacity >= 0 ? passenger.m_PassengerCapacity : (long?)null,
                    CargoCapacity = model.Prefab != null &&
                        entities.TryGetComponent<CargoTransportVehicleData>(candidate, out var cargo) &&
                        cargo.m_CargoCapacity >= 0 ? cargo.m_CargoCapacity : (long?)null
                });
            }

            return new TransportLineVehicleOptionsResultV3TransportVehicleOptions {
                Kind = "transportVehicleOptions", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                Line = new() { Index = line.Index, Version = line.Version }, Column = request.TransportView!,
                Mode = NativeTransportLines.ModeName(lineData.m_TransportType)!, Service = lineData.m_CargoTransport ? "cargo" : "passenger", SimulationFrame = frame,
                MatchingDepots = matchingDepots, DepotFuel = (energy & EnergyTypes.Fuel) != 0,
                DepotElectricity = (energy & EnergyTypes.Electricity) != 0,
                Offset = offset, TotalSlots = candidates.Length, NextOffset = end < candidates.Length ? end : (long?)null,
                Entries = entries, SelectionVersion = SelectionVersion(selected, secondaryColumn)
            };
        }

        private static string? ReadSelected(EntityManager entities, Entity line, bool secondary, bool writable,
            out TransportLineData data, out DynamicBuffer<VehicleModel> selected)
        {
            data = default;
            selected = default;
            if (!NativeEntityRead.Published(entities, line) || !NativeTransportLines.IsTransportLine(entities, line))
                return "NOT_TRANSPORT_LINE";
            using var dependencies = entities.CreateEntityQuery(ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<TransportLineData>(),
                writable ? ComponentType.ReadWrite<VehicleModel>() : ComponentType.ReadOnly<VehicleModel>());
            var ready = dependencies.GetDependency();
            if (!ready.IsCompleted) return "SOURCE_BUSY";
            ready.Complete();
            if (!entities.TryGetComponent<PrefabRef>(line, out var linePrefab) ||
                !entities.TryGetComponent<TransportLineData>(linePrefab.m_Prefab, out data) ||
                NativeTransportLines.ModeName(data.m_TransportType) == null || (!data.m_PassengerTransport && !data.m_CargoTransport))
                return "LINE_MODE_UNAVAILABLE";
            if (secondary && data.m_TransportType is not (TransportType.Train or TransportType.Tram or TransportType.Subway))
                return "VEHICLE_COLUMN_UNAVAILABLE";
            if (!entities.TryGetBuffer<VehicleModel>(line, !writable, out selected)) return "VEHICLE_SELECTION_UNAVAILABLE";
            return selected.Length <= MaximumSources ? null : "SOURCE_BUDGET_EXCEEDED";
        }

        private static string? ReadCandidates(UpdateSystem update, World world, TransportLineData lineData,
            NativeList<Entity> primary, NativeList<Entity> secondary, out int matchingDepots, out EnergyTypes energy)
        {
            matchingDepots = 0;
            energy = default;
            if (world.GetExistingSystemManaged<CityConfigurationSystem>() is not { } configuration)
                return "SOURCE_UNAVAILABLE";

            var entities = world.EntityManager;
            using var depots = entities.CreateEntityQuery(ComponentType.ReadOnly<Game.Buildings.TransportDepot>(),
                ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
            using var vehicles = entities.CreateEntityQuery(TransportVehicleSelectData.GetEntityQueryDesc());
            using var dependencies = entities.CreateEntityQuery(ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.ReadOnly<InstalledUpgrade>(), ComponentType.ReadOnly<TransportDepotData>(),
                ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<Locked>(), ComponentType.ReadOnly<ObjectRequirementElement>(),
                ComponentType.ReadOnly<ThemeData>(), ComponentType.ReadOnly<TrainData>(),
                ComponentType.ReadOnly<TrainEngineData>(), ComponentType.ReadOnly<TrainCarriageData>(),
                ComponentType.ReadOnly<MultipleUnitTrainData>(), ComponentType.ReadOnly<Game.Prefabs.TaxiData>(),
                ComponentType.ReadOnly<CarData>(), ComponentType.ReadOnly<AircraftData>(),
                ComponentType.ReadOnly<AirplaneData>(), ComponentType.ReadOnly<HelicopterData>(),
                ComponentType.ReadOnly<WatercraftData>(), ComponentType.ReadOnly<ObjectData>(),
                ComponentType.ReadOnly<MovingObjectData>(), ComponentType.ReadOnly<TrainObjectData>(),
                ComponentType.ReadOnly<VehicleCarriageElement>());
            var sourceWriters = dependencies.GetDependency();
            var vehicleWriters = vehicles.GetDependency();
            var depotWriters = depots.GetDependency();
            if (!sourceWriters.IsCompleted || !vehicleWriters.IsCompleted || !depotWriters.IsCompleted) return "SOURCE_BUSY";
            sourceWriters.Complete();
            vehicleWriters.Complete();
            depotWriters.Complete();
            if (depots.CalculateEntityCount() > MaximumSources || vehicles.CalculateEntityCount() > MaximumSources)
                return "SOURCE_BUDGET_EXCEEDED";

            (matchingDepots, energy) = DepotRequirements(update, depots, lineData.m_TransportType);
            var selector = new TransportVehicleSelectData(update);
            selector.PreUpdate(update, configuration, vehicles, Allocator.TempJob, out var ready);
            try
            {
                ready.Complete();
                selector.ListVehicles(lineData.m_TransportType, energy, lineData.m_SizeClass,
                    lineData.m_CargoTransport ? default : PublicTransportPurpose.TransportLine,
                    lineData.m_CargoTransport ? (Game.Economy.Resource)ulong.MaxValue : default, primary, secondary, true);
                return null;
            }
            finally { selector.PostUpdate(ready); }
        }

        internal static string SelectionVersion(DynamicBuffer<VehicleModel> selected, bool secondary)
        {
            var references = new List<(int Index, int Version)>(selected.Length);
            foreach (var row in selected)
            {
                var asset = secondary ? row.m_SecondaryPrefab : row.m_PrimaryPrefab;
                if (asset != Entity.Null) references.Add((asset.Index, asset.Version));
            }
            return TransportVehicleSelectionIdentity.Compute(references);
        }

        private static (int Count, EnergyTypes Energy) DepotRequirements(UpdateSystem update, EntityQuery depots, TransportType mode)
        {
            var prefabReferences = update.GetComponentLookup<PrefabRef>(true);
            var depotData = update.GetComponentLookup<TransportDepotData>(true);
            var upgrades = update.GetBufferLookup<InstalledUpgrade>(true);
            using var chunks = depots.ToArchetypeChunkArray(Allocator.Temp);
            var entityType = update.GetEntityTypeHandle();
            int count = 0;
            EnergyTypes energy = default;
            foreach (var chunk in chunks)
            foreach (var depot in chunk.GetNativeArray(entityType))
            {
                if (!prefabReferences.TryGetComponent(depot, out var prefab)) continue;
                bool resolved = depotData.TryGetComponent(prefab.m_Prefab, out var data);
                if (upgrades.TryGetBuffer(depot, out var installed))
                    resolved |= UpgradeUtils.CombineStats(ref data, installed, ref prefabReferences, ref depotData);
                if (!resolved || data.m_TransportType != mode) continue;
                count++;
                energy |= data.m_EnergyTypes;
            }
            return (count, energy);
        }

        internal static TransportLineVehicleOptionsResultV3Unavailable Unavailable(string reason) =>
            new() { Kind = "unavailable", Reason = reason };
    }
}