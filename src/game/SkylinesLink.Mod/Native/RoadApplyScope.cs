using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using SkylinesLink.Application.Operations;
using Unity.Entities;
using EditorContainer = Game.Tools.EditorContainer;

namespace SkylinesLink.Mod.Native
{
    // These are the only live buffers the stock reference jobs can write for
    // this graph. Keep their original rows until native playback starts.
    internal sealed class RoadApplyScope
    {
        private enum LinkedPhase { Staged, Patched, Published }
        internal readonly Dictionary<Entity, Temp> Members;
        internal readonly Dictionary<Entity, Entity>? Originals;
        internal readonly Dictionary<Entity, Split>? Splits;
        private readonly Dictionary<Entity, ConnectedEdge[]>? priorLinks;
        private readonly List<RoadInteriorTopology>? priorInteriors;
        internal Dictionary<Entity, (Recent? Before, Recent? After)>? RecentChanges { get; private set; }
        internal int OriginalNodeCount { get; }

        private RoadApplyScope(Dictionary<Entity, Temp> members, Dictionary<Entity, Entity>? originals,
            Dictionary<Entity, Split>? splits, Dictionary<Entity, ConnectedEdge[]>? priorLinks,
            List<RoadInteriorTopology>? priorInteriors, int originalNodeCount)
        {
            Members = members; Originals = originals; Splits = splits; this.priorLinks = priorLinks;
            this.priorInteriors = priorInteriors; OriginalNodeCount = originalNodeCount;
        }

        internal sealed class Split
        {
            internal readonly Entity Junction;
            internal readonly Edge Original;
            internal Entity Before;
            internal Entity After;

            internal Split(Entity junction, Edge original)
            { Junction = junction; Original = original; }
        }

