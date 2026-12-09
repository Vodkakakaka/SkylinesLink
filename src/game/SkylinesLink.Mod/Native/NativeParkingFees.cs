using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using ParkingGroup = SkylinesLink.Contracts.EconomyParkingResultParkingGroupsItem;
using ParkingFacility = Game.Buildings.ParkingFacility;
using ParkingSpace = Game.Routes.ParkingSpace;
using SubObject = Game.Objects.SubObject;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeParkingFees
    {
        private const int MaximumReferences = 1024;
        private const int MaximumObjectDepth = 8;

        internal static EconomyParkingResult Read(EntityManager entities, Entity target, EntityReadQuery query, uint frame)
        {
            bool road = query.ParkingOnRoad;
            using var sources = entities.CreateEntityQuery(ComponentType.ReadOnly<SubLane>(), ComponentType.ReadOnly<SubNet>(),
                ComponentType.ReadOnly<SubObject>(), ComponentType.ReadOnly<ParkingLane>(), ComponentType.ReadOnly<GarageLane>(),
                ComponentType.ReadOnly<ConnectionLane>(), ComponentType.ReadOnly<Updated>(), ComponentType.ReadOnly<PathfindUpdated>());
            var writers = sources.GetDependency();
            if (!writers.IsCompleted) return Unavailable("SOURCE_BUSY");
            writers.Complete();

            if (road ? !entities.HasComponent<Road>(target) || !entities.HasComponent<Edge>(target) :
                !entities.HasComponent<ParkingFacility>(target) && !entities.HasComponent<ParkingSpace>(target))
                return Unavailable("PARKING_TARGET_MISMATCH");

            var groups = road ? new[] { Group("left"), Group("right"), Group("unspecified") } : new[] { Group("facility") };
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
            foreach (var group in groups)
                if (group.ObservedLanes + group.ClosedLanes + group.PendingLanes != 0) observations.Add(group);
            return new EconomyParkingResultParking {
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
                        var group = groups[road ? SideIndex(side) : 0];
                        Observe(group, lane, parking.m_ParkingFee, (parking.m_Flags & ParkingLaneFlags.ParkingDisabled) != 0);
                    }
                    else if (!road && entities.TryGetComponent<GarageLane>(lane, out var garage) && seen.Add(lane))
                    {
                        if (entities.TryGetComponent<ConnectionLane>(lane, out var connection))
                            Observe(groups[0], lane, garage.m_ParkingFee, (connection.m_Flags & ConnectionLaneFlags.Disabled) != 0);
                        else groups[0].PendingLanes++;
                    }
                }
                return true;
            }

            void Observe(ParkingGroup group, Entity lane, ushort fee, bool closed)
            {
                if (entities.HasComponent<Updated>(lane) || entities.HasComponent<PathfindUpdated>(lane))
                    group.PendingLanes++;
                else if (closed) group.ClosedLanes++;
                else
                {
                    group.ObservedLanes++;
                    group.MinFee = Math.Min(group.MinFee ?? fee, fee);
                    group.MaxFee = Math.Max(group.MaxFee ?? fee, fee);
                }
            }

            bool Spend(int count) => (remaining -= count) >= 0;
        }

        private static int SideIndex(ParkingLaneFlags side) => side switch {
            ParkingLaneFlags.LeftSide => 0,
            ParkingLaneFlags.RightSide => 1,
            _ => 2
        };

        private static ParkingGroup Group(string location) => new() { Location = location };
        internal static EconomyParkingResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
