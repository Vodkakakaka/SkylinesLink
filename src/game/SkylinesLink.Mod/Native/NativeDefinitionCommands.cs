using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using AreaNode = Game.Areas.Node;
using RoadReplacement = Game.Net.SubReplacement;

namespace SkylinesLink.Mod.Native
{
    // The fixed ECB view is bound to the reviewed Unity ABI. Only values from
    // this owner's completed buffer leave the read.
    internal static class NativeDefinitionCommands
    {
        internal static NewPlacement ReadNew(ObjectDefinitionProducer producer, ControlPoint point, int maxNets, int maxAreas,
            int maxAreaNodes, bool diagnostics = false, bool copyAreaNodes = false)
        {
            if (maxNets < 0 || maxNets > 256 || maxAreas < 0 || maxAreas > 256 ||
                maxAreaNodes < 0 || maxAreaNodes > 4096 || producer.CapturedOriginal != Entity.Null ||
                producer.CapturedFixedUpgradeOwner != Entity.Null) throw Failure();
            var commands = Read(producer, 4 + 6 * maxNets + 5 * maxAreas, 1 + maxNets + maxAreas,
                diagnostics, maxAreaNodes, copyAreaNodes);
            return RequireNew(commands, producer.CapturedPrefab, point, maxNets, maxAreas);
        }

        internal static NewPlacement RequireNew(CommandObservation commands, Entity prefab, ControlPoint point, int maxNets, int maxAreas)
        {
            Target? root = null;
            int nets = 0, areas = 0, areaNodes = 0;
            foreach (Target target in commands.Targets.Values)
            {
                if (target.Types.Contains(typeof(ObjectDefinition)))
                {
                    if (root != null || target.Types.Count != 3 || !Detached(target.Creation) ||
                        target.Creation.m_SubPrefab != Entity.Null || target.Prefab != prefab ||
                        !target.Object.m_Position.Equals(point.m_Position) || !target.Object.m_Rotation.Equals(point.m_Rotation))
                        throw Failure();
                    root = target;
                    continue;
                }
                if (!target.Types.Contains(typeof(OwnerDefinition)) || target.Owner.m_Prefab != prefab ||
                    !target.Owner.m_Position.Equals(point.m_Position) || !target.Owner.m_Rotation.Equals(point.m_Rotation))
                    throw Failure();
                if (target.Types.Contains(typeof(NetCourse)))
                {
                    bool upgraded = target.Types.Contains(typeof(Game.Net.Upgraded));
                    if (target.Types.Count != (upgraded ? 5 : 4) || !Detached(target.Creation) ||
                        target.Course.m_StartPosition.m_Entity != Entity.Null || target.Course.m_EndPosition.m_Entity != Entity.Null)
                        throw Failure();
                    nets++;
                }
                else if (target.Types.Contains(typeof(AreaNode)))
                {
                    var area = target.Creation;
                    area.m_Flags &= ~CreationFlags.Hidden;
                    if (target.Types.Count != 4 || !Detached(area) || area.m_SubPrefab != Entity.Null || target.Area.Count < 2)
                        throw Failure();
                    areas++;
                    areaNodes += target.Area.Count;
                }
                else throw Failure();
            }
            if (root == null || nets > maxNets || areas > maxAreas || commands.AddBuffers != areas) throw Failure();
            return new NewPlacement(commands, root, nets, areas, areaNodes);
        }

        internal static CommandObservation Read(ObjectDefinitionProducer producer, int upperBound, int entityBound,
            bool diagnostics = false, int? areaNodeBound = null, bool copyAreaNodes = false)
            => Read(producer.BorrowCompletedForInspection(), Abi.ForObjectDefinitions(), upperBound, entityBound,
                diagnostics, areaNodeBound, copyAreaNodes);

        internal static CommandObservation ReadFixedUpgrade(ObjectDefinitionProducer producer, int upperBound, int entityBound,
            int areaNodeBound, bool copyNewAreas, bool inspectRetention)
        {
            if (producer.CapturedFixedUpgradeOwner == Entity.Null || producer.CapturedOriginal != Entity.Null) throw Failure();
            return Read(producer.BorrowCompletedForInspection(), Abi.ForObjectDefinitions(), upperBound, entityBound,
                areaNodeBound: areaNodeBound, copyAreaNodes: copyNewAreas, acceptExistingAreaCache: true,
                retainedAreas: inspectRetention ? producer.World.EntityManager : (EntityManager?)null);
        }

        internal static Target ReadRelocationRoot(ObjectDefinitionProducer producer, ControlPoint point)
        {
            var original = producer.CapturedOriginal;
            if (original == Entity.Null || producer.CapturedFixedUpgradeOwner != Entity.Null) throw Failure();
            var commands = Read(producer, 4, 1);
            foreach (var root in commands.Targets.Values)
                if (MatchesRelocationRoot(root, producer.CapturedPrefab, original, point)) return root;
            throw Failure();
        }

