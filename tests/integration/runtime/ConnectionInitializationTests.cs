using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Contracts;
using SkylinesLink.Infrastructure.Connection;
using SkylinesLink.Infrastructure.Operations;
using SkylinesLink.Mod.Connection;
using SkylinesLink.Shared.Installation;

namespace SkylinesLink.RuntimeProbe
{
    internal static partial class RuntimeSelfTests
    {
        private static async Task CheckConnectionInitializationAsync()
        {
            await CheckLocalAccessPipeAsync();
            await CheckPreparedLocalAccessAsync(GrantScope.Read);
            await CheckPreparedLocalAccessAsync(GrantScope.Read | GrantScope.Write | GrantScope.Control);
            await CheckBaselineContinuationAsync();
            await CheckBaselineJournalConflictsAsync();
            await CheckBaselineForwardRecoveryAsync();
            await CheckMixedOwnerContinuationAsync();
            await CheckActivatedJournalLossAsync();
            await CheckProfileConfigurationRecoveryAsync();
            await CheckEnsureProfileTransitionsAsync();
        }

        internal static async Task<int> RunConnectionInitializationAsync()
        {
            int before = checks;
            await CheckConnectionInitializationAsync();
            return checks - before;
        }

        private static async Task CheckLocalAccessPipeAsync()
        {
            Program.Stage = "the configuration listener rejects other programs and incomplete input";
            using var process = Process.GetCurrentProcess();
            string environment = "probe-" + Guid.NewGuid().ToString("N");
            string name = LocalAccessProtocol.PipeName(environment, process.Id);
            int changes = 0;
            var server = new LocalAccessServer(environment, process.MainModule.FileName, _ => new MemoryStream(),
                (action, profile, token) => { changes++; return Task.FromResult(AccessResult.Applied); }, null);
            try
            {
                var request = LocalAccessProtocol.Encode(AccessAction.Control, "local");
                using (var partial = new NamedPipeClientStream(".", name, PipeDirection.InOut))
                {
                    partial.Connect(5000);
                    partial.Write(request, 0, request.Length - 1);
                }
                using (var corrupt = new NamedPipeClientStream(".", name, PipeDirection.InOut))
                {
                    corrupt.Connect(5000);
                    request[2] = 0xff;
                    corrupt.Write(request, 0, request.Length);
                }
                using var stalled = new NamedPipeClientStream(".", name, PipeDirection.InOut);
                stalled.Connect(5000);
                stalled.WriteByte(1);
                server.RequestStop();
                await Program.MustComplete(server.Completion);
                Check(changes == 0, "partial, malformed and interrupted requests never reach the configuration owner");
            }
            finally { server.RequestStop(); await Program.MustComplete(server.Completion); }
            server = new LocalAccessServer(environment, process.MainModule.FileName + ".other", _ => new MemoryStream(),
                (action, profile, token) => { changes++; return Task.FromResult(AccessResult.Applied); }, null);
            try
            {
                using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(5000);
                var reply = new byte[1];
                var read = client.ReadAsync(reply, 0, 1);
                await Program.MustComplete(read);
                Check(read.Result == 1 && reply[0] == (byte)AccessResult.Denied && changes == 0,
                    "an untrusted program in the same Windows session is refused before submitting anything");
            }
            finally { server.RequestStop(); await Program.MustComplete(server.Completion); }
        }

        internal static async Task<int> ServeAccessProbeAsync(string environment, string launcher)
        {
            if (!environment.StartsWith("probe-", StringComparison.Ordinal)) return 2;
            using var fixture = new Fixture();
            var owner = await CreateStorageOwner(fixture, true) ?? throw new InvalidOperationException();
            var server = new LocalAccessServer(environment, launcher, _ => new MemoryStream(), async (action, profile, cancellation) =>
            {
                if (action == AccessAction.Reconnect) return AccessResult.Busy;
                if (action == AccessAction.Read)
                    await owner.Authority.EnsureProfileAsync(profile, GrantScope.Read, null, HandshakeProof.RandomHex);
                else if (action == AccessAction.Revoke) await owner.Authority.RevokeAsync(profile);
                else return AccessResult.Denied;
                return AccessResult.Applied;
            }, message => Console.Error.WriteLine(message));
            try
            {
                Console.WriteLine("ready");
                if (Console.ReadLine() != "stop") return 2;
                return owner.Authority.State.Profiles.Count == 1 && owner.Authority.State.Find("local")?.Scope == GrantScope.None ? 0 : 1;
            }
            finally
            {
                server.RequestStop();
                await Program.MustComplete(server.Completion);
                await owner.CloseAsync();
            }
        }

