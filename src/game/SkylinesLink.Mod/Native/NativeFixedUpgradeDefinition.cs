using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Buildings;
using Game.Common;
using Game.Objects;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using AreaNode = Game.Areas.Node;
using Course = SkylinesLink.Mod.Native.ObjectDefinitionPayload.CourseDefinition;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeFixedUpgradeDefinition
    {
        private const int ExistingLimit = 512;
        private const int AreaNodesLimit = 4096;
        private const int ConnectedEdgesLimit = 2048;

        private enum ExistingPart { Upgrade, Network, Area }

        private readonly Dictionary<Entity, RetainedMember> existing = new();
        private readonly InstalledState[] installedState;
        private FixedUpgradeNetworkRetention? retainedNetwork;
        private int areaNodes, cachedNodes, areaTriangles, connectedEdges;
        private readonly Entity parent, parentPrefab, parentOwner;
        private readonly Transform parentPose;

        internal bool PreservesExistingLayout { get; private set; }

        private NativeFixedUpgradeDefinition(Entity parent, Entity parentPrefab, Entity parentOwner, Transform parentPose, int installedCount)
        {
            this.parent = parent; this.parentPrefab = parentPrefab; this.parentOwner = parentOwner; this.parentPose = parentPose;
            installedState = installedCount == 0 ? Array.Empty<InstalledState>() : new InstalledState[installedCount];
        }

        internal static NativeFixedUpgradeDefinition? ReadLayout(EntityManager entities, Entity parent, NativeBuildingUpgrades.Selection selection)
        {
            // This native branch also refreshes a secondary attached building. Its layout needs a separate owning scope.
            if (HasSecondaryBuilding(entities, parent)) return null;
            if (!entities.TryGetBuffer<InstalledUpgrade>(parent, true, out var installed) ||
                installed.Length > NativeBuildingUpgrades.InstalledLimit) return null;

            Entity owner = entities.TryGetComponent<Owner>(parent, out var parentOwner) ? parentOwner.m_Owner : Entity.Null;
            var layout = new NativeFixedUpgradeDefinition(parent, selection.ParentAsset, owner, selection.ParentTransform, installed.Length);
            if (!layout.ReadOwnedParts(entities, parent)) return null;
            for (int index = 0; index < installed.Length; index++)
            {
                var member = installed[index];
                Entity entity = member.m_Upgrade;
                if (!NativeBuildingUpgrades.TryReadInstalledAsset(entities, parent, entity, out var prefab) ||
                    !entities.TryGetComponent<Transform>(entity, out var pose) || !FinitePose(pose.m_Position, pose.m_Rotation))
                    return null;
                var cache = ReadLocalCache(entities, entity);
                if ((cache is { } local && !FinitePose(local.m_Position, local.m_Rotation)) ||
                    !layout.AddExisting(entity, new RetainedMember(ExistingPart.Upgrade, parent, prefab, index)) ||
                    !layout.ReadOwnedParts(entities, entity))
                    return null;
                layout.installedState[index] = new InstalledState(member.m_OptionMask, pose, cache);
            }
            return layout;
        }

        private bool ReadOwnedParts(EntityManager entities, Entity owner)
        {
            if (entities.TryGetBuffer<Game.Net.SubNet>(owner, true, out var nets))
            {
                if (nets.Length > ExistingLimit - existing.Count) return false;
                for (int index = 0; index < nets.Length; index++)
                {
                    var entity = nets[index].m_SubNet;
                    if (!TryReadAttachment(entities, owner, entity, out var asset) ||
                        !AddExisting(entity, new RetainedMember(ExistingPart.Network, owner, asset, index))) return false;
                    if (entities.TryGetComponent<Game.Net.Edge>(entity, out var edge))
                    {
                        if (!entities.TryGetComponent<Game.Net.Curve>(entity, out var curve) || !math.isfinite(curve.m_Length) ||
                            !math.all(math.isfinite(curve.m_Bezier.a)) || !math.all(math.isfinite(curve.m_Bezier.b)) ||
                            !math.all(math.isfinite(curve.m_Bezier.c)) || !math.all(math.isfinite(curve.m_Bezier.d)) ||
                            !HasNode(edge.m_Start) || !HasNode(edge.m_End))
                            return false;
                    }
                    else if (!HasNode(entity) ||
                        !entities.TryGetBuffer<Game.Net.ConnectedEdge>(entity, true, out var connections) ||
                        connections.Length > ConnectedEdgesLimit - connectedEdges)
                        return false;
                    else
                    {
                        foreach (var connection in connections)
                            if (!NativeEntityRead.Published(entities, connection.m_Edge) || !entities.HasComponent<Game.Net.Edge>(connection.m_Edge))
                                return false;
                        connectedEdges += connections.Length;
                    }
                }
            }
            if (entities.TryGetBuffer<Game.Areas.SubArea>(owner, true, out var areas))
            {
                if (areas.Length > ExistingLimit - existing.Count) return false;
                for (int index = 0; index < areas.Length; index++)
                {
                    Entity entity = areas[index].m_Area;
                    if (!TryReadAttachment(entities, owner, entity, out var asset) ||
                        !AddExisting(entity, new RetainedMember(ExistingPart.Area, owner, asset, index)) ||
                        !entities.TryGetBuffer<AreaNode>(entity, true, out var nodes) ||
                        nodes.Length < 2 || nodes.Length > AreaNodesLimit - areaNodes) return false;
                    if (entities.HasComponent<Game.Areas.Space>(entity))
                    {
                        if (!entities.TryGetBuffer<Game.Areas.Triangle>(entity, true, out var triangles) ||
                            triangles.Length > AreaNodesLimit - areaTriangles) return false;
                        areaTriangles += triangles.Length;
                    }
                    if (entities.TryGetBuffer<LocalNodeCache>(entity, true, out var cache))
                    {
                        if (cache.Length > AreaNodesLimit - cachedNodes) return false;
                        cachedNodes += cache.Length;
                    }
                    areaNodes += nodes.Length;
                }
            }
            return true;

            // The native definition job dereferences both ends of each owned course.
            bool HasNode(Entity entity) => NativeEntityRead.Published(entities, entity) &&
                entities.TryGetComponent<Game.Net.Node>(entity, out var node) && FinitePose(node.m_Position, node.m_Rotation);
        }

        private bool AddExisting(Entity entity, RetainedMember member)
        {
            if (entity == parent || existing.Count == ExistingLimit || existing.ContainsKey(entity))
                return false;
            existing.Add(entity, member);
            return true;
        }

        private static bool TryReadAttachment(EntityManager entities, Entity owner, Entity entity, out Entity asset)
        {
            asset = Entity.Null;
            if (!NativeEntityRead.Published(entities, entity) ||
                !entities.TryGetComponent<Owner>(entity, out var link) || link.m_Owner != owner ||
                !entities.TryGetComponent<Game.Prefabs.PrefabRef>(entity, out var prefab))
                return false;
            asset = prefab.m_Prefab;
            return NativePlacementAssets.IsRegisteredEntity(entities, asset);
        }

        private static bool HasSecondaryBuilding(EntityManager entities, Entity parent) =>
            entities.TryGetComponent<Attachment>(parent, out var attachment) && attachment.m_Attached != Entity.Null &&
            entities.HasComponent<Building>(attachment.m_Attached);

        private static LocalTransformCache? ReadLocalCache(EntityManager entities, Entity member) =>
            entities.TryGetComponent<LocalTransformCache>(member, out var local) ? local : (LocalTransformCache?)null;

        private static bool FinitePose(float3 position, quaternion rotation) =>
            math.all(math.isfinite(position)) && math.all(math.isfinite(rotation.value));

        private readonly struct RetainedMember
        {
            internal readonly ExistingPart Role;
            internal readonly Entity Owner, Asset;
            internal readonly int Ordinal;

            internal RetainedMember(ExistingPart role, Entity owner, Entity asset, int ordinal)
            { Role = role; Owner = owner; Asset = asset; Ordinal = ordinal; }

            internal bool Matches(ExistingPart role, Entity owner, Entity asset, int ordinal) =>
                Role == role && Owner == owner && Asset == asset && Ordinal == ordinal;
        }

        private readonly struct InstalledState
        {
            private readonly uint options;
            private readonly Transform pose;
            private readonly LocalTransformCache? cache;

            internal InstalledState(uint options, Transform pose, LocalTransformCache? cache)
            { this.options = options; this.pose = pose; this.cache = cache; }

            internal bool Matches(uint options, Transform pose, LocalTransformCache? cache) =>
                this.options == options && this.pose.Equals(pose) && MatchesCache(this.cache, cache);

            internal bool MatchesDefinition(ObjectDefinition definition, float elevation) =>
                pose.m_Position.Equals(definition.m_Position) && pose.m_Rotation.Equals(definition.m_Rotation) &&
                elevation.Equals(definition.m_Elevation) &&
                (cache is not { } local || local.m_Position.Equals(definition.m_LocalPosition) &&
                    local.m_Rotation.Equals(definition.m_LocalRotation) && local.m_ParentMesh == definition.m_ParentMesh &&
                    local.m_GroupIndex == definition.m_GroupIndex && local.m_Probability == definition.m_Probability &&
                    local.m_PrefabSubIndex == definition.m_PrefabSubIndex);

            private static bool MatchesCache(LocalTransformCache? prior, LocalTransformCache? current)
            {
                if (prior is not { } a) return !current.HasValue;
                return current is { } b && a.m_Position.Equals(b.m_Position) && a.m_Rotation.Equals(b.m_Rotation) &&
                    a.m_ParentMesh == b.m_ParentMesh && a.m_GroupIndex == b.m_GroupIndex &&
                    a.m_Probability == b.m_Probability && a.m_PrefabSubIndex == b.m_PrefabSubIndex;
            }
        }

        internal bool MatchesMembership(EntityManager entities, NativeBuildingUpgrades.Selection current) =>
            current.ParentAsset == parentPrefab && current.ParentTransform.Equals(parentPose) &&
            MatchesMembership(entities, Entity.Null);

        internal bool MatchesMembership(EntityManager entities, Entity addedUpgrade)
        {
            if (!NativeEntityRead.Published(entities, parent) || HasSecondaryBuilding(entities, parent) ||
                !entities.TryGetComponent<Game.Prefabs.PrefabRef>(parent, out var rootAsset) || rootAsset.m_Prefab != parentPrefab ||
                !entities.TryGetComponent<Transform>(parent, out var rootPose) || !rootPose.Equals(parentPose))
                return false;
            if (entities.TryGetComponent<Owner>(parent, out var owner) ? owner.m_Owner != parentOwner : parentOwner != Entity.Null)
                return false;
            if (!entities.TryGetBuffer<InstalledUpgrade>(parent, true, out var installed) ||
                installed.Length != installedState.Length + (addedUpgrade == Entity.Null ? 0 : 1))
                return false;
            int count = installedState.Length;
            if (!MatchOwnedParts(parent)) return false;
            int ordinal = 0;
            for (int index = 0; index < installed.Length; index++)
            {
                var row = installed[index];
                var member = row.m_Upgrade;
                if (member == addedUpgrade && addedUpgrade != Entity.Null)
                {
                    addedUpgrade = Entity.Null;
                    continue;
                }
                if (!existing.TryGetValue(member, out var expected) ||
                    !NativeBuildingUpgrades.TryReadInstalledAsset(entities, parent, member, out var prefab) ||
                    !expected.Matches(ExistingPart.Upgrade, parent, prefab, ordinal) ||
                    !entities.TryGetComponent<Transform>(member, out var pose) ||
                    !installedState[ordinal].Matches(row.m_OptionMask, pose, ReadLocalCache(entities, member)) ||
                    !MatchOwnedParts(member))
                    return false;
                ordinal++;
            }
            return addedUpgrade == Entity.Null && ordinal == installedState.Length && count == existing.Count &&
                (retainedNetwork == null || retainedNetwork.MatchesLive(entities));

            bool MatchOwnedParts(Entity directOwner)
            {
                if (entities.TryGetBuffer<Game.Net.SubNet>(directOwner, true, out var nets))
                {
                    if (nets.Length > existing.Count - count) return false;
                    for (int i = 0; i < nets.Length; i++)
                        if (!MatchesAttachment(directOwner, nets[i].m_SubNet, ExistingPart.Network, i)) return false;
                    count += nets.Length;
                }
                if (entities.TryGetBuffer<Game.Areas.SubArea>(directOwner, true, out var areas))
                {
                    if (areas.Length > existing.Count - count) return false;
                    for (int i = 0; i < areas.Length; i++)
                        if (!MatchesAttachment(directOwner, areas[i].m_Area, ExistingPart.Area, i)) return false;
                    count += areas.Length;
                }
                return true;
            }

            bool MatchesAttachment(Entity directOwner, Entity entity, ExistingPart role, int ordinal) =>
                existing.TryGetValue(entity, out var expected) &&
                TryReadAttachment(entities, directOwner, entity, out var asset) && expected.Matches(role, directOwner, asset, ordinal);
        }

        internal (NativeDefinitionCommands.Target Parent, NativeDefinitionCommands.Target Upgrade, int ExistingUpgrades, int NewNetwork, int NewAreas, int NewAreaNodes,
            List<ObjectDefinitionPayload.AreaDefinition>? AreaInputs, List<Course>? CourseInputs) ReadOutput(
            ObjectDefinitionProducer producer, ControlPoint point, NativeBuildingDefinitionGraph.Facts graph,
            bool copyNewAreas, bool copyNewCourses, bool inspectRetention)
        {
            if (producer.CapturedFixedUpgradeOwner != parent) throw InvalidCommands();
            var commands = NativeDefinitionCommands.ReadFixedUpgrade(producer, 5 + 6 * existing.Count + graph.CommandUpperBound,
                2 + existing.Count + graph.RootNets + graph.RootAreas, areaNodes + graph.RootOutputNodes, copyNewAreas, inspectRetention);
            return RequireOutput(commands, producer.CapturedPrefab, point, graph, producer.World.EntityManager, copyNewAreas, copyNewCourses, inspectRetention);
        }

        internal (NativeDefinitionCommands.Target Parent, NativeDefinitionCommands.Target Upgrade, int ExistingUpgrades, int NewNetwork, int NewAreas, int NewAreaNodes,
            List<ObjectDefinitionPayload.AreaDefinition>? AreaInputs, List<Course>? CourseInputs) RequireOutput(
            NativeDefinitionCommands.CommandObservation commands, Entity asset, ControlPoint point, NativeBuildingDefinitionGraph.Facts graph,
            EntityManager entities, bool copyNewAreas, bool copyNewCourses, bool inspectRetention)
        {
            NativeDefinitionCommands.Target? observedParent = null;
            NativeDefinitionCommands.Target? placed = null;
            int upgrades = 0, networks = 0, areas = 0, newAreaNodes = 0;
            List<ObjectDefinitionPayload.AreaDefinition>? areaInputs = null;
            List<Course>? courseInputs = null;
            var observed = new HashSet<Entity>();
            retainedNetwork = null;
            bool preserves = inspectRetention;
            foreach (var row in commands.Targets.Values)
            {
                Entity original = row.Creation.m_Original;
                if (original != Entity.Null)
                {
                    if (!observed.Add(original)) throw InvalidCommands();
                    if (original == parent)
                    {
                        if (!MatchesParent(row)) throw InvalidCommands();
                        observedParent = row;
                    }
                    else
                    {
                        if (!existing.TryGetValue(original, out var expected) || !MatchesExisting(row, expected)) throw InvalidCommands();
                        if (expected.Role == ExistingPart.Upgrade) upgrades++;
                        if (preserves && !PreservesExisting(entities, original, row, expected)) preserves = false;
                    }
                    continue;
                }
                if (row.Types.Contains(typeof(ObjectDefinition)))
                {
                    if (placed != null || row.Types.Count != 4 || row.Prefab != asset || row.Creation.m_Flags != 0 ||
                        row.Creation.m_Owner != Entity.Null || row.Creation.m_Attached != Entity.Null || row.Creation.m_SubPrefab != Entity.Null ||
                        !OwnedBy(row, parentPrefab, parentPose.m_Position, parentPose.m_Rotation) ||
                        !row.Object.m_Position.Equals(point.m_Position) || !row.Object.m_Rotation.Equals(point.m_Rotation)) throw InvalidCommands();
                    placed = row;
                    continue;
                }
                if (!NativePlacementAssets.IsRegisteredEntity(entities, row.Prefab) || !OwnedBy(row, asset, point.m_Position, point.m_Rotation) ||
                    row.Creation.m_Owner != Entity.Null || row.Creation.m_Attached != Entity.Null) throw InvalidCommands();
                bool hasUpgrades = row.Types.Contains(typeof(Game.Net.Upgraded));
                if (row.Types.Contains(typeof(NetCourse)) && row.Types.Count == (hasUpgrades ? 5 : 4))
                {
                    networks++;
                    if (copyNewCourses && networks <= AttachedRoadNodePlan.CourseLimit)
                        (courseInputs ??= new()).Add(new(row.Creation, row.Owner, row.Course, hasUpgrades ? row.Upgraded : null));
                }
                else if (row.Types.Contains(typeof(AreaNode)) && row.Types.Count == 4)
                {
                    areas++;
                    newAreaNodes += row.Area.Count;
                    if (copyNewAreas)
                        (areaInputs ??= new()).Add(new(row.Creation, row.Owner, row.Area.Nodes ?? throw InvalidCommands()));
                }
                else throw InvalidCommands();
            }
            if (observedParent == null || placed == null || upgrades != installedState.Length || networks > graph.RootNets || areas > graph.RootAreas)
                throw InvalidCommands();
            if (preserves)
            {
                foreach (var entry in existing)
                    if (!observed.Contains(entry.Key) && !OmittedByStock(entities, entry.Key, entry.Value))
                    {
                        preserves = false;
                        break;
                    }
            }
            PreservesExistingLayout = preserves;
            if (!preserves) retainedNetwork = null;
            return (observedParent, placed, upgrades, networks, areas, newAreaNodes, areaInputs, courseInputs);
        }

        // Stock does not emit a separate definition for an unchanged lot, or
        // for a node that is already an endpoint of an owned course.
        private bool OmittedByStock(EntityManager entities, Entity member, RetainedMember part) => part.Role switch
        {
            ExistingPart.Area => entities.HasComponent<Game.Areas.Lot>(member) && CanKeepArea(entities, member, part.Asset),
            ExistingPart.Network => retainedNetwork?.ExpectedEndpoint(member, part.Owner) == true,
            _ => false
        };

        private static bool CanKeepArea(EntityManager entities, Entity area, Entity asset) =>
            entities.TryGetComponent<Game.Areas.Area>(area, out var state) &&
            (state.m_Flags & (Game.Areas.AreaFlags.Complete | Game.Areas.AreaFlags.Slave)) == Game.Areas.AreaFlags.Complete &&
            !(entities.TryGetBuffer<Game.Areas.SubArea>(area, true, out var children) && children.Length != 0) &&
            !(entities.TryGetBuffer<Game.Prefabs.SubArea>(asset, true, out var templates) && templates.Length != 0);

        private bool PreservesExisting(EntityManager entities, Entity member, NativeDefinitionCommands.Target row, RetainedMember expected)
        {
            if (row.Creation.m_Owner != Entity.Null || row.Creation.m_Attached != Entity.Null || row.Creation.m_SubPrefab != Entity.Null)
                return false;
            if (expected.Role == ExistingPart.Upgrade)
            {
                entities.TryGetComponent<Elevation>(member, out var elevation);
                return installedState[expected.Ordinal].MatchesDefinition(row.Object, elevation.m_Elevation);
            }
            if (row.Creation.m_Flags != 0 || !entities.TryGetComponent<Game.Prefabs.PrefabRef>(expected.Owner, out var ownerAsset) ||
                !entities.TryGetComponent<Transform>(expected.Owner, out var ownerPose) ||
                !OwnedBy(row, ownerAsset.m_Prefab, ownerPose.m_Position, ownerPose.m_Rotation))
                return false;
            return expected.Role == ExistingPart.Network
                ? (retainedNetwork ??= new FixedUpgradeNetworkRetention()).Read(entities, member, row.Course)
                : !row.ChangesArea && row.Types.Contains(typeof(LocalNodeCache)) == entities.HasBuffer<LocalNodeCache>(member) &&
                    CanKeepArea(entities, member, expected.Asset);
        }

        private bool MatchesParent(NativeDefinitionCommands.Target row) => row.Types.Count == 3 &&
            row.Types.Contains(typeof(ObjectDefinition)) && row.Prefab == Entity.Null &&
            row.Creation.m_Flags == (CreationFlags.Upgrade | CreationFlags.Parent) && row.Creation.m_Owner == parentOwner &&
            row.Creation.m_Attached == Entity.Null && row.Creation.m_SubPrefab == Entity.Null && row.Object.m_Position.Equals(parentPose.m_Position) &&
            row.Object.m_Rotation.Equals(parentPose.m_Rotation);

        private bool MatchesExisting(NativeDefinitionCommands.Target row, RetainedMember expected) => row.Prefab == Entity.Null && expected.Role switch
        {
            ExistingPart.Upgrade => row.Types.Count == 4 && row.Creation.m_Flags == CreationFlags.Parent &&
                row.Types.Contains(typeof(ObjectDefinition)) && OwnedBy(row, parentPrefab, parentPose.m_Position, parentPose.m_Rotation),
            ExistingPart.Network => row.Types.Contains(typeof(NetCourse)) && row.Types.Count == ExistingPayloadSize(row),
            ExistingPart.Area => row.Types.Contains(typeof(AreaNode)) &&
                row.Types.Count == ExistingPayloadSize(row) + (row.Types.Contains(typeof(LocalNodeCache)) ? 1 : 0),
            _ => false
        };

        private static int ExistingPayloadSize(NativeDefinitionCommands.Target row) => row.Types.Contains(typeof(OwnerDefinition)) ? 4 : 3;

        private static bool OwnedBy(NativeDefinitionCommands.Target row, Entity prefab, Unity.Mathematics.float3 position,
            Unity.Mathematics.quaternion rotation) => row.Types.Contains(typeof(OwnerDefinition)) && row.Owner.m_Prefab == prefab &&
            row.Owner.m_Position.Equals(position) && row.Owner.m_Rotation.Equals(rotation);

        private static InvalidOperationException InvalidCommands() => new("NATIVE_COMMANDS_INVALID");
    }
}
