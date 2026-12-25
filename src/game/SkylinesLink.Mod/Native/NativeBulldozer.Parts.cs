using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Colossal.Entities;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using static SkylinesLink.Mod.Native.ModApi;
using Part = SkylinesLink.Contracts.BulldozerResultPreviewEntriesItem;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativeBulldozer
    {
        private void PartsImpact(Impact plan, Entity id, BinaryWriter writer)
        {
            if (Target != "Vanilla") throw new ModUnavailable("BULLDOZER_VANILLA_TARGET_REQUIRED");
            bool reset = Selection == "Reset";
            var owner = reset ? id : Entities.TryGetComponent<Owner>(id, out var link) ? link.m_Owner : Entity.Null;
            if (!Live(owner) || Entities.HasComponent<Owner>(owner) || !OnOwnedLand(owner))
                throw new ModUnavailable("BULLDOZER_OWNER_CHANGED");
            plan.Owner = owner;
            writer.Write(Id(Asset(owner)));
            var records = Records(owner);
            foreach (var r in records)
            {
                if (!r.Valid) throw new ModUnavailable("BULLDOZER_RECORD_INVALID");
                writer.Write(Id(Resolve(r.Record)));
                writer.Write(Id(Resolve(r.Prefab!)));
            }
            if (reset)
            {
                if (records.Count == 0) plan.Block("BULLDOZER_NOT_SUPPRESSED");
                foreach (var row in records)
                {
                    plan.Suppress.Add(Resolve(row.Prefab!));
                    Add(plan, Resolve(row.Record), "restore");
                }
                return;
            }
            if (DecorationBarrier(owner, id) is { } blocked) throw new ModUnavailable(blocked);
            if (!Entities.TryGetBuffer<Game.Objects.SubObject>(owner, true, out var parts))
                throw new ModUnavailable("BULLDOZER_OWNER_CHANGED");
            var match = new HashSet<Entity>();
            if (Selection is "Matching" or "Similar")
            {
                if (Selection == "Similar") SimilarAssets(id, match);
                if (match.Count == 0) match.Add(Asset(id));
                var existing = new HashSet<Entity>(records.Select(r => Resolve(r.Prefab!)));
                foreach (var asset in match.OrderBy(key => key.Index))
                {
                    if (existing.Contains(asset)) continue;
                    plan.Suppress.Add(asset);
                    // A family may include prefabs absent today. Expose future
                    // suppressions separately from actual removals.
                    plan.Rows.Add(new Part { Ref = Ref(asset), Prefab = Ref(asset), Role = "suppress", Category = "prefab" });
                }
                if (plan.Suppress.Count == 0) plan.Block("BULLDOZER_ALREADY_SUPPRESSED");
            }
            else if (Selection != "Single") throw new ModUnavailable("BULLDOZER_SELECTION_UNAVAILABLE");
            foreach (var member in parts)
            {
                var item = member.m_SubObject;
                if (!Live(item) || item != id && !match.Contains(Asset(item))) continue;
                if (DecorationBarrier(owner, item) is { } reason) plan.Block(reason);
                Add(plan, item, "remove");
            }
            if (!plan.Remove.Contains(id)) plan.Block("BULLDOZER_OWNER_CHANGED");
        }

        private void SimilarAssets(Entity target, HashSet<Entity> match)
        {
            // Similar in this version can persist a whole prefab family even
            // when the owner only has one instance. Use the live tool query.
            string? field = Entities.HasComponent<Game.Objects.Tree>(target) ? "m_TreePrefabQuery" :
                Entities.HasComponent<Game.Objects.Plant>(target) ? "m_PlantPrefabQuery" :
                Entities.HasComponent<Game.Objects.StreetLight>(target) ? "m_StreetLightPrefabQuery" :
                Entities.HasComponent<BrandObjectData>(Asset(target)) ? "m_BrandObjectPrefabQuery" : null;
            if (field == null) return;
            if (parts.GetType().GetField(field, Private)?.GetValue(parts) is not EntityQuery query ||
                query.CalculateEntityCount() > 4096) throw new ModUnavailable("BULLDOZER_FAMILY_UNAVAILABLE");
            using var assets = query.ToEntityArray(Allocator.Temp);
            foreach (var asset in assets)
                if (NativePlacementAssets.TryGetRegistered(Entities, prefabs, asset, out _)) match.Add(asset);
            if (!match.Contains(Asset(target))) throw new ModUnavailable("BULLDOZER_FAMILY_CHANGED");
        }

        private void CommitParts(ModCall call, Impact plan)
        {
            bool reset = Selection == "Reset";
            var consumer = (ComponentSystemBase)SystemOf(world, provider,
                "Better_Bulldozer.Systems.RemoveRegeneratedSubelementPrefabsSystem");
            if (plan.Suppress.Count > 0 && !consumer.Enabled) throw new ModUnavailable("BULLDOZER_REGENERATION_UNAVAILABLE");
            var barrier = world.GetExistingSystemManaged<ToolOutputBarrier>() ?? throw new ModUnavailable("TOOL_OUTPUT_UNAVAILABLE");
            var append = typeof(NativeBulldozer).GetMethod(nameof(AddRecords), Private)!.MakeGenericMethod(RecordType, RemovedType);
            var type = ComponentType.ReadWrite(RemovedType);
            call.Submit(() =>
            {
                var output = barrier.CreateCommandBuffer();
                if (reset)
                {
                    output.RemoveComponent(plan.Owner, type);
                    output.AddComponent<Updated>(plan.Owner);
                    return;
                }
                if (plan.Suppress.Count != 0) append.Invoke(this, new object[] { output, plan });
                // The mod's Single operation is a one-time removal, with no
                // suppression record. Only leaf decorations reach this branch.
                foreach (var item in plan.Remove) output.AddComponent<Deleted>(item);
            });
            call.Follow(8, () =>
            {
                if (!Live(plan.Owner)) throw new ModUnavailable("BULLDOZER_OWNER_CHANGED");
                var stored = Records(plan.Owner);
                if (reset)
                {
                    if (stored.Count == 0) call.Finish("BULLDOZER_SUPPRESSION_CLEARED", "changed", Id(plan.Owner), plan.Rows.Count);
                    return;
                }
                if (plan.Remove.Any(Live)) return;
                var saved = new HashSet<Entity>(stored.Where(r => r.Valid).Select(r => Resolve(r.Prefab!)));
                if (plan.Suppress.IsSubsetOf(saved))
                    call.Finish(plan.Suppress.Count == 0 ? "BULLDOZER_DECORATION_REMOVED" : "BULLDOZER_SUPPRESSION_CONFIRMED",
                        "changed", Id(plan.Owner), plan.Remove.Count);
            });
        }

        // Better Bulldozer publishes its persistent owner + prefab records as
        // buffer components. Use only the pinned module's actual component types.
        private void AddRecords<TRecord, TEntry>(EntityCommandBuffer output, Impact plan)
            where TRecord : unmanaged, IComponentData where TEntry : unmanaged, IBufferElementData
        {
            var record = (TRecord)Activator.CreateInstance(typeof(TRecord), plan.Owner)!;
            var entry = typeof(TEntry).GetConstructor(new[] { typeof(Entity) }) ?? throw new MissingMethodException();
            if (!Entities.HasBuffer<TEntry>(plan.Owner)) output.AddBuffer<TEntry>(plan.Owner);
            foreach (var asset in plan.Suppress)
            {
                var key = output.CreateEntity();
                output.AddComponent(key, record);
                output.AddComponent(key, new PrefabRef { m_Prefab = asset });
                output.AppendToBuffer(plan.Owner, (TEntry)entry.Invoke(new object[] { key }));
            }
        }
    }
}
