using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Core;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Areas;
using Game.Common;
using Game.Simulation;
using Game.Tools;
#if SKYLINESLINK_INTEGRATION_PROBE
using Newtonsoft.Json.Linq;
#endif
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using AreaNode = Game.Areas.Node;

namespace SkylinesLink.Mod.Native
{
    internal sealed class AreaGenerationExecution
    {
        private readonly ObjectDefinitionEntities inputs;
        private readonly NativeSystemRegistration<ScopedModificationBarrier> barrier;
        private readonly NativeSystemRegistration<ScopedAreaGenerator> producer;
        internal AttachedAreaOutput.Summary? Observed { get; private set; }
        internal (int Triangles, int WithoutTriangles, NativeAreaHeights.Observation? Heights)? Geometry { get; private set; }
        internal (int AreasChecked, int TrianglesChecked, IReadOnlyList<NativeAttachedAreaValidation.Issue> Issues)? SiteValidation { get; private set; }
        internal bool ResourcesReleased { get; private set; }
        internal bool NativeStateUncertain => !ResourcesReleased;
        internal bool NativeWorkMayReadSource => producer.Instance.NativeWorkMayReadSource;

        internal AreaGenerationExecution(ObjectDefinitionPayload payload, int actor)
        {
            inputs = new ObjectDefinitionEntities(payload.Source, payload, actor, areasOnly: true);
            var output = new ScopedModificationBarrier();
            barrier = new NativeSystemRegistration<ScopedModificationBarrier>(payload.Source, output);
            producer = new NativeSystemRegistration<ScopedAreaGenerator>(payload.Source,
                new ScopedAreaGenerator());
            producer.Instance.Configure(inputs, output);
        }

        internal void Run(ObjectDefinitionPayload payload, Action guard, BuildingRootValidation? areaOwner,
            Action<AttachedAreaOutput.GeneratedArea[]>? useValidated = null, bool keepTriangles = false)
        {
            try
            {
                guard();
                if (payload.Source.GetExistingSystemManaged<ScopedModificationBarrier>() != null ||
                    payload.Source.GetExistingSystemManaged<ScopedAreaGenerator>() != null)
                    throw new ScopedAreaGenerator.Rejection("AREA_GENERATION_SOURCE_BUSY");
                barrier.Add();
                guard();
                producer.Add();
                guard();
                inputs.Create(guard);
                var generated = producer.Instance.Generate(payload, guard, retainChildren: useValidated != null);
                Observed = generated.Summary;
                Triangulate(payload.Source, generated.Roots, guard, areaOwner, keepTriangles);
                guard();
                if (useValidated != null && generated.Summary.Cost == 0 && SiteValidation is { Issues: { Count: 0 } } site &&
                    site.AreasChecked == generated.Roots.Length && Geometry is { WithoutTriangles: 0 })
                    useValidated(generated.Roots);
            }
            finally
            {
                if (!NativeWorkMayReadSource)
                {
                    // Destroy the adapter before its queue. Definitions are
                    // released only after the native reader has joined.
                    try { producer.Destroy(); }
                    finally
                    {
                        try { barrier.Destroy(); }
                        finally { inputs.Release(); }
                    }
                    ResourcesReleased = producer.PhysicalReleased && barrier.PhysicalReleased && inputs.ResourcesReleased &&
                        (!barrier.Instance.CreationStarted || barrier.Instance.DestructionReturned);
                }
            }
        }