        internal static RoadApplyScope? Inspect(EntityManager entities, RoadCandidateGraph graph, bool allowOriginals)
        {
            var nodes = new HashSet<Entity>(graph.Nodes);
            var edges = new HashSet<Entity>(graph.Edges);
            var path = new HashSet<Entity>(graph.Path);
            var expected = new Dictionary<Entity, Temp>(nodes.Count + edges.Count + graph.Lanes.Count);
            Dictionary<Entity, Entity>? originals = null;
            Dictionary<Entity, Split>? splits = null;
            Dictionary<Entity, ConnectedEdge[]>? linksBefore = null;
            List<RoadInteriorTopology>? interiorsBefore = null;
            bool owned = graph.AttachmentOwner != Entity.Null;
            bool linked = graph.HasLinkedAttachment;
            if (nodes.Count != graph.Nodes.Count || edges.Count != graph.Edges.Count || path.Count != graph.Path.Count ||
                !path.IsSubsetOf(edges) || owned && (allowOriginals != linked ||
                    !entities.HasComponent<Disabled>(graph.AttachmentOwner) ||
                    !entities.TryGetComponent<Temp>(graph.AttachmentOwner, out var host) || !RoadEdgeCommands.IsFreshAttachedTemp(host) ||
                    !linked && !graph.MatchesAttachedReferences(entities))) return null;

            foreach (var node in graph.Nodes)
            {
                if (!Member(node, out var temp) || !entities.HasComponent<Node>(node) || entities.HasComponent<Edge>(node) ||
                    entities.HasComponent<Lane>(node) || !MatchesOwner(node, temp) || !entities.TryGetBuffer<ConnectedEdge>(node, true, out var links) ||
                    (graph.OwnedPointOnly
                        ? links.Length != 0 || temp.m_Original != Entity.Null || temp.m_Cost != 0 || temp.m_Value != 0
                        : links.Length is < 1 or > 10)) return null;
                bool replacement = RoadMidEdgeAnchor.IsReplacementNode(temp);
                if (replacement ? owned || links.Length != 3 : !RoadCandidateGraph.Supported(temp) || !owned && temp.m_Original == Entity.Null && links.Length > 2)
                    return null;
                for (int i = 0; !owned && i < links.Length; i++)
                {
                    var edge = links[i].m_Edge;
                    if (!edges.Contains(edge) || !entities.TryGetComponent<Edge>(edge, out var slot) ||
                        (slot.m_Start != node && slot.m_End != node)) return null;
                    for (int j = 0; j < i; j++) if (links[j].m_Edge == edge) return null;
                }
                if (replacement)
                {
                    var point = new CoursePos { m_Entity = temp.m_Original, m_SplitPosition = temp.m_CurvePosition,
                        m_Position = entities.GetComponentData<Node>(node).m_Position };
                    if (temp.m_Value != 0 || temp.m_Cost != 0 || HasOwner(temp.m_Original) ||
                        entities.HasComponent<EditorContainer>(temp.m_Original) || entities.HasBuffer<SubReplacement>(temp.m_Original) ||
                        !RoadMidEdgeAnchor.TryRead(entities, point, out var original) || splits?.ContainsKey(temp.m_Original) == true) return null;
                    (splits ??= new Dictionary<Entity, Split>()).Add(temp.m_Original, new Split(node, original));
                }
                else if (temp.m_Original != Entity.Null)
                {
                    if (!StableOriginal(node, temp.m_Original) || !entities.TryGetComponent<Node>(temp.m_Original, out var original) ||
                        linked && (temp.m_Cost != 0 || temp.m_Value != 0 || !original.Equals(entities.GetComponentData<Node>(node))) ||
                        !RoadReferenceBuffers.TryCopyReverse(entities, temp.m_Original, 8, out var saved, allowInterior: linked)) return null;
                    (linksBefore ??= new Dictionary<Entity, ConnectedEdge[]>()).Add(temp.m_Original, saved);
                }
            }
            int originalNodeCount = linksBefore?.Count ?? 0;
            HashSet<Entity>? splitEdges = null;
            for (int i = 0; i < graph.Edges.Count; i++)
            {
                var edge = graph.Edges[i];
                var split = graph.Drafts[i].Replacement;
                if (!Member(edge, out var temp) || (path.Contains(edge) || split.HasValue) != (temp.m_Original == Entity.Null) || !MatchesOwner(edge, temp) ||
                    entities.HasComponent<Node>(edge) || entities.HasComponent<Lane>(edge) ||
                    !entities.TryGetComponent<Edge>(edge, out var slot) || !nodes.Contains(slot.m_Start) || !nodes.Contains(slot.m_End) ||
                    slot.m_Start == slot.m_End || !owned && (!References(slot.m_Start, edge) || !References(slot.m_End, edge) ||
                        !entities.TryGetBuffer<ConnectedNode>(edge, true, out var links) || links.Length != 0) ||
                    !StableAggregate(edge, split?.Original ?? temp.m_Original)) return null;
                if (split is { } piece)
                {
                    if (owned || !RoadEdgeCommands.IsSplitPiece(temp) || temp.m_Value != 0 || temp.m_Cost != 0 || path.Contains(edge) ||
                        splits == null || !splits.TryGetValue(piece.Original, out var replacement) ||
                        !entities.TryGetComponent<PrefabRef>(piece.Original, out var asset) || asset.m_Prefab != graph.Drafts[i].Prefab ||
                        piece.Part is < 0 or > 1 || (piece.Part == 0
                            ? replacement.Before != Entity.Null || slot.m_End != replacement.Junction || expected[slot.m_Start].m_Original != replacement.Original.m_Start
                            : replacement.After != Entity.Null || slot.m_Start != replacement.Junction || expected[slot.m_End].m_Original != replacement.Original.m_End)) return null;
                    if (piece.Part == 0) replacement.Before = edge;
                    else replacement.After = edge;
                    (splitEdges ??= new HashSet<Entity>()).Add(edge);
                }
                else if (!RoadCandidateGraph.Supported(temp) || splits?.ContainsKey(temp.m_Original) == true) return null;
                if (temp.m_Original == Entity.Null)
                {
                    if (linked && (expected[slot.m_Start].m_Original != Entity.Null || expected[slot.m_End].m_Original != Entity.Null))
                        return null;
                    continue;
                }
                if (!StableOriginal(edge, temp.m_Original) || !entities.TryGetComponent<Edge>(temp.m_Original, out var actual) ||
                    !entities.TryGetComponent<Curve>(temp.m_Original, out var actualCurve) ||
                    !actualCurve.Equals(entities.GetComponentData<Curve>(edge)) ||
                    expected[slot.m_Start].m_Original != actual.m_Start || expected[slot.m_End].m_Original != actual.m_End ||
                    linksBefore == null || !linksBefore.TryGetValue(actual.m_Start, out var startLinks) ||
                    !linksBefore.TryGetValue(actual.m_End, out var endLinks) ||
                    Array.IndexOf(startLinks, new ConnectedEdge(temp.m_Original)) < 0 ||
                    Array.IndexOf(endLinks, new ConnectedEdge(temp.m_Original)) < 0 ||
                    entities.HasBuffer<SubReplacement>(temp.m_Original) || entities.HasBuffer<SubReplacement>(edge)) return null;
                if (linked)
                {
                    var original = RoadInteriorTopology.Read(entities, temp.m_Original, actual, allowEndRatios: true, reverseSnapshots: linksBefore);
                    if (original == null || graph.Drafts[i].Connections is not { } slots || !original.PreservesSlots(slots, FreshNode))
                        return null;
                    (interiorsBefore ??= new List<RoadInteriorTopology>()).Add(original);
                }
                else if (!entities.TryGetBuffer<ConnectedNode>(temp.m_Original, true, out var oldNodes) || oldNodes.Length != 0)
                    return null;
            }
            if (splits != null)
                foreach (var replacement in splits.Values)
                    if (replacement.Before == Entity.Null || replacement.After == Entity.Null) return null;
            foreach (var lane in graph.Lanes)
            {
                if (!Member(lane, out var temp) || temp.m_Original != Entity.Null || !entities.HasComponent<Lane>(lane) ||
                    entities.HasComponent<Node>(lane) || entities.HasComponent<Edge>(lane) ||
                    !entities.TryGetComponent<Owner>(lane, out var owner) || temp.m_Cost != 0 || temp.m_Value != 0) return null;
                if (path.Contains(owner.m_Owner) ? !RoadCandidateGraph.Supported(temp) :
                    splitEdges?.Contains(owner.m_Owner) != true || !RoadLaneCommands.MatchesLaneTemp(temp, split: true)) return null;
            }

            var scope = new RoadApplyScope(expected, originals, splits, linksBefore, interiorsBefore, originalNodeCount);
            return !linked || scope.VerifyLinkedGraph(entities, graph, LinkedPhase.Staged) ? scope : null;

            bool FreshNode(Entity entity) => nodes.Contains(entity) && expected[entity].m_Original == Entity.Null;

            bool MatchesOwner(Entity entity, Temp temp) => linked && temp.m_Original != Entity.Null
                ? !entities.HasComponent<Owner>(entity)
                : entities.TryGetComponent<Owner>(entity, out var owner) ? owner.m_Owner == graph.AttachmentOwner : !owned;

            bool Member(Entity entity, out Temp temp)
            {
                temp = default;
                if (!entities.Exists(entity) || !entities.HasComponent<Disabled>(entity) || entities.HasComponent<Deleted>(entity) ||
                    entities.HasComponent<Recent>(entity) || entities.HasComponent<Error>(entity) || entities.HasComponent<Override>(entity) ||
                    entities.HasComponent<Warning>(entity) || !entities.TryGetComponent(entity, out temp) ||
                    temp.m_Original == Entity.Null && temp.m_Cost < 0 ||
                    !allowOriginals && temp.m_Original != Entity.Null || expected.ContainsKey(entity)) return false;
                expected.Add(entity, temp);
                return true;
            }

            bool StableOriginal(Entity staged, Entity original)
            {
                if (!NativeEntityRead.Published(entities, original) || entities.HasComponent<Disabled>(original) ||
                    entities.HasComponent<Hidden>(original) || RoadGeometrySystem.HasUncopiedConnections(entities, original) ||
                    entities.HasComponent<EditorContainer>(original) || entities.HasComponent<EditorContainer>(staged) ||
                    !entities.TryGetComponent<PrefabRef>(staged, out var planned) ||
                    !entities.TryGetComponent<PrefabRef>(original, out var actual) || planned.m_Prefab != actual.m_Prefab ||
                    !SameUpgrades(staged, original)) return false;
                originals ??= new Dictionary<Entity, Entity>();
                if (originals.ContainsKey(original)) return false;
                originals.Add(original, staged);
                return true;
            }

            bool StableAggregate(Entity staged, Entity original)
            {
                if (!entities.TryGetComponent<Aggregated>(staged, out var copied) || copied.m_Aggregate == Entity.Null) return true;
                return original != Entity.Null && entities.TryGetComponent<Aggregated>(original, out var actual) &&
                    copied.Equals(actual) && NativeEntityRead.Published(entities, copied.m_Aggregate);
            }

            bool SameUpgrades(Entity staged, Entity original)
            {
                bool copied = entities.TryGetComponent<Upgraded>(staged, out var before);
                bool actual = entities.TryGetComponent<Upgraded>(original, out var live);
                return copied == actual && (!copied || before.Equals(live));
            }

            bool HasOwner(Entity entity) => entities.TryGetComponent<Owner>(entity, out var owner) && owner.m_Owner != Entity.Null;
            bool References(Entity node, Entity edge)
            {
                foreach (var link in entities.GetBuffer<ConnectedEdge>(node, true)) if (link.m_Edge == edge) return true;
                return false;
            }
        }

