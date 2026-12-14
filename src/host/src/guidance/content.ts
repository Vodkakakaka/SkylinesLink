import { deepFreeze } from '../../../../contracts/ts/runtime.ts';
import { productCapabilities } from '../catalog/catalog.ts';

export interface PublicGuideTranslation {
  readonly guideId: string;
  readonly revision: string;
  readonly language: 'en' | 'zh-CN';
  readonly title: string;
  readonly summary: string;
  readonly bodyMarkdown: string;
  readonly capabilityRefs: readonly { readonly capabilityId: string; readonly schemaRevision: string }[];
}

function references(...ids: string[]): PublicGuideTranslation['capabilityRefs'] {
  return ids.map(id => {
    const capability = productCapabilities.find(candidate => candidate.id === id);
    if (capability === undefined) throw new Error('Missing public guide capability: ' + id);
    return { capabilityId: capability.id, schemaRevision: capability.schemaRevision };
  });
}

const gettingStartedRefs = references(
  'system.context', 'operations.get', 'guidance.search', 'guidance.get', 'capabilities.describe',
  'tasks.list', 'capabilities.search', 'city.overview', 'milestones.get', 'milestones.close',
  'progression.get', 'progression.land.get', 'progression.land.purchase', 'progression.development.list',
  'progression.development.unlock', 'simulation.progress.get',
);
const operationRefs = references(
  'operations.get', 'simulation.speed.set', 'simulation.advance', 'simulation.advance.cancel',
  'saves.create', 'saves.overwrite', 'saves.overwrite.recover', 'saves.list', 'saves.local.fingerprint',
  'saves.autosave.get', 'saves.autosave.set', 'saves.reopen', 'tasks.create.get',
  'tasks.goal.revise.get', 'tasks.stop', 'tasks.stop.get',
);
const moduleRefs = references('system.modules.get', 'system.context', 'capabilities.describe');
const planningRefs = references(
  'system.context', 'tasks.resume.get', 'saves.continue.get', 'saves.continue', 'system.resources.get',
  'game.maps.list', 'game.new', 'game.launch', 'game.launch.get', 'game.launch.release',
  'game.launch.presentation.get', 'game.exit', 'tasks.goal.get', 'saves.reopen', 'saves.create', 'saves.overwrite',
);
const constructionRefs = references(
  'tasks.context.issue', 'operations.get', 'assets.placement.list', 'network.road.definition.get',
  'network.road.build', 'network.edge.get', 'network.road.zoning.preflight', 'network.road.zoning.set',
  'zoning.cells.get', 'zoning.paint.preflight', 'zoning.paint', 'buildings.placement.definition.get',
  'buildings.build', 'buildings.inspect', 'buildings.upgrades.definition.get', 'buildings.upgrades.install',
);

const transportRefs = references(
  'system.context', 'transport.outside.list', 'network.node.get', 'transport.stops.list', 'transport.stop.lines.get',
  'transport.line.segments.get', 'transport.segment.path.get', 'economy.parking.get', 'city.policies.get',
);

