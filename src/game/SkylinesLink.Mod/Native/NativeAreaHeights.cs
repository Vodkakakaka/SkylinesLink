using System;
using System.Reflection;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Areas;
using Game.Prefabs;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using AreaNode = Game.Areas.Node;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeAreaHeights
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
            BindingFlags.Static | BindingFlags.DeclaredOnly;
        private static readonly Lazy<(MethodInfo Read, MethodBase Sample, FieldInfo Terrain, FieldInfo Water, FieldInfo PendingTerrain)?> binding = new(Bind);
        private readonly World world;
        private readonly TerrainHeightData terrain;
        private readonly object job;
        private WaterSurfaceData<SurfaceWater> surface;
        private bool waterBound;
        private long remainingGridWork = 262144;
        private int measured;
        private float min = float.PositiveInfinity, max = float.NegativeInfinity;

        internal readonly struct Observation
        {
            internal readonly int Measured;
            internal readonly float Min, Max;
            internal Observation(int measured, float min, float max) { Measured = measured; Min = min; Max = max; }
        }

        private NativeAreaHeights(World world, TerrainHeightData terrain, object job)
        { this.world = world; this.terrain = terrain; this.job = job; }

        internal Observation Observed => new(measured, min, max);
        internal TerrainHeightData Terrain => terrain;

        internal WaterSurfaceData<SurfaceWater> ReadWater()
        {
            if (surface.isCreated) return surface;
            var water = world.GetExistingSystemManaged<WaterSystem>() ?? throw Reject("AREA_HEIGHT_WATER_UNAVAILABLE");
            var data = water.GetSurfaceData(out var writer);
            if (!writer.IsCompleted || !data.isCreated || !data.hasDepths ||
                !NativePlacementSurface.UsableGrid(data.resolution, data.scale, data.offset, data.depths.Length))
                throw Reject("AREA_HEIGHT_WATER_UNAVAILABLE");
            writer.Complete();
            surface = data;
            return surface;
        }

        internal static NativeAreaHeights? TryOpen(World world)
        {
            if (!NativeConstructionBuild.AttachedAreaHeights) return null;
            if (binding.Value is not { } abi || !DefinitionProducerPatchProbe.ObserveMethods(
                new MethodBase[] { abi.Read, abi.Sample }, true, "ATTACHED_AREA_HEIGHTS", allowMissingHarmony: true).Qualified)
                throw Reject("AREA_HEIGHT_PATCH_OR_SDK_UNSUPPORTED");
            var terrainSystem = world.GetExistingSystemManaged<TerrainSystem>();
            if (terrainSystem == null || abi.PendingTerrain.GetValue(terrainSystem) is not false)
                throw Reject("AREA_HEIGHT_TERRAIN_UNAVAILABLE");
            var terrain = terrainSystem.GetHeightData(false);
            if (!NativePlacementSurface.TerrainReady(terrain)) throw Reject("AREA_HEIGHT_TERRAIN_UNAVAILABLE");
            var job = Activator.CreateInstance(abi.Read.DeclaringType!)!;
            abi.Terrain.SetValue(job, terrain);
            return new NativeAreaHeights(world, terrain, job);
        }

        internal void Read(AttachedAreaOutput.GeneratedArea root, DynamicBuffer<AreaNode> nodes, DynamicBuffer<Triangle> triangles)
        {
            if (triangles.Length == 0) return;
            bool hasGeometry = false, isSpace = false;
            var geometryType = TypeManager.GetTypeIndex<Geometry>();
            var spaceType = TypeManager.GetTypeIndex<Space>();
            using (var components = root.Archetype.GetComponentTypes(Allocator.Temp))
                foreach (var component in components)
                {
                    hasGeometry |= component.TypeIndex == geometryType;
                    isSpace |= component.TypeIndex == spaceType;
                }
            if (!hasGeometry) return;

            var entities = world.EntityManager;
            if (!NativePlacementAssets.IsRegisteredEntity(entities, root.Prefab) ||
                !entities.TryGetComponent<AreaGeometryData>(root.Prefab, out var geometry))
                throw Reject("AREA_HEIGHT_PREFAB_UNAVAILABLE");
            var abi = binding.Value!.Value;
            bool onWater = !isSpace && (geometry.m_Flags & GeometryFlags.OnWaterSurface) != 0;
            if (onWater && !waterBound)
            {
                abi.Water.SetValue(job, ReadWater());
                waterBound = true;
            }

            for (int i = 0; i < triangles.Length; i++)
            {
                var indices = triangles[i].m_Indices;
                if (math.any(indices < 0) || math.any(indices >= nodes.Length)) throw Reject("AREA_HEIGHT_TRIANGLE_INVALID");
                if (isSpace) continue;
                var bounds = MathUtils.Bounds(AreaUtils.GetTriangle3(nodes, triangles[i]));
                var low = (bounds.min.xz + terrain.offset.xz) * terrain.scale.xz;
                var high = (bounds.max.xz + terrain.offset.xz) * terrain.scale.xz;
                remainingGridWork -= SampleBound(low, high, terrain.resolution.xz);
                if (remainingGridWork < 0) throw Reject("AREA_HEIGHT_WORK_LIMIT");
            }

            entities.TryGetComponent<TerrainAreaData>(root.Prefab, out var terrainArea);
            float heightOffset = terrainArea.m_HeightOffset;
            if (!math.isfinite(heightOffset)) throw Reject("AREA_HEIGHT_PREFAB_UNAVAILABLE");
            int step = geometry.m_Type is AreaType.District or AreaType.OverlayDistrict ? 4 : 1;
            // Every admitted root belongs to this new building. Use its triangle height
            // in the native terrain envelope, as the game does for a building owner.
            abi.Read.Invoke(job, new object[] { nodes, triangles, !isSpace, onWater, true, heightOffset, step });
            for (int i = 0; i < triangles.Length; i++)
            {
                var triangle = triangles[i];
                var bounds = MathUtils.Bounds(AreaUtils.GetTriangle3(nodes, triangle));
                float low = bounds.min.y + triangle.m_HeightRange.min;
                float high = bounds.max.y + triangle.m_HeightRange.max;
                if (!math.isfinite(low) || !math.isfinite(high) || triangle.m_HeightRange.min > triangle.m_HeightRange.max)
                    throw Reject("AREA_HEIGHT_OUTPUT_INVALID");
                min = math.min(min, low);
                max = math.max(max, high);
                measured++;
            }
        }

        internal static long SampleBound(float2 low, float2 high, int2 resolution)
        {
            if (!math.all(math.isfinite(low)) || !math.all(math.isfinite(high)) || math.any(low > high))
                throw Reject("AREA_HEIGHT_TRIANGLE_INVALID");
            var size = math.max(0f, math.min(math.ceil(high), (float2)(resolution - 1)) - math.max(0f, math.floor(low)) + 1f);
            // The native scan still walks each intersecting row when its X range misses the grid.
            return ((long)size.x + 1) * (long)size.y;
        }

        private static (MethodInfo, MethodBase, FieldInfo, FieldInfo, FieldInfo)? Bind()
        {
            var type = typeof(GeometrySystem).GetNestedType("TriangulateAreasJob", BindingFlags.NonPublic);
            if (type == null || !type.IsValueType) return null;
            var read = type.GetMethod("UpdateHeightRange", Declared, null, new[] { typeof(DynamicBuffer<AreaNode>),
                typeof(DynamicBuffer<Triangle>), typeof(bool), typeof(bool), typeof(bool), typeof(float), typeof(int) }, null);
            var sample = type.GetMethod("GetHeightRange", Declared, null, new[] {
                typeof(TerrainHeightData).MakeByRefType(), typeof(Triangle3), typeof(int) }, null);
            var terrain = type.GetField("m_TerrainHeightData", Declared);
            var water = type.GetField("m_WaterSurfaceData", Declared);
            var pending = typeof(TerrainSystem).GetField("m_HeightMapChanged", Declared);
            return read is { IsStatic: false } && read.ReturnType == typeof(void) && sample is { IsStatic: true } &&
                sample.ReturnType == typeof(Bounds1) && terrain is { IsInitOnly: false, IsStatic: false } &&
                terrain.FieldType == typeof(TerrainHeightData) && water is { IsInitOnly: false, IsStatic: false } &&
                water.FieldType == typeof(WaterSurfaceData<SurfaceWater>) && pending is { IsStatic: false } &&
                pending.FieldType == typeof(bool) ? (read, sample, terrain, water, pending) : null;
        }

        private static ScopedAreaGenerator.Rejection Reject(string code) => new(code);
    }
}
