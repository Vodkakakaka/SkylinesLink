using Colossal.Entities;
using Game;
using Game.Common;
using Game.Net;
using Game.Tools;
using Game.UI;
using Game.UI.InGame;
using Game.Vehicles;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeObjectNames
    {
        internal static ObjectNameResultV2 Capture(UpdateSystem update, WorldContextSnapshot scope, ObjectNameQuery query)
        {
            var world = update.World;
            if (NativeMenuBindings.ReadyManager(scope) == null || world == null || !world.IsCreated ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update)) return Failure("SOURCE_UNAVAILABLE");

            var requested = new Entity { Index = checked((int)query.Object.Index), Version = checked((int)query.Object.Version) };
            var resolved = Resolve(world.EntityManager, requested);
            if (resolved.Failure != null) return Failure(resolved.Failure);

            var names = world.GetExistingSystemManaged<NameSystem>();
            NativeTextFact custom, label;
            string? customReason;
            if (names == null || !ReferenceEquals(names.World, world))
            {
                custom = label = NativeTextFact.Unavailable("MISSING_COMPONENT");
                customReason = custom.Reason;
            }
            else
            {
                // The stock renderer returns the custom name first. Reuse it
                // when observed, and ask the stock renderer for the other cases.
                bool? hasCustom = null;
                custom = NativeTextFact.Read(() => (hasCustom = names.TryGetCustomName(resolved.Target, out var text)) == true ? text : null, 128);
                customReason = hasCustom == false ? "UNSET" : custom.Reason;
                label = hasCustom == true ? custom : NativeTextFact.Read(() => names.GetRenderedLabelName(resolved.Target), 128);
            }

            return new ObjectNameResultV2Resolved
            {
                Kind = "resolved", TargetType = resolved.Type!, StreetSegmentSlots = resolved.StreetSlots,
                Scope = new ObjectNameResultV2ResolvedScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                Requested = new ObjectNameResultV2ResolvedRequested { Index = requested.Index, Version = requested.Version },
                Target = new ObjectNameResultV2ResolvedTarget { Index = resolved.Target.Index, Version = resolved.Target.Version },
                CustomName = new ObjectNameResultV2ResolvedCustomName { Value = custom.Value, Reason = customReason },
                NativeLabel = new ObjectNameResultV2ResolvedNativeLabel { Value = label.Value, Reason = label.Reason }
            };
        }

        // Road label selection uses the original Aggregated relation. Check
        // that its target still exposes the native street role and registry.
        internal static (Entity Target, string? Type, int? StreetSlots, string? Failure) Resolve(EntityManager entities, Entity requested)
        {
            if (!Published(entities, requested)) return (default, null, null, "ENTITY_UNAVAILABLE");
            Entity target = requested;
            bool roadEdge = entities.HasComponent<Edge>(requested) && entities.HasComponent<Road>(requested);
            if (roadEdge)
            {
                if (!entities.HasComponent<Aggregated>(requested)) return (default, null, null, "STREET_NOT_READY");
                target = entities.GetComponentData<Aggregated>(requested).m_Aggregate;
                if (!Published(entities, target) || !entities.HasComponent<Aggregate>(target))
                    return (default, null, null, "STREET_NOT_READY");
            }

            string? type = TitleSection.GetVirtualKeyboardLocaleKey(entities, target) switch
            {
                "BuildingName" => "building",
                "DistrictName" => "district",
                "LineName" => "transportLine",
                "RoadName" => "street",
                "PlantName" => "plant",
                "CitizenName" => "citizen",
                "VehicleName" => "vehicle",
                "AnimalName" => "animal",
                _ => null
            };
            if (roadEdge && type != "street") return (default, null, null, "STREET_NOT_READY");
            if (type == null) return (default, null, null, "UNSUPPORTED_TARGET");

            // Stock GetName and SetCustomName follow the controller once.
            if (entities.TryGetComponent<Controller>(target, out var controller))
            {
                if (type != "vehicle") return (default, null, null, "UNSUPPORTED_TARGET");
                target = controller.m_Controller;
                if (!Published(entities, target) || TitleSection.GetVirtualKeyboardLocaleKey(entities, target) != "VehicleName")
                    return (default, null, null, "VEHICLE_NOT_READY");
            }
            if (type != "street") return (target, type, null, null);

            int slots = entities.HasBuffer<AggregateElement>(target) ? entities.GetBuffer<AggregateElement>(target, true).Length : 0;
            return slots == 0 ? (default, null, null, "STREET_NOT_READY") : (target, type, slots, null);
        }

        private static bool Published(EntityManager entities, Entity entity) => entity != Entity.Null && entities.Exists(entity) &&
            !entities.HasComponent<Deleted>(entity) && !entities.HasComponent<Temp>(entity);

        private static ObjectNameResultV2 Failure(string reason) => new ObjectNameResultV2Unavailable { Kind = "unavailable", Reason = reason };
    }
}
