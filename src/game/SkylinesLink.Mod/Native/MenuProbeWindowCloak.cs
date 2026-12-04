#if SKYLINESLINK_INTEGRATION_PROBE
using System;
using System.Globalization;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json.Linq;

namespace SkylinesLink.Mod.Native
{
    // This trial branch changes only the owned Unity window's visibility policy.
    // The pinned HWND and cloak responsibility outlive discovery-array refreshes.
    internal sealed class MenuProbeWindowCloak
    {
        private const uint DwmwaCloak = 13, DwmwaCloaked = 14, DwmCloakedApp = 1;
        // Apply the hidden-stage extended style in the existing single Show;
        // FRAMECHANGED refreshes its cached frame without moving or resizing it.
        private const uint FrameWithoutActivation = 0x0010 | 0x0002 | 0x0001 | 0x0004 | 0x0020;
        private const uint ShowWithoutActivation = 0x0040 | FrameWithoutActivation;
        private const int GwlExtendedStyle = -20;
        private const uint ToolWindow = 0x00000080, AppWindow = 0x00040000, ShellStyleMask = ToolWindow | AppWindow;
        private readonly uint processId;
        private readonly Func<bool> writesAllowed;
        private readonly StringBuilder className = new StringBuilder(256);
        private readonly List<IntPtr> knownWindows = new List<IntPtr>(8);
        private readonly EnumWindowsCallback collectWindow;
        private int windowCallbacks;
        private string? discoveryFailure;
        private IntPtr target;
        private uint targetThread;
        private bool ownCloak, qualified, qualifiedOnce, retired, recoveryAttempted, recoveryFailed;
        private bool? targetPresent;
        private IdentityState targetIdentity = IdentityState.Unavailable;
        private bool otherWindowsHidden, foregroundNonOwned, showAttempted;
        private ForegroundKind foregroundKind = ForegroundKind.Unreadable;
        private bool? nativeVisible, foregroundUnchangedOnShow, showSucceeded;
        private uint? originalCloakFlags, cloakFlags;
        private int? setCloakHResult, getCloakHResult, clearCloakHResult, showError;
        private uint? originalShellStyle, expectedShellStyle, currentShellStyle;
        private bool shellStyleAttempted, shellStylePrepared;
        private bool? shellStyleReturned;
        private int? shellStyleError;
        private string? failureReason, observationIssue;

        internal MenuProbeWindowCloak(int processId, Func<bool> writesAllowed)
        {
            this.processId = checked((uint)processId);
            this.writesAllowed = writesAllowed;
            collectWindow = CollectWindow;
        }
        internal bool Qualified => qualified && !retired && failureReason == null && observationIssue == null;
        internal bool ForegroundHandoff { get; private set; }
        internal bool Unavailable => failureReason != null || observationIssue != null;
        internal bool CleanupOutstanding => !retired && (ownCloak || shellStyleAttempted);
        private bool HasAppCloak => cloakFlags.HasValue && (cloakFlags.Value & DwmCloakedApp) != 0;
        private bool ShellStyleVerified => shellStylePrepared && currentShellStyle.HasValue
            && (currentShellStyle.Value & ShellStyleMask) == ToolWindow;

        internal int WindowCount => knownWindows.Count;

        internal bool Discover(out string? issue)
        {
            knownWindows.Clear();
            windowCallbacks = 0;
            discoveryFailure = null;
            try
            {
                if (EnumWindows(collectWindow, IntPtr.Zero) && discoveryFailure == null)
                { issue = null; return true; }
                issue = discoveryFailure ?? "windowEnumerationUnavailable";
            }
            catch (Exception) { issue = "windowEnumerationUnavailable"; }
            knownWindows.Clear();
            return false;
        }

        private bool CollectWindow(IntPtr handle, IntPtr stateParameter)
        {
            // Stop on callback 1024 before querying this HWND.
            if (++windowCallbacks >= 1024) { discoveryFailure = "windowCallbackBudget"; return false; }
            IdentityState state = ReadIdentity(handle, out _);
            if (state == IdentityState.Unavailable) { discoveryFailure = "windowIdentityUnavailable"; return false; }
            if (state != IdentityState.OwnedUnity && state != IdentityState.OwnedOther) return true;
            if (knownWindows.Count == 8) { discoveryFailure = "ownedWindowBudget"; return false; }
            knownWindows.Add(handle);
            return true;
        }

