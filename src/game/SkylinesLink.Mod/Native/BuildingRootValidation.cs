using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Entities;
using Game.City;
using Game.Common;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using ObjectValidation = Game.Objects.ValidationHelpers;
using ObjectMarker = Game.Objects.Object;
using Preview = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedRootValidation;
using Observed = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedRootValidationObserved;
using UnavailablePreview = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedRootValidationUnavailable;
using Issue = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedRootValidationObservedIssuesItem;
using Against = SkylinesLink.Contracts.BuildingDefinitionResultV5ObservedRootValidationObservedIssuesItemAgainst;
using static SkylinesLink.Mod.Native.NativeValidationScan;

namespace SkylinesLink.Mod.Native
{
    internal sealed class BuildingRootValidation
    {
        private const int IssueLimit = 16;
        private static readonly Lazy<MethodBase[]?> sites = new(PatchSites);
        private readonly World world;
        private readonly NativeEntityBatch stage;
        private readonly bool fixedUpgrade;
        private readonly bool verifyReferences;
        private bool publicationEntered;
        private bool parentReferenceMayBeLive;
        private Entity fixedParent;
        private OwnerDefinition fixedParentDefinition;
        private Owner fixedParentOwner;
        internal bool NativeParentStaged { get; private set; }

        internal BuildingRootValidation(World world, bool fixedUpgrade = false, bool verifyReferences = false)
        {
            this.world = world;
            this.fixedUpgrade = fixedUpgrade;
            this.verifyReferences = fixedUpgrade && verifyReferences;
            stage = new NativeEntityBatch(world, this.verifyReferences ? 3 : fixedUpgrade ? 2 : 1);
        }

        internal bool Release()
        {
            if (publicationEntered)
            {
                stage.ReleaseSlots();
                return stage.ResourcesReleased;
            }
            if (parentReferenceMayBeLive) return false;
            stage.ReleaseBySlot(slot => {
                if (!world.IsCreated) throw new InvalidOperationException("BUILDING_VALIDATION_WORLD_RELEASED");
                var entities = world.EntityManager;
                var root = stage.EntityAt(slot);
                if (entities.Exists(root) && (!entities.HasComponent<Disabled>(root) ||
                    entities.TryGetBuffer<LinkedEntityGroup>(root, true, out var linked) && linked.Length != 0))
                    throw new InvalidOperationException("BUILDING_VALIDATION_RELEASE_UNCONFIRMED");
            });
            return stage.ResourcesReleased && stage.AbsenceConfirmed(0) && (!fixedUpgrade || stage.AbsenceConfirmed(1)) &&
                (!verifyReferences || stage.AbsenceConfirmed(2));
        }

        internal void TrackLiveUpgradeReference(bool possiblyPresent) => parentReferenceMayBeLive = possiblyPresent;

        internal void EnableAppliedRoot(Entity root, NativeArray<Entity> group = default)
        {
            int slot = fixedUpgrade ? 1 : 0;
            if (publicationEntered || !stage.CreationReturned(slot) || stage.EntityAt(slot) != root)
                throw new InvalidOperationException("BUILDING_ROOT_NOT_OWNED");
            publicationEntered = true;
            var entities = world.EntityManager;
            try
            {
                if (group.IsCreated) entities.RemoveComponent<Disabled>(group);
                else entities.RemoveComponent<Disabled>(root);
            }
            catch
            {
                if (fixedUpgrade && world.IsCreated && entities.Exists(root) && entities.HasComponent<Disabled>(root))
                    publicationEntered = false;
                throw;
            }
        }

        internal void ConfirmPublished(Action requireScope)
        {
            if (!fixedUpgrade)
            {
                stage.ConfirmWorldTransfer(requireScope);
                return;
            }
            requireScope();
            var entities = world.EntityManager;
            var parentCandidate = stage.EntityAt(0);
            if (verifyReferences || !entities.HasComponent<Disabled>(parentCandidate) ||
                !entities.HasComponent<Deleted>(parentCandidate) ||
                (entities.TryGetBuffer<LinkedEntityGroup>(parentCandidate, true, out var linked) && linked.Length != 0))
                throw new InvalidOperationException("BUILDING_UPGRADE_PARENT_RELEASE_UNCONFIRMED");
            try { entities.DestroyEntity(parentCandidate); }
            finally { stage.ConfirmMixedTransfer(stage.EntityAt(1), requireScope); }
        }

