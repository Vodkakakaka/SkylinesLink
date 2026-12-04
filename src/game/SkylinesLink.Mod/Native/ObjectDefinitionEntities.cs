using System;
using Colossal.Core;
using Colossal.Entities;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using Area = Game.Areas.Area;
using AreaNode = Game.Areas.Node;
using AreaTriangle = Game.Areas.Triangle;
#if SKYLINESLINK_INTEGRATION_PROBE
using Newtonsoft.Json.Linq;
using Upgraded = Game.Net.Upgraded;
#endif

namespace SkylinesLink.Mod.Native
{
    /// <summary>Owns one set of disabled definitions. Referenced prefabs stay with the source world.</summary>
    internal sealed class ObjectDefinitionEntities
    {
        private readonly World source;
        private readonly ObjectDefinitionPayload payload;
#if SKYLINESLINK_INTEGRATION_PROBE
        private readonly ObjectDefinitionPayload.CourseDefinition[] courses;
#endif
        private readonly int firstAreaSlot;
        private readonly int actor;
        private readonly WriteReceipt[] writes;
        private readonly NativeEntityBatch batch;
        private Action? requireScope;
        private bool createCalled, createReturned, releaseCalled;
#if SKYLINESLINK_INTEGRATION_PROBE
        private bool referencesChecked, valuesVerified;
        private string stage = "not-started";
        private string? failureCode, exceptionType, releaseFailure;
#endif

        internal ObjectDefinitionEntities(World source, ObjectDefinitionPayload payload, int actor, bool areasOnly = false)
        {
            this.source = source ?? throw new ArgumentNullException(nameof(source));
            this.payload = payload ?? throw new ArgumentNullException(nameof(payload));
            Require(actor > 0 && ReferenceEquals(source, payload.Source)
                && payload.Areas.Length <= 256 && (!areasOnly || payload.Areas.Length > 0),
                "OBJECT_DEFINITION_ENTITIES_SOURCE_REJECTED");
            this.actor = actor;
#if SKYLINESLINK_INTEGRATION_PROBE
            Require(payload.Courses.Length <= 256, "OBJECT_DEFINITION_ENTITIES_SOURCE_REJECTED");
            courses = areasOnly ? Array.Empty<ObjectDefinitionPayload.CourseDefinition>() : payload.Courses;
            firstAreaSlot = areasOnly ? 0 : 1 + courses.Length;
#else
            Require(areasOnly, "OBJECT_DEFINITION_ENTITIES_SOURCE_REJECTED");
            firstAreaSlot = 0;
#endif
            writes = new WriteReceipt[firstAreaSlot + payload.Areas.Length];
            batch = NativeEntityBatch.ForDefinitions(source, writes.Length);
        }

#if SKYLINESLINK_INTEGRATION_PROBE
        internal Entity Root => firstAreaSlot > 0 ? batch.EntityAt(0) : throw new InvalidOperationException("OBJECT_DEFINITION_ROOT_REQUIRED");
        internal Entity Course => courses.Length == 1
            ? batch.EntityAt(1) : throw new InvalidOperationException("OBJECT_DEFINITION_SINGLE_COURSE_REQUIRED");
        internal bool CreateReturned => createReturned;
        internal bool UnknownCreation => batch.UnknownCreation;
#endif
        internal bool ResourcesReleased => batch.ResourcesReleased;
        internal int Actor => actor;

        internal void RequireAreaInputs(EntityQuery query)
        {
            requireScope!();
            Require(createReturned && !releaseCalled && payload.Areas.Length > 0
                && query.CalculateEntityCount() == payload.Areas.Length, "AREA_GENERATION_INPUT_SET_CHANGED");
            var entities = source.EntityManager;
            int slot = firstAreaSlot;
            foreach (var area in payload.Areas) VerifyArea(entities, slot++, area);
        }

