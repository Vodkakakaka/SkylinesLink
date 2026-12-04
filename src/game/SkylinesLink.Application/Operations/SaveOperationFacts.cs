using System;
using SkylinesLink.Application.Simulation;

namespace SkylinesLink.Application.Operations
{
    public sealed class TaskSaveBinding
    {
        public TaskSaveBinding(string taskId, long goalRevision, long controlVersion)
        {
            TaskJournalLimits.ValidateTaskId(taskId);
            AuthorizationState.ValidateCounter(goalRevision);
            AuthorizationState.ValidateCounter(controlVersion);
            TaskId = taskId;
            GoalRevision = goalRevision;
            ControlVersion = controlVersion;
        }

        public string TaskId { get; }
        public long GoalRevision { get; }
        public long ControlVersion { get; }

        internal bool Matches(TaskSaveBinding? other) => other != null && other.TaskId == TaskId &&
            other.GoalRevision == GoalRevision && other.ControlVersion == ControlVersion;
    }

    public sealed class TaskSaveSource
    {
        public TaskSaveSource(string operationId, LocalSaveVersion version)
        {
            LoadTarget.CheckIdentity(operationId);
            OperationId = operationId;
            Version = version ?? throw new ArgumentNullException(nameof(version));
        }

        public string OperationId { get; }
        public LocalSaveVersion Version { get; }
    }

    public sealed class LocalSaveTarget : OperationTarget
    {
        public LocalSaveTarget(string name, long maximumBytes, bool capturePreview = false, LocalSaveVersion? previous = null)
        {
            ValidateDestination(name, maximumBytes);
            Name = name;
            MaximumBytes = maximumBytes;
            CapturePreview = capturePreview;
            Previous = previous;
        }
        public string Name { get; }
        public long MaximumBytes { get; }
        public bool CapturePreview { get; }
        public LocalSaveVersion? Previous { get; }

        internal static void ValidateDestination(string name, long maximumBytes)
        {
            LoadTarget.CheckIdentity(name);
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A save name is required.", nameof(name));
            if (maximumBytes < 1 || maximumBytes > AuthorizationState.MaximumCounter) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        }
    }

    public sealed class LocalSaveVersion
    {
        public LocalSaveVersion(string metadataAssetId, long bytes, string sha256)
        {
            SaveArtifactProof.ValidateAssetId(metadataAssetId);
            if (bytes < 1 || bytes > AuthorizationState.MaximumCounter) throw new ArgumentOutOfRangeException(nameof(bytes));
            AuthorizationState.ValidateHex(sha256);
            MetadataAssetId = metadataAssetId;
            Bytes = bytes;
            Sha256 = sha256;
        }

        public string MetadataAssetId { get; }
        public long Bytes { get; }
        public string Sha256 { get; }

        internal bool Matches(LocalSaveVersion? other) =>
            other != null && MetadataAssetId == other.MetadataAssetId && Bytes == other.Bytes && Sha256 == other.Sha256;

        internal bool Matches(SaveArtifactProof? proof) =>
            proof != null && MetadataAssetId == proof.MetadataAssetId && Bytes == proof.Bytes && Sha256 == proof.Sha256;
    }

    public sealed class SaveOverwriteRecovery
    {
        public SaveOverwriteRecovery(string dataAssetId, string outerCid, long dataOffset, long dataBytes)
        {
            SaveArtifactProof.ValidateAssetId(dataAssetId);
            SaveArtifactProof.ValidateAssetId(outerCid);
            if (dataOffset < 1 || dataOffset > AuthorizationState.MaximumCounter) throw new ArgumentOutOfRangeException(nameof(dataOffset));
            if (dataBytes < 1 || dataBytes > AuthorizationState.MaximumCounter) throw new ArgumentOutOfRangeException(nameof(dataBytes));
            DataAssetId = dataAssetId;
            OuterCid = outerCid;
            DataOffset = dataOffset;
            DataBytes = dataBytes;
        }

        public string DataAssetId { get; }
        public string OuterCid { get; }
        public long DataOffset { get; }
        public long DataBytes { get; }

