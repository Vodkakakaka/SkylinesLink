using System;
using Colossal.Core;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    /// <summary>Owns one explicit definition producer and its private command buffer.</summary>
    internal sealed class NativeDefinitionCapture
    {
        private readonly World world;
        internal ObjectDefinitionProducer? Producer { get; private set; }
        internal ObjectDefinitionBarrier? Barrier { get; private set; }
        internal bool ProducerAdded { get; private set; }
        internal bool BarrierAdded { get; private set; }
        internal bool ProducerDestroyAttempted { get; private set; }
        internal bool BarrierDestroyAttempted { get; private set; }
        internal bool ProducerDestroyReturned { get; private set; }
        internal bool BarrierDestroyReturned { get; private set; }
        internal bool ProducerReleased { get; private set; } = true;
        internal bool BarrierReleased { get; private set; } = true;
        internal string? ProducerReleaseFailure { get; private set; }
        internal string? BarrierReleaseFailure { get; private set; }
        internal bool Released => ProducerReleased && BarrierReleased;
        internal bool NativeWorkMayReadSource => Producer is { NativeCallStarted: true, CompletionObserved: false };

        internal NativeDefinitionCapture(World world) { this.world = world; }

        internal void AddBarrier()
        {
            RequireOwner();
            Require(Barrier == null && world.GetExistingSystemManaged<ObjectDefinitionBarrier>() == null,
                "OBJECT_DEFINITION_OWNER_ALREADY_PRESENT");
            // SystemCreated fires after registration and before Add returns.
            // Retain the exact instance even if a callback throws.
            var barrier = new ObjectDefinitionBarrier();
            Barrier = barrier; BarrierReleased = false;
            world.AddSystemManaged(barrier);
            BarrierAdded = true;
            Require(barrier.CreationReturned && ReferenceEquals(barrier.World, world) &&
                ReferenceEquals(world.GetExistingSystemManaged<ObjectDefinitionBarrier>(), barrier), "OBJECT_BARRIER_CREATE_UNCONFIRMED");
        }

        internal void AddProducer()
        {
            RequireOwner();
            Require(BarrierAdded && !BarrierReleased && Producer == null &&
                world.GetExistingSystemManaged<ObjectDefinitionProducer>() == null, "OBJECT_DEFINITION_OWNER_ALREADY_PRESENT");
            var producer = new ObjectDefinitionProducer();
            Producer = producer; ProducerReleased = false;
            world.AddSystemManaged(producer);
            ProducerAdded = true;
            Require(producer.CreationReturned && ReferenceEquals(producer.World, world) &&
                ReferenceEquals(world.GetExistingSystemManaged<ObjectDefinitionProducer>(), producer), "OBJECT_PRODUCER_CREATE_UNCONFIRMED");
        }

        internal bool Release()
        {
            if (!MainThreadDispatcher.isMainThread || NativeWorkMayReadSource) return false;
            ReleaseProducer();
            ReleaseBarrier();
            return Released;
        }

        private void ReleaseProducer()
        {
            if (ProducerReleased || ProducerDestroyAttempted || Producer is not { } producer) return;
            try
            {
                Require(world.IsCreated && ReferenceEquals(producer.World, world) &&
                    ReferenceEquals(world.GetExistingSystemManaged<ObjectDefinitionProducer>(), producer), "PRODUCER_REGISTRATION_UNRESOLVED");
                Require(producer.ParametersCanBeReleased, "PRODUCER_NATIVE_WORK_UNRESOLVED");
                ProducerDestroyAttempted = true;
                world.DestroySystemManaged(producer);
                ProducerDestroyReturned = true;
                ProducerReleased = producer.DestructionReturned && !producer.ParametersCreated && !producer.ParameterAllocationUnconfirmed &&
                    producer.World == null && world.GetExistingSystemManaged<ObjectDefinitionProducer>() == null;
                Require(ProducerReleased, "PRODUCER_RELEASE_UNCONFIRMED");
                ProducerReleaseFailure = null;
            }
            catch (Exception error) { ProducerReleaseFailure = error is CaptureFailure failure ? failure.Message : "PRODUCER_DESTROY_FAILED"; }
        }

        private void ReleaseBarrier()
        {
            if (BarrierReleased || BarrierDestroyAttempted || Barrier is not { } barrier) return;
            try
            {
                Require(world.IsCreated && ReferenceEquals(barrier.World, world) &&
                    ReferenceEquals(world.GetExistingSystemManaged<ObjectDefinitionBarrier>(), barrier), "BARRIER_REGISTRATION_UNRESOLVED");
                Require(!barrier.CreationStarted || barrier.CreationReturned, "BARRIER_CREATION_UNRESOLVED");
                BarrierDestroyAttempted = true;
                world.DestroySystemManaged(barrier);
                BarrierDestroyReturned = true;
                BarrierReleased = barrier.DestructionReturned && barrier.World == null &&
                    world.GetExistingSystemManaged<ObjectDefinitionBarrier>() == null;
                Require(BarrierReleased, "BARRIER_RELEASE_UNCONFIRMED");
                BarrierReleaseFailure = null;
            }
            catch (Exception error) { BarrierReleaseFailure = error is CaptureFailure failure ? failure.Message : "BARRIER_DESTROY_FAILED"; }
        }

        private void RequireOwner()
        {
            Require(MainThreadDispatcher.isMainThread && world.IsCreated, "OBJECT_DEFINITION_WORLD_UNAVAILABLE");
            Require(ObjectDefinitionProducer.Supported, "OBJECT_EXECUTION_NATIVE_BUILD_UNQUALIFIED");
        }

        private static void Require(bool observed, string code) { if (!observed) throw new CaptureFailure(code); }

        internal sealed class CaptureFailure : InvalidOperationException
        {
            internal CaptureFailure(string code) : base(code) { }
        }
    }
}
