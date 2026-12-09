using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkylinesLink.Contracts;
using SkylinesLink.Application.Operations;

namespace SkylinesLink.Mod.Connection
{
    /// <summary>握手从调用起计时，认证后从读到数据起计时。分配前核帧长，取消关闭实际流。</summary>
    public static class FrameCodec
    {
        public const int HeaderLength = 12;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static async Task<(JToken Document, int PayloadBytes)?> ReadAsync(Stream stream, PipeLimits limits, TimeSpan deadline, CancellationToken cancellation,
            CapacityBudget? payloadBudget = null, bool waitForData = false)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (timeout.Token.Register(stream.Dispose))
            {
                if (!waitForData) timeout.CancelAfter(deadline);
                var header = new byte[HeaderLength];
                int received = await stream.ReadAsync(header, 0, header.Length, timeout.Token).ConfigureAwait(false);
                if (received == 0) return null;
                if (waitForData) timeout.CancelAfter(deadline);
                // In byte mode an OS read returns available data up to the full header.
                // Later fragments share this same deadline.
                if (received < header.Length) await ReadRemainderAsync(stream, header, received, timeout.Token).ConfigureAwait(false);
                int length = DecodeLength(header, limits.MaximumPayloadBytes);
                string json;
                using (ReservePayload(payloadBudget, length))
                {
                    var payload = new byte[length];
                    try
                    {
                        await ReadRemainderAsync(stream, payload, 0, timeout.Token).ConfigureAwait(false);
                        json = StrictUtf8.GetString(payload);
                    }
                    catch (DecoderFallbackException) { throw new PipeProtocolException("INVALID_UTF8"); }
                    catch (EndOfStreamException) { throw new PipeProtocolException("TRUNCATED_FRAME"); }
                    finally { Array.Clear(payload, 0, payload.Length); }
                }
                try { return (ContractJson.ParseWire(json, limits.MaximumJsonDepth, limits.MaximumJsonTokens), length); }
                catch (ContractValidationException error) { throw WireJsonError(error); }
            }
        }

        public static int DecodeLength(byte[] header, int maximumBytes)
        {
            if (header.Length != HeaderLength || header[0] != 'S' || header[1] != 'L' || header[2] != 'N' || header[3] != 'K' ||
                header[4] != 1 || header[5] != 0 || header[6] != 0 || header[7] != 0)
                throw new PipeProtocolException("INVALID_FRAME_HEADER");
            uint length = (uint)header[8] | ((uint)header[9] << 8) | ((uint)header[10] << 16) | ((uint)header[11] << 24);
            if (length == 0 || length > maximumBytes) throw new PipeProtocolException("FRAME_LIMIT");
            return checked((int)length);
        }

        public static async Task WriteAsync(Stream stream, JToken document, PipeLimits limits, CancellationToken cancellation,
            CapacityBudget? payloadBudget = null) => await WriteFrozenAsync(stream, Freeze(document, limits), limits, cancellation, payloadBudget).ConfigureAwait(false);

        // 回复排队前只保有界、独立的不可变文本；原DOM及调用者参数不归发送队列所有。
        internal static FrozenFrame Freeze(JToken document, PipeLimits limits, int? maximumPayloadBytes = null)
        {
            string value;
            int payloadLength;
            int maximum = Math.Min(limits.MaximumPayloadBytes, maximumPayloadBytes ?? limits.MaximumPayloadBytes);
            if (maximum < 1) throw new ArgumentOutOfRangeException(nameof(maximumPayloadBytes));
            using (var text = new LimitedTextWriter(maximum))
            {
                using (var json = new JsonTextWriter(text) { CloseOutput = false, Formatting = Formatting.None }) document.WriteTo(json);
                value = text.ToString();
                payloadLength = StrictUtf8.GetByteCount(value);
                if (payloadLength > maximum) throw new PipeProtocolException("FRAME_LIMIT");
                try { ContractJson.CheckWireTokens(value, limits.MaximumJsonDepth, limits.MaximumJsonTokens); }
                catch (ContractValidationException error) { throw WireJsonError(error); }
            }
            return new FrozenFrame(value, payloadLength);
        }

        internal static async Task WriteFrozenAsync(Stream stream, FrozenFrame frame, PipeLimits limits, CancellationToken cancellation,
            CapacityBudget? payloadBudget = null)
        {
            if (frame.PayloadBytes > limits.MaximumPayloadBytes) throw new PipeProtocolException("FRAME_LIMIT");
            var header = new byte[HeaderLength];
            header[0] = (byte)'S'; header[1] = (byte)'L'; header[2] = (byte)'N'; header[3] = (byte)'K'; header[4] = 1;
            uint length = checked((uint)frame.PayloadBytes);
            header[8] = (byte)length; header[9] = (byte)(length >> 8); header[10] = (byte)(length >> 16); header[11] = (byte)(length >> 24);
            using var reservation = ReservePayload(payloadBudget, frame.PayloadBytes);
            var payload = new byte[frame.PayloadBytes];
            try
            {
                int written = StrictUtf8.GetBytes(frame.Json, 0, frame.Json.Length, payload, 0);
                if (written != payload.Length) throw new InvalidOperationException("The frozen frame length changed.");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                using var cleanup = timeout.Token.Register(stream.Dispose);
                timeout.CancelAfter(limits.SendTimeout);
                // The single sender holds the buffer and its budget until the actual writes complete.
                await stream.WriteAsync(header, 0, header.Length, timeout.Token).ConfigureAwait(false);
                await stream.WriteAsync(payload, 0, payload.Length, timeout.Token).ConfigureAwait(false);
                await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
            }
            finally { Array.Clear(payload, 0, payload.Length); }
        }

        internal sealed class FrozenFrame
        {
            internal FrozenFrame(string json, int payloadBytes) { Json = json; PayloadBytes = payloadBytes; }
            internal string Json { get; }
            internal int PayloadBytes { get; }
        }

        private static PipeProtocolException WireJsonError(ContractValidationException error) =>
            new PipeProtocolException(error.Issues[0].Code == "JSON_LIMIT" ? "JSON_LIMIT" : "INVALID_JSON");

        private static CapacityReservation? ReservePayload(CapacityBudget? budget, int length) =>
            budget == null ? null : budget.TryReserve(length) ?? throw new PipeProtocolException("PAYLOAD_BUDGET");

        private static async Task ReadRemainderAsync(Stream stream, byte[] buffer, int offset, CancellationToken cancellation)
        {
            while (offset < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer, offset, buffer.Length - offset, cancellation).ConfigureAwait(false);
                if (read == 0) throw new PipeProtocolException("TRUNCATED_FRAME");
                offset += read;
            }
        }

        private sealed class LimitedTextWriter : StringWriter
        {
            private readonly int maximum;
            private int count;
            public LimitedTextWriter(int maximum) : base(CultureInfo.InvariantCulture) { this.maximum = maximum; }
            private void Reserve(int length)
            {
                if (length > maximum - count) throw new PipeProtocolException("FRAME_LIMIT");
                count += length;
            }
            public override void Write(char value) { Reserve(1); base.Write(value); }
            public override void Write(string? value) { if (value != null) { Reserve(value.Length); base.Write(value); } }
            public override void Write(char[] buffer, int index, int count) { Reserve(count); base.Write(buffer, index, count); }
        }
    }
}
