using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Infrastructure.Connection;
using SkylinesLink.Infrastructure.Operations;
using SkylinesLink.Mod.Connection;
using SkylinesLink.Mod.Runtime;
using SkylinesLink.Shared.Tasks;
using Newtonsoft.Json.Linq;
using Contracts = SkylinesLink.Contracts;

namespace SkylinesLink.RuntimeProbe
{
    /// <summary>真实授权、上下文和单writer的Task控制；不提供游戏执行或第二业务账。</summary>
    internal static class TaskAuthorityTests
    {
        private const string EnvironmentId = "task-authority-probe";
        private static readonly LoadTarget Target = new LoadTarget("probe", "task-authority-save", "v1");
        private static int checks;
        private static void Check(bool condition, string label) { Program.Assert(condition, label); checks++; }
        private static TaskStatedGoal Goal(string title = "Current user task") =>
            new TaskStatedGoal(title, "Preserve the user's exact request", new[] { "Normal game rules" }, new[] { "Observe the actual result" });
        private static async Task<T> Done<T>(Task<T> task) { await Program.MustComplete(task); return await task; }
        private static TaskMutationReceipt Receipt(TaskDecisionLookupSnapshot value) =>
            value.Receipt ?? throw new InvalidOperationException("Task fixture expected a decision receipt.");
        private static async Task Reject(Func<Task> action, string code)
        {
            try { await action(); }
            catch (OperationRejectedException error) { Check(error.Code == code, "Task authority rejects with " + code); return; }
            throw new InvalidOperationException("Expected Task authority rejection " + code + ".");
        }
        private static void RejectRead(Action action, string code)
        {
            try { action(); }
            catch (OperationRejectedException error) { Check(error.Code == code, "Task lookup rejects with " + code); return; }
            throw new InvalidOperationException("Expected Task lookup rejection " + code + ".");
        }

        internal static async Task<int> RunAsync()
        {
            checks = 0;
            await CreateReviseStopAndRecovery();
            await ScopedTaskAdmission();
            await StopFromUnidentifiedLoadedScope();
            await OneKeyRegistryAndOriginalSource();
            await SaveJournalRecovery();
            await OverwriteEvidenceSurvivesReopen();
            await InterruptedOverwriteRecoversBeforeSealing();
            await SimulationSpeedUsesOneShotAuthority();
            await SimulationAdvanceUsesBoundedBatches();
            await MilestoneCloseUsesExactScopeAndOneShotAuthority();
            await DevelopmentUnlockWaitsForNativeReadback();
            await ObjectNameChangeWaitsForNativeReadback();
            await LandPurchaseUsesDurableExactQuote();
            await ZonePaintUsesOriginalCandidateAndOneShotAuthority();
            await RoadBuildRecoversOriginalIntentAndOrderedResult();
            await RunRoadZoningAsync();
            await RunBuildingWriteAsync();
            await SaveAuthorityCommit();
            await GameExitUsesConfirmedSaveAndOriginalKey();
            await TaskSaveStopsBeforeNativeCall();
            await NativePlaythroughRequiresCheckpointAcrossLoads();
            await TaskSaveContinuesFromVerifiedLoad();
            await LoadPreparationStopsWhenInvalidated();
            await SaveGuardAtNativeInvocation();
            await SaveUnknownKeepsNativeFence();
            await AutosaveAuthorityCommitAndRecovery();
            await BeginCreationAndOwnedClose();
            await ControlOnlyMutationReceipts();
            await GrantEpochAndProfileIncarnation();
            await ExhaustedOrdinaryAdmissionStillStops();
            await PendingRevisionAndStopShareFlush();
            await UnknownFlushAndCloseJoin();
            await RecoveryFlushDoesNotPublishDurableTask();
            await RetentionAndRecoveryObligations();
            await LateRotationContinuationCannotUndoStop();
            await GoalPagesAndQueryKindBoundary();
            await TaskReadFamilyQualification();
            await BoundedTaskDiscovery();
            await IncompleteRecoveryCannotListTasks();
            await StopPreflightDoesNotAdmitOrGrant();
            await StopSelectorPreservesRestoredOriginalDecision();
            await StopContractProjectionPreservesLiveAndPublishedFacts();
            return checks;
        }

        private static async Task SaveJournalRecovery()
        {
            Program.Stage = "same Mixed writer saves terminal facts and carries them across recovery and rotation";
            using (var f = new Fixture())
            {
                string load = await f.Complete(f.Key("ordinary-load"));
                var source = f.Context.Read();
                var target = new LocalSaveTarget("本次手动存档", 4096);
                var withPreview = new LocalSaveTarget(target.Name, target.MaximumBytes, capturePreview: true);
                var artifact = new SaveArtifactProof(new string('1', 32), new string('2', 32), 1000, new string('b', 64));
                var savedKey = await AppendSave("saved", true, new SaveOperationFinished("saved", SubmissionKnowledge.Submitted,
                    "SAVE_ARTIFACT_VERIFIED_WITH_PREVIEW", true, true, artifact), withPreview);
                var failedKey = await AppendSave("save-failed", true, new SaveOperationFinished("save-failed", SubmissionKnowledge.Submitted,
                    "SAVE_NATIVE_EVENT_FAILED", true, false));
                var interruptedKey = await AppendSave("save-interrupted", true, null);
                var acceptedKey = await AppendSave("save-before-intent", false, null);
                var prefix = f.Journal.CaptureConfirmedPrefix()!;
                Check(f.Fold().AllRecordsValid &&
                    prefix.Records.Count(record => record.SchemaRevision == 4) == 7 &&
                    prefix.Records.Count(record => record.SchemaRevision == 6) == 2 &&
                    prefix.Records.Any(record => record.SchemaRevision == 3) &&
                    f.Fold().Operations.Single(operation => operation.Intent.OperationId == load).Final!.Load.LoadReturnValue == false,
                    "the actual writer mixes save frames with unchanged load facts");
                Check(!JournalFactsFold.Fold(prefix.Records).AllRecordsValid &&
                    !JournalFactsFold.FoldMixed(prefix.Records.Take(7).Concat(new[] {
                        new JournalRecord(8, EnvironmentId, new SaveOperationFinished("saved", SubmissionKnowledge.Submitted,
                            "SAVE_ARTIFACT_VERIFIED", true, true,
                            new SaveArtifactProof(artifact.MetadataAssetId, artifact.DataAssetId, 4097, artifact.Sha256)), 4)
                    }).ToArray()).AllRecordsValid,
                    "legacy fold and a save artifact larger than its committed verification budget fail");
                Program.Expect<ArgumentException>(() => new SaveOperationFinished("saved", SubmissionKnowledge.Submitted,
                    "INVALID", true, false, artifact)); checks++;
                var saveFrame = JournalFrameCodec.EncodeMixed(prefix.Records.First(record => record.SchemaRevision == 4), out int frameSize);
                using (var legacyRead = new MemoryStream(saveFrame, 0, frameSize, false))
                {
                    Program.Expect<UnsupportedJournalVersionException>(() => JournalFrameCodec.Read(legacyRead)); checks++;
                }
                var projection = HistoryProjection.FromMixedConfirmedPrefix(prefix, EnvironmentId,
                    Program.ProductVersion, source.InstanceId, new string('e', 64), 1024);
                var published = f.PublishAndRead(projection);
                var saveHistory = published.Select(savedKey).Save;
                Check(published.FrameVersion == 3 && published.Source.FormatVersion == 2 && published.SaveRecords.Count == 2 &&
                    saveHistory?.Receipt.Artifact?.Sha256 == artifact.Sha256 && saveHistory.MaximumBytes == target.MaximumBytes &&
                    saveHistory.SourceContext.Generation == source.Generation && ReferenceEquals(saveHistory, published.Select("saved").Save) &&
                    published.Select(load).Record?.Load.LoadReturnValue == false && published.Select(interruptedKey).Save == null,
                    "one atomic checkpoint keeps original saved, failed, and load facts without publishing pending saves");
                Program.Expect<NotSupportedException>(() => published.ToContractV2()); checks++;
                var colliding = published.ToContractV3();
                colliding.SaveRecords[0].SubmissionKey = colliding.Base.Records[0].SubmissionKey;
                Program.Expect<ArgumentException>(() => HistoryProjection.FromContract(colliding)); checks++;

                f.Host.State = NativeHostState.Alive;
                await f.Reopen(sealRecovery: false);
                var stored = f.Ops.Lookup(savedKey, f.Subject);
                var failed = f.Ops.Lookup(failedKey, f.Subject);
                var interrupted = f.Ops.Lookup(interruptedKey, f.Subject);
                Check(stored.Save?.Artifact is SaveArtifactProof restoredArtifact && restoredArtifact.Sha256 == artifact.Sha256 && restoredArtifact.Bytes == artifact.Bytes &&
                    stored.SaveTarget?.Name == target.Name && stored.SaveTarget.CapturePreview && stored.Load == null &&
                    stored.Durability == "durable" && stored.State == "succeeded",
                    "reopen by original submission key restores the exact save artifact and original preview intent");
                Check(failed.State == "failed" && failed.Save is SaveOperationFinished failedFacts && failedFacts.NativeReturnValue == true &&
                    failedFacts.CompletionEventSuccess == false && failedFacts.Artifact == null,
                    "native true and failed completion event stay separate");
                Check(interrupted.State == "unknown" && interrupted.MayHaveApplied && interrupted.Save == null && f.Ops.HasNativeFence,
                    "commit without a receipt recovers unknown and retains the original process fence");
                await Program.MustComplete(f.Ops.SealRecoveryAsync());
                Check(f.Ops.Lookup(interruptedKey, f.Subject).Save?.Submission == SubmissionKnowledge.Unknown &&
                    f.Ops.Lookup(acceptedKey, f.Subject).Save?.Submission == SubmissionKnowledge.NotSubmitted &&
                    f.Ops.HasNativeFence, "the existing recovery reservation seals save outcomes without reissuing them");
                await Reject(() => f.Ops.SubmitAsync(savedKey, Target, f.Subject), "IDEMPOTENCY_CONFLICT");
                await Reject(() => f.Ops.SubmitLocalSaveAsync(savedKey, target, f.Subject), "IDEMPOTENCY_CONFLICT");

                var current = f.Journal.CaptureRotationPosition()!;
                var rotation = f.Journal.TryStartRotation(new JournalRotationPlan(current.StoreId, current.ThroughSequence,
                    new[] { "saved", "save-failed", "save-interrupted", "save-before-intent" }))!;
                Check((await Done(rotation.Completion)).Outcome == JournalRotationOutcome.Installed, "same two-bank writer rotates typed save records");
                await f.Reopen();
                Check(f.Ops.Lookup(savedKey, f.Subject).Save?.Artifact?.Sha256 == artifact.Sha256 &&
                    f.Ops.Lookup(savedKey, f.Subject).SaveTarget?.CapturePreview == true &&
                    f.Ops.Lookup(interruptedKey, f.Subject).Save?.Submission == SubmissionKnowledge.Unknown &&
                    f.Journal.Recovery.Records.Count(record => record.SchemaRevision == 6) == 2 &&
                    f.Journal.Recovery.Records.Skip(1).All(record => record.SchemaRevision == 4 || record.SchemaRevision == 6),
                    "reopen after rotation preserves the entire save chain and original frame revision");

                async Task<SubmissionKey> AppendSave(string id, bool commit, SaveOperationFinished? final, LocalSaveTarget? selectedTarget = null)
                {
                    var destination = selectedTarget ?? target;
                    var subject = f.Subject;
                    var key = new SubmissionKey("save-original-context", id);
                    var intent = new OperationIntent(id, source.InstanceId, key, OperationCommandHash.Compute(source, destination),
                        subject.ProfileId, subject.AuthorityEpoch, subject.Epoch, source, destination, subject.ProfileInstanceId);
                    using (var reservation = f.Journal.TryReserveOperation()!)
                    {
                        reservation.ValidateEntry(new OperationAccepted(intent));
                        await Done(reservation.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        if (commit) await Done(reservation.AppendAsync(new CommitIntended(id, destination, f.Host.Current), JournalSlot.Normal));
                        if (final != null) await Done(reservation.AppendAsync(final, JournalSlot.Terminal));
                    }
                    return key;
                }
            }
        }

        private static async Task OverwriteEvidenceSurvivesReopen()
        {
            Program.Stage = "overwrite commit evidence reopens by the original submission key";
            using var f = new Fixture();
            var source = f.Context.Read();
            var target = new LocalSaveTarget("原档", 4096, capturePreview: false,
                previous: new LocalSaveVersion(new string('1', 32), 2048, new string('b', 64)));
            var evidence = new SaveOverwriteRecovery(new string('2', 32), new string('3', 32), 96, 1024);
            Program.Expect<ArgumentException>(() => new CommitIntended(Guid.NewGuid().ToString("N"), target, f.Host.Current,
                new SaveOverwriteRecovery(evidence.DataAssetId, evidence.OuterCid, 1500, evidence.DataBytes))); checks++;
            var recent = await Seed(evidence);
            var legacy = await Seed(null);
            var restored = await Seed(evidence, "SAVE_OVERWRITE_ORIGINAL_RESTORED");
            var cleanupIncomplete = await Seed(evidence, "SAVE_OVERWRITE_RECOVERY_CLEANUP_INCOMPLETE");
            f.Host.State = NativeHostState.Alive;
            await f.Reopen(sealRecovery: false);
            var first = f.Ops.Lookup(recent, f.Subject);
            Check(first.State == "unknown" && first.MayHaveApplied && first.OverwriteRecovery?.OuterCid == evidence.OuterCid &&
                first.OverwriteRecovery.DataAssetId == evidence.DataAssetId && first.OverwriteRecovery.DataOffset == evidence.DataOffset &&
                first.OverwriteRecovery.DataBytes == evidence.DataBytes && first.SaveTarget?.Previous?.Sha256 == target.Previous!.Sha256 &&
                f.Ops.HasNativeFence, "restart recovers the exact previous version and still fences an unresolved native process");
            var old = f.Ops.Lookup(legacy, f.Subject);
            Check(old.State == "unknown" && old.MayHaveApplied && old.OverwriteRecovery == null,
                "an older overwrite stays uncertain without inventing a recovery point");
            await Program.MustComplete(f.Ops.SealRecoveryAsync());
            f.Host.State = NativeHostState.Ended;
            await f.Reopen();
            Check(!f.Ops.HasNativeFence && f.Ops.Lookup(recent, f.Subject).OverwriteRecovery?.OuterCid == evidence.OuterCid &&
                f.Ops.Lookup(recent, f.Subject).Save?.ReasonCode == "RECOVERY_SEALED",
                "terminal sealing preserves the original evidence and known-dead host releases the physical fence");
            Check(await f.Ops.TryRetireAsync() == OperationRetentionOutcome.Installed &&
                f.Ops.Lookup(restored, f.Subject).Reason == "RETENTION_NOT_COVERED",
                "a known save terminal without a recovery obligation can retire");
            await f.Reopen();
            Check(f.Ops.Lookup(recent, f.Subject).OverwriteRecovery?.OuterCid == evidence.OuterCid &&
                f.Ops.Lookup(legacy, f.Subject).State == "unknown" &&
                f.Ops.Lookup(cleanupIncomplete, f.Subject).Save?.ReasonCode == "SAVE_OVERWRITE_RECOVERY_CLEANUP_INCOMPLETE" &&
                await f.Ops.TryRetireAsync() == OperationRetentionOutcome.NoEligible,
                "rotation and restart preserve unresolved legacy and exact overwrites and incomplete recovery cleanup");

            async Task<SubmissionKey> Seed(SaveOverwriteRecovery? recovery, string? finalReason = null)
            {
                string id = Guid.NewGuid().ToString("N");
                var key = new SubmissionKey("prior-save-context", id);
                var subject = f.Subject;
                var intent = new OperationIntent(id, source.InstanceId, key, OperationCommandHash.Compute(source, target),
                    subject.ProfileId, subject.AuthorityEpoch, subject.Epoch, source, target, subject.ProfileInstanceId);
                using var reservation = f.Journal.TryReserveOperation()!;
                await Done(reservation.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                await Done(reservation.AppendAsync(new CommitIntended(id, target, f.Host.Current, recovery), JournalSlot.Normal));
                if (finalReason != null)
                    await Done(reservation.AppendAsync(new SaveOperationFinished(id, SubmissionKnowledge.Submitted, finalReason,
                        false, false), JournalSlot.Terminal));
                return key;
            }
        }

        private static async Task InterruptedOverwriteRecoversBeforeSealing()
        {
            Program.Stage = "interrupted overwrite reconciles once on the current game thread before sealing";
            using var f = new Fixture();
            var target = new LocalSaveTarget("原档", 4096, previous: new LocalSaveVersion(new string('1', 32), 2048, new string('b', 64)));
            var evidence = new SaveOverwriteRecovery(new string('2', 32), new string('3', 32), 96, 1024);
            var key = await Seed();
            f.Host.State = NativeHostState.Ended;
            await f.Reopen(sealRecovery: false, recoverLocalSaves: true);
            f.Context.EnterLoading();
            var sealing = f.Ops.SealRecoveryAsync();
            int attempts = 0;
            var registered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Recovery never invokes the old save.");
            f.Ops.AdvanceScheduledOperation(noSave, recover: Recover);
            Check(attempts == 0 && !sealing.IsCompleted && !f.Ops.IsRecoveryReady, "loading waits for a stable native scope and keeps new writes closed");
            f.Context.EnterMenu();
            f.Ops.AdvanceScheduledOperation(noSave, recover: Recover);
            f.Ops.AdvanceScheduledOperation(noSave, recover: Recover);
            try
            {
                Check(attempts == 1 && !sealing.IsCompleted && f.Fold().Operations.Single().SaveFinal == null,
                    "the original recovery owns one game attempt and no terminal is written before native registration");
            }
            finally { registered.TrySetResult(true); }
            await Program.MustComplete(sealing);
            await f.Reopen();
            var after = f.Ops.Lookup(key, f.Subject);
            Check(f.Ops.IsRecoveryReady && after.State == "unknown" && after.Save?.ReasonCode == "SAVE_OVERWRITE_ORIGINAL_VERIFIED" &&
                after.Save.NativeReturnValue == null && after.Save.Artifact == null,
                "recovery persists successful original verification without inventing the old native save result");
            Check(await f.Ops.TryRetireAsync() == OperationRetentionOutcome.Installed &&
                f.Ops.Lookup(key, f.Subject).Reason == "RETENTION_NOT_COVERED", "verified old package and completed cleanup release rotation obligation");

            var interrupted = await Seed();
            await f.Reopen(sealRecovery: false, recoverLocalSaves: true);
            sealing = f.Ops.SealRecoveryAsync();
            await Program.MustComplete(f.Ops.CloseAsync());
            Check(sealing.IsCompleted && attempts == 1, "stopping cancels work not claimed by the game thread");
            await f.Reopen(sealRecovery: false, recoverLocalSaves: true);
            Check(f.Ops.Lookup(interrupted, f.Subject).OverwriteRecovery?.OuterCid == evidence.OuterCid &&
                f.Fold().Operations.Single().SaveFinal == null, "stopping before native work retains a restartable recovery record");
            var completing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<bool>? activeScope = null;
            sealing = f.Ops.SealRecoveryAsync();
            f.Ops.AdvanceScheduledOperation(noSave, recover: (_, _, _, _, current) =>
            {
                activeScope = current;
                return completing.Task;
            });
            var closing = f.Ops.CloseAsync();
            try
            {
                Check(activeScope?.Invoke() == false && !closing.IsCompleted && !sealing.IsCompleted,
                    "stopping a claimed recovery invalidates its scope and joins the exact native task");
            }
            finally { completing.TrySetResult(false); }
            await Program.MustComplete(closing);
            f.Host.State = NativeHostState.Alive;
            await f.Reopen(sealRecovery: false, recoverLocalSaves: true);
            await Program.MustComplete(f.Ops.SealRecoveryAsync());
            Check(f.Ops.HasNativeFence && f.Ops.Lookup(interrupted, f.Subject).Save?.ReasonCode == "RECOVERY_SEALED",
                "a live original host stays fenced and is never handed to the native recovery queue");

            f.Host.State = NativeHostState.Ended;
            await f.Reopen(sealRecovery: false, recoverLocalSaves: true);
            var beforeConflict = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
            sealing = f.Ops.SealRecoveryAsync();
            f.Ops.AdvanceScheduledOperation(noSave, recover: (_, _, _, _, _) => Task.FromResult(false));
            await Program.MustComplete(sealing);
            Check(f.Ops.IsRecoveryReady && f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == beforeConflict &&
                f.Ops.Lookup(interrupted, f.Subject).Save?.ReasonCode == "RECOVERY_SEALED",
                "an unconfirmed retry leaves the exact old terminal for a later startup without using a frame");

            using var flush = new ControlledFlush();
            await f.Reopen(sealRecovery: false, recoveryDurability: flush, recoverLocalSaves: true);
            var before = f.Journal.CaptureConfirmedPrefix()!;
            var originalFinal = f.Fold().Operations.Single().FinalSequence;
            Check(!f.Ops.IsRecoveryReady, "unfinished recovery is gated even with an existing operation terminal");
            sealing = f.Ops.SealRecoveryAsync();
            flush.Arm(1);
            try
            {
                f.Ops.AdvanceScheduledOperation(noSave, recover: (id, _, proof, scope, current) =>
                    Task.FromResult(id == interrupted.RequestId && proof.DataAssetId == evidence.DataAssetId && scope.State == "ready" && current()));
                await Program.MustComplete(flush.Entered.Task);
                Check(f.Ops.Lookup(interrupted, f.Subject).Save?.ReasonCode == "RECOVERY_SEALED" &&
                    f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == before.ThroughSequence,
                    "recovery is not published and cannot change the sealed result before Flush acknowledgment");
            }
            finally { flush.Release.Set(); }
            await Program.MustComplete(sealing);
            await f.Reopen(sealRecovery: false, recoverLocalSaves: true);
            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            var verified = f.Fold().Operations.Single();
            var version9 = prefix.Records.Last();
            Check(f.Ops.IsRecoveryReady && prefix.ThroughSequence == before.ThroughSequence + 1 && version9.SchemaRevision == 9 &&
                verified.MutationFinal?.ReasonCode == "RECOVERY_SEALED" && verified.FinalSequence == originalFinal &&
                f.Ops.Lookup(interrupted, f.Subject).Save?.ReasonCode == "SAVE_OVERWRITE_ORIGINAL_VERIFIED",
                "reopen uses one new frame and retains the exact original terminal");
            var duplicate = new JournalRecord(version9.Sequence + 1, EnvironmentId, version9.Entry, 9);
            Check(!JournalFactsFold.FoldMixed(prefix.Records.Concat(new[] { duplicate }).ToArray()).AllRecordsValid &&
                !JournalFactsFold.FoldMixed(prefix.Records.Take(3).Append(new JournalRecord(4, EnvironmentId, version9.Entry, 9)).ToArray()).AllRecordsValid,
                "verification needs an eligible existing terminal and cannot be recorded twice");
            var knownFailure = new SaveOperationFinished(interrupted.RequestId, SubmissionKnowledge.Submitted,
                "SAVE_OVERWRITE_RECOVERY_RETAINED", false, false);
            var observed = JournalFactsFold.FoldMixed(prefix.Records.Select(record => record.Sequence == originalFinal
                ? new JournalRecord(record.Sequence, EnvironmentId, knownFailure, 4) : record).ToArray());
            var observedSave = observed.Operations.Single().SaveFinal;
            Check(observed.AllRecordsValid && observedSave?.State == "failed" && observedSave.NativeReturnValue == false &&
                observedSave.CompletionEventSuccess == false && observedSave.ReasonCode == "SAVE_OVERWRITE_ORIGINAL_VERIFIED",
                "a confirmed recovery keeps a previously observed native failure and completion event");
            var history = f.PublishAndRead(HistoryProjection.FromMixedConfirmedPrefix(prefix, EnvironmentId,
                Program.ProductVersion, f.Context.Read().InstanceId, new string('e', 64), 1024));
            Check(history.Select(interrupted).Save?.Receipt.ReasonCode == "SAVE_OVERWRITE_ORIGINAL_VERIFIED" &&
                history.Select(interrupted).Save?.Receipt.Submission == SubmissionKnowledge.Unknown &&
                await f.Ops.TryRetireAsync() == OperationRetentionOutcome.Installed,
                "checkpoint retains the original submission facts and verified recovery releases the record as one group");

            var older = await Seed();
            var latest = await Seed();
            await f.Reopen(sealRecovery: false, recoverLocalSaves: true);
            sealing = f.Ops.SealRecoveryAsync();
            string? attempted = null;
            var latestFrame = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var observedOlder = f.Ops.Lookup(older, f.Subject);
            // The older missing terminal can use its ordinary asynchronous flush first.
            for (int i = 0; i < 100 && attempted == null && !sealing.IsCompleted; i++)
            {
                f.Ops.AdvanceScheduledOperation(noSave, recover: (id, _, _, _, _) =>
                {
                    attempted = id;
                    return latestFrame.Task;
                });
                if (attempted == null) await Task.Delay(10);
            }
            try { Check(attempted == latest.RequestId, "the latest commit for the same local name owns the automatic recovery attempt"); }
            finally { latestFrame.TrySetResult(true); }
            await Program.MustComplete(sealing);
            Check(f.Ops.Lookup(older, f.Subject).Save?.ReasonCode == "RECOVERY_SEALED" &&
                f.Ops.Lookup(latest, f.Subject).Save?.ReasonCode == "SAVE_OVERWRITE_ORIGINAL_VERIFIED" && observedOlder.State == "unknown" &&
                await f.Ops.TryRetireAsync() == OperationRetentionOutcome.NoEligible,
                "a superseded recovery point retains its original evidence and cannot fill the newer original path");

            Task<bool> Recover(string id, LocalSaveTarget selected, SaveOverwriteRecovery proof,
                WorldContextSnapshot scope, Func<bool> isCurrent)
            {
                attempts++;
                Check(id == key.RequestId && selected.Previous?.Sha256 == target.Previous!.Sha256 &&
                    proof.OuterCid == evidence.OuterCid && scope.State == "menu" && isCurrent(), "original safe point carries exact recovery scope and data");
                return registered.Task;
            }

            async Task<SubmissionKey> Seed()
            {
                string id = Guid.NewGuid().ToString("N");
                var originalKey = new SubmissionKey("prior-save-context", id);
                var source = f.Context.Read();
                var subject = f.Subject;
                var accepted = new OperationIntent(id, source.InstanceId, originalKey, OperationCommandHash.Compute(source, target),
                    subject.ProfileId, subject.AuthorityEpoch, subject.Epoch, source, target, subject.ProfileInstanceId);
                using var credits = f.Journal.TryReserveOperation()!;
                await Done(credits.AppendAsync(new OperationAccepted(accepted), JournalSlot.Normal));
                await Done(credits.AppendAsync(new CommitIntended(id, target, f.Host.Current, evidence), JournalSlot.Normal));
                return originalKey;
            }
        }

        private static async Task SimulationSpeedUsesOneShotAuthority()
        {
            Program.Stage = "simulation speed shares safe-point admission, journal and native authorization";
            Program.Expect<ArgumentOutOfRangeException>(() => new SimulationSpeedTarget(3)); checks++;
            using var flush = new ControlledFlush();
            using var f = new Fixture(flush);
            var subject = f.Subject;
            var speed = new SimulationSpeedTarget(4);
            var key = f.Key("selected-speed");
            var operation = f.Ops.BeginScheduledOperation(key, speed, subject);
            string id = operation.OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(id));
            Check(f.Ops.BeginScheduledOperation(key, new SimulationSpeedTarget(4), subject).OperationId == id,
                "the same selected speed joins its original submission");
            RejectRead(() => f.Ops.BeginScheduledOperation(key, new SimulationSpeedTarget(2), subject), "IDEMPOTENCY_CONFLICT");
            int invocations = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("A speed change does not call Save.");
            flush.Arm(1);
            try
            {
                f.Ops.AdvanceScheduledOperation(noSave, simulation: Select);
                await Program.MustComplete(flush.Entered.Task);
                f.Ops.AdvanceScheduledOperation(noSave, simulation: Select);
                Check(invocations == 0, "the time UI is untouched before the commit intent is confirmed");
            }
            finally { flush.Release.Set(); }
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(noSave, simulation: Select);
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(noSave, simulation: Select);
            var verified = f.Ops.Lookup(key, subject);
            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(invocations == 1 && verified.SimulationTarget?.Speed == 4 && verified.Simulation?.SelectedSpeed == 4 &&
                verified.Load == null && verified.State == "succeeded" && verified.Durability == "durable" &&
                prefix.Records.Skip(1).All(row => row.SchemaRevision == 10), "one native call and a typed durable selected speed, without a fake load result");
            var wrong = new JournalRecord(prefix.ThroughSequence, EnvironmentId,
                new SimulationSpeedFinished(id, SubmissionKnowledge.Submitted, "SIMULATION_SELECTED_SPEED_VERIFIED", 2), 10);
            Check(!JournalFactsFold.FoldMixed(prefix.Records.Take(3).Append(wrong).ToArray()).AllRecordsValid,
                "a selected speed for another target cannot prove the operation");

            var pauseKey = f.Key("paused-by-barrier");
            string pauseId = f.Ops.BeginScheduledOperation(pauseKey, new SimulationSpeedTarget(0), subject).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(pauseId));
            f.Ops.AdvanceScheduledOperation(noSave, simulation: Barrier);
            await Program.MustComplete(f.Ops.DrainAsync(pauseId));
            f.Ops.AdvanceScheduledOperation(noSave, simulation: Barrier);
            await Program.MustComplete(f.Ops.DrainAsync(pauseId));
            Check(f.Ops.Lookup(pauseKey, subject).Simulation is { ReasonCode: "SIMULATION_PAUSE_BARRIER", SelectedSpeed: null,
                Submission: SubmissionKnowledge.NotSubmitted }, "native barrier remains a durable rejection without invented speed evidence");
            f.Context.EnterMenu();
            RejectRead(() => f.Ops.BeginScheduledOperation(f.Key("menu-speed"), speed, subject), "CONTEXT_UNAVAILABLE");
            await f.Reopen();
            Check(f.Ops.Lookup(key, subject).Simulation?.SelectedSpeed == 4 && f.Ops.Lookup(pauseKey, subject).State == "failed" && invocations == 1,
                "reopen retains the original speed key and barrier without reapplying either action");

            Task<SimulationSpeedFinished> Select(string operationId, WorldContextSnapshot _, SimulationSpeedTarget target, Action<Action> enter)
            {
                enter(() => invocations++);
                return Task.FromResult(new SimulationSpeedFinished(operationId, SubmissionKnowledge.Submitted,
                    "SIMULATION_SELECTED_SPEED_VERIFIED", target.Speed));
            }

            Task<SimulationSpeedFinished> Barrier(string operationId, WorldContextSnapshot _, SimulationSpeedTarget target, Action<Action> enter) =>
                Task.FromResult(new SimulationSpeedFinished(operationId, SubmissionKnowledge.NotSubmitted, "SIMULATION_PAUSE_BARRIER"));
        }

