using System;
using System.Globalization;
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

    private const int MaximumOperationRevision = 26;
    private const int LastHistoryReadVersion = MaximumOperationRevision + 2;
    private const string OperationHistoryPrefix = "--read-operation-history-v";

    internal static int VersionForArgument(string argument)
    {
        switch (argument)
        {
            case "--read-history": return 1;
            case "--read-history-v2": return 2;
            case "--read-history-v3": return 3;
            case "--read-operation-history": return 4;
        }

        if (!argument.StartsWith(OperationHistoryPrefix, StringComparison.Ordinal)) return 0;
        var suffix = argument.AsSpan(OperationHistoryPrefix.Length);
        if (suffix.Length is < 1 or > 2 || suffix[0] == '0' ||
            !int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ||
            revision is < 3 or > MaximumOperationRevision) return 0;
        return revision + 2;
    }

    internal static async Task<int> RunAsync(int version)
    {
        int maximumResponseBytes = version switch
        {
            1 or >= 4 and <= LastHistoryReadVersion => NativeHistoryLimits.Version1MaximumResponseBytes,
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
                        case 28:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV26(writer,
                                await HistoryReader.CaptureOperationV26Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 27:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV25(writer,
                                await HistoryReader.CaptureOperationV25Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 26:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV24(writer,
                                await HistoryReader.CaptureOperationV24Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 25:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV23(writer,
                                await HistoryReader.CaptureOperationV23Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 24:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV22(writer,
                                await HistoryReader.CaptureOperationV22Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 23:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV21(writer,
                                await HistoryReader.CaptureOperationV21Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 22:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV20(writer,
                                await HistoryReader.CaptureOperationV20Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 21:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV19(writer,
                                await HistoryReader.CaptureOperationV19Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 20:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV18(writer,
                                await HistoryReader.CaptureOperationV18Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 19:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV17(writer,
                                await HistoryReader.CaptureOperationV17Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 18:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV16(writer,
                                await HistoryReader.CaptureOperationV16Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 17:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV15(writer,
                                await HistoryReader.CaptureOperationV15Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 16:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV14(writer,
                                await HistoryReader.CaptureOperationV14Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 15:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV13(writer,
                                await HistoryReader.CaptureOperationV13Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 14:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV12(writer,
                                await HistoryReader.CaptureOperationV12Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 13:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV11(writer,
                                await HistoryReader.CaptureOperationV11Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 12:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV10(writer,
                                await HistoryReader.CaptureOperationV10Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 11:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV9(writer,
                                await HistoryReader.CaptureOperationV9Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 10:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV8(writer,
                                await HistoryReader.CaptureOperationV8Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 9:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV7(writer,
                                await HistoryReader.CaptureOperationV7Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 8:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV6(writer,
                                await HistoryReader.CaptureOperationV6Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 7:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV5(writer,
                                await HistoryReader.CaptureOperationV5Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 6:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV4(writer,
                                await HistoryReader.CaptureOperationV4Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 5:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV3(writer,
                                await HistoryReader.CaptureOperationV3Async(requestV3!, deadline.Token).ConfigureAwait(false));
                            break;
                        case 4:
                            DeploymentContract.WriteNativeOperationHistoryCaptureV2(writer,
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
