using System;
using System.Collections.Generic;
using System.Linq;
using SkylinesLink.Application.Simulation;

namespace SkylinesLink.Application.Operations
{
    /// <summary>仅折叠已提供的普通记录；不推断文件 EOF、授权、原生宿主寿命或未发生的终态。</summary>
    public static class JournalFactsFold
    {
        public static JournalFactsFoldResult Fold(IReadOnlyList<JournalRecord> records, int compactedSeedFrames = 0)
        {
            if (records == null) throw new ArgumentNullException(nameof(records));
            if (compactedSeedFrames < 0 || compactedSeedFrames > records.Count) throw new ArgumentOutOfRangeException(nameof(compactedSeedFrames));
            var entries = new Dictionary<string, Accumulator>(StringComparer.Ordinal);
            var keys = new HashSet<SubmissionKey>();
            var ordered = new List<Accumulator>();
            var tasks = new TaskJournalReducer();
            string? environment = null, storeId = null;
            int validCount = 0;
            foreach (var record in records)
            {
                if (validCount >= OperationLimits.MaximumFrames || record.Sequence != validCount + 1) break;
                if (validCount == 0)
                {
                    if (!(record.Entry is StoreOpened header)) break;
                    environment = record.EnvironmentId; storeId = header.StoreId;
                }
                else
                {
                    if (record.EnvironmentId != environment) break;
                    bool compacted = record.Sequence <= compactedSeedFrames;
                    if (TaskJournalReducer.IsMetadata(record.Entry))
                    {
                        if (record.Entry is TaskGoalRevised { ResumeSource: { } source } revision &&
                            !MatchesEarlierSave(entries, new TaskSaveBinding(revision.TaskId, revision.ExpectedGoalRevision, revision.ExpectedControlVersion),
                                source, compacted) || !tasks.Apply(record, keys)) break;
                    }
                    else if (!Apply(record, entries, keys, ordered, tasks, compacted)) break;
                }
                validCount++;
            }
            return new JournalFactsFoldResult(environment, storeId, validCount, validCount > 0 && validCount == records.Count,
                ordered.Select(entry => new JournalOperationFacts(entry.Intent, entry.Commit, entry.Native, entry.Final,
                    entry.MutationFinal, entry.FinalSequence, entry.OverwriteVerified)).ToArray(), tasks.Snapshot());
        }

