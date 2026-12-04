using System.Collections.Generic;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using Placement = Game.Net.PlacementFlags;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeNetworkAsset
    {
        private static readonly (Layer Layer, string Name)[] LayerNames = {
            (Layer.Road, "road"), (Layer.PowerlineLow, "lowVoltagePower"), (Layer.PowerlineHigh, "highVoltagePower"),
            (Layer.WaterPipe, "waterPipe"), (Layer.SewagePipe, "sewagePipe"), (Layer.StormwaterPipe, "stormwaterPipe"),
            (Layer.TrainTrack, "train"), (Layer.Pathway, "pathway"), (Layer.Waterway, "waterway"),
            (Layer.Taxiway, "taxiway"), (Layer.TramTrack, "tram"), (Layer.SubwayTrack, "subway"),
            (Layer.Fence, "fence"), (Layer.MarkerPathway, "markerPathway"), (Layer.MarkerTaxiway, "markerTaxiway"),
            (Layer.PublicTransportRoad, "publicTransportRoad"), (Layer.LaneEditor, "laneEditor"),
            (Layer.ResourceLine, "resourceLine"), (Layer.NetFence, "networkFence")
        };

        internal static NetworkAssetResult Read(World world, Entity asset, EntityReadQuery query)
        {
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs)
                return Unavailable("SOURCE_UNAVAILABLE");
            var entities = world.EntityManager;
            if (!NativePlacementAssets.TryGetRegistered(entities, prefabs, asset, out var candidate))
                return Unavailable("ENTITY_UNAVAILABLE");
            if (NativePlacementAssets.ReadNativeId(prefabs, candidate!) is not { } nativeId || nativeId != query.NativeAssetId)
                return Unavailable("ASSET_ID_CHANGED");
            if (candidate is not NetPrefab prefab || !entities.TryGetComponent<NetData>(asset, out var data))
                return Unavailable("NOT_NETWORK_ASSET");

            bool locked = entities.HasEnabledComponent<Locked>(asset);
            bool hasGeometry = entities.TryGetComponent<NetGeometryData>(asset, out var geometry);
            bool hasPlacement = entities.TryGetComponent<PlaceableNetData>(asset, out var placement);
            string groundStraight = "unsupportedGameBuild";
            if (NativeConstructionBuild.RoadDefinitions)
                groundStraight = !locked && hasGeometry && hasPlacement &&
                    RoadDefinitionReader.SupportsGroundRoad(prefab, data, geometry, placement) &&
                    (!entities.TryGetBuffer<SubObject>(asset, true, out var children) || RoadDefinitionReader.SupportsCourseObjects(children))
                    ? "availableForAsset" : "unsupportedAsset";
            return new NetworkAssetResultAsset {
                Kind = "asset", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Asset = new() { Index = asset.Index, Version = asset.Version, NativeId = nativeId },
                NetworkKind = prefab switch {
                    RoadPrefab { m_RoadType: RoadType.Normal } => "road",
                    RoadPrefab { m_RoadType: RoadType.PublicTransport } => "publicTransportRoad",
                    TrackPrefab _ => "track", PathwayPrefab _ => "pathway", WaterwayPrefab _ => "waterway",
                    _ => "other"
                },
                Locked = locked, RequiresContent = NativePlacementAssets.HasContentPrerequisite(prefab),
                TrackModes = entities.TryGetComponent<TrackData>(asset, out var track) ? ReadTrackModes(track.m_TrackType) : null,
                Layers = new() {
                    Required = ReadLayers(data.m_RequiredLayers), Connect = ReadLayers(data.m_ConnectLayers),
                    LocalConnect = ReadLayers(data.m_LocalConnectLayers)
                },
                Geometry = hasGeometry ? ReadGeometry(geometry) : null,
                Placement = hasPlacement ? ReadPlacement(placement) : null,
                GroundStraightDefinition = groundStraight
            };
        }

        internal static NetworkAssetResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };

        private static NetworkAssetResultAssetGeometry ReadGeometry(NetGeometryData geometry) => new() {
            DefaultWidthMetres = Nonnegative(geometry.m_DefaultWidth),
            ElevatedWidthMetres = Nonnegative(geometry.m_ElevatedWidth),
            MaxSlopeRatio = Nonnegative(geometry.m_MaxSlopeSteepness),
            EdgeLengthMetres = ValidRange(geometry.m_EdgeLengthRange, 0)
                ? new() { Min = geometry.m_EdgeLengthRange.min, Max = geometry.m_EdgeLengthRange.max } : null
        };

        private static NetworkAssetResultAssetPlacement ReadPlacement(PlaceableNetData placement)
        {
            var flags = placement.m_PlacementFlags;
            return new() {
                OnGround = (flags & Placement.OnGround) != 0, Floating = (flags & Placement.Floating) != 0,
                Upgrade = (flags & Placement.IsUpgrade) != 0, UpgradeOnly = (flags & Placement.UpgradeOnly) != 0,
                AllowParallel = (flags & Placement.AllowParallel) != 0,
                RelativeElevationMetres = ValidRange(placement.m_ElevationRange, -2000000)
                    ? new() { Min = placement.m_ElevationRange.min, Max = placement.m_ElevationRange.max } : null
            };
        }

        internal static List<string>? ReadLayers(Layer flags)
        {
            if (flags == Layer.All) return new List<string>(1) { "all" };
            var result = new List<string>();
            foreach (var (mask, name) in LayerNames)
            {
                if ((flags & mask) == 0) continue;
                result.Add(name);
                flags &= ~mask;
            }
            return flags == Layer.None ? result : null;
        }

        internal static List<string>? ReadTrackModes(TrackTypes flags)
        {
            if ((flags & ~(TrackTypes.Train | TrackTypes.Tram | TrackTypes.Subway)) != 0) return null;
            var result = new List<string>(3);
            if ((flags & TrackTypes.Train) != 0) result.Add("train");
            if ((flags & TrackTypes.Tram) != 0) result.Add("tram");
            if ((flags & TrackTypes.Subway) != 0) result.Add("subway");
            return result;
        }

        private static double? Nonnegative(float value) => math.isfinite(value) && value is >= 0 and <= 2000000 ? value : (double?)null;
        private static bool ValidRange(Bounds1 range, float lower) => math.isfinite(range.min) && math.isfinite(range.max) &&
            range.min >= lower && range.max <= 2000000 && range.min <= range.max;
    }
}
