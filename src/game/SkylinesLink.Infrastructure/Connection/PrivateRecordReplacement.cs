using System.IO;
using System.Threading;

namespace SkylinesLink.Infrastructure.Connection
{
    internal static class PrivateRecordReplacement
    {
        private const int SharingViolation = unchecked((int)0x80070020);
        private const int UnableToRemoveDestination = unchecked((int)0x80070497);

        internal static void Replace(IPrivateStorageBoundary boundary, string prepared, string destination)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Replace(prepared, destination, null, false);
                    return;
                }
                catch (IOException error) when (attempt <= 3 &&
                    (error.HResult is SharingViolation or UnableToRemoveDestination))
                {
                    // These ReplaceFile errors leave both names in place. The same
                    // prepared data remains eligible after checking the paths again.
                    Thread.Sleep(25 * attempt);
                    boundary.ValidateDirectory();
                    boundary.ValidateFile(prepared, false);
                    boundary.ValidateFile(destination, false);
                }
            }
        }
    }
}
