using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using static SkylinesLink.Mod.Native.ModApi;
using Part = SkylinesLink.Contracts.BulldozerResultPreviewEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeBulldozer
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        private sealed class Impact
        {
            internal readonly List<Part> Rows = new();
            internal readonly List<Entity> Remove = new();
            internal readonly HashSet<Entity> Suppress = new();
            internal Entity Owner;
            internal string? Reason;
            internal string Digest = "";
            internal int Charge, Refund;
            internal void Block(string reason) => Reason ??= reason;
        }

        private void Add(Impact plan, Entity id, string role, int cost = 0)
        {
            var asset = Asset(id);
            plan.Rows.Add(new Part { Ref = Ref(id), Role = role, Category = Category(id),
                Prefab = asset == Entity.Null ? null : Ref(asset), Cost = cost });
            if (role == "remove") plan.Remove.Add(id);
        }

        private BulldozerResultPreview Preview(ModScope scope, BulldozerQueryTopicPreview query, string ticket)
        {
            var plan = Inspect(Resolve(query.Ref), ticket);
            var revision = Revision(new[] { plan.Digest });
            var window = new Window(query.Page, revision, plan.Rows.Count);
            return new BulldozerResultPreview {
                Kind = "preview", Scope = scope, Ref = query.Ref, Owner = plan.Owner == Entity.Null ? null : Ref(plan.Owner),
                Selection = Mode == "main" ? "main" : Selection, Cost = plan.Charge, Refund = plan.Refund,
                Reason = plan.Reason, Ready = plan.Reason == null, Suppressed = plan.Suppress.Count, Digest = plan.Digest,
                Total = plan.Rows.Count, Revision = revision, Offset = window.Offset, Next = window.Next,
                Entries = plan.Rows.GetRange(window.Offset, window.End - window.Offset),
            };
        }

        private Impact Inspect(Entity target, string ticket)
        {
            Normal();
            if (!Live(target)) throw new ModUnavailable("BULLDOZER_TARGET_CHANGED");
            var plan = new Impact();
            using var ms = new MemoryStream();
            using var writer = new BinaryWriter(ms);
            writer.Write(ticket);
            writer.Write(Id(target));
            writer.Write(Mode!);
            writer.Write(Target);
            writer.Write(Selection);
            writer.Write(Convert.ToInt32(Flags));
            writer.Write(Upgrade);
            if (Mode == "main") MainImpact(plan, target, writer);
            else PartsImpact(plan, target, writer);
            writer.Write(Id(plan.Owner));
            writer.Write(plan.Reason ?? "");
            foreach (var row in plan.Rows)
            {
                writer.Write(Id(Resolve(row.Ref)));
                writer.Write(row.Prefab == null ? "" : Id(Resolve(row.Prefab)));
                writer.Write(row.Category);
                writer.Write(row.Role);
                writer.Write(row.Cost);
            }
            plan.Digest = Digest(ms);
            return plan;
        }

        private MethodInfo Method(string name) => typeof(BulldozeToolSystem).GetMethod(name, Private |
            BindingFlags.DeclaredOnly) ?? throw new ModUnavailable("BULLDOZER_HANDLER_UNAVAILABLE");

        private void CheckMain(Entity id)
        {
            if (!Live(id) || Target != "Vanilla" || Entities.HasComponent<Owner>(id) ||
                Entities.HasComponent<Game.Objects.OutsideConnection>(id) || !OnOwnedLand(id))
                throw new ModUnavailable("BULLDOZER_TARGET_PROTECTED");
            var category = Category(id);
            if (category is not ("Trees" or "Plants" or "Buildings" or "Networks" or "Decals" or "Props") ||
                !Filter(category)) throw new ModUnavailable("BULLDOZER_FILTER_REFUSED");
            if (category == "Networks")
            {
                var road = Entities.GetComponentData<Edge>(id);
                ModEditor.RequireRoadNode(world, road.m_Start);
                ModEditor.RequireRoadNode(world, road.m_End);
            }
        }

        private void Select(ModEditor editor, ModCall call, BulldozerApplyQueryTargetSelect t)
        {
            var id = Resolve(t.Ref);
            if (Mode != "main") throw new ModUnavailable("BULLDOZER_MAIN_REQUIRED");
            CheckMain(id);
            var phase = Phase ?? throw new ModUnavailable("MOD_TOOL_PHASE_UNAVAILABLE");
            var points = (NativeList<ControlPoint>)typeof(BulldozeToolSystem).GetField("m_ControlPoints", Private)!.GetValue(main)!;
            var state = typeof(BulldozeToolSystem).GetField("m_State", Private)!;
            bool Empty() => points.Length == 0 && state.GetValue(main)!.ToString() == "Default";
            if (!Empty()) throw new ModUnavailable("BULLDOZER_IN_USE");
            var cp = new ControlPoint { m_OriginalEntity = id };
            if (Entities.TryGetComponent<Game.Objects.Transform>(id, out var transform)) cp.m_Position = transform.m_Position;
            else if (Entities.TryGetComponent<Curve>(id, out var curve))
            {
                cp.m_CurvePosition = 0.5f;
                cp.m_Position = Colossal.Mathematics.MathUtils.Position(curve.m_Bezier, 0.5f);
            }
            cp.m_HitPosition = cp.m_Position;
            var snap = Method("SnapControlPoints");
            var update = Method("UpdateDefinitions");
            var scope = call.Scope;
            call.Submit(() =>
            {
                points.Add(cp);
                var input = (JobHandle)snap.Invoke(main, new object[] { default(JobHandle) })!;
                input.Complete();
                if (points.Length != 1 || points[0].m_OriginalEntity != id)
                {
                    points.Clear();
                    throw new ModUnavailable("BULLDOZER_TARGET_CHANGED");
                }
                ModToolPhase.SetMode(main, ApplyMode.Clear);
                ((JobHandle)update.Invoke(main, new object[] { input })!).Complete();
                phase.Hold(main, cp, () => editor.Ticket(scope, main) == t.Ticket && !tools.ignoreErrors && Empty());
            });
            call.Follow(6, () =>
            {
                if (Selected != id) throw new ModUnavailable("BULLDOZER_TARGET_CHANGED");
                var plan = Inspect(id, t.Ticket);
                if (plan.Remove.Contains(id)) call.Finish("BULLDOZER_TARGET_PREVIEW", "prepared", Id(id), plan.Remove.Count);
            });
        }

        private void MainImpact(Impact plan, Entity target, BinaryWriter writer)
        {
            CheckMain(target);
            if (Selected != target) throw new ModUnavailable("BULLDOZER_SELECT_TARGET_FIRST");
            using var query = ModToolPhase.Temporary(Entities);
            if (query.CalculateEntityCount() > 4096) throw new ModUnavailable("BULLDOZER_PREVIEW_TOO_LARGE");
            using var temp = query.ToEntityArray(Allocator.Temp);
            var charges = new ConstructionPaymentSystem.SignedCost();
            foreach (var key in temp.ToArray().OrderBy(e => e.Index))
            {
                var part = Entities.GetComponentData<Temp>(key);
                if (part.m_Flags == 0 && part.m_Cost == 0) continue;
                var before = part.m_Original;
                if (!charges.TryAdd(part)) plan.Block("BULLDOZER_CHARGE_UNCERTAIN");
                writer.Write(Id(key));
                writer.Write((int)part.m_Flags);
                if ((part.m_Flags & TempFlags.Delete) != 0)
                {
                    if (before == Entity.Null) continue;
                    if (!Live(before)) throw new ModUnavailable("BULLDOZER_TARGET_CHANGED");
                    if (before != target && !Related(target, before)) plan.Block("BULLDOZER_UNRELATED_REMOVAL");
                    Add(plan, before, "remove", part.m_Cost);
                }
                else Add(plan, before == Entity.Null ? key : before, before == Entity.Null ? "create" : "change", part.m_Cost);
            }
            if (!plan.Remove.Contains(target)) plan.Block("BULLDOZER_NO_REMOVAL");
            if (Method("GetAllowApply").Invoke(main, null) is not true) plan.Block("BULLDOZER_NATIVE_REFUSAL");
            if (Method("ConfirmationNeeded").Invoke(main, null) is true) plan.Block("BULLDOZER_GAME_CONFIRMATION_REQUIRED");
            plan.Charge = charges.Debits;
            plan.Refund = charges.Debits - charges.Net;
            if (world.GetExistingSystemManaged<Game.Simulation.CitySystem>() is not { } city ||
                !Entities.TryGetComponent<Game.City.PlayerMoney>(city.City, out var money) || money.m_Unlimited ||
                plan.Charge > money.money) plan.Block("BULLDOZER_BALANCE_UNAVAILABLE");
        }

        private bool Related(Entity root, Entity other)
        {
            if (Entities.TryGetComponent<Owner>(other, out var owner) && owner.m_Owner == root) return true;
            return Entities.TryGetComponent<Edge>(root, out var segment) &&
                (segment.m_Start == other || segment.m_End == other) &&
                Entities.TryGetBuffer<ConnectedEdge>(other, true, out var edges) && edges.Length == 1 && edges[0].m_Edge == root;
        }

        private void Commit(ModCall call, BulldozerApplyQueryTargetApply t)
        {
            var id = Resolve(t.Ref);
            var plan = Inspect(id, t.Ticket);
            if (plan.Digest != t.Digest) throw new ModUnavailable("PREVIEW_CHANGED");
            if (plan.Reason != null) throw new ModUnavailable(plan.Reason);
            if (plan.Charge > t.MaxCost) throw new ModUnavailable("ESTIMATE_EXCEEDS_LIMIT");
            if (Mode == "parts") { CommitParts(call, plan); return; }
            var apply = Method("Apply");
            call.Submit(() =>
            {
                Phase!.ClearTarget();
                ((JobHandle)apply.Invoke(main, new object[] { default(JobHandle) })!).Complete();
            });
            call.Follow(10, () =>
            {
                if (plan.Remove.All(key => !Live(key)))
                    call.Finish("BULLDOZER_REMOVAL_CONFIRMED", "changed", Id(id), plan.Remove.Count);
            });
        }
    }
}
