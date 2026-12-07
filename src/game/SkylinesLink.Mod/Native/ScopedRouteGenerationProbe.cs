#if SKYLINESLINK_INTEGRATION_PROBE
using System;
using System.Collections.Generic;
using System.Reflection;
using Game.Common;
using Game.Pathfind;
using Game.Prefabs;
using Game.Routes;
using Game.Tools;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Mathematics;
using RouteColor = Game.Routes.Color;

namespace SkylinesLink.Mod.Native
{
    // The native systems and their barriers are registered only in the owned
    // scratch World. The fixture never reads a prefab or an entity from the city.
    internal static class ScopedRouteGenerationProbe
    {
        public struct Output : IBufferElementData { public Entity Value; }
        public struct ApplyMember : IComponentData { }
        private delegate ref UnsafeList<EntityCommandBuffer> PendingBuffers(EntityCommandBufferSystem owner);

        internal static JObject Run(World world)
        {
            var abi = NativeDefinitionCommands.Abi.ForRouteOutputPlayback();
            var getter = typeof(EntityCommandBufferSystem).GetProperty("PendingBuffers",
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)?.GetGetMethod(true);
            if (getter == null) throw Failure();
            var pending = (PendingBuffers)Delegate.CreateDelegate(typeof(PendingBuffers), getter);
            EntityManager entities = world.EntityManager;

            Entity unrelated = entities.CreateEntity();
            entities.AddComponentData(unrelated, default(Route));
            var differentColor = new RouteColor(new UnityEngine.Color32(11, 22, 33, 44));
            entities.AddComponentData(unrelated, differentColor);
            Entity collector = entities.CreateEntity();
            entities.AddBuffer<Output>(collector);

            Entity prefab = entities.CreateEntity();
            var route = Archetype(entities, ComponentType.ReadWrite<Route>(), ComponentType.ReadWrite<RouteColor>(),
                ComponentType.ReadWrite<TransportLine>(), ComponentType.ReadWrite<PrefabRef>(),
                ComponentType.ReadWrite<RouteWaypoint>(), ComponentType.ReadWrite<RouteSegment>(), ComponentType.ReadWrite<Updated>());
            var freeStop = Archetype(entities, ComponentType.ReadWrite<Waypoint>(), ComponentType.ReadWrite<Position>(),
                ComponentType.ReadWrite<Owner>(), ComponentType.ReadWrite<PrefabRef>(), ComponentType.ReadWrite<Updated>());
            var linkedStop = Archetype(entities, ComponentType.ReadWrite<Waypoint>(), ComponentType.ReadWrite<Position>(),
                ComponentType.ReadWrite<Owner>(), ComponentType.ReadWrite<PrefabRef>(), ComponentType.ReadWrite<Connected>(), ComponentType.ReadWrite<Updated>());
            var segment = Archetype(entities, ComponentType.ReadWrite<Segment>(), ComponentType.ReadWrite<PrefabRef>(), ComponentType.ReadWrite<Owner>(),
                ComponentType.ReadWrite<PathTargets>(), ComponentType.ReadWrite<PathInformation>(),
                ComponentType.ReadWrite<PathElement>(), ComponentType.ReadWrite<Updated>());
            var color = new UnityEngine.Color32(240, 128, 32, 255);
            entities.AddComponentData(prefab, new RouteData {
                m_RouteArchetype = route, m_WaypointArchetype = freeStop, m_ConnectedArchetype = linkedStop,
                m_SegmentArchetype = segment, m_Type = RouteType.TransportLine, m_Color = color
            });
            entities.AddComponentData(prefab, new TransportLineData { m_TransportType = TransportType.Bus, m_PassengerTransport = true });
            Entity origin = entities.CreateEntity();
            Entity terminal = entities.CreateEntity();
            entities.AddComponentData(origin, default(Game.Routes.TransportStop));
            entities.AddComponentData(terminal, default(Game.Routes.TransportStop));

            Entity definition = entities.CreateEntity();
            entities.AddComponentData(definition, new CreationDefinition { m_Prefab = prefab });
            entities.AddComponentData(definition, default(Updated));
            var points = entities.AddBuffer<WaypointDefinition>(definition);
            var first = new WaypointDefinition { m_Position = new float3(128, 0, 144), m_Connection = origin };
            var second = new WaypointDefinition { m_Position = new float3(176, 0, 144), m_Connection = terminal };
            points.Add(first); points.Add(second); points.Add(first);

            var waypoints = world.GetOrCreateSystemManaged<RouteProbeWaypoints>();
            var routes = world.GetOrCreateSystemManaged<RouteProbeRoutes>();
            var waypointBarrier = world.GetExistingSystemManaged<ModificationBarrier1>() ?? throw Failure();
            var routeBarrier = world.GetExistingSystemManaged<ModificationBarrier2>() ?? throw Failure();
            waypoints.RunOnce();
            CaptureAndPlay(waypointBarrier, 2, 2, 0);
            routes.RunOnce();
            CaptureAndPlay(routeBarrier, 0, 0, 1);

            var owned = entities.GetBuffer<Output>(collector, true);
            if (owned.Length != 5) throw Failure();
            var members = new Entity[owned.Length];
            for (int i = 0; i < members.Length; i++) members[i] = owned[i].Value;
            Entity created = members[4];
            if (created.Index <= 0 || created == unrelated || !entities.HasComponent<Temp>(created) ||
                entities.GetComponentData<Temp>(created).m_Original != Entity.Null ||
                (entities.GetComponentData<Route>(created).m_Flags & RouteFlags.Complete) == 0 ||
                entities.GetComponentData<PrefabRef>(created).m_Prefab != prefab ||
                !entities.GetComponentData<RouteColor>(created).m_Color.Equals(color))
                throw Failure();
            var stops = entities.GetBuffer<RouteWaypoint>(created, true);
            var segments = entities.GetBuffer<RouteSegment>(created, true);
            if (stops.Length != 2 || segments.Length != 2 || stops[0].m_Waypoint == stops[1].m_Waypoint ||
                segments[0].m_Segment == segments[1].m_Segment ||
                !entities.GetComponentData<RouteColor>(unrelated).m_Color.Equals(differentColor.m_Color) ||
                entities.HasComponent<Temp>(unrelated))
                throw Failure();
            for (int slot = 0; slot < 2; slot++)
            {
                Entity stop = stops[slot].m_Waypoint, edge = segments[slot].m_Segment;
                if (!ContainsOutput(stop) || !ContainsOutput(edge) ||
                    entities.GetComponentData<Waypoint>(stop).m_Index != slot ||
                    entities.GetComponentData<Segment>(edge).m_Index != slot ||
                    entities.GetComponentData<Connected>(stop).m_Connected != (slot == 0 ? origin : terminal))
                    throw Failure();
            }
            Entity firstWaypoint = stops[0].m_Waypoint;
            ApplyCapturedMembers();
            VerifyPublishedReads();
            return new JObject { ["waypoints"] = 2, ["segments"] = 2, ["closedLoop"] = true,
                ["deferredRootFixed"] = true, ["scopedApplyVerified"] = true, ["unrelatedRoutePreserved"] = true,
                ["nativeReferencesVerified"] = true, ["colorReadVerified"] = true, ["seededLaneReadVerified"] = true,
                ["seededPathRefreshVerified"] = true };

            void CaptureAndPlay(EntityCommandBufferSystem barrier, int waypointCount, int segmentCount, int routeCount)
            {
                if (!ReferenceEquals(barrier.World, world)) throw Failure();
                ref var buffers = ref pending(barrier);
                if (buffers.Length != 1 || !buffers[0].IsCreated) throw Failure();
                var buffer = buffers[0];
                var records = (Array)abi.Commands.GetValue(abi.Constructor.Invoke(new object[] { buffer }))!;
                if (records.Length == 0 || records.Length > 96) throw Failure();
                var seen = new HashSet<Entity>();
                foreach (object record in records)
                {
                    if (record.GetType() != abi.Component ||
                        Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(record)!) != "SetComponent")
                        continue;
                    var type = TypeManager.GetType((TypeIndex)abi.Value(record, "ComponentTypeIndex", typeof(TypeIndex)));
                    if (type == typeof(Waypoint)) waypointCount--;
                    else if (type == typeof(Segment)) segmentCount--;
                    else if (type == typeof(Route)) routeCount--;
                    else continue;
                    var deferred = (Entity)abi.Value(record, "Entity", typeof(Entity));
                    if (abi.Int(record, "BatchCount") != 1 || deferred.Index >= 0 || !seen.Add(deferred)) throw Failure();
                }
                if (waypointCount != 0 || segmentCount != 0 || routeCount != 0) throw Failure();
                foreach (var deferred in seen) buffer.AppendToBuffer(collector, new Output { Value = deferred });
                buffer.Playback(entities);
                // The scratch World's barrier remains the ECB disposer.
            }

