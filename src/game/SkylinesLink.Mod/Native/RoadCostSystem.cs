using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Core;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

namespace SkylinesLink.Mod.Native
{
    [DisableAutoCreation]
    public sealed partial class RoadCostSystem : CostSystem
    {
        private EntityQuery members, economy;
        private bool armed, completed;
        internal bool MayHaveReaders { get; private set; }

        protected override void OnCreate()
        {
            Enabled = false;
            members = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<Updated>(),
                    ComponentType.ReadWrite<Temp>() },
                Any = new[] { ComponentType.ReadOnly<RoadEdgeNode>(), ComponentType.ReadOnly<RoadCompositionInput>() },
                Options = EntityQueryOptions.IncludeDisabledEntities,
            });
            economy = GetEntityQuery(ComponentType.ReadOnly<EconomyParameterData>());
            RequireForUpdate(members);
            RequireForUpdate(economy);
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }

        internal bool Run(Entity[] nodes, Entity[] edges)
        {
            int count = nodes.Length + edges.Length;
            if (!MainThreadDispatcher.isMainThread || !NativeRoadQuote.CostPathQualified() ||
                World.GetExistingSystemManaged<ToolSystem>() is not { actionMode: GameMode.Game } tools ||
                World.GetExistingSystemManaged<SimulationSystem>() is not { } simulation ||
                economy.CalculateEntityCount() != 1 || members.CalculateEntityCount() != count)
                return false;
            var owned = new HashSet<Entity>(nodes);
            owned.UnionWith(edges);
            if (owned.Count != count) return false;
            // The native job only writes Temp on these members. Its lookups for
            // original curves, prices and refund history are read-only.
            using (var actual = members.ToEntityArray(Allocator.Temp))
            {
                if (actual.Length != owned.Count) return false;
                foreach (var member in actual)
                {
                    if (!owned.Contains(member)) return false;
                }
            }

            var bindings = new NetCostBindings();
            bindings.Tools.SetValue(this, tools);
            bindings.Simulation.SetValue(this, simulation);
            bindings.Nodes.SetValue(this, members);
            bindings.Economy.SetValue(this, economy);
            armed = true;
            try { Enabled = true; Update(); }
            finally { Enabled = false; armed = false; }
            return completed;
        }

        protected override void OnUpdate()
        {
            if (!armed) throw new InvalidOperationException("Unexpected road cost update.");
            MayHaveReaders = true;
            base.OnUpdate();
            if (Dependency.Equals(default(JobHandle)))
                throw new InvalidOperationException("Road cost job dependency unavailable.");
            Dependency.Complete();
            MayHaveReaders = false;
            completed = true;
        }
    }

    internal sealed class NetCostBindings
    {
        internal readonly FieldInfo Tools, Simulation, Nodes, Economy;

        internal NetCostBindings()
        {
            if (!NativeConstructionBuild.NetCost)
                throw new InvalidOperationException("NET_COST_NATIVE_BUILD_UNQUALIFIED");
            Tools = Field("m_ToolSystem", typeof(ToolSystem));
            Simulation = Field("m_SimulationSystem", typeof(SimulationSystem));
            Nodes = Field("m_UpdatedTempNetQuery", typeof(EntityQuery));
            Economy = Field("m_EconomyParameterQuery", typeof(EntityQuery));
        }

        private static FieldInfo Field(string name, Type type)
        {
            var field = typeof(CostSystem).GetField(name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic);
            return field != null && field.FieldType == type && !field.IsInitOnly
                ? field : throw new InvalidOperationException("NET_COST_FIELD_ABI_UNQUALIFIED");
        }
    }
}
