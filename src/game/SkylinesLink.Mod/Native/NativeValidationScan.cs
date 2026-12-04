using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Collections;
using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Simulation;
using Game.Tools;
using Unity.Entities;
using Unity.Jobs;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeValidationScan
    {
        internal static bool KnownType(ErrorType type) => type > ErrorType.None && type < ErrorType.Count;

        internal static string? Severity(ErrorSeverity severity) => severity switch {
            ErrorSeverity.Override => "override", ErrorSeverity.Warning => "warning", ErrorSeverity.Error => "error",
            ErrorSeverity.Cancel => "cancel", ErrorSeverity.CancelError => "cancel-error", _ => null,
        };

        internal static MethodBase[]? PatchSites(Type kernel, params MethodBase?[] extra)
        {
            const BindingFlags declared = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static |
                BindingFlags.Public | BindingFlags.NonPublic;
            var methods = new List<MethodBase>(kernel.GetMethods(declared));
            foreach (string name in new[] { "ObjectIterator", "NetIterator", "AreaIterator" })
            {
                if (kernel.GetNestedType(name, BindingFlags.NonPublic) is not { } iterator) return null;
                methods.AddRange(iterator.GetMethods(declared));
            }
            var writer = typeof(JobHandle).MakeByRefType();
            var ports = new[] {
                typeof(Game.Objects.SearchSystem).GetMethod("GetStaticSearchTree", new[] { typeof(bool), writer }),
                typeof(Game.Net.SearchSystem).GetMethod("GetNetSearchTree", new[] { typeof(bool), writer }),
                typeof(Game.Areas.SearchSystem).GetMethod("GetSearchTree", new[] { typeof(bool), writer }),
                typeof(WaterSystem).GetMethod("GetSurfaceData", new[] { writer }),
                typeof(TerrainSystem).GetMethod("GetHeightData", new[] { typeof(bool) }),
                (MethodBase?)typeof(ValidationSystem.EntityData).GetConstructor(new[] { typeof(SystemBase) }),
            };
            foreach (var port in ports)
            {
                if (port == null) return null;
                methods.Add(port);
            }
            foreach (var method in extra)
            {
                if (method == null) return null;
                methods.Add(method);
            }
            return methods.ToArray();
        }

        internal static void RequireOwnerPath(EntityManager entities, Entity entity)
        {
            for (int i = 0; i < 16; i++)
            {
                if (!entities.Exists(entity)) throw new Unsupported();
                if (!entities.TryGetComponent<Owner>(entity, out var owner) || owner.m_Owner == Entity.Null) return;
                entity = owner.m_Owner;
            }
            throw new Unsupported();
        }

        internal static void Scan<T>(NativeQuadTree<T, QuadTreeBoundsXZ> tree, Bounds3 bounds, Action<T, QuadTreeBoundsXZ> admit)
            where T : unmanaged, IEquatable<T>
        {
            var visitor = new Visitor<T>(bounds.xz, admit);
            tree.Iterate(ref visitor);
        }

        private struct Visitor<T> : INativeQuadTreeIterator<T, QuadTreeBoundsXZ> where T : unmanaged, IEquatable<T>
        {
            private readonly Bounds2 box;
            private readonly Action<T, QuadTreeBoundsXZ> admit;
            private int nodes, items;
            internal Visitor(Bounds2 box, Action<T, QuadTreeBoundsXZ> admit)
            { this.box = box; this.admit = admit; nodes = items = 0; }
            public bool Intersect(QuadTreeBoundsXZ bounds)
            {
                if (++nodes > 512) throw new TooMuchWork();
                return MathUtils.Intersect(box, bounds.m_Bounds.xz);
            }
            public void Iterate(QuadTreeBoundsXZ bounds, T item)
            {
                if (++items > 512) throw new TooMuchWork();
                if (MathUtils.Intersect(box, bounds.m_Bounds.xz)) admit(item, bounds);
            }
        }

        internal sealed class TooMuchWork : Exception { }
        internal sealed class Unsupported : Exception { }
    }
}
