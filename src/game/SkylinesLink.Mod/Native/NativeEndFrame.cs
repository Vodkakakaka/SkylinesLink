using System;
using System.Diagnostics;
using System.Reflection;
using Game;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeEndFrame
    {
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        private delegate ref UnsafeList<EntityCommandBuffer> PendingBuffersGetter(EntityCommandBufferSystem owner);
        private static readonly PendingBuffersGetter? PendingBuffers = BindPendingBuffers();
        private static readonly FieldInfo? Allowed = typeof(SafeCommandBufferSystem).GetField("m_IsAllowed", PrivateInstance);
        private static readonly FieldInfo? LoopClock = typeof(EndFrameBarrier).GetField("m_Stopwatch", PrivateInstance);
        private static readonly Guid PreviousEntities = new Guid("bfb47e8c9b6e4acf8c6dc80a7bff1c41");
        private static readonly Guid CurrentEntities = new Guid("448ca7c52c89423097335ec411e01f75");

        internal static bool Supported { get; } =
            MatchesSdk(typeof(EndFrameBarrier).Module.ModuleVersionId, typeof(EntityCommandBufferSystem).Module.ModuleVersionId) &&
            PendingBuffers != null && Allowed?.FieldType == typeof(bool) && LoopClock?.FieldType == typeof(Stopwatch);

        private static bool MatchesSdk(Guid game, Guid entities) =>
            game == NativeGameBuild.ReviewedUpdateOrder && entities == PreviousEntities ||
            game == NativeGameBuild.ParkAdventures && entities == CurrentEntities;

        private static bool IsCurrent(World world, EndFrameBarrier barrier) =>
            world.IsCreated && ReferenceEquals(world.GetExistingSystemManaged<EndFrameBarrier>(), barrier);

        internal static Stopwatch? OpenQueueClock(World world, EndFrameBarrier? barrier) =>
            barrier != null && IsCurrent(world, barrier) && barrier.Enabled &&
            Allowed?.GetValue(barrier) is true && LoopClock?.GetValue(barrier) is Stopwatch { IsRunning: true } clock ? clock : null;

        // Native destruction frees the backing pointer. Borrow it only from the live registered owner.
        internal static int? PendingCount(World world, EndFrameBarrier barrier) =>
            IsCurrent(world, barrier) && PendingBuffers is { } read ? read(barrier).Length : (int?)null;

        internal static bool QueueEmpty(EntityCommandBufferSystem? barrier) =>
            barrier != null && PendingBuffers != null && PendingBuffers(barrier).Length == 0;

        private static PendingBuffersGetter? BindPendingBuffers()
        {
            var method = typeof(EntityCommandBufferSystem).GetProperty("PendingBuffers", PrivateInstance)?.GetGetMethod(true);
            if (method == null) return null;
            try { return Delegate.CreateDelegate(typeof(PendingBuffersGetter), method, false) as PendingBuffersGetter; }
            catch (MemberAccessException) { return null; }
        }
    }
}
