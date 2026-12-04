using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SkylinesLink.Deployment;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Launcher;

internal static class GameLaunchWorkerCommand
{
    internal static async Task<GameLaunchReply> StartAsync(string environment, string profile, string coreSha256,
        ReadOnlyMemory<byte> request, CancellationToken cancellation)
    {
        bool forwarded = false;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("The Launcher path is unavailable.");
            using var parent = WindowsProcessObservation.OpenCandidate(Environment.ProcessId) ??
                throw new InvalidOperationException("The Launcher process could not be observed.");
            string nonce = Guid.NewGuid().ToString("N");
            using var pipe = GameLaunchWire.OpenServer(GameLaunchWire.WorkerPipeName(nonce));
            var command = new StringBuilder(WindowsOwnedChild.Quote(executable));
            string[] arguments = ["--run-game-worker", nonce, Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                parent.CreationTime.ToString(CultureInfo.InvariantCulture), environment, profile, coreSha256];
            foreach (string argument in arguments) command.Append(' ').Append(WindowsOwnedChild.Quote(argument));
            using var worker = IndependentProcess.Start(executable, Path.GetDirectoryName(executable)!, command, out uint workerPid);
            await pipe.WaitForConnectionAsync(cancellation);
            if (!GameLaunchWire.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint peer) ||
                peer != workerPid || worker.HasExited != false) return GameLaunchReply.WorkerUnavailable;
            cancellation.ThrowIfCancellationRequested();
            forwarded = true;
            await pipe.WriteAsync(request, cancellation);
            var reply = new byte[GameLaunchWire.ReplyBytes];
            await pipe.ReadExactlyAsync(reply, cancellation);
            return GameLaunchWire.ReadReply(reply);
        }
        catch (Exception)
        {
            return forwarded ? GameLaunchReply.Unknown : GameLaunchReply.WorkerUnavailable;
        }
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args.Length != 7 || !HistoryReader.IsLowerHex(args[1], 32) ||
                !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out int parentPid) || parentPid <= 0 ||
                !long.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out long parentTime) || parentTime <= 0 ||
                CorePackage.NormalizeEnvironment(args[4]) != args[4] || !HistoryReader.IsLowerHex(args[6])) return 2;
            CorePackage.ValidateIdentifier(args[5]);
            using var pipe = new NamedPipeClientStream(".", GameLaunchWire.WorkerPipeName(args[1]), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var request = new byte[GameLaunchWire.HostRequestBytes];
            try
            {
                using var parent = WindowsProcessObservation.Open(parentPid, parentTime, out _);
                if (parent?.HasExited != false || !string.Equals(parent.ReadImagePath(), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                    return 2;
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await pipe.ConnectAsync(deadline.Token);
                if (!GameLaunchWire.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint peer) ||
                    peer != (uint)parentPid || parent.HasExited != false) return 2;
                await pipe.ReadExactlyAsync(request, deadline.Token);
            }
            catch
            {
                CryptographicOperations.ZeroMemory(request);
                throw;
            }

            bool replied = false;
            void Reply(GameLaunchReply result)
            {
                if (replied) return;
                replied = true;
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { pipe.WriteAsync(GameLaunchWire.WriteReply(result), deadline.Token).AsTask().GetAwaiter().GetResult(); }
                catch (Exception) { }
                finally { pipe.Dispose(); }
            }

            try
            {
                (GameLaunchIdentity identity, string token) launch;
                GameLaunchMode mode;
                try
                {
                    if (!GameLaunchWire.TryReadStartMode(request[0], out mode)) throw new InvalidDataException("The launch mode is invalid.");
                    launch = GameLaunchWire.ReadRequest(request.AsSpan(1), args[4], args[5], args[6]);
                }
                finally { CryptographicOperations.ZeroMemory(request); }
                GameLaunchWorker.RunInstalled(launch.identity, launch.token, mode, Reply);
                return 0;
            }
            catch (Exception)
            {
                Reply(GameLaunchReply.NotStarted);
                return 1;
            }
        }
        catch (Exception) { return 2; }
    }
}
