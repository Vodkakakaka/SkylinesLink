#if SKYLINESLINK_INTEGRATION_PROBE
using System;
using System.Reflection;
using Colossal.Core;
using Game.Common;
using Game.SceneFlow;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

namespace SkylinesLink.Mod.Native
{
    // One native CleanUp consumer over the caller's synthetic, reference-free
    // fixture. Lists move to the native system; callbacks are only observed.
    internal sealed class OwnedFixtureCleanup
    {
        private const int CallbackLimit = 4096;
        private enum TransferPhase { Ready, Preparing, PreparationFailed, HandingOff, CallingNative, Returned, Unresolved }

        private World? world;
        private System? native;
        private GameManager? manager;
        private FieldInfo? deletedField, updatedField;
        private FieldInfo[]? callbackFields;
        private Delegate[][]? baseline;
        private readonly NativeLifetime lifetime = new NativeLifetime();
        private readonly ListSlot deleted = new ListSlot();
        private readonly ListSlot updated = new ListSlot();
        private readonly int[] beforeCounts = new int[4];
        private readonly int[] afterCounts = new int[4];
        private TransferPhase phase;
        private bool creationAttempted, bindingVerified, auditAttempted;
        private bool ownCallbacksReleased = true, otherCallbacksUnchanged, auditPassed;
        private bool nativeListsDisposed, selectedDestroyed;
        private string? failureCode, exceptionType;

        internal OwnedFixtureCleanup(World ownedWorld)
        {
            RequireMainThread();
            world = ownedWorld ?? throw new ArgumentNullException(nameof(ownedWorld));
            RequirePrivateWorld();
            try
            {
                Check(NativeConstructionBuild.Game(typeof(CleanUpSystem).Assembly.ManifestModule)
                    && NativeConstructionBuild.Entities(typeof(World).Assembly.ManifestModule), "CLEANUP_NATIVE_BUILD_UNQUALIFIED");
                deletedField = ListField("m_DeletedEntities");
                updatedField = ListField("m_UpdatedEntities");
                VerifySetter("AddDeleted"); VerifySetter("AddUpdated");
                manager = GameManager.instance;
                Check(manager != null, "CLEANUP_MANAGER_UNAVAILABLE");
                callbackFields = new[] {
                    EventField(typeof(GameManager), "onGamePreload", typeof(GameManager.EventGamePreload), false),
                    EventField(typeof(GameManager), "onGameLoadingComplete", typeof(GameManager.EventGamePreload), false),
                    EventField(typeof(GameManager), "onWorldReady", typeof(GameManager.EventCallback), false),
                    EventField(typeof(UnityEngine.Application), "focusChanged", typeof(Action<bool>), true)
                };
                baseline = CaptureCallbacks();
                for (int index = 0; index < beforeCounts.Length; index++) beforeCounts[index] = baseline[index].Length;
                Check(world!.GetExistingSystemManaged<System>() == null, "CLEANUP_SYSTEM_ALREADY_PRESENT");

                // Creation may register callbacks before returning its handle.
                creationAttempted = true; ownCallbacksReleased = false;
                native = world.CreateSystemManaged<System>();
                native.AttachLifetime(lifetime);
                Check(native.StandardCreated && ReferenceEquals(native.World, world)
                    && !ReadNativeList(deletedField).IsCreated && !ReadNativeList(updatedField).IsCreated,
                    "CLEANUP_INITIAL_NATIVE_STATE");
                VerifyAttachedCallbacks();
                bindingVerified = true;
            }
            catch (Exception error)
            {
                RecordFailure("CLEANUP_BINDING_FAILED", error);
                if (creationAttempted && native == null) phase = TransferPhase.Unresolved;
                if (!creationAttempted) { ClearBaseline(); manager = null; }
            }
        }

        internal bool BindingVerified => bindingVerified;
        internal bool CanDisposeWorld => phase == TransferPhase.Ready || phase == TransferPhase.PreparationFailed
            || phase == TransferPhase.Returned;
        internal bool OwnedListsReleased => deleted.Released && updated.Released;
        internal bool NativeLifetimeClosed => !creationAttempted || lifetime.Closed;
        internal bool OwnCallbacksReleased => ownCallbacksReleased;
        internal bool AuditPassed => auditPassed;

