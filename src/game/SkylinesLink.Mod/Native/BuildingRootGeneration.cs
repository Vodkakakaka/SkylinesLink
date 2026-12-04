using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Entities;
using Game.Common;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed class BuildingRootGeneration
    {
        private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly Lazy<BuildingRootGeneration?> current = new(Bind);
        private readonly Type jobType;
        private readonly MethodInfo create;
        private readonly FieldInfo frame, seed, economy, output;
        private readonly (FieldInfo Field, MethodInfo Lookup)[] lookups;
        private readonly MethodBase[] patchSites;

        private BuildingRootGeneration(Type jobType, MethodInfo create, FieldInfo frame, FieldInfo seed, FieldInfo economy,
            FieldInfo output, (FieldInfo, MethodInfo)[] lookups, MethodBase[] patchSites)
        {
            this.jobType = jobType;
            this.create = create;
            this.frame = frame;
            this.seed = seed;
            this.economy = economy;
            this.output = output;
            this.lookups = lookups;
            this.patchSites = patchSites;
        }

        internal static BuildingRootGeneration? Current => current.Value;

        internal NativeBuildingRootCommands.Result Generate(ObjectDefinitionProducer source, CreationDefinition creation,
            ObjectDefinition definition, RandomSeed random, Action requireScope, Action<NativeBuildingRootCommands.Command>? observe = null) =>
            GenerateCore(source, creation, definition, random, requireScope, observe, null);

        internal NativeBuildingRootCommands.Result GenerateFixedUpgrade(ObjectDefinitionProducer source,
            NativeDefinitionCommands.Target upgrade, Action requireScope, Action<NativeBuildingRootCommands.Command>? observe = null) =>
            GenerateCore(source, upgrade.Creation, upgrade.Object, default, requireScope, observe, upgrade.Owner);

        internal NativeBuildingRootCommands.Result GenerateFixedUpgradeParent(ObjectDefinitionProducer source,
            NativeDefinitionCommands.Target parent, OwnerDefinition owner, Action requireScope, Action<NativeBuildingRootCommands.Command> observe)
        {
            requireScope();
            var creation = parent.Creation;
            if (creation.m_Prefab != Entity.Null || !NativeBuildingRootCommands.IsFixedUpgradeParent(creation, source.CapturedFixedUpgradeOwner) ||
                !NativeBuildingUpgrades.MatchesParent(source.World.EntityManager, creation.m_Original, owner))
                throw new InvalidOperationException("BUILDING_UPGRADE_PARENT_UNCONFIRMED");
            // GenerateObjectsSystem fills a missing prefab from the original before its creation job.
            creation.m_Prefab = owner.m_Prefab;
            return GenerateCore(source, creation, parent.Object, default, requireScope, observe, null, upgradeParent: true);
        }

        private NativeBuildingRootCommands.Result GenerateCore(ObjectDefinitionProducer source, CreationDefinition creation,
            ObjectDefinition definition, RandomSeed random, Action requireScope, Action<NativeBuildingRootCommands.Command>? observe,
            OwnerDefinition? owner, bool upgradeParent = false)
        {
            requireScope();
            var world = source.World;
            var prefab = creation.m_Prefab;
            var parent = source.CapturedFixedUpgradeOwner;
            var original = upgradeParent ? parent : source.CapturedOriginal;
            if (!NativeConstructionBuild.DirectObjectGeneration || world is not { IsCreated: true } ||
                !ReferenceEquals(world.GetExistingSystemManaged<ObjectDefinitionProducer>(), source) ||
                !source.CompletionObserved || !upgradeParent && source.CapturedPrefab != prefab ||
                (owner.HasValue || upgradeParent) != (parent != Entity.Null) || owner.HasValue && original != Entity.Null ||
                world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation ||
                world.GetExistingSystemManaged<ToolSystem>()?.actionMode != Game.GameMode.Game ||
                !(upgradeParent ? NativeBuildingRootCommands.IsFixedUpgradeParent(creation, parent) :
                    original == Entity.Null ? NativeDefinitionCommands.Detached(creation) && creation.m_SubPrefab == Entity.Null :
                    NativeDefinitionCommands.RelocatesDetachedRoot(creation, original)))
                throw new InvalidOperationException("BUILDING_ROOT_SOURCE_UNQUALIFIED");

            var entities = world.EntityManager;
            if (!NativePlacementAssets.IsRegisteredEntity(entities, prefab) ||
                !owner.HasValue && (!entities.HasComponent<BuildingData>(prefab) || !entities.HasComponent<ObjectGeometryData>(prefab)) ||
                !entities.TryGetComponent<ObjectData>(prefab, out var data) || !data.m_Archetype.Valid ||
                data.m_Archetype.TypesCount is < 1 or > 256 ||
                entities.HasComponent<MovingObjectData>(prefab) || entities.HasComponent<StackData>(prefab) ||
                entities.TryGetBuffer<PlaceholderObjectElement>(prefab, true, out var variants) && variants.Length != 0 ||
                definition.m_IsDecoration)
                throw new InvalidOperationException("BUILDING_ROOT_PREFAB_UNQUALIFIED");
            if (owner is { } parentDefinition && (!NativeBuildingUpgrades.MatchesParent(entities, parent, parentDefinition) ||
                entities.HasComponent<PlaceableObjectData>(prefab) || !entities.HasComponent<ServiceUpgradeData>(prefab)))
                throw new InvalidOperationException("BUILDING_UPGRADE_PARENT_UNCONFIRMED");
            if (original != Entity.Null && (!entities.Exists(original) ||
                !entities.TryGetComponent<PrefabRef>(original, out var moving) || moving.m_Prefab != prefab ||
                entities.HasComponent<Game.Objects.Stopped>(original)))
                throw new InvalidOperationException("BUILDING_ROOT_ORIGINAL_CHANGED");
            if (!DefinitionProducerPatchProbe.ObserveMethods(patchSites, true, "BUILDING_ROOT_GENERATION", allowMissingHarmony: true).Qualified)
                throw new InvalidOperationException("BUILDING_ROOT_PATCH_UNQUALIFIED");

            using var parameters = entities.CreateEntityQuery(ComponentType.ReadOnly<EconomyParameterData>());
            if (parameters.CalculateEntityCount() != 1)
                throw new InvalidOperationException("BUILDING_ROOT_ECONOMY_UNAVAILABLE");
            entities.CompleteDependencyBeforeRO<EconomyParameterData>();
            using var commands = new EntityCommandBuffer(Allocator.TempJob);
            var job = Activator.CreateInstance(jobType)!;
            object[] readOnly = { true };
            foreach (var binding in lookups) binding.Field.SetValue(job, binding.Lookup.Invoke(source, readOnly));
            frame.SetValue(job, simulation.frameIndex);
            seed.SetValue(job, random);
            economy.SetValue(job, parameters.GetSingleton<EconomyParameterData>());
            output.SetValue(job, commands.AsParallelWriter());
            source.CompleteReadDependencies();
            requireScope();

            // Read the newly generated Temp without playing any commands. Only
            // a fixed upgrade supplies a confirmed parent definition.
            create.Invoke(job, new object[] { 0, creation, owner.GetValueOrDefault(), definition, Entity.Null });
            requireScope();
            return NativeBuildingRootCommands.Read(commands, NativeDefinitionCommands.Abi.ForDirectObjectGeneration(),
                creation, definition, data.m_Archetype, observe, owner);
        }

        private static BuildingRootGeneration? Bind()
        {
            if (!NativeConstructionBuild.DirectObjectGeneration) return null;
            try
            {
                var job = typeof(GenerateObjectsSystem).GetNestedType("CreateObjectsJob", BindingFlags.NonPublic);
                if (job == null || !job.IsValueType) return null;
                var method = job.GetMethod("CreateObject", Declared, null,
                    new[] { typeof(int), typeof(CreationDefinition), typeof(OwnerDefinition), typeof(ObjectDefinition), typeof(Entity) }, null);
                if (method == null || method.IsStatic || method.ReturnType != typeof(void)) return null;
                var frame = Field("m_SimulationFrame", typeof(uint));
                var seed = Field("m_RandomSeed", typeof(RandomSeed));
                var economy = Field("m_EconomyParameterData", typeof(EconomyParameterData));
                var output = Field("m_CommandBuffer", typeof(EntityCommandBuffer.ParallelWriter));
                var reads = new List<(FieldInfo, MethodInfo)>();
                foreach (var field in job.GetFields(Declared))
                {
                    if (!field.FieldType.IsGenericType) continue;
                    var type = field.FieldType.GetGenericTypeDefinition();
                    var name = type == typeof(ComponentLookup<>) ? nameof(SystemBase.GetComponentLookup) :
                        type == typeof(BufferLookup<>) ? nameof(SystemBase.GetBufferLookup) : null;
                    if (name == null) continue;
                    if (field.IsInitOnly || field.IsStatic || !field.IsDefined(typeof(ReadOnlyAttribute), false)) return null;
                    var lookup = typeof(SystemBase).GetMethod(name, BindingFlags.Instance | BindingFlags.Public,
                        null, new[] { typeof(bool) }, null)?.MakeGenericMethod(field.FieldType.GetGenericArguments());
                    if (lookup?.ReturnType != field.FieldType) return null;
                    reads.Add((field, lookup));
                }
                var getRandom = typeof(RandomSeed).GetMethod(nameof(RandomSeed.GetRandom), new[] { typeof(int) });
                if (reads.Count != 36 || getRandom == null) return null;
                var methods = new List<MethodBase>(job.GetMethods(Declared)) { getRandom };
                return new BuildingRootGeneration(job, method, frame, seed, economy, output, reads.ToArray(), methods.ToArray());

                FieldInfo Field(string name, Type type)
                {
                    var field = job.GetField(name, Declared);
                    return field != null && field.FieldType == type && !field.IsInitOnly && !field.IsStatic
                        ? field : throw new InvalidOperationException("BUILDING_ROOT_FIELD_UNQUALIFIED");
                }
            }
            catch (Exception) { return null; }
        }
    }
}