        internal Entity Destination(Entity member)
        {
            var temp = Members[member];
            return temp.m_Original != Entity.Null && (temp.m_Flags & TempFlags.Replace) == 0 ? temp.m_Original : member;
        }

        internal bool CaptureRecentChanges(EntityManager entities, uint frame, EconomyParameterData economy)
        {
            if (Originals == null) return true;
            Dictionary<Entity, (Recent? Before, Recent? After)>? changes = null;
            foreach (var pair in Originals)
            {
                var temp = Members[pair.Value];
                if (temp.m_Cost == 0) continue;
                if (!entities.HasComponent<Edge>(pair.Key) || temp.m_Value < 0 || temp.m_Cost > temp.m_Value)
                    return false;
                Recent? before = entities.TryGetComponent<Recent>(pair.Key, out var current) ? current : null;
                if (!NativeRoadQuote.TryRoadRecent(temp.m_Cost, temp.m_Value, before, frame, economy, out var after)) return false;
                (changes ??= new()).Add(pair.Key, (before, after));
            }
            RecentChanges = changes;
            return true;
        }

        internal bool MatchesRecentState(EntityManager entities, bool applied)
        {
            if (RecentChanges == null) return true;
            foreach (var pair in RecentChanges)
            {
                var expected = applied ? pair.Value.After : pair.Value.Before;
                bool present = entities.TryGetComponent<Recent>(pair.Key, out var current);
                if (present != expected.HasValue || expected is { } recent &&
                    (recent.m_ModificationFrame != current.m_ModificationFrame || recent.m_ModificationCost != current.m_ModificationCost))
                    return false;
            }
            return true;
        }

