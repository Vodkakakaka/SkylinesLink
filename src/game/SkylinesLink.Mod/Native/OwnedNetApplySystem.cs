using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Core;
using Game;
using Game.Common;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.Triggers;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

namespace SkylinesLink.Mod.Native
{
    [DisableAutoCreation]
    public abstract partial class OwnedNetApplySystem : ApplyNetSystem
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        private readonly List<(FieldInfo Field, object Value)> bindings = new(8);
        private ToolOutputBarrier? output;
        private TriggerSystem? triggers;
        private bool triggerReceiverEnabled;
        private SimulationSystem? simulation;
        private EntityQuery economy;

        internal bool NativeEntered { get; private set; }
        internal bool NativeReturned { get; private set; }
        internal bool NativeJoined { get; private set; }
        internal bool NativeWorkMayReadSource => NativeEntered && !NativeJoined;
        internal JobHandle CompletedDependency { get; private set; }
        private protected ComponentTypeSet CreatedTypes { get; private set; }
        private protected ComponentTypeSet UpdatedTypes { get; private set; }
        private protected uint Frame => simulation!.frameIndex;
        private protected bool HasEconomy => economy.CalculateEntityCount() == 1;
        private protected EconomyParameterData Economy => economy.GetSingleton<EconomyParameterData>();

        protected abstract override void OnCreate();
        protected abstract override void OnUpdate();

        // The owner supplies the exact query and checks its members and reference
        // targets. Stock ApplyNet can modify ECS buffers before playback.
        private protected void BindNetApply(EntityQuery owned, ToolOutputBarrier barrier, TriggerSystem sink, bool receiveTriggers = true)
        {
            Require(MainThreadDispatcher.isMainThread && output == null && World.IsCreated &&
                ReferenceEquals(barrier.World, World) && ReferenceEquals(sink.World, World) && sink.Enabled == receiveTriggers,
                "NET_APPLY_OWNER_UNAVAILABLE");
            Require(NativeConstructionBuild.NetApply, "NET_APPLY_MODULE_ABI");
            simulation = World.GetExistingSystemManaged<SimulationSystem>();
            Require(simulation != null, "NET_APPLY_SIMULATION_UNAVAILABLE");
            output = barrier;
            triggers = sink;
            triggerReceiverEnabled = receiveTriggers;
            economy = GetEntityQuery(ComponentType.ReadOnly<EconomyParameterData>());
            RequireForUpdate(owned);
            RequireForUpdate(economy);
            CreatedTypes = new ComponentTypeSet(ComponentType.ReadWrite<Applied>(), ComponentType.ReadWrite<Created>(),
                ComponentType.ReadWrite<Updated>());
            UpdatedTypes = new ComponentTypeSet(ComponentType.ReadWrite<Applied>(), ComponentType.ReadWrite<Updated>());
            Bind("m_ToolOutputBarrier", barrier);
            Bind("m_SimulationSystem", simulation!);
            Bind("m_TriggerSystem", sink);
            Bind("m_TempQuery", owned);
            Bind("m_EconomyParameterQuery", economy);
            Bind("m_ApplyCreatedTypes", CreatedTypes);
            Bind("m_ApplyUpdatedTypes", UpdatedTypes);
            Bind("m_ApplyDeletedTypes", new ComponentTypeSet(ComponentType.ReadWrite<Applied>(), ComponentType.ReadWrite<Deleted>()));
        }

        private protected void RequireNetBindings()
        {
            Require(World.IsCreated && ReferenceEquals(World.GetExistingSystemManaged<SimulationSystem>(), simulation) &&
                ReferenceEquals(output?.World, World) && ReferenceEquals(triggers?.World, World) && triggers!.Enabled == triggerReceiverEnabled,
                "NET_APPLY_BINDINGS_CHANGED");
            foreach (var binding in bindings)
                Require(Equals(binding.Field.GetValue(this), binding.Value), "NET_APPLY_BINDINGS_CHANGED");
        }

        private protected void EnterNetApply(Action<Action> applyIfCurrent)
        {
            Require(MainThreadDispatcher.isMainThread && !NativeEntered && HasEconomy, "NET_APPLY_NOT_READY");
            RequireNetBindings();
            bool open = true;
            try { applyIfCurrent(ApplyNative); }
            finally { open = false; }
            Require(NativeReturned, "NET_APPLY_WRITE_NOT_ADMITTED");

            void ApplyNative()
            {
                Require(open && MainThreadDispatcher.isMainThread && !NativeEntered, "NET_APPLY_WRITE_NOT_CURRENT");
                NativeEntered = true;
                base.OnUpdate();
                NativeReturned = true;
            }
        }

        private protected void JoinNetApply()
        {
            Require(NativeReturned && !NativeJoined, "NET_APPLY_NATIVE_NOT_RETURNED");
            var original = Dependency;
            Require(!original.Equals(default(JobHandle)), "NET_APPLY_DEPENDENCY_MISSING");
            var completion = original;
            completion.Complete();
            CompletedDependency = original;
            NativeJoined = true;
        }

        private void Bind<T>(string name, T value) where T : notnull
        {
            var field = typeof(ApplyNetSystem).GetField(name, Declared);
            Require(field != null && !field.IsStatic && !field.IsInitOnly && field.FieldType == typeof(T), "NET_APPLY_FIELD_ABI");
            field!.SetValue(this, value);
            bindings.Add((field, value));
        }

        private protected static DefinitionProducerPatchProbe ObserveNetApplyPatches(bool allowMissingHarmony = false)
        {
            var owner = typeof(ApplyNetSystem);
            var methods = new List<MethodBase>();
            AddDeclared(owner);
            foreach (string name in new[] { "PatchTempReferencesJob", "FixConnectedEdgesJob", "HandleTempEntitiesJob", "TypeHandle" })
            {
                var type = owner.GetNestedType(name, BindingFlags.NonPublic);
                Require(type is { IsValueType: true }, "NET_APPLY_METHOD_ABI");
                AddDeclared(type!);
            }
            bool found = Add(owner, "OnUpdate", typeof(void), alreadyIncluded: true)
                && Add(typeof(SafeCommandBufferSystem), "CreateCommandBuffer", typeof(EntityCommandBuffer))
                && Add(typeof(TriggerSystem), "CreateActionBuffer", typeof(NativeQueue<TriggerAction>))
                && Add(typeof(TriggerSystem), "AddActionBufferWriter", typeof(void), false, typeof(JobHandle))
                && Add(typeof(SimulationSystem), "get_frameIndex", typeof(uint));
            return DefinitionProducerPatchProbe.ObserveMethods(methods.ToArray(), found, "NET_APPLY", allowMissingHarmony);

            void AddDeclared(Type type)
            {
                methods.AddRange(type.GetMethods(Declared));
                methods.AddRange(type.GetConstructors(Declared));
            }

            bool Add(Type type, string name, Type result, bool alreadyIncluded = false, params Type[] parameters)
            {
                var method = type.GetMethod(name, Declared, null, parameters, null);
                if (method == null || method.ReturnType != result) return false;
                if (!alreadyIncluded) methods.Add(method);
                return true;
            }
        }

        private static void Require(bool condition, string code)
        {
            if (!condition) throw new OperationException(code);
        }

        internal sealed class OperationException : InvalidOperationException
        {
            internal OperationException(string code) : base(code) { }
        }
    }
}