        // Only after the generation reader has joined and the output matched this definition.
        internal (Entity Area, DynamicBuffer<AreaNode> Nodes, DynamicBuffer<AreaTriangle> Triangles) UseGeneratedArea(int index, AreaNode[] nodes)
        {
            RequireMainThread();
            requireScope!();
            Require(createReturned && firstAreaSlot == 0 && !releaseCalled, "AREA_GEOMETRY_SCOPE_CHANGED");
            var entities = source.EntityManager;
            var definition = VerifyCreation(entities, index, payload.Areas[index].Creation);
            var buffer = entities.GetBuffer<AreaNode>(definition);
            Require(nodes.Length <= buffer.Length, "AREA_GEOMETRY_NODE_COUNT_CHANGED");
            buffer.CopyFrom(nodes);
            return (definition, buffer, entities.GetBuffer<AreaTriangle>(definition));
        }

        internal void Create(Action requireCurrentScope)
        {
            RequireMainThread();
            if (requireCurrentScope == null) throw new ArgumentNullException(nameof(requireCurrentScope));
            Require(!createCalled && !releaseCalled, "OBJECT_DEFINITION_ENTITIES_ALREADY_USED");
            createCalled = true;
            requireScope = requireCurrentScope;
#if SKYLINESLINK_INTEGRATION_PROBE
            try
#endif
            {
#if SKYLINESLINK_INTEGRATION_PROBE
                stage = "check-source-and-references";
#endif
                requireCurrentScope();
                RequireReferences();
                var entities = source.EntityManager;
#if SKYLINESLINK_INTEGRATION_PROBE
                referencesChecked = true;
                stage = "create-definitions";
                if (firstAreaSlot > 0)
                {
                    var rootArchetype = Archetype(entities, ComponentType.ReadWrite<ObjectDefinition>());
                    Entity root = Begin(0, rootArchetype, payload.RootCreation);
                    entities.SetComponentData(root, payload.RootObject);
                    Finish(0, root, ownerWritten: false);
                }

                int slot = 1;
                EntityArchetype courseArchetype = default, upgradedArchetype = default;
                foreach (var course in courses)
                {
                    EntityArchetype archetype;
                    if (course.Upgrades.HasValue)
                    {
                        if (!upgradedArchetype.Valid)
                            upgradedArchetype = Archetype(entities, ComponentType.ReadWrite<NetCourse>(),
                                ComponentType.ReadWrite<OwnerDefinition>(), ComponentType.ReadWrite<Upgraded>());
                        archetype = upgradedArchetype;
                    }
                    else
                    {
                        if (!courseArchetype.Valid)
                            courseArchetype = Archetype(entities, ComponentType.ReadWrite<NetCourse>(), ComponentType.ReadWrite<OwnerDefinition>());
                        archetype = courseArchetype;
                    }
                    Entity entity = Begin(slot, archetype, course.Creation);
                    entities.SetComponentData(entity, course.Owner);
                    entities.SetComponentData(entity, course.Course);
                    if (course.Upgrades is { } upgrades) entities.SetComponentData(entity, upgrades);
                    Finish(slot++, entity, ownerWritten: true);
                }
#else
                int slot;
#endif
                EntityArchetype areaArchetype = default;
                slot = firstAreaSlot;
                foreach (var area in payload.Areas)
                {
                    if (!areaArchetype.Valid)
                        areaArchetype = firstAreaSlot == 0
                            ? Archetype(entities, ComponentType.ReadWrite<AreaNode>(), ComponentType.ReadWrite<OwnerDefinition>(),
                                ComponentType.ReadWrite<AreaTriangle>(), ComponentType.ReadWrite<Area>(),
                                ComponentType.ReadWrite<Owner>(), ComponentType.ReadWrite<PrefabRef>(), ComponentType.ReadWrite<Temp>())
                            : Archetype(entities, ComponentType.ReadWrite<AreaNode>(), ComponentType.ReadWrite<OwnerDefinition>());
                    Entity entity = Begin(slot, areaArchetype, area.Creation);
                    entities.SetComponentData(entity, area.Owner);
                    entities.GetBuffer<AreaNode>(entity).CopyFrom(area.Nodes);
                    Finish(slot++, entity, ownerWritten: true);
                }

#if SKYLINESLINK_INTEGRATION_PROBE
                stage = "verify-native-values";
#endif
                RequireReferences();
                VerifyDefinitions(entities);
                requireCurrentScope();
                createReturned = true;
#if SKYLINESLINK_INTEGRATION_PROBE
                valuesVerified = true;
                stage = "created";
#endif
            }
#if SKYLINESLINK_INTEGRATION_PROBE
            catch (Exception error)
            {
                failureCode = "OBJECT_DEFINITION_ENTITIES_CREATE_FAILED";
                exceptionType = error.GetType().Name;
                throw;
            }
#endif
        }

