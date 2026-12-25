using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SkylinesLink.Deployment;

internal static class HeldFile
{
    internal static void MarkForRemoval(SafeFileHandle handle)
    {
        byte delete = 1;
        if (!SetFileDisposition(handle, 4, ref delete, 1)) throw new Win32Exception();
    }

    internal static void Rename(SafeFileHandle handle, string destination, bool replaceExisting)
    {
        // 仅将同一个已核句柄改名；载荷路径不移动。普通 rename 尊重目标的在用 pins，
        // 不采用 POSIX 替换或删除旧目标。调用方必须先关闭自己的目标只读句柄。
        // Win32 FILE_RENAME_INFO 要求终止 NUL，FileNameLength 本身不包含它。
        var name = (destination + '\0').ToCharArray();
        var nameOffset = checked((int)Marshal.OffsetOf<RenameInformation>(nameof(RenameInformation.FirstName)));
        var size = checked(nameOffset + name.Length * sizeof(char));
        var information = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(information, 0, replaceExisting ? 1 : 0);
            Marshal.WriteIntPtr(information, checked((int)Marshal.OffsetOf<RenameInformation>(nameof(RenameInformation.Root))), IntPtr.Zero);
            Marshal.WriteInt32(information, checked((int)Marshal.OffsetOf<RenameInformation>(nameof(RenameInformation.NameBytes))), destination.Length * sizeof(char));
            Marshal.Copy(name, 0, IntPtr.Add(information, nameOffset), name.Length);
            if (!SetFileInformationByHandle(handle, 3, information, (uint)size)) throw new Win32Exception();
        }
        finally { Marshal.FreeHGlobal(information); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RenameInformation
    {
        public uint ReplaceIfExists;
        public IntPtr Root;
        public uint NameBytes;
        public char FirstName;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, IntPtr information, uint size);

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileDisposition(SafeFileHandle file, int informationClass, ref byte information, uint size);
}
