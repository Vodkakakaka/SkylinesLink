[English](README.md) | [简体中文](README.zh-CN.md) | [GitHub](https://github.com/Vodkakakaka/SkylinesLink) | [Gitee](https://gitee.com/mercurialmemory/skylineslink)

# SkylinesLink · 天际互联

借助 AI 规划、建设和经营你的城市。

SkylinesLink 连接玩家、AI 助手和**《城市：天际线 II》**。你可以向 AI 了解城市现状、一起比较方案，或委托游戏操作，也可以继续按自己的方式游玩和接管。

SkylinesLink 向 AI 客户端提供结构化游戏事实、获准的操作、模组适配和可核回执。已有动作直接复用，游玩所需的缺口由项目补齐。客户端可以围绕当前存档规划，换档或重载后按原任务和操作身份核对并接续。

**开发者预览版：[GitHub Releases](https://github.com/Vodkakakaka/SkylinesLink/releases)。** 源码下载附准确提交清单、校验值及验证摘要。源码结构、构建命令和已知限制见[预览版说明](docs/development/preview.md)。目前尚无经过游戏验收的玩家安装发行版，源码归档是贡献者下载内容，不是玩家安装包。

![SkylinesLink 原创城市互联概念插画，非游戏截图](assets/branding/city-link-concept.png)

*原创概念插画。[标志素材与来源](assets/branding/README.md)；图片不代表游戏实机或已实现界面。*

## 当前状态

SkylinesLink 仍在开发中。Windows 本机安装后的固定 Launcher 已实测静默启动，以及加载游戏「继续」选中的存档。在临时城中，已装 CLI 已实测连接既有道路端点和边中接点、沿空地划商业区，以及建造带附属节点的水塔。实际费用和游戏结果已回读，正常退出后仍可按原提交键核对结果。

AI 可通过 CLI 或 MCP 查找同一批工具、读取参数契约和回查原操作。当前源码提供带加载范围的城市与建筑数据、公共服务及公用设施观察，以及客货线路、站点和登记车辆读取。游戏侧保留玩家明确委托的任务和相关操作记录。[架构与 CLI 示例](docs/architecture.md) · [工具契约](contracts/capabilities.json)

首个玩家安装发行仍待验收。当前重点包括隔离环境保存与重载、同进程交还玩家，以及不同规模城市的性能验证。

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

GitHub 和 Gitee 同步完整项目源码。玩家验收通过后，两边的发行页提供同一个安装包，随包提供运行组件、所需许可证和准确源码链接。Paradox Mods 订阅使用同一 Core 和版本。 [GitHub 发行页](https://github.com/Vodkakakaka/SkylinesLink/releases) · [Gitee 发行页](https://gitee.com/mercurialmemory/skylineslink/releases) · [架构说明](docs/architecture.md)

项目自身内容采用 [Mozilla Public License 2.0](LICENSE)，第三方材料依各自许可。

Copyright © 2026 Vodka. 品牌使用见[品牌说明](BRANDING.md)。

SkylinesLink 是独立社区项目，与 Paradox Interactive、Colossal Order、OpenAI 或 DeepSeek 没有官方隶属或背书关系。相关产品名称和商标属于其各自权利人。
