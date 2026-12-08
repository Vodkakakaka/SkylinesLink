using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SkylinesLink.Deployment;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.Launcher;

internal enum GameLaunchRequest : byte { Start = 1, ReadReceipt = 2 }
internal enum GameLaunchState : byte
{
    NotStarted = 1, Created = 2, Unknown = 3, WorkerUnavailable = 4, ReceiptMissing = 5, ReceiptUnavailable = 6,
    HiddenStartupUnavailable = 7, GameAlreadyRunning = 8, GameTargetUnverified = 9, LocalModRemoved = 10
}
internal enum GameLaunchProcessState : byte { Unconfirmed = 0, Running = 1, NotRunning = 2 }

internal readonly record struct GameLaunchReply(GameLaunchState State, uint ProcessId = 0, long CreationTime = 0,
    GameLaunchProcessState ProcessState = GameLaunchProcessState.Unconfirmed,
    GameLaunchAttachment WindowAttachment = GameLaunchAttachment.Unconfirmed)
{
    internal static readonly GameLaunchReply NotStarted = new(GameLaunchState.NotStarted);
    internal static readonly GameLaunchReply Unknown = new(GameLaunchState.Unknown);
    internal static readonly GameLaunchReply WorkerUnavailable = new(GameLaunchState.WorkerUnavailable);
}

internal static class GameLaunchWire
{
    internal const int RequestBytes = 80, HostRequestBytes = 1 + RequestBytes, ReplyBytes = 14;
    internal const string HostPipeVariable = "SKYLINESLINK_LAUNCH_PIPE";
    internal static bool TryReadStartMode(byte header, out GameLaunchMode mode)
    {
        mode = (GameLaunchMode)(header >> 4);
        return (header & 0x0f) == (byte)GameLaunchRequest.Start && GameLaunchReceipt.IsSupportedMode(mode);
    }

    internal static string WorkerPipeName(string nonce) => "skylineslink-launch-worker-" + nonce;
    internal static string HostPipeName(string nonce) => "skylineslink-launch-host-" + nonce;
    internal static NamedPipeServerStream OpenServer(string name) => new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance, 512, 512);

    // GUID and profile identity are 16 bytes in hexadecimal text order,
    // followed by two little-endian epochs and the 32-byte internal token.
    internal static (GameLaunchIdentity Identity, string Token) ReadRequest(ReadOnlySpan<byte> frame, string environment,
        string profile, string coreSha256)
    {
        if (frame.Length != RequestBytes) throw new InvalidDataException("The launch request length is invalid.");
        var id = Guid.ParseExact(Convert.ToHexStringLower(frame[..16]), "N");
        long authority = BinaryPrimitives.ReadInt64LittleEndian(frame[32..40]);
        long grant = BinaryPrimitives.ReadInt64LittleEndian(frame[40..48]);
        if (id == Guid.Empty || authority is < 1 or > 9007199254740991 || grant is < 1 or > 9007199254740991)
            throw new InvalidDataException("The launch request identity is invalid.");
        return (new GameLaunchIdentity(environment, profile, Convert.ToHexStringLower(frame[16..32]), authority, grant, coreSha256, id),
            Convert.ToHexStringLower(frame[48..]));
    }

    internal static byte[] WriteReply(GameLaunchReply reply)
    {
        var frame = new byte[ReplyBytes];
        frame[0] = (byte)reply.State;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1, 4), reply.ProcessId);
        BinaryPrimitives.WriteInt64LittleEndian(frame.AsSpan(5, 8), reply.CreationTime);
        // Independent observations share the final byte. Worker acknowledgements leave both unset.
        frame[13] = (byte)(((byte)reply.WindowAttachment << 4) | (byte)reply.ProcessState);
        return frame;
    }

    internal static GameLaunchReply ReadReply(ReadOnlySpan<byte> frame)
    {
        if (frame.Length != ReplyBytes || frame[13] != (byte)GameLaunchProcessState.Unconfirmed) return GameLaunchReply.Unknown;
        var state = (GameLaunchState)frame[0];
        uint pid = BinaryPrimitives.ReadUInt32LittleEndian(frame[1..5]);
        long created = BinaryPrimitives.ReadInt64LittleEndian(frame[5..13]);
        if (state == GameLaunchState.Created && pid != 0 && created > 0) return new(state, pid, created);
        if (pid != 0 || created != 0) return GameLaunchReply.Unknown;
        return state is GameLaunchState.NotStarted or GameLaunchState.HiddenStartupUnavailable or
            GameLaunchState.GameAlreadyRunning or GameLaunchState.GameTargetUnverified or GameLaunchState.LocalModRemoved
            ? new(state)
            : GameLaunchReply.Unknown;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}
