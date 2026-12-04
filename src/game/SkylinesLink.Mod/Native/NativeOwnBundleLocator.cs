using System;
using Colossal.Core;
using Colossal.IO.AssetDatabase;
using Game.Modding;
using Game.SceneFlow;
using SkylinesLink.Infrastructure.Installation;
using SkylinesLink.Mod.Runtime;

namespace SkylinesLink.Mod.Native
{
    /// <summary>从真实 Mod 实例捕获自身资产来源；后台只接收普通值。</summary>
    internal static class NativeOwnBundleLocator
    {
        internal static ModBundleOrigin? Capture(IMod mod, out LoadedModSource source, out bool duplicate)
        {
            source = LoadedModSource.Unknown;
            duplicate = false;
            if (!MainThreadDispatcher.isMainThread)
                throw new InvalidOperationException("OWN_BUNDLE_MAIN_THREAD_REQUIRED");
            if (mod == null) throw new InvalidOperationException("OWN_BUNDLE_SOURCE_UNAVAILABLE");
            try
            {
                var game = GameManager.instance;
                var manager = game?.modManager;
                if (manager == null)
                    throw new InvalidOperationException("OWN_BUNDLE_SOURCE_UNAVAILABLE");
                var assembly = mod.GetType().Assembly;
                string name = assembly.GetName().Name ?? throw new InvalidOperationException("OWN_BUNDLE_SOURCE_UNAVAILABLE");
                ExecutableAsset? asset = null, firstCopy = null;
                bool multiple = false;
                // RegisterMods populates the registry before ModInfo invokes OnLoad.
                // The other registered copy may never acquire an IMod instance.
                foreach (var info in manager)
                {
                    var candidate = info?.asset;
                    if (candidate == null || !candidate.isMod || !string.Equals(candidate.name, name, StringComparison.Ordinal))
                        continue;
                    var instances = info!.instances;
                    if (ReferenceEquals(candidate.assembly, assembly))
                        foreach (var instance in instances)
                            if (ReferenceEquals(instance, mod)) { asset = candidate; break; }

                    if (multiple || ReferenceEquals(firstCopy, candidate)) continue;
                    // Reinitialization retains old registry rows. Keep a candidate
                    // only while present in its own database or still instantiated.
                    if (instances.Count == 0)
                    {
                        var database = candidate.database;
                        if (database == null || !database.TryGetAsset(candidate.id.guid, out ExecutableAsset current) ||
                            !ReferenceEquals(candidate, current))
                            continue;
                    }
                    if (firstCopy == null) firstCopy = candidate;
                    else multiple = true;
                }
                if (asset == null || !ReferenceEquals(game, GameManager.instance) || !ReferenceEquals(manager, game!.modManager))
                    throw new InvalidOperationException("OWN_BUNDLE_SOURCE_UNAVAILABLE");

                LoadedModSource observed;
                try
                {
                    observed = asset.database switch
                    {
                        AssetDatabase<ParadoxMods> => LoadedModSource.ParadoxMods,
                        AssetDatabase<User> => LoadedModSource.Local,
                        _ => LoadedModSource.Unknown
                    };
                }
                catch (Exception) { observed = LoadedModSource.Unknown; }

                // A packaged path remains an origin fact, never an executable
                // location. The Core verifier decides supported layouts later.
                source = observed;
                if (multiple)
                {
                    duplicate = true;
                    return null;
                }
                var meta = asset.GetMeta();
                Guid moduleId = assembly.ManifestModule.ModuleVersionId;
                if (!ReferenceEquals(game, GameManager.instance) || !ReferenceEquals(manager, game!.modManager) ||
                    !ReferenceEquals(asset.assembly, assembly))
                {
                    source = LoadedModSource.Unknown;
                    throw new InvalidOperationException("OWN_BUNDLE_SOURCE_UNAVAILABLE");
                }
                if (string.IsNullOrWhiteSpace(meta.path) || moduleId == Guid.Empty)
                    throw new InvalidOperationException("OWN_BUNDLE_SOURCE_UNAVAILABLE");
                return new ModBundleOrigin(meta.path, meta.packaged, moduleId);
            }
            catch (Exception)
            {
                // SDK metadata failures can include paths; expose only a fixed
                // category, with no native exception or URI retained as inner data.
                throw new InvalidOperationException("OWN_BUNDLE_SOURCE_UNAVAILABLE");
            }
        }
    }
}
