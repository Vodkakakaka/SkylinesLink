using SkylinesLink.Application.Context;
using SkylinesLink.Application.Simulation;

namespace SkylinesLink.Application.Operations
{
    public sealed class GameExitTarget : OperationTarget
    {
        public GameExitTarget(string? saveOperationId)
        {
            if (saveOperationId != null) LoadTarget.CheckIdentity(saveOperationId);
            SaveOperationId = saveOperationId;
        }

        public string? SaveOperationId { get; }
    }

    public sealed class GameExitFinished : NativeMutationFinished
    {
        public GameExitFinished(string operationId, SubmissionKnowledge submission, string reason)
            : base(operationId, submission, reason) { }

        // The native call's return does not establish the process exit.
        public override string State => MayHaveApplied ? "unknown" : "failed";
        internal override bool Matches(OperationTarget target) => target is GameExitTarget;
    }

    public sealed partial class OperationAuthority
    {
        public OperationLookupSnapshot BeginGameExit(SubmissionKey key, GameExitTarget target, GrantSnapshot subject)
        {
            lock (sync) return Snapshot(BeginOperation(key, target, subject, scheduled: true));
        }

        private bool ExitSaveConfirmed(GameExitTarget target, WorldContextSnapshot source) =>
            target.SaveOperationId is not { } saveId || source.State == "ready" &&
            entries.TryGetValue(saveId, out var save) && save.Intent.Source.SameScope(source) && ConfirmedSave(save) != null;
    }
}
