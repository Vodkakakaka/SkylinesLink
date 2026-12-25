using System;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    // The persisted identity cannot invoke a provider. Only a fresh, typed submission carries a request.
    public class ModActionTarget : OperationTarget
    {
        public ModActionTarget(string action, string subject, string parametersSha256)
        {
            if (string.IsNullOrEmpty(action) || action.Length > 64 || string.IsNullOrEmpty(subject) ||
                subject.Length > 160 || parametersSha256.Length != 64)
                throw new ArgumentException("Invalid mod action identity.");
            foreach (char c in parametersSha256)
                if (c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))
                    throw new ArgumentException("Invalid mod action digest.");
            (ActionId, Subject, ParametersSha256) = (action, subject, parametersSha256);
        }

        public string ActionId { get; }
        public string Subject { get; }
        public string ParametersSha256 { get; }
        internal bool SameIntent(ModActionTarget other) => ActionId == other.ActionId && Subject == other.Subject &&
            ParametersSha256 == other.ParametersSha256;
        internal ModActionCommand ToContract() => new() {
            Action = ActionId, Subject = Subject, ParametersSha256 = ParametersSha256,
        };
    }

    public sealed class PendingModAction<T> : ModActionTarget where T : class
    {
        public PendingModAction(string action, string subject, T request, Func<T, JToken> encode)
            : base(action, subject, Digest(encode(request)["target"]!)) => Request = request;

        public T Request { get; }

        private static string Digest(JToken target)
        {
            // The generated codec emits fields in schema order. A client reordering JSON keys
            // does not change the command, but every declared parameter is covered.
            using var sha = SHA256.Create();
            var bytes = Encoding.UTF8.GetBytes(target.ToString(Formatting.None));
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
    }

    public sealed class ModActionFinished : NativeMutationFinished
    {
        public ModActionFinished(string id, SubmissionKnowledge submission, string reason,
            string? result = null, string? reference = null, int? affected = null) : base(id, submission, reason)
        {
            if (result == null ? reference != null || affected != null :
                result is not ("changed" or "prepared" or "cancelled" or "unchanged" or "partial" or "requested") ||
                submission == SubmissionKnowledge.Unknown ||
                (result == "unchanged") != (submission == SubmissionKnowledge.NotSubmitted) ||
                result == "unchanged" && affected > 0 || reference?.Length is 0 or > 160 || affected < 0)
                throw new ArgumentException("Invalid mod action observation.");
            (Result, Reference, Affected) = (result, reference, affected);
        }

        public string? Result { get; }
        public string? Reference { get; }
        public int? Affected { get; }
        public override string State => Result is "changed" or "prepared" or "cancelled" or "unchanged"
            ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is ModActionTarget;
        internal ModActionReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode,
            Observed = Result == null ? null : new() { Result = Result, Reference = Reference, Affected = Affected },
        };
    }

    public sealed class ModActionHistorySnapshot
    {
        internal ModActionHistorySnapshot(ModActionRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext),
                new ModActionTarget(row.Target.Action, row.Target.Subject, row.Target.ParametersSha256),
                new ModActionFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, row.Receipt.Observed?.Result, row.Receipt.Observed?.Reference,
                    checked((int?)row.Receipt.Observed?.Affected))) { }

        private ModActionHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            ModActionTarget target, ModActionFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0) throw new ArgumentException("Invalid mod action history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private ModActionTarget Target { get; }
        private ModActionFinished Receipt { get; }

        internal ModActionRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract(),
        };

        internal static ModActionHistorySnapshot FromOperationFacts(JournalOperationFacts facts)
        {
            var target = (ModActionTarget)facts.Intent.Target;
            return new ModActionHistorySnapshot(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                new ModActionTarget(target.ActionId, target.Subject, target.ParametersSha256), (ModActionFinished)facts.MutationFinal!);
        }
    }
}
