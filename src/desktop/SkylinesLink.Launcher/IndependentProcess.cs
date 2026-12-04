using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SkylinesLink.Deployment;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Launcher;

internal static class IndependentProcess
{
    internal sealed class UnconfirmedCreationException(string message, Exception? cause = null) : InvalidOperationException(message, cause);

    internal static StringBuilder GameCommand(string executable, IReadOnlyList<string> arguments, Guid requestId)
    {
        var command = new StringBuilder(WindowsOwnedChild.Quote(executable));
        foreach (string value in arguments)
        {
            if (value.Contains('\0') || string.Equals(value, "-parentHWND", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "-hideWindow", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith(GameLaunchReceipt.ArgumentPrefix, StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith(GameLaunchReceipt.WindowContainerArgumentPrefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The launch arguments conflict with the owned game launch.");
            command.Append(' ').Append(WindowsOwnedChild.Quote(value));
        }
        if (requestId != Guid.Empty)
            command.Append(' ').Append(GameLaunchReceipt.ArgumentPrefix).Append(requestId.ToString("N"));
        return command;
    }

    internal static WindowsProcessObservation StartClaimed(GameLaunchAuthority authority, string executable, string directory,
        StringBuilder command, out uint processId, WindowsOwnedChild.StartupInfo startup = default,
        string? environmentBlock = null, Action<uint>? observeStartup = null)
    {
        authority.BeginProcessCreation();
        try
        {
            return Start(executable, directory, command, out processId, startup, environmentBlock, (pid, creationTime) =>
            {
                authority.RecordPrepared(pid, creationTime);
                observeStartup?.Invoke(pid);
            });
        }
        catch (Exception error) when (error is not UnconfirmedCreationException)
        {
            authority.RecordNotStarted();
            throw;
        }
    }

    // Called outside the Host Job. The caller owns only the returned process observation.
    internal static WindowsProcessObservation Start(string executable, string directory, StringBuilder command,
        out uint processId, WindowsOwnedChild.StartupInfo startup = default, string? environmentBlock = null,
        Action<uint, long>? beforeExecution = null)
    {
        processId = 0;
        if (!Path.IsPathFullyQualified(executable) || !Path.IsPathFullyQualified(directory))
            throw new ArgumentException("An absolute launch path is required.");
        startup.Size = Marshal.SizeOf<WindowsOwnedChild.StartupInfo>();
        const uint createNoWindow = 0x08000000, unicodeEnvironment = 0x00000400, createSuspended = 4;
        IntPtr environment = environmentBlock == null ? IntPtr.Zero : Marshal.StringToHGlobalUni(environmentBlock);
        WindowsOwnedChild.ProcessInformation created;
        try
        {
            if (!CreateProcessW(executable, command, IntPtr.Zero, IntPtr.Zero, false,
                createNoWindow | (environment == IntPtr.Zero ? 0 : unicodeEnvironment) | (beforeExecution == null ? 0 : createSuspended), environment,
                directory, ref startup, out created)) throw new Win32Exception();
        }
        finally { if (environment != IntPtr.Zero) Marshal.FreeHGlobal(environment); }

        using var initialThread = new SafeWaitHandle(created.Thread, ownsHandle: true);
        var process = new SafeWaitHandle(created.Process, ownsHandle: true);
        try
        {
            WindowsProcessObservation observed;
            if (beforeExecution != null)
            {
                try
                {
                    observed = WindowsProcessObservation.OwnCreated(process);
                    beforeExecution(created.ProcessId, observed.CreationTime);
                    uint previousSuspendCount = ResumeThread(initialThread);
                    if (previousSuspendCount == uint.MaxValue) throw new Win32Exception();
                    if (previousSuspendCount != 1)
                        throw new UnconfirmedCreationException("The original launch thread's suspension changed unexpectedly.");
                }
                catch (Exception error) when (error is not UnconfirmedCreationException)
                {
                    // This creation has not entered its executable. Abandon only
                    // the exact suspended process whose original handle we own.
                    uint exitDeadline = TerminateProcess(process, 1) ? 2000u : 0u;
                    if (WaitForSingleObject(process, exitDeadline) != 0)
                        throw new UnconfirmedCreationException("The suspended process exit could not be confirmed.", error);
                    throw;
                }
            }
            else observed = WindowsProcessObservation.OwnCreated(process);
            processId = created.ProcessId;
            process = null!;
            return observed;
        }
        finally { process?.Dispose(); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string executable, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string directory, ref WindowsOwnedChild.StartupInfo startup,
        out WindowsOwnedChild.ProcessInformation process);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint ResumeThread(SafeWaitHandle thread);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool TerminateProcess(SafeWaitHandle process, uint exitCode);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
}
