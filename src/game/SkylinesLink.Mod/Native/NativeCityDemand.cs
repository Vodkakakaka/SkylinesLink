using Game;
using Game.Simulation;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeCityDemand
    {
        internal static CityDemandResult Capture(UpdateSystem update, WorldContextSnapshot scope, CityDemandQuery query)
        {
            if (NativeMenuBindings.ReadyManager(scope) == null || update.World is not { IsCreated: true } world ||
                !ReferenceEquals(world.GetExistingSystemManaged<UpdateSystem>(), update) ||
                world.GetExistingSystemManaged<SimulationSystem>() is not { } simulation)
                return Unavailable();

            // These properties are the simulation's published scalar values. Each
            // source can publish at a different time. No pending job is needed here.
            var residential = world.GetExistingSystemManaged<ResidentialDemandSystem>()?.buildingDemand;
            var commercial = world.GetExistingSystemManaged<CommercialDemandSystem>();
            var industrial = world.GetExistingSystemManaged<IndustrialDemandSystem>();
            if (!residential.HasValue && commercial == null && industrial == null) return Unavailable();

            return new CityDemandResultDemand {
                Kind = "demand",
                Scope = new CityDemandResultDemandScope { InstanceId = query.Scope.InstanceId, Generation = query.Scope.Generation },
                SimulationFrame = simulation.frameIndex,
                Residential = new CityDemandResultDemandResidential {
                    Low = Score(residential?.x), Medium = Score(residential?.y), High = Score(residential?.z)
                },
                Commercial = Score(commercial?.buildingDemand),
                Industrial = Score(industrial?.industrialBuildingDemand),
                Office = Score(industrial?.officeBuildingDemand),
                StorageBuildingIndex = industrial?.storageBuildingDemand is >= 0 and var storage ? storage : null
            };
        }

        private static int? Score(int? value) => value is >= 0 and <= 100 ? value : null;
        private static CityDemandResultUnavailable Unavailable() => new() { Kind = "unavailable", Reason = "SOURCE_UNAVAILABLE" };
    }
}
