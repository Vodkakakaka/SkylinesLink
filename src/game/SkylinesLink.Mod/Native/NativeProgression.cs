using System;
using System.Reflection;
using Colossal.PSI.Common;
using Game;
using Game.Areas;
using Game.City;
using Game.Prefabs;
using Game.Simulation;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Simulation;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeProgression
    {
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        private static readonly FieldInfo? OwnedTiles = typeof(MapTilePurchaseSystem).GetField("m_OwnedTileQuery", PrivateInstance);
        private static readonly FieldInfo? Milestones = typeof(MilestoneSystem).GetField("m_MilestoneGroup", PrivateInstance);

        internal static ProgressionCapture? Capture(UpdateSystem update, WorldContextSnapshot scope)
        {
            if (NativeMenuBindings.ReadyManager(scope) is not { } manager || update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update)) return null;
            var city = world.GetExistingSystemManaged<CitySystem>();
            var configuration = world.GetExistingSystemManaged<CityConfigurationSystem>();
            var entities = world.EntityManager;
            if (city == null || configuration == null || !entities.Exists(city.City) || !entities.HasComponent<MilestoneLevel>(city.City)) return null;

            int achieved = entities.GetComponentData<MilestoneLevel>(city.City).m_AchievedMilestone;
            int? points = entities.HasComponent<DevTreePoints>(city.City) ? entities.GetComponentData<DevTreePoints>(city.City).m_Points : (int?)null;
            bool unlockMapTiles = configuration.unlockMapTiles;
            var providers = NativeProgressionProviders.Capture(manager.modManager, world);
            var reward = CaptureRewards(world, unlockMapTiles, providers.CustomMilestone);
            return new ProgressionCapture(scope, achieved, city.XP, configuration.unlockAll, points,
                CaptureLand(world, unlockMapTiles), reward.Rows, tiles529: providers.Tiles, tileSettings: providers.Settings,
                grantedStartingPermits: reward.StartingPermits, gameAchievementsEnabled: PlatformManager.instance?.achievementsEnabled,
                achievementFixer: providers.Fixer, fixerMonitoring: providers.Monitoring);
        }

        private static LandProgress? CaptureLand(World world, bool unlockMapTiles)
        {
            var map = world.GetExistingSystemManaged<MapTileSystem>();
            var purchase = world.GetExistingSystemManaged<MapTilePurchaseSystem>();
            if (map == null || purchase == null || !NativeLand.TryGetRegistry(map, out var registeredQuery) ||
                OwnedTiles?.GetValue(purchase) is not EntityQuery ownedQuery) return null;
            int registered = registeredQuery.CalculateEntityCount();
            int owned = ownedQuery.CalculateEntityCountWithoutFiltering();
            int start = map.GetStartTiles().Length;
            if (registered <= 0 || owned > registered || start > registered) return null;

            // The live method includes the effective rules and any active replacement.
            int permits = purchase.GetAvailableTiles();
            return permits < 0 ? (LandProgress?)null : new LandProgress(registered, owned, start, permits, unlockMapTiles);
        }

        private static (MilestoneReward[]? Rows, int? StartingPermits) CaptureRewards(World world, bool unlockMapTiles, ComponentType? customMilestone)
        {
            var source = world.GetExistingSystemManaged<MilestoneSystem>();
            if (source == null || Milestones?.GetValue(source) is not EntityQuery query) return (null, null);
            int count = query.CalculateEntityCount();
            if (count == 0 || count > ProgressionCapture.MaximumMilestones) return (null, null);

            using var milestones = query.ToEntityArray(Allocator.Temp);
            var entities = world.EntityManager;
            var rewards = new MilestoneReward[milestones.Length];
            int rows = 0;
            bool validIndices = true;
            long startingPermits = 0;
            for (int index = 0; index < milestones.Length; index++)
            {
                Entity milestone = milestones[index];
                if (entities.HasComponent<Game.Common.Deleted>(milestone)) continue;
                var data = entities.GetComponentData<MilestoneData>(milestone);
                bool locked = entities.HasComponent<Locked>(milestone) && entities.IsComponentEnabled<Locked>(milestone);
                if (customMilestone is ComponentType marker && entities.HasComponent(milestone, marker))
                {
                    if (!locked) startingPermits += data.m_MapTiles;
                    continue;
                }
                validIndices &= data.m_Index >= 0;
                rewards[rows++] = new MilestoneReward(data.m_Index, data.m_XpRequried, data.m_Reward, data.m_DevTreePoints,
                    unlockMapTiles ? 0 : data.m_MapTiles, data.m_LoanLimit, !locked);
            }
            int? granted = customMilestone.HasValue && startingPermits is >= 0 and <= int.MaxValue
                ? (int?)startingPermits : null;
            if (!validIndices || rows == 0) return (null, granted);
            if (rows != rewards.Length) Array.Resize(ref rewards, rows);
            Array.Sort(rewards, (left, right) => left.Index.CompareTo(right.Index));
            for (int index = 1; index < rewards.Length; index++)
                if (rewards[index - 1].Index == rewards[index].Index) return (null, granted);
            return (rewards, granted);
        }
    }
}
