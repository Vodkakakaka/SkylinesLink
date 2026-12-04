using System;
using System.Collections.Generic;
using System.Globalization;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Application.Operations
{
    public sealed partial class OperationAuthority
    {
        private TaskSaveSource? RequireTaskSave(TaskSaveBinding binding, WorldContextSnapshot source, WorldContextSnapshot current, GrantSnapshot subject)
        {
            ReconcileTasks();
            var task = FindTask(binding.TaskId);
            RequireTaskOwner(task, subject);
            Require(!task.StopRequested && task.Facts?.IsStopped != true, "TASK_STOPPED");
            Require(task.Ordinary == null, "BUSY");
            Require(MatchesTaskRevision(task, binding), "TASK_VERSION_CONFLICT");
            return ResolveTaskScope(task, binding, source, current, "TASK_SAVE_SOURCE_UNCONFIRMED");
        }

        private TaskSaveSource? ResolveTaskScope(TaskEntry task, TaskSaveBinding binding, WorldContextSnapshot source, WorldContextSnapshot current,
            string sourceError = "STALE_CONTEXT")
        {
            Require(source.SameScope(current), "STALE_CONTEXT");
            if (MatchesTaskScope(task, source)) return null;

            Require(!DifferentTaskCity(task, current), "STALE_CONTEXT");
            if (current.SourceSaveVersion is not { } version) throw new OperationRejectedException(sourceError);
            string? matchedId = FindTaskSourceSave(task, version, binding);
            Require(matchedId != null, sourceError);
            return new TaskSaveSource(matchedId!, version);
        }

        private static bool MatchesTaskScope(TaskEntry task, WorldContextSnapshot source) => TaskJournalRules.MatchesTaskScope(
            TaskCommandHash.SourceView(task.Origin), task.Facts?.ResumedLoad is { } resumed ? TaskCommandHash.SourceView(resumed) : (TaskSourceView?)null,
            TaskCommandHash.SourceView(source));

        private static bool DifferentTaskCity(TaskEntry task, WorldContextSnapshot current) =>
            task.Origin.CityId != null && current.CityId != null && task.Origin.CityId != current.CityId;

        private string? FindTaskSourceSave(TaskEntry task, LocalSaveVersion? version, TaskSaveBinding? requiredBinding = null,
            string? assetOnly = null)
        {
            if ((version == null && assetOnly == null) || task.Facts?.LatestSaveOperationId is not { } latest) return null;
            if (entries.TryGetValue(latest, out var last) && Matches(last)) return latest;

            string? matchedId = null;
            foreach (var entry in entries.Values)
            {
                if (!Matches(entry)) continue;
                // A reused asset ID cannot distinguish two retained checkpoint receipts.
                if (matchedId != null && version == null) return null;
                string id = entry.Intent.OperationId;
                if (matchedId == null || string.CompareOrdinal(id, matchedId) < 0) matchedId = id;
            }
            return matchedId;

            bool Matches(Entry entry) => entry.Intent.TaskSave is { } binding && binding.TaskId == task.Id &&
                (requiredBinding == null || requiredBinding.Matches(binding)) &&
                (version != null ? version.Matches(ConfirmedSave(entry)) : ConfirmedSave(entry)?.MetadataAssetId == assetOnly);
        }

        private string? CurrentTaskCheckpoint(TaskEntry task, WorldContextSnapshot current)
        {
            if (current.SourceSaveVersion is not { } version || task.StopRequested || task.PersistenceFailed ||
                task.Facts is not { IsStopped: false } facts || DifferentTaskCity(task, current)) return null;
            // Keep the loaded evidence after the task has adopted this scope and
            // advanced its goal. Outside that scope, preserve the proof for re-entry.
            var binding = MatchesTaskScope(task, current) ? null : new TaskSaveBinding(task.Id, facts.GoalRevision, facts.ControlVersion);
            return FindTaskSourceSave(task, version, binding);
        }

        private bool TaskSaveStillCurrent(Entry entry) => entry.Intent.TaskSave is not { } binding ||
            tasks.TryGetValue(binding.TaskId, out var task) && !task.StopRequested && task.Ordinary == null && MatchesTaskRevision(task, binding);

        private static bool MatchesTaskRevision(TaskEntry task, TaskSaveBinding binding) =>
            !task.PersistenceFailed && task.Facts is { IsStopped: false } facts &&
            facts.GoalRevision == binding.GoalRevision && facts.ControlVersion == binding.ControlVersion;

        public TaskResumeEvidenceV6 ReadTaskResume(string taskId, string? saveOperationId, GrantSnapshot subject,
            TaskResumeQueryCheckpointPage? checkpointPage = null)
        {
            lock (sync)
            {
                Require(grants.TryRead<TaskResumeEvidenceV6>(subject, () =>
                {
                    if (!IsMixedJournal || !complete) return Unavailable("TASKS_UNAVAILABLE");
                    ReconcileTasks();
                    if (!tasks.TryGetValue(taskId, out var task)) return Unavailable("TASK_NOT_COVERED");
                    var summary = TaskSummarySnapshot(task);
                    if (summary.Durability != "durable" || summary.GoalRevision is not long revision ||
                        summary.ControlVersion is not long control) return Unavailable("TASK_UNCONFIRMED");

                    var current = context.Read();
                    string? latestSave = task.Facts?.LatestSaveOperationId;
                    string? selected = saveOperationId;
                    string loadBinding = "needsRecheck";
                    if (current.State == "ready" && !DifferentTaskCity(task, current))
                    {
                        string? checkpoint = null;
                        if (MatchesTaskScope(task, current)) loadBinding = "current";
                        else if ((checkpoint = CurrentTaskCheckpoint(task, current)) != null) loadBinding = "verifiedCheckpoint";

                        selected ??= checkpoint ?? FindTaskSourceSave(task, current.SourceSaveVersion,
                            assetOnly: current.IsLocalSaveSource ? current.SourceSaveAssetId : null);
                    }
                    selected ??= latestSave;
                    return new TaskResumeEvidenceV6Found {
                        Kind = "found", TaskId = taskId, GoalRevision = revision, ControlVersion = control,
                        LatestSaveOperationId = latestSave,
                        Activity = summary.IsStopped ? "stopped" : summary.StopRequested ? "stopRequested" : "open",
                        Current = new TaskResumeEvidenceV6FoundCurrent {
                            InstanceId = current.InstanceId, State = current.State,
                            Generation = current.Generation.ToString(CultureInfo.InvariantCulture)
                        },
                        TaskOriginRelation = CompareScope(task.Origin, current),
                        LoadBinding = loadBinding,
                        CheckpointPage = checkpointPage != null
                            ? new Optional<TaskResumeEvidenceV6FoundCheckpointPage>(ReadTaskCheckpointPage(taskId,
                                checkpointPage.AfterOperationId.HasValue ? checkpointPage.AfterOperationId.Value : null))
                            : default,
                        Save = selected == null ? null : CompareSavedPackage(selected, task, current)
                    };
                }, out var result), "UNAUTHORIZED");
                return result;
            }

            TaskResumeEvidenceV6Unavailable Unavailable(string reason) =>
                new TaskResumeEvidenceV6Unavailable { Kind = "unavailable", TaskId = taskId, Reason = reason };
        }

        private TaskResumeEvidenceV6FoundCheckpointPage ReadTaskCheckpointPage(string taskId, string? afterOperationId)
        {
            const int pageSize = 8;
            List<(string Id, string Name, long GoalRevision, SaveArtifactProof Artifact)>? matches = null;
            bool hasMore = false;
            foreach (var entry in entries.Values)
            {
                string id = entry.Intent.OperationId;
                if (string.CompareOrdinal(id, afterOperationId) <= 0 ||
                    entry.Intent.TaskSave is not { } binding || binding.TaskId != taskId ||
                    entry.Intent.Target is not LocalSaveTarget target || ConfirmedSave(entry) is not { } artifact) continue;

                var page = matches ??= new List<(string Id, string Name, long GoalRevision, SaveArtifactProof Artifact)>();
                int position = page.Count;
                while (position > 0 && string.CompareOrdinal(id, page[position - 1].Id) < 0) position--;
                if (page.Count == pageSize)
                {
                    hasMore = true;
                    if (position == pageSize) continue;
                    page.RemoveAt(pageSize - 1);
                }
                page.Insert(position, (id, target.Name, binding.GoalRevision, artifact));
            }
            int count = matches?.Count ?? 0;
            var items = new List<TaskResumeEvidenceV6FoundCheckpointPageItemsItem>(count);
            for (int index = 0; index < count; index++)
            {
                var (id, name, revision, proof) = matches![index];
                items.Add(new TaskResumeEvidenceV6FoundCheckpointPageItemsItem {
                    OperationId = id, Name = name, GoalRevision = revision, MetadataAssetId = proof.MetadataAssetId,
                    Fingerprint = new TaskResumeEvidenceV6FoundCheckpointPageItemsItemFingerprint { Bytes = proof.Bytes, Sha256 = proof.Sha256 }
                });
            }
            return new TaskResumeEvidenceV6FoundCheckpointPage {
                Items = items, NextAfterOperationId = hasMore ? items[pageSize - 1].OperationId : null
            };
        }

        private TaskResumeEvidenceV6FoundSave CompareSavedPackage(string operationId, TaskEntry task, WorldContextSnapshot current)
        {
            if (!entries.TryGetValue(operationId, out var save)) return Unavailable("SAVE_NOT_COVERED");
            if (save.Intent.Target is not LocalSaveTarget) return Unavailable("NOT_LOCAL_SAVE");
            var artifact = ConfirmedSave(save);
            if (artifact == null) return Unavailable("SAVE_UNCONFIRMED");

            return new TaskResumeEvidenceV6FoundSaveVerified {
                Kind = "verified", OperationId = operationId, MetadataAssetId = artifact.MetadataAssetId,
                Fingerprint = new TaskResumeEvidenceV6FoundSaveVerifiedFingerprint { Bytes = artifact.Bytes, Sha256 = artifact.Sha256 },
                TaskOriginRelation = CompareScope(task.Origin, save.Intent.Source),
                CurrentVersionMatch = ComparePackage(artifact, current),
                BoundGoalRevision = save.Intent.TaskSave is { } binding && binding.TaskId == task.Id ? binding.GoalRevision : null
            };

            TaskResumeEvidenceV6FoundSaveUnavailable Unavailable(string reason) =>
                new TaskResumeEvidenceV6FoundSaveUnavailable { Kind = "unavailable", OperationId = operationId, Reason = reason };
        }

        private SaveArtifactProof? ConfirmedSave(Entry entry) => entry.Finished && entry.Durability == "durable" &&
            retentionRisk?.Contains(entry) != true ? (entry.MutationFinal as SaveOperationFinished)?.Artifact : null;

        private static string CompareScope(WorldContextSnapshot origin, WorldContextSnapshot current)
        {
            if (current.State != "ready") return "notReady";
            if (origin.SameScope(current)) return "sameLoad";
            if (origin.CityId == null || current.CityId == null) return "unknown";
            return string.Equals(origin.CityId, current.CityId, StringComparison.Ordinal) ? "sameCity" : "differentCity";
        }

        private static string ComparePackage(SaveArtifactProof artifact, WorldContextSnapshot current)
        {
            if (current.State != "ready") return "notReady";
            if (current.SourceSaveAssetId == null) return "unknown";
            if (current.SourceSaveAssetId != artifact.MetadataAssetId) return "differentAsset";
            if (current.SourceSaveProviderId == null) return "unknown";
            if (!current.IsLocalSaveSource) return "differentAsset";
            if (current.SourceSaveVersion == null) return "assetOnly";
            return current.SourceSaveVersion.Matches(artifact) ? "exact" : "differentVersion";
        }
    }
}
