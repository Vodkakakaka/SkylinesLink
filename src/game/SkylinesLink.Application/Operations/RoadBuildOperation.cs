using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Buildings;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class RoadBuildTarget : OperationTarget
    {
        private readonly JObject query;

        public RoadBuildTarget(RoadDefinitionQueryV14 candidate, string candidateVersion)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            AuthorizationState.ValidateHex(candidateVersion);
            query = (JObject)ContractCodec.EncodeRoadDefinitionQueryV14(candidate);
            if (!PlacementDefinitionReadBroker.ValidQuery(candidate) ||
                !PlacementDefinitionReadBroker.IncludesCandidateVersion(candidate))
                throw new ArgumentException("A road submission requires a complete versioned candidate.", nameof(candidate));
            foreach (string display in new[] { "includeSplit", "includeNodes", "includeEdges", "includeComposition",
                "includeGeometry", "includeCost", "includeEdgeValidation", "includeLanes" })
                query.Remove(display);
            if (query["tangentIntersection"]?.Type == JTokenType.Null) query.Remove("tangentIntersection");
            InstanceId = candidate.Scope.InstanceId;
            Generation = long.Parse(candidate.Scope.Generation, NumberStyles.None, CultureInfo.InvariantCulture);
            CandidateVersion = candidateVersion;
        }

        public string InstanceId { get; }
        public long Generation { get; }
        public string CandidateVersion { get; }
        public RoadDefinitionQueryV14 ToQuery() => ContractCodec.DecodeRoadDefinitionQueryV14(query);
        public JObject QueryFacts() => (JObject)query.DeepClone();
        internal string IntentFacts() => query.ToString(Formatting.None);
        internal bool MatchesScope(WorldContextSnapshot source) =>
            source.State == "ready" && source.InstanceId == InstanceId && source.Generation == Generation;
        internal bool SameIntent(RoadBuildTarget other) =>
            CandidateVersion == other.CandidateVersion && JToken.DeepEquals(query, other.query);
    }

    public readonly struct RoadBuiltEdge : IEquatable<RoadBuiltEdge>
    {
        public RoadBuiltEdge(int index, int version)
        {
            if (index < 1 || version < 1) throw new ArgumentOutOfRangeException(nameof(index));
            Index = index; Version = version;
        }

        public int Index { get; }
        public int Version { get; }
        public bool Equals(RoadBuiltEdge other) => Index == other.Index && Version == other.Version;
        public override bool Equals(object? value) => value is RoadBuiltEdge edge && Equals(edge);
        public override int GetHashCode() => unchecked(Index * 397 ^ Version);
    }

    public readonly struct RoadSplitEvidence
    {
        public RoadSplitEvidence(RoadBuiltEdge original, (int Index, int Version) junction, RoadBuiltEdge before, RoadBuiltEdge after)
        { Original = original; Junction = junction; Before = before; After = after; }

        public RoadBuiltEdge Original { get; }
        public (int Index, int Version) Junction { get; }
        public RoadBuiltEdge Before { get; }
        public RoadBuiltEdge After { get; }
    }

    public sealed class RoadBuildFinished : NativeMutationFinished
    {
        public RoadBuildFinished(string operationId, SubmissionKnowledge submission, string reasonCode,
            IReadOnlyList<RoadBuiltEdge>? edges = null, int? charge = null,
            IReadOnlyList<RoadSplitEvidence>? replacements = null) : base(operationId, submission, reasonCode)
        {
            var built = edges?.ToArray() ?? Array.Empty<RoadBuiltEdge>();
            var splits = replacements?.ToArray() ?? Array.Empty<RoadSplitEvidence>();
            bool published = submission == SubmissionKnowledge.Submitted;
            if (charge < 0 || submission == SubmissionKnowledge.NotSubmitted && charge.HasValue ||
                published != (built.Length != 0) || published &&
                (!charge.HasValue || built.Length > 32 ||
                    built.Any(edge => edge.Index < 1 || edge.Version < 1) ||
                    new HashSet<int>(built.Select(edge => edge.Index)).Count != built.Length))
                throw new ArgumentException("Road result evidence must match the native submission.");
            if (splits.Length != 0)
            {
                if (!published || splits.Length > 2) throw new ArgumentException("Road replacement evidence is incomplete.");
                var identities = new HashSet<int>(built.Select(edge => edge.Index));
                foreach (var split in splits)
                    if (!Add(split.Original.Index, split.Original.Version) || !Add(split.Junction.Index, split.Junction.Version) ||
                        !Add(split.Before.Index, split.Before.Version) || !Add(split.After.Index, split.After.Version))
                        throw new ArgumentException("Road replacement identities must be distinct and valid.");

                bool Add(int index, int version) => index > 0 && version > 0 && identities.Add(index);
            }
            Edges = Array.AsReadOnly(built);
            Replacements = splits.Length == 0 ? Array.Empty<RoadSplitEvidence>() : Array.AsReadOnly(splits);
            Charge = charge;
        }

        public IReadOnlyList<RoadBuiltEdge> Edges { get; }
        public IReadOnlyList<RoadSplitEvidence> Replacements { get; }
        public int? Charge { get; }
        public override string State => Submission == SubmissionKnowledge.Submitted ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target)
        {
            if (target is not RoadBuildTarget road) return false;
            if (Replacements.Count == 0) return true;
            var (start, end) = PlacementDefinitionReadBroker.RoadEndpoints(road.ToQuery());
            return !(start.IsEdge && end.IsEdge && start.Index == end.Index) &&
                Replacements.Count == (start.IsEdge ? 1 : 0) + (end.IsEdge ? 1 : 0) &&
                (!start.IsEdge || Has(start)) && (!end.IsEdge || Has(end));

            bool Has(PlacementDefinitionReadBroker.RoadEnd endpoint) =>
                Replacements.Any(split => split.Original.Index == endpoint.Index && split.Original.Version == endpoint.Version);
        }
    }
}
