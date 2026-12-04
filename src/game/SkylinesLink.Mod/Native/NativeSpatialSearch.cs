using System;
using Colossal.Mathematics;
using SkylinesLink.Application.Observation;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    internal struct NativeSpatialSearch
    {
        private const int NodeLimit = 512, ItemLimit = 256;
        private readonly Bounds3 bounds;
        private int nodes, items;

        internal NativeSpatialSearch(EntitySearchBounds requested)
        {
            var (min, max) = (requested.Min, requested.Max);
            bounds = new Bounds3(new float3((float)min.X, (float)min.Y, (float)min.Z),
                new float3((float)max.X, (float)max.Y, (float)max.Z));
            nodes = items = 0;
        }

        internal bool IntersectBranch(Bounds3 branch)
        {
            if (++nodes > NodeLimit) throw new ScanLimit("WORK_LIMIT");
            return math.all(branch.min.xz <= bounds.max.xz) && math.all(bounds.min.xz <= branch.max.xz);
        }

        internal bool IntersectItem(Bounds3 box, out bool valid)
        {
            if (++items > ItemLimit) throw new ScanLimit("WORK_LIMIT");
            valid = math.all(box.min >= -2000000f) && math.all(box.max <= 2000000f) && math.all(box.min <= box.max);
            return valid && math.all(bounds.min <= box.max) && math.all(box.min <= bounds.max);
        }

        internal sealed class ScanLimit : Exception
        {
            internal ScanLimit(string code) { Code = code; }
            internal string Code { get; }
        }
    }
}
