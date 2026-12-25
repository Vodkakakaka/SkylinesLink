using System;
using Colossal.Entities;
using System.Linq;
using System.Reflection;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeComponentValues
    {
        private static readonly MethodInfo set = Find(nameof(EntityManager.SetComponentData), 2);
        private static readonly MethodInfo get = Find(nameof(EntityManager.GetComponentData), 1);

        internal static void Write(EntityManager entities, Entity member, TypeIndex index, object value)
        {
            if (!TypeManager.GetTypeInfo(index).IsZeroSized)
                set.MakeGenericMethod(TypeManager.GetType(index)).Invoke(entities, new[] { (object)member, value });
        }

        internal static object? Read(EntityManager entities, Entity member, Type type) =>
            entities.HasComponent(member, ComponentType.ReadOnly(type))
                ? get.MakeGenericMethod(type).Invoke(entities, new object[] { member }) : null;

        // A provider's component type belongs to its loaded assembly. Copy a read-only
        // buffer on the game thread, never hand a live DynamicBuffer to a caller.
        internal static Array Buffer(EntityManager entities, Entity member, Type type) =>
            (Array)typeof(NativeComponentValues).GetMethod(nameof(Copy), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(type).Invoke(null, new object[] { entities, member })!;

        private static T[] Copy<T>(EntityManager entities, Entity member) where T : unmanaged, IBufferElementData
        {
            if (!entities.TryGetBuffer<T>(member, true, out var buffer)) return Array.Empty<T>();
            var rows = new T[buffer.Length];
            for (int i = 0; i < rows.Length; i++) rows[i] = buffer[i];
            return rows;
        }

        internal static bool Matches(EntityManager entities, Entity member, TypeIndex index, object value) =>
            TypeManager.GetTypeInfo(index).IsZeroSized ||
            value.Equals(get.MakeGenericMethod(TypeManager.GetType(index)).Invoke(entities, new object[] { member }));

        private static MethodInfo Find(string name, int parameters) =>
            typeof(EntityManager).GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Single(method => method.Name == name && method.IsGenericMethodDefinition &&
                    method.GetParameters().Length == parameters && method.GetParameters()[0].ParameterType == typeof(Entity));
    }
}
