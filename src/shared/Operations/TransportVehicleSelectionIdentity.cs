using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace SkylinesLink.Shared.Operations
{
    public static class TransportVehicleSelectionIdentity
    {
        private const int ReferenceBytes = 8;

        public static bool IsVersion(string? value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char digit in value)
                if (!(digit is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
            return true;
        }

        // Each pair is two little-endian Int32 values. Sort once and ignore
        // repeated references because native primary/secondary are sets.
        public static string Compute(List<(int Index, int Version)> members)
        {
            members.Sort();
            var bytes = new byte[checked(members.Count * ReferenceBytes)];
            int used = 0;
            for (int index = 0; index < members.Count; index++)
            {
                var member = members[index];
                if (index != 0 && members[index - 1] == member) continue;
                Write(member.Index);
                Write(member.Version);
            }
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes, 0, used)).Replace("-", "").ToLowerInvariant();

            void Write(int value)
            {
                uint bits = unchecked((uint)value);
                for (int shift = 0; shift < 32; shift += 8) bytes[used++] = (byte)(bits >> shift);
            }
        }
    }
}