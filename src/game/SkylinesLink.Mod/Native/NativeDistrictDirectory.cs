using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Areas;
using Game.Common;
using Game.Tools;
using Game.UI;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Entry = SkylinesLink.Contracts.DistrictListResultDistrictsEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeDistrictDirectory
    {
        internal static DistrictListResult Capture(World world, EntityReadQuery request, uint frame)
        {
            var entities = world.EntityManager;
            var type = request.DistrictType == "overlay" ? ComponentType.ReadOnly<OverlayDistrict>() : ComponentType.ReadOnly<District>();
            using var directory = entities.CreateEntityQuery(type, ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
            var dependency = directory.GetDependency();
            if (!dependency.IsCompleted) return Unavailable("SOURCE_BUSY");
            dependency.Complete();

            int offset = request.PageOffset;
            int total = directory.CalculateEntityCount();
            if (offset > total) return Unavailable("DISTRICT_WINDOW_CHANGED");
            int length = Math.Min(EntityReadBroker.WindowSize, total - offset);
            var entries = new List<Entry>(length);
            if (length > 0)
            {
                var names = world.GetExistingSystemManaged<NameSystem>();
                using var geometry = entities.CreateEntityQuery(ComponentType.ReadOnly<Geometry>());
                var geometryDependency = geometry.GetDependency();
                bool hasGeometry = geometryDependency.IsCompleted;
                if (hasGeometry) geometryDependency.Complete();

                using var chunks = directory.ToArchetypeChunkArray(Allocator.Temp);
                var entityType = entities.GetEntityTypeHandle();
                int skip = offset;
                foreach (var chunk in chunks)
                {
                    if (skip >= chunk.Count)
                    {
                        skip -= chunk.Count;
                        continue;
                    }
                    var districtEntities = chunk.GetNativeArray(entityType);
                    for (int i = skip; i < districtEntities.Length && entries.Count < length; i++)
                        entries.Add(ReadEntry(entities, names, districtEntities[i], offset + entries.Count, hasGeometry));
                    if (entries.Count == length) break;
                    skip = 0;
                }
            }

            int end = offset + length;
            return new DistrictListResultDistricts {
                Kind = "districts", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                DistrictType = request.DistrictType!, SimulationFrame = frame, Offset = offset, TotalSlots = total,
                NextOffset = end < total ? end : (long?)null, Entries = entries
            };
        }

        private static Entry ReadEntry(EntityManager entities, NameSystem? names, Entity district, int slot, bool hasGeometry)
        {
            var label = names == null ? NativeTextFact.Unavailable("MISSING_COMPONENT")
                : NativeTextFact.Read(() => names.GetRenderedLabelName(district), 128);
            var entry = new Entry {
                Slot = slot, District = new() { Index = district.Index, Version = district.Version },
                NativeLabel = new() { Value = label.Value, Reason = label.Reason }
            };
            if (hasGeometry && !entities.HasComponent<Updated>(district) && entities.TryGetComponent<Geometry>(district, out var geometry))
            {
                var center = geometry.m_CenterPosition;
                if (math.all(math.isfinite(center)) && math.all(math.abs(center) <= 2000000))
                    entry.Center = new() { X = center.x, Y = center.y, Z = center.z };
            }
            return entry;
        }

        internal static DistrictListResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
