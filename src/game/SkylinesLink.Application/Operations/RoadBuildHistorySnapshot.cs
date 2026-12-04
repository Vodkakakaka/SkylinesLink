using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class RoadBuildHistorySnapshot
    {
        private readonly WorldContextSnapshot source;
        private readonly RoadBuildTarget target;
        private readonly RoadBuildFinished receipt;

        internal RoadBuildHistorySnapshot(RoadBuildRecord record)
            : this(record.TerminalSequence, new SubmissionKey(record.SubmissionKey.WriteContextId, record.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(record.SourceContext), new RoadBuildTarget(ReadQuery(record.Target.Query), record.Target.CandidateVersion),
                new RoadBuildFinished(record.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(record.Receipt.SubmissionKnowledge),
                    record.Receipt.ReasonCode, record.Receipt.Edges.Select(edge => new RoadBuiltEdge((int)edge.Index, (int)edge.Version)).ToArray(),
                    (int?)record.Receipt.Charge)) { }

        internal RoadBuildHistorySnapshot(RoadBuildRecordV2 record)
            : this(record.TerminalSequence, new SubmissionKey(record.SubmissionKey.WriteContextId, record.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(record.SourceContext), new RoadBuildTarget(ReadQuery(record.Target.Query), record.Target.CandidateVersion),
                new RoadBuildFinished(record.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(record.Receipt.SubmissionKnowledge),
                    record.Receipt.ReasonCode, record.Receipt.Edges.Select(edge => ReadEdge(edge.Index, edge.Version)).ToArray(), (int?)record.Receipt.Charge,
                    record.Receipt.Replacements.HasValue ? record.Receipt.Replacements.Value.Select(split => new RoadSplitEvidence(
                        ReadEdge(split.Original.Index, split.Original.Version), ((int)split.Junction.Index, (int)split.Junction.Version),
                        ReadEdge(split.Before.Index, split.Before.Version), ReadEdge(split.After.Index, split.After.Version))).ToArray() : null)) { }

        private RoadBuildHistorySnapshot(long terminalSequence, SubmissionKey key, WorldContextSnapshot source,
            RoadBuildTarget target, RoadBuildFinished receipt)
        {
            if (!target.MatchesScope(source) || !receipt.Matches(target))
                throw new ArgumentException("Road history does not match the submitted candidate.");
            TerminalSequence = terminalSequence; Key = key; this.source = source; this.target = target; this.receipt = receipt;
        }

        internal long TerminalSequence { get; }
        internal SubmissionKey Key { get; }
        internal string OperationId => receipt.OperationId;
        internal bool HasReplacements => receipt.Replacements.Count != 0;
        internal RoadBuildRecord ToContract() => Create(TerminalSequence, Key, source, target, receipt);
        internal RoadBuildRecordV2 ToContractV2() => new() {
            TerminalSequence = TerminalSequence, OperationId = receipt.OperationId,
            SubmissionKey = new OperationSubmissionKey { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(source), Target = WriteTarget(target), Receipt = WriteReceiptV2(receipt),
        };
        internal static RoadBuildHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (RoadBuildTarget)facts.Intent.Target, (RoadBuildFinished)facts.MutationFinal!);

        private static RoadBuildRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot scope,
            RoadBuildTarget command, RoadBuildFinished result) => new() {
                TerminalSequence = sequence, OperationId = result.OperationId,
                SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
                SourceContext = HistoryRecordSnapshot.WriteContext(scope), Target = WriteTarget(command), Receipt = WriteReceipt(result),
            };

        internal static RoadBuildRecordReceipt WriteReceipt(RoadBuildFinished result) => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(result.Submission), ReasonCode = result.ReasonCode, Charge = result.Charge,
            Edges = result.Edges.Select(edge => new RoadBuildRecordReceiptEdgesItem { Index = edge.Index, Version = edge.Version }).ToList(),
        };

        internal static RoadBuildReceiptV2 WriteReceiptV2(RoadBuildFinished result) => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(result.Submission), ReasonCode = result.ReasonCode, Charge = result.Charge,
            Edges = result.Edges.Select(edge => new RoadBuildReceiptV2EdgesItem { Index = edge.Index, Version = edge.Version }).ToList(),
            Replacements = result.Replacements.Count == 0 ? default : new Optional<List<RoadBuildReplacement>>(
                result.Replacements.Select(split => new RoadBuildReplacement {
                    Original = new() { Index = split.Original.Index, Version = split.Original.Version },
                    Before = new() { Index = split.Before.Index, Version = split.Before.Version },
                    After = new() { Index = split.After.Index, Version = split.After.Version },
                    Junction = new() { Index = split.Junction.Index, Version = split.Junction.Version },
                }).ToList()),
        };

        private static RoadBuiltEdge ReadEdge(long index, long version) => new(checked((int)index), checked((int)version));

        internal JArray WriteReplacementRows() => WriteReplacementRows(receipt);

        public static JArray WriteReplacementRows(RoadBuildFinished result)
        {
            return new JArray(result.Replacements.Select(split => new JObject {
                ["original"] = Reference(split.Original.Index, split.Original.Version),
                ["junction"] = Reference(split.Junction.Index, split.Junction.Version),
                ["before"] = Reference(split.Before.Index, split.Before.Version),
                ["after"] = Reference(split.After.Index, split.After.Version),
            }));

            static JObject Reference(int index, int version) => new() { ["index"] = index, ["version"] = version };
        }

        internal static RoadBuildRecordTarget WriteTarget(RoadBuildTarget target)
        {
            var query = target.ToQuery();
            return new RoadBuildRecordTarget { CandidateVersion = target.CandidateVersion, Query = new RoadBuildRecordQuery {
                Scope = new RoadBuildRecordQueryScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                Asset = new RoadBuildRecordQueryAsset { Index = query.Asset.Index, Version = query.Asset.Version, NativeId = query.Asset.NativeId },
                Start = query.Start switch {
                    RoadDefinitionQueryV14StartGround ground => new RoadBuildRecordQueryStartGround {
                        Kind = ground.Kind, X = ground.X, Z = ground.Z, ElevationOffset = ground.ElevationOffset.HasValue ? ground.ElevationOffset.Value : 0 },
                    RoadDefinitionQueryV14StartNode node => new RoadBuildRecordQueryStartNode { Kind = node.Kind, Index = node.Index, Version = node.Version },
                    RoadDefinitionQueryV14StartEdge edge => new RoadBuildRecordQueryStartEdge {
                        Kind = edge.Kind, Index = edge.Index, Version = edge.Version, CurvePosition = edge.CurvePosition },
                    _ => throw new ArgumentException("Unsupported road start."),
                },
                End = query.End switch {
                    RoadDefinitionQueryV14EndGround ground => new RoadBuildRecordQueryEndGround {
                        Kind = ground.Kind, X = ground.X, Z = ground.Z, ElevationOffset = ground.ElevationOffset.HasValue ? ground.ElevationOffset.Value : 0 },
                    RoadDefinitionQueryV14EndNode node => new RoadBuildRecordQueryEndNode { Kind = node.Kind, Index = node.Index, Version = node.Version },
                    RoadDefinitionQueryV14EndEdge edge => new RoadBuildRecordQueryEndEdge {
                        Kind = edge.Kind, Index = edge.Index, Version = edge.Version, CurvePosition = edge.CurvePosition },
                    _ => throw new ArgumentException("Unsupported road end."),
                },
                TangentIntersection = query.TangentIntersection.HasValue && query.TangentIntersection.Value is { } tangent
                    ? new RoadBuildRecordQueryTangentIntersection { X = tangent.X, Z = tangent.Z } : null,
            } };
        }

        private static RoadDefinitionQueryV14 ReadQuery(RoadBuildRecordQuery query) => new() {
            Scope = new RoadDefinitionQueryV14Scope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
            Asset = new RoadDefinitionQueryV14Asset { Index = query.Asset.Index, Version = query.Asset.Version, NativeId = query.Asset.NativeId },
            Start = query.Start switch {
                RoadBuildRecordQueryStartGround ground => new RoadDefinitionQueryV14StartGround {
                    Kind = ground.Kind, X = ground.X, Z = ground.Z, ElevationOffset = new Optional<double>(ground.ElevationOffset) },
                RoadBuildRecordQueryStartNode node => new RoadDefinitionQueryV14StartNode { Kind = node.Kind, Index = node.Index, Version = node.Version },
                RoadBuildRecordQueryStartEdge edge => new RoadDefinitionQueryV14StartEdge {
                    Kind = edge.Kind, Index = edge.Index, Version = edge.Version, CurvePosition = edge.CurvePosition },
                _ => throw new ArgumentException("Unsupported road start."),
            },
            End = query.End switch {
                RoadBuildRecordQueryEndGround ground => new RoadDefinitionQueryV14EndGround {
                    Kind = ground.Kind, X = ground.X, Z = ground.Z, ElevationOffset = new Optional<double>(ground.ElevationOffset) },
                RoadBuildRecordQueryEndNode node => new RoadDefinitionQueryV14EndNode { Kind = node.Kind, Index = node.Index, Version = node.Version },
                RoadBuildRecordQueryEndEdge edge => new RoadDefinitionQueryV14EndEdge {
                    Kind = edge.Kind, Index = edge.Index, Version = edge.Version, CurvePosition = edge.CurvePosition },
                _ => throw new ArgumentException("Unsupported road end."),
            },
            TangentIntersection = query.TangentIntersection is { } tangent
                ? new Optional<RoadDefinitionQueryV14TangentIntersection?>(new RoadDefinitionQueryV14TangentIntersection { X = tangent.X, Z = tangent.Z })
                : default,
            IncludeCandidateVersion = new Optional<bool>(true),
        };
    }
}