        internal void Observe(bool complete, string? issue, bool maintenance, bool allowInitialShow)
        {
            if (ForegroundHandoff) return;
            qualified = false; otherWindowsHidden = false; observationIssue = null; currentShellStyle = null;
            try
            {
                bool pinned = target != IntPtr.Zero;
                if (pinned && !ObserveTarget(maintenance)) return;
                if (retired || failureReason != null) return;
                if (!complete) { Unknown(issue ?? "windowDiscoveryUnavailable"); return; }
                IntPtr unity = IntPtr.Zero; uint thread = 0; int count = 0;
                foreach (IntPtr handle in knownWindows)
                {
                    IdentityState state = ReadIdentity(handle, out uint foundThread);
                    if (state == IdentityState.Unavailable) { Unknown("windowIdentityUnavailable"); return; }
                    if (state != IdentityState.OwnedUnity && state != IdentityState.OwnedOther)
                    { Unknown("knownWindowSetChanged"); return; }
                    if (state == IdentityState.OwnedUnity) { unity = handle; thread = foundThread; count++; }
                }
                if (count > 1) { Fail("multipleUnityWindows"); return; }
                if (count == 0)
                {
                    if (target != IntPtr.Zero) Unknown("unityWindowNotInDiscovery");
                    else otherWindowsHidden = ObserveOtherOwned(maintenance);
                    return;
                }
                if (!pinned)
                {
                    target = unity; targetThread = thread;
                    if (!ObserveTarget(maintenance)) return;
                }
                else if (unity != target || thread != targetThread) { Fail("unityWindowChanged"); return; }
                if (failureReason != null || retired) return;
                otherWindowsHidden = ObserveOtherOwned(maintenance);
                if (!otherWindowsHidden) return;
                if (!showAttempted)
                {
                    if (maintenance && allowInitialShow) Acquire();
                    return;
                }
                // Handling an auxiliary window can change the target's visibility or foreground state.
                if (maintenance && knownWindows.Count > 1 && !ObserveTarget(maintenance)) return;
                Qualify();
            }
            catch (Exception) { InvalidateObservation(); Unknown("windowObservationUnavailable"); }
        }

        private bool ObserveTarget(bool maintenance)
        {
            bool read = ReadTarget();
            if (!AcceptPinnedIdentity()) return false;
            if (!read) { Unknown("targetReadUnavailable"); return false; }
            return ObserveSafety(maintenance);
        }

        private void Qualify()
        {
            if (failureReason != null) return;
            if (!HasAppCloak) { Fail("appCloakLost"); return; }
            if (nativeVisible != true) { Fail("nativeHiddenAfterShow"); return; }
            if (showSucceeded != true) { Fail("showCallFailed"); return; }
            if (!ReadShellStyle()) { Unknown("shellStyleReadUnavailable"); return; }
            if (!ShellStyleVerified) { Fail("shellStyleChanged"); return; }
            foregroundKind = ReadForeground(out _);
            foregroundNonOwned = foregroundKind == ForegroundKind.External;
            if (!CanShowWithoutActivation(foregroundKind)) { Unknown("foregroundUnavailableForShow"); return; }
            qualified = ownCloak && otherWindowsHidden;
            if (qualified) qualifiedOnce = true;
        }

        private bool ObserveSafety(bool maintenance)
        {
            // APP loss alone is insufficient: SHELL/INHERITED can still cloak it.
            if ((!ownCloak && !showAttempted) || nativeVisible != true || cloakFlags != 0 || getCloakHResult != 0)
                return true;
            if (!maintenance) { Unknown("visibilityChanged"); return false; }
            if (qualifiedOnce)
            {
                ForegroundKind foreground = ReadForeground(out IntPtr handle);
                if (foreground == ForegroundKind.Own && handle == target)
                {
                    ForegroundHandoff = true;
                    ownCloak = false;
                    return false;
                }
                if (foreground != ForegroundKind.External)
                { Unknown("foregroundUnavailableForRecovery"); return false; }
            }
            Fail("invisibilityLost");
            RecoverHidden();
            return false;
        }

