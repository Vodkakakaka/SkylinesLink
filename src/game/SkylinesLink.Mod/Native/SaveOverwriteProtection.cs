using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SkylinesLink.Application.Operations;

namespace SkylinesLink.Mod.Native
{
    /// <summary>One per-operation recovery point and read lease for the exact old package and its outer CID.</summary>
    internal sealed class SaveOverwriteProtection : IDisposable
    {
        private const FileShare Shared = FileShare.Read | FileShare.Delete;
        private readonly FileStream package;
        private readonly FileStream cid;
        private readonly string path;
        private readonly string recoveryPath;
        private readonly (uint Volume, uint High, uint Low) packageIdentity, cidIdentity;
        private bool linkedPackage, linkedCid;

        private SaveOverwriteProtection(string path, string recoveryPath, FileStream package, FileStream cid)
        {
            this.path = path;
            this.recoveryPath = recoveryPath;
            this.package = package;
            this.cid = cid;
            packageIdentity = Identity(package);
            cidIdentity = Identity(cid);
        }

        internal static SaveOverwriteProtection OpenOriginal(string operationId, string path, LocalSaveVersion previous,
            SaveOverwriteRecovery evidence, Action requireCurrent) => OpenPoint(operationId, path, previous, evidence, requireCurrent, reopen: false);

        internal static SaveOverwriteProtection Reopen(string operationId, string path, LocalSaveVersion previous,
            SaveOverwriteRecovery evidence, Action requireCurrent) => OpenPoint(operationId, path, previous, evidence, requireCurrent, reopen: true);

        private static SaveOverwriteProtection OpenPoint(string operationId, string path, LocalSaveVersion previous,
            SaveOverwriteRecovery evidence, Action requireCurrent, bool reopen)
        {
            requireCurrent();
            if (Path.DirectorySeparatorChar != '\\' || !Guid.TryParseExact(operationId, "N", out var id) ||
                id.ToString("N") != operationId)
                throw new InvalidOperationException("The overwrite recovery point cannot be named.");
            var directory = Path.GetDirectoryName(path) ?? throw new InvalidDataException("The save has no local directory.");
            var recovery = Path.Combine(directory, ".skylineslink-" + operationId + ".previous");
            bool linkedPackage = reopen && !Missing(recovery), linkedCid = reopen && !Missing(recovery + "-id");
            FileStream? package = null, cid = null;
            try
            {
                cid = NativeSavePackage.OpenReadLease(linkedCid ? recovery + "-id" : path + ".cid", Shared);
                NativeSavePackage.VerifyOuterCid(cid, evidence.OuterCid);
                package = NativeSavePackage.OpenReadLease(linkedPackage ? recovery : path, Shared);
                if (package.Length != previous.Bytes || NativeSavePackage.FingerprintSelected(package, previous.MetadataAssetId,
                    evidence.DataAssetId, previous.Bytes, evidence.DataOffset, evidence.DataBytes, requireCurrent) != previous.Sha256)
                    throw new InvalidDataException("The selected save version has changed.");
                return new SaveOverwriteProtection(path, recovery, package, cid)
                { linkedPackage = linkedPackage, linkedCid = linkedCid };
            }
            catch
            {
                try { cid?.Dispose(); } finally { package?.Dispose(); }
                throw;
            }
        }

        internal void CreateRecovery()
        {
            if (!OriginalsMatch()) throw new InvalidDataException("The selected save version has changed.");
            Link(recoveryPath, path);
            linkedPackage = true;
            Link(recoveryPath + "-id", path + ".cid");
            linkedCid = true;
        }

        internal bool HasRecovery => linkedPackage || linkedCid;

        internal bool RecoveryMatches() => linkedPackage && linkedCid &&
            Matches(recoveryPath, packageIdentity) && Matches(recoveryPath + "-id", cidIdentity);

        internal bool OriginalsMatch() => Matches(path, packageIdentity) && Matches(path + ".cid", cidIdentity);

        internal bool TryRestoreMissing()
        {
            string originalCid = path + ".cid";
            string recoveryCid = recoveryPath + "-id";
            bool missingPackage = !Matches(path, packageIdentity), missingCid = !Matches(originalCid, cidIdentity);
            if (missingPackage && (!Missing(path) || !linkedPackage || !Matches(recoveryPath, packageIdentity)) ||
                missingCid && (!Missing(originalCid) || !linkedCid || !Matches(recoveryCid, cidIdentity))) return false;

            bool createdCid = false, createdPackage = false;
            try
            {
                // The native watcher may observe the package as soon as its name exists.
                if (missingCid) { Link(originalCid, recoveryCid); createdCid = true; }
                if (missingPackage) { Link(path, recoveryPath); createdPackage = true; }
                return OriginalsMatch();
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally
            {
                if (createdCid && missingPackage && !createdPackage) Drop(originalCid, cidIdentity);
            }
        }

        internal bool DropRecovery()
        {
            // Preserve both until the caller associates a verified replacement, or
            // proves the original is still at the original names.
            if (linkedPackage && Drop(recoveryPath, packageIdentity)) linkedPackage = false;
            if (linkedCid && Drop(recoveryPath + "-id", cidIdentity)) linkedCid = false;
            return !HasRecovery;
        }

        private static bool Matches(string path, (uint Volume, uint High, uint Low) identity)
        {
            try { using var opened = NativeSavePackage.OpenReadLease(path, Shared); return Identity(opened) == identity; }
            catch (InvalidDataException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static bool Drop(string path, (uint Volume, uint High, uint Low) identity)
        {
            const uint readAttributesAndDelete = 0x00010080, shareAll = 7, openExisting = 3, openReparsePoint = 0x00200000;
            using var handle = CreateFileW(path, readAttributesAndDelete, shareAll, IntPtr.Zero, openExisting, openReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
                (info.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                (info.Volume, info.IndexHigh, info.IndexLow) != identity) return false;

            // Unlink the opened name even while the original read leases are held.
            const int fileDispositionInfoEx = 21;
            uint deleteWithPosixSemantics = 3;
            return SetFileInformationByHandle(handle, fileDispositionInfoEx, ref deleteWithPosixSemantics, sizeof(uint));
        }

        private static bool Missing(string path)
        {
            try { File.GetAttributes(path); return false; }
            catch (FileNotFoundException) { return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static void Link(string link, string existing)
        {
            if (!CreateHardLinkW(link, existing, IntPtr.Zero))
                throw new IOException("The overwrite recovery link could not be created.",
                    unchecked((int)(0x80070000u | (uint)Marshal.GetLastWin32Error())));
        }

        private static (uint Volume, uint High, uint Low) Identity(FileStream stream)
        {
            if (!GetFileInformationByHandle(stream.SafeFileHandle, out var information))
                throw new IOException("The save file identity could not be read.");
            return (information.Volume, information.IndexHigh, information.IndexLow);
        }

        public void Dispose()
        {
            try { cid.Dispose(); } finally { package.Dispose(); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInformation
        {
            internal uint Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, AccessTime, WriteTime;
            internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateHardLinkW(string newFileName, string existingFileName, IntPtr securityAttributes);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint sharing, IntPtr securityAttributes,
            uint creationDisposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref uint information,
            uint size);
    }
}
