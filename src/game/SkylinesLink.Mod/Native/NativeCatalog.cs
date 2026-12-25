using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Entities;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using FindItIndex = SkylinesLink.Mod.Native.NativeAssetSearch.FindItIndex;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeCatalog
    {
        private sealed class Selection
        {
            internal readonly WorldContextSnapshot Scope;
            internal readonly ToolSystem Tools;
            internal readonly ToolBaseSystem Tool;
            internal readonly PrefabBase Prefab;
            internal readonly string Ticket = Guid.NewGuid().ToString("N");
            private readonly UnityEngine.Vector3? pointer;

            internal Selection(WorldContextSnapshot scope, ToolSystem tools, PrefabBase prefab)
            {
                (Scope, Tools, Tool, Prefab) = (scope, tools, tools.activeTool, prefab);
                if (Tool is ObjectToolSystem) pointer = Game.Input.InputManager.instance.mousePosition;
            }

            internal bool Current(WorldContextSnapshot? scope) =>
                scope?.InstanceId == Scope.InstanceId && scope.Generation == Scope.Generation &&
                Tools.World.IsCreated && ReferenceEquals(Tool, Tools.activeTool) &&
                ReferenceEquals(Prefab, Tools.activePrefab) &&
                (!pointer.HasValue || pointer.Value.Equals(Game.Input.InputManager.instance.mousePosition));
        }

        private Selection? selection;
        internal bool HasSelection => selection != null;

        internal string? CurrentTicket(WorldContextSnapshot scope)
        {
            CheckOwnership(scope);
            return selection?.Ticket;
        }

        internal void CheckOwnership(WorldContextSnapshot? scope)
        {
            if (selection != null && !selection.Current(scope)) selection = null;
        }

        private sealed class Asset
        {
            internal readonly Entity Entity;
            internal readonly PrefabBase Prefab;
            internal readonly bool Locked;
            internal readonly bool? Available;
            internal readonly string? Barrier;
            internal readonly FindItIndex? Index;
            internal readonly object? Row;

            internal Asset(World world, ToolSystem tools, ModEntity reference, string nativeId)
            {
                var manager = world.EntityManager;
                var prefabs = world.GetExistingSystemManaged<PrefabSystem>();
                Entity = Resolve(reference);
                if (prefabs == null || !NativePlacementAssets.TryGetRegistered(manager, prefabs, Entity, out var prefab) ||
                    prefab == null || NativePlacementAssets.ReadNativeId(prefabs, prefab) != nativeId)
                    throw new ModUnavailable("ASSET_CHANGED");
                Prefab = prefab;
                Index = FindItIndex.Open();
                Row = Index?.Row(Entity, Prefab);
                Locked = manager.HasEnabledComponent<Locked>(Entity);
                Available = NativePlacementAssets.ContentAvailable(manager, prefabs, Entity, Prefab);
                var kind = NativePlacementAssets.PlaceableKind(manager, Entity, Prefab, manager.HasComponent<PlaceableNetData>(Entity));
                Barrier = Locked ? "ASSET_LOCKED" : Available != true ? "CONTENT_UNAVAILABLE" :
                    NativePlacementAssets.Growable(manager, Entity) ? "REQUIRES_ZONING" :
                    kind == "upgrade" ? "REQUIRES_PARENT" :
                    kind == null ? "NOT_PLACEMENT_ASSET" :
                    (kind == "object" || kind == "decal") && NativePlacementAssets.VariantBarrier(manager, Entity) is string barrier
                        ? barrier :
                    tools.ignoreErrors ? "NORMAL_COLLISIONS_REQUIRED" :
                    tools.activeTool is not DefaultToolSystem || tools.selected != Unity.Entities.Entity.Null
                        ? "PLAYER_TOOL_ACTIVE" : null;
            }
        }

        private static ToolSystem Tools(World world) => world.GetExistingSystemManaged<ToolSystem>() ??
            throw new ModUnavailable("TOOL_SYSTEM_UNAVAILABLE");

        internal CatalogResult Read(World world, WorldContextSnapshot scope, CatalogQuery query)
        {
            CheckOwnership(scope);
            var tools = Tools(world);
            var source = query.Scope;
            switch (query.Topic)
            {
                case CatalogQueryTopicServices: return Services(world, source, tools);
                case CatalogQueryTopicLanguage q: return Language(source, q.Key);
                case CatalogQueryTopicCategories q: return Categories(source, q.Page);
                case CatalogQueryTopicImporters q: return Importers(source, q.Page);
                case CatalogQueryTopicTags q: return Tags(source, new Asset(world, tools, q.Ref, q.NativeId), q);
                case CatalogQueryTopicAsset q:
                    var asset = new Asset(world, tools, q.Ref, q.NativeId);
                    var prefab = asset.Prefab;
                    var modId = NativeTextFact.Read(() => prefab.asset?.GetMeta().platformID, 16).Value;
                    bool selected = ReferenceEquals(tools.activePrefab, prefab);
                    var icon = prefab.TryGet<UIObject>(out var ui) ? Icon(ui.m_Icon) : null;
                    return new CatalogResultAsset {
                        Kind = "asset", Scope = source, Ref = q.Ref, NativeId = q.NativeId,
                        Name = NativeTextFact.Read(() => prefab.name, 128).Value,
                        Type = prefab.GetType().Name, SourceModId = NativeActiveMods.IsId(modId) ? modId : null,
                        Available = asset.Available, Locked = asset.Locked, Selected = selected,
                        CanSelect = asset.Barrier == null, SelectionReason = asset.Barrier,
                        ActiveTool = tools.activeTool?.toolID, Selection = selected ? selection?.Ticket : null,
                        Icon = icon, LibraryIcon = LookupIcon(prefab, icon),
                        FindIt = asset.Row is not { } row ? null : new CatalogResultAssetFindIt {
                            Name = Label(row, "Name"), Category = Name(row, "Category"), SubCategory = Name(row, "SubCategory"),
                            Favorite = Get<bool>(row, "IsFavorited"), UiOrder = Get<int>(row, "UIOrder"),
                            Thumbnail = Icon(Label(row, "Thumbnail", 512)), CustomTags = Count(row, "Tags"),
                            FallbackThumbnail = Icon(Label(row, "FallbackThumbnail", 512)), Random = Get<bool>(row, "IsRandom"),
                            CategoryThumbnail = Icon(Label(row, "CategoryThumbnail", 512)),
                            CreatorTags = Count(row, "CreatorTags"),
                        },
                    };
                default: throw new ModUnavailable("INVALID_MOD_TOPIC");
            }
        }

        // Expose local UI resources, never a file system path or a remote image.
        private static string? Icon(string? value)
        {
            if (string.IsNullOrEmpty(value) || value!.Length > 512 || !value.StartsWith("coui://", StringComparison.OrdinalIgnoreCase) ||
                value.IndexOf("..", StringComparison.Ordinal) >= 0 || value.IndexOf('\\') >= 0 ||
                value.IndexOf(':', 5) >= 0 || value.Any(char.IsControl)) return null;
            return value;
        }

        internal void Apply(ModCall call, CatalogApplyQueryTarget target)
        {
            var tools = Tools(call.World);
            CheckOwnership(call.Scope);
            switch (target)
            {
                case CatalogApplyQueryTargetFavorite q:
                    Edit(call, new Asset(call.World, tools, q.Ref, q.NativeId), q.Expected, q.Desired, null);
                    break;
                case CatalogApplyQueryTargetTag q:
                    Edit(call, new Asset(call.World, tools, q.Ref, q.NativeId), q.Expected, q.Desired, q.Tag);
                    break;
                case CatalogApplyQueryTargetSelect q:
                    var asset = new Asset(call.World, tools, q.Ref, q.NativeId);
                    if (asset.Barrier != null) throw new ModUnavailable(asset.Barrier);
                    call.Submit(() =>
                    {
                        if (!tools.ActivatePrefabTool(asset.Prefab)) throw new ModUnavailable("TOOL_REFUSED_ASSET");
                        selection = new Selection(call.Scope, tools, asset.Prefab);
                    });
                    call.Follow(5, () =>
                    {
                        CheckOwnership(call.Scope);
                        if (selection == null || tools.ignoreErrors) call.Fail("SELECTION_UNCONFIRMED");
                        else call.Finish("ASSET_SELECTED", "prepared", selection.Ticket);
                    });
                    break;
                case CatalogApplyQueryTargetRelease q:
                    if (selection == null || selection.Ticket != q.Selection)
                        throw new ModUnavailable("SELECTION_CHANGED");
                    call.Submit(() => tools.ActivatePrefabTool(null));
                    call.Follow(5, () =>
                    {
                        if (tools.activeTool is DefaultToolSystem && tools.activePrefab == null)
                            call.Finish("SELECTION_RELEASED", "cancelled", q.Selection);
                        else call.Fail("RELEASE_UNCONFIRMED");
                    });
                    break;
                default: throw new ModUnavailable("MOD_ACTION_UNAVAILABLE");
            }
        }

        private static void Edit(ModCall call, Asset asset, bool expected, bool desired, string? tag)
        {
            if (asset.Row is not { } row || asset.Index == null) throw new ModUnavailable("ASSET_NOT_INDEXED");
            var api = asset.Index.Api;
            if (tag != null && (tag.Any(char.IsControl) || Call(api, "NormalizeTag", tag) as string != tag))
                throw new ModUnavailable("INVALID_TAG");
            var name = Get<string>(row, "PrefabName");
            bool Includes(object? tags) => tags is IEnumerable<string> values && values.Contains(tag!, StringComparer.OrdinalIgnoreCase);
            bool Value()
            {
                bool live = tag == null ? Get<bool>(row, "IsFavorited") : Includes(ModApi.Read(row, "Tags"));
                bool stored = tag == null ? Call(api, "IsFavorited", name) is true : Includes(Call(api, "GetTags", name));
                if (live != stored || !ReferenceEquals(asset.Index.Row(asset.Entity, asset.Prefab), row))
                    throw new ModUnavailable("FIND_IT_INDEX_CHANGED");
                return live;
            }
            string reference = Id(asset.Entity);
            bool before = Value();
            if (before == desired) { call.Finish("INDEX_UNCHANGED", "unchanged", reference); return; }
            if (before != expected) throw new ModUnavailable("FIND_IT_INDEX_CHANGED");
            call.Submit(() =>
            {
                if (tag == null) Call(api, "ToggleFavorited", asset.Entity.Index);
                else Call(api, desired ? "AddTag" : "RemoveTag", asset.Entity.Index, tag);
            });
            if (Value() != desired) call.Fail("FIND_IT_CHANGE_UNCONFIRMED");
            else call.Finish(tag == null ? "FAVORITE_INDEXED" : "TAG_INDEXED", "changed", reference, 1);
        }
    }
}
