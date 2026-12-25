using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Reflection;
using Colossal.UI.Binding;
using Game.SceneFlow;
using SkylinesLink.Contracts;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    // Only adapters supply member names. Never look up a type or member from client input.
    // Resolve from the live provider instance, without loading or referencing a second DLL.
    internal static class ModApi
    {
        internal readonly struct Window
        {
            internal readonly int Offset;
            internal readonly int End;
            internal readonly ModPage? Next;

            internal Window(ModPage? page, int revision, int total)
            {
                Offset = (int)(page?.Offset ?? 0);
                if (page != null && (page.Revision != revision || page.Offset >= total))
                    throw new ModUnavailable("MOD_CATALOG_CHANGED");
                End = Math.Min(total, Offset + 6);
                Next = End == total ? null : new ModPage { Offset = End, Revision = revision };
            }
        }

        internal static Type TypeOf(Assembly assembly, string name) =>
            assembly.GetType(name, false) ?? throw new TypeLoadException(name);

        internal static object SystemOf(World world, Assembly assembly, string name) =>
            world.GetExistingSystemManaged(TypeOf(assembly, name)) ?? throw new ModUnavailable("MOD_SYSTEM_UNAVAILABLE");

        internal static object ProviderSettings(Assembly assembly, string mod)
        {
            var instance = Get<object>(TypeOf(assembly, mod), "Instance");
            return instance.GetType().GetProperty("Settings", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(instance) ?? throw new ModUnavailable("MOD_SETTINGS_UNAVAILABLE");
        }

        internal static object Bound(object system, string field)
        {
            var binding = system.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(system)
                ?? throw new ModUnavailable("MOD_BINDING_UNAVAILABLE");
            return Get<object>(binding, "Value");
        }

        internal static object? Read(object from, string member)
        {
            var type = from as Type ?? from.GetType();
            var flags = BindingFlags.Public | (from is Type ? BindingFlags.Static : BindingFlags.Instance);
            if (type.GetProperty(member, flags) is { } property && property.GetGetMethod() != null)
                return property.GetValue(from is Type ? null : from);
            if (type.GetField(member, flags) is { } field) return field.GetValue(from is Type ? null : from);
            throw new MissingMemberException(type.FullName, member);
        }

        internal static T Get<T>(object from, string member) => Read(from, member) is T value
            ? value : throw new ModUnavailable("MOD_VALUE_UNAVAILABLE");

        internal static string? Label(object? from, string member, int limit = 128)
        {
            if (from == null) return null;
            var value = Read(from, member) as string;
            return string.IsNullOrWhiteSpace(value) || value!.Length > limit ? null : value;
        }

        internal static string? Name(object? from, string member) => from == null ? null : Read(from, member)?.ToString();

        internal static object? Call(object target, string name, params object?[] args)
        {
            var type = target as Type ?? target.GetType();
            var flags = BindingFlags.Public | (target is Type ? BindingFlags.Static : BindingFlags.Instance);
            var method = type.GetMethod(name, flags) ?? throw new MissingMethodException(type.FullName, name);
            return method.Invoke(target is Type ? null : target, args);
        }

        // Invoke only the reviewed provider's registered, live UI callback.
        // Some providers wrap handlers in generated closures from the same assembly.
        internal static T Callback<T>(Assembly provider, string group, string name, object? target = null) where T : Delegate
        {
            var bindings = GameManager.instance.userInterface?.bindings.bindings
                ?? throw new ModUnavailable("MOD_UI_UNAVAILABLE");
            T? found = null;
            foreach (var entry in bindings)
            {
                if (entry is not BindingBase binding || binding.group != group || binding.name != name) continue;
                // Traffic exposes overlayMode as both an event stream and a trigger.
                if (binding is RawEventBindingBase) continue;
                if (found != null || !binding.attached || binding is RawTriggerBindingBase { active: false } ||
                    binding.GetType().GetField("m_Callback", BindingFlags.Instance | BindingFlags.NonPublic |
                        BindingFlags.DeclaredOnly)?.GetValue(binding) is not T callback ||
                    callback.Method.DeclaringType?.Assembly != provider || callback.GetInvocationList().Length != 1 ||
                    target != null && !ReferenceEquals(callback.Target, target))
                    throw new ModUnavailable("MOD_BINDING_CHANGED");
                found = callback;
            }
            return found ?? throw new ModUnavailable("MOD_BINDING_UNAVAILABLE");
        }

        internal static int EnumIndex(object value, string desired)
        {
            var type = value.GetType();
            if (!type.IsEnum || !Enum.IsDefined(type, desired)) throw new ModUnavailable("MOD_OPTION_UNAVAILABLE");
            return Convert.ToInt32(Enum.Parse(type, desired));
        }

        internal static bool Change<T>(ModCall call, T current, T expected, T desired)
        {
            if (!EqualityComparer<T>.Default.Equals(current, expected)) throw new ModUnavailable("MOD_VALUE_CHANGED");
            if (!EqualityComparer<T>.Default.Equals(current, desired)) return true;
            call.Finish("MOD_ALREADY_SET", "unchanged");
            return false;
        }

        internal static IEnumerable<object> Items(object collection)
        {
            foreach (var item in (IEnumerable)collection)
                if (item != null) yield return item;
        }

        internal static int Count(object owner, string member) => Read(owner, member) is ICollection values ? values.Count : 0;

        internal static Entity Resolve(ModEntity value) => new() { Index = (int)value.Index, Version = (int)value.Version };
        internal static ModEntity Ref(Entity value) => new() { Index = value.Index, Version = value.Version };
        internal static ModVector Vector(Unity.Mathematics.float3 p) => new() { X = p.x, Y = p.y, Z = p.z };
        internal static string Id(Entity value) => FormattableString.Invariant($"{value.Index}:{value.Version}");

        internal static string Digest(MemoryStream bytes)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(bytes.GetBuffer(), 0, (int)bytes.Length))
                .Replace("-", "").ToLowerInvariant();
        }

        // Short-lived read cursors only. Writes independently verify the live object and expected state.
        internal static int Revision(IEnumerable<string> entries)
        {
            int revision = 17;
            foreach (string entry in entries)
                revision = unchecked(revision * 31 + StringComparer.Ordinal.GetHashCode(entry));
            return revision & int.MaxValue;
        }
    }

    internal sealed class ModUnavailable : Exception
    {
        internal ModUnavailable(string reason) : base(reason) { }
    }
}
