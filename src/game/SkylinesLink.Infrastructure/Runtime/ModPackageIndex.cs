using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkylinesLink.Contracts;
using Row = SkylinesLink.Contracts.CatalogResultPackageEntriesItem;

namespace SkylinesLink.Infrastructure.Runtime
{
    // Only called by the deferred read worker. Keep the parsed fields needed by
    // this report, never the source documents, user identifiers or free-form notes.
    public sealed class ModPackageIndex
    {
        private sealed class Item
        {
            internal CatalogResultPackageMetadata? Metadata;
            internal CatalogResultPackageSkyve? Skyve;
            internal readonly List<Row> Rows = new();
        }

        private sealed class Playset
        {
            internal readonly Dictionary<string, (int Order, bool Enabled)> Members = new();
            internal readonly HashSet<string> Enabled = new();
        }

        private readonly Source<Playset> playset = new("PLAYSET", ".cache", "Mods", "playset_config.json", Playsets);
        private readonly Source<Dictionary<string, Item?>> mods = new("PDX", ".cache", "Mods", "pdx_mods_cache.json", Packages);
        private readonly Source<Dictionary<string, Item?>> skyve = new("SKYVE", "ModsData", "Skyve", "CompatibilityDataCache.json", Reviews);

        public void Read(string root, CatalogResultPackage result, IReadOnlyDictionary<string, bool?> active,
            IReadOnlyDictionary<string, bool> content)
        {
            var issues = result.Issues;
            if (playset.Read(root, issues, out var time) is { } set)
            {
                var listed = set.Members.TryGetValue(result.ModId, out var member);
                result.Playset = new CatalogResultPackagePlayset {
                    UpdatedUtc = time, Order = listed ? member.Order : null, Enabled = listed ? member.Enabled : null,
                    MatchesActive = set.Enabled.SetEquals(active.Keys),
                };
            }

            if (mods.Read(root, issues, out time) is { } packages)
            {
                if (!packages.TryGetValue(result.ModId + "/" + result.PackageRevision, out var item))
                    issues.Add("PDX_REVISION_NOT_FOUND");
                else if (item == null) issues.Add("PDX_REVISION_AMBIGUOUS");
                else
                {
                    result.Metadata = item.Metadata;
                    AddRows(item);
                }
            }

            if (skyve.Read(root, issues, out time) is { } reviews)
            {
                if (!reviews.TryGetValue(result.ModId, out var item))
                    result.Skyve = new CatalogResultPackageSkyve { Listed = false, UpdatedUtc = time };
                else if (item == null) issues.Add("SKYVE_PACKAGE_AMBIGUOUS");
                else
                {
                    result.Skyve = item.Skyve;
                    AddRows(item);
                }
            }

            void AddRows(Item item)
            {
                foreach (var row in item.Rows)
                {
                    bool? enabled = null, loaded = null;
                    if (row.ModId != null) enabled = active.TryGetValue(row.ModId, out loaded);
                    else if (row.Relation == "RequiredDlc" && row.Name != null &&
                        content.TryGetValue(row.Name.Replace(" ", ""), out var available)) enabled = available;
                    result.Entries.Add(new Row {
                        Source = row.Source, Relation = row.Relation, Name = row.Name, ModId = row.ModId,
                        Action = row.Action, Active = enabled, Loaded = loaded,
                    });
                }
            }
        }

        private static JArray ArrayOf(JToken item, string field) => item[field] as JArray ?? throw new InvalidDataException();

        private static string? Text(JToken? token, int limit = 128) =>
            token?.Type == JTokenType.String && token.Value<string>() is string s && s.Length <= limit &&
            !string.IsNullOrWhiteSpace(s) && !s.Any(char.IsControl) ? s : null;

        private static string? Id(JToken? value) => Text(value, 16) is string id && id.All(c => c >= '0' && c <= '9') ? id : null;

