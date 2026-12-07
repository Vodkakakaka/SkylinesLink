using System;
using System.Collections.Generic;
using System.Linq;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Application.Operations
{
    public sealed partial class HistoryProjection
    {
        private HistoryProjection(HistorySourceSnapshot source, HistoryRecordSnapshot[] records,
            JournalRecord[] taskRecords, JournalTaskFacts[] tasks, SaveHistoryRecordSnapshot[]? saveRecords = null,
            AutosaveHistoryRecordSnapshot[]? autosaveRecords = null, SimulationSpeedHistorySnapshot[]? simulationRecords = null,
            SimulationAdvanceHistorySnapshot[]? advanceRecords = null, MilestoneCloseHistorySnapshot[]? milestoneRecords = null,
            DevelopmentUnlockHistorySnapshot[]? developmentRecords = null, LandPurchaseHistorySnapshot[]? landPurchaseRecords = null,
            GameExitHistorySnapshot[]? gameExitRecords = null, ObjectNameHistorySnapshot[]? objectNameRecords = null,
            ZonePaintHistorySnapshot[]? zonePaintRecords = null, RoadBuildHistorySnapshot[]? roadBuildRecords = null,
            BuildingBuildHistorySnapshot[]? buildingBuildRecords = null, RoadZoningHistorySnapshot[]? roadZoningRecords = null,
            BuildingServicePolicyHistorySnapshot[]? buildingServicePolicyRecords = null,
            BuildingServiceDistrictHistorySnapshot[]? buildingServiceDistrictRecords = null,
            TransportLineFareHistorySnapshot[]? transportLineFareRecords = null,
            TransportVehicleSelectionHistorySnapshot[]? transportVehicleSelections = null,
            TransportLineServiceHistorySnapshot[]? transportLineServices = null,
            TransportLineVehicleCountHistorySnapshot[]? transportLineVehicleCounts = null,
            TransportLineDeleteHistorySnapshot[]? transportLineDeletions = null,
            TransportLineColorHistorySnapshot[]? transportLineColors = null)
        {
            Source = source;
            Records = Array.AsReadOnly(records);
            TaskRecords = Array.AsReadOnly(taskRecords);
            Tasks = Array.AsReadOnly(tasks);
            SaveRecords = saveRecords != null && saveRecords.Length > 0
                ? Array.AsReadOnly(saveRecords) : (IReadOnlyList<SaveHistoryRecordSnapshot>)Array.Empty<SaveHistoryRecordSnapshot>();
            AutosaveRecords = autosaveRecords != null && autosaveRecords.Length > 0
                ? Array.AsReadOnly(autosaveRecords) : (IReadOnlyList<AutosaveHistoryRecordSnapshot>)Array.Empty<AutosaveHistoryRecordSnapshot>();
            SimulationRecords = simulationRecords != null && simulationRecords.Length > 0
                ? Array.AsReadOnly(simulationRecords) : (IReadOnlyList<SimulationSpeedHistorySnapshot>)Array.Empty<SimulationSpeedHistorySnapshot>();
            AdvanceRecords = advanceRecords != null && advanceRecords.Length > 0
                ? Array.AsReadOnly(advanceRecords) : (IReadOnlyList<SimulationAdvanceHistorySnapshot>)Array.Empty<SimulationAdvanceHistorySnapshot>();
            MilestoneRecords = milestoneRecords != null && milestoneRecords.Length > 0
                ? Array.AsReadOnly(milestoneRecords) : (IReadOnlyList<MilestoneCloseHistorySnapshot>)Array.Empty<MilestoneCloseHistorySnapshot>();
            DevelopmentRecords = developmentRecords != null && developmentRecords.Length > 0
                ? Array.AsReadOnly(developmentRecords) : (IReadOnlyList<DevelopmentUnlockHistorySnapshot>)Array.Empty<DevelopmentUnlockHistorySnapshot>();
            LandPurchaseRecords = landPurchaseRecords != null && landPurchaseRecords.Length > 0
                ? Array.AsReadOnly(landPurchaseRecords) : (IReadOnlyList<LandPurchaseHistorySnapshot>)Array.Empty<LandPurchaseHistorySnapshot>();
            GameExitRecords = gameExitRecords != null ? Array.AsReadOnly(gameExitRecords) : (IReadOnlyList<GameExitHistorySnapshot>)Array.Empty<GameExitHistorySnapshot>();
            ObjectNameRecords = objectNameRecords != null ? Array.AsReadOnly(objectNameRecords) : (IReadOnlyList<ObjectNameHistorySnapshot>)Array.Empty<ObjectNameHistorySnapshot>();
            ZonePaintRecords = zonePaintRecords != null ? Array.AsReadOnly(zonePaintRecords) : (IReadOnlyList<ZonePaintHistorySnapshot>)Array.Empty<ZonePaintHistorySnapshot>();
            RoadBuildRecords = roadBuildRecords != null ? Array.AsReadOnly(roadBuildRecords) : (IReadOnlyList<RoadBuildHistorySnapshot>)Array.Empty<RoadBuildHistorySnapshot>();
            BuildingBuildRecords = buildingBuildRecords != null
                ? Array.AsReadOnly(buildingBuildRecords) : (IReadOnlyList<BuildingBuildHistorySnapshot>)Array.Empty<BuildingBuildHistorySnapshot>();
            RoadZoningRecords = roadZoningRecords != null ? Array.AsReadOnly(roadZoningRecords) : (IReadOnlyList<RoadZoningHistorySnapshot>)Array.Empty<RoadZoningHistorySnapshot>();
            BuildingServicePolicyRecords = buildingServicePolicyRecords != null ? Array.AsReadOnly(buildingServicePolicyRecords)
                : (IReadOnlyList<BuildingServicePolicyHistorySnapshot>)Array.Empty<BuildingServicePolicyHistorySnapshot>();
            BuildingServiceDistrictRecords = buildingServiceDistrictRecords != null ? Array.AsReadOnly(buildingServiceDistrictRecords)
                : (IReadOnlyList<BuildingServiceDistrictHistorySnapshot>)Array.Empty<BuildingServiceDistrictHistorySnapshot>();
            TransportLineFareRecords = transportLineFareRecords != null ? Array.AsReadOnly(transportLineFareRecords)
                : (IReadOnlyList<TransportLineFareHistorySnapshot>)Array.Empty<TransportLineFareHistorySnapshot>();
            TransportVehicleSelections = transportVehicleSelections != null ? Array.AsReadOnly(transportVehicleSelections)
                : (IReadOnlyList<TransportVehicleSelectionHistorySnapshot>)Array.Empty<TransportVehicleSelectionHistorySnapshot>();
            TransportLineServices = transportLineServices != null ? Array.AsReadOnly(transportLineServices)
                : (IReadOnlyList<TransportLineServiceHistorySnapshot>)Array.Empty<TransportLineServiceHistorySnapshot>();
            TransportLineVehicleCounts = transportLineVehicleCounts != null ? Array.AsReadOnly(transportLineVehicleCounts)
                : (IReadOnlyList<TransportLineVehicleCountHistorySnapshot>)Array.Empty<TransportLineVehicleCountHistorySnapshot>();
            TransportLineDeletions = transportLineDeletions != null ? Array.AsReadOnly(transportLineDeletions)
                : (IReadOnlyList<TransportLineDeleteHistorySnapshot>)Array.Empty<TransportLineDeleteHistorySnapshot>();
            TransportLineColors = transportLineColors != null ? Array.AsReadOnly(transportLineColors)
                : (IReadOnlyList<TransportLineColorHistorySnapshot>)Array.Empty<TransportLineColorHistorySnapshot>();
            FrameVersion = TransportLineColors.Count != 0 ? 29 : TransportLineDeletions.Count != 0 ? 28 :
                TransportLineVehicleCounts.Count != 0 ? 27 : TransportLineServices.Count != 0 ? 26 : TransportVehicleSelections.Count != 0 ? 25 :
                TransportLineFareRecords.Count != 0 ? 24 :
                BuildingServiceDistrictRecords.Count != 0 ? 23 : BuildingServicePolicyRecords.Count != 0 ? 22 :
                BuildingBuildRecords.Any(row => row.HasSignedQuote) ? 21 :
                RoadZoningRecords.Any(row => row.HasSettlementEvidence) ? 20 :
                RoadZoningRecords.Count != 0 ? 19 : BuildingBuildRecords.Any(row => row.IsFixedUpgrade) ? 18 :
                RoadBuildRecords.Any(row => row.HasReplacements) ? 17 :
                BuildingBuildRecords.Count != 0 ? 16 : RoadBuildRecords.Count != 0 ? 15 : ZonePaintRecords.Count != 0 ? 14 :
                ObjectNameRecords.Count != 0 ? 13 : GameExitRecords.Count != 0 ? 12 : Array.Exists(records, row => row.ReasonCode != null) ? 11 :
                Array.Exists(taskRecords, row => row.SchemaRevision == 17) ? 10 : LandPurchaseRecords.Count != 0 ? 9 :
                DevelopmentRecords.Count != 0 ? 8 : MilestoneRecords.Count != 0 ? 7 : AdvanceRecords.Count != 0 ? 6 : SimulationRecords.Count != 0 ? 5 :
                AutosaveRecords.Count != 0 ? 4 : SaveRecords.Count != 0 ? 3 : Source.FormatVersion;
        }

        /// <summary>原混合日志中的完整Task决定，保留原全局序号；不是当前现场或待执行计划。</summary>
        public IReadOnlyList<JournalRecord> TaskRecords { get; }
        public IReadOnlyList<JournalTaskFacts> Tasks { get; }
        public IReadOnlyList<SaveHistoryRecordSnapshot> SaveRecords { get; }
        public IReadOnlyList<AutosaveHistoryRecordSnapshot> AutosaveRecords { get; }
        public IReadOnlyList<SimulationSpeedHistorySnapshot> SimulationRecords { get; }
        public IReadOnlyList<SimulationAdvanceHistorySnapshot> AdvanceRecords { get; }
        public IReadOnlyList<MilestoneCloseHistorySnapshot> MilestoneRecords { get; }
        public IReadOnlyList<DevelopmentUnlockHistorySnapshot> DevelopmentRecords { get; }
        public IReadOnlyList<LandPurchaseHistorySnapshot> LandPurchaseRecords { get; }
        public IReadOnlyList<GameExitHistorySnapshot> GameExitRecords { get; }
        public IReadOnlyList<ObjectNameHistorySnapshot> ObjectNameRecords { get; }
        public IReadOnlyList<ZonePaintHistorySnapshot> ZonePaintRecords { get; }
        public IReadOnlyList<RoadBuildHistorySnapshot> RoadBuildRecords { get; }
        public IReadOnlyList<BuildingBuildHistorySnapshot> BuildingBuildRecords { get; }
        public IReadOnlyList<RoadZoningHistorySnapshot> RoadZoningRecords { get; }
        public IReadOnlyList<BuildingServicePolicyHistorySnapshot> BuildingServicePolicyRecords { get; }
        public IReadOnlyList<BuildingServiceDistrictHistorySnapshot> BuildingServiceDistrictRecords { get; }
        public IReadOnlyList<TransportLineFareHistorySnapshot> TransportLineFareRecords { get; }
        public IReadOnlyList<TransportVehicleSelectionHistorySnapshot> TransportVehicleSelections { get; }
        public IReadOnlyList<TransportLineServiceHistorySnapshot> TransportLineServices { get; }
        public IReadOnlyList<TransportLineVehicleCountHistorySnapshot> TransportLineVehicleCounts { get; }
        public IReadOnlyList<TransportLineDeleteHistorySnapshot> TransportLineDeletions { get; }
        public IReadOnlyList<TransportLineColorHistorySnapshot> TransportLineColors { get; }

        public TaskHistorySelection SelectTaskStopDecision(string taskId, long expectedControlVersion)
        {
            RequireTaskHistory();
            TaskCommandHash.Stop(taskId, expectedControlVersion);
            var selected = TaskRecords.FirstOrDefault(row => row.Entry is TaskStopped stop &&
                stop.TaskId == taskId && stop.ExpectedControlVersion == expectedControlVersion);
            return new TaskHistorySelection(Source, selected);
        }

        internal TaskHistorySelection SelectTaskSubmission(SubmissionKey key, TaskDecisionKind expected)
        {
            RequireTaskHistory();
            foreach (var row in TaskRecords)
            {
                var (decision, kind) = row.Entry switch
                {
                    TaskCreated created => (created.Decision, TaskDecisionKind.Create),
                    TaskGoalRevised revised => (revised.Decision, TaskDecisionKind.ReviseGoal),
                    TaskStopped stopped => (stopped.Decision, TaskDecisionKind.Stop),
                    _ => throw new InvalidOperationException("Task checkpoint contains an unexpected row.")
                };
                if (!decision.Key.Equals(key)) continue;
                if (kind != expected) throw new OperationRejectedException("COMMAND_KIND_MISMATCH");
                return new TaskHistorySelection(Source, row);
            }
            return new TaskHistorySelection(Source, null);
        }

        internal TaskGoalRevisionFacts? SelectTaskGoal(string taskId, long revision)
        {
            RequireTaskHistory();
            return Tasks.FirstOrDefault(task => task.TaskId == taskId)?.FindGoal(revision);
        }

        private void RequireTaskHistory()
        {
            if (Source.FormatVersion != 2 || Source.JournalSchemaRevision != 3)
                throw new OperationRejectedException("HISTORY_UNAVAILABLE");
        }

        public OperationHistoryCheckpointV2 ToContractV2()
        {
            if (FrameVersion != 2 || Source.JournalSchemaRevision != 3)
                throw new NotSupportedException("operation-history-checkpoint:2 requires a mixed journal source.");
            return ToBaseContract();
        }

        public OperationHistoryCheckpointV3 ToContractV3()
        {
            if (FrameVersion != 3) throw new NotSupportedException("The projection requires a different history format.");
            return new OperationHistoryCheckpointV3 { Base = ToBaseContract(), SaveRecords = SaveRecords.Select(record => record.ToContract()).ToList() };
        }

        public OperationHistoryCheckpointV4 ToContractV4()
        {
            if (FrameVersion != 4) throw new NotSupportedException("The projection requires a different history format.");
            return new OperationHistoryCheckpointV4 { Base = ToBaseContract(), SaveRecords = SaveRecords.Select(record => record.ToContract()).ToList(),
                AutosaveRecords = AutosaveRecords.Select(record => record.ToContract()).ToList() };
        }

        public OperationHistoryCheckpointV5 ToContractV5()
        {
            if (FrameVersion != 5) throw new NotSupportedException("The projection requires a different history format.");
            return new OperationHistoryCheckpointV5 { Base = ToBaseContract(), SaveRecords = SaveRecords.Select(record => record.ToContract()).ToList(),
                AutosaveRecords = AutosaveRecords.Select(record => record.ToContract()).ToList(),
                SimulationRecords = SimulationRecords.Select(record => record.ToContract()).ToList() };
        }

        public OperationHistoryCheckpointV6 ToContractV6()
        {
            if (FrameVersion != 6) throw new NotSupportedException("The projection requires a different history format.");
            return new OperationHistoryCheckpointV6 { Base = ToBaseContract(), SaveRecords = SaveRecords.Select(record => record.ToContract()).ToList(),
                AutosaveRecords = AutosaveRecords.Select(record => record.ToContract()).ToList(),
                SimulationRecords = SimulationRecords.Select(record => record.ToContract()).ToList(),
                AdvanceRecords = AdvanceRecords.Select(record => record.ToContract()).ToList() };
        }

        public OperationHistoryCheckpointV7 ToContractV7()
        {
            if (FrameVersion != 7) throw new NotSupportedException("The projection requires a different history format.");
            return new OperationHistoryCheckpointV7 { Base = ToBaseContract(), SaveRecords = SaveRecords.Select(record => record.ToContract()).ToList(),
                AutosaveRecords = AutosaveRecords.Select(record => record.ToContract()).ToList(),
                SimulationRecords = SimulationRecords.Select(record => record.ToContract()).ToList(),
                AdvanceRecords = AdvanceRecords.Select(record => record.ToContract()).ToList(),
                MilestoneRecords = MilestoneRecords.Select(record => record.ToContract()).ToList() };
        }

        public OperationHistoryCheckpointV8 ToContractV8()
        {
            if (FrameVersion != 8) throw new NotSupportedException("The projection requires a different history format.");
            return new OperationHistoryCheckpointV8 { Base = ToBaseContract(), SaveRecords = SaveRecords.Select(record => record.ToContract()).ToList(),
                AutosaveRecords = AutosaveRecords.Select(record => record.ToContract()).ToList(),
                SimulationRecords = SimulationRecords.Select(record => record.ToContract()).ToList(),
                AdvanceRecords = AdvanceRecords.Select(record => record.ToContract()).ToList(),
                MilestoneRecords = MilestoneRecords.Select(record => record.ToContract()).ToList(),
                DevelopmentRecords = DevelopmentRecords.Select(record => record.ToContract()).ToList() };
        }

        public OperationHistoryCheckpointV9 ToContractV9()
        {
            if (FrameVersion != 9) throw new NotSupportedException("The projection requires a different history format.");
            return new OperationHistoryCheckpointV9 { Base = ToBaseContract(), SaveRecords = SaveRecords.Select(record => record.ToContract()).ToList(),
                AutosaveRecords = AutosaveRecords.Select(record => record.ToContract()).ToList(),
                SimulationRecords = SimulationRecords.Select(record => record.ToContract()).ToList(),
                AdvanceRecords = AdvanceRecords.Select(record => record.ToContract()).ToList(),
                MilestoneRecords = MilestoneRecords.Select(record => record.ToContract()).ToList(),
                DevelopmentRecords = DevelopmentRecords.Select(record => record.ToContract()).ToList(),
                LandPurchaseRecords = LandPurchaseRecords.Select(record => record.ToContract()).ToList() };
        }

        public OperationHistoryCheckpointV10 ToContractV10()
        {
            if (FrameVersion != 10) throw new NotSupportedException("The projection requires a different history format.");
            return new OperationHistoryCheckpointV10 { Base = ToBaseContract(), SaveRecords = SaveRecords.Select(record => record.ToContract()).ToList(),
                AutosaveRecords = AutosaveRecords.Select(record => record.ToContract()).ToList(),
                SimulationRecords = SimulationRecords.Select(record => record.ToContract()).ToList(),
                AdvanceRecords = AdvanceRecords.Select(record => record.ToContract()).ToList(),
                MilestoneRecords = MilestoneRecords.Select(record => record.ToContract()).ToList(),
                DevelopmentRecords = DevelopmentRecords.Select(record => record.ToContract()).ToList(),
                LandPurchaseRecords = LandPurchaseRecords.Select(record => record.ToContract()).ToList(),
                TaskResumeProofs = TaskHistoryContractMapper.WriteResumeProofs(TaskRecords) };
        }

        public OperationHistoryCheckpointV11 ToContractV11()
        {
            if (FrameVersion != 11) throw new NotSupportedException("The projection requires a different history format.");
            return ToContractWithLoadReasons();
        }

        public OperationHistoryCheckpointV12 ToContractV12()
        {
            if (FrameVersion != 12) throw new NotSupportedException("The projection requires a different history format.");
            return WithGameExits(ToContractWithLoadReasons(), GameExitRecords.Select(record => record.ToContract()).ToList());
        }

        public OperationHistoryCheckpointV13 ToContractV13()
        {
            if (FrameVersion != 13) throw new NotSupportedException("The projection requires a different history format.");
            return WithObjectNames(ToContractWithLoadReasons(), GameExitRecords.Select(row => row.ToContract()).ToList(),
                ObjectNameRecords.Select(row => row.ToContract()).ToList());
        }

        public OperationHistoryCheckpointV14 ToContractV14()
        {
            if (FrameVersion != 14) throw new NotSupportedException("The projection requires a different history format.");
            return RoadHistoryBase();
        }

        public OperationHistoryCheckpointV15 ToContractV15()
        {
            if (FrameVersion != 15) throw new NotSupportedException("The projection requires a different history format.");
            return WithRoadBuild(RoadHistoryBase(), RoadBuildRecords.Select(row => row.ToContract()).ToList());
        }

        private static OperationHistoryCheckpointV15 WithRoadBuild(OperationHistoryCheckpointV14 history, List<RoadBuildRecord> road) =>
            new() { Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords,
                MilestoneRecords = history.MilestoneRecords, DevelopmentRecords = history.DevelopmentRecords,
                LandPurchaseRecords = history.LandPurchaseRecords, TaskResumeProofs = history.TaskResumeProofs,
                LoadReasons = history.LoadReasons, GameExitRecords = history.GameExitRecords, ObjectNameRecords = history.ObjectNameRecords,
                ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = road };

        public OperationHistoryCheckpointV16 ToContractV16()
        {
            if (FrameVersion != 16) throw new NotSupportedException("The projection requires a different history format.");
            return WithBuildingBuild(RoadHistoryBase(), RoadBuildRecords.Select(row => row.ToContract()).ToList(),
                BuildingBuildRecords.Select(row => row.ToContract()).ToList());
        }

        private static OperationHistoryCheckpointV16 WithBuildingBuild(OperationHistoryCheckpointV14 history,
            List<RoadBuildRecord> road, List<BuildingBuildRecord> buildings) =>
            new() { Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords,
                MilestoneRecords = history.MilestoneRecords, DevelopmentRecords = history.DevelopmentRecords,
                LandPurchaseRecords = history.LandPurchaseRecords, TaskResumeProofs = history.TaskResumeProofs,
                LoadReasons = history.LoadReasons, GameExitRecords = history.GameExitRecords, ObjectNameRecords = history.ObjectNameRecords,
                ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = road, BuildingBuildRecords = buildings };

        public OperationHistoryCheckpointV17 ToContractV17()
        {
            if (FrameVersion != 17) throw new NotSupportedException("The projection requires a different history format.");
            return WithRoadEvidence(RoadHistoryBase(), RoadBuildRecords.Select(row => row.ToContractV2()).ToList(),
                BuildingBuildRecords.Select(row => row.ToContract()).ToList());
        }

        public OperationHistoryCheckpointV18 ToContractV18()
        {
            if (FrameVersion != 18) throw new NotSupportedException("The projection requires a different history format.");
            return FixedUpgradeHistoryBase();
        }

        public OperationHistoryCheckpointV19 ToContractV19()
        {
            if (FrameVersion != 19) throw new NotSupportedException("The projection requires a different history format.");
            return WithRoadZoning(FixedUpgradeHistoryBase(), RoadZoningRecords.Select(row => row.ToContract()).ToList());
        }

        public OperationHistoryCheckpointV20 ToContractV20()
        {
            if (FrameVersion != 20) throw new NotSupportedException("The projection requires a different history format.");
            return WithRoadZoningSettlement(FixedUpgradeHistoryBase(), RoadZoningRecords.Select(row => row.ToContractV2()).ToList());
        }

        public OperationHistoryCheckpointV21 ToContractV21()
        {
            if (FrameVersion != 21) throw new InvalidOperationException("Signed fixed upgrade history was not selected.");
            return SignedUpgradeHistoryBase();
        }

        public OperationHistoryCheckpointV22 ToContractV22()
        {
            if (FrameVersion != 22) throw new InvalidOperationException("Facility policy history was not selected.");
            return ServicePolicyHistoryBase();
        }

        public OperationHistoryCheckpointV23 ToContractV23()
        {
            if (FrameVersion != 23) throw new InvalidOperationException("Facility district history was not selected.");
            return ServiceDistrictHistoryBase();
        }

        public OperationHistoryCheckpointV24 ToContractV24()
        {
            if (FrameVersion != 24) throw new InvalidOperationException("Line fare history was not selected.");
            return LineFareHistoryBase();
        }

        public OperationHistoryCheckpointV25 ToContractV25()
        {
            if (FrameVersion != 25) throw new InvalidOperationException("Vehicle selection history was not selected.");
            return VehicleSelectionHistoryBase();
        }

        private OperationHistoryCheckpointV25 VehicleSelectionHistoryBase()
        {
            var history = LineFareHistoryBase();
            return new OperationHistoryCheckpointV25 {
                Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
                DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
                TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = history.GameExitRecords,
                ObjectNameRecords = history.ObjectNameRecords, ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = history.RoadBuildRecords,
                BuildingBuildRecords = history.BuildingBuildRecords, FixedUpgradeRecords = history.FixedUpgradeRecords, RoadZoningRecords = history.RoadZoningRecords,
                BuildingServicePolicyRecords = history.BuildingServicePolicyRecords, BuildingServiceDistrictRecords = history.BuildingServiceDistrictRecords,
                TransportLineFareRecords = history.TransportLineFareRecords,
                TransportVehicleSelectionRecords = TransportVehicleSelections.Select(row => row.ToContract()).ToList()
            };
        }

        public OperationHistoryCheckpointV26 ToContractV26()
        {
            if (FrameVersion != 26) throw new InvalidOperationException("Line service history was not selected.");
            var history = VehicleSelectionHistoryBase();
            return new OperationHistoryCheckpointV26 {
                Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
                DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
                TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = history.GameExitRecords,
                ObjectNameRecords = history.ObjectNameRecords, ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = history.RoadBuildRecords,
                BuildingBuildRecords = history.BuildingBuildRecords, FixedUpgradeRecords = history.FixedUpgradeRecords, RoadZoningRecords = history.RoadZoningRecords,
                BuildingServicePolicyRecords = history.BuildingServicePolicyRecords, BuildingServiceDistrictRecords = history.BuildingServiceDistrictRecords,
                TransportLineFareRecords = history.TransportLineFareRecords,
                TransportVehicleSelectionRecords = history.TransportVehicleSelectionRecords,
                TransportLineServiceRecords = TransportLineServices.Select(row => row.ToContract()).ToList()
            };
        }

        public OperationHistoryCheckpointV27 ToContractV27()
        {
            if (FrameVersion != 27) throw new InvalidOperationException("Vehicle allocation history was not selected.");
            return LineAllocationHistoryBase();
        }

        public OperationHistoryCheckpointV28 ToContractV28()
        {
            if (FrameVersion != 28) throw new InvalidOperationException("Line deletion history was not selected.");
            var history = LineAllocationHistoryBase();
            return new OperationHistoryCheckpointV28 {
                Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
                DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
                TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = history.GameExitRecords,
                ObjectNameRecords = history.ObjectNameRecords, ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = history.RoadBuildRecords,
                BuildingBuildRecords = history.BuildingBuildRecords, FixedUpgradeRecords = history.FixedUpgradeRecords, RoadZoningRecords = history.RoadZoningRecords,
                BuildingServicePolicyRecords = history.BuildingServicePolicyRecords, BuildingServiceDistrictRecords = history.BuildingServiceDistrictRecords,
                TransportLineFareRecords = history.TransportLineFareRecords, TransportVehicleSelectionRecords = history.TransportVehicleSelectionRecords,
                TransportLineServiceRecords = history.TransportLineServiceRecords, TransportLineVehicleCountRecords = history.TransportLineVehicleCountRecords,
                TransportLineDeleteRecords = TransportLineDeletions.Select(row => row.ToContract()).ToList()
            };
        }

        public OperationHistoryCheckpointV29 ToContractV29()
        {
            if (FrameVersion != 29) throw new InvalidOperationException("Line color history was not selected.");
            var history = LineAllocationHistoryBase();
            return new OperationHistoryCheckpointV29 {
                Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
                DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
                TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = history.GameExitRecords,
                ObjectNameRecords = history.ObjectNameRecords, ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = history.RoadBuildRecords,
                BuildingBuildRecords = history.BuildingBuildRecords, FixedUpgradeRecords = history.FixedUpgradeRecords, RoadZoningRecords = history.RoadZoningRecords,
                BuildingServicePolicyRecords = history.BuildingServicePolicyRecords, BuildingServiceDistrictRecords = history.BuildingServiceDistrictRecords,
                TransportLineFareRecords = history.TransportLineFareRecords, TransportVehicleSelectionRecords = history.TransportVehicleSelectionRecords,
                TransportLineServiceRecords = history.TransportLineServiceRecords, TransportLineVehicleCountRecords = history.TransportLineVehicleCountRecords,
                TransportLineDeleteRecords = TransportLineDeletions.Select(row => row.ToContract()).ToList(),
                TransportLineColorRecords = TransportLineColors.Select(row => row.ToContract()).ToList()
            };
        }

        private OperationHistoryCheckpointV27 LineAllocationHistoryBase()
        {
            var history = VehicleSelectionHistoryBase();
            return new OperationHistoryCheckpointV27 {
                Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
                DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
                TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = history.GameExitRecords,
                ObjectNameRecords = history.ObjectNameRecords, ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = history.RoadBuildRecords,
                BuildingBuildRecords = history.BuildingBuildRecords, FixedUpgradeRecords = history.FixedUpgradeRecords, RoadZoningRecords = history.RoadZoningRecords,
                BuildingServicePolicyRecords = history.BuildingServicePolicyRecords, BuildingServiceDistrictRecords = history.BuildingServiceDistrictRecords,
                TransportLineFareRecords = history.TransportLineFareRecords,
                TransportVehicleSelectionRecords = history.TransportVehicleSelectionRecords,
                TransportLineServiceRecords = TransportLineServices.Select(row => row.ToContract()).ToList(),
                TransportLineVehicleCountRecords = TransportLineVehicleCounts.Select(row => row.ToContract()).ToList()
            };
        }

        private OperationHistoryCheckpointV24 LineFareHistoryBase()
        {
            var history = ServiceDistrictHistoryBase();
            return new OperationHistoryCheckpointV24 {
                Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
                DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
                TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = history.GameExitRecords,
                ObjectNameRecords = history.ObjectNameRecords, ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = history.RoadBuildRecords,
                BuildingBuildRecords = history.BuildingBuildRecords, FixedUpgradeRecords = history.FixedUpgradeRecords,
                RoadZoningRecords = history.RoadZoningRecords, BuildingServicePolicyRecords = history.BuildingServicePolicyRecords,
                BuildingServiceDistrictRecords = history.BuildingServiceDistrictRecords,
                TransportLineFareRecords = TransportLineFareRecords.Select(row => row.ToContract()).ToList()
            };
        }

        private OperationHistoryCheckpointV23 ServiceDistrictHistoryBase() => WithBuildingServiceDistricts(ServicePolicyHistoryBase(),
            BuildingServiceDistrictRecords.Select(row => row.ToContract()).ToList());

        private OperationHistoryCheckpointV22 ServicePolicyHistoryBase() => WithBuildingServicePolicies(SignedUpgradeHistoryBase(),
            BuildingServicePolicyRecords.Select(row => row.ToContract()).ToList());

        private OperationHistoryCheckpointV21 SignedUpgradeHistoryBase() => WithSignedUpgrades(
            FixedUpgradeHistoryBase(includeUpgrades: false), BuildingBuildRecords.Where(row => row.IsFixedUpgrade),
            RoadZoningRecords.Select(row => row.ToContractV2()).ToList());

        private static OperationHistoryCheckpointV22 WithBuildingServicePolicies(OperationHistoryCheckpointV21 history,
            List<BuildingServicePolicyRecord> policies) => new() {
            Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
            SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
            DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
            TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = history.GameExitRecords,
            ObjectNameRecords = history.ObjectNameRecords, ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = history.RoadBuildRecords,
            BuildingBuildRecords = history.BuildingBuildRecords, FixedUpgradeRecords = history.FixedUpgradeRecords,
            RoadZoningRecords = history.RoadZoningRecords, BuildingServicePolicyRecords = policies
        };

        private static OperationHistoryCheckpointV23 WithBuildingServiceDistricts(OperationHistoryCheckpointV22 history,
            List<BuildingServiceDistrictRecord> districts) => new() {
            Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
            SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
            DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
            TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = history.GameExitRecords,
            ObjectNameRecords = history.ObjectNameRecords, ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = history.RoadBuildRecords,
            BuildingBuildRecords = history.BuildingBuildRecords, FixedUpgradeRecords = history.FixedUpgradeRecords,
            RoadZoningRecords = history.RoadZoningRecords, BuildingServicePolicyRecords = history.BuildingServicePolicyRecords,
            BuildingServiceDistrictRecords = districts
        };

        private OperationHistoryCheckpointV18 FixedUpgradeHistoryBase(bool includeUpgrades = true) =>
            WithFixedUpgrade(RoadHistoryBase(), RoadBuildRecords.Select(row => row.ToContractV2()).ToList(),
                BuildingBuildRecords.Where(row => !row.IsFixedUpgrade).Select(row => row.ToContract()).ToList(),
                includeUpgrades ? BuildingBuildRecords.Where(row => row.IsFixedUpgrade).Select(row => row.ToFixedContract()).ToList()
                    : new List<FixedUpgradeRecord>());

        private static OperationHistoryCheckpointV19 WithRoadZoning(OperationHistoryCheckpointV18 history, List<RoadZoningRecord> zoning) => new() {
            Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
            SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords,
            MilestoneRecords = history.MilestoneRecords, DevelopmentRecords = history.DevelopmentRecords,
            LandPurchaseRecords = history.LandPurchaseRecords, TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons,
            GameExitRecords = history.GameExitRecords, ObjectNameRecords = history.ObjectNameRecords,
            ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = history.RoadBuildRecords,
            BuildingBuildRecords = history.BuildingBuildRecords, FixedUpgradeRecords = history.FixedUpgradeRecords,
            RoadZoningRecords = zoning
        };

        private static OperationHistoryCheckpointV20 WithRoadZoningSettlement(OperationHistoryCheckpointV18 history, List<RoadZoningRecordV2> zoning) => new() {
            Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
            SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords,
            MilestoneRecords = history.MilestoneRecords, DevelopmentRecords = history.DevelopmentRecords,
            LandPurchaseRecords = history.LandPurchaseRecords, TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons,
            GameExitRecords = history.GameExitRecords, ObjectNameRecords = history.ObjectNameRecords,
            ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = history.RoadBuildRecords,
            BuildingBuildRecords = history.BuildingBuildRecords, FixedUpgradeRecords = history.FixedUpgradeRecords,
            RoadZoningRecords = zoning
        };

        private static OperationHistoryCheckpointV21 WithSignedUpgrades(OperationHistoryCheckpointV18 history,
            IEnumerable<BuildingBuildHistorySnapshot> upgrades, List<RoadZoningRecordV2> zoning) => new() {
            Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
            SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
            DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
            TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = history.GameExitRecords,
            ObjectNameRecords = history.ObjectNameRecords, ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = history.RoadBuildRecords,
            BuildingBuildRecords = history.BuildingBuildRecords, FixedUpgradeRecords = upgrades.Select(row => row.ToFixedContractV2()).ToList(),
            RoadZoningRecords = zoning,
        };

        private static OperationHistoryCheckpointV18 WithFixedUpgrade(OperationHistoryCheckpointV14 history,
            List<RoadBuildRecordV2> roads, List<BuildingBuildRecord> buildings, List<FixedUpgradeRecord> upgrades) => new() {
                Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords,
                MilestoneRecords = history.MilestoneRecords, DevelopmentRecords = history.DevelopmentRecords,
                LandPurchaseRecords = history.LandPurchaseRecords, TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons,
                GameExitRecords = history.GameExitRecords, ObjectNameRecords = history.ObjectNameRecords,
                ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = roads, BuildingBuildRecords = buildings, FixedUpgradeRecords = upgrades,
            };

        private OperationHistoryCheckpointV14 RoadHistoryBase() =>
            WithZonePaint(ToContractWithLoadReasons(), GameExitRecords.Select(row => row.ToContract()).ToList(),
                ObjectNameRecords.Select(row => row.ToContract()).ToList(), ZonePaintRecords.Select(row => row.ToContract()).ToList());

        private static OperationHistoryCheckpointV17 WithRoadEvidence(OperationHistoryCheckpointV14 history,
            List<RoadBuildRecordV2> road, List<BuildingBuildRecord> buildings) => new() {
                Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords,
                MilestoneRecords = history.MilestoneRecords, DevelopmentRecords = history.DevelopmentRecords,
                LandPurchaseRecords = history.LandPurchaseRecords, TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons,
                GameExitRecords = history.GameExitRecords, ObjectNameRecords = history.ObjectNameRecords,
                ZonePaintRecords = history.ZonePaintRecords, RoadBuildRecords = road, BuildingBuildRecords = buildings,
            };

        private static OperationHistoryCheckpointV14 WithZonePaint(OperationHistoryCheckpointV11 history,
            List<GameExitRecord> gameExits, List<ObjectNameChangeRecord> names, List<ZonePaintRecord> paint) =>
            new OperationHistoryCheckpointV14 { Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
                DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
                TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = gameExits,
                ObjectNameRecords = names, ZonePaintRecords = paint };

        private static OperationHistoryCheckpointV13 WithObjectNames(OperationHistoryCheckpointV11 history,
            List<GameExitRecord> gameExits, List<ObjectNameChangeRecord> names) =>
            new OperationHistoryCheckpointV13 { Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
                DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
                TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = gameExits, ObjectNameRecords = names };

        private static OperationHistoryCheckpointV12 WithGameExits(OperationHistoryCheckpointV11 history, List<GameExitRecord> gameExits) =>
            new OperationHistoryCheckpointV12 { Base = history.Base, SaveRecords = history.SaveRecords, AutosaveRecords = history.AutosaveRecords,
                SimulationRecords = history.SimulationRecords, AdvanceRecords = history.AdvanceRecords, MilestoneRecords = history.MilestoneRecords,
                DevelopmentRecords = history.DevelopmentRecords, LandPurchaseRecords = history.LandPurchaseRecords,
                TaskResumeProofs = history.TaskResumeProofs, LoadReasons = history.LoadReasons, GameExitRecords = gameExits };

        private OperationHistoryCheckpointV11 ToContractWithLoadReasons() =>
            new OperationHistoryCheckpointV11 { Base = ToBaseContract(), SaveRecords = SaveRecords.Select(record => record.ToContract()).ToList(),
                AutosaveRecords = AutosaveRecords.Select(record => record.ToContract()).ToList(),
                SimulationRecords = SimulationRecords.Select(record => record.ToContract()).ToList(),
                AdvanceRecords = AdvanceRecords.Select(record => record.ToContract()).ToList(),
                MilestoneRecords = MilestoneRecords.Select(record => record.ToContract()).ToList(),
                DevelopmentRecords = DevelopmentRecords.Select(record => record.ToContract()).ToList(),
                LandPurchaseRecords = LandPurchaseRecords.Select(record => record.ToContract()).ToList(),
                TaskResumeProofs = TaskHistoryContractMapper.WriteResumeProofs(TaskRecords),
                LoadReasons = Records.Where(record => record.ReasonCode != null).Select(record => new OperationHistoryCheckpointV11LoadReasonsItem {
                    TerminalSequence = record.TerminalSequence, ReasonCode = record.ReasonCode! }).ToList() };

        private OperationHistoryCheckpointV2 ToBaseContract() => new OperationHistoryCheckpointV2
        {
            Source = Source.ToContractV2(),
            Records = Records.Select(record => record.ToContract()).ToList(),
            TaskRecords = TaskRecords.Select(TaskHistoryContractMapper.ToContract).ToList()
        };

        public static HistoryProjection FromMixedConfirmedPrefix(ConfirmedJournalPrefix prefix, string environment,
            string version, string instance, string coreHash, long publishedAtUnixMs)
        {
            if (prefix == null) throw new ArgumentNullException(nameof(prefix));
            if (prefix.JournalSchemaRevision != 3)
                throw new NotSupportedException("operation-history-checkpoint:2 requires journal business family 3.");
            if (!prefix.ThroughBytes.HasValue)
                throw new ArgumentException("Mixed history requires actual confirmed frame bytes.", nameof(prefix));

            var folded = JournalFactsFold.FoldMixed(prefix.Records, prefix.CompactedSeedFrames);
            if (!folded.AllRecordsValid || folded.ValidRecordCount < 1 || folded.ValidRecordCount != prefix.Records.Count ||
                folded.StoreId == null || folded.EnvironmentId != environment || folded.ThroughSequence != prefix.ThroughSequence)
                throw new ArgumentException("Mixed history source prefix invalid.", nameof(prefix));
            var taskRecords = prefix.Records.Where(record => TaskJournalReducer.IsMetadata(record.Entry)).ToArray();
            // Keep the original global sequence in every projection.
            var value = new OperationHistoryCheckpointV2
            {
                Source = new HistorySourceV2
                {
                    FormatVersion = 2, ProductId = "skylineslink", EnvironmentId = environment,
                    StoreId = folded.StoreId, ThroughSequence = prefix.ThroughSequence,
                    ProducerVersion = version, ProducerInstanceId = instance,
                    ProducerCoreManifestSha256 = coreHash, JournalSchemaRevision = 3,
                    PublishedAtUnixMs = publishedAtUnixMs,
                    Selection = HistorySourceSnapshot.MixedSelection, ThroughBytes = prefix.ThroughBytes.Value
                },
                Records = new List<HistoryRecord>(),
                TaskRecords = taskRecords.Select(TaskHistoryContractMapper.ToContract).ToList()
            };
            var saves = new List<SaveHistoryRecord>();
            var autosaves = new List<AutosaveHistoryRecord>();
            var simulations = new List<SimulationSpeedRecord>();
            var advances = new List<SimulationAdvanceRecord>();
            var milestones = new List<MilestoneCloseRecord>();
            var development = new List<DevelopmentUnlockRecord>();
            var land = new List<LandPurchaseRecord>();
            List<GameExitRecord>? gameExits = null;
            List<ObjectNameChangeRecord>? names = null;
            List<ZonePaintRecord>? paint = null;
            List<RoadBuildHistorySnapshot>? road = null;
            List<BuildingBuildRecord>? buildings = null;
            List<BuildingBuildHistorySnapshot>? upgrades = null;
            List<RoadZoningHistorySnapshot>? zoning = null;
            List<BuildingServicePolicyHistorySnapshot>? policies = null;
            List<BuildingServiceDistrictHistorySnapshot>? districts = null;
            List<TransportLineFareHistorySnapshot>? fares = null;
            List<TransportVehicleSelectionHistorySnapshot>? vehicleSelections = null;
            List<TransportLineServiceHistorySnapshot>? lineServices = null;
            List<TransportLineVehicleCountHistorySnapshot>? lineVehicleCounts = null;
            List<TransportLineDeleteHistorySnapshot>? lineDeletions = null;
            List<TransportLineColorHistorySnapshot>? lineColors = null;
            List<OperationHistoryCheckpointV11LoadReasonsItem>? loadReasons = null;
            foreach (var operation in folded.Operations.Where(operation => operation.FinalSequence.HasValue).OrderBy(operation => operation.FinalSequence))
            {
                switch (operation.MutationFinal)
                {
                    case null when operation.Final != null:
                        value.Records.Add(HistoryRecordSnapshot.FromOperationFacts(operation));
                        if (operation.Intent.Target is LoadTarget load &&
                            (load.ProviderId == "local" || load.IsNativeContinue || load.IsNativeNewGame || load.IsCloudSave || load.IsReferenceSave))
                            (loadReasons ??= new List<OperationHistoryCheckpointV11LoadReasonsItem>()).Add(new OperationHistoryCheckpointV11LoadReasonsItem {
                                TerminalSequence = operation.FinalSequence!.Value, ReasonCode = operation.Final.ReasonCode });
                        break;
                    case SaveOperationFinished: saves.Add(SaveHistoryRecordSnapshot.FromOperationFacts(operation)); break;
                    case AutosaveSettingsFinished: autosaves.Add(AutosaveHistoryRecordSnapshot.FromOperationFacts(operation)); break;
                    case SimulationSpeedFinished: simulations.Add(SimulationSpeedHistorySnapshot.FromOperationFacts(operation)); break;
                    case SimulationAdvanceFinished: advances.Add(SimulationAdvanceHistorySnapshot.FromOperationFacts(operation)); break;
                    case MilestoneCloseFinished: milestones.Add(MilestoneCloseHistorySnapshot.FromOperationFacts(operation)); break;
                    case LandPurchaseFinished: land.Add(LandPurchaseHistorySnapshot.FromOperationFacts(operation)); break;
                    case DevelopmentUnlockFinished: development.Add(DevelopmentUnlockHistorySnapshot.FromOperationFacts(operation)); break;
                    case GameExitFinished:
                        (gameExits ??= new List<GameExitRecord>()).Add(GameExitHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case ObjectNameChangeFinished:
                        (names ??= new List<ObjectNameChangeRecord>()).Add(ObjectNameHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case ZonePaintFinished:
                        (paint ??= new List<ZonePaintRecord>()).Add(ZonePaintHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case RoadBuildFinished:
                        (road ??= new List<RoadBuildHistorySnapshot>()).Add(RoadBuildHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case RoadZoningFinished:
                        (zoning ??= new List<RoadZoningHistorySnapshot>()).Add(RoadZoningHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case BuildingServicePolicyFinished:
                        (policies ??= new List<BuildingServicePolicyHistorySnapshot>()).Add(BuildingServicePolicyHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case BuildingServiceDistrictFinished:
                        (districts ??= new List<BuildingServiceDistrictHistorySnapshot>()).Add(BuildingServiceDistrictHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case TransportLineFareFinished:
                        (fares ??= new List<TransportLineFareHistorySnapshot>()).Add(TransportLineFareHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case TransportLineServiceFinished:
                        (lineServices ??= new List<TransportLineServiceHistorySnapshot>()).Add(TransportLineServiceHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case TransportLineVehicleCountFinished:
                        (lineVehicleCounts ??= new List<TransportLineVehicleCountHistorySnapshot>()).Add(TransportLineVehicleCountHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case TransportLineColorFinished:
                        (lineColors ??= new List<TransportLineColorHistorySnapshot>()).Add(TransportLineColorHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case TransportLineDeleteFinished:
                        (lineDeletions ??= new List<TransportLineDeleteHistorySnapshot>()).Add(TransportLineDeleteHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case TransportVehicleSelectionFinished:
                        (vehicleSelections ??= new List<TransportVehicleSelectionHistorySnapshot>()).Add(TransportVehicleSelectionHistorySnapshot.FromOperationFacts(operation));
                        break;
                    case BuildingBuildFinished { IsFixedUpgrade: true }:
                        (upgrades ??= new List<BuildingBuildHistorySnapshot>()).Add(BuildingBuildHistorySnapshot.FromFixedFacts(operation));
                        break;
                    case BuildingBuildFinished:
                        (buildings ??= new List<BuildingBuildRecord>()).Add(BuildingBuildHistorySnapshot.FromOperationFacts(operation));
                        break;
                    default: throw new NotSupportedException("A confirmed operation has no history projection.");
                }
            }
            var resumeProofs = TaskHistoryContractMapper.WriteResumeProofs(taskRecords);
            if (policies != null || districts != null || fares != null || vehicleSelections != null || lineServices != null ||
                lineVehicleCounts != null || lineDeletions != null || lineColors != null)
                return ReadMixedRows(value, saves, autosaves, simulations, advances, milestones, development, land, resumeProofs,
                    loadReasons, gameExits, names, paint, road?.ToArray(), buildings, upgrades, zoning?.ToArray(),
                    policies?.ToArray(), districts?.ToArray(), fares?.ToArray(), vehicleSelections?.ToArray(), lineServices?.ToArray(),
                    lineVehicleCounts?.ToArray(), lineDeletions?.ToArray(), lineColors?.ToArray());
            if (loadReasons != null || gameExits != null || names != null || paint != null || road != null ||
                buildings != null || upgrades != null || zoning != null)
            {
                var history = new OperationHistoryCheckpointV11 { Base = value, SaveRecords = saves, AutosaveRecords = autosaves,
                    SimulationRecords = simulations, AdvanceRecords = advances, MilestoneRecords = milestones, DevelopmentRecords = development,
                    LandPurchaseRecords = land, TaskResumeProofs = resumeProofs, LoadReasons = loadReasons ?? new List<OperationHistoryCheckpointV11LoadReasonsItem>() };
                if (paint != null || road != null || buildings != null || upgrades != null || zoning != null)
                {
                    var zoned = WithZonePaint(history, gameExits ?? new List<GameExitRecord>(), names ?? new List<ObjectNameChangeRecord>(),
                        paint ?? new List<ZonePaintRecord>());
                    if (upgrades != null || zoning != null)
                    {
                        bool signedUpgrade = upgrades?.Any(row => row.HasSignedQuote) == true;
                        var fixedHistory = WithFixedUpgrade(zoned, road?.Select(row => row.ToContractV2()).ToList() ?? new List<RoadBuildRecordV2>(),
                            buildings ?? new List<BuildingBuildRecord>(), signedUpgrade || upgrades == null
                                ? new List<FixedUpgradeRecord>() : upgrades.Select(row => row.ToFixedContract()).ToList());
                        if (signedUpgrade) return FromContract(WithSignedUpgrades(fixedHistory, upgrades!,
                            zoning?.Select(row => row.ToContractV2()).ToList() ?? new List<RoadZoningRecordV2>()));
                        if (zoning == null) return FromContract(fixedHistory);
                        return zoning.Any(row => row.HasSettlementEvidence)
                            ? FromContract(WithRoadZoningSettlement(fixedHistory, zoning.Select(row => row.ToContractV2()).ToList()))
                            : FromContract(WithRoadZoning(fixedHistory, zoning.Select(row => row.ToContract()).ToList()));
                    }
                    if (road?.Any(row => row.HasReplacements) == true)
                        return FromContract(WithRoadEvidence(zoned, road.Select(row => row.ToContractV2()).ToList(), buildings ?? new List<BuildingBuildRecord>()));
                    var legacyRoad = road?.Select(row => row.ToContract()).ToList();
                    if (buildings != null) return FromContract(WithBuildingBuild(zoned, legacyRoad ?? new List<RoadBuildRecord>(), buildings));
                    return legacyRoad == null ? FromContract(zoned) : FromContract(WithRoadBuild(zoned, legacyRoad));
                }
                if (names != null) return FromContract(WithObjectNames(history, gameExits ?? new List<GameExitRecord>(), names));
                return gameExits == null ? FromContract(history) : FromContract(WithGameExits(history, gameExits));
            }
            if (resumeProofs.Count != 0)
                return FromContract(new OperationHistoryCheckpointV10 { Base = value, SaveRecords = saves, AutosaveRecords = autosaves,
                    SimulationRecords = simulations, AdvanceRecords = advances, MilestoneRecords = milestones, DevelopmentRecords = development,
                    LandPurchaseRecords = land, TaskResumeProofs = resumeProofs });
            if (land.Count != 0)
                return FromContract(new OperationHistoryCheckpointV9 { Base = value, SaveRecords = saves, AutosaveRecords = autosaves,
                    SimulationRecords = simulations, AdvanceRecords = advances, MilestoneRecords = milestones, DevelopmentRecords = development,
                    LandPurchaseRecords = land });
            if (development.Count != 0)
                return FromContract(new OperationHistoryCheckpointV8 { Base = value, SaveRecords = saves, AutosaveRecords = autosaves,
                    SimulationRecords = simulations, AdvanceRecords = advances, MilestoneRecords = milestones, DevelopmentRecords = development });
            if (milestones.Count != 0)
                return FromContract(new OperationHistoryCheckpointV7 { Base = value, SaveRecords = saves, AutosaveRecords = autosaves,
                    SimulationRecords = simulations, AdvanceRecords = advances, MilestoneRecords = milestones });
            if (advances.Count != 0)
                return FromContract(new OperationHistoryCheckpointV6 { Base = value, SaveRecords = saves, AutosaveRecords = autosaves,
                    SimulationRecords = simulations, AdvanceRecords = advances });
            if (simulations.Count != 0)
                return FromContract(new OperationHistoryCheckpointV5 { Base = value, SaveRecords = saves, AutosaveRecords = autosaves, SimulationRecords = simulations });
            if (autosaves.Count != 0)
                return FromContract(new OperationHistoryCheckpointV4 { Base = value, SaveRecords = saves, AutosaveRecords = autosaves });
            return saves.Count == 0 ? FromContract(value) : FromContract(new OperationHistoryCheckpointV3 { Base = value, SaveRecords = saves });
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV2 value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ContractCodec.EncodeOperationHistoryCheckpointV2(value);
            return ReadMixedRows(value, Array.Empty<SaveHistoryRecord>(), Array.Empty<AutosaveHistoryRecord>());
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV3 value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ContractCodec.EncodeOperationHistoryCheckpointV3(value);
            return ReadMixedRows(value.Base, value.SaveRecords, Array.Empty<AutosaveHistoryRecord>());
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV4 value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ContractCodec.EncodeOperationHistoryCheckpointV4(value);
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV5 value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ContractCodec.EncodeOperationHistoryCheckpointV5(value);
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV6 value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ContractCodec.EncodeOperationHistoryCheckpointV6(value);
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV7 value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ContractCodec.EncodeOperationHistoryCheckpointV7(value);
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords, value.MilestoneRecords);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV8 value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ContractCodec.EncodeOperationHistoryCheckpointV8(value);
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV9 value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ContractCodec.EncodeOperationHistoryCheckpointV9(value);
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV10 value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ContractCodec.EncodeOperationHistoryCheckpointV10(value);
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV11 value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ContractCodec.EncodeOperationHistoryCheckpointV11(value);
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV12 value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ContractCodec.EncodeOperationHistoryCheckpointV12(value);
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons, value.GameExitRecords);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV13 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV13(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV14 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV14(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV15 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV15(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray());
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV16 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV16(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV17 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV17(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords);
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV18 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV18(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray());
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV19 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV19(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray());
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV20 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV20(value ?? throw new ArgumentNullException(nameof(value)));
            var projection = ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray());
            if (projection.FrameVersion != 20) throw new ArgumentException("Settlement checkpoint has no settlement evidence.", nameof(value));
            return projection;
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV21 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV21(value ?? throw new ArgumentNullException(nameof(value)));
            var projection = ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray());
            if (projection.FrameVersion != 21) throw new ArgumentException("Signed upgrade checkpoint has no signed quote.", nameof(value));
            return projection;
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV22 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV22(value ?? throw new ArgumentNullException(nameof(value)));
            var projection = ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray(),
                value.BuildingServicePolicyRecords.Select(row => new BuildingServicePolicyHistorySnapshot(row)).ToArray());
            if (projection.FrameVersion != 22) throw new ArgumentException("Facility policy checkpoint has no policy record.", nameof(value));
            return projection;
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV23 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV23(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray(),
                value.BuildingServicePolicyRecords.Select(row => new BuildingServicePolicyHistorySnapshot(row)).ToArray(),
                value.BuildingServiceDistrictRecords.Select(row => new BuildingServiceDistrictHistorySnapshot(row)).ToArray());
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV24 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV24(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray(),
                value.BuildingServicePolicyRecords.Select(row => new BuildingServicePolicyHistorySnapshot(row)).ToArray(),
                value.BuildingServiceDistrictRecords.Select(row => new BuildingServiceDistrictHistorySnapshot(row)).ToArray(),
                value.TransportLineFareRecords.Select(row => new TransportLineFareHistorySnapshot(row)).ToArray());
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV25 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV25(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray(),
                value.BuildingServicePolicyRecords.Select(row => new BuildingServicePolicyHistorySnapshot(row)).ToArray(),
                value.BuildingServiceDistrictRecords.Select(row => new BuildingServiceDistrictHistorySnapshot(row)).ToArray(),
                value.TransportLineFareRecords.Select(row => new TransportLineFareHistorySnapshot(row)).ToArray(),
                value.TransportVehicleSelectionRecords.Select(row => new TransportVehicleSelectionHistorySnapshot(row)).ToArray());
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV26 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV26(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray(),
                value.BuildingServicePolicyRecords.Select(row => new BuildingServicePolicyHistorySnapshot(row)).ToArray(),
                value.BuildingServiceDistrictRecords.Select(row => new BuildingServiceDistrictHistorySnapshot(row)).ToArray(),
                value.TransportLineFareRecords.Select(row => new TransportLineFareHistorySnapshot(row)).ToArray(),
                value.TransportVehicleSelectionRecords.Select(row => new TransportVehicleSelectionHistorySnapshot(row)).ToArray(),
                value.TransportLineServiceRecords.Select(row => new TransportLineServiceHistorySnapshot(row)).ToArray());
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV27 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV27(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray(),
                value.BuildingServicePolicyRecords.Select(row => new BuildingServicePolicyHistorySnapshot(row)).ToArray(),
                value.BuildingServiceDistrictRecords.Select(row => new BuildingServiceDistrictHistorySnapshot(row)).ToArray(),
                value.TransportLineFareRecords.Select(row => new TransportLineFareHistorySnapshot(row)).ToArray(),
                value.TransportVehicleSelectionRecords.Select(row => new TransportVehicleSelectionHistorySnapshot(row)).ToArray(),
                value.TransportLineServiceRecords.Select(row => new TransportLineServiceHistorySnapshot(row)).ToArray(),
                value.TransportLineVehicleCountRecords.Select(row => new TransportLineVehicleCountHistorySnapshot(row)).ToArray());
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV28 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV28(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray(),
                value.BuildingServicePolicyRecords.Select(row => new BuildingServicePolicyHistorySnapshot(row)).ToArray(),
                value.BuildingServiceDistrictRecords.Select(row => new BuildingServiceDistrictHistorySnapshot(row)).ToArray(),
                value.TransportLineFareRecords.Select(row => new TransportLineFareHistorySnapshot(row)).ToArray(),
                value.TransportVehicleSelectionRecords.Select(row => new TransportVehicleSelectionHistorySnapshot(row)).ToArray(),
                value.TransportLineServiceRecords.Select(row => new TransportLineServiceHistorySnapshot(row)).ToArray(),
                value.TransportLineVehicleCountRecords.Select(row => new TransportLineVehicleCountHistorySnapshot(row)).ToArray(),
                value.TransportLineDeleteRecords.Select(row => new TransportLineDeleteHistorySnapshot(row)).ToArray());
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV29 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV29(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray(),
                value.BuildingServicePolicyRecords.Select(row => new BuildingServicePolicyHistorySnapshot(row)).ToArray(),
                value.BuildingServiceDistrictRecords.Select(row => new BuildingServiceDistrictHistorySnapshot(row)).ToArray(),
                value.TransportLineFareRecords.Select(row => new TransportLineFareHistorySnapshot(row)).ToArray(),
                value.TransportVehicleSelectionRecords.Select(row => new TransportVehicleSelectionHistorySnapshot(row)).ToArray(),
                value.TransportLineServiceRecords.Select(row => new TransportLineServiceHistorySnapshot(row)).ToArray(),
                value.TransportLineVehicleCountRecords.Select(row => new TransportLineVehicleCountHistorySnapshot(row)).ToArray(),
                value.TransportLineDeleteRecords.Select(row => new TransportLineDeleteHistorySnapshot(row)).ToArray(),
                value.TransportLineColorRecords.Select(row => new TransportLineColorHistorySnapshot(row)).ToArray());
        }

        private static HistoryProjection ReadMixedRows(OperationHistoryCheckpointV2 value, IReadOnlyList<SaveHistoryRecord> saves,
            IReadOnlyList<AutosaveHistoryRecord> autosaves, IReadOnlyList<SimulationSpeedRecord>? simulations = null,
            IReadOnlyList<SimulationAdvanceRecord>? advances = null, IReadOnlyList<MilestoneCloseRecord>? milestones = null,
            IReadOnlyList<DevelopmentUnlockRecord>? development = null, IReadOnlyList<LandPurchaseRecord>? land = null,
            IReadOnlyList<OperationHistoryCheckpointV10TaskResumeProofsItem>? resumeProofs = null,
            IReadOnlyList<OperationHistoryCheckpointV11LoadReasonsItem>? loadReasons = null, IReadOnlyList<GameExitRecord>? gameExits = null,
            IReadOnlyList<ObjectNameChangeRecord>? names = null, IReadOnlyList<ZonePaintRecord>? paint = null,
            RoadBuildHistorySnapshot[]? road = null, IReadOnlyList<BuildingBuildRecord>? buildings = null,
            IReadOnlyList<BuildingBuildHistorySnapshot>? upgrades = null, RoadZoningHistorySnapshot[]? zoning = null,
            BuildingServicePolicyHistorySnapshot[]? policies = null, BuildingServiceDistrictHistorySnapshot[]? districts = null,
            TransportLineFareHistorySnapshot[]? fares = null, TransportVehicleSelectionHistorySnapshot[]? vehicleSelections = null,
            TransportLineServiceHistorySnapshot[]? lineServices = null,
            TransportLineVehicleCountHistorySnapshot[]? lineVehicleCounts = null,
            TransportLineDeleteHistorySnapshot[]? lineDeletions = null, TransportLineColorHistorySnapshot[]? lineColors = null)
        {
            if (value.Records.Count + saves.Count + autosaves.Count + (simulations?.Count ?? 0) + (advances?.Count ?? 0) +
                (milestones?.Count ?? 0) + (development?.Count ?? 0) + (land?.Count ?? 0) + (gameExits?.Count ?? 0) +
                (names?.Count ?? 0) + (paint?.Count ?? 0) + (road?.Length ?? 0) + (buildings?.Count ?? 0) +
                (upgrades?.Count ?? 0) + (zoning?.Length ?? 0) + (policies?.Length ?? 0) + (districts?.Length ?? 0) + (fares?.Length ?? 0) +
                (vehicleSelections?.Length ?? 0) + (lineServices?.Length ?? 0) + (lineVehicleCounts?.Length ?? 0) +
                (lineDeletions?.Length ?? 0) + (lineColors?.Length ?? 0) > OperationLimits.MaximumRetained ||
                value.TaskRecords.Count >= OperationLimits.MaximumFrames)
                throw new ArgumentException("Mixed history row bound invalid.", nameof(value));
            var source = new HistorySourceSnapshot(value.Source);
            if (source.ThroughSequence > OperationLimits.MaximumFrames || !source.ThroughBytes.HasValue ||
                source.ThroughBytes.Value < 45L * source.ThroughSequence)
                throw new ArgumentException("Mixed history confirmed source bound invalid.", nameof(value));

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var keys = new HashSet<SubmissionKey>();
            var sequences = new HashSet<long>();
            var reasons = loadReasons?.ToDictionary(row => row.TerminalSequence, row => row.ReasonCode);
            var records = new HistoryRecordSnapshot[value.Records.Count];
            for (int index = 0; index < records.Length; index++)
            {
                var row = value.Records[index];
                string? reason = null;
                if (reasons != null && reasons.TryGetValue(row.TerminalSequence, out reason)) reasons.Remove(row.TerminalSequence);
                var record = new HistoryRecordSnapshot(row, reason);
                RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
                records[index] = record;
            }
            if (reasons?.Count > 0) throw new ArgumentException("Mixed history reason has no load terminal.", nameof(value));
            var saveRecords = saves.Select(record => new SaveHistoryRecordSnapshot(record)).ToArray();
            foreach (var record in saveRecords)
            {
                RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            }
            var autosaveRecords = autosaves.Select(record => new AutosaveHistoryRecordSnapshot(record)).ToArray();
            foreach (var record in autosaveRecords)
                RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            var simulationRecords = simulations?.Select(record => new SimulationSpeedHistorySnapshot(record)).ToArray();
            if (simulationRecords != null)
                foreach (var record in simulationRecords)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            var advanceRecords = advances?.Select(record => new SimulationAdvanceHistorySnapshot(record)).ToArray();
            if (advanceRecords != null)
                foreach (var record in advanceRecords)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            var milestoneRecords = milestones?.Select(record => new MilestoneCloseHistorySnapshot(record)).ToArray();
            if (milestoneRecords != null)
                foreach (var record in milestoneRecords)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            var developmentRecords = development?.Select(record => new DevelopmentUnlockHistorySnapshot(record)).ToArray();
            if (developmentRecords != null)
                foreach (var record in developmentRecords)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);

            var landPurchaseRecords = land?.Select(record => new LandPurchaseHistorySnapshot(record)).ToArray();
            if (landPurchaseRecords != null)
                foreach (var record in landPurchaseRecords)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);

            var gameExitRecords = gameExits?.Select(record => new GameExitHistorySnapshot(record)).ToArray();
            if (gameExitRecords != null)
                foreach (var record in gameExitRecords)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);

            var objectNameRecords = names?.Select(record => new ObjectNameHistorySnapshot(record)).ToArray();
            if (objectNameRecords != null)
                foreach (var record in objectNameRecords)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            var zonePaintRecords = paint?.Select(record => new ZonePaintHistorySnapshot(record)).ToArray();
            if (zonePaintRecords != null)
                foreach (var record in zonePaintRecords)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            var roadBuildRecords = road;
            if (roadBuildRecords != null)
                foreach (var record in roadBuildRecords)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            var buildingBuildRecords = (buildings ?? Array.Empty<BuildingBuildRecord>()).Select(record => new BuildingBuildHistorySnapshot(record))
                .Concat(upgrades ?? Array.Empty<BuildingBuildHistorySnapshot>()).ToArray();
            if (buildingBuildRecords != null)
                foreach (var record in buildingBuildRecords)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            if (zoning != null)
                foreach (var record in zoning)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            if (policies != null)
                foreach (var record in policies)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            if (districts != null)
                foreach (var record in districts)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            if (fares != null)
                foreach (var record in fares)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            if (vehicleSelections != null)
                foreach (var record in vehicleSelections)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            if (lineServices != null)
                foreach (var record in lineServices)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            if (lineVehicleCounts != null)
                foreach (var record in lineVehicleCounts)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            if (lineColors != null)
                foreach (var record in lineColors)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);
            if (lineDeletions != null)
                foreach (var record in lineDeletions)
                    RequireOperationIdentity(record.OperationId, record.Key, record.TerminalSequence);

            var taskRecords = new JournalRecord[value.TaskRecords.Count];
            var proofs = resumeProofs?.Count > 0 ? resumeProofs.ToDictionary(item => item.Sequence, item => item.Source) : null;
            var savesById = proofs == null ? null : saveRecords.ToDictionary(item => item.OperationId, StringComparer.Ordinal);
            var reducer = new TaskJournalReducer();
            long previousSequence = 1;
            for (int index = 0; index < taskRecords.Length; index++)
            {
                var row = value.TaskRecords[index];
                if (row.Sequence <= previousSequence || row.Sequence > source.ThroughSequence ||
                    row.EnvironmentId != source.EnvironmentId || !sequences.Add(row.Sequence))
                    throw new ArgumentException("Mixed history metadata source or sequence invalid.", nameof(value));
                TaskSaveSource? resume = null;
                if (proofs != null && proofs.TryGetValue(row.Sequence, out var proof))
                {
                    var version = new LocalSaveVersion(proof.Version.MetadataAssetId, proof.Version.Bytes, proof.Version.Sha256);
                    if (ids.Contains(proof.OperationId) && (!savesById!.TryGetValue(proof.OperationId, out var save) ||
                        save.TerminalSequence >= row.Sequence || !version.Matches(save.Receipt.Artifact)))
                        throw new ArgumentException("Mixed history task save source invalid.", nameof(value));
                    resume = new TaskSaveSource(proof.OperationId, version);
                    proofs.Remove(row.Sequence);
                }
                var record = TaskHistoryContractMapper.FromContract(row, resume);
                if (!reducer.Apply(record, keys))
                    throw new ArgumentException("Mixed history task decision chain invalid.", nameof(value));
                taskRecords[index] = record;
                previousSequence = row.Sequence;
            }
            if (proofs?.Count > 0) throw new ArgumentException("Mixed history task save source has no decision.", nameof(value));
            return new HistoryProjection(source, records, taskRecords, reducer.Snapshot(), saveRecords, autosaveRecords, simulationRecords,
                advanceRecords, milestoneRecords, developmentRecords, landPurchaseRecords, gameExitRecords, objectNameRecords, zonePaintRecords,
                roadBuildRecords, buildingBuildRecords, zoning, policies, districts, fares, vehicleSelections, lineServices, lineVehicleCounts, lineDeletions, lineColors);

            void RequireOperationIdentity(string id, SubmissionKey key, long sequence)
            {
                if (sequence <= 1 || sequence > source.ThroughSequence ||
                    !ids.Add(id) || !keys.Add(key) || !sequences.Add(sequence))
                    throw new ArgumentException("Mixed history operation identity invalid.", nameof(value));
            }
        }
    }

    public sealed class TaskHistorySelection
    {
        internal TaskHistorySelection(HistorySourceSnapshot source, JournalRecord? record)
        { Source = source; Record = record; }
        public HistorySourceSnapshot Source { get; }
        public JournalRecord? Record { get; }
    }
}