        internal bool Matches(LocalSaveVersion? previous) => previous != null && previous.MetadataAssetId != DataAssetId &&
            DataOffset < previous.Bytes && DataBytes <= previous.Bytes - DataOffset;
    }

    public sealed class SaveOverwriteOriginalVerified : JournalEntry
    {
        public SaveOverwriteOriginalVerified(string operationId) { OperationId = operationId; }
        public string OperationId { get; }
    }

    public sealed class SaveArtifactProof
    {
        public SaveArtifactProof(string metadataAssetId, string dataAssetId, long bytes, string sha256)
        {
            ValidateAssetId(metadataAssetId);
            ValidateAssetId(dataAssetId);
            if (metadataAssetId == dataAssetId) throw new ArgumentException("Save asset identities must be distinct.");
            if (bytes < 1 || bytes > AuthorizationState.MaximumCounter) throw new ArgumentOutOfRangeException(nameof(bytes));
            AuthorizationState.ValidateHex(sha256);
            MetadataAssetId = metadataAssetId;
            DataAssetId = dataAssetId;
            Bytes = bytes;
            Sha256 = sha256;
        }
        public string MetadataAssetId { get; }
        public string DataAssetId { get; }
        public long Bytes { get; }
        public string Sha256 { get; }

        internal static void ValidateAssetId(string value)
        {
            if (!Guid.TryParseExact(value, "N", out var id) || id == Guid.Empty || id.ToString("N") != value)
                throw new ArgumentException("Invalid native save asset identity.");
        }
    }

    public abstract class NativeMutationFinished : JournalEntry
    {
        internal NativeMutationFinished(string operationId, SubmissionKnowledge submission, string reasonCode)
        {
            if (!Enum.IsDefined(typeof(SubmissionKnowledge), submission)) throw new ArgumentOutOfRangeException(nameof(submission));
            OperationId = operationId;
            Submission = submission;
            ReasonCode = reasonCode;
        }
        public string OperationId { get; }
        public SubmissionKnowledge Submission { get; }
        public string ReasonCode { get; }
        public bool MayHaveApplied => Submission != SubmissionKnowledge.NotSubmitted;
        public abstract string State { get; }
        internal abstract bool Matches(OperationTarget target);
    }

    public sealed class SaveOperationFinished : NativeMutationFinished
    {
        internal const string OriginalVerifiedReason = "SAVE_OVERWRITE_ORIGINAL_VERIFIED";
        public SaveOperationFinished(string operationId, SubmissionKnowledge submission, string reasonCode,
            bool? nativeReturnValue = null, bool? completionEventSuccess = null, SaveArtifactProof? artifact = null)
            : base(operationId, submission, reasonCode)
        {
            if (submission != SubmissionKnowledge.Submitted && (nativeReturnValue.HasValue || completionEventSuccess.HasValue || artifact != null) ||
                artifact != null && (nativeReturnValue != true || completionEventSuccess != true))
                throw new ArgumentException("Inconsistent save completion facts.");
            NativeReturnValue = nativeReturnValue;
            CompletionEventSuccess = completionEventSuccess;
            Artifact = artifact;
        }
        public bool? NativeReturnValue { get; }
        public bool? CompletionEventSuccess { get; }
        public SaveArtifactProof? Artifact { get; }
        internal bool NeedsOverwriteRecovery => Submission == SubmissionKnowledge.Unknown && ReasonCode != OriginalVerifiedReason ||
            ReasonCode is "SAVE_OVERWRITE_RECOVERY_RETAINED" or "SAVE_OVERWRITE_RECOVERY_CLEANUP_INCOMPLETE";
        internal SaveOperationFinished WithVerifiedOriginal() =>
            new SaveOperationFinished(OperationId, Submission, OriginalVerifiedReason, NativeReturnValue, CompletionEventSuccess, Artifact);
        public override string State => Artifact != null ? "succeeded" : CompletionEventSuccess == false || !MayHaveApplied ? "failed" : "unknown";
        internal override bool Matches(OperationTarget target) =>
            target is LocalSaveTarget save && (Artifact == null || Artifact.Bytes <= save.MaximumBytes);
    }
}
