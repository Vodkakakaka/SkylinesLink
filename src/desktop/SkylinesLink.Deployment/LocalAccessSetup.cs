using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Threading.Tasks;
using SkylinesLink.Application.Operations;
using SkylinesLink.Deployment.Generated;
using SkylinesLink.Shared.Installation;

namespace SkylinesLink.Deployment;

internal readonly record struct LocalAccessStatus(string Status, GrantScope Scope = GrantScope.None, bool Http = false);

[SupportedOSPlatform("windows")]
internal static class LocalAccessSetup
{
    internal enum Outcome
    {
        Applied, GameRunning, NotRunning, MultipleGames, Busy, CoreMismatch, UpdateIncomplete,
        ExistingConnection, SetupRequired, PendingFirstUse, CheckJournal
    }

    internal static async Task<LocalAccessStatus> InspectAsync(CorePackage package, string environment, string profile)
    {
        string root = CorePackage.EnvironmentRoot(environment);
        using var activation = package.HoldActivation(root);
        if (!Exists(Path.Combine(root, "connection"))) return new("unconfigured");
        return await HistoryReader.ReadLocalAccessAsync(environment, profile).ConfigureAwait(false);
    }

    internal static Outcome Prepare(CorePackage package, string environment, string profile, string executable,
        GrantScope? requested, bool firstUse, out int processId)
    {
        processId = 0;
        package.RequireCompletePayload();
        CorePackage.RejectReparseAncestors(executable);
        using var actual = File.OpenRead(executable);
        if (!package.MatchesLauncher(actual)) return Outcome.CoreMismatch;

        string root = CorePackage.EnvironmentRoot(environment);
        using var activation = package.HoldActivation(root);
        using var slot = GameInstallTargets.TryAcquireCreationSlot();
        if (slot == null) return Outcome.Busy;
        if (CorePackage.HasPendingLocalUpdate(root)) return Outcome.UpdateIncomplete;
        var games = GameInstallTargets.GameProcessIds();
        if (games.Length > 1) return Outcome.MultipleGames;
        if (games.Length == 1)
        {
            processId = games[0];
            return Outcome.GameRunning;
        }
        if (requested is not GrantScope scope) return Outcome.NotRunning;
        if (!Exists(Path.Combine(root, "connection")))
        {
            if (!firstUse) return Outcome.SetupRequired;
            return PublishFirstUse(root, environment, profile, scope)
                ? Outcome.Applied : Outcome.ExistingConnection;
        }
        return ChangeOffline(root, environment, profile, scope, firstUse);
    }

    internal static bool PublishFirstUse(string root, string environment, string profile, GrantScope scope)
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
                Write(file, AuthorizationState.Prepare(environment, profile, scope, Credential()));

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

    // The creation mutex is thread-affine. Keep the whole offline transaction
    // synchronous and acquire the same exclusive authority lease as the game.
    private static Outcome ChangeOffline(string root, string environment, string profile, GrantScope scope, bool firstUse)
    {
        using var files = new HistoryFiles(environment);
        _ = files.OpenAuthorityLock();
        var snapshot = files.OpenAuthorization();
        if (snapshot.Length is < 1 or > 65536) throw new HistoryReadException(HistoryReadCode.CorruptStore);
        var bytes = new byte[(int)snapshot.Length];
        AuthorizationState current;
        try
        {
            snapshot.ReadExactly(bytes);
            current = HistoryReader.ReadAuthorization(bytes, environment);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        files.Recheck();
        string directory = Path.Combine(root, "connection");
        // No prepared grant can have published business history. Preserve both
        // records if an older store was mixed into this connection directory.
        if ((current.IsInitialBaseline || current.IsPreparedLocalAccess) && Exists(Path.Combine(directory, "operations.history")))
            return Outcome.CheckJournal;
        AuthorizationState next;
        if (firstUse)
        {
            if (!current.IsInitialBaseline) return Outcome.ExistingConnection;
            // Only the game owner can distinguish an empty journal from an
            // incompatible or incomplete one. Never change those records here.
            if (Exists(Path.Combine(directory, "operations.journal")))
                return Outcome.CheckJournal;
            next = AuthorizationState.Prepare(environment, profile, scope, Credential(), AuthorizationState.Next(current.RecordRevision));
        }
        else
        {
            if (current.IsInitialBaseline) return Outcome.SetupRequired;
            if (current.IsPreparedLocalAccess && current.Find(profile) == null) return Outcome.PendingFirstUse;
            next = scope == GrantScope.None ? current.Revoke(profile) : current.SetAccess(profile, scope, null, Credential);
            if (ReferenceEquals(current, next)) return Outcome.Applied;
            if (current.IsPreparedLocalAccess)
                next = new AuthorizationState(environment, next.RecordRevision, next.RecordRevision, next.Profiles);
        }

        string temporary = Path.Combine(directory, "authorization-" + Guid.NewGuid().ToString("N") + ".tmp");
        using var staged = WindowsPrivateCreation.File(temporary, snapshot.GetAccessControl());
        try
        {
            Write(staged, next);
            files.Recheck();
            snapshot.Dispose();
            HeldFile.Rename(staged.SafeFileHandle, Path.Combine(directory, "authorization.json"), replaceExisting: true);
        }
        catch
        {
            HeldFile.MarkForRemoval(staged.SafeFileHandle);
            throw;
        }
        return Outcome.Applied;
    }

    private static string Credential() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    private static void Write(FileStream file, AuthorizationState state)
    {
        using (var writer = new Utf8JsonWriter(file))
            DeploymentContract.WriteAuthorizationSnapshotV2(writer, new AuthorizationSnapshotV2 {
                FormatVersion = 2, ProductId = "skylineslink", EnvironmentId = state.EnvironmentId,
                RecordRevision = state.RecordRevision, AuthorityEpoch = state.AuthorityEpoch,
                Profiles = state.Profiles.Select(p => new AuthorizationSnapshotV2ProfilesItem {
                    ProfileId = p.ProfileId, ProfileInstanceId = p.ProfileInstanceId, GrantEpoch = p.GrantEpoch,
                    ScopeMask = (int)p.Scope, InternalToken = p.InternalToken, ExternalHttpToken = p.ExternalHttpToken,
                }).ToList(),
            });
        WindowsPrivateCreation.FlushToDisk(file);
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
    }
}
