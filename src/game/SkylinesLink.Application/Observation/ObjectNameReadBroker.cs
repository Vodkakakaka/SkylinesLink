using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Observation
{
    public sealed class ObjectNameReadBroker : ScopedReadBroker<ObjectNameQuery, ObjectNameReadBroker.Sample>
    {
        public ObjectNameReadBroker(WorldContextTracker context) : base(context, null) { }

        public ReadLease Capture(ObjectNameQuery query) => Request(query);

        public static bool ValidReference(ObjectNameQuery query) =>
            (query.Object.Index != 0 || query.Object.Version != 0) &&
            long.TryParse(query.Scope.Generation, NumberStyles.None, CultureInfo.InvariantCulture, out long generation) &&
            generation > 0 && query.Scope.Generation == generation.ToString(CultureInfo.InvariantCulture);

        public static bool MatchesScope(ObjectNameQuery query, WorldContextSnapshot scope) =>
            query.Scope.InstanceId == scope.InstanceId && query.Scope.Generation == scope.Generation.ToString(CultureInfo.InvariantCulture);

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeObjectNameResultV2(
            new ObjectNameResultV2Unavailable { Kind = "unavailable", Reason = reason });

        private protected override bool SameQuery(ObjectNameQuery a, ObjectNameQuery b) =>
            a.Scope.InstanceId == b.Scope.InstanceId && a.Scope.Generation == b.Scope.Generation &&
            a.Object.Index == b.Object.Index && a.Object.Version == b.Object.Version;

        private protected override bool MatchesCapture(ObjectNameQuery query, Sample capture) =>
            MatchesScope(query, capture.Scope) && (capture.Result is not ObjectNameResultV2Resolved resolved ||
                resolved.Scope.InstanceId == query.Scope.InstanceId && resolved.Scope.Generation == query.Scope.Generation &&
                resolved.Requested.Index == query.Object.Index && resolved.Requested.Version == query.Object.Version);

        private protected override WorldContextSnapshot ScopeOf(Sample capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "resolved";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);
        private protected override JToken Encode(Sample capture, CaptureWork work) => ContractCodec.EncodeObjectNameResultV2(capture.Result);

        public sealed class Sample
        {
            public Sample(WorldContextSnapshot scope, ObjectNameResultV2 result) { Scope = scope; Result = result; }
            internal WorldContextSnapshot Scope { get; }
            internal ObjectNameResultV2 Result { get; }
        }
    }
}
