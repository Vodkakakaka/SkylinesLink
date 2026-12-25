using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Colossal.Entities;
using Game.Prefabs;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativePlacemaker
    {
        private static PlacemakerResult Recipes(Binding api, ModScope scope, ModPage? page)
        {
            var store = api.Recipes;
            int revision = Get<int>(store, "Version");
            if (revision <= 0) throw new ModUnavailable("OPEN_PLACEMAKER_FIRST");
            var all = Get<IList>(store, "Entries");
            var window = new Window(page, revision, all.Count);
            var rows = new List<PlacemakerResultRecipesEntriesItem>();
            for (int i = window.Offset; i < window.End; i++)
            {
                var entry = all[i]!;
                var recipe = Get<object>(entry, "Recipe");
                var id = Get<string>(recipe, "Id");
                rows.Add(new PlacemakerResultRecipesEntriesItem {
                    Id = id, Name = Label(recipe, "Name"), NameKey = Label(recipe, "NameKey"),
                    Layer = Label(ModApi.Read(recipe, "Root"), "Layer"), DescriptionKey = Label(entry, "DescriptionKey"),
                    Custom = Get<bool>(entry, "Custom"), Hidden = Call(store, "IsShelved", id) is true,
                });
            }
            return new PlacemakerResultRecipes { Kind = "recipes", Scope = scope, Revision = revision,
                Offset = window.Offset, Next = window.Next, Total = all.Count, Entries = rows };
        }

        private static object Recipe(Binding api) => ModApi.Read(api.Tool, "CurrentRecipe") ??
            throw new ModUnavailable("SELECT_RECIPE_FIRST");

        private static object Generator(Binding api, object step) =>
            Call(TypeOf(api.Assembly, "Placemaker.Core.GeneratorRegistry"), "Get", Get<string>(step, "Layer")) ??
                throw new ModUnavailable("LAYER_UNAVAILABLE");

        private static object Step(Binding api, string path) =>
            Call(TypeOf(api.Assembly, "Placemaker.Core.Tool.RecipePaths"), "Resolve", Recipe(api), path) ??
                throw new ModUnavailable("STEP_UNAVAILABLE");

        private static object Control(Binding api, object step, string id) =>
            Call(TypeOf(api.Assembly, "Placemaker.Core.Tool.DesignEditor"), "FindControl", Generator(api, step), id) ??
                throw new ModUnavailable("CONTROL_UNAVAILABLE");

        private static PlacemakerResult Layers(Binding api, ModScope scope, ModPage? page)
        {
            var paths = TypeOf(api.Assembly, "Placemaker.Core.Tool.RecipePaths");
            var steps = Items(Call(paths, "Walk", Recipe(api))!).ToList();
            int revision = Get<int>(api.Tool, "InputRevision");
            var window = new Window(page, revision, steps.Count);
            var rows = new List<PlacemakerResultLayersEntriesItem>();
            for (int i = window.Offset; i < window.End; i++)
            {
                var item = steps[i];
                var step = Get<object>(item, "Value");
                rows.Add(new PlacemakerResultLayersEntriesItem {
                    Path = Get<string>(item, "Key"), Layer = Get<string>(step, "Layer"),
                    Target = Label(step, "Target"), Enabled = Get<bool>(step, "Enabled"),
                    Markers = Count(step, "Markers"), Controls = Count(Generator(api, step), "Controls"),
                });
            }
            return new PlacemakerResultLayers { Kind = "layers", Scope = scope, Revision = revision,
                Offset = window.Offset, Next = window.Next, Total = steps.Count, Entries = rows };
        }

        private static object? Value(object step, object schema)
        {
            var settings = Get<IDictionary>(Get<object>(step, "Settings"), "Values");
            return settings[Get<string>(schema, "Id")] ?? ModApi.Read(schema, "Default");
        }

        private static string? ControlBarrier(Binding api, string path, object step, object schema)
        {
            if (!Get<bool>(step, "Enabled")) return "LAYER_DISABLED";
            if (Call(TypeOf(api.Assembly, "Placemaker.Core.Tool.ControlsShown"), "IsShown", Generator(api, step), schema) is not true)
                return "CONTROL_HIDDEN";
            var disabled = (IDictionary?)Call(api.Tool, "Unavailability");
            if (disabled?[path] is IDictionary section && section[Get<string>(schema, "Id")] is object reason)
                return Label(reason, "Key") ?? "CONTROL_DISABLED";
            return Name(schema, "Kind") is "Slider" or "Toggle" or "Choice" ? null : "CONTROL_TYPE_UNSUPPORTED";
        }

        private static PlacemakerResult Controls(Binding api, ModScope scope, PlacemakerQueryTopicControls query)
        {
            var step = Step(api, query.Path);
            var all = Get<IList>(Generator(api, step), "Controls");
            int revision = Get<int>(api.Tool, "InputRevision");
            var window = new Window(query.Page, revision, all.Count);
            var locked = Get<HashSet<string>>(step, "Locked");
            var rows = new List<PlacemakerResultControlsEntriesItem>();
            for (int i = window.Offset; i < window.End; i++)
            {
                var schema = all[i]!;
                var kind = Name(schema, "Kind")!;
                var id = Get<string>(schema, "Id");
                var raw = Value(step, schema);
                string? value = raw is string[] values ? string.Join(", ", values) :
                    raw is IConvertible ? Convert.ToString(raw, CultureInfo.InvariantCulture) : null;
                var reason = ControlBarrier(api, query.Path, step, schema);
                rows.Add(new PlacemakerResultControlsEntriesItem {
                    Id = id, Kind = kind, TitleKey = Label(schema, "LabelKey"), Unit = Label(schema, "Unit"),
                    Current = value?.Length is > 0 and <= 256 ? value : null, Locked = locked.Contains(id),
                    Min = kind == "Slider" ? Get<double>(schema, "Min") : (double?)null,
                    Max = kind == "Slider" ? Get<double>(schema, "Max") : (double?)null,
                    Step = kind == "Slider" ? Get<double>(schema, "Step") : (double?)null,
                    OptionCount = Count(schema, "Options"), Unavailable = reason, Adjustable = reason == null,
                });
            }
            return new PlacemakerResultControls { Kind = "controls", Scope = scope, Revision = revision, Path = query.Path,
                Offset = window.Offset, Next = window.Next, Total = all.Count, Entries = rows };
        }

        private static PlacemakerResult Options(Binding api, ModScope scope, PlacemakerQueryTopicOptions query)
        {
            var schema = Control(api, Step(api, query.Path), query.ControlId);
            var all = Get<IList>(schema, "Options");
            int revision = Get<int>(api.Tool, "InputRevision");
            var window = new Window(query.Page, revision, all.Count);
            var rows = new List<PlacemakerResultOptionsEntriesItem>();
            for (int i = window.Offset; i < window.End; i++)
            {
                var option = all[i]!;
                rows.Add(new PlacemakerResultOptionsEntriesItem { Value = Get<string>(option, "Value"),
                    LabelKey = Label(option, "LabelKey"), Retired = Get<bool>(option, "Retired") });
            }
            return new PlacemakerResultOptions { Kind = "options", Scope = scope, Revision = revision, Path = query.Path,
                ControlId = query.ControlId, Offset = window.Offset, Next = window.Next, Total = all.Count, Entries = rows };
        }

        private static PlacemakerResult Issues(Binding api, ModScope scope, ModPage? page)
        {
            var plan = ModApi.Read(api.Tool, "Plan") ?? throw new ModUnavailable("PLAN_UNAVAILABLE");
            int revision = Get<int>(api.Tool, "PlanRevision");
            if (revision < 0 || Get<bool>(api.Tool, "PlanStale")) throw new ModUnavailable("PLAN_CHANGED");
            var issues = new List<(string? Layer, object Issue)>();
            void Add(object source, string? layer)
            {
                foreach (var issue in Items(Get<object>(source, "Issues"))) issues.Add((layer, issue));
            }
            Add(plan, null);
            foreach (var layer in Items(Get<object>(plan, "Layers"))) Add(layer, Label(layer, "GeneratorId"));
            var window = new Window(page, revision, issues.Count);
            var rows = new List<PlacemakerResultIssuesEntriesItem>();
            for (int i = window.Offset; i < window.End; i++)
            {
                var (layer, issue) = issues[i];
                rows.Add(new PlacemakerResultIssuesEntriesItem {
                    Layer = layer, Key = Get<string>(issue, "Key"), Severity = Name(issue, "Severity"),
                    Dropped = Get<bool>(issue, "Dropped"),
                    At = ModApi.Read(issue, "At") is float3 at ? new ModPoint { X = at.x, Z = at.z } : null,
                });
            }
            return new PlacemakerResultIssues { Kind = "issues", Scope = scope, Revision = revision,
                Offset = window.Offset, Next = window.Next, Total = issues.Count, Entries = rows };
        }

        private static PlacemakerResult Boundary(Binding api, ModScope scope, ModPage? page)
        {
            if (!Get<bool>(api.Tool, "AreaClosed") || ModApi.Read(api.Tool, "Shape") is not { } shape)
                throw new ModUnavailable("AREA_UNAVAILABLE");
            int revision = Get<int>(api.Tool, "ShapeVersion");
            var points = Get<float3[]>(shape, "Ring");
            var window = new Window(page, revision, points.Length);
            var rows = new List<ModVector>();
            for (int i = window.Offset; i < window.End; i++)
                rows.Add(new() { X = points[i].x, Y = points[i].y, Z = points[i].z });
            return new PlacemakerResultBoundary { Kind = "boundary", Scope = scope, Revision = revision,
                Offset = window.Offset, Next = window.Next, Total = points.Length, Entries = rows };
        }

        private static PlacemakerResult Audit(Binding api, ModScope scope, ModPage? page)
        {
            int id = Get<int>(api.Tool, "SuiteLastBuiltGroup");
            if (api.CompletedAudit(id) is not { } audit)
                throw new ModUnavailable("BUILD_AUDIT_UNAVAILABLE");
            int revision = Get<int>(api.Tool, "SuiteBuildsDone");
            var entries = Get<IList>(audit, "Entries");
            var window = new Window(page, revision, entries.Count);
            var rows = new List<PlacemakerResultAuditEntriesItem>();
            for (int i = window.Offset; i < window.End; i++)
            {
                var entry = entries[i];
                var at = Get<float3>(entry, "At");
                rows.Add(new() {
                    Item = Label(entry, "Kind"), Prefab = Label(entry, "Prefab", 256),
                    Reason = Get<string>(entry, "Reason"), Count = Get<int>(entry, "Count"),
                    At = math.all(math.isfinite(at)) && Get<string>(entry, "Reason") != "declutter"
                        ? new ModPoint { X = at.x, Z = at.z } : null,
                });
            }
            return new PlacemakerResultAudit { Kind = "audit", Scope = scope, GroupId = Positive(id), Revision = revision,
                Offset = window.Offset, Next = window.Next, Total = entries.Count, Entries = rows };
        }

        private static object Group(object groups, int id) => Call(groups, "Get", id) ??
            throw new ModUnavailable("GROUP_UNAVAILABLE");

        private static PlacemakerResult Groups(Binding api, ModScope scope, ModPage? page)
        {
            var groups = api.Groups;
            var ids = Get<IReadOnlyCollection<int>>(groups, "AllGroups").OrderBy(v => v).ToArray();
            int revision = Get<int>(groups, "Version");
            var window = new Window(page, revision, ids.Length);
            var rows = new List<PlacemakerResultGroupsEntriesItem>();
            for (int i = window.Offset; i < window.End; i++)
            {
                int id = ids[i];
                var info = Group(groups, id);
                var area = (Entity)Call(groups, "OwnerAreaOf", id)!;
                rows.Add(new PlacemakerResultGroupsEntriesItem {
                    GroupId = id, RecipeId = Label(info, "RecipeId"), Name = Label(info, "CustomName"),
                    NameKey = Label(info, "RecipeNameKey"), Upkeep = Get<double>(info, "Upkeep"),
                    PrimaryMembers = Get<int>(info, "MemberCount"), MemberCount = (int)Call(groups, "CountMembers", id, true)!,
                    Removing = Call(groups, "IsRemoving", id) is true,
                    Missing = Call(groups, "HasMissingAssets", id) is true,
                    Owner = NativeEntityRead.Published(api.World.EntityManager, area)
                        ? Ref(area) : null,
                });
            }
            return new PlacemakerResultGroups { Kind = "groups", Scope = scope, Revision = revision,
                Offset = window.Offset, Next = window.Next, Total = ids.Length, Entries = rows };
        }

        private static List<Entity> GroupMembers(object groups, int id)
        {
            var members = new List<Entity>();
            Call(groups, "GetMembers", id, members);
            return members;
        }

        private PlacemakerResult Networks(Binding api, ModScope scope, PlacemakerQueryTopicNetworks query)
        {
            if (settlement is not { } prior || !MatchesBuild(scope, prior.Instance, prior.Generation) ||
                prior.Build != query.Build || Get<bool>(api.Tool, "Building") ||
                prior.Build != Get<int>(api.Tool, "SuiteBuildsDone") ||
                prior.Value.GroupId != Positive(Get<int>(api.Tool, "SuiteLastBuiltGroup")))
                throw new ModUnavailable("BUILD_CHANGED");
            var window = new Window(query.Page, prior.Build, prior.Networks.Length);
            var rows = new List<PlacemakerResultNetworksEntriesItem>();
            var entities = api.World.EntityManager;
            for (int i = window.Offset; i < window.End; i++)
            {
                var edge = prior.Networks[i];
                bool published = NativeEntityRead.Published(entities, edge);
                rows.Add(new() { Ref = Ref(edge), Published = published, Linked = published && Linked(entities, edge) });
            }
            return new PlacemakerResultNetworks { Kind = "networks", Scope = scope, Revision = prior.Build,
                Offset = window.Offset, Next = window.Next, Total = prior.Networks.Length, Entries = rows };
        }

        private static PlacemakerResult Members(Binding api, ModScope scope, PlacemakerQueryTopicMembers query)
        {
            var groups = api.Groups;
            Group(groups, (int)query.GroupId);
            var all = GroupMembers(groups, (int)query.GroupId);
            int revision = Get<int>(groups, "Version");
            var window = new Window(query.Page, revision, all.Count);
            var entities = api.World.EntityManager;
            var prefabs = api.World.GetExistingSystemManaged<PrefabSystem>();
            var rows = new List<PlacemakerResultMembersEntriesItem>();
            for (int i = window.Offset; i < window.End; i++)
            {
                var member = all[i];
                bool published = NativeEntityRead.Published(entities, member);
                string? name = null;
                if (published && entities.TryGetComponent<PrefabRef>(member, out var asset) &&
                    prefabs.TryGetPrefab<PrefabBase>(asset.m_Prefab, out var prefab))
                    name = NativeTextFact.Read(() => prefab.name, 128).Value;
                rows.Add(new PlacemakerResultMembersEntriesItem {
                    Ref = Ref(member),
                    Published = published, Prefab = name,
                });
            }
            return new PlacemakerResultMembers { Kind = "members", Scope = scope, Revision = revision, GroupId = query.GroupId,
                Offset = window.Offset, Next = window.Next, Total = all.Count, Entries = rows };
        }
    }
}
