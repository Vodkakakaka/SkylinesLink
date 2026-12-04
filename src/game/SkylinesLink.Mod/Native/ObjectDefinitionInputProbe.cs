#if SKYLINESLINK_INTEGRATION_PROBE
using System;
using System.Collections.Generic;
using Colossal.Core;
using Colossal.Entities;
using Game.City;
using Game.Common;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    // Development input inspection only. The caller must freshly establish Ready
    // and recheck its loading scope afterwards. This does not establish placement
    // eligibility, a preview price, or permission to run any native producer.
    internal static class ObjectDefinitionInputProbe
    {
        private const int MaxRoots = 128;

        internal enum Purpose { Medical, Transformer, WaterTower, WindPower }

        internal sealed class Result
        {
            // Borrowed source reference for this main-thread call chain only.
            // Never retain it across a loading boundary, await, or worker handoff.
            internal readonly World? Source;
            internal readonly Purpose Purpose;
            internal readonly Entity Root;
            internal readonly int RootCount;
            internal readonly bool Complete;
            internal readonly string? FailureCode;
            internal readonly IReadOnlyList<CandidateStatistics> Candidates;
            internal Result(World? source, Purpose purpose, Entity root, int count, bool complete, string? failure, List<CandidateStatistics> candidates)
            { Source = source; Purpose = purpose; Root = root; RootCount = count; Complete = complete; FailureCode = failure; Candidates = candidates.AsReadOnly(); }
        }

        internal sealed class CandidateStatistics
        {
            internal readonly Purpose Purpose;
            internal readonly int RootIndex, RootVersion, LotWidth, LotDepth;
            internal readonly int? PatientCapacity;
            // Purpose-specific native values, not a shared capacity or a claim
            // about actual supply. Their UI unit conversions remain unverified.
            internal readonly int? WaterSourceTypesRaw, WaterCapacityRaw, WindNominalProductionRaw, BasePowerPlantProductionRaw;
            internal readonly float? WaterPurificationRaw, WindMaximumWindRaw;
            internal readonly uint RootConstructionCost;
            // Complete also covers an explicit root-filter rejection; only
            // InspectedReferencesComplete states that the child graph was inspected.
            internal readonly bool Eligible, Complete, InspectedReferencesComplete;
            internal readonly string? FailureCode;
            // Source metadata counts per distinct physical prefab, not counts
            // of eventual instances; subobjects are deferred to later systems.
            internal readonly int UniquePrefabs, BufferEntries, SubObjects, SubNets, SubAreas, AreaSourceNodes;
            internal readonly int Placeholders, Requirements, ReferenceLeaves, MaximumDepth, MaximumNetNodeIndex;
            internal readonly int RootSubNetCount, RootSubAreaCount, CommandUpperBound, AreaOutputNodeUpperBound;
            internal readonly int DeferredContentReferences;
            internal CandidateStatistics(Candidate value)
            {
                Purpose = value.Purpose; RootIndex = value.Root.Index; RootVersion = value.Root.Version;
                PatientCapacity = value.Patients; LotWidth = value.Lot.x; LotDepth = value.Lot.y;
                WaterSourceTypesRaw = value.WaterTypes; WaterCapacityRaw = value.WaterCapacity; WaterPurificationRaw = value.WaterPurification;
                WindNominalProductionRaw = value.WindProduction; WindMaximumWindRaw = value.MaximumWind;
                BasePowerPlantProductionRaw = value.BasePowerProduction;
                RootConstructionCost = value.Cost; Eligible = value.Eligible; Complete = value.Complete;
                InspectedReferencesComplete = value.GraphComplete; FailureCode = value.Failure;
                var graph = value.Graph;
                UniquePrefabs = graph.UniquePrefabs; BufferEntries = graph.Entries; SubObjects = graph.Objects;
                SubNets = graph.Nets; SubAreas = graph.Areas; AreaSourceNodes = graph.Nodes;
                Placeholders = graph.Placeholders; Requirements = graph.Requirements; ReferenceLeaves = graph.Leaves;
                MaximumDepth = graph.Depth; MaximumNetNodeIndex = graph.MaximumNetIndex;
                RootSubNetCount = graph.RootNets; RootSubAreaCount = graph.RootAreas;
                CommandUpperBound = graph.CommandUpperBound;
                AreaOutputNodeUpperBound = graph.RootOutputNodes; DeferredContentReferences = graph.DeferredContent;
            }
        }

        internal sealed class Candidate
        {
            internal Entity Root;
            internal Purpose Purpose;
            internal uint Cost;
            internal int? Patients, WaterTypes, WaterCapacity, WindProduction, BasePowerProduction;
            internal float? WaterPurification, MaximumWind;
            internal int2 Lot;
            internal bool Eligible, GraphComplete, Complete = true;
            internal string? Failure;
            internal NativeBuildingDefinitionGraph.Facts Graph = new NativeBuildingDefinitionGraph.Facts();
        }

        internal static Result Select(World source, PrefabSystem prefabs, CityConfigurationSystem configuration,
            Purpose purpose = Purpose.Medical)
        {
            var reports = new List<CandidateStatistics>();
            if (!MainThreadDispatcher.isMainThread || source == null || !source.IsCreated || prefabs == null || configuration == null
                || prefabs.World != source || configuration.World != source)
                return new Result(source, purpose, Entity.Null, 0, false, "SOURCE_CONTEXT_UNAVAILABLE", reports);
            ComponentType[]? rootComponents = RootComponents(purpose);
            if (rootComponents == null) return new Result(source, purpose, Entity.Null, 0, false, "PURPOSE_UNSUPPORTED", reports);
            var entities = source.EntityManager;
            var graph = new NativeBuildingDefinitionGraph(entities, prefabs);
            // PrefabData is enableable: this ordinary query excludes disabled
            // registrations. Locked is checked separately with enable semantics.
            using (var query = entities.CreateEntityQuery(new EntityQueryDesc
            {
                All = rootComponents,
                None = new[] { ComponentType.ReadOnly<Deleted>() }
            }))
            {
                query.CompleteDependency();
                int count = query.CalculateEntityCount();
                if (count > MaxRoots) return new Result(source, purpose, Entity.Null, count, false, "ROOT_COUNT_BUDGET", reports);
                using (var roots = query.ToEntityArray(Allocator.Temp))
                {
                    if (roots.Length != count) return new Result(source, purpose, Entity.Null, count, false, "ROOT_SET_CHANGED", reports);
                    Candidate? chosen = null;
                    foreach (Entity root in roots)
                    {
                        var candidate = new Candidate { Root = root, Purpose = purpose };
                        ReadCandidate(entities, prefabs, graph, candidate);
                        if (candidate.Eligible && (chosen == null || Compare(candidate, chosen) < 0)) chosen = candidate;
                        reports.Add(new CandidateStatistics(candidate));
                        if (!candidate.Complete)
                            return new Result(source, purpose, Entity.Null, count, false, candidate.Failure, reports);
                    }
                    return new Result(source, purpose, chosen == null ? Entity.Null : chosen.Root, count, true,
                        chosen == null ? NoEligibleRoot(purpose) : null, reports);
                }
            }
        }

        internal static Result RevalidateExact(World source, PrefabSystem prefabs, CityConfigurationSystem configuration,
            Entity root, Purpose purpose)
        {
            var reports = new List<CandidateStatistics>(1);
            if (!MainThreadDispatcher.isMainThread || !source.IsCreated || prefabs.World != source || configuration.World != source)
                return new Result(source, purpose, Entity.Null, 0, false, "SOURCE_CONTEXT_UNAVAILABLE", reports);
            var entities = source.EntityManager;
            var candidate = new Candidate { Root = root, Purpose = purpose };
            ReadCandidate(entities, prefabs, new NativeBuildingDefinitionGraph(entities, prefabs), candidate);
            reports.Add(new CandidateStatistics(candidate));
            return new Result(source, purpose, candidate.Eligible ? root : Entity.Null, 1, candidate.Complete,
                candidate.Failure, reports);
        }

        private static ComponentType[]? RootComponents(Purpose purpose)
        {
            var all = new List<ComponentType> { ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<ObjectData>(),
                ComponentType.ReadOnly<PlaceableObjectData>(), ComponentType.ReadOnly<BuildingData>() };
            switch (purpose)
            {
                case Purpose.Medical: all.Add(ComponentType.ReadOnly<HospitalData>()); break;
                case Purpose.Transformer: all.Add(ComponentType.ReadOnly<TransformerData>()); break;
                case Purpose.WaterTower: all.Add(ComponentType.ReadOnly<WaterTowerData>()); break;
                case Purpose.WindPower: all.Add(ComponentType.ReadOnly<WindPoweredData>()); break;
                default: return null;
            }
            return all.ToArray();
        }

        private static string NoEligibleRoot(Purpose purpose) => purpose switch
        {
            Purpose.Medical => "NO_COMPLETE_ELIGIBLE_MEDICAL_ROOT",
            Purpose.Transformer => "NO_COMPLETE_ELIGIBLE_TRANSFORMER_ROOT",
            Purpose.WaterTower => "NO_COMPLETE_ELIGIBLE_WATER_TOWER_ROOT",
            Purpose.WindPower => "NO_COMPLETE_ELIGIBLE_WIND_POWER_ROOT",
            _ => "PURPOSE_UNSUPPORTED"
        };

        private static int Compare(Candidate left, Candidate right)
        {
            int result = left.Graph.RootOutputNodes.CompareTo(right.Graph.RootOutputNodes);
            if (result == 0) result = (left.Graph.RootNets + left.Graph.RootAreas).CompareTo(right.Graph.RootNets + right.Graph.RootAreas);
            if (result == 0) result = left.Graph.UniquePrefabs.CompareTo(right.Graph.UniquePrefabs);
            if (result == 0) result = left.Graph.Entries.CompareTo(right.Graph.Entries);
            if (result == 0) result = ((long)left.Lot.x * left.Lot.y).CompareTo((long)right.Lot.x * right.Lot.y);
            if (result == 0) result = left.Cost.CompareTo(right.Cost);
            if (result == 0) result = left.Root.Index.CompareTo(right.Root.Index);
            return result == 0 ? left.Root.Version.CompareTo(right.Root.Version) : result;
        }

        private static void ReadCandidate(EntityManager entities, PrefabSystem prefabs, NativeBuildingDefinitionGraph graph, Candidate candidate)
        {
            try
            {
                Entity root = candidate.Root;
                if (!NativePlacementAssets.IsRegisteredEntity(entities, root))
                { candidate.Complete = false; candidate.Failure = "PREFAB_REFERENCE_UNAVAILABLE"; return; }
                if (!NativePlacementAssets.TryGetRegistration(prefabs, root, out var prefab))
                { candidate.Complete = false; candidate.Failure = "PREFAB_ROUNDTRIP_FAILED"; return; }
                candidate.Cost = entities.GetComponentData<PlaceableObjectData>(root).m_ConstructionCost;
                candidate.Lot = entities.GetComponentData<BuildingData>(root).m_LotSize;
                string? purposeIssue = ReadPurpose(entities, candidate);
                if (entities.HasComponent<Locked>(root) && entities.IsComponentEnabled<Locked>(root))
                { candidate.Failure = "ROOT_LOCKED"; return; }
                if (candidate.Cost == 0 || candidate.Cost > int.MaxValue || candidate.Lot.x <= 0 || candidate.Lot.y <= 0)
                { candidate.Failure = candidate.Purpose == Purpose.Medical ? "ROOT_NOT_PAID_MEDICAL_BUILDING" : "ROOT_NOT_PAID_UTILITY_BUILDING"; return; }
                if (purposeIssue != null) { candidate.Failure = purposeIssue; return; }
                if (NativePlacementAssets.BuildingKind(entities, root, prefab!) != "building" ||
                    !entities.GetComponentData<ObjectData>(root).m_Archetype.Valid || entities.HasComponent<MovingObjectData>(root) ||
                    entities.HasComponent<CreatureSpawnData>(root) || entities.HasComponent<NetObjectData>(root))
                { candidate.Failure = "ROOT_OUTSIDE_STANDALONE_NEW_BUILDING_PROBE"; return; }
                if (NativePlacementAssets.HasContentPrerequisite(prefab!))
                { candidate.Failure = "ROOT_CONTENT_QUALIFICATION_OUTSIDE_PROBE"; return; }
                if (entities.TryGetBuffer<PlaceholderObjectElement>(root, true, out var variations) && variations.Length != 0)
                { candidate.Failure = "ROOT_VARIATION_OUTSIDE_PROBE"; return; }

                candidate.Graph = graph.Read(root, requireQualifiedContent: true);
                candidate.Failure = candidate.Graph.Failure == "DEFINED_CONTENT_QUALIFICATION_UNPROVEN"
                    ? "DEFINED_CONTENT_QUALIFICATION_OUTSIDE_PROBE" : candidate.Graph.Failure;
                candidate.GraphComplete = candidate.Eligible = candidate.Complete = candidate.Failure == null;
            }
            catch (Exception) { candidate.Complete = false; candidate.Failure = "SOURCE_READ_FAILED"; }
        }

        private static string? ReadPurpose(EntityManager entities, Candidate candidate)
        {
            switch (candidate.Purpose)
            {
                case Purpose.Medical:
                    candidate.Patients = entities.GetComponentData<HospitalData>(candidate.Root).m_PatientCapacity;
                    return candidate.Patients > 0 ? null : "ROOT_NOT_PAID_MEDICAL_BUILDING";
                case Purpose.Transformer:
                    // TransformerData is an empty marker. Its actual capacity
                    // depends on constructed network nodes; do not invent one.
                    return null;
                case Purpose.WaterTower:
                    if (!entities.HasComponent<WaterPumpingStationData>(candidate.Root))
                        return "ROOT_WATER_PUMPING_DATA_UNAVAILABLE";
                    WaterPumpingStationData water = entities.GetComponentData<WaterPumpingStationData>(candidate.Root);
                    candidate.WaterTypes = (int)water.m_Types; candidate.WaterCapacity = water.m_Capacity;
                    if (!Finite(water.m_Purification)) return "ROOT_WATER_PURIFICATION_INVALID";
                    candidate.WaterPurification = water.m_Purification;
                    return water.m_Capacity > 0 ? null : "ROOT_WATER_CAPACITY_NOT_POSITIVE";
                case Purpose.WindPower:
                    WindPoweredData wind = entities.GetComponentData<WindPoweredData>(candidate.Root);
                    candidate.WindProduction = wind.m_Production;
                    if (entities.HasComponent<PowerPlantData>(candidate.Root))
                        candidate.BasePowerProduction = entities.GetComponentData<PowerPlantData>(candidate.Root).m_ElectricityProduction;
                    if (!Finite(wind.m_MaximumWind)) return "ROOT_WIND_PARAMETER_INVALID";
                    candidate.MaximumWind = wind.m_MaximumWind;
                    return wind.m_Production > 0 && wind.m_MaximumWind > 0f ? null : "ROOT_WIND_PARAMETERS_NOT_POSITIVE";
                default: return "PURPOSE_UNSUPPORTED";
            }
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
#endif
