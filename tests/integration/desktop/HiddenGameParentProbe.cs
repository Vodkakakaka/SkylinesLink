using System;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using System.Text.Json;
using System.Threading;
using SkylinesLink.Deployment;
using SkylinesLink.Launcher;
using SkylinesLink.Mod.Native;
using SkylinesLink.Shared.Processes;

internal static class HiddenGameParentProbe
{
    private const int Left = -80, Top = 48, Width = 1600, Height = 900;
    private const string VisibilityDesktopPrefix = "SkylinesLinkVisibility-";

    internal static int Run(string[] args)
    {
        if (args.Length == 1 && args[0] == "hidden-game-job-boundary")
            return VerifyJobBoundary();
        if (args.Length == 1 && args[0] == "hidden-game-startup-visibility")
            return VerifyStartupVisibility();
        if (args.Length == 2 && args[0] == "hidden-game-visibility-fixture")
        {
            if (!OnVisibilityDesktop(args[1])) return 2;
            foreach (string exposure in new[] { "visible-unity", "visible-auxiliary", "brief-unity", "destroyed-auxiliary",
                "fatal-dialog", "other-dialog" })
            {
                int result = RunParent(exposure: exposure);
                if (result != 0) return result;
            }
            foreach (string exposure in new[] { "attachment-auxiliary", "attachment-unity", "attachment-backlog", "attachment-resize" })
            {
                int transition = RunParent(exposure: exposure);
                if (transition != 0) return transition;
            }
            if (!VerifyAbortBeforeExecution()) return 7;
            return RunParent(showHiddenControl: true);
        }
        if (args.Length == 2 && args[0] == "hidden-game-launcher-fixture")
            return RunLauncherFixture(args[1]);
        if (args.Length == 2 && args[0] == "hidden-game-worker-fixture")
            return RunWorkerFixture(args[1]);
        if (args.Length == 2 && args[0] == "hidden-game-host-fixture")
        {
            using var ready = EventWaitHandle.OpenExisting(args[1] + ".HostReady");
            ready.Set();
            Thread.Sleep(15000);
            return 15;
        }
        if (args.Length is 6 or 7 && args[0] == "hidden-game-child")
            return Child(args);
        if (args.Length == 1 && args[0] == "hidden-game-dpi-mismatch")
            return RunParent(dpiMismatch: true);
        if (args.Length != 1 || args[0] != "hidden-game-parent") return 2;
        return RunParent();
    }

