using System;
using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Simulation
{
    public sealed class LandCapture
    {
        public LandCapture(WorldContextSnapshot scope, LandStateV2 result)
        { Scope = scope; Result = result; }

        internal WorldContextSnapshot Scope { get; }
        internal LandStateV2 Result { get; }
    }

    public sealed class LandReadBroker : ScopedReadBroker<LandQuery, LandCapture>
    {
        public LandReadBroker(WorldContextTracker context) : base(context, null) { }

        public ReadLease Capture(LandQuery query) => Request(query);

        public static bool MatchesScope(LandQuery query, WorldContextSnapshot scope) =>
            RequestedScope(query) == (scope.InstanceId, scope.Generation.ToString(CultureInfo.InvariantCulture));

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeLandStateV2(
            new LandStateV2Unavailable { Kind = "unavailable", Reason = reason });

        private static (string InstanceId, string Generation) RequestedScope(LandQuery query) => query switch
        {
            LandQueryTiles page => (page.Scope.InstanceId, page.Scope.Generation),
            LandQueryQuote quote => (quote.Scope.InstanceId, quote.Scope.Generation),
            _ => throw new ArgumentException("Unsupported land observation.", nameof(query))
        };

        private protected override bool SameQuery(LandQuery current, LandQuery requested) =>
            RequestedScope(current) == RequestedScope(requested) && (current, requested) switch
            {
                (LandQueryTiles a, LandQueryTiles b) => a.AfterEntityIndex == b.AfterEntityIndex && a.Limit == b.Limit,
                (LandQueryQuote _, LandQueryQuote _) => true,
                _ => false
            };

        private protected override bool MatchesCapture(LandQuery query, LandCapture capture) =>
            MatchesScope(query, capture.Scope) && (query, capture.Result) switch
            {
                (_, LandStateV2Unavailable _) => true,
                (LandQueryTiles page, LandStateV2Tiles result) => result.Entries.Count <= page.Limit,
                (LandQueryQuote _, LandStateV2Quote _) => true,
                _ => false
            };

        private protected override WorldContextSnapshot ScopeOf(LandCapture capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] is "tiles" or "quote";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);
        private protected override JToken Encode(LandCapture capture, CaptureWork work) => ContractCodec.EncodeLandStateV2(capture.Result);
    }
}
