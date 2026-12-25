using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Simulation
{
    public sealed class ReferenceSaveCapture
    {
        public ReferenceSaveCapture(WorldContextSnapshot scope, ReferenceSaveResultReference result) =>
            (Scope, Result) = (scope, result);

        internal WorldContextSnapshot Scope { get; }
        internal ReferenceSaveResultReference Result { get; }
    }

    public sealed class ReferenceSaveReadBroker : ScopedReadBroker<ReferenceSaveQuery, ReferenceSaveCapture>
    {
        public ReferenceSaveReadBroker(WorldContextTracker context) : base(context, null, allowMenu: true) { }

        public ReadLease Capture(ReferenceSaveQuery query) => Request(query);

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeReferenceSaveResult(
            new ReferenceSaveResultUnavailable { Kind = "unavailable", Reason = reason });

        private protected override bool SameQuery(ReferenceSaveQuery a, ReferenceSaveQuery b) =>
            a.Scope.InstanceId == b.Scope.InstanceId && a.Scope.Generation == b.Scope.Generation &&
            a.Scope.GameState == b.Scope.GameState && a.MetadataAssetId == b.MetadataAssetId &&
            a.CandidateVersion == b.CandidateVersion && a.Offset == b.Offset;

        private protected override bool MatchesCapture(ReferenceSaveQuery query, ReferenceSaveCapture capture)
        {
            var result = capture.Result;
            return query.Scope.InstanceId == capture.Scope.InstanceId && query.Scope.GameState == capture.Scope.State &&
                query.Scope.Generation == capture.Scope.Generation.ToString(CultureInfo.InvariantCulture) &&
                result.MetadataAssetId == query.MetadataAssetId && result.CandidateVersion == query.CandidateVersion &&
                result.Offset == query.Offset;
        }

        private protected override WorldContextSnapshot ScopeOf(ReferenceSaveCapture capture) => capture.Scope;
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);
        private protected override JToken Encode(ReferenceSaveCapture capture, CaptureWork work) =>
            ContractCodec.EncodeReferenceSaveResult(capture.Result);
    }
}
