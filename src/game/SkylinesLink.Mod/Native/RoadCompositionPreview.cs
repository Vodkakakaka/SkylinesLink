using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    // The stock buffer also contains writes to the registered prefab cache.
    // Read its exact declarations, then initialize only this preview's entities.
    internal sealed class RoadCompositionPreview
    {
        private readonly World world;
        private NativeEntityBatch? entities;
        private NativeSystemRegistration<RoadCompositionInitialization>? initialization;
        private Entity prefab;
        private Dictionary<Entity, Composition>? selected;
        private HashSet<CompositionFlags>? newMasks;
        private int cacheLength;

        internal RoadCompositionPreview(World world) => this.world = world;
        internal bool MayHaveReaders => initialization?.Instance.MayHaveReaders == true;

        internal bool Prepare(EntityCommandBuffer buffer, Entity prefab, Entity[] edges, Func<bool> isCurrent,
            Dictionary<Entity, (float Width, bool Node)> widths, bool preparePublication)
        {
            if (!isCurrent() || edges.Length is < 1 or > 32 ||
                world.GetExistingSystemManaged<RoadCompositionInitialization>() != null) return false;
            var manager = world.EntityManager;
            var asset = manager.GetComponentData<NetGeometryData>(prefab);
            var cache = manager.GetBuffer<NetGeometryComposition>(prefab, true);
            cacheLength = cache.Length;
            var abi = NativeDefinitionCommands.Abi.ForRoadDefinitions();
            var commands = (Array)abi.Commands.GetValue(abi.Constructor.Invoke(new object[] { buffer }))!;
            if (commands.Length < 6 || commands.Length > 19 * edges.Length) return false;

            var declarations = new Dictionary<Entity, (EntityArchetype Archetype, NetCompositionData Data,
                NetCompositionPiece[] Pieces, bool Terrain)>();
            var bindings = new Dictionary<Entity, Composition>();
            var masks = new HashSet<CompositionFlags>();
            var layout = new NativeDefinitionCommands.BufferCommandLayout<NetCompositionPiece>(abi);
            int remainingPieces = 4096;
            int position = 0;
            while (position < commands.Length)
            {
                object command = commands.GetValue(position++)!;
                if (Kind(command) != "CreateEntity")
                {
                    var edge = Target(command);
                    if (Array.IndexOf(edges, edge) < 0 || bindings.ContainsKey(edge)) return false;
                    bindings.Add(edge, Component<Composition>(command, "SetComponent", edge));
                    continue;
                }
                if (command.GetType() != abi.Create || abi.Int(command, "BatchCount") != 1 ||
                    commands.Length - position < 4 || declarations.Count >= 3 * edges.Length) return false;
                int identity = abi.Int(command, "EntityIdentityIndex");
                var entry = Component<NetGeometryComposition>(commands.GetValue(position++)!, "AppendToBuffer", prefab);
                var deferred = entry.m_Composition;
                if (identity >= 0 || deferred.Index != identity || declarations.ContainsKey(deferred) || !masks.Add(entry.m_Mask))
                    return false;
                foreach (var registered in cache) if (registered.m_Mask == entry.m_Mask) return false;
                if (Component<PrefabRef>(commands.GetValue(position++)!, "SetComponent", deferred).m_Prefab != prefab) return false;
                var data = Component<NetCompositionData>(commands.GetValue(position++)!, "SetComponent", deferred);
                if (!data.Equals(new NetCompositionData { m_Flags = entry.m_Mask })) return false;
                var archetype = (EntityArchetype)abi.Value(command, "EntityArchetype", typeof(EntityArchetype));
                bool node = (data.m_Flags.m_General & CompositionFlags.General.Node) != 0;
                if (!archetype.Equals(node ? asset.m_NodeCompositionArchetype : asset.m_EdgeCompositionArchetype)) return false;
                var pieces = ReadPieces(commands.GetValue(position++)!, deferred);
                bool terrain = position < commands.Length && Kind(commands.GetValue(position)!) == "AddComponent";
                if (terrain && !Component<TerrainComposition>(commands.GetValue(position++)!, "AddComponent", deferred).Equals(default(TerrainComposition)))
                    return false;
                declarations.Add(deferred, (archetype, data, pieces, terrain));
            }
            if (declarations.Count == 0 || bindings.Count == 0 || cacheLength + masks.Count > 256 || !isCurrent()) return false;

            var referenced = new HashSet<Entity>();
            foreach (var selected in bindings.Values)
                if (!Admit(selected.m_Edge, false) || !Admit(selected.m_StartNode, true) || !Admit(selected.m_EndNode, true)) return false;
            if (referenced.Count != declarations.Count) return false;

            entities = NativeEntityBatch.ForDefinitions(world, declarations.Count);
            var materialized = new Dictionary<Entity, Entity>(declarations.Count);
            foreach (var declaration in declarations)
            {
                var value = declaration.Value;
                var scoped = MakePrivate(manager, value.Archetype, value.Terrain);
                var instance = entities.Create(materialized.Count, scoped);
                manager.SetComponentData(instance, new PrefabRef(prefab));
                manager.SetComponentData(instance, value.Data);
                manager.GetBuffer<NetCompositionPiece>(instance).CopyFrom(value.Pieces);
                materialized.Add(declaration.Key, instance);
            }
            initialization = new NativeSystemRegistration<RoadCompositionInitialization>(world, new RoadCompositionInitialization());
            initialization.Add();
            if (!isCurrent() || !initialization.Instance.Run(materialized.Count)) return false;
            foreach (var pair in materialized)
            {
                var data = manager.GetComponentData<NetCompositionData>(pair.Value);
                bool node = (data.m_Flags.m_General & CompositionFlags.General.Node) != 0;
                if (data.m_Flags != declarations[pair.Key].Data.m_Flags || !NativeRoadComposition.ValidWidth(data.m_Width, node)) return false;
                widths.Add(pair.Value, (data.m_Width, node));
            }
            if (preparePublication)
            {
                this.prefab = prefab;
                newMasks = masks;
                selected = new Dictionary<Entity, Composition>(bindings.Count);
            }
            foreach (var pair in bindings)
            {
                var value = pair.Value;
                value.m_Edge = Resolve(value.m_Edge);
                value.m_StartNode = Resolve(value.m_StartNode);
                value.m_EndNode = Resolve(value.m_EndNode);
                manager.SetComponentData(pair.Key, value);
                selected?.Add(pair.Key, value);
            }
            return isCurrent();

            bool Admit(Entity target, bool node)
            {
                if (target.Index > 0)
                    return NativeRoadComposition.TryWidth(manager, widths, target, node, out _) &&
                        manager.GetComponentData<PrefabRef>(target).m_Prefab == prefab;
                if (!declarations.TryGetValue(target, out var value) ||
                    ((value.Data.m_Flags.m_General & CompositionFlags.General.Node) != 0) != node) return false;
                referenced.Add(target);
                return true;
            }
            Entity Resolve(Entity value) => value.Index < 0 ? materialized[value] : value;
            string Kind(object command) => Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!) ?? "";
            Entity Target(object command) => (Entity)abi.Value(command, "Entity", typeof(Entity));
            T Component<T>(object command, string kind, Entity target) where T : unmanaged
            {
                if (command.GetType() != abi.Component || Kind(command) != kind ||
                    (TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex)) != TypeManager.GetTypeIndex<T>() ||
                    abi.Int(command, "BatchCount") != 1 || Target(command) != target) throw Unconfirmed();
                object value = abi.Value(command, "ComponentValue", typeof(object));
                if (value is T typed) return typed;
                if (value == null && TypeManager.GetTypeInfo(TypeManager.GetTypeIndex<T>()).SizeInChunk == 0) return default;
                throw Unconfirmed();
            }
            NetCompositionPiece[] ReadPieces(object command, Entity target)
            {
                if (command.GetType() != abi.Buffer || Kind(command) != "SetBuffer" || Target(command) != target ||
                    (TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex)) != TypeManager.GetTypeIndex<NetCompositionPiece>())
                    throw Unconfirmed();
                var header = layout.BorrowHeader(command, abi.Int(command, "TotalSizeInBytes"), abi, allowEntityReferences: true);
                var allocation = Marshal.ReadIntPtr(header);
                int length = Marshal.ReadInt32(header, 8), capacity = Marshal.ReadInt32(header, 12);
                if (length < 0 || length > 256 || length > remainingPieces || capacity < length ||
                    (allocation == IntPtr.Zero ? capacity != layout.InlineCapacity : capacity <= layout.InlineCapacity || (allocation.ToInt64() & 3) != 0))
                    throw Unconfirmed();
                remainingPieces -= length;
                var result = new NetCompositionPiece[length];
                var data = allocation == IntPtr.Zero ? IntPtr.Add(header, NativeDefinitionCommands.BufferCommandLayout<NetCompositionPiece>.HeaderSize) : allocation;
                for (int index = 0; index < length; index++)
                {
                    var piece = Marshal.PtrToStructure<NetCompositionPiece>(IntPtr.Add(data, index * layout.Stride));
                    if (!NativePlacementAssets.IsRegisteredEntity(manager, piece.m_Piece) ||
                        !manager.HasComponent<NetPieceData>(piece.m_Piece) || !math.all(math.isfinite(piece.m_Offset)) ||
                        !math.all(math.isfinite(piece.m_Size))) throw Unconfirmed();
                    result[index] = piece;
                }
                return result;
            }
        }

        internal bool CanPublish()
        {
            if (selected == null || newMasks == null ||
                world.GetExistingSystemManaged<NetCompositionSystem>() is not { Enabled: true } ||
                world.GetExistingSystemManaged<NetCompositionMeshRefSystem>() is not { Enabled: true } ||
                !world.EntityManager.TryGetBuffer<NetGeometryComposition>(prefab, true, out var cache) ||
                cache.Length != cacheLength) return false;
            foreach (var row in cache) if (newMasks.Contains(row.m_Mask)) return false;
            return true;
        }

        internal void Publish(EntityCommandBuffer buffer)
        {
            if (selected is not { } bindings || newMasks is not { } masks) throw Unconfirmed();
            var manager = world.EntityManager;
            buffer.Playback(manager);
            var cache = manager.GetBuffer<NetGeometryComposition>(prefab, true);
            if (cache.Length != cacheLength + masks.Count) throw Unconfirmed();
            var published = new Dictionary<CompositionFlags, Entity>(masks.Count);
            for (int i = cacheLength; i < cache.Length; i++)
            {
                var row = cache[i];
                if (!masks.Contains(row.m_Mask) || published.ContainsKey(row.m_Mask) ||
                    !manager.HasComponent<Created>(row.m_Composition) || manager.HasComponent<Disabled>(row.m_Composition) ||
                    !manager.TryGetComponent<PrefabRef>(row.m_Composition, out var owner) || owner.m_Prefab != prefab ||
                    !manager.TryGetComponent<NetCompositionData>(row.m_Composition, out var data) || data.m_Flags != row.m_Mask)
                    throw Unconfirmed();
                published.Add(row.m_Mask, row.m_Composition);
            }
            foreach (var pair in bindings)
            {
                var actual = manager.GetComponentData<Composition>(pair.Key);
                if (!Matches(actual.m_Edge, pair.Value.m_Edge) || !Matches(actual.m_StartNode, pair.Value.m_StartNode) ||
                    !Matches(actual.m_EndNode, pair.Value.m_EndNode)) throw Unconfirmed();
            }

            bool Matches(Entity actual, Entity expected) => !manager.HasComponent<RoadPreviewComposition>(expected) ? actual == expected :
                manager.TryGetComponent<NetCompositionData>(expected, out var data) &&
                published.TryGetValue(data.m_Flags, out var shared) && shared == actual;
        }

        private static EntityArchetype MakePrivate(EntityManager manager, EntityArchetype archetype, bool terrain)
        {
            if (!archetype.Valid || archetype.TypesCount is < 1 or > 32) throw Unconfirmed();
            using var original = archetype.GetComponentTypes(Allocator.Temp);
            var components = new List<ComponentType>(original.Length + 3);
            var terrainType = TypeManager.GetTypeIndex<TerrainComposition>();
            foreach (var component in original)
            {
                var type = component.TypeIndex;
                if (type.IsManagedType || type.IsSharedComponentType || type.HasNativeContainer ||
                    type.IsChunkComponent || type.IsCleanupComponent || type.IsCleanupBufferComponent ||
                    type == TypeManager.GetTypeIndex<LinkedEntityGroup>() || type == TypeManager.GetTypeIndex<Disabled>()) throw Unconfirmed();
                if (type == terrainType) terrain = false;
                components.Add(component);
            }
            if (terrain) components.Add(ComponentType.ReadWrite<TerrainComposition>());
            components.Add(ComponentType.ReadWrite<Disabled>());
            components.Add(ComponentType.ReadWrite<RoadPreviewComposition>());
            return NativeEntityArchetypes.Create(manager, components.ToArray());
        }

        internal bool Release()
        {
            if (MayHaveReaders) return false;
            try
            {
                initialization?.Destroy();
                var manager = world.EntityManager;
                entities?.ReleaseBySlot(slot => {
                    var entity = entities.EntityAt(slot);
                    if (manager.Exists(entity) && (!manager.HasComponent<RoadPreviewComposition>(entity) ||
                        !manager.HasComponent<Disabled>(entity))) throw Unconfirmed();
                });
                return initialization?.PhysicalReleased != false && entities?.ResourcesReleased != false;
            }
            catch (Exception) { return false; }
        }

        private static InvalidOperationException Unconfirmed() => new("COMPOSITION_OUTPUT_UNCONFIRMED");
    }

    internal struct RoadPreviewComposition : IComponentData { }

    [DisableAutoCreation]
    public sealed partial class RoadCompositionInitialization : NetCompositionSystem
    {
        private EntityQuery input;
        private bool ran;
        internal bool MayHaveReaders { get; private set; }

        protected override void OnCreate()
        {
            Enabled = false;
            input = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<RoadPreviewComposition>(), ComponentType.ReadOnly<Disabled>(),
                    ComponentType.ReadWrite<NetCompositionData>(), ComponentType.ReadWrite<NetCompositionPiece>(),
                    ComponentType.ReadOnly<NetCompositionMeshRef>(), ComponentType.ReadOnly<Created>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
            var field = typeof(NetCompositionSystem).GetField("m_CompositionQuery", BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(EntityQuery) || field.IsInitOnly)
                throw new InvalidOperationException("Unrecognized road composition initialization ABI.");
            field.SetValue(this, input);
        }

        internal bool Run(int expected)
        {
            if (input.CalculateEntityCount() != expected) return false;
            Enabled = true;
            try { Update(); }
            finally { Enabled = false; }
            return ran;
        }

        protected override void OnUpdate()
        {
            MayHaveReaders = true;
            base.OnUpdate();
            Dependency.Complete();
            MayHaveReaders = false;
            ran = true;
        }
    }
}
