using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using SkylinesLink.Application.Context;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    internal static partial class NativeRoadZoningPreflight
    {
        internal readonly struct BlockBefore
        {
            internal readonly bool Left;
            internal readonly Block Geometry;
            internal readonly ulong Blocked;

            internal BlockBefore(bool left, Block geometry, ulong blocked) => (Left, Geometry, Blocked) = (left, geometry, blocked);
        }

        internal readonly struct RegisteredEntrance
        {
            internal readonly Entity Building;
            internal readonly float Position;

            internal RegisteredEntrance(Entity building, float position) => (Building, Position) = (building, position);
        }

        internal sealed class Site
        {
            private readonly RoadInteriorTopology topology;
            private readonly Entity asset;
            private readonly CompositionFlags before, desired;
            private readonly float2 chord;
            private readonly bool? leftHandTraffic;
            private readonly Dictionary<Entity, BlockBefore> blocks;
            private readonly RegisteredEntrance[] entrances;

            internal Site(RoadInteriorTopology topology, Entity asset, CompositionFlags before, CompositionFlags desired, float2 chord,
                bool? leftHandTraffic, Dictionary<Entity, BlockBefore> blocks, RegisteredEntrance[] entrances)
            {
                (this.topology, this.asset, this.before, this.desired, this.chord) = (topology, asset, before, desired, chord);
                (this.leftHandTraffic, this.blocks, this.entrances) = (leftHandTraffic, blocks, entrances);
            }

            internal (string? Sides, bool Cells, bool Entrances) Observe(UpdateSystem update, WorldContextSnapshot scope)
            {
                if (NativeZoneLots.SourceFailure(update, scope, out _) != null) return default;
                var world = update.World;
                var entities = world.EntityManager;
                var road = topology.Road;
                if (!NativeEntityRead.Published(entities, road) || entities.HasComponent<Updated>(road) ||
                    entities.HasComponent<Hidden>(road) || entities.HasComponent<Unity.Entities.Disabled>(road) ||
                    !entities.TryGetComponent<Edge>(road, out var actual) || !actual.Equals(topology.Edge) ||
                    !entities.TryGetComponent<PrefabRef>(road, out var prefab) || prefab.m_Prefab != asset ||
                    !entities.TryGetComponent<NetData>(asset, out var net)) return default;

                entities.TryGetComponent<Upgraded>(road, out var upgrade);
                var toggle = NativeEntityRead.ReadZoningToggle(net.m_SideFlagMask, upgrade.m_Flags);
                if (!toggle.SupportedByAsset) return default;
                if (!upgrade.m_Flags.Equals(desired) || !topology.MatchesLive(entities)) return (toggle.EnabledSides, false, false);
                bool cellsVerified = world.GetExistingSystemManaged<CityConfigurationSystem>()?.leftHandTraffic == leftHandTraffic &&
                    TryReadDirection(entities, road, out var currentChord, out var normal) && chord.Equals(currentChord) && ObserveCells(entities, normal);
                bool entrancesVerified = ReadEntrances(entities, road, out var current) == null && EntrancesPreserved(entrances, current);
                return (toggle.EnabledSides, cellsVerified, entrancesVerified);
            }

            private bool ObserveCells(EntityManager entities, float2 normal)
            {
                var road = topology.Road;
                if (!entities.TryGetBuffer<SubBlock>(road, true, out var registered) || registered.Length > MaximumBlocks) return false;
                bool changedLeft = before.m_Left != desired.m_Left;
                bool changedRight = before.m_Right != desired.m_Right;
                bool closedLeft = (desired.m_Left & Disabled) != 0;
                bool closedRight = (desired.m_Right & Disabled) != 0;
                bool openedLeft = false, openedRight = false;
                var seen = new HashSet<Entity>();
                for (int i = 0; i < registered.Length; i++)
                {
                    var entity = registered[i].m_SubBlock;
                    if (!seen.Add(entity) || NativeZoneLots.RoadEdge(entities, entity) != road ||
                        NativeZoneLots.ReadBlock(entities, entity, out var block, out var cells) != null ||
                        UsesLeftSlot(normal, block.m_Direction, leftHandTraffic) is not bool left) return false;

                    bool existed = blocks.TryGetValue(entity, out var previous);
                    if (existed && previous.Left != left) return false;
                    if (!(left ? changedLeft : changedRight)) continue;
                    bool closed = left ? closedLeft : closedRight;
                    bool sameGrid = existed && previous.Geometry.m_Position.Equals(block.m_Position) &&
                        previous.Geometry.m_Direction.Equals(block.m_Direction) && previous.Geometry.m_Size.Equals(block.m_Size);
                    bool opened = false;
                    for (int index = 0; index < cells.Length; index++)
                    {
                        var state = cells[index].m_State;
                        if ((state & CellFlags.Updating) != 0 || (closed && (state & CellFlags.Blocked) == 0)) return false;
                        if (!closed && BecameAvailable(state, !existed || sameGrid && (previous.Blocked & (1UL << index)) != 0)) opened = true;
                    }
                    if (left) openedLeft |= opened;
                    else openedRight |= opened;
                }
                foreach (var prior in blocks)
                {
                    if ((prior.Value.Left ? changedLeft : changedRight) && !seen.Contains(prior.Key) &&
                        NativeEntityRead.Published(entities, prior.Key)) return false;
                }
                return (!changedLeft || closedLeft || openedLeft) && (!changedRight || closedRight || openedRight);
            }
        }

        internal static bool BecameAvailable(CellFlags state, bool wasBlockedOrAbsent)
        {
            const CellFlags mask = CellFlags.Visible | CellFlags.Blocked | CellFlags.Occupied | CellFlags.Overridden | CellFlags.Updating;
            return wasBlockedOrAbsent && (state & mask) == CellFlags.Visible;
        }

        internal static bool EntrancesPreserved(RegisteredEntrance[] before, RegisteredEntrance[] current)
        {
            int i = 0;
            foreach (var entrance in current)
            {
                if (i == before.Length) break;
                if (entrance.Building != before[i].Building) continue;
                if (entrance.Position != before[i].Position) return false;
                i++;
            }
            return i == before.Length;
        }
    }
}