        private void Acquire()
        {
            if (!ReadTarget() || !AcceptPinnedIdentity()) { Unknown("targetReadUnavailable"); return; }
            if (!ownCloak)
            {
                originalCloakFlags = cloakFlags;
                if (originalCloakFlags != 0) { Fail("originalWindowCloaked"); return; }
                if (!HideOwned(target) || !ReadTarget() || nativeVisible != false)
                { Unknown("initialHiddenUnavailable"); return; }
                if (!ReadTarget() || nativeVisible != false || cloakFlags != 0 || !CanWrite())
                { Unknown("preCloakUnavailable"); return; }
                ownCloak = true;
                try
                {
                    int enabled = 1;
                    setCloakHResult = DwmSetWindowAttribute(target, DwmwaCloak, ref enabled, sizeof(int));
                }
                catch (Exception) { Unknown("appCloakUnavailable"); return; }
                if (setCloakHResult != 0) { Unknown("appCloakUnavailable"); return; }
            }
            if (!ReadTarget()) { Unknown("preShowReadUnavailable"); return; }
            if (!ObserveSafety(true)) return;
            if (nativeVisible != false || !HasAppCloak) { Unknown("preShowStateUnavailable"); return; }
            ForegroundKind before = ReadForeground(out IntPtr foregroundBefore);
            foregroundNonOwned = before == ForegroundKind.External;
            if (!CanShowWithoutActivation(before)) { Unknown("foregroundUnavailableForShow"); return; }
            if (!ReadTarget() || nativeVisible != false || !HasAppCloak || !CanWrite())
            { Unknown("preShowReadUnavailable"); return; }
            // The old eligible style was hidden above. Change only these two
            // bits while still hidden, then use the same no-activation Show.
            if (!PrepareHiddenShellStyle()) return;
            if (!ReadTarget() || !AcceptPinnedIdentity() || nativeVisible != false || !HasAppCloak || !CanWrite())
            { Unknown("postStylePreShowUnavailable"); return; }
            // Only this local operation phase can recover after an unknown Show
            // visibility result. Historical showAttempted never selects recovery.
            showAttempted = true;
            try
            {
                bool shown = SetWindowPos(target, IntPtr.Zero, 0, 0, 0, 0, ShowWithoutActivation);
                showSucceeded = shown; showError = shown ? (int?)null : Marshal.GetLastWin32Error();
            }
            catch (Exception) { Fail("showResultUnavailable"); RecoverHidden(); return; }
            if (!ReadTarget()) { Fail("postShowNotVerified"); RecoverHidden(); return; }
            if (!ObserveSafety(true)) return;
            foregroundKind = ReadForeground(out IntPtr foregroundAfter);
            foregroundNonOwned = foregroundKind == ForegroundKind.External;
            foregroundUnchangedOnShow = before == ForegroundKind.External && foregroundNonOwned
                ? foregroundAfter == foregroundBefore : (bool?)null;
            if (ObserveTarget(maintenance: true)) Qualify();
        }

        private bool PrepareHiddenShellStyle()
        {
            if (shellStylePrepared)
            {
                if (!ReadShellStyle()) { Unknown("shellStyleReadUnavailable"); return false; }
                if (!ShellStyleVerified) { Fail("shellStyleChanged"); return false; }
                return true;
            }
            // Once a write was entered, an unknown result cannot become a new
            // original value on the next maintenance frame. Never replay it.
            if (shellStyleAttempted) { Fail("shellStyleWriteUnconfirmed"); return false; }
            if (!ReadShellStyle()) { Unknown("shellStyleReadUnavailable"); return false; }
            uint original = currentShellStyle!.Value;
            uint expected = (original | ToolWindow) & ~AppWindow;
            originalShellStyle = original; expectedShellStyle = expected;
            if (expected != original)
            {
                if (!ReadTarget() || !AcceptPinnedIdentity() || nativeVisible != false || !HasAppCloak || !CanWrite())
                { Unknown("preStyleWriteUnavailable"); return false; }
                shellStyleAttempted = true;
                try
                {
                    ClearLastError(0);
                    IntPtr previous = SetWindowLongPtrW(target, GwlExtendedStyle, new IntPtr((long)expected));
                    int error = Marshal.GetLastWin32Error();
                    // Zero is a valid previous style, including this fixture's
                    // normal original style. Only zero plus an error is failure.
                    shellStyleReturned = previous != IntPtr.Zero || error == 0;
                    shellStyleError = shellStyleReturned == true ? 0 : error;
                    if (shellStyleReturned != true) { Fail("shellStyleWriteFailed"); return false; }
                    if (unchecked((uint)previous.ToInt64()) != original)
                    { Fail("shellStyleConcurrentChange"); return false; }
                }
                catch (Exception)
                { shellStyleError = null; currentShellStyle = null; Fail("shellStyleWriteUnconfirmed"); return false; }
            }
            if (!ReadShellStyle()) { Fail("shellStyleReadbackUnavailable"); return false; }
            if (currentShellStyle != expected) { Fail("shellStyleReadbackChanged"); return false; }
            shellStylePrepared = true;
            return true;
        }