        internal AttachmentOwner RequireAttachmentOwner(World source, OwnerDefinition definition)
        {
            int slot = fixedUpgrade ? 1 : 0;
            if (!ReferenceEquals(source, world) || !world.IsCreated || !stage.CreationReturned(slot) || stage.ResourcesReleased)
                throw new InvalidOperationException("ATTACHMENT_OWNER_UNAVAILABLE");
            var entities = world.EntityManager;
            var direct = stage.EntityAt(slot);
            var attachment = new AttachmentOwner(direct, fixedUpgrade ? stage.EntityAt(0) : Entity.Null, fixedParent);
            if (!attachment.Matches(entities) ||
                fixedUpgrade && !TryReadFixedOwner(entities, direct, out _) ||
                !entities.TryGetComponent<PrefabRef>(direct, out var prefab) || prefab.m_Prefab != definition.m_Prefab ||
                !entities.TryGetComponent<Transform>(direct, out var pose) ||
                !pose.m_Position.Equals(definition.m_Position) || !pose.m_Rotation.Equals(definition.m_Rotation))
                throw new InvalidOperationException("ATTACHMENT_OWNER_CHANGED");
            return attachment;
        }

        internal readonly struct AttachmentOwner
        {
            internal readonly Entity Direct, ShadowParent, Parent;
            internal AttachmentOwner(Entity direct, Entity shadowParent, Entity parent)
            { Direct = direct; ShadowParent = shadowParent; Parent = parent; }

            internal bool Matches(EntityManager entities)
            {
                if (!entities.Exists(Direct) || !entities.HasComponent<Disabled>(Direct) ||
                    !entities.TryGetComponent<Temp>(Direct, out var temp)) return false;
                if (ShadowParent == Entity.Null)
                    return entities.HasComponent<Game.Buildings.Building>(Direct) && !entities.HasComponent<Owner>(Direct) &&
                        temp.m_Original == Entity.Null && temp.m_Flags == (TempFlags.Create | TempFlags.Essential);
                return entities.HasComponent<ObjectMarker>(Direct) && NativeBuildingRootCommands.MatchesFixedUpgradeTemp(temp) &&
                    entities.TryGetComponent<Owner>(Direct, out var owner) && owner.m_Owner == ShadowParent &&
                    entities.HasComponent<Disabled>(ShadowParent) && entities.HasComponent<Game.Buildings.Building>(ShadowParent) &&
                    entities.TryGetComponent<Temp>(ShadowParent, out var shadow) &&
                    NativeBuildingRootCommands.MatchesFixedUpgradeParentTemp(shadow, Parent);
            }
        }

        internal string? Stage(NativeBuildingRootCommands.Result generated, Action requireScope, out Entity root,
            IReadOnlyList<NativeBuildingRootCommands.Command>? preparation = null)
        {
            root = Entity.Null;
            requireScope();
            if (fixedUpgrade || !NativeConstructionBuild.DirectObjectGeneration) return "SDK_UNSUPPORTED";
            var entities = world.EntityManager;
            if (generated.Temp.m_Cost < 0 || !NativePlacementAssets.IsRegisteredEntity(entities, generated.Prefab) ||
                !entities.TryGetComponent<PlaceableObjectData>(generated.Prefab, out var placement) ||
                !NativePlacementSurface.SupportsGround(entities, generated.Prefab, placement) ||
                entities.HasComponent<TransportStopData>(generated.Prefab))
                return "ROOT_INPUT_UNSUPPORTED";
            if (HasVisiblePreview(entities)) return "SOURCE_BUSY";
            root = preparation == null
                ? StageCandidate(entities, generated, new PrefabRef { m_Prefab = generated.Prefab }, requireScope)
                : StageGenerated(entities, generated, preparation, requireScope);
            return root == Entity.Null ? "ROOT_INPUT_UNSUPPORTED" : null;
        }

