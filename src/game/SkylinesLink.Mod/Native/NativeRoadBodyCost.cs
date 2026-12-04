using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Entities;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using Preview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedRoadBodyCost;
using Observed = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedRoadBodyCostObserved;
using UnavailablePreview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedRoadBodyCostUnavailable;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeRoadBodyCost
    {
        internal static readonly MethodInfo? ConstructionCost = typeof(NetUtils).GetMethod(nameof(NetUtils.GetConstructionCost),
            new[] { typeof(Curve), typeof(Elevation), typeof(Elevation), typeof(PlaceableNetComposition) });

        internal static Preview Read(EntityManager entities, Entity[] path, bool priced = false)
        {
            if (!priced && (ConstructionCost == null || ConstructionCost.ReturnType != typeof(int) ||
                !DefinitionProducerPatchProbe.ObserveMethods(new[] { ConstructionCost }, true, "ROAD_BODY_COST", allowMissingHarmony: true).Qualified))
                return Unavailable("COST_PATCH_UNSUPPORTED");

            var parts = new List<long>(path.Length);
            long subtotal = 0;
            foreach (var entity in path)
            {
                var temp = entities.GetComponentData<Temp>(entity);
                if (!RoadEdgeCommands.IsEssentialNewEdge(temp)) return Unavailable("COST_SOURCE_UNAVAILABLE");
                int amount = temp.m_Cost;
                if (priced ? amount < 0 || amount != temp.m_Value : !TryReadAmount(entities, entity, out amount))
                    return Unavailable("COST_VALUE_UNCONFIRMED");
                parts.Add(amount);
                subtotal += amount;
            }
            return new Observed { Kind = "observed", Parts = parts, Subtotal = subtotal };
        }

        internal static bool HasSafeAmount(EntityManager entities, Entity entity) =>
            TryReadInput(entities, entity, out _, out _, out _, out _);

        internal static bool TryReadAmount(EntityManager entities, Entity entity, out int amount)
        {
            amount = 0;
            if (!TryReadInput(entities, entity, out var curve, out var start, out var end, out var price)) return false;
            amount = NetUtils.GetConstructionCost(curve, start, end, price);
            return amount >= 0;
        }

        private static bool TryReadInput(EntityManager entities, Entity entity, out Curve curve,
            out Elevation start, out Elevation end, out PlaceableNetComposition price)
        {
            curve = default; start = default; end = default; price = default;
            if (!entities.TryGetComponent<Composition>(entity, out var composition) ||
                !entities.TryGetComponent<PlaceableNetComposition>(composition.m_Edge, out price) ||
                !entities.TryGetComponent<Edge>(entity, out var edge) || !entities.TryGetComponent<Curve>(entity, out curve))
                return false;
            entities.TryGetComponent<Elevation>(edge.m_Start, out start);
            entities.TryGetComponent<Elevation>(edge.m_End, out end);
            return SafeAmount(curve, start, end, price);
        }

        private static bool SafeAmount(Curve curve, Elevation start, Elevation end, PlaceableNetComposition price)
        {
            if (!math.isfinite(curve.m_Length) || curve.m_Length <= 0f || curve.m_Length > 6000000f ||
                !math.all(math.isfinite(start.m_Elevation)) || !math.all(math.isfinite(end.m_Elevation)) ||
                price.m_ConstructionCost > int.MaxValue || price.m_ElevationCost > int.MaxValue) return false;
            // Use an upper bound only to guard native int arithmetic. The game rounds and prices the edge.
            float elevation = math.max(math.cmin(start.m_Elevation), math.cmin(end.m_Elevation));
            if (math.abs(elevation) > 2000000f) return false;
            double lengthUnits = Math.Max(1d, Math.Ceiling(curve.m_Length / 8f));
            double heightUnits = Math.Max(0d, Math.Ceiling(elevation / 10f));
            return lengthUnits * (price.m_ConstructionCost + heightUnits * price.m_ElevationCost) <= int.MaxValue;
        }

        internal static UnavailablePreview Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
