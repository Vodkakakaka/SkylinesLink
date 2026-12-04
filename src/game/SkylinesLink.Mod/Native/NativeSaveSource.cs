using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Colossal;
using Colossal.IO.AssetDatabase;
using Colossal.PSI.Environment;
using Game.Assets;
using Game.SceneFlow;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeSaveSource
    {
        internal static LocalSaveFingerprintCapture? CaptureFingerprint(WorldContextSnapshot scope, LocalSaveFingerprintQuery query)
        {
            if (NativeMenuBindings.ReadyManager(scope) == null) return null;
            var id = new Hash128(query.MetadataAssetId);
            if (!id.isValid || id.ToString() != query.MetadataAssetId || !TryResolveLocal(id, out var metadata, out var descriptor)) return null;
            string path = Path.GetFullPath(descriptor.path);
            string metadataId = query.MetadataAssetId, dataId = metadata.target.saveGameData.id.guid.ToString();
            long maximumBytes = query.MaximumBytes, offset = descriptor.offset, size = descriptor.size;
            return new LocalSaveFingerprintCapture(scope, metadataId, maximumBytes, requireRead =>
            {
                string digest = NativeSavePackage.ReadFingerprint(path, metadataId, dataId, maximumBytes, offset, size,
                    out long length, requireRead);
                return (length, digest);
            });
        }

        internal static bool TryResolveLocal(Hash128 id, out SaveGameMetadata metadata, out AsyncReadDescriptor descriptor,
            bool requireWritable = false)
        {
            metadata = null!;
            descriptor = default;
            var database = AssetDatabase.user;
            if (database?.dataSource is not FileSystemDataSource files || files.isRemoteStorageSource ||
                !database.TryGetAsset(id, out metadata) || !ReferenceEquals(metadata.database, database)) return false;
            var source = metadata.GetMeta();
            var info = metadata.target;
            if (!source.packaged || info == null ||
                requireWritable && (!source.belongsToCurrentUser || info.isReadonly || info.autoSave) ||
                info.saveGameData is not SaveGameData data || !data.isValid ||
                !ReferenceEquals(data.database, database) || data.GetMeta().package != source.package ||
                !database.TryGetAsset(source.package, out PackageAsset package) || !ReferenceEquals(package.database, database)) return false;
            var packageFile = package.GetAsyncReadDescriptor();
            descriptor = data.GetAsyncReadDescriptor();
            if (packageFile == AsyncReadDescriptor.Invalid || packageFile.packaged || packageFile.offset != 0 ||
                descriptor == AsyncReadDescriptor.Invalid || descriptor.offset <= 0 || descriptor.size <= 0) return false;
            string root = Path.GetFullPath(files.rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string path = Path.GetFullPath(packageFile.path);
            var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return path.StartsWith(root + Path.DirectorySeparatorChar, comparison) &&
                string.Equals(path, Path.GetFullPath(descriptor.path), comparison);
        }

        internal static string? CloudStorage(SaveGameMetadata metadata)
        {
            var source = metadata.database?.dataSource;
            return source?.isRemoteStorageSource == true && source.remoteStorageSourceName is { Length: > 0 and <= 122 } name
                ? name : null;
        }

        internal static bool TryResolveCloud(Hash128 id, string storage, out SaveGameMetadata metadata)
        {
            metadata = null!;
            var registry = AssetDatabase.global;
            if (registry == null) return false;
            ILocalAssetDatabase? database = null;
            foreach (var entry in registry.GetAvailableRemoteStorages())
            {
                if (entry.name != storage || entry.db?.dataSource?.isRemoteStorageSource != true) continue;
                if (database != null) return false;
                database = entry.db;
            }
            return database != null && database.TryGetAsset(id, out metadata) &&
                ReferenceEquals(metadata.database, database) && CloudStorage(metadata) == storage;
        }

        internal static (SaveGameMetadata Metadata, SaveInfo Info, AsyncReadDescriptor Descriptor)? SelectReference(
            GameManager manager, Hash128 id, string candidateVersion)
        {
            var saves = MenuSaves(manager);
            if (saves == null) return null;
            (SaveGameMetadata, SaveInfo, AsyncReadDescriptor)? match = null;
            foreach (var row in saves)
            {
                if (row?.metaData is not { } metadata || metadata.id.guid != id || !row.isReadonly ||
                    metadata.database is not { } database) continue;
                if (!database.TryGetAsset(id, out SaveGameMetadata current) || !ReferenceEquals(metadata, current)) continue;
                if (ObserveInfo(current) is not { } info || ProviderId(current, info) != LoadTarget.ReferenceProviderId ||
                    CandidateVersion(current, info, out var descriptor, requireDisplayedVersion: true) != candidateVersion) continue;

                if (match.HasValue) return null;
                match = (current, info, descriptor);
            }
            return match;
        }

        internal static List<SaveInfo>? MenuSaves(GameManager manager) =>
            NativeMenuBindings.Find<List<SaveInfo>>(manager, "saves")?.value;

        internal static string? ProviderId(SaveGameMetadata metadata, SaveInfo info)
        {
            if (CloudStorage(metadata) is { } cloud) return LoadTarget.CloudProviderId(cloud);
            var database = metadata.database;
            var source = database?.dataSource;
            if (source == null || source.isRemoteStorageSource) return null;
            if (ReferenceEquals(database, AssetDatabase.user)) return source is FileSystemDataSource ? "local" : null;
            return info.isReadonly ? LoadTarget.ReferenceProviderId : null;
        }

        internal static SaveInfo? ObserveInfo(SaveGameMetadata metadata)
        {
            if (metadata.database?.dataSource?.isRemoteStorageSource != true || metadata.state == LoadState.Full)
                return metadata.target;

            // The stock loader unloads metadata after resolving its data asset.
            // The native menu may still hold that exact SaveInfo. Cold remote
            // metadata would read the entire backing package, even for this lookup.
            var manager = GameManager.instance;
            var saves = manager == null ? null : MenuSaves(manager);
            if (saves == null) return null;
            foreach (var save in saves)
                if (ReferenceEquals(save?.metaData, metadata)) return save;
            return null;
        }

        internal static bool CanContinue(SaveGameMetadata metadata, SaveInfo info) =>
            metadata.isValid && !info.isReadonly && info.saveGameData?.isValid == true;

        internal static (bool Matched, Guid? Session, string? ProviderId) DescribeLoadedSave(Hash128 id, AsyncReadDescriptor observed)
        {
            var registry = AssetDatabase.global;
            if (registry == null) return default;
            bool matched = false;
            Guid? session = null;
            string? provider = null;
            foreach (var database in registry.databases)
            {
                if (!database.TryGetAsset(id, out SaveGameMetadata metadata) ||
                    !ReferenceEquals(metadata.database, database) || ObserveInfo(metadata) is not { saveGameData: { } data } info ||
                    !ReferenceEquals(data.database, database)) continue;
                var descriptor = ObserveReadDescriptor(data);
                if (descriptor == AsyncReadDescriptor.Invalid || !descriptor.Equals(observed) || descriptor.packaged != observed.packaged) continue;
                string? foundProvider = ProviderId(metadata, info);
                if (!matched)
                {
                    matched = true;
                    session = info.sessionGuid;
                    provider = foundProvider;
                }
                else
                {
                    if (session != info.sessionGuid) session = null;
                    if (provider != foundProvider) provider = null;
                }
            }
            return (matched, session, provider);
        }

        internal static string? CandidateVersion(SaveGameMetadata metadata, SaveInfo info, out AsyncReadDescriptor descriptor,
            bool requireDisplayedVersion = false)
        {
            descriptor = AsyncReadDescriptor.Invalid;
            if (!metadata.id.guid.isValid ||
                info.saveGameData is not SaveGameData data || !data.isValid || !data.id.guid.isValid ||
                !ReferenceEquals(data.database, metadata.database)) return null;
            descriptor = ObserveReadDescriptor(data);
            if (descriptor == AsyncReadDescriptor.Invalid) return null;
            var source = metadata.database?.dataSource;
            string? storage = source?.remoteStorageSourceName;
            var current = metadata.GetMeta();
            bool remote = source?.isRemoteStorageSource == true;
            bool reference = !remote && info.isReadonly && !ReferenceEquals(metadata.database, AssetDatabase.user);
            if (reference && (!metadata.isValid || !current.packaged || data.GetMeta().package != current.package)) return null;
            // The menu facts come from the native snapshot. A newer backing entry
            // cannot lend its version to an older visible row during synchronization.
            if (remote && !current.persistent || (remote || reference) && requireDisplayedVersion &&
                (info.lastModified == default || current.lastWriteTime == default ||
                    info.lastModified.ToUniversalTime() != current.lastWriteTime.ToUniversalTime())) return null;
            // This token identifies the observed candidate. The exact package fingerprint remains separate.
            var identity = FormattableString.Invariant(
                $"{metadata.id.guid}/{current.package}/{data.id.guid}/{info.sessionGuid:N}/{info.lastModified.ToBinary()}/{info.autoSave}/{info.isReadonly}/{descriptor.offset}/{descriptor.size}/{descriptor.packaged}/{source?.isRemoteStorageSource}/{storage?.Length ?? -1}/{storage}/{descriptor.name?.Length ?? -1}/{descriptor.name}/{descriptor.path}");
            if (source is FileSystemDataSource && !remote)
            {
                var revised = WithLocalFileRevision(identity, current.persistent, current.creationTime, current.lastWriteTime);
                if (revised == null) return null;
                identity = revised;
            }
            else if (remote || reference)
                identity = current.lastWriteTime.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + identity;
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "").ToLowerInvariant();
        }

        private static string? WithLocalFileRevision(string identity, bool present, DateTime creationTime, DateTime lastWriteTime)
        {
            // The SDK reads the backing file timestamps even when SaveInfo is cached.
            // A recent save's displayed time may be the earlier serialization time.
            if (!present || lastWriteTime == default) return null;
            long created = creationTime == default ? 0 : creationTime.ToUniversalTime().Ticks;
            return FormattableString.Invariant($"file/{created}/{lastWriteTime.ToUniversalTime().Ticks}/{identity}");
        }

        private static AsyncReadDescriptor ObserveReadDescriptor(SaveGameData data)
        {
            var provider = data.database?.dataSource;
            if (provider is FileSystemDataSource { isRemoteStorageSource: false }) return data.GetAsyncReadDescriptor();
            if (provider is not SteamCloudDataSource) return AsyncReadDescriptor.Invalid;

            // Steam's descriptor getter copies the whole save to one shared file.
            // Use the public entry metadata to check the descriptor the native load produces.
            var entry = data.GetMeta();
            string tempDirectory = EnvPath.kTempDataPath;
            return entry.persistent && !string.IsNullOrEmpty(entry.fileName) && entry.size >= 0 && !string.IsNullOrEmpty(tempDirectory)
                ? new AsyncReadDescriptor(entry.fileName, tempDirectory + "/CloudSaveTemp", 0, entry.size, packaged: false)
                : AsyncReadDescriptor.Invalid;
        }
    }
}
