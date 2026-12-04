using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using JointLanes = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedLaneValidationObserved;
using JointLaneCandidate = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedLaneValidationObservedConnectionsItemEndpointCandidate;
using JointObserved = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObserved;
using LinkedConnections = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnections;
using UpgradeQuote = SkylinesLink.Contracts.BuildingUpgradeDefinitionResultV13ObservedConstructionQuoteObserved;

namespace SkylinesLink.Application.Buildings
{
    public sealed class PlacementDefinitionReadBroker : ScopedReadBroker<PlacementDefinitionReadBroker.Query, PlacementDefinitionReadBroker.Sample>
    {
        public PlacementDefinitionReadBroker(WorldContextTracker context) : base(context, null) { }

        public ReadLease Capture(BuildingDefinitionQueryV4 query) => Request(new Query(query, null));
        public ReadLease Capture(RoadDefinitionQueryV14 query) => Request(new Query(null, query));
        public ReadLease Capture(BuildingRelocationQueryV2 query) => Request(new Query(null, null, query));
        public ReadLease Capture(BuildingUpgradeDefinitionQueryV5 query) => Request(new Query(null, null, upgrade: query));

        public static bool ValidQuery(BuildingDefinitionQueryV4 query) =>
            (query.Asset.Index != 0 || query.Asset.Version != 0) &&
            ValidGeneration(query.Scope.Generation);
        public static bool ValidQuery(BuildingRelocationQueryV2 query) => ValidGeneration(query.Scope.Generation);
        public static bool ValidQuery(BuildingUpgradeDefinitionQueryV5 query) => ValidGeneration(query.Scope.Generation);
        public static bool IncludesCost(BuildingUpgradeDefinitionQueryV5 query) => query.IncludeCost.HasValue && query.IncludeCost.Value;
        public static bool IncludesObjectSite(BuildingUpgradeDefinitionQueryV5 query) => query.IncludeObjectSite.HasValue && query.IncludeObjectSite.Value;
        public static bool IncludesAreaValidation(BuildingUpgradeDefinitionQueryV5 query) => query.IncludeAreaValidation.HasValue && query.IncludeAreaValidation.Value;
        public static bool IncludesNetworkValidation(BuildingUpgradeDefinitionQueryV5 query) => query.IncludeNetworkValidation.HasValue && query.IncludeNetworkValidation.Value;
        public static bool IncludesQuote(BuildingUpgradeDefinitionQueryV5 query) => query.IncludeQuote.HasValue && query.IncludeQuote.Value;
        public static bool IncludesRootValidation(BuildingDefinitionQueryV4 query) =>
            query.IncludeRootValidation.HasValue && query.IncludeRootValidation.Value;
        public static bool IncludesRootValidation(BuildingRelocationQueryV2 query) =>
            query.IncludeRootValidation.HasValue && query.IncludeRootValidation.Value;
        public static bool IncludesAreaValidation(BuildingDefinitionQueryV4 query) =>
            query.IncludeAreaValidation.HasValue && query.IncludeAreaValidation.Value;
        public static bool IncludesNetworkValidation(BuildingDefinitionQueryV4 query) =>
            query.IncludeNetworkValidation.HasValue && query.IncludeNetworkValidation.Value;
        public static bool ValidQuery(RoadDefinitionQueryV14 query)
        {
            var (start, end) = RoadEndpoints(query);
            return (query.Asset.Index != 0 || query.Asset.Version != 0) && ValidGeneration(query.Scope.Generation) &&
                start.InsideEdge && end.InsideEdge && !start.Same(end);
        }

        public static (RoadEnd Start, RoadEnd End) RoadEndpoints(RoadDefinitionQueryV14 query)
        {
            RoadEnd start = query.Start switch
            {
                RoadDefinitionQueryV14StartGround ground => new RoadEnd(ground.X, ground.Z, elevationOffset: Offset(ground.ElevationOffset)),
                RoadDefinitionQueryV14StartNode node => new RoadEnd(0, 0, (int)node.Index, (int)node.Version),
                RoadDefinitionQueryV14StartEdge edge => new RoadEnd(0, 0, (int)edge.Index, (int)edge.Version, edge.CurvePosition),
                _ => throw new InvalidOperationException("Unsupported road endpoint.")
            };
            RoadEnd end = query.End switch
            {
                RoadDefinitionQueryV14EndGround ground => new RoadEnd(ground.X, ground.Z, elevationOffset: Offset(ground.ElevationOffset)),
                RoadDefinitionQueryV14EndNode node => new RoadEnd(0, 0, (int)node.Index, (int)node.Version),
                RoadDefinitionQueryV14EndEdge edge => new RoadEnd(0, 0, (int)edge.Index, (int)edge.Version, edge.CurvePosition),
                _ => throw new InvalidOperationException("Unsupported road endpoint.")
            };
            return (start, end);

            static double Offset(Optional<double> value) => value.HasValue ? value.Value : 0;
        }