        internal static bool MatchesRelocationRoot(Target root, Entity prefab, Entity original, ControlPoint point) =>
            original != Entity.Null && root.Types.Count == 3 && root.Types.Contains(typeof(ObjectDefinition)) &&
            RelocatesDetachedRoot(root.Creation, original) && root.Prefab == prefab &&
            root.Object.m_Position.Equals(point.m_Position) && root.Object.m_Rotation.Equals(point.m_Rotation) &&
            root.Object.m_LocalPosition.Equals(root.Object.m_Position) && root.Object.m_LocalRotation.Equals(root.Object.m_Rotation) &&
            root.Object.m_Elevation == point.m_Elevation && root.Object.m_ParentMesh == -1;

        internal static (CreationDefinition Creation, NetCourse Course) ReadRoad(EntityCommandBuffer buffer, Entity prefab, ControlPoint start, ControlPoint end)
        {
            return RequireRoad(Read(buffer, Abi.ForRoadDefinitions(), 4, 1), prefab, start, end);
        }

        internal static ObjectDefinitionPayload.CourseDefinition RequireRoadZoningUpgrade(EntityCommandBuffer buffer, Entity original, Entity prefab,
            Game.Net.Edge edge, Bezier4x3 curve, int fixedIndex, Game.Prefabs.CompositionFlags desired, RoadReplacement[] replacements)
        {
            var commands = Read(buffer, Abi.ForRoadDefinitions(), 6, 1, roadReplacements: replacements);
            foreach (var row in commands.Targets.Values)
                if (row.Types.Count == 5 && row.Types.Contains(typeof(NetCourse)) && row.Types.Contains(typeof(Game.Net.Upgraded)) &&
                    row.Types.Contains(typeof(RoadReplacement)) &&
                    MatchesRoadZoningUpgrade(row.Creation, row.Course, row.Upgraded, original, prefab, edge, curve, fixedIndex, desired))
                    return new ObjectDefinitionPayload.CourseDefinition(row.Creation, default, row.Course, row.Upgraded, replacements);
            throw Failure();
        }

        internal static bool MatchesRoadZoningUpgrade(CreationDefinition definition, NetCourse course, Game.Net.Upgraded upgraded,
            Entity original, Entity prefab, Game.Net.Edge edge, Bezier4x3 curve, int fixedIndex, Game.Prefabs.CompositionFlags desired) =>
            definition.m_Original == original && definition.m_Prefab == prefab && definition.m_SubPrefab == Entity.Null &&
            definition.m_Owner == Entity.Null && definition.m_Attached == Entity.Null &&
            definition.m_Flags == (CreationFlags.Align | CreationFlags.SubElevation | CreationFlags.Upgrade | CreationFlags.Parent) &&
            upgraded.m_Flags == desired && course.m_Curve.Equals(curve) && course.m_Length > 0f && course.m_Length == MathUtils.Length(curve) &&
            course.m_FixedIndex == fixedIndex && course.m_StartPosition.m_Entity == edge.m_Start && course.m_EndPosition.m_Entity == edge.m_End &&
            course.m_StartPosition.m_Position.Equals(curve.a) && course.m_EndPosition.m_Position.Equals(curve.d) &&
            course.m_StartPosition.m_CourseDelta == 0f && course.m_EndPosition.m_CourseDelta == 1f &&
            course.m_StartPosition.m_Flags == CoursePosFlags.IsFirst && course.m_EndPosition.m_Flags == CoursePosFlags.IsLast;

        internal static (CreationDefinition Creation, NetCourse Course) RequireRoad(CommandObservation commands, Entity prefab, ControlPoint start, ControlPoint end)
        {
            foreach (var row in commands.Targets.Values)
            {
                // The new SDK emits SubElevation even at zero relative elevation.
                var creation = row.Creation;
                creation.m_Flags &= ~CreationFlags.SubElevation;
                var course = row.Course;
                if (row.Types.Count == 3 && row.Types.Contains(typeof(NetCourse)) && row.Prefab == prefab &&
                    row.Creation.m_Flags == CreationFlags.SubElevation && Detached(creation) && creation.m_SubPrefab == Entity.Null &&
                    course.m_StartPosition.m_Entity == start.m_OriginalEntity && course.m_EndPosition.m_Entity == end.m_OriginalEntity &&
                    course.m_StartPosition.m_SplitPosition == start.m_CurvePosition && course.m_EndPosition.m_SplitPosition == end.m_CurvePosition &&
                    course.m_StartPosition.m_Elevation.Equals(new float2(start.m_Elevation)) &&
                    course.m_EndPosition.m_Elevation.Equals(new float2(end.m_Elevation)) &&
                    course.m_StartPosition.m_Position.Equals(start.m_Position) && course.m_EndPosition.m_Position.Equals(end.m_Position) &&
                    course.m_Curve.a.Equals(course.m_StartPosition.m_Position) && course.m_Curve.d.Equals(course.m_EndPosition.m_Position) &&
                    course.m_Length > 0f && course.m_FixedIndex == -1)
                    return (row.Creation, course);
            }
            throw Failure();
        }