            bool ContainsOutput(Entity entity) => Array.IndexOf(members, entity, 0, 4) >= 0;

            void VerifyPublishedReads()
            {
                var references = world.GetOrCreateSystemManaged<RouteProbeReferences>();
                references.RunOnce();
                for (int i = 0; i < 4; i++)
                    if (entities.GetComponentData<Owner>(members[i]).m_Owner != created) throw Failure();
                foreach (var entity in members) entities.RemoveComponent<Disabled>(entity);
                var tracker = new WorldContextTracker("owned-route-fixture");
                if (!tracker.ObserveReady(tracker.EnterLoading())) throw Failure();
                var scope = tracker.Read();
                var broker = new EntityReadBroker(tracker);
                try
                {
                    using var lineLease = broker.Capture(new TransportLineListQuery {
                        Scope = new() { InstanceId = scope.InstanceId, Generation = "1" }, LineOffset = 0
                    });
                    if (!broker.TryClaim(out var lineWork)) throw Failure();
                    var result = NativeTransportLines.Capture(world, lineWork!.Query, 1);
                    broker.Complete(lineWork, new EntityReadCapture(scope, result));
                    if (!broker.WhenIdle.Wait(TimeSpan.FromSeconds(1)) || result is not TransportLineListResultV2TransportLines {
                        Entries: { Count: 1 } entries
                    } || entries[0].Line.Index != created.Index || entries[0].Line.Version != created.Version ||
                        entries[0].Color is not { Red: 240, Green: 128, Blue: 32, Alpha: 255 })
                        throw Failure();

                    // Seed lane fields to verify direction in the read
                    // contract. This fixture has no native lane graph or path.
                    Entity incoming = entities.CreateEntity(), outgoing = entities.CreateEntity();
                    entities.AddComponentData(incoming, default(Game.Net.Lane));
                    entities.AddComponentData(outgoing, default(Game.Net.Lane));
                    entities.AddComponentData(firstWaypoint, new RouteLane {
                        m_StartLane = incoming, m_EndLane = outgoing, m_StartCurvePos = 0f, m_EndCurvePos = 1f
                    });
                    using var points = broker.Capture(new TransportLineWaypointsQuery {
                        Scope = new() { InstanceId = scope.InstanceId, Generation = "1" },
                        Line = new() { Index = created.Index, Version = created.Version }, WaypointOffset = 0
                    });
                    if (!broker.TryClaim(out var pointWork)) throw Failure();
                    var observed = NativeTransportLines.CaptureWaypoints(entities, created, pointWork!.Query, 1);
                    broker.Complete(pointWork, new EntityReadCapture(scope, observed));
                    if (!broker.WhenIdle.Wait(TimeSpan.FromSeconds(1)) || observed is not
                        TransportLineWaypointsResultV2TransportLineWaypoints { Entries: { Count: 2 } passes } ||
                        passes[0].IncomingLane is not { CurvePosition: 0 } firstLane || firstLane.Lane.Index != incoming.Index ||
                        passes[0].OutgoingLane is not { CurvePosition: 1 } lastLane || lastLane.Lane.Index != outgoing.Index ||
                        passes[1].IncomingLane != null || passes[1].OutgoingLane != null)
                        throw Failure();

                    // Preserve the old path while moving its endpoint, as happens between the native updates.
                    Entity segment = entities.GetBuffer<RouteSegment>(created, true)[0].m_Segment;
                    Entity destination = entities.GetBuffer<RouteWaypoint>(created, true)[1].m_Waypoint;
                    var from = entities.GetComponentData<Position>(firstWaypoint);
                    var to = entities.GetComponentData<Position>(destination);
                    entities.SetComponentData(segment, new PathTargets {
                        m_ReadyStartPosition = from.m_Position, m_ReadyEndPosition = to.m_Position
                    });
                    entities.SetComponentData(segment, new PathInformation { m_State = PathFlags.Updated });
                    var path = entities.GetBuffer<PathElement>(segment);
                    for (int i = 0; i <= EntityReadBroker.WindowSize; i++)
                        path.Add(new PathElement { m_Target = outgoing, m_TargetDelta = new float2(0, 1) });
                    if (ReadPath(null) is not TransportSegmentPathResultTransportSegmentPath { PathState: "available", NextOffset: long next } first ||
                        next != EntityReadBroker.WindowSize || first.Entries.Count != EntityReadBroker.WindowSize ||
                        first.Entries[0].Target?.Index != outgoing.Index)
                        throw Failure();
                    var continuation = new TransportSegmentPathQueryPage { Offset = next, PathRevision = first.PathRevision };
                    if (ReadPath(continuation) is not TransportSegmentPathResultTransportSegmentPath { NextOffset: null } last ||
                        last.PathRevision != first.PathRevision || last.Entries.Count != 1 || last.Entries[0].Slot != next)
                        throw Failure();
                    to.m_Position.x += 1;
                    entities.SetComponentData(destination, to);
                    if (ReadPath(continuation) is not TransportSegmentPathResultUnavailable { Reason: "TRANSPORT_PATH_CHANGED" } ||
                        ReadPath(null) is not TransportSegmentPathResultTransportSegmentPath { PathState: "stale" } updated ||
                        updated.PathRevision == first.PathRevision)
                        throw Failure();
                    using var segmentPage = broker.Capture(new TransportLineSegmentsQuery {
                        Scope = new() { InstanceId = scope.InstanceId, Generation = "1" },
                        Line = new() { Index = created.Index, Version = created.Version }, SegmentOffset = 0
                    });
                    if (!broker.TryClaim(out var segmentWork)) throw Failure();
                    var observedSegments = NativeTransportLines.CaptureSegments(entities, created, segmentWork!.Query, 3);
                    broker.Complete(segmentWork, new EntityReadCapture(scope, observedSegments));
                    if (!broker.WhenIdle.Wait(TimeSpan.FromSeconds(1)) ||
                        observedSegments is not TransportLineSegmentsResultTransportLineSegments { Entries: { Count: 2 } observedEntries } ||
                        observedEntries[0] is not { PathState: "stale", PathFlags: (long)PathFlags.Updated, PathSlots: EntityReadBroker.WindowSize + 1 })
                        throw Failure();

                    TransportSegmentPathResult ReadPath(TransportSegmentPathQueryPage? page)
                    {
                        using var pathPage = broker.Capture(new TransportSegmentPathQuery {
                            Scope = new() { InstanceId = scope.InstanceId, Generation = "1" },
                            Segment = new() { Index = segment.Index, Version = segment.Version }, Page = page
                        });
                        if (!broker.TryClaim(out var pathWork)) throw Failure();
                        var observedPath = NativeTransportLines.CaptureSegmentPath(entities, segment, pathWork!.Query, 2);
                        broker.Complete(pathWork, new EntityReadCapture(scope, observedPath));
                        if (!broker.WhenIdle.Wait(TimeSpan.FromSeconds(1))) throw Failure();
                        return observedPath;
                    }
                }
                finally { broker.Stop(); }
            }