        private void Triangulate(World world,
            AttachedAreaOutput.GeneratedArea[] roots, Action guard, BuildingRootValidation? areaOwner, bool keepTriangles)
        {
            var heights = NativeAreaHeights.TryOpen(world);
            var validation = heights != null && areaOwner != null ? new NativeAttachedAreaValidation(producer.Instance, heights) : null;
            int total = 0;
            int withoutTriangles = 0;
            for (int index = 0; index < roots.Length; index++)
            {
                guard();
                var root = roots[index];
                var (slot, nodes, triangles) = inputs.UseGeneratedArea(index, root.Geometry!.Value.Nodes!);
                bool complete = (root.Area!.Value.m_Flags & AreaFlags.Complete) != 0;
                bool counterClockwise = GeometrySystem.Area(nodes) > 0f;
                triangles.Clear();
                var expanded = new NativeArray<float3>(nodes.Length, Allocator.Temp);
                NativeArray<Bounds2> edges = default;
                try
                {
                    for (int node = 0; node < nodes.Length; node++)
                        expanded[node] = AreaUtils.GetExpandedNode(nodes, node, -0.1f, complete, counterClockwise);
                    int depth = 0;
                    if (nodes.Length > 20) GeometrySystem.BuildEdgeBounds(nodes, expanded, out edges, out depth);
                    GeometrySystem.Triangulate(expanded, triangles, edges, depth, counterClockwise);
                    GeometrySystem.EqualizeTriangles(expanded, triangles);
                }
                finally
                {
                    try { if (edges.IsCreated) edges.Dispose(); }
                    finally { expanded.Dispose(); }
                }

                heights?.Read(root, nodes, triangles);
                if (validation != null)
                {
                    var owner = areaOwner!.RequireAttachmentOwner(world, root.DefinitionOwner!.Value);
                    validation.Read(index, slot, owner, root, nodes, triangles, counterClockwise, guard);
                    if (keepTriangles && validation.Issues.Count == 0)
                        root.ValidationTriangles = triangles.AsNativeArray().ToArray();
                }
                if (triangles.Length == 0) withoutTriangles++;
                total += triangles.Length;
            }
            Geometry = (total, withoutTriangles, heights?.Observed);
            if (validation != null) SiteValidation = (validation.AreasChecked, validation.TrianglesChecked, validation.Issues);
        }

#if SKYLINESLINK_INTEGRATION_PROBE
        internal JObject Snapshot() => new JObject {
            ["generatedDefinitions"] = Observed?.Targets ?? 0, ["capturedNodeCount"] = Observed?.Vertices ?? 0,
            ["rootAreas"] = Observed?.Roots ?? 0,
            ["bounds"] = Observed is { } value ? new JObject {
                ["min"] = new JArray(value.Min.x, value.Min.y, value.Min.z),
                ["max"] = new JArray(value.Max.x, value.Max.y, value.Max.z)
            } : null,
            ["rootGeometry"] = Geometry is { } result ? new JObject {
                ["triangleCount"] = result.Triangles, ["rootsWithoutTriangles"] = result.WithoutTriangles,
                ["trianglesWithHeightRange"] = result.Heights?.Measured ?? 0,
                ["heightRange"] = result.Heights is { Measured: > 0 } measured ? new JArray(measured.Min, measured.Max) : null
            } : null,
            ["siteValidation"] = SiteValidation is { } site ? new JObject {
                ["areasChecked"] = site.AreasChecked, ["trianglesChecked"] = site.TrianglesChecked,
                ["issues"] = IssueSnapshot(site.Issues)
            } : null,
            ["playbackCalled"] = false, ["resourcesReleased"] = ResourcesReleased
        };

        private static JArray IssueSnapshot(IReadOnlyList<NativeAttachedAreaValidation.Issue> issues)
        {
            var result = new JArray();
            foreach (var issue in issues) result.Add(new JObject {
                ["area"] = issue.Area, ["code"] = issue.Code.ToString(), ["severity"] = issue.Severity, ["role"] = issue.Role,
                ["position"] = issue.Position is { } point ? new JArray(point.x, point.y, point.z) : null,
                ["existingEntity"] = issue.ExistingEntity != Entity.Null
                    ? new JObject { ["index"] = issue.ExistingEntity.Index, ["version"] = issue.ExistingEntity.Version } : null
            });
            return result;
        }
#endif
    }

    [DisableAutoCreation]
    public sealed partial class ScopedAreaGenerator : GenerateAreasSystem
    {
        private const BindingFlags Declared = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        private ObjectDefinitionEntities? inputs;
        private ScopedModificationBarrier? output;
        private TerrainSystem? terrain;
        private WaterSystem? water;
        private EntityQuery definitions, deleted;
        private bool armed, started, completed;
        internal bool NativeWorkMayReadSource => started && !completed;
        internal void CompleteValidationReads() => Dependency.Complete();

        internal void Configure(ObjectDefinitionEntities owned, ScopedModificationBarrier barrier)
        { inputs = owned; output = barrier; }

