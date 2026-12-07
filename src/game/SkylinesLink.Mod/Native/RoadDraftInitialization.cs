using System;
using System.Collections.Generic;
using Game.Common;
using Game.Net;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    // Only commands omitted from the preview projection reach this list. All
    // entity-bearing road geometry and topology stays on the original members.
    internal sealed class RoadDraftInitialization
    {
        private readonly List<Assignment> assignments = new();
        private bool unsupported;

        internal void Record(TypeIndex index, string kind, object? value, bool fixup)
        {
            ref readonly var info = ref TypeManager.GetTypeInfo(index);
            bool remove = kind == "RemoveComponent";
            if (fixup || info.Category != TypeManager.TypeCategory.ComponentData || index.IsManagedType || index.IsCleanupComponent ||
                !remove && (info.HasBlobAssetRefs || info.WeakAssetRefOffsetCount != 0 || info.HasUnityObjectRefs ||
                    info.EntityOffsetCount != 0 && !(value is Owner { m_Owner: var owner } && owner == Entity.Null ||
                        value is Orphan { m_Composition: var composition } && composition == Entity.Null)) ||
                !remove && (value == null ? !info.IsZeroSized : value.GetType() != TypeManager.GetType(index)))
            {
                unsupported = true;
                return;
            }
            int prior = assignments.FindIndex(assignment => assignment.Index == index);
            bool set = kind == "SetComponent";
            if (set && prior >= 0 && assignments[prior].Remove)
            {
                unsupported = true;
                return;
            }
            var next = new Assignment(index, remove, set && (prior < 0 || assignments[prior].Set), value);
            if (prior < 0) assignments.Add(next);
            else assignments[prior] = next;
        }

        internal EntityArchetype? PrepareArchetype(EntityManager entities, Entity member, EntityArchetype original)
        {
            if (unsupported || !original.Valid) return null;
            using var nativeTypes = original.GetComponentTypes(Allocator.Temp);
            using var previewTypes = entities.GetComponentTypes(member, Allocator.Temp);
            var types = new Dictionary<TypeIndex, ComponentType>(nativeTypes.Length + previewTypes.Length);
            foreach (var type in nativeTypes)
            {
                var index = type.TypeIndex;
                if (index.IsManagedType || index.IsCleanupComponent || index.IsCleanupBufferComponent || index.IsCleanupSharedComponent ||
                    index == TypeManager.GetTypeIndex<LinkedEntityGroup>() || index == TypeManager.GetTypeIndex<Deleted>() ||
                    index == TypeManager.GetTypeIndex<Applied>())
                    return null;
                types.Add(index, type);
            }
            foreach (var type in previewTypes) types[type.TypeIndex] = type;
            foreach (var assignment in assignments)
            {
                if (assignment.Remove) types.Remove(assignment.Index);
                else if (assignment.Set && !types.ContainsKey(assignment.Index)) return null;
                else types[assignment.Index] = ComponentType.ReadWrite(TypeManager.GetType(assignment.Index));
            }
            var components = new ComponentType[types.Count];
            types.Values.CopyTo(components, 0);
            return NativeEntityArchetypes.Create(entities, components);
        }

        internal bool Apply(EntityManager entities, Entity member, EntityArchetype archetype)
        {
            entities.SetArchetype(member, archetype);
            foreach (var assignment in assignments)
                if (!assignment.Remove && assignment.Value != null)
                    NativeComponentValues.Write(entities, member, assignment.Index, assignment.Value);
            return entities.HasComponent<Disabled>(member) && entities.GetChunk(member).Archetype.Equals(archetype);
        }

        private readonly struct Assignment
        {
            internal readonly TypeIndex Index;
            internal readonly bool Remove;
            internal readonly bool Set;
            internal readonly object? Value;
            internal Assignment(TypeIndex index, bool remove, bool set, object? value) { Index = index; Remove = remove; Set = set; Value = value; }
        }
    }
}
