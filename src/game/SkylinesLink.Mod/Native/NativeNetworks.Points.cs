using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Colossal.Entities;
using Game.Net;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;
using Point = SkylinesLink.Contracts.NetworksResultPointsEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeNetworks
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private FieldInfo Field(string name) => Tool.GetType().GetField(name, Private)
            ?? throw new ModUnavailable("NETWORK_HANDLER_UNAVAILABLE");

        private ControlPoint[] Positions()
        {
            if (Mode == "Generate")
            {
                var values = (NativeList<ControlPoint>)Field("m_ControlPoints").GetValue(Tool)!;
                if (!values.IsCreated || values.Length > 2) throw new ModUnavailable("NETWORK_SELECTION_CHANGED");
                var result = new ControlPoint[values.Length];
                for (int i = 0; i < values.Length; i++) result[i] = values[i];
                return result;
            }
            if (NodeMode && Pinned is { } target) return new[] { target };
            if (Mode == "AddNode")
            {
                var p = (ControlPoint)Field("m_LastControlPoint").GetValue(Tool)!;
                if (p.m_OriginalEntity != Entity.Null) return new[] { p };
            }
            if (Mode == "RemoveNode")
            {
                var id = Hovered.Value;
                if (world.EntityManager.TryGetComponent<Node>(id, out var node))
                    return new[] { new ControlPoint { m_OriginalEntity = id, m_Position = node.m_Position } };
            }
            return Array.Empty<ControlPoint>();
        }

        private NetworksResultPoints ControlPoints(ModScope scope) => new()
        {
            Kind = "points", Scope = scope, Mode = Mode!,
            Entries = Positions().Select(cp => new Point {
                Ref = cp.m_OriginalEntity == Entity.Null ? null : Ref(cp.m_OriginalEntity),
                Position = new() { X = cp.m_Position.x, Y = cp.m_Position.y, Z = cp.m_Position.z },
                CurvePosition = cp.m_CurvePosition, Elevation = cp.m_Elevation,
            }).ToList(),
        };

        private ControlPoint Ground(ModPoint point)
        {
            var p = new float3((float)point.X, 0, (float)point.Z);
            if (NativeBuildingPlacement.ReadTerrain(world, p) is not { State: "sampled", Height: { } height } ||
                NativeBuildingPlacement.ReadTile(world, p.xz).State != "owned")
                throw new ModUnavailable("NETWORK_POINT_UNAVAILABLE");
            p.y = (float)height;
            var raw = new ControlPoint { m_Position = p, m_HitPosition = p };
            var prefab = (Entity)Handler("GetSnapPrefab").Invoke(Tool, null)!;
            if (prefab == Entity.Null) throw new ModUnavailable("NETWORK_ASSET_REQUIRED");
            var snaps = Get<object>(Tool, "SelectedSnaps");
            if (Convert.ToInt32(snaps) == 0) return raw;
            var elevation = (float)Handler("GetSnapElevation").Invoke(Tool, null)!;
            object[] args = { raw, snaps, prefab, elevation, default(JobHandle), default(ControlPoint), false };
            ((JobHandle)Handler("TrySnapWorld").Invoke(Tool, args)!).Complete();
            var cp = (bool)args[6] ? (ControlPoint)args[5] : raw;
            if (!math.all(math.isfinite(cp.m_Position)) ||
                NativeBuildingPlacement.ReadTile(world, cp.m_Position.xz).State != "owned" ||
                cp.m_OriginalEntity != Entity.Null && !NativeEntityRead.Published(world.EntityManager, cp.m_OriginalEntity))
                throw new ModUnavailable("NETWORK_SNAP_UNAVAILABLE");
            return cp;
        }

        private void PlacePoint(ModCall call, ModEditor editor, ModPoint point, ModPoint? previous, bool undo)
        {
            if (Mode != "Generate") throw new ModUnavailable("NETWORK_MODE_REQUIRES_DIFFERENT_TARGET");
            var before = Positions();
            var expected = undo ? point : previous;
            if (before.Length == 0 ? expected != null : expected == null ||
                before[before.Length - 1].m_Position.x != (float)expected.X ||
                before[before.Length - 1].m_Position.z != (float)expected.Z)
                throw new ModUnavailable("NETWORK_SELECTION_CHANGED");
            if (!undo && before.Length == 2) throw new ModUnavailable("NETWORK_PLACEMENT_COMPLETE");
            var handler = Handler(undo ? "PopControlPoint" : "PushControlPoint");
            var next = undo ? default : Ground(point);
            if (!undo && before.Length != 0 && math.distancesq(before[0].m_Position.xz, next.m_Position.xz) < 1e-4f)
                throw new ModUnavailable("NETWORK_DIRECTION_REQUIRED");
            var result = undo ? before.Take(before.Length - 1).ToArray() : before.Append(next).ToArray();
            call.Submit(() =>
            {
                handler.Invoke(Tool, undo ? null : new object[] { next });
                editor.Track(() => Positions().SequenceEqual(result));
            });
            call.Follow(6, () =>
            {
                if (ReferenceEquals(tools.activeTool, Tool) && Positions().SequenceEqual(result))
                    call.Finish("NETWORK_POINTS_CONFIRMED", "prepared", Mode, result.Length);
            });
        }
    }
}