        private static int Number(JToken? value) =>
            value?.Type == JTokenType.Integer && (int)value >= 0 ? (int)value : throw new InvalidDataException();

        private static Playset Playsets(JObject doc, string time)
        {
            if (Number(doc["configVersion"]) != 1 || Text(doc["activePlaysetId"]) is not string id)
                throw new InvalidDataException();
            var current = ArrayOf(doc, "playsets").Single(p => Text(p["id"]) == id);
            var set = new Playset();
            int order = 0;
            foreach (var entry in ArrayOf(current, "mods"))
            {
                if (Text(entry["source"]) == "pdx_mods")
                {
                    if (Id(entry["sourceId"]) is not string key || entry["isEnabled"]?.Type != JTokenType.Boolean)
                        throw new InvalidDataException();
                    bool enabled = (bool)entry["isEnabled"]!;
                    set.Members.Add(key, (order, enabled));
                    if (enabled) set.Enabled.Add(key);
                }
                order++;
            }
            return set;
        }

        private static Dictionary<string, Item?> Packages(JObject doc, string time)
        {
            if (Number(doc["configVersion"]) != 1) throw new InvalidDataException();
            var result = new Dictionary<string, Item?>();
            foreach (var record in ArrayOf(doc, "items"))
            {
                if (Text(record["source"]) != "pdx_mods" || Id(record["id"]) is not string id ||
                    Text(record["version"], 32) is not string revision) continue;
                string key = id + "/" + revision;
                var item = new Item {
                    Metadata = new CatalogResultPackageMetadata {
                        UpdatedUtc = time, RequiredGameVersion = Text(record["requiredGameVersion"]),
                    },
                };
                foreach (var dep in ArrayOf(record, "dependencies"))
                {
                    var dlc = Text(dep["type"]) == "DLC";
                    var mod = Text(dep["type"]) == "MOD";
                    item.Rows.Add(new Row {
                        Source = "paradox", Relation = dlc ? "RequiredDlc" : mod ? "RequiredPackages" : "Unknown",
                        ModId = mod ? Id(dep["id"]) : null, Name = Text(dep["displayName"]),
                    });
                }
                result[key] = result.ContainsKey(key) ? null : item;
            }
            return result;
        }

        // Skyve's offline cache stores numeric values, not localized labels.
        private enum Stability
        {
            NotReviewed, Stable, NotEnoughInformation, HasIssues, Broken, BrokenFromPatch,
            StableNoNewFeatures, StableNoFutureUpdates, HasIssuesNoFutureUpdates, BreaksOnPatch,
            BrokenFromNewVersion, NumerousReports, Obsolete, CautionWhenUsing,
            AuthorMalicious = 91, BrokenFromNewVersionSafe, BrokenFromPatchUpdated, AssetIncompatible,
            BrokenFromPatchSafe, AuthorRetired, Local, AssetNotReviewed, Incompatible, ReviewRequest,
        }
        private enum Effect { Unknown, None, AssetsRemain, EffectsLinger, RequiresManualAction, BreaksSave, HarmlessBut }
        private enum Status
        {
            None, Deprecated, Reupload, CausesIssues, SavesCantLoadWithoutIt, TestVersion, DependencyMod,
            SourceCodeNotAvailable, MusicCanBeCopyrighted, IncompleteDescription, SourceAvailable, StandardMod,
            MissingDlc = 1000, Succeeded, AutoDeprecated,
        }
        private enum Interaction
        {
            None, Successor, Alternative, SameFunctionality, IncompatibleWith, RequirementAlternative, CausesIssuesWith,
            RequiredPackages, OptionalPackages, LoadAfter, SucceededBy = 1000, Identical, RequiredItem = 9999,
        }
        private enum Recommendation
        {
            NoAction, RequiresConfiguration = 2, SelectOne, UnsubscribeThis, UnsubscribeOther, Switch, ExcludeThis,
            ExcludeOther, IncludeThis, IncludeOther, UpdateVersion, DisableThis, DisableOther,
            DoNotAdd = 97, MarkAsRead, RequestReview,
        }

