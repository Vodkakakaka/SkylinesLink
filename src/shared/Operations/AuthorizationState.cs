using System;
using System.Collections.Generic;
using System.Linq;
using SkylinesLink.Shared.Installation;

// Shared application values. Both owners apply the same grant transitions under
// the exclusive connection lease, independent of platform-specific storage.
namespace SkylinesLink.Application.Operations
{
    [Flags]
    public enum GrantScope { None = 0, Read = 1, Write = 2, Control = 4 }

    public sealed class ProfileLimitException : InvalidOperationException
    {
        internal ProfileLimitException() : base("The connection profile limit has been reached.") { }
    }

    public sealed class AuthorizationProfile
    {
        public AuthorizationProfile(string profileId, long grantEpoch, GrantScope scope, string internalToken, string? externalHttpToken)
            : this(profileId, Guid.NewGuid().ToString("N"), grantEpoch, scope, internalToken, externalHttpToken) { }
        // 只供可信持久值重建；对外profile更新入口不接收或选择此身份。
        public AuthorizationProfile(string profileId, string profileInstanceId, long grantEpoch, GrantScope scope, string internalToken, string? externalHttpToken)
        {
            AuthorizationState.ValidateIdentifier(profileId);
            AuthorizationState.ValidateProfileInstanceId(profileInstanceId);
            AuthorizationState.ValidateCounter(grantEpoch);
            if ((scope & ~(GrantScope.Read | GrantScope.Write | GrantScope.Control)) != 0) throw new ArgumentException("Invalid scope.");
            AuthorizationState.ValidateHex(internalToken);
            if (externalHttpToken != null) { AuthorizationState.ValidateHex(externalHttpToken); if (externalHttpToken == internalToken) throw new ArgumentException("Credentials must be independent."); }
            ProfileId = profileId; ProfileInstanceId = profileInstanceId; GrantEpoch = grantEpoch; Scope = scope; InternalToken = internalToken; ExternalHttpToken = externalHttpToken;
        }
        public string ProfileId { get; }
        public string ProfileInstanceId { get; }
        public long GrantEpoch { get; }
        public GrantScope Scope { get; }
        public string InternalToken { get; }
        public string? ExternalHttpToken { get; }
    }

    /// <summary>不可变完整授权值；序列和凭据不会在两个字典之间分步发布。</summary>
    public sealed class AuthorizationState
    {
        public const int MaximumProfiles = 64;
        public const long MaximumCounter = 9007199254740991;
        public const GrantScope LocalControl = GrantScope.Read | GrantScope.Write | GrantScope.Control;
        private readonly AuthorizationProfile[] entries;
        public AuthorizationState(string environmentId, long recordRevision, long authorityEpoch, IEnumerable<AuthorizationProfile> profiles)
        {
            if (NormalizeEnvironment(environmentId) != environmentId) throw new ArgumentException("Environment must be canonical.");
            ValidateCounter(recordRevision);
            if (authorityEpoch < 0 || authorityEpoch > recordRevision) throw new ArgumentException("Invalid authority epoch.");
            entries = profiles.ToArray();
            if (authorityEpoch == 0 && (recordRevision != 1 || entries.Length != 0))
                throw new ArgumentException("Inactive authority must be the initial empty revision.");
            if (entries.Length > MaximumProfiles || entries.Any(p => p.GrantEpoch > recordRevision) ||
                entries.Select(p => p.ProfileId).Distinct(StringComparer.Ordinal).Count() != entries.Length ||
                entries.Select(p => p.ProfileInstanceId).Distinct(StringComparer.Ordinal).Count() != entries.Length)
                throw new ArgumentException("Invalid authorization profiles.");
            EnvironmentId = environmentId; RecordRevision = recordRevision; AuthorityEpoch = authorityEpoch;
            Profiles = Array.AsReadOnly(entries);
        }
        public string EnvironmentId { get; }
        public long RecordRevision { get; }
        public long AuthorityEpoch { get; }
        public IReadOnlyList<AuthorizationProfile> Profiles { get; }
        public bool IsInitialBaseline => AuthorityEpoch == 0;

