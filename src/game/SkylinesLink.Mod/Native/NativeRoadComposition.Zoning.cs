using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeRoadComposition
    {
        internal int? ZoningSettledNetAmount => payment?.SettledNetAmount;

        internal string? PrepareZoning(RoadEdgeCommands.Draft draft, Entity[] nodes, RoadInteriorTopology topology,
            Func<bool> isCurrent, out int? netAmount, Func<Action, string?>? authorize)
        {
            netAmount = null;
            var entities = world.EntityManager;
            var road = topology.Road;
            var source = topology.Edge;
            if (!isCurrent() || world.GetExistingSystemManaged<CityConfigurationSystem>() is not { } city)
                return "ZONING_COMPOSITION_SOURCE_UNAVAILABLE";

            var start = draft.Edge!.Value.m_Start;
            var end = draft.Edge.Value.m_End;
            var startTemp = entities.GetComponentData<Temp>(start);
            var endTemp = entities.GetComponentData<Temp>(end);
            if (startTemp.m_Original != source.m_Start || endTemp.m_Original != source.m_End ||
                !entities.TryGetComponent<Composition>(road, out var before))
                return "ZONING_COMPOSITION_SOURCE_UNAVAILABLE";

            // The original endpoints already matched their native proposals.
            // Isolate their adjacency for selection, then restore the read-only
            // Temp references used by stock ApplyNet to address the live edge.
            var startPreview = startTemp;
            var endPreview = endTemp;
            startPreview.m_Flags &= ~(TempFlags.Upgrade | TempFlags.Parent);
            endPreview.m_Flags &= ~(TempFlags.Upgrade | TempFlags.Parent);
            entities.SetComponentData(start, startPreview);
            entities.SetComponentData(end, endPreview);
            var drafts = new List<RoadEdgeCommands.Draft>(1) { draft };
            var originals = new Dictionary<Entity, Entity>(2) { [source.m_Start] = start, [source.m_End] = end };
            if (!AdmitGraph(entities, drafts, nodes, Array.Empty<Entity>(), originals, out var boundary))
                return "ZONING_COMPOSITION_GRAPH_UNSUPPORTED";
            if (Begin(isCurrent) is { } beginFailure) return beginFailure;
            // Selection and cost use the endpoints. The interior nodes remain
            // live read-only sources until the guarded stock apply.
            StageGraph(entities, drafts, nodes, isCurrent, Array.Empty<Entity>(), includeInterior: false);
            if (boundary.Count != 0) InstallBoundary(entities, drafts, originals, boundary, splitsExistingEdge: false);
            var staged = edges![0];
            var desired = (draft.Upgrade ?? default).m_Flags;
            if (!isCurrent() || Select(city) != null || !entities.TryGetComponent<Composition>(staged, out var after) ||
                (entities.GetComponentData<Temp>(staged).m_Flags & TempFlags.Cancel) != 0 ||
                !ZoningCompositionCompatible(entities, before, after, desired))
                return "ZONING_COMPOSITION_UNCONFIRMED";
            if (NativeRoadQuote.ReadZoningPrice(world, road, staged, out netAmount, out var price) is { } priceFailure)
                return priceFailure;
            if (price.Amount != 0 && (!NativeConstructionBuild.ToolPayment ||
                authorize == null && !ToolPaymentPatchProbe.Observe(allowMissingHarmony: true).Qualified))
                return "ZONING_SETTLEMENT_UNAVAILABLE";
            if (!isCurrent()) return "SCOPE_CHANGED";
            if (authorize == null) return null;

            var priced = entities.GetComponentData<Temp>(staged);
            priced.m_Cost = price.Amount;
            priced.m_Value = price.Value;
            entities.SetComponentData(staged, priced);
            entities.SetComponentData(start, startTemp);
            entities.SetComponentData(end, endTemp);
            topology.CopyTo(entities.AddBuffer<ConnectedNode>(staged));
            if (entities.TryGetBuffer<SubReplacement>(road, true, out _))
            {
                entities.AddBuffer<SubReplacement>(staged);
                entities.GetBuffer<SubReplacement>(staged).CopyFrom(entities.GetBuffer<SubReplacement>(road, true));
            }
            Copy<Game.Common.Native>();
            Copy<Road>();
            Copy<LandValue>();
            Copy<TramTrack>();
            Copy<Game.Net.Pollution>();
            Copy<NetCustomColorVariation>();

            if (OpenApply(edgeOnly: true) is { } openFailure) return openFailure;
            if (price.Amount != 0 && !OpenPayment()) return "ROAD_PAYMENT_NOT_READY";
            return isCurrent() ? netApply!.RunZoning(staged, topology, desired, price, payment, authorize) : "SCOPE_CHANGED";

            void Copy<T>() where T : unmanaged, IComponentData
            {
                if (entities.TryGetComponent<T>(road, out var value)) entities.AddComponentData(staged, value);
            }
        }

        private static bool ZoningCompositionCompatible(EntityManager entities, Composition before, Composition after, CompositionFlags desired)
        {
            return SameWidthAndOtherFlags(before.m_Edge, after.m_Edge, edge: true) &&
                SameWidthAndOtherFlags(before.m_StartNode, after.m_StartNode, edge: false) &&
                SameWidthAndOtherFlags(before.m_EndNode, after.m_EndNode, edge: false);

            bool SameWidthAndOtherFlags(Entity oldComposition, Entity newComposition, bool edge)
            {
                if (!entities.TryGetComponent<NetCompositionData>(oldComposition, out var oldData) ||
                    !entities.TryGetComponent<NetCompositionData>(newComposition, out var newData) ||
                    !ValidWidth(newData.m_Width, !edge) || oldData.m_Width != newData.m_Width) return false;
                return ZoningCompositionFlagsMatch(oldData.m_Flags, newData.m_Flags, desired, edge) &&
                    (oldComposition == newComposition ||
                        SameRows<NetCompositionObject>(oldComposition, newComposition, ZoningObjectsMatch) &&
                        SameRows<NetCompositionLane>(oldComposition, newComposition, ZoningLanesMatch));
            }

            bool SameRows<T>(Entity original, Entity candidate, Func<T, T, bool> matches) where T : unmanaged, IBufferElementData
            {
                bool hasBefore = entities.TryGetBuffer<T>(original, true, out var beforeRows);
                bool hasAfter = entities.TryGetBuffer<T>(candidate, true, out var afterRows);
                if (hasBefore != hasAfter) return false;
                if (!hasBefore) return true;
                if (beforeRows.Length != afterRows.Length || beforeRows.Length > 256) return false;
                for (int i = 0; i < beforeRows.Length; i++) if (!matches(beforeRows[i], afterRows[i])) return false;
                return true;
            }
        }

        internal static bool ZoningObjectsMatch(NetCompositionObject before, NetCompositionObject after) =>
            before.m_Prefab == after.m_Prefab && before.m_Position.Equals(after.m_Position) &&
            before.m_Offset.Equals(after.m_Offset) && before.m_Rotation.Equals(after.m_Rotation) &&
            before.m_Flags == after.m_Flags && before.m_SpacingIgnore == after.m_SpacingIgnore &&
            before.m_UseCurveRotation.Equals(after.m_UseCurveRotation) && before.m_CurveOffsetRange.Equals(after.m_CurveOffsetRange) &&
            before.m_Probability == after.m_Probability && before.m_Spacing == after.m_Spacing &&
            before.m_AvoidSpacing == after.m_AvoidSpacing && before.m_MinLength == after.m_MinLength;

        internal static bool ZoningLanesMatch(NetCompositionLane before, NetCompositionLane after) =>
            before.m_Lane == after.m_Lane && before.m_Position.Equals(after.m_Position) &&
            before.m_Flags == after.m_Flags && before.m_Carriageway == after.m_Carriageway &&
            before.m_Group == after.m_Group && before.m_Index == after.m_Index;

        internal static bool ZoningCompositionFlagsMatch(CompositionFlags before, CompositionFlags after, CompositionFlags desired, bool edge)
        {
            const CompositionFlags.Side zones = CompositionFlags.Side.ZonesDisabled;
            if (edge && ((after.m_Left & zones) != (desired.m_Left & zones) ||
                (after.m_Right & zones) != (desired.m_Right & zones))) return false;
            return before.m_General == after.m_General && (before.m_Left & ~zones) == (after.m_Left & ~zones) &&
                (before.m_Right & ~zones) == (after.m_Right & ~zones);
        }
    }
}
