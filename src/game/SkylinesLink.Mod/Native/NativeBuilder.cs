using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    // Road Builder's normal edit callback publishes even a single option change.
    // Keep the UI on a detached, unregistered configuration until impact approval.
    internal sealed partial class NativeBuilder
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const string Editing = "EditingNonExistent";
        private readonly World world;
        private readonly Assembly provider;
        private readonly ToolBaseSystem tool;
        private readonly PrefabSystem prefabs;
        private readonly object builder, ui, settings;
        private EntityManager Entities => world.EntityManager;
        private IDictionary Templates => Get<IDictionary>(builder, "Configurations");
        private bool Active => ReferenceEquals(ModEditor.Tools(world).activeTool, tool);
        private string Stage => Name(ui, "Mode")!;
        private bool Left => Get<bool>(Field(ui, "cityConfigurationSystem"), "leftHandTraffic");
        private bool Normal => !Get<bool>(settings, "RemoveSafetyMeasures") &&
            !Get<bool>(settings, "UnrestrictedLanes") && !Get<bool>(settings, "RemoveLockRequirements") &&
            !ModEditor.Tools(world).ignoreErrors && !NativeAnarchy.Bypassing(world);

        private NativeBuilder(World world)
        {
            this.world = world;
            provider = NativeActiveMods.Loaded("87190", "RoadBuilder", "0.8.2.0", "c8f8c9a3ec4a472897227858071e1b7c")
                ?? throw new ModUnavailable("BUILDER_NOT_LOADED_OR_UNSUPPORTED");
            prefabs = world.GetExistingSystemManaged<PrefabSystem>() ?? throw new ModUnavailable("PREFAB_SYSTEM_UNAVAILABLE");
            tool = (ToolBaseSystem)SystemOf(world, provider, "RoadBuilder.Systems.RoadBuilderToolSystem");
            builder = SystemOf(world, provider, "RoadBuilder.Systems.RoadBuilderSystem");
            ui = SystemOf(world, provider, "RoadBuilder.Systems.UI.RoadBuilderUISystem");
            settings = Get<object>(TypeOf(provider, "RoadBuilder.Mod"), "Settings");
        }

        private static object Field(object owner, string name) =>
            owner.GetType().GetField(name, Private)?.GetValue(owner) ?? throw new ModUnavailable("BUILDER_STATE_UNAVAILABLE");
        private object? Invoke(string name, params object[] args) =>
            (ui.GetType().GetMethod(name, Private) ?? throw new MissingMethodException(name)).Invoke(ui, args);
        private static IList Lanes(object config) => Get<IList>(config, "Lanes");
        private static void Set(object owner, string member, object? value) =>
            owner.GetType().GetProperty(member)!.SetValue(owner, value);

        // The four supported config classes have scalar fields, playsets and a
        // list of lanes. Each lane has its own mutable variant dictionary.
        private static object Copy(object source)
        {
            var type = source.GetType();
            var copy = Activator.CreateInstance(type)!;
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var value = property.GetValue(source);
                if (value is Dictionary<string, string?> options)
                    value = new Dictionary<string, string?>(options, options.Comparer);
                else if (value is List<string> playsets)
                    value = new List<string>(playsets);
                else if (value is IList lanes)
                {
                    var list = (IList)Activator.CreateInstance(value.GetType())!;
                    foreach (var lane in lanes) list.Add(Copy(lane));
                    value = list;
                }
                property.SetValue(copy, value);
            }
            return copy;
        }

        private static float? Speed(object config) => config.GetType().GetProperty("SpeedLimit")?.GetValue(config) as float?;

        // Never return provider IDs. They may contain a platform user path.
        private static string Identity(object config, bool includeRegistration = true)
        {
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            writer.Write(config.GetType().Name);
            if (includeRegistration)
            {
                writer.Write(Name(config, "ID") ?? "");
                writer.Write(Name(config, "OriginalID") ?? "");
                writer.Write(Get<ushort>(config, "Version"));
                if (ModApi.Read(config, "Playsets") is List<string> playsets)
                {
                    writer.Write(playsets.Count);
                    foreach (var value in playsets) writer.Write(value);
                }
                else writer.Write(-1);
            }
            writer.Write(Name(config, "Name") ?? "");
            writer.Write(Name(config, "PillarPrefabName") ?? "");
            writer.Write(Name(config, "Category")!);
            writer.Write(Name(config, "Addons")!);
            writer.Write(Name(config, "ToolbarState")!);
            writer.Write(Speed(config) ?? 0);
            writer.Write(Get<float>(config, "MaxSlopeSteepness"));
            var lanes = Lanes(config);
            writer.Write(lanes.Count);
            foreach (var lane in lanes)
            {
                writer.Write(Name(lane, "SectionPrefabName") ?? "");
                writer.Write(Name(lane, "GroupPrefabName") ?? "");
                writer.Write(Get<bool>(lane, "Invert"));
                var options = Get<Dictionary<string, string?>>(lane, "GroupOptions");
                writer.Write(options.Count);
                foreach (var pair in options.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    writer.Write(pair.Key);
                    writer.Write(pair.Value != null);
                    if (pair.Value != null) writer.Write(pair.Value);
                }
            }
            return Digest(data);
        }

        private (object Config, Entity Prefab, bool IsEdge, bool Custom) Inspect(Entity source, bool editing = true)
        {
            var edge = Entities.HasComponent<Edge>(source);
            var prefab = source;
            if (edge)
            {
                if (!NativeEntityRead.Published(Entities, source) || Entities.HasComponent<Owner>(source) ||
                    !Entities.TryGetComponent<PrefabRef>(source, out var binding))
                    throw new ModUnavailable("BUILDER_EDGE_UNAVAILABLE");
                prefab = binding.m_Prefab;
            }
            if (!NativePlacementAssets.TryGetRegistered(Entities, prefabs, prefab, out var value) ||
                value is not (RoadPrefab or TrackPrefab or FencePrefab or PathwayPrefab) ||
                value.Has<Bridge>() || edge && value is RoadPrefab && !Entities.HasComponent<Road>(source) ||
                NativePlacementAssets.ContentAvailable(Entities, prefabs, prefab, value) != true)
                throw new ModUnavailable("BUILDER_SOURCE_UNAVAILABLE");

            if (editing && Entities.HasEnabledComponent<Locked>(prefab)) throw new ModUnavailable("BUILDER_SOURCE_LOCKED");
            var custom = ReferenceEquals(Templates[value.name], value);
            if (!custom && (!edge || value.GetType().Assembly == provider))
                throw new ModUnavailable("BUILDER_TEMPLATE_CHANGED");
            var config = custom ? ModApi.Read(value, "Config") : Call(builder, "GetOrGenerateConfiguration", source);
            return (config ?? throw new ModUnavailable("BUILDER_NO_CONFIGURATION"), prefab, edge, custom);
        }

        private object[] Bindings(object config) => (object[])Invoke("From", config)!;

        private BuilderDesign Describe(object config)
        {
            var rows = Bindings(config);
            var addons = Name(config, "Addons")!;
            var lanes = Lanes(config).Count;
            var width = 0.0;
            string? reason = lanes == 0 ? "BUILDER_EMPTY_LAYOUT" : null;
            foreach (var item in rows)
            {
                if (Get<bool>(item, "IsEdgePlaceholder")) { reason ??= "BUILDER_EDGE_REQUIRED"; continue; }
                var section = Get<object>(item, "NetSection");
                if (Label(section, "PrefabName", 256) == null) reason ??= "BUILDER_SECTION_UNRESOLVED";
                width += Get<float>(section, "Width");
            }
            return new BuilderDesign {
                Digest = Identity(config), Type = config.GetType().Name, Name = Label(config, "Name"),
                Category = Name(config, "Category")!, Addons = addons, SpeedKph = Speed(config) / 2.0,
                Width = width, Lanes = lanes, Zoning = addons.Split(',').Any(x => x.Trim() == "GeneratesZoningBlocks"),
                Reason = reason ?? (width <= 0 ? "BUILDER_INVALID_WIDTH" : null),
            };
        }

        private static NativeBuilder Bind(ModEditor editor, World world, WorldContextSnapshot scope)
        {
            editor.CheckOwnership(scope);
            return editor.Controller as NativeBuilder ?? new NativeBuilder(world);
        }

        internal static BuilderResult Read(ModEditor editor, World world, WorldContextSnapshot scope, BuilderQuery query)
        {
            var api = Bind(editor, world, scope);
            var ticket = editor.Ticket(scope, api.tool);
            switch (query.Topic)
            {
                case BuilderQueryTopicState:
                    return new BuilderResultState {
                        Kind = "state", Scope = query.Scope, Active = api.Active, Ticket = ticket, Stage = api.Stage,
                        Mode = ticket == null ? null : api.mode, Source = ticket == null ? null : Ref(api.source),
                        Draft = ticket == null ? null : api.Describe(api.draft), LeftHandTraffic = api.Left, Normal = api.Normal,
                    };
                case BuilderQueryTopicTemplates t: return api.ListTemplates(query.Scope, t.Page);
                case BuilderQueryTopicInspect t:
                    var (config, prefab, edge, custom) = api.Inspect(Resolve(t.Ref), editing: false);
                    var design = api.Describe(config);
                    if (api.Entities.HasEnabledComponent<Locked>(prefab)) design.Reason ??= "BUILDER_SOURCE_LOCKED";
                    return new BuilderResultInspect {
                        Kind = "inspect", Scope = query.Scope, Ref = t.Ref, Prefab = Ref(prefab), Edge = edge,
                        Custom = custom, Design = design,
                    };
            }
            if (ticket == null) throw new ModUnavailable("BUILDER_DRAFT_REQUIRED");
            return query.Topic switch {
                BuilderQueryTopicLanes t => api.ListLanes(query.Scope, t.Page),
                BuilderQueryTopicOptions t => api.ListOptions(query.Scope, t),
                BuilderQueryTopicPalette t => api.Palette(query.Scope, t),
                BuilderQueryTopicImpact t => api.Impact(query.Scope, ticket, t.Page),
                _ => throw new ModUnavailable("MOD_QUERY_UNAVAILABLE"),
            };
        }
    }
}
