using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Simulation
{
    public sealed class DevelopmentNodeCapture
    {
        public DevelopmentNodeCapture(WorldContextSnapshot scope, long? after, int? points,
            List<DevelopmentNodePagePageEntriesItem> entries, long? next)
        { Scope = scope; After = after; Points = points; Entries = entries; Next = next; }

        internal WorldContextSnapshot Scope { get; }
        internal long? After { get; }
        internal int? Points { get; }
        internal List<DevelopmentNodePagePageEntriesItem> Entries { get; }
        internal long? Next { get; }
    }

    public sealed class DevelopmentNodeReadBroker : ScopedReadBroker<DevelopmentNodeQuery, DevelopmentNodeCapture>
    {
        public DevelopmentNodeReadBroker(WorldContextTracker context) : base(context, null) { }

        public ReadLease Capture(DevelopmentNodeQuery query) => Request(query);

        public static bool MatchesScope(DevelopmentNodeQuery query, WorldContextSnapshot scope) =>
            query.Scope.InstanceId == scope.InstanceId && query.Scope.Generation == scope.Generation.ToString(CultureInfo.InvariantCulture);

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeDevelopmentNodePage(
            new DevelopmentNodePageUnavailable { Kind = "unavailable", Reason = reason });

        private protected override bool SameQuery(DevelopmentNodeQuery current, DevelopmentNodeQuery requested) =>
            current.Scope.InstanceId == requested.Scope.InstanceId && current.Scope.Generation == requested.Scope.Generation &&
            current.AfterEntityIndex == requested.AfterEntityIndex && current.Limit == requested.Limit;

        private protected override bool MatchesCapture(DevelopmentNodeQuery query, DevelopmentNodeCapture capture) =>
            MatchesScope(query, capture.Scope) && query.AfterEntityIndex == capture.After && capture.Entries.Count <= query.Limit;

        private protected override WorldContextSnapshot ScopeOf(DevelopmentNodeCapture capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "page";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);
        private protected override JToken Encode(DevelopmentNodeCapture capture, CaptureWork work) => ContractCodec.EncodeDevelopmentNodePage(new DevelopmentNodePagePage {
            Kind = "page", Scope = new DevelopmentNodePagePageScope { InstanceId = capture.Scope.InstanceId,
                Generation = capture.Scope.Generation.ToString(CultureInfo.InvariantCulture) },
            AvailablePoints = capture.Points, Entries = capture.Entries, NextAfterEntityIndex = capture.Next
        });
    }
}
