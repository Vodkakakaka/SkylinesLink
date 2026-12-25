using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeMove
    {
        private bool Live(Entity e) => NativeEntityRead.Published(Entities, e);
        private bool Owned(float3 p) => math.all(math.isfinite(p)) && NativeBuildingPlacement.ReadTile(world, p.xz).State == "owned";
        private Entity Prefab(Entity e) => Entities.TryGetComponent<PrefabRef>(e, out var item) ? item.m_Prefab : Entity.Null;
        private object Identity(Entity e) => identity.Invoke(null, new object[] { Entities, e })!;
        private object Definition(Entity e) => Activator.CreateInstance(definition, Identity(e), e, false)!;
        private object Mask() => Method(filters, "GetMask").Invoke(filters, null)!;
        private static MovePose Pose(float3 position, double? angle = null) => new() {
            X = position.x, Y = position.y, Z = position.z, Heading = angle,
        };
        private static float3 Position(MovePose pose) => new((float)pose.X, (float)pose.Y, (float)pose.Z);
        private static MovePose Rotation(float3 position, quaternion rotation)
        {
            UnityEngine.Quaternion q = rotation;
            return Pose(position, q.eulerAngles.y);
        }

        private MovePose? Location(Entity id)
        {
            var em = Entities;
            if (em.TryGetComponent<Game.Objects.Transform>(id, out var pose)) return Rotation(pose.m_Position, pose.m_Rotation);
            if (em.TryGetComponent<Node>(id, out var node)) return Rotation(node.m_Position, node.m_Rotation);
            // Move It edits the inner controls of a segment, leaving its endpoints connected.
            if (em.TryGetComponent<Curve>(id, out var curve)) return Pose((curve.m_Bezier.b + curve.m_Bezier.c) * 0.5f);
            if (em.TryGetBuffer<Game.Areas.Node>(id, true, out var points) && points.Length > 0)
            {
                var circle = TypeOf(provider, "MoveIt.QAccessor.QEntity.QEntity")
                    .GetMethod("GetSurfaceCircle", BindingFlags.NonPublic | BindingFlags.Static)
                    ?.Invoke(null, new object[] { em, id }) ?? throw new MissingMethodException();
                return Rotation(Get<float3>(circle, "position"), Get<quaternion>(circle, "rotation"));
            }
            return null;
        }

        private string? Barrier(Entity id, string kind, MovePose? pose, object? mask)
        {
            if (pose == null || !(bool)valid.Invoke(tool, new object[] { id })! || Entities.HasComponent<Game.Net.OutsideConnection>(id)
                || Entities.HasComponent<Game.Objects.OutsideConnection>(id)) return "MOVE_INVALID_OBJECT";
            string? group = kind switch {
                "Plant" => "Plants", "Prop" => "Props", "Building" => "Buildings", "Decal" => "Decals",
                "Segment" => "Segments", "NetLane" => "Netlanes", "Node" => "Nodes", "Surface" => "Surfaces", _ => null,
            };
            if (group == null) return "MOVE_UNSUPPORTED_OBJECT";
            if (mask != null && (Convert.ToInt32(mask) & EnumIndex(mask, group)) == 0) return "MOVE_FILTERED";
            return Owned(Position(pose)) ? null : "LAND_NOT_CONFIRMED";
        }

        private MoveSelectionItem Item(Entity e, Entity[] selected, object mask)
        {
            if (!Live(e)) throw new ModUnavailable("MOVE_OBJECT_CHANGED");
            var kind = Identity(e).ToString()!;
            var pose = Location(e);
            var reason = Barrier(e, kind, pose, mask);
            var prefab = Prefab(e);
            return new MoveSelectionItem {
                Ref = Ref(e), Prefab = prefab == Entity.Null ? null : Ref(prefab), Identity = kind, Pose = pose,
                Selectable = reason == null, Reason = reason, Selected = selected.Contains(e),
            };
        }

        private MoveResultSearch Search(ModScope scope, MoveQueryTopicSearch request, Entity[] selected)
        {
            var center = new float2((float)request.Center.X, (float)request.Center.Z);
            var size = (float)request.Radius;
            var mask = Mask();
            var type = TypeOf(provider, "MoveIt.Searcher.Searcher");
            using var search = (IDisposable)Activator.CreateInstance(type, Instance, null,
                new object[] { mask, false, new float3(center.x, 0, center.y) }, null)!;
            Method(search, "SearchBounds").Invoke(search, new object[] { new Bounds2(center - size, center + size), false });
            var objects = (NativeList<Entity>)Field(search, "_Entities");
            if (!objects.IsCreated || !(bool)Property(Field(search, "m_Results"), "IsCreated"))
                throw new ModUnavailable("MOVE_SEARCH_UNAVAILABLE");
            if (objects.Length > 4096) throw new ModUnavailable("MOVE_SEARCH_TOO_LARGE");
            var matches = objects.AsArray().ToArray().Where(Live).Distinct().OrderBy(e => e.Index).ToArray();
            int revision = Revision(matches.Select(Id).Prepend(mask.ToString()!).Prepend(SelectionId(selected))
                .Prepend(FormattableString.Invariant($"{request.Center.X:R}/{request.Center.Z:R}/{request.Radius:R}")));
            var page = new Window(request.Page, revision, matches.Length);
            return new MoveResultSearch {
                Kind = "search", Scope = scope, Center = request.Center, Radius = request.Radius, Total = matches.Length,
                Offset = page.Offset, Revision = revision, Next = page.Next,
                Entries = matches.Skip(page.Offset).Take(page.End - page.Offset).Select(e => Item(e, selected, mask)).ToList(),
            };
        }

        private void Select(ModEditor editor, ModCall call, MoveApplyQueryTargetSelect request)
        {
            var before = Selected();
            if (SelectionId(before) != request.Selection) throw new ModUnavailable("MOVE_SELECTION_CHANGED");
            var desired = request.Refs.Select(Resolve).OrderBy(e => e.Index).ToArray();
            if (desired.Distinct().Count() != desired.Length) throw new ModUnavailable("MOVE_DUPLICATE_OBJECT");
            if (before.SequenceEqual(desired)) { call.Finish("MOVE_SELECTION_SAME", "unchanged"); return; }
            var mask = Mask();
            var batch = Array.CreateInstance(definition, desired.Length);
            for (int i = 0; i < desired.Length; i++)
            {
                var item = Item(desired[i], before, mask);
                if (item.Reason != null) throw new ModUnavailable(item.Reason);
                batch.SetValue(Definition(desired[i]), i);
            }
            var selection = Selection;
            call.Submit(() =>
            {
                if (before.Length > 0) Call(selection, "Clear");
                if (desired.Length != 0) Call(selection, "Add", batch, false);
            });
            last = null;
            var actual = Selected();
            if (actual.Any(e => !desired.Contains(e))) throw new ModUnavailable("MOVE_SELECTION_CHANGED");
            Track(editor, actual);
            call.Finish("MOVE_SELECTION_READ", actual.SequenceEqual(desired) ? "prepared" : "partial", SelectionId(actual), actual.Length);
        }
    }
}