        internal bool VerifyReferences(EntityManager entities, RoadCandidateGraph graph)
        {
            if (graph.HasLinkedAttachment) return VerifyLinkedGraph(entities, graph, LinkedPhase.Patched);
            if (graph.AttachmentOwner != Entity.Null) return graph.MatchesAttachedReferences(entities);
            if (priorLinks == null) return true;
            foreach (var pair in priorLinks)
            {
                var node = pair.Key;
                if (!entities.TryGetBuffer<ConnectedEdge>(node, true, out var actual) || actual.Length < pair.Value.Length) return false;
                for (int i = 0; i < pair.Value.Length; i++) if (!actual[i].Equals(pair.Value[i])) return false;
                int added = 0;
                foreach (var member in graph.Edges)
                {
                    if (Members[member].m_Original != Entity.Null) continue;
                    var edge = entities.GetComponentData<Edge>(member);
                    if (edge.m_Start != node && edge.m_End != node) continue;
                    int occurrences = 0;
                    for (int i = pair.Value.Length; i < actual.Length; i++) if (actual[i].m_Edge == member) occurrences++;
                    if (occurrences != 1) return false;
                    added++;
                }
                if (actual.Length != pair.Value.Length + added) return false;
            }
            for (int i = 0; i < graph.Edges.Count; i++)
            {
                var source = graph.Drafts[i].Edge!.Value;
                var actual = entities.GetComponentData<Edge>(graph.Edges[i]);
                if (actual.m_Start != Destination(source.m_Start) || actual.m_End != Destination(source.m_End)) return false;
            }
            return true;
        }

