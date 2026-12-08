using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SkylinesLink.Application.Operations;

namespace SkylinesLink.Infrastructure.Operations
{
    internal static class JournalBankFormat
    {
        internal const byte ControlVersion = 2;
        internal const int LayoutVersion = 2;
        internal const int JournalSchemaRevision = JournalRecord.BaseSchemaRevision;
        internal const int SlotBytes = 4096;
        internal const int MaximumControlPayload = SlotBytes - 44;
        internal const int BodyBytes = 2 * 1024 * 1024;
        internal const int BodyOffset = 3 * SlotBytes;
        internal const int BankBytes = BodyOffset + BodyBytes;
        internal const int FileBytes = SlotBytes + 2 * BankBytes;
        internal static long BankStart(int bank)
        {
            if (bank < 0 || bank > 1) throw new ArgumentOutOfRangeException(nameof(bank));
            return SlotBytes + (long)bank * BankBytes;
        }
        internal static string Digest(byte[] value, int count)
        {
            using (var sha = SHA256.Create())
            {
                var result = new StringBuilder(64);
                foreach (byte part in sha.ComputeHash(value, 0, count))
                    result.Append(part.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                return result.ToString();
            }
        }
        internal static void ReadExactly(Stream source, byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                int read = source.Read(buffer, offset, count);
                if (read == 0) throw new EndOfStreamException();
                offset += read; count -= read;
            }
        }
    }

}
