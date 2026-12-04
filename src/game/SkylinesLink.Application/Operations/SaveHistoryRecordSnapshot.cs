using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class SaveHistoryRecordSnapshot
    {
        internal SaveHistoryRecordSnapshot(SaveHistoryRecord value)
        {
            TerminalSequence = value.TerminalSequence;
            Key = new SubmissionKey(value.SubmissionKey.WriteContextId, value.SubmissionKey.RequestId);
            SourceContext = HistoryRecordSnapshot.ReadContext(value.SourceContext);
            LocalSaveTarget.ValidateDestination(value.Target.Name, value.Target.MaximumBytes);
            Name = value.Target.Name;
            MaximumBytes = value.Target.MaximumBytes;
            var receipt = value.Receipt;
            var artifact = receipt.Artifact;
            Receipt = new SaveOperationFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(receipt.SubmissionKnowledge),
                receipt.ReasonCode, receipt.NativeReturnValue, receipt.CompletionEventSuccess,
                artifact == null ? null : new SaveArtifactProof(artifact.MetadataAssetId, artifact.DataAssetId, artifact.Bytes, artifact.Sha256));
            if (SourceContext.State != "ready" || Receipt.Artifact?.Bytes > MaximumBytes)
                throw new ArgumentException("Save history scope or proof budget invalid.", nameof(value));
        }

        public long TerminalSequence { get; }
        public string OperationId => Receipt.OperationId;
        public SubmissionKey Key { get; }
        public WorldContextSnapshot SourceContext { get; }
        public string Name { get; }
        public long MaximumBytes { get; }
        public SaveOperationFinished Receipt { get; }

        internal SaveHistoryRecord ToContract() => Create(TerminalSequence, Key, SourceContext,
            new SaveHistoryRecordTarget { Name = Name, MaximumBytes = MaximumBytes }, Receipt);
        internal static SaveHistoryRecord FromOperationFacts(JournalOperationFacts operation) =>
            Create(operation.FinalSequence!.Value, operation.Intent.Key, operation.Intent.Source,
                WriteTarget((LocalSaveTarget)operation.Intent.Target), operation.SaveFinal!);

        private static SaveHistoryRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot source,
            SaveHistoryRecordTarget target, SaveOperationFinished receipt) => new SaveHistoryRecord
        {
            TerminalSequence = sequence,
            SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
            OperationId = receipt.OperationId,
            SourceContext = HistoryRecordSnapshot.WriteContext(source),
            Target = target,
            Receipt = WriteReceipt(receipt)
        };

        internal static SaveHistoryRecordTarget WriteTarget(LocalSaveTarget target) =>
            new SaveHistoryRecordTarget { Name = target.Name, MaximumBytes = target.MaximumBytes };

        internal static SaveHistoryRecordReceipt WriteReceipt(SaveOperationFinished receipt)
        {
            var artifact = receipt.Artifact;
            return new SaveHistoryRecordReceipt
            {
                SubmissionKnowledge = HistoryRecordSnapshot.Lower(receipt.Submission), ReasonCode = receipt.ReasonCode,
                NativeReturnValue = receipt.NativeReturnValue, CompletionEventSuccess = receipt.CompletionEventSuccess,
                Artifact = artifact == null ? null : new SaveHistoryRecordReceiptArtifact
                {
                    MetadataAssetId = artifact.MetadataAssetId, DataAssetId = artifact.DataAssetId,
                    Bytes = artifact.Bytes, Sha256 = artifact.Sha256
                }
            };
        }
    }
}
