using System;

namespace SkylinesLink.Application.Observation
{
    public sealed class NativeTextFact
    {
        private NativeTextFact(string? value, string? reason) { Value = value; Reason = reason; }
        public string? Value { get; }
        public string? Reason { get; }
        public static NativeTextFact Unavailable(string reason)
        {
            if (reason != "MISSING_COMPONENT" && reason != "READ_FAILED" && reason != "INVALID_VALUE" && reason != "TOO_LONG" && reason != "MISSING_VALUE")
                throw new ArgumentException("Unknown text coverage reason.");
            return new NativeTextFact(null, reason);
        }
        public static NativeTextFact Read(Func<string?> read, int maximumScalars)
        {
            string? value;
            try { value = read(); } catch { return new NativeTextFact(null, "READ_FAILED"); }
            var issue = Issue(value, maximumScalars);
            return issue == null ? new NativeTextFact(value, null) : new NativeTextFact(null, issue);
        }

        internal static string? Issue(string? value, int maximumScalars)
        {
            if (string.IsNullOrEmpty(value)) return "MISSING_VALUE";
            // Reject, never shorten, native names/IDs. Stop before scanning an oversized string.
            if (value!.Length > maximumScalars * 2) return "TOO_LONG";
            int scalars = 0;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsHighSurrogate(c)) { if (++i == value.Length || !char.IsLowSurrogate(value[i])) return "INVALID_VALUE"; }
                else if (char.IsLowSurrogate(c)) return "INVALID_VALUE";
                if (++scalars > maximumScalars) return "TOO_LONG";
            }
            return null;
        }
    }
}
