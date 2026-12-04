using System;
using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Simulation
{
    public sealed class NewGameMapCapture
    {
        public NewGameMapCapture(WorldContextSnapshot scope, NewGameMapListResultPage page, long? nextOffset)
        { Scope = scope; Page = page; NextOffset = nextOffset; }

        internal WorldContextSnapshot Scope { get; }
        internal NewGameMapListResultPage Page { get; }
        internal long? NextOffset { get; }
    }

    public sealed class NewGameMapReadBroker : ScopedReadBroker<NewGameMapListQuery, NewGameMapCapture>
    {
        public NewGameMapReadBroker(WorldContextTracker context) : base(context, null) { }

        public ReadLease Capture(NewGameMapListQuery query) => Request(query);
        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeNewGameMapListResult(
            new NewGameMapListResultUnavailable { Kind = "unavailable", Reason = reason });
        public static bool IncludesOptions(NewGameMapListQuery query) => query.IncludeOptions.HasValue && query.IncludeOptions.Value;
        public static int WindowSize(NewGameMapListQuery query) => (int)(IncludesOptions(query) ? Math.Min(8, query.Limit) : query.Limit);

        private protected override bool CanReadState(string state) => state == "menu";
        private protected override bool SameQuery(NewGameMapListQuery current, NewGameMapListQuery requested) =>
            current.Limit == requested.Limit && IncludesOptions(current) == IncludesOptions(requested) &&
            current.Cursor?.Offset == requested.Cursor?.Offset && current.Cursor?.InstanceId == requested.Cursor?.InstanceId &&
            current.Cursor?.Generation == requested.Cursor?.Generation && current.Cursor?.ListVersion == requested.Cursor?.ListVersion;
        private protected override bool MatchesCapture(NewGameMapListQuery query, NewGameMapCapture capture)
        {
            var page = capture.Page;
            int limit = WindowSize(query);
            var options = page.Options.HasValue ? page.Options.Value : null;
            return page.Offset == (query.Cursor?.Offset ?? 0) && page.Entries.Count <= limit &&
                (query.Cursor == null || page.ListVersion == query.Cursor.ListVersion) && (options != null) == IncludesOptions(query) &&
                (options?.ModeIds?.Count ?? 0) <= limit && (options?.ThemeIds?.Count ?? 0) <= limit &&
                (!capture.NextOffset.HasValue || capture.NextOffset > page.Offset && capture.NextOffset <= page.Offset + limit);
        }

        private protected override WorldContextSnapshot ScopeOf(NewGameMapCapture capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "page";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);

        private protected override JToken Encode(NewGameMapCapture capture, CaptureWork work)
        {
            var page = capture.Page;
            string instance = capture.Scope.InstanceId, generation = capture.Scope.Generation.ToString(CultureInfo.InvariantCulture);
            page.Scope = new NewGameMapListResultPageScope { InstanceId = instance, Generation = generation, GameState = capture.Scope.State };
            page.NextCursor = capture.NextOffset is long offset ? new NewGameMapListResultPageNextCursor {
                InstanceId = instance, Generation = generation, ListVersion = page.ListVersion, Offset = offset
            } : null;
            return ContractCodec.EncodeNewGameMapListResult(page);
        }
    }
}