        internal string? StageFixedUpgrade(NativeBuildingRootCommands.Result generated, Entity parent, OwnerDefinition parentDefinition,
            Action requireScope, out Entity upgrade, IReadOnlyList<NativeBuildingRootCommands.Command>? preparation = null,
            (NativeBuildingRootCommands.Result Generated, List<NativeBuildingRootCommands.Command> Commands)? parentPreparation = null)
        {
            upgrade = Entity.Null;
            requireScope();
            if (!fixedUpgrade || !NativeConstructionBuild.FixedUpgradeDefinitions) return "SDK_UNSUPPORTED";
            var entities = world.EntityManager;
            if (!NativeBuildingUpgrades.MatchesParent(entities, parent, parentDefinition) ||
                entities.HasComponent<AssetStamp>(parent) ||
                !entities.HasComponent<BuildingData>(parentDefinition.m_Prefab) ||
                !entities.HasComponent<ObjectGeometryData>(generated.Prefab) ||
                !NativeBuildingRootCommands.MatchesFixedUpgradeTemp(generated.Temp)) return "ROOT_INPUT_UNSUPPORTED";
            if (HasVisiblePreview(entities)) return "SOURCE_BUSY";
            try { RequireOwnerPath(entities, parent); }
            catch (Unsupported) { return "SOURCE_GRAPH_UNSUPPORTED"; }

            fixedParent = parent;
            fixedParentDefinition = parentDefinition;
            entities.TryGetComponent(parent, out fixedParentOwner);
            Entity shadow = parentPreparation is { } prepared
                ? StageGenerated(entities, prepared.Generated, prepared.Commands, requireScope) : Entity.Null;
            NativeParentStaged = shadow != Entity.Null;
            if (!NativeParentStaged)
                shadow = StageValidationObject(entities, 0, parentDefinition.m_Prefab,
                    new Transform(parentDefinition.m_Position, parentDefinition.m_Rotation), ParentTemp(parent),
                    building: true, secondary: false, elevation: null, owner: fixedParentOwner, requireScope: requireScope);
            var owner = new Owner { m_Owner = shadow };
            if (preparation != null) upgrade = StageGenerated(entities, generated, preparation, requireScope, owner);
            if (upgrade == Entity.Null)
                upgrade = StageCandidate(entities, generated, new PrefabRef { m_Prefab = generated.Prefab }, requireScope, owner);
            if (upgrade == Entity.Null) return "ROOT_INPUT_UNSUPPORTED";
            return HasVisiblePreview(entities) ? "SOURCE_BUSY" : null;
        }

        private static bool HasVisiblePreview(EntityManager entities)
        {
            using var visibleTemps = entities.CreateEntityQuery(ComponentType.ReadOnly<Temp>());
            return !visibleTemps.IsEmptyIgnoreFilter;
        }

        private static Temp ParentTemp(Entity parent) => new() {
            m_Original = parent, m_Flags = TempFlags.Upgrade | TempFlags.Parent | TempFlags.Essential
        };