        private static async Task CheckPreparedLocalAccessAsync(GrantScope scope)
        {
            Program.Stage = "first local " + scope + " initializes the existing authority";
            using var fixture = new Fixture();
            var boundary = new PrivateConnectionStorage(fixture.Connection);
            var profile = new AuthorizationProfile(Profile, Guid.NewGuid().ToString("N"), 1,
                scope, HandshakeProof.RandomHex(), null);
            var authorization = new AuthorizationSnapshotV2 {
                FormatVersion = 2, ProductId = "skylineslink", EnvironmentId = "probe", RecordRevision = 1, AuthorityEpoch = 1,
                Profiles = new() { new() { ProfileId = profile.ProfileId, ProfileInstanceId = profile.ProfileInstanceId,
                    GrantEpoch = profile.GrantEpoch, ScopeMask = (long)profile.Scope, InternalToken = profile.InternalToken,
                    ExternalHttpToken = null } },
            };
            using (var lease = new EnvironmentLeaseProvider(boundary).TryAcquireAuthority() ??
                throw new InvalidOperationException("Initial access lease missing."))
            {
                var store = new AtomicAuthorizationStore(boundary, lease, "probe");
                using (var file = boundary.CreatePrivateFile(store.AuthorizationPath))
                using (var writer = new StreamWriter(file))
                {
                    writer.Write(ContractCodec.EncodeAuthorizationSnapshotV2(authorization).ToString(Newtonsoft.Json.Formatting.None));
                    writer.Flush();
                    boundary.FlushToDisk(file);
                }
                Check(store.Load().IsPreparedLocalAccess && !File.Exists(Path.Combine(fixture.Connection, "operations.journal")),
                    "the exact owner-prepared record exists before journal initialization");
            }

            await RejectAsync<InvalidOperationException>(() => CreateStorageOwner(fixture, true, firstUseOnly: true),
                "a racing first-use request cannot replace a prepared grant or initialize its journal");
            Check(!File.Exists(Path.Combine(fixture.Connection, "operations.journal")), "rejected first use leaves storage untouched");
            var owner = await CreateStorageOwner(fixture, false) ?? throw new InvalidOperationException("Initial access owner missing.");
            try
            {
                var state = owner.Authority.State;
                var observed = state.Find(Profile);
                Check(state.RecordRevision == 2 && state.AuthorityEpoch == 2 && !state.IsPreparedLocalAccess &&
                    observed?.Scope == profile.Scope && observed.ProfileInstanceId == profile.ProfileInstanceId &&
                    observed.InternalToken == profile.InternalToken && owner.Operations.IsRecoveryReady,
                    "the first normal startup seeds the same journal and preserves the exact chosen grant");
                var subject = owner.Authority.Read(Profile)!;
                Check(owner.Authority.Allows(subject, GrantScope.Read) &&
                    owner.Authority.Allows(subject, GrantScope.Control) == scope.HasFlag(GrantScope.Control) &&
                    owner.Authority.Allows(subject, GrantScope.Write) == scope.HasFlag(GrantScope.Write),
                    "a first read grant cannot control or change the city");
                await owner.ActivateAsync();
                Check(await owner.History.InitialAttempt, "the first owner can publish normal history");
            }
            finally { await owner.CloseAsync(); }

            var reopened = await CreateStorageOwner(fixture, false) ?? throw new InvalidOperationException("Reopened access owner missing.");
            try
            {
                Check(reopened.Authority.State.AuthorityEpoch == 3 && reopened.Authority.Read(Profile)?.ProfileInstanceId == profile.ProfileInstanceId &&
                    reopened.Operations.IsRecoveryReady, "reopen advances the authority without reissuing the original grant");
            }
            finally { await reopened.CloseAsync(); }
            if (scope == GrantScope.Read)
            {
                string journal = Path.Combine(fixture.Connection, "operations.journal");
                File.Delete(journal);
                var damaged = await CreateStorageOwner(fixture, false) ?? throw new InvalidOperationException("Recovery owner missing.");
                try
                {
                    Check(!damaged.Operations.IsRecoveryReady && !File.Exists(journal),
                        "matching authority and record counters after activation cannot seed another journal");
                }
                finally { await damaged.CloseAsync(); }
            }
        }

        private static Task<ConnectionAuthorityOwner?> CreateStorageOwner(Fixture fixture, bool initialize,
            Func<IAuthorizationStore, IAuthorizationStore>? persistencePort = null, bool firstUseOnly = false) =>
            ConnectionAuthorityOwner.CreateAsync(fixture.Connection, "probe", Core, Program.ProductVersion, Program.Limits(),
                new WorldContextTracker(Guid.NewGuid().ToString("N")), (operations, context, version) => new SnapshotCapabilityDispatcher(context, version, operations),
                initialize, persistencePort: persistencePort, firstUseOnly: firstUseOnly);