        internal void Consume(Entity selected)
        {
            RequireMainThread();
            Check(!auditAttempted && phase == TransferPhase.Ready && bindingVerified, "CLEANUP_NOT_READY");
            RequirePrivateWorld();
            World activeWorld = world!;
            var consumer = native ?? throw new InvalidOperationException("CLEANUP_SYSTEM_OWNER_CHANGED");
            Check(ReferenceEquals(consumer.World, activeWorld)
                && ReferenceEquals(activeWorld.GetExistingSystemManaged<System>(), consumer), "CLEANUP_SYSTEM_OWNER_CHANGED");
            Check(selected != Entity.Null && activeWorld.EntityManager.Exists(selected)
                && activeWorld.EntityManager.HasComponent<Deleted>(selected), "CLEANUP_SELECTED_FIXTURE_REQUIRED");

            phase = TransferPhase.Preparing;
            try
            {
                deleted.Prepare(1);
                updated.Prepare(0);
                deleted.Add(selected);

                // A slot becomes opaque before entering its setter. A missing
                // receipt cannot return ownership to that stored value.
                phase = TransferPhase.HandingOff;
                consumer.AddDeleted(deleted.BeginTransfer(), default(JobHandle));
                deleted.AcknowledgeTransfer();
                consumer.AddUpdated(updated.BeginTransfer(), default(JobHandle));
                updated.AcknowledgeTransfer();
                phase = TransferPhase.CallingNative;
                consumer.Update();
                // In the qualified native body, a normal return follows both
                // disposals. Keep this physical result even if auditing fails.
                phase = TransferPhase.Returned;
                deleted.NativeReturned(); updated.NativeReturned();
                // These are fresh copies of the native owner's fields, never
                // the moved local aliases. Native Dispose clears those fields.
                nativeListsDisposed = !ReadNativeList(deletedField!).IsCreated && !ReadNativeList(updatedField!).IsCreated;
                selectedDestroyed = !activeWorld.EntityManager.Exists(selected);
                Check(nativeListsDisposed && selectedDestroyed, "CLEANUP_CONSUMPTION_UNPROVEN");
            }
            catch (Exception error)
            {
                if (phase == TransferPhase.Preparing) phase = TransferPhase.PreparationFailed;
                else if (phase != TransferPhase.Returned) phase = TransferPhase.Unresolved;
                RecordFailure("CLEANUP_CONSUMPTION_FAILED", error);
                throw;
            }
            finally
            {
                // Only slots still owned locally may be disposed. Failed
                // releases retain their concrete handle for diagnosis.
                ReleaseLocal(deleted); ReleaseLocal(updated);
            }
        }

        internal void AuditAfterWorldDispose()
        {
            RequireMainThread();
            if (auditAttempted && ownCallbacksReleased) return;
            auditAttempted = true;
            Delegate[][]? after = null;
            try
            {
                Check(world != null && !world.IsCreated && NativeLifetimeClosed, "CLEANUP_NATIVE_LIFETIME_NOT_CLOSED");
                if (!creationAttempted) { ownCallbacksReleased = true; return; }
                Check(native != null && callbackFields != null, "CLEANUP_CALLBACK_SOURCE_UNAVAILABLE");
                // Audit the exact registered source even if a new manager has
                // since become current. This never writes either source.
                after = CaptureCallbacks(requireCurrent: false);
                ownCallbacksReleased = true; otherCallbacksUnchanged = baseline != null;
                for (int index = 0; index < after.Length; index++)
                {
                    afterCounts[index] = after[index].Length;
                    ownCallbacksReleased &= CountOwn(after[index]) == 0;
                    if (baseline != null) otherCallbacksUnchanged &= SameOtherCallbacks(baseline[index], after[index]);
                }
                auditPassed = bindingVerified && ownCallbacksReleased && otherCallbacksUnchanged
                    && ReferenceEquals(manager, GameManager.instance);
                if (!auditPassed) RecordFailure("CLEANUP_CALLBACK_AUDIT_FAILED", null);
            }
            catch (Exception error)
            {
                // Audit uncertainty does not undo a returned native OnDestroy,
                // nor authorize repeating Native.Update or World.Dispose.
                ownCallbacksReleased = !creationAttempted;
                RecordFailure("CLEANUP_CALLBACK_AUDIT_UNAVAILABLE", error);
            }
            finally
            {
                ClearCallbacks(after); ClearBaseline();
                if (NativeLifetimeClosed && ownCallbacksReleased)
                { native = null; world = null; manager = null; callbackFields = null; }
            }
        }

