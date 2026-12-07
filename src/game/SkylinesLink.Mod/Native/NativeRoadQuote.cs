using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Entities;
using Game.City;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using ObjectUtils = Game.Objects.ObjectUtils;
using Tree = Game.Objects.Tree;
using BodyCost = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedRoadBodyCostObserved;
using Preview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedConstructionQuote;
using Observed = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedConstructionQuoteObserved;
using Related = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedConstructionQuoteObservedRelatedItem;
using Missing = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedConstructionQuoteUnavailable;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeRoadQuote
    {
        private const TempFlags Unsupported = TempFlags.Cancel | TempFlags.Delete | TempFlags.Duplicate |
            TempFlags.Select | TempFlags.RemoveCost | TempFlags.Replace;
        private const TempFlags Priced = TempFlags.Create | TempFlags.Modify | TempFlags.Upgrade;
        private static readonly MethodInfo? Upgrade = typeof(NetUtils).GetMethod(nameof(NetUtils.GetUpgradeCost),
            new[] { typeof(int), typeof(int) });
        private static readonly MethodInfo? UpgradeWithRefund = typeof(NetUtils).GetMethod(nameof(NetUtils.GetUpgradeCost),
            new[] { typeof(int), typeof(int), typeof(Recent), typeof(uint), typeof(EconomyParameterData) });
        private static readonly MethodInfo? Refund = typeof(NetUtils).GetMethod(nameof(NetUtils.GetRefundAmount),
            new[] { typeof(Recent), typeof(uint), typeof(EconomyParameterData) });
        private static readonly MethodInfo? TreeCost = typeof(ObjectUtils).GetMethod(nameof(ObjectUtils.GetContructionCost),
            new[] { typeof(int), typeof(Tree), typeof(EconomyParameterData).MakeByRefType() });

        internal static Preview Read(World world, Entity[] edges, IReadOnlyList<RoadEdgeCommands.Draft> drafts,
            Entity[] nodes, ICollection<Entity> originalNodes, Entity[] path, Func<bool> runCost, out BodyCost? body)
        {
            body = null;
            var entities = world.EntityManager;
            if (world.GetExistingSystemManaged<CitySystem>() is not { } city || !entities.Exists(city.City) ||
                !entities.TryGetComponent<PlayerMoney>(city.City, out var money) ||
                world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation)
                return Unavailable("QUOTE_SOURCE_UNAVAILABLE");
            if (money.m_Unlimited) return Unavailable("QUOTE_UNLIMITED_MONEY");
            uint frame = simulation.frameIndex;

            bool ordinaryGround = IsOrdinaryGround(entities, drafts, nodes);
            var checkedPrefabs = new HashSet<Entity>();
            var checkedCompositions = ordinaryGround ? new HashSet<Entity>() : null;
            var checkedObjects = ordinaryGround ? new HashSet<Entity>() : null;
            foreach (var node in nodes)
                if (!NoNewAttachments(entities, node, checkedPrefabs, ordinaryGround)) return AttachmentCostUnknown();
            foreach (var original in originalNodes)
                if (!NoExistingAttachments(entities, original)) return AttachmentCostUnknown();

            EconomyParameterData? economy = null;
            for (int i = 0; i < edges.Length; i++)
            {
                var draft = drafts[i];
                if (draft.OutsideConnection) return Unavailable("QUOTE_INPUT_UNSUPPORTED");
                var candidate = edges[i];
                if (!NoNewAttachments(entities, candidate, checkedPrefabs, ordinaryGround)) return AttachmentCostUnknown();
                var composition = entities.GetComponentData<Composition>(candidate);
                if (!CheckComposition(composition.m_Edge, node: false) || !CheckComposition(composition.m_StartNode, node: true) ||
                    !CheckComposition(composition.m_EndNode, node: true)) return AttachmentCostUnknown();
                var temp = entities.GetComponentData<Temp>(candidate);
                if ((temp.m_Flags & Unsupported) != 0 || temp.m_Original != draft.Temp!.Value.m_Original)
                    return Unavailable("QUOTE_INPUT_UNSUPPORTED");
                var split = draft.SplitOriginal;
                if (split != Entity.Null)
                {
                    // CostSystem leaves the value and charge at zero for an
                    // Essential-only split piece, which has no Temp.Original.
                    if (!RoadEdgeCommands.IsSplitPiece(temp)) return Unavailable("QUOTE_INPUT_UNSUPPORTED");
                    if (!NoExistingAttachments(entities, split)) return AttachmentCostUnknown();
                    continue;
                }
                Entity original = temp.m_Original;
                if (original == Entity.Null)
                {
                    if (!RoadEdgeCommands.IsEssentialNewEdge(temp)) return Unavailable("QUOTE_INPUT_UNSUPPORTED");
                }
                else if (!NoExistingAttachments(entities, original)) return AttachmentCostUnknown();

                if ((temp.m_Flags & TempFlags.Essential) == 0 || (temp.m_Flags & Priced) == 0) continue;
                if (!NativeRoadBodyCost.HasSafeAmount(entities, candidate) ||
                    original != Entity.Null && !NativeRoadBodyCost.HasSafeAmount(entities, original))
                    return Unavailable("QUOTE_VALUE_UNCONFIRMED");
                if (original != Entity.Null && entities.TryGetComponent<Recent>(original, out var history))
                {
                    if (!economy.HasValue)
                    {
                        using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<EconomyParameterData>());
                        if (source.CalculateEntityCount() != 1) return Unavailable("QUOTE_SOURCE_UNAVAILABLE");
                        var singleton = source.GetSingletonEntity();
                        economy = entities.GetComponentData<EconomyParameterData>(singleton);
                    }
                    if (!SafeRefund(history, economy.Value))
                        return Unavailable("QUOTE_VALUE_UNCONFIRMED");
                }
            }

            if (!runCost() || simulation.frameIndex != frame) return Unavailable("QUOTE_VALUE_UNCONFIRMED");
            body = NativeRoadBodyCost.Read(entities, path, priced: true) as BodyCost;
            if (body == null) return Unavailable("QUOTE_BODY_UNAVAILABLE");
            foreach (var node in nodes)
            {
                var temp = entities.GetComponentData<Temp>(node);
                if (temp.m_Value != 0 || temp.m_Cost != 0) return AttachmentCostUnknown();
            }
            long debits = body.Subtotal, credits = 0;
            var related = new List<Related>();
            HashSet<Entity>? reportedSplits = null;
            for (int i = 0; i < edges.Length; i++)
            {
                var original = drafts[i].OriginalEdge;
                if (original == Entity.Null) continue;
                var temp = entities.GetComponentData<Temp>(edges[i]);
                int amount = temp.m_Cost;
                if (drafts[i].SplitOriginal != Entity.Null)
                {
                    if (temp.m_Value != 0 || amount != 0) return Unavailable("QUOTE_VALUE_UNCONFIRMED");
                    if (!(reportedSplits ??= new HashSet<Entity>()).Add(original)) continue;
                }
                if (temp.m_Value < 0 || amount > temp.m_Value) return Unavailable("QUOTE_VALUE_UNCONFIRMED");
                if (amount >= 0) debits += amount;
                else credits -= (long)amount;
                related.Add(new Related { Edge = new() { Index = original.Index, Version = original.Version }, Amount = amount });
            }
            if (debits > int.MaxValue || credits > int.MaxValue) return Unavailable("QUOTE_VALUE_UNCONFIRMED");
            long total = debits - credits;
            related.Sort((a, b) => a.Edge.Index.CompareTo(b.Edge.Index));
            return new Observed {
                Kind = "observed", NetAmount = total, Treasury = money.money, Covered = Math.Max(0, money.money) >= total,
                SimulationFrame = frame, Related = related,
            };

            bool CheckComposition(Entity composition, bool node) => checkedCompositions == null
                ? !HasRows<NetCompositionObject>(entities, composition)
                : !checkedCompositions.Add(composition) || ConfirmUnchargedSecondaryObjects(entities, composition, node, checkedObjects!);
        }

        private static bool IsOrdinaryGround(EntityManager entities, IReadOnlyList<RoadEdgeCommands.Draft> drafts, Entity[] nodes)
        {
            bool? splitQualified = null;
            foreach (var draft in drafts)
            {
                if (draft.SplitOriginal != Entity.Null && (splitQualified ??= RoadEdgeCommands.IsSinglePrefabSplit(drafts)) == false ||
                    draft.OutsideConnection || draft.Owner.HasValue || draft.Upgrade.HasValue ||
                    draft.Elevation is { } edgeElevation && !edgeElevation.m_Elevation.Equals(default(float2)))
                    return false;
                if (draft.OriginalEdge != Entity.Null &&
                    (!entities.TryGetComponent<PrefabRef>(draft.OriginalEdge, out var existing) || existing.m_Prefab != draft.Prefab ||
                     entities.TryGetComponent<Elevation>(draft.OriginalEdge, out var height) && !height.m_Elevation.Equals(default(float2))))
                    return false;
            }
            foreach (var node in nodes)
                if (entities.HasComponent<Game.Net.OutsideConnection>(node) ||
                    entities.TryGetComponent<Elevation>(node, out var height) && !height.m_Elevation.Equals(default(float2))) return false;
            return true;
        }

        private static bool ConfirmUnchargedSecondaryObjects(EntityManager entities, Entity composition, bool node, HashSet<Entity> checkedObjects)
        {
            if (entities.TryGetBuffer<NetCompositionObject>(composition, true, out var objects))
            {
                if (objects.Length > 256) return false;
                foreach (var row in objects) if (!Uncharged(row.m_Prefab)) return false;
            }
            // Node compositions store crosswalk definitions. Their approach
            // lanes and corresponding utility objects are checked at the edges.
            if (!entities.TryGetBuffer<NetCompositionLane>(composition, true, out var lanes)) return node;
            if (lanes.Length > 256) return false;
            foreach (var row in lanes)
            {
                if (entities.TryGetComponent<TrackLaneData>(row.m_Lane, out var track) &&
                    track.m_EndObjectPrefab != Entity.Null && !Uncharged(track.m_EndObjectPrefab)) return false;
                if (!CheckUtility(row.m_Lane, out var utility)) return false;
                if (utility.m_LocalConnectionPrefab != Entity.Null && !CheckUtility(utility.m_LocalConnectionPrefab, out _) ||
                    utility.m_LocalConnectionPrefab2 != Entity.Null && !CheckUtility(utility.m_LocalConnectionPrefab2, out _)) return false;
            }
            return true;

            bool CheckUtility(Entity lane, out UtilityLaneData data) =>
                !entities.TryGetComponent(lane, out data) || data.m_NodeObjectPrefab == Entity.Null || Uncharged(data.m_NodeObjectPrefab);

            bool Uncharged(Entity prefab)
            {
                if (!checkedObjects.Add(prefab)) return true;
                if (!UnchargedObject(entities, prefab)) return false;
                if (!entities.HasComponent<PlaceholderObjectData>(prefab)) return true;
                if (!entities.TryGetBuffer<PlaceholderObjectElement>(prefab, true, out var variants) || variants.Length > 512)
                    return false;
                foreach (var variant in variants)
                    if (entities.HasComponent<PlaceholderObjectData>(variant.m_Object) || !UnchargedObject(entities, variant.m_Object))
                        return false;
                return true;
            }
        }

        private static bool UnchargedObject(EntityManager entities, Entity prefab) =>
            NativePlacementAssets.IsRegisteredEntity(entities, prefab) &&
            (!entities.TryGetComponent<PlaceableObjectData>(prefab, out var price) || price.m_ConstructionCost == 0) &&
            !HasRows<Game.Prefabs.SubObject>(entities, prefab) && !HasRows<Game.Prefabs.SubNet>(entities, prefab) &&
            !HasRows<Game.Prefabs.SubArea>(entities, prefab) && !HasRows<SubReplacement>(entities, prefab);

        private static bool SafeRefund(Recent history, EconomyParameterData economy)
        {
            var range = economy.m_RoadRefundTimeRange;
            var percentages = economy.m_RoadRefundPercentage;
            return history.m_ModificationCost >= 0 && math.all(math.isfinite(range)) &&
                math.all(range >= 0f) && math.all(range <= float.MaxValue / 262144f) &&
                math.all(percentages >= 0f) && math.all(percentages <= 1f);
        }

        internal readonly struct ZoningPrice
        {
            internal ZoningPrice(int amount, int value, uint frame, Recent? before, Recent? after)
            {
                Amount = amount;
                Value = value;
                Frame = frame;
                Before = before;
                After = after;
            }

            internal readonly int Amount, Value;
            internal readonly uint Frame;
            internal readonly Recent? Before, After;
            internal bool WritesRecent => Amount != 0 && (Before.HasValue || After.HasValue);
        }

        internal static string? ReadZoningPrice(World world, Entity original, Entity candidate, out int? amount, out ZoningPrice price)
        {
            amount = null;
            price = default;
            var entities = world.EntityManager;
            if (!CostPathQualified() || !NativeRoadBodyCost.TryReadAmount(entities, original, out int oldCost) ||
                !NativeRoadBodyCost.TryReadAmount(entities, candidate, out int newCost)) return "ZONING_COST_UNAVAILABLE";

            // Owned objects are preserved, so they contribute equally on both
            // sides of the stock price calculation. No temporary owners are needed.
            bool hasRecent = entities.TryGetComponent<Recent>(original, out var recent);
            int cost = NetUtils.GetUpgradeCost(newCost, oldCost);
            if (newCost == oldCost || cost == 0 && !hasRecent)
            {
                amount = 0;
                return null;
            }

            if (world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation) return "ZONING_COST_UNAVAILABLE";
            using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<EconomyParameterData>());
            if (source.CalculateEntityCount() != 1) return "ZONING_COST_UNAVAILABLE";
            var economy = source.GetSingleton<EconomyParameterData>();
            uint frame = simulation.frameIndex;
            if (newCost < oldCost)
            {
                if (!SafeRefund(recent, economy)) return "ZONING_COST_UNAVAILABLE";
                cost = NetUtils.GetUpgradeCost(newCost, oldCost, recent, frame, economy);
                if (cost > 0 || cost < -(oldCost - newCost)) return "ZONING_COST_UNAVAILABLE";
            }
            amount = cost;
            if (cost == 0) return null;

            Recent? before = hasRecent ? recent : null;
            if (!TryValueWithRetainedObjects(entities, original, oldCost, newCost, economy, out int value) ||
                !TryRoadRecent(cost, value, before, frame, economy, out var after))
                return "ZONING_SETTLEMENT_UNAVAILABLE";
            price = new ZoningPrice(cost, value, frame, before, after);
            return null;
        }

        private static bool TryValueWithRetainedObjects(EntityManager entities, Entity original, int oldCost, int newCost,
            EconomyParameterData economy, out int value)
        {
            value = newCost;
            if (!entities.TryGetBuffer<Game.Objects.SubObject>(original, true, out var rows)) return true;
            if (rows.Length > 256) return false;
            bool treeCostQualified = false;
            long attached = 0;
            foreach (var row in rows)
            {
                var child = row.m_SubObject;
                if (!entities.TryGetComponent<Game.Common.Owner>(child, out var owner) || owner.m_Owner != original) continue;
                if (!entities.TryGetComponent<PrefabRef>(child, out var prefab) || !entities.Exists(prefab.m_Prefab)) return false;
                if (!entities.TryGetComponent<PlaceableObjectData>(prefab.m_Prefab, out var data)) continue;
                if (data.m_ConstructionCost > int.MaxValue) return false;
                int cost = (int)data.m_ConstructionCost;
                if (entities.TryGetComponent<Tree>(child, out var tree))
                {
                    if (!treeCostQualified)
                    {
                        if (TreeCost == null || !DefinitionProducerPatchProbe.ObserveMethods(new MethodBase[] { TreeCost }, true,
                            "ROAD_ZONING_TREE_COST", allowMissingHarmony: true).Qualified) return false;
                        treeCostQualified = true;
                    }
                    var multipliers = economy.m_TreeCostMultipliers;
                    if (math.any(multipliers < 0) || (long)cost * math.cmax(multipliers) > int.MaxValue) return false;
                    cost = ObjectUtils.GetContructionCost(cost, tree, in economy);
                }
                attached += cost;
                if (attached + Math.Max(oldCost, newCost) > int.MaxValue) return false;
            }
            value += (int)attached;
            return true;
        }

        internal static bool TryRoadRecent(int cost, int value, Recent? before, uint frame,
            EconomyParameterData economy, out Recent? after)
        {
            after = null;
            if (cost == 0) return true;
            long next = cost;
            if (before is { } prior)
            {
                if (!SafeRefund(prior, economy)) return false;
                int oldRefund = NetUtils.GetRefundAmount(prior, frame, economy);
                prior.m_ModificationFrame = frame;
                int newRefund = NetUtils.GetRefundAmount(prior, frame, economy);
                if (oldRefund < 0 || oldRefund > prior.m_ModificationCost ||
                    newRefund < 0 || newRefund > prior.m_ModificationCost) return false;
                next += prior.m_ModificationCost;
                if (next > int.MaxValue) return false;
                next += oldRefund;
                if (next > int.MaxValue || next - newRefund < int.MinValue) return false;
                next = Math.Min(value, next - newRefund);
            }
            if (next > 0) after = new Recent { m_ModificationFrame = frame, m_ModificationCost = (int)next };
            return true;
        }

        internal static string? VerifyPreparedCost(RoadCandidateGraph graph, RoadDefinitionResultV17Observed observation, out int cost)
        {
            cost = 0;
            if (observation.Split is not RoadDefinitionResultV17ObservedSplitObserved {
                Nodes: RoadDefinitionResultV17ObservedSplitObservedNodesObserved {
                    Edges: RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObserved {
                        Composition: RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObserved {
                            RoadBodyCost: BodyCost body, ConstructionQuote: Observed quote,
                        },
                    },
                },
            } || body.Parts.Count != graph.Path.Count)
                return "ROAD_COST_QUOTE_UNCONFIRMED";

            var entities = graph.World.EntityManager;
            foreach (var node in graph.Nodes)
            {
                var temp = entities.GetComponentData<Temp>(node);
                if (temp.m_Value != 0 || temp.m_Cost != 0) return "ROAD_COST_QUOTE_CHANGED";
            }
            var total = new ConstructionPaymentSystem.SignedCost();
            for (int i = 0; i < graph.Path.Count; i++)
            {
                var temp = entities.GetComponentData<Temp>(graph.Path[i]);
                if (!RoadEdgeCommands.IsEssentialNewEdge(temp) || temp.m_Cost < 0 ||
                    temp.m_Value != temp.m_Cost || temp.m_Cost != body.Parts[i] || !total.TryAdd(temp))
                    return "ROAD_COST_QUOTE_CHANGED";
            }
            if (total.Net != body.Subtotal || !MatchRelatedCosts(graph, quote.Related, ref total) || total.Net != quote.NetAmount)
                return "ROAD_COST_QUOTE_CHANGED";
            if (total.Net < 0) return "ROAD_NET_CREDIT_UNSUPPORTED";
            if (graph.World.GetExistingSystemManaged<CitySystem>() is not { } city || !entities.Exists(city.City) ||
                !entities.TryGetComponent<PlayerMoney>(city.City, out var money) || money.m_Unlimited)
                return "ROAD_COST_FUNDS_UNCONFIRMED";
            if (Math.Max(0, money.money) < total.Net) return "ROAD_FUNDS_INSUFFICIENT";
            cost = total.Net;
            return null;
        }

        private static bool MatchRelatedCosts(RoadCandidateGraph graph, IReadOnlyList<Related> quoted, ref ConstructionPaymentSystem.SignedCost total)
        {
            if (graph.Edges.Count == graph.Path.Count) return quoted.Count == 0;
            var entities = graph.World.EntityManager;
            // The new path already contributes its ordered per-piece amounts.
            // Related rows are keyed to published entities, never to spatial proximity.
            var outstanding = quoted.Count == 0 ? null : new Dictionary<Entity, long>(quoted.Count);
            foreach (var row in quoted)
            {
                var source = new Entity { Index = checked((int)row.Edge.Index), Version = checked((int)row.Edge.Version) };
                if (outstanding!.ContainsKey(source)) return false;
                outstanding.Add(source, row.Amount);
            }
            Dictionary<Entity, int>? splitParts = null;
            for (int i = 0; i < graph.Edges.Count; i++)
            {
                var draft = graph.Drafts[i];
                var original = draft.OriginalEdge;
                if (original == Entity.Null) continue;
                if (outstanding == null || !outstanding.TryGetValue(original, out long amount) ||
                    !NativeEntityRead.Published(entities, original) || !entities.TryGetComponent<Temp>(graph.Edges[i], out var current) ||
                    (current.m_Flags & Unsupported) != 0 ||
                    current.m_Cost != amount || current.m_Value < 0 || current.m_Cost > current.m_Value)
                    return false;
                if (draft.Replacement is { } split)
                {
                    if (amount != 0 || current.m_Value != 0 || !RoadEdgeCommands.IsSplitPiece(current) || split.Part is < 0 or > 1)
                        return false;
                    splitParts ??= new Dictionary<Entity, int>();
                    splitParts.TryGetValue(original, out int seen);
                    int part = 1 << split.Part;
                    if ((seen & part) != 0) return false;
                    if ((seen | part) != 3) { splitParts[original] = part; continue; }
                    splitParts.Remove(original);
                }
                else if (current.m_Original != original || splitParts?.ContainsKey(original) == true) return false;
                if (!total.TryAdd(current)) return false;
                outstanding.Remove(original);
            }
            return outstanding == null || outstanding.Count == 0;
        }

        internal static bool CostPathQualified()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var cost = typeof(Game.Net.CostSystem);
            var update = cost.GetMethod("OnUpdate", flags);
            var job = cost.GetNestedType("CalculateCostJob", BindingFlags.NonPublic);
            if (!NativeConstructionBuild.NetCost || update == null || job == null || Upgrade == null ||
                UpgradeWithRefund == null || Refund == null || NativeRoadBodyCost.ConstructionCost == null) return false;
            var methods = new List<MethodBase>(job.GetMethods(flags)) { update, Upgrade, UpgradeWithRefund, Refund, NativeRoadBodyCost.ConstructionCost };
            return DefinitionProducerPatchProbe.ObserveMethods(methods.ToArray(), true,
                "ROAD_QUOTE_COST", allowMissingHarmony: true).Qualified;
        }

        internal readonly struct AttachedCost
        {
            internal readonly long Net, Debits, NewSegments;
            internal readonly List<Related>? RelatedRoads;
            internal AttachedCost(long net, long debits, long newSegments, List<Related>? relatedRoads)
            { Net = net; Debits = debits; NewSegments = newSegments; RelatedRoads = relatedRoads; }
        }

        internal static bool ConfirmOwnedPointCost(EntityManager entities, Entity node, Func<bool> runCost)
        {
            if (!NativeConstructionBuild.DirectObjectGeneration || !entities.HasComponent<Standalone>(node) ||
                entities.HasComponent<Game.Net.OutsideConnection>(node) ||
                !entities.TryGetBuffer<ConnectedEdge>(node, true, out var edges) || edges.Length != 0 ||
                !entities.TryGetComponent<PrefabRef>(node, out var source) ||
                !NativePlacementAssets.IsRegisteredEntity(entities, source.m_Prefab) ||
                HasRows<Game.Prefabs.SubNet>(entities, source.m_Prefab) || HasRows<Game.Prefabs.SubArea>(entities, source.m_Prefab) ||
                HasRows<SubReplacement>(entities, source.m_Prefab) ||
                !entities.TryGetComponent<Temp>(node, out var temp) || temp.m_Original != Entity.Null ||
                temp.m_Flags != (TempFlags.Create | TempFlags.IsLast)) return false;

            if (entities.TryGetBuffer<Game.Prefabs.SubObject>(source.m_Prefab, true, out var objects))
            {
                if (objects.Length > 64) return false;
                // The stock point has no course, connected edges or outside connection.
                const SubObjectFlags absent = SubObjectFlags.CoursePlacement | SubObjectFlags.EdgePlacement |
                    SubObjectFlags.RequireOutsideConnection;
                foreach (var row in objects)
                    if ((row.m_Flags & absent) == 0) return false;
            }
            if (!runCost()) return false;
            temp = entities.GetComponentData<Temp>(node);
            return temp.m_Cost == 0 && temp.m_Value == 0;
        }

        internal static AttachedCost? ReadAttachedCost(World world, Entity[] nodes, Entity[] edges, Func<bool> runCost,
            Dictionary<Entity, Entity>? originalNodes = null)
        {
            var entities = world.EntityManager;
            var checkedPrefabs = new HashSet<Entity>();
            foreach (var node in nodes)
            {
                if (NewCostMember(node)) continue;
                if (originalNodes == null || !entities.TryGetComponent<Temp>(node, out var temp) ||
                    (temp.m_Flags & Unsupported) != 0 || !originalNodes.TryGetValue(temp.m_Original, out var copy) || copy != node ||
                    !NoExistingAttachments(entities, temp.m_Original) || !NoNewAttachments(entities, node, checkedPrefabs)) return null;
            }
            EconomyParameterData? economy = null;
            foreach (var edge in edges)
            {
                if (!entities.TryGetComponent<Temp>(edge, out var temp) || !entities.TryGetComponent<Composition>(edge, out var composition) ||
                    HasRows<NetCompositionObject>(entities, composition.m_Edge) ||
                    HasRows<NetCompositionObject>(entities, composition.m_StartNode) ||
                    HasRows<NetCompositionObject>(entities, composition.m_EndNode)) return null;
                if (temp.m_Original == Entity.Null)
                {
                    if (!NewCostMember(edge)) return null;
                }
                else if (originalNodes == null || (temp.m_Flags & Unsupported) != 0 ||
                    !NoExistingAttachments(entities, temp.m_Original, allowConnectedNodes: true) ||
                    !NoNewAttachments(entities, edge, checkedPrefabs)) return null;

                // The stock job prices only essential members with a priced change.
                if ((temp.m_Flags & TempFlags.Essential) == 0 || (temp.m_Flags & Priced) == 0) continue;
                if (!SafeBody(edge, composition)) return null;
                if (temp.m_Original == Entity.Null) continue;
                if (!entities.TryGetComponent<Composition>(temp.m_Original, out var originalComposition) ||
                    !SafeBody(temp.m_Original, originalComposition)) return null;
                if (!entities.TryGetComponent<Recent>(temp.m_Original, out var recent)) continue;
                if (!economy.HasValue)
                {
                    using var source = entities.CreateEntityQuery(ComponentType.ReadOnly<EconomyParameterData>());
                    if (source.CalculateEntityCount() != 1) return null;
                    economy = source.GetSingleton<EconomyParameterData>();
                }
                if (!SafeRefund(recent, economy.Value)) return null;
            }
            if (!runCost()) return null;
            foreach (var node in nodes)
            {
                var temp = entities.GetComponentData<Temp>(node);
                if (temp.m_Cost != 0 || temp.m_Value != 0) return null;
            }
            long fresh = 0;
            var total = new ConstructionPaymentSystem.SignedCost();
            var related = originalNodes != null ? new List<Related>() : null;
            foreach (var edge in edges)
            {
                var temp = entities.GetComponentData<Temp>(edge);
                if (temp.m_Original == Entity.Null)
                {
                    if (temp.m_Cost < 0 || temp.m_Cost != temp.m_Value) return null;
                    fresh += temp.m_Cost;
                }
                else
                {
                    if (related == null || temp.m_Value < 0 || temp.m_Cost > temp.m_Value ||
                        ((temp.m_Flags & TempFlags.Essential) == 0 || (temp.m_Flags & Priced) == 0) &&
                            (temp.m_Cost != 0 || temp.m_Value != 0)) return null;
                    related.Add(new Related { Edge = new() { Index = temp.m_Original.Index, Version = temp.m_Original.Version }, Amount = temp.m_Cost });
                }
                if (!total.TryAdd(temp)) return null;
            }
            related?.Sort((a, b) => a.Edge.Index.CompareTo(b.Edge.Index));
            return new AttachedCost(total.Net, total.Debits, fresh, related);

            bool NewCostMember(Entity entity) => entities.TryGetComponent<Temp>(entity, out var temp) &&
                RoadEdgeCommands.IsFreshAttachedTemp(temp) && (temp.m_Flags & Unsupported) == 0 &&
                NoNewAttachments(entities, entity, checkedPrefabs);

            bool SafeBody(Entity entity, Composition composition) =>
                !entities.HasComponent<PlaceableNetComposition>(composition.m_Edge) || NativeRoadBodyCost.HasSafeAmount(entities, entity);
        }

        private static bool NoNewAttachments(EntityManager entities, Entity candidate, HashSet<Entity> checkedPrefabs, bool ordinaryGround = false)
        {
            var prefab = entities.GetComponentData<PrefabRef>(candidate).m_Prefab;
            if (checkedPrefabs.Contains(prefab)) return true;
            if (!NativePlacementAssets.IsRegisteredEntity(entities, prefab) ||
                HasRows<Game.Prefabs.SubNet>(entities, prefab) || HasRows<Game.Prefabs.SubArea>(entities, prefab) ||
                ordinaryGround && HasRows<SubReplacement>(entities, prefab)) return false;
            if (entities.TryGetBuffer<Game.Prefabs.SubObject>(prefab, true, out var rows) && rows.Length != 0)
            {
                if (!ordinaryGround || rows.Length > 64 || !entities.TryGetComponent<NetGeometryData>(prefab, out var geometry)) return false;
                bool cannotBeElevated = math.isfinite(geometry.m_ElevationLimit) && geometry.m_ElevationLimit > 0f &&
                    (geometry.m_Flags & Game.Net.GeometryFlags.RequireElevated) == 0;
                foreach (var row in rows)
                    if ((row.m_Flags & SubObjectFlags.RequireOutsideConnection) == 0 &&
                        (!cannotBeElevated || (row.m_Flags & SubObjectFlags.RequireElevated) == 0)) return false;
            }
            checkedPrefabs.Add(prefab);
            return true;
        }

        private static bool NoExistingAttachments(EntityManager entities, Entity original, bool allowConnectedNodes = false) =>
            NativeEntityRead.Published(entities, original) && !RoadGeometrySystem.HasUncopiedConnections(entities, original) &&
            !HasRows<Game.Areas.SubArea>(entities, original) && (allowConnectedNodes || !HasRows<ConnectedNode>(entities, original));

        private static bool HasRows<T>(EntityManager entities, Entity entity) where T : unmanaged, IBufferElementData =>
            entities.TryGetBuffer<T>(entity, true, out var rows) && rows.Length != 0;

        private static Missing AttachmentCostUnknown() => Unavailable("QUOTE_ATTACHMENT_COST_UNCONFIRMED");
        internal static Missing Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
