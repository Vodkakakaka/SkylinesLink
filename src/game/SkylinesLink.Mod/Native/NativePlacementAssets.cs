using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Colossal.Entities;
using Colossal.IO.AssetDatabase;
using Game;
using Game.Common;
using Game.Prefabs;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using AssetContent = SkylinesLink.Contracts.PlacementAssetsPageV4PageEntriesItemContent;
using AssetPrerequisite = SkylinesLink.Contracts.PlacementAssetsPageV4PageEntriesItemContentPrerequisitesItem;
using Hash128 = Colossal.Hash128;

namespace SkylinesLink.Mod.Native
{
    internal static class NativePlacementAssets
    {
        // Both public MCP projections must fit the existing 64 KiB frame with full names and prerequisites.
        private const int MaximumToolbarGroups = 128, PageSize = 11;

        internal static PlacementAssetResolveResultV3 Resolve(World world, EntityReadQuery query)
        {
            if (!TryParseNativeId(query.NativeAssetId!, out var id)) return ResolveUnavailable("INVALID_NATIVE_ASSET_ID");
            if (world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs) return ResolveUnavailable("SOURCE_UNAVAILABLE");
            var entities = world.EntityManager;
            if (!prefabs.TryGetPrefab(id, out var prefab) || prefab == null || !prefabs.TryGetEntity(prefab, out var entity) ||
                entity.Index <= 0 || entity.Version <= 0 || !IsRegisteredEntity(entities, entity) ||
                prefab.GetPrefabID().ToUrlSegment() != query.NativeAssetId)
                return ResolveUnavailable("ASSET_UNAVAILABLE");

            string? itemKind = PlaceableKind(entities, entity, prefab, entities.HasComponent<PlaceableNetData>(entity));
            if (itemKind == null) return ResolveUnavailable("NOT_PLACEMENT_ASSET");
            return new PlacementAssetResolveResultV3ResolvedPlacementAsset {
                Kind = "resolvedPlacementAsset", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Asset = new() { Index = entity.Index, Version = entity.Version, NativeId = query.NativeAssetId! },
                ItemKind = itemKind, Locked = entities.HasEnabledComponent<Locked>(entity),
            };
        }

        private static bool TryParseNativeId(string text, out PrefabID id)
        {
            id = default;
            var parts = text.Split('/');
            if (parts.Length is < 2 or > 3 || parts[0].Length == 0 || parts[1].Length == 0) return false;
            Hash128 hash = default;
            if (parts.Length == 3 && (!Hash128.TryParse(parts[2], out hash) || !hash.isValid)) return false;
            id = new PrefabID(Uri.UnescapeDataString(parts[0]), Uri.UnescapeDataString(parts[1]), hash);
            return id.ToUrlSegment() == text;
        }

        internal static PlacementAssetResolveResultV3Unavailable ResolveUnavailable(string reason) => new() { Kind = "unavailable", Reason = reason };

        internal static PlacementAssetsPageV4 Capture(UpdateSystem update, WorldContextSnapshot scope, PlacementAssetsQuery query)
        {
            var world = update.World;
            if (NativeMenuBindings.ReadyManager(scope) == null || world is not { IsCreated: true } ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update) ||
                world.GetExistingSystemManaged<PrefabSystem>() is not { } prefabs) return Failure("SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            if (query.Group == null) return ReadToolbar(entities, prefabs, query);

            var group = new Entity { Index = (int)query.Group.Index, Version = (int)query.Group.Version };
            if (!TryGetRegistered(entities, prefabs, group, out _) || GroupKind(entities, group) == null ||
                !entities.TryGetBuffer<UIGroupElement>(group, true, out var buffer))
                return Failure("GROUP_UNAVAILABLE");

            var handle = entities.GetBufferTypeHandle<UIGroupElement>(true);
            var chunk = entities.GetChunk(group);
            int slots = buffer.Length;
            string membership = ScopedMembership(query.Scope, FormattableString.Invariant(
                $"{group.Index}:{group.Version}:{chunk.SequenceNumber}:{chunk.GetOrderVersion()}:{chunk.GetChangeVersion(ref handle)}:{slots}"));
            if (ValidateCursor(query, membership, slots, out int offset) is { } failure) return Failure(failure);

            int count = Math.Min(PageSize, slots - offset);
            var entries = new List<PlacementAssetsPageV4PageEntriesItem>(count);
            for (int i = offset; i < offset + count; i++)
                entries.Add(ReadEntry(entities, prefabs, buffer[i].m_Prefab));
            return Page(query, offset, slots, entries, membership);
        }