        private static async Task DevelopmentUnlockWaitsForNativeReadback()
        {
            Program.Stage = "development unlock preserves debit and does not assume effect before native readback";
            using var f = new Fixture();
            var source = f.Context.Read();
            var subject = f.Subject;
            var key = f.Key("development-unlock");
            var target = new DevelopmentUnlockTarget(29, 4, 3);
            RejectRead(() => f.Ops.BeginDevelopmentUnlock(key, target, subject, source.InstanceId, source.Generation - 1), "STALE_CONTEXT");
            string id = f.Ops.BeginDevelopmentUnlock(key, target, subject, source.InstanceId, source.Generation).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(id));
            RejectRead(() => f.Ops.BeginDevelopmentUnlock(key, new DevelopmentUnlockTarget(29, 4, 4), subject, source.InstanceId,
                source.Generation), "IDEMPOTENCY_CONFLICT");

            var terminal = new TaskCompletionSource<DevelopmentUnlockFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Unlock must not save the city.");
            DevelopmentUnlockExecutor unlock = (_, _, _, apply) => {
                apply(() => calls++);
                apply(() => calls++);
                return terminal.Task;
            };
            var verified = new DevelopmentUnlockFinished(id, SubmissionKnowledge.Submitted, "DEVELOPMENT_UNLOCK_VERIFIED",
                new DevelopmentPointReadback(8, 5), unlocked: true);
            try
            {
                f.Ops.AdvanceScheduledOperation(noSave, developmentUnlock: unlock);
                await Program.MustComplete(f.Ops.DrainAsync(id));
                Check(calls == 0, "the native command waits for durable intent");
                f.Ops.AdvanceScheduledOperation(noSave, developmentUnlock: unlock);
                Check(calls == 1 && f.Ops.HasNativeFence && f.Ops.Lookup(key, subject).State == "running",
                    "the native call is one-shot and remains pending until observed");
                RejectRead(() => f.Ops.BeginDevelopmentUnlock(f.Key("second-unlock"), target, subject, source.InstanceId, source.Generation), "OPERATION_ADMISSION_BUSY");
            }
            finally { terminal.TrySetResult(verified); }
            await Program.MustComplete(f.Ops.DrainAsync(id));
            var live = f.Ops.Lookup(key, subject);
            Check(live.State == "succeeded" && live.Durability == "durable" && live.Development?.Points?.Spent == 3,
                "native debit and unlock evidence have durable distinct fields");

            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(prefix.Records.Skip(1).All(row => row.SchemaRevision == 13), "only the new action uses the new journal record revision");
            var contradictory = new JournalRecord(prefix.ThroughSequence, EnvironmentId, new DevelopmentUnlockFinished(id,
                SubmissionKnowledge.Submitted, "DEVELOPMENT_UNLOCK_VERIFIED", new DevelopmentPointReadback(8, 6), true), 13);
            Check(!JournalFactsFold.FoldMixed(prefix.Records.Take(prefix.Records.Count - 1).Append(contradictory).ToArray()).AllRecordsValid,
                "a different debit cannot be attributed to the successful target");
            var history = f.PublishAndRead(HistoryProjection.FromMixedConfirmedPrefix(prefix, EnvironmentId,
                Program.ProductVersion, source.InstanceId, new string('c', 64), 1));
            Check(history.FrameVersion == 8 && history.Select(key).Development?.Receipt.Points?.After == 5 &&
                history.Select(id).Development?.Target.EntityVersion == 4, "published history keeps the original identity and native debit");
            var inconsistent = history.ToContractV8();
            inconsistent.DevelopmentRecords[0].Receipt.Points!.Before = 7;
            Program.Expect<ArgumentException>(() => HistoryProjection.FromContract(inconsistent)); checks++;

            await f.Reopen();
            Check(f.Ops.BeginDevelopmentUnlock(key, target, subject, source.InstanceId, source.Generation).OperationId == id && calls == 1,
                "restart and resubmission read the original result without another purchase");
        }

        private static async Task ObjectNameChangeWaitsForNativeReadback()
        {
            Program.Stage = "object naming retains the requested entity, exact target and verified label";
            using var f = new Fixture();
            var scope = f.Context.Read();
            var key = f.Key("rename-vehicle");
            string name = "北岸" + string.Concat(Enumerable.Repeat("🚆", 31));
            var change = new ObjectNameChangeTarget(42, 7, 99, 3, name);
            foreach (string invalid in new[] { name + "港", "北岸\n港", "  ", "\uD800" })
            {
                Program.Expect<ArgumentException>(() => new ObjectNameChangeTarget(42, 7, 99, 3, invalid));
                checks++;
            }
            Check(new ObjectNameChangeTarget(99, 3, 99, 3, null).Name == null, "clear is represented explicitly");
            RejectRead(() => f.Ops.BeginObjectNameChange(key, change, f.Subject, scope.InstanceId, scope.Generation - 1), "STALE_CONTEXT");
            var dispatcher = new SnapshotCapabilityDispatcher(f.Context, Program.ProductVersion, f.Ops, enableSaves: true);
            var arguments = new JObject
            {
                ["submissionKey"] = new JObject { ["writeContextId"] = key.WriteContextId, ["requestId"] = key.RequestId },
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["object"] = new JObject { ["index"] = 42, ["version"] = 7 },
                ["expectedTarget"] = new JObject { ["index"] = 99, ["version"] = 3 },
                ["name"] = name
            };
            var accepted = Contracts.ContractCodec.DecodeSaveCreateResult(dispatcher.ExecuteWriteAdmission("objects.name.set", arguments, f.Subject));
            string id = accepted.OperationId;
            Check(accepted.SubmissionKey.RequestId == key.RequestId, "registered rename admission echoes its submission key");
            await Program.MustComplete(f.Ops.DrainAsync(id));
            RejectRead(() => f.Ops.BeginObjectNameChange(key, new ObjectNameChangeTarget(42, 7, 99, 4, name),
                f.Subject, scope.InstanceId, scope.Generation), "IDEMPOTENCY_CONFLICT");

            var terminal = new TaskCompletionSource<ObjectNameChangeFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Rename must not save the city.");
            ObjectNameChangeExecutor rename = (_, _, _, apply) =>
            {
                apply(() => calls++);
                apply(() => calls++);
                return terminal.Task;
            };
            try
            {
                f.Ops.AdvanceScheduledOperation(noSave, objectName: rename);
                await Program.MustComplete(f.Ops.DrainAsync(id));
                Check(calls == 0, "rename waits for the flushed commit intent");
                f.Ops.AdvanceScheduledOperation(noSave, objectName: rename);
                Check(calls == 1 && f.Ops.Lookup(key, f.Subject).State == "running", "one call awaits actual readback");
            }
            finally
            {
                terminal.TrySetResult(new ObjectNameChangeFinished(id, SubmissionKnowledge.Submitted,
                    "OBJECT_NAME_VERIFIED", new ObjectNameReadback(name, name)));
            }
            await Program.MustComplete(f.Ops.DrainAsync(id));
            var lookup = f.Ops.Lookup(key, f.Subject);
            Check(lookup.State == "succeeded" && lookup.Durability == "durable" &&
                lookup.ObjectNameTarget is { RequestedIndex: 42, RequestedVersion: 7, TargetIndex: 99, TargetVersion: 3 } &&
                lookup.ObjectName?.Readback?.NativeLabel == name, "durable lookup preserves actual identity and Unicode evidence");

            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(prefix.Records.Skip(1).All(row => row.SchemaRevision == 20), "rename frames use the explicit new revision");
            var projection = f.PublishAndRead(HistoryProjection.FromMixedConfirmedPrefix(prefix, EnvironmentId,
                Program.ProductVersion, scope.InstanceId, new string('c', 64), 1));
            Check(projection.FrameVersion == 13 && projection.Select(key).ObjectName != null &&
                projection.ToContractV13().ObjectNameRecords.Single().Receipt.Readback?.NativeLabel == name,
                "checkpoint publication preserves the actual name by original key");
            var query = new JObject { ["selector"] = new JObject { ["kind"] = "operationId", ["operationId"] = id } };
            var live = Contracts.ContractCodec.DecodeOperationLookupV18(dispatcher.Execute("operations.get", "19", query, f.Subject)).Result;
            Check(live is Contracts.OperationLookupV18ResultLive { Lookup: Contracts.OperationLookupV18ResultLiveLookupObjectNameFound
                { SourceContext: { InstanceId: var origin }, State: "succeeded", Receipt: { Readback: { NativeLabel: var label } } } } &&
                origin == scope.InstanceId && label == name, "live query exposes the original scope and verified label");
            var inconsistent = new JournalRecord(prefix.ThroughSequence, EnvironmentId, new ObjectNameChangeFinished(id,
                SubmissionKnowledge.Submitted, "OBJECT_NAME_VERIFIED", new ObjectNameReadback("别的名称", "别的名称")), 20);
            Check(!JournalFactsFold.FoldMixed(prefix.Records.Take(prefix.Records.Count - 1).Append(inconsistent).ToArray()).AllRecordsValid,
                "a readback for another name cannot prove the original command");

            await f.Reopen();
            Check(f.Ops.BeginObjectNameChange(key, change, f.Subject, scope.InstanceId, scope.Generation).OperationId == id &&
                f.Ops.Lookup(key, f.Subject).ObjectName?.Readback?.CustomName == name && calls == 1, "restart recovers the original outcome");

            var clearKey = f.Key("clear-object-name");
            var clear = new ObjectNameChangeTarget(42, 7, 99, 3, null);
            RejectRead(() => f.Ops.BeginObjectNameChange(clearKey, clear, f.Subject, scope.InstanceId, scope.Generation), "STALE_CONTEXT");
            var current = f.Context.Read();
            string clearId = f.Ops.BeginObjectNameChange(clearKey, clear, f.Subject, current.InstanceId, current.Generation).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(clearId));
            ObjectNameChangeExecutor endedWithoutReadback = (operationId, _, _, apply) =>
            {
                apply(() => calls++);
                return Task.FromResult(new ObjectNameChangeFinished(operationId, SubmissionKnowledge.Submitted, "OBJECT_NAME_UNCONFIRMED"));
            };
            f.Ops.AdvanceScheduledOperation(noSave, objectName: endedWithoutReadback);
            await Program.MustComplete(f.Ops.DrainAsync(clearId));
            f.Ops.AdvanceScheduledOperation(noSave, objectName: endedWithoutReadback);
            await Program.MustComplete(f.Ops.DrainAsync(clearId));
            var unconfirmed = f.Ops.Lookup(clearKey, f.Subject);
            Check(calls == 2 && unconfirmed.State == "unknown" && unconfirmed.MayHaveApplied && !f.Ops.HasNativeFence &&
                unconfirmed.ObjectName is { Submission: SubmissionKnowledge.Submitted, Readback: null },
                "physically ended execution can release its fence without inventing readback");