        private static bool Apply(JournalRecord record, Dictionary<string, Accumulator> entries,
            HashSet<SubmissionKey> keys, List<Accumulator> ordered, TaskJournalReducer tasks, bool compacted)
        {
            if (record.Entry is OperationAccepted accepted)
            {
                var intent = accepted.Intent;
                if (entries.ContainsKey(intent.OperationId) || keys.Contains(intent.Key) || entries.Count >= OperationLimits.MaximumRetained ||
                    intent.OriginInstanceId != intent.Source.InstanceId ||
                    !(intent.Source.State == "menu" ? intent.Source.CityId == null : intent.Source.State == "ready") ||
                    intent.Target is not LoadTarget && intent.ProfileInstanceId == null ||
                    intent.Target is LoadTarget { IsNativeNewGame: true } start &&
                    (start.NewGame == null || intent.ProfileInstanceId == null || intent.Source.State != "menu") ||
                    (intent.Target is LocalSaveTarget or SimulationSpeedTarget or SimulationAdvanceTarget or MilestoneCloseTarget or DevelopmentUnlockTarget or LandPurchaseTarget or ObjectNameChangeTarget) &&
                    intent.Source.State != "ready" ||
                    intent.Target is ZonePaintTarget paint && !paint.MatchesScope(intent.Source) ||
                    intent.Target is RoadBuildTarget road && !road.MatchesScope(intent.Source) ||
                    intent.Target is RoadZoningTarget zoning && !zoning.MatchesScope(intent.Source) ||
                    intent.Target is BuildingBuildTarget building && !building.MatchesScope(intent.Source) ||
                    intent.CommandHash != OperationCommandHash.Compute(intent.Source, intent.Target, intent.TaskSave, intent.TaskSaveSource) ||
                    intent.TaskSave is { } taskSave && !tasks.AcceptsSave(taskSave, intent)) return false;
                if (intent.TaskSaveSource is { } source && !MatchesEarlierSave(entries, intent.TaskSave!, source, compacted)) return false;
                if (intent.Target is GameExitTarget { SaveOperationId: { } exitSave } && (intent.Source.State != "ready" ||
                    (entries.TryGetValue(exitSave, out var saved) ? !saved.Intent.Source.SameScope(intent.Source) ||
                        saved.MutationFinal is not SaveOperationFinished { Artifact: not null } : !compacted))) return false;
                var entry = new Accumulator(intent);
                entries.Add(intent.OperationId, entry); keys.Add(intent.Key); ordered.Add(entry);
                return true;
            }
            string? id = record.Entry is CommitIntended ci ? ci.OperationId : record.Entry is NativeTerminated nt ? nt.OperationId :
                record.Entry is OperationFinished of ? of.OperationId : record.Entry is SaveOverwriteOriginalVerified verified ? verified.OperationId :
                (record.Entry as NativeMutationFinished)?.OperationId;
            if (id == null || !entries.TryGetValue(id, out var current)) return false;
            if (record.Entry is SaveOverwriteOriginalVerified)
            {
                if (current.OverwriteVerified || current.Commit?.OverwriteRecovery == null ||
                    current.MutationFinal is not SaveOperationFinished { Artifact: null, NeedsOverwriteRecovery: true }) return false;
                current.OverwriteVerified = true;
                return true;
            }
            if (current.FinalSequence.HasValue) return false;
            if (record.Entry is CommitIntended commit)
            {
                if (current.Commit != null || !SameTarget(commit.Target, current.Intent.Target)) return false;
                current.Commit = commit;
            }
            else if (record.Entry is NativeTerminated native)
            {
                if (!(current.Intent.Target is LoadTarget) || current.Commit == null || current.Native != null) return false;
                current.Native = native;
            }
            else if (record.Entry is OperationFinished final)
            {
                if (!(current.Intent.Target is LoadTarget load) || !ValidFinal(current, load, final)) return false;
                current.Final = final; current.FinalSequence = record.Sequence;
            }
            else if (record.Entry is NativeMutationFinished mutation)
            {
                if (!mutation.Matches(current.Intent.Target) ||
                    mutation.MayHaveApplied && current.Commit == null) return false;
                current.MutationFinal = mutation; current.FinalSequence = record.Sequence;
                if (mutation is SaveOperationFinished { Artifact: not null } && current.Intent.TaskSave is { } taskSave)
                    tasks.RecordSave(taskSave, id);
            }
            else return false;
            return true;
        }

        private static bool MatchesEarlierSave(Dictionary<string, Accumulator> entries, TaskSaveBinding binding, TaskSaveSource source, bool compacted)
        {
            // The verified retained cut can omit retired predecessors. New rows still need their earlier receipt.
            if (!entries.TryGetValue(source.OperationId, out var prior)) return compacted;
            return binding.Matches(prior.Intent.TaskSave) && source.Version.Matches((prior.MutationFinal as SaveOperationFinished)?.Artifact);
        }