        private bool ReadShellStyle()
        {
            currentShellStyle = null; shellStyleError = null;
            try
            {
                ClearLastError(0);
                IntPtr value = GetWindowLongPtrW(target, GwlExtendedStyle);
                int error = Marshal.GetLastWin32Error();
                if (value == IntPtr.Zero && error != 0) { shellStyleError = error; return false; }
                currentShellStyle = unchecked((uint)value.ToInt64()); shellStyleError = 0;
                return true;
            }
            catch (Exception) { return false; }
        }

        internal void RestoreForegroundStyle()
        {
            if (!ForegroundHandoff || !shellStyleAttempted || !shellStylePrepared || retired) return;
            bool read = ReadTarget();
            if (!AcceptPinnedIdentity() || !read || !ReadShellStyle() || !CanWrite()) return;
            uint current = currentShellStyle!.Value;
            uint original = originalShellStyle!.Value & ShellStyleMask;
            if ((current & ShellStyleMask) == (expectedShellStyle!.Value & ShellStyleMask))
            {
                uint restored = (current & ~ShellStyleMask) | original;
                ClearLastError(0);
                IntPtr previous = SetWindowLongPtrW(target, GwlExtendedStyle, new IntPtr((long)restored));
                if (previous == IntPtr.Zero && Marshal.GetLastWin32Error() != 0) return;
                if (unchecked((uint)previous.ToInt64()) != current || !ReadTarget() || !AcceptPinnedIdentity() || !CanWrite()) return;
            }
            else if ((current & ShellStyleMask) != original)
            {
                // The player or game replaced our style bits.
                shellStyleAttempted = false;
                return;
            }
            if (!SetWindowPos(target, IntPtr.Zero, 0, 0, 0, 0, FrameWithoutActivation)) return;
            if (ReadTarget() && AcceptPinnedIdentity() && ReadShellStyle()
                && (currentShellStyle!.Value & ShellStyleMask) == original)
                shellStyleAttempted = false;
        }

        // There is deliberately no Session/connection Release. A healthy cloak
        // remains attached to this HWND until normal process/window destruction.
        private void TargetDestroyed()
        {
            retired = true; qualified = false; ownCloak = false;
            targetPresent = false; nativeVisible = null; cloakFlags = null; currentShellStyle = null;
        }

        private void Fail(string reason)
        {
            if (failureReason == null) failureReason = reason;
            qualified = false;
        }
        private void Unknown(string reason) { observationIssue = reason; qualified = false; otherWindowsHidden = false; }

        private void RecoverHidden()
        {
            if (recoveryAttempted) return;
            recoveryAttempted = true; qualified = false;
            if (!HideOwned(target)) { recoveryFailed = true; return; }
            if (!ownCloak) return;
            if (!ReadTarget() || nativeVisible != false || !CanWrite()) { recoveryFailed = true; return; }
            try
            {
                int disabled = 0;
                clearCloakHResult = DwmSetWindowAttribute(target, DwmwaCloak, ref disabled, sizeof(int));
                if (clearCloakHResult != 0 || !ReadTarget() || HasAppCloak) { recoveryFailed = true; return; }
                ownCloak = false;
            }
            catch (Exception) { recoveryFailed = true; InvalidateObservation(); Unknown("recoveryReadUnavailable"); }
        }

        private bool CanWrite()
        {
            try { if (writesAllowed()) return true; }
            catch (Exception) { }
            Unknown("gameStateUnavailableForWrite"); return false;
        }

        private void InvalidateObservation()
        {
            targetPresent = null; targetIdentity = IdentityState.Unavailable; nativeVisible = null; cloakFlags = null; getCloakHResult = null;
            otherWindowsHidden = false; foregroundNonOwned = false; currentShellStyle = null;
        }

        private bool ObserveOtherOwned(bool maintenance)
        {
            foreach (IntPtr handle in knownWindows)
            {
                if (handle == target) continue;
                if (maintenance) { if (!HideOwned(handle)) return false; }
                else
                {
                    IdentityState state = ReadIdentity(handle, out _);
                    if (state != IdentityState.OwnedOther)
                    { Unknown(state == IdentityState.Unavailable ? "windowIdentityUnavailable" : "knownWindowSetChanged"); return false; }
                    try { if (IsWindowVisible(handle)) { Unknown("otherWindowVisible"); return false; } }
                    catch (Exception) { Unknown("windowVisibilityUnavailable"); return false; }
                }
            }
            return true;
        }

