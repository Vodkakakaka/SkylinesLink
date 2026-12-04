using System;
using System.Reflection;
using Colossal.Core;
using Game.City;
using Game.Simulation;
using Game.Tools;
using Unity.Entities;
using Unity.Jobs;

namespace SkylinesLink.Mod.Native
{
    [DisableAutoCreation]
    public abstract partial class OwnedToolPaymentSystem : ToolApplySystem
    {
        private static readonly BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        private FieldInfo? queryField, barrierField, cityField;
        private ToolOutputBarrier? output;
        private CitySystem? city;
        private EntityQuery members;
        private int expectedBalance;

        internal bool EffectEntered { get; private set; }
        internal bool NativeWorkMayReadSource => EffectEntered && !NativeJoined;
        private protected bool NativeReturned { get; private set; }
        private protected bool NativeJoined { get; private set; }
        private protected Entity PaymentCity { get; private set; }
        private protected int? TreasuryBefore { get; private set; }
        private protected int? TreasuryAfter { get; private set; }
        private protected Entity CurrentCity => city!.City;

        protected abstract override void OnCreate();
        protected abstract override void OnUpdate();

        private protected void BindToolPayment(EntityQuery owned, ToolOutputBarrier barrier)
        {
            Require(MainThreadDispatcher.isMainThread && output == null && World.IsCreated &&
                ReferenceEquals(barrier.World, World) && NativeConstructionBuild.ToolPayment, "TOOL_PAYMENT_BINDINGS_UNAVAILABLE");
            city = World.GetExistingSystemManaged<CitySystem>();
            Require(city != null, "TOOL_PAYMENT_CITY_UNAVAILABLE");
            queryField = Field("m_ApplyQuery", typeof(EntityQuery));
            barrierField = Field("m_ToolOutputBarrier", typeof(ToolOutputBarrier));
            cityField = Field("m_CitySystem", typeof(CitySystem));
            members = owned;
            output = barrier;
            queryField.SetValue(this, owned);
            barrierField.SetValue(this, barrier);
            cityField.SetValue(this, city);
            RequireForUpdate(owned);
            RequirePaymentBindings();
        }

        private protected void RequirePaymentBindings()
        {
            Require(World.IsCreated && ReferenceEquals(World.GetExistingSystemManaged<CitySystem>(), city) &&
                output != null && ReferenceEquals(output.World, World) &&
                Equals(queryField?.GetValue(this), members) && ReferenceEquals(barrierField?.GetValue(this), output) &&
                ReferenceEquals(cityField?.GetValue(this), city), "TOOL_PAYMENT_BINDINGS_CHANGED");
        }

        private protected int ReadFunds(Entity expectedCity)
        {
            Require(city != null && ReferenceEquals(city.World, World) &&
                ReferenceEquals(World.GetExistingSystemManaged<CitySystem>(), city) &&
                expectedCity != Entity.Null && city.City == expectedCity && EntityManager.Exists(expectedCity) &&
                EntityManager.HasComponent<PlayerMoney>(expectedCity), "TOOL_PAYMENT_CITY_CHANGED");
            var funds = EntityManager.GetComponentData<PlayerMoney>(expectedCity);
            Require(!funds.m_Unlimited, "TOOL_PAYMENT_UNLIMITED_MONEY");
            return funds.money;
        }

        // The authorization callback acts synchronously at the first native
        // effect. ToolApply subtracts in its job, before command playback.
        private protected void EnterToolPayment(int amount, Action<Action> applyIfCurrent, bool allowRefund = false)
        {
            Require(MainThreadDispatcher.isMainThread && (allowRefund || amount >= 0) && !EffectEntered, "TOOL_PAYMENT_NOT_READY");
            RequirePaymentBindings();
            PaymentCity = CurrentCity;
            TreasuryBefore = ReadFunds(PaymentCity);
            Require(Math.Max(0, TreasuryBefore.Value) >= amount, "TOOL_PAYMENT_INSUFFICIENT_FUNDS");
            var predicted = PredictBalance(TreasuryBefore.Value, amount);
            Require(predicted.HasValue, "TOOL_PAYMENT_BALANCE_OUT_OF_RANGE");
            expectedBalance = predicted.GetValueOrDefault();
            bool open = true;
            try
            {
                applyIfCurrent(() => {
                    Require(open && MainThreadDispatcher.isMainThread && !EffectEntered, "TOOL_PAYMENT_WRITE_NOT_CURRENT");
                    EffectEntered = true;
                    base.OnUpdate();
                    NativeReturned = true;
                });
            }
            finally { open = false; }
            Require(NativeReturned, "TOOL_PAYMENT_NOT_ADMITTED");
        }

        private protected bool JoinToolPayment()
        {
            Require(NativeReturned && !NativeJoined, "TOOL_PAYMENT_NATIVE_NOT_RETURNED");
            JobHandle writer = Dependency;
            Require(!writer.Equals(default(JobHandle)), "TOOL_PAYMENT_WRITER_MISSING");
            writer.Complete();
            NativeJoined = true;
            TreasuryAfter = ReadFunds(PaymentCity);
            return TreasuryAfter == expectedBalance;
        }

        // PlayerMoney.Subtract negates the charge and clamps after int addition.
        internal static int? PredictBalance(int before, int amount)
        {
            long raw = (long)before - amount;
            return amount == int.MinValue || raw is < int.MinValue or > int.MaxValue ? null :
                Math.Max(-PlayerMoney.kMaxMoney, Math.Min(PlayerMoney.kMaxMoney, (int)raw));
        }

        private static FieldInfo Field(string name, Type type)
        {
            var field = typeof(ToolApplySystem).GetField(name, Fields);
            Require(field != null && field.FieldType == type && !field.IsInitOnly, "TOOL_PAYMENT_FIELD_ABI_UNQUALIFIED");
            return field!;
        }

        private static void Require(bool condition, string code)
        {
            if (!condition) throw new Rejection(code);
        }

        internal sealed class Rejection : InvalidOperationException
        {
            internal Rejection(string code) : base(code) { }
        }
    }
}
