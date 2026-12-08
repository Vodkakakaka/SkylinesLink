using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SkylinesLink.Deployment;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Launcher;

// A single idle pipe per outer Launcher. Neither the MCP transport nor the Host Job owns the worker.
internal sealed class GameLaunchBridge(string environment, string profile, CorePackage package) : IDisposable
{
    private readonly string name = GameLaunchWire.HostPipeName(Guid.NewGuid().ToString("N"));
    private readonly CancellationTokenSource stopping = new();
    private Task? listener;

    internal string BuildHostEnvironment()
    {
        var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
            variables[(string)variable.Key] = (string)variable.Value!;
        variables[GameLaunchWire.HostPipeVariable] = @"\\.\pipe\" + name;
        var block = new StringBuilder();
        foreach (var variable in variables)
            block.Append(variable.Key).Append('=').Append(variable.Value).Append('\0');
        return block.Append('\0').ToString();
    }

    internal void Start(uint hostPid)
    {
        var host = WindowsProcessObservation.OpenCandidate(checked((int)hostPid)) ??
            throw new InvalidOperationException("The owned Host process could not be observed.");
        try
        {
            var pipe = GameLaunchWire.OpenServer(name);
            listener = ListenAsync(pipe, host, hostPid);
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    private async Task ListenAsync(NamedPipeServerStream pipe, WindowsProcessObservation host, uint hostPid)
    {
        using (pipe)
        using (host)
        {
            var request = new byte[GameLaunchWire.HostRequestBytes];
            while (!stopping.IsCancellationRequested)
            {
                try { await pipe.WaitForConnectionAsync(stopping.Token); }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested) { return; }

                try
                {
                    if (host.HasExited != false) return;
                    if (!GameLaunchWire.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint peer) || peer != hostPid)
                        continue;

                    using var read = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                    read.CancelAfter(TimeSpan.FromSeconds(4));
                    await pipe.ReadExactlyAsync(request, read.Token);
                    if (host.HasExited != false) return;

                    GameLaunchReply result;
                    if (GameLaunchWire.TryReadStartMode(request[0], out _))
                        result = await StartGameAsync(request);
                    else if (request[0] == (byte)GameLaunchRequest.ReadReceipt)
                        result = ReadReceipt(request.AsSpan(1));
                    else continue;

                    using var delivery = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                    delivery.CancelAfter(TimeSpan.FromSeconds(2));
                    await pipe.WriteAsync(GameLaunchWire.WriteReply(result), delivery.Token);
                    // Disconnecting the server can discard unread data. Let the Host read the reply and close.
                    await pipe.ReadAtLeastAsync(request.AsMemory(0, 1), 1, false, delivery.Token);
                }
                catch (IOException) { }
                catch (OperationCanceledException) { }
                finally
                {
                    CryptographicOperations.ZeroMemory(request);
                    pipe.Disconnect();
                }
            }
        }
    }

    private async Task<GameLaunchReply> StartGameAsync(byte[] request)
    {
        var prior = ReadReceipt(request.AsSpan(1));
        if (prior.State != GameLaunchState.ReceiptMissing) return prior;

        using var dispatch = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        dispatch.CancelAfter(TimeSpan.FromSeconds(18));
        var result = await GameLaunchWorkerCommand.StartAsync(environment, profile, package.ManifestSha256, request, dispatch.Token);
        if (result.State is not (GameLaunchState.NotStarted or GameLaunchState.WorkerUnavailable or
            GameLaunchState.HiddenStartupUnavailable)) return result;

        // Another Launcher can consume the same ID after our first read. Never report its
        // result as a rejection just because this worker did not create the process.
        var latest = ReadReceipt(request.AsSpan(1));
        return latest.State switch
        {
            GameLaunchState.ReceiptMissing => result,
            GameLaunchState.ReceiptUnavailable => GameLaunchReply.Unknown,
            GameLaunchState.NotStarted when result.State == GameLaunchState.HiddenStartupUnavailable => result,
            _ => latest
        };
    }

    private GameLaunchReply ReadReceipt(ReadOnlySpan<byte> request)
    {
        try
        {
            var (caller, token) = GameLaunchWire.ReadRequest(request, environment, profile, package.ManifestSha256);
            var receipt = GameLaunchAuthority.ReadReceipt(package, caller, token);
            if (receipt == null) return new(GameLaunchState.ReceiptMissing);
            if (receipt.Execution == GameLaunchExecution.NotStarted) return GameLaunchReply.NotStarted;
            if (receipt.Execution != GameLaunchExecution.Released) return GameLaunchReply.Unknown;
            if (receipt.ProcessId is 0 or > int.MaxValue || receipt.CreationTime <= 0) return GameLaunchReply.Unknown;

            using var process = WindowsProcessObservation.Open((int)receipt.ProcessId, receipt.CreationTime, out bool originalGone);
            var state = process?.HasExited switch
            {
                false => GameLaunchProcessState.Running,
                true => GameLaunchProcessState.NotRunning,
                _ => originalGone ? GameLaunchProcessState.NotRunning : GameLaunchProcessState.Unconfirmed
            };
            return new(GameLaunchState.Created, receipt.ProcessId, receipt.CreationTime, state, receipt.WindowAttachment);
        }
        catch (HistoryReadException error) when (error.Code == HistoryReadCode.CorruptStore)
        { return GameLaunchReply.Unknown; }
        catch (Exception error) when (error is HistoryReadException or IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or System.Text.Json.JsonException)
        { return new(GameLaunchState.ReceiptUnavailable); }
    }

    public void Dispose()
    {
        stopping.Cancel();
        try { listener?.GetAwaiter().GetResult(); }
        finally { stopping.Dispose(); }
    }
}