    internal static void VerifyAuthorizedWorker(GameLaunchIdentity request, string token, string receiptPath, GameLaunchMode mode,
        bool dpiMismatch = false)
    {
        string name = @"Local\SkylinesLink.WindowFixture." + Guid.NewGuid().ToString("N");
        using var proceed = new EventWaitHandle(true, EventResetMode.ManualReset, name);
        using var windowCreated = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Created");
        using var graphicsReady = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".GraphicsReady");
        using var detach = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Detach");
        using var leave = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Exit");
        string executable = Environment.ProcessPath!;
        try
        {
            var result = GameLaunchWorker.Run(request, token, mode, executable, AppContext.BaseDirectory,
                ["hidden-game-child", name, Environment.ProcessId.ToString(CultureInfo.InvariantCulture), dpiMismatch ? "systemDpi" : "perMonitorV2"]);
            if (dpiMismatch ? result != (false, false, 0u) : result != (true, true, null))
                throw new InvalidOperationException($"The launch worker did not report the expected window outcome: {result}.");
            using var file = File.OpenRead(receiptPath);
            var receipt = GameLaunchReceipt.Read(file) ?? throw new InvalidOperationException("The launch receipt did not complete.");
            if (receipt.Execution != GameLaunchExecution.Released || receipt.Mode != mode || receipt.WindowAttachment !=
                (dpiMismatch ? GameLaunchAttachment.DpiMismatch : GameLaunchAttachment.Attached))
                throw new InvalidOperationException("The chosen mode or observed window attachment was not preserved.");
            if (dpiMismatch)
            {
                VerifySignalReleased(GameLaunchReceipt.AttachmentEventName(request.RequestId));
                VerifySignalReleased(GameLaunchReceipt.HandoffEventName(request.RequestId));
                return;
            }
            using var game = WindowsProcessObservation.Open(checked((int)receipt.ProcessId), receipt.CreationTime, out _);
            if (game?.HasExited != false) throw new InvalidOperationException("The launched process did not survive window handoff.");
            using var exited = game.BorrowExitSignal();
            leave.Set();
            if (!exited.WaitOne(6000) || game.ReadExit() != (true, 0u))
                throw new InvalidOperationException("The launched window fixture did not exit normally.");
            VerifySignalReleased(GameLaunchReceipt.AttachmentEventName(request.RequestId));
            VerifySignalReleased(GameLaunchReceipt.HandoffEventName(request.RequestId));
        }
        finally { leave.Set(); }
    }

    internal static void VerifyVisibleWorker(GameLaunchIdentity request, string token, string receiptPath, GameLaunchMode mode)
    {
        string name = @"Local\SkylinesLink.VisibleFixture." + Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Ready");
        using var leave = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Exit");
        try
        {
            var result = GameLaunchWorker.Run(request, token, mode, Environment.ProcessPath!, AppContext.BaseDirectory,
                ["visible-game-child", name, request.RequestId.ToString("N"), receiptPath]);
            if (result != (false, false, null) || !ready.WaitOne(5000))
                throw new InvalidOperationException("The visible child did not use the native startup defaults.");
            using var file = File.OpenRead(receiptPath);
            var receipt = GameLaunchReceipt.Read(file);
            if (receipt?.Execution != GameLaunchExecution.Released || receipt.Mode != mode || receipt.WindowAttachment != GameLaunchAttachment.NotRequested)
                throw new InvalidOperationException("The visible choice was not preserved.");
            using var game = WindowsProcessObservation.Open(checked((int)receipt.ProcessId), receipt.CreationTime, out _);
            if (game?.HasExited != false) throw new InvalidOperationException("The visible child did not survive its worker.");
            using var exited = game.BorrowExitSignal();
            leave.Set();
            if (!exited.WaitOne(5000) || game.ReadExit() != (true, 0u))
                throw new InvalidOperationException("The visible child did not exit normally.");
        }
        finally { leave.Set(); }
    }

    internal static int VisibleChild(string name, string expectedRequest, string receiptPath)
    {
        var request = GameLaunchReceipt.ReadRequestArgument(Environment.GetCommandLineArgs());
        if (request == Guid.Empty || request.ToString("N") != expectedRequest) return 2;
        using (var file = new FileStream(receiptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var current = WindowsProcessObservation.OpenCandidate(Environment.ProcessId))
        {
            var receipt = GameLaunchReceipt.ReadProcessIdentity(file);
            if (receipt?.ProcessId != Environment.ProcessId || receipt.CreationTime != current?.CreationTime) return 2;
        }
        GetStartupInfoW(out var startup);
        if ((startup.Flags & 7) != 0) return 2;
        VerifySignalReleased(GameLaunchReceipt.AttachmentEventName(request));
        VerifySignalReleased(GameLaunchReceipt.HandoffEventName(request));
        using var ready = EventWaitHandle.OpenExisting(name + ".Ready");
        using var leave = EventWaitHandle.OpenExisting(name + ".Exit");
        ready.Set();
        return leave.WaitOne(8000) ? 0 : 4;
    }

    private static void VerifySignalReleased(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var leaked)) return;
        leaked!.Dispose();
        throw new InvalidOperationException("The launch still owns an attachment or handoff event.");
    }

    private static int VerifyJobBoundary()
    {
        string name = @"Local\SkylinesLink.GameLifetimeFixture." + Guid.NewGuid().ToString("N");
        using var hostReady = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".HostReady");
        using var attached = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Attached");
        using var verify = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Verify");
        using var done = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Done");
        using var launcher = StartFixture("hidden-game-launcher-fixture", name);
        using var exited = launcher.BorrowExitSignal();
        try
        {
            if (!exited.WaitOne(10000) || launcher.ReadExit() != (true, 0u)) return 5;
            verify.Set();
            if (!done.WaitOne(10000)) return 5;
        }
        finally { verify.Set(); }
        Console.WriteLine(JsonSerializer.Serialize(new { hostJobClosed = true, launcherExited = true, windowSurvived = true, sameGameExited = true }));
        return 0;
    }

    private static int RunLauncherFixture(string name)
    {
        using var ready = EventWaitHandle.OpenExisting(name + ".HostReady");
        using var attached = EventWaitHandle.OpenExisting(name + ".Attached");
        using var input = WindowsOwnedChild.OpenNull();
        using var output = WindowsOwnedChild.OpenNull();
        using var error = WindowsOwnedChild.OpenNull();
        using var host = WindowsOwnedChild.CreateSuspended(Environment.ProcessPath!, ["hidden-game-host-fixture", name],
            AppContext.BaseDirectory, input, output, error);
        using var observation = WindowsProcessObservation.OpenCandidate(checked((int)host.ProcessId));
        if (observation is null) return 5;
        using var hostExit = observation.BorrowExitSignal();
        host.Resume();
        if (!ready.WaitOne(2500)) return 5;
        using var worker = StartFixture("hidden-game-worker-fixture", name);
        if (!attached.WaitOne(3500) || worker.HasExited != false || observation.HasExited != false) return 5;
        host.Dispose();
        return hostExit.WaitOne(3000) && observation.HasExited == true ? 0 : 5;
    }

    private static int RunWorkerFixture(string name)
    {
        using var attached = EventWaitHandle.OpenExisting(name + ".Attached");
        using var verify = EventWaitHandle.OpenExisting(name + ".Verify");
        using var done = EventWaitHandle.OpenExisting(name + ".Done");
        int result = RunParent((parent, window) =>
        {
            attached.Set();
            return verify.WaitOne(7000) && parent.TryEmbed() == GameLaunchAttachment.Attached && parent.AttachedWindow == window &&
                !IsWindowVisible(parent.Handle) && !IsWindowVisible(window);
        });
        if (result == 0) done.Set();
        return result;
    }

    private static WindowsProcessObservation StartFixture(string mode, string name)
    {
        string executable = Environment.ProcessPath!;
        var command = new StringBuilder(WindowsOwnedChild.Quote(executable))
            .Append(' ').Append(WindowsOwnedChild.Quote(mode)).Append(' ').Append(WindowsOwnedChild.Quote(name));
        return IndependentProcess.Start(executable, AppContext.BaseDirectory, command, out _);
    }

    private static int VerifyStartupVisibility()
    {
        string desktopName = VisibilityDesktopPrefix + Guid.NewGuid().ToString("N");
        IntPtr desktop = CreateDesktopW(desktopName, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            string executable = Environment.ProcessPath!;
            var command = IndependentProcess.GameCommand(executable, ["hidden-game-visibility-fixture", desktopName], Guid.Empty);
            using var child = IndependentProcess.Start(executable, AppContext.BaseDirectory, command, out _,
                new WindowsOwnedChild.StartupInfo { Desktop = @"WinSta0\" + desktopName });
            using var exited = child.BorrowExitSignal();
            if (!exited.WaitOne(30000) || child.ReadExit() != (true, 0u))
            {
                Console.Error.WriteLine($"Startup visibility fixture exit: {child.ReadExit().ExitCode}");
                return 6;
            }
            Console.WriteLine(JsonSerializer.Serialize(new { visibleUnityRejectedBeforeGraphics = true, visibleAuxiliaryRejected = true,
                transientUnityShowObserved = true, destroyedWindowRejectedAsUnresolved = true,
                childControlDoesNotReject = true, attachedAuxiliaryWindowObserved = true,
                auxiliaryDuringAttachmentRejected = true, mainWindowDuringAttachmentRejected = true,
                queuedMessagesDeferAttachment = true, attachmentConfirmedAfterQueueDrains = true,
                resizeDuringAttachmentKeptSameWindow = true,
                failedObserverCanceledBeforeExecution = true, fatalDialogClosed = true, unrelatedDialogRetained = true }));
            return 0;
        }
        finally
        {
            if (!CloseDesktop(desktop)) throw new System.ComponentModel.Win32Exception();
        }
    }

    private static bool OnVisibilityDesktop(string? expected = null)
    {
        var name = new StringBuilder(64);
        return GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), 2, name, (uint)(name.Capacity * sizeof(char)), out _) &&
            (expected == null ? name.ToString().StartsWith(VisibilityDesktopPrefix, StringComparison.Ordinal) : name.ToString() == expected);
    }

    private static bool VerifyAbortBeforeExecution()
    {
        string executable = Environment.ProcessPath!;
        uint created = 0, reported = 0;
        var expected = new InvalidOperationException("Fixture observation was refused.");
        try
        {
            var command = IndependentProcess.GameCommand(executable, ["child-exit-code"], Guid.Empty);
            using var unexpected = IndependentProcess.Start(executable, AppContext.BaseDirectory, command, out reported,
                beforeExecution: (pid, _) => { created = pid; throw expected; });
            return false;
        }
        catch (InvalidOperationException error) when (ReferenceEquals(error, expected))
        {
            if (reported != 0 || created == 0) return false;
            using var child = WindowsProcessObservation.OpenCandidate(checked((int)created));
            return child == null || child.ReadExit() == (true, 1u);
        }
    }

    private static int RunParent(Func<HiddenGameParent, IntPtr, bool>? observeLifetime = null, bool dpiMismatch = false,
        string? exposure = null, bool showHiddenControl = false)
    {
        bool dialog = exposure is "fatal-dialog" or "other-dialog";
        string name = "Local\\SkylinesLink.WindowFixture." + Guid.NewGuid().ToString("N");
        using var proceed = new EventWaitHandle(false, EventResetMode.ManualReset, name, out bool created);
        if (!created) return 2;
        using var windowCreated = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Created");
        using var graphicsReady = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".GraphicsReady");
        using var detach = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Detach");
        using var handoff = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".HandedOff");
        using var leave = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Exit");
        IntPtr originalDpi = GetThreadDpiAwarenessContext();
        using var launcher = new HiddenGameParent();
        if (!AreDpiAwarenessContextsEqual(originalDpi, GetThreadDpiAwarenessContext()) ||
            !AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(launcher.Handle), new IntPtr(-4))) return 2;
        string executable = Environment.ProcessPath!;
        string directory = Path.GetDirectoryName(executable)!;
        try
        {
            launcher.Start(executable, directory, ["-parentHWND"]);
            return 2;
        }
        catch (ArgumentException) when (launcher.ProcessId == 0) { }
        launcher.Start(executable, directory, ["hidden-game-child", name, Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            exposure ?? (dpiMismatch ? "systemDpi" : showHiddenControl ? "hidden-control" : "perMonitorV2")]);
        try
        {
            if (launcher.ProcessId == 0 || launcher.CreationTime <= 0 || launcher.WaitForExit(0)) return 3;
            bool refused = false;
            try { launcher.Dispose(); }
            catch (InvalidOperationException) { refused = true; }
            if (!refused) return 3;
            refused = false;
            try { launcher.Start(executable, directory, []); }
            catch (InvalidOperationException) { refused = true; }
            if (!refused) return 3;
            // The transient modes finish showing/hiding before the first parent
            // message dispatch or enumeration.
            bool transient = exposure is "brief-unity" or "destroyed-auxiliary";
            bool seen = transient ? windowCreated.WaitOne(4000) : PumpUntil(() => windowCreated.WaitOne(0), launcher);
            if (!seen || GetWindow(launcher.Handle, 5) != IntPtr.Zero)
                return 3;
            if (dialog)
            {
                if (!PumpUntil(() => launcher.TryEmbed() == GameLaunchAttachment.VisibleStartupWindow, launcher) ||
                    launcher.AttachedWindow != IntPtr.Zero) return 3;
                bool closed = launcher.TryCloseStartupErrorDialog();
                if (exposure == "other-dialog") return !closed && !launcher.WaitForExit(0) ? 0 : 3;
                return closed && launcher.WaitForExit(4000) && launcher.ReadExit() == (true, 0u) ? 0 : 4;
            }
            if (exposure is "attachment-auxiliary" or "attachment-unity" or "attachment-backlog" or "attachment-resize")
            {
                if (launcher.TryEmbed() != GameLaunchAttachment.Unconfirmed) return 3;
                proceed.Set();
                var result = GameLaunchAttachment.Unconfirmed;
                bool observedPendingAttachment = false;
                bool received = PumpUntil(() =>
                {
                    result = launcher.TryEmbed();
                    observedPendingAttachment |= result == GameLaunchAttachment.Unconfirmed && launcher.AttachedWindow != IntPtr.Zero;
                    return result != GameLaunchAttachment.Unconfirmed;
                }, launcher);
                bool visible = result == GameLaunchAttachment.VisibleStartupWindow;
                bool rejected = result == GameLaunchAttachment.Rejected;
                bool expected = exposure switch
                {
                    "attachment-backlog" => result == GameLaunchAttachment.Attached && observedPendingAttachment,
                    "attachment-resize" => result == GameLaunchAttachment.Attached,
                    "attachment-unity" => visible || rejected,
                    _ => visible
                };
                var embedded = EmbeddedGameWindow.Find(launcher.Handle, launcher.ProcessId);
                if (!received || !expected ||
                    launcher.TryEmbed() != result || launcher.AttachedWindow == IntPtr.Zero ||
                    EmbeddedGameWindow.StartupWindowWasVisible(launcher.Handle) != visible ||
                    embedded?.ReadHidden() != true || !launcher.WaitForHandoffOrExit(detach, handoff) ||
                    launcher.Handle != IntPtr.Zero || launcher.WaitForExit(0) || embedded.ReadHidden() != false)
                {
                    Console.Error.WriteLine($"Unexpected startup result before same-window handoff: {result}.");
                    return 8;
                }
                leave.Set();
                return launcher.WaitForExit(12000) && launcher.ReadExit() == (true, 0u) ? 0 : 4;
            }
            if (exposure != null)
            {
                var expected = exposure == "destroyed-auxiliary" ? GameLaunchAttachment.Rejected : GameLaunchAttachment.VisibleStartupWindow;
                if (launcher.TryEmbed() != expected || launcher.TryEmbed() != expected || launcher.AttachedWindow != IntPtr.Zero ||
                    EmbeddedGameWindow.StartupWindowWasVisible(launcher.Handle) != (expected == GameLaunchAttachment.VisibleStartupWindow)) return 3;
                leave.Set();
                return launcher.WaitForExit(12000) && launcher.ReadExit() == (true, 0u) ? 0 : 4;
            }
            if (launcher.TryEmbed() != GameLaunchAttachment.Unconfirmed || EmbeddedGameWindow.StartupWindowWasVisible(launcher.Handle)) return 3;
            proceed.Set();
            if (showHiddenControl && (!graphicsReady.WaitOne(4000) || !QueueMessages(GetCurrentThreadId()) ||
                launcher.TryEmbed() != GameLaunchAttachment.Unconfirmed || launcher.AttachedWindow != IntPtr.Zero)) return 9;
            if (dpiMismatch)
            {
                if (!PumpUntil(() => graphicsReady.WaitOne(0), launcher) || launcher.TryEmbed() != GameLaunchAttachment.DpiMismatch ||
                    launcher.AttachedWindow != IntPtr.Zero || GetWindow(launcher.Handle, 5) != IntPtr.Zero) return 3;
            }
            else
            {
                if (!PumpUntil(() => launcher.TryEmbed() == GameLaunchAttachment.Attached, launcher)) return 3;
                IntPtr window = launcher.AttachedWindow;
                if (window == IntPtr.Zero || launcher.TryReleaseAfterHandoff(window)) return 3;
                var embedded = EmbeddedGameWindow.Find(launcher.Handle, launcher.ProcessId);
                if (embedded?.ReadHidden() != true || !embedded.IsStillHidden() ||
                    EmbeddedGameWindow.Find(launcher.Handle, checked((uint)Environment.ProcessId)) != null) return 3;
                if (observeLifetime is not null && !observeLifetime(launcher, window)) return 5;
                if (!launcher.WaitForHandoffOrExit(detach, handoff) ||
                    launcher.Handle != IntPtr.Zero || launcher.WaitForExit(0) || embedded.ReadHidden() != false || embedded.IsStillHidden())
                {
                    Console.Error.WriteLine($"Window fixture handoff failed: {launcher.ReadExit()}");
                    return 3;
                }
            }
        }
        finally
        {
            if (dialog && !launcher.WaitForExit(0))
            {
                using var fixture = Process.GetProcessById(checked((int)launcher.ProcessId));
                _ = fixture.CloseMainWindow();
            }
            proceed.Set();
            detach.Set();
            leave.Set();
            if (!launcher.WaitForExit(12000)) throw new TimeoutException("The startup fixture did not exit.");
        }
        var exit = launcher.ReadExit();
        if (exit != (true, 0u))
        {
            Console.Error.WriteLine($"Window fixture exit: {exit.ExitCode}");
            return 4;
        }
        if (dpiMismatch)
            Console.WriteLine(JsonSerializer.Serialize(new { dpiMismatchRejected = true, exitCode = 0 }));
        else if (observeLifetime is null)
            Console.WriteLine(JsonSerializer.Serialize(new
            { started = true, initialSize = true, hiddenParent = true, launcherEmbedded = true, embeddedPinVerified = true, releasedSameWindow = true, exitCode = 0 }));
        return 0;
    }

    private static bool PumpUntil(Func<bool> observed, HiddenGameParent owner)
    {
        var deadline = Stopwatch.StartNew();
        while (!observed())
            if (deadline.ElapsedMilliseconds >= 4000 || owner.WaitForExit(15)) return false;
        return true;
    }

    private static int Child(string[] args)
    {
        using var proceed = EventWaitHandle.OpenExisting(args[1]);
        using var windowCreated = EventWaitHandle.OpenExisting(args[1] + ".Created");
        using var graphicsReady = EventWaitHandle.OpenExisting(args[1] + ".GraphicsReady");
        using var detach = EventWaitHandle.OpenExisting(args[1] + ".Detach");
        using var leave = EventWaitHandle.OpenExisting(args[1] + ".Exit");
        bool dialog = args[3] is "fatal-dialog" or "other-dialog";
        bool exposesStartup = args[3] is "visible-unity" or "visible-auxiliary" or "brief-unity" or "destroyed-auxiliary";
        bool showsMainDuringAttach = args[3] == "attachment-unity";
        bool showsDuringAttach = args[3] == "attachment-auxiliary" || showsMainDuringAttach;
        bool queuesDuringAttach = args[3] == "attachment-backlog";
        bool resizesDuringAttach = args[3] == "attachment-resize";
        int attachedWidth = resizesDuringAttach ? Width + 64 : Width;
        bool showHiddenControl = args[3] == "hidden-control";
        if (!dialog && !exposesStartup && !showsDuringAttach && !queuesDuringAttach && !resizesDuringAttach && !showHiddenControl && args[3] is not ("systemDpi" or "perMonitorV2") ||
            (dialog || exposesStartup || showsDuringAttach || queuesDuringAttach || resizesDuringAttach || showHiddenControl) && !OnVisibilityDesktop() ||
            args[^2] != "-hideWindow" || Array.Exists(args, argument => argument == "-parentHWND") ||
            !uint.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out uint parentPid)) return 10;
        string[] commandLine = Environment.GetCommandLineArgs();
        Guid request = GameLaunchReceipt.ReadRequestArgument(commandLine);
        if ((args.Length == 7) != (request != Guid.Empty)) return 10;
        using var decision = request == Guid.Empty ? null :
            EventWaitHandleAcl.OpenExisting(GameLaunchReceipt.AttachmentEventName(request), EventWaitHandleRights.Synchronize);
        using var handoff = EventWaitHandleAcl.OpenExisting(
            request == Guid.Empty ? args[1] + ".HandedOff" : GameLaunchReceipt.HandoffEventName(request), EventWaitHandleRights.Modify);
        if (decision?.WaitOne(0) == true) return 10;
        bool dpiMismatch = args[3] == "systemDpi";
        IntPtr dpi = new(dpiMismatch ? -2 : -4);
        if (SetThreadDpiAwarenessContext(dpi) == IntPtr.Zero) return 10;
        IntPtr parent = EmbeddedGameWindow.ReadParentArgument(commandLine);
        if (parent == IntPtr.Zero || EmbeddedGameWindow.ReadParentArgument(["fixture", args[^1], args[^1]]) != IntPtr.Zero)
            return 10;
        GetStartupInfoW(out var startup);
        if ((startup.Flags & 7) != 0) return 11;
        uint parentThread = GetWindowThreadProcessId(parent, out uint owner);
        if (parentThread == 0 || owner != parentPid ||
            IsWindowVisible(parent)) return 12;
        if (dialog)
        {
            windowCreated.Set();
            return MessageBoxW(IntPtr.Zero, "Isolated startup fixture.",
                args[3] == "fatal-dialog" ? "Fatal error" : "Other window", 0) == 1 ? 0 : 14;
        }
        const uint toolWindowNoActivate = 0x08000080, overlappedWindow = 0x00cf0000, popupWindow = 0x80000000;
        bool popup = request != Guid.Empty;
        IntPtr module = GetModuleHandleW(null);
        IntPtr transitionWindow = IntPtr.Zero;
        bool transitionRan = false, transitionObserved = false;
        WindowProcedure? transitionProcedure = showsDuringAttach || queuesDuringAttach || resizesDuringAttach ? ObserveStyleChange : null;
        var windowClass = new WindowClass
        {
            WindowProcedure = transitionProcedure == null
                ? GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW")
                : Marshal.GetFunctionPointerForDelegate(transitionProcedure),
            Instance = module,
            Name = EmbeddedGameWindow.UnityClass
        };
        if (windowClass.WindowProcedure == IntPtr.Zero || RegisterClassW(ref windowClass) == 0) return 13;
        var window = CreateWindowExW(toolWindowNoActivate, EmbeddedGameWindow.UnityClass, "", popup ? popupWindow : overlappedWindow,
            Left, Top, Width, Height,
            IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
        if (window == IntPtr.Zero) return 13;
        try
        {
            if (IsWindowVisible(window) || GetParent(window) != IntPtr.Zero ||
                !AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(window), dpi)) return 14;
            if (!dpiMismatch && (!GetWindowRect(window, out var rect) || rect.Left != Left || rect.Top != Top ||
                rect.Right - rect.Left != Width || rect.Bottom - rect.Top != Height)) return 14;
            IntPtr style = GetWindowLongPtrW(window, -16);
            if (exposesStartup)
            {
                IntPtr shown = args[3] is "visible-unity" or "brief-unity" ? window : CreateWindowExW(toolWindowNoActivate, "Static", "", popupWindow,
                    Left, Top, Width, Height, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
                if (shown == IntPtr.Zero) return 14;
                try
                {
                    ShowWindow(shown, 4);
                    ShowWindow(shown, 4);
                    if (!IsWindowVisible(shown) || GetWindowLongPtrW(window, -21) != IntPtr.Zero ||
                        EmbeddedGameWindow.ReadVisibleTopLevelWindow(checked((uint)Environment.ProcessId)) != true) return 14;
                    if (args[3] == "brief-unity")
                    {
                        ShowWindow(shown, 0);
                        if (IsWindowVisible(shown) || EmbeddedGameWindow.ReadVisibleTopLevelWindow(checked((uint)Environment.ProcessId)) != false)
                            return 14;
                    }
                    else if (args[3] == "destroyed-auxiliary")
                    {
                        if (!DestroyWindow(shown)) return 14;
                        shown = IntPtr.Zero;
                    }
                    windowCreated.Set();
                    return PumpChildUntil(() => leave.WaitOne(0)) && GetParent(window) == IntPtr.Zero ? 0 : 15;
                }
                finally { if (shown != IntPtr.Zero && shown != window) DestroyWindow(shown); }
            }
            if (showHiddenControl)
            {
                IntPtr control = CreateWindowExW(0, "Static", "", 0x40000000, 0, 0, 8, 8, window,
                    IntPtr.Zero, module, IntPtr.Zero);
                if (control == IntPtr.Zero) return 14;
                ShowWindow(control, 4);
                ShowWindow(control, 4);
                if (IsWindowVisible(control)) return 14;
            }
            if (showsDuringAttach)
            {
                transitionWindow = showsMainDuringAttach ? window :
                    CreateWindowExW(toolWindowNoActivate, "Static", "", popupWindow,
                        Left, Top, 64, 64, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
                if (transitionWindow == IntPtr.Zero || IsWindowVisible(transitionWindow)) return 14;
            }
            windowCreated.Set();
            if (!PumpChildUntil(() => proceed.WaitOne(0))) return 15;
            if (GetWindowLongPtrW(window, -16) != style || GetParent(window) != IntPtr.Zero) return 15;
            SetWindowLongPtrW(window, -21, new IntPtr(1));
            graphicsReady.Set();
            if (dpiMismatch)
                return PumpChildUntil(() => (decision ?? leave).WaitOne(0)) && GetParent(window) == IntPtr.Zero &&
                    GetWindowLongPtrW(window, -16) == style &&
                    AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(window), dpi) && !IsWindowVisible(window) ? 0 : 15;

            if (!PumpChildUntil(() => GetParent(window) == parent) || IsWindowVisible(parent) ||
                (GetWindowLongPtrW(window, -16).ToInt64() & 0xC0000000) != 0x40000000 ||
                !GetWindowRect(window, out var embeddedRect) ||
                embeddedRect.Right - embeddedRect.Left != attachedWidth || embeddedRect.Bottom - embeddedRect.Top != Height) return 15;
            if ((showsDuringAttach || queuesDuringAttach || resizesDuringAttach) && (!transitionObserved || IsWindowVisible(transitionWindow))) return 15;
            ShowWindow(window, 4);
            if (IsWindowVisible(window)) return 16;
            if (showHiddenControl)
            {
                EmbeddedGameWindow? owned = null;
                if (!PumpChildUntil(() => (owned = EmbeddedGameWindow.Find(parent, checked((uint)Environment.ProcessId))) != null))
                    return 26;
                if (owned?.ReadHidden() != true) return 26;
                IntPtr auxiliary = CreateWindowExW(toolWindowNoActivate, "Static", "", popupWindow,
                    Left, Top, 64, 64, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
                if (auxiliary == IntPtr.Zero) return 26;
                try
                {
                    ShowWindow(auxiliary, 4);
                    ShowWindow(auxiliary, 4);
                    if (!IsWindowVisible(auxiliary) || IsWindowVisible(window) || owned.ReadHidden() != false) return 26;
                    ShowWindow(auxiliary, 0);
                    if (IsWindowVisible(auxiliary) || owned.ReadHidden() != true) return 26;
                }
                finally { DestroyWindow(auxiliary); }
            }
            if (!PumpChildUntil(() => (decision ?? detach).WaitOne(0))) return 16;
            decision?.Dispose();
            const uint frameStyle = 0x00200000;
            uint embeddedStyle = unchecked((uint)GetWindowLongPtrW(window, -16).ToInt64());
            SetWindowLongPtrW(window, -16, new IntPtr(unchecked((int)(embeddedStyle | frameStyle))));
            if (!GetWindowRect(window, out var beforeHandoff)) return 17;
            var embedded = EmbeddedGameWindow.Find(parent, checked((uint)Environment.ProcessId));
            if (embedded == null || System.Threading.Tasks.Task.Run(embedded.TryHandoff).GetAwaiter().GetResult() ||
                !embedded.IsStillHidden()) return 17;
            if (!embedded.TryHandoff())
            {
                uint failedStyle = unchecked((uint)GetWindowLongPtrW(window, -16).ToInt64());
                if (GetParent(window) == parent) return 21;
                if ((failedStyle & 0x40000000) != 0) return 22;
                if (!IsWindowVisible(window)) return 23;
                return 24;
            }
            if (embedded.TryHandoff()) return 25;
            if (GetParent(window) != IntPtr.Zero || GetWindowThreadProcessId(window, out uint local) == 0 ||
                local != Environment.ProcessId || !IsWindowVisible(window) ||
                (GetWindowLongPtrW(window, -20).ToInt64() & toolWindowNoActivate) != 0x80 ||
                (unchecked((uint)GetWindowLongPtrW(window, -16).ToInt64()) & (0xC0000000 | frameStyle)) !=
                    ((popup ? popupWindow : 0) | frameStyle) ||
                !GetWindowRect(window, out var afterHandoff) || beforeHandoff.Left != afterHandoff.Left ||
                beforeHandoff.Top != afterHandoff.Top || beforeHandoff.Right != afterHandoff.Right ||
                beforeHandoff.Bottom != afterHandoff.Bottom) return 18;
            handoff.Set();
            if (!leave.WaitOne(10000)) return 19;
            return 0;
        }
        finally
        {
            DestroyWindow(window);
            if (transitionWindow != IntPtr.Zero && transitionWindow != window) DestroyWindow(transitionWindow);
            GC.KeepAlive(transitionProcedure);
        }

        IntPtr ObserveStyleChange(IntPtr target, uint message, IntPtr wParam, IntPtr lParam)
        {
            const uint styleChanging = 0x007c;
            if (message == styleChanging && wParam.ToInt64() == -16 &&
                (transitionWindow != IntPtr.Zero || queuesDuringAttach || resizesDuringAttach) && !transitionRan)
            {
                transitionRan = true;
                if (resizesDuringAttach)
                    transitionObserved = SetWindowPos(target, IntPtr.Zero, 0, 0, attachedWidth, Height, 0x0002 | 0x0004 | 0x0010);
                else if (queuesDuringAttach) transitionObserved = QueueMessages(parentThread);
                else
                {
                    ShowWindow(transitionWindow, 4);
                    ShowWindow(transitionWindow, 4);
                    transitionObserved = IsWindowVisible(transitionWindow);
                    ShowWindow(transitionWindow, 0);
                }
            }
            return DefWindowProcW(target, message, wParam, lParam);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    private static bool QueueMessages(uint thread)
    {
        for (int i = 0; i < 160; i++)
            if (!PostThreadMessageW(thread, 0, IntPtr.Zero, IntPtr.Zero)) return false;
        return true;
    }

    private static bool PumpChildUntil(Func<bool> ready)
    {
        var deadline = Stopwatch.StartNew();
        while (!ready())
        {
            if (deadline.ElapsedMilliseconds >= 10000) return false;
            HiddenGameParent.DispatchPendingMessages();
            Thread.Sleep(10);
        }
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rectangle { internal int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        internal uint Style;
        internal IntPtr WindowProcedure;
        internal int ClassExtra, WindowExtra;
        internal IntPtr Instance, Icon, Cursor, Background;
        internal string? MenuName, Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupReadback
    {
        internal int Size;
        internal IntPtr Reserved, Desktop, Title;
        internal uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        internal ushort ShowWindow, ReservedBytes;
        internal IntPtr ReservedPointer, StandardInput, StandardOutput, StandardError;
    }
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern void GetStartupInfoW(out StartupReadback startup);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? module);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr devMode, uint flags, uint access, IntPtr attributes);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformationW(IntPtr handle, int index, StringBuilder value, uint bytes, out uint needed);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassW(ref WindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CreateWindowExW(uint extended, string className, string title, uint style, int x, int y,
        int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetClientRect(IntPtr window, out Rectangle rect);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetWindowRect(IntPtr window, out Rectangle rect);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetWindow(IntPtr window, uint relation);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PostThreadMessageW(uint thread, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool ShowWindow(IntPtr window, int state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
    private delegate IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr DefWindowProcW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);
}
