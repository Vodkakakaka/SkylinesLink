#if SKYLINESLINK_INTEGRATION_PROBE
using System;
using Game.Common;
using Game.Tools;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.NativeDefinitionCommands;
using Target = SkylinesLink.Mod.Native.NativeDefinitionCommands.Target;

namespace SkylinesLink.Mod.Native
{
    /// <summary>
    /// Version-bound debugger observation of this one native producer, never
    /// Playback. This is not a public ECS command-reader or a construction API.
    /// Area values are copied from the owner's completed buffer.
    /// </summary>
    internal static class ObjectDefinitionCommandProbe
    {
        internal static JObject Capture(ObjectDefinitionProducer producer, ObjectDefinitionInputProbe.Result input,
            ControlPoint point, out ObjectDefinitionPayload payload)
        {
            if (producer == null || input == null || !input.Complete || input.Root == Entity.Null ||
                !ReferenceEquals(producer.World, input.Source) || producer.CapturedPrefab != input.Root ||
                input.Candidates.Count > 128) throw Failure();
            ObjectDefinitionInputProbe.CandidateStatistics? selected = null;
            foreach (var candidate in input.Candidates)
                if (candidate.RootIndex == input.Root.Index && candidate.RootVersion == input.Root.Version)
                {
                    if (selected != null) throw Failure();
                    selected = candidate;
                }
            if (selected == null || !selected.Eligible || !selected.Complete || !selected.InspectedReferencesComplete) throw Failure();
            int rootSubNets = selected.RootSubNetCount, rootSubAreas = selected.RootSubAreaCount;
            int areaOutputNodeUpperBound = selected.AreaOutputNodeUpperBound;
            // This admission bound is proved from the fixed producer's complete
            // normal/new-only/single-point branch and the caller's closed input.
            // It precedes the debugger's full walk/array/boxing allocations.
            if (rootSubNets < 0 || rootSubNets > 256 || rootSubAreas < 0 || rootSubAreas > 256 ||
                areaOutputNodeUpperBound < 0 || areaOutputNodeUpperBound > 4096)
                throw Failure();
            int upperBound = 4 + 6 * rootSubNets + 5 * rootSubAreas;
            if (upperBound != selected.CommandUpperBound) throw Failure();
            var placement = ReadNew(producer, point, rootSubNets, rootSubAreas, areaOutputNodeUpperBound,
                diagnostics: true, copyAreaNodes: true);
            var observation = placement.Commands;
            var root = placement.Root;
            var rootTransform = new JObject { ["position"] = Vector(root.Object.m_Position),
                ["rotation"] = Rotation(root.Object.m_Rotation) };
            var netGeometry = new JArray();
            payload = CopyDetachedSet(input.Source, placement, netGeometry);
            var components = new JObject();
            foreach (var count in observation.ComponentCounts!) components[count.Key] = count.Value;
            return new JObject {
                ["kind"] = "native-definition-command-observation", ["commandUpperBound"] = upperBound,
                ["commandsObserved"] = observation.CommandCount, ["deferredTargets"] = observation.Targets.Count,
                ["addComponentCommands"] = observation.AddComponents, ["areaNodeBufferCommands"] = observation.AddBuffers,
                ["recordBytes"] = observation.RecordBytes, ["recordBytesAreHeapBytes"] = false,
                ["areaOutputNodeUpperBoundFromInput"] = areaOutputNodeUpperBound,
                ["bufferContentsObserved"] = placement.Areas != 0, ["areaNodesObserved"] = placement.AreaNodes, ["objectDefinitions"] = 1,
                ["netCourses"] = placement.Nets, ["areaDefinitions"] = placement.Areas, ["rootTransform"] = rootTransform,
                ["netCourseGeometryComplete"] = netGeometry.Count == placement.Nets, ["netCourseGeometry"] = netGeometry,
                ["nativeOutputsObserved"] = false,
                ["componentCommands"] = components, ["playbackCalled"] = false,
                ["scope"] = "Scoped native definitions and detached input only. Generated Temp, complete attachments, eligibility and fees are separate stages."
            };
        }

        private static ObjectDefinitionPayload CopyDetachedSet(World source, NewPlacement placement, JArray netGeometry)
        {
            var root = placement.Root;
            var courses = new ObjectDefinitionPayload.CourseDefinition[placement.Nets];
            int course = 0;
            foreach (var row in placement.Commands.Targets.Values)
            {
                if (ReferenceEquals(row, root)) continue;
                if (row.Types.Contains(typeof(NetCourse)))
                {
                    courses[course++] = new ObjectDefinitionPayload.CourseDefinition(row.Creation, row.Owner, row.Course,
                        row.Types.Contains(typeof(Game.Net.Upgraded)) ? row.Upgraded : (Game.Net.Upgraded?)null);
                    netGeometry.Add(CourseGeometry(row));
                }
            }
            return new ObjectDefinitionPayload(source, root.Creation, root.Object, courses, placement.CopyAreas());
        }

