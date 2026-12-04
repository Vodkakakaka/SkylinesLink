using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    // One synchronous main-thread visit. Buffer aliases never leave the reader,
    // and the caller receives only bounded values for its own loading scope.
    internal sealed class NativeBuildingDefinitionGraph
    {
        private const int MaxPrefabs = 256, MaxBuffer = 256, MaxEntries = 4096;
        private const int MaxDepth = 8, MaxAreaOutputNodes = 4096;
        private readonly EntityManager entities;
        private readonly PrefabSystem prefabs;
        private readonly Dictionary<Entity, Node> nodes = new Dictionary<Entity, Node>();
        private int entries;

        internal NativeBuildingDefinitionGraph(EntityManager entities, PrefabSystem prefabs)
        { this.entities = entities; this.prefabs = prefabs; }

        internal sealed class Facts
        {
            internal string? Failure;
            internal int UniquePrefabs, Entries, Objects, Nets, Areas, Nodes, Placeholders, Requirements, Leaves, Depth;
            internal int RootObjects, RootNets, RootAreas, RootOutputNodes, MaximumNetIndex = -1, DeferredContent;
            internal bool ContentPrerequisitePresent;
            internal int CommandUpperBound => 4 + 6 * RootNets + 5 * RootAreas;
        }

        private sealed class Walk
        {
            internal readonly Entity Root;
            internal readonly bool RequireQualifiedContent;
            internal readonly Facts Facts = new Facts();
            internal readonly HashSet<Entity> Seen = new HashSet<Entity>();
            internal readonly HashSet<Entity> Active = new HashSet<Entity>();
            internal readonly HashSet<Entity> Leaves = new HashSet<Entity>();
            internal readonly HashSet<Entity> DeferredContent = new HashSet<Entity>();
            internal HashSet<Entity>? AreaVariantsChecked;
            internal Walk(Entity root, bool requireQualifiedContent) { Root = root; RequireQualifiedContent = requireQualifiedContent; }
        }

        private sealed class Node
        {
            internal readonly Entity Entity;
            internal readonly PrefabBase Prefab;
            internal bool Expanded, HasAreas, HasAreaNodes, HasPlaceholders;
            internal bool? ContentRequired;
            internal NativeArray<SubObject> Objects;
            internal NativeArray<SubNet> Nets;
            internal NativeArray<SubArea> Areas;
            internal NativeArray<SubAreaNode> Nodes;
            internal NativeArray<PlaceholderObjectElement> Placeholders;
            internal NativeArray<ObjectRequirementElement> Requirements;
            internal Node(Entity entity, PrefabBase prefab) { Entity = entity; Prefab = prefab; }
        }

        internal Facts Read(Entity root, bool requireQualifiedContent = false)
        {
            var walk = new Walk(root, requireQualifiedContent);
            try
            {
                var node = Resolve(root);
                Expand(node);
                // CreateDefinitions checks for SubArea and then unconditionally
                // reads the corresponding node buffer, even on an empty area list.
                Require(!node.HasAreas || node.HasAreaNodes, "ROOT_SUBAREA_NODES_UNAVAILABLE");
                Visit(walk, node, 0, directlyDefined: true, areaSelection: false);
            }
            catch (Rejection error) { walk.Facts.Failure = error.Code; }
            walk.Facts.UniquePrefabs = walk.Seen.Count;
            walk.Facts.Leaves = walk.Leaves.Count;
            walk.Facts.DeferredContent = walk.DeferredContent.Count;
            return walk.Facts;
        }

        private Node Resolve(Entity entity)
        {
            if (nodes.TryGetValue(entity, out var node)) return node;
            Require(NativePlacementAssets.IsRegisteredEntity(entities, entity), "PREFAB_REFERENCE_UNAVAILABLE");
            Require(nodes.Count < MaxPrefabs, "UNIQUE_PREFAB_BUDGET");
            if (!NativePlacementAssets.TryGetRegistration(prefabs, entity, out var prefab))
                throw new Rejection("PREFAB_ROUNDTRIP_FAILED");
            node = new Node(entity, prefab!);
            nodes.Add(entity, node);
            return node;
        }

        private void CheckContent(Walk walk, Node node, bool directlyDefined)
        {
            node.ContentRequired ??= NativePlacementAssets.HasContentPrerequisite(node.Prefab);
            if (node.ContentRequired != true) return;
            walk.Facts.ContentPrerequisitePresent = true;
            if (directlyDefined) Require(!walk.RequireQualifiedContent, "DEFINED_CONTENT_QUALIFICATION_UNPROVEN");
            else walk.DeferredContent.Add(node.Entity);
        }

        private NativeArray<T> Borrow<T>(Entity entity, out bool present) where T : unmanaged, IBufferElementData
        {
            present = entities.TryGetBuffer<T>(entity, true, out var buffer);
            if (!present) return default;
            int count = buffer.Length;
            Require(count <= MaxBuffer && count <= MaxEntries - entries, "SOURCE_BUFFER_BUDGET");
            entries += count;
            return buffer.AsNativeArray();
        }

        private void Expand(Node node)
        {
            if (node.Expanded) return;
            node.Objects = Borrow<SubObject>(node.Entity, out _);
            node.Nets = Borrow<SubNet>(node.Entity, out _);
            node.Areas = Borrow<SubArea>(node.Entity, out node.HasAreas);
            node.Nodes = Borrow<SubAreaNode>(node.Entity, out node.HasAreaNodes);
            node.Placeholders = Borrow<PlaceholderObjectElement>(node.Entity, out node.HasPlaceholders);
            node.Requirements = Borrow<ObjectRequirementElement>(node.Entity, out _);
            node.Expanded = true;
        }

        private void Visit(Walk walk, Node node, int depth, bool directlyDefined, bool areaSelection)
        {
            Require(depth <= MaxDepth, "PREFAB_DEPTH_BUDGET");
            CheckContent(walk, node, directlyDefined);
            Expand(node);
            // Multiple root slots can point at the same area and its variant list.
            if (areaSelection && (walk.AreaVariantsChecked ??= new HashSet<Entity>()).Add(node.Entity))
                ValidateAreaVariants(walk, node);
            Require(!walk.Active.Contains(node.Entity), "PREFAB_GRAPH_CYCLE");
            if (!walk.Seen.Add(node.Entity)) return;
            walk.Active.Add(node.Entity);

            var facts = walk.Facts;
            facts.Depth = Math.Max(facts.Depth, depth);
            facts.Objects += node.Objects.Length; facts.Nets += node.Nets.Length; facts.Areas += node.Areas.Length;
            facts.Nodes += node.Nodes.Length; facts.Placeholders += node.Placeholders.Length; facts.Requirements += node.Requirements.Length;
            facts.Entries += node.Objects.Length + node.Nets.Length + node.Areas.Length + node.Nodes.Length + node.Placeholders.Length + node.Requirements.Length;
            bool root = node.Entity == walk.Root;
            if (root)
            {
                facts.RootObjects = node.Objects.Length;
                facts.RootNets = node.Nets.Length;
                facts.RootAreas = node.Areas.Length;
            }
            foreach (var child in node.Objects)
            {
                Require(Finite(child.m_Position) && math.all(math.isfinite(child.m_Rotation.value)), "SUBOBJECT_TRANSFORM_INVALID");
                Visit(walk, Resolve(child.m_Prefab), depth + 1, directlyDefined: false, areaSelection: false);
            }
            foreach (var net in node.Nets)
            {
                int maximum = Math.Max(net.m_NodeIndex.x, net.m_NodeIndex.y);
                Require(maximum < MaxBuffer, "SUBNET_NODE_SLOT_BUDGET");
                Require(Finite(net.m_Curve.a) && Finite(net.m_Curve.b) && Finite(net.m_Curve.c) && Finite(net.m_Curve.d), "SUBNET_CURVE_INVALID");
                facts.MaximumNetIndex = Math.Max(facts.MaximumNetIndex, maximum);
                Visit(walk, Resolve(net.m_Prefab), depth + 1, directlyDefined: root, areaSelection: false);
            }
            foreach (var area in node.Areas)
            {
                if (root) CountAreaOutput(node, area, facts);
                // A nested area's declarations are consumed by later systems.
                Visit(walk, Resolve(area.m_Prefab), depth + 1, directlyDefined: root, areaSelection: root);
            }
            foreach (var point in node.Nodes) Require(Finite(point.m_Position), "SUBAREA_NODE_INVALID");
            foreach (var variation in node.Placeholders)
            {
                bool definedVariation = directlyDefined && areaSelection &&
                    entities.GetComponentData<SpawnableObjectData>(variation.m_Object).m_Probability > 0;
                Visit(walk, Resolve(variation.m_Object), depth + 1, directlyDefined: definedVariation, areaSelection: false);
            }
            foreach (var requirement in node.Requirements)
                if (requirement.m_Requirement != Entity.Null) walk.Leaves.Add(requirement.m_Requirement);
            if (entities.TryGetComponent<SpawnableObjectData>(node.Entity, out var spawnable))
            {
                Require(spawnable.m_Probability >= 0, "VARIATION_WEIGHT_INVALID");
                // Native variation uses this as a grouping key, not as a prefab.
                if (spawnable.m_RandomizationGroup != Entity.Null) walk.Leaves.Add(spawnable.m_RandomizationGroup);
            }
            walk.Active.Remove(node.Entity);
        }

        private void ValidateAreaVariants(Walk walk, Node node)
        {
            if (!node.HasPlaceholders)
                Require(entities.HasComponent<AreaGeometryData>(node.Entity), "AREA_GEOMETRY_UNAVAILABLE");
            long totalWeight = 0;
            foreach (var variation in node.Placeholders)
            {
                var target = Resolve(variation.m_Object);
                Require(entities.TryGetComponent<SpawnableObjectData>(target.Entity, out var spawnable) &&
                    spawnable.m_Probability >= 0, "AREA_VARIATION_DATA_UNAVAILABLE");
                totalWeight += spawnable.m_Probability;
                Require(totalWeight <= int.MaxValue, "AREA_VARIATION_WEIGHT_BUDGET");
                if (spawnable.m_Probability > 0)
                {
                    Require(entities.HasComponent<AreaGeometryData>(target.Entity), "AREA_GEOMETRY_UNAVAILABLE");
                    CheckContent(walk, target, directlyDefined: true);
                }
            }
        }

        private static void CountAreaOutput(Node node, SubArea area, Facts facts)
        {
            int start = area.m_NodeRange.x, end = area.m_NodeRange.y;
            Require(node.HasAreaNodes && start >= 0 && end > start && end <= node.Nodes.Length, "SUBAREA_RANGE_INVALID");
            int outputNodes = end - start + 1;
            Require(outputNodes <= MaxAreaOutputNodes - facts.RootOutputNodes, "AREA_OUTPUT_NODE_BUDGET");
            facts.RootOutputNodes += outputNodes;
        }

        private static bool Finite(float3 value) => math.all(math.isfinite(value));
        private static void Require(bool condition, string reason) { if (!condition) throw new Rejection(reason); }

        private sealed class Rejection : Exception
        {
            internal readonly string Code;
            internal Rejection(string code) { Code = code; }
        }
    }
}