        internal void VerifyUpgradeReferences(BuildingRootApply apply, ObjectDefinitionProducer producer,
            NativeBuildingRootCommands.Result generated, AttachmentOwner owner, Action requireScope)
        {
            requireScope();
            var entities = world.EntityManager;
            if (!verifyReferences || owner.Parent != fixedParent || !TryReadFixedOwner(entities, owner.Direct, out var liveOwner) ||
                liveOwner.m_Owner != owner.ShadowParent)
                throw new InvalidOperationException("BUILDING_REFERENCE_PROBE_UNAVAILABLE");
            var originalTemp = entities.GetComponentData<Temp>(owner.ShadowParent);
            bool hasSourceBuffer = entities.TryGetBuffer<Game.Objects.SubObject>(owner.ShadowParent, true, out var source);
            if (hasSourceBuffer && source.Length != 0)
                throw new InvalidOperationException("BUILDING_REFERENCE_PROBE_UNAVAILABLE");

            // Mirror both buffer shapes without giving the stock write job access to the real parent.
            bool hasDestinationBuffer = entities.TryGetBuffer<Game.Objects.SubObject>(fixedParent, true, out var liveBuffer);
            Game.Objects.SubObject? sample = hasDestinationBuffer && liveBuffer.Length != 0 ? liveBuffer[0] : (Game.Objects.SubObject?)null;
            var archetype = NativeEntityArchetypes.Create(entities,
                new[] { ComponentType.ReadWrite<Disabled>(), ComponentType.ReadWrite<PrefabRef>() });
            var destination = stage.Create(2, archetype);
            entities.SetComponentData(destination, new PrefabRef { m_Prefab = fixedParentDefinition.m_Prefab });
            if (hasDestinationBuffer)
            {
                var children = entities.AddBuffer<Game.Objects.SubObject>(destination);
                if (sample is { } existing) children.Add(existing);
            }
            var shadowObjects = hasSourceBuffer ? entities.GetBuffer<Game.Objects.SubObject>(owner.ShadowParent) :
                entities.AddBuffer<Game.Objects.SubObject>(owner.ShadowParent);
            shadowObjects.Add(new Game.Objects.SubObject(owner.Direct));
            try
            {
                var isolatedTemp = originalTemp;
                isolatedTemp.m_Original = destination;
                entities.SetComponentData(owner.ShadowParent, isolatedTemp);
                apply.PatchPrivateUpgradeOwner(producer, generated, new AttachmentOwner(owner.Direct, owner.ShadowParent, destination), requireScope);
                if (entities.GetBuffer<Game.Objects.SubObject>(owner.ShadowParent, true).Length != 0 ||
                    hasDestinationBuffer && !MatchesDestination(entities.GetBuffer<Game.Objects.SubObject>(destination, true), sample, owner.Direct))
                    throw new InvalidOperationException("BUILDING_REFERENCE_PROBE_OUTPUT_UNCONFIRMED");
            }
            finally
            {
                entities.SetComponentData(owner.Direct, liveOwner);
                entities.SetComponentData(owner.ShadowParent, originalTemp);
                if (hasSourceBuffer) entities.GetBuffer<Game.Objects.SubObject>(owner.ShadowParent).Clear();
                else entities.RemoveComponent<Game.Objects.SubObject>(owner.ShadowParent);
            }
        }

        internal static bool MatchesDestination(DynamicBuffer<Game.Objects.SubObject> children, Game.Objects.SubObject? previous, Entity added) =>
            children.Length == (previous.HasValue ? 2 : 1) && children[children.Length - 1].m_SubObject == added &&
            (previous is not { } row || children[0].m_SubObject == row.m_SubObject);

