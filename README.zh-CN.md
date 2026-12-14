[English](README.md) · **简体中文**　｜　[GitHub](https://github.com/Vodkakakaka/SkylinesLink) · [Gitee](https://gitee.com/mercurialmemory/skylineslink)

# SkylinesLink · 天际互联

让你的 AI 助手读懂《城市：天际线 II》里正在运行的城市，和你一起规划街区、调整交通、排查经营问题。

> “这条公交线早高峰总是挤。先看看实际出车数和各车载客量，告诉我加车有没有用。先别改线路。”

SkylinesLink 把游戏里的线路、站点、车辆和载客数据提供给你正在使用的 AI 助手。你可以只听分析，也可以授权它调整配车，再看有多少车真正开上了路。

## Releases

**当前提供 0.0.1 开发版源码。暂未发布可直接安装的玩家模组。**

[GitHub Releases](https://github.com/Vodkakakaka/SkylinesLink/releases) · [Gitee Releases](https://gitee.com/mercurialmemory/skylineslink/releases) · [更新记录](CHANGELOG.md)

两处提供相同的下载文件和 SHA-256 校验值。源码包供构建和测试使用。想直接游玩的玩家请等发行页提供 Windows 安装包。

![天际互联城市概念插画，非游戏截图](assets/branding/city-link-concept.png)

## 可以和 AI 一起做什么

| 你关心的问题 | 开发版提供的数据和操作 |
| --- | --- |
| 新区该先建什么？ | 查看人口结构、住房需求、预算和水电供需，比较不同开发方案。 |
| 工厂为什么在等原料？ | 查看生产配方、库存、采购队列和货车去向，排查供应在哪一步受阻。 |
| 这段路能不能接上？ | 预览地面道路的接点和费用。授权施工后，核对实际生成的路段、扣款和沿路分区格。 |
| 上次操作到底成功了吗？ | 断线后按原请求查询结果。读档后重新识别城市和对象，避免重复施工。 |

这些能力仍在开发中。Windows 测试城中已有道路接入、商业分区、水塔建造和存档重载的实测记录。线路新建与改线、复杂立交、玩家与 AI 同时施工、静默启动及退出仍有限制。试用时请使用可恢复的测试存档。

## 接入与开发

SkylinesLink 由游戏内的 C# 模组和本机的 TypeScript 服务组成。通过模型上下文协议（MCP）连接你的 AI 客户端，也可以使用命令行（CLI）。两种方式共用同一套工具和权限。AI 客户端负责对话与分析，游戏负责模拟、建造规则和存档。

要查找开头公交示例用到的工具，可以向 `skylines_capability_search` 传入 `{"match":"transport.line","effect":"read"}`，或通过启动器执行 `--cli tools --match transport.line --effect read`。

- [连接与调用示例](docs/architecture.md#简体中文) · [工具清单与参数契约](contracts/capabilities.json)
- [Windows 构建和测试](docs/development/toolchain.md#简体中文) · [源码目录](src/)

---

独立社区项目，由 Vodka 开发。项目源码采用 [MPL-2.0](LICENSE) 许可，第三方材料保留各自许可。项目与游戏及 AI 产品厂商无官方隶属或背书关系。
