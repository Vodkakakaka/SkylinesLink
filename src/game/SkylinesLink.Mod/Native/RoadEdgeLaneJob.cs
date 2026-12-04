using System;
using System.Collections.Generic;
using System.Reflection;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Rendering;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    // The stock job accepts explicit inputs and output ports. Running it directly
    // avoids LaneSystem.OnUpdate, which always advances the global RandomSeed.
    internal sealed class RoadEdgeLaneJob
    {
        private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly Lazy<RoadEdgeLaneJob?> current = new(Bind);
        private readonly Type job;
        private readonly MethodInfo run;
        private readonly (FieldInfo Field, MethodInfo Read)[] handles;
        private readonly Dictionary<string, FieldInfo> inputs;
        private readonly MethodBase[] nativeMethods;

        private RoadEdgeLaneJob(Type job, MethodInfo run, (FieldInfo, MethodInfo)[] handles, Dictionary<string, FieldInfo> inputs,
            MethodBase[] nativeMethods)
        { this.job = job; this.run = run; this.handles = handles; this.inputs = inputs; this.nativeMethods = nativeMethods; }

        internal static RoadEdgeLaneJob? Current => current.Value;

        internal bool PatchesQualified() => DefinitionProducerPatchProbe.ObserveMethods(nativeMethods, true,
            "ROAD_EDGE_LANES", allowMissingHarmony: true).Qualified;

        internal void Run(RoadGeometrySystem reader, EntityQuery query, CityConfigurationSystem city, TerrainHeightData terrain,
            BuildingConfigurationData buildings, GlobalSpawnableFilterData spawnable, EntityCommandBuffer output, NativeQueue<Lane> skipped)
        {
            object work = Activator.CreateInstance(job)!;
            object[] readOnly = { true };
            foreach (var handle in handles) handle.Field.SetValue(work, handle.Read.Invoke(reader, readOnly));
            inputs["m_EntityType"].SetValue(work, reader.GetEntityTypeHandle());
            inputs["m_LeftHandTraffic"].SetValue(work, city.leftHandTraffic);
            inputs["m_DefaultTheme"].SetValue(work, city.defaultTheme);
            inputs["m_TerrainHeightData"].SetValue(work, terrain);
            inputs["m_BuildingConfigurationData"].SetValue(work, buildings);
            inputs["m_SpawnableFilter"].SetValue(work, spawnable);
            inputs["m_CommandBuffer"].SetValue(work, output.AsParallelWriter());
            inputs["m_SkipLaneQueue"].SetValue(work, skipped.AsParallelWriter());
            inputs["m_TempOwnerTypes"].SetValue(work, new ComponentTypeSet(ComponentType.ReadWrite<Temp>(), ComponentType.ReadWrite<Owner>()));
            inputs["m_AppliedTypes"].SetValue(work, new ComponentTypeSet(ComponentType.ReadWrite<Applied>(),
                ComponentType.ReadWrite<Created>(), ComponentType.ReadWrite<Updated>()));
            inputs["m_DeletedTempTypes"].SetValue(work, new ComponentTypeSet(ComponentType.ReadWrite<Deleted>(), ComponentType.ReadWrite<Temp>()));
            inputs["m_HideLaneTypes"].SetValue(work, new ComponentTypeSet(ComponentType.ReadWrite<CullingInfo>(),
                ComponentType.ReadWrite<MeshBatch>(), ComponentType.ReadWrite<MeshColor>()));
            // This cohort enters the ordinary edge branch, which uses each edge's PseudoRandomSeed.
            // The unused job seed and editor flag remain zero/default.
            reader.CompleteReadDependencies();
            run.Invoke(null, new[] { work, (object)query });
        }

        private static RoadEdgeLaneJob? Bind()
        {
            try
            {
                if (!NativeConstructionBuild.RoadDefinitions) return null;
                var owner = typeof(LaneSystem);
                var job = owner.GetNestedType("UpdateLanesJob", BindingFlags.NonPublic);
                if (job == null || !job.IsValueType || !typeof(IJobChunk).IsAssignableFrom(job)) return null;
                MethodInfo? run = null;
                foreach (var method in typeof(JobChunkExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (method.Name != "Run" || !method.IsGenericMethodDefinition || method.ReturnType != typeof(void)) continue;
                    var parameters = method.GetParameters();
                    if (parameters.Length != 2 || !parameters[0].ParameterType.IsGenericParameter || parameters[1].ParameterType != typeof(EntityQuery)) continue;
                    if (run != null) return null;
                    run = method.MakeGenericMethod(job);
                }
                if (run == null) return null;

                var types = new Dictionary<string, Type> {
                    ["m_EditorMode"] = typeof(bool), ["m_LeftHandTraffic"] = typeof(bool),
                    ["m_EntityType"] = typeof(EntityTypeHandle), ["m_DefaultTheme"] = typeof(Entity),
                    ["m_TerrainHeightData"] = typeof(TerrainHeightData), ["m_RandomSeed"] = typeof(RandomSeed),
                    ["m_BuildingConfigurationData"] = typeof(BuildingConfigurationData),
                    ["m_SpawnableFilter"] = typeof(GlobalSpawnableFilterData),
                    ["m_CommandBuffer"] = typeof(EntityCommandBuffer.ParallelWriter), ["m_SkipLaneQueue"] = typeof(NativeQueue<Lane>.ParallelWriter),
                    ["m_AppliedTypes"] = typeof(ComponentTypeSet), ["m_DeletedTempTypes"] = typeof(ComponentTypeSet),
                    ["m_TempOwnerTypes"] = typeof(ComponentTypeSet), ["m_HideLaneTypes"] = typeof(ComponentTypeSet),
                };
                var fields = new Dictionary<string, FieldInfo>();
                var handles = new List<(FieldInfo, MethodInfo)>();
                foreach (var field in job.GetFields(Declared))
                {
                    if (field.IsStatic || field.IsInitOnly) return null;
                    if (types.TryGetValue(field.Name, out var input))
                    {
                        if (field.FieldType != input) return null;
                        fields.Add(field.Name, field);
                    }
                    else
                    {
                        if (!field.IsDefined(typeof(ReadOnlyAttribute), false) || BindReader(field.FieldType) is not { } read) return null;
                        handles.Add((field, read));
                    }
                }
                if (fields.Count != types.Count || handles.Count != 83) return null;

                var methods = new List<MethodBase>(job.GetMethods(Declared));
                foreach (string name in new[] { "LaneBuffer", "SourcePositionComparer", "TargetPositionComparer" })
                {
                    var nested = owner.GetNestedType(name, BindingFlags.NonPublic);
                    if (nested == null || !nested.IsValueType) return null;
                    methods.AddRange(nested.GetMethods(Declared));
                    methods.AddRange(nested.GetConstructors(Declared));
                }
                var seed = typeof(PseudoRandomSeed).GetMethod(nameof(PseudoRandomSeed.GetRandom), new[] { typeof(uint) });
                var combine = typeof(NetUtils).GetMethod(nameof(NetUtils.TryGetCombinedSegmentForLanes),
                    new[] { typeof(EdgeGeometry), typeof(NetGeometryData), typeof(Segment).MakeByRefType() });
                if (seed == null || combine == null) return null;
                methods.Add(seed); methods.Add(combine);
                return new RoadEdgeLaneJob(job, run, handles.ToArray(), fields, methods.ToArray());
            }
            catch (Exception) { return null; }
        }

        private static MethodInfo? BindReader(Type handle)
        {
            if (!handle.IsGenericType || handle.GetGenericArguments().Length != 1) return null;
            var type = handle.GetGenericTypeDefinition();
            string? name = type == typeof(ComponentLookup<>) ? "GetComponentLookup" : type == typeof(BufferLookup<>) ? "GetBufferLookup" :
                type == typeof(ComponentTypeHandle<>) ? "GetComponentTypeHandle" : type == typeof(BufferTypeHandle<>) ? "GetBufferTypeHandle" : null;
            if (name == null) return null;
            var method = typeof(SystemBase).GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(bool) }, null);
            var bound = method?.MakeGenericMethod(handle.GetGenericArguments());
            return bound?.ReturnType == handle ? bound : null;
        }
    }
}
