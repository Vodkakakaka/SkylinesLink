using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SkylinesLink.Application.Context;

namespace SkylinesLink.Application.Operations
{
    public delegate Task<bool> SaveOverwriteRecoveryExecutor(string operationId, LocalSaveTarget target,
        SaveOverwriteRecovery evidence, WorldContextSnapshot scope, Func<bool> isCurrent);

    public sealed partial class OperationAuthority
    {
        private volatile PendingSaveRecovery? pendingSaveRecovery;
        private Task? explicitSaveRecovery;
        private bool ExplicitSaveRecoveryActive => explicitSaveRecovery != null;

        public string BeginOverwriteRecovery(string operationId, string writeContextId, GrantSnapshot subject)
        {
            lock (sync)
            {
                Require(grants.Allows(subject, GrantScope.Control), "UNAUTHORIZED");
                Require(recoverLocalSaves && complete && recoveryReady && !stopping && journal.IsHealthy, "SAVE_RECOVERY_UNAVAILABLE");
                var entry = Find(operationId);
                Require(entry.Intent.ProfileId == subject.ProfileId && entry.Intent.ProfileInstanceId == subject.ProfileInstanceId, "UNAUTHORIZED");
                Require(entry.Intent.Target is LocalSaveTarget { Previous: not null } && entry.Finished &&
                    entry.Accepted && entry.Durability == "durable" && entry.MutationFinal is SaveOperationFinished, "SAVE_RECOVERY_UNAVAILABLE");
                var receipt = (SaveOperationFinished)entry.MutationFinal!;
                if (receipt.ReasonCode is SaveOperationFinished.OriginalVerifiedReason or "SAVE_OVERWRITE_ORIGINAL_RESTORED") return "verified";
                Require(contexts.TryGetValue(writeContextId, out var write), "CONTEXT_UNKNOWN");
                Require(write!.Deadline > clock(), "CONTEXT_EXPIRED");
                Require(SameSubject(write.Subject, subject), "STALE_CONTEXT");
                if (write.OverwriteRecoveries?.TryGetValue(operationId, out var known) == true) return known.Status;

                Require(entry.OverwriteRecovery != null && receipt.Artifact == null && receipt.NeedsOverwriteRecovery, "SAVE_RECOVERY_UNAVAILABLE");
                Require(!retentionGate && !ExplicitSaveRecoveryActive && active == 0 && !entries.Values.Any(Fenced), "BUSY");
                Require(write.Source.SameScope(context.Read()), "STALE_CONTEXT");
                Require(write.Requests < OperationLimits.MaximumRequestsPerContext, "BUSY");
                var target = (LocalSaveTarget)entry.Intent.Target;
                var prefix = journal.CaptureConfirmedPrefix();
                Require(prefix != null, "JOURNAL_UNAVAILABLE");
                Require(LatestLocalSaveCommits(prefix!.Records).TryGetValue(target.Name, out var latest) && latest == operationId,
                    "SAVE_RECOVERY_SUPERSEDED");

                var credit = journal.TryReserveOverwriteVerification();
                Require(credit != null, "BUSY");
                var fact = new SaveOverwriteOriginalVerified(operationId);
                try { credit!.ValidateEntry(fact); }
                catch { credit!.Dispose(); throw; }
                var pending = new PendingSaveRecovery(operationId, target, entry.OverwriteRecovery!, write.Source, subject);
                write.Requests++;
                var attempt = new ExplicitRecoveryAttempt();
                (write.OverwriteRecoveries ??= new Dictionary<string, ExplicitRecoveryAttempt>(StringComparer.Ordinal)).Add(operationId, attempt);
                pendingSaveRecovery = pending;
                explicitSaveRecovery = CompleteExplicitSaveRecoveryAsync(entry, fact, credit!, pending.Completion.Task, attempt);
                return "pending";
            }
        }

        private async Task CompleteExplicitSaveRecoveryAsync(Entry entry, SaveOverwriteOriginalVerified fact,
            IOperationJournalReservation reservation, Task<bool> result, ExplicitRecoveryAttempt attempt)
        {
            bool verified = false;
            try { verified = await PersistOverwriteVerificationAsync(entry, fact, reservation, result).ConfigureAwait(false); }
            catch (JournalPersistenceException) { lock (sync) PersistenceFailed(entry); }
            finally
            {
                lock (sync)
                {
                    reservation.Dispose();
                    attempt.Status = verified ? "verified" : "unconfirmed";
                    explicitSaveRecovery = null;
                }
            }
        }

