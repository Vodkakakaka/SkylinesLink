using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Colossal.Entities;
using Game;
using Game.Common;
using Game.Routes;
using Game.SceneFlow;
using Game.Tools;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeLineDeletion
    {
        private const string Reason = "TRANSPORT_LINE_DELETE_";
        private const int MaximumCount = TransportLineDeleteEvidence.MaximumCount;
        private readonly UpdateSystem update;
        private Attempt? active;

        internal NativeLineDeletion(UpdateSystem update) => this.update = update;

        internal Task<TransportLineDeleteFinished> RunAsync(string id, WorldContextSnapshot scope,
            TransportLineDeleteTarget target, Action<Action> applyIfCurrent)
        {
            if (active != null) return Rejected("BUSY");
            if (NativeMenuBindings.ReadCityMutationContext(update, scope, out var world, out var manager) is { } unavailable)
                return Rejected(unavailable);
            var line = new Entity { Index = target.Index, Version = target.Version };
            if (world.GetExistingSystemManaged<ToolSystem>()?.activeTool is RouteToolSystem ||
                world.GetExistingSystemManaged<SelectedInfoUISystem>()?.selectedEntity == line)
                return Rejected("PLAYER_ROUTE_ACTIVE");
            if (world.GetExistingSystemManaged<EndFrameBarrier>() is not { } barrier ||
                NativeEndFrame.OpenQueueClock(world, barrier) is not Stopwatch clock ||
                NativeEndFrame.PendingCount(world, barrier) is not int before ||
                world.GetExistingSystemManaged<Game.Routes.ElementSystem>() is not { Enabled: true } ||
                world.GetExistingSystemManaged<WaypointConnectionSystem>() is not { Enabled: true })
                return Rejected("QUEUE_UNAVAILABLE");

            var entities = world.EntityManager;
            var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<Route>(), ComponentType.ReadOnly<TransportLine>(),
                ComponentType.ReadOnly<RouteWaypoint>(), ComponentType.ReadOnly<RouteSegment>(), ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<Connected>(), ComponentType.ReadOnly<ConnectedRoute>(), ComponentType.ReadOnly<Deleted>(),
                ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<TransportStop>(), ComponentType.ReadOnly<WorkStop>(),
                ComponentType.ReadOnly<TaxiStand>());
            bool invoked = false;
            try
            {
                if (!CurrentReaders(readers)) return Rejected("SOURCE_BUSY");
                if (!NativeEntityRead.Published(entities, line) || !NativeTransportLines.IsTransportLine(entities, line))
                    return Rejected("LINE_UNAVAILABLE");
                if (Capture(entities, line) is not { } watched) return Rejected("REGISTRATION_UNCONFIRMED");
                var frame = new NativeFrameProgress(clock);
                applyIfCurrent(() =>
                {
                    invoked = true;
                    // TransportationOverviewUISystem queues only this marker.
                    // ElementSystem and WaypointConnectionSystem own the cleanup.
                    barrier.CreateCommandBuffer().AddComponent<Deleted>(line);
                });
                if (!invoked) return Rejected("COMMIT_GUARD_REJECTED");
                if (NativeEndFrame.PendingCount(world, barrier) != (long)before + 1)
                    return Task.FromResult(new TransportLineDeleteFinished(id, SubmissionKnowledge.Unknown, Reason + "UNCONFIRMED"));
                active = new Attempt(id, scope, world, manager, barrier, frame, line, watched, readers);
                return active.Completion.Task;
            }
            catch (Exception)
            {
                return invoked ? Task.FromResult(new TransportLineDeleteFinished(id, SubmissionKnowledge.Unknown, Reason + "UNCONFIRMED"))
                    : Rejected("REGISTRATION_UNCONFIRMED");
            }
            finally { if (active == null) readers.Dispose(); }

            Task<TransportLineDeleteFinished> Rejected(string code) =>
                Task.FromResult(new TransportLineDeleteFinished(id, SubmissionKnowledge.NotSubmitted, Reason + code));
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
                if (attempt.Frame.HasAdvanced() && CurrentReaders(attempt.Readers))
                {
                    if (attempt.Watched.Observe(attempt.World.EntityManager, attempt.Line) is { } observation)
                    {
                        attempt.Observation = observation;
                        if (observation.Verified) { Finish(attempt, "VERIFIED"); return; }
                    }
                }
                if (Stopwatch.GetTimestamp() - attempt.StartedAt >= 2 * Stopwatch.Frequency) Stop();
            }
            catch (Exception) { Stop(); }
        }

        internal void Stop()
        {
            if (active is { } attempt) Finish(attempt, "UNCONFIRMED");
        }

        private void Finish(Attempt attempt, string reason)
        {
            active = null;
            try { if (attempt.World.IsCreated) attempt.Readers.Dispose(); }
            finally
            {
                attempt.Completion.TrySetResult(new TransportLineDeleteFinished(attempt.Id, SubmissionKnowledge.Submitted,
                    Reason + reason, attempt.Observation));
            }
        }

        private static bool CurrentReaders(EntityQuery readers)
        {
            var writers = readers.GetDependency();
            if (!writers.IsCompleted) return false;
            writers.Complete();
            return true;
        }

        private static WatchedLine? Capture(EntityManager entities, Entity line)
        {
            if (!entities.TryGetBuffer<RouteWaypoint>(line, true, out var waypoints) ||
                !entities.TryGetBuffer<RouteSegment>(line, true, out var segments) ||
                (long)waypoints.Length + segments.Length > MaximumCount) return null;
            var ownedWaypoints = new HashSet<Entity>();
            var ownedSegments = new HashSet<Entity>();
            var stops = new HashSet<Entity>();
            foreach (var item in waypoints)
            {
                if (!Owned(item.m_Waypoint) || !ownedWaypoints.Add(item.m_Waypoint)) return null;
                if (entities.TryGetComponent<Connected>(item.m_Waypoint, out var connection) &&
                    NativeEntityRead.Published(entities, connection.m_Connected) && IsStop(entities, connection.m_Connected))
                    stops.Add(connection.m_Connected);
            }
            foreach (var item in segments)
                if (!Owned(item.m_Segment) || ownedWaypoints.Contains(item.m_Segment) || !ownedSegments.Add(item.m_Segment)) return null;

            var otherLinks = new Dictionary<(Entity Stop, Entity Waypoint), Entity>();
            int connections = 0;
            foreach (var stop in stops)
            {
                if (!entities.TryGetBuffer<ConnectedRoute>(stop, true, out var routes)) return null;
                if (routes.Length > MaximumCount - connections) return null;
                connections += routes.Length;
                foreach (var route in routes)
                {
                    var waypoint = route.m_Waypoint;
                    if (ownedWaypoints.Contains(waypoint)) continue;
                    var link = (stop, waypoint);
                    if (!TryRegisteredOwner(entities, stop, waypoint, out var otherLine) || otherLine == line || otherLinks.ContainsKey(link))
                        return null;
                    otherLinks.Add(link, otherLine);
                }
            }
            return new WatchedLine(ownedWaypoints, ownedSegments, stops, otherLinks);

            bool Owned(Entity child) => NativeEntityRead.Published(entities, child) &&
                entities.TryGetComponent<Owner>(child, out var owner) && owner.m_Owner == line;
        }

        private static bool TryRegisteredOwner(EntityManager entities, Entity stop, Entity waypoint, out Entity line)
        {
            line = Entity.Null;
            if (!NativeEntityRead.Published(entities, waypoint) ||
                !entities.TryGetComponent<Connected>(waypoint, out var connected) || connected.m_Connected != stop ||
                !entities.TryGetComponent<Owner>(waypoint, out var owner) || !NativeEntityRead.Published(entities, owner.m_Owner))
                return false;
            line = owner.m_Owner;
            return true;
        }

        private static bool IsStop(EntityManager entities, Entity target) => entities.HasComponent<TransportStop>(target) ||
            entities.HasComponent<WorkStop>(target) || entities.HasComponent<TaxiStand>(target);

        private sealed class WatchedLine
        {
            private readonly HashSet<Entity> waypoints, segments, stops;
            private readonly Dictionary<(Entity Stop, Entity Waypoint), Entity> otherLinks;
            private readonly HashSet<(Entity Stop, Entity Waypoint)> seen = new();

            internal WatchedLine(HashSet<Entity> waypoints, HashSet<Entity> segments, HashSet<Entity> stops,
                Dictionary<(Entity Stop, Entity Waypoint), Entity> otherLinks) =>
                (this.waypoints, this.segments, this.stops, this.otherLinks) = (waypoints, segments, stops, otherLinks);

            internal TransportLineDeleteEvidence? Observe(EntityManager entities, Entity line)
            {
                int waypointsRemaining = 0, segmentsRemaining = 0, stopsMissing = 0, lineLinks = 0, connections = 0;
                foreach (var waypoint in waypoints) if (entities.Exists(waypoint)) waypointsRemaining++;
                foreach (var segment in segments) if (entities.Exists(segment)) segmentsRemaining++;
                seen.Clear();
                foreach (var stop in stops)
                {
                    if (!NativeEntityRead.Published(entities, stop) || !IsStop(entities, stop)) { stopsMissing++; continue; }
                    if (!entities.TryGetBuffer<ConnectedRoute>(stop, true, out var routes)) return null;
                    if (routes.Length > MaximumCount - connections) return null;
                    connections += routes.Length;
                    foreach (var route in routes)
                    {
                        var waypoint = route.m_Waypoint;
                        if (waypoints.Contains(waypoint)) lineLinks++;
                        else if (otherLinks.TryGetValue((stop, waypoint), out var original) &&
                            TryRegisteredOwner(entities, stop, waypoint, out var otherLine) && otherLine == original)
                            seen.Add((stop, waypoint));
                    }
                }
                return new TransportLineDeleteEvidence(!entities.Exists(line), waypointsRemaining, segmentsRemaining,
                    stopsMissing, lineLinks, otherLinks.Count - seen.Count);
            }
        }

        private sealed class Attempt
        {
            internal Attempt(string id, WorldContextSnapshot scope, World world, GameManager manager, EndFrameBarrier barrier,
                NativeFrameProgress frame, Entity line, WatchedLine watched, EntityQuery readers) =>
                (Id, Scope, World, Manager, Barrier, Frame, Line, Watched, Readers) =
                    (id, scope, world, manager, barrier, frame, line, watched, readers);

            internal readonly string Id;
            internal readonly WorldContextSnapshot Scope;
            internal readonly World World;
            internal readonly GameManager Manager;
            internal readonly EndFrameBarrier Barrier;
            internal readonly NativeFrameProgress Frame;
            internal readonly Entity Line;
            internal readonly WatchedLine Watched;
            internal readonly EntityQuery Readers;
            internal readonly long StartedAt = Stopwatch.GetTimestamp();
            internal readonly TaskCompletionSource<TransportLineDeleteFinished> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal TransportLineDeleteEvidence? Observation;
        }
    }
}
