using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Launcher;

internal static class ObserveGameExitCommand
{
    internal static async Task<int> RunAsync()
    {
        // Private inherited pipes: int32 PID in, int64 creation time out,
        // followed on exit by code-present byte and uint32 exit code.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            IntPtr rawInput = HistoryReadCommand.Pipe(-10), rawOutput = HistoryReadCommand.Pipe(-11);
            if (rawInput == rawOutput) return 1;
            using var inputHandle = new SafeFileHandle(rawInput, ownsHandle: true);
            using var outputHandle = new SafeFileHandle(rawOutput, ownsHandle: true);
            if (!inputHandle.IsAsync || !outputHandle.IsAsync) return 1;
            await using var input = new FileStream(inputHandle, FileAccess.Read, 1, isAsync: true);
            await using var output = new FileStream(outputHandle, FileAccess.Write, 1, isAsync: true);
            var buffer = new byte[8];
            await input.ReadExactlyAsync(buffer.AsMemory(0, 4), deadline.Token).ConfigureAwait(false);
            using var process = WindowsProcessObservation.OpenCandidate(BinaryPrimitives.ReadInt32LittleEndian(buffer));
            if (process is null) return 1;
            BinaryPrimitives.WriteInt64LittleEndian(buffer, process.CreationTime);
            await output.WriteAsync(buffer, deadline.Token).ConfigureAwait(false);

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            using var exited = process.BorrowExitSignal();
            var inputEnded = ReadStopAsync(input, stop);
            int result;
            try { result = WaitHandle.WaitAny(new[] { exited, stop.Token.WaitHandle }); }
            finally
            {
                stop.Cancel();
                await inputEnded.ConfigureAwait(false);
            }
            if (result != 0) return 0;
            var observation = process.ReadExit();
            if (observation.Exited != true) return 1;
            buffer[0] = observation.ExitCode.HasValue ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(1), observation.ExitCode.GetValueOrDefault());
            await output.WriteAsync(buffer.AsMemory(0, 5), deadline.Token).ConfigureAwait(false);
            return 0;
        }
        catch (Exception) { return 1; }
    }

    private static async Task ReadStopAsync(FileStream input, CancellationTokenSource stop)
    {
        try { await input.ReadAsync(new byte[1], stop.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or OperationCanceledException) { }
        finally { stop.Cancel(); }
    }
}