        internal static SplitRoadSegment[] ReadRoadSplit(EntityCommandBuffer buffer, Entity input, CreationDefinition source, NetCourse initial)
            => RequireRoadSplit(Read(buffer, Abi.ForRoadDefinitions(), 160, 32, splitInput: input), input, source, initial);

        internal static SplitRoadSegment[] RequireRoadSplit(CommandObservation observation, Entity input, CreationDefinition source, NetCourse initial)
        {
            int count = observation.Targets.Count;
            if (count < 1 || count > 32 || !observation.Targets.ContainsKey(input.Index)) throw Failure();
            var segments = new SplitRoadSegment[count];
            var seen = new bool[count];
            foreach (var row in observation.Targets.Values)
            {
                var command = row.Creation;
                int order = unchecked(command.m_RandomSeed - source.m_RandomSeed);
                var course = row.Course;
                if (order < 0 || order >= count || seen[order] ||
                    (order == 0 ? row.DeferredEntity != input : row.DeferredEntity.Index >= 0) ||
                    !row.Types.Contains(typeof(NetCourse)) || command.m_Prefab != source.m_Prefab ||
                    command.m_Original != Entity.Null || command.m_Owner != Entity.Null || command.m_Attached != Entity.Null ||
                    row.Types.Contains(typeof(OwnerDefinition)) || command.m_SubPrefab != Entity.Null ||
                    command.m_Flags != source.m_Flags || course.m_Length <= 0f ||
                    !MatchesSplitEndpoint(course.m_StartPosition, order == 0 ? initial.m_StartPosition : default) ||
                    !MatchesSplitEndpoint(course.m_EndPosition, order == count - 1 ? initial.m_EndPosition : default) ||
                    ((course.m_StartPosition.m_Flags | course.m_EndPosition.m_Flags) & CoursePosFlags.DontCreate) != 0)
                    throw Failure();
                float from = course.m_StartPosition.m_CourseDelta, to = course.m_EndPosition.m_CourseDelta;
                if (!(from >= 0f && to <= 1f && from < to)) throw Failure();
                var curve = from == 0f && to == 1f ? course.m_Curve : MathUtils.Cut(course.m_Curve, new Bounds1(from, to));
                if (!math.all(math.isfinite(curve.a)) || !math.all(math.isfinite(curve.b)) ||
                    !math.all(math.isfinite(curve.c)) || !math.all(math.isfinite(curve.d))) throw Failure();
                segments[order] = new SplitRoadSegment(command, course, curve, row.Types.Contains(typeof(Game.Net.Upgraded)) ? row.Upgraded : null);
                seen[order] = true;
            }
            if (!MatchesEndPoint(segments[0].Curve.a, initial.m_Curve.a, initial.m_StartPosition) ||
                !MatchesEndPoint(segments[count - 1].Curve.d, initial.m_Curve.d, initial.m_EndPosition)) throw Failure();
            for (int i = 1; i < count; i++)
                if (!Near(segments[i - 1].Curve.d.xz, segments[i].Curve.a.xz)) throw Failure();
            return segments;

            static bool MatchesSplitEndpoint(CoursePos point, CoursePos expected) =>
                point.m_Entity == expected.m_Entity &&
                (expected.m_Elevation.Equals(float2.zero) || math.distancesq(point.m_Elevation, expected.m_Elevation) <= 0.0025f) &&
                (point.m_Entity == Entity.Null ||
                    point.m_SplitPosition == expected.m_SplitPosition && math.distancesq(point.m_Position, expected.m_Position) <= 0.0025f);
            static bool MatchesEndPoint(float3 actual, float3 expected, CoursePos point) =>
                point.m_Entity == Entity.Null && point.m_Elevation.Equals(float2.zero)
                    ? Near(actual.xz, expected.xz) : math.distancesq(actual, expected) <= 0.0025f;
            static bool Near(float2 a, float2 b) => math.distancesq(a, b) <= 0.0025f;
        }

