using Game.Tools;
using Unity.Entities;
#if SKYLINESLINK_INTEGRATION_PROBE
using System;
using Unity.Mathematics;
#endif
using AreaNode = Game.Areas.Node;

namespace SkylinesLink.Mod.Native
{
    // The detached new object's native values and complete direct definitions.
    // No alias to the command buffer crosses this handoff.
    internal sealed class ObjectDefinitionPayload
    {
        internal readonly World Source;
        internal readonly CreationDefinition RootCreation;
        internal readonly ObjectDefinition RootObject;
        internal readonly AreaDefinition[] Areas;
#if SKYLINESLINK_INTEGRATION_PROBE
        internal readonly CourseDefinition[] Courses = Array.Empty<CourseDefinition>();
        internal CreationDefinition CourseCreation => Courses[0].Creation;
        internal OwnerDefinition CourseOwner => Courses[0].Owner;
        internal NetCourse Course => Courses[0].Course;

        internal bool IsSinglePointCourse
        {
            get
            {
                if (Courses.Length != 1 || Areas.Length != 0 || Courses[0].Upgrades.HasValue) return false;
                // The native node producer chooses its single-node branch by
                // endpoint equality. The sampled length can retain round-off
                // when a constant Bézier is translated off the origin.
                var position = Course.m_StartPosition.m_Position;
                var curve = Course.m_Curve;
                return math.all(math.isfinite(position))
                    && Course.m_StartPosition.m_Entity == Entity.Null && Course.m_EndPosition.m_Entity == Entity.Null
                    && Course.m_EndPosition.m_Position.Equals(position)
                    && curve.a.Equals(position) && curve.b.Equals(position)
                    && curve.c.Equals(position) && curve.d.Equals(position)
                    && math.isfinite(Course.m_Length) && Course.m_Length >= 0f;
            }
        }

        internal ObjectDefinitionPayload(World source, CreationDefinition rootCreation, ObjectDefinition rootObject,
            CourseDefinition[] courses, AreaDefinition[] areas) : this(source, rootCreation, rootObject, areas)
        { Courses = courses; }
#endif

        internal readonly struct CourseDefinition
        {
            internal readonly CreationDefinition Creation;
            internal readonly OwnerDefinition Owner;
            internal readonly NetCourse Course;
            internal readonly Game.Net.Upgraded? Upgrades;
            internal readonly Game.Net.SubReplacement[]? Replacements;

            internal CourseDefinition(CreationDefinition creation, OwnerDefinition owner, NetCourse course, Game.Net.Upgraded? upgrades,
                Game.Net.SubReplacement[]? replacements = null)
            { Creation = creation; Owner = owner; Course = course; Upgrades = upgrades; Replacements = replacements; }
        }

        internal ObjectDefinitionPayload(World source, CreationDefinition rootCreation, ObjectDefinition rootObject, AreaDefinition[] areas)
        { Source = source; RootCreation = rootCreation; RootObject = rootObject; Areas = areas; }

        internal readonly struct AreaDefinition
        {
            internal readonly CreationDefinition Creation;
            internal readonly OwnerDefinition Owner;
            internal readonly AreaNode[] Nodes;

            internal AreaDefinition(CreationDefinition creation, OwnerDefinition owner, AreaNode[] nodes)
            { Creation = creation; Owner = owner; Nodes = nodes; }
        }
    }
}
