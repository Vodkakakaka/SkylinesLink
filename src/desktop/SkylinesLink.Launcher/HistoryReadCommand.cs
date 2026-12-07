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

    internal static int VersionForArgument(string argument) => argument switch
    {
        "--read-history" => 1,
        "--read-history-v2" => 2,
        "--read-history-v3" => 3,
        "--read-operation-history" => 4,
        _ => 0
    };

    internal static async Task<int> RunAsync(int version)
    {
        int maximumResponseBytes = version switch
        {
            1 or 4 => NativeHistoryLimits.Version1MaximumResponseBytes,
            2 => NativeHistoryLimits.Version2MaximumResponseBytes,
            3 => NativeHistoryLimits.Version3MaximumResponseBytes,
            _ => 0
        };
        if (maximumResponseBytes == 0) return (int)HistoryReadCode.InvalidRequest;
        using var deadline = new CancellationTokenSource(DeadlineMilliseconds);
        byte[] inputBytes = new byte[MaximumRequestBytes + 1];
        byte[] outputBytes = new byte[maximumResponseBytes];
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
            NativeHistoryRequest? request = null;
            NativeHistoryRequestV2? requestV2 = null;
            NativeHistoryRequestV3? requestV3 = null;
            try
            {
                string json = new UTF8Encoding(false, true).GetString(inputBytes, 0, count);
                if (version >= 3) requestV3 = HistoryReader.ParseRequestV3(json);
                else if (version == 2) requestV2 = HistoryReader.ParseRequestV2(json);
                else request = HistoryReader.ParseRequest(json);
            }
            catch (Exception error) when (error is ArgumentException or FormatException or InvalidDataException or JsonException or HistoryReadException)
            { return (int)HistoryReadCode.InvalidRequest; }
            Array.Clear(inputBytes);
            int outputCount;
            using (var bounded = new MemoryStream(outputBytes, 0, outputBytes.Length, writable: true, publiclyVisible: false))
            {
                using (var writer = new Utf8JsonWriter(bounded))
                {
                    // Each reader releases its history lease before the result is encoded.
                    switch (version)
                    {
                        case 4:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV26(writer,
                                await HistoryReader.CaptureOperationAsync(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 3:
                            DeploymentContract.WriteNativeHistoryCaptureV3(writer,
                                await HistoryReader.CaptureV3Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 2:
                            DeploymentContract.WriteNativeHistoryCaptureV2(writer,
                                await HistoryReader.CaptureV2Async(requestV2!, deadline.Token).ConfigureAwait(false));
                            break;
                        default:
                            DeploymentContract.WriteNativeHistoryCapture(writer,
                                await HistoryReader.CaptureAsync(request!, deadline.Token).ConfigureAwait(false));
                            break;
                    }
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
        finally { Array.Clear(inputBytes); Array.Clear(outputBytes); }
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
