using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Colossal.IO.AssetDatabase;
using Game.SceneFlow;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Package = Colossal.PSI.Common.Mod;
using Entry = SkylinesLink.Contracts.ActiveModsResultActiveModsEntriesItem;
using LoadedAssembly = SkylinesLink.Contracts.ActiveModsResultActiveModsEntriesItemAssembliesItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeActiveMods
    {
        internal static ParadoxModsDataSource? ActiveSource(out string failure)
        {
            failure = "SOURCE_UNAVAILABLE";
            var database = AssetDatabase.global;
            if (database == null) return null;

            ParadoxModsDataSource? source = null;
            foreach (var db in database.databases)
                if (db is ILocalAssetDatabase local && local.dataSource is ParadoxModsDataSource mods)
                {
                    if (source != null && !ReferenceEquals(source, mods)) { failure = "AMBIGUOUS_PLAYSET"; return null; }
                    source = mods;
                }
            return source;
        }

        internal static ActiveModsResult Capture(EntityReadQuery query)
        {
            var manager = GameManager.instance?.modManager;
            var source = ActiveSource(out var failure);
            if (source == null || manager == null) return Unavailable(failure);

            var active = source.GetActiveMods();
            if (active.Count > 4096) return Unavailable("WORK_LIMIT");
            var packages = new List<Package>(active);
            packages.Sort((a, b) => string.CompareOrdinal(a.id, b.id));
            var membership = new StringBuilder();
            string? previous = null;
            foreach (var package in packages)
            {
                if (!IsId(package.id) || package.id == previous) return Unavailable("AMBIGUOUS_MOD_ID");
                previous = package.id;
                membership.Append(package.id).Append('/').Append(package.version).Append('\n');
            }
            int offset = query.PageOffset;
            string revision = NativePlacementAssets.ScopedMembership(query.InstanceId, query.Generation, membership.ToString());
            if (query.PageRevision != null && query.PageRevision != revision) return Unavailable("PLAYSET_CHANGED");
            if (offset > packages.Count) return Unavailable("PAGE_OUT_OF_RANGE");
            int end = Math.Min(offset + 6, packages.Count);
            var entries = new List<Entry>(end - offset);
            for (int i = offset; i < end; ++i)
            {
                Package package = packages[i];
                entries.Add(new Entry {
                    Slot = i, ModId = package.id, Name = NativeTextFact.Read(() => package.displayName, 128).Value,
                    Revision = NativeTextFact.Read(() => package.version, 32).Value,
                    Version = NativeTextFact.Read(() => package.userModVersion, 64).Value,
                    Assemblies = new List<LoadedAssembly>(),
                });
            }
            // An active content pack need not have a managed assembly. Ignore shared dependencies and markers.
            foreach (var info in manager)
            {
                if (info?.asset == null || !info.asset.isMod || info.asset.database?.dataSource != source) continue;
                string id = info.asset.GetMeta().platformID;
                var entry = entries.Find(row => row.ModId == id);
                if (entry == null || info.asset.assembly == null) continue;
                if (entry.Assemblies.Count == 4) { entry.MoreAssemblies = true; continue; }
                var assembly = info.asset.assembly.GetName();
                string? name = NativeTextFact.Read(() => assembly.Name, 96).Value;
                if (name == null) { entry.MoreAssemblies = true; continue; }
                entry.Assemblies.Add(new LoadedAssembly {
                    Name = name, Version = assembly.Version?.ToString(),
                    Instances = info.instances?.Count ?? 0, LoadError = info.loadError != null,
                });
            }
            return new ActiveModsResultActiveMods {
                Kind = "activeMods", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                Initialized = manager.isInitialized, RestartRequired = manager.restartRequired,
                Offset = offset, Scanned = entries.Count, TotalSlots = packages.Count, Entries = entries,
                Next = end < packages.Count ? new() { Offset = end, Membership = revision } : null,
            };
        }

        // Only resolve a single already running instance. Neither Assembly.Load nor activating an optional system
        // belongs on a query path. Callers supply constants for the tested provider and assembly identity.
        internal static Assembly? Loaded(string modId, string name, string version, string moduleId)
        {
            var manager = GameManager.instance?.modManager;
            if (manager == null || !manager.isInitialized) return null;
            Assembly? match = null;
            foreach (var info in manager)
            {
                if (info?.asset == null || info.instances?.Count != 1 || info.loadError != null ||
                    info.asset.assembly is not Assembly assembly || assembly.GetName() is not { } identity ||
                    identity.Name != name) continue;
                if (match != null || identity.Version?.ToString() != version ||
                    assembly.ManifestModule.ModuleVersionId.ToString("N") != moduleId ||
                    info.asset.database?.dataSource is not ParadoxModsDataSource source ||
                    info.asset.GetMeta().platformID != modId || !source.ContainsActiveMod(modId)) return null;
                match = assembly;
            }
            return match;
        }

        internal static bool IsId(string? value)
        {
            if (string.IsNullOrEmpty(value) || value!.Length > 16) return false;
            foreach (char c in value)
                if (c < '0' || c > '9') return false;
            return true;
        }

        internal static ActiveModsResult Unavailable(string reason) =>
            new ActiveModsResultUnavailable { Kind = "unavailable", Reason = reason };
    }
}
