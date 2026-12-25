using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public abstract class OperationTarget
    {
        internal OperationTarget() { }
    }

    public sealed class SubmissionKey : IEquatable<SubmissionKey>
    {
        public SubmissionKey(string writeContextId, string requestId)
        {
            // 复用同源标量字符串规则；不把 UTF-16 Length 或空白规则叠成第二套 wire 限制。
            var input = new JObject { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] =
                new JObject { ["writeContextId"] = writeContextId, ["requestId"] = requestId } } };
            if (!ContractCatalog.Validate(SchemaIds.OperationQueryV2, input).Valid) throw new ArgumentException("Invalid submission identity.");
            WriteContextId = writeContextId; RequestId = requestId;
        }
        public string WriteContextId { get; }
        public string RequestId { get; }
        public bool Equals(SubmissionKey? other) => other != null && WriteContextId == other.WriteContextId && RequestId == other.RequestId;
        public override bool Equals(object? value) => Equals(value as SubmissionKey);
        public override int GetHashCode() { unchecked { return (WriteContextId.GetHashCode() * 397) ^ RequestId.GetHashCode(); } }
    }

    public sealed class NativeHostIdentity : IEquatable<NativeHostIdentity>
    {
        public NativeHostIdentity(int processId, long creationTime)
        { if (processId < 1 || creationTime < 1) throw new ArgumentOutOfRangeException(nameof(processId)); ProcessId = processId; CreationTime = creationTime; }
        public int ProcessId { get; }
        public long CreationTime { get; }
        public bool Equals(NativeHostIdentity? other) => other != null && ProcessId == other.ProcessId && CreationTime == other.CreationTime;
        public override bool Equals(object? value) => Equals(value as NativeHostIdentity);
        public override int GetHashCode() { unchecked { return (ProcessId * 397) ^ CreationTime.GetHashCode(); } }
    }
    public enum NativeHostState { Alive, Ended, Unknown }
    public interface INativeHostIdentitySource
    {
        NativeHostIdentity Current { get; }
        NativeHostState Observe(NativeHostIdentity identity);
    }

    public sealed class OperationIntent
    {
        public OperationIntent(string operationId, string originInstanceId, SubmissionKey key, string commandHash,
            string profileId, long authorityEpoch, long grantEpoch, WorldContextSnapshot source, OperationTarget target,
            string? profileInstanceId = null, TaskSaveBinding? taskSave = null, TaskSaveSource? taskSaveSource = null)
        {
            if (profileInstanceId != null)
            {
                AuthorizationState.ValidateProfileInstanceId(profileInstanceId); AuthorizationState.ValidateIdentifier(profileId);
                AuthorizationState.ValidateCounter(authorityEpoch); AuthorizationState.ValidateCounter(grantEpoch);
            }
            if (taskSave != null && (target is not LocalSaveTarget || profileInstanceId == null))
                throw new ArgumentException("Task saves require a local save and a recorded actor.", nameof(taskSave));
            if (taskSaveSource != null && (taskSave == null || taskSaveSource.OperationId == operationId))
                throw new ArgumentException("A resumed save requires another save from the same task.", nameof(taskSaveSource));
            TaskSave = taskSave;
            TaskSaveSource = taskSaveSource;
            OperationId = operationId; OriginInstanceId = originInstanceId; Key = key; CommandHash = commandHash;
            ProfileId = profileId; ProfileInstanceId = profileInstanceId; AuthorityEpoch = authorityEpoch; GrantEpoch = grantEpoch; Source = source; Target = target;
        }
        public string OperationId { get; }
        public string OriginInstanceId { get; }
        public SubmissionKey Key { get; }
        public string CommandHash { get; }
        public string ProfileId { get; }
        /// <summary>null只表示原记录未记载；不能从当前同名profile推断历史incarnation。</summary>
        public string? ProfileInstanceId { get; }
        public long AuthorityEpoch { get; }
        public long GrantEpoch { get; }
        public WorldContextSnapshot Source { get; }
        public OperationTarget Target { get; }
        public TaskSaveBinding? TaskSave { get; }
        public TaskSaveSource? TaskSaveSource { get; }
    }

    public sealed class PersistedLoadFacts
    {
        public PersistedLoadFacts(NativeLoadTaskState physicalTaskState, bool? loadReturnValue, LoadTargetMatch targetMatch, bool correlatedTargetReady,
            bool historicalCompletionProven, LoadObservationEnd observationEnd, WorldContextSnapshot? observationContext)
        { NativeLoadCompletion.CheckReturnValue(physicalTaskState, loadReturnValue); PhysicalTaskState = physicalTaskState; LoadReturnValue = loadReturnValue; TargetMatch = targetMatch; CorrelatedTargetReady = correlatedTargetReady;
            HistoricalCompletionProven = historicalCompletionProven; ObservationEnd = observationEnd; ObservationContext = observationContext; }
        public NativeLoadTaskState PhysicalTaskState { get; }
        public bool? LoadReturnValue { get; }
        public LoadTargetMatch TargetMatch { get; }
        public bool CorrelatedTargetReady { get; }
        public bool HistoricalCompletionProven { get; }
        public LoadObservationEnd ObservationEnd { get; }
        public WorldContextSnapshot? ObservationContext { get; }
        public static PersistedLoadFacts From(LoadTransitionSnapshot value)
        {
            // A newer Ready observation may describe a different load. Keep the context that proved this operation's target.
            var proven = value.CorrelatedReadyContext;
            return new PersistedLoadFacts(value.PhysicalTaskState, value.LoadReturnValue,
                proven == null ? value.TargetMatch : LoadTargetMatch.Exact, value.CorrelatedTargetReady,
                value.HistoricalCompletionProven, value.ObservationEnd, proven ?? value.ObservationContext);
        }
    }

    public enum SubmissionKnowledge { NotSubmitted, Submitted, Unknown }
    public abstract class JournalEntry { }
    public sealed class StoreOpened : JournalEntry
    { public StoreOpened(string storeId) { StoreId = storeId; } public string StoreId { get; } }
    public sealed class OperationAccepted : JournalEntry
    { public OperationAccepted(OperationIntent intent) { Intent = intent; } public OperationIntent Intent { get; } }
    public sealed class CommitIntended : JournalEntry
    {
        public CommitIntended(string operationId, OperationTarget target, NativeHostIdentity nativeHost,
            SaveOverwriteRecovery? overwriteRecovery = null)
        {
            if (overwriteRecovery != null && (target is not LocalSaveTarget save || !overwriteRecovery.Matches(save.Previous)))
                throw new ArgumentException("An overwrite recovery proof must fit the selected version.", nameof(overwriteRecovery));
            OperationId = operationId; Target = target; NativeHost = nativeHost; OverwriteRecovery = overwriteRecovery;
        }
        public string OperationId { get; }
        public OperationTarget Target { get; }
        public NativeHostIdentity NativeHost { get; }
        public SaveOverwriteRecovery? OverwriteRecovery { get; }
    }
    public sealed class NativeTerminated : JournalEntry
    {
        public NativeTerminated(string operationId, NativeLoadTaskState state, bool? loadReturnValue, LoadTarget? boundTarget)
        { var completion = new NativeLoadCompletion(state, loadReturnValue); OperationId = operationId; State = completion.PhysicalTaskState; LoadReturnValue = completion.LoadReturnValue; BoundTarget = boundTarget; }
        public string OperationId { get; }
        public NativeLoadTaskState State { get; }
        public bool? LoadReturnValue { get; }
        public LoadTarget? BoundTarget { get; }
    }
    public sealed class OperationFinished : JournalEntry
    {
        public OperationFinished(string operationId, string state, bool mayHaveApplied, SubmissionKnowledge submission,
            string reasonCode, PersistedLoadFacts load)
        { OperationId = operationId; State = state; MayHaveApplied = mayHaveApplied; Submission = submission; ReasonCode = reasonCode; Load = load; }
        public string OperationId { get; }
        public string State { get; }
        public bool MayHaveApplied { get; }
        public SubmissionKnowledge Submission { get; }
        public string ReasonCode { get; }
        public PersistedLoadFacts Load { get; }
    }
    public sealed class JournalRecord
    {
        public JournalRecord(long sequence, string environmentId, JournalEntry entry, int? storedRevision = null)
        {
            SchemaRevision = RevisionFor(entry);
            if (storedRevision.HasValue && storedRevision.Value != SchemaRevision)
                throw new ArgumentException("Journal version does not match the entry type.", nameof(storedRevision));
            Sequence = sequence; EnvironmentId = environmentId; Entry = entry;
        }
        public long Sequence { get; }
        public string EnvironmentId { get; }
        public JournalEntry Entry { get; }
        public int SchemaRevision { get; }
        public const int BaseSchemaRevision = 3;
        private static int RevisionFor(JournalEntry entry)
        {
            if (entry is TaskGoalRevised { ResumeSource: not null }) return 17;
            if (entry is OperationAccepted { Intent: { TaskSaveSource: not null } }) return 16;
            if (entry is OperationAccepted { Intent: { TaskSave: not null } }) return 15;
            if (entry is SaveOverwriteOriginalVerified) return 9;
            if (entry is CommitIntended { OverwriteRecovery: not null }) return 8;
            var target = entry is OperationAccepted accepted ? accepted.Intent.Target : (entry as CommitIntended)?.Target;
            if (target is BuildingServicePolicyTarget || entry is BuildingServicePolicyFinished) return 29;
            if (target is BuildingServiceDistrictTarget || entry is BuildingServiceDistrictFinished) return 30;
            if (target is TransportLineVehicleCountTarget || entry is TransportLineVehicleCountFinished) return 34;
            if (target is EconomyTaxTarget || entry is EconomyTaxFinished) return 37;
            if (target is EconomyServiceFeeTarget || entry is EconomyServiceFeeFinished) return 38;
            if (target is ModActionTarget || entry is ModActionFinished) return 43;
            if (target is CityPolicyTarget || entry is CityPolicyFinished) return 42;
            if (target is EconomyServiceBudgetTarget || entry is EconomyServiceBudgetFinished) return 40;
            if (target is EconomyLoanTarget || entry is EconomyLoanFinished) return 39;
            if (target is TransportLineColorTarget || entry is TransportLineColorFinished) return 36;
            if (target is TransportLineDeleteTarget || entry is TransportLineDeleteFinished) return 35;
            if (target is TransportLineServiceTarget || entry is TransportLineServiceFinished) return 33;
            if (target is TransportVehicleSelectionTarget || entry is TransportVehicleSelectionFinished) return 32;
            if (target is TransportLineFareTarget || entry is TransportLineFareFinished) return 31;
            if (target is BuildingBuildTarget { IsFixedUpgrade: true, ExpectedCost: < 0 } ||
                entry is BuildingBuildFinished { IsFixedUpgrade: true, Charge: < 0 }) return 28;
            if (target is BuildingBuildTarget { IsFixedUpgrade: true } || entry is BuildingBuildFinished { IsFixedUpgrade: true }) return 25;
            if (target is RoadZoningTarget { ExpectedNetAmount: not 0 } || entry is RoadZoningFinished { SettledNetAmount: not null }) return 27;
            if (target is RoadZoningTarget || entry is RoadZoningFinished) return 26;
            if (target is BuildingBuildTarget || entry is BuildingBuildFinished) return 23;
            if (entry is RoadBuildFinished { Replacements: { Count: > 0 } }) return 24;
            if (target is RoadBuildTarget || entry is RoadBuildFinished) return 22;
            if (target is ZonePaintTarget || entry is ZonePaintFinished) return 21;
            if (target is ObjectNameChangeTarget || entry is ObjectNameChangeFinished) return 20;
            if (target is GameExitTarget || entry is GameExitFinished) return 19;
            if (target is LoadTarget { NewGame: not null }) return 18;
            if (target is LandPurchaseTarget || entry is LandPurchaseFinished) return 14;
            if (target is DevelopmentUnlockTarget || entry is DevelopmentUnlockFinished) return 13;
            if (target is MilestoneCloseTarget || entry is MilestoneCloseFinished) return 12;
            if (target is SimulationAdvanceTarget || entry is SimulationAdvanceFinished) return 11;
            if (target is SimulationSpeedTarget || entry is SimulationSpeedFinished) return 10;
            if (target is LocalSaveTarget save) return save.Previous != null ? 7 : save.CapturePreview ? 6 : 4;
            if (entry is SaveOperationFinished) return 4;
            if (target is AutosaveSettingsChangeTarget || entry is AutosaveSettingsFinished) return 5;
            return BaseSchemaRevision;
        }
    }
    public sealed class JournalRecovery
    {
        public JournalRecovery(bool complete, IReadOnlyList<JournalRecord> records, bool durableConfirmed = true, bool incompatible = false, bool retentionApplied = false,
            int compactedSeedFrames = 0)
        {
            if (compactedSeedFrames < 0 || compactedSeedFrames > records.Count || compactedSeedFrames > 0 && !retentionApplied)
                throw new ArgumentOutOfRangeException(nameof(compactedSeedFrames));
            Complete = complete; Records = Array.AsReadOnly(records.ToArray()); DurableConfirmed = durableConfirmed;
            Incompatible = incompatible; RetentionApplied = retentionApplied;
            CompactedSeedFrames = compactedSeedFrames;
        }
        public bool Complete { get; }
        public bool DurableConfirmed { get; }
        public bool Incompatible { get; }
        public bool RetentionApplied { get; }
        public int CompactedSeedFrames { get; }
        public IReadOnlyList<JournalRecord> Records { get; }
    }
    /// <summary>单次水位对应的已确认不可变记录；不携带文件 EOF 或完整业务索引的断言。</summary>
    public sealed class ConfirmedJournalPrefix
    {
        public ConfirmedJournalPrefix(IReadOnlyList<JournalRecord> records, int count, long? throughBytes = null,
            int compactedSeedFrames = 0)
        {
            if (count < 1 || count > OperationLimits.MaximumFrames || count > records.Count) throw new ArgumentOutOfRangeException(nameof(count));
            if (throughBytes.HasValue && throughBytes.Value < 45L * count) throw new ArgumentOutOfRangeException(nameof(throughBytes));
            if (compactedSeedFrames < 0 || compactedSeedFrames > count) throw new ArgumentOutOfRangeException(nameof(compactedSeedFrames));
            var copy = new JournalRecord[count];
            for (int i = 0; i < count; i++) copy[i] = records[i];
            Records = Array.AsReadOnly(copy); ThroughSequence = copy[count - 1].Sequence; ThroughBytes = throughBytes;
            CompactedSeedFrames = compactedSeedFrames;
        }
        public long ThroughSequence { get; }
        // Actual confirmed frame bytes in this store, excluding control slots,
        // unused capacity and rejected tails. Synthetic sources may be unknown.
        public long? ThroughBytes { get; }
        /// <summary>Frames copied from an already verified retention cut, including the new header. Zero for a fresh store.</summary>
        public int CompactedSeedFrames { get; }
        public IReadOnlyList<JournalRecord> Records { get; }
    }
    public enum JournalSlot { Normal, NativeTerminal, Terminal }
    /// <summary>日志端口无法确认本次持久结果；调用方保留既有事实，不据此重试写入。</summary>
    public sealed class JournalPersistenceException : Exception
    {
        public JournalPersistenceException(Exception? cause = null) : base("Journal persistence unavailable.", cause) { }
    }
    public interface IOperationJournalReservation : IDisposable
    { void ValidateEntry(JournalEntry entry); Task<long> AppendAsync(JournalEntry entry, JournalSlot slot); }
    public interface IRecoveryTerminalReservation : IDisposable
    { void ValidateEntry(JournalEntry entry); Task<long> AppendAsync(JournalEntry entry); }
    public interface IOperationJournal
    {
        JournalRecovery Recovery { get; }
        bool IsHealthy { get; }
        Task Completion { get; }
        // A matching store and unchanged lower bound need no copy of its retained records.
        ConfirmedJournalPrefix? CaptureConfirmedPrefix(string? knownStoreId = null, long knownSequence = 0);
        JournalRotationPosition? CaptureRotationPosition();
        IJournalRotation? TryStartRotation(JournalRotationPlan plan);
        // 唯一旁路消费者只投递合并信号；不得在通知中做 IO、折叠或等待。
        IDisposable ObserveConfirmed(Action notification);
        IOperationJournalReservation? TryReserveOperation();
        IOperationJournalReservation? TryReserveOverwriteVerification();
        IRecoveryTerminalReservation? TryReserveRecoveryTerminals(long expectedThroughSequence, int terminalCount);
        // 已预留的 Task 停止信用由同一个 journal 生命周期管理。
        ITaskJournalReservation? TryReserveTaskCreation(string taskId);
        ITaskJournalReservation? TryReserveTaskRevision(string taskId);
        ITaskJournalReservation? TryReserveTaskStop(string taskId);
        Task StopAsync();
    }
    public sealed class OperationLimits
    {
        public const int MaximumRetained = 32;
        public const int MaximumActive = 4;
        public const int MaximumContexts = 8;
        public const int MaximumRequestsPerContext = 8;
        public const int MaximumRecordPayload = 4096;
        public const int MaximumFrame = MaximumRecordPayload + 44;
        public const int MaximumFrames = 129;
        public const int MaximumCommitBatchFrames = 4;
    }
    public sealed class OperationLookupSnapshot
    {
        public OperationLookupSnapshot(string kind, string? operationId = null, string? originInstanceId = null, string? state = null,
            bool mayHaveApplied = false, string? durability = null, PersistedLoadFacts? load = null, bool isObservationCurrent = false,
            string? reason = null, LocalSaveTarget? saveTarget = null, SaveOperationFinished? save = null,
            AutosaveSettingsChangeTarget? autosaveTarget = null, AutosaveSettingsFinished? autosave = null,
            SaveOverwriteRecovery? overwriteRecovery = null, SimulationSpeedTarget? simulationTarget = null, SimulationSpeedFinished? simulation = null,
            SimulationAdvanceTarget? advanceTarget = null, SimulationAdvanceFinished? advance = null,
            MilestoneCloseTarget? milestoneTarget = null, MilestoneCloseFinished? milestone = null,
            DevelopmentUnlockTarget? developmentTarget = null, DevelopmentUnlockFinished? development = null,
            LandPurchaseTarget? landPurchaseTarget = null, LandPurchaseFinished? landPurchase = null,
            GameExitTarget? gameExitTarget = null, GameExitFinished? gameExit = null,
            ObjectNameChangeTarget? objectNameTarget = null, ObjectNameChangeFinished? objectName = null, WorldContextSnapshot? objectNameSource = null,
            ZonePaintTarget? zonePaintTarget = null, ZonePaintFinished? zonePaint = null, WorldContextSnapshot? zonePaintSource = null,
            RoadBuildTarget? roadBuildTarget = null, RoadBuildFinished? roadBuild = null, WorldContextSnapshot? roadBuildSource = null,
            BuildingBuildTarget? buildingBuildTarget = null, BuildingBuildFinished? buildingBuild = null, WorldContextSnapshot? buildingBuildSource = null,
            RoadZoningOperationSnapshot? roadZoning = null,
            (WorldContextSnapshot Source, BuildingServicePolicyTarget Target, BuildingServicePolicyFinished? Receipt)? servicePolicy = null,
            (WorldContextSnapshot Source, BuildingServiceDistrictTarget Target, BuildingServiceDistrictFinished? Receipt)? serviceDistrict = null,
            (WorldContextSnapshot Source, TransportLineFareTarget Target, TransportLineFareFinished? Receipt)? lineFare = null,
            (WorldContextSnapshot Source, TransportVehicleSelectionTarget Target, TransportVehicleSelectionFinished? Receipt)? vehicleSelection = null,
            (WorldContextSnapshot Source, TransportLineServiceTarget Target, TransportLineServiceFinished? Receipt)? lineService = null,
            (WorldContextSnapshot Source, TransportLineVehicleCountTarget Target, TransportLineVehicleCountFinished? Receipt)? lineVehicleCount = null,
            (WorldContextSnapshot Source, TransportLineDeleteTarget Target, TransportLineDeleteFinished? Receipt)? lineDelete = null,
            (WorldContextSnapshot Source, TransportLineColorTarget Target, TransportLineColorFinished? Receipt)? lineColor = null,
            (WorldContextSnapshot Source, EconomyTaxTarget Target, EconomyTaxFinished? Receipt)? economyTax = null,
            (WorldContextSnapshot Source, EconomyServiceFeeTarget Target, EconomyServiceFeeFinished? Receipt)? economyServiceFee = null,
            (WorldContextSnapshot Source, EconomyLoanTarget Target, EconomyLoanFinished? Receipt)? economyLoan = null,
            (WorldContextSnapshot Source, EconomyServiceBudgetTarget Target, EconomyServiceBudgetFinished? Receipt)? economyServiceBudget = null,
            (WorldContextSnapshot Source, ModActionTarget Target, ModActionFinished? Receipt)? modAction = null,
            (WorldContextSnapshot Source, CityPolicyTarget Target, CityPolicyFinished? Receipt)? cityPolicy = null)
        { Kind = kind; OperationId = operationId; OriginInstanceId = originInstanceId; State = state; MayHaveApplied = mayHaveApplied;
            Durability = durability; Load = load; IsObservationCurrent = isObservationCurrent; Reason = reason; SaveTarget = saveTarget; Save = save;
            AutosaveTarget = autosaveTarget; Autosave = autosave; OverwriteRecovery = overwriteRecovery;
            SimulationTarget = simulationTarget; Simulation = simulation; AdvanceTarget = advanceTarget; Advance = advance;
            MilestoneTarget = milestoneTarget; Milestone = milestone; DevelopmentTarget = developmentTarget; Development = development;
            LandPurchaseTarget = landPurchaseTarget; LandPurchase = landPurchase; GameExitTarget = gameExitTarget; GameExit = gameExit;
            ObjectNameTarget = objectNameTarget; ObjectName = objectName; ObjectNameSource = objectNameSource;
            ZonePaintTarget = zonePaintTarget; ZonePaint = zonePaint; ZonePaintSource = zonePaintSource;
            RoadBuildTarget = roadBuildTarget; RoadBuild = roadBuild; RoadBuildSource = roadBuildSource;
            BuildingBuildTarget = buildingBuildTarget; BuildingBuild = buildingBuild; BuildingBuildSource = buildingBuildSource;
            RoadZoning = roadZoning; ServicePolicy = servicePolicy; ServiceDistrict = serviceDistrict; LineFare = lineFare;
            VehicleSelection = vehicleSelection; LineService = lineService;
            LineVehicleCount = lineVehicleCount; LineDelete = lineDelete; LineColor = lineColor; EconomyTax = economyTax; EconomyServiceFee = economyServiceFee; EconomyLoan = economyLoan; EconomyServiceBudget = economyServiceBudget; CityPolicy = cityPolicy; ModAction = modAction; }
        public string Kind { get; }
        public string? OperationId { get; }
        public string? OriginInstanceId { get; }
        public string? State { get; }
        public bool MayHaveApplied { get; }
        public string? Durability { get; }
        public PersistedLoadFacts? Load { get; }
        public bool IsObservationCurrent { get; }
        public string? Reason { get; }
        public LocalSaveTarget? SaveTarget { get; }
        public SaveOperationFinished? Save { get; }
        public SaveOverwriteRecovery? OverwriteRecovery { get; }
        public AutosaveSettingsChangeTarget? AutosaveTarget { get; }
        public AutosaveSettingsFinished? Autosave { get; }
        public SimulationSpeedTarget? SimulationTarget { get; }
        public SimulationSpeedFinished? Simulation { get; }
        public SimulationAdvanceTarget? AdvanceTarget { get; }
        public SimulationAdvanceFinished? Advance { get; }
        public MilestoneCloseTarget? MilestoneTarget { get; }
        public MilestoneCloseFinished? Milestone { get; }
        public DevelopmentUnlockTarget? DevelopmentTarget { get; }
        public DevelopmentUnlockFinished? Development { get; }
        public LandPurchaseTarget? LandPurchaseTarget { get; }
        public LandPurchaseFinished? LandPurchase { get; }
        public GameExitTarget? GameExitTarget { get; }
        public GameExitFinished? GameExit { get; }
        public ObjectNameChangeTarget? ObjectNameTarget { get; }
        public ObjectNameChangeFinished? ObjectName { get; }
        public WorldContextSnapshot? ObjectNameSource { get; }
        public ZonePaintTarget? ZonePaintTarget { get; }
        public ZonePaintFinished? ZonePaint { get; }
        public WorldContextSnapshot? ZonePaintSource { get; }
        public RoadBuildTarget? RoadBuildTarget { get; }
        public RoadBuildFinished? RoadBuild { get; }
        public WorldContextSnapshot? RoadBuildSource { get; }
        public BuildingBuildTarget? BuildingBuildTarget { get; }
        public BuildingBuildFinished? BuildingBuild { get; }
        public WorldContextSnapshot? BuildingBuildSource { get; }
        public RoadZoningOperationSnapshot? RoadZoning { get; }
        public (WorldContextSnapshot Source, BuildingServicePolicyTarget Target, BuildingServicePolicyFinished? Receipt)? ServicePolicy { get; }
        public (WorldContextSnapshot Source, BuildingServiceDistrictTarget Target, BuildingServiceDistrictFinished? Receipt)? ServiceDistrict { get; }
        public (WorldContextSnapshot Source, TransportLineFareTarget Target, TransportLineFareFinished? Receipt)? LineFare { get; }
        public (WorldContextSnapshot Source, TransportVehicleSelectionTarget Target, TransportVehicleSelectionFinished? Receipt)? VehicleSelection { get; }
        public (WorldContextSnapshot Source, TransportLineServiceTarget Target, TransportLineServiceFinished? Receipt)? LineService { get; }
        public (WorldContextSnapshot Source, TransportLineVehicleCountTarget Target, TransportLineVehicleCountFinished? Receipt)? LineVehicleCount { get; }
        public (WorldContextSnapshot Source, TransportLineColorTarget Target, TransportLineColorFinished? Receipt)? LineColor { get; }
        public (WorldContextSnapshot Source, EconomyTaxTarget Target, EconomyTaxFinished? Receipt)? EconomyTax { get; }
        public (WorldContextSnapshot Source, EconomyServiceFeeTarget Target, EconomyServiceFeeFinished? Receipt)? EconomyServiceFee { get; }
        public (WorldContextSnapshot Source, ModActionTarget Target, ModActionFinished? Receipt)? ModAction { get; }
        public (WorldContextSnapshot Source, CityPolicyTarget Target, CityPolicyFinished? Receipt)? CityPolicy { get; }
        public (WorldContextSnapshot Source, EconomyServiceBudgetTarget Target, EconomyServiceBudgetFinished? Receipt)? EconomyServiceBudget { get; }
        public (WorldContextSnapshot Source, EconomyLoanTarget Target, EconomyLoanFinished? Receipt)? EconomyLoan { get; }
        public (WorldContextSnapshot Source, TransportLineDeleteTarget Target, TransportLineDeleteFinished? Receipt)? LineDelete { get; }
    }
}
