using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SkylinesLink.Deployment;

namespace SkylinesLink.Setup;

/// <summary>准备与激活期间固定祖先目录，文件经句柄验证后才允许写入；不改变权限。</summary>
internal sealed class PreparationFiles : IDisposable
{
    private readonly Dictionary<string, SafeFileHandle> directories = new(StringComparer.OrdinalIgnoreCase);

    public void HoldDirectory(string path, bool create, bool canRename = false)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (directories.ContainsKey(path)) return;
        var parent = Path.GetDirectoryName(path);
        if (parent is not null) HoldDirectory(parent, create);
        if (create && !Directory.Exists(path))
        {
            try { Directory.CreateDirectory(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new PreparationDirectoryException(error);
            }
        }
        // 不共享 DELETE：本次准备结束前，已核祖先不能被重命名或替换。
        var handle = CreateFileW(path, canRename ? 0x10000u : 0u, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        try
        {
            var info = Inspect(handle);
            if ((info.Attributes & 0x410) != 0x10) throw new InvalidDataException("准备目录不是普通目录");
            directories.Add(path, handle);
        }
        catch { handle.Dispose(); throw; }
    }

    public SafeFileHandle OpenSetupLock(string path)
    {
        HoldDirectory(Path.GetDirectoryName(path)!, true);
        // 锁只依靠独占共享状态，不读写文件内容。OPEN_ALWAYS 可首次创建空锁。
        var handle = CreateFileW(path, 0x80000000, 0, IntPtr.Zero, 4, 0x00200000, IntPtr.Zero);
        try
        {
            var info = Inspect(handle);
            if ((info.Attributes & 0x410) != 0 || info.Links != 1)
                throw new InvalidDataException("安装锁不是普通单链接文件");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    public FileStream OpenWritable(string path, bool createNew = false, bool canRename = false)
    {
        HoldDirectory(Path.GetDirectoryName(path)!, true);
        // OPEN_ALWAYS 不截断。先检查实际句柄，再由调用方决定是否重写半写文件。
        var handle = CreateFileW(path, 0xC0000000 | (canRename ? 0x10000u : 0u), 0, IntPtr.Zero, createNew ? 1u : 4u, 0x08200000, IntPtr.Zero);
        try
        {
            var info = Inspect(handle);
            if ((info.Attributes & 0x410) != 0 || info.Links != 1)
                throw new InvalidDataException("准备文件不是普通单链接文件");
            return new FileStream(handle, FileAccess.ReadWrite, 64 * 1024);
        }
        catch { handle.Dispose(); throw; }
    }

    // 文件和目录都算已有条目。访问失败不能当作可以新建或清理。
    public static bool EntryExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public FileStream? OpenReadIfPresent(string path)
    {
        // Only a missing entry is absence. An inaccessible file or an invalid parent is an error.
        try { return OpenRead(path); }
        catch (Win32Exception error) when (error.NativeErrorCode == 2) { return null; }
    }

    public FileStream OpenRead(string path, bool exclusive = false, bool forRemoval = false)
    {
        HoldDirectory(Path.GetDirectoryName(path)!, false);
        // Open the leaf itself, including a directory, so its kind can be verified on the handle.
        var handle = CreateFileW(path, 0x80000000 | (forRemoval ? 0x10000u : 0u),
            exclusive || forRemoval ? 0u : 1u, IntPtr.Zero, 3, 0x0A200000, IntPtr.Zero);
        try
        {
            var info = Inspect(handle);
            if ((info.Attributes & 0x410) != 0 || info.Links != 1)
                throw new InvalidDataException("安装记录不是普通单链接文件");
            return new FileStream(handle, FileAccess.Read, 4096);
        }
        catch { handle.Dispose(); throw; }
    }

    public static void RequireUnpublishedDirectory(string directory, string slotName)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            if (!Path.GetFileName(entry).Equals(slotName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("未确认归属的安装目录存在其他条目");
    }

    public void PublishFile(FileStream file, string destination, bool replaceExisting = false)
        => Publish(file.SafeFileHandle, destination, replaceExisting);

    public static void RemoveFile(FileStream file) => HeldFile.MarkForRemoval(file.SafeFileHandle);

    public void RemoveDirectory(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var directory = directories[path];
        HeldFile.MarkForRemoval(directory);
        directory.Dispose();
        directories.Remove(path);
    }

    // The caller closes all staged children before the same held directory moves.
    public void PublishDirectory(string source, string destination)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (directories.ContainsKey(destination)) throw new InvalidOperationException("目标目录已在本次操作中固定");
        var directory = directories[source];
        Publish(directory, destination, replaceExisting: false);
        directories.Remove(source);
        directories.Add(destination, directory);
    }

    private void Publish(SafeFileHandle handle, string destination, bool replaceExisting)
    {
        destination = Path.GetFullPath(destination);
        HoldDirectory(Path.GetDirectoryName(destination)!, false);
        HeldFile.Rename(handle, destination, replaceExisting);
    }

    private static FileInformation Inspect(SafeFileHandle handle)
    {
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var information)) throw new Win32Exception();
        return information;
    }

    public void Dispose()
    {
        foreach (var handle in directories.Values) handle.Dispose();
        directories.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}

internal sealed class PreparationDirectoryException(Exception cause) : IOException("Could not create an installation directory.", cause);