        internal bool VerifyPublishedAttachment(EntityManager entities, RoadCandidateGraph graph) =>
            VerifyLinkedGraph(entities, graph, LinkedPhase.Published);

        private bool VerifyLinkedGraph(EntityManager entities, RoadCandidateGraph graph, LinkedPhase phase)
        {
            if (priorLinks == null || priorInteriors == null) return false;
            int actualLinks = 0, expectedLinks = 0;
            bool published = phase == LinkedPhase.Published;
            bool remapped = phase != LinkedPhase.Staged;
            foreach (var node in graph.Nodes)
            {
                if (published && Destination(node) != node) continue;
                if (!entities.TryGetBuffer<ConnectedEdge>(node, true, out var links)) return false;
                if (published && (!entities.TryGetComponent<Owner>(node, out var ownership) ||
                    ownership.m_Owner != graph.AttachmentOwner)) return false;
                actualLinks += links.Length;
            }
            for (int i = 0; i < graph.Edges.Count; i++)
            {
                var staged = graph.Edges[i];
                var original = Members[staged].m_Original;
                var source = graph.Drafts[i].Edge!.Value;
                var targetEdge = remapped ? Destination(staged) : staged;
                var referenceEdge = published ? targetEdge : staged;
                var start = remapped ? Destination(source.m_Start) : source.m_Start;
                var end = remapped ? Destination(source.m_End) : source.m_End;
                if (!entities.TryGetComponent<Edge>(referenceEdge, out var edge) || edge.m_Start != start || edge.m_End != end ||
                    !RoadCandidateGraph.ContainsEdgeOnce(entities, published ? start : source.m_Start, referenceEdge) ||
                    !RoadCandidateGraph.ContainsEdgeOnce(entities, published ? end : source.m_End, referenceEdge) ||
                    graph.Drafts[i].Connections is not { } points ||
                    !entities.TryGetBuffer<ConnectedNode>(targetEdge, true, out var middle) ||
                    !RoadCandidateGraph.MatchInteriorRows(middle, points)) return false;
                if (published)
                {
                    bool owned = entities.TryGetComponent<Owner>(targetEdge, out var ownership);
                    if (original == Entity.Null ? !owned || ownership.m_Owner != graph.AttachmentOwner : owned) return false;
                }
                if (!published || original == Entity.Null) expectedLinks += 2;
                foreach (var point in points)
                {
                    if (Members.TryGetValue(point.m_Node, out var target))
                    {
                        if (target.m_Original != Entity.Null || !RoadCandidateGraph.ContainsEdgeOnce(entities, point.m_Node, referenceEdge))
                            return false;
                        expectedLinks++;
                        // Before playback both the staged and original road are
                        // registered on a fresh interior node. Playback marks the staged road deleted.
                        if (phase == LinkedPhase.Patched && original != Entity.Null)
                        {
                            if (!RoadCandidateGraph.ContainsEdgeOnce(entities, point.m_Node, original)) return false;
                            expectedLinks++;
                        }
                    }
                    else if (original == Entity.Null || !priorLinks.ContainsKey(point.m_Node) ||
                        !RoadCandidateGraph.ContainsEdgeOnce(entities, point.m_Node, original)) return false;
                }
            }
            if (actualLinks != expectedLinks) return false;
            if (!remapped) return true;
            foreach (var pair in priorLinks)
            {
                if (!entities.TryGetBuffer<ConnectedEdge>(pair.Key, true, out var actual) || actual.Length != pair.Value.Length)
                    return false;
                int seen = 0;
                foreach (var link in actual)
                    if (!RoadReferenceBuffers.TryMatchReverse(pair.Value, link, ref seen)) return false;
            }
            return true;
        }

