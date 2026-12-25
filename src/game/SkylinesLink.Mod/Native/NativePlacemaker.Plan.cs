using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Linq;
using Colossal.Entities;
using Game;
using Game.City;
using Game.Common;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Contracts;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using static SkylinesLink.Mod.Native.ModApi;

namespace SkylinesLink.Mod.Native
{
    internal sealed partial class NativePlacemaker
    {
        private static PlacemakerResultStatePlan Plan(Binding api, Draft? owner, PlacemakerResultState state,
            object facts, object plan)
        {
            var tool = api.Tool;
            var detail = new PlacemakerResultStatePlan {
                Revision = Get<int>(tool, "PlanRevision"), Ready = Get<bool>(facts, "PlanReady"),
                Stale = Get<bool>(tool, "PlanStale"), Errors = Get<bool>(facts, "PlanHasErrors"),
                Empty = Get<bool>(facts, "PlanEmpty"), Refused = Get<bool>(tool, "PlanRefused"),
                CanAfford = Get<bool>(facts, "CanAfford"), Cost = Get<double>(tool, "PlanCost"),
                Upkeep = Get<double>(tool, "PlanUpkeep"), ClearPreview = Get<int>(tool, "ClearPreviewHidden"),
                ClearUnderRoads = Get<int>(tool, "ClearPreviewUnderRoads"),
                ExistingBuildings = Get<int>(tool, "BuildingsInSelectionCount"),
                GhostDropped = Get<int>(tool, "GhostDropped"),
            };
            detail.Estimate = detail.Cost;
            foreach (var layer in Items(Get<object>(plan, "Layers")))
            {
                detail.Layers++;
                detail.Buildings += Count(layer, "Buildings");
                detail.Networks += Count(layer, "Nets");
                detail.Objects += Count(layer, "Objects");
                detail.Areas += Count(layer, "Areas");
                detail.Surfaces += Count(layer, "Surfaces");
                detail.Terraform += Count(layer, "Terraform");
                detail.Water += Count(layer, "WaterSources");
                detail.Zoning += Count(layer, "Zoning");
            }
            detail.BlockReason = BlockReason(api, owner, state, detail, out var ghostRevision);
            if (owner != null)
            {
                if (detail.BlockReason != null) owner.Preview = null;
                else
                {
                    if (owner.Preview == null || !ReferenceEquals(owner.QuotedPlan, plan) ||
                        owner.Revision != detail.Revision || owner.Cost != detail.Cost || owner.Upkeep != detail.Upkeep ||
                        owner.GhostRevision != ghostRevision || owner.Omitted != detail.GhostDropped)
                    {
                        owner.Preview = Ticket();
                        owner.QuotedPlan = plan;
                        owner.Revision = (int)detail.Revision;
                        owner.GhostRevision = ghostRevision;
                        owner.Omitted = (int)detail.GhostDropped;
                        owner.Cost = detail.Cost;
                        owner.Upkeep = detail.Upkeep;
                    }
                    detail.Preview = owner.Preview;
                }
            }
            return detail;
        }