        internal readonly struct SplitRoadSegment
        {
            internal readonly CreationDefinition Creation;
            internal readonly NetCourse Course;
            internal readonly Bezier4x3 Curve;
            internal readonly Game.Net.Upgraded? Upgrade;
            internal SplitRoadSegment(CreationDefinition creation, NetCourse course, Bezier4x3 curve, Game.Net.Upgraded? upgrade)
            { Creation = creation; Course = course; Curve = curve; Upgrade = upgrade; }
        }

        private static CommandObservation Read(EntityCommandBuffer buffer, Abi abi, int upperBound, int entityBound,
            bool diagnostics = false, int? areaNodeBound = null, bool copyAreaNodes = false, Entity? splitInput = null,
            bool acceptExistingAreaCache = false, RoadReplacement[]? roadReplacements = null, EntityManager? retainedAreas = null)
        {
            if (copyAreaNodes && !areaNodeBound.HasValue) throw Failure();
            object proxy = abi.Constructor.Invoke(new object[] { buffer });
            var commands = (Array)abi.Commands.GetValue(proxy)!;
            if (commands.Length < (splitInput.HasValue ? 2 : 4) || commands.Length > upperBound) throw Failure();

            var targets = new Dictionary<int, Target>();
            if (splitInput is { } input) targets.Add(input.Index, new Target { DeferredEntity = input });
            bool removedUpgrade = false;
            var counts = diagnostics ? new Dictionary<string, int>(StringComparer.Ordinal) : null;
            int addComponents = 0, addBuffers = 0;
            int remainingAreaNodes = areaNodeBound.GetValueOrDefault();
            AreaBufferLayout? areaLayout = null;
            BufferCommandLayout<LocalNodeCache>? cacheLayout = null;
            int? bufferVersion = null;
            long recordBytes = 0;
            foreach (object command in commands)
            {
                int size = abi.Int(command, "TotalSizeInBytes");
                if (size <= 0) throw Failure();
                recordBytes = checked(recordBytes + size);
                string kind = Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!) ?? "";
                Type view = command.GetType();
                if (kind == "CreateEntity" && view == abi.Create)
                {
                    int identity = abi.Int(command, "EntityIdentityIndex");
                    // The selected job interleaves each Create with its fields;
                    // it has no adjacent batch or source-archetype creation.
                    if (identity >= 0 || abi.Int(command, "BatchCount") != 1 || targets.ContainsKey(identity) ||
                        !((EntityArchetype)abi.Value(command, "EntityArchetype", typeof(EntityArchetype))).Equals(default(EntityArchetype)) ||
                        targets.Count == entityBound) throw Failure();
                    targets.Add(identity, new Target());
                    continue;
                }
                if (abi.Int(command, "BatchCount") != 1) throw Failure();
                Entity target = (Entity)abi.Value(command, "Entity", typeof(Entity));
                bool original = splitInput == target;
                if ((!original && target.Index >= 0) || !targets.TryGetValue(target.Index, out Target row)) throw Failure();
                if (!original)
                {
                    if (bufferVersion.HasValue && bufferVersion.Value != target.Version) throw Failure();
                    bufferVersion = target.Version;
                }
                row.DeferredEntity = target;
                Type component = TypeManager.GetType((TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex)));
                if (original && kind == "RemoveComponent" && view == abi.Component && component == typeof(Game.Net.Upgraded) &&
                    !removedUpgrade && !row.Types.Contains(typeof(Game.Net.Upgraded)))
                {
                    removedUpgrade = true;
                    continue;
                }
                if (kind == (original ? "SetComponent" : "AddComponent") && view == abi.Component)
                {
                    if (splitInput.HasValue && component != typeof(CreationDefinition) && component != typeof(NetCourse) &&
                        (component != typeof(Game.Net.Upgraded) || original && removedUpgrade) &&
                        (component != typeof(Updated) || original)) throw Failure();
                    if (!KnownComponent(component) || !row.Types.Add(component)) throw Failure();
                    object? value = abi.Value(command, "ComponentValue", typeof(object));
                    if (component == typeof(Updated))
                    { if (value != null) throw Failure(); }
                    else if (value == null || value.GetType() != component) throw Failure();
                    if (component == typeof(CreationDefinition))
                    {
                        var creation = (CreationDefinition)value!;
                        row.Prefab = creation.m_Prefab;
                        row.CreationFlags = creation.m_Flags;
                        row.Creation = creation;
                    }
                    else if (component == typeof(ObjectDefinition))
                    {
                        var definition = (ObjectDefinition)value!;
                        if (!math.all(math.isfinite(definition.m_Position)) || !math.all(math.isfinite(definition.m_Rotation.value)) ||
                            !math.all(math.isfinite(definition.m_LocalPosition)) || !math.all(math.isfinite(definition.m_LocalRotation.value)) ||
                            !math.all(math.isfinite(definition.m_Scale)) || !math.isfinite(definition.m_Elevation) ||
                            !math.isfinite(definition.m_Intensity) || !math.isfinite(definition.m_Age))
                            throw Failure();
                        row.Object = definition;
                    }
                    else if (component == typeof(OwnerDefinition))
                    {
                        var owner = (OwnerDefinition)value!;
                        if (!math.all(math.isfinite(owner.m_Position)) || !math.all(math.isfinite(owner.m_Rotation.value))) throw Failure();
                        row.Owner = owner;
                    }
                    else if (component == typeof(NetCourse))
                    {
                        var course = (NetCourse)value!;
                        if (!math.all(math.isfinite(course.m_Curve.a)) || !math.all(math.isfinite(course.m_Curve.b)) ||
                            !math.all(math.isfinite(course.m_Curve.c)) || !math.all(math.isfinite(course.m_Curve.d)) ||
                            !math.all(math.isfinite(course.m_Elevation)) || !math.isfinite(course.m_Length) || course.m_Length < 0 ||
                            !Finite(course.m_StartPosition) || !Finite(course.m_EndPosition)) throw Failure();
                        // Fixed unmanaged copy only: no ECB/debug-view object,
                        // buffer header, Native container or pointer is retained.
                        row.Course = course;
                    }
                    else if (component == typeof(Game.Net.Upgraded)) row.Upgraded = (Game.Net.Upgraded)value!;
                    addComponents++;
                    if (counts != null) Increment(counts, component.FullName!);
                }
                else if (!splitInput.HasValue && kind == "AddBuffer" && view == abi.Buffer)
                {
                    bool existingArea = acceptExistingAreaCache && row.Creation.m_Original != Entity.Null;
                    if (!row.Types.Add(component)) throw Failure();
                    if (component == typeof(AreaNode))
                    {
                        if (areaNodeBound.HasValue)
                        {
                            areaLayout ??= new AreaBufferLayout(abi);
                            DynamicBuffer<AreaNode> reference = default;
                            bool compare = existingArea && retainedAreas.HasValue;
                            if (compare) retainedAreas.GetValueOrDefault().TryGetBuffer(row.Creation.m_Original, true, out reference);
                            row.Area = areaLayout.Read(command, size, remainingAreaNodes, abi, copyAreaNodes && !existingArea,
                                requireClosed: !existingArea, reference: reference);
                            remainingAreaNodes -= row.Area.Count;
                            if (compare) row.ChangesArea |= !row.Area.MatchesSource;
                        }
                    }
                    else if (component == typeof(RoadReplacement) && roadReplacements != null)
                        RequireRoadReplacements(command, size, abi, roadReplacements);
                    else if (existingArea && component == typeof(LocalNodeCache) && row.Types.Contains(typeof(AreaNode)))
                    {
                        if (retainedAreas is { } entities)
                        {
                            cacheLayout ??= new BufferCommandLayout<LocalNodeCache>(abi);
                            row.ChangesArea |= !entities.TryGetBuffer<LocalNodeCache>(row.Creation.m_Original, true, out var cache) ||
                                !cacheLayout.Matches(command, size, abi, cache, (current, proposed) =>
                                    current.m_Position.Equals(proposed.m_Position) && current.m_ParentMesh == proposed.m_ParentMesh);
                        }
                    }
                    else throw Failure();
                    addBuffers++;
                    if (counts != null) Increment(counts, component.FullName!);
                }
                else throw Failure();
            }

