# 契约与派生代码

本目录定义 SkylinesLink 组件交换的数据。[活动能力目录](capabilities.json)登记工具名、能力 ID、修订、读写类型和输入输出。固定 Launcher 的 `--cli tools` 与 MCP 工具列表消费同一目录，`--cli describe TOOL` 返回当前工具的完整 schema。

## 修改来源与派生

- 在 `schemas/` 维护 JSON Schema 2020-12 产品子集。根 `$id` 标明不可变修订。字段或语义变化需要新修订。
- 在 `capabilities.json` 修改工具和契约的绑定。动态模组描述不参与绑定。若多个修订继承同一业务形状，沿现有生成规则扩展。
- 在 `fixtures/` 放两端共享的合成数据。测试模型只供检查。
- `ts/index.ts` 和 `cs/SkylinesLink.Contracts/Contract*.generated.cs` 为生成结果。桌面 Deployment 从同一来源取得发行、授权和检查点所需子集。
- `schema-identities.generated.json` 锁定已登记 schema 的原文指纹。`semantic-identities.generated.json` 锁定受控语义和能力绑定。源目录保留形成当前契约所需的早期定义及指纹。退役定义只参与生成时溯源和核对。

修改源文件后在仓库根运行以下开发检查。生成工具和夹具随源码交付。

```powershell
pnpm generate
pnpm check:generated
pnpm test:contracts
pnpm test:contracts:managed
```

## 运行时边界

- TS 使用 `@skylineslink/contracts` 的 `schemaIds`、`schemaById`、`capabilities` 和 `validateContract`。MCP 注册时绑定目录中的 schema 和对应 validator。模块保持平台中立。
- C# 使用 `SkylinesLink.Contracts` 的 `ContractCatalog.ParseAndValidate`、`Validate` 和生成的 `ContractCodec`。常规校验走编译模型。需要原文时只解析所选 schema，返回的文档由调用者持有。游戏程序集使用游戏提供的 Newtonsoft.Json。
- Windows Deployment 用自己的生成入口解析 Core、激活记录和离线历史。文件归属、占用、授权、实际哈希与当前激活状态由部署或连接边界核对。
- 连接先校验 Wire 外层，再按本次能力 ID、修订及原请求绑定校验内层。管道帧和认证见 `fixtures/pipe-frame-v1.json` 与 `fixtures/handshake-v2.json`。当前认证依次发送 Hello、Challenge、Proof、Authenticated。长期凭据不直接出现在 Hello 中。授权快照和发现记录分开，发现记录只公布端点和可验证身份。

### 校验语义

支持闭对象、有界数组和字符串、本地无递归引用、有限二进制浮点数、安全整数和按 `kind` 判别的闭合对象联合。生成时检查未引用的定义。字符串限额按 Unicode 标量计算，传输另核实际 UTF-8 字节。配置为规范十进制的字段按元数据核位数、符号及格式。

可空、缺省和默认值分别表达。`type: [string, null]` 和 `enum` 同时出现时取交集。允许额外的 null 时使用显式联合。C# 的 `Optional<T>` 保留缺省、显式 null 和有值三种形态。codec 保持原输入的缺省含义。

TS 和 C# 的严格解析入口拒绝注释、裸键、尾逗号、非法数字和孤立 surrogate，重复键取最后值。直接校验 TS 普通值时拒绝稀疏数组、getter、自定义原型对象及序列化时会丢失的值。结构合法后，权限、资金、解锁、当前数据及实体归属由实际业务入口判断。

## 游戏身份、选档与操作回执

`system.context` 返回游戏实例、状态和本次加载代次。城市的原生身份可以为空。已确认的装载来源用存档资产 ID 和提供方区分。确切的本地包还返回字节数与 SHA-256。游戏实体引用只在取得它的实例和加载代次内使用。

`saves.continue.get` 在菜单尝试返回原版继续的候选或不可用原因。在运行中返回当前城市和来源。用 `saves.list` 显式找本地、云端及参考档，沿 `nextCursor` 续页。列表变化后从首页重读。用 `saves.reopen` 提交当前候选，本地档可带包指纹，云端档带提供方及可选原候选版本，参考档带原候选版本。新建用 `game.maps.list` 确认地图、数据资产、模式和主题，沿原游标读取，再向 `game.new` 提交本次所选值。加载是否成功由原操作回读区分原生任务完成、实际布尔返回值和确切目标就绪。

`operations.get` 以原提交键或操作 ID 查询。当前绑定为 `OperationQueryV3` 和 `OperationLookupV35`，根为 `{selector,result}`。默认读活动权威。历史须显式选择，来源区分 `activeAuthority` 与 `offlineLease`。现行检查点为 SLHC30，由同一日志的已确认前缀生成。桌面离线读取在同一租约内核 Read 授权、环境、档案及完整文件，复制所选结果后释放。历史事实保留原实例及加载范围，活动观察随实际当前加载重算。

| 查询结果 | 用法 |
| --- | --- |
| `pending` | 已分配操作 ID，首次确认未完成。保留原键继续查询。 |
| 各类 `found` 回执 | 通用状态及具体领域结果分别给出。实际扣款、应用、就绪、观察和持久性按字段读取。 |
| `absent` | 适用的健康视图未找到记录。提交前还须核当前写入上下文。 |
| `expired` | 未找到记录且提交键引用已知失效的上下文。 |
| `unavailable` | 覆盖不足、上下文未知或日志不可用。保留原键和副作用不确定性。 |

游戏原子写入共用一个双区日志。日志先持久确认操作及任务事实，再发布检查点。遇到不兼容或损坏的活动区时保留原文件，拒绝激活写入并返回具体原因。读取过程无迁移或重放。当前轮换有界，退役记录引起的覆盖缺口会保留在结果中。

## 任务目标与接续

`tasks.context.issue` 为 Control 主体签发本次加载的写入上下文。`tasks.create` 与 `tasks.goal.revise` 记录目标及修订。保留原提交键，用同名 `.get` 工具回查决定。用 `tasks.goal.get` 按任务 ID、修订、字段和游标读固定目标。正文按 Unicode 标量分页，限制与验收条件按条目分页。历史读取以当前检查点公布的保留位置为准。

需要关联保存时，用 `saves.create` 或 `saves.overwrite` 带任务 ID、目标修订及控制版本。游戏按权限及当前加载核任务归属。跨加载可用已核的确切关联存档作为证据。只有实际确认的保存成品进入接续记录。

`tasks.resume.get` 返回原目标修订、停止状态和当前加载关系。用 `loadBinding` 判断当前加载、已验证检查点或仍须复核的状态。所选回执可能与 `latestSaveOperationId` 不同。可明确指定原保存操作 ID，也可用 `checkpointPage` 逐页读原操作 ID 顺序下最多八笔的已确认保存。当前文件、现场对象、资格和实际城建结果各自回读。
