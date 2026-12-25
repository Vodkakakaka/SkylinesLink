using System;
using Game;
using Game.Tools;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    // ToolOutputBarrier accepts definition jobs only during ToolUpdate. Run
    // after the installed tools and before the game's output/validation pass.
    [DisableAutoCreation]
    public sealed partial class ModToolPhase : GameSystemBase
    {
        private static readonly System.Reflection.PropertyInfo Output =
            typeof(ToolBaseSystem).GetProperty(nameof(ToolBaseSystem.applyMode))!;
        private Action? work;
        private Func<bool>? keep;
        private ToolBaseSystem? owner;
        private ControlPoint target;

        internal static EntityQuery Temporary(EntityManager entities) =>
            entities.CreateEntityQuery(ComponentType.ReadOnly<Temp>(), ComponentType.Exclude<Game.Common.Deleted>());

        internal static void SetMode(ToolBaseSystem tool, ApplyMode mode) => Output.SetValue(tool, mode);

        internal ControlPoint? Target(ToolBaseSystem tool) => ReferenceEquals(owner, tool) ? target : null;

        // An explicit edge/node stays selected without moving the player's cursor.
        // Stop preserving the preview immediately on actual input or loss of ownership.
        internal void Hold(ToolBaseSystem tool, ControlPoint point, Func<bool> current)
        {
            owner = tool;
            target = point;
            keep = current;
            Enabled = true;
        }

        internal void ClearTarget()
        {
            keep = null;
            owner = null;
            target = default;
        }

        protected override void OnCreate()
        {
            base.OnCreate();
            Enabled = false;
        }

        internal static ModToolPhase Get(UpdateSystem update)
        {
            var phase = update.World.GetExistingSystemManaged<ModToolPhase>();
            if (phase == null)
            {
                update.UpdateAt<ModToolPhase>(SystemUpdatePhase.ToolUpdate);
                phase = update.World.GetExistingSystemManaged<ModToolPhase>();
            }
            return phase ?? throw new ModUnavailable("MOD_TOOL_PHASE_UNAVAILABLE");
        }

        internal void Schedule(Action action)
        {
            if (work != null) throw new ModUnavailable("MOD_TOOL_PHASE_BUSY");
            work = action;
            Enabled = true;
        }

        protected override void OnUpdate()
        {
            var action = work;
            work = null;
            if (owner is { } tool)
            {
                if (tool.Enabled && tool.applyMode != ApplyMode.Apply && keep!())
                    SetMode(tool, ApplyMode.None);
                else ClearTarget();
            }
            Enabled = owner != null;
            action?.Invoke();
        }

        protected override void OnDestroy()
        {
            work = null;
            ClearTarget();
            base.OnDestroy();
        }
    }
}