            void ApplyCapturedMembers()
            {
                entities.AddComponentData(unrelated, new Temp(Entity.Null, TempFlags.Create));
                foreach (Entity entity in members)
                {
                    if (!entities.HasComponent<Temp>(entity)) throw Failure();
                    entities.AddComponent<ApplyMember>(entity);
                    entities.AddComponent<Disabled>(entity);
                }

                var apply = world.GetOrCreateSystemManaged<RouteProbeApply>();
                var barrier = world.GetExistingSystemManaged<ToolOutputBarrier>() ?? throw Failure();
                apply.RunOnce(members.Length);
                ref var buffers = ref pending(barrier);
                if (buffers.Length != 1 || !buffers[0].IsCreated) throw Failure();
                buffers[0].Playback(entities);
                foreach (var entity in members)
                {
                    if (!entities.HasComponent<Applied>(entity) || entities.HasComponent<Temp>(entity) ||
                        !entities.HasComponent<Disabled>(entity)) throw Failure();
                }
                if (!entities.HasComponent<Temp>(unrelated) || entities.HasComponent<Applied>(unrelated) ||
                    !entities.GetComponentData<RouteColor>(unrelated).m_Color.Equals(differentColor.m_Color))
                    throw Failure();
            }
        }

        internal static EntityArchetype Archetype(EntityManager entities, params ComponentType[] components)
        {
            var method = typeof(EntityManager).GetMethod(nameof(EntityManager.CreateArchetype),
                new[] { typeof(ComponentType[]) });
            if (method?.ReturnType != typeof(EntityArchetype)) throw Failure();
            return (EntityArchetype)method.Invoke(entities, new object[] { components })!;
        }

