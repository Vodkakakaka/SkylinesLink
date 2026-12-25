using System;

namespace SkylinesLink.Shared.Installation
{
    /// <summary>档案标识区分大小写。环境用作目录名，还须排除设备名并转为小写。</summary>
    public static class DeploymentIdentifier
    {
        public static bool IsValid(string? value)
        {
            if (value == null || value.Length is < 1 or > 64 || value[value.Length - 1] == '.') return false;
            foreach (var c in value)
                if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '-' or '_'))
                    return false;
            return true;
        }

        public static string? CanonicalEnvironment(string value) =>
            IsValid(value) && !IsReservedDeviceName(value) ? value.ToLowerInvariant() : null;

        // 清单路径允许非 ASCII 文件名，Windows 同样保留带上标数字的设备名。
        public static bool IsReservedDeviceName(string value)
        {
            int length = value.IndexOf('.');
            if (length < 0) length = value.Length;
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            if (length == 3)
                return value.StartsWith("CON", comparison) || value.StartsWith("PRN", comparison) ||
                    value.StartsWith("AUX", comparison) || value.StartsWith("NUL", comparison);
            return length == 4 && (value[3] is >= '1' and <= '9' or '¹' or '²' or '³') &&
                (value.StartsWith("COM", comparison) || value.StartsWith("LPT", comparison));
        }
    }
}
