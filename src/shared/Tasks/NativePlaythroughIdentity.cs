using System;
using System.Security.Cryptography;
using System.Text;

namespace SkylinesLink.Shared.Tasks
{
    /// <summary>Local city lineage derived from the native save's playthrough identity.</summary>
    public static class NativePlaythroughIdentity
    {
        private const string Prefix = "playthrough-v1-";

        public static string? FromSession(Guid session)
        {
            if (session == Guid.Empty) return null;
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(Encoding.ASCII.GetBytes("SkylinesLink/" + Prefix + session.ToString("N")));
            return Prefix + BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
        }

        public static bool TryConfirmLoadedCity(Guid selectedSession, Guid activeSession, string? observedCityId, out string? cityId)
        {
            cityId = null;
            if (selectedSession == Guid.Empty) return true;
            if (activeSession != Guid.Empty && activeSession != selectedSession) return false;
            if (observedCityId == null && activeSession == Guid.Empty) return true;

            string? expected = FromSession(selectedSession);
            if (observedCityId != null) return observedCityId == expected;
            cityId = expected;
            return true;
        }

        internal static bool IsLineage(string cityId) => cityId.StartsWith(Prefix, StringComparison.Ordinal);
    }
}
