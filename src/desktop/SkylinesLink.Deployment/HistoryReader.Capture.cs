using System;
using System.Buffers.Binary;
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
    public static NativeHistoryRequestV3 ParseRequest(string json)
    {
        try { return DeploymentContract.ParseNativeHistoryRequestV3(json); }
        catch (HistoryReadException) { throw; }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidDataException or System.Text.Json.JsonException)
        { throw InvalidRequest(); }
    }

    public static async Task<NativeTaskCapture> CaptureTaskAsync(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var frozen = FreezeRequest(request);
        if (frozen.Query is NativeHistoryQueryV3Operation) throw InvalidRequest();
        var captured = await CaptureProtectedAsync(frozen.EnvironmentId, frozen.ProfileId, frozen.ExpectedAuthorityEpoch,
            frozen.ExpectedGrantEpoch, frozen.ExpectedProfileInstanceId, true,
            (_, bytes) => HistoryCheckpointV2.SelectTaskHistory(bytes, frozen.EnvironmentId, frozen.Query), cancellation).ConfigureAwait(false);
        var subject = captured.Subject;
        var selected = captured.Selection;
        return new NativeTaskCapture { FormatVersion = 1, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            ProfileInstanceId = subject.ProfileInstanceId, AuthorizationRecordRevision = subject.Revision,
            AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            Source = selected.Source, Query = frozen.Query, Result = selected.Result };
    }

    public static async Task<NativeOperationCapture> CaptureOperationAsync(NativeHistoryRequestV3 request, CancellationToken cancellation)
    {
        var frozen = FreezeRequest(request);
        if (frozen.Query is not NativeHistoryQueryV3Operation operation) throw InvalidRequest();
        var selector = operation.Selector;
        var captured = await CaptureProtectedAsync(frozen.EnvironmentId, frozen.ProfileId, frozen.ExpectedAuthorityEpoch,
            frozen.ExpectedGrantEpoch, frozen.ExpectedProfileInstanceId, false,
            (format, bytes) => SelectOperationCheckpoint(format, bytes, frozen.EnvironmentId, selector),
            cancellation).ConfigureAwait(false);
        var (subject, (source, lookup)) = captured;
        cancellation.ThrowIfCancellationRequested();
        if (lookup is OperationHistoryLookupGameExitFound exit)
            exit.ProcessObservation = ObserveExitProcess(exit.Record);
        return new NativeOperationCapture {
            FormatVersion = 2, EnvironmentId = frozen.EnvironmentId, ProfileId = frozen.ProfileId,
            AuthorizationRecordRevision = subject.Revision, AuthorityEpoch = subject.AuthorityEpoch, GrantEpoch = subject.GrantEpoch,
            ProfileInstanceId = subject.ProfileInstanceId, Selector = selector, Source = source, Lookup = lookup,
        };
    }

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

    private static (OperationHistorySource Source, OperationHistoryLookup Lookup) SelectOperationCheckpoint(
        int format, byte[] bytes, string environment, OperationSelector selector)
    {
        if (format == 1)
        {
            var legacy = HistoryCheckpoint.Select(bytes, environment, selector);
            return (new OperationHistorySourceLegacy { Kind = "legacy", Checkpoint = legacy.Source }, legacy.Record is { } record
                ? new OperationHistoryLookupFound { Kind = "found", Record = record }
                : new OperationHistoryLookupUnavailable { Kind = "unavailable", Reason = "HISTORY_NOT_COVERED" });
        }
        return HistoryCheckpointV2.SelectOperationHistory(bytes, environment, selector);
    }

    private static NativeHistoryRequestV3 FreezeRequest(NativeHistoryRequestV3 request)
    {
        // Copy the exact subject and selector before the first await.
        if (request is null) throw InvalidRequest();
        try
        {
            string environment = request.EnvironmentId, profile = request.ProfileId;
            long? authority = request.ExpectedAuthorityEpoch, grant = request.ExpectedGrantEpoch;
            string? instance = request.ExpectedProfileInstanceId;
            ValidateRequestIdentity(environment, profile, authority, grant, instance);
            if (request.FormatVersion != 3) throw InvalidRequest();
            return new NativeHistoryRequestV3 { FormatVersion = 3, EnvironmentId = environment, ProfileId = profile,
                ExpectedAuthorityEpoch = authority, ExpectedGrantEpoch = grant, ExpectedProfileInstanceId = instance,
                Query = FreezeQuery(request.Query) };
        }
        catch (HistoryReadException) { throw; }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or NullReferenceException)
        { throw InvalidRequest(); }
    }

    // Lease ownership covers authorization, the complete checkpoint, and the file recheck.
    private static async Task<(Subject Subject, TSelection Selection)> CaptureProtectedAsync<TSelection>(
        string environment, string profile, long? authority, long? grant, string? instance, bool requireTaskCheckpoint,
        Func<int, byte[], TSelection> select, CancellationToken cancellation)
    {
        byte[]? authorizationBytes = null, historyBytes = null;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            using var files = new HistoryFiles(environment);
            _ = files.OpenAuthorityLock();
            cancellation.ThrowIfCancellationRequested();
            authorizationBytes = await ReadLimited(files.OpenAuthorization(), 65536, cancellation).ConfigureAwait(false);
            var subject = ReadSubject(authorizationBytes, environment, profile, authority, grant, instance);
            Array.Clear(authorizationBytes); authorizationBytes = null;
            var checkpoint = await ReadHistoryBytes(files.OpenHistory(), requireTaskCheckpoint, cancellation).ConfigureAwait(false);
            historyBytes = checkpoint.Bytes;
            var selected = select(checkpoint.Format, historyBytes);
            Array.Clear(historyBytes); historyBytes = null;
            cancellation.ThrowIfCancellationRequested();
            files.Recheck();
            cancellation.ThrowIfCancellationRequested();
            return (subject, selected);
        }
        catch (HistoryReadException) { throw; }
        catch (OperationCanceledException) { throw new HistoryReadException(HistoryReadCode.IoFailed); }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        { throw Corrupt(); }
        catch (IOException) { throw new HistoryReadException(HistoryReadCode.IoFailed); }
        finally
        {
            if (authorizationBytes is not null) Array.Clear(authorizationBytes);
            if (historyBytes is not null) Array.Clear(historyBytes);
        }
    }

    private static void ValidateRequestIdentity(string environment, string profile, long? authority, long? grant, string? instance)
    {
        CorePackage.ValidateIdentifier(profile);
        if (CorePackage.NormalizeEnvironment(environment) != environment ||
            authority.HasValue != grant.HasValue || authority.HasValue != (instance is not null) ||
            authority is < 1 or > TaskJournalRules.MaximumCounter || grant is < 1 or > TaskJournalRules.MaximumCounter ||
            instance is not null && !IsLowerHex(instance, 32)) throw InvalidRequest();
    }

    private static NativeHistoryQueryV3 FreezeQuery(NativeHistoryQueryV3 query)
    {
        string Text(string? value)
        { if (!TaskJournalRules.IsTextValid(value, 128)) throw InvalidRequest(); return value!; }
        OperationSubmissionKey Key(OperationSubmissionKey value) => value is null ? throw InvalidRequest() :
            new OperationSubmissionKey { WriteContextId = Text(value.WriteContextId), RequestId = Text(value.RequestId) };
        switch (query)
        {
            case NativeHistoryQueryV3Operation operation when operation.Kind == "operation":
                OperationSelector selector = operation.Selector switch
                {
                    OperationSelectorOperationId value when value.Kind == "operationId" =>
                        new OperationSelectorOperationId { Kind = "operationId", OperationId = Text(value.OperationId) },
                    OperationSelectorSubmissionKey value when value.Kind == "submissionKey" =>
                        new OperationSelectorSubmissionKey { Kind = "submissionKey", SubmissionKey = Key(value.SubmissionKey) },
                    _ => throw InvalidRequest()
                };
                return new NativeHistoryQueryV3Operation { Kind = "operation", Selector = selector };
            case NativeHistoryQueryV3Task task when task.Kind == "task":
                return new NativeHistoryQueryV3Task { Kind = "task", TaskId = Text(task.TaskId) };
            case NativeHistoryQueryV3TaskDecision decision when decision.Kind == "taskDecision":
                return new NativeHistoryQueryV3TaskDecision { Kind = "taskDecision", SubmissionKey = Key(decision.SubmissionKey) };
            case NativeHistoryQueryV3TaskGoal goal when goal.Kind == "taskGoal":
                string id = Text(goal.TaskId), section = goal.Section;
                long revision = goal.GoalRevision, offset = goal.Offset, limit = goal.Limit;
                bool list = section == "constraintsText" || section == "acceptanceText";
                if (!(list || section == "title" || section == "requestText") ||
                    revision < 1 || revision > TaskJournalRules.MaximumCounter || offset < 0 ||
                    offset > (list ? 16 : section == "title" ? 128 : 2048) || limit < 1 || limit > (list ? 4 : 512)) throw InvalidRequest();
                return new NativeHistoryQueryV3TaskGoal { Kind = "taskGoal", TaskId = id, GoalRevision = revision,
                    Section = section, Offset = offset, Limit = limit };
            case NativeHistoryQueryV3Tasks tasks when tasks.Kind == "tasks":
                return new NativeHistoryQueryV3Tasks { Kind = "tasks" };
            case NativeHistoryQueryV3TaskStopDecision stop when stop.Kind == "taskStopDecision":
                string taskId = Text(stop.TaskId);
                long expected = stop.ExpectedControlVersion;
                if (expected < 1 || expected > TaskJournalRules.MaximumCounter) throw InvalidRequest();
                return new NativeHistoryQueryV3TaskStopDecision { Kind = "taskStopDecision", TaskId = taskId, ExpectedControlVersion = expected };
            default: throw InvalidRequest();
        }
    }

    private static async Task<(int Format, byte[] Bytes)> ReadHistoryBytes(FileStream file, bool requireTaskCheckpoint, CancellationToken cancellation)
    {
        if (file.Length < 45 || file.Length > HistoryCheckpointV2.MaximumFileBytes) throw Corrupt();
        var header = new byte[12];
        byte[]? bytes = null;
        try
        {
            await file.ReadExactlyAsync(header.AsMemory(), cancellation).ConfigureAwait(false);
            if (!header.AsSpan(0, 4).SequenceEqual("SLHC"u8) || BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6, 2)) != 0) throw Corrupt();
            int format = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4, 2));
            if (format is < 1 or > HistoryCheckpointV2.MaximumRevision ||
                requireTaskCheckpoint && format == 1)
                throw new HistoryReadException(HistoryReadCode.Incompatible);
            int maximum = format == 1 ? HistoryCheckpoint.MaximumFileBytes : HistoryCheckpointV2.MaximumFileBytes;
            if (file.Length > maximum) throw Corrupt();
            bytes = new byte[checked((int)file.Length)];
            header.CopyTo(bytes, 0);
            await file.ReadExactlyAsync(bytes.AsMemory(header.Length), cancellation).ConfigureAwait(false);
            return (format, bytes);
        }
        catch { if (bytes is not null) Array.Clear(bytes); throw; }
        finally { Array.Clear(header); }
    }
    private static HistoryReadException InvalidRequest() => new(HistoryReadCode.InvalidRequest);
}