        private sealed class ExplicitRecoveryAttempt { internal string Status = "pending"; }

        private static Dictionary<string, string> LatestLocalSaveCommits(IReadOnlyList<JournalRecord> records)
        {
            var latest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in records)
                if (record.Entry is CommitIntended { Target: LocalSaveTarget save } commit) latest[save.Name] = commit.OperationId;
            return latest;
        }

        private async Task VerifySealedOverwritesAsync()
        {
            foreach (var entry in sealedOverwriteRecoveries)
            {
                using var reservation = journal.TryReserveOverwriteVerification();
                if (reservation == null) break;
                var fact = new SaveOverwriteOriginalVerified(entry.Intent.OperationId);
                reservation.ValidateEntry(fact);
                await PersistOverwriteVerificationAsync(entry, fact, reservation, TryRecoverInterruptedSaveAsync(entry)).ConfigureAwait(false);
            }
            sealedOverwriteRecoveries = Array.Empty<Entry>();
        }

        private async Task<bool> PersistOverwriteVerificationAsync(Entry entry, SaveOverwriteOriginalVerified fact,
            IOperationJournalReservation reservation, Task<bool> result)
        {
            if (!await result.ConfigureAwait(false)) return false;
            Task<long> persist;
            lock (sync)
            {
                if (stopping) return false;
                persist = reservation.AppendAsync(fact, JournalSlot.Terminal);
            }
            await persist.ConfigureAwait(false);
            lock (sync) SetMutationFinal(entry, ((SaveOperationFinished)entry.MutationFinal!).WithVerifiedOriginal());
            return true;
        }

        private Task<bool> TryRecoverInterruptedSaveAsync(Entry entry)
        {
            if (!entry.RestoreOverwriteOnStartup || entry.Intent.Target is not LocalSaveTarget { Previous: not null } target ||
                entry.OverwriteRecovery == null)
                return Task.FromResult(false);
            if (entry.Finished && nativeHost.Observe(entry.NativeHost!) != NativeHostState.Ended) return Task.FromResult(false);
            lock (sync)
            {
                // Restore already observed the exact previous process. A live or
                // unconfirmed host is never a source of native recovery work.
                if (stopping || !journal.IsHealthy || entries.Values.Any(Fenced)) return Task.FromResult(false);
                var pending = new PendingSaveRecovery(entry.Intent.OperationId, target, entry.OverwriteRecovery);
                pendingSaveRecovery = pending;
                return pending.Completion.Task;
            }
        }

        private void AdvanceSaveRecovery(SaveOverwriteRecoveryExecutor executor)
        {
            var pending = pendingSaveRecovery;
            if (pending == null) return;
            WorldContextSnapshot scope;
            lock (sync)
            {
                if (stopping || !ReferenceEquals(pending, pendingSaveRecovery)) return;
                scope = context.Read();
                if (pending.Scope != null && (!pending.Scope.SameScope(scope) || !grants.Allows(pending.Subject!, GrantScope.Control)))
                {
                    pendingSaveRecovery = null;
                    pending.Completion.TrySetResult(false);
                    return;
                }
                if (scope.State != "menu" && scope.State != "ready") return;
                pendingSaveRecovery = null;
            }
            _ = CompleteAsync();

            async Task CompleteAsync()
            {
                bool verified = false;
                try { verified = await executor(pending.OperationId, pending.Target, pending.Evidence, scope, IsCurrent).ConfigureAwait(false); }
                catch (Exception) { /* Seal the original result as unknown and retain the recovery obligation. */ }
                pending.Completion.TrySetResult(verified);
            }

            bool IsCurrent()
            {
                lock (sync) return !stopping && journal.IsHealthy && scope.SameScope(context.Read()) &&
                    (pending.Subject == null || grants.Allows(pending.Subject, GrantScope.Control));
            }
        }

        private sealed class PendingSaveRecovery
        {
            internal PendingSaveRecovery(string operationId, LocalSaveTarget target, SaveOverwriteRecovery evidence,
                WorldContextSnapshot? scope = null, GrantSnapshot? subject = null)
            { OperationId = operationId; Target = target; Evidence = evidence; Scope = scope; Subject = subject; }

            internal readonly string OperationId;
            internal readonly LocalSaveTarget Target;
            internal readonly SaveOverwriteRecovery Evidence;
            internal readonly WorldContextSnapshot? Scope;
            internal readonly GrantSnapshot? Subject;
            internal readonly TaskCompletionSource<bool> Completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
