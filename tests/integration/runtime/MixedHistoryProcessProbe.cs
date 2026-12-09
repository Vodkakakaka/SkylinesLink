using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Operations;
using SkylinesLink.Application.Simulation;
using SkylinesLink.Infrastructure.Connection;
using SkylinesLink.Infrastructure.Operations;
using SkylinesLink.Mod.Connection;
using SkylinesLink.Mod.Runtime;
using SkylinesLink.Shared.Installation;
using Contracts = SkylinesLink.Contracts;

namespace SkylinesLink.RuntimeProbe
{
    /// <summary>Finite synthetic facts through the actual private writer and publisher; no game or Control admission.</summary>
    internal static class MixedHistoryProcessProbe
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static async Task<T> Done<T>(Task<T> task) { await Program.MustComplete(task); return await task; }
        internal static async Task<int> RunAsync()
        {
            Program.Stage = "mixed-history-process-config";
            var bytes = new byte[4097]; int count = 0;
            using (var input = Console.OpenStandardInput())
            {
                while (true)
                {
                    int read = await input.ReadAsync(bytes, count, bytes.Length - count);
                    if (read == 0) break;
                    count += read;
                    if (count > 4096) throw new InvalidDataException("Mixed history configuration exceeds its byte limit.");
                }
            }
            var config = (JObject)Contracts.ContractJson.Parse(Utf8.GetString(bytes, 0, count)); Array.Clear(bytes, 0, bytes.Length);
            string environment = (string?)config["environmentId"] ?? throw new InvalidDataException("Missing fixture environment.");
            string profile = (string?)config["profileId"] ?? throw new InvalidDataException("Missing fixture profile.");
            string token = (string?)config["internalToken"] ?? throw new InvalidDataException("Missing fixture credential.");
            bool large = (bool?)config["large"] ?? false;
            bool includeResume = (bool?)config["includeResume"] ?? false;
            bool includeSave = includeResume || ((bool?)config["includeSave"] ?? false);
            bool includeAutosave = (bool?)config["includeAutosave"] ?? false;
            bool includeSimulation = (bool?)config["includeSimulation"] ?? false;
            bool includeAdvance = (bool?)config["includeAdvance"] ?? false;
            bool includeMilestone = (bool?)config["includeMilestone"] ?? false;
            bool includeDevelopment = (bool?)config["includeDevelopment"] ?? false;
            bool includeLandPurchase = (bool?)config["includeLandPurchase"] ?? false;
            bool includeLoadReason = (bool?)config["includeLoadReason"] ?? false;
            bool includeExit = (bool?)config["includeExit"] ?? false;
            bool includeObjectName = (bool?)config["includeObjectName"] ?? false;
            bool includeZonePaint = (bool?)config["includeZonePaint"] ?? false;
            bool includeRoadBuild = (bool?)config["includeRoadBuild"] ?? false;
            bool includeRoadSplit = (bool?)config["includeRoadSplit"] ?? false;
            bool includeRoadZoningSettlement = (bool?)config["includeRoadZoningSettlement"] ?? false;
            bool includeRoadZoning = includeRoadZoningSettlement || ((bool?)config["includeRoadZoning"] ?? false);
            bool includeServicePolicy = (bool?)config["includeServicePolicy"] ?? false;
            bool includeServiceDistrict = (bool?)config["includeServiceDistrict"] ?? false;
            bool includeFare = (bool?)config["includeFare"] ?? false;
            bool includeVehicleSelection = (bool?)config["includeVehicleSelection"] ?? false;
            bool includeLineService = (bool?)config["includeLineService"] ?? false;
            bool includeLineDelete = (bool?)config["includeLineDelete"] ?? false;
            bool includeLineColor = (bool?)config["includeLineColor"] ?? false;
            bool includeEconomyTax = (bool?)config["includeEconomyTax"] ?? false;
            bool includeFixedUpgradeRefund = (bool?)config["includeFixedUpgradeRefund"] ?? false;
            bool includeFixedUpgrade = includeFixedUpgradeRefund || ((bool?)config["includeFixedUpgrade"] ?? false);
            bool includeBuildingBuild = includeFixedUpgrade || ((bool?)config["includeBuildingBuild"] ?? false);
            var exitHost = includeExit ? new NativeHostIdentity((int)config["exitHost"]!["processId"]!,
                long.Parse((string)config["exitHost"]!["creationTime"]!, CultureInfo.InvariantCulture)) : null;
            int? taskCount = (int?)config["taskCount"];
            if (taskCount.HasValue && (taskCount != 0 && taskCount != 8 || large || includeSave || includeAutosave || includeSimulation || includeAdvance || includeMilestone || includeDevelopment || includeLandPurchase || includeLoadReason || includeExit || includeObjectName || includeZonePaint || includeRoadBuild || includeBuildingBuild || includeRoadZoning || includeServicePolicy || includeServiceDistrict || includeFare || includeVehicleSelection || includeLineService || includeLineDelete || includeLineColor || includeEconomyTax))
                throw new InvalidDataException("Discovery fixture requires zero or eight tasks without separate history options.");
            if (!Regex.IsMatch(environment, "^probe-[a-f0-9]{24}$")) throw new InvalidDataException("Unowned fixture environment.");
            AuthorizationState.ValidateIdentifier(profile); AuthorizationState.ValidateHex(token);
            string root = CoreInstallationPaths.EnvironmentRoot(environment);
            CoreInstallationPaths.RejectReparseAncestors(root);
            if (Directory.Exists(root) || File.Exists(root)) throw new InvalidOperationException("Mixed history fixture requires its own new directory.");
            Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, ".owned-probe"), environment, Utf8);
            File.WriteAllText(Path.Combine(root, "activation.json"), new JObject { ["productId"] = "skylineslink", ["version"] = "0.0.0-fixture",
                ["coreManifestSha256"] = new string('c', 64) }.ToString(Formatting.None), Utf8);
            var boundary = new PrivateConnectionStorage(Path.Combine(root, "connection"));
            JObject ready;
            Program.Stage = "mixed-history-process-owned-io";
            using (var lease = new EnvironmentLeaseProvider(boundary).TryAcquireAuthority() ?? throw new InvalidOperationException("Fixture lease unavailable."))
            {
                var authorization = new AtomicAuthorizationStore(boundary, lease, environment); authorization.InitializeEmpty();
                var activated = authorization.Load().Activate(); authorization.Save(1, activated);
                var grants = new GrantAuthority(activated, authorization);
                await grants.UpdateAsync(profile, GrantScope.Read, token, null);
                var subject = grants.Read(profile) ?? throw new InvalidOperationException("Fixture subject unavailable.");
                var actor = new TaskActor(profile, subject.ProfileInstanceId, subject.AuthorityEpoch, subject.Epoch);
                var source = new WorldContextSnapshot("synthetic-task-source", 7, "ready", "synthetic-city");
                var revisionSource = new WorldContextSnapshot("synthetic-new-source", 10, "ready", includeResume ? null : source.CityId);
                var stopSource = new WorldContextSnapshot("synthetic-later-ready", 11, "ready", null);
                var operationSource = new WorldContextSnapshot(source.InstanceId, source.Generation, "ready", null);
                var observation = new WorldContextSnapshot(source.InstanceId, source.Generation + 1, "ready", null);
                var goal1 = large
                    ? new TaskStatedGoal(new string('\u0085', 128), new string('\u0085', 2048),
                        Enumerable.Repeat(new string('\u0085', 256), 16).ToArray(), Enumerable.Repeat(new string('\u0085', 256), 16).ToArray())
                    : new TaskStatedGoal("Fixture goal 1", string.Concat(Enumerable.Repeat("😀", 1100)),
                        Enumerable.Range(0, 6).Select(i => i + ":" + string.Concat(Enumerable.Repeat("😀", 254))).ToArray(), new[] { "Original acceptance" });
                var goal2 = large ? goal1 : new TaskStatedGoal("Fixture goal 2", "第二版:" + string.Concat(Enumerable.Repeat("🚆", 1096)),
                    new[] { "Revised constraint" }, new[] { "Revised acceptance" });
                const string taskId = "synthetic-task-😀", operationId = "synthetic-false-operation";
                const string rejectedLoadId = "synthetic-version-rejected";
                const string saveReason = "SAVE_ARTIFACT_VERIFIED_WITHOUT_PREVIEW";
                const string saveId = "synthetic-save-terminal";
                const string exitId = "synthetic-game-exit";
                const string zonePaintId = "synthetic-zone-paint";
                const string roadBuildId = "synthetic-road-build";
                var saveArtifact = new SaveArtifactProof(new string('1', 32), new string('2', 32), 4096, new string('a', 64));
                var resume = includeResume ? new TaskSaveSource(saveId,
                    new LocalSaveVersion(saveArtifact.MetadataAssetId, saveArtifact.Bytes, saveArtifact.Sha256)) : null;
                var createKey = new SubmissionKey("fixture-task-context", "create");
                var reviseKey = new SubmissionKey("fixture-task-context", "revise");
                var stopKey = new SubmissionKey("fixture-task-context", "stop");
                var operationKey = new SubmissionKey("fixture-operation-context", "known-false");
                var rejectedLoadKey = new SubmissionKey(operationKey.WriteContextId, "version-rejected");
                var saveKey = new SubmissionKey("fixture-operation-context", "explicit-save");
                var exitKey = new SubmissionKey(operationKey.WriteContextId, exitId);
                var zonePaintKey = new SubmissionKey(operationKey.WriteContextId, zonePaintId);
                var roadBuildKey = new SubmissionKey(operationKey.WriteContextId, roadBuildId);
                var journal = new OperationJournal(boundary, lease, environment, true);
                HistoryPublisher? publisher = null;
                try
                {
                    if (taskCount.HasValue) await PopulateDiscoveryAsync(journal, actor, taskCount.Value);
                    else
                    {
                        using (var ticket = journal.TryReserveTaskCreation(taskId) ?? throw new InvalidOperationException("Fixture Task credit unavailable."))
                            await Done(ticket.AppendAsync(new TaskCreated(taskId, new TaskDecision(createKey, actor, source, TaskCommandHash.Create(source, goal1)), goal1)));
                        var target = new LoadTarget("synthetic", "fixture-save", "v1");
                        var intent = new OperationIntent(operationId, operationSource.InstanceId, operationKey, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using (var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture operation credit unavailable."))
                        {
                            await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                            await Done(ticket.AppendAsync(new CommitIntended(operationId, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                            await Done(ticket.AppendAsync(new NativeTerminated(operationId, NativeLoadTaskState.RanToCompletion, false, null), JournalSlot.NativeTerminal));
                            await Done(ticket.AppendAsync(new OperationFinished(operationId, "failed", true, SubmissionKnowledge.Submitted, "LOAD_RETURNED_FALSE",
                                new PersistedLoadFacts(NativeLoadTaskState.RanToCompletion, false, LoadTargetMatch.Unknown, false, false, LoadObservationEnd.OwnerStopped, observation)), JournalSlot.Terminal));
                        }
                        if (includeResume) await AppendSaveAsync(source, new TaskSaveBinding(taskId, 1, 1));
                        for (int previous = 1; previous <= (large ? 16 : 1); previous++)
                        {
                            if (large) reviseKey = new SubmissionKey("fixture-task-context", "revise-" + previous);
                            var revisionProof = previous == 1 ? resume : null;
                            using (var ticket = journal.TryReserveTaskRevision(taskId) ?? throw new InvalidOperationException("Fixture revision credit unavailable."))
                                await Done(ticket.AppendAsync(new TaskGoalRevised(taskId, previous, previous + 1, 1, new TaskDecision(reviseKey, actor, revisionSource,
                                    TaskCommandHash.Revise(taskId, previous, 1, revisionSource, goal2, revisionProof)), goal2, revisionProof)));
                        }
                        using (var ticket = journal.TryReserveTaskStop(taskId) ?? throw new InvalidOperationException("Fixture Stop credit unavailable."))
                            await Done(ticket.AppendAsync(new TaskStopped(taskId, 1, 2, new TaskDecision(stopKey, actor, stopSource, TaskCommandHash.Stop(taskId, 1)))));
                        if (includeSave && !includeResume) await AppendSaveAsync(operationSource, null);
                        if (includeLoadReason)
                        {
                            var selected = LoadTarget.ExactLocalSave(saveArtifact.MetadataAssetId, saveArtifact.Sha256, saveArtifact.Bytes);
                            var rejected = new OperationIntent(rejectedLoadId, operationSource.InstanceId, rejectedLoadKey,
                                OperationCommandHash.Compute(operationSource, selected), profile, subject.AuthorityEpoch, subject.Epoch,
                                operationSource, selected, subject.ProfileInstanceId);
                            using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture Load credit unavailable.");
                            await Done(ticket.AppendAsync(new OperationAccepted(rejected), JournalSlot.Normal));
                            await Done(ticket.AppendAsync(new CommitIntended(rejectedLoadId, selected, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                            await Done(ticket.AppendAsync(new OperationFinished(rejectedLoadId, "failed", false, SubmissionKnowledge.NotSubmitted,
                                "LOAD_VERSION_MISMATCH", new PersistedLoadFacts(NativeLoadTaskState.NotStarted, null, LoadTargetMatch.Unknown,
                                    false, false, LoadObservationEnd.Interrupted, null)), JournalSlot.Terminal));
                        }
                        if (includeAutosave)
                        {
                            var menu = new WorldContextSnapshot(operationSource.InstanceId, operationSource.Generation, "menu", null);
                            var change = new AutosaveSettingsChangeTarget(new AutosaveSettingsValues(false, 600, 2), new AutosaveSettingsValues(true, 300, 0));
                            var ids = new[] { "synthetic-settings-verified", "synthetic-settings-interrupted" };
                            foreach (string id in ids)
                            {
                                var key = new SubmissionKey(operationKey.WriteContextId, id);
                                var changeIntent = new OperationIntent(id, menu.InstanceId, key, OperationCommandHash.Compute(menu, change),
                                    profile, subject.AuthorityEpoch, subject.Epoch, menu, change, subject.ProfileInstanceId);
                                using (var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture settings credit unavailable."))
                                {
                                    await Done(ticket.AppendAsync(new OperationAccepted(changeIntent), JournalSlot.Normal));
                                    await Done(ticket.AppendAsync(new CommitIntended(id, change, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                                    var final = id == ids[0]
                                        ? new AutosaveSettingsFinished(id, SubmissionKnowledge.Submitted, "SETTINGS_VERIFIED", change.Desired, change.Desired)
                                        : new AutosaveSettingsFinished(id, SubmissionKnowledge.Unknown, "RECOVERY_SEALED");
                                    await Done(ticket.AppendAsync(final, JournalSlot.Terminal));
                                }
                            }
                        }
                    }
                    if (includeSimulation)
                    {
                        const string simulationId = "synthetic-simulation-pause";
                        var speed = new SimulationSpeedTarget(0);
                        var key = new SubmissionKey(operationKey.WriteContextId, simulationId);
                        var intent = new OperationIntent(simulationId, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, speed),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, speed, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture simulation credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(simulationId, speed, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new SimulationSpeedFinished(simulationId, SubmissionKnowledge.Submitted,
                            "SIMULATION_SELECTED_SPEED_VERIFIED", 0), JournalSlot.Terminal));
                    }
                    if (includeAdvance)
                    {
                        const string id = "synthetic-simulation-advance";
                        var advance = new SimulationAdvanceTarget(4, 18, 1000);
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, advance),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, advance, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture advance credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, advance, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new SimulationAdvanceFinished(id, SubmissionKnowledge.Submitted,
                            SimulationAdvanceFinished.Cancelled, new SimulationAdvanceEvidence(uint.MaxValue - 3, 12, 560)), JournalSlot.Terminal));
                    }
                    if (includeMilestone)
                    {
                        const string id = "synthetic-milestone-close";
                        var target = new MilestoneCloseTarget(3, 12, 8);
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture milestone credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new MilestoneCloseFinished(id, SubmissionKnowledge.Submitted,
                            "MILESTONE_CLOSE_VERIFIED", closed: true), JournalSlot.Terminal));
                    }
                    if (includeDevelopment)
                    {
                        const string id = "synthetic-development-unlock";
                        var target = new DevelopmentUnlockTarget(39, 7, 3);
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture development credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new DevelopmentUnlockFinished(id, SubmissionKnowledge.Submitted,
                            "DEVELOPMENT_UNLOCK_VERIFIED", new DevelopmentPointReadback(9, 6), unlocked: true), JournalSlot.Terminal));
                    }
                    if (includeLandPurchase)
                    {
                        const string id = "synthetic-land-purchase";
                        var target = new LandPurchaseTarget(new string('e', 64), 2, 1200, -13);
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture land purchase credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new LandPurchaseFinished(id, SubmissionKnowledge.Submitted,
                            "LAND_PURCHASE_VERIFIED", new LandPurchaseEvidence(9000, 7800, 3, 1, 2), purchased: true), JournalSlot.Terminal));
                    }
                    if (includeExit)
                    {
                        var exitSource = new WorldContextSnapshot(source.InstanceId, 8, "menu", null);
                        var target = new GameExitTarget(null);
                        var intent = new OperationIntent(exitId, exitSource.InstanceId, exitKey, OperationCommandHash.Compute(exitSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, exitSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture exit credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(exitId, target, exitHost!), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new GameExitFinished(exitId, SubmissionKnowledge.Submitted, "GAME_EXIT_REQUESTED"), JournalSlot.Terminal));
                    }
                    if (includeObjectName)
                    {
                        const string id = "synthetic-object-name";
                        var target = new ObjectNameChangeTarget(42, 7, 99, 3, null);
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture naming credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new ObjectNameChangeFinished(id, SubmissionKnowledge.Submitted,
                            "OBJECT_NAME_VERIFIED", new ObjectNameReadback(null, "北岸原名")), JournalSlot.Terminal));
                    }
                    if (includeZonePaint)
                    {
                        var selection = ZonePaintSelection.Create(new Contracts.ZonePaintQuery {
                            Scope = new Contracts.ZonePaintQueryScope { InstanceId = operationSource.InstanceId,
                                Generation = operationSource.Generation.ToString(CultureInfo.InvariantCulture) },
                            Points = new() { new() { X = 0, Z = 0 }, new() { X = 24.125, Z = 0 }, new() { X = 24.125, Z = 16 } },
                            Target = null
                        }) ?? throw new InvalidOperationException("Invalid fixture selection.");
                        var target = new ZonePaintTarget(selection, new string('f', 64));
                        var intent = new OperationIntent(zonePaintId, operationSource.InstanceId, zonePaintKey,
                            OperationCommandHash.Compute(operationSource, target), profile, subject.AuthorityEpoch, subject.Epoch,
                            operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture zone paint credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(zonePaintId, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new ZonePaintFinished(zonePaintId, SubmissionKnowledge.Submitted,
                            "ZONE_PAINT_READBACK_INCOMPLETE", plannedCells: 2, verifiedCells: 1), JournalSlot.Terminal));
                    }
                    if (includeRoadBuild)
                    {
                        var target = new RoadBuildTarget(new Contracts.RoadDefinitionQueryV14 {
                            Scope = new() { InstanceId = operationSource.InstanceId, Generation = operationSource.Generation.ToString(CultureInfo.InvariantCulture) },
                            Asset = new() { Index = 17, Version = 6, NativeId = "Small Road" },
                            Start = new Contracts.RoadDefinitionQueryV14StartGround { Kind = "ground", X = 10, Z = 21 },
                            End = new Contracts.RoadDefinitionQueryV14EndGround { Kind = "ground", X = 126.5, Z = 21 },
                            IncludeCandidateVersion = new Contracts.Optional<bool>(true)
                        }, new string('e', 64));
                        await WriteRoad(roadBuildKey, new RoadBuildFinished(roadBuildId, SubmissionKnowledge.Submitted, "ROAD_PUBLISHED",
                            new[] { new RoadBuiltEdge(82, 4), new RoadBuiltEdge(31, 9) }, 740));
                        if (!includeBuildingBuild)
                            await WriteRoad(new SubmissionKey(roadBuildKey.WriteContextId, "synthetic-road-partial"),
                                new RoadBuildFinished("synthetic-road-partial", SubmissionKnowledge.Unknown, "ROAD_APPLY_UNCONFIRMED", charge: 950));
                        if (includeRoadSplit)
                        {
                            var splitQuery = target.ToQuery();
                            splitQuery.End = new Contracts.RoadDefinitionQueryV14EndEdge { Kind = "edge", Index = 27, Version = 3, CurvePosition = 0.25 };
                            await WriteRoad(new SubmissionKey(roadBuildKey.WriteContextId, "synthetic-road-split"),
                                new RoadBuildFinished("synthetic-road-split", SubmissionKnowledge.Submitted, "ROAD_PUBLISHED",
                                    new[] { new RoadBuiltEdge(104, 3) }, 200,
                                    new[] { new RoadSplitEvidence(new RoadBuiltEdge(27, 3), (56, 4),
                                        new RoadBuiltEdge(61, 5), new RoadBuiltEdge(44, 7)) }), new RoadBuildTarget(splitQuery, target.CandidateVersion));
                        }

                        async Task WriteRoad(SubmissionKey key, RoadBuildFinished receipt, RoadBuildTarget? selected = null)
                        {
                            selected ??= target;
                            var id = receipt.OperationId;
                            var intent = new OperationIntent(id, operationSource.InstanceId, key,
                                OperationCommandHash.Compute(operationSource, selected), profile, subject.AuthorityEpoch, subject.Epoch,
                                operationSource, selected, subject.ProfileInstanceId);
                            using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture road build credit unavailable.");
                            await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                            await Done(ticket.AppendAsync(new CommitIntended(id, selected, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                            await Done(ticket.AppendAsync(receipt, JournalSlot.Terminal));
                        }
                    }
                    if (includeBuildingBuild)
                    {
                        var command = new Contracts.BuildingBuildCommand {
                            Scope = new() { InstanceId = operationSource.InstanceId, Generation = operationSource.Generation.ToString(CultureInfo.InvariantCulture) },
                            Asset = new() { Index = 18, Version = 7, NativeId = "BuildingPrefab:Station" },
                            Pose = new() { X = 15, Z = 20, HeadingDegrees = 0 },
                            Quote = new() { Position = new() { 15, 9, 20 }, Rotation = new() { 0, 0, 0, 1 }, Cost = 950 },
                            Relocation = new(new Contracts.BuildingBuildCommandRelocation {
                                Building = new() { Index = 56, Version = 3 }, Position = new() { 7, 8, 9 }, Rotation = new() { 0, 0, 0, 1 },
                            }),
                        };
                        await WriteBuilding(new BuildingBuildTarget(command), new BuildingBuildFinished("synthetic-building-relocation", SubmissionKnowledge.Submitted,
                            "BUILDING_RELOCATED", (56, 3), 950, true));
                        command.Relocation = default;
                        await WriteBuilding(new BuildingBuildTarget(command), new BuildingBuildFinished("synthetic-building-build", SubmissionKnowledge.Unknown,
                            "BUILDING_APPLY_UNCONFIRMED", charge: 950));
                        if (includeFixedUpgrade)
                        {
                            var install = new Contracts.FixedUpgradeInstallCommand {
                                Scope = new() { InstanceId = command.Scope.InstanceId, Generation = command.Scope.Generation },
                                Building = new() { Index = 56, Version = 3 },
                                Upgrade = new() { Index = 36, Version = 2, NativeId = "BuildingPrefab:Station Annex" },
                                Slot = 3, Quote = new() { Position = new() { 17, 9, 20 }, Rotation = new() { 0, 0, 0, 1 }, Cost = 230 }
                            };
                            await WriteBuilding(new BuildingBuildTarget(install), BuildingBuildFinished.FixedUpgrade(
                                "synthetic-fixed-upgrade", SubmissionKnowledge.Submitted, "FIXED_UPGRADE_REGISTERED",
                                (56, 3), (61, 1), 230, notificationQueued: true, registered: true));
                            if (includeFixedUpgradeRefund)
                            {
                                var refund = new BuildingBuildTarget(install).ToFixedUpgradeV2();
                                refund.Quote.Cost = -100;
                                await WriteBuilding(new BuildingBuildTarget(refund), BuildingBuildFinished.FixedUpgrade(
                                    "synthetic-fixed-upgrade-refund", SubmissionKnowledge.Submitted, "FIXED_UPGRADE_REGISTERED",
                                    (56, 3), (62, 1), -40, notificationQueued: true, registered: true));
                            }
                        }

                        async Task WriteBuilding(BuildingBuildTarget target, BuildingBuildFinished receipt)
                        {
                            var id = receipt.OperationId;
                            var key = new SubmissionKey(operationKey.WriteContextId, id);
                            var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                                profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                            using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture building credit unavailable.");
                            await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                            await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                            await Done(ticket.AppendAsync(receipt, JournalSlot.Terminal));
                        }
                    }
                    if (includeRoadZoning)
                    {
                        var target = new RoadZoningTarget(new Contracts.RoadZoningPreflightQuery {
                            Scope = new() { InstanceId = operationSource.InstanceId, Generation = operationSource.Generation.ToString(CultureInfo.InvariantCulture) },
                            Edge = new() { Index = 82, Version = 4 }, EnabledSides = "left"
                        }, new string('a', 64), includeRoadZoningSettlement ? -100 : 0);
                        const string id = "synthetic-road-zoning";
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture road zoning credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        var receipt = includeRoadZoningSettlement
                            ? new RoadZoningFinished(id, SubmissionKnowledge.Unknown, "ROAD_ZONING_APPLY_UNCONFIRMED", settledNetAmount: -40)
                            : new RoadZoningFinished(id, SubmissionKnowledge.Submitted, "ROAD_ZONING_APPLIED",
                                "left", cellsVerified: true, entrancesVerified: true);
                        await Done(ticket.AppendAsync(receipt, JournalSlot.Terminal));
                    }
                    if (includeServicePolicy)
                    {
                        const string id = "synthetic-service-policy";
                        var target = new BuildingServicePolicyTarget(44, 3, "emptying", false, true);
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture service policy credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new BuildingServicePolicyFinished(id, SubmissionKnowledge.Submitted,
                            "SERVICE_POLICY_APPLIED", true), JournalSlot.Terminal));
                    }
                    if (includeServiceDistrict)
                    {
                        const string id = "synthetic-service-district";
                        var target = new BuildingServiceDistrictTarget(44, 3, 18, 2, "district", true, false);
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture service district credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new BuildingServiceDistrictFinished(id, SubmissionKnowledge.Submitted,
                            "SERVICE_DISTRICT_APPLIED", false), JournalSlot.Terminal));
                    }
                    if (includeFare)
                    {
                        const string id = "synthetic-line-fare";
                        var target = new TransportLineFareTarget(71, 2, 5, 0);
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture fare credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new TransportLineFareFinished(id, SubmissionKnowledge.Submitted,
                            "TRANSPORT_FARE_APPLIED", 0), JournalSlot.Terminal));
                    }
                    if (includeVehicleSelection)
                    {
                        const string id = "synthetic-vehicle-selection";
                        var target = new TransportVehicleSelectionTarget(new Contracts.TransportVehicleSelectionCommand {
                            Line = new() { Index = 71, Version = 2 }, Column = "secondary", ExpectedVersion = new string('a', 64),
                            Models = new() { new() { Index = 75, Version = 2 }, new() { Index = 72, Version = 3 } }
                        });
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture vehicle selection credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new TransportVehicleSelectionFinished(id, SubmissionKnowledge.Submitted,
                            "TRANSPORT_VEHICLE_SELECTION_VERIFIED", target.DesiredVersion), JournalSlot.Terminal));
                    }
                    if (includeLineService)
                    {
                        const string id = "synthetic-line-service";
                        var target = new TransportLineServiceTarget(71, 2, "schedule", "day", "night");
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture line service credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new TransportLineServiceFinished(id, SubmissionKnowledge.Submitted,
                            "TRANSPORT_LINE_SERVICE_APPLIED", "night"), JournalSlot.Terminal));
                    }
                    if (includeLineDelete)
                    {
                        const string id = "synthetic-line-deleted";
                        var target = new TransportLineDeleteTarget(88, 2);
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture line deletion credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new TransportLineDeleteFinished(id, SubmissionKnowledge.Submitted,
                            "TRANSPORT_LINE_DELETE_VERIFIED", new TransportLineDeleteEvidence(true, 0, 0, 0, 0, 0)), JournalSlot.Terminal));
                    }
                    if (includeLineColor)
                    {
                        const string id = "synthetic-line-color";
                        var target = new TransportLineColorTarget(71, 2, TransportLineColorTarget.Pack(0, 15, 0, 255),
                            TransportLineColorTarget.Pack(255, 128, 0, 255));
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture line color credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new TransportLineColorFinished(id, SubmissionKnowledge.Submitted,
                            "TRANSPORT_LINE_COLOR_VERIFIED", target.Desired, 2, 2), JournalSlot.Terminal));
                    }
                    if (includeEconomyTax)
                    {
                        const string id = "synthetic-food-tax";
                        var target = new EconomyTaxTarget("commercial", null, "Food", 10, 14);
                        var key = new SubmissionKey(operationKey.WriteContextId, id);
                        var intent = new OperationIntent(id, operationSource.InstanceId, key, OperationCommandHash.Compute(operationSource, target),
                            profile, subject.AuthorityEpoch, subject.Epoch, operationSource, target, subject.ProfileInstanceId);
                        using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture tax credit unavailable.");
                        await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                        await Done(ticket.AppendAsync(new CommitIntended(id, target, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        var actual = new SkylinesLink.Contracts.EconomyTaxObservation {
                            SelectedPercent = 14, CityPercent = 10, ResidentialPercent = 10, CommercialPercent = 11,
                            IndustrialPercent = 10, OfficePercent = 10, ResidentialByEducation = new() { 10, 10, 10, 10, 10 },
                            ResourceNames = new() { "Food" }, CommercialByResource = new() { 14 },
                            IndustrialByResource = new() { 10 }, OfficeByResource = new() { null },
                        };
                        await Done(ticket.AppendAsync(new EconomyTaxFinished(id, SubmissionKnowledge.Submitted,
                            "TAX_RATE_APPLIED", actual), JournalSlot.Terminal));

                        const string feeId = "synthetic-water-fee";
                        var feeTarget = new EconomyServiceFeeTarget(14, 2, "Water", 0.2, 0.1);
                        var feeKey = new SubmissionKey(operationKey.WriteContextId, feeId);
                        var feeIntent = new OperationIntent(feeId, operationSource.InstanceId, feeKey,
                            OperationCommandHash.Compute(operationSource, feeTarget), profile, subject.AuthorityEpoch, subject.Epoch, operationSource, feeTarget, subject.ProfileInstanceId);
                        using var feeTicket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture service fee credit unavailable.");
                        await Done(feeTicket.AppendAsync(new OperationAccepted(feeIntent), JournalSlot.Normal));
                        await Done(feeTicket.AppendAsync(new CommitIntended(feeId, feeTarget, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(feeTicket.AppendAsync(new EconomyServiceFeeFinished(feeId, SubmissionKnowledge.Submitted,
                            "SERVICE_FEE_APPLIED", feeTarget.DesiredRate), JournalSlot.Terminal));

                        const string loanId = "synthetic-repay-loan";
                        var loan = new EconomyLoanTarget(12000, 0);
                        var loanKey = new SubmissionKey(operationKey.WriteContextId, loanId);
                        var loanIntent = new OperationIntent(loanId, operationSource.InstanceId, loanKey,
                            OperationCommandHash.Compute(operationSource, loan), profile, subject.AuthorityEpoch, subject.Epoch,
                            operationSource, loan, subject.ProfileInstanceId);
                        using var loanTicket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture loan credit unavailable.");
                        await Done(loanTicket.AppendAsync(new OperationAccepted(loanIntent), JournalSlot.Normal));
                        await Done(loanTicket.AppendAsync(new CommitIntended(loanId, loan, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(loanTicket.AppendAsync(new EconomyLoanFinished(loanId, SubmissionKnowledge.Submitted,
                            "LOAN_PRINCIPAL_OBSERVED", 0), JournalSlot.Terminal));

                        const string budgetId = "synthetic-water-budget";
                        var budget = new EconomyServiceBudgetTarget(14, 2, 100, 125);
                        var budgetKey = new SubmissionKey(operationKey.WriteContextId, budgetId);
                        var budgetIntent = new OperationIntent(budgetId, operationSource.InstanceId, budgetKey,
                            OperationCommandHash.Compute(operationSource, budget), profile, subject.AuthorityEpoch, subject.Epoch,
                            operationSource, budget, subject.ProfileInstanceId);
                        using var budgetTicket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture service budget credit unavailable.");
                        await Done(budgetTicket.AppendAsync(new OperationAccepted(budgetIntent), JournalSlot.Normal));
                        await Done(budgetTicket.AppendAsync(new CommitIntended(budgetId, budget, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(budgetTicket.AppendAsync(new EconomyServiceBudgetFinished(budgetId, SubmissionKnowledge.Submitted,
                            "SERVICE_BUDGET_APPLIED", 125), JournalSlot.Terminal));

                        const string cityPolicyId = "synthetic-city-policy";
                        var policy = new CityPolicyTarget(51, 4, (false, 0), (true, 0.2), (66, 3));
                        var policyKey = new SubmissionKey(operationKey.WriteContextId, cityPolicyId);
                        var policyIntent = new OperationIntent(cityPolicyId, operationSource.InstanceId, policyKey,
                            OperationCommandHash.Compute(operationSource, policy), profile, subject.AuthorityEpoch, subject.Epoch,
                            operationSource, policy, subject.ProfileInstanceId);
                        using var policyTicket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture city policy credit unavailable.");
                        await Done(policyTicket.AppendAsync(new OperationAccepted(policyIntent), JournalSlot.Normal));
                        await Done(policyTicket.AppendAsync(new CommitIntended(cityPolicyId, policy, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                        await Done(policyTicket.AppendAsync(new CityPolicyFinished(cityPolicyId, SubmissionKnowledge.Submitted,
                            "CITY_POLICY_APPLIED", policy.Desired), JournalSlot.Terminal));
                    }
                    publisher = new HistoryPublisher(journal, new AtomicHistoryStore(boundary, lease, environment), environment,
                        taskCount == 8 ? RepeatScalar(0x1f600, 64) : "0.1.0-fixture",
                        taskCount == 8 ? RepeatScalar(0x1f600, 128) : "synthetic-checkpoint-producer", new string('c', 64), () => 123);
                    if (!await Done(publisher.InitialAttempt)) throw new InvalidOperationException("Fixture checkpoint publication failed.");
                    var current = publisher.Current ?? throw new InvalidOperationException("Fixture confirmed history missing.");
                    if (!taskCount.HasValue)
                    {
                        if (includeSave || includeSimulation || includeAdvance || includeMilestone || includeDevelopment || includeLandPurchase || includeExit || includeObjectName || includeZonePaint || includeRoadBuild || includeBuildingBuild || includeServicePolicy || includeServiceDistrict || includeFare || includeVehicleSelection || includeLineService || includeLineDelete || includeLineColor || includeEconomyTax)
                        {
                            // The synthetic frames were appended directly before this authority started.
                            // Reopen the actual file so the active query observes its recovered prefix.
                            Program.Stage = "mixed-history-reopen-saved-operation";
                            await Program.MustComplete(journal.StopAsync());
                            await Program.MustComplete(publisher.StopAsync());
                            journal = new OperationJournal(boundary, lease, environment, false);
                        }
                        var context = new WorldContextTracker("mixed-active-probe");
                        var operations = new OperationAuthority(journal, grants, context, new ProcessNativeHostIdentity(), history: publisher);
                        if (includeSave && operations.ReadHistory(saveKey, subject).Save?.Receipt.Artifact?.Sha256 != new string('a', 64))
                            throw new InvalidOperationException("Active save history lost its original submission key or evidence.");
                        var dispatcher = new SnapshotCapabilityDispatcher(context, Program.ProductVersion, operations);
                        if (includeEconomyTax)
                        {
                            var query = new JObject { ["selector"] = new JObject {
                                ["kind"] = "operationId", ["operationId"] = "synthetic-food-tax" } };
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            Program.Assert(live is Contracts.OperationLookupV40ResultLive {
                                Lookup: Contracts.OperationLookupV40ResultLiveLookupEconomyTaxFound {
                                    State: "succeeded", Target: { Resource: "Food", DesiredPercent: 14 },
                                    Receipt: { Observed: { SelectedPercent: 14 } } } },
                                "Tax evidence must survive reopening the same operation journal.");
                            query["selector"]!["operationId"] = "synthetic-repay-loan";
                            var loan = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            Program.Assert(loan is Contracts.OperationLookupV40ResultLive {
                                Lookup: Contracts.OperationLookupV40ResultLiveLookupEconomyLoanFound {
                                    State: "succeeded", Target: { ExpectedPrincipal: 12000 }, Receipt: { Observed: 0 } } },
                                "Loan principal evidence must survive reopening the same operation journal.");
                            query["selector"]!["operationId"] = "synthetic-water-budget";
                            var budget = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            Program.Assert(budget is Contracts.OperationLookupV40ResultLive {
                                Lookup: Contracts.OperationLookupV40ResultLiveLookupEconomyServiceBudgetFound {
                                    State: "succeeded", Target: { ServicePrefab: { Index: 14 }, ExpectedPercent: 100 },
                                    Receipt: { Observed: 125 } } },
                                "Service budget evidence must survive reopening the same operation journal.");
                            query["selector"]!["operationId"] = "synthetic-city-policy";
                            var policy = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            Program.Assert(policy is Contracts.OperationLookupV40ResultLive {
                                Lookup: Contracts.OperationLookupV40ResultLiveLookupCityPolicyFound {
                                    State: "succeeded", Target: { Replaces: { Index: 66, Version: 3 } },
                                    Receipt: { Observed: { Active: true, Adjustment: (double)0.2f } } } },
                                "City policy evidence must survive reopening the original operation journal.");
                        }
                        if (includeLineService)
                        {
                            var query = new JObject { ["selector"] = new JObject {
                                ["kind"] = "operationId", ["operationId"] = "synthetic-line-service" } };
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            query["source"] = "history";
                            var history = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            if (live is not Contracts.OperationLookupV40ResultLive {
                                    Lookup: Contracts.OperationLookupV40ResultLiveLookupTransportLineServiceFound {
                                        Target: Contracts.TransportLineServiceCommandSchedule { Expected: "day", Desired: "night" },
                                        Receipt: { Observed: "night" } } } ||
                                history is not Contracts.OperationLookupV40ResultHistory {
                                    Lookup: Contracts.OperationHistoryLookupTransportLineServiceFound {
                                        Record: { Receipt: { Observed: "night" } } } })
                                throw new InvalidOperationException("Line schedule checkpoint or journal recovery lost the expected and applied settings.");
                        }
                        if (includeVehicleSelection)
                        {
                            var query = new JObject { ["selector"] = new JObject {
                                ["kind"] = "operationId", ["operationId"] = "synthetic-vehicle-selection" } };
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            query["source"] = "history";
                            var history = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            if (live is not Contracts.OperationLookupV40ResultLive {
                                    Lookup: Contracts.OperationLookupV40ResultLiveLookupTransportVehicleSelectionFound {
                                        Target: { Column: "secondary" }, Receipt: { Observed: not null } } } ||
                                history is not Contracts.OperationLookupV40ResultHistory {
                                    Lookup: Contracts.OperationHistoryLookupTransportVehicleSelectionFound {
                                        Record: { Receipt: { Observed: not null } } } })
                                throw new InvalidOperationException("Vehicle selection recovery lost the original column or configuration evidence.");
                        }
                        if (includeFare)
                        {
                            var selector = new JObject { ["kind"] = "operationId", ["operationId"] = "synthetic-line-fare" };
                            var query = new JObject { ["selector"] = selector };
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            query["source"] = "history";
                            var history = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            if (live is not Contracts.OperationLookupV40ResultLive { Lookup: Contracts.OperationLookupV40ResultLiveLookupTransportLineFareFound
                                { Target: { Line: { Index: 71, Version: 2 } }, Receipt: { Observed: 0 } } } ||
                                history is not Contracts.OperationLookupV40ResultHistory { Lookup: Contracts.OperationHistoryLookupTransportLineFareFound
                                { Record: { Receipt: { Observed: 0 } } } })
                                throw new InvalidOperationException("Native fare checkpoint or journal recovery lost the original zero-fare evidence.");
                        }
                        if (includeServiceDistrict)
                        {
                            var selector = new JObject { ["kind"] = "operationId", ["operationId"] = "synthetic-service-district" };
                            var query = new JObject { ["selector"] = selector };
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            query["source"] = "history";
                            var history = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            if (live is not Contracts.OperationLookupV40ResultLive { Lookup: Contracts.OperationLookupV40ResultLiveLookupBuildingServiceDistrictFound
                                { Target: { District: { Index: 18, Version: 2 } }, Receipt: { Observed: false } } } ||
                                history is not Contracts.OperationLookupV40ResultHistory { Lookup: Contracts.OperationHistoryLookupBuildingServiceDistrictFound
                                { Record: { Receipt: { Observed: false } } } })
                                throw new InvalidOperationException("District checkpoint or journal recovery lost assignment evidence.");
                        }
                        if (includeServicePolicy)
                        {
                            var selector = new JObject { ["kind"] = "operationId", ["operationId"] = "synthetic-service-policy" };
                            var query = new JObject { ["selector"] = selector };
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            query["source"] = "history";
                            var history = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", query, subject)).Result;
                            if (live is not Contracts.OperationLookupV40ResultLive { Lookup: Contracts.OperationLookupV40ResultLiveLookupBuildingServicePolicyFound
                                { Receipt: { Observed: true }, SourceContext: { Generation: "7" } } } ||
                                history is not Contracts.OperationLookupV40ResultHistory { Lookup: Contracts.OperationHistoryLookupBuildingServicePolicyFound
                                { Record: { Receipt: { Observed: true } } } })
                                throw new InvalidOperationException("Policy checkpoint or journal recovery lost native evidence.");
                        }
                        if (includeRoadBuild)
                        {
                            var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = Key(roadBuildKey) };
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41",
                                new JObject { ["selector"] = selector }, subject)).Result;
                            var published = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41",
                                new JObject { ["selector"] = selector, ["source"] = "history" }, subject)).Result;
                            if (live is not Contracts.OperationLookupV40ResultLive { Lookup: Contracts.OperationLookupV40ResultLiveLookupRoadBuildFound
                                    { State: "succeeded", MayHaveApplied: true, Receipt: { Charge: 740 } } } ||
                                published is not Contracts.OperationLookupV40ResultHistory { Lookup: Contracts.OperationHistoryLookupRoadBuildFound
                                    { Record: { OperationId: roadBuildId, Receipt: { Charge: 740 } roadReceipt } } } ||
                                !roadReceipt.Edges.Select(edge => edge.Index).SequenceEqual(new long[] { 82, 31 }))
                                throw new InvalidOperationException("Road build lookup lost its charge or native edge order.");
                            if (includeRoadSplit)
                            {
                                var split = new JObject { ["kind"] = "operationId", ["operationId"] = "synthetic-road-split" };
                                var liveSplit = dispatcher.Execute("operations.get", "41", new JObject { ["selector"] = split }, subject);
                                var historicalSplit = dispatcher.Execute("operations.get", "41",
                                    new JObject { ["selector"] = split, ["source"] = "history" }, subject);
                                Contracts.ContractCodec.DecodeOperationLookupV40(liveSplit);
                                Contracts.ContractCodec.DecodeOperationLookupV40(historicalSplit);
                                var splitReceipt = liveSplit["result"]!["lookup"]!["receipt"]!;
                                if (!JToken.DeepEquals(splitReceipt, historicalSplit["result"]!["lookup"]!["record"]!["receipt"]) ||
                                    (int?)splitReceipt["replacements"]?[0]?["before"]?["index"] != 61)
                                    throw new InvalidOperationException("Original-key lookup lost the split across journal recovery or checkpoint publication.");
                            }
                        }
                        if (includeZonePaint)
                        {
                            var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = Key(zonePaintKey) };
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41",
                                new JObject { ["selector"] = selector }, subject)).Result;
                            var published = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41",
                                new JObject { ["selector"] = selector, ["source"] = "history" }, subject)).Result;
                            if (live is not Contracts.OperationLookupV40ResultLive { Lookup: Contracts.OperationLookupV40ResultLiveLookupZonePaintFound
                                    { State: "unknown", MayHaveApplied: true, Receipt: { VerifiedCells: 1, PlannedCells: 2 } } } ||
                                published is not Contracts.OperationLookupV40ResultHistory { Lookup: Contracts.OperationHistoryLookupZonePaintFound
                                    { Record: { OperationId: zonePaintId, Target: { Selection: { Target: null } }, Receipt: { VerifiedCells: 1, PlannedCells: 2 } } } })
                                throw new InvalidOperationException("Zone paint lookup lost the original clear selection or partial evidence.");
                        }
                        if (includeObjectName)
                        {
                            var key = new SubmissionKey(operationKey.WriteContextId, "synthetic-object-name");
                            var lookup = new JObject { ["source"] = "history",
                                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = Key(key) } };
                            var namingHistory = Contracts.ContractCodec.DecodeOperationLookupV40(dispatcher.Execute("operations.get", "41", lookup, subject)).Result;
                            if (namingHistory is not Contracts.OperationLookupV40ResultHistory { Lookup: Contracts.OperationHistoryLookupObjectNameFound
                                { Record: { Target: { TargetIndex: 99 }, Receipt: { Readback: { CustomName: null, NativeLabel: "北岸原名" } } } } })
                                throw new InvalidOperationException("Active naming history lost the cleared name and original target.");
                        }
                        if (includeExit)
                        {
                            var published = dispatcher.Execute("operations.get", "41", new JObject { ["source"] = "history",
                                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = Key(exitKey) } }, subject);
                            var history = Contracts.ContractCodec.DecodeOperationLookupV40(published).Result as Contracts.OperationLookupV40ResultHistory;
                            if (history?.Lookup is not Contracts.OperationHistoryLookupGameExitFound exit ||
                                exit.Record.NativeHost is not { } observedHost || observedHost.ProcessId != exitHost!.ProcessId ||
                                observedHost.CreationTime != exitHost.CreationTime.ToString(CultureInfo.InvariantCulture) ||
                                exit.Record.Receipt.ReasonCode != "GAME_EXIT_REQUESTED")
                                throw new InvalidOperationException("Active exit history lost the original request or process identity.");
                        }
                        if (includeLoadReason)
                        {
                            var reason = dispatcher.Execute("operations.get", "41", new JObject { ["source"] = "history",
                                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = Key(rejectedLoadKey) } }, subject);
                            Contracts.ContractCatalog.Require(Contracts.SchemaIds.OperationLookupV40, reason);
                            if ((string?)reason["result"]?["lookup"]?["reasonCode"] != "LOAD_VERSION_MISMATCH")
                                throw new InvalidOperationException("Active history lost the readied terminal reason.");
                        }
                        var byId = new JObject { ["kind"] = "operationId", ["operationId"] = operationId };
                        var byKey = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = Key(operationKey) };
                        JToken Read(JObject selector) => dispatcher.Execute("operations.get", "41",
                            new JObject { ["source"] = "history", ["selector"] = selector }, subject);
                        var found = Read(byId);
                        var result = Contracts.ContractCodec.DecodeOperationLookupV40(found).Result as Contracts.OperationLookupV40ResultHistory;
                        var mixedSource = result?.Source as Contracts.OperationHistorySource;
                        var receipt = result?.Lookup as Contracts.OperationHistoryLookupFound;
                        var matched = Read(byKey);
                        if (result?.Access != "activeAuthority" || mixedSource?.Checkpoint.ThroughBytes != current.Source.ThroughBytes ||
                            receipt == null || receipt.Record.OperationId != operationId || receipt.Record.Load.LoadReturnValue != false ||
                            !JToken.DeepEquals(matched["result"]?["lookup"], found["result"]?["lookup"]) ||
                            !JToken.DeepEquals(matched["result"]?["source"], found["result"]?["source"]))
                            throw new InvalidOperationException("Active operation history did not preserve the real mixed checkpoint and both selector results.");
                        if (includeSave)
                        {
                            Program.Stage = "mixed-history-compare-active-save-receipts";
                            var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = Key(saveKey) };
                            var saved = Contracts.ContractCodec.DecodeOperationLookupV40(Read(selector)).Result as Contracts.OperationLookupV40ResultHistory;
                            var ordinary = dispatcher.Execute("operations.get", "41", new JObject { ["selector"] = selector }, subject);
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(ordinary).Result as Contracts.OperationLookupV40ResultLive;
                            var savedHistory = saved?.Lookup as Contracts.OperationHistoryLookupSaveFound;
                            var savedLive = live?.Lookup as Contracts.OperationLookupV40ResultLiveLookupSaveFound;
                            var expectedFingerprint = new string('a', 64);
                            if (saved?.Access != "activeAuthority" || savedHistory?.Record.Receipt.Artifact?.Sha256 != expectedFingerprint ||
                                savedHistory.Record.Receipt.ReasonCode != saveReason ||
                                savedLive?.State != "succeeded" || savedLive.Durability != "durable" || !savedLive.MayHaveApplied ||
                                savedLive.Receipt?.Artifact?.Sha256 != expectedFingerprint || savedLive.Receipt.ReasonCode != saveReason)
                                throw new InvalidOperationException("Active operation requests did not preserve the live and published save receipts.");
                        }
                        if (includeSimulation)
                        {
                            var simulation = current.SimulationRecords.Single();
                            var selector = new JObject { ["kind"] = "operationId", ["operationId"] = simulation.OperationId };
                            var historical = Contracts.ContractCodec.DecodeOperationLookupV40(Read(selector)).Result as Contracts.OperationLookupV40ResultHistory;
                            var historicalSpeed = historical?.Lookup as Contracts.OperationHistoryLookupSimulationFound;
                            var observed = dispatcher.Execute("operations.get", "41", new JObject { ["selector"] = selector }, subject);
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(observed).Result as Contracts.OperationLookupV40ResultLive;
                            var liveSpeed = live?.Lookup as Contracts.OperationLookupV40ResultLiveLookupSimulationFound;
                            if (historicalSpeed?.Record.Receipt.SelectedSpeed != 0 || liveSpeed?.Receipt?.SelectedSpeed != 0 || liveSpeed.State != "succeeded")
                                throw new InvalidOperationException("Pause must survive both current and published operation lookup.");
                        }
                        if (includeAdvance)
                        {
                            var advance = current.AdvanceRecords.Single();
                            var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = Key(advance.Key) };
                            var historical = Contracts.ContractCodec.DecodeOperationLookupV40(Read(selector)).Result as Contracts.OperationLookupV40ResultHistory;
                            var historyAdvance = historical?.Lookup as Contracts.OperationHistoryLookupSimulationAdvanceFound;
                            var observed = dispatcher.Execute("operations.get", "41", new JObject { ["selector"] = selector }, subject);
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(observed).Result as Contracts.OperationLookupV40ResultLive;
                            var liveAdvance = live?.Lookup as Contracts.OperationLookupV40ResultLiveLookupSimulationAdvanceFound;
                            if (historyAdvance?.Record.Receipt.Evidence?.EndFrame != 12 || liveAdvance?.Receipt?.Evidence?.EndFrame != 12 ||
                                liveAdvance.State != "cancelled")
                                throw new InvalidOperationException("Advance must survive current and published original-key lookup.");
                        }
                        if (includeMilestone)
                        {
                            var milestone = current.MilestoneRecords.Single();
                            var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = Key(milestone.Key) };
                            var historical = Contracts.ContractCodec.DecodeOperationLookupV40(Read(selector)).Result as Contracts.OperationLookupV40ResultHistory;
                            var historicalClose = historical?.Lookup as Contracts.OperationHistoryLookupMilestoneCloseFound;
                            var observed = dispatcher.Execute("operations.get", "41", new JObject { ["selector"] = selector }, subject);
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(observed).Result as Contracts.OperationLookupV40ResultLive;
                            var liveClose = live?.Lookup as Contracts.OperationLookupV40ResultLiveLookupMilestoneCloseFound;
                            if (historicalClose?.Record.Receipt.Closed != true || liveClose?.Receipt?.Closed != true || liveClose.State != "succeeded")
                                throw new InvalidOperationException("Milestone close must survive current and published original-key lookup.");
                        }
                        if (includeDevelopment)
                        {
                            var development = current.DevelopmentRecords.Single();
                            var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = Key(development.Key) };
                            var historical = Contracts.ContractCodec.DecodeOperationLookupV40(Read(selector)).Result as Contracts.OperationLookupV40ResultHistory;
                            var historyUnlock = historical?.Lookup as Contracts.OperationHistoryLookupDevelopmentUnlockFound;
                            var observed = dispatcher.Execute("operations.get", "41", new JObject { ["selector"] = selector }, subject);
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(observed).Result as Contracts.OperationLookupV40ResultLive;
                            var liveUnlock = live?.Lookup as Contracts.OperationLookupV40ResultLiveLookupDevelopmentUnlockFound;
                            if (historyUnlock?.Record.Receipt.Points?.After != 6 || liveUnlock?.Receipt?.Points?.After != 6 || liveUnlock.State != "succeeded")
                                throw new InvalidOperationException("Development debit must survive live and published original-key lookup.");
                        }
                        if (includeLandPurchase)
                        {
                            var land = current.LandPurchaseRecords.Single();
                            var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = Key(land.Key) };
                            var historical = Contracts.ContractCodec.DecodeOperationLookupV40(Read(selector)).Result as Contracts.OperationLookupV40ResultHistory;
                            var historyLand = historical?.Lookup as Contracts.OperationHistoryLookupLandPurchaseFound;
                            var observed = dispatcher.Execute("operations.get", "41", new JObject { ["selector"] = selector }, subject);
                            var live = Contracts.ContractCodec.DecodeOperationLookupV40(observed).Result as Contracts.OperationLookupV40ResultLive;
                            var liveLand = live?.Lookup as Contracts.OperationLookupV40ResultLiveLookupLandPurchaseFound;
                            if (historyLand?.Record.Receipt.Evidence?.CashAfter != 7800 || liveLand?.Receipt?.Evidence?.OwnedTiles != 2 ||
                                liveLand.State != "succeeded")
                                throw new InvalidOperationException("Land purchase evidence must survive live and published original-key lookup.");
                        }
                        await Program.MustComplete(operations.CloseAsync());
                    }
                    else await Program.MustComplete(journal.StopAsync());
                    await Program.MustComplete(publisher.StopAsync()); await Program.MustComplete(grants.StopAsync());
                    var sourceSerializer = JsonSerializer.Create(new JsonSerializerSettings
                    { ContractResolver = new CamelCasePropertyNamesContractResolver() });
                    ready = new JObject { ["kind"] = "mixed-history-ready", ["environmentId"] = environment, ["profileId"] = profile,
                        ["profileInstanceId"] = subject.ProfileInstanceId, ["authorityEpoch"] = subject.AuthorityEpoch, ["grantEpoch"] = subject.Epoch,
                        ["taskId"] = taskId, ["operationId"] = operationId, ["createKey"] = Key(createKey), ["reviseKey"] = Key(reviseKey),
                        ["stopKey"] = Key(stopKey), ["operationKey"] = Key(operationKey),
                        ["source"] = JObject.FromObject(current.Source.ToContractV2(), sourceSerializer),
                        ["fixture"] = "synthetic-known-facts-no-game" };
                    if (large) ready["large"] = true;
                    if (taskCount.HasValue) ready["taskCount"] = taskCount.Value;
                }
                finally
                {
                    await Program.MustComplete(journal.StopAsync());
                    if (publisher != null) await Program.MustComplete(publisher.StopAsync());
                    await Program.MustComplete(grants.StopAsync());
                }

                async Task AppendSaveAsync(WorldContextSnapshot saveSource, TaskSaveBinding? binding)
                {
                    var save = new LocalSaveTarget("隔离存档", 65536);
                    var intent = new OperationIntent(saveId, saveSource.InstanceId, saveKey, OperationCommandHash.Compute(saveSource, save, binding),
                        profile, subject.AuthorityEpoch, subject.Epoch, saveSource, save, subject.ProfileInstanceId, binding);
                    using var ticket = journal.TryReserveOperation() ?? throw new InvalidOperationException("Fixture save credit unavailable.");
                    await Done(ticket.AppendAsync(new OperationAccepted(intent), JournalSlot.Normal));
                    await Done(ticket.AppendAsync(new CommitIntended(saveId, save, new NativeHostIdentity(101, 123456)), JournalSlot.Normal));
                    await Done(ticket.AppendAsync(new SaveOperationFinished(saveId, SubmissionKnowledge.Submitted, saveReason, true, true, saveArtifact), JournalSlot.Terminal));
                }
            }
            // The ready receipt comes only after actual journal/publisher IO and the real lease have ended.
            string output = ready.ToString(Formatting.None);
            if (Utf8.GetByteCount(output) > 4096 || output.Contains(token)) throw new InvalidOperationException("Fixture receipt exceeds its disclosure bound.");
            Console.WriteLine(output); return 0;
        }

        private static string RepeatScalar(int scalar, int count) => string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(scalar), count));

        private static async Task PopulateDiscoveryAsync(OperationJournal journal, TaskActor actor, int count)
        {
            var source = new WorldContextSnapshot(RepeatScalar(0x1f600, 128), 7, "ready", RepeatScalar(0x1f687, 128));
            var stopSource = new WorldContextSnapshot("synthetic-discovery-menu", 8, "menu", null);
            var original = new TaskStatedGoal(RepeatScalar(0x1f600, 128), "Original retained goal", Array.Empty<string>(), Array.Empty<string>());
            var revised = new TaskStatedGoal(RepeatScalar(0x1f687, 128), "Revised retained goal", Array.Empty<string>(), Array.Empty<string>());
            // Insert backwards; every summary identity, city and title reaches
            // its full supplementary-plane scalar bound in the native writer.
            for (int index = count - 1; index >= 0; index--)
            {
                string id = RepeatScalar(0x10000 + index, 128);
                var createKey = new SubmissionKey("fixture-discovery-context", "create-" + index);
                using (var ticket = journal.TryReserveTaskCreation(id) ?? throw new InvalidOperationException("Discovery Task credit unavailable."))
                    await Done(ticket.AppendAsync(new TaskCreated(id, new TaskDecision(createKey, actor, source,
                        TaskCommandHash.Create(source, original)), original)));
                if (index % 2 == 0)
                {
                    var reviseKey = new SubmissionKey("fixture-discovery-context", "revise-" + index);
                    using (var ticket = journal.TryReserveTaskRevision(id) ?? throw new InvalidOperationException("Discovery revision credit unavailable."))
                        await Done(ticket.AppendAsync(new TaskGoalRevised(id, 1, 2, 1, new TaskDecision(reviseKey, actor, source,
                            TaskCommandHash.Revise(id, 1, 1, source, revised)), revised)));
                    // Deliberately retain an old, noncanonical key.
                    var stopKey = new SubmissionKey("fixture-discovery-context", "historical-stop-" + index);
                    using (var ticket = journal.TryReserveTaskStop(id) ?? throw new InvalidOperationException("Discovery Stop credit unavailable."))
                        await Done(ticket.AppendAsync(new TaskStopped(id, 1, 2, new TaskDecision(stopKey, actor, stopSource,
                            TaskCommandHash.Stop(id, 1)))));
                }
            }
        }
        private static JObject Key(SubmissionKey key) => new JObject { ["writeContextId"] = key.WriteContextId, ["requestId"] = key.RequestId };
    }
}
