using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Core;
using Colossal.Entities;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Objects;
using Game.Prefabs;
using Game.Rendering;
using Game.Simulation;
using Game.Tools;
using Game.Triggers;
using Game.Vehicles;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Animation = Game.Tools.Animation;

namespace SkylinesLink.Mod.Native
{
    // Each call checks one detached root before entering the stock chunk job.
    internal sealed partial class BuildingRootApply
    {
        private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly Lazy<BuildingRootApply?> current = new(Bind);
        private readonly MethodInfo execute;
        private readonly Dictionary<string, FieldInfo> fields;
        private readonly MethodBase[] patchSites;

        private BuildingRootApply(MethodInfo execute, Dictionary<string, FieldInfo> fields, MethodBase[] patchSites)
        { this.execute = execute; this.fields = fields; this.patchSites = patchSites; }

        internal static BuildingRootApply? Current => current.Value;

        internal (int Commands, TriggerAction Trigger) Prepare(ObjectDefinitionProducer carrier, Entity root,
            NativeBuildingRootCommands.Result generated, EntityCommandBuffer output, Action requireScope,
            BuildingRootValidation.AttachmentOwner owner = default)
        {
            requireScope();
            var world = carrier.World;
            if (!MainThreadDispatcher.isMainThread || world is not { IsCreated: true } ||
                !ReferenceEquals(world.GetExistingSystemManaged<ObjectDefinitionProducer>(), carrier) ||
                !carrier.CompletionObserved || carrier.CapturedPrefab != generated.Prefab || carrier.CapturedOriginal != Entity.Null ||
                (owner.Direct != Entity.Null && owner.Direct != root) || carrier.CapturedFixedUpgradeOwner != owner.Parent ||
                world.GetExistingSystemManaged<ToolSystem>()?.actionMode != GameMode.Game ||
                world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation ||
                world.GetExistingSystemManaged<InstanceCountSystem>() is not { } counts ||
                !output.IsCreated || !output.IsEmpty)
                throw new InvalidOperationException("BUILDING_ROOT_APPLY_SOURCE_UNAVAILABLE");

            if (!DefinitionProducerPatchProbe.ObserveMethods(patchSites, true, "BUILDING_ROOT_APPLY", allowMissingHarmony: true).Qualified)
                throw new InvalidOperationException("BUILDING_ROOT_APPLY_PATCH_UNSUPPORTED");

            var entities = world.EntityManager;
            RequireRoot(entities, root, generated, owner: owner);
            var map = counts.GetInstanceCounts(true, out var writer);
            if (!map.IsCreated || !writer.IsCompleted) throw new InvalidOperationException("BUILDING_ROOT_APPLY_COUNT_UNAVAILABLE");
            writer.Complete();
            map.TryGetValue(generated.Prefab, out int instances);

            var frame = simulation.frameIndex;
            var temporary = new ComponentTypeSet(ComponentType.ReadWrite<Temp>(), ComponentType.ReadWrite<Animation>(),
                ComponentType.ReadWrite<BackSide>());
            var created = new ComponentTypeSet(ComponentType.ReadWrite<Applied>(), ComponentType.ReadWrite<Created>(),
                ComponentType.ReadWrite<Updated>());
            using var triggers = new NativeQueue<TriggerAction>(Allocator.TempJob);
            var work = Activator.CreateInstance(execute.DeclaringType!)!;
            Set("m_EntityType", carrier.GetEntityTypeHandle());
            Set("m_TempType", carrier.GetComponentTypeHandle<Temp>(true));
            Set("m_TransformType", carrier.GetComponentTypeHandle<Transform>(true));
            Set("m_AttachedType", carrier.GetComponentTypeHandle<Attached>(true));
            Set("m_PrefabRefData", carrier.GetComponentLookup<PrefabRef>(true));
            Set("m_OwnerData", carrier.GetComponentLookup<Owner>(true));
            Set("m_TempData", carrier.GetComponentLookup<Temp>(true));
            Set("m_ParkedCarData", carrier.GetComponentLookup<ParkedCar>(true));
            Set("m_ParkedTrainData", carrier.GetComponentLookup<ParkedTrain>(true));
            Set("m_StaticData", carrier.GetComponentLookup<Static>(true));
            Set("m_SwayingData", carrier.GetComponentLookup<Swaying>(true));
            Set("m_StoppedData", carrier.GetComponentLookup<Stopped>(true));
            Set("m_TransformFrames", carrier.GetBufferLookup<TransformFrame>(true));
            Set("m_SimulationFrame", frame);
            Set("m_AppliedTypes", created);
            Set("m_TempAnimationTypes", temporary);
            Set("m_InstanceCounts", map);
            Set("m_CommandBuffer", output.AsParallelWriter());
            Set("m_TriggerBuffer", triggers.AsParallelWriter());
            carrier.CompleteReadDependencies();
            requireScope();
            var chunk = RequireRoot(entities, root, generated, owner: owner);
            bool removeInterpolated = entities.HasComponent<Stopped>(root) ||
                entities.HasComponent<Static>(root) && !entities.HasComponent<Swaying>(root) && !entities.HasBuffer<TransformFrame>(root);
            // The known stock method ignores the enabled mask and walks the chunk.
            // RequireRoot proves the chunk is exactly this entity.
            execute.Invoke(work, new object[] { chunk, 0, false, default(v128) });
            requireScope();
            RequireRoot(entities, root, generated, owner: owner);
            int commands = NativeApplyCommands.MatchObject(output, root, generated.Temp.m_Cost, frame, removeInterpolated, temporary, created);
            if (commands == 0 || simulation.frameIndex != frame || triggers.Count != 1 || !triggers.TryDequeue(out var action) ||
                !MatchesTrigger(action, generated.Prefab, root, instances))
                throw new InvalidOperationException("BUILDING_ROOT_APPLY_OUTPUT_UNCONFIRMED");
            return (commands, action);

            void Set<T>(string name, T value) where T : struct
            {
                var field = fields[name];
                if (field.FieldType != typeof(T)) throw new InvalidOperationException("BUILDING_ROOT_APPLY_FIELD_UNSUPPORTED");
                field.SetValue(work, value);
            }
        }

