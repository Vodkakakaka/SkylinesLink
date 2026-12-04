using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Assets;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeSaveList
    {
        // Reserve room for the MCP envelope. A control character can use 13
        // bytes across the structured result and the escaped JSON text copy.
        private const int PageBytes = 56 * 1024, RowFixedBytes = 900, EscapedCodeUnitBytes = 13;
        private readonly NativeMenuListVersion<SaveInfo> versions = new NativeMenuListVersion<SaveInfo>();

        internal SaveListCapture? Capture(WorldContextSnapshot scope, SaveListQuery query, out string failure)
        {
            var cursor = query.Cursor;
            if (cursor != null && (cursor.InstanceId != scope.InstanceId || cursor.Generation != scope.Generation.ToString(CultureInfo.InvariantCulture)))
            {
                failure = "SCOPE_CHANGED";
                return null;
            }
            failure = "SOURCE_UNAVAILABLE";
            var manager = NativeMenuBindings.ReadyManager(scope);
            if (manager == null) return null;
            var saves = NativeSaveSource.MenuSaves(manager);
            if (saves == null) return null;
            string version = versions.Read(saves);
            if (cursor != null && cursor.ListVersion != version)
            {
                failure = "LIST_CHANGED";
                return null;
            }

            int start = (int)(cursor?.Offset ?? 0);
            int end = (int)Math.Min(saves.Count, start + query.Limit);
            var entries = new List<SaveListResultV4PageEntriesItem>(Math.Max(0, end - start));
            int projectedBytes = 0;
            for (int index = start; index < end; index++)
            {
                var save = saves[index];
                var metadata = save?.metaData;
                if (save == null || metadata == null || !metadata.id.guid.isValid) continue;
                var provider = NativeSaveSource.ProviderId(metadata, save);
                if (provider == null) continue;
                string? cloud = NativeSaveSource.CloudStorage(metadata);
                string? displayName = NativeMenuBindings.DisplayText(save.displayName);
                string? cityName = NativeMenuBindings.DisplayText(save.cityName);
                int rowBytes = RowFixedBytes + EscapedCodeUnitBytes * ((displayName?.Length ?? 0) + (cityName?.Length ?? 0) + (cloud?.Length ?? 0));
                if (projectedBytes + rowBytes > PageBytes)
                {
                    end = index;
                    break;
                }
                projectedBytes += rowBytes;
                bool reference = provider == LoadTarget.ReferenceProviderId;
                string? candidate = null;
                if (cloud != null || reference)
                {
                    try { candidate = NativeSaveSource.CandidateVersion(metadata, save, out _, requireDisplayedVersion: true); }
                    catch (Exception) { /* Keep the visible save even if its optional version is unavailable. */ }
                }
                entries.Add(new SaveListResultV4PageEntriesItem
                {
                    MetadataAssetId = metadata.id.guid.ToString(), CityId = NativePlaythroughIdentity.FromSession(save.sessionGuid),
                    DisplayName = displayName, CityName = cityName,
                    AutoSave = save.autoSave, ReadOnly = save.isReadonly, CloudStorage = cloud,
                    CloudCandidateVersion = cloud != null ? candidate : null,
                    ReferenceCandidateVersion = reference ? new Optional<string?>(candidate) : default,
                    LastModified = NativeMenuBindings.FormatSaveModifiedTime(save.lastModified)
                });
            }
            return new SaveListCapture(scope, version, start, end < saves.Count ? end : (long?)null, entries);
        }
    }
}
