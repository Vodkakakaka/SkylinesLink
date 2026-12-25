using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;
using ImpactRow = SkylinesLink.Contracts.BuilderResultImpactEntriesItem;
using SubBlock = Game.Zones.SubBlock;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeBuilder
    {
        private sealed class Plan
        {
            internal readonly List<ImpactRow> Rows = new();
            internal int Instances, Refresh;
            internal string? Reason;
            internal string Digest = "";
            internal void Block(string reason) => Reason ??= reason;
        }

        private bool Busy => Get<bool>(builder, "IsDragging") ||
            ((ICollection)Field(builder, "_updatedRoadPrefabsQueue")).Count != 0;
        private bool Owned(float3 p) => math.all(math.isfinite(p)) && NativeBuildingPlacement.ReadTile(world, p.xz).State == "owned";

        private Plan Capture(string ticket)
        {
            var (config, prefab, _, _) = Inspect(source);
            if (initialPrefab != prefab || Identity(config) != original) throw new ModUnavailable("BUILDER_SOURCE_CHANGED");
            var plan = new Plan { Reason = Describe(draft).Reason };
            if (Busy) plan.Block("BUILDER_REFRESH_PENDING");
            if (!Normal) plan.Block("BUILDER_NORMAL_TOOL_REQUIRED");
            var updater = SystemOf(world, provider, "RoadBuilder.Systems.RoadBuilderPrefabUpdateSystem");
            // This provider marks every tracked custom edge Updated, even when
            // creating an unused template. Only matching roads change design.
            plan.Refresh = ((EntityQuery)Field(updater, "prefabRefQuery")).CalculateEntityCount();
            var direct = new HashSet<Entity>();
            if (mode == "derive") direct.Add(source);
            else if (mode == "editTemplate")
            {
                // Count by the actual prefab binding, including any instances
                // whose provider tag went missing after an external edit.
                using var query = Entities.CreateEntityQuery(ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<PrefabRef>());
                using var roads = query.ToEntityArray(Allocator.Temp);
                using var bindings = query.ToComponentDataArray<PrefabRef>(Allocator.Temp);
                for (int i = 0; i < roads.Length; i++)
                    if (bindings[i].m_Prefab == prefab && NativeEntityRead.Published(Entities, roads[i])) direct.Add(roads[i]);
                var tracked = (EntityQuery)Field(updater, "prefabRefQuery");
                if (direct.Any(id => !tracked.Matches(id))) plan.Block("BUILDER_INSTANCE_UNTRACKED");
            }
            plan.Instances = direct.Count;
            var ends = new HashSet<Entity>();
            var adjacent = new HashSet<Entity>();
            foreach (var id in direct)
            {
                var edge = Entities.GetComponentData<Edge>(id);
                ends.Add(edge.m_Start);
                ends.Add(edge.m_End);
                if (edge.m_Start == edge.m_End) plan.Block("BUILDER_INVALID_EDGE");
            }
            foreach (var end in ends)
            {
                if (!Entities.TryGetBuffer<ConnectedEdge>(end, true, out var links))
                    throw new ModUnavailable("BUILDER_JUNCTION_UNAVAILABLE");
                foreach (var link in links) if (!direct.Contains(link.m_Edge)) adjacent.Add(link.m_Edge);
            }

            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            writer.Write(ticket);
            writer.Write(version);
            writer.Write(original);
            writer.Write(mode);
            writer.Write(Id(source));
            writer.Write(Id(prefab));
            writer.Write(plan.Refresh);
            foreach (var id in direct.OrderBy(e => e.Index)) Record(plan, writer, id, "direct");
            foreach (var id in ends.OrderBy(e => e.Index)) Record(plan, writer, id, "endpoint");
            foreach (var id in adjacent.OrderBy(e => e.Index)) Record(plan, writer, id, "adjacent");
            plan.Digest = Digest(data);
            return plan;
        }

        private void Record(Plan plan, BinaryWriter writer, Entity id, string role)
        {
            if (!NativeEntityRead.Published(Entities, id) || !Entities.TryGetComponent<PrefabRef>(id, out var binding))
                throw new ModUnavailable("BUILDER_NETWORK_CHANGED");
            if (Entities.HasComponent<Updated>(id)) plan.Block("BUILDER_REFRESH_PENDING");
            if (role != "adjacent" && (Entities.HasComponent<Owner>(id) || Entities.HasComponent<Game.Net.OutsideConnection>(id)))
                plan.Block("BUILDER_PROTECTED_NETWORK");
            var row = new ImpactRow { Ref = Ref(id), Role = role, Prefab = Ref(binding.m_Prefab) };
            writer.Write(role);
            writer.Write(Id(id));
            writer.Write(Id(binding.m_Prefab));
            void Point(float3 p) { writer.Write(p.x); writer.Write(p.y); writer.Write(p.z); }
            if (role == "endpoint")
            {
                if (!Entities.TryGetComponent<Node>(id, out var node)) throw new ModUnavailable("BUILDER_ENDPOINT_UNAVAILABLE");
                Point(node.m_Position);
                if (!Owned(node.m_Position)) plan.Block("BUILDER_LAND_REQUIRED");
            }
            else
            {
                if (!Entities.TryGetComponent<Edge>(id, out var edge) || !Entities.TryGetComponent<Curve>(id, out var curve))
                    throw new ModUnavailable("BUILDER_EDGE_UNAVAILABLE");
                row.Start = Ref(edge.m_Start);
                row.End = Ref(edge.m_End);
                writer.Write(Id(edge.m_Start));
                writer.Write(Id(edge.m_End));
                var b = curve.m_Bezier;
                Point(b.a); Point(b.b); Point(b.c); Point(b.d);
                if (role == "direct" && (!Owned(b.a) || !Owned(b.b) || !Owned(b.c) || !Owned(b.d)))
                    plan.Block("BUILDER_LAND_REQUIRED");
                if (Entities.TryGetComponent<Composition>(id, out var composition) &&
                    Entities.TryGetComponent<NetCompositionData>(composition.m_Edge, out var current))
                {
                    row.Width = current.m_Width;
                    writer.Write(Id(composition.m_Edge));
                    writer.Write(current.m_Width);
                }
                else if (role == "direct") plan.Block("BUILDER_COMPOSITION_UNAVAILABLE");
            }
            if (Entities.TryGetBuffer<Game.Net.SubLane>(id, true, out var lanes))
            {
                row.Lanes = lanes.Length;
                foreach (var lane in lanes) writer.Write(Id(lane.m_SubLane));
            }
            if (Entities.TryGetBuffer<SubBlock>(id, true, out var blocks))
            {
                row.Blocks = blocks.Length;
                foreach (var block in blocks) writer.Write(Id(block.m_SubBlock));
            }
            writer.Write(row.Lanes);
            writer.Write(row.Blocks);
            plan.Rows.Add(row);
        }

        private BuilderResultImpact Impact(ModScope scope, string ticket, ModPage? cursor)
        {
            var plan = Capture(ticket);
            var revision = Revision(new[] { plan.Digest, plan.Reason ?? "" });
            var page = new Window(cursor, revision, plan.Rows.Count);
            return new BuilderResultImpact {
                Kind = "impact", Scope = scope, Source = Ref(source), Mode = mode, Draft = version,
                Digest = plan.Digest, Instances = plan.Instances, Refresh = plan.Refresh,
                Ready = plan.Reason == null, Reason = plan.Reason,
                Offset = page.Offset, Total = plan.Rows.Count, Revision = revision, Next = page.Next,
                Entries = plan.Rows.GetRange(page.Offset, page.End - page.Offset),
            };
        }
    }
}
