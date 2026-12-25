using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Colossal.Entities;
using Game;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;
using Part = SkylinesLink.Contracts.NetworksResultPreviewEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeNetworks
    {
        private sealed class Footprint
        {
            internal readonly List<Part> Parts = new();
            internal readonly Dictionary<Entity, (Entity Prefab, Curve Curve, Entity Start, Entity End)> Roads = new();
            internal readonly HashSet<Entity> Removed = new();
            internal string Digest = "";
            internal long Cost;
            internal string? Reason;
        }

        private NetworksResultPreview Preview(ModScope scope, ModPage? page)
        {
            var data = Inspect();
            var revision = Revision(new[] { data.Digest });
            var window = new Window(page, revision, data.Parts.Count);
            return new NetworksResultPreview
            {
                Kind = "preview", Scope = scope, Cost = data.Cost, Ready = data.Reason == null,
                Reason = data.Reason, Digest = data.Digest,
                Total = data.Parts.Count, Offset = window.Offset, Revision = revision, Next = window.Next,
                Entries = data.Parts.GetRange(window.Offset, window.End - window.Offset),
            };
        }

        // Snapshot only on explicit preview/commit. Bind the approval to the
        // actual curve coordinates, originals, costs, tool mode and parameters.
        private Footprint Inspect()
        {
            var entities = world.EntityManager;
            using var query = ModToolPhase.Temporary(entities);
            if (query.CalculateEntityCount() > 4096) throw new ModUnavailable("NETWORK_PREVIEW_TOO_LARGE");
            using var parts = query.ToEntityArray(Allocator.Temp);
            var data = new Footprint {
                Reason = Ready ? null : Anarchy ? "NORMAL_COLLISIONS_REQUIRED" :
                    WrongTemplate ? "NETWORK_TEMPLATE_MISMATCH" :
                    !Allowed ? "NETWORK_TOOL_ERROR" : "NETWORK_SELECTION_NOT_READY",
            };
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write(Mode!);
            bool shape = RoadShape;
            foreach (var entity in Selected) writer.Write(Id(entity));
            foreach (var cp in Positions())
            {
                writer.Write(Id(cp.m_OriginalEntity));
                writer.Write(cp.m_CurvePosition);
                WritePoint(cp.m_Position);
            }
            foreach (var p in Parameters)
            {
                writer.Write(Get<string>(p, "Key"));
                writer.Write(Call(p, "SerializeValue") as string ?? "");
            }
            void WritePoint(float3 point)
            {
                writer.Write(point.x);
                writer.Write(point.y);
                writer.Write(point.z);
                if (!math.all(math.isfinite(point))) data.Reason ??= "NETWORK_INVALID_GEOMETRY";
                else if (data.Reason == null && NativeBuildingPlacement.ReadTile(world, point.xz).State != "owned")
                    data.Reason = "NETWORK_OUTSIDE_AREA";
            }
            Entity Endpoint(Entity node) => entities.TryGetComponent<Temp>(node, out var temp) &&
                temp.m_Original != Entity.Null && (temp.m_Flags & TempFlags.Replace) == 0 ? temp.m_Original : node;
            // The game has already priced native tool members. Summing construction
            // prices again also charges for unchanged neighboring edges.
            var costs = new ConstructionPaymentSystem.SignedCost();
            var owners = new HashSet<Entity>();
            var removedObjects = new List<(Part Row, Entity Source)>();
            bool network = false;
            static NetworksResultPreviewEntriesItemGeometryItem Vertex(float3 p) =>
                new() { X = p.x, Y = p.y, Z = p.z };
            foreach (var entity in parts.ToArray().OrderBy(e => e.Index))
            {
                var temp = entities.GetComponentData<Temp>(entity);
                if (!costs.TryAdd(temp)) data.Reason ??= "NETWORK_COST_UNAVAILABLE";
                if (temp.m_Flags == 0 && temp.m_Cost == 0 && !entities.HasComponent<Edge>(entity) &&
                    !entities.HasComponent<Node>(entity)) continue;
                var source = temp.m_Original;
                var prefab = entities.TryGetComponent<PrefabRef>(entity, out var asset) ? asset.m_Prefab : Entity.Null;
                var part = new Part
                {
                    Ref = Ref(entity), Original = source == Entity.Null ? null : Ref(source),
                    Prefab = prefab == Entity.Null ? null : Ref(prefab), Cost = temp.m_Cost, Type = "other",
                    Flags = temp.m_Flags.ToString(),
                    Geometry = new List<NetworksResultPreviewEntriesItemGeometryItem>(),
                };
                writer.Write(Id(entity));
                writer.Write(Id(source));
                writer.Write(Id(prefab));
                writer.Write(part.Flags);
                writer.Write(temp.m_Cost);
                writer.Write(temp.m_Value);
                var removing = (temp.m_Flags & TempFlags.Delete) != 0;
                bool replace = (temp.m_Flags & TempFlags.Replace) != 0;
                if (source != Entity.Null && !NativeEntityRead.Published(entities, source))
                    data.Reason ??= "NETWORK_ORIGINAL_CHANGED";
                if ((removing || replace) && source != Entity.Null) data.Removed.Add(source);
                if (entities.TryGetComponent<Edge>(entity, out var edge) && entities.TryGetComponent<Curve>(entity, out var curve))
                {
                    network = true;
                    part.Type = "edge";
                    part.Geometry.Add(Vertex(curve.m_Bezier.a));
                    part.Geometry.Add(Vertex(curve.m_Bezier.b));
                    part.Geometry.Add(Vertex(curve.m_Bezier.c));
                    part.Geometry.Add(Vertex(curve.m_Bezier.d));
                    writer.Write(Id(edge.m_Start));
                    writer.Write(Id(edge.m_End));
                    WritePoint(curve.m_Bezier.a); WritePoint(curve.m_Bezier.b);
                    WritePoint(curve.m_Bezier.c); WritePoint(curve.m_Bezier.d);
                    if (source != Entity.Null && entities.TryGetComponent<Curve>(source, out var old))
                    {
                        if (!removing && !replace && !old.m_Bezier.Equals(curve.m_Bezier))
                        {
                            // The shape tool previews against temporary copies of
                            // the nodes, then updates the original edges in place.
                            var start = Endpoint(edge.m_Start);
                            var end = Endpoint(edge.m_End);
                            if (shape && entities.TryGetComponent<Edge>(source, out var original))
                            {
                                start = original.m_Start;
                                end = original.m_End;
                            }
                            writer.Write(Id(start));
                            writer.Write(Id(end));
                            data.Roads[source] = (prefab, curve, start, end);
                        }
                        WritePoint(old.m_Bezier.a); WritePoint(old.m_Bezier.b);
                        WritePoint(old.m_Bezier.c); WritePoint(old.m_Bezier.d);
                    }
                    if (!removing && (source == Entity.Null || replace))
                        data.Roads[entity] = (prefab, curve, Endpoint(edge.m_Start), Endpoint(edge.m_End));
                }
                else if (entities.TryGetComponent<Node>(entity, out var node))
                {
                    part.Type = "node";
                    part.Geometry.Add(Vertex(node.m_Position));
                    WritePoint(node.m_Position);
                }
                if (part.Type != "other")
                {
                    if (source != Entity.Null) owners.Add(source);
                }
                else if (removing)
                {
                    // Without an original the game discards only a temporary object.
                    if (source == Entity.Null) part.Type = "discard";
                    else removedObjects.Add((part, source));
                }
                writer.Write(part.Type);
                data.Parts.Add(part);
            }
            foreach (var (row, source) in removedObjects)
            {
                if (entities.TryGetComponent<Owner>(source, out var parent) && owners.Contains(parent.m_Owner))
                {
                    // A merge replaces the old edges' lanes. Check both directions
                    // of membership before treating a deletion as a network change.
                    var owner = parent.m_Owner;
                    if (entities.HasComponent<Lane>(source) &&
                        entities.TryGetBuffer<Game.Net.SubLane>(owner, true, out var lanes))
                    {
                        foreach (var lane in lanes)
                            if (lane.m_SubLane == source) { row.Type = "networkLane"; break; }
                    }
                    else if (entities.HasComponent<Game.Objects.Static>(source) &&
                        !entities.HasComponent<Game.Buildings.Building>(source) &&
                        !entities.HasComponent<Game.Buildings.ServiceUpgrade>(source) &&
                        entities.TryGetBuffer<Game.Objects.SubObject>(owner, true, out var objects))
                    {
                        foreach (var item in objects)
                            if (item.m_SubObject == source) { row.Type = "networkObject"; break; }
                    }
                    writer.Write(Id(parent.m_Owner));
                }
                if (row.Type == "other")
                {
                    row.Type = "protected";
                    data.Reason ??= "NETWORK_PROTECTED_OBJECT";
                }
                writer.Write(row.Type);
            }
            data.Cost = costs.Debits;
            data.Digest = Digest(bytes);
            if (!network) data.Reason ??= "NETWORK_PREVIEW_EMPTY";
            else if (data.Roads.Count == 0 && data.Removed.Count == 0) data.Reason ??= "NETWORK_NO_CHANGE";
            if (world.GetExistingSystemManaged<CitySystem>() is not { } city ||
                !entities.TryGetComponent<PlayerMoney>(city.City, out var balance) || balance.m_Unlimited)
                data.Reason ??= "NETWORK_BALANCE_UNAVAILABLE";
            else if (balance.money < data.Cost) data.Reason ??= "INSUFFICIENT_FUNDS";
            return data;
        }

        private void Commit(ModCall call, ModEditor editor, NetworksApplyQueryTargetApply request)
        {
            var data = Inspect();
            if (data.Digest != request.Digest) throw new ModUnavailable("PREVIEW_CHANGED");
            if (data.Reason != null) throw new ModUnavailable(data.Reason);
            if (data.Cost > request.MaxCost) throw new ModUnavailable("ESTIMATE_EXCEEDS_LIMIT");
            // Parallel immediately previews another copy on the same path.
            // The other tools clear their selection after an apply.
            bool retain = Mode == "Parallel";
            var before = Selected;
            var remaining = retain ? before : Array.Empty<Entity>();
            if (NodeMode)
            {
                if (Pinned is not { } point) throw new ModUnavailable("NETWORK_SELECTION_CHANGED");
                CheckTarget(point.m_OriginalEntity);
                call.Submit(() =>
                {
                    Phase!.ClearTarget();
                    DispatchPoint(point, true);
                });
            }
            else call.Submit(Trigger<Action>("REQUEST_APPLY"));
            editor.Track(() => Selected.SequenceEqual(before) || !retain && Selected.Length == 0);
            int samples = 0;
            call.Follow(30, () =>
            {
                if (!ReferenceEquals(tools.activeTool, Tool)) throw new ModUnavailable("MOD_TOOL_CHANGED");
                if (Name(Tool, "Phase") != (retain ? "Ready" : "Idle") || ++samples < 3) return;
                if (samples == 3) editor.Track(() => Selected.SequenceEqual(remaining) && Positions().Length == 0);
                var em = world.EntityManager;
                // A successful request or a single changed neighbor does not prove a
                // multi-edge operation. Check the exact promoted and updated curves.
                if (data.Roads.Count != 0 && data.Roads.All(pair => NativeEntityRead.Published(em, pair.Key) &&
                    em.TryGetComponent<Edge>(pair.Key, out var edge) &&
                    edge.m_Start == pair.Value.Start && edge.m_End == pair.Value.End &&
                    NativeEntityRead.Linked(em, edge.m_Start, pair.Key) && NativeEntityRead.Linked(em, edge.m_End, pair.Key) &&
                    em.TryGetComponent<PrefabRef>(pair.Key, out var asset) && asset.m_Prefab == pair.Value.Prefab &&
                    em.TryGetComponent<Curve>(pair.Key, out var after) && pair.Value.Curve.m_Bezier.Equals(after.m_Bezier)) &&
                    data.Removed.All(id => !NativeEntityRead.Published(em, id)))
                    call.Finish("NETWORK_CURVES_CHANGED", "changed", data.Digest, data.Roads.Count);
                else if (samples >= 8) call.Finish("NETWORK_APPLY_REQUESTED", "requested", data.Digest);
            });
        }
    }
}
