using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Mod.Native
{
    // The game can release its own window. The Launcher still owns the parent.
    internal sealed class EmbeddedGameWindow
    {
        internal const string UnityClass = "UnityWndClass";
        private const int WindowStyle = -16, ExtendedWindowStyle = -20;
        private const long NoActivate = 0x08000000;
        private const uint ChildStyle = 0x40000000, PopupStyle = 0x80000000;
        private const uint NoSize = 0x0001, NoMove = 0x0002, FrameChanged = 0x0020, Show = 0x0040, Hide = 0x0080;
        private const uint KeepActivationAndOrder = 0x0004 | 0x0010 | 0x0200;
        private readonly IntPtr parent, child;
        private readonly uint process, thread;
        private readonly uint originalPopupStyle;
        internal bool HandoffAttempted { get; private set; }
        internal bool OnWindowThread => GetCurrentProcessId() == process && GetCurrentThreadId() == thread;

        private EmbeddedGameWindow(IntPtr parent, IntPtr child, uint process, uint thread, uint originalPopupStyle)
        {
            this.parent = parent; this.child = child; this.process = process; this.thread = thread;
            this.originalPopupStyle = originalPopupStyle;
        }

        internal static IntPtr ReadParentArgument(string[] args)
        {
            IntPtr parent = IntPtr.Zero;
            for (int index = 1; index < args.Length; index++)
            {
                string argument = args[index];
                const string prefix = GameLaunchReceipt.WindowContainerArgumentPrefix;
                if (!argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (parent != IntPtr.Zero || !argument.StartsWith(prefix, StringComparison.Ordinal)) return IntPtr.Zero;
                string value = argument.Substring(prefix.Length);
                if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long handle) ||
                    handle == 0 || handle.ToString(CultureInfo.InvariantCulture) != value) return IntPtr.Zero;
                parent = new IntPtr(handle);
            }
            return parent;
        }

        internal static EmbeddedGameWindow? Find(IntPtr parent, uint process)
        {
            if (parent == IntPtr.Zero || process == 0 || !IsWindow(parent) || IsWindowVisible(parent)) return null;
            long role = GetPropW(parent, GameLaunchReceipt.EmbeddedWindowRoleProperty).ToInt64();
            if (role != GameLaunchReceipt.OverlappedWindowRole && role != GameLaunchReceipt.PopupWindowRole) return null;
            uint originalPopupStyle = role == GameLaunchReceipt.PopupWindowRole ? PopupStyle : 0;
            var className = new StringBuilder(64);
            EmbeddedGameWindow? match = null;
            int visited = 0;
            bool complete = true;
            EnumChildWindows(parent, (child, _) =>
            {
                if (++visited > 64) { complete = false; return false; }
                uint thread = GetWindowThreadProcessId(child, out uint owner);
                if (thread == 0 || owner != process || GetAncestor(child, 1) != parent) return true;
                className.Clear();
                if (GetClassNameW(child, className, className.Capacity) == 0) { complete = false; return false; }
                if (className.ToString() != UnityClass) return true;
                if (match != null) { complete = false; return false; }
                match = new EmbeddedGameWindow(parent, child, process, thread, originalPopupStyle);
                return true;
            }, IntPtr.Zero);
            return complete && match?.IsStillHidden() == true ? match : null;
        }

        internal static bool StartupWindowWasVisible(IntPtr parent) =>
            parent != IntPtr.Zero && GetPropW(parent, GameLaunchReceipt.VisibleStartupWindowProperty) == new IntPtr(1);

        internal bool IsStillHidden() =>
            MatchesWindow() &&
            GetAncestor(child, 1) == parent && IsWindow(parent) && !IsWindowVisible(parent);

        internal bool IsDetached() => MatchesWindow() && GetParent(child) == IntPtr.Zero;

        internal bool? ReadHidden()
        {
            if (!MatchesWindow()) return null;
            if (IsWindowVisible(child)) return false;
            bool? exposed = ReadVisibleTopLevelWindow(process);
            if (exposed == true) return false;
            return exposed == false && IsStillHidden() ? true : (bool?)null;
        }

        // Called only for a requested observation. The native parent check
        // remains the cheap frame-by-frame ownership check.
        internal static bool? ReadVisibleTopLevelWindow(uint process)
        {
            if (process == 0) return null;
            int visited = 0;
            bool exposed = false;
            bool complete = EnumWindows((window, _) =>
            {
                if (++visited > 1024) return false;
                if (GetWindowThreadProcessId(window, out uint owner) == 0 || owner != process || !IsWindowVisible(window))
                    return true;
                exposed = true;
                return false;
            }, IntPtr.Zero);
            if (exposed) return true;
            return complete ? false : (bool?)null;
        }

        internal bool TryHandoff()
        {
            if (HandoffAttempted || !OnWindowThread || !IsStillHidden()) return false;

            if ((ReadStyle() & (ChildStyle | PopupStyle)) != ChildStyle || !GetWindowRect(child, out var bounds))
                return false;

            // Clear the child's own visibility before it stops inheriting the hidden parent.
            HandoffAttempted = true;
            if (!SetWindowPos(child, IntPtr.Zero, 0, 0, 0, 0, KeepActivationAndOrder | NoSize | NoMove | Hide) ||
                !IsStillHidden() || SetParent(child, IntPtr.Zero) != parent ||
                !MatchesWindow() || GetAncestor(child, 1) != GetDesktopWindow())
                return false;

            // SetParent leaves these style bits alone. Preserve the game's current frame and other styles.
            uint style = ReadStyle();
            if ((style & (ChildStyle | PopupStyle)) != ChildStyle) return false;
            uint restoredStyle = (style & ~ChildStyle) | originalPopupStyle;
            SetWindowLongPtrW(child, WindowStyle, new IntPtr(unchecked((int)restoredStyle)));
            if (ReadStyle() != restoredStyle) return false;

            // The silent startup option adds WS_EX_NOACTIVATE. Return click activation to the player.
            long activationStyle = GetWindowLongPtrW(child, ExtendedWindowStyle).ToInt64();
            if ((activationStyle & NoActivate) != 0)
            {
                var restoredActivation = new IntPtr(activationStyle & ~NoActivate);
                SetWindowLongPtrW(child, ExtendedWindowStyle, restoredActivation);
                if (GetWindowLongPtrW(child, ExtendedWindowStyle) != restoredActivation) return false;
            }

            return SetWindowPos(child, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top,
                    KeepActivationAndOrder | FrameChanged | Show) &&
                IsDetached() && IsWindowVisible(child) &&
                (ReadStyle() & (ChildStyle | PopupStyle)) == originalPopupStyle;
        }

        private uint ReadStyle() => unchecked((uint)GetWindowLongPtrW(child, WindowStyle).ToInt64());

        private bool MatchesWindow() => GetWindowThreadProcessId(child, out uint owner) == thread && owner == process;

        [StructLayout(LayoutKind.Sequential)]
        private struct Rectangle { internal int Left, Top, Right, Bottom; }

        private delegate bool EnumWindow(IntPtr window, IntPtr parameter);
        [DllImport("kernel32.dll", ExactSpelling = true)] private static extern uint GetCurrentProcessId();
        [DllImport("kernel32.dll", ExactSpelling = true)] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", ExactSpelling = true)] private static extern bool EnumWindows(EnumWindow callback, IntPtr parameter);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern bool EnumChildWindows(IntPtr parent, EnumWindow callback, IntPtr parameter);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetParent(IntPtr window);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll", ExactSpelling = true)] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetWindowRect(IntPtr window, out Rectangle bounds);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr SetParent(IntPtr window, IntPtr parent);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr GetPropW(IntPtr window, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetClassNameW(IntPtr window, StringBuilder className, int capacity);
    }
}
