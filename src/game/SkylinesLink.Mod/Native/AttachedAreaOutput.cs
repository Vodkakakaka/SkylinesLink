using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Areas;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using AreaNode = Game.Areas.Node;

namespace SkylinesLink.Mod.Native
{
    /// <summary>Observe the completed private queue without publishing its deferred entities.</summary>
    internal static class AttachedAreaOutput
    {
        internal sealed class Plan
        {
            internal readonly Dictionary<Entity, EntityArchetype> Archetypes = new Dictionary<Entity, EntityArchetype>();
            internal readonly Dictionary<Entity, Family> Families = new Dictionary<Entity, Family>();
            internal int Targets, Vertices;
            internal bool NeedsWater;

            internal static Plan Create(EntityManager entities, ObjectDefinitionPayload.AreaDefinition[] definitions)
            {
                var plan = new Plan();
                foreach (var definition in definitions)
                {
                    Entity prefab = definition.Creation.m_Prefab;
                    if (!plan.Families.TryGetValue(prefab, out var family))
                    {
                        AddArchetype(prefab);
                        entities.TryGetComponent<AreaGeometryData>(prefab, out var geometry);
                        plan.NeedsWater |= (geometry.m_Flags & GeometryFlags.OnWaterSurface) != 0;
                        var children = new Dictionary<Entity, int>();
                        int childCount = 0;
                        if (entities.TryGetBuffer<Game.Prefabs.SubArea>(prefab, true, out var buffer))
                        {
                            Require(buffer.Length < 512, "AREA_GENERATION_OUTPUT_LIMIT");
                            childCount = buffer.Length;
                            foreach (var child in buffer)
                            {
                                AddArchetype(child.m_Prefab);
                                children.TryGetValue(child.m_Prefab, out int count);
                                children[child.m_Prefab] = count + 1;
                            }
                        }
                        family = new Family(children, childCount, (geometry.m_Flags & GeometryFlags.PseudoRandom) != 0);
                        plan.Families.Add(prefab, family);
                    }
                    plan.Targets += 1 + family.ChildCount;
                    plan.Vertices += VertexCount(definition.Nodes);
                    Require(plan.Targets <= 512 && plan.Vertices <= 4096, "AREA_GENERATION_OUTPUT_LIMIT");
                }
                Require(plan.Targets > 0, "AREA_GENERATION_OUTPUT_LIMIT");
                return plan;

                void AddArchetype(Entity prefab)
                {
                    if (plan.Archetypes.ContainsKey(prefab)) return;
                    if (!NativePlacementAssets.IsRegisteredEntity(entities, prefab) ||
                        !entities.TryGetComponent<AreaData>(prefab, out var data) || !data.m_Archetype.Valid)
                        throw Error("AREA_GENERATION_PREFAB_UNAVAILABLE");
                    plan.Archetypes.Add(prefab, data.m_Archetype);
                }
            }
        }

        internal sealed class Family
        {
            internal readonly Dictionary<Entity, int> Children;
            internal readonly int ChildCount;
            internal readonly bool PseudoRandom;
            internal Family(Dictionary<Entity, int> children, int childCount, bool pseudoRandom)
            { Children = children; ChildCount = childCount; PseudoRandom = pseudoRandom; }
        }

        internal sealed class GeneratedArea
        {
            internal Entity Handle, Prefab;
            internal EntityArchetype Archetype;
            internal Owner? Owner;
            internal OwnerDefinition? DefinitionOwner;
            internal Temp? Temp;
            internal Area? Area;
            internal PseudoRandomSeed? Seed;
            internal NativeDefinitionCommands.AreaGeometry? Geometry;
            internal Triangle[]? ValidationTriangles;
            internal List<GeneratedArea>? Children;
        }

        internal readonly struct Summary
        {
            internal readonly int Targets, Roots, Vertices;
            internal readonly float3 Min, Max;
            internal readonly long? Cost;
            internal Summary(int targets, int roots, int vertices, float3 min, float3 max, long? cost)
            { Targets = targets; Roots = roots; Vertices = vertices; Min = min; Max = max; Cost = cost; }
        }