        private static bool ValidFinal(Accumulator entry, LoadTarget target, OperationFinished final)
        {
            var facts = final.Load;
            if (facts.ObservationContext != null && (facts.ObservationContext.InstanceId != entry.Intent.Source.InstanceId ||
                facts.ObservationContext.State != "ready")) return false;
            if (facts.TargetMatch != LoadTargetMatch.Unknown && facts.ObservationContext == null) return false;
            if ((facts.CorrelatedTargetReady || facts.HistoricalCompletionProven) &&
                (facts.ObservationContext == null || facts.ObservationContext.Generation <= entry.Intent.Source.Generation)) return false;
            if (final.Submission == SubmissionKnowledge.NotSubmitted)
                return entry.Native == null && !final.MayHaveApplied && facts.PhysicalTaskState == NativeLoadTaskState.NotStarted &&
                    !facts.CorrelatedTargetReady && !facts.HistoricalCompletionProven && (final.State == "failed" || final.State == "cancelled");
            if (entry.Commit == null || !final.MayHaveApplied) return false;
            if (final.Submission == SubmissionKnowledge.Unknown)
                return entry.Native == null && facts.PhysicalTaskState == NativeLoadTaskState.Unknown && final.State == "unknown" && !facts.CorrelatedTargetReady && !facts.HistoricalCompletionProven;
            if (facts.PhysicalTaskState == NativeLoadTaskState.Unknown)
                return entry.Native == null && final.State == "unknown" && !facts.HistoricalCompletionProven;
            if (entry.Native == null || facts.PhysicalTaskState != entry.Native.State || facts.LoadReturnValue != entry.Native.LoadReturnValue) return false;
            if (facts.CorrelatedTargetReady || facts.HistoricalCompletionProven)
            {
                var bound = entry.Native.BoundTarget;
                if (bound == null || !target.SameIdentity(bound) || bound.ContentVersion == null ||
                    (target.ContentVersion != null && target.ContentVersion != bound.ContentVersion)) return false;
            }
            if (facts.HistoricalCompletionProven != (final.State == "succeeded")) return false;
            if (facts.PhysicalTaskState == NativeLoadTaskState.RanToCompletion)
                return facts.LoadReturnValue == false ? !facts.HistoricalCompletionProven && final.State == "failed" :
                    facts.HistoricalCompletionProven ? facts.LoadReturnValue == true && facts.CorrelatedTargetReady && final.State == "succeeded" : final.State == "unknown";
            if (facts.HistoricalCompletionProven) return false;
            return facts.PhysicalTaskState == NativeLoadTaskState.Faulted ? final.State == "failed" : facts.PhysicalTaskState == NativeLoadTaskState.Cancelled && final.State == "cancelled";
        }

        private static bool SameTarget(OperationTarget a, OperationTarget b) => a switch
        {
            LoadTarget loadA when b is LoadTarget loadB => loadA.SameIdentity(loadB) &&
                loadA.ContentVersion == loadB.ContentVersion && Equals(loadA.NewGame, loadB.NewGame),
            LocalSaveTarget saveA when b is LocalSaveTarget saveB =>
                saveA.Name == saveB.Name && saveA.MaximumBytes == saveB.MaximumBytes && saveA.CapturePreview == saveB.CapturePreview &&
                (saveA.Previous?.Matches(saveB.Previous) ?? saveB.Previous == null),
            AutosaveSettingsChangeTarget changeA when b is AutosaveSettingsChangeTarget changeB =>
                changeA.Expected.Equals(changeB.Expected) && changeA.Desired.Equals(changeB.Desired),
            SimulationSpeedTarget speedA when b is SimulationSpeedTarget speedB => speedA.Speed == speedB.Speed,
            SimulationAdvanceTarget advanceA when b is SimulationAdvanceTarget advanceB => advanceA.Speed == advanceB.Speed &&
                advanceA.MaximumFrames == advanceB.MaximumFrames && advanceA.MaximumMilliseconds == advanceB.MaximumMilliseconds,
            MilestoneCloseTarget milestoneA when b is MilestoneCloseTarget milestoneB => milestoneA.SameIdentity(milestoneB),
            GameExitTarget exitA when b is GameExitTarget exitB => exitA.SaveOperationId == exitB.SaveOperationId,
            LandPurchaseTarget landA when b is LandPurchaseTarget landB => landA.SameIntent(landB),
            DevelopmentUnlockTarget developmentA when b is DevelopmentUnlockTarget developmentB => developmentA.SameIntent(developmentB),
            ObjectNameChangeTarget nameA when b is ObjectNameChangeTarget nameB => nameA.SameIntent(nameB),
            BuildingServicePolicyTarget policyA when b is BuildingServicePolicyTarget policyB => policyA.SameIntent(policyB),
            BuildingServiceDistrictTarget districtA when b is BuildingServiceDistrictTarget districtB => districtA.SameIntent(districtB),
            TransportLineFareTarget fareA when b is TransportLineFareTarget fareB => fareA.SameIntent(fareB),
            TransportLineVehicleCountTarget countA when b is TransportLineVehicleCountTarget countB => countA.SameIntent(countB),
            EconomyTaxTarget taxA when b is EconomyTaxTarget taxB => taxA.SameIntent(taxB),
            EconomyServiceFeeTarget feeA when b is EconomyServiceFeeTarget feeB => feeA.SameIntent(feeB),
            ModActionTarget policyA when b is ModActionTarget policyB => policyA.SameIntent(policyB),
            CityPolicyTarget policyA when b is CityPolicyTarget policyB => policyA.SameIntent(policyB),
            EconomyServiceBudgetTarget budgetA when b is EconomyServiceBudgetTarget budgetB => budgetA.SameIntent(budgetB),
            EconomyLoanTarget loanA when b is EconomyLoanTarget loanB => loanA.SameIntent(loanB),
            TransportLineColorTarget colorA when b is TransportLineColorTarget colorB => colorA.SameIntent(colorB),
            TransportLineDeleteTarget deletionA when b is TransportLineDeleteTarget deletionB => deletionA.SameIntent(deletionB),
            TransportVehicleSelectionTarget selectionA when b is TransportVehicleSelectionTarget selectionB => selectionA.SameIntent(selectionB),
            TransportLineServiceTarget serviceA when b is TransportLineServiceTarget serviceB => serviceA.SameIntent(serviceB),
            ZonePaintTarget paintA when b is ZonePaintTarget paintB => paintA.SameIntent(paintB),
            RoadBuildTarget roadA when b is RoadBuildTarget roadB => roadA.SameIntent(roadB),
            RoadZoningTarget zoningA when b is RoadZoningTarget zoningB => zoningA.SameIntent(zoningB),
            BuildingBuildTarget buildingA when b is BuildingBuildTarget buildingB => buildingA.SameIntent(buildingB),
            _ => false
        };
        private sealed class Accumulator
        {
            internal Accumulator(OperationIntent intent) { Intent = intent; }
            internal readonly OperationIntent Intent;
            internal CommitIntended? Commit;
            internal NativeTerminated? Native;
            internal OperationFinished? Final;
            internal NativeMutationFinished? MutationFinal;
            internal long? FinalSequence;
            internal bool OverwriteVerified;
        }
    }

