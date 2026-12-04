# 契约与派生代码

本目录是 SkylinesLink 组件间普通值的结构权威。活动能力以 `capabilities.json` 为准。原生写入共用提交键和受理回执，`operations.get` 按原选择器读取结果及历史覆盖。任务工具支持登记、修订、列清单、查询、分页读取目标和请求停止。任务执行、Plan 及完整领域操作仍在开发。

## 输入与派生

- `schemas/` 存放 JSON Schema 2020-12 有限产品子集。根 `$id` 使用不可变的产品契约修订，子定义不能改变 `$id` 或方言。
- `capabilities.json`：能力身份、修订、效果、输入输出引用和边界专用槽声明。动态模组文字不能修改这份注册定义。
- `fixtures/`：两端共用的合成输入、预期结果和测试模型；测试模型不进入产品能力目录。
- `ts/index.ts` 与 `cs/SkylinesLink.Contracts/Contract*.generated.cs` 包含生成的契约目录、类型、校验模型和 codec。
- `src/desktop/SkylinesLink.Deployment/Generated/`：同一发行 schema 的有限子集，使用 System.Text.Json，独立于游戏 Contracts/Newtonsoft。
- `schema-identities.generated.json`：已登记schema及保留历史的规范化原文指纹，同一ID不能改变原文。
- `semantic-identities.generated.json`：同一schema的受控边界/十进制语义，以及能力id/revision对应的效果、输入输出和公开调用名。保留不再活动的指纹，不恢复其活动目录。

生成器只读 schema、声明、测试模型与自身支持源，不依赖 Host 或游戏编译产物。派生文件可追踪；只修改源文件，再运行生成。`--check` 验证实际派生差异，不接受手工修补生成文件。

设施政策的日志命令和终态定义在 `schemas/operation-journal-record-v29.json`。`tools/contracts/schemas.mjs` 将同一事实展开到检查点 22、桌面捕获 21 和操作查询结果 27。展开后的完整文档经过现有身份锁及编译校验，客户端收到的仍是有界、自包含的 JSON Schema。

设施地区改配使用 `schemas/building-service-district-set-query.json`，由同一生成路径扩展日志 30、检查点 23、桌面捕获 22 和操作查询结果 28。

身份守卫在写任何派生输出前核两份已有指纹，未知配置字段、重复metadata路径、旧身份换义、缺失或损坏指纹均失败。元数据顺序不影响语义身份，能力description修字不改绑定；schema原文注解仍受原文身份约束。不锁compiled model或生成器版本。首次语义基线只覆盖核过的23份原文和两项当前能力，没有猜测早期临时绑定；这些构建守卫不替代可信Git/发行历史或代码审查。

## 有限结构和验证语义

支持闭对象、本地无递归 `$defs/$ref`、有界数组/字符串、boolean/null、有界 number/安全 integer，以及要求 `kind` 常量的闭合对象判别联合。未知关键词、无界集合、非法注解、改变引用基准的子 `$id`、重叠或不支持的分支在构建时失败；未引用的定义也检查。

nullable 与 required 分别表达。JSON Schema 关键词取交集：`type: [string, null]` 加不含 null 的字符串 enum/const，仍拒绝 null；明确的“枚举类型或 null”二分 `anyOf` 才允许该 null。C# 可选字段使用 `Optional<T>` 保留 absent/null/value，生成 codec 不注入 default 注解。

nullable的null分支也完整执行有限profile检查，不能在其未引用定义或注解中隐藏非法结构。TS直接普通值入口只接受密集数组和普通数据属性，拒绝holes、getter、序列化会丢失的字段及自定义对象/数组行为；不通过JSON往返清洗或执行getter来完成检查。合法null原型数据仍支持，显式undefined不等于字段缺失。

内部SLNK帧的固定字节样例在`fixtures/pipe-frame-v1.json`，由Node实际解码器/接收路径与net48共用源码读取。帧层长度为1到当前上限，单字节JSON仍须经后续Wire契约拒绝；超长声明分配前拒绝，非法UTF-8与不合法Wire消息分层处理，不把小载荷当成已认证请求。

