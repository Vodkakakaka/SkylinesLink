using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;

namespace SkylinesLink.Infrastructure.Operations
{
    public static class HistoryFrameCodec
    {
        public const int MaximumFileBytes = PrivateHistoryLimits.LegacyMaximumFileBytes;
        public const int MaximumPayloadBytes = MaximumFileBytes - 44;
        public const int MaximumMixedFileBytes = PrivateHistoryLimits.MaximumFileBytes;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        public static int RequiredCapacity(HistoryProjection projection)
        {
            if (projection.Source.FormatVersion == 1) return MaximumFileBytes;
            if (projection.Source.FormatVersion != 2 || projection.Source.JournalSchemaRevision != 3 || !projection.Source.ThroughBytes.HasValue)
                throw new ArgumentException("History source capacity unavailable.");
            return MixedCapacity(projection.Source.ThroughBytes.Value);
        }
        private static int MixedCapacity(long throughBytes)
        {
            if (throughBytes < 45 || throughBytes > PrivateHistoryLimits.MaximumSourceBytes) throw new InvalidDataException("History source byte bound invalid.");
            return checked((int)(3 * throughBytes + PrivateHistoryLimits.FixedProjectionAllowance));
        }
        internal static int MaximumForHeader(byte[] bytes, int count)
        {
            if (count < 12 || bytes.Length < count || bytes[0] != 83 || bytes[1] != 76 || bytes[2] != 72 || bytes[3] != 67 ||
                bytes[5] != 0 || bytes[6] != 0 || bytes[7] != 0) throw new InvalidDataException("History frame header invalid.");
            if (bytes[4] == 1) return MaximumFileBytes;
            if (bytes[4] >= 2 && bytes[4] <= 29) return MaximumMixedFileBytes;
            throw new InvalidDataException("History frame format unsupported.");
        }
        // 调用方先取得整块容量，再分配/提供唯一 frame；不先物化完整 JSON 字符串。
        public static int Encode(HistoryProjection projection, byte[] frame)
        {
            int capacity = RequiredCapacity(projection);
            if (frame.Length != capacity) throw new ArgumentException("History frame capacity invalid.");
            frame[0] = 83; frame[1] = 76; frame[2] = 72; frame[3] = 67;
            frame[4] = checked((byte)projection.FrameVersion); frame[5] = 0; frame[6] = 0; frame[7] = 0;
            int size;
            using (var memory = new MemoryStream(frame, 12, capacity - 44, true))
            using (var text = new StreamWriter(memory, Utf8, 1024, true))
            using (var writer = new JsonTextWriter(text) { Formatting = Formatting.None, Culture = CultureInfo.InvariantCulture, StringEscapeHandling = StringEscapeHandling.Default })
            {
                var document = projection.FrameVersion switch
                {
                    1 => ContractCodec.EncodeOperationHistoryCheckpoint(projection.ToContract()),
                    2 => ContractCodec.EncodeOperationHistoryCheckpointV2(projection.ToContractV2()),
                    3 => ContractCodec.EncodeOperationHistoryCheckpointV3(projection.ToContractV3()),
                    4 => ContractCodec.EncodeOperationHistoryCheckpointV4(projection.ToContractV4()),
                    5 => ContractCodec.EncodeOperationHistoryCheckpointV5(projection.ToContractV5()),
                    6 => ContractCodec.EncodeOperationHistoryCheckpointV6(projection.ToContractV6()),
                    7 => ContractCodec.EncodeOperationHistoryCheckpointV7(projection.ToContractV7()),
                    8 => ContractCodec.EncodeOperationHistoryCheckpointV8(projection.ToContractV8()),
                    9 => ContractCodec.EncodeOperationHistoryCheckpointV9(projection.ToContractV9()),
                    10 => ContractCodec.EncodeOperationHistoryCheckpointV10(projection.ToContractV10()),
                    11 => ContractCodec.EncodeOperationHistoryCheckpointV11(projection.ToContractV11()),
                    12 => ContractCodec.EncodeOperationHistoryCheckpointV12(projection.ToContractV12()),
                    13 => ContractCodec.EncodeOperationHistoryCheckpointV13(projection.ToContractV13()),
                    14 => ContractCodec.EncodeOperationHistoryCheckpointV14(projection.ToContractV14()),
                    15 => ContractCodec.EncodeOperationHistoryCheckpointV15(projection.ToContractV15()),
                    16 => ContractCodec.EncodeOperationHistoryCheckpointV16(projection.ToContractV16()),
                    17 => ContractCodec.EncodeOperationHistoryCheckpointV17(projection.ToContractV17()),
                    18 => ContractCodec.EncodeOperationHistoryCheckpointV18(projection.ToContractV18()),
                    19 => ContractCodec.EncodeOperationHistoryCheckpointV19(projection.ToContractV19()),
                    20 => ContractCodec.EncodeOperationHistoryCheckpointV20(projection.ToContractV20()),
                    21 => ContractCodec.EncodeOperationHistoryCheckpointV21(projection.ToContractV21()),
                    22 => ContractCodec.EncodeOperationHistoryCheckpointV22(projection.ToContractV22()),
                    23 => ContractCodec.EncodeOperationHistoryCheckpointV23(projection.ToContractV23()),
                    24 => ContractCodec.EncodeOperationHistoryCheckpointV24(projection.ToContractV24()),
                    25 => ContractCodec.EncodeOperationHistoryCheckpointV25(projection.ToContractV25()),
                    26 => ContractCodec.EncodeOperationHistoryCheckpointV26(projection.ToContractV26()),
                    27 => ContractCodec.EncodeOperationHistoryCheckpointV27(projection.ToContractV27()),
                    28 => ContractCodec.EncodeOperationHistoryCheckpointV28(projection.ToContractV28()),
                    29 => ContractCodec.EncodeOperationHistoryCheckpointV29(projection.ToContractV29()),
                    _ => throw new NotSupportedException("Unsupported history frame.")
                };
                document.WriteTo(writer);
                writer.Flush(); size = checked((int)memory.Position);
            }
            if (size < 1 || size > capacity - 44) throw new InvalidDataException("History payload exceeds capacity.");
            for (int i = 0; i < 4; i++) frame[8 + i] = (byte)((uint)size >> (8 * i));
            using (var sha = SHA256.Create()) Buffer.BlockCopy(sha.ComputeHash(frame, 0, size + 12), 0, frame, size + 12, 32);
            return size + 44;
        }
        public static HistoryProjection Decode(byte[] frame, int length)
        {
            if (length < 45 || length > frame.Length) throw new InvalidDataException("History frame length invalid.");
            int maximum = MaximumForHeader(frame, length);
            if (length > maximum) throw new InvalidDataException("History frame capacity invalid.");
            uint size = 0; for (int i = 0; i < 4; i++) size |= (uint)frame[8 + i] << (8 * i);
            if (size < 1 || size > maximum - 44 || size + 44 != length) throw new InvalidDataException("History frame length invalid.");
            using (var sha = SHA256.Create())
            {
                var digest = sha.ComputeHash(frame, 0, checked((int)size + 12)); int different = 0;
                for (int i = 0; i < digest.Length; i++) different |= digest[i] ^ frame[12 + (int)size + i];
                if (different != 0) throw new InvalidDataException("History frame digest invalid.");
            }
            string schema = frame[4] switch
            {
                1 => SchemaIds.OperationHistoryCheckpoint,
                2 => SchemaIds.OperationHistoryCheckpointV2,
                3 => SchemaIds.OperationHistoryCheckpointV3,
                4 => SchemaIds.OperationHistoryCheckpointV4,
                5 => SchemaIds.OperationHistoryCheckpointV5,
                6 => SchemaIds.OperationHistoryCheckpointV6,
                7 => SchemaIds.OperationHistoryCheckpointV7,
                8 => SchemaIds.OperationHistoryCheckpointV8,
                9 => SchemaIds.OperationHistoryCheckpointV9,
                10 => SchemaIds.OperationHistoryCheckpointV10,
                11 => SchemaIds.OperationHistoryCheckpointV11,
                12 => SchemaIds.OperationHistoryCheckpointV12,
                13 => SchemaIds.OperationHistoryCheckpointV13,
                14 => SchemaIds.OperationHistoryCheckpointV14,
                15 => SchemaIds.OperationHistoryCheckpointV15,
                16 => SchemaIds.OperationHistoryCheckpointV16,
                17 => SchemaIds.OperationHistoryCheckpointV17,
                18 => SchemaIds.OperationHistoryCheckpointV18,
                19 => SchemaIds.OperationHistoryCheckpointV19,
                20 => SchemaIds.OperationHistoryCheckpointV20,
                21 => SchemaIds.OperationHistoryCheckpointV21,
                22 => SchemaIds.OperationHistoryCheckpointV22,
                23 => SchemaIds.OperationHistoryCheckpointV23,
                24 => SchemaIds.OperationHistoryCheckpointV24,
                25 => SchemaIds.OperationHistoryCheckpointV25,
                26 => SchemaIds.OperationHistoryCheckpointV26,
                27 => SchemaIds.OperationHistoryCheckpointV27,
                28 => SchemaIds.OperationHistoryCheckpointV28,
                29 => SchemaIds.OperationHistoryCheckpointV29,
                _ => throw new InvalidDataException("History frame format unsupported.")
            };
            var value = ContractCatalog.ParseAndValidate(schema, Utf8.GetString(frame, 12, checked((int)size)));
            if (frame[4] == 1) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpoint(value));
            var baseDocument = frame[4] >= 3 ? value["base"]! : value;
            long throughBytes = checked((long)baseDocument["source"]!["throughBytes"]!.Value<double>());
            if (length > MixedCapacity(throughBytes)) throw new InvalidDataException("History payload exceeds its actual-source budget.");
            if (frame[4] == 3) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV3(value));
            if (frame[4] == 4) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV4(value));
            if (frame[4] == 5) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV5(value));
            if (frame[4] == 6) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV6(value));
            if (frame[4] == 7) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV7(value));
            if (frame[4] == 8) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV8(value));
            if (frame[4] == 9) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV9(value));
            if (frame[4] == 10) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV10(value));
            if (frame[4] == 11) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV11(value));
            if (frame[4] == 12) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV12(value));
            if (frame[4] == 13) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV13(value));
            if (frame[4] == 14) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV14(value));
            if (frame[4] == 15) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV15(value));
            if (frame[4] == 16) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV16(value));
            if (frame[4] == 17) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV17(value));
            if (frame[4] == 18) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV18(value));
            if (frame[4] == 19) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV19(value));
            if (frame[4] == 20) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV20(value));
            if (frame[4] == 21) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV21(value));
            if (frame[4] == 22) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV22(value));
            if (frame[4] == 23) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV23(value));
            if (frame[4] == 24) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV24(value));
            if (frame[4] == 25) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV25(value));
            if (frame[4] == 26) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV26(value));
            if (frame[4] == 27) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV27(value));
            if (frame[4] == 28) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV28(value));
            if (frame[4] == 29) return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV29(value));
            return HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV2(value));
        }
    }
}
