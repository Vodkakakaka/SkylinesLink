using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Game.Rendering;
using Game.Simulation;
using Game.Tools;
using Unity.Entities;
using Edge = Game.Net.Edge;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeApplyCommands
    {
        private static readonly Type? TypeSetView = typeof(EntityCommandBuffer)
            .GetNestedType("EntityMultipleComponentsCommandView", BindingFlags.NonPublic);

        internal static bool MatchesRoad(EntityCommandBuffer buffer, EntityManager entities, RoadApplyScope scope,
            ComponentTypeSet created, ComponentTypeSet updated, uint frame)
        {
            if (TypeSetView == null || !buffer.IsCreated || buffer.IsEmpty) return false;
            var abi = NativeDefinitionCommands.Abi.ForRoadDefinitions();
            var view = abi.Constructor.Invoke(new object[] { buffer });
            var commands = (Array)abi.Commands.GetValue(view)!;
            var expected = scope.Members;
            var originals = scope.Originals;
            var splitNodes = scope.Splits;
            var recentChanges = scope.RecentChanges;
            int edits = originals?.Count ?? 0;
            if (commands.Length < expected.Count * 2 || commands.Length > expected.Count * 3 + edits * 20 + (splitNodes?.Count ?? 0)) return false;
            var progress = new Dictionary<Entity, int>(expected.Count);
            var replaced = splitNodes == null ? null : new HashSet<Entity>();
            var completedUpdates = edits == 0 ? null : new HashSet<Entity>();
            var updatedComponents = edits == 0 ? null : new HashSet<(Entity, TypeIndex)>();
            foreach (object command in commands)
            {
                if (command.GetType() != abi.Component && command.GetType() != TypeSetView) return false;
                var entity = (Entity)abi.Value(command, "Entity", typeof(Entity));
                if (abi.Int(command, "BatchCount") != 1 ||
                    abi.Int(command, "IdentityIndex") != 0 || abi.Int(command, "SortKey") < 0 ||
                    abi.Int(command, "TotalSizeInBytes") is <= 0 or > 2048) return false;
                string? kind = Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!);
                if (!expected.TryGetValue(entity, out var temp))
                {
                    if (splitNodes?.ContainsKey(entity) == true)
                    {
                        if (!IsDeleted(abi, command, kind) || !replaced!.Add(entity)) return false;
                        continue;
                    }
                    if (originals == null || !originals.TryGetValue(entity, out var staged) || completedUpdates!.Contains(entity)) return false;
                    if (TypeSet(abi, command, kind, "AddMultipleComponents", updated)) completedUpdates.Add(entity);
                    else if (command.GetType() != abi.Component ||
                        !MatchExistingRoadComponent(abi, command, kind, entities, entity, staged, recentChanges, updatedComponents!)) return false;
                    continue;
                }
                progress.TryGetValue(entity, out int step);
                if (scope.Destination(entity) != entity)
                {
                    if (step != 0 || !IsDeleted(abi, command, kind)) return false;
                    progress[entity] = 1;
                    continue;
                }
                int applied = temp.m_Cost > 0 ? 2 : 1;
                if (step == 0)
                {
                    if (!Component<Temp>(abi, command, kind, "RemoveComponent", bytes: 0) ||
                        abi.Value(command, "ComponentValue", typeof(object)) != null) return false;
                }
                else if (step < applied)
                {
                    if (!Component<Recent>(abi, command, kind, "AddComponent", TypeManager.GetTypeInfo<Recent>().TypeSize) ||
                        abi.Value(command, "ComponentValue", typeof(object)) is not Recent value ||
                        value.m_ModificationFrame != frame || value.m_ModificationCost != temp.m_Cost) return false;
                }
                else if (step == applied)
                {
                    if (!TypeSet(abi, command, kind, "AddMultipleComponents", created)) return false;
                }
                else return false;
                progress[entity] = step + 1;
            }
            foreach (var member in expected)
                if (!progress.TryGetValue(member.Key, out int steps) ||
                    steps != (scope.Destination(member.Key) != member.Key ? 1 : member.Value.m_Cost > 0 ? 3 : 2)) return false;
            if (splitNodes != null && replaced!.Count != splitNodes.Count) return false;
            if (originals != null)
                foreach (var original in originals.Keys)
                    if (!completedUpdates!.Contains(original) || !updatedComponents!.Contains((original, TypeManager.GetTypeIndex<PrefabRef>())) ||
                        (entities.HasComponent<Node>(original) ? !updatedComponents.Contains((original, TypeManager.GetTypeIndex<Node>())) :
                            !updatedComponents.Contains((original, TypeManager.GetTypeIndex<Edge>())) ||
                            !updatedComponents.Contains((original, TypeManager.GetTypeIndex<Curve>())))) return false;
            if (recentChanges != null)
                foreach (var pair in recentChanges)
                    if ((pair.Value.Before.HasValue || pair.Value.After.HasValue) !=
                        updatedComponents!.Contains((pair.Key, TypeManager.GetTypeIndex<Recent>()))) return false;
            return true;
        }

        private static bool IsDeleted(NativeDefinitionCommands.Abi abi, object command, string? kind) =>
            Component<Deleted>(abi, command, kind, "AddComponent", bytes: 0) && abi.Value(command, "ComponentValue", typeof(object)) == null;

        internal static bool MatchesZoning(EntityCommandBuffer buffer, EntityManager entities, Entity staged, Entity original,
            ComponentTypeSet updated, CompositionFlags desired, NativeRoadQuote.ZoningPrice price)
        {
            if (TypeSetView == null || !buffer.IsCreated || buffer.IsEmpty) return false;
            var abi = NativeDefinitionCommands.Abi.ForRoadDefinitions();
            var proxy = abi.Constructor.Invoke(new object[] { buffer });
            var commands = (Array)abi.Commands.GetValue(proxy)!;
            if (commands.Length < 6 || commands.Length > (price.WritesRecent ? 12 : 11)) return false;
            bool marked = false, deleted = false;
            var seen = new HashSet<TypeIndex>();
            foreach (object command in commands)
            {
                var view = command.GetType();
                if (view != abi.Component && view != abi.Buffer && view != TypeSetView ||
                    abi.Int(command, "BatchCount") != 1 || abi.Int(command, "IdentityIndex") != 0 ||
                    abi.Int(command, "SortKey") < 0 || abi.Int(command, "TotalSizeInBytes") is <= 0 or > 2048)
                    return false;
                var entity = (Entity)abi.Value(command, "Entity", typeof(Entity));
                string? kind = Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!);
                if (entity == staged)
                {
                    if (!marked || deleted || !IsDeleted(abi, command, kind)) return false;
                    deleted = true;
                    continue;
                }
                if (entity != original || marked) return false;
                if (TypeSet(abi, command, kind, "AddMultipleComponents", updated))
                {
                    marked = true;
                    continue;
                }
                var index = (TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex));
                if (!seen.Add(index)) return false;
                var type = TypeManager.GetType(index);
                if (view == abi.Buffer && type == typeof(SubReplacement) && kind == "SetBuffer")
                {
                    if (!entities.TryGetBuffer<SubReplacement>(original, true, out var replacements) || replacements.Length > 32)
                        return false;
                    var rows = new SubReplacement[replacements.Length];
                    for (int i = 0; i < rows.Length; i++) rows[i] = replacements[i];
                    NativeDefinitionCommands.RequireRoadReplacements(command, abi.Int(command, "TotalSizeInBytes"), abi, rows);
                    continue;
                }
                if (view != abi.Component || (bool)abi.Value(command, "ValueRequiresEntityFixup", typeof(bool))) return false;
                var value = abi.Value(command, "ComponentValue", typeof(object));
                if (type == typeof(Upgraded))
                {
                    bool prior = entities.HasComponent<Upgraded>(original);
                    if (!ZoningUpgradeCommandMatches(kind, prior, value, desired)) return false;
                }
                else if (type == typeof(Recent))
                {
                    if (!price.WritesRecent || !RecentCommandMatches(kind, value, price.Before, price.After)) return false;
                }
                else if (kind != "SetComponent" ||
                    !(type == typeof(PrefabRef) && Same<PrefabRef>() ||
                      type == typeof(Edge) && Same<Edge>() || type == typeof(Curve) && Same<Curve>() ||
                      type == typeof(Elevation) && Same<Elevation>() || type == typeof(Road) && Same<Road>() ||
                      type == typeof(NetCustomColorVariation) && Same<NetCustomColorVariation>())) return false;

                bool Same<T>() where T : unmanaged, IComponentData =>
                    value is T proposed && entities.TryGetComponent<T>(original, out var current) && proposed.Equals(current);
            }
            return marked && deleted && seen.Contains(TypeManager.GetTypeIndex<PrefabRef>()) &&
                seen.Contains(TypeManager.GetTypeIndex<Edge>()) && seen.Contains(TypeManager.GetTypeIndex<Curve>()) &&
                seen.Contains(TypeManager.GetTypeIndex<Upgraded>()) && seen.Contains(TypeManager.GetTypeIndex<Recent>()) == price.WritesRecent &&
                seen.Contains(TypeManager.GetTypeIndex<SubReplacement>()) == entities.HasBuffer<SubReplacement>(original);
        }

        internal static bool RecentCommandMatches(string? kind, object? value, Recent? before, Recent? after) =>
            after is { } expected
                ? kind == (before.HasValue ? "SetComponent" : "AddComponent") &&
                    value is Recent observed && observed.m_ModificationFrame == expected.m_ModificationFrame &&
                    observed.m_ModificationCost == expected.m_ModificationCost
                : before.HasValue && kind == "RemoveComponent" && value == null;

        internal static bool ZoningUpgradeCommandMatches(string? kind, bool prior, object? value, CompositionFlags desired) =>
            desired == default ? prior && kind == "RemoveComponent" && value == null :
                kind == (prior ? "SetComponent" : "AddComponent") && value is Upgraded upgrade && upgrade.m_Flags == desired;

        private static bool MatchExistingRoadComponent(NativeDefinitionCommands.Abi abi, object command, string? kind,
            EntityManager entities, Entity original, Entity staged,
            Dictionary<Entity, (Recent? Before, Recent? After)>? recentChanges, HashSet<(Entity, TypeIndex)> seen)
        {
            if (kind is not ("SetComponent" or "AddComponent" or "RemoveComponent") ||
                (bool)abi.Value(command, "ValueRequiresEntityFixup", typeof(bool))) return false;
            var index = (TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex));
            var type = TypeManager.GetType(index);
            bool node = entities.HasComponent<Node>(staged);
            bool allowed = type == typeof(PrefabRef) || type == typeof(Upgraded) || type == typeof(Game.Common.Native) ||
                type == typeof(Road) || type == typeof(LandValue) || type == typeof(TramTrack) || type == typeof(Game.Net.Pollution) ||
                (node ? type == typeof(Node) || type == typeof(LocalConnect) || type == typeof(TrafficLights) || type == typeof(Orphan) ||
                    type == typeof(Standalone) || type == typeof(TrainTrack) || type == typeof(Waterway) || type == typeof(Marker) :
                    type == typeof(Edge) || type == typeof(Curve) || type == typeof(NetCustomColorVariation) || type == typeof(Elevation) ||
                    type == typeof(Recent));
            if (!allowed || !seen.Add((original, index))) return false;
            var value = abi.Value(command, "ComponentValue", typeof(object));
            if (type == typeof(Node)) return ExactValue<Node>();
            if (type == typeof(Edge)) return ExactValue<Edge>();
            if (type == typeof(Curve)) return ExactValue<Curve>();
            if (type == typeof(PrefabRef)) return ExactValue<PrefabRef>();
            if (type == typeof(Upgraded)) return OptionalValue<Upgraded>(allowRemoval: false);
            if (type == typeof(Elevation)) return OptionalValue<Elevation>();
            if (type == typeof(NetCustomColorVariation)) return OptionalValue<NetCustomColorVariation>();
            if (type == typeof(Road))
            {
                bool hasPrior = entities.TryGetComponent<Road>(original, out var prior);
                bool hasStaged = entities.TryGetComponent<Road>(staged, out var proposed);
                return RoadCommandMatches(kind, value, hasPrior ? prior : null, hasStaged ? proposed : null);
            }
            if (kind == "RemoveComponent" && (type == typeof(TrafficLights) || type == typeof(LocalConnect))) return false;
            if (type == typeof(Recent))
                return recentChanges != null && recentChanges.TryGetValue(original, out var change) &&
                    RecentCommandMatches(kind, value, change.Before, change.After);
            return kind != "RemoveComponent" || value == null;

            bool ExactValue<T>() where T : unmanaged, IComponentData => kind == "SetComponent" &&
                value is T typed && typed.Equals(entities.GetComponentData<T>(staged));

            bool OptionalValue<T>(bool allowRemoval = true) where T : unmanaged, IComponentData
            {
                bool prior = entities.HasComponent<T>(original);
                return entities.TryGetComponent<T>(staged, out var proposed)
                    ? kind == (prior ? "SetComponent" : "AddComponent") && value is T observed && observed.Equals(proposed)
                    : allowRemoval && prior && kind == "RemoveComponent" && value == null;
            }
        }

        private static bool RoadCommandMatches(string? kind, object? value, Road? prior, Road? proposed)
        {
            if (proposed is not { } planned) return prior.HasValue && kind == "RemoveComponent" && value == null;
            if (prior is { } live)
            {
                live.m_Flags = planned.m_Flags;
                return kind == "SetComponent" && value is Road updated && updated.Equals(live);
            }
            return kind == "AddComponent" && value is Road created && created.Equals(planned);
        }

        internal static int MatchObject(EntityCommandBuffer buffer, Entity root, int cost, uint frame, bool removeInterpolated,
            ComponentTypeSet temporary, ComponentTypeSet created)
        {
            if (TypeSetView == null || !buffer.IsCreated || buffer.IsEmpty) return 0;
            var abi = NativeDefinitionCommands.Abi.ForDirectObjectApply();
            var view = abi.Constructor.Invoke(new object[] { buffer });
            var commands = (Array)abi.Commands.GetValue(view)!;
            if (commands.Length != 2 + (removeInterpolated ? 1 : 0) + (cost > 0 ? 1 : 0)) return 0;
            int step = 0;
            foreach (object command in commands)
            {
                if (command.GetType() != abi.Component && command.GetType() != TypeSetView) return 0;
                if (abi.Int(command, "SortKey") != 0 || abi.Int(command, "BatchCount") != 1 ||
                    abi.Int(command, "IdentityIndex") != 0 || abi.Int(command, "TotalSizeInBytes") is <= 0 or > 2048 ||
                    (Entity)abi.Value(command, "Entity", typeof(Entity)) != root) return 0;
                string? kind = Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!);
                if (step == 0)
                {
                    if (!TypeSet(abi, command, kind, "RemoveMultipleComponents", temporary)) return 0;
                }
                else if (step == commands.Length - 1)
                {
                    if (!TypeSet(abi, command, kind, "AddMultipleComponents", created)) return 0;
                }
                else if (step == 1 && removeInterpolated)
                {
                    if (!Component<InterpolatedTransform>(abi, command, kind, "RemoveComponent", bytes: 0) ||
                        abi.Value(command, "ComponentValue", typeof(object)) != null) return 0;
                }
                else if (!Component<Recent>(abi, command, kind, "AddComponent", TypeManager.GetTypeInfo<Recent>().TypeSize) ||
                    abi.Value(command, "ComponentValue", typeof(object)) is not Recent recent ||
                    recent.m_ModificationFrame != frame || recent.m_ModificationCost != cost) return 0;
                step++;
            }
            return step;
        }

        internal static bool MatchesRelocation(EntityCommandBuffer buffer, EntityArchetype pathEvent, BuildingRootApply.Relocation plan)
        {
            if (!pathEvent.Valid || !buffer.IsCreated || buffer.IsEmpty) return false;
            var abi = NativeDefinitionCommands.Abi.ForDirectObjectApply();
            var view = abi.Constructor.Invoke(new object[] { buffer });
            var commands = (Array)abi.Commands.GetValue(view)!;
            bool changesElevation = plan.OriginalElevation.HasValue || plan.DestinationElevation.HasValue;
            bool changesRecent = plan.Cost != 0 && (plan.OriginalRecent.HasValue || plan.DestinationRecent.HasValue);
            if (commands.Length != 5 + (changesElevation ? 1 : 0) + (changesRecent ? 1 : 0)) return false;
            int next = 0;
            if (changesElevation && !MatchesChange(plan.OriginalElevation, plan.DestinationElevation)) return false;
            if (!MatchValue("SetComponent", plan.Original, plan.To)) return false;

            object birth = commands.GetValue(next++)!;
            if (!ValidHeader(birth) || birth.GetType() != abi.Create || Kind(birth) != "CreateEntity" ||
                !((EntityArchetype)abi.Value(birth, "EntityArchetype", typeof(EntityArchetype))).Equals(pathEvent)) return false;
            int eventIndex = abi.Int(birth, "EntityIdentityIndex");
            object writeEvent = commands.GetValue(next++)!;
            if (eventIndex >= 0 || !ValidHeader(writeEvent) || writeEvent.GetType() != abi.Component ||
                abi.Int(writeEvent, "IdentityIndex") != 0 ||
                ((Entity)abi.Value(writeEvent, "Entity", typeof(Entity))).Index != eventIndex ||
                !Component<PathTargetMoved>(abi, writeEvent, Kind(writeEvent), "SetComponent", TypeManager.GetTypeInfo<PathTargetMoved>().TypeSize) ||
                abi.Value(writeEvent, "ComponentValue", typeof(object)) is not PathTargetMoved moved ||
                !moved.Equals(new PathTargetMoved(plan.Original, plan.From.m_Position, plan.To.m_Position))) return false;

            if (changesRecent && !MatchesChange(plan.OriginalRecent, plan.DestinationRecent)) return false;
            return MatchMarker<Updated>("AddComponent", plan.Original) && MatchMarker<Deleted>("AddComponent", plan.Candidate);

            bool MatchesChange<T>(T? before, T? after) where T : unmanaged, IComponentData => after is { } value
                ? MatchValue(before.HasValue ? "SetComponent" : "AddComponent", plan.Original, value)
                : MatchMarker<T>("RemoveComponent", plan.Original);

            bool MatchValue<T>(string kind, Entity target, T expected) where T : unmanaged, IComponentData
            {
                object command = commands.GetValue(next++)!;
                return MatchesTarget(command, target) && Component<T>(abi, command, Kind(command), kind, TypeManager.GetTypeInfo<T>().TypeSize) &&
                    abi.Value(command, "ComponentValue", typeof(object)) is T actual && actual.Equals(expected);
            }

            bool MatchMarker<T>(string kind, Entity target) where T : unmanaged, IComponentData
            {
                object command = commands.GetValue(next++)!;
                return MatchesTarget(command, target) && Component<T>(abi, command, Kind(command), kind, bytes: 0) &&
                    abi.Value(command, "ComponentValue", typeof(object)) == null;
            }

            bool MatchesTarget(object command, Entity entity) => ValidHeader(command) && command.GetType() == abi.Component &&
                abi.Int(command, "IdentityIndex") == 0 && (Entity)abi.Value(command, "Entity", typeof(Entity)) == entity;
            bool ValidHeader(object command) => abi.Int(command, "SortKey") == 0 && abi.Int(command, "BatchCount") == 1 &&
                abi.Int(command, "TotalSizeInBytes") is > 0 and <= 2048;
            string? Kind(object command) => Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!);
        }

        internal static bool MatchesFixedUpgradeParent(EntityCommandBuffer buffer, EntityManager entities, Entity shadow, Entity parent, Entity prefab)
        {
            if (!buffer.IsCreated || buffer.IsEmpty) return false;
            var abi = NativeDefinitionCommands.Abi.ForDirectObjectApply();
            var commands = (Array)abi.Commands.GetValue(abi.Constructor.Invoke(new object[] { buffer }))!;
            if (commands.Length is < 3 or > 6) return false;
            int next = 0;
            return MatchValue(parent, new PrefabRef { m_Prefab = prefab }) &&
                Preserves<Game.Rendering.MeshColorVariation>() && Preserves<Game.Objects.Elevation>() &&
                Preserves<LocalTransformCache>() &&
                MatchMarker<Updated>(parent) && MatchMarker<Deleted>(shadow) && next == commands.Length;

            bool Preserves<T>() where T : unmanaged, IComponentData
            {
                bool present = entities.TryGetComponent<T>(parent, out var before);
                return present == entities.TryGetComponent<T>(shadow, out var after) &&
                    (!present || before.Equals(after) && MatchValue(parent, before));
            }

            bool MatchValue<T>(Entity target, T expected) where T : unmanaged, IComponentData =>
                Take(target) is { } command && Component<T>(abi, command, Kind(command), "SetComponent", TypeManager.GetTypeInfo<T>().TypeSize) &&
                abi.Value(command, "ComponentValue", typeof(object)) is T actual && actual.Equals(expected);

            bool MatchMarker<T>(Entity target) where T : unmanaged, IComponentData =>
                Take(target) is { } command && Component<T>(abi, command, Kind(command), "AddComponent", bytes: 0) &&
                abi.Value(command, "ComponentValue", typeof(object)) == null;

            object? Take(Entity target)
            {
                if (next >= commands.Length) return null;
                var command = commands.GetValue(next++)!;
                return command.GetType() == abi.Component && abi.Int(command, "BatchCount") == 1 &&
                    abi.Int(command, "SortKey") == 0 && abi.Int(command, "IdentityIndex") == 0 &&
                    abi.Int(command, "TotalSizeInBytes") is > 0 and <= 2048 &&
                    (Entity)abi.Value(command, "Entity", typeof(Entity)) == target ? command : null;
            }

            string? Kind(object command) => Enum.GetName(abi.CommandType.FieldType, abi.CommandType.GetValue(command)!);
        }

        private static bool TypeSet(NativeDefinitionCommands.Abi abi, object command, string? kind, string expectedKind,
            ComponentTypeSet expected)
        {
            if (command.GetType() != TypeSetView || kind != expectedKind) return false;
            var actual = (ComponentTypeSet)abi.Value(command, "TypeSet", typeof(ComponentTypeSet));
            if (actual.Length != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++)
                if (actual.GetTypeIndex(i) != expected.GetTypeIndex(i)) return false;
            return true;
        }

        private static bool Component<T>(NativeDefinitionCommands.Abi abi, object command, string? kind, string expectedKind, int bytes)
            where T : unmanaged, IComponentData =>
            command.GetType() == abi.Component && kind == expectedKind &&
            (TypeIndex)abi.Value(command, "ComponentTypeIndex", typeof(TypeIndex)) == TypeManager.GetTypeIndex<T>() &&
            (short)abi.Value(command, "ComponentSize", typeof(short)) == bytes &&
            !(bool)abi.Value(command, "ValueRequiresEntityFixup", typeof(bool));
    }
}
