using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Entities;
using Game.Prefabs;
using SkylinesLink.Contracts;
using static SkylinesLink.Mod.Native.ModApi;
using Entry = SkylinesLink.Contracts.BuilderResultOptionsEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeBuilder
    {
        private BuilderResultTemplates ListTemplates(ModScope scope, ModPage? cursor)
        {
            var templates = new List<BuilderResultTemplatesEntriesItem>();
            foreach (var entry in Templates.Values)
            {
                if (entry is not NetGeometryPrefab prefab || Get<bool>(entry, "Deleted") ||
                    ModApi.Read(entry, "Config") is not { } config) continue;
                var reference = prefabs.GetEntity(prefab);
                if (!NativePlacementAssets.TryGetRegistered(Entities, prefabs, reference, out var registered) ||
                    !ReferenceEquals(registered, prefab)) throw new ModUnavailable("BUILDER_REFRESH_PENDING");
                templates.Add(new BuilderResultTemplatesEntriesItem {
                    Ref = Ref(reference), Name = Label(config, "Name"), Type = config.GetType().Name,
                    Category = Name(config, "Category")!, Lanes = Lanes(config).Count, Locked = Entities.HasEnabledComponent<Locked>(reference),
                });
            }
            templates.Sort((a, b) => a.Ref.Index.CompareTo(b.Ref.Index));
            var revision = Revision(templates.Select(t => $"{t.Ref.Index}:{t.Ref.Version}:{t.Name}:{t.Category}:{t.Lanes}:{t.Locked}"));
            var page = new Window(cursor, revision, templates.Count);
            return new BuilderResultTemplates {
                Kind = "templates", Scope = scope, Offset = page.Offset, Total = templates.Count,
                Revision = revision, Next = page.Next, Entries = templates.GetRange(page.Offset, page.End - page.Offset),
            };
        }

        private object[] CurrentLanes => (object[])Bound(ui, "RoadLanes");
        private BuilderResultLanes ListLanes(ModScope scope, ModPage? cursor)
        {
            var rows = CurrentLanes;
            var revision = Revision(new[] { version, Left.ToString() });
            var page = new Window(cursor, revision, rows.Length);
            var entries = new List<BuilderResultLanesEntriesItem>();
            for (int i = page.Offset; i < page.End; i++)
            {
                var row = rows[i];
                var placeholder = Get<bool>(row, "IsEdgePlaceholder");
                var net = ModApi.Read(row, "NetSection");
                entries.Add(new BuilderResultLanesEntriesItem {
                    Index = placeholder ? null : Get<int>(row, "Index"), Placeholder = placeholder,
                    Key = Label(row, "SectionPrefabName", 256), Group = Get<bool>(row, "IsGroup"),
                    Resolved = Label(net, "PrefabName", 256), Name = Label(net, "DisplayName"),
                    Edge = net != null && Get<bool>(net, "IsEdge"), Width = net == null ? 0 : Get<float>(net, "Width"),
                    Invert = Get<bool>(row, "Invert"), NoDirection = Get<bool>(row, "NoDirection"), TwoWay = Get<bool>(row, "TwoWay"),
                });
            }
            return new BuilderResultLanes {
                Kind = "lanes", Scope = scope, Draft = version, Offset = page.Offset, Total = rows.Length,
                Revision = revision, Next = page.Next, Entries = entries,
            };
        }

        private IEnumerable<Entry> Options(long? lane)
        {
            var options = lane == null ? Bound(ui, "RoadOptions") : Get<object>(
                CurrentLanes.SingleOrDefault(row => Get<int>(row, "Index") == lane && !Get<bool>(row, "IsEdgePlaceholder"))
                    ?? throw new ModUnavailable("BUILDER_LANE_CHANGED"), "Options");
            foreach (var group in Items(options))
            foreach (var item in Items(Get<object>(group, "Options")))
                yield return new Entry {
                    Section = Get<int>(group, "Id"), Title = Label(group, "Name"), Id = Get<int>(item, "Id"),
                    Name = Label(item, "Name"), Selected = Get<bool>(item, "Selected"), Disabled = Get<bool>(item, "Disabled"),
                    Adjustable = Get<bool>(item, "IsValue"), Value = Label(item, "Value"),
                };
        }

        private BuilderResultOptions ListOptions(ModScope scope, BuilderQueryTopicOptions t)
        {
            var entries = Options(t.Lane).ToList();
            var revision = Revision(entries.Select(r => $"{r.Section}:{r.Id}:{r.Disabled}:{r.Selected}:{r.Value}")
                .Prepend(version).Prepend(t.Lane?.ToString() ?? "road"));
            var page = new Window(t.Page, revision, entries.Count);
            return new BuilderResultOptions {
                Kind = "options", Scope = scope, Draft = version, Lane = t.Lane, Offset = page.Offset, Total = entries.Count,
                Revision = revision, Next = page.Next, Entries = entries.GetRange(page.Offset, page.End - page.Offset),
            };
        }

        private IEnumerable<object> Sections => Items(Field(Field(ui, "netSectionsUISystem"), "availableSections"));
        private BuilderResultPalette Palette(ModScope scope, BuilderQueryTopicPalette t)
        {
            bool Match(string? text) => t.Search == null || text?.IndexOf(t.Search, StringComparison.OrdinalIgnoreCase) >= 0;
            var entries = new List<BuilderResultPaletteEntriesItem>();
            foreach (var section in Sections)
            {
                var custom = Get<bool>(section, "IsCustom");
                if (t.CustomOnly && !custom) continue;
                var name = Label(section, "DisplayName");
                var key = Label(section, "PrefabName", 256) ?? throw new ModUnavailable("BUILDER_SECTION_UNNAMED");
                if (!Match(name) && !Match(key)) continue;
                entries.Add(new BuilderResultPaletteEntriesItem {
                    Key = key, Name = name, Group = Get<bool>(section, "IsGroup"), Custom = custom,
                    Restricted = Get<bool>(section, "IsRestricted"), Type = Name(section, "SectionType")!,
                    Edge = Get<bool>(section, "IsEdge"),
                });
            }
            var revision = Revision(entries.Select(e => $"{e.Key}:{e.Group}:{e.Restricted}").Prepend(version));
            var page = new Window(t.Page, revision, entries.Count);
            return new BuilderResultPalette {
                Kind = "palette", Scope = scope, Draft = version, Offset = page.Offset, Total = entries.Count,
                Revision = revision, Next = page.Next, Entries = entries.GetRange(page.Offset, page.End - page.Offset),
            };
        }
    }
}
