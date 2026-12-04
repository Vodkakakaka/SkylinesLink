using System;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Simulation
{
    public sealed class ContinueGameCapture
    {
        public ContinueGameCapture(WorldContextSnapshot scope, ContinueGameResultV6 result)
        {
            Scope = scope;
            Result = result;
        }

        internal WorldContextSnapshot Scope { get; }
        internal ContinueGameResultV6 Result { get; }
    }

    public sealed class ContinueGameReadBroker : ScopedReadBroker<ValueTuple, ContinueGameCapture>
    {
        public ContinueGameReadBroker(WorldContextTracker context) : base(context, null, allowMenu: true) { }

        public ReadLease Capture() => Request(default);

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeContinueGameResultV6(
            new ContinueGameResultV6Unavailable { Kind = "unavailable", Reason = reason });

        private protected override WorldContextSnapshot ScopeOf(ContinueGameCapture capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] != "unavailable";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);
        private protected override JToken Encode(ContinueGameCapture capture, CaptureWork work) =>
            ContractCodec.EncodeContinueGameResultV6(capture.Result);
    }
}
