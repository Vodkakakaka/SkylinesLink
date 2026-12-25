using System;
using System.Collections.Generic;
using System.Globalization;
using Colossal.IO.AssetDatabase;
using Game.Assets;
using Game.Prefabs;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;
using SkylinesLink.Shared.Tasks;
using Unity.Entities;
using Row = SkylinesLink.Contracts.ReferenceSaveResultReferenceEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeReferenceSave
    {
        internal static ReferenceSaveCapture? Capture(WorldContextSnapshot scope, ReferenceSaveQuery query,
            World world, out string failure)
        {
            failure = "SCOPE_CHANGED";
            if (scope.InstanceId != query.Scope.InstanceId || query.Scope.GameState != scope.State ||
                query.Scope.Generation != scope.Generation.ToString(CultureInfo.InvariantCulture)) return null;
            failure = "SOURCE_UNAVAILABLE";
            var manager = NativeMenuBindings.ReadyManager(scope);
            if (manager == null || NativeSaveSource.MenuSaves(manager) is not { } saves) return null;
            failure = "REFERENCE_NOT_FOUND";
            SaveInfo? match = null;
            foreach (var candidate in saves)
            {
                if (candidate?.metaData is not { } metadata || !metadata.id.guid.isValid ||
                    metadata.id.guid.ToString() != query.MetadataAssetId) continue;
                if (match != null) { failure = "AMBIGUOUS_REFERENCE"; return null; }
                match = candidate;
            }
            if (match == null || !match.isReadonly ||
                NativeSaveSource.ProviderId(match.metaData, match) != LoadTarget.ReferenceProviderId) return null;
            failure = "REFERENCE_CHANGED";
            if (NativeSaveSource.CandidateVersion(match.metaData, match, out _, requireDisplayedVersion: true) != query.CandidateVersion)
                return null;
            var content = match.contentPrerequisites ?? Array.Empty<string>();
            var mods = match.modsEnabled ?? Array.Empty<string>();
            var total = (long)content.Length + mods.Length;
            if (total > int.MaxValue) { failure = "WORK_LIMIT"; return null; }
            if (query.Offset != 0 && query.Offset >= total) { failure = "PAGE_OUT_OF_RANGE"; return null; }
            int start = (int)query.Offset, end = (int)Math.Min(total, query.Offset + 12);
            string? sourceId = match.metaData.GetMeta().platformID;
            var result = new ReferenceSaveResultReference {
                Kind = "reference", Scope = new() { InstanceId = scope.InstanceId,
                    Generation = query.Scope.Generation, GameState = scope.State },
                SourceModId = NativeActiveMods.IsId(sourceId) ? sourceId : null,
                MetadataAssetId = query.MetadataAssetId, CandidateVersion = query.CandidateVersion,
                CityId = NativePlaythroughIdentity.FromSession(match.sessionGuid), Locked = match.locked,
                ContentCount = content.Length, RecordedModCount = mods.Length, Offset = start,
                NextOffset = end < total ? end : (long?)null, Entries = new List<Row>(end - start),
            };
            if (start < content.Length)
            {
                var available = world.GetExistingSystemManaged<PrefabSystem>()?.GetAvailablePrerequisitesNames();
                for (int i = start; i < Math.Min(end, content.Length); i++)
                {
                    var name = SafeName(content[i]);
                    result.Entries.Add(new Row {
                        Kind = "content", Name = name, Status = name == null || available == null ? "unknown" :
                            Array.IndexOf(available, name) >= 0 ? "available" : "unavailable",
                    });
                }
            }
            if (end > content.Length)
            {
                var active = manager.modManager;
                var current = active is { isInitialized: true } ? Loaded(active) : null;
                for (int i = Math.Max(start, content.Length); i < end; i++)
                    result.Entries.Add(Compare(mods[i - content.Length], current));
            }
            return new ReferenceSaveCapture(scope, result);
        }

        private static string? SafeName(string? value) =>
            value == null || value.Length > 256 || value.Contains("/") || value.Contains("\\")
                ? null : NativeTextFact.Read(() => value, 128).Value;

        // CityConfigurationSystem accumulates managed full names and UI module names across saves.
        // Compare the two parts as data. Never ask the loader to resolve a name from a save.
        private static (string? Name, string? Version) Parse(string? recorded)
        {
            if (string.IsNullOrEmpty(recorded) || recorded!.Length > 512) return (null, null);
            const string separator = ", Version=";
            int split = recorded.IndexOf(separator, StringComparison.Ordinal);
            if (split < 0) return (SafeName(recorded), null);
            int start = split + separator.Length;
            int end = recorded.IndexOf(',', start);
            var text = end < 0 ? recorded.Substring(start) : recorded.Substring(start, end - start);
            if (text.Length > 32 || !Version.TryParse(text, out _)) return (null, null);
            return (SafeName(recorded.Substring(0, split)), text);
        }

        private static Dictionary<(string Name, bool Versioned), (string? Mod, string? Version)?> Loaded(Game.Modding.ModManager manager)
        {
            var current = new Dictionary<(string Name, bool Versioned), (string? Mod, string? Version)?>();
            void Add(string? name, string? version, string? id)
            {
                if (name == null) return;
                // An enabled UI asset often shares the assembly name, but has no assembly version.
                var key = (name, version != null);
                current[key] = current.ContainsKey(key) ? null : (NativeActiveMods.IsId(id) ? id : null, version);
            }
            foreach (var info in manager)
            {
                if (info?.asset == null || !info.isLoaded || info.loadError != null) continue;
                var (name, version) = Parse(info.name);
                Add(name, version, info.asset.GetMeta().platformID);
            }
            foreach (var ui in AssetDatabase.global.GetAssets<UIModuleAsset>())
                Add(SafeName(ui.name), null, ui.GetMeta().platformID);
            return current;
        }

        private static Row Compare(string? recorded, Dictionary<(string Name, bool Versioned), (string? Mod, string? Version)?>? current)
        {
            var (name, version) = Parse(recorded);
            var row = new Row { Kind = "recordedMod", Name = name, Version = version, Status = "unknown" };
            if (name == null || current == null) return row;
            if (!current.TryGetValue((name, version != null), out var entry)) row.Status = "notLoaded";
            else if (entry == null) row.Status = "ambiguous";
            else
            {
                row.ActiveModId = entry.Value.Mod;
                row.ActiveVersion = entry.Value.Version;
                row.Status = version == null || row.ActiveVersion == null ? "nameMatch" :
                    version == row.ActiveVersion ? "exact" : "versionChanged";
            }
            return row;
        }
    }
}
