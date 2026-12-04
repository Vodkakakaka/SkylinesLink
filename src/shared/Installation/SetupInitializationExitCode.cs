namespace SkylinesLink.Shared.Installation
{
    /// <summary>Specific failures returned by the bundled initialize-core command.</summary>
    public enum SetupInitializationExitCode : uint
    {
        InstallAccessDenied = 5,
        InstallLockBusy = 32
    }
}
