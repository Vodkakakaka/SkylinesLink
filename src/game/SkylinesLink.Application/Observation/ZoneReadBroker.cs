using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Observation
{
    public sealed class ZoneReadBroker : ScopedReadBroker<ZoneReadBroker.Query, ZoneReadBroker.Sample>
    {
        public const int TypePageSize = 16;
        public const int AssetPageSize = 16;
        public const int MaximumLots = 64;
        internal const int MaximumSpan = 256;
        public ZoneReadBroker(WorldContextTracker context) : base(context, null) { }

        public ReadLease Capture(ZoneCellsQuery query) => Request(new Query(query));
        public ReadLease Capture(ZoneLotsQuery query) => Request(new Query(query));
        public ReadLease Capture(ZoneLotAssetsQuery query) => Request(new Query(query));
        public ReadLease Capture(ZoneLotBuildingsQuery query) => Request(new Query(query));
        public ReadLease Capture(CityDemandQuery query) => Request(new Query(query));
        public ReadLease Capture(ZoneTypesQuery query) => Request(new Query(query));
        public ReadLease Capture(ZonePaintSelection selection) => Request(new Query(selection));

        public static bool ValidQuery(ZoneCellsQuery query) =>
            ValidSpan(query.Bounds.MinX, query.Bounds.MaxX) && ValidSpan(query.Bounds.MinZ, query.Bounds.MaxZ) &&
            ValidGeneration(query.Scope.Generation);

        public static bool ValidQuery(ZoneTypesQuery query) => ValidGeneration(query.Scope.Generation);
        public static bool ValidQuery(ZoneLotAssetsQuery query) => ValidGeneration(query.Scope.Generation) &&
            (query.Page == null || query.Page.Offset % AssetPageSize == 0 && ValidVersion(query.Page.Version));

        private static bool ValidVersion(string value)
        {
            if (value.Length != 64) return false;
            foreach (char c in value) if (c is not (>= '0' and <= '9') && c is not (>= 'a' and <= 'f')) return false;
            return true;
        }
        public static bool ValidQuery(ZoneLotsQuery query)
        {
            if (!ValidGeneration(query.Scope.Generation)) return false;
            for (int i = 0; i < query.Blocks.Count; i++)
                for (int j = 0; j < i; j++)
                    if (query.Blocks[i].Index == query.Blocks[j].Index) return false;
            return true;
        }

        public static bool ValidGeneration(string text) =>
            long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long generation) &&
            generation > 0 && text == generation.ToString(CultureInfo.InvariantCulture);

        private static bool ValidSpan(double minimum, double maximum) => maximum - minimum > 0 && maximum - minimum <= MaximumSpan;

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeZoneCellsResult(
            new ZoneCellsResultUnavailable { Kind = "unavailable", Reason = reason });

        private protected override bool SameQuery(Query a, Query b)
        {
            if (a.InstanceId != b.InstanceId || a.Generation != b.Generation) return false;
            if (a.Cells is { } left && b.Cells is { } right)
                return left.Bounds.MinX == right.Bounds.MinX && left.Bounds.MaxX == right.Bounds.MaxX &&
                    left.Bounds.MinZ == right.Bounds.MinZ && left.Bounds.MaxZ == right.Bounds.MaxZ;
            if (a.Lots is { } leftLots && b.Lots is { } rightLots)
            {
                if (leftLots.Blocks.Count != rightLots.Blocks.Count) return false;
                for (int i = 0; i < leftLots.Blocks.Count; i++)
                    if (leftLots.Blocks[i].Index != rightLots.Blocks[i].Index || leftLots.Blocks[i].Version != rightLots.Blocks[i].Version)
                        return false;
                return true;
            }
            if (a.Paint is { } paint && b.Paint is { } other) return paint.SameSelection(other);
            if (a.Assets is { } assetA && b.Assets is { } assetB)
                return assetA.Block.Index == assetB.Block.Index && assetA.Block.Version == assetB.Block.Version &&
                    assetA.Lot.Column == assetB.Lot.Column && assetA.Lot.Row == assetB.Lot.Row && assetA.Lot.WidthCells == assetB.Lot.WidthCells &&
                    assetA.Lot.DepthCells == assetB.Lot.DepthCells && assetA.Lot.ZoneType == assetB.Lot.ZoneType &&
                    assetA.Page?.Offset == assetB.Page?.Offset && assetA.Page?.Version == assetB.Page?.Version;
            if (a.Site is { } siteA && b.Site is { } siteB)
            {
                if (siteA.Block.Index != siteB.Block.Index || siteA.Block.Version != siteB.Block.Version ||
                    siteA.Lot.Column != siteB.Lot.Column || siteA.Lot.Row != siteB.Lot.Row ||
                    siteA.Lot.WidthCells != siteB.Lot.WidthCells || siteA.Lot.DepthCells != siteB.Lot.DepthCells ||
                    siteA.Lot.ZoneType != siteB.Lot.ZoneType) return false;
                for (int i = 0; i < 4; i++)
                    if (siteA.Corners[i].X != siteB.Corners[i].X || siteA.Corners[i].Z != siteB.Corners[i].Z) return false;
                return true;
            }
            return a.Demand != null && b.Demand != null ||
                a.Types is { } first && b.Types is { } second && first.AfterId == second.AfterId;
        }

        private protected override bool MatchesCapture(Query query, Sample capture) =>
            query.MatchesScope(capture.Scope) && (capture.Result switch
            {
                ZoneCellsResultCells result => query.Cells is { } cells &&
                    result.Scope.InstanceId == query.InstanceId && result.Scope.Generation == query.Generation &&
                    result.Bounds.MinX == cells.Bounds.MinX && result.Bounds.MaxX == cells.Bounds.MaxX &&
                    result.Bounds.MinZ == cells.Bounds.MinZ && result.Bounds.MaxZ == cells.Bounds.MaxZ,
                ZoneLotsResultLots result => query.Lots is { } lots && MatchesLots(lots, result),
                ZoneLotAssetsResultPage result => query.Assets is { } assets && MatchesAssets(assets, result),
                ZoneLotBuildingsResultSite result => query.Site is { } site && MatchesSite(site, result),
                CityDemandResultDemand result => query.Demand != null &&
                    result.Scope.InstanceId == query.InstanceId && result.Scope.Generation == query.Generation,
                ZoneTypesResultTypes result => query.Types is { } types && result.AfterId == types.AfterId &&
                    result.Scope.InstanceId == query.InstanceId && result.Scope.Generation == query.Generation,
                ZonePaintPreflightV2Assessment result => query.Paint is { } paint && ReferenceEquals(paint, capture.Paint) &&
                    result.Scope.InstanceId == query.InstanceId && result.Scope.Generation == query.Generation &&
                    paint.SameTarget(result.Target?.Id, result.Target?.Prefab.Index ?? 0, result.Target?.Prefab.Version ?? 0, result.Overwrite),
                ZoneCellsResultUnavailable => query.Cells != null,
                ZoneLotsResultUnavailable => query.Lots != null,
                ZoneLotAssetsResultUnavailable => query.Assets != null,
                ZoneLotBuildingsResultUnavailable => query.Site != null,
                CityDemandResultUnavailable => query.Demand != null,
                ZoneTypesResultUnavailable => query.Types != null,
                ZonePaintPreflightV2Unavailable => query.Paint != null && ReferenceEquals(query.Paint, capture.Paint),
                _ => false
            });

        private protected override WorldContextSnapshot ScopeOf(Sample capture) => capture.Scope;
        private static bool MatchesLots(ZoneLotsQuery query, ZoneLotsResultLots result)
        {
            if (result.Scope.InstanceId != query.Scope.InstanceId || result.Scope.Generation != query.Scope.Generation ||
                result.Blocks.Count != query.Blocks.Count) return false;
            int count = 0;
            for (int i = 0; i < query.Blocks.Count; i++)
            {
                var block = result.Blocks[i];
                if (block.Block.Index != query.Blocks[i].Index || block.Block.Version != query.Blocks[i].Version) return false;
                if (block.Observation is ZoneLotsResultLotsBlocksItemObservationObserved observed) count += observed.Lots.Count;
            }
            return count <= MaximumLots;
        }

        private static bool MatchesAssets(ZoneLotAssetsQuery query, ZoneLotAssetsResultPage result) =>
            query.Scope.InstanceId == result.Scope.InstanceId && query.Scope.Generation == result.Scope.Generation &&
            query.Block.Index == result.Block.Index && query.Block.Version == result.Block.Version &&
            query.Lot.Column == result.Lot.Column && query.Lot.Row == result.Lot.Row && query.Lot.WidthCells == result.Lot.WidthCells &&
            query.Lot.DepthCells == result.Lot.DepthCells && query.Lot.ZoneType == result.Lot.ZoneType &&
            (query.Page?.Offset ?? 0) == result.Offset && (query.Page == null || query.Page.Version == result.Version);

        private static bool MatchesSite(ZoneLotBuildingsQuery query, ZoneLotBuildingsResultSite result)
        {
            if (query.Scope.InstanceId != result.Scope.InstanceId || query.Scope.Generation != result.Scope.Generation ||
                query.Block.Index != result.Block.Index || query.Block.Version != result.Block.Version ||
                query.Lot.Column != result.Lot.Column || query.Lot.Row != result.Lot.Row ||
                query.Lot.WidthCells != result.Lot.WidthCells || query.Lot.DepthCells != result.Lot.DepthCells ||
                query.Lot.ZoneType != result.Lot.ZoneType || result.Corners.Count != 4) return false;
            for (int i = 0; i < 4; i++)
                if (query.Corners[i].X != result.Corners[i].X || query.Corners[i].Z != result.Corners[i].Z) return false;
            return true;
        }

        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] is "cells" or "lots" or "types" or "assessment" or "page" or "demand" or "site";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);
        private protected override JToken Encode(Sample capture, CaptureWork work) => capture.Result switch
        {
            ZoneCellsResult cells => ContractCodec.EncodeZoneCellsResult(cells),
            ZoneLotsResult lots => ContractCodec.EncodeZoneLotsResult(lots),
            ZoneLotAssetsResult assets => ContractCodec.EncodeZoneLotAssetsResult(assets),
            ZoneLotBuildingsResult site => ContractCodec.EncodeZoneLotBuildingsResult(site),
            CityDemandResult demand => ContractCodec.EncodeCityDemandResult(demand),
            ZoneTypesResult types => ContractCodec.EncodeZoneTypesResult(types),
            _ => ContractCodec.EncodeZonePaintPreflightV2((ZonePaintPreflightV2)capture.Result)
        };

        public readonly struct Query
        {
            private Query(string instanceId, string generation, ZoneCellsQuery? cells = null, ZoneTypesQuery? types = null,
                ZonePaintSelection? paint = null, ZoneLotsQuery? lots = null, ZoneLotAssetsQuery? assets = null,
                CityDemandQuery? demand = null, ZoneLotBuildingsQuery? site = null)
            { InstanceId = instanceId; Generation = generation; Cells = cells; Types = types; Paint = paint; Lots = lots; Assets = assets; Demand = demand; Site = site; }
            internal Query(ZoneCellsQuery cells) : this(cells.Scope.InstanceId, cells.Scope.Generation, cells: cells) { }
            internal Query(ZoneTypesQuery types) : this(types.Scope.InstanceId, types.Scope.Generation, types: types) { }
            internal Query(ZonePaintSelection paint) : this(paint.InstanceId, paint.Generation, paint: paint) { }
            internal Query(ZoneLotsQuery lots) : this(lots.Scope.InstanceId, lots.Scope.Generation, lots: lots) { }
            internal Query(ZoneLotAssetsQuery assets) : this(assets.Scope.InstanceId, assets.Scope.Generation, assets: assets) { }
            internal Query(CityDemandQuery demand) : this(demand.Scope.InstanceId, demand.Scope.Generation, demand: demand) { }
            internal Query(ZoneLotBuildingsQuery site) : this(site.Scope.InstanceId, site.Scope.Generation, site: site) { }
            public ZoneCellsQuery? Cells { get; }
            public ZoneTypesQuery? Types { get; }
            public ZonePaintSelection? Paint { get; }
            public ZoneLotsQuery? Lots { get; }
            public ZoneLotAssetsQuery? Assets { get; }
            public ZoneLotBuildingsQuery? Site { get; }
            public CityDemandQuery? Demand { get; }
            internal string InstanceId { get; }
            internal string Generation { get; }

            public bool MatchesScope(WorldContextSnapshot scope) =>
                InstanceId == scope.InstanceId && Generation == scope.Generation.ToString(CultureInfo.InvariantCulture);
        }

        public sealed class Sample
        {
            public Sample(WorldContextSnapshot scope, ZoneCellsResult result) { Scope = scope; Result = result; }
            public Sample(WorldContextSnapshot scope, ZoneLotsResult result) { Scope = scope; Result = result; }
            public Sample(WorldContextSnapshot scope, ZoneLotAssetsResult result) { Scope = scope; Result = result; }
            public Sample(WorldContextSnapshot scope, ZoneLotBuildingsResult result) { Scope = scope; Result = result; }
            public Sample(WorldContextSnapshot scope, CityDemandResult result) { Scope = scope; Result = result; }
            public Sample(WorldContextSnapshot scope, ZoneTypesResult result) { Scope = scope; Result = result; }
            public Sample(WorldContextSnapshot scope, ZonePaintSelection paint, ZonePaintPreflightV2 result)
            { Scope = scope; Paint = paint; Result = result; }
            internal WorldContextSnapshot Scope { get; }
            internal ZonePaintSelection? Paint { get; }
            internal object Result { get; }
        }
    }
}
