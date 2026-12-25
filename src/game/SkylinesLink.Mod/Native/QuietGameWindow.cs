using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Mod.Native
{
    internal sealed class QuietGameWindow
    {
        internal const string UnityClass = "UnityWndClass";
        private const int ExtendedStyle = -20, RootAncestor = 2, CloakAttribute = 13, CloakedAttribute = 14;
        private const uint AppCloak = 1, ShowWindow = 0x0040, HideWindow = 0x0080;
        private const long NoActivate = 0x08000000, ToolWindow = 0x80, AppWindow = 0x40000;
        private const long ShellStyles = ToolWindow | AppWindow;
        private const uint KeepPlacement = 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0200;
        private readonly IntPtr window;
        private readonly uint process, thread;
        private readonly long originalShellStyle;
        internal bool HandoffAttempted { get; private set; }
        internal bool OnWindowThread => GetCurrentProcessId() == process && GetCurrentThreadId() == thread;

        private QuietGameWindow(IntPtr window, uint process, uint thread, long originalShellStyle)
        {
            this.window = window; this.process = process; this.thread = thread; this.originalShellStyle = originalShellStyle;
        }

        internal static IntPtr ReadStartupArgument(string[] args)
        {
            IntPtr startup = IntPtr.Zero;
            for (int index = 1; index < args.Length; index++)
            {
                string argument = args[index];
                const string prefix = GameLaunchReceipt.WindowContainerArgumentPrefix;
                if (!argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (startup != IntPtr.Zero || !argument.StartsWith(prefix, StringComparison.Ordinal)) return IntPtr.Zero;
                string value = argument.Substring(prefix.Length);
                if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long handle) ||
                    handle == 0 || handle.ToString(CultureInfo.InvariantCulture) != value) return IntPtr.Zero;
                startup = new IntPtr(handle);
            }
            return startup;
        }

        internal static QuietGameWindow? TryHold(IntPtr startup, uint process, out string? rejection)
        {
            var outcome = ReadStartupOutcome(startup);
            rejection = outcome == GameLaunchAttachment.Unconfirmed ? "StartupWindowUnavailable" : outcome.ToString();
            // A visible auxiliary window stays on the launch record. Only the
            // offered, still hidden main window may enter the cloaked render loop.
            if (startup == IntPtr.Zero || !IsWindow(startup) || IsWindowVisible(startup) ||
                outcome is not (GameLaunchAttachment.Unconfirmed or GameLaunchAttachment.VisibleStartupWindow) ||
                process == 0 || process != GetCurrentProcessId()) return null;

            rejection = "CandidateUnavailable";
            var candidate = GetPropW(startup, GameLaunchReceipt.CloakedGameWindowProperty);
            if (candidate == IntPtr.Zero) return null;
            uint thread = GetWindowThreadProcessId(candidate, out uint owner);
            if (owner != process) return null;
            rejection = "CandidateThreadMismatch";
            if (thread != GetCurrentThreadId()) return null;

            var name = new StringBuilder(64);
            long style = GetWindowLongPtrW(candidate, ExtendedStyle).ToInt64();
            rejection = GetAncestor(candidate, RootAncestor) != candidate || IsWindowVisible(candidate) ||
                GetClassNameW(candidate, name, name.Capacity) == 0 || name.ToString() != UnityClass ? "CandidateStateChanged" :
                !TryReadCloak(candidate, out uint original) || original != 0 ? "CandidateCloakUnavailable" :
                (style & NoActivate) == 0 ? "CandidateActivationAllowed" : null;
            if (rejection != null)
            {
                MarkRejected(candidate);
                return null;
            }

            var held = new QuietGameWindow(candidate, process, thread, style & ShellStyles);
            rejection = "CloakWriteRejected";
            if (WriteCloak(candidate, true))
            {
                rejection = "StateChangedDuringCloak";
                if (held.MatchesWindow() && !IsWindowVisible(candidate))
                {
                    long expected = (style & ~ShellStyles) | ToolWindow;
                    rejection = held.ShowCloaked(expected);
                    if (rejection == null) return held;
                    held.RestoreHiddenStartup(expected, style);
                }
            }
            if (held.MatchesWindow())
                MarkRejected(candidate);
            return null;
        }

        private string? ShowCloaked(long expectedStyle)
        {
            if (!WriteStyle(window, expectedStyle) || !IsStillHidden() || IsWindowVisible(window))
                return "ShellStyleWriteRejected";
            if (!SetPropW(window, GameLaunchReceipt.CloakShowsFromTickProperty, new IntPtr((long)GetTickCount() + 1)))
                return "ShowMarkerWriteRejected";
            return ChangeVisibility(window, ShowWindow) && IsStillHidden() && IsWindowVisible(window) &&
                GetForegroundWindow() != window ? null : "CloakedShowUnconfirmed";
        }

        internal static GameLaunchAttachment ReadStartupOutcome(IntPtr startup) =>
            (GameLaunchAttachment)GetPropW(startup, GameLaunchReceipt.WindowStartupOutcomeProperty).ToInt64();

        internal static bool StartupObservationPending(IntPtr startup) =>
            IsWindow(startup) && ReadStartupOutcome(startup) == GameLaunchAttachment.Unconfirmed;

        private static void MarkRejected(IntPtr candidate) =>
            SetPropW(candidate, GameLaunchReceipt.CloakShowsFromTickProperty, new IntPtr(GameLaunchReceipt.CloakStartupRejected));

        private void RestoreHiddenStartup(long expected, long original)
        {
            if (!MatchesWindow() || !TryReadCloak(window, out uint flags) || flags != AppCloak) return;
            if (IsWindowVisible(window) && (!ChangeVisibility(window, HideWindow) || IsWindowVisible(window))) return;
            if (!MatchesWindow()) return;
            long current = GetWindowLongPtrW(window, ExtendedStyle).ToInt64();
            if ((current & ShellStyles) == (expected & ShellStyles))
                WriteStyle(window, (current & ~ShellStyles) | (original & ShellStyles));
            if (MatchesWindow() && !IsWindowVisible(window)) WriteCloak(window, false);
        }

        internal bool IsStillHidden() => MatchesWindow() && TryReadCloak(window, out uint flags) && flags == AppCloak &&
            (GetWindowLongPtrW(window, ExtendedStyle).ToInt64() & ShellStyles) == ToolWindow;

        internal bool IsReleased() => MatchesWindow() && TryReadCloak(window, out uint flags) && flags == 0 &&
            IsWindowVisible(window) && (GetWindowLongPtrW(window, ExtendedStyle).ToInt64() & NoActivate) == 0;

        internal bool? ReadHidden()
        {
            if (!MatchesWindow()) return null;
            bool held = IsStillHidden();
            bool? exposed = ReadVisibleTopLevelWindow(process, held ? window : IntPtr.Zero);
            return exposed == true ? false : held && exposed == false ? true : (bool?)null;
        }

        internal static bool? ReadVisibleTopLevelWindow(uint process, IntPtr held = default)
        {
            if (process == 0) return null;
            int visited = 0;
            bool exposed = false;
            bool complete = EnumWindows((window, _) =>
            {
                if (++visited > 1024) return false;
                if (window == held || GetWindowThreadProcessId(window, out uint owner) == 0 || owner != process ||
                    !IsWindowVisible(window)) return true;
                exposed = true;
                return false;
            }, IntPtr.Zero);
            return exposed ? true : complete ? false : (bool?)null;
        }

        internal bool TryHandoff()
        {
            if (HandoffAttempted || !OnWindowThread || !IsStillHidden()) return false;
            HandoffAttempted = true;
            long current = GetWindowLongPtrW(window, ExtendedStyle).ToInt64();
            long restored = (current & ~(ShellStyles | NoActivate)) | originalShellStyle;
            // Keep DWM cloaking active while Windows updates the taskbar role.
            if (!ChangeVisibility(window, HideWindow) || IsWindowVisible(window) || !IsStillHidden() ||
                !WriteStyle(window, restored) || !MatchesWindow() ||
                !ChangeVisibility(window, ShowWindow) || !IsWindowVisible(window) || !MatchesWindow() ||
                !TryReadCloak(window, out uint flags) || flags != AppCloak ||
                !WriteCloak(window, false) || !IsReleased()) return false;
            RemovePropW(window, GameLaunchReceipt.CloakShowsFromTickProperty);
            return true;
        }

        private bool MatchesWindow() => GetWindowThreadProcessId(window, out uint owner) == thread && owner == process &&
            GetAncestor(window, RootAncestor) == window;

        private static bool TryReadCloak(IntPtr window, out uint flags) =>
            DwmGetWindowAttribute(window, CloakedAttribute, out flags, sizeof(uint)) == 0;

        private static bool WriteCloak(IntPtr window, bool cloak)
        {
            int enabled = cloak ? 1 : 0;
            return DwmSetWindowAttribute(window, CloakAttribute, ref enabled, sizeof(int)) == 0;
        }

        private static bool WriteStyle(IntPtr window, long style)
        {
            SetWindowLongPtrW(window, ExtendedStyle, new IntPtr(style));
            return GetWindowLongPtrW(window, ExtendedStyle).ToInt64() == style;
        }

        private static bool ChangeVisibility(IntPtr window, uint visibility) =>
            SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, KeepPlacement | visibility);

        private delegate bool EnumWindow(IntPtr callbackWindow, IntPtr parameter);
        [DllImport("kernel32.dll", ExactSpelling = true)] private static extern uint GetCurrentProcessId();
        [DllImport("kernel32.dll", ExactSpelling = true)] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", ExactSpelling = true)] private static extern uint GetTickCount();
        [DllImport("user32.dll", ExactSpelling = true)] private static extern bool EnumWindows(EnumWindow callback, IntPtr parameter);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", ExactSpelling = true)] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr GetPropW(IntPtr window, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool SetPropW(IntPtr window, string name, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr RemovePropW(IntPtr window, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetClassNameW(IntPtr window, StringBuilder className, int capacity);
        [DllImport("dwmapi.dll", ExactSpelling = true)]
        private static extern int DwmSetWindowAttribute(IntPtr window, uint attribute, ref int value, int size);
        [DllImport("dwmapi.dll", ExactSpelling = true)]
        private static extern int DwmGetWindowAttribute(IntPtr window, uint attribute, out uint value, int size);
    }
}