        internal static (Summary Summary, GeneratedArea[] Roots) Inspect(EntityCommandBuffer buffer, ObjectDefinitionPayload payload, Plan plan,
            bool retainChildren = false)
        {
            var abi = NativeDefinitionCommands.Abi.ForAttachedAreaGeneration();
            var view = abi.Constructor.Invoke(new object[] { buffer });
            var commands = (Array)abi.Commands.GetValue(view)!;
            Require(commands.Length >= 5 * plan.Targets && commands.Length <= 8 * plan.Targets, "AREA_GENERATION_COMMAND_LIMIT");
            var rows = new Dictionary<int, GeneratedArea>(plan.Targets);
            var layout = new NativeDefinitionCommands.AreaBufferLayout(abi);
            int remainingVertices = plan.Vertices;
            int? bufferVersion = null;
            foreach (object command in commands)
            {
                string? kind = Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!);
                Require(abi.Int(command, "BatchCount") == 1, "AREA_GENERATION_COMMAND_BATCH");
                if (kind == "CreateEntity" && command.GetType() == abi.Create)
                {
                    int id = abi.Int(command, "EntityIdentityIndex");
                    Require(id < 0 && !rows.ContainsKey(id) && rows.Count < plan.Targets, "AREA_GENERATION_COMMAND_CREATE");
                    var archetype = (EntityArchetype)abi.Value(command, "EntityArchetype", typeof(EntityArchetype));
                    rows.Add(id, new GeneratedArea { Archetype = archetype });
                    continue;
                }
                var handle = (Entity)abi.Value(command, "Entity", typeof(Entity));
                rows.TryGetValue(handle.Index, out var row);
                Require(handle.Index < 0 && row != null && (bufferVersion == null || handle.Version == bufferVersion),
                    "AREA_GENERATION_FOREIGN_TARGET");
                bufferVersion ??= handle.Version;
                row!.Handle = handle;
                var type = TypeManager.GetType((TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex)));
                if (kind == "SetBuffer" && command.GetType() == abi.Buffer && type == typeof(AreaNode))
                {
                    Require(row.Geometry == null, "AREA_GENERATION_DUPLICATE_COMMAND");
                    var geometry = layout.Read(command, abi.Int(command, "TotalSizeInBytes"), remainingVertices, abi,
                        copy: true, requireClosed: false);
                    row.Geometry = geometry;
                    remainingVertices -= geometry.Count;
                    continue;
                }
                Require(command.GetType() == abi.Component, "AREA_GENERATION_UNKNOWN_COMMAND");
                switch (abi.Value(command, "ComponentValue", typeof(object)))
                {
                    case PrefabRef prefab when kind == "SetComponent" && row.Prefab == Entity.Null && prefab.m_Prefab != Entity.Null:
                        row.Prefab = prefab.m_Prefab; break;
                    case Temp temp when kind == "AddComponent" && row.Temp == null:
                        row.Temp = temp; break;
                    case Owner owner when kind == "AddComponent" && row.Owner == null:
                        row.Owner = owner; break;
                    case OwnerDefinition owner when kind == "AddComponent" && row.DefinitionOwner == null:
                        row.DefinitionOwner = owner; break;
                    case Area area when kind == "SetComponent" && row.Area == null:
                        row.Area = area; break;
                    case PseudoRandomSeed seed when kind == "SetComponent" && row.Seed == null:
                        row.Seed = seed; break;
                    default: throw Error("AREA_GENERATION_UNKNOWN_OR_DUPLICATE_COMMAND");
                }
            }
            Require(remainingVertices == 0, "AREA_GENERATION_OUTPUT_INCOMPLETE");
            return Verify(rows, payload.Areas, plan, retainChildren);
        }

        internal static (Summary Summary, GeneratedArea[] Roots) Verify(Dictionary<int, GeneratedArea> rows,
            ObjectDefinitionPayload.AreaDefinition[] definitions, Plan plan, bool retainChildren = false)
        {
            Require(rows.Count == plan.Targets, "AREA_GENERATION_OUTPUT_INCOMPLETE");
            var roots = new List<GeneratedArea>(definitions.Length);
            var childrenByParent = new Dictionary<Entity, Dictionary<Entity, int>>();
            long amount = 0;
            bool pricesConfirmed = true;
            foreach (var pair in rows)
            {
                var row = pair.Value;
                Require(row.Handle.Index == pair.Key && row.Handle.Index < 0 && row.Temp is { } temp && temp.m_Original == Entity.Null &&
                    row.Owner != null && row.Area != null && plan.Archetypes.TryGetValue(row.Prefab, out var archetype) &&
                    row.Archetype.Equals(archetype), "AREA_GENERATION_OUTPUT_INVALID");
                var priced = row.Temp!.Value;
                amount += priced.m_Cost;
                pricesConfirmed &= priced.m_Cost >= 0 && priced.m_Value == priced.m_Cost;
                if (row.DefinitionOwner != null)
                {
                    Require(row.Owner!.Value.m_Owner == Entity.Null && row.Geometry?.Nodes != null,
                        "AREA_GENERATION_ROOT_INVALID");
                    roots.Add(row);
                    continue;
                }
                var parentHandle = row.Owner!.Value.m_Owner;
                if (row.Geometry != null || !rows.TryGetValue(parentHandle.Index, out var parent) || parent.Handle != parentHandle ||
                    parent.DefinitionOwner == null || parent.Temp == null || parent.Temp.Value.m_Flags != row.Temp!.Value.m_Flags ||
                    parent.Area == null || (parent.Area.Value.m_Flags | AreaFlags.Slave) != row.Area!.Value.m_Flags ||
                    parent.Seed?.m_Seed != row.Seed?.m_Seed)
                    throw Error("AREA_GENERATION_CHILD_OWNER_INVALID");
                if (!childrenByParent.TryGetValue(parentHandle, out var children))
                    childrenByParent.Add(parentHandle, children = new Dictionary<Entity, int>());
                children.TryGetValue(row.Prefab, out int count);
                children[row.Prefab] = count + 1;
                if (retainChildren) (parent.Children ??= new()).Add(row);
            }
            Require(roots.Count == definitions.Length, "AREA_GENERATION_OUTPUT_INCOMPLETE");
            var min = new float3(float.PositiveInfinity);
            var max = new float3(float.NegativeInfinity);
            var matched = new GeneratedArea[definitions.Length];
            int vertices = 0;
            foreach (var root in roots)
            {
                if (!plan.Families.TryGetValue(root.Prefab, out var family)) throw Error("AREA_GENERATION_ROOT_PREFAB_INVALID");
                childrenByParent.TryGetValue(root.Handle, out var children);
                int childKinds = children?.Count ?? 0;
                Require(childKinds == family.Children.Count, "AREA_GENERATION_CHILD_PREFABS_CHANGED");
                foreach (var expected in family.Children)
                    Require(children!.TryGetValue(expected.Key, out int actual) && actual == expected.Value,
                        "AREA_GENERATION_CHILD_PREFABS_CHANGED");
                MatchRoot(root, definitions, family, matched);
                var geometry = root.Geometry!.Value;
                vertices += geometry.Count;
                min = math.min(min, geometry.Min); max = math.max(max, geometry.Max);
            }
            Require(vertices == plan.Vertices, "AREA_GENERATION_OUTPUT_INCOMPLETE");
            return (new Summary(rows.Count, roots.Count, vertices, min, max, pricesConfirmed ? amount : (long?)null), matched);
        }

        private static void MatchRoot(GeneratedArea root, ObjectDefinitionPayload.AreaDefinition[] definitions, Family family, GeneratedArea[] matched)
        {
            // Chunk iteration need not follow the order of the input definitions.
            // Consume one equivalent definition, including seed when it affects decoration.
            var geometry = root.Geometry!.Value;
            for (int i = 0; i < definitions.Length; i++)
            {
                if (matched[i] != null) continue;
                var expected = definitions[i];
                if (expected.Creation.m_Prefab != root.Prefab || !root.DefinitionOwner!.Value.Equals(expected.Owner)) continue;
                bool closed = IsClosed(expected.Nodes);
                var tempFlags = TempFlags.Create;
                if ((expected.Creation.m_Flags & CreationFlags.Hidden) != 0) tempFlags |= TempFlags.Hidden;
                var seed = family.PseudoRandom ? unchecked((ushort)expected.Creation.m_RandomSeed) : (ushort?)null;
                if (root.Temp!.Value.m_Flags != tempFlags || root.Area!.Value.m_Flags != (closed ? AreaFlags.Complete : 0) ||
                    root.Seed?.m_Seed != seed || geometry.Count != VertexCount(expected.Nodes) ||
                    geometry.Nodes!.Length != geometry.Count || !SameNodes(geometry.Nodes!, expected.Nodes))
                    continue;
                matched[i] = root;
                return;
            }
            throw Error("AREA_GENERATION_ROOT_GEOMETRY_CHANGED");
        }

        private static bool SameNodes(AreaNode[] observed, AreaNode[] requested)
        {
            for (int i = 0; i < observed.Length; i++)
            {
                var actual = observed[i];
                var expected = requested[i];
                if (actual.m_Elevation != expected.m_Elevation || !actual.m_Position.xz.Equals(expected.m_Position.xz)) return false;
                if (actual.m_Position.y != expected.m_Position.y &&
                    (expected.m_Elevation != float.MinValue || math.abs(actual.m_Position.y - expected.m_Position.y) < 0.01f))
                    return false;
            }
            return true;
        }

        private static bool IsClosed(AreaNode[] nodes) =>
            nodes.Length >= 4 && nodes[0].m_Position.Equals(nodes[nodes.Length - 1].m_Position);
        private static int VertexCount(AreaNode[] nodes) => nodes.Length - (IsClosed(nodes) ? 1 : 0);
        private static ScopedAreaGenerator.Rejection Error(string code) => new ScopedAreaGenerator.Rejection(code);
        private static void Require(bool allowed, string code) { if (!allowed) throw Error(code); }
    }
}