            foreach (Target row in targets.Values)
            {
                if (!row.Types.Contains(typeof(CreationDefinition)) ||
                    !row.Types.Contains(splitInput == row.DeferredEntity ? typeof(NetCourse) : typeof(Updated))) throw Failure();
            }
            return new CommandObservation(targets, counts, commands.Length, addComponents, addBuffers, recordBytes);
        }

        internal static void RequireRoadReplacements(object command, int bytes, Abi abi, RoadReplacement[] expected)
        {
            var layout = new BufferCommandLayout<RoadReplacement>(abi);
            var header = layout.BorrowHeader(command, bytes, abi, allowEntityReferences: true);
            var allocation = Marshal.ReadIntPtr(header);
            int length = Marshal.ReadInt32(header, 8), capacity = Marshal.ReadInt32(header, 12);
            if (length != expected.Length || capacity < length || (allocation == IntPtr.Zero
                ? capacity != layout.InlineCapacity : capacity <= layout.InlineCapacity || (allocation.ToInt64() & 3) != 0)) throw Failure();
            var data = allocation == IntPtr.Zero ? IntPtr.Add(header, BufferCommandLayout<RoadReplacement>.HeaderSize) : allocation;
            for (int i = 0; i < length; i++)
                if (!Marshal.PtrToStructure<RoadReplacement>(IntPtr.Add(data, i * layout.Stride)).Equals(expected[i])) throw Failure();
        }

        private static bool KnownComponent(Type type) => type == typeof(CreationDefinition) || type == typeof(ObjectDefinition) ||
            type == typeof(Updated) || type == typeof(OwnerDefinition) || type == typeof(NetCourse) || type == typeof(Game.Net.Upgraded);
        internal static bool Detached(CreationDefinition value) => value.m_Flags == (CreationFlags)0 &&
            value.m_Original == Entity.Null && value.m_Owner == Entity.Null && value.m_Attached == Entity.Null &&
            value.m_Prefab != Entity.Null && value.m_Prefab.Index >= 0 &&
            (value.m_SubPrefab == Entity.Null || value.m_SubPrefab.Index >= 0);
        internal static bool RelocatesDetachedRoot(CreationDefinition value, Entity original) => original.Index > 0 &&
            value.m_Original == original && value.m_Flags == CreationFlags.Relocate && value.m_Prefab.Index > 0 &&
            value.m_Owner == Entity.Null && value.m_Attached == Entity.Null && value.m_SubPrefab == Entity.Null;
        private static bool Finite(CoursePos value) => math.all(math.isfinite(value.m_Position))
            && math.all(math.isfinite(value.m_Rotation.value)) && math.all(math.isfinite(value.m_Elevation))
            && math.isfinite(value.m_CourseDelta) && math.isfinite(value.m_SplitPosition);
        private static void Increment(Dictionary<string, int> values, string name)
        { values.TryGetValue(name, out int old); values[name] = old + 1; }
        private static InvalidOperationException Failure() => new InvalidOperationException("OBJECT_DEFINITION_COMMANDS_UNQUALIFIED");

        internal readonly struct AreaGeometry
        {
            internal readonly int Count;
            internal readonly float3 Min, Max;
            internal readonly AreaNode[]? Nodes;
            internal readonly bool MatchesSource;
            internal AreaGeometry(int count, float3 min, float3 max, AreaNode[]? nodes, bool matchesSource = false)
            { Count = count; Min = min; Max = max; Nodes = nodes; MatchesSource = matchesSource; }
        }

        internal sealed class BufferCommandLayout<T> where T : unmanaged, IBufferElementData
        {
            private const int HeaderOffset = 8;
            internal const int HeaderSize = 16;
            private readonly FieldInfo nodeAddress;
            private readonly MethodInfo getAddress;
            private readonly int inlineRecordBytes, componentSize;
            internal readonly int Stride, InlineCapacity;

            internal BufferCommandLayout(Abi abi)
            {
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                var ecs = typeof(EntityCommandBuffer).Assembly;
                var node = ecs.GetType("Unity.Entities.BufferHeaderNode") ?? throw Failure();
                var header = ecs.GetType("Unity.Entities.BufferHeader") ?? throw Failure();
                var command = ecs.GetType("Unity.Entities.EntityBufferCommand") ?? throw Failure();
                nodeAddress = abi.Buffer.GetField("BufferNode", BindingFlags.Instance | BindingFlags.Public) ?? throw Failure();
                getAddress = typeof(Pointer).GetMethod("GetPointerValue", fields, null, Type.EmptyTypes, null) ?? throw Failure();
                var info = TypeManager.GetTypeInfo(TypeManager.GetTypeIndex<T>());
                Stride = Marshal.SizeOf<T>();
                InlineCapacity = info.BufferCapacity;
                if (IntPtr.Size != 8 || nodeAddress.FieldType != node.MakePointerType() ||
                    getAddress.ReturnType != typeof(IntPtr) || node.GetField("TempBuffer", fields)?.FieldType != header ||
                    command.GetField("BufferNode", fields)?.FieldType != node ||
                    Marshal.OffsetOf(node, "TempBuffer").ToInt32() != HeaderOffset || Marshal.SizeOf(header) != HeaderSize ||
                    Marshal.OffsetOf(header, "Pointer").ToInt32() != 0 || Marshal.OffsetOf(header, "Length").ToInt32() != 8 ||
                    Marshal.OffsetOf(header, "Capacity").ToInt32() != 12 || info.ElementSize != Stride || InlineCapacity < 0)
                    throw Failure();
                inlineRecordBytes = checked(Marshal.OffsetOf(command, "BufferNode").ToInt32() +
                    HeaderOffset + HeaderSize + InlineCapacity * Stride);
                componentSize = info.SizeInChunk;
            }

            internal IntPtr BorrowHeader(object command, int bytes, Abi abi, bool allowEntityReferences)
            {
                if (bytes < inlineRecordBytes || (short)abi.Value(command, "ComponentSize", typeof(short)) != componentSize ||
                    !allowEntityReferences && (bool)abi.Value(command, "ValueRequiresEntityFixup", typeof(bool)) ||
                    nodeAddress.GetValue(command) is not Pointer pointer) throw Failure();
                var node = (IntPtr)getAddress.Invoke(pointer, null)!;
                if (node == IntPtr.Zero) throw Failure();
                return IntPtr.Add(node, HeaderOffset);
            }

            internal bool Matches(object command, int bytes, Abi abi, DynamicBuffer<T> expected, Func<T, T, bool> equal)
            {
                var header = BorrowHeader(command, bytes, abi, allowEntityReferences: false);
                var allocation = Marshal.ReadIntPtr(header);
                int length = Marshal.ReadInt32(header, 8), capacity = Marshal.ReadInt32(header, 12);
                if (length != expected.Length || capacity < length || (allocation == IntPtr.Zero
                    ? capacity != InlineCapacity : capacity <= InlineCapacity || (allocation.ToInt64() & 3) != 0)) return false;
                var data = allocation == IntPtr.Zero ? IntPtr.Add(header, HeaderSize) : allocation;
                for (int i = 0; i < length; i++)
                    if (!equal(expected[i], Marshal.PtrToStructure<T>(IntPtr.Add(data, i * Stride)))) return false;
                return true;
            }
        }

        internal sealed class AreaBufferLayout
        {
            private const int InlineCapacity = 4, Stride = 16;
            private readonly BufferCommandLayout<AreaNode> layout;

            internal AreaBufferLayout(Abi abi)
            {
                layout = new BufferCommandLayout<AreaNode>(abi);
                if (layout.Stride != Stride || layout.InlineCapacity != InlineCapacity) throw Failure();
            }

            internal AreaGeometry Read(object command, int bytes, int remainingNodes, Abi abi, bool copy, bool requireClosed = true,
                DynamicBuffer<AreaNode> reference = default) =>
                ReadNodes(layout.BorrowHeader(command, bytes, abi, allowEntityReferences: false), remainingNodes, copy, requireClosed, reference);

            private static AreaGeometry ReadNodes(IntPtr header, int remainingNodes, bool copy, bool requireClosed, DynamicBuffer<AreaNode> reference)
            {
                var allocation = Marshal.ReadIntPtr(header);
                int length = Marshal.ReadInt32(header, 8), capacity = Marshal.ReadInt32(header, 12);
                if (length < 2 || length > remainingNodes ||
                    (allocation == IntPtr.Zero ? length > InlineCapacity || capacity != InlineCapacity
                        : length <= InlineCapacity || capacity != Math.Max(2 * InlineCapacity, length) || (allocation.ToInt64() & 3) != 0))
                    throw Failure();
                var data = allocation == IntPtr.Zero ? IntPtr.Add(header, BufferCommandLayout<AreaNode>.HeaderSize) : allocation;
                var min = new float3(float.PositiveInfinity);
                var max = new float3(float.NegativeInfinity);
                var nodes = copy ? new AreaNode[length] : null;
                bool matchesSource = reference.IsCreated && reference.Length == length;
                float3 first = default, last = default;
                for (int index = 0; index < length; index++)
                {
                    var value = Marshal.PtrToStructure<AreaNode>(IntPtr.Add(data, index * Stride));
                    if (!math.all(math.isfinite(value.m_Position)) || !math.isfinite(value.m_Elevation)) throw Failure();
                    if (nodes != null) nodes[index] = value;
                    if (matchesSource)
                    {
                        var current = reference[index];
                        matchesSource = current.m_Position.Equals(value.m_Position) && current.m_Elevation.Equals(value.m_Elevation);
                    }
                    if (index == 0) first = value.m_Position;
                    last = value.m_Position;
                    min = math.min(min, last); max = math.max(max, last);
                }
                if (requireClosed && !first.Equals(last)) throw Failure();
                return new AreaGeometry(length, min, max, nodes, matchesSource);
            }
        }

        internal sealed class Target
        {
            internal readonly HashSet<Type> Types = new HashSet<Type>();
            internal Entity DeferredEntity;
            internal Entity Prefab;
            internal CreationFlags CreationFlags;
            internal CreationDefinition Creation;
            internal OwnerDefinition Owner;
            internal ObjectDefinition Object;
            internal NetCourse Course;
            internal Game.Net.Upgraded Upgraded;
            internal AreaGeometry Area;
            internal bool ChangesArea;
        }

        internal sealed class CommandObservation
        {
            internal readonly Dictionary<int, Target> Targets;
            internal readonly Dictionary<string, int>? ComponentCounts;
            internal readonly int CommandCount, AddComponents, AddBuffers;
            internal readonly long RecordBytes;

            internal CommandObservation(Dictionary<int, Target> targets, Dictionary<string, int>? componentCounts,
                int commandCount, int addComponents, int addBuffers, long recordBytes)
            {
                Targets = targets;
                ComponentCounts = componentCounts;
                CommandCount = commandCount;
                AddComponents = addComponents;
                AddBuffers = addBuffers;
                RecordBytes = recordBytes;
            }
        }

        internal readonly struct NewPlacement
        {
            internal readonly CommandObservation Commands;
            internal readonly Target Root;
            internal readonly int Nets, Areas, AreaNodes;

            internal NewPlacement(CommandObservation commands, Target root, int nets, int areas, int areaNodes)
            { Commands = commands; Root = root; Nets = nets; Areas = areas; AreaNodes = areaNodes; }

            internal ObjectDefinitionPayload.AreaDefinition[] CopyAreas()
            {
                if (Areas == 0) return Array.Empty<ObjectDefinitionPayload.AreaDefinition>();
                var result = new ObjectDefinitionPayload.AreaDefinition[Areas];
                int index = 0;
                foreach (var target in Commands.Targets.Values)
                    if (target.Types.Contains(typeof(AreaNode)))
                        result[index++] = new ObjectDefinitionPayload.AreaDefinition(target.Creation, target.Owner,
                            target.Area.Nodes ?? throw Failure());
                if (index != result.Length) throw Failure();
                return result;
            }

            internal ObjectDefinitionPayload.CourseDefinition[] CopyCourses()
            {
                var result = new ObjectDefinitionPayload.CourseDefinition[Nets];
                int index = 0;
                foreach (var target in Commands.Targets.Values)
                    if (target.Types.Contains(typeof(NetCourse)))
                        result[index++] = new ObjectDefinitionPayload.CourseDefinition(target.Creation, target.Owner, target.Course,
                            target.Types.Contains(typeof(Game.Net.Upgraded)) ? target.Upgraded : null);
                if (index != result.Length) throw Failure();
                return result;
            }
        }

        internal sealed class Abi
        {
            internal readonly ConstructorInfo Constructor;
            internal readonly PropertyInfo Commands;
            internal readonly FieldInfo CommandType;
            internal readonly Type Create, Component, Buffer;
            internal Abi() : this(NativeConstructionBuild.Entities(typeof(EntityCommandBuffer).Module)) { }
            internal static Abi ForObjectDefinitions() => new Abi(NativeConstructionBuild.ObjectDefinitions);
            internal static Abi ForRoadDefinitions() => new Abi(NativeConstructionBuild.RoadDefinitions);
            internal static Abi ForAttachedAreaGeneration() => new Abi(NativeConstructionBuild.AttachedAreaGeneration);
            internal static Abi ForDirectObjectGeneration() => new Abi(NativeConstructionBuild.DirectObjectGeneration);
            internal static Abi ForDirectObjectApply() => new Abi(NativeConstructionBuild.DirectObjectApply);
            internal static Abi ForZoneApply() => new Abi(NativeConstructionBuild.ZoneApply);
#if SKYLINESLINK_INTEGRATION_PROBE
            internal static Abi ForRouteOutputPlayback() => new Abi(NativeConstructionBuild.RouteOutputPlayback);
#endif

            private Abi(bool supported)
            {
                if (!supported) throw Failure();
                Type basic = Nested("BasicCommandView"), proxy = Nested("EntityCommandBufferDebugView");
                Create = Nested("CreateCommandView"); Component = Nested("EntityComponentCommandView"); Buffer = Nested("EntityBufferCommandView");
                Constructor = proxy.GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(EntityCommandBuffer) }, null)
                    ?? throw Failure();
                Commands = proxy.GetProperty("Commands", BindingFlags.Public | BindingFlags.Instance) ?? throw Failure();
                CommandType = basic.GetField("CommandType", BindingFlags.Public | BindingFlags.Instance) ?? throw Failure();
                if (Commands.PropertyType != basic.MakeArrayType() || Commands.GetGetMethod(false) == null ||
                    !CommandType.FieldType.IsEnum || CommandType.FieldType.Assembly != typeof(EntityCommandBuffer).Assembly) throw Failure();
            }
            private static Type Nested(string name) => typeof(EntityCommandBuffer).GetNestedType(name, BindingFlags.NonPublic) ?? throw Failure();
            internal int Int(object value, string name) => (int)Value(value, name, typeof(int));
            internal object Value(object value, string name, Type expected)
            {
                FieldInfo field = value.GetType().GetField(name, BindingFlags.Public | BindingFlags.Instance) ?? throw Failure();
                if (field.FieldType != expected || field.Module != typeof(EntityCommandBuffer).Module) throw Failure();
                return field.GetValue(value)!;
            }
        }
    }
}