        private Entity StageGenerated(EntityManager entities, NativeBuildingRootCommands.Result generated,
            IReadOnlyList<NativeBuildingRootCommands.Command> commands, Action requireScope, Owner owner = default)
        {
            if (!generated.Archetype.Valid || commands.Count != generated.CommandCount ||
                commands.Count is < 4 or > NativeBuildingRootCommands.CommandUpperBound)
                return Entity.Null;
            using var nativeTypes = generated.Archetype.GetComponentTypes(Allocator.Temp);
            var types = new Dictionary<TypeIndex, ComponentType>(nativeTypes.Length + commands.Count);
            foreach (var type in nativeTypes)
            {
                var index = type.TypeIndex;
                if (index.IsManagedType || index.IsCleanupComponent || index.IsCleanupBufferComponent ||
                    index.IsCleanupSharedComponent || types.ContainsKey(index)) return Entity.Null;
                types.Add(index, type);
            }
            for (int i = 1; i < commands.Count; i++)
            {
                var command = commands[i];
                if (command.Component == null) return Entity.Null;
                var type = ComponentType.ReadWrite(command.Component);
                var index = type.TypeIndex;
                if (command.Kind == "SetComponentEnabled")
                {
                    if (!types.ContainsKey(index) || !index.IsEnableable || command.Value is not false) return Entity.Null;
                    continue;
                }
                ref readonly var info = ref TypeManager.GetTypeInfo(index);
                if (index.IsCleanupComponent || info.HasBlobAssetRefs || info.WeakAssetRefOffsetCount != 0 ||
                    info.HasUnityObjectRefs || command.Kind is not ("AddComponent" or "SetComponent")) return Entity.Null;
                if (command.Kind == "AddComponent") types[index] = type;
                else if (!types.ContainsKey(index)) return Entity.Null;
            }
            bool owned = owner.m_Owner != Entity.Null;
            if (commands[0].Kind != "CreateEntity" || !types.ContainsKey(TypeManager.GetTypeIndex<ObjectMarker>()) ||
                types.ContainsKey(TypeManager.GetTypeIndex<Owner>()) != owned ||
                types.ContainsKey(TypeManager.GetTypeIndex<OwnerDefinition>()) != owned ||
                (owned ? !types.ContainsKey(TypeManager.GetTypeIndex<Game.Buildings.ServiceUpgrade>()) :
                    !types.ContainsKey(TypeManager.GetTypeIndex<Game.Buildings.Building>())) ||
                types.ContainsKey(TypeManager.GetTypeIndex<Attached>()) ||
                types.ContainsKey(TypeManager.GetTypeIndex<Deleted>()) || types.ContainsKey(TypeManager.GetTypeIndex<Applied>()) ||
                types.ContainsKey(TypeManager.GetTypeIndex<Stack>()) ||
                types.ContainsKey(TypeManager.GetTypeIndex<Disabled>())) return Entity.Null;
            // The isolated preview already knows which updated owner FindOwnersSystem would resolve.
            if (owned) types.Remove(TypeManager.GetTypeIndex<OwnerDefinition>());
            types.Add(TypeManager.GetTypeIndex<Disabled>(), ComponentType.ReadWrite<Disabled>());

            var components = new ComponentType[types.Count];
            types.Values.CopyTo(components, 0);
            var archetype = NativeEntityArchetypes.Create(entities, components);
            requireScope();
            var root = stage.Create(owned ? 1 : 0, archetype);
            requireScope();
            for (int i = 1; i < commands.Count; i++)
            {
                var command = commands[i];
                if (command.Component == typeof(OwnerDefinition)) continue;
                var type = ComponentType.ReadWrite(command.Component!);
                if (command.Kind == "SetComponentEnabled") entities.SetComponentEnabled(root, type, false);
                else if (command.Value != null) NativeComponentValues.Write(entities, root, type.TypeIndex, command.Value);
            }
            if (owned) entities.SetComponentData(root, owner);
            if (!entities.HasComponent<Disabled>(root) || !entities.GetChunk(root).Archetype.Equals(archetype) ||
                entities.TryGetBuffer<LinkedEntityGroup>(root, true, out var linked) && linked.Length != 0)
                throw new InvalidOperationException("BUILDING_ROOT_LAYOUT_UNCONFIRMED");
            for (int i = 1; i < commands.Count; i++)
            {
                var command = commands[i];
                if (command.Component == typeof(OwnerDefinition) || command.Component == typeof(Owner)) continue;
                var type = ComponentType.ReadWrite(command.Component!);
                if (command.Kind == "SetComponentEnabled" ? entities.IsComponentEnabled(root, type) :
                    command.Value != null && !NativeComponentValues.Matches(entities, root, type.TypeIndex, command.Value))
                    throw new InvalidOperationException("BUILDING_ROOT_VALUES_UNCONFIRMED");
            }
            if (owned && (!entities.TryGetComponent<Owner>(root, out var actual) || actual.m_Owner != owner.m_Owner))
                throw new InvalidOperationException("BUILDING_ROOT_OWNER_UNCONFIRMED");
            requireScope();
            return root;
        }

