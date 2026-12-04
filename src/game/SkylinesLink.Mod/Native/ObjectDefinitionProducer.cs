using System;
using System.Reflection;
using Colossal.Core;
using Colossal.Entities;
using Game.Common;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using AgeMask = Game.Tools.AgeMask;

namespace SkylinesLink.Mod.Native
{
    /// <summary>
    /// One parameterized native definition capture in an explicitly owned system.
    /// The native queue is observed and discarded without playback.
    /// </summary>
    [DisableAutoCreation]
    public sealed partial class ObjectDefinitionProducer : ObjectToolBaseSystem
    {
        private static readonly (MethodInfo? Method, object? Overrides, FieldInfo? SpawnableQuery) DefinitionCall = BindDefinitionCall();
        private NativeList<ControlPoint> points;
        private ObjectDefinitionBarrier? output;
        private Entity prefab, theme, original, fixedUpgradeOwner;
        private RandomSeed seed;
        private AgeMask ages;
        private bool leftHandTraffic, armed, attempted, returned, completed;
        private bool parameterAllocationAttempted, parameterAllocationReturned;

        internal bool CreationStarted { get; private set; }
        internal bool CreationReturned { get; private set; }
        internal bool DestructionStarted { get; private set; }
        internal bool DestructionReturned { get; private set; }

        public override string toolID => "SkylinesLink.DefinitionCapture";
        public override PrefabBase GetPrefab() => null!;
        public override bool TrySetPrefab(PrefabBase value) => false;

        internal bool NativeCallStarted => attempted;
        internal bool NativeCallReturned => returned;
        internal bool CompletionObserved => completed;
        internal Entity CapturedPrefab => prefab;
        internal Entity CapturedOriginal => original;
        internal Entity CapturedFixedUpgradeOwner => fixedUpgradeOwner;
        internal bool ParametersCreated => points.IsCreated;
        internal bool ParameterAllocationUnconfirmed => parameterAllocationAttempted && !parameterAllocationReturned;
        internal bool ParametersCanBeReleased => !ParameterAllocationUnconfirmed && (!attempted || completed);
        internal static bool Supported => DefinitionCall.Method != null;

        internal void CompleteReadDependencies() => Dependency.Complete();

        protected override void OnCreate()
        {
            CreationStarted = true;
            // World.CreateSystemManaged still invokes the inherited compiler
            // chain. This method deliberately replaces Tool/Game registration:
            // no input states, ToolSystem.tools entry or scene callbacks exist.
            RequireMainThread();
            Enabled = false;
            if (!Supported)
                throw new InvalidOperationException("OBJECT_PRODUCER_NATIVE_BUILD_UNQUALIFIED");
            m_ObjectSearchSystem = World.GetExistingSystemManaged<Game.Objects.SearchSystem>()
                ?? throw new InvalidOperationException("OBJECT_PRODUCER_SEARCH_UNAVAILABLE");
            m_WaterSystem = World.GetExistingSystemManaged<WaterSystem>()
                ?? throw new InvalidOperationException("OBJECT_PRODUCER_WATER_UNAVAILABLE");
            m_TerrainSystem = World.GetExistingSystemManaged<TerrainSystem>()
                ?? throw new InvalidOperationException("OBJECT_PRODUCER_TERRAIN_UNAVAILABLE");
            CreationReturned = true;
        }

        // SystemBase's Before/AfterOnUpdate remain active, refreshing and
        // publishing real ECS dependencies. ToolBase's input hooks do not run.
        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }

