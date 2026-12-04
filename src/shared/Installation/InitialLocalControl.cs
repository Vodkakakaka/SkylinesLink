namespace SkylinesLink.Shared.Installation
{
    // The in-game Apply always activates the empty revision 1 before granting.
    // This distinct first state is sealed by the installed owner's explicit CLI command.
    internal static class InitialLocalControl
    {
        internal const long Revision = 1;
        internal const long Epoch = 1;
        internal const long GrantEpoch = 1;
        internal const int ScopeMask = 7;
    }
}
