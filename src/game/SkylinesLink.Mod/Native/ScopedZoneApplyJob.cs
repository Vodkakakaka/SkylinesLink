using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using Colossal.Core;
using Game;
using Game.Common;
using Game.SceneFlow;
using Game.Tools;
using Game.UI;
using Game.UI.InGame;
using Game.Zones;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    internal static class ScopedZoneApplyJob
    {
        internal struct Input : IComponentData { }
        private const BindingFlags InstanceFields = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        private const int MaximumActivePreviews = 256, MaximumBlockCells = 60;
        private static readonly FieldInfo? ToolOutput = typeof(ApplyZonesSystem).GetField("m_ToolOutputBarrier",
            BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        internal static ZonePaintFinished Apply(UpdateSystem update, string operationId, WorldContextSnapshot scope,
            ZonePaintTarget target, Action<Action> applyIfCurrent)
        {
            if (!NativeConstructionBuild.ZoneApply) return Reject("ZONE_APPLY_COMMANDS_UNQUALIFIED");
            if (NativeMenuBindings.ReadyManager(scope) is not { } manager ||
                update.World is not { IsCreated: true } world || !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update) ||
                world.GetExistingSystemManaged<ApplyZonesSystem>() is not { Enabled: true } owner)
                return Reject("ZONE_PAINT_CONTEXT_UNAVAILABLE");
            if (world.GetExistingSystemManaged<GameScreenUISystem>()?.activeScreen != GameScreenUISystem.GameScreen.Main ||
                manager.userInterface?.overlayBindings?.currentlyActiveScreen != OverlayScreen.None ||
                !Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted)
                return Reject("ZONE_PAINT_UI_OR_SAVE_BUSY");
            // The native job replaces a block buffer. An already queued player
            // command can hold an older copy even if its selected cells are disjoint.
            if (ToolOutput?.GetValue(owner) is not ToolOutputBarrier barrier ||
                !ReferenceEquals(barrier, world.GetExistingSystemManaged<ToolOutputBarrier>()))
                return Reject("ZONE_PAINT_TOOL_OUTPUT_UNAVAILABLE");
            if (!NativeEndFrame.QueueEmpty(barrier))
                return Reject("ZONE_PAINT_TOOL_OUTPUT_BUSY");

            var selection = target.Selection;
            var assessed = NativeZoneCells.Assess(update, scope, selection);
            if (assessed is ZonePaintPreflightV2Unavailable unavailable) return Reject(unavailable.Reason);
            if (assessed is not ZonePaintPreflightV2Assessment assessment || assessment.CandidateVersion != target.CandidateVersion)
                return Reject("ZONE_PAINT_CANDIDATE_CHANGED");

            var entities = world.EntityManager;
            Dictionary<Entity, (Entity Original, ulong SelectedCells)>? members = null;
            bool invoked = false, playedBack = false;
            int planned = 0;
            try
            {
                members = PrepareInputs(entities, selection, assessment, target.CandidateVersion);
                foreach (var fact in assessment.Cells) if (fact.Decision == "changeCandidate") planned++;
                using var commands = new EntityCommandBuffer(Allocator.TempJob, PlaybackPolicy.SinglePlayback);
                Prepare(owner, members, commands);
                VerifyCommands(entities, commands, members, (ushort)(selection.TargetId ?? 0));
                applyIfCurrent(() => {
                    invoked = true;
                    commands.Playback(entities);
                    playedBack = true;
                });
                if (!invoked) return Reject("ZONE_PAINT_COMMIT_GUARD_REJECTED");
                int verified = CountVerified(entities, selection, assessment);
                return new ZonePaintFinished(operationId, SubmissionKnowledge.Submitted,
                    verified == planned ? "ZONE_PAINT_VERIFIED" : "ZONE_PAINT_READBACK_INCOMPLETE", planned, verified);
            }
            catch (ZoneApplyRejection error) when (!invoked) { return Reject(error.Message); }
            catch (Exception)
            {
                return invoked ? new ZonePaintFinished(operationId, playedBack ? SubmissionKnowledge.Submitted : SubmissionKnowledge.Unknown,
                    "ZONE_PAINT_UNCONFIRMED", planned) : Reject("ZONE_APPLY_COMMANDS_UNQUALIFIED");
            }
            finally
            {
                if (members != null)
                    foreach (Entity temp in members.Keys)
                        if (entities.Exists(temp)) entities.DestroyEntity(temp);
            }

            ZonePaintFinished Reject(string reason) => new ZonePaintFinished(operationId, SubmissionKnowledge.NotSubmitted, reason);
        }

        // The assessment must be freshly captured by the current game thread.
        internal static Dictionary<Entity, (Entity Original, ulong SelectedCells)> PrepareInputs(EntityManager entities, ZonePaintSelection selection,
            ZonePaintPreflightV2Assessment assessment, string expectedVersion)
        {
            if (!MainThreadDispatcher.isMainThread || !NativeConstructionBuild.ZoneApply) throw Unqualified();
            if (assessment.PartialReason != null || assessment.CandidateVersion == null ||
                assessment.CandidateVersion != expectedVersion || assessment.Scope.InstanceId != selection.InstanceId ||
                assessment.Scope.Generation != selection.Generation || assessment.Target?.Id != selection.TargetId ||
                (assessment.Target?.Prefab.Index ?? 0) != selection.TargetPrefabIndex ||
                (assessment.Target?.Prefab.Version ?? 0) != selection.TargetPrefabVersion ||
                assessment.Overwrite != selection.Overwrite || assessment.Cells.Count is < 1 or > 64)
                throw CandidateChanged();

            var selectedByBlock = new Dictionary<Entity, ulong>();
            foreach (var fact in assessment.Cells)
            {
                if (fact.Decision != "changeCandidate") continue;
                var original = new Entity { Index = (int)fact.Block.Index, Version = (int)fact.Block.Version };
                if (!OriginalUsable(entities, original)) throw CandidateChanged();
                var block = entities.GetComponentData<Block>(original);
                var cells = entities.GetBuffer<Cell>(original, true);
                if (cells.Length is < 1 or > MaximumBlockCells || block.m_Size.x < 1 || block.m_Size.x > ZoneUtils.MAX_ZONE_WIDTH ||
                    block.m_Size.y < 1 || block.m_Size.y > ZoneUtils.MAX_ZONE_DEPTH ||
                    cells.Length != block.m_Size.x * block.m_Size.y ||
                    fact.Column < 0 || fact.Column >= block.m_Size.x || fact.Row < 0 || fact.Row >= block.m_Size.y)
                    throw CandidateChanged();

                int offset = (int)fact.Row * block.m_Size.x + (int)fact.Column;
                var center = ZoneUtils.GetCellPosition(block, new int2((int)fact.Column, (int)fact.Row));
                var (before, decision) = NativeZoneCells.PaintDecision(selection, cells[offset], blockUnavailable: false);
                if (before != fact.Before || decision != fact.Decision || center.x != fact.X || center.z != fact.Z ||
                    block.m_Direction.x != fact.DirectionX || block.m_Direction.y != fact.DirectionZ ||
                    !selection.Contains(center.x, center.z))
                    throw CandidateChanged();
                ulong bit = 1UL << offset;
                selectedByBlock.TryGetValue(original, out ulong mask);
                if ((mask & bit) != 0) throw CandidateChanged();
                selectedByBlock[original] = mask | bit;
            }
            if (selectedByBlock.Count == 0) throw CandidateChanged();
            RequireDisjointPreviews(entities, selectedByBlock);

            var members = new Dictionary<Entity, (Entity Original, ulong SelectedCells)>(selectedByBlock.Count);
            var zone = new ZoneType { m_Index = (ushort)(selection.TargetId ?? 0) };
            try
            {
                foreach (var entry in selectedByBlock)
                {
                    var original = entry.Key;
                    var block = entities.GetComponentData<Block>(original);
                    int count = entities.GetBuffer<Cell>(original, true).Length;
                    var temporary = entities.CreateEntity(ComponentType.ReadWrite<Input>(), ComponentType.ReadWrite<Disabled>(),
                        ComponentType.ReadWrite<Temp>(), ComponentType.ReadWrite<Block>(), ComponentType.ReadWrite<Cell>());
                    members.Add(temporary, (original, entry.Value));
                    entities.SetComponentData(temporary, new Temp(original, 0));
                    entities.SetComponentData(temporary, block);
                    var cells = entities.GetBuffer<Cell>(temporary);
                    cells.ResizeUninitialized(count);
                    for (int i = 0; i < count; i++)
                        cells[i] = (entry.Value & (1UL << i)) != 0 ? new Cell { m_State = CellFlags.Selected, m_Zone = zone } : default;
                }
                return members;
            }
            catch
            {
                foreach (Entity temporary in members.Keys) entities.DestroyEntity(temporary);
                throw;
            }
        }

        private static void RequireDisjointPreviews(EntityManager entities, Dictionary<Entity, ulong> selectedByBlock)
        {
            using var query = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Block>() },
                None = new[] { ComponentType.ReadOnly<Deleted>() }
            });
            if (query.CalculateEntityCount() > MaximumActivePreviews) throw PreviewConflict();
            using var previews = query.ToEntityArray(Allocator.Temp);
            foreach (Entity preview in previews)
            {
                var temp = entities.GetComponentData<Temp>(preview);
                if (!selectedByBlock.TryGetValue(temp.m_Original, out ulong mask)) continue;
                if ((temp.m_Flags & TempFlags.Delete) != 0 || !entities.HasBuffer<Cell>(preview) ||
                    !entities.GetComponentData<Block>(preview).Equals(entities.GetComponentData<Block>(temp.m_Original))) throw PreviewConflict();
                var cells = entities.GetBuffer<Cell>(preview, true);
                if (cells.Length != entities.GetBuffer<Cell>(temp.m_Original, true).Length) throw PreviewConflict();
                for (int offset = 0; offset < cells.Length; offset++)
                    if ((mask & (1UL << offset)) != 0 && (cells[offset].m_State & CellFlags.Selected) != 0) throw PreviewConflict();
            }
        }

        internal static int CountVerified(EntityManager entities, ZonePaintSelection selection, ZonePaintPreflightV2Assessment assessment)
        {
            int verified = 0;
            foreach (var fact in assessment.Cells)
            {
                if (fact.Decision != "changeCandidate") continue;
                var original = new Entity { Index = (int)fact.Block.Index, Version = (int)fact.Block.Version };
                if (!OriginalUsable(entities, original) || !entities.HasComponent<Updated>(original)) continue;
                var block = entities.GetComponentData<Block>(original);
                var cells = entities.GetBuffer<Cell>(original, true);
                if (fact.Column >= block.m_Size.x || fact.Row >= block.m_Size.y || cells.Length != block.m_Size.x * block.m_Size.y) continue;
                var position = new int2((int)fact.Column, (int)fact.Row);
                var center = ZoneUtils.GetCellPosition(block, position);
                if (center.x == fact.X && center.z == fact.Z && block.m_Direction.x == fact.DirectionX &&
                    block.m_Direction.y == fact.DirectionZ && cells[position.y * block.m_Size.x + position.x].m_Zone.m_Index == (selection.TargetId ?? 0))
                    verified++;
            }
            return verified;
        }

        internal static void Prepare(SystemBase owner, IReadOnlyDictionary<Entity, (Entity Original, ulong SelectedCells)> originalByTemporary,
            EntityCommandBuffer output)
        {
            if (!MainThreadDispatcher.isMainThread || !output.IsCreated || originalByTemporary.Count is < 1 or > 64 ||
                !NativeConstructionBuild.ZoneApply) throw Unqualified();

            var entities = owner.EntityManager;
            using var query = entities.CreateEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Input>(), ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Block>(), ComponentType.ReadOnly<Cell>() },
                None = new[] { ComponentType.ReadOnly<Deleted>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
            RequireMembers(entities, query, originalByTemporary);

            // The original consumer is scheduled against this exact query and
            // emits into this caller's buffer. No game system or barrier is updated.
            var type = typeof(ApplyZonesSystem).GetNestedType("HandleTempEntitiesJob", BindingFlags.NonPublic) ?? throw Unqualified();
            var onUpdate = typeof(ApplyZonesSystem).GetMethod("OnUpdate", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (!type.IsValueType || !typeof(IJobChunk).IsAssignableFrom(type) || type.GetFields(InstanceFields).Length != 7 || onUpdate == null)
                throw Unqualified();
            var methods = new List<MethodBase>(type.GetMethods(InstanceFields | BindingFlags.NonPublic)) { onUpdate };
            if (!DefinitionProducerPatchProbe.ObserveMethods(methods.ToArray(), type.GetMethod("Execute", InstanceFields) != null,
                "ZONE_APPLY", allowMissingHarmony: true).Qualified)
                throw Unqualified();
            var run = typeof(JobChunkExtensions).GetMethod("Run", BindingFlags.Public | BindingFlags.Static);
            if (run == null || !run.IsGenericMethodDefinition || run.GetGenericArguments().Length != 1 ||
                run.GetParameters().Length != 2 || run.GetParameters()[1].ParameterType != typeof(EntityQuery)) throw Unqualified();

            entities.CompleteDependencyBeforeRO<Cell>();
            entities.CompleteDependencyBeforeRO<Temp>();
            entities.CompleteDependencyBeforeRO<Hidden>();
            object job = Activator.CreateInstance(type) ?? throw Unqualified();
            Set("m_EntityType", owner.GetEntityTypeHandle());
            Set("m_TempType", owner.GetComponentTypeHandle<Temp>(true));
            Set("m_ZoneCellType", owner.GetBufferTypeHandle<Cell>(true));
            Set("m_HiddenData", owner.GetComponentLookup<Hidden>(true));
            Set("m_Cells", owner.GetBufferLookup<Cell>(true));
            Set("m_AppliedTypes", new ComponentTypeSet(ComponentType.ReadWrite<Applied>(), ComponentType.ReadWrite<Created>(),
                ComponentType.ReadWrite<Updated>()));
            Set("m_CommandBuffer", output.AsParallelWriter());
            run.MakeGenericMethod(type).Invoke(null, new object[] { job, query });

            void Set<T>(string name, T value) where T : struct
            {
                var field = type.GetField(name, InstanceFields);
                if (field?.FieldType != typeof(T)) throw Unqualified();
                field.SetValue(job, value);
            }
        }

        private static void RequireMembers(EntityManager entities, EntityQuery query,
            IReadOnlyDictionary<Entity, (Entity Original, ulong SelectedCells)> expected)
        {
            if (query.CalculateEntityCount() != expected.Count) throw Unqualified();
            using var items = query.ToEntityArray(Allocator.Temp);
            var originals = new HashSet<Entity>();
            foreach (Entity temp in items)
            {
                if (!expected.TryGetValue(temp, out var member) || member.Original == Entity.Null || !originals.Add(member.Original) ||
                    !OriginalUsable(entities, member.Original)) throw Unqualified();
                var identity = entities.GetComponentData<Temp>(temp);
                if (identity.m_Original != member.Original || identity.m_Flags != 0) throw Unqualified();
                var source = entities.GetBuffer<Cell>(member.Original, true);
                var preview = entities.GetBuffer<Cell>(temp, true);
                if (source.Length is < 1 or > MaximumBlockCells || preview.Length != source.Length) throw Unqualified();
            }
        }

        internal static void VerifyCommands(EntityManager entities, EntityCommandBuffer output,
            IReadOnlyDictionary<Entity, (Entity Original, ulong SelectedCells)> originalByTemporary, ushort targetZone)
        {
            var abi = NativeDefinitionCommands.Abi.ForZoneApply();
            object proxy = abi.Constructor.Invoke(new object[] { output });
            var commands = (Array)abi.Commands.GetValue(proxy)!;
            if (commands.Length != 3 * originalByTemporary.Count) throw Unqualified();
            var cells = new Dictionary<Entity, ulong>(originalByTemporary.Count);
            var updates = new HashSet<Entity>();
            foreach (var member in originalByTemporary.Values)
            {
                cells.Add(member.Original, member.SelectedCells);
                updates.Add(member.Original);
            }
            var deletes = new HashSet<Entity>(originalByTemporary.Keys);
            var layout = new NativeDefinitionCommands.BufferCommandLayout<Cell>(abi);
            if (layout.InlineCapacity != MaximumBlockCells) throw Unqualified();
            foreach (object command in commands)
            {
                if (abi.Int(command, "BatchCount") != 1) throw Unqualified();
                var entity = (Entity)abi.Value(command, "Entity", typeof(Entity));
                Type component = TypeManager.GetType((TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex)));
                string? kind = Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!);
                if (kind == "SetBuffer" && command.GetType() == abi.Buffer && component == typeof(Cell) &&
                    cells.TryGetValue(entity, out ulong selected) && cells.Remove(entity))
                {
                    var header = layout.BorrowHeader(command, abi.Int(command, "TotalSizeInBytes"), abi, allowEntityReferences: false);
                    VerifyCells(entities.GetBuffer<Cell>(entity, true), header, layout.Stride, selected, targetZone);
                    continue;
                }
                if (kind == "AddComponent" && command.GetType() == abi.Component &&
                    (component == typeof(Updated) && updates.Remove(entity) || component == typeof(Deleted) && deletes.Remove(entity))) continue;
                throw Unqualified();
            }
        }

        private static void VerifyCells(DynamicBuffer<Cell> original, IntPtr header, int stride, ulong selected, ushort targetZone)
        {
            int count = original.Length;
            if (count is < 1 or > MaximumBlockCells || selected == 0 || (selected >> count) != 0 ||
                Marshal.ReadIntPtr(header) != IntPtr.Zero || Marshal.ReadInt32(header, 8) != count ||
                Marshal.ReadInt32(header, 12) != MaximumBlockCells) throw BufferMismatch();

            // The job replaces the whole buffer. Prove the exact change before playback.
            var data = IntPtr.Add(header, NativeDefinitionCommands.BufferCommandLayout<Cell>.HeaderSize);
            for (int index = 0; index < count; index++)
            {
                var proposed = Marshal.PtrToStructure<Cell>(IntPtr.Add(data, index * stride));
                if (!MatchesCell(original[index], proposed, (selected & (1UL << index)) != 0, targetZone))
                    throw BufferMismatch();
            }
        }

        internal static bool MatchesCell(Cell before, Cell after, bool selected, ushort targetZone) =>
            before.m_State == after.m_State && before.m_Height == after.m_Height &&
            after.m_Zone.m_Index == (selected ? targetZone : before.m_Zone.m_Index);

        private static bool OriginalUsable(EntityManager entities, Entity entity) => entities.Exists(entity) &&
            entities.HasComponent<Block>(entity) && entities.HasBuffer<Cell>(entity) &&
            !entities.HasComponent<Temp>(entity) && !entities.HasComponent<Hidden>(entity) &&
            !entities.HasComponent<Disabled>(entity) && !entities.HasComponent<Deleted>(entity);

        private sealed class ZoneApplyRejection : InvalidOperationException
        {
            internal ZoneApplyRejection(string code) : base(code) { }
        }

        private static ZoneApplyRejection CandidateChanged() => new ZoneApplyRejection("ZONE_PAINT_CANDIDATE_CHANGED");
        private static ZoneApplyRejection PreviewConflict() => new ZoneApplyRejection("ZONE_PAINT_PREVIEW_CONFLICT");
        private static ZoneApplyRejection BufferMismatch() => new ZoneApplyRejection("ZONE_PAINT_BUFFER_MISMATCH");
        private static ZoneApplyRejection Unqualified() => new ZoneApplyRejection("ZONE_APPLY_COMMANDS_UNQUALIFIED");
    }
}
