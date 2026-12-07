using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Buildings
{
    public static class RoadCandidateVersion
    {
        public static string? Recheck(RoadDefinitionQueryV14 query, RoadDefinitionResultV17 observation, string expected)
        {
            if (!PlacementDefinitionReadBroker.IncludesCandidateVersion(query)) return "ROAD_CANDIDATE_UNCONFIRMED";
            if (observation is RoadDefinitionResultV17Unavailable unavailable) return unavailable.Reason;
            if (observation is not RoadDefinitionResultV17Observed observed ||
                !PlacementDefinitionReadBroker.MatchesRoadObservation(query, observed)) return "ROAD_CANDIDATE_CHANGED";

            var result = (JObject)ContractCodec.EncodeRoadDefinitionResultV17(observed);
            if (Compute(result) is not { } version) return UnavailableReason(result) ?? "ROAD_CANDIDATE_UNCONFIRMED";
            if (!string.Equals(expected, version, StringComparison.Ordinal)) return "ROAD_CANDIDATE_CHANGED";
            var composition = Composition(result)!;
            var validation = composition["geometry"]!["edgeValidation"]!;
            if (((JArray)validation["issues"]!).Any(issue => (string?)issue["severity"] != "warning"))
                return "ROAD_VALIDATION_REJECTED";
            var quote = composition["constructionQuote"]!;
            return Math.Max(0L, (long)quote["treasury"]!) >= (long)quote["netAmount"]! ? null : "ROAD_FUNDS_INSUFFICIENT";
        }

        private static string? UnavailableReason(JObject result)
        {
            var split = result["split"] as JObject;
            var nodes = split?["nodes"] as JObject;
            var edges = nodes?["edges"] as JObject;
            var composition = edges?["composition"] as JObject;
            var geometry = composition?["geometry"] as JObject;
            foreach (var stage in new[] { split, nodes, edges, composition, composition?["constructionQuote"], geometry,
                geometry?["edgeValidation"], geometry?["lanePreview"] })
                if ((string?)stage?["kind"] == "unavailable") return (string?)stage["reason"];
            return null;
        }

        internal static string? Compute(JObject result)
        {
            var edges = Edges(result);
            var composition = edges?["composition"] as JObject;
            var geometry = composition?["geometry"] as JObject;
            var validation = geometry?["edgeValidation"] as JObject;
            var lanes = geometry?["lanePreview"] as JObject;
            var quote = composition?["constructionQuote"] as JObject;
            if ((string?)quote?["kind"] != "observed" || (string?)validation?["kind"] != "observed" ||
                (string?)lanes?["kind"] != "observed" || edges?["parts"] is not JArray roadParts ||
                lanes?["parts"] is not JArray laneParts || validation?["issues"] is not JArray issues ||
                !HasCompleteLaneCoverage(result, roadParts.Count, edges["replacements"] as JArray, laneParts))
                return null;

            // Only the unowned serialization snapshot is reordered here.
            // The order of the new road itself is significant.
            SortRows(issues);
            foreach (var part in laneParts) SortRows((JArray)part["lanes"]!);
            if (laneParts.Count > roadParts.Count)
                ReplaceRows(laneParts, laneParts.Take(roadParts.Count).Concat(laneParts.Skip(roadParts.Count)
                    .OrderBy(part => (long?)part["replacement"]?["original"]?["index"])
                    .ThenBy(part => (long?)part["replacement"]?["piece"])).ToArray());

            var frame = quote!["simulationFrame"]!;
            var treasury = quote["treasury"]!;
            var covered = quote["covered"]!;
            var priorVersion = result.Property("candidateVersion");
            priorVersion?.Remove();
            var envelope = new JArray("SkylinesLink/road-candidate/2", result);
            try
            {
                // A submission checks affordability against the current balance.
                quote["simulationFrame"] = JValue.CreateNull();
                quote["treasury"] = JValue.CreateNull();
                quote["covered"] = JValue.CreateNull();
                using var sha = SHA256.Create();
                var bytes = Encoding.UTF8.GetBytes(envelope.ToString(Formatting.None));
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }
            finally
            {
                quote["simulationFrame"] = frame;
                quote["treasury"] = treasury;
                quote["covered"] = covered;
                envelope.RemoveAt(1);
                if (priorVersion != null) result.Add(priorVersion);
            }
        }

        private static bool HasCompleteLaneCoverage(JObject result, int pathCount, JArray? replacements, JArray lanes)
        {
            var start = EdgeAnchor(result["startAttachment"]);
            var end = EdgeAnchor(result["endAttachment"]);
            int splitCount = (start == null ? 0 : 1) + (end == null ? 0 : 1);
            if (lanes.Count != pathCount + 2 * splitCount || (replacements?.Count ?? 0) != splitCount || SameEdge(start, end))
                return false;
            for (int i = 0; i < pathCount; i++)
                if (lanes[i]["replacement"] != null) return false;
            return MatchesSplit(start) && MatchesSplit(end);

            bool MatchesSplit(JObject? anchor)
            {
                if (anchor == null) return true;
                if (replacements!.Count(row => SameEdge(row["original"], anchor)) != 1) return false;
                int before = 0, after = 0;
                for (int i = pathCount; i < lanes.Count; i++)
                {
                    if (lanes[i]["replacement"] is not JObject label || !SameEdge(label["original"], anchor)) continue;
                    switch ((int?)label["piece"])
                    {
                        case 0: before++; break;
                        case 1: after++; break;
                    }
                }
                return before == 1 && after == 1;
            }

            static JObject? EdgeAnchor(JToken? value) =>
                value is JObject attachment && attachment["curvePosition"] is JValue { Type: not JTokenType.Null } ? attachment : null;

            static bool SameEdge(JToken? left, JToken? right) => left is JObject && right is JObject &&
                (long?)left["index"] == (long?)right["index"] && (long?)left["version"] == (long?)right["version"];
        }

        private static JObject? Edges(JObject result)
        {
            var split = result["split"] as JObject;
            var nodes = split?["nodes"] as JObject;
            return nodes?["edges"] as JObject;
        }

        private static JObject? Composition(JObject result) => Edges(result)?["composition"] as JObject;

        private static void SortRows(JArray array)
        {
            if (array.Count > 1)
                ReplaceRows(array, array.OrderBy(item => item.ToString(Formatting.None), StringComparer.Ordinal).ToArray());
        }

        private static void ReplaceRows(JArray array, JToken[] items)
        {
            array.Clear();
            foreach (var item in items) array.Add(item);
        }
    }
}
