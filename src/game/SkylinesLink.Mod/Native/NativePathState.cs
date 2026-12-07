using Game.Pathfind;

namespace SkylinesLink.Mod.Native
{
    internal static class NativePathState
    {
        internal static string Describe(PathFlags flags)
        {
            if ((flags & PathFlags.Stuck) != 0) return "stuck";
            if ((flags & PathFlags.Failed) != 0) return "failed";
            if ((flags & (PathFlags.Pending | PathFlags.Scheduled)) != 0) return "pending";
            if ((flags & (PathFlags.Obsolete | PathFlags.CachedObsolete)) != 0) return "obsolete";
            return "noFailureFlag";
        }
    }
}
