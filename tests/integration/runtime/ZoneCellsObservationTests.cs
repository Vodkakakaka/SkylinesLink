using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using SkylinesLink.Mod.Connection;

namespace SkylinesLink.RuntimeProbe
{
    internal static class ZoneCellsObservationTests
    {
        internal static async Task<int> RunAsync()
        {
            Program.Stage = "zone cells read admission and scope";
            var context = new WorldContextTracker("zone-fixture");
            context.ObserveReady(context.EnterLoading());
            var scope = context.Read();
            var args = new JObject
            {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = scope.Generation.ToString(CultureInfo.InvariantCulture) },
                ["bounds"] = new JObject { ["minX"] = -4, ["minZ"] = 0, ["maxX"] = 252, ["maxZ"] = 16 }
            };
            var broker = new ZoneReadBroker(context);
            var dispatcher = new SnapshotCapabilityDispatcher(context, Program.ProductVersion, zoneReads: broker);
            var oversized = (JObject)args.DeepClone();
            oversized["bounds"]!["maxX"] = 253;
            bool rejected = false;
            // This fixture enters after the pipe's authorization gate and has no authority to mutate.
            try { using var ignored = dispatcher.BeginRead("zoning.cells.get", "1", oversized, null!); }
            catch (CapabilityFailure error) when (error.Code == "INVALID_ARGUMENT") { rejected = true; }
            Program.Assert(rejected && !broker.TryClaim(out _), "an oversized rectangle does not enter game capture");

            using var read = dispatcher.BeginRead("zoning.cells.get", "1", args, null!);
            args["bounds"]!["maxX"] = 7;
            Program.Assert(broker.TryClaim(out var claimed) && claimed!.Query.Cells?.Bounds.MaxX == 252, "admission freezes the exact rectangle");
            broker.Complete(claimed!, new ZoneReadBroker.Sample(scope, new ZoneCellsResultCells
            {
                Kind = "cells", CellSize = 8, SimulationFrame = 12, PartialReason = "CELL_LIMIT",
                Scope = new ZoneCellsResultCellsScope { InstanceId = scope.InstanceId, Generation = claimed!.Query.Cells!.Scope.Generation },
                Bounds = new ZoneCellsResultCellsBounds { MinX = -4, MinZ = 0, MaxX = 252, MaxZ = 16 },
                ZoneTypes = new List<ZoneCellsResultCellsZoneTypesItem>
                {
                    new ZoneCellsResultCellsZoneTypesItem { Id = 17, Name = "低密度住宅", NameReason = null }
                },
                Cells = new List<ZoneCellsResultCellsCellsItem>
                {
                    new ZoneCellsResultCellsCellsItem
                    {
                        Block = new ZoneCellsResultCellsCellsItemBlock { Index = 23, Version = 4 },
                        X = 252, Z = 8, DirectionZ = 1, Visible = true, Occupied = true, ZoneType = 17
                    }
                }
            }));
            await Program.MustComplete(read.Completion);
            var result = read.GetCurrentResult();
            Program.Assert((string?)result["partialReason"] == "CELL_LIMIT" && (long?)result["cells"]?[0]?["zoneType"] == 17 &&
                (string?)result["zoneTypes"]?[0]?["name"] == "低密度住宅" && (bool?)result["cells"]?[0]?["occupied"] == true,
                "the read preserves a covered cell, its known use and the incomplete extent");
            context.EnterLoading();
            Program.Assert((string?)read.GetCurrentResult()["reason"] == "SCOPE_CHANGED", "the sender cannot reuse a result across a load");
            broker.Stop();
            await Program.MustComplete(broker.WhenIdle);
            return 4 + await LotReadAsync() + await LotAssetsAsync() + await LotBuildingsAsync() + await CityDemandAsync() + await TypeCatalogueAsync() + await PaintPreflightAsync();
        }

