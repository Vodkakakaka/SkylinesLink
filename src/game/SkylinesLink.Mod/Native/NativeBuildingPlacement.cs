using System;
using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Entities;
using Colossal.Mathematics;
using Game;
using Game.Areas;
using Game.Common;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using AreaNode = Game.Areas.Node;
using AreaTriangle = Game.Areas.Triangle;
using AreaSearch = Game.Areas.SearchSystem;
using NativeTile = Game.Common.Native;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeBuildingPlacement
    {
        private static readonly (PlacementFlags Flag, string Name)[] Modes =
        {
            (PlacementFlags.OnGround, "ground"), (PlacementFlags.RoadSide, "roadside"),
            (PlacementFlags.OwnerSide, "ownerSide"), (PlacementFlags.Shoreline, "shoreline"),
            (PlacementFlags.Floating, "floating"), (PlacementFlags.Hovering, "hovering"),
            (PlacementFlags.RoadNode, "roadNode"), (PlacementFlags.Wall, "wall"), (PlacementFlags.Hanging, "hanging"),
            (PlacementFlags.NetObject, "networkObject"), (PlacementFlags.RoadEdge, "roadEdge"),
            (PlacementFlags.Underwater, "underwater"), (PlacementFlags.Waterway, "waterway"),
            (PlacementFlags.SubNetSnap, "subnetSnap"), (PlacementFlags.Attached, "attached")
        };

        internal static BuildingPlacementPreflightV2 Capture(UpdateSystem update, WorldContextSnapshot scope, BuildingPlacementQuery query)
        {
            var world = update.World;
            if (NativeMenuBindings.ReadyManager(scope) == null || world is not { IsCreated: true } ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update) ||
                world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs) return Unavailable("SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            var asset = new Entity { Index = (int)query.Asset.Index, Version = (int)query.Asset.Version };
            if (!NativePlacementAssets.TryGetRegistered(entities, prefabs, asset, out var prefab)) return Unavailable("ASSET_UNAVAILABLE");
            string? nativeId = NativePlacementAssets.ReadNativeId(prefabs, prefab!);
            if (nativeId == null) return Unavailable("ASSET_UNAVAILABLE");
            if (nativeId != query.Asset.NativeId) return Unavailable("ASSET_ID_CHANGED");
            if (NativePlacementAssets.BuildingKind(entities, asset, prefab!) != "building" ||
                !entities.TryGetComponent<ObjectData>(asset, out var objectData) || !objectData.m_Archetype.Valid)
                return Unavailable("ASSET_NOT_STANDALONE");

            var placement = entities.GetComponentData<PlaceableObjectData>(asset);
            var modes = new List<string>();
            foreach (var mode in Modes)
                if ((placement.m_Flags & mode.Flag) != 0) modes.Add(mode.Name);

            var position = new float3((float)query.Point.X, 0f, (float)query.Point.Z);
            return new BuildingPlacementPreflightV2Observed
            {
                Kind = "observed",
                Scope = new BuildingPlacementPreflightV2ObservedScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                Asset = new BuildingPlacementPreflightV2ObservedAsset { Index = asset.Index, Version = asset.Version, NativeId = nativeId },
                Point = new BuildingPlacementPreflightV2ObservedPoint { X = query.Point.X, Z = query.Point.Z },
                Locked = entities.HasEnabledComponent<Locked>(asset),
                Uniqueness = ReadUniqueness(world, asset, placement),
                Content = ReadContentPrerequisite(prefab!),
                Template = ReadTemplate(entities, prefabs, asset),
                PlacementModes = modes,
                RequiresPedestrian = (placement.m_Flags & PlacementFlags.RequirePedestrian) != 0,
                Tile = ReadTile(world, position.xz),
                Terrain = ReadTerrain(world, position),
                WaterDepth = ReadWaterDepth(world, position)
            };
        }

        internal static string ReadUniqueness(World world, Entity entity, PlaceableObjectData placement)
        {
            if ((placement.m_Flags & PlacementFlags.Unique) == 0) return "repeatable";
            if (world.GetExistingSystemManaged<UniqueAssetTrackingSystem>() is not { Enabled: true } unique) return "unknown";
            return unique.IsPlacedUniqueAsset(entity) ? "alreadyPlaced" : "notPlaced";
        }

        private static string ReadContentPrerequisite(PrefabBase prefab)
        {
            try
            {
                // PrefabSystem.IsAvailable can update its cache and notify the UI.
                bool declared = NativePlacementAssets.HasContentPrerequisite(prefab);
                return declared ? "prerequisitePresent" : "noDeclaredPrerequisite";
            }
            catch (Exception) { return "unknown"; }
        }

        private static BuildingPlacementPreflightV2ObservedTemplate ReadTemplate(EntityManager entities, PrefabSystem prefabs, Entity root)
        {
            NativeBuildingDefinitionGraph.Facts graph;
            try { graph = new NativeBuildingDefinitionGraph(entities, prefabs).Read(root); }
            catch (Exception) { return TemplateUnavailable("SOURCE_UNAVAILABLE"); }
            if (graph.Failure is { } failure)
            {
                if (failure.EndsWith("_BUDGET", StringComparison.Ordinal)) return TemplateUnavailable("DEFINITION_LIMIT");
                return TemplateUnavailable(failure switch {
                    "PREFAB_REFERENCE_UNAVAILABLE" or "PREFAB_ROUNDTRIP_FAILED" => "REFERENCE_UNAVAILABLE",
                    "PREFAB_GRAPH_CYCLE" => "CYCLIC_DECLARATIONS",
                    _ => "INVALID_DECLARATION"
                });
            }

            return new BuildingPlacementPreflightV2ObservedTemplateResolved {
                Kind = "resolved", DistinctPrefabs = graph.UniquePrefabs, RootAttachments = graph.RootObjects,
                RootSubnets = graph.RootNets, RootAreas = graph.RootAreas,
                ContentPrerequisitePresent = graph.ContentPrerequisitePresent
            };
        }

        private static BuildingPlacementPreflightV2ObservedTemplateUnavailable TemplateUnavailable(string reason) =>
            new BuildingPlacementPreflightV2ObservedTemplateUnavailable { Kind = "unavailable", Reason = reason };

        internal static BuildingPlacementPreflightV2ObservedTerrain ReadTerrain(World world, float3 position)
        {
            if (world.GetExistingSystemManaged<TerrainSystem>() is not { } source) return new BuildingPlacementPreflightV2ObservedTerrain { State = "unavailable" };
            // Read the current completed CPU heightmap without waiting on GPU readback.
            var data = source.GetHeightData();
            if (!data.isCreated || !NativePlacementSurface.UsableGrid(data.resolution, data.scale, data.offset, data.heights.Length))
                return new BuildingPlacementPreflightV2ObservedTerrain { State = "unavailable" };
            if (!NativePlacementSurface.InGrid(TerrainUtils.ToHeightmapSpace(ref data, position).xz, data.resolution))
                return new BuildingPlacementPreflightV2ObservedTerrain { State = "outsideGrid" };
            float height = TerrainUtils.SampleHeight(ref data, position, out var heightmapNormal);
            // The native derivative is in heightmap coordinates. Transform its
            // normal back into world metres using the heightmap scale.
            float3 normal = math.clamp(math.normalizesafe(heightmapNormal * data.scale), -1f, 1f);
            if (!math.isfinite(height) || math.abs(height) > 1000000 || !math.all(math.isfinite(normal)) ||
                normal.y <= 0f) return new BuildingPlacementPreflightV2ObservedTerrain { State = "unavailable" };
            return new BuildingPlacementPreflightV2ObservedTerrain { State = "sampled", Height = height,
                Normal = new BuildingPlacementPreflightV2ObservedTerrainNormal { X = normal.x, Y = normal.y, Z = normal.z } };
        }

        private static double? ReadWaterDepth(World world, float3 position)
        {
            if (world.GetExistingSystemManaged<WaterSystem>() is not { } source) return null;
            var data = source.GetSurfaceData(out var writers);
            if (!writers.IsCompleted) return null;
            writers.Complete();
            if (!data.isCreated || !data.hasDepths ||
                !NativePlacementSurface.UsableGrid(data.resolution, data.scale, data.offset, data.depths.Length) ||
                !NativePlacementSurface.TrySampleDepth(ref data, position, out float depth) || depth > 1000000) return null;
            return depth;
        }

        internal static BuildingPlacementPreflightV2ObservedTile ReadTile(World world, float2 point)
        {
            var result = new BuildingPlacementPreflightV2ObservedTile { State = "unavailable" };
            if (world.GetExistingSystemManaged<AreaSearch>() is not { Enabled: true } areas) return result;
            var tree = areas.GetSearchTree(readOnly: true, out var writers);
            if (!tree.IsCreated || !writers.IsCompleted) return result;
            writers.Complete();

            var visitor = new MapTileVisitor(world.EntityManager, point);
            try { tree.Iterate(ref visitor); }
            catch (TileSearchIncomplete) { return result; }
            if (visitor.Multiple) result.State = "multipleTiles";
            else if (visitor.Tile == Entity.Null) result.State = "noTile";
            else
            {
                result.State = world.EntityManager.HasComponent<NativeTile>(visitor.Tile) ? "unpurchased" : "owned";
                result.Ref = new BuildingPlacementPreflightV2ObservedTileRef { Index = visitor.Tile.Index, Version = visitor.Tile.Version };
            }
            return result;
        }

        private struct MapTileVisitor : INativeQuadTreeIterator<AreaSearchItem, QuadTreeBoundsXZ>
        {
            private const int NodeBudget = 256, ItemBudget = 256;
            private readonly EntityManager entities;
            private readonly float2 point;
            private int nodes, items;
            internal Entity Tile;
            internal bool Multiple;

            internal MapTileVisitor(EntityManager entities, float2 point)
            { this.entities = entities; this.point = point; nodes = items = 0; Tile = Entity.Null; Multiple = false; }

            public bool Intersect(QuadTreeBoundsXZ bounds)
            {
                if (Multiple) return false;
                if (++nodes > NodeBudget) throw new TileSearchIncomplete();
                return MathUtils.Intersect(bounds.m_Bounds.xz, point);
            }

            public void Iterate(QuadTreeBoundsXZ bounds, AreaSearchItem item)
            {
                if (Multiple) return;
                if (++items > ItemBudget) throw new TileSearchIncomplete();
                var area = item.m_Area;
                if (area == Tile || !MathUtils.Intersect(bounds.m_Bounds.xz, point) ||
                    !entities.Exists(area) || !entities.HasComponent<MapTile>(area) ||
                    entities.HasComponent<Temp>(area) || entities.HasComponent<Deleted>(area) || entities.HasComponent<Disabled>(area)) return;
                if (!entities.TryGetBuffer<AreaTriangle>(area, true, out var triangles) || (uint)item.m_Triangle >= (uint)triangles.Length ||
                    !entities.TryGetBuffer<AreaNode>(area, true, out var vertices)) throw new TileSearchIncomplete();
                var triangle = triangles[item.m_Triangle];
                if (math.any(triangle.m_Indices < 0) || math.any(triangle.m_Indices >= vertices.Length)) throw new TileSearchIncomplete();
                var geometry = AreaUtils.GetTriangle2(vertices, triangle);
                if (!math.all(math.isfinite(geometry.a)) || !math.all(math.isfinite(geometry.b)) || !math.all(math.isfinite(geometry.c)))
                    throw new TileSearchIncomplete();
                if (!MathUtils.Intersect(geometry, point)) return;
                if (Tile == Entity.Null) Tile = area;
                else Multiple = true;
            }
        }

        private sealed class TileSearchIncomplete : Exception { }

        private static BuildingPlacementPreflightV2 Unavailable(string reason) => new BuildingPlacementPreflightV2Unavailable
        { Kind = "unavailable", Reason = reason };
    }
}
