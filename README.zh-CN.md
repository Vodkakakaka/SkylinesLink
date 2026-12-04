[English](README.md) | [简体中文](README.zh-CN.md) | [GitHub](https://github.com/Vodkakakaka/SkylinesLink) | [Gitee](https://gitee.com/mercurialmemory/skylineslink)

# SkylinesLink · 天际互联

借助 AI 规划、建设和经营你的城市。

SkylinesLink 连接玩家、AI 助手和**《城市：天际线 II》**。你可以向 AI 了解城市现状、一起比较方案，或委托游戏操作，也可以继续按自己的方式游玩和接管。

SkylinesLink 向 AI 客户端提供结构化游戏事实、获准的操作、模组适配和可核回执。已有动作直接复用，游玩所需的缺口由项目补齐。客户端可以围绕当前存档规划，换档或重载后按原任务和操作身份核对并接续。

**开发者预览版：[GitHub Releases](https://github.com/Vodkakakaka/SkylinesLink/releases)。** 源码下载附准确提交清单、校验值及验证摘要。源码结构、构建命令和已知限制见[预览版说明](docs/development/preview.md)。目前尚无经过游戏验收的玩家安装发行版，源码归档是贡献者下载内容，不是玩家安装包。

![SkylinesLink 原创城市互联概念插画，非游戏截图](assets/branding/city-link-concept.png)

*原创概念插画。[标志素材与来源](assets/branding/README.md)；图片不代表游戏实机或已实现界面。*

## 当前状态

项目处于骨架开发与关键可行性验证阶段，已有有界连接、持久操作、历史查询和桌面入口。MCP 工具目录分页返回完整输入输出契约。离线夹具覆盖城市 ID 未知时登记目标、按原实例与加载代次修订，并在退出后显式查询已发布的原创建决定。普通游戏实载验收仍待完成。[能力声明](contracts/capabilities.json)

模组观察接口采集加载器事实，后续分页读取同一份不可变观察。原生适配器使用已配置的普通模组连接；未配置采集源的运行时明确返回不可用。它不等于全部安装或订阅清单，也不证明已启用、功能健康或已经适配；完整覆盖与帧成本仍待验收。

建筑查询通过当前加载作用域中的准确引用，或原生信息面板已发布的选择，读取一座建筑的姿态、预制件元数据、资产局部包围盒，以及附属物、子网和已装升级的直接引用前缀。缺失字段与未完整返回的关系明确标记，不改变玩家选择或活动工具。基础成本、已存道路引用和局部包围盒不等于建造资格、可达证明或完整世界占地。原生选择源须在当前作用域发布过变化，旧缓存不能直接返回；实现、离线检查与实机资格分别记录。该读取链已在有界原生新城夹具中，经普通模组连接和两种受测MCP协议完成准确引用及正常发布的面板选择读取；通用资产覆盖、普通权限和性能仍待验收。

城市概览读取当前城市的原生人口、玩家资金、选定模拟速度和游戏时钟，附加载作用域、采样帧及缺失原因。来源更新时间、暂停原因和实际模拟吞吐仍未知。指定候选曾在有界的原生新城夹具中，经普通模组连接和两种 MCP 协议读取四组事实。完整城市覆盖、玩家并行操作和性能仍待验证。

`skylines_tasks_list` 用 Read 权限从支持任务日志的活动连接读取保留任务和已确认的控制版本。创建待确认时，标题和控制版本尚不可用。请求停止需要 Control 权限，受理后可能仍待落盘。停止约束任务的后续工作，已提交动作和 AI 客户端各自按原生命周期运行。用 Read 权限查询完整决定，按需选择活动来源或历史。生产任务创建和执行仍在开发，旧日志读取任务清单会返回 `TASKS_UNAVAILABLE`。

三个公共数据工具无需连接游戏，即可读取随包的中英文指引和精确输入输出契约。用 `{}` 调用 `skylines_guidance_search`，再用返回的指南 ID 调用 `skylines_guidance_get`。传入 `language: "zh-CN"` 选择简体中文。`building-inspection` 指引涵盖当前源码中铺路、沿街分区、放置独立建筑及逐步回查的流程。提交需要就绪的城市和 Control 权限。普通玩家安装与全流程实机验收仍在进行。

离线检查覆盖 Launcher、随包 Node.js/Host 和独立 C# 运行时探针。Codex 与 DeepSeek Harness 的隔离检查为具体受测客户端及制品组合提供证据，不代表所有客户端、当前源码修订、真实模型决策或实际游戏均已适配。当前实现与限制见[架构说明](docs/architecture.md)。

游戏运行时完整覆盖、玩家与 AI 并行操作、发行渠道及完整性能验收仍未完成。开发构建或本地 Core 候选不等于可供玩家使用的发行版。

产品目标是提供有用的游戏信息和可靠的正常游玩操作，覆盖复杂任务。以完整城市任务的完成、返工、调用成本和实际资源开销检验；计划中的功能与模组集成是交付责任，不代表已经完成。

## 架构与产品目标

架构为 **C# 游戏模组 + TypeScript/Node.js MCP Host**，分别运行在独立进程中。Host 使用官方 TypeScript MCP SDK，通过认证的 Windows 命名管道调用 C# 运行时。同一稳定 Launcher 提供 stdio，也可在连接已授权且明确指定端口时提供本机 Streamable HTTP。HTTP 启动与退出收尾已通过 Windows 隔离进程验证。[连接说明](docs/architecture.md#本机-stdio)

当前源码构建中的本机 CLI 供 AI 用已有连接发现同一批工具、查询输入输出契约、调用工具和回查回执。[CLI 命令与示例](docs/architecture.md#本机-cli)

预期的玩家体验是：

- 支持标准 MCP，不绑定单一模型供应商，优先适配并验收 Codex 和 DeepSeek Harness。每种受支持客户端、协议版本和可选能力都需要各自的验证证据。
- 完整包内提供所需运行时和 Host。订阅并启用模组后，无需另装 Node.js、Python、.NET、服务程序或桥接插件；首次在 AI 客户端注册 MCP 连接仍需简短的配置流程。
- 从 GitHub 或 Paradox Mods 安装，得到相同 Core、配置/数据和稳定连接入口；更新与渠道切换相互协调，避免重复加载。这些分发和安装流程尚未通过玩家验收。
- 遵循游戏正常资金、解锁、原生校验及操作生命周期。
- 玩家与 AI 可以并行操作，AI 不抢占玩家的鼠标、键盘、窗口焦点、当前工具或选择状态；检测并重新核验相互冲突的城市变更。这是设计要求，尚未在实际游戏中证明隔离成立。
- 模块职责清楚、依赖单向，通过可复现的空闲和负载测量验证性能与内存占用。

## 开发入口

使用 Windows、Node.js 26、pnpm 12、.NET SDK 10 和 PowerShell 7。最低版本与官方 Mod 构建配置见[工具链说明](docs/development/toolchain.md)。开发工具在所选大版本内使用稳定更新，项目依赖按锁文件安装。TypeScript 随项目安装。

```powershell
pnpm install --frozen-lockfile
pnpm build
pnpm test
```

以上命令构建并检查不依赖游戏的骨架部分。`pnpm build:mod` 另需官方游戏工具链，NativeAOT 桌面发布另有原生构建前提。普通构建不会部署模组或发布发行版。这些是贡献者开发命令，不是玩家安装步骤。

## 项目资料

- [架构与组件职责](docs/architecture.md)
- [开发工具与版本基线](docs/development/toolchain.md)
- [许可与品牌边界](docs/governance/licensing.md)
- [公开材料与脱敏](docs/governance/publication-privacy.md)
- [原创标志与概念视觉](assets/branding/README.md)

## 发布与权益

初版功能与验收完成后，玩家下载将通过本仓库的 [GitHub Releases](https://github.com/Vodkakakaka/SkylinesLink/releases) 发布，并计划提供 Paradox Mods 订阅。两个渠道共用同一 Core、版本号、源码提交和发行说明，由可恢复的发布流程协调。完整随包交付是基线；安装器与游戏设置页条件方案见[架构说明](docs/architecture.md)。

项目自身内容采用 [Mozilla Public License 2.0](LICENSE)，第三方材料依各自许可。

Copyright © 2026 Vodka. 品牌使用见[品牌说明](BRANDING.md)。

SkylinesLink 是独立社区项目，与 Paradox Interactive、Colossal Order、OpenAI 或 DeepSeek 没有官方隶属或背书关系。相关产品名称和商标属于其各自权利人。