字符串按Unicode标量计数，传输另核UTF-8字节。number使用有限binary64，integer限安全整数。规范十进制按字段元数据声明符号、位数及小数位，不接受指数、前导加号、多余前导零或负零；适用字段以当前schema／metadata为准，共享测试模型另核通用边界，不用早期无金额字段的切片概括现行目录。

`RegisteredPayload` 仅允许规定的请求 arguments/结果槽：外层验证后按能力 ID/revision 再验内层，结果须提供原调用捕获的 binding；不能把外壳合法当作可执行。`SchemaDocument` 只接受已编译 schema 的原文/身份，客户端不能提交任意 schema 注册能力。描述中的能力与其 schema 的业务关联仍由唯一能力目录负责。

TS `parseContractJson` 与 C# `ContractJson.Parse` 提供严格 JSON 入口：拒绝注释、单引号、裸键、尾逗号、非 JSON 数字和孤立 surrogate，重复键采用后值。C# 不直接依赖 Json.NET 的宽松解析行为。词法和普通值检查有有限深度、节点/成员、字符串及原文长度；当前数值是骨架防无界输入的初值，不能当作已测游戏性能预算。原始帧分配和流生命周期由通信层另负责。

C# 直接构造的 `JValue` 也须满足普通 JSON 值约束。Json.NET 的 `String/null` 内存形态在 validator 中安全拒绝为 TYPE；可空字段由 codec 明确输出 JSON null，不将内部空值误送到 Unicode 字符串检查。该形态无法写成 JSON 文本 fixture，另由托管入口直接构造回归。

## 消费入口

常规校验直接使用编译模型。C# 只在需要原文时解析所选 schema，返回的文档由调用者持有。TS 已加载的 schema 对象直接参与原文比较，按对象键和值、数组顺序及普通值比较。

TS 包为 `@skylineslink/contracts`。使用 `schemaIds`、`schemaById`、`capabilities`、`validateContract`/`requireContract`；注册官方 SDK 时绑定原 schema 与对应 validator。源码保持平台中立，不导入 Node、DOM 或 MCP。

C# 命名空间为 `SkylinesLink.Contracts`。使用 `ContractCatalog.ParseAndValidate`、`Validate`、`ContractCodec.Decode*`/`Encode*`；结构验证不能替代当前资金、解锁、权限和对象代次检查。JSON 库按游戏已有 13.0.2 API 兼容边界编译，Mod 不再分发另一份 Newtonsoft.Json。

`system.context:6` 在主菜单提供 `menuGeneration`，在就绪城市提供 `world.generation`。实体引用绑定 `instanceId` 和 `world.generation`。原生玩局用可空的 `world.cityId` 关联。就绪加载用 `world.sourceSaveAssetId` 和 `world.sourceSaveProviderId` 共同标识来源。提供方为 `local`、`cloud:<提供方>` 或未知的 null。已证本地包的确切加载用 `world.sourceSaveFingerprint` 带回字节数和 SHA-256。

`buildings.inspect:2` 返回 `building.nativeLabel`，取当前游戏的原生名称系统。`prefab.name` 仍表示资产名称。标签缺失时 `value` 为 null，`reason` 保留原因。后续仍用本次 `scope` 加 `object.index`、`object.version` 构造完整建筑引用。

`objects.name.get:1` 使用 `scope.instanceId`、`scope.generation` 和 `object` 的索引及版本。`requested` 回显原对象，`target` 提供命名目标。路段的目标是其街道聚合，`streetSegmentSlots` 为原生登记槽数。`customName` 的 `UNSET` 表示该目标当前没有自定义名称。

`saves.list:1` 和 `saves.continue.get:6` 从原版存档元数据读回城市身份、修改时间、存档只读状态及可确认的 `cloudStorage`。具名云档可按原生存储名及资产 ID 显式选择。本地确切版本用包指纹，原版继续提交用本次菜单预览的 `candidateVersion`。最近存档仍可识别时，预览保留其资料，并用 `versionUnavailableReason` 区分只读、原生无效和读取版本不可用。游戏已经运行时，继续预览带回该加载的资产和提供方。

