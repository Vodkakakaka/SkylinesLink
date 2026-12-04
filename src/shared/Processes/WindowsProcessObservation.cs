using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace SkylinesLink.Shared.Processes
{
    /// <summary>只读观察已核身份的进程。句柄保留期间，退出证据始终属于同一进程对象。</summary>
    internal sealed class WindowsProcessObservation : IDisposable
    {
        private const uint QueryAndSynchronize = 0x00101000;
        private const int ErrorInvalidParameter = 87;
        private readonly SafeWaitHandle handle;

        private WindowsProcessObservation(SafeWaitHandle handle, long creationTime)
        { this.handle = handle; CreationTime = creationTime; }

        internal long CreationTime { get; }

        internal string? ReadImagePath()
        {
            var path = new StringBuilder(4096);
            uint length = (uint)path.Capacity;
            return QueryFullProcessImageNameW(handle, 0, path, ref length) ? path.ToString() : null;
        }

        internal SafeAccessTokenHandle OpenUserToken()
        {
            const uint tokenQuery = 0x0008;
            if (!OpenProcessToken(handle, tokenQuery, out var token)) throw new System.ComponentModel.Win32Exception();
            return token;
        }

        internal static WindowsProcessObservation? Open(int processId, long creationTime, out bool originalGone)
        {
            originalGone = false;
            return creationTime > 0 ? OpenCore(processId, creationTime, out originalGone) : null;
        }

        // A candidate identity is usable as evidence only after it matches the committed operation.
        internal static WindowsProcessObservation? OpenCandidate(int processId) => OpenCore(processId, null, out _);

        // Retain the actual creation handle, including when its identity readback fails.
        internal static WindowsProcessObservation OwnCreated(SafeWaitHandle handle) =>
            new WindowsProcessObservation(handle, ReadCreationTime(handle));

        private static WindowsProcessObservation? OpenCore(int processId, long? creationTime, out bool originalGone)
        {
            originalGone = false;
            if (processId <= 0) return null;
            var handle = OpenProcess(QueryAndSynchronize, false, (uint)processId);
            bool retained = false;
            try
            {
                if (handle.IsInvalid)
                {
                    originalGone = Marshal.GetLastWin32Error() == ErrorInvalidParameter;
                    return null;
                }
                long ticks = ReadCreationTime(handle);
                if (ticks <= 0) return null;
                if (creationTime.HasValue && ticks != creationTime.Value) { originalGone = true; return null; }
                var observation = new WindowsProcessObservation(handle, ticks);
                retained = true;
                return observation;
            }
            finally { if (!retained) handle.Dispose(); }
        }

        private static long ReadCreationTime(SafeWaitHandle handle) =>
            GetProcessTimes(handle, out var created, out _, out _, out _)
                ? ((long)(uint)created.dwHighDateTime << 32) | (uint)created.dwLowDateTime : 0;

        // The process becomes signalled on termination, including an exit code of 259.
        internal bool? HasExited => WaitForSingleObject(handle, 0) switch
        {
            0 => true,
            258 => false,
            _ => null
        };

        internal (bool? Exited, uint? ExitCode) ReadExit()
        {
            bool? exited = HasExited;
            return (exited, exited == true && GetExitCodeProcess(handle, out uint code) ? code : (uint?)null);
        }

        // The process owner outlives this borrowed handle and its wait.
        internal WaitHandle BorrowExitSignal() => new ProcessExitSignal(handle.DangerousGetHandle());

        private sealed class ProcessExitSignal : WaitHandle
        {
            internal ProcessExitSignal(IntPtr value) => SafeWaitHandle = new SafeWaitHandle(value, ownsHandle: false);
        }

        public void Dispose() => handle.Dispose();

        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(SafeWaitHandle process, uint access, out SafeAccessTokenHandle token);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern SafeWaitHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageNameW(SafeWaitHandle process, uint flags, StringBuilder path, ref uint length);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(SafeWaitHandle process, out FileTime created,
            out FileTime exited, out FileTime kernel, out FileTime user);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(SafeWaitHandle process, out uint code);
    }
}