/** Public packaged text. Capability schemas and runtime evidence remain separate authorities. */
export const guideTranslations = deepFreeze([
  {
    guideId: 'getting-started', revision: '38', language: 'en',
    title: 'Getting started with the current build',
    summary: 'Discover the packaged guidance and declared capabilities, check the current connection, and distinguish the development foundation from a playable game integration.',
    capabilityRefs: gettingStartedRefs,
    bodyMarkdown: `# Start with what this build provides

SkylinesLink is in development. Use the current tool list to discover supported actions. For live observations, check each result's scope and source availability.

## Discover before making a claim

1. Use the first page of the MCP tool list or search with \`capabilities.search\` (\`skylines_capability_search\`). For example, \`{"match":"saves","effect":"read"}\` finds save-related reads. Pass the same filters with \`offset\` set to \`nextOffset\` until it is null. Use \`guidance.search\` (\`skylines_guidance_search\`) to locate a relevant public guide, then \`guidance.get\` (\`skylines_guidance_get\`) to read it. Check the returned guide ID, revision and language. These guides are bundled product content; reading them requires no private AI skill or global prompt installation.
2. Use \`capabilities.describe\` (\`skylines_capability_describe\`) to inspect a declared capability's current input/output schemas and revision. A description is not a live city observation, permission grant or proof that a proposed action meets current game requirements.
3. Use \`system.context\` (\`skylines_context\`) for the connected instance and loading generation. Bind current object references to both. When available, \`cityId\` links saves from the same playthrough. Identify the loaded save with \`sourceSaveAssetId\` and \`sourceSaveProviderId\`. The provider is \`local\`, \`cloud:<provider>\`, or null when unresolved. Compare \`sourceSaveFingerprint\` with the original save receipt to check the exact local version.

If the game connection record or its endpoint was absent on the first read, call \`skylines_context\` again after the game is available. Once an instance has been authenticated, use a new MCP session to connect to a different instance.
4. Use \`operations.get\` (\`skylines_operation_get\`) only for an existing operation ID or original submission key that you actually know. Read the operation-status guide before interpreting uncertainty or history.
5. Use \`tasks.list\` (\`skylines_tasks_list\`, Read permission) to find a retained task and its confirmed versions in the active connection. The operation-status guide covers task creation, goal revisions, stopping and reading decisions after an interrupted reply.
6. Use \`system.modules.get\` (\`skylines_module_runtime_get\`) to observe the current process's module-loader registry when that source is available. Read the module-runtime guide before interpreting its coverage or paging the same snapshot.
7. Call \`city.overview\` revision \`2\` (\`skylines_city_overview\`) with \`{}\` and Read permission for population, player money, simulation-speed settings and the native clock in the currently loaded city. Bind the result to its instance and loading generation; the persistent city ID may be unknown. These observations are not a complete city survey. Capture frames describe when the values were read; \`sourceUpdatedFrame: null\` means source update times are unknown. When \`treasury.unlimited\` is true, its value is the game's effective money limit, not a finite balance. Preserve each group's \`unavailable\` and reason instead of substituting zero or discarding the other available groups. This read does not load a city or advance simulation.

When continuing from a save, read the current source save and generation first. Use the task ID and original operation keys retained by the client to recover the task goal and action receipts. Reuse verified progress and refresh entity references, quotes and current eligibility. Exact saved versions can be selected by their observed fingerprint.

The selected speed is a setting, and \`smoothSpeed\` is the native smoothed-speed observation. Neither a positive selected speed nor unchanged capture frames proves whether simulation is advancing now. \`selectedPaused\` means only that the selected speed is zero; \`pauseReason\` and \`advancingNow\` remain unknown (\`null\`). The native clock supplies its year, day/year fractions, days per year, epoch and evaluation frame. Preserve those values without inventing a conventional calendar date or treating the evaluation frame as the source's last refresh.

Use skylines_simulation_progress_get with {} and Read permission. For a window of at least 250 ms, divide advancedFrames or renderedFrames by elapsedMicroseconds and multiply by 1,000,000 for each rate per second. Dividing processCpuMicroseconds by elapsedMicroseconds gives the average number of logical cores occupied by the game process. A null counter is unavailable. Compare the same city and workload across modes.

Use skylines_progression_get with Read permission for the current development point balance, effective land permits, and milestone reward definitions. The map count describes registered land. The 529 Tiles settings describe configuration. The observed starting grant, remaining permits and effective rewards describe the loaded save. The achievement flag reports current game eligibility. The Fixer monitoring field describes the current system state.

Use skylines_land_get with kind tiles for registered land or quote for the current native map tile selection. A quote carries the effective permits, cash, cost and upkeep change for that exact selection. When restrictions is empty and the user has requested the purchase, call skylines_land_purchase with Control, the quote scope, selectionFingerprint, tile count, cost and upkeep change. Keep the original submission key and read the result before deciding whether further work is needed. Read with the new generation after a load.

Use skylines_development_nodes_list with the current city scope, a page limit from 1 to 12, and afterEntityIndex set to null for the first page. Use nextAfterEntityIndex for the next page in that scope. An eligible node meets the observed point cost, service and alternative prerequisite checks. Each page is a fresh observation. With Control permission, use skylines_development_node_unlock with the observed scope, node identity and point cost. Keep the original submission key to recover the result.

Read skylines_milestone_get. When the user requests closing and pending.close is AVAILABLE, call skylines_milestone_close with Control, a submission key for the observed scope, and the pending index, entityIndex and entityVersion. Query the original key for the verified close. A changed popup requires a fresh observation and request.

Reading context or operation status does not start the game, load a save, or operate the player's mouse or keyboard. The text in a guide, a declared schema and a successful MCP connection do not establish current funds, unlocks, installed content, game permissions or buildable geometry.

Read the \`building-inspection\` guide to build a road, zone its frontage, place a standalone building or inspect a current building. With the installed Launcher, use \`--cli tools\`, \`--cli describe <capability-id>\` and \`--cli call <tool> --json-file <file>\` to discover and invoke the same tools as in MCP.

## Report the actual boundary

If the game is unavailable, say that current city information cannot be obtained through this connection. Do not present examples, earlier observations or guide text as the current city. Do not claim that a planned capability exists merely because a workflow mentions it conditionally.

The current tool list and capability descriptions are the source for this connection's declared capabilities. A normal setup still uses the AI client's own MCP connection flow. These guides do not change that client's settings or guarantee that it will automatically read or follow them.`,
  },
  {
    guideId: 'getting-started', revision: '38', language: 'zh-CN',
    title: '从当前构建开始使用',
    summary: '查找随包指引与已声明能力，核对当前连接，区分开发基座与能够实际游玩的游戏集成。',
    capabilityRefs: gettingStartedRefs,
    bodyMarkdown: `# 先确认当前构建提供什么

SkylinesLink 仍在开发。当前可用动作以工具清单为准。读取城市事实时，核对每次结果的加载范围和原生来源是否可用。

## 先发现能力，再作判断

1. 从 MCP 工具列表首页进入，或用 \`capabilities.search\`（\`skylines_capability_search\`）检索。例如 \`{"match":"存档","effect":"read"}\` 用于查找与存档相关的读取工具。保留筛选条件，将 \`nextOffset\` 传给 \`offset\` 继续，直到返回 null。用 \`guidance.search\` (\`skylines_guidance_search\`) 查找相关公共指引，再用 \`guidance.get\` (\`skylines_guidance_get\`) 阅读，核对返回的指引 ID、修订版与语言。这些内容随产品提供，读取它们不要求安装私人 AI 技能或修改全局提示词。
2. 用 \`capabilities.describe\` (\`skylines_capability_describe\`) 查看已声明能力当前的输入、输出 schema 与修订版。能力说明不是当前城市观测，不授予权限，也不证明某项操作满足当前游戏条件。
3. 用 \`system.context\`（\`skylines_context\`）获取连接实例与加载代次，当前对象引用须同时绑定这两个值。原版同一玩局的存档可通过 \`cityId\` 关联。用 \`sourceSaveAssetId\` 和 \`sourceSaveProviderId\` 识别本次加载，提供方为 \`local\`、\`cloud:<提供方>\` 或未知的 null。取得 \`sourceSaveFingerprint\` 时可与原保存回执核对确切本地版本。

首次查询若缺少游戏连接记录，或记录指向的端点不存在，可在游戏就绪后再次调用 \`skylines_context\`。实例认证成功后，切换实例需要新的 MCP 会话。
4. 只有确实掌握已有操作 ID 或原提交键时，才用 \`operations.get\`（\`skylines_operation_get\`）查询。解释未知结果或历史信息前，先阅读操作状态指引。
5. 用 \`tasks.list\`（\`skylines_tasks_list\`，需要 Read 权限）在当前连接查找保留任务及其已确认版本。操作状态指引涵盖任务登记、目标修订、停止及回执中断后的原决定查询。
6. 来源可用时，用 \`system.modules.get\`（\`skylines_module_runtime_get\`）观察当前进程的模块加载器注册项。解释覆盖范围或读取同一快照后续页前，先阅读 module-runtime 指引。
7. 使用 Read 权限，以 \`{}\` 调用 \`city.overview\` 修订 \`2\`（\`skylines_city_overview\`），读取当前已加载城市的人口、玩家资金、模拟速度设置与原生时钟。结果绑定实例和加载代次，持久城市 ID 可以未知。这些观测不是完整城市调查；采集帧表示读取时点，\`sourceUpdatedFrame: null\` 表示来源刷新时点未知。\`treasury.unlimited\` 为 true 时，数值是游戏的有效资金上限，不是有限余额。保留每组的 \`unavailable\` 和原因，不能补零，也不能因此丢弃其他可用组；该读取不会加载城市或推进模拟。

读档后接续时，先取得本次来源存档和加载代次，再用客户端保留的任务 ID 与原提交键读回目标和操作回执。沿用已核实的进展，重新观察实体引用、报价与资格。需要确切存档版本时，以已观察的指纹选择。

选定速度表示设置，\`smoothSpeed\` 是原生平滑速度观测。选定速度为正或采集帧未变化，都不能证明模拟此刻正在推进或已经停止。\`selectedPaused\` 仅表示选定速度为零；\`pauseReason\` 与 \`advancingNow\` 仍是未知（\`null\`）。原生时钟提供年份、日内与年内比例、每年天数、纪元和求值帧；保留这些值，不补造通常日历日期，也不把求值帧解释成来源最后刷新帧。

用 Read 权限以 {} 调用 skylines_simulation_progress_get。把 advancedFrames 或 renderedFrames 除以 elapsedMicroseconds 再乘 1,000,000，得到各自的每秒速率。processCpuMicroseconds 除以 elapsedMicroseconds 是游戏进程平均占用的逻辑核心数。计数为 null 表示不可用。比较呈现模式时使用同一城市和负载。

持 Read 权限调用 skylines_progression_get，查看当前发展点余额、有效购地许可和里程碑奖励配置。登记格数表示地图范围，529 Tiles 设置是当前配置，起始额外许可、余额和奖励以本次实载数据为准。成就字段给出游戏当前资格与 Achievement Fixer 系统是否正在监测。

用 skylines_land_get 查询登记地块或原生选地报价。kind 为 tiles 时返回地块，quote 时返回原版当前选地的许可、现金、购价及维护费变化。restrictions 给出购买受阻的原因。限制为空且用户要求购买时，持 Control 调用 skylines_land_purchase，传入报价的加载范围、selectionFingerprint、地块数、购价和维护费变化。保留原提交键先查回结果。加载后用新代次重新报价。

用 skylines_development_nodes_list 查询发展树。传入当前城市 scope 和 1 至 12 的分页大小，首页的 afterEntityIndex 为 null。用同一范围内返回的 nextAfterEntityIndex 继续。eligible 表示本次观测满足点数成本、服务资格和替代前置条件。每页均重新读取当前状态。持有 Control 时，可用 skylines_development_node_unlock 提交看到的范围、节点身份和点数成本。保留原提交键查询结果。

用 skylines_milestone_get 读取弹窗。用户要求关闭且 pending.close 为 AVAILABLE 时，持 Control 权限调用 skylines_milestone_close，传入同一范围的提交键、scope 和待关闭弹窗的 index、entityIndex、entityVersion。用原键核对关闭结果。弹窗变化后须重新观察，并按当前请求操作。

读取上下文或操作状态不会启动游戏、加载存档，也不操作玩家的鼠标或键盘。指引文字、静态 schema 和 MCP 连接成功，都不能证明当前资金、解锁、已装内容、游戏权限或可建设几何。

铺路、划分沿街用地、放置独立建筑或查看现有建筑时，读 \`building-inspection\` 指引。已安装的 Launcher 可用 \`--cli tools\`、\`--cli describe <能力ID>\` 和 \`--cli call <工具名> --json-file <文件>\` 发现并调用同一批 MCP 工具。

## 如实说明当前边界

游戏不可用时，说明这条连接无法取得当前城市信息。示例、旧观测和指南文字不能充当当前城市；某个条件式流程提到未来能力，也不表示当前已经提供它。

本连接已声明的能力以当前工具列表和能力说明为准。正常接入仍沿用 AI 客户端自己的 MCP 连接流程；指引不会修改其设置，也不保证客户端自动阅读或遵循。`,
  },
  {
    guideId: 'operation-status', revision: '40', language: 'en',
    title: 'Read operation status, uncertainty and history',
    summary: 'Query the original identity, preserve real execution facts, and interpret live, retained and historical coverage without replaying an uncertain operation.',
    capabilityRefs: operationRefs,
    bodyMarkdown: `# Query the same operation

If the client does not already have the complete contract for \`operations.get\`, use \`capabilities.describe\` (\`skylines_capability_describe\`) to read it. Select the known \`operationId\` or original \`submissionKey\` containing \`writeContextId\` and \`requestId\`. Preserve these identities across a timeout or reconnect.

Use \`skylines_simulation_speed_set\` with a ready city's current write context and submission key. A speed of 0 requests pause, and 1, 2, or 4 selects the native speed. Query that original operation for the selected speed or a native barrier. The receipt describes the selection at the time of the operation. City overview reports the current simulation values separately.

Start bounded advance with skylines_simulation_advance and a submission key for the currently paused city. Set maximumFrames and maximumMilliseconds. The receipt preserves the checked frame interval and elapsed time. Call skylines_simulation_advance_cancel with the operation ID to stop later batches, then query that operation for its terminal result.

## Keep live and history separate

An omitted \`source\` means \`live\`. An explicit \`source: "history"\` requests published durable terminal records. A failed live request does not silently become a history request. History carries the published format in \`source.kind\` and the producer, store and watermark in \`source.checkpoint\`, along with its age; it is not the current city's state or permission to write. Integrity verification does not prove freshness. Use \`system.context\` separately when current instance/world identity is needed.

## Read facts together

- \`saveFound\` carries the named target and separate native return, completion event and package evidence. A live record may still be waiting for a receipt.
- \`roadZoningFound\` reports the approved \`expectedNetAmount\` and the confirmed \`settledNetAmount\`. A null settlement has no recorded funds evidence. Cell and entrance readback can remain incomplete after settlement.
- \`found\` means a record was found. Read its state, \`mayHaveApplied\`, durability and load facts together. Finding a record or seeing durable storage does not prove successful gameplay or a current observation.
- A load receipt may include \`reasonCode\` in a live result or published history. For \`LOAD_VERSION_MISMATCH\` with \`mayHaveApplied: false\`, recheck the selected save's fingerprint. For \`LOAD_CONTEXT_CHANGED\`, refresh the current scope. If the load may have applied, keep querying the original operation and recheck the current game facts.
- \`unknown\` and \`mayHaveApplied: true\` do not prove that nothing happened. A persisted native return value of \`false\` remains \`false\`; do not replace it with a guessed success or a claim that no effects were possible.
- \`pending\` awaits durable acknowledgement. A transport error, timeout or cancelled wait leaves the operation's outcome open.
- \`OPERATION_ADMISSION_BUSY\` confirms this attempt was refused before admission. For this code or \`BUSY\`, check the original key, then retry the same key and payload after a short wait if its live lookup is \`absent\` and the context remains valid. Context expiry leaves accepted work intact.
- \`RETENTION_NOT_COVERED\` and \`HISTORY_NOT_COVERED\` mark gaps in live retention and published history respectively. Outcomes outside coverage remain unknown.

After an uncertain reply, query the original identity within a bounded wait. Preserve confirmed steps and unresolved effects. Report any remaining gaps and use available tools to check current facts. Cancelling a wait affects the client.

## Create a named local save

With Control permission and a ready load, get a write context from \`skylines_task_context_issue\` and keep the original submission key. Call \`skylines_save_create\` with that key and a new local save name. \`maximumBytes\` bounds file verification. Existing saves are protected from overwrite. Read the actual outcome with \`skylines_operation_get\` using the original key or operation ID. The initial reply only reports acceptance.

An explicit local manual save that succeeds and binds its file sets the native Quick Save destination while that load and its menu are still current. Verify the package through the original operation receipt.

New saves omit the preview by default. Set \`capturePreview\` to \`true\` to request a native preview. Keep this choice with the original submission key. If preparation fails, the receipt identifies the preview failure and records that the save never started. An unsupported graphics device or failed allocation can still allow an ordinary save with a new key and no preview. The verified package receipt reports \`SAVE_ARTIFACT_VERIFIED_WITHOUT_PREVIEW\` for an explicit empty reference and \`SAVE_ARTIFACT_VERIFIED_WITH_PREVIEW\` for a matching packaged texture. Inconclusive preview evidence is separate from the verified package.

To find a save in the main menu or a ready city, use \`skylines_saves_list\` with \`cursor: null\` and \`limit: 16\`. Pass each \`nextCursor\` unchanged as the next request’s \`cursor\`, including on empty pages. A null value ends the list. Restart from the first page after \`LIST_CHANGED\` or \`SCOPE_CHANGED\`. Compare \`cityId\`, \`lastModified\`, \`metadataAssetId\` and \`cloudStorage\` to select the intended save. A named \`cloudStorage\` identifies a cloud save. A row that includes \`referenceCandidateVersion\` identifies a reference save, even when its version is null. The remaining rows are local saves. \`readOnly\` reports the native read-only state. Overwriting requires a writable manual local save.

To reopen an exact local version, call \`skylines_local_save_fingerprint\` with the selected asset ID and a read budget in \`maximumBytes\`. Pass the returned \`fingerprint\` to \`skylines_save_reopen\`. The fingerprint names the version observed when the file was opened. Reopen checks it against the selected asset again.

To overwrite a manual local save explicitly, use \`skylines_save_overwrite\` with its name, asset ID, exact fingerprint and the current city write context. The target must be the current loaded source or an artifact verified in this loading scope. The game checks the old version in its save queue. \`SAVE_OVERWRITE_ORIGINAL_RESTORED\` means the failed save left the original package restored and recognized. \`SAVE_OVERWRITE_ORIGINAL_VERIFIED\` confirms recovery of the exact original and preserves the recorded save outcome. For \`SAVE_OVERWRITE_RECOVERY_RETAINED\`, preserve the original key and its recovery files.

Use \`skylines_save_overwrite_recover\` with the original operation ID and a current write context to attempt recovery without restarting. Repeat the same request to read its status. After resolving a conflict, use a new write context. A verified recovery keeps the original save outcome available through \`skylines_operation_get\`.

Use the page scope or \`system.context\` to issue a write context with \`skylines_task_context_issue\`. Call \`skylines_save_reopen\` with a new submission key and the chosen asset ID. For a cloud save, pass its \`cloudStorage\`, \`fingerprint: null\` and the row’s \`cloudCandidateVersion\` when available. If the cloud version is missing or the receipt reports \`LOAD_TARGET_CHANGED\`, refresh the selection. Omit the version when the user wants the current cloud copy. For a local save, pass a verified package fingerprint or \`null\` for the current package. For a reference save, pass its \`referenceCandidateVersion\` with \`fingerprint: null\`. Refresh the list if that field is null or the candidate changes. Check the original operation for completion and get a new write context before changing the new world.

For a load receipt with \`LOADED_PLAYTHROUGH_MISMATCH\`, read \`system.context\` to identify the current city before resuming work. Keep the original submission key and pause writes until the player’s intended save is clear.

## Read native autosave settings

Call \`skylines_autosave_get\` for the current switch, interval in seconds, retention count, and native choices. The settings apply across the current user's cities. A retention count of zero means unlimited. The running game manages autosave timing and rotates the user's native autosaves. Changing the switch in the game may prune old autosaves immediately.

With Control and a current menu or city write context, call \`skylines_autosave_set\` using a new submission key, the observed three values in \`expected\`, and the requested values in \`desired\`. With finite retention, changing the switch or reducing retention requires \`allowPruning: true\` after the user explicitly agrees to pruning their autosaves. Check \`operations.get\` by the original key for the applied and file values. Use \`source: "history"\` to read a published receipt.

## Register and recover a task goal

Read \`system.context\` for the ready instance and loading generation. Use that pair and Control permission to call \`skylines_task_context_issue\`. The context lasts for 60 seconds from issuance and is bound to the current grant and load. Keep \`writeContextId\` with your chosen \`requestId\` before calling \`skylines_task_create\` with the original key and stated goal. This records the goal. If the persistent city ID was unknown at creation, the task stays bound to its original instance and generation for goal changes. \`tasks.list\` reports that origin.

After interrupted delivery or a reconnect, call \`skylines_task_create_get\` with that original key and Read permission. The default live result reports \`pending\` with the assigned task ID or \`found\` with the retained journal position. Use \`source: "history"\` to request the original creation decision from a published checkpoint. Preserve the reported coverage or availability when the decision is missing.

To read a recorded goal, call \`skylines_task_goal_get\` with Read permission. Set \`selector\` to the task ID, confirmed goal revision, section, offset and limit. Start at zero and advance with \`nextOffset\` until it is null. Use up to 512 Unicode scalars for title or request text and up to four items for constraints or acceptance. Keep the same task, revision and section as you page. An explicit history query reads the published checkpoint and reports a coverage gap if that revision is missing.

To revise the goal, obtain the current write context and confirm the existing goal revision and control version. Use \`skylines_task_goal_revise\` with Control permission, those two expected versions, the full new goal and a submission key saved before sending. A successful revision increments the goal revision and preserves the control version. After an interrupted reply, use Read permission and the same key with \`skylines_task_goal_revise_get\`. Select history explicitly for a published decision. If another change wins, read the current goal and versions before deciding how to proceed.

## Query a task stop decision

\`tasks.list\` (\`skylines_tasks_list\`, Read permission) reads retained tasks from the active connection. A pending creation has no confirmed title or control version. A requested stop may still be awaiting confirmation. \`tasks.stop\` (\`skylines_task_stop\`, Control permission) takes the known \`taskId\` and \`expectedControlVersion\`. Keep that original pair after uncertainty and read \`tasks.stop.get\` (\`skylines_task_stop_decision_get\`, Read permission). Omitted \`source\` selects live data. Choose history explicitly for retained published decisions. Preserve the original submission key and journal facts. \`TASKS_UNAVAILABLE\` and \`HISTORY_NOT_COVERED\` leave the decision unknown.

A stop receipt records a task control decision. \`pending\` does not mean every action has stopped, and even a persisted decision does not undo effects or prove physical work has drained. It does not pause the AI model, the conversation or the whole game. Legacy authorities report \`TASKS_UNAVAILABLE\`.`,
  },
  {
    guideId: 'operation-status', revision: '40', language: 'zh-CN',
    title: '理解操作状态、不确定性与历史记录',
    summary: '用原身份查询操作，保留实际执行事实，正确区分活动、保留与历史覆盖，避免重放结果不明的操作。',
    capabilityRefs: operationRefs,
    bodyMarkdown: `# 查询同一个操作

尚未掌握 \`operations.get\` 的完整契约时，先用 \`capabilities.describe\`（\`skylines_capability_describe\`）读取。使用已知的 \`operationId\` 或含 \`writeContextId\` 和 \`requestId\` 的原 \`submissionKey\`。超时或重连后仍保留这些身份。

用 \`skylines_simulation_speed_set\` 提交当前就绪城市的写入上下文和提交键。0 请求暂停，1、2、4 选择原生倍速。按原操作查当时选定的档位或原生阻塞原因，当前模拟值通过城市概览另行查询。

已暂停城市可凭当前提交键调用 skylines_simulation_advance，设置 maximumFrames 和 maximumMilliseconds。有界推进回执保留已核帧区间和耗时。用原操作 ID 调用 skylines_simulation_advance_cancel 请求停止后续批次，再沿原操作查询终态。

## 区分活动与历史来源

省略 \`source\` 表示 \`live\`；显式 \`source: "history"\` 才请求已发布的持久终态记录。活动查询失败不会静默改为历史查询。历史在 \`source.kind\` 中保留发布格式，在 \`source.checkpoint\` 中保留生产者、存储身份和水位，并返回观测年龄，不是当前城市状态，也不授予写权限；完整性验证不证明新鲜度。需要当前实例或世界身份时，另用 \`system.context\` 核对。

## 联合读取事实

- \`saveFound\` 返回保存目标，分别保留原生返回值、完成事件和文件证据。活动记录的回执仍可能为空。
- \`roadZoningFound\` 返回签准的 \`expectedNetAmount\` 和已确认的 \`settledNetAmount\`。结算字段为 null 表示没有记录到资金证据。结算后格子或入口仍可能待确认。
- \`found\` 只表示找到记录，应一起读取状态、\`mayHaveApplied\`、持久性与加载事实。找到记录或记录已持久化，不证明游戏操作成功，也不保证观测仍是当前状态。
- 活动或已发布历史的读档回执可带 \`reasonCode\`。\`LOAD_VERSION_MISMATCH\` 且 \`mayHaveApplied: false\` 时重新核对所选存档指纹。\`LOAD_CONTEXT_CHANGED\` 时刷新加载作用域。操作可能已应用时，沿原操作查询并核对当前游戏事实。
- \`unknown\` 和 \`mayHaveApplied: true\` 不能证明什么都没发生。已记录的原生返回值 \`false\` 必须原样保留，不能猜成成功，也不能由此断言绝无影响。
- \`pending\` 不是已完成的持久确认。传输报错、超时或取消等待，不证明底层操作已取消或失败。
- \`OPERATION_ADMISSION_BUSY\` 表示本次请求在准入前被拒绝。遇到此错误或 \`BUSY\` 时先查原键，活动查询确认 \`absent\` 且上下文仍有效，短暂等待后用同一提交键和参数重试。
- \`absent\` 只对该来源与观察点成立；上下文过期涉及受理资格，不会撤销其中已受理的操作。两者都不授权重放旧动作。
- \`RETENTION_NOT_COVERED\` 表示活动存储已不能证明所查历史身份；\`HISTORY_NOT_COVERED\` 表示已发布历史未覆盖它。两者都不等于从未存在、执行失败或可以重新提交。

回执不明时保留原身份，在有界等待内查询同一个操作，保留已证实完成的前缀和未决影响。相关来源不足以确定结果时，如实说明缺口，再通过实际已提供的能力取得有关新证据。不要编造进度、换键强行重试，或拿历史冒充当前事实。取消客户端等待与取消游戏操作是不同事件。

## 新建具名本地存档

游戏就绪后，用 Control 权限调用 \`skylines_task_context_issue\` 获取写入上下文并保留原提交键。用 \`skylines_save_create\` 提交原键和新存档名，\`maximumBytes\` 限制文件验证读取量，已有存档受覆盖保护。首次回执只报告受理状态。用原键或操作 ID 调用 \`skylines_operation_get\` 查询实际保存结果。

显式本地手动保存成功并绑定本次文件后，当前加载和原生菜单仍有效时，原版快捷保存会指向该本地档。存档包完整性以原操作回执为准。

新建档默认省略缩略图。将 \`capturePreview\` 设为 \`true\` 可请求原版缩略图。选择随原提交键保留。预览准备失败时，回执给出原因及未调用保存的状态。设备不支持或分配失败时，可用新提交键请求无缩略图保存。包内元数据明确省略缩略图时报告 \`SAVE_ARTIFACT_VERIFIED_WITHOUT_PREVIEW\`，核到匹配的包内纹理时报告 \`SAVE_ARTIFACT_VERIFIED_WITH_PREVIEW\`。证据不足时保留缩略图未确认和已核的存档包。

在主菜单或就绪城市查找存档时，用 \`skylines_saves_list\`，从 \`cursor: null\`、\`limit: 16\` 开始。即使是空页，也将上一页的 \`nextCursor\` 原样传给下一页的 \`cursor\`，返回 null 时结束。收到 \`LIST_CHANGED\` 或 \`SCOPE_CHANGED\` 后从首页重读。结合 \`cityId\`、\`lastModified\`、\`metadataAssetId\` 和 \`cloudStorage\` 选档。\`cloudStorage\` 有名称时是云档。条目含 \`referenceCandidateVersion\` 时是参考档，版本为 null 时仍是参考档。其余条目为本地档，\`readOnly\` 表示原版只读状态。覆盖需选择具备写入资格的本地手动档。

按确切版本重开本地档时，先用 \`skylines_local_save_fingerprint\` 传入所选资产 ID 和读取额度 \`maximumBytes\`，再把返回的 \`fingerprint\` 交给 \`skylines_save_reopen\`。指纹标识打开文件时所见的版本，重开时会再次核对。

显式覆盖手动本地档时，用 \`skylines_save_overwrite\` 提交档名、资产 ID、确切指纹和当前城市写入上下文。目标必须是当前加载来源或同次加载内已核验的成品。原生队列再核所见旧版本。\`SAVE_OVERWRITE_ORIGINAL_RESTORED\` 表示保存失败后原档已恢复并被游戏识别。\`SAVE_OVERWRITE_ORIGINAL_VERIFIED\` 表示原档恢复已核验，并保留原覆盖结果。收到 \`SAVE_OVERWRITE_RECOVERY_RETAINED\` 时保留原提交键和恢复文件。

游戏运行期间可用 \`skylines_save_overwrite_recover\`，凭原操作 ID 和当前写入上下文主动恢复。同样的参数返回本次尝试状态。解除冲突后用新写入上下文重试。核验完成后，原覆盖结果仍可通过 \`skylines_operation_get\` 查询。

使用列表页的作用域或 \`system.context\`，用 \`skylines_task_context_issue\` 签发上下文。用新提交键和选中的资产 ID 调用 \`skylines_save_reopen\`。云档传入该条的 \`cloudStorage\`、\`fingerprint: null\` 及可用的 \`cloudCandidateVersion\`。版本未确认或收到 \`LOAD_TARGET_CHANGED\` 时重新查看候选。用户要打开当前云端副本时可以省略候选版本。本地档传入已核验的包指纹或以 \`null\` 打开当前包。参考档传该条的 \`referenceCandidateVersion\` 和 \`fingerprint: null\`。字段为 null 或候选变化时重新读取列表。按原键查询结果，并在修改城市前为新代次签发上下文。

读档回执为 \`LOADED_PLAYTHROUGH_MISMATCH\` 时，保留原提交键，用 \`system.context\` 查看当前城市。确认玩家要进入的存档后，再继续写入。

## 读取原生自动存档设置

用 \`skylines_autosave_get\` 读取当前开关、间隔秒数、保留数和原版可选值。设置对当前用户的所有城市生效，保留数为 0 表示无限。原版负责触发和轮换。游戏内切换自动存档的启停时，原版可能立即清理超出保留数的旧自动档。

持有 Control 权限和当前菜单或城市的写入上下文时，可用新提交键调用 \`skylines_autosave_set\`，在 \`expected\` 填入所见三项值，在 \`desired\` 填入目标值。目标保留数有限时，改动启停或收紧保留数须经用户明确同意清理自动档，再设 \`allowPruning: true\`。用原键通过 \`operations.get\` 核对应用值与文件值。用 \`source: "history"\` 可读已发布的回执。

## 登记任务目标并按原键接续

用 \`system.context\` 获取当前就绪的游戏实例和加载代次，用这两个值及 Control 权限调用 \`skylines_task_context_issue\`。写入上下文自签发起有效 60 秒，绑定当前授权及加载。调用 \`skylines_task_create\` 之前保留 \`writeContextId\` 和自行选定的 \`requestId\`，然后提交原键和目标。这一步只登记任务目标。创建时若持久城市 ID 未知，后续目标修订始终绑定原实例和加载代次，\`tasks.list\` 会返回这个原始归属。

回执中断或重连后，用 Read 权限和原提交键调用 \`skylines_task_create_get\`。默认读取活动权威，\`pending\` 提供已分配的任务 ID，\`found\` 带当前保留的日志位置。显式传 \`source: "history"\` 可从已发布检查点查询原创建决定。查不到时保留覆盖或可用性状态。

用 Read 权限调用 \`skylines_task_goal_get\` 读取已记录的目标。\`selector\` 指定任务 ID、已确认目标修订、字段、偏移和本页上限。从零开始，按 \`nextOffset\` 继续，直到返回 null。标题和请求正文每页最多 512 个 Unicode 标量，限制及验收条件每页最多四项。续页沿用同一任务、修订与字段。显式查询历史时读取已发布检查点，缺少该修订时返回覆盖缺口。

修订目标前先签发当前写入上下文，核对现有目标修订及控制版本。用 Control 权限调用 \`skylines_task_goal_revise\`，提交两个预期版本、完整新目标和事先保留的提交键。成功后目标修订加一，控制版本保持原值。回执中断时用 Read 权限及原键调用 \`skylines_task_goal_revise_get\`，需要出版决定时显式选历史。并行修改发生冲突时，先读当前目标和版本再决定如何继续。

## 查询任务停止决定

\`tasks.list\`（\`skylines_tasks_list\`，Read 权限）读取当前连接中的保留任务。创建待确认时，标题和控制版本尚不可用。停止已请求时也可能仍待确认。\`tasks.stop\`（\`skylines_task_stop\`，Control 权限）接收已知 \`taskId\` 与 \`expectedControlVersion\`。结果不明时保留这个原始组合，用 \`tasks.stop.get\`（\`skylines_task_stop_decision_get\`，Read 权限）查询。省略 \`source\` 表示活动来源，需要已发布的保留决定时显式选历史。保留原提交键和日志事实。\`TASKS_UNAVAILABLE\` 和 \`HISTORY_NOT_COVERED\` 均表示该决定仍未知。

停止回执记录的是任务控制决定。\`pending\` 不表示所有动作都已停止；决定已持久化也不会撤销既有效果，更不能证明实际工作已经结束。它不会暂停 AI 模型、对话或整个游戏。旧格式日志的权威会明确返回 \`TASKS_UNAVAILABLE\`。`,
  },
  {
    guideId: 'planning', revision: '34', language: 'en',
    title: 'Plan from evidence and the current user task',
    summary: 'Use game evidence to advise a player, compare plans and follow through on work they delegate.',
    capabilityRefs: planningRefs,
    bodyMarkdown: `# Begin with the current task

Record the user's objective, functional needs, acceptable scope and any stated style, budget or layout preferences. Keep the source of each preference clear. Do not assume a private city's habits, a preferred road pattern, building style or a universal beauty score. Ask for a decision when a meaningful unresolved tradeoff changes the task; ordinary implementation details need not create repeated approval steps.

Ground advice in game facts, explain consequential tradeoffs and point to the native controls when the player wants to act. For delegated work, preserve the agreed scope and report the observed result. Retain only the task constraints and evidence needed for game-side recovery.

Use \`guidance.search\` (\`skylines_guidance_search\`) and \`guidance.get\` (\`skylines_guidance_get\`) for relevant method guidance and \`capabilities.describe\` (\`skylines_capability_describe\`) to inspect the capabilities actually supplied. Static guide text and schemas do not supply current city facts, current permission, funds, unlocks, installed content or action qualification. \`system.context\` supplies identity/state information, not a full city survey.

## From plan to verified work

The \`building-inspection\` guide gives the current road, zoning and standalone building workflow. Compose the available actions and keep each step's receipt. Check runtime eligibility before advancing.

1. Obtain relevant current facts with their instance/world identity, scope, units, completeness and observation point. Distinguish direct observations, derived results, user preferences and assumptions.
2. Resolve the intended objects or region precisely. Check the requested shape, extent, orientation, height, connections and attachments rather than relying on a name or a rectangle alone. Compare a few useful alternatives when the task has a real tradeoff.
3. Check current normal game rules and qualifications through the corresponding trusted capability. Verify geometry, effects and costs in an actual supported preview; do not bypass validation or treat arithmetic or attractive concept art as an in-game result.
4. Execute only within the user's current scope and actual permissions. Preserve the plan and original operation identities. Use the supplied operation query, including \`operations.get\` where applicable, to resolve progress and uncertainty without replay.
5. Read back actual created objects, shape, connections and effects before calling the task complete. Report unverified effects and subjective player feedback separately from measured results. Revise the affected remainder when evidence requires it; do not discard a proven completed prefix.

## Keep the plan useful as the city changes

To choose a map for a new game, use \`skylines_new_game_maps_list\` in the main menu with Read permission. Start with \`{"cursor":null,"limit":16}\` and pass back each \`nextCursor\` unchanged until it is null. The page follows the current native filter. Use the map and data asset IDs to distinguish entries with the same name. Set \`includeOptions: true\` to also read the published mode IDs and unlocked theme IDs, using the same page position. Keep the same includeOptions setting across pages. Restart from the first page after \`LIST_CHANGED\` or \`SCOPE_CHANGED\`.

To start the chosen map, use the current menu scope with \`skylines_task_context_issue\` and Control permission. Use \`selectedModeId\` to keep the current mode, or select a published ID from \`options.modeIds\`. Pass both map asset IDs, the submission key, mode ID, traffic side, and disaster setting to \`skylines_new_game_start\`. Select an unlocked theme from \`options.themeIds\`. Pass \`null\` for the city name or theme to use the game's choice. Check the outcome with \`skylines_operation_get\` using the original key or operation ID.

Before continuing a game, call \`skylines_continue_game_get\` with \`{}\` and Read permission. \`savedGame\` reports the last save recorded by the stock menu, its saved city facts, read-only status, and the cloud store name when known. If a candidate version is unavailable, \`versionUnavailableReason\` explains why. \`runningGame\` reports the active city and its loading generation. Use \`skylines_city_overview\` for current city figures in that generation. \`none\` means the menu has no identifiable last save. Read again after a transition.

To continue the confirmed menu candidate, use \`skylines_continue_game\` with Control permission, a submission key from the observed menu scope, and the observed \`metadataAssetId\` and \`candidateVersion\`. A read-only save can be chosen explicitly through the native save list when available. Query the original key for the loading result, and read a fresh candidate if it changed. For \`runningGame\`, keep working in the loaded generation.

When the player asks to launch, use \`skylines_game_launch\` with Control, a new random \`requestId\` and explicit \`hideWindow\` and \`lowPower\` choices. Keep the ID for \`skylines_game_launch_get\` to check process creation, current status and observed window attachment, even before connection. A confirmed visible window, an unverifiable visibility event, changed window conditions, failed transfer and timeout have distinct results. Use \`skylines_context\` for menu or city readiness. For \`outcome-unknown\` or \`no-receipt\`, look up the same ID.

After the game connects, use \`skylines_game_launch_presentation_get\` with Control and the original ID to read its current presentation stage and a game-thread sample. Use the sampled fields to confirm applied settings. The target frame rate is a setting. Use fresh measurements for rendered FPS or simulation throughput.

When the player explicitly asks to take over, call \`skylines_game_launch_release\` with the original launch ID. If it returns \`pending\`, use the same ID to check again. A \`released\` result confirms that the game returned the overrides it owned.

When the user asks to exit, use \`skylines_game_exit\` with Control and a current submission key. For save and exit, first confirm a save in the current loaded city and pass its operation ID as \`saveOperationId\`. Pass \`null\` when the user chooses to quit without saving. Use the original key to query the request. \`GAME_EXIT_REQUESTED\` means the native quit call was made. Use an explicit history query with the same key to retrieve the published request after disconnect. The history response may include the original process observation. A gone process with no exit code leaves the outcome unknown.

For expensive work, use \`skylines_system_resources_get\` with \`{}\` and Read permission. Use CPU affinity, physical availability, system and process commit headroom, and the cost of the work to size optional batches. Process address space and working set are separate byte counts. \`graphics\` reports the game’s graphics API, estimated video memory in MB, and whether the device supports save-preview readback. \`null\` means the observation is unavailable. Keep capacity for saves, cancellation and reliable results.

Keep distant areas at the level of purpose, relationships and constraints. Refine the near-term area and its dependencies. For work about to be built, obtain the required native geometry, impacts and cost checks for that area.

For important facilities or areas, retain why the current design was chosen, whether it is temporary or transitional, and any known review or replacement condition. Do not invent a missing rationale. Growth, unlocks, changed demand or observed problems may invalidate a formerly adequate layout. Preserve what was actually built and the original operation results; reassess current suitability separately. Revise the affected future work without replaying the completed prefix or silently changing an accepted action. If the impact is unclear, mark it for review.

When continuity is required, prove the replacement's actual service or connection before removing the old one. An explicitly accepted demolish-then-rebuild plan may allow an interruption, but its affected users, costs, protection and recovery steps must be clear. A higher-level facility does not automatically replace every distinct function of a smaller one.

To keep a save as a task checkpoint, include \`task\` with the task ID and its current goal and control versions in \`saves.create\` or \`saves.overwrite\`. When resuming, use \`tasks.resume.get\` (\`skylines_task_resume_get\`) with the original task ID. It prefers an exact match to the loaded local package. For a confirmed local source, the asset ID can identify a unique older checkpoint while its version remains \`assetOnly\`. \`latestSaveOperationId\` identifies the latest checkpoint. Pass \`checkpointPage: {}\` to find other retained receipts by save name and fingerprint. Use \`nextAfterOperationId\` as the next page's \`afterOperationId\`, or pass a save operation ID to compare one receipt. Check the current file version before reopening it. Use loadBinding to distinguish an existing task binding (current), an exact checkpoint for the current task revision (verifiedCheckpoint), and a load that needs evidence rechecked (needsRecheck). Recheck live objects and task conditions after a new generation. Leave a stopped task stopped. Use \`tasks.goal.get\` for the relevant goal fields.

When the persistent city identity is unavailable, reopen the exact linked save through \`saves.reopen\`. With a retained successful save under the same task, goal revision and control version, use a fresh write context to revise that task through \`tasks.goal.revise\` or explicitly link the next save.

Retain the relevant objective, constraints, area, proven results, open problems and next few steps. Keep queries and geometry bounded. Opening a planning view leaves simulation and construction under player control.

## Check the domain, not just the object count

These are checks to request from supplied capabilities, not claims that this build already supplies them:

- Roads: compare roles, declared growth assumptions, required movements, conflict and downstream capacity. Check real widths, curves, heights, merge alignment and generated lanes. Bus-only lanes must not silently remove the only ordinary-car movement. A compact option must still serve the same required directions; a dead end may already have a valid native U-turn. No intersection type or fixed lane count is universally best.
- Sites and buildings: compare the full main structure, attachments, entrances, resources, terrain and environmental effects together. Read actual effects, stacking conditions and costs instead of judging by names or levels. For accumulating services, distinguish stored amount, remaining capacity, processing or transfer rate, and emptying destination.
- Travel and industry: check relevant homes, jobs, schools, services, hubs and production destinations in the task's scope. Follow entrances, internal paths, interchange and dispatch through to actual arrival, processing or transport. Distinguish configured capacity from observed throughput; one valid path does not prove all demand is covered.
- Changes: preserve intentional open space and protected objects. Treat requested shapes, native candidates and built results separately. Apply current normal limits even when a low-level setter would accept more. Compare alternatives using compatible observations, and disclose missing evidence instead of assuming a complete survey.

Player actions can change the facts during work. Recheck affected evidence and qualification instead of taking over the player's mouse, keyboard, selection or active tool. Concurrent in-game isolation remains unverified in this build.`,
  },
  {
    guideId: 'planning', revision: '34', language: 'zh-CN',
    title: '依据证据与当前用户任务规划',
    summary: '用游戏事实帮助玩家判断、比较方案，以及跟进明确委托的游戏工作。',
    capabilityRefs: planningRefs,
    bodyMarkdown: `# 从当前任务出发

记录用户的目标、功能需要、允许范围，以及已明确的风格、预算或布局偏好，并保留各项偏好的来源。不默认套用私人城市习惯、某种路网、建筑风格或通用美观总分。只有未解取舍会实质改变任务时才请用户决定，不必为普通实施细节反复增加确认步骤。

玩家来询问玩法或现状时，读取有关游戏事实，说清它们支持哪些判断、还有哪些未知，以及玩家接下来能做什么。选项确实会带来不同结果时，再比较取舍。玩家想自己操作时，在已知的情况下说明对应的原版工具或设置。玩家明确委托时，按约定范围执行并报告实际生效结果。对话和通用偏好留在客户端，游戏任务只保留执行和接续所需的目标、约束与证据。

通过 \`guidance.search\` (\`skylines_guidance_search\`) 与 \`guidance.get\` (\`skylines_guidance_get\`) 阅读相关方法，用 \`capabilities.describe\` (\`skylines_capability_describe\`) 核对实际提供的能力。静态指引和 schema 不提供当前城市事实、权限、资金、解锁、已装内容或操作资格；\`system.context\` 提供身份与状态，并非完整城市调查。

## 从规划到可核实的施工

\`building-inspection\` 指引提供当前的道路、分区与独立建筑流程。组合已有动作，每步保留自己的回执，核实现场满足条件后再继续。

1. 取得有关当前事实，核实例与世界身份、范围、单位、完整性及观察点；区分直接观测、推导结果、用户偏好和假设。
2. 精确解析目标对象或区域，核对所需形状、边界、朝向、高程、衔接与附属，不能只凭名字或一个矩形判断。有实际取舍时比较少量有用方案。
3. 通过对应可信能力核当前正常游戏规则与资格，在实际支持的预览中检查几何、影响与费用；不绕过校验，也不拿数学计算或好看的概念图冒充实机结果。
4. 仅在用户当前允许范围和实际权限内执行，保留计划及原操作身份；使用实际提供的结果查询，适用时包括 \`operations.get\`，核进度与未知结果，不重放。
5. 回读实际生成对象、形状、衔接与效果，再判断是否完成；未验证影响、主观玩家评价和实测结果分别说明。证据要求修改时只修受影响的剩余部分，保留已证实完成的前缀。

## 让规划随城市发展继续有用

选新建地图时，在主菜单持 Read 权限调用 \`skylines_new_game_maps_list\`。从 \`{"cursor":null,"limit":16}\` 开始，将上一页的 \`nextCursor\` 原样传给下一页的 \`cursor\`，为空时结束。列表跟随原版当前筛选，用地图和数据资产 ID 区分重名条目。传 \`includeOptions: true\` 可在同页读取原版发布的模式 ID 和已解锁主题 ID。续页沿用同一个 \`includeOptions\` 设置。收到 \`LIST_CHANGED\` 或 \`SCOPE_CHANGED\` 后从首页重读。

选好地图后，持 Control 权限按当前菜单的实例和代次调用 \`skylines_task_context_issue\`。沿用当前模式可用 \`selectedModeId\`，也可在 \`options.modeIds\` 中选择模式。用提交键、两个地图资产 ID、模式 ID、交通侧和灾害设置调用 \`skylines_new_game_start\`。主题可选 \`options.themeIds\` 中的已解锁项，城名或主题也可传 \`null\` 由游戏选定。用原提交键或操作 ID 调用 \`skylines_operation_get\` 查询结果。

继续游戏前，持 Read 权限以 \`{}\` 调用 \`skylines_continue_game_get\`。\`savedGame\` 给出原版菜单记录的最近存档、城市资料、只读状态及已确认的云存储名称。候选版本为空时可查看 \`versionUnavailableReason\`。\`runningGame\` 给出当前城市和加载代次。要读该代次的实时城市数据，用 \`skylines_city_overview\`。\`none\` 表示菜单没有可识别的最近存档。切换后重新查询。

确认菜单候选后，持 Control 权限调用 \`skylines_continue_game\`，提交本次菜单范围的原键及预览中的 \`metadataAssetId\` 和 \`candidateVersion\`。原版列表可见的只读档可显式选取。用原键读回实际加载结果，候选变化后重新读取。\`runningGame\` 可以直接在当前代次继续工作。

玩家要求启动时，持 Control 使用 \`skylines_game_launch\`，生成随机 \`requestId\` 并明确选择 \`hideWindow\` 和 \`lowPower\`。即使游戏尚未连接，也可用 \`skylines_game_launch_get\` 按原 ID 查进程创建、当前状态和窗口挂接观测。回执区分确认露窗、显示事件无法核验、窗口条件变化、移交失败和等待超时。用 \`skylines_context\` 确认菜单或城市就绪。\`outcome-unknown\` 或 \`no-receipt\` 时按原 ID 复查。

游戏接入后，持 Control 权限用 \`skylines_game_launch_presentation_get\` 按原 ID 查当前阶段和游戏线程采样。依据各字段确认当前生效值。目标帧率是设置值，实际渲染 FPS 和模拟吞吐需要实测。

玩家明确要求接管时，持 Control 权限使用 \`skylines_game_launch_release\`，传入原启动 ID。\`pending\` 时用同一 ID 复查。\`released\` 表示本次覆盖已归还。

用户要求退出时，持 Control 权限和当前提交键调用 \`skylines_game_exit\`。需要保存时，先确认当前加载范围的保存已完成，再将该次操作 ID 填入 \`saveOperationId\`。用户明确无需保存时传 \`null\`。用原提交键查询。\`GAME_EXIT_REQUESTED\` 表示已调用原版退出接口，断开后可用原键显式查询已发布历史。离线查询同时观察原进程。仅确认原进程已消失时，退出码和退出是否正常仍未知。

安排高成本工作前，持 Read 权限以 \`{}\` 调用 \`skylines_system_resources_get\`。按 CPU 亲和范围、可用物理内存、系统和进程提交余量及操作成本确定可选批次。进程地址空间和工作集分别以字节计。\`graphics\` 给出游戏实际使用的图形 API、估计图形内存（MB）和存档预览回读能力。\`null\` 表示观测缺失。保留保存、取消和可靠回执所需容量。

远期区域保留用途、关系和约束。细化近期要施工的范围及其依赖，核齐该范围的原生几何、影响和费用。

对重要设施或区域保留当前选择依据、是否临时／过渡以及已知复评或替换条件；不知道原理由就保留未知。增长、解锁、需求变化或实际问题可能使原先合适的布局过时。已建事实和原操作结果保留，当前是否适用另行评估；修订受影响的未来工作，不重放已完成前缀，也不静默改变已受理动作，影响不明则明确待复审。

任务要求持续服务或连接时，实际接替后才撤旧。明确受理的先拆后建可以允许中断，但须说明受影响使用者、费用、保护和恢复步骤；等级更高的设施不自动替代小设施的每一种独有功能。

需要保存任务接续点时，在 \`saves.create\` 或 \`saves.overwrite\` 的 \`task\` 中传入任务 ID、当前目标修订和控制版本。接续时用原任务 ID 调用 \`tasks.resume.get\`（\`skylines_task_resume_get\`）。它优先返回与当前本地包完全匹配的保留检查点。确认来源是本地档后，可按资产 ID 找到唯一的较早检查点，此时 \`assetOnly\` 表示版本仍待确认。\`latestSaveOperationId\` 指向最近检查点。传 \`checkpointPage: {}\` 可按名称和包指纹找到其他仍保留的回执。将 \`nextAfterOperationId\` 用作下一页的 \`afterOperationId\`，也可传保存操作 ID 核对指定回执。重新打开前先核对当前文件版本。用 loadBinding 区分任务已绑定当前加载（current）、本次加载匹配任务当前修订的确切检查点（verifiedCheckpoint），以及仍需核实绑定依据（needsRecheck）。切换代次后重新核实现场对象和任务条件。已停止的任务保持停止。按需用 \`tasks.goal.get\` 读目标字段。

没有可信的持久城市 ID 时，通过 \`saves.reopen\` 打开确切的关联存档。确认仍保留同任务、同目标修订和控制版本的成功保存后，用新代次的写入上下文调用 \`tasks.goal.revise\` 修订原任务，或显式关联下一次保存。

接续时保留必要目标与约束、当前区域、已证实的成果、未解问题和近期步骤。查询与几何按需取用，打开规划页时模拟和施工仍由玩家控制。

## 核功能链，而不只数对象

以下是对实际提供的能力应提出的检查，不表示当前构建已经具备它们：

- 道路：按职责、明确增长假设、必要运动、冲突及下游容量比较方案；核真实断面、曲线、高程、分合流对齐和生成车道。公交专道不能悄悄挤掉普通车唯一必要方向；紧凑方案仍须承担相同方向，尽端可能已有正常原生掉头。没有普遍最优的路口类型或固定车道数。
- 场址与建筑：主体、附属、入口、资源、地形和环境影响联合比较；读取真实效果、叠加条件和成本，不只按名字或等级判断。积累型服务区分存量、剩余容量、处理／转移速率及清空去向。
- 出行与产业：在任务范围内核相关住宅、就业、学校、服务、枢纽和生产目的地；从入口、内部路径、换乘和派遣追到实际到达、处理或运输。配置容量与实测吞吐分开，一条路径通过不证明全部需求已覆盖。
- 修改：保留有意留白和保护对象，分别核请求形状、原生候选和实建结果。底层setter接受数值也须遵守当前正常限制；比较使用相容观测，缺证据明确说明，不把局部调查说成完整覆盖。

玩家操作可能在工作过程中改变事实，应重核受影响证据与资格，不夺取玩家鼠标、键盘、选择或活动工具。当前构建尚未验证游戏内并行隔离。`,
  },
  {
    guideId: 'module-runtime', revision: '4', language: 'en',
    title: 'Read the runtime module registry',
    summary: 'Capture and page one bounded loader observation, distinguish missing fields from false values, and preserve its instance, profile and coverage boundaries.',
    capabilityRefs: moduleRefs,
    bodyMarkdown: `# Observe the current process

\`system.modules.get\` (\`skylines_module_runtime_get\`, Read permission) observes executable entries registered in the current process's native module loader. It does not enumerate all installed or subscribed packages, prove which modules are enabled, list every asset pack, certify module health, or establish provider compatibility. Assembly names are the original loaded assembly identities, not guessed marketplace names. Database categories do not establish a store origin.

Use \`capabilities.describe\` if you do not already have this capability's current complete contract. Use \`system.context\` separately for current instance/world identity. A loader observation is not a city survey or a new permission grant.

## Capture, then page the same observation

1. Request \`{ "kind": "capture" }\`. Keep the returned \`snapshotId\`, \`instanceId\`, capture times, expiry and coverage together.
2. If \`nextOffset\` is non-null, request \`{ "kind": "page", "snapshotId": "<the returned ID>", "offset": <nextOffset> }\` on the same profile incarnation. Continue using that same ID; pages do not recapture the registry.
3. Each page contains at most 16 rows from an observation of at most 128 rows. The observation is retained for five minutes, subject to the game-side service lifetime. A newly published capture replaces that profile's prior observation, so old references become unavailable. Another profile cannot use those references; recreating the same profile name does not preserve its incarnation.

\`complete: true\` means the current registered sequence was exhausted during capture, not that every installation or initial load was covered. Read \`firstInitializationComplete\` separately; false does not diagnose a specific failure. \`restartRequired\` reports the loader's current flag and does not restart the game.

With \`TIME_LIMIT\` or \`ENTRY_LIMIT\`, the observation is a partial prefix and \`totalCount\` is unknown. \`nextOffset\` only traverses the captured prefix. A null next offset does not establish that no other modules exist. \`visited\` may exceed \`observedCount\` by one because a bounded lookahead or an unfinished row was not published. Do not merge pages from separate captures into one purported complete list.

## Interpret facts without filling gaps

Read raw \`loaderStateCode\`, its label, \`assemblyPresent\`, \`instanceCount\` and \`hasLoadError\` together. A present assembly does not prove successful initialization or working features. A future state code is \`unrecognized\`, not healthy. \`fieldIssues\` explains unavailable or invalid fields; a missing parent entry or asset covers its dependent null fields. An absent assembly naturally has no loaded name or version. Null is not false or zero.

\`assetGuid\` is an observed native value, not a stable marketplace package key or unique row identity. An ordinal identifies a row only within its snapshot. No filesystem paths, raw loader errors, credentials or dependency details are returned by this capability.

If unavailable, preserve its fixed reason. \`BUSY\` means the bounded service cannot accept that read now; \`REGISTRY_CHANGED\` means capture could not preserve the enumerated sequence. \`SNAPSHOT_UNAVAILABLE\` calls for a fresh capture; \`PAGE_OUT_OF_RANGE\` calls for checking the offset against the same observation. Cancelling a wait is not proof that native collection has ended. Reading this capability does not launch the game, change mods, load a save or take over player input.`,
  },
  {
    guideId: 'module-runtime', revision: '4', language: 'zh-CN',
    title: '读取运行时模块注册观察',
    summary: '捕获并分页读取同一次有界加载器观察，区分字段缺失与否，并保留实例、profile 和覆盖范围。',
    capabilityRefs: moduleRefs,
    bodyMarkdown: `# 观察当前进程

\`system.modules.get\`（\`skylines_module_runtime_get\`，Read 权限）观察当前进程原生模块加载器中已注册的可执行条目。它不等于全部安装或订阅目录，不证明模组已启用，不包含全部资产包，也不认证模组健康或 provider 适配。程序集名保留实际加载身份，不猜成市场名称；数据库类别也不证明商店来源。

尚未掌握当前完整契约时，先用 \`capabilities.describe\` 读取。当前实例和世界身份另用 \`system.context\` 核对；加载器观察不是城市调查，也不授予新权限。

## 先捕获，再读取同一观察的后续页

1. 请求 \`{ "kind": "capture" }\`，一起保留返回的 \`snapshotId\`、\`instanceId\`、捕获时间、期限与覆盖说明。
2. \`nextOffset\` 非空时，在同一 profile incarnation 下请求 \`{ "kind": "page", "snapshotId": "<返回的 ID>", "offset": <nextOffset> }\`。始终沿用同一 ID；分页不会重新捕获注册项。
3. 每页最多 16 行，一次观察最多 128 行，保留五分钟且受游戏侧服务存续期限制。新的 capture 成功发布后替换该 profile 的旧观察，旧引用随之不可用。其他 profile 不能使用这些引用；同名 profile 重新创建后也不是原 incarnation。

\`complete: true\` 只表示本次已遍历完当时的注册序列，不表示覆盖全部安装内容或所有初始加载。应另读 \`firstInitializationComplete\`；false 不能诊断某个具体失败。\`restartRequired\` 只是加载器当前标记，读取它不会重启游戏。

出现 \`TIME_LIMIT\` 或 \`ENTRY_LIMIT\` 时，只覆盖捕获到的前缀，\`totalCount\` 未知。\`nextOffset\` 只遍历这个前缀；next 为空不表示没有更多模块。一次有界探测或未完成行不会发布，故 \`visited\` 可比 \`observedCount\` 多一。不要把不同 capture 的页拼成声称完整的一份目录。

## 联合读取事实，不填补缺口

一起读取原始 \`loaderStateCode\`、对应标签、\`assemblyPresent\`、\`instanceCount\` 与 \`hasLoadError\`。程序集存在不证明初始化成功或功能正常；未来状态码标为 \`unrecognized\`，不能当健康。\`fieldIssues\` 说明字段不可用或无效；缺失父 entry 或 asset 已覆盖其依赖的空字段，不重复列问题。程序集不存在时，名称和版本自然为空；null 不等于 false 或零。

\`assetGuid\` 是观测到的原生值，不是稳定市场包键，也不保证行唯一。ordinal 只在该 snapshot 内标识一行。本能力不返回文件路径、加载错误原文、凭据或依赖详情。

不可用时保留固定原因：\`BUSY\` 表示有界服务暂不能受理；\`REGISTRY_CHANGED\` 表示捕获无法保住所枚举序列；\`SNAPSHOT_UNAVAILABLE\` 需要重新 capture；\`PAGE_OUT_OF_RANGE\` 应按同一观察核对 offset。取消等待不证明原生采集已经结束。读取不会启动游戏、改模组、加载存档或接管玩家输入。`,
  },
  {
    guideId: "building-inspection", revision: "62", language: "en",
    title: "Build a road, zone its frontage and inspect buildings",
    summary: "Use scoped game data to prepare and verify roads, zoning and standalone buildings.",
    capabilityRefs: constructionRefs,
    bodyMarkdown: `# Inspect one current building

The source remains \`SELECTION_SOURCE_NOT_READY\` until a native selection change is observed after this load. If the object was already selected before connecting, or the selection stays unchanged, the player may need to select another object once and then select the intended building. This tool never does that for the player.

Call \`buildings.inspect:2\` (\`skylines_building_inspect\`, Read permission) with \`{"target":{"kind":"selectedInfo"}}\` for the native information panel's last published selection cache. It does not refresh/filter/select, open the panel or take the active tool. Capture frames date this read; \`selectionSourceUpdatedFrame:null\` means the cache's last refresh is unknown, including after a load. The reply does not identify the instantaneous pointer target.

For a known object use \`{"target":{"kind":"entityRef","ref":{"instanceId":"<scope instance>","generation":"<scope generation>","index":42,"version":7}}}\`. All four fields are required. Returned object/prefab/road-edge/relation refs inherit the common scope. Add that exact instanceId and generation before reusing a relative ref. Names, coordinates or indices alone cannot identify an object across loads. Unknown cityId does not prevent a scoped read.

\`relationLimit\` defaults to 8, accepts 1 through 16 per group. subObjects/subNets/installedUpgrades report buffer presence, native length, returned prefix and completeness. Missing/failed is not empty. These direct buffers are not a complete facility or attachment tree: industry hubs may use other relationships. There is no retained snapshot or continuation; later calls are new observations.

To find employers, use skylines_workplaces_get with the building's scope and entity reference, employer null and offset 0. Use an employer's reference for its roster. If directEmployer is true, the building reference can also be used as the employer. Follow nextOffset for another live observation of up to 16 slots. An absent roster has totalSlots null. Compare the employee's current assignment and presence separately. A person inside a shared building may work for another employer. Confirm specific commutes with route evidence.

To check a building's upgrade options, call skylines_building_upgrades_list with its scope, building reference and offset 0. Follow nextOffset even if a page contains fewer than 16 entries. Read observedInstalled together with installedCoverage. With partial coverage it is a lower bound. A null value means the tool lacks an installation count. The listed cost is the asset's base upgrade cost. Placement, availability and eligibility at the chosen site require their own checks.

For a specific option, pass the same scope and building, the row's slot, and its ref plus nativeId as upgrade to skylines_building_upgrade_preflight. Check locked, localLimit and cityLimit separately. A reached limit prevents another installation in that scope. A fixedPose gives the native control point in world metres with an xyzw rotation. Positioned upgrades and modules require a site. Refresh the catalogue on UPGRADE_CHANGED. Use the exact parent building if the tool reports PARENT_BUILDING_REQUIRED.

For a fixed upgrade, pass the same arguments to skylines_building_upgrade_definition_get. Set includeQuote and includeObjectSite to check the price and site. If newNetworkCourses is positive, set includeNetworkValidation before checking objectApplication. A prepared result covers the parent, upgrade, admitted zero-cost areas and network on the same site, including supported connections to existing roads. OverlapProposedArea identifies a proposed road segment that conflicts with a proposed area in this upgrade.

For existingConnections, use each road reference, curvePosition, roadPosition and attachedNodePosition to locate the connection. Check nativeReferenceRetained to confirm the staged reference. jointValidation reports collisions across affected roads and whether the check covered proposed areas.
After the collision result is clear, jointValidation.laneValidation can report the original lanes matched by the native generator and the new connectors, including their direction and endpoint. These are staged lane results.
Request includeQuote and includeNetworkValidation together for a linked road quote. Include includeObjectSite when the upgrade also proposes areas. constructionQuote.linkedNetwork lists new-segment costs and the original road references with their individual charges or refunds. A negative totalCost is a net credit in the preview.

With player approval, a covered quote and prepared objectApplication, call skylines_building_upgrade_install. Use the original scope, building, upgrade, slot and pose, and set quote.cost to totalCost. Use the original submissionKey with skylines_operation_get for the child, registration and charge. A negative charge is the actual refund, capped by the treasury. Null means settlement is unconfirmed.

To see the naming target, call skylines_object_name_get with scope.instanceId, scope.generation and object.index/object.version. A road segment resolves to the entire street. streetSegmentSlots counts native registry positions. A custom name with reason UNSET indicates that the game reported no custom name.

## Prepare a site

Use skylines_context to get the ready instanceId and generation. Reuse them as scope throughout the same load. In skylines_placement_assets_list start with group and page set to null. Pass a toolbar or group ref as group and its next value as page. Keep scope and group for each page. Restart that group on CONTENT_CHANGED. For the chosen asset combine ref.index, ref.version and nativeId. Check the native lock and direct content requirements.

Read and preview with Read permission. For each authorized write, call skylines_task_context_issue with the current instanceId and generation. Use its writeContextId and your distinct requestId as submissionKey. Keep the key before sending. Query skylines_operation_get with selector.kind set to submissionKey and the original key under selector.submissionKey. Query an uncertain result before taking further action. Refresh refs and previews after a load or candidate change.

## Build the road

Use skylines_network_asset_get to check the asset. Call skylines_road_definition_get with scope, asset, start, end and includeCandidateVersion: true. Each end can be ground (world x/z in metres), node (an exact ref), or edge (an exact ref and interior Bézier curvePosition). Use the network reads to find exact refs. The optional tangentIntersection gives a curve tangent control. Inspect the candidate geometry, attached roads, split pieces, validation and cost against current funds. A null candidateVersion leaves the preview incomplete.

With Control and authorization, send the original query as candidate, its candidateVersion and submissionKey to skylines_road_build. Use the original key to read the built edges and charge. If an existing edge was split, use the receipt's replacement refs in the receipt's scope for further reads.

## Zone the frontage

Use skylines_network_edge_get with the confirmed edge and zoneBlockOffset: 0. Copy nextOffset to zoneBlockOffset for the next page. Left and right follow startNode to endNode. zoningToggle shows whether the road asset supports the native toggle and which sides it allows. Recheck blocks marked refreshPending. Use skylines_zoning_cells_get for current cell centres and blocked cells, and skylines_zoning_lots_get for the confirmed block's lots.

Use skylines_road_zoning_preflight with the exact edge and intended enabledSides. Inspect affected blocks, occupied cells, registered entrances and netAmount. A positive amount is a cost, a negative amount is a refund and null means the amount is unknown. With Control and player authorization, send the original preview input as candidate, its non-null candidateVersion, its netAmount as expectedNetAmount, and a submissionKey to skylines_road_zoning_set. A side with occupied cells cannot be closed. Use the original key to check the settled amount, applied sides, cells and entrances. The treasury limit can reduce a refund.

Use skylines_zoning_types_list with scope and afterId: null, then pass each nextAfterId to afterId. From the selected unlocked entry copy id and prefab to target. Send scope, 3–16 polygon points in world x/z metres, and target to skylines_zoning_paint_preflight. Leave overwrite false to preserve existing uses. Explicitly use target: null to clear the area. Review the per-cell decisions. If coverage is partial, narrow the area. Submit only a non-null candidateVersion, the same parameters as selection, and submissionKey to skylines_zoning_paint. Query the original key and reread the affected cells. Verify growth and access separately.

## Place a standalone building

For a standalone ground asset, call skylines_building_definition_get with scope, asset, pose (world x, z and headingDegrees) and includeRootValidation: true. Heading 0 faces +Z and 90 faces +X. Check rootValidation.kind, issues and treasury. For an asset with one owned network point, such as WaterTower03, also request includeNetworkValidation. Check for one node, zero segments and zero area definitions. The build rechecks eligibility and the zero network cost.

With Control and authorization, call skylines_building_build with submissionKey and command. Copy the observed scope, asset and pose to command. Fill command.quote.position and command.quote.rotation with the observed position and rotation. Set command.quote.cost to rootValidation.initialRootCost. Use the original key to verify publication, the building ref and confirmed cost. Inspect the published building in the same loading scope before assessing its operation.

To rename with Control permission, pass the returned scope, requested ref as object, and target ref as expectedTarget to skylines_object_name_set. Keep the name on one line within 64 UTF-16 code units, or pass null to restore the original name. Keep the submission key and use skylines_operation_get to read the result, including the native display label when verified.

building.nativeLabel is the game’s rendered label in the active language. It may contain a player-set name. Use it for display or comparison alongside the scoped object ref. prefab.name describes the asset. If the native label is unavailable, its reason accompanies the missing value.

Transform uses world metres and quaternion xyzw. prefabLocalBounds is ObjectGeometryData metadata in asset-local metres, not complete facility footprint or runtime world bounds. lotCells is declared lot cells. baseConstructionCost is prefab metadata in game currency, not a placement quote, installed total or refund. locked only reads the active Locked marker. RoadEdge/exists is a stored relation/entity-presence check, not an entrance, reachability, dispatch or operation verdict. Raw flags/masks preserve native fields. None establishes ownership, collisions, funds or normal placement qualification; PrefabSystem.IsAvailable is never called.

Preserve null and reason; oversized names/IDs are unavailable, never shortened. Native PrefabID does not prove installation or subscription. MENU/LOADING/NO_SELECTION/SELECTION_CHANGED/CONTEXT_MISMATCH/ENTITY_UNAVAILABLE/SCOPE_CHANGED remain distinct. ENTITY_UNAVAILABLE cannot distinguish disappearance from an old version. DELETED/PREVIEW/NOT_BUILDING describe observed unsupported targets. Under-construction is not automatically Temp. Never choose the nearest object or fall back to raw tool selection.

Reading or cancelling a wait does not build or change simulation. Actual collector/publisher work remains owned until finished. Synthetic tests do not prove a normal-city selectedInfo positive sample or player/AI coexistence; keep their runtime evidence separate.`,
  },
  {
    guideId: "building-inspection", revision: "62", language: "zh-CN",
    title: "铺路、划分沿街用地与检查建筑",
    summary: "按当前存档查询、预检和回查道路、分区与独立建筑。",
    capabilityRefs: constructionRefs,
    bodyMarkdown: `# 检查本次加载中的一个建筑

本次读档后，先观察到原生选择变更才可读取，否则返回 \`SELECTION_SOURCE_NOT_READY\`。接入前已经选中，或选中对象一直没变时，可能需要玩家改选一次再选回目标；工具不会代选。

以 Read 权限，用 \`{"target":{"kind":"selectedInfo"}}\` 调用 \`buildings.inspect:2\`（\`skylines_building_inspect\`），读取原生信息面板最近发布的选择缓存。工具不刷新、过滤、选中、打开面板或接管活动工具。采样帧表示本次读取时刻；\`selectionSourceUpdatedFrame:null\` 表示缓存最后刷新时点未知，读档后也不能补造，不保证回复到达时光标下仍是该对象。

已有对象时，用 \`{"target":{"kind":"entityRef","ref":{"instanceId":"<捕获实例>","generation":"<加载代次>","index":42,"version":7}}}\`，四项缺一不可。返回的建筑、Prefab、路边及直接关系引用都相对于公共 scope，后续输入须补回该次 instanceId/generation；不能仅凭名称、坐标或序号跨读档复用。cityId 未知不阻止本次作用域读取。

\`relationLimit\` 默认 8，每组允许 1 至 16。subObjects/subNets/installedUpgrades 分别报告 buffer 是否存在、真实长度、返回前缀条数和完整性；缺失或失败不等于空。这三组不是完整设施或附属树，产业 Hub 可能通过其他关系连接。工具没有保留分页快照，再次调用是新观察。

查建筑里的雇主时，用 skylines_workplaces_get，传本次建筑的 scope 和实体引用，employer 填 null，offset 从 0 开始。选择具体雇主后把它的引用填入 employer。directEmployer 为 true 时，也可把楼本身作为雇主。用 nextOffset 读取下一次观察，每次最多 16 个槽。没有名册缓冲时 totalSlots 为 null。分别看岗位归属和所在楼宇。同楼市民可能属于另一家雇主，具体通勤仍需路径证据。

查询一座建筑可选的升级和模块时，用 skylines_building_upgrades_list，传本次 scope、building 和 offset: 0。按 nextOffset 续读，即使当页少于 16 条也继续。结合 installedCoverage 读 observedInstalled。只覆盖部分记录时，数量表示已确认的下界；null 表示本次未取得安装数量。回包费用取自资产的基础升级费用，实际场址、施工与安装资格需另行核对。

核对具体升级时，调用 skylines_building_upgrade_preflight。沿用 scope、building 和条目的 slot，将 ref 与 nativeId 组合为 upgrade。分别看 locked、localLimit 和 cityLimit。达到上限时，对应范围内不能再装一份。fixedPose 给出原生控制点，位置用世界米，旋转为 xyzw。选址升级与模块需要另选位置。遇到 UPGRADE_CHANGED 时重新读目录，遇到 PARENT_BUILDING_REQUIRED 时使用确切的主体建筑引用。

固定升级可用相同参数调用 skylines_building_upgrade_definition_get。开启 includeQuote 和 includeObjectSite 检查费用与场址。newNetworkCourses 大于零时，开启 includeNetworkValidation 后再检查 objectApplication。prepared 覆盖原建筑、新部件及通过联合占地校验的零费用区域和附属路网，涵盖已通过检查的既有道路接入。OverlapProposedArea 表示所列待建路段与本次新增区域发生碰撞。

networkValidation.kind 为 existingConnections 时，可以通过道路引用、curvePosition、roadPosition 和 attachedNodePosition 核对原版候选接点。nativeReferenceRetained 表示原版引用阶段是否在暂存路网中保留此接点。jointValidation 返回受影响的新旧路段的碰撞结果，并说明是否纳入本次拟建区域。安装前须取得足额报价并确认应用已准备。
碰撞预检通过后，jointValidation.laneValidation 可回报原版匹配到的旧车道及新接入车道的方向与端口。结果来自暂存路网。
读取接入既有道路的报价时同时开启 includeQuote 和 includeNetworkValidation。若本次还要新增区域，同时开启 includeObjectSite。constructionQuote.linkedNetwork 列出新增路段费用和每条既有道路的收费或退款。totalCost 为负表示预检净退款。

报价足额且玩家已确认，objectApplication 为 prepared 时，使用本次 submissionKey 和 command 调用 skylines_building_upgrade_install。沿用 scope、building、upgrade 和 slot。quote.position 与 quote.rotation 取自定义，quote.cost 使用 constructionQuote.totalCost。保留原提交键，通过 skylines_operation_get 核对原建筑、新部件及登记结果。回执的 charge 表示金库实际变化，负数为退款。金库上限可能减少实际到账，null 表示结算尚未确认。

查看命名目标时，用 scope.instanceId、scope.generation 和 object.index/object.version 调用 skylines_object_name_get。路段解析到整街。streetSegmentSlots 是原生登记位置数。自定义名称的原因是 UNSET 时，表示原版确认当前未设置。

## 准备场址

用 skylines_context 取得当前就绪的 instanceId 和 generation，同一次加载沿用这两个值作为 scope。调用 skylines_placement_assets_list 时，首页 group 和 page 均填 null。把菜单或分类的 ref 填入 group，沿用 scope、group 并把 next 填入 page 续读。遇到 CONTENT_CHANGED 时从该组首页重新读取。把选中资产的 ref.index、ref.version 和 nativeId 组成 asset，核对原生锁状态及直接内容条件。

读取与预检使用 Read 权限。执行玩家委托的写入前，把当前 instanceId 和 generation 传给 skylines_task_context_issue。用返回的 writeContextId 和本次独立 requestId 组成 submissionKey，发送前保留原键。向 skylines_operation_get 传 selector.kind 为 submissionKey，并把原键放进 selector.submissionKey。回包中断时先回查原键。读档、候选或现场变化后重新读取引用和预检。

## 铺路

先用 skylines_network_asset_get 核对资产。用 skylines_road_definition_get 传 scope、asset、start、end 和 includeCandidateVersion: true。端点可选 ground（世界 x/z，单位米）、node（确切节点引用）或 edge（确切边引用和边内 Bézier 参数 curvePosition）。通过路网读取取得确切引用。简易曲线可传切线控制点 tangentIntersection。查看实际候选曲线、邻接道路、拆分段、原生校验、报价及资金。candidateVersion 为空时，预检还缺必要事实。

取得 Control 权限及玩家授权后，把原道路定义输入填入 candidate，带同一 candidateVersion 和本次 submissionKey 调用 skylines_road_build。按原键读取实建路段和扣款。既有边发生拆分时，后续查询沿用原回执加载范围和新路段引用。

## 划分沿街用地

把确切实建边和 zoneBlockOffset: 0 传给 skylines_network_edge_get。将回包 nextOffset 填入 zoneBlockOffset 续读。左右沿 startNode 到 endNode 判定。zoningToggle 给出道路资产是否支持原版开关及当前允许的侧边。refreshPending 表示格块仍在刷新，随后复查。用 skylines_zoning_cells_get 读取实际格中心和阻塞状态，用 skylines_zoning_lots_get 读取已确认格块中的地块。

向 skylines_road_zoning_preflight 提供确切路段和计划允许的 enabledSides，查看受影响的格块、占用格、已登记的入口及净额 netAmount。正值为费用，负值为退款，null 表示净额无法确认。经玩家授权并取得 Control 后，向 skylines_road_zoning_set 提交原预检输入 candidate、非空 candidateVersion、原净额 expectedNetAmount 及 submissionKey。有占用格的一侧不能关闭。按原键回查实际结算、生效侧、格子和入口。城市余额上限可能减少实际退款。

用 skylines_zoning_types_list 传 scope 和 afterId: null，按 nextAfterId 续读。从已解锁的用途取 id 和 prefab 组成 target。用 skylines_zoning_paint_preflight 传 scope、3 至 16 个世界 x/z 多边形顶点及 target。overwrite 默认保留现有用途，明确清除时才用 target: null。核对逐格结果，覆盖不完整时缩小选区。仅在取得非空 candidateVersion 后，将同一份预检参数填到 selection，连同 candidateVersion 和 submissionKey 提交给 skylines_zoning_paint。按原键确认应用后再读实际格子，建筑成长和入口可达各自验收。

## 放置独立建筑

地面独立建筑用 skylines_building_definition_get，传同一 scope、asset、pose（世界 x、z 和 headingDegrees）及 includeRootValidation: true。朝向 0 度为 +Z，90 度为 +X。核对 rootValidation.kind、issues 和 treasury。水塔 03 等只有一个附属网络点的资产，可加 includeNetworkValidation 核对一个节点、零路段及零附属区域。提交时会复核资格及附属零费用。

取得 Control 和玩家授权后，用 skylines_building_build 提交 submissionKey 与 command。把观察结果的 scope、asset、pose 放进 command，原样复制 position 和 rotation 到 command.quote，cost 取 rootValidation.initialRootCost。按原键核建筑是否发布、返回的建筑引用及确认扣款，再用同一加载范围检查该建筑及实际运行条件。

改名需要 Control 权限。调用 skylines_object_name_set 时沿用返回的 scope，将 requested 填入 object，将 target 填入 expectedTarget。名称限单行，最多 64 个 UTF-16 代码单元。传 null 可恢复原名。保留提交键，用 skylines_operation_get 查询结果，读回校验通过后可取得原生显示标签。

building.nativeLabel 是游戏当前语言生成的原生标签，可能包含玩家命名。用它辅助显示和比对，精确定位仍用本次加载的实体引用。prefab.name 是资产名称。读不到原生标签时保留原因。

Transform 使用世界米及 xyzw 四元数。prefabLocalBounds 是 ObjectGeometryData 的资产局部米制包围盒，不是完整设施轮廓或运行时世界包围盒。lotCells 是声明的地块格数；baseConstructionCost 是游戏货币计的资产基础元数据，不是场址报价、已装总价或退款；locked 只读 Locked 标记。RoadEdge/exists 只说明存储关系和实体存在，不证明入口、可达、派遣或运营；flags/mask 保留原生字段。以上都不证明内容拥有权、碰撞、资金或正常放置资格，也不调用 PrefabSystem.IsAvailable。

字段 null 与 reason 联合保留，超长名称/ID 不静默截断，原生 PrefabID 不等于安装/订阅结论。MENU/LOADING/NO_SELECTION/SELECTION_CHANGED/CONTEXT_MISMATCH/ENTITY_UNAVAILABLE/SCOPE_CHANGED 分别保留；ENTITY_UNAVAILABLE 不能区分消失和旧版本。DELETED/PREVIEW/NOT_BUILDING 是观察到的不适用目标；施工中的正式建筑不自动等于 Temp。不按最近坐标换对象，也不回退原始工具选择。

读取或取消等待不会施工或改模拟，collector/publisher 真实结束前仍保有责任。合成测试不证明正常城市 selectedInfo 阳性或玩家与 AI 并行，二者须保留独立实机证据。`,
  },
  {
    guideId: 'transport-observation', revision: '1', language: 'en',
    title: 'Inspect stops, outside connections and parking fees',
    summary: 'Follow native transport and parking facts from the current map to exact stops, paths and policies.',
    capabilityRefs: transportRefs,
    bodyMarkdown: `# Inspect the current transport network

Read system.context and reuse both instanceId and generation as scope. With the fixed Launcher, use --cli tools --match transport, --cli describe TOOL and --cli call TOOL --json-file PATH. The CLI and MCP share the same arguments.

1. Call transport.outside.list with offset 0. Follow nextOffset and check the registered mode. Pass networkNode to network.node.get to inspect connected edges. When lineStop is true, the connection can be used directly as a stop reference.
2. Call transport.stops.list with stopOffset 0. Group stops by the exact station.facility reference. Query transport.stop.lines.get with that stop and routeOffset 0. The access field describes the local anchor; boarding describes activity during this observation. Verify a full walking route and actual transfer separately.
3. For a returned line, call transport.line.segments.get with segmentOffset 0. Read each segment with transport.segment.path.get and page null; then use the returned nextOffset and pathRevision. Restart that segment's pages on TRANSPORT_PATH_CHANGED. Report registration, path readiness and actual boarding or loading as separate findings.
4. Call economy.parking.get with parkingTarget.kind road or facility and its exact reference. A fee of 0 means free. Pending and closed lanes have their own counts. When an area feeSource provides a district or overlayDistrict, pass that reference to city.policies.get with offset 0. Observe actual charges separately from fee configuration.`,
  },
  {
    guideId: 'transport-observation', revision: '1', language: 'zh-CN',
    title: '核对站点、运输外联与停车收费',
    summary: '读取当前城市的交通外联、站点、路径与停车政策。',
    capabilityRefs: transportRefs,
    bodyMarkdown: `# 核对当前交通网络

先调 system.context，从结果取 instanceId 和 generation 组成 scope。固定 Launcher 可用 --cli tools --match transport 找工具，--cli describe <工具> 查参数，--cli call <工具> --json-file <文件> 提交查询。CLI 与 MCP 共用参数。

1. 用 transport.outside.list 传 offset: 0，沿 nextOffset 继续，核对运输方式。把 networkNode 交给 network.node.get 查相连道路；lineStop 为 true 的外联对象可直接作为站点查询。
2. 用 transport.stops.list 传 stopOffset: 0，按确切的 station.facility 汇总枢纽站点。把站点引用和 routeOffset: 0 传给 transport.stop.lines.get。access 给出本站接入锚点，boarding 给出采样时的乘降或装卸。两站间完整步行路径和实际换乘另行核对。
3. 用 transport.line.segments.get 传 segmentOffset: 0，得到有向区段。用 transport.segment.path.get 读取各区段，首页 page 为 null，续页沿 nextOffset 和 pathRevision。遇到 TRANSPORT_PATH_CHANGED，从该区段第一页重读。分别报告线路登记、路径就绪和实际乘降装卸。
4. 用 economy.parking.get 查询停车，parkingTarget 填 road 或 facility 及其确切引用。0 表示免费，待更新和禁停车道分别计数。feeSource 带确切地区引用时，把相应的 district 或 overlayDistrict 用作 city.policies.get 的 district，传 offset: 0 查政策。政策设定与实际扣款分别核对。`,
  },
] as const satisfies readonly PublicGuideTranslation[]);
