using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Entities;
using Game.Net;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;
using Row = SkylinesLink.Contracts.NodesResultEndsEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeNodes
    {
        private void ApplyGeometry(ModEditor editor, ModCall call, NodesApplyQueryTarget target)
        {
            var (ticket, node, digest) = target switch
            {
                NodesApplyQueryTargetResetEnd q => (q.Ticket, q.Node, q.Digest),
                NodesApplyQueryTargetResetNode q => (q.Ticket, q.Node, q.Digest),
                NodesApplyQueryTargetNodeMode q => (q.Ticket, q.Node, q.Digest),
                NodesApplyQueryTargetEndMode q => (q.Ticket, q.Node, q.Digest),
                NodesApplyQueryTargetNodeShift q => (q.Ticket, q.Node, q.Digest),
                NodesApplyQueryTargetAllCrosswalks q => (q.Ticket, q.Node, q.Digest),
                _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            var ends = Require(editor, call, ticket, node);
            var rows = ends.Select(Describe).ToList();
            if (EndsDigest(rows) != digest) throw new ModUnavailable("PREVIEW_CHANGED");
            int Index(ModEntity edge)
            {
                int index = rows.FindIndex(row => Resolve(row.Edge) == Resolve(edge));
                return index >= 0 ? index : throw new ModUnavailable("ROAD_END_CHANGED");
            }
            switch (target)
            {
                case NodesApplyQueryTargetResetNode:
                    Reset(call, editor, ticket, rows, null);
                    break;
                case NodesApplyQueryTargetResetEnd q:
                    Reset(call, editor, ticket, rows, Index(q.Edge));
                    break;
                case NodesApplyQueryTargetEndMode q:
                    SetMode(call, editor, ticket, ends, q.Desired, Index(q.Edge));
                    break;
                case NodesApplyQueryTargetNodeMode q:
                    SetMode(call, editor, ticket, ends, q.Desired, null);
                    break;
                case NodesApplyQueryTargetNodeShift q:
                    if (!Controls().Contains("shift")) throw new ModUnavailable("NODE_OPTION_UNAVAILABLE");
                    if (Get<float>(Data, "Shift") == (float)q.Desired)
                    {
                        call.Finish("MOD_ALREADY_SET", "unchanged");
                        return;
                    }
                    var shift = Trigger<Action<float>>("setNodeShift");
                    call.Submit(() => shift((float)q.Desired));
                    Verify(call, editor, ticket, Selected, () => Get<float>(Data, "Shift") == (float)q.Desired);
                    break;
                case NodesApplyQueryTargetAllCrosswalks q:
                    SetCrosswalks(call, editor, ticket, ends, rows, q.Desired, null);
                    break;
            }
        }

        private void SetMode(ModCall call, ModEditor editor, string ticket, object[] ends, string desired, int? index)
        {
            if (!Geometries().Contains(desired)) throw new ModUnavailable("NODE_OPTION_UNAVAILABLE");
            int mode = EnumIndex(Get<object>(Data, "Mode"), desired);
            bool Matches() => index is int at ? Name(ends[at], "Mode") == desired :
                Name(Data, "Mode") == desired && ends.All(e => Name(e, "Mode") == desired);
            if (Matches()) { call.Finish("MOD_ALREADY_SET", "unchanged"); return; }
            if (index is int i)
            {
                var set = Trigger<Action<int, int>>("setSegmentMode");
                call.Submit(() => set(i, mode));
            }
            else
            {
                var set = Trigger<Action<int>>("setNodeMode");
                call.Submit(() => set(mode));
            }
            Verify(call, editor, ticket, index is int k ? Get<Entity>(ends[k], "SegmentEntity") : Selected,
                () => Ends.SequenceEqual(ends) && Matches(), index.HasValue ? 1 : ends.Length);
        }

        private void Reset(ModCall call, ModEditor editor, string ticket, List<Row> rows, int? index)
        {
            Entity node = Selected;
            if (index is int i)
            {
                var reset = Trigger<Action<int>>("resetSegmentEnd");
                call.Submit(() => reset(i));
            }
            else
            {
                if (rows.Any(r => r.OppositeOverrides)) throw new ModUnavailable("OPPOSITE_END_MODIFIED");
                if (rows.Any(r => Zero(r.OriginalEndpoint))) throw new ModUnavailable("ORIGINAL_GEOMETRY_UNAVAILABLE");
                var reset = Trigger<Action>("resetToDefault");
                call.Submit(() =>
                {
                    reset();
                    // Reset suppresses persistence until deselection. Finish that edit
                    // session before accepting any other changes to the same node.
                    Call(tool, "DeselectNode");
                    editor.Track(() => Selected == Entity.Null);
                    Call(tool, "SetDefaultMode");
                });
            }
            int frames = 0;
            call.Follow(6, () =>
            {
                if (editor.Ticket(call.Scope, tool) != ticket || !NativeEntityRead.Published(entities, node))
                    throw new ModUnavailable("NODE_SELECTION_CHANGED");
                if (++frames < 3) return;
                for (int k = 0; k < rows.Count; k++)
                {
                    var row = rows[k];
                    Entity edge = Resolve(row.Edge);
                    if (!NativeEntityRead.Published(entities, edge) || !NativeEntityRead.Linked(entities, node, edge) ||
                        !entities.TryGetComponent<Edge>(edge, out var data) || (row.Start ? data.m_Start : data.m_End) != node ||
                        !entities.TryGetComponent<Curve>(edge, out var curve)) return;
                    bool reset = !index.HasValue || index.Value == k;
                    if (!Same(row.Start ? curve.m_Bezier.a : curve.m_Bezier.d, reset ? row.OriginalEndpoint : row.Endpoint) ||
                        !Same(row.Start ? curve.m_Bezier.b : curve.m_Bezier.c, reset ? row.OriginalControlPoint : row.ControlPoint)) return;
                }
                call.Finish("NODE_GEOMETRY_RESTORED", "changed",
                    index is int target ? Id(Resolve(rows[target].Edge)) : Id(node), index.HasValue ? 1 : rows.Count);
            });
        }

        private static bool Zero(ModVector p) => p.X == 0 && p.Y == 0 && p.Z == 0;
        private static bool Same(float3 point, ModVector other) =>
            point.x == other.X && point.y == other.Y && point.z == other.Z;

        private void SetCrosswalks(ModCall call, ModEditor editor, string ticket, object[] ends,
            List<Row> rows, string desired, int? index)
        {
            int mode = EnumIndex(Get<object>(ends[0], "CrosswalkMode"), desired);
            if (index is int i ? rows[i].Crosswalk == desired : rows.All(r => r.Crosswalk == desired))
            {
                call.Finish("MOD_ALREADY_SET", "unchanged");
                return;
            }
            if (rows.Any(r => r.HasCrosswalk == null)) throw new ModUnavailable("CROSSWALK_UNAVAILABLE");
            var node = Selected;
            var subject = index is int at ? Resolve(rows[at].Edge) : node;
            if (index is int target)
            {
                var set = Trigger<Action<int, int>>("setCrosswalk");
                call.Submit(() => set(target, mode));
            }
            else
            {
                var set = Trigger<Action<int>>("setAllCrosswalks");
                call.Submit(() => set(mode));
            }

            // A shared crossing can change both ends while only one option
            // changes. The game can also discard redundant upgrade flags.
            int frames = 0;
            call.Follow(6, () =>
            {
                if (++frames < 3) return;
                if (Selected != node || !Require(editor, call, ticket, Ref(node)).SequenceEqual(ends))
                    throw new ModUnavailable("NODE_SELECTION_CHANGED");
                int affected = 0;
                bool changed = false, matched = true;
                for (int k = 0; k < rows.Count; k++)
                {
                    var row = rows[k];
                    var option = Name(ends[k], "CrosswalkMode");
                    if (HasCrosswalk(Resolve(row.Edge), row.Start) is not bool present) return;
                    if (option != row.Crosswalk || present != row.HasCrosswalk) affected++;
                    if (present != row.HasCrosswalk) changed = true;
                    if (!index.HasValue || index == k)
                        matched &= option == desired && (desired == "Default" || present == (desired == "ForceAdd"));
                }
                if (matched)
                    call.Finish(changed ? "NODE_CROSSWALKS_CHANGED" : "NODE_PARAMETER_CONFIRMED",
                        "changed", Id(subject), affected);
                else if (frames >= 12)
                    call.Finish("CROSSWALK_UNCONFIRMED", affected == 0 ? "requested" : "partial", Id(subject), affected);
            });
        }
    }
}