        private EntityArchetype Archetype(EntityManager entities, params ComponentType[] details)
        {
            requireScope!();
            var types = new ComponentType[details.Length + 4];
            types[0] = ComponentType.ReadWrite<CreationDefinition>();
            types[1] = ComponentType.ReadWrite<Game.Common.Updated>();
            types[2] = ComponentType.ReadWrite<Disabled>();
            types[3] = ComponentType.ReadWrite<ObjectGenerationScope>();
            details.CopyTo(types, 4);
            return NativeEntityArchetypes.Create(entities, types);
        }

        private Entity Begin(int slot, EntityArchetype archetype, CreationDefinition creation)
        {
            requireScope!();
            writes[slot].Archetype = archetype;
            Entity entity = batch.Create(slot, archetype);
            requireScope();
            var entities = source.EntityManager;
            RequireShape(entities, slot, entity);
#if SKYLINESLINK_INTEGRATION_PROBE
            writes[slot].WriteAttempted = true;
#endif
            entities.SetComponentData(entity, creation);
#if SKYLINESLINK_INTEGRATION_PROBE
            writes[slot].CreationWritten = true;
#endif
            return entity;
        }

        private void Finish(int slot, Entity entity, bool ownerWritten)
        {
            ref var receipt = ref writes[slot];
#if SKYLINESLINK_INTEGRATION_PROBE
            receipt.OwnerWritten = ownerWritten;
            receipt.DetailWritten = receipt.WriteReturned = true;
#endif
            var entities = source.EntityManager;
            receipt.ScopeAttempted = true;
            entities.SetSharedComponent(entity, new ObjectGenerationScope { Value = actor });
            receipt.ScopeReturned = true;
            requireScope!();
        }

        private void VerifyDefinitions(EntityManager entities)
        {
#if SKYLINESLINK_INTEGRATION_PROBE
            if (firstAreaSlot > 0)
            {
                Entity root = VerifyCreation(entities, 0, payload.RootCreation);
                Require(entities.GetComponentData<ObjectDefinition>(root).Equals(payload.RootObject), "OBJECT_DEFINITION_ENTITIES_VALUES_CHANGED");
            }
            int slot = 1;
            foreach (var course in courses)
            {
                var entity = VerifyCreation(entities, slot++, course.Creation);
                Require(entities.GetComponentData<OwnerDefinition>(entity).Equals(course.Owner)
                    && entities.GetComponentData<NetCourse>(entity).Equals(course.Course)
                    && (!course.Upgrades.HasValue || entities.GetComponentData<Upgraded>(entity).Equals(course.Upgrades.Value)),
                    "OBJECT_DEFINITION_ENTITIES_COURSE_VALUES_CHANGED");
            }
#else
            int slot;
#endif
            slot = firstAreaSlot;
            foreach (var area in payload.Areas) VerifyArea(entities, slot++, area);
        }

