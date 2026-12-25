using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkylinesLink.Application.Operations;
using SkylinesLink.Deployment;
using SkylinesLink.Deployment.Generated;

internal static class HistoryProbe
{
    internal static int CheckInitialLocalAccess(string fixtureParent, bool control)
    {
        string parent = Path.GetFullPath(fixtureParent);
        var fixture = Directory.CreateDirectory(Path.Combine(parent, "skylineslink-local-access-" + Guid.NewGuid().ToString("N")));
        try
        {
            const string environment = "probe", profile = "First.Connection";
            if (!LocalAccessSetup.PublishFirstUse(fixture.FullName, environment, profile, control ? AuthorizationState.LocalControl : GrantScope.Read)) return 2;
            string connection = Path.Combine(fixture.FullName, "connection");
            string path = Path.Combine(connection, "authorization.json");
            var bytes = File.ReadAllBytes(path);
            try
            {
                var record = DeploymentContract.ParseAuthorizationSnapshotV2(Encoding.UTF8.GetString(bytes));
                var grant = record.Profiles[0];
                var subject = HistoryReader.ReadSubject(bytes, environment, profile, 1, 1, grant.ProfileInstanceId, 1, grant.InternalToken);
                if (!control)
                {
                    try { HistoryReader.ReadSubject(bytes, environment, profile, 1, 1, grant.ProfileInstanceId, 4, grant.InternalToken); return 2; }
                    catch (HistoryReadException error) when (error.Code == HistoryReadCode.Unauthorized) { }
                }
                if (record.RecordRevision != 1 || record.Profiles.Count != 1 || grant.ScopeMask != (control ? 7 : 1) ||
                    grant.ExternalHttpToken != null || subject.Revision != 1 ||
                    !File.Exists(Path.Combine(connection, "authority.lock")) || File.Exists(Path.Combine(connection, "operations.journal")) ||
                    LocalAccessSetup.PublishFirstUse(fixture.FullName, environment, "Other.Connection", control ? GrantScope.Read : AuthorizationState.LocalControl) ||
                    !bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path)) ||
                    Directory.GetFileSystemEntries(fixture.FullName).Length != 1) return 2;
                Console.WriteLine("{\"firstAccessVerified\":true}");
                return 0;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { fixture.Delete(recursive: true); }
    }

    internal static int Run(string[] args)
    {
        if (args.Length < 2 || !Regex.IsMatch(args[1], "^probe-[a-f0-9]{24}$")) return 2;
        string root = CorePackage.EnvironmentRoot(args[1]);
        string connection = Path.Combine(root, "connection");
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false); security.SetOwner(user);
        foreach (var sid in new[] { user, system }) security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if ((args[0] == "history-fixture" || args[0] == "history-root") && args.Length == 2)
        {
            CorePackage.RejectReparseAncestors(root);
            if (Directory.Exists(root) || File.Exists(root)) throw new InvalidOperationException("History fixture requires its own new directory.");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, ".owned-probe"), args[1], new UTF8Encoding(false));
            if (args[0] == "history-root")
            {
                Console.WriteLine(JsonSerializer.Serialize(new { environment = args[1], directory = root }));
                return 0;
            }
            new DirectoryInfo(connection).Create(security);
            using (new FileStream(Path.Combine(connection, "authority.lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            File.WriteAllText(Path.Combine(connection, "authorization.json"), JsonSerializer.Serialize(new {
                formatVersion = 2, productId = "skylineslink", environmentId = args[1], recordRevision = 8, authorityEpoch = 3,
                profiles = new[] { new { profileId = "Reader.With_Id", profileInstanceId = Guid.NewGuid().ToString("N"), grantEpoch = 7, scopeMask = 1,
                    internalToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), externalHttpToken = (string?)null } }
            }), new UTF8Encoding(false));
            using (new FileStream(Path.Combine(connection, "operations.history"), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            // Elevated creators otherwise inherit Administrators as owner; mirror the production private-file boundary.
            foreach (string name in new[] { "authority.lock", "authorization.json", "operations.history" })
            {
                var fileSecurity = new FileSecurity();
                fileSecurity.SetAccessRuleProtection(true, false); fileSecurity.SetOwner(user);
                foreach (var sid in new[] { user, system }) fileSecurity.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
                new FileInfo(Path.Combine(connection, name)).SetAccessControl(fileSecurity);
            }
            Console.WriteLine(JsonSerializer.Serialize(new { environment = args[1], directory = root }));
            return 0;
        }
        if (args[0] == "history-acl" && args.Length == 4 && File.ReadAllText(Path.Combine(root, ".owned-probe")) == args[1] &&
            (args[2] == "connection" || args[2] == "authorization.json") && (args[3] == "private" || args[3] == "broad"))
        {
            if (args[3] == "broad") security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            if (args[2] == "connection") new DirectoryInfo(connection).SetAccessControl(security);
            else
            {
                var fileSecurity = new FileSecurity();
                fileSecurity.SetAccessRuleProtection(true, false); fileSecurity.SetOwner(user);
                foreach (var sid in new[] { user, system }) fileSecurity.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
                if (args[3] == "broad") fileSecurity.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
                new FileInfo(Path.Combine(connection, args[2])).SetAccessControl(fileSecurity);
            }
            return 0;
        }
        return 2;
    }
}
