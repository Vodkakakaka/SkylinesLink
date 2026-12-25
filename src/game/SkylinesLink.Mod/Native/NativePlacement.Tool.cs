using System;
using System.Reflection;
using Colossal.Entities;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativePlacement
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        private static MethodInfo Handler(string name) => typeof(ObjectToolSystem).GetMethod(name, Private)
            ?? throw new ModUnavailable("OBJECT_TOOL_UNSUPPORTED");
        private ToolSystem Tools => ModEditor.Tools(world);
        private ModToolPhase? Phase => world.GetExistingSystemManaged<ModToolPhase>();
        private bool Normal => !Tools.ignoreErrors && !NativeAnarchy.Bypassing(world);
        private static bool Allowed(ObjectToolSystem tool) => Handler("GetAllowApply").Invoke(tool, null) is true;
        private static PlacementTransform TransformOf(ControlPoint point) => new() {
            Position = Vector(point.m_Position), Heading = Angle(point.m_Rotation), Elevation = point.m_Elevation,
        };

        private PlacementResultState State(ModScope scope, string? ticket)
        {
            var tool = Tools.activeTool as ObjectToolSystem;
            var target = tool == null || ticket == null ? null : Phase?.Target(tool);
            var normal = Normal;
            return new PlacementResultState {
                Kind = "state", Scope = scope, Active = tool != null, Mode = tool?.actualMode.ToString(),
                Selection = tool == null ? null : ticket, Normal = normal,
                Prefab = tool != null && Tools.activePrefab is { } asset && prefabs.TryGetEntity(asset, out var id) ? Ref(id) : null,
                Target = target.HasValue ? TransformOf(target.Value) : null,
                Allowed = tool != null && target.HasValue && normal && Allowed(tool),
            };
        }

        private (ObjectToolSystem Tool, Entity Id) RequireTool()
        {
            if (Tools.activeTool is not ObjectToolSystem tool || !tool.Enabled || Tools.selected != Entity.Null ||
                tool.actualMode != ObjectToolSystem.Mode.Create || Tools.activePrefab is not { } asset ||
                !ReferenceEquals(tool.GetPrefab(), asset) || !prefabs.TryGetEntity(asset, out var id) ||
                !ReferenceEquals(Registered(id), asset)) throw new ModUnavailable("OBJECT_SELECTION_CHANGED");
            if (!Normal) throw new ModUnavailable("NORMAL_COLLISIONS_REQUIRED");
            if (Entities.HasEnabledComponent<Locked>(id) ||
                NativePlacementAssets.ContentAvailable(Entities, prefabs, id, asset) != true)
                throw new ModUnavailable("PLACEMENT_ASSET_UNAVAILABLE");
            if (tool.underground || !Entities.TryGetComponent<PlaceableObjectData>(id, out var place) ||
                !NativePlacementSurface.SupportsObjectGround(Entities, id, place) ||
                NativePlacementAssets.PlaceableKind(Entities, id, asset, false) is not ("assetStamp" or "object" or "decal"))
                throw new ModUnavailable("OBJECT_GROUND_UNSUPPORTED");
            return (tool, id);
        }

        // Create mode normally supplies a disposable hover point. The native raycast can
        // recompute it on a stationary cursor. The selection ticket guards player movement.
        private static bool Idle(ObjectToolSystem tool, out NativeList<ControlPoint> points)
        {
            points = tool.GetControlPoints(out var dependencies);
            dependencies.Complete();
            return tool.state == ObjectToolSystem.State.Default && tool.actualMode == ObjectToolSystem.Mode.Create &&
                !tool.underground && tool.applyMode != ApplyMode.Apply && points.IsCreated &&
                points.Length <= 1 && tool.GetNetUpgradeStates(out _).Length == 0;
        }

        internal static void Apply(NativeCatalog catalog, ModToolPhase phase, ModCall call,
            PlacementApplyQueryTarget action, Action<Action> schedule)
        {
            var ticket = action switch {
                PlacementApplyQueryTargetTarget t => t.Selection,
                PlacementApplyQueryTargetApply t => t.Selection,
                PlacementApplyQueryTargetClear t => t.Selection,
                _ => throw new ModUnavailable("MOD_ACTION_UNAVAILABLE"),
            };
            if (catalog.CurrentTicket(call.Scope) != ticket) throw new ModUnavailable("SELECTION_CHANGED");
            var api = new NativePlacement(call.World);
            if (action is PlacementApplyQueryTargetClear)
            {
                if (api.Tools.activeTool is not ObjectToolSystem active || !phase.Target(active).HasValue)
                    throw new ModUnavailable("PLACEMENT_TARGET_REQUIRED");
                if (!Idle(active, out var held)) throw new ModUnavailable("PLAYER_TOOL_ACTIVE");
                call.Submit(() =>
                {
                    phase.ClearTarget();
                    held.Clear();
                    ModToolPhase.SetMode(active, ApplyMode.Clear);
                });
                call.Follow(6, () =>
                {
                    if (!api.HasPreview()) call.Finish("PLACEMENT_PREVIEW_CLEARED", "cancelled", ticket);
                });
                return;
            }
            var (tool, id) = api.RequireTool();
            if (!Idle(tool, out var points)) throw new ModUnavailable("PLAYER_TOOL_ACTIVE");
            if (action is PlacementApplyQueryTargetTarget target)
                api.Aim(catalog, phase, call, tool, points.Length, id, target, schedule);
            else api.Commit(phase, call, tool, points, id, (PlacementApplyQueryTargetApply)action);
        }

        private void Aim(NativeCatalog catalog, ModToolPhase phase, ModCall call, ObjectToolSystem tool,
            int pointCount, Entity id, PlacementApplyQueryTargetTarget t, Action<Action> schedule)
        {
            if (pointCount == 0 && !phase.Target(tool).HasValue && HasPreview())
                throw new ModUnavailable("PLAYER_PREVIEW_ACTIVE");
            var position = new float3((float)t.Point.X, 0f, (float)t.Point.Z);
            if (NativeBuildingPlacement.ReadTile(world, position.xz).State != "owned")
                throw new ModUnavailable("LAND_NOT_CONFIRMED");
            var ground = NativeBuildingPlacement.ReadTerrain(world, position);
            if (ground.Height is not double height || ground.Normal is not { } normal)
                throw new ModUnavailable("TERRAIN_UNAVAILABLE");
            position.y = (float)height;
            var point = NativePlacementSurface.GroundControlPoint(position,
                new float3((float)normal.X, (float)normal.Y, (float)normal.Z), position.y,
                quaternion.RotateY(math.radians((float)t.Degrees)));
            var snap = Handler("SnapControlPoint");
            var update = Handler("UpdateDefinitions");
            var scope = call.Scope;
            var ticket = t.Selection;
            // ObjectToolSystem may already have queued cursor definitions in this
            // barrier. A native full update suppresses its next raycast, leaving
            // one clean tool pass in which to supply the explicit control point.
            call.Submit(() =>
            {
                Tools.RequireFullUpdate();
                schedule(Generate);
            });

            void Generate()
            {
                if (catalog.CurrentTicket(scope) != ticket || RequireTool().Id != id)
                    throw new ModUnavailable("OBJECT_SELECTION_CHANGED");
                var tools = Tools;
                if (!tools.fullUpdateRequired || !Idle(tool, out var points) || points.Length != 0)
                    throw new ModUnavailable("PLAYER_TOOL_ACTIVE");
                points.Add(point);
                ControlPoint snapped;
                try
                {
                    var input = (JobHandle)snap.Invoke(tool, new object[] { default(JobHandle) })!;
                    input.Complete();
                    if (points.Length != 1 || !math.all(math.isfinite(points[0].m_Position)))
                        throw new ModUnavailable("OBJECT_SNAP_UNAVAILABLE");
                    snapped = points[0];
                    ModToolPhase.SetMode(tool, ApplyMode.Clear);
                    ((JobHandle)update.Invoke(tool, new object[] { input })!).Complete();
                }
                finally { points.Clear(); }
                int frames = 0;
                tools.RequireFullUpdate();
                phase.Hold(tool, snapped, () =>
                {
                    if (catalog.CurrentTicket(scope) != ticket || tools.ignoreErrors || !tools.fullUpdateRequired ||
                        !Idle(tool, out var hover) || hover.Length != 0) return false;
                    tools.RequireFullUpdate();
                    if (frames < 2) frames++;
                    return true;
                });
                call.Follow(6, () =>
                {
                    if (catalog.CurrentTicket(scope) != ticket || phase.Target(tool) is not { } aim)
                        throw new ModUnavailable("OBJECT_SELECTION_CHANGED");
                    if (frames < 2 || !HasPreview()) return;
                    var preview = Inspect(tool, id, aim, ticket);
                    if (preview.Created.Count == 0) throw new ModUnavailable(preview.Reason ?? "PLACEMENT_EMPTY_PREVIEW");
                    if (preview.Reason == "PLACEMENT_TARGET_MISMATCH") throw new ModUnavailable(preview.Reason);
                    call.Finish("PLACEMENT_PREVIEW_GENERATED", "prepared", Id(id));
                });
            }
        }
    }
}
