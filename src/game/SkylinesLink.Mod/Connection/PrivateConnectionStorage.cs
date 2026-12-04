using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using SkylinesLink.Infrastructure.Connection;
using SkylinesLink.Shared.Installation;

namespace SkylinesLink.Mod.Connection
{
    /// <summary>持久资料按用户 SID 保留跨登录权限；管道另使用当前 logon SID。</summary>
    public sealed class PrivateConnectionStorage : IPrivateStorageBoundary
    {
        private readonly SecurityIdentifier user;
        private static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        public PrivateConnectionStorage(string path) : this(path, createIfMissing: true, out _) { }

        internal PrivateConnectionStorage(string path, bool createIfMissing, out bool created)
        {
            if (!Path.IsPathRooted(path)) throw new ArgumentException("Private directory must be absolute.");
            DirectoryPath = Path.GetFullPath(path);
            user = WindowsTokenIdentity.CurrentUser();
            var attributes = InspectPath(DirectoryPath);
            created = false;
            if (attributes == null)
            {
                if (!createIfMissing) throw new ConnectionSetupRequiredException();
                string parent = Path.GetDirectoryName(DirectoryPath)!;
                if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Private directory parent unavailable.");
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(true, false); security.SetOwner(user);
                foreach (var sid in new[] { user, SystemSid }) security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                WindowsPrivateCreation.Directory(DirectoryPath, security);
                created = true;
            }
            else if ((attributes.Value & FileAttributes.Directory) == 0)
                throw new IOException("Private storage path is not a directory.");
            ValidateDirectory();
        }
        public string DirectoryPath { get; }
        public FileStream CreatePrivateFile(string path)
        {
            ValidateDirectory(); ValidateFile(path, true);
            var security = new FileSecurity();
            security.SetAccessRuleProtection(true, false); security.SetOwner(user);
            foreach (var sid in new[] { user, SystemSid }) security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
            return WindowsPrivateCreation.File(path, security);
        }
        public void FlushToDisk(FileStream file) => WindowsPrivateCreation.FlushToDisk(file);
        public void ValidateDirectory()
        {
            if (InspectPath(DirectoryPath) is not { } attributes || (attributes & FileAttributes.Directory) == 0)
                throw new DirectoryNotFoundException("Private directory unavailable.");
            ValidateSecurity(new DirectoryInfo(DirectoryPath).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner));
        }
        public void ValidateFile(string path, bool mayBeMissing)
        {
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), DirectoryPath, StringComparison.OrdinalIgnoreCase)) throw new IOException("Private file outside controlled directory.");
            var attributes = InspectPath(path);
            if (attributes == null && mayBeMissing) return;
            if (attributes == null || (attributes.Value & FileAttributes.Directory) != 0)
                throw new FileNotFoundException("Private record unavailable.");
            ValidateSecurity(new FileInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner));
        }
        private void ValidateSecurity(FileSystemSecurity security)
        {
            if (!user.Equals(security.GetOwner(typeof(SecurityIdentifier)))) throw new UnauthorizedAccessException("Private record owner mismatch.");
            bool userAllowed = false;
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Deny) throw new UnauthorizedAccessException("Private record permissions unavailable.");
                if (!user.Equals(rule.IdentityReference) && !SystemSid.Equals(rule.IdentityReference)) throw new UnauthorizedAccessException("Private record has unrelated access.");
                if (user.Equals(rule.IdentityReference) && (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl) userAllowed = true;
            }
            if (!userAllowed) throw new UnauthorizedAccessException("Private record access missing.");
        }
        private static FileAttributes? InspectPath(string path)
        {
            string full = Path.GetFullPath(path);
            FileAttributes? leaf = null;
            for (string? current = full; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(current); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Private storage traverses a reparse point.");
                if (current == full) leaf = attributes;
                else if ((attributes & FileAttributes.Directory) == 0)
                    throw new IOException("Private storage has a non-directory ancestor.");
            }
            return leaf;
        }
    }
}