        internal JObject CaptureSnapshot()
        {
            RequireMainThread();
            return new JObject { ["transfer"] = phase.ToString().ToLowerInvariant(), ["bindingVerified"] = bindingVerified,
                ["nativeListsDisposed"] = nativeListsDisposed, ["selectedDestroyed"] = selectedDestroyed,
                ["ownedListsReleased"] = OwnedListsReleased,
                ["deletedList"] = deleted.Status, ["updatedList"] = updated.Status,
                ["canDisposeWorld"] = CanDisposeWorld, ["nativeLifetimeClosed"] = NativeLifetimeClosed,
                ["ownCallbacksReleased"] = ownCallbacksReleased, ["otherCallbacksUnchanged"] = otherCallbacksUnchanged,
                ["auditAttempted"] = auditAttempted, ["auditPassed"] = auditPassed,
                ["callbacksBefore"] = Counts(beforeCounts), ["callbacksAfter"] = Counts(afterCounts),
                ["failureCode"] = Value(failureCode), ["exceptionType"] = Value(exceptionType),
                ["scope"] = "owned synthetic CleanUp only; callback lists allocate before the 4096 limit; no road Cancel or shared-world proof" };
        }

        private void RequirePrivateWorld()
        {
            Check(world != null && world.IsCreated && world.Flags == WorldFlags.None
                && !ReferenceEquals(world, World.DefaultGameObjectInjectionWorld), "CLEANUP_PRIVATE_WORLD_REQUIRED");
        }
        private NativeList<Entity> ReadNativeList(FieldInfo field)
        {
            Check(native != null, "CLEANUP_NATIVE_LIST_UNAVAILABLE");
            object? value = field.GetValue(native);
            Check(value is NativeList<Entity>, "CLEANUP_NATIVE_LIST_UNAVAILABLE");
            return (NativeList<Entity>)value!;
        }
        private static FieldInfo ListField(string name)
        {
            var field = typeof(CleanUpSystem).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            Check(field != null && field.IsPrivate && !field.IsStatic && field.FieldType == typeof(NativeList<Entity>), "CLEANUP_LIST_ABI_UNQUALIFIED");
            return field!;
        }
        private static void VerifySetter(string name)
        {
            var method = typeof(CleanUpSystem).GetMethod(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null, new[] { typeof(NativeList<Entity>), typeof(JobHandle) }, null);
            Check(method != null && !method.IsStatic && method.ReturnType == typeof(void), "CLEANUP_SETTER_ABI_UNQUALIFIED");
        }
        private static FieldInfo EventField(Type type, string name, Type handler, bool isStatic)
        {
            var flags = BindingFlags.NonPublic | BindingFlags.DeclaredOnly | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
            var field = type.GetField(name, flags);
            Check(field != null && field.IsPrivate && field.IsStatic == isStatic && field.FieldType == handler, "CLEANUP_CALLBACK_ABI_UNQUALIFIED");
            return field!;
        }
        private Delegate[][] CaptureCallbacks(bool requireCurrent = true)
        {
            Check(!ReferenceEquals(manager, null) && callbackFields != null
                && (!requireCurrent || ReferenceEquals(manager, GameManager.instance)), "CLEANUP_CALLBACK_SOURCE_CHANGED");
            var result = new Delegate[4][];
            try
            {
                for (int index = 0; index < result.Length; index++)
                {
                    var field = callbackFields![index];
                    var handlers = field.GetValue(field.IsStatic ? null : manager) as Delegate;
                    // GetInvocationList allocates before its length is known.
                    result[index] = handlers?.GetInvocationList() ?? Array.Empty<Delegate>();
                    Check(result[index].Length <= CallbackLimit, "CLEANUP_CALLBACK_OBSERVATION_BUDGET");
                }
                return result;
            }
            catch { ClearCallbacks(result); throw; }
        }
        private void VerifyAttachedCallbacks()
        {
            Delegate[][]? attached = null;
            try
            {
                attached = CaptureCallbacks();
                for (int index = 0; index < attached.Length; index++)
                    Check(CountOwn(attached[index]) == 1 && SameOtherCallbacks(baseline![index], attached[index]), "CLEANUP_CALLBACK_ATTACHMENT_UNPROVEN");
            }
            finally { ClearCallbacks(attached); }
        }
        private int CountOwn(Delegate[] handlers)
        {
            int count = 0;
            foreach (var handler in handlers) if (ReferenceEquals(handler.Target, native)) count++;
            return count;
        }
        private bool SameOtherCallbacks(Delegate[] before, Delegate[] after)
        {
            int prior = 0;
            foreach (var handler in after)
            {
                if (ReferenceEquals(handler.Target, native)) continue;
                if (prior >= before.Length || !before[prior].Equals(handler)) return false;
                prior++;
            }
            return prior == before.Length;
        }
        private void ReleaseLocal(ListSlot list)
        {
            try { list.ReleaseLocal(); }
            catch (Exception error) { RecordFailure("CLEANUP_LOCAL_RELEASE_UNPROVEN", error); }
        }
        private void ClearBaseline() { ClearCallbacks(baseline); baseline = null; }
        private static void ClearCallbacks(Delegate[][]? lists)
        {
            if (lists == null) return;
            foreach (var list in lists) if (list != null && list.Length > 0) Array.Clear(list, 0, list.Length);
            Array.Clear(lists, 0, lists.Length);
        }
        private void RecordFailure(string code, Exception? error)
        {
            if (failureCode != null) return;
            failureCode = code;
            if (error == null) return;
            string name = error.GetType().Name;
            if (name.Length > 64) { exceptionType = "Exception"; return; }
            foreach (char character in name)
                if (!((character >= 'A' && character <= 'Z') || (character >= 'a' && character <= 'z')
                    || (character >= '0' && character <= '9') || character == '_')) { exceptionType = "Exception"; return; }
            exceptionType = name;
        }
        private static JObject Counts(int[] values) => new JObject { ["preload"] = values[0], ["loaded"] = values[1], ["worldReady"] = values[2], ["focus"] = values[3] };
        private static JToken Value(string? value) => value == null ? JValue.CreateNull() : new JValue(value);
        private static void RequireMainThread() { if (!MainThreadDispatcher.isMainThread) throw new InvalidOperationException("Main thread required."); }
        private static void Check(bool value, string code) { if (!value) throw new InvalidOperationException(code); }