`game.maps.list:3` 在主菜单提供地图身份、锁定、内容资格与当前模式。传 `includeOptions: true` 时同时返回 `options.modeIds` 和 `options.themeIds`。三组结果共用 `offset` 和 `nextOffset`，选项页每组最多取八个原生位置。选项来源无法读取时，相应字段为 null。用地图元数据和数据资产 ID 及实际选择提交 `game.new:1`，原生执行前重新核资格。

Deployment 使用 `SkylinesLink.Deployment.Generated.DeploymentContract.ParseCoreManifest` / `ParseActivationRecord`。路径归属、重复文件、哈希真实性与实际激活是 Deployment 的规则，不通过增添宽泛 schema 关键字代替。

操作查询沿用 query3。现行 `operations.get:29` 使用 lookup28。固定升级 `buildings.upgrades.install:2` 的 `quote.cost` 为签准净额，回执 `charge` 为原版金库实际变化，负数表示退款，null 表示未确认结算。SLHC21 保留签准升级，SLHC22 增加设施政策终态，SLHC23 增加设施地区改配终态。固定桌面入口按检查点格式核完整文件后投影请求的一条记录。

早期CP1／Native1编码夹具确认：默认STJ最大非BMP单条capture为17,472字节，Native1回复限32KiB；Newtonsoft Default的32条控制字符记录加SLHC结构共217,691字节，低于256KiB。这不覆盖后续Mixed／Native3的独立上限，也不是文件授权、进程峰值、AOT或实际游戏验收。

## 发现、授权与内部认证 2

`AuthorizationSnapshot` 与 `EnvironmentDiscovery` 是固定本地记录的同源结构；前者包含内部、外部两跳的独立凭据，后者不接受凭据字段或任意凭据路径。未激活授权快照允许 authorityEpoch 为 0；发现与握手必须为活跃代次。`externalHttpToken` 必须明确为字符串或 null，缺失不等同于未配置。最多 64 个 profile；文件字节预算、标识与小写 hex 语义、profile 唯一性、epoch 顺序和原子持久化仍由可信边界检查。

旧 `wire-authenticate:1` / `wire-authenticated:1` 保持不变。新入口明确使用 `WireAuthenticateV2` → `WireChallengeV2` → `WireProofV2` → `WireAuthenticatedV2`，对应 ID 修订 `:2`。Hello 仅携带公开身份与随机 nonce，不接受长期 token；成功回复携带实际实例、发行、profile 与代次，不能以描述文件中的 scope 替代服务端当前授权。结构验证不负责 HMAC、随机数生成、恒定时间比较或授权临界区。

认证证明的字段顺序、长度前缀与生命周期以设计 D11.1 为准。`fixtures/handshake-v2.json` 提供三组公开合成凭据与固定结果，分别覆盖 ASCII、UTF-8 请求 ID 和安全整数边界。预期 HMAC 由独立 Python `hmac`/`hashlib` 与 `struct` 计算，Node 测试再独立核对；Host 和运行时实际认证实现应消费这些固定结果验证，不能把测试用凭据用于运行配置。加密实现不生成进 Contracts。

## 进度与生效来源

`progression.get:2`（`skylines_progression_get`）返回本次加载范围内的登记地块、所有权、有效许可、发展点和里程碑奖励。529 Tiles 与 Achievement Fixer 的来源从实载模组登记确认。`provider` 或 `fixer` 区分已加载、未加载和来源不可用。已加载来源带原生资产 GUID、程序集版本和是否已核接口。来源无法核对时具体观测为 null。

`tileExpansion.settings` 是 529 Tiles 当前配置，维护费倍率以 1 表示原版基准。起始额外许可由 `grantedStartingPermits` 返回，单独统计本次世界已经存在的模组奖励。可购买额度取 `land.remainingPermits`，购买成本与维护费变化取当前原生报价。`achievements.gameEnabled` 是游戏当前成就资格标志，`fixerMonitoring` 是模组系统当前启用状态。具体成就的授予以平台为准。

