using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;
using SkylinesLink.Infrastructure.Connection;
using SkylinesLink.Infrastructure.Installation;
using SkylinesLink.Mod.Connection;
using SkylinesLink.Mod.Runtime;
using SkylinesLink.Shared.Processes;

namespace SkylinesLink.RuntimeProbe
{
    internal static class InstalledGameConnectionTests
    {
        private const string Profile = "probe";
        private static int checks;
        private static void Check(bool condition, string message) { Program.Assert(condition, message); checks++; }

        internal static async Task<int> RunAsync()
        {
            checks = 0;
            await TrustedStartupAndExplicitConfiguration();
            await ExistingStorageStartupStatus();
            await ReadLaunchReceiptBeforeAuthorityActivation();
            await BusyRetryAndStopDrain();
            return checks;
        }

        private static async Task TrustedStartupAndExplicitConfiguration()
        {
            Program.Stage = "installed connection uses the bound cohort and explicit authorization only";
            using (var fixture = new InstalledCoreBindingTests.Fixture())
            {
                InstalledGameConnection? root = null;
                try
                {
                    var wrong = fixture.Components.ToArray();
                    var first = wrong[0];
                    wrong[0] = new LoadedManagedComponent(first.Name, Guid.NewGuid(), first.AssemblyVersion, first.InformationalVersion);
                    root = new InstalledGameConnection(fixture.EnvironmentId, wrong, Profile);
                    Check(!await root.StartAsync() && root.Read().FailureCode == "INITIALIZATION_FAILED" &&
                        !Directory.Exists(Connection(fixture)), "a mismatched loaded cohort cannot initialize connection storage");
                    Check(await root.CloseAsync(), "a rejected cohort has no remaining connection lifetime");
                    fixture.CheckReleased();

                    root = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components);
                    Check(!await root.StartAsync() && root.Read().FailureCode == "CONFIGURATION_REQUIRED" &&
                        !Directory.Exists(Connection(fixture)),
                        "ordinary startup reports first configuration without creating private storage");
                    Check(await root.CloseAsync() && root.Read().FailureCode == "CONFIGURATION_REQUIRED",
                        "a fully released startup keeps the first-use decision available to the settings and Launcher queue");
                    fixture.CheckReleased();

                    root = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components, Profile,
                        AuthorizationState.LocalControl, firstUseOnly: true);
                    long generation = root.Context.EnterLoading();
                    Check(root.Context.ObserveReady(generation), "native loaded scope may arrive before explicit connection setup");
                    Check(await root.StartAsync() && root.Read().Phase == GameConnectionPhase.Active,
                        "explicit profile setup activates the actually bound installed Core");
                    var discovery = ContractCodec.DecodeEnvironmentDiscovery(JObject.Parse(File.ReadAllText(Path.Combine(Connection(fixture), "discovery.json"))));
                    var original = ReadAuthorization(fixture);
                    var profile = original.Profiles.Single();
                    Check(root.ProductVersion == InstalledCoreBindingTests.Fixture.Release && discovery.ProductVersion == root.ProductVersion &&
                        discovery.CoreManifestSha256 == fixture.ManifestHash && discovery.InstanceId == root.Context.Read().InstanceId &&
                        profile.ProfileId == Profile && profile.ScopeMask == (long)(GrantScope.Read | GrantScope.Write | GrantScope.Control),
                        "published discovery and explicit permissions come from the verified Core and requested setup");
                    byte[] authorization = File.ReadAllBytes(Path.Combine(Connection(fixture), "authorization.json"));
                    byte[] published = File.ReadAllBytes(Path.Combine(Connection(fixture), "discovery.json"));
                    await root.ConfigureAsync(Profile, AuthorizationState.LocalControl);
                    var unchanged = ReadAuthorization(fixture);
                    Check(unchanged.AuthorityEpoch == original.AuthorityEpoch && unchanged.RecordRevision == original.RecordRevision &&
                        unchanged.Profiles.Single().InternalToken == profile.InternalToken && authorization.SequenceEqual(File.ReadAllBytes(Path.Combine(Connection(fixture), "authorization.json"))) &&
                        published.SequenceEqual(File.ReadAllBytes(Path.Combine(Connection(fixture), "discovery.json"))),
                        "equal active configuration keeps the actual authority, token and published connection unchanged");
                    Check(profile.ExternalHttpToken == null, "the initial stdio profile has no HTTP credential");
                    await root.ConfigureAsync(Profile, null, localHttp: true);
                    var httpConfiguration = ReadAuthorization(fixture);
                    var httpToken = httpConfiguration.Profiles.Single().ExternalHttpToken!;
                    Check(httpToken != null && httpToken != profile.InternalToken &&
                        httpConfiguration.Profiles.Single().InternalToken == profile.InternalToken &&
                        httpConfiguration.Profiles.Single().ScopeMask == (long)AuthorizationState.LocalControl,
                        "explicit HTTP configuration enables a separate credential under the active authority");
                    await root.ConfigureAsync(Profile, null, localHttp: true);
                    Check(ReadAuthorization(fixture).RecordRevision == httpConfiguration.RecordRevision,
                        "equal active HTTP configuration does not rotate the credential");
                    await root.ConfigureAsync(Profile, null, localHttp: false);
                    var disabled = ReadAuthorization(fixture).Profiles.Single();
                    Check(disabled.ExternalHttpToken == null && disabled.InternalToken == profile.InternalToken,
                        "explicitly disabling HTTP leaves stdio credentials intact");
                    await root.ConfigureAsync(Profile, null, localHttp: true);
                    var enabledAgain = ReadAuthorization(fixture).Profiles.Single().ExternalHttpToken!;
                    Check(enabledAgain != null && enabledAgain != httpToken, "enabling HTTP again creates a new credential");
                    Check(await root.CloseAsync(), "configured installed connection closes completely");
                    fixture.CheckReleased();

                    var beforeRetry = ReadAuthorization(fixture);
                    root = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components, Profile, GrantScope.Read, firstUseOnly: true);
                    Check(!await root.StartAsync() && await root.CloseAsync() &&
                        ReadAuthorization(fixture).RecordRevision == beforeRetry.RecordRevision,
                        "first-use retry cannot change an existing profile or advance its authority");
                    fixture.CheckReleased();