        private static async Task SeedBaselineAsync(Fixture fixture, string journalState)
        {
            var boundary = new PrivateConnectionStorage(fixture.Connection);
            using (var lease = new EnvironmentLeaseProvider(boundary).TryAcquireAuthority() ?? throw new InvalidOperationException("Baseline lease missing."))
            {
                new AtomicAuthorizationStore(boundary, lease, "probe").InitializeEmpty();
                if (journalState == "missing") return;
                var sealFailure = journalState == "forward" ? new BaselineSealAcknowledgementLoss() : null;
                var journal = new OperationJournal(boundary, lease, "probe", true, sealFailure);
                try
                {
                    if (journalState == "business" || journalState == "retained" || journalState == "forward")
                    {
                        var source = new WorldContextTracker(Guid.NewGuid().ToString("N")).Read();
                        var target = new LoadTarget("probe", "baseline-conflict", "v1");
                        var intent = new OperationIntent("baseline-business", source.InstanceId, new SubmissionKey("baseline-key", "request"),
                            OperationCommandHash.Compute(source, target), Profile, 1, 1, source, target);
                        using (var reservation = journal.TryReserveOperation() ?? throw new InvalidOperationException("Baseline operation credit missing."))
                        {
                            await reservation.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal);
                            await reservation.AppendAsync(new OperationFinished(intent.OperationId, "cancelled", false, SubmissionKnowledge.NotSubmitted,
                                "SYNTHETIC_BASELINE", new PersistedLoadFacts(NativeLoadTaskState.NotStarted, null, LoadTargetMatch.Unknown,
                                    false, false, LoadObservationEnd.OwnerStopped, null)), JournalSlot.Terminal);
                        }
                        if (journalState == "retained" || journalState == "forward")
                        {
                            var prefix = journal.CaptureConfirmedPrefix() ?? throw new InvalidOperationException("Baseline prefix missing.");
                            sealFailure?.Arm();
                            var rotation = journal.TryStartRotation(new JournalRotationPlan(((StoreOpened)prefix.Records[0].Entry).StoreId,
                                prefix.ThroughSequence, Array.Empty<string>())) ?? throw new InvalidOperationException("Baseline rotation missing.");
                            if (sealFailure != null)
                                await RejectAsync<JournalPersistenceException>(() => Program.MustComplete(rotation.Completion),
                                    "the baseline fixture loses acknowledgement after its actual fourth maintenance Flush seals the source");
                            else
                            {
                                await Program.MustComplete(rotation.Completion);
                                var result = await rotation.Completion;
                                Check(result.Outcome == JournalRotationOutcome.Installed && result.RetentionApplied && result.Prefix.Records.Count == 1,
                                    "the contradictory baseline fixture has actually retired its business chain into a one-header retained journal");
                            }
                        }
                    }
                }
                finally { await journal.StopAsync(); }
                if (journalState == "corrupt") File.WriteAllBytes(Path.Combine(fixture.Connection, "operations.journal"), new byte[] { 1, 2, 3 });
                if (journalState == "unknown-format" || journalState == "legacy-empty")
                {
                    using (var file = new FileStream(Path.Combine(fixture.Connection, "operations.journal"), FileMode.Open, FileAccess.Write, FileShare.None))
                    { file.Position = 4; file.WriteByte(journalState == "legacy-empty" ? (byte)1 : (byte)0xff); file.Flush(true); }
                }
            }
        }

        private static async Task CheckBaselineContinuationAsync()
        {
            Program.Stage = "explicit unactivated baseline continuation";
            foreach (string journalState in new[] { "missing", "empty", "legacy-empty" })
            using (var fixture = new Fixture())
            {
                await SeedBaselineAsync(fixture, journalState);
                string authorization = Path.Combine(fixture.Connection, "authorization.json"), journal = Path.Combine(fixture.Connection, "operations.journal");
                byte[] originalAuthorization = File.ReadAllBytes(authorization);
                byte[]? originalJournal = File.Exists(journal) ? File.ReadAllBytes(journal) : null;
                string[] files = Directory.GetFiles(fixture.Connection).OrderBy(path => path, StringComparer.Ordinal).ToArray();
                await RejectAsync<InvalidOperationException>(async () =>
                {
                    var unexpected = await CreateStorageOwner(fixture, false);
                    if (unexpected != null) await unexpected.CloseAsync();
                }, "an unactivated baseline does not resume without an explicit initialization request");
                Check(originalAuthorization.SequenceEqual(File.ReadAllBytes(authorization)) &&
                    files.SequenceEqual(Directory.GetFiles(fixture.Connection).OrderBy(path => path, StringComparer.Ordinal)) &&
                    (originalJournal == null ? !File.Exists(journal) : originalJournal.SequenceEqual(File.ReadAllBytes(journal))),
                    "refusing implicit baseline initialization leaves authorization, journal and file set unchanged");
                if (journalState == "legacy-empty")
                {
                    await RejectAsync<InvalidDataException>(async () =>
                    {
                        var unexpected = await CreateStorageOwner(fixture, true);
                        if (unexpected != null) await unexpected.CloseAsync();
                    }, "the active owner rejects the retired layout without a compatibility writer");
                    Check(originalAuthorization.SequenceEqual(File.ReadAllBytes(authorization)) &&
                        originalJournal!.SequenceEqual(File.ReadAllBytes(journal)) &&
                        files.SequenceEqual(Directory.GetFiles(fixture.Connection).OrderBy(path => path, StringComparer.Ordinal)),
                        "explicit initialization preserves the existing development records on incompatible storage");
                    continue;
                }
                var owner = await CreateStorageOwner(fixture, true) ?? throw new InvalidOperationException("Explicit baseline owner missing.");
                try
                {
                    Check(owner.Authority.State.RecordRevision == 2 && owner.Authority.State.AuthorityEpoch == 1 &&
                        owner.Authority.State.Profiles.Count == 0 && owner.Authority.Read(Profile) == null && owner.Operations.IsRecoveryReady,
                        "explicit baseline completion establishes a healthy journal before active storage and creates no profile");
                    await owner.ActivateAsync();
                    Check(await owner.History.InitialAttempt && owner.History.Current!.Source.FormatVersion == 2,
                        "normal owner always publishes the current checkpoint format");
                }
                finally { await owner.CloseAsync(); }
                Check(File.Exists(journal) && (originalJournal == null || originalJournal.SequenceEqual(File.ReadAllBytes(journal))),
                    "explicit initialization creates only the missing journal and preserves an existing complete empty business journal");
            }
            using (var fixture = new Fixture())
            {
                _ = new PrivateConnectionStorage(fixture.Connection);
                await RejectAsync<InvalidOperationException>(async () =>
                {
                    var unexpected = await CreateStorageOwner(fixture, true);
                    if (unexpected != null) await unexpected.CloseAsync();
                }, "an existing private directory without authorization is not a fresh baseline");
                Check(!File.Exists(Path.Combine(fixture.Connection, "authorization.json")) && !File.Exists(Path.Combine(fixture.Connection, "operations.journal")),
                    "explicit initialization does not fill missing authorization in an existing directory");
            }
        }

