using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SkylinesLink.Deployment;
using SkylinesLink.Launcher;
using SkylinesLink.Shared.Processes;

internal static class GameLaunchAuthorityProbe
{
    private const GameLaunchMode Combined = GameLaunchMode.HideWindow | GameLaunchMode.LowPower;

    internal static int Run(string environment, int? runningFixture = null)
    {
        if (!Regex.IsMatch(environment, "^probe-[a-f0-9]{24}$")) return 2;
        string root = CorePackage.EnvironmentRoot(environment);
        if (File.ReadAllText(Path.Combine(root, ".owned-probe")) != environment) return 2;
        string connection = Path.Combine(root, "connection");
        string authorizationPath = Path.Combine(connection, "authorization.json");
        var authorization = JsonNode.Parse(File.ReadAllText(authorizationPath))!;
        var profile = authorization["profiles"]![0]!;
        string token = (string)profile["internalToken"]!;
        using var package = CorePackage.OpenActive(environment);
        var request = new GameLaunchIdentity(environment, (string)profile["profileId"]!, (string)profile["profileInstanceId"]!,
            (long)authorization["authorityEpoch"]!, (long)profile["grantEpoch"]!, package.ManifestSha256, Guid.NewGuid());
        string Receipt(GameLaunchIdentity identity) => Path.Combine(connection, "game-launch-" + identity.RequestId.ToString("N") + ".receipt");
        int checks = 0;
        void Check(bool value, string name)
        {
            if (!value) throw new InvalidOperationException(name);
            checks++;
        }
        void Reject(GameLaunchIdentity identity, HistoryReadCode code, string suppliedToken)
        {
            try { using var unexpected = GameLaunchAuthority.Claim(package, identity, suppliedToken, Combined); }
            catch (HistoryReadException error) when (error.Code == code)
            {
                Check(!File.Exists(Receipt(identity)), "Rejected authorization created a receipt.");
                return;
            }
            throw new InvalidOperationException("Invalid launch authority was accepted.");
        }
        void RejectReplay(GameLaunchIdentity identity, GameLaunchMode mode = Combined)
        {
            try { using var unexpected = GameLaunchAuthority.Claim(package, identity, token, mode); }
            catch (IOException error) when ((error.HResult & 0xffff) is 80 or 183)
            {
                checks++;
                return;
            }
            throw new InvalidOperationException("A consumed request was claimed again.");
        }

        Reject(request, HistoryReadCode.Unauthorized, token);
        profile["scopeMask"] = 4;
        File.WriteAllText(authorizationPath, authorization.ToJsonString());
        Check(GameLaunchWire.TryReadStartMode(0x01, out var normal) && normal == GameLaunchMode.None &&
            GameLaunchWire.TryReadStartMode(0x11, out var hidden) && hidden == GameLaunchMode.HideWindow &&
            GameLaunchWire.TryReadStartMode(0x21, out var lowPower) && lowPower == GameLaunchMode.LowPower &&
            GameLaunchWire.TryReadStartMode(0x31, out var both) && both == Combined &&
            !GameLaunchWire.TryReadStartMode(0x41, out _) && !GameLaunchWire.TryReadStartMode(0x32, out _),
            "The public choices must survive the private startup header independently.");
        try
        {
            using var unexpected = GameLaunchAuthority.Claim(package, request, token, (GameLaunchMode)4);
            throw new InvalidOperationException("An unsupported mode was accepted.");
        }
        catch (ArgumentOutOfRangeException) { Check(!File.Exists(Receipt(request)), "An unsupported mode created a receipt."); }
        Reject(request, HistoryReadCode.Unauthorized, new string(token[0] == 'a' ? 'b' : 'a', 64));
        Reject(request with { AuthorityEpoch = request.AuthorityEpoch - 1 }, HistoryReadCode.SubjectChanged, token);
        Reject(request with { GrantEpoch = request.GrantEpoch + 1 }, HistoryReadCode.SubjectChanged, token);
        Reject(request with { ProfileInstanceId = Guid.NewGuid().ToString("N") }, HistoryReadCode.SubjectChanged, token);
        try
        {
            using var unexpected = GameLaunchAuthority.Claim(package,
                request with { CoreSha256 = new string('0', 64) }, token, Combined);
            throw new InvalidOperationException("An unrelated Core was accepted.");
        }
        catch (InvalidDataException) { Check(!File.Exists(Receipt(request)), "Wrong Core created a receipt."); }

        string activationPath = Path.Combine(root, "activation.json");
        string active = File.ReadAllText(activationPath);
        File.WriteAllText(activationPath, active.Replace(package.ManifestSha256, new string('0', 64), StringComparison.Ordinal));
        try
        {
            using var unexpected = GameLaunchAuthority.Claim(package, request, token, Combined);
            throw new InvalidOperationException("A stale active Core was accepted.");
        }
        catch (InvalidDataException) { Check(!File.Exists(Receipt(request)), "Changed activation created a receipt."); }
        finally { File.WriteAllText(activationPath, active); }

        using (new FileStream(Path.Combine(connection, "authority.lock"), FileMode.Open, FileAccess.Read, FileShare.None))
            Reject(request, HistoryReadCode.AuthorityBusy, token);
        using (var intent = GameLaunchAuthority.Claim(package, request, token, Combined)) { }
        Check(new FileInfo(Receipt(request)).Length == 69, "Incomplete intent lost its durable marker.");
        using (new FileStream(Path.Combine(connection, "authority.lock"), FileMode.Open, FileAccess.Read, FileShare.None))
            Check(GameLaunchAuthority.ReadReceipt(package, request, token) is { ProcessId: 0 },
                "Receipt lookup depends on an authority lease that the Mod already owns.");
        using (var files = new HistoryFiles(environment))
        {
            var snapshot = files.OpenAuthorizationSnapshot();
            string replacement = Path.Combine(connection, "probe-authorization-replacement.json");
            var security = new FileInfo(authorizationPath).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            using (var file = new FileInfo(replacement).Create(FileMode.CreateNew, FileSystemRights.Read | FileSystemRights.Write,
                FileShare.None, 4096, FileOptions.None, security))
            using (var writer = new StreamWriter(file)) writer.Write(authorization.ToJsonString());
            File.Replace(replacement, authorizationPath, null);
            try
            {
                files.RecheckAuthorizationSnapshot(snapshot);
                throw new InvalidOperationException("A replaced authorization snapshot stayed valid.");
            }
            catch (HistoryReadException error) when (error.Code == HistoryReadCode.SubjectChanged) { checks++; }
        }
        RejectReplay(request);

        var failed = request with { RequestId = Guid.NewGuid() };
        using (var claim = GameLaunchAuthority.Claim(package, failed, token, Combined))
        using (var failedParent = new GameWindowStartup())
        {
            try
            {
                failedParent.StartClaimed(claim, Path.Combine(root, "absent.exe"), root, []);
                throw new InvalidOperationException("The absent executable launched.");
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 2)
            {
                Check(failedParent.ProcessId == 0, "A failed creation returned a PID.");
            }
        }
        Check(GameLaunchAuthority.ReadReceipt(package, failed, token) is
            { Execution: GameLaunchExecution.NotStarted, ProcessId: 0 }, "Failed creation lost its durable result.");
        RejectReplay(failed);

        var launch = request with { RequestId = Guid.NewGuid() };
        using var parent = new GameWindowStartup();
        string child = Environment.ProcessPath!;
        try
        {
            parent.Start(child, Path.GetDirectoryName(child)!, [GameLaunchReceipt.ArgumentPrefix + launch.RequestId.ToString("N")]);
            throw new InvalidOperationException("Raw arguments accepted an authorized launch flag.");
        }
        catch (ArgumentException) { Check(parent.ProcessId == 0, "A conflicting argument created a process."); }
        using (var claim = GameLaunchAuthority.Claim(package, launch, token, Combined))
        {
            Reject(request with { RequestId = Guid.NewGuid() }, HistoryReadCode.AuthorityBusy, token);
            parent.StartClaimed(claim, child, Path.GetDirectoryName(child)!, ["claimed-probe-child", launch.RequestId.ToString("N")]);
            try
            {
                claim.BeginProcessCreation();
                throw new InvalidDataException("The same in-memory request was accepted twice.");
            }
            catch (InvalidOperationException) { checks++; }
            using var writer = claim.TakeAttachmentReceipt();
            var current = GameLaunchAuthority.ReadReceipt(package, launch, token);
            Check(current is { Execution: GameLaunchExecution.Released, WindowAttachment: GameLaunchAttachment.Unconfirmed } &&
                current.ProcessId == parent.ProcessId,
                "The original process must be readable while the window outcome writer is active.");
        }
        Check(parent.WaitForExit(10000) && parent.ReadExit() == (true, 23u), "The authorized fixture did not exit normally.");
        byte[] receipt = File.ReadAllBytes(Receipt(launch));
        Check(receipt.Length == 82 && receipt.AsSpan(0, 4).SequenceEqual("SLG4"u8) &&
            receipt.AsSpan(4, 32).SequenceEqual(Convert.FromHexString(package.ManifestSha256)) &&
            receipt.AsSpan(36, 16).SequenceEqual(Convert.FromHexString(launch.ProfileInstanceId)) &&
            BinaryPrimitives.ReadInt64LittleEndian(receipt.AsSpan(52)) == launch.AuthorityEpoch &&
            BinaryPrimitives.ReadInt64LittleEndian(receipt.AsSpan(60)) == launch.GrantEpoch &&
            receipt[68] == (byte)Combined &&
            BinaryPrimitives.ReadUInt32LittleEndian(receipt.AsSpan(69)) == parent.ProcessId &&
            BinaryPrimitives.ReadInt64LittleEndian(receipt.AsSpan(73)) == parent.CreationTime &&
            receipt[81] == (byte)GameLaunchAttachment.Unconfirmed &&
            parent.CreationTime > 0, "The receipt did not bind the actual creation handle.");
        using var user = WindowsIdentity.GetCurrent();
        var acl = new FileInfo(Receipt(launch)).GetAccessControl();
        var rules = acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        bool ownerSeen = false, systemSeen = false;
        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType != AccessControlType.Allow || rule.IsInherited) break;
            ownerSeen |= rule.IdentityReference.Equals(user.User);
            systemSeen |= rule.IdentityReference.Equals(system);
        }
        Check(rules.Count == 2 && acl.AreAccessRulesProtected && Equals(acl.GetOwner(typeof(SecurityIdentifier)), user.User) &&
            ownerSeen && systemSeen, "The receipt was not private to its owner and SYSTEM.");
        RejectReplay(launch);
        RejectReplay(launch, GameLaunchMode.LowPower);
        var prepared = request with { RequestId = Guid.NewGuid() };
        using (var claim = GameLaunchAuthority.Claim(package, prepared, token, Combined))
        {
            claim.BeginProcessCreation();
            claim.RecordPrepared(parent.ProcessId, parent.CreationTime);
            Check(GameLaunchAuthority.ReadReceipt(package, prepared, token) is { Execution: GameLaunchExecution.Prepared },
                "A prepared process was reported as released.");
        }
        RejectReplay(prepared);
        var attached = request with { RequestId = Guid.NewGuid() };
        QuietGameWindowProbe.VerifyAuthorizedWorker(attached, token, Receipt(attached), Combined);
        var hiddenOnly = request with { RequestId = Guid.NewGuid() };
        QuietGameWindowProbe.VerifyAuthorizedWorker(hiddenOnly, token, Receipt(hiddenOnly), GameLaunchMode.HideWindow);
        foreach (var mode in new[] { GameLaunchMode.None, GameLaunchMode.LowPower })
        {
            var worker = request with { RequestId = Guid.NewGuid() };
            QuietGameWindowProbe.VerifyVisibleWorker(worker, token, Receipt(worker), mode);
        }
        var differentDpiWindow = request with { RequestId = Guid.NewGuid() };
        QuietGameWindowProbe.VerifyAuthorizedWorker(differentDpiWindow, token, Receipt(differentDpiWindow), Combined, differentDpi: true);
        checks++;
        if (runningFixture.HasValue)
        {
            using var fixture = WindowsProcessObservation.OpenCandidate(runningFixture.Value) ??
                throw new InvalidOperationException("The running substitute for the game is missing.");
            var running = request with { RequestId = Guid.NewGuid() };
            using (var claim = GameLaunchAuthority.Claim(package, running, token, Combined))
            {
                claim.BeginProcessCreation();
                claim.RecordPrepared((uint)runningFixture.Value, fixture.CreationTime);
                claim.RecordReleased();
            }
            Console.WriteLine(JsonSerializer.Serialize(new { checks, pending = request.RequestId.ToString("N"),
                exited = launch.RequestId.ToString("N"), running = running.RequestId.ToString("N"),
                processId = runningFixture.Value, creationTime = fixture.CreationTime.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        }
        else
        {
            string UnreadableReceipt(byte[] contents)
            {
                var identity = request with { RequestId = Guid.NewGuid() };
                using (GameLaunchAuthority.Claim(package, identity, token, Combined)) { }
                File.WriteAllBytes(Receipt(identity), contents);
                return identity.RequestId.ToString("N");
            }
            byte[] legacy = receipt.AsSpan().ToArray();
            legacy[3] = (byte)'3';
            var unreadable = new[] { UnreadableReceipt(legacy), UnreadableReceipt(receipt.AsSpan(0, 81).ToArray()) };
            Console.WriteLine(JsonSerializer.Serialize(new { checks, pending = request.RequestId.ToString("N"),
                prepared = prepared.RequestId.ToString("N"), failed = failed.RequestId.ToString("N"),
                exited = launch.RequestId.ToString("N"), attached = attached.RequestId.ToString("N"),
                differentDpi = differentDpiWindow.RequestId.ToString("N"), unreadable }));
        }
        return 0;
    }
}