        internal Preview Read(ObjectDefinitionProducer carrier, NativeBuildingRootCommands.Result generated, Entity root, Action requireScope)
        {
            requireScope();
            if (!ReferenceEquals(carrier.World, world) ||
                world.GetExistingSystemManaged<Game.Objects.SearchSystem>() is not { } objects ||
                world.GetExistingSystemManaged<Game.Net.SearchSystem>() is not { } networks ||
                world.GetExistingSystemManaged<Game.Areas.SearchSystem>() is not { } areas ||
                world.GetExistingSystemManaged<InstanceCountSystem>() is not { } counts ||
                world.GetExistingSystemManaged<WaterSystem>() is not { } water ||
                world.GetExistingSystemManaged<TerrainSystem>() is not { } terrain ||
                world.GetExistingSystemManaged<CitySystem>() is not { } city)
                return Unavailable("SOURCE_UNAVAILABLE");
            if (sites.Value is not { } patchSites ||
                !DefinitionProducerPatchProbe.ObserveMethods(patchSites, true, "BUILDING_ROOT_VALIDATION", allowMissingHarmony: true).Qualified)
                return Unavailable("PATCH_UNSUPPORTED");

            var entities = world.EntityManager;
            var cityEntity = city.City;
            var prefab = new PrefabRef { m_Prefab = generated.Prefab };
            var temp = generated.Temp;
            var transform = generated.Transform;
            if (!NativePlacementAssets.IsRegisteredEntity(entities, generated.Prefab) ||
                !entities.TryGetComponent<ObjectGeometryData>(generated.Prefab, out var geometry) ||
                !entities.TryGetComponent<PlayerMoney>(cityEntity, out var money))
                return Unavailable("ROOT_INPUT_UNSUPPORTED");

            var objectTree = objects.GetStaticSearchTree(true, out var objectWriter);
            var netTree = networks.GetNetSearchTree(true, out var netWriter);
            var areaTree = areas.GetSearchTree(true, out var areaWriter);
            var instances = counts.GetInstanceCounts(true, out var countWriter);
            var surface = water.GetSurfaceData(out var waterWriter);
            var height = terrain.GetHeightData(false);
            if (!objectTree.IsCreated || !netTree.IsCreated || !areaTree.IsCreated || !instances.IsCreated ||
                !surface.isCreated || !surface.hasDepths ||
                !NativePlacementSurface.UsableGrid(surface.resolution, surface.scale, surface.offset, surface.depths.Length) ||
                !NativePlacementSurface.TerrainReady(height)) return Unavailable("SOURCE_UNAVAILABLE");
            if (!objectWriter.IsCompleted || !netWriter.IsCompleted || !areaWriter.IsCompleted ||
                !countWriter.IsCompleted || !waterWriter.IsCompleted) return Unavailable("SOURCE_BUSY");
            objectWriter.Complete(); netWriter.Complete(); areaWriter.Complete(); countWriter.Complete(); waterWriter.Complete();

            var data = new ValidationSystem.EntityData(carrier);
            carrier.CompleteReadDependencies();
            var collision = ObjectUtils.GetCollisionGeometry(prefab.m_Prefab, geometry, ref data.m_PrefabCollisionVolume);
            var bounds = ObjectUtils.CalculateBounds(transform.m_Position, transform.m_Rotation, collision);
            if (!NativePlacementSurface.ValidBounds(bounds)) return Unavailable("ROOT_INPUT_UNSUPPORTED");
            float sampleInterval = WaterUtils.GetSampleInterval(ref surface);
            var samples = math.ceil((collision.m_Bounds.max.xz - collision.m_Bounds.min.xz) / sampleInterval);
            if (!math.isfinite(sampleInterval) || sampleInterval <= 0f || !math.all(math.isfinite(samples)) ||
                math.any(samples < 1f) || samples.x * samples.y > 4096f)
                return Unavailable("WORK_LIMIT");
            try
            {
                Scan(objectTree, bounds, (entity, _) => RequireOwnerPath(entities, entity));
                Scan(netTree, bounds, (entity, _) => RequireOwnerPath(entities, entity));
                Scan(areaTree, bounds, (item, _) => RequireOwnerPath(entities, item.m_Area));
            }
            catch (TooMuchWork) { return Unavailable("WORK_LIMIT"); }
            catch (Unsupported) { return Unavailable("SOURCE_GRAPH_UNSUPPORTED"); }

            requireScope();
            Owner owner = default;
            if (fixedUpgrade && !TryReadFixedOwner(entities, root, out owner)) return Unavailable("SOURCE_CHANGED");
            // Proposed networks and areas are validated by their own stages.
            // This checks the generated main object against existing city data.
            using var candidateEdges = new NativeList<ValidationSystem.BoundsData>(Allocator.Temp);
            using var candidateObjects = new NativeList<ValidationSystem.BoundsData>(Allocator.Temp);
            using var errors = new NativeQueue<ErrorData>(Allocator.Temp);
            ObjectValidation.ValidateObject(root, temp, owner, transform, prefab, default, false, false, data,
                candidateEdges, candidateObjects, objectTree, netTree, areaTree, instances, surface, height, errors.AsParallelWriter());
            requireScope();
            if (errors.Count > IssueLimit) return Unavailable("WORK_LIMIT");
            if (fixedUpgrade && !TryReadFixedOwner(entities, root, out _) ||
                city.City != cityEntity || !entities.TryGetComponent<PlayerMoney>(cityEntity, out var after) || after.money != money.money ||
                !entities.TryGetComponent<Temp>(root, out var finalTemp) || !finalTemp.Equals(temp) ||
                !entities.TryGetComponent<Transform>(root, out var finalTransform) || !finalTransform.Equals(transform) ||
                !entities.TryGetComponent<PrefabRef>(root, out var finalPrefab) || !finalPrefab.Equals(prefab))
                return Unavailable("SOURCE_CHANGED");
            var issues = new List<Issue>(errors.Count);
            while (errors.TryDequeue(out var error))
            {
                var position = error.m_Position;
                var against = fixedUpgrade ? PublicReference(error.m_PermanentEntity, owner.m_Owner, fixedParent) : error.m_PermanentEntity;
                var severity = Severity(error.m_ErrorSeverity);
                var code = Enum.GetName(typeof(ErrorType), error.m_ErrorType);
                bool hasPosition = math.all(math.isfinite(position)) && math.all(math.abs(position) <= 2000000f);
                if (error.m_TempEntity != root || code == null || !KnownType(error.m_ErrorType) || severity == null ||
                    (!hasPosition && !math.all(math.isnan(position))) ||
                    (against != Entity.Null && !NativeEntityRead.Published(entities, against)))
                    return Unavailable("OUTPUT_UNCONFIRMED");
                issues.Add(new Issue {
                    Code = code, Severity = severity,
                    Position = hasPosition ? new(new List<double>(3) { position.x, position.y, position.z }) : default,
                    Against = against != Entity.Null ? new(new Against { Index = against.Index, Version = against.Version }) : default
                });
            }
            return new Observed { Kind = "observed", Issues = issues, InitialRootCost = temp.m_Cost, Treasury = money.money };
        }

