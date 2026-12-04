using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Buildings
{
    public sealed class PlacementAssetReadBroker : ScopedReadBroker<PlacementAssetsQuery, PlacementAssetReadBroker.Sample>
    {
        public PlacementAssetReadBroker(WorldContextTracker context) : base(context, null) { }

        public ReadLease Capture(PlacementAssetsQuery query) => Request(query);

        public static bool ValidQuery(PlacementAssetsQuery query) =>
            (query.Group is not { Index: 0, Version: 0 }) &&
            long.TryParse(query.Scope.Generation, NumberStyles.None, CultureInfo.InvariantCulture, out long generation) &&
            generation > 0 && query.Scope.Generation == generation.ToString(CultureInfo.InvariantCulture);

        public static bool MatchesScope(PlacementAssetsQuery query, WorldContextSnapshot scope) =>
            query.Scope.InstanceId == scope.InstanceId && query.Scope.Generation == scope.Generation.ToString(CultureInfo.InvariantCulture);

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodePlacementAssetsPageV2(
            new PlacementAssetsPageV2Unavailable { Kind = "unavailable", Reason = reason });

        private protected override bool SameQuery(PlacementAssetsQuery a, PlacementAssetsQuery b) =>
            a.Scope.InstanceId == b.Scope.InstanceId && a.Scope.Generation == b.Scope.Generation &&
            a.Group?.Index == b.Group?.Index && a.Group?.Version == b.Group?.Version &&
            a.Page?.Offset == b.Page?.Offset && a.Page?.Membership == b.Page?.Membership;

        private protected override bool MatchesCapture(PlacementAssetsQuery query, Sample capture) =>
            MatchesScope(query, capture.Scope) && (capture.Page is not PlacementAssetsPageV2Page page ||
                page.Scope.InstanceId == query.Scope.InstanceId && page.Scope.Generation == query.Scope.Generation &&
                page.Group?.Index == query.Group?.Index && page.Group?.Version == query.Group?.Version &&
                page.Offset == (query.Page?.Offset ?? 0));

        private protected override WorldContextSnapshot ScopeOf(Sample capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "page";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);
        private protected override JToken Encode(Sample capture, CaptureWork work) => ContractCodec.EncodePlacementAssetsPageV2(capture.Page);

        public sealed class Sample
        {
            public Sample(WorldContextSnapshot scope, PlacementAssetsPageV2 page) { Scope = scope; Page = page; }
            internal WorldContextSnapshot Scope { get; }
            internal PlacementAssetsPageV2 Page { get; }
        }
    }
}
