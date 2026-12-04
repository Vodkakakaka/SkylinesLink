using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Buildings
{
    public sealed class BuildingPlacementReadBroker : ScopedReadBroker<BuildingPlacementQuery, BuildingPlacementReadBroker.Sample>
    {
        public BuildingPlacementReadBroker(WorldContextTracker context) : base(context, null) { }

        public ReadLease Capture(BuildingPlacementQuery query) => Request(query);

        public static bool ValidQuery(BuildingPlacementQuery query) =>
            (query.Asset.Index != 0 || query.Asset.Version != 0) &&
            long.TryParse(query.Scope.Generation, NumberStyles.None, CultureInfo.InvariantCulture, out long generation) &&
            generation > 0 && query.Scope.Generation == generation.ToString(CultureInfo.InvariantCulture);

        public static bool MatchesScope(BuildingPlacementQuery query, WorldContextSnapshot scope) =>
            query.Scope.InstanceId == scope.InstanceId && query.Scope.Generation == scope.Generation.ToString(CultureInfo.InvariantCulture);

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeBuildingPlacementPreflightV2(
            new BuildingPlacementPreflightV2Unavailable { Kind = "unavailable", Reason = reason });

        private protected override bool SameQuery(BuildingPlacementQuery a, BuildingPlacementQuery b) =>
            a.Scope.InstanceId == b.Scope.InstanceId && a.Scope.Generation == b.Scope.Generation &&
            a.Asset.Index == b.Asset.Index && a.Asset.Version == b.Asset.Version && a.Asset.NativeId == b.Asset.NativeId &&
            a.Point.X == b.Point.X && a.Point.Z == b.Point.Z;

        private protected override bool MatchesCapture(BuildingPlacementQuery query, Sample capture) =>
            MatchesScope(query, capture.Scope) && (capture.Result is not BuildingPlacementPreflightV2Observed observed ||
                observed.Scope.InstanceId == query.Scope.InstanceId && observed.Scope.Generation == query.Scope.Generation &&
                observed.Asset.Index == query.Asset.Index && observed.Asset.Version == query.Asset.Version &&
                observed.Asset.NativeId == query.Asset.NativeId && observed.Point.X == query.Point.X && observed.Point.Z == query.Point.Z);

        private protected override WorldContextSnapshot ScopeOf(Sample capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "observed";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);
        private protected override JToken Encode(Sample capture, CaptureWork work) => ContractCodec.EncodeBuildingPlacementPreflightV2(capture.Result);

        public sealed class Sample
        {
            public Sample(WorldContextSnapshot scope, BuildingPlacementPreflightV2 result) { Scope = scope; Result = result; }
            internal WorldContextSnapshot Scope { get; }
            internal BuildingPlacementPreflightV2 Result { get; }
        }
    }
}
