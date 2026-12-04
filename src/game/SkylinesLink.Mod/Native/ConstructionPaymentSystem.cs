using System;
using Colossal.Core;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    [DisableAutoCreation]
    public sealed partial class ConstructionPaymentSystem : OwnedToolPaymentSystem
    {
        private EntityQuery members;
        private (ComponentType Ownership, ComponentType? Kind)? filter;
        private ConstructionApplyOutput? output;
        private Action? apply;
        private bool confirmed;

        internal bool ChargeConfirmed { get; private set; }
        internal int? SettledNetAmount => ChargeConfirmed ? TreasuryBefore - TreasuryAfter : null;

        internal void Configure(ComponentType ownership, ComponentType? memberKind)
        {
            if (filter.HasValue) throw new InvalidOperationException("TOOL_PAYMENT_ALREADY_CONFIGURED");
            filter = (ownership, memberKind);
        }

        protected override void OnCreate()
        {
            Enabled = false;
            if (filter is not { } types) throw new InvalidOperationException("TOOL_PAYMENT_MEMBERS_UNAVAILABLE");
            output = World.GetExistingSystemManaged<ConstructionApplyOutput>() ??
                throw new InvalidOperationException("TOOL_PAYMENT_OUTPUT_UNAVAILABLE");
            members = GetEntityQuery(new EntityQueryDesc {
                All = types.Kind is { } kind
                    ? new[] { ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<Temp>(), types.Ownership, kind }
                    : new[] { ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<Temp>(), types.Ownership },
                Options = EntityQueryOptions.IncludeDisabledEntities,
            });
            BindToolPayment(members, output);
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }

        internal string? Pay(int expected, Func<EntityQuery, string?> verify,
            Action<Action> applyIfCurrent, Action publish, bool allowRefund = false)
        {
            if (output is not { } barrier || !MainThreadDispatcher.isMainThread || EffectEntered || apply != null ||
                !ReferenceEquals(World.GetExistingSystemManaged<ConstructionApplyOutput>(), barrier) || barrier.PendingCount != 1)
                return "TOOL_PAYMENT_OUTPUT_UNAVAILABLE";
            var prepared = barrier.Borrow(0);
            if (!prepared.IsCreated || prepared.IsEmpty) return "TOOL_PAYMENT_OUTPUT_UNAVAILABLE";
            if (!ToolPaymentPatchProbe.Observe(allowMissingHarmony: true).Qualified) return "TOOL_PAYMENT_NATIVE_UNQUALIFIED";
            string? rejection = null;
            apply = () => {
                if (barrier.PendingCount != 1)
                {
                    rejection = "TOOL_PAYMENT_OUTPUT_UNAVAILABLE";
                    return;
                }
                rejection = verify(members);
                if (rejection != null) return;
                if (!MatchesAmount(expected))
                {
                    rejection = "TOOL_PAYMENT_AMOUNT_CHANGED";
                    return;
                }
                EnterToolPayment(expected, write => applyIfCurrent(() => {
                    write();
                    ChargeConfirmed = JoinToolPayment();
                    if (!ChargeConfirmed || barrier.PendingCount != 2) return;
                    var payment = barrier.Borrow(1);
                    if (!payment.IsCreated || !payment.IsEmpty) return;
                    publish();
                    confirmed = true;
                }), allowRefund);
            };
            try { Enabled = true; Update(); }
            catch (Rejection error) { return error.Message; }
            finally { Enabled = false; apply = null; }
            return confirmed ? null : rejection ?? "TOOL_PAYMENT_UNCONFIRMED";
        }

        private bool MatchesAmount(int expected)
        {
            using var costs = members.ToComponentDataArray<Temp>(Allocator.Temp);
            var total = new SignedCost();
            foreach (var cost in costs) if (!total.TryAdd(cost)) return false;
            return costs.Length != 0 && total.Net == expected;
        }

        // The stock payment job sums into one int in chunk order. Keep both sides
        // representable so a reordering cannot overflow even when the net fits.
        internal struct SignedCost
        {
            private int debits, credits;
            internal int Debits => debits;
            internal int Net => debits - credits;

            internal bool TryAdd(Temp member)
            {
                if ((member.m_Flags & TempFlags.Cancel) != 0) return false;
                int amount = member.m_Cost;
                if (amount >= 0)
                {
                    if (amount > int.MaxValue - debits) return false;
                    debits += amount;
                }
                else
                {
                    if (amount < credits - int.MaxValue) return false;
                    credits -= amount;
                }
                return true;
            }
        }

        protected override void OnUpdate() =>
            (apply ?? throw new InvalidOperationException("Unexpected construction payment update."))();
    }

    [DisableAutoCreation]
    public sealed partial class ConstructionApplyOutput : ToolOutputBarrier
    {
        internal int PendingCount => PendingBuffers.Length;
        internal EntityCommandBuffer Borrow(int index) => PendingBuffers[index];
        protected override void OnCreate() { base.OnCreate(); Enabled = false; }
        protected override void OnUpdate() => throw new InvalidOperationException("Construction output is played by its operation.");
    }
}