        private bool TryReadFixedOwner(EntityManager entities, Entity upgrade, out Owner owner)
        {
            owner = default;
            var shadow = stage.EntityAt(0);
            if (!stage.CreationReturned(0) || !stage.CreationReturned(1) || upgrade != stage.EntityAt(1) ||
                !entities.HasComponent<Disabled>(upgrade) || !entities.HasComponent<Disabled>(shadow) ||
                !entities.HasComponent<Game.Buildings.Building>(shadow) ||
                !entities.TryGetComponent<Owner>(upgrade, out owner) || owner.m_Owner != shadow ||
                !entities.TryGetComponent<Temp>(shadow, out var shadowTemp) ||
                !NativeBuildingRootCommands.MatchesFixedUpgradeParentTemp(shadowTemp, fixedParent) ||
                !entities.TryGetComponent<PrefabRef>(shadow, out var shadowPrefab) || shadowPrefab.m_Prefab != fixedParentDefinition.m_Prefab ||
                !entities.TryGetComponent<Transform>(shadow, out var shadowPose) ||
                !shadowPose.m_Position.Equals(fixedParentDefinition.m_Position) || !shadowPose.m_Rotation.Equals(fixedParentDefinition.m_Rotation) ||
                !NativeBuildingUpgrades.MatchesParent(entities, fixedParent, fixedParentDefinition)) return false;
            entities.TryGetComponent<Owner>(shadow, out var shadowOwner);
            entities.TryGetComponent<Owner>(fixedParent, out var currentOwner);
            return shadowOwner.m_Owner == fixedParentOwner.m_Owner && currentOwner.m_Owner == fixedParentOwner.m_Owner;
        }

