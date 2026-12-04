using System;
using SkylinesLink.Application.Observation;

namespace SkylinesLink.Application.Operations
{
    public sealed class ObjectNameChangeTarget : OperationTarget
    {
        // The reviewed native title editor is a single-line input with this UTF-16 limit.
        public const int MaximumNameUnits = 64;

        public ObjectNameChangeTarget(int requestedIndex, int requestedVersion, int targetIndex, int targetVersion, string? name)
        {
            if (requestedIndex < 0 || requestedIndex == 0 && requestedVersion == 0)
                throw new ArgumentException("Invalid requested entity reference.", nameof(requestedIndex));
            if (targetIndex < 0 || targetIndex == 0 && targetVersion == 0)
                throw new ArgumentException("Invalid naming entity reference.", nameof(targetIndex));
            if (!ValidName(name)) throw new ArgumentException("Invalid title text.", nameof(name));
            RequestedIndex = requestedIndex; RequestedVersion = requestedVersion;
            TargetIndex = targetIndex; TargetVersion = targetVersion; Name = name;
        }

        public int RequestedIndex { get; }
        public int RequestedVersion { get; }
        public int TargetIndex { get; }
        public int TargetVersion { get; }
        public string? Name { get; }

        internal bool SameIntent(ObjectNameChangeTarget other) =>
            RequestedIndex == other.RequestedIndex && RequestedVersion == other.RequestedVersion &&
            TargetIndex == other.TargetIndex && TargetVersion == other.TargetVersion && Name == other.Name;

        internal static bool ValidName(string? name) => name == null ||
            name.Length <= MaximumNameUnits && !string.IsNullOrWhiteSpace(name) &&
            name.IndexOf('\r') < 0 && name.IndexOf('\n') < 0 && NativeTextFact.Issue(name, MaximumNameUnits) == null;
    }

    public sealed class ObjectNameReadback
    {
        public ObjectNameReadback(string? customName, string nativeLabel)
        {
            if (!ObjectNameChangeTarget.ValidName(customName) || NativeTextFact.Issue(nativeLabel, 128) != null ||
                customName != null && customName != nativeLabel)
                throw new ArgumentException("Invalid native naming evidence.");
            CustomName = customName;
            NativeLabel = nativeLabel;
        }

        public string? CustomName { get; }
        public string NativeLabel { get; }
    }

    public sealed class ObjectNameChangeFinished : NativeMutationFinished
    {
        public ObjectNameChangeFinished(string operationId, SubmissionKnowledge submission, string reasonCode, ObjectNameReadback? readback = null)
            : base(operationId, submission, reasonCode)
        {
            if (readback != null && submission == SubmissionKnowledge.Unknown)
                throw new ArgumentException("Unconfirmed actions cannot claim verified naming evidence.", nameof(readback));
            Readback = readback;
        }

        public ObjectNameReadback? Readback { get; }
        public override string State => Readback != null ? "succeeded" : MayHaveApplied ? "unknown" : "failed";

        internal override bool Matches(OperationTarget target) =>
            target is ObjectNameChangeTarget naming && (Readback == null || Readback.CustomName == naming.Name);
    }
}
