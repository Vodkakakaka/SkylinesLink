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

    internal static async Task<int> RunAsync(int version = 1)
    {
        int maximumResponseBytes = version switch
        {
            1 or >= 4 and <= 24 => NativeHistoryLimits.Version1MaximumResponseBytes,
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
            NativeHistoryCapture? capture = null;
            NativeHistoryCaptureV2? captureV2 = null;
            NativeHistoryCaptureV3? captureV3 = null;
            NativeOperationHistoryCaptureV2? operationCapture = null;
            NativeOperationHistoryCaptureV3? operationCaptureV3 = null;
            NativeOperationHistoryCaptureV4? operationCaptureV4 = null;
            NativeOperationHistoryCaptureV5? operationCaptureV5 = null;
            NativeOperationHistoryCaptureV6? operationCaptureV6 = null;
            NativeOperationHistoryCaptureV7? operationCaptureV7 = null;
            NativeOperationHistoryCaptureV8? operationCaptureV8 = null;
            NativeOperationHistoryCaptureV9? operationCaptureV9 = null;
            NativeOperationHistoryCaptureV10? operationCaptureV10 = null;
            NativeOperationHistoryCaptureV11? operationCaptureV11 = null;
            NativeOperationHistoryCaptureV12? operationCaptureV12 = null;
            NativeOperationHistoryCaptureV13? operationCaptureV13 = null;
            NativeOperationHistoryCaptureV14? operationCaptureV14 = null;
            NativeOperationHistoryCaptureV15? operationCaptureV15 = null;
            NativeOperationHistoryCaptureV16? operationCaptureV16 = null;
            NativeOperationHistoryCaptureV17? operationCaptureV17 = null;
            NativeOperationHistoryCaptureV18? operationCaptureV18 = null;
            NativeOperationHistoryCaptureV19? operationCaptureV19 = null;
            NativeOperationHistoryCaptureV20? operationCaptureV20 = null;
            NativeOperationHistoryCaptureV21? operationCaptureV21 = null;
            NativeOperationHistoryCaptureV22? operationCaptureV22 = null;
            if (version == 24) operationCaptureV22 = await HistoryReader.CaptureOperationV22Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 23) operationCaptureV21 = await HistoryReader.CaptureOperationV21Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 22) operationCaptureV20 = await HistoryReader.CaptureOperationV20Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 21) operationCaptureV19 = await HistoryReader.CaptureOperationV19Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 20) operationCaptureV18 = await HistoryReader.CaptureOperationV18Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 19) operationCaptureV17 = await HistoryReader.CaptureOperationV17Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 18) operationCaptureV16 = await HistoryReader.CaptureOperationV16Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 17) operationCaptureV15 = await HistoryReader.CaptureOperationV15Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 16) operationCaptureV14 = await HistoryReader.CaptureOperationV14Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 15) operationCaptureV13 = await HistoryReader.CaptureOperationV13Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 14) operationCaptureV12 = await HistoryReader.CaptureOperationV12Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 13) operationCaptureV11 = await HistoryReader.CaptureOperationV11Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 12) operationCaptureV10 = await HistoryReader.CaptureOperationV10Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 11) operationCaptureV9 = await HistoryReader.CaptureOperationV9Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 10) operationCaptureV8 = await HistoryReader.CaptureOperationV8Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 9) operationCaptureV7 = await HistoryReader.CaptureOperationV7Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 8) operationCaptureV6 = await HistoryReader.CaptureOperationV6Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 7) operationCaptureV5 = await HistoryReader.CaptureOperationV5Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 6) operationCaptureV4 = await HistoryReader.CaptureOperationV4Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 5) operationCaptureV3 = await HistoryReader.CaptureOperationV3Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 4) operationCapture = await HistoryReader.CaptureOperationAsync(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 3) captureV3 = await HistoryReader.CaptureV3Async(requestV3!, deadline.Token).ConfigureAwait(false);
            else if (version == 2) captureV2 = await HistoryReader.CaptureV2Async(requestV2!, deadline.Token).ConfigureAwait(false);
            else capture = await HistoryReader.CaptureAsync(request!, deadline.Token).ConfigureAwait(false);
            // Capture owns no complete file/DOM, and its authority lease is already released here.
            int outputCount;
            using (var bounded = new MemoryStream(outputBytes, 0, outputBytes.Length, writable: true, publiclyVisible: false))
            {
                using (var writer = new Utf8JsonWriter(bounded))
                {
                    if (version == 24) DeploymentContract.WriteNativeOperationHistoryCaptureV22(writer, operationCaptureV22!);
                    else if (version == 23) DeploymentContract.WriteNativeOperationHistoryCaptureV21(writer, operationCaptureV21!);
                    else if (version == 22) DeploymentContract.WriteNativeOperationHistoryCaptureV20(writer, operationCaptureV20!);
                    else if (version == 21) DeploymentContract.WriteNativeOperationHistoryCaptureV19(writer, operationCaptureV19!);
                    else if (version == 20) DeploymentContract.WriteNativeOperationHistoryCaptureV18(writer, operationCaptureV18!);
                    else if (version == 19) DeploymentContract.WriteNativeOperationHistoryCaptureV17(writer, operationCaptureV17!);
                    else if (version == 18) DeploymentContract.WriteNativeOperationHistoryCaptureV16(writer, operationCaptureV16!);
                    else if (version == 17) DeploymentContract.WriteNativeOperationHistoryCaptureV15(writer, operationCaptureV15!);
                    else if (version == 16) DeploymentContract.WriteNativeOperationHistoryCaptureV14(writer, operationCaptureV14!);
                    else if (version == 15) DeploymentContract.WriteNativeOperationHistoryCaptureV13(writer, operationCaptureV13!);
                    else if (version == 14) DeploymentContract.WriteNativeOperationHistoryCaptureV12(writer, operationCaptureV12!);
                    else if (version == 13) DeploymentContract.WriteNativeOperationHistoryCaptureV11(writer, operationCaptureV11!);
                    else if (version == 12) DeploymentContract.WriteNativeOperationHistoryCaptureV10(writer, operationCaptureV10!);
                    else if (version == 11) DeploymentContract.WriteNativeOperationHistoryCaptureV9(writer, operationCaptureV9!);
                    else if (version == 10) DeploymentContract.WriteNativeOperationHistoryCaptureV8(writer, operationCaptureV8!);
                    else if (version == 9) DeploymentContract.WriteNativeOperationHistoryCaptureV7(writer, operationCaptureV7!);
                    else if (version == 8) DeploymentContract.WriteNativeOperationHistoryCaptureV6(writer, operationCaptureV6!);
                    else if (version == 7) DeploymentContract.WriteNativeOperationHistoryCaptureV5(writer, operationCaptureV5!);
                    else if (version == 6) DeploymentContract.WriteNativeOperationHistoryCaptureV4(writer, operationCaptureV4!);
                    else if (version == 5) DeploymentContract.WriteNativeOperationHistoryCaptureV3(writer, operationCaptureV3!);
                    else if (version == 4) DeploymentContract.WriteNativeOperationHistoryCaptureV2(writer, operationCapture!);
                    else if (version == 3) DeploymentContract.WriteNativeHistoryCaptureV3(writer, captureV3!);
                    else if (version == 2) DeploymentContract.WriteNativeHistoryCaptureV2(writer, captureV2!);
                    else DeploymentContract.WriteNativeHistoryCapture(writer, capture!);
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