        private void VerifyArea(EntityManager entities, int slot, ObjectDefinitionPayload.AreaDefinition area)
        {
            var entity = VerifyCreation(entities, slot, area.Creation);
            var buffer = entities.GetBuffer<AreaNode>(entity, true);
            Require(entities.GetComponentData<OwnerDefinition>(entity).Equals(area.Owner)
                && buffer.Length == area.Nodes.Length, "OBJECT_DEFINITION_ENTITIES_AREA_VALUES_CHANGED");
            for (int index = 0; index < buffer.Length; index++)
            {
                AreaNode actual = buffer[index], expected = area.Nodes[index];
                Require(actual.m_Position.Equals(expected.m_Position) && actual.m_Elevation.Equals(expected.m_Elevation),
                    "OBJECT_DEFINITION_ENTITIES_AREA_VALUES_CHANGED");
            }
        }

        private Entity VerifyCreation(EntityManager entities, int slot, CreationDefinition expected)
        {
            Entity entity = batch.EntityAt(slot);
            RequireShape(entities, slot, entity);
            Require(entities.GetComponentData<CreationDefinition>(entity).Equals(expected), "OBJECT_DEFINITION_ENTITIES_VALUES_CHANGED");
            return entity;
        }

        private void RequireShape(EntityManager entities, int slot, Entity entity)
        {
            ref var receipt = ref writes[slot];
            // The archetype includes Disabled from creation and excludes LinkedEntityGroup.
            Require(entities.Exists(entity) && entities.GetChunk(entity).Archetype.Equals(receipt.Archetype),
                "OBJECT_DEFINITION_ENTITIES_SHAPE_CHANGED");
            int observed = entities.GetSharedComponent<ObjectGenerationScope>(entity).Value;
            Require(receipt.ScopeReturned ? observed == actor : observed == 0 || receipt.ScopeAttempted && observed == actor,
                "OBJECT_DEFINITION_ENTITIES_ACTOR_CHANGED");
        }

        private void RequireReferences()
        {
            Require(source.IsCreated && ReferenceEquals(source, payload.Source), "OBJECT_DEFINITION_ENTITIES_SOURCE_CHANGED");
            var entities = source.EntityManager;
            Entity prefab = payload.RootCreation.m_Prefab;
            Require(NativeDefinitionCommands.Detached(payload.RootCreation) && payload.RootCreation.m_SubPrefab == Entity.Null
                && NativePlacementAssets.IsRegisteredEntity(entities, prefab)
                && entities.TryGetComponent<ObjectData>(prefab, out var root) && root.m_Archetype.Valid,
                "OBJECT_DEFINITION_ENTITIES_ROOT_PREFAB_UNAVAILABLE");
#if SKYLINESLINK_INTEGRATION_PROBE
            foreach (var course in courses)
            {
                Require(NativeDefinitionCommands.Detached(course.Creation) && MatchesRoot(course.Owner)
                    && course.Course.m_StartPosition.m_Entity == Entity.Null && course.Course.m_EndPosition.m_Entity == Entity.Null
                    && NativePlacementAssets.IsRegisteredEntity(entities, course.Creation.m_Prefab)
                    && entities.HasComponent<NetData>(course.Creation.m_Prefab)
                    && (course.Creation.m_SubPrefab == Entity.Null || NativePlacementAssets.IsRegisteredEntity(entities, course.Creation.m_SubPrefab)),
                    "OBJECT_DEFINITION_ENTITIES_COURSE_PREFAB_UNAVAILABLE");
            }
#endif
            int remainingNodes = 4096;
            foreach (var area in payload.Areas)
            {
                var creation = area.Creation;
                creation.m_Flags &= ~CreationFlags.Hidden;
                Require(NativeDefinitionCommands.Detached(creation) && creation.m_SubPrefab == Entity.Null && MatchesRoot(area.Owner)
                    && area.Nodes.Length >= 2 && area.Nodes.Length <= remainingNodes
                    && NativePlacementAssets.IsRegisteredEntity(entities, creation.m_Prefab)
                    && entities.HasComponent<AreaGeometryData>(creation.m_Prefab), "OBJECT_DEFINITION_ENTITIES_AREA_PREFAB_UNAVAILABLE");
                remainingNodes -= area.Nodes.Length;
            }

            bool MatchesRoot(OwnerDefinition owner) => owner.m_Prefab == prefab
                && owner.m_Position.Equals(payload.RootObject.m_Position) && owner.m_Rotation.Equals(payload.RootObject.m_Rotation);
        }

