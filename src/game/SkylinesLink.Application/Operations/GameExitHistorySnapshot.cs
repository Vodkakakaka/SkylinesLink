using System;
using System.Globalization;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class GameExitHistorySnapshot
    {
        internal GameExitHistorySnapshot(GameExitRecord value)
        {
            TerminalSequence = value.TerminalSequence;
            Key = new SubmissionKey(value.SubmissionKey.WriteContextId, value.SubmissionKey.RequestId);
            Source = HistoryRecordSnapshot.ReadContext(value.SourceContext);
            Target = new GameExitTarget(value.Target.SaveOperationId);
            Receipt = new GameExitFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(value.Receipt.SubmissionKnowledge),
                value.Receipt.ReasonCode);
            if (value.NativeHost is { } host)
            {
                if (!long.TryParse(host.CreationTime, NumberStyles.None, CultureInfo.InvariantCulture, out long creation) ||
                    creation <= 0 || creation.ToString(CultureInfo.InvariantCulture) != host.CreationTime)
                    throw new ArgumentException("Game exit history process identity is invalid.");
                NativeHost = new NativeHostIdentity(checked((int)host.ProcessId), creation);
            }
            if (Source.State is not ("ready" or "menu") || (Source.State == "menu" && Target.SaveOperationId != null) ||
                (Receipt.MayHaveApplied && NativeHost == null))
                throw new ArgumentException("Game exit history facts are invalid.");
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private GameExitTarget Target { get; }
        private GameExitFinished Receipt { get; }
        private NativeHostIdentity? NativeHost { get; }

        internal GameExitRecord ToContract() => Create(TerminalSequence, Key, Source, Target, Receipt, NativeHost);

        internal static GameExitRecord FromOperationFacts(JournalOperationFacts operation) =>
            Create(operation.FinalSequence!.Value, operation.Intent.Key, operation.Intent.Source,
                (GameExitTarget)operation.Intent.Target, (GameExitFinished)operation.MutationFinal!, operation.Commit?.NativeHost);

        private static GameExitRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot source,
            GameExitTarget target, GameExitFinished receipt, NativeHostIdentity? host) => new GameExitRecord
        {
            TerminalSequence = sequence,
            OperationId = receipt.OperationId,
            SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(source),
            Target = new GameExitRecordTarget { SaveOperationId = target.SaveOperationId },
            Receipt = new GameExitRecordReceipt { SubmissionKnowledge = HistoryRecordSnapshot.Lower(receipt.Submission), ReasonCode = receipt.ReasonCode },
            NativeHost = host == null ? null : new GameExitRecordNativeHost
            {
                ProcessId = host.ProcessId, CreationTime = host.CreationTime.ToString(CultureInfo.InvariantCulture)
            }
        };
    }
}