        internal static Entity PublicReference(Entity observed, Entity shadow, Entity parent) =>
            shadow != Entity.Null && observed == shadow ? parent : observed;

        private Entity StageCandidate(EntityManager entities, NativeBuildingRootCommands.Result root, PrefabRef prefab, Action requireScope,
            Owner owner = default)
        {
            bool building = false, objectMarker = false, secondary = root.Secondary;
            Elevation? elevation = root.Elevation;
            using var components = root.Archetype.GetComponentTypes(Allocator.Temp);
            foreach (var component in components)
            {
                var type = TypeManager.GetType(component.TypeIndex);
                if (type == typeof(Stack)) return Entity.Null;
                if (type == typeof(Game.Buildings.Building)) building = true;
                if (type == typeof(ObjectMarker)) objectMarker = true;
                if (type == typeof(Secondary)) secondary = true;
                if (type == typeof(Elevation)) elevation ??= default(Elevation);
            }
            if (fixedUpgrade ? !objectMarker : !building) return Entity.Null;
            return StageValidationObject(entities, fixedUpgrade ? 1 : 0, prefab.m_Prefab, root.Transform, root.Temp,
                building, secondary, elevation, owner, requireScope);
        }

        private Entity StageValidationObject(EntityManager entities, int slot, Entity prefab, Transform transform, Temp temp,
            bool building, bool secondary, Elevation? elevation, Owner owner, Action requireScope)
        {
            // The validator reads these inputs and their native presence flags.
            // The incomplete entities stay Disabled and never enter live indexes.
            var types = new List<ComponentType>(9) { ComponentType.ReadWrite<Disabled>(), ComponentType.ReadWrite<PrefabRef>(),
                ComponentType.ReadWrite<Temp>(), ComponentType.ReadWrite<Transform>() };
            if (building) types.Add(ComponentType.ReadWrite<Game.Buildings.Building>());
            if (fixedUpgrade) types.Add(ComponentType.ReadWrite<ObjectMarker>());
            if (owner.m_Owner != Entity.Null) types.Add(ComponentType.ReadWrite<Owner>());
            if (secondary) types.Add(ComponentType.ReadWrite<Secondary>());
            if (elevation.HasValue) types.Add(ComponentType.ReadWrite<Elevation>());
            var archetype = NativeEntityArchetypes.Create(entities, types.ToArray());
            requireScope();
            var entity = stage.Create(slot, archetype);
            requireScope();
            entities.SetComponentData(entity, new PrefabRef { m_Prefab = prefab });
            entities.SetComponentData(entity, temp);
            entities.SetComponentData(entity, transform);
            if (owner.m_Owner != Entity.Null) entities.SetComponentData(entity, owner);
            if (elevation is { } value) entities.SetComponentData(entity, value);
            return entity;
        }

        private static MethodBase[]? PatchSites() => NativeValidationScan.PatchSites(typeof(ObjectValidation),
            typeof(InstanceCountSystem).GetMethod("GetInstanceCounts", new[] { typeof(bool), typeof(JobHandle).MakeByRefType() }));

        internal static UnavailablePreview Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