        private static async Task CheckBaselineJournalConflictsAsync()
        {
            Program.Stage = "unactivated authorization cannot conceal business history";
            using (var fixture = new Fixture())
            {
                await SeedBaselineAsync(fixture, "missing");
                string history = Path.Combine(fixture.Connection, "operations.history");
                // An elevated runner's default owner can differ from the connection owner.
                var storage = new PrivateConnectionStorage(fixture.Connection);
                byte[] checkpoint = System.Text.Encoding.UTF8.GetBytes("prior checkpoint");
                using (var file = storage.CreatePrivateFile(history))
                    file.Write(checkpoint, 0, checkpoint.Length);
                await RejectAsync<InvalidDataException>(() => CreateStorageOwner(fixture, true),
                    "a preexisting checkpoint contradicts an unactivated baseline even when the journal is missing");
                Check(checkpoint.SequenceEqual(File.ReadAllBytes(history)) && !File.Exists(Path.Combine(fixture.Connection, "operations.journal")),
                    "a conflicting checkpoint is preserved without initializing a journal");
            }
            foreach (string journalState in new[] { "business", "retained", "corrupt", "unknown-format" })
            using (var fixture = new Fixture())
            {
                await SeedBaselineAsync(fixture, journalState);
                string authorization = Path.Combine(fixture.Connection, "authorization.json"), journal = Path.Combine(fixture.Connection, "operations.journal");
                byte[] originalAuthorization = File.ReadAllBytes(authorization), originalJournal = File.ReadAllBytes(journal);
                await RejectAsync<InvalidDataException>(async () =>
                {
                    var unexpected = await CreateStorageOwner(fixture, true);
                    if (unexpected != null) await unexpected.CloseAsync();
                }, "business, retention coverage or corruption contradicts an unactivated empty authorization baseline");
                Check(originalAuthorization.SequenceEqual(File.ReadAllBytes(authorization)) && originalJournal.SequenceEqual(File.ReadAllBytes(journal)) &&
                    !File.Exists(Path.Combine(fixture.Connection, "discovery.json")),
                    "baseline contradiction preserves the exact canonical authorization and journal without publishing a connection");
            }
        }

