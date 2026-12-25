using System;
using System.Collections.Generic;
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
using SkylinesLink.Application.Modules;
using SkylinesLink.Application.Observation;
using SkylinesLink.Application.Buildings;
using SkylinesLink.Contracts;
using SkylinesLink.Infrastructure.Connection;
using SkylinesLink.Infrastructure.Operations;
using SkylinesLink.Infrastructure.Runtime;
using SkylinesLink.Mod.Connection;
using SkylinesLink.Mod.Runtime;

namespace SkylinesLink.RuntimeProbe
{
    internal static class StopPipeTests
    {
        private static int checks;
        private static void Check(bool condition, string name) { Program.Assert(condition, name); checks++; }

        internal static async Task<int> RunRoadAsync()
        {
            int previous = checks;
            await CheckPlacementAssetPort();
            await CheckRoadDefinitionPort();
            await CheckBuildingUpgradeDefinitionPort();
            await CheckRoadBuildPort();
            await CheckNetworkEdgePort();
            await CheckNetworkEdgeSearchPort();
            await CheckUtilityOverviewPort();
            await CheckUtilityEdgePort();
            await CheckUtilityFacilityPort();
            await CheckUtilityOutsidePort();
            await CheckIndustryResourcesPort();
            await CheckIndustryCompanyPort();
            await CheckIndustrySupplyPort();
            await CheckTransportLineListPort();
            await CheckTransportLineWaypointsPort();
            await CheckTransportLineSegmentsPort();
            await CheckTransportSegmentPathPort();
            await CheckTransportStopLinesPort();
            await CheckTransportLineModesPort();
            await CheckTransportLineVehiclesPort();
            await CheckTransportLineSettingsPort();
            await CheckTransportStopsPort();
            await CheckTransportOutsidePort();
            await CheckTaxiStandsPort();
            await CheckCityPoliciesPort();
            await CheckParkingFeesPort();
            await CheckPlacementAssetResolvePort();
            await CheckBuildingSearchPort();
            await CheckBuildingServiceDistrictsPort();
            await CheckBuildingServicePolicyPort();
            await CheckBuildingServiceDistrictPort();
            await CheckTransportLineFarePort();
            await CheckVehicleSelectionPort();
            await CheckTransportLineServicePort();
            await CheckTransportLineVehicleCountPort();
            await CheckTransportLineDeletePort();
            await CheckTransportLineColorPort();
            await CheckRoadZoningPreflightPort();
            await CheckZonePaintPort();
            await CheckZonePaintPort(bufferMismatch: true);
            return checks - previous;
        }

        internal static async Task<int> RunLoadAsync()
        {
            int previous = checks;
            await CheckContinueGamePort();
            await CheckScheduledReopenPort();
            await CheckScheduledNewGamePort();
            return checks - previous;
        }

        internal static async Task<int> RunGameExitAsync()
        {
            int previous = checks;
            await CheckGameExitPort();
            return checks - previous;
        }

        internal static async Task<int> RunAsync()
        {
            CheckReplyOwnership();
            await CheckFrozenFramesAndDirectionalCapacity();
            await CheckUnavailableAndScopes();
            await CheckTaskList();
            await CheckPreflightRejections();
            await CheckSlowFlush();
            await CheckStoppedReaderAndQueuedRevocation();
            await CheckDuplicateAndOriginalReceipt();
            await CheckDeferredReadsDoNotBlockStop();
            await CheckDeferredCloseAndRevocation();
            await CheckDeferredAbsoluteDeadline();
            await CheckModuleObservationPort();
            await CheckCityOverviewPort();
            await CheckLandAcrossSaves();
            await CheckBuildingInspectionPort();
            await CheckObjectNamePort();
            await CheckPlacementAssetPort();
            await CheckBuildingPlacementPort();
            await CheckBuildingDefinitionPort();
            await CheckBuildingRelocationPort();
            await CheckBuildingUpgradeDefinitionPort();
            await CheckRoadDefinitionPort();
            await CheckNetworkEdgePort();
            await CheckBuildingServicePolicyPort();
            await CheckBuildingServiceDistrictPort();
            await CheckTransportLineFarePort();
            await CheckVehicleSelectionPort();
            await CheckTransportLineServicePort();
            await CheckTransportLineVehicleCountPort();
            await CheckTransportLineDeletePort();
            await CheckTransportLineColorPort();
            await RunEconomyTaxAsync();
            await CheckRoadZoningPreflightPort();
            await CheckNetworkAssetPort();
            await CheckNetworkEdgeSearchPort();
            await CheckBuildingSearchPort();
            await CheckBuildingServiceDistrictsPort();
            await CheckSaveListPort();
            await CheckNewGameMapsPort();
            await CheckLocalSaveFingerprintPort();
            await CheckContinueGamePort();
            await CheckProcessResourcesPort();
            await CheckAutosaveSettingsPort();
            await CheckScheduledSavePort();
            await CheckSimulationSpeedPort();
            await CheckSimulationAdvancePort();
            await CheckMilestoneClosePort();
            await CheckDevelopmentUnlockPort();
            await CheckLandPurchasePort();
            await CheckZonePaintPort();
            await CheckZonePaintPort(bufferMismatch: true);
            await CheckRoadBuildPort();
            await CheckScheduledOverwritePort();
            await CheckExplicitOverwriteRecoveryPort();
            await CheckScheduledAutosavePort();
            await CheckScheduledReopenPort();
            await CheckScheduledNewGamePort();
            await CheckGameExitPort();
            return checks;
        }

        private static async Task CheckGameExitPort()
        {
            Program.Stage = "native exit admission and original operation lookup";
            const string capability = "game.exit";
            using var f = new Fixture(withSaves: true);
            using var writer = await f.Connect();
            var key = new JObject { ["writeContextId"] = f.Ops.IssueWriteContext(f.Grants.Read("probe")!), ["requestId"] = "native-exit" };
            var args = new JObject { ["submissionKey"] = key.DeepClone(), ["saveOperationId"] = "missing-save" };

            using (var denied = await f.Connect("observer", f.ObserverToken))
            {
                await Send(denied, f.Limits, "reader-denied-exit", capability, args);
                Check((string?)(await ReadAny(denied, f.Limits))["code"] == "UNAUTHORIZED", "Read alone cannot request exit");
            }
            await Send(writer, f.Limits, "missing-save-exit", capability, args);
            Check((string?)(await ReadAny(writer, f.Limits))["code"] == "EXIT_SAVE_UNCONFIRMED", "a save exit requires a confirmed save");

            using var reader = await f.Connect("observer", f.ObserverToken);
            args["saveOperationId"] = JValue.CreateNull();
            string operation = (await Submit("request-exit")).OperationId;
            await Program.MustComplete(f.Ops.DrainAsync(operation));
            var queued = await Lookup("read-queued-exit");
            Check(queued is { State: "queued", MayHaveApplied: false, Receipt: null, Target: { SaveOperationId: null } } &&
                queued.OperationId == operation, "durably accepted exit retains the explicit no-save target before dispatch");

            int calls = 0;
            for (int i = 0; i < 2; i++)
            {
                f.Ops.AdvanceScheduledOperation(new((_, _, _) => throw new InvalidOperationException("Exit must not enter the save slot."),
                    gameExit: (id, _, enter) =>
                    {
                        Check(enter(() => calls++), "the exit reaches the guarded native port");
                        return new GameExitFinished(id, SubmissionKnowledge.Submitted, "GAME_EXIT_REQUESTED");
                    }));
                await Program.MustComplete(f.Ops.DrainAsync(operation));
            }
            Check((await Submit("retry-exit")).OperationId == operation && calls == 1, "the retry returns the same requested operation");
            Check(await Lookup("read-requested-exit") is { State: "unknown", MayHaveApplied: true, Durability: "durable",
                Receipt: { SubmissionKnowledge: "submitted", ReasonCode: "GAME_EXIT_REQUESTED" } } && f.Ops.HasNativeFence,
                "the durable quit request keeps its native fence until process termination can be observed");

            async Task<SaveCreateResult> Submit(string request)
            {
                Program.Stage = request;
                await Send(writer, f.Limits, request, capability, args);
                return ContractCodec.DecodeSaveCreateResult((await Read(writer, f.Limits, capability))["result"]!);
            }

            async Task<OperationLookupV43ResultLiveLookupGameExitFound> Lookup(string request)
            {
                Program.Stage = request;
                await Send(reader, f.Limits, request, "operations.get", new JObject
                {
                    ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() }
                });
                var result = ContractCodec.DecodeOperationLookupV43((await Read(reader, f.Limits, "operations.get"))["result"]!);
                return (OperationLookupV43ResultLiveLookupGameExitFound)((OperationLookupV43ResultLive)result.Result).Lookup;
            }
        }

        private static async Task CheckSimulationSpeedPort()
        {
            Program.Stage = "authenticated simulation speed uses the original operation query";
            const string capability = "simulation.speed.set";
            using var f = new Fixture(withSaves: true);
            using var client = await f.Connect();
            var subject = f.Grants.Read("probe")!;
            var key = new JObject { ["writeContextId"] = f.Ops.IssueWriteContext(subject), ["requestId"] = "pause" };
            var arguments = new JObject { ["submissionKey"] = key, ["speed"] = 0 };
            using (var observer = await f.Connect("observer", f.ObserverToken))
            {
                await Send(observer, f.Limits, "read-cannot-pause", capability, arguments);
                Check((string?)(await ReadAny(observer, f.Limits))["code"] == "UNAUTHORIZED", "simulation write requires Control");
            }
            await Send(client, f.Limits, "unsupported-speed", capability, new JObject { ["submissionKey"] = key.DeepClone(), ["speed"] = 3 });
            Check((string?)(await ReadAny(client, f.Limits))["code"] == "INVALID_ARGUMENT", "three is not a native speed selection");
            await Send(client, f.Limits, "pause", capability, arguments);
            var accepted = ContractCodec.DecodeSaveCreateResult((await Read(client, f.Limits, capability))["result"]!);
            await Program.MustComplete(f.Ops.DrainAsync(accepted.OperationId));
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("A simulation write cannot call Save.");
            int calls = 0;
            Task<SimulationSpeedFinished> Apply(string id, WorldContextSnapshot _, SimulationSpeedTarget mode, Action<Action> enter)
            {
                enter(() => calls++);
                return Task.FromResult(new SimulationSpeedFinished(id, SubmissionKnowledge.Submitted, "SIMULATION_SELECTED_SPEED_VERIFIED", mode.Speed));
            }
            f.Ops.AdvanceScheduledOperation(new(noSave, simulation: Apply));
            await Program.MustComplete(f.Ops.DrainAsync(accepted.OperationId));
            f.Ops.AdvanceScheduledOperation(new(noSave, simulation: Apply));
            await Program.MustComplete(f.Ops.DrainAsync(accepted.OperationId));
            await Send(client, f.Limits, "original-pause", "operations.get", new JObject
            { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() } });
            var live = ContractCodec.DecodeOperationLookupV43((await Read(client, f.Limits, "operations.get"))["result"]!).Result as OperationLookupV43ResultLive;
            var pause = live?.Lookup as OperationLookupV43ResultLiveLookupSimulationFound;
            Check(calls == 1 && pause?.OperationId == accepted.OperationId && pause.Target.Speed == 0 && pause.Receipt?.SelectedSpeed == 0 &&
                pause.State == "succeeded", "real pipe returns the observed zero by original submission key");

            var missing = f.Ops.BeginScheduledOperation(new SubmissionKey(f.Ops.IssueWriteContext(subject), "missing-simulation"),
                new SimulationSpeedTarget(1), subject);
            string missingId = missing.OperationId ?? throw new InvalidOperationException("The simulation request was not admitted.");
            await Program.MustComplete(f.Ops.DrainAsync(missingId));
            f.Ops.AdvanceScheduledOperation(new(noSave));
            await Program.MustComplete(f.Ops.DrainAsync(missingId));
            f.Ops.AdvanceScheduledOperation(new(noSave));
            await Program.MustComplete(f.Ops.DrainAsync(missingId));
            var unavailable = f.Ops.Lookup(missingId, subject);
            Check(unavailable.State == "failed" && unavailable.Durability == "durable" &&
                unavailable.Simulation?.ReasonCode == "SIMULATION_UNAVAILABLE" && !unavailable.MayHaveApplied && calls == 1,
                "an unavailable scheduled executor records a durable failure without calling another action");
        }

        private static async Task CheckSimulationAdvancePort()
        {
            Program.Stage = "bounded simulation cancellation shares reserved control capacity";
            const string advanceTool = "simulation.advance", cancelTool = "simulation.advance.cancel";
            using var f = new Fixture(withSaves: true, deferOrdinary: true);
            using var client = await f.Connect();
            var subject = f.Grants.Read("probe")!;
            var key = new JObject { ["writeContextId"] = f.Ops.IssueWriteContext(subject), ["requestId"] = "advance" };
            await Send(client, f.Limits, "bounded-advance", advanceTool, new JObject {
                ["submissionKey"] = key.DeepClone(), ["speed"] = 4, ["maximumFrames"] = 18, ["maximumMilliseconds"] = 1000
            });
            var admitted = ContractCodec.DecodeSaveCreateResult((await Read(client, f.Limits, advanceTool))["result"]!);
            string id = admitted.OperationId;
            var cancel = new JObject { ["operationId"] = id };
            using (var observer = await f.Connect("observer", f.ObserverToken))
            {
                await Send(observer, f.Limits, "read-cannot-cancel", cancelTool, cancel);
                Check((string?)(await ReadAny(observer, f.Limits))["code"] == "UNAUTHORIZED",
                    "read-only authorization cannot cancel a running advance");
            }
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Advance cannot call Save.");
            Func<Action, bool>? permit = null;
            var native = new TaskCompletionSource<SimulationAdvanceFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
            SimulationAdvanceExecutor execute = (_, _, _, enter) => { permit = enter; return native.Task; };
            int calls = 0;
            try
            {
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(new(noSave, simulationAdvance: execute));
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(new(noSave, simulationAdvance: execute));
                Check(permit != null && permit(() => calls++), "MCP advance starts under the original durable admission");
                await WaitUntil(() => f.Server.ReplyUsage.OrdinaryCount == 0);
                int capacity = ControlTransportProfile.OrdinaryActiveRequests;
                for (int index = 0; index < capacity; index++)
                    await Send(client, f.Limits, "held-read-" + index, "system.context", new JObject());
                await WaitUntil(() => f.Dispatcher.PendingCount == capacity);
                await Send(client, f.Limits, "cancel-while-full", cancelTool, cancel);
                var response = ContractCodec.DecodeSimulationAdvanceCancelResult((await Read(client, f.Limits, cancelTool))["result"]!);
                Check(response.OperationId == id && response.Status == "requested" && !permit!(() => calls++) && calls == 1 &&
                    f.Server.ReplyUsage.OrdinaryCount == capacity, "ordinary saturation cannot delay cancellation or allow a later native batch");
                for (int index = 0; index < capacity; index++) f.Dispatcher.CompleteRead(index);
                for (int index = 0; index < capacity; index++) await Read(client, f.Limits, "system.context");
            }
            finally
            {
                native.TrySetResult(calls > 0 ? new SimulationAdvanceFinished(id, SubmissionKnowledge.Submitted,
                    SimulationAdvanceFinished.Cancelled, new SimulationAdvanceEvidence(uint.MaxValue - 3, 4, 250)) :
                    new SimulationAdvanceFinished(id, SubmissionKnowledge.NotSubmitted, SimulationAdvanceFinished.Cancelled));
            }
            await Program.MustComplete(f.Ops.DrainAsync(id));
            await WaitUntil(() => f.Server.ReplyUsage.OrdinaryCount == 0 && f.Server.ReplyUsage.ControlCount == 0);
            await Send(client, f.Limits, "cancel-terminal", cancelTool, cancel);
            Check((string?)(await Read(client, f.Limits, cancelTool))["result"]?["status"] == "finished",
                "retrying a cancellation preserves the original completed operation");
            await Send(client, f.Limits, "original-advance", "operations.get", new JObject {
                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() }
            });
            var live = ContractCodec.DecodeOperationLookupV43((await Read(client, f.Limits, "operations.get"))["result"]!).Result as OperationLookupV43ResultLive;
            var found = live?.Lookup as OperationLookupV43ResultLiveLookupSimulationAdvanceFound;
            Check(found?.OperationId == id && found.State == "cancelled" && found.Durability == "durable" &&
                found.Receipt?.Evidence?.EndFrame == 4 && found.Target.MaximumFrames == 18,
                "operation lookup preserves the bound and the frame evidence after cancellation");
        }

        private static async Task CheckMilestoneClosePort()
        {
            Program.Stage = "explicit milestone close uses Control and the original popup identity";
            const string closeTool = "milestones.close";
            using var f = new Fixture(withSaves: true);
            var subject = f.Grants.Read("probe")!;
            var scope = f.Context.Read();
            var key = new JObject { ["writeContextId"] = f.Ops.IssueWriteContext(subject), ["requestId"] = "milestone" };
            var args = new JObject { ["submissionKey"] = key.DeepClone(),
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                ["index"] = 3, ["entityIndex"] = 12, ["entityVersion"] = 8 };
            using (var observer = await f.Connect("observer", f.ObserverToken))
            {
                await Send(observer, f.Limits, "read-cannot-close", closeTool, args);
                Check((string?)(await ReadAny(observer, f.Limits))["code"] == "UNAUTHORIZED", "Read alone cannot close a milestone popup");
            }
            string id;
            using (var writer = await f.Connect())
            {
                await Send(writer, f.Limits, "close-milestone", closeTool, args);
                var accepted = ContractCodec.DecodeSaveCreateResult((await Read(writer, f.Limits, closeTool))["result"]!);
                id = accepted.OperationId;
                Check(accepted.SubmissionKey.RequestId == "milestone", "the close preserves the original admission identity");
            }
            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Closing must not save the city.");
            MilestoneCloseFinished Execute(string operationId, WorldContextSnapshot _, MilestoneCloseTarget target, Action<Action> enter)
            {
                enter(() => calls++);
                return new MilestoneCloseFinished(operationId, SubmissionKnowledge.Submitted, "MILESTONE_CLOSE_VERIFIED", closed: target.EntityVersion == 8);
            }
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(new(noSave, milestoneClose: Execute));
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(new(noSave, milestoneClose: Execute));
            await Program.MustComplete(f.Ops.DrainAsync(id));
            using var reader = await f.Connect("observer", f.ObserverToken);
            await Send(reader, f.Limits, "original-close", "operations.get", new JObject {
                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() }
            });
            var response = ContractCodec.DecodeOperationLookupV43((await Read(reader, f.Limits, "operations.get"))["result"]!).Result as OperationLookupV43ResultLive;
            Check(calls == 1 && response?.Lookup is OperationLookupV43ResultLiveLookupMilestoneCloseFound found &&
                found.OperationId == id && found.Receipt?.Closed == true && found.State == "succeeded" && found.Durability == "durable",
                "a reconnected Read subject can recover the verified close by original submission key");
        }

        private static async Task CheckDevelopmentUnlockPort()
        {
            Program.Stage = "development unlock preserves Control, the quote and original key";
            const string capability = "progression.development.unlock";
            using var f = new Fixture(withSaves: true);
            var subject = f.Grants.Read("probe")!;
            var scope = f.Context.Read();
            var key = new JObject { ["writeContextId"] = f.Ops.IssueWriteContext(subject), ["requestId"] = "development-node" };
            var args = new JObject { ["submissionKey"] = key.DeepClone(),
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                ["entityIndex"] = 12, ["entityVersion"] = 8, ["expectedPointCost"] = 3 };
            using (var observer = await f.Connect("observer", f.ObserverToken))
            {
                await Send(observer, f.Limits, "read-cannot-purchase", capability, args);
                Check((string?)(await ReadAny(observer, f.Limits))["code"] == "UNAUTHORIZED", "Read cannot purchase a development node");
            }
            string id;
            using (var writer = await f.Connect())
            {
                await Send(writer, f.Limits, "purchase-development", capability, args);
                var accepted = ContractCodec.DecodeSaveCreateResult((await Read(writer, f.Limits, capability))["result"]!);
                id = accepted.OperationId;
                Check(accepted.SubmissionKey.RequestId == "development-node", "purchase admission preserves the original key");
            }
            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Development unlock cannot save the city.");
            Task<DevelopmentUnlockFinished> Purchase(string operationId, WorldContextSnapshot source, DevelopmentUnlockTarget target, Action<Action> enter)
            {
                Check(source.Generation == scope.Generation && target.EntityIndex == 12 && target.EntityVersion == 8 && target.ExpectedPointCost == 3,
                    "the executor receives the same quote, scope and entity version");
                enter(() => calls++);
                return Task.FromResult(new DevelopmentUnlockFinished(operationId, SubmissionKnowledge.Submitted,
                    "DEVELOPMENT_UNLOCK_VERIFIED", new DevelopmentPointReadback(9, 6), unlocked: true));
            }
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(new(noSave, developmentUnlock: Purchase));
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(new(noSave, developmentUnlock: Purchase));
            await Program.MustComplete(f.Ops.DrainAsync(id));
            using var reader = await f.Connect("observer", f.ObserverToken);
            await Send(reader, f.Limits, "original-unlock", "operations.get", new JObject {
                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() }
            });
            var response = ContractCodec.DecodeOperationLookupV43((await Read(reader, f.Limits, "operations.get"))["result"]!).Result as OperationLookupV43ResultLive;
            Check(calls == 1 && response?.Lookup is OperationLookupV43ResultLiveLookupDevelopmentUnlockFound found &&
                found.OperationId == id && found.Receipt?.Unlocked == true && found.Receipt.Points?.After == 6 && found.Receipt.Points.Before == 9 &&
                found.State == "succeeded" && found.Durability == "durable", "Read recovers the original durable debit and unlock after reconnect");
        }

        private static async Task CheckLandPurchasePort()
        {
            Program.Stage = "authenticated land purchase preserves the original quote and result";
            const string capability = "progression.land.purchase";
            using var f = new Fixture(withSaves: true);
            var subject = f.Grants.Read("probe")!;
            var scope = f.Context.Read();
            var key = new JObject { ["writeContextId"] = f.Ops.IssueWriteContext(subject), ["requestId"] = "quote-purchase" };
            string fingerprint = new string('e', 64);
            var args = new JObject { ["submissionKey"] = key.DeepClone(),
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId,
                    ["generation"] = scope.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                ["selectionFingerprint"] = fingerprint, ["tileCount"] = 2, ["expectedCost"] = 1200, ["expectedUpkeepChange"] = -13 };
            using (var observer = await f.Connect("observer", f.ObserverToken))
            {
                await Send(observer, f.Limits, "read-cannot-buy-land", capability, args);
                Check((string?)(await ReadAny(observer, f.Limits))["code"] == "UNAUTHORIZED", "Read cannot settle a land quote");
            }
            string id;
            using (var writer = await f.Connect())
            {
                var invalid = (JObject)args.DeepClone();
                invalid["selectionFingerprint"] = new string('E', 64);
                await Send(writer, f.Limits, "bad-fingerprint", capability, invalid);
                Check((string?)(await ReadAny(writer, f.Limits))["code"] == "INVALID_ARGUMENT", "noncanonical fingerprint is rejected before admission");
                var stale = (JObject)args.DeepClone();
                stale["scope"]!["generation"] = (scope.Generation + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                await Send(writer, f.Limits, "wrong-save", capability, stale);
                Check((string?)(await ReadAny(writer, f.Limits))["code"] == "STALE_CONTEXT", "a quote for another loaded generation is rejected");
                await Send(writer, f.Limits, "buy-land", capability, args);
                var accepted = ContractCodec.DecodeSaveCreateResult((await Read(writer, f.Limits, capability))["result"]!);
                id = accepted.OperationId;
                Check(accepted.SubmissionKey.RequestId == "quote-purchase", "purchase admission preserves the original key");
            }
            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Buying land must not save the city.");
            LandPurchaseFinished Purchase(string operationId, WorldContextSnapshot source, LandPurchaseTarget target, Action<Action> enter)
            {
                Check(source.Generation == scope.Generation && target.SelectionFingerprint == fingerprint && target.TileCount == 2 &&
                    target.ExpectedCost == 1200 && target.ExpectedUpkeepChange == -13, "the native port receives the same priced selection");
                enter(() => calls++);
                return new LandPurchaseFinished(operationId, SubmissionKnowledge.Submitted, "LAND_PURCHASE_VERIFIED",
                    new LandPurchaseEvidence(9000, 7800, 3, 1, 2), purchased: true);
            }
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(new(noSave, landPurchase: Purchase));
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(new(noSave, landPurchase: Purchase));
            await Program.MustComplete(f.Ops.DrainAsync(id));
            using var reader = await f.Connect("observer", f.ObserverToken);
            await Send(reader, f.Limits, "original-land-purchase", "operations.get", new JObject {
                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() }
            });
            var lookup = ContractCodec.DecodeOperationLookupV43((await Read(reader, f.Limits, "operations.get"))["result"]!).Result as OperationLookupV43ResultLive;
            Check(calls == 1 && lookup?.Lookup is OperationLookupV43ResultLiveLookupLandPurchaseFound land &&
                land.OperationId == id && land.State == "succeeded" && land.Durability == "durable" &&
                land.Receipt is { Purchased: true, Evidence: { CashBefore: 9000, CashAfter: 7800, PermitsBefore: 3, PermitsAfter: 1, OwnedTiles: 2 } },
                "reconnect and original key return the same durable cash, permits and ownership receipt");
        }

        private static async Task CheckScheduledReopenPort()
        {
            foreach (string scenario in new[] { "selected", "exact", "menu", "menu-stale", "changed-bytes", "stale", "native-false",
                "replace-before-settle", "version-mismatch", "continue-ready", "continue-local", "continue-replaced", "continue-wrong-city",
                "cloud-menu", "cloud-ready", "cloud-replaced", "reference-menu", "reference-ready", "reference-replaced" })
            using (var f = new Fixture(withSaves: true))
            using (var client = await f.Connect())
            {
                Program.Stage = "scheduled reopen through authenticated pipe: " + scenario;
                bool cloud = scenario.StartsWith("cloud-", StringComparison.Ordinal);
                bool reference = scenario.StartsWith("reference-", StringComparison.Ordinal);
                bool guardedCloud = cloud && scenario != "cloud-ready";
                bool selected = scenario == "selected" || cloud || reference;
                bool continuing = scenario.StartsWith("continue-", StringComparison.Ordinal);
                bool fromMenu = scenario == "menu" || scenario == "menu-stale" || scenario == "selected" ||
                    scenario == "cloud-menu" || scenario == "reference-menu" || continuing;
                bool stale = scenario == "stale" || scenario == "menu-stale";
                bool versionMismatch = scenario == "version-mismatch";
                bool candidateChanged = scenario is "continue-replaced" or "cloud-replaced" or "reference-replaced";
                bool wrongCity = scenario == "continue-wrong-city";
                bool replaced = scenario == "replace-before-settle";
                bool proven = scenario == "exact" || scenario == "menu" || selected && !candidateChanged ||
                    replaced || scenario == "continue-ready" || scenario == "continue-local";
                bool packageProof = proven && !cloud && !reference && (!continuing || scenario == "continue-local");
                if (fromMenu) f.Context.EnterMenu();
                var world = f.Context.Read();
                var subject = f.Grants.Read("probe")!;
                await Send(client, f.Limits, "scope", "system.context", new JObject());
                var scope = (await Read(client, f.Limits, "system.context"))["result"]!;
                var generationText = (string?)(fromMenu ? scope["menuGeneration"] : scope["world"]?["generation"]);
                Check(generationText == world.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                    (fromMenu ? scope["world"]?.Type == JTokenType.Null : scope["menuGeneration"]?.Type == JTokenType.Null),
                    "menu and ready report the generation from the corresponding native scope");
                var scopeRequest = new JObject { ["instanceId"] = scope["instanceId"], ["generation"] = generationText };
                await Send(client, f.Limits, "issue", "tasks.context.issue", scopeRequest);
                var issued = ContractCodec.DecodeTaskWriteContext((await Read(client, f.Limits, "tasks.context.issue"))["result"]!);
                var key = new SubmissionKey(issued.WriteContextId, "reopen");
                string asset = new string('1', 32), sha = new string('b', 64);
                string candidateVersion = new string('d', 64);
                string? cloudStorage = null, listedCloudVersion = null, listedReferenceVersion = null;
                if (selected)
                {
                    const string sameDisplayName = "港区 B+C %20";
                    await Send(client, f.Limits, "choose-save", "saves.list", new JObject { ["cursor"] = JValue.CreateNull(), ["limit"] = 2 });
                    SaveListReadBroker.CaptureWork? listWork = null;
                    await WaitUntil(() => f.SaveList!.TryClaim(out listWork));
                    f.SaveList!.Complete(listWork!, new SaveListCapture(listWork!.Scope, new string('d', 32), 0, null, new List<SaveListResultV4PageEntriesItem> {
                        new SaveListResultV4PageEntriesItem { MetadataAssetId = new string(cloud || reference ? '3' : '2', 32), DisplayName = sameDisplayName,
                            CityName = "Same city name", CityId = "first-city" },
                        new SaveListResultV4PageEntriesItem { MetadataAssetId = new string('3', 32), DisplayName = sameDisplayName,
                            CityName = "Same city name", CityId = "second-city", ReadOnly = true, CloudStorage = cloud ? "Steam" : null,
                            CloudCandidateVersion = cloud ? candidateVersion : null,
                            ReferenceCandidateVersion = reference ? new Optional<string?>(candidateVersion) : default,
                            LastModified = "2026-12-01T08:00:00.0000000" } }));
                    var rows = (await Read(client, f.Limits, "saves.list"))["result"]!["entries"]!;
                    Check((string?)rows[0]!["displayName"] == sameDisplayName && (string?)rows[1]!["displayName"] == sameDisplayName,
                        "both save labels retain Unicode, spaces, literal plus and literal percent sequences");
                    asset = (string)rows[1]!["metadataAssetId"]!;
                    cloudStorage = (string?)rows[1]!["cloudStorage"];
                    listedCloudVersion = (string?)rows[1]!["cloudCandidateVersion"];
                    listedReferenceVersion = (string?)rows[1]!["referenceCandidateVersion"];
                    Check(asset == new string('3', 32) && (string?)rows[0]!["cityId"] == "first-city" &&
                        (string?)rows[1]!["cityId"] == "second-city" && (string?)rows[1]!["lastModified"] == "2026-12-01T08:00:00.0000000" &&
                        (bool?)rows[0]!["readOnly"] == false && (bool?)rows[1]!["readOnly"] == true &&
                        rows[0]!["cloudStorage"]?.Type == JTokenType.Null && cloudStorage == (cloud ? "Steam" : null) &&
                        rows[0]!["cloudCandidateVersion"]?.Type == JTokenType.Null && listedCloudVersion == (cloud ? candidateVersion : null) &&
                        rows[0]!["referenceCandidateVersion"] == null && listedReferenceVersion == (reference ? candidateVersion : null),
                        "the list retains native storage, candidate version and read-only status for copies sharing an asset ID");
                }
                string activeCloudVersion = cloud && candidateChanged ? new string('e', 64) : candidateVersion;
                var boundVersion = continuing ? LoadTarget.NativeContinue(asset, candidateVersion) :
                    cloudStorage != null ? LoadTarget.SelectedCloudSave(asset, cloudStorage, activeCloudVersion) :
                    reference ? LoadTarget.SelectedReferenceSave(asset, listedReferenceVersion!) :
                    LoadTarget.ExactLocalSave(asset, sha, 4096);
                var target = cloudStorage != null ? LoadTarget.SelectedCloudSave(asset, cloudStorage, guardedCloud ? listedCloudVersion : null) :
                    reference ? boundVersion :
                    selected ? LoadTarget.SelectedLocalSave(asset) : boundVersion;
                var keyJson = new JObject { ["writeContextId"] = key.WriteContextId, ["requestId"] = key.RequestId };
                var arguments = new JObject { ["submissionKey"] = keyJson, ["metadataAssetId"] = asset };
                if (continuing) arguments["candidateVersion"] = candidateVersion;
                else arguments["fingerprint"] = selected ? JValue.CreateNull() : new JObject { ["bytes"] = 4096, ["sha256"] = sha };
                string capability = continuing ? "saves.continue" : "saves.reopen";
                if (reference)
                {
                    arguments["referenceCandidateVersion"] = listedReferenceVersion;
                    using var readOnly = await f.Connect("observer", f.ObserverToken);
                    await Send(readOnly, f.Limits, "read-only-reference-load", capability, arguments);
                    Check((string?)(await ReadAny(readOnly, f.Limits))["code"] == "UNAUTHORIZED", "opening a reference needs Control");
                    var invalid = (JObject)arguments.DeepClone();
                    invalid["cloudStorage"] = "Steam";
                    await Send(client, f.Limits, "mixed-reference-source", capability, invalid);
                    Check((string?)(await ReadAny(client, f.Limits))["code"] == "INVALID_ARGUMENT",
                        "a reference version cannot be sent with another source selector");
                }
                if (cloudStorage != null)
                {
                    arguments["cloudStorage"] = cloudStorage;
                    if (guardedCloud) arguments["cloudCandidateVersion"] = listedCloudVersion;
                    using (var readOnly = await f.Connect("observer", f.ObserverToken))
                    {
                        await Send(readOnly, f.Limits, "read-only-cloud-load", capability, arguments);
                        Check((string?)(await ReadAny(readOnly, f.Limits))["code"] == "UNAUTHORIZED",
                            "cloud loading still requires Control at the private pipe");
                    }
                    var invalid = (JObject)arguments.DeepClone();
                    invalid["fingerprint"] = new JObject { ["bytes"] = 4096, ["sha256"] = sha };
                    await Send(client, f.Limits, "cloud-with-local-proof", capability, invalid);
                    Check((string?)(await ReadAny(client, f.Limits))["code"] == "INVALID_ARGUMENT", "a local fingerprint cannot select cloud bytes");
                    if (guardedCloud)
                    {
                        invalid = (JObject)arguments.DeepClone();
                        invalid.Remove("cloudStorage");
                        await Send(client, f.Limits, "missing-cloud-provider", capability, invalid);
                        Check((string?)(await ReadAny(client, f.Limits))["code"] == "INVALID_ARGUMENT", "a cloud candidate needs its selected provider");
                    }
                }
                await Send(client, f.Limits, "load", capability, arguments);
                string id = ContractCodec.DecodeSaveCreateResult((await Read(client, f.Limits, capability))["result"]!).OperationId;
                await Send(client, f.Limits, "same-key", capability, arguments);
                Check((string?)(await Read(client, f.Limits, capability))["result"]?["operationId"] == id,
                    "a scheduled load retry retains the original operation");
                var mismatch = (JObject)arguments.DeepClone();
                if (continuing) mismatch["candidateVersion"] = new string('c', 64);
                else if (guardedCloud) mismatch["cloudCandidateVersion"] = new string('c', 64);
                else if (reference) mismatch["referenceCandidateVersion"] = new string('c', 64);
                else if (cloud) mismatch.Remove("cloudStorage");
                else mismatch["fingerprint"] = new JObject { ["bytes"] = 4097, ["sha256"] = sha };
                await Send(client, f.Limits, "different-version", capability, mismatch);
                Check((string?)(await ReadAny(client, f.Limits))["code"] == "IDEMPOTENCY_CONFLICT", "load identity includes the confirmed version");
                var save = new JObject { ["submissionKey"] = new JObject { ["writeContextId"] = key.WriteContextId, ["requestId"] = "save" },
                    ["name"] = "Other save", ["maximumBytes"] = 4096 };
                await Send(client, f.Limits, "same-slot", "saves.create", save);
                Check((string?)(await ReadAny(client, f.Limits))["code"] == (fromMenu ? "CONTEXT_UNAVAILABLE" : "OPERATION_ADMISSION_BUSY"),
                    "menu context does not create saves and ready save shares the reopen slot");
                if (fromMenu)
                {
                    await Send(client, f.Limits, "menu-task", "tasks.create", new JObject {
                        ["submissionKey"] = new JObject { ["writeContextId"] = key.WriteContextId, ["requestId"] = "task" },
                        ["goal"] = new JObject { ["kind"] = "statedIntent", ["title"] = "Menu task", ["requestText"] = "Should be refused",
                            ["constraintsText"] = new JArray(), ["acceptanceText"] = new JArray() } });
                    Check((string?)(await ReadAny(client, f.Limits))["code"] == "CONTEXT_UNAVAILABLE",
                        "menu context cannot register a task requiring a ready world");
                }

                var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseNativeResources = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                int preparations = 0, invocations = 0;
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(new(NoSave, Prepare));
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(new(NoSave, Prepare));
                f.Ops.AdvanceScheduledOperation(new(NoSave, Prepare));
                Check(preparations == 1 && invocations == 0, "at most one preparation and no native invocation before proof");
                if (stale) f.Context.EnterMenu();
                release.SetResult(true);
                if (scenario == "native-false")
                {
                    try
                    {
                        await WaitUntil(() => f.Ops.Lookup(id, subject).State == "failed" && f.Ops.Lookup(id, subject).Durability == "durable");
                        await Send(client, f.Limits, "still-held", "saves.create", save);
                        Check((string?)(await ReadAny(client, f.Limits))["code"] == "OPERATION_ADMISSION_BUSY", "durable failure cannot release an adapter still holding its file and queue");
                    }
                    finally { releaseNativeResources.TrySetResult(true); }
                }
                await Program.MustComplete(f.Ops.DrainAsync(id));
                await Send(client, f.Limits, "reopen-result", "operations.get", new JObject {
                    ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = keyJson.DeepClone() } });
                var lookup = (await Read(client, f.Limits, "operations.get"))["result"]?["result"]?["lookup"];
                Check((string?)lookup?["operationId"] == id && (string?)lookup?["durability"] == "durable", "original key retrieves the durable reopen result");
                Check(stale || versionMismatch || candidateChanged ? invocations == 0 && (bool?)lookup?["mayHaveApplied"] == false :
                    invocations == 1 && (bool?)lookup?["load"]?["loadReturnValue"] == (scenario != "native-false"),
                    "an unstarted load rejects without invocation and a physical load retains its actual boolean");
                string reason = stale ? (fromMenu ? "LOAD_CONTEXT_CHANGED" : "COMMIT_GUARD_REJECTED") : versionMismatch ? "LOAD_VERSION_MISMATCH" :
                    candidateChanged ? "LOAD_TARGET_CHANGED" :
                    wrongCity ? "LOADED_PLAYTHROUGH_MISMATCH" :
                    scenario == "native-false" ? "LOAD_RETURNED_FALSE" : proven ? "TARGET_READY_PROVEN" : "TARGET_READY_UNPROVEN";
                Check((string?)lookup?["reasonCode"] == reason, "original-key query reports the observed load outcome");
                Check((bool?)lookup?["load"]?["historicalCompletionProven"] == proven,
                    "only the confirmed load proves historical completion");
                if (proven)
                    Check((string?)lookup?["load"]?["observationEnd"] == "open",
                        "normal completion does not record an interruption of the ready observation");
                if (wrongCity)
                    Check((string?)lookup?["state"] == "unknown" && (bool?)lookup?["mayHaveApplied"] == true &&
                        (bool?)lookup?["load"]?["correlatedTargetReady"] == false,
                        "loading an unexpected playthrough preserves uncertainty without undoing the native result");
                if (continuing || cloud || reference)
                {
                    var published = HistoryProjection.FromConfirmedPrefix(f.Journal.CaptureConfirmedPrefix()!, "probe",
                        Program.ProductVersion, world.InstanceId, new string('c', 64), 123);
                    var reopened = HistoryProjection.FromContract(ContractCodec.DecodeOperationHistoryCheckpointV37(
                        ContractCodec.EncodeOperationHistoryCheckpointV37(published.ToCurrentContract())));
                    Check(reopened.Records.Single().ReasonCode == reason, "native save loading preserves its original terminal reason in published history");
                }
                if (selected && !candidateChanged)
                {
                    var persisted = f.Journal.CaptureConfirmedPrefix()!.Records.Select(row => row.Entry).OfType<NativeTerminated>().Single().BoundTarget;
                    Check(persisted != null && persisted.SameIdentity(boundVersion) && persisted.ContentVersion == boundVersion.ContentVersion,
                        "the actual selected storage and version are recorded in the native terminal");
                }
                if (fromMenu && !candidateChanged)
                {
                    await Send(client, f.Limits, "old-menu-observation", "tasks.context.issue", scopeRequest);
                    Check((string?)(await ReadAny(client, f.Limits))["code"] == "STALE_CONTEXT",
                        "the old menu generation cannot issue a write context after a transition");
                    var newRequest = (JObject)arguments.DeepClone();
                    newRequest["submissionKey"]!["requestId"] = "fresh-key-stale-scope";
                    await Send(client, f.Limits, "old-context-new-request", capability, newRequest);
                    Check((string?)(await ReadAny(client, f.Limits))["code"] == "STALE_CONTEXT",
                        "a previously issued menu context cannot admit a new load after a transition");
                }

                using (var reader = await f.Connect("observer", f.ObserverToken))
                {
                    await Send(reader, f.Limits, "load-source", "system.context", new JObject());
                    var current = (await Read(reader, f.Limits, "system.context"))["result"]!["world"];
                    var fingerprint = current?.Type == JTokenType.Object ? current["sourceSaveFingerprint"] : null;
                    Check(packageProof && !replaced
                        ? (string?)current!["sourceSaveAssetId"] == asset && (long?)fingerprint?["bytes"] == 4096 && (string?)fingerprint?["sha256"] == sha
                        : fingerprint == null || fingerprint.Type == JTokenType.Null,
                        "a new Read connection sees only the verified fingerprint of the current load");
                    if ((continuing || cloud || reference) && proven && !packageProof)
                        Check((string?)current!["sourceSaveAssetId"] == asset &&
                            (string?)current["sourceSaveProviderId"] == (reference ? LoadTarget.ReferenceProviderId : LoadTarget.CloudProviderId("Steam")) &&
                            fingerprint?.Type == JTokenType.Null,
                            "the new scope distinguishes reference and cloud sources without a local package fingerprint");
                    if (scenario is "cloud-menu" or "continue-ready")
                        Check((string?)current!["cityId"] == "actual-loaded-city",
                            "a reconnect reads the confirmed playthrough even after native metadata becomes unavailable");
                    if (wrongCity)
                        Check((string?)current!["cityId"] == "different-city" && current["sourceSaveAssetId"]?.Type == JTokenType.Null,
                            "a reconnect retains the independently observed city and no binding to the requested save");
                    if (packageProof && !replaced)
                    {
                        long next = f.Context.EnterLoading();
                        Check(f.Context.ObserveReady(next, sourceSaveAssetId: asset, sourceSaveProviderId: "local"), "the same asset opens a new scope");
                        await Send(reader, f.Limits, "asset-only", "system.context", new JObject());
                        var reload = (await Read(reader, f.Limits, "system.context"))["result"]!["world"]!;
                        Check((string?)reload["sourceSaveAssetId"] == asset && reload["sourceSaveFingerprint"]?.Type == JTokenType.Null,
                            "manual reload of a reused asset ID does not inherit a prior package proof");
                    }
                }

                async Task<LoadReadyObservation?> Prepare(LoadTarget requested, Action requirePreparationCurrent, Func<INativeLoadPort, bool> enter)
                {
                    requirePreparationCurrent();
                    preparations++;
                    Check(requested.SameIdentity(target) && requested.ContentVersion == target.ContentVersion, "scheduled loader gets the original selection and version mode");
                    await release.Task;
                    // Keep the ready-stale case at the atomic boundary to cover that race separately.
                    if (fromMenu) requirePreparationCurrent();
                    if (versionMismatch) throw new OperationRejectedException("LOAD_VERSION_MISMATCH");
                    if (cloud ? requested.ContentVersion != null && requested.ContentVersion != activeCloudVersion : candidateChanged)
                        throw new OperationRejectedException("LOAD_TARGET_CHANGED");
                    string? transition = null;
                    long generation = 0;
                    if (!enter(new NativeLoadGate(world.InstanceId, intent =>
                    {
                        transition = intent.TransitionId;
                        invocations++;
                        if (scenario != "native-false") generation = f.Context.EnterLoading();
                        return NativeLoadInvocation.Started(Task.FromResult(scenario != "native-false"), boundVersion);
                    }))) return null;
                    if (scenario == "native-false") { await releaseNativeResources.Task; return null; }
                    if (wrongCity)
                    {
                        Check(f.Context.ObserveReady(generation, cityId: "different-city"), "the world independently reached a different ready city");
                        throw new OperationRejectedException("LOADED_PLAYTHROUGH_MISMATCH");
                    }
                    var actual = proven ? boundVersion : LoadTarget.ExactLocalSave(asset, new string('c', 64), 4096);
                    string provider = reference ? LoadTarget.ReferenceProviderId :
                        cloud || continuing && !packageProof ? LoadTarget.CloudProviderId("Steam") : "local";
                    WorldContextSnapshot? loaded;
                    if (scenario is "cloud-menu" or "continue-ready")
                    {
                        Check(f.Context.ObserveReady(generation) && f.Context.Read().SourceSaveAssetId == null,
                            "the general observer can report ready after the native loader releases selected metadata");
                        loaded = f.Context.ObserveLoadedSave(world, generation, asset, provider, "actual-loaded-city");
                        Check(loaded != null, "the load evidence identifies the city and cloud provider without rereading the package");
                    }
                    else
                    {
                        Check(f.Context.ObserveReady(generation, sourceSaveAssetId: asset, sourceSaveProviderId: provider),
                            "the fixture reports the new ready generation and its actual save provider");
                        loaded = f.Context.Read();
                    }
                    var ready = new LoadReadyObservation(loaded!, actual, transition,
                        continuing && packageProof ? new LocalSaveVersion(asset, 4096, sha) : null);
                    if (replaced) Check(f.Context.ObserveReady(f.Context.EnterLoading(), sourceSaveAssetId: asset, sourceSaveProviderId: "local"),
                        "a replacement completes before the original load receipt is delivered");
                    return ready;
                }

                Task<SaveOperationFinished> NoSave(string op, LocalSaveTarget name, SaveCommitPort enter)
                    => throw new InvalidOperationException("Reopen entered the save executor.");
            }
        }

        private static async Task CheckScheduledNewGamePort()
        {
            Program.Stage = "new game uses the ordinary load slot and original receipt";
            const string capability = "game.new";
            using var f = new Fixture(withSaves: true);
            using var client = await f.Connect();
            var subject = f.Grants.Read("probe")!;
            var arguments = new JObject
            {
                ["submissionKey"] = new JObject { ["writeContextId"] = f.Ops.IssueWriteContext(subject), ["requestId"] = "start" },
                ["metadataAssetId"] = new string('a', 32), ["dataAssetId"] = new string('b', 32),
                ["configuration"] = new JObject { ["cityName"] = "Harbor", ["themeId"] = JValue.CreateNull(), ["modeId"] = "Normal",
                    ["leftHandTraffic"] = true, ["naturalDisasters"] = false }
            };
            await Send(client, f.Limits, "ready-new", capability, arguments);
            Check((string?)(await ReadAny(client, f.Limits))["code"] == "CONTEXT_UNAVAILABLE",
                "the menu operation does not displace an active city");

            f.Context.EnterMenu();
            var scope = f.Context.Read();
            arguments["submissionKey"]!["writeContextId"] = f.Ops.IssueTaskWriteContext(subject, scope.InstanceId, scope.Generation);
            await Send(client, f.Limits, "menu-new", capability, arguments);
            string operation = ContractCodec.DecodeSaveCreateResult((await Read(client, f.Limits, capability))["result"]!).OperationId;
            var changed = (JObject)arguments.DeepClone();
            changed["configuration"]!["naturalDisasters"] = true;
            await Send(client, f.Limits, "different-settings", capability, changed);
            Check((string?)(await ReadAny(client, f.Limits))["code"] == "IDEMPOTENCY_CONFLICT",
                "the original key cannot change the new city settings");

            int invocations = 0;
            var nativeCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            await Program.MustComplete(f.Ops.DrainAsync(operation));
            f.Ops.AdvanceScheduledOperation(new(NoSave, LoadNewGame));
            await Program.MustComplete(f.Ops.DrainAsync(operation));
            try
            {
                f.Ops.AdvanceScheduledOperation(new(NoSave, LoadNewGame));
                Check(f.Context.Read().State == "ready" && f.Ops.Lookup(operation, subject).State == "running",
                    "a ready city still waits for the native task result");
            }
            finally { nativeCompletion.TrySetResult(true); }
            await Program.MustComplete(f.Ops.DrainAsync(operation));
            await Send(client, f.Limits, "new-result", "operations.get", new JObject
            {
                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = arguments["submissionKey"]!.DeepClone() }
            });
            var lookup = (await Read(client, f.Limits, "operations.get"))["result"]?["result"]?["lookup"];
            Check(invocations == 1 && (string?)lookup?["operationId"] == operation &&
                (string?)lookup?["reasonCode"] == "TARGET_READY_PROVEN" &&
                (string?)lookup?["load"]?["observationEnd"] == "open" &&
                f.Context.Read().State == "ready" && f.Context.Read().SourceSaveAssetId == null,
                "the original receipt proves a new generation without a source save");

            Task<LoadReadyObservation?> LoadNewGame(LoadTarget target, Action requirePreparationCurrent, Func<INativeLoadPort, bool> enter)
            {
                requirePreparationCurrent();
                Check(target is { IsNativeNewGame: true, NewGame: { CityName: "Harbor", ThemeId: null,
                    ModeId: "Normal", LeftHandTraffic: true, NaturalDisasters: false } }, "the dispatcher delivers the frozen settings");
                long generation = 0;
                string? transition = null;
                if (!enter(new NativeLoadGate(scope.InstanceId, intent =>
                {
                    invocations++;
                    transition = intent.TransitionId;
                    generation = f.Context.EnterLoading();
                    return NativeLoadInvocation.Started(nativeCompletion.Task, target);
                }))) return Task.FromResult<LoadReadyObservation?>(null);
                Check(f.Context.ObserveReady(generation, "new-city"), "the fixture opens a fresh unsaved city");
                return Task.FromResult<LoadReadyObservation?>(new LoadReadyObservation(f.Context.Read(), target, transition));
            }

            Task<SaveOperationFinished> NoSave(string op, LocalSaveTarget save, SaveCommitPort enter) =>
                throw new InvalidOperationException("A new game must use the load slot.");
        }

        private static async Task CheckContinueGamePort()
        {
            Program.Stage = "native Continue previews are read-only and tied to the observed scope";
            const string capability = "saves.continue.get";
            using var f = new Fixture(withSaves: true);
            using var client = await f.Connect("observer", f.ObserverToken);
            var broker = f.ContinueGame!;
            long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
            f.Context.EnterMenu();
            var saved = await Capture("continue-autosave", scope => new ContinueGameResultV6SavedGame
            {
                Kind = "savedGame",
                Scope = new ContinueGameResultV6SavedGameScope { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString(), GameState = "menu" },
                Save = new ContinueGameResultV6SavedGameSave
                {
                    MetadataAssetId = new string('a', 32), DisplayName = "Autosave 3", CityId = "city-a", CityName = "City A", MapName = "Map A",
                    AutoSave = true, ReadOnly = true, Storage = "cloud", CloudStorage = "Steam",
                    LastModified = "2026-12-01T08:00:00.0000000", Population = 1200, Treasury = -100,
                    SimulationDate = new ContinueGameResultV6SavedGameSaveSimulationDate { Year = 2026, DayOfYear = 131, Hour = 9, Minute = 17 },
                    ContentReady = false, CandidateVersion = null, VersionUnavailableReason = "LAST_SAVE_READ_ONLY"
                }
            });
            Check(saved is ContinueGameResultV6SavedGame { Save: { AutoSave: true, ReadOnly: true, Storage: "cloud", CloudStorage: "Steam",
                CityId: "city-a", CityName: "City A", Population: 1200, Treasury: -100,
                ContentReady: false, SimulationDate: { DayOfYear: 131 }, CandidateVersion: null, VersionUnavailableReason: "LAST_SAVE_READ_ONLY" } },
                "the stock auto-save candidate retains its identity and rule blocking Continue");

            var none = await Capture("continue-none", NoLastSave);
            Check(none is ContinueGameResultV6None { Reason: "NO_LAST_SAVE" }, "a later read in the same menu samples the current candidate");
            var stale = await Capture("continue-stale", NoLastSave, replace: true);
            Check(stale is ContinueGameResultV6Unavailable { Reason: "SCOPE_CHANGED" }, "a changed loading scope invalidates the menu observation");

            await Send(client, f.Limits, "continue-loading", capability, new JObject());
            Check(await ReadPreview() is ContinueGameResultV6Unavailable { Reason: "LOADING" }, "loading reports no prior candidate");
            f.Context.ObserveReady(f.Context.Read().Generation, "city-b");

            var running = await Capture("continue-running", Running);
            Check(running is ContinueGameResultV6RunningGame { CityId: "city-b", SourceSaveAssetId: null, SourceSaveProviderId: null, SelectedSimulationSpeed: 0 },
                "a paused session without a source file keeps its current city identity");
            Check(f.Context.ObserveReady(f.Context.EnterLoading(), "city-b", new string('e', 32), "cloud:Steam"),
                "the later ready load identifies a cloud source without sharing previous scope");
            Check(await Capture("continue-running-cloud", Running) is ContinueGameResultV6RunningGame { SourceSaveProviderId: "cloud:Steam" },
                "the running preview reports the current provider");

            static ContinueGameResultV6 Running(WorldContextSnapshot scope) => new ContinueGameResultV6RunningGame
            {
                Kind = "runningGame",
                Scope = new ContinueGameResultV6RunningGameScope { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString(), GameState = "ready" },
                CityId = scope.CityId, CityName = "City B", MapName = "Map B", SourceSaveAssetId = scope.SourceSaveAssetId,
                SourceSaveProviderId = scope.SourceSaveProviderId, SelectedSimulationSpeed = 0
            };
            using (var writer = await f.Connect())
            {
                string write = f.Ops.IssueWriteContext(f.Grants.Read("probe")!);
                await Send(writer, f.Limits, "running-continue", "saves.continue", new JObject
                {
                    ["submissionKey"] = new JObject { ["writeContextId"] = write, ["requestId"] = "running-continue" },
                    ["metadataAssetId"] = new string('a', 32), ["candidateVersion"] = new string('b', 64)
                });
                Check((string?)(await ReadAny(writer, f.Limits))["code"] == "CONTEXT_UNAVAILABLE",
                    "Continue from the menu does not replace a still active city");
            }
            Check(f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through, "Continue previews create no operation or write intent");

            async Task<ContinueGameResultV6> Capture(string requestId, Func<WorldContextSnapshot, ContinueGameResultV6> result, bool replace = false)
            {
                await Send(client, f.Limits, requestId, capability, new JObject());
                ContinueGameReadBroker.CaptureWork? work = null;
                await WaitUntil(() => broker.TryClaim(out work));
                if (replace) f.Context.EnterLoading();
                broker.Complete(work!, new ContinueGameCapture(work!.Scope, result(work.Scope)));
                var reply = await ReadPreview();
                await broker.WhenIdle;
                return reply;
            }

            async Task<ContinueGameResultV6> ReadPreview() =>
                ContractCodec.DecodeContinueGameResultV6((await Read(client, f.Limits, capability))["result"]!);

            static ContinueGameResultV6 NoLastSave(WorldContextSnapshot scope) => new ContinueGameResultV6None
            {
                Kind = "none", Reason = "NO_LAST_SAVE",
                Scope = new ContinueGameResultV6NoneScope { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString(), GameState = "menu" }
            };
        }

        private static async Task CheckNetworkEdgeSearchPort()
        {
            using var f = new Fixture(withEntityReads: true);
            using var reader = await f.Connect("observer", f.ObserverToken);
            const string capability = "network.edges.search";
            var scope = f.Context.Read();
            string generation = scope.Generation.ToString();
            Program.Stage = "spatial network query uses the authenticated existing read port and keeps the complete 3D bounds";
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["bounds"] = new JObject {
                    ["min"] = new JObject { ["x"] = 12, ["y"] = 4, ["z"] = 18 },
                    ["max"] = new JObject { ["x"] = 100, ["y"] = 9, ["z"] = 118 }
                }
            };
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await Send(reader, f.Limits, "edge-box-" + attempt, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.EntityReads!.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.NetworkEdgeSearch && work.Query.Bounds?.Max.Y == 9,
                    "spatial request reaches the shared reader with its elevation range");
                if (attempt == 1) f.Context.EnterLoading();
                f.EntityReads!.Complete(work, new EntityReadCapture(scope, new NetworkEdgeSearchResultEdges {
                    Kind = "edges", Scope = new() { InstanceId = scope.InstanceId, Generation = generation },
                    Bounds = new() { Min = new() { X = 12, Y = 4, Z = 18 }, Max = new() { X = 100, Y = 9, Z = 118 } },
                    SimulationFrame = 125, PartialReason = "WORK_LIMIT",
                    Edges = new() { new() {
                        Edge = new() { Index = 32, Version = 5 }, NetworkKind = "road",
                        StartNode = new() { Index = 7, Version = 2 }, EndNode = new() { Index = 8, Version = 1 },
                        IndexedBounds = new() { Min = new() { X = 14, Y = 3, Z = 22 }, Max = new() { X = 132, Y = 8, Z = 29 } },
                        Curve = new() { ControlPoints = new() { new() { 15, 5, 25 }, new() { 50, 5, 25 },
                            new() { 75, 5, 25 }, new() { 130, 5, 25 } }, Length = 115 }
                    } }
                }));
                var result = (await Read(reader, f.Limits, capability))["result"]!;
                Check(attempt == 0 ? (int?)result["edges"]?[0]?["edge"]?["version"] == 5 &&
                    (string?)result["partialReason"] == "WORK_LIMIT" :
                    (string?)result["reason"] == "SCOPE_CHANGED" && result["edges"] == null,
                    "spatial rows retain their native identity, truncation and generation");
                await Program.MustComplete(f.EntityReads.WhenIdle);
            }
        }

        private static async Task CheckBuildingServiceDistrictsPort()
        {
            using var f = new Fixture(withEntityReads: true);
            using var reader = await f.Connect("observer", f.ObserverToken);
            const string capability = "buildings.service-districts.get";
            var scope = f.Context.Read();
            string generation = scope.Generation.ToString();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                Program.Stage = "facility district assignments bind the native roster to its exact building and load";
                string districtType = attempt == 1 ? "overlay" : "district";
                int offset = attempt == 1 ? 0 : 16;
                var query = new JObject {
                    ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                    ["building"] = new JObject { ["index"] = 20, ["version"] = 3 },
                    ["districtType"] = districtType, ["offset"] = offset
                };
                await Send(reader, f.Limits, "service-districts-" + attempt, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.EntityReads!.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.BuildingServiceDistricts && work.Query.DistrictType == districtType &&
                    work.Query.PageOffset == offset && work.Query.Index == 20 && work.Query.Version == 3,
                    "district type, offset and target reach the shared observer");
                if (attempt == 2) f.Context.EnterLoading();
                f.EntityReads!.Complete(work, new EntityReadCapture(scope, new BuildingServiceDistrictsResultServiceDistricts {
                    Kind = "serviceDistricts", Scope = new() { InstanceId = scope.InstanceId, Generation = generation },
                    Building = new() { Index = 20, Version = 3 }, DistrictType = districtType, Offset = offset,
                    SimulationFrame = 44, TotalSlots = attempt == 1 ? null : 18, NextOffset = null,
                    Entries = attempt == 1 ? new() : new() {
                        new() { Slot = 16, District = new() { Index = 21, Version = 4 } },
                        new() { Slot = 17, District = null }
                    }
                }));
                var result = (await Read(reader, f.Limits, capability))["result"]!;
                Check(attempt switch {
                    0 => (int?)result["entries"]?[0]?["district"]?["version"] == 4 &&
                         result["entries"]?[1]?["district"]?.Type == JTokenType.Null,
                    1 => result["totalSlots"]?.Type == JTokenType.Null && ((JArray?)result["entries"])?.Count == 0,
                    _ => (string?)result["reason"] == "SCOPE_CHANGED" && result["entries"] == null
                }, "district readings retain validated and unresolved slots, missing buffers and load isolation");
                await Program.MustComplete(f.EntityReads.WhenIdle);
            }
        }

        private static async Task CheckUtilityOverviewPort()
        {
            using var f = new Fixture(withEntityReads: true);
            using var reader = await f.Connect("observer", f.ObserverToken);
            const string capability = "utilities.overview.get";
            var scope = f.Context.Read();
            var generation = scope.Generation.ToString();
            var query = new JObject { ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation } };
            var sample = new JObject {
                ["kind"] = "utilities", ["scope"] = query["scope"]!.DeepClone(), ["simulationFrame"] = 129,
                ["electricity"] = new JObject {
                    ["productionCapacityKw"] = 220.4, ["demandKw"] = 260.9, ["fulfilledKw"] = 251.8,
                    ["storedKwh"] = 0.0, ["storageCapacityKwh"] = 320.0
                },
                ["electricityTrade"] = new JObject { ["importKw"] = 31.4, ["exportKw"] = 0.0 },
                ["water"] = null,
                ["waterTrade"] = new JObject { ["freshImport"] = 430, ["freshExport"] = 0, ["sewageExport"] = 1280 }
            };
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await Send(reader, f.Limits, "utility-overview-" + attempt, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.EntityReads!.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.UtilityOverview && work.Query.MatchesScope(scope),
                    "the authenticated request carries the exact loaded city scope");
                if (attempt == 1) f.Context.EnterLoading();
                f.EntityReads!.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeUtilityOverviewResult(sample)));
                var reply = (await Read(reader, f.Limits, capability))["result"]!;
                Check(attempt == 0 ? JToken.DeepEquals(sample, reply) : (string?)reply["reason"] == "SCOPE_CHANGED",
                    "the live pipe preserves power, missing water, observed trade and drops an old sample on reload");
                await Program.MustComplete(f.EntityReads.WhenIdle);
            }
        }

        private static async Task CheckUtilityEdgePort()
        {
            using var f = new Fixture(withEntityReads: true);
            using var reader = await f.Connect("observer", f.ObserverToken);
            const string capability = "utilities.edge.get";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["edge"] = new JObject { ["index"] = 50, ["version"] = 3 }, ["service"] = "electricity"
            };
            var sample = (JObject)query.DeepClone();
            sample["kind"] = "utilityEdge";
            sample["unit"] = "kW";
            sample["simulationFrame"] = 129;
            sample["startNode"] = new JObject { ["index"] = 21, ["version"] = 2 };
            sample["endNode"] = new JObject { ["index"] = 31, ["version"] = 2 };
            sample["atStart"] = new JObject { ["kind"] = "observed", ["flow"] = -31.4, ["capacity"] = 40000.0, ["flags"] = new JArray("bottleneck") };
            sample["atEnd"] = new JObject { ["kind"] = "unavailable", ["reason"] = "LINK_AMBIGUOUS" };

            for (int attempt = 0; attempt < 2; attempt++)
            {
                await Send(reader, f.Limits, "utility-edge-" + attempt, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.EntityReads!.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.UtilityEdge && work.Query.UtilityService == "electricity" &&
                    work.Query.Index == 50 && work.Query.Version == 3 && work.Query.MatchesScope(scope),
                    "utility flow binds the requested service and native edge in the loaded city");
                if (attempt == 0)
                {
                    var second = (JObject)query.DeepClone();
                    second["service"] = "sewage";
                    using var conflict = f.EntityReads!.Capture(ContractCodec.DecodeUtilityEdgeQuery(second));
                    Check(conflict.Completion.IsCompleted && (string?)conflict.Completion.Result["reason"] == "BUSY",
                        "a different utility service cannot share an occupied capture on the same edge");
                }
                else f.Context.EnterLoading();
                f.EntityReads!.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeUtilityEdgeResult(sample)));
                var reply = (await Read(reader, f.Limits, capability))["result"]!;
                Check(attempt == 0 ? JToken.DeepEquals(sample, reply) : (string?)reply["reason"] == "SCOPE_CHANGED",
                    "the pipe preserves the signed and unavailable ports and drops the prior city's readings");
                await Program.MustComplete(f.EntityReads.WhenIdle);
            }
        }

        private static async Task CheckUtilityFacilityPort()
        {
            using var f = new Fixture(withEntityReads: true);
            using var reader = await f.Connect("observer", f.ObserverToken);
            const string capability = "utilities.facility.get";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["facility"] = new JObject { ["index"] = 60, ["version"] = 3 }
            };
            var sample = (JObject)query.DeepClone();
            sample["kind"] = "utilityFacility";
            sample["simulationFrame"] = 129;
            sample["equipment"] = new JArray(
                new JObject { ["kind"] = "generator", ["capacityKw"] = 271.4, ["producedKw"] = 180.3 },
                new JObject { ["kind"] = "battery", ["capacityKwh"] = 500.0, ["storedKwh"] = 101.4, ["chargeFlowKw"] = -32.5 },
                new JObject { ["kind"] = "transformer", ["registeredCapacityKw"] = 80.0, ["netToLowVoltageKw"] = null },
                new JObject { ["kind"] = "unavailable", ["equipment"] = "waterPump", ["reason"] = "SOURCE_BUSY" });

            for (int attempt = 0; attempt < 2; attempt++)
            {
                await Send(reader, f.Limits, "utility-facility-" + attempt, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.EntityReads!.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.UtilityFacility && work.Query.Index == 60 &&
                    work.Query.Version == 3 && work.Query.MatchesScope(scope), "equipment reads bind the exact loaded facility");
                if (attempt == 1) f.Context.EnterLoading();
                f.EntityReads!.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeUtilityFacilityResult(sample)));
                var reply = (await Read(reader, f.Limits, capability))["result"]!;
                Check(attempt == 0 ? JToken.DeepEquals(sample, reply) : (string?)reply["reason"] == "SCOPE_CHANGED",
                    "capacity, signed discharge and unavailable equipment survive without carrying over into a new load");
                await Program.MustComplete(f.EntityReads.WhenIdle);
            }
        }

        private static async Task CheckUtilityOutsidePort()
        {
            using var f = new Fixture(withEntityReads: true);
            using var reader = await f.Connect("observer", f.ObserverToken);
            const string capability = "utilities.outside.list";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["outsideNetwork"] = "water", ["afterNodeIndex"] = null
            };
            var sample = new JObject {
                ["kind"] = "utilityOutside", ["scope"] = query["scope"]!.DeepClone(), ["outsideNetwork"] = "water",
                ["simulationFrame"] = 129, ["unit"] = "m3PerGameMonth", ["unresolvedOwnerCount"] = 1,
                ["nextAfterNodeIndex"] = null, ["nodes"] = new JArray(new JObject {
                    ["node"] = new JObject { ["index"] = 48, ["version"] = 3 },
                    ["flows"] = new JArray(
                        new JObject { ["direction"] = "import", ["flow"] = 400.0, ["reason"] = null },
                        new JObject { ["direction"] = "export", ["flow"] = 0.0, ["reason"] = null },
                        new JObject { ["direction"] = "sewageExport", ["flow"] = null, ["reason"] = "LINK_AMBIGUOUS" })
                })
            };
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await Send(reader, f.Limits, "utility-outside-" + attempt, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.EntityReads!.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.UtilityOutside && work.Query.PageOffset == 0 &&
                    work.Query.UtilityService == "water" && work.Query.MatchesScope(scope), "outside reads bind the network, cursor and loaded scope");
                if (attempt == 0)
                {
                    var next = (JObject)query.DeepClone();
                    next["afterNodeIndex"] = 48;
                    using var conflicting = f.EntityReads!.Capture(ContractCodec.DecodeUtilityOutsideQuery(next));
                    Check(conflicting.Completion.IsCompleted && (string?)conflicting.Completion.Result["reason"] == "BUSY",
                        "another outside cursor cannot share a capture for the first page");
                }
                else f.Context.EnterLoading();
                f.EntityReads!.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeUtilityOutsideResult(sample)));
                var reply = (await Read(reader, f.Limits, capability))["result"]!;
                Check(attempt == 0 ? JToken.DeepEquals(sample, reply) : (string?)reply["reason"] == "SCOPE_CHANGED",
                    "live-pipe outside reads preserve measured flows, unresolved owners and a stale city's rejection");
                await Program.MustComplete(f.EntityReads.WhenIdle);
            }
        }

        private static async Task CheckIndustryResourcesPort()
        {
            Program.Stage = "industry resource reads use the authenticated scoped read port";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "industry.resources.get";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["resourceName"] = "Ore"
            };
            var sample = new JObject {
                ["kind"] = "industryResources", ["scope"] = query["scope"]!.DeepClone(), ["simulationFrame"] = 49124,
                ["quantityUnit"] = "nativeResourceUnits", ["resources"] = new JArray(new JObject {
                    ["resourceName"] = "Ore", ["processingConsumedPerSimulationDay"] = 85, ["producedPerSimulationDay"] = 0,
                    ["reportedCapacityPerSimulationDay"] = 600, ["cityStored"] = null, ["outsideNetExportPerSimulationDay"] = -82
                })
            };
            await Send(observer, f.Limits, "industry-read", capability, query);
            EntityReadBroker.CaptureWork? work = null;
            await WaitUntil(() => f.EntityReads!.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.IndustryResources && work.Query.ResourceName == "Ore" && work.Query.MatchesScope(scope),
                "industry capture binds the resource and current load");
            var otherQuery = new JObject(query) { ["resourceName"] = "Metals" };
            using var conflicting = f.EntityReads!.Capture(ContractCodec.DecodeIndustryResourceQuery(otherQuery));
            Check(conflicting.Completion.IsCompleted && (string?)conflicting.Completion.Result["reason"] == "BUSY",
                "different resources cannot share a pending capture");
            using var guarded = f.Dispatcher.BeginRead(capability, "1", query, f.Observer);
            f.EntityReads.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeIndustryResourceResult(sample)));
            Check(JToken.DeepEquals(sample, (await Read(observer, f.Limits, capability))["result"]),
                "industry read preserves known zero, missing stock and signed trade on the authenticated pipe");
            await Program.MustComplete(f.EntityReads.WhenIdle);
            f.Context.EnterLoading();
            Check((string?)guarded.GetCurrentResult()["reason"] == "SCOPE_CHANGED",
                "an industry sample already encoded before a load is rejected at publication");
        }

        private static async Task CheckIndustryCompanyPort()
        {
            Program.Stage = "industry company reads keep building, company and load identities";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "industry.company.get";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["building"] = new JObject { ["index"] = 71, ["version"] = 4 },
                ["company"] = new JObject { ["index"] = 72, ["version"] = 5 }
            };
            var sample = new JObject {
                ["kind"] = "industryCompany", ["scope"] = query["scope"]!.DeepClone(), ["simulationFrame"] = 265,
                ["building"] = query["building"]!.DeepClone(), ["company"] = query["company"]!.DeepClone(), ["activity"] = "extraction",
                ["recipe"] = null, ["buildingEfficiency"] = 0.75, ["materialAvailabilityFactor"] = null,
                ["currentPurchaseCost"] = 0, ["lastClosedPurchaseCost"] = null, ["lastExtractorDailyEquivalent"] = 37
            };
            for (int attempt = 0; attempt < 3; attempt++)
            {
                await Send(observer, f.Limits, "industry-company-" + attempt, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.EntityReads!.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.IndustryCompany && work.Query.Index == 71 && work.Query.Version == 4 &&
                    work.Query.RelatedEntity == (72, 5) && work.Query.MatchesScope(scope), "the company request retains both exact entity references");
                var captured = (JObject)sample.DeepClone();
                if (attempt == 1) captured["company"]!["version"] = 6;
                if (attempt == 2) f.Context.EnterLoading();
                f.EntityReads!.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeIndustryCompanyResult(captured)));
                var reply = (await Read(observer, f.Limits, capability))["result"];
                Check(attempt == 0 ? JToken.DeepEquals(sample, reply) : (string?)reply?["reason"] == "SCOPE_CHANGED",
                    "the authenticated pipe rejects a swapped company version and a capture from the former load");
                await Program.MustComplete(f.EntityReads.WhenIdle);
            }
        }

        private static async Task CheckIndustrySupplyPort()
        {
            Program.Stage = "industry supply pagination keeps the loaded building and buyer";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "industry.supply.get";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["building"] = new JObject { ["index"] = 81, ["version"] = 2 },
                ["company"] = new JObject { ["index"] = 92, ["version"] = 7 }, ["offset"] = 16
            };
            var sample = new JObject {
                ["kind"] = "industrySupply", ["scope"] = query["scope"]!.DeepClone(), ["simulationFrame"] = 8260,
                ["building"] = query["building"]!.DeepClone(), ["company"] = query["company"]!.DeepClone(), ["quantityUnit"] = "nativeResourceUnits",
                ["lastSeller"] = null, ["lastSellerBuilding"] = null, ["purchaseSearch"] = null,
                ["offset"] = 16, ["nextOffset"] = null, ["queuedSlots"] = 19, ["vehicleSlots"] = 6, ["buyingTrucks"] = new JArray(),
                ["queuedTrips"] = new JArray(new JObject { ["slot"] = 17, ["resourceName"] = "Ore", ["scheduledPickup"] = 160,
                    ["seller"] = new JObject { ["index"] = 201, ["version"] = 1 }, ["sellerBuilding"] = null })
            };
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await Send(observer, f.Limits, "industry-supply-" + attempt, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.EntityReads!.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.IndustrySupply && work.Query.Index == 81 && work.Query.Version == 2 &&
                    work.Query.RelatedEntity == (92, 7) && work.Query.PageOffset == 16 && work.Query.MatchesScope(scope),
                    "industry supply retains the authorized scope, both references and page offset");
                if (attempt == 1) f.Context.EnterLoading();
                f.EntityReads!.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeIndustrySupplyResult(sample)));
                var reply = (await Read(observer, f.Limits, capability))["result"];
                Check(attempt == 0 ? JToken.DeepEquals(sample, reply) : (string?)reply?["reason"] == "SCOPE_CHANGED",
                    "supply page retains source evidence and rejects a capture from before loading");
                await Program.MustComplete(f.EntityReads.WhenIdle);
            }
        }

        private static async Task CheckBuildingSearchPort()
        {
            using var f = new Fixture(withEntityReads: true);
            using var reader = await f.Connect("observer", f.ObserverToken);
            const string capability = "buildings.search";
            var scope = f.Context.Read();
            string generation = scope.Generation.ToString();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["bounds"] = new JObject {
                    ["min"] = new JObject { ["x"] = 12, ["y"] = 4, ["z"] = 18 },
                    ["max"] = new JObject { ["x"] = 100, ["y"] = 9, ["z"] = 118 }
                },
                ["buildingType"] = "education"
            };
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Program.Stage = "building search binds native facility filters to the current spatial selection";
                await Send(reader, f.Limits, "building-box-" + attempt, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.EntityReads!.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.BuildingSearch && work.Query.BuildingType == "education" &&
                    work.Query.Bounds?.Max.Y == 9, "the type filter and height reach the shared observation broker");
                if (attempt == 1) f.Context.EnterLoading();
                f.EntityReads!.Complete(work, new EntityReadCapture(scope, new BuildingSearchResultV2Buildings {
                    Kind = "buildings", Scope = new() { InstanceId = scope.InstanceId, Generation = generation },
                    Bounds = new() { Min = new() { X = 12, Y = 4, Z = 18 }, Max = new() { X = 100, Y = 9, Z = 118 } },
                    BuildingType = "education", PartialReason = "WORK_LIMIT", SimulationFrame = 45,
                    Buildings = new() { new() {
                        Building = new() { Index = 17, Version = 4 }, Service = true, Garbage = false, Deathcare = false,
                        IndexedBounds = new() { Min = new() { X = 12, Y = 5, Z = 25 }, Max = new() { X = 33, Y = 11, Z = 60 } }
                    } }
                }));
                var result = (await Read(reader, f.Limits, capability))["result"]!;
                Check(attempt == 0
                        ? (int?)result["buildings"]?[0]?["building"]?["version"] == 4 &&
                          (string?)result["buildingType"] == "education" && (string?)result["partialReason"] == "WORK_LIMIT"
                        : (string?)result["reason"] == "SCOPE_CHANGED" && result["buildings"] == null,
                    "facility selections keep exact identity and completeness and are discarded when the city reloads");
                await Program.MustComplete(f.EntityReads.WhenIdle);
            }
        }

        private static async Task CheckTransportLineListPort()
        {
            Program.Stage = "transport entries use the live scope and requested page";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "transport.lines.list";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["lineOffset"] = 16
            };
            var sample = new JObject {
                ["kind"] = "transportLines", ["scope"] = query["scope"]!.DeepClone(), ["simulationFrame"] = 890,
                ["offset"] = 16, ["totalSlots"] = 17, ["nextOffset"] = null, ["entries"] = new JArray(new JObject {
                    ["slot"] = 16, ["line"] = new JObject { ["index"] = 42, ["version"] = 3 },
                    ["nativeLabel"] = "Harbour", ["number"] = 5, ["mode"] = "Ferry", ["passenger"] = true, ["cargo"] = false,
                    ["active"] = false, ["visible"] = true, ["schedule"] = "night", ["color"] = new JObject { ["red"] = 240, ["green"] = 128, ["blue"] = 32, ["alpha"] = 255 },
                    ["waypointSlots"] = 3, ["segmentSlots"] = null, ["registeredVehicleSlots"] = 0
                })
            };

            await Send(observer, f.Limits, "transport-lines", capability, query);
            EntityReadBroker.CaptureWork? work = null;
            await WaitUntil(() => f.EntityReads!.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.TransportLineList && work.Query.PageOffset == 16 && work.Query.MatchesScope(scope),
                "the line directory shares the authenticated entity reader and retains its page and scope");
            var broker = f.EntityReads!;
            using var guarded = f.Dispatcher.BeginRead(capability, "2", query, f.Observer);
            broker.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeTransportLineListResultV2(sample)));
            var result = (await Read(observer, f.Limits, capability))["result"]!;
            Check(JToken.DeepEquals(result, sample), "a configured ferry retains its exact color, schedule, missing segments and zero registration");
            await Program.MustComplete(broker.WhenIdle);

            f.Context.EnterLoading();
            Check((string?)guarded.GetCurrentResult()["reason"] == "SCOPE_CHANGED",
                "switching worlds invalidates a published line page on the send path");
        }

        private static async Task CheckTransportLineWaypointsPort()
        {
            Program.Stage = "transport waypoint enumeration on the authenticated pipe";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "transport.line.waypoints.get";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["line"] = new JObject { ["index"] = 44, ["version"] = 3 }, ["waypointOffset"] = 16
            };
            var stop = new JObject { ["index"] = 42, ["version"] = 8 };
            var sample = new JObject {
                ["kind"] = "transportLineWaypoints", ["scope"] = query["scope"]!.DeepClone(), ["line"] = query["line"]!.DeepClone(),
                ["simulationFrame"] = 207, ["offset"] = 16, ["totalSlots"] = 18, ["nextOffset"] = null, ["entries"] = new JArray(
                    new JObject { ["slot"] = 16, ["waypoint"] = new JObject { ["index"] = 60, ["version"] = 3 },
                        ["position"] = new JArray(14d, 19d, 20d), ["connectionKind"] = "transportStop", ["connectedEntity"] = stop.DeepClone(),
                        ["incomingLane"] = new JObject { ["lane"] = new JObject { ["index"] = 75, ["version"] = 3 },
                            ["curvePosition"] = 0d },
                        ["outgoingLane"] = new JObject { ["lane"] = new JObject { ["index"] = 76, ["version"] = 1 },
                            ["curvePosition"] = 1d } },
                    new JObject { ["slot"] = 17, ["waypoint"] = new JObject { ["index"] = 61, ["version"] = 2 },
                        ["position"] = null, ["connectionKind"] = "transportStop", ["connectedEntity"] = stop.DeepClone(),
                        ["incomingLane"] = null, ["outgoingLane"] = null })
            };
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Program.Stage = attempt == 0 ? "transport waypoint payload" : "transport waypoint identity mismatch";
                await Send(observer, f.Limits, "transport-waypoints-" + attempt, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.EntityReads!.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.TransportLineWaypoints && work.Query.Index == 44 && work.Query.Version == 3 &&
                    work.Query.PageOffset == 16 && work.Query.MatchesScope(scope), "route identity, scope and page reach the native observer");
                var captured = (JObject)sample.DeepClone();
                if (attempt == 1) captured["line"]!["version"] = 4;
                f.EntityReads!.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeTransportLineWaypointsResultV2(captured)));
                var reply = (await Read(observer, f.Limits, capability))["result"];
                Check(attempt == 0 ? JToken.DeepEquals(sample, reply) : (string?)reply?["reason"] == "SCOPE_CHANGED",
                    "repeated stops survive serialization and a substituted line cannot publish the page");
                await Program.MustComplete(f.EntityReads.WhenIdle);
            }
        }

        private static async Task CheckTransportLineSegmentsPort()
        {
            Program.Stage = "transport segments keep correlative native route and path state";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "transport.line.segments.get";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["line"] = new JObject { ["index"] = 44, ["version"] = 3 }, ["segmentOffset"] = 1
            };
            var sample = new JObject {
                ["kind"] = "transportLineSegments", ["scope"] = query["scope"]!.DeepClone(), ["line"] = query["line"]!.DeepClone(),
                ["simulationFrame"] = 207, ["offset"] = 1, ["totalSlots"] = 2, ["nextOffset"] = null, ["entries"] = new JArray(
                    new JObject { ["slot"] = 1, ["segment"] = new JObject { ["index"] = 93, ["version"] = 4 },
                        ["startWaypoint"] = new JObject { ["index"] = 61, ["version"] = 2 },
                        ["endWaypoint"] = new JObject { ["index"] = 60, ["version"] = 3 },
                        ["pathState"] = "failed", ["pathFlags"] = 2, ["pathSlots"] = 0 })
            };
            await Send(observer, f.Limits, "transport-segments", capability, query);
            EntityReadBroker.CaptureWork? work = null;
            await WaitUntil(() => f.EntityReads!.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.TransportLineSegments && work.Query.Index == 44 &&
                work.Query.Version == 3 && work.Query.PageOffset == 1 && work.Query.MatchesScope(scope),
                "segment request binds the specified transport line and page");
            var broker = f.EntityReads!;
            broker.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeTransportLineSegmentsResult(sample)));
            var result = (await Read(observer, f.Limits, capability))["result"]!;
            Check(JToken.DeepEquals(result, sample), "closed-loop endpoints and a native failure survive the pipe without synthesizing a path");
            await Program.MustComplete(broker.WhenIdle);
        }

        private static async Task CheckTransportSegmentPathPort()
        {
            Program.Stage = "transport path preserves ordered and reversed native lane targets";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "transport.segment.path.get";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["segment"] = new JObject { ["index"] = 93, ["version"] = 4 }, ["page"] = null
            };
            var lane = new JObject { ["index"] = 111, ["version"] = 7 };
            var sample = new JObject {
                ["kind"] = "transportSegmentPath", ["scope"] = query["scope"]!.DeepClone(), ["segment"] = query["segment"]!.DeepClone(),
                ["line"] = new JObject { ["index"] = 44, ["version"] = 3 }, ["simulationFrame"] = 211,
                ["pathState"] = "available", ["pathFlags"] = 0, ["pathRevision"] = new string('a', 80),
                ["offset"] = 0, ["totalSlots"] = 2, ["nextOffset"] = null,
                ["entries"] = new JArray(
                    new JObject { ["slot"] = 0, ["target"] = lane.DeepClone(), ["targetKind"] = "lane",
                        ["targetDelta"] = new JArray(1d, 0d), ["flags"] = 16 },
                    new JObject { ["slot"] = 1, ["target"] = lane.DeepClone(), ["targetKind"] = "lane",
                        ["targetDelta"] = new JArray(0d, 0.5d), ["flags"] = 0 })
            };
            await Send(observer, f.Limits, "transport-path", capability, query);
            EntityReadBroker.CaptureWork? work = null;
            await WaitUntil(() => f.EntityReads!.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.TransportSegmentPath && work.Query.Index == 93 &&
                work.Query.Version == 4 && work.Query.PageOffset == 0 && work.Query.PageRevision == null && work.Query.MatchesScope(scope),
                "path work retains the segment version and selected page");
            var broker = f.EntityReads!;
            broker.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeTransportSegmentPathResult(sample)));
            var result = (await Read(observer, f.Limits, capability))["result"]!;
            Check(JToken.DeepEquals(result, sample), "the two uses of one lane keep their different directions and positions");
            query["page"] = new JObject { ["offset"] = 16, ["pathRevision"] = sample["pathRevision"]!.DeepClone() };
            await Send(observer, f.Limits, "transport-path-next", capability, query);
            await WaitUntil(() => broker.TryClaim(out work));
            Check(work!.Query.PageOffset == 16 && work.Query.PageRevision == (string?)sample["pathRevision"],
                "the authenticated broker keeps the requested path revision");
            broker.Complete(work, new EntityReadCapture(scope, new TransportSegmentPathResultUnavailable {
                Kind = "unavailable", Reason = "TRANSPORT_PATH_CHANGED"
            }));
            Check((string?)(await Read(observer, f.Limits, capability))["result"]!["reason"] == "TRANSPORT_PATH_CHANGED",
                "the pipe preserves the refresh decision for a stale path cursor");
            await Program.MustComplete(broker.WhenIdle);
        }

        private static async Task CheckTransportStopLinesPort()
        {
            Program.Stage = "transport stop reports the original route slots through the authenticated pipe";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "transport.stop.lines.get";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["stop"] = new JObject { ["index"] = 93, ["version"] = 4 }, ["routeOffset"] = 0
            };
            var sample = new JObject {
                ["kind"] = "transportStopLines", ["scope"] = query["scope"]!.DeepClone(), ["stop"] = query["stop"]!.DeepClone(),
                ["simulationFrame"] = 211, ["offset"] = 0, ["totalSlots"] = 2, ["nextOffset"] = null,
                ["access"] = new JObject { ["kind"] = "anchored", ["targetKind"] = "pedestrianLane",
                    ["target"] = new JObject { ["index"] = 77, ["version"] = 5 }, ["curvePosition"] = 0.375 },
                ["boarding"] = new JObject { ["kind"] = "active", ["service"] = "cargo",
                    ["vehicle"] = new JObject { ["index"] = 104, ["version"] = 2 } },
                ["entries"] = new JArray(
                    new JObject { ["slot"] = 0, ["line"] = new JObject { ["index"] = 44, ["version"] = 3 },
                        ["waypoint"] = new JObject { ["index"] = 54, ["version"] = 2 }, ["waypointSlot"] = 3, ["reason"] = null },
                    new JObject { ["slot"] = 1, ["line"] = null, ["waypoint"] = null, ["waypointSlot"] = null,
                        ["reason"] = "LINE_REGISTRATION_CHANGED" })
            };
            await Send(observer, f.Limits, "transport-stop", capability, query);
            EntityReadBroker.CaptureWork? work = null;
            await WaitUntil(() => f.EntityReads!.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.TransportStopLines && work.Query.Index == 93 &&
                work.Query.Version == 4 && work.Query.PageOffset == 0 && work.Query.MatchesScope(scope),
                "stop work retains the stop version and selected reverse registration page");
            var broker = f.EntityReads!;
            broker.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeTransportStopLinesResultV3(sample)));
            var result = (await Read(observer, f.Limits, capability))["result"]!;
            Check(JToken.DeepEquals(result, sample), "station access, boarding, exact waypoint and unresolved registration are preserved in one observation");
            await Program.MustComplete(broker.WhenIdle);
        }

        private static async Task CheckTransportLineModesPort()
        {
            Program.Stage = "transport line modes report distinct passenger and cargo entries through the authenticated pipe";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "transport.line.modes.list";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["modeOffset"] = 16, ["lineAssetOffset"] = 1
            };
            var sample = new JObject {
                ["kind"] = "transportLineModes", ["scope"] = query["scope"]!.DeepClone(), ["simulationFrame"] = 212,
                ["offset"] = 16, ["totalSlots"] = 18, ["nextOffset"] = null, ["lineAssetOffset"] = 1,
                ["entries"] = new JArray(
                    new JObject { ["slot"] = 16, ["mode"] = "Train", ["service"] = "passenger",
                        ["registeredLinePrefab"] = true, ["locked"] = false, ["lineAssetCount"] = 2,
                        ["lineAssets"] = new JArray(new JObject { ["index"] = 41, ["version"] = 2,
                            ["nativeId"] = "TransportLinePrefab/Train", ["locked"] = false, ["snapDistance"] = 25.25 }) },
                    new JObject { ["slot"] = 17, ["mode"] = "Train", ["service"] = "cargo",
                        ["registeredLinePrefab"] = true, ["locked"] = null, ["lineAssetCount"] = 2,
                        ["lineAssets"] = new JArray(new JObject { ["index"] = 52, ["version"] = 3,
                            ["nativeId"] = null, ["locked"] = true, ["snapDistance"] = null }) })
            };
            await Send(observer, f.Limits, "transport-modes", capability, query);
            EntityReadBroker.CaptureWork? work = null;
            await WaitUntil(() => f.EntityReads!.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.TransportLineModes && work.Query.PageOffset == 16 &&
                work.Query.LineAssetOffset == 1 && work.Query.MatchesScope(scope),
                "mode work retains the original page and loaded scope");
            var broker = f.EntityReads!;
            var anotherPage = (JObject)query.DeepClone();
            anotherPage["lineAssetOffset"] = 2;
            using var differentOffset = broker.Capture(ContractCodec.DecodeTransportLineModesQueryV2(anotherPage));
            Check(differentOffset.Completion.IsCompleted && (string?)(await differentOffset.Completion)["reason"] == "BUSY",
                "independent asset offsets cannot share a native observation");
            broker.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeTransportLineModesResultV2(sample)));
            var result = (await Read(observer, f.Limits, capability))["result"]!;
            Check(JToken.DeepEquals(result, sample), "the same mode can report independent facts for passenger and cargo");
            await Program.MustComplete(broker.WhenIdle);
        }

        private static async Task CheckTransportLineVehiclesPort()
        {
            Program.Stage = "vehicle selection and vehicle registration retain separate request identity";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "transport.line.vehicles.get";
            var scope = f.Context.Read();
            var broker = f.EntityReads!;
            foreach (string view in new[] { "selection", "registered", "load" })
            {
                bool selection = view == "selection";
                var query = new JObject {
                    ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                    ["line"] = new JObject { ["index"] = 44, ["version"] = 3 }, ["view"] = view, ["vehicleOffset"] = 0
                };
                var sample = new JObject {
                    ["kind"] = selection ? "transportVehicleSelection" : "transportVehicles",
                    ["scope"] = query["scope"]!.DeepClone(), ["line"] = query["line"]!.DeepClone(),
                    ["simulationFrame"] = 213, ["offset"] = 0, ["totalSlots"] = 0, ["nextOffset"] = null, ["entries"] = new JArray()
                };
                if (!selection)
                {
                    var row = new JObject {
                        ["slot"] = 0, ["vehicle"] = new JObject { ["index"] = 45, ["version"] = 4 },
                        ["model"] = new JObject { ["state"] = "unresolved", ["prefab"] = null, ["nativeId"] = null },
                        ["passengerActivity"] = null, ["cargoActivity"] = null, ["reason"] = null,
                        ["navigation"] = new JObject {
                            ["kind"] = "observed", ["pathState"] = "pending", ["waypointSlot"] = 2,
                            ["target"] = new JObject { ["index"] = 46, ["version"] = 1 },
                            ["connectedStop"] = new JObject { ["index"] = 47, ["version"] = 2 }
                        }
                    };
                    if (view == "load")
                        row["load"] = new JObject { ["kind"] = "observed", ["unit"] = "passengers", ["onboard"] = 0, ["capacity"] = 84 };
                    sample["entries"] = new JArray(row);
                    sample["totalSlots"] = 1;
                }
                await Send(observer, f.Limits, "transport-vehicles-" + view, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => broker.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.TransportLineVehicles && work.Query.Index == 44 &&
                    work.Query.Version == 3 && work.Query.TransportView == view && work.Query.MatchesScope(scope),
                    "vehicle work retains the selected view, exact line, and loaded scope");
                broker.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeTransportLineVehiclesResult(sample)));
                var result = (await Read(observer, f.Limits, capability))["result"]!;
                Check(JToken.DeepEquals(result, sample), "the native observation returns the selected view");
                await Program.MustComplete(broker.WhenIdle);
            }

            const string optionCapability = "transport.line.vehicle-options.get";
            var primaryQuery = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["line"] = new JObject { ["index"] = 44, ["version"] = 3 }, ["column"] = "primary", ["optionOffset"] = 16
            };
            await Send(observer, f.Limits, "primary-options", optionCapability, primaryQuery);
            EntityReadBroker.CaptureWork? options = null;
            await WaitUntil(() => broker.TryClaim(out options));
            Check(options!.Query.Kind == EntityReadKind.TransportLineVehicleOptions && options.Query.Index == 44 &&
                options.Query.Version == 3 && options.Query.TransportView == "primary" && options.Query.PageOffset == 16 &&
                options.Query.MatchesScope(scope), "vehicle options retain exact line, page, and column");
            var secondaryQuery = (JObject)primaryQuery.DeepClone();
            secondaryQuery["column"] = "secondary";
            using (var secondary = f.Dispatcher.BeginRead(optionCapability, "3", secondaryQuery, f.Observer))
                Check((string?)(await secondary.Completion)["reason"] == "BUSY", "different columns never share a response");
            var page = new JObject {
                ["kind"] = "transportVehicleOptions", ["scope"] = primaryQuery["scope"]!.DeepClone(),
                ["line"] = primaryQuery["line"]!.DeepClone(), ["column"] = "primary", ["mode"] = "Train", ["service"] = "cargo",
                ["simulationFrame"] = 213, ["offset"] = 16, ["totalSlots"] = 17, ["nextOffset"] = null, ["matchingDepots"] = 1,
                ["depotFuel"] = true, ["depotElectricity"] = false, ["selectionVersion"] = new string('a', 64),
                ["entries"] = new JArray(new JObject {
                    ["slot"] = 16, ["state"] = "available", ["prefab"] = new JObject { ["index"] = 71, ["version"] = 3 },
                    ["nativeId"] = "TrainPrefab/Freight Engine", ["passengerCapacity"] = null, ["cargoCapacity"] = 64
                })
            };
            broker.Complete(options, new EntityReadCapture(scope, ContractCodec.DecodeTransportLineVehicleOptionsResultV3(page)));
            Check(JToken.DeepEquals((await Read(observer, f.Limits, optionCapability))["result"], page),
                "the authenticated response preserves native eligibility, prefab capacity, and depot facts");
            await Program.MustComplete(broker.WhenIdle);

            Program.Stage = "a negative transport result must not describe a city loaded after the response was encoded";
            var arguments = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["line"] = new JObject { ["index"] = 44, ["version"] = 3 }, ["view"] = "registered", ["vehicleOffset"] = 0
            };
            using var pending = f.Dispatcher.BeginRead(capability, CurrentRevision(capability), arguments, f.Observer);
            EntityReadBroker.CaptureWork? negative = null;
            await WaitUntil(() => broker.TryClaim(out negative));
            broker.Complete(negative!, new EntityReadCapture(scope, new TransportLineVehiclesResultUnavailable {
                Kind = "unavailable", Reason = "NOT_TRANSPORT_LINE"
            }));
            await Program.MustComplete(pending.Completion);
            Check((string?)pending.GetCurrentResult()["reason"] == "NOT_TRANSPORT_LINE", "the current load keeps its native failure");
            f.Context.EnterLoading();
            Check((string?)pending.GetCurrentResult()["reason"] == "SCOPE_CHANGED",
                "the send-time guard discards an already encoded negative result from the old city");
        }

        private static async Task CheckTransportLineSettingsPort()
        {
            Program.Stage = "transport line settings preserve effective fare and separate slider adjustments";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "transport.line.settings.get";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["line"] = new JObject { ["index"] = 44, ["version"] = 3 }
            };
            var sample = new JObject {
                ["kind"] = "transportLineSettings", ["scope"] = query["scope"]!.DeepClone(), ["line"] = query["line"]!.DeepClone(),
                ["simulationFrame"] = 214, ["active"] = false, ["schedule"] = "night",
                ["ticket"] = new JObject { ["availability"] = "available", ["effectiveAmount"] = 0, ["policy"] = new JObject {
                    ["active"] = true, ["adjustment"] = 3d, ["unit"] = "money", ["minimum"] = 0d, ["maximum"] = 10d,
                    ["step"] = 1d, ["defaultAdjustment"] = 0d
                } },
                ["vehiclePolicy"] = new JObject {
                    ["active"] = false, ["adjustment"] = null, ["unit"] = "percentage", ["minimum"] = -50d, ["maximum"] = 50d,
                    ["step"] = 1d, ["defaultAdjustment"] = 0d
                },
                ["allocation"] = null
            };
            await Send(observer, f.Limits, "transport-line-settings", capability, query);
            EntityReadBroker.CaptureWork? work = null;
            var broker = f.EntityReads!;
            await WaitUntil(() => broker.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.TransportLineSettings && work.Query.Index == 44 &&
                work.Query.Version == 3 && work.Query.MatchesScope(scope) && !work.Query.IncludeAllocation,
                "ordinary settings bind the line and do not request the full route timing");
            broker.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeTransportLineSettingsResultV2(sample)));
            var result = (await Read(observer, f.Limits, capability))["result"]!;
            Check(JToken.DeepEquals(result, sample), "the actual fare is preserved while a different policy amount is configured");
            query["includeAllocation"] = true;
            await Send(observer, f.Limits, "transport-line-allocation", capability, query);
            await WaitUntil(() => broker.TryClaim(out work));
            Check(work!.Query.IncludeAllocation, "allocation read reaches the existing line settings capture");
            sample["allocation"] = new JObject { ["kind"] = "observed", ["configured"] = 3, ["minimum"] = 1, ["maximum"] = 5 };
            broker.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeTransportLineSettingsResultV2(sample)));
            Check(JToken.DeepEquals((await Read(observer, f.Limits, capability))["result"], sample),
                "configured vehicles and native range remain distinct from policy adjustments");
            await Program.MustComplete(broker.WhenIdle);
        }

        private static async Task CheckTransportStopsPort()
        {
            Program.Stage = "published transport stop directory with exact scope and page";
            using var fixture = new Fixture(withEntityReads: true);
            using var observer = await fixture.Connect("observer", fixture.ObserverToken);
            const string capability = "transport.stops.list";
            var scope = fixture.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() }, ["stopOffset"] = 16
            };
            await Send(observer, fixture.Limits, "transport-stops", capability, query);
            var broker = fixture.EntityReads!;
            EntityReadBroker.CaptureWork? work = null;
            await WaitUntil(() => broker.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.TransportStops && work.Query.PageOffset == 16 && work.Query.MatchesScope(scope),
                "authentication keeps the stop offset and loading scope");
            var sample = new TransportStopsResultV2TransportStops {
                Kind = "transportStops", Scope = new() { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString() },
                SimulationFrame = 215, Offset = 16, TotalSlots = 17, NextOffset = null,
                Entries = new() { new() { Slot = 16, Stop = new() { Index = 51, Version = 4 }, Mode = "Train",
                    Passenger = true, Cargo = false, WaitingPassengers = 0, RegisteredWaypointSlots = 0,
                    Station = new TransportStopsResultV2TransportStopsEntriesItemStationFacility {
                        Kind = "facility", Facility = new() { Index = 81, Version = 9 }
                    },
                    Position = new() { 10, 2, -4 } } }
            };
            broker.Complete(work, new EntityReadCapture(scope, sample));
            var payload = (await Read(observer, fixture.Limits, capability))["result"]!;
            Check(JToken.DeepEquals(payload, ContractCodec.EncodeTransportStopsResultV2(sample)),
                "the exact stop identity, native facility and known zero survive the ordinary pipe");
            await Program.MustComplete(broker.WhenIdle);
        }

        private static async Task CheckTransportOutsidePort()
        {
            Program.Stage = "outside transport keeps published modes and exact network nodes in the pipe";
            using var fixture = new Fixture(withEntityReads: true);
            using var observer = await fixture.Connect("observer", fixture.ObserverToken);
            const string capability = "transport.outside.list";
            var scope = fixture.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["offset"] = 1
            };
            await Send(observer, fixture.Limits, "transport-outside", capability, query);
            var broker = fixture.EntityReads!;
            EntityReadBroker.CaptureWork? work = null;
            await WaitUntil(() => broker.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.TransportOutside && work.Query.PageOffset == 1 && work.Query.MatchesScope(scope),
                "outside discovery keeps the current load and requested page");
            var sample = new TransportOutsideResultTransportOutside {
                Kind = "transportOutside", Scope = new() { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString() },
                SimulationFrame = 341, Offset = 1, TotalSlots = 2, NextOffset = null,
                Entries = new() { new() { Slot = 1, Connection = new() { Index = 18, Version = 2 },
                    NetworkNode = new() { Index = 41, Version = 3 }, LineStop = true,
                    Modes = new() { "rail" }, Position = new() { 1490, 13, 103 } } }
            };
            broker.Complete(work, new EntityReadCapture(scope, sample));
            var result = (await Read(observer, fixture.Limits, capability))["result"]!;
            Check(JToken.DeepEquals(result, ContractCodec.EncodeTransportOutsideResult(sample)),
                "outside connection, attached node and optional line stop remain distinct");
            await Program.MustComplete(broker.WhenIdle);
        }

        private static async Task CheckTaxiStandsPort()
        {
            Program.Stage = "taxi stand directory retains pending dispatch and requests from the loaded city";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "transport.taxi.stands.list";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["standOffset"] = 16
            };
            var sample = new JObject {
                ["kind"] = "taxiStands", ["scope"] = query["scope"]!.DeepClone(), ["simulationFrame"] = 215,
                ["offset"] = 16, ["totalSlots"] = 17, ["nextOffset"] = null,
                ["entries"] = new JArray(new JObject {
                    ["slot"] = 16, ["stand"] = new JObject { ["index"] = 51, ["version"] = 4 },
                    ["owner"] = null, ["position"] = null, ["waitingPassengers"] = 0, ["startingFare"] = 4,
                    ["needsVehicles"] = true, ["registeredVehicleSlots"] = 0, ["dispatchRequestSlots"] = 1,
                    ["requestState"] = "unresolved", ["request"] = null
                })
            };
            await Send(observer, f.Limits, "taxi-stands", capability, query);
            EntityReadBroker.CaptureWork? work = null;
            var broker = f.EntityReads!;
            await WaitUntil(() => broker.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.TransportTaxiStands && work.Query.PageOffset == 16 &&
                work.Query.MatchesScope(scope), "the taxi directory reads the requested native page and exact loaded scope");
            broker.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodeTransportTaxiStandsResult(sample)));
            var result = (await Read(observer, f.Limits, capability))["result"]!;
            Check(JToken.DeepEquals(result, sample), "known zero and an unresolved native request survive the ordinary pipe");
            await Program.MustComplete(broker.WhenIdle);
        }

        private static async Task CheckCityPoliciesPort()
        {
            Program.Stage = "city policy reads use the selected loaded scope and preserve native policy values";
            using var fixture = new Fixture(withEntityReads: true);
            using var observer = await fixture.Connect("observer", fixture.ObserverToken);
            var scope = fixture.Context.Read();
            const string tool = "city.policies.get";
            string generation = scope.Generation.ToString();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["district"] = new JObject { ["index"] = 61, ["version"] = 3 },
                ["offset"] = 16
            };
            await Send(observer, fixture.Limits, "city-policies", tool, query);
            var broker = fixture.EntityReads!;
            EntityReadBroker.CaptureWork? work = null;
            await WaitUntil(() => broker.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.CityPolicies && work.Query.PageOffset == 16 &&
                  work.Query.Index == 61 && work.Query.Version == 3 && work.Query.MatchesScope(scope),
                "city policy directory capture is tied to the requested page and loaded game");
            var sample = new CityPoliciesResultV2CityPolicies {
                Kind = "cityPolicies", Scope = new() { InstanceId = scope.InstanceId, Generation = generation },
                SimulationFrame = 253, District = new() { Index = 61, Version = 3, Kind = "overlay" }, Offset = 16, NextOffset = null,
                Policies = new() { new() {
                    Policy = new() { Index = 51, Version = 4 }, Name = "ExampleCityPolicy", DisplayName = null,
                    Active = false, Locked = true, Required = false, ExclusiveGroup = null,
                    Slider = new() { Adjustment = 0, DefaultAdjustment = 0, Minimum = 0, Maximum = 100, Step = 5, Unit = "percentage" }
                } }
            };
            broker.Complete(work, new EntityReadCapture(scope, sample));
            var result = (await Read(observer, fixture.Limits, tool))["result"]!;
            Check(JToken.DeepEquals(result, ContractCodec.EncodeCityPoliciesResultV2(sample)),
                "the named pipe preserves policy identity, unknown title, lock, and explicit zero adjustment");
            await Program.MustComplete(broker.WhenIdle);
        }

        private static async Task CheckParkingFeesPort()
        {
            Program.Stage = "parking fees carry the exact selected road or facility and the current native frame";
            using var fixture = new Fixture(withEntityReads: true);
            using var observer = await fixture.Connect("observer", fixture.ObserverToken);
            var scope = fixture.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["parkingTarget"] = new JObject { ["kind"] = "facility", ["index"] = 38, ["version"] = 2 }
            };
            const string tool = "economy.parking.get";
            await Send(observer, fixture.Limits, "parking-fees", tool, query);
            EntityReadBroker.CaptureWork? work = null;
            var broker = fixture.EntityReads!;
            await WaitUntil(() => broker.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.FacilityParking && work.Query.Index == 38 && work.Query.Version == 2 &&
                work.Query.MatchesScope(scope), "parking schedules capture for the precise loaded facility");
            var sample = new EconomyParkingResultV2Parking {
                Kind = "parking", Scope = new() { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString() },
                ParkingTarget = new() { Kind = "facility", Index = 38, Version = 2 }, SimulationFrame = 251,
                Groups = new() { new() { Location = "facility", ObservedLanes = 1, PendingLanes = 2, ClosedLanes = 1,
                    MinFee = 0, MaxFee = 0, FeeSource = new EconomyParkingResultV2ParkingGroupsItemFeeSourceBuilding {
                        Kind = "building", Building = new() { Index = 38, Version = 2 }
                    } } }
            };
            broker.Complete(work, new EntityReadCapture(scope, sample));
            var payload = (await Read(observer, fixture.Limits, tool))["result"]!;
            Check(JToken.DeepEquals(payload, ContractCodec.EncodeEconomyParkingResultV2(sample)),
                "the precise charge scope, free price, pending lanes and closed lanes remain distinct");
            await Program.MustComplete(broker.WhenIdle);
        }

        private static async Task CheckPlacementAssetResolvePort()
        {
            Program.Stage = "the placement registry resolves a canonical identity in the current load";
            using var f = new Fixture(withEntityReads: true);
            using var observer = await f.Connect("observer", f.ObserverToken);
            const string capability = "assets.placement.resolve";
            const string nativeId = "BuildingPrefab/%E6%B8%AF%E5%8C%BA%2B%25/1234567890abcdef1234567890abcdef";
            var scope = f.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["nativeId"] = nativeId
            };
            var sample = new JObject {
                ["kind"] = "resolvedPlacementAsset", ["scope"] = query["scope"]!.DeepClone(),
                ["asset"] = new JObject { ["index"] = 79, ["version"] = 2, ["nativeId"] = nativeId },
                ["itemKind"] = "building", ["locked"] = false
            };
            await Send(observer, f.Limits, "placement-resolution", capability, query);
            EntityReadBroker.CaptureWork? work = null;
            var broker = f.EntityReads!;
            await WaitUntil(() => broker.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.PlacementAssetResolve && work.Query.NativeAssetId == nativeId &&
                work.Query.MatchesScope(scope), "a placement resolution uses the canonical ID without retaining an old numeric reference");
            broker.Complete(work, new EntityReadCapture(scope, ContractCodec.DecodePlacementAssetResolveResultV3(sample)));
            var result = (await Read(observer, f.Limits, capability))["result"]!;
            Check(JToken.DeepEquals(result, sample), "the resolved asset can be passed to a normal placement preflight");
            await Program.MustComplete(broker.WhenIdle);
        }

        private static async Task CheckNetworkAssetPort()
        {
            using var f = new Fixture(withEntityReads: true);
            using var reader = await f.Connect("observer", f.ObserverToken);
            var scope = f.Context.Read();
            string generation = scope.Generation.ToString();
            const string capability = "network.asset.get";
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["asset"] = new JObject { ["index"] = 88, ["version"] = 2, ["nativeId"] = "TrackPrefab/Train" }
            };
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Program.Stage = "network asset observation binds prefab identity and the current loaded city";
                await Send(reader, f.Limits, "net-asset-" + attempt, capability, query);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.EntityReads!.TryClaim(out work));
                Check(work!.Query.Kind == EntityReadKind.NetworkAsset && work.Query.NativeAssetId == "TrackPrefab/Train",
                    "exact asset reference reaches the shared live entity reader");
                if (attempt == 1) f.Context.EnterLoading();
                f.EntityReads!.Complete(work, new EntityReadCapture(scope, new NetworkAssetResultAsset {
                    Kind = "asset", Scope = new() { InstanceId = scope.InstanceId, Generation = generation },
                    Asset = new() { Index = 88, Version = 2, NativeId = "TrackPrefab/Train" },
                    NetworkKind = "track", Locked = false, RequiresContent = true, TrackModes = new() { "train" },
                    Layers = new() { Required = new() { "train" }, Connect = new() { "train", "road" }, LocalConnect = new() { "pathway" } },
                    Geometry = new() { DefaultWidthMetres = 10, MaxSlopeRatio = 0.15, EdgeLengthMetres = new() { Min = 8, Max = 200 } },
                    Placement = new() { OnGround = true, RelativeElevationMetres = new() { Min = -30, Max = 40 } },
                    GroundStraightDefinition = "unsupportedAsset"
                }));
                var result = (await Read(reader, f.Limits, capability))["result"]!;
                Check(attempt == 0
                    ? (string?)result["networkKind"] == "track" && (string?)result["layers"]?["localConnect"]?[0] == "pathway" &&
                      (int?)result["placement"]?["relativeElevationMetres"]?["min"] == -30
                    : (string?)result["reason"] == "SCOPE_CHANGED" && result["asset"] == null,
                    "authenticated reads return asset facts only for the selected generation");
                await Program.MustComplete(f.EntityReads.WhenIdle);
            }
        }

        private static async Task CheckRoadZoningPreflightPort()
        {
            Program.Stage = "road zoning preflight keeps the original road, generation and requested sides";
            const string capability = "network.road.zoning.preflight";
            using var f = new Fixture(withEntityReads: true, withSaves: true);
            using var reader = await f.Connect("observer", f.ObserverToken);
            using var otherReader = await f.Connect("observer", f.ObserverToken);
            var broker = f.EntityReads!;
            var scope = f.Context.Read();
            string generation = scope.Generation.ToString();
            var args = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["edge"] = new JObject { ["index"] = 41, ["version"] = 7 },
                ["enabledSides"] = "left"
            };
            await Send(reader, f.Limits, "zone-left", capability, args);
            EntityReadBroker.CaptureWork? work = null;
            await WaitUntil(() => broker.TryClaim(out work));
            Check(work!.Query.Kind == EntityReadKind.RoadZoningPreflight && work.Query.Index == 41 && work.Query.Version == 7 &&
                work.Query.Generation == generation && work.Query.ZoningSides == "left", "the scheduled preview keeps the scoped original road and requested side");

            var other = (JObject)args.DeepClone();
            other["enabledSides"] = "right";
            await Send(otherReader, f.Limits, "zone-right", capability, other);
            var busy = ContractCodec.DecodeRoadZoningPreflightResultV4((await Read(otherReader, f.Limits, capability))["result"]!);
            Check(busy is RoadZoningPreflightResultV4Unavailable { Reason: "BUSY" }, "a different side does not join the first preview");

            broker.Complete(work, new EntityReadCapture(work.Scope, new RoadZoningPreflightResultV4ZoningPreflight {
                Kind = "zoningPreflight", Scope = new() { InstanceId = scope.InstanceId, Generation = generation },
                Edge = new() { Index = 41, Version = 7 }, StartNode = new() { Index = 12, Version = 2 },
                EndNode = new() { Index = 13, Version = 4 }, SimulationFrame = 12,
                CurrentEnabledSides = "both", RequestedEnabledSides = "left",
                NativeDefinition = new() { State = "prepared" }, CandidateVersion = new string('a', 64), NetAmount = 0,
                Left = new() { OccupiedBlockSample = new() },
                Right = new() { BlockCount = 1, CellCount = 60, OccupiedCellCount = 3, OccupiedBlockSample = new() { new() { Index = 71, Version = 4 } } },
                Entrances = new() { ConnectedBuildingCount = 1, Sample = new() { new() { Index = 82, Version = 3 } } }
            }));
            var preview = ContractCodec.DecodeRoadZoningPreflightResultV4((await Read(reader, f.Limits, capability))["result"]!);
            Check(preview is RoadZoningPreflightResultV4ZoningPreflight { RequestedEnabledSides: "left",
                CandidateVersion: { } candidateVersion, NativeDefinition: { State: "prepared" }, NetAmount: 0,
                Right: { OccupiedCellCount: 3 } impact, Entrances: { ConnectedBuildingCount: 1 } entrances } &&
                candidateVersion == new string('a', 64) && impact.OccupiedBlockSample.Single().Index == 71 && entrances.Sample.Single().Index == 82,
                "the authenticated result preserves the prepared version, affected cells and the connected building");

            Program.Stage = "authenticated road zoning admission and original-key refusal";
            const string setCapability = "network.road.zoning.set";
            using var control = await f.Connect();
            await Send(control, f.Limits, "issue-zoning", "tasks.context.issue", args["scope"]!.DeepClone());
            var issued = ContractCodec.DecodeTaskWriteContext((await Read(control, f.Limits, "tasks.context.issue"))["result"]!);
            var key = new JObject { ["writeContextId"] = issued.WriteContextId, ["requestId"] = "zoning-close-side" };
            var write = new JObject {
                ["candidate"] = args.DeepClone(), ["candidateVersion"] = ((RoadZoningPreflightResultV4ZoningPreflight)preview).CandidateVersion,
                ["expectedNetAmount"] = 0, ["submissionKey"] = key
            };
            await Send(reader, f.Limits, "zoning-read-only", setCapability, write);
            Check((string?)(await ReadAny(reader, f.Limits))["code"] == "UNAUTHORIZED", "the new pipe write requires Control");

            await Send(control, f.Limits, "zoning-set", setCapability, write);
            var admitted = ContractCodec.DecodeSaveCreateResult((await Read(control, f.Limits, setCapability))["result"]!);
            Check(admitted.SubmissionKey is { RequestId: "zoning-close-side" } &&
                admitted.SubmissionKey.WriteContextId == issued.WriteContextId, "zoning admission echoes the original key");

            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Road zoning cannot save the city.");
            RoadZoningExecutor execute = (id, _, _, apply) => Task.FromResult(new RoadZoningFinished(id, SubmissionKnowledge.NotSubmitted,
                apply(preview, () => throw new InvalidOperationException("The occupied cells prevent native playback.")) ??
                throw new InvalidOperationException("Expected an occupied side to be rejected.")));
            await Program.MustComplete(f.Ops.DrainAsync(admitted.OperationId));
            f.Ops.AdvanceScheduledOperation(new(noSave, roadZoning: execute));
            await Program.MustComplete(f.Ops.DrainAsync(admitted.OperationId));
            f.Ops.AdvanceScheduledOperation(new(noSave, roadZoning: execute));
            await Program.MustComplete(f.Ops.DrainAsync(admitted.OperationId));

            await Send(otherReader, f.Limits, "zoning-result", "operations.get", new JObject {
                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() }
            });
            var lookup = ContractCodec.DecodeOperationLookupV43((await Read(otherReader, f.Limits, "operations.get"))["result"]!);
            Check(lookup.Result is OperationLookupV43ResultLive {
                Lookup: OperationLookupV43ResultLiveLookupRoadZoningFound { OperationId: var operationId, State: "failed",
                    MayHaveApplied: false, Target: { ExpectedNetAmount: 0 },
                    Receipt: { ReasonCode: "ROAD_ZONING_OCCUPIED", SettledNetAmount: null } }
            } && operationId == admitted.OperationId, "the original key gives a typed refusal without native playback");

            await Program.MustComplete(broker.WhenIdle);
            await Send(otherReader, f.Limits, "zoning-refund-preview", capability, args);
            await WaitUntil(() => broker.TryClaim(out work));
            var refund = (RoadZoningPreflightResultV4ZoningPreflight)preview;
            refund.NetAmount = -75;
            refund.CandidateVersion = null;
            refund.NativeDefinition = new() { State = "unavailable", Reason = "ZONING_SETTLEMENT_UNAVAILABLE" };
            broker.Complete(work!, new EntityReadCapture(work!.Scope, refund));
            var quoted = ContractCodec.DecodeRoadZoningPreflightResultV4((await Read(otherReader, f.Limits, capability))["result"]!);
            Check(quoted is RoadZoningPreflightResultV4ZoningPreflight { NetAmount: -75, CandidateVersion: null,
                NativeDefinition: { State: "unavailable", Reason: "ZONING_SETTLEMENT_UNAVAILABLE" } },
                "the authenticated preview exposes a signed refund without issuing a submission candidate");

            refund.CandidateVersion = new string('b', 64);
            refund.NativeDefinition = new() { State = "prepared" };
            refund.Right.OccupiedCellCount = 0;
            refund.Right.OccupiedBlockSample.Clear();
            write["candidateVersion"] = refund.CandidateVersion;
            write["expectedNetAmount"] = -75;
            key["requestId"] = "zoning-refund";
            await Send(control, f.Limits, "zoning-set-refund", setCapability, write);
            var paid = ContractCodec.DecodeSaveCreateResult((await Read(control, f.Limits, setCapability))["result"]!);
            int writes = 0;
            RoadZoningExecutor settle = (id, _, target, apply) => {
                Check(target.ExpectedNetAmount == -75, "admission carries the signed quote to the game operation");
                Check(apply(refund, () => writes++) == null, "unchanged signed quote admits the edge write once");
                return Task.FromResult(new RoadZoningFinished(id, SubmissionKnowledge.Submitted,
                    "ROAD_ZONING_APPLIED", "left", true, true, settledNetAmount: -40));
            };
            await Program.MustComplete(f.Ops.DrainAsync(paid.OperationId));
            f.Ops.AdvanceScheduledOperation(new(noSave, roadZoning: settle));
            await Program.MustComplete(f.Ops.DrainAsync(paid.OperationId));
            f.Ops.AdvanceScheduledOperation(new(noSave, roadZoning: settle));
            await Program.MustComplete(f.Ops.DrainAsync(paid.OperationId));
            await Send(otherReader, f.Limits, "zoning-refund-result", "operations.get", new JObject {
                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() }
            });
            lookup = ContractCodec.DecodeOperationLookupV43((await Read(otherReader, f.Limits, "operations.get"))["result"]!);
            Check(writes == 1 && lookup.Result is OperationLookupV43ResultLive {
                Lookup: OperationLookupV43ResultLiveLookupRoadZoningFound { State: "succeeded", Target: { ExpectedNetAmount: -75 },
                    Receipt: { SettledNetAmount: -40, CellsVerified: true, EntrancesVerified: true } }
            }, "a signed pipe request retains the quoted and settled refund under its original key");
        }

        private static async Task CheckNetworkEdgePort()
        {
            Program.Stage = "exact network edge observation over the authenticated Read pipe";
            const string capability = "network.edge.get";
            const string laneCapability = "network.lane.get";
            const string infrastructureCapability = "buildings.infrastructure.get";
            const string workplaceCapability = "workplaces.get";
            using var f = new Fixture(withEntityReads: true);
            using var reader = await f.Connect("observer", f.ObserverToken);
            using var nodeReader = await f.Connect("observer", f.ObserverToken);
            var broker = f.EntityReads!;
            var scope = f.Context.Read();
            var args = new JObject
            {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["edge"] = new JObject { ["index"] = 41, ["version"] = 7 }, ["laneOffset"] = 16, ["zoneBlockOffset"] = 0
            };
            var nodeArgs = new JObject
            {
                ["scope"] = args["scope"]!.DeepClone(),
                ["node"] = new JObject { ["index"] = 12, ["version"] = 2 },
                ["edgeOffset"] = 0, ["laneOffset"] = 0
            };
            var laneArgs = new JObject
            {
                ["scope"] = args["scope"]!.DeepClone(),
                ["lane"] = new JObject { ["index"] = 85, ["version"] = 2 }
            };
            var snapshot = new NetworkEdgeResultV4Edge
            {
                Kind = "edge",
                Scope = new NetworkEdgeResultV4EdgeScope { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString() },
                Edge = new NetworkEdgeResultV4EdgeEdge { Index = 41, Version = 7 },
                SimulationFrame = 12,
                StartNode = new NetworkEdgeResultV4EdgeStartNode { Index = 12, Version = 2 },
                EndNode = new NetworkEdgeResultV4EdgeEndNode { Index = 13, Version = 4 },
                RoadControls = new List<NetworkEdgeResultV4EdgeRoadControlsItem>
                {
                    new NetworkEdgeResultV4EdgeRoadControlsItem
                    {
                        Endpoint = "start", TurnRestrictions = new List<string> { "straight" },
                        Composition = new NetworkEdgeResultV4EdgeRoadControlsItemComposition { AllWayStop = true, Crosswalk = true }
                    },
                    new NetworkEdgeResultV4EdgeRoadControlsItem { Endpoint = "end", TurnRestrictions = new List<string>() }
                },
                ZoneBlockWindow = new NetworkEdgeResultV4EdgeZoneBlockWindow
                {
                    Offset = 0, TotalSlots = 20, NextOffset = 16,
                    ZoningToggle = new() { SupportedByAsset = true, EnabledSides = "right" },
                    Entries = new List<NetworkEdgeResultV4EdgeZoneBlockWindowEntriesItem>
                    {
                        new NetworkEdgeResultV4EdgeZoneBlockWindowEntriesItem
                        { Slot = 2, Block = new() { Index = 71, Version = 4 }, Side = "left" },
                        new NetworkEdgeResultV4EdgeZoneBlockWindowEntriesItem
                        { Slot = 9, Block = new() { Index = 72, Version = 2 }, RefreshPending = true }
                    }
                },
                LaneWindow = new NetworkEdgeResultV4EdgeLaneWindow { Offset = 16, TotalSlots = 17,
                    Entries = new List<NetworkEdgeResultV4EdgeLaneWindowEntriesItem>
                    {
                        new NetworkEdgeResultV4EdgeLaneWindowEntriesItem
                        {
                            Slot = 16, Lane = new NetworkEdgeResultV4EdgeLaneWindowEntriesItemLane { Index = 85, Version = 2 },
                            PathMethods = new List<string> { "road", "bicycle" }, CarUnsafe = true
                        }
                    }
                }
            };
            long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
            var fresh = await Observe(false);
            Check(fresh is NetworkEdgeResultV4Edge { Edge: { Index: 41, Version: 7 }, Curve: null, SimulationFrame: 12,
                LaneWindow: { Offset: 16, NextOffset: null } } edge && edge.LaneWindow!.Entries.Single().CarUnsafe == true,
                "the native edge facts and independent lane window are delivered to a Read-only profile");
            Check(fresh is NetworkEdgeResultV4Edge { ZoneBlockWindow: { Offset: 0, NextOffset: 16,
                ZoningToggle: { SupportedByAsset: true, EnabledSides: "right" }, Entries: { Count: 2 } blocks } } &&
                blocks[0] is { Slot: 2, Block: { Index: 71, Version: 4 }, Side: "left", RefreshPending: false } &&
                blocks[1] is { Slot: 9, Block: { Index: 72, Version: 2 }, Side: null, RefreshPending: true },
                "the original edge and load scope preserve sparse blocks, verified sides and pending refresh");
            Check(fresh is NetworkEdgeResultV4Edge { RoadControls: { Count: 2 } controls } &&
                controls[0] is { Endpoint: "start", Composition: { AllWayStop: true, Crosswalk: true } } &&
                controls[0].TurnRestrictions!.Single() == "straight" &&
                controls[1] is { Endpoint: "end", Composition: null, TurnRestrictions: { Count: 0 } },
                "the Read pipe retains asymmetric road-end settings and independent selected composition");
            await Send(nodeReader, f.Limits, "node-current", "network.node.get", nodeArgs);
            EntityReadBroker.CaptureWork? nodeWork = null;
            await WaitUntil(() => broker.TryClaim(out nodeWork));
            Check(nodeWork!.Query.Kind == EntityReadKind.Node && nodeWork.Query.Index == 12 && nodeWork.Query.EdgeOffset == 0 &&
                nodeWork.Query.LaneOffset == 0,
                "node requests share the scoped queue and preserve the original optional windows");
            var attachment = new NetworkNodeResultV3NodeLaneWindowEntriesItemEdgeAttachmentsItem {
                LaneEndpoint = "start", EdgeEndpoint = "start", Edge = new() { Index = 41, Version = 7 },
                Lane = new() { Index = 84, Version = 3 },
            };
            broker.Complete(nodeWork, new EntityReadCapture(nodeWork.Scope, new NetworkNodeResultV3Node
            {
                Kind = "node",
                Scope = new NetworkNodeResultV3NodeScope { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString() },
                Node = new NetworkNodeResultV3NodeNode { Index = 12, Version = 2 }, SimulationFrame = 12,
                SignalController = new NetworkNodeResultV3NodeSignalController { Phase = "beginning", GroupCount = 16, NextGroup = 16 },
                EdgeWindow = new NetworkNodeResultV3NodeEdgeWindow { Offset = 0, TotalSlots = 1,
                    Entries = new List<NetworkNodeResultV3NodeEdgeWindowEntriesItem> { new NetworkNodeResultV3NodeEdgeWindowEntriesItem
                    { Slot = 0, Edge = new NetworkNodeResultV3NodeEdgeWindowEntriesItemEdge { Index = 41, Version = 7 }, EndpointRole = "start" } } },
                LaneWindow = new NetworkNodeResultV3NodeLaneWindow { Offset = 0, TotalSlots = 1,
                    Entries = new List<NetworkNodeResultV3NodeLaneWindowEntriesItem> { new NetworkNodeResultV3NodeLaneWindowEntriesItem
                    {
                        Slot = 0, Lane = new NetworkNodeResultV3NodeLaneWindowEntriesItemLane { Index = 85, Version = 2 },
                        PathMethods = new List<string> { "road" },
                        StartPathNode = new() { OwnerIndex = 41, LaneIndex = 3, CurvePosition = 0, Secondary = false },
                        EdgeAttachments = new() { attachment },
                        Signal = new NetworkNodeResultV3NodeLaneWindowEntriesItemSignal { Indication = "yield", Groups = new List<long> { 1, 16 } }
                    } } }
            }));
            var nodeReply = ContractCodec.DecodeNetworkNodeResultV3((await Read(nodeReader, f.Limits, "network.node.get"))["result"]!);
            await broker.WhenIdle;
            Check(nodeReply is NetworkNodeResultV3Node { Node: { Index: 12, Version: 2 } } node &&
                node.EdgeWindow!.Entries.Single().Edge.Version == 7, "the Read pipe returns the exact connected edge from the node");
            Check(nodeReply is NetworkNodeResultV3Node { SignalController: { Phase: "beginning", CurrentGroup: null, NextGroup: 16 } } signaledNode &&
                signaledNode.LaneWindow!.Entries.Single().Signal is { Indication: "yield" } signal &&
                signal.Groups.SequenceEqual(new[] { 1L, 16L }), "the Read pipe preserves separate controller and lane signals");
            var returnedAttachment = (nodeReply as NetworkNodeResultV3Node)?.LaneWindow?.Entries.Single().EdgeAttachments.Single();
            Check(returnedAttachment is { LaneEndpoint: "start", EdgeEndpoint: "start", Edge: { Index: 41, Version: 7 },
                Lane: { Index: 84, Version: 3 } }, "the same junction window returns the exact attached edge lane");
            await Send(nodeReader, f.Limits, "lane-current", laneCapability, laneArgs);
            EntityReadBroker.CaptureWork? laneWork = null;
            await WaitUntil(() => broker.TryClaim(out laneWork));
            Check(laneWork!.Query.Kind == EntityReadKind.Lane && laneWork.Query.Index == 85 && laneWork.Query.Version == 2,
                "a generated lane reference reaches the same scoped native reader");
            using var laneGuard = f.Dispatcher.BeginRead(laneCapability, "1", laneArgs, f.Observer);
            broker.Complete(laneWork, new EntityReadCapture(laneWork.Scope, new NetworkLaneResultLane
            {
                Kind = "lane",
                Scope = new NetworkLaneResultLaneScope { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString() },
                Lane = new NetworkLaneResultLaneLane { Index = 85, Version = 2 }, SimulationFrame = 13,
                Owner = new NetworkLaneResultLaneOwner
                { Kind = "edge", Entity = new NetworkLaneResultLaneOwnerEntity { Index = 41, Version = 7 } },
                EdgeSpan = new List<double> { 1, 0.5 },
                MiddlePathNode = new NetworkLaneResultLaneMiddlePathNode { OwnerIndex = 41, LaneIndex = 3, CurvePosition = 0.5 },
                Road = new NetworkLaneResultLaneRoad { Unsafe = true, Movements = new List<string> { "uTurnRight" } }
            }));
            var laneReply = ContractCodec.DecodeNetworkLaneResult((await Read(nodeReader, f.Limits, laneCapability))["result"]!);
            await broker.WhenIdle;
            Check(laneReply is NetworkLaneResultLane
            {
                Lane: { Index: 85, Version: 2 }, Owner: { Kind: "edge", Entity: { Version: 7 } },
                MiddlePathNode: { OwnerIndex: 41, LaneIndex: 3 }, EndPathNode: null, Road: { Unsafe: true }
            } observedLane && observedLane.Road!.Movements.Single() == "uTurnRight" &&
                observedLane.EdgeSpan!.SequenceEqual(new[] { 1d, 0.5 }), "the Read pipe preserves separate lane facts and reverse geometry order");
            var infrastructureArgs = new JObject {
                ["scope"] = args["scope"]!.DeepClone(),
                ["building"] = new JObject { ["index"] = 71, ["version"] = 4 }
            };
            await Send(nodeReader, f.Limits, "infrastructure-current", infrastructureCapability, infrastructureArgs);
            EntityReadBroker.CaptureWork? infrastructureWork = null;
            await WaitUntil(() => broker.TryClaim(out infrastructureWork));
            Check(infrastructureWork!.Query.Kind == EntityReadKind.BuildingInfrastructure && infrastructureWork.Query.Index == 71,
                "the exact building reaches the existing authorized network capture queue");
            var infrastructure = (JObject)infrastructureArgs.DeepClone();
            infrastructure["kind"] = "infrastructure";
            infrastructure["simulationFrame"] = 14;
            infrastructure["road"] = new JObject { ["edge"] = args["edge"]!.DeepClone(), ["state"] = "LINKED" };
            infrastructure["services"] = new JArray(
                ServiceReading("electricity", true, 0, 0),
                ServiceReading("freshWater", false, 12, 5),
                new JObject { ["service"] = "sewage", ["reading"] = new JObject { ["kind"] = "unavailable", ["reason"] = "INVALID_QUANTITY" } });
            using var infrastructureGuard = f.Dispatcher.BeginRead(infrastructureCapability, "1", infrastructureArgs, f.Observer);
            broker.Complete(infrastructureWork, new EntityReadCapture(infrastructureWork.Scope,
                ContractCodec.DecodeBuildingInfrastructureResult(infrastructure)));
            var infrastructureReply = (await Read(nodeReader, f.Limits, infrastructureCapability))["result"]!;
            await broker.WhenIdle;
            Check(JToken.DeepEquals(infrastructure, infrastructureReply), "zero demand, short delivery and an unavailable channel coexist in one read");

            const string serviceStatusCapability = "buildings.service-status.get";
            var serviceArgs = (JObject)infrastructureArgs.DeepClone();
            serviceArgs["includeStorage"] = true;
            await Send(nodeReader, f.Limits, "service-storage", serviceStatusCapability, serviceArgs);
            EntityReadBroker.CaptureWork? serviceWork = null;
            await WaitUntil(() => broker.TryClaim(out serviceWork));
            Check(serviceWork!.Query.Kind == EntityReadKind.BuildingServiceStatus && serviceWork.Query.IncludeStorage,
                "the current building can request a bounded service-stock capture");
            var conflictingServiceArgs = (JObject)serviceArgs.DeepClone();
            conflictingServiceArgs["includeOccupancy"] = true;
            using (var conflicting = broker.Capture(ContractCodec.DecodeBuildingServiceStatusQueryV2(conflictingServiceArgs)))
            {
                Check(conflicting.Completion.IsCompleted && (string?)conflicting.Completion.Result["reason"] == "BUSY",
                    "concurrent roster and stock-only requests cannot share the same native capture");
            }
            var service = (JObject)infrastructureArgs.DeepClone();
            service["kind"] = "serviceStatus";
            service["simulationFrame"] = 15;
            service["inactivePolicy"] = false;
            service["emptyingPolicy"] = true;
            service["inactiveChange"] = "eligible";
            service["emptyingChange"] = "eligible";
            service["storage"] = new JArray(new JObject {
                ["unit"] = "garbage",
                ["amount"] = new JObject { ["value"] = 100, ["reason"] = null },
                ["capacity"] = new JObject { ["value"] = null, ["reason"] = "INCOMPLETE_STORAGE" },
                ["ratedProcessingPerDay"] = new JObject { ["value"] = 300.0, ["reason"] = null },
                ["reportedProcessingPerDay"] = new JObject { ["value"] = 0.0, ["reason"] = null }
            });
            broker.Complete(serviceWork, new EntityReadCapture(serviceWork.Scope,
                ContractCodec.DecodeBuildingServiceStatusResultV3(service)));
            var serviceReply = (await Read(nodeReader, f.Limits, serviceStatusCapability))["result"]!;
            await broker.WhenIdle;
            Check(JToken.DeepEquals(service, serviceReply), "the Read pipe preserves policy eligibility and independent operating measurements");

            serviceArgs["includeStorage"] = false;
            await Send(nodeReader, f.Limits, "service-policy", serviceStatusCapability, serviceArgs);
            await WaitUntil(() => broker.TryClaim(out serviceWork));
            Check(!serviceWork!.Query.IncludeStorage, "a policy-only capture has a distinct request");
            service["storage"] = new JArray();
            broker.Complete(serviceWork, new EntityReadCapture(serviceWork.Scope,
                ContractCodec.DecodeBuildingServiceStatusResultV3(service)));
            serviceReply = (await Read(nodeReader, f.Limits, serviceStatusCapability))["result"]!;
            await broker.WhenIdle;
            Check(JToken.DeepEquals(service, serviceReply), "policy-only reads do not resend a previous stock sample");

            serviceArgs["includeOccupancy"] = true;
            await Send(nodeReader, f.Limits, "service-occupancy", serviceStatusCapability, serviceArgs);
            await WaitUntil(() => broker.TryClaim(out serviceWork));
            Check(serviceWork!.Query.IncludeOccupancy && !serviceWork.Query.IncludeStorage,
                "a scoped service request independently selects roster evidence");
            service["occupancy"] = new JArray(new JObject {
                ["unit"] = "students",
                ["rosterCount"] = new JObject { ["value"] = null, ["reason"] = "ROSTER_UNAVAILABLE" },
                ["configuredCapacity"] = new JObject { ["value"] = 300, ["reason"] = null }
            });
            broker.Complete(serviceWork, new EntityReadCapture(serviceWork.Scope,
                ContractCodec.DecodeBuildingServiceStatusResultV3(service)));
            serviceReply = (await Read(nodeReader, f.Limits, serviceStatusCapability))["result"]!;
            await broker.WhenIdle;
            Check(JToken.DeepEquals(service, serviceReply), "the Read pipe keeps the capacity even when the roster is unavailable");

            const string transfersCapability = "buildings.garbage-transfers.get";
            var transfersArgs = (JObject)infrastructureArgs.DeepClone();
            transfersArgs["fleet"] = "visiting";
            transfersArgs["offset"] = 16;
            await Send(nodeReader, f.Limits, "garbage-transfer-window", transfersCapability, transfersArgs);
            EntityReadBroker.CaptureWork? transfersWork = null;
            await WaitUntil(() => broker.TryClaim(out transfersWork));
            Check(transfersWork!.Query.Kind == EntityReadKind.BuildingGarbageTransfers &&
                transfersWork.Query.VisitingVehicles && transfersWork.Query.PageOffset == 16,
                "the Read pipe binds visiting garbage vehicles to the original scoped page");
            var transfers = (JObject)transfersArgs.DeepClone();
            transfers["kind"] = "garbageTransfers";
            transfers["simulationFrame"] = 35;
            transfers["totalSlots"] = 18;
            transfers["nextOffset"] = JValue.CreateNull();
            transfers["entries"] = new JArray(new JObject {
                ["kind"] = "transfer", ["slot"] = 17,
                ["vehicle"] = new JObject { ["index"] = 122, ["version"] = 2 },
                ["owner"] = new JObject { ["index"] = 102, ["version"] = 6 },
                ["target"] = transfersArgs["building"]!.DeepClone(),
                ["returning"] = false, ["cancelled"] = false, ["pathState"] = "pending",
                ["loadedGarbage"] = 0, ["plannedPickupGarbage"] = 220, ["cargoReason"] = JValue.CreateNull()
            });
            broker.Complete(transfersWork, new EntityReadCapture(transfersWork.Scope,
                ContractCodec.DecodeBuildingGarbageTransfersResult(transfers)));
            var transferReply = (await Read(nodeReader, f.Limits, transfersCapability))["result"]!;
            await broker.WhenIdle;
            Check(JToken.DeepEquals(transfers, transferReply), "the authenticated read preserves the transfer target and distinct cargo counts");

            var workplaceArgs = new JObject {
                ["scope"] = args["scope"]!.DeepClone(), ["building"] = infrastructureArgs["building"]!.DeepClone(),
                ["employer"] = new JObject { ["index"] = 173, ["version"] = 3 }, ["offset"] = 16
            };
            await Send(nodeReader, f.Limits, "workplace-current", workplaceCapability, workplaceArgs);
            EntityReadBroker.CaptureWork? workplaceWork = null;
            await WaitUntil(() => broker.TryClaim(out workplaceWork));
            Check(workplaceWork!.Query.Kind == EntityReadKind.Workplace && workplaceWork.Query.RelatedEntity == (173, 3) &&
                workplaceWork.Query.PageOffset == 16, "the Read pipe preserves the chosen employer and page within the building");
            var otherEmployer = (JObject)workplaceArgs.DeepClone();
            otherEmployer["employer"]!["index"] = 174;
            await Send(reader, f.Limits, "workplace-other", workplaceCapability, otherEmployer);
            Check(ContractCodec.DecodeWorkplaceResultV3((await Read(reader, f.Limits, workplaceCapability))["result"]!)
                is WorkplaceResultV3Unavailable { Reason: "BUSY" }, "another employer in the same building cannot borrow the first sample");
            var workplace = (JObject)workplaceArgs.DeepClone();
            workplace["kind"] = "workplace";
            workplace["simulationFrame"] = 15;
            workplace["maximumWorkers"] = 20;
            workplace["totalSlots"] = 17;
            workplace["nextOffset"] = JValue.CreateNull();
            workplace["entries"] = new JArray(new JObject {
                ["slot"] = 16, ["citizen"] = new JObject { ["index"] = 278, ["version"] = 2 },
                ["assignedToEmployer"] = true, ["inEmployerBuilding"] = false,
                ["workerEducationLevel"] = 3, ["jobEducationLevel"] = 2, ["workActivity"] = "travellingToEmployer",
                ["workTravel"] = new JObject { ["kind"] = "vehicle",
                    ["vehicle"] = new JObject { ["index"] = 34, ["version"] = 6 },
                    ["line"] = new JObject { ["index"] = 58, ["version"] = 1 } }
            });
            using var workplaceGuard = f.Dispatcher.BeginRead(workplaceCapability, "3", workplaceArgs, f.Observer);
            broker.Complete(workplaceWork, new EntityReadCapture(workplaceWork.Scope, ContractCodec.DecodeWorkplaceResultV3(workplace)));
            var workplaceReply = (await Read(nodeReader, f.Limits, workplaceCapability))["result"]!;
            await broker.WhenIdle;
            Check(JToken.DeepEquals(workplace, workplaceReply), "the actual Read pipe preserves boarded vehicle and line for the exact employer trip");

            const string upgradesCapability = "buildings.upgrades.list";
            var upgradeArgs = (JObject)infrastructureArgs.DeepClone();
            upgradeArgs["offset"] = 16;
            await Send(nodeReader, f.Limits, "upgrades-current", upgradesCapability, upgradeArgs);
            EntityReadBroker.CaptureWork? upgradeWork = null;
            await WaitUntil(() => broker.TryClaim(out upgradeWork));
            Check(upgradeWork!.Query.Kind == EntityReadKind.BuildingUpgrades && upgradeWork.Query.Index == 71 &&
                upgradeWork.Query.PageOffset == 16, "building upgrade observations use the normal Read pipe and exact page");
            var otherPage = (JObject)upgradeArgs.DeepClone();
            otherPage["offset"] = 0;
            await Send(reader, f.Limits, "upgrades-other-page", upgradesCapability, otherPage);
            Check(ContractCodec.DecodeBuildingUpgradesResult((await Read(reader, f.Limits, upgradesCapability))["result"]!)
                is BuildingUpgradesResultUnavailable { Reason: "BUSY" }, "another upgrade page cannot share the first page's capture");
            var upgrades = (JObject)upgradeArgs.DeepClone();
            upgrades["kind"] = "upgrades";
            upgrades["simulationFrame"] = 16;
            upgrades["totalSlots"] = 17;
            upgrades["nextOffset"] = JValue.CreateNull();
            upgrades["installedCoverage"] = "partial";
            upgrades["entries"] = new JArray();
            using var upgradeGuard = f.Dispatcher.BeginRead(upgradesCapability, "1", upgradeArgs, f.Observer);
            broker.Complete(upgradeWork, new EntityReadCapture(upgradeWork.Scope, ContractCodec.DecodeBuildingUpgradesResult(upgrades)));
            var upgradeReply = (await Read(nodeReader, f.Limits, upgradesCapability))["result"]!;
            await broker.WhenIdle;
            Check(JToken.DeepEquals(upgrades, upgradeReply), "the Read pipe keeps a sparse page's cursor and partial coverage");

            const string preflightCapability = "buildings.upgrades.preflight";
            var preflightArgs = (JObject)infrastructureArgs.DeepClone();
            preflightArgs["slot"] = 17;
            preflightArgs["upgrade"] = new JObject { ["index"] = 31, ["version"] = 2, ["nativeId"] = "asset:fixed" };
            await Send(nodeReader, f.Limits, "upgrade-preflight", preflightCapability, preflightArgs);
            EntityReadBroker.CaptureWork? preflightWork = null;
            await WaitUntil(() => broker.TryClaim(out preflightWork));
            Check(preflightWork!.Query.Kind == EntityReadKind.BuildingUpgradePreflight && preflightWork.Query.Index == 71 &&
                preflightWork.Query.PageOffset == 17 && preflightWork.Query.RelatedEntity == (31, 2) &&
                preflightWork.Query.NativeAssetId == "asset:fixed", "the Read pipe preserves the chosen building and exact upgrade candidate");
            var preflight = (JObject)preflightArgs.DeepClone();
            preflight["kind"] = "upgradePreflight";
            preflight["simulationFrame"] = 16;
            preflight["mode"] = "fixed";
            preflight["locked"] = false;
            preflight["localLimit"] = "reached";
            preflight["cityLimit"] = "notRestricted";
            preflight["fixedPose"] = new JObject { ["position"] = new JArray(10d, 2d, 30d), ["rotation"] = new JArray(0d, 0d, 0d, 1d) };
            using var preflightGuard = f.Dispatcher.BeginRead(preflightCapability, "1", preflightArgs, f.Observer);
            broker.Complete(preflightWork, new EntityReadCapture(preflightWork.Scope, ContractCodec.DecodeBuildingUpgradePreflightResult(preflight)));
            var preflightReply = (await Read(nodeReader, f.Limits, preflightCapability))["result"]!;
            await broker.WhenIdle;
            Check(JToken.DeepEquals(preflight, preflightReply), "the Read pipe preserves the exact fixed pose and known limits");

            Check(await Observe(true) is NetworkEdgeResultV4Unavailable { Reason: "SCOPE_CHANGED" } &&
                f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through,
                "an old load's edge is discarded before delivery and no operation is written");
            await Send(nodeReader, f.Limits, "lane-stale", laneCapability, laneArgs);
            var staleLane = ContractCodec.DecodeNetworkLaneResult((await Read(nodeReader, f.Limits, laneCapability))["result"]!);
            Check(staleLane is NetworkLaneResultUnavailable { Reason: "LOADING" } && !broker.TryClaim(out _),
                "a lane request cannot claim a capture while changing cities");
            var discardedLane = laneGuard.GetCurrentResult();
            Check(ContractCodec.DecodeNetworkLaneResult(discardedLane) is NetworkLaneResultUnavailable { Reason: "SCOPE_CHANGED" },
                "a lane sampled under the previous load is discarded before publication");
            Check(ContractCodec.DecodeBuildingInfrastructureResult(infrastructureGuard.GetCurrentResult()) is BuildingInfrastructureResultUnavailable
                { Reason: "SCOPE_CHANGED" }, "building service observations also expire when the load changes");
            Check(ContractCodec.DecodeWorkplaceResultV3(workplaceGuard.GetCurrentResult()) is WorkplaceResultV3Unavailable
                { Reason: "SCOPE_CHANGED" }, "the same building reference cannot retain workplace results across loads");
            Check(ContractCodec.DecodeBuildingUpgradesResult(upgradeGuard.GetCurrentResult()) is BuildingUpgradesResultUnavailable
                { Reason: "SCOPE_CHANGED" }, "the same building reference cannot retain upgrade options across loads");
            Check(ContractCodec.DecodeBuildingUpgradePreflightResult(preflightGuard.GetCurrentResult()) is BuildingUpgradePreflightResultUnavailable
                { Reason: "SCOPE_CHANGED" }, "a prepared upgrade cannot be attributed to the next loaded city");

            static JObject ServiceReading(string service, bool connected, int wanted, int fulfilled) => new JObject {
                ["service"] = service,
                ["reading"] = new JObject { ["kind"] = "observed", ["nativeConnectionFlag"] = connected, ["wanted"] = wanted, ["fulfilled"] = fulfilled }
            };

            async Task<NetworkEdgeResultV4> Observe(bool replaceScope)
            {
                await Send(reader, f.Limits, replaceScope ? "edge-stale" : "edge-current", capability, args);
                EntityReadBroker.CaptureWork? work = null;
                await WaitUntil(() => broker.TryClaim(out work));
                if (!replaceScope)
                {
                    await Send(nodeReader, f.Limits, "node-contended", "network.node.get", nodeArgs);
                    var busy = ContractCodec.DecodeNetworkNodeResultV3((await Read(nodeReader, f.Limits, "network.node.get"))["result"]!);
                    Check(busy is NetworkNodeResultV3Unavailable { Reason: "BUSY" }, "an in-flight edge read prevents a second native network capture");
                    await Send(nodeReader, f.Limits, "lane-contended", laneCapability, laneArgs);
                    var busyLane = ContractCodec.DecodeNetworkLaneResult((await Read(nodeReader, f.Limits, laneCapability))["result"]!);
                    Check(busyLane is NetworkLaneResultUnavailable { Reason: "BUSY" }, "lane reads use the same capture credit");
                }
                if (replaceScope) f.Context.EnterLoading();
                broker.Complete(work!, new EntityReadCapture(work!.Scope, snapshot));
                var reply = await Read(reader, f.Limits, capability);
                await broker.WhenIdle;
                return ContractCodec.DecodeNetworkEdgeResultV4(reply["result"]!);
            }
        }

        private static async Task CheckProcessResourcesPort()
        {
            Program.Stage = "the authenticated resource read samples the local process during loading";
            const string capability = "system.resources.get";
            using var f = new Fixture();
            using var client = await f.Connect("observer", f.ObserverToken);
            long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
            f.Context.EnterLoading();
            long earliest = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await Send(client, f.Limits, "loading-resources", capability, new JObject());
            var result = ContractCodec.DecodeSystemResourcesResultV2((await Read(client, f.Limits, capability))["result"]!);
            Check(result.Graphics == null, "Windows resource sampling leaves GPU facts unknown without a native graphics observer");
            Check(result.InstanceId == f.Identity.InstanceId && result.SampledAtUnixMs >= earliest &&
                result.SystemLogicalProcessors is > 0 && (result.ProcessAffinityLogicalProcessors == null ||
                    result.ProcessAffinityLogicalProcessors <= result.SystemLogicalProcessors),
                "the connected process returns sampled hardware, without waiting for a ready world");
            Check(result.PhysicalTotalBytes is > 0 && result.PhysicalAvailableBytes is >= 0 &&
                result.PhysicalAvailableBytes <= result.PhysicalTotalBytes && result.ProcessWorkingSetBytes is > 0 &&
                result.ProcessPrivateCommitBytes is > 0 && result.ProcessVirtualAvailableBytes is > 0,
                "Windows provides physical memory, process commit and address space as separate observations");
            Check(result.SystemCommitLimitBytes is > 0 && result.SystemCommittedBytes is > 0 &&
                result.SystemCommitAvailableBytes == Math.Max(0, result.SystemCommitLimitBytes.Value - result.SystemCommittedBytes.Value) &&
                result.ProcessCommitAvailableBytes is >= 0, "Windows commit counters agree with their own byte accounting");
            Check(f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through, "resource read creates no operation");
        }

        private static async Task CheckAutosaveSettingsPort()
        {
            Program.Stage = "native autosave settings use scoped authenticated reads";
            using var f = new Fixture(withSaves: true);
            using var client = await f.Connect("observer", f.ObserverToken);
            var broker = f.AutosaveSettings!;
            long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
            f.Context.EnterMenu();
            await Send(client, f.Limits, "autosave-menu", "saves.autosave.get", new JObject());
            AutosaveSettingsReadBroker.CaptureWork? work = null;
            await WaitUntil(() => broker.TryClaim(out work));
            broker.Complete(work!, new AutosaveSettingsCapture(work!.Scope, new AutosaveSettingsValues(false, 600, 0),
                new List<long> { 60, 120, 300, 600, 1800, 3600 }, new List<long> { 0, 1, 2, 3, 10, 50, 100 }));
            var page = ContractCodec.DecodeAutosaveSettingsResult((await Read(client, f.Limits, "saves.autosave.get"))["result"]!);
            Check(page is AutosaveSettingsResultSettings value && value.Scope.GameState == "menu" && value.SettingsScope == "user" &&
                !value.Enabled && value.IntervalSeconds == 600 && value.RetentionCount == 0 &&
                value.AvailableIntervals.SequenceEqual(new long[] { 60, 120, 300, 600, 1800, 3600 }) &&
                value.AvailableRetentionCounts.SequenceEqual(new long[] { 0, 1, 2, 3, 10, 50, 100 }),
                "disabled autosave retains allowed intervals and unlimited user retention");
            await broker.WhenIdle;

            long generation = f.Context.EnterLoading();
            await Send(client, f.Limits, "autosave-loading", "saves.autosave.get", new JObject());
            var unavailable = ContractCodec.DecodeAutosaveSettingsResult((await Read(client, f.Limits, "saves.autosave.get"))["result"]!);
            Check(unavailable is AutosaveSettingsResultUnavailable { Reason: "LOADING" },
                "a loading world does not return stale autosave settings");
            f.Context.ObserveReady(generation, "city-b");
            await Send(client, f.Limits, "autosave-ready", "saves.autosave.get", new JObject());
            await WaitUntil(() => broker.TryClaim(out work));
            broker.Complete(work!, new AutosaveSettingsCapture(work!.Scope, new AutosaveSettingsValues(true, 300, 2),
                new List<long> { 300, 600 }, new List<long> { 0, 1, 2 }));
            page = ContractCodec.DecodeAutosaveSettingsResult((await Read(client, f.Limits, "saves.autosave.get"))["result"]!);
            Check(page is AutosaveSettingsResultSettings next && next.Scope.GameState == "ready" && next.SettingsScope == "user" &&
                next.Enabled && next.IntervalSeconds == 300 && next.RetentionCount == 2,
                "a fresh city scope reports the current user values");
            Check(f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through, "settings reads create no operation or write intent");
        }

        private static async Task CheckSaveListPort()
        {
            Program.Stage = "local save page uses authenticated deferred reads and the actual menu generation";
            using var f = new Fixture(withSaves: true);
            using var client = await f.Connect("observer", f.ObserverToken);
            f.Context.EnterMenu();
            SaveListReadBroker.CaptureWork? work = null;
            const string capability = "saves.list";
            string version = new string('a', 32);
            await Send(client, f.Limits, "empty-local-page", capability, new JObject { ["cursor"] = JValue.CreateNull(), ["limit"] = 4 });
            await WaitUntil(() => f.SaveList!.TryClaim(out work));
            f.SaveList!.Complete(work!, new SaveListCapture(work!.Scope, version, 0, 4, new List<SaveListResultV4PageEntriesItem>()));
            var encoded = (await Read(client, f.Limits, capability))["result"]!;
            var page = ContractCodec.DecodeSaveListResultV4(encoded);
            Check(page is SaveListResultV4Page empty && empty.Scope.GameState == "menu" && empty.Offset == 0 && empty.ListVersion == version &&
                empty.NextCursor is { Offset: 4 } cursor && cursor.InstanceId == empty.Scope.InstanceId &&
                cursor.Generation == empty.Scope.Generation && cursor.ListVersion == version && empty.Entries.Count == 0,
                "an empty page advances over stock slots and returns their version and scope");
            var query = new JObject { ["cursor"] = encoded["nextCursor"]!.DeepClone(), ["limit"] = 4 };
            await f.SaveList.WhenIdle;

            await Send(client, f.Limits, "list-refreshed", capability, query);
            await WaitUntil(() => f.SaveList.TryClaim(out work));
            f.SaveList.Fail(work!, "LIST_CHANGED");
            var changed = ContractCodec.DecodeSaveListResultV4((await Read(client, f.Limits, capability))["result"]!);
            Check(changed is SaveListResultV4Unavailable { Reason: "LIST_CHANGED" }, "the original list was replaced under the same scope");
            await f.SaveList.WhenIdle;

            await Send(client, f.Limits, "stale-local-page", capability, query);
            await WaitUntil(() => f.SaveList.TryClaim(out work));
            f.Context.EnterLoading();
            f.SaveList.Complete(work!, new SaveListCapture(work!.Scope, version, 4, null, new List<SaveListResultV4PageEntriesItem>()));
            var stale = ContractCodec.DecodeSaveListResultV4((await Read(client, f.Limits, capability))["result"]!);
            Check(stale is SaveListResultV4Unavailable { Reason: "SCOPE_CHANGED" }, "a menu capture does not escape its loading boundary");
        }

        private static async Task CheckNewGameMapsPort()
        {
            Program.Stage = "new game map pages use the live menu scope";
            const string capability = "game.maps.list";
            using var f = new Fixture(withSaves: true);
            using var client = await f.Connect("observer", f.ObserverToken);
            var broker = f.NewGameMaps!;
            long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
            var query = new JObject { ["cursor"] = JValue.CreateNull(), ["limit"] = 4 };
            await Send(client, f.Limits, "city-map-list", capability, query);
            Check(await ReadPage() is NewGameMapListResultUnavailable { Reason: "SOURCE_UNAVAILABLE" },
                "an active city does not read a menu map list");

            f.Context.EnterMenu();
            string first = new string('a', 32), second = new string('b', 32);
            string data = new string('c', 32);
            string version = new string('d', 32) + "-x-" + new string('e', 16);
            var entries = new List<NewGameMapListResultPageEntriesItem> {
                new NewGameMapListResultPageEntriesItem { MetadataAssetId = first, DataAssetId = data,
                    DisplayName = "Same name", DefaultThemeId = "Europe", StartingYear = 2025, ContentReady = true },
                new NewGameMapListResultPageEntriesItem { MetadataAssetId = second, DisplayName = "Same name", Locked = true, ContentReady = null }
            };
            query["includeOptions"] = true;
            await Send(client, f.Limits, "menu-maps", capability, query);
            NewGameMapReadBroker.CaptureWork? work = null;
            await WaitUntil(() => broker.TryClaim(out work));
            using (var mapsOnly = broker.Capture(new NewGameMapListQuery { Limit = 4 }))
                Check((string?)((await mapsOnly.Completion)["reason"]) == "BUSY",
                    "a combined map and option read cannot service a maps-only query");
            broker.Complete(work!, new NewGameMapCapture(work!.Scope, new NewGameMapListResultPage {
                Kind = "page", Filter = "custom", SelectedModeId = "Registered mode", Offset = 0, ListVersion = version, Entries = entries,
                Options = new Optional<NewGameMapListResultPageOptions>(new NewGameMapListResultPageOptions
                { ModeIds = new List<string> { "Registered mode", "Another mode" }, ThemeIds = null }) }, 4));
            var result = await ReadPage();
            Check(result is NewGameMapListResultPage page && page.Scope.GameState == "menu" && page.Filter == "custom" &&
                page.SelectedModeId == "Registered mode" && page.NextCursor is { Offset: 4 } cursor &&
                cursor.ListVersion == version && cursor.Generation == page.Scope.Generation &&
                cursor.InstanceId == page.Scope.InstanceId && page.Entries.Count == 2 &&
                page.Entries[0].MetadataAssetId == first &&
                page.Entries[0].DataAssetId == data && page.Entries[1].MetadataAssetId == second &&
                page.Entries[1].Locked && page.Entries[1].ContentReady == null &&
                page.Options.HasValue && page.Options.Value.ModeIds?.Count == 2 && page.Options.Value.ThemeIds == null,
                "current mode and filter, sparse page, distinct same-name maps and unknown qualification remain visible");
            await broker.WhenIdle;

            var continuation = new JObject { ["cursor"] = ContractCodec.EncodeNewGameMapListResult(result)["nextCursor"]!.DeepClone(),
                ["limit"] = 4, ["includeOptions"] = true };
            await Send(client, f.Limits, "refiltered-maps", capability, continuation);
            await WaitUntil(() => broker.TryClaim(out work));
            broker.Fail(work!, "LIST_CHANGED");
            Check(await ReadPage() is NewGameMapListResultUnavailable { Reason: "LIST_CHANGED" },
                "a refreshed map list rejects its previous cursor");
            await broker.WhenIdle;

            await Send(client, f.Limits, "old-menu-maps", capability, new JObject { ["cursor"] = JValue.CreateNull(), ["limit"] = 4 });
            await WaitUntil(() => broker.TryClaim(out work));
            f.Context.EnterLoading();
            broker.Complete(work!, new NewGameMapCapture(work!.Scope, new NewGameMapListResultPage {
                Kind = "page", Filter = "all", ListVersion = new string('d', 32), Offset = 0, Entries = entries }, null));
            Check(await ReadPage() is NewGameMapListResultUnavailable { Reason: "SCOPE_CHANGED" },
                "a transition invalidates a captured menu page");
            Check(f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through, "map reads create no operation or write intent");

            async Task<NewGameMapListResult> ReadPage() =>
                ContractCodec.DecodeNewGameMapListResult((await Read(client, f.Limits, capability))["result"]!);
        }

        private static async Task CheckLocalSaveFingerprintPort()
        {
            Program.Stage = "selected local save fingerprint through the authenticated read port";
            const string capability = "saves.local.fingerprint";
            using var f = new Fixture(withSaves: true);
            using var reader = await f.Connect("observer", f.ObserverToken);
            f.Context.EnterMenu();
            string asset = new string('a', 32), sha = new string('b', 64);
            var arguments = new JObject { ["metadataAssetId"] = asset, ["maximumBytes"] = 4096 };
            var query = ContractCodec.DecodeLocalSaveFingerprintQuery(arguments);
            var fingerprints = f.SaveFingerprints!;
            await Send(reader, f.Limits, "fingerprint", capability, arguments);
            ScopedReadBroker<LocalSaveFingerprintQuery, LocalSaveFingerprintCapture>.CaptureWork? work = null;
            await WaitUntil(() => fingerprints.TryClaim(out work));
            using var same = fingerprints.Capture(query);
            using var different = fingerprints.Capture(new LocalSaveFingerprintQuery { MetadataAssetId = new string('c', 32), MaximumBytes = 4096 });
            Check((string?)(await different.Completion)["reason"] == "BUSY", "one read budget cannot hide a second file capture");
            int reads = 0;
            using var cancelled = fingerprints.Capture(query);
            cancelled.Dispose();
            fingerprints.Complete(work!, new LocalSaveFingerprintCapture(work!.Scope, asset, 4096, requireRead =>
            {
                requireRead();
                reads++;
                return (1024, sha);
            }));
            var response = (await Read(reader, f.Limits, capability))["result"]!;
            Check(response is JObject && (string?)response["kind"] == "found" &&
                (string?)response["scope"]?["gameState"] == "menu" && (string?)response["metadataAssetId"] == asset &&
                (long?)response["fingerprint"]?["bytes"] == 1024 && (string?)response["fingerprint"]?["sha256"] == sha &&
                JToken.DeepEquals(response, await same.Completion) && reads == 1,
                "the named pipe publishes a shareable exact-version value from a single read");
            await fingerprints.WhenIdle;

            await Send(reader, f.Limits, "fingerprint-too-large", capability, arguments);
            await WaitUntil(() => fingerprints.TryClaim(out work));
            fingerprints.Complete(work!, new LocalSaveFingerprintCapture(work!.Scope, asset, 4096, _ => (4097, sha)));
            Check((string?)(await Read(reader, f.Limits, capability))["result"]?["reason"] == "CAPTURE_FAILED",
                "a result above the caller's read budget cannot publish");
            await fingerprints.WhenIdle;

            await Send(reader, f.Limits, "fingerprint-stale", capability, arguments);
            await WaitUntil(() => fingerprints.TryClaim(out work));
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            bool finishedRead = false;
            fingerprints.Complete(work!, new LocalSaveFingerprintCapture(work!.Scope, asset, 4096, requireRead =>
            {
                requireRead();
                started.SetResult(true);
                if (!release.Wait(5000)) throw new TimeoutException("Fingerprint fixture release missing.");
                requireRead();
                finishedRead = true;
                return (1024, sha);
            }));
            try
            {
                await Program.MustComplete(started.Task);
                Check(!fingerprints.WhenIdle.IsCompleted, "fingerprint IO still owns the read slot");
                f.Context.EnterLoading();
            }
            finally { release.Set(); }
            Check((string?)(await Read(reader, f.Limits, capability))["result"]?["reason"] == "SCOPE_CHANGED" && !finishedRead,
                "the worker stops reading a prior generation and reports its scope change");
            await fingerprints.WhenIdle;

            f.Context.EnterMenu();
            using var alone = fingerprints.Capture(query);
            await WaitUntil(() => fingerprints.TryClaim(out work));
            var running = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var resume = new ManualResetEventSlim();
            finishedRead = false;
            fingerprints.Complete(work!, new LocalSaveFingerprintCapture(work!.Scope, asset, 4096, requireRead =>
            {
                requireRead();
                running.SetResult(true);
                if (!resume.Wait(5000)) throw new TimeoutException("Fingerprint fixture resume missing.");
                requireRead();
                finishedRead = true;
                return (1024, sha);
            }));
            try
            {
                await Program.MustComplete(running.Task);
                alone.Dispose();
                Check(!fingerprints.WhenIdle.IsCompleted, "the cancelled consumer cannot free the active reader's slot");
            }
            finally { resume.Set(); }
            await Program.MustComplete(fingerprints.WhenIdle);
            Check(alone.Completion.IsCanceled && !finishedRead, "the reader stops after its last consumer cancels");
        }

        private static async Task CheckZonePaintPort(bool bufferMismatch = false)
        {
            Program.Stage = "authenticated zone paint admission and original receipt";
            const string capability = "zoning.paint";
            using var f = new Fixture(withSaves: true);
            using var client = await f.Connect();
            var scope = f.Context.Read();
            await Send(client, f.Limits, "issue", "tasks.context.issue", new JObject {
                ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture)
            });
            var issued = ContractCodec.DecodeTaskWriteContext((await Read(client, f.Limits, "tasks.context.issue"))["result"]!);
            var key = new OperationSubmissionKey { WriteContextId = issued.WriteContextId, RequestId = "clear-zone" };
            var arguments = ContractCodec.EncodeZonePaintCommitQuery(new ZonePaintCommitQuery {
                Selection = new ZonePaintQuery {
                    Scope = new ZonePaintQueryScope { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    Points = new List<ZonePaintQueryPointsItem> { new() { X = 0, Z = 0 }, new() { X = 24.125, Z = 0 }, new() { X = 24.125, Z = 16 } },
                    Target = null
                },
                CandidateVersion = new string('a', 64), SubmissionKey = key
            });
            using (var readOnly = await f.Connect("observer", f.ObserverToken))
            {
                await Send(readOnly, f.Limits, "read-only-paint", capability, arguments);
                Check((string?)(await ReadAny(readOnly, f.Limits))["code"] == "UNAUTHORIZED", "a Read grant cannot admit a zone edit");
            }
            var malformed = (JObject)arguments.DeepClone(); malformed["candidateVersion"] = new string('g', 64);
            await Send(client, f.Limits, "bad-version", capability, malformed);
            Check((string?)(await ReadAny(client, f.Limits))["code"] == "INVALID_ARGUMENT", "invalid candidate encoding does not consume the submission key");
            await Send(client, f.Limits, "paint", capability, arguments);
            var admitted = ContractCodec.DecodeSaveCreateResult((await Read(client, f.Limits, capability))["result"]!);
            Check(admitted.SubmissionKey.WriteContextId == key.WriteContextId && admitted.SubmissionKey.RequestId == key.RequestId,
                "the authenticated write echoes the original key");

            int applications = 0;
            LocalSaveExecutor forbiddenSave = (_, _, _) => throw new InvalidOperationException("Zone paint cannot save the city.");
            ZonePaintExecutor execute = (id, source, target, apply) => {
                Check(source.Generation == scope.Generation && target.Selection.TargetId == null &&
                    target.Selection.ToQuery().Points[1].X == 24.125 && target.CandidateVersion == new string('a', 64),
                    "the scheduled write keeps the exact clear selection, generation and candidate version");
                if (bufferMismatch) return new ZonePaintFinished(id, SubmissionKnowledge.NotSubmitted, "ZONE_PAINT_BUFFER_MISMATCH");
                apply(() => applications++);
                return new ZonePaintFinished(id, SubmissionKnowledge.Submitted, "ZONE_PAINT_READBACK_INCOMPLETE", 2, 1);
            };
            await Program.MustComplete(f.Ops.DrainAsync(admitted.OperationId));
            f.Ops.AdvanceScheduledOperation(new(forbiddenSave, zonePaint: execute));
            await Program.MustComplete(f.Ops.DrainAsync(admitted.OperationId));
            f.Ops.AdvanceScheduledOperation(new(forbiddenSave, zonePaint: execute));
            await Program.MustComplete(f.Ops.DrainAsync(admitted.OperationId));
            await Send(client, f.Limits, "same-paint", capability, arguments);
            Check((string?)(await Read(client, f.Limits, capability))["result"]?["operationId"] == admitted.OperationId &&
                applications == (bufferMismatch ? 0 : 1),
                "retrying the original key returns the operation and does not reapply it");
            using var observer = await f.Connect("observer", f.ObserverToken);
            var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = arguments["submissionKey"]!.DeepClone() };
            await Send(observer, f.Limits, "read-paint", "operations.get", new JObject { ["selector"] = selector });
            var reply = ContractCodec.DecodeOperationLookupV43((await Read(observer, f.Limits, "operations.get"))["result"]!);
            var lookup = (reply.Result as OperationLookupV43ResultLive)?.Lookup as OperationLookupV43ResultLiveLookupZonePaintFound;
            Check(bufferMismatch
                ? lookup is { State: "failed", MayHaveApplied: false, Receipt: { ReasonCode: "ZONE_PAINT_BUFFER_MISMATCH",
                    SubmissionKnowledge: "notSubmitted", VerifiedCells: null, PlannedCells: null } }
                : lookup is { State: "unknown", MayHaveApplied: true, Receipt: { VerifiedCells: 1, PlannedCells: 2 } },
                "the original key distinguishes a rejected command buffer from partial verification after playback");
        }

        private static async Task CheckBuildingServicePolicyPort()
        {
            Program.Stage = "facility policy admission, guarded native submission and persistent lookup";
            using var f = new Fixture(withSaves: true);
            using var writer = await f.Connect();
            var scope = f.Context.Read();
            const string capability = "buildings.service-policy.set";
            var key = new JObject { ["writeContextId"] = f.Ops.IssueWriteContext(f.Grants.Read("probe")!), ["requestId"] = "empty-landfill" };
            var arguments = new JObject {
                ["submissionKey"] = key,
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["target"] = new JObject { ["building"] = new JObject { ["index"] = 44, ["version"] = 3 },
                    ["policy"] = "emptying", ["expected"] = false, ["desired"] = true }
            };
            using (var denied = await f.Connect("observer", f.ObserverToken))
            {
                await Send(denied, f.Limits, "read-cannot-write", capability, arguments);
                Check((string?)(await ReadAny(denied, f.Limits))["code"] == "UNAUTHORIZED", "Read grant cannot submit a policy");
            }
            using var reader = await f.Connect("observer", f.ObserverToken);
            await Send(writer, f.Limits, "empty-landfill-first", capability, arguments);
            var accepted = ContractCodec.DecodeSaveCreateResult((await Read(writer, f.Limits, capability))["result"]!);
            await Program.MustComplete(f.Ops.DrainAsync(accepted.OperationId));

            await Send(writer, f.Limits, "empty-landfill-repeat", capability, arguments);
            Check((string?)(await Read(writer, f.Limits, capability))["result"]!["operationId"] == accepted.OperationId,
                "the same command returns the original operation");
            var conflict = (JObject)arguments.DeepClone();
            conflict["target"]!["desired"] = false;
            await Send(writer, f.Limits, "empty-landfill-conflict", capability, conflict);
            Check((string?)(await ReadAny(writer, f.Limits))["code"] == "IDEMPOTENCY_CONFLICT", "the same key cannot set another value");

            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Policy writes do not save the city.");
            BuildingServicePolicyExecutor applyPolicy = (id, source, target, apply) =>
            {
                Check(source.InstanceId == scope.InstanceId && source.Generation == scope.Generation &&
                    target is { Index: 44, Version: 3, Policy: "emptying", Expected: false, Desired: true },
                    "the executor receives the exact approved change");
                apply(() => calls++);
                apply(() => calls++);
                return Task.FromResult(new BuildingServicePolicyFinished(id, SubmissionKnowledge.Submitted, "SERVICE_POLICY_APPLIED", true));
            };
            f.Ops.AdvanceScheduledOperation(new(noSave, servicePolicy: applyPolicy));
            Check(calls == 0, "the guarded callback awaits durable commit intent");
            await Program.MustComplete(f.Ops.DrainAsync(accepted.OperationId));
            f.Ops.AdvanceScheduledOperation(new(noSave, servicePolicy: applyPolicy));
            await Program.MustComplete(f.Ops.DrainAsync(accepted.OperationId));
            await Send(reader, f.Limits, "service-policy-result", "operations.get",
                new JObject { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() } });
            var result = ContractCodec.DecodeOperationLookupV43((await Read(reader, f.Limits, "operations.get"))["result"]!);
            Check(calls == 1 && result.Result is OperationLookupV43ResultLive {
                Lookup: OperationLookupV43ResultLiveLookupBuildingServicePolicyFound { State: "succeeded", Durability: "durable",
                    Target: { Desired: true }, Receipt: { Observed: true, SubmissionKnowledge: "submitted" } } },
                "one native submission is paired with its exact durable readback");

            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(prefix.Records.Skip(1).All(row => row.SchemaRevision == 29), "facility policy uses the durable typed journal frames");
            var checkpoint = HistoryProjection.FromConfirmedPrefix(prefix, "probe", Program.ProductVersion, scope.InstanceId, new string('c', 64), 1);
            var bytes = new byte[HistoryFrameCodec.RequiredCapacity(checkpoint)];
            int written = HistoryFrameCodec.Encode(checkpoint, bytes);
            var recovered = HistoryFrameCodec.Decode(bytes, written);
            Check(recovered.Select(accepted.OperationId).BuildingServicePolicy != null,
                "checkpoint decode retains the selected policy operation");

            f.Context.ObserveReady(f.Context.EnterLoading(), "city-b");
            var stale = (JObject)arguments.DeepClone();
            stale["submissionKey"]!["writeContextId"] = f.Ops.IssueWriteContext(f.Grants.Read("probe")!);
            stale["submissionKey"]!["requestId"] = "old-building";
            await Send(writer, f.Limits, "service-policy-old-building", capability, stale);
            Check((string?)(await ReadAny(writer, f.Limits))["code"] == "STALE_CONTEXT", "a new load rejects an older building scope");
        }

        private static async Task CheckBuildingServiceDistrictPort()
        {
            Program.Stage = "facility district admission, guarded native submission and persistent lookup";
            using var f = new Fixture(withSaves: true, withEntityReads: true);
            using var writer = await f.Connect();
            using var reader = await f.Connect("observer", f.ObserverToken);
            var scope = f.Context.Read();
            string generation = scope.Generation.ToString();
            var scopeArgs = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation };
            const string list = "districts.list";
            var directoryQuery = new JObject {
                ["scope"] = scopeArgs.DeepClone(), ["districtType"] = "district", ["offset"] = 16
            };
            await Send(reader, f.Limits, "find-facility-district", list, directoryQuery);
            EntityReadBroker.CaptureWork? discovery = null;
            await WaitUntil(() => f.EntityReads!.TryClaim(out discovery));
            Check(discovery!.Query.Kind == EntityReadKind.DistrictList && discovery.Query.DistrictType == "district" &&
                discovery.Query.PageOffset == 16 && discovery.Query.MatchesScope(scope),
                "the authenticated directory request carries the district type, current loaded city and page");
            using var directoryGuard = f.Dispatcher.BeginRead(list, "1", directoryQuery, f.Observer);
            f.EntityReads!.Complete(discovery, new EntityReadCapture(scope, new DistrictListResultDistricts {
                Kind = "districts", Scope = new() { InstanceId = scope.InstanceId, Generation = generation },
                DistrictType = "district", SimulationFrame = 45, Offset = 16, TotalSlots = 17, NextOffset = null,
                Entries = new() { new() { Slot = 16, District = new() { Index = 18, Version = 2 },
                    NativeLabel = new() { Value = "河畔区", Reason = null }, Center = new() { X = 120, Y = 4, Z = 60 } } }
            }));
            var page = (await Read(reader, f.Limits, list))["result"]!;
            var district = ContractCodec.DecodeDistrictListResult(page) as DistrictListResultDistricts;
            Check(district?.Entries.Single() is { NativeLabel: { Value: "河畔区" }, Center: { X: 120 }, District: { Version: 2 } },
                "discovery returns the displayed name, location and exact native district identity");
            const string capability = "buildings.service-district.set";
            var key = new JObject { ["writeContextId"] = f.Ops.IssueWriteContext(f.Grants.Read("probe")!), ["requestId"] = "assign-facility-district" };
            var arguments = new JObject {
                ["submissionKey"] = key,
                ["scope"] = scopeArgs.DeepClone(),
                ["target"] = new JObject { ["building"] = new JObject { ["index"] = 44, ["version"] = 3 },
                    ["district"] = page["entries"]![0]!["district"]!.DeepClone(),
                    ["districtType"] = "district", ["expected"] = false, ["desired"] = true }
            };
            using (var denied = await f.Connect("observer", f.ObserverToken))
            {
                await Send(denied, f.Limits, "read-cannot-write", capability, arguments);
                Check((string?)(await ReadAny(denied, f.Limits))["code"] == "UNAUTHORIZED", "Read grant cannot submit a service assignment");
            }
            await Send(writer, f.Limits, "assign-facility-district-first", capability, arguments);
            var accepted = ContractCodec.DecodeSaveCreateResult((await Read(writer, f.Limits, capability))["result"]!);
            await Program.MustComplete(f.Ops.DrainAsync(accepted.OperationId));

            await Send(writer, f.Limits, "assign-facility-district-repeat", capability, arguments);
            Check((string?)(await Read(writer, f.Limits, capability))["result"]!["operationId"] == accepted.OperationId,
                "the same command returns the original operation");
            var conflict = (JObject)arguments.DeepClone();
            conflict["target"]!["district"]!["version"] = 3;
            await Send(writer, f.Limits, "assign-facility-district-conflict", capability, conflict);
            Check((string?)(await ReadAny(writer, f.Limits))["code"] == "IDEMPOTENCY_CONFLICT", "the same key cannot change the district version");

            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("District writes do not save the city.");
            BuildingServiceDistrictExecutor applyDistrict = (id, source, target, apply) =>
            {
                Check(source.InstanceId == scope.InstanceId && source.Generation == scope.Generation &&
                    target is { Index: 44, Version: 3, DistrictIndex: 18, DistrictVersion: 2, DistrictType: "district", Expected: false, Desired: true },
                    "the executor receives the exact approved change");
                apply(() => calls++);
                apply(() => calls++);
                return new BuildingServiceDistrictFinished(id, SubmissionKnowledge.Submitted, "SERVICE_DISTRICT_APPLIED", true);
            };
            f.Ops.AdvanceScheduledOperation(new(noSave, serviceDistrict: applyDistrict));
            Check(calls == 0, "the guarded callback awaits durable commit intent");
            await Program.MustComplete(f.Ops.DrainAsync(accepted.OperationId));
            f.Ops.AdvanceScheduledOperation(new(noSave, serviceDistrict: applyDistrict));
            await Program.MustComplete(f.Ops.DrainAsync(accepted.OperationId));
            await Send(reader, f.Limits, "service-district-result", "operations.get",
                new JObject { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() } });
            var result = ContractCodec.DecodeOperationLookupV43((await Read(reader, f.Limits, "operations.get"))["result"]!);
            Check(calls == 1 && result.Result is OperationLookupV43ResultLive {
                Lookup: OperationLookupV43ResultLiveLookupBuildingServiceDistrictFound { State: "succeeded", Durability: "durable",
                    Target: { Desired: true }, Receipt: { Observed: true, SubmissionKnowledge: "submitted" } } },
                "one native submission is paired with its exact durable readback");

            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(prefix.Records.Skip(1).All(row => row.SchemaRevision == 30), "facility district uses the durable typed journal frames");
            foreach (var row in prefix.Records.Skip(1))
            {
                var frame = JournalFrameCodec.Encode(row, out int length);
                using var input = new MemoryStream(frame, 0, length);
                Check(JournalFrameCodec.Read(input)?.SchemaRevision == 30, "assignment journal frames decode at their recorded revision");
            }
            var checkpoint = HistoryProjection.FromConfirmedPrefix(prefix, "probe", Program.ProductVersion, scope.InstanceId, new string('c', 64), 1);
            var bytes = new byte[HistoryFrameCodec.RequiredCapacity(checkpoint)];
            int written = HistoryFrameCodec.Encode(checkpoint, bytes);
            var recovered = HistoryFrameCodec.Decode(bytes, written);
            Check(recovered.Select(accepted.OperationId).BuildingServiceDistrict != null,
                "checkpoint decode retains the selected assignment operation");

            f.Context.ObserveReady(f.Context.EnterLoading(), "city-b");
            Check((string?)directoryGuard.GetCurrentResult()["reason"] == "SCOPE_CHANGED",
                "a previous directory page is invalidated before it could be published into another loaded city");
            var stale = (JObject)arguments.DeepClone();
            stale["submissionKey"]!["writeContextId"] = f.Ops.IssueWriteContext(f.Grants.Read("probe")!);
            stale["submissionKey"]!["requestId"] = "old-building";
            await Send(writer, f.Limits, "service-district-old-building", capability, stale);
            Check((string?)(await ReadAny(writer, f.Limits))["code"] == "STALE_CONTEXT", "a new load rejects an older building scope");
        }

        internal static async Task<int> RunEconomyTaxAsync()
        {
            int previous = checks;
            Program.Stage = "one tax change with a durable readback of normalized rates";
            const string tool = "economy.taxes.set";
            using var fixture = new Fixture(withSaves: true);
            using var writer = await fixture.Connect();
            using var reader = await fixture.Connect("observer", fixture.ObserverToken);
            var scope = fixture.Context.Read();
            var key = new JObject { ["writeContextId"] = fixture.Ops.IssueWriteContext(fixture.Grants.Read("probe")!),
                ["requestId"] = "food-tax" };
            var args = new JObject {
                ["submissionKey"] = key,
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["target"] = new JObject { ["area"] = "commercial", ["educationLevel"] = JValue.CreateNull(),
                    ["resource"] = "Food", ["expectedPercent"] = 5, ["desiredPercent"] = -2 }
            };
            using (var unauthorized = await fixture.Connect("observer", fixture.ObserverToken))
            {
                await Send(unauthorized, fixture.Limits, "tax-read-only", tool, args);
                Check((string?)(await ReadAny(unauthorized, fixture.Limits))["code"] == "UNAUTHORIZED", "read scope cannot set tax rates");
            }
            await Send(writer, fixture.Limits, "tax-set", tool, args);
            var accepted = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, tool))["result"]!);
            await Program.MustComplete(fixture.Ops.DrainAsync(accepted.OperationId));

            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Tax changes never save a city.");
            var executors = new ScheduledOperationExecutors(noSave, economyTax: (id, source, target, apply) =>
            {
                Check(source.Generation == scope.Generation && target is
                    { Area: "commercial", Resource: "Food", ExpectedPercent: 5, DesiredPercent: -2 },
                    "tax executor receives the original setting and values");
                apply(() => calls++);
                var observation = new EconomyTaxObservation {
                    SelectedPercent = -2, CityPercent = 10,
                    ResidentialPercent = 10, CommercialPercent = 7, IndustrialPercent = 10, OfficePercent = 10,
                    ResidentialByEducation = new() { 5, 6, 8, 10, 12 }, ResourceNames = new() { "Food" },
                    CommercialByResource = new() { -2 }, IndustrialByResource = new() { 7 }, OfficeByResource = new() { null },
                };
                for (int i = 1; i < 41; i++)
                {
                    observation.ResourceNames.Add("FixtureProduct" + i);
                    observation.CommercialByResource.Add(int.MinValue);
                    observation.IndustrialByResource.Add(int.MinValue);
                    observation.OfficeByResource.Add(int.MinValue);
                }
                return new EconomyTaxFinished(id, SubmissionKnowledge.Submitted, "TAX_RATE_APPLIED", observation);
            });
            fixture.Ops.AdvanceScheduledOperation(executors);
            Check(calls == 0, "tax change waits for durable intent");
            await Program.MustComplete(fixture.Ops.DrainAsync(accepted.OperationId));
            fixture.Ops.AdvanceScheduledOperation(executors);
            await Program.MustComplete(fixture.Ops.DrainAsync(accepted.OperationId));

            await Send(writer, fixture.Limits, "tax-replay", tool, args);
            Check((string?)(await Read(writer, fixture.Limits, tool))["result"]!["operationId"] == accepted.OperationId,
                "replaying the original fiscal key returns the existing operation");
            await Send(reader, fixture.Limits, "tax-receipt", "operations.get",
                new JObject { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() } });
            var result = ContractCodec.DecodeOperationLookupV43((await Read(reader, fixture.Limits, "operations.get"))["result"]!).Result;
            Check(calls == 1 && result is OperationLookupV43ResultLive { Lookup: OperationLookupV43ResultLiveLookupEconomyTaxFound {
                State: "succeeded", Durability: "durable", Receipt: { Observed: { SelectedPercent: -2, CommercialPercent: 7,
                    ResourceNames: { Count: 41 } } } } }, "tax receipt preserves changed baseline and complete rates in one durable record");

            const string feeTool = "economy.services.fee.set";
            var feeKey = new JObject { ["writeContextId"] = key["writeContextId"]!.DeepClone(), ["requestId"] = "water-fee" };
            var feeArgs = new JObject {
                ["submissionKey"] = feeKey, ["scope"] = args["scope"]!.DeepClone(),
                ["target"] = new JObject { ["servicePrefab"] = new JObject { ["index"] = 14, ["version"] = 2 },
                    ["resource"] = "Water", ["expectedRate"] = 0.1d, ["desiredRate"] = 0d }
            };
            await Send(writer, fixture.Limits, "fee-set", feeTool, feeArgs);
            var feeAccepted = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, feeTool))["result"]!);
            await Program.MustComplete(fixture.Ops.DrainAsync(feeAccepted.OperationId));
            int feeCalls = 0;
            var fees = new ScheduledOperationExecutors(noSave, economyServiceFee: (id, source, target, apply) =>
            {
                Check(source.Generation == scope.Generation && target is
                    { Index: 14, Version: 2, Resource: "Water", ExpectedRate: 0.1f, DesiredRate: 0 },
                    "service fee accepts a native single-precision original and passes one city fee");
                apply(() => feeCalls++);
                return new EconomyServiceFeeFinished(id, SubmissionKnowledge.Submitted, "SERVICE_FEE_APPLIED", 0);
            });
            fixture.Ops.AdvanceScheduledOperation(fees);
            Check(feeCalls == 0, "service fee waits for durable intent");
            await Program.MustComplete(fixture.Ops.DrainAsync(feeAccepted.OperationId));
            fixture.Ops.AdvanceScheduledOperation(fees);
            await Program.MustComplete(fixture.Ops.DrainAsync(feeAccepted.OperationId));

            feeArgs["target"]!["expectedRate"] = (double)0.1f;
            await Send(writer, fixture.Limits, "fee-replay", feeTool, feeArgs);
            Check((string?)(await Read(writer, fixture.Limits, feeTool))["result"]!["operationId"] == feeAccepted.OperationId && feeCalls == 1,
                "same original key and native fee value replay without another write");

            const string loanTool = "economy.loan.set";
            var loanKey = new JObject { ["writeContextId"] = key["writeContextId"]!.DeepClone(), ["requestId"] = "repay-loan" };
            var loanArgs = new JObject {
                ["submissionKey"] = loanKey, ["scope"] = args["scope"]!.DeepClone(),
                ["target"] = new JObject { ["expectedPrincipal"] = 12000, ["desiredPrincipal"] = 0 }
            };
            await Send(writer, fixture.Limits, "loan-set", loanTool, loanArgs);
            var loanId = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, loanTool))["result"]!).OperationId;
            await Program.MustComplete(fixture.Ops.DrainAsync(loanId));
            int loanCalls = 0;
            var settlement = new TaskCompletionSource<EconomyLoanFinished>(TaskCreationOptions.RunContinuationsAsynchronously);
            var loans = new ScheduledOperationExecutors(noSave, economyLoan: (id, source, target, apply) =>
            {
                Check(id == loanId && source.Generation == scope.Generation &&
                    target is { ExpectedPrincipal: 12000, DesiredPrincipal: 0 }, "loan executor receives the exact scoped principals");
                apply(() => loanCalls++);
                return settlement.Task;
            });
            var loanLookup = new JObject { ["selector"] = new JObject {
                ["kind"] = "submissionKey", ["submissionKey"] = loanKey.DeepClone()
            } };
            try
            {
                fixture.Ops.AdvanceScheduledOperation(loans);
                Check(loanCalls == 0, "loan queue waits for durable intent");
                await Program.MustComplete(fixture.Ops.DrainAsync(loanId));
                fixture.Ops.AdvanceScheduledOperation(loans);
                await Send(reader, fixture.Limits, "loan-pending", "operations.get", loanLookup);
                var pending = ContractCodec.DecodeOperationLookupV43((await Read(reader, fixture.Limits, "operations.get"))["result"]!).Result;
                Check(loanCalls == 1 && pending is OperationLookupV43ResultLive {
                    Lookup: OperationLookupV43ResultLiveLookupEconomyLoanFound { Receipt: null } },
                    "a queued native request cannot report a settled loan");
                await Send(writer, fixture.Limits, "loan-replay", loanTool, loanArgs);
                Check((string?)(await Read(writer, fixture.Limits, loanTool))["result"]!["operationId"] == loanId && loanCalls == 1,
                    "retrying an unsettled loan retains its key without queuing another change");
            }
            finally
            {
                settlement.TrySetResult(new EconomyLoanFinished(loanId, SubmissionKnowledge.Submitted, "LOAN_PRINCIPAL_OBSERVED", 0));
            }
            await Program.MustComplete(fixture.Ops.DrainAsync(loanId));
            await Send(reader, fixture.Limits, "loan-settled", "operations.get", loanLookup);
            var settled = ContractCodec.DecodeOperationLookupV43((await Read(reader, fixture.Limits, "operations.get"))["result"]!).Result;
            Check(settled is OperationLookupV43ResultLive {
                Lookup: OperationLookupV43ResultLiveLookupEconomyLoanFound { State: "succeeded", Durability: "durable", Receipt: { Observed: 0 } } },
                "readback of zero principal confirms a fully repaid loan");

            const string budgetTool = "economy.services.budget.set";
            var budgetKey = new JObject { ["writeContextId"] = key["writeContextId"]!.DeepClone(), ["requestId"] = "water-budget" };
            var budgetArgs = new JObject {
                ["submissionKey"] = budgetKey, ["scope"] = args["scope"]!.DeepClone(),
                ["target"] = new JObject { ["servicePrefab"] = feeArgs["target"]!["servicePrefab"]!.DeepClone(),
                    ["expectedPercent"] = 100, ["desiredPercent"] = 150 }
            };
            var outsideRange = (JObject)budgetArgs.DeepClone();
            outsideRange["target"]!["desiredPercent"] = 151;
            Check(!ContractCatalog.Validate(SchemaIds.EconomyServiceBudgetSetQuery, outsideRange).Valid,
                "service budget rejects a percentage beyond the native slider limit");
            await Send(writer, fixture.Limits, "budget-set", budgetTool, budgetArgs);
            var budgetId = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, budgetTool))["result"]!).OperationId;
            await Program.MustComplete(fixture.Ops.DrainAsync(budgetId));
            int budgetCalls = 0;
            var budgets = new ScheduledOperationExecutors(noSave, economyServiceBudget: (id, source, target, apply) =>
            {
                Check(source.Generation == scope.Generation &&
                    target is { Index: 14, Version: 2, ExpectedPercent: 100, DesiredPercent: 150 },
                    "budget authority identifies the exact service and original percentage");
                apply(() => budgetCalls++);
                return new EconomyServiceBudgetFinished(id, SubmissionKnowledge.Submitted, "SERVICE_BUDGET_APPLIED", 150);
            });
            fixture.Ops.AdvanceScheduledOperation(budgets);
            await Program.MustComplete(fixture.Ops.DrainAsync(budgetId));
            fixture.Ops.AdvanceScheduledOperation(budgets);
            await Program.MustComplete(fixture.Ops.DrainAsync(budgetId));
            await Send(reader, fixture.Limits, "budget-readback", "operations.get", new JObject { ["selector"] = new JObject {
                ["kind"] = "submissionKey", ["submissionKey"] = budgetKey.DeepClone()
            } });
            var budgetReadback = ContractCodec.DecodeOperationLookupV43((await Read(reader, fixture.Limits, "operations.get"))["result"]!).Result;
            Check(budgetCalls == 1 && budgetReadback is OperationLookupV43ResultLive {
                Lookup: OperationLookupV43ResultLiveLookupEconomyServiceBudgetFound { State: "succeeded", Receipt: { Observed: 150 } } },
                "public fiscal readback returns the actual configured percentage");

            const string policyTool = "city.policies.set";
            var policyKey = new JObject { ["writeContextId"] = key["writeContextId"]!.DeepClone(), ["requestId"] = "city-policy" };
            var policyArgs = new JObject {
                ["submissionKey"] = policyKey, ["scope"] = args["scope"]!.DeepClone(),
                ["target"] = new JObject {
                    ["policy"] = new JObject { ["index"] = 51, ["version"] = 4 },
                    ["district"] = new JObject { ["index"] = 61, ["version"] = 3 },
                    ["expected"] = new JObject { ["active"] = false, ["adjustment"] = 0.1 },
                    ["desired"] = new JObject { ["active"] = true, ["adjustment"] = 0.2 },
                    ["replaces"] = new JObject { ["index"] = 66, ["version"] = 3 }
                }
            };
            await Send(writer, fixture.Limits, "policy-set", policyTool, policyArgs);
            var policyId = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, policyTool))["result"]!).OperationId;
            await Program.MustComplete(fixture.Ops.DrainAsync(policyId));
            int policyCalls = 0;
            var cityPolicies = new ScheduledOperationExecutors(noSave, cityPolicy: (id, source, target, apply) =>
            {
                Check(source.Generation == scope.Generation && target.Index == 51 && target.Version == 4 &&
                    target.Expected == (false, (double?)0.1f) && target.Desired == (true, (double?)0.2f) &&
                    target.Replaces == (66, 3) && target.District == (61, 3),
                    "the policy authority preserves the loaded city, exact district, native value and exclusive member");
                apply(() => policyCalls++);
                return Task.FromResult(new CityPolicyFinished(id, SubmissionKnowledge.Submitted, "CITY_POLICY_APPLIED", target.Desired));
            });
            fixture.Ops.AdvanceScheduledOperation(cityPolicies);
            await Program.MustComplete(fixture.Ops.DrainAsync(policyId));
            fixture.Ops.AdvanceScheduledOperation(cityPolicies);
            await Program.MustComplete(fixture.Ops.DrainAsync(policyId));
            policyArgs["target"]!["desired"]!["adjustment"] = (double)0.2f;
            await Send(writer, fixture.Limits, "policy-retry", policyTool, policyArgs);
            var retryPolicy = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, policyTool))["result"]!);
            Check(retryPolicy.OperationId == policyId && policyCalls == 1,
                "the same native adjustment with the original key does not reapply the policy");
            policyArgs["target"]!["district"]!["version"] = 4;
            await Send(writer, fixture.Limits, "policy-different-district", policyTool, policyArgs);
            Check((string?)(await ReadAny(writer, fixture.Limits))["code"] == "IDEMPOTENCY_CONFLICT" && policyCalls == 1,
                "the same policy and key cannot change a different district generation");
            await Send(reader, fixture.Limits, "policy-readback", "operations.get", new JObject {
                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = policyKey.DeepClone() }
            });
            var policyReadback = ContractCodec.DecodeOperationLookupV43((await Read(reader, fixture.Limits, "operations.get"))["result"]!).Result;
            Check(policyReadback is OperationLookupV43ResultLive {
                Lookup: OperationLookupV43ResultLiveLookupCityPolicyFound { State: "succeeded", Target: { Replaces: { Index: 66 } },
                    Receipt: { Observed: { Active: true, Adjustment: (double)0.2f } } } },
                "policy readback includes the verified state and exclusive policy intent");

            const string modTool = "mods.placemaker.apply";
            var modKey = new JObject { ["writeContextId"] = key["writeContextId"]!.DeepClone(), ["requestId"] = "bounded-build" };
            var modArgs = new JObject {
                ["submissionKey"] = modKey, ["scope"] = args["scope"]!.DeepClone(),
                ["target"] = new JObject { ["kind"] = "build", ["preview"] = new string('a', 32), ["maxCost"] = 1500, ["maxUpkeep"] = 75 },
            };
            await Send(writer, fixture.Limits, "mod-apply", modTool, modArgs);
            var modId = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, modTool))["result"]!).OperationId;
            await Program.MustComplete(fixture.Ops.DrainAsync(modId));
            int submits = 0;
            var providers = new ScheduledOperationExecutors(noSave, modAction: (id, source, target, apply) =>
            {
                Check(source.Generation == scope.Generation && target is PendingModAction<PlacemakerApplyQuery> pending &&
                    pending.Request.Target is PlacemakerApplyQueryTargetBuild { MaxCost: 1500, MaxUpkeep: 75 } &&
                    target.ActionId == "placemaker.build", "only the original scoped, typed command reaches the provider");
                apply(() => submits++);
                apply(() => submits++);
                return Task.FromResult(new ModActionFinished(id, SubmissionKnowledge.Submitted, "PARTIAL_BUILD", "partial", "17", 2));
            });
            fixture.Ops.AdvanceScheduledOperation(providers);
            await Program.MustComplete(fixture.Ops.DrainAsync(modId));
            fixture.Ops.AdvanceScheduledOperation(providers);
            await Program.MustComplete(fixture.Ops.DrainAsync(modId));
            modArgs["target"] = new JObject { ["maxCost"] = 1500.0, ["maxUpkeep"] = 75.0,
                ["preview"] = new string('a', 32), ["kind"] = "build" };
            await Send(writer, fixture.Limits, "mod-retry", modTool, modArgs);
            var retried = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, modTool))["result"]!);
            Check(retried.OperationId == modId && submits == 1, "a reordered retry and repeated provider callback cannot apply twice");
            modArgs["target"]!["maxUpkeep"] = 76;
            await Send(writer, fixture.Limits, "mod-conflict", modTool, modArgs);
            Check((string?)(await ReadAny(writer, fixture.Limits))["code"] == "IDEMPOTENCY_CONFLICT" && submits == 1,
                "the same key cannot authorize a different upkeep limit");
            await Send(reader, fixture.Limits, "mod-readback", "operations.get", new JObject {
                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = modKey.DeepClone() }
            });
            var modReadback = ContractCodec.DecodeOperationLookupV43((await Read(reader, fixture.Limits, "operations.get"))["result"]!).Result;
            Check(modReadback is OperationLookupV43ResultLive {
                Lookup: OperationLookupV43ResultLiveLookupModActionFound { State: "unknown", MayHaveApplied: true,
                    Receipt: { Observed: { Result: "partial", Reference: "17", Affected: 2 } } } },
                "partially applied mod actions are never reported as completed");

            var alreadySet = new JournalRecord(1, "probe",
                new ModActionFinished(modId, SubmissionKnowledge.NotSubmitted, "MOD_ALREADY_SET", "unchanged"));
            var bytes = JournalFrameCodec.Encode(alreadySet, out int journalSize);
            using (var input = new MemoryStream(bytes, 0, journalSize, writable: false))
                Check(JournalFrameCodec.Read(input)?.Entry is ModActionFinished
                    { State: "succeeded", Result: "unchanged", MayHaveApplied: false, Reference: null, Affected: null },
                    "a no-op with no reference or affected count survives the real journal codec");

            var history = HistoryProjection.FromConfirmedPrefix(fixture.Journal.CaptureConfirmedPrefix()!, "probe",
                Program.ProductVersion, scope.InstanceId, new string('c', 64), 1);
            var frame = new byte[HistoryFrameCodec.RequiredCapacity(history)];
            var stored = HistoryFrameCodec.Decode(frame, HistoryFrameCodec.Encode(history, frame)).ToCurrentContract();
            var tax = stored.EconomyTaxRecords.Value.Single();
            Check(tax.Receipt.Observed?.CommercialByResource[0] == -2 &&
                tax.Receipt.Observed.OfficeByResource[0] == null &&
                tax.SubmissionKey.RequestId == "food-tax", "published history retains the original tax report and key");
            var fee = stored.EconomyServiceFeeRecords.Value.Single();
            Check(fee.Target.ExpectedRate == (double)0.1f && fee.Receipt.Observed == 0 &&
                fee.SubmissionKey.RequestId == "water-fee", "published history retains the native fee and original key");
            var loan = stored.EconomyLoanRecords.Value.Single();
            Check(loan.Target.ExpectedPrincipal == 12000 && loan.Receipt.Observed == 0 &&
                loan.SubmissionKey.RequestId == "repay-loan", "published history retains the settled loan and original key");
            var budget = stored.EconomyServiceBudgetRecords.Value.Single();
            Check(budget.Target.ServicePrefab.Index == 14 && budget.Receipt.Observed == 150 &&
                budget.SubmissionKey.RequestId == "water-budget", "published history retains the original service budget");
            var modRecord = stored.ModActionRecords.Value.Single();
            Check(modRecord.OperationId == modId && modRecord.Target.ParametersSha256.Length == 64 &&
                modRecord.Receipt.Observed?.Result == "partial" && modRecord.Receipt.Observed.Affected == 2,
                "the journal and checkpoint preserve a non-executable request identity and partial observation");
            var cityPolicy = stored.CityPolicyRecords.Value.Single();
            Check(cityPolicy.Target.Replaces?.Version == 3 &&
                cityPolicy.Target.District.HasValue && cityPolicy.Target.District.Value.Index == 61 &&
                cityPolicy.Target.District.Value.Version == 3 && cityPolicy.Receipt.Observed?.Adjustment == (double)0.2f &&
                cityPolicy.SubmissionKey.RequestId == "city-policy", "published history retains the exclusive transition and original key");
            return checks - previous;
        }

        private static async Task CheckTransportLineFarePort()
        {
            Program.Stage = "exact fare authorization and original zero-fare receipt";
            const string tool = "transport.line.fare.set";
            using var fixture = new Fixture(withSaves: true);
            using var writer = await fixture.Connect();
            using var reader = await fixture.Connect("observer", fixture.ObserverToken);
            var scope = fixture.Context.Read();
            var key = new JObject { ["writeContextId"] = fixture.Ops.IssueWriteContext(fixture.Grants.Read("probe")!),
                ["requestId"] = "disable-fare" };
            var args = new JObject {
                ["submissionKey"] = key, ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["target"] = new JObject { ["line"] = new JObject { ["index"] = 44, ["version"] = 3 },
                    ["expectedAmount"] = 5, ["desiredAmount"] = 0 }
            };
            using (var denied = await fixture.Connect("observer", fixture.ObserverToken))
            {
                await Send(denied, fixture.Limits, "fare-read-only", tool, args);
                Check((string?)(await ReadAny(denied, fixture.Limits))["code"] == "UNAUTHORIZED", "Read cannot change a line fare");
            }
            await Send(writer, fixture.Limits, "fare-apply", tool, args);
            var accepted = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, tool))["result"]!);
            await Program.MustComplete(fixture.Ops.DrainAsync(accepted.OperationId));
            await Send(writer, fixture.Limits, "fare-replay", tool, args);
            Check((string?)(await Read(writer, fixture.Limits, tool))["result"]!["operationId"] == accepted.OperationId,
                "fare replay keeps the original operation");
            var conflict = (JObject)args.DeepClone();
            conflict["target"]!["desiredAmount"] = 6;
            await Send(writer, fixture.Limits, "fare-conflict", tool, conflict);
            Check((string?)(await ReadAny(writer, fixture.Limits))["code"] == "IDEMPOTENCY_CONFLICT", "fare amount is bound to the key");

            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Fare changes do not save the city.");
            TransportLineFareExecutor applyFare = (id, source, target, apply) =>
            {
                Check(source.InstanceId == scope.InstanceId && source.Generation == scope.Generation &&
                    target is { Index: 44, Version: 3, ExpectedAmount: 5, DesiredAmount: 0 },
                    "the executor receives both the exact line and its fare precondition");
                apply(() => calls++);
                apply(() => calls++);
                return Task.FromResult(new TransportLineFareFinished(id, SubmissionKnowledge.Submitted, "TRANSPORT_FARE_APPLIED", 0));
            };
            fixture.Ops.AdvanceScheduledOperation(new(noSave, lineFare: applyFare));
            Check(calls == 0, "fare is not changed before durable commit intent");
            await Program.MustComplete(fixture.Ops.DrainAsync(accepted.OperationId));
            fixture.Ops.AdvanceScheduledOperation(new(noSave, lineFare: applyFare));
            await Program.MustComplete(fixture.Ops.DrainAsync(accepted.OperationId));
            await Send(reader, fixture.Limits, "fare-result", "operations.get",
                new JObject { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() } });
            var result = ContractCodec.DecodeOperationLookupV43((await Read(reader, fixture.Limits, "operations.get"))["result"]!);
            Check(calls == 1 && result.Result is OperationLookupV43ResultLive {
                Lookup: OperationLookupV43ResultLiveLookupTransportLineFareFound { State: "succeeded", Durability: "durable",
                    Target: { Line: { Index: 44, Version: 3 }, DesiredAmount: 0 }, Receipt: { Observed: 0 } } },
                "zero is an observed fare and the native write is admitted once");

            fixture.Context.ObserveReady(fixture.Context.EnterLoading(), "city-b");
            args["submissionKey"] = new JObject { ["writeContextId"] = fixture.Ops.IssueWriteContext(fixture.Grants.Read("probe")!),
                ["requestId"] = "stale-line-fare" };
            await Send(writer, fixture.Limits, "fare-stale", tool, args);
            Check((string?)(await ReadAny(writer, fixture.Limits))["code"] == "STALE_CONTEXT", "another load cannot reuse the prior line");
        }

        private static async Task CheckVehicleSelectionPort()
        {
            Program.Stage = "single-column vehicle selection uses the original operation";
            const string tool = "transport.line.vehicle-selection.set";
            using var fixture = new Fixture(withSaves: true);
            using var writer = await fixture.Connect();
            using var reader = await fixture.Connect("observer", fixture.ObserverToken);
            var scope = fixture.Context.Read();
            var key = new JObject { ["writeContextId"] = fixture.Ops.IssueWriteContext(fixture.Grants.Read("probe")!),
                ["requestId"] = "primary-selection" };
            var args = new JObject {
                ["submissionKey"] = key, ["scope"] = new JObject { ["instanceId"] = scope.InstanceId,
                    ["generation"] = scope.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                ["target"] = new JObject { ["line"] = new JObject { ["index"] = 44, ["version"] = 3 }, ["column"] = "primary",
                    ["expectedVersion"] = new string('a', 64), ["models"] = new JArray(Model(71), Model(52)) }
            };
            var duplicate = (JObject)args.DeepClone();
            duplicate["target"]!["models"] = new JArray(Model(52), Model(52));
            await Send(writer, fixture.Limits, "duplicate-model", tool, duplicate);
            Check((string?)(await ReadAny(writer, fixture.Limits))["code"] == "INVALID_ARGUMENT",
                "duplicate model references never reserve an operation");
            await Send(writer, fixture.Limits, "select", tool, args);
            var accepted = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, tool))["result"]!);
            await Program.MustComplete(fixture.Ops.DrainAsync(accepted.OperationId));

            var reordered = (JObject)args.DeepClone();
            reordered["target"]!["models"] = new JArray(Model(52), Model(71));
            await Send(writer, fixture.Limits, "equivalent-model-set", tool, reordered);
            Check((string?)(await Read(writer, fixture.Limits, tool))["result"]!["operationId"] == accepted.OperationId,
                "equivalent selection order reuses the original operation");
            reordered["target"]!["column"] = "secondary";
            await Send(writer, fixture.Limits, "different-column", tool, reordered);
            Check((string?)(await ReadAny(writer, fixture.Limits))["code"] == "IDEMPOTENCY_CONFLICT",
                "a different column cannot reuse that operation key");

            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Vehicle selection does not save the city.");
            TransportVehicleSelectionExecutor set = (id, source, target, apply) =>
            {
                Check(source.InstanceId == scope.InstanceId && source.Generation == scope.Generation && target.Column == "primary" &&
                    target.Models.SequenceEqual(new[] { (52, 1), (71, 1) }), "the executor receives the exact selection and scope");
                apply(() => calls++);
                return new TransportVehicleSelectionFinished(id, SubmissionKnowledge.Submitted,
                    "TRANSPORT_VEHICLE_SELECTION_VERIFIED", target.DesiredVersion);
            };
            fixture.Ops.AdvanceScheduledOperation(new(noSave, vehicleSelection: set));
            Check(calls == 0, "the write waits for durable commit intent");
            await Program.MustComplete(fixture.Ops.DrainAsync(accepted.OperationId));
            fixture.Ops.AdvanceScheduledOperation(new(noSave, vehicleSelection: set));
            await Program.MustComplete(fixture.Ops.DrainAsync(accepted.OperationId));
            await Send(reader, fixture.Limits, "selection-status", "operations.get",
                new JObject { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() } });
            var result = ContractCodec.DecodeOperationLookupV43((await Read(reader, fixture.Limits, "operations.get"))["result"]!);
            Check(calls == 1 && result.Result is OperationLookupV43ResultLive {
                Lookup: OperationLookupV43ResultLiveLookupTransportVehicleSelectionFound { State: "succeeded", Durability: "durable",
                    Target: { Column: "primary" }, Receipt: { Observed: not null } } }, "the original key returns verified configured models");
            var invalidLine = (JObject)args.DeepClone();
            var rejectedKey = new JObject {
                ["writeContextId"] = fixture.Ops.IssueWriteContext(fixture.Grants.Read("probe")!),
                ["requestId"] = "non-line-selection"
            };
            invalidLine["submissionKey"] = rejectedKey;
            invalidLine["target"]!["models"] = new JArray();
            await Send(writer, fixture.Limits, "select-non-line", tool, invalidLine);
            var rejected = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, tool))["result"]!);
            await Program.MustComplete(fixture.Ops.DrainAsync(rejected.OperationId));
            const string reason = "TRANSPORT_VEHICLE_SELECTION_NOT_TRANSPORT_LINE";
            TransportVehicleSelectionFinished Reject(string id) =>
                new(id, SubmissionKnowledge.NotSubmitted, reason);
            TransportVehicleSelectionExecutor reject = (id, _, _, _) => Reject(id);
            fixture.Ops.AdvanceScheduledOperation(new(noSave, vehicleSelection: reject));
            await Program.MustComplete(fixture.Ops.DrainAsync(rejected.OperationId));
            fixture.Ops.AdvanceScheduledOperation(new(noSave, vehicleSelection: reject));
            await Program.MustComplete(fixture.Ops.DrainAsync(rejected.OperationId));
            await Send(reader, fixture.Limits, "selection-rejected", "operations.get",
                new JObject { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = rejectedKey.DeepClone() } });
            var failure = ContractCodec.DecodeOperationLookupV43((await Read(reader, fixture.Limits, "operations.get"))["result"]!);
            Check(failure.Result is OperationLookupV43ResultLive {
                Lookup: OperationLookupV43ResultLiveLookupTransportVehicleSelectionFound { State: "failed", Durability: "durable",
                    MayHaveApplied: false, Receipt: { Observed: null, ReasonCode: reason } } } && fixture.Journal.IsHealthy,
                "rejecting a non-line is durable and keeps subsequent game operations available");
            Check(fixture.Ops.IssueWriteContext(fixture.Grants.Read("probe")!).Length > 0,
                "the rejected selection leaves admission available");

            var prefix = fixture.Journal.CaptureConfirmedPrefix()!;
            var terminals = prefix.Records.Where(row => row.Entry is TransportVehicleSelectionFinished).ToArray();
            Check(terminals.Length == 2 && terminals.All(row => row.SchemaRevision == 32),
                "both selection terminals use the vehicle selection journal format");
            var projection = HistoryProjection.FromConfirmedPrefix(prefix, "probe", Program.ProductVersion,
                scope.InstanceId, new string('c', 64), 1);
            var frame = new byte[HistoryFrameCodec.RequiredCapacity(projection)];
            var reopened = HistoryFrameCodec.Decode(frame, HistoryFrameCodec.Encode(projection, frame));
            var records = reopened.ToCurrentContract().TransportVehicleSelectionRecords.Value;
            var record = records.Single(row => row.OperationId == accepted.OperationId);
            Check(frame[4] == PrivateHistoryLimits.CurrentMixedRevision && record.Target.Models.Count == 2 && record.Target.Models[0].Index == 52,
                "the selected set is preserved in authenticated history");
            var rejectedRecord = records.Single(row => row.OperationId == rejected.OperationId);
            Check(rejectedRecord.Receipt.Observed == null && rejectedRecord.Receipt.ReasonCode == reason,
                "the rejection and its absent observation survive checkpoint decoding");

            static JObject Model(int index) => new() { ["index"] = index, ["version"] = 1 };
        }

        private static async Task CheckTransportLineServicePort()
        {
            Program.Stage = "line service scope, single-setting writes and checkpoint recovery";
            const string tool = "transport.line.service.set";
            using var fixture = new Fixture(withSaves: true);
            using var writer = await fixture.Connect();
            using var reader = await fixture.Connect("observer", fixture.ObserverToken);
            var scope = fixture.Context.Read();
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Line service changes do not save the city.");
            int commands = 0;
            var schedule = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["submissionKey"] = NewKey("day-to-night"),
                ["target"] = new JObject { ["kind"] = "schedule", ["line"] = new JObject { ["index"] = 44, ["version"] = 3 },
                    ["expected"] = "day", ["desired"] = "night" }
            };
            using (var denied = await fixture.Connect("observer", fixture.ObserverToken))
            {
                await Send(denied, fixture.Limits, "schedule-read-only", tool, schedule);
                Check((string?)(await ReadAny(denied, fixture.Limits))["code"] == "UNAUTHORIZED", "Read cannot change a line schedule");
            }

            var invalid = (JObject)schedule.DeepClone();
            invalid["target"]!["desired"] = "inactive";
            Check(!ContractCatalog.Validate(SchemaIds.TransportLineServiceSetQuery, invalid).Valid,
                "a schedule cannot carry an activation state");

            var applied = await Complete(schedule, (id, source, target, apply) => {
                Check(source.InstanceId == scope.InstanceId && source.Generation == scope.Generation &&
                    target is { Index: 44, Version: 3, Kind: "schedule", Expected: "day", Desired: "night" },
                    "the executor receives the exact route and original state");
                apply(() => commands += 2);
                apply(() => commands += 2);
                return Task.FromResult(new TransportLineServiceFinished(id, SubmissionKnowledge.Submitted, "TRANSPORT_LINE_SERVICE_APPLIED", "night"));
            });
            await Send(writer, fixture.Limits, "schedule-replay", tool, schedule);
            Check((string?)(await Read(writer, fixture.Limits, tool))["result"]!["operationId"] == applied.OperationId,
                "replaying the same request retains the original operation");
            Check(commands == 2 && await Lookup(schedule) is { State: "succeeded", Durability: "durable", Receipt: { Observed: "night" } },
                "the original key confirms the two-policy change admitted once");

            var activation = (JObject)schedule.DeepClone();
            activation["submissionKey"] = NewKey("stale-activation");
            activation["target"]!["kind"] = "activation";
            activation["target"]!["expected"] = "active";
            activation["target"]!["desired"] = "inactive";
            const string reason = "TRANSPORT_LINE_SERVICE_STATE_CHANGED";
            var rejected = await Complete(activation, (id, _, _, _) =>
                Task.FromResult(new TransportLineServiceFinished(id, SubmissionKnowledge.NotSubmitted, reason)));
            Check(await Lookup(activation) is { State: "failed", Durability: "durable", MayHaveApplied: false,
                Receipt: { ReasonCode: reason, Observed: null } } && fixture.Journal.IsHealthy,
                "an outdated activation retains a durable rejection without an observation");

            var prefix = fixture.Journal.CaptureConfirmedPrefix()!;
            var projection = HistoryProjection.FromConfirmedPrefix(prefix, "probe", Program.ProductVersion,
                scope.InstanceId, new string('c', 64), 1);
            var frame = new byte[HistoryFrameCodec.RequiredCapacity(projection)];
            var records = HistoryFrameCodec.Decode(frame, HistoryFrameCodec.Encode(projection, frame)).ToCurrentContract().TransportLineServiceRecords.Value;
            Check(frame[4] == PrivateHistoryLimits.CurrentMixedRevision && records.Single(row => row.OperationId == applied.OperationId).Receipt.Observed == "night" &&
                records.Single(row => row.OperationId == rejected.OperationId).Receipt.Observed == null,
                "checkpoint recovery preserves both the applied schedule and the absent activation observation");

            JObject NewKey(string id) => new() { ["writeContextId"] = fixture.Ops.IssueWriteContext(fixture.Grants.Read("probe")!), ["requestId"] = id };

            async Task<SaveCreateResult> Complete(JObject args, TransportLineServiceExecutor executor)
            {
                await Send(writer, fixture.Limits, "line-service-submit", tool, args);
                var result = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, tool))["result"]!);
                await Program.MustComplete(fixture.Ops.DrainAsync(result.OperationId));
                fixture.Ops.AdvanceScheduledOperation(new(noSave, lineService: executor));
                await Program.MustComplete(fixture.Ops.DrainAsync(result.OperationId));
                fixture.Ops.AdvanceScheduledOperation(new(noSave, lineService: executor));
                await Program.MustComplete(fixture.Ops.DrainAsync(result.OperationId));
                return result;
            }

            async Task<OperationLookupV43ResultLiveLookupTransportLineServiceFound> Lookup(JObject args)
            {
                await Send(reader, fixture.Limits, "line-service-lookup", "operations.get",
                    new JObject { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = args["submissionKey"]!.DeepClone() } });
                var result = ContractCodec.DecodeOperationLookupV43((await Read(reader, fixture.Limits, "operations.get"))["result"]!);
                return (OperationLookupV43ResultLiveLookupTransportLineServiceFound)((OperationLookupV43ResultLive)result.Result).Lookup;
            }
        }

        private static async Task CheckTransportLineVehicleCountPort()
        {
            Program.Stage = "line vehicle allocation and durable receipt";
            const string tool = "transport.line.vehicle-count.set";
            using var fixture = new Fixture(withSaves: true);
            using var writer = await fixture.Connect();
            var scope = fixture.Context.Read();
            var subject = fixture.Grants.Read("probe")!;
            var key = new JObject { ["writeContextId"] = fixture.Ops.IssueWriteContext(subject), ["requestId"] = "increase-count" };
            var args = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["submissionKey"] = key,
                ["target"] = new JObject { ["line"] = new JObject { ["index"] = 44, ["version"] = 3 },
                    ["expectedCount"] = 1, ["desiredCount"] = 2 }
            };
            using (var denied = await fixture.Connect("observer", fixture.ObserverToken))
            {
                await Send(denied, fixture.Limits, "allocation-read-only", tool, args);
                Check((string?)(await ReadAny(denied, fixture.Limits))["code"] == "UNAUTHORIZED", "Read grant cannot set allocation");
            }

            int writes = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Allocation does not save the city.");
            var accepted = await Apply(args, (id, source, target, apply) => {
                Check(source.Generation == scope.Generation && target is { Index: 44, Version: 3, ExpectedCount: 1, DesiredCount: 2 },
                    "allocations use the exact loaded scope, route and original count");
                apply(() => writes++);
                return Task.FromResult(new TransportLineVehicleCountFinished(id, SubmissionKnowledge.Submitted,
                    "TRANSPORT_LINE_VEHICLE_COUNT_APPLIED", 2));
            });
            await Send(writer, fixture.Limits, "allocation-replay", tool, args);
            Check((string?)(await Read(writer, fixture.Limits, tool))["result"]?["operationId"] == accepted && writes == 1,
                "replay returns the same allocation operation");

            var stale = (JObject)args.DeepClone();
            stale["submissionKey"]!["requestId"] = "stale-count";
            const string reason = "TRANSPORT_LINE_VEHICLE_COUNT_STATE_CHANGED";
            var rejected = await Apply(stale, (id, _, _, _) => Task.FromResult(
                new TransportLineVehicleCountFinished(id, SubmissionKnowledge.NotSubmitted, reason)));

            var changedRoute = (JObject)args.DeepClone();
            changedRoute["submissionKey"]!["requestId"] = "changed-route";
            const string changedReason = "TRANSPORT_LINE_VEHICLE_COUNT_ROUTE_STATE_CHANGED";
            var uncertain = await Apply(changedRoute, (id, _, _, apply) => {
                apply(() => writes++);
                return Task.FromResult(new TransportLineVehicleCountFinished(id, SubmissionKnowledge.Submitted, changedReason));
            });
            var liveUncertain = fixture.Ops.Lookup(uncertain, subject);
            Check(writes == 2 && liveUncertain.State == "unknown" && liveUncertain.MayHaveApplied &&
                liveUncertain.Durability == "durable", "route drift after submission stays uncertain and durable");

            var projection = HistoryProjection.FromConfirmedPrefix(fixture.Journal.CaptureConfirmedPrefix()!, "probe",
                Program.ProductVersion, scope.InstanceId, new string('c', 64), 1);
            var frame = new byte[HistoryFrameCodec.RequiredCapacity(projection)];
            var records = HistoryFrameCodec.Decode(frame, HistoryFrameCodec.Encode(projection, frame))
                .ToCurrentContract().TransportLineVehicleCountRecords.Value;
            Check(frame[4] == PrivateHistoryLimits.CurrentMixedRevision && records.Single(row => row.OperationId == accepted).Receipt.Observed == 2 &&
                records.Single(row => row.OperationId == rejected).Receipt is { ReasonCode: reason, Observed: null } &&
                records.Single(row => row.OperationId == uncertain).Receipt is {
                    SubmissionKnowledge: "submitted", ReasonCode: changedReason, Observed: null },
                "recovery preserves applied, unsubmitted and uncertain allocations separately");

            var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() };
            using var reader = await fixture.Connect("observer", fixture.ObserverToken);
            await Send(reader, fixture.Limits, "allocation-original-key", "operations.get", new JObject { ["selector"] = selector });
            var live = ContractCodec.DecodeOperationLookupV43((await Read(reader, fixture.Limits, "operations.get"))["result"]!).Result;
            Check(live is OperationLookupV43ResultLive { Lookup: OperationLookupV43ResultLiveLookupTransportLineVehicleCountFound {
                State: "succeeded", Receipt: { Observed: 2 } } }, "current pipe returns the applied count under the original key");

            async Task<string> Apply(JObject request, TransportLineVehicleCountExecutor executor)
            {
                await Send(writer, fixture.Limits, "allocation-submit", tool, request);
                var result = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, tool))["result"]!);
                for (int step = 0; step < 2; step++)
                {
                    await Program.MustComplete(fixture.Ops.DrainAsync(result.OperationId));
                    fixture.Ops.AdvanceScheduledOperation(new(noSave, lineVehicleCount: executor));
                }
                await Program.MustComplete(fixture.Ops.DrainAsync(result.OperationId));
                return result.OperationId;
            }
        }

        private static async Task CheckTransportLineDeletePort()
        {
            Program.Stage = "line deletion admission and cleanup evidence";
            const string tool = "transport.line.delete";
            using var fixture = new Fixture(withSaves: true);
            using var writer = await fixture.Connect();
            var scope = fixture.Context.Read();
            var subject = fixture.Grants.Read("probe")!;
            var key = new JObject { ["writeContextId"] = fixture.Ops.IssueWriteContext(subject), ["requestId"] = "remove-line" };
            var args = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["submissionKey"] = key,
                ["target"] = new JObject { ["line"] = new JObject { ["index"] = 44, ["version"] = 3 } }
            };
            using (var denied = await fixture.Connect("observer", fixture.ObserverToken))
            {
                await Send(denied, fixture.Limits, "delete-read-only", tool, args);
                Check((string?)(await ReadAny(denied, fixture.Limits))["code"] == "UNAUTHORIZED", "Read grant cannot delete a line");
            }

            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Line deletion does not save.");
            var confirmed = await Complete(args, new TransportLineDeleteEvidence(true, 0, 0, 0, 0, 0), "TRANSPORT_LINE_DELETE_VERIFIED");
            await Send(writer, fixture.Limits, "delete-replay", tool, args);
            Check((string?)(await Read(writer, fixture.Limits, tool))["result"]?["operationId"] == confirmed && calls == 1,
                "the original delete key resolves after the line has gone");

            var uncertain = (JObject)args.DeepClone();
            uncertain["submissionKey"]!["requestId"] = "remove-other-line";
            uncertain["target"]!["line"]!["index"] = 45;
            var partial = await Complete(uncertain, new TransportLineDeleteEvidence(true, 0, 1, 0, 0, 1), "TRANSPORT_LINE_DELETE_UNCONFIRMED");
            await Send(writer, fixture.Limits, "delete-readback", "operations.get", new JObject {
                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = uncertain["submissionKey"]!.DeepClone() }
            });
            var lookup = ContractCodec.DecodeOperationLookupV43((await Read(writer, fixture.Limits, "operations.get"))["result"]!).Result;
            Check(lookup is OperationLookupV43ResultLive { Lookup: OperationLookupV43ResultLiveLookupTransportLineDeleteFound {
                State: "unknown", MayHaveApplied: true, Receipt: { Observed: { SegmentsRemaining: 1, OtherLinksMissing: 1 } } } },
                "an incomplete cleanup remains unknown and retains the observed gaps");

            var history = HistoryProjection.FromConfirmedPrefix(fixture.Journal.CaptureConfirmedPrefix()!, "probe",
                Program.ProductVersion, scope.InstanceId, new string('c', 64), 1);
            var frame = new byte[HistoryFrameCodec.RequiredCapacity(history)];
            var rows = HistoryFrameCodec.Decode(frame, HistoryFrameCodec.Encode(history, frame)).ToCurrentContract().TransportLineDeleteRecords.Value;
            Check(frame[4] == PrivateHistoryLimits.CurrentMixedRevision && rows.Single(row => row.OperationId == confirmed).Receipt.Observed?.LineRemoved == true &&
                rows.Single(row => row.OperationId == partial).Receipt.Observed?.OtherLinksMissing == 1,
                "the original keys retain separate confirmed and partial cleanup on disk");

            async Task<string> Complete(JObject request, TransportLineDeleteEvidence evidence, string reason)
            {
                await Send(writer, fixture.Limits, "delete-submit", tool, request);
                var result = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, tool))["result"]!);
                for (int step = 0; step < 2; step++)
                {
                    await Program.MustComplete(fixture.Ops.DrainAsync(result.OperationId));
                    fixture.Ops.AdvanceScheduledOperation(new(noSave, lineDelete: (id, source, target, apply) => {
                        Check(source.Generation == scope.Generation && target.Index == (int)request["target"]!["line"]!["index"]! &&
                            target.Version == 3, "line deletion uses the exact scope and entity");
                        apply(() => calls++);
                        return Task.FromResult(new TransportLineDeleteFinished(id, SubmissionKnowledge.Submitted, reason, evidence));
                    }));
                }
                await Program.MustComplete(fixture.Ops.DrainAsync(result.OperationId));
                return result.OperationId;
            }
        }

        private static async Task CheckTransportLineColorPort()
        {
            Program.Stage = "line color compare-and-set and partial fleet evidence";
            const string tool = "transport.line.color.set";
            using var fixture = new Fixture(withSaves: true);
            var scope = fixture.Context.Read();
            string writeContext = fixture.Ops.IssueWriteContext(fixture.Grants.Read("probe")!);
            var key = new JObject { ["writeContextId"] = writeContext, ["requestId"] = "set-color" };
            var args = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["submissionKey"] = key,
                ["target"] = new JObject {
                    ["line"] = new JObject { ["index"] = 44, ["version"] = 3 },
                    ["expected"] = new JObject { ["red"] = 8, ["green"] = 12, ["blue"] = 32, ["alpha"] = 255 },
                    ["desired"] = new JObject { ["red"] = 248, ["green"] = 173, ["blue"] = 0, ["alpha"] = 255 },
                },
            };
            Program.Stage = "line color admission through named pipe";
            using (var reader = await fixture.Connect("observer", fixture.ObserverToken))
            {
                await Send(reader, fixture.Limits, "color-read-only", tool, args);
                Check((string?)(await ReadAny(reader, fixture.Limits))["code"] == "UNAUTHORIZED", "Read permission cannot set a line color");
            }
            SaveCreateResult accepted;
            using (var writer = await fixture.Connect())
            {
                await Send(writer, fixture.Limits, "color-submit", tool, args);
                accepted = ContractCodec.DecodeSaveCreateResult((await Read(writer, fixture.Limits, tool))["result"]!);
            }

            Program.Stage = "line color durable partial completion";
            int calls = 0;
            uint expected = TransportLineColorTarget.Pack(8, 12, 32, 255), desired = TransportLineColorTarget.Pack(248, 173, 0, 255);
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Line color changes do not save.");
            for (int step = 0; step < 2; step++)
            {
                await Program.MustComplete(fixture.Ops.DrainAsync(accepted.OperationId));
                fixture.Ops.AdvanceScheduledOperation(new(noSave, lineColor: (id, source, target, apply) => {
                    Check(source.Generation == scope.Generation && target.Index == 44 && target.Version == 3 &&
                        target.Expected == expected && target.Desired == desired, "the native port receives the exact line and RGBA values");
                    apply(() => calls++);
                    return Task.FromResult(new TransportLineColorFinished(id, SubmissionKnowledge.Submitted,
                        "TRANSPORT_LINE_COLOR_UNCONFIRMED", desired));
                }));
            }
            await Program.MustComplete(fixture.Ops.DrainAsync(accepted.OperationId));
            Program.Stage = "line color readback on a fresh connection";
            using (var replay = await fixture.Connect())
            {
                await Send(replay, fixture.Limits, "color-retry", tool, args);
                Check((string?)(await Read(replay, fixture.Limits, tool))["result"]?["operationId"] == accepted.OperationId && calls == 1,
                    "retrying the original color key does not enqueue additional work");
            }
            using var readback = await fixture.Connect("observer", fixture.ObserverToken);
            await Send(readback, fixture.Limits, "color-readback", "operations.get", new JObject {
                ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() },
            });
            var result = ContractCodec.DecodeOperationLookupV43((await Read(readback, fixture.Limits, "operations.get"))["result"]!).Result;
            Check(result is OperationLookupV43ResultLive { Lookup: OperationLookupV43ResultLiveLookupTransportLineColorFound {
                    State: "unknown", MayHaveApplied: true, Receipt: { Observed: {
                        RegisteredVehicles: null, MatchingVehicles: null, Color: { Red: 248, Green: 173, Blue: 0, Alpha: 255 } } } } },
                "a matching line color with incomplete fleet evidence is not settled");
            var projection = HistoryProjection.FromConfirmedPrefix(fixture.Journal.CaptureConfirmedPrefix()!, "probe",
                Program.ProductVersion, scope.InstanceId, new string('c', 64), 1);
            var frame = new byte[HistoryFrameCodec.RequiredCapacity(projection)];
            var readBack = HistoryFrameCodec.Decode(frame, HistoryFrameCodec.Encode(projection, frame)).ToCurrentContract();
            Check(!readBack.TransportLineDeleteRecords.HasValue && readBack.TransportLineColorRecords.Value.Single().Receipt.Observed is
                { RegisteredVehicles: null, MatchingVehicles: null, Color: { Red: 248, Green: 173, Blue: 0, Alpha: 255 } },
                "the checkpoint retains the line color when the fleet is unavailable");
        }

        private static async Task CheckRoadBuildPort()
        {
            await CheckRoadBuildPort("ground");
            await CheckRoadBuildPort("node");
            await CheckRoadBuildPort("edge");
        }

        private static async Task CheckRoadBuildPort(string endpoint)
        {
            Program.Stage = "authenticated road build admission, execution and original receipt";
            const string capability = "network.road.build";
            using var f = new Fixture(withSaves: true);
            using var client = await f.Connect();
            var scope = f.Context.Read();
            var scopeArgs = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            await Send(client, f.Limits, "issue-road", "tasks.context.issue", scopeArgs);
            var context = ContractCodec.DecodeTaskWriteContext((await Read(client, f.Limits, "tasks.context.issue"))["result"]!);
            var arguments = new JObject {
                ["candidate"] = new JObject {
                    ["scope"] = scopeArgs.DeepClone(),
                    ["asset"] = new JObject { ["index"] = 7, ["version"] = 2, ["nativeId"] = "fixture-road" },
                    ["start"] = new JObject { ["kind"] = "ground", ["x"] = 10, ["z"] = 20 },
                    ["end"] = new JObject { ["kind"] = "ground", ["x"] = 126.5, ["z"] = 20 }
                },
                ["candidateVersion"] = new string('a', 64),
                ["submissionKey"] = new JObject { ["writeContextId"] = context.WriteContextId, ["requestId"] = "build-road" }
            };
            if (endpoint != "ground") arguments["candidate"]!["end"] = new JObject { ["kind"] = endpoint, ["index"] = 27, ["version"] = 3 };
            if (endpoint == "edge") arguments["candidate"]!["end"]!["curvePosition"] = 0.5;

            using (var readOnly = await f.Connect("observer", f.ObserverToken))
            {
                await Send(readOnly, f.Limits, "road-read-only", capability, arguments);
                Check((string?)(await ReadAny(readOnly, f.Limits))["code"] == "UNAUTHORIZED", "road submission requires Control");
            }
            var invalid = (JObject)arguments.DeepClone(); invalid["candidateVersion"] = new string('g', 64);
            await Send(client, f.Limits, "road-invalid-version", capability, invalid);
            Check((string?)(await ReadAny(client, f.Limits))["code"] == "INVALID_ARGUMENT", "a non-hex candidate does not consume the submission key");

            var admitted = await Submit("road-submit", arguments);
            Check(JToken.DeepEquals(ContractCodec.EncodeSaveCreateResult(admitted)["submissionKey"], arguments["submissionKey"]),
                "road acceptance echoes the immutable submission key");
            int writes = 0;
            LocalSaveExecutor forbiddenSave = (_, _, _) => throw new InvalidOperationException("A road operation cannot save the city.");
            RoadBuildExecutor executor = (id, source, target, apply) => {
                var query = target.ToQuery();
                Check(source.InstanceId == scope.InstanceId && source.Generation == scope.Generation &&
                    target.CandidateVersion == new string('a', 64) && (endpoint switch {
                        "node" => query.End is RoadDefinitionQueryV14EndNode { Index: 27, Version: 3 },
                        "edge" => query.End is RoadDefinitionQueryV14EndEdge { Index: 27, Version: 3, CurvePosition: 0.5 },
                        _ => query.End is RoadDefinitionQueryV14EndGround { X: 126.5 },
                    }) &&
                    PlacementDefinitionReadBroker.IncludesCandidateVersion(query), "the executor receives the exact approved, versioned candidate");
                apply(() => writes++);
                return Task.FromResult(new RoadBuildFinished(id, SubmissionKnowledge.Submitted, "ROAD_PUBLISHED",
                    new[] { new RoadBuiltEdge(82, 4), new RoadBuiltEdge(31, 9) }, 740,
                    endpoint == "edge" ? new[] { new RoadSplitEvidence(new RoadBuiltEdge(27, 3), (56, 4),
                        new RoadBuiltEdge(61, 5), new RoadBuiltEdge(44, 7)) } : null));
            };
            await Program.MustComplete(f.Ops.DrainAsync(admitted.OperationId));
            f.Ops.AdvanceScheduledOperation(new(forbiddenSave, roadBuild: executor));
            await Program.MustComplete(f.Ops.DrainAsync(admitted.OperationId));
            f.Ops.AdvanceScheduledOperation(new(forbiddenSave, roadBuild: executor));
            await Program.MustComplete(f.Ops.DrainAsync(admitted.OperationId));

            var duplicate = (JObject)arguments.DeepClone(); duplicate["candidate"]!["includeLanes"] = true;
            Check((await Submit("road-repeat", duplicate)).OperationId == admitted.OperationId && writes == 1,
                "resubmitting the same road and key does not apply it twice even when a preview display flag changes");
            var conflict = (JObject)arguments.DeepClone();
            if (endpoint == "node") conflict["candidate"]!["end"]!["version"] = 4;
            else if (endpoint == "edge") conflict["candidate"]!["end"]!["curvePosition"] = 0.75;
            else conflict["candidate"]!["end"]!["x"] = 140;
            await Send(client, f.Limits, "road-conflict", capability, conflict);
            Check((string?)(await ReadAny(client, f.Limits))["code"] == "IDEMPOTENCY_CONFLICT", "the same key cannot change a road endpoint");

            var pending = (JObject)arguments.DeepClone(); pending["submissionKey"]!["requestId"] = "road-change-city";
            var interrupted = await Submit("road-pending", pending);
            await Program.MustComplete(f.Ops.DrainAsync(interrupted.OperationId));
            long next = f.Context.EnterLoading(); f.Context.ObserveReady(next, "city-b");
            f.Ops.AdvanceScheduledOperation(new(forbiddenSave, roadBuild: executor));
            await Program.MustComplete(f.Ops.DrainAsync(interrupted.OperationId));
            using var observer = await f.Connect("observer", f.ObserverToken);
            var stale = await Lookup("road-stale", pending);
            Check(stale is { OperationId: var staleId, State: "failed", MayHaveApplied: false, Receipt: { SubmissionKnowledge: "notSubmitted" } } &&
                staleId == interrupted.OperationId && writes == 1, "loading another city prevents the accepted road from applying");
            var built = await Lookup("road-read-after-load", arguments);
            Check(built is { State: "succeeded", Receipt: { Charge: 740 } } && built.OperationId == admitted.OperationId &&
                built.Receipt.Edges.Select(edge => edge.Index).SequenceEqual(new long[] { 82, 31 }),
                "the original road receipt remains readable after a different city has loaded");
            if (endpoint == "node")
                Check(built!.Target.Query.End is RoadBuildRecordQueryEndNode { Index: 27, Version: 3 },
                    "the persisted receipt retains the exact attachment selected in the old load");
            if (endpoint == "edge")
            {
                Check(built!.Target.Query.End is RoadBuildRecordQueryEndEdge { Index: 27, Version: 3, CurvePosition: 0.5 },
                    "the persisted receipt retains the source edge and its original directed split parameter");
                Check(built.Receipt!.Replacements.HasValue && built.Receipt.Replacements.Value.Single() is {
                    Original: { Index: 27, Version: 3 }, Junction: { Index: 56, Version: 4 },
                    Before: { Index: 61, Version: 5 }, After: { Index: 44, Version: 7 },
                }, "the original key returns the actual replacement edges in source direction and the junction separately from the new road");
                var prefix = f.Journal.CaptureConfirmedPrefix() ?? throw new InvalidOperationException("No durable road prefix.");
                var terminal = prefix.Records.Single(record => record.Entry is RoadBuildFinished { Replacements: { Count: > 0 } });
                Check(terminal.SchemaRevision == 24, "the filer retains split proof in the versioned terminal frame");
                var projected = HistoryProjection.FromConfirmedPrefix(prefix, "probe", Program.ProductVersion,
                    scope.InstanceId, new string('c', 64), 1);
                var frame = new byte[HistoryFrameCodec.RequiredCapacity(projected)];
                int length = HistoryFrameCodec.Encode(projected, frame);
                var history = HistoryFrameCodec.Decode(frame, length);
                var record = history.ToCurrentContract().RoadBuildRecords.Value.Single(row => row.OperationId == admitted.OperationId);
                Check(frame[4] == PrivateHistoryLimits.CurrentMixedRevision && record.SourceContext.InstanceId == scope.InstanceId &&
                    JToken.DeepEquals(ContractCodec.EncodeOperationHistoryCheckpointV37(history.ToCurrentContract())["roadBuildRecords"]!
                        .Single(row => (string?)row["operationId"] == admitted.OperationId)["receipt"]!["replacements"],
                        RoadBuildHistorySnapshot.WriteReplacementRows((RoadBuildFinished)terminal.Entry)),
                    "the published frame restores exactly the original split without substituting the currently loaded city");
            }

            async Task<SaveCreateResult> Submit(string request, JObject input)
            {
                await Send(client, f.Limits, request, capability, input);
                return ContractCodec.DecodeSaveCreateResult((await Read(client, f.Limits, capability))["result"]!);
            }

            async Task<OperationLookupV43ResultLiveLookupRoadBuildFound?> Lookup(string request, JObject input)
            {
                await Send(observer, f.Limits, request, "operations.get", new JObject {
                    ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = input["submissionKey"]!.DeepClone() }
                });
                return (ContractCodec.DecodeOperationLookupV43((await Read(observer, f.Limits, "operations.get"))["result"]!).Result
                    as OperationLookupV43ResultLive)?.Lookup as OperationLookupV43ResultLiveLookupRoadBuildFound;
            }
        }

        private static async Task CheckScheduledSavePort()
        {
            Program.Stage = "authenticated save admission and one native safe point";
            foreach (bool changeWorld in new[] { false, true })
            using (var f = new Fixture(withSaves: true))
            using (var client = await f.Connect())
            {
                var world = f.Context.Read();
                string taskId = (await f.CreateTasks(1))[0];
                await Send(client, f.Limits, "issue", "tasks.context.issue", new JObject {
                    ["instanceId"] = world.InstanceId, ["generation"] = world.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) });
                var issued = ContractCodec.DecodeTaskWriteContext((await Read(client, f.Limits, "tasks.context.issue"))["result"]!);
                var key = new SubmissionKey(issued.WriteContextId, "named-save");
                const string saveName = "港区 B+C %20";
                var arguments = new JObject { ["submissionKey"] = new JObject {
                    ["writeContextId"] = key.WriteContextId, ["requestId"] = key.RequestId }, ["name"] = saveName, ["maximumBytes"] = 4096 };
                if (!changeWorld) arguments["capturePreview"] = true;
                using (var readOnly = await f.Connect("observer", f.ObserverToken))
                {
                    await Send(readOnly, f.Limits, "read-only-save", "saves.create", arguments);
                    Check((string?)(await ReadAny(readOnly, f.Limits))["code"] == "UNAUTHORIZED", "a Read grant cannot admit a save");
                }
                await Send(client, f.Limits, "save", "saves.create", arguments);
                var receipt = ContractCodec.DecodeSaveCreateResult((await Read(client, f.Limits, "saves.create"))["result"]!);
                string id = receipt.OperationId;
                Check(receipt.SubmissionKey.WriteContextId == key.WriteContextId && receipt.SubmissionKey.RequestId == key.RequestId,
                    "the save acknowledgement echoes its original submission key");
                Check(receipt.Acceptance == "pending" || receipt.Acceptance == "confirmed", "admission reports acceptance separately from native completion");
                await Send(client, f.Limits, "same-save", "saves.create", arguments);
                Check((string?)(await Read(client, f.Limits, "saves.create"))["result"]?["operationId"] == id,
                    "a reconnect or duplicate send has one original operation identity");
                if (changeWorld)
                {
                    var explicitOmission = (JObject)arguments.DeepClone();
                    explicitOmission["capturePreview"] = false;
                    await Send(client, f.Limits, "explicit-omission", "saves.create", explicitOmission);
                    Check((string?)(await Read(client, f.Limits, "saves.create"))["result"]?["operationId"] == id,
                        "omission and explicit false retain the original no-preview identity");
                }
                var changedPreview = (JObject)arguments.DeepClone();
                changedPreview["capturePreview"] = changeWorld;
                await Send(client, f.Limits, "preview-conflict", "saves.create", changedPreview);
                Check((string?)(await ReadAny(client, f.Limits))["code"] == "IDEMPOTENCY_CONFLICT",
                    "one key cannot change whether the original save captures a preview");
                var different = (JObject)arguments.DeepClone(); different["name"] = "Different local save";
                await Send(client, f.Limits, "conflict", "saves.create", different);
                Check((string?)(await ReadAny(client, f.Limits))["code"] == "IDEMPOTENCY_CONFLICT", "the same key cannot replace the target");
                different["submissionKey"]!["requestId"] = "second-save";
                await Send(client, f.Limits, "busy", "saves.create", different);
                Check((string?)(await ReadAny(client, f.Limits))["code"] == "OPERATION_ADMISSION_BUSY",
                    "an occupied save slot explicitly rejects admission");
                await Send(client, f.Limits, "unadmitted-save", "operations.get", new JObject {
                    ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = different["submissionKey"]!.DeepClone() } });
                Check((string?)(await Read(client, f.Limits, "operations.get"))["result"]?["result"]?["lookup"]?["kind"] == "absent",
                    "admission busy created no second operation");

                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Flush.Arm();
                int invoked = 0;
                SaveCommitPort? savedPort = null;
                f.Ops.AdvanceScheduledOperation(new(Execute));
                await Program.MustComplete(f.Flush.Entered.Task);
                f.Ops.AdvanceScheduledOperation(new(Execute));
                Check(invoked == 0, "a subsequent game frame cannot call native Save before commit intent is durable");
                if (changeWorld) f.Context.EnterMenu();
                f.Flush.Release.Set();
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(new(Execute));
                f.Ops.AdvanceScheduledOperation(new(Execute));
                await Program.MustComplete(f.Ops.DrainAsync(id));

                using var observer = await f.Connect("observer", f.ObserverToken);
                var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = arguments["submissionKey"]!.DeepClone() };
                await Send(observer, f.Limits, "save-status", "operations.get", new JObject { ["selector"] = selector });
                var result = (await Read(observer, f.Limits, "operations.get"))["result"]!;
                var lookup = result["result"]?["lookup"];
                Check((string?)lookup?["kind"] == "saveFound" && (string?)lookup?["operationId"] == id &&
                    (string?)lookup?["durability"] == "durable" && JToken.DeepEquals(result["selector"], selector),
                    "a Read session can recover a durable result by the same original key");
                Check(changeWorld ? invoked == 0 && (bool?)lookup?["mayHaveApplied"] == false && (string?)lookup?["state"] == "failed" :
                    invoked == 1 && (bool?)lookup?["mayHaveApplied"] == true && (string?)lookup?["state"] == "succeeded",
                    "the safe point either rejects a changed loading generation or runs exactly once");

                long through = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
                var evidence = await ReadResume(id);
                Check(!evidence.CheckpointPage.HasValue && evidence.GoalRevision == 1 && evidence.Activity == "open" && (changeWorld
                    ? evidence.TaskOriginRelation == "notReady" && evidence.Save is TaskResumeEvidenceV6FoundSaveUnavailable { Reason: "SAVE_UNCONFIRMED" }
                    : evidence.TaskOriginRelation == "sameLoad" && evidence.Save is TaskResumeEvidenceV6FoundSaveVerified {
                        TaskOriginRelation: "sameLoad", CurrentVersionMatch: "unknown", BoundGoalRevision: null, Fingerprint: { Bytes: 1024 } }),
                    "task resume keeps the original task, verified save and current load independent");
                Check(f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == through, "requesting resume evidence does not write or continue any work");
                if (!changeWorld)
                {
                    Check((await ReadResume(null)).Save == null &&
                        (await ReadResume("missing-save")).Save is TaskResumeEvidenceV6FoundSaveUnavailable { Reason: "SAVE_NOT_COVERED" },
                        "optional and uncovered save receipts leave the task readable");
                    var artifact = ((TaskResumeEvidenceV6FoundSaveVerified)evidence.Save!);
                    f.Context.ObserveReady(f.Context.EnterLoading(), world.CityId, artifact.MetadataAssetId, "local");
                    Check(savedPort?.IsSourceWorldCurrent() == false,
                        "the completed save cannot change Quick Save in a newer load of the same city");
                    Check((await ReadResume(id)).Save is TaskResumeEvidenceV6FoundSaveVerified { CurrentVersionMatch: "assetOnly" },
                        "plain native load of the same asset cannot attest its bytes");
                    foreach (bool exact in new[] { true, false })
                    {
                        var subject = f.Grants.Read("probe")!;
                        var version = new LocalSaveVersion(artifact.MetadataAssetId, artifact.Fingerprint.Bytes,
                            exact ? artifact.Fingerprint.Sha256 : new string('c', 64));
                        var target = LoadTarget.ExactLocalSave(version.MetadataAssetId, version.Sha256, version.Bytes);
                        var operation = f.Ops.BeginScheduledOperation(new SubmissionKey(f.Ops.IssueWriteContext(subject), "reopen-proof"), target, subject);
                        string reopen = operation.OperationId!;
                        await Program.MustComplete(f.Ops.DrainAsync(reopen));
                        f.Ops.AdvanceScheduledOperation(new(Execute, ConfirmLoad));
                        await Program.MustComplete(f.Ops.DrainAsync(reopen));
                        f.Ops.AdvanceScheduledOperation(new(Execute, ConfirmLoad));
                        await Program.MustComplete(f.Ops.DrainAsync(reopen));
                        var reopened = await ReadResume(id);
                        Check(reopened.TaskOriginRelation == "sameCity" && reopened.Save is TaskResumeEvidenceV6FoundSaveVerified saved &&
                            saved.CurrentVersionMatch == (exact ? "exact" : "differentVersion"),
                            "durable save distinguishes exact content from a later version at the same asset ID");
                        Check((await ReadResume(reopen)).Save is TaskResumeEvidenceV6FoundSaveUnavailable { Reason: "NOT_LOCAL_SAVE" },
                            "a load receipt is not accepted as the selected original save receipt");

                        Task<LoadReadyObservation?> ConfirmLoad(LoadTarget request, Action requirePreparationCurrent, Func<INativeLoadPort, bool> enter)
                        {
                            requirePreparationCurrent();
                            string? transitionId = null;
                            var scope = f.Context.Read();
                            if (!enter(new NativeLoadGate(scope.InstanceId, intent => {
                                transitionId = intent.TransitionId;
                                f.Context.ObserveReady(f.Context.EnterLoading(), world.CityId, request.AssetId, "local");
                                return NativeLoadInvocation.Started(Task.FromResult(true), request);
                            }))) return Task.FromResult<LoadReadyObservation?>(null);
                            return Task.FromResult<LoadReadyObservation?>(new LoadReadyObservation(f.Context.Read(), request, transitionId));
                        }
                    }
                    f.Context.ObserveReady(f.Context.EnterLoading(), "another-city", new string('d', 32));
                    var other = await ReadResume(id);
                    Check(other.TaskOriginRelation == "differentCity" && other.Save is TaskResumeEvidenceV6FoundSaveVerified {
                        TaskOriginRelation: "sameLoad", CurrentVersionMatch: "differentAsset" }, "another city never inherits the saved package or old load");
                    await f.Ops.StopTaskAsync(taskId, 1, f.Grants.Read("probe")!);
                    Check((await ReadResume(id)).Activity == "stopped", "an already stopped task stays stopped when reading resume evidence");
                }

                async Task<TaskResumeEvidenceV6Found> ReadResume(string? saveId)
                {
                    var query = new JObject { ["taskId"] = taskId };
                    if (saveId != null) query["saveOperationId"] = saveId;
                    await Send(observer, f.Limits, "task-resume", "tasks.resume.get", query);
                    return (TaskResumeEvidenceV6Found)ContractCodec.DecodeTaskResumeEvidenceV6((await Read(observer, f.Limits, "tasks.resume.get"))["result"]!);
                }

                async Task<SaveOperationFinished> Execute(string operationId, LocalSaveTarget target, SaveCommitPort enter)
                {
                    Check(target.CapturePreview && target.Name == saveName,
                        "the explicit preview and exact Unicode save name reach the native executor");
                    var native = enter.Invoke(() => { invoked++; return Task.FromResult(true); });
                    if (native == null) return new SaveOperationFinished(operationId, SubmissionKnowledge.NotSubmitted, "SAVE_COMMIT_GUARD_REJECTED");
                    Check(enter.IsSourceWorldCurrent(), "the completed source load can still update its native Quick Save selector");
                    savedPort = enter;
                    var proof = new SaveArtifactProof(new string('1', 32), new string('2', 32), 1024, new string('b', 64));
                    return new SaveOperationFinished(operationId, SubmissionKnowledge.Submitted, "SAVE_COMPLETED", await native, true, proof);
                }
            }
        }

        private static async Task CheckScheduledOverwritePort()
        {
            Program.Stage = "authorized exact manual overwrite through the ordinary save authority";
            const string capability = "saves.overwrite";
            using var f = new Fixture(withSaves: true);
            using var client = await f.Connect();
            string oldAsset = new string('a', 32), oldSha = new string('b', 64);
            var proof = new SaveArtifactProof(new string('c', 32), new string('d', 32), 1536, new string('e', 64));
            var control = f.Grants.Read("probe")!;
            long generation = f.Context.EnterLoading();
            Check(f.Context.ObserveReady(generation, "city-a", oldAsset, "local"), "use the verified local loaded source as the overwrite anchor");
            string taskId = (await f.CreateTasks(1))[0];
            var arguments = new JObject
            {
                ["submissionKey"] = new JObject { ["writeContextId"] = f.Ops.IssueWriteContext(control), ["requestId"] = "replace-this-version" },
                ["name"] = "Local manual save", ["metadataAssetId"] = oldAsset, ["maximumBytes"] = 4096,
                ["fingerprint"] = new JObject { ["bytes"] = 1024, ["sha256"] = oldSha }, ["capturePreview"] = true,
                ["task"] = new JObject { ["taskId"] = taskId, ["goalRevision"] = 1, ["controlVersion"] = 1 }
            };
            using (var reader = await f.Connect("observer", f.ObserverToken))
            {
                await Send(reader, f.Limits, "read-cannot-overwrite", capability, arguments);
                Check((string?)(await ReadAny(reader, f.Limits))["code"] == "UNAUTHORIZED", "overwrite uses Control admission");
            }
            var unrelated = (JObject)arguments.DeepClone();
            unrelated["metadataAssetId"] = new string('f', 32);
            await Send(client, f.Limits, "unrelated", capability, unrelated);
            Check((string?)(await ReadAny(client, f.Limits))["code"] == "SAVE_TARGET_OUTSIDE_SCOPE", "a same-name save is never an overwrite anchor");

            await Send(client, f.Limits, "overwrite", capability, arguments);
            var accepted = ContractCodec.DecodeSaveCreateResult((await Read(client, f.Limits, capability))["result"]!);
            await Send(client, f.Limits, "overwrite-duplicate", capability, arguments);
            Check((string?)(await Read(client, f.Limits, capability))["result"]?["operationId"] == accepted.OperationId,
                "the same overwrite joins its original operation");
            var versionChanged = (JObject)arguments.DeepClone();
            versionChanged["fingerprint"]!["sha256"] = new string('7', 64);
            await Send(client, f.Limits, "overwrite-conflict", capability, versionChanged);
            Check((string?)(await ReadAny(client, f.Limits))["code"] == "IDEMPOTENCY_CONFLICT", "the original key binds the exact old fingerprint");

            int calls = 0;
            await Program.MustComplete(f.Ops.DrainAsync(accepted.OperationId));
            var recovery = new SaveOverwriteRecovery(new string('6', 32), new string('9', 32), 96, 512);
            f.Flush.Arm();
            f.Ops.AdvanceScheduledOperation(new(Execute));
            try
            {
                await Program.MustComplete(f.Flush.Entered.Task);
                Check(calls == 0 && f.Ops.Lookup(accepted.OperationId, control).OverwriteRecovery == null,
                    "overwrite waits for the recovery-bearing commit's physical flush");
                f.Ops.AdvanceScheduledOperation(new(Execute));
            }
            finally { f.Flush.Release.Set(); }
            await Program.MustComplete(f.Ops.DrainAsync(accepted.OperationId));
            var prefix = f.Journal.CaptureConfirmedPrefix()!;
            Check(calls == 1 && prefix.Records.Count == 5 && JournalFactsFold.Fold(prefix.Records).AllRecordsValid,
                "task-bound overwrite uses one accepted frame, one recovery-bearing commit, and one terminal");
            var frame = JournalFrameCodec.Encode(prefix.Records.Single(record => record.SchemaRevision == 15), out int count);
            using (var stream = new MemoryStream(frame, 0, count, false))
            {
                var intent = ((OperationAccepted)JournalFrameCodec.Read(stream)!.Entry).Intent;
                var persisted = (LocalSaveTarget)intent.Target;
                Check(persisted.Previous?.MetadataAssetId == oldAsset && persisted.Previous.Sha256 == oldSha &&
                    persisted.Previous.Bytes == 1024 && persisted.CapturePreview && intent.TaskSave?.TaskId == taskId,
                    "the old version, preview choice and explicit task survive the real frame codec");
            }
            var commitFrame = JournalFrameCodec.Encode(prefix.Records.Single(record => record.SchemaRevision == 8), out int commitBytes);
            using (var stream = new MemoryStream(commitFrame, 0, commitBytes, false))
            {
                var persisted = ((CommitIntended)JournalFrameCodec.Read(stream)!.Entry).OverwriteRecovery;
                Check(persisted?.DataAssetId == recovery.DataAssetId && persisted.OuterCid == recovery.OuterCid &&
                    persisted.DataOffset == recovery.DataOffset && persisted.DataBytes == recovery.DataBytes,
                    "the old package identities and actual native byte range survive the real commit frame codec");
            }
            var followup = (JObject)arguments.DeepClone();
            followup["submissionKey"]!["requestId"] = "replace-new-version";
            followup["metadataAssetId"] = proof.MetadataAssetId;
            followup["fingerprint"] = new JObject { ["bytes"] = proof.Bytes, ["sha256"] = proof.Sha256 };
            await Send(client, f.Limits, "verified-destination", capability, followup);
            var next = ContractCodec.DecodeSaveCreateResult((await Read(client, f.Limits, capability))["result"]!);
            Check(next.OperationId != accepted.OperationId, "a verified replacement in the same load scope becomes an eligible exact target");
            await Program.MustComplete(f.Ops.DrainAsync(next.OperationId));
            f.Ops.AdvanceScheduledOperation(new(RestoreAfterFailure));
            await Program.MustComplete(f.Ops.DrainAsync(next.OperationId));
            await Send(client, f.Limits, "restored-original", "operations.get", new JObject
            { ["selector"] = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = followup["submissionKey"]!.DeepClone() } });
            var restored = (await Read(client, f.Limits, "operations.get"))["result"]?["result"]?["lookup"];
            Check((string?)restored?["state"] == "failed" &&
                (string?)restored?["receipt"]?["reasonCode"] == "SAVE_OVERWRITE_ORIGINAL_RESTORED" &&
                (bool?)restored?["receipt"]?["completionEventSuccess"] == false && restored?["receipt"]?["artifact"]?.Type == JTokenType.Null,
                "a restored original keeps the native failure and never supplies a successful replacement artifact");
            await Send(client, f.Limits, "task-prior-anchor", "tasks.resume.get",
                new JObject { ["taskId"] = taskId, ["checkpointPage"] = new JObject() });
            var resumed = ContractCodec.DecodeTaskResumeEvidenceV6((await Read(client, f.Limits, "tasks.resume.get"))["result"]!);
            Check(resumed is TaskResumeEvidenceV6Found { Save: TaskResumeEvidenceV6FoundSaveVerified { BoundGoalRevision: 1 } linked } found &&
                linked.OperationId == accepted.OperationId && linked.Fingerprint.Sha256 == proof.Sha256 &&
                found.CheckpointPage.Value.Items.Single().OperationId == accepted.OperationId,
                "the checkpoint list includes the last successful save and excludes the failed overwrite");

            async Task<SaveOperationFinished> Execute(string id, LocalSaveTarget target, SaveCommitPort enter)
            {
                enter.RequirePreparationCurrent();
                Check(enter.Invoke(() => throw new InvalidOperationException("The overwrite entered before recovery proof.")) == null,
                    "the physical save guard cannot be entered before recovery proof");
                if (!await enter.RecordRecoveryAsync(recovery))
                    return new SaveOperationFinished(id, SubmissionKnowledge.NotSubmitted, "COMMIT_NOT_CONFIRMED");
                var native = enter.Invoke(() =>
                {
                    Check(target.Previous?.Sha256 == oldSha && target.Previous.MetadataAssetId == oldAsset, "the executor sees the accepted prior version");
                    calls++;
                    return Task.FromResult(true);
                });
                if (native == null) return new SaveOperationFinished(id, SubmissionKnowledge.NotSubmitted, "SAVE_COMMIT_GUARD_REJECTED");
                return new SaveOperationFinished(id, SubmissionKnowledge.Submitted, "SAVE_ARTIFACT_VERIFIED_WITH_PREVIEW", await native, true, proof);
            }

            async Task<SaveOperationFinished> RestoreAfterFailure(string id, LocalSaveTarget _, SaveCommitPort enter)
            {
                if (!await enter.RecordRecoveryAsync(new SaveOverwriteRecovery(proof.DataAssetId, new string('2', 32), 80, 1024)))
                    return new SaveOperationFinished(id, SubmissionKnowledge.NotSubmitted, "COMMIT_NOT_CONFIRMED");
                var native = enter.Invoke(() => Task.FromResult(true));
                return native == null
                    ? new SaveOperationFinished(id, SubmissionKnowledge.NotSubmitted, "SAVE_COMMIT_GUARD_REJECTED")
                    : new SaveOperationFinished(id, SubmissionKnowledge.Submitted, "SAVE_OVERWRITE_ORIGINAL_RESTORED", await native, false);
            }
        }

        private static async Task CheckExplicitOverwriteRecoveryPort()
        {
            Program.Stage = "authenticated recovery retries the original overwrite in the ordinary native queue";
            const string capability = "saves.overwrite.recover";
            using var f = new Fixture(withSaves: true);
            using var client = await f.Connect();
            var subject = f.Grants.Read("probe")!;
            var previous = new LocalSaveVersion(new string('1', 32), 1024, new string('b', 64));
            var evidence = new SaveOverwriteRecovery(new string('2', 32), new string('3', 32), 80, 512);
            long generation = f.Context.EnterLoading();
            Check(f.Context.ObserveReady(generation, "city-a", previous.MetadataAssetId, "local"), "the actual local source anchors retry fixture save");
            var target = new LocalSaveTarget("manual", 4096, previous: previous);
            var original = f.Ops.BeginScheduledOperation(new SubmissionKey(f.Ops.IssueWriteContext(subject), "replace"), target, subject);
            string id = original.OperationId!;
            await Program.MustComplete(f.Ops.DrainAsync(id));
            f.Ops.AdvanceScheduledOperation(new(async (operation, _, commit) =>
            {
                if (!await commit.RecordRecoveryAsync(evidence) || commit.Invoke(() => Task.FromResult(false)) is not Task<bool> native)
                    throw new InvalidOperationException("Expected an authorized overwrite submission.");
                return new SaveOperationFinished(operation, SubmissionKnowledge.Submitted, "SAVE_OVERWRITE_RECOVERY_RETAINED", await native, false);
            }));
            await Program.MustComplete(f.Ops.DrainAsync(id));
            var initial = f.Journal.CaptureConfirmedPrefix()!.ThroughSequence;
            string write = f.Ops.IssueWriteContext(subject);
            var arguments = Arguments(write);
            using (var readOnly = await f.Connect("observer", f.ObserverToken))
            {
                await Send(readOnly, f.Limits, "read-recover", capability, arguments);
                Check((string?)(await ReadAny(readOnly, f.Limits))["code"] == "UNAUTHORIZED", "recovery admission requires Control");
            }
            string outsiderToken = HandshakeProof.RandomHex();
            await f.Grants.UpdateAsync("other", GrantScope.Read | GrantScope.Control, outsiderToken, null);
            using (var outsider = await f.Connect("other", outsiderToken))
            {
                await Send(outsider, f.Limits, "other-recover", capability, Arguments(f.Ops.IssueWriteContext(f.Grants.Read("other")!)));
                Check((string?)(await ReadAny(outsider, f.Limits))["code"] == "UNAUTHORIZED", "another Control profile cannot recover the original subject's save");
            }
            Check(await Status(write) == "pending" && await Status(write) == "pending", "repeating one context attaches to a single attempt");
            int calls = 0;
            LocalSaveExecutor noSave = (_, _, _) => throw new InvalidOperationException("Recovery never invokes the original save.");
            f.Ops.AdvanceScheduledOperation(new(noSave, recover: (_, _, _, _, _) => { calls++; return Task.FromResult(false); }));
            await WaitUntil(() => f.Ops.BeginOverwriteRecovery(id, write, subject) == "unconfirmed");
            Check(await Status(write) == "unconfirmed" && f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == initial,
                "a physical conflict leaves the original receipt and does not consume a frame");

            string stale = f.Ops.IssueWriteContext(subject);
            Check(await Status(stale) == "pending", "a fresh context makes a new recovery attempt");
            f.Context.EnterMenu();
            f.Ops.AdvanceScheduledOperation(new(noSave, recover: (_, _, _, _, _) => { calls++; return Task.FromResult(true); }));
            await WaitUntil(() => f.Ops.BeginOverwriteRecovery(id, stale, subject) == "unconfirmed");
            Check(calls == 1, "scope change before the safe point prevents the next physical attempt");

            string retry = f.Ops.IssueWriteContext(subject);
            Check(await Status(retry) == "pending", "the same original operation can retry from a current menu context");
            f.Flush.Arm();
            try
            {
                f.Ops.AdvanceScheduledOperation(new(noSave, recover: (operation, selected, proof, scope, current) =>
                {
                    Check(operation == id && selected.Previous?.Sha256 == previous.Sha256 && proof.OuterCid == evidence.OuterCid &&
                        scope.State == "menu" && current(), "active recovery only receives the original target and current authorization");
                    calls++;
                    return Task.FromResult(true);
                }));
                await Program.MustComplete(f.Flush.Entered.Task);
                Check(await Status(retry) == "pending" && f.Ops.Lookup(id, subject).Save?.ReasonCode == "SAVE_OVERWRITE_RECOVERY_RETAINED",
                    "active recovery stays pending and original receipt unchanged until Flush");
            }
            finally { f.Flush.Release.Set(); }
            await WaitUntil(() => f.Ops.Lookup(id, subject).Save?.ReasonCode == "SAVE_OVERWRITE_ORIGINAL_VERIFIED");
            await Send(client, f.Limits, "verified-original", "operations.get", new JObject
            { ["selector"] = new JObject { ["kind"] = "operationId", ["operationId"] = id } });
            var receipt = (await Read(client, f.Limits, "operations.get"))["result"]?["result"]?["lookup"];
            Check(await Status(retry) == "verified" && calls == 2 && f.Journal.CaptureConfirmedPrefix()!.ThroughSequence == initial + 1 &&
                (string?)receipt?["receipt"]?["reasonCode"] == "SAVE_OVERWRITE_ORIGINAL_VERIFIED" &&
                (bool?)receipt?["receipt"]?["nativeReturnValue"] == false && (bool?)receipt?["receipt"]?["completionEventSuccess"] == false,
                "confirmed recovery appends only its fact and preserves the original native result through the normal query");

            JObject Arguments(string context) => new JObject { ["operationId"] = id, ["writeContextId"] = context };
            async Task<string> Status(string context)
            {
                await Send(client, f.Limits, Guid.NewGuid().ToString("N"), capability, Arguments(context));
                var receipt = ContractCodec.DecodeSaveOverwriteRecoveryResult((await Read(client, f.Limits, capability))["result"]!);
                if (receipt.OperationId != id) throw new InvalidOperationException("Recovery response operation mismatch.");
                return receipt.Status;
            }
        }

        private static async Task CheckScheduledAutosavePort()
        {
            Program.Stage = "authenticated autosave settings admission and original operation lookup";
            const string capability = "saves.autosave.set";
            using (var f = new Fixture(withSaves: true))
            using (var client = await f.Connect())
            {
                f.Context.EnterMenu();
                var menu = f.Context.Read();
                await Send(client, f.Limits, "issue-autosave", "tasks.context.issue", new JObject {
                    ["instanceId"] = menu.InstanceId, ["generation"] = menu.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) });
                var issued = ContractCodec.DecodeTaskWriteContext((await Read(client, f.Limits, "tasks.context.issue"))["result"]!);
                var key = new JObject { ["writeContextId"] = issued.WriteContextId, ["requestId"] = "change-autosave" };
                var desired = new JObject { ["enabled"] = true, ["intervalSeconds"] = 120, ["retentionCount"] = 2 };
                var request = new JObject { ["submissionKey"] = key.DeepClone(),
                    ["expected"] = new JObject { ["enabled"] = false, ["intervalSeconds"] = 600, ["retentionCount"] = 10 },
                    ["desired"] = desired.DeepClone() };
                var selector = new JObject { ["kind"] = "submissionKey", ["submissionKey"] = key.DeepClone() };
                Check(f.Ops.ActiveCount == 0, "issue does not start a native operation");
                await Send(client, f.Limits, "unacknowledged-autosave", capability, request);
                Check((string?)(await ReadAny(client, f.Limits))["code"] == "AUTOSAVE_PRUNING_NOT_ACKNOWLEDGED" && f.Ops.ActiveCount == 0,
                    "a potentially pruning change needs explicit agreement before any admission");
                request["allowPruning"] = true;
                using (var denied = await f.Connect("observer", f.ObserverToken))
                {
                    await Send(denied, f.Limits, "denied-autosave", capability, request);
                    Check((string?)(await ReadAny(denied, f.Limits))["code"] == "UNAUTHORIZED" && f.Ops.ActiveCount == 0,
                        "read permission cannot submit or reserve an autosave change");
                }
                await Send(client, f.Limits, "admit-autosave", capability, request);
                var admitted = ContractCodec.DecodeSaveCreateResult((await Read(client, f.Limits, capability))["result"]!);
                string id = admitted.OperationId;
                Check(admitted.SubmissionKey.WriteContextId == issued.WriteContextId && admitted.SubmissionKey.RequestId == "change-autosave",
                    "the actual admission returns the original settings request identity");
                var repeated = (JObject)request.DeepClone();
                repeated.Remove("allowPruning");
                await Send(client, f.Limits, "repeat-autosave", capability, repeated);
                Check((string?)(await Read(client, f.Limits, capability))["result"]?["operationId"] == id,
                    "a repeated settings request joins the original admission without a second acknowledgement");
                var conflicting = (JObject)request.DeepClone();
                conflicting["desired"]!["intervalSeconds"] = 300;
                await Send(client, f.Limits, "conflicting-autosave", capability, conflicting);
                Check((string?)(await ReadAny(client, f.Limits))["code"] == "IDEMPOTENCY_CONFLICT",
                    "the original key cannot change the desired settings");
                await Program.MustComplete(f.Ops.DrainAsync(id));
                int calls = 0;
                f.Ops.AdvanceScheduledOperation(new(NoSave, autosave: Execute));
                await Program.MustComplete(f.Ops.DrainAsync(id));
                f.Ops.AdvanceScheduledOperation(new(NoSave, autosave: Execute));
                await Program.MustComplete(f.Ops.DrainAsync(id));
                using var observer = await f.Connect("observer", f.ObserverToken);
                await Send(observer, f.Limits, "observe-autosave", "operations.get", new JObject { ["selector"] = selector });
                var result = (await Read(observer, f.Limits, "operations.get"))["result"]!;
                var lookup = result["result"]?["lookup"];
                Check(calls == 1 && (string?)lookup?["kind"] == "autosaveFound" && (string?)lookup?["operationId"] == id &&
                    (string?)lookup?["state"] == "succeeded" && JToken.DeepEquals(lookup?["receipt"]?["applied"], desired) &&
                    JToken.DeepEquals(lookup?["receipt"]?["persisted"], desired) && JToken.DeepEquals(result["selector"], selector),
                    "an independent read session recovers both observations by the original operation key");

                Task<AutosaveSettingsFinished> Execute(string operationId, WorldContextSnapshot source, AutosaveSettingsChangeTarget target, Action<Action> apply)
                {
                    Check(source.State == "menu" && target.MayPrune, "the native executor receives the original guarded menu scope");
                    apply(() => calls++);
                    return Task.FromResult(new AutosaveSettingsFinished(operationId, SubmissionKnowledge.Submitted,
                        "SETTINGS_VERIFIED", target.Desired, target.Desired));
                }
            }
            static Task<SaveOperationFinished> NoSave(string id, LocalSaveTarget target, SaveCommitPort enter) =>
                throw new InvalidOperationException("Autosave settings must not enter the city save adapter.");
        }

        private static async Task CheckLandAcrossSaves()
        {
            Program.Stage = "native land reads refresh across save assets and reloads";
            const string capability = "progression.land.get";
            using var f = new Fixture(withCityOverview: true);
            using var client = await f.Connect("observer", f.ObserverToken);
            var broker = f.Land!;
            string assetA = new string('a', 32), assetB = new string('b', 32);
            JObject NewScope(string asset, string city)
            {
                long generation = f.Context.EnterLoading();
                Check(f.Context.Read().SourceSaveAssetId == null && f.Context.ObserveReady(generation, city, asset),
                    "preload invalidates the former save before the new native source is ready");
                return new JObject { ["instanceId"] = f.Identity.InstanceId,
                    ["generation"] = generation.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            }
            async Task CheckContext(string request, JObject scope, string expectedAsset, string expectedCity)
            {
                await Send(client, f.Limits, request, "system.context", new JObject());
                var state = (await Read(client, f.Limits, "system.context"))["result"]!;
                Check((string?)state["world"]?["sourceSaveAssetId"] == expectedAsset && (string?)state["world"]?["cityId"] == expectedCity &&
                    (string?)state["world"]?["generation"] == (string?)scope["generation"],
                    "the public context identifies the current save independently of the city and load generation");
            }

            var first = NewScope(assetA, "shared-city");
            await CheckContext("land-first-save", first, assetA, "shared-city");
            await Send(client, f.Limits, "land-old-quote", capability, new JObject { ["kind"] = "quote", ["scope"] = first.DeepClone() });
            LandReadBroker.CaptureWork? work = null;
            await WaitUntil(() => broker.TryClaim(out work));
            var original = work!;
            var second = NewScope(assetB, "shared-city");
            broker.Complete(original, new LandCapture(original.Scope, Quote(original.Scope, 4, 2, 30)));
            Check((string?)(await Read(client, f.Limits, capability))["result"]?["reason"] == "SCOPE_CHANGED",
                "in-flight quote from a different save of the same city cannot publish");
            await broker.WhenIdle;
            await CheckContext("land-second-save", second, assetB, "shared-city");
            var pageQuery = new JObject { ["kind"] = "tiles", ["scope"] = second.DeepClone(), ["afterEntityIndex"] = 25, ["limit"] = 1 };
            await Send(client, f.Limits, "land-new-page", capability, pageQuery);
            await WaitUntil(() => broker.TryClaim(out work));
            Check(work!.Query is LandQueryTiles { AfterEntityIndex: 25 } && LandReadBroker.MatchesScope(work.Query, work.Scope),
                "the new save's tile cursor uses its current load scope");
            using var pageGuard = f.Dispatcher.BeginRead(capability, CurrentRevision(capability), pageQuery, f.Observer);
            broker.Complete(work, new LandCapture(work.Scope, new LandStateV2Tiles { Kind = "tiles",
                Scope = new LandStateV2TilesScope { InstanceId = work.Scope.InstanceId, Generation = (string)second["generation"]! },
                RemainingPermits = 3, Entries = new List<LandStateV2TilesEntriesItem> { new LandStateV2TilesEntriesItem {
                    EntityIndex = 29, EntityVersion = 9, Owned = false, Initial = false, Center = new LandStateV2TilesEntriesItemCenter { X = 17, Z = -11 }
                } }, NextAfterEntityIndex = 29 }));
            var page = (await Read(client, f.Limits, capability))["result"]!;
            Check((int?)page["remainingPermits"] == 3 && (int?)page["entries"]?[0]?["entityVersion"] == 9 &&
                (int?)page["nextAfterEntityIndex"] == 29, "the new save observes its own permit count and entity version");
            await broker.WhenIdle;
            var reloaded = NewScope(assetB, "shared-city");
            Check((string?)reloaded["generation"] != (string?)second["generation"] &&
                (string?)pageGuard.GetCurrentResult()["reason"] == "SCOPE_CHANGED",
                "reloading the same save also invalidates its previously published scope");
            await CheckContext("land-reload-save", reloaded, assetB, "shared-city");
            var quoteQuery = new JObject { ["kind"] = "quote", ["scope"] = reloaded.DeepClone() };
            await Send(client, f.Limits, "land-reload-quote", capability, quoteQuery);
            await WaitUntil(() => broker.TryClaim(out work));
            using var quoteGuard = f.Dispatcher.BeginRead(capability, CurrentRevision(capability), quoteQuery, f.Observer);
            broker.Complete(work!, new LandCapture(work!.Scope, Quote(work.Scope, 15, 1, 0)));
            var quote = (await Read(client, f.Limits, capability))["result"]!;
            Check((int?)quote["selection"]?[0]?["entityVersion"] == 15 && (int?)quote["remainingPermits"] == 1 &&
                (int?)quote["cost"] == 0 && (int?)quote["upkeepChange"] == -4 && quote["restrictions"]!.Count() == 0 &&
                (string?)quote["selectionFingerprint"] == new string('e', 64), "zero cost, real upkeep and the fresh entity version survive the pipe");
            await broker.WhenIdle;
            var otherCity = NewScope(assetA, "other-city");
            await CheckContext("land-other-city", otherCity, assetA, "other-city");
            Check((string?)quoteGuard.GetCurrentResult()["reason"] == "SCOPE_CHANGED", "switching city also invalidates the selection quote");

            static LandStateV2Quote Quote(WorldContextSnapshot scope, int version, int permits, int cost) => new LandStateV2Quote {
                Kind = "quote", Scope = new LandStateV2QuoteScope { InstanceId = scope.InstanceId,
                    Generation = scope.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                Selection = new List<LandStateV2QuoteSelectionItem> { new LandStateV2QuoteSelectionItem { EntityIndex = 29, EntityVersion = version } },
                RemainingPermits = permits, Cash = 30, Cost = cost, UpkeepChange = -4, Restrictions = new List<string>(),
                SelectionFingerprint = new string('e', 64)
            };
        }

        private static async Task CheckCityOverviewPort()
        {
            Program.Stage = "city overview uses the authenticated bounded deferred port";
            using (var f = new Fixture(withCityOverview: true))
            using (var client = await f.Connect())
            {
                await Send(client, f.Limits, "city-read", "city.overview", new JObject());
                CityOverviewReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.CityOverview!.TryClaim(out work));
                await Send(client, f.Limits, "city-context", "system.context", new JObject());
                Check((string?)(await Read(client, f.Limits, "system.context"))["requestId"] == "city-context",
                    "a pending native city read does not block another ordinary read");
                var facts = new CityOverviewCapture(work!.Scope, "test-game", 10, 11, 0, 0, 0, -7, false,
                    SimulationSpeedFact.Observed(0, 0), GameClockFact.Unavailable("COMPONENT_UNAVAILABLE"));
                using var cityGuard = f.Dispatcher.BeginRead("city.overview", CurrentRevision("city.overview"), new JObject(), f.Observer);
                f.CityOverview!.Complete(work, facts);
                var result = (await Read(client, f.Limits, "city.overview"))["result"]!;
                Check((string?)result["scope"]?["instanceId"] == f.Identity.InstanceId &&
                    (int?)result["population"]?["value"] == 0 && (int?)result["treasury"]?["value"] == -7 &&
                    result["population"]?["sourceUpdatedFrame"]?.Type == JTokenType.Null,
                    "the real pipe preserves legitimate zero, negative money and unknown source age");
                await f.CityOverview.WhenIdle;

                const string milestoneTool = "milestones.get";
                var milestones = f.Milestones!;
                await Send(client, f.Limits, "milestone-read", milestoneTool, new JObject());
                MilestoneReadBroker.CaptureWork? milestoneWork = null;
                await WaitUntil(() => milestones.TryClaim(out milestoneWork));
                using var milestoneGuard = f.Dispatcher.BeginRead(milestoneTool, CurrentRevision(milestoneTool), new JObject(), f.Observer);
                milestones.Complete(milestoneWork!, new MilestoneCapture(milestoneWork!.Scope, 3, 5000, false,
                    new PendingMilestone(3, 12, 4, "UI_OBSCURED")));
                var milestone = (await Read(client, f.Limits, milestoneTool))["result"]!;
                Check((string?)milestone["scope"]?["instanceId"] == f.Identity.InstanceId &&
                    (int?)milestone["achievedMilestone"] == 3 && (int?)milestone["pending"]?["entityVersion"] == 4 &&
                    (string?)milestone["pending"]?["close"] == "UI_OBSCURED",
                    "a pending milestone and its exact close restriction survive the authenticated read");
                await milestones.WhenIdle;

                const string progressionTool = "progression.get";
                var progression = f.Progression!;
                await Send(client, f.Limits, "progression-read", progressionTool, new JObject());
                ProgressionReadBroker.CaptureWork? progressionWork = null;
                await WaitUntil(() => progression.TryClaim(out progressionWork));
                using var progressionGuard = f.Dispatcher.BeginRead(progressionTool, CurrentRevision(progressionTool), new JObject(), f.Observer);
                progression.Complete(progressionWork!, new ProgressionCapture(progressionWork!.Scope, 3, 5000, false, 0,
                    new LandProgress(120, 73, 9, 2, false), new[] { new MilestoneReward(4, 9000, 50000, 3, 4, 12000, false) },
                    new ProgressionProvider(new string('a', 32), "1.3.2.0", true), new TileExpansionSettings("extraPermitsAtFinalMilestone", true, false, 0.5),
                    31, true, new ProgressionProvider(new string('b', 32), "1.3.1.0", true), false));
                var progressState = (await Read(client, f.Limits, progressionTool))["result"]!;
                Check((string?)progressState["scope"]?["instanceId"] == f.Identity.InstanceId &&
                    (int?)progressState["developmentPoints"] == 0 && (int?)progressState["land"]?["remainingPermits"] == 2 &&
                    (int?)progressState["land"]?["registeredTiles"] == 120 &&
                    (int?)progressState["milestoneRewards"]?[0]?["mapTilePermits"] == 4 &&
                    (int?)progressState["tileExpansion"]?["grantedStartingPermits"] == 31,
                    "registered map, actual permits, zero development balance and future reward remain separate facts");
                Check((string?)progressState["tileExpansion"]?["provider"]?["assetGuid"] == new string('a', 32) &&
                    (string?)progressState["tileExpansion"]?["settings"]?["configuredUnlockMode"] == "extraPermitsAtFinalMilestone" &&
                    (double?)progressState["tileExpansion"]?["settings"]?["upkeepMultiplier"] == 0.5 &&
                    (bool?)progressState["achievements"]?["gameEnabled"] == true && (bool?)progressState["achievements"]?["fixerMonitoring"] == false,
                    "the current configuration, prior load-time grant, game eligibility and fixer monitoring remain independent");
                await progression.WhenIdle;

                const string developmentTool = "progression.development.list";
                var development = f.DevelopmentNodes!;
                var definitionScope = new JObject { ["instanceId"] = f.Identity.InstanceId,
                    ["generation"] = f.Context.Read().Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) };
                var developmentQuery = new JObject { ["scope"] = definitionScope, ["afterEntityIndex"] = 22, ["limit"] = 1 };
                await Send(client, f.Limits, "development-page", developmentTool, developmentQuery);
                DevelopmentNodeReadBroker.CaptureWork? nodeWork = null;
                await WaitUntil(() => development.TryClaim(out nodeWork));
                Check(DevelopmentNodeReadBroker.MatchesScope(nodeWork!.Query, nodeWork.Scope) && nodeWork.Query.AfterEntityIndex == 22,
                    "the native request is bound to the observed city and cursor");
                using var developmentGuard = f.Dispatcher.BeginRead(developmentTool, CurrentRevision(developmentTool), developmentQuery, f.Observer);
                development.Complete(nodeWork, new DevelopmentNodeCapture(nodeWork.Scope, 22, 3,
                    new List<DevelopmentNodePagePageEntriesItem> { new DevelopmentNodePagePageEntriesItem {
                        EntityIndex = 29, EntityVersion = 4, PrefabName = "Fixture Node", PointCost = 3, Availability = "eligible",
                        PrerequisiteAlternatives = new List<DevelopmentNodePagePageEntriesItemPrerequisiteAlternativesItem> {
                            new DevelopmentNodePagePageEntriesItemPrerequisiteAlternativesItem { EntityIndex = 11, EntityVersion = 2 },
                            new DevelopmentNodePagePageEntriesItemPrerequisiteAlternativesItem { EntityIndex = 17, EntityVersion = 6 }
                        }
                    } }, 29));
                var developmentPage = (await Read(client, f.Limits, developmentTool))["result"]!;
                Check((int?)developmentPage["nextAfterEntityIndex"] == 29 && (int?)developmentPage["availablePoints"] == 3 &&
                    (int?)developmentPage["entries"]?[0]?["prerequisiteAlternatives"]?[1]?["entityVersion"] == 6,
                    "a complete page carries the next cursor, native alternative references, and observed balance");
                await development.WhenIdle;

                await Send(client, f.Limits, "progression-partial", progressionTool, new JObject());
                await WaitUntil(() => progression.TryClaim(out progressionWork));
                progression.Complete(progressionWork!, new ProgressionCapture(progressionWork!.Scope, 3, 5000, false, null, null, null));
                var partial = (await Read(client, f.Limits, progressionTool))["result"]!;
                Check((string?)partial["kind"] == "state" && (int?)partial["currentXp"] == 5000 &&
                    partial["developmentPoints"]?.Type == JTokenType.Null && partial["land"]?.Type == JTokenType.Null &&
                    partial["milestoneRewards"]?.Type == JTokenType.Null && partial["achievements"]?["gameEnabled"]?.Type == JTokenType.Null &&
                    (string?)partial["tileExpansion"]?["provider"]?["kind"] == "unavailable" &&
                    partial["tileExpansion"]?["grantedStartingPermits"]?.Type == JTokenType.Null,
                    "unavailable mod and platform observations do not become zero, false or an empty reward schedule");
                await progression.WhenIdle;

                const string progressTool = "simulation.progress.get";
                var progress = f.SimulationProgress!;
                using (var process = Process.GetCurrentProcess())
                {
                    long before = process.TotalProcessorTime.Ticks;
                    long? sampled = ProcessResources.ReadCpuTimeTicks();
                    long after = process.TotalProcessorTime.Ticks;
                    Check(sampled >= before && sampled <= after,
                        "the Windows sample reads user and kernel CPU time on the current process in FILETIME units");
                }
                int samples = 0;
                SimulationProgressPoint? Sample(WorldContextSnapshot _) => ++samples == 1
                    ? new SimulationProgressPoint(uint.MaxValue - 2, 4, 2000, 15_000_001)
                    : new SimulationProgressPoint(3, 0, 2008, 23_451_209);

                await Send(client, f.Limits, "sim-window", progressTool, new JObject());
                await WaitUntil(() => { progress.Observe(Sample); return samples == 1; });
                using var progressGuard = f.Dispatcher.BeginRead(progressTool, CurrentRevision(progressTool), new JObject(), f.Observer);
                progress.Observe(Sample);
                Check(samples == 1, "the observation interval never repeats native reads while waiting");
                await Task.Delay(275);
                progress.Observe(Sample);
                var measured = (await Read(client, f.Limits, progressTool))["result"]!;
                Check(samples == 2 && (string?)measured["scope"]?["instanceId"] == f.Identity.InstanceId &&
                    (long?)measured["elapsedMicroseconds"] >= 250000 && (uint?)measured["advancedFrames"] == 6 &&
                    (int?)measured["renderedFrames"] == 8 && (long?)measured["processCpuMicroseconds"] == 845_120 &&
                    (double?)measured["startSelectedSpeed"] == 4 &&
                    (double?)measured["endSelectedSpeed"] == 0,
                    "the shared interval preserves render frames, simulation frames and CPU time even when the endpoint is paused");
                await progress.WhenIdle;
                foreach (int? last in new int?[] { 20, 19, null })
                using (var window = progress.Capture())
                {
                    progress.Observe(_ => new SimulationProgressPoint(40, 1, 20, 20));
                    await Task.Delay(275);
                    progress.Observe(_ => new SimulationProgressPoint(45, 1, last, last));
                    var resultWindow = await window.Completion;
                    Check((uint?)resultWindow["advancedFrames"] == 5 &&
                        (last == 20 ? (int?)resultWindow["renderedFrames"] == 0 && (long?)resultWindow["processCpuMicroseconds"] == 0
                            : resultWindow["renderedFrames"]?.Type == JTokenType.Null && resultWindow["processCpuMicroseconds"]?.Type == JTokenType.Null),
                        "zero, regression and missing render and CPU observations preserve the independent simulation outcome");
                    await progress.WhenIdle;
                }
                using (var cancelled = progress.Capture())
                {
                    progress.Observe(Sample);
                    cancelled.Dispose();
                    Check(progress.WhenIdle.IsCompleted && cancelled.Completion.IsCanceled,
                        "cancelling the first sample releases the existing read lease immediately");
                }
                using (var abandoned = progress.Capture())
                {
                    progress.Observe(Sample);
                    f.Context.EnterMenu();
                    progress.Observe(Sample);
                    Check((string?)(await abandoned.Completion)["reason"] == "SCOPE_CHANGED" &&
                        (string?)progressGuard.GetCurrentResult()["reason"] == "SCOPE_CHANGED",
                        "a load boundary invalidates both an open interval and a queued response");
                }
                await Send(client, f.Limits, "sim-menu", progressTool, new JObject());
                Check((string?)(await Read(client, f.Limits, progressTool))["result"]?["reason"] == "MENU",
                    "simulation progress does not need to sample the native menu");
                Check((string?)milestoneGuard.GetCurrentResult()["reason"] == "SCOPE_CHANGED",
                    "a published milestone identity cannot cross the city scope");
                Check((string?)progressionGuard.GetCurrentResult()["reason"] == "SCOPE_CHANGED",
                    "a progression snapshot cannot cross the city scope");
                Check((string?)developmentGuard.GetCurrentResult()["reason"] == "SCOPE_CHANGED" &&
                    !DevelopmentNodeReadBroker.MatchesScope(nodeWork.Query, f.Context.Read()),
                    "a development page and its cursor cannot cross the city scope");

                Check((string?)cityGuard.GetCurrentResult()["reason"] == "SCOPE_CHANGED",
                    "a completed read is revalidated at result acquisition after changing city scope");
                await Send(client, f.Limits, "city-menu", "city.overview", new JObject());
                Check((string?)(await Read(client, f.Limits, "city.overview"))["result"]?["reason"] == "MENU",
                    "menu reads report unavailable without waiting for or loading a city");
            }
        }

        private static async Task CheckBuildingInspectionPort()
        {
            foreach (bool revoke in new[] { false, true })
            using (var f = new Fixture(withBuildings: true))
            using (var client = await f.Connect())
            {
                Program.Stage = "building inspection shares the authenticated deferred port and send-time Read guard";
                var query = new JObject { ["target"] = new JObject { ["kind"] = "entityRef", ["ref"] = new JObject {
                    ["instanceId"] = f.Identity.InstanceId, ["generation"] = f.Context.Read().Generation.ToString(), ["index"] = 42, ["version"] = 7 } } };
                await Send(client, f.Limits, "inspect", "buildings.inspect", query);
                BuildingInspectionReadBroker.CaptureWork? work = null;
                await WaitUntil(() => f.Buildings!.TryClaim(out work));
                await Send(client, f.Limits, "while-inspecting", "system.context", new JObject());
                Check((string?)(await Read(client, f.Limits, "system.context"))["requestId"] == "while-inspecting", "one native building read does not block another ordinary read");
                if (revoke) await f.Grants.UpdateAsync("probe", GrantScope.Control, f.Token, null);
                f.Buildings!.Complete(work!, BuildingInspectionTests.Facts(work!.Scope, work.Query));
                var response = await ReadAny(client, f.Limits);
                Check(revoke ? (string?)response["kind"] == "error" && (string?)response["code"] == "UNAUTHORIZED" :
                    (string?)response["kind"] == "result" && (int?)response["result"]?["object"]?["index"] == 42 &&
                    (string?)response["result"]?["building"]?["nativeLabel"]?["value"] == "北岸风力站",
                    "completed building data is delivered only under current Read authorization");
                await Program.MustComplete(f.Buildings.WhenIdle);
            }
        }


        private static async Task CheckObjectNamePort()
        {
            using var fixture = new Fixture(withObjectNames: true);
            using var client = await fixture.Connect();
            Program.Stage = "object naming target reads stay tied to a published loading scope";
            var scope = fixture.Context.Read();
            string generation = scope.Generation.ToString();
            var query = new JObject { ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["object"] = new JObject { ["index"] = 42, ["version"] = 7 } };

            for (int attempt = 0; attempt < 3; attempt++)
            {
                await Send(client, fixture.Limits, "naming-" + attempt, "objects.name.get", query);
                ObjectNameReadBroker.CaptureWork? work = null;
                await WaitUntil(() => fixture.ObjectNames!.TryClaim(out work));
                bool street = attempt == 0;
                string targetType = street ? "street" : "vehicle";
                string name = street ? "北岸路" : "海港号";
                if (attempt == 2) fixture.Context.EnterLoading();
                fixture.ObjectNames!.Complete(work!, new ObjectNameReadBroker.Sample(scope, new ObjectNameResultV2Resolved
                {
                    Kind = "resolved", TargetType = targetType, StreetSegmentSlots = street ? 12 : (int?)null,
                    Scope = new ObjectNameResultV2ResolvedScope { InstanceId = scope.InstanceId, Generation = generation },
                    Requested = new ObjectNameResultV2ResolvedRequested { Index = 42, Version = 7 },
                    Target = new ObjectNameResultV2ResolvedTarget { Index = 99, Version = 3 },
                    CustomName = new ObjectNameResultV2ResolvedCustomName { Value = name },
                    NativeLabel = new ObjectNameResultV2ResolvedNativeLabel { Value = name }
                }));
                var reply = (await Read(client, fixture.Limits, "objects.name.get"))["result"]!;
                Check(attempt < 2 ? (long?)reply["target"]?["index"] == 99 && (string?)reply["targetType"] == targetType &&
                    (long?)reply["requested"]?["index"] == 42 && (string?)reply["customName"]?["value"] == name :
                    (string?)reply["reason"] == "SCOPE_CHANGED" && reply["target"] == null,
                    "authenticated naming read keeps the actual street or vehicle target and drops late observations");
                await Program.MustComplete(fixture.ObjectNames.WhenIdle);
            }
        }

        private static async Task CheckPlacementAssetPort()
        {
            using var fixture = new Fixture(withPlacementAssets: true);
            using var client = await fixture.Connect("observer", fixture.ObserverToken);
            Program.Stage = "placement assets use the ordinary authenticated Read route";
            var scope = fixture.Context.Read();
            string generation = scope.Generation.ToString();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["group"] = new JObject { ["index"] = 18, ["version"] = 2 }, ["page"] = null
            };
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await Send(client, fixture.Limits, "assets-" + attempt, "assets.placement.list", query);
                PlacementAssetReadBroker.CaptureWork? work = null;
                await WaitUntil(() => fixture.PlacementAssets!.TryClaim(out work));
                if (attempt == 1) fixture.Context.EnterLoading();
                fixture.PlacementAssets!.Complete(work!, new PlacementAssetReadBroker.Sample(scope, new PlacementAssetsPageV4Page
                {
                    Kind = "page", Scope = new PlacementAssetsPageV4PageScope { InstanceId = scope.InstanceId, Generation = generation },
                    Group = new PlacementAssetsPageV4PageGroup { Index = 18, Version = 2 }, TotalSlots = 1,
                    Entries = new List<PlacementAssetsPageV4PageEntriesItem> {
                        new PlacementAssetsPageV4PageEntriesItem {
                            ItemKind = "road", Name = "测试道路", Locked = true, Ref = new() { Index = 62, Version = 4 }, DefaultNetworkCost = 3,
                            Content = new() { Source = "builtin", Prerequisites = new List<PlacementAssetsPageV4PageEntriesItemContentPrerequisitesItem> {
                                new() { Kind = "content", Ref = new() { Index = 63, Version = 2 }, DlcId = 7,
                                    RequiresAccount = false, Available = true }
                            } }
                        }
                    }
                }));
                var result = (await Read(client, fixture.Limits, "assets.placement.list"))["result"]!;
                Check(attempt == 0 ? (long?)result["group"]?["index"] == 18 &&
                    (string?)result["entries"]?[0]?["name"] == "测试道路" && (bool?)result["entries"]?[0]?["locked"] == true &&
                    (string?)result["entries"]?[0]?["content"]?["source"] == "builtin" &&
                    (long?)result["entries"]?[0]?["content"]?["prerequisites"]?[0]?["dlcId"] == 7 &&
                    (bool?)result["entries"]?[0]?["content"]?["prerequisites"]?[0]?["available"] == true :
                    (string?)result["reason"] == "SCOPE_CHANGED" && result["entries"] == null,
                    "a read grant retains native content separately from unlock status and discards an old generation");
                await Program.MustComplete(fixture.PlacementAssets.WhenIdle);
            }
        }

        private static async Task CheckBuildingPlacementPort()
        {
            using var fixture = new Fixture(withPlacementAssets: true);
            using var client = await fixture.Connect("observer", fixture.ObserverToken);
            Program.Stage = "building preflight keeps native asset identity, site and current Read scope";
            var scope = fixture.Context.Read();
            string generation = scope.Generation.ToString();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["asset"] = new JObject { ["index"] = 21, ["version"] = 2, ["nativeId"] = "BuildingPrefab/School" },
                ["point"] = new JObject { ["x"] = -1.5, ["z"] = 23 }
            };
            for (int attempt = 0; attempt < 3; attempt++)
            {
                await Send(client, fixture.Limits, "placement-" + attempt, "buildings.placement.preflight", query);
                BuildingPlacementReadBroker.CaptureWork? work = null;
                await WaitUntil(() => fixture.BuildingPlacement!.TryClaim(out work));
                if (attempt == 2) fixture.Context.EnterLoading();
                fixture.BuildingPlacement!.Complete(work!, new BuildingPlacementReadBroker.Sample(scope, new BuildingPlacementPreflightV2Observed
                {
                    Kind = "observed", Scope = new BuildingPlacementPreflightV2ObservedScope { InstanceId = scope.InstanceId, Generation = generation },
                    Asset = new BuildingPlacementPreflightV2ObservedAsset { Index = 21, Version = 2,
                        NativeId = attempt == 1 ? "BuildingPrefab/Other" : "BuildingPrefab/School" },
                    Point = new BuildingPlacementPreflightV2ObservedPoint { X = -1.5, Z = 23 },
                    Content = "noDeclaredPrerequisite", Uniqueness = "notPlaced", PlacementModes = new List<string> { "ground" },
                    Template = new BuildingPlacementPreflightV2ObservedTemplateResolved { Kind = "resolved", DistinctPrefabs = 4,
                        RootAttachments = 2, RootSubnets = 1, ContentPrerequisitePresent = true },
                    Tile = new BuildingPlacementPreflightV2ObservedTile { State = "unpurchased",
                        Ref = new BuildingPlacementPreflightV2ObservedTileRef { Index = 62, Version = 4 } },
                    Terrain = new BuildingPlacementPreflightV2ObservedTerrain { State = "sampled", Height = 43,
                        Normal = new BuildingPlacementPreflightV2ObservedTerrainNormal { Y = 1 } }
                }));
                var result = (await Read(client, fixture.Limits, "buildings.placement.preflight"))["result"]!;
                Check(attempt == 0 ? (string?)result["tile"]?["state"] == "unpurchased" && (double?)result["point"]?["x"] == -1.5 &&
                    result["waterDepth"]?.Type == JTokenType.Null && (int?)result["template"]?["rootAttachments"] == 2 :
                    (string?)result["reason"] == "SCOPE_CHANGED" && result["tile"] == null,
                    "read-only preflight keeps partial surface facts and rejects a mismatched asset or changed scope");
                await Program.MustComplete(fixture.BuildingPlacement.WhenIdle);
            }
        }

        private static async Task CheckBuildingDefinitionPort()
        {
            using var fixture = new Fixture(withPlacementAssets: true);
            using var client = await fixture.Connect("observer", fixture.ObserverToken);
            Program.Stage = "the ordinary definition port retains asset, heading and fresh native scope";
            var scope = fixture.Context.Read();
            string generation = scope.Generation.ToString();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["asset"] = new JObject { ["index"] = 21, ["version"] = 2, ["nativeId"] = "BuildingPrefab/School" },
                ["pose"] = new JObject { ["x"] = -1.5, ["z"] = 23, ["headingDegrees"] = 90 }
            };
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0) { query["includeRootValidation"] = true; query["includeAreaValidation"] = true; query["includeNetworkValidation"] = true; }
                await Send(client, fixture.Limits, "definition-" + attempt, "buildings.placement.definition.get", query);
                PlacementDefinitionReadBroker.CaptureWork? work = null;
                await WaitUntil(() => fixture.BuildingDefinition!.TryClaim(out work));
                Check(PlacementDefinitionReadBroker.IncludesRootValidation(work!.Query.Building!) == (attempt > 0),
                    "optional building root validation reaches the native-facing slot");
                Check(PlacementDefinitionReadBroker.IncludesAreaValidation(work.Query.Building!) == (attempt > 0),
                    "optional building area validation reaches the native-facing slot");
                Check(PlacementDefinitionReadBroker.IncludesNetworkValidation(work.Query.Building!) == (attempt > 0),
                    "optional building network validation reaches the native-facing slot");
                if (attempt == 2) fixture.Context.EnterLoading();
                fixture.BuildingDefinition!.Complete(work!, new PlacementDefinitionReadBroker.Sample(scope, new BuildingDefinitionResultV5Observed {
                    Kind = "observed", Scope = new BuildingDefinitionResultV5ObservedScope { InstanceId = scope.InstanceId, Generation = generation },
                    Asset = new BuildingDefinitionResultV5ObservedAsset { Index = 21, Version = 2, NativeId = "BuildingPrefab/School" },
                    Pose = new BuildingDefinitionResultV5ObservedPose { X = -1.5, Z = 23, HeadingDegrees = 90 },
                    Position = new List<double> { -1.5, 43, 23 }, Rotation = new List<double> { 0, 0.70710678, 0, 0.70710678 },
                    NetCourses = 1, AreaDefinitions = 1, AreaNodes = 5,
                    DefinitionBounds = new BuildingDefinitionResultV5ObservedDefinitionBounds {
                        Min = new List<double> { -4, 40, 20 }, Max = new List<double> { 2, 50, 30 }, RootBoundsIncluded = true
                    },
                    RootValidation = attempt == 0 ? default : new(new BuildingDefinitionResultV5ObservedRootValidationObserved {
                        Kind = "observed", InitialRootCost = 4600, Treasury = 86400,
                        Issues = new List<BuildingDefinitionResultV5ObservedRootValidationObservedIssuesItem> {
                            new() { Code = "OverlapExisting", Severity = "error",
                                Against = new(new BuildingDefinitionResultV5ObservedRootValidationObservedIssuesItemAgainst { Index = 15, Version = 1 }) }
                        }
                    }),
                    AreaValidation = attempt == 0 ? default : new(new BuildingDefinitionResultV5ObservedAreaValidationObserved {
                        Kind = "observed", AreasChecked = 1, TrianglesChecked = 2,
                        Issues = new List<BuildingDefinitionResultV5ObservedAreaValidationObservedIssuesItem> {
                            new() { Area = 0, Code = "OverlapExisting", Severity = "warning", Role = "existingAreaAgainstBuilding",
                                ExistingEntity = new(new BuildingDefinitionResultV5ObservedAreaValidationObservedIssuesItemExistingEntity { Index = 18, Version = 3 }) }
                        }
                    }),
                    NetworkValidation = attempt == 0 ? default : new(new BuildingDefinitionResultV5ObservedNetworkValidationObserved {
                        Kind = "observed", CoursesObserved = 1, NodesObserved = 2, SegmentsChecked = 1,
                        Issues = new List<BuildingDefinitionResultV5ObservedNetworkValidationObservedIssuesItem> {
                            new() { Segment = 0, Code = "OverlapExisting", Severity = "error", Position = new List<double> { -1.5, 43, 23 },
                                Against = new(new BuildingDefinitionResultV5ObservedNetworkValidationObservedIssuesItemAgainstExisting {
                                    Kind = "existing", Index = 23, Version = 9 }) }
                        }
                    })
                }));
                var result = (await Read(client, fixture.Limits, "buildings.placement.definition.get"))["result"]!;
                Check(attempt switch {
                    0 => (int?)result["pose"]?["headingDegrees"] == 90 && (int?)result["netCourses"] == 1 &&
                        (int?)result["areaNodes"] == 5 && (bool?)result["definitionBounds"]?["rootBoundsIncluded"] == true &&
                        result["rootValidation"] == null && result["areaValidation"] == null && result["networkValidation"] == null,
                    1 => (int?)result["rootValidation"]?["initialRootCost"] == 4600 &&
                        (int?)result["rootValidation"]?["issues"]?[0]?["against"]?["index"] == 15 &&
                        (int?)result["areaValidation"]?["trianglesChecked"] == 2 &&
                        (int?)result["areaValidation"]?["issues"]?[0]?["existingEntity"]?["index"] == 18 &&
                        (int?)result["networkValidation"]?["segmentsChecked"] == 1 &&
                        (int?)result["networkValidation"]?["issues"]?[0]?["against"]?["version"] == 9,
                    _ => (string?)result["reason"] == "SCOPE_CHANGED" && result["position"] == null &&
                        result["rootValidation"] == null && result["areaValidation"] == null && result["networkValidation"] == null,
                },
                    "read-only definition returns one pose and drops the prior loading generation");
                await Program.MustComplete(fixture.BuildingDefinition.WhenIdle);
            }
        }

        private static async Task CheckBuildingRelocationPort()
        {
            using var fixture = new Fixture(withPlacementAssets: true);
            using var client = await fixture.Connect("observer", fixture.ObserverToken);
            Program.Stage = "relocation definition binds a read-only result to the original building and generation";
            const string capability = "buildings.relocation.definition.get";
            var scope = fixture.Context.Read();
            string generation = scope.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var request = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["building"] = new JObject { ["index"] = 21, ["version"] = 2 },
                ["pose"] = new JObject { ["x"] = 4, ["z"] = 8, ["headingDegrees"] = 180 }
            };
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt != 0) request["includeRootValidation"] = true;
                await Send(client, fixture.Limits, "relocation-" + attempt, capability, request);
                PlacementDefinitionReadBroker.CaptureWork? work = null;
                await WaitUntil(() => fixture.BuildingDefinition!.TryClaim(out work));
                Check(work!.Query.Relocation is { Building: { Index: 21, Version: 2 } } query &&
                    PlacementDefinitionReadBroker.IncludesRootValidation(query) == (attempt != 0) &&
                    work.Query.Building == null && work.Query.Road == null && work.Query.MatchesScope(scope),
                    "relocation occupies the ordinary definition slot with its own exact original building");
                if (attempt == 3) fixture.Context.EnterLoading();
                fixture.BuildingDefinition!.Complete(work, new PlacementDefinitionReadBroker.Sample(scope, new BuildingRelocationDefinitionV2Observed {
                    Kind = "observed",
                    Scope = new BuildingRelocationDefinitionV2ObservedScope { InstanceId = scope.InstanceId, Generation = generation },
                    Building = new BuildingRelocationDefinitionV2ObservedBuilding { Index = 21, Version = attempt == 2 ? 3 : 2 },
                    Pose = new BuildingRelocationDefinitionV2ObservedPose { X = 4, Z = 8, HeadingDegrees = 180 },
                    From = new BuildingRelocationDefinitionV2ObservedFrom { Position = new List<double> { 4, 12, 8 }, Rotation = new List<double> { 0, 0, 0, 1 } },
                    To = new BuildingRelocationDefinitionV2ObservedTo { Position = new List<double> { 4, 14, 8 }, Rotation = new List<double> { 0, 1, 0, 0 } },
                    RootValidation = attempt == 0 ? default : new(new BuildingDefinitionResultV5ObservedRootValidationObserved {
                        Kind = "observed", InitialRootCost = 0, Treasury = 7500,
                        Issues = new List<BuildingDefinitionResultV5ObservedRootValidationObservedIssuesItem> {
                            new() { Code = "OverlapExisting", Severity = "error",
                                Against = new(new BuildingDefinitionResultV5ObservedRootValidationObservedIssuesItemAgainst { Index = 32, Version = 1 }) }
                        }
                    })
                }));
                var result = (await Read(client, fixture.Limits, capability))["result"]!;
                Check(attempt switch {
                    0 => (int?)result["from"]?["position"]?[1] == 12 && (int?)result["to"]?["position"]?[1] == 14 && result["rootValidation"] == null,
                    1 => (int?)result["rootValidation"]?["initialRootCost"] == 0 &&
                        (int?)result["rootValidation"]?["issues"]?[0]?["against"]?["index"] == 32,
                    _ => (string?)result["reason"] == "SCOPE_CHANGED" && result["to"] == null
                }, "pipe returns requested geometry or native fee and issue facts for the exact original and loading generation");
                await Program.MustComplete(fixture.BuildingDefinition.WhenIdle);
            }
        }

        private static async Task CheckBuildingUpgradeDefinitionPort()
        {
            using var fixture = new Fixture(withPlacementAssets: true);
            using var client = await fixture.Connect("observer", fixture.ObserverToken);
            using var other = await fixture.Connect("observer", fixture.ObserverToken);
            const string capability = "buildings.upgrades.definition.get";
            var scope = fixture.Context.Read();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString() },
                ["building"] = new JObject { ["index"] = 21, ["version"] = 2 },
                ["upgrade"] = new JObject { ["index"] = 52, ["version"] = 4, ["nativeId"] = "upgrade:fixed" },
                ["slot"] = 7
            };
            for (int attempt = 0; attempt < 28; attempt++)
            {
                bool bare = attempt is 10 or 11 or 12;
                bool prepareAreas = attempt is 13 or 14 or 17 or 18;
                bool prepareRoads = attempt is 15 or 16 or 17 or 18;
                bool application = bare || prepareAreas || prepareRoads;
                bool includeCost = attempt is 1 or 2;
                bool includeObjectSite = attempt is 1 or 2 or 25 or 26 || application;
                bool includeArea = attempt is 1 or 4 or 5 || prepareAreas;
                bool includeNetwork = attempt is 1 or 6 or 7 or >= 19 and <= 26 || prepareRoads;
                bool includeQuote = attempt is 1 or 8 or 9 or 21 or 25 or 26 || application;
                query["includeCost"] = includeCost;
                query["includeObjectSite"] = includeObjectSite;
                query["includeAreaValidation"] = includeArea;
                query["includeNetworkValidation"] = includeNetwork;
                query["includeQuote"] = includeQuote;
                await Send(client, fixture.Limits, "fixed-upgrade-" + attempt, capability, query);
                PlacementDefinitionReadBroker.CaptureWork? work = null;
                await WaitUntil(() => fixture.BuildingDefinition!.TryClaim(out work));
                Check(work!.Query.Upgrade is { Building: { Index: 21, Version: 2 }, Upgrade: { Index: 52, Version: 4 }, Slot: 7 } candidate &&
                    work.Query.MatchesScope(scope) && PlacementDefinitionReadBroker.IncludesCost(candidate) == includeCost &&
                    PlacementDefinitionReadBroker.IncludesObjectSite(candidate) == includeObjectSite &&
                    PlacementDefinitionReadBroker.IncludesAreaValidation(candidate) == includeArea &&
                    PlacementDefinitionReadBroker.IncludesNetworkValidation(candidate) == includeNetwork &&
                    PlacementDefinitionReadBroker.IncludesQuote(candidate) == includeQuote,
                    "the same queue preserves the exact fixed upgrade and its requested coverage");
                if (attempt == 1)
                {
                    var withoutAreas = (JObject)query.DeepClone();
                    withoutAreas["includeAreaValidation"] = false;
                    await Send(other, fixture.Limits, "fixed-upgrade-without-areas", capability, withoutAreas);
                    Check((string?)(await Read(other, fixture.Limits, capability))["result"]?["reason"] == "BUSY",
                        "a request without area validation cannot share an area capture");
                    var withoutNetwork = (JObject)query.DeepClone();
                    withoutNetwork["includeNetworkValidation"] = false;
                    await Send(other, fixture.Limits, "fixed-upgrade-without-network", capability, withoutNetwork);
                    Check((string?)(await Read(other, fixture.Limits, capability))["result"]?["reason"] == "BUSY",
                        "a request without network validation cannot share a network capture");
                    var withoutQuote = (JObject)query.DeepClone();
                    withoutQuote["includeQuote"] = false;
                    await Send(other, fixture.Limits, "fixed-upgrade-without-quote", capability, withoutQuote);
                    Check((string?)(await Read(other, fixture.Limits, capability))["result"]?["reason"] == "BUSY",
                        "a request without a quote cannot share the quote capture");
                }
                var result = (JObject)query.DeepClone();
                result.Remove("includeCost");
                result.Remove("includeObjectSite");
                result.Remove("includeAreaValidation");
                result.Remove("includeNetworkValidation");
                result.Remove("includeQuote");
                result["kind"] = "observed";
                result["position"] = new JArray(10d, 20d, 30d);
                result["rotation"] = new JArray(0d, 0d, 0d, 1d);
                result["existingUpgrades"] = 1;
                result["newNetworkCourses"] = !application || prepareRoads ? 2 : 0;
                result["newAreas"] = !application || prepareAreas ? 1 : 0;
                if (includeCost) result["nativeCost"] = new JObject {
                    ["kind"] = "observed", ["initialObjectCost"] = 0, ["simulationFrame"] = 30
                };
                if (attempt == 1) result["objectSite"] = new JObject {
                    ["kind"] = "observed", ["issues"] = new JArray(new JObject {
                        ["code"] = "OverlapExisting", ["severity"] = "error", ["against"] = query["building"]!.DeepClone()
                    })
                };
                if (attempt is 1 or 5) result["areaValidation"] = new JObject {
                    ["kind"] = "observed", ["areasChecked"] = attempt == 1 ? 1 : 2, ["trianglesChecked"] = 2,
                    ["issues"] = new JArray()
                };
                if (attempt is 1 or 7) result["networkValidation"] = new JObject {
                    ["kind"] = "observed", ["coursesObserved"] = attempt == 1 ? 2 : 3,
                    ["nodesObserved"] = 3, ["segmentsChecked"] = 2, ["issues"] = new JArray(new JObject {
                        ["segment"] = 0, ["code"] = "OverlapExisting", ["severity"] = "error", ["position"] = new JArray(10d, 20d, 30d),
                        ["against"] = new JObject { ["kind"] = "existing", ["index"] = 21, ["version"] = 2 }
                    })
                };
                if (attempt is 1 or 8) result["constructionQuote"] = new JObject {
                    ["kind"] = "observed", ["objectCost"] = 0, ["areaCost"] = 0, ["networkCost"] = 12,
                    ["totalCost"] = attempt == 1 ? 12 : 11, ["treasury"] = 12, ["covered"] = true, ["simulationFrame"] = 30
                };
                if (application)
                {
                    var issues = new JArray();
                    if (attempt is 11 or 12) issues.Add(new JObject {
                        ["code"] = "OverlapExisting", ["severity"] = "error", ["against"] = query["building"]!.DeepClone()
                    });
                    result["objectSite"] = new JObject { ["kind"] = "observed", ["issues"] = issues };
                    int areaCost = attempt == 14 ? 2 : 0;
                    int networkCost = prepareRoads ? 8 : 0;
                    result["constructionQuote"] = new JObject {
                        ["kind"] = "observed", ["objectCost"] = 12 - areaCost - networkCost,
                        ["areaCost"] = areaCost, ["networkCost"] = networkCost,
                        ["totalCost"] = 12, ["treasury"] = 12, ["covered"] = true, ["simulationFrame"] = 30
                    };
                    if (prepareAreas) result["areaValidation"] = new JObject {
                        ["kind"] = "observed", ["areasChecked"] = 1, ["trianglesChecked"] = 2, ["issues"] = new JArray()
                    };
                    if (prepareRoads) result["networkValidation"] = new JObject {
                        ["kind"] = "observed", ["coursesObserved"] = 2, ["nodesObserved"] = 3, ["segmentsChecked"] = 2,
                        ["issues"] = attempt is 16 or 18 ? new JArray(new JObject {
                            ["segment"] = 0, ["code"] = attempt == 18 ? "OverlapProposedArea" : "OverlapExisting",
                            ["severity"] = "error", ["position"] = new JArray(10d, 20d, 30d)
                        }) : new JArray()
                    };
                    result["objectApplication"] = attempt == 12 ? "site-blocked" : "prepared";
                }
                if (attempt == 3) result["slot"] = 8;
                if (attempt is >= 19 and <= 26) result["networkValidation"] = new JObject {
                    ["kind"] = "existingConnections", ["coursesObserved"] = attempt == 20 ? 1 : 2,
                    ["connections"] = new JArray(ConnectionPoint(51, null), ConnectionPoint(52, true), ConnectionPoint(53, false)),
                    ["jointValidation"] = new JObject {
                        ["kind"] = "observed", ["newSegmentsChecked"] = 2, ["existingRoadsChecked"] = 3, ["proposedAreasIncluded"] = false,
                        ["issues"] = new JArray(new JObject {
                            ["source"] = new JObject { ["kind"] = "existing", ["index"] = 52, ["version"] = 3 },
                            ["against"] = new JObject { ["kind"] = "candidate", ["part"] = attempt == 22 ? 2 : 1 },
                            ["code"] = "OverlapExisting", ["severity"] = "error", ["position"] = new JArray(10d, 20d, 30d)
                        })
                    }
                };
                if (attempt is >= 23 and <= 26)
                {
                    var joint = (JObject)result["networkValidation"]!["jointValidation"]!;
                    joint["issues"] = new JArray();
                    joint["laneValidation"] = new JObject {
                        ["kind"] = "observed", ["retainedOriginalLanes"] = 8,
                        ["connections"] = new JArray(new JObject {
                            ["road"] = new JObject { ["index"] = 52, ["version"] = 3 }, ["roadLane"] = 6, ["attachedLane"] = 2,
                            ["direction"] = "outOfRoad", ["uses"] = new JArray("pedestrian"),
                            ["endpoint"] = new JObject {
                                ["kind"] = "candidate", ["part"] = attempt == 24 ? 2 : 1, ["atEnd"] = true
                            }
                        })
                    };
                }
                if (attempt == 21) result["constructionQuote"] = new JObject {
                    ["kind"] = "observed", ["objectCost"] = 12, ["areaCost"] = 0, ["networkCost"] = 0, ["totalCost"] = 12,
                    ["treasury"] = 12, ["covered"] = true, ["simulationFrame"] = 30
                };
                if (attempt is 25 or 26)
                {
                    result["objectSite"] = new JObject { ["kind"] = "observed", ["issues"] = new JArray() };
                    result["networkValidation"]!["jointValidation"]!["proposedAreasIncluded"] = true;
                    result["constructionQuote"] = new JObject {
                        ["kind"] = "observed", ["objectCost"] = 12, ["areaCost"] = 0, ["networkCost"] = -15, ["totalCost"] = -3,
                        ["treasury"] = 0, ["covered"] = true, ["simulationFrame"] = 30,
                        ["linkedNetwork"] = new JObject {
                            ["newSegmentsCost"] = 4,
                            ["existingRoads"] = new JArray(ExistingRoadAmount(51, attempt == 25 ? -23 : -22),
                                ExistingRoadAmount(52, 4), ExistingRoadAmount(53, 0))
                        }
                    };
                }
                if (attempt == 27) fixture.Context.EnterLoading();
                fixture.BuildingDefinition!.Complete(work, new PlacementDefinitionReadBroker.Sample(scope,
                    ContractCodec.DecodeBuildingUpgradeDefinitionResultV13(result)));
                var actual = (await Read(client, fixture.Limits, capability))["result"]!;
                await Program.MustComplete(fixture.BuildingDefinition.WhenIdle);
                Check(attempt is 0 or 1 or 10 or 12 or 13 or 15 or 17 or 19 or 23 or 25 ? JToken.DeepEquals(result, actual) : (string?)actual["reason"] == "SCOPE_CHANGED",
                    $"the Read pipe enforces the exact upgrade target and complete requested coverage in case {attempt}");
            }

            JObject ExistingRoadAmount(int road, int amount) => new() {
                ["road"] = new JObject { ["index"] = road, ["version"] = 3 }, ["amount"] = amount
            };

            JObject ConnectionPoint(int road, bool? retained)
            {
                var connection = new JObject {
                    ["road"] = new JObject { ["index"] = road, ["version"] = 3 },
                    ["curvePosition"] = 0.25d, ["roadPosition"] = new JArray(10d, 20d, 30d),
                    ["attachedNodePosition"] = new JArray(10d, 20d, 35d)
                };
                if (retained.HasValue) connection["nativeReferenceRetained"] = retained.Value;
                return connection;
            }
        }

        private static async Task CheckRoadDefinitionPort()
        {
            using var fixture = new Fixture(withPlacementAssets: true);
            using var client = await fixture.Connect("observer", fixture.ObserverToken);
            Program.Stage = "ground road definition uses the standard read port and preserves the native curve";
            const string capability = "network.road.definition.get";
            var scope = fixture.Context.Read();
            string generation = scope.Generation.ToString();
            var query = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["asset"] = new JObject { ["index"] = 31, ["version"] = 2, ["nativeId"] = "RoadPrefab/TwoLane" },
                ["start"] = new JObject { ["kind"] = "ground", ["x"] = 4, ["z"] = 18 },
                ["end"] = new JObject { ["kind"] = "ground", ["x"] = 76, ["z"] = 18 }
            };
            await Send(client, fixture.Limits, "road-definition", capability, query);
            PlacementDefinitionReadBroker.CaptureWork? work = null;
            await WaitUntil(() => fixture.BuildingDefinition!.TryClaim(out work));
            Check(work!.Query.Building == null && PlacementDefinitionReadBroker.RoadEndpoints(work.Query.Road!).End.X == 76,
                "road request reaches the shared native definition slot");
            var observed = new RoadDefinitionResultV17Observed {
                Kind = "observed", Scope = new() { InstanceId = scope.InstanceId, Generation = generation },
                Asset = new() { Index = 31, Version = 2, NativeId = "RoadPrefab/TwoLane" },
                Length = 72.4,
                Curve = new() { new() { 4, 32, 18 }, new() { 28, 37, 18 }, new() { 52, 39, 18 }, new() { 76, 40, 18 } },
            };
            fixture.BuildingDefinition!.Complete(work, new PlacementDefinitionReadBroker.Sample(scope, observed));
            var result = (await Read(client, fixture.Limits, capability))["result"]!;
            Check((string?)result["kind"] == "observed" && (double?)result["curve"]?[1]?[1] == 37,
                "ordinary read returns the observed vertical control point");
            await Program.MustComplete(fixture.BuildingDefinition.WhenIdle);

            var ground = (JObject)query["start"]!;
            ground["elevationOffset"] = 12.5;
            Program.Stage = "road definition relative elevation";
            await Send(client, fixture.Limits, "road-elevation", capability, query);
            await WaitUntil(() => fixture.BuildingDefinition.TryClaim(out work));
            Check(PlacementDefinitionReadBroker.RoadEndpoints(work!.Query.Road!).Start.ElevationOffset == 12.5f,
                "the elevation offset reaches the native-facing reader");
            observed.StartElevationOffset = 12.5;
            observed.Curve[0][1] = 44.5;
            fixture.BuildingDefinition.Complete(work, new PlacementDefinitionReadBroker.Sample(scope, observed));
            result = (await Read(client, fixture.Limits, capability))["result"]!;
            Check((double?)result["startElevationOffset"] == 12.5 && (double?)result["curve"]?[0]?[1] == 44.5,
                "the road result binds relative elevation and world height");
            await Program.MustComplete(fixture.BuildingDefinition.WhenIdle);
            observed.StartElevationOffset = 0;
            observed.Curve[0][1] = 32;

            query["includeEdgeValidation"] = true;
            query["includeLanes"] = true;
            query["includeCost"] = true;
            query["start"] = new JObject { ["kind"] = "node", ["index"] = 53, ["version"] = 4 };
            Program.Stage = "road definition split with cost, collision and lane facts";
            await Send(client, fixture.Limits, "road-split", capability, query);
            await WaitUntil(() => fixture.BuildingDefinition.TryClaim(out work));
            Check(PlacementDefinitionReadBroker.IncludesEdgeValidation(work!.Query.Road!) && PlacementDefinitionReadBroker.IncludesGeometry(work.Query.Road!) &&
                PlacementDefinitionReadBroker.IncludesLanes(work.Query.Road!) &&
                PlacementDefinitionReadBroker.IncludesCost(work.Query.Road!) &&
                PlacementDefinitionReadBroker.IncludesComposition(work.Query.Road!) &&
                PlacementDefinitionReadBroker.IncludesEdges(work.Query.Road!) &&
                PlacementDefinitionReadBroker.IncludesNodes(work.Query.Road!) && PlacementDefinitionReadBroker.IncludesSplit(work.Query.Road!) &&
                PlacementDefinitionReadBroker.RoadEndpoints(work.Query.Road!).Start is { Index: 53, Version: 4, IsEdge: false },
                "the explicit split request and exact node reach the native-facing reader");
            observed.StartAttachment = new() { Index = 53, Version = 4 };
            var geometry = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObserved {
                Kind = "observed", Parts = new() { new() { Min = new() { 0, 29, 10 }, Max = new() { 82, 42, 26 } } },
            };
            var edgeIssue = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItem {
                Source = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemSourceCandidate {
                    Kind = "candidate", Part = 0,
                }, Code = "OverlapExisting", Severity = "error", Position = new() { 12, 31, 18 },
                Against = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemAgainstExisting {
                    Kind = "existing", Index = 88, Version = 4,
                },
            };
            geometry.EdgeValidation = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObserved {
                Kind = "observed", Issues = new() { edgeIssue },
            };
            var lane = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewObservedPartsItemLanesItem {
                Curve = observed.Curve, Length = 72.4, EdgeSpan = new() { 1, 0 }, Uses = new() { "road" },
                TwoWay = false, PublicOnly = true,
            };
            geometry.LanePreview = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewObserved {
                Kind = "observed", Parts = new() { new() { Lanes = new() { lane } } },
            };
            var price = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedRoadBodyCostObserved {
                Kind = "observed", Parts = new() { 540 }, Subtotal = 540,
            };
            var quote = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedConstructionQuoteObserved {
                Kind = "observed", NetAmount = 495, Treasury = 490, Covered = false, SimulationFrame = 90,
                Related = new() { new() { Amount = -45, Edge = new() { Index = 84, Version = 1 } } },
            };
            var composition = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObserved {
                Kind = "observed", Parts = new() { new() { EdgeWidth = 16, StartWidth = 18, EndWidth = 20 } }, Geometry = geometry, RoadBodyCost = price,
                ConstructionQuote = quote,
            };
            var edges = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObserved {
                Kind = "observed", Parts = new() { new() { StartNode = 0, EndNode = 1, Curve = observed.Curve, Length = 72.4 } },
                Related = new() { new() { Index = 84, Version = 1 } }, Composition = composition,
            };
            observed.Split = new RoadDefinitionResultV17ObservedSplitObserved {
                Kind = "observed",
                Segments = new() { new() { Curve = observed.Curve, Length = 72.4 } },
                Nodes = new RoadDefinitionResultV17ObservedSplitObservedNodesObserved {
                    Kind = "observed", Points = new() {
                        new() { Position = observed.Curve[0], Original = new() { Index = 53, Version = 4 } },
                        new() { Position = observed.Curve[3] },
                    }, Related = new() { new() { Index = 81, Version = 3 } },
                    Edges = edges,
                },
            };
            fixture.BuildingDefinition.Complete(work, new PlacementDefinitionReadBroker.Sample(scope, observed));
            result = (await Read(client, fixture.Limits, capability))["result"]!;
            var splitResult = result["split"];
            Check((string?)splitResult?["kind"] == "observed" && (double?)splitResult?["segments"]?[0]?["length"] == 72.4 &&
                (int?)result["startAttachment"]?["version"] == 4, "the authenticated pipe preserves the anchored split");
            var nodeResult = splitResult?["nodes"];
            var edgeResult = nodeResult?["edges"];
            var firstPoint = nodeResult?["points"]?[0];
            Check((int?)firstPoint?["original"]?["index"] == 53 && (int?)nodeResult?["related"]?[0]?["index"] == 81 &&
                (int?)edgeResult?["parts"]?[0]?["endNode"] == 1 && (int?)edgeResult?["related"]?[0]?["index"] == 84,
                "the authenticated pipe preserves the generated node and edge references");
            var compositionResult = edgeResult?["composition"];
            var geometryResult = compositionResult?["geometry"];
            Check((int?)compositionResult?["parts"]?[0]?["endWidth"] == 20 &&
                (int?)geometryResult?["parts"]?[0]?["max"]?[1] == 42 &&
                (int?)compositionResult?["roadBodyCost"]?["subtotal"] == 540,
                "the authenticated pipe keeps the candidate width, bounds and road body cost");
            var quoteResult = compositionResult?["constructionQuote"];
            Check((int?)quoteResult?["netAmount"] == 495 && (bool?)quoteResult?["covered"] == false &&
                (int?)quoteResult?["related"]?[0]?["amount"] == -45, "the authenticated pipe preserves signed road adjustments and coverage");
            var issue = geometryResult?["edgeValidation"]?["issues"]?[0];
            Check((string?)issue?["code"] == "OverlapExisting" && (int?)issue?["against"]?["index"] == 88,
                "the authenticated pipe identifies the native edge diagnostic and affected object");
            var laneGroup = geometryResult?["lanePreview"]?["parts"]?[0];
            var laneResult = laneGroup?["lanes"]?[0];
            Check((double?)laneResult?["edgeSpan"]?[0] == 1 && (bool?)laneResult?["publicOnly"] == true,
                "the authenticated pipe preserves candidate lane restrictions and reverse geometry order");
            await Program.MustComplete(fixture.BuildingDefinition.WhenIdle);
            query.Remove("includeEdgeValidation");
            query.Remove("includeLanes");
            query.Remove("includeCost");
            observed.Split = null;

            query["end"] = new JObject { ["kind"] = "edge", ["index"] = 87, ["version"] = 2, ["curvePosition"] = 0.42 };
            query["tangentIntersection"] = new JObject { ["x"] = 28, ["z"] = 44 };
            observed.TangentIntersection = new() { X = 28, Z = 44 };
            observed.Length = 230;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Program.Stage = "road definition exact node attachment " + attempt;
                await Send(client, fixture.Limits, "road-node-" + attempt, capability, query);
                await WaitUntil(() => fixture.BuildingDefinition.TryClaim(out work));
                var (start, end) = PlacementDefinitionReadBroker.RoadEndpoints(work!.Query.Road!);
                Check(start is { Index: 53, Version: 4, IsEdge: false } &&
                    end is { Index: 87, Version: 2, CurvePosition: 0.42 }, "the exact node, edge and parameter reach the shared read owner");
                observed.EndAttachment = new() { Index = 87, Version = 2, CurvePosition = attempt == 0 ? (double)(float)0.42 : 0.5 };
                fixture.BuildingDefinition.Complete(work, new PlacementDefinitionReadBroker.Sample(scope, observed));
                result = (await Read(client, fixture.Limits, capability))["result"]!;
                Check(attempt == 0 ? (int?)result["endAttachment"]?["index"] == 87 && (int?)result["length"] == 230 :
                    (string?)result["reason"] == "SCOPE_CHANGED" && result["endAttachment"] == null,
                    "returns the captured attachment and a long candidate, and refuses a changed split parameter");
                await Program.MustComplete(fixture.BuildingDefinition.WhenIdle);
            }
            query["includeNodes"] = true;
            Program.Stage = "road definition mid-edge node";
            await Send(client, fixture.Limits, "road-mid-edge-node", capability, query);
            await WaitUntil(() => fixture.BuildingDefinition.TryClaim(out work));
            observed.EndAttachment = new() { Index = 87, Version = 2, CurvePosition = (float)0.42 };
            observed.Split = new RoadDefinitionResultV17ObservedSplitObserved {
                Kind = "observed", Segments = new() { new() { Length = observed.Length, Curve = observed.Curve } },
                Nodes = new RoadDefinitionResultV17ObservedSplitObservedNodesObserved {
                    Kind = "observed", Related = new(),
                    Points = new() { new() { Position = observed.Curve[0], Original = new() { Index = 53, Version = 4 } },
                        new() { Position = observed.Curve[3] } },
                },
            };
            fixture.BuildingDefinition.Complete(work!, new PlacementDefinitionReadBroker.Sample(scope, observed));
            result = (await Read(client, fixture.Limits, capability))["result"]!;
            var midEdgeNode = result["split"]?["nodes"]?["points"]?[1];
            Check((double?)result["endAttachment"]?["curvePosition"] == (float)0.42 &&
                (int?)midEdgeNode?["position"]?[0] == 76 && midEdgeNode?["original"]?.Type == JTokenType.Null,
                "a new node on an exact old edge keeps its anchor and does not borrow an old node identity");
            await Program.MustComplete(fixture.BuildingDefinition.WhenIdle);

            query["includeEdges"] = true;
            Program.Stage = "road definition mid-edge replacements";
            await Send(client, fixture.Limits, "road-mid-edge-replacements", capability, query);
            await WaitUntil(() => fixture.BuildingDefinition.TryClaim(out work));
            var split = (RoadDefinitionResultV17ObservedSplitObserved)observed.Split;
            var nodes = (RoadDefinitionResultV17ObservedSplitObservedNodesObserved)split.Nodes!;
            nodes.Edges = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObserved {
                Kind = "observed",
                Parts = new() { new() { StartNode = 0, EndNode = 1, Length = observed.Length, Curve = observed.Curve } },
                Related = new() { new() { Index = 87, Version = 2 } },
                Replacements = new(new() {
                    new() { Original = new() { Index = 87, Version = 2 }, Pieces = new() {
                        new() { Length = 30, Curve = new() { new() { 76, 33, -10 }, new() { 76, 35, 0 },
                            new() { 76, 38, 9 }, observed.Curve[3] } },
                        new() { Length = 30, Curve = new() { observed.Curve[3], new() { 76, 40, 28 },
                            new() { 76, 40, 38 }, new() { 76, 40, 48 } } },
                    } },
                }),
            };
            fixture.BuildingDefinition.Complete(work!, new PlacementDefinitionReadBroker.Sample(scope, observed));
            result = (await Read(client, fixture.Limits, capability))["result"]!;
            var edgesResult = result["split"]?["nodes"]?["edges"];
            var oldParts = edgesResult?["replacements"]?[0];
            var lastPiece = oldParts?["pieces"]?[1];
            Check((int?)oldParts?["original"]?["version"] == 2 && oldParts?["pieces"]?.Count() == 2 &&
                (int?)lastPiece?["curve"]?[0]?[2] == 18,
                "the two replacement curves are returned against the original edge in native direction");
            await Program.MustComplete(fixture.BuildingDefinition.WhenIdle);

            query["includeCost"] = true;
            query["includeEdgeValidation"] = true;
            query["includeLanes"] = true;
            Program.Stage = "road definition mid-edge replacement composition";
            await Send(client, fixture.Limits, "road-mid-edge-composition", capability, query);
            await WaitUntil(() => fixture.BuildingDefinition.TryClaim(out work));
            var splitEdges = (RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObserved)nodes.Edges;
            var splitIssue = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItem {
                Code = "OverlapExisting", Severity = "error", Position = observed.Curve[3],
                Source = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemSourceReplacement {
                    Kind = "replacement", Original = new() { Index = 87, Version = 2 }, Piece = 1,
                }, Against = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObservedIssuesItemAgainstCandidate {
                    Kind = "candidate", Part = 0,
                },
            };
            splitEdges.Composition = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObserved {
                Kind = "observed", Parts = new() { new() { EdgeWidth = 16, StartWidth = 16, EndWidth = 20 } },
                RoadBodyCost = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedRoadBodyCostObserved {
                    Kind = "observed", Parts = new() { 500 }, Subtotal = 500,
                },
                ConstructionQuote = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedConstructionQuoteObserved {
                    Kind = "observed", Treasury = 400, NetAmount = 500, Covered = false, SimulationFrame = 42,
                    Related = new() { new() { Edge = new() { Index = 87, Version = 2 }, Amount = 0 } },
                },
                Geometry = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObserved {
                    Kind = "observed", Parts = new() { new() { Min = new() { 0, 28, 10 }, Max = new() { 82, 43, 30 } } },
                    EdgeValidation = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedEdgeValidationObserved {
                        Kind = "observed", Issues = new() { splitIssue },
                    },
                    LanePreview = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewObserved {
                        Kind = "observed", Parts = new() {
                            new() { Lanes = new() },
                            new() { Lanes = new(), Replacement = new(new() { Original = new() { Index = 87, Version = 2 }, Piece = 0 }) },
                            new() { Lanes = new(), Replacement = new(new() { Original = new() { Index = 87, Version = 2 }, Piece = 1 }) },
                        },
                    },
                },
            };
            fixture.BuildingDefinition.Complete(work!, new PlacementDefinitionReadBroker.Sample(scope, observed));
            result = (await Read(client, fixture.Limits, capability))["result"]!;
            edgesResult = result["split"]?["nodes"]?["edges"];
            var splitComposition = edgesResult?["composition"];
            var splitGeometry = splitComposition?["geometry"];
            var reportedIssue = splitGeometry?["edgeValidation"]?["issues"]?[0];
            var reportedLaneParts = splitGeometry?["lanePreview"]?["parts"];
            var firstReplacement = reportedLaneParts?[1]?["replacement"];
            var secondReplacement = reportedLaneParts?[2]?["replacement"];
            Check((double?)splitComposition?["parts"]?[0]?["endWidth"] == 20 &&
                (int?)splitComposition?["constructionQuote"]?["related"]?[0]?["amount"] == 0 &&
                (int?)reportedIssue?["source"]?["piece"] == 1 && (int?)reportedIssue?["against"]?["part"] == 0 &&
                (int?)firstReplacement?["piece"] == 0 && (int?)secondReplacement?["original"]?["index"] == 87,
                "the authenticated pipe keeps the quote and binds collision and lane output to exact split pieces");
            await Program.MustComplete(fixture.BuildingDefinition.WhenIdle);

            query.Remove("includeCost");
            query.Remove("includeLanes");
            query.Remove("includeEdgeValidation");
            query["includeCandidateVersion"] = true;
            var candidateComposition = (RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObserved)splitEdges.Composition;
            var quoteFacts = (RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedConstructionQuoteObserved)
                candidateComposition.ConstructionQuote!;
            var geometryFacts = (RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObserved)candidateComposition.Geometry!;
            var laneFacts = (RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewObserved)
                geometryFacts.LanePreview!;
            var pathLanes = laneFacts.Parts[0];
            var firstPieceLanes = laneFacts.Parts[1];
            var secondPieceLanes = laneFacts.Parts[2];
            var originalReplacements = splitEdges.Replacements;
            string? version = null;
            for (int trial = 0; trial < 9; trial++)
            {
                Program.Stage = "road candidate version trial " + trial;
                if (trial == 1)
                {
                    quoteFacts.SimulationFrame++;
                    quoteFacts.Treasury = 501;
                    quoteFacts.Covered = true;
                    (laneFacts.Parts[1], laneFacts.Parts[2]) = (laneFacts.Parts[2], laneFacts.Parts[1]);
                }
                if (trial == 2) candidateComposition.Parts[0].EndWidth += 2;
                if (trial == 3) laneFacts.Parts.RemoveAt(2);
                if (trial == 4)
                {
                    laneFacts.Parts.Add(firstPieceLanes);
                    splitIssue.Severity = "warning";
                }
                if (trial == 5)
                    laneFacts.Parts[1] = firstPieceLanes;
                if (trial == 6)
                {
                    laneFacts.Parts[1] = secondPieceLanes;
                    secondPieceLanes.Replacement.Value.Original.Version++;
                }
                if (trial == 7)
                {
                    secondPieceLanes.Replacement.Value.Original.Version--;
                    splitEdges.Replacements = default;
                    laneFacts.Parts = new() { pathLanes };
                }
                if (trial == 8)
                {
                    quoteFacts.Treasury = 501;
                    splitEdges.Replacements = originalReplacements;
                    geometryFacts.LanePreview = new RoadDefinitionResultV17ObservedSplitObservedNodesObservedEdgesObservedCompositionObservedGeometryObservedLanePreviewUnavailable {
                        Kind = "unavailable", Reason = "LANE_INPUT_UNSUPPORTED",
                    };
                }
                await Send(client, fixture.Limits, "road-candidate-" + trial, capability, query);
                await WaitUntil(() => fixture.BuildingDefinition.TryClaim(out work));
                var candidateQuery = work!.Query.Road!;
                Check(PlacementDefinitionReadBroker.IncludesCost(candidateQuery) &&
                    PlacementDefinitionReadBroker.IncludesEdgeValidation(candidateQuery) &&
                    PlacementDefinitionReadBroker.IncludesLanes(candidateQuery),
                    "one candidate version request admits all required independent reads");
                fixture.BuildingDefinition.Complete(work, new PlacementDefinitionReadBroker.Sample(scope, observed));
                result = (await Read(client, fixture.Limits, capability))["result"]!;
                var candidate = (string?)result["candidateVersion"];
                var currentEdges = result["split"]?["nodes"]?["edges"];
                if (trial == 0) version = candidate;
                Check(trial switch {
                    0 => version?.Length == 64,
                    1 => candidate == version && (bool?)currentEdges?["composition"]?["constructionQuote"]?["covered"] == true,
                    2 => candidate?.Length == 64 && candidate != version,
                    3 or 5 or 6 or 7 or 8 => result["candidateVersion"]?.Type == JTokenType.Null,
                    _ => candidate?.Length == 64,
                }, "road candidate version trial " + trial + " detects changed or incomplete inputs");
                await Program.MustComplete(fixture.BuildingDefinition.WhenIdle);
                if (trial == 0)
                    Check(RoadCandidateVersion.Recheck(candidateQuery, observed, version!) == "ROAD_VALIDATION_REJECTED",
                        "an unchanged version does not authorize a rejected road");
                if (trial == 2)
                    Check(RoadCandidateVersion.Recheck(candidateQuery, observed, version!) == "ROAD_CANDIDATE_CHANGED",
                        "the same input with changed geometry rejects the earlier version");
                if (trial is 3 or 5 or 6 or 7)
                    Check(RoadCandidateVersion.Recheck(candidateQuery, observed, version!) == "ROAD_CANDIDATE_UNCONFIRMED",
                        "rebuild requires both distinct lane groups for each exact edge anchor");
                if (trial == 8)
                {
                    Check((string?)currentEdges?["composition"]?["geometry"]?["lanePreview"]?["reason"] ==
                        "LANE_INPUT_UNSUPPORTED", "pipe preserves the missing middle-connection lanes");
                    Check((string?)currentEdges?["kind"] == "observed" &&
                        (string?)currentEdges?["composition"]?["constructionQuote"]?["kind"] == "observed",
                        "pipe retains edges and quote when lane evidence is unavailable");
                    Check(RoadCandidateVersion.Recheck(candidateQuery, observed, version!) == "LANE_INPUT_UNSUPPORTED",
                        "construction preserves the exact missing middle connection reason");
                }
                if (trial == 4)
                {
                    Check(RoadCandidateVersion.Recheck(candidateQuery, observed, candidate!) == null,
                        "a current complete and affordable candidate can be inspected with its warning intact");
                    observed.Scope.Generation = (scope.Generation + 1).ToString();
                    Check(RoadCandidateVersion.Recheck(candidateQuery, observed, candidate!) == "ROAD_CANDIDATE_CHANGED",
                        "the same geometry in a different loaded generation is not the approved candidate");
                    observed.Scope.Generation = generation;
                    quoteFacts.Treasury = 499;
                    Check(RoadCandidateVersion.Recheck(candidateQuery, observed, candidate!) == "ROAD_FUNDS_INSUFFICIENT",
                        "an equivalent candidate recomputes coverage from the current balance");
                }
            }
        }

        private static async Task CheckModuleObservationPort()
        {
            Program.Stage = "registered module observation through the authenticated named pipe";
            using (var f = new Fixture(withModules: true))
            {
                string task = (await f.CreateTasks(1))[0];
                using (var client = await f.Connect())
                {
                    await Send(client, f.Limits, "modules-capture", "system.modules.get", new JObject { ["kind"] = "capture" });
                    await WaitUntil(() => f.Modules!.ReadUsage().ActiveCaptureCount == 1);
                    await Send(client, f.Limits, "modules-stop", "tasks.stop", StopArguments(task));
                    Check((string?)(await Read(client, f.Limits, "tasks.stop"))["requestId"] == "modules-stop" &&
                        f.Ops.LookupTask(task, f.Observer).StopRequested,
                        "a real module capture consumer cannot block protected Stop admission or delivery");
                    Check(f.Modules!.TryClaim(out var capture), "only the native-facing source port can claim the queued capture");
                    f.Modules.Complete(capture!, ModuleRuntimeObservationTests.Facts(20));
                    var response = await Read(client, f.Limits, "system.modules.get");
                    var result = response["result"]!; string snapshot = (string)result["snapshot"]!["snapshotId"]!;
                    Check((string?)response["requestId"] == "modules-capture" && (int)result["returnedCount"]! == 16 &&
                        (string?)result["snapshot"]?["instanceId"] == f.Identity.InstanceId,
                        "the registered output returns the original read identity and exact source instance");
                    await Send(client, f.Limits, "modules-page", "system.modules.get", new JObject { ["kind"] = "page", ["snapshotId"] = snapshot, ["offset"] = 16 });
                    var page = (await Read(client, f.Limits, "system.modules.get"))["result"]!;
                    Check((int)page["returnedCount"]! == 4 && (string?)page["snapshot"]?["snapshotId"] == snapshot,
                        "later pipe pages use the same immutable observation rather than another native enumeration");
                }
                await f.WaitDisconnected();
            }
            using (var f = new Fixture())
            using (var client = await f.Connect())
            {
                await Send(client, f.Limits, "no-module-source", "system.modules.get", new JObject { ["kind"] = "capture" });
                Check((string?)(await Read(client, f.Limits, "system.modules.get"))["result"]?["reason"] == "SOURCE_UNAVAILABLE",
                    "an unconfigured composition never fabricates an empty installed-module catalog");
            }
        }

        private static async Task CheckDeferredReadsDoNotBlockStop()
        {
            Program.Stage = "pending native read cannot occupy receiver or serial sender";
            using (var f = new Fixture(deferOrdinary: true))
            {
                string task = (await f.CreateTasks(1))[0];
                using (var client = await f.Connect())
                {
                    await Send(client, f.Limits, "waiting-read", "system.context", new JObject());
                    await WaitUntil(() => f.Dispatcher.PendingCount == 1);
                    await Send(client, f.Limits, "ready-read", "operations.get", OperationArguments());
                    var ready = await ReadAny(client, f.Limits);
                    Check((string?)ready["requestId"] == "ready-read" && (string?)ready["kind"] == "result",
                        "a later ready ordinary read bypasses one pending main-thread observation");
                    await Send(client, f.Limits, "ready-stop", "tasks.stop", StopArguments(task));
                    var stopped = await Read(client, f.Limits, "tasks.stop");
                    Check((string?)stopped["requestId"] == "ready-stop" && f.Ops.LookupTask(task, f.Observer).StopRequested &&
                        f.Server.ReplyUsage.OrdinaryCount == 1 && f.Dispatcher.ConsumerReleases == 0,
                        "Stop is accepted and delivered while the earlier read still owns its ordinary credit and consumer");
                    f.Dispatcher.CompleteRead(0);
                    var observed = await Read(client, f.Limits, "system.context");
                    Check((string?)observed["requestId"] == "waiting-read" && (string?)observed["kind"] == "result",
                        "completion wakes the same bounded sender and returns the original read identity");
                    await WaitUntil(() => f.Dispatcher.ConsumerReleases == 1 && f.Server.ReplyUsage.OrdinaryCount == 0);
                }
                await f.WaitDisconnected();
            }
        }

        private static async Task CheckDeferredCloseAndRevocation()
        {
            foreach (bool revoke in new[] { false, true })
            using (var f = new Fixture(deferOrdinary: true))
            {
                Program.Stage = revoke ? "revoke pending read before first output byte" : "close eight pending read consumers";
                string? task = revoke ? null : (await f.CreateTasks(1))[0];
                using (var client = await f.Connect())
                {
                    for (int i = 0; i < 8; i++)
                        await Send(client, f.Limits, "waiting-" + i, "system.context", new JObject());
                    await WaitUntil(() => f.Dispatcher.PendingCount == 8);
                    Check(f.Server.ReplyUsage.OrdinaryCount == 8 && f.Dispatcher.ConsumerReleases == 0,
                        "eight deferred consumers retain the actual global ordinary limit before producing any output");
                    if (revoke)
                    {
                        await f.Grants.UpdateAsync("probe", GrantScope.Control, f.Token, null);
                        f.Dispatcher.CompleteRead(0);
                        var denied = await ReadAny(client, f.Limits);
                        Check((string?)denied["kind"] == "error" && (string?)denied["code"] == "UNAUTHORIZED",
                            "revoked Read never serializes a completed native observation");
                    }
                    else
                    {
                        await Send(client, f.Limits, "full-read-stop", "tasks.stop", StopArguments(task!));
                        var stopped = await Read(client, f.Limits, "tasks.stop");
                        Check((string?)stopped["requestId"] == "full-read-stop" && f.Server.ReplyUsage.OrdinaryCount == 8 &&
                            f.Dispatcher.ConsumerReleases == 0 && f.Ops.LookupTask(task!, f.Observer).StopRequested,
                            "eight unready observations leave the protected Stop receiver and sender usable");
                        client.Dispose();
                    }
                    await f.WaitDisconnected();
                    Check(f.Dispatcher.ConsumerReleases == 8 && f.Server.ReplyUsage.OrdinaryCount == 0,
                        "real connection close cancels each pending consumer and releases each reply once");
                    Check(!f.Dispatcher.CompleteRead(7),
                        "a late source completion cannot revive an abandoned consumer or touch the disposed queue signal");
                }
            }
        }

        private static async Task CheckDeferredAbsoluteDeadline()
        {
            Program.Stage = "ordinary read deadline cannot be renewed by valid subsequent input";
            using (var f = new Fixture(deferOrdinary: true, frameMilliseconds: 1500))
            using (var client = await f.Connect())
            {
                await Send(client, f.Limits, "deadline-read", "system.context", new JObject());
                await WaitUntil(() => f.Dispatcher.PendingCount == 1);
                await Task.Delay(900);
                await Send(client, f.Limits, "keep-alive", "operations.get", OperationArguments());
                var ready = await ReadAny(client, f.Limits);
                Check((string?)ready["requestId"] == "keep-alive", "valid ordinary activity leaves the first read pending");
                var expired = await ReadAny(client, f.Limits);
                Check((string?)expired["requestId"] == "deadline-read" && (string?)expired["code"] == "READ_TIMEOUT" &&
                    f.Dispatcher.ConsumerReleases == 1,
                    "admission-based timeout cancels the consumer while the connection's newer frame deadline is still open");
                Check(!f.Dispatcher.CompleteRead(0), "timeout cannot later emit a second successful observation");
                await Send(client, f.Limits, "after-timeout", "operations.get", OperationArguments());
                Check((string?)(await ReadAny(client, f.Limits))["requestId"] == "after-timeout",
                    "one unavailable observation does not close healthy reads on the connection");
                await Send(client, f.Limits, "source-failure", "system.context", new JObject());
                await WaitUntil(() => f.Dispatcher.PendingCount == 2);
                f.Dispatcher.FailRead(1);
                var failed = await ReadAny(client, f.Limits);
                Check((string?)failed["requestId"] == "source-failure" && (string?)failed["code"] == "OBSERVATION_CHANGED",
                    "a deferred source failure retains the fixed public reason instead of closing the entire connection");
                await WaitUntil(() => f.Dispatcher.ConsumerReleases == 2 && f.Server.ReplyUsage.OrdinaryCount == 0);
            }
        }

        private static void CheckReplyOwnership()
        {
            Program.Stage = "Stop pipe global reply responsibility and immutable frame";
            var budget = new PipeReplyBudget();
            var ordinary = new List<PipeReplyBudget.ReplyCredit>();
            var control = new List<PipeReplyBudget.ReplyCredit>();
            try
            {
                for (int i = 0; i < 8; i++) ordinary.Add(budget.TryOrdinary()!);
                Check(ordinary.All(x => x != null) && budget.TryOrdinary() == null, "eight ordinary replies hold the server-wide ordinary limit");
                for (int i = 0; i < 8; i++) control.Add(budget.TryControl("task-" + i, 1)!);
                Check(control.All(x => x != null) && budget.Read().ControlCount == 8,
                    "ordinary reply saturation leaves eight different protected Stop identities available");
                Check(budget.TryControl("task-0", 1) == null && budget.TryControl("task-extra", 1) == null,
                    "a duplicate identity has no follower and a ninth active control RPC has no credit");
                var frame = FrameCodec.Freeze(new JObject { ["value"] = "frozen" }, Program.Limits());
                ordinary[0].OwnText(frame);
                Check(budget.Read().OwnedTextCharacters == frame.Json.Length && budget.Read().OwnedTextUtf8Bytes == frame.PayloadBytes,
                    "queued immutable text has a separate logical ownership metric from raw payload bytes");
                ordinary[0].Dispose(); ordinary[0].Dispose();
                Check(budget.Read().OrdinaryCount == 7 && budget.Read().OwnedTextCharacters == 0,
                    "one completed reply releases its own credit and text once");
            }
            finally { foreach (var credit in ordinary) credit?.Dispose(); foreach (var credit in control) credit?.Dispose(); }
            Check(budget.Read().OrdinaryCount == 0 && budget.Read().ControlCount == 0 && budget.Read().OwnedTextUtf8Bytes == 0,
                "all explicit reply owners actually finish without retained followers");
        }

        private static async Task CheckFrozenFramesAndDirectionalCapacity()
        {
            Program.Stage = "Stop pipe separate ingress and egress raw capacity";
            var limits = Program.Limits(5000);
            var source = new JObject { ["value"] = "original" };
            var frozen = FrameCodec.Freeze(source, limits); source["value"] = "mutated";
            using (var wire = new MemoryStream())
            {
                await FrameCodec.WriteFrozenAsync(wire, frozen, limits, CancellationToken.None);
                wire.Position = 0;
                Check((string?)(await FrameCodec.ReadAsync(wire, limits, limits.FrameTimeout, CancellationToken.None))!.Value.Document["value"] == "original",
                    "a queued frame uses its frozen serialized value rather than the caller DOM");
            }

            var ingress = new CapacityBudget(4, 4 * 65536);
            var egress = new CapacityBudget(4, 4 * 65536);
            var writes = new GateWriteStream[4]; var reads = new GateReadStream[4];
            var send = new Task[4]; var receive = new Task[4];
            try
            {
                // 这是受控Stream的容量/真实结束反例，不冒充真实Mono或任意公开工具的最大响应。
                var maximum = FrameCodec.Freeze(new JValue(new string('x', 65534)), limits);
                Check(maximum.PayloadBytes == 65536, "raw capacity fixture has an exact legal 64KiB frame");
                for (int i = 0; i < 4; i++)
                {
                    writes[i] = new GateWriteStream(); reads[i] = new GateReadStream(65536);
                    send[i] = FrameCodec.WriteFrozenAsync(writes[i], maximum, limits, CancellationToken.None, egress);
                    receive[i] = ExpectTruncated(FrameCodec.ReadAsync(reads[i], limits, limits.FrameTimeout, CancellationToken.None, ingress));
                }
                await Program.MustComplete(Task.WhenAll(writes.Select(x => x.Entered.Task).Concat(reads.Select(x => x.Entered.Task))));
                var combined = new PipePayloadUsage(ingress.Read(), egress.Read(), limits);
                Check(ingress.Read().Count == 4 && egress.Read().Count == 4 && combined.Count == 8 && combined.Capacity == 524288 &&
                    combined.MaximumCount == 8 && combined.MaximumCapacity == 524288,
                    "four real held input allocations coexist with four held output allocations at the declared 512KiB raw limit");
                for (int i = 0; i < 4; i++) { writes[i].Release(); reads[i].Release(); }
                await Program.MustComplete(Task.WhenAll(send.Concat(receive)));
                Check(ingress.Read().Count == 0 && egress.Read().Count == 0 && ingress.Read().Capacity == 0 && egress.Read().Capacity == 0,
                    "both directions release only after all controlled stream IO has actually returned");
            }
            finally
            {
                for (int i = 0; i < 4; i++) { writes[i]?.Release(); reads[i]?.Release(); }
                if (send.All(x => x != null) && receive.All(x => x != null)) await Program.MustComplete(Task.WhenAll(send.Concat(receive)));
                foreach (var stream in writes) stream?.Dispose(); foreach (var stream in reads) stream?.Dispose();
            }
        }

        private static async Task ExpectTruncated(Task work)
        {
            try { await work; throw new InvalidOperationException("Expected an incomplete payload."); }
            catch (PipeProtocolException error) when (error.Code == "TRUNCATED_FRAME") { }
        }

        private static async Task CheckUnavailableAndScopes()
        {
            Program.Stage = "Stop pipe returns unavailable without an authority";
            using (var f = new Fixture(noAuthority: true))
            {
                await f.Grants.UpdateAsync("probe", GrantScope.Control, f.Token, null);
                using (var client = await f.Connect())
                {
                    await Send(client, f.Limits, "missing-authority-stop", "tasks.stop", StopArguments("unknown"));
                    var result = await Read(client, f.Limits, "tasks.stop");
                    Check((string?)result["result"]?["lookup"]?["kind"] == "unavailable" &&
                        result["result"]?["lookup"]?["receipt"]?.Type == JTokenType.Null &&
                        (string?)result["result"]?["lookup"]?["reason"] == "TASKS_UNAVAILABLE" && f.Server.ReplyUsage.ControlCount == 0,
                        "a missing authority returns unavailable without reserving a protected Stop reply");
                }
                await f.WaitDisconnected();
            }

            Program.Stage = "Stop pipe Read-only is not Control";
            using (var f = new Fixture())
            {
                string id = (await f.CreateTasks(1))[0];
                await f.Grants.UpdateAsync("probe", GrantScope.Read, f.Token, null);
                using (var client = await f.Connect())
                {
                    await Send(client, f.Limits, "read-only-stop", "tasks.stop", StopArguments(id));
                    var error = await ReadAny(client, f.Limits);
                    Check((string?)error["code"] == "UNAUTHORIZED" && !f.Ops.LookupTask(id, f.Observer).StopRequested,
                        "Read-only cannot enter Stop admission through the actual authenticated pipe");
                }
                await f.WaitDisconnected();
            }
        }

        private static async Task CheckTaskList()
        {
            Program.Stage = "retained task list reflects live durability and the exact stop latch";
            using (var f = new Fixture())
            using (var client = await f.Connect())
            {
                await Send(client, f.Limits, "list-empty", "tasks.list", new JObject());
                var empty = (await Read(client, f.Limits, "tasks.list"))["result"]!;
                Check((string?)empty["instanceId"] == f.Identity.InstanceId && ((JArray)empty["tasks"]!).Count == 0,
                    "only a qualified empty authority returns a successful empty task list");
                string taskId = (await f.CreateTasks(1))[0];
                var owner = f.Grants.Read("probe")!;
                f.Flush.Arm();
                var key = new SubmissionKey(f.Ops.IssueWriteContext(owner), "list-pending");
                var pending = f.Ops.BeginCreateTask(key, Goal("Waiting for confirmation"), owner);
                string pendingId = pending.Receipt!.TaskId;
                try
                {
                    await Program.MustComplete(f.Flush.Entered.Task);
                    await Send(client, f.Limits, "list-stop", "tasks.stop", StopArguments(taskId));
                    await Read(client, f.Limits, "tasks.stop");
                    await Send(client, f.Limits, "list-during-flush", "tasks.list", new JObject());
                    var rows = (JArray)(await Read(client, f.Limits, "tasks.list"))["result"]!["tasks"]!;
                    var creating = rows.Single(row => (string?)row["taskId"] == pendingId);
                    var stopping = rows.Single(row => (string?)row["taskId"] == taskId);
                    Check(creating["title"]!.Type == JTokenType.Null && creating["controlVersion"]!.Type == JTokenType.Null &&
                        (string?)creating["durability"] == "pending" && (bool?)creating["stopRequested"] == false,
                        "pending creation has no confirmed title or usable stop version");
                    Check((long?)stopping["controlVersion"] == 1 && (bool?)stopping["stopRequested"] == true &&
                        (bool?)stopping["isStopped"] == false && (string?)stopping["ownerProfileInstanceId"] == owner.ProfileInstanceId,
                        "the authenticated public list preserves the stored owner and separates requested from confirmed stop");
                }
                finally { f.Flush.Release.Set(); }
                await Program.MustComplete(f.Ops.CreateTaskAsync(key, Goal("Waiting for confirmation"), owner));
                await Program.MustComplete(f.Ops.StopTaskAsync(taskId, 1, owner));
                await Send(client, f.Limits, "list-after-flush", "tasks.list", new JObject());
                var confirmed = (JArray)(await Read(client, f.Limits, "tasks.list"))["result"]!["tasks"]!;
                Check(confirmed.Count == 2 && confirmed.All(row => (string?)row["durability"] == "durable") &&
                    confirmed.Any(row => (string?)row["taskId"] == taskId && (bool?)row["isStopped"] == true &&
                        (long?)row["controlVersion"] == 2), "a new list reflects the one durable stop and its actual control version");
                await f.Grants.UpdateAsync("probe", GrantScope.Control, f.Token, null);
                using (var control = await f.Connect())
                {
                    await Send(control, f.Limits, "control-cannot-list", "tasks.list", new JObject());
                    Check((string?)(await ReadAny(control, f.Limits))["code"] == "UNAUTHORIZED",
                        "Control alone does not disclose the retained task list");
                }
            }
        }

        private static async Task CheckSlowFlush()
        {
            Program.Stage = "Stop pipe Control-only Begin returns before slow ordinary Flush";
            using (var f = new Fixture())
            {
                var ids = await f.CreateTasks(2); string id = ids[0];
                await f.Grants.UpdateAsync("probe", GrantScope.Control, f.Token, null);
                var subject = f.Grants.Read("probe")!;
                var key = new SubmissionKey(f.Ops.IssueWriteContext(subject), "revision");
                f.Flush.Arm();
                Task<TaskDecisionLookupSnapshot> revision = f.Ops.ReviseTaskGoalAsync(key, id, 1, 1, Goal("changed"), subject);
                await Program.MustComplete(f.Flush.Entered.Task);
                using (var client = await f.Connect())
                {
                    await Send(client, f.Limits, "slow-stop", "tasks.stop", StopArguments(id));
                    var response = await Read(client, f.Limits, "tasks.stop");
                    Check(!revision.IsCompleted && !f.Flush.Release.IsSet && f.Ops.LookupTask(id, f.Observer).StopRequested &&
                        (string?)response["result"]?["lookup"]?["kind"] == "pending" &&
                        (bool?)response["result"]?["lookup"]?["receipt"]?["stopRequested"] == true,
                        "Control-only pipe Stop latches and returns accurate pending while the original checked Flush remains held");
                    await Send(client, f.Limits, "control-cannot-read", "tasks.stop.get", StopArguments(id));
                    Check((string?)(await ReadAny(client, f.Limits))["code"] == "UNAUTHORIZED",
                        "Control-only receipt access does not grant the public Read query");
                }
                f.Flush.Release.Set(); await Program.MustComplete(revision);
                await Program.MustComplete(f.Ops.StopTaskAsync(id, 1, subject));
                await f.WaitDisconnected();

                await f.Grants.UpdateAsync("probe", GrantScope.Read, f.Token, null);
                using (var reader = await f.Connect())
                {
                    await Send(reader, f.Limits, "read-stop-decision", "tasks.stop.get", StopArguments(id));
                    var result = await Read(reader, f.Limits, "tasks.stop.get");
                    Check((string?)result["result"]?["result"]?["kind"] == "live" &&
                        (string?)result["result"]?["result"]?["lookup"]?["kind"] == "found",
                        "a fresh Read-only binding retrieves the original confirmed Stop through the public read capability");
                    await Send(reader, f.Limits, "read-cannot-stop-second", "tasks.stop", StopArguments(ids[1]));
                    Check((string?)(await ReadAny(reader, f.Limits))["code"] == "UNAUTHORIZED" && !f.Ops.LookupTask(ids[1], f.Observer).StopRequested,
                        "public Stop decision reading cannot mutate another unstopped Task");
                }
                await f.WaitDisconnected();
            }
        }

        private static async Task CheckPreflightRejections()
        {
            Program.Stage = "Stop pipe owner and CAS errors do not consume protected reply credits";
            using (var f = new Fixture())
            {
                string id = (await f.CreateTasks(1))[0]; string otherToken = HandshakeProof.RandomHex();
                await f.Grants.UpdateAsync("other", GrantScope.Read | GrantScope.Control, otherToken, null);
                using (var client = await f.Connect("other", otherToken))
                {
                    await Send(client, f.Limits, "wrong-owner", "tasks.stop", StopArguments(id));
                    Check((string?)(await ReadAny(client, f.Limits))["code"] == "TASK_OWNER_MISMATCH" &&
                        f.Server.ReplyUsage.ControlCount == 0 && !f.Ops.LookupTask(id, f.Observer).StopRequested,
                        "schema-valid wrong-owner Stop uses no protected credit and admits no decision");
                }
                await f.WaitDisconnected();
                using (var client = await f.Connect())
                {
                    var wrongVersion = StopArguments(id); wrongVersion["expectedControlVersion"] = 2;
                    await Send(client, f.Limits, "wrong-version", "tasks.stop", wrongVersion);
                    Check((string?)(await ReadAny(client, f.Limits))["code"] == "TASK_VERSION_CONFLICT" &&
                        f.Server.ReplyUsage.ControlCount == 0 && !f.Ops.LookupTask(id, f.Observer).StopRequested,
                        "schema-valid new-CAS mismatch is rejected before protected transport credit");
                    await Send(client, f.Limits, "read-after-invalid-stop", "system.context", new JObject());
                    Check((string?)(await Read(client, f.Limits, "system.context"))["kind"] == "result",
                        "ordinary finite preflight errors do not corrupt the authenticated byte stream");
                }
                await f.WaitDisconnected();
            }
        }

        private static async Task CheckStoppedReaderAndQueuedRevocation()
        {
            Program.Stage = "Stop pipe eight ordinary replies stalled and eight protected Stops";
            using (var f = new Fixture(largeOrdinary: true))
            {
                var ids = await f.CreateTasks(8);
                using (var client = await f.Connect())
                {
                    int sent = await FillOrdinary(f, client);
                    for (int i = 0; i < ids.Count; i++) await Send(client, f.Limits, "protected-" + i, "tasks.stop", StopArguments(ids[i]));
                    await WaitUntil(() => ids.All(id => f.Ops.LookupTask(id, f.Observer).StopRequested));
                    Check(f.Server.ReplyUsage.OrdinaryCount == 8 && f.Server.ReplyUsage.ControlCount == 8 &&
                        f.Server.EgressPayloadUsage.Count == 1 && f.Server.IngressPayloadUsage.Count == 0,
                        "eight distinct Stop RPCs reach the same Authority while all eight ordinary reply responsibilities and output IO remain held");
                    await f.Grants.UpdateAsync("probe", GrantScope.None, f.Token, null);
                    JToken? stopError = null;
                    for (int i = 0; i <= sent; i++)
                    {
                        var message = await ReadAny(client, f.Limits);
                        if ((string?)message["requestId"] == "protected-0") { stopError = message; break; }
                    }
                    Check((string?)stopError?["kind"] == "error" && (string?)stopError?["code"] == "UNAUTHORIZED" &&
                        ids.All(id => f.Ops.LookupTask(id, f.Observer).StopRequested),
                        "a queued Stop receipt rechecks Control at dequeue after revocation without rolling back any admitted Stop");
                }
                await f.WaitDisconnected();
                Check(f.Server.ReplyUsage.OrdinaryCount == 0 && f.Server.ReplyUsage.ControlCount == 0 &&
                    f.Server.ReplyUsage.OwnedTextCharacters == 0 && f.Server.IngressPayloadUsage.Count == 0 && f.Server.EgressPayloadUsage.Count == 0,
                    "actual connection close joins both loops and releases queued, in-flight, text and directional owners");
            }
        }

        private static async Task CheckDuplicateAndOriginalReceipt()
        {
            Program.Stage = "Stop pipe repeated protected identity is finite and preserves the original decision";
            using (var f = new Fixture(largeOrdinary: true))
            {
                string id = (await f.CreateTasks(1))[0]; SubmissionKey original;
                using (var client = await f.Connect())
                {
                    await FillOrdinary(f, client);
                    await Send(client, f.Limits, "original-stop", "tasks.stop", StopArguments(id));
                    await WaitUntil(() => f.Server.ReplyUsage.ControlCount == 1 && f.Ops.LookupTask(id, f.Observer).StopRequested);
                    original = f.Ops.LookupTaskStopDecision(id, 1, f.Observer).Key;
                    await Send(client, f.Limits, "duplicate-stop", "tasks.stop", StopArguments(id));
                    // A策略：原身份仍持额，普通错误额度也满，明确close而非挂第二个waiter。
                    await f.WaitDisconnected();
                    Check(f.Server.ReplyUsage.ControlCount == 0 && f.Server.ReplyUsage.OrdinaryCount == 0 && f.Ops.LookupTask(id, f.Observer).StopRequested,
                        "duplicate active Stop with no ordinary error capacity closes and drains without cancelling the original sticky decision");
                }
                await Program.MustComplete(f.Ops.StopTaskAsync(id, 1, f.Grants.Read("probe")!));
                using (var retry = await f.Connect())
                {
                    await Send(retry, f.Limits, "retry-original-stop", "tasks.stop", StopArguments(id));
                    var result = await Read(retry, f.Limits, "tasks.stop"); var key = result["result"]?["lookup"]?["receipt"]?["submissionKey"];
                    Check((string?)result["result"]?["lookup"]?["kind"] == "found" && (string?)key?["writeContextId"] == original.WriteContextId &&
                        (string?)key?["requestId"] == original.RequestId &&
                        f.Journal.CaptureConfirmedPrefix()!.Records.Count(row => row.Entry is TaskStopped stop && stop.TaskId == id) == 1,
                        "after actual close a fresh RPC retrieves the original Stop key and does not append another physical Stop");
                }
                await f.WaitDisconnected();
            }
        }

        private static async Task<int> FillOrdinary(Fixture f, Stream client)
        {
            int sent = 0;
            do
            {
                await Send(client, f.Limits, "ordinary-" + ++sent, "system.context", new JObject());
                await WaitUntil(() => f.Dispatcher.OrdinaryCalls >= sent || f.Server.ConnectedCount == 0);
                Check(f.Server.ConnectedCount == 1, "bounded ordinary output fixture keeps its one authenticated connection");
            }
            while (f.Server.ReplyUsage.OrdinaryCount < 8 && sent < 60);
            await WaitUntil(() => f.Server.ReplyUsage.OrdinaryCount == 8 && f.Server.EgressPayloadUsage.Count == 1);
            return sent;
        }

        private static Task Send(Stream client, PipeLimits limits, string id, string capability, JToken arguments, string? revision = null) => FrameCodec.WriteAsync(client,
            new JObject { ["kind"] = "request", ["requestId"] = id, ["capabilityId"] = capability,
                ["schemaRevision"] = revision ?? CurrentRevision(capability), ["arguments"] = arguments }, limits, CancellationToken.None);
        private static string CurrentRevision(string capability) => ContractCatalog.Capabilities.Single(row => row.Id == capability).SchemaRevision;
        private static JObject OperationArguments() => new JObject { ["selector"] = new JObject { ["kind"] = "operationId", ["operationId"] = "missing" } };
        private static JObject StopArguments(string id) => new JObject { ["taskId"] = id, ["expectedControlVersion"] = 1 };
        private static TaskStatedGoal Goal(string title) => new TaskStatedGoal(title, "fixture intent", Array.Empty<string>(), Array.Empty<string>());
        private static async Task<JToken> ReadAny(Stream client, PipeLimits limits)
        {
            var frame = await FrameCodec.ReadAsync(client, limits, limits.FrameTimeout, CancellationToken.None);
            return frame?.Document ?? throw new IOException("Expected a complete server frame.");
        }
        private static async Task<JToken> Read(Stream client, PipeLimits limits, string capability)
        {
            var value = await ReadAny(client, limits);
            var validated = ContractCatalog.Validate(SchemaIds.WireResult, value, new RegisteredBinding(capability, CurrentRevision(capability)));
            if (!validated.Valid) throw new ContractValidationException(validated.Issues); return value;
        }
        private static async Task WaitUntil(Func<bool> ready)
        {
            var watch = Stopwatch.StartNew();
            while (!ready()) { if (watch.ElapsedMilliseconds >= 3000) throw new TimeoutException("Stop pipe fixture scheduling deadline."); await Task.Delay(5); }
        }

        private sealed class Fixture : IDisposable
        {
            private readonly string root = Path.Combine(Path.GetFullPath("artifacts"), "stop-pipe-" + Guid.NewGuid().ToString("N"));
            private readonly PrivateConnectionStorage boundary;
            private readonly EnvironmentLease lease;
            internal readonly string Token = HandshakeProof.RandomHex();
            internal readonly string ObserverToken = HandshakeProof.RandomHex();
            internal readonly PipeLimits Limits;
            internal readonly GrantAuthority Grants;
            internal readonly OperationJournal Journal;
            internal readonly OperationAuthority Ops;
            internal readonly CheckedFlush Flush;
            internal readonly BoundedPipeServer Server;
            internal readonly ObservedDispatcher Dispatcher;
            internal readonly EnvironmentDiscovery Identity;
            internal readonly ModuleRuntimeObservationBroker? Modules;
            internal readonly CityOverviewReadBroker? CityOverview;
            internal readonly SimulationProgressReadBroker? SimulationProgress;
            internal readonly MilestoneReadBroker? Milestones;
            internal readonly ProgressionReadBroker? Progression;
            internal readonly DevelopmentNodeReadBroker? DevelopmentNodes;
            internal readonly LandReadBroker? Land;
            internal readonly BuildingInspectionReadBroker? Buildings;
            internal readonly EntityReadBroker? EntityReads;
            internal readonly ObjectNameReadBroker? ObjectNames;
            internal readonly PlacementAssetReadBroker? PlacementAssets;
            internal readonly BuildingPlacementReadBroker? BuildingPlacement;
            internal readonly PlacementDefinitionReadBroker? BuildingDefinition;
            internal readonly SaveListReadBroker? SaveList;
            internal readonly LocalSaveFingerprintReadBroker? SaveFingerprints;
            internal readonly ContinueGameReadBroker? ContinueGame;
            internal readonly NewGameMapReadBroker? NewGameMaps;
            internal readonly AutosaveSettingsReadBroker? AutosaveSettings;
            internal readonly WorldContextTracker Context;
            internal GrantSnapshot Observer => Grants.Read("observer")!;
            internal Fixture(bool noAuthority = false, bool largeOrdinary = false,
                bool deferOrdinary = false, int frameMilliseconds = 5000, bool withModules = false, bool withCityOverview = false,
                bool withBuildings = false, bool withSaves = false, bool withEntityReads = false, bool withObjectNames = false,
                bool withPlacementAssets = false)
            {
                Limits = Program.Limits(frameMilliseconds);
                Directory.CreateDirectory(root); boundary = new PrivateConnectionStorage(Path.Combine(root, "connection"));
                lease = new EnvironmentLeaseProvider(boundary).TryAcquireAuthority()!;
                var store = new AtomicAuthorizationStore(boundary, lease, "probe"); store.InitializeEmpty();
                var activated = store.Load().Activate(); store.Save(1, activated); Grants = new GrantAuthority(activated, store);
                Grants.UpdateAsync("probe", GrantScope.Read | GrantScope.Control, Token, null).GetAwaiter().GetResult();
                Grants.UpdateAsync("observer", GrantScope.Read, ObserverToken, null).GetAwaiter().GetResult();
                Flush = new CheckedFlush(boundary);
                Journal = new OperationJournal(boundary, lease, "probe", true, Flush);
                string instance = Guid.NewGuid().ToString("N"); var context = new WorldContextTracker(instance);
                Context = context;
                long generation = context.EnterLoading(); context.ObserveReady(generation, "city-a");
                Ops = new OperationAuthority(Journal, Grants, context, new HostIdentity(), () => 0, recoverLocalSaves: withSaves);
                Identity = new EnvironmentDiscovery { ProductId = "skylineslink", EnvironmentId = "probe", InstanceId = instance,
                    AuthorityEpoch = Grants.State.AuthorityEpoch, PipeName = "skylineslink-" + Guid.NewGuid().ToString("N"),
                    ProductVersion = Program.ProductVersion, ContractVersion = "2", CoreManifestSha256 = new string('c', 64), ProcessId = Process.GetCurrentProcess().Id };
                Modules = withModules ? new ModuleRuntimeObservationBroker(instance) : null;
                CityOverview = withCityOverview ? new CityOverviewReadBroker(context) : null;
                SimulationProgress = withCityOverview ? new SimulationProgressReadBroker(context) : null;
                Milestones = withCityOverview ? new MilestoneReadBroker(context) : null;
                Progression = withCityOverview ? new ProgressionReadBroker(context) : null;
                DevelopmentNodes = withCityOverview ? new DevelopmentNodeReadBroker(context) : null;
                Land = withCityOverview ? new LandReadBroker(context) : null;
                Buildings = withBuildings ? new BuildingInspectionReadBroker(context) : null;
                EntityReads = withEntityReads ? new EntityReadBroker(context) : null;
                ObjectNames = withObjectNames ? new ObjectNameReadBroker(context) : null;
                PlacementAssets = withPlacementAssets ? new PlacementAssetReadBroker(context) : null;
                BuildingPlacement = withPlacementAssets ? new BuildingPlacementReadBroker(context) : null;
                BuildingDefinition = withPlacementAssets ? new PlacementDefinitionReadBroker(context) : null;
                SaveList = withSaves ? new SaveListReadBroker(context) : null;
                SaveFingerprints = withSaves ? new LocalSaveFingerprintReadBroker(context) : null;
                ContinueGame = withSaves ? new ContinueGameReadBroker(context) : null;
                NewGameMaps = withSaves ? new NewGameMapReadBroker(context) : null;
                AutosaveSettings = withSaves ? new AutosaveSettingsReadBroker(context) : null;
                Dispatcher = new ObservedDispatcher(new SnapshotCapabilityDispatcher(context, Program.ProductVersion, noAuthority ? null : Ops,
                    Modules, CityOverview, Buildings, enableSaves: withSaves, saveList: SaveList, autosaveSettings: AutosaveSettings,
                    saveFingerprints: SaveFingerprints, simulationProgress: SimulationProgress, milestones: Milestones, progression: Progression,
                    developmentNodes: DevelopmentNodes, land: Land, continueGame: ContinueGame, newGameMaps: NewGameMaps,
                    entityReads: EntityReads, objectNames: ObjectNames, placementAssets: PlacementAssets,
                    buildingPlacement: BuildingPlacement, buildingDefinition: BuildingDefinition), largeOrdinary, deferOrdinary);
                Server = new BoundedPipeServer(Identity, Limits, Grants, Dispatcher); Server.Start();
            }
            internal async Task<List<string>> CreateTasks(int count)
            {
                var subject = Grants.Read("probe")!; string write = Ops.IssueWriteContext(subject); var ids = new List<string>();
                for (int i = 0; i < count; i++)
                {
                    var creation = await Ops.CreateTaskAsync(new SubmissionKey(write, "create-" + i), Goal("task-" + i), subject);
                    ids.Add(creation.Receipt!.TaskId);
                }
                return ids;
            }
            internal async Task<NamedPipeClientStream> Connect(string profile = "probe", string? token = null)
            {
                var client = new NamedPipeClientStream(".", Identity.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await client.ConnectAsync(2000); var subject = Grants.Read(profile)!; string secret = token ?? Token;
                    await FrameCodec.WriteAsync(client, ContractCodec.EncodeWireAuthenticateV2(new WireAuthenticateV2 { Kind = "authenticate", RequestId = "auth",
                        EnvironmentId = Identity.EnvironmentId, ProfileId = profile, ExpectedInstanceId = Identity.InstanceId, ProductVersion = Identity.ProductVersion,
                        ContractVersion = Identity.ContractVersion, CoreManifestSha256 = Identity.CoreManifestSha256, ExpectedAuthorityEpoch = subject.AuthorityEpoch,
                        ExpectedGrantEpoch = subject.Epoch, ClientNonce = HandshakeProof.RandomHex() }), Limits, CancellationToken.None);
                    var challenge = ContractCodec.DecodeWireChallengeV2(await ReadAny(client, Limits));
                    Check(HandshakeProof.EqualsProof(challenge.ServerProof, HandshakeProof.Compute(secret, "server", challenge)), "Stop pipe authenticates the actual server possession proof");
                    await FrameCodec.WriteAsync(client, ContractCodec.EncodeWireProofV2(new WireProofV2 { Kind = "proof", RequestId = "auth",
                        ClientProof = HandshakeProof.Compute(secret, "client", challenge) }), Limits, CancellationToken.None);
                    var accepted = ContractCodec.DecodeWireAuthenticatedV2(await ReadAny(client, Limits));
                    Check(accepted.InstanceId == Identity.InstanceId && accepted.GrantEpoch == subject.Epoch, "Stop pipe fixes the authenticated current subject");
                    return client;
                }
                catch { client.Dispose(); throw; }
            }
            internal Task WaitDisconnected() => WaitUntil(() => Server.ConnectedCount == 0 && Server.AuthenticatedCount == 0 &&
                Server.IngressPayloadUsage.Count == 0 && Server.EgressPayloadUsage.Count == 0 &&
                Server.ReplyUsage.OrdinaryCount == 0 && Server.ReplyUsage.ControlCount == 0);
            public void Dispose()
            {
                Modules?.Stop(); CityOverview?.Stop(); SimulationProgress?.Stop(); Buildings?.Stop(); SaveList?.Stop(); SaveFingerprints?.Stop(); AutosaveSettings?.Stop();
                ContinueGame?.Stop();
                NewGameMaps?.Stop();
                Flush.Release.Set(); Server.Dispose(); Program.MustComplete(Server.Completion).GetAwaiter().GetResult();
                if (Modules != null) Program.MustComplete(Modules.WhenIdle).GetAwaiter().GetResult();
                if (CityOverview != null) Program.MustComplete(CityOverview.WhenIdle).GetAwaiter().GetResult();
                if (SimulationProgress != null) Program.MustComplete(SimulationProgress.WhenIdle).GetAwaiter().GetResult();
                if (Buildings != null) Program.MustComplete(Buildings.WhenIdle).GetAwaiter().GetResult();
                if (SaveList != null) Program.MustComplete(SaveList.WhenIdle).GetAwaiter().GetResult();
                if (SaveFingerprints != null) Program.MustComplete(SaveFingerprints.WhenIdle).GetAwaiter().GetResult();
                if (ContinueGame != null) Program.MustComplete(ContinueGame.WhenIdle).GetAwaiter().GetResult();
                if (NewGameMaps != null) Program.MustComplete(NewGameMaps.WhenIdle).GetAwaiter().GetResult();
                if (AutosaveSettings != null) Program.MustComplete(AutosaveSettings.WhenIdle).GetAwaiter().GetResult();
                Program.MustComplete(Ops.CloseAsync()).GetAwaiter().GetResult(); Program.MustComplete(Grants.StopAsync()).GetAwaiter().GetResult(); lease.Dispose(); Flush.Dispose();
                if (Path.GetDirectoryName(Path.GetFullPath(root)) != Path.GetFullPath("artifacts") || !Path.GetFileName(root).StartsWith("stop-pipe-", StringComparison.Ordinal))
                    throw new IOException("Stop pipe fixture containment failed.");
                foreach (string directory in new[] { root, boundary.DirectoryPath })
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Stop pipe fixture refuses directory links.");
                foreach (string file in Directory.GetFiles(boundary.DirectoryPath))
                { if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("Stop pipe fixture refuses file links."); File.Delete(file); }
                Directory.Delete(boundary.DirectoryPath); Directory.Delete(root);
            }
        }

        private sealed class ObservedDispatcher : IReadOnlyCapabilityDispatcher, ITaskStopCapabilityDispatcher, IDeferredReadCapabilityDispatcher, IWriteAdmissionCapabilityDispatcher
        {
            private readonly SnapshotCapabilityDispatcher inner;
            private readonly bool largeOrdinary;
            private readonly bool deferOrdinary;
            private readonly List<ControlledRead> pending = new List<ControlledRead>();
            private int consumerReleases;
            internal int PendingCount { get { lock (pending) return pending.Count; } }
            internal int ConsumerReleases => Volatile.Read(ref consumerReleases);
            private int ordinaryCalls;
            internal int OrdinaryCalls => Volatile.Read(ref ordinaryCalls);
            internal ObservedDispatcher(SnapshotCapabilityDispatcher inner, bool largeOrdinary, bool deferOrdinary)
            { this.inner = inner; this.largeOrdinary = largeOrdinary; this.deferOrdinary = deferOrdinary; }
            public DeferredCapabilityRead BeginRead(string capability, string revision, JToken arguments, GrantSnapshot subject)
            {
                // This wrapper controls only the synthetic context read. Every
                // other read uses the production dispatcher's actual port.
                if (capability != "system.context")
                    return inner.BeginRead(capability, revision, arguments, subject);
                var result = Execute(capability, revision, arguments, subject);
                if (!deferOrdinary || capability != "system.context")
                    return new DeferredCapabilityRead(Task.FromResult(result), new EmptyConsumer());
                var read = new ControlledRead(result, () => Interlocked.Increment(ref consumerReleases));
                lock (pending) pending.Add(read);
                return new DeferredCapabilityRead(read.Completion.Task, read);
            }
            internal bool CompleteRead(int index)
            { lock (pending) return pending[index].Completion.TrySetResult(pending[index].Result); }
            internal void FailRead(int index)
            { lock (pending) pending[index].Completion.TrySetException(new CapabilityFailure("OBSERVATION_CHANGED", "本次观察已失效。")); }
            public JToken Execute(string capability, string revision, JToken arguments, GrantSnapshot subject)
            {
                var result = inner.Execute(capability, revision, arguments, subject);
                if (largeOrdinary && capability == "system.context")
                {
                    // 合法schema的合成普通值让真实pipe填满；不声称这份fixture是当前游戏事实。
                    result["productVersion"] = new string('\u0001', 64); result["contractVersion"] = new string('\u0002', 64);
                    result["catalogRevision"] = new string('\u0003', 128);
                    var world = (JObject)result["world"]!;
                    world["cityId"] = new string('\u0004', 128);
                    world["generation"] = new string('\u0005', 128);
                }
                Interlocked.Increment(ref ordinaryCalls); return result;
            }
            public void ValidateTaskStop(TaskStopSelector selector, GrantSnapshot subject) => inner.ValidateTaskStop(selector, subject);
            public JToken ExecuteWriteAdmission(string capability, JToken arguments, GrantSnapshot subject)
                => inner.ExecuteWriteAdmission(capability, arguments, subject);
            public TaskDecisionLookupSnapshot BeginTaskStop(TaskStopSelector selector, GrantSnapshot subject) => inner.BeginTaskStop(selector, subject);
            public JToken RefreshTaskStop(TaskStopSelector selector, SubmissionKey key, GrantSnapshot subject) => inner.RefreshTaskStop(selector, key, subject);
            private sealed class EmptyConsumer : IDisposable { public void Dispose() { } }
            private sealed class ControlledRead : IDisposable
            {
                internal readonly JToken Result;
                internal readonly TaskCompletionSource<JToken> Completion = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
                private Action? released;
                internal ControlledRead(JToken result, Action released) { Result = result; this.released = released; }
                public void Dispose()
                {
                    var action = Interlocked.Exchange(ref released, null);
                    if (action == null) return;
                    Completion.TrySetCanceled(); action();
                }
            }
        }
        private sealed class HostIdentity : INativeHostIdentitySource
        {
            public NativeHostIdentity Current { get; } = new NativeHostIdentity(101, 123456);
            public NativeHostState Observe(NativeHostIdentity identity) => NativeHostState.Ended;
        }
        private sealed class CheckedFlush : IJournalDurability, IDisposable
        {
            private readonly IJournalDurability real;
            private int armed;
            internal readonly ManualResetEventSlim Release = new ManualResetEventSlim(true);
            internal readonly TaskCompletionSource<bool> Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal CheckedFlush(IPrivateStorageBoundary boundary) { real = new FileJournalDurability(boundary); }
            internal void Arm() { Release.Reset(); Volatile.Write(ref armed, 1); }
            public void Flush(FileStream file)
            {
                if (Interlocked.Exchange(ref armed, 0) == 1) { Entered.TrySetResult(true); if (!Release.Wait(5000)) throw new TimeoutException("Stop pipe controlled Flush deadline."); }
                real.Flush(file);
            }
            public void Dispose() { Release.Set(); Release.Dispose(); }
        }

        private abstract class FixtureStream : Stream
        {
            public override bool CanRead => true;
            public override bool CanWrite => true;
            public override bool CanSeek => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override Task FlushAsync(CancellationToken cancellation) => Task.CompletedTask;
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }
        private sealed class GateWriteStream : FixtureStream
        {
            private int writes;
            private readonly TaskCompletionSource<bool> done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal void Release() => done.TrySetResult(true);
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellation)
            { if (Interlocked.Increment(ref writes) == 1) return Task.CompletedTask; Entered.TrySetResult(true); return done.Task; }
        }
        private sealed class GateReadStream : FixtureStream
        {
            private readonly byte[] header = new byte[12];
            private int reads;
            private readonly TaskCompletionSource<int> done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal GateReadStream(int length)
            { header[0] = (byte)'S'; header[1] = (byte)'L'; header[2] = (byte)'N'; header[3] = (byte)'K'; header[4] = 1;
                header[8] = (byte)length; header[9] = (byte)(length >> 8); header[10] = (byte)(length >> 16); header[11] = (byte)(length >> 24); }
            internal void Release() => done.TrySetResult(0);
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellation)
            { if (Interlocked.Increment(ref reads) == 1) { Buffer.BlockCopy(header, 0, buffer, offset, 12); return Task.FromResult(12); }
                Entered.TrySetResult(true); return done.Task; }
        }
    }
}
