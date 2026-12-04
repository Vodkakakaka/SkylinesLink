using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Buildings;
using Game.Net;
using Game.Simulation;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.NativeUtilityOverview;
using ConnectionData = Game.Prefabs.ElectricityConnectionData;
using PrefabRef = Game.Prefabs.PrefabRef;
using SubNet = Game.Net.SubNet;
using Voltage = Game.Prefabs.ElectricityConnection.Voltage;
using Equipment = SkylinesLink.Contracts.UtilityFacilityResultUtilityFacilityEquipmentItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeUtilityFacility
    {
        private const int TransformerWorkLimit = 256;

        internal static UtilityFacilityResult Capture(EntityManager entities, Entity building, EntityReadQuery query, uint frame)
        {
            if (!entities.HasComponent<Building>(building)) return Unavailable("NOT_BUILDING");

            var equipment = new List<Equipment>();
            AddReading<ElectricityProducer>(entities, building, equipment, "generator", static producer =>
                new UtilityFacilityResultUtilityFacilityEquipmentItemGenerator {
                    Kind = "generator", CapacityKw = ReadElectricQuantity(producer.m_Capacity), ProducedKw = ReadElectricQuantity(producer.m_LastProduction)
                });
            AddReading<Battery>(entities, building, equipment, "battery", static battery =>
                new UtilityFacilityResultUtilityFacilityEquipmentItemBattery {
                    Kind = "battery", CapacityKwh = ReadElectricQuantity(battery.m_Capacity),
                    StoredKwh = battery.m_StoredEnergy >= 0 ? ReadElectricQuantity(battery.storedEnergyHours) : null,
                    ChargeFlowKw = ElectricPanelUnits(battery.m_LastFlow)
                });
            if (entities.HasComponent<Transformer>(building)) equipment.Add(ReadTransformer(entities, building));
            AddReading<WaterPumpingStation>(entities, building, equipment, "waterPump", static pump =>
                new UtilityFacilityResultUtilityFacilityEquipmentItemWaterPump {
                    Kind = "waterPump", Capacity = ReadWaterQuantity(pump.m_Capacity), Supplied = ReadWaterQuantity(pump.m_LastProduction)
                });
            AddReading<SewageOutlet>(entities, building, equipment, "sewageOutlet", static outlet =>
                new UtilityFacilityResultUtilityFacilityEquipmentItemSewageOutlet {
                    Kind = "sewageOutlet", Capacity = ReadWaterQuantity(outlet.m_Capacity), Processed = ReadWaterQuantity(outlet.m_LastProcessed),
                    Purified = ReadWaterQuantity(outlet.m_LastPurified)
                });
            return new UtilityFacilityResultUtilityFacility {
                Kind = "utilityFacility", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Facility = new() { Index = building.Index, Version = building.Version }, SimulationFrame = frame, Equipment = equipment
            };
        }

        private static void AddReading<T>(EntityManager entities, Entity building, List<Equipment> equipment, string kind,
            Func<T, Equipment> capture) where T : unmanaged, IComponentData
        {
            if (!entities.HasComponent<T>(building)) return;
            using var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<T>());
            equipment.Add(Ready(readers) ? capture(entities.GetComponentData<T>(building)) : Missing(kind, "SOURCE_BUSY"));
        }

        private static Equipment ReadTransformer(EntityManager entities, Entity building)
        {
            using var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<ElectricityBuildingConnection>(),
                ComponentType.ReadOnly<InstalledUpgrade>(), ComponentType.ReadOnly<SubNet>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.ReadOnly<ConnectionData>(), ComponentType.ReadOnly<ElectricityNodeConnection>(),
                ComponentType.ReadOnly<ElectricityValveConnection>(), ComponentType.ReadOnly<ConnectedFlowEdge>(),
                ComponentType.ReadOnly<ElectricityFlowEdge>());
            if (!Ready(readers)) return Missing("transformer", "SOURCE_BUSY");
            if (!entities.TryGetComponent<ElectricityBuildingConnection>(building, out var connection) ||
                !IsFlowNode(entities, connection.m_TransformerNode)) return Missing("transformer", "GRAPH_UNAVAILABLE");

            int remaining = TransformerWorkLimit;
            long highCapacity = 0, lowCapacity = 0, netLowFlow = 0;
            bool capacityKnown = true, lowFlowKnown = true;
            int observedPorts = 0, observedLowPorts = 0;
            var seen = new HashSet<Entity>();
            if (!ReadSubnets(building)) return Missing("transformer", "WORK_LIMIT");
            if (entities.TryGetBuffer<InstalledUpgrade>(building, true, out var upgrades))
            {
                remaining -= upgrades.Length;
                if (remaining < 0) return Missing("transformer", "WORK_LIMIT");
                foreach (var upgrade in upgrades)
                    if (!BuildingUtils.CheckOption(upgrade, BuildingOption.Inactive) &&
                        NativeEntityRead.Published(entities, upgrade.m_Upgrade) && !ReadSubnets(upgrade.m_Upgrade))
                        return Missing("transformer", "WORK_LIMIT");
            }
            if (observedPorts == 0) return Missing("transformer", "GRAPH_UNAVAILABLE");
            return new UtilityFacilityResultUtilityFacilityEquipmentItemTransformer {
                Kind = "transformer",
                RegisteredCapacityKw = capacityKnown ? ElectricPanelUnits(Math.Min(highCapacity, lowCapacity)) : (double?)null,
                NetToLowVoltageKw = lowFlowKnown && observedLowPorts > 0 ? ElectricPanelUnits(netLowFlow) : (double?)null
            };

            bool ReadSubnets(Entity owner)
            {
                if (!entities.TryGetBuffer<SubNet>(owner, true, out var subnets)) return true;
                remaining -= subnets.Length;
                if (remaining < 0) return false;
                foreach (var subnet in subnets)
                {
                    var marker = subnet.m_SubNet;
                    if (!NativeEntityRead.Published(entities, marker) || !entities.HasComponent<Node>(marker) ||
                        !entities.TryGetComponent<ElectricityValveConnection>(marker, out var valve) || !seen.Add(marker)) continue;
                    if (!entities.TryGetComponent<PrefabRef>(marker, out var prefab) || !NativeEntityRead.Published(entities, prefab.m_Prefab) ||
                        !entities.TryGetComponent<ConnectionData>(prefab.m_Prefab, out var data) ||
                        data.m_Voltage != Voltage.Low && data.m_Voltage != Voltage.High)
                    {
                        capacityKnown = lowFlowKnown = false;
                        continue;
                    }
                    var low = data.m_Voltage == Voltage.Low;
                    if (!entities.TryGetComponent<ElectricityNodeConnection>(marker, out var local) ||
                        !TryReadPort(entities, connection.m_TransformerNode, valve.m_ValveNode, local.m_ElectricityNode,
                            ref remaining, out var portCapacity, out var flow))
                    {
                        if (remaining < 0) return false;
                        capacityKnown = false;
                        if (low) lowFlowKnown = false;
                        continue;
                    }
                    observedPorts++;
                    if (portCapacity < 0) capacityKnown = false;
                    if (low)
                    {
                        observedLowPorts++;
                        lowCapacity += portCapacity;
                        netLowFlow += flow;
                    }
                    else highCapacity += portCapacity;
                }
                return true;
            }
        }

        private static bool TryReadPort(EntityManager entities, Entity hub, Entity valve, Entity local, ref int remaining, out int capacity, out int flow)
        {
            capacity = flow = 0;
            if (hub == valve || hub == local || valve == local || !IsFlowNode(entities, valve) || !IsFlowNode(entities, local)) return false;
            var (inside, outside) = NativeFlowLinks.Read<ElectricityFlowEdge>(entities, hub, valve, local,
                static value => (value.m_Start, value.m_End), ref remaining);
            if (inside.Edge is not { } transfer || outside.Edge is not { } line) return false;
            capacity = Math.Min(transfer.m_Capacity, line.m_Capacity);
            flow = line.m_Flow;
            return true;
        }

        private static bool IsFlowNode(EntityManager entities, Entity node) =>
            NativeEntityRead.Published(entities, node) && entities.HasComponent<ElectricityFlowNode>(node);

        private static bool Ready(EntityQuery query)
        {
            var writers = query.GetDependency();
            if (!writers.IsCompleted) return false;
            writers.Complete();
            return true;
        }

        private static Equipment Missing(string equipment, string reason) => new UtilityFacilityResultUtilityFacilityEquipmentItemUnavailable {
            Kind = "unavailable", Equipment = equipment, Reason = reason
        };

        internal static UtilityFacilityResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
