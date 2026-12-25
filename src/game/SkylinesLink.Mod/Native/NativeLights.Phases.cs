using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Net;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using Phase = SkylinesLink.Contracts.LightsResultPhasesEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeLights
    {
        // Only boxed copies of this build's UI values are modified here. The mod
        // updates the real buffers, indices, masks and affected nodes itself.
        private void Put(object payload, string key, object value)
        {
            var type = payload.GetType();
            if (type.Assembly != provider || !type.IsValueType ||
                type.GetField(key, BindingFlags.Public | BindingFlags.Instance) is not { } field)
                throw new ModUnavailable("LIGHT_PAYLOAD_UNSUPPORTED");
            field.SetValue(payload, value);
        }

        private Action Command(string key, object payload)
        {
            var callback = ActionFor<Delegate>(key);
            var parameters = callback.Method.GetParameters();
            if (parameters.Length != 1 || parameters[0].ParameterType != payload.GetType() ||
                callback.Method.ReturnType != typeof(int)) throw new ModUnavailable("LIGHT_BINDING_CHANGED");
            return () => callback.DynamicInvoke(payload);
        }

        private Action Set(int index, string name, object value)
        {
            var payload = Activator.CreateInstance(TypeOf(provider, Payloads + "UpdateCustomPhaseData"))!;
            Put(payload, "index", index);
            Put(payload, "key", Enum.Parse(TypeOf(provider, Payloads + "UpdateCustomPhaseType"), name));
            Put(payload, "value", value);
            return Command("SetCustomPhaseData", payload);
        }

        private static bool Same(Phase a, Phase b) =>
            a.Name == b.Name && a.Template == b.Template && a.Bound == b.Bound &&
            a.MinimumDuration == b.MinimumDuration && a.MaximumDuration == b.MaximumDuration &&
            a.TargetDurationMultiplier == b.TargetDurationMultiplier && a.CarLaneOccupiedMultiplier == b.CarLaneOccupiedMultiplier &&
            a.TrackLaneOccupiedMultiplier == b.TrackLaneOccupiedMultiplier && a.PedestrianLaneOccupiedMultiplier == b.PedestrianLaneOccupiedMultiplier &&
            a.IntervalFactor == b.IntervalFactor && a.PrioritisePedestrian == b.PrioritisePedestrian &&
            a.PrioritiseTrack == b.PrioritiseTrack && a.PrioritisePublicCar == b.PrioritisePublicCar &&
            a.LinkedWithNextPhase == b.LinkedWithNextPhase;

        private void EditPhase(ModCall call, Entity group, List<Phase> phases, LightsApplyQueryTarget target)
        {
            int index = (int)(target switch
            {
                LightsApplyQueryTargetSwap t => t.Index, LightsApplyQueryTargetDuration t => t.Index,
                LightsApplyQueryTargetWeight t => t.Index, LightsApplyQueryTargetOption t => t.Index,
                LightsApplyQueryTargetPhaseName t => t.Index, _ => throw new ModUnavailable("LIGHT_PHASE_UNAVAILABLE"),
            });
            if (index >= phases.Count) throw new ModUnavailable("LIGHT_PHASE_UNAVAILABLE");
            var row = phases[index];
            if (row.Bound && target is not LightsApplyQueryTargetSwap)
                throw new ModUnavailable("LIGHT_TEMPLATE_BOUND");
            Action apply;
            Func<List<Phase>, bool> verify;
            switch (target)
            {
                case LightsApplyQueryTargetSwap q:
                    if (q.Other >= phases.Count) throw new ModUnavailable("LIGHT_PHASE_UNAVAILABLE");
                    if (q.Other == index) { call.Finish("MOD_ALREADY_SET", "unchanged"); return; }
                    var input = Activator.CreateInstance(TypeOf(provider, Payloads + "SwapCustomPhaseInput"))!;
                    Put(input, "index1", index);
                    Put(input, "index2", (int)q.Other);
                    apply = Command("SwapCustomPhase", input);
                    verify = list => Same(row, list[(int)q.Other]) && Same(phases[(int)q.Other], list[index]);
                    break;
                case LightsApplyQueryTargetPhaseName q:
                    ValidName(q.Value, 61);
                    apply = Set(index, "Name", q.Value ?? "");
                    verify = list => list[index].Name == q.Value;
                    break;
                case LightsApplyQueryTargetDuration q:
                    if (q.Minimum > q.Maximum) throw new ModUnavailable("LIGHT_DURATION_INVALID");
                    var min = Set(index, "MinimumDuration", (ushort)q.Minimum);
                    var max = Set(index, "MaximumDuration", (ushort)q.Maximum);
                    // Set the expanding bound first so neither UI call clamps the other.
                    apply = () => { if (q.Minimum > row.MaximumDuration) { max(); min(); } else { min(); max(); } };
                    verify = list => list[index].MinimumDuration == q.Minimum && list[index].MaximumDuration == q.Maximum;
                    break;
                case LightsApplyQueryTargetWeight q:
                    var weight = q.Field switch
                    {
                        "targetDurationMultiplier" => "TargetDurationMultiplier",
                        "carLaneOccupiedMultiplier" => "CarLaneOccupiedMultiplier",
                        "trackLaneOccupiedMultiplier" => "TrackLaneOccupiedMultiplier",
                        "pedestrianLaneOccupiedMultiplier" => "PedestrianLaneOccupiedMultiplier",
                        "intervalFactor" => "IntervalFactor",
                        _ => throw new ModUnavailable("LIGHT_FIELD_INVALID"),
                    };
                    apply = Set(index, weight, (float)q.Value);
                    verify = list => (float)Get<double>(list[index], weight) == (float)q.Value;
                    break;
                case LightsApplyQueryTargetOption q:
                    var option = q.Field switch
                    {
                        "prioritiseTrack" => "PrioritiseTrack", "prioritisePublicCar" => "PrioritisePublicCar",
                        "prioritisePedestrian" => "PrioritisePedestrian", "linkedWithNextPhase" => "LinkedWithNextPhase",
                        _ => throw new ModUnavailable("LIGHT_FIELD_INVALID"),
                    };
                    apply = Set(index, option, q.Value);
                    verify = list => Get<bool>(list[index], option) == q.Value;
                    break;
                default: throw new ModUnavailable("LIGHT_PHASE_UNAVAILABLE");
            }
            if (target is not LightsApplyQueryTargetSwap && verify(phases)) { call.Finish("MOD_ALREADY_SET", "unchanged"); return; }
            call.Submit(apply);
            call.Follow(8, () =>
            {
                var current = Phases(group);
                if (Active && Selected == group && phases.Count == current.Count && verify(current))
                    call.Finish("LIGHT_PHASE_CONFIRMED", "changed", Id(group));
            });
        }

        private void EditMask(ModCall call, Entity group, Entity[] members, Entity node, Entity subject, bool lane,
            LightsApplyQueryTarget target)
        {
            // The provider stores masks for both crossing lanes on the node and
            // approach lanes on its incident edges. Require an exact live entity.
            bool ContainsLane(Entity owner)
            {
                if (!entities.HasBuffer<SubLane>(owner)) return false;
                foreach (var part in entities.GetBuffer<SubLane>(owner, true))
                    if (part.m_SubLane == subject) return true;
                return false;
            }
            bool Linked()
            {
                if (lane && ContainsLane(node)) return true;
                foreach (var part in entities.GetBuffer<ConnectedEdge>(node, true))
                    if (lane ? NativeEntityRead.Published(entities, part.m_Edge) && ContainsLane(part.m_Edge)
                             : part.m_Edge == subject) return true;
                return false;
            }
            if (!members.Contains(node) || !NativeEntityRead.Published(entities, subject) || !Linked())
                throw new ModUnavailable("LIGHT_TARGET_CHANGED");

            string field = lane ? "m_SubLane" : "m_Edge";
            string component = lane ? "SubLaneGroupMask" : "EdgeGroupMask";
            object Current()
            {
                var rows = Buffer(node, component).Where(e => Get<Entity>(e, field) == subject).Take(2).ToList();
                if (rows.Count != 1) throw new ModUnavailable("LIGHT_MASK_UNBOUND");
                return rows[0];
            }
            var copy = Current();
            Func<object, bool> check;
            switch (target)
            {
                case LightsApplyQueryTargetPerLane per:
                    if (!Change(call, MaskAt(copy, false).PerLane, per.Expected, per.Desired)) return;
                    var options = Get<object>(copy, "m_Options");
                    uint old = Convert.ToUInt32(options);
                    Put(copy, "m_Options", Enum.ToObject(options.GetType(), per.Desired ? old | 1u : old & ~1u));
                    check = current => MaskAt(current, false).PerLane == per.Desired;
                    break;
                case LightsApplyQueryTargetMask set:
                    var category = set.Category switch {
                        "car" => "m_Car", "publicCar" when !lane => "m_PublicCar", "track" => "m_Track",
                        "pedestrian" when lane => "m_Pedestrian", "stopLine" when !lane => "m_PedestrianStopLine",
                        "nonStopLine" when !lane => "m_PedestrianNonStopLine",
                        _ => throw new ModUnavailable("LIGHT_MASK_CATEGORY_INVALID"),
                    };
                    var direction = set.Direction switch {
                        "left" => "m_Left", "straight" => "m_Straight", "right" => "m_Right", "uTurn" => "m_UTurn",
                        "crossing" => null, _ => throw new ModUnavailable("LIGHT_MASK_DIRECTION_INVALID"),
                    };
                    if (category.StartsWith("m_Pedestrian", StringComparison.Ordinal) != (direction == null) ||
                        set.Desired >= (1 << Phases(group).Count))
                        throw new ModUnavailable("LIGHT_MASK_INVALID");
                    var turns = Get<object>(copy, category);
                    var signal = direction == null ? turns : Get<object>(turns, direction);
                    if (!Change(call, (long)Get<ushort>(signal, "m_GoGroupMask"), set.Expected, set.Desired)) return;
                    Put(signal, "m_GoGroupMask", (ushort)set.Desired);
                    if (direction != null) Put(turns, direction, signal);
                    Put(copy, category, turns);
                    check = current =>
                    {
                        var turn = Get<object>(current, category);
                        return Get<ushort>(direction == null ? turn : Get<object>(turn, direction), "m_GoGroupMask") == set.Desired;
                    };
                    break;
                default: throw new ModUnavailable("LIGHT_MASK_INVALID");
            }
            var array = Array.CreateInstance(copy.GetType(), 1);
            array.SetValue(copy, 0);
            var input = Activator.CreateInstance(TypeOf(provider, Payloads + "UpdateGroupMaskInput`1")
                .MakeGenericType(copy.GetType()))!;
            Put(input, "entity", node);
            Put(input, "groupMaskArray", array);
            call.Submit(Command(lane ? "UpdateSubLaneGroupMask" : "UpdateEdgeGroupMask", input));
            call.Follow(8, () =>
            {
                if (Active && Selected == group && GroupOf(node) == group && check(Current()))
                    call.Finish("LIGHT_MASK_CONFIRMED", "changed", Id(subject), 1);
            });
        }
    }
}
