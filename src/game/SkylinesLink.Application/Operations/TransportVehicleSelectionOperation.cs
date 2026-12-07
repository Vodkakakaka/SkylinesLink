using System;
using System.Collections.Generic;
using System.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using SkylinesLink.Shared.Operations;

namespace SkylinesLink.Application.Operations
{
    public sealed class TransportVehicleSelectionTarget : OperationTarget
    {
        public TransportVehicleSelectionTarget(TransportVehicleSelectionCommand value)
        {
            if (value.Line.Index <= 0 || value.Line.Version <= 0 || value.Column is not ("primary" or "secondary") ||
                !TransportVehicleSelectionIdentity.IsVersion(value.ExpectedVersion) || value.Models.Count > 64)
                throw new ArgumentException("Invalid vehicle selection target.");
            var models = new List<(int Index, int Version)>(value.Models.Count);
            var seen = new HashSet<(int Index, int Version)>();
            foreach (var reference in value.Models)
            {
                var entity = (checked((int)reference.Index), checked((int)reference.Version));
                if (entity.Item1 <= 0 || entity.Item2 <= 0 || !seen.Add(entity))
                    throw new ArgumentException("Invalid or duplicate vehicle model reference.");
                models.Add(entity);
            }
            Index = checked((int)value.Line.Index);
            Version = checked((int)value.Line.Version);
            Column = value.Column;
            ExpectedVersion = value.ExpectedVersion;
            DesiredVersion = TransportVehicleSelectionIdentity.Compute(models);
            Models = models.AsReadOnly();
        }

        public int Index { get; }
        public int Version { get; }
        public string Column { get; }
        public string ExpectedVersion { get; }
        public string DesiredVersion { get; }
        public IReadOnlyList<(int Index, int Version)> Models { get; }

        internal bool SameIntent(TransportVehicleSelectionTarget other) => Index == other.Index && Version == other.Version &&
            Column == other.Column && ExpectedVersion == other.ExpectedVersion && Models.SequenceEqual(other.Models);

        public TransportVehicleSelectionCommand ToContract()
        {
            var command = new TransportVehicleSelectionCommand {
                Line = new() { Index = Index, Version = Version }, Column = Column, ExpectedVersion = ExpectedVersion, Models = new()
            };
            foreach (var model in Models) command.Models.Add(new() { Index = model.Index, Version = model.Version });
            return command;
        }
    }

    public sealed class TransportVehicleSelectionFinished : NativeMutationFinished
    {
        public TransportVehicleSelectionFinished(string operationId, SubmissionKnowledge submission, string reason, string? observed = null)
            : base(operationId, submission, reason)
        {
            if (observed != null && (!TransportVehicleSelectionIdentity.IsVersion(observed) || submission == SubmissionKnowledge.Unknown))
                throw new ArgumentException("Invalid vehicle selection observation.");
            Observed = observed;
        }

        public string? Observed { get; }
        public override string State => Observed != null ? "succeeded" : MayHaveApplied ? "unknown" : "failed";

        internal override bool Matches(OperationTarget target) => target is TransportVehicleSelectionTarget selection &&
            (Observed == null || Observed == selection.DesiredVersion &&
                (Submission == SubmissionKnowledge.Submitted || selection.ExpectedVersion == selection.DesiredVersion));

        internal TransportVehicleSelectionReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observed
        };
    }

    public sealed class TransportVehicleSelectionHistorySnapshot
    {
        internal TransportVehicleSelectionHistorySnapshot(TransportVehicleSelectionRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext), new TransportVehicleSelectionTarget(row.Target),
                new TransportVehicleSelectionFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, row.Receipt.Observed)) { }

        private TransportVehicleSelectionHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            TransportVehicleSelectionTarget target, TransportVehicleSelectionFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid vehicle selection history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private TransportVehicleSelectionTarget Target { get; }
        private TransportVehicleSelectionFinished Receipt { get; }

        internal TransportVehicleSelectionRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static TransportVehicleSelectionHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (TransportVehicleSelectionTarget)facts.Intent.Target, (TransportVehicleSelectionFinished)facts.MutationFinal!);
    }
}