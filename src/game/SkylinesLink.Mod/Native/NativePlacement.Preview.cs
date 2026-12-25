using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Colossal.Entities;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;
using Entry = SkylinesLink.Contracts.PlacementResultPreviewEntriesItem;
using Transform = Game.Objects.Transform;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativePlacement
    {
        private sealed class Plan
        {
            internal readonly List<Entry> Rows = new();
            internal readonly List<Entry> Created = new();
            internal readonly List<Entry> Children = new();
            internal string Digest = "";
            internal string? Reason;
            internal ConstructionPaymentSystem.SignedCost Payment;
            internal void Block(string reason) => Reason ??= reason;
        }

        private bool HasPreview()
        {
            using var query = ModToolPhase.Temporary(Entities);
            return !query.IsEmptyIgnoreFilter;
        }

        private string TypeOfObject(Entity id)
        {
            if (Entities.HasComponent<Game.Objects.AssetStamp>(id)) return "stamp";
            if (Entities.HasComponent<Game.Buildings.Building>(id)) return "building";
            if (Entities.HasComponent<Game.Objects.Tree>(id)) return "tree";
            if (Entities.TryGetComponent<PrefabRef>(id, out var prefab) &&
                NativePlacementAssets.IsDecal(Entities, prefab.m_Prefab)) return "decal";
            return "object";
        }

        private Plan Inspect(ObjectToolSystem tool, Entity selected, ControlPoint point, string ticket)
        {
            var data = new Plan();
            using var query = ModToolPhase.Temporary(Entities);
            if (query.CalculateEntityCount() > 8192) throw new ModUnavailable("PLACEMENT_PREVIEW_TOO_LARGE");
            using var parts = query.ToEntityArray(Allocator.Temp);
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            void Point(float3 p)
            {
                writer.Write(p.x); writer.Write(p.y); writer.Write(p.z);
                if (!math.all(math.isfinite(p)) || NativeBuildingPlacement.ReadTile(world, p.xz).State != "owned")
                    data.Block("LAND_NOT_CONFIRMED");
            }
            writer.Write(ticket);
            writer.Write(Id(selected));
            writer.Write(Id(point.m_OriginalEntity));
            Point(point.m_Position);
            writer.Write(point.m_Elevation);
            writer.Write(Angle(point.m_Rotation));
            var stamp = Entities.HasComponent<AssetStampData>(selected);
            foreach (var id in parts.ToArray().OrderBy(e => e.Index))
            {
                var temp = Entities.GetComponentData<Temp>(id);
                if (!data.Payment.TryAdd(temp)) data.Block("PLACEMENT_INVALID_COST");
                var source = temp.m_Original;
                var asset = Entities.TryGetComponent<PrefabRef>(id, out var binding) ? binding.m_Prefab : Entity.Null;
                var owner = Entities.TryGetComponent<Owner>(id, out var parent) ? parent.m_Owner : Entity.Null;
                var row = new Entry {
                    Ref = Ref(id), Prefab = Optional(asset), Original = Optional(source), Owner = Optional(owner),
                    Type = "other", Flags = temp.m_Flags.ToString(), Cost = temp.m_Cost, Geometry = new(),
                    Error = Entities.HasComponent<Game.Tools.Error>(id),
                };
                writer.Write(Id(id)); writer.Write(Id(asset)); writer.Write(Id(source)); writer.Write(Id(owner));
                writer.Write((uint)temp.m_Flags); writer.Write(temp.m_Cost); writer.Write(temp.m_Value);
                writer.Write(row.Error);
                if (row.Error) data.Block("PLACEMENT_TOOL_ERROR");
                if (source != Entity.Null)
                {
                    if (!NativeEntityRead.Published(Entities, source)) data.Block("PLACEMENT_ORIGINAL_CHANGED");
                    if ((temp.m_Flags & (TempFlags.Delete | TempFlags.Replace | TempFlags.Upgrade)) != 0 &&
                        !Entities.HasComponent<Game.Objects.Tree>(source)) data.Block("PLACEMENT_PROTECTED_OBJECT");
                    if (Entities.TryGetComponent<PrefabRef>(source, out var old)) writer.Write(Id(old.m_Prefab));
                }
                bool created = source == Entity.Null && (temp.m_Flags & (TempFlags.Create | TempFlags.Delete)) == TempFlags.Create;
                if (Entities.TryGetComponent<Edge>(id, out var edge))
                {
                    if (!Entities.TryGetComponent<Game.Net.Curve>(id, out var curve))
                        throw new ModUnavailable("PLACEMENT_EDGE_INCOMPLETE");
                    row.Type = "edge";
                    row.Start = Ref(edge.m_Start); row.End = Ref(edge.m_End);
                    writer.Write(Id(edge.m_Start)); writer.Write(Id(edge.m_End));
                    var b = curve.m_Bezier;
                    row.Geometry = Curve(b);
                    Point(b.a); Point(b.b); Point(b.c); Point(b.d);
                    if (created && stamp) data.Created.Add(row);
                }
                else if (Entities.TryGetComponent<Node>(id, out var node))
                {
                    row.Type = "node";
                    row.Geometry.Add(Vector(node.m_Position));
                    Point(node.m_Position);
                }
                else if (Entities.TryGetComponent<Transform>(id, out var transform))
                {
                    row.Type = TypeOfObject(id);
                    row.Geometry.Add(Vector(transform.m_Position));
                    row.Heading = Angle(transform.m_Rotation);
                    Point(transform.m_Position);
                    var rotation = transform.m_Rotation.value;
                    writer.Write(rotation.x); writer.Write(rotation.y); writer.Write(rotation.z); writer.Write(rotation.w);
                    if (created && !stamp && owner == Entity.Null)
                    {
                        if (asset == selected || MatchesVariant(selected, asset)) data.Created.Add(row);
                        else data.Block("PLACEMENT_UNEXPECTED_OBJECT");
                    }
                }
                else if (Entities.HasComponent<Lane>(id)) row.Type = "lane";
                else if (Entities.HasComponent<Game.Areas.Area>(id))
                {
                    row.Type = "area";
                    if (!stamp && Entities.TryGetBuffer<Game.Areas.Node>(id, true, out var polygon))
                    {
                        writer.Write(polygon.Length);
                        foreach (var vertex in polygon) Point(vertex.m_Position);
                    }
                }
                if (created && !stamp && (row.Type == "area" || row.Heading.HasValue && owner != Entity.Null))
                {
                    if (owner == Entity.Null || asset == Entity.Null) data.Block("PLACEMENT_UNEXPECTED_OBJECT");
                    else data.Children.Add(row);
                }
                writer.Write(row.Type);
                data.Rows.Add(row);
            }
            if (data.Created.Count == 0) data.Block("PLACEMENT_EMPTY_PREVIEW");
            else if (!stamp && (data.Created.Count != 1 ||
                !SameTarget(data.Created[0], point))) data.Reason = "PLACEMENT_TARGET_MISMATCH";
            else if (!stamp && data.Children.Count != 0 && !AllOwned(data)) data.Block("PLACEMENT_UNEXPECTED_OBJECT");
            if (!Allowed(tool)) data.Block("PLACEMENT_TOOL_REFUSED");
            if (world.GetExistingSystemManaged<CitySystem>() is not { } city ||
                !Entities.TryGetComponent<PlayerMoney>(city.City, out var balance) ||
                balance.m_Unlimited || balance.money < data.Payment.Debits) data.Block("PLACEMENT_BUDGET_UNAVAILABLE");
            data.Digest = Digest(bytes);
            return data;
        }

        private bool MatchesVariant(Entity selected, Entity asset)
        {
            if (!Entities.TryGetBuffer<PlaceholderObjectElement>(selected, true, out var variants)) return false;
            foreach (var variant in variants)
                if (variant.m_Object == asset)
                    return NativePlacementAssets.TryGetRegistered(Entities, prefabs, asset, out var prefab) && prefab != null &&
                        !Entities.HasEnabledComponent<Locked>(asset) &&
                        NativePlacementAssets.ContentAvailable(Entities, prefabs, asset, prefab) == true &&
                        NativePlacementAssets.PlaceableKind(Entities, asset, prefab, false) is "object" or "decal" &&
                        Entities.TryGetComponent<PlaceableObjectData>(asset, out var place) &&
                        NativePlacementSurface.SupportsObjectGround(Entities, asset, place);
            return false;
        }

        private static bool AllOwned(Plan plan)
        {
            var byOwner = plan.Children.ToLookup(row => Resolve(row.Owner!));
            var parents = new Queue<Entity>();
            parents.Enqueue(Resolve(plan.Created[0].Ref));
            int found = 0;
            while (parents.Count > 0)
                foreach (var child in byOwner[parents.Dequeue()])
                {
                    parents.Enqueue(Resolve(child.Ref));
                    found++;
                }
            return found == plan.Children.Count;
        }

        private static bool SameTarget(Entry row, ControlPoint point)
        {
            var position = row.Geometry[0];
            var delta = row.Heading!.Value - Angle(point.m_Rotation);
            return math.distancesq(new float2((float)position.X, (float)position.Z), point.m_Position.xz) <= 0.0001f &&
                Math.Abs(Math.IEEERemainder(delta, 360.0)) < 0.01;
        }

        private PlacementResultPreview Preview(ModScope scope, PlacementQueryTopicPreview t)
        {
            var (tool, selected) = RequireTool();
            var point = Phase?.Target(tool) ?? throw new ModUnavailable("PLACEMENT_TARGET_REQUIRED");
            var data = Inspect(tool, selected, point, t.Selection);
            var revision = Revision(new[] { data.Digest, data.Reason ?? "" });
            var page = new Window(t.Page, revision, data.Rows.Count);
            var rows = data.Rows.GetRange(page.Offset, page.End - page.Offset);
            foreach (var row in rows)
                if (row.Prefab != null &&
                    NativePlacementAssets.TryGetRegistered(Entities, prefabs, Resolve(row.Prefab), out var asset) && asset != null)
                {
                    row.Name = AssetName(asset);
                    if (asset is NotificationIconPrefab) row.Type = "notification";
                }
            return new PlacementResultPreview {
                Kind = "preview", Scope = scope, Selection = t.Selection, Prefab = Ref(selected), Target = TransformOf(point),
                Reason = data.Reason, Ready = data.Reason == null, Digest = data.Digest,
                Cost = data.Payment.Debits, Refund = data.Payment.Debits - data.Payment.Net,
                Total = data.Rows.Count, Revision = revision, Offset = page.Offset, Next = page.Next,
                Entries = rows,
            };
        }

        private void Commit(ModToolPhase phase, ModCall call, ObjectToolSystem tool, NativeList<ControlPoint> points,
            Entity selected, PlacementApplyQueryTargetApply request)
        {
            var point = phase.Target(tool) ?? throw new ModUnavailable("PLACEMENT_TARGET_REQUIRED");
            var data = Inspect(tool, selected, point, request.Selection);
            if (data.Digest != request.Digest) throw new ModUnavailable("PREVIEW_CHANGED");
            if (data.Reason != null) throw new ModUnavailable(data.Reason);
            if (data.Payment.Debits > request.MaxCost) throw new ModUnavailable("ESTIMATE_EXCEEDS_LIMIT");
            var apply = Handler("Apply");
            call.Submit(() =>
            {
                phase.ClearTarget();
                points.Clear();
                points.Add(point);
                ((JobHandle)apply.Invoke(tool, new object[] { default(JobHandle), true })!).Complete();
                if (tool.applyMode != ApplyMode.Apply) throw new ModUnavailable("PLACEMENT_TOOL_REFUSED");
            });
            int observations = 0;
            call.Follow(10, () =>
            {
                int matched = data.Created.Count(Published);
                if (matched == data.Created.Count && ChildrenPublished(data))
                    call.Finish("PLACEMENT_CONFIRMED", "changed", Id(Resolve(data.Created[0].Ref)), matched);
                else if (++observations >= 12) call.Finish("PLACEMENT_NOT_CONFIRMED",
                    matched == 0 ? "requested" : "partial", data.Digest, matched);
            });
        }

        private bool ChildrenPublished(Plan plan)
        {
            if (plan.Children.Count == 0) return true;
            if (!plan.Children.All(Published)) return false;
            // Check both sides of the relation without rescanning the same
            // owner's buffers for every lamp, tree, bench or surface.
            foreach (var group in plan.Children.GroupBy(child => Resolve(child.Owner!)))
            {
                var missing = new HashSet<Entity>(group.Select(row => Resolve(row.Ref)));
                if (Entities.TryGetBuffer<Game.Objects.SubObject>(group.Key, true, out var objects))
                    foreach (var item in objects) missing.Remove(item.m_SubObject);
                if (Entities.TryGetBuffer<Game.Areas.SubArea>(group.Key, true, out var areas))
                    foreach (var item in areas) missing.Remove(item.m_Area);
                if (missing.Count != 0) return false;
            }
            return true;
        }

        private bool Published(Entry row)
        {
            var id = Resolve(row.Ref);
            if (!NativeEntityRead.Published(Entities, id) || Entities.HasComponent<Updated>(id) ||
                row.Prefab == null || !Entities.TryGetComponent<PrefabRef>(id, out var binding) ||
                binding.m_Prefab != Resolve(row.Prefab)) return false;
            static bool Same(ModVector p, float3 v) => math.distancesq(v, new float3((float)p.X, (float)p.Y, (float)p.Z)) < 0.0001f;
            var parent = Entities.TryGetComponent<Owner>(id, out var owner) ? owner.m_Owner : Entity.Null;
            if (parent != (row.Owner == null ? Entity.Null : Resolve(row.Owner))) return false;
            if (row.Type == "area") return parent != Entity.Null && Entities.HasComponent<Game.Areas.Area>(id);
            if (row.Type != "edge")
                return Entities.TryGetComponent<Transform>(id, out var pose) && Same(row.Geometry[0], pose.m_Position) &&
                    Math.Abs(Math.IEEERemainder(Angle(pose.m_Rotation) - row.Heading!.Value, 360.0)) < 0.01;
            if (!Entities.TryGetComponent<Edge>(id, out var edge) || !NativeEntityRead.Published(Entities, edge.m_Start) ||
                !NativeEntityRead.Published(Entities, edge.m_End) || !Entities.TryGetComponent<Game.Net.Curve>(id, out var curve))
                return false;
            var b = curve.m_Bezier;
            return Same(row.Geometry[0], b.a) && Same(row.Geometry[1], b.b) &&
                Same(row.Geometry[2], b.c) && Same(row.Geometry[3], b.d);
        }
    }
}
