using System;

namespace SkylinesLink.Application.Operations
{
    public sealed class ScheduledOperationExecutors
    {
        public ScheduledOperationExecutors(LocalSaveExecutor save, SavedGameLoadExecutor? load = null,
            AutosaveSettingsExecutor? autosave = null, SaveOverwriteRecoveryExecutor? recover = null,
            SimulationSpeedExecutor? simulation = null, SimulationAdvanceExecutor? simulationAdvance = null,
            MilestoneCloseExecutor? milestoneClose = null, DevelopmentUnlockExecutor? developmentUnlock = null,
            LandPurchaseExecutor? landPurchase = null, GameExitExecutor? gameExit = null, ObjectNameChangeExecutor? objectName = null,
            ZonePaintExecutor? zonePaint = null, RoadBuildExecutor? roadBuild = null, BuildingBuildExecutor? buildingBuild = null,
            RoadZoningExecutor? roadZoning = null, BuildingServicePolicyExecutor? servicePolicy = null,
            BuildingServiceDistrictExecutor? serviceDistrict = null, TransportLineFareExecutor? lineFare = null,
            TransportVehicleSelectionExecutor? vehicleSelection = null, TransportLineServiceExecutor? lineService = null,
            TransportLineVehicleCountExecutor? lineVehicleCount = null, TransportLineDeleteExecutor? lineDelete = null,
            TransportLineColorExecutor? lineColor = null, EconomyTaxExecutor? economyTax = null,
            EconomyServiceFeeExecutor? economyServiceFee = null, EconomyLoanExecutor? economyLoan = null,
            EconomyServiceBudgetExecutor? economyServiceBudget = null, CityPolicyExecutor? cityPolicy = null,
            ModActionExecutor? modAction = null)
        {
            Save = save ?? throw new ArgumentNullException(nameof(save));
            Load = load;
            Autosave = autosave;
            Recover = recover;
            Simulation = simulation;
            SimulationAdvance = simulationAdvance;
            MilestoneClose = milestoneClose;
            DevelopmentUnlock = developmentUnlock;
            LandPurchase = landPurchase;
            GameExit = gameExit;
            ObjectName = objectName;
            ZonePaint = zonePaint;
            RoadBuild = roadBuild;
            BuildingBuild = buildingBuild;
            RoadZoning = roadZoning;
            ServicePolicy = servicePolicy;
            ServiceDistrict = serviceDistrict;
            LineFare = lineFare;
            VehicleSelection = vehicleSelection;
            LineService = lineService;
            LineVehicleCount = lineVehicleCount;
            LineDelete = lineDelete;
            LineColor = lineColor;
            EconomyTax = economyTax;
            EconomyServiceFee = economyServiceFee;
            EconomyServiceBudget = economyServiceBudget;
            CityPolicy = cityPolicy;
            ModAction = modAction;
            EconomyLoan = economyLoan;
        }

        internal readonly LocalSaveExecutor Save;
        internal readonly SavedGameLoadExecutor? Load;
        internal readonly AutosaveSettingsExecutor? Autosave;
        internal readonly SaveOverwriteRecoveryExecutor? Recover;
        internal readonly SimulationSpeedExecutor? Simulation;
        internal readonly SimulationAdvanceExecutor? SimulationAdvance;
        internal readonly MilestoneCloseExecutor? MilestoneClose;
        internal readonly DevelopmentUnlockExecutor? DevelopmentUnlock;
        internal readonly LandPurchaseExecutor? LandPurchase;
        internal readonly GameExitExecutor? GameExit;
        internal readonly ObjectNameChangeExecutor? ObjectName;
        internal readonly ZonePaintExecutor? ZonePaint;
        internal readonly RoadBuildExecutor? RoadBuild;
        internal readonly BuildingBuildExecutor? BuildingBuild;
        internal readonly RoadZoningExecutor? RoadZoning;
        internal readonly BuildingServicePolicyExecutor? ServicePolicy;
        internal readonly BuildingServiceDistrictExecutor? ServiceDistrict;
        internal readonly TransportLineFareExecutor? LineFare;
        internal readonly TransportVehicleSelectionExecutor? VehicleSelection;
        internal readonly TransportLineServiceExecutor? LineService;
        internal readonly TransportLineVehicleCountExecutor? LineVehicleCount;
        internal readonly TransportLineDeleteExecutor? LineDelete;
        internal readonly TransportLineColorExecutor? LineColor;
        internal readonly EconomyTaxExecutor? EconomyTax;
        internal readonly EconomyServiceFeeExecutor? EconomyServiceFee;
        internal readonly EconomyServiceBudgetExecutor? EconomyServiceBudget;
        internal readonly CityPolicyExecutor? CityPolicy;
        internal readonly ModActionExecutor? ModAction;
        internal readonly EconomyLoanExecutor? EconomyLoan;

        public bool SupportsSaveRecovery => Recover != null;
    }
}