        private static string? BlockReason(Binding api, Draft? owner, PlacemakerResultState state,
            PlacemakerResultStatePlan plan, out int ghostRevision)
        {
            ghostRevision = -1;
            if (owner == null) return "DRAFT_NOT_OWNED";
            if (state.Building || state.Planning || plan.Stale || !plan.Ready || plan.Revision != state.InputRevision ||
                Get<bool>(api.Tool, "GhostPending")) return "PLAN_PENDING";
            if (!state.AreaClosed || !state.Selected || plan.Empty || plan.Errors || plan.Refused)
                return "PLAN_NOT_BUILDABLE";
            if (!state.PrimaryEnabled || state.Primary != "Build" || !Get<bool>(api.Tool, "PermanentAcknowledged"))
                return "PRIMARY_DISABLED";
            if (state.Anarchy || !owner.Rules.Active) return "COLLISION_RULES_CHANGED";
            if (state.Ungrouped || state.EditingGroup != null) return "REQUIRE_NEW_GROUP";
            if (plan.ClearPreview > 0 || plan.ClearUnderRoads > 0 || plan.ExistingBuildings > 0)
                return "EXISTING_OBJECTS_AFFECTED";
            var service = api.Builder;
            var status = Get<object>(service, "GhostState");
            ghostRevision = Get<int>(status, "ShownRevision");
            if (Name(status, "Phase") != "Shown" || !Get<bool>(service, "GhostActive") ||
                ghostRevision < 0 || Get<int>(status, "RequestedRevision") != ghostRevision ||
                Get<int>(status, "Dropped") != plan.GhostDropped) return "PREVIEW_NOT_SHOWN";
            // Placemaker omits optional decorations that would collide. Bind the
            // displayed omissions to this quote, and reject sampled or invalid previews.
            var ghost = Get<object>(service, "GhostInfo");
            int planned = Get<int>(ghost, "Planned");
            if (Get<bool>(ghost, "Partial") || Get<int>(ghost, "Errors") != 0 ||
                Get<int>(ghost, "Emitted") != planned || planned <= plan.GhostDropped ||
                plan.GhostDropped > plan.Objects || Get<int>(ghost, "Dropped") != plan.GhostDropped)
                return "PREVIEW_INCOMPLETE";
            var pricing = TypeOf(api.Assembly, "Placemaker.Core.Pricing");
            if (Get<bool>(pricing, "Free") || !Get<bool>(pricing, "ChargeUpkeep") ||
                !Get<bool>(TypeOf(api.Assembly, "Placemaker.Game.Build.BuildService"), "ChargeNetConstruction"))
                return "NORMAL_PRICING_REQUIRED";
            if (plan.Cost < 0 || plan.Upkeep < 0 || api.World.GetExistingSystemManaged<CitySystem>() is not { } city ||
                !api.World.EntityManager.TryGetComponent<PlayerMoney>(city.City, out var money) || money.m_Unlimited)
                return "NORMAL_BUDGET_REQUIRED";
            // PlanCost is an estimate. The native game can charge for temporary
            // entities before Placemaker refunds its share. Never budget the refund.
            if (!TryGrossCost(api.World.EntityManager, out long temporary)) return "PREVIEW_COST_UNKNOWN";
            plan.TemporaryCost = temporary;
            plan.Cost = Math.Max(Math.Ceiling(plan.Estimate), temporary);
            plan.CanAfford = plan.CanAfford && money.money >= plan.Cost;
            if (!plan.CanAfford) return "INSUFFICIENT_FUNDS";
            // Check the actual terrain-fitted outline, including a provider-selected block.
            // The provider still validates the temporary objects and networks at construction.
            var ring = Get<float3[]>(Get<object>(api.Tool, "Shape"), "Ring");
            if (ring.Length < 3) return "AREA_UNAVAILABLE";
            foreach (var corner in ring)
                if (!math.all(math.isfinite(corner)) || NativeBuildingPlacement.ReadTile(api.World, corner.xz).State != "owned")
                    return "LAND_NOT_CONFIRMED";
            return null;
        }

        private static bool TryGrossCost(EntityManager entities, out long total)
        {
            total = 0;
            using var query = ModToolPhase.Temporary(entities);
            if (query.IsEmptyIgnoreFilter) return false;
            // The active tool owns the preview. Count all positive charges, even
            // those that the final collision pass may remove or refund.
            using var parts = query.ToComponentDataArray<Temp>(Allocator.Temp);
            var costs = new ConstructionPaymentSystem.SignedCost();
            foreach (var temp in parts)
                if ((temp.m_Flags & TempFlags.Delete) != 0 || !costs.TryAdd(temp)) return false;
            total = costs.Debits;
            return true;
        }