        public static RoadDefinitionQueryV14TangentIntersection? Tangent(RoadDefinitionQueryV14 query) =>
            query.TangentIntersection.HasValue ? query.TangentIntersection.Value : null;

        public static bool IncludesCandidateVersion(RoadDefinitionQueryV14 query) =>
            query.IncludeCandidateVersion.HasValue && query.IncludeCandidateVersion.Value;
        public static bool IncludesEdgeValidation(RoadDefinitionQueryV14 query) =>
            IncludesCandidateVersion(query) || query.IncludeEdgeValidation.HasValue && query.IncludeEdgeValidation.Value;
        public static bool IncludesLanes(RoadDefinitionQueryV14 query) =>
            IncludesCandidateVersion(query) || query.IncludeLanes.HasValue && query.IncludeLanes.Value;
        public static bool IncludesGeometry(RoadDefinitionQueryV14 query) =>
            IncludesEdgeValidation(query) || IncludesLanes(query) || query.IncludeGeometry.HasValue && query.IncludeGeometry.Value;
        public static bool IncludesCost(RoadDefinitionQueryV14 query) =>
            IncludesCandidateVersion(query) || query.IncludeCost.HasValue && query.IncludeCost.Value;
        public static bool IncludesComposition(RoadDefinitionQueryV14 query) =>
            IncludesGeometry(query) || IncludesCost(query) || query.IncludeComposition.HasValue && query.IncludeComposition.Value;
        public static bool IncludesEdges(RoadDefinitionQueryV14 query) =>
            IncludesComposition(query) || query.IncludeEdges.HasValue && query.IncludeEdges.Value;
        public static bool IncludesNodes(RoadDefinitionQueryV14 query) =>
            IncludesEdges(query) || query.IncludeNodes.HasValue && query.IncludeNodes.Value;
        public static bool IncludesSplit(RoadDefinitionQueryV14 query) =>
            IncludesNodes(query) || query.IncludeSplit.HasValue && query.IncludeSplit.Value;

        public readonly struct RoadEnd
        {
            internal RoadEnd(double x, double z, int index = 0, int version = 0, double? curvePosition = null, double elevationOffset = 0)
            { X = x; Z = z; Index = index; Version = version; CurvePosition = curvePosition; ElevationOffset = (float)elevationOffset; }
            public double X { get; }
            public double Z { get; }
            public int Index { get; }
            public int Version { get; }
            public double? CurvePosition { get; }
            public float ElevationOffset { get; }
            public bool IsAttached => Index != 0;
            public bool IsEdge => CurvePosition.HasValue;
            internal bool InsideEdge => !IsEdge || (float)CurvePosition!.Value is > 0f and < 1f;
            internal bool Same(RoadEnd other) => X == other.X && Z == other.Z && Index == other.Index && Version == other.Version &&
                CurvePosition == other.CurvePosition;
            internal bool Matches(IReadOnlyList<double> point, long? index, long? version, double? curvePosition) =>
                IsAttached ? index == Index && version == Version && curvePosition == (float?)CurvePosition :
                    index == null && point.Count == 3 && point[0] == (float)X && point[2] == (float)Z;
        }
        private static bool ValidGeneration(string value) =>
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long generation) &&
            generation > 0 && value == generation.ToString(CultureInfo.InvariantCulture);

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeBuildingDefinitionResultV5(
            new BuildingDefinitionResultV5Unavailable { Kind = "unavailable", Reason = reason });
        public static JToken RoadUnavailableResult(string reason) => ContractCodec.EncodeRoadDefinitionResultV17(
            new RoadDefinitionResultV17Unavailable { Kind = "unavailable", Reason = reason });

