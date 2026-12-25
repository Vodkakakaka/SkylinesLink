using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SkylinesLink.Application.Operations;
using SkylinesLink.Deployment.Generated;

namespace SkylinesLink.Deployment;

/// <summary>同一既有 authority lease 内核验持久授权与历史；不读活动 journal，不修复资料。</summary>
[SupportedOSPlatform("windows")]
public static partial class HistoryReader
{
    internal static AuthorizationState ReadAuthorization(byte[] bytes, string environment)
    {
        try
        {
            var snapshot = DeploymentContract.ParseAuthorizationSnapshotV2(new UTF8Encoding(false, true).GetString(bytes));
            if (snapshot.EnvironmentId != environment) throw Corrupt();
            return new AuthorizationState(environment, snapshot.RecordRevision, snapshot.AuthorityEpoch,
                snapshot.Profiles.Select(p => new AuthorizationProfile(p.ProfileId, p.ProfileInstanceId, p.GrantEpoch,
                    (GrantScope)p.ScopeMask, p.InternalToken, p.ExternalHttpToken)));
        }
        catch (Exception error) when (error is InvalidDataException or FormatException or ArgumentException) { throw Corrupt(); }
    }

    internal static async Task<LocalAccessStatus> ReadLocalAccessAsync(string environment, string profileId)
    {
        using var files = new HistoryFiles(environment);
        var snapshot = files.OpenAuthorizationSnapshot();
        var bytes = await ReadLimited(snapshot, 65536, CancellationToken.None).ConfigureAwait(false);
        try
        {
            var record = ReadAuthorization(bytes, environment);
            var profile = record.Find(profileId);
            files.RecheckAuthorizationSnapshot(snapshot);
            if (record.IsInitialBaseline) return new("setup_pending");
            if (profile is null) return new("profile_missing");
            if (profile.Scope == GrantScope.None) return new("revoked");
            return new("configured", profile.Scope, profile.ExternalHttpToken is not null);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static Subject ReadSubject(byte[] bytes, string environment, string profileId, long? expectedAuthorityEpoch,
        long? expectedGrantEpoch, string? expectedProfileInstanceId = null, int requiredScope = 1, string? expectedInternalToken = null)
    {
        var authorization = ReadAuthorization(bytes, environment);
        var selected = authorization.Find(profileId);
        if (authorization.AuthorityEpoch < 1) throw Corrupt();
        if (selected is null || ((int)selected.Scope & requiredScope) != requiredScope ||
            expectedInternalToken is not null && !CryptographicOperations.FixedTimeEquals(
                MemoryMarshal.AsBytes(selected.InternalToken.AsSpan()), MemoryMarshal.AsBytes(expectedInternalToken.AsSpan())))
            throw new HistoryReadException(HistoryReadCode.Unauthorized);
        if (expectedAuthorityEpoch is { } authority && (authorization.AuthorityEpoch != authority || selected.GrantEpoch != expectedGrantEpoch ||
            expectedProfileInstanceId is not null && selected.ProfileInstanceId != expectedProfileInstanceId))
            throw new HistoryReadException(HistoryReadCode.SubjectChanged);
        return new Subject(authorization.RecordRevision, authorization.AuthorityEpoch, selected.GrantEpoch, selected.ProfileInstanceId);
    }

    private static async Task<byte[]> ReadLimited(FileStream file, int maximum, CancellationToken cancellation)
    {
        if (file.Length is < 1 || file.Length > maximum) throw Corrupt();
        byte[] bytes = new byte[checked((int)file.Length)];
        try { await file.ReadExactlyAsync(bytes.AsMemory(), cancellation).ConfigureAwait(false); return bytes; }
        catch { Array.Clear(bytes); throw; }
    }
    internal static bool IsLowerHex(string value, int expectedLength = 64)
    {
        if (value.Length != expectedLength) return false;
        foreach (char c in value) if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        return true;
    }
    internal sealed record Subject(long Revision, long AuthorityEpoch, long GrantEpoch, string ProfileInstanceId);
    private static HistoryReadException Corrupt() => new(HistoryReadCode.CorruptStore);
}