        private static async Task<int> CityDemandAsync()
        {
            Program.Stage = "native demand read shares capture and expires on city load";
            var context = new WorldContextTracker("demand-fixture");
            context.ObserveReady(context.EnterLoading());
            var scope = context.Read();
            string generation = scope.Generation.ToString(CultureInfo.InvariantCulture);
            var broker = new ZoneReadBroker(context);
            var dispatcher = new SnapshotCapabilityDispatcher(context, Program.ProductVersion, zoneReads: broker);
            const string capability = "city.demand.get";
            var args = ContractCodec.EncodeCityDemandQuery(new CityDemandQuery {
                Scope = new CityDemandQueryScope { InstanceId = scope.InstanceId, Generation = generation }
            });
            using var read = dispatcher.BeginRead(capability, "1", args, null!);
            using var coalesced = dispatcher.BeginRead(capability, "1", args, null!);
            Program.Assert(broker.TryClaim(out var work) && work!.Query.Demand?.Scope.Generation == generation && !broker.TryClaim(out _),
                "simultaneous demand reads for one loading scope share one native capture");
            broker.Complete(work!, new ZoneReadBroker.Sample(scope, new CityDemandResultDemand {
                Kind = "demand", Scope = new CityDemandResultDemandScope { InstanceId = scope.InstanceId, Generation = generation },
                SimulationFrame = 184, Residential = new CityDemandResultDemandResidential { Low = 0, Medium = 100 },
                Commercial = 24, Office = 41, StorageBuildingIndex = 248
            }));
            await Program.MustComplete(Task.WhenAll(read.Completion, coalesced.Completion));
            var result = read.GetCurrentResult();
            Program.Assert((long?)result["residential"]?["low"] == 0 && result["residential"]?["high"]?.Type == JTokenType.Null &&
                (long?)result["storageBuildingIndex"] == 248 && JToken.DeepEquals(result, coalesced.GetCurrentResult()),
                "known zero, unknown score and unscaled storage index remain distinct");
            context.EnterLoading();
            Program.Assert((string?)read.GetCurrentResult()["reason"] == "SCOPE_CHANGED", "an observed demand sample cannot cross a load");
            broker.Stop();
            await Program.MustComplete(broker.WhenIdle);
            return 3;
        }

        private static async Task<int> LotReadAsync()
        {
            Program.Stage = "native lot observations keep exact block identities and refresh state";
            var context = new WorldContextTracker("lot-fixture");
            context.ObserveReady(context.EnterLoading());
            var scope = context.Read();
            string generation = scope.Generation.ToString(CultureInfo.InvariantCulture);
            var broker = new ZoneReadBroker(context);
            var dispatcher = new SnapshotCapabilityDispatcher(context, Program.ProductVersion, zoneReads: broker);
            const string capability = "zoning.lots.get";
            var query = new ZoneLotsQuery { Scope = new ZoneLotsQueryScope { InstanceId = scope.InstanceId, Generation = generation },
                Blocks = new List<ZoneLotsQueryBlocksItem> { new() { Index = 23, Version = 4 }, new() { Index = 25, Version = 7 } } };
            var arguments = ContractCodec.EncodeZoneLotsQuery(query);
            var duplicate = (JObject)arguments.DeepClone(); duplicate["blocks"]![1]!["index"] = 23;
            bool rejected = false;
            try { using var ignored = dispatcher.BeginRead(capability, "1", duplicate, null!); }
            catch (CapabilityFailure error) when (error.Code == "INVALID_ARGUMENT") { rejected = true; }
            Program.Assert(rejected && !broker.TryClaim(out _), "two versions of the same block cannot enter one capture");

            using var read = dispatcher.BeginRead(capability, "1", arguments, null!);
            using var coalesced = dispatcher.BeginRead(capability, "1", arguments.DeepClone(), null!);
            arguments["blocks"]![0]!["version"] = 900;
            Program.Assert(broker.TryClaim(out var work) && work!.Query.Lots?.Blocks[0].Version == 4 && !broker.TryClaim(out _),
                "matching lot reads share a slot and retain the admitted reference");
            broker.Complete(work!, new ZoneReadBroker.Sample(scope, new ZoneLotsResultLots { Kind = "lots", SimulationFrame = 35,
                Scope = new ZoneLotsResultLotsScope { InstanceId = scope.InstanceId, Generation = generation },
                Blocks = new List<ZoneLotsResultLotsBlocksItem> {
                    new() { Block = new ZoneLotsResultLotsBlocksItemBlock { Index = 23, Version = 4 },
                        Observation = new ZoneLotsResultLotsBlocksItemObservationObserved { Kind = "observed", Lots = new() } },
                    new() { Block = new ZoneLotsResultLotsBlocksItemBlock { Index = 25, Version = 7 },
                        Observation = new ZoneLotsResultLotsBlocksItemObservationRefreshPending { Kind = "refreshPending" } }
                }
            }));
            await Program.MustComplete(Task.WhenAll(read.Completion, coalesced.Completion));
            var result = read.GetCurrentResult();
            Program.Assert(result["blocks"]?[0]?["observation"]?["lots"] is JArray { Count: 0 } &&
                (string?)result["blocks"]?[1]?["observation"]?["kind"] == "refreshPending" && JToken.DeepEquals(result, coalesced.GetCurrentResult()),
                "observed empty and refreshing blocks are distinct results");
            context.EnterLoading();
            Program.Assert((string?)read.GetCurrentResult()["reason"] == "SCOPE_CHANGED", "a new load invalidates prior observed lots");
            broker.Stop();
            await Program.MustComplete(broker.WhenIdle);
            return 4;
        }

