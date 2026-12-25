using System;
using System.Threading.Tasks;

namespace SkylinesLink.Application.Operations
{
    public sealed class GrantSnapshot
    {
        internal GrantSnapshot(string profileId, string profileInstanceId, long authorityEpoch, long epoch, GrantScope scope)
        { ProfileId = profileId; ProfileInstanceId = profileInstanceId; AuthorityEpoch = authorityEpoch; Epoch = epoch; Scope = scope; }
        public string ProfileId { get; }
        public string ProfileInstanceId { get; }
        public long AuthorityEpoch { get; }
        public long Epoch { get; }
        public GrantScope Scope { get; }
    }

    public sealed class AuthenticationGrant
    {
        internal AuthenticationGrant(GrantSnapshot subject, string token) { Subject = subject; InternalToken = token; }
        public GrantSnapshot Subject { get; }
        public string InternalToken { get; }
    }

    public interface IAuthorizationStore
    {
        AuthorizationState Load();
        void Save(long expectedRevision, AuthorizationState replacement);
    }

    /// <summary>唯一可信写者。磁盘 IO 在后台执行；连接与提交只读短锁内的当前快照。</summary>
    public sealed class GrantAuthority
    {
        private readonly object sync = new object();
        private readonly IAuthorizationStore store;
        private AuthorizationState current;
        private string? blockedProfile;
        private bool updating, stopping, persistenceFailed;
        private Task pending = Task.CompletedTask;

        public GrantAuthority(AuthorizationState activated, IAuthorizationStore store)
        {
            if (activated.AuthorityEpoch < 1) throw new ArgumentException("Authority must be durably activated.");
            current = activated; this.store = store ?? throw new ArgumentNullException(nameof(store));
        }
        public AuthorizationState State { get { lock (sync) return current; } }
        public GrantSnapshot? Read(string profileId)
        {
            lock (sync)
            {
                var profile = Available(profileId);
                return profile == null ? null : new GrantSnapshot(profileId, profile.ProfileInstanceId, current.AuthorityEpoch, profile.GrantEpoch, profile.Scope);
            }
        }
        public AuthenticationGrant? CaptureAuthentication(string profileId, long authorityEpoch, long grantEpoch)
        {
            lock (sync)
            {
                var profile = Available(profileId);
                return current.AuthorityEpoch == authorityEpoch && profile?.GrantEpoch == grantEpoch
                    ? new AuthenticationGrant(new GrantSnapshot(profileId, profile.ProfileInstanceId, authorityEpoch, grantEpoch, profile.Scope), profile.InternalToken) : null;
            }
        }
        public bool Allows(GrantSnapshot subject, GrantScope required)
        { lock (sync) return AllowsLocked(subject, required); }
        public bool MayNotifyGameQuit(GrantSnapshot subject)
        {
            lock (sync) return stopping && AllowsLocked(subject,
                (subject.Scope & GrantScope.Read) != 0 ? GrantScope.Read : GrantScope.Control, duringStop: true);
        }
        // 仅冻结已存在的普通值；回调不可执行 IO 或等待，捕获和当前 Read 判定共享线性点。
        public bool TryRead<T>(GrantSnapshot subject, Func<T> capture, out T value)
        {
            if (capture == null) throw new ArgumentNullException(nameof(capture));
            lock (sync)
            {
                if (!AllowsLocked(subject, GrantScope.Read)) { value = default!; return false; }
                value = capture(); return true;
            }
        }
        // 校验与同步原生提交的进入点有同一线性化边界；回调不可 await 或做持久化 IO。
        public bool TryCommit(GrantSnapshot subject, GrantScope required, Action synchronousCommit)
        {
            if (synchronousCommit == null) throw new ArgumentNullException(nameof(synchronousCommit));
            lock (sync)
            {
                if (!AllowsLocked(subject, required)) return false;
                synchronousCommit();
                return true;
            }
        }
        public Task UpdateAsync(string profileId, GrantScope scope, string internalToken, string? externalHttpToken) => ChangeAsync(profileId, scope, internalToken, externalHttpToken, false);
        public Task RemoveAsync(string profileId) => ChangeAsync(profileId, GrantScope.None, "", null, true);

        public Task RevokeAsync(string profileId)
        {
            lock (sync)
            {
                RequireWriter();
                return SaveLocked(profileId, current.Revoke(profileId));
            }
        }
        // Only a trusted, explicit connection-configuration action calls this.
        // The credential factory is short synchronous CSPRNG work, never client IO.
        // Matching configuration preserves the actual tokens, identity and epoch.
        public Task EnsureProfileAsync(string profileId, GrantScope? scope, bool? enableHttp, Func<string> createCredential)
        {
            if (createCredential == null) throw new ArgumentNullException(nameof(createCredential));
            lock (sync)
            {
                RequireWriter();
                return SaveLocked(profileId, current.SetAccess(profileId, scope, enableHttp, createCredential));
            }
        }
        private Task ChangeAsync(string profileId, GrantScope scope, string internalToken, string? externalHttpToken, bool remove)
        {
            lock (sync)
            {
                RequireWriter();
                return SaveLocked(profileId, current.WithProfile(profileId, scope, internalToken, externalHttpToken, remove));
            }
        }
        private void RequireWriter()
        {
            if (stopping || updating || persistenceFailed) throw new InvalidOperationException("Authorization writer unavailable.");
        }
        private Task SaveLocked(string profileId, AuthorizationState replacement)
        {
            if (ReferenceEquals(current, replacement)) return Task.CompletedTask;
            long expected = current.RecordRevision;
            blockedProfile = profileId; updating = true;
            pending = Task.Run(() =>
            {
                try
                {
                    store.Save(expected, replacement);
                    lock (sync) { current = replacement; blockedProfile = null; }
                }
                catch { lock (sync) persistenceFailed = true; throw; }
                finally { lock (sync) updating = false; }
            });
            return pending;
        }
        public Task StopAsync() { lock (sync) { stopping = true; return pending; } }
        private AuthorizationProfile? Available(string profileId, bool duringStop = false)
        {
            if ((stopping && !duringStop) || blockedProfile == profileId) return null;
            var profile = current.Find(profileId);
            return profile?.Scope == GrantScope.None ? null : profile;
        }
        private bool AllowsLocked(GrantSnapshot subject, GrantScope required, bool duringStop = false)
        {
            if (subject == null || required == GrantScope.None || (required & ~(GrantScope.Read | GrantScope.Write | GrantScope.Control)) != 0) return false;
            var profile = Available(subject.ProfileId, duringStop);
            return subject.AuthorityEpoch == current.AuthorityEpoch && profile != null && profile.ProfileInstanceId == subject.ProfileInstanceId && profile.GrantEpoch == subject.Epoch &&
                (subject.Scope & required) == required && (profile.Scope & required) == required;
        }
    }
}