        internal static JObject CaptureRelocation(ObjectDefinitionProducer producer, RelocationDefinitionSource original, ControlPoint destination,
            out RelocationDefinitionPayload? payload)
        {
            payload = null;
            RelocationDefinitionSource.Require(producer.CapturedPrefab == original.Prefab && producer.CapturedOriginal == original.Root,
                "RELOCATION_DEFINITION_INPUT_CHANGED");
            CommandObservation observation = Read(producer, original.CommandCount, 3, diagnostics: true);
            RelocationDefinitionSource.Require(observation.CommandCount == original.CommandCount && observation.Targets.Count == 3
                && observation.AddBuffers == 0, "RELOCATION_DEFINITION_COMMAND_COUNT_CHANGED");

            Target? root = null, previousNode = null, nextNode = null;
            foreach (Target row in observation.Targets.Values)
            {
                Entity prior = row.Creation.m_Original;
                if (prior == original.Root && root == null) root = row;
                else if (prior == original.NodeEntity && previousNode == null) previousNode = row;
                else if (prior == Entity.Null && nextNode == null) nextNode = row;
                else throw new RelocationDefinitionSource.Rejection("RELOCATION_DEFINITION_UNEXPECTED_TARGET");
            }

            RelocationDefinitionSource.Require(root != null && MatchesRelocationRoot(root, original.Prefab, original.Root, destination),
                "RELOCATION_DEFINITION_BUILDING_UNQUALIFIED");
            RelocationDefinitionSource.Require(previousNode != null && previousNode.Types.Count == 3 && previousNode.Types.Contains(typeof(NetCourse))
                && Rootless(previousNode.Creation) && previousNode.Prefab == Entity.Null && previousNode.Creation.m_RandomSeed == 0
                && previousNode.Creation.m_Flags == (CreationFlags.Delete | CreationFlags.Hidden) && MatchesRetiringNode(previousNode.Course, original),
                "RELOCATION_DEFINITION_RETIRING_NODE_UNQUALIFIED");
            RelocationDefinitionSource.Require(nextNode != null && nextNode.Types.Count == original.CommandCount - 9
                && nextNode.Types.Contains(typeof(NetCourse)) && nextNode.Types.Contains(typeof(OwnerDefinition))
                && nextNode.Types.Contains(typeof(Game.Net.Upgraded)) == (original.CommandCount == 14)
                && nextNode.Upgraded.m_Flags.Equals(original.Upgrades)
                && Detached(nextNode.Creation) && Rootless(nextNode.Creation) && nextNode.Prefab == original.NodePrefab
                && nextNode.Owner.m_Prefab == original.Prefab && nextNode.Owner.m_Position.Equals(destination.m_Position)
                && nextNode.Owner.m_Rotation.Equals(destination.m_Rotation) && MatchesNewNode(nextNode.Course, original, destination),
                "RELOCATION_DEFINITION_NEW_NODE_UNQUALIFIED");

            payload = new RelocationDefinitionPayload(producer.World, original, root!.Creation, root.Object,
                previousNode!.Creation, previousNode.Course, nextNode!.Creation, nextNode.Owner, nextNode.Course,
                original.CommandCount == 14 ? nextNode.Upgraded : (Game.Net.Upgraded?)null);
            return new JObject {
                ["commands"] = observation.CommandCount, ["targets"] = observation.Targets.Count,
                ["root"] = new JArray(original.Root.Index, original.Root.Version),
                ["oldNode"] = new JArray(original.NodeEntity.Index, original.NodeEntity.Version),
                ["from"] = Vector(original.RootTransform.m_Position), ["to"] = Vector(root.Object.m_Position),
                ["oldNodePosition"] = Vector(previousNode.Course.m_StartPosition.m_Position),
                ["newNodePosition"] = Vector(nextNode.Course.m_StartPosition.m_Position),
                ["newNodeCurveStart"] = Vector(nextNode.Course.m_Curve.a),
                ["playbackCalled"] = false
            };
        }

        private static bool Rootless(CreationDefinition value) => value.m_Owner == Entity.Null
            && value.m_Attached == Entity.Null && value.m_SubPrefab == Entity.Null;