        private protected override bool SameQuery(Query current, Query requested)
        {
            if (current.Instance != requested.Instance || current.Generation != requested.Generation) return false;
            if (current.Building is { } a && requested.Building is { } b)
                return a.Asset.Index == b.Asset.Index && a.Asset.Version == b.Asset.Version && a.Asset.NativeId == b.Asset.NativeId &&
                    a.Pose.X == b.Pose.X && a.Pose.Z == b.Pose.Z && a.Pose.HeadingDegrees == b.Pose.HeadingDegrees &&
                    IncludesRootValidation(a) == IncludesRootValidation(b) && IncludesAreaValidation(a) == IncludesAreaValidation(b) &&
                    IncludesNetworkValidation(a) == IncludesNetworkValidation(b);
            if (current.Relocation is { } m && requested.Relocation is { } n)
                return m.Building.Index == n.Building.Index && m.Building.Version == n.Building.Version &&
                    m.Pose.X == n.Pose.X && m.Pose.Z == n.Pose.Z && m.Pose.HeadingDegrees == n.Pose.HeadingDegrees &&
                    IncludesRootValidation(m) == IncludesRootValidation(n);
            if (current.Upgrade is { } aUpgrade && requested.Upgrade is { } bUpgrade)
                return aUpgrade.Building.Index == bUpgrade.Building.Index && aUpgrade.Building.Version == bUpgrade.Building.Version &&
                    aUpgrade.Slot == bUpgrade.Slot && aUpgrade.Upgrade.Index == bUpgrade.Upgrade.Index &&
                    aUpgrade.Upgrade.Version == bUpgrade.Upgrade.Version && aUpgrade.Upgrade.NativeId == bUpgrade.Upgrade.NativeId &&
                    IncludesCost(aUpgrade) == IncludesCost(bUpgrade) && IncludesObjectSite(aUpgrade) == IncludesObjectSite(bUpgrade) &&
                    IncludesAreaValidation(aUpgrade) == IncludesAreaValidation(bUpgrade) &&
                    IncludesNetworkValidation(aUpgrade) == IncludesNetworkValidation(bUpgrade) && IncludesQuote(aUpgrade) == IncludesQuote(bUpgrade);
            if (current.Road is not { } x || requested.Road is not { } y ||
                x.Asset.Index != y.Asset.Index || x.Asset.Version != y.Asset.Version || x.Asset.NativeId != y.Asset.NativeId)
                return false;
            var (aStart, aEnd) = RoadEndpoints(x);
            var (bStart, bEnd) = RoadEndpoints(y);
            var aTangent = Tangent(x);
            var bTangent = Tangent(y);
            return aStart.Same(bStart) && aEnd.Same(bEnd) && aStart.ElevationOffset == bStart.ElevationOffset &&
                aEnd.ElevationOffset == bEnd.ElevationOffset && aTangent?.X == bTangent?.X && aTangent?.Z == bTangent?.Z &&
                IncludesSplit(x) == IncludesSplit(y) && IncludesNodes(x) == IncludesNodes(y) &&
                IncludesEdges(x) == IncludesEdges(y) && IncludesComposition(x) == IncludesComposition(y) &&
                IncludesGeometry(x) == IncludesGeometry(y) && IncludesCost(x) == IncludesCost(y) &&
                IncludesEdgeValidation(x) == IncludesEdgeValidation(y) && IncludesLanes(x) == IncludesLanes(y) &&
                IncludesCandidateVersion(x) == IncludesCandidateVersion(y);
        }

