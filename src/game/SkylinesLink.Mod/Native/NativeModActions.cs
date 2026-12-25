using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Game;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using SkylinesLink.Infrastructure.Runtime;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    // The existing operation authority owns acceptance, grants, replay and persistence.
    // An adapter may submit once and then observe its own asynchronous provider work.
    internal sealed class NativeModActions
    {
        private readonly UpdateSystem update;
        private readonly Action<string>? report;
        private readonly ModEditor editor = new();
        private readonly NativeCatalog catalog = new();
        private readonly ModPackageIndex packages = new();
        private readonly NativePlacemaker placemaker = new();
        private ModCall? pending;

        internal NativeModActions(UpdateSystem update, Action<string>? report) =>
            (this.update, this.report) = (update, report);

        internal EntityReadCapture Read(World world, WorldContextSnapshot scope, object request)
        {
            try
            {
                return request switch
                {
                    CatalogQuery { Topic: CatalogQueryTopicPackage topic } query =>
                        new EntityReadCapture(scope, NativeModPackage.Capture(world, packages, query.Scope, topic)),
                    CatalogQuery query => new EntityReadCapture(scope, catalog.Read(world, scope, query)),
                    NodesQuery query => new EntityReadCapture(scope, NativeNodes.Read(editor, world, scope, query)),
                    NetworksQuery query => new EntityReadCapture(scope, NativeNetworks.Read(editor, world, scope, query)),
                    LightsQuery query => new EntityReadCapture(scope, NativeLights.Read(editor, world, scope, query)),
                    TrafficQuery query => new EntityReadCapture(scope, NativeTraffic.Read(editor, world, scope, query)),
                    AnarchyQuery query => new EntityReadCapture(scope, NativeAnarchy.Read(catalog, world, scope, query)),
                    BulldozerQuery query => new EntityReadCapture(scope, NativeBulldozer.Read(editor, world, scope, query)),
                    MoveQuery query => new EntityReadCapture(scope, NativeMove.Read(editor, world, scope, query)),
                    BuilderQuery query => new EntityReadCapture(scope, NativeBuilder.Read(editor, world, scope, query)),
                    PlacementQuery query => new EntityReadCapture(scope, NativePlacement.Read(catalog, world, scope, query)),
                    PlacemakerQuery query => new EntityReadCapture(scope, placemaker.Read(world, scope, query)),
                    _ => throw new ArgumentException(nameof(request)),
                };
            }
            catch (Exception error) { return Unavailable(scope, request, Reason(error)); }
        }

        internal static EntityReadCapture Unavailable(WorldContextSnapshot scope, object request, string reason) =>
            request switch
            {
                CatalogQuery => new EntityReadCapture(scope, new CatalogResultUnavailable { Kind = "unavailable", Reason = reason }),
                NodesQuery => new EntityReadCapture(scope, new NodesResultUnavailable { Kind = "unavailable", Reason = reason }),
                NetworksQuery => new EntityReadCapture(scope, new NetworksResultUnavailable { Kind = "unavailable", Reason = reason }),
                LightsQuery => new EntityReadCapture(scope, new LightsResultUnavailable { Kind = "unavailable", Reason = reason }),
                TrafficQuery => new EntityReadCapture(scope, new TrafficResultUnavailable { Kind = "unavailable", Reason = reason }),
                AnarchyQuery => new EntityReadCapture(scope, new AnarchyResultUnavailable { Kind = "unavailable", Reason = reason }),
                BulldozerQuery => new EntityReadCapture(scope, new BulldozerResultUnavailable { Kind = "unavailable", Reason = reason }),
                MoveQuery => new EntityReadCapture(scope, new MoveResultUnavailable { Kind = "unavailable", Reason = reason }),
                BuilderQuery => new EntityReadCapture(scope, new BuilderResultUnavailable { Kind = "unavailable", Reason = reason }),
                PlacementQuery => new EntityReadCapture(scope, new PlacementResultUnavailable { Kind = "unavailable", Reason = reason }),
                PlacemakerQuery => new EntityReadCapture(scope, new PlacemakerResultUnavailable { Kind = "unavailable", Reason = reason }),
                _ => throw new ArgumentException(nameof(request)),
            };

        internal Task<ModActionFinished> ApplyAsync(string id, WorldContextSnapshot scope, ModActionTarget target,
            Action<Action> applyIfCurrent)
        {
            if (pending != null) return Reject("MOD_ACTION_BUSY");
            if (NativeMenuBindings.ReadCityMutationContext(update, scope, out var world, out _) is string barrier)
                return Reject(barrier);
            var call = new ModCall(id, scope, world, applyIfCurrent);
            try
            {
                switch (target)
                {
                    case PendingModAction<CatalogApplyQuery> catalogCall:
                        catalog.Apply(call, catalogCall.Request.Target);
                        break;
                    case PendingModAction<NodesApplyQuery> nodesCall:
                        NativeNodes.Apply(editor, call, nodesCall.Request.Target);
                        break;
                    case PendingModAction<NetworksApplyQuery> networksCall:
                        var network = networksCall.Request.Target;
                        if (network is NetworksApplyQueryTargetPoint or NetworksApplyQueryTargetSplit or
                            NetworksApplyQueryTargetMerge or NetworksApplyQueryTargetApply)
                            InToolPhase(call, () => NativeNetworks.Apply(editor, call, network));
                        else NativeNetworks.Apply(editor, call, network);
                        break;
                    case PendingModAction<LightsApplyQuery> lightsCall:
                        NativeLights.Apply(editor, call, lightsCall.Request.Target);
                        break;
                    case PendingModAction<TrafficApplyQuery> trafficCall:
                        var traffic = trafficCall.Request.Target;
                        if (traffic is TrafficApplyQueryTargetOpen or TrafficApplyQueryTargetRelease)
                            NativeTraffic.Apply(editor, call, traffic);
                        else InToolPhase(call, () => NativeTraffic.Apply(editor, call, traffic));
                        break;
                    case PendingModAction<AnarchyApplyQuery> anarchyCall:
                        NativeAnarchy.Apply(catalog, call, anarchyCall.Request.Target);
                        break;
                    case PendingModAction<BulldozerApplyQuery> bulldozerCall:
                        var demolition = bulldozerCall.Request.Target;
                        if (demolition is BulldozerApplyQueryTargetSelect or BulldozerApplyQueryTargetApply)
                            InToolPhase(call, () => NativeBulldozer.Apply(editor, call, demolition));
                        else NativeBulldozer.Apply(editor, call, demolition);
                        break;
                    case PendingModAction<MoveApplyQuery> moveCall:
                        var move = moveCall.Request.Target;
                        if (move is MoveApplyQueryTargetOpen) NativeMove.Apply(editor, call, move);
                        else InToolPhase(call, () => NativeMove.Apply(editor, call, move));
                        break;
                    case PendingModAction<BuilderApplyQuery> builderCall:
                        NativeBuilder.Apply(editor, call, builderCall.Request.Target);
                        break;
                    case PendingModAction<PlacementApplyQuery> placementCall:
                        InToolPhase(call, () => NativePlacement.Apply(
                            catalog, ModToolPhase.Get(update), call, placementCall.Request.Target,
                            step => InToolPhase(call, step)));
                        break;
                    case PendingModAction<PlacemakerApplyQuery> pm:
                        placemaker.Apply(call, pm.Request.Target);
                        break;
                    default: return Reject("MOD_ACTION_UNAVAILABLE");
                }
                if (!call.Completion.Task.IsCompleted) pending = call;
            }
            catch (Exception error) { Failed(call, error); }
            return call.Completion.Task;

            Task<ModActionFinished> Reject(string reason) =>
                Task.FromResult(new ModActionFinished(id, SubmissionKnowledge.NotSubmitted, reason));
        }

        private void InToolPhase(ModCall call, Action execute)
        {
            call.Follow(3, () => { });
            ModToolPhase.Get(update).Schedule(() =>
            {
                if (call.Completion.Task.IsCompleted) return;
                if (call.Expired) { call.Fail("MOD_ACTION_UNCONFIRMED"); return; }
                try
                {
                    if (NativeMenuBindings.ReadCityMutationContext(update, call.Scope, out var world, out _) is string barrier)
                        call.Fail(barrier);
                    else if (!ReferenceEquals(world, call.World)) call.Fail("CONTEXT_CHANGED");
                    else execute();
                }
                catch (Exception error) { Failed(call, error); }
            });
        }

        private static string Reason(Exception error) => error switch
        {
            ModUnavailable issue => issue.Message,
            MissingMemberException or TypeLoadException or System.Reflection.AmbiguousMatchException or
                System.Reflection.TargetParameterCountException => "MOD_API_UNSUPPORTED",
            _ => "MOD_PROVIDER_FAILED",
        };

        private void Failed(ModCall call, Exception error)
        {
            var reason = Reason(error);
            call.Fail(reason);
            if (error is ModUnavailable || report == null) return;
            // Keep provider messages, arguments and paths out of diagnostics.
            var cause = error.GetBaseException();
            var trace = new StackTrace(cause, false);
            var detail = reason + " " + cause.GetType().Name;
            for (int i = 0; i < Math.Min(5, trace.FrameCount); i++)
                if (trace.GetFrame(i)?.GetMethod() is { } method)
                    detail += " " + method.DeclaringType?.Name + "." + method.Name;
            report(detail);
        }

        internal void Observe(WorldContextTracker? context)
        {
            if (pending == null && !placemaker.HasDraft && !catalog.HasSelection && !editor.Owned) return;
            var scope = context?.Read();
            editor.CheckOwnership(scope);
            catalog.CheckOwnership(scope);
            placemaker.CheckOwnership(scope, pending != null);
            if (pending is not { } call) return;
            try
            {
                if (scope == null || scope.InstanceId != call.Scope.InstanceId || scope.Generation != call.Scope.Generation ||
                    !call.World.IsCreated || !ReferenceEquals(update.World, call.World) || NativeMenuBindings.ReadyManager(scope) == null)
                    call.Fail("CONTEXT_CHANGED");
                else call.Observe();
            }
            catch (Exception error) { Failed(call, error); }
            if (call.Completion.Task.IsCompleted) pending = null;
        }

        internal void Stop()
        {
            pending?.Fail("MOD_ACTION_STOPPED");
            pending = null;
            placemaker.CheckOwnership(null);
            catalog.CheckOwnership(null);
            editor.CheckOwnership(null);
        }
    }

    internal sealed class ModCall
    {
        internal readonly World World;
        internal readonly WorldContextSnapshot Scope;
        internal readonly TaskCompletionSource<ModActionFinished> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly string id;
        private readonly Action<Action> apply;
        private bool submitted;
        private Action? observe;
        private long deadline;

        internal ModCall(string id, WorldContextSnapshot scope, World world, Action<Action> apply) =>
            (this.id, Scope, World, this.apply) = (id, scope, world, apply);

        internal void Submit(Action action)
        {
            apply(() => { submitted = true; action(); });
            if (!submitted) throw new ModUnavailable("COMMIT_GUARD_REJECTED");
        }

        internal void Finish(string reason, string? result, string? reference = null, int? affected = null) =>
            Completion.TrySetResult(new ModActionFinished(id,
                submitted ? SubmissionKnowledge.Submitted : SubmissionKnowledge.NotSubmitted,
                reason, result, reference, affected));

        internal void Fail(string reason) => Finish(reason, null);

        internal void Follow(int seconds, Action callback)
        {
            deadline = Stopwatch.GetTimestamp() + seconds * Stopwatch.Frequency;
            observe = callback;
        }

        internal bool Expired => Stopwatch.GetTimestamp() >= deadline;

        internal void Observe()
        {
            if (observe == null || Expired) Fail("MOD_ACTION_UNCONFIRMED");
            else observe();
        }
    }
}
