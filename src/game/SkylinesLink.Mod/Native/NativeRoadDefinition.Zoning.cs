using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Colossal.Entities;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using NetEdge = Game.Net.Edge;
using Course = SkylinesLink.Mod.Native.ObjectDefinitionPayload.CourseDefinition;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeRoadDefinition
    {
        private ZoningReadback? pendingZoningReadback;

        internal Task<RoadZoningFinished> SubmitZoning(string operationId, WorldContextTracker context, WorldContextSnapshot scope,
            RoadZoningTarget target, Func<RoadZoningPreflightResultV4, Action, string?> applyIfCurrent)
        {
            if (!context.AllowsWorld(target.InstanceId, target.Generation))
                return Task.FromResult(new RoadZoningFinished(operationId, SubmissionKnowledge.NotSubmitted, "SCOPE_CHANGED"));
            var world = update.World;
            if (!RoadApplyReady(world, scope))
                return Task.FromResult(new RoadZoningFinished(operationId, SubmissionKnowledge.NotSubmitted, "ROAD_APPLY_UI_OR_SAVE_BUSY"));
            if (pendingZoningReadback != null || !NativeEndFrame.Supported ||
                NativeEndFrame.OpenQueueClock(world, world.GetExistingSystemManaged<EndFrameBarrier>()) is not Stopwatch clock)
                return Task.FromResult(new RoadZoningFinished(operationId, SubmissionKnowledge.NotSubmitted, "ROAD_ZONING_READBACK_UNAVAILABLE"));
            var entity = new Entity { Index = target.EdgeIndex, Version = target.EdgeVersion };
            NativeRoadZoningPreflight.Site? site = null;
            NativeFrameProgress frame = default;
            var result = NativeRoadZoningPreflight.Capture(update, scope, entity, target.EnabledSides, 0, this, out int? settledNetAmount,
                (preview, expected, write) => RoadApplyReady(world, scope)
                    ? applyIfCurrent(preview, () => { frame = new NativeFrameProgress(clock); site = expected; write(); })
                    : "ROAD_APPLY_UI_OR_SAVE_BUSY");
            if (site != null && result is RoadZoningPreflightResultV4ZoningPreflight { NativeDefinition: { State: "prepared" } })
            {
                pendingZoningReadback = new ZoningReadback(world, scope, site, frame, operationId, target.EnabledSides, settledNetAmount);
                return pendingZoningReadback.Completion.Task;
            }
            string reason = result switch {
                RoadZoningPreflightResultV4Unavailable unavailable => unavailable.Reason,
                RoadZoningPreflightResultV4ZoningPreflight observed => observed.NativeDefinition.Reason ?? "ROAD_ZONING_PREVIEW_CHANGED",
                _ => "ROAD_ZONING_UNCONFIRMED"
            };
            return Task.FromResult(new RoadZoningFinished(operationId, site != null ? SubmissionKnowledge.Unknown : SubmissionKnowledge.NotSubmitted,
                reason, settledNetAmount: settledNetAmount));
        }

        internal void ObserveZoningReadback(WorldContextTracker? context)
        {
            if (pendingZoningReadback is not { } pending) return;
            try
            {
                if (context?.AllowsWorld(pending.Scope.InstanceId, pending.Scope.Generation) != true ||
                    !ReferenceEquals(update.World, pending.World) || !pending.World.IsCreated || NativeMenuBindings.ReadyManager(pending.Scope) == null)
                {
                    StopZoningReadback();
                    return;
                }
                if (pending.Frame.HasAdvanced())
                {
                    var observed = pending.Site.Observe(update, pending.Scope);
                    if (observed.Sides != null) pending.Observed = observed;
                    if (observed is { Cells: true, Entrances: true })
                    {
                        FinishZoningReadback(pending, "ROAD_ZONING_APPLIED", observed);
                        return;
                    }
                }
                if (Stopwatch.GetTimestamp() - pending.StartedAt >= 2 * Stopwatch.Frequency)
                {
                    string reason = pending.Observed.Cells ? "ROAD_ZONING_ENTRANCES_UNCONFIRMED" : "ROAD_ZONING_CELLS_UNCONFIRMED";
                    FinishZoningReadback(pending, reason, pending.Observed);
                }
            }
            catch (Exception) { StopZoningReadback(); }
        }

        internal void StopZoningReadback()
        {
            if (pendingZoningReadback is { } pending)
                FinishZoningReadback(pending, "ROAD_ZONING_READBACK_UNCONFIRMED", (pending.SubmittedSides, false, false));
        }

        private void FinishZoningReadback(ZoningReadback pending, string reason, (string? Sides, bool Cells, bool Entrances) observed)
        {
            pendingZoningReadback = null;
            pending.Completion.TrySetResult(new RoadZoningFinished(pending.OperationId, SubmissionKnowledge.Submitted,
                reason, observed.Sides, observed.Cells, observed.Entrances, pending.SettledNetAmount));
        }

        private sealed class ZoningReadback
        {
            internal readonly World World;
            internal readonly WorldContextSnapshot Scope;
            internal readonly NativeRoadZoningPreflight.Site Site;
            internal readonly NativeFrameProgress Frame;
            internal readonly string OperationId, SubmittedSides;
            internal readonly int? SettledNetAmount;
            internal readonly long StartedAt = Stopwatch.GetTimestamp();
            internal readonly TaskCompletionSource<RoadZoningFinished> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal (string? Sides, bool Cells, bool Entrances) Observed;

            internal ZoningReadback(World world, WorldContextSnapshot scope, NativeRoadZoningPreflight.Site site, NativeFrameProgress frame,
                string operationId, string submittedSides, int? settledNetAmount)
            {
                (World, Scope, Site, Frame, OperationId, SubmittedSides) = (world, scope, site, frame, operationId, submittedSides);
                SettledNetAmount = settledNetAmount;
                Observed = (submittedSides, false, false);
            }
        }

        internal string? CheckZoningUpgrade(WorldContextSnapshot scope, RoadInteriorTopology topology, Entity asset,
            CompositionFlags current, CompositionFlags desired, BinaryWriter evidence, out int? netAmount, out int? settledNetAmount,
            Func<Action, string?>? authorize)
        {
            netAmount = null;
            settledNetAmount = null;
            if (retained != null || retainedSplit != null || retainedZoning != null) return "RESOURCE_RELEASE_UNCONFIRMED";
            if (!NativeConstructionBuild.RoadDefinitions) return "SDK_UNSUPPORTED";
            var world = update.World;
            var manager = NativeMenuBindings.ReadyManager(scope);
            if (manager == null || world is not { IsCreated: true } ||
                !ReferenceEquals(world.GetExistingSystemManaged<Game.UpdateSystem>(), update) ||
                world.GetExistingSystemManaged<RoadDefinitionReader>() != null) return "SOURCE_UNAVAILABLE";

            string? reason;
            try
            {
                var reader = AttachReader(world);
                reason = "SOURCE_UNAVAILABLE";
                Course definition = default;
                if (reader != null)
                    reason = reader.RunZoningUpgrade(topology.Road, topology.Edge, asset, current, desired, evidence, out definition);
                if (reason == null)
                {
                    retainedZoning = new NativeRoadNodes(world);
                    reason = retainedZoning.ReadZoning(definition, topology, IsCurrent, out netAmount, authorize);
                }
            }
            catch (InvalidOperationException error) when (error.Message == RoadReferenceBuffers.RestoreUnconfirmed)
            { reason = RoadReferenceBuffers.RestoreUnconfirmed; }
            catch (Exception) { reason = retainedZoning == null ? "ZONING_DEFINITION_UNCONFIRMED" : "ZONING_CANDIDATE_UNCONFIRMED"; }
            finally
            {
                settledNetAmount = retainedZoning?.ZoningSettledNetAmount;
                Release();
            }
            if (retained != null || retainedZoning != null) return "RESOURCE_RELEASE_UNCONFIRMED";
            return IsCurrent() ? reason : "SCOPE_CHANGED";

            bool IsCurrent() => world.IsCreated && ReferenceEquals(update.World, world) &&
                ReferenceEquals(NativeMenuBindings.ReadyManager(scope), manager);
        }
    }

    public sealed partial class RoadDefinitionReader
    {
        private const int MaximumZoningEndpointLinks = 64;
        private const int MaximumZoningReplacements = 32;

        internal string? RunZoningUpgrade(Entity road, NetEdge edge, Entity asset, CompositionFlags current, CompositionFlags desired,
            BinaryWriter evidence, out Course definition)
        {
            Course captured = default;
            var issue = RunCapture(() => ReadZoningUpgrade(road, edge, asset, current, desired, evidence, out captured), "SOURCE_UNAVAILABLE");
            definition = issue == null ? captured : default;
            return issue;
        }

        private string? ReadZoningUpgrade(Entity road, NetEdge edge, Entity asset, CompositionFlags current, CompositionFlags desired,
            BinaryWriter evidence, out Course definition)
        {
            definition = default;
            var job = new NetToolSystem.CreateDefinitionsJob {
                m_Mode = NetToolSystem.Mode.Replace,
                m_EdgeData = GetComponentLookup<NetEdge>(true),
                m_CurveData = GetComponentLookup<Curve>(true),
                m_UpgradedData = GetComponentLookup<Upgraded>(true),
                m_FixedData = GetComponentLookup<Fixed>(true),
                m_OwnerData = GetComponentLookup<Owner>(true),
                m_TransformData = GetComponentLookup<Game.Objects.Transform>(true),
                m_PrefabRefData = GetComponentLookup<PrefabRef>(true),
                m_ConnectedEdges = GetBufferLookup<ConnectedEdge>(true),
                m_SubReplacements = GetBufferLookup<SubReplacement>(true),
                m_PrefabSubObjects = GetBufferLookup<SubObject>(true)
            };
            if (!Dependency.IsCompleted) return "SOURCE_BUSY";
            Dependency.Complete();
            var entities = EntityManager;
            if (!NativeEntityRead.Published(entities, road) || entities.HasComponent<Updated>(road) ||
                !job.m_EdgeData.TryGetComponent(road, out var actual) || !actual.Equals(edge) ||
                !job.m_PrefabRefData.TryGetComponent(road, out var prefab) || prefab.m_Prefab != asset ||
                !NativePlacementAssets.IsRegisteredEntity(entities, asset) ||
                job.m_OwnerData.TryGetComponent(road, out var owner) && owner.m_Owner != Entity.Null ||
                entities.HasComponent<Game.Tools.EditorContainer>(road)) return "ROAD_SOURCE_CHANGED_OR_OWNED";
            if (!job.m_CurveData.TryGetComponent(road, out var curve) || curve.m_Length <= 0f)
                return "ROAD_CURVE_UNAVAILABLE";
            if (!job.m_ConnectedEdges.TryGetBuffer(edge.m_Start, out var startLinks) ||
                !job.m_ConnectedEdges.TryGetBuffer(edge.m_End, out var endLinks)) return "ROAD_ENDPOINTS_UNCONFIRMED";
            if (startLinks.Length > MaximumZoningEndpointLinks || endLinks.Length > MaximumZoningEndpointLinks)
                return "WORK_LIMIT";
            if (!NativeRoadTurnScope.HasUniqueConnection(entities, road, edge.m_Start, edge.m_End) ||
                !NativeRoadTurnScope.HasUniqueConnection(entities, road, edge.m_End, edge.m_Start))
                return "ROAD_ENDPOINTS_UNCONFIRMED";
            job.m_UpgradedData.TryGetComponent(road, out var existing);
            if (current != existing.m_Flags || !TryZoningUpgradeState(current, desired, out var change))
                return "ROAD_UPGRADES_CHANGED";
            if (job.m_SubReplacements.TryGetBuffer(road, out var sourceReplacements) && sourceReplacements.Length > MaximumZoningReplacements)
                return "WORK_LIMIT";
            var replacements = sourceReplacements.IsCreated && sourceReplacements.Length != 0
                ? new SubReplacement[sourceReplacements.Length] : Array.Empty<SubReplacement>();
            for (int i = 0; i < replacements.Length; i++) replacements[i] = sourceReplacements[i];

            if (!DefinitionProducerPatchProbe.Observe(allowMissingHarmony: true).Qualified) return "PATCH_UNSUPPORTED";
            using var points = new NativeList<ControlPoint>(3, Allocator.Temp);
            using var upgrades = new NativeList<NetToolSystem.UpgradeState>(1, Allocator.Temp);
            using var commands = new EntityCommandBuffer(Allocator.Temp);
            points.Add(new ControlPoint { m_OriginalEntity = road });
            points.Add(new ControlPoint { m_OriginalEntity = edge.m_Start, m_Position = curve.m_Bezier.a });
            points.Add(new ControlPoint { m_OriginalEntity = edge.m_End, m_Position = curve.m_Bezier.d });
            upgrades.Add(change);
            // This upgrade has no course objects of its own. The native job
            // obtains the original road asset from the selected edge.
            job.m_ControlPoints = points;
            job.m_UpgradeStates = upgrades;
            job.m_CommandBuffer = commands;
            job.Execute();

            int fixedIndex = job.m_FixedData.TryGetComponent(road, out var fixedPart) ? fixedPart.m_Index : -1;
            definition = NativeDefinitionCommands.RequireRoadZoningUpgrade(commands, road, asset, edge, curve.m_Bezier, fixedIndex, desired, replacements);
            RoadZoningEvidence.WriteDefinition(evidence, curve, fixedIndex, current, desired, replacements);
            RoadZoningEvidence.WriteConnections(evidence, startLinks);
            RoadZoningEvidence.WriteConnections(evidence, endLinks);
            return null;
        }

        internal static bool TryZoningUpgradeState(CompositionFlags current, CompositionFlags desired, out NetToolSystem.UpgradeState change)
        {
            change = default;
            const CompositionFlags.Side zoning = CompositionFlags.Side.ZonesDisabled;
            if (current == desired || current.m_General != desired.m_General ||
                ((current.m_Left ^ desired.m_Left) & ~zoning) != 0 || ((current.m_Right ^ desired.m_Right) & ~zoning) != 0) return false;
            change = new NetToolSystem.UpgradeState {
                m_IsUpgrading = true, m_OldFlags = current,
                m_AddFlags = desired & ~current, m_RemoveFlags = current & ~desired
            };
            return true;
        }
    }
}
