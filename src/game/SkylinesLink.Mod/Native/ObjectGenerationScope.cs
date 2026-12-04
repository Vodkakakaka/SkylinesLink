using System;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    // Filters disabled, short-lived inputs in the current World.
    public struct ObjectGenerationScope : ISharedComponentData, IEquatable<ObjectGenerationScope>
    {
        public int Value;
        public bool Equals(ObjectGenerationScope other) => Value == other.Value;
        public override bool Equals(object? value) => value is ObjectGenerationScope other && Equals(other);
        public override int GetHashCode() => Value;
    }
}
