# MCP 客户端手动检查

`codex-readonly.mjs` 是手动开发检查，不属于默认 `pnpm test`。它通过已安装 Codex 的独立 app-server 调用真实 Launcher / Host / net48 RuntimeProbe，仅开放 `skylines_context` 和 `skylines_operation_get`。不启动游戏，不发送 `turn/start`，不登录，不连接正常桌面服务，也不读取或复制正常客户端凭据。

## 前提与运行

需要仓库要求的 Node.js、Windows 上的 PowerShell 7.4 或更高版本、已安装且支持直接 `mcpServer/tool/call` RPC 的 Codex，以及已有的 RuntimeProbe 和完整 Core 候选。脚本不会安装、构建、下载或选择“最新”客户端/制品。

两种传输使用当前公开操作查询契约，显式读取 `live`，核对原选择键、本次实例及健康空日志的 `absent` 回执。使用同源 Core 和 RuntimeProbe。历史候选的客户端证据保留在对应验证记录。

显式提供本次要验证的二进制、精确客户端版本、候选清单哈希和来源提交。哈希与提交应取自已核对的候选记录；不要在运行命令中对任意目录即时算哈希，再将它当作事先确认的候选身份。路径均须是绝对路径。

```powershell
node tests/integration/clients/codex-readonly.mjs `
  --client-bin '<Codex 可执行文件绝对路径>' `
  --expected-client-version '<codex-cli 完整版本输出>' `
  --core-root '<完整 Core 候选绝对目录>' `
  --expected-manifest-sha256 '<64位小写十六进制清单哈希>' `
  --expected-source-commit '<40位小写十六进制来源提交>' `
  --candidate-kind nativeaot `
  --transport stdio `
  --runtime-probe '<SkylinesLink.RuntimeProbe.exe 绝对路径>'
```

`--candidate-kind` 接受 `managed` 或 `nativeaot`，记录操作者声明的构建类型；检查本身不鉴别编译方式，不把 Managed 通过当作 NativeAOT 通过。RuntimeProbe 另记其实际文件 SHA256，不默认与 Core 来自同一提交。清单来源提交也不代表当前工作区 HEAD。

默认调用 `pwsh.exe`，可用 `--pwsh-bin '<绝对路径>'` 指定正式 PowerShell 入口；不依赖 `powershell.exe` 对应哪个版本。`--help`、缺参数和格式错误在创建目录或启动子进程之前返回。所有命令行参数都不包含 token。

`--transport` 默认 `stdio`。指定 `http` 时，由同包 Launcher 在本机环回启动认证 HTTP。Codex 通过本次应用进程的环境变量取得独立测试凭据。

## 验证与隔离范围

检查按以下顺序执行：

1. 核清单原始字节哈希、来源提交，并在执行 Setup 前核其实际文件大小/哈希。Setup 只向本次随机环境准备指定候选，然后写该环境自己的 activation。
2. 使用真实 Windows UserProfile 下的新 `probe-[24hex]` 环境。目录创建时即设置当前用户 SID owner 与当前用户/SYSTEM 私有 ACL；祖先不能是重解析点。RuntimeProbe 创建健康的空 journal 和仅 Read 授权，随机内部 token 只经其私有 stdin。
3. 为 Codex 创建空 home、cwd、SQLite/log 目录。子进程环境只继承必要 OS 路径值；不继承 API token、代理或共享 daemon 变量。正常用户 config 只检测是否存在，不读正文；`project_root_markers=[]` 禁止向祖先搜索项目配置。
4. 先核 `initialize.codexHome` 和有效存储/权限配置、apps/plugins 关闭，再确认有效 `mcp_servers` 为空。之后才创建 ephemeral thread，配置唯一测试 server 与两个工具白名单。额外 MCP、登录/交互请求或模型回合都会使检查失败。
5. stdio 工具发现保持惰性连接，撤销 Read 后同一工具返回 `UNAUTHORIZED`。HTTP 入口启用前校验活动连接，未携带凭据时返回 401，撤权后实际 Launcher 正常退出并释放端口。两种传输都核对原实例和健康空日志。
6. 关闭本次 app-server stdin，等待实际进程及其 stdio 关闭、自有 Launcher/Node 消失，再 stop RuntimeProbe；连接数及受账 byte-array 容量必须归零。stdout 总接收限制为1 MiB、stderr64 KiB；收尾晚到的超额输出、未完成 JSONL 或强制终止均不能计为成功。

检查使用 Codex 的 `mcpServer/tool/call` RPC、指定客户端版本及实际权限环境，限制于两项工具和隔离运行时。除本机 HTTP 测试端点外不主动调用外部服务。平台或版本需要账户时，保留失败和缺失条件。

## 结果与清理

stdout 输出有限 JSON 摘要；完整同名结果位于本次环境中的 `codex-validation-result.json`。摘要包含候选身份、阶段、正常退出事实、剩余自有产品进程和 RuntimeProbe 哈希，不保存任意 RPC 错误正文、配置全文或工具数据。`passed=true` 需要实际调用与全部正常关闭同时成立，不能只看进程 exit0。

脚本不自动删测试环境。失败时保留现场；可能残留的自有进程按报告中的 PID、创建时间和环境内相对路径核对，不能按进程名批量结束。强制终止只能作为失败后的收尾，不能改写为通过。确认进程已结束、摘取必要脱敏结果后，复用既有清理入口：

```powershell
$probeRoot = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.skylineslink\environments\<摘要中的 ownedEnvironment>'
pwsh -NoProfile -File tests/integration/desktop/remove-owned-probe.ps1 -ProbeRoot $probeRoot
```

该入口核真实 UserProfile、随机目录名、精确 `.owned-probe` 内容和祖先/子项重解析点，再常规删除；不使用 `-Force`。若清理被占用、属性或重解析检查拒绝，保留并查明原因，不改换删除工具绕过。测试产生的 home、授权文件、日志和完整现场不得提交或上传。

首次将检查用于新的公开入口、客户端版本或 Core 候选时，另记录实际运行结果。仅语法/参数失败检查通过不能宣称客户端兼容已经验收。