        protected override void OnCreate()
        {
            Require(MainThreadDispatcher.isMainThread && inputs != null && output is { CreationReturned: true } &&
                ReferenceEquals(output.World, World) && NativeConstructionBuild.AttachedAreaGeneration,
                "AREA_GENERATION_WORLD_UNQUALIFIED");
            Enabled = false;
            terrain = World.GetExistingSystemManaged<TerrainSystem>() ?? throw Failure("AREA_GENERATION_TERRAIN_UNAVAILABLE");
            water = World.GetExistingSystemManaged<WaterSystem>() ?? throw Failure("AREA_GENERATION_WATER_UNAVAILABLE");
            definitions = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<CreationDefinition>(), ComponentType.ReadOnly<AreaNode>(),
                    ComponentType.ReadOnly<Updated>(), ComponentType.ReadOnly<OwnerDefinition>(),
                    ComponentType.ReadOnly<ObjectGenerationScope>(), ComponentType.ReadOnly<Disabled>() },
                Options = EntityQueryOptions.IncludeDisabledEntities });
            deleted = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Area>(), ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<ObjectGenerationScope>(), ComponentType.ReadOnly<Disabled>() },
                Options = EntityQueryOptions.IncludeDisabledEntities });
            var scope = new ObjectGenerationScope { Value = inputs!.Actor };
            definitions.SetSharedComponentFilter(scope);
            deleted.SetSharedComponentFilter(scope);
            Bind("m_TerrainSystem", terrain);
            Bind("m_WaterSystem", water);
            Bind<ModificationBarrier1>("m_ModificationBarrier", output!);
            Bind("m_DefinitionQuery", definitions);
            Bind("m_DeletedQuery", deleted);
            RequireForUpdate(definitions);
        }

        protected override void OnStartRunning() { }
        protected override void OnStopRunning() { }
        protected override void OnDestroy()
        { Require(!NativeWorkMayReadSource, "AREA_GENERATION_JOIN_UNCONFIRMED"); }

        internal (AttachedAreaOutput.Summary Summary, AttachedAreaOutput.GeneratedArea[] Roots) Generate(ObjectDefinitionPayload payload, Action guard,
            bool retainChildren = false)
        {
            Require(!started && MainThreadDispatcher.isMainThread && ReferenceEquals(payload.Source, World) &&
                output is { PendingCount: 0 } && ReferenceEquals(output.World, World), "AREA_GENERATION_INVOCATION_REJECTED");
            var methods = new List<MethodBase>(typeof(GenerateAreasSystem).GetMethods(Declared));
            var job = typeof(GenerateAreasSystem).GetNestedType("CreateAreasJob", BindingFlags.NonPublic)
                ?? throw Failure("AREA_GENERATION_JOB_UNAVAILABLE");
            methods.AddRange(job.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
            Require(DefinitionProducerPatchProbe.ObserveMethods(methods.ToArray(), job.GetMethod("Execute") != null,
                "AREA_GENERATION", allowMissingHarmony: true).Qualified, "AREA_GENERATION_PATCH_UNQUALIFIED");
            var plan = AttachedAreaOutput.Plan.Create(EntityManager, payload.Areas);
            if (plan.NeedsWater)
            {
                var surface = water!.GetSurfaceData(out _);
                Require(surface.isCreated && surface.hasDepths && NativePlacementSurface.UsableGrid(surface.resolution,
                    surface.scale, surface.offset, surface.depths.Length), "AREA_GENERATION_WATER_UNAVAILABLE");
            }
            var heights = terrain!.GetHeightData();
            Require(heights.isCreated && NativePlacementSurface.UsableGrid(heights.resolution, heights.scale, heights.offset,
                heights.heights.Length), "AREA_GENERATION_TERRAIN_UNAVAILABLE");
            guard();
            inputs!.RequireAreaInputs(definitions);
            Require(Equals(Field<EntityQuery>("m_DefinitionQuery").GetValue(this), definitions) &&
                Equals(Field<EntityQuery>("m_DeletedQuery").GetValue(this), deleted) &&
                ReferenceEquals(Field<ModificationBarrier1>("m_ModificationBarrier").GetValue(this), output) &&
                ReferenceEquals(Field<TerrainSystem>("m_TerrainSystem").GetValue(this), terrain) &&
                ReferenceEquals(Field<WaterSystem>("m_WaterSystem").GetValue(this), water),
                "AREA_GENERATION_BINDINGS_CHANGED");
            Require(deleted.CalculateEntityCount() == 0 && ShouldRunSystem(), "AREA_GENERATION_QUERY_CHANGED");
            armed = true;
            try
            {
                Enabled = true;
                Update();
                Dependency.Complete();
                completed = started;
            }
            finally { armed = false; Enabled = false; }
            guard();
            Require(completed && output!.PendingCount == 1, "AREA_GENERATION_OUTPUT_UNCONFIRMED");
            return AttachedAreaOutput.Inspect(output!.BorrowSingle(), payload, plan, retainChildren);
        }

        protected override void OnUpdate()
        {
            Require(armed && !started, "AREA_GENERATION_NOT_ARMED");
            started = true;
            base.OnUpdate();
        }

        private void Bind<T>(string name, T value) => Field<T>(name).SetValue(this, value);

        private static FieldInfo Field<T>(string name)
        {
            var field = typeof(GenerateAreasSystem).GetField(name, Declared);
            Require(field != null && field.FieldType == typeof(T) && !field.IsInitOnly, "AREA_GENERATION_BINDING_UNQUALIFIED");
            return field!;
        }

        private static Rejection Failure(string code) => new Rejection(code);
        private static void Require(bool allowed, string code) { if (!allowed) throw Failure(code); }

        internal sealed class Rejection : InvalidOperationException
        { internal Rejection(string code) : base(code) { } }
    }
}
