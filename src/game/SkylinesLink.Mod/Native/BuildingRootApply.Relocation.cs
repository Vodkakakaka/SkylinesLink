using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Core;
using Colossal.Entities;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.Triggers;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class BuildingRootApply
    {
        private (FieldInfo Field, MethodInfo Lookup)[]? originalLookups;

        internal Relocation PrepareRelocation(ObjectDefinitionProducer carrier, Entity root,
            NativeBuildingRootCommands.Result generated, EntityCommandBuffer output, Action requireScope) =>
            PrepareOriginal(carrier, root, generated, output, requireScope, upgradeParent: false)!.Value;

        internal void PrepareUpgradeParent(ObjectDefinitionProducer carrier, Entity shadow,
            NativeBuildingRootCommands.Result generated, EntityCommandBuffer output, Action requireScope)
        {
            PrepareOriginal(carrier, shadow, generated, output, requireScope, upgradeParent: true);
        }

        private Relocation? PrepareOriginal(ObjectDefinitionProducer carrier, Entity root,
            NativeBuildingRootCommands.Result generated, EntityCommandBuffer output, Action requireScope, bool upgradeParent)
        {
            requireScope();
            var world = carrier.World;
            var original = generated.Temp.m_Original;
            if (!MainThreadDispatcher.isMainThread || world is not { IsCreated: true } ||
                !ReferenceEquals(world.GetExistingSystemManaged<ObjectDefinitionProducer>(), carrier) ||
                !carrier.CompletionObserved || original == Entity.Null ||
                (upgradeParent ? carrier.CapturedFixedUpgradeOwner != original :
                    carrier.CapturedPrefab != generated.Prefab || carrier.CapturedOriginal != original) ||
                world.GetExistingSystemManaged<ToolSystem>()?.actionMode != GameMode.Game ||
                world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation ||
                originalLookups == null || !output.IsCreated || !output.IsEmpty)
                throw new InvalidOperationException("BUILDING_ORIGINAL_APPLY_SOURCE_UNAVAILABLE");
            if (!DefinitionProducerPatchProbe.ObserveMethods(patchSites, true, "BUILDING_ROOT_APPLY", allowMissingHarmony: true).Qualified)
                throw new InvalidOperationException("BUILDING_ROOT_APPLY_PATCH_UNSUPPORTED");

            var entities = world.EntityManager;
            using var economy = entities.CreateEntityQuery(ComponentType.ReadOnly<EconomyParameterData>());
            entities.CompleteDependencyBeforeRO<EconomyParameterData>();
            if (!economy.TryGetSingleton<EconomyParameterData>(out var parameters))
                throw new InvalidOperationException("BUILDING_RELOCATION_ECONOMY_UNAVAILABLE");
            var frame = simulation.frameIndex;
            var pathEvent = NativeEntityArchetypes.Create(entities,
                new[] { ComponentType.ReadWrite<Event>(), ComponentType.ReadWrite<PathTargetMoved>() });
            using var triggers = new NativeQueue<TriggerAction>(Allocator.TempJob);
            var job = Activator.CreateInstance(execute.DeclaringType!)!;
            object[] readOnly = { true };
            foreach (var binding in originalLookups) binding.Field.SetValue(job, binding.Lookup.Invoke(carrier, readOnly));
            Set("m_EntityType", carrier.GetEntityTypeHandle());
            Set("m_TempType", carrier.GetComponentTypeHandle<Temp>(true));
            Set("m_TransformType", carrier.GetComponentTypeHandle<Transform>(true));
            Set("m_AttachedType", carrier.GetComponentTypeHandle<Attached>(true));
            Set("m_SimulationFrame", frame);
            Set("m_EconomyParameterData", parameters);
            Set("m_PathTargetEventArchetype", pathEvent);
            Set("m_CommandBuffer", output.AsParallelWriter());
            Set("m_TriggerBuffer", triggers.AsParallelWriter());
            carrier.CompleteReadDependencies();
            requireScope();

            var chunk = RequireRoot(entities, root, generated, relocating: !upgradeParent, upgradingParent: upgradeParent);
            Relocation? plan = upgradeParent ? null : Relocation.Read(entities, root, generated, frame, parameters);
            if (upgradeParent && (!NativeEntityRead.Published(entities, original) ||
                !entities.HasComponent<Building>(original) || !entities.TryGetComponent<PrefabRef>(original, out var prefab) ||
                prefab.m_Prefab != generated.Prefab || !entities.TryGetComponent<Transform>(original, out var pose) ||
                !pose.Equals(generated.Transform) || !KeepsBuffer<Game.Net.SubLane>() || !KeepsBuffer<Game.Net.SubNet>() ||
                !KeepsBuffer<Game.Areas.SubArea>() || !KeepsBuffer<Game.Objects.SubObject>()))
                throw new InvalidOperationException("BUILDING_UPGRADE_PARENT_CHANGED");
            execute.Invoke(job, new object[] { chunk, 0, false, default(v128) });
            requireScope();
            if (plan is { } relocation) relocation.RequireCurrent(entities, generated);
            if (simulation.frameIndex != frame || triggers.Count != 0 ||
                !(plan is { } moving ? NativeApplyCommands.MatchesRelocation(output, pathEvent, moving) :
                    NativeApplyCommands.MatchesFixedUpgradeParent(output, entities, root, original, generated.Prefab)))
                throw new InvalidOperationException(upgradeParent ? "BUILDING_UPGRADE_PARENT_COMMANDS_UNCONFIRMED" : "BUILDING_RELOCATION_COMMANDS_UNCONFIRMED");
            return plan;

            bool KeepsBuffer<T>() where T : unmanaged, IBufferElementData =>
                entities.HasBuffer<T>(original) == entities.HasBuffer<T>(root);

            void Set<T>(string name, T value) where T : struct
            {
                var field = fields[name];
                if (field.FieldType != typeof(T)) throw new InvalidOperationException("BUILDING_ROOT_APPLY_FIELD_UNSUPPORTED");
                field.SetValue(job, value);
            }
        }

        private static (FieldInfo, MethodInfo)[]? BindOriginalLookups(IEnumerable<FieldInfo> fields)
        {
            var bindings = new List<(FieldInfo, MethodInfo)>();
            foreach (var field in fields)
            {
                if (!field.FieldType.IsGenericType) continue;
                var type = field.FieldType.GetGenericTypeDefinition();
                var name = type == typeof(ComponentLookup<>) ? nameof(SystemBase.GetComponentLookup) :
                    type == typeof(BufferLookup<>) ? nameof(SystemBase.GetBufferLookup) : null;
                if (name == null) continue;
                if (!field.IsDefined(typeof(ReadOnlyAttribute), false)) return null;
                var method = typeof(SystemBase).GetMethod(name, BindingFlags.Instance | BindingFlags.Public,
                    null, new[] { typeof(bool) }, null)?.MakeGenericMethod(field.FieldType.GetGenericArguments());
                if (method?.ReturnType != field.FieldType) return null;
                bindings.Add((field, method));
            }
            return bindings.Count == 38 ? bindings.ToArray() : null;
        }

        internal readonly struct Relocation
        {
            internal readonly Entity Original, Candidate, Prefab;
            internal readonly Transform From, To;
            internal readonly Elevation? OriginalElevation, DestinationElevation;
            internal readonly Recent? OriginalRecent, DestinationRecent;
            internal readonly int Cost;

            private Relocation(Entity original, Entity candidate, NativeBuildingRootCommands.Result generated, Transform from,
                Elevation? originalElevation, Elevation? destinationElevation, Recent? originalRecent, Recent? destinationRecent)
            {
                Original = original; Candidate = candidate; Prefab = generated.Prefab; From = from; To = generated.Transform;
                OriginalElevation = originalElevation; DestinationElevation = destinationElevation;
                OriginalRecent = originalRecent; DestinationRecent = destinationRecent; Cost = generated.Temp.m_Cost;
            }

            internal static Relocation Read(EntityManager entities, Entity candidate, NativeBuildingRootCommands.Result generated,
                uint frame, EconomyParameterData parameters)
            {
                Entity original = generated.Temp.m_Original;
                if (!CanReadOriginal(entities, original, generated.Prefab, out var from)) throw Changed();
                if (from.Equals(generated.Transform)) throw new InvalidOperationException("BUILDING_RELOCATION_UNCHANGED");
                var recent = Optional<Recent>(entities, original);
                var plan = new Relocation(original, candidate, generated, from, Optional<Elevation>(entities, original),
                    Optional<Elevation>(entities, candidate), recent, RecentAfter(generated.Temp, recent, frame, parameters));
                plan.RequireCurrent(entities, generated);
                return plan;
            }

            internal void RequireCurrent(EntityManager entities, NativeBuildingRootCommands.Result generated)
            {
                RequireRoot(entities, Candidate, generated, relocating: true);
                if (!CanReadOriginal(entities, Original, Prefab, out var from) || !From.Equals(from) ||
                    !Nullable.Equals(OriginalElevation, Optional<Elevation>(entities, Original)) ||
                    !Nullable.Equals(OriginalRecent, Optional<Recent>(entities, Original)) ||
                    !Nullable.Equals(DestinationElevation, Optional<Elevation>(entities, Candidate)) ||
                    !KeepsEmptyBuffer<Game.Net.SubNet>(entities) || !KeepsEmptyBuffer<Game.Net.SubLane>(entities) ||
                    !KeepsEmptyBuffer<Game.Areas.SubArea>(entities) || !KeepsEmptyBuffer<Game.Objects.SubObject>(entities) ||
                    entities.HasComponent<LocalTransformCache>(Original) || entities.HasComponent<LocalTransformCache>(Candidate))
                    throw Changed();
            }

            internal bool Applied(EntityManager entities) => CanReadOriginal(entities, Original, Prefab, out var actual) &&
                actual.Equals(To) && entities.HasComponent<Updated>(Original) && entities.Exists(Candidate) &&
                entities.HasComponent<Disabled>(Candidate) && entities.HasComponent<Deleted>(Candidate) &&
                Nullable.Equals(DestinationElevation, Optional<Elevation>(entities, Original)) &&
                Nullable.Equals(DestinationRecent, Optional<Recent>(entities, Original));

            private static bool CanReadOriginal(EntityManager entities, Entity original, Entity prefab, out Transform pose)
            {
                pose = default;
                return NativeEntityRead.Published(entities, original) && !entities.HasComponent<Disabled>(original) &&
                    !entities.HasComponent<Hidden>(original) && !entities.HasComponent<Owner>(original) &&
                    !entities.HasComponent<Attached>(original) && !entities.HasComponent<Attachment>(original) &&
                    entities.HasComponent<Building>(original) && !entities.HasComponent<Destroyed>(original) &&
                    entities.TryGetComponent<PrefabRef>(original, out var asset) && asset.m_Prefab == prefab &&
                    entities.TryGetComponent(original, out pose);
            }

            private bool KeepsEmptyBuffer<T>(EntityManager entities) where T : unmanaged, IBufferElementData
            {
                bool hasOriginal = entities.TryGetBuffer<T>(Original, true, out var existing);
                bool hasCandidate = entities.TryGetBuffer<T>(Candidate, true, out var candidate);
                return hasOriginal == hasCandidate && (!hasOriginal || existing.Length == 0 && candidate.Length == 0);
            }

            private static T? Optional<T>(EntityManager entities, Entity entity) where T : unmanaged, IComponentData =>
                entities.TryGetComponent<T>(entity, out var value) ? value : null;

            internal static Recent? RecentAfter(Temp temp, Recent? previous, uint frame, EconomyParameterData parameters)
            {
                if (temp.m_Cost == 0) return previous;
                int cost = temp.m_Cost;
                if (previous is { } old)
                {
                    int previousRefund = ObjectUtils.GetRefundAmount(old, frame, parameters);
                    old.m_ModificationFrame = frame;
                    cost = Math.Min(temp.m_Value, checked(cost + old.m_ModificationCost + previousRefund -
                        ObjectUtils.GetRefundAmount(old, frame, parameters)));
                }
                return cost > 0 ? new Recent { m_ModificationFrame = frame, m_ModificationCost = cost } : null;
            }

            private static InvalidOperationException Changed() => new("BUILDING_RELOCATION_SOURCE_UNQUALIFIED");
        }
    }
}
