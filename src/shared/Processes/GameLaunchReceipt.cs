using System;
using System.IO;
using System.Text;

namespace SkylinesLink.Shared.Processes
{
    [Flags]
    internal enum GameLaunchMode : byte { None = 0, HideWindow = 1, LowPower = 2 }
    internal enum GameLaunchAttachment : byte
    {
        Unconfirmed = 0, NotRequested = 1, Attached = 2, VisibleStartupWindow = 3, DpiMismatch = 4, Rejected = 5
    }
    internal enum GameLaunchExecution { Unknown, Prepared, Released, NotStarted }

    internal readonly struct VerifiedGameLaunch
    {
        internal VerifiedGameLaunch(Guid requestId, GameLaunchMode mode)
        { RequestId = requestId; Mode = mode; }
        internal Guid RequestId { get; }
        internal GameLaunchMode Mode { get; }
    }

    // Fixed little-endian format shared by the Windows Launcher and Unity Mono.
    internal sealed class GameLaunchReceipt
    {
        internal const string ArgumentPrefix = "--skylineslink-launch=";
        internal const string WindowContainerArgumentPrefix = "--skylineslink-window-container=";
        internal const string CloakedGameWindowProperty = "SkylinesLink.CloakedGameWindow";
        internal const string CloakShowsFromTickProperty = "SkylinesLink.CloakShowsFromTick";
        internal const string WindowStartupOutcomeProperty = "SkylinesLink.WindowStartupOutcome";
        internal const int CloakStartupRejected = -1;
        private const uint LegacyMagic = 0x31474c53, ModeMagic = 0x32474c53, AttachmentMagic = 0x33474c53, Magic = 0x34474c53;
        private const int DigestBytes = 32, ProfileBytes = 16, LegacyIntentBytes = 68, CreationBytes = 12;
        private const int IntentBytes = LegacyIntentBytes + 1, ReceiptBytes = IntentBytes + CreationBytes + 1;
        // SLG4 retains a single mutable byte. Attachment observations imply release.
        private const byte Prepared = 0x80, NotStarted = 0x81;

        private GameLaunchReceipt(string coreSha256, string profileInstanceId, long authorityEpoch, long grantEpoch,
            GameLaunchMode mode, uint processId, long creationTime, GameLaunchExecution execution, GameLaunchAttachment windowAttachment)
        {
            CoreSha256 = coreSha256;
            ProfileInstanceId = profileInstanceId;
            AuthorityEpoch = authorityEpoch;
            GrantEpoch = grantEpoch;
            Mode = mode;
            ProcessId = processId;
            CreationTime = creationTime;
            Execution = execution;
            WindowAttachment = windowAttachment;
        }

        internal string CoreSha256 { get; }
        internal string ProfileInstanceId { get; }
        internal long AuthorityEpoch { get; }
        internal long GrantEpoch { get; }
        internal GameLaunchMode Mode { get; }
        internal uint ProcessId { get; }
        internal long CreationTime { get; }
        internal GameLaunchExecution Execution { get; }
        internal GameLaunchAttachment WindowAttachment { get; }

        internal static string FileName(Guid requestId) => "game-launch-" + requestId.ToString("N") + ".receipt";
        internal static string AttachmentEventName(Guid requestId) => @"Local\SkylinesLink.GameAttachment." + requestId.ToString("N");
        internal static string HandoffEventName(Guid requestId) => @"Local\SkylinesLink.GameHandoff." + requestId.ToString("N");

