using System;
using System.Collections.Generic;
using System.Reflection;
using Game.Net;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    [DisableAutoCreation]
    public sealed partial class RoadPreviewReferenceSystem : ReferencesSystem
    {
        private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static;
        private static readonly Lazy<MethodBase[]?> sites = new(PatchSites);
        private EntityQuery input, empty;
        private bool armed;
        internal bool MayHaveReaders { get; private set; }

        protected override void OnCreate()
        {
            Enabled = false;
            input = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<RoadCompositionInput>(),
                    ComponentType.ReadOnly<Edge>(), ComponentType.ReadWrite<ConnectedNode>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
            empty = GetEntityQuery(ComponentType.ReadOnly<RoadEdgeExcluded>());
            RequireForUpdate(input);
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }

        internal void Run(Entity[] owned)
        {
            using var members = input.ToEntityArray(Allocator.Temp);
            if (!empty.IsEmpty || members.Length != owned.Length || members.Length == 0) throw Unavailable();
            foreach (var edge in members) if (Array.IndexOf(owned, edge) < 0) throw Unavailable();
            if (sites.Value is not { } methods || !DefinitionProducerPatchProbe.ObserveMethods(
                methods, true, "ATTACHED_NETWORK_REFERENCES", allowMissingHarmony: true).Qualified) throw Unavailable();
            // Only private candidates enter the edge query. Published adjacency stays out of the write pass.
            Bind("m_NodeQuery", empty);
            Bind("m_TempEdgeQuery", empty);
            Bind("m_EdgeQuery", input);
            armed = true;
            try { Enabled = true; Update(); }
            finally { Enabled = false; armed = false; }
        }

        protected override void OnUpdate()
        {
            if (!armed) throw Unavailable();
            MayHaveReaders = true;
            base.OnUpdate();
            Dependency.Complete();
            MayHaveReaders = false;
        }

        private void Bind(string name, EntityQuery query)
        {
            var field = typeof(ReferencesSystem).GetField(name, Declared);
            if (field == null || field.FieldType != typeof(EntityQuery) || field.IsInitOnly) throw Unavailable();
            field.SetValue(this, query);
        }

        private static MethodBase[]? PatchSites()
        {
            var type = typeof(ReferencesSystem);
            if (type.GetMethod("OnUpdate", Declared) == null) return null;
            var methods = new List<MethodBase>(type.GetMethods(Declared));
            foreach (string name in new[] { "UpdateEdgeReferencesJob", "RationalizeConnectedNodesJob", "AddConnectedNodeReferencesJob" })
            {
                if (type.GetNestedType(name, BindingFlags.NonPublic) is not { } job) return null;
                methods.AddRange(job.GetMethods(Declared));
                foreach (var nested in job.GetNestedTypes(BindingFlags.NonPublic)) methods.AddRange(nested.GetMethods(Declared));
            }
            return methods.ToArray();
        }

        private static InvalidOperationException Unavailable() => new("ATTACHED_NETWORK_REFERENCES_UNAVAILABLE");
    }

    [DisableAutoCreation]
    public sealed partial class RoadNodeAlignmentSystem : NodeAlignSystem
    {
        private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static;
        private static readonly Lazy<MethodBase[]?> sites = new(PatchSites);
        private EntityQuery input;
        private bool armed;
        internal bool MayHaveReaders { get; private set; }

        protected override void OnCreate()
        {
            Enabled = false;
            input = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<RoadEdgeNode>(),
                    ComponentType.ReadWrite<Node>(), ComponentType.ReadOnly<ConnectedEdge>(), ComponentType.ReadOnly<PrefabRef>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
            RequireForUpdate(input);
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }

        internal void Run(Entity[] owned)
        {
            using var members = input.ToEntityArray(Allocator.Temp);
            if (members.Length != owned.Length || members.Length == 0) throw Unavailable();
            foreach (var node in members) if (Array.IndexOf(owned, node) < 0) throw Unavailable();
            var field = typeof(NodeAlignSystem).GetField("m_NodeQuery", Declared);
            if (field == null || field.FieldType != typeof(EntityQuery) || field.IsInitOnly || sites.Value is not { } methods ||
                !DefinitionProducerPatchProbe.ObserveMethods(methods, true, "ATTACHED_NODE_ALIGNMENT", allowMissingHarmony: true).Qualified)
                throw Unavailable();
            field.SetValue(this, input);
            armed = true;
            try { Enabled = true; Update(); }
            finally { Enabled = false; armed = false; }
        }

        protected override void OnUpdate()
        {
            if (!armed) throw Unavailable();
            MayHaveReaders = true;
            base.OnUpdate();
            Dependency.Complete();
            MayHaveReaders = false;
        }

        private static MethodBase[]? PatchSites()
        {
            var type = typeof(NodeAlignSystem);
            if (type.GetMethod("OnUpdate", Declared) == null ||
                type.GetNestedType("UpdateNodeRotationsJob", BindingFlags.NonPublic) is not { } job) return null;
            var result = new List<MethodBase>(type.GetMethods(Declared));
            result.AddRange(job.GetMethods(Declared));
            foreach (var nested in job.GetNestedTypes(BindingFlags.NonPublic)) result.AddRange(nested.GetMethods(Declared));
            return result.ToArray();
        }

        private static InvalidOperationException Unavailable() => new("ATTACHED_NODE_ALIGNMENT_UNAVAILABLE");
    }
}
