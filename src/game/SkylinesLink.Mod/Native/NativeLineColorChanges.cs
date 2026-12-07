using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using Colossal.Entities;
using Game;
using Game.Common;
using Game.Routes;
using Game.SceneFlow;
using Game.Tools;
using Game.UI.InGame;
using Game.Vehicles;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using Unity.Entities;
using UnityEngine;
using RouteColor = Game.Routes.Color;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeLineColorChanges
    {
        private static readonly Action<TransportationOverviewUISystem, Entity, Color32>? SetColor = BindSetter();
        private const string Reason = TransportLineColorFinished.ReasonPrefix;
        private readonly UpdateSystem update;
        private Attempt? active;

        internal NativeLineColorChanges(UpdateSystem update) => this.update = update;

        internal Task<TransportLineColorFinished> SetAsync(string id, WorldContextSnapshot scope, TransportLineColorTarget target,
            Action<Action> applyIfCurrent)
        {
            if (active != null) return Reject("BUSY");
            if (NativeMenuBindings.ReadCityMutationContext(update, scope, out var world, out var manager) is { } unavailable)
                return Reject(unavailable);
            if (SetColor is not { } set || world.GetExistingSystemManaged<TransportationOverviewUISystem>() is not { Enabled: true } overview ||
                world.GetExistingSystemManaged<EndFrameBarrier>() is not { } barrier ||
                NativeEndFrame.OpenQueueClock(world, barrier) is not Stopwatch clock ||
                NativeEndFrame.PendingCount(world, barrier) is not int before)
                return Reject("QUEUE_UNAVAILABLE");

            var line = new Entity { Index = target.Index, Version = target.Version };
            if (world.GetExistingSystemManaged<ToolSystem>()?.activeTool is RouteToolSystem ||
                world.GetExistingSystemManaged<SelectedInfoUISystem>()?.selectedEntity == line)
                return Reject("PLAYER_ROUTE_ACTIVE");

            var entities = world.EntityManager;
            var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<Route>(), ComponentType.ReadOnly<TransportLine>(),
                ComponentType.ReadOnly<RouteWaypoint>(), ComponentType.ReadOnly<RouteVehicle>(), ComponentType.ReadOnly<RouteColor>(),
                ComponentType.ReadOnly<CurrentRoute>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>());
            bool invoked = false;
            try
            {
                if (!Ready(readers)) return Reject("SOURCE_BUSY");
                if (!NativeEntityRead.Published(entities, line) || !NativeTransportLines.IsTransportLine(entities, line) ||
                    Read(entities, line) is not uint current) return Reject("LINE_UNAVAILABLE");
                if (current != target.Expected) return Reject("STATE_CHANGED");
                if (current == target.Desired)
                    return Task.FromResult(new TransportLineColorFinished(id, SubmissionKnowledge.NotSubmitted, Reason + "UNCHANGED", current));
                if (!TryReadFleet(entities, line, null, out _)) return Reject("VEHICLE_ROSTER_UNCONFIRMED");

                var attempt = new Attempt(id, scope, world, manager, barrier, new NativeFrameProgress(clock), line, target.Desired, readers);
                uint desired = target.Desired;
                var color = new Color32((byte)(desired >> 24), (byte)(desired >> 16), (byte)(desired >> 8), (byte)desired);
                applyIfCurrent(() => {
                    invoked = true;
                    set(overview, line, color);
                });
                if (!invoked) return Reject("COMMIT_GUARD_REJECTED");
                if (NativeEndFrame.PendingCount(world, barrier) != (long)before + 1)
                    return Task.FromResult(new TransportLineColorFinished(id, SubmissionKnowledge.Unknown, Reason + "UNCONFIRMED"));
                active = attempt;
                return attempt.Completion.Task;
            }
            catch (Exception)
            {
                return invoked ? Task.FromResult(new TransportLineColorFinished(id, SubmissionKnowledge.Unknown, Reason + "UNCONFIRMED"))
                    : Reject("SOURCE_UNAVAILABLE");
            }
            finally { if (active == null) readers.Dispose(); }

            Task<TransportLineColorFinished> Reject(string code) =>
                Task.FromResult(new TransportLineColorFinished(id, SubmissionKnowledge.NotSubmitted, Reason + code));
        }

        internal void Observe(WorldContextTracker? context)
        {
            if (active is not { } attempt) return;
            var scope = context?.Read();
            if (scope == null || scope.InstanceId != attempt.Scope.InstanceId || scope.Generation != attempt.Scope.Generation ||
                !attempt.World.IsCreated || !ReferenceEquals(NativeMenuBindings.ReadyManager(scope), attempt.Manager) ||
                !ReferenceEquals(attempt.World.GetExistingSystemManaged<EndFrameBarrier>(), attempt.Barrier))
            {
                Stop();
                return;
            }
            try
            {
                if (attempt.Frame.HasAdvanced() && Ready(attempt.Readers))
                {
                    var entities = attempt.World.EntityManager;
                    if (NativeEntityRead.Published(entities, attempt.Line) && Read(entities, attempt.Line) is uint color)
                    {
                        TryReadFleet(entities, attempt.Line, attempt.Desired, out var fleet);
                        string result = color == attempt.Desired && fleet is { } sample && sample.Registered == sample.Matching
                            ? "VERIFIED" : "UNCONFIRMED";
                        Finish(attempt, new TransportLineColorFinished(attempt.Id, SubmissionKnowledge.Submitted, Reason + result,
                            color, fleet?.Registered, fleet?.Matching));
                    }
                    else Stop();
                    return;
                }
                if (Stopwatch.GetTimestamp() - attempt.StartedAt >= 2 * Stopwatch.Frequency) Stop();
            }
            catch (Exception) { Stop(); }
        }

        internal void Stop()
        {
            if (active is { } attempt)
                Finish(attempt, new TransportLineColorFinished(attempt.Id, SubmissionKnowledge.Submitted, Reason + "UNCONFIRMED"));
        }

        private void Finish(Attempt attempt, TransportLineColorFinished result)
        {
            active = null;
            try { if (attempt.World.IsCreated) attempt.Readers.Dispose(); }
            finally { attempt.Completion.TrySetResult(result); }
        }

        private static bool TryReadFleet(EntityManager entities, Entity line, uint? desired,
            out (int Registered, int Matching)? observed)
        {
            observed = null;
            // The stock setter touches only the line when the roster buffer is absent.
            if (!entities.TryGetBuffer<RouteVehicle>(line, true, out var roster)) return true;
            if (roster.Length > TransportLineColorFinished.MaximumRegisteredVehicles) return false;
            var unique = roster.Length > 1 ? new HashSet<Entity>() : null;
            int matching = 0;
            foreach (var entry in roster)
            {
                var vehicle = entry.m_Vehicle;
                if (!IsAssigned(entities, vehicle, line) || unique?.Add(vehicle) == false) return false;
                if (desired.HasValue && Read(entities, vehicle) == desired.Value) matching++;
            }
            if (desired.HasValue) observed = (roster.Length, matching);
            return true;
        }

        private static bool IsAssigned(EntityManager entities, Entity vehicle, Entity line) =>
            NativeEntityRead.Published(entities, vehicle) && entities.TryGetComponent<CurrentRoute>(vehicle, out var route) && route.m_Route == line;

        private static uint? Read(EntityManager entities, Entity item)
        {
            if (!entities.TryGetComponent<RouteColor>(item, out var data)) return null;
            var rgba = data.m_Color;
            return TransportLineColorTarget.Pack(rgba.r, rgba.g, rgba.b, rgba.a);
        }

        private static bool Ready(EntityQuery readers)
        {
            var writers = readers.GetDependency();
            if (!writers.IsCompleted) return false;
            writers.Complete();
            return true;
        }

        private static Action<TransportationOverviewUISystem, Entity, Color32>? BindSetter()
        {
            var system = typeof(TransportationOverviewUISystem);
            if (system.Module.ModuleVersionId != NativeGameBuild.ParkAdventures) return null;
            // The reviewed callback publishes line and vehicle colors together and signals the native renderer.
            var method = system.GetMethod("SetLineColor", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null, new[] { typeof(Entity), typeof(Color32) }, null);
            try { return method == null ? null : (Action<TransportationOverviewUISystem, Entity, Color32>?)
                Delegate.CreateDelegate(typeof(Action<TransportationOverviewUISystem, Entity, Color32>), method, false); }
            catch (MemberAccessException) { return null; }
        }

        private sealed class Attempt
        {
            internal Attempt(string id, WorldContextSnapshot scope, World world, GameManager manager, EndFrameBarrier barrier,
                NativeFrameProgress frame, Entity line, uint desired, EntityQuery readers)
            {
                (Id, Scope, World, Manager, Barrier, Frame, Line, Desired, Readers) =
                    (id, scope, world, manager, barrier, frame, line, desired, readers);
            }

            internal readonly string Id;
            internal readonly WorldContextSnapshot Scope;
            internal readonly World World;
            internal readonly GameManager Manager;
            internal readonly EndFrameBarrier Barrier;
            internal readonly NativeFrameProgress Frame;
            internal readonly Entity Line;
            internal readonly uint Desired;
            internal readonly EntityQuery Readers;
            internal readonly long StartedAt = Stopwatch.GetTimestamp();
            internal readonly TaskCompletionSource<TransportLineColorFinished> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
