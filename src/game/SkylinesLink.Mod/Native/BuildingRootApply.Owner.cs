using System;
using System.Reflection;
using Colossal.Core;
using Colossal.Entities;
using Game.Common;
using Game.Creatures;
using Game.Objects;
using Game.Prefabs;
using Game.Tools;
using Game.Vehicles;
using Unity.Burst.Intrinsics;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class BuildingRootApply
    {
        private static readonly Lazy<OwnerPatch?> ownerPatch = new(OwnerPatch.Bind);

        internal static bool UpgradeOwnerPatchQualified => ownerPatch.Value?.Qualified() == true;

        internal void PatchPrivateUpgradeOwner(ObjectDefinitionProducer carrier, NativeBuildingRootCommands.Result generated,
            BuildingRootValidation.AttachmentOwner owner, Action requireScope) =>
            PatchUpgradeOwner(carrier, generated, owner, requireScope, preview: true);

        internal void PatchUpgradeOwner(ObjectDefinitionProducer carrier, NativeBuildingRootCommands.Result generated,
            BuildingRootValidation.AttachmentOwner owner, Action requireScope, bool preview = false)
        {
            requireScope();
            var world = carrier.World;
            if (!MainThreadDispatcher.isMainThread || world is not { IsCreated: true } ||
                !ReferenceEquals(world.GetExistingSystemManaged<ObjectDefinitionProducer>(), carrier) || !carrier.CompletionObserved ||
                carrier.CapturedPrefab != generated.Prefab || carrier.CapturedFixedUpgradeOwner == Entity.Null ||
                (owner.Parent == carrier.CapturedFixedUpgradeOwner) == preview || owner.Parent == owner.ShadowParent || owner.Parent == owner.Direct ||
                ownerPatch.Value is not { } patch || !patch.Qualified())
                throw new InvalidOperationException("BUILDING_OWNER_PATCH_SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            if (entities.HasComponent<Disabled>(owner.Parent) != preview || entities.HasComponent<Temp>(owner.Parent) ||
                !entities.HasComponent<PrefabRef>(owner.Parent) || entities.HasComponent<Vehicle>(owner.Direct) ||
                entities.HasComponent<Creature>(owner.Direct))
                throw new InvalidOperationException("BUILDING_OWNER_PATCH_INPUT_UNCONFIRMED");

            carrier.CompleteReadDependencies();
            entities.CompleteDependencyBeforeRW<Owner>();
            entities.CompleteDependencyBeforeRW<Game.Objects.SubObject>();
            requireScope();
            var chunk = RequireRoot(entities, owner.Direct, generated, owner: owner);
            patch.Run(carrier, chunk);
            requireScope();
            if (!entities.TryGetComponent<Owner>(owner.Direct, out var observed) || observed.m_Owner != owner.Parent)
                throw new InvalidOperationException("BUILDING_OWNER_PATCH_OUTPUT_UNCONFIRMED");
        }

        private sealed class OwnerPatch
        {
            private readonly MethodInfo execute;
            private readonly MethodBase[] methods;
            private readonly FieldInfo entityType, tempType, ownerType, attachedType, vehicleType, creatureType,
                temps, attached, prefabs, subObjects;

            private OwnerPatch(MethodInfo execute, Type job)
            {
                this.execute = execute;
                methods = job.GetMethods(Declared);
                entityType = Find<EntityTypeHandle>("m_EntityType");
                tempType = Find<ComponentTypeHandle<Temp>>("m_TempType");
                ownerType = Find<ComponentTypeHandle<Owner>>("m_OwnerType");
                attachedType = Find<ComponentTypeHandle<Attached>>("m_AttachedType");
                vehicleType = Find<ComponentTypeHandle<Vehicle>>("m_VehicleType");
                creatureType = Find<ComponentTypeHandle<Creature>>("m_CreatureType");
                temps = Find<ComponentLookup<Temp>>("m_TempData");
                attached = Find<ComponentLookup<Attached>>("m_AttachedData");
                prefabs = Find<ComponentLookup<PrefabRef>>("m_PrefabRefData");
                subObjects = Find<BufferLookup<Game.Objects.SubObject>>("m_SubObjects");

                FieldInfo Find<T>(string name)
                {
                    var field = job.GetField(name, Declared);
                    return field is { IsStatic: false, IsInitOnly: false } && field.FieldType == typeof(T) ? field :
                        throw new InvalidOperationException("BUILDING_OWNER_PATCH_FIELD_UNAVAILABLE");
                }
            }

            internal static OwnerPatch? Bind()
            {
                if (!NativeConstructionBuild.FixedUpgradeDefinitions ||
                    FindChunkExecute("PatchTempReferencesJob") is not { DeclaringType: { } job } execute) return null;
                try { return new OwnerPatch(execute, job); }
                catch (Exception) { return null; }
            }

            internal bool Qualified() => DefinitionProducerPatchProbe.ObserveMethods(methods, true,
                "BUILDING_OWNER_PATCH", allowMissingHarmony: true).Qualified;

            internal void Run(ObjectDefinitionProducer carrier, ArchetypeChunk chunk)
            {
                var job = Activator.CreateInstance(execute.DeclaringType!)!;
                entityType.SetValue(job, carrier.GetEntityTypeHandle());
                tempType.SetValue(job, carrier.GetComponentTypeHandle<Temp>(true));
                ownerType.SetValue(job, carrier.GetComponentTypeHandle<Owner>(false));
                attachedType.SetValue(job, carrier.GetComponentTypeHandle<Attached>(true));
                vehicleType.SetValue(job, carrier.GetComponentTypeHandle<Vehicle>(true));
                creatureType.SetValue(job, carrier.GetComponentTypeHandle<Creature>(true));
                temps.SetValue(job, carrier.GetComponentLookup<Temp>(true));
                attached.SetValue(job, carrier.GetComponentLookup<Attached>(true));
                prefabs.SetValue(job, carrier.GetComponentLookup<PrefabRef>(true));
                subObjects.SetValue(job, carrier.GetBufferLookup<Game.Objects.SubObject>(false));
                // For one verified object without Attached, Vehicle or Creature the
                // reviewed job only updates Owner and the two direct SubObject buffers.
                execute.Invoke(job, new object[] { chunk, 0, false, default(v128) });
            }
        }
    }
}
