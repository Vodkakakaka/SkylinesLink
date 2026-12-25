using System;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeNetworks
    {
        private ModToolPhase? Phase => world.GetExistingSystemManaged<ModToolPhase>();
        private ControlPoint? Pinned => Phase?.Target(Tool);
        private NativeReference<Entity> Hovered => (NativeReference<Entity>)Field("m_LastHoveredEntity").GetValue(Tool)!;

        private Edge Road(Entity id)
        {
            var em = world.EntityManager;
            if (!NativeEntityRead.Published(em, id) || !em.HasComponent<Road>(id) ||
                em.HasComponent<Game.Common.Owner>(id) || !em.HasComponent<PrefabRef>(id) ||
                !em.HasComponent<Curve>(id) || !em.TryGetComponent<Edge>(id, out var road) || road.m_Start == road.m_End)
                throw new ModUnavailable("ROAD_EDGE_UNAVAILABLE");
            ModEditor.RequireRoadNode(world, road.m_Start);
            ModEditor.RequireRoadNode(world, road.m_End);
            return road;
        }

        private void CheckTarget(Entity target)
        {
            if (!NodeMode || !Eligible(target)) throw new ModUnavailable("NETWORK_TARGET_INELIGIBLE");
            if (Mode == "AddNode") { Road(target); return; }
            var em = world.EntityManager;
            ModEditor.RequireRoadNode(world, target);
            if (em.HasComponent<TrafficLights>(target) ||
                !em.TryGetBuffer<ConnectedEdge>(target, true, out var edges) || edges.Length != 2)
                throw new ModUnavailable("NETWORK_MERGE_REQUIRES_TWO_EDGES");
            var a = edges[0].m_Edge;
            var b = edges[1].m_Edge;
            var first = Road(a);
            var second = Road(b);
            Entity Other(Edge e) => e.m_Start == target ? e.m_End :
                e.m_End == target ? e.m_Start : throw new ModUnavailable("NETWORK_SELECTION_CHANGED");
            if (Other(first) == Other(second) ||
                em.GetComponentData<PrefabRef>(a).m_Prefab != em.GetComponentData<PrefabRef>(b).m_Prefab ||
                em.TryGetComponent<Upgraded>(a, out var x) != em.TryGetComponent<Upgraded>(b, out var y) ||
                !x.m_Flags.Equals(y.m_Flags))
                throw new ModUnavailable("NETWORK_EDGES_INCOMPATIBLE");
        }

        private void Split(ModCall call, ModEditor editor, Entity edge, float fraction)
        {
            if (Mode != "AddNode") throw new ModUnavailable("NETWORK_MODE_REQUIRES_DIFFERENT_TARGET");
            CheckTarget(edge);
            var p = MathUtils.Position(world.EntityManager.GetComponentData<Curve>(edge).m_Bezier, fraction);
            var cp = new ControlPoint { m_OriginalEntity = edge, m_Position = p, m_HitPosition = p, m_CurvePosition = fraction };
            cp = (ControlPoint)Handler("SnapControlPoint").Invoke(Tool, new object[] { cp, default(JobHandle) })!;
            cp.m_Position = cp.m_HitPosition;
            if (!math.all(math.isfinite(cp.m_Position)) || !(cp.m_CurvePosition > 0 && cp.m_CurvePosition < 1) ||
                NativeBuildingPlacement.ReadTile(world, cp.m_Position.xz).State != "owned")
                throw new ModUnavailable("NETWORK_SNAP_UNAVAILABLE");
            Pin(call, editor, cp);
        }

        private void Merge(ModCall call, ModEditor editor, Entity node)
        {
            if (Mode != "RemoveNode") throw new ModUnavailable("NETWORK_MODE_REQUIRES_DIFFERENT_TARGET");
            CheckTarget(node);
            var p = world.EntityManager.GetComponentData<Node>(node).m_Position;
            Pin(call, editor, new ControlPoint { m_OriginalEntity = node, m_Position = p, m_HitPosition = p });
        }

        private void Pin(ModCall call, ModEditor editor, ControlPoint point)
        {
            if (Hovered.Value != Entity.Null || Name(Tool, "Phase") != "Idle")
                throw new ModUnavailable("NETWORK_PREVIEW_ACTIVE");
            var phase = Phase ?? throw new ModUnavailable("MOD_TOOL_PHASE_UNAVAILABLE");
            var ticket = editor.Ticket(call.Scope, Tool)!;
            var hover = Hovered;
            var tool = Tool;
            var scope = call.Scope;
            call.Submit(() =>
            {
                DispatchPoint(point, false);
                phase.Hold(tool, point, () => editor.Ticket(scope, tool) == ticket &&
                    !tools.ignoreErrors && hover.Value == Entity.Null);
            });
            call.Follow(6, () =>
            {
                if (!Pinned.HasValue) throw new ModUnavailable("NETWORK_SELECTION_CHANGED");
                if (Inspect().Parts.Count != 0)
                    call.Finish("NETWORK_TARGET_SELECTED", "prepared", Id(point.m_OriginalEntity));
            });
        }

        private void DispatchPoint(ControlPoint point, bool apply)
        {
            Handler("HandleHover").Invoke(Tool, new object[] { point });
            if (Mode == "RemoveNode")
            {
                var hover = Hovered;
                hover.Value = point.m_OriginalEntity;
            }
            if (apply)
                Handler("HandleApply").Invoke(Tool, Mode == "AddNode" ? new object[] { point.m_OriginalEntity } : null);
            else Field("m_UpdateNeeded").SetValue(Tool, true);
            ((JobHandle)Handler("HandleTempEntities").Invoke(Tool, new object[] { default(JobHandle) })!).Complete();
        }
    }
}
