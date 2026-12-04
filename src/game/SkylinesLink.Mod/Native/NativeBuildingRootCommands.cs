using System;
using System.Collections.Generic;
using System.Reflection;
using Game.Common;
using Game.Objects;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeBuildingRootCommands
    {
        internal const int CommandUpperBound = 64;
        private const int ComponentSizeUpperBound = 1024;
        private static readonly Type? enabledView = typeof(EntityCommandBuffer).GetNestedType("EntityComponentEnabledCommandView",
            BindingFlags.NonPublic);

        internal static Result Read(EntityCommandBuffer buffer, NativeDefinitionCommands.Abi abi, CreationDefinition creation,
            ObjectDefinition definition, EntityArchetype expected, Action<Command>? observe = null, OwnerDefinition? owner = null)
        {
            var original = creation.m_Original;
            bool editing = original != Entity.Null;
            bool upgradeParent = IsFixedUpgradeParent(creation, original);
            if (!expected.Valid || expected.TypesCount is < 1 or > 256 ||
                owner.HasValue && (editing || owner.Value.m_Prefab == Entity.Null) ||
                !(editing ? upgradeParent || NativeDefinitionCommands.RelocatesDetachedRoot(creation, original) :
                    NativeDefinitionCommands.Detached(creation) && creation.m_SubPrefab == Entity.Null) ||
                !math.all(math.isfinite(definition.m_Position)) || !math.all(math.isfinite(definition.m_Rotation.value)))
                throw Failure();

            var commands = (Array)abi.Commands.GetValue(abi.Constructor.Invoke(new object[] { buffer }))!;
            if (enabledView == null || commands.Length is < 4 or > CommandUpperBound) throw Failure();
            int? identity = null, version = null;
            int componentWrites = 0, enabledWrites = 0, recordBytes = 0;
            var written = new HashSet<TypeIndex>();
            var enabledTypes = new HashSet<TypeIndex>();
            Transform? transform = null;
            Temp? temp = null;
            bool prefabObserved = false;
            Elevation? elevation = null;
            bool secondary = false;
            bool hideOriginal = false, refreshOriginal = false;
            bool ownerMarker = false, ownerObserved = false;
            foreach (object command in commands)
            {
                int size = abi.Int(command, "TotalSizeInBytes");
                if (size <= 0 || size > ComponentSizeUpperBound + 1024 || abi.Int(command, "SortKey") != 0) throw Failure();
                recordBytes += size;
                string kind = Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!) ?? "";
                Type view = command.GetType();
                if (kind == "CreateEntity" && view == abi.Create)
                {
                    int created = abi.Int(command, "EntityIdentityIndex");
                    if (identity.HasValue || created >= 0 || abi.Int(command, "BatchCount") != 1 ||
                        !((EntityArchetype)abi.Value(command, "EntityArchetype", typeof(EntityArchetype))).Equals(expected))
                        throw Failure();
                    identity = created;
                    observe?.Invoke(new Command(kind, null, null, size, 0, 0));
                    continue;
                }
                bool isComponent = view == abi.Component && (kind == "AddComponent" || kind == "SetComponent");
                bool isEnabled = view == enabledView && kind == "SetComponentEnabled";
                if ((!isComponent && !isEnabled) || abi.Int(command, "BatchCount") != 1 ||
                    abi.Int(command, "IdentityIndex") != 0) throw Failure();
                var target = (Entity)abi.Value(command, "Entity", typeof(Entity));
                var index = (TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex));
                Type component = TypeManager.GetType(index);
                ref readonly TypeManager.TypeInfo info = ref TypeManager.GetTypeInfo(index);
                if (target.Index >= 0)
                {
                    if (!editing || target != original || !isComponent || kind != "AddComponent" ||
                        info.SizeInChunk != 0 || info.EntityOffsetCount != 0 ||
                        (short)abi.Value(command, "ComponentSize", typeof(short)) != 0 ||
                        (bool)abi.Value(command, "ValueRequiresEntityFixup", typeof(bool)) ||
                        abi.Value(command, "ComponentValue", typeof(object)) != null) throw Failure();
                    // These are the stock preview's two writes to the original.
                    // Verify their identity and leave both in the discarded buffer.
                    if (component == typeof(Hidden) && !hideOriginal) hideOriginal = true;
                    else if (component == typeof(BatchesUpdated) && !refreshOriginal) refreshOriginal = true;
                    else throw Failure();
                    continue;
                }
                if (!identity.HasValue || target.Index != identity.Value || version.HasValue && version.Value != target.Version) throw Failure();
                version = target.Version;
                if (isEnabled)
                {
                    byte enabled = (byte)abi.Value(command, "IsEnabled", typeof(byte));
                    if ((component != typeof(Game.Rendering.CustomMeshColor) && component != typeof(Decoration)) ||
                        !index.IsEnableable || info.EntityOffsetCount != 0 || enabled != 0 || !enabledTypes.Add(index))
                        throw Failure();
                    enabledWrites++;
                    observe?.Invoke(new Command(kind, component, false, size, 0, 0));
                    continue;
                }
                short componentSize = (short)abi.Value(command, "ComponentSize", typeof(short));
                bool requiresFixup = (bool)abi.Value(command, "ValueRequiresEntityFixup", typeof(bool));
                if (!index.IsComponentType || index.IsManagedComponent || index.IsSharedComponentType ||
                    index.IsBuffer || index.IsChunkComponent || index.HasNativeContainer ||
                    info.Category != TypeManager.TypeCategory.ComponentData || info.SizeInChunk is < 0 or > ComponentSizeUpperBound ||
                    componentSize != info.SizeInChunk || requiresFixup || !written.Add(index)) throw Failure();
                object? value = abi.Value(command, "ComponentValue", typeof(object));
                if (componentSize == 0 ? value != null : value == null || value.GetType() != component) throw Failure();
                if (component == typeof(PrefabRef))
                {
                    if (kind != "SetComponent" || value is not PrefabRef prefab || prefab.m_Prefab != creation.m_Prefab) throw Failure();
                    prefabObserved = true;
                }
                else if (component == typeof(Temp))
                {
                    if (kind != "AddComponent" || value is not Temp actual ||
                        !(upgradeParent ? MatchesFixedUpgradeParentTemp(actual, original) :
                            owner.HasValue ? MatchesFixedUpgradeTemp(actual) : MatchesRootTemp(actual, original))) throw Failure();
                    temp = actual;
                }
                else if (component == typeof(Owner))
                {
                    if (!owner.HasValue || kind != "AddComponent" || value is not Owner actual || actual.m_Owner != Entity.Null)
                        throw Failure();
                    ownerMarker = true;
                }
                else if (component == typeof(OwnerDefinition))
                {
                    if (kind != "AddComponent" || value is not OwnerDefinition actual || !MatchesOwner(owner, actual)) throw Failure();
                    ownerObserved = true;
                }
                else
                {
                    if (info.EntityOffsetCount != 0 &&
                        !(editing && value is UnderConstruction construction && construction.m_NewPrefab == Entity.Null)) throw Failure();
                    if (component == typeof(Transform))
                    {
                        if (kind != "SetComponent" || value is not Transform actual ||
                            !actual.m_Position.Equals(definition.m_Position) || !actual.m_Rotation.Equals(definition.m_Rotation))
                            throw Failure();
                        transform = actual;
                    }
                    else if (component == typeof(Elevation) && value is Elevation placed) elevation = placed;
                    else if (component == typeof(Secondary)) secondary = true;
                }
                componentWrites++;
                observe?.Invoke(new Command(kind, component, value, size, componentSize, info.EntityOffsetCount));
            }
            if (!identity.HasValue || !version.HasValue || !prefabObserved || !temp.HasValue || !transform.HasValue ||
                owner.HasValue && (!ownerMarker || !ownerObserved) ||
                editing && (!hideOriginal || !refreshOriginal))
                throw Failure();
            return new Result(creation.m_Prefab, expected, transform.Value, temp.Value, identity.Value, version.Value,
                1 + componentWrites + enabledWrites, recordBytes, componentWrites, enabledWrites, elevation, secondary);
        }

        internal static bool MatchesOwner(OwnerDefinition? expected, OwnerDefinition actual) => expected is { } owner &&
            owner.m_Prefab == actual.m_Prefab && owner.m_Position.Equals(actual.m_Position) && owner.m_Rotation.Equals(actual.m_Rotation);

        internal static bool MatchesRootTemp(Temp temp, Entity original) => temp.m_Original == original &&
            math.isfinite(temp.m_CurvePosition) && (original == Entity.Null
                ? temp.m_Flags == (TempFlags.Create | TempFlags.Essential) && temp.m_Cost == temp.m_Value
                : temp.m_Flags == (TempFlags.Modify | TempFlags.Essential) && temp.m_Cost >= 0 && temp.m_Value >= 0);

        internal static bool MatchesFixedUpgradeTemp(Temp temp) => temp.m_Cost >= 0 && MatchesRootTemp(temp, Entity.Null);

        internal static bool IsFixedUpgradeParent(CreationDefinition creation, Entity parent) =>
            parent != Entity.Null && creation.m_Original == parent && creation.m_Flags == (CreationFlags.Upgrade | CreationFlags.Parent) &&
            creation.m_Owner == Entity.Null && creation.m_Attached == Entity.Null && creation.m_SubPrefab == Entity.Null;

        internal static bool MatchesFixedUpgradeParentTemp(Temp temp, Entity parent) =>
            parent != Entity.Null && temp.m_Original == parent && temp.m_Cost == 0 && temp.m_Value >= 0 &&
            temp.m_Flags == (TempFlags.Upgrade | TempFlags.Parent | TempFlags.Essential) && math.isfinite(temp.m_CurvePosition);

        internal readonly struct Result
        {
            internal readonly Entity Prefab;
            internal readonly EntityArchetype Archetype;
            internal readonly Transform Transform;
            internal readonly Temp Temp;
            internal readonly int Identity, Version, CommandCount, RecordBytes, ComponentWrites, EnabledWrites;
            internal readonly Elevation? Elevation;
            internal readonly bool Secondary;

            internal Result(Entity prefab, EntityArchetype archetype, Transform transform, Temp temp, int identity, int version, int commandCount,
                int recordBytes, int componentWrites, int enabledWrites, Elevation? elevation, bool secondary)
            {
                Prefab = prefab; Archetype = archetype; Transform = transform; Temp = temp; Identity = identity; Version = version;
                CommandCount = commandCount; RecordBytes = recordBytes; ComponentWrites = componentWrites;
                EnabledWrites = enabledWrites; Elevation = elevation; Secondary = secondary;
            }
        }

        internal readonly struct Command
        {
            internal readonly string Kind;
            internal readonly Type? Component;
            internal readonly object? Value;
            internal readonly int RecordBytes, ComponentSize, EntityOffsetCount;
            internal Command(string kind, Type? component, object? value, int recordBytes, int componentSize, int entityOffsetCount)
            {
                Kind = kind; Component = component; Value = value; RecordBytes = recordBytes;
                ComponentSize = componentSize; EntityOffsetCount = entityOffsetCount;
            }
        }

        private static InvalidOperationException Failure() => new("OBJECT_GENERATION_COMMANDS_UNQUALIFIED");
    }
}