## 地块与原生报价

`progression.land.get:2`（`skylines_land_get`）接受 `system.context` 返回的实例和城市加载代次。`tiles` 每页最多 32 格，返回地块身份、持有、是否初始地块、可用的中心坐标和当前许可余额。第一页的 `afterEntityIndex` 为 null，后续使用同一加载范围的返回游标。中心为游戏地图 X、Z 坐标，来源不可用时为 null。

`quote` 针对当前原版选择，返回选区实体及版本、`selectionFingerprint`、剩余许可、现金、购价和维护费变化。`restrictions` 给出正常购买的受阻原因，空数组表示当前报价可购。`UNLIMITED_MONEY` 时现金是游戏的有效上限。没有原生计算的负担或价格分别返回 null。一份报价最多 529 格，许可数量仍随当前游戏生效规则读取。

`progression.land.purchase:1`（`skylines_land_purchase`）需要 Control。使用原报价的加载范围、`selectionFingerprint`、`tileCount`、`expectedCost` 与 `expectedUpkeepChange`，配合同一加载范围的原提交键提交购买。受理后通过 `operations.get` 按原键或操作 ID 回读实际扣款、许可和所有权。

每次加载后从当前源重新查询。`world.sourceSaveAssetId` 和加载代次分别表示来源资产及本次运行范围，重载同一存档也得到新代次。接续可把本次加载指纹与已知保存回执核对，通过原任务及操作身份读回记录，并用新范围取得现场事实。

## 原操作查询与内部日志

`operations.get` 当前修订为 `29`，工具名 `skylines_operation_get`。输入 `OperationQueryV3` 保留原选择器，可显式选择 live 或 history，缺省 live。环境和档案由连接决定，当前 Read 授权可查询同环境脱敏事实。旧 schema 和能力指纹保留供兼容核对。

`OperationLookupV28` 根为 `{selector,result}`，两个 MCP 协议版本共用并回显选择器。live 携实际实例和查询结果。

| kind | 返回的事实 |
| --- | --- |
| `found` | 已确认受理，保留操作 ID、原实例、执行状态、原操作的副作用不确定性及当前事实的可恢复性 |
| `saveFound` | 已受理的保存、原目标与当前状态。终态回执分别携提交事实、原生返回值、完成事件及通过核验的文件指纹。活动记录的回执可以为空 |
| `autosaveFound` | 自动档设置的原值、目标值、实际应用和文件读回 |
| `simulationFound` / `simulationAdvanceFound` | 选定模拟档位或有界推进的实际帧区间、耗时与终态 |
| `milestoneCloseFound` | 原生弹窗身份与关闭结果。`closed` 表示已通过原生回读确认清空 |
| `landPurchaseFound` | 原选区指纹、数量及报价，回读实际现金、许可和目标地块所有权 |
| `developmentUnlockFound` | 原发展节点、所见成本、实际扣点与解锁证明。未取到点数证据时 `points` 为空 |
| `roadBuildFound` | 原候选、已确认的新路与扣款。已确认的边中拆分另含 `replacements`，按原边方向记录 `before` 与 `after`，并保留 `original` 与 `junction` |
| `fixedUpgradeFound` | 原主体、确切升级条目、报价、新部件、实付、发布通知及正式登记。未确认登记时保留实付与可能已应用的状态 |
| `buildingServicePolicyFound` | 原建筑、所见政策、目标值及可核实的生效回读 |
| `buildingServiceDistrictFound` | 确切设施、确切地区及种类、所见成员状态、目标状态及可核实的成员回读 |
| `pending` | 已分配 ID，但首次受理落盘尚未确认；不声称受理或补写副作用 false |
| `absent` | 健康、完整恢复的适用历史视图在本次查询时没有记录；不是允许重新提交的凭据 |
| `expired` | 没有已知记录，且提交键引用了已知失效上下文；不用于按操作 ID 查询 |
| `unavailable` | 上下文未知、恢复不完整、日志不可用、不兼容或 `RETENTION_NOT_COVERED`；不能解释成原操作未执行 |

