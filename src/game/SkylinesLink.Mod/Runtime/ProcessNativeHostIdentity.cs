using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SkylinesLink.Application.Operations;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Mod.Runtime
{
    /// <summary>只观察进程生存身份，不启动、终止或控制其他进程。</summary>
    public sealed class ProcessNativeHostIdentity : INativeHostIdentitySource
    {
        public ProcessNativeHostIdentity()
        { using (var process = Process.GetCurrentProcess()) Current = new NativeHostIdentity(process.Id, process.StartTime.ToUniversalTime().ToFileTimeUtc()); }
        public NativeHostIdentity Current { get; }
        public NativeHostState Observe(NativeHostIdentity identity)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                using var observation = WindowsProcessObservation.Open(identity.ProcessId, identity.CreationTime, out bool originalGone);
                if (originalGone) return NativeHostState.Ended;
                return observation?.HasExited switch
                {
                    true => NativeHostState.Ended,
                    false => NativeHostState.Alive,
                    _ => NativeHostState.Unknown
                };
            }
            try
            {
                using (var process = Process.GetProcessById(identity.ProcessId))
                    return process.HasExited || process.StartTime.ToUniversalTime().ToFileTimeUtc() != identity.CreationTime ? NativeHostState.Ended : NativeHostState.Alive;
            }
            catch (ArgumentException) { return NativeHostState.Ended; }
            catch (InvalidOperationException) { return NativeHostState.Unknown; }
            catch (System.ComponentModel.Win32Exception) { return NativeHostState.Unknown; }
        }
    }
}
