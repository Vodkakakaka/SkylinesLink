using System;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeGameBuild
    {
        // Game module with the reviewed main-loop, dispatcher and LateUpdate ordering.
        internal static readonly Guid ReviewedUpdateOrder = new Guid("46198354d4f94d23bf327e3c085d8b92");
        internal static readonly Guid ParkAdventures = new Guid("a60b64069c4247a2b6fefc4cb2d36e3d");

        internal static bool SupportsSimulationBatches(Guid module) =>
            module == ReviewedUpdateOrder || module == ParkAdventures;
    }
}