    public sealed class JournalOperationFacts
    {
        internal JournalOperationFacts(OperationIntent intent, CommitIntended? commit, NativeTerminated? native, OperationFinished? final,
            NativeMutationFinished? mutationFinal, long? finalSequence, bool overwriteVerified)
        {
            Intent = intent; Commit = commit; Native = native; Final = final; MutationFinal = mutationFinal; FinalSequence = finalSequence;
            SaveFinal = mutationFinal is SaveOperationFinished saved && overwriteVerified ? saved.WithVerifiedOriginal() : mutationFinal as SaveOperationFinished;
        }
        public OperationIntent Intent { get; }
        public CommitIntended? Commit { get; }
        public NativeTerminated? Native { get; }
        public OperationFinished? Final { get; }
        public NativeMutationFinished? MutationFinal { get; }
        public SaveOperationFinished? SaveFinal { get; }
        public long? FinalSequence { get; }
    }

    public sealed class JournalFactsFoldResult
    {
        internal JournalFactsFoldResult(string? environmentId, string? storeId, int validCount, bool allRecordsValid, JournalOperationFacts[] operations, JournalTaskFacts[]? tasks = null)
        { EnvironmentId = environmentId; StoreId = storeId; ValidRecordCount = validCount; AllRecordsValid = allRecordsValid; Operations = Array.AsReadOnly(operations); Tasks = Array.AsReadOnly(tasks ?? Array.Empty<JournalTaskFacts>()); }
        public string? EnvironmentId { get; }
        public string? StoreId { get; }
        public int ValidRecordCount { get; }
        public long ThroughSequence => ValidRecordCount;
        // 只表示本次输入全被接受，不表示权威文件已到 EOF；落后 checkpoint 不能借此推断未提交。
        public bool AllRecordsValid { get; }
        public IReadOnlyList<JournalOperationFacts> Operations { get; }
        public IReadOnlyList<JournalTaskFacts> Tasks { get; }
    }
}
