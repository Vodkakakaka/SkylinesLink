using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Net;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using ParkingGroup = SkylinesLink.Contracts.EconomyParkingResultV2ParkingGroupsItem;
using FeeSource = SkylinesLink.Contracts.EconomyParkingResultV2ParkingGroupsItemFeeSource;
using ParkingSpace = Game.Routes.ParkingSpace;
using SubObject = Game.Objects.SubObject;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeParkingFees
    {
        private const int MaximumReferences = 1024;
        private const int MaximumObjectDepth = 8;

        private enum FeeScopeKind { Area, Building, Mixed, Unconfirmed }

        internal static EconomyParkingResultV2 Read(EntityManager entities, Entity target, EntityReadQuery query, uint frame)
        {
            bool road = query.ParkingOnRoad;
            using var sources = entities.CreateEntityQuery(ComponentType.ReadOnly<SubLane>(), ComponentType.ReadOnly<SubNet>(),
                ComponentType.ReadOnly<SubObject>(), ComponentType.ReadOnly<ParkingLane>(), ComponentType.ReadOnly<GarageLane>(),
                ComponentType.ReadOnly<ConnectionLane>(), ComponentType.ReadOnly<Updated>(), ComponentType.ReadOnly<PathfindUpdated>(),
                ComponentType.ReadOnly<Owner>(), ComponentType.ReadOnly<CurrentDistrict>(),
                ComponentType.ReadOnly<BorderDistrict>(), ComponentType.ReadOnly<CurrentOverlayDistrict>());
            var writers = sources.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();

            if (road ? !entities.HasComponent<Road>(target) || !entities.HasComponent<Edge>(target) :
                !entities.HasComponent<ParkingFacility>(target) && !entities.HasComponent<ParkingSpace>(target))
                return Unavailable("PARKING_TARGET_MISMATCH");

            var groups = road ? new[] { Group("left"), Group("right"), Group("unspecified") } : new[] { Group("facility") };
            var feeScopes = new (FeeScopeKind Kind, Entity Primary, Entity Overlay)[groups.Length];
            var seen = new HashSet<Entity>();
            int remaining = MaximumReferences;
            if (!ReadLanes(target)) return Unavailable("WORK_LIMIT");
            if (!road)
            {
                var owners = new HashSet<Entity> { target };
                if (entities.TryGetBuffer<SubNet>(target, true, out var networks))
                {
                    if (!Spend(networks.Length)) return Unavailable("WORK_LIMIT");
                    foreach (var net in networks)
                        if (NativeEntityRead.Published(entities, net.m_SubNet) && !ReadLanes(net.m_SubNet))
                            return Unavailable("WORK_LIMIT");
                }
                if (!ReadObjects(target, 0, owners)) return Unavailable("WORK_LIMIT");
            }

            var observations = new List<ParkingGroup>(groups.Length);
            for (int i = 0; i < groups.Length; i++)
            {
                var group = groups[i];
                if (group.ObservedLanes + group.ClosedLanes + group.PendingLanes == 0) continue;
                if (group.ObservedLanes != 0) group.FeeSource = DescribeFeeScope(feeScopes[i]);
                observations.Add(group);
            }
            return new EconomyParkingResultV2Parking {
                Kind = "parking", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                ParkingTarget = new() { Kind = road ? "road" : "facility", Index = target.Index, Version = target.Version },
                SimulationFrame = frame,
                Groups = observations
            };

            bool ReadObjects(Entity root, int depth, HashSet<Entity> owners)
            {
                if (!entities.TryGetBuffer<SubObject>(root, true, out var children) || children.Length == 0) return true;
                if (depth >= MaximumObjectDepth || !Spend(children.Length)) return false;
                foreach (var item in children)
                {
                    var child = item.m_SubObject;
                    if (NativeEntityRead.Published(entities, child) && owners.Add(child) &&
                        (!ReadLanes(child) || !ReadObjects(child, depth + 1, owners))) return false;
                }
                return true;
            }

            bool ReadLanes(Entity root)
            {
                if (!entities.TryGetBuffer<SubLane>(root, true, out var lanes)) return true;
                if (!Spend(lanes.Length)) return false;
                foreach (var entry in lanes)
                {
                    var lane = entry.m_SubLane;
                    if (!NativeEntityRead.Published(entities, lane)) continue;
                    if (entities.TryGetComponent<ParkingLane>(lane, out var parking))
                    {
                        if ((parking.m_Flags & ParkingLaneFlags.VirtualLane) != 0 || !seen.Add(lane)) continue;
                        var side = parking.m_Flags & (ParkingLaneFlags.LeftSide | ParkingLaneFlags.RightSide);
                        Observe(road ? SideIndex(side) : 0, lane, parking.m_ParkingFee,
                            (parking.m_Flags & ParkingLaneFlags.ParkingDisabled) != 0,
                            (side & ParkingLaneFlags.RightSide) != 0);
                    }
                    else if (!road && entities.TryGetComponent<GarageLane>(lane, out var garage) && seen.Add(lane))
                    {
                        if (entities.TryGetComponent<ConnectionLane>(lane, out var connection))
                            Observe(0, lane, garage.m_ParkingFee, (connection.m_Flags & ConnectionLaneFlags.Disabled) != 0, rightSide: false);
                        else groups[0].PendingLanes++;
                    }
                }
                return true;
            }

            void Observe(int groupIndex, Entity lane, ushort fee, bool closed, bool rightSide)
            {
                var group = groups[groupIndex];
                if (entities.HasComponent<Updated>(lane) || entities.HasComponent<PathfindUpdated>(lane))
                    group.PendingLanes++;
                else if (closed) group.ClosedLanes++;
                else
                {
                    ref var current = ref feeScopes[groupIndex];
                    if (current.Kind is not (FeeScopeKind.Mixed or FeeScopeKind.Unconfirmed))
                    {
                        var observed = ReadFeeScope(entities, lane, rightSide);
                        if (group.ObservedLanes == 0 || observed.Kind == FeeScopeKind.Unconfirmed) current = observed;
                        else if (current != observed) current = (FeeScopeKind.Mixed, Entity.Null, Entity.Null);
                    }
                    group.ObservedLanes++;
                    group.MinFee = Math.Min(group.MinFee ?? fee, fee);
                    group.MaxFee = Math.Max(group.MaxFee ?? fee, fee);
                }
            }

            bool Spend(int count) => (remaining -= count) >= 0;
        }

        private static (FeeScopeKind Kind, Entity Primary, Entity Overlay) ReadFeeScope(EntityManager entities, Entity lane, bool rightSide)
        {
            var unknown = (FeeScopeKind.Unconfirmed, Entity.Null, Entity.Null);
            if (!entities.TryGetComponent<Owner>(lane, out var owner) || !NativeEntityRead.Published(entities, owner.m_Owner))
                return unknown;

            // The parking lane update checks the root building before considering the road's district.
            var root = owner.m_Owner;
            for (int depth = 0; entities.TryGetComponent<Owner>(root, out var parent); depth++)
            {
                if (depth >= MaximumObjectDepth || !NativeEntityRead.Published(entities, parent.m_Owner)) return unknown;
                root = parent.m_Owner;
            }
            if (entities.HasComponent<Building>(root)) return (FeeScopeKind.Building, root, Entity.Null);

            Entity district = Entity.Null;
            Entity overlay = Entity.Null;
            if (entities.TryGetComponent<BorderDistrict>(owner.m_Owner, out var border))
                district = rightSide ? border.m_Right : border.m_Left;
            else if (entities.TryGetComponent<CurrentDistrict>(root, out var current))
            {
                district = current.m_District;
                if (entities.TryGetComponent<CurrentOverlayDistrict>(root, out var currentOverlay)) overlay = currentOverlay.m_District;
            }
            if (district != Entity.Null && !NativeEntityRead.Published(entities, district) ||
                overlay != Entity.Null && !NativeEntityRead.Published(entities, overlay)) return unknown;
            return (FeeScopeKind.Area, district, overlay);
        }

        private static FeeSource DescribeFeeScope((FeeScopeKind Kind, Entity Primary, Entity Overlay) scope) => scope.Kind switch
        {
            FeeScopeKind.Building => new EconomyParkingResultV2ParkingGroupsItemFeeSourceBuilding {
                Kind = "building", Building = new() { Index = scope.Primary.Index, Version = scope.Primary.Version }
            },
            FeeScopeKind.Area => new EconomyParkingResultV2ParkingGroupsItemFeeSourceArea {
                Kind = "area",
                District = scope.Primary == Entity.Null ? null : new() { Index = scope.Primary.Index, Version = scope.Primary.Version },
                OverlayDistrict = scope.Overlay == Entity.Null ? null : new() { Index = scope.Overlay.Index, Version = scope.Overlay.Version }
            },
            FeeScopeKind.Mixed => new EconomyParkingResultV2ParkingGroupsItemFeeSourceMixed { Kind = "mixed" },
            _ => new EconomyParkingResultV2ParkingGroupsItemFeeSourceUnconfirmed { Kind = "unconfirmed" }
        };

        private static int SideIndex(ParkingLaneFlags side) => side switch {
            ParkingLaneFlags.LeftSide => 0,
            ParkingLaneFlags.RightSide => 1,
            _ => 2
        };

        private static ParkingGroup Group(string location) => new() { Location = location };
        internal static EconomyParkingResultV2Unavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
