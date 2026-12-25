using System;
using System.Collections.Generic;
using Colossal.PSI.Common;
using Colossal.PSI.Environment;
using Game.Prefabs;
using Game.SceneFlow;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using SkylinesLink.Infrastructure.Runtime;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeModPackage
    {
        internal static Func<CatalogResult> Capture(World world, ModPackageIndex index, ModScope scope,
            CatalogQueryTopicPackage query)
        {
            var manager = GameManager.instance?.modManager;
            var source = NativeActiveMods.ActiveSource(out var failure);
            if (source == null || manager == null) throw new ModUnavailable(failure);
            var packages = source.GetActiveMods();
            if (packages.Count > 4096) throw new ModUnavailable("WORK_LIMIT");

            var result = new CatalogResultPackage {
                Kind = "package", Scope = scope, ModId = query.ModId, Issues = new(), Entries = new(),
                GameVersion = global::Game.Version.current.fullVersion, RestartRequired = manager.restartRequired,
            };
            // A package with no managed entry (e.g. a map) has no assembly load state.
            var active = new Dictionary<string, bool?>();
            foreach (var package in packages)
            {
                if (!NativeActiveMods.IsId(package.id) || active.ContainsKey(package.id))
                    throw new ModUnavailable("AMBIGUOUS_MOD_ID");
                active.Add(package.id, null);
                if (package.id == query.ModId)
                    result.PackageRevision = NativeTextFact.Read(() => package.version, 32).Value;
            }
            if (!active.ContainsKey(query.ModId)) throw new ModUnavailable("MOD_NOT_ACTIVE");
            foreach (var info in manager)
            {
                if (info?.asset == null || !info.asset.isMod || info.asset.database?.dataSource != source) continue;
                var id = info.asset.GetMeta().platformID;
                if (id == null || !active.TryGetValue(id, out var loaded)) continue;
                active[id] = loaded != false && info.isLoaded && info.loadError == null && info.instances?.Count > 0;
                if (id != query.ModId) continue;
                result.Managed = true;
                result.LoadError |= info.loadError != null;
            }
            var content = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (world.GetExistingSystemManaged<PrefabSystem>()?.GetAvailablePrerequisitesNames() is { } available)
            {
                foreach (var dlc in DlcHelper.GetDlcNames()) content[dlc.Value] = false;
                foreach (var field in typeof(global::Game.Dlc.Dlc).GetFields())
                    if (field.FieldType == typeof(DlcId)) content[field.Name] = false;
                foreach (var name in available) if (!string.IsNullOrEmpty(name)) content[name] = true;
            }
            var root = EnvPath.kUserDataPath;
            var page = query.Page;
            return () =>
            {
                index.Read(root, result, active, content);
                result.Total = result.Entries.Count;
                // Include resolved dependencies and load state in the cursor, even
                // when only an off-page relation changed since the previous read.
                int revision = Revision(new[] { JObject.FromObject(result, JsonSerializer.Create()).ToString(Formatting.None) });
                try
                {
                    var window = new Window(page, revision, result.Entries.Count);
                    result.Offset = window.Offset;
                    result.Next = window.Next;
                    result.Revision = revision;
                    result.Entries = result.Entries.GetRange(window.Offset, window.End - window.Offset);
                    return result;
                }
                catch (ModUnavailable error)
                {
                    return new CatalogResultUnavailable { Kind = "unavailable", Reason = error.Message };
                }
            };
        }
    }
}
