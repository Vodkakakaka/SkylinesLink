using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Pathfind;
using Game.Routes;
using Game.Tools;
using Game.UI;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Entry = SkylinesLink.Contracts.TransportLineListResultV2TransportLinesEntriesItem;
using PrefabRef = Game.Prefabs.PrefabRef;
using PrefabSystem = Game.Prefabs.PrefabSystem;
using RouteData = Game.Prefabs.RouteData;
using TransportLineData = Game.Prefabs.TransportLineData;
using TransportLinePrefab = Game.Prefabs.TransportLinePrefab;
using TransportType = Game.Prefabs.TransportType;
using TransportConfiguration = Game.Prefabs.UITransportConfigurationPrefab;
using TransportConfigurationData = Game.Prefabs.UITransportConfigurationData;
using UnlockSystem = Game.Prefabs.UnlockSystem;
using WaypointEntry = SkylinesLink.Contracts.TransportLineWaypointsResultV2TransportLineWaypointsEntriesItem;
using SegmentEntry = SkylinesLink.Contracts.TransportLineSegmentsResultTransportLineSegmentsEntriesItem;
using PathEntry = SkylinesLink.Contracts.TransportSegmentPathResultTransportSegmentPathEntriesItem;
using StopEntry = SkylinesLink.Contracts.TransportStopLinesResultV3TransportStopLinesEntriesItem;
using ModeEntry = SkylinesLink.Contracts.TransportLineModesResultV2TransportLineModesEntriesItem;
using ModeAsset = SkylinesLink.Contracts.TransportLineModesResultV2TransportLineModesEntriesItemLineAssetsItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeTransportLines
    {
        internal static TransportLineListResultV2 Capture(World world, EntityReadQuery request, uint frame)
        {
            var entities = world.EntityManager;
            // The same published line components used by TransportationOverviewUISystem.
            using var directory = entities.CreateEntityQuery(ComponentType.ReadOnly<Route>(), ComponentType.ReadOnly<TransportLine>(),
                ComponentType.ReadOnly<RouteWaypoint>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<TransportLineData>(),
                ComponentType.ReadOnly<RouteNumber>(), ComponentType.ReadOnly<RouteSegment>(), ComponentType.ReadOnly<RouteVehicle>(),
                ComponentType.ReadOnly<Game.Routes.Color>());
            var directoryWriters = directory.GetDependency();
            var factWriters = facts.GetDependency();
            if (!directoryWriters.IsCompleted || !factWriters.IsCompleted) return Unavailable("SOURCE_BUSY");
            directoryWriters.Complete();
            factWriters.Complete();

            int offset = request.PageOffset;
            int total = directory.CalculateEntityCount();
            if (offset > total) return Unavailable("TRANSPORT_LINE_WINDOW_CHANGED");
            int length = Math.Min(EntityReadBroker.WindowSize, total - offset);
            var names = world.GetExistingSystemManaged<NameSystem>();
            var entries = NativeEntityRead.ReadPage(entities, directory, offset, length,
                (line, slot) => ReadLine(entities, names, line, slot));
            return new TransportLineListResultV2TransportLines {
                Kind = "transportLines", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                SimulationFrame = frame, Offset = offset, TotalSlots = total,
                NextOffset = offset + length < total ? offset + length : (long?)null, Entries = entries
            };
        }

        private static Entry ReadLine(EntityManager entities, NameSystem? names, Entity line, int slot)
        {
            var route = entities.GetComponentData<Route>(line);
            var service = ReadService(route);
            var prefab = entities.GetComponentData<PrefabRef>(line).m_Prefab;
            TransportLineData data = default;
            bool hasMode = NativeEntityRead.Published(entities, prefab) &&
                entities.TryGetComponent<TransportLineData>(prefab, out data);
            bool hasColor = entities.TryGetComponent<Game.Routes.Color>(line, out var color);
            var rgba = color.m_Color;
            return new Entry {
                Slot = slot, Line = new() { Index = line.Index, Version = line.Version },
                NativeLabel = names == null ? null : NativeTextFact.Read(() => names.GetRenderedLabelName(line), 128).Value,
                Number = entities.TryGetComponent<RouteNumber>(line, out var number) && number.m_Number >= 0 ? number.m_Number : (long?)null,
                Mode = hasMode ? ModeName(data.m_TransportType) : null, Passenger = hasMode ? data.m_PassengerTransport : (bool?)null,
                Cargo = hasMode ? data.m_CargoTransport : (bool?)null,
                Active = service.Active,
                Visible = !entities.HasComponent<HiddenRoute>(line),
                Schedule = service.Schedule,
                Color = hasColor ? new() { Red = rgba.r, Green = rgba.g, Blue = rgba.b, Alpha = rgba.a } : null,
                WaypointSlots = entities.GetBuffer<RouteWaypoint>(line, true).Length,
                SegmentSlots = entities.TryGetBuffer<RouteSegment>(line, true, out var segments) ? segments.Length : (long?)null,
                RegisteredVehicleSlots = entities.TryGetBuffer<RouteVehicle>(line, true, out var vehicles) ? vehicles.Length : (long?)null
            };
        }

        internal static TransportLineWaypointsResultV2 CaptureWaypoints(EntityManager entities, Entity line, EntityReadQuery request, uint frame)
        {
            if (!IsTransportLine(entities, line))
                return WaypointsUnavailable("NOT_TRANSPORT_LINE");
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<RouteWaypoint>(),
                ComponentType.ReadOnly<Waypoint>(), ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<Connected>(), ComponentType.ReadOnly<Position>(), ComponentType.ReadOnly<RouteLane>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return WaypointsUnavailable("SOURCE_BUSY");
            writers.Complete();
            if (!entities.TryGetBuffer<RouteWaypoint>(line, true, out var waypoints))
                return WaypointsUnavailable("MISSING_ROUTE_WAYPOINTS");

            int offset = request.PageOffset;
            if (offset > waypoints.Length) return WaypointsUnavailable("TRANSPORT_WAYPOINT_WINDOW_CHANGED");
            int end = offset + Math.Min(EntityReadBroker.WindowSize, waypoints.Length - offset);
            var entries = new List<WaypointEntry>(end - offset);
            for (int slot = offset; slot < end; slot++)
                entries.Add(ReadWaypoint(entities, line, waypoints[slot].m_Waypoint, slot));
            return new TransportLineWaypointsResultV2TransportLineWaypoints {
                Kind = "transportLineWaypoints", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                Line = new() { Index = line.Index, Version = line.Version }, SimulationFrame = frame,
                Offset = offset, TotalSlots = waypoints.Length, NextOffset = end < waypoints.Length ? end : (long?)null, Entries = entries
            };
        }

        private static WaypointEntry ReadWaypoint(EntityManager entities, Entity line, Entity waypoint, int slot)
        {
            var entry = new WaypointEntry { Slot = slot, ConnectionKind = "unresolved" };
            if (!IsWaypoint(entities, line, waypoint, slot)) return entry;

            entry.Waypoint = new() { Index = waypoint.Index, Version = waypoint.Version };
            if (entities.TryGetComponent<Position>(waypoint, out var position) &&
                math.all(math.isfinite(position.m_Position)) && math.all(math.abs(position.m_Position) <= 2000000))
                entry.Position = new() { position.m_Position.x, position.m_Position.y, position.m_Position.z };
            if (entities.TryGetComponent<RouteLane>(waypoint, out var lanes))
            {
                // SetupPathfind leaves the first waypoint on EndLane and
                // arrives at the next waypoint on StartLane.
                if (UsableLane(entities, lanes.m_StartLane, lanes.m_StartCurvePos))
                    entry.IncomingLane = new() { Lane = new() { Index = lanes.m_StartLane.Index, Version = lanes.m_StartLane.Version },
                        CurvePosition = lanes.m_StartCurvePos };
                if (UsableLane(entities, lanes.m_EndLane, lanes.m_EndCurvePos))
                    entry.OutgoingLane = new() { Lane = new() { Index = lanes.m_EndLane.Index, Version = lanes.m_EndLane.Version },
                        CurvePosition = lanes.m_EndCurvePos };
            }

            if (!entities.TryGetComponent<Connected>(waypoint, out var connection)) return entry;
            var target = connection.m_Connected;
            if (target == Entity.Null) entry.ConnectionKind = "notConnected";
            else if (NativeEntityRead.Published(entities, target))
            {
                entry.ConnectedEntity = new() { Index = target.Index, Version = target.Version };
                entry.ConnectionKind = entities.HasComponent<TransportStop>(target) ? "transportStop" :
                    entities.HasComponent<WorkStop>(target) ? "workStop" :
                    entities.HasComponent<TaxiStand>(target) ? "taxiStand" : "other";
            }
            return entry;
        }

        private static bool UsableLane(EntityManager entities, Entity lane, float position) =>
            position is >= 0f and <= 1f && NativeEntityRead.Published(entities, lane);

        internal static TransportLineSegmentsResult CaptureSegments(EntityManager entities, Entity line, EntityReadQuery request, uint frame)
        {
            if (!IsTransportLine(entities, line))
                return SegmentsUnavailable("NOT_TRANSPORT_LINE");
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<RouteSegment>(), ComponentType.ReadOnly<RouteWaypoint>(),
                ComponentType.ReadOnly<Segment>(), ComponentType.ReadOnly<Waypoint>(), ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<Position>(), ComponentType.ReadOnly<PathTargets>(),
                ComponentType.ReadOnly<PathInformation>(), ComponentType.ReadOnly<PathElement>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return SegmentsUnavailable("SOURCE_BUSY");
            writers.Complete();
            if (!entities.TryGetBuffer<RouteSegment>(line, true, out var segments))
                return SegmentsUnavailable("MISSING_ROUTE_SEGMENTS");
            entities.TryGetBuffer<RouteWaypoint>(line, true, out var waypoints);

            int offset = request.PageOffset;
            if (offset > segments.Length) return SegmentsUnavailable("TRANSPORT_SEGMENT_WINDOW_CHANGED");
            int end = offset + Math.Min(EntityReadBroker.WindowSize, segments.Length - offset);
            var entries = new List<SegmentEntry>(end - offset);
            for (int slot = offset; slot < end; slot++)
                entries.Add(ReadSegment(entities, line, segments[slot].m_Segment, waypoints, slot));
            return new TransportLineSegmentsResultTransportLineSegments {
                Kind = "transportLineSegments", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                Line = new() { Index = line.Index, Version = line.Version }, SimulationFrame = frame,
                Offset = offset, TotalSlots = segments.Length, NextOffset = end < segments.Length ? end : (long?)null, Entries = entries
            };
        }

        private static SegmentEntry ReadSegment(EntityManager entities, Entity line, Entity segment,
            DynamicBuffer<RouteWaypoint> waypoints, int slot)
        {
            var entry = new SegmentEntry { Slot = slot, PathState = "unresolved" };
            if (!OwnedBy(entities, line, segment) || !entities.TryGetComponent<Segment>(segment, out var nativeSegment) ||
                nativeSegment.m_Index != slot) return entry;

            entry.Segment = new() { Index = segment.Index, Version = segment.Version };
            var (start, end) = ReadSegmentEndpoints(entities, line, waypoints, slot);
            if (start != Entity.Null) entry.StartWaypoint = new() { Index = start.Index, Version = start.Version };
            if (end != Entity.Null) entry.EndWaypoint = new() { Index = end.Index, Version = end.Version };

            if (entities.TryGetBuffer<PathElement>(segment, true, out var path)) entry.PathSlots = path.Length;
            (entry.PathState, entry.PathFlags) = ReadPathState(entities, segment, start, end, entry.PathSlots);
            return entry;
        }

        internal static TransportSegmentPathResult CaptureSegmentPath(EntityManager entities, Entity segment,
            EntityReadQuery request, uint frame)
        {
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<Segment>(), ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<RouteSegment>(), ComponentType.ReadOnly<RouteWaypoint>(), ComponentType.ReadOnly<Waypoint>(),
                ComponentType.ReadOnly<Position>(), ComponentType.ReadOnly<PathTargets>(),
                ComponentType.ReadOnly<PathInformation>(), ComponentType.ReadOnly<PathElement>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return PathUnavailable("SOURCE_BUSY");
            writers.Complete();
            if (!entities.TryGetComponent<Segment>(segment, out var data) ||
                !entities.TryGetComponent<Owner>(segment, out var owner) || !NativeEntityRead.Published(entities, owner.m_Owner) ||
                !IsTransportLine(entities, owner.m_Owner))
                return PathUnavailable("NOT_TRANSPORT_SEGMENT");
            var line = owner.m_Owner;
            if (!entities.TryGetBuffer<RouteSegment>(line, true, out var segments) ||
                (uint)data.m_Index >= (uint)segments.Length || segments[data.m_Index].m_Segment != segment)
                return PathUnavailable("TRANSPORT_SEGMENT_REGISTRATION_CHANGED");
            if (!entities.TryGetBuffer<PathElement>(segment, true, out var path))
                return PathUnavailable("MISSING_PATH_BUFFER");

            entities.TryGetBuffer<RouteWaypoint>(line, true, out var waypoints);
            var (start, destination) = ReadSegmentEndpoints(entities, line, waypoints, data.m_Index);
            var (state, flags) = ReadPathState(entities, segment, start, destination, path.Length);
            string revision = ReadPathRevision(entities, line, segment, state, flags);
            if (request.PageRevision != null && request.PageRevision != revision)
                return PathUnavailable("TRANSPORT_PATH_CHANGED");

            int offset = request.PageOffset;
            if (offset > 0 && offset >= path.Length) return PathUnavailable("TRANSPORT_PATH_WINDOW_CHANGED");
            int end = offset + Math.Min(EntityReadBroker.WindowSize, path.Length - offset);
            var entries = new List<PathEntry>(end - offset);
            for (int slot = offset; slot < end; slot++)
                entries.Add(ReadPathElement(entities, path[slot], slot));
            return new TransportSegmentPathResultTransportSegmentPath {
                Kind = "transportSegmentPath", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                Segment = new() { Index = segment.Index, Version = segment.Version },
                Line = new() { Index = line.Index, Version = line.Version }, SimulationFrame = frame,
                PathState = state, PathFlags = flags, PathRevision = revision, Offset = offset, TotalSlots = path.Length,
                NextOffset = end < path.Length ? end : (long?)null, Entries = entries
            };
        }

        private static string ReadPathRevision(EntityManager entities, Entity line, Entity segment, string state, long? flags)
        {
            var chunk = entities.GetChunk(segment);
            var path = entities.GetBufferTypeHandle<PathElement>(isReadOnly: true);
            var information = entities.GetComponentTypeHandle<PathInformation>(isReadOnly: true);
            // ECS versions are conservative. A write on the chunk can invalidate
            // the cursor without scanning or retaining the original path.
            uint stateBits = state switch { "available" => 1u, "empty" => 2u, "pending" => 3u, "failed" => 4u, "stale" => 5u, _ => 0u };
            uint observedState = (stateBits << 17) | (uint)(flags ?? 65536);
            return FormattableString.Invariant(
                $"{line.Index:x8}{line.Version:x8}{segment.Index:x8}{segment.Version:x8}{chunk.SequenceNumber:x16}{chunk.GetOrderVersion():x8}{chunk.GetChangeVersion(ref path):x8}{chunk.GetChangeVersion(ref information):x8}{observedState:x8}");
        }

        private static PathEntry ReadPathElement(EntityManager entities, PathElement element, int slot)
        {
            var target = element.m_Target;
            var delta = element.m_TargetDelta;
            var entry = new PathEntry {
                Slot = slot, Flags = (ushort)element.m_Flags, TargetKind = "unresolved",
                TargetDelta = math.all(math.isfinite(delta)) && math.all(math.abs(delta) <= 2000000)
                    ? new() { delta.x, delta.y } : null
            };
            if (NativeEntityRead.Published(entities, target))
            {
                entry.Target = new() { Index = target.Index, Version = target.Version };
                entry.TargetKind = entities.HasComponent<Game.Net.Lane>(target) ? "lane" : "entity";
            }
            return entry;
        }

        private static (Entity Start, Entity End) ReadSegmentEndpoints(EntityManager entities, Entity line,
            DynamicBuffer<RouteWaypoint> waypoints, int slot)
        {
            if (!waypoints.IsCreated || (uint)slot >= (uint)waypoints.Length) return default;
            int next = slot + 1 == waypoints.Length ? 0 : slot + 1;
            Entity start = waypoints[slot].m_Waypoint, end = waypoints[next].m_Waypoint;
            return (IsWaypoint(entities, line, start, slot) ? start : Entity.Null,
                IsWaypoint(entities, line, end, next) ? end : Entity.Null);
        }

        internal static float? ReadCurrentDuration(EntityManager entities, Entity line, Entity segment,
            DynamicBuffer<RouteWaypoint> waypoints, int slot)
        {
            if (!OwnedBy(entities, line, segment) || !entities.TryGetComponent<Segment>(segment, out var data) ||
                data.m_Index != slot || !entities.TryGetComponent<PathInformation>(segment, out var path) ||
                (path.m_State & (PathFlags.Pending | PathFlags.Scheduled | PathFlags.Failed |
                    PathFlags.Obsolete | PathFlags.CachedObsolete | PathFlags.DivertObsolete)) != 0 ||
                !math.isfinite(path.m_Duration) || path.m_Duration < 0f)
                return null;
            var (start, end) = ReadSegmentEndpoints(entities, line, waypoints, slot);
            return ReadyEndpointsMatch(entities, segment, start, end) == true ? path.m_Duration : (float?)null;
        }

        private static (string State, long? Flags) ReadPathState(EntityManager entities, Entity segment,
            Entity start, Entity end, long? count)
        {
            if (!entities.TryGetComponent<PathInformation>(segment, out var information)) return ("unresolved", null);
            PathFlags flags = information.m_State;
            if ((flags & (PathFlags.Pending | PathFlags.Scheduled)) != 0) return ("pending", (ushort)flags);
            if ((flags & (PathFlags.Obsolete | PathFlags.CachedObsolete | PathFlags.DivertObsolete)) != 0) return ("stale", (ushort)flags);

            bool? current = ReadyEndpointsMatch(entities, segment, start, end);
            string state = current == false ? "stale" :
                (flags & PathFlags.Failed) != 0 ? "failed" :
                count == 0 ? "empty" : count > 0 && current == true ? "available" : "unresolved";
            return (state, (ushort)flags);
        }

        private static bool? ReadyEndpointsMatch(EntityManager entities, Entity segment, Entity start, Entity end)
        {
            if (start == Entity.Null || end == Entity.Null ||
                !entities.TryGetComponent<PathTargets>(segment, out var targets) ||
                !entities.TryGetComponent<Position>(start, out var from) || !entities.TryGetComponent<Position>(end, out var to))
                return null;

            // RouteToolSystem.GetPathfindCompleted compares each ready position with a one-meter tolerance.
            float startDistance = math.distancesq(targets.m_ReadyStartPosition, from.m_Position);
            float endDistance = math.distancesq(targets.m_ReadyEndPosition, to.m_Position);
            if (!math.isfinite(startDistance) || !math.isfinite(endDistance)) return null;
            return startDistance < 1f && endDistance < 1f;
        }

        internal static TransportStopLinesResultV3 CaptureStopLines(EntityManager entities, Entity stop, EntityReadQuery request, uint frame)
        {
            if (!entities.HasComponent<TransportStop>(stop) && !entities.HasComponent<WorkStop>(stop) &&
                !entities.HasComponent<TaxiStand>(stop))
                return StopLinesUnavailable("NOT_TRANSPORT_STOP");
            using var facts = entities.CreateEntityQuery(ComponentType.ReadOnly<ConnectedRoute>(), ComponentType.ReadOnly<Connected>(),
                ComponentType.ReadOnly<RouteWaypoint>(), ComponentType.ReadOnly<Waypoint>(), ComponentType.ReadOnly<Owner>());
            var writers = facts.GetDependency();
            if (!writers.IsCompleted) return StopLinesUnavailable("SOURCE_BUSY");
            writers.Complete();
            if (!entities.TryGetBuffer<ConnectedRoute>(stop, true, out var routes))
                return StopLinesUnavailable("MISSING_STOP_ROUTE_REGISTRATION");

            int offset = request.PageOffset;
            if (offset > routes.Length) return StopLinesUnavailable("TRANSPORT_STOP_WINDOW_CHANGED");
            int end = offset + Math.Min(EntityReadBroker.WindowSize, routes.Length - offset);
            var entries = new List<StopEntry>(end - offset);
            for (int slot = offset; slot < end; slot++)
                entries.Add(ReadStopLine(entities, stop, routes[slot].m_Waypoint, slot));
            return new TransportStopLinesResultV3TransportStopLines {
                Kind = "transportStopLines", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                Stop = new() { Index = stop.Index, Version = stop.Version }, SimulationFrame = frame,
                Offset = offset, TotalSlots = routes.Length, NextOffset = end < routes.Length ? end : (long?)null,
                Access = NativeTransportStops.ReadAccess(entities, stop),
                Boarding = NativeTransportStops.ReadBoarding(entities, stop), Entries = entries
            };
        }

        private static StopEntry ReadStopLine(EntityManager entities, Entity stop, Entity waypoint, int slot)
        {
            if (!NativeEntityRead.Published(entities, waypoint) ||
                !entities.TryGetComponent<Waypoint>(waypoint, out var data) ||
                !entities.TryGetComponent<Owner>(waypoint, out var owner))
                return new StopEntry { Slot = slot, Reason = "WAYPOINT_UNCONFIRMED" };
            if (!entities.TryGetComponent<Connected>(waypoint, out var connected) || connected.m_Connected != stop)
                return new StopEntry { Slot = slot, Reason = "STOP_ASSOCIATION_CHANGED" };
            var line = owner.m_Owner;
            if (!NativeEntityRead.Published(entities, line) || !IsTransportLine(entities, line))
                return new StopEntry { Slot = slot, Reason = "TRANSPORT_LINE_UNCONFIRMED" };
            if (!entities.TryGetBuffer<RouteWaypoint>(line, true, out var waypoints) ||
                (uint)data.m_Index >= (uint)waypoints.Length || waypoints[data.m_Index].m_Waypoint != waypoint)
                return new StopEntry { Slot = slot, Reason = "LINE_REGISTRATION_CHANGED" };
            return new StopEntry {
                Slot = slot, Line = new() { Index = line.Index, Version = line.Version },
                Waypoint = new() { Index = waypoint.Index, Version = waypoint.Version }, WaypointSlot = data.m_Index
            };
        }

        internal static TransportLineModesResultV2 CaptureModes(World world, EntityReadQuery request, uint frame)
        {
            var entities = world.EntityManager;
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs)
                return ModesUnavailable("TRANSPORT_CONFIGURATION_UNAVAILABLE");
            var config = ReadConfiguration(entities, prefabs);
            if (config == null)
                return ModesUnavailable("TRANSPORT_CONFIGURATION_UNAVAILABLE");
            var passenger = config.m_PassengerLineTypes;
            var cargo = config.m_CargoLineTypes;
            if (passenger == null || cargo == null) return ModesUnavailable("TRANSPORT_CONFIGURATION_UNAVAILABLE");

            int offset = request.PageOffset, total = checked(passenger.Length + cargo.Length);
            if (offset > total) return ModesUnavailable("TRANSPORT_MODE_WINDOW_CHANGED");
            int end = offset + Math.Min(EntityReadBroker.WindowSize, total - offset);
            var entries = new List<ModeEntry>(end - offset);
            if (offset < end)
            {
                // Read the registered directory once. Only materialize assets for the modes on this page.
                const int assetLimit = 4, modeCount = (int)TransportType.Count;
                int assetOffset = request.LineAssetOffset;
                var assets = new List<ModeAsset>?[2 * modeCount];
                var totals = new int[assets.Length];
                var groups = new int[end - offset];
                var unlocks = world.GetExistingSystemManaged<UnlockSystem>();
                for (int slot = offset; slot < end; slot++)
                {
                    bool isPassenger = slot < passenger.Length;
                    var item = isPassenger ? passenger[slot] : cargo[slot - passenger.Length];
                    var mode = item?.m_Type ?? TransportType.None;
                    var unlock = item?.m_Unlockable;
                    bool? locked = unlocks != null && unlock != null &&
                        prefabs.TryGetEntity(unlock, out var unlockable) && NativeEntityRead.Published(entities, unlockable)
                        ? unlocks.IsLocked(unlock) : (bool?)null;
                    int group = KnownMode(mode) ? (int)mode + (isPassenger ? 0 : modeCount) : -1;
                    groups[slot - offset] = group;
                    entries.Add(new ModeEntry {
                        Slot = slot, Mode = ModeName(mode), Service = isPassenger ? "passenger" : "cargo", Locked = locked,
                        LineAssets = group < 0 ? new() : assets[group] ??= new(assetLimit)
                    });
                }

                using var directory = entities.CreateEntityQuery(ComponentType.ReadOnly<TransportLineData>(),
                    ComponentType.ReadOnly<RouteData>());
                var writers = directory.GetDependency();
                if (!writers.IsCompleted) return ModesUnavailable("SOURCE_BUSY");
                writers.Complete();
                using var candidates = directory.ToEntityArray(Allocator.Temp);
                foreach (var entity in candidates)
                {
                    if (!NativeEntityRead.Published(entities, entity) ||
                        !prefabs.TryGetPrefab<TransportLinePrefab>(entity, out var prefab) || prefab == null || !KnownMode(prefab.m_TransportType))
                        continue;
                    var route = entities.GetComponentData<RouteData>(entity);
                    if (route.m_Type != RouteType.TransportLine) continue;

                    int mode = (int)prefab.m_TransportType;
                    ModeAsset? asset = null;
                    if (prefab.m_PassengerTransport) AddAsset(mode, entity, prefab, route.m_SnapDistance, ref asset);
                    if (prefab.m_CargoTransport) AddAsset(mode + modeCount, entity, prefab, route.m_SnapDistance, ref asset);
                }
                for (int index = 0; index < entries.Count; index++)
                {
                    int group = groups[index];
                    if (group < 0) continue;
                    entries[index].LineAssetCount = totals[group];
                    entries[index].RegisteredLinePrefab = totals[group] > 0;
                }

                void AddAsset(int group, Entity entity, TransportLinePrefab prefab, float snap, ref ModeAsset? asset)
                {
                    if (assets[group] is not { } matched) return;
                    if (totals[group]++ < assetOffset || matched.Count == assetLimit) return;
                    asset ??= new ModeAsset {
                        Index = entity.Index, Version = entity.Version, NativeId = NativePlacementAssets.ReadNativeId(prefabs, prefab),
                        Locked = entities.HasEnabledComponent<Game.Prefabs.Locked>(entity),
                        SnapDistance = math.isfinite(snap) && snap is >= 0 and <= 1000000 ? snap : (double?)null
                    };
                    matched.Add(asset);
                }
            }
            return new TransportLineModesResultV2TransportLineModes {
                Kind = "transportLineModes", Scope = new() { InstanceId = request.InstanceId, Generation = request.Generation },
                SimulationFrame = frame, Offset = offset, TotalSlots = total, NextOffset = end < total ? end : (long?)null,
                LineAssetOffset = request.LineAssetOffset, Entries = entries
            };
        }

        private static bool KnownMode(TransportType mode) => mode is >= TransportType.Bus and < TransportType.Count;
        internal static string? ModeName(TransportType mode) => KnownMode(mode) ? Enum.GetName(typeof(TransportType), mode) : null;

        internal static TransportConfiguration? ReadConfiguration(EntityManager entities, PrefabSystem prefabs)
        {
            using var configuration = entities.CreateEntityQuery(ComponentType.ReadOnly<TransportConfigurationData>());
            return prefabs.TryGetSingletonPrefab<TransportConfiguration>(configuration, out var config) ? config : null;
        }

        internal static (bool Active, string Schedule) ReadService(Route route) =>
            (!RouteUtils.CheckOption(route, RouteOption.Inactive),
                RouteUtils.CheckOption(route, RouteOption.Day) ? "day" :
                RouteUtils.CheckOption(route, RouteOption.Night) ? "night" : "dayAndNight");

        internal static bool IsTransportLine(EntityManager entities, Entity line) =>
            entities.HasComponent<Route>(line) && entities.HasComponent<TransportLine>(line);

        private static bool IsWaypoint(EntityManager entities, Entity line, Entity waypoint, int slot) =>
            OwnedBy(entities, line, waypoint) &&
            entities.TryGetComponent<Waypoint>(waypoint, out var nativeWaypoint) && nativeWaypoint.m_Index == slot;

        private static bool OwnedBy(EntityManager entities, Entity line, Entity child) =>
            NativeEntityRead.Published(entities, child) && entities.TryGetComponent<Owner>(child, out var owner) && owner.m_Owner == line;

        internal static TransportLineListResultV2Unavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
        internal static TransportLineWaypointsResultV2Unavailable WaypointsUnavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
        internal static TransportLineSegmentsResultUnavailable SegmentsUnavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
        internal static TransportSegmentPathResultUnavailable PathUnavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
        internal static TransportStopLinesResultV3Unavailable StopLinesUnavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
        internal static TransportLineModesResultV2Unavailable ModesUnavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