            var cleared = new JournalRecord(1, EnvironmentId, new ObjectNameChangeFinished(clearId, SubmissionKnowledge.Submitted,
                "OBJECT_NAME_VERIFIED", new ObjectNameReadback(null, "原版名称")), 20);
            var frame = JournalFrameCodec.EncodeMixed(cleared, out int length);
            try
            {
                using var stream = new MemoryStream(frame, 0, length, writable: false);
                Check(JournalFrameCodec.ReadMixed(stream)?.Entry is ObjectNameChangeFinished
                    { Readback: { CustomName: null, NativeLabel: "原版名称" } }, "verified clear preserves the explicit null and native label");
            }
            finally { Array.Clear(frame, 0, frame.Length); }
        }

        private static async Task ZonePaintUsesOriginalCandidateAndOneShotAuthority()
        {
            Program.Stage = "zone paint durable key and exact selection";
            using var flush = new ControlledFlush();
            using var f = new Fixture(flush);
            var scope = f.Context.Read();
            var key = f.Key("paint-shape");
            string version = new string('a', 64);
            var target = Paint(scope, 24.125, version);
            RejectRead(() => f.Ops.BeginZonePaint(key, Paint(scope, 24.125, version, otherLoad: true), f.Subject), "STALE_CONTEXT");
            string id = f.Ops.BeginZonePaint(key, target, f.Subject).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(id));
            RejectRead(() => f.Ops.BeginZonePaint(key, Paint(scope, 24.25, version), f.Subject), "IDEMPOTENCY_CONFLICT");
            RejectRead(() => f.Ops.BeginZonePaint(key, Paint(scope, 24.125, new string('b', 64)), f.Subject), "IDEMPOTENCY_CONFLICT");

            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Zone paint must not save the city.");
            ZonePaintExecutor paint = (operationId, source, command, apply) =>
            {
                Check(operationId == id && source.InstanceId == scope.InstanceId && source.Generation == scope.Generation &&
                    source.CityId == scope.CityId && command.CandidateVersion == version,
                    "the scheduled executor receives the authorized selection and current loading scope");
                apply(() => calls++);
                apply(() => calls++);
                return new ZonePaintFinished(operationId, SubmissionKnowledge.Submitted, "ZONE_PAINT_VERIFIED", 3, 3);
            };
            flush.Arm(1);
            try
            {
                f.Ops.AdvanceScheduledOperation(noSave, zonePaint: paint);
                await Program.MustComplete(flush.Entered.Task);
                f.Ops.AdvanceScheduledOperation(noSave, zonePaint: paint);
                Check(calls == 0, "a native edit cannot start while its commit intent is waiting to flush");
            }
            finally { flush.Release.Set(); }
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(noSave, zonePaint: paint);
            await Program.MustComplete(f.Ops.DrainAsync(id));
            var lookup = f.Ops.Lookup(key, f.Subject);
            Check(calls == 1 && lookup.State == "succeeded" && lookup.Durability == "durable" &&
                lookup.ZonePaint is { PlannedCells: 3, VerifiedCells: 3 },
                "the original key retains verified cells and authorizes one native call");
            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(prefix.Records.Skip(1).All(row => row.SchemaRevision == 21),
                "accepted, commit intent and terminal use the bounded zone paint record");

            await f.Reopen();
            lookup = f.Ops.Lookup(key, f.Subject);
            Check(lookup.ZonePaintTarget?.Selection.ToQuery().Points[1].X == 24.125 &&
                lookup.ZonePaint?.VerifiedCells == 3 && f.Ops.BeginZonePaint(key, target, f.Subject).OperationId == id && calls == 1,
                "reopen recovers the exact polygon and result without resubmission");

            var interruptedKey = f.Key("paint-interrupted");
            var interrupted = Paint(f.Context.Read(), 16, version);
            string interruptedId = f.Ops.BeginZonePaint(interruptedKey, interrupted, f.Subject).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(interruptedId));
            ZonePaintExecutor interruptedPaint = (_, _, _, apply) =>
            {
                apply(() => { calls++; throw new IOException("Synthetic failure after entering the native edit."); });
                throw new InvalidOperationException("The expected edit did not run.");
            };
            f.Ops.AdvanceScheduledOperation(noSave, zonePaint: interruptedPaint);
            await Program.MustComplete(f.Ops.DrainAsync(interruptedId));
            f.Ops.AdvanceScheduledOperation(noSave, zonePaint: interruptedPaint);
            await Program.MustComplete(f.Ops.DrainAsync(interruptedId));
            await f.Reopen();
            var unknown = f.Ops.Lookup(interruptedKey, f.Subject);
            Check(unknown.State == "unknown" && unknown.MayHaveApplied && unknown.Durability == "durable" &&
                unknown.ZonePaint is { Submission: SubmissionKnowledge.Unknown, VerifiedCells: null } &&
                f.Ops.BeginZonePaint(interruptedKey, interrupted, f.Subject).OperationId == interruptedId && calls == 2,
                "an interruption after the native call retains uncertainty and the same request on restart");

            var supersededKey = f.Key("paint-after-load");
            string supersededId = f.Ops.BeginZonePaint(supersededKey, Paint(f.Context.Read(), 8, version), f.Subject).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(supersededId));
            ZonePaintExecutor supersededPaint = (operationId, _, _, apply) =>
            {
                f.Ready("city-b");
                apply(() => calls++);
                return new ZonePaintFinished(operationId, SubmissionKnowledge.NotSubmitted, "ZONE_PAINT_CONTEXT_CHANGED");
            };
            f.Ops.AdvanceScheduledOperation(noSave, zonePaint: supersededPaint);
            await Program.MustComplete(f.Ops.DrainAsync(supersededId));
            f.Ops.AdvanceScheduledOperation(noSave, zonePaint: supersededPaint);
            await Program.MustComplete(f.Ops.DrainAsync(supersededId));
            var rejected = f.Ops.Lookup(supersededKey, f.Subject);
            Check(calls == 2 && !rejected.MayHaveApplied && rejected.ZonePaint?.ReasonCode == "ZONE_PAINT_CONTEXT_CHANGED",
                "loading another city between preparation and the guarded write prevents the native call");

            static ZonePaintTarget Paint(WorldContextSnapshot source, double width, string candidateVersion, bool otherLoad = false)
            {
                var query = new Contracts.ZonePaintQuery {
                    Scope = new Contracts.ZonePaintQueryScope {
                        InstanceId = source.InstanceId, Generation = (source.Generation + (otherLoad ? 1 : 0)).ToString()
                    },
                    Points = new List<Contracts.ZonePaintQueryPointsItem> {
                        new Contracts.ZonePaintQueryPointsItem { X = 0, Z = 0 },
                        new Contracts.ZonePaintQueryPointsItem { X = width, Z = 0 },
                        new Contracts.ZonePaintQueryPointsItem { X = width, Z = 16 }
                    },
                    Target = new Contracts.ZonePaintQueryTarget {
                        Id = 17, Prefab = new Contracts.ZonePaintQueryTargetPrefab { Index = 71, Version = 5 }
                    }
                };
                return new ZonePaintTarget(ZonePaintSelection.Create(query)!, candidateVersion);
            }
        }

        internal static async Task<int> RunRoadZoningAsync()
        {
            int firstCheck = checks;
            Program.Stage = "road zoning rejects occupied cells before invoking the game";
            var history = new FrozenHistory();
            using var f = new Fixture(history: history);
            string candidate = new string('a', 64);
            var source = f.Context.Read();
            var query = new Contracts.RoadZoningPreflightQuery {
                Scope = new() { InstanceId = source.InstanceId, Generation = source.Generation.ToString() },
                Edge = new() { Index = 41, Version = 7 }, EnabledSides = "left"
            };
            var target = new RoadZoningTarget(query, candidate);
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Road zoning cannot save the city.");
            int writes = 0;

            var protectedKey = f.Key("zoning-occupied");
            string protectedId = f.Ops.BeginRoadZoning(protectedKey, target, f.Subject).OperationId!;
            await Finish(protectedId, (id, _, actual, apply) => {
                var current = Readback(actual);
                current.Right.OccupiedCellCount = 1;
                return Refuse(id, apply(current, () => writes++));
            });
            Check(writes == 0 && f.Ops.Lookup(protectedId, f.Subject) is {
                State: "failed", MayHaveApplied: false, RoadZoning: { Receipt: { ReasonCode: "ROAD_ZONING_OCCUPIED" } }
            }, "existing occupied cells on the side being disabled prevent the native upgrade");

            Program.Stage = "road zoning persists stale preview refusals";
            var changedKey = f.Key("zoning-changed");
            string changedId = f.Ops.BeginRoadZoning(changedKey, target, f.Subject).OperationId!;
            await Finish(changedId, (id, _, actual, apply) => {
                var current = Readback(actual);
                current.CandidateVersion = new string('b', 64);
                return Refuse(id, apply(current, () => writes++));
            });
            Check(writes == 0 && f.Ops.Lookup(changedId, f.Subject) is {
                State: "failed", MayHaveApplied: false, RoadZoning: { Receipt: { ReasonCode: "ROAD_ZONING_PREVIEW_CHANGED" } }
            }, "a different current digest is recorded without touching the game");

            Program.Stage = "road zoning binds actual preview and one durable native invocation";
            var key = f.Key("zoning-success");
            string operationId = f.Ops.BeginRoadZoning(key, target, f.Subject).OperationId!;
            RejectRead(() => f.Ops.BeginRoadZoning(key, new RoadZoningTarget(query, new string('b', 64)), f.Subject), "IDEMPOTENCY_CONFLICT");
            query.EnabledSides = "right";
            RejectRead(() => f.Ops.BeginRoadZoning(key, new RoadZoningTarget(query, candidate), f.Subject), "IDEMPOTENCY_CONFLICT");
            query.EnabledSides = "left";
            query.Edge.Version++;
            RejectRead(() => f.Ops.BeginRoadZoning(key, new RoadZoningTarget(query, candidate), f.Subject), "IDEMPOTENCY_CONFLICT");
            query.Edge.Version--;
            var readback = new TaskCompletionSource<RoadZoningFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
            RoadZoningExecutor executeOnce = (id, original, actual, apply) => {
                Check(original.InstanceId == source.InstanceId && original.Generation == source.Generation &&
                    original.CityId == source.CityId && actual.EdgeVersion == 7 && actual.EnabledSides == "left",
                    "the executor receives the frozen directed edge and desired sides");
                var current = Readback(actual);
                current.Left.OccupiedCellCount = 1;
                current.NetAmount = 50;
                Check(apply(current, () => writes++) == "ROAD_ZONING_PREVIEW_CHANGED" && writes == 0,
                    "a priced result cannot reuse the quoted zero-cost preview");
                current.NetAmount = 0;
                Check(apply(current, () => writes++) == null &&
                    apply(current, () => writes++) == "COMMIT_GUARD_REJECTED",
                    "the unchanged occupied side stays enabled and the durable intent can invoke only once");
                return readback.Task;
            };
            await AdvanceToNative(operationId, executeOnce);
            Task drain = f.Ops.DrainAsync(operationId);
            Check(!drain.IsCompleted && f.Ops.HasNativeFence &&
                f.Ops.Lookup(key, f.Subject) is { State: "running", MayHaveApplied: true },
                "the accepted edit remains fenced until the game's later readback");
            f.Ops.AdvanceScheduledOperation(noSave, roadZoning: UnexpectedNativeCall);
            Check(writes == 1, "a second tick waits for readback without replaying the native apply");
            readback.SetResult(new RoadZoningFinished(operationId, SubmissionKnowledge.Submitted, "ROAD_ZONING_APPLIED",
                target.EnabledSides, cellsVerified: true, entrancesVerified: true));
            await Program.MustComplete(drain);
            Check(f.Ops.Lookup(key, f.Subject) is {
                State: "succeeded", Durability: "durable", RoadZoning: { Receipt: {
                    ObservedEnabledSides: "left", CellsVerified: true, EntrancesVerified: true } }
            }, "success records the desired setting, cell verification and entrance verification");

            Program.Stage = "road zoning distinguishes an old decision from a stale scope";
            var pending = f.Ops.BeginRoadZoning(f.Key("zoning-pending"), target, f.Subject);
            await Program.MustComplete(f.Ops.DrainAsync(pending.OperationId!));
            f.Ops.AdvanceScheduledOperation(noSave, roadZoning: UnexpectedNativeCall);
            await Program.MustComplete(f.Ops.DrainAsync(pending.OperationId!));
            f.Ready("city-b");
            f.Ops.AdvanceScheduledOperation(noSave, roadZoning: UnexpectedNativeCall);
            await Program.MustComplete(f.Ops.DrainAsync(pending.OperationId!));
            RejectRead(() => f.Ops.BeginRoadZoning(f.Key("zoning-after-load"), target, f.Subject), "STALE_CONTEXT");
            Check(f.Ops.Lookup(pending.OperationId!, f.Subject) is { State: "failed", MayHaveApplied: false,
                RoadZoning: { Receipt: { ReasonCode: "COMMIT_GUARD_REJECTED" } } },
                "even after commit intent is durable, a city load prevents an old operation from reaching native execution");
            Check(f.Ops.BeginRoadZoning(key, target, f.Subject).OperationId == operationId && writes == 1,
                "the old key retains its original result after a load");

            Program.Stage = "road zoning preserves an unknown native result across restart";
            query.Scope.Generation = f.Context.Read().Generation.ToString();
            var uncertainTarget = new RoadZoningTarget(query, candidate);
            var uncertainKey = f.Key("zoning-uncertain");
            string uncertainId = f.Ops.BeginRoadZoning(uncertainKey, uncertainTarget, f.Subject).OperationId!;
            await Finish(uncertainId, (_, _, actual, apply) => {
                apply(Readback(actual), () => {
                    writes++;
                    throw new InvalidOperationException("The native result was lost after invocation.");
                });
                throw new InvalidOperationException("The fixture must reach the simulated native call.");
            });
            Check(writes == 2 && f.Ops.Lookup(uncertainKey, f.Subject) is {
                State: "unknown", MayHaveApplied: true, RoadZoning: { Receipt: { Submission: SubmissionKnowledge.Unknown } }
            }, "a thrown native invocation leaves a typed uncertain result, never a safe retry");

            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(prefix.Records.Count == 16 && prefix.Records.Skip(1).All(row => row.SchemaRevision == 26) &&
                f.Fold().AllRecordsValid, "the existing mixed journal stores acceptance, intent and terminal for every road zoning decision");
            var wrongReadback = prefix.Records.Select(row => row.Entry is RoadZoningFinished result && result.OperationId == operationId
                ? new JournalRecord(row.Sequence, EnvironmentId, new RoadZoningFinished(operationId, SubmissionKnowledge.Submitted,
                    "ROAD_ZONING_APPLIED", "right", cellsVerified: true, entrancesVerified: true), 26)
                : row).ToArray();
            Check(!JournalFactsFold.FoldMixed(wrongReadback).AllRecordsValid,
                "replay rejects a success claiming that the opposite side was applied");
            history.Value = f.PublishAndRead(HistoryProjection.FromMixedConfirmedPrefix(prefix, EnvironmentId,
                Program.ProductVersion, f.Context.Read().InstanceId, new string('c', 64), 1));
            Check(history.Value.FrameVersion == 19 && history.Value.Select(key).RoadZoning != null &&
                history.Value.Select(uncertainId).RoadZoning != null &&
                history.Value.ToContractV19().RoadZoningRecords.Single(row => row.OperationId == uncertainId)
                    .SubmissionKey.RequestId == uncertainKey.RequestId,
                "atomic checkpoint reload preserves both selectors and terminal identities");
            var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = new JObject {
                ["writeContextId"] = uncertainKey.WriteContextId, ["requestId"] = uncertainKey.RequestId } };
            var dispatcher = new SnapshotCapabilityDispatcher(f.Context, Program.ProductVersion, f.Ops);
            var historical = new JObject { ["selector"] = selector, ["source"] = "history" };
            Check(Contracts.ContractCodec.DecodeOperationLookupV24(dispatcher.Execute("operations.get", "25", historical, f.Subject)).Result
                is Contracts.OperationLookupV24ResultHistory { Access: "activeAuthority",
                    Lookup: Contracts.OperationLookupV24ResultHistoryLookupRoadZoningFound { Record: { Receipt: {
                        ObservedEnabledSides: null, SubmissionKnowledge: "unknown" } } } },
                "active authority serves the checkpoint with its uncertain original receipt");
            Check(Contracts.ContractCodec.DecodeOperationLookupV24(dispatcher.Execute("operations.get", "25",
                new JObject { ["selector"] = selector }, f.Subject)).Result is Contracts.OperationLookupV24ResultLive {
                    Lookup: Contracts.OperationLookupV24ResultLiveLookupRoadZoningFound { State: "unknown", MayHaveApplied: true,
                        Target: { Query: { EnabledSides: "left" } } } },
                "live query retains the submitted sides and uncertainty across the same selector");
            await f.Reopen();
            Check(f.Ops.BeginRoadZoning(key, target, f.Subject).OperationId == operationId &&
                f.Ops.Lookup(operationId, f.Subject) is { State: "succeeded", RoadZoning: { Receipt: { ObservedEnabledSides: "left" } } } &&
                f.Ops.BeginRoadZoning(uncertainKey, uncertainTarget, f.Subject) is { State: "unknown", MayHaveApplied: true } &&
                f.Ops.Lookup(protectedKey, f.Subject).RoadZoning?.Receipt?.ReasonCode == "ROAD_ZONING_OCCUPIED" &&
                f.Ops.Lookup(changedKey, f.Subject).RoadZoning?.Receipt?.ReasonCode == "ROAD_ZONING_PREVIEW_CHANGED" &&
                f.Fold().AllRecordsValid && writes == 2, "file reopen keeps both original results without native replay");
            await CheckSettlementHistory();
            return checks - firstCheck;

            async Task Finish(string id, Func<string, WorldContextSnapshot, RoadZoningTarget,
                Func<Contracts.RoadZoningPreflightResultV4, Action, string?>, RoadZoningFinished> execute)
            {
                await AdvanceToNative(id, (op, scope, frozen, apply) => Task.FromResult(execute(op, scope, frozen, apply)));
                await Program.MustComplete(f.Ops.DrainAsync(id));
            }

            async Task AdvanceToNative(string id, RoadZoningExecutor execute)
            {
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(noSave, roadZoning: execute);
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(noSave, roadZoning: execute);
            }

            async Task CheckSettlementHistory()
            {
                Program.Stage = "road zoning records signed settlement independent of later road readback";
                var current = f.Context.Read();
                var pricedQuery = new Contracts.RoadZoningPreflightQuery {
                    Scope = new() { InstanceId = current.InstanceId, Generation = current.Generation.ToString() },
                    Edge = new() { Index = 41, Version = 7 }, EnabledSides = "left"
                };
                var charge = new RoadZoningTarget(pricedQuery, candidate, 250);
                var refund = new RoadZoningTarget(pricedQuery, candidate, -100);
                var chargeKey = f.Key("zoning-charge");
                string chargedId = f.Ops.BeginRoadZoning(chargeKey, charge, f.Subject).OperationId!;
                RejectRead(() => f.Ops.BeginRoadZoning(chargeKey, new RoadZoningTarget(pricedQuery, candidate, 251), f.Subject), "IDEMPOTENCY_CONFLICT");
                await Finish(chargedId, (id, _, actual, apply) => {
                    Check(apply(Readback(actual), () => writes++) == null, "the scheduled write admits the exact priced preview");
                    return new RoadZoningFinished(id, SubmissionKnowledge.Submitted, "ROAD_ZONING_APPLIED",
                        actual.EnabledSides, cellsVerified: true, entrancesVerified: true, settledNetAmount: 250);
                });

                var refundKey = f.Key("zoning-capped-refund");
                string refundedId = f.Ops.BeginRoadZoning(refundKey, refund, f.Subject).OperationId!;
                await Finish(refundedId, (id, _, actual, apply) => {
                    Check(apply(Readback(actual), () => writes++) == null, "the scheduled write admits the exact quoted refund");
                    return new RoadZoningFinished(id, SubmissionKnowledge.Unknown, "ROAD_ZONING_APPLY_UNCONFIRMED", settledNetAmount: -40);
                });

                var pricedPrefix = f.Journal.CaptureConfirmedPrefix()!;
                Check(pricedPrefix.Records.Skip(pricedPrefix.Records.Count - 6).All(row => row.SchemaRevision == 27) && f.Fold().AllRecordsValid,
                    "current paid records share the existing mixed journal alongside unchanged legacy records");
                var overRefund = pricedPrefix.Records.Select(row => row.Entry is RoadZoningFinished result && result.OperationId == refundedId
                    ? new JournalRecord(row.Sequence, EnvironmentId, new RoadZoningFinished(refundedId, SubmissionKnowledge.Unknown,
                        "ROAD_ZONING_APPLY_UNCONFIRMED", settledNetAmount: -101), 27) : row).ToArray();
                Check(!JournalFactsFold.FoldMixed(overRefund).AllRecordsValid, "replay rejects a refund larger than authorized");
                var noPayment = pricedPrefix.Records.Select(row => row.Entry is RoadZoningFinished result && result.OperationId == chargedId
                    ? new JournalRecord(row.Sequence, EnvironmentId, new RoadZoningFinished(chargedId, SubmissionKnowledge.Submitted,
                        "ROAD_ZONING_APPLIED", "left", cellsVerified: true, entrancesVerified: true), 26) : row).ToArray();
                Check(!JournalFactsFold.FoldMixed(noPayment).AllRecordsValid, "replay cannot show a priced success without settlement");

                history.Value = f.PublishAndRead(HistoryProjection.FromMixedConfirmedPrefix(pricedPrefix, EnvironmentId,
                    Program.ProductVersion, current.InstanceId, new string('b', 64), 2));
                var paidRows = history.Value.ToContractV20().RoadZoningRecords;
                Check(history.Value.FrameVersion == 20 && paidRows.Single(row => row.OperationId == chargedId).Receipt.SettledNetAmount == 250 &&
                    paidRows.Single(row => row.OperationId == refundedId) is { Target: { ExpectedNetAmount: -100 },
                        Receipt: { SettledNetAmount: -40, SubmissionKnowledge: "unknown" } } &&
                    paidRows.Single(row => row.OperationId == operationId) is { Target: { ExpectedNetAmount: 0 }, Receipt: { SettledNetAmount: null } },
                    "the checkpoint keeps the quoted and actual amounts, partial readback and the older free receipt");
                await f.Reopen();
                Check(f.Ops.BeginRoadZoning(chargeKey, charge, f.Subject) is { OperationId: var originalCharge, State: "succeeded",
                    RoadZoning: { Receipt: { SettledNetAmount: 250 } } } && originalCharge == chargedId &&
                    f.Ops.BeginRoadZoning(refundKey, refund, f.Subject) is { OperationId: var originalRefund, State: "unknown",
                        MayHaveApplied: true, RoadZoning: { Receipt: { SettledNetAmount: -40 } } } && originalRefund == refundedId && writes == 4,
                    "reopening preserves both financial receipts and resubmitting the original keys never replays them");
                var reader = new SnapshotCapabilityDispatcher(f.Context, Program.ProductVersion, f.Ops);
                var selectedRefund = new JObject { ["selector"] = new JObject { ["kind"] = "submissionKey",
                    ["submissionKey"] = new JObject { ["writeContextId"] = refundKey.WriteContextId, ["requestId"] = refundKey.RequestId } } };
                var live = Contracts.ContractCodec.DecodeOperationLookupV25(reader.Execute("operations.get", "26", selectedRefund, f.Subject));
                selectedRefund["source"] = "history";
                var historyResult = Contracts.ContractCodec.DecodeOperationLookupV25(reader.Execute("operations.get", "26", selectedRefund, f.Subject));
                Check(live.Result is Contracts.OperationLookupV25ResultLive {
                    Lookup: Contracts.OperationLookupV25ResultLiveLookupRoadZoningFound {
                        State: "unknown", Target: { ExpectedNetAmount: -100 }, Receipt: { SettledNetAmount: -40 } } } &&
                    historyResult.Result is Contracts.OperationLookupV25ResultHistory {
                        Lookup: Contracts.OperationLookupV25ResultHistoryLookupRoadZoningFound { Record: {
                            Target: { ExpectedNetAmount: -100 }, Receipt: { SettledNetAmount: -40 } } } },
                    "the same public revision returns the known settlement in both live and history views");
            }

            static RoadZoningFinished Refuse(string id, string? reason) =>
                new RoadZoningFinished(id, SubmissionKnowledge.NotSubmitted,
                    reason ?? throw new InvalidOperationException("Expected to refuse the road zoning application."));

            static Task<RoadZoningFinished> UnexpectedNativeCall(string _, WorldContextSnapshot __, RoadZoningTarget ___,
                Func<Contracts.RoadZoningPreflightResultV4, Action, string?> ____) =>
                throw new InvalidOperationException("An earlier city's scheduled edit cannot reach the native executor.");

            static Contracts.RoadZoningPreflightResultV4ZoningPreflight Readback(RoadZoningTarget target) => new() {
                Kind = "zoningPreflight",
                Scope = new() { InstanceId = target.InstanceId, Generation = target.Generation.ToString() },
                Edge = new() { Index = target.EdgeIndex, Version = target.EdgeVersion },
                StartNode = new() { Index = 12, Version = 2 }, EndNode = new() { Index = 13, Version = 4 },
                CurrentEnabledSides = "both", RequestedEnabledSides = target.EnabledSides,
                NativeDefinition = new() { State = "prepared" }, CandidateVersion = target.CandidateVersion, NetAmount = target.ExpectedNetAmount,
                Left = new() { BlockCount = 1, CellCount = 60, OccupiedBlockSample = new() },
                Right = new() { BlockCount = 1, CellCount = 60, OccupiedBlockSample = new() },
                Entrances = new() { Sample = new() }
            };
        }

        internal static async Task<int> RunBuildingWriteAsync()
        {
            int firstCheck = checks;
            Program.Stage = "building build shares durable authority, history and original-key lookup";
            var historySource = new FrozenHistory();
            using var f = new Fixture(history: historySource);
            var scope = f.Context.Read();
            var dispatcher = new SnapshotCapabilityDispatcher(f.Context, Program.ProductVersion, f.Ops, enableSaves: true);
            var command = new Contracts.BuildingBuildCommand {
                Scope = new() { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString() },
                Asset = new() { Index = 18, Version = 7, NativeId = "BuildingPrefab:Station" },
                Pose = new() { X = 15, Z = 20, HeadingDegrees = 0 },
                Quote = new() { Position = new List<double> { 15, 9, 20 }, Rotation = new List<double> { 0, 0, 0, 1 }, Cost = 740 },
            };
            var target = new BuildingBuildTarget(command);
            int writes = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Building construction cannot save the city.");
            var completedKey = f.Key("building-completed");
            var completedKeyJson = new JObject { ["writeContextId"] = completedKey.WriteContextId, ["requestId"] = completedKey.RequestId };
            command.Relocation = new(new Contracts.BuildingBuildCommandRelocation {
                Building = new() { Index = 28, Version = 6 },
                Position = new() { 8, 4, 12 },
                Rotation = new() { 0, 0, 0, 1 },
            });
            var relocation = new BuildingBuildTarget(command);
            var relocationArgs = new JObject { ["submissionKey"] = completedKeyJson, ["command"] = relocation.CommandFacts() };
            var acceptedMove = dispatcher.ExecuteWriteAdmission("buildings.relocate", relocationArgs, f.Subject);
            string completedId = (string)acceptedMove["operationId"]!;
            await Finish(completedId, (operationId, _, actual, apply) => {
                var source = actual.ToCommand().Relocation.Value;
                Check(source.Building.Index == 28 && source.Building.Version == 6 && source.Position.SequenceEqual(new double[] { 8, 4, 12 }),
                    "relocation executes with its approved entity and original position");
                apply(() => writes++);
                return Task.FromResult(new BuildingBuildFinished(operationId, SubmissionKnowledge.Submitted, "BUILDING_RELOCATED", (28, 6), 740, true));
            });
            RejectRead(() => f.Ops.BeginBuildingBuild(completedKey, target, f.Subject), "IDEMPOTENCY_CONFLICT");
            command.Relocation = default;
            var key = f.Key("building-partial");
            var keyJson = new JObject { ["writeContextId"] = key.WriteContextId, ["requestId"] = key.RequestId };
            var accepted = dispatcher.ExecuteWriteAdmission("buildings.build", new JObject {
                ["submissionKey"] = keyJson, ["command"] = target.CommandFacts(),
            }, f.Subject);
            var id = (string)accepted["operationId"]!;
            Check(!string.IsNullOrEmpty(id), "normal building write dispatcher returns the original operation identity");
            command.Quote.Cost = 742;
            RejectRead(() => f.Ops.BeginBuildingBuild(key, new BuildingBuildTarget(command), f.Subject), "IDEMPOTENCY_CONFLICT");
            command.Quote.Cost = 740;
            command.Scope.Generation = (scope.Generation + 1).ToString();
            RejectRead(() => f.Ops.BeginBuildingBuild(f.Key("wrong-building-generation"), new BuildingBuildTarget(command), f.Subject), "STALE_CONTEXT");

            BuildingBuildExecutor partial = (operationId, source, actual, apply) =>
            {
                Check(operationId == id && source.InstanceId == scope.InstanceId && source.Generation == scope.Generation &&
                    source.CityId == scope.CityId && actual.ExpectedCost == 740,
                    "native execution uses the frozen approved quote and loading scope");
                apply(() => writes++);
                apply(() => writes++);
                return Task.FromResult(new BuildingBuildFinished(operationId, SubmissionKnowledge.Unknown, "BUILDING_APPLY_UNCONFIRMED", charge: 740));
            };
            await Finish(id, partial);
            var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = keyJson };
            var live = Contracts.ContractCodec.DecodeOperationLookupV21(dispatcher.Execute("operations.get", "22",
                new JObject { ["selector"] = selector }, f.Subject)).Result;
            Check(live is Contracts.OperationLookupV21ResultLive {
                Lookup: Contracts.OperationLookupV21ResultLiveLookupBuildingBuildFound {
                    State: "unknown", MayHaveApplied: true, Receipt: { Charge: 740, Building: null, NotificationQueued: false } }
                }, "verified debit remains available when publication is unresolved");

            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(prefix.Records.Skip(1).All(row => row.SchemaRevision == 23), "building uses the same version across intent and terminal frames");
            var history = f.PublishAndRead(HistoryProjection.FromMixedConfirmedPrefix(prefix, EnvironmentId,
                Program.ProductVersion, scope.InstanceId, new string('c', 64), 1));
            var record = history.ToContractV16().BuildingBuildRecords.Single(row => row.OperationId == completedId);
            Check(history.FrameVersion == 16 && history.Select(key).BuildingBuild != null && history.Select(completedId).BuildingBuild != null &&
                record.Target.Relocation is { HasValue: true, Value: { Building: { Index: 28, Version: 6 } } } &&
                record.Receipt is { Building: { Index: 28, Version: 6 }, Charge: 740, NotificationQueued: true },
                "verified mixed checkpoint retains partial and completed receipts for both selectors");
            var wrong = history.ToContractV16();
            wrong.BuildingBuildRecords[0].Receipt.Charge = 741;
            Program.Expect<ArgumentException>(() => HistoryProjection.FromContract(wrong)); checks++;
            wrong = history.ToContractV16();
            wrong.BuildingBuildRecords.Single(row => row.OperationId == completedId).Receipt.Building!.Version = 7;
            Program.Expect<ArgumentException>(() => HistoryProjection.FromContract(wrong)); checks++;
            await f.Reopen();
            var recovered = f.Ops.Lookup(completedKey, f.Subject);
            Check(writes == 2 && recovered.State == "succeeded" && recovered.BuildingBuild?.Building == (28, 6) &&
                f.Ops.BeginBuildingBuild(completedKey, relocation, f.Subject).OperationId == completedId &&
                f.Ops.BeginBuildingBuild(key, target, f.Subject).OperationId == id,
                "recovery and resubmission of the original key cannot execute a second write");

            Program.Stage = "fixed upgrade recovers original quote, exact parent and registration";
            var installScope = f.Context.Read();
            var install = new Contracts.FixedUpgradeInstallCommand {
                Scope = new() { InstanceId = installScope.InstanceId, Generation = installScope.Generation.ToString() },
                Building = new() { Index = 28, Version = 6 },
                Upgrade = new() { Index = 19, Version = 2, NativeId = "BuildingPrefab:Station Annex" },
                Slot = 3,
                Quote = new() { Position = new() { 18, 9, 20 }, Rotation = new() { 0, 0, 0, 1 }, Cost = 230 }
            };
            var installTarget = new BuildingBuildTarget(install);
            var installKey = f.Key("install-annex");
            var installKeyJson = new JObject { ["writeContextId"] = installKey.WriteContextId, ["requestId"] = installKey.RequestId };
            var currentDispatcher = new SnapshotCapabilityDispatcher(f.Context, Program.ProductVersion, f.Ops, enableSaves: true);
            var installedAccept = currentDispatcher.ExecuteWriteAdmission("buildings.upgrades.install", new JObject {
                ["submissionKey"] = installKeyJson, ["command"] = installTarget.CommandFacts(),
            }, f.Subject);
            string installId = (string)installedAccept["operationId"]!;
            install.Slot++;
            RejectRead(() => f.Ops.BeginBuildingBuild(installKey, new BuildingBuildTarget(install), f.Subject), "IDEMPOTENCY_CONFLICT");
            var unregisteredKey = f.Key("install-unregistered-annex");
            async Task FinishUpgrade(string operationId, long slot, bool registered)
            {
                var registration = new TaskCompletionSource<BuildingBuildFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
                var submitted = new TaskCompletionSource<BuildingBuildFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task work = Finish(operationId, (op, source, actual, apply) => {
                    var approved = actual.ToFixedUpgrade();
                    Check(source.InstanceId == installScope.InstanceId && source.Generation == installScope.Generation &&
                        source.CityId == installScope.CityId && approved.Slot == slot
                        && approved.Building.Index == 28 && approved.Building.Version == 6 && approved.Upgrade.Index == 19 && approved.Quote.Cost == 230,
                        "fixed upgrade executes the approved entry, original building and quote in the accepted city");
                    apply(() => writes++);
                    apply(() => writes++);
                    submitted.SetResult(BuildingBuildFinished.FixedUpgrade(op, SubmissionKnowledge.Submitted,
                        registered ? "FIXED_UPGRADE_REGISTERED" : "FIXED_UPGRADE_REGISTRATION_UNCONFIRMED",
                        (28, 6), registered ? (36, 1) : (37, 1), 230, notificationQueued: true, registered: registered));
                    return registration.Task;
                });
                await Program.MustComplete(submitted.Task);
                var terminal = await submitted.Task;
                try
                {
                    Check(f.Ops.Lookup(operationId, f.Subject) is { State: "running", MayHaveApplied: true, BuildingBuild: null },
                        "a paid and published upgrade remains running until its registration observation finishes");
                }
                finally { registration.TrySetResult(terminal); }
                await work;
            }
            await FinishUpgrade(installId, 3, true);
            string unregisteredId = f.Ops.BeginBuildingBuild(unregisteredKey, new BuildingBuildTarget(install), f.Subject).OperationId!;
            await FinishUpgrade(unregisteredId, 4, false);

            var installQuery = new JObject { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = installKeyJson } };
            var installLive = Contracts.ContractCodec.DecodeOperationLookupV23(
                currentDispatcher.Execute("operations.get", "24", installQuery, f.Subject)).Result;
            Check(installLive is Contracts.OperationLookupV23ResultLive {
                Lookup: Contracts.OperationLookupV23ResultLiveLookupFixedUpgradeFound {
                    State: "succeeded", Receipt: { Building: { Index: 28, Version: 6 }, Upgrade: { Index: 36 }, Registered: true, Charge: 230 } }
                }, "current lookup distinguishes the original building and its registered child");
            RejectRead(() => OperationQueryService.Execute(f.Ops, installQuery, f.Subject, installScope.InstanceId, f.Now,
                includeBuildingBuild: true), "LOOKUP_REVISION_UNAVAILABLE");
            Check(f.Ops.Lookup(unregisteredId, f.Subject) is { State: "unknown", MayHaveApplied: true, BuildingBuild: {
                Registered: false, NotificationQueued: true, Upgrade: { Index: 37 }, Charge: 230 } },
                "a native notification without confirmed registration retains possible application");

            prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(prefix.Records.Count(row => row.SchemaRevision == 25) == 6,
                "both fixed upgrade outcomes use their own compatible accept, commit and terminal frames");
            var mixedHistory = historySource.Value = f.PublishAndRead(HistoryProjection.FromMixedConfirmedPrefix(prefix, EnvironmentId,
                Program.ProductVersion, installScope.InstanceId, new string('c', 64), 2));
            Check(mixedHistory.FrameVersion == 18 && mixedHistory.Select(completedId).BuildingBuild?.IsFixedUpgrade == false &&
                mixedHistory.ToContractV18().FixedUpgradeRecords.Single(row => row.OperationId == installId).Receipt.Registered,
                "the new checkpoint retains ordinary construction alongside confirmed upgrade records");
            installQuery["source"] = "history";
            var installHistory = Contracts.ContractCodec.DecodeOperationLookupV23(
                currentDispatcher.Execute("operations.get", "24", installQuery, f.Subject)).Result;
            Check(installHistory is Contracts.OperationLookupV23ResultHistory {
                Lookup: Contracts.OperationLookupV23ResultHistoryLookupFixedUpgradeFound {
                    Record: { Target: { Slot: 3 }, Receipt: { Registered: true, Upgrade: { Index: 36 } } } }
                }, "published authority history returns the same write by its original submission key");
            var wrongUpgrade = mixedHistory.ToContractV18();
            wrongUpgrade.FixedUpgradeRecords.Single(row => row.OperationId == installId).Receipt.Upgrade!.Index = 28;
            wrongUpgrade.FixedUpgradeRecords.Single(row => row.OperationId == installId).Receipt.Upgrade!.Version = 6;
            Program.Expect<ArgumentException>(() => HistoryProjection.FromContract(wrongUpgrade)); checks++;
            Program.Stage = "fixed upgrade records a capped refund independently of the signed quote";
            var approvedRefund = installTarget.ToFixedUpgradeV2();
            approvedRefund.Quote.Cost = -100;
            var refundTarget = new BuildingBuildTarget(approvedRefund);
            var refundKey = f.Key("install-refund");
            var refundKeyJson = new JObject { ["writeContextId"] = refundKey.WriteContextId, ["requestId"] = refundKey.RequestId };
            var refundArguments = new JObject { ["submissionKey"] = refundKeyJson, ["command"] = refundTarget.CommandFacts() };
            string refundId = (string)currentDispatcher.ExecuteWriteAdmission("buildings.upgrades.install", refundArguments, f.Subject)["operationId"]!;
            await Finish(refundId, (op, source, actual, apply) => {
                Check(actual.ExpectedCost == -100 && source.Generation == installScope.Generation, "refund executes the accepted signed quote");
                apply(() => writes++);
                return Task.FromResult(BuildingBuildFinished.FixedUpgrade(op, SubmissionKnowledge.Submitted, "FIXED_UPGRADE_REGISTERED",
                    (28, 6), (38, 1), -40, notificationQueued: true, registered: true));
            });
            var refundQuery = new JObject { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = refundKeyJson } };
            var refundLive = Contracts.ContractCodec.DecodeOperationLookupV26(
                currentDispatcher.Execute("operations.get", "27", refundQuery, f.Subject)).Result;
            Check(refundLive is Contracts.OperationLookupV26ResultLive {
                Lookup: Contracts.OperationLookupV26ResultLiveLookupFixedUpgradeFound {
                    State: "succeeded", Target: { Quote: { Cost: -100 } }, Receipt: { Charge: -40, Registered: true } } },
                "the current live lookup preserves the approved amount and actual refund");
            RejectRead(() => OperationQueryService.Execute(f.Ops, refundQuery, f.Subject, installScope.InstanceId, f.Now,
                includeFixedUpgrade: true), "LOOKUP_REVISION_UNAVAILABLE");

            prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(prefix.Records.Count(row => row.SchemaRevision == 28) == 3,
                "signed acceptance, commit and refund survive the journal codec");
            var refundHistory = historySource.Value = f.PublishAndRead(HistoryProjection.FromMixedConfirmedPrefix(prefix, EnvironmentId,
                Program.ProductVersion, installScope.InstanceId, new string('c', 64), 3));
            Check(refundHistory.FrameVersion == 21 && refundHistory.ToContractV21().FixedUpgradeRecords.Count == 3,
                "the signed checkpoint includes previous fixed upgrades");
            refundQuery["source"] = "history";
            var publishedRefund = Contracts.ContractCodec.DecodeOperationLookupV26(
                currentDispatcher.Execute("operations.get", "27", refundQuery, f.Subject)).Result;
            Check(publishedRefund is Contracts.OperationLookupV26ResultHistory {
                Lookup: Contracts.OperationLookupV26ResultHistoryLookupFixedUpgradeFound { Record: {
                    Target: { Quote: { Cost: -100 } }, Receipt: { Charge: -40 } } } }, "the published lookup retains the native refund by original key");
            var forgedRefund = refundHistory.ToContractV21();
            var forgedReceipt = forgedRefund.FixedUpgradeRecords.Single(row => row.OperationId == refundId).Receipt;
            forgedReceipt.Charge = 0;
            Check(HistoryProjection.FromContract(forgedRefund).FrameVersion == 21, "zero refund preserves the signed quote at treasury capacity");
            foreach (var impossible in new long[] { -101, 1 })
            {
                forgedReceipt.Charge = impossible;
                Program.Expect<ArgumentException>(() => HistoryProjection.FromContract(forgedRefund)); checks++;
            }

            await f.Reopen();
            Check(f.Ops.BeginBuildingBuild(refundKey, refundTarget, f.Subject).OperationId == refundId &&
                f.Ops.Lookup(refundId, f.Subject) is { State: "succeeded", BuildingBuild: { Charge: -40, Upgrade: { Index: 38 } } },
                "restart and retry retain the original refund without another native write");
            Check(writes == 5 && f.Ops.BeginBuildingBuild(installKey, installTarget, f.Subject).OperationId == installId &&
                f.Ops.Lookup(installId, f.Subject) is { State: "succeeded", BuildingBuild: { Registered: true, Upgrade: { Index: 36 } } },
                "journal restart preserves fixed upgrade registration and the original submission identity");
            return checks - firstCheck;

            async Task Finish(string operationId, BuildingBuildExecutor execute)
            {
                await Program.MustComplete(f.Ops.DrainAsync(operationId));
                f.Ops.AdvanceScheduledOperation(noSave, buildingBuild: execute);
                await Program.MustComplete(f.Ops.DrainAsync(operationId));
                f.Ops.AdvanceScheduledOperation(noSave, buildingBuild: execute);
                await Program.MustComplete(f.Ops.DrainAsync(operationId));
            }
        }

        private static async Task RoadBuildRecoversOriginalIntentAndOrderedResult()
        {
            Program.Stage = "road build durable intent and receipt";
            using var flush = new ControlledFlush();
            using var f = new Fixture(flush);
            var scope = f.Context.Read();
            var key = f.Key("road-ordered");
            string version = new string('a', 64);
            var query = Candidate(scope, 125.25);
            var target = new RoadBuildTarget(query, version);
            query.End = new Contracts.RoadDefinitionQueryV14EndGround { Kind = "ground", X = 130, Z = 20 };
            string id = f.Ops.BeginRoadBuild(key, target, f.Subject).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(id));
            RejectRead(() => f.Ops.BeginRoadBuild(key, new RoadBuildTarget(query, version), f.Subject), "IDEMPOTENCY_CONFLICT");
            var same = Candidate(scope, 125.25);
            same.IncludeLanes = new Contracts.Optional<bool>(true);
            Check(f.Ops.BeginRoadBuild(key, new RoadBuildTarget(same, version), f.Subject).OperationId == id,
                "explicit display flags do not create a second execution of the same candidate");

            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Road build must not save the city.");
            var nativePhase = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            RoadBuildExecutor finish = async (operationId, source, command, apply) =>
            {
                Check(operationId == id && source.InstanceId == scope.InstanceId && source.Generation == scope.Generation &&
                    source.CityId == scope.CityId && command.CandidateVersion == version &&
                    command.ToQuery().End is Contracts.RoadDefinitionQueryV14EndGround { X: 125.25 },
                    "the native executor receives the frozen candidate rather than the edited query");
                await nativePhase.Task;
                apply(() => calls++);
                apply(() => calls++);
                return new RoadBuildFinished(operationId, SubmissionKnowledge.Submitted, "ROAD_PUBLISHED",
                    new[] { new RoadBuiltEdge(82, 4), new RoadBuiltEdge(31, 9) }, 740);
            };
            flush.Arm(1);
            try
            {
                f.Ops.AdvanceScheduledOperation(noSave, roadBuild: finish);
                await Program.MustComplete(flush.Entered.Task);
                f.Ops.AdvanceScheduledOperation(noSave, roadBuild: finish);
                Check(calls == 0, "the road write waits for its commit intent to become durable");
            }
            finally { flush.Release.Set(); }
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(noSave, roadBuild: finish);
            Check(calls == 0 && f.Ops.Lookup(key, f.Subject).State == "running",
                "the road remains in flight while the executor waits for the native phase");
            nativePhase.SetResult(true);
            await Program.MustComplete(f.Ops.DrainAsync(id));
            Check(f.Journal.CaptureConfirmedPrefix()!.Records.Skip(1).All(row => row.SchemaRevision == 22),
                "road acceptance, commit and terminal use the same bounded record revision");
            await f.Reopen();
            var lookup = f.Ops.Lookup(key, f.Subject);
            Check(calls == 1 && lookup.RoadBuildSource is { } recorded && recorded.InstanceId == scope.InstanceId &&
                recorded.Generation == scope.Generation && recorded.CityId == scope.CityId && lookup.Durability == "durable" &&
                lookup.RoadBuild is { Charge: 740 } receipt &&
                receipt.Edges.SequenceEqual(new[] { new RoadBuiltEdge(82, 4), new RoadBuiltEdge(31, 9) }) &&
                f.Ops.BeginRoadBuild(key, target, f.Subject).OperationId == id,
                "recovery preserves exact ordered road references and money under the original key");

            var interruptedKey = f.Key("road-interrupted");
            var interrupted = new RoadBuildTarget(Candidate(f.Context.Read(), 125.25), version);
            string interruptedId = f.Ops.BeginRoadBuild(interruptedKey, interrupted, f.Subject).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(interruptedId));
            RoadBuildExecutor interrupt = (operationId, _, _, apply) =>
            {
                apply(() => calls++);
                return Task.FromResult(new RoadBuildFinished(operationId, SubmissionKnowledge.Unknown, "ROAD_APPLY_UNCONFIRMED", charge: 740));
            };
            f.Ops.AdvanceScheduledOperation(noSave, roadBuild: interrupt);
            await Program.MustComplete(f.Ops.DrainAsync(interruptedId));
            f.Ops.AdvanceScheduledOperation(noSave, roadBuild: interrupt);
            await Program.MustComplete(f.Ops.DrainAsync(interruptedId));
            await f.Reopen();
            var unknown = f.Ops.Lookup(interruptedKey, f.Subject);
            Check(calls == 2 && unknown.State == "unknown" && unknown.MayHaveApplied &&
                unknown.RoadBuild is { Submission: SubmissionKnowledge.Unknown, Charge: 740, Edges: { Count: 0 } } &&
                f.Ops.BeginRoadBuild(interruptedKey, interrupted, f.Subject).OperationId == interruptedId,
                "interruption retains the confirmed charge under the original key without inventing assets or retrying the write");

            static Contracts.RoadDefinitionQueryV14 Candidate(WorldContextSnapshot source, double end) =>
                new Contracts.RoadDefinitionQueryV14 {
                    Scope = new Contracts.RoadDefinitionQueryV14Scope {
                        InstanceId = source.InstanceId, Generation = source.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    Asset = new Contracts.RoadDefinitionQueryV14Asset { Index = 42, Version = 5, NativeId = "Small Road" },
                    Start = new Contracts.RoadDefinitionQueryV14StartGround { Kind = "ground", X = 20, Z = 20 },
                    End = new Contracts.RoadDefinitionQueryV14EndGround { Kind = "ground", X = end, Z = 20 },
                    IncludeCandidateVersion = new Contracts.Optional<bool>(true)
                };
        }

        private static async Task LandPurchaseUsesDurableExactQuote()
        {
            Program.Stage = "land purchase binds the selection and checks actual money, permits and ownership";
            using var f = new Fixture();
            var source = f.Context.Read();
            var subject = f.Subject;
            var key = f.Key("land-purchase");
            string selection = new string('e', 64);
            var target = new LandPurchaseTarget(selection, 2, 1200, -13);
            RejectRead(() => f.Ops.BeginLandPurchase(key, target, subject, source.InstanceId, source.Generation - 1), "STALE_CONTEXT");
            string id = f.Ops.BeginLandPurchase(key, target, subject, source.InstanceId, source.Generation).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(id));
            RejectRead(() => f.Ops.BeginLandPurchase(key, new LandPurchaseTarget(selection, 2, 1200, -12), subject, source.InstanceId,
                source.Generation), "IDEMPOTENCY_CONFLICT");

            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Purchase must not save the city.");
            LandPurchaseFinished Buy(string operationId, WorldContextSnapshot scope, LandPurchaseTarget quote, Action<Action> apply)
            {
                Check(scope.InstanceId == source.InstanceId && scope.Generation == source.Generation && quote.SelectionFingerprint == selection &&
                    quote.TileCount == 2 && quote.ExpectedCost == 1200 && quote.ExpectedUpkeepChange == -13, "executor receives the exact native quote and its scope");
                apply(() => calls++);
                apply(() => calls++);
                return LandPurchaseFinished.FromNativeResult(operationId, quote, returned: false,
                    new LandPurchaseEvidence(9000, 7800, 3, 1, 2));
            }
            f.Ops.AdvanceScheduledOperation(noSave, landPurchase: Buy);
            await Program.MustComplete(f.Ops.DrainAsync(id));
            Check(calls == 0, "purchase waits for the durable submission intent");
            f.Ops.AdvanceScheduledOperation(noSave, landPurchase: Buy);
            await Program.MustComplete(f.Ops.DrainAsync(id));
            var result = f.Ops.Lookup(key, subject);
            Check(calls == 1 && result.State == "succeeded" && result.Durability == "durable" &&
                result.LandPurchase?.ReasonCode == "LAND_PURCHASE_VERIFIED_AFTER_ERROR" &&
                result.LandPurchase?.Evidence is { CashAfter: 7800, PermitsAfter: 1, OwnedTiles: 2 },
                "verified settlement survives a late native error and is stored by original key");
            var partial = LandPurchaseFinished.FromNativeResult(id, target, returned: false,
                new LandPurchaseEvidence(9000, 7800, 3, 2, 1));
            Check(!partial.Purchased && partial.State == "unknown" && partial.Evidence is { OwnedTiles: 1 },
                "an exception with only part of the settlement verified retains the evidence without claiming purchase");
            var missing = LandPurchaseFinished.FromNativeResult(id, target, returned: true, evidence: null);
            Check(!missing.Purchased && missing.State == "unknown", "a return from the native void method alone proves no settlement");

            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(prefix.Records.Skip(1).All(row => row.SchemaRevision == 14), "land purchase uses the matching journal revision for each phase");
            var incompatible = new JournalRecord(prefix.ThroughSequence, EnvironmentId, new LandPurchaseFinished(id,
                SubmissionKnowledge.Submitted, "LAND_PURCHASE_VERIFIED", new LandPurchaseEvidence(9000, 7900, 3, 1, 2), true), 14);
            Check(!JournalFactsFold.FoldMixed(prefix.Records.Take(prefix.Records.Count - 1).Append(incompatible).ToArray()).AllRecordsValid,
                "a contradictory debit is rejected by the persistent fold");
            var history = f.PublishAndRead(HistoryProjection.FromMixedConfirmedPrefix(prefix, EnvironmentId,
                Program.ProductVersion, source.InstanceId, new string('c', 64), 1));
            Check(history.FrameVersion == 9 && history.Select(key).LandPurchase?.Receipt.Evidence?.OwnedTiles == 2 &&
                history.Select(id).LandPurchase?.Target.SelectionFingerprint == selection, "real checkpoint retains the quote and both selectors");
            var mismatched = history.ToContractV9();
            mismatched.LandPurchaseRecords[0].Receipt.Evidence!.PermitsAfter = 2;
            Program.Expect<ArgumentException>(() => HistoryProjection.FromContract(mismatched)); checks++;
            mismatched.LandPurchaseRecords[0].Receipt.Evidence!.PermitsAfter = 1;
            mismatched.LandPurchaseRecords[0].Receipt.Evidence!.OwnedTiles = 1;
            Program.Expect<ArgumentException>(() => HistoryProjection.FromContract(mismatched)); checks++;

            await f.Reopen();
            Check(f.Ops.BeginLandPurchase(key, target, subject, source.InstanceId, source.Generation).OperationId == id && calls == 1 &&
                f.Ops.Lookup(key, subject).LandPurchase?.Evidence?.CashAfter == 7800, "reopening the authority and retrying does not repurchase the tiles");
        }

        private static async Task MilestoneCloseUsesExactScopeAndOneShotAuthority()
        {
            Program.Stage = "explicit milestone close binds the observed popup and never replays";
            using var f = new Fixture();
            var source = f.Context.Read();
            var subject = f.Subject;
            var target = new MilestoneCloseTarget(3, 12, 8);
            var key = f.Key("milestone-close");
            RejectRead(() => f.Ops.BeginScheduledOperation(key, target, subject), "CONTEXT_UNAVAILABLE");
            RejectRead(() => f.Ops.BeginMilestoneClose(key, target, subject, source.InstanceId, source.Generation - 1), "STALE_CONTEXT");
            string id = f.Ops.BeginMilestoneClose(key, target, subject, source.InstanceId, source.Generation).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(id));
            RejectRead(() => f.Ops.BeginMilestoneClose(key, target, subject, source.InstanceId, source.Generation - 1), "IDEMPOTENCY_CONFLICT");
            RejectRead(() => f.Ops.BeginMilestoneClose(key, new MilestoneCloseTarget(3, 12, 9), subject,
                source.InstanceId, source.Generation), "IDEMPOTENCY_CONFLICT");

            int invokes = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Closing a milestone does not call Save.");
            MilestoneCloseFinished Close(string operationId, WorldContextSnapshot current, MilestoneCloseTarget observed, Action<Action> enter)
            {
                Check(source.InstanceId == current.InstanceId && source.Generation == current.Generation && current.State == "ready" &&
                    observed.Index == 3 && observed.EntityIndex == 12 && observed.EntityVersion == 8,
                    "the native action receives the original city scope and exact popup identity");
                enter(() => invokes++);
                enter(() => invokes++);
                return new MilestoneCloseFinished(operationId, SubmissionKnowledge.Submitted, "MILESTONE_CLOSE_VERIFIED", closed: true);
            }

            f.Ops.AdvanceScheduledOperation(noSave, milestoneClose: Close);
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(noSave, milestoneClose: Close);
            await Program.MustComplete(f.Ops.DrainAsync(id));
            var completed = f.Ops.Lookup(key, subject);
            Check(invokes == 1 && completed.State == "succeeded" && completed.Durability == "durable" && completed.Milestone?.Closed == true &&
                f.Journal.CaptureConfirmedPrefix()!.Records.Skip(1).All(row => row.SchemaRevision == 12),
                "the existing write authority permits the native action once and commits its typed receipt");

            var stale = f.Key("queued-close-before-reload");
            string staleId = f.Ops.BeginMilestoneClose(stale, target, subject, source.InstanceId, source.Generation).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(staleId));
            f.Ready("another-city");
            f.Ops.AdvanceScheduledOperation(noSave, milestoneClose: Close);
            await Program.MustComplete(f.Ops.DrainAsync(staleId));
            Check(f.Ops.Lookup(stale, subject).Milestone is { Closed: false, Submission: SubmissionKnowledge.NotSubmitted },
                "a queued close is rejected after loading a different city");

            var candidate = HistoryProjection.FromMixedConfirmedPrefix(f.Journal.CaptureConfirmedPrefix()!, EnvironmentId,
                Program.ProductVersion, source.InstanceId, new string('c', 64), 1);
            var history = f.PublishAndRead(candidate);
            Check(history.FrameVersion == 7 && history.Select(key).Milestone?.Receipt.Closed == true &&
                history.Select(id).Milestone?.Source.Generation == source.Generation &&
                history.Select(stale).Milestone?.Receipt.Submission == SubmissionKnowledge.NotSubmitted,
                "the published checkpoint preserves the original popup, scope, and outcome under both selectors");
            var invalidHistory = history.ToContractV7();
            invalidHistory.MilestoneRecords[1].Receipt.Closed = true;
            Program.Expect<ArgumentException>(() => HistoryProjection.FromContract(invalidHistory)); checks++;

            await f.Reopen();
            var retry = f.Ops.BeginMilestoneClose(key, target, subject, source.InstanceId, source.Generation);
            Check(retry.OperationId == id && retry.Milestone?.Closed == true && invokes == 1 &&
                f.Ops.Lookup(stale, subject).Milestone?.ReasonCode == "COMMIT_GUARD_REJECTED",
                "reopening the journal retains both facts and cannot replay the successful action");
        }

        private static async Task SimulationAdvanceUsesBoundedBatches()
        {
            Program.Stage = "bounded simulation stops at safe batch boundaries and persists its actual prefix";
            var target = new SimulationAdvanceTarget(4, 18, 1000);
            const uint first = uint.MaxValue - 3;
            const long started = 1;
            var window = new SimulationAdvanceWindow(target, first, started);
            Check(window.CheckBeforeBatch(first, started) == null && window.CompleteBatch(4),
                "the native eight-frame batch remains bounded across frame counter wrap");
            Check(window.CheckBeforeBatch(4, started) == null && window.CompleteBatch(12) &&
                window.CheckBeforeBatch(12, started) == SimulationAdvanceFinished.FrameBudget &&
                window.EvidenceAt(started).AdvancedFrames == 16,
                "the remainder is reported without allowing a batch that could exceed the maximum");
            var deadline = new SimulationAdvanceWindow(target, first, started);
            Check(deadline.CheckBeforeBatch(first, started + Stopwatch.Frequency) == SimulationAdvanceFinished.Deadline,
                "a monotonic deadline preempts the next native batch");
            var anomalous = new SimulationAdvanceWindow(target, first, started);
            Check(!anomalous.CompleteBatch(5) && anomalous.EvidenceAt(started).AdvancedFrames == 0 &&
                anomalous.CheckBeforeBatch(5, started) == SimulationAdvanceFinished.Unverified,
                "unexpected native advancement does not manufacture a verified prefix");

            using var flush = new ControlledFlush();
            using var f = new Fixture(flush);
            var subject = f.Subject;
            var key = f.Key("advance");
            var final = new TaskCompletionSource<SimulationAdvanceFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<Action, bool>? permit = null;
            string id = f.Ops.BeginScheduledOperation(key, target, subject).OperationId!;
            SimulationAdvanceExecutor execute = (_, _, _, enter) => { permit = enter; return final.Task; };
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Advance must not enter Save.");
            await Program.MustComplete(f.Ops.DrainAsync(id));
            RejectRead(() => f.Ops.BeginScheduledOperation(key, new SimulationAdvanceTarget(4, 19, 1000), subject), "IDEMPOTENCY_CONFLICT");
            int applied = 0;
            try
            {
                flush.Arm(1);
                try
                {
                    f.Ops.AdvanceScheduledOperation(noSave, simulationAdvance: execute);
                    await Program.MustComplete(flush.Entered.Task);
                    f.Ops.AdvanceScheduledOperation(noSave, simulationAdvance: execute);
                    Check(permit == null, "no native batch can start before the commit intent is confirmed");
                }
                finally { flush.Release.Set(); }
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(noSave, simulationAdvance: execute);
                Check(permit != null && permit(() => applied++) && permit(() => applied++) && applied == 2,
                    "multiple bounded batches share the same original committed operation");
                Check(f.Ops.RequestSimulationAdvanceStop(id, subject) && !permit!(() => applied++) && applied == 2,
                    "an explicit original-operation cancellation prevents the next native call");
            }
            finally
            {
                final.TrySetResult(applied > 0
                    ? new SimulationAdvanceFinished(id, SubmissionKnowledge.Submitted, SimulationAdvanceFinished.Cancelled,
                        window.EvidenceAt(started + Stopwatch.Frequency / 2))
                    : new SimulationAdvanceFinished(id, SubmissionKnowledge.NotSubmitted, SimulationAdvanceFinished.Cancelled));
            }
            await Program.MustComplete(f.Ops.DrainAsync(id));
            var result = f.Ops.Lookup(key, subject);
            var records = f.Journal.CaptureConfirmedPrefix()!.Records;
            Check(result.State == "cancelled" && result.Durability == "durable" && result.Advance?.Evidence?.AdvancedFrames == 16 &&
                result.AdvanceTarget?.MaximumFrames == 18 && records.Skip(1).All(row => row.SchemaRevision == 11),
                "the original key retains requested bounds, verified frames and terminal cancellation");
            var contradiction = new JournalRecord(records.Count, EnvironmentId,
                new SimulationAdvanceFinished(id, SubmissionKnowledge.Submitted, SimulationAdvanceFinished.FrameBudget,
                    new SimulationAdvanceEvidence(first, 17, 500)), 11);
            Check(!JournalFactsFold.FoldMixed(records.Take(records.Count - 1).Append(contradiction).ToArray()).AllRecordsValid,
                "a purported bounded receipt beyond the frame budget is rejected");
            await f.Reopen();
            Check(f.Ops.Lookup(key, subject).Advance?.Evidence?.AdvancedFrames == 16 && applied == 2,
                "reopen reads the real cancellation record without replaying native batches");
        }

        private static async Task SaveAuthorityCommit()
        {
            Program.Stage = "live save authority shares admission, flush, native fence and terminal ownership";
            var target = new LocalSaveTarget("Current local save", 4096);
            using (var legacy = new Fixture(mixed: false))
                await Reject(() => legacy.Ops.SubmitLocalSaveAsync(legacy.Key("legacy-save"), target, legacy.Subject), "JOURNAL_UNAVAILABLE");
            using (var flush = new ControlledFlush())
            using (var f = new Fixture(flush))
            {
                f.Context.EnterMenu();
                await Reject(() => f.Ops.SubmitLocalSaveAsync(f.Key("menu-save"), target, f.Subject), "CONTEXT_UNAVAILABLE");
                f.Ready("city-a");
                var task = await Done(f.Ops.CreateTaskAsync(f.Key("resume-after-reopen"), Goal("Preserve task origin"), f.Subject));
                string taskId = task.Receipt!.TaskId;
                var binding = new TaskSaveBinding(taskId, 1, 1);
                var key = f.Key("explicit-save"); var next = f.Key("unstarted-save");
                await Program.MustComplete(f.Grants.UpdateAsync("other", GrantScope.Control, HandshakeProof.RandomHex(), null));
                var other = f.Grants.Read("other")!;
                var otherKey = new SubmissionKey(f.Ops.IssueWriteContext(other), "owner-check");
                RejectRead(() => f.Ops.BeginScheduledSave(otherKey, target, binding, other), "TASK_OWNER_MISMATCH");
                RejectRead(() => f.Ops.BeginScheduledSave(key, target, new TaskSaveBinding(taskId, 2, 1), f.Subject), "TASK_VERSION_CONFLICT");
                string id = f.Ops.BeginScheduledSave(key, target, binding, f.Subject).OperationId!;
                await Program.MustComplete(f.Ops.DrainAsync(id));
                var accepted = f.Ops.Lookup(key, f.Subject);
                var unstarted = await Done(f.Ops.SubmitLocalSaveAsync(next, target, f.Subject));
                Check(accepted.State == "queued" && accepted.Durability == "durable" && accepted.SaveTarget == target,
                    "save admission waits for the existing confirmed writer");
                Check(f.Ops.BeginScheduledSave(key, new LocalSaveTarget(target.Name, target.MaximumBytes), binding, f.Subject).OperationId == id,
                    "the same save command reuses the existing submission key");
                RejectRead(() => f.Ops.BeginScheduledSave(key, target, binding, other), "TASK_OWNER_MISMATCH");
                await Reject(() => f.Ops.SubmitLocalSaveAsync(key, target, f.Subject), "IDEMPOTENCY_CONFLICT");
                await Reject(() => f.Ops.SubmitLocalSaveAsync(key, new LocalSaveTarget(target.Name, target.MaximumBytes + 1), f.Subject), "IDEMPOTENCY_CONFLICT");
                await Reject(() => f.Ops.SubmitAsync(key, Target, f.Subject), "IDEMPOTENCY_CONFLICT");

                int invocations = 0;
                var native = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var artifact = new SaveArtifactProof(new string('1', 32), new string('2', 32), 1024, new string('b', 64));
                try
                {
                    flush.Arm(1);
                    var intent = f.Ops.PersistCommitIntentAsync(id);
                    await Program.MustComplete(flush.Entered.Task);
                    RejectRead(() => f.Ops.TryCommitSaveAtSafePoint(id, Execute), "NOT_COMMITTABLE");
                    Check(invocations == 0, "pending commit Flush cannot call native Save");
                    flush.Release.Set();
                    await Program.MustComplete(intent);
                    Check(f.Ops.TryCommitSaveAtSafePoint(id, Execute) && invocations == 1 && f.Ops.HasNativeFence,
                        "the durable intent permits one call and owns the native fence");
                    await Reject(() => f.Ops.PersistCommitIntentAsync(unstarted.OperationId!), "NATIVE_LOAD_FENCED");
                    var close = f.Ops.CloseAsync();
                    Check(!close.IsCompleted && f.Ops.Lookup(key, f.Subject).MayHaveApplied, "owner close waits for the actual native save");
                    native.SetResult(true);
                    await Program.MustComplete(close);
                    Check(f.Ops.Lookup(key, f.Subject).Save?.Artifact?.Sha256 == artifact.Sha256 && !f.Ops.HasNativeFence,
                        "normal close retains the verified save receipt and releases the native fence");
                    Check(f.Ops.Lookup(next, f.Subject).Save?.ReasonCode == "OWNER_STOPPED",
                        "normal close seals accepted saves that never entered the native queue");
                    await f.Reopen();
                    Check(f.Ops.Lookup(key, f.Subject).Save?.Artifact?.Sha256 == artifact.Sha256 &&
                        f.Ops.Lookup(next, f.Subject).Save?.Submission == SubmissionKnowledge.NotSubmitted &&
                        f.Fold().AllRecordsValid && invocations == 1, "reopen restores both receipts without native replay");
                    var resume = f.Ops.ReadTaskResume(taskId, null, f.Subject);
                    Check(resume is Contracts.TaskResumeEvidenceV6Found { GoalRevision: 1, TaskOriginRelation: "sameCity",
                        Save: Contracts.TaskResumeEvidenceV6FoundSaveVerified { TaskOriginRelation: "sameLoad", CurrentVersionMatch: "unknown", BoundGoalRevision: 1 } verified } &&
                        verified.OperationId == id && verified.Fingerprint.Sha256 == artifact.Sha256 && verified.Fingerprint.Bytes == artifact.Bytes && invocations == 1,
                        "a new authority restores original task and save from one journal without adopting the previous live version");
                    Check(await f.Ops.TryRetireAsync() == OperationRetentionOutcome.Installed &&
                        f.Ops.Lookup(next, f.Subject).Reason == "RETENTION_NOT_COVERED" && f.Ops.Lookup(key, f.Subject).State == "succeeded",
                        "rotation keeps the last successful task save and retires an unrelated resolved operation");
                    await f.Reopen();
                    Check(f.Ops.ReadTaskResume(taskId, null, f.Subject) is Contracts.TaskResumeEvidenceV6Found {
                        Save: Contracts.TaskResumeEvidenceV6FoundSaveVerified { BoundGoalRevision: 1 } retained } && retained.OperationId == id,
                        "the same linked receipt is selected after a rotated authority reopens");
                    await Done(f.Ops.StopTaskAsync(taskId, 1, f.Subject));
                    Check(await f.Ops.TryRetireAsync() == OperationRetentionOutcome.Installed &&
                        f.Ops.Lookup(key, f.Subject).Reason == "RETENTION_NOT_COVERED" && f.Fold().AllRecordsValid,
                        "retiring a stopped task can release its last save record at the same cut");
                }
                finally { flush.Release.Set(); native.TrySetResult(false); }

                async Task<SaveOperationFinished> Execute(string operationId, LocalSaveTarget command, SaveCommitPort enter)
                {
                    var running = enter.Invoke(() => { invocations++; return native.Task; });
                    if (running == null || enter.Invoke(() => { invocations++; return native.Task; }) != null)
                        throw new InvalidOperationException("The save invocation guard did not admit exactly once.");
                    return new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted, "SAVE_ARTIFACT_VERIFIED",
                        await running.ConfigureAwait(false), true, artifact);
                }
            }
        }

        private static async Task TaskSaveStopsBeforeNativeCall()
        {
            Program.Stage = "task stop fences a save prepared on the current world before native invocation";
            using var f = new Fixture();
            string taskId = (await Done(f.Ops.CreateTaskAsync(f.Key("stoppable-save"), Goal("Keep the city"), f.Subject))).Receipt!.TaskId;
            var key = f.Key("delayed-save");
            var target = new LocalSaveTarget("Stopped save", 4096);
            string id = f.Ops.BeginScheduledSave(key, target, new TaskSaveBinding(taskId, 1, 1), f.Subject).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(id));
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            f.Ops.AdvanceScheduledOperation(Execute);
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(Execute);
            try { await Done(f.Ops.StopTaskAsync(taskId, 1, f.Subject)); }
            finally { release.TrySetResult(true); }
            await Program.MustComplete(f.Ops.DrainAsync(id));
            Check(calls == 0 && f.Ops.Lookup(key, f.Subject).Save?.Submission == SubmissionKnowledge.NotSubmitted &&
                f.Ops.ReadTaskResume(taskId, null, f.Subject) is Contracts.TaskResumeEvidenceV6Found { Activity: "stopped", Save: null },
                "a stop after save preparation admission prevents the native call and leaves no selected save");

            async Task<SaveOperationFinished> Execute(string operationId, LocalSaveTarget _, SaveCommitPort enter)
            {
                enter.RequirePreparationCurrent();
                await release.Task;
                RejectRead(enter.RequirePreparationCurrent, "SAVE_COMMIT_GUARD_REJECTED");
                var native = enter.Invoke(() => { calls++; return Task.FromResult(true); });
                return new SaveOperationFinished(operationId, native == null ? SubmissionKnowledge.NotSubmitted : SubmissionKnowledge.Submitted,
                    "SAVE_COMMIT_GUARD_REJECTED");
            }
        }

        private static async Task GameExitUsesConfirmedSaveAndOriginalKey()
        {
            Program.Stage = "game exit uses the same writer, saved scope, and one physical request";
            using var f = new Fixture();
            RejectRead(() => f.Ops.BeginGameExit(f.Key("unconfirmed-exit"), new GameExitTarget("unverified-save"), f.Subject),
                "EXIT_SAVE_UNCONFIRMED");

            var saveKey = f.Key("exit-save");
            string save = f.Ops.BeginScheduledSave(saveKey, new LocalSaveTarget("Exit save", 4096), null, f.Subject).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(save));
            f.Ops.AdvanceScheduledOperation(Save);
            await Program.MustComplete(f.Ops.DrainAsync(save));
            f.Ops.AdvanceScheduledOperation(Save);
            await Program.MustComplete(f.Ops.DrainAsync(save));
            Check(f.Ops.Lookup(saveKey, f.Subject).State == "succeeded", "the explicit save is durably confirmed before exit acceptance");

            var key = f.Key("exit");
            var target = new GameExitTarget(save);
            string exit = f.Ops.BeginGameExit(key, target, f.Subject).OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(exit));
            int nativeCalls = 0;
            for (int i = 0; i < 2; i++)
            {
                f.Ops.AdvanceScheduledOperation(Save, gameExit: Quit);
                await Program.MustComplete(f.Ops.DrainAsync(exit));
            }
            var receipt = f.Ops.Lookup(key, f.Subject);
            Check(receipt.State == "unknown" && receipt.Durability == "durable" && receipt.GameExit is {
                Submission: SubmissionKnowledge.Submitted, ReasonCode: "GAME_EXIT_REQUESTED" } && nativeCalls == 1,
                "returning from the native request is recorded without claiming the process exited");
            Check(f.Ops.BeginGameExit(key, target, f.Subject).OperationId == exit, "a duplicate key returns the original exit");
            RejectRead(() => f.Ops.BeginGameExit(key, new GameExitTarget(null), f.Subject), "IDEMPOTENCY_CONFLICT");
            RejectRead(() => f.Ops.BeginGameExit(f.Key("different-exit"), target, f.Subject), "OPERATION_ADMISSION_BUSY");

            f.Host.State = NativeHostState.Alive;
            await f.Reopen();
            Check(f.Fold().AllRecordsValid && f.Ops.Lookup(key, f.Subject).GameExit?.ReasonCode == "GAME_EXIT_REQUESTED",
                "the actual journal reopens with the original request and its save reference");
            RejectRead(() => f.Ops.BeginGameExit(f.Key("wrong-load-save"), target, f.Subject), "EXIT_SAVE_UNCONFIRMED");
            RejectRead(() => f.Ops.BeginGameExit(f.Key("new-key-before-exit"), new GameExitTarget(null), f.Subject), "OPERATION_ADMISSION_BUSY");

            async Task<SaveOperationFinished> Save(string id, LocalSaveTarget _, SaveCommitPort enter)
            {
                enter.RequirePreparationCurrent();
                bool saved = await enter.Invoke(() => Task.FromResult(true))!;
                return new SaveOperationFinished(id, SubmissionKnowledge.Submitted, "SAVE_COMPLETED", saved, true,
                    new SaveArtifactProof(new string('1', 32), new string('2', 32), 1024, new string('a', 64)));
            }

            GameExitFinished Quit(string id, WorldContextSnapshot _, Func<Action, bool> enter)
            {
                Check(enter(() => nativeCalls++), "native quitting enters through the current authority");
                return new GameExitFinished(id, SubmissionKnowledge.Submitted, "GAME_EXIT_REQUESTED");
            }
        }

        private static async Task NativePlaythroughRequiresCheckpointAcrossLoads()
        {
            Program.Stage = "same native playthrough across loads does not authorize a task write";
            using var f = new Fixture();
            var nativeId = new Guid("bc2eb63f-2664-48df-be9c-2bbde0695b37");
            string city = NativePlaythroughIdentity.FromSession(nativeId)!;
            Check(NativePlaythroughIdentity.FromSession(nativeId) == city &&
                NativePlaythroughIdentity.FromSession(Guid.Empty) == null &&
                NativePlaythroughIdentity.FromSession(new Guid("4363d8cc-339f-454c-9dea-6bcf1e053f6e")) != city,
                "native playthroughs have a stable derived ID and an empty origin stays unknown");
            f.Context.EnterMenu();
            Check(f.Context.ObserveAttachedReady(f.Context.Read().Generation, new string('1', 32), city) &&
                f.Context.Read().CityId == city && f.Context.Read().SourceSaveAssetId == new string('1', 32),
                "ready attachment preserves lineage and source asset independently");
            string taskId = (await Done(f.Ops.CreateTaskAsync(f.Key("native-city"), Goal(), f.Subject))).Receipt!.TaskId;
            await Done(f.Ops.ReviseTaskGoalAsync(f.Key("same-generation"), taskId, 1, 1, Goal("Refine in the current city"), f.Subject));
            f.Ready(city);
            Check(f.Ops.ReadTaskResume(taskId, null, f.Subject) is Contracts.TaskResumeEvidenceV6Found {
                GoalRevision: 2, TaskOriginRelation: "sameCity"
            }, "a different generation of the same playthrough is identified as the same city");
            await Reject(() => f.Ops.ReviseTaskGoalAsync(f.Key("old-save-revision"), taskId, 2, 1, Goal(), f.Subject), "STALE_CONTEXT");
            RejectRead(() => f.Ops.BeginScheduledSave(f.Key("old-save-binding"), new LocalSaveTarget("Other branch", 4096),
                new TaskSaveBinding(taskId, 2, 1), f.Subject), "TASK_SAVE_SOURCE_UNCONFIRMED");
            Check(f.Fold().AllRecordsValid, "the same-load revision is accepted by journal replay");
        }

        private static async Task TaskSaveContinuesFromVerifiedLoad()
        {
            Program.Stage = "task-bound saves continue from exact loaded receipts across restarts and retention";
            using var f = new Fixture();
            Check(f.Context.ObserveReady(f.Context.EnterLoading()), "a ready city can start without a persistent city ID");
            string taskId = (await Done(f.Ops.CreateTaskAsync(f.Key("continue-save"), Goal("Keep the city"), f.Subject))).Receipt!.TaskId;
            string otherTask = (await Done(f.Ops.CreateTaskAsync(f.Key("other-save-task"), Goal("Other work in the same load"), f.Subject))).Receipt!.TaskId;
            var binding = new TaskSaveBinding(taskId, 1, 1);
            var first = new SaveArtifactProof(new string('1', 32), new string('2', 32), 1024, new string('b', 64));
            var second = new SaveArtifactProof(new string('3', 32), new string('4', 32), 1536, new string('c', 64));
            var third = new SaveArtifactProof(new string('5', 32), new string('6', 32), 2048, new string('d', 64));
            var other = new SaveArtifactProof(new string('9', 32), new string('a', 32), 512, new string('f', 64));
            string otherId = await Save("different task checkpoint", other, new TaskSaveBinding(otherTask, 1, 1));
            string firstId = await Save("first checkpoint", first);
            await f.Reopen();

            var previous = new LocalSaveVersion(first.MetadataAssetId, first.Bytes, first.Sha256);
            var overwrite = new LocalSaveTarget("first checkpoint", 4096, previous: previous);
            foreach (string? provider in new[] { LoadTarget.CloudProviderId("Steam"), null })
            {
                Check(f.Context.ObserveReady(f.Context.EnterLoading(), sourceSaveAssetId: first.MetadataAssetId, sourceSaveProviderId: provider),
                    "the same asset ID can be observed with a cloud or unresolved provider");
                Check(f.Ops.ReadTaskResume(taskId, firstId, f.Subject) is Contracts.TaskResumeEvidenceV6Found {
                    Save: Contracts.TaskResumeEvidenceV6FoundSaveVerified receipt } &&
                    receipt.CurrentVersionMatch == (provider == null ? "unknown" : "differentAsset"),
                    "a matching ID alone never identifies the loaded local checkpoint");
                RejectRead(() => f.Ops.BeginScheduledSave(f.Key("other-storage"), overwrite, null, f.Subject), "SAVE_TARGET_OUTSIDE_SCOPE");
            }

            var target = new LocalSaveTarget("continued checkpoint", 4096);
            Check(f.Context.ObserveReady(f.Context.EnterLoading(), sourceSaveAssetId: first.MetadataAssetId, sourceSaveProviderId: "local"),
                "native UI can establish the local asset, with the package version still unknown");
            RejectRead(() => f.Ops.BeginScheduledSave(f.Key("asset-only"), target, binding, f.Subject), "TASK_SAVE_SOURCE_UNCONFIRMED");
            await Load(first, new string('f', 64));
            RejectRead(() => f.Ops.BeginScheduledSave(f.Key("different-same-id"), target, binding, f.Subject), "TASK_SAVE_SOURCE_UNCONFIRMED");
            await Load(first, first.Sha256);
            RejectRead(() => f.Ops.BeginScheduledSave(f.Key("other-task"), target, new TaskSaveBinding(otherTask, 1, 1), f.Subject),
                "TASK_SAVE_SOURCE_UNCONFIRMED");
            string secondId = await Save(target.Name, second);
            Check(f.Context.ObserveReady(f.Context.EnterLoading(), sourceSaveAssetId: first.MetadataAssetId, sourceSaveProviderId: "local"),
                "manual reload can identify an older asset with no package hash");
            Check(f.Ops.ReadTaskResume(taskId, null, f.Subject) is Contracts.TaskResumeEvidenceV6Found {
                LoadBinding: "needsRecheck", LatestSaveOperationId: { } latestAssetOnly, Save: Contracts.TaskResumeEvidenceV6FoundSaveVerified {
                    CurrentVersionMatch: "assetOnly", OperationId: { } matchedAssetOnly } } &&
                latestAssetOnly == secondId && matchedAssetOnly == firstId,
                "the older checkpoint receipt is visible while its loaded version remains unknown");
            RejectRead(() => f.Ops.BeginScheduledSave(f.Key("older-asset-only"), target, binding, f.Subject),
                "TASK_SAVE_SOURCE_UNCONFIRMED");
            await Load(first, first.Sha256);
            Check(f.Ops.ReadTaskResume(taskId, null, f.Subject) is Contracts.TaskResumeEvidenceV6Found {
                LoadBinding: "verifiedCheckpoint", LatestSaveOperationId: { } latest, Save: Contracts.TaskResumeEvidenceV6FoundSaveVerified {
                    CurrentVersionMatch: "exact", OperationId: { } matched } } && latest == secondId && matched == firstId,
                "loading the older checkpoint selects its exact receipt and still identifies the latest checkpoint");
            Check(f.Ops.ReadTaskResume(taskId, secondId, f.Subject) is Contracts.TaskResumeEvidenceV6Found {
                LoadBinding: "verifiedCheckpoint",
                Save: Contracts.TaskResumeEvidenceV6FoundSaveVerified { CurrentVersionMatch: "differentAsset", OperationId: { } requested } } &&
                requested == secondId, "an explicit receipt selector does not change the current task binding");
            long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
            var discovery = (Contracts.TaskResumeEvidenceV6Found)f.Ops.ReadTaskResume(taskId, null, f.Subject, checkpointPage: new());
            var checkpoints = discovery.CheckpointPage.Value.Items;
            var older = checkpoints.Single(item => item.OperationId == firstId);
            Check(checkpoints.Select(item => item.OperationId).SequenceEqual(new[] { firstId, secondId }.OrderBy(id => id, StringComparer.Ordinal)) &&
                older.Name == "first checkpoint" && older.GoalRevision == 1 && older.MetadataAssetId == first.MetadataAssetId &&
                older.Fingerprint.Bytes == first.Bytes && older.Fingerprint.Sha256 == first.Sha256 &&
                f.Ops.ReadTaskResume(otherTask, null, f.Subject, checkpointPage: new()) is Contracts.TaskResumeEvidenceV6Found otherEvidence &&
                otherEvidence.CheckpointPage.Value.Items.Single().OperationId == otherId &&
                f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through,
                "task ID alone discovers retained checkpoint versions after recovery without mixing tasks or writing");
            string thirdId = await Save("branch from the first checkpoint", third);
            var confirmed = f.Journal.CaptureConfirmedPrefix()!;
            var saved = confirmed.Records.Single(row => row.Entry is OperationAccepted accepted && accepted.Intent.OperationId == thirdId);
            var resumed = ((OperationAccepted)saved.Entry).Intent;
            Check(saved.SchemaRevision == 16 && resumed.Source.CityId == null && resumed.TaskSaveSource?.OperationId == firstId &&
                resumed.TaskSaveSource.Version.Sha256 == first.Sha256 && f.Fold().AllRecordsValid,
                "a retained older save is eligible with exact loaded bytes and the same task revision");

            var badProof = new TaskSaveSource(firstId, new LocalSaveVersion(first.MetadataAssetId, first.Bytes, new string('e', 64)));
            var forged = new OperationIntent(resumed.OperationId, resumed.OriginInstanceId, resumed.Key,
                OperationCommandHash.Compute(resumed.Source, resumed.Target, binding, badProof), resumed.ProfileId, resumed.AuthorityEpoch,
                resumed.GrantEpoch, resumed.Source, resumed.Target, resumed.ProfileInstanceId, binding, badProof);
            var changed = confirmed.Records.Select(row => row.Sequence == saved.Sequence
                ? new JournalRecord(row.Sequence, row.EnvironmentId, new OperationAccepted(forged), 16) : row).ToArray();
            Check(!JournalFactsFold.FoldMixed(changed).AllRecordsValid, "the fold rejects a proof that does not match its retained earlier receipt");

            Check(await f.Ops.TryRetireAsync() == OperationRetentionOutcome.Installed &&
                f.Ops.Lookup(firstId, f.Subject).State == "succeeded" &&
                f.Ops.Lookup(secondId, f.Subject).Reason == "RETENTION_NOT_COVERED",
                "rotation keeps the loaded source needed for current writes and retires a superseded unrelated checkpoint");
            f.Context.EnterMenu();
            Check(await f.Ops.TryRetireAsync() == OperationRetentionOutcome.Installed &&
                f.Ops.Lookup(firstId, f.Subject).Reason == "RETENTION_NOT_COVERED",
                "the source receipt can retire after its loaded scope ends without pinning the saved lineage");
            await f.Reopen();
            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(prefix.CompactedSeedFrames == prefix.ThroughSequence && !JournalFactsFold.FoldMixed(prefix.Records).AllRecordsValid &&
                f.Ops.ReadTaskResume(taskId, null, f.Subject, checkpointPage: new()) is Contracts.TaskResumeEvidenceV6Found {
                    Save: Contracts.TaskResumeEvidenceV6FoundSaveVerified { BoundGoalRevision: 1 } kept } found &&
                kept.OperationId == thirdId && found.CheckpointPage.Value.Items.Single().OperationId == thirdId,
                "the verified retained seed recovers the checkpoint without making unmarked history trust a missing receipt");

            var tail = new OperationIntent("missing-proof-tail", resumed.Source.InstanceId, f.Key("test-missing-proof"),
                resumed.CommandHash, resumed.ProfileId, resumed.AuthorityEpoch, resumed.GrantEpoch, resumed.Source, resumed.Target,
                resumed.ProfileInstanceId, binding, resumed.TaskSaveSource);
            Check(!JournalFactsFold.FoldMixed(prefix.Records.Append(new JournalRecord(prefix.ThroughSequence + 1,
                EnvironmentId, new OperationAccepted(tail), 16)).ToArray(), prefix.CompactedSeedFrames).AllRecordsValid,
                "fresh records after a retained seed still require an available earlier receipt");
            await Load(third, third.Sha256);
            var published = HistoryProjection.FromMixedConfirmedPrefix(f.Journal.CaptureConfirmedPrefix()!, EnvironmentId,
                Program.ProductVersion, f.Context.Read().InstanceId, new string('a', 64), 1000);
            Check(published.Select(thirdId).Save?.Receipt.Artifact?.Sha256 == third.Sha256 &&
                f.Ops.ReadTaskResume(taskId, null, f.Subject) is Contracts.TaskResumeEvidenceV6Found {
                    Save: Contracts.TaskResumeEvidenceV6FoundSaveVerified { CurrentVersionMatch: "exact" } },
                "both the history projection and live resume read recognize the kept checkpoint after rotation");
            var fourth = new SaveArtifactProof(new string('7', 32), new string('8', 32), 2560, new string('e', 64));
            string fourthId = await Save("continue after retirement", fourth);
            var folded = f.Fold();
            Check(folded.AllRecordsValid && folded.Operations.Single(item => item.Intent.OperationId == fourthId)
                .Intent.TaskSaveSource?.OperationId == thirdId, "a new save can succeed from the retained checkpoint without its retired ancestors");

            var revisedGoal = Goal("Revised on the loaded checkpoint");
            var revisedKey = f.Key("resume-goal");
            var revised = Receipt(await Done(f.Ops.ReviseTaskGoalAsync(revisedKey, taskId, 1, 1, revisedGoal, f.Subject)));
            long revisedSequence = revised.Journal!.Sequence;
            Check(revised.GoalRevision == 2 && revised.TaskId == taskId &&
                Receipt(await Done(f.Ops.ReviseTaskGoalAsync(revisedKey, taskId, 1, 1, revisedGoal, f.Subject))).Journal?.Sequence == revisedSequence,
                "the exact loaded receipt permits a new revision and repeating its key reads the original decision");
            await Done(f.Ops.ReviseTaskGoalAsync(f.Key("revise-resumed-scope"), taskId, 2, 1, Goal("Refined on this generation"), f.Subject));
            var fifth = new SaveArtifactProof(new string('9', 32), new string('a', 32), 3072, new string('f', 64));
            string fifthId = await Save("save the updated task", fifth, new TaskSaveBinding(taskId, 3, 1));
            var afterRevision = f.Journal.CaptureConfirmedPrefix()!;
            var revisedRecord = afterRevision.Records.Single(row => row.Sequence == revisedSequence);
            Check(revisedRecord is { SchemaRevision: 17, Entry: TaskGoalRevised { ResumeSource: { } proof } } &&
                proof.OperationId == thirdId && proof.Version.Sha256 == third.Sha256 && f.Fold().AllRecordsValid &&
                afterRevision.Records.Single(row => row.Entry is OperationAccepted accepted && accepted.Intent.OperationId == fifthId)
                    is { SchemaRevision: 15, Entry: OperationAccepted { Intent: { TaskSaveSource: null } } },
                "only the cross-load revision needs proof; the current generation carries later revisions and saves");

            var history = f.PublishAndRead(HistoryProjection.FromMixedConfirmedPrefix(afterRevision, EnvironmentId, Program.ProductVersion,
                f.Context.Read().InstanceId, new string('a', 64), 1000));
            Check(history.FrameVersion == 11 && history.Records.Any(record => record.ReasonCode == "TARGET_READY_PROVEN") &&
                history.TaskRecords.Single(row => row.Sequence == revisedSequence).Entry is
                TaskGoalRevised { ResumeSource: { } publishedProof } && publishedProof.OperationId == thirdId &&
                publishedProof.Version.Sha256 == third.Sha256,
                "the physical checkpoint retains the revised goal, its exact source proof and a load terminal reason");
            Check(await f.Ops.TryRetireAsync() == OperationRetentionOutcome.Installed &&
                f.Ops.ReadTaskResume(taskId, null, f.Subject) is Contracts.TaskResumeEvidenceV6Found {
                    LoadBinding: "current", LatestSaveOperationId: { } latestRevised, GoalRevision: 3,
                    Save: Contracts.TaskResumeEvidenceV6FoundSaveVerified { CurrentVersionMatch: "exact", BoundGoalRevision: 1 } loadedEarlier } &&
                latestRevised == fifthId && loadedEarlier.OperationId == thirdId,
                "rotation preserves the active loaded checkpoint after goal revisions and a later save");
            await Load(third, third.Sha256);
            Check(f.Ops.ReadTaskResume(taskId, null, f.Subject) is Contracts.TaskResumeEvidenceV6Found {
                LoadBinding: "needsRecheck", GoalRevision: 3,
                Save: Contracts.TaskResumeEvidenceV6FoundSaveVerified { CurrentVersionMatch: "exact", BoundGoalRevision: 1 } olderCheckpoint } &&
                olderCheckpoint.OperationId == thirdId,
                "an exact older goal checkpoint is still readable but cannot identify the current task binding after reloading");
            await Reject(() => f.Ops.ReviseTaskGoalAsync(f.Key("older-goal-checkpoint"), taskId, 3, 1, Goal(), f.Subject), "STALE_CONTEXT");
            Check(f.Context.ObserveReady(f.Context.EnterLoading(), sourceSaveAssetId: fifth.MetadataAssetId, sourceSaveProviderId: "local"),
                "the new native scope reports a local asset ID");
            await Reject(() => f.Ops.ReviseTaskGoalAsync(f.Key("unverified-next-load"), taskId, 3, 1, Goal(), f.Subject), "STALE_CONTEXT");
            Check(await f.Ops.TryRetireAsync() == OperationRetentionOutcome.Installed &&
                f.Ops.Lookup(thirdId, f.Subject).Reason == "RETENTION_NOT_COVERED", "the last revision proof does not pin an older save indefinitely");
            await f.Reopen();
            await Load(fifth, fifth.Sha256, continuing: true);
            Check(f.Fold().AllRecordsValid && f.Ops.ReadTaskResume(taskId, null, f.Subject) is Contracts.TaskResumeEvidenceV6Found {
                Save: Contracts.TaskResumeEvidenceV6FoundSaveVerified { BoundGoalRevision: 3, CurrentVersionMatch: "exact" } savedFifth } &&
                savedFifth.OperationId == fifthId, "local Continue after restart reconnects the compacted task to its exact save");
            var continuedIds = new List<string> { fifthId };
            string pageContext = f.Ops.IssueWriteContext(f.Subject);
            for (int number = 1; number <= 16; number++)
            {
                if (number == 9) pageContext = f.Ops.IssueWriteContext(f.Subject);
                string assetId = new Guid(number, 0, 0, new byte[8]).ToString("N");
                var additionalSave = new SaveArtifactProof(assetId, fifth.DataAssetId, 1024 + number, fifth.Sha256);
                var key = new SubmissionKey(pageContext, "checkpoint-" + number);
                continuedIds.Add(await Save("checkpoint " + number, additionalSave, new TaskSaveBinding(taskId, 3, 1), key));
                if (number == 7)
                {
                    var fullPage = ReadPage();
                    Check(fullPage.Items.Count == 8 && fullPage.NextAfterOperationId == null,
                        "a full page without more matches has no next cursor");
                }
            }
            var firstPage = ReadPage();
            var middlePage = ReadPage(firstPage.NextAfterOperationId);
            var lastPage = ReadPage(middlePage.NextAfterOperationId);
            Check(firstPage.Items.Count == 8 && firstPage.Items.Last().OperationId == firstPage.NextAfterOperationId &&
                middlePage.Items.Count == 8 && middlePage.Items.Last().OperationId == middlePage.NextAfterOperationId &&
                lastPage.NextAfterOperationId == null && lastPage.Items.Count == 1 &&
                firstPage.Items.Concat(middlePage.Items).Concat(lastPage.Items).Select(item => item.OperationId)
                    .SequenceEqual(continuedIds.OrderBy(id => id, StringComparer.Ordinal)),
                "checkpoint pages cover the retained task receipts once using the original operation ID cursor");
            var pastEnd = ReadPage(lastPage.Items.Single().OperationId);
            Check(pastEnd.Items.Count == 0 && pastEnd.NextAfterOperationId == null, "the last checkpoint is excluded by its cursor");
            await Done(f.Ops.StopTaskAsync(taskId, 1, f.Subject));
            await Reject(() => f.Ops.ReviseTaskGoalAsync(f.Key("resume-stopped"), taskId, 3, 2, Goal(), f.Subject), "TASK_STOPPED");

            Contracts.TaskResumeEvidenceV6FoundCheckpointPage ReadPage(string? afterId = null) =>
                ((Contracts.TaskResumeEvidenceV6Found)f.Ops.ReadTaskResume(taskId, null, f.Subject,
                    checkpointPage: new() {
                        AfterOperationId = afterId == null ? default : new Contracts.Optional<string>(afterId)
                    })).CheckpointPage.Value;

            async Task<string> Save(string name, SaveArtifactProof artifact, TaskSaveBinding? scopeBinding = null, SubmissionKey? submission = null)
            {
                var save = new LocalSaveTarget(name, 4096);
                var key = submission ?? f.Key("save");
                var selectedBinding = scopeBinding ?? binding;
                string id = f.Ops.BeginScheduledSave(key, save, selectedBinding, f.Subject).OperationId!;
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(Execute);
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(Execute);
                await Program.MustComplete(f.Ops.DrainAsync(id));
                Check(f.Ops.Lookup(key, f.Subject).Save?.Artifact?.Sha256 == artifact.Sha256 &&
                    f.Ops.BeginScheduledSave(key, save, selectedBinding, f.Subject).OperationId == id,
                    "a completed task save is durable and the original key remains idempotent");
                return id;

                async Task<SaveOperationFinished> Execute(string op, LocalSaveTarget _, SaveCommitPort enter)
                {
                    bool result = await enter.Invoke(() => Task.FromResult(true))!;
                    return new SaveOperationFinished(op, SubmissionKnowledge.Submitted, "SAVE_COMPLETED", result, true, artifact);
                }
            }

            async Task Load(SaveArtifactProof artifact, string sha, bool continuing = false)
            {
                var version = new LocalSaveVersion(artifact.MetadataAssetId, artifact.Bytes, sha);
                if (continuing) f.Context.EnterMenu();
                var target = continuing ? LoadTarget.NativeContinue(artifact.MetadataAssetId, new string('1', 64)) :
                    LoadTarget.ExactLocalSave(artifact.MetadataAssetId, sha, artifact.Bytes);
                string id = f.Ops.BeginScheduledOperation(f.Key("load-version"), target, f.Subject).OperationId!;
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(NoSave, Confirm);
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(NoSave, Confirm);
                await Program.MustComplete(f.Ops.DrainAsync(id));

                Task<LoadReadyObservation?> Confirm(LoadTarget request, Action requirePreparationCurrent, Func<INativeLoadPort, bool> enter)
                {
                    requirePreparationCurrent();
                    var current = f.Context.Read();
                    string? transition = null;
                    if (!enter(new NativeLoadGate(current.InstanceId, intent => {
                        transition = intent.TransitionId;
                        f.Context.ObserveReady(f.Context.EnterLoading(), sourceSaveAssetId: request.AssetId, sourceSaveProviderId: "local");
                        return NativeLoadInvocation.Started(Task.FromResult(true), request);
                    }))) return Task.FromResult<LoadReadyObservation?>(null);
                    return Task.FromResult<LoadReadyObservation?>(new LoadReadyObservation(f.Context.Read(), request, transition,
                        continuing ? version : null));
                }
                Task<SaveOperationFinished> NoSave(string _, LocalSaveTarget __, SaveCommitPort ___) =>
                    throw new InvalidOperationException("Loading cannot call Save.");
            }
        }

        private static async Task AutosaveAuthorityCommitAndRecovery()
        {
            Program.Stage = "autosave uses the same writer, actual commit guard, recovery and two-bank rotation";
            var expected = new AutosaveSettingsValues(false, 600, 2);
            var desired = new AutosaveSettingsValues(true, 300, 0);
            var target = new AutosaveSettingsChangeTarget(expected, desired);
            using (var flush = new ControlledFlush())
            using (var f = new Fixture(flush))
            {
                f.Context.EnterMenu();
                var key = f.Key("change-autosave");
                string id = f.Ops.BeginScheduledOperation(key, target, f.Subject).OperationId!;
                await Program.MustComplete(f.Ops.DrainAsync(id));
                var accepted = f.Ops.Lookup(key, f.Subject);
                Check(accepted.AutosaveTarget?.Expected.Equals(expected) == true && accepted.Autosave == null &&
                    accepted.Durability == "durable" && accepted.State == "queued", "menu admission records both settings values");
                Check(f.Ops.BeginScheduledOperation(key, new AutosaveSettingsChangeTarget(expected, desired), f.Subject).OperationId == id,
                    "an identical settings target joins the original receipt");
                RejectRead(() => f.Ops.BeginScheduledOperation(key, new AutosaveSettingsChangeTarget(
                    new AutosaveSettingsValues(false, 600, 3), desired), f.Subject), "IDEMPOTENCY_CONFLICT");

                int calls = 0;
                try
                {
                    flush.Arm(1);
                    f.Ops.AdvanceScheduledOperation(NoSave, autosave: Execute);
                    await Program.MustComplete(flush.Entered.Task);
                    f.Ops.AdvanceScheduledOperation(NoSave, autosave: Execute);
                    Check(calls == 0 && !f.Ops.Lookup(key, f.Subject).MayHaveApplied, "pending intent Flush cannot call settings Apply");
                }
                finally { flush.Release.Set(); }
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(NoSave, autosave: Execute);
                await Program.MustComplete(f.Ops.DrainAsync(id));
                var complete = f.Ops.Lookup(id, f.Subject);
                Check(calls == 1 && complete.Autosave?.Submission == SubmissionKnowledge.Submitted &&
                    complete.Autosave.Applied?.Equals(desired) == true && complete.Autosave.Persisted?.Equals(desired) == true &&
                    complete.State == "succeeded" && complete.Durability == "durable" && !f.Ops.HasNativeFence,
                    "the authenticated guard enters once and persists both actual observations");

                var records = f.Journal.CaptureConfirmedPrefix()!.Records;
                Check(records.Skip(1).All(record => record.SchemaRevision == 5) && f.Fold().AllRecordsValid,
                    "the real mixed writer uses the typed frame revision for the entire settings chain");
                var bad = new AutosaveSettingsFinished(id, SubmissionKnowledge.Submitted, "SETTINGS_VERIFIED", expected, expected);
                Check(!JournalFactsFold.FoldMixed(records.Take(3).Concat(new[] { new JournalRecord(4, EnvironmentId, bad, 5) }).ToArray()).AllRecordsValid,
                    "matching file and memory values cannot establish success for a different committed target");
                Check(!JournalFactsFold.FoldMixed(new[] { records[0], records[1], new JournalRecord(3, EnvironmentId, complete.Autosave!, 5) }).AllRecordsValid,
                    "a settings terminal cannot invent a missing original intent");

                f.Ready("city-a");
                await f.Complete(f.Key("retire-old-load"));
                var unresolvedKey = new SubmissionKey(key.WriteContextId, "unresolved-autosave");
                var source = f.Context.Read();
                var subject = f.Subject;
                var unresolved = new OperationIntent("interrupted-autosave", source.InstanceId, unresolvedKey,
                    OperationCommandHash.Compute(source, target), subject.ProfileId, subject.AuthorityEpoch, subject.Epoch,
                    source, target, subject.ProfileInstanceId);
                using (var reservation = f.Journal.TryReserveOperation()!)
                {
                    await Done(reservation.AppendAsync(new OperationAccepted(unresolved), JournalSlot.Normal));
                    await Done(reservation.AppendAsync(new CommitIntended(unresolved.OperationId, target, f.Host.Current), JournalSlot.Normal));
                }
                f.Host.State = NativeHostState.Alive;
                await f.Reopen(sealRecovery: false);
                var beforeSeal = f.Ops.Lookup(unresolvedKey, f.Subject);
                Check(beforeSeal.Autosave == null && beforeSeal.State == "unknown" && beforeSeal.MayHaveApplied && f.Ops.HasNativeFence,
                    "interrupted settings commits retain the original host fence");
                await Program.MustComplete(f.Ops.SealRecoveryAsync());
                var sealedReceipt = f.Ops.Lookup(unresolvedKey, f.Subject);
                Check(sealedReceipt.Autosave?.Submission == SubmissionKnowledge.Unknown && sealedReceipt.Durability == "durable" &&
                    sealedReceipt.Autosave.Persisted == null && f.Ops.HasNativeFence && calls == 1,
                    "recovery seals unknown settings without replay or manufactured file evidence");
                var projected = HistoryProjection.FromMixedConfirmedPrefix(f.Journal.CaptureConfirmedPrefix()!, EnvironmentId,
                    Program.ProductVersion, source.InstanceId, new string('e', 64), 1024);
                var published = f.PublishAndRead(projected);
                Check(published.FrameVersion == 4 && published.Records.Count == 1 &&
                    published.Select(unresolvedKey).Autosave?.Receipt.Submission == SubmissionKnowledge.Unknown &&
                    published.Select(key).Autosave?.Receipt.Persisted?.Equals(desired) == true &&
                    published.Select(id).Autosave?.SourceContext.State == "menu",
                    "atomic history preserves the separate settings facts and previous load record");
                var colliding = published.ToContractV4();
                colliding.AutosaveRecords[0].SubmissionKey = colliding.Base.Records[0].SubmissionKey;
                Program.Expect<ArgumentException>(() => HistoryProjection.FromContract(colliding)); checks++;
                var position = f.Journal.CaptureRotationPosition()!;
                var rotation = f.Journal.TryStartRotation(new JournalRotationPlan(position.StoreId, position.ThroughSequence,
                    new[] { id, unresolved.OperationId })) ?? throw new InvalidOperationException("The real settings rotation was rejected.");
                Check((await Done(rotation.Completion)).Outcome == JournalRotationOutcome.Installed, "the same two-bank writer retains settings terminals");
                await f.Reopen();
                Check(f.Ops.Lookup(key, f.Subject).Autosave?.Persisted?.Equals(desired) == true &&
                    f.Ops.Lookup(unresolvedKey, f.Subject).Autosave?.Submission == SubmissionKnowledge.Unknown &&
                    f.Journal.Recovery.Records.Skip(1).All(record => record.SchemaRevision == 5) && calls == 1,
                    "reopening a rotated bank restores both original keys and distinct facts");

                Task<AutosaveSettingsFinished> Execute(string operationId, WorldContextSnapshot sourceContext,
                    AutosaveSettingsChangeTarget command, Action<Action> applyIfCurrent)
                {
                    if (sourceContext.State != "menu") throw new InvalidOperationException("Original menu source was lost.");
                    applyIfCurrent(() => calls++);
                    applyIfCurrent(() => calls++);
                    return Task.FromResult(new AutosaveSettingsFinished(operationId, SubmissionKnowledge.Submitted,
                        "SETTINGS_VERIFIED", command.Desired, command.Desired));
                }
            }

            static Task<SaveOperationFinished> NoSave(string id, LocalSaveTarget target, SaveCommitPort enter) =>
                throw new InvalidOperationException("Settings cannot enter the city-save adapter.");
        }

        private static async Task LoadPreparationStopsWhenInvalidated()
        {
            Program.Stage = "a preparing load releases its resources when authorization or owner lifetime ends";
            foreach (bool revoke in new[] { true, false })
            using (var f = new Fixture())
            {
                var key = f.Key("load-preparation");
                string id = f.Ops.BeginScheduledOperation(key, Target, f.Subject).OperationId!;
                await Program.MustComplete(f.Ops.DrainAsync(id));
                var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool prepared = false, released = false;
                try
                {
                    f.Ops.AdvanceScheduledOperation(NoSave, Prepare);
                    await Program.MustComplete(f.Ops.DrainAsync(id));
                    f.Ops.AdvanceScheduledOperation(NoSave, Prepare);
                    Check(prepared && !f.Ops.HasNativeFence, "valid preparation starts without a native submission");
                    if (revoke)
                        await Program.MustComplete(f.Grants.UpdateAsync("probe", GrantScope.Read, new string('c', 64), null));
                    else f.Ops.RequestStop();
                }
                finally { resume.TrySetResult(true); }
                await Program.MustComplete(f.Ops.DrainAsync(id));
                var receipt = f.Ops.Lookup(key, f.Subject);
                Check(released && receipt.State == "cancelled" && receipt.Durability == "durable" &&
                    receipt.Reason == (revoke ? "COMMIT_GUARD_REJECTED" : "OWNER_STOPPED") &&
                    !receipt.MayHaveApplied && !f.Ops.HasNativeFence,
                    "preparation stops before native submission and retains the original durable receipt");

                async Task<LoadReadyObservation?> Prepare(LoadTarget request, Action requirePreparationCurrent, Func<INativeLoadPort, bool> enter)
                {
                    requirePreparationCurrent();
                    prepared = true;
                    try
                    {
                        await resume.Task.ConfigureAwait(false);
                        requirePreparationCurrent();
                        throw new InvalidOperationException("Stale preparation reached the native entry.");
                    }
                    finally { released = true; }
                }
            }

            static Task<SaveOperationFinished> NoSave(string id, LocalSaveTarget target, SaveCommitPort enter) =>
                throw new InvalidOperationException("Loading cannot call Save.");
        }

        private static async Task SaveGuardAtNativeInvocation()
        {
            Program.Stage = "the save guard acts at native invocation after queue preparation";
            foreach (string change in new[] { "revoked", "new-load", "stopping" })
            using (var f = new Fixture())
            {
                var target = new LocalSaveTarget("Guarded local save", 4096, capturePreview: true);
                var key = f.Key("guarded-save");
                var id = (await Done(f.Ops.SubmitLocalSaveAsync(key, target, f.Subject))).OperationId!;
                await Program.MustComplete(f.Ops.PersistCommitIntentAsync(id));
                var prepared = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                int invocations = 0;
                try
                {
                    Check(f.Ops.TryCommitSaveAtSafePoint(id, Execute) && !f.Ops.Lookup(key, f.Subject).MayHaveApplied,
                        "queue preparation has no native write effect");
                    if (change == "revoked")
                        await Program.MustComplete(f.Grants.UpdateAsync("probe", GrantScope.Read, new string('c', 64), null));
                    else if (change == "new-load") f.Ready("city-a");
                    else f.Ops.RequestStop();
                    prepared.SetResult(true);
                    await Program.MustComplete(f.Ops.DrainAsync(id));
                    var receipt = f.Ops.Lookup(key, f.Subject);
                    Check(invocations == 0 && receipt.Save?.Submission == SubmissionKnowledge.NotSubmitted &&
                        receipt.Save?.ReasonCode == "SAVE_COMMIT_GUARD_REJECTED" && receipt.Durability == "durable" && !f.Ops.HasNativeFence,
                        change + " before the actual SDK call is sealed as a durable refusal");
                }
                finally { prepared.TrySetResult(true); }

                async Task<SaveOperationFinished> Execute(string operationId, LocalSaveTarget command, SaveCommitPort enter)
                {
                    enter.RequirePreparationCurrent();
                    await prepared.Task.ConfigureAwait(false);
                    RejectRead(enter.RequirePreparationCurrent, "SAVE_COMMIT_GUARD_REJECTED");
                    var task = enter.Invoke(() => { invocations++; return Task.FromResult(true); });
                    return new SaveOperationFinished(operationId, task == null ? SubmissionKnowledge.NotSubmitted : SubmissionKnowledge.Unknown,
                        "SAVE_COMMIT_GUARD_REJECTED");
                }
            }
        }

        private static async Task SaveUnknownKeepsNativeFence()
        {
            Program.Stage = "unknown live save retains the shared native fence and its original durable key";
            using (var f = new Fixture())
            {
                var target = new LocalSaveTarget("Unconfirmed local save", 4096);
                var key = f.Key("unconfirmed-save");
                string id = (await Done(f.Ops.SubmitLocalSaveAsync(key, target, f.Subject))).OperationId!;
                await Program.MustComplete(f.Ops.PersistCommitIntentAsync(id));
                int invocations = 0;
                Check(f.Ops.TryCommitSaveAtSafePoint(id, Execute), "save enters the owned native invocation");
                await Program.MustComplete(f.Ops.DrainAsync(id));
                var unknown = await Done(f.Ops.SubmitLocalSaveAsync(key, target, f.Subject));
                Check(unknown.OperationId == id && unknown.Save?.Submission == SubmissionKnowledge.Unknown &&
                    unknown.Durability == "durable" && unknown.MayHaveApplied && f.Ops.HasNativeFence && invocations == 1,
                    "synchronous native exception retains unknown without retry");
                string load = (await Done(f.Ops.SubmitAsync(f.Key("load-after-unknown-save"), Target, f.Subject))).OperationId!;
                await Reject(() => f.Ops.PersistCommitIntentAsync(load), "NATIVE_LOAD_FENCED");

                Task<SaveOperationFinished> Execute(string operationId, LocalSaveTarget command, SaveCommitPort enter)
                {
                    enter.Invoke(() => { invocations++; throw new InvalidOperationException("Synthetic missing native acknowledgment."); });
                    throw new InvalidOperationException("Native exception was unexpectedly suppressed.");
                }
            }
        }

        private static async Task ScopedTaskAdmission()
        {
            Program.Stage = "public task context remains bound to one authenticated loaded scope";
            using (var f = new Fixture())
            {
                var subject = f.Subject;
                var opened = f.Context.Read();
                RejectRead(() => f.Ops.IssueTaskWriteContext(subject, opened.InstanceId, opened.Generation - 1), "STALE_CONTEXT");
                RejectRead(() => f.Ops.IssueTaskWriteContext(subject, "old-instance", opened.Generation), "STALE_CONTEXT");
                string id = f.Ops.IssueTaskWriteContext(subject, opened.InstanceId, opened.Generation);
                var goal = Goal();
                var key = new SubmissionKey(id, "created-once");
                await Reject(() => f.Ops.SubmitAsync(key, Target, subject), "CONTEXT_UNAVAILABLE");
                var created = await Done(f.Ops.CreateTaskAsync(key, goal, subject));
                string original = Receipt(created).TaskId;
                f.Ready("city-a");
                await Reject(() => f.Ops.CreateTaskAsync(new SubmissionKey(id, "new-key-after-reload"), goal, subject), "STALE_CONTEXT");
                var duplicate = f.Ops.BeginCreateTask(key, goal, subject);
                var recorded = f.Ops.LookupTaskCreation(key, subject);
                Check(Receipt(duplicate).TaskId == original && Receipt(recorded).TaskId == original &&
                    f.Ops.LookupTasks(subject).Count == 1, "new loading generation preserves the original decision and refuses fresh use of the old ticket");
                var stopped = await Done(f.Ops.StopTaskAsync(original, 1, subject));
                RejectRead(() => f.Ops.LookupTaskCreation(Receipt(stopped).Decision.Key, subject), "COMMAND_KIND_MISMATCH");
            }
        }

        private static async Task TaskReadFamilyQualification()
        {
            Program.Stage = "Task reads reject the existing Legacy family without changing its original journal";
            using (var f = new Fixture(mixed: false))
            {
                byte[] original = f.ReadJournalBytes(); var subject = f.Subject;
                var key = new SubmissionKey("unissued", "missing-task-decision");
                Check(f.Journal.Recovery.JournalSchemaRevision == 2 && f.Journal.IsHealthy,
                    "the existing journal is healthy Legacy and has no mixed task coverage");
                RejectRead(() => f.Ops.LookupTask("not-created", subject), "TASKS_UNAVAILABLE");
                RejectRead(() => f.Ops.LookupTaskDecision(key, subject), "TASKS_UNAVAILABLE");
                RejectRead(() => f.Ops.ReadTaskGoal("not-created", 1, TaskGoalSection.Title, 0, 128, subject), "TASKS_UNAVAILABLE");
                RejectRead(() => f.Ops.LookupTasks(subject), "TASKS_UNAVAILABLE");
                RejectRead(() => f.Ops.BeginStopTask("not-created", 1, subject), "TASKS_UNAVAILABLE");
                RejectRead(() => f.Ops.ValidateTaskStop("not-created", 1, subject), "TASKS_UNAVAILABLE");
                RejectRead(() => f.Ops.RefreshTaskStopReceipt(key, subject), "TASKS_UNAVAILABLE");
                RejectRead(() => f.Ops.LookupTaskStopDecision("not-created", 1, subject), "TASKS_UNAVAILABLE");
                await f.Grants.UpdateAsync("probe", GrantScope.Control, new string('b', 64), null);
                var controller = f.Subject;
                RejectRead(() => f.Ops.LookupTask("not-created", controller), "UNAUTHORIZED");
                RejectRead(() => f.Ops.LookupTaskDecision(key, controller), "UNAUTHORIZED");
                RejectRead(() => f.Ops.ReadTaskGoal("not-created", 1, TaskGoalSection.Title, 0, 128, controller), "UNAUTHORIZED");
                RejectRead(() => f.Ops.LookupTasks(controller), "UNAUTHORIZED");
                Check(f.Journal.Recovery.JournalSchemaRevision == 2 && f.Journal.IsHealthy && original.SequenceEqual(f.ReadJournalBytes()),
                    "Read authority is checked before family qualification and no Task query migrates, rewrites or expands the Legacy file");
            }
        }

        private static async Task StopPreflightDoesNotAdmitOrGrant()
        {
            Program.Stage = "Stop preflight shares the exact Control/owner/CAS rules without admitting work or preserving a grant";
            using (var flush = new ControlledFlush())
            using (var f = new Fixture(flush))
            {
                var key = f.Key("preflight-create");
                string id = Receipt(await Done(f.Ops.CreateTaskAsync(key, Goal(), f.Subject))).TaskId;
                await f.Grants.UpdateAsync("probe", GrantScope.Control, new string('b', 64), null);
                var controller = f.Subject;
                long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
                int queued = f.Journal.QueuedOrWriting;
                f.Ops.ValidateTaskStop(id, 1, controller);
                RejectRead(() => f.Ops.RefreshTaskStopReceipt(key, controller), "IDEMPOTENCY_CONFLICT");
                using (var reservation = f.Journal.TryReserveTaskStop(id))
                    Check(reservation != null && f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through &&
                        f.Journal.QueuedOrWriting == queued,
                        "Control-only preflight leaves the journal Stop claim available and does not append or queue work");
                RejectRead(() => f.Ops.LookupTask(id, controller), "UNAUTHORIZED");
                RejectRead(() => f.Ops.ValidateTaskStop(id, 2, controller), "TASK_VERSION_CONFLICT");

                await f.Grants.UpdateAsync("other", GrantScope.Control, new string('c', 64), null);
                RejectRead(() => f.Ops.ValidateTaskStop(id, 1, f.Grants.Read("other")!), "TASK_OWNER_MISMATCH");
                await f.Grants.UpdateAsync("probe", GrantScope.Read, new string('d', 64), null);
                RejectRead(() => f.Ops.BeginStopTask(id, 1, controller), "UNAUTHORIZED");
                Check(!f.Ops.LookupTask(id, f.Subject).StopRequested && f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through,
                    "a successful preflight does not retain permission or latch after its Control grant is revoked");

                await f.Grants.UpdateAsync("probe", GrantScope.Read | GrantScope.Control, new string('e', 64), null);
                var current = f.Subject;
                var revisionKey = f.Key("preflight-revision"); flush.Arm(1);
                f.Ops.BeginReviseTaskGoal(revisionKey, id, 1, 1, Goal("Pending revision"), current);
                await Program.MustComplete(flush.Entered.Task);
                queued = f.Journal.QueuedOrWriting;
                f.Ops.ValidateTaskStop(id, 1, current);
                Check(!f.Ops.LookupTask(id, current).StopRequested && f.Journal.QueuedOrWriting == queued,
                    "a slow ordinary flush does not block Stop preflight and validation alone never requests a stop");
                var pending = f.Ops.BeginStopTask(id, 1, current);
                f.Ops.ValidateTaskStop(id, 1, current);
                Check(f.Ops.RefreshTaskStopReceipt(Receipt(pending).Decision.Key, current).Kind == "pending",
                    "sender-side refresh returns the same pending Stop without awaiting its slow flush or another admission");
                Check(f.Ops.LookupTaskStopDecision(id, 1, current).Kind == "pending",
                    "the ordinary Read selector observes the original pending Stop without claiming a history confirmation");
                Check(f.Ops.LookupTask(id, current).StopRequested && Receipt(pending).Durability == "pending",
                    "the actual Begin latches independently, and pending original Stop revalidation precedes stale CAS rejection");
                flush.Release.Set();
                var confirmed = Receipt(await Done(f.Ops.StopTaskAsync(id, 1, current)));
                long stoppedThrough = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
                f.Ops.ValidateTaskStop(id, 1, current);
                RejectRead(() => f.Ops.ValidateTaskStop(id, 2, current), "TASK_STOPPED");
                Check(f.Ops.BeginStopTask(id, 1, current).Receipt!.Decision.Key.Equals(confirmed.Decision.Key) &&
                    f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == stoppedThrough,
                    "confirmed original Stop validates and returns its original decision without another physical record");
                await f.Grants.UpdateAsync("probe", GrantScope.Read, new string('f', 64), null);
                RejectRead(() => f.Ops.RefreshTaskStopReceipt(confirmed.Decision.Key, current), "UNAUTHORIZED");
                RejectRead(() => f.Ops.RefreshTaskStopReceipt(confirmed.Decision.Key, f.Subject), "UNAUTHORIZED");
                Check(f.Ops.LookupTask(id, f.Subject).IsStopped && f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == stoppedThrough,
                    "revoking Control after admission prevents a later receipt refresh without undoing or replaying the persisted Stop");
            }
        }

        private static async Task StopSelectorPreservesRestoredOriginalDecision()
        {
            Program.Stage = "same-Authority Stop selector reads pending and restored noncanonical original decisions without mutation";
            using (var f = new Fixture())
            {
                string id = Guid.NewGuid().ToString("N");
                var subject = f.Subject; var source = f.Context.Read(); var goal = Goal("Restored task");
                var actor = new TaskActor(subject.ProfileId, subject.ProfileInstanceId, subject.AuthorityEpoch, subject.Epoch);
                var createKey = new SubmissionKey("historical-creation", "create");
                var originalKey = new SubmissionKey("historical-control-namespace", "original-stop-request");
                using (var creation = f.Journal.TryReserveTaskCreation(id)!)
                    await Done(creation.AppendAsync(new TaskCreated(id,
                        new TaskDecision(createKey, actor, source, TaskCommandHash.Create(source, goal)), goal)));
                using (var stop = f.Journal.TryReserveTaskStop(id)!)
                    await Done(stop.AppendAsync(new TaskStopped(id, 1, 2,
                        new TaskDecision(originalKey, actor, source, TaskCommandHash.Stop(id, 1)))));
                await f.Reopen();
                long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
                var selected = f.Ops.LookupTaskStopDecision(id, 1, f.Subject);
                var receipt = Receipt(selected);
                Check(selected.Kind == "found" && receipt.Kind == "stop" && receipt.Decision.Key.Equals(originalKey) &&
                    !receipt.Decision.Key.Equals(TaskCommandHash.StopKey(id, 1)) &&
                    receipt.Decision.Source.InstanceId == source.InstanceId && receipt.Decision.Actor.ProfileInstanceId == actor.ProfileInstanceId,
                    "the logical Stop selector preserves the restored original key, actor, source and actual confirmed receipt");
                var pair = new Contracts.TaskStopSelector { TaskId = id, ExpectedControlVersion = 1 };
                var compact = TaskStopQueryService.Compact(pair, selected);
                var full = TaskStopQueryService.Execute(f.Ops,
                    new JObject { ["taskId"] = id, ["expectedControlVersion"] = 1 }, f.Subject, f.Context.Read().InstanceId, 1000);
                Check((string?)compact["lookup"]!["receipt"]!["submissionKey"]!["writeContextId"] == originalKey.WriteContextId &&
                    (string?)full["result"]!["lookup"]!["receipt"]!["decision"]!["submissionKey"]!["requestId"] == originalKey.RequestId &&
                    (string?)full["result"]!["lookup"]!["receipt"]!["decision"]!["commandHash"] == receipt.Decision.CommandHash,
                    "compact and full live wire mappers also retain the recovered noncanonical original key and hash");
                f.Ops.ValidateTaskStop(id, 1, f.Subject);
                Check(f.Ops.BeginStopTask(id, 1, f.Subject).Receipt!.Decision.Key.Equals(originalKey) &&
                    f.Ops.RefreshTaskStopReceipt(originalKey, f.Subject).Kind == "found",
                    "preflight, idempotent Begin and late sender refresh all retain the same restored noncanonical decision");
                Check(f.Ops.LookupTaskStopDecision(id, 2, f.Subject).Reason == "STOP_NOT_COVERED" &&
                    f.Ops.LookupTaskStopDecision("uncovered-task", 1, f.Subject).Reason == "STOP_NOT_COVERED" &&
                    f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through,
                    "unknown Stop pairs remain uncovered, and neither lookup nor original retries append a new record");
                await f.Grants.UpdateAsync("reader", GrantScope.Read, new string('b', 64), null);
                Check(f.Ops.LookupTaskStopDecision(id, 1, f.Grants.Read("reader")!).Receipt!.Decision.Actor.ProfileInstanceId == actor.ProfileInstanceId,
                    "a current Read principal may inspect history without replacing the original Task owner");
                await f.Grants.UpdateAsync("probe", GrantScope.Control, new string('c', 64), null);
                RejectRead(() => f.Ops.LookupTaskStopDecision(id, 1, f.Subject), "UNAUTHORIZED");
            }
        }

        private static async Task StopContractProjectionPreservesLiveAndPublishedFacts()
        {
            Program.Stage = "Stop compact/live/history contracts preserve real decisions at different confirmation waterlines";
            var history = new FrozenHistory();
            using (var flush = new ControlledFlush())
            using (var f = new Fixture(flush, history: history))
            {
                var creation = await Done(f.Ops.CreateTaskAsync(f.Key("projection-create"), Goal(), f.Subject));
                string id = Receipt(creation).TaskId;
                var pair = new Contracts.TaskStopSelector { TaskId = id, ExpectedControlVersion = 1 };
                JObject Query(bool historical = false) => new JObject { ["taskId"] = id, ["expectedControlVersion"] = 1,
                    ["source"] = historical ? "history" : "live" };
                JToken Live() => TaskStopQueryService.Execute(f.Ops, Query(), f.Subject, f.Context.Read().InstanceId, 1000);
                JToken Published(long now = 1000) => TaskStopQueryService.Execute(f.Ops, Query(true), f.Subject, f.Context.Read().InstanceId, now);
                RejectRead(() => Published(), "HISTORY_UNAVAILABLE");
                history.Value = HistoryProjection.FromMixedConfirmedPrefix(f.Journal.CaptureConfirmedPrefix()!,
                    EnvironmentId, "0.1.0-dev.0", "published-instance", new string('c', 64), 900);
                var uncovered = Published();
                Check((string?)uncovered["result"]!["kind"] == "history" &&
                    (string?)uncovered["result"]!["lookup"]!["reason"] == "HISTORY_NOT_COVERED" &&
                    (long?)uncovered["result"]!["ageMs"] == 100,
                    "an existing complete CP2 without Stop returns its true source/age and not-covered rather than fallback or absence");
                Check((string?)Live()["result"]!["lookup"]!["reason"] == "STOP_NOT_COVERED",
                    "live Stop selection before admission is uncovered without creating a decision");
                flush.Arm(1);
                var admitted = f.Ops.BeginStopTask(id, 1, f.Subject);
                await Program.MustComplete(flush.Entered.Task);
                var compact = TaskStopQueryService.Compact(pair, admitted);
                var pending = Live();
                Check((string?)compact["lookup"]!["kind"] == "pending" &&
                    (bool?)compact["lookup"]!["receipt"]!["stopRequested"] == true &&
                    compact["lookup"]!["receipt"]!["journal"]!.Type == JTokenType.Null &&
                    (long?)compact["lookup"]!["receipt"]!["controlVersion"] == 2 &&
                    (string?)pending["result"]!["lookup"]!["kind"] == "pending" &&
                    (long?)f.Ops.LookupTask(id, f.Subject).ControlVersion == 1,
                    "pending compact ACK and full live receipt report the admitted result version while confirmed Task facts remain at version one");
                var originalDecision = pending["result"]!["lookup"]!["receipt"]!["decision"]!.DeepClone();
                Check((string?)Published()["result"]!["lookup"]!["reason"] == "HISTORY_NOT_COVERED",
                    "pending live Stop does not leak into the earlier confirmed history projection");
                var frozenCompact = compact.DeepClone(); pair.TaskId = "caller-mutated";
                Check(JToken.DeepEquals(compact, frozenCompact), "caller selector mutation cannot change the already projected ACK");
                bool wrongSelector = false, wrongKind = false;
                try { TaskStopQueryService.Compact(pair, admitted); } catch (InvalidOperationException) { wrongSelector = true; }
                try { TaskStopQueryService.Compact(new Contracts.TaskStopSelector { TaskId = id, ExpectedControlVersion = 1 }, creation); }
                catch (InvalidOperationException) { wrongKind = true; }
                Check(wrongSelector && wrongKind, "shape-valid selector mismatch and non-Stop receipts fail semantic projection");
                pair.TaskId = id;
                flush.Release.Set(); await Done(f.Ops.StopTaskAsync(id, 1, f.Subject));
                var refreshed = f.Ops.RefreshTaskStopReceipt(Receipt(admitted).Decision.Key, f.Subject);
                var confirmed = TaskStopQueryService.Compact(pair, refreshed);
                Check((string?)confirmed["lookup"]!["kind"] == "found" &&
                    confirmed["lookup"]!["receipt"]!["journal"]!.Type == JTokenType.Object &&
                    (bool?)confirmed["lookup"]!["receipt"]!["persistenceAttempted"] == true &&
                    (string?)confirmed["lookup"]!["receipt"]!["journal"]!["storeId"] == Receipt(refreshed).Journal!.StoreId &&
                    (long?)confirmed["lookup"]!["receipt"]!["journal"]!["sequence"] == Receipt(refreshed).Journal!.Sequence,
                    "sender refresh projects actual confirmed journal evidence without re-admitting the decision");
                history.Value = HistoryProjection.FromMixedConfirmedPrefix(f.Journal.CaptureConfirmedPrefix()!,
                    EnvironmentId, "0.1.0-dev.0", "published-instance", new string('c', 64), 900);
                f.Ready("a-new-current-city");
                var full = Published(); var value = full["result"]!;
                Check((string?)value["kind"] == "history" && (string?)value["access"] == "activeAuthority" &&
                    (string?)value["integrity"] == "sha256Verified" && (string?)value["lookup"]!["kind"] == "found" &&
                    (long?)value["lookup"]!["receipt"]!["sequence"] == Receipt(refreshed).Journal!.Sequence &&
                    (long?)value["source"]!["throughSequence"] == f.Journal.CaptureConfirmedPrefix()!.ThroughSequence &&
                    (long?)value["source"]!["throughBytes"] == f.Journal.CaptureConfirmedPrefix()!.ThroughBytes &&
                    JToken.DeepEquals(value["lookup"]!["receipt"]!["decision"], originalDecision) &&
                    JToken.DeepEquals(Live()["result"]!["lookup"]!["receipt"]!["decision"], originalDecision),
                    "both full query sources preserve the original actor/source/hash after the current city and generation change");
                Check(Published(899)["result"]!["ageMs"]!.Type == JTokenType.Null,
                    "future publication wall time has unknown age rather than negative or fabricated freshness");
                var returned = full.DeepClone(); returned["result"]!["source"]!["storeId"] = "caller-changed";
                Check((string?)Published()["result"]!["source"]!["storeId"] != "caller-changed",
                    "full output values do not alias the immutable published source");
                await f.Grants.UpdateAsync("probe", GrantScope.Control, new string('b', 64), null);
                RejectRead(() => Live(), "UNAUTHORIZED"); RejectRead(() => Published(), "UNAUTHORIZED");
                Check((string?)TaskStopQueryService.Compact(pair,
                    f.Ops.RefreshTaskStopReceipt(Receipt(admitted).Decision.Key, f.Subject))["lookup"]!["kind"] == "found",
                    "Control-only may receive the original compact mutation receipt without acquiring ordinary Read");
            }
            using (var legacy = new Fixture(mixed: false))
            {
                var unavailable = TaskStopQueryService.Execute(legacy.Ops,
                    new JObject { ["taskId"] = "legacy-uncovered", ["expectedControlVersion"] = 1 }, legacy.Subject, "legacy-live", 1000);
                Check((string?)unavailable["result"]!["lookup"]!["reason"] == "TASKS_UNAVAILABLE" &&
                    unavailable["result"]!["lookup"]!["receipt"]!.Type == JTokenType.Null,
                    "the unchanged Legacy family yields explicit unavailable and no fabricated Stop receipt");
            }
        }

        private static async Task BoundedTaskDiscovery()
        {
            Program.Stage = "one authorized bounded Task list preserves summary, pending Stop and snapshot ownership";
            using (var flush = new ControlledFlush())
            using (var f = new Fixture(flush))
            {
                var initial = f.Journal.CaptureConfirmedPrefix()!;
                Check(f.Ops.LookupTasks(f.Subject).Count == 0 && f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == initial.ThroughSequence &&
                    f.Journal.CaptureConfirmedPrefix()!.ThroughBytes == initial.ThroughBytes,
                    "an empty qualified Mixed Task list is truthful and does not append any metadata");
                var ids = new List<string>();
                for (int index = 0; index < TaskJournalLimits.MaximumTasks - 1; index++)
                    ids.Add(Receipt(await Done(f.Ops.CreateTaskAsync(f.Key("discover-" + index), Goal("Task " + index), f.Subject))).TaskId);

                var lastKey = f.Key("discover-pending"); var lastGoal = Goal("Pending task"); flush.Arm(1);
                var admitted = f.Ops.BeginCreateTask(lastKey, lastGoal, f.Subject); string pendingId = Receipt(admitted).TaskId; ids.Add(pendingId);
                await Program.MustComplete(flush.Entered.Task);
                string stoppedId = ids[0]; f.Ops.BeginStopTask(stoppedId, 1, f.Subject);
                var waitingCreate = f.Ops.CreateTaskAsync(lastKey, lastGoal, f.Subject);
                var waitingStop = f.Ops.StopTaskAsync(stoppedId, 1, f.Subject);
                var before = f.Journal.CaptureConfirmedPrefix()!;
                var listed = f.Ops.LookupTasks(f.Subject);
                var pending = listed.Single(task => task.TaskId == pendingId);
                var stopping = listed.Single(task => task.TaskId == stoppedId);
                Check(listed.Count == TaskJournalLimits.MaximumTasks &&
                    listed.Select(task => task.TaskId).SequenceEqual(ids.OrderBy(id => id, StringComparer.Ordinal)) &&
                    pending.Kind == "pending" && pending.Title == null && pending.GoalRevision == null && pending.Durability == "pending" &&
                    pending.PendingOrdinary?.Kind == "create" && !pending.IsStopped && !pending.StopRequested &&
                    stopping.Kind == "found" && !stopping.IsStopped && stopping.StopRequested && stopping.PendingStop?.Kind == "stop",
                    "all eight tasks are discovered in Ordinal identity order while pending creation and accepted Stop remain distinct from confirmed facts");
                Check(listed.All(task => Newtonsoft.Json.JsonConvert.SerializeObject(task) ==
                    Newtonsoft.Json.JsonConvert.SerializeObject(f.Ops.LookupTask(task.TaskId, f.Subject))),
                    "list items and single-task reads expose the same complete bounded summary at the blocked journal waterline");
                bool immutable = false;
                try { ((IList<TaskLookupSnapshot>)listed)[0] = listed[0]; }
                catch (NotSupportedException) { immutable = true; }
                Check(immutable, "the returned list cannot replace a frozen summary through a mutable collection cast");
                RejectRead(() => f.Ops.BeginCreateTask(new SubmissionKey(lastKey.WriteContextId, "ninth-task"), Goal(), f.Subject), "BUSY");

                await f.Grants.UpdateAsync("reader", GrantScope.Read, new string('b', 64), null);
                var reader = f.Grants.Read("reader")!; var otherReader = f.Ops.LookupTasks(reader);
                Check(otherReader.Count == listed.Count && otherReader.All(task => task.Owner!.ProfileId == "probe" &&
                    task.Owner!.ProfileInstanceId == f.Subject.ProfileInstanceId) &&
                    otherReader.Select(task => task.TaskId).SequenceEqual(listed.Select(task => task.TaskId)),
                    "a different current Read principal can discover the shared environment without being substituted for historical task owners");
                RejectRead(() => f.Ops.BeginStopTask(stoppedId, 1, reader), "UNAUTHORIZED");
                await f.Grants.UpdateAsync("reader", GrantScope.Control, new string('c', 64), null);
                RejectRead(() => f.Ops.LookupTasks(reader), "UNAUTHORIZED");
                RejectRead(() => f.Ops.LookupTasks(f.Grants.Read("reader")!), "UNAUTHORIZED");
                var after = f.Journal.CaptureConfirmedPrefix()!;
                Check(after.ThroughSequence == before.ThroughSequence && after.ThroughBytes == before.ThroughBytes &&
                    !waitingCreate.IsCompleted && !waitingStop.IsCompleted,
                    "list, single and cross-reader queries neither append journal records nor complete or cancel the owned pending IO");
                flush.Release.Set(); await Done(waitingCreate); await Done(waitingStop);
                var current = f.Ops.LookupTasks(f.Subject);
                Check(current.Count == 8 && current.All(task => task.Kind == "found") &&
                    current.Single(task => task.TaskId == stoppedId).IsStopped &&
                    current.Single(task => task.TaskId == pendingId).Title == lastGoal.Title &&
                    pending.Kind == "pending" && pending.Title == null && !stopping.IsStopped && stopping.StopRequested &&
                    stopping.PendingStop?.Durability == "pending",
                    "fresh discovery follows confirmed progress while the earlier list keeps its original pending and safety-latch evidence");
            }
        }

        private static async Task IncompleteRecoveryCannotListTasks()
        {
            Program.Stage = "real damaged Mixed recovery cannot claim a complete empty Task discovery";
            using (var f = new Fixture())
            {
                string id = Receipt(await Done(f.Ops.CreateTaskAsync(f.Key("before-bad-tail"), Goal(), f.Subject))).TaskId;
                await Program.MustComplete(f.Ops.CloseAsync()); f.DamageJournalTail(); byte[] damaged = f.ReadJournalBytes();
                await f.Reopen(sealRecovery: false);
                Check(!f.Journal.Recovery.Complete && f.Journal.Recovery.JournalSchemaRevision == 3 &&
                    f.Journal.Recovery.Records.Count == 0 && !f.Journal.IsHealthy,
                    "the current Mixed reader rejects the entire damaged bank instead of pretending it recovered a partial Task chain");
                RejectRead(() => f.Ops.LookupTasks(f.Subject), "JOURNAL_UNAVAILABLE");
                Check(f.Ops.LookupTask(id, f.Subject).Kind == "unavailable",
                    "a failed discovery never becomes an empty success or an absent known identity");
                await Program.MustComplete(f.Ops.CloseAsync());
                Check(damaged.SequenceEqual(f.ReadJournalBytes()), "rejecting the damaged discovery never rewrites its source");
            }
        }

        private static async Task GoalPagesAndQueryKindBoundary()
        {
            Program.Stage = "Task goal pages preserve Unicode, explicit revision and the operation-query error boundary";
            using (var f = new Fixture())
            {
                string emoji = "\U0001F600";
                var goal = new TaskStatedGoal("Paged goal", string.Concat(Enumerable.Repeat(emoji, 600)),
                    Enumerable.Repeat(string.Concat(Enumerable.Repeat(emoji, 256)), 16).ToArray(), new[] { "Observe native results" });
                var key = f.Key("paged-create");
                var created = Receipt(await Done(f.Ops.CreateTaskAsync(key, goal, f.Subject)));
                string id = created.TaskId, store = created.Journal!.StoreId;
                long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
                Check(f.Journal.CaptureConfirmedPrefix(store, through) == null,
                    "an unchanged confirmed revision needs no retained record snapshot");
                var first = f.Ops.ReadTaskGoal(id, 1, TaskGoalSection.RequestText, 0, 512, f.Subject);
                var last = f.Ops.ReadTaskGoal(id, 1, TaskGoalSection.RequestText, first.NextOffset!.Value, 512, f.Subject);
                Check(first.Text!.Length == 1024 && first.NextOffset == 512 && last.Text!.Length == 176 && last.NextOffset == null &&
                    first.Text + last.Text == goal.RequestText, "text pages count Unicode scalars and never split a surrogate pair");
                var items = f.Ops.ReadTaskGoal(id, 1, TaskGoalSection.ConstraintsText, 0, 4, f.Subject);
                Check(items.Items.Count == 4 && items.NextOffset == 4 && items.Items.All(item => item.Length == 512) &&
                    items.Journal!.Sequence == 2 && items.Durability == "durable" && f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through,
                    "array pages bind their explicit revision/source and querying never activates a journal write");
                RejectRead(() => f.Ops.ReadTaskGoal(id, 1, TaskGoalSection.RequestText, 0, 513, f.Subject), "INVALID_ARGUMENT");
                RejectRead(() => f.Ops.ReadTaskGoal(id, 1, TaskGoalSection.ConstraintsText, 0, 5, f.Subject), "INVALID_ARGUMENT");
                var dispatcher = new SnapshotCapabilityDispatcher(f.Context, Program.ProductVersion, f.Ops);
                var arguments = new Newtonsoft.Json.Linq.JObject { ["selector"] = new Newtonsoft.Json.Linq.JObject {
                    ["kind"] = "submissionKey", ["submissionKey"] = new Newtonsoft.Json.Linq.JObject {
                        ["writeContextId"] = key.WriteContextId, ["requestId"] = key.RequestId } } };
                bool kindRejected = false;
                try { dispatcher.Execute("operations.get", "13", arguments, f.Subject); }
                catch (CapabilityFailure error) { kindRejected = error.Code == "COMMAND_KIND_MISMATCH"; }
                Check(kindRejected && dispatcher.Execute("system.context", "6", new Newtonsoft.Json.Linq.JObject(), f.Subject) != null,
                    "known Task keys use the existing typed capability-error route rather than a fabricated absent operation");
                await Done(f.Ops.ReviseTaskGoalAsync(f.Key("paged-revise"), id, 1, 1, Goal("Later title"), f.Subject));
                Check(f.Journal.CaptureConfirmedPrefix(store, through)!.ThroughSequence > through,
                    "a buffered read sees a newer confirmed revision under the same store identity");
                Check(f.Ops.ReadTaskGoal(id, 1, TaskGoalSection.RequestText, 512, 512, f.Subject).Text == last.Text &&
                    f.Ops.ReadTaskGoal(id, 2, TaskGoalSection.Title, 0, 512, f.Subject).Text == "Later title",
                    "reading an old goal revision cannot silently return the latest task wording");
                await f.Grants.UpdateAsync("probe", GrantScope.Control, new string('b', 64), null);
                RejectRead(() => f.Ops.ReadTaskGoal(id, 1, TaskGoalSection.Title, 0, 128, f.Subject), "UNAUTHORIZED");
            }
        }

        private static async Task CreateReviseStopAndRecovery()
        {
            Program.Stage = "Task authority real create revise Stop and restart";
            using (var f = new Fixture())
            {
                var createKey = f.Key("create"); var goal = Goal();
                var created = await Done(f.Ops.CreateTaskAsync(createKey, goal, f.Subject)); var c = Receipt(created);
                string id = c.TaskId; var state = f.Ops.LookupTask(id, f.Subject);
                Check(created.Kind == "found" && c.Kind == "create" && c.GoalRevision == 1 && c.ControlVersion == 1 &&
                    c.Durability == "durable" && c.Journal!.JournalSchemaRevision == 3 && state.Kind == "found" && state.CityId == "city-a" &&
                    state.Owner!.ProfileInstanceId == f.Subject.ProfileInstanceId && state.Title == goal.Title && !state.IsStopped,
                    "real create commits only the stated goal with stable owner and actual schema3 receipt");
                var revised = Receipt(await Done(f.Ops.ReviseTaskGoalAsync(f.Key("revise"), id, 1, 1, Goal("Revised task"), f.Subject)));
                Check(revised.Kind == "reviseGoal" && revised.GoalRevision == 2 && revised.ControlVersion == 1 &&
                    f.Ops.LookupTask(id, f.Subject).Title == "Revised task", "goal revision changes neither owner nor control generation");
                await Reject(() => f.Ops.ReviseTaskGoalAsync(f.Key("stale-revision"), id, 1, 1, goal, f.Subject), "TASK_VERSION_CONFLICT");
                f.Context.EnterMenu();
                var stopped = Receipt(await Done(f.Ops.StopTaskAsync(id, 1, f.Subject)));
                state = f.Ops.LookupTask(id, f.Subject);
                Check(stopped.Kind == "stop" && stopped.GoalRevision == null && stopped.ControlVersion == 2 &&
                    stopped.Decision.Key.Equals(TaskCommandHash.StopKey(id, 1)) && stopped.Decision.Source.State == "menu" &&
                    state.IsStopped && state.StopRequested && state.GoalRevision == 2 && state.ControlVersion == 2,
                    "Stop ignores the old goal and world while committing a precise control decision");
                await Reject(() => f.Ops.ReviseTaskGoalAsync(f.Key("after-stop"), id, 2, 2, goal, f.Subject), "TASK_STOPPED");
                long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
                var retry = Receipt(await Done(f.Ops.StopTaskAsync(id, 1, f.Subject)));
                Check(retry.Journal!.Sequence == stopped.Journal!.Sequence && f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through,
                    "the original canonical Stop key retries its known decision rather than adding another Stop");
                await f.Reopen(); state = f.Ops.LookupTask(id, f.Subject);
                Check(state.IsStopped && state.GoalRevision == 2 && state.ControlVersion == 2 && state.Title == "Revised task" &&
                    state.Durability == "durable" && f.Ops.LookupTaskDecision(createKey, f.Subject).Receipt!.Decision.Source.CityId == "city-a" &&
                    f.Fold().Tasks.Single().Decisions.Count == 3,
                    "actual new-owner recovery reconstructs the complete Task chain and original decision facts");
            }
        }

        private static async Task StopFromUnidentifiedLoadedScope()
        {
            Program.Stage = "unknown loaded identity preserves Stop without inventing long-lived Task ownership";
            using (var f = new Fixture())
            {
                string id = Receipt(await Done(f.Ops.CreateTaskAsync(f.Key("known-city-task"), Goal(), f.Subject))).TaskId;
                long generation = f.Context.EnterLoading();
                f.Context.ObserveReady(generation);
                var origin = f.Context.Read();
                string ticket = f.Ops.IssueTaskWriteContext(f.Subject, origin.InstanceId, origin.Generation);
                var scopedKey = new SubmissionKey(ticket, "unknown-city-create");
                var scoped = Receipt(await Done(f.Ops.CreateTaskAsync(scopedKey, Goal(), f.Subject)));
                await Done(f.Ops.ReviseTaskGoalAsync(f.Key("same-scope"), scoped.TaskId, 1, 1, Goal("Revised in scope"), f.Subject));
                await Reject(() => f.Ops.ReviseTaskGoalAsync(f.Key("unknown-city-revise"), id, 1, 1, Goal(), f.Subject), "STALE_CONTEXT");
                var stopped = Receipt(await Done(f.Ops.StopTaskAsync(id, 1, f.Subject)));
                Check(stopped.Durability == "durable" && stopped.Decision.Source.State == "ready" && stopped.Decision.Source.CityId == null,
                    "ready scope without stable city identity may stop an existing owned Task");
                Check(f.Context.ObserveCityIdentity(generation, "city-from-first-save"), "native identity can enrich the same loading scope");
                await Done(f.Ops.ReviseTaskGoalAsync(f.Key("enriched-same-scope"), scoped.TaskId, 2, 1, Goal("After the first save"), f.Subject));
                var nextKey = f.Key("revise-before-identity-conflict");
                long beforeConflict = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
                Check(!f.Context.ObserveCityIdentity(generation, "conflicting-city"), "trusted conflicting identity revokes the loaded scope");
                await Reject(() => f.Ops.ReviseTaskGoalAsync(nextKey, scoped.TaskId, 3, 1, Goal(), f.Subject), "STALE_CONTEXT");
                var unavailable = new SnapshotCapabilityDispatcher(f.Context, Program.ProductVersion, f.Ops)
                    .Execute("system.context", "6", new Newtonsoft.Json.Linq.JObject(), f.Subject);
                Check((string?)unavailable["gameState"] == "unavailable" && unavailable["world"]?.Type == Newtonsoft.Json.Linq.JTokenType.Null &&
                    f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == beforeConflict &&
                    f.Ops.LookupTaskCreation(scopedKey, f.Subject).Receipt!.TaskId == scoped.TaskId,
                    "ordinary reads hide obsolete World scope while the original durable Task decision stays readable");
                f.Ready("city-from-first-save");
                await Reject(() => f.Ops.ReviseTaskGoalAsync(f.Key("different-generation"), scoped.TaskId, 3, 1, Goal(), f.Subject), "STALE_CONTEXT");
                f.Context.ObserveReady(f.Context.EnterLoading());
                await Reject(() => f.Ops.ReviseTaskGoalAsync(f.Key("other-unidentified-load"), scoped.TaskId, 3, 1, Goal(), f.Subject), "STALE_CONTEXT");
                Check(f.Ops.LookupTaskCreation(scopedKey, f.Subject).Receipt!.TaskId == scoped.TaskId,
                    "old key reads the original decision after the current scope changes");
                await f.Reopen();
                var recovered = f.Ops.LookupTaskStopDecision(id, 1, f.Subject);
                Check(recovered.Receipt!.Decision.Source.State == "ready" && recovered.Receipt.Decision.Source.CityId == null &&
                    f.Ops.LookupTask(id, f.Subject).IsStopped && f.Fold().Tasks.Single(task => task.TaskId == id).Decisions.Count == 2,
                    "actual Mixed journal fold and recovery retain unknown-identity Stop audit facts");
                var recoveredScoped = f.Ops.LookupTask(scoped.TaskId, f.Subject);
                Check(recoveredScoped.GoalRevision == 3 && recoveredScoped.Origin!.CityId == null &&
                    recoveredScoped.Origin.Generation == origin.Generation && recoveredScoped.Origin.InstanceId == origin.InstanceId,
                    "replay preserves original load scope after multiple revisions and later identity enrichment");
                await Reject(() => f.Ops.ReviseTaskGoalAsync(f.Key("new-instance"), scoped.TaskId, 3, 1, Goal(), f.Subject), "STALE_CONTEXT");
            }
        }

        private static async Task OneKeyRegistryAndOriginalSource()
        {
            Program.Stage = "Task and operation share one request registry and retry source";
            using (var f = new Fixture())
            {
                var key = f.Key("task-key"); var goal = Goal(); var source = f.Context.Read();
                var created = Receipt(await Done(f.Ops.CreateTaskAsync(key, goal, f.Subject))); string id = created.TaskId;
                await Reject(() => f.Ops.SubmitAsync(key, Target, f.Subject), "IDEMPOTENCY_CONFLICT");
                await Reject(() => f.Ops.ReviseTaskGoalAsync(key, id, 1, 1, goal, f.Subject), "IDEMPOTENCY_CONFLICT");
                RejectRead(() => f.Ops.Lookup(key, f.Subject), "COMMAND_KIND_MISMATCH");
                var operationKey = f.Key("load-key"); string operation = await f.Complete(operationKey);
                await Reject(() => f.Ops.CreateTaskAsync(operationKey, goal, f.Subject), "IDEMPOTENCY_CONFLICT");
                long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
                f.Ready("city-b");
                var retry = Receipt(await Done(f.Ops.CreateTaskAsync(key, goal, f.Subject)));
                Check(retry.TaskId == id && retry.Decision.Source.InstanceId == source.InstanceId && retry.Decision.Source.Generation == source.Generation &&
                    retry.Decision.Source.CityId == "city-a" && f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through,
                    "a known create retry hashes its original source instead of today's different city");
                await Reject(() => f.Ops.CreateTaskAsync(key, Goal("Changed intent"), f.Subject), "IDEMPOTENCY_CONFLICT");
                Check(f.Ops.Lookup(operation, f.Subject).Load!.LoadReturnValue == false,
                    "Task request collisions preserve the existing complete false operation result");
                await f.Reopen();
                var recovered = Receipt(await Done(f.Ops.CreateTaskAsync(key, goal, f.Subject)));
                Check(recovered.TaskId == id && recovered.Decision.Source.InstanceId == source.InstanceId &&
                    recovered.Decision.Source.CityId == "city-a", "retry after restart still uses the persisted original decision, not a replacement context");
            }
        }

        private static async Task BeginCreationAndOwnedClose()
        {
            Program.Stage = "Begin Task creation returns pending while the Authority owns the actual blocked Flush";
            using (var flush = new ControlledFlush())
            using (var f = new Fixture(flush))
            {
                var key = f.Key("begin-create"); var goal = Goal(); flush.Arm(1);
                var admitted = f.Ops.BeginCreateTask(key, goal, f.Subject);
                await Program.MustComplete(flush.Entered.Task);
                var original = Receipt(admitted);
                var waiting = f.Ops.CreateTaskAsync(key, goal, f.Subject);
                var retry = f.Ops.BeginCreateTask(key, goal, f.Subject);
                Task close = f.Ops.CloseAsync();
                Check(admitted.Kind == "pending" && original.Durability == "pending" && original.Journal == null &&
                    original.Decision.Key.Equals(key) && original.PersistenceAttempted &&
                    retry.Kind == "pending" && Receipt(retry).TaskId == original.TaskId && !waiting.IsCompleted && !close.IsCompleted,
                    "Begin and an Async retry share one accepted identity and Work without waiting for IO or releasing the Authority's Close obligation");
                flush.Release.Set(); var confirmed = Receipt(await Done(waiting)); await Program.MustComplete(close);
                Check(confirmed.TaskId == original.TaskId && confirmed.Durability == "durable" && confirmed.Journal?.Sequence == 2 &&
                    f.Fold().Tasks.Single().Decisions.Count == 1 && f.Journal.Completion.IsCompleted && admitted.Kind == "pending",
                    "Close joins the one real creation; retry adds no record and the earlier pending snapshot never turns into a fabricated durable receipt");
            }
        }

        private static async Task ControlOnlyMutationReceipts()
        {
            Program.Stage = "Task mutation receipts require current Control without granting general Read access";
            using (var f = new Fixture())
            {
                await f.Grants.UpdateAsync("probe", GrantScope.Control, new string('b', 64), null);
                var subject = f.Subject; var goal = Goal(); var key = f.Key("control-only-create");
                var created = f.Ops.BeginCreateTask(key, goal, subject);
                var confirmed = Receipt(await Done(f.Ops.CreateTaskAsync(key, goal, subject))); string id = confirmed.TaskId;
                Check(Receipt(created).TaskId == id && confirmed.Durability == "durable" &&
                    f.Ops.BeginCreateTask(key, goal, subject).Kind == "found",
                    "a Control-only caller receives its own Begin and awaited creation receipts without an implicit Read scope");
                RejectRead(() => f.Ops.LookupTask(id, subject), "UNAUTHORIZED");
                RejectRead(() => f.Ops.LookupTaskDecision(key, subject), "UNAUTHORIZED");
                RejectRead(() => f.Ops.ReadTaskGoal(id, 1, TaskGoalSection.Title, 0, 128, subject), "UNAUTHORIZED");

                var revisionKey = f.Key("control-only-revise"); var revisionGoal = Goal("Control-only revision");
                var revision = f.Ops.BeginReviseTaskGoal(revisionKey, id, 1, 1, revisionGoal, subject);
                var revised = Receipt(await Done(f.Ops.ReviseTaskGoalAsync(revisionKey, id, 1, 1, revisionGoal, subject)));
                var stop = f.Ops.BeginStopTask(id, 1, subject);
                var stopped = Receipt(await Done(f.Ops.StopTaskAsync(id, 1, subject)));
                Check(f.Ops.RefreshTaskStopReceipt(stopped.Decision.Key, subject).Kind == "found",
                    "a Control-only sender can refresh its own confirmed Stop receipt without being granted general Read");
                Check(Receipt(revision).Kind == "reviseGoal" && revised.GoalRevision == 2 && revised.Durability == "durable" &&
                    Receipt(stop).Kind == "stop" && stopped.ControlVersion == 2 && stopped.Durability == "durable" &&
                    f.Fold().Tasks.Single().Decisions.Count == 3,
                    "Control-only Begin revise and Stop retain exact receipts and their Async retries reuse the same three physical decisions");

                var unusedKey = f.Key("read-only-rejected");
                await f.Grants.UpdateAsync("probe", GrantScope.Read, new string('c', 64), null); var reader = f.Subject;
                long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
                RejectRead(() => f.Ops.BeginCreateTask(unusedKey, goal, reader), "UNAUTHORIZED");
                RejectRead(() => f.Ops.BeginReviseTaskGoal(revisionKey, id, 1, 1, revisionGoal, reader), "UNAUTHORIZED");
                RejectRead(() => f.Ops.BeginStopTask(id, 1, reader), "UNAUTHORIZED");
                RejectRead(() => f.Ops.RefreshTaskStopReceipt(stopped.Decision.Key, reader), "UNAUTHORIZED");
                await Reject(() => f.Ops.CreateTaskAsync(key, goal, reader), "UNAUTHORIZED");
                Check(f.Ops.LookupTask(id, reader).IsStopped && f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through,
                    "Read-only callers cannot mutate or retrieve a mutation receipt through either admission path, but can read the existing facts");
            }
        }

        private static async Task GrantEpochAndProfileIncarnation()
        {
            Program.Stage = "current grant controls admission without transferring historical Task ownership";
            using (var flush = new ControlledFlush())
            using (var f = new Fixture(flush))
            {
                var old = f.Subject; var key = f.Key("accepted-before-revoke"); flush.Arm(1);
                Task<TaskDecisionLookupSnapshot> work = f.Ops.CreateTaskAsync(key, Goal(), old);
                await Program.MustComplete(flush.Entered.Task);
                string id = Receipt(f.Ops.LookupTaskDecision(key, old)).TaskId;
                await f.Grants.UpdateAsync("probe", GrantScope.Read, new string('b', 64), null);
                flush.Release.Set(); await Reject(() => work, "UNAUTHORIZED");
                Check(f.Subject.ProfileInstanceId == old.ProfileInstanceId && f.Subject.Epoch != old.Epoch &&
                    f.Ops.LookupTask(id, f.Subject).Durability == "durable" && f.Ops.LookupTaskDecision(key, f.Subject).Kind == "found" &&
                    f.Fold().Tasks.Single().Decisions.Count == 1,
                    "revocation refuses the old awaiting Control receipt without rolling back or duplicating the decision visible to a current Read grant");
                await Reject(() => f.Ops.StopTaskAsync(id, 1, old), "UNAUTHORIZED");
                await Reject(() => f.Ops.StopTaskAsync(id, 1, f.Subject), "UNAUTHORIZED");
                await f.Grants.UpdateAsync("probe", GrantScope.Read | GrantScope.Control, new string('c', 64), null);
                var renewed = f.Subject;
                var stopped = await Done(f.Ops.StopTaskAsync(id, 1, renewed));
                Check(stopped.Kind == "found" && f.Ops.LookupTask(id, renewed).IsStopped,
                    "same stable profile incarnation may stop its Task using a new current control grant");
                string orphan = Receipt(await Done(f.Ops.CreateTaskAsync(f.Key("prior-incarnation"), Goal("Owned before removal"), renewed))).TaskId;
                await f.Grants.RemoveAsync("probe");
                await f.Grants.UpdateAsync("probe", GrantScope.Read | GrantScope.Control, new string('d', 64), null);
                Check(f.Subject.ProfileInstanceId != renewed.ProfileInstanceId, "same-name recreation has a genuinely different owner incarnation");
                await Reject(() => f.Ops.StopTaskAsync(orphan, 1, f.Subject), "TASK_OWNER_MISMATCH");
                Check(!f.Fold().Tasks.Single(task => task.TaskId == orphan).IsStopped,
                    "removing and recreating a profile never inherits or fabricates control over its old Task");
            }
        }

        private static async Task ExhaustedOrdinaryAdmissionStillStops()
        {
            Program.Stage = "eight contexts with eight consumed requests cannot block protected Task Stop";
            using (var f = new Fixture())
            {
                string[] contexts = Enumerable.Range(0, 8).Select(_ => f.Ops.IssueWriteContext(f.Subject)).ToArray();
                var created = Receipt(await Done(f.Ops.CreateTaskAsync(new SubmissionKey(contexts[0], "quota-0"), Goal(), f.Subject)));
                string id = created.TaskId; long revision = 1;
                for (int request = 1; request < 64; request++)
                    await Done(f.Ops.ReviseTaskGoalAsync(new SubmissionKey(contexts[request / 8], "quota-" + request), id,
                        revision++, 1, Goal("Revision " + request), f.Subject));
                RejectRead(() => f.Ops.IssueWriteContext(f.Subject), "BUSY");
                await Reject(() => f.Ops.ReviseTaskGoalAsync(new SubmissionKey(contexts[0], "ninth"), id, revision, 1, Goal(), f.Subject), "BUSY");
                f.Ready("city-b");
                var stopped = Receipt(await Done(f.Ops.StopTaskAsync(id, 1, f.Subject)));
                Check(stopped.Kind == "stop" && stopped.Decision.Source.CityId == "city-b" && f.Ops.LookupTask(id, f.Subject).IsStopped &&
                    f.Ops.LookupTask(id, f.Subject).GoalRevision == 64 && f.Fold().AllRecordsValid,
                    "Stop has its own stable identity and credit despite all ordinary request quotas and an obsolete Task world");
            }
        }

        private static async Task PendingRevisionAndStopShareFlush()
        {
            Program.Stage = "pending revision and Stop are truthful and share the original group Flush";
            using (var flush = new ControlledFlush())
            using (var f = new Fixture(flush))
            {
                string id = Receipt(await Done(f.Ops.CreateTaskAsync(f.Key("task"), Goal(), f.Subject))).TaskId;
                int before = flush.ActualFlushes; flush.Arm(1);
                Task<OperationLookupSnapshot> blocker = f.Ops.SubmitAsync(f.Key("batch-blocker"), Target, f.Subject);
                await Program.MustComplete(flush.Entered.Task);
                var revisionKey = f.Key("pending-revision");
                var revisionGoal = Goal("Accepted revision");
                var admittedRevision = f.Ops.BeginReviseTaskGoal(revisionKey, id, 1, 1, revisionGoal, f.Subject);
                var admittedStop = f.Ops.BeginStopTask(id, 1, f.Subject);
                Task<TaskDecisionLookupSnapshot> revise = f.Ops.ReviseTaskGoalAsync(revisionKey, id, 1, 1, revisionGoal, f.Subject);
                Task<TaskDecisionLookupSnapshot> stop = f.Ops.StopTaskAsync(id, 1, f.Subject);
                var pending = f.Ops.LookupTask(id, f.Subject);
                Check(admittedRevision.Kind == "pending" && Receipt(admittedRevision).GoalRevision == 2 &&
                    admittedStop.Kind == "pending" && Receipt(admittedStop).ControlVersion == 2 &&
                    !revise.IsCompleted && !stop.IsCompleted && pending.GoalRevision == 1 && !pending.IsStopped && pending.StopRequested &&
                    pending.PendingOrdinary?.Kind == "reviseGoal" && pending.PendingStop?.Kind == "stop" &&
                    f.Ops.LookupTaskDecision(revisionKey, f.Subject).Kind == "pending",
                    "Begin returns both accepted decisions without waiting for blocked IO; Stop latches while Async retries still own the original Work");
                await Reject(() => f.Ops.ReviseTaskGoalAsync(f.Key("blocked-later"), id, 1, 1, Goal(), f.Subject), "TASK_STOPPED");
                flush.Release.Set(); await Done(blocker); var revised = Receipt(await Done(revise)); var stopped = Receipt(await Done(stop));
                var finished = f.Ops.LookupTask(id, f.Subject);
                Check(flush.ActualFlushes == before + 2 && revised.Journal!.Sequence + 1 == stopped.Journal!.Sequence &&
                    revised.Journal.StoreId == stopped.Journal.StoreId && finished.GoalRevision == 2 && finished.ControlVersion == 2 &&
                    finished.IsStopped && finished.PendingOrdinary == null && finished.PendingStop == null &&
                    f.Fold().Tasks.Single().Decisions.Count == 3 &&
                    f.Ops.BeginReviseTaskGoal(revisionKey, id, 1, 1, revisionGoal, f.Subject).Kind == "found" &&
                    f.Ops.BeginStopTask(id, 1, f.Subject).Kind == "found",
                    "already accepted revision then Stop commit in one real mixed batch without canceling or reordering their decisions");
            }
        }

        private static async Task UnknownFlushAndCloseJoin()
        {
            Program.Stage = "unknown Task IO preserves latch without inventing a durable Stop";
            using (var flush = new ControlledFlush())
            using (var f = new Fixture(flush))
            {
                string id = Receipt(await Done(f.Ops.CreateTaskAsync(f.Key("task"), Goal(), f.Subject))).TaskId;
                flush.Arm(1, failAfterFlush: true); flush.Release.Set();
                var unknown = await Done(f.Ops.StopTaskAsync(id, 1, f.Subject)); var state = f.Ops.LookupTask(id, f.Subject);
                var listed = f.Ops.LookupTasks(f.Subject).Single();
                Check(unknown.Kind == "unavailable" && Receipt(unknown).Durability == "unavailable" && state.StopRequested && !state.IsStopped &&
                    !f.Journal.IsHealthy && listed.TaskId == id && listed.Durability == "unavailable" &&
                    listed.StopRequested && !listed.IsStopped && listed.PendingStop?.Durability == "unavailable",
                    "lost real Flush acknowledgement keeps the local safety latch and persistence gap visible in single and list summaries");
                var compactUnknown = TaskStopQueryService.Compact(new Contracts.TaskStopSelector { TaskId = id, ExpectedControlVersion = 1 }, unknown);
                Check((string?)compactUnknown["lookup"]!["kind"] == "unavailable" &&
                    (bool?)compactUnknown["lookup"]!["receipt"]!["stopRequested"] == true &&
                    compactUnknown["lookup"]!["receipt"]!["journal"]!.Type == JTokenType.Null &&
                    (bool?)compactUnknown["lookup"]!["receipt"]!["persistenceAttempted"] == true,
                    "unknown Flush maps its actual attempted Stop without fabricating a confirmed journal position");
                var liveUnknown = TaskStopQueryService.Execute(f.Ops,
                    new JObject { ["taskId"] = id, ["expectedControlVersion"] = 1 }, f.Subject, f.Context.Read().InstanceId, 1000);
                Check((string?)liveUnknown["result"]!["lookup"]!["kind"] == "unavailable" &&
                    (bool?)liveUnknown["result"]!["lookup"]!["receipt"]!["persistenceAttempted"] == true &&
                    liveUnknown["result"]!["lookup"]!["receipt"]!["journal"]!.Type == JTokenType.Null,
                    "full live lookup also preserves the real lost-ACK gap without promoting it to a durable decision");
                int calls = flush.ActualFlushes;
                Check(f.Ops.BeginStopTask(id, 1, f.Subject).Kind == "unavailable",
                    "Begin retry retains the accepted unknown Stop instead of inventing a fresh pending or durable decision");
                await Done(f.Ops.StopTaskAsync(id, 1, f.Subject));
                Check(flush.ActualFlushes == calls, "retry of an unknown Stop never creates another physical journal write");
                await f.Reopen();
                Check(f.Ops.LookupTask(id, f.Subject).IsStopped && f.Ops.LookupTask(id, f.Subject).Durability == "durable",
                    "new-owner actual recovery confirms the Stop bytes that were present without restarting any Task execution");
            }
            Program.Stage = "unknown ordinary revision cannot masquerade as an absent goal page";
            using (var flush = new ControlledFlush())
            using (var f = new Fixture(flush))
            {
                string id = Receipt(await Done(f.Ops.CreateTaskAsync(f.Key("task"), Goal(), f.Subject))).TaskId;
                var next = Goal("Revision present after unknown Flush"); flush.Arm(1, failAfterFlush: true); flush.Release.Set();
                var unknown = await Done(f.Ops.ReviseTaskGoalAsync(f.Key("unknown-revision"), id, 1, 1, next, f.Subject));
                var page = f.Ops.ReadTaskGoal(id, 2, TaskGoalSection.Title, 0, 128, f.Subject);
                Check(unknown.Kind == "unavailable" && Receipt(unknown).Durability == "unavailable" &&
                    !f.Ops.LookupTask(id, f.Subject).StopRequested && page.Kind == "unavailable" && page.Journal == null && page.Text == null,
                    "lost ordinary ACK preserves an unknown revision page without inventing absence, content, position or a Stop latch");
                await f.Reopen(); page = f.Ops.ReadTaskGoal(id, 2, TaskGoalSection.Title, 0, 128, f.Subject);
                Check(page.Kind == "found" && page.Text == next.Title && page.Durability == "durable" && page.Journal != null &&
                    f.Ops.LookupTask(id, f.Subject).GoalRevision == 2 && !f.Ops.LookupTask(id, f.Subject).StopRequested,
                    "a new owner confirms the actual second revision and does not recover an unrecorded Stop");
            }
            Program.Stage = "Task authority Close joins both metadata Flush and the genuine owned Native Task";
            using (var flush = new ControlledFlush())
            using (var f = new Fixture(flush))
            {
                string id = Receipt(await Done(f.Ops.CreateTaskAsync(f.Key("task"), Goal(), f.Subject))).TaskId;
                string op = (await Done(f.Ops.SubmitAsync(f.Key("native"), Target, f.Subject))).OperationId!;
                await f.Ops.PersistCommitIntentAsync(op);
                var native = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                try
                {
                    Check(f.Ops.TryCommitAtSafePoint(op, new NativeLoadGate(f.Context.Read().InstanceId,
                        _ => NativeLoadInvocation.Started(native.Task, Target))), "fixture owns one actual synthetic Native Task");
                    flush.Arm(1); var admitted = f.Ops.BeginStopTask(id, 1, f.Subject);
                    var stop = f.Ops.StopTaskAsync(id, 1, f.Subject); await Program.MustComplete(flush.Entered.Task);
                    Task close = f.Ops.CloseAsync();
                    Check(admitted.Kind == "pending" && !stop.IsCompleted && !close.IsCompleted && !native.Task.IsCompleted,
                        "closing does not cancel the pending Flush or declare the still-running Native Task physically complete");
                    flush.Release.Set(); await Done(stop);
                    Check(!close.IsCompleted && !native.Task.IsCompleted, "finishing metadata alone cannot complete Close while Native work remains owned");
                    native.TrySetResult(false); await Program.MustComplete(close);
                    var facts = f.Fold().Operations.Single();
                    Check(f.Journal.Completion.IsCompleted && facts.Native!.LoadReturnValue == false && facts.Final!.Load.LoadReturnValue == false,
                        "Close returns only after Native completion and its real final journal evidence are also settled");
                }
                finally { flush.Release.Set(); native.TrySetResult(false); }
            }
        }

        private static async Task RecoveryFlushDoesNotPublishDurableTask()
        {
            Program.Stage = "readable recovered Task facts do not imply a confirmed recovery Flush";
            using (var f = new Fixture())
            {
                var key = f.Key("recovery-task"); var goal = Goal("Original readable goal");
                string id = Receipt(await Done(f.Ops.CreateTaskAsync(key, goal, f.Subject))).TaskId;
                using (var recovery = new ControlledFlush())
                {
                    recovery.Arm(1, failAfterFlush: true); recovery.Release.Set();
                    await f.Reopen(recoveryDurability: recovery);
                    var summary = f.Ops.LookupTask(id, f.Subject); var decision = f.Ops.LookupTaskDecision(key, f.Subject);
                    var listed = f.Ops.LookupTasks(f.Subject).Single();
                    Check(recovery.ActualFlushes == 1 && f.Journal.Recovery.Complete && !f.Journal.Recovery.DurableConfirmed && !f.Journal.IsHealthy,
                        "reopening reads the complete original source but loses confirmation after one actual recovery Flush");
                    Check(summary.Title == goal.Title && summary.GoalRevision == 1 && !summary.IsStopped &&
                        summary.Durability == "unavailable" && summary.Journal == null && decision.Kind == "unavailable" &&
                        decision.Receipt != null && decision.Receipt.Durability == "unavailable" && decision.Receipt.Journal == null &&
                        listed.TaskId == id && listed.Title == goal.Title && listed.Durability == "unavailable" && listed.Journal == null,
                        "single, decision and complete-list reads retain the readable goal without inventing a durable current position or Stop");
                    await Reject(() => f.Ops.ReviseTaskGoalAsync(new SubmissionKey("not-issued", "no-new-write"), id, 1, 1,
                        Goal("Must not append"), f.Subject), "JOURNAL_UNAVAILABLE");
                    Check(recovery.ActualFlushes == 1 && f.Journal.QueuedOrWriting == 0,
                        "reading restored Task facts and rejecting new mutation never add a recovery write or retry");
                }
            }
        }

        private static async Task RetentionAndRecoveryObligations()
        {
            Program.Stage = "Task retirement respects live contexts, unstopped Tasks and unknown operation fences";
            using (var f = new Fixture())
            {
                var key = f.Key("stopped-context-pin"); string id = Receipt(await Done(f.Ops.CreateTaskAsync(key, Goal(), f.Subject))).TaskId;
                var stopped = await Done(f.Ops.StopTaskAsync(id, 1, f.Subject));
                Check(await f.Ops.TryRetireAsync() == OperationRetentionOutcome.NoEligible && f.Ops.LookupTask(id, f.Subject).Kind == "found",
                    "a stopped Task still keeps its full decision chain while its ordinary request context remains admissible");
                f.Now = 60001; Check(await f.Ops.TryRetireAsync() == OperationRetentionOutcome.Installed,
                    "an expired stopped Task can retire its whole chain through the original single writer");
                var retiredPosition = Receipt(stopped).Journal!;
                var replacement = f.Journal.CaptureConfirmedPrefix(retiredPosition.StoreId, retiredPosition.Sequence);
                Check(replacement != null && ((StoreOpened)replacement.Records[0].Entry).StoreId != retiredPosition.StoreId &&
                    replacement.ThroughSequence < retiredPosition.Sequence,
                    "a replacement confirmed store remains observable even with a lower sequence");
                Check(f.Ops.LookupTask(id, f.Subject).Reason == "RETENTION_NOT_COVERED" &&
                    f.Ops.LookupTaskDecision(key, f.Subject).Reason == "RETENTION_NOT_COVERED",
                    "retired Task ID and decision key report uncovered history rather than false absence");
                var late = TaskStopQueryService.Compact(new Contracts.TaskStopSelector { TaskId = id, ExpectedControlVersion = 1 },
                    f.Ops.RefreshTaskStopReceipt(Receipt(stopped).Decision.Key, f.Subject));
                Check((string?)late["lookup"]!["kind"] == "unavailable" &&
                    (string?)late["lookup"]!["reason"] == "RETENTION_NOT_COVERED" &&
                    late["lookup"]!["receipt"]!.Type == JTokenType.Null,
                    "sender refresh after real retirement drops stale confirmed data and reports uncovered original history");
            }
            using (var f = new Fixture())
            {
                string live = Receipt(await Done(f.Ops.CreateTaskAsync(f.Key("live", 1), Goal(), f.Subject))).TaskId;
                await f.SeedUnfinishedOperation("fenced"); f.Host.State = NativeHostState.Alive;
                await f.Reopen(sealRecovery: false);
                Check(!f.Ops.IsRecoveryReady && f.Journal.RecoveryReservedTerminalCount == 1 && f.Ops.HasNativeFence,
                    "startup actually holds the original missing-final obligation and recovered Native fence");
                await Done(f.Ops.StopTaskAsync(live, 1, f.Subject));
                await Program.MustComplete(f.Ops.SealRecoveryAsync());
                f.Now = 2;
                Check(await f.Ops.TryRetireAsync() == OperationRetentionOutcome.Installed && f.Ops.HasNativeFence &&
                    f.Ops.Lookup("fenced", f.Subject).State == "unknown" && f.Ops.Lookup("fenced", f.Subject).MayHaveApplied &&
                    f.Ops.Lookup("fenced", f.Subject).Load!.LoadReturnValue == null,
                    "boot Stop bypasses ordinary recovery gating while retirement preserves the unrelated complete unknown operation obligation");
            }
        }

        private static async Task LateRotationContinuationCannotUndoStop()
        {
            Program.Stage = "late retirement continuation cannot replace a newer acknowledged Stop";
            using (var f = new Fixture(delayRotation: true))
            {
                string live = Receipt(await Done(f.Ops.CreateTaskAsync(f.Key("live", 1), Goal(), f.Subject))).TaskId;
                string dead = Receipt(await Done(f.Ops.CreateTaskAsync(f.Key("dead", 1), Goal(), f.Subject))).TaskId;
                await Done(f.Ops.StopTaskAsync(dead, 1, f.Subject)); f.Now = 2;
                f.Rotation!.DelayNext = true; var retirement = f.Ops.TryRetireAsync();
                JournalRotationResult physical = await Done(f.Rotation.PhysicallyInstalled.Task);
                var stopped = Receipt(await Done(f.Ops.StopTaskAsync(live, 1, f.Subject)));
                string store = ((StoreOpened)physical.Prefix.Records[0].Entry).StoreId;
                Check(!retirement.IsCompleted && stopped.Journal!.StoreId == store && stopped.Journal.Sequence == physical.Prefix.ThroughSequence + 1 &&
                    f.Ops.LookupTask(live, f.Subject).IsStopped,
                    "real rotation is installed and a later actual Stop is acknowledged before the Authority receives the old rotation result");
                f.Rotation.Release.TrySetResult(true); Check(await Done(retirement) == OperationRetentionOutcome.Installed,
                    "the delayed original maintenance result still completes as the single installed retirement");
                var current = f.Ops.LookupTask(live, f.Subject);
                var decision = Receipt(f.Ops.LookupTaskDecision(TaskCommandHash.StopKey(live, 1), f.Subject));
                Check(current.IsStopped && current.ControlVersion == 2 && current.Journal!.StoreId == store &&
                    current.Journal.Sequence == stopped.Journal!.Sequence && decision.Journal!.Sequence == stopped.Journal.Sequence &&
                    f.Ops.LookupTask(dead, f.Subject).Reason == "RETENTION_NOT_COVERED",
                    "late installation merges the current prefix monotonically and cannot roll back Task state or its actual Stop receipt");
            }
        }

        private sealed class ControlledFlush : IJournalDurability, IDisposable
        {
            private int calls, actual, pauseAt; private bool fail;
            internal int ActualFlushes => Volatile.Read(ref actual);
            internal readonly ManualResetEventSlim Release = new ManualResetEventSlim(false);
            internal readonly TaskCompletionSource<bool> Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal void Arm(int relativeCall, bool failAfterFlush = false) { fail = failAfterFlush; Volatile.Write(ref pauseAt, Volatile.Read(ref calls) + relativeCall); }
            public void Flush(FileStream file)
            {
                bool selected = Interlocked.Increment(ref calls) == Volatile.Read(ref pauseAt);
                if (selected) { Entered.TrySetResult(true); if (!Release.Wait(5000)) throw new TimeoutException("Task authority fixture Flush deadline."); }
                file.Flush(true); Interlocked.Increment(ref actual);
                if (selected && fail) throw new IOException("Synthetic Task authority acknowledgement loss after actual Flush.");
            }
            public void Dispose() { Release.Set(); Release.Dispose(); }
        }
        private sealed class HostProof : INativeHostIdentitySource
        {
            public NativeHostIdentity Current { get; } = new NativeHostIdentity(101, 123456);
            internal NativeHostState State = NativeHostState.Ended;
            public NativeHostState Observe(NativeHostIdentity identity)
            { if (!Current.Equals(identity)) throw new InvalidOperationException("Task fixture observed a different Native host."); return State; }
        }
        private sealed class ObservingDurability : IJournalDurability
        {
            private readonly IJournalDurability inner;
            internal ObservingDurability(IPrivateStorageBoundary boundary, IJournalDurability? inner)
            { this.inner = inner ?? new FileJournalDurability(boundary); }
            internal FileStream? Current { get; private set; }
            public void Flush(FileStream file) { Current = file; inner.Flush(file); }
        }
        private sealed class DelayedRotationJournal : IOperationJournal, ITaskJournal
        {
            private readonly OperationJournal inner;
            internal DelayedRotationJournal(OperationJournal inner) { this.inner = inner; }
            internal bool DelayNext;
            internal readonly TaskCompletionSource<JournalRotationResult> PhysicallyInstalled = new TaskCompletionSource<JournalRotationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> Release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public JournalRecovery Recovery => inner.Recovery;
            public bool IsHealthy => inner.IsHealthy;
            public Task Completion => inner.Completion;
            public bool SupportsTaskMetadata => inner.SupportsTaskMetadata;
            public ConfirmedJournalPrefix? CaptureConfirmedPrefix(string? knownStoreId = null, long knownSequence = 0) =>
                inner.CaptureConfirmedPrefix(knownStoreId, knownSequence);
            public JournalRotationPosition? CaptureRotationPosition() => inner.CaptureRotationPosition();
            public IJournalRotation? TryStartRotation(JournalRotationPlan plan)
            {
                var rotation = inner.TryStartRotation(plan);
                if (rotation == null || !DelayNext) return rotation;
                DelayNext = false; return new HeldRotation(this, rotation);
            }
            public IDisposable ObserveConfirmed(Action notification) => inner.ObserveConfirmed(notification);
            public IOperationJournalReservation? TryReserveOperation() => inner.TryReserveOperation();
            public IRecoveryTerminalReservation? TryReserveRecoveryTerminals(long through, int count) => inner.TryReserveRecoveryTerminals(through, count);
            public IOperationJournalReservation? TryReserveOverwriteVerification() => inner.TryReserveOverwriteVerification();
            public ITaskJournalReservation? TryReserveTaskCreation(string id) => inner.TryReserveTaskCreation(id);
            public ITaskJournalReservation? TryReserveTaskRevision(string id) => inner.TryReserveTaskRevision(id);
            public ITaskJournalReservation? TryReserveTaskStop(string id) => inner.TryReserveTaskStop(id);
            public Task StopAsync() => inner.StopAsync();
            private sealed class HeldRotation : IJournalRotation
            {
                private readonly IJournalRotation inner;
                internal HeldRotation(DelayedRotationJournal owner, IJournalRotation inner) { this.inner = inner; Completion = Hold(owner, inner); }
                private static async Task<JournalRotationResult> Hold(DelayedRotationJournal owner, IJournalRotation inner)
                { var result = await inner.Completion.ConfigureAwait(false); owner.PhysicallyInstalled.TrySetResult(result); await owner.Release.Task.ConfigureAwait(false); return result; }
                public Task<JournalRotationResult> Completion { get; }
                public void RequestStop() => inner.RequestStop();
            }
        }
        private sealed class FrozenHistory : IHistoryProjectionSource
        {
            internal HistoryProjection? Value;
            public HistoryProjection? Current => Value;
        }
        private sealed class Fixture : IDisposable
        {
            private readonly string root = Path.Combine(Path.GetFullPath("artifacts"), "task-authority-" + Guid.NewGuid().ToString("N"));
            private readonly IPrivateStorageBoundary boundary;
            private readonly EnvironmentLease lease;
            private readonly ControlledFlush? flush;
            private readonly bool mixed;
            private readonly IHistoryProjectionSource? history;
            private ObservingDurability observing;
            private int keyCounter;
            internal long Now;
            internal readonly HostProof Host = new HostProof();
            internal OperationJournal Journal { get; private set; }
            internal OperationAuthority Ops { get; private set; }
            internal WorldContextTracker Context { get; private set; }
            internal GrantAuthority Grants { get; }
            internal GrantSnapshot Subject => Grants.Read("probe")!;
            internal DelayedRotationJournal? Rotation { get; }
            internal Fixture(ControlledFlush? flush = null, bool delayRotation = false, bool mixed = true, IHistoryProjectionSource? history = null)
            {
                this.flush = flush; this.mixed = mixed; this.history = history; Directory.CreateDirectory(root); boundary = new PrivateConnectionStorage(Path.Combine(root, "connection"));
                lease = new EnvironmentLeaseProvider(boundary).TryAcquireAuthority()!;
                var authorization = new AtomicAuthorizationStore(boundary, lease, EnvironmentId); authorization.InitializeEmpty();
                var activated = authorization.Load().Activate(); authorization.Save(1, activated); Grants = new GrantAuthority(activated, authorization);
                Grants.UpdateAsync("probe", GrantScope.Read | GrantScope.Control, new string('a', 64), null).GetAwaiter().GetResult();
                observing = new ObservingDurability(boundary, flush);
                Journal = mixed ? OperationJournal.OpenForAuthority(boundary, lease, EnvironmentId, true, observing)
                    : new OperationJournal(boundary, lease, EnvironmentId, true, observing, enableBankedStorage: true);
                Context = new WorldContextTracker(Guid.NewGuid().ToString("N")); Ready("city-a");
                if (delayRotation) Rotation = new DelayedRotationJournal(Journal);
                Ops = new OperationAuthority((IOperationJournal?)Rotation ?? Journal, Grants, Context, Host, () => Now, history);
            }
            internal void Ready(string city) { long generation = Context.EnterLoading(); if (!Context.ObserveReady(generation, city)) throw new InvalidOperationException("Task fixture ready transition failed."); }
            internal SubmissionKey Key(string request, int lifetime = 60000) => new SubmissionKey(Ops.IssueWriteContext(Subject, lifetime), request + "-" + ++keyCounter);
            internal JournalFactsFoldResult Fold()
            {
                var prefix = Journal.CaptureConfirmedPrefix()!;
                return mixed ? JournalFactsFold.FoldMixed(prefix.Records, prefix.CompactedSeedFrames) : JournalFactsFold.Fold(prefix.Records);
            }
            internal HistoryProjection PublishAndRead(HistoryProjection projection)
            {
                var store = new AtomicHistoryStore(boundary, lease, EnvironmentId);
                store.Publish(projection);
                return store.Load() ?? throw new InvalidOperationException("Fixture expected the published history.");
            }
            internal byte[] ReadJournalBytes()
            {
                if (Journal.QueuedOrWriting != 0) throw new InvalidOperationException("Task authority snapshot requires physically quiescent IO.");
                var owned = observing.Current;
                if (owned != null && owned.CanRead && owned.CanSeek)
                {
                    long position = owned.Position;
                    try
                    {
                        if (owned.Length > JournalLayout.Mixed.FileBytes) throw new InvalidDataException("Task authority snapshot exceeds its fixed container.");
                        var bytes = new byte[checked((int)owned.Length)]; owned.Position = 0;
                        JournalBankFormat.ReadExactly(owned, bytes, 0, bytes.Length); return bytes;
                    }
                    finally { owned.Position = position; }
                }
                if (!Journal.Completion.IsCompleted) throw new InvalidOperationException("Task authority snapshot has no observed stream before owner close.");
                return File.ReadAllBytes(Path.Combine(boundary.DirectoryPath, "operations.journal"));
            }
            internal void DamageJournalTail()
            {
                if (!mixed) throw new InvalidOperationException("This fault targets the actual Mixed bank tail.");
                using (var file = new FileStream(Path.Combine(boundary.DirectoryPath, "operations.journal"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                {
                    var current = JournalBankReader.ReadMixed(file, EnvironmentId).Current;
                    file.Position = JournalLayout.Mixed.BankStart(current.Index) + JournalBankFormat.BodyOffset + current.ThroughBytes;
                    file.WriteByte(0x53); file.Flush(true);
                }
            }
            internal async Task<string> Complete(SubmissionKey key)
            {
                string id = (await Done(Ops.SubmitAsync(key, Target, Subject))).OperationId!; await Ops.PersistCommitIntentAsync(id);
                if (!Ops.TryCommitAtSafePoint(id, new NativeLoadGate(Context.Read().InstanceId,
                    _ => NativeLoadInvocation.Started(Task.FromResult(false), Target)))) throw new InvalidOperationException("Task fixture operation did not commit.");
                await Program.MustComplete(Ops.DrainAsync(id)); return id;
            }
            internal async Task SeedUnfinishedOperation(string id)
            {
                var source = Context.Read(); var subject = Subject;
                var intent = new OperationIntent(id, source.InstanceId, new SubmissionKey("original-context", id), OperationCommandHash.Compute(source, Target),
                    subject.ProfileId, subject.AuthorityEpoch, subject.Epoch, source, Target, subject.ProfileInstanceId);
                using (var reservation = Journal.TryReserveOperation()!)
                {
                    await Done(reservation.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                    await Done(reservation.AppendAsync(new CommitIntended(id, Target, Host.Current), JournalSlot.Normal));
                }
            }
            internal async Task Reopen(bool sealRecovery = true, IJournalDurability? recoveryDurability = null, bool recoverLocalSaves = false)
            {
                if (Rotation != null) throw new InvalidOperationException("Task fixture does not reopen a held rotation wrapper.");
                await Program.MustComplete(Ops.CloseAsync());
                observing = new ObservingDurability(boundary, recoveryDurability);
                Journal = mixed ? OperationJournal.OpenForAuthority(boundary, lease, EnvironmentId, false, observing)
                    : new OperationJournal(boundary, lease, EnvironmentId, false, observing, enableBankedStorage: true);
                Context = new WorldContextTracker(Guid.NewGuid().ToString("N")); Ready("city-a");
                Ops = new OperationAuthority(Journal, Grants, Context, Host, () => Now, history, recoverLocalSaves);
                if (sealRecovery) await Program.MustComplete(Ops.SealRecoveryAsync());
            }
            public void Dispose()
            {
                flush?.Release.Set(); Rotation?.Release.TrySetResult(true);
                Ops.CloseAsync().GetAwaiter().GetResult(); Grants.StopAsync().GetAwaiter().GetResult(); lease.Dispose();
                if (Path.GetDirectoryName(Path.GetFullPath(root)) != Path.GetFullPath("artifacts") ||
                    !Path.GetFileName(root).StartsWith("task-authority-", StringComparison.Ordinal)) throw new IOException("Task authority fixture containment invalid.");
                foreach (string directory in new[] { root, boundary.DirectoryPath })
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Task authority fixture refuses directory links.");
                foreach (string path in Directory.GetFiles(boundary.DirectoryPath))
                { if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Task authority fixture refuses file links."); File.Delete(path); }
                Directory.Delete(boundary.DirectoryPath); Directory.Delete(root);
            }
        }
    }
}