        // Before the first game activation exactly one local grant is issued by
        // the owner of each revision. Activate advances the authority without
        // reissuing the grant. All later profile edits leave revision > authority.
        public bool IsPreparedLocalAccess =>
            RecordRevision == AuthorityEpoch && Profiles.Count == 1 && Profiles[0].GrantEpoch == RecordRevision &&
            Profiles[0].Scope is GrantScope.Read or LocalControl or GrantScope.None && Profiles[0].ExternalHttpToken == null;

        internal static AuthorizationState Prepare(string environment, string profile, GrantScope scope, string token, long revision = 1) =>
            new AuthorizationState(environment, revision, revision, new[] { new AuthorizationProfile(profile, revision, scope, token, null) });

        internal AuthorizationState Revoke(string profileId)
        {
            ValidateIdentifier(profileId);
            var existing = Find(profileId);
            if (existing == null || existing.Scope == GrantScope.None && existing.ExternalHttpToken == null) return this;
            return WithProfile(profileId, GrantScope.None, existing.InternalToken, null);
        }

        internal AuthorizationState SetAccess(string profileId, GrantScope? requested, bool? enableHttp, Func<string> credential)
        {
            ValidateIdentifier(profileId);
            var existing = Find(profileId);
            if (existing == null && Profiles.Count == MaximumProfiles) throw new ProfileLimitException();
            if (requested == null && existing?.Scope == GrantScope.None) return this;
            var scope = requested ?? existing?.Scope ?? GrantScope.Read;
            if (scope == GrantScope.None || (scope & ~LocalControl) != 0)
                throw new ArgumentException("A nonempty connection scope is required.", nameof(requested));
            bool http = enableHttp ?? existing?.ExternalHttpToken != null;
            if (existing != null && existing.Scope == scope && (existing.ExternalHttpToken != null) == http) return this;
            string token = existing is { Scope: not GrantScope.None } ? existing.InternalToken : credential();
            return WithProfile(profileId, scope, token, http ? existing?.ExternalHttpToken ?? credential() : null);
        }

        internal AuthorizationState WithProfile(string profileId, GrantScope scope, string token, string? http, bool remove = false)
        {
            ValidateIdentifier(profileId);
            var previous = Find(profileId);
            if (remove && previous == null) throw new InvalidOperationException("Profile unavailable.");
            long revision = Next(RecordRevision);
            var remaining = Profiles.Where(p => p.ProfileId != profileId);
            if (!remove)
            {
                string identity = previous?.ProfileInstanceId ?? Guid.NewGuid().ToString("N");
                remaining = remaining.Concat(new[] { new AuthorizationProfile(profileId, identity, revision, scope, token, http) });
            }
            return new AuthorizationState(EnvironmentId, revision, AuthorityEpoch, remaining);
        }

        public AuthorizationProfile? Find(string profile)
        {
            foreach (var entry in entries)
                if (entry.ProfileId == profile) return entry;
            return null;
        }

        public AuthorizationState Activate() => new AuthorizationState(EnvironmentId, Next(RecordRevision), Next(AuthorityEpoch), Profiles);
        public static long Next(long value) { if (value < 0 || value >= MaximumCounter) throw new InvalidOperationException("Authorization epoch exhausted."); return value + 1; }
        public static void ValidateCounter(long value) { if (value < 1 || value > MaximumCounter) throw new ArgumentException("Invalid authorization epoch."); }
        public static void ValidateHex(string value)
        {
            if (value == null || value.Length != 64 || value.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))) throw new ArgumentException("Invalid credential encoding.");
        }
        public static void ValidateProfileInstanceId(string value)
        {
            if (value == null || value.Length != 32 || value.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))))
                throw new ArgumentException("Invalid profile instance identity.");
        }
        public static void ValidateIdentifier(string value)
        {
            if (!DeploymentIdentifier.IsValid(value)) throw new ArgumentException("Invalid identifier.");
        }
        public static string NormalizeEnvironment(string value) =>
            DeploymentIdentifier.CanonicalEnvironment(value) ?? throw new ArgumentException("Invalid environment identifier.");
    }
}