        internal void CaptureOnce(ObjectDefinitionBarrier barrier, Entity objectPrefab, Entity cityTheme,
            bool cityLeftHandTraffic, ControlPoint point, RandomSeed randomSeed, AgeMask ageMask,
            Entity originalEntity = default, Entity upgradeOwner = default)
        {
            RequireMainThread();
            if (attempted || points.IsCreated || armed || barrier == null || !ReferenceEquals(barrier.World, World) ||
                barrier.PendingCount != 0 || objectPrefab == Entity.Null || !EntityManager.Exists(objectPrefab) ||
                point.m_OriginalEntity != Entity.Null || !math.all(math.isfinite(point.m_Position)) ||
                !math.all(math.isfinite(point.m_Rotation.value)) || !math.isfinite(point.m_Elevation) ||
                math.abs(math.lengthsq(point.m_Rotation.value) - 1f) > 0.0001f ||
                upgradeOwner != Entity.Null && (!NativeConstructionBuild.FixedUpgradeDefinitions || originalEntity != Entity.Null ||
                    !EntityManager.Exists(upgradeOwner)) ||
                originalEntity != Entity.Null && (!EntityManager.Exists(originalEntity) ||
                    !EntityManager.TryGetComponent<PrefabRef>(originalEntity, out var originalPrefab) ||
                    originalPrefab.m_Prefab != objectPrefab))
                throw new InvalidOperationException("OBJECT_PRODUCER_INPUT_REJECTED");
            if (DefinitionCall.SpawnableQuery is { } field &&
                (field.GetValue(this) is not EntityQuery query || query.CalculateEntityCount() != 1))
                throw new NativeDefinitionCapture.CaptureFailure("SOURCE_UNAVAILABLE");
            output = barrier;
            m_ToolOutputBarrier = barrier;
            prefab = objectPrefab; theme = cityTheme; leftHandTraffic = cityLeftHandTraffic;
            original = originalEntity;
            fixedUpgradeOwner = upgradeOwner;
            seed = randomSeed; ages = ageMask;
            parameterAllocationAttempted = true;
            points = new NativeList<ControlPoint>(1, Allocator.Persistent);
            parameterAllocationReturned = true;
            points.Add(point);
            armed = true;
            try
            {
                Enabled = true;
                Update();
                // The protected API has returned and the actual native job must
                // finish before output can be borrowed or parameter memory freed.
                Dependency.Complete();
                completed = true;
                if (!returned || barrier.PendingCount != 1)
                    throw new InvalidOperationException("OBJECT_PRODUCER_OUTPUT_NOT_CONFIRMED");
            }
            finally
            {
                armed = false;
                Enabled = false;
                // This is also a real SystemBase dependency join, not merely an
                // input-state switch. A failed protected call is still uncertain.
                Update();
            }
        }

        protected override JobHandle OnUpdate(JobHandle inputDeps)
        {
            if (!armed || attempted || output == null || !ReferenceEquals(m_ToolOutputBarrier, output))
                throw new InvalidOperationException("OBJECT_PRODUCER_NOT_ARMED");
            var arguments = new object[] { prefab, Entity.Null, Entity.Null, fixedUpgradeOwner, original,
                Entity.Null, theme, points, default(NativeReference<AttachmentData>), false, leftHandTraffic, false, false,
                1f, 0f, 1f, 0f, 0f, seed, fixedUpgradeOwner == Entity.Null ? Snap.Upright : Snap.None, ages, false, 0f, inputDeps };
            if (DefinitionCall.SpawnableQuery != null)
            {
                Array.Resize(ref arguments, 26);
                arguments[21] = true; // Preserve the previous normal-mode age selection.
                arguments[23] = false; // Ordinary placement has no decoration-mode override.
                arguments[24] = DefinitionCall.Overrides!;
                arguments[25] = inputDeps;
            }
            else if (DefinitionCall.Overrides is { } overrides)
                arguments[22] = overrides;
            attempted = true;
            JobHandle job = (JobHandle)DefinitionCall.Method!.Invoke(this, arguments)!;
            returned = true;
            return job;
        }

