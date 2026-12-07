using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SkylinesLink.Deployment.Generated;
using SkylinesLink.Shared.Processes;
using SkylinesLink.Shared.Tasks;

namespace SkylinesLink.Deployment;

public static partial class HistoryReader
{
    public static NativeHistoryRequestV3 ParseRequestV3(string json)
    {
        try { return FreezeRequestV3(DeploymentContract.ParseNativeHistoryRequestV3(json)); }
        catch (HistoryReadException) { throw; }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidDataException or System.Text.Json.JsonException)
        { throw InvalidRequest(); }
    }

    public static async Task<NativeHistoryCaptureV3> CaptureV3Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var frozen = FreezeRequestV3(request);
        var captured = await CaptureProtectedAsync(frozen.EnvironmentId, frozen.ProfileId, frozen.ExpectedAuthorityEpoch,
            frozen.ExpectedGrantEpoch, frozen.ExpectedProfileInstanceId, 2,
            (_, bytes) => HistoryCheckpointV2.SelectV3(bytes, frozen.EnvironmentId, frozen.Query), cancellation).ConfigureAwait(false);
        var subject = captured.Subject;
        var selected = captured.Selection;
        return new NativeHistoryCaptureV3 { FormatVersion = 3, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            ProfileInstanceId = subject.ProfileInstanceId, AuthorizationRecordRevision = subject.Revision,
            AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            Source = selected.Source, Query = frozen.Query, Result = selected.Result };
    }

    public static async Task<NativeOperationHistoryCaptureV2> CaptureOperationAsync(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var captured = await CaptureOperationV3Async(request, cancellation).ConfigureAwait(false);
        if (captured.AutosaveRecord != null) throw new HistoryReadException(HistoryReadCode.Incompatible);
        return new NativeOperationHistoryCaptureV2 { FormatVersion = 5, EnvironmentId = captured.EnvironmentId,
            ProfileId = captured.ProfileId, AuthorizationRecordRevision = captured.AuthorizationRecordRevision,
            AuthorityEpoch = captured.AuthorityEpoch, GrantEpoch = captured.GrantEpoch, ProfileInstanceId = captured.ProfileInstanceId,
            Selector = captured.Selector, Source = captured.Source, Record = captured.Record, SaveRecord = captured.SaveRecord };
    }

    public static async Task<NativeOperationHistoryCaptureV3> CaptureOperationV3Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var captured = await CaptureOperationV4Async(request, cancellation).ConfigureAwait(false);
        if (captured.SimulationRecord != null) throw new HistoryReadException(HistoryReadCode.Incompatible);
        return new NativeOperationHistoryCaptureV3 { FormatVersion = 6, EnvironmentId = captured.EnvironmentId, ProfileId = captured.ProfileId,
            AuthorizationRecordRevision = captured.AuthorizationRecordRevision, AuthorityEpoch = captured.AuthorityEpoch,
            GrantEpoch = captured.GrantEpoch, ProfileInstanceId = captured.ProfileInstanceId, Selector = captured.Selector,
            Source = captured.Source, Record = captured.Record, SaveRecord = captured.SaveRecord, AutosaveRecord = captured.AutosaveRecord };
    }

    public static async Task<NativeOperationHistoryCaptureV4> CaptureOperationV4Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var captured = await CaptureOperationV5Async(request, cancellation).ConfigureAwait(false);
        if (captured.AdvanceRecord != null) throw new HistoryReadException(HistoryReadCode.Incompatible);
        return new NativeOperationHistoryCaptureV4 { FormatVersion = 7, EnvironmentId = captured.EnvironmentId,
            ProfileId = captured.ProfileId, AuthorizationRecordRevision = captured.AuthorizationRecordRevision,
            AuthorityEpoch = captured.AuthorityEpoch, GrantEpoch = captured.GrantEpoch, ProfileInstanceId = captured.ProfileInstanceId,
            Selector = captured.Selector, Source = captured.Source, Record = captured.Record, SaveRecord = captured.SaveRecord,
            AutosaveRecord = captured.AutosaveRecord, SimulationRecord = captured.SimulationRecord };
    }

    public static async Task<NativeOperationHistoryCaptureV5> CaptureOperationV5Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var captured = await CaptureOperationV6Async(request, cancellation).ConfigureAwait(false);
        if (captured.MilestoneRecord != null) throw new HistoryReadException(HistoryReadCode.Incompatible);
        return new NativeOperationHistoryCaptureV5 { FormatVersion = 8, EnvironmentId = captured.EnvironmentId, ProfileId = captured.ProfileId,
            AuthorizationRecordRevision = captured.AuthorizationRecordRevision, AuthorityEpoch = captured.AuthorityEpoch,
            GrantEpoch = captured.GrantEpoch, ProfileInstanceId = captured.ProfileInstanceId, Selector = captured.Selector,
            Source = captured.Source, Record = captured.Record, SaveRecord = captured.SaveRecord, AutosaveRecord = captured.AutosaveRecord,
            SimulationRecord = captured.SimulationRecord, AdvanceRecord = captured.AdvanceRecord };
    }

    public static async Task<NativeOperationHistoryCaptureV6> CaptureOperationV6Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var captured = await CaptureOperationV7Async(request, cancellation).ConfigureAwait(false);
        if (captured.DevelopmentRecord != null) throw new HistoryReadException(HistoryReadCode.Incompatible);
        return new NativeOperationHistoryCaptureV6 { FormatVersion = 9, EnvironmentId = captured.EnvironmentId, ProfileId = captured.ProfileId,
            AuthorizationRecordRevision = captured.AuthorizationRecordRevision, AuthorityEpoch = captured.AuthorityEpoch, GrantEpoch = captured.GrantEpoch,
            ProfileInstanceId = captured.ProfileInstanceId, Selector = captured.Selector, Source = captured.Source, Record = captured.Record,
            SaveRecord = captured.SaveRecord, AutosaveRecord = captured.AutosaveRecord, SimulationRecord = captured.SimulationRecord,
            AdvanceRecord = captured.AdvanceRecord, MilestoneRecord = captured.MilestoneRecord };
    }

    public static async Task<NativeOperationHistoryCaptureV7> CaptureOperationV7Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var captured = await CaptureOperationV8Async(request, cancellation).ConfigureAwait(false);
        if (captured.LandPurchaseRecord != null) throw new HistoryReadException(HistoryReadCode.Incompatible);
        return new NativeOperationHistoryCaptureV7 { FormatVersion = 10, EnvironmentId = captured.EnvironmentId, ProfileId = captured.ProfileId,
            AuthorizationRecordRevision = captured.AuthorizationRecordRevision, AuthorityEpoch = captured.AuthorityEpoch, GrantEpoch = captured.GrantEpoch,
            ProfileInstanceId = captured.ProfileInstanceId, Selector = captured.Selector, Source = captured.Source, Record = captured.Record,
            SaveRecord = captured.SaveRecord, AutosaveRecord = captured.AutosaveRecord, SimulationRecord = captured.SimulationRecord,
            AdvanceRecord = captured.AdvanceRecord, MilestoneRecord = captured.MilestoneRecord, DevelopmentRecord = captured.DevelopmentRecord };
    }

    public static async Task<NativeOperationHistoryCaptureV8> CaptureOperationV8Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var captured = await CaptureOperationV9Async(request, cancellation).ConfigureAwait(false);
        return new NativeOperationHistoryCaptureV8 { FormatVersion = 11, EnvironmentId = captured.EnvironmentId, ProfileId = captured.ProfileId,
            AuthorizationRecordRevision = captured.AuthorizationRecordRevision, AuthorityEpoch = captured.AuthorityEpoch,
            GrantEpoch = captured.GrantEpoch, ProfileInstanceId = captured.ProfileInstanceId, Selector = captured.Selector,
            Source = captured.Source, Record = captured.Record, SaveRecord = captured.SaveRecord, AutosaveRecord = captured.AutosaveRecord,
            SimulationRecord = captured.SimulationRecord, AdvanceRecord = captured.AdvanceRecord, MilestoneRecord = captured.MilestoneRecord,
            DevelopmentRecord = captured.DevelopmentRecord, LandPurchaseRecord = captured.LandPurchaseRecord };
    }

    public static async Task<NativeOperationHistoryCaptureV9> CaptureOperationV9Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var captured = await CaptureOperationV10Async(request, cancellation).ConfigureAwait(false);
        return new NativeOperationHistoryCaptureV9 { FormatVersion = 12, EnvironmentId = captured.EnvironmentId, ProfileId = captured.ProfileId,
            AuthorizationRecordRevision = captured.AuthorizationRecordRevision, AuthorityEpoch = captured.AuthorityEpoch,
            GrantEpoch = captured.GrantEpoch, ProfileInstanceId = captured.ProfileInstanceId, Selector = captured.Selector,
            Source = captured.Source, Record = captured.Record, SaveRecord = captured.SaveRecord, AutosaveRecord = captured.AutosaveRecord,
            SimulationRecord = captured.SimulationRecord, AdvanceRecord = captured.AdvanceRecord, MilestoneRecord = captured.MilestoneRecord,
            DevelopmentRecord = captured.DevelopmentRecord, LandPurchaseRecord = captured.LandPurchaseRecord, LoadReasonCode = captured.LoadReasonCode };
    }

    private static async Task<(NativeHistoryRequestV3 Request, OperationSelector Selector, Subject Subject, HistoryCheckpointV2.OperationSelection Selection)>
        ReadOperationAsync(NativeHistoryRequestV3 request, CancellationToken cancellation, bool includeZonePaint = false,
            bool includeRoadBuild = false, bool includeBuildingBuild = false, bool includeFixedUpgrade = false,
            bool includeRoadZoning = false, bool includeSignedUpgrade = false, bool includeBuildingServicePolicy = false,
            bool includeBuildingServiceDistrict = false, bool includeLineFare = false, bool includeVehicleSelection = false,
            bool includeLineService = false, bool includeLineVehicleCount = false)
    {
        var frozen = FreezeRequestV3(request);
        if (frozen.Query is not NativeHistoryQueryV3Operation operation) throw InvalidRequest();
        var captured = await CaptureProtectedAsync(frozen.EnvironmentId, frozen.ProfileId, frozen.ExpectedAuthorityEpoch,
            frozen.ExpectedGrantEpoch, frozen.ExpectedProfileInstanceId, null,
            (format, bytes) => SelectOperationCheckpoint(format, bytes, frozen.EnvironmentId, operation.Selector,
                includeZonePaint, includeRoadBuild, includeBuildingBuild, includeFixedUpgrade, includeRoadZoning, includeSignedUpgrade,
                includeBuildingServicePolicy, includeBuildingServiceDistrict, includeLineFare, includeVehicleSelection, includeLineService, includeLineVehicleCount),
            cancellation).ConfigureAwait(false);
        return (frozen, operation.Selector, captured.Subject, captured.Selection);
    }

    public static async Task<NativeOperationHistoryCaptureV10> CaptureOperationV10Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation).ConfigureAwait(false);
        if (selected.ObjectName != null) throw new HistoryReadException(HistoryReadCode.Incompatible);
        return new NativeOperationHistoryCaptureV10 { FormatVersion = 13, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector,
            Source = selected.Source, Record = selected.Record, SaveRecord = selected.Save,
            AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation, AdvanceRecord = selected.Advance,
            MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development,
            LandPurchaseRecord = selected.LandPurchase, LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit };
    }

    public static async Task<NativeOperationHistoryCaptureV11> CaptureOperationV11Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var captured = await CaptureOperationV10Async(request, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV11 { FormatVersion = 14, EnvironmentId = captured.EnvironmentId, ProfileId = captured.ProfileId,
            AuthorizationRecordRevision = captured.AuthorizationRecordRevision, AuthorityEpoch = captured.AuthorityEpoch,
            GrantEpoch = captured.GrantEpoch, ProfileInstanceId = captured.ProfileInstanceId, Selector = captured.Selector,
            Source = captured.Source, Record = captured.Record, SaveRecord = captured.SaveRecord, AutosaveRecord = captured.AutosaveRecord,
            SimulationRecord = captured.SimulationRecord, AdvanceRecord = captured.AdvanceRecord, MilestoneRecord = captured.MilestoneRecord,
            DevelopmentRecord = captured.DevelopmentRecord, LandPurchaseRecord = captured.LandPurchaseRecord, LoadReasonCode = captured.LoadReasonCode,
            GameExitRecord = captured.GameExitRecord, ProcessObservation = ObserveExitProcess(captured.GameExitRecord) };
    }

    public static async Task<NativeOperationHistoryCaptureV12> CaptureOperationV12Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV12 { FormatVersion = 15, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation,
            AdvanceRecord = selected.Advance, MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development,
            LandPurchaseRecord = selected.LandPurchase, LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit,
            ProcessObservation = ObserveExitProcess(selected.GameExit), ObjectNameRecord = selected.ObjectName };
    }

    public static async Task<NativeOperationHistoryCaptureV13> CaptureOperationV13Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV13 { FormatVersion = 16, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation,
            AdvanceRecord = selected.Advance, MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development,
            LandPurchaseRecord = selected.LandPurchase, LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit,
            ProcessObservation = ObserveExitProcess(selected.GameExit), ObjectNameRecord = selected.ObjectName, ZonePaintRecord = selected.ZonePaint };
    }

    public static async Task<NativeOperationHistoryCaptureV14> CaptureOperationV14Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV14 { FormatVersion = 17, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation,
            AdvanceRecord = selected.Advance, MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development,
            LandPurchaseRecord = selected.LandPurchase, LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit,
            ProcessObservation = ObserveExitProcess(selected.GameExit), ObjectNameRecord = selected.ObjectName,
            ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = LegacyRoadBuild(selected.RoadBuild) };
    }

    public static async Task<NativeOperationHistoryCaptureV15> CaptureOperationV15Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV15 { FormatVersion = 18, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation,
            AdvanceRecord = selected.Advance, MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development,
            LandPurchaseRecord = selected.LandPurchase, LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit,
            ProcessObservation = ObserveExitProcess(selected.GameExit), ObjectNameRecord = selected.ObjectName,
            ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = LegacyRoadBuild(selected.RoadBuild), BuildingBuildRecord = selected.BuildingBuild };
    }

    public static async Task<NativeOperationHistoryCaptureV16> CaptureOperationV16Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV16 { FormatVersion = 19, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation,
            AdvanceRecord = selected.Advance, MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development,
            LandPurchaseRecord = selected.LandPurchase, LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit,
            ProcessObservation = ObserveExitProcess(selected.GameExit), ObjectNameRecord = selected.ObjectName,
            ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = selected.RoadBuild, BuildingBuildRecord = selected.BuildingBuild };
    }

    public static async Task<NativeOperationHistoryCaptureV17> CaptureOperationV17Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true, includeFixedUpgrade: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV17 { FormatVersion = 20, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation, AdvanceRecord = selected.Advance,
            MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development, LandPurchaseRecord = selected.LandPurchase,
            LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit, ProcessObservation = ObserveExitProcess(selected.GameExit),
            ObjectNameRecord = selected.ObjectName, ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = selected.RoadBuild,
            BuildingBuildRecord = selected.BuildingBuild, FixedUpgradeRecord = selected.FixedUpgrade };
    }

    public static async Task<NativeOperationHistoryCaptureV18> CaptureOperationV18Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true, includeFixedUpgrade: true, includeRoadZoning: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV18 { FormatVersion = 21, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation, AdvanceRecord = selected.Advance,
            MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development, LandPurchaseRecord = selected.LandPurchase,
            LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit, ProcessObservation = ObserveExitProcess(selected.GameExit),
            ObjectNameRecord = selected.ObjectName, ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = selected.RoadBuild,
            BuildingBuildRecord = selected.BuildingBuild, FixedUpgradeRecord = selected.FixedUpgrade, RoadZoningRecord = LegacyRoadZoning(selected.RoadZoning) };
    }

    public static async Task<NativeOperationHistoryCaptureV19> CaptureOperationV19Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true, includeFixedUpgrade: true, includeRoadZoning: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV19 { FormatVersion = 22, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation, AdvanceRecord = selected.Advance,
            MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development, LandPurchaseRecord = selected.LandPurchase,
            LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit, ProcessObservation = ObserveExitProcess(selected.GameExit),
            ObjectNameRecord = selected.ObjectName, ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = selected.RoadBuild,
            BuildingBuildRecord = selected.BuildingBuild, FixedUpgradeRecord = selected.FixedUpgrade, RoadZoningRecord = selected.RoadZoning };
    }

    public static async Task<NativeOperationHistoryCaptureV20> CaptureOperationV20Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true, includeFixedUpgrade: true, includeRoadZoning: true,
            includeSignedUpgrade: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV20 { FormatVersion = 23, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation, AdvanceRecord = selected.Advance,
            MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development, LandPurchaseRecord = selected.LandPurchase,
            LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit, ProcessObservation = ObserveExitProcess(selected.GameExit),
            ObjectNameRecord = selected.ObjectName, ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = selected.RoadBuild,
            BuildingBuildRecord = selected.BuildingBuild, FixedUpgradeRecord = selected.SignedUpgrade, RoadZoningRecord = selected.RoadZoning };
    }

    public static async Task<NativeOperationHistoryCaptureV21> CaptureOperationV21Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true, includeFixedUpgrade: true, includeRoadZoning: true,
            includeSignedUpgrade: true, includeBuildingServicePolicy: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV21 { FormatVersion = 24, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation, AdvanceRecord = selected.Advance,
            MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development, LandPurchaseRecord = selected.LandPurchase,
            LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit, ProcessObservation = ObserveExitProcess(selected.GameExit),
            ObjectNameRecord = selected.ObjectName, ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = selected.RoadBuild,
            BuildingBuildRecord = selected.BuildingBuild, FixedUpgradeRecord = selected.SignedUpgrade, RoadZoningRecord = selected.RoadZoning,
            BuildingServicePolicyRecord = selected.BuildingServicePolicy };
    }

    public static async Task<NativeOperationHistoryCaptureV22> CaptureOperationV22Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true, includeFixedUpgrade: true, includeRoadZoning: true,
            includeSignedUpgrade: true, includeBuildingServicePolicy: true, includeBuildingServiceDistrict: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV22 { FormatVersion = 25, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation, AdvanceRecord = selected.Advance,
            MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development, LandPurchaseRecord = selected.LandPurchase,
            LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit, ProcessObservation = ObserveExitProcess(selected.GameExit),
            ObjectNameRecord = selected.ObjectName, ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = selected.RoadBuild,
            BuildingBuildRecord = selected.BuildingBuild, FixedUpgradeRecord = selected.SignedUpgrade, RoadZoningRecord = selected.RoadZoning,
            BuildingServicePolicyRecord = selected.BuildingServicePolicy, BuildingServiceDistrictRecord = selected.BuildingServiceDistrict };
    }

    public static async Task<NativeOperationHistoryCaptureV23> CaptureOperationV23Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true, includeFixedUpgrade: true, includeRoadZoning: true,
            includeSignedUpgrade: true, includeBuildingServicePolicy: true, includeBuildingServiceDistrict: true,
            includeLineFare: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV23 { FormatVersion = 26, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation, AdvanceRecord = selected.Advance,
            MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development, LandPurchaseRecord = selected.LandPurchase,
            LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit, ProcessObservation = ObserveExitProcess(selected.GameExit),
            ObjectNameRecord = selected.ObjectName, ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = selected.RoadBuild,
            BuildingBuildRecord = selected.BuildingBuild, FixedUpgradeRecord = selected.SignedUpgrade, RoadZoningRecord = selected.RoadZoning,
            BuildingServicePolicyRecord = selected.BuildingServicePolicy, BuildingServiceDistrictRecord = selected.BuildingServiceDistrict,
            TransportLineFareRecord = selected.LineFare };
    }

    public static async Task<NativeOperationHistoryCaptureV24> CaptureOperationV24Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true, includeFixedUpgrade: true, includeRoadZoning: true,
            includeSignedUpgrade: true, includeBuildingServicePolicy: true, includeBuildingServiceDistrict: true,
            includeLineFare: true, includeVehicleSelection: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV24 { FormatVersion = 27, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation, AdvanceRecord = selected.Advance,
            MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development, LandPurchaseRecord = selected.LandPurchase,
            LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit, ProcessObservation = ObserveExitProcess(selected.GameExit),
            ObjectNameRecord = selected.ObjectName, ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = selected.RoadBuild,
            BuildingBuildRecord = selected.BuildingBuild, FixedUpgradeRecord = selected.SignedUpgrade, RoadZoningRecord = selected.RoadZoning,
            BuildingServicePolicyRecord = selected.BuildingServicePolicy, BuildingServiceDistrictRecord = selected.BuildingServiceDistrict,
            TransportLineFareRecord = selected.LineFare, TransportVehicleSelectionRecord = selected.VehicleSelection };
    }

    public static async Task<NativeOperationHistoryCaptureV25> CaptureOperationV25Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true, includeFixedUpgrade: true, includeRoadZoning: true,
            includeSignedUpgrade: true, includeBuildingServicePolicy: true, includeBuildingServiceDistrict: true,
            includeLineFare: true, includeVehicleSelection: true, includeLineService: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV25 { FormatVersion = 28, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation, AdvanceRecord = selected.Advance,
            MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development, LandPurchaseRecord = selected.LandPurchase,
            LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit, ProcessObservation = ObserveExitProcess(selected.GameExit),
            ObjectNameRecord = selected.ObjectName, ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = selected.RoadBuild,
            BuildingBuildRecord = selected.BuildingBuild, FixedUpgradeRecord = selected.SignedUpgrade, RoadZoningRecord = selected.RoadZoning,
            BuildingServicePolicyRecord = selected.BuildingServicePolicy, BuildingServiceDistrictRecord = selected.BuildingServiceDistrict,
            TransportLineFareRecord = selected.LineFare, TransportVehicleSelectionRecord = selected.VehicleSelection,
            TransportLineServiceRecord = selected.LineService };
    }

    public static async Task<NativeOperationHistoryCaptureV26> CaptureOperationV26Async(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var (frozen, selector, subject, selected) = await ReadOperationAsync(request, cancellation, includeZonePaint: true,
            includeRoadBuild: true, includeBuildingBuild: true, includeFixedUpgrade: true, includeRoadZoning: true,
            includeSignedUpgrade: true, includeBuildingServicePolicy: true, includeBuildingServiceDistrict: true,
            includeLineFare: true, includeVehicleSelection: true, includeLineService: true, includeLineVehicleCount: true).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new NativeOperationHistoryCaptureV26 { FormatVersion = 29, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = selected.Source, Record = selected.Record,
            SaveRecord = selected.Save, AutosaveRecord = selected.Autosave, SimulationRecord = selected.Simulation, AdvanceRecord = selected.Advance,
            MilestoneRecord = selected.Milestone, DevelopmentRecord = selected.Development, LandPurchaseRecord = selected.LandPurchase,
            LoadReasonCode = selected.LoadReasonCode, GameExitRecord = selected.GameExit, ProcessObservation = ObserveExitProcess(selected.GameExit),
            ObjectNameRecord = selected.ObjectName, ZonePaintRecord = selected.ZonePaint, RoadBuildRecord = selected.RoadBuild,
            BuildingBuildRecord = selected.BuildingBuild, FixedUpgradeRecord = selected.SignedUpgrade, RoadZoningRecord = selected.RoadZoning,
            BuildingServicePolicyRecord = selected.BuildingServicePolicy, BuildingServiceDistrictRecord = selected.BuildingServiceDistrict,
            TransportLineFareRecord = selected.LineFare, TransportVehicleSelectionRecord = selected.VehicleSelection,
            TransportLineServiceRecord = selected.LineService, TransportLineVehicleCountRecord = selected.LineVehicleCount };
    }

    private static RoadZoningRecord? LegacyRoadZoning(RoadZoningRecordV2? record)
    {
        if (record == null) return null;
        if (record.Target.ExpectedNetAmount != 0 || record.Receipt.SettledNetAmount.HasValue)
            throw new HistoryReadException(HistoryReadCode.Incompatible);
        return new RoadZoningRecord {
            TerminalSequence = record.TerminalSequence, OperationId = record.OperationId, SubmissionKey = record.SubmissionKey,
            SourceContext = record.SourceContext,
            Target = new RoadZoningCommand { Query = record.Target.Query, CandidateVersion = record.Target.CandidateVersion },
            Receipt = new RoadZoningRecordReceipt {
                SubmissionKnowledge = record.Receipt.SubmissionKnowledge, ReasonCode = record.Receipt.ReasonCode,
                ObservedEnabledSides = record.Receipt.ObservedEnabledSides, CellsVerified = record.Receipt.CellsVerified,
                EntrancesVerified = record.Receipt.EntrancesVerified
            }
        };
    }

    private static RoadBuildRecord? LegacyRoadBuild(RoadBuildRecordV2? record) => record == null ? null : new() {
        TerminalSequence = record.TerminalSequence, OperationId = record.OperationId, SubmissionKey = record.SubmissionKey,
        SourceContext = record.SourceContext, Target = record.Target,
        Receipt = new RoadBuildRecordReceipt { SubmissionKnowledge = record.Receipt.SubmissionKnowledge, ReasonCode = record.Receipt.ReasonCode,
            Charge = record.Receipt.Charge, Edges = record.Receipt.Edges.ConvertAll(edge => new RoadBuildRecordReceiptEdgesItem {
                Index = edge.Index, Version = edge.Version }), },
    };

    private static GameExitProcessObservation? ObserveExitProcess(GameExitRecord? exit)
    {
        if (exit?.NativeHost is not { } host || exit.Receipt.SubmissionKnowledge == "notSubmitted") return null;
        // The validated checkpoint supplies the exact committed identity. Observe
        // outside the history lease and release the read-only handle in this call.
        long created = long.Parse(host.CreationTime, NumberStyles.None, CultureInfo.InvariantCulture);
        using var observation = WindowsProcessObservation.Open(checked((int)host.ProcessId), created, out bool originalGone);
        if (observation == null) return new GameExitProcessObservation { State = originalGone ? "gone" : "unknown" };
        var result = observation.ReadExit();
        return new GameExitProcessObservation
        {
            State = result.Exited switch { true => "exited", false => "alive", _ => "unknown" },
            ExitCode = result.ExitCode
        };
    }

    private static HistoryCheckpointV2.OperationSelection SelectOperationCheckpoint(
        int format, byte[] bytes, string environment, OperationSelector selector,
        bool includeZonePaint = false, bool includeRoadBuild = false, bool includeBuildingBuild = false, bool includeFixedUpgrade = false,
        bool includeRoadZoning = false, bool includeSignedUpgrade = false, bool includeBuildingServicePolicy = false,
        bool includeBuildingServiceDistrict = false, bool includeLineFare = false, bool includeVehicleSelection = false,
        bool includeLineService = false, bool includeLineVehicleCount = false)
    {
        if (format == 1)
        {
            var legacy = HistoryCheckpoint.Select(bytes, environment, selector);
            return new HistoryCheckpointV2.OperationSelection(new OperationHistorySourceLegacy { Kind = "legacy", Checkpoint = legacy.Source }) {
                Record = legacy.Record };
        }
        var selection = HistoryCheckpointV2.SelectOperationHistory(bytes, environment, selector, includeSignedUpgrade);
        if (!includeZonePaint && selection.ZonePaint != null || !includeRoadBuild && selection.RoadBuild != null ||
            !includeBuildingBuild && selection.BuildingBuild != null || !includeFixedUpgrade && selection.FixedUpgrade != null ||
            !includeRoadZoning && selection.RoadZoning != null || !includeBuildingServicePolicy && selection.BuildingServicePolicy != null ||
            !includeBuildingServiceDistrict && selection.BuildingServiceDistrict != null || !includeLineFare && selection.LineFare != null ||
            !includeVehicleSelection && selection.VehicleSelection != null || !includeLineService && selection.LineService != null ||
            !includeLineVehicleCount && selection.LineVehicleCount != null)
            throw new HistoryReadException(HistoryReadCode.Incompatible);
        return selection;
    }

    private static NativeHistoryRequestV3 FreezeRequestV3(NativeHistoryRequestV3 request)
    {
        if (request is null) throw InvalidRequest();
        try
        {
            string environment = request.EnvironmentId, profile = request.ProfileId;
            long? authority = request.ExpectedAuthorityEpoch, grant = request.ExpectedGrantEpoch;
            string? instance = request.ExpectedProfileInstanceId;
            ValidateMixedIdentity(environment, profile, authority, grant, instance);
            if (request.FormatVersion != 3) throw InvalidRequest();
            return new NativeHistoryRequestV3 { FormatVersion = 3, EnvironmentId = environment, ProfileId = profile,
                ExpectedAuthorityEpoch = authority, ExpectedGrantEpoch = grant, ExpectedProfileInstanceId = instance,
                Query = FreezeQueryV3(request.Query) };
        }
        catch (HistoryReadException) { throw; }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or NullReferenceException)
        { throw InvalidRequest(); }
    }

    private static NativeHistoryQueryV3 FreezeQueryV3(NativeHistoryQueryV3 query)
    {
        switch (query)
        {
            case NativeHistoryQueryV3Tasks tasks when tasks.Kind == "tasks":
                return new NativeHistoryQueryV3Tasks { Kind = "tasks" };
            case NativeHistoryQueryV3TaskStopDecision stopped when stopped.Kind == "taskStopDecision":
                string id = stopped.TaskId;
                long expected = stopped.ExpectedControlVersion;
                if (!TaskJournalRules.IsTextValid(id, 128) || expected < 1 || expected > TaskJournalRules.MaximumCounter) throw InvalidRequest();
                return new NativeHistoryQueryV3TaskStopDecision { Kind = "taskStopDecision", TaskId = id, ExpectedControlVersion = expected };
            default:
                // Preserve the immutable four-query validator. Never widen its
                // union, or silently reinterpret a new selector as an old one.
                return FromV2Query(FreezeQuery(ToV2Query(query)));
        }
    }

    internal static NativeHistoryQuery ToV2Query(NativeHistoryQueryV3 query) => query switch
    {
        NativeHistoryQueryV3Operation value => new NativeHistoryQueryOperation { Kind = value.Kind, Selector = value.Selector },
        NativeHistoryQueryV3Task value => new NativeHistoryQueryTask { Kind = value.Kind, TaskId = value.TaskId },
        NativeHistoryQueryV3TaskDecision value => new NativeHistoryQueryTaskDecision { Kind = value.Kind, SubmissionKey = value.SubmissionKey },
        NativeHistoryQueryV3TaskGoal value => new NativeHistoryQueryTaskGoal { Kind = value.Kind, TaskId = value.TaskId,
            GoalRevision = value.GoalRevision, Section = value.Section, Offset = value.Offset, Limit = value.Limit },
        _ => throw InvalidRequest()
    };

    private static NativeHistoryQueryV3 FromV2Query(NativeHistoryQuery query) => query switch
    {
        NativeHistoryQueryOperation value => new NativeHistoryQueryV3Operation { Kind = value.Kind, Selector = value.Selector },
        NativeHistoryQueryTask value => new NativeHistoryQueryV3Task { Kind = value.Kind, TaskId = value.TaskId },
        NativeHistoryQueryTaskDecision value => new NativeHistoryQueryV3TaskDecision { Kind = value.Kind, SubmissionKey = value.SubmissionKey },
        NativeHistoryQueryTaskGoal value => new NativeHistoryQueryV3TaskGoal { Kind = value.Kind, TaskId = value.TaskId,
            GoalRevision = value.GoalRevision, Section = value.Section, Offset = value.Offset, Limit = value.Limit },
        _ => throw InvalidRequest()
    };
}
