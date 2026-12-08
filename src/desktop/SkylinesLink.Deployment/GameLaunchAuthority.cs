using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Deployment;

internal sealed record GameLaunchIdentity(string Environment, string Profile, string ProfileInstanceId,
    long AuthorityEpoch, long GrantEpoch, string CoreSha256, Guid RequestId);

/// <summary>在现有 Control 授权下持久消耗一次启动请求。</summary>
[SupportedOSPlatform("windows")]
internal sealed class GameLaunchAuthority : IDisposable
{
    private const int ControlScope = 4;
    private readonly HistoryFiles connection;
    private readonly FileStream activation;
    private FileStream? receipt;
    private bool creationRequested, disposed;
    private GameLaunchExecution execution;

    private GameLaunchAuthority(HistoryFiles connection, FileStream activation, FileStream receipt, Guid requestId)
    {
        this.connection = connection;
        this.activation = activation;
        this.receipt = receipt;
        RequestId = requestId;
    }

    internal Guid RequestId { get; }

    internal static GameLaunchAuthority Claim(CorePackage package, GameLaunchIdentity identity, string internalToken, GameLaunchMode mode)
    {
        if (!GameLaunchReceipt.IsSupportedMode(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        string root = RequestRoot(package, identity, internalToken);
        var connection = new HistoryFiles(identity.Environment);
        FileStream? activation = null, receipt = null;
        try
        {
            _ = connection.OpenAuthorityLock();
            activation = package.HoldActivation(root);
            VerifyControl(connection.OpenAuthorization(), identity, internalToken);
            connection.Recheck();

            string path = Path.Combine(root, "connection", GameLaunchReceipt.FileName(identity.RequestId));
            receipt = CreateReceipt(path);
            // Each filename is the consumed request. A partial receipt is still consumed.
            GameLaunchReceipt.WriteIntent(receipt, Convert.FromHexString(identity.CoreSha256), Convert.FromHexString(identity.ProfileInstanceId),
                identity.AuthorityEpoch, identity.GrantEpoch, mode);
            receipt.Flush(flushToDisk: true);
            return new GameLaunchAuthority(connection, activation, receipt, identity.RequestId);
        }
        catch
        {
            Close(connection, activation, receipt);
            throw;
        }
    }

    internal static GameLaunchReceipt? ReadReceipt(CorePackage package, GameLaunchIdentity caller, string internalToken)
    {
        string root = RequestRoot(package, caller, internalToken);
        using var connection = new HistoryFiles(caller.Environment);
        using var activation = package.HoldActivation(root);
        // A live Mod owns authority.lock and can still replace its authorization snapshot.
        var authorization = connection.OpenAuthorizationSnapshot();
        VerifyControl(authorization, caller, internalToken);
        FileStream? file;
        try { file = connection.OpenLaunchReceipt(caller.RequestId); }
        catch (HistoryReadException error) when (error.Code == HistoryReadCode.HistoryMissing) { file = null; }
        var receipt = file == null ? null : GameLaunchReceipt.Read(file);
        connection.RecheckAuthorizationSnapshot(authorization);
        if (file != null && receipt == null) throw new HistoryReadException(HistoryReadCode.CorruptStore);
        if (receipt != null && (receipt.CoreSha256 != caller.CoreSha256 || receipt.ProfileInstanceId != caller.ProfileInstanceId ||
            receipt.GrantEpoch != caller.GrantEpoch || receipt.AuthorityEpoch > caller.AuthorityEpoch))
            throw new HistoryReadException(HistoryReadCode.SubjectChanged);
        return receipt;
    }

    private static string RequestRoot(CorePackage package, GameLaunchIdentity identity, string internalToken)
    {
        CorePackage.ValidateIdentifier(identity.Profile);
        if (CorePackage.NormalizeEnvironment(identity.Environment) != identity.Environment || identity.RequestId == Guid.Empty ||
            !HistoryReader.IsLowerHex(identity.CoreSha256) || !HistoryReader.IsLowerHex(identity.ProfileInstanceId, 32) ||
            !HistoryReader.IsLowerHex(internalToken) || identity.AuthorityEpoch <= 0 || identity.GrantEpoch <= 0)
            throw new ArgumentException("The launch request identity is invalid.");
        package.RequireSupportedContract();
        if (package.ManifestSha256 != identity.CoreSha256) throw new InvalidDataException("The launch request uses another Core.");
        return CorePackage.EnvironmentRoot(identity.Environment);
    }

    private static void VerifyControl(FileStream authorization, GameLaunchIdentity caller, string internalToken)
    {
        if (authorization.Length is < 1 or > 65536) throw new InvalidDataException("The authorization record length is invalid.");
        var bytes = new byte[(int)authorization.Length];
        try
        {
            authorization.ReadExactly(bytes);
            _ = HistoryReader.ReadSubject(bytes, caller.Environment, caller.Profile, caller.AuthorityEpoch,
                caller.GrantEpoch, caller.ProfileInstanceId, ControlScope, internalToken);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static FileStream CreateReceipt(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidOperationException("The local launch owner is unavailable.");
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var security = new FileSecurity();
        security.SetOwner(owner);
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Read | FileSystemRights.Write, FileShare.Read,
            4096, FileOptions.WriteThrough, security);
    }

    internal void BeginProcessCreation()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (creationRequested) throw new InvalidOperationException("This request has already been submitted for process creation.");
        connection.Recheck();
        creationRequested = true;
    }

    internal void RecordPrepared(uint processId, long creationTime)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (receipt == null || !creationRequested || execution != GameLaunchExecution.Unknown || processId == 0 || creationTime <= 0)
            throw new InvalidOperationException("The launch process identity could not be recorded.");
        GameLaunchReceipt.WritePrepared(receipt, processId, creationTime);
        receipt.Flush(flushToDisk: true);
        execution = GameLaunchExecution.Prepared;
    }

    internal void RecordReleased()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (receipt == null || execution != GameLaunchExecution.Prepared)
            throw new InvalidOperationException("The prepared process identity is unavailable.");
        GameLaunchReceipt.WriteReleased(receipt);
        receipt.Flush(flushToDisk: true);
        execution = GameLaunchExecution.Released;
    }

    internal void RecordNotStarted()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (receipt == null || execution is GameLaunchExecution.Released or GameLaunchExecution.NotStarted)
            throw new InvalidOperationException("The launch already has an outcome.");
        GameLaunchReceipt.WriteNotStarted(receipt);
        receipt.Flush(flushToDisk: true);
        execution = GameLaunchExecution.NotStarted;
    }

    internal FileStream TakeAttachmentReceipt()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (execution != GameLaunchExecution.Released || receipt == null) throw new InvalidOperationException("The launch receipt is unavailable.");
        var writer = receipt;
        receipt = null;
        return writer;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Close(connection, activation, receipt);
    }

    private static void Close(HistoryFiles connection, FileStream? activation, FileStream? receipt)
    {
        try { receipt?.Dispose(); }
        finally
        {
            try { activation?.Dispose(); }
            finally { connection.Dispose(); }
        }
    }
}
