# 桌面入口与离线准备

Launcher 只读活动发行，直接启动同包 Node/Host 并管理本次进程树。Setup 承担文件准备。共享 Deployment 库仅解析和核验受限清单，不引用 Setup、下载器或游戏程序集。

## 标准 IO 的实际所有权

Windows 的 Node fd1/2 pipe 写可能同步堵住 event loop，`process.stdout.destroy()` 也不代表句柄关闭。因此客户端仍用稳定 Launcher 的 stdio 命令；Launcher 在启动前创建两条仅本用户、本次 child PID 可接入的异步管道，Node 经非秘密 nonce 连接这两个固定方向的字节流。它们不解析或改写 MCP，也不建立业务状态。Node 的三个标准句柄接 NUL，不从 stdout/stderr 旁路写日志；HTTP 进程组合另按原设计实现。

Launcher 两个固定 worker 各持 16 KiB 缓冲。外侧只接受 pipe，覆盖普通同步及 overlapped 两种创建方式；文件或控制台重定向明确拒绝。同步 IO 用本线程的 `CancelSynchronousIo`，异步在途用本请求的 `CancelIoEx`，均等真实完成和 Join 后才释放缓冲/OVERLAPPED。早于实际入 IO 的取消可能返回 1168，coordinator 不据此结束清理。Close/Dispose 共用首次关闭的绝对期限，不因重入延长。

当前实验期限为启动 5 秒、外侧单次写和关闭各 2 秒。EOF 沿官方 SDK 语义中止尚未回答的请求；仅给已进入内侧管道的字节有限转发机会，不承诺完整交付。输出超时结束本次 Node 进程树并回收自己的 IO，不停止游戏、不重放操作。健康收尾保 child 退出码；74 表示输出超时，75 表示清理未完整证明，76 表示启动接线失败，77 表示其他 relay IO/收尾失败。产品不通过可能阻塞的 stderr 打印任意异常；测试报告由独立 ProcessProbe 在实际返回后写入自有夹具。