        private bool HideOwned(IntPtr handle)
        {
            IdentityState expected = handle == target ? IdentityState.OwnedUnity : IdentityState.OwnedOther;
            IdentityState state = ReadIdentity(handle, out uint thread);
            if (state != expected || handle == target && thread != targetThread)
            { Unknown(state == IdentityState.Unavailable ? "windowIdentityUnavailable" : "windowIdentityChanged"); return false; }
            try
            {
                if (!IsWindowVisible(handle)) return true;
                state = ReadIdentity(handle, out uint freshThread);
                if (state != expected || freshThread != thread || !CanWrite())
                { Unknown("preHideUnavailable"); return false; }
                ShowWindow(handle, 0);
                state = ReadIdentity(handle, out uint afterThread);
                if (state != expected || afterThread != thread) { Unknown("postHideUnavailable"); return false; }
                if (IsWindowVisible(handle)) { Unknown("hiddenStateNotVerified"); return false; }
                return true;
            }
            catch (Exception) { Unknown("windowVisibilityUnavailable"); return false; }
        }

        internal bool ReadAllNativeHidden(bool complete)
        {
            if (!complete || knownWindows.Count == 0) return false;
            bool hidden = true;
            foreach (IntPtr handle in knownWindows)
            {
                IdentityState state = ReadIdentity(handle, out _);
                if (state != IdentityState.OwnedUnity && state != IdentityState.OwnedOther)
                { Unknown(state == IdentityState.Unavailable ? "windowIdentityUnavailable" : "knownWindowSetChanged"); return false; }
                try { if (IsWindowVisible(handle)) hidden = false; }
                catch (Exception) { Unknown("windowVisibilityUnavailable"); return false; }
            }
            return hidden;
        }

        private bool ReadTarget()
        {
            targetIdentity = ReadIdentity(target, out uint thread);
            if (targetIdentity == IdentityState.OwnedUnity && thread != targetThread) targetIdentity = IdentityState.OwnedOther;
            targetPresent = targetIdentity == IdentityState.Unavailable ? (bool?)null : targetIdentity == IdentityState.OwnedUnity;
            nativeVisible = null; cloakFlags = null; getCloakHResult = null;
            if (targetPresent != true) return false;
            try
            {
                nativeVisible = IsWindowVisible(target);
                getCloakHResult = DwmGetWindowAttribute(target, DwmwaCloaked, out uint flags, sizeof(uint));
                cloakFlags = getCloakHResult == 0 ? flags : (uint?)null;
                return getCloakHResult == 0;
            }
            catch (Exception) { nativeVisible = null; cloakFlags = null; return false; }
        }

        private bool AcceptPinnedIdentity()
        {
            if (targetIdentity == IdentityState.Unavailable) { Unknown("targetIdentityUnavailable"); return false; }
            if (targetIdentity == IdentityState.Missing) { TargetDestroyed(); return false; }
            if (targetIdentity != IdentityState.OwnedUnity) { Fail("targetIdentityChanged"); return false; }
            return true;
        }

        private IdentityState ReadIdentity(IntPtr handle, out uint thread)
        {
            thread = 0;
            try
            {
                if (handle == IntPtr.Zero) return IdentityState.Missing;
                thread = GetWindowThreadProcessId(handle, out uint owner);
                if (thread == 0 || owner == 0) return IsWindow(handle) ? IdentityState.Unavailable : IdentityState.Missing;
                if (owner != processId) return IdentityState.Foreign;
                className.Clear();
                if (GetClassName(handle, className, className.Capacity) == 0) return IdentityState.Unavailable;
                return className.ToString() == "UnityWndClass" ? IdentityState.OwnedUnity : IdentityState.OwnedOther;
            }
            catch (Exception) { return IdentityState.Unavailable; }
        }
        private enum IdentityState { Missing, Foreign, OwnedUnity, OwnedOther, Unavailable }

        private ForegroundKind ReadForeground(out IntPtr handle)
        {
            handle = IntPtr.Zero;
            try
            {
                handle = GetForegroundWindow();
                if (handle == IntPtr.Zero) return foregroundKind = ForegroundKind.None;
                uint thread = GetWindowThreadProcessId(handle, out uint owner);
                if (thread == 0 || owner == 0) return foregroundKind = ForegroundKind.Unreadable;
                return foregroundKind = owner == processId ? ForegroundKind.Own : ForegroundKind.External;
            }
            catch (Exception) { return foregroundKind = ForegroundKind.Unreadable; }
        }