已知记录优先于上下文期限，未知上下文为`CONTEXT_UNKNOWN`。同authority判断退休资格、同writer执行双bank换代；保留覆盖缺口明确不可用，不能用剩余索引miss证明从未受理。查询／缺失／读取错误均不重放。恢复final Flush期间可读当前事实与原记录，新写仍由recoveryReady门拒绝；读接入不等于封存完成。

history 区分 activeAuthority 和 offlineLease。`source.kind` 标明 legacy 或 mixed，`source.checkpoint` 保留实际格式、生产者和水位。结果带完整性及可空年龄，选择至多一条已发布持久终态，历史观察标为 `current=false`。已选 live 时，即使失败也保持来源。离线通过同包 Launcher，在同一租约内核 Read 授权、档案实例身份及完整检查点，释放后才输出。Host 将首次验证的完整授权主体用于后续查询。SLHC17 保留已确认的道路拆分结果，旧检查点仍能读回原事实。回执的实体引用属于记录中的加载范围。生产 HTTP 完整生命周期、普通权限及全进程预算仍待验收。

`milestones.close:1` 需要 Control 和 `milestones.get:1` 刚观察到的 `scope`、`index`、`entityIndex`、`entityVersion`。调用方保留原提交键，通过 `operations.get` 查询最终结果。含里程碑关闭终态的 SLHC7 同时保存既有操作。

`progression.development.unlock:1` 需要 Control，以 `progression.development.list:1` 当前返回的 `scope`、`entityIndex`、`entityVersion` 与节点 `pointCost` 提交。`expectedPointCost` 与实际扣点一致且原节点确认已解锁时才成功。SLHC8 在同一检查点保留原键及点数，`operations.get` 支持活动及已发布终态。

`found.durability` 为 `durable|volatile|unavailable`，描述本条已知执行及历史事实的可恢复性，不是全局 writer 健康或首次 accepted 的标签。另一操作写失败不能抹掉已有持久终态；本操作最终落盘失败也不能抹掉活实例已证实的执行或未执行事实。可缺省的闭 `load` 对象分别表达原生 Task、目标匹配、当前观察、因果关联、历史完成及观察结束。`isObservationCurrent` 由查询时真实实例和代次重算，不能跨重启恢复为 true。

读档操作取得确切的因果就绪证据后，匹配和观察代次随原回执保留。切换存档后仍可按原键查询这份确切匹配，此时 `isObservationCurrent` 为 `false`。本次加载的来源从 `system.context` 读取。

`saves.list:1` 使用统一存档页替代开发阶段的本地列表。每项返回原生 `readOnly`、`autoSave` 和可空的 `cloudStorage`。云档在 `saves.reopen:3` 中传原提供方、资产 ID 及 null 指纹，本地档可沿原参数传入确切包指纹。覆盖须另核当前用户归属、可写及手动档资格。旧列表和重开修订的身份指纹保留供核对。

活动及已发布历史的读档终态可返回 `reasonCode`，来自原操作日志。`LOAD_VERSION_MISMATCH` 表示重开前的包版本与所选指纹不符，`LOAD_TARGET_UNAVAILABLE` 和 `LOAD_TARGET_CHANGED` 表示所选原生目标不可用或准备期间发生变化。`LOAD_PREREQUISITES_MISSING` 由原版内容资格检查给出。上述准备阶段的拒绝同时报告 `mayHaveApplied: false`。早期历史没有发布详细原因时，返回已保留的终态和原生事实。

`load.physicalTaskState` 描述实际原生 Task 的状态，正常结束使用 `ranToCompletion`；`loadReturnValue` 单独保存原始 `true` / `false`，尚未取得返回值时明确为 `null`。实际 `Task<bool>` 正常结束、Load 返回 true 和可信目标 Ready 是三个独立事实。false 不转换成 faulted，也不能因另有 Ready 就宣称历史加载成功。跨字段一致性由唯一 Runtime/Operations 核验；Host 不把队列任务或协议请求结束解释成原生成功。

