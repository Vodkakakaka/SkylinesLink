# Architecture

[English](#english) | [简体中文](#简体中文)

## English

SkylinesLink connects players, their AI assistants and Cities: Skylines II. Players can use AI to understand the city, compare options and delegate gameplay. A C# game mod provides game facts, authorized actions and verifiable results. A separate TypeScript/Node.js Host serves local CLI and MCP over stdio or Streamable HTTP through the same stable Launcher. Authenticated Windows named pipes connect the Host and the game.

These examples use a built test package and a recoverable city. Public release 0.0.1 contains source only. Use Read for inspection. Saving, loading and quiet startup require Control and the player's permission for the action.

### Investigate a crowded bus line

When the player asks whether more buses would help and requests no changes, the agent should use read-only tools throughout. Resolve the capability IDs below to tool names and schemas on the current connection.

1. **Find the tools.** Call `skylines_guidance_search` with `{"query":"bus","language":"en"}` and read `transport-observation` with `skylines_guidance_get`. Search `skylines_capability_search` with `{"match":"bus","effect":"read"}`. Check `skylines_capability_describe` with `{"capabilityId":"transport.line.vehicles.get"}` before querying loads.
2. **Identify the line.** With `gameState` set to `ready`, use `instanceId` and `world.generation` from `system.context` as `scope.instanceId` and `scope.generation`. Call `transport.lines.list` with that scope and `lineOffset` set to 0. Follow `nextOffset` as needed. Check stops or direction if names overlap. Ask about a landmark only if the route remains ambiguous. Use the returned line reference. After a reload, refresh the scope and resolve the line again.
3. **Check actual service.** Compare `transport.line.settings.get` with `includeAllocation` set to `true` against `transport.line.vehicles.get` with `view` set to `load` and `vehicleOffset` starting at 0. Pass `scope` and `line` to both. Follow `nextOffset`, keeping track of sample frames. Separate scheduled fleet size, registered vehicles, observed activity and passenger loads. At a shared stop, `waitingPassengers` covers all lines there. Check `transport.stop.lines.get` before attributing a queue to one line. Keep missing observations unknown.
4. **Explain the evidence.** A full bus followed closely by several empty buses suggests checking spacing. Repeated full arrivals with people left behind support investigating capacity. A single snapshot cannot establish a morning pattern. Report what was observed, what remains uncertain and that no changes were made.

For water shortages, read `water-supply` and compare `utilities.overview.get` with `buildings.infrastructure.get` before tracing a pipe. For simulation rates, pause, bounded advance, land permits and unlocks, read `city-progression`.

### Local stdio

For an authorized profile, use the client's supported registration mechanism. The mod's **AI client setup fields** show the executable in **Command** and the ordered arguments in **Arguments**. Preserve the environment and profile. Stdio requires no HTTP port or bearer token. Check the connection with `skylines_context`. The main menu is a valid connection without a loaded city.

### Local CLI

Given an extracted test package, an authorized AI can use `Setup locate-game` to discover the verified installation and `Setup install-game` to install or update it with the game closed. Both return JSON. When the target is ambiguous, select it from verified paths or ask the player which installation to use. [Setup commands and receipts](../src/desktop/README.md#玩家首装)

These PowerShell 7 examples use profile `local` and environment `default`. For a named installation, pass `--profile NAME` and `--environment NAME` immediately after `--cli`.

Use `--cli doctor` when the fixed Launcher cannot open a session. It checks the recorded Core and the files needed to start the Host, and detects an unfinished local update. It works with the game closed and returns JSON with the verified version and Core hash, or the failure stage and a recovery step. The report can be saved from standard output for sharing. It contains no profile names, local paths, authorization data, or logs. It checks the installation only. Use the regular game and connection queries for their live status.

Check `--cli connection-status` on the installed Launcher before setting up access. Use the same `--environment` and `--profile` for every command. The result shows saved permissions and whether HTTP is configured. Confirm live access with `system.context`.

For an unconfigured environment, use `--cli authorize-local-read` for a player-approved inspection. Use `--cli authorize-local-control` only with permission to change the city and control the game. Both preserve existing grants. If status is `setup_pending`, retry the authorized first-use command. For `JOURNAL_CHECK_REQUIRED`, keep the existing records and let the matching game mod verify them during setup. Starting the game requires separate approval. Look up the original `game.launch` request to verify the result.

To change a selected profile with explicit approval, use `--cli set-local-access read`, `control` or `revoke`. Revoking access also disables HTTP. Before the first game connection, select the original profile. A running game must have a matching mod and Launcher. Only one game can be the target. If the environment has reached its 64-profile limit (`PROFILE_LIMIT`), select an existing profile.

Use `--cli reconnect` to ask the running mod to use saved permissions without applying settings drafts. Start a new client session and check `system.context`. Reconnecting never restores revoked access.

If you receive `ACCESS_UNCONFIRMED`, check `--cli connection-status` before any further change. When present, `error.observed` shows the saved profile read after the request. It cannot confirm which request changed the profile or whether the game is connected.

An explicit ordinary launch (`hideWindow: false`) can start a uniquely registered Steam installation the first time, when no native storage log exists. Quiet startup needs the native record that links the current user's data to that installation. For an approved quiet launch, set `hideWindow` and `lowPower` in `game.launch` and keep its request ID to check launch and presentation. Once the native menu is ready, inspect the Continue candidate with `saves.continue.get`. Use `saves.continue` with its current identity, `saves.reopen` for a specific save, or `game.new` for a selected map. The same CLI exposes each operation's schema and receipt lookup.

```powershell
$launcher = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.skylineslink\environments\default\launcher\SkylinesLink.Launcher.exe'
& $launcher --cli help
& $launcher --cli tools
& $launcher --cli describe saves.reopen
& $launcher --cli call skylines_context
'{"language":"zh-CN"}' | Set-Content -LiteralPath .\args.json -Encoding utf8NoBOM
& $launcher --cli call skylines_guidance_search --json-file .\args.json
@{ language = 'zh-CN'; query = '继续存档' } | ConvertTo-Json -Compress | & $launcher --cli call skylines_guidance_search --json-stdin
```

For MCP, call `skylines_capability_search` with `{"match":"saves","effect":"read"}`. Each page lists up to 12 tools exposed on this connection. Repeat with the same filters and `offset` set to the returned `nextOffset` until it is null. Use `skylines_capability_describe` with `{"capabilityId":"saves.list"}` for the full contract. These lookups work offline. An entry in the catalog describes a tool, while access and game conditions are checked when you call it.

Use `tools` to discover names, effects and revisions, and `describe` to get the exact input and output schemas. For example, `--cli tools --match saves --effect read` lists tools that match both filters. Text searches the ID, tool name and description. These commands work with the game closed. `call` accepts a tool name or capability ID and one UTF-8 JSON object up to 64 KiB. Use `--json` for a short argument, `--json-file` for a saved file, or `--json-stdin` to pass data directly from another command. Close stdin after sending the object. Input defaults to `{}` when omitted. Each delivered result is one JSON object on stdout. Read `.result.error` for a tool failure or `.error` for a CLI or startup failure. Exit code 0 accompanies `ok: true`. Code 1 reports a tool or launcher error, and code 74 indicates result delivery failed. For a game action, use its receipt to distinguish acceptance from completion. If an attempted action has an uncertain outcome, keep its original key and query the corresponding operation or launch receipt. CLI uses the same local profile, game permissions and native behavior as stdio.

On exit code 2, read `.error.code`. `INVALID_ARGUMENT_FILE` means the file could not be read within the file requirements. `INVALID_ARGUMENT_STDIN` means stdin was empty, exceeded the limit or could not be read. `INVALID_JSON` points to the UTF-8 encoding or JSON content. `INVALID_ARGUMENTS` includes schema issues in `.error.details`. These errors occur before invoking the tool.

With a city loaded, run `--cli describe economy.taxes.get` and call `economy.taxes.get` with the current `scope` from `skylines_context`. The MCP name is `skylines_economy_taxes_get`. The response gives the city and zoned tax rates, the five education tiers and the eligible products, in percent. A product tax of `0` is a configured rate. An individual `null` means the product is outside that tax category. A `null` product list means the catalogue was unavailable. The tool reads the current configuration before local policy adjustments. With the same loaded-city scope, `economy.budget.get` (MCP `skylines_economy_budget_get`) reads the native budget panel's projected income, signed expenses and net balance in currency per simulation day. Use `city.overview` for actual cash. `economy.loan.get` (MCP `skylines_economy_loan_get`) returns the current principal, credit limit and interest. Pass an optional `targetPrincipal` for an offer. It separates the target, quoted principal and expected amount borrowed or repaid. A target of zero requests a full repayment quote.

With a Control connection, use `economy.loan.set` (MCP `skylines_economy_loan_set`) to set one total principal. Quote the target first, then pass the current and desired principals with the same city scope and a new submission key. Use `operations.get` with that key to check the observed principal after the game processes the request. If the result is unknown, look up the original operation and read the current loan before deciding how to proceed.

Use `economy.parking.get` (MCP `skylines_economy_parking_get`) with the current scope and an exact road or facility reference. Each group reports the observed fee range, closed lanes and lanes awaiting an update. Road sides follow the native segment direction. `feeSource` identifies the building or district the game consults for the observed lanes. For a border road, the source is the district on that side. Other roads can also cite an overlay district. A mixed or unconfirmed source retains the observed fee range. Zero is free. An empty group list means there are no published parking lanes for the selected object.

To adjust one rate, use `economy.taxes.set` (MCP `skylines_economy_tax_set`) with a Control connection, the current city scope, the expected and desired percentages, and a new submission key. Choose the city, an area, one residential education level, or one eligible product within its taxable area. Check `operations.get` with the original key for the actual normalized setting. Its product rate arrays use the same order as `resourceNames`. A confirmed rate change describes the setting, while fiscal results develop over simulation time.

Use `city.demographics.get` (MCP `skylines_city_demographics_get`) with the current `scope` to read the latest native households, age, education, residential capacity and job counts. The three sources publish independently. Housing `marketVacancyBalance` counts capacity minus renters for homes on or entering the market and may be negative. Education buckets 0–4 match the game's education levels. The native unemployment figure uses eligible residents and employees with local jobs. Use workplace and trip observations to verify attendance.

Use `city.policies.get` (MCP `skylines_city_policies_get`) with Read to list the current city's native policies. Pass the active `scope` and `offset: 0`, then follow `nextOffset` until it is null. Include a current `district` from `districts.list` to read the policies that apply to that district or overlay. Each page carries the simulation frame, exact policy references, locks, exclusive groups, and native slider values and ranges. With Control, `city.policies.set` changes one policy. For a district policy, put the matching district reference in `target.district`. Pass the current and desired state and the active peer it will replace, or null if the group has no change. Check the confirmed configuration by the original operation key. Read actual city effects separately.

Use `economy.services.budget.set` (MCP `skylines_economy_service_budget_set`) with Control to set the configured budget of one unlocked, adjustable public service. Select the exact service from `economy.services.get` and pass its current percentage and a target between 50 and 150. The original submission key identifies the configured percentage. Read service performance and the city’s budget separately as the simulation updates.

Use `economy.services.get` (MCP `skylines_economy_services_get`) for the native service budget directory. It returns the current budget and efficiency percentages, along with locks and adjustability. Pass the selected `servicePrefab` from that directory to read the city's configured fees and native limits for that service. A rate of zero means free service and a null rate means the configuration was unavailable. For parking and transport fares, use the corresponding scoped tools. With a Control connection, `economy.services.fee.set` (MCP `skylines_economy_service_fee_set`) changes one eligible citywide fee. Pass the service and resource from the fee list, its current rate and the target rate. Use the original submission key to check the actual configured rate, which follows the game's single-precision representation.

For a save workflow, first call `skylines_context`. At the main menu, read `saves.continue.get` to inspect the native Continue candidate, `saves.list` to find a particular save, or `game.maps.list` to find a new-game map. Choose the matching operation based on the requested outcome and the returned facts. Read the original operation receipt to verify native completion and the target city becoming ready. Then refresh `skylines_context` before referring to city objects. Use the receipt state to track the operation and the current loading generation to scope object references. For an original submission key, describe `operations.get` and pass its `submissionKey` selector. `game.launch.get` queries a launch request by its original ID. An unreadable receipt has an unknown outcome. Keep the original ID for follow-up.

The launch and lookup commands return the same receipt. Immediately after creation, window attachment can still be unconfirmed. If the receipt records a visible startup window or cannot confirm attachment, keep that request ID. The launch observation can report an unverifiable show event, changed window conditions, failed window transfer, or timeout. After connection, `game.launch.presentation.get` reads the current window and presentation state, including any attachment issue the game observed. Use `game.launch.release` on the same ID when the player asks to take over.

`GAME_ALREADY_RUNNING` means a Cities2 process already exists. Check the current game or wait for it to exit. `GAME_TARGET_UNVERIFIED` means the Launcher could not identify a single registered Steam installation for the current user. `GAME_LOCAL_MOD_REMOVED` means the selected data directory contains a local removal record and the mod needs to be restored from the installer. Each check takes place before a new process is created.

`LAUNCH_NATIVE_HIDE_UNAVAILABLE` means the Launcher could not verify native hidden startup for the installed Unity player, so it recorded the request before creating a game process. A verified fatal startup dialog can be closed by the Launcher. Use the original receipt to check the resulting process state.

### Local Streamable HTTP

HTTP requires an explicit grant for the selected profile. The mod exposes it under **Local HTTP access**. **Keep current access** preserves that profile’s HTTP setting when applying other permissions. Run the installed Launcher with `--profile local --http-port 32731`, substituting your profile and available port. Add `--environment` for a named installation. Configure the client to use `http://127.0.0.1:32731/mcp` and set its bearer credential to that profile’s `externalHttpToken` from the private environment’s `connection/authorization.json`. Keep this credential in the client’s private credential settings.

During normal game shutdown, the same HTTP endpoint allows explicit history reads for up to 15 seconds. The next Launcher waits for a verified previous instance to release that same port within the original deadline. Updating or disabling the profile’s HTTP grant closes its idle listener.

For exit code 5 (port in use) or 7 (Windows denied the bind), retry with an available port in both the Launcher and the client URL. For code 6, verify the selected profile and its HTTP grant. Retrying a connection does not authorize a permission change. Code 8 means a verified previous instance began shutting down but the port is still unavailable. Wait for it to stop or change the port in both places. Code 3 is another Host startup failure, including discovery and authentication failures. The Launcher lifecycle has been verified with isolated Windows processes.

The neutral Contracts assembly defines shared values and wire contracts. Application owns use cases, operation state and domain rules. Infrastructure implements persistence, environment leases and release binding. Mod owns the authenticated game endpoint and composes it with game-thread adapters and the game's lifecycle. The Host handles protocol and client presentation rather than implementing game rules. Generated contracts keep both languages aligned.

Reads, previews and writes have distinct paths. Game facts preserve identity, source, scope and freshness. The mod reuses existing actions and adds domain capabilities where a play scenario needs them. Complex work composes independently verifiable actions under one operation authority. Each action has a stable identity and its own outcome. Tasks and views derive from the same facts.

MCP returns game facts in a form clients can use directly. Each native load establishes a fresh generation and reports the save asset when verified. Earlier entity references and quotes expire at the load boundary. Clients can resume from recorded task IDs, submission keys and save evidence, then confirm facts in the current load. The client owns chat history, general memory and planning decisions.

The intended game UI has a Planning & Activity entry for longer plans/history and a Quick Tools entry for explicit player selection, regions and annotations. Public AI guidance is retrieved by task and version. Player preferences come from the current task. Background AI must not take the player's input, active tool, selection or camera.

Start from the player’s expected result and use the simplest path that preserves native rules, lifetime and failure behavior. Apply this to existing code and planned work. Work and results have explicit owners, finite capacities and real cleanup lifetimes. Backpressure covers actual processing and IO, not just the caller's wait. Performance acceptance measures the game and all owned processes together. Game rules, funds, unlocks and native validation remain authoritative.

**Current implementation.** Foundation components, bounded connections, durable operations, history and desktop entry points. The Host serves complete tool schemas in bounded MCP catalogue pages and provides four local tools for finding and reading bilingual guides and capability contracts. The task admission tools use Control permission and a write context issued for the requested loading generation. Creation records the stated goal and original source in the mixed journal. A task whose city ID was unknown at creation keeps its original instance and generation for goal revisions. Read permission and the original submission key recover the creation decision from the active authority or an explicitly requested published checkpoint. Goal pages read a fixed revision from the same source even after later revisions are recorded. Stop uses its existing Control lane and keeps native work under its own lifecycle. Task execution, complete game actions, the knowledge index, game UI, player installation and in-game acceptance remain in development.

The module-runtime read port shares one bounded native capture and publishes separate immutable pages under the current profile identity. It retains loader facts without retaining native objects, and distinguishes a complete observation from a bounded prefix and missing fields. Consumer cancellation, actual capture completion, retained observations and output ownership have separate lifetimes. The ordinary mod connection returned bounded module observations in a native new-city fixture through both tested MCP protocol versions. An unconfigured runtime returns unavailable. Complete installed inventories, provider adaptation, normal-user operation and full performance acceptance remain pending.

`skylines_zoning_cells_get` reads a rectangle of the current city, selected by cell centers on the XZ plane. Use a current `scope` and bounds up to 256 metres per axis. It reports the cell's block and slot, center, block-facing direction, occupancy and update flags. Type IDs refer to the returned `zoneTypes` for this observation. Names appear once per type. Replies cover up to 64 cells and identify partial coverage explicitly. These are current grid observations. Changes to zoning and evidence of growable lots have separate requirements.

Pass the `block` references from cell reads or paint preflight to `zoning.lots.get` in the CLI or `skylines_zoning_lots_get` in MCP. Each response covers up to eight blocks and 64 vacant-lot candidates from the simulation, with actual corners, size, use and the road edge when known. Treat `refreshPending` as a reason to observe again. An `observed` block with no lots and no partial reason has no current candidates. Building growth and operation require their own observations.

To find buildings that fit one vacant lot, use `zoning.lot.assets.list` in the CLI or `skylines_zoning_lot_assets_list` in MCP. Pass its `scope`, `block` and the lot's `column`, `row`, `widthCells`, `depthCells` and `zoneType`. Start with `page: null`, then pass `next` as `page`. The page shows level-one assets in the active spawn group that fit the measured footprint and height, along with theme, lock and content facts. Corner access affects native preference. Demand and actual growth are observed separately.

Pass the current `scope` to `city.demand.get` in the CLI or `skylines_city_demand_get` in MCP for citywide building demand. Residential scores are split by density. Residential, commercial, industrial and office scores use a 0–100 scale. `storageBuildingIndex` uses the game's own scale. `null` marks a missing or out-of-range value. The simulation frame shows when the scores were read. Individual source update times are unknown, and growth on a particular lot also depends on local conditions.

Recheck a previously observed lot with `zoning.lot.buildings.get` in the CLI or `skylines_zoning_lot_buildings_get` in MCP. Use the original `scope`, `block`, five `lot` locator fields and `corners` in their original order at the top level. The read returns up to 16 buildings whose declared footprints overlap the lot in the native static object index. It includes building references, base elevation, construction state and known road references. `SITE_CHANGED` means the current block no longer matches the original geometry. Compare observations over time to establish that a building appeared. Use `buildings.inspect` to follow up on an exact building; service and occupancy require separate evidence.

Use `assets.placement.resolve` with the current `scope` and a previously observed canonical `nativeId` to recover an asset reference after loading a save. Use the returned `asset` in the relevant preflight and check its current lock state. For new asset discovery, use `assets.placement.list`.

Pass the current `scope` and exact `building` reference to `buildings.infrastructure.get` in the CLI or `skylines_building_infrastructure_get` in MCP. `LINKED` confirms that the stored road edge is live and lists the building in its reverse references. Use the edge reference for lane and route follow-up. Read electricity, fresh water and sewage separately. Compare `wanted` and `fulfilled` within the same service. Positive demand with lower fulfillment shows a shortfall in the sampled values. The native connection flag and a zero demand sample need separate interpretation. The capture frame records when the fields were read; the last service update frame is unknown.

For a city-wide check, pass the current `scope` to `utilities.overview.get`. The result includes available generating capacity, demand, fulfilled demand and outside electricity flows in kW, battery charge and capacity in kWh, and water and sewage rates in cubic metres per game month. Each source publishes on its own schedule. Compare samples over a simulation window to diagnose ongoing shortfalls. Use the building query and network evidence to locate a shortfall.

Pass a current `scope`, exact `edge` reference, and `service` to `utilities.edge.get` to compare flow, capacity and native flags at the two ends of a road or standalone utility line. Positive values travel from the physical start toward the physical end. An edge can serve connections between its ends, so compare the two observations individually. Both port values are null when the edge has no native registration for that utility network. An unavailable port reports its specific reason.

Use `utilities.outside.list` with `scope`, `outsideNetwork` and `afterNodeIndex: null` to find external electricity or water connections. Continue with `nextAfterNodeIndex`. Each physical contact reports actual import and export, and the water page also reports sewage export. Use the returned node with `network.node.get` and follow the local edges to compare their capacity with measured trade.

Use `industry.resources.get` with `scope` and `resourceName: null` to discover the resources shown by the city's production panel. Pass an exact name from the response to reread that resource. The result includes inventory, smoothed daily production and processing use, estimated capacity, and the daily outside inventory trade balance in native resource units. A positive balance denotes net exports. The balance reflects the game's inventory adjustments at outside connections. Each source updates on its own schedule.

Use `workplaces.get` with an exact building and current scope to find its employers. Pass the selected employer to the same tool to read current assignments, education and presence.

For an exact trip to the current employer, `workTravel` can cite a live pedestrian lane or the vehicle the resident has already boarded. A vehicle record can include its current native transport line. Read successive observations to verify a transfer or arrival.

Pass the employer reference as `company` to `industry.company.get` with the same `scope` and `building`. Its recipe preserves the two input slots and output, along with stock levels. Costs describe the current and last closed accounting periods. If the company moves, refresh the employer list at that building.

Pass the same references and `offset: 0` to `industry.supply.get` to read supplier search, queued pickups and owned purchasing trucks. The trucks report their current target, path state, load and pickup plan. Continue with `nextOffset`. The queues can change between observations, so use each page's simulation frame when comparing results.

Pass the matching `scope` and building reference as `facility` to `utilities.facility.get` for equipment-level readings. It returns the equipment present on the building, including local power output, battery storage and signed charge flow, registered transformer capacity and low-side net flow, water supplied, and sewage treated or purified. Positive battery flow means charging. Positive transformer net flow is toward the low-voltage network. An unavailable equipment reading preserves the other items in the response.

Use `buildings.service-status.get` with the same scope and building to read the applied inactive and emptying policies and whether the building qualifies for each normal game action. Set `includeStorage` to true for garbage or body counts, storage capacity and per-simulation-day processing rates. Compare amounts for the same building across capture frames to observe stock changes. Set `includeOccupancy` to true for the current student or patient roster count and capacity including active upgrades. Use separate arrival evidence to verify on-site or district service. Each measurement has its own value or reason.

Use `buildings.search` to find building references within a world-coordinate box. The static object index matches three-dimensional bounding boxes, including objects with an origin outside the requested box. Use `buildingType` to filter by a registered facility function. For example, `education` finds schools and `healthcare` finds clinics and hospitals with the native healthcare facility component. Pass a returned `building` and `scope` to `buildings.service-status.get` with `includeOccupancy` to read the roster and capacity. A query returns up to 16 matches from one capture frame. If a limit produces `partialReason`, reduce the search area and deduplicate exact references within the same loading scope. Verify service coverage and actual arrivals separately.

Use `districts.list` to find districts in the loaded city by native name and available center. Choose `district` or `overlay`, start at offset zero and follow `nextOffset`. Each page reports its own sample frame. Districts with the same name retain separate references. A center helps identify a district. Actual boundaries and eligibility follow their own observations.

Use `transport.lines.list` with the current `scope` and `lineOffset: 0` to find registered transport lines. Follow `nextOffset` for more entries. Pass a returned `line` and the same `scope` to `transport.line.waypoints.get` with `waypointOffset: 0`. Read the ordered entries to see repeat stops, unconnected points and missing evidence. The incoming and outgoing lanes show the native pathfinder’s targets and curve positions when available. Active and scheduled describe the line configuration. Dispatch and arrivals require their own observations.

Use `transport.line.modes.list` with `modeOffset: 0` to check native passenger and cargo modes and their unlock states. Each mode has a registered count and up to four exact asset references, with their lock states and native snapping distances in meters. Follow `nextOffset` for more modes. For more assets on the same mode page, keep `modeOffset` and advance `lineAssetOffset` by four until each needed mode's count is covered.

Use `transport.route.preflight` with a current `lineAsset`, `service`, and the ordered `stops` from `transport.stops.list`. Repeated visits remain separate. The last stop connects back to the first. Each row reports its native qualifications and distance to the next stop when both positions are available. `nextRepeatsStop` matches the full stop reference at the next slot, including the wrap to the first stop and slots with unknown coordinates. `nextMeetsMinimumDistance` compares the result with the minimum for the selected line asset. An unknown position yields null. Inspect the actual line segments for computed paths.

For an existing line, `transport.line.segments.get` with `segmentOffset: 0` returns the directed links. Pass a returned `segment` to `transport.segment.path.get` with `page: null`. Continue with `page.offset` set to `nextOffset` and `page.pathRevision` set to the returned `pathRevision`. If you get `TRANSPORT_PATH_CHANGED`, discard the assembled pages and restart. The revision tracks the native buffer and its observed path state. A path whose ready positions no longer match the current endpoints reports `stale` and retains its observed elements. Use `transport.stop.lines.get` with an exact `stop` and `routeOffset: 0` to find registered lines and waypoint slots. Keep the current `scope` for every call.

Use `transport.line.vehicles.get` with an exact line, the current scope and `vehicleOffset: 0`. Set `view: "selection"` to read the independent primary and secondary model selections. Set `view: "registered"` to read current line vehicles, their activity, native path state and exact target. A stop is reported when the target is a confirmed waypoint on that line. With `view: "load"` the same page includes onboard passengers or resource units and the capacity of the full confirmed vehicle layout. An unavailable load retains a reason and the other vehicle facts. Follow `nextOffset` for each view. Activity such as testing and vehicle return describes the current simulation state. Confirm service at a stop with arrival observations.

`transport.lines.list` returns a route's native red, green, blue, and alpha channels when the game records a color. Use `transport.line.settings.get` with the same line and scope for its active state and schedule, its most recently computed passenger fare, and the current ticket and vehicle-count policy sliders. The configured adjustment and the effective fare can differ while the simulation updates. Cargo lines have no passenger-fare control in the native interface. Set `includeAllocation` to `true` to verify a complete route and read the vehicle count and range shown by the native allocation panel. Use `transport.line.vehicles.get` for registered vehicles. Actual dispatch and arrivals require separate observations.

With Control, use `transport.line.service.set` to change the line's active state or its schedule. Pass the current `scope`, exact `target.line`, and a submission key containing the `writeContextId` from `tasks.context.issue` and a unique `requestId`. For `target.kind: "activation"`, map the current active flag to `active` or `inactive` in `expected` and set `desired`. For `target.kind: "schedule"`, use `day`, `night`, or `dayAndNight` for both fields. Use `operations.get` with the original submission key to check the applied setting. Check dispatched vehicles and arrivals through the line and stop reads.

With Control, set the configured vehicle count with `transport.line.vehicle-count.set`. Use `transport.line.settings.get` with `includeAllocation: true`, then pass the same scope and line with `expectedCount`, `desiredCount`, and a submission key. Look up the original key to confirm the applied policy and its effective interval for the route used at submission. Read current settings again after a route change. Vehicle registration and dispatch have separate observations.

With Control, set one passenger line's fare through `transport.line.fare.set`. Pass the current `scope` and exact `target.line`. Use the ticket policy's active adjustment as `expectedAmount`, or 0 when the policy is inactive. Set `desiredAmount` in whole currency units within the current range, with 0 for free service. Get a submission key and check `operations.get` with that same key. The receipt confirms the configured fare. Read the line settings again as the simulation advances to check the effective fare. If the player's line panel is selecting that same line, the write reports a selection conflict.

To change a line color, start with the current line reference and color from `transport.lines.list`. With Control, send the observed RGBA channels as `target.expected` and the new channels as `target.desired` to `transport.line.color.set`. Each channel ranges from 0 to 255. Use the original submission key with `operations.get` to read the observed line color and the registered and matching vehicle counts at readback. Unavailable counts are null, and the line color can still be present.

To delete a specified line with Control, pass its current `scope`, `target.line`, and `submissionKey` to `transport.line.delete`. The game removes the line and its owned route elements. Check `operations.get` with the same key for any remaining elements or missing stop and shared-line links. If cleanup is uncertain, use the current line and stop reads to resolve it before taking another action.

Use `transport.outside.list` with the current scope and `offset: 0` to find registered road, rail, air and ship connections. Continue with `nextOffset`. Pass a returned network node to `network.node.get`, or a connection marked `lineStop` to `transport.stop.lines.get`. Verify actual movement and freight transfers on the resulting routes.

Use `transport.stops.list` with the current scope and `stopOffset: 0` to find line-based transport stops. Each page provides exact stop references, installed mode and service, positions, station facility, and available waiting counts. Group stops by the returned facility when examining a hub. Follow `nextOffset`. Use a returned stop reference with `transport.stop.lines.get` to verify registered routes and waypoint slots. `access` shows the native pedestrian lane, other lane, or spawn anchor for this stop. An anchor can help locate where to inspect the network. Verify the full walking route and the transfer separately. `boarding` reports the vehicle currently boarding passengers or handling freight at that stop, after checking its native target and flags. `none` means the native stop slot is empty. A single sample does not record completed boarding, unloading or a round trip.

Use `transport.taxi.stands.list` with the current scope and `standOffset: 0` for taxi stands. Each page reports waiting passengers, the computed starting fare, and the stand's current vehicle request when it can be verified. Follow `nextOffset` for more stands. Check vehicle arrival separately from the request and registration counts.

Use `buildings.service-districts.get` on an exact building with `districtType` set to `district` or `overlay`. Start at offset zero and follow `nextOffset` to inspect up to 16 native assignment slots per capture. A null total means the selected roster is absent. Zero means it exists with no entries. A null district keeps a slot whose reference could not be verified. Use the returned district references with `objects.name.get`. Garbage transfer, service coverage and actual arrivals are separate operational observations.

With Control, `buildings.service-district.set` adds or removes one exact district for one facility without opening the facility panel. Submit the current load scope, both entity references, the district type, the observed membership as `expected`, the desired membership and a submission key. The game rechecks the target and observed membership. Conflicts include the player editing the same facility. Other assignments retain their current values. Read the result through `operations.get` with the original key, then use the roster and operational observations to check the effect.

Use `buildings.garbage-transfers.get` with the exact facility and `fleet` set to `owned` or `visiting`. Each page inspects up to 16 native roster entries and reports the current destination, path status, carried garbage and planned pickup. To verify unloading and receipt, compare stock at both facilities across frames and check the unloading evidence.

With Control, use `buildings.service-policy.set` to change one policy, `inactive` or `emptying`. Supply the same scope and building, the observed value in `expected`, the requested value in `desired`, and a submission key. Query `operations.get` with that key for admission and applied policy evidence. Observe stock separately to track emptying.

`skylines_zoning_types_list` discovers registered player zoning types even on an unpainted map. Begin with the current `scope` and `afterId: null`, then follow `nextAfterId` for pages of up to 16 entries. Each entry includes a type ID, exact prefab reference, use category and current native lock. The ID matches `zoneType` in grid reads from the same load. Pages reflect the current catalogue and clear on a load change. An unlocked type still needs a site check before painting.

`skylines_zoning_paint_preflight` assesses a simple XZ polygon against the current grid, including cell centers on its boundary. Supply ordered `points` and the chosen type's `id` and `prefab` in `target`. Use `target: null` to assess clearing. The result lists proposed changes, existing uses to preserve, cells that already match, and protected cells. A complete assessment with eligible changes includes a `candidateVersion`. `partialReason` explains incomplete coverage.

Submit the original preflight input as `selection` to `zoning.paint` in the CLI or `skylines_zoning_paint` in MCP. Include the returned `candidateVersion` and a `submissionKey` from the current write context. The game checks the live grid and player preview before applying. Use `operations.get` with that same key to confirm the applied cells. Cell readback and lot refresh are separate observations.

The operation query uses one public tool for live facts and explicitly requested durable history. An active authority serves its published checkpoint. Offline operations and tasks share the pinned Launcher's history command, the environment lease and one complete checkpoint read per request. The Launcher verifies the Read grant and profile instance, then selects the requested operation or bounded task result. Both paths preserve the actual checkpoint format and original identities. The Host binds the first verified subject for subsequent queries.

Operations and tasks share one dual-bank journal. The writer validates the current format, root, banks and records through the same open file. A retired or damaged journal is left untouched, and reads report unavailable coverage when recovery is incomplete. The publisher writes one checkpoint format, omits empty record groups and preserves the original keys and sources.

City overview reads population, treasury balance, selected simulation speed and the game clock on demand. All four groups were read in a bounded native new-city fixture through both tested MCP protocol versions. Each group reports unavailable values and unknown refresh times explicitly. The clock comes from current ECS components and public time functions. Pause causes and actual simulation throughput remain unobserved.

The building read uses that existing deferred request path: Application owns the bounded request and value projection, the Mod captures native facts on the game thread, and the single sender rechecks the current context and Read permission. It reads one exact object and at most 16 entries from each of three direct relation buffers, without a city scan, retained native views or an asset cache. Information-panel selection has its own scope witness from the native published-change signal; the witness owns only its subscription and proof, and cannot certify a previous load's cache. Missing selection proof does not disable exact-reference reads. A view or read does not invoke selection refresh, change tools or start construction. Local bounds and metadata have narrower meanings than world geometry, a quote or operational evidence. Exact-reference and published-selection reads have passed a bounded native fixture; that evidence does not establish general object coverage or simultaneous player/AI construction.

Planned city blueprints can keep a coarse overall structure and refine the area needed next by default; other explicitly requested areas can also be detailed within the available budget. Detail levels are not fixed. Blueprint revisions, accepted execution segments, built facts and current suitability have separate meanings within the existing task/operation model. Reviewing an obsolete temporary facility or whole district must use current evidence and honor the task’s continuity requirements, including disclosed interruption and recovery steps when rebuilding on the same site; opening or closing a view does not start, cancel or retain native work by itself. These planning and UI capabilities remain unfinished.

## 简体中文

SkylinesLink（天际互联）连接玩家、AI 助手与《城市：天际线 II》。玩家可以借助 AI 了解城市、比较方案和委托操作。C# 模组提供结构化游戏事实、获准的游戏操作和可核对的回执。独立 TypeScript/Node.js Host 从同一稳定 Launcher 提供本机 CLI 和 MCP 的 stdio、Streamable HTTP，通过认证的 Windows 命名管道与游戏连接。

以下示例使用已构建的测试包和可恢复的测试城。公开的 0.0.1 只提供源码。只查情况用 Read。保存、读档和静默启动需要 Control，执行前还要确认玩家已委托相应操作。

### 只读排查公交拥挤

收到“加车有没有用，先别改线路”时，Agent 全程只读。下文用能力 ID 表示操作，工具名和参数以当前连接返回的契约为准。

1. **找方法和工具。** 向 `skylines_guidance_search` 传入 `{"query":"公交","language":"zh-CN"}`，用 `skylines_guidance_get` 读取 `transport-observation`。向 `skylines_capability_search` 传入 `{"match":"公交","effect":"read"}`，再向 `skylines_capability_describe` 传入 `{"capabilityId":"transport.line.vehicles.get"}` 核对载客查询。
2. **认准线路。** 确认 `system.context` 返回 `gameState` 为 `ready`，用 `instanceId` 和 `world.generation` 填写 `scope.instanceId` 和 `scope.generation`。调用 `transport.lines.list` 时传入该范围，将 `lineOffset` 设为 0，按需沿 `nextOffset` 续查。重名时核对站点或方向，仍有歧义才用地标向玩家澄清。使用返回的线路引用。读档后重新获取范围并定位线路。
3. **查实际运营。** 用 `transport.line.settings.get` 读取配置，令 `includeAllocation` 为 `true`。用 `transport.line.vehicles.get` 查车辆，令 `view` 为 `load`、`vehicleOffset` 从 0 开始。两次都传 `scope` 和 `line`。沿 `nextOffset` 续读，留意采样帧。分开核对配置车数、登记车辆、实际活动和载客量。共站的 `waitingPassengers` 是全站候车总量，先用 `transport.stop.lines.get` 核对服务该站的线路。读不到的值保持未知。
4. **解释判断。** 一辆满载、紧跟着的车却很空，值得先查发车间隔。连续多班满载且仍有人滞留，才有更强的依据考虑运力。一次快照无法说明每天早高峰的情况。向玩家说明看到的现象、还缺的证据和本次没有改动线路。

缺水时查 `water-supply`，先比较 `utilities.overview.get` 的全城供需和 `buildings.infrastructure.get` 的建筑接入情况，再定位管线。模拟速率、暂停、限帧推进、购地许可和解锁条件见 `city-progression`。

### 本机 stdio

已有授权时，通过目标客户端支持的方式注册服务。模组的**AI 客户端接入字段**中，**启动程序**对应可执行文件路径，**参数**按顺序逐项传入，保留原环境和连接名称。stdio 无需 HTTP 端口或访问令牌。用 `skylines_context` 核实连接。停在主菜单时可以已连接但未加载城市。

### 本机 CLI

对已解压的测试包，获准的 AI 可以先用 `Setup locate-game` 核对目录，游戏关闭后用 `Setup install-game` 安装或更新。两条命令均给出 JSON。目标有歧义时，先依据已确认的路径选择，仍无法确定时再向玩家确认。[安装命令及回执](../src/desktop/README.md#玩家首装)

以下 PowerShell 7 示例使用连接 `local` 和环境 `default`。使用其他连接或环境时，采用对应固定 Launcher，在 `--cli` 后先传 `--profile NAME` 和 `--environment NAME`。

固定 Launcher 无法打开会话时，可用 `--cli doctor` 检查活动 Core、Host 启动文件和未完成的本地更新。命令在游戏关闭时也可执行，输出已核版本与核心清单哈希，或故障阶段与恢复操作。需要分享时可把标准输出保存为 JSON。报告只记录安装检查结果，略去档案名称、本机路径、授权信息和日志。游戏与连接的活动状态由原查询工具提供。

先用固定启动器的 `--cli connection-status` 查看所选档案的已存权限和 HTTP 配置。各条命令沿用同一组 `--environment` 和 `--profile`，用 `system.context` 核实实际连接。

首次配置时，玩家只委托查询就用 `--cli authorize-local-read`。玩家明确允许修改城市和控制游戏时才用 `--cli authorize-local-control`。两个命令都会保留已有授权。状态为 `setup_pending` 时可按原委托重试首次配置。若返回 `JOURNAL_CHECK_REQUIRED`，保留原记录，由匹配的游戏模组在首次配置时核验。启动游戏另需玩家委托，结果按原 `game.launch` 请求回查。

按玩家明确委托调整所选连接时，用 `--cli set-local-access read`、`control` 或 `revoke`。撤销权限会同时关闭 HTTP。首次成功连接游戏前，只能调整初始档案。游戏已打开时，需确认只有一个游戏实例，加载的模组与固定启动器匹配。若当前环境已保存 64 个档案（`PROFILE_LIMIT`），请选择已有档案。

用 `--cli reconnect` 让运行中的模组按已保存的权限重连。该命令保留设置草稿和撤权状态。随后新建客户端会话并检查 `system.context`。

收到 `ACCESS_UNCONFIRMED` 时，先用 `--cli connection-status` 核对已保存的权限，再决定是否需要调整。回执中的 `error.observed` 仅在回读成功时提供，无法据此判断是哪次请求修改了权限，也无法证明游戏已经连通。

还没有原生存储日志时，明确发起普通启动（`hideWindow: false`）可使用唯一核实的 Steam 安装。静默启动要求原生记录能对应当前用户数据和游戏安装。获准静默启动时，在 `game.launch` 中启用 `hideWindow` 和 `lowPower`，保留请求 ID 回查进程和呈现状态。原版主菜单就绪后，用 `saves.continue.get` 查看继续游戏的候选。按玩家意图使用该候选的当前身份调用 `saves.continue`，用 `saves.reopen` 加载指定存档，或用 `game.new` 在选定地图新建。参数契约和回执查询也从同一 CLI 获取。

```powershell
$launcher = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.skylineslink\environments\default\launcher\SkylinesLink.Launcher.exe'
& $launcher --cli help
& $launcher --cli tools
& $launcher --cli describe saves.reopen
& $launcher --cli call skylines_context
'{"language":"zh-CN"}' | Set-Content -LiteralPath .\args.json -Encoding utf8NoBOM
& $launcher --cli call skylines_guidance_search --json-file .\args.json
@{ language = 'zh-CN'; query = '继续存档' } | ConvertTo-Json -Compress | & $launcher --cli call skylines_guidance_search --json-stdin
```

通过 MCP 调用 `skylines_capability_search`，例如传入 `{"match":"存档","effect":"read"}`。每页最多列出当前连接的 12 个工具。保留筛选条件，将返回的 `nextOffset` 作为下一页的 `offset`，直到返回 null。再向 `skylines_capability_describe` 传入 `{"capabilityId":"saves.list"}` 查看完整参数。这两步在游戏关闭时也可用。目录说明工具的用途，实际操作还需核对权限和游戏条件。

用 `tools` 发现工具名、读写类型及修订，用 `describe` 取得完整输入输出 schema。游戏关闭时仍可查询。用 `--cli tools --match 存档 --effect read` 可按能力 ID、工具名和说明筛选读取工具。`call` 接受工具名或能力 ID，参数为一个至多 64 KiB 的 UTF-8 JSON 对象。短参数用 `--json`，已有文件用 `--json-file`，从前一步程序结果取参数时用 `--json-stdin`。写入完整对象后关闭标准输入。省略输入选项时使用 `{}`。完整结果在标准输出返回一个 JSON 对象。工具失败时读 `.result.error`，CLI 或启动失败时读 `.error`。退出码 0 对应 `ok: true`。退出码 1 表示工具或启动器出错，退出码 74 表示结果传输失败。游戏动作是否完成以原回执为准。写入结果不确定时，保留原键并先查对应的操作或启动回执。CLI 与 stdio 使用同一个本机连接、游戏授权及原生操作路径。

退出码为 2 时查看 `.error.code`。`INVALID_ARGUMENT_FILE` 表示未能按要求读取文件。`INVALID_ARGUMENT_STDIN` 表示输入为空、超限或无法读取。`INVALID_JSON` 表示编码或 JSON 内容无效。`INVALID_ARGUMENTS` 的 `.error.details` 给出不符合契约的位置。这些错误均发生在调用工具前。

城市载入后，用 `--cli describe economy.taxes.get` 查税率接口，再带 `skylines_context` 返回的当前 `scope` 调用 `economy.taxes.get`。MCP 工具名是 `skylines_economy_taxes_get`。结果按百分比返回全市、各用地、五档学历和应税产品的设定值。产品税率 `0` 是当前设定，单项 `null` 表示该产品不属于对应税区，产品表整体为 `null` 表示目录暂不可用。此处读取的是地区政策修正前的配置。沿同一代次调用 `economy.budget.get`（MCP `skylines_economy_budget_get`）可查看预算面板按模拟日折算的收入、负向支出及净额，实际现金请读 `city.overview`。用 `economy.loan.get`（MCP `skylines_economy_loan_get`）读取当前本金、信用上限和利息。传入 `targetPrincipal` 可询价，返回目标、原版核准的报价本金和预计借还差额。目标为 `0` 时询问能否全额偿还。

Control 连接可用 `economy.loan.set`（MCP `skylines_economy_loan_set`）调整贷款总本金。先询价，再带同一存档的 `scope`、读到的原本金、目标本金和新提交键操作。用原键查询 `operations.get`，核对游戏处理后实际读到的本金。结果未知时，先回查原操作和当前贷款，再决定后续操作。

用 `economy.parking.get`（MCP `skylines_economy_parking_get`）查询确切道路或设施的停车收费，带当前 `scope` 和该对象的引用。每组分别给出可用车道的收费范围、禁停车道数和待更新车道数。道路侧别沿原生区段方向。`feeSource` 返回计费采用的建筑或地区引用。边界道路只采用该侧普通地区，其他道路可同时引用叠加地区。混合或未确认来源仍保留已观察费率。金额为 0 时免费，分组列表为空表示所选对象没有已发布的停车车道。

调整税率时，用具备 Control 的连接调用 `economy.taxes.set`（MCP `skylines_economy_tax_set`），带当前存档的 `scope`、读到的原值、目标百分比和新提交键。一次选全市、一个税区、一档住宅学历或某税区的一项应税产品。用原提交键调用 `operations.get`，核对原版归一化后的设定。回执中的产品税率数组按 `resourceNames` 对齐。实际财政变化随模拟推进。

用当前 `scope` 调用 `city.demographics.get`（MCP `skylines_city_demographics_get`），读取原生家庭、年龄、学历、住宅容量和岗位。三类来源独立更新。住宅 `marketVacancyBalance` 是上架或待上架住宅的容量减登记住户，保留负值。居民学历及岗位要求按游戏等级 0–4。原版失业率使用可工作居民及有本地岗位的居民，实际到场沿雇主名册与行程核对。

Read 连接用 `city.policies.get`（MCP `skylines_city_policies_get`）读取当前城市的原版全城政策。传入当前 `scope`，从 `offset: 0` 开始，按 `nextOffset` 翻页。要查看地区政策时，附上 `districts.list` 返回的现行 `district`，回包区分普通地区和叠加地区。每页记录模拟帧，并列出确切政策引用、锁定状态、互斥分组和原版滑块值及范围。Control 连接用 `city.policies.set` 调整一项政策。地区政策在 `target.district` 提交确切地区。提交当前与目标状态，同组会被停用的政策填写确切引用，没有替换项时填 null。用原操作键确认原版配置。实际城市效果另行观察。

Control 连接可用 `economy.services.budget.set`（MCP `skylines_economy_service_budget_set`）调整一项已解锁且可调的公共服务预算。用 `economy.services.get` 取得确切服务和当前百分比，目标取 50 至 150 的整数。用原键回查配置值。实际服务表现和财政收支随模拟更新。

用 `economy.services.get`（MCP `skylines_economy_services_get`）读取公共服务预算目录。目录提供预算与效率百分比、锁状态和原版可调条件。传入目录中的 `servicePrefab` 后查询该服务的市级收费配置及原版范围。费率为 `0` 表示免费，为 `null` 表示当前配置未读到。停车费和交通票价按相应范围另查。Control 连接可用 `economy.services.fee.set`（MCP `skylines_economy_service_fee_set`）调整一项市级费率。传入费项目录中的服务与资源、当前费率和目标费率，按原提交键核对原版单精度回读。

处理存档时先调用 `skylines_context`。在主菜单，用 `saves.continue.get` 确认原版“继续”候选，用 `saves.list` 查指定档案，或用 `game.maps.list` 查新游戏地图。按玩家要求及返回的事实选择对应动作。按原操作回执核对原生加载结果和目标就绪，再重新读取 `skylines_context`。用操作状态判断进度，用当前加载代次定位城市对象。按原提交键查操作时，用 `describe operations.get` 查看 `submissionKey` 选择器的形状。启动请求用 `game.launch.get` 按原请求 ID 查询。回执无法核实时返回结果未知，后续仍用原 ID 核对。

启动和回查共用同一个回执格式。进程刚创建时可能还未确认窗口挂接。如果记有启动露窗或挂接未确认，沿用原请求 ID。启动回查会区分显示事件无法核验、窗口条件变化、移交失败和等待超时。连上游戏后用 `game.launch.presentation.get` 读取当前窗口、呈现状态和游戏已观察到的挂接失败阶段。玩家要求接管时，用同一 ID 调用 `game.launch.release`。

`GAME_ALREADY_RUNNING` 表示已有 Cities2 进程，可查询当前游戏或等原进程退出。`GAME_TARGET_UNVERIFIED` 表示无法为当前 Windows 用户核对 Steam 登记的唯一游戏安装。`GAME_LOCAL_MOD_REMOVED` 表示所选游戏数据目录有本地模组卸载记录，需要用安装包恢复本地模组。三种情况都发生在创建新进程前。

`LAUNCH_NATIVE_HIDE_UNAVAILABLE` 表示无法确认当前 Unity 播放器支持原生隐藏启动，原请求记录为尚未创建游戏进程。Launcher 可对本次启动中已确认归属的致命错误弹窗请求正常关闭。用原回执查询进程结果。

新建道路时，先用 `network.road.definition.get` 传自由地面端点、确切地面节点或既有边内的接点，将 `includeCandidateVersion` 设为 `true`。核预览版本、报价、校验及受影响的既有路段。接入边内时同时核对原边和预览的两段替换曲线。玩家批准后，用 `tasks.context.issue` 签发的写入上下文和新请求 ID 组成提交键。调用 `describe network.road.build` 取得参数契约，再提交 `candidate`（原道路定义输入）、`candidateVersion` 及 `submissionKey`。`operations.get` 按同一键返回实建路段与扣款。已确认的边中拆分还会返回 `replacements`，含原边、新接点及沿原边方向排列的两段。载入其他档案后可用原键查询历史，重新引用游戏对象前先核当前加载代次。

### 本机 Streamable HTTP

HTTP 需要目标连接的明确授权，模组设置中的**本机 HTTP 访问**提供此选项。应用其他权限时，可选**保留当前授权**。运行已安装的 Launcher，传入 `--profile local --http-port 32731`，按需替换连接名称和可用端口。命名安装环境可追加 `--environment`。客户端地址填 `http://127.0.0.1:32731/mcp`，在私有凭据设置中使用本机环境目录的 `connection/authorization.json` 里该连接对应的 `externalHttpToken`。

游戏正常退出时，同一端点最多保留 15 秒供客户端显式查历史。下次启动若确认端口由本连接的旧实例正在收尾，会按其原期限等，同一端口释放后再接入。关闭或变更原 HTTP 授权会释放空闲监听。

退出码 5 表示端口已占用，7 表示 Windows 拒绝监听。遇到这两种情况，把启动器参数和客户端地址换成同一个可用端口。退出码 6 表示连接名称或 HTTP 授权不可用。核对目标连接和已有权限，重试连接不代表获准更改权限。退出码 8 表示已确认旧实例正在收尾，端口仍不可用。等旧实例结束后重试，或在两处同时换端口。退出码 3 表示其他 Host 启动失败，包括发现或认证失败。Launcher 链路已通过 Windows 隔离进程验证。

中立Contracts程序集定义共享值与通信契约；Application负责用例、操作状态与领域规则；Infrastructure 实现持久化、环境租约和发行绑定。Mod 管理已认证的游戏管道，与游戏线程适配及生命周期一同装配。Host负责协议与客户端呈现，不另写游戏规则。契约生成保持两种语言一致。

读取、预览、写入各自使用适用路径。游戏事实附身份、来源、范围和时效。模组复用已有动作，并在游玩场景需要时补足领域能力。复杂任务组合可独立核验的动作，使用同一操作权威。每一步保留身份和结果，未知时按原键核对。任务和界面来自同一份事实。

MCP 返回客户端可直接使用的游戏事实。每次原生加载刷新代次，并报告已经确认的存档来源。先前的实体引用和报价在加载边界失效。客户端可沿已记录任务 ID、提交键及存档证据接续，并在本次加载重新确认事实。聊天历史、通用记忆和规划决策归客户端。

游戏界面计划提供“规划与记录”长页面入口及“快捷工具”入口，供玩家显式选择对象、区域和标注。公共AI指引按任务和版本取得，个人偏好来自当前任务。后台AI不能夺取玩家输入、活动工具、选择或相机。

从玩家实际需要的结果出发，选满足原生规则、生命周期和失败处理的最小方案。已有实现与待做方案均按此复核。工作和结果有明确所有者、有限容量与真实清理寿命。背压覆盖实际处理和IO，不因调用方结束等待提前退额。性能验收合计游戏与全部自有进程。正常资金、解锁及原生校验始终由游戏规则约束。

当前已接入基础组件、有界连接、持久操作、历史和桌面入口。MCP 目录有界分页，四个 Host 本地工具分别支持检索和读取随包双语指南及能力契约。Task 支持记录目标、按原键查创建决定、分页读取指定目标修订，并通过 Control 通道请求停止。原生工作、已持久决定和当次调用各自保留实际结果。完整游戏操作、知识索引、玩家安装及全面实机验收仍在推进。

操作和任务共用双区日志。写入端在同一文件句柄上校验现行格式、根、数据区及记录。退役或损坏的日志原样保留。离线操作和任务查询共用固定启动器的历史入口，每次都在环境租约内核对当前读权限和配置档实例。完整校验同一种检查点后选取操作回执或有界任务结果，保留原提交键和来源。恢复未确认时回报对应范围不可用。

`skylines_zoning_cells_get` 用当前 `scope` 读取 XZ 矩形内中心落在选区的分区格，每轴至多 256 米。回包包含格块和行列、格心、格块朝向、用途、占用及刷新状态。按本次观察的 `zoneTypes` 查用途，每类名称只返回一次。每次最多读回 64 格，超出覆盖时回报原因。这些事实用于核对当前格子，涂色后的变化和可生长地块另行验证。

从分区格读取或分区预检取出 `block` 引用，交给 CLI 的 `zoning.lots.get` 或 MCP 的 `skylines_zoning_lots_get`。每次最多读取 8 个格块、64 个原版空置地块候选，附实际四角、尺寸、用途和已确认的道路边。`refreshPending` 表示需要等刷新后再观察。只有 `observed`、地块列表为空且无缺失原因时，才能确认当时没有候选。建筑成长与运营另行观察。

要查一个空置地块能容纳哪些建筑，调用 CLI 的 `zoning.lot.assets.list` 或 MCP 的 `skylines_zoning_lot_assets_list`。传同一次读取的 `scope`、`block` 及地块的 `column`、`row`、`widthCells`、`depthCells`、`zoneType`。首读传 `page: null`，下一页把 `next` 传作 `page`。结果返回尺寸和高度允许的一级生长组成员，以及主题、锁状态和内容资格。角位影响原版偏好，需求和实际长楼另行观测。

查全城建筑需求时，将当前 `scope` 传给 CLI 的 `city.demand.get` 或 MCP 的 `skylines_city_demand_get`。住宅按密度返回，住宅、商业、工业和办公各用 0 至 100 分。`storageBuildingIndex` 使用游戏自身的指数刻度。`null` 表示缺值或超出已核对范围。返回帧表示读取时刻，各来源的实际更新时间未知。具体地块是否成长还取决于当地条件。

用 CLI 的 `zoning.lot.buildings.get` 或 MCP 的 `skylines_zoning_lot_buildings_get` 回查之前观察过的空置地块。传原 `scope`、`block`、`lot` 五个定位字段和顶层 `corners`，保持四角顺序。结果最多返回 16 栋原生静态索引里地块范围相交的建筑，包含建筑引用、基准高程、在建状态及已知道路引用。`SITE_CHANGED` 表示当前格块已无法复现原几何。比较前后观察可核对建筑何时出现，按确切引用用 `buildings.inspect` 继续读详情。入口实际可达、服务及入住分别核验。

读档后若已有资产的规范 `nativeId`，带当前 `scope` 调用 `assets.placement.resolve`，核对目前锁状态，并用回包中的 `asset` 做相应预检。首次寻找资产可用 `assets.placement.list`。

用当前 `scope` 和确切 `building` 引用调用 CLI 的 `buildings.infrastructure.get` 或 MCP 的 `skylines_building_infrastructure_get`。`LINKED` 表示建筑保存的道路仍有效，而且道路的反向登记包含该建筑。用返回的道路引用继续核车道和路径。电力、供水、排污分别比较同一项的 `wanted` 和 `fulfilled`。需求大于零且满足量低于需求时，当前记录显示有缺口。原生连接标志和零需求各自保留。采集帧表示读取时刻，服务最近更新时间未知。

用当前 `scope` 调用 `utilities.overview.get` 读取全城汇总。发电可用容量、电力需求、满足量和外联实际流量以千瓦计，电池存量和容量以千瓦时计，水务流量以每模拟月立方米计。各来源按原版节奏更新。评估持续缺口时，在同一加载的模拟时间窗内多次读取；定位局部问题时，沿确切建筑引用和管网继续查验。

用当前 `scope`、确切 `edge` 引用和 `service` 调用 `utilities.edge.get`，比较道路或独立管线两端的流量、容量和原版状态。正值沿物理边起点流向终点。边中间可能有建筑或管线接入，两端各自解读。两端均为 `null` 表示该边没有所选公用网的原生连接组件，已登记但无法读取的端点返回具体原因。

用 `utilities.outside.list` 按 `scope`、`outsideNetwork` 和首屏 `afterNodeIndex: null` 查找电力或水务外联点。用 `nextAfterNodeIndex` 续页。每个物理接入点分别回报实际进口和出口，水务另报污水外排。用返回的节点调用 `network.node.get`，沿接入边比较物理容量与实际贸易量。

用 `industry.resources.get` 带上 `scope` 和 `resourceName: null` 发现城市生产面板中的资源，再用结果中的原生名称回读单项。回包提供库存、平滑日产出和加工消耗、估算容量及外联库存日净结算。数量沿用原生资源单位。外联库存结算为正表示净出口，各项沿原版统计节奏分别更新。

指定雇主后用 `workplaces.get` 读取名册，分别核对居民学历、岗位等级、雇佣关系和楼内在场。`workTripPurpose` 是原生上班出行意图。`travellingToEmployer` 还核到本人的行程及确切目的地。`arrivedAtEmployer` 和 `workingAtEmployer` 同时核对雇主与实际所在建筑。可在有限推进前后分别采样查看状态变化。

确认正在前往当前雇主时，`workTravel` 可返回该居民当前的步行车道或已乘坐的确切车辆。有原生线路登记时同时返回线路引用。实际换乘和到达按多次观察核对。

用 `workplaces.get` 找到该建筑的当前雇主，将返回的引用作为 `company`，沿同一 `scope` 和 `building` 调用 `industry.company.get`。回包包含两个原生配方输入槽、产出、对应库存，以及本期和上期的采购支出。公司迁出时重新获取该建筑的雇主列表。

用同一组引用和 `offset: 0` 调用 `industry.supply.get`，可查看找货、待发取货和自有采购货车的当前目标、路径状态、车载货物及计划取货。后续用 `nextOffset` 续页。队列在游戏运行时会变化，比较时按各页的模拟帧核对。

用同一加载范围及建筑引用作为 `scope` 和 `facility` 调用 `utilities.facility.get`。根据建筑实际设备读取发电能力与实际出力、电池存量和充放电流量、变电登记容量与低压侧净流、实际供水及污水处理和净化量。电池正流量表示充电，变电正净流表示向低压网输送。单项不可用时仍保留其他设备读数。

用同一 `scope` 和 `building` 调用 `buildings.service-status.get`，查看已应用的停用与清空政策及相应的常规操作资格。将 `includeStorage` 设为 `true` 时读取垃圾或遗体的存量、容量及每模拟日处理速率，可比较各采集帧的存量变化。将 `includeOccupancy` 设为 `true` 时读取学校或医疗设施的原版名册人数及计入有效升级的容量。评估实际到达和地区服务时，另需对应的到达证据。各读数独立给出数值或缺失原因。

用 `buildings.search` 按世界坐标框查建筑引用。原生静态对象索引按三维包围盒相交匹配，主体坐标在框外时仍可相交。`buildingType` 按已登记的设施功能筛选，例如 `education` 查找学校，`healthcare` 查找具备原版医疗设施组件的诊所和医院。将返回的 `building` 和 `scope` 传入 `buildings.service-status.get` 并指定 `includeOccupancy`，可读取名册和容量。单次最多返回同一采样帧的 16 项。因预算截断时缩小范围重查，在同一加载范围按确切引用去重。服务覆盖和实际到达需另取运营事实。

用 `districts.list` 按原生名称和可用中心定位当前城市的地区。选 `district` 或 `overlay`，从偏移 0 开始，按 `nextOffset` 翻页。每页标记自己的采样帧。同名地区保留各自的确切引用。中心可用于识别地区，实际边界和资格需要相应证据。

用 `transport.lines.list` 查询当前 `scope` 的运输线路，传 `lineOffset: 0` 并按 `nextOffset` 续页。拿到 `line` 后，用同一 `scope` 和 `waypointOffset: 0` 调用 `transport.line.waypoints.get`。按顺序核对重复停靠、无连接点和原生寻路采用的进出车道及曲线位置。暂未解析的车道为空。启用和时段反映线路设置，实际发车和到站需另行观测。

用 `transport.line.modes.list` 和 `modeOffset: 0` 查客货运输方式及对应解锁状态。每项给出登记的线路资产总数和至多四个确切资产引用，附各自的锁状态和以米计的原生吸附距离。按 `nextOffset` 继续读方式。要读同页方式的后续资产，保持 `modeOffset` 并每次将 `lineAssetOffset` 增加 4，直至读完所需方式。

用 `transport.route.preflight` 检查当前 `lineAsset`、客货用途 `service` 和从 `transport.stops.list` 取得的有序 `stops`。重复停靠按各次独立返回，末站回到首站。每项给出原生资格问题及下一站距离。`nextRepeatsStop` 按完整站点引用判定下一槽是否重复，即使位置未知也能定位重复槽位。`nextMeetsMinimumDistance` 标明是否达到线路资产的最小站距，任一位置未知时返回 null。实际寻路结果从已建线路的区段读取。

已有线路可用 `transport.line.segments.get` 和 `segmentOffset: 0` 查看有向区段。将返回的 `segment` 交给 `transport.segment.path.get`，首请求传 `page: null`。续读时把 `nextOffset` 用作 `page.offset`，并原样传入 `page.pathRevision`。若返回 `TRANSPORT_PATH_CHANGED`，丢弃已拼接的各页，从第一页重读。版本跟踪原生缓冲与已观测的路径状态。上次就绪位置与当前端点不符时返回 `stale`，保留已观测的路径元素。用确切 `stop` 和 `routeOffset: 0` 调用 `transport.stop.lines.get`，反查登记线路和途经点槽位。每次调用使用当前 `scope`。

用确切线路、当前加载范围和 `vehicleOffset: 0` 调用 `transport.line.vehicles.get`。选 `view: "selection"` 查看两栏各自的车型选择，选 `view: "registered"` 查看仍属于本线路的实际车辆、客货活动、原生寻路状态和当前目标。目标确认为本线路已登记的途经点时，才返回能核实的关联站点。选 `view: "load"` 同页查询已核实编组的在车人数或货物原生单位及容量。载荷缺失时会返回原因，保留其他车辆事实。各视图按 `nextOffset` 续页。测试运行、途中、乘降和返回等状态对应当前模拟读数，实际到站需结合到达事实。

`transport.lines.list` 随线路返回原生红、绿、蓝及透明度。用同一线路和加载范围调用 `transport.line.settings.get`，查看启用和运营时段、最近计算的客运票价，以及当前票价和配车滑块的调整、单位与范围。配置变更后，实际票价会随模拟更新。原版货运线路没有客运票价控件。将 `includeAllocation` 设为 `true` 可以按需核对完整线路并读取原生配车面板的配置车辆数及可调范围。登记车辆通过 `transport.line.vehicles.get` 查询，实际发车和到站单独观察。

具备 Control 时，用 `transport.line.service.set` 修改一条线路的启停或时段。提交当前 `scope`、确切的 `target.line` 及 `submissionKey`。用 `tasks.context.issue` 返回的 `writeContextId` 和本次唯一的 `requestId` 组成提交键。启停用 `target.kind: "activation"`，把读取到的布尔启用状态换成 `active` 或 `inactive` 填入 `expected`，目标值填入 `desired`。时段用 `target.kind: "schedule"`，两个字段从 `day`、`night` 和 `dayAndNight` 中取值。按原提交键查 `operations.get` 确认生效，实际派车和候车可继续查询线路和站点。

具备 Control 时，可用 `transport.line.vehicle-count.set` 修改线路配置车辆数。先按需读取配车信息，提交同一加载范围、线路引用、所见 `expectedCount`、目标 `desiredCount` 和提交键。用原键核对按提交时线路时长确认的政策和实际发车间隔。路径改变后可重新读取配置，车辆登记及实际发车各自查询。

具备 Control 时，可用 `transport.line.fare.set` 设置一条客运线路的票价。传当前 `scope` 和确切的 `target.line`。用当前启用政策的调整值填写 `expectedAmount`，未启用时填 0。`desiredAmount` 按当前范围填整数金额，0 表示免票。用原提交键调用 `operations.get` 核对配置回执。模拟推进后再查线路设置，核实际票价。玩家的线路面板选中同一条线路时，提交会明确返回选择冲突。

要改线路颜色，先用 `transport.lines.list` 取得本次加载的线路引用和颜色。具备 Control 时，调用 `transport.line.color.set`，将当前颜色传给 `target.expected`，将目标颜色传给 `target.desired`。两者都采用四个 0 至 255 的 RGBA 通道。用 `operations.get` 按原键核对实际线路颜色、读回时仍登记在线路上的车辆数及颜色一致的数量。车队证据缺失时，两项计数返回 null，已读到的线路颜色仍会保留。

具备 Control 且玩家明确要求删线时，用当前 `scope`、确切的 `target.line` 和 `submissionKey` 调用 `transport.line.delete`。沿原键查询 `operations.get`，核对线路、自有途经点和区段的清理，以及站点和共线登记的保留。结果待核时，先读取当前线路和站点再决定下一步。

用当前范围和 `offset: 0` 调用 `transport.outside.list`，查看客货运输的公路、铁路、航空和水运外联登记，按 `nextOffset` 续读。用 `network.node.get` 检查返回的确切路网节点。外联标记同时是 `lineStop` 时，可用 `transport.stop.lines.get` 查线路。实际通行和货流中转另按运营取证。

用当前加载范围和 `stopOffset: 0` 调用 `transport.stops.list`，查看线路型交通站点的确切引用、原生运输方式、服务类型、位置、所属运营设施和可读候客人数。核对枢纽时按确切设施引用汇总站点。按 `nextOffset` 续页。把返回的站点引用传给 `transport.stop.lines.get`，核对已登记线路及其途经点。`access` 返回本站原生登记的步行车道、其他车道或出入锚点。可据此定位步行网；两站间的完整路径和实际换乘继续单独核查。`boarding` 用车辆的原生目标及标记核对该站当前登乘或装卸，原生槽为空时返回 `none`。单次采样只反映当时状态，已完成的登乘、装卸和往返各须另行观察。

用当前加载范围和 `standOffset: 0` 调用 `transport.taxi.stands.list`，查看出租车候客点、候车人数、当前起步费及已核实的车辆请求。按 `nextOffset` 续页。车辆登记和请求提供调度线索，实际到站单独观察。

用 `buildings.service-districts.get` 按确切建筑读取服务地区分配，`districtType` 选择 `district`（普通地区）或 `overlay`（叠加地区）。从偏移 0 开始，按 `nextOffset` 每次读取至多 16 项。总槽位为 `null` 表示没有所选名册，为 0 表示名册存在且为空。单个地区为 `null` 时保留该无法核实的槽位。用 `objects.name.get` 可按确切地区引用查名称。垃圾转运、服务覆盖和实际到达各自用运营证据确认。

具备 Control 时，可用 `buildings.service-district.set` 给一个确切设施增删一个确切地区，无需由玩家打开设施面板。提交本次加载范围、两者引用、地区类别、所见成员状态 `expected`、目标状态 `desired` 和提交键。游戏重新核对成员状态，玩家正编辑同一设施时返回冲突。其他分配保留当前值。用 `operations.get` 按原键回查，再根据名册和运营读数核对影响。

用 `buildings.garbage-transfers.get` 按确切设施读取转运车，`fleet` 选择 `owned`（自有）或 `visiting`（来访登记）。每页检查至多 16 个原生槽位，分别回报当前目的设施、寻路状态、车载垃圾和计划取货量。到站卸载和实际到账结合两端跨帧存量及卸载证据核验。

获得 Control 后，用 `buildings.service-policy.set` 设置 `inactive` 或 `emptying` 的其中一项。沿用同一加载范围和建筑引用，在 `expected` 填所见值，在 `desired` 填目标值，并提供提交键。用 `operations.get` 按原键查回执及政策生效证据。清空进度继续观察设施存量。

`skylines_zoning_types_list` 读取已登记的玩家分区类型，尚未涂色也可查询。传当前 `scope` 和 `afterId: null` 读首页，按 `nextAfterId` 续读，每页最多 16 项。结果包含类型编号、确切预制件引用、用途类别和当前原生锁状态。同一加载中的编号可和格子的 `zoneType` 对照。每页从当前目录采集，加载换代后重新获取。选定已解锁类型后仍需核具体地块。

`skylines_zoning_paint_preflight` 按当前格子预检 XZ 多边形，格心落在边界也计入。传轮廓顺序的 `points`，用目录里的 `id` 和 `prefab` 组成 `target`。预检去分区时传 `target: null`。结果逐格区分候选变化、保留用途、已匹配和受保护格。完整且有可改格时返回 `candidateVersion`，`partialReason` 说明选区未完整核对的原因。

把原预检输入作为 `selection` 传给 CLI 的 `zoning.paint` 或 MCP 的 `skylines_zoning_paint`，附上预检返回的 `candidateVersion` 和当前写入上下文的 `submissionKey`。游戏在应用前复核当前格子和玩家预览。用同一提交键查询 `operations.get`，核对格子实际应用结果。可生长地块刷新另行观测。

运行模组读取端口共享一次有界原生采样，按当前配置身份保留观察并返回独立小页。纯值中不保原生对象，完整集合、已观察前缀和缺失字段分开表达。消费者取消、实际采样结束、观察保留与输出持有分别管理寿命。普通模组连接已在原生新城夹具中经两种受测 MCP 协议完成有界模组读取。未配置运行时返回不可用。完整安装目录、Provider 适配、普通权限与全面性能继续待验收。

城市概览按需读取人口、资金、选定模拟速度和游戏时钟。原生新城夹具已通过两种受测 MCP 协议读回全部四组。每组明确报告不可用值和未知刷新时点。游戏时钟来自当前 ECS 组件和公开时间函数。暂停原因和实际模拟吞吐仍未知。

建筑读取复用既有deferred请求链：Application管理有界请求和普通值投影，Mod在游戏线程采样，唯一sender在发送时复核当前上下文和Read权限。一次只读一个准确对象及三类直接关系各最多16行，不扫描城市、不保原生视图或新建资产缓存。信息面板选择以原生已发布变化事件建立独立scope证明，只保自身订阅和证明，不能认证前次加载的缓存；缺少证明不影响准确引用读取。查看或读取不会刷新选择、切换工具或启动施工。局部包围盒和元数据的含义分别小于世界几何、报价与运营证据。准确引用和已发布选择读取已通过有界原生夹具；该证据不代表通用对象覆盖或玩家与AI同时施工已完成。

规划中的城市蓝图可保留粗略整体结构，默认按近期需要逐层细化，明确要求的其他范围也可在预算内展开，不固定层数。沿现有任务／操作模型区分蓝图修订、已受理执行分段、已建事实与当前适用性。过渡设施或整区过时后的复评使用新鲜证据并遵守任务的连续性要求；已受理的同址重建保留停服影响和恢复步骤；打开或关闭页面本身不启动、取消或持有原生工作。这些规划及界面能力仍未实现完成。
