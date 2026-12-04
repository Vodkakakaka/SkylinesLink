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

        internal static bool Matches(EntityManager entities, Entity member, TypeIndex index, object value) =>
            TypeManager.GetTypeInfo(index).IsZeroSized ||
            value.Equals(get.MakeGenericMethod(TypeManager.GetType(index)).Invoke(entities, new object[] { member }));

        private static MethodInfo Find(string name, int parameters) =>
            typeof(EntityManager).GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Single(method => method.Name == name && method.IsGenericMethodDefinition &&
                    method.GetParameters().Length == parameters && method.GetParameters()[0].ParameterType == typeof(Entity));
    }
}