        private static async Task<int> LotAssetsAsync()
        {
            Program.Stage = "growth asset queries retain the lot reference and page version";
            var context = new WorldContextTracker("growth-fixture");
            context.ObserveReady(context.EnterLoading());
            var scope = context.Read();
            string generation = scope.Generation.ToString(CultureInfo.InvariantCulture);
            var broker = new ZoneReadBroker(context);
            var dispatcher = new SnapshotCapabilityDispatcher(context, Program.ProductVersion, zoneReads: broker);
            const string capability = "zoning.lot.assets.list";
            var args = ContractCodec.EncodeZoneLotAssetsQuery(new ZoneLotAssetsQuery {
                Scope = new ZoneLotAssetsQueryScope { InstanceId = scope.InstanceId, Generation = generation },
                Block = new ZoneLotAssetsQueryBlock { Index = 23, Version = 4 },
                Lot = new ZoneLotAssetsQueryLot { Column = -2, WidthCells = 7, DepthCells = 2, ZoneType = 17 },
                Page = new ZoneLotAssetsQueryPage { Offset = 16, Version = new string('a', 64) }
            });
            var invalid = args.DeepClone(); invalid["page"]!["offset"] = 15;
            bool rejected = false;
            try { using var ignored = dispatcher.BeginRead(capability, "1", invalid, null!); }
            catch (CapabilityFailure error) when (error.Code == "INVALID_ARGUMENT") { rejected = true; }
            Program.Assert(rejected && !broker.TryClaim(out _), "non-page offsets are rejected before game capture");

            using var read = dispatcher.BeginRead(capability, "1", args, null!);
            args["lot"]!["column"] = 0;
            Program.Assert(broker.TryClaim(out var work) && work!.Query.Assets?.Lot.Column == -2,
                "the admitted page keeps its original cross-block lot");
            var page = new ZoneLotAssetsResultPage {
                Kind = "page", Scope = new ZoneLotAssetsResultPageScope { InstanceId = scope.InstanceId, Generation = generation },
                Block = new ZoneLotAssetsResultPageBlock { Index = 23, Version = 4 },
                Lot = new ZoneLotAssetsResultPageLot { Column = -2, WidthCells = 7, DepthCells = 2, ZoneType = 17 },
                Offset = 16, Total = 17, Version = new string('a', 64), SimulationFrame = 42, HeightAllowanceMeters = 16,
                Zone = new ZoneLotAssetsResultPageZone { Prefab = new ZoneLotAssetsResultPageZonePrefab { Index = 41, Version = 3 },
                    Category = "residential", Density = "low" },
                Assets = new() { new() { Prefab = new ZoneLotAssetsResultPageAssetsItemPrefab { Index = 53, Version = 2 },
                    WidthCells = 3, DepthCells = 2, HeightMeters = 15, LeftAccess = true, Locked = true } }
            };
            broker.Complete(work!, new ZoneReadBroker.Sample(scope, page));
            await Program.MustComplete(read.Completion);
            var observed = read.GetCurrentResult()["assets"]?[0];
            Program.Assert((bool?)observed?["locked"] == true && (bool?)observed?["leftAccess"] == true &&
                observed?["contentAvailable"]?.Type == JTokenType.Null, "candidate output keeps live lock and unknown content facts");
            context.EnterLoading();
            Program.Assert((string?)read.GetCurrentResult()["reason"] == "SCOPE_CHANGED", "stored candidate output is stale after a new load");
            broker.Stop();
            await Program.MustComplete(broker.WhenIdle);
            return 4;
        }

