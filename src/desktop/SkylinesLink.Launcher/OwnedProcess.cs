using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Launcher;

internal static class OwnedProcess
{
    private static readonly byte[] MissingCliResult = "{\"ok\":false,\"error\":{\"code\":\"CLI_RESULT_UNAVAILABLE\",\"message\":\"No result was received. Check any attempted operation using its original key.\"}}\n"u8.ToArray();

    public static int RunCli(string executable, IReadOnlyList<string> arguments, string workingDirectory, GameLaunchBridge? gameLaunch, bool readInput)
    {
        using var capture = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var output = new SafeFileHandle(capture.ClientSafePipeHandle.DangerousGetHandle(), ownsHandle: false);
        using var input = readInput && GetFileType(GetStdHandle(-10)) is 1 or 3
            ? DuplicateStandardHandle(-10, forChild: true) : WindowsOwnedChild.OpenNull();
        using var error = WindowsOwnedChild.OpenNull();
        using var child = WindowsOwnedChild.CreateSuspended(executable, arguments, workingDirectory, input, output, error,
            gameLaunch?.BuildHostEnvironment());
        capture.DisposeLocalCopyOfClientHandle();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using var timeout = deadline.Token.Register(() => child.Terminate(124));
        ConsoleCancelEventHandler cancel = (_, args) => { args.Cancel = true; child.Terminate(130); };
        Console.CancelKeyPress += cancel;
        try
        {
            gameLaunch?.Start(child.ProcessId);
            child.Resume();
            using var response = new MemoryStream();
            var buffer = new byte[8192];
            for (int read; (read = capture.Read(buffer, 0, buffer.Length)) != 0;)
            {
                if (response.Length + read > 256 * 1024) throw new InvalidDataException("CLI output exceeds its limit.");
                response.Write(buffer, 0, read);
            }
            if (!child.WaitForExit(StdioRelay.CleanupMilliseconds)) throw new InvalidOperationException("CLI child did not exit.");
            int code = unchecked((int)child.ExitCode);
            if (response.Length == 0 || code is 124 or 130)
            {
                if (code == 0) code = 1;
                return SendCliResult(MissingCliResult, MissingCliResult.Length) ? code : 74;
            }
            return SendCliResult(response.GetBuffer(), checked((int)response.Length)) ? code : 74;
        }
        catch
        {
            child.Terminate(74);
            child.WaitForExit(StdioRelay.CleanupMilliseconds);
            throw;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static bool SendCliResult(byte[] bytes, int length)
    {
        if (GetFileType(GetStdHandle(-11)) == 3)
        {
            using var stdoutPipe = DuplicateStandardHandle(-11);
            return StdioRelay.TrySendResult(stdoutPipe, bytes, length);
        }
        using var stdout = Console.OpenStandardOutput();
        stdout.Write(bytes, 0, length);
        return true;
    }

    // Job 归属与允许继承的标准流在 CreateProcess 内原子确定，进程创建后没有补绑窗口。
    public static int RunHttp(string executable, IReadOnlyList<string> arguments, string workingDirectory, GameLaunchBridge? gameLaunch = null)
    {
        using var input = WindowsOwnedChild.OpenNull();
        using var output = WindowsOwnedChild.OpenNull();
        using var error = WindowsOwnedChild.OpenNull();
        using var child = WindowsOwnedChild.CreateSuspended(executable, arguments, workingDirectory, input, output, error,
            gameLaunch?.BuildHostEnvironment());
        ConsoleCancelEventHandler cancel = (_, eventArgs) => { eventArgs.Cancel = true; child.Terminate(130); };
        Console.CancelKeyPress += cancel;
        try
        {
            using var exited = child.BorrowExitSignal();
            gameLaunch?.Start(child.ProcessId);
            child.Resume();
            exited.WaitOne();
            return unchecked((int)child.ExitCode);
        }
        catch
        {
            child.Terminate(74);
            child.WaitForExit(StdioRelay.CleanupMilliseconds);
            throw;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    internal sealed class RunResult
    {
        public RunResult(int code, string cause, bool workersJoined, int remainingBufferBytes, bool childExited)
        { Code = code; Cause = cause; WorkersJoined = workersJoined; RemainingBufferBytes = remainingBufferBytes; ChildExited = childExited; }
        public int Code { get; }
        public string Cause { get; }
        public bool WorkersJoined { get; }
        public int RemainingBufferBytes { get; }
        public bool ChildExited { get; }
    }

    public static RunResult RunStdio(string executable, IReadOnlyList<string> arguments, string workingDirectory, GameLaunchBridge? gameLaunch = null)
    {
        using var externalInput = DuplicateStandardHandle(-10);
        using var externalOutput = DuplicateStandardHandle(-11);
        using var relay = new StdioRelay(externalInput, externalOutput);
        using var input = WindowsOwnedChild.OpenNull();
        using var output = WindowsOwnedChild.OpenNull();
        using var error = WindowsOwnedChild.OpenNull();
        var childArguments = new List<string>(arguments) { "--stdio-relay", relay.Nonce };
        using var child = WindowsOwnedChild.CreateSuspended(executable, childArguments, workingDirectory, input, output, error,
            gameLaunch?.BuildHostEnvironment());
        ConsoleCancelEventHandler cancel = (_, eventArgs) => { eventArgs.Cancel = true; child.Terminate(130); };
        var cancelRegistered = false;
        try
        {
            Console.CancelKeyPress += cancel;
            cancelRegistered = true;
            gameLaunch?.Start(child.ProcessId);
            child.Resume();
            try { relay.Connect(child.ProcessId); }
            catch
            {
                child.Terminate(76);
                var joined = relay.Close();
                var exited = child.WaitForExit(StdioRelay.CleanupMilliseconds);
                return new RunResult(joined && exited ? 76 : 75, joined && exited ? "RELAY_STARTUP_FAILED" : "RELAY_CLEANUP_INCOMPLETE", joined, relay.LiveBufferBytes, exited);
            }
            using var childExit = child.BorrowExitSignal();
            WaitHandle[] signals = { childExit, relay.Activity };
            long closingStarted = 0;
            uint? childCode = null;
            string? failure = null;
            while (true)
            {
                int wait = relay.GetOutputWaitMilliseconds();
                if (wait == 0) { failure = "STDIO_OUTPUT_TIMEOUT"; break; }
                if (relay.Failed) { failure = "RELAY_IO_FAILED"; break; }
                if (childCode.HasValue && relay.OutputCompleted) break;
                if ((relay.InputCompleted || relay.OutputCompleted || childCode.HasValue) && closingStarted == 0)
                    closingStarted = Stopwatch.GetTimestamp();
                if (closingStarted != 0)
                {
                    int drainWait = StdioRelay.MillisecondsRemaining(closingStarted, StdioRelay.CleanupMilliseconds);
                    if (drainWait == 0) { failure = "RELAY_DRAIN_TIMEOUT"; break; }
                    wait = wait == Timeout.Infinite ? drainWait : Math.Min(wait, drainWait);
                }
                if (childCode.HasValue) relay.Activity.WaitOne(wait);
                else if (WaitHandle.WaitAny(signals, wait) == 0)
                {
                    childCode = child.ExitCode;
                    relay.StopInput();
                }
            }
            if (failure is not null) child.Terminate(74);
            var released = relay.Close();
            var childExited = childCode.HasValue || child.WaitForExit(StdioRelay.CleanupMilliseconds);
            if (!released || !childExited) return new RunResult(75, "RELAY_CLEANUP_INCOMPLETE", released, relay.LiveBufferBytes, childExited);
            if (failure is not null) return new RunResult(failure == "STDIO_OUTPUT_TIMEOUT" ? 74 : 77, failure, true, relay.LiveBufferBytes, true);
            return new RunResult(unchecked((int)childCode!.Value), "CHILD_EXITED", true, relay.LiveBufferBytes, true);
        }
        catch
        {
            // Resume/observation failures still require an actual wait before releasing ownership.
            child.Terminate(74);
            try { relay.Close(); }
            finally { child.WaitForExit(StdioRelay.CleanupMilliseconds); }
            throw;
        }
        finally { if (cancelRegistered) Console.CancelKeyPress -= cancel; }
    }

    internal static string Quote(string value) => WindowsOwnedChild.Quote(value);

    private static SafeFileHandle DuplicateStandardHandle(int number, bool forChild = false)
    {
        var source = GetStdHandle(number);
        if (source == IntPtr.Zero || source == new IntPtr(-1)) throw new InvalidOperationException("缺少标准流");
        var type = GetFileType(source);
        if (type != 3 && !(forChild && type == 1)) throw new InvalidOperationException("STDIO_REQUIRES_PIPE");
        var current = GetCurrentProcess();
        if (!DuplicateHandle(current, source, current, out var copy, 0, forChild, 2)) throw new Win32Exception();
        return copy;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GetStdHandle(int number);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetFileType(IntPtr file);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr source, IntPtr targetProcess, out SafeFileHandle target, uint access, bool inherit, uint options);
}
