using System;
using Colossal.Entities;
using Game.Buildings;
using Game.Net;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using RoadRead = SkylinesLink.Contracts.BuildingInfrastructureResultInfrastructureRoad;
using Service = SkylinesLink.Contracts.BuildingInfrastructureResultInfrastructureServicesItem;
using Reading = SkylinesLink.Contracts.BuildingInfrastructureResultInfrastructureServicesItemReading;
using Observed = SkylinesLink.Contracts.BuildingInfrastructureResultInfrastructureServicesItemReadingObserved;
using Missing = SkylinesLink.Contracts.BuildingInfrastructureResultInfrastructureServicesItemReadingUnavailable;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeBuildingInfrastructure
    {
        internal const int RoadBackReferenceLimit = 256;

        internal static BuildingInfrastructureResult Capture(EntityManager entities, Entity entity, EntityReadQuery query, uint frame)
        {
            if (!entities.HasComponent<Building>(entity))
                return Unavailable("NOT_BUILDING");

            // Join only already-finished writers. The query supplies a dependency
            // fence for the component types and is never used to enumerate buildings.
            using var types = entities.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<ConnectedBuilding>(),
                ComponentType.ReadOnly<ElectricityConsumer>(), ComponentType.ReadOnly<WaterConsumer>());
            var writers = types.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();

            bool hasElectricity = entities.TryGetComponent<ElectricityConsumer>(entity, out var electricity);
            bool hasWater = entities.TryGetComponent<WaterConsumer>(entity, out var water);
            return new BuildingInfrastructureResultInfrastructure {
                Kind = "infrastructure",
                Scope = new BuildingInfrastructureResultInfrastructureScope { InstanceId = query.InstanceId, Generation = query.Generation },
                Building = new BuildingInfrastructureResultInfrastructureBuilding { Index = entity.Index, Version = entity.Version },
                SimulationFrame = frame,
                Road = ReadRoad(entities, entity, entities.GetComponentData<Building>(entity).m_RoadEdge),
                Services = new(3) {
                    new Service { Service = "electricity", Reading = ReadConsumption(hasElectricity, electricity.electricityConnected,
                        electricity.m_WantedConsumption, electricity.m_FulfilledConsumption) },
                    new Service { Service = "freshWater", Reading = ReadConsumption(hasWater, water.waterConnected,
                        water.m_WantedConsumption, water.m_FulfilledFresh) },
                    new Service { Service = "sewage", Reading = ReadConsumption(hasWater, water.sewageConnected,
                        water.m_WantedConsumption, water.m_FulfilledSewage) }
                }
            };
        }

        internal static RoadRead ReadRoad(EntityManager entities, Entity building, Entity edge)
        {
            if (edge == Entity.Null) return new RoadRead { State = "NO_STORED_EDGE" };
            var result = new RoadRead { State = "EDGE_UNAVAILABLE" };
            if (edge.Index <= 0 || edge.Version <= 0) return result;
            result.Edge = new BuildingInfrastructureResultInfrastructureRoadEdge { Index = edge.Index, Version = edge.Version };
            if (!NativeEntityRead.Published(entities, edge) || !entities.HasComponent<Edge>(edge)) return result;
            if (!entities.HasBuffer<ConnectedBuilding>(edge))
            {
                result.State = "BACK_REFERENCE_UNAVAILABLE";
                return result;
            }
            var connected = entities.GetBuffer<ConnectedBuilding>(edge, isReadOnly: true);
            int count = Math.Min(connected.Length, RoadBackReferenceLimit);
            for (int i = 0; i < count; i++)
                if (connected[i].m_Building == building)
                {
                    result.State = "LINKED";
                    return result;
                }
            result.State = connected.Length == count ? "BACK_REFERENCE_MISSING" : "WORK_LIMIT";
            return result;
        }

        internal static Reading ReadConsumption(bool present, bool connected, int wanted, int fulfilled)
        {
            if (!present) return new Missing { Kind = "unavailable", Reason = "NO_CONSUMER" };
            if (wanted < 0 || fulfilled < 0) return new Missing { Kind = "unavailable", Reason = "INVALID_QUANTITY" };
            return new Observed { Kind = "observed", NativeConnectionFlag = connected, Wanted = wanted, Fulfilled = fulfilled };
        }

        private static BuildingInfrastructureResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
