using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class SimulationAdvanceHistorySnapshot
    {
        internal SimulationAdvanceHistorySnapshot(SimulationAdvanceRecord value)
        {
            TerminalSequence = value.TerminalSequence;
            Key = new SubmissionKey(value.SubmissionKey.WriteContextId, value.SubmissionKey.RequestId);
            Source = HistoryRecordSnapshot.ReadContext(value.SourceContext);
            Target = new SimulationAdvanceTarget(checked((int)value.Target.Speed), checked((int)value.Target.MaximumFrames),
                checked((int)value.Target.MaximumMilliseconds));
            var receipt = value.Receipt;
            Receipt = new SimulationAdvanceFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(receipt.SubmissionKnowledge),
                receipt.ReasonCode, receipt.Evidence is { } evidence ? new SimulationAdvanceEvidence(checked((uint)evidence.StartFrame),
                    checked((uint)evidence.EndFrame), evidence.ElapsedMilliseconds) : null);
            if (Source.State != "ready" || Source.Generation < 1 || !Receipt.Matches(Target))
                throw new ArgumentException("Simulation advance history facts invalid.");
        }

        public long TerminalSequence { get; }
        public string OperationId => Receipt.OperationId;
        public SubmissionKey Key { get; }
        public WorldContextSnapshot Source { get; }
        public SimulationAdvanceTarget Target { get; }
        public SimulationAdvanceFinished Receipt { get; }

        internal SimulationAdvanceRecord ToContract() => Create(TerminalSequence, Key, Source, Target, Receipt);
        internal static SimulationAdvanceRecord FromOperationFacts(JournalOperationFacts facts) =>
            Create(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (SimulationAdvanceTarget)facts.Intent.Target, (SimulationAdvanceFinished)facts.MutationFinal!);

        private static SimulationAdvanceRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot source,
            SimulationAdvanceTarget target, SimulationAdvanceFinished receipt) => new SimulationAdvanceRecord {
                TerminalSequence = sequence, OperationId = receipt.OperationId,
                SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
                SourceContext = HistoryRecordSnapshot.WriteContext(source), Target = WriteTarget(target), Receipt = WriteReceipt(receipt)
            };

        internal static SimulationAdvanceRecordTarget WriteTarget(SimulationAdvanceTarget target) => new SimulationAdvanceRecordTarget {
            Speed = target.Speed, MaximumFrames = target.MaximumFrames, MaximumMilliseconds = target.MaximumMilliseconds
        };

        internal static SimulationAdvanceRecordReceipt WriteReceipt(SimulationAdvanceFinished receipt) => new SimulationAdvanceRecordReceipt {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(receipt.Submission), ReasonCode = receipt.ReasonCode,
            Evidence = receipt.Evidence is { } evidence ? new SimulationAdvanceRecordEvidence {
                StartFrame = evidence.StartFrame, EndFrame = evidence.EndFrame, ElapsedMilliseconds = evidence.ElapsedMilliseconds } : null
        };
    }
}
