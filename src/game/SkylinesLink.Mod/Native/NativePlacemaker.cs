using System;
using System.Collections.Generic;
using System.Reflection;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativePlacemaker
    {
        private const string ToolName = "Placemaker.Game.Tool.PlacemakerToolSystem";
        private const string GroupName = "Placemaker.Game.Groups.GroupRegistrySystem";
        private Draft? draft;
        private (string Instance, long Generation, int Build, PlacemakerResultStateSettlement Value, Entity[] Networks)? settlement;
        internal bool HasDraft => draft != null;
        private static string Ticket() => Guid.NewGuid().ToString("N");

        private sealed class Binding
        {
            internal readonly World World;
            internal readonly Assembly Assembly;
            internal readonly ToolBaseSystem Tool;
            internal readonly ToolSystem Tools;
            internal object Recipes => Get<object>(Tool, "Recipes");
            internal object Groups => SystemOf(World, Assembly, GroupName);
            internal object Builder => SystemOf(World, Assembly, "Placemaker.Game.Build.BuildService");
            internal object Facts => Call(Tool, "Facts") ?? throw new ModUnavailable("PLAN_UNAVAILABLE");
            internal object Primary(object facts) => Call(TypeOf(Assembly, "Placemaker.Core.Tool.StageMachine"),
                "Primary", Get<object>(Tool, "Stage"), facts) ?? throw new ModUnavailable("PLAN_UNAVAILABLE");
            internal bool Active => ReferenceEquals(Tools.activeTool, Tool);

            // 2.0.3 hides a clean audit in its feedback panel. The tool retains
            // the acknowledged result, including its group and zero omissions.
            internal object? CompletedAudit(int group)
            {
                if (group < 0 || Get<int>(Tool, "SuiteBuildsDone") == 0 || Get<bool>(Tool, "Building")) return null;
                var status = Tool.GetType().GetField("_buildStatus", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetValue(Tool);
                return status != null && Name(status, "Phase") == "Done" && Get<int>(status, "GroupId") == group
                    ? ModApi.Read(status, "Audit") : null;
            }

            internal Binding(World world)
            {
                World = world;
                Assembly = NativeActiveMods.Loaded("163638", "Placemaker", "2.0.3.0", "f9893d09d7d04c368cc596d780e349f7") ??
                    throw new ModUnavailable("PLACEMAKER_NOT_LOADED_OR_UNSUPPORTED");
                Tool = (ToolBaseSystem)SystemOf(world, Assembly, ToolName);
                Tools = world.GetExistingSystemManaged<ToolSystem>() ?? throw new ModUnavailable("TOOL_SYSTEM_UNAVAILABLE");
            }

            internal bool IgnoringErrors()
            {
                if (Tools.ignoreErrors || Get<bool>(Tool, "AnarchyEnabled")) return true;
                if (!Get<bool>(Tool, "AnarchyAvailable")) return false;
                return Call(TypeOf(Assembly, "Placemaker.Game.Tool.AnarchyModLink"), "State", World) is not false;
            }
        }

        // Placemaker has its own collision and clearing options, independent of the
        // Anarchy mod. Tighten only runtime options for the duration of this tool
        // session. These stricter options never become the player's defaults.
        private sealed class StrictBuild : IDisposable
        {
            private readonly List<(FieldInfo Option, bool Previous)> options = new();
            internal StrictBuild(Assembly assembly)
            {
                var service = TypeOf(assembly, "Placemaker.Game.Build.BuildService");
                Add(service, "IgnoreOwnCollisions");
                Add(service, "ClearExistingObjects");
                Add(service, "SinkDecals");
                Add(TypeOf(assembly, "Placemaker.Core.Build.Declutter"), "Anarchy");
            }
            private void Add(Type type, string name)
            {
                var field = type.GetField(name, BindingFlags.Public | BindingFlags.Static);
                if (field == null || field.IsInitOnly || field.GetValue(null) is not bool value)
                    throw new ModUnavailable("PLACEMAKER_RULES_UNKNOWN");
                options.Add((field, value));
            }
            internal bool Active => options.TrueForAll(pair => pair.Option.GetValue(null) is false);
            internal void Enter()
            {
                foreach (var pair in options)
                    if (pair.Previous) pair.Option.SetValue(null, false);
                if (!Active) throw new ModUnavailable("PLACEMAKER_RULES_CHANGED");
            }
            public void Dispose()
            {
                foreach (var pair in options)
                    if (pair.Previous && pair.Option.GetValue(null) is false) pair.Option.SetValue(null, pair.Previous);
            }
        }

        private sealed class Draft
        {
            internal readonly WorldContextSnapshot Scope;
            internal readonly Binding Api;
            internal readonly StrictBuild Rules;
            internal string Id = Ticket();
            internal bool Building;
            internal bool Opening = true;
            internal int Design;
            internal int Shape;
            internal string? Recipe;
            internal string? Preview;
            internal object? QuotedPlan;
            internal int Revision = -1;
            internal int GhostRevision;
            internal int Omitted;
            internal double Cost;
            internal double Upkeep;
            internal Draft(WorldContextSnapshot scope, Binding api)
            {
                Scope = scope;
                Api = api;
                Rules = new StrictBuild(api.Assembly);
            }
            internal void Capture()
            {
                Design = Get<int>(Api.Tool, "DesignVersion");
                Shape = Get<int>(Api.Tool, "ShapeVersion");
                Recipe = Label(Api.Tool, "RecipeId");
                Id = Ticket();
                Opening = false;
                Preview = null;
                QuotedPlan = null;
            }
            internal bool Current(Binding api) => api.Active && ReferenceEquals(Api.Tool, api.Tool) &&
                Design == Get<int>(api.Tool, "DesignVersion") && Shape == Get<int>(api.Tool, "ShapeVersion") &&
                Recipe == Label(api.Tool, "RecipeId") && !Get<bool>(api.Tool, "Dragging") &&
                !Get<bool>(api.Tool, "ValuePreviewActive") && Get<int>(api.Tool, "EditingGroup") == 0 &&
                !Get<bool>(api.Tool, "Painter") && !Get<bool>(api.Tool, "StudioMode") && !Get<bool>(api.Tool, "OutgrowMode");
        }

        private void Release()
        {
            var previous = draft;
            draft = null;
            previous?.Rules.Dispose();
        }

        internal void CheckOwnership(WorldContextSnapshot? scope, bool awaitingResult = false)
        {
            if (settlement is { } previous && (scope == null || scope.InstanceId != previous.Instance ||
                scope.Generation != previous.Generation)) settlement = null;
            if (draft is not { } d) return;
            // Stop holding tool options as soon as a different user takes over.
            if (scope == null || d.Scope.InstanceId != scope.InstanceId || d.Scope.Generation != scope.Generation ||
                !d.Api.World.IsCreated)
            {
                Release();
                return;
            }
            if (awaitingResult) return;
            // If confirmation timed out, keep normal validation until the provider has
            // actually finished. Never retry an uncertain build.
            if (d.Building && Get<bool>(d.Api.Tool, "Building")) return;
            if (d.Building || d.Opening || !d.Current(d.Api)) Release();
        }

        private Draft? Owner(WorldContextSnapshot scope, Binding api)
        {
            return draft is { Opening: false, Building: false } d && d.Scope.InstanceId == scope.InstanceId &&
                d.Scope.Generation == scope.Generation && d.Current(api) ? d : null;
        }

        internal PlacemakerResult Read(World world, WorldContextSnapshot scope, PlacemakerQuery query)
        {
            var api = new Binding(world);
            var source = query.Scope;
            return query.Topic switch
            {
                PlacemakerQueryTopicState => State(api, source, Owner(scope, api)),
                PlacemakerQueryTopicRecipes q => Recipes(api, source, q.Page),
                PlacemakerQueryTopicLayers q => Layers(api, source, q.Page),
                PlacemakerQueryTopicControls q => Controls(api, source, q),
                PlacemakerQueryTopicOptions q => Options(api, source, q),
                PlacemakerQueryTopicIssues q => Issues(api, source, q.Page),
                PlacemakerQueryTopicBoundary q => Boundary(api, source, q.Page),
                PlacemakerQueryTopicAudit q => Audit(api, source, q.Page),
                PlacemakerQueryTopicNetworks q => Networks(api, source, q),
                PlacemakerQueryTopicGroups q => Groups(api, source, q.Page),
                PlacemakerQueryTopicMembers q => Members(api, source, q),
                _ => throw new ModUnavailable("INVALID_MOD_TOPIC"),
            };
        }

        private PlacemakerResultState State(Binding api, ModScope scope, Draft? owner)
        {
            var tool = api.Tool;
            var facts = api.Facts;
            var primary = api.Primary(facts);
            var building = Get<bool>(tool, "Building");
            int group = Get<int>(tool, "SuiteLastBuiltGroup");
            var audit = api.CompletedAudit(group);
            var state = new PlacemakerResultState {
                Kind = "state", Scope = scope, Active = api.Active, Owned = owner != null, Ticket = owner?.Id,
                ActiveTool = api.Tools.activeTool?.toolID, Stage = Name(tool, "Stage")!,
                Initialized = Get<int>(api.Recipes, "Version") > 0, RecipeId = Label(tool, "RecipeId"),
                Modified = Get<bool>(tool, "Modified"), Selected = Get<bool>(facts, "HasSelection"),
                AreaClosed = Get<bool>(tool, "AreaClosed"), Points = Get<int>(tool, "PointCount"),
                AreaM2 = Get<double>(tool, "AreaM2"), InputRevision = Get<int>(tool, "InputRevision"),
                Planning = Get<bool>(facts, "Planning"), Primary = Name(primary, "Kind")!,
                PrimaryEnabled = Get<bool>(primary, "Enabled"), Reason = Label(ModApi.Read(primary, "Reason"), "Key"),
                RequiredStep = Label(primary, "StepPath"), Marker = Label(primary, "MarkerKind"),
                Anarchy = api.IgnoringErrors(), Ungrouped = Get<bool>(tool, "BuildUngrouped"),
                EditingGroup = Positive(Get<int>(tool, "EditingGroup")), Building = building,
                Progress = building ? Get<float>(tool, "BuildProgress") : 0,
                BuildFailure = Label(ModApi.Read(tool, "BuildFailure"), "Key"),
                LastGroup = Positive(group), CompletedBuilds = Get<int>(tool, "SuiteBuildsDone"),
                Audit = audit == null ? null : new PlacemakerResultStateAudit {
                    Planned = Get<int>(audit, "Planned"), Built = Get<int>(audit, "Built"),
                    LeftOut = Get<int>(audit, "LeftOut"), Kept = Get<int>(audit, "Kept"),
                },
            };
            if (!building && settlement is { } prior && MatchesBuild(scope, prior.Instance, prior.Generation) &&
                prior.Build == state.CompletedBuilds && prior.Value.GroupId == state.LastGroup)
                state.Settlement = prior.Value;
            if (ModApi.Read(tool, "Plan") is object plan && Get<int>(tool, "PlanRevision") >= 0)
                state.Plan = Plan(api, owner, state, facts, plan);
            return state;
        }

        private static bool MatchesBuild(ModScope scope, string instance, long generation) =>
            instance == scope.InstanceId && generation.ToString(System.Globalization.CultureInfo.InvariantCulture) == scope.Generation;

        private static long? Positive(int value) => value > 0 ? value : (long?)null;
    }
}
