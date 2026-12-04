using System;
using Colossal.Core;
using Game.Common;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    [DisableAutoCreation]
    public sealed partial class ScopedModificationBarrier : ModificationBarrier1
    {
        internal bool CreationStarted { get; private set; }
        internal bool CreationReturned { get; private set; }
        internal bool DestructionStarted { get; private set; }
        internal bool DestructionReturned { get; private set; }
        internal int PendingCount => PendingBuffers.Length;
        protected override void OnCreate()
        {
            CreationStarted = true;
            if (!MainThreadDispatcher.isMainThread) throw new InvalidOperationException("NODE_GENERATION_BARRIER_MAIN_THREAD_REQUIRED");
            base.OnCreate(); Enabled = false; CreationReturned = true;
        }
        protected override void OnUpdate() => throw new InvalidOperationException("NODE_GENERATION_BARRIER_CANNOT_PLAYBACK");
        protected override void OnDestroy()
        {
            DestructionStarted = true;
            if (CreationStarted)
            {
                if (!CreationReturned) throw new InvalidOperationException("NODE_GENERATION_BARRIER_CREATION_UNRESOLVED");
                base.OnDestroy();
            }
            DestructionReturned = true;
        }
        internal EntityCommandBuffer BorrowSingle()
        {
            if (!CreationReturned || DestructionStarted || PendingCount != 1 || !PendingBuffers[0].IsCreated)
                throw new InvalidOperationException("NODE_GENERATION_SINGLE_BUFFER_REQUIRED");
            return PendingBuffers[0];
        }
    }
}
