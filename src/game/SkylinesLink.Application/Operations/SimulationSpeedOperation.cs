using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class SimulationSpeedTarget : OperationTarget
    {
        public SimulationSpeedTarget(int speed)
        {
            ValidateSpeed(speed);
            Speed = speed;
        }

        public int Speed { get; }

        internal static void ValidateSpeed(int speed)
        {
            if (speed != 0 && speed != 1 && speed != 2 && speed != 4) throw new ArgumentOutOfRangeException(nameof(speed));
        }
    }

    public sealed class SimulationSpeedFinished : NativeMutationFinished
    {
        public SimulationSpeedFinished(string operationId, SubmissionKnowledge submission, string reasonCode, int? selectedSpeed = null)
            : base(operationId, submission, reasonCode)
        {
            if (selectedSpeed is int speed)
            {
                SimulationSpeedTarget.ValidateSpeed(speed);
                if (submission != SubmissionKnowledge.Submitted) throw new ArgumentException("A selected speed requires a native submission.");
            }
            SelectedSpeed = selectedSpeed;
        }

        public int? SelectedSpeed { get; }
        public override string State => SelectedSpeed.HasValue ? "succeeded" : MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is SimulationSpeedTarget speed &&
            (!SelectedSpeed.HasValue || SelectedSpeed.Value == speed.Speed);
    }

    public sealed class SimulationSpeedHistorySnapshot
    {
        internal SimulationSpeedHistorySnapshot(SimulationSpeedRecord value)
        {
            TerminalSequence = value.TerminalSequence;
            Key = new SubmissionKey(value.SubmissionKey.WriteContextId, value.SubmissionKey.RequestId);
            Source = HistoryRecordSnapshot.ReadContext(value.SourceContext);
            Target = new SimulationSpeedTarget(checked((int)value.Target.Speed));
            var receipt = value.Receipt;
            Receipt = new SimulationSpeedFinished(value.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(receipt.SubmissionKnowledge),
                receipt.ReasonCode, checked((int?)receipt.SelectedSpeed));
            if (Source.State != "ready" || !Receipt.Matches(Target)) throw new ArgumentException("Simulation history facts invalid.");
        }

        public long TerminalSequence { get; }
        public string OperationId => Receipt.OperationId;
        public SubmissionKey Key { get; }
        public WorldContextSnapshot Source { get; }
        public SimulationSpeedTarget Target { get; }
        public SimulationSpeedFinished Receipt { get; }

        internal SimulationSpeedRecord ToContract() => Create(TerminalSequence, Key, Source, Target, Receipt);
        internal static SimulationSpeedRecord FromOperationFacts(JournalOperationFacts facts) =>
            Create(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (SimulationSpeedTarget)facts.Intent.Target, (SimulationSpeedFinished)facts.MutationFinal!);

        private static SimulationSpeedRecord Create(long sequence, SubmissionKey key, WorldContextSnapshot source,
            SimulationSpeedTarget target, SimulationSpeedFinished receipt) => new SimulationSpeedRecord {
                TerminalSequence = sequence, OperationId = receipt.OperationId,
                SubmissionKey = new OperationSubmissionKey { WriteContextId = key.WriteContextId, RequestId = key.RequestId },
                SourceContext = HistoryRecordSnapshot.WriteContext(source), Target = new SimulationSpeedRecordTarget { Speed = target.Speed },
                Receipt = WriteReceipt(receipt)
            };

        internal static SimulationSpeedRecordReceipt WriteReceipt(SimulationSpeedFinished receipt) => new SimulationSpeedRecordReceipt {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(receipt.Submission), ReasonCode = receipt.ReasonCode, SelectedSpeed = receipt.SelectedSpeed
        };
    }
}
