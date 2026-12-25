using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;
using Member = SkylinesLink.Contracts.MoveResultPreviewEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeMove
    {
        // Move It rotates surface vertices in place. The inverse rotation
        // can restore the shape without reproducing every float bit. Only
        // compare with tolerance after undo/redo, never before submitting.
        private sealed class Geometry
        {
            internal readonly string Exact;
            private readonly string members;
            private readonly List<float3>? vertices;

            internal Geometry(BinaryWriter writer, MemoryStream data, List<float3>? points)
            {
                members = Digest(data);
                vertices = points;
                if (points == null) { Exact = members; return; }
                foreach (var p in points) { writer.Write(p.x); writer.Write(p.y); writer.Write(p.z); }
                Exact = Digest(data);
            }

            internal bool Restored(Geometry live)
            {
                if (Exact == live.Exact) return true;
                if (members != live.members || vertices == null || live.vertices == null ||
                    vertices.Count != live.vertices.Count) return false;
                for (int i = 0; i < vertices.Count; i++)
                    if (!SamePosition(vertices[i], live.vertices[i])) return false;
                return true;
            }
        }

        private sealed class Plan
        {
            internal readonly List<Member> Rows = new();
            internal string? Reason;
            internal Geometry Snapshot = null!;
            internal string Digest = "";
            internal void Block(string code) => Reason ??= code;
        }

        private MoveResultPreview Preview(ModScope scope, string ticket, Entity[] ids, MoveQueryTopicPreview request)
        {
            var plan = Predict(ticket, ids, request.Motion);
            var revision = Revision(new[] { plan.Digest });
            var page = new Window(request.Page, revision, plan.Rows.Count);
            return new MoveResultPreview {
                Kind = "preview", Scope = scope, Digest = plan.Digest, Selection = SelectionId(ids),
                Reason = plan.Reason, Ready = plan.Reason == null,
                Offset = page.Offset, Revision = revision, Total = plan.Rows.Count, Next = page.Next,
                Entries = plan.Rows.GetRange(page.Offset, page.End - page.Offset),
            };
        }

        private Plan Capture(Entity[] selected)
        {
            var plan = new Plan();
            var visited = new HashSet<Entity>();
            var pending = new Queue<(Entity Id, string Role, Entity Link)>();
            foreach (var e in selected) pending.Enqueue((e, "selected", Entity.Null));
            var em = Entities;
            List<float3>? vertices = null;
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            while (pending.Count > 0)
            {
                var (id, role, link) = pending.Dequeue();
                if (!visited.Add(id)) continue;
                if (visited.Count > 1024) throw new ModUnavailable("MOVE_SCOPE_TOO_LARGE");
                if (!Live(id)) throw new ModUnavailable("MOVE_OBJECT_CHANGED");
                var prefab = Prefab(id);
                var pose = Location(id);
                var kind = Identity(id).ToString()!;
                var row = new Member {
                    Ref = Ref(id), Prefab = prefab == Entity.Null ? null : Ref(prefab), Identity = kind, Role = role,
                    Origin = pose, Related = link == Entity.Null ? null : Ref(link),
                    Lanes = em.TryGetBuffer<Game.Net.SubLane>(id, true, out var lanes) ? lanes.Length : 0,
                };
                plan.Rows.Add(row);
                writer.Write(Id(id)); writer.Write(Id(prefab)); writer.Write(role); writer.Write(Id(link));
                writer.Write(kind); writer.Write(row.Lanes);
                writer.Write(Id(em.TryGetComponent<Owner>(id, out var owner) ? owner.m_Owner : Entity.Null));
                writer.Write(Id(em.TryGetComponent<Game.Objects.Attached>(id, out var attached) ? attached.m_Parent : Entity.Null));
                var surface = em.TryGetBuffer<Game.Areas.Node>(id, true, out var points);
                writer.Write(surface);
                if (pose != null)
                {
                    // A surface's center and heading are derived from these vertices.
                    if (!surface) Write(writer, pose);
                    if (!Owned(Position(pose))) plan.Block("LAND_NOT_CONFIRMED");
                }
                if (role == "selected" && Barrier(id, kind, pose, null) is { } reason) plan.Block(reason);
                if (em.HasComponent<Game.Net.OutsideConnection>(id) || em.HasComponent<Game.Objects.OutsideConnection>(id))
                    plan.Block("MOVE_OUTSIDE_CONNECTION");
                void Point(float3 p)
                {
                    writer.Write(p.x); writer.Write(p.y); writer.Write(p.z);
                    if (!Owned(p)) plan.Block("LAND_NOT_CONFIRMED");
                }
                if (em.TryGetComponent<Edge>(id, out var edge) && em.TryGetComponent<Curve>(id, out var c))
                {
                    writer.Write(Id(edge.m_Start)); writer.Write(Id(edge.m_End));
                    Point(c.m_Bezier.a); Point(c.m_Bezier.b); Point(c.m_Bezier.c); Point(c.m_Bezier.d);
                }
                if (surface)
                {
                    vertices ??= new List<float3>();
                    if (points.Length > 65536 - vertices.Count) throw new ModUnavailable("MOVE_SCOPE_TOO_LARGE");
                    writer.Write(points.Length);
                    foreach (var p in points)
                    {
                        if (!Owned(p.m_Position)) plan.Block("LAND_NOT_CONFIRMED");
                        vertices.Add(p.m_Position);
                    }
                }
                // Move It recomputes the tangents of neighbouring edges. They
                // are affected, but the selection does not translate those edges.
                if (role == "connected") continue;
                if (em.TryGetBuffer<ConnectedEdge>(id, true, out var links))
                    foreach (var item in links) pending.Enqueue((item.m_Edge, "connected", id));
                if (em.TryGetBuffer<Game.Buildings.InstalledUpgrade>(id, true, out var upgrades))
                    foreach (var item in upgrades) pending.Enqueue((item.m_Upgrade, "upgrade", id));
                if (em.TryGetBuffer<Game.Objects.SubObject>(id, true, out var objects))
                    foreach (var item in objects) pending.Enqueue((item.m_SubObject, "child", id));
                if (em.TryGetBuffer<Game.Net.SubNet>(id, true, out var networks))
                    foreach (var item in networks) pending.Enqueue((item.m_SubNet, "child", id));
                if (em.TryGetBuffer<Game.Areas.SubArea>(id, true, out var areas))
                    foreach (var item in areas) pending.Enqueue((item.m_Area, "child", id));
            }
            plan.Snapshot = new Geometry(writer, data, vertices);
            return plan;
        }

        private static void Write(BinaryWriter writer, MovePose pose)
        {
            writer.Write(pose.X); writer.Write(pose.Y); writer.Write(pose.Z); writer.Write(pose.Heading ?? double.NaN);
        }

        private static Entity Anchor(MoveMotion motion) => motion switch {
            MoveMotionObjectHeight t => Resolve(t.Anchor),
            MoveMotionRotateAtCenter t => Resolve(t.Anchor),
            MoveMotionRotateInPlace t => Resolve(t.Anchor),
            _ => Entity.Null,
        };

        private static string ActionId(MoveMotion motion) => motion switch {
            MoveMotionTransform t => t.Kind, MoveMotionObjectHeight t => t.Kind, MoveMotionTerrainHeight t => t.Kind,
            MoveMotionRotateAtCenter t => t.Kind, MoveMotionRotateInPlace t => t.Kind,
            _ => throw new ModUnavailable("MOVE_ACTION_UNAVAILABLE"),
        };

        private Plan Predict(string ticket, Entity[] selected, MoveMotion motion)
        {
            if (selected.Length == 0) throw new ModUnavailable("MOVE_SELECTION_REQUIRED");
            var plan = Capture(selected);
            if (QueueLimit() is { } limit) plan.Block(limit);
            if (ModEditor.Tools(world).ignoreErrors || NativeAnarchy.Bypassing(world)) plan.Block("NORMAL_COLLISIONS_REQUIRED");
            var primary = plan.Rows.Take(selected.Length).ToArray();
            int segments = primary.Count(row => row.Identity is "Segment" or "NetLane");
            if (segments > 0 && segments != primary.Length) plan.Block("MOVE_MIXED_SEGMENTS");
            if (segments > 0 && motion is not MoveMotionTransform { Degrees: 0 }) plan.Block("MOVE_SEGMENT_TRANSLATION_ONLY");
            var center = Get<float3>(Selection, "Center");
            var reference = Anchor(motion);
            MovePose? target = null;
            if (reference != Entity.Null)
            {
                if (!Live(reference) || selected.Contains(reference)) throw new ModUnavailable("MOVE_ANCHOR_CHANGED");
                target = Location(reference);
                string kind = Identity(reference).ToString()!;
                if (target == null || Barrier(reference, kind, target, null) != null ||
                    motion is not MoveMotionObjectHeight && kind == "Node")
                    throw new ModUnavailable("MOVE_ANCHOR_UNAVAILABLE");
            }

            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            writer.Write(ticket); writer.Write(plan.Snapshot.Exact); writer.Write(ActionId(motion));
            Write(writer, Pose(center));
            if (target != null)
            {
                writer.Write(Id(reference)); writer.Write(Id(Prefab(reference))); Write(writer, target);
            }
            var delta = float3.zero;
            float degrees = 0;
            if (motion is MoveMotionTransform command)
            {
                delta = new float3((float)command.X, (float)command.Y, (float)command.Z);
                degrees = (float)command.Degrees;
                Write(writer, Pose(delta, degrees));
            }
            float Direction(float3 origin)
            {
                if (target!.Heading is double angle) return (float)angle;
                if (!Entities.TryGetComponent<Curve>(reference, out var curve)) throw new ModUnavailable("MOVE_ANCHOR_UNAVAILABLE");
                var a = curve.m_Bezier.a;
                var d = curve.m_Bezier.d - a;
                return math.degrees(math.atan2(d.x, d.z)) + (d.x * (origin.z - a.z) - (origin.x - a.x) * d.z > 0 ? 90 : 270);
            }
            if (motion is MoveMotionRotateAtCenter)
            {
                var first = primary.FirstOrDefault(row => row.Identity == "Building") ?? primary[0];
                if (first.Origin?.Heading is not double heading) throw new ModUnavailable("MOVE_DIRECTION_UNAVAILABLE");
                if (primary.Length > 1 && primary.Any(row => row.Origin?.Heading == null ||
                    !SameHeading(row.Origin.Heading.Value, heading)) && primary.Count(row => row.Identity == "Building") != 1)
                    plan.Block("MOVE_ROTATION_REFERENCE_AMBIGUOUS");
                degrees = Direction(center) - (float)heading;
            }
            var rotation = quaternion.RotateY(math.radians(degrees));
            // Direct props and their clip areas follow the parent's rigid
            // transform. Connected roads and alignment tools have other rules.
            bool RigidChild(Member row) => motion is MoveMotionTransform && row.Role == "child" &&
                row.Identity is "Prop" or "Decal" or "Plant" or "Surface" && row.Related is { } parent &&
                primary.Any(p => p.Identity is "Prop" or "Building" && Resolve(p.Ref) == Resolve(parent));
            bool changed = false;
            foreach (var row in plan.Rows)
            {
                if (row.Origin is not { } old || row.Role == "connected") continue;
                var start = Position(old);
                var next = center + delta + math.mul(rotation, start - center);
                double? heading = old.Heading + degrees;
                if (motion is MoveMotionTerrainHeight)
                    next.y = (float)Method(tool, "GetTerrainHeight").Invoke(tool, new object[] { start })!;
                else if (motion is MoveMotionObjectHeight) next.y = (float)target!.Y;
                else if (motion is MoveMotionRotateInPlace) heading = Direction(start);
                if (!Owned(next)) plan.Block("MOVE_DESTINATION_NOT_OWNED");
                if (row.Role != "selected" && !RigidChild(row)) continue;
                if (row.Identity is "Segment" or "NetLane" &&
                    Entities.TryGetComponent<Curve>(Resolve(row.Ref), out var road) &&
                    (!Owned(road.m_Bezier.b + delta) || !Owned(road.m_Bezier.c + delta)))
                    plan.Block("MOVE_DESTINATION_NOT_OWNED");
                row.Predicted = Pose(next, heading is double y ? ((y % 360) + 360) % 360 : null);
                Write(writer, row.Predicted);
                if (row.Role == "selected" && !SamePose(old, row.Predicted)) changed = true;
            }
            if (!changed) plan.Block("MOVE_NO_CHANGE");
            writer.Write(plan.Reason ?? "");
            plan.Digest = Digest(data);
            return plan;
        }

        private static bool SameHeading(double a, double b) => Math.Abs(Math.IEEERemainder(a - b, 360)) < 0.01;
        private static bool SamePosition(float3 a, float3 b) => math.distancesq(a, b) < 0.000001f;
        private static bool SamePose(MovePose a, MovePose b) =>
            SamePosition(Position(a), Position(b)) &&
            (a.Heading == null ? b.Heading == null : b.Heading != null && SameHeading(a.Heading.Value, b.Heading.Value));
    }
}
