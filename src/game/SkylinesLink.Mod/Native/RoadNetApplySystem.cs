using System;
using Colossal.Core;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Game.Triggers;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    [DisableAutoCreation]
    public sealed partial class RoadNetApplySystem : OwnedNetApplySystem
    {
        internal const int MaximumMembers = 275;
        private EntityQuery members;
        private bool armed;
        private ConstructionApplyOutput? output;
        internal RoadApplyScope? Scope { get; private set; }
        internal bool EdgeOnly { get; set; }

        protected override void OnCreate()
        {
            Enabled = false;
            output = World.GetExistingSystemManaged<ConstructionApplyOutput>() ?? throw new InvalidOperationException("ROAD_APPLY_OUTPUT_UNAVAILABLE");
            var triggers = World.GetExistingSystemManaged<RoadApplyTriggerSink>() ?? throw new InvalidOperationException("ROAD_APPLY_TRIGGERS_UNAVAILABLE");
            members = EdgeOnly ? GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<RoadCompositionInput>(),
                    ComponentType.ReadOnly<Edge>() },
                Options = EntityQueryOptions.IncludeDisabledEntities,
            }) : GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<Temp>() },
                Any = new[] { ComponentType.ReadOnly<RoadEdgeNode>(), ComponentType.ReadOnly<RoadCompositionInput>(),
                    ComponentType.ReadOnly<RoadPreparedLane>() },
                Options = EntityQueryOptions.IncludeDisabledEntities,
            });
            BindNetApply(members, output, triggers, receiveTriggers: false);
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }

        internal string? Prepare(RoadCandidateGraph graph, bool allowOriginals)
        {
            if (output is not { PendingCount: 0 } || !MainThreadDispatcher.isMainThread ||
                Scope != null || NativeEntered || !ReferenceEquals(World, graph.World) ||
                !ReferenceEquals(World.GetExistingSystemManaged<ConstructionApplyOutput>(), output) || !HasEconomy)
                return "ROAD_APPLY_SOURCE_UNAVAILABLE";
            if (!ObserveNetApplyPatches(allowMissingHarmony: true).Qualified) return "ROAD_APPLY_NATIVE_UNQUALIFIED";
            int count = graph.Nodes.Count + graph.Edges.Count + graph.Lanes.Count;
            if (count < (graph.OwnedPointOnly ? 1 : 3) || count > MaximumMembers || members.CalculateEntityCount() != count)
                return "ROAD_APPLY_MEMBERS_CHANGED";
            if (RoadApplyScope.Inspect(EntityManager, graph, allowOriginals) is not { } scope) return "ROAD_APPLY_GRAPH_UNSUPPORTED";
            using (var actual = members.ToEntityArray(Allocator.Temp))
            {
                if (actual.Length != scope.Members.Count) return "ROAD_APPLY_MEMBERS_CHANGED";
                foreach (var member in actual)
                    if (!scope.Members.ContainsKey(member)) return "ROAD_APPLY_MEMBERS_CHANGED";
            }

            Scope = scope;
            return null;
        }

        internal string? Run(RoadCandidateGraph graph)
        {
            if (Scope is not { } scope || output is not { PendingCount: 0 } barrier || NativeEntered ||
                !ReferenceEquals(World, graph.World) || !MainThreadDispatcher.isMainThread) return "ROAD_APPLY_SOURCE_UNAVAILABLE";
            uint frame = Frame;
            if (scope.Originals != null && (!HasEconomy || !scope.CaptureRecentChanges(EntityManager, frame, Economy)))
                return "ROAD_APPLY_REFUND_UNCONFIRMED";
            RunNative();
            if (!NativeJoined || barrier.PendingCount != 1 || Frame != frame || !scope.VerifyReferences(EntityManager, graph) ||
                !scope.MatchesRecentState(EntityManager, applied: false) ||
                !NativeApplyCommands.MatchesRoad(barrier.Borrow(0), EntityManager, scope, CreatedTypes, UpdatedTypes, frame))
                return "ROAD_APPLY_COMMANDS_UNCONFIRMED";
            return null;
        }

        internal string? RunZoning(Entity staged, RoadInteriorTopology topology, CompositionFlags desired,
            NativeRoadQuote.ZoningPrice price, ConstructionPaymentSystem? payment, Func<Action, string?> authorize)
        {
            if (!EdgeOnly || Scope != null || NativeEntered || output is not { PendingCount: 0 } barrier ||
                !MainThreadDispatcher.isMainThread || !HasEconomy || !ObserveNetApplyPatches(allowMissingHarmony: true).Qualified)
                return "ROAD_APPLY_SOURCE_UNAVAILABLE";
            using var owned = members.ToEntityArray(Allocator.Temp);
            var entities = EntityManager;
            var original = topology.Road;
            var endpoints = topology.Edge;
            if (owned.Length != 1 || owned[0] != staged || !NativeEntityRead.Published(entities, original) ||
                entities.HasComponent<Updated>(original) || entities.HasComponent<Hidden>(original) ||
                entities.HasComponent<Disabled>(original) || !entities.TryGetComponent<Edge>(original, out var current) ||
                !current.Equals(endpoints) || !topology.MatchesLive(entities, requireExactOrder: true) || !topology.MatchesRoadBuffer(entities, staged) ||
                entities.HasComponent<Owner>(staged) || entities.TryGetComponent<Owner>(original, out var owner) && owner.m_Owner != Entity.Null ||
                !entities.TryGetComponent<Edge>(staged, out var proposal) ||
                !MapsEndpoint(proposal.m_Start, endpoints.m_Start) || !MapsEndpoint(proposal.m_End, endpoints.m_End) ||
                !entities.TryGetComponent<Temp>(staged, out var temp) || temp.m_Original != original ||
                temp.m_Cost != price.Amount || temp.m_Value != price.Value ||
                temp.m_Flags != (TempFlags.Upgrade | TempFlags.Parent | TempFlags.Essential))
                return "ZONING_APPLY_MEMBERS_CHANGED";
            if (price.Amount != 0 && (payment == null || Frame != price.Frame || !RecentMatches(price.Before)))
                return "ZONING_COST_CHANGED";
            string? outcome = "ZONING_WRITE_NOT_ADMITTED";
            string? refusal = authorize(() => outcome = Apply());
            return refusal ?? outcome;

            string? Apply()
            {
                uint frame = Frame;
                bool playbackStarted = false;
                try
                {
                    RunNative();
                    if (!NativeJoined || Frame != frame || barrier.PendingCount != 1)
                        return "ZONING_APPLY_COMMANDS_UNCONFIRMED";
                    if (!topology.MatchesLive(entities)) return "ZONING_APPLY_CONNECTIONS_UNCONFIRMED";
                    var commands = barrier.Borrow(0);
                    if (!NativeApplyCommands.MatchesZoning(commands, entities, staged, original, UpdatedTypes, desired, price))
                        return "ZONING_APPLY_COMMANDS_UNCONFIRMED";
                    if (payment == null) Publish();
                    else if (payment.Pay(price.Amount, VerifyPayment, write => write(), Publish, allowRefund: true) is { } paymentFailure)
                        return paymentFailure;
                    entities.TryGetComponent<Upgraded>(original, out var observed);
                    return NativeEntityRead.Published(entities, original) && entities.HasComponent<Applied>(original) &&
                        entities.HasComponent<Updated>(original) && entities.HasComponent<Deleted>(staged) &&
                        entities.GetComponentData<Edge>(original).Equals(endpoints) && observed.m_Flags.Equals(desired) &&
                        (!price.WritesRecent || RecentMatches(price.After))
                        ? null : "ZONING_APPLY_STATE_UNCONFIRMED";

                    void Publish()
                    {
                        playbackStarted = true;
                        commands.Playback(entities);
                    }

                    string? VerifyPayment(EntityQuery query) =>
                        query.CalculateEntityCount() == 1 && query.GetSingletonEntity() == staged &&
                        entities.TryGetComponent<Temp>(staged, out var paymentTemp) && paymentTemp.Equals(temp) &&
                        NativeRoadComposition.EligiblePaymentEdge(entities, staged)
                        ? null : "ZONING_APPLY_MEMBERS_CHANGED";
                }
                finally
                {
                    if (NativeJoined && !playbackStarted) topology.RestoreBeforePlayback(entities);
                }
            }

            bool RecentMatches(Recent? expected) =>
                entities.TryGetComponent<Recent>(original, out var actual)
                    ? expected is { } recent && actual.m_ModificationFrame == recent.m_ModificationFrame &&
                        actual.m_ModificationCost == recent.m_ModificationCost
                    : !expected.HasValue;

            bool MapsEndpoint(Entity candidate, Entity endpoint) => candidate != endpoint &&
                entities.TryGetComponent<Temp>(candidate, out var source) && source.m_Original == endpoint &&
                (source.m_Flags & (TempFlags.Delete | TempFlags.Replace)) == 0;
        }

        private void RunNative()
        {
            armed = true;
            try { Enabled = true; Update(); }
            finally { Enabled = false; armed = false; }
        }

        protected override void OnUpdate()
        {
            if (!armed) throw new InvalidOperationException("Unexpected road apply update.");
            // Stock reference remapping runs before command playback. Only the
            // admitted original graph can receive live buffer writes.
            EnterNetApply(run => run());
            JoinNetApply();
        }
    }

    [DisableAutoCreation]
    public sealed partial class RoadApplyTriggerSink : TriggerSystem
    {
        protected override void OnCreate() => Enabled = false;
        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }
        protected override void OnUpdate() => throw new InvalidOperationException("Road apply trigger sink must stay disabled.");
    }
}