        internal static Guid ReadRequestArgument(string[] arguments)
        {
            Guid requestId = Guid.Empty;
            for (int index = 1; index < arguments.Length; index++)
            {
                string argument = arguments[index];
                if (!argument.StartsWith(ArgumentPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (requestId != Guid.Empty || !argument.StartsWith(ArgumentPrefix, StringComparison.Ordinal) ||
                    argument.Length != ArgumentPrefix.Length + 32) return Guid.Empty;
                string value = argument.Substring(ArgumentPrefix.Length);
                if (!Guid.TryParseExact(value, "N", out requestId) || requestId == Guid.Empty ||
                    requestId.ToString("N") != value) return Guid.Empty;
            }
            return requestId;
        }

        internal static bool IsSupportedMode(GameLaunchMode mode) =>
            (mode & ~(GameLaunchMode.HideWindow | GameLaunchMode.LowPower)) == 0;

        internal static void WriteIntent(Stream output, byte[] core, byte[] profile, long authorityEpoch, long grantEpoch, GameLaunchMode mode)
        {
            if (core.Length != DigestBytes || profile.Length != ProfileBytes)
                throw new ArgumentException("Invalid launch receipt identity length.");
            if (!IsSupportedMode(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
            using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
            writer.Write(Magic);
            writer.Write(core);
            writer.Write(profile);
            writer.Write(authorityEpoch);
            writer.Write(grantEpoch);
            writer.Write((byte)mode);
        }

        internal static void WritePrepared(Stream output, uint processId, long creationTime) =>
            WriteProcess(output, processId, creationTime, Prepared);

        internal static void WriteReleased(Stream output) => WriteStatus(output, (byte)GameLaunchAttachment.Unconfirmed);

        internal static void WriteNotStarted(Stream output)
        {
            if (output.Length == ReceiptBytes) WriteStatus(output, NotStarted);
            else WriteProcess(output, 0, 0, NotStarted);
        }

        private static void WriteProcess(Stream output, uint processId, long creationTime, byte status)
        {
            output.Position = IntentBytes;
            using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
            writer.Write(processId);
            writer.Write(creationTime);
            writer.Write(status);
        }

        internal static void WriteAttachment(Stream output, GameLaunchAttachment attachment)
        {
            if (!IsObservedAttachment(attachment))
                throw new InvalidDataException("Invalid window attachment observation.");
            WriteStatus(output, (byte)attachment);
        }

        private static void WriteStatus(Stream output, byte status)
        {
            if (output.Length != ReceiptBytes) throw new InvalidDataException("Incomplete launch receipt.");
            output.Position = ReceiptBytes - 1;
            output.WriteByte(status);
        }

        // The running Mod independently matches this identity to its own OS process.
        internal static GameLaunchReceipt? ReadProcessIdentity(Stream input)
        {
            var receipt = Read(input);
            return receipt is { Execution: GameLaunchExecution.Prepared or GameLaunchExecution.Released } ? receipt : null;
        }

        internal static GameLaunchReceipt? Read(Stream input)
        {
            long length = input.Length;
            if (length < LegacyIntentBytes || length > ReceiptBytes) return null;
            using var reader = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
            uint format = reader.ReadUInt32();
            if (format != Magic && format != AttachmentMagic && format != ModeMagic && format != LegacyMagic) return null;
            int intentBytes = LegacyIntentBytes + (format != LegacyMagic ? 1 : 0);
            bool hasStatus = format == Magic || format == AttachmentMagic;
            int createdBytes = intentBytes + CreationBytes + (hasStatus ? 1 : 0);
            if (length < intentBytes || length > createdBytes) return null;
            string core = Hex(reader.ReadBytes(DigestBytes));
            string profile = Hex(reader.ReadBytes(ProfileBytes));
            long authority = reader.ReadInt64();
            long grant = reader.ReadInt64();
            if (authority <= 0 || grant <= 0) return null;
            // The original worker always applied both selections.
            var mode = format != LegacyMagic ? (GameLaunchMode)reader.ReadByte() : GameLaunchMode.HideWindow | GameLaunchMode.LowPower;
            if (!IsSupportedMode(mode)) return null;
            uint pid = length == createdBytes ? reader.ReadUInt32() : 0;
            long created = length == createdBytes ? reader.ReadInt64() : 0;
            byte status = hasStatus && length == createdBytes ? reader.ReadByte() : (byte)0;
            var observation = (GameLaunchAttachment)status;
            var attachment = (mode & GameLaunchMode.HideWindow) == 0 ? GameLaunchAttachment.NotRequested :
                IsObservedAttachment(observation) ? observation : GameLaunchAttachment.Unconfirmed;
            var execution = GameLaunchExecution.Unknown;
            if (format == Magic && status == NotStarted) execution = GameLaunchExecution.NotStarted;
            else if (pid > 0 && created > 0)
            {
                if (format == Magic && status == Prepared) execution = GameLaunchExecution.Prepared;
                else if (format != Magic || status == 0 || IsObservedAttachment(observation)) execution = GameLaunchExecution.Released;
            }
            return new GameLaunchReceipt(core, profile, authority, grant, mode, pid, created, execution, attachment);
        }

        private static bool IsObservedAttachment(GameLaunchAttachment value) =>
            value is >= GameLaunchAttachment.Attached and <= GameLaunchAttachment.Rejected;

        private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
}
