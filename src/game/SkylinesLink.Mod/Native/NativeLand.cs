using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.IO;
using System.Security.Cryptography;
using Game;
using Game.Areas;
using Game.City;
using Game.Simulation;
using Game.SceneFlow;
using Game.UI.InGame;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using GameArea = Game.Areas.Area;
using NativeTile = Game.Common.Native;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeLand
    {
        private const int MaximumRegistryEntries = 4096;
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        private delegate bool ReadSelection(MapTilePurchaseSystem owner, bool readOnly, out DynamicBuffer<SelectionElement> selection);
        private static readonly FieldInfo? RegisteredTiles = typeof(MapTileSystem).GetField("m_MapTileQuery", PrivateInstance);
        private static readonly ReadSelection? TryGetSelections = Bind<ReadSelection>("TryGetSelections",
            typeof(bool), typeof(DynamicBuffer<SelectionElement>).MakeByRefType());
        private static readonly Action<MapTilePurchaseSystem>? RefreshStatus = Bind<Action<MapTilePurchaseSystem>>("UpdateStatus");
        private static readonly Guid PurchaseSdk = typeof(MapTilePurchaseSystem).Module.ModuleVersionId;

        internal static bool TryGetRegistry(MapTileSystem map, out EntityQuery query)
        {
            if (RegisteredTiles?.GetValue(map) is EntityQuery registered) { query = registered; return true; }
            query = default;
            return false;
        }

        internal static LandStateV2 Capture(UpdateSystem update, WorldContextSnapshot scope, LandQuery query)
        {
            var source = CurrentSource(update, scope);
            if (!source.HasValue) return Unavailable("SOURCE_UNAVAILABLE");
            var (_, world, purchase) = source.Value;
            return query is LandQueryTiles page ? CaptureTiles(world, purchase, scope, page) : CaptureQuote(world, purchase, scope);
        }

        private static (GameManager Manager, World World, MapTilePurchaseSystem Purchase)? CurrentSource(UpdateSystem update, WorldContextSnapshot scope)
        {
            var manager = NativeMenuBindings.ReadyManager(scope);
            if (manager == null || update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update) ||
                world.GetExistingSystemManaged<MapTilePurchaseSystem>() is not { Enabled: true } purchase)
                return null;
            return (manager, world, purchase);
        }

        internal static LandPurchaseFinished Purchase(UpdateSystem update, WorldContextTracker? context, string id,
            WorldContextSnapshot scope, LandPurchaseTarget target, Action<Action> applyIfCurrent)
        {
            if (context == null || !context.AllowsWorld(scope.InstanceId, scope.Generation) ||
                CurrentSource(update, scope) is not { } source) return Reject("LAND_SCOPE_CHANGED");
            var (manager, world, purchase) = source;
            if (PurchaseSdk != NativeGameBuild.ReviewedUpdateOrder && PurchaseSdk != NativeGameBuild.ParkAdventures)
                return Reject("LAND_PURCHASE_UNSUPPORTED");
            if (!MapTilesUISystem.mapTileViewActive ||
                world.GetExistingSystemManaged<GameScreenUISystem>()?.activeScreen != GameScreenUISystem.GameScreen.Main ||
                manager.userInterface?.overlayBindings?.currentlyActiveScreen != OverlayScreen.None ||
                NativeMilestones.PendingBinding(world)?.value != Entity.Null ||
                !Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted)
                return Reject("LAND_UI_BARRIER");
            var observed = CaptureQuote(world, purchase, scope);
            if (observed is LandStateV2Unavailable unavailable) return Reject(unavailable.Reason);
            var quote = (LandStateV2Quote)observed;
            if (quote.Selection.Count != target.TileCount || quote.SelectionFingerprint != target.SelectionFingerprint)
                return Reject("LAND_SELECTION_CHANGED");
            if (quote.Cost != target.ExpectedCost || quote.UpkeepChange != target.ExpectedUpkeepChange)
                return Reject("LAND_QUOTE_CHANGED");
            if (quote.Restrictions.Count != 0) return Reject(quote.Restrictions[0]);
            var city = world.GetExistingSystemManaged<CitySystem>()!.City;

            bool entered = false, returned = false;
            try
            {
                applyIfCurrent(() => {
                    entered = true;
                    // This is the same entry as the game panel. It rechecks its own price and flags.
                    purchase.PurchaseSelection();
                    returned = true;
                });
            }
            catch when (entered) { }
            if (!entered) return Reject("LAND_COMMIT_GUARD_REJECTED");

            LandPurchaseEvidence? evidence = null;
            try
            {
                if (context.AllowsWorld(scope.InstanceId, scope.Generation) && CurrentSource(update, scope) is { } current &&
                    ReferenceEquals(current.Manager, manager) && ReferenceEquals(current.World, world) &&
                    ReferenceEquals(current.Purchase, purchase) &&
                    world.GetExistingSystemManaged<CitySystem>()?.City == city)
                {
                    var entities = world.EntityManager;
                    int owned = 0;
                    foreach (var row in quote.Selection)
                    {
                        var tile = new Entity { Index = (int)row.EntityIndex, Version = (int)row.EntityVersion };
                        if (IsMapTile(entities, tile) && !entities.HasComponent<NativeTile>(tile)) owned++;
                    }
                    var money = entities.GetComponentData<PlayerMoney>(city);
                    int permits = purchase.GetAvailableTiles();
                    if (!money.m_Unlimited && permits >= 0)
                        evidence = new LandPurchaseEvidence((int)quote.Cash, money.money, (int)quote.RemainingPermits, permits, owned);
                }
            }
            catch (Exception) { /* Preserve uncertain submission when native readback is unavailable. */ }
            return LandPurchaseFinished.FromNativeResult(id, target, returned, evidence);

            LandPurchaseFinished Reject(string reason) => new LandPurchaseFinished(id, SubmissionKnowledge.NotSubmitted, reason);
        }

        private static string Fingerprint(List<LandStateV2QuoteSelectionItem> sortedSelection)
        {
            using var bytes = new MemoryStream(sortedSelection.Count * 8);
            using var writer = new BinaryWriter(bytes);
            foreach (var tile in sortedSelection)
            {
                writer.Write((int)tile.EntityIndex);
                writer.Write((int)tile.EntityVersion);
            }
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes.GetBuffer(), 0, (int)bytes.Length)).Replace("-", "").ToLowerInvariant();
        }

        private static LandStateV2 CaptureTiles(World world, MapTilePurchaseSystem purchase, WorldContextSnapshot scope, LandQueryTiles query)
        {
            var map = world.GetExistingSystemManaged<MapTileSystem>();
            if (map == null || !TryGetRegistry(map, out var registry) || registry.CalculateEntityCount() > MaximumRegistryEntries)
                return Unavailable("SOURCE_UNAVAILABLE");
            int permits = purchase.GetAvailableTiles();
            if (permits < 0) return Unavailable("SOURCE_UNAVAILABLE");
            var entities = world.EntityManager;
            var start = map.GetStartTiles();
            using var tiles = registry.ToEntityArray(Allocator.Temp);
            tiles.Sort(new IndexOrder());
            int offset = 0;
            long after = query.AfterEntityIndex ?? -1;
            while (offset < tiles.Length && tiles[offset].Index <= after) offset++;
            int count = Math.Min((int)query.Limit, tiles.Length - offset);
            var rows = new List<LandStateV2TilesEntriesItem>(count);
            for (int i = 0; i < count; i++)
            {
                Entity tile = tiles[offset + i];
                LandStateV2TilesEntriesItemCenter? center = null;
                if (entities.HasComponent<Geometry>(tile))
                {
                    var position = entities.GetComponentData<Geometry>(tile).m_CenterPosition.xz;
                    if (math.all(math.isfinite(position)) && math.all(math.abs(position) <= 1_000_000_000f))
                        center = new LandStateV2TilesEntriesItemCenter { X = position.x, Z = position.y };
                }
                rows.Add(new LandStateV2TilesEntriesItem { EntityIndex = tile.Index, EntityVersion = tile.Version,
                    Owned = !entities.HasComponent<NativeTile>(tile), Initial = start.Contains(tile), Center = center });
            }
            return new LandStateV2Tiles { Kind = "tiles", Scope = new LandStateV2TilesScope { InstanceId = scope.InstanceId,
                Generation = scope.Generation.ToString(CultureInfo.InvariantCulture) }, RemainingPermits = permits, Entries = rows,
                NextAfterEntityIndex = offset + count < tiles.Length ? rows[count - 1].EntityIndex : (long?)null };
        }

        private static LandStateV2 CaptureQuote(World world, MapTilePurchaseSystem purchase, WorldContextSnapshot scope)
        {
            if (TryGetSelections == null || RefreshStatus == null ||
                world.GetExistingSystemManaged<SelectionToolSystem>() is not { } tool ||
                world.GetExistingSystemManaged<CitySystem>() is not { } city ||
                world.GetExistingSystemManaged<CityConfigurationSystem>() is not { } configuration)
                return Unavailable("SOURCE_UNAVAILABLE");
            if (!purchase.selecting) return Unavailable("NO_SELECTION");
            if (tool.state != SelectionToolSystem.State.Default) return Unavailable("SELECTION_BUSY");
            var entities = world.EntityManager;
            entities.CompleteDependencyBeforeRO<SelectionElement>();
            if (!TryGetSelections(purchase, true, out var selection) || selection.Length == 0) return Unavailable("NO_SELECTION");
            if (selection.Length > LandPurchaseTarget.MaximumSelection) return Unavailable("SELECTION_TOO_LARGE");
            if (!entities.Exists(city.City) || !entities.HasComponent<PlayerMoney>(city.City)) return Unavailable("SOURCE_UNAVAILABLE");

            var rows = new List<LandStateV2QuoteSelectionItem>(selection.Length);
            for (int i = 0; i < selection.Length; i++)
            {
                Entity tile = selection[i].m_Entity;
                if (!IsMapTile(entities, tile) || !entities.HasComponent<NativeTile>(tile)) return Unavailable("INVALID_SELECTION");
                rows.Add(new LandStateV2QuoteSelectionItem { EntityIndex = tile.Index, EntityVersion = tile.Version });
            }
            rows.Sort((a, b) => a.EntityIndex.CompareTo(b.EntityIndex));
            for (int i = 1; i < rows.Count; i++)
                if (rows[i - 1].EntityIndex == rows[i].EntityIndex) return Unavailable("INVALID_SELECTION");

            // Refresh the exact calculation used by the regular purchase action.
            // It updates the native quote cache and does not change the selected tiles or spend money.
            RefreshStatus(purchase);
            int permits = purchase.GetAvailableTiles();
            if (permits < 0) return Unavailable("SOURCE_UNAVAILABLE");
            var status = purchase.status;
            const TilePurchaseErrorFlags unpriced = TilePurchaseErrorFlags.NoCurrentlyAvailable |
                TilePurchaseErrorFlags.NoAvailable | TilePurchaseErrorFlags.NoSelection;
            bool priced = permits > 0 && (status & unpriced) == 0;
            var money = entities.GetComponentData<PlayerMoney>(city.City);
            int? cost = priced ? purchase.cost : (int?)null;
            var restrictions = new List<string>();
            if ((status & TilePurchaseErrorFlags.NoCurrentlyAvailable) != 0) restrictions.Add("NO_CURRENT_PERMITS");
            if ((status & TilePurchaseErrorFlags.NoAvailable) != 0) restrictions.Add("NO_PERMITS_LEFT");
            if ((status & TilePurchaseErrorFlags.InsufficientPermits) != 0 ||
                permits < rows.Count && (status & (TilePurchaseErrorFlags.NoCurrentlyAvailable | TilePurchaseErrorFlags.NoAvailable)) == 0)
                restrictions.Add("INSUFFICIENT_PERMITS");
            if ((status & TilePurchaseErrorFlags.InsufficientFunds) != 0 || cost is int price && money.money < price)
                restrictions.Add("INSUFFICIENT_FUNDS");
            if (money.m_Unlimited) restrictions.Add("UNLIMITED_MONEY");
            if (configuration.unlockMapTiles) restrictions.Add("MAP_TILES_UNLOCKED");
            const TilePurchaseErrorFlags known = unpriced | TilePurchaseErrorFlags.InsufficientFunds | TilePurchaseErrorFlags.InsufficientPermits;
            if ((status & ~known) != 0 || (status & TilePurchaseErrorFlags.NoSelection) != 0 || cost < 0)
                restrictions.Add("QUOTE_UNVERIFIED");
            return new LandStateV2Quote { Kind = "quote", Scope = new LandStateV2QuoteScope { InstanceId = scope.InstanceId,
                Generation = scope.Generation.ToString(CultureInfo.InvariantCulture) }, Selection = rows, RemainingPermits = permits,
                Cash = money.money, Cost = cost, UpkeepChange = priced ? purchase.upkeep : (int?)null, Restrictions = restrictions,
                SelectionFingerprint = Fingerprint(rows) };
        }

        private static bool IsMapTile(EntityManager entities, Entity tile) =>
            entities.Exists(tile) && entities.HasComponent<MapTile>(tile) && entities.HasComponent<GameArea>(tile) &&
            !entities.HasComponent<Temp>(tile) && !entities.HasComponent<Game.Common.Deleted>(tile) && !entities.HasComponent<Disabled>(tile);

        private static LandStateV2Unavailable Unavailable(string reason) => new LandStateV2Unavailable { Kind = "unavailable", Reason = reason };

        private static T? Bind<T>(string name, params Type[] parameters) where T : Delegate
        {
            var method = typeof(MapTilePurchaseSystem).GetMethod(name, PrivateInstance, null, parameters, null);
            return method == null ? null : Delegate.CreateDelegate(typeof(T), method, false) as T;
        }

        private struct IndexOrder : IComparer<Entity>
        {
            public int Compare(Entity a, Entity b) => a.Index.CompareTo(b.Index);
        }
    }
}
