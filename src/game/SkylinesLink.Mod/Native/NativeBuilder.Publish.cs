using System;
using System.Linq;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using SkylinesLink.Contracts;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeBuilder
    {
        private void Publish(ModCall call, BuilderApplyQueryTargetApply t)
        {
            var plan = Capture(t.Ticket);
            if (mode != t.Mode || plan.Instances != t.Instances || plan.Digest != t.Digest)
                throw new ModUnavailable("BUILDER_IMPACT_CHANGED");
            if (plan.Reason != null) throw new ModUnavailable(plan.Reason);
            var design = Identity(draft, includeRegistration: false);
            var shared = mode == "editTemplate";
            var config = shared ? Inspect(source).Config : Copy(draft);
            var prior = Name(config, "ID");
            if (shared && design == Identity(config, includeRegistration: false))
            {
                call.Finish("MOD_ALREADY_SET", "unchanged", Id(source));
                return;
            }
            var rows = Bindings(draft);
            var sections = rows.Select(row => Get<string>(Get<object>(row, "NetSection"), "PrefabName")).ToArray();
            if (Left) Array.Reverse(sections);
            // PrefabSystem.UpdatePrefab queues a replacement. AddPrefab first
            // registers a temporary entity; a shared edit replaces the old one.
            var staged = initialPrefab;
            call.Submit(() =>
            {
                if (shared)
                {
                    // UpdateRoad looks up the live instance by ID. Preserve its
                    // registration, playsets and local serialization metadata.
                    foreach (var key in new[] { "Name", "Category", "Addons", "ToolbarState" })
                        Set(config, key, ModApi.Read(draft, key));
                    if (Speed(draft) is { } speed) Set(config, "SpeedLimit", speed);
                    Set(config, "Lanes", Lanes(draft));
                    Call(builder, "UpdateRoad", config, Entity.Null, false, true);
                }
                else if (mode == "derive")
                {
                    Call(builder, "UpdateRoad", config, source, true, false);
                    staged = Entities.GetComponentData<PrefabRef>(source).m_Prefab;
                }
                else if (Call(builder, "AddPrefab", config, true) is NetGeometryPrefab added)
                    staged = prefabs.GetEntity(added);
                Close();
            });

            // A returned call (including AddPrefab) precedes the provider's
            // refresh. Wait for the registered prefab and the live network.
            call.Follow(15, () =>
            {
                var key = Name(config, "ID");
                if (Busy || string.IsNullOrEmpty(key) || key == prior || Templates[key] is not NetGeometryPrefab prefab ||
                    !ReferenceEquals(ModApi.Read(prefab, "Config"), config) || !Generated(prefab, sections) ||
                    Identity(config, includeRegistration: false) != design) return;
                var reference = prefabs.GetEntity(prefab);
                if (reference == staged || Entities.HasComponent<Created>(reference) ||
                    !NativePlacementAssets.TryGetRegistered(Entities, prefabs, reference, out var current) ||
                    !ReferenceEquals(prefab, current) || Entities.HasComponent<Updated>(reference)) return;
                foreach (var row in plan.Rows)
                {
                    var id = Resolve(row.Ref);
                    if (!NativeEntityRead.Published(Entities, id) || Entities.HasComponent<Updated>(id) ||
                        !Entities.TryGetComponent<PrefabRef>(id, out var instance)) return;
                    var changed = row.Role == "direct" || mode == "derive" && row.Role == "endpoint" ||
                        shared && Resolve(row.Prefab) == initialPrefab;
                    if (instance.m_Prefab != (changed ? reference : Resolve(row.Prefab))) return;
                    if (row.Role == "endpoint") continue;
                    if (!Entities.TryGetComponent<Edge>(id, out var edge) ||
                        edge.m_Start != Resolve(row.Start!) || edge.m_End != Resolve(row.End!)) return;
                    if (row.Role == "direct" && !GeneratedEdge(id, row.Lanes > 0)) return;
                }
                call.Finish("BUILDER_TEMPLATE_REGISTERED", "changed", Id(reference), plan.Instances);
            });
        }

        private static bool Generated(NetGeometryPrefab prefab, string[] expected)
        {
            int i = 0;
            foreach (var part in prefab.m_Sections)
                if (part.m_Section != null && part.m_Section.name == expected[i] && ++i == expected.Length) return true;
            return false;
        }

        private bool GeneratedEdge(Entity id, bool requireLanes)
        {
            if (!Entities.TryGetComponent<Composition>(id, out var composition) ||
                !Entities.TryGetComponent<NetCompositionData>(composition.m_Edge, out var data) ||
                !(data.m_Width > 0) || NativeEntityRead.ReadCurve(Entities, id) == null) return false;
            if (!Entities.TryGetBuffer<Game.Net.SubLane>(id, true, out var lanes) || lanes.Length == 0) return !requireLanes;
            foreach (var lane in lanes)
                if (!NativeEntityRead.Published(Entities, lane.m_SubLane) || !Entities.HasComponent<Lane>(lane.m_SubLane)) return false;
            return true;
        }
    }
}