        private static PlacementAssetsPageV4 ReadToolbar(EntityManager entities, PrefabSystem prefabs, PlacementAssetsQuery query)
        {
            // The same source components as ToolbarUISystem's desktop root query.
            using var roots = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<UIToolbarGroupData>(), ComponentType.ReadOnly<UIGroupElement>() },
                None = new[] { ComponentType.ReadOnly<Deleted>() }
            });
            if (roots.CalculateEntityCount() > MaximumToolbarGroups) return Failure("ROOT_LIMIT");
            using var groups = roots.ToEntityArray(Allocator.Temp);
            string membership = ScopedMembership(query.Scope,
                FormattableString.Invariant($"roots:{roots.GetCombinedComponentOrderVersion(false)}:{groups.Length}"));
            if (ValidateCursor(query, membership, groups.Length, out int offset) is { } failure) return Failure(failure);

            // Stable order when the chunks' traversal order changes without a group change.
            groups.Sort(new EntityOrder());
            int count = Math.Min(PageSize, groups.Length - offset);
            var entries = new List<PlacementAssetsPageV4PageEntriesItem>(count);
            for (int i = offset; i < offset + count; i++) entries.Add(ReadEntry(entities, prefabs, groups[i]));
            return Page(query, offset, groups.Length, entries, membership);
        }

        private static PlacementAssetsPageV4PageEntriesItem ReadEntry(EntityManager entities, PrefabSystem prefabs, Entity entity)
        {
            var entry = new PlacementAssetsPageV4PageEntriesItem { ItemKind = "unavailable",
                Ref = entity == Entity.Null ? null : new PlacementAssetsPageV4PageEntriesItemRef { Index = entity.Index, Version = entity.Version } };
            if (!TryGetRegistered(entities, prefabs, entity, out var prefab)) return entry;

            entry.Name = NativeTextFact.Read(() => prefab!.name, 128).Value;
            if (entry.Name != null) entry.NativeId = ReadNativeId(prefabs, prefab!);
            entry.Locked = entities.HasEnabledComponent<Locked>(entity);
            entry.ItemKind = GroupKind(entities, entity) ?? "other";
            if (entry.ItemKind != "other") return entry;

            entry.Content = ReadContent(entities, prefabs, entity, prefab!);
            if (entities.TryGetComponent<BuildingData>(entity, out var building) && building.m_LotSize.x > 0 && building.m_LotSize.y > 0)
                entry.LotCells = new PlacementAssetsPageV4PageEntriesItemLotCells { Width = building.m_LotSize.x, Depth = building.m_LotSize.y };
            if (entities.TryGetComponent<PlaceableObjectData>(entity, out var obj)) entry.BaseObjectCost = obj.m_ConstructionCost;
            if (entities.TryGetComponent<PlaceableNetData>(entity, out var net)) entry.DefaultNetworkCost = net.m_DefaultConstructionCost;
            entry.ItemKind = PlaceableKind(entities, entity, prefab!, entry.DefaultNetworkCost.HasValue) ?? entry.ItemKind;
            return entry;
        }

        private static AssetContent ReadContent(EntityManager entities, PrefabSystem prefabs, Entity asset, PrefabBase prefab)
        {
            var prerequisites = new List<AssetPrerequisite>(2);
            bool hasContent = entities.TryGetComponent<ContentPrerequisiteData>(asset, out var content);
            if (hasContent)
                prerequisites.Add(ReadPrerequisite(entities, prefabs, content.m_ContentPrerequisite, "content"));
            if (entities.TryGetComponent<ModPrerequisiteData>(asset, out var mod) &&
                (!hasContent || content.m_ContentPrerequisite != mod.m_ContentPrerequisite))
                prerequisites.Add(ReadPrerequisite(entities, prefabs, mod.m_ContentPrerequisite, "mod"));
            return new AssetContent { Source = ReadSource(prefab), Prerequisites = prerequisites };
        }

        private static string? ReadSource(PrefabBase prefab)
        {
            try
            {
                return prefab.asset?.database switch
                {
                    AssetDatabase<ParadoxMods> => "paradoxMods",
                    AssetDatabase<User> => "local",
                    _ => prefab.isBuiltin ? "builtin" : null
                };
            }
            catch (Exception) { return null; }
        }

        private static AssetPrerequisite ReadPrerequisite(EntityManager entities, PrefabSystem prefabs, Entity entity, string kind)
        {
            var result = new AssetPrerequisite { Kind = kind };
            if (!TryGetRegistered(entities, prefabs, entity, out var registered) || registered is not ContentPrefab gate)
                return result;

            result.Ref = new() { Index = entity.Index, Version = entity.Version };
            if (entities.TryGetComponent<ContentData>(entity, out var data))
            {
                result.RequiresAccount = (data.m_Flags & ContentFlags.RequirePdxLogin) != 0;
                if ((data.m_Flags & ContentFlags.RequireDlc) != 0) result.DlcId = data.m_DlcID;
                if ((data.m_Flags & ContentFlags.RequireMod) != 0 && gate.TryGet<ModRequirement>(out var requirement))
                    result.ModId = NativeTextFact.Read(() => requirement.m_ModId, 64).Value;
            }
            try { result.Available = gate.IsAvailable(); }
            catch (Exception) { /* Keep the separately observed declaration. */ }
            return result;
        }

        internal static bool? ContentAvailable(EntityManager entities, PrefabSystem prefabs, Entity entity, PrefabBase prefab)
        {
            try
            {
                if (entities.TryGetComponent<ContentPrerequisiteData>(entity, out var declaration) && declaration.m_ContentPrerequisite != Entity.Null)
                {
                    if (!NativePlacementAssets.TryGetRegistered(entities, prefabs, declaration.m_ContentPrerequisite, out var registered) ||
                        registered is not ContentPrefab content) return null;
                    if (!content.IsAvailable()) return false;
                }
                else if (prefab.TryGet<ContentPrerequisite>(out _)) return null;
                if (!prefab.isSubscribedMod) return true;
                string? platformId = prefab.asset?.GetMeta().platformID;
                if (string.IsNullOrEmpty(platformId)) return null;
                return (prefab.asset?.database?.dataSource as ParadoxModsDataSource)?.ContainsActiveMod(platformId!);
            }
            catch (Exception) { return null; }
        }

        internal static string ScopedMembership(PlacementAssetsQueryScope scope, string nativeVersion) =>
            ScopedMembership(scope.InstanceId, scope.Generation, nativeVersion);

        internal static string ScopedMembership(string instanceId, string generation, string nativeVersion)
        {
            using var sha = SHA256.Create();
            byte[] observation = Encoding.UTF8.GetBytes(instanceId + "\n" + generation + "\n" + nativeVersion);
            return BitConverter.ToString(sha.ComputeHash(observation)).Replace("-", "").ToLowerInvariant();
        }

        internal static bool TryGetRegistered(EntityManager entities, PrefabSystem prefabs, Entity entity, out PrefabBase? prefab)
        {
            prefab = null;
            return IsRegisteredEntity(entities, entity) && TryGetRegistration(prefabs, entity, out prefab);
        }

        internal static bool IsRegisteredEntity(EntityManager entities, Entity entity) => entity != Entity.Null &&
            entities.Exists(entity) && entities.HasEnabledComponent<PrefabData>(entity) && !entities.HasComponent<Deleted>(entity);

        internal static bool TryGetRegistration(PrefabSystem prefabs, Entity entity, out PrefabBase? prefab) =>
            prefabs.TryGetPrefab<PrefabBase>(entity, out prefab) && prefab != null &&
            prefabs.TryGetEntity(prefab, out var registered) && registered == entity;

        internal static bool HasContentPrerequisite(PrefabBase prefab) => prefab.TryGet<ContentPrerequisite>(out _) ||
            prefab.asset != null && !string.IsNullOrEmpty(prefab.asset.GetMeta().platformID);

        internal static string? ReadNativeId(PrefabSystem prefabs, PrefabBase prefab) => NativeTextFact.Read(() =>
        {
            var id = prefab.GetPrefabID();
            return prefabs.TryGetPrefab(id, out var canonical) && ReferenceEquals(canonical, prefab)
                ? id.ToUrlSegment() : null;
        }, 512).Value;

        internal static bool Growable(EntityManager entities, Entity entity) =>
            entities.HasComponent<SpawnableBuildingData>(entity) && !entities.HasComponent<SignatureBuildingData>(entity);

        internal static string? BuildingKind(EntityManager entities, Entity entity, PrefabBase prefab)
        {
            if (prefab is BuildingExtensionPrefab || entities.HasComponent<ServiceUpgradeData>(entity) ||
                entities.HasComponent<BuildingExtensionData>(entity)) return "upgrade";
            return prefab is BuildingPrefab && !Growable(entities, entity) && entities.HasComponent<PlaceableObjectData>(entity) &&
                !entities.HasComponent<AssetStampData>(entity) ? "building" : null;
        }

        internal static string? PlaceableKind(EntityManager entities, Entity entity, PrefabBase prefab, bool placeableNetwork)
        {
            if (prefab is AssetStampPrefab && entities.HasComponent<AssetStampData>(entity)) return "assetStamp";
            if (BuildingKind(entities, entity, prefab) is { } building) return building;
            if (placeableNetwork && prefab is NetGeometryPrefab) return prefab is RoadPrefab ? "road" : "network";
            if (prefab is not StaticObjectPrefab || prefab is BuildingPrefab || Growable(entities, entity) ||
                !entities.HasComponent<PlaceableObjectData>(entity)) return null;
            return IsDecal(entities, entity) ? "decal" : "object";
        }

        // Some packs use a static placeholder to choose a building extension.
        // Such a group belongs to the parent building even if the wrapper has a mesh.
        internal static string? VariantBarrier(EntityManager entities, Entity id)
        {
            if (!entities.TryGetBuffer<PlaceholderObjectElement>(id, true, out var variants)) return null;
            if (variants.Length == 0) return "NO_PLACEMENT_VARIANTS";
            foreach (var item in variants)
                if (!entities.HasComponent<BuildingExtensionData>(item.m_Object) &&
                    !entities.HasComponent<ServiceUpgradeData>(item.m_Object)) return null;
            return "REQUIRES_PARENT";
        }

        // A subscription can contain both a render mesh and the usable object. Only classify the latter.
        internal static bool IsDecal(EntityManager entities, Entity entity) =>
            entities.TryGetBuffer<SubMesh>(entity, true, out var meshes) && meshes.Length != 0 &&
            entities.TryGetComponent<MeshData>(meshes[0].m_SubMesh, out var mesh) &&
            (mesh.m_State & MeshFlags.Decal) != 0;

        private static string? GroupKind(EntityManager entities, Entity entity) => entities.HasComponent<UIToolbarGroupData>(entity) ? "toolbarGroup" :
            entities.HasComponent<UIAssetMenuData>(entity) ? "menu" : entities.HasComponent<UIAssetCategoryData>(entity) ? "category" : null;

        private static string? ValidateCursor(PlacementAssetsQuery query, string membership, int slots, out int offset)
        {
            offset = (int)(query.Page?.Offset ?? 0);
            if (query.Page == null) return null;
            if (query.Page.Membership != membership) return "CONTENT_CHANGED";
            return offset < slots ? null : "PAGE_OUT_OF_RANGE";
        }

        private static PlacementAssetsPageV4 Page(PlacementAssetsQuery query, int offset, int slots,
            List<PlacementAssetsPageV4PageEntriesItem> entries, string membership) =>
            new PlacementAssetsPageV4Page { Kind = "page",
                Scope = new PlacementAssetsPageV4PageScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                Group = query.Group is { } group ? new PlacementAssetsPageV4PageGroup { Index = group.Index, Version = group.Version } : null,
                Offset = offset, TotalSlots = slots, Entries = entries,
                Next = offset + entries.Count < slots
                    ? new PlacementAssetsPageV4PageNext { Offset = offset + entries.Count, Membership = membership } : null };

        internal readonly struct EntityOrder : IComparer<Entity>
        {
            public int Compare(Entity left, Entity right) => left.Index.CompareTo(right.Index);
        }

        private static PlacementAssetsPageV4 Failure(string reason) => new PlacementAssetsPageV4Unavailable { Kind = "unavailable", Reason = reason };
    }
}
