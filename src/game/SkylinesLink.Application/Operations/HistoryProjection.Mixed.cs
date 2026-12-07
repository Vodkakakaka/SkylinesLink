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

        public OperationHistoryCheckpointV30 ToCurrentContract()
        {
            RequireTaskHistory();
            List<OperationHistoryCheckpointV11LoadReasonsItem>? loadReasons = null;
            foreach (var row in Records)
                if (row.ReasonCode is { } reason)
                    (loadReasons ??= new List<OperationHistoryCheckpointV11LoadReasonsItem>()).Add(new() {
                        TerminalSequence = row.TerminalSequence, ReasonCode = reason,
                    });
            List<BuildingBuildRecord>? buildings = null;
            List<FixedUpgradeRecordV2>? upgrades = null;
            foreach (var row in BuildingBuildRecords)
            {
                if (row.IsFixedUpgrade) (upgrades ??= new List<FixedUpgradeRecordV2>()).Add(row.ToFixedContractV2());
                else (buildings ??= new List<BuildingBuildRecord>()).Add(row.ToContract());
            }
            return new OperationHistoryCheckpointV30 {
                Base = ToBaseContract(),
                SaveRecords = WriteRows(SaveRecords, row => row.ToContract()),
                AutosaveRecords = WriteRows(AutosaveRecords, row => row.ToContract()),
                SimulationRecords = WriteRows(SimulationRecords, row => row.ToContract()),
                AdvanceRecords = WriteRows(AdvanceRecords, row => row.ToContract()),
                MilestoneRecords = WriteRows(MilestoneRecords, row => row.ToContract()),
                DevelopmentRecords = WriteRows(DevelopmentRecords, row => row.ToContract()),
                LandPurchaseRecords = WriteRows(LandPurchaseRecords, row => row.ToContract()),
                TaskResumeProofs = PresentRows(TaskHistoryContractMapper.WriteResumeProofs(TaskRecords)),
                LoadReasons = PresentRows(loadReasons),
                GameExitRecords = WriteRows(GameExitRecords, row => row.ToContract()),
                ObjectNameRecords = WriteRows(ObjectNameRecords, row => row.ToContract()),
                ZonePaintRecords = WriteRows(ZonePaintRecords, row => row.ToContract()),
                RoadBuildRecords = WriteRows(RoadBuildRecords, row => row.ToContractV2()),
                BuildingBuildRecords = PresentRows(buildings),
                FixedUpgradeRecords = PresentRows(upgrades),
                RoadZoningRecords = WriteRows(RoadZoningRecords, row => row.ToContractV2()),
                BuildingServicePolicyRecords = WriteRows(BuildingServicePolicyRecords, row => row.ToContract()),
                BuildingServiceDistrictRecords = WriteRows(BuildingServiceDistrictRecords, row => row.ToContract()),
                TransportLineFareRecords = WriteRows(TransportLineFareRecords, row => row.ToContract()),
                TransportVehicleSelectionRecords = WriteRows(TransportVehicleSelections, row => row.ToContract()),
                TransportLineServiceRecords = WriteRows(TransportLineServices, row => row.ToContract()),
                TransportLineVehicleCountRecords = WriteRows(TransportLineVehicleCounts, row => row.ToContract()),
                TransportLineDeleteRecords = WriteRows(TransportLineDeletions, row => row.ToContract()),
                TransportLineColorRecords = WriteRows(TransportLineColors, row => row.ToContract()),
            };
        }

        private static Optional<List<TResult>> WriteRows<T, TResult>(IReadOnlyCollection<T> rows, Func<T, TResult> write)
            => rows.Count == 0 ? default : new Optional<List<TResult>>(rows.Select(write).ToList());

        private static Optional<List<T>> PresentRows<T>(List<T>? rows)
            => rows is { Count: > 0 } ? new Optional<List<T>>(rows) : default;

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
            return ReadMixedRows(value, saves, autosaves, simulations, advances, milestones, development, land, resumeProofs,
                loadReasons, gameExits, names, paint, road?.ToArray(), buildings, upgrades, zoning?.ToArray(),
                policies?.ToArray(), districts?.ToArray(), fares?.ToArray(), vehicleSelections?.ToArray(), lineServices?.ToArray(),
                lineVehicleCounts?.ToArray(), lineDeletions?.ToArray(), lineColors?.ToArray());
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
            if (!projection.RoadZoningRecords.Any(row => row.HasSettlementEvidence))
                throw new ArgumentException("Settlement checkpoint has no settlement evidence.", nameof(value));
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
            if (!projection.BuildingBuildRecords.Any(row => row.HasSignedQuote))
                throw new ArgumentException("Signed upgrade checkpoint has no signed quote.", nameof(value));
            return projection;
        }

        public static HistoryProjection FromContract(OperationHistoryCheckpointV22 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV22(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, value.SaveRecords, value.AutosaveRecords, value.SimulationRecords, value.AdvanceRecords,
                value.MilestoneRecords, value.DevelopmentRecords, value.LandPurchaseRecords, value.TaskResumeProofs, value.LoadReasons,
                value.GameExitRecords, value.ObjectNameRecords, value.ZonePaintRecords,
                value.RoadBuildRecords.Select(row => new RoadBuildHistorySnapshot(row)).ToArray(), value.BuildingBuildRecords,
                value.FixedUpgradeRecords.Select(row => new BuildingBuildHistorySnapshot(row)).ToArray(),
                value.RoadZoningRecords.Select(row => new RoadZoningHistorySnapshot(row)).ToArray(),
                value.BuildingServicePolicyRecords.Select(row => new BuildingServicePolicyHistorySnapshot(row)).ToArray());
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

        public static HistoryProjection FromContract(OperationHistoryCheckpointV30 value)
        {
            ContractCodec.EncodeOperationHistoryCheckpointV30(value ?? throw new ArgumentNullException(nameof(value)));
            return ReadMixedRows(value.Base, ReadRows(value.SaveRecords), ReadRows(value.AutosaveRecords),
                ReadRows(value.SimulationRecords), ReadRows(value.AdvanceRecords), ReadRows(value.MilestoneRecords),
                ReadRows(value.DevelopmentRecords), ReadRows(value.LandPurchaseRecords), ReadRows(value.TaskResumeProofs),
                ReadRows(value.LoadReasons), ReadRows(value.GameExitRecords), ReadRows(value.ObjectNameRecords), ReadRows(value.ZonePaintRecords),
                MapRows(value.RoadBuildRecords, row => new RoadBuildHistorySnapshot(row)), ReadRows(value.BuildingBuildRecords),
                MapRows(value.FixedUpgradeRecords, row => new BuildingBuildHistorySnapshot(row)),
                MapRows(value.RoadZoningRecords, row => new RoadZoningHistorySnapshot(row)),
                MapRows(value.BuildingServicePolicyRecords, row => new BuildingServicePolicyHistorySnapshot(row)),
                MapRows(value.BuildingServiceDistrictRecords, row => new BuildingServiceDistrictHistorySnapshot(row)),
                MapRows(value.TransportLineFareRecords, row => new TransportLineFareHistorySnapshot(row)),
                MapRows(value.TransportVehicleSelectionRecords, row => new TransportVehicleSelectionHistorySnapshot(row)),
                MapRows(value.TransportLineServiceRecords, row => new TransportLineServiceHistorySnapshot(row)),
                MapRows(value.TransportLineVehicleCountRecords, row => new TransportLineVehicleCountHistorySnapshot(row)),
                MapRows(value.TransportLineDeleteRecords, row => new TransportLineDeleteHistorySnapshot(row)),
                MapRows(value.TransportLineColorRecords, row => new TransportLineColorHistorySnapshot(row)));
        }

        private static IReadOnlyList<T> ReadRows<T>(Optional<List<T>> rows)
            => rows.HasValue ? (IReadOnlyList<T>)rows.Value : Array.Empty<T>();

        private static TResult[]? MapRows<T, TResult>(Optional<List<T>> rows, Func<T, TResult> read)
            => rows.HasValue ? rows.Value.Select(read).ToArray() : null;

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
