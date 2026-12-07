using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Game;
using Game.Common;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeRoadDefinition
    {
        private RoadBuildCommitPoint? pendingRoadCommit;

        internal Task<RoadBuildFinished> ScheduleRoad(string operationId, WorldContextTracker context, WorldContextSnapshot scope,
            RoadBuildTarget target, Action<Action> applyIfCurrent)
        {
            if (pendingRoadCommit != null || !NativeConstructionBuild.RoadDefinitions ||
                update.World is not { IsCreated: true } world || !context.AllowsWorld(scope.InstanceId, scope.Generation))
                return Task.FromResult(new RoadBuildFinished(operationId, SubmissionKnowledge.NotSubmitted, "ROAD_BUILD_CONTEXT_UNAVAILABLE"));

            var point = world.GetExistingSystemManaged<RoadBuildCommitPoint>();
            if (point == null)
            {
                update.UpdateBefore<RoadBuildCommitPoint, ModificationSystem>(SystemUpdatePhase.MainLoop);
                point = world.GetExistingSystemManaged<RoadBuildCommitPoint>();
                if (point != null) point.Registered = true;
            }
            if (point is not { Registered: true, HasWork: false })
                return Task.FromResult(new RoadBuildFinished(operationId, SubmissionKnowledge.NotSubmitted, "ROAD_BUILD_PHASE_UNAVAILABLE"));
            pendingRoadCommit = point;
            return point.Schedule(operationId, () => world.IsCreated && ReferenceEquals(update.World, world) &&
                context.AllowsWorld(scope.InstanceId, scope.Generation),
                () => SubmitRoad(operationId, context, scope, target, applyIfCurrent));
        }

        internal void ObserveRoadCommit()
        {
            if (pendingRoadCommit is not { } point) return;
            point.Observe();
            if (!point.HasWork) pendingRoadCommit = null;
        }

        internal void StopRoadCommit()
        {
            pendingRoadCommit?.Cancel("ROAD_BUILD_CONTEXT_UNAVAILABLE");
            pendingRoadCommit = null;
        }
    }

    // The stock modification pipeline initializes new composition declarations
    // before rendering and before the late simulation or autosave can see them.
    [DisableAutoCreation]
    public sealed partial class RoadBuildCommitPoint : GameSystemBase
    {
        private string? operationId;
        private Func<bool>? current;
        private Func<RoadBuildFinished>? run;
        private TaskCompletionSource<RoadBuildFinished>? completion;
        private long startedAt;

        internal bool Registered { get; set; }
        internal bool HasWork => completion != null;

        protected override void OnCreate() => Enabled = false;

        internal Task<RoadBuildFinished> Schedule(string id, Func<bool> isCurrent, Func<RoadBuildFinished> submit)
        {
            var result = new TaskCompletionSource<RoadBuildFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
            operationId = id;
            current = isCurrent;
            run = submit;
            startedAt = Stopwatch.GetTimestamp();
            completion = result;
            Enabled = true;
            return result.Task;
        }

        internal void Observe()
        {
            if (!HasWork) return;
            if (!current!()) Cancel("SCOPE_CHANGED");
            else if (Stopwatch.GetTimestamp() - startedAt >= 2 * Stopwatch.Frequency) Cancel("ROAD_BUILD_PHASE_UNAVAILABLE");
        }

        internal void Cancel(string reason)
        {
            if (HasWork) Enabled = false;
            CompleteCancellation(reason);
        }

        protected override void OnUpdate()
        {
            Observe();
            if (run is not { } submit) return;
            Enabled = false;
            var result = Clear()!;
            try { result.TrySetResult(submit()); }
            catch (Exception error) { result.TrySetException(error); }
        }

        protected override void OnDestroy() => CompleteCancellation("ROAD_BUILD_PHASE_UNAVAILABLE");

        private void CompleteCancellation(string reason)
        {
            if (operationId is { } id)
                Clear()?.TrySetResult(new RoadBuildFinished(id, SubmissionKnowledge.NotSubmitted, reason));
        }

        private TaskCompletionSource<RoadBuildFinished>? Clear()
        {
            var result = completion;
            completion = null;
            operationId = null;
            current = null;
            run = null;
            return result;
        }
    }
}
