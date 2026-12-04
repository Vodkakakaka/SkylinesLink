using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Simulation
{
    public sealed class SaveListCapture
    {
        public SaveListCapture(WorldContextSnapshot scope, string listVersion, long offset, long? nextOffset, List<SaveListResultV4PageEntriesItem> entries)
        { Scope = scope; ListVersion = listVersion; Offset = offset; NextOffset = nextOffset; Entries = entries; }

        public WorldContextSnapshot Scope { get; }
        internal string ListVersion { get; }
        internal long Offset { get; }
        internal long? NextOffset { get; }
        internal List<SaveListResultV4PageEntriesItem> Entries { get; }
    }

    public sealed class SaveListReadBroker : ScopedReadBroker<SaveListQuery, SaveListCapture>
    {
        public SaveListReadBroker(WorldContextTracker context) : base(context, null, allowMenu: true) { }

        public ReadLease Capture(SaveListQuery query) => Request(query);

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeSaveListResultV4(
            new SaveListResultV4Unavailable { Kind = "unavailable", Reason = reason });

        private protected override bool SameQuery(SaveListQuery current, SaveListQuery requested) =>
            current.Limit == requested.Limit && current.Cursor?.Offset == requested.Cursor?.Offset &&
            current.Cursor?.InstanceId == requested.Cursor?.InstanceId && current.Cursor?.Generation == requested.Cursor?.Generation &&
            current.Cursor?.ListVersion == requested.Cursor?.ListVersion;
        private protected override bool MatchesCapture(SaveListQuery query, SaveListCapture capture) =>
            capture.Offset == (query.Cursor?.Offset ?? 0) && capture.Entries.Count <= query.Limit &&
            (query.Cursor == null || capture.ListVersion == query.Cursor.ListVersion) &&
            (!capture.NextOffset.HasValue || capture.NextOffset > capture.Offset && capture.NextOffset <= capture.Offset + query.Limit);
        private protected override WorldContextSnapshot ScopeOf(SaveListCapture capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "page";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);

        private protected override JToken Encode(SaveListCapture capture, CaptureWork work)
        {
            string instance = capture.Scope.InstanceId, generation = capture.Scope.Generation.ToString(CultureInfo.InvariantCulture);
            return ContractCodec.EncodeSaveListResultV4(new SaveListResultV4Page {
                Kind = "page", Scope = new SaveListResultV4PageScope { InstanceId = instance, Generation = generation, GameState = capture.Scope.State },
                ListVersion = capture.ListVersion, Offset = capture.Offset, Entries = capture.Entries,
                NextCursor = capture.NextOffset is long offset ? new SaveListResultV4PageNextCursor {
                    InstanceId = instance, Generation = generation, ListVersion = capture.ListVersion, Offset = offset
                } : null
            });
        }
    }
}
