using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using SkylinesLink.Deployment;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Launcher;

// The worker pins the game's first hidden top-level window. Only the game
// can change that window's DWM and shell state.
internal sealed class GameWindowStartup : IDisposable
{
    private const uint RootAncestor = 2, WindowShown = 0x8002, PopupStyle = 0x80000000, CloakedAttribute = 14;
    private const int ExtendedWindowStyle = -20, UnityUserData = -21;
    private const long NoActivate = 0x08000000, ToolWindow = 0x80, AppWindow = 0x40000;
    private readonly uint thread = GetCurrentThreadId();
    private IntPtr window, attachedWindow;
    private WindowsProcessObservation? child;
    private uint processId, attachedThread;
    private long offeredAt;
    private GameLaunchAttachment attachmentOutcome;
    private WinEventCallback? startupCallback;
    private IntPtr startupHook;
    private bool startupShown, startupShowUnresolved, cloakedShowObserved;

    internal GameWindowStartup()
    {
        window = CreateWindowExW((uint)(NoActivate | ToolWindow), "Static", "", PopupStyle, 0, 0, 1, 1,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (window == IntPtr.Zero) throw new Win32Exception();
    }

    internal uint ProcessId => processId;
    internal long CreationTime => child?.CreationTime ?? 0;
    internal IntPtr Handle => window;
    internal IntPtr AttachedWindow => attachedWindow;
    internal (bool? Exited, uint? ExitCode) ReadExit() => child?.ReadExit() ?? (null, null);

    internal void StartClaimed(GameLaunchAuthority authority, string executable, string directory, IReadOnlyList<string> arguments,
        string? environmentBlock = null)
    {
        Start(executable, directory, arguments, authority, environmentBlock);
        authority.RecordReleased();
    }

    internal void Start(string executable, string directory, IReadOnlyList<string> arguments) =>
        Start(executable, directory, arguments, null, null);

    private void Start(string executable, string directory, IReadOnlyList<string> arguments, GameLaunchAuthority? authority, string? environmentBlock)
    {
        RequireOwner();
        if (window == IntPtr.Zero || ProcessId != 0) throw new InvalidOperationException("This launch already has an outcome.");
        var command = IndependentProcess.GameCommand(executable, arguments, authority?.RequestId ?? Guid.Empty);
        // Unity uses its normal display configuration and hides its first main window.
        command.Append(" -hideWindow ").Append(GameLaunchReceipt.WindowContainerArgumentPrefix)
            .Append(window.ToInt64().ToString(CultureInfo.InvariantCulture));
        child = authority == null
            ? IndependentProcess.Start(executable, directory, command, out processId, environmentBlock: environmentBlock,
                beforeExecution: (pid, _) => ObserveStartupVisibility(pid))
            : IndependentProcess.StartClaimed(authority, executable, directory, command, out processId, environmentBlock: environmentBlock,
                observeStartup: ObserveStartupVisibility);
    }

    internal GameLaunchAttachment ObserveAttachment()
    {
        RequireOwner();
        if (window == IntPtr.Zero || IsWindowVisible(window)) return FinishAttachment(GameLaunchAttachment.WindowStateChanged);
        if (attachmentOutcome is not (GameLaunchAttachment.Unconfirmed or GameLaunchAttachment.Attached)) return attachmentOutcome;
        if (attachedWindow != IntPtr.Zero)
        {
            if (attachmentOutcome == GameLaunchAttachment.Unconfirmed) return ConfirmAttachment();
            return MatchesAttachedWindow(attachedWindow) && IsHeld(attachedWindow)
                ? GameLaunchAttachment.Attached : GameLaunchAttachment.WindowStateChanged;
        }
        if (!ReadStartupVisibility(out var startupFailure)) return GameLaunchAttachment.Unconfirmed;
        if (startupFailure == GameLaunchAttachment.VisibilityUnverified) return FinishAttachment(startupFailure.Value);
        // An auxiliary window can disqualify quiet startup before the Mod loads.
        // Still offer the verified hidden Unity window so its render loop can run.
        var outcome = OfferReadyWindow();
        if (startupShown) outcome = GameLaunchAttachment.VisibleStartupWindow;
        return outcome == GameLaunchAttachment.Unconfirmed ? outcome : FinishAttachment(outcome);
    }

    private GameLaunchAttachment OfferReadyWindow()
    {
        if (CreationTime <= 0 || child?.HasExited != false) return GameLaunchAttachment.Unconfirmed;

        InspectTopLevelWindows(findUnity: true, out var candidate, out bool visibleStartupWindow);
        startupShown |= visibleStartupWindow;
        if (candidate == IntPtr.Zero) return GameLaunchAttachment.Unconfirmed;
        uint candidateThread = GetWindowThreadProcessId(candidate, out uint owner);
        if (candidateThread == 0 || owner != ProcessId) return GameLaunchAttachment.Unconfirmed;
        if (IsWindowVisible(candidate)) return GameLaunchAttachment.VisibleStartupWindow;
        if ((GetWindowLongPtrW(candidate, UnityUserData).ToInt64() & 1) == 0) return GameLaunchAttachment.Unconfirmed;
        if ((GetWindowLongPtrW(candidate, ExtendedWindowStyle).ToInt64() & NoActivate) == 0 ||
            GetParent(candidate) != IntPtr.Zero || GetAncestor(candidate, RootAncestor) != candidate)
            return GameLaunchAttachment.WindowStateChanged;
        if (!ReadStartupVisibility(out var beforeHold)) return GameLaunchAttachment.Unconfirmed;
        if (beforeHold == GameLaunchAttachment.VisibilityUnverified) return beforeHold.Value;
        if (!SetPropW(window, GameLaunchReceipt.CloakedGameWindowProperty, candidate))
            return GameLaunchAttachment.WindowOfferFailed;
        attachedThread = candidateThread;
        attachedWindow = candidate;
        offeredAt = Stopwatch.GetTimestamp();
        return GameLaunchAttachment.Unconfirmed;
    }

    private GameLaunchAttachment ConfirmAttachment()
    {
        bool scanned = InspectTopLevelWindows(findUnity: false, out _, out bool exposed);
        bool observed = ReadStartupVisibility(out var failure);
        if (exposed) return FinishAttachment(GameLaunchAttachment.VisibleStartupWindow);
        if (failure.HasValue) return FinishAttachment(failure.Value);
        if (!MatchesAttachedWindow(attachedWindow) || GetParent(attachedWindow) != IntPtr.Zero)
            return FinishAttachment(GameLaunchAttachment.WindowStateChanged);
        if (GetPropW(attachedWindow, GameLaunchReceipt.CloakShowsFromTickProperty).ToInt64() == GameLaunchReceipt.CloakStartupRejected)
            return FinishAttachment(GameLaunchAttachment.Rejected);
        if (Stopwatch.GetElapsedTime(offeredAt) >= TimeSpan.FromMinutes(2))
            return FinishAttachment(GameLaunchAttachment.AttachmentTimedOut);
        return scanned && observed && cloakedShowObserved && IsWindowVisible(attachedWindow) && IsHeld(attachedWindow)
            ? FinishAttachment(GameLaunchAttachment.Attached) : GameLaunchAttachment.Unconfirmed;
    }

    private void ObserveStartupVisibility(uint exactProcess)
    {
        startupCallback = (_, _, target, objectId, childId, _, time) =>
        {
            // OBJID_WINDOW and CHILDID_SELF describe this HWND, not an accessible control.
            if (target == IntPtr.Zero || objectId != 0 || childId != 0) return;
            IntPtr root = GetAncestor(target, RootAncestor);
            if (GetWindowThreadProcessId(target, out uint owner) == 0 || owner != exactProcess || root == IntPtr.Zero)
                startupShowUnresolved = true;
            else if (root == target)
            {
                long marker = GetPropW(target, GameLaunchReceipt.CloakShowsFromTickProperty).ToInt64();
                if (cloakedShowObserved || target != attachedWindow || marker <= 0 ||
                    unchecked((int)(time - (uint)(marker - 1))) < 0 || !IsHeld(target))
                    startupShown = true;
                else cloakedShowObserved = true;
            }
            else if (target == attachedWindow)
                startupShowUnresolved = true;
        };
        const uint outOfContext = 0;
        startupHook = SetWinEventHook(WindowShown, WindowShown, IntPtr.Zero, startupCallback, exactProcess, 0, outOfContext);
        if (startupHook == IntPtr.Zero) throw new Win32Exception();
    }

    private bool ReadStartupVisibility(out GameLaunchAttachment? failure)
    {
        bool drained = DispatchPendingMessages();
        failure = startupShown ? GameLaunchAttachment.VisibleStartupWindow :
            startupShowUnresolved ? GameLaunchAttachment.VisibilityUnverified : null;
        return drained || failure.HasValue;
    }

    private GameLaunchAttachment FinishAttachment(GameLaunchAttachment outcome)
    {
        if (!SetPropW(window, GameLaunchReceipt.WindowStartupOutcomeProperty, new IntPtr((int)outcome)))
            throw new Win32Exception();
        StopStartupVisibilityObservation();
        return attachmentOutcome = outcome;
    }

    private void StopStartupVisibilityObservation()
    {
        if (startupHook != IntPtr.Zero && !UnhookWinEvent(startupHook)) throw new Win32Exception();
        startupHook = IntPtr.Zero;
        GC.KeepAlive(startupCallback);
        startupCallback = null;
    }

    private bool InspectTopLevelWindows(bool findUnity, out IntPtr unityWindow, out bool visibleStartupWindow)
    {
        var name = findUnity ? new StringBuilder(64) : null;
        IntPtr found = IntPtr.Zero;
        int visited = 0;
        bool exposed = false, ambiguous = false;
        bool complete = EnumWindows((candidate, _) =>
        {
            if (++visited > 1024) return false;
            if (GetWindowThreadProcessId(candidate, out uint owner) == 0 || owner != ProcessId)
                return true;
            // Any owned top-level window can expose this launch before Unity's
            // graphics-ready bit. A later hidden main window cannot erase it.
            if (IsWindowVisible(candidate) && (candidate != attachedWindow || !IsHeld(candidate)))
            {
                exposed = true;
                if (!findUnity) return false;
            }
            if (name == null) return true;
            name.Clear();
            if (GetClassNameW(candidate, name, name.Capacity) == 0) { ambiguous = true; return true; }
            if (!name.ToString().Equals("UnityWndClass", StringComparison.Ordinal)) return true;
            if (found != IntPtr.Zero) ambiguous = true;
            else found = candidate;
            return true;
        }, IntPtr.Zero);
        visibleStartupWindow = exposed;
        unityWindow = complete && !ambiguous ? found : IntPtr.Zero;
        return complete;
    }

    internal bool TryReleaseAfterHandoff(IntPtr candidate)
    {
        RequireOwner();
        if (window == IntPtr.Zero || !MatchesAttachedWindow(candidate) ||
            GetParent(candidate) != IntPtr.Zero || !IsWindowVisible(candidate) ||
            DwmGetWindowAttribute(candidate, CloakedAttribute, out uint flags, sizeof(uint)) != 0 || flags != 0 ||
            (GetWindowLongPtrW(candidate, ExtendedWindowStyle).ToInt64() & NoActivate) != 0) return false;
        ReleaseWindow();
        return true;
    }

    internal bool TryCloseStartupErrorDialog()
    {
        RequireOwner();
        if (attachmentOutcome != GameLaunchAttachment.VisibleStartupWindow ||
            attachedWindow != IntPtr.Zero || child?.HasExited != false) return false;

        try
        {
            using var process = Process.GetProcessById(checked((int)ProcessId));
            if (process.StartTime.ToFileTimeUtc() != CreationTime) return false;
            var candidate = process.MainWindowHandle;
            var className = new StringBuilder(16);
            if (candidate == IntPtr.Zero || GetAncestor(candidate, RootAncestor) != candidate ||
                !IsWindowVisible(candidate) || GetClassNameW(candidate, className, className.Capacity) == 0 ||
                className.ToString() != "#32770" || process.MainWindowTitle != "Fatal error" ||
                child.HasExited != false || GetWindowThreadProcessId(candidate, out uint owner) == 0 || owner != ProcessId)
                return false;
            return process.CloseMainWindow();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        { return false; }
    }

    private static bool IsHeld(IntPtr candidate)
    {
        return DwmGetWindowAttribute(candidate, CloakedAttribute, out uint flags, sizeof(uint)) == 0 && flags == 1 &&
            (GetWindowLongPtrW(candidate, ExtendedWindowStyle).ToInt64() & (AppWindow | ToolWindow)) == ToolWindow;
    }

    private bool MatchesAttachedWindow(IntPtr candidate) =>
        candidate != IntPtr.Zero && candidate == attachedWindow && child?.HasExited == false &&
        GetWindowThreadProcessId(candidate, out uint owner) == attachedThread && owner == ProcessId;

    internal bool WaitForExit(int milliseconds)
        => WaitForExit(milliseconds, null);

    internal bool WaitForHandoffOrExit(EventWaitHandle attachmentDecision, EventWaitHandle handoff)
    {
        RequireOwner();
        if (attachedWindow == IntPtr.Zero) throw new InvalidOperationException("No game window was attached.");
        attachmentDecision.Set();
        return TryReleaseAfterHandoff(attachedWindow) || !WaitForExit(Timeout.Infinite, handoff);
    }

    private bool WaitForExit(int milliseconds, EventWaitHandle? handoff)
    {
        RequireOwner();
        if (milliseconds < Timeout.Infinite) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        using var signal = (child ?? throw new InvalidOperationException("No process was created.")).BorrowExitSignal();
        Span<IntPtr> handles = stackalloc IntPtr[2];
        handles[0] = signal.SafeWaitHandle.DangerousGetHandle();
        if (handoff != null) handles[1] = handoff.SafeWaitHandle.DangerousGetHandle();
        uint count = handoff == null ? 1u : 2u;
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            uint remaining = milliseconds == Timeout.Infinite ? uint.MaxValue :
                (uint)Math.Max(0, milliseconds - Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (remaining == 0) return child.HasExited == true;
            const uint allInput = 0x04ff, inputAvailable = 4;
            uint result = MsgWaitForMultipleObjectsEx(count, ref MemoryMarshal.GetReference(handles), remaining, allInput, inputAvailable);
            if (result == 0) return true;
            if (result == 258) return false;
            if (result == 1 && handoff != null)
            {
                if (TryReleaseAfterHandoff(attachedWindow)) return false;
                continue;
            }
            if (result != count) throw new Win32Exception();
            DispatchPendingMessages();
        }
    }

    internal static bool DispatchPendingMessages()
    {
        for (int i = 0; i < 32; i++)
        {
            if (!PeekMessageW(out var message, IntPtr.Zero, 0, 0, 1)) return true;
            TranslateMessage(ref message);
            DispatchMessageW(ref message);
        }
        return !PeekMessageW(out _, IntPtr.Zero, 0, 0, 0);
    }

    public void Dispose()
    {
        RequireOwner();
        if (window != IntPtr.Zero)
        {
            if (ProcessId != 0 && child?.HasExited != true)
                throw new InvalidOperationException("The startup window still belongs to a running or unobserved process.");
            StopStartupVisibilityObservation();
            ReleaseWindow();
        }
        child?.Dispose();
        child = null;
    }

    private void ReleaseWindow()
    {
        RemovePropW(window, GameLaunchReceipt.CloakedGameWindowProperty);
        RemovePropW(window, GameLaunchReceipt.WindowStartupOutcomeProperty);
        if (!DestroyWindow(window)) throw new Win32Exception();
        window = IntPtr.Zero;
        attachedWindow = IntPtr.Zero;
    }

    private void RequireOwner()
    {
        if (thread != GetCurrentThreadId()) throw new InvalidOperationException("The startup window belongs to another thread.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        internal IntPtr Window;
        internal uint Code;
        internal UIntPtr WParam;
        internal IntPtr LParam;
        internal uint Time;
        internal int X, Y;
        internal uint Private;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint extended, string className, string title, uint style, int x, int y,
        int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] private static extern bool DestroyWindow(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetPropW(IntPtr handle, string name, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr RemovePropW(IntPtr handle, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetPropW(IntPtr handle, string name);
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(IntPtr handle, uint attribute, out uint value, int size);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetParent(IntPtr handle);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetAncestor(IntPtr handle, uint flags);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
    private delegate bool EnumWindow(IntPtr window, IntPtr parameter);
    private delegate void WinEventCallback(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventCallback callback,
        uint process, uint thread, uint flags);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool EnumWindows(EnumWindow callback, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint MsgWaitForMultipleObjectsEx(uint count, ref IntPtr handles, uint milliseconds, uint wakeMask, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PeekMessageW(out Message message, IntPtr window, uint min, uint max, uint remove);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr DispatchMessageW(ref Message message);
}