        private protected override bool MatchesCapture(Query query, Sample capture) => query.MatchesScope(capture.Scope) &&
            (capture.Result switch
            {
                BuildingDefinitionResultV5Unavailable _ => query.Building != null,
                BuildingUpgradeDefinitionResultV13Unavailable _ => query.Upgrade != null,
                BuildingUpgradeDefinitionResultV13Observed u => query.Upgrade is { } target &&
                    u.Scope.InstanceId == query.Instance && u.Scope.Generation == query.Generation &&
                    u.Building.Index == target.Building.Index && u.Building.Version == target.Building.Version && u.Slot == target.Slot &&
                    u.Upgrade.Index == target.Upgrade.Index && u.Upgrade.Version == target.Upgrade.Version && u.Upgrade.NativeId == target.Upgrade.NativeId &&
                    u.NativeCost.HasValue == IncludesCost(target) && u.ObjectSite.HasValue == IncludesObjectSite(target) &&
                    u.AreaValidation.HasValue == IncludesAreaValidation(target) &&
                    u.NetworkValidation.HasValue == IncludesNetworkValidation(target) &&
                    u.ConstructionQuote.HasValue == IncludesQuote(target) &&
                    (!u.AreaValidation.HasValue || u.AreaValidation.Value is not BuildingUpgradeDefinitionResultV13ObservedAreaValidationObserved upgradeArea ||
                        MatchesUpgradeAreas(u.NewAreas, upgradeArea)) &&
                    (!u.NetworkValidation.HasValue || u.NetworkValidation.Value is not BuildingUpgradeDefinitionResultV13ObservedNetworkValidationObserved upgradeNetwork ||
                        MatchesUpgradeNetwork(u.NewNetworkCourses, upgradeNetwork)) &&
                    (!u.NetworkValidation.HasValue || u.NetworkValidation.Value is not BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnections connections ||
                        MatchesJointNetwork(u.NewNetworkCourses, u.NewAreas, connections)) &&
                    (!u.ConstructionQuote.HasValue || u.ConstructionQuote.Value is not BuildingUpgradeDefinitionResultV13ObservedConstructionQuoteObserved quote ||
                        MatchesUpgradeQuote(u, quote)) && MatchesUpgradeApplication(target, u),
                BuildingRelocationDefinitionV2Unavailable _ => query.Relocation != null,
                BuildingRelocationDefinitionV2Observed m => query.Relocation is { } original &&
                    m.Scope.InstanceId == query.Instance && m.Scope.Generation == query.Generation &&
                    m.Building.Index == original.Building.Index && m.Building.Version == original.Building.Version &&
                    m.Pose.X == original.Pose.X && m.Pose.Z == original.Pose.Z && m.Pose.HeadingDegrees == original.Pose.HeadingDegrees &&
                    m.RootValidation.HasValue == IncludesRootValidation(original) &&
                    m.To.Position.Count == 3 && m.To.Position[0] == (float)original.Pose.X && m.To.Position[2] == (float)original.Pose.Z,
                RoadDefinitionResultV17Unavailable _ => query.Road != null,
                BuildingDefinitionResultV5Observed b => query.Building is { } source &&
                    b.Scope.InstanceId == query.Instance && b.Scope.Generation == query.Generation &&
                    b.Asset.Index == source.Asset.Index && b.Asset.Version == source.Asset.Version &&
                    b.Asset.NativeId == source.Asset.NativeId && b.Pose.X == source.Pose.X &&
                    b.Pose.Z == source.Pose.Z && b.Pose.HeadingDegrees == source.Pose.HeadingDegrees &&
                    b.RootValidation.HasValue == IncludesRootValidation(source) && b.AreaValidation.HasValue == IncludesAreaValidation(source) &&
                    b.NetworkValidation.HasValue == IncludesNetworkValidation(source) &&
                    (!b.AreaValidation.HasValue || b.AreaValidation.Value is not BuildingDefinitionResultV5ObservedAreaValidationObserved area ||
                        MatchesAreaObservation(b.AreaDefinitions, b.AreaNodes, area)) &&
                    (!b.NetworkValidation.HasValue || b.NetworkValidation.Value is not BuildingDefinitionResultV5ObservedNetworkValidationObserved network ||
                        MatchesNetworkObservation(b.NetCourses, network)),
                RoadDefinitionResultV17Observed r => query.Road is { } road && MatchesRoadObservation(road, r),
                _ => false
            });

        private static bool MatchesAreaObservation(long definitions, long nodes, BuildingDefinitionResultV5ObservedAreaValidationObserved area)
        {
            if (definitions != area.AreasChecked || area.TrianglesChecked > Math.Max(0, nodes - 3 * definitions)) return false;
            foreach (var issue in area.Issues)
                if (!MatchesAreaIssue(definitions, issue.Area, issue.Role, issue.ExistingEntity.HasValue)) return false;
            return true;
        }

        private static bool MatchesUpgradeAreas(long definitions, BuildingUpgradeDefinitionResultV13ObservedAreaValidationObserved area)
        {
            if (definitions != area.AreasChecked || (definitions == 0 && area.TrianglesChecked != 0)) return false;
            foreach (var issue in area.Issues)
                if (!MatchesAreaIssue(definitions, issue.Area, issue.Role, issue.ExistingEntity.HasValue)) return false;
            return true;
        }

        private static bool MatchesAreaIssue(long definitions, long ordinal, string role, bool hasReference) =>
            ordinal >= 0 && ordinal < definitions && (role != "areaAgainstOwner" || !hasReference) &&
            (role != "existingAreaAgainstBuilding" || hasReference);