        internal void RemoveRetiredAttachmentLinks(EntityManager entities, RoadCandidateGraph graph)
        {
            for (int i = graph.Path.Count; i < graph.Edges.Count; i++)
            {
                var staged = graph.Edges[i];
                foreach (var point in graph.Drafts[i].Connections!)
                {
                    // Only fresh nodes had both staged and final road references.
                    if (!Members.ContainsKey(point.m_Node)) continue;
                    var links = entities.GetBuffer<ConnectedEdge>(point.m_Node);
                    int slot = -1;
                    for (int j = 0; j < links.Length; j++)
                        if (links[j].m_Edge == staged)
                        {
                            if (slot >= 0) throw new InvalidOperationException("ROAD_ORIGINAL_UPDATES_UNCONFIRMED");
                            slot = j;
                        }
                    if (slot < 0) throw new InvalidOperationException("ROAD_ORIGINAL_UPDATES_UNCONFIRMED");
                    links.RemoveAt(slot);
                }
            }
        }

        internal void RestoreReferences(EntityManager entities)
        {
            if (priorLinks == null) return;
            foreach (var node in priorLinks.Keys)
                if (!RoadReferenceBuffers.CanRestoreReverse(entities, node))
                    throw new InvalidOperationException(RoadReferenceBuffers.RestoreUnconfirmed);
            if (priorInteriors != null)
            {
                foreach (var road in priorInteriors)
                    if (!road.CanRestoreRoad(entities)) throw new InvalidOperationException(RoadReferenceBuffers.RestoreUnconfirmed);
                foreach (var road in priorInteriors) road.RestoreRoad(entities);
            }
            foreach (var pair in priorLinks) RoadReferenceBuffers.RestoreReverse(entities, pair.Key, pair.Value);
            if (priorInteriors == null) return;
            foreach (var road in priorInteriors)
                if (!road.MatchesRoadBuffer(entities, road.Road)) throw new InvalidOperationException(RoadReferenceBuffers.RestoreUnconfirmed);
            foreach (var pair in priorLinks)
                if (!RoadReferenceBuffers.MatchesReverseOrder(entities, pair.Key, pair.Value))
                    throw new InvalidOperationException(RoadReferenceBuffers.RestoreUnconfirmed);
        }

        internal RoadSplitEvidence[] ReadSplitPublication(EntityManager entities, IReadOnlyList<Entity> newPath)
        {
            if (Splits == null) return Array.Empty<RoadSplitEvidence>();
            var result = new RoadSplitEvidence[Splits.Count];
            int i = 0;
            foreach (var pair in Splits)
            {
                var split = pair.Value;
                if (!entities.HasComponent<Deleted>(pair.Key) ||
                    !entities.TryGetBuffer<ConnectedEdge>(split.Junction, true, out var links) || links.Length != 3 ||
                    !LinksPublishedSplit(links[0].m_Edge, links[1].m_Edge, links[2].m_Edge, split.Before, split.After, newPath))
                    throw new InvalidOperationException("ROAD_SPLIT_PUBLICATION_UNCONFIRMED");
                result[i++] = new RoadSplitEvidence(Reference(pair.Key), (split.Junction.Index, split.Junction.Version),
                    Reference(split.Before), Reference(split.After));
            }
            if (result.Length > 1) Array.Sort(result, (first, second) => first.Original.Index.CompareTo(second.Original.Index));
            return result;

            static RoadBuiltEdge Reference(Entity edge) => new(edge.Index, edge.Version);
        }

        internal static bool LinksPublishedSplit(Entity first, Entity second, Entity third, Entity before, Entity after,
            IReadOnlyList<Entity> newPath)
        {
            if (before == Entity.Null || after == Entity.Null || before == after ||
                first == second || first == third || second == third ||
                before != first && before != second && before != third || after != first && after != second && after != third)
                return false;
            var branch = first != before && first != after ? first : second != before && second != after ? second : third;
            if (branch == Entity.Null) return false;
            foreach (var edge in newPath)
                if (edge == branch) return true;
            return false;
        }

    }
}