        private void Build(ModCall call, Draft owner, PlacemakerApplyQueryTargetBuild request)
        {
            var api = owner.Api;
            if (owner.Preview == null || request.Preview != owner.Preview) throw new ModUnavailable("PREVIEW_CHANGED");
            var current = State(api, new ModScope { InstanceId = call.Scope.InstanceId,
                Generation = call.Scope.Generation.ToString(CultureInfo.InvariantCulture) }, owner);
            if (current.Plan is not { } plan || plan.Preview != request.Preview) throw new ModUnavailable("PREVIEW_CHANGED");
            if (plan.Cost > request.MaxCost || plan.Upkeep > request.MaxUpkeep)
                throw new ModUnavailable("ESTIMATE_EXCEEDS_LIMIT");
            int before = (int)current.CompletedBuilds;
            var city = api.World.GetExistingSystemManaged<CitySystem>().City;
            var simulation = api.World.GetExistingSystemManaged<SimulationSystem>();
            if (simulation == null) throw new ModUnavailable("SIMULATION_UNAVAILABLE");
            var frame = simulation.frameIndex;
            var entities = api.World.EntityManager;
            int balance = entities.GetComponentData<PlayerMoney>(city).money;
            // In 2.0.3 only the build service knows which temporary edges matched
            // the plan. It clears this list between stages and before reporting Done.
            List<Entity>? tagged = null;
            if (plan.Networks > 0)
            {
                var builder = api.Builder;
                tagged = builder.GetType().GetField("_tagged", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetValue(builder) as List<Entity> ?? throw new ModUnavailable("NETWORK_TRACKING_UNAVAILABLE");
            }
            int seen = 0;
            var captured = new HashSet<Entity>();
            call.Submit(() =>
            {
                owner.Building = true;
                owner.Preview = null;
                Call(api.Tool, "BuildAndClose");
            });
            int completed = -1;
            call.Follow(120, () =>
            {
                if (Get<bool>(api.Tool, "Building"))
                {
                    if (tagged == null) return;
                    if (seen > tagged.Count) seen = 0;
                    while (seen < tagged.Count)
                    {
                        var entity = tagged[seen++];
                        if (entities.HasComponent<Game.Net.Edge>(entity)) captured.Add(entity);
                    }
                    return;
                }
                if (Get<int>(api.Tool, "SuiteBuildsDone") != before + 1)
                {
                    owner.Building = false;
                    call.Fail(ModApi.Read(api.Tool, "BuildFailure") != null ? "PLACEMAKER_BUILD_REFUSED" : "BUILD_UNCONFIRMED");
                    return;
                }
                int groupId = Get<int>(api.Tool, "SuiteLastBuiltGroup");
                int members = 0;
                double? upkeep = null;
                bool verifiedGroup = false;
                if (groupId > 0)
                {
                    var groups = api.Groups;
                    if (Call(groups, "Get", groupId) is not { } group) return;
                    // Wait for the registry to incorporate the final membership update.
                    int version = Get<int>(groups, "Version");
                    if (completed != version) { completed = version; return; }
                    var items = GroupMembers(groups, groupId);
                    if (items.Count == 0 || items.Any(member => !NativeEntityRead.Published(entities, member))) return;
                    members = items.Count;
                    upkeep = Get<double>(group, "Upkeep");
                    verifiedGroup = Call(groups, "HasMissingAssets", groupId) is false &&
                        (int)Call(groups, "CountMembers", groupId, true)! == members &&
                        Call(groups, "IsRemoving", groupId) is false;
                }

                // Loose roads become ordinary city edges. The provider's audit subtracts
                // omissions from the plan, so also check each promoted edge and both nodes.
                var roads = captured.Where(e => NativeEntityRead.Published(entities, e)).ToArray();
                int linked = roads.Count(e => Linked(entities, e));
                var after = entities.GetComponentData<PlayerMoney>(city).money;
                bool sameFrame = simulation.frameIndex == frame;
                settlement = (call.Scope.InstanceId, call.Scope.Generation, before + 1, new PlacemakerResultStateSettlement {
                    GroupId = Positive(groupId), Before = balance, After = after, SameFrame = sameFrame, Estimate = plan.Estimate,
                    Reserved = plan.Cost, MaxCost = request.MaxCost, Upkeep = upkeep, MaxUpkeep = request.MaxUpkeep,
                    PlannedNetworks = plan.Networks, VerifiedNetworks = linked,
                }, roads);
                bool overBudget = sameFrame && (long)balance - after > request.MaxCost || upkeep > request.MaxUpkeep;
                var audit = api.CompletedAudit(groupId);
                bool allNetworks = linked == plan.Networks && linked == roads.Length;
                bool looseRoads = groupId == 0 && linked > 0 && audit != null && Get<int>(audit, "Planned") == linked &&
                    plan.Zoning == 0 && plan.Water == 0;
                bool complete = sameFrame && !overBudget && audit != null && allNetworks && (verifiedGroup || looseRoads) &&
                    Get<int>(audit, "LeftOut") == 0 && Get<int>(audit, "Kept") == 0 &&
                    Get<int>(audit, "Built") > 0 && Get<int>(audit, "Planned") == Get<int>(audit, "Built") && owner.Rules.Active;
                Release();
                string reason = overBudget ? "BUILD_OVER_BUDGET" : !sameFrame ? "BUILD_BALANCE_UNCONFIRMED" :
                    audit == null ? "BUILD_AUDIT_UNAVAILABLE" : !allNetworks ? "BUILD_NETWORKS_UNCONFIRMED" :
                    !complete ? "PARTIAL_BUILD" : looseRoads ? "NETWORKS_BUILT" : "GROUP_BUILT";
                call.Finish(reason, complete ? "changed" : audit == null && !overBudget ? "requested" : "partial",
                    groupId > 0 ? groupId.ToString(CultureInfo.InvariantCulture) : null, groupId > 0 ? members : linked);
            });
        }

        private static bool Linked(EntityManager entities, Entity entity) =>
            entities.TryGetComponent<Game.Net.Edge>(entity, out var edge) &&
            entities.TryGetComponent<Game.Net.Curve>(entity, out var curve) && curve.m_Length > 0 &&
            NativeEntityRead.Linked(entities, edge.m_Start, entity) && NativeEntityRead.Linked(entities, edge.m_End, entity);
    }
}
