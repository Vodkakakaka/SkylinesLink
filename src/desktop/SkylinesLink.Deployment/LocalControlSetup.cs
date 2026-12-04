using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using SkylinesLink.Deployment.Generated;
using SkylinesLink.Shared.Installation;

namespace SkylinesLink.Deployment;

[SupportedOSPlatform("windows")]
internal static class LocalControlSetup
{
    internal enum Outcome { Applied, ExistingConnection, CoreMismatch, GameRunning }

    internal static Outcome Apply(CorePackage package, string environment, string profile, string executable)
    {
        package.RequireCompletePayload();
        string packagedLauncher = package.RequireFile("desktop/launcher/SkylinesLink.Launcher.exe");
        CorePackage.RejectReparseAncestors(executable);
        using var actual = File.OpenRead(executable);
        using var expected = File.OpenRead(packagedLauncher);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(actual), SHA256.HashData(expected)))
            return Outcome.CoreMismatch;

        string root = CorePackage.EnvironmentRoot(environment);
        using var activation = package.HoldActivation(root);
        using var slot = GameInstallTargets.AcquireCreationSlot();
        CorePackage.RequireNoPendingLocalUpdate(root);
        if (GameInstallTargets.IsGameRunning()) return Outcome.GameRunning;
        return PublishFirstUse(root, environment, profile) ? Outcome.Applied : Outcome.ExistingConnection;
    }

    internal static bool PublishFirstUse(string root, string environment, string profile)
    {
        CorePackage.ValidateIdentifier(profile);
        if (CorePackage.NormalizeEnvironment(environment) != environment)
            throw new ArgumentException("The environment must be canonical.", nameof(environment));
        string connection = Path.Combine(root, "connection");
        CorePackage.RejectReparseAncestors(connection);
        if (Exists(connection)) return false;

        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("The local connection owner is unavailable.");
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var directorySecurity = new DirectorySecurity();
        var fileSecurity = new FileSecurity();
        directorySecurity.SetAccessRuleProtection(true, false);
        directorySecurity.SetOwner(user);
        fileSecurity.SetAccessRuleProtection(true, false);
        fileSecurity.SetOwner(user);
        foreach (var sid in new[] { user, system })
        {
            directorySecurity.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            fileSecurity.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
        }

        string staging = Path.Combine(root, "connection-setup-" + Guid.NewGuid().ToString("N"));
        WindowsPrivateCreation.Directory(staging, directorySecurity);
        string authorization = Path.Combine(staging, "authorization.json");
        string authorityLock = Path.Combine(staging, "authority.lock");
        bool published = false;
        try
        {
            using (var file = WindowsPrivateCreation.File(authorityLock, fileSecurity))
                WindowsPrivateCreation.FlushToDisk(file);
            using (var file = WindowsPrivateCreation.File(authorization, fileSecurity))
            {
                using (var writer = new Utf8JsonWriter(file))
                    DeploymentContract.WriteAuthorizationSnapshotV2(writer, new AuthorizationSnapshotV2 {
                        FormatVersion = 2, ProductId = "skylineslink", EnvironmentId = environment,
                        RecordRevision = InitialLocalControl.Revision, AuthorityEpoch = InitialLocalControl.Epoch,
                        Profiles = [new() {
                            ProfileId = profile, ProfileInstanceId = Guid.NewGuid().ToString("N"),
                            GrantEpoch = InitialLocalControl.GrantEpoch, ScopeMask = InitialLocalControl.ScopeMask,
                            InternalToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),
                            ExternalHttpToken = null,
                        }],
                    });
                WindowsPrivateCreation.FlushToDisk(file);
            }

            try { Directory.Move(staging, connection); }
            catch (IOException) when (Exists(connection)) { return false; }
            published = true;
            return true;
        }
        finally
        {
            if (!published)
            {
                File.Delete(authorization);
                File.Delete(authorityLock);
                Directory.Delete(staging);
            }
        }
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
    }
}
