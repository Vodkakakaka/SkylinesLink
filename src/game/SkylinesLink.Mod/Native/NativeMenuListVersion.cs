using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeMenuListVersion<T>
    {
        private readonly ConditionalWeakTable<List<T>, Witness> versions = new ConditionalWeakTable<List<T>, Witness>();

        internal string Read(List<T> list) => versions.GetValue(list, value => new Witness(value)).Read(list);

        private sealed class Witness
        {
            private List<T>.Enumerator enumerator;
            private string version = Guid.NewGuid().ToString("N");

            internal Witness(List<T> list) { enumerator = list.GetEnumerator(); }

            internal string Read(List<T> list)
            {
                // Stock bindings rebuild lists in place. A copied enumerator checks their mutation stamp.
                // The weak table releases a replaced list and its witness together.
                var probe = enumerator;
                try { probe.MoveNext(); }
                catch (InvalidOperationException)
                {
                    enumerator = list.GetEnumerator();
                    version = Guid.NewGuid().ToString("N");
                }
                return version;
            }
        }
    }
}