普通连接首次建立日志使用 Mixed schema3，在同一权威和 writer 中保存操作与任务元数据。重开时按现有文件的布局及完整前缀恢复。受支持的旧日志继续以原格式读写和发布 CP1，保留原操作事实。Mixed 沿用 CP2 的读档和任务视图。前缀出现保存终态时，同一个 `operations.history` 发布 CP3，在原视图外加入保存回执。保存、读档和任务记录共用同一水位、序号及提交键校验。原操作和任务查询继续读取其现有视图。冻结意图、实际 boundTarget、物理终态及 bool 返回各自记录。序列、环境、键、代次、命令哈希、持久确认及恢复由 Journal 和 Operations 核验。

`tasks.context.issue:1` 由 Control 主体申请，参数为当前游戏实例和加载代次。签发的上下文用于任务元数据，存续 60 秒。调用 `tasks.create:1` 前保存原 `submissionKey`，并提交完整陈述目标。同键同目标复用原记录，同键换目标明确拒绝。创建时城市 ID 未知的任务沿用 journal3 已有的可空 `decision.source.cityId`，目标修订绑定原实例和加载代次。`tasks.list:2` 以 `origin` 返回原始归属。

Read 主体用 `tasks.create.get:2` 和原键读回决定。默认活动来源保留紧凑回执，`pending` 提供已分配 ID，`found` 带已确认的保留位置。显式 `source: "history"` 使用发布的混合检查点，带原决定、存储水位和访问来源。退出后沿同一 Native3 租约读回。未覆盖返回 `HISTORY_NOT_COVERED`。要求必填城市 ID 的旧 Native 任务摘要遇到加载归属时返回 `HISTORY_INCOMPATIBLE`，原键决定及目标页仍可读。

`tasks.goal.get:1` 按 `taskId`、`goalRevision`、`section`、`offset` 和 `limit` 返回固定版本的一页。标题、请求正文按 Unicode 标量分页，限制和验收条件按条目分页。页带原选择条件、来源和持久性。活动读取可返回已恢复的正文及不可用的持久性。历史页来自同一 CP2 的已确认位置，未覆盖保留 `HISTORY_NOT_COVERED`。日志轮换后保留位置可变，目标修订身份仍有效。`nextOffset` 为 null 时该修订的该字段已读完。

`saves.create:3` 和 `saves.overwrite:2` 的可选 `task` 指定 `taskId`、`goalRevision` 和 `controlVersion`。Control 主体必须拥有该任务。符合原归属的任务绑定写入 SLJO15。跨加载缺少原归属证据时，使用当前加载确切匹配的同任务、同修订、同控制版本保存回执，并将原操作和包指纹写入 SLJO16。缺少确切来源返回 `TASK_SAVE_SOURCE_UNCONFIRMED`。两类受理继续沿用原提交意图与终态格式。任务在原生调用前停止或改版时拒绝调用。只有已确认成品才成为接续证据。

`tasks.resume.get:5` 按原 `taskId` 返回已确认目标修订、停止状态和当前加载关系。默认优先选择与当前加载包完全吻合的保留回执。本地来源已证、城市无冲突且同任务有唯一对应的较早资产回执时，可返回该笔供核对。其余情况返回最近关联保存。`latestSaveOperationId` 单独保留最近保存身份，可用 `saveOperationId` 指定原回执。`exact` 表示本地资产、字节数和 SHA-256 均吻合，`assetOnly` 表示同一本地资产且确切版本未知。同 ID 的云档属于 `differentAsset`，提供方未确认时保留 `unknown`。`boundGoalRevision` 保留保存时绑定的目标修订，现场实体、资格和任务成果按当前加载复核。

