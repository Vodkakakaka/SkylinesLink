using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Routes;
using Game.Tools;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using PrefabRef = Game.Prefabs.PrefabRef;
using OutsideConnectionData = Game.Prefabs.OutsideConnectionData;
using OutsideConnectionTransferType = Game.Prefabs.OutsideConnectionTransferType;
using OutsideConnection = Game.Objects.OutsideConnection;
using Transform = Game.Objects.Transform;
using OutsideEntry = SkylinesLink.Contracts.TransportOutsideResultTransportOutsideEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeTransportOutside
    {
        internal static TransportOutsideResult Capture(EntityManager entities, EntityReadQuery request, uint frame)
        {
            // The outside network system lists these objects separately from its generated lanes.
            using var directory = entities.CreateEntityQuery(ComponentType.ReadOnly<OutsideConnection>(),
                ComponentType.ReadOnly<Transform>(), ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Game.Objects.ElectricityOutsideConnection>(), ComponentType.Exclude<Game.Objects.WaterPipeOutsideConnection>());
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<Owner>(), ComponentType.ReadOnly<Node>(),
                ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<OutsideConnectionData>(),
                ComponentType.ReadOnly<ConnectedEdge>(), ComponentType.ReadOnly<TransportStop>());
            var directoryWriters = directory.GetDependency();
            var factWriters = facts.GetDependency();
            if (!directoryWriters.IsCompleted || !factWriters.IsCompleted) return Unavailable("SOURCE_BUSY");
            directoryWriters.Complete();
            factWriters.Complete();

            int offset = request.PageOffset;
            int total = directory.CalculateEntityCount();
            if (offset > total) return Unavailable("TRANSPORT_OUTSIDE_WINDOW_CHANGED");
            int length = Math.Min(EntityReadBroker.WindowSize, total - offset);
            return new TransportOutsideResultTransportOutside {
                Kind = "transportOutside",
                Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                SimulationFrame = frame, Offset = offset, TotalSlots = total,
                NextOffset = offset + length < total ? offset + length : (long?)null,
                Entries = NativeEntityRead.ReadPage(entities, directory, offset, length,
                    (connection, slot) => ReadConnection(entities, connection, slot))
            };
        }

        private static OutsideEntry ReadConnection(EntityManager entities, Entity connection, int slot)
        {
            var position = entities.GetComponentData<Transform>(connection).m_Position;
            var row = new OutsideEntry {
                Slot = slot, Connection = new() { Index = connection.Index, Version = connection.Version },
                LineStop = entities.HasComponent<TransportStop>(connection),
                Position = math.all(math.isfinite(position)) && math.all(math.abs(position) <= 2000000)
                    ? new List<double> { position.x, position.y, position.z } : null
            };
            if (entities.TryGetComponent<Owner>(connection, out var owner) && NativeEntityRead.Published(entities, owner.m_Owner) &&
                entities.HasComponent<Node>(owner.m_Owner) && entities.HasBuffer<ConnectedEdge>(owner.m_Owner))
                row.NetworkNode = new() { Index = owner.m_Owner.Index, Version = owner.m_Owner.Version };
            if (entities.TryGetComponent<PrefabRef>(connection, out var prefab) && NativeEntityRead.Published(entities, prefab.m_Prefab) &&
                entities.TryGetComponent<OutsideConnectionData>(prefab.m_Prefab, out var data))
                row.Modes = ReadModes(data.m_Type);
            return row;
        }

        private static List<string>? ReadModes(OutsideConnectionTransferType modes)
        {
            if ((modes & ~OutsideConnectionTransferType.All) != 0) return null;
            var registered = new List<string>(4);
            if ((modes & OutsideConnectionTransferType.Road) != 0) registered.Add("road");
            if ((modes & OutsideConnectionTransferType.Train) != 0) registered.Add("rail");
            if ((modes & OutsideConnectionTransferType.Air) != 0) registered.Add("air");
            if ((modes & OutsideConnectionTransferType.Ship) != 0) registered.Add("ship");
            return registered;
        }

        internal static TransportOutsideResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
