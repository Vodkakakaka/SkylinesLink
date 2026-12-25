using Colossal.Mathematics;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using PlacementFlags = Game.Objects.PlacementFlags;

namespace SkylinesLink.Mod.Native
{
    internal static class NativePlacementSurface
    {
        internal static bool SupportsGround(EntityManager entities, Entity prefab, PlaceableObjectData placement) =>
            (placement.m_Flags & PlacementFlags.OnGround) != 0 && AllowsTerrain(entities, prefab, placement);

        // ObjectToolSystem accepts terrain for free-standing props and decals even without OnGround.
        internal static bool SupportsObjectGround(EntityManager entities, Entity prefab, PlaceableObjectData placement) =>
            (placement.m_Flags & (PlacementFlags.RoadSide | PlacementFlags.Floating | PlacementFlags.RequirePedestrian)) == 0 &&
            AllowsTerrain(entities, prefab, placement);

        private static bool AllowsTerrain(EntityManager entities, Entity prefab, PlaceableObjectData placement)
        {
            const PlacementFlags unsupported = PlacementFlags.RoadEdge | PlacementFlags.RoadNode | PlacementFlags.OwnerSide |
                PlacementFlags.Wall | PlacementFlags.Hanging | PlacementFlags.Hovering | PlacementFlags.Shoreline |
                PlacementFlags.Underwater | PlacementFlags.Waterway | PlacementFlags.NetObject | PlacementFlags.Attached;
            return (placement.m_Flags & unsupported) == 0 &&
                !entities.HasComponent<OutsideConnectionData>(prefab) && !entities.HasComponent<StackData>(prefab) &&
                math.isfinite(placement.m_PlacementOffset.y);
        }

        internal static ControlPoint GroundControlPoint(float3 ground, float3 normal, float height, quaternion rotation) => new ControlPoint {
            m_OriginalEntity = Entity.Null, m_Position = new float3(ground.x, height, ground.z), m_HitPosition = ground,
            m_HitDirection = normal, m_Rotation = rotation, m_ElementIndex = new int2(-1)
        };

        internal static bool UsableGrid(int3 resolution, float3 scale, float3 offset, int length) =>
            resolution.x > 2 && resolution.z > 2 && (long)resolution.x * resolution.z == length &&
            math.all(math.isfinite(scale)) && math.all(scale > 0f) && math.all(math.isfinite(offset));

        internal static bool TerrainReady(TerrainHeightData data) =>
            data.heights.IsCreated && (!data.hasBackdrop || data.downscaledHeights.IsCreated) &&
            data.resolution.y > 1 && UsableGrid(data.resolution, data.scale, data.offset, data.heights.Length);

        internal static bool ValidBounds(Bounds3 bounds) => math.all(math.isfinite(bounds.min)) && math.all(math.isfinite(bounds.max)) &&
            math.all(bounds.min >= -2000000f) && math.all(bounds.max <= 2000000f) &&
            math.all(bounds.min.xz < bounds.max.xz) && bounds.min.y <= bounds.max.y;

        internal static bool InGrid(float2 point, int3 resolution) =>
            math.all(math.isfinite(point)) && math.all(point >= 0f) && math.all(point < new float2(resolution.x - 1, resolution.z - 1));

        internal static bool TrySampleDepth(ref WaterSurfaceData<SurfaceWater> water, float3 position, out float depth)
        {
            depth = 0f;
            float2 point = WaterUtils.ToSurfaceSpace(ref water, position).xz;
            if (!InGrid(point, water.resolution)) return false;

            // SampleDepth clamps to zero, so validate the four source cells first.
            int2 cell = (int2)math.floor(point);
            int width = water.resolution.x;
            int row = cell.y * width + cell.x;
            var depths = new float4(water.depths[row].m_Depth, water.depths[row + 1].m_Depth,
                water.depths[row + width].m_Depth, water.depths[row + width + 1].m_Depth);
            if (!math.all(math.isfinite(depths)) || !math.all(depths >= 0f)) return false;
            depth = WaterUtils.SampleDepth(ref water, position);
            return math.isfinite(depth) && depth >= 0f;
        }
    }
}