        private static bool MatchesNetworkObservation(long courses, BuildingDefinitionResultV5ObservedNetworkValidationObserved network)
        {
            if (!MatchesNetworkCoverage(courses, network.CoursesObserved, network.NodesObserved, network.SegmentsChecked)) return false;
            foreach (var issue in network.Issues)
                if (!MatchesNetworkIssue(network.SegmentsChecked, issue.Segment,
                    issue.Against.HasValue && issue.Against.Value is BuildingDefinitionResultV5ObservedNetworkValidationObservedIssuesItemAgainstCandidate candidate
                        ? candidate.Segment : (long?)null)) return false;
            return true;
        }

        private static bool MatchesJointNetwork(long courses, long areas,
            BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnections network)
        {
            if (network.CoursesObserved != courses) return false;
            if (!network.JointValidation.HasValue ||
                network.JointValidation.Value is not BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObserved joint)
                return true;
            if (joint.NewSegmentsChecked > courses || joint.ProposedAreasIncluded && areas == 0) return false;
            var roads = new HashSet<(long Index, long Version)>();
            foreach (var connection in network.Connections) roads.Add((connection.Road.Index, connection.Road.Version));
            if (roads.Count > joint.ExistingRoadsChecked) return false;
            foreach (var issue in joint.Issues)
            {
                var source = issue.Source as BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedIssuesItemSourceCandidate;
                var against = issue.Against.HasValue ? issue.Against.Value as
                    BuildingUpgradeDefinitionResultV13ObservedNetworkValidationExistingConnectionsJointValidationObservedIssuesItemAgainstCandidate : null;
                if (source != null && source.Part >= joint.NewSegmentsChecked ||
                    against != null && (against.Part >= joint.NewSegmentsChecked || against.Part == source?.Part)) return false;
            }
            if (!joint.LaneValidation.HasValue) return true;
            if (joint.Issues.Count != 0) return false;
            if (joint.LaneValidation.Value is not JointLanes lanes) return true;
            roads.Clear();
            foreach (var connection in network.Connections)
                if (connection.NativeReferenceRetained.HasValue && connection.NativeReferenceRetained.Value)
                    roads.Add((connection.Road.Index, connection.Road.Version));
            foreach (var lane in lanes.Connections)
                if (!roads.Contains((lane.Road.Index, lane.Road.Version)) ||
                    lane.Endpoint is JointLaneCandidate candidate && candidate.Part >= joint.NewSegmentsChecked) return false;
            return true;
        }

        private static bool MatchesUpgradeNetwork(long courses, BuildingUpgradeDefinitionResultV13ObservedNetworkValidationObserved network)
        {
            if (!MatchesNetworkCoverage(courses, network.CoursesObserved, network.NodesObserved, network.SegmentsChecked)) return false;
            foreach (var issue in network.Issues)
                if (!MatchesNetworkIssue(network.SegmentsChecked, issue.Segment,
                    issue.Against.HasValue && issue.Against.Value is BuildingUpgradeDefinitionResultV13ObservedNetworkValidationObservedIssuesItemAgainstCandidate candidate
                        ? candidate.Segment : (long?)null)) return false;
            return true;
        }

        private static bool MatchesNetworkCoverage(long courses, long observed, long nodes, long segments) =>
            courses == observed && segments <= courses && nodes <= courses * 2 &&
            nodes >= (segments != 0 ? 2 : courses > 0 ? 1 : 0);

        private static bool MatchesUpgradeQuote(BuildingUpgradeDefinitionResultV13Observed upgrade, UpgradeQuote quote) =>
            quote.TotalCost == quote.ObjectCost + quote.AreaCost + quote.NetworkCost &&
            quote.Covered == (Math.Max(0, quote.Treasury) >= quote.TotalCost) &&
            (upgrade.NewAreas != 0 || quote.AreaCost == 0) && (upgrade.NewNetworkCourses != 0 || quote.NetworkCost == 0) &&
            MatchesLinkedQuote(upgrade, quote) &&
            (!upgrade.NativeCost.HasValue ||
                upgrade.NativeCost.Value is BuildingUpgradeDefinitionResultV13ObservedNativeCostObserved cost &&
                quote.ObjectCost == cost.InitialObjectCost && quote.SimulationFrame == cost.SimulationFrame);