        private static InvalidOperationException Failure() => new("ROUTE_GENERATION_FIXTURE_UNCONFIRMED");
    }

    [DisableAutoCreation]
    public sealed partial class RouteProbeWaypoints : GenerateWaypointsSystem
    {
        internal void RunOnce() { Update(); Dependency.Complete(); }
    }

    [DisableAutoCreation]
    public sealed partial class RouteProbeRoutes : GenerateRoutesSystem
    {
        internal void RunOnce() { Update(); Dependency.Complete(); }
    }

    [DisableAutoCreation]
    public sealed partial class RouteProbeReferences : ReferencesSystem
    {
        private EntityQuery owned;

        protected override void OnCreate()
        {
            owned = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Route>(), ComponentType.ReadOnly<RouteWaypoint>(),
                    ComponentType.ReadOnly<RouteSegment>(), ComponentType.ReadOnly<Created>(),
                    ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<ScopedRouteGenerationProbe.ApplyMember>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
            var field = typeof(ReferencesSystem).GetField("m_RouteQuery",
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (field == null || field.FieldType != typeof(EntityQuery) || field.IsInitOnly)
                throw new InvalidOperationException("ROUTE_REFERENCES_FIXTURE_ABI_CHANGED");
            field.SetValue(this, owned);
            RequireForUpdate(owned);
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }

        internal void RunOnce()
        {
            if (owned.CalculateEntityCount() != 1 || !ShouldRunSystem())
                throw new InvalidOperationException("ROUTE_REFERENCES_FIXTURE_MEMBERSHIP_CHANGED");
            Update();
            Dependency.Complete();
        }
    }

    [DisableAutoCreation]
    public sealed partial class RouteProbeApply : ApplyRoutesSystem
    {
        private EntityQuery owned;

        protected override void OnCreate()
        {
            owned = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Disabled>(),
                    ComponentType.ReadOnly<ScopedRouteGenerationProbe.ApplyMember>() },
                Any = new[] { ComponentType.ReadOnly<Route>(), ComponentType.ReadOnly<Waypoint>(), ComponentType.ReadOnly<Segment>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
            Bind("m_TempQuery", owned);
            Bind("m_ToolOutputBarrier", World.GetOrCreateSystemManaged<ToolOutputBarrier>());
            Bind("m_PathTargetEventArchetype", ScopedRouteGenerationProbe.Archetype(EntityManager,
                ComponentType.ReadWrite<Event>(), ComponentType.ReadWrite<PathTargetMoved>()));
            Bind("m_AppliedTypes", new ComponentTypeSet(ComponentType.ReadWrite<Applied>(), ComponentType.ReadWrite<Created>(),
                ComponentType.ReadWrite<Updated>()));
            RequireForUpdate(owned);
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }

        internal void RunOnce(int count)
        {
            if (owned.CalculateEntityCount() != count || !ShouldRunSystem())
                throw new InvalidOperationException("ROUTE_APPLY_FIXTURE_MEMBERSHIP_CHANGED");
            Update();
            Dependency.Complete();
        }

        private void Bind<T>(string name, T value)
        {
            var field = typeof(ApplyRoutesSystem).GetField(name,
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (field == null || field.FieldType != typeof(T) || field.IsInitOnly)
                throw new InvalidOperationException("ROUTE_APPLY_FIXTURE_ABI_CHANGED");
            field.SetValue(this, value);
        }
    }
}
#endif