依据：[Node 标准 IO](https://nodejs.org/api/process.html#a-note-on-process-io)、[Node 26.13 固定实现](https://github.com/nodejs/node/blob/v26.13.0/lib/net.js)、[Microsoft 取消同步 IO](https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-cancelsynchronousio)。这些取消 API 不是任意设备驱动的完成保证；当前只对本地管道实证。

## 玩家首装

以下操作供有本机执行权限的 Agent 使用已构建的完整包。公开的 0.0.1 源码预览不含可安装的玩家包。先用包内 Setup 的 `locate-game` 核对目标。游戏已退出且目标唯一时，由 AI 执行 `install-game`。安装和连接授权分开处理。

用固定 Launcher 的 `--cli connection-status` 查所选档案的已存权限。首次只读委托用 `--cli authorize-local-read`，明确允许修改城市和控制游戏时用 `--cli authorize-local-control`。首次配置保留已有档案和撤权状态。调整权限用 `--cli set-local-access read|control|revoke`。启动游戏须另有授权并回查原请求。[接入和只读示例](../../docs/architecture.md#简体中文)

游戏关闭时，启动器在游戏创建锁下发布初始档案。后续修改还须取得该连接的独占授权锁。游戏运行时，固定启动器与加载的模组通过同一登录会话下的专用管道核实对端进程，模组核实当前安装后交给设置页共用的配置队列。普通 Host 会话无权调用管理入口。变更完成后启动器回读所选档案。

设置页的游戏权限和 HTTP 选项分别保留现状，新连接默认只读且不开启 HTTP。切换连接名称会清除上一份权限草稿。设置页的“重新连接”和启动器的 `--cli reconnect` 只使用已保存的权限。“应用连接配置”才提交当前选择。

图形入口和 `install-game` 使用同一个安装实现。有参数的 Setup 继续提供只读目标识别与 Core 操作。

```text
SkylinesLink.Setup.exe verify-core <核心目录>
SkylinesLink.Setup.exe active-core <环境标识>
SkylinesLink.Setup.exe launcher-status <核心目录> <环境标识>
SkylinesLink.Setup.exe locate-game
SkylinesLink.Setup.exe locate-game <游戏程序目录> <游戏用户数据目录>
SkylinesLink.Setup.exe install-game <核心目录> [<游戏程序目录> <游戏用户数据目录>]
SkylinesLink.Setup.exe uninstall-local-mod [<游戏程序目录> <游戏用户数据目录>]
SkylinesLink.Setup.exe prepare-core <核心目录> <环境标识>
SkylinesLink.Setup.exe remove-prepared-core <版本仓之外的完整原包目录> <环境标识>
SkylinesLink.Setup.exe initialize-core <核心目录> <环境标识>
SkylinesLink.Setup.exe activate-core <核心目录> <环境标识>
SkylinesLink.Setup.exe install-launcher <核心目录> <环境标识>
```

`verify-core` 核对清单声明的文件与哈希。`active-core` 还核对激活记录、契约和当前发行所需的完整文件集合。`launcher-status` 对照指定包核对固定入口。这三个检查只读。旧包可能通过清单校验但不满足当前发行要求，升级时直接使用新包的 `install-game`，无需手动替换入口或激活记录。

`locate-game` 返回 `found`、`choice-required` 或 `not-found`，每项给出 `gameDirectory`、`userDataDirectory` 和 `modsDirectory`。自动识别核实 Windows 下的 Steam 注册位置、原生文件和游戏记录。指定非默认数据目录时，Setup 在该目录的原生 `Logs/FileSystem.log` 核对实际游戏与数据位置。该命令只读。

`install-game` 在游戏正常退出后执行本地安装或更新。自动选择须有唯一目标，歧义时可传入经 `locate-game` 验证的路径。首装准备并激活完整 Core，再把游戏组件发布到 `Mods/SkylinesLink`。已有 Core 时，安装器核对现有本地组件的归属。仅安装了旧 Core 的环境也沿同一更新流程暂存并核对新组件，再切换活动 Core。中断后使用同一安装包和同一目录重试。更新完成前，专用启动入口会拒绝创建游戏进程。渠道切换和干净玩家机器的验证沿 OpenSpec 第 13 节。

从 Paradox Mods 切回本地安装时，先在游戏中停用订阅副本并正常退出，再打开与活动 Core 清单一致的安装包。正常安装入口会将游戏组件补装到本地目录，沿用现有活动 Core、连接和固定 Launcher。

`uninstall-local-mod` 在游戏退出后，按当前活动 Core 的清单移除本地天际互联模组。固定入口、Core 和连接记录保留，MCP 游戏启动暂停至本地模组恢复。卸载中断时用同一目录续做。重新安装会沿用现有连接配置。更新和卸载只回收原清单声明且内容一致的游戏组件，包括旧版的 Windows Burst 库。遇到未知条目或内容不符时保留目录并报告冲突。

这三个命令把 JSON 写入 stdout，人用诊断写入 stderr。安装或卸载未能确定唯一目标时以退出码 1 返回 `not-found` 或 `choice-required` 和 `targets`，与 `locate-game` 使用同样的字段。其他执行失败返回 `failed`、`code`、`step` 和十六进制 `systemCode`。三个 `PublicationAttempted` 字段指本次尝试发布固定入口、激活 Core 或发布模组目录（卸载时指移出目录）。字段为真时先核实际结果，再按原安装或卸载流程续做。遇到 `GAME_RUNNING` 时，如已获准退出当前会话，沿现有正常退出流程处理后再安装。遇到 `ACCESS_DENIED` 时按失败阶段检查访问条件。

`prepare-core` 从持有读取句柄的源包，按清单白名单准备到统一用户根 `.skylineslink/environments/<environment>/releases/<version>`。它不写 `activation.json`、授权、客户端配置或游戏模组目录；返回 `prepared` 或 `already-prepared` 仅说明文件已准备。哈希一致不是发布者认证，完整 Mod/Node/许可及平台接受仍须另验。

`prepare-core` 和 `initialize-core` 执行失败也返回同一结构的 JSON。创建目录失败附带 `operation: create-directory`，`step` 仍指当前安装阶段，`systemCode` 保留 Windows 错误。AI 可据此查明失败位置并按发布尝试字段先回读实际状态。

`remove-prepared-core` 以完整原包确定指定环境内可清理的准确版本。结果 `retained-active` 和 `retained-launcher` 分别表示活动版和固定入口关联版。存在本地待恢复更新、文件被占用、内容有差异或路径出现重解析点时停止。已开始的清理可用同一原包续做，结束返回 `removed`，版本目录已不存在时返回 `not-installed`。

## 准备的完成边界

1. 核源清单、路径、大小和 SHA-256，保持源文件只读句柄。
2. 固定目标祖先目录，独占该环境的 `setup.lock`。不取得、不等待连接的 `authority.lock`。
3. 已有正式清单时，复核全包及额外内容；同版本不同清单或损坏内容拒绝复用。
4. 尚无正式清单时，只接受空目录，或与已核源清单原始字节哈希匹配的 `preparation-manifest.json`。损坏清单、无清单但非空、未知文件、两个清单同时存在均拒绝猜测或删除。
5. 已完成文件校验后复用；半写文件先通过实际句柄检查普通文件、单硬链接，再重建并 `Flush(true)`。拒绝重解析点，不改变权限或截断外部硬链接目标。
6. 验证器借用同一个准备清单句柄，持有全部载荷的只读句柄。最后仅将该清单按句柄改名为 `core-manifest.json`，禁止覆盖；完成树检查后才返回。载荷目录从不改名，文件保护不在发布点松开。

两个清单名及其子路径都属于保留路径，不能由载荷清单声明。`CorePackage.OpenPreparing` 是受信 Setup 的借用入口，流的固定名称与独占、单链接身份由唯一调用点保证；它不认证任意外部流的文件归属，也不关闭借用流。普通 Launcher 不使用该入口。

该结构来自真实反例：完整目录改名与载荷 `FileShare.Read` 保护冲突，先放开句柄又会留下替换窗口，因此改为固定载荷目录、最后发布完成清单。目录存在不能代表安装完成；清单发布也不承诺断电后的持久顺序，后续启动仍需完整验证。

Windows 边界依据：[CreateFile 的访问与共享规则](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew)、[句柄文件属性与链接数](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/ns-fileapi-by_handle_file_information)、[FILE_RENAME_INFO](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_rename_info)。准备清单的目标字符串显式带终止 NUL，长度字段不计该 NUL。

## 已有离线验证

`tests/integration/desktop/launcher.test.mjs` 复用实际 Setup 入口，覆盖中文/空格路径、白名单、同版复用与冲突、半写恢复、损坏元数据拒绝、硬链接保护、额外文件保留。独立进程另验证清单发布前后无法改写被持有的文件或替换目录；Setup 短锁竞争明确失败，而连接长锁不阻塞准备。测试仅使用带归属标记的随机环境，结束后清理本次夹具。

桌面集成覆盖官方 SDK 两代协议经 Launcher/随包 Node/产品 Host/net48、撤权、Job 创建时归属、正常 EOF/退出码，以及两种外 pipe 停读和停读后 EOF。默认 ProcessProbe 对同一 relay 观察实际 worker Join、余留容量及子进程结束。NativeAOT 套件使用实际构建的原生 Launcher 核退出与子进程树释放。运行 `pnpm test:desktop:aot` 前先构建 Host、托管桌面、探针和 NativeAOT。

NativeAOT 的 PE CodeView 只保 PDB 文件名；`tools/verification/nativeaot.ps1` 使用 BCL PEReader 和实际字节核验，拒绝目录式 PDB 引用及当前本机仓库/用户目录前缀。PDB 是本地调试产物，尚未列入玩家包；该局部检查不替代正式候选的完整二进制/符号/许可脱敏。

普通权限隔离安装、固定入口更新、本机游戏目录识别及图形安装器的目录选择和失败提示已有证据。干净机器图形首装、正式 Mod 与 Host 成套激活、渠道切换和平台订阅仍待产品验收。