        private static bool MatchesLinkedQuote(BuildingUpgradeDefinitionResultV13Observed upgrade, UpgradeQuote quote)
        {
            if (!upgrade.NetworkValidation.HasValue || upgrade.NetworkValidation.Value is not LinkedConnections network)
                return !quote.LinkedNetwork.HasValue && quote.NetworkCost >= 0;
            if (!quote.LinkedNetwork.HasValue || !network.JointValidation.HasValue || network.JointValidation.Value is not JointObserved joint ||
                joint.Issues.Count != 0 || !joint.LaneValidation.HasValue || joint.LaneValidation.Value is not JointLanes ||
                (upgrade.NewAreas != 0 && !joint.ProposedAreasIncluded)) return false;
            var detail = quote.LinkedNetwork.Value;
            if (detail.ExistingRoads.Count != joint.ExistingRoadsChecked || joint.NewSegmentsChecked == 0 && detail.NewSegmentsCost != 0) return false;
            long debits = detail.NewSegmentsCost, credits = 0;
            var roads = new HashSet<(long Index, long Version)>();
            foreach (var line in detail.ExistingRoads)
            {
                if (!roads.Add((line.Road.Index, line.Road.Version))) return false;
                if (line.Amount >= 0) debits += line.Amount;
                else credits -= line.Amount;
            }
            bool anyRetained = false;
            foreach (var row in network.Connections)
            {
                if (!roads.Contains((row.Road.Index, row.Road.Version))) return false;
                anyRetained |= row.NativeReferenceRetained.HasValue && row.NativeReferenceRetained.Value;
            }
            return anyRetained && debits - credits == quote.NetworkCost && credits <= int.MaxValue &&
                debits + quote.ObjectCost + quote.AreaCost <= int.MaxValue;
        }

        private static bool MatchesUpgradeApplication(BuildingUpgradeDefinitionQueryV5 query, BuildingUpgradeDefinitionResultV13Observed upgrade)
        {
            if (!upgrade.ObjectApplication.HasValue) return true;
            bool network = upgrade.NewNetworkCourses != 0;
            bool areas = upgrade.NewAreas != 0;
            if (!IncludesObjectSite(query) || !IncludesQuote(query) || network && !IncludesNetworkValidation(query)) return false;
            var site = upgrade.ObjectSite.HasValue ? upgrade.ObjectSite.Value as BuildingUpgradeDefinitionResultV13ObservedObjectSiteObserved : null;
            return upgrade.ObjectApplication.Value switch {
                "prepared" => site?.Issues.Count == 0 && upgrade.ConstructionQuote.HasValue &&
                    upgrade.ConstructionQuote.Value is BuildingUpgradeDefinitionResultV13ObservedConstructionQuoteObserved quote &&
                    (!areas || quote.AreaCost == 0 && (!upgrade.AreaValidation.HasValue ||
                        upgrade.AreaValidation.Value is BuildingUpgradeDefinitionResultV13ObservedAreaValidationObserved {
                            Issues: { Count: 0 }, TrianglesChecked: > 0 })) &&
                    (!network || upgrade.NetworkValidation.HasValue &&
                        upgrade.NetworkValidation.Value is BuildingUpgradeDefinitionResultV13ObservedNetworkValidationObserved {
                            Issues: { Count: 0 }, SegmentsChecked: > 0 }),
                "site-blocked" => site?.Issues.Count > 0,
                "unavailable" => site == null || site.Issues.Count == 0,
                _ => false
            };
        }

        private static bool MatchesNetworkIssue(long count, long segment, long? against) =>
            segment >= 0 && segment < count && (against is not { } other || other >= 0 && other < count && other != segment);

        internal static bool MatchesRoadObservation(RoadDefinitionQueryV14 query, RoadDefinitionResultV17Observed result)
        {
            if (result.Scope.InstanceId != query.Scope.InstanceId || result.Scope.Generation != query.Scope.Generation ||
                result.Asset.Index != query.Asset.Index || result.Asset.Version != query.Asset.Version ||
                result.Asset.NativeId != query.Asset.NativeId) return false;
            var (start, end) = RoadEndpoints(query);
            var tangent = Tangent(query);
            return result.Curve.Count == 4 && MatchesRequestedStages(query, result.Split) &&
                start.ElevationOffset == result.StartElevationOffset && end.ElevationOffset == result.EndElevationOffset &&
                tangent?.X == result.TangentIntersection?.X && tangent?.Z == result.TangentIntersection?.Z &&
                start.Matches(result.Curve[0], result.StartAttachment?.Index, result.StartAttachment?.Version, result.StartAttachment?.CurvePosition) &&
                end.Matches(result.Curve[3], result.EndAttachment?.Index, result.EndAttachment?.Version, result.EndAttachment?.CurvePosition);
        }

