using System;
using System.Linq;
using System.Reflection;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeMove
    {
        // The provider's public NextAction reports a sentinel at the head.
        // Compare the slot the provider will actually consume, never an index alone.
        private Array QueueSlots => (Array)Field(queue, "_Actions");
        private int Next => (int)Property(queue, "IndexNext");
        private string? QueueLimit() => QueuedRedo ? "MOVE_REDO_PENDING" :
            Next == (int)Field(queue, "_Tail") ? "MOVE_QUEUE_FULL" : null;

        private sealed class Edit
        {
            internal readonly object Action;
            internal readonly Geometry Before, After;
            internal readonly string Digest;
            internal string Observed;
            internal readonly int Affected;
            internal bool Undone;

            internal Edit(object action, Plan plan, Geometry after)
            {
                (Action, Before, After, Digest) = (action, plan.Snapshot, after, plan.Digest);
                Observed = after.Exact;
                Affected = plan.Rows.Count(row => row.Predicted != null);
            }
        }
        private Edit? last;
        private bool CanNavigate(bool redo) => last != null && last.Undone == redo &&
            (redo ? QueuedRedo && ReferenceEquals(QueueSlots.GetValue(Next), last.Action)
                : QueuedUndo && ReferenceEquals(Current, last.Action));

        private void Navigate(ModEditor editor, ModCall call, string digest, bool redo)
        {
            if (!CanNavigate(redo) || last is not { } step || step.Digest != digest)
                throw new ModUnavailable("MOVE_HISTORY_CHANGED");
            var selected = Selected();
            var now = Capture(selected);
            if (now.Reason != null || now.Snapshot.Exact != step.Observed)
                throw new ModUnavailable("MOVE_GEOMETRY_CHANGED");
            if (redo && NativeAnarchy.Bypassing(world)) throw new ModUnavailable("NORMAL_COLLISIONS_REQUIRED");
            var from = Current;
            var to = redo ? step.Action : Get<object>(queue, "PrevAction");
            call.Submit(Button(redo ? "redo" : "undo"));
            editor.Track(() => (ReferenceEquals(Current, from) || ReferenceEquals(Current, to)) && Selected().SequenceEqual(selected));
            WhenSettled(call, selected, to, after =>
            {
                Track(editor, selected);
                var expected = redo ? step.After : step.Before;
                if (after.Reason != null || !expected.Restored(after.Snapshot))
                {
                    last = null;
                    call.Finish("MOVE_HISTORY_DIFFERENT", "partial", digest);
                    return;
                }
                // Keep the reference shapes fixed across cycles. The next
                // operation must start from the exact state just observed.
                step.Undone = !redo;
                step.Observed = after.Snapshot.Exact;
                var reason = redo ? "MOVE_REDO_CONFIRMED" : "MOVE_UNDO_CONFIRMED";
                if (expected.Exact != step.Observed)
                    reason = redo ? "MOVE_REDO_SURFACE_MATCHED" : "MOVE_UNDO_SURFACE_MATCHED";
                call.Finish(reason, "changed", digest, step.Affected);
            });
        }

        private void Commit(ModEditor editor, ModCall call, MoveApplyQueryTargetApply request)
        {
            var selected = Selected();
            var plan = Predict(request.Ticket, selected, request.Motion);
            if (plan.Digest != request.Digest) throw new ModUnavailable("PREVIEW_CHANGED");
            if (plan.Reason != null) throw new ModUnavailable(plan.Reason);
            var prior = Current;
            var execute = request.Motion is MoveMotionTransform t ? Transform(t) : Align(request.Motion);
            call.Submit(execute);
            last = null;
            var action = Current;
            if (ReferenceEquals(action, prior)) throw new ModUnavailable("MOVE_NOT_QUEUED");
            Track(editor, selected);
            WhenSettled(call, selected, action, after =>
            {
                if (plan.Snapshot.Exact == after.Snapshot.Exact) { call.Fail("MOVE_NOT_OBSERVED"); return; }
                var step = new Edit(action, plan, after.Snapshot);
                last = step;
                int matched = 0;
                for (int i = 0; i < Math.Min(plan.Rows.Count, after.Rows.Count); i++)
                {
                    var item = after.Rows[i];
                    var command = plan.Rows[i];
                    if (item.Origin != null && command.Predicted != null && SamePose(item.Origin, command.Predicted) &&
                        Resolve(item.Ref) == Resolve(command.Ref) && item.Identity == command.Identity &&
                        item.Prefab?.Index == command.Prefab?.Index && item.Prefab?.Version == command.Prefab?.Version &&
                        item.Related?.Index == command.Related?.Index && item.Related?.Version == command.Related?.Version) matched++;
                }
                if (matched == step.Affected && plan.Rows.Count == after.Rows.Count && after.Reason == null)
                    call.Finish("MOVE_TRANSFORM_CONFIRMED", "changed", plan.Digest, matched);
                else call.Finish("MOVE_TRANSFORM_DIFFERENT", "partial", plan.Digest, matched);
            });
        }

        private void WhenSettled(ModCall call, Entity[] selected, object action, Action<Plan> observe)
        {
            call.Follow(8, () =>
            {
                if (!Active || Manipulating) throw new ModUnavailable("MOVE_TOOL_CHANGED");
                if (Phase != "None" || Status != "Default") return;
                if (!ReferenceEquals(Current, action) || !Selected().SequenceEqual(selected))
                    throw new ModUnavailable("MOVE_SELECTION_CHANGED");
                observe(Capture(selected));
            });
        }

        private Action Transform(MoveMotionTransform t)
        {
            // Supply world-space deltas to the same action the provider uses for
            // keyboard movement. The provider owns child moves, curves and undo.
            var type = TypeOf(provider, "MoveIt.Actions.Transform.TransformKeyAction");
            var move = type.GetProperty("MoveDelta") ?? throw new MissingMemberException();
            var angle = type.GetProperty("AngleDelta") ?? throw new MissingMemberException();
            var rotate = actions.GetField("m_UpdateRotate", Instance) ?? throw new MissingFieldException();
            return () =>
            {
                var action = Activator.CreateInstance(type)!;
                Call(queue, "Push", action);
                move.SetValue(action, new float3((float)t.X, (float)t.Y, (float)t.Z));
                angle.SetValue(action, (float)t.Degrees);
                rotate.SetValue(action, t.Degrees != 0);
                Call(queue, "Do");
            };
        }

        private Action Align(MoveMotion motion)
        {
            var panel = Trigger<Action<string, string, int>>("MIT_PanelLabelMouseUp");
            var toolbox = Field(tool, "ToolboxManager");
            var click = Method(toolbox, "ObjectClicked");
            var update = Method(toolbox, "Update");
            var anchor = Anchor(motion);
            var factory = Field(tool, "Moveables");
            var get = Method(factory, "GetOrCreate").MakeGenericMethod(TypeOf(provider, "MoveIt.Moveables.Moveable"));
            return () =>
            {
                var reference = anchor == Entity.Null ? null : get.Invoke(factory, new[] { Definition(anchor) });
                panel("toolbox", ActionId(motion), 0);
                if (Status != "ToolActive") throw new ModUnavailable("MOVE_ALIGNMENT_INACTIVE");
                if (reference != null) click.Invoke(toolbox, new[] { reference });
                update.Invoke(toolbox, null);
            };
        }
    }
}
