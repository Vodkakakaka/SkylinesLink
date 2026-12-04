using System.Collections.Generic;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using Course = SkylinesLink.Mod.Native.ObjectDefinitionPayload.CourseDefinition;

namespace SkylinesLink.Mod.Native
{
    internal sealed class AttachedRoadNodePlan
    {
        internal const int CourseLimit = 64;
        internal readonly OwnerDefinition Owner;
        internal readonly Dictionary<float3, Entity> Prefabs = new();
        internal int Segments { get; private set; }

        private AttachedRoadNodePlan(OwnerDefinition owner) { Owner = owner; }

        internal static AttachedRoadNodePlan? Read(Course[] courses, OwnerDefinition owner)
        {
            if (courses.Length is < 1 or > CourseLimit || owner.m_Prefab == Entity.Null) return null;
            var plan = new AttachedRoadNodePlan(owner);
            foreach (var input in courses)
            {
                var creation = input.Creation;
                var course = input.Course;
                var start = course.m_StartPosition;
                var end = course.m_EndPosition;
                var curve = course.m_Curve;
                bool point = start.m_Position.Equals(end.m_Position);
                if (!input.Owner.Equals(owner) || !NativeDefinitionCommands.Detached(creation) ||
                    creation.m_Prefab == Entity.Null || creation.m_SubPrefab != Entity.Null || course.m_FixedIndex != -1 ||
                    !math.isfinite(course.m_Length) || course.m_Length < 0f || !math.all(math.isfinite(course.m_Elevation)) ||
                    !Finite(curve.a) || !Finite(curve.b) || !Finite(curve.c) || !Finite(curve.d) ||
                    point && (!curve.a.Equals(curve.b) || !curve.a.Equals(curve.c) || !curve.a.Equals(curve.d)) ||
                    !plan.Add(start, creation.m_Prefab, false, point) || !plan.Add(end, creation.m_Prefab, true, point)) return null;
                if (!point) plan.Segments++;
            }
            return plan;
        }

        private bool Add(CoursePos end, Entity prefab, bool last, bool point)
        {
            // CreateSubNet can put a shared node at a different Y from the adjusted curve end.
            var flags = point ? CoursePosFlags.IsFirst | CoursePosFlags.IsLast : last ? CoursePosFlags.IsLast : CoursePosFlags.IsFirst;
            if (end.m_Entity != Entity.Null || end.m_Flags != flags || end.m_CourseDelta != (last ? 1f : 0f) ||
                end.m_SplitPosition != 0f || !Finite(end.m_Position) || !math.all(math.isfinite(end.m_Rotation.value)) ||
                !math.all(math.isfinite(end.m_Elevation))) return false;
            if (Prefabs.TryGetValue(end.m_Position, out var expected)) return expected == prefab;
            Prefabs.Add(end.m_Position, prefab);
            return true;
        }

        private static bool Finite(float3 value) => math.all(math.isfinite(value)) && math.all(math.abs(value) <= 2000000f);
    }
}