        private static (MethodInfo? Method, object? Overrides, FieldInfo? SpawnableQuery) BindDefinitionCall()
        {
            if (!NativeConstructionBuild.ObjectDefinitions) return default;
            var owner = typeof(ObjectToolBaseSystem);
            var signature = new[] { typeof(Entity), typeof(Entity), typeof(Entity), typeof(Entity), typeof(Entity), typeof(Entity),
                typeof(Entity), typeof(NativeList<ControlPoint>), typeof(NativeReference<AttachmentData>), typeof(bool),
                typeof(bool), typeof(bool), typeof(bool), typeof(float), typeof(float), typeof(float), typeof(float), typeof(float),
                typeof(RandomSeed), typeof(Snap), typeof(AgeMask), typeof(bool), typeof(float), typeof(JobHandle) };
            if (!NativeConstructionBuild.RequiresObjectSpawnableFilter && Find(signature) is { } legacy)
                return (legacy, null, null);

            var overrides = owner.Assembly.GetType("Game.Tools.PlacementOverrides", throwOnError: false);
            if (overrides == null || !overrides.IsValueType || overrides.IsEnum) return default;
            // Use the CLR zero value even if the SDK adds a parameterless constructor.
            var defaultOverrides = Array.CreateInstance(overrides, 1).GetValue(0);
            if (!NativeConstructionBuild.RequiresObjectSpawnableFilter)
            {
                signature[22] = overrides;
                return (Find(signature), defaultOverrides, null);
            }

            // Use the compiler-created query actually consumed by CreateDefinitions.
            var spawnableQuery = owner.GetField("__query_711276921_0", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (spawnableQuery?.FieldType != typeof(EntityQuery)) return default;
            Array.Resize(ref signature, 26);
            signature[23] = typeof(bool);
            signature[24] = overrides;
            signature[25] = typeof(JobHandle);
            return (Find(signature), defaultOverrides, spawnableQuery);

            MethodInfo? Find(Type[] parameters)
            {
                var method = owner.GetMethod("CreateDefinitions", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                    binder: null, types: parameters, modifiers: null);
                return method is { IsFamily: true, ReturnType: { } result } && result == typeof(JobHandle) ? method : null;
            }
        }

        internal EntityCommandBuffer BorrowCompletedForInspection()
        {
            RequireMainThread();
            if (!completed || !returned || output == null || output.PendingCount != 1)
                throw new InvalidOperationException("OBJECT_PRODUCER_OUTPUT_NOT_COMPLETED");
            EntityCommandBuffer buffer = output.BorrowSingle();
            if (!buffer.IsCreated) throw new InvalidOperationException("OBJECT_PRODUCER_OUTPUT_NOT_CREATED");
            // Inspection must never Playback or Dispose this alias. The native
            // queue keeps sole buffer ownership and is normally discarded.
            return buffer;
        }

        protected override void OnDestroy()
        {
            DestructionStarted = true;
            // No Game/Tool OnCreate registrations need base removal. Unexpected
            // failure after Schedule but before the protected method returned
            // cannot be declared joined or freed; the probe owner retains that
            // uncertainty and must not claim release or retry the operation.
            if (!ParametersCanBeReleased) throw new InvalidOperationException("OBJECT_PRODUCER_NATIVE_RESPONSIBILITY_UNRESOLVED");
            if (points.IsCreated) points.Dispose();
            DestructionReturned = true;
        }

        private static void RequireMainThread()
        {
            if (!MainThreadDispatcher.isMainThread) throw new InvalidOperationException("OBJECT_PRODUCER_MAIN_THREAD_REQUIRED");
        }
    }

    /// <summary>Own native queue; never registered with UpdateSystem or automatically played.</summary>
    [DisableAutoCreation]
    public sealed partial class ObjectDefinitionBarrier : ToolOutputBarrier
    {
        internal bool CreationStarted { get; private set; }
        internal bool CreationReturned { get; private set; }
        internal bool DestructionStarted { get; private set; }
        internal bool DestructionReturned { get; private set; }
        internal int PendingCount => PendingBuffers.Length;
        protected override void OnCreate()
        {
            CreationStarted = true;
            if (!MainThreadDispatcher.isMainThread) throw new InvalidOperationException("OBJECT_BARRIER_MAIN_THREAD_REQUIRED");
            base.OnCreate();
            CreationReturned = true;
        }
        protected override void OnDestroy()
        {
            DestructionStarted = true;
            if (CreationStarted)
            {
                if (!CreationReturned) throw new InvalidOperationException("OBJECT_BARRIER_CREATION_UNRESOLVED");
                // Native Flush(false) joins its producers and disposes the sole
                // queued ECB plus allocator. Never dispose an inspection alias.
                base.OnDestroy();
            }
            DestructionReturned = true;
        }
        protected override void OnUpdate()
        {
            // Inherited Update would Flush(true) into the real source World.
            // This queue only uses inherited OnDestroy/Flush(false).
            throw new InvalidOperationException("OBJECT_DEFINITION_CAPTURE_CANNOT_PLAYBACK");
        }
        internal EntityCommandBuffer BorrowSingle()
        {
            if (PendingBuffers.Length != 1) throw new InvalidOperationException("OBJECT_PRODUCER_SINGLE_BUFFER_REQUIRED");
            return PendingBuffers[0];
        }
    }
}
