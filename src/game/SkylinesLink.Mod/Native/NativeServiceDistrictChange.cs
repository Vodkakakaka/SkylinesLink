using System;
using Colossal.Entities;
using Game;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using Game.UI;
using Game.UI.InGame;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeServiceDistrictChange
    {
        private const int MaximumSlots = 256;

        internal static BuildingServiceDistrictFinished Run(UpdateSystem update, string id, WorldContextSnapshot scope,
            BuildingServiceDistrictTarget change, Action<Action> applyIfCurrent)
        {
            BuildingServiceDistrictFinished Reject(string code) => new(id, SubmissionKnowledge.NotSubmitted, code);
            if (NativeMenuBindings.ReadyManager(scope) is not { } manager || update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update))
                return Reject("SERVICE_DISTRICT_CONTEXT_UNAVAILABLE");
            if (world.GetExistingSystemManaged<GameScreenUISystem>()?.activeScreen != GameScreenUISystem.GameScreen.Main ||
                manager.userInterface?.overlayBindings?.currentlyActiveScreen != OverlayScreen.None)
                return Reject("SERVICE_DISTRICT_UI_BARRIER");
            if (!Colossal.TaskManager.instance.Complete(SaveHelpers.kSaveLoadTaskName).IsCompleted)
                return Reject("SERVICE_DISTRICT_SAVE_LOAD_BUSY");

            var building = new Entity { Index = change.Index, Version = change.Version };
            var district = new Entity { Index = change.DistrictIndex, Version = change.DistrictVersion };
            var entities = world.EntityManager;
            if (!NativeEntityRead.Published(entities, building) || !entities.HasComponent<Building>(building))
                return Reject("SERVICE_DISTRICT_BUILDING_UNAVAILABLE");
            var selection = world.GetExistingSystemManaged<SelectionToolSystem>();
            if (selection is { selectionType: SelectionType.ServiceDistrict } && selection.selectionOwner == building)
                return Reject("SERVICE_DISTRICT_PLAYER_EDIT");
            if (!NativeEntityRead.Published(entities, district))
                return Reject("SERVICE_DISTRICT_UNAVAILABLE");

            bool overlay = change.DistrictType == "overlay";
            if (overlay ? !entities.HasComponent<OverlayDistrict>(district) : !entities.HasComponent<District>(district))
                return Reject("SERVICE_DISTRICT_TYPE_MISMATCH");
            if (world.GetExistingSystemManaged<ToolOutputBarrier>() is not { Enabled: true } output)
                return Reject("SERVICE_DISTRICT_OUTPUT_UNAVAILABLE");

            // The stock selection job writes the chosen buffer and publishes Updated.
            using var access = overlay
                ? entities.CreateEntityQuery(ComponentType.ReadWrite<ServiceOverlayDistrict>(), ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<ServiceOverlayDistrictData>(), ComponentType.ReadOnly<LeisureDistrict>())
                : entities.CreateEntityQuery(ComponentType.ReadWrite<ServiceDistrict>());
            var dependency = access.GetDependency();
            if (!dependency.IsCompleted) return Reject("SERVICE_DISTRICT_SOURCE_BUSY");
            dependency.Complete();

            bool overlayEligible = false;
            if (overlay && change.Desired && selection != null)
            {
                var mask = OverlayDistrictUtils.GetServiceTypeMask(building, selection.GetComponentLookup<PrefabRef>(true),
                    selection.GetComponentLookup<ServiceOverlayDistrictData>(true));
                overlayEligible = OverlayDistrictUtils.CanOperateInDistrict(district, mask, selection.GetComponentLookup<LeisureDistrict>(true));
            }

            return overlay
                ? ChangeMembership<ServiceOverlayDistrict>(entities, output, id, building, district, change, applyIfCurrent,
                    row => row.m_District, entity => new ServiceOverlayDistrict(entity), overlayEligible)
                : ChangeMembership<ServiceDistrict>(entities, output, id, building, district, change, applyIfCurrent,
                    row => row.m_District, entity => new ServiceDistrict(entity), true);
        }

        private static BuildingServiceDistrictFinished ChangeMembership<T>(EntityManager entities, ToolOutputBarrier output,
            string id, Entity building, Entity district, BuildingServiceDistrictTarget change, Action<Action> applyIfCurrent,
            Func<T, Entity> member, Func<Entity, T> makeMember, bool canAdd) where T : unmanaged, IBufferElementData
        {
            BuildingServiceDistrictFinished Reject(string code) => new(id, SubmissionKnowledge.NotSubmitted, code);
            if (!entities.TryGetBuffer<T>(building, true, out var observed)) return Reject("SERVICE_DISTRICT_ROSTER_UNAVAILABLE");
            if (observed.Length > MaximumSlots) return Reject("SERVICE_DISTRICT_WORK_LIMIT");
            int index = FindMember(observed, district, member);
            if (index == -2) return Reject("SERVICE_DISTRICT_DUPLICATE_MEMBER");
            bool current = index >= 0;
            if (current != change.Expected) return Reject("SERVICE_DISTRICT_STATE_CHANGED");
            if (current == change.Desired)
                return new(id, SubmissionKnowledge.NotSubmitted, "SERVICE_DISTRICT_UNCHANGED", current);
            if (change.Desired && !canAdd) return Reject("SERVICE_DISTRICT_OVERLAY_INELIGIBLE");
            if (change.Desired && observed.Length == MaximumSlots) return Reject("SERVICE_DISTRICT_WORK_LIMIT");

            bool invoked = false, changed = false;
            try
            {
                applyIfCurrent(() => {
                    invoked = true;
                    var buffer = entities.GetBuffer<T>(building, isReadOnly: false);
                    if (change.Desired) buffer.Add(makeMember(district));
                    else buffer.RemoveAt(index);
                    changed = true;
                    output.CreateCommandBuffer().AddComponent<Updated>(building);
                });
                if (!invoked) return Reject("SERVICE_DISTRICT_COMMIT_GUARD_REJECTED");
                int after = FindMember(entities.GetBuffer<T>(building, true), district, member);
                if (after != -2 && (after >= 0) == change.Desired)
                    return new(id, SubmissionKnowledge.Submitted, "SERVICE_DISTRICT_APPLIED", change.Desired);
            }
            catch (Exception)
            {
                if (!invoked) return Reject("SERVICE_DISTRICT_COMMIT_GUARD_REJECTED");
            }
            return new(id, changed ? SubmissionKnowledge.Submitted : SubmissionKnowledge.Unknown, "SERVICE_DISTRICT_UNCONFIRMED");
        }

        private static int FindMember<T>(DynamicBuffer<T> buffer, Entity district, Func<T, Entity> member)
            where T : unmanaged, IBufferElementData
        {
            int found = -1;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (member(buffer[i]) != district) continue;
                if (found >= 0) return -2;
                found = i;
            }
            return found;
        }
    }
}
