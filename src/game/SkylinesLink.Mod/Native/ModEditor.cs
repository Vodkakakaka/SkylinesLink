using System;
using Colossal.Entities;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using SkylinesLink.Application.Context;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    // Game tools are mutually exclusive. Losing the tool, prefab or world ends
    // our control immediately, without switching back or clearing a player selection.
    internal sealed class ModEditor
    {
        private sealed class Session
        {
            internal readonly WorldContextSnapshot Scope;
            internal readonly ToolSystem Tools;
            internal readonly ToolBaseSystem Tool;
            internal readonly PrefabBase? Prefab;
            internal readonly string Ticket = Guid.NewGuid().ToString("N");
            internal Func<bool>? Current;
            internal string? Preview;
            internal object? Controller;

            internal Session(WorldContextSnapshot scope, ToolSystem tools, Func<bool>? current) =>
                (Scope, Tools, Tool, Prefab, Current) = (scope, tools, tools.activeTool, tools.activePrefab, current);
        }

        private Session? session;
        internal bool Owned => session != null;
        internal object? Controller => session?.Controller;
        internal string? Preview
        {
            get => session?.Preview;
            set
            {
                if (session is not { } held) throw new ModUnavailable("MOD_TOOL_CHANGED");
                held.Preview = value;
            }
        }

        internal static ToolSystem Tools(World world) => world.GetExistingSystemManaged<ToolSystem>()
            ?? throw new ModUnavailable("TOOL_SYSTEM_UNAVAILABLE");

        internal void CheckOwnership(WorldContextSnapshot? scope)
        {
            if (session is not { } held) return;
            if (scope?.InstanceId != held.Scope.InstanceId || scope.Generation != held.Scope.Generation ||
                !held.Tools.World.IsCreated || !ReferenceEquals(held.Tool, held.Tools.activeTool) ||
                !ReferenceEquals(held.Prefab, held.Tools.activePrefab))
                session = null;
        }

        internal string? Ticket(WorldContextSnapshot scope, ToolBaseSystem? tool)
        {
            CheckOwnership(scope);
            if (session is not { } held || !ReferenceEquals(tool, held.Tool)) return null;
            if (held.Current == null || held.Current()) return held.Ticket;
            session = null;
            return null;
        }

        internal void Track(Func<bool> current)
        {
            if (session is not { } held) throw new ModUnavailable("MOD_TOOL_CHANGED");
            held.Current = current;
        }

        internal static void RequireRoadNode(World world, Entity node)
        {
            var entities = world.EntityManager;
            if (!NativeEntityRead.Published(entities, node) || !entities.TryGetComponent<Node>(node, out var data) ||
                entities.HasComponent<Game.Common.Owner>(node) || entities.HasComponent<Game.Net.OutsideConnection>(node) ||
                !entities.TryGetBuffer<ConnectedEdge>(node, true, out var links) || links.Length == 0 ||
                NativeBuildingPlacement.ReadTile(world, data.m_Position.xz).State != "owned")
                throw new ModUnavailable("ROAD_NODE_UNAVAILABLE");
            foreach (var link in links)
                if (NativeEntityRead.Published(entities, link.m_Edge) && entities.HasComponent<Road>(link.m_Edge)) return;
            throw new ModUnavailable("ROAD_NODE_UNAVAILABLE");
        }

        internal static void Normal(ToolSystem tools)
        {
            if (tools.ignoreErrors) throw new ModUnavailable("NORMAL_COLLISIONS_REQUIRED");
        }

        internal static void Idle(ToolSystem tools)
        {
            Normal(tools);
            if (tools.activeTool is not DefaultToolSystem || tools.activePrefab != null || tools.selected != Entity.Null)
                throw new ModUnavailable("PLAYER_TOOL_ACTIVE");
        }

        internal void Open(ModCall call, Action activate, Func<ToolBaseSystem, bool> selected, Func<bool>? current = null,
            object? controller = null)
        {
            var tools = Tools(call.World);
            Idle(tools);
            call.Submit(activate);
            call.Follow(6, () =>
            {
                var tool = tools.activeTool;
                if (tool == null || !selected(tool) || !tool.Enabled) return;
                if (current != null && !current()) throw new ModUnavailable("MOD_SELECTION_CHANGED");
                session = new Session(call.Scope, tools, current) { Controller = controller };
                call.Finish("MOD_TOOL_OPENED", "prepared", session.Ticket);
            });
        }

        internal void Require(ModCall call, ToolBaseSystem? tool, string ticket, bool releasing = false)
        {
            if (Ticket(call.Scope, tool) != ticket || tool == null || !tool.Enabled)
                throw new ModUnavailable("MOD_TOOL_CHANGED");
            if (!releasing) Normal(Tools(call.World));
        }

        internal void Release(ModCall call, ToolBaseSystem? tool, string ticket, Action release, Func<bool>? cleared = null)
        {
            Require(call, tool, ticket, releasing: true);
            var tools = Tools(call.World);
            call.Submit(release);
            call.Follow(6, () =>
            {
                if (tools.activeTool is not DefaultToolSystem || tools.activePrefab != null ||
                    tool!.Enabled || cleared != null && !cleared()) return;
                session = null;
                call.Finish("MOD_TOOL_RELEASED", "cancelled", ticket);
            });
        }
    }
}