        private static Dictionary<string, Item?> Reviews(JObject doc, string time)
        {
            var result = new Dictionary<string, Item?>();
            foreach (var record in ArrayOf(doc, "Packages"))
            {
                if (Id(record["Id"]) is not string id) continue;
                var item = new Item {
                    Skyve = new CatalogResultPackageSkyve {
                        UpdatedUtc = time, Listed = true, ReviewDate = Text(record["ReviewDate"], 40),
                        GameVersion = Text(record["ReviewedGameVersion"]),
                        Stability = ((Stability)Number(record["Stability"])).ToString(),
                        SavegameEffect = ((Effect)Number(record["SavegameEffect"])).ToString(),
                        Reports = Number(record["ActiveReports"]),
                    },
                };
                foreach (var dlc in ArrayOf(record, "RequiredDLCs"))
                    item.Rows.Add(new Row { Source = "skyve", Relation = "RequiredDlc",
                        Name = Number(dlc).ToString(CultureInfo.InvariantCulture) });
                foreach (var status in ArrayOf(record, "Statuses"))
                    Append(status, ((Status)Number(status["Type"])).ToString());
                foreach (var relation in ArrayOf(record, "Interactions"))
                    Append(relation, ((Interaction)Number(relation["Type"])).ToString());
                result[id] = result.ContainsKey(id) ? null : item;

                void Append(JToken relation, string type)
                {
                    string action = ((Recommendation)Number(relation["Action"])).ToString();
                    var targets = ArrayOf(relation, "Packages");
                    if (targets.Count == 0) item.Rows.Add(new Row { Source = "skyve", Relation = type, Action = action });
                    foreach (var target in targets)
                        item.Rows.Add(new Row {
                            Source = "skyve", Relation = type, Action = action, Name = Text(target["Name"]),
                            ModId = Text(target["Source"]) == "pdx_mods" && target["IsDlc"]?.Type == JTokenType.Boolean &&
                                !(bool)target["IsDlc"]! ? Id(target["Id"]) : null,
                        });
                }
            }
            return result;
        }

        private sealed class Source<T> where T : class
        {
            private readonly string name, parent, directory, file;
            private readonly Func<JObject, string, T> parse;
            private (string, DateTime, long) version;
            private T? cached;

            internal Source(string name, string parent, string directory, string file, Func<JObject, string, T> parse) =>
                (this.name, this.parent, this.directory, this.file, this.parse) = (name, parent, directory, file, parse);

            internal T? Read(string root, List<string> issues, out string time)
            {
                time = "";
                try
                {
                    if (!Path.IsPathRooted(root)) throw new IOException();
                    string path = root;
                    foreach (string part in new[] { parent, directory, file })
                    {
                        path = Path.Combine(path, part);
                        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
                    }
                    var info = new FileInfo(path);
                    var key = (path, info.LastWriteTimeUtc, info.Length);
                    if (key.Length > 16 * 1024 * 1024) throw new InvalidDataException();
                    time = key.LastWriteTimeUtc.ToString("O", CultureInfo.InvariantCulture);
                    lock (this)
                    {
                        if (key == version) return cached;
                        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                        using var text = new StreamReader(stream, new UTF8Encoding(false, true));
                        using var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 };
                        var value = parse(JObject.Load(reader, new JsonLoadSettings {
                            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                        }), time);
                        if (reader.Read()) throw new InvalidDataException();
                        info.Refresh();
                        if (key != (path, info.LastWriteTimeUtc, info.Length)) throw new IOException();
                        version = key;
                        return cached = value;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    issues.Add(name + "_UNAVAILABLE");
                }
                catch (Exception e) when (e is JsonException or InvalidDataException or OverflowException or
                    ArgumentException or InvalidOperationException or FormatException)
                {
                    issues.Add(name + "_INVALID");
                }
                return null;
            }
        }
    }
}
