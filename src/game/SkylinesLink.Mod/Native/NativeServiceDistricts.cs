using System.Collections.Generic;
using Game.Areas;
using Game.Buildings;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Entry = SkylinesLink.Contracts.BuildingServiceDistrictsResultServiceDistrictsEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeServiceDistricts
    {
        internal static BuildingServiceDistrictsResult Capture(EntityManager entities, Entity building, EntityReadQuery query, uint frame)
        {
            if (!entities.HasComponent<Building>(building)) return Unavailable("NOT_BUILDING");
            bool overlay = query.DistrictType == "overlay";
            using var readers = overlay
                ? entities.CreateEntityQuery(ComponentType.ReadOnly<ServiceOverlayDistrict>(), ComponentType.ReadOnly<OverlayDistrict>())
                : entities.CreateEntityQuery(ComponentType.ReadOnly<ServiceDistrict>(), ComponentType.ReadOnly<District>());
            var dependency = readers.GetDependency();
            if (!dependency.IsCompleted) return Unavailable("SOURCE_BUSY");
            dependency.Complete();

            int offset = query.PageOffset;
            var page = overlay
                ? NativeEntityRead.ReadWindow<ServiceOverlayDistrict, Entry>(entities, building, offset, ReadOverlay)
                : NativeEntityRead.ReadWindow<ServiceDistrict, Entry>(entities, building, offset, ReadDistrict);
            if (offset > (page?.Total ?? 0)) return Unavailable("DISTRICT_WINDOW_CHANGED");

            return new BuildingServiceDistrictsResultServiceDistricts {
                Kind = "serviceDistricts", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Building = new() { Index = building.Index, Version = building.Version }, DistrictType = query.DistrictType!,
                SimulationFrame = frame, Offset = offset, TotalSlots = page?.Total, NextOffset = page?.Next,
                Entries = page?.Entries ?? new List<Entry>()
            };
        }

        private static Entry ReadDistrict(EntityManager entities, Entity building, ServiceDistrict row, int slot) =>
            ReadEntry<District>(entities, row.m_District, slot);

        private static Entry ReadOverlay(EntityManager entities, Entity building, ServiceOverlayDistrict row, int slot) =>
            ReadEntry<OverlayDistrict>(entities, row.m_District, slot);

        private static Entry ReadEntry<TDistrict>(EntityManager entities, Entity district, int slot) where TDistrict : unmanaged, IComponentData =>
            new() { Slot = slot, District = NativeEntityRead.Published(entities, district) && entities.HasComponent<TDistrict>(district)
                ? new() { Index = district.Index, Version = district.Version } : null };

        internal static BuildingServiceDistrictsResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
