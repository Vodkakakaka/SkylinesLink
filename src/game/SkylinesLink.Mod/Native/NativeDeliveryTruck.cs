using System.Collections.Generic;
using Colossal.Entities;
using Game.Pathfind;
using Game.Vehicles;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeDeliveryTruck
    {
        private const int MaximumLayoutMembers = 16;

        internal interface ICargoReader
        {
            void Read(EntityManager entities, Entity vehicle, DeliveryTruck truck);
        }

        internal static string? ReadCargo<TReader>(EntityManager entities, Entity main, DeliveryTruck truck, ref TReader reader)
            where TReader : struct, ICargoReader
        {
            reader.Read(entities, main, truck);
            if (!entities.TryGetBuffer<LayoutElement>(main, true, out var layout) || layout.Length == 0) return null;
            if (layout.Length > MaximumLayoutMembers) return "LAYOUT_WORK_LIMIT";

            var distinct = new HashSet<Entity>();
            foreach (var row in layout)
            {
                var member = row.m_Vehicle;
                if (!distinct.Add(member)) return "LAYOUT_UNAVAILABLE";
                if (member == main) continue;
                if (!NativeEntityRead.Published(entities, member) ||
                    !entities.TryGetComponent<Controller>(member, out var controller) || controller.m_Controller != main ||
                    !entities.TryGetComponent<DeliveryTruck>(member, out var part)) return "LAYOUT_UNAVAILABLE";
                reader.Read(entities, member, part);
            }
            return distinct.Contains(main) ? null : "LAYOUT_UNAVAILABLE";
        }

        internal static string PathState(PathFlags flags)
        {
            if ((flags & PathFlags.Stuck) != 0) return "stuck";
            if ((flags & PathFlags.Failed) != 0) return "failed";
            if ((flags & (PathFlags.Pending | PathFlags.Scheduled)) != 0) return "pending";
            if ((flags & (PathFlags.Obsolete | PathFlags.CachedObsolete)) != 0) return "obsolete";
            return "noFailureFlag";
        }
    }
}
