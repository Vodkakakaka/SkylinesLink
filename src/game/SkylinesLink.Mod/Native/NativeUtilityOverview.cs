using Game.Simulation;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeUtilityOverview
    {
        internal static UtilityOverviewResult Capture(World world, EntityReadQuery query, uint frame)
        {
            var electricity = world.GetExistingSystemManaged<ElectricityStatisticsSystem>();
            var electricityTrade = world.GetExistingSystemManaged<ElectricityTradeSystem>();
            var water = world.GetExistingSystemManaged<WaterStatisticsSystem>();
            var waterTrade = world.GetExistingSystemManaged<WaterTradeSystem>();
            if (electricity == null && electricityTrade == null && water == null && waterTrade == null)
                return Unavailable("SOURCE_UNAVAILABLE");

            return new UtilityOverviewResultUtilities {
                Kind = "utilities",
                Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                SimulationFrame = frame,
                Electricity = electricity == null ? null : new() {
                    ProductionCapacityKw = ReadElectricQuantity(electricity.production),
                    DemandKw = ReadElectricQuantity(electricity.consumption),
                    FulfilledKw = ReadElectricQuantity(electricity.fulfilledConsumption),
                    StoredKwh = ReadElectricQuantity(electricity.batteryCharge),
                    StorageCapacityKwh = ReadElectricQuantity(electricity.batteryCapacity),
                },
                ElectricityTrade = electricityTrade == null ? null : new() {
                    ImportKw = ReadElectricQuantity(electricityTrade.import),
                    ExportKw = ReadElectricQuantity(electricityTrade.export),
                },
                Water = water == null ? null : new() {
                    FreshCapacity = ReadWaterQuantity(water.freshCapacity),
                    FreshDemand = ReadWaterQuantity(water.freshConsumption),
                    FreshFulfilled = ReadWaterQuantity(water.fulfilledFreshConsumption),
                    SewageCapacity = ReadWaterQuantity(water.sewageCapacity),
                    SewageDemand = ReadWaterQuantity(water.sewageConsumption),
                    SewageFulfilled = ReadWaterQuantity(water.fulfilledSewageConsumption),
                },
                WaterTrade = waterTrade == null ? null : new() {
                    FreshImport = ReadWaterQuantity(waterTrade.freshImport),
                    FreshExport = ReadWaterQuantity(waterTrade.freshExport),
                    SewageExport = ReadWaterQuantity(waterTrade.sewageExport),
                },
            };
        }

        // The game's Power and Energy formatters convert native tenths to kW and kWh. Water is already m³ per game month.
        internal static double ElectricPanelUnits(long value) => value / 10.0;

        internal static double? ReadElectricQuantity(int value) => value >= 0 ? ElectricPanelUnits(value) : (double?)null;
        internal static long? ReadWaterQuantity(int value) => value >= 0 ? value : (long?)null;

        internal static UtilityOverviewResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