        // Two concrete list owners use the same move contract. Transferring and
        // failed-release values are retained opaquely; they are never retried.
        private sealed class ListSlot
        {
            private enum Owner { Empty, Allocating, AllocationUnconfirmed, Local, Transferring, Native, Released, ReleaseUnconfirmed }
            private NativeList<Entity> value;
            private Owner owner;
            internal bool Released => owner == Owner.Empty || owner == Owner.Released;
            internal string Status => owner.ToString().ToLowerInvariant();
            internal void Prepare(int capacity)
            {
                Check(owner == Owner.Empty, "CLEANUP_LIST_ALREADY_PREPARED");
                owner = Owner.Allocating;
                try { value = new NativeList<Entity>(capacity, Allocator.TempJob); owner = Owner.Local; }
                catch { owner = Owner.AllocationUnconfirmed; throw; }
            }
            internal void Add(Entity entity) { Check(owner == Owner.Local, "CLEANUP_LIST_NOT_LOCAL"); value.Add(entity); }
            internal NativeList<Entity> BeginTransfer()
            { Check(owner == Owner.Local, "CLEANUP_LIST_NOT_LOCAL"); owner = Owner.Transferring; return value; }
            internal void AcknowledgeTransfer()
            { value = default; owner = Owner.Native; }
            internal void NativeReturned()
            { value = default; owner = Owner.Released; }
            internal void ReleaseLocal()
            {
                if (owner != Owner.Local) return;
                try { value.Dispose(); owner = Owner.Released; }
                catch { owner = Owner.ReleaseUnconfirmed; throw; }
            }
        }

        internal sealed class NativeLifetime { internal bool Closed; }
        [DisableAutoCreation]
        public sealed partial class System : CleanUpSystem
        {
            private NativeLifetime? lifetime;
            internal bool StandardCreated { get; private set; }
            internal void AttachLifetime(NativeLifetime value) { lifetime = value; }
            protected override void OnCreate() { base.OnCreate(); StandardCreated = true; }
            protected override void OnDestroy() { base.OnDestroy(); if (lifetime != null) lifetime.Closed = true; }
        }
    }
}
#endif
