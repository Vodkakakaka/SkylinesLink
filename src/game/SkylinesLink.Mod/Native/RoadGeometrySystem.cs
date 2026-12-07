using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Part = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedPartsItem;
using Preview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometry;
using Observed = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObserved;
using UnavailablePreview = SkylinesLink.Contracts.RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryUnavailable;

namespace SkylinesLink.Mod.Native
{
    [DisableAutoCreation]
    public sealed partial class RoadGeometrySystem : GeometrySystem
    {
        private EntityQuery edges;
        private EntityQuery nodes;
        private bool armed;
        internal bool MayHaveReaders { get; private set; }

        protected override void OnCreate()
        {
            Enabled = false;
            edges = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<RoadCompositionInput>(), ComponentType.ReadOnly<Disabled>(),
                    ComponentType.ReadOnly<Edge>(), ComponentType.ReadWrite<EdgeGeometry>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
            nodes = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<RoadEdgeNode>(), ComponentType.ReadOnly<Disabled>(),
                    ComponentType.ReadOnly<Node>(), ComponentType.ReadWrite<NodeGeometry>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy() { }

        internal Preview Run(TerrainSystem terrain, Entity[] ownedEdges, Entity[] ownedNodes, Entity[] path)
        {
            Bind("m_UpdatedEdgesQuery", edges);
            Bind("m_AllEdgesQuery", edges);
            Bind("m_UpdatedNodesQuery", nodes);
            Bind("m_AllNodesQuery", nodes);
            Bind("m_TerrainSystem", terrain);

            var entities = EntityManager;
            foreach (var edge in ownedEdges)
            {
                entities.AddComponent<EdgeGeometry>(edge);
                entities.AddComponent<StartNodeGeometry>(edge);
                entities.AddComponent<EndNodeGeometry>(edge);
            }
            foreach (var node in ownedNodes) entities.AddComponent<NodeGeometry>(node);
            if (!Owns(edges, ownedEdges) || !Owns(nodes, ownedNodes))
                return Unavailable("GEOMETRY_GRAPH_UNSUPPORTED");

            armed = true;
            try { Enabled = true; Update(); }
            finally { Enabled = false; armed = false; }

            var parts = new List<Part>(path.Length);
            foreach (var edge in path)
            {
                var bounds = entities.GetComponentData<EdgeGeometry>(edge).m_Bounds;
                if (!NativePlacementSurface.ValidBounds(bounds)) return Unavailable("GEOMETRY_OUTPUT_UNCONFIRMED");
                parts.Add(new Part { Min = Point(bounds.min), Max = Point(bounds.max) });
            }
            return new Observed { Kind = "observed", Parts = parts };
        }

        protected override void OnUpdate()
        {
            if (!armed) throw new InvalidOperationException("Unexpected road geometry update.");
            MayHaveReaders = true;
            base.OnUpdate();
            Dependency.Complete();
            MayHaveReaders = false;
        }

        internal ValidationSystem.EntityData ReadValidationLookups()
        {
            var data = new ValidationSystem.EntityData(this);
            CompleteReadDependencies();
            return data;
        }

        internal void CompleteReadDependencies() => Dependency.Complete();

        internal static bool HasUncopiedConnections(EntityManager entities, Entity original) =>
            entities.HasComponent<Owner>(original) ||
            entities.TryGetComponent<SurfaceConnection>(original, out var surface) &&
                (HasSurfaceAdjustment(surface.m_Start) || HasSurfaceAdjustment(surface.m_End)) ||
            entities.HasComponent<Game.Net.OutsideConnection>(original) ||
            entities.TryGetBuffer<Game.Net.SubNet>(original, true, out var networks) && networks.Length != 0 ||
            !ReadOwnedSecondaryObjects(entities, original);

        // Ground edges can carry the stock component with no blend, target, or height adjustment.
        private static bool HasSurfaceAdjustment(SurfaceConnectionEnd end) =>
            end.m_CrossRole != CrossRole.None || end.m_Flags != SurfaceConnectionFlags.None ||
            end.m_BlendSurface != 0 || end.m_BlendConnection != 0 || end.m_HeightOffset != 0f || end.m_Winner != Entity.Null;

        internal static bool ReadOwnedSecondaryObjects(EntityManager entities, Entity original, HashSet<Entity>? observed = null)
        {
            if (!entities.TryGetBuffer<Game.Objects.SubObject>(original, true, out var objects)) return true;
            if (objects.Length > 64) return false;
            // Stock SecondaryObjectSystem owns these children through the original node or edge.
            // Geometry reads the road itself and stock updates regenerate its secondary objects.
            foreach (var item in objects)
            {
                var child = item.m_SubObject;
                if (!NativeEntityRead.Published(entities, child) || !entities.HasComponent<Game.Objects.Secondary>(child) ||
                    entities.HasComponent<Game.Buildings.Building>(child) ||
                    !entities.TryGetComponent<Owner>(child, out var owner) || owner.m_Owner != original ||
                    entities.TryGetBuffer<Game.Objects.SubObject>(child, true, out var nested) && nested.Length != 0 ||
                    entities.TryGetBuffer<Game.Net.SubNet>(child, true, out var networks) && networks.Length != 0 ||
                    entities.TryGetBuffer<Game.Areas.SubArea>(child, true, out var areas) && areas.Length != 0)
                    return false;
                observed?.Add(child);
            }
            return true;
        }

        internal static bool AdmitBuffers(EntityManager entities, Dictionary<Entity, (float Width, bool Node)> compositions)
        {
            int remaining = 4096;
            foreach (var entry in compositions)
            {
                if (entry.Value.Node)
                {
                    if (!Admit<NetCompositionCrosswalk>(entities, entry.Key, ref remaining)) return false;
                }
                else if (!Admit<NetCompositionLane>(entities, entry.Key, ref remaining) ||
                    !Admit<NetCompositionPiece>(entities, entry.Key, ref remaining)) return false;
            }
            return true;
        }

        private static bool Admit<T>(EntityManager entities, Entity source, ref int remaining) where T : unmanaged, IBufferElementData
        {
            if (!entities.TryGetBuffer<T>(source, true, out var rows) || rows.Length > 256 || rows.Length > remaining) return false;
            remaining -= rows.Length;
            return true;
        }

        internal static UnavailablePreview Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };

        private static List<double> Point(float3 value) => new(3) { value.x, value.y, value.z };

        private static bool Owns(EntityQuery query, Entity[] owned)
        {
            using var members = query.ToEntityArray(Allocator.Temp);
            if (members.Length != owned.Length) return false;
            foreach (var member in members)
                if (Array.IndexOf(owned, member) < 0) return false;
            return true;
        }

        private void Bind<T>(string name, T value)
        {
            var field = typeof(GeometrySystem).GetField(name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(T) || field.IsInitOnly)
                throw new InvalidOperationException("Unrecognized road geometry ABI.");
            field.SetValue(this, value);
        }
    }
}