        private static async Task CheckMixedOwnerContinuationAsync()
        {
            Program.Stage = "normal mixed owner persists and reopens actual Task and operation facts";
            using (var fixture = new Fixture())
            {
                var owner = await CreateStorageOwner(fixture, true) ?? throw new InvalidOperationException("Mixed owner missing.");
                string taskId, operationId, profileInstance;
                SubmissionKey creationKey, stopKey, operationKey;
                try
                {
                    await owner.Authority.UpdateAsync(Profile, GrantScope.Read | GrantScope.Control, fixture.Token, null);
                    await owner.ActivateAsync();
                    var subject = owner.Authority.Read(Profile)!;
                    profileInstance = subject.ProfileInstanceId;
                    Check(owner.Context.ObserveReady(owner.Context.EnterLoading(), "city-a") && owner.Operations.LookupTasks(subject).Count == 0,
                        "fresh normal mixed connection has verified empty task coverage");
                    string contextId = owner.Operations.IssueWriteContext(subject);
                    var goal = new TaskStatedGoal("Retained task", "Fixture goal", Array.Empty<string>(), Array.Empty<string>());
                    creationKey = new SubmissionKey(contextId, "new-task");
                    var created = await owner.Operations.CreateTaskAsync(creationKey, goal, subject);
                    taskId = created.Receipt!.TaskId;
                    operationKey = new SubmissionKey(contextId, "ordinary-load");
                    operationId = (await owner.Operations.SubmitAsync(operationKey, new LoadTarget("probe", "unstarted", null), subject)).OperationId!;
                    var stopped = await owner.Operations.StopTaskAsync(taskId, 1, subject);
                    stopKey = stopped.Receipt!.Decision.Key;
                    Check(stopped.Kind == "found" && owner.Operations.LookupTasks(subject).Single().IsStopped,
                        "normal connection writes both task decisions and the ordinary operation through the same authority");
                }
                finally { await owner.CloseAsync(); }

                string path = Path.Combine(fixture.Connection, "operations.journal");
                byte[] before = File.ReadAllBytes(path);
                var reopened = await CreateStorageOwner(fixture, false) ?? throw new InvalidOperationException("Reopened owner missing.");
                try
                {
                    await reopened.ActivateAsync();
                    Check(await reopened.History.InitialAttempt, "normal reopen publishes its confirmed mixed prefix");
                    var subject = reopened.Authority.Read(Profile)!;
                    var found = reopened.Operations.LookupTaskStopDecision(taskId, 1, subject).Receipt!;
                    var creation = reopened.Operations.LookupTaskCreation(creationKey, subject);
                    var load = reopened.Operations.Lookup(operationKey, subject);
                    var historicalLoad = reopened.Operations.ReadHistory(operationKey, subject);
                    var historicalStop = reopened.Operations.ReadTaskStopHistory(taskId, 1, subject);
                    Check(reopened.Operations.LookupTasks(subject).Single().Owner!.ProfileInstanceId == profileInstance &&
                        creation.Kind == "found" && creation.Receipt?.TaskId == taskId &&
                        found.Decision.Key.Equals(stopKey) && historicalStop.Record?.Entry is TaskStopped historical && historical.Decision.Key.Equals(stopKey) &&
                        load.OperationId == operationId && load.State == "cancelled" && !load.MayHaveApplied &&
                        historicalLoad.Source.FormatVersion == 2 && historicalLoad.Record!.OperationId == operationId,
                        "normal reopen retains original task owner, Stop key and both live and historic operation facts");
                }
                finally { await reopened.CloseAsync(); }
                Check(before.SequenceEqual(File.ReadAllBytes(path)), "normal reopen preserves the journal bytes of a complete retained state");

                before[15] ^= 1;
                File.WriteAllBytes(path, before);
                var damaged = await CreateStorageOwner(fixture, false) ?? throw new InvalidOperationException("Damaged owner missing.");
                try
                {
                    await damaged.ActivateAsync();
                    var subject = damaged.Authority.Read(Profile)!;
                    bool listUnavailable = false;
                    try { damaged.Operations.LookupTasks(subject); }
                    catch (OperationRejectedException error) { listUnavailable = error.Code == "JOURNAL_UNAVAILABLE"; }
                    Check(listUnavailable && damaged.Operations.LookupTaskStopDecision(taskId, 1, subject).Reason == "JOURNAL_UNAVAILABLE" &&
                        damaged.Operations.Lookup(operationId, subject).Kind == "unavailable",
                        "damaged mixed root does not turn missing task or operation data into healthy coverage");
                }
                finally { await damaged.CloseAsync(); }
                Check(before.SequenceEqual(File.ReadAllBytes(path)), "damaged mixed root is preserved without fallback, repair or reinitialization");
            }
        }