        private static async Task<int> LotBuildingsAsync()
        {
            Program.Stage = "lot buildings retain the observed site and loading scope";
            var context = new WorldContextTracker("lot-buildings-fixture");
            context.ObserveReady(context.EnterLoading());
            var scope = context.Read();
            var broker = new ZoneReadBroker(context);
            var dispatcher = new SnapshotCapabilityDispatcher(context, Program.ProductVersion, zoneReads: broker);
            const string capability = "zoning.lot.buildings.get";
            var args = ContractCodec.EncodeZoneLotBuildingsQuery(new ZoneLotBuildingsQuery {
                Scope = new ZoneLotBuildingsQueryScope { InstanceId = scope.InstanceId, Generation = scope.Generation.ToString(CultureInfo.InvariantCulture) },
                Block = new ZoneLotBuildingsQueryBlock { Index = 23, Version = 4 },
                Lot = new ZoneLotBuildingsQueryLot { Column = -2, WidthCells = 7, DepthCells = 2, ZoneType = 17 },
                Corners = new() { new() { X = 11, Z = 8 }, new() { X = 67, Z = 8 }, new() { X = 67, Z = 24 }, new() { X = 11, Z = 24 } }
            });
            var result = (JObject)args.DeepClone();
            result["kind"] = "site"; result["simulationFrame"] = 42; result["partialReason"] = "BUILDING_LIMIT";
            result["buildings"] = new JArray(new JObject {
                ["entity"] = new JObject { ["index"] = 51, ["version"] = 3 },
                ["prefab"] = new JObject { ["index"] = 31, ["version"] = 7 },
                ["baseY"] = 13, ["underConstruction"] = true, ["roadEdge"] = null, ["declaredZoneType"] = 17
            });
            using var read = dispatcher.BeginRead(capability, "1", args, null!);
            using var coalesced = dispatcher.BeginRead(capability, "1", args, null!);
            args["corners"]![0]!["x"] = 500;
            Program.Assert(broker.TryClaim(out var work) && work!.Query.Site?.Corners[0].X == 11 && !broker.TryClaim(out _),
                "the exact site is captured once for both requests");
            broker.Complete(work!, new ZoneReadBroker.Sample(scope, ContractCodec.DecodeZoneLotBuildingsResult(result)));
            await Program.MustComplete(Task.WhenAll(read.Completion, coalesced.Completion));
            var observed = read.GetCurrentResult();
            Program.Assert((string?)observed["partialReason"] == "BUILDING_LIMIT" && (bool?)observed["buildings"]?[0]?["underConstruction"] == true &&
                JToken.DeepEquals(observed, coalesced.GetCurrentResult()), "partial collection preserves the observed real building");
            context.EnterLoading();
            Program.Assert((string?)read.GetCurrentResult()["reason"] == "SCOPE_CHANGED", "a prior site's buildings are discarded when loading again");
            broker.Stop();
            await Program.MustComplete(broker.WhenIdle);
            return 3;
        }

