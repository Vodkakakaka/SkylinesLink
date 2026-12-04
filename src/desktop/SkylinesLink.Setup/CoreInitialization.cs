using System;
using System.ComponentModel;
using System.IO;
using SkylinesLink.Deployment;
using SkylinesLink.Deployment.Generated;

namespace SkylinesLink.Setup;

/// <summary>首次准备的同锁协调；不替换已有不同/损坏记录，不创建连接授权。</summary>
internal static class CoreInitialization
{
    internal static CoreInitializationResult Initialize(string source, string environment)
    {
        var step = "verify-source";
        bool launcherPublicationAttempted = false, activationPublicationAttempted = false;
        try
        {
            using var session = CoreInstallSession.Open(source, environment, createEnvironment: true, requireComplete: true, ref step);
            session.RequireNoPendingLocalUpdate();
            step = "inspect-existing-activation";
            using var currentFile = TryOpenActivation(session);
            var current = currentFile == null ? null : CorePackage.ReadActivationRecord(currentFile);
            using var prepared = PrepareSelected(session, current, ref step);
            string status = PublishSelected(session, prepared, current != null, ref step,
                ref launcherPublicationAttempted, ref activationPublicationAttempted);
            return new CoreInitializationResult(status, launcherPublicationAttempted, activationPublicationAttempted);
        }
        catch (Exception error)
        {
            throw new InitializationException(step, launcherPublicationAttempted, activationPublicationAttempted, error);
        }
    }

    internal static CorePackage PrepareSelected(CoreInstallSession session, ActivationRecord? current, ref string step)
    {
        if (current == null) CorePreparation.PrepareSelected(session, ref step);
        else
        {
            step = "inspect-existing-activation";
            if (current.Version != session.Selected.Manifest.Version ||
                !current.CoreManifestSha256.Equals(session.Selected.ManifestSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("已存在不同活动核心，首次初始化不得切换或回退");
        }
        step = "verify-prepared";
        return CorePreparation.OpenPrepared(session);
    }

    internal static string PublishSelected(CoreInstallSession session, CorePackage prepared, bool alreadyActive, ref string step,
        ref bool launcherPublicationAttempted, ref bool activationPublicationAttempted)
    {
        string entry = LauncherInstallation.InstallPrepared(session, prepared, ref step, ref launcherPublicationAttempted);
        if (alreadyActive) return entry == "already-installed" ? "already-initialized" : "entry-repaired";
        // Never replace a late record, even when its writer ignored setup.lock.
        CoreActivation.ActivatePrepared(session, prepared, createOnly: true, ref step, ref activationPublicationAttempted);
        return "initialized";
    }

    internal static FileStream? TryOpenActivation(CoreInstallSession session)
    {
        try { return session.Paths.OpenRead(Path.Combine(session.Root, "activation.json")); }
        // Only a missing leaf is absence. Access denied, reparse/hardlink,
        // directories and malformed records must not become a fresh install.
        catch (Win32Exception error) when (error.NativeErrorCode == 2) { return null; }
    }
}

internal readonly record struct CoreInitializationResult(string Status, bool LauncherPublicationAttempted, bool ActivationPublicationAttempted);

internal sealed class InitializationException : Exception
{
    internal InitializationException(string step, bool launcherPublicationAttempted, bool activationPublicationAttempted, Exception cause)
        : base("Core initialization failed.", cause)
    { Step = step; LauncherPublicationAttempted = launcherPublicationAttempted; ActivationPublicationAttempted = activationPublicationAttempted; }
    internal string Step { get; }
    internal bool LauncherPublicationAttempted { get; }
    internal bool ActivationPublicationAttempted { get; }
}
