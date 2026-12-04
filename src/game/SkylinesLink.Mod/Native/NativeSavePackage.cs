using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SkylinesLink.Mod.Native
{
    public enum SavePreviewStatus { Unverified, Omitted, Present }

    /// <summary>Read-only proof of an explicit local package. The save event and its attribution are separate.</summary>
    public static class NativeSavePackage
    {
        private const int MaximumMetadataBytes = 256 * 1024;

        internal static FileStream OpenReadLease(string path, FileShare share)
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException("A regular local save file is required.");
            return new FileStream(path, FileMode.Open, FileAccess.Read, share);
        }

        internal static void VerifyOuterCid(FileStream file, string outerCid)
        {
            if (file.Length != 32) throw new InvalidDataException("The package has no exact outer CID.");
            using var reader = new StreamReader(file, Encoding.ASCII, false, 128, leaveOpen: true);
            if (reader.ReadToEnd() != outerCid) throw new InvalidDataException("The package's outer CID has changed.");
        }

        // Run on an IO worker. The one handle excludes writers and deletion while
        // native ZIP integrity and the byte fingerprint are read on Windows.
        public static string Verify(string path, string metadataAssetId, string dataAssetId, long maximumBytes, out long bytes, out SavePreviewStatus preview)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Verify(stream, metadataAssetId, dataAssetId, maximumBytes, out bytes, out preview);
        }

        // The native save adapter transfers its already open package.
        internal static string Verify(FileStream stream, string metadataAssetId, string dataAssetId, long maximumBytes, out long bytes, out SavePreviewStatus preview)
        {
            ValidateAssetIds(metadataAssetId, dataAssetId);
            if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
            bytes = stream.Length;
            if (bytes <= 0 || bytes > maximumBytes) throw new InvalidDataException("Save package outside the read budget.");
            (long Start, long End, long Crc)[]? ranges;
            using (var archive = new ZipFile(stream, leaveOpen: true))
            {
                var identity = SelectAssets(archive, metadataAssetId, dataAssetId, bytes, requireStored: true);
                ranges = StoredRanges(archive, identity.Entries, bytes);
                // Descriptor records carry additional checks in SharpZipLib's data test.
                if (!archive.TestArchive(testData: ranges == null)) throw new InvalidDataException("Native save package integrity check failed.");
                preview = ReadPreview(archive, identity.Entries, identity.Metadata);
            }
            return Fingerprint(stream, bytes, ranges: ranges);
        }

        public static string ReadFingerprint(string path, string metadataAssetId, string dataAssetId, long maximumBytes,
            long dataOffset, long dataBytes, out long bytes, Action? requireRead = null)
        {
            if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
            requireRead?.Invoke();
            // Pin the read version while allowing the native game to replace it.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            bytes = file.Length;
            if (bytes <= 0 || bytes > maximumBytes) throw new InvalidDataException("Save package outside the read budget.");
            return FingerprintSelected(file, metadataAssetId, dataAssetId, bytes, dataOffset, dataBytes, requireRead);
        }

        internal static (FileStream? File, long Bytes, string? Sha256) OpenForLoad(string path, string metadataAssetId, string dataAssetId,
            long dataOffset, long dataBytes, long? expectedBytes, string? expectedSha256, Action requirePreparationCurrent)
        {
            requirePreparationCurrent();
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            bool matched = false;
            try
            {
                long bytes = file.Length;
                if (bytes <= 0) throw new InvalidDataException("Empty native save package.");
                if (expectedBytes.HasValue && bytes != expectedBytes.Value) return default;
                string fingerprint = FingerprintSelected(file, metadataAssetId, dataAssetId, bytes, dataOffset, dataBytes,
                    requirePreparationCurrent);
                if (expectedSha256 != null && !string.Equals(fingerprint, expectedSha256, StringComparison.Ordinal)) return default;
                matched = true;
                return (file, bytes, fingerprint);
            }
            finally { if (!matched) file.Dispose(); }
        }

        // The proof needs a handle that excludes writers. The native loader
        // can still decide whether its ordinary read of this candidate is possible.
        internal static bool CanContinueWithoutFingerprint(Exception failure) => failure is InvalidDataException or ZipException ||
            failure is IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) };

        internal static string FingerprintSelected(FileStream file, string metadataAssetId, string dataAssetId, long bytes,
            long dataOffset, long dataBytes, Action? requireRead = null)
        {
            ValidateAssetIds(metadataAssetId, dataAssetId);
            if (dataOffset <= 0 || dataBytes <= 0 || dataOffset > bytes || dataBytes > bytes - dataOffset)
                throw new InvalidDataException("The native data range is outside the save package.");
            using (var archive = new ZipFile(file, leaveOpen: true))
            {
                var identity = SelectAssets(archive, metadataAssetId, dataAssetId, bytes, requireStored: false, requireRead: requireRead);
                // FileSystemDataSource builds its read descriptor from these same values.
                if (identity.Data.CompressedSize != dataBytes || archive.LocateEntry(identity.Data) != dataOffset)
                    throw new InvalidDataException("The selected data no longer matches the native read descriptor.");
                requireRead?.Invoke();
                if (!archive.TestArchive(testData: false)) throw new InvalidDataException("Native save package headers are invalid.");
            }
            return Fingerprint(file, bytes, requireRead);
        }

        private static (Dictionary<string, ZipEntry> Entries, ZipEntry Metadata, ZipEntry Data) SelectAssets(ZipFile archive,
            string metadataAssetId, string dataAssetId, long remaining, bool requireStored, Action? requireRead = null)
        {
            ZipEntry? metadata = null, data = null;
            var entries = new Dictionary<string, ZipEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (ZipEntry entry in archive)
            {
                requireRead?.Invoke();
                if (!requireStored && entry.IsDirectory) continue;
                if (!entry.IsFile || entry.IsCrypted || entry.CompressedSize < 0 || entry.CompressedSize > remaining ||
                    requireStored && (entry.CompressionMethod != CompressionMethod.Stored || entry.Size != entry.CompressedSize) ||
                    entries.ContainsKey(entry.Name))
                    throw new InvalidDataException("Unexpected entry in native save package.");
                remaining -= entry.CompressedSize;
                entries.Add(entry.Name, entry);
                if (entry.Name.EndsWith(".SaveGameMetadata", StringComparison.OrdinalIgnoreCase))
                {
                    if (metadata != null) throw new InvalidDataException("Ambiguous save metadata.");
                    metadata = entry;
                }
                else if (entry.Name.EndsWith(".cds", StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.EndsWith(".SaveGameData", StringComparison.OrdinalIgnoreCase))
                {
                    if (data != null) throw new InvalidDataException("Ambiguous save data.");
                    data = entry;
                }
            }
            if (!MatchesAssetId(archive, entries, metadata, metadataAssetId) || !MatchesAssetId(archive, entries, data, dataAssetId))
                throw new InvalidDataException("Native save asset or its identity is missing or differs from the requested target.");
            return (entries, metadata!, data!);
        }

        private static void ValidateAssetIds(string metadataAssetId, string dataAssetId)
        {
            if (!IsAssetId(metadataAssetId) || !IsAssetId(dataAssetId) || metadataAssetId == dataAssetId)
                throw new ArgumentException("Distinct native save asset IDs are required.");
        }

        private static (long Start, long End, long Crc)[]? StoredRanges(ZipFile archive,
            Dictionary<string, ZipEntry> entries, long bytes)
        {
            var ranges = new (long Start, long End, long Crc)[entries.Count];
            int index = 0;
            foreach (var entry in entries.Values)
            {
                if ((entry.Flags & (int)GeneralBitFlags.Descriptor) != 0) return null;
                long start = archive.LocateEntry(entry);
                if (start < 0 || start > bytes || entry.Size > bytes - start) return null;
                ranges[index++] = (start, start + entry.Size, entry.Crc);
            }
            Array.Sort(ranges, (left, right) => left.Start.CompareTo(right.Start));
            for (int i = 1; i < ranges.Length; i++)
                if (ranges[i].Start < ranges[i - 1].End) return null;
            return ranges;
        }

        private static string Fingerprint(Stream stream, long bytes, Action? requireRead = null,
            (long Start, long End, long Crc)[]? ranges = null)
        {
            stream.Position = 0;
            using var sha = SHA256.Create();
            var buffer = new byte[(int)Math.Min(64 * 1024, bytes)];
            long position = 0;
            if (ranges != null)
            {
                var crc = new Crc32();
                foreach (var range in ranges)
                {
                    ReadThrough(range.Start);
                    crc.Reset();
                    ReadThrough(range.End, crc);
                    if (crc.Value != range.Crc) throw new InvalidDataException("Native save package integrity check failed.");
                }
            }
            ReadThrough(bytes);
            requireRead?.Invoke();
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return BitConverter.ToString(sha.Hash!).Replace("-", "").ToLowerInvariant();

            void ReadThrough(long end, Crc32? crc = null)
            {
                while (position < end)
                {
                    requireRead?.Invoke();
                    int count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, end - position));
                    if (count == 0) throw new EndOfStreamException("Native save package ended before its recorded length.");
                    sha.TransformBlock(buffer, 0, count, buffer, 0);
                    crc?.Update(new ArraySegment<byte>(buffer, 0, count));
                    position += count;
                }
            }
        }

        private static bool MatchesAssetId(ZipFile archive, Dictionary<string, ZipEntry> entries,
            ZipEntry? asset, string id)
        {
            if (asset == null || asset.Size <= 0 || !entries.TryGetValue(asset.Name + ".cid", out var cid) || cid.Size != 32)
                return false;
            using var identity = archive.GetInputStream(cid);
            var raw = new byte[32];
            int total = 0;
            while (total < raw.Length)
            {
                int read = identity.Read(raw, total, raw.Length - total);
                if (read == 0) throw new InvalidDataException("Truncated native save asset identity.");
                total += read;
            }
            return string.Equals(Encoding.ASCII.GetString(raw), id, StringComparison.Ordinal);
        }

        private static SavePreviewStatus ReadPreview(ZipFile archive, Dictionary<string, ZipEntry> entries, ZipEntry metadata)
        {
            if (metadata.Size > MaximumMetadataBytes) return SavePreviewStatus.Unverified;
            JToken? reference;
            try
            {
                using var source = archive.GetInputStream(metadata);
                using var text = new StreamReader(source, new UTF8Encoding(false, true));
                using var json = new JsonTextReader(text) { MaxDepth = 32, DateParseHandling = DateParseHandling.None };
                var document = JObject.Load(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (json.Read()) return SavePreviewStatus.Unverified;
                var current = document["preview"];
                var legacy = document["previewAsset"];
                if (current != null && legacy != null) return SavePreviewStatus.Unverified;
                reference = current ?? legacy;
            }
            catch (Exception error) when (error is JsonException || error is DecoderFallbackException)
            {
                return SavePreviewStatus.Unverified;
            }
            if (reference?.Type == JTokenType.Null) return SavePreviewStatus.Omitted;
            string? id = reference?.Type == JTokenType.String ? (string?)reference : null;
            if (!IsAssetId(id)) return SavePreviewStatus.Unverified;

            ZipEntry? preview = null;
            foreach (var entry in entries.Values)
            {
                if (!entry.Name.EndsWith(".Texture", StringComparison.OrdinalIgnoreCase) ||
                    !MatchesAssetId(archive, entries, entry, id!)) continue;
                if (preview != null) return SavePreviewStatus.Unverified;
                preview = entry;
            }
            if (preview == null || preview.Size <= 18) return SavePreviewStatus.Unverified;
            using var texture = new BinaryReader(archive.GetInputStream(preview));
            // TextureAsset version 5 writes a 14-byte header, then the encoded body size.
            ushort version = texture.ReadUInt16(), width = texture.ReadUInt16(), height = texture.ReadUInt16();
            ushort depth = texture.ReadUInt16();
            byte mips = texture.ReadByte();
            if (texture.ReadBytes(5).Length != 5) return SavePreviewStatus.Unverified;
            int size = texture.ReadInt32();
            return version == 5 && width > 0 && height > 0 && depth == 1 && mips == 1 && size > 0 && size == preview.Size - 18
                ? SavePreviewStatus.Present : SavePreviewStatus.Unverified;
        }

        private static bool IsAssetId(string? id)
        {
            if (id == null || id.Length != 32 || id == "00000000000000000000000000000000") return false;
            foreach (char value in id)
                if (!(value >= '0' && value <= '9' || value >= 'a' && value <= 'f')) return false;
            return true;
        }
    }
}