        internal static ArchetypeChunk RequireRoot(EntityManager entities, Entity root, NativeBuildingRootCommands.Result generated,
            bool relocating = false, BuildingRootValidation.AttachmentOwner owner = default, bool upgradingParent = false)
        {
            bool owned = owner.Direct != Entity.Null;
            if (root == Entity.Null || !entities.Exists(root) || !entities.HasComponent<Disabled>(root) ||
                !entities.HasComponent<Game.Objects.Object>(root) || entities.HasComponent<Attached>(root) ||
                (owned ? relocating || upgradingParent || owner.Direct != root || owner.Parent == Entity.Null ||
                    !owner.Matches(entities) || !entities.HasComponent<Game.Buildings.ServiceUpgrade>(root) :
                    !entities.HasComponent<Building>(root) || entities.HasComponent<Owner>(root)) ||
                entities.HasComponent<ParkedCar>(root) || entities.HasComponent<ParkedTrain>(root) ||
                entities.HasComponent<Deleted>(root) || entities.HasComponent<Applied>(root) || entities.HasComponent<Recent>(root) ||
                !entities.TryGetComponent<Temp>(root, out var temp) || !temp.Equals(generated.Temp) ||
                (temp.m_Original != Entity.Null) != (relocating || upgradingParent) ||
                !(upgradingParent ? NativeBuildingRootCommands.MatchesFixedUpgradeParentTemp(temp, generated.Temp.m_Original) :
                    NativeBuildingRootCommands.MatchesRootTemp(temp, generated.Temp.m_Original)) || temp.m_Cost < 0 ||
                !entities.TryGetComponent<PrefabRef>(root, out var prefab) || prefab.m_Prefab != generated.Prefab ||
                !NativePlacementAssets.IsRegisteredEntity(entities, prefab.m_Prefab) ||
                !entities.TryGetComponent<Transform>(root, out var transform) || !transform.Equals(generated.Transform))
                throw new InvalidOperationException("BUILDING_ROOT_APPLY_INPUT_CHANGED");
            var chunk = entities.GetChunk(root);
            if (chunk.Count != 1) throw new InvalidOperationException("BUILDING_ROOT_APPLY_COHORT_UNCONFIRMED");
            return chunk;
        }

        internal static bool MatchesTrigger(TriggerAction action, Entity prefab, Entity root, int priorInstances) =>
            priorInstances >= 0 && action.m_TriggerType == TriggerType.ObjectCreated && action.m_TriggerPrefab == prefab &&
            action.m_PrimaryTarget == root && action.m_SecondaryTarget == root && action.m_Value == (float)priorInstances;

        private static BuildingRootApply? Bind()
        {
            if (!NativeConstructionBuild.DirectObjectApply) return null;
            try
            {
                if (FindChunkExecute("HandleTempEntitiesJob") is not { DeclaringType: { } job } execute) return null;
                var fields = new Dictionary<string, FieldInfo>();
                foreach (var field in job.GetFields(Declared))
                {
                    if (field.IsStatic || field.IsInitOnly) return null;
                    fields.Add(field.Name, field);
                }
                var methods = new List<MethodBase>(job.GetMethods(Declared));
                var counts = typeof(InstanceCountSystem).GetMethod("GetInstanceCounts", Declared, null,
                    new[] { typeof(bool), typeof(JobHandle).MakeByRefType() }, null);
                if (counts?.ReturnType != typeof(NativeParallelHashMap<Entity, int>)) return null;
                methods.Add(counts);
                return new BuildingRootApply(execute, fields, methods.ToArray()) {
                    originalLookups = BindOriginalLookups(fields.Values)
                };
            }
            catch (Exception) { return null; }
        }

        private static MethodInfo? FindChunkExecute(string name)
        {
            var job = typeof(ApplyObjectsSystem).GetNestedType(name, BindingFlags.NonPublic);
            if (job is not { IsValueType: true } || !typeof(IJobChunk).IsAssignableFrom(job)) return null;
            var method = job.GetMethod("Execute", Declared, null,
                new[] { typeof(ArchetypeChunk).MakeByRefType(), typeof(int), typeof(bool), typeof(v128).MakeByRefType() }, null);
            return method is { IsStatic: false } && method.ReturnType == typeof(void) ? method : null;
        }
    }
}