        private static bool MatchesRequestedStages(RoadDefinitionQueryV14 query, RoadDefinitionResultV17ObservedSplit? result)
        {
            if (IncludesSplit(query) != (result != null)) return false;
            if (result is not RoadDefinitionResultV17ObservedSplitObserved split) return true;
            if (IncludesNodes(query) != (split.Nodes != null)) return false;
            if (split.Nodes is not RoadDefinitionResultV17ObservedSplitObservedNodesObserved nodes) return true;
            if (IncludesEdges(query) != (nodes.Edges != null)) return false;
            if (nodes.Edges is not RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObserved edges) return true;
            if (IncludesComposition(query) != (edges.Composition != null)) return false;
            if (edges.Composition is not RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObserved composition)
                return true;
            if (IncludesGeometry(query) != (composition.Geometry != null) ||
                IncludesCost(query) != (composition.RoadBodyCost != null) ||
                IncludesCost(query) != (composition.ConstructionQuote != null))
                return false;
            return composition.Geometry is not RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObserved geometry ||
                IncludesEdgeValidation(query) == (geometry.EdgeValidation != null) && IncludesLanes(query) == (geometry.LanePreview != null);
        }

        private protected override WorldContextSnapshot ScopeOf(Sample capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "observed";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);
        private protected override JToken Encode(Sample capture, CaptureWork work)
        {
            if (capture.Result is BuildingUpgradeDefinitionResultV13 upgrade)
                return ContractCodec.EncodeBuildingUpgradeDefinitionResultV13(upgrade);
            if (capture.Result is BuildingRelocationDefinitionV2 moved)
                return ContractCodec.EncodeBuildingRelocationDefinitionV2(moved);
            if (capture.Result is not RoadDefinitionResultV17 road)
                return ContractCodec.EncodeBuildingDefinitionResultV5((BuildingDefinitionResultV5)capture.Result);
            var result = ContractCodec.EncodeRoadDefinitionResultV17(road);
            if (road is RoadDefinitionResultV17Observed && work.Query.Road is { } query && IncludesCandidateVersion(query))
            {
                string? version = RoadCandidateVersion.Compute((JObject)result);
                result["candidateVersion"] = version == null ? JValue.CreateNull() : new JValue(version);
            }
            return result;
        }

        public readonly struct Query
        {
            internal Query(BuildingDefinitionQueryV4? building, RoadDefinitionQueryV14? road,
                BuildingRelocationQueryV2? relocation = null, BuildingUpgradeDefinitionQueryV5? upgrade = null)
            { Building = building; Road = road; Relocation = relocation; Upgrade = upgrade; }
            public BuildingDefinitionQueryV4? Building { get; }
            public RoadDefinitionQueryV14? Road { get; }
            public BuildingRelocationQueryV2? Relocation { get; }
            public BuildingUpgradeDefinitionQueryV5? Upgrade { get; }
            internal string Instance => Building?.Scope.InstanceId ?? Road?.Scope.InstanceId ?? Relocation?.Scope.InstanceId ?? Upgrade!.Scope.InstanceId;
            internal string Generation => Building?.Scope.Generation ?? Road?.Scope.Generation ?? Relocation?.Scope.Generation ?? Upgrade!.Scope.Generation;
            public bool MatchesScope(WorldContextSnapshot scope) =>
                Instance == scope.InstanceId && Generation == scope.Generation.ToString(CultureInfo.InvariantCulture);
        }

        public sealed class Sample
        {
            public Sample(WorldContextSnapshot scope, BuildingDefinitionResultV5 result) { Scope = scope; Result = result; }
            public Sample(WorldContextSnapshot scope, RoadDefinitionResultV17 result) { Scope = scope; Result = result; }
            public Sample(WorldContextSnapshot scope, BuildingRelocationDefinitionV2 result) { Scope = scope; Result = result; }
            public Sample(WorldContextSnapshot scope, BuildingUpgradeDefinitionResultV13 result) { Scope = scope; Result = result; }
            internal WorldContextSnapshot Scope { get; }
            internal object Result { get; }
        }
    }
}
