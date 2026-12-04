#if SKYLINESLINK_INTEGRATION_PROBE
using Colossal.Mathematics;
using Game.Areas;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Node = Game.Net.Node;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class StraightDefinitionProbe
    {
        private int roadEndDefinitions;
        private bool parallelEdgeRejected;

        private void CheckRoadEndDefinitions(World isolated)
        {
            var inputs = DefinitionProducerPatchProbe.ObserveRoadEndInputs();
            Check(inputs.Qualified, inputs.Reason);
            var entities = isolated.EntityManager;
            var sourceReader = isolated.CreateSystemManaged<Reader>();
            const CompositionFlags.Side movement = CompositionFlags.Side.ForbidLeftTurn;
            var roadPrefab = entities.CreateEntity();
            entities.AddComponentData(roadPrefab, new NetData { m_RequiredLayers = Layer.Road, m_SideFlagMask = movement });
            var upgradePrefab = entities.CreateEntity();
            entities.AddComponentData(upgradePrefab, default(NetData));
            entities.AddComponentData(upgradePrefab, new PlaceableNetData
            {
                m_PlacementFlags = PlacementFlags.IsUpgrade,
                m_SetUpgradeFlags = new CompositionFlags(default, default, movement),
                m_SnapDistance = 1f
            });
            var edgeComposition = entities.CreateEntity();
            entities.AddComponentData(edgeComposition, new NetCompositionData { m_Width = 16f });
            var start = entities.CreateEntity();
            var end = entities.CreateEntity();
            entities.AddComponentData(start, new Node { m_Position = curveA, m_Rotation = quaternion.identity });
            entities.AddComponentData(end, new Node { m_Position = curveD, m_Rotation = quaternion.identity });
            var edge = entities.CreateEntity();
            var endpoints = new Edge { m_Start = start, m_End = end };
            var curve = new Curve { m_Bezier = new Bezier4x3(curveA, curveB, curveC, curveD), m_Length = length };
            entities.AddComponent<Road>(edge);
            entities.AddComponentData(edge, endpoints);
            entities.AddComponentData(edge, curve);
            entities.AddComponentData(edge, new PrefabRef { m_Prefab = roadPrefab });
            entities.AddComponentData(edge, new Composition { m_Edge = edgeComposition });
            entities.AddComponentData(edge, default(Upgraded));
            var connected = new ConnectedEdge { m_Edge = edge };
            entities.AddBuffer<ConnectedEdge>(start).Add(connected);
            entities.AddBuffer<ConnectedEdge>(end).Add(connected);
            foreach (bool leftHandTraffic in new[] { false, true })
            {
                CheckRoadEndDefinition(sourceReader, edge, endpoints, curve, upgradePrefab, roadPrefab, atStart: true,
                    leftHandTraffic, remove: false, movement);
                CheckRoadEndDefinition(sourceReader, edge, endpoints, curve, upgradePrefab, roadPrefab, atStart: false,
                    leftHandTraffic, remove: true, movement);
            }

            var parallel = entities.CreateEntity();
            entities.AddComponentData(parallel, new Edge { m_Start = end, m_End = start });
            entities.GetBuffer<ConnectedEdge>(start).Add(new ConnectedEdge { m_Edge = parallel });
            parallelEdgeRejected = !NativeRoadTurnScope.HasUniqueConnection(entities, edge, start, end);
            Check(parallelEdgeRejected, "ROAD_END_PARALLEL_EDGE_ACCEPTED");
            var after = DefinitionProducerPatchProbe.ObserveRoadEndInputs();
            var definitionsAfter = DefinitionProducerPatchProbe.Observe();
            Check(after.Qualified && after.MethodSetSha256 == inputs.MethodSetSha256 && after.HarmonyMvid == inputs.HarmonyMvid &&
                definitionsAfter.Qualified && definitionsAfter.MethodSetSha256 == patch.MethodSetSha256 &&
                definitionsAfter.HarmonyMvid == patch.HarmonyMvid, "ROAD_END_PRODUCER_BINDING_CHANGED");
        }

        private void CheckRoadEndDefinition(Reader owner, Entity edge, Edge endpoints, Curve curve, Entity upgradePrefab,
            Entity roadPrefab, bool atStart, bool leftHandTraffic, bool remove, CompositionFlags.Side movement)
        {
            var entities = owner.EntityManager;
            var original = new CompositionFlags(CompositionFlags.General.Lighting,
                CompositionFlags.Side.WideSidewalk, CompositionFlags.Side.ForbidRightTurn);
            if (remove)
            {
                if (NativeRoadTurnScope.UsesLeftSlot(atStart, leftHandTraffic)) original.m_Left |= movement;
                else original.m_Right |= movement;
            }
            entities.SetComponentData(edge, new Upgraded { m_Flags = original });
            var job = Lookups(owner);
            var netData = owner.GetComponentLookup<NetData>(true);
            var composition = owner.GetComponentLookup<Composition>(true);
            var geometry = owner.GetComponentLookup<EdgeGeometry>(true);
            var prefabComposition = owner.GetComponentLookup<NetCompositionData>(true);
            var roadComposition = owner.GetComponentLookup<RoadComposition>(true);
            var borderDistricts = owner.GetComponentLookup<BorderDistrict>(true);
            var districts = owner.GetComponentLookup<District>(true);
            var auxiliary = owner.GetBufferLookup<AuxiliaryNet>(true);
            var fixedElements = owner.GetBufferLookup<FixedNetElement>(true);
            owner.JoinReads();

            var hit = Point(atStart ? curve.m_Bezier.a : curve.m_Bezier.d);
            hit.m_OriginalEntity = edge;
            hit.m_CurvePosition = atStart ? 0f : 1f;
            using var path = new NativeList<NetToolSystem.PathEdge>(1, Allocator.Temp);
            using var controls = new NativeList<ControlPoint>(4, Allocator.Temp);
            using var states = new NativeList<NetToolSystem.UpgradeState>(1, Allocator.Temp);
            using var applied = new NativeReference<NetToolSystem.AppliedUpgrade>(Allocator.Temp);
            var placeable = job.m_PlaceableData[upgradePrefab];
            NetToolSystem.CreatePath(hit, hit, path, netData[upgradePrefab], placeable, ref job.m_EdgeData,
                ref job.m_NodeData, ref job.m_CurveData, ref job.m_PrefabRefData, ref netData, ref job.m_ConnectedEdges);
            Check(path.Length == 1 && path[0].m_Entity == edge && path[0].m_Upgrade && !path[0].m_Invert, "ROAD_END_TARGET_NOT_UPGRADE");
            NetToolSystem.AddControlPoints(controls, states, applied, hit, hit, path, default, remove, leftHandTraffic, false,
                default, default, placeable, default, ref job.m_OwnerData, ref borderDistricts, ref districts, ref job.m_EdgeData,
                ref job.m_NodeData, ref job.m_CurveData, ref composition, ref job.m_UpgradedData, ref geometry, ref job.m_PrefabRefData,
                ref netData, ref job.m_NetGeometryData, ref prefabComposition, ref roadComposition, ref job.m_ConnectedEdges,
                ref job.m_SubReplacements, ref auxiliary, ref fixedElements);
            Check(controls.Length == 4 && states.Length == 1 && controls[1].m_OriginalEntity == endpoints.m_Start &&
                controls[2].m_OriginalEntity == endpoints.m_End &&
                NativeRoadTurnScope.HasUniqueConnection(entities, edge, controls[1].m_OriginalEntity, controls[2].m_OriginalEntity),
                "ROAD_END_CONTROL_PATH_AMBIGUOUS");
            Check(NativeRoadTurnScope.TryExpectedFlags(states[0], original, atStart, leftHandTraffic, movement, remove, out var expected),
                "ROAD_END_UPGRADE_OUTSIDE_REQUEST");
            using var buffer = new EntityCommandBuffer(Allocator.Temp, PlaybackPolicy.SinglePlayback);
            job.m_Mode = NetToolSystem.Mode.Replace;
            job.m_NetPrefab = upgradePrefab;
            job.m_LefthandTraffic = leftHandTraffic;
            job.m_RemoveUpgrade = remove;
            job.m_ControlPoints = controls;
            job.m_UpgradeStates = states;
            job.m_CommandBuffer = buffer;
            int beforeCount = entities.UniversalQuery.CalculateEntityCount();
            try { job.Execute(); buffer.Playback(entities); }
            catch { nativeUncertain = true; throw; }
            Check(entities.UniversalQuery.CalculateEntityCount() == beforeCount + 1, "ROAD_END_DEFINITION_COUNT");
            using var query = entities.CreateEntityQuery(ComponentType.ReadOnly<CreationDefinition>(), ComponentType.ReadOnly<Upgraded>());
            using var generated = query.ToEntityArray(Allocator.Temp);
            Check(generated.Length == 1, "ROAD_END_DEFINITION_UNAVAILABLE");
            var candidate = generated[0];
            var definition = entities.GetComponentData<CreationDefinition>(candidate);
            var course = entities.GetComponentData<NetCourse>(candidate);
            Check(definition.m_Original == edge && definition.m_Prefab == roadPrefab &&
                (definition.m_Flags & CreationFlags.Upgrade) != 0 &&
                entities.GetComponentData<Upgraded>(candidate).m_Flags == expected &&
                entities.GetComponentData<Upgraded>(edge).m_Flags == original &&
                course.m_StartPosition.m_Entity == endpoints.m_Start && course.m_EndPosition.m_Entity == endpoints.m_End,
                "ROAD_END_DEFINITION_SCOPE");
            entities.DestroyEntity(candidate);
            roadEndDefinitions++;
        }
    }
}
#endif
