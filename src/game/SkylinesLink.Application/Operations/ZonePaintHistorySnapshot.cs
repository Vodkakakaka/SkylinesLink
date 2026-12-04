using System;
using System.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class ZonePaintHistorySnapshot
    {
        internal ZonePaintHistorySnapshot(ZonePaintRecord value)
        {
            TerminalSequence = value.TerminalSequence;
            Key = new SubmissionKey(value.SubmissionKey.WriteContextId, value.SubmissionKey.RequestId);
            Source = HistoryRecordSnapshot.ReadContext(value.SourceContext);
            var selection = value.Target.Selection;
            var query = new ZonePaintQuery {
                Scope = new ZonePaintQueryScope { InstanceId = selection.Scope.InstanceId, Generation = selection.Scope.Generation },
                Points = selection.Points.Select(point => new ZonePaintQueryPointsItem { X = point.X, Z = point.Z }).ToList(),
                Target = selection.Target is { } zone ? new ZonePaintQueryTarget {
                    Id = zone.Id, Prefab = new ZonePaintQueryTargetPrefab { Index = zone.Prefab.Index, Version = zone.Prefab.Version }
                } : null,
                Overwrite = new Optional<bool>(selection.Overwrite)
            };
            Target = new ZonePaintTarget(ZonePaintSelection.Create(query) ??
                throw new ArgumentException("Invalid zone paint history selection."), value.Target.CandidateVersion);
            var receipt = value.Receipt;
            Receipt = new ZonePaintFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(receipt.SubmissionKnowledge),
                receipt.ReasonCode, checked((int?)receipt.PlannedCells), checked((int?)receipt.VerifiedCells));
            if (!Target.MatchesScope(Source) || selection.Overwrite != Target.Selection.Overwrite)
                throw new ArgumentException("Zone paint history must retain the submitted loading scope and policy.");
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private ZonePaintTarget Target { get; }
        private ZonePaintFinished Receipt { get; }

        internal ZonePaintRecord ToContract() => Create(TerminalSequence, Key, Source, Target, Receipt);

        internal static ZonePaintRecord FromOperationFacts(JournalOperationFacts facts) =>
            Create(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (ZonePaintTarget)facts.Intent.Target, (ZonePaintFinished)facts.MutationFinal!);

        private static ZonePaintRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot source,
            ZonePaintTarget target, ZonePaintFinished receipt) => new ZonePaintRecord {
                TerminalSequence = sequence, OperationId = receipt.OperationId,
                SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
                SourceContext = HistoryRecordSnapshot.WriteContext(source), Target = WriteTarget(target), Receipt = WriteReceipt(receipt)
            };

        internal static ZonePaintRecordTarget WriteTarget(ZonePaintTarget target)
        {
            var selection = target.Selection;
            return new ZonePaintRecordTarget {
                CandidateVersion = target.CandidateVersion,
                Selection = new ZonePaintRecordTargetSelection {
                    Scope = new ZonePaintRecordTargetSelectionScope { InstanceId = selection.InstanceId, Generation = selection.Generation },
                    Points = selection.Vertices.Select(point => new ZonePaintRecordTargetSelectionPointsItem { X = point.X, Z = point.Z }).ToList(),
                    Target = selection.TargetId is long id ? new ZonePaintRecordTargetSelectionTarget {
                        Id = id, Prefab = new ZonePaintRecordTargetSelectionTargetPrefab {
                            Index = selection.TargetPrefabIndex, Version = selection.TargetPrefabVersion }
                    } : null,
                    Overwrite = selection.Overwrite
                }
            };
        }

        internal static ZonePaintRecordReceipt WriteReceipt(ZonePaintFinished receipt) => new ZonePaintRecordReceipt {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(receipt.Submission), ReasonCode = receipt.ReasonCode,
            PlannedCells = receipt.PlannedCells, VerifiedCells = receipt.VerifiedCells
        };
    }
}