        private static bool MatchesRetiringNode(NetCourse course, RelocationDefinitionSource source)
        {
            float3 position = source.NodePose.m_Position;
            return course.m_Length == 0f && course.m_FixedIndex == -1 && course.m_Elevation.Equals(default(float2))
                && course.m_Curve.a.Equals(position) && course.m_Curve.b.Equals(position)
                && course.m_Curve.c.Equals(position) && course.m_Curve.d.Equals(position)
                && MatchesEndpoint(course.m_StartPosition, 0f) && MatchesEndpoint(course.m_EndPosition, 1f);

            bool MatchesEndpoint(CoursePos endpoint, float delta) => endpoint.m_Entity == source.NodeEntity
                && endpoint.m_Position.Equals(position) && endpoint.m_Rotation.Equals(source.NodePose.m_Rotation)
                && endpoint.m_CourseDelta == delta && endpoint.m_ParentMesh == -1 && endpoint.m_Flags == default
                && endpoint.m_Elevation.Equals(default(float2)) && endpoint.m_SplitPosition == 0f;
        }

        private static bool MatchesNewNode(NetCourse course, RelocationDefinitionSource source, ControlPoint destination)
        {
            var expected = source.ExpectedNodeAt(destination);
            var start = course.m_StartPosition;
            var end = course.m_EndPosition;
            return course.m_Length <= 0.002f && course.m_FixedIndex == -1 && start.m_Position.Equals(end.m_Position)
                && math.distancesq(start.m_Position, expected) <= 0.002f * 0.002f
                && math.distancesq(course.m_Curve.a.xz, expected.xz) <= 0.002f * 0.002f
                && course.m_Curve.a.Equals(course.m_Curve.b) && course.m_Curve.a.Equals(course.m_Curve.c)
                && course.m_Curve.a.Equals(course.m_Curve.d) && MatchesEndpoint(start, 0f) && MatchesEndpoint(end, 1f);

            bool MatchesEndpoint(CoursePos endpoint, float delta) => endpoint.m_Entity == Entity.Null
                && endpoint.m_CourseDelta == delta && endpoint.m_ParentMesh == (source.HasNodeElevation ? 0 : -1)
                && endpoint.m_Flags == (CoursePosFlags.IsFirst | CoursePosFlags.IsLast) && endpoint.m_SplitPosition == 0f;
        }

        private static JArray Vector(float3 value) => new JArray(value.x, value.y, value.z);
        private static JArray Pair(float2 value) => new JArray(value.x, value.y);
        private static JArray Rotation(quaternion value) => new JArray(value.value.x, value.value.y, value.value.z, value.value.w);
        private static JObject EntityValue(Entity value) => new JObject { ["index"] = value.Index, ["version"] = value.Version };
        private static JObject Position(CoursePos value) => new JObject {
            ["entity"] = EntityValue(value.m_Entity), ["position"] = Vector(value.m_Position),
            ["rotation"] = Rotation(value.m_Rotation), ["elevation"] = Pair(value.m_Elevation),
            ["courseDelta"] = value.m_CourseDelta, ["splitPosition"] = value.m_SplitPosition,
            ["flags"] = (uint)value.m_Flags, ["parentMesh"] = value.m_ParentMesh
        };
        private static JObject CourseGeometry(Target row)
        {
            NetCourse value = row.Course;
            // Full NetCourse plus raw identity/creation correlation. Equality
            // mirrors the native endpoint test; it is not a generated-node or
            // generated-edge classification. Buffer geometry remains opaque.
            return new JObject {
                ["target"] = EntityValue(row.DeferredEntity), ["prefab"] = EntityValue(row.Prefab),
                ["creationFlags"] = (uint)row.CreationFlags,
                ["curve"] = new JObject { ["a"] = Vector(value.m_Curve.a), ["b"] = Vector(value.m_Curve.b),
                    ["c"] = Vector(value.m_Curve.c), ["d"] = Vector(value.m_Curve.d) },
                ["elevation"] = Pair(value.m_Elevation), ["length"] = value.m_Length, ["fixedIndex"] = value.m_FixedIndex,
                ["start"] = Position(value.m_StartPosition), ["end"] = Position(value.m_EndPosition),
                ["endpointsCoincident"] = value.m_StartPosition.m_Position.Equals(value.m_EndPosition.m_Position)
            };
        }
        private static InvalidOperationException Failure() => new InvalidOperationException("OBJECT_DEFINITION_COMMANDS_UNQUALIFIED");

    }
}
#endif
