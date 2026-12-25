using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using SkylinesLink.Deployment;
using SkylinesLink.Launcher;
using SkylinesLink.Setup;
using SkylinesLink.Shared.Processes;
using SkylinesLink.Shared.Installation;

internal static class ProcessProbe
{
    private const uint Synchronize = 0x00100000;

    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] is "hidden-game-window" or "hidden-game-child" or "hidden-game-job-boundary" or "hidden-game-different-dpi" or
            "hidden-game-startup-visibility" or "hidden-game-visibility-fixture" or
            "hidden-game-launcher-fixture" or "hidden-game-worker-fixture" or "hidden-game-host-fixture")
            return QuietGameWindowProbe.Run(args);
        if (args.Length is 2 or 3 && args[0] == "game-launch-authority-fixture")
            return GameLaunchAuthorityProbe.Run(args[1], args.Length == 3 ? int.Parse(args[2], CultureInfo.InvariantCulture) : null);
        if (args.Length == 5 && args[0] == "visible-game-child")
            return QuietGameWindowProbe.VisibleChild(args[1], args[2], args[3]);
        if (args.Length == 5 && args[0] == "claimed-probe-child")
            return args[2] == GameLaunchReceipt.ArgumentPrefix + args[1] && args[3] == "-hideWindow" &&
                args[4].StartsWith(GameLaunchReceipt.WindowContainerArgumentPrefix, StringComparison.Ordinal) ? 23 : 2;
        if (args.Length == 5 && args[0] == "install-game-fixture")
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(args[4], "^probe-[a-f0-9]{24}$")) return 2;
            var target = GameInstallTargets.Select(args[2], args[3]);
            if (target == null) return 2;
            Console.OutputEncoding = new UTF8Encoding(false);
            try { Console.WriteLine(JsonSerializer.Serialize(LocalModInstallation.Install(args[1], target, args[4]))); }
            catch (LocalModInstallException failure)
            {
                Console.Error.WriteLine($"{failure.Step}: {failure.InnerException?.Message}");
                return 1;
            }
            return 0;
        }
        if (args.Length == 4 && args[0] == "uninstall-local-mod-fixture")
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(args[3], "^probe-[a-f0-9]{24}$")) return 2;
            var target = GameInstallTargets.Select(args[1], args[2]);
            if (target == null) return 2;
            Console.OutputEncoding = new UTF8Encoding(false);
            try { Console.WriteLine(JsonSerializer.Serialize(LocalModInstallation.Uninstall(target, args[3]))); }
            catch (LocalModInstallException failure)
            {
                Console.Error.WriteLine($"{failure.Step}: {failure.InnerException?.Message}");
                return 1;
            }
            return 0;
        }
        if (args.Length is 3 or 4 && args[0] == "local-mod-launch-guard")
        {
            var target = GameInstallTargets.Select(args[1], args[2]);
            if (target == null) return 2;
            try
            {
                if (target.HasLocalRemovalRecord()) return 27;
                if (args.Length == 4) CorePackage.RequireNoPendingLocalUpdate(CorePackage.EnvironmentRoot(args[3]));
                return 0;
            }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { return 27; }
        }
        if (args.Length >= 3 && args[0] == "game-install-targets")
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.WriteLine(JsonSerializer.Serialize(GameInstallTargets.Discover(args[1], args[2], args[3..])));
            return 0;
        }
        if (args.Length >= 2 && args[0] is "steam-game-launch-target" or "steam-game-ordinary-launch-target")
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            bool allowWithoutObservedData = args[0] == "steam-game-ordinary-launch-target";
            Console.WriteLine(JsonSerializer.Serialize(GameInstallTargets.ResolveSteamLaunch(args[1], args[2..], allowWithoutObservedData)));
            return 0;
        }
        if (args.Length == 1 && args[0] == "steam-game-launch-readback")
        {
            var installation = GameInstallTargets.ResolveSteamLaunch();
            if (installation == null) return 2;
            using var target = SteamGameLaunchTarget.Open(installation);
            if (!target.IsGameStoppedInSameSession()) return 2;
            using var player = target.OpenVerifiedHiddenPlayer();
            Console.WriteLine(JsonSerializer.Serialize(new { bound = true, nativeHiddenStartup = player != null }));
            return player != null ? 0 : 2;
        }
        if (args.Length == 1 && args[0] == "steam-game-creation-slot")
        {
            var executable = Environment.ProcessPath!;
            uint? RunContender()
            {
                var command = new StringBuilder(WindowsOwnedChild.Quote(executable)).Append(" steam-game-creation-contender");
                using var child = IndependentProcess.Start(executable, AppContext.BaseDirectory, command, out _);
                using var exited = child.BorrowExitSignal();
                return exited.WaitOne(5000) ? child.ReadExit().ExitCode : null;
            }
            uint? rejected;
            using (GameInstallTargets.AcquireCreationSlot()) rejected = RunContender();
            return rejected == 27 && RunContender() == 0 ? 0 : 2;
        }
        if (args.Length == 1 && args[0] == "steam-game-creation-contender")
        {
            try
            {
                using var slot = GameInstallTargets.AcquireCreationSlot();
                return 0;
            }
            catch (InvalidOperationException) { return 27; }
        }
        if (args.Length == 1 && args[0] == "steam-game-environment")
        {
            string executable = Environment.ProcessPath!;
            string steamDirectory = Path.Combine(AppContext.BaseDirectory, "Steam 示例");
            Environment.SetEnvironmentVariable("SKYLINESLINK_FIXTURE_PARENT_ONLY", "fixture");
            Environment.SetEnvironmentVariable("USERPROFILE", "fixture-parent-profile");
            Environment.SetEnvironmentVariable("SystemRoot", "fixture-parent-system-root");
            string block = SteamGameLaunchTarget.BuildEnvironment(AppContext.BaseDirectory, steamDirectory);
            var command = new StringBuilder(WindowsOwnedChild.Quote(executable)).Append(" steam-game-environment-child ")
                .Append(WindowsOwnedChild.Quote(steamDirectory));
            using var child = IndependentProcess.Start(executable, AppContext.BaseDirectory, command, out _, environmentBlock: block);
            using var exited = child.BorrowExitSignal();
            if (!exited.WaitOne(8000) || child.ReadExit() != (true, 27u)) return 2;
            Console.WriteLine("{\"verified\":true}");
            return 0;
        }
        if (args.Length == 2 && args[0] == "steam-game-environment-child")
        {
            string expectedPath = AppContext.BaseDirectory + ";" + args[1] + ";";
            return Environment.GetEnvironmentVariable("SteamAppId") == "949230" &&
                Environment.GetEnvironmentVariable("SteamGameId") == "949230" &&
                Environment.GetEnvironmentVariable("PATH")?.StartsWith(expectedPath, StringComparison.Ordinal) == true &&
                Environment.GetEnvironmentVariable("SKYLINESLINK_FIXTURE_PARENT_ONLY") == null &&
                Environment.GetEnvironmentVariable("USERPROFILE") == Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) &&
                Environment.GetEnvironmentVariable("SystemRoot") == Environment.GetFolderPath(Environment.SpecialFolder.Windows) ? 27 : 2;
        }
        if (args.Length == 3 && args[0] == "initial-local-access" && args[2] is "read" or "control")
            return HistoryProbe.CheckInitialLocalAccess(args[1], args[2] == "control");
        if (args.Length == 1 && args[0] == "hold-child-exit") return HoldChildExit();
        if (args.Length == 1 && args[0] == "child-exit-code") return 23;
        if (args.Length > 0 && args[0] == "task-rules") return TaskRuleProbe.Run(args);
        if (args is ["lost-access-reply", var accessEnvironment, var accessProfile] &&
            accessEnvironment.StartsWith("probe-", StringComparison.Ordinal))
        {
            using var package = CorePackage.OpenActive(accessEnvironment);
            return LocalAccessCommand.VerifyAsync(package, accessEnvironment, accessProfile,
                AccessAction.FirstRead, acknowledged: false).GetAwaiter().GetResult();
        }
        if (args is ["local-access-fixture", var environment, var pid, var accessCommand, var profile] &&
            environment.StartsWith("probe-", StringComparison.Ordinal))
        {
            var result = LocalAccessCommand.SendAsync(environment, int.Parse(pid, CultureInfo.InvariantCulture),
                "SkylinesLink.RuntimeProbe.exe", Enum.Parse<AccessAction>(accessCommand), profile).GetAwaiter().GetResult();
            Console.WriteLine(result);
            return 0;
        }
        if (args.Length > 0 && (args[0] == "history-fixture" || args[0] == "history-root" || args[0] == "history-acl")) return HistoryProbe.Run(args);
        if (args.Length == 8 && args[0] == "relay-run")
        {
            var result = OwnedProcess.RunStdio(args[1], new[] { args[2], "--transport", "stdio", "--profile", args[4], "--environment", args[5], "--core-manifest-sha256", args[6] }, args[3]);
            File.WriteAllText(args[7], JsonSerializer.Serialize(new { code = result.Code, cause = result.Cause, workersJoined = result.WorkersJoined, remainingBufferBytes = result.RemainingBufferBytes, childExited = result.ChildExited }), new UTF8Encoding(false));
            return result.Code;
        }
        if (args.Length == 2 && args[0] == "preparation-boundary")
        {
            using var paths = new PreparationFiles();
            paths.HoldDirectory(args[1], false);
            using var manifest = paths.OpenWritable(Path.Combine(args[1], "preparation-manifest.json"), createNew: true, canRename: true);
            manifest.Write(System.Text.Encoding.UTF8.GetBytes("manifest-probe"));
            manifest.Flush(true);
            using var payload = new FileStream(Path.Combine(args[1], "payload.txt"), FileMode.Open, FileAccess.Read, FileShare.Read);
            Console.WriteLine("held");
            if (Console.ReadLine() != "publish") return 2;
            paths.PublishFile(manifest, Path.Combine(args[1], "core-manifest.json"));
            Console.WriteLine("published");
            Console.ReadLine();
            return 0;
        }
        if (args is ["hold-launch"] or ["hold-read" or "hold-file", _])
        {
            using IDisposable hold = args[0] switch
            {
                "hold-launch" => GameInstallTargets.AcquireCreationSlot(),
                "hold-read" => new FileStream(args[1], FileMode.Open, FileAccess.Read, FileShare.Read),
                _ => new FileStream(args[1], FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
            };
            Console.WriteLine("held");
            Console.ReadLine();
            return 0;
        }
        if (args.Length == 5 && args[0] == "child" && args[3] == "--stdio-relay")
        {
            var unrelated = new IntPtr(long.Parse(args[1]));
            var inherited = ReferencesEvent(unrelated, args[2]);
            if (!IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out var inJob)) throw new Win32Exception();
            using var input = new NamedPipeClientStream(".", "skylineslink-stdio-" + args[4] + "-in", PipeDirection.InOut, PipeOptions.Asynchronous);
            using var output = new NamedPipeClientStream(".", "skylineslink-stdio-" + args[4] + "-out", PipeDirection.InOut, PipeOptions.Asynchronous);
            Task.WhenAll(input.ConnectAsync(5000), output.ConnectAsync(5000)).GetAwaiter().GetResult();
            var bytes = Encoding.UTF8.GetBytes($"{{\"inJob\":{inJob.ToString().ToLowerInvariant()},\"inheritedUnrelatedHandle\":{inherited.ToString().ToLowerInvariant()}}}\n");
            output.WriteAsync(bytes).AsTask().GetAwaiter().GetResult();
            return inJob && !inherited ? 0 : 1;
        }
        string eventName = @"Local\SkylinesLink.ProcessProbe." + Guid.NewGuid().ToString("N");
        var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Inherit = true };
        using var unrelatedEvent = CreateEventW(ref attributes, true, true, eventName);
        if (unrelatedEvent.IsInvalid) throw new Win32Exception();
        IntPtr handle = unrelatedEvent.DangerousGetHandle();
        if (!ReferencesEvent(handle, eventName)) throw new InvalidOperationException("The control event did not match its actual handle.");
        using var anotherSignaledEvent = CreateEventW(ref attributes, true, true, null);
        if (anotherSignaledEvent.IsInvalid) throw new Win32Exception();
        if (ReferencesEvent(anotherSignaledEvent.DangerousGetHandle(), eventName))
            throw new InvalidOperationException("Another signaled event matched the control event.");
        return OwnedProcess.RunStdio(Environment.ProcessPath!, new[] { "child", handle.ToInt64().ToString(), eventName }, AppContext.BaseDirectory).Code;
    }

    private static int HoldChildExit()
    {
        using var input = WindowsOwnedChild.OpenNull();
        using var output = WindowsOwnedChild.OpenNull();
        using var error = WindowsOwnedChild.OpenNull();
        using var child = WindowsOwnedChild.CreateSuspended(Environment.ProcessPath!, new[] { "child-exit-code" },
            AppContext.BaseDirectory, input, output, error);
        int processId = checked((int)child.ProcessId);
        using var process = Process.GetProcessById(processId);
        string creationTime = process.StartTime.ToUniversalTime().ToFileTimeUtc().ToString(CultureInfo.InvariantCulture);
        Console.WriteLine(JsonSerializer.Serialize(new { processId, creationTime }));
        if (Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(28)).GetAwaiter().GetResult() != "exit") return 1;
        child.Resume();
        if (!child.WaitForExit(5000) || child.ExitCode != 23) return 1;
        Console.WriteLine("exited");
        Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(28)).GetAwaiter().GetResult();
        return 0;
    }

    private static bool ReferencesEvent(IntPtr value, string name)
    {
        using var expected = OpenEventW(Synchronize, false, name);
        if (expected.IsInvalid) throw new Win32Exception();
        // If opening our new reference took the candidate's numeric slot,
        // that slot was previously free. An inherited handle would occupy it.
        return expected.DangerousGetHandle() != value && CompareObjectHandles(value, expected);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Length; public IntPtr Descriptor; [MarshalAs(UnmanagedType.Bool)] public bool Inherit; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateEventW(ref SecurityAttributes attributes, bool manual, bool initial, string? name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle OpenEventW(uint access, bool inherit, string name);
    [DllImport("KernelBase.dll")] private static extern bool CompareObjectHandles(IntPtr first, SafeFileHandle second);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
}
