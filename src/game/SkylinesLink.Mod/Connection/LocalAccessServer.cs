using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using SkylinesLink.Application.Operations;
using SkylinesLink.Shared.Installation;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Mod.Connection
{
    // This endpoint exists before the first profile. A normal Host connection is
    // never a configuration principal, even if it already has game control.
    internal sealed class LocalAccessServer
    {
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        internal Task Completion { get; }

        internal LocalAccessServer(string environment, string launcher, Func<CancellationToken, IDisposable> verify,
            Func<AccessAction, string, CancellationToken, Task<AccessResult>> apply, Action<string>? report)
        {
            Completion = Task.Run(async () =>
            {
                try
                {
                    using var process = Process.GetCurrentProcess();
                    string name = LocalAccessProtocol.PipeName(environment, process.Id);
                    var security = LogonPipeSecurity.Create();
                    while (!stop.IsCancellationRequested)
                    {
                        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous, 128, 128, security, HandleInheritability.None, (PipeAccessRights)0);
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        using var close = timeout.Token.Register(pipe.Dispose);
                        try
                        {
                            await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
                            timeout.CancelAfter(TimeSpan.FromSeconds(3));
                            var result = await ServeAsync(pipe, launcher, verify, apply, timeout).ConfigureAwait(false);
                            await pipe.WriteAsync(new[] { (byte)result }, 0, 1, timeout.Token).ConfigureAwait(false);
                        }
                        catch (Exception error) when (error is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException or System.ComponentModel.Win32Exception)
                        {
                            // The caller checks actual authorization if the reply was lost.
                        }
                    }
                }
                catch (Exception) { report?.Invoke("LOCAL_ACCESS_LISTENER_UNAVAILABLE"); }
            });
        }

        internal void RequestStop() => stop.Cancel();

        private static async Task<AccessResult> ServeAsync(NamedPipeServerStream pipe, string launcher,
            Func<CancellationToken, IDisposable> verify, Func<AccessAction, string, CancellationToken, Task<AccessResult>> apply,
            CancellationTokenSource timeout)
        {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint id) || id > int.MaxValue)
                return AccessResult.Denied;
            using var peer = WindowsProcessObservation.OpenCandidate((int)id);
            if (peer == null || !string.Equals(peer.ReadImagePath(), launcher, StringComparison.OrdinalIgnoreCase))
                return AccessResult.Denied;

            var bytes = new byte[LocalAccessProtocol.RequestSize];
            for (int offset = 0; offset < bytes.Length;)
            {
                int count = await pipe.ReadAsync(bytes, offset, bytes.Length - offset, timeout.Token).ConfigureAwait(false);
                if (count == 0) throw new EndOfStreamException();
                offset += count;
            }
            var (action, profile) = LocalAccessProtocol.Decode(bytes);
            try { AuthorizationState.ValidateIdentifier(profile); }
            catch (ArgumentException) { return AccessResult.Denied; }
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            IDisposable installation;
            try { installation = verify(timeout.Token); }
            catch (Exception) { return AccessResult.Denied; }
            using (installation)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (peer.HasExited != false) return AccessResult.Denied;
                return await apply(action, profile, timeout.Token).ConfigureAwait(false);
            }
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
    }
}