        private static async Task CheckBaselineForwardRecoveryAsync()
        {
            Program.Stage = "sealed baseline recovery precedes initialization eligibility";
            using (var fixture = new Fixture())
            {
                await SeedBaselineAsync(fixture, "forward");
                string authorization = Path.Combine(fixture.Connection, "authorization.json"), journalPath = Path.Combine(fixture.Connection, "operations.journal");
                byte[] originalAuthorization = File.ReadAllBytes(authorization), sealedJournal = File.ReadAllBytes(journalPath);
                string successor;
                using (var file = new FileStream(journalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var selected = JournalBankReader.Read(file, "probe");
                    Check(selected.Kind == JournalBankSelectionKind.ForwardPrepared && selected.Current.Seal != null &&
                        selected.Current.Records.Count == 3 && selected.Candidate!.Activation == null && selected.Candidate.Records.Count == 1,
                        "the fixture leaves the real accepted and cancelled-false chain sealed beside its unactivated one-header retained successor");
                    successor = selected.Candidate!.Descriptor.StoreId;
                }
                await RejectAsync<InvalidDataException>(async () =>
                {
                    var unexpected = await CreateStorageOwner(fixture, true);
                    if (unexpected != null) await unexpected.CloseAsync();
                }, "normal sealed-successor recovery does not authorize initialization of a retained baseline");
                Check(originalAuthorization.SequenceEqual(File.ReadAllBytes(authorization)) &&
                    !File.Exists(Path.Combine(fixture.Connection, "discovery.json")) && !sealedJournal.SequenceEqual(File.ReadAllBytes(journalPath)),
                    "refused initialization preserves authorization and publishes no connection while normal recovery activates the sealed successor");
                var boundary = new PrivateConnectionStorage(fixture.Connection);
                using (var lease = new EnvironmentLeaseProvider(boundary).TryAcquireAuthority() ?? throw new InvalidOperationException("Refused baseline retained its lease."))
                {
                    var state = new AtomicAuthorizationStore(boundary, lease, "probe").Load();
                    Check(state.RecordRevision == 1 && state.AuthorityEpoch == 0 && state.Profiles.Count == 0,
                        "the released real lease exposes the original unactivated authorization with no granted profile");
                    using (var file = new FileStream(journalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        var selected = JournalBankReader.Read(file, "probe");
                        Check(selected.Kind == JournalBankSelectionKind.Active && selected.Current.Descriptor.StoreId == successor,
                            "the refused factory has already completed the existing sealed successor rather than leaving recovery to the next reader");
                    }
                    var journal = new OperationJournal(boundary, lease, "probe", false);
                    try
                    {
                        var prefix = journal.CaptureConfirmedPrefix();
                        Check(journal.IsHealthy && journal.Recovery.Complete && journal.Recovery.DurableConfirmed && journal.Recovery.RetentionApplied &&
                            prefix != null && prefix.Records.Count == 1 && prefix.Records[0].Sequence == 1 &&
                            prefix.Records[0].Entry is StoreOpened opened && opened.StoreId == successor,
                            "a fresh normal reader confirms retained coverage and only the successor StoreOpened without inventing a new empty journal");
                    }
                    finally { await journal.StopAsync(); }
                }
            }
        }

        private sealed class BaselineSealAcknowledgementLoss : IJournalDurability
        {
            private int calls, failAt;
            internal void Arm() => Volatile.Write(ref failAt, Volatile.Read(ref calls) + 3);
            public void Flush(FileStream file)
            {
                int call = Interlocked.Increment(ref calls);
                file.Flush(true);
                if (call == Volatile.Read(ref failAt)) throw new IOException("Synthetic lost acknowledgement after actual source seal Flush.");
            }
        }

        private static async Task CheckActivatedJournalLossAsync()
        {
            Program.Stage = "activated storage never replaces lost business facts with an empty journal";
            foreach (bool missing in new[] { true, false })
            using (var fixture = new Fixture())
            {
                var original = await CreateStorageOwner(fixture, true) ?? throw new InvalidOperationException("Activated fixture owner missing.");
                string incarnation;
                try
                {
                    await original.Authority.EnsureProfileAsync(Profile, GrantScope.Read | GrantScope.Control, false, HandshakeProof.RandomHex);
                    incarnation = original.Authority.State.Find(Profile)!.ProfileInstanceId;
                    await original.ActivateAsync();
                }
                finally { await original.CloseAsync(); }
                string journal = Path.Combine(fixture.Connection, "operations.journal");
                byte[] corruption = new byte[] { 4, 5, 6 };
                if (missing) File.Delete(journal); else File.WriteAllBytes(journal, corruption);
                var owner = await CreateStorageOwner(fixture, true) ?? throw new InvalidOperationException("Read-only recovery owner missing.");
                try
                {
                    await owner.ActivateAsync();
                    var subject = owner.Authority.Read(Profile)!;
                    var context = new SnapshotCapabilityDispatcher(owner.Context, Program.ProductVersion, owner.Operations).Execute("system.context", "6", new JObject(), subject);
                    Check(owner.Authority.Allows(subject, GrantScope.Read | GrantScope.Control) && owner.Authority.State.Find(Profile)!.ProfileInstanceId == incarnation &&
                        (string?)context["gameState"] == "menu" && owner.Operations.Lookup("not-covered", subject).Kind == "unavailable",
                        "current context and stored authorization remain readable while missing journal coverage stays explicitly unavailable");
                    bool refused = false;
                    try { owner.Operations.IssueWriteContext(subject); }
                    catch (OperationRejectedException error) { refused = error.Code == "JOURNAL_UNAVAILABLE"; }
                    Check(refused, "an activated store with missing or damaged journal cannot issue a new write context");
                }
                finally { await owner.CloseAsync(); }
                Check(missing ? !File.Exists(journal) : corruption.SequenceEqual(File.ReadAllBytes(journal)),
                    "even explicit initialization cannot repair an already activated missing or damaged journal into empty business history");
            }
        }

        private static async Task CheckProfileConfigurationRecoveryAsync()
        {
            Program.Stage = "first profile write failure and acknowledgement loss recover by canonical facts";
            foreach (bool savedBeforeFailure in new[] { false, true })
            using (var fixture = new Fixture())
            {
                ControlledStore? persistence = null;
                int generated = 0;
                Func<string> credential = () => { generated++; return HandshakeProof.RandomHex(); };
                var failed = await CreateStorageOwner(fixture, true, store => persistence = new ControlledStore(store)
                    { FailBeforeSave = !savedBeforeFailure, FailAfterSave = savedBeforeFailure }) ?? throw new InvalidOperationException("Configuration fixture owner missing.");
                var controlled = persistence ?? throw new InvalidOperationException("Configuration persistence port missing.");
                try
                {
                    await RejectAsync<IOException>(() => failed.Authority.EnsureProfileAsync(Profile, GrantScope.Read | GrantScope.Control, false, credential),
                        "first explicit configuration surfaces a real before-save or post-save acknowledgement failure");
                    Check(failed.Authority.Read(Profile) == null && generated == 1 && controlled.SaveCalls == 1,
                        "failed configuration keeps its target unavailable instead of trusting either possible persistence outcome");
                    await RejectAsync<InvalidOperationException>(() => failed.Authority.EnsureProfileAsync(Profile, GrantScope.Read | GrantScope.Control, false, credential),
                        "a failed writer cannot retry or generate another credential in the same lifetime");
                    var canonical = (JObject)ContractJson.Parse(File.ReadAllText(Path.Combine(fixture.Connection, "authorization.json")));
                    Check(((JArray)canonical["profiles"]!).Count == (savedBeforeFailure ? 1 : 0) && generated == 1 && controlled.SaveCalls == 1,
                        "canonical disk facts distinguish failed-before-write from an actual saved profile whose acknowledgement was lost");
                }
                finally { await failed.CloseAsync(); }
                var recovered = await CreateStorageOwner(fixture, false) ?? throw new InvalidOperationException("Configuration recovery owner missing.");
                try
                {
                    Check((recovered.Authority.Read(Profile) != null) == savedBeforeFailure,
                        "ordinary restart reads the canonical profile and never invents the missing first configuration");
                    await recovered.Authority.EnsureProfileAsync(Profile, GrantScope.Read | GrantScope.Control, false, credential);
                    var configured = recovered.Authority.State.Find(Profile)!;
                    Check(generated == (savedBeforeFailure ? 1 : 2), "explicit retry preserves a saved matching credential and generates only when canonical configuration is missing");
                    await recovered.ActivateAsync();
                    var limits = Program.Limits();
                    using (var client = new NamedPipeClientStream(".", recovered.Discovery.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                    {
                        await client.ConnectAsync(2000);
                        var challenge = await BeginHandshake(client, recovered, limits);
                        Check(HandshakeProof.EqualsProof(challenge.ServerProof, HandshakeProof.Compute(configured.InternalToken, "server", challenge)),
                            "recovered configuration proves possession of the actual canonical token over the real pipe");
                        await FinishHandshake(client, challenge, configured.InternalToken, limits);
                        await Query(client, "configuration-retry-read", limits);
                        var result = await RuntimeSelfTests.ReadValidatedFrame(client, limits, SchemaIds.WireResult, new RegisteredBinding("system.context", "6"));
                        Check((string?)result["result"]?["gameState"] == "menu", "explicit first-configuration retry authenticates and reads through the real connection");
                    }
                    var subject = recovered.Authority.Read(Profile)!;
                    string context = recovered.Operations.IssueWriteContext(subject);
                    var accepted = await recovered.Operations.SubmitAsync(new SubmissionKey(context, "configuration-retry"), new LoadTarget("probe", "save", "v1"), subject);
                    Check(accepted.Kind == "found" && accepted.Durability == "durable" && accepted.OperationId != null && !accepted.MayHaveApplied,
                        "recovered first configuration can issue and durably admit an operation without invoking native work");
                }
                finally { await recovered.CloseAsync(); }
            }
        }

        private static async Task CheckEnsureProfileTransitionsAsync()
        {
            Program.Stage = "explicit profile configuration is idempotent and ordinary recovery grants nothing";
            using (var fixture = new Fixture())
            {
                int generated = 0;
                Func<string> credential = () => { generated++; return HandshakeProof.RandomHex(); };
                ControlledStore? persistence = null;
                var owner = await CreateStorageOwner(fixture, true, store => persistence = new ControlledStore(store))
                    ?? throw new InvalidOperationException("Ensure fixture owner missing.");
                var controlled = persistence ?? throw new InvalidOperationException("Ensure persistence port missing.");
                try
                {
                    await owner.Authority.EnsureProfileAsync(Profile, GrantScope.Read, false, credential);
                    var configured = owner.Authority.State; var originalProfile = configured.Find(Profile)!;
                    byte[] originalBytes = File.ReadAllBytes(Path.Combine(fixture.Connection, "authorization.json"));
                    await owner.Authority.EnsureProfileAsync(Profile, GrantScope.Read, false, () => throw new InvalidOperationException("Matching configuration must not request credentials."));
                    Check(ReferenceEquals(configured, owner.Authority.State) && generated == 1 && controlled.SaveCalls == 1 &&
                        originalBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.Connection, "authorization.json"))),
                        "matching explicit configuration preserves identity, tokens, epochs and bytes without another credential or Save");
                    await RejectAsync<ArgumentException>(() => owner.Authority.EnsureProfileAsync(Profile, GrantScope.None, false, credential),
                        "Ensure rejects an empty scope rather than turning setup into revocation");
                    Check(ReferenceEquals(configured, owner.Authority.State) && generated == 1 && controlled.SaveCalls == 1,
                        "invalid Ensure scope does not request a credential or persist a change");
                    controlled.Pause = true;
                    Task changingScope = owner.Authority.EnsureProfileAsync(Profile, GrantScope.Read | GrantScope.Control, false, credential);
                    try
                    {
                        await Program.MustComplete(controlled.Entered.Task);
                        await RejectAsync<InvalidOperationException>(() => owner.Authority.EnsureProfileAsync(Profile, GrantScope.Read, false, credential),
                            "a busy writer cannot report matching old configuration as successfully ensured");
                    }
                    finally { controlled.Release.Set(); }
                    await changingScope; controlled.Pause = false;
                    var changed = owner.Authority.State.Find(Profile)!;
                    Check(generated == 1 && changed.Scope == (GrantScope.Read | GrantScope.Control) && changed.GrantEpoch > originalProfile.GrantEpoch &&
                        changed.ProfileInstanceId == originalProfile.ProfileInstanceId && changed.InternalToken == originalProfile.InternalToken,
                        "explicit scope changes advance grant facts while preserving the existing credential and profile incarnation");
                    await owner.Authority.EnsureProfileAsync(Profile, changed.Scope, true, credential);
                    Check(generated == 2 && owner.Authority.State.Find(Profile)!.ExternalHttpToken != null &&
                        owner.Authority.State.Find(Profile)!.InternalToken == originalProfile.InternalToken,
                        "explicit HTTP enablement creates only the missing external credential and preserves the internal token");
                    var enabled = owner.Authority.State.Find(Profile)!;
                    await owner.Authority.EnsureProfileAsync(Profile, GrantScope.Read, true, credential);
                    var http = owner.Authority.State;
                    Check(generated == 2 && http.Find(Profile)!.Scope == GrantScope.Read && http.Find(Profile)!.InternalToken == enabled.InternalToken &&
                        http.Find(Profile)!.ExternalHttpToken == enabled.ExternalHttpToken && http.Find(Profile)!.GrantEpoch > enabled.GrantEpoch,
                        "scope changes with HTTP enabled preserve both existing credentials while advancing the grant");
                    await owner.Authority.EnsureProfileAsync(Profile, GrantScope.Read, true, () => throw new InvalidOperationException("Matching HTTP configuration must not request credentials."));
                    Check(ReferenceEquals(http, owner.Authority.State) && generated == 2 && controlled.SaveCalls == 4,
                        "matching HTTP configuration also preserves the existing grant and credentials");
                    await owner.Authority.EnsureProfileAsync(Profile, GrantScope.Read, false, credential);
                    Check(generated == 2 && owner.Authority.State.Find(Profile)!.ExternalHttpToken == null &&
                        owner.Authority.State.Find(Profile)!.InternalToken == originalProfile.InternalToken,
                        "explicit HTTP disablement clears only the external credential without rotating the internal token");
                    await owner.Authority.RemoveAsync(Profile);
                    Check(owner.Authority.Read(Profile) == null && owner.Authority.State.Find(Profile) == null, "explicit removal deletes the stored profile");
                    await owner.Authority.EnsureProfileAsync(Profile, changed.Scope, false, credential);
                    var recreated = owner.Authority.State.Find(Profile)!;
                    Check(generated == 3 && recreated.ProfileInstanceId != originalProfile.ProfileInstanceId,
                        "only a new explicit configuration after removal creates a new profile incarnation");
                    await owner.Authority.EnsureProfileAsync(Profile, changed.Scope, true, credential);
                    var subject = owner.Authority.Read(Profile)!;
                    await owner.Authority.RevokeAsync(Profile);
                    var revoked = owner.Authority.State;
                    await owner.Authority.RevokeAsync(Profile);
                    await owner.Authority.RevokeAsync("missing");
                    Check(ReferenceEquals(owner.Authority.State, revoked) && revoked.Find(Profile)!.ExternalHttpToken == null &&
                        !owner.Authority.Allows(subject, GrantScope.Read) && revoked.Find("missing") == null,
                        "revocation removes HTTP and invalidates live access with no write for a revoked or missing subject");
                    await owner.CloseAsync();
                    owner = await CreateStorageOwner(fixture, false) ?? throw new InvalidOperationException("Revoked profile recovery owner missing.");
                    var stoppedGrant = owner.Authority.State;
                    await owner.Authority.EnsureProfileAsync(Profile, null, true, credential);
                    Check(ReferenceEquals(stoppedGrant, owner.Authority.State) && generated == 4,
                        "enabling HTTP alone cannot reissue either credential for a revoked profile");
                    Check(owner.Authority.Read(Profile) == null && owner.Authority.State.Find(Profile)!.Scope == GrantScope.None &&
                        owner.Authority.State.Find(Profile)!.ProfileInstanceId == recreated.ProfileInstanceId && generated == 4,
                        "ordinary restart preserves None scope and the actual stored incarnation without regranting");
                    await owner.Authority.EnsureProfileAsync(Profile, GrantScope.Read, null, credential);
                    var restored = owner.Authority.State.Find(Profile)!;
                    Check(restored.InternalToken != recreated.InternalToken && restored.ExternalHttpToken == null &&
                        restored.ProfileInstanceId == recreated.ProfileInstanceId && restored.GrantEpoch > subject.Epoch,
                        "an explicit new grant does not restore either revoked credential");
                    await owner.Authority.RemoveAsync(Profile);
                    await owner.CloseAsync();
                    owner = await CreateStorageOwner(fixture, false) ?? throw new InvalidOperationException("Removed profile recovery owner missing.");
                    Check(owner.Authority.Read(Profile) == null && owner.Authority.State.Find(Profile) == null && generated == 5,
                        "ordinary restart preserves explicit profile removal instead of restoring a default connection");
                }
                finally { await owner.CloseAsync(); }
            }
        }
    }
}