        private static async Task<int> TypeCatalogueAsync()
        {
            Program.Stage = "zone catalogue shares capture and stays scoped";
            var context = new WorldContextTracker("zone-catalogue");
            context.ObserveReady(context.EnterLoading());
            var scope = context.Read();
            var broker = new ZoneReadBroker(context);
            var dispatcher = new SnapshotCapabilityDispatcher(context, Program.ProductVersion, zoneReads: broker);
            string generation = scope.Generation.ToString(CultureInfo.InvariantCulture);
            var arguments = new JObject
            {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["afterId"] = 16
            };
            using var first = dispatcher.BeginRead("zoning.types.list", "1", arguments, null!);
            using var duplicate = dispatcher.BeginRead("zoning.types.list", "1", arguments, null!);
            var areaArguments = new JObject
            {
                ["scope"] = arguments["scope"]!.DeepClone(),
                ["bounds"] = new JObject { ["minX"] = 0, ["minZ"] = 0, ["maxX"] = 16, ["maxZ"] = 16 }
            };
            using var area = dispatcher.BeginRead("zoning.cells.get", "1", areaArguments, null!);
            await Program.MustComplete(area.Completion);
            Program.Assert((string?)area.GetCurrentResult()["reason"] == "BUSY", "cell and type reads share one capture slot");
            Program.Assert(broker.TryClaim(out var work) && work!.Query.Types?.AfterId == 16 && !broker.TryClaim(out _),
                "the matching catalogue requests share the exact page selection");
            broker.Complete(work!, new ZoneReadBroker.Sample(scope, new ZoneTypesResultTypes
            {
                Kind = "types", Scope = new ZoneTypesResultTypesScope { InstanceId = scope.InstanceId, Generation = generation },
                AfterId = 16, Complete = true, Entries = new List<ZoneTypesResultTypesEntriesItem>
                {
                    new ZoneTypesResultTypesEntriesItem { Id = 17, Prefab = new ZoneTypesResultTypesEntriesItemPrefab { Index = 41, Version = 3 },
                        Name = "办公区", Category = "office", Locked = true }
                }
            }));
            await Program.MustComplete(Task.WhenAll(first.Completion, duplicate.Completion));
            var result = first.GetCurrentResult();
            var row = result["entries"]?[0];
            Program.Assert((long?)row?["id"] == 17 && (long?)row?["prefab"]?["version"] == 3 && (bool?)row?["locked"] == true &&
                JToken.DeepEquals(result, duplicate.GetCurrentResult()) && result["nextAfterId"]?.Type == JTokenType.Null,
                "registered identity and native lock stay available even without any painted cells");
            context.EnterLoading();
            Program.Assert((string?)first.GetCurrentResult()["reason"] == "SCOPE_CHANGED", "a new load invalidates the old catalogue publication");
            broker.Stop();
            await Program.MustComplete(broker.WhenIdle);
            return 4;
        }