                    var boundary = new PrivateConnectionStorage(Connection(fixture));
                    httpToken = enabledAgain;
                    root = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components);
                    Check(await root.StartAsync(), "an existing transport configuration opens without a settings rewrite");
                    var beforeScopeChange = ReadAuthorization(fixture);
                    await root.ConfigureAsync(Profile, GrantScope.Read);
                    var afterScopeChange = ReadAuthorization(fixture);
                    Check(afterScopeChange.AuthorityEpoch == beforeScopeChange.AuthorityEpoch &&
                        afterScopeChange.Profiles.Single().ScopeMask == (long)GrantScope.Read &&
                        afterScopeChange.Profiles.Single().InternalToken == profile.InternalToken &&
                        afterScopeChange.Profiles.Single().ExternalHttpToken == httpToken,
                        "applying city permissions preserves the existing HTTP transport credential it did not edit");
                    Check(await root.CloseAsync(), "the scoped configuration closes before independent explicit revocation");
                    using (var lease = new EnvironmentLeaseProvider(boundary).TryAcquireAuthority() ?? throw new InvalidOperationException("Revocation lease unavailable."))
                    {
                        var store = new AtomicAuthorizationStore(boundary, lease, fixture.EnvironmentId);
                        var authority = new GrantAuthority(store.Load(), store);
                        try { await authority.UpdateAsync(Profile, GrantScope.None, profile.InternalToken, httpToken); }
                        finally { await authority.StopAsync(); }
                    }
                    root = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components);
                    Check(await root.StartAsync(), "ordinary restart opens already configured storage without initial profile setup");
                    await root.ConfigureAsync(Profile, null, localHttp: true);
                    var restarted = ReadAuthorization(fixture);
                    Check(restarted.AuthorityEpoch == original.AuthorityEpoch + 2 && restarted.Profiles.Single().ScopeMask == 0 &&
                        restarted.Profiles.Single().ProfileInstanceId == profile.ProfileInstanceId && restarted.Profiles.Single().InternalToken == profile.InternalToken &&
                        restarted.Profiles.Single().ExternalHttpToken == httpToken,
                        "ordinary restart and a transport-only edit never reauthorize a revoked profile");
                    await root.ConfigureAsync(Profile, GrantScope.None);
                    Check(ReadAuthorization(fixture).Profiles.Single().ExternalHttpToken == null,
                        "the running configuration path clears even a lingering disabled HTTP credential");
                    await root.ConfigureAsync(Profile, GrantScope.Read);
                    var granted = ReadAuthorization(fixture).Profiles.Single();
                    Check(granted.ScopeMask == 1 && granted.ExternalHttpToken == null && granted.InternalToken != profile.InternalToken,
                        "explicit read access after revocation issues a new credential without HTTP");
                    Check(await root.CloseAsync(), "the fixture releases the writer before filling the remaining profile slots");
                    using (var lease = new EnvironmentLeaseProvider(boundary).TryAcquireAuthority() ?? throw new InvalidOperationException("Fixture lease unavailable."))
                    {
                        var store = new AtomicAuthorizationStore(boundary, lease, fixture.EnvironmentId);
                        var current = store.Load();
                        long next = current.RecordRevision + 1;
                        var extra = Enumerable.Range(1, AuthorizationState.MaximumProfiles - 1)
                            .Select(i => new AuthorizationProfile("extra" + i, next, GrantScope.Read, HandshakeProof.RandomHex(), null));
                        store.Save(current.RecordRevision, new AuthorizationState(fixture.EnvironmentId, next, current.AuthorityEpoch, current.Profiles.Concat(extra)));
                    }
                    root = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components);
                    Check(await root.StartAsync(), "a full profile directory is a valid active connection");
                    var full = ReadAuthorization(fixture);
                    try
                    {
                        await root.ConfigureAsync("overflow", GrantScope.Read);
                        throw new InvalidOperationException("An excess profile was accepted.");
                    }
                    catch (ProfileLimitException) { }
                    Check(root.Read().Phase == GameConnectionPhase.Active && ReadAuthorization(fixture).RecordRevision == full.RecordRevision,
                        "refusing an excess profile keeps the active authority and authorization intact");
                    await root.ConfigureAsync(Profile, AuthorizationState.LocalControl);
                    Check(root.ReadProfileAccess(Profile)?.Scope == AuthorizationState.LocalControl,
                        "a full directory still permits changes to the existing profile");
                }
                finally
                {
                    if (root != null) Check(await root.CloseAsync(), "installed startup fixture releases its actual lifetime");
                    RemoveConnection(fixture);
                }
            }
        }

        private static async Task ExistingStorageStartupStatus()
        {
            Program.Stage = "first connection configuration distinguishes existing unreadable data";
            foreach (string state in new[] { "missing", "malformed", "baseline", "unsafe-access" })
            using (var fixture = new InstalledCoreBindingTests.Fixture())
            {
                var boundary = new PrivateConnectionStorage(Connection(fixture));
                string path = Path.Combine(boundary.DirectoryPath, "authorization.json");
                if (state == "malformed")
                {
                    using var file = boundary.CreatePrivateFile(path);
                    file.WriteByte(0xff);
                    boundary.FlushToDisk(file);
                }
                else if (state is "baseline" or "unsafe-access")
                {
                    using var lease = new EnvironmentLeaseProvider(boundary).TryAcquireAuthority()
                        ?? throw new InvalidOperationException("Baseline lease is unavailable.");
                    new AtomicAuthorizationStore(boundary, lease, fixture.EnvironmentId).InitializeEmpty();
                }
                string? access = null;
                if (state == "unsafe-access")
                {
                    var security = File.GetAccessControl(path, AccessControlSections.Access);
                    security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                        FileSystemRights.Read, AccessControlType.Allow));
                    File.SetAccessControl(path, security);
                    access = File.GetAccessControl(path, AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
                }
                byte[]? before = File.Exists(path) ? File.ReadAllBytes(path) : null;
                var connection = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components, access == null ? null : Profile);
                try
                {
                    string expected = state switch
                    {
                        "baseline" => "CONFIGURATION_REQUIRED",
                        "unsafe-access" => "INITIALIZATION_ACCESS_DENIED",
                        _ => "INITIALIZATION_FAILED"
                    };
                    Check(!await connection.StartAsync() && connection.Read().FailureCode == expected,
                        state + " maps to its actual setup or existing-data condition");
                    Check((before == null ? !File.Exists(path) : before.SequenceEqual(File.ReadAllBytes(path))) &&
                        !File.Exists(Path.Combine(boundary.DirectoryPath, "discovery.json")),
                        state + " preserves the canonical authorization and publishes no connection");
                    if (access != null)
                        Check(access == File.GetAccessControl(path, AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access),
                            "startup never rewrites the unexpected access rule");
                }
                finally
                {
                    Check(await connection.CloseAsync(), "failed connection startup releases the fixture");
                    RemoveConnection(fixture);
                }
            }
        }

        private static async Task ReadLaunchReceiptBeforeAuthorityActivation()
        {
            Program.Stage = "installed process adopts only its pre-activation launch receipt";
            Guid requestId = Guid.NewGuid();
            string marker = GameLaunchReceipt.ArgumentPrefix + requestId.ToString("N");
            Check(GameLaunchReceipt.ReadRequestArgument(new[] { "game.exe", marker }) == requestId,
                "the exact per-process launch marker supplies the receipt identity");
            foreach (string[] arguments in new[]
            {
                new[] { "game.exe" }, new[] { marker }, new[] { "game.exe", marker, marker },
                new[] { "game.exe", marker, marker.ToUpperInvariant() },
                new[] { "game.exe", GameLaunchReceipt.ArgumentPrefix + Guid.Empty.ToString("N") },
                new[] { "game.exe", marker + "0" }
            })
                Check(GameLaunchReceipt.ReadRequestArgument(arguments) == Guid.Empty,
                    "absent, duplicate or invalid launch markers cannot select a receipt");

            using var fixture = new InstalledCoreBindingTests.Fixture();
            InstalledGameConnection? root = null;
            try
            {
                root = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components, Profile, AuthorizationState.LocalControl);
                Check(await root.StartAsync() && await root.CloseAsync(), "launch receipt fixture establishes the existing Control grant");
                var boundary = new PrivateConnectionStorage(Connection(fixture));
                int processId = new ProcessNativeHostIdentity().Current.ProcessId;
                using var process = WindowsProcessObservation.OpenCandidate(processId) ??
                    throw new IOException("Current process creation handle unavailable.");

                async Task StartWithReceipt(string scenario, bool launch)
                {
                    var before = ReadAuthorization(fixture);
                    var subject = before.Profiles.Single();
                    Guid id = Guid.NewGuid();
                    var mode = scenario switch
                    {
                        "hiddenOnly" => GameLaunchMode.HideWindow,
                        "lowPowerOnly" => GameLaunchMode.LowPower,
                        "plain" => GameLaunchMode.None,
                        _ => GameLaunchMode.HideWindow | GameLaunchMode.LowPower
                    };
                    var path = Path.Combine(boundary.DirectoryPath, GameLaunchReceipt.FileName(id));
                    using (var file = boundary.CreatePrivateFile(path))
                    {
                        GameLaunchReceipt.WriteIntent(file, Hex(scenario == "wrongCore" ? new string('0', 64) : fixture.ManifestHash),
                            Hex(scenario == "wrongProfile" ? Guid.NewGuid().ToString("N") : subject.ProfileInstanceId),
                            scenario == "oldAuthority" ? before.AuthorityEpoch - 1 : before.AuthorityEpoch,
                            scenario == "oldGrant" ? subject.GrantEpoch + 1 : subject.GrantEpoch, mode);
                        if (scenario != "intentOnly")
                        {
                            GameLaunchReceipt.WritePrepared(file, (uint)processId + (scenario == "wrongProcess" ? 1u : 0u),
                                process.CreationTime + (scenario == "wrongCreation" ? 1 : 0));
                            if (scenario == "notStarted") GameLaunchReceipt.WriteNotStarted(file);
                            else if (scenario != "prepared") GameLaunchReceipt.WriteReleased(file);
                        }
                        if (scenario == "trailing") file.WriteByte(0);
                        if (scenario == "unknownMode") { file.Position = 68; file.WriteByte(4); }
                        boundary.FlushToDisk(file);
                    }
                    if (scenario is "legacy1" or "legacy2" or "legacy3")
                    {
                        byte[] current = File.ReadAllBytes(path);
                        current[3] = (byte)scenario[6];
                        byte[] retired = scenario switch
                        {
                            "legacy1" => current.Take(68).Concat(current.Skip(69).Take(12)).ToArray(),
                            "legacy2" => current.Take(81).ToArray(),
                            _ => current
                        };
                        File.WriteAllBytes(path, retired);
                    }
                    byte[] receipt = File.ReadAllBytes(path);
                    root = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components, launchRequest: launch ? id : Guid.Empty);
                    using (var writer = scenario == "valid" ? new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read) : null)
                        Check(await root.StartAsync(), scenario + " leaves ordinary connection startup available");
                    bool accepted = scenario is "valid" or "prepared" or "hiddenOnly" or "lowPowerOnly" or "plain";
                    var verified = root.Launch;
                    Check((accepted ? verified?.RequestId == id && verified?.Mode == mode : verified == null) &&
                        receipt.SequenceEqual(File.ReadAllBytes(path)), scenario + " preserves the verified launch identity and mode");
                    Check(ReadAuthorization(fixture).AuthorityEpoch == before.AuthorityEpoch + 1,
                        scenario + " advances authority after verifying the prior grant");
                    if (scenario == "valid")
                    {
                        Check(await root.CloseAsync(), "the first matching launch lifetime releases its authority");
                        root = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components, launchRequest: id);
                        Check(await root.StartAsync() && root.Launch == null,
                            "the same process and receipt cannot take ownership after the authority has rolled forward");
                        await root.ConfigureAsync(Profile, GrantScope.Read);
                    }
                    Check(await root.CloseAsync(), scenario + " releases the installed lifetime");
                }

                await StartWithReceipt("ordinary", false);
                foreach (string outcome in new[] { "wrongCore", "wrongProfile", "oldAuthority", "oldGrant", "wrongProcess", "wrongCreation",
                    "intentOnly", "trailing", "unknownMode", "plain", "hiddenOnly", "lowPowerOnly", "legacy1", "legacy2", "legacy3",
                    "prepared", "notStarted", "valid", "readOnly" })
                    await StartWithReceipt(outcome, true);
            }
            finally
            {
                if (root != null) Check(await root.CloseAsync(), "receipt fixture releases its actual lifetime");
                RemoveConnection(fixture);
            }
        }

        private static byte[] Hex(string value)
        {
            var bytes = new byte[value.Length / 2];
            for (int index = 0; index < bytes.Length; index++)
                bytes[index] = Convert.ToByte(value.Substring(index * 2, 2), 16);
            return bytes;
        }

        private static async Task BusyRetryAndStopDrain()
        {
            Program.Stage = "installed busy attempt releases pins and stop joins claimed module work";
            using (var fixture = new InstalledCoreBindingTests.Fixture())
            {
                InstalledGameConnection? root = null;
                try
                {
                    root = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components, Profile);
                    Check(await root.StartAsync() && await root.CloseAsync(), "busy retry fixture first establishes ordinary configured storage");
                    root = new InstalledGameConnection(fixture.EnvironmentId, fixture.Components);
                    long generation = root.Context.EnterLoading(); root.Context.ObserveReady(generation);
                    var ready = root.Context.Read();
                    var boundary = new PrivateConnectionStorage(Connection(fixture));
                    using (var lease = new EnvironmentLeaseProvider(boundary).TryAcquireAuthority() ?? throw new InvalidOperationException("Busy fixture lease unavailable."))
                    {
                        Check(!await root.StartAsync() && root.Read().FailureCode == "ENVIRONMENT_BUSY" && !root.Context.IsStopped &&
                            ReferenceEquals(ready, root.Context.Read()), "a busy attempt preserves the same root and native loaded scope for retry");
                        fixture.CheckReleased();
                        Check(true, "a rejected authority attempt has actually released every Core cohort file pin");
                    }
                    Check(await root.StartAsync() && root.Read().Phase == GameConnectionPhase.Active && ReferenceEquals(ready, root.Context.Read()),
                        "the same installed root activates after the real conflicting authority lease is released");
                    using (var capture = root.Modules.Capture(ReadAuthorization(fixture).Profiles.Single().ProfileInstanceId))
                    {
                        Check(root.Modules.TryClaim(out var work), "the installed root owns an actual claimed module capture");
                        Task<bool> close = root.CloseAsync();
                        try
                        {
                            Check(root.Context.IsStopped && !root.Context.ObserveReady(generation) && !root.Context.ObserveCityIdentity(generation, "late-city") &&
                                !root.Modules.WhenIdle.IsCompleted && !close.IsCompleted,
                                "stop rejects late native context observations and cannot complete while claimed module work remains");
                            bool pinned = false;
                            try { using (File.Open(fixture.ActivationPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
                            catch (IOException) { pinned = true; }
                            Check(pinned, "Core activation stays pinned until the installed module producer has really ended");
                        }
                        finally { root.Modules.Fail(work!, "CAPTURE_FAILED"); }
                        await Program.MustComplete(close);
                        Check(await close && root.Modules.WhenIdle.IsCompleted && root.Read().FullyReleased,
                            "closing joins actual module termination and then releases the connection authority and Core pins");
                    }
                    fixture.CheckReleased();
                }
                finally
                {
                    if (root != null) Check(await root.CloseAsync(), "installed busy fixture releases its actual lifetime");
                    RemoveConnection(fixture);
                }
            }
        }

        private static string Connection(InstalledCoreBindingTests.Fixture fixture) => Path.Combine(Path.GetDirectoryName(fixture.ActivationPath)!, "connection");
        private static AuthorizationSnapshotV2 ReadAuthorization(InstalledCoreBindingTests.Fixture fixture) =>
            ContractCodec.DecodeAuthorizationSnapshotV2(ContractCatalog.ParseAndValidate(SchemaIds.AuthorizationSnapshotV2,
                File.ReadAllText(Path.Combine(Connection(fixture), "authorization.json"))));

        internal static void RemoveConnection(InstalledCoreBindingTests.Fixture fixture)
        {
            string connection = Connection(fixture), root = Path.GetDirectoryName(connection)!;
            if (Path.GetFileName(root) != fixture.EnvironmentId || File.ReadAllText(Path.Combine(root, ".owned-probe")) != fixture.EnvironmentId)
                throw new IOException("Connection fixture cleanup identity mismatch.");
            if (!Directory.Exists(connection)) return;
            if ((File.GetAttributes(connection) & FileAttributes.ReparsePoint) != 0 || Directory.GetDirectories(connection).Length != 0)
                throw new IOException("Connection fixture cleanup refuses links or unexpected directories.");
            foreach (string file in Directory.GetFiles(connection))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("Connection fixture cleanup refuses links.");
                File.Delete(file);
            }
            Directory.Delete(connection);
        }
    }
}