        internal void Release()
        {
            RequireMainThread();
            if (releaseCalled) return;
            releaseCalled = true;
            try
            {
                batch.ReleaseBySlot(slot =>
                {
                    requireScope?.Invoke();
                    Require(source.IsCreated, "OBJECT_DEFINITION_ENTITIES_SOURCE_CHANGED");
                    var entities = source.EntityManager;
                    Entity entity = batch.EntityAt(slot);
                    if (entities.Exists(entity)) RequireShape(entities, slot, entity);
                });
            }
            finally { batch.ReleaseSlots(); }
#if SKYLINESLINK_INTEGRATION_PROBE
            if (!batch.ResourcesReleased) releaseFailure = "DEFINITION_ENTITY_RELEASE_UNCONFIRMED";
#endif
        }

#if SKYLINESLINK_INTEGRATION_PROBE
        internal JObject Snapshot() => new JObject {
            ["createCalled"] = createCalled, ["createReturned"] = createReturned,
            ["releaseCalled"] = releaseCalled, ["resourcesReleased"] = ResourcesReleased,
            ["unknownCreation"] = UnknownCreation, ["actor"] = actor,
            ["referencesChecked"] = referencesChecked, ["valuesVerified"] = valuesVerified,
            ["stage"] = stage, ["failureCode"] = Value(failureCode),
            ["exceptionType"] = Value(exceptionType), ["releaseFailure"] = Value(releaseFailure),
            ["outputSlots"] = batch.SlotsSnapshot(), ["root"] = firstAreaSlot == 0 ? JValue.CreateNull() : (JToken)Snapshot(0),
            ["course"] = courses.Length == 0 ? JValue.CreateNull() : (JToken)Snapshot(1),
            ["courses"] = courses.Length, ["areas"] = payload.Areas.Length,
            ["nativePlaybackCalled"] = false, ["nativeEntityFixupCalled"] = false,
            ["scope"] = "Disabled actor-scoped native definitions. Generated Temp, placement and charges are separate stages."
        };

        private JObject Snapshot(int slot)
        {
            var receipt = writes[slot];
            var value = batch.ReceiptSnapshot(slot);
            value["writeAttempted"] = receipt.WriteAttempted;
            value["creationWritten"] = receipt.CreationWritten;
            value["ownerWritten"] = receipt.OwnerWritten;
            value["detailWritten"] = receipt.DetailWritten;
            value["writeReturned"] = receipt.WriteReturned;
            value["scopeAttempted"] = receipt.ScopeAttempted;
            value["scopeReturned"] = receipt.ScopeReturned;
            return value;
        }

        private static JToken Value(string? value) => value == null ? JValue.CreateNull() : new JValue(value);
#endif

        private struct WriteReceipt
        {
            internal EntityArchetype Archetype;
#if SKYLINESLINK_INTEGRATION_PROBE
            internal bool WriteAttempted, CreationWritten, OwnerWritten, DetailWritten, WriteReturned;
#endif
            internal bool ScopeAttempted, ScopeReturned;
        }

        private static void RequireMainThread() => Require(MainThreadDispatcher.isMainThread, "OBJECT_DEFINITION_ENTITIES_MAIN_THREAD_REQUIRED");
        private static void Require(bool condition, string code) { if (!condition) throw new InvalidOperationException(code); }
    }
}
