using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using SkylinesLink.Deployment;
using SkylinesLink.Deployment.Generated;

namespace SkylinesLink.Launcher;

/// <summary>单次只读命令；不初始化 Console、不接同步标准句柄、不重新选 Core。</summary>
internal static class HistoryReadCommand
{
    private const int MaximumRequestBytes = NativeHistoryLimits.MaximumRequestBytes;
    private const int DeadlineMilliseconds = 5000;

    internal static async Task<int> RunAsync()
    {
        using var deadline = new CancellationTokenSource(DeadlineMilliseconds);
        byte[] inputBytes = new byte[MaximumRequestBytes + 1];
        byte[]? outputBytes = null;
        try
        {
            IntPtr rawInput = Pipe(-10), rawOutput = Pipe(-11);
            if (rawInput == rawOutput) return (int)HistoryReadCode.InvalidRequest;
            using var inputHandle = new SafeFileHandle(rawInput, ownsHandle: true);
            using var outputHandle = new SafeFileHandle(rawOutput, ownsHandle: true);
            if (!inputHandle.IsAsync || !outputHandle.IsAsync) return (int)HistoryReadCode.InvalidRequest;
            await using var input = new FileStream(inputHandle, FileAccess.Read, 1, isAsync: true);
            await using var output = new FileStream(outputHandle, FileAccess.Write, 1, isAsync: true);
            int count = 0;
            while (true)
            {
                int read = await input.ReadAsync(inputBytes.AsMemory(count), deadline.Token).ConfigureAwait(false);
                if (read == 0) break;
                count += read;
                if (count > MaximumRequestBytes) return (int)HistoryReadCode.InvalidRequest;
            }
            // No environment lease is acquired until complete bounded JSON and EOF have arrived.
            NativeHistoryRequestV3 request;
            try
            {
                string json = new UTF8Encoding(false, true).GetString(inputBytes, 0, count);
                request = HistoryReader.ParseRequest(json);
            }
            catch (Exception error) when (error is ArgumentException or FormatException or InvalidDataException or JsonException or HistoryReadException)
            { return (int)HistoryReadCode.InvalidRequest; }
            Array.Clear(inputBytes);
            bool operation = request.Query is NativeHistoryQueryV3Operation;
            outputBytes = new byte[operation ? NativeHistoryLimits.OperationMaximumResponseBytes : NativeHistoryLimits.TaskMaximumResponseBytes];
            int outputCount;
            using (var bounded = new MemoryStream(outputBytes, 0, outputBytes.Length, writable: true, publiclyVisible: false))
            {
                using (var writer = new Utf8JsonWriter(bounded))
                {
                    // Each reader releases its history lease before the result is encoded.
                    if (operation)
                        DeploymentContract.WriteNativeOperationCapture(writer,
                            await HistoryReader.CaptureOperationAsync(request, deadline.Token).ConfigureAwait(false));
                    else
                        DeploymentContract.WriteNativeTaskCapture(writer,
                            await HistoryReader.CaptureTaskAsync(request, deadline.Token).ConfigureAwait(false));
                    writer.Flush();
                }
                outputCount = checked((int)bounded.Position);
            }
            deadline.Token.ThrowIfCancellationRequested();
            await output.WriteAsync(outputBytes.AsMemory(0, outputCount), deadline.Token).ConfigureAwait(false);
            return 0;
        }
        catch (HistoryReadException error) { return (int)error.Code; }
        catch (Exception) { return (int)HistoryReadCode.IoFailed; }
        finally { Array.Clear(inputBytes); if (outputBytes is not null) Array.Clear(outputBytes); }
    }

    internal static IntPtr Pipe(int id)
    {
        IntPtr handle = GetStdHandle(id);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1) || GetFileType(handle) != 3)
            throw new HistoryReadException(HistoryReadCode.InvalidRequest);
        return handle;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetFileType(IntPtr handle);
}