        private static bool CanShowWithoutActivation(ForegroundKind value) =>
            value == ForegroundKind.None || value == ForegroundKind.External;
        private enum ForegroundKind { None, External, Own, Unreadable }

        internal JObject Read() => new JObject
        {
            ["kind"] = "ownedGamePresentationTrial", ["state"] = ForegroundHandoff ? "foregroundHandoff" : Unavailable ? "unavailable" : retired ? "targetDestroyed" : Qualified ? "qualified" : "pending",
            ["targetWindow"] = "0x" + target.ToInt64().ToString("x", CultureInfo.InvariantCulture),
            ["targetIdentity"] = targetIdentity.ToString().ToLowerInvariant(),
            ["targetPresent"] = targetPresent.HasValue ? new JValue(targetPresent.Value) : JValue.CreateNull(),
            ["nativeVisible"] = nativeVisible.HasValue ? new JValue(nativeVisible.Value) : JValue.CreateNull(),
            ["cloakedApp"] = cloakFlags.HasValue ? new JValue((cloakFlags.Value & DwmCloakedApp) != 0) : JValue.CreateNull(),
            ["userInvisibleVerified"] = targetPresent == true && otherWindowsHidden && (nativeVisible == false || nativeVisible == true && cloakFlags.HasValue && cloakFlags != 0),
            ["ownCloak"] = ownCloak, ["qualifiedOnce"] = qualifiedOnce, ["otherWindowsHidden"] = otherWindowsHidden,
            ["foregroundNonOwned"] = foregroundNonOwned,
            ["foregroundKind"] = foregroundKind.ToString().ToLowerInvariant(),
            ["foregroundUnchangedOnShow"] = foregroundUnchangedOnShow.HasValue ? new JValue(foregroundUnchangedOnShow.Value) : JValue.CreateNull(),
            ["originalCloakFlags"] = originalCloakFlags.HasValue ? new JValue(originalCloakFlags.Value) : JValue.CreateNull(),
            ["cloakFlags"] = cloakFlags.HasValue ? new JValue(cloakFlags.Value) : JValue.CreateNull(),
            ["setCloakHResult"] = setCloakHResult.HasValue ? new JValue(setCloakHResult.Value) : JValue.CreateNull(),
            ["getCloakHResult"] = getCloakHResult.HasValue ? new JValue(getCloakHResult.Value) : JValue.CreateNull(),
            ["clearCloakHResult"] = clearCloakHResult.HasValue ? new JValue(clearCloakHResult.Value) : JValue.CreateNull(),
            ["showAttempted"] = showAttempted,
            ["showSucceeded"] = showSucceeded.HasValue ? new JValue(showSucceeded.Value) : JValue.CreateNull(),
            ["showError"] = showError.HasValue ? new JValue(showError.Value) : JValue.CreateNull(),
            ["shellStyle"] = new JObject {
                ["original"] = originalShellStyle.HasValue ? new JValue(originalShellStyle.Value) : JValue.CreateNull(),
                ["expected"] = expectedShellStyle.HasValue ? new JValue(expectedShellStyle.Value) : JValue.CreateNull(),
                ["current"] = currentShellStyle.HasValue ? new JValue(currentShellStyle.Value) : JValue.CreateNull(),
                ["attempted"] = shellStyleAttempted, ["returned"] = shellStyleReturned.HasValue ? new JValue(shellStyleReturned.Value) : JValue.CreateNull(),
                ["error"] = shellStyleError.HasValue ? new JValue(shellStyleError.Value) : JValue.CreateNull(),
                ["verified"] = ShellStyleVerified, ["showFlags"] = ShowWithoutActivation
            },
            ["recoveryAttempted"] = recoveryAttempted, ["recoveryFailed"] = recoveryFailed,
            ["failureReason"] = failureReason != null ? new JValue(failureReason)
                : observationIssue != null ? new JValue(observationIssue) : JValue.CreateNull()
        };

        private delegate bool EnumWindowsCallback(IntPtr window, IntPtr state);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr state);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, uint attribute, ref int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, uint attribute, out uint value, int size);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint owner);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("kernel32.dll", EntryPoint = "SetLastError")] private static extern void ClearLastError(uint error);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] private static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);
        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    }
}
#endif