请求 `checkpointPage: {}` 从头列出该任务仍保留的已确认本地保存回执。每页按原操作 ID 顺序返回最多 8 条 `items`，包含当时的名称、资产 ID、包指纹和目标修订。将返回的 `nextAfterOperationId` 传为下一次请求中的 `checkpointPage.afterOperationId`。游标为 null 表示本次读完，期间新写入或轮换可改变保留集合。从第一页刷新可查新增回执。用原操作 ID 核对回执，用存档列表和指纹工具核对当前可用的文件版本。

`tasks.goal.revise:1` 使用原提交键、任务 ID、预期目标修订、预期控制版本和完整新目标。Control 主体通过有效写入上下文受理目标修订。查询 `tasks.goal.revise.get:1` 使用 Read 及原键。两者的活动回执保留任务和两个实际版本，`pending` 尚无日志位置，`found` 带当前保留位置。显式历史查询返回已发布的修订决定和检查点，旧键可读也不授予新写入资格。

新代次无法核实原城市归属时，任务所有者可用新写入上下文在 `saves.reopen` 核实的确切关联存档上修订原任务。成功保存回执须与原任务、预期目标修订、控制版本以及本次加载的存档指纹一致。修订成功后，同一代次可继续修订或关联保存。再次加载重新核对来源和现场，已停止的任务保持停止。

旧journal1仅保历史结构。实际journal必须匹配本实例明确选择的profile；同文件混用或不兼容格式拒绝，不追加／截断／重建，不猜旧记录缺失的bool。显式Mixed profile与非法混用不同，不能合称“不支持混合”。没有自动迁移或重放。

`fixtures/operation-v2-cases.json`、`operation-journal-cases.json` 保留旧结构样本；`operation-v3-cases.json`、`operation-journal-v2-cases.json` 覆盖当前字段、true/false/null、旧形状拒绝及当前能力绑定。四组同时由 TS 和 C# 契约入口消费，C# 额外执行实际 typed codec 往返。Host 另验证请求/结果关联；错误输出省略只读调用的 `mayHaveApplied`，保留已验证的原 selector，不将读取错误误作原操作结果。

## 验证和限制

在仓库根执行：

```powershell
pnpm generate
pnpm check:generated
pnpm test:contracts
pnpm test:contracts:managed
```

2026-11-17完整检查：TS587项、C#546共享用例无失败，55 schemas／10 capabilities派生无漂移；Host／Runtime／桌面实际IO及AOT另见骨架验证。本轮没有修改不可变schema或指纹。下列数量仅描述早期快照。

2026-10-31：Node 的 88 项检查通过，包括 80 条共享 fixture、构建拒绝、描述冻结、词法预算与独立 HMAC 向量。C# 探针的 80 条共享 fixture 全部匹配，并通过新增六类接入 DTO 的显式 codec 往返、缺失/null 和 default 不注入检查。该探针运行于 .NET 10，不能冒充随游戏 Mono 的实载结果。TS 严格类型检查使用 `strict`、`noUncheckedIndexedAccess` 和 `exactOptionalPropertyTypes`。新增接入契约的实际持久化和双向认证结果由两端集成探针提供。

2026-11-01：新增查询与日志结构后，Node 128 项检查通过，其中 120 条为两端共享 fixture；新 DTO 的 C# codec 往返已接入同一检查入口，合并后的托管验证由统一构建执行，不以 Node 结果替代。 schema 生成与 `--check` 均保持旧 ID 指纹不变。

同日 Load 返回值修正后：Node 150 项检查通过，其中 142 条为共享 fixture；新 nullable bool 同时进入 C# typed codec 往返入口，托管结果仍由统一构建核实。23 个 schema 的派生检查通过；与上一轮 185 文件源快照逐一比较，既有 21 个 schema 的原始 SHA256 全部未变。

本模块只证明已交付的契约核心与当前样本。12 字节帧的字节序、长度、分片和关闭由 Runtime/Host 探针验证；Task/PlanRevision/writeContext 的生产引用、实际游戏加载、完整能力目录、普通权限和客户端实测仍保留原任务。OpenSpec 任务由主代理按合并后的真实证据更新，本目录不维护第二份完成清单。