        private static async Task<int> PaintPreflightAsync()
        {
            Program.Stage = "zone paint shape, protected cells and scoped preflight";
            var context = new WorldContextTracker("zone-paint");
            context.ObserveReady(context.EnterLoading());
            var scope = context.Read();
            var broker = new ZoneReadBroker(context);
            var dispatcher = new SnapshotCapabilityDispatcher(context, Program.ProductVersion, zoneReads: broker);
            string generation = scope.Generation.ToString(CultureInfo.InvariantCulture);
            var arguments = new JObject {
                ["scope"] = new JObject { ["instanceId"] = scope.InstanceId, ["generation"] = generation },
                ["points"] = Polygon((0, 0), (24, 0), (24, 8), (8, 8), (8, 24), (0, 24)),
                ["target"] = new JObject { ["id"] = 17, ["prefab"] = new JObject { ["index"] = 71, ["version"] = 5 } }
            };

            var invalid = (JObject)arguments.DeepClone();
            foreach (var points in new[] {
                Polygon((0, 0), (24, 24), (0, 24), (24, 0)),
                Polygon((0, 0), (24, 0), (8, 0), (8, 16), (0, 16)),
                Polygon((0, 0), (24, 0), (24, 24), (0, 0)),
                Polygon((0, 0), (257, 0), (0, 24)),
                Polygon((0, 0), (8, 0), (24, 0))
            })
            {
                invalid["points"] = points;
                bool rejected = false;
                try { using var ignored = dispatcher.BeginRead("zoning.paint.preflight", "2", invalid, null!); }
                catch (CapabilityFailure error) when (error.Code == "INVALID_ARGUMENT") { rejected = true; }
                Program.Assert(rejected && !broker.TryClaim(out _), "invalid polygons cannot enter the game thread");
            }

            using var read = dispatcher.BeginRead("zoning.paint.preflight", "2", arguments, null!);
            var reversed = (JObject)arguments.DeepClone();
            reversed["points"] = Polygon((0, 24), (8, 24), (8, 8), (24, 8), (24, 0), (0, 0));
            var clockwise = ZonePaintSelection.Create(ContractCodec.DecodeZonePaintQuery(reversed))!;
            var requested = ZonePaintSelection.Create(ContractCodec.DecodeZonePaintQuery(arguments))!;
            arguments["overwrite"] = true;
            var overwrite = ZonePaintSelection.Create(ContractCodec.DecodeZonePaintQuery(arguments))!;
            var clearArguments = (JObject)arguments.DeepClone();
            clearArguments["target"] = JValue.CreateNull();
            var clear = ZonePaintSelection.Create(ContractCodec.DecodeZonePaintQuery(clearArguments))!;

            Program.Assert(broker.TryClaim(out var work) && work!.Query.Paint is { Overwrite: false, TargetPrefabVersion: 5 },
                "the scoped capture owns the original polygon and target flags");
            var selection = work!.Query.Paint!;
            Program.Assert(selection.Contains(4, 20) && selection.Contains(8, 16) && selection.Contains(24, 8) && !selection.Contains(20, 20) &&
                clockwise.Contains(4, 20) && clockwise.Contains(8, 16) && !clockwise.Contains(20, 20),
                "concave boundaries work in both winding orders without selecting the missing corner");

            Program.Assert(requested.Decide(18, true, false, false, false, false) == "preserveExisting" &&
                requested.Decide(17, true, true, false, false, false) == "alreadyMatches" &&
                overwrite.Decide(18, true, false, false, false, false) == "changeCandidate" &&
                overwrite.Decide(18, true, true, false, false, false) == "occupied" &&
                clear.Decide(18, true, false, false, false, false) == "changeCandidate" &&
                clear.Decide(null, true, false, false, false, false) == "alreadyMatches" &&
                clear.Decide(18, true, true, false, false, false) == "occupied" &&
                clear.Decide(18, true, false, true, false, false) == "blocked" &&
                clear.Decide(18, false, false, false, false, false) == "hidden" &&
                clear.Decide(18, true, false, false, true, false) == "overridden" &&
                clear.Decide(18, true, false, false, false, true) == "updating",
                "clear is deliberate and protected states survive overwrite and clearing");

            var changed = Fact(0, 4, null, "changeCandidate");
            var preserved = Fact(1, 12, 18, "preserveExisting");
            var assessment = Assessment(selection, 88, changed, preserved);
            var later = Assessment(selection, 89, preserved, changed);
            Program.Assert(assessment.CandidateVersion?.Length == 64 && assessment.CandidateVersion == later.CandidateVersion &&
                later.Cells[0].Column == 0, "cell scan order and simulation frame do not change an equivalent preflight version");
            var occupied = Fact(0, 4, null, "occupied");
            var replacement = Fact(1, 12, 19, "preserveExisting");
            var newlyBlocked = Fact(1, 12, 18, "blocked");
            var laterGeneration = (JObject)reversed.DeepClone();
            laterGeneration["points"] = arguments["points"]!.DeepClone();
            laterGeneration["scope"]!["generation"] = (scope.Generation + 1).ToString(CultureInfo.InvariantCulture);
            var newLoad = ZonePaintSelection.Create(ContractCodec.DecodeZonePaintQuery(laterGeneration))!;
            Program.Assert(Assessment(selection, 88, occupied, preserved).CandidateVersion == null &&
                Assessment(selection, 88, changed, replacement).CandidateVersion != assessment.CandidateVersion &&
                Assessment(selection, 88, changed, newlyBlocked).CandidateVersion != assessment.CandidateVersion &&
                Assessment(clockwise, 88, changed, preserved).CandidateVersion != assessment.CandidateVersion &&
                Assessment(overwrite, 88, changed, preserved).CandidateVersion != assessment.CandidateVersion &&
                Assessment(newLoad, 88, changed, preserved).CandidateVersion != assessment.CandidateVersion,
                "the version binds grid facts, selection points, overwrite policy and load; no actionable cells means no version");
            var duplicate = Assessment(selection, 88, changed, changed);
            var partial = Assessment(selection, 88, changed);
            partial.PartialReason = "CELL_LIMIT";
            selection.FinishAssessment(partial);
            Program.Assert(duplicate.PartialReason == "SOURCE_INCOMPLETE" && duplicate.CandidateVersion == null &&
                partial.CandidateVersion == null &&
                ContractCodec.EncodeZonePaintPreflightV2(partial)["candidateVersion"]?.Type == JTokenType.Null,
                "duplicate and incomplete observations cannot produce a version");

            broker.Complete(work, new ZoneReadBroker.Sample(scope, selection, assessment));
            await Program.MustComplete(read.Completion);
            var observed = read.GetCurrentResult();
            Program.Assert((string?)observed["candidateVersion"] == assessment.CandidateVersion &&
                (string?)observed["cells"]?[1]?["decision"] == "preserveExisting" && (bool?)observed["overwrite"] == false,
                "the normal read dispatcher returns the version and its associated preflight facts");
            context.EnterLoading();
            Program.Assert((string?)read.GetCurrentResult()["reason"] == "SCOPE_CHANGED", "sending checks the original load again");
            broker.Stop();
            await Program.MustComplete(broker.WhenIdle);
            return 13;

            ZonePaintPreflightV2Assessment Assessment(ZonePaintSelection source, uint frame,
                params ZonePaintPreflightV2AssessmentCellsItem[] cells)
            {
                var result = new ZonePaintPreflightV2Assessment {
                    Kind = "assessment", Scope = new ZonePaintPreflightV2AssessmentScope {
                        InstanceId = source.InstanceId, Generation = source.Generation
                    },
                    Target = new ZonePaintPreflightV2AssessmentTarget {
                        Id = 17, Prefab = new ZonePaintPreflightV2AssessmentTargetPrefab { Index = 71, Version = 5 }
                    },
                    Overwrite = source.Overwrite, SimulationFrame = frame, Cells = new List<ZonePaintPreflightV2AssessmentCellsItem>(cells)
                };
                source.FinishAssessment(result);
                return result;
            }

            static ZonePaintPreflightV2AssessmentCellsItem Fact(int column, double x, int? before, string decision) =>
                new ZonePaintPreflightV2AssessmentCellsItem {
                    Block = new ZonePaintPreflightV2AssessmentCellsItemBlock { Index = 654, Version = 11 },
                    Column = column, X = x, Z = 4, DirectionZ = 1, Before = before, Decision = decision
                };
        }

        private static JArray Polygon(params (int X, int Z)[] points)
        {
            var result = new JArray();
            foreach (var point in points) result.Add(new JObject { ["x"] = point.X, ["z"] = point.Z });
            return result;
        }
    }
}
