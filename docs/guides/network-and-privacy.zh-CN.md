# 网络与隐私

本页适用于八个版本（`14sp1`、`15.1`、`16`–`21`）的工作台和 MCP 宿主。说明本产品会发起哪些网络连接、哪些数据会到达 AI 客户端、怎样完全离线运行，以及怎样在不改动工程和设备的情况下试用。英文概要见[项目首页的 Network and privacy 一节](../../README.md#network-and-privacy)。

## 要点

- 本产品没有遥测、使用统计或崩溃上报，也不调用任何 AI 服务。
- 唯一不需要你或 AI 客户端发起的连接是工作台的更新检查，它从 GitHub 读取发布信息。
- 其他出站连接都只在命令或工具调用要求时发生，目标是你或 AI 客户端提供的地址。
- MCP 的 HTTP 端点没有认证，也不加密。HTTP 默认关闭，默认传输是 stdio。

本页只说明本产品。TIA Portal、PLCSIM、WinCC Unified Runtime 和 AI 客户端有各自的网络行为和隐私条款。

## 出站连接

| 连接 | 目标 | 发生时机 | 发起方 | 怎样避免 |
|---|---|---|---|---|
| 工作台更新检查 | `api.github.com`；失败时改读 `github.com` 上的发布页 | 工作台加载 MCP 页时（正常启动即加载），以及在 **设置** 中选择 **检查更新** 时 | 自动，或你 | 没有关闭开关。用防火墙阻止工作台的出站 HTTPS，工作台会显示“无法检查”并继续运行。 |
| `CheckProductUpdate` 工具 | `api.github.com`；失败时改读 `github.com` 上的发布页 | 只在 AI 客户端调用该工具时 | AI 客户端 | 不调用该工具；它不能从工具目录中移除。 |
| 更新器（`runtime/tools/TiaMcp.Updater.exe`） | `api.github.com`、`github.com` 和 GitHub 发布附件下载 | 你运行它，或在 **设置** 中选择 **更新服务…** 时 | 你 | 不运行更新器，改为自行下载并解压发布包。 |
| S7 协议 | 工具参数中的 PLC 地址，TCP 端口 102 | AI 客户端调用 `ProbeS7CpuIdentity`、`GetPlcRunStateS7`、`GetPlcLiveValuesS7` 或 `SamplePlcLiveValuesS7` 时 | AI 客户端 | 使用在线目标白名单。 |
| OPC UA | 工具参数中的 `opc.tcp` 端点（默认端口 4840），匿名且不启用安全策略 | AI 客户端调用 `GetPlcLiveValuesOpcUa` 时 | AI 客户端 | 使用在线目标白名单。 |
| S7 Web 服务器 API | 通过 HTTPS 连接工具参数中的 PLC 地址 | AI 客户端调用 `GetPlcWebVars`、`GetPlcWebDiagnostics`、`WritePlcWebVars` 或 `SetPlcWebOperatingMode` 时 | AI 客户端 | 使用在线目标白名单。 |
| TIA Portal 在线功能 | 工具参数中的 PLC 地址，经 TIA Portal 的 PG/PC 接口 | AI 客户端调用 `ConnectOnlinePlc`、`DownloadPlc` 等在线工具时（`15.1` 至 `21`） | AI 客户端 | 使用在线目标白名单。 |
| PLC 伴随工具 | 取决于伴随命令，可能连接设备 | AI 客户端以 `mode=run` 调用 `RunPlcCompanionTool` 时 | AI 客户端 | 配置任意在线目标列表；配置列表后 `mode=run` 会被拒绝。 |
| `tia install-plc-tools` | pip 使用的 Python 包索引（未另行配置时为 PyPI） | 你运行该命令时 | 你 | 不运行该命令；伴随工具是可选功能。 |
| 远程 MCP 中继 | 客户端配置中 `--relay <url>` 的端点 | AI 客户端用该配置启动服务时 | 你 | 使用不带 `--relay` 的本机 stdio 配置。 |
| 端点检查 | 已保存的 MCP 端点的 `/mcp/health`，以及你测试的端点 | 启动工作台后第一次打开 **环境检查** 时、生成诊断包时，以及在 MCP 页测试连接时 | 打开页面，或你 | 不保存远程端点。 |
| **设置** 中的链接 | 在浏览器中打开 GitHub 发布页和项目主页 | 你选择链接时 | 你 | 不选择这些链接。 |

更新检查发送的内容：一个 HTTPS `GET` 请求，User-Agent 中含产品版本。GitHub 能看到你的 IP 地址。不发送工程数据、路径或用户名。以 `--mock` 模式运行、从源码检出目录运行或不在已解压的交付包中运行时，工作台不做更新检查。

更新器在改动任何文件之前，先用同一发布中的 `.sha256` 文件核对下载的 ZIP。两个文件来自同一个 GitHub 发布，因此这项核对能发现下载损坏，不能发现被篡改的发布。

以下连接不离开本机：

- 工作台和 MCP 宿主之间的工程调用与审批通过命名管道进行，管道只接受同一 Windows 用户的进程。
- PLCSIM Advanced 工具使用本机的 PLCSIM Advanced API。
- WinCC Unified Runtime 工具使用运行时在本机提供的 `HmiRuntime` 命名管道。

## MCP 的 HTTP 端点

HTTP 默认关闭。默认传输是 stdio：AI 客户端在同一台电脑上启动宿主，不在网络上监听。

启用 HTTP 后，能访问端点的任何设备都无需密钥或密码即可调用全部工具。链路是明文，能观察流量的人可以读到工程数据和调用中传入的 PLC 密码。只在可信局域网或虚拟机的仅主机网络中启用 HTTP。

启用 HTTP 时的限制：

- 宿主只接受回环、私有、链路本地或共享（CGNAT）IP 地址，拒绝 `0.0.0.0`、IPv6 任意地址和公网地址。未指定 `--http-prefix` 时监听 `http://127.0.0.1:8735/`。
- 每个请求的 `Host` 和 `Origin` 必须在允许范围内，否则返回 HTTP 403 并写入审计。
- MCP 页的 **网络权限** 会添加一条只接受本地子网的 Windows 防火墙规则，对全部网络配置文件生效，包括公用网络。笔记本接入公用网络时，服务运行期间同一子网的设备可以访问端点。

配置步骤见[配置指南](../getting-started/configuration.md)。

## 哪些数据到达 AI 客户端

工具结果发给你连接的 MCP 客户端，再由该客户端发给它使用的模型服务商，适用该客户端的隐私条款。视调用的工具而定，结果可能包含块源码、变量表、硬件配置、工程路径、PLC 实时值和错误消息。

本产品自身不向任何 AI 服务发送数据。

密码：

- 部分工具接受明文 PLC 密码参数。在对话中输入的密码会进入客户端的历史记录。
- 要让密码不进入对话，使用工作台凭据引用（例如 `"password": "workbench:plc-admin"`），在工作台审批卡中输入密码，详见[配置指南](../getting-started/configuration.md)。
- 审批卡和审计日志用固定占位符替换凭据值。
- **环境检查** 生成的诊断包是本机 ZIP 文件。写入前，工作台遮盖密钥、私钥、认证头、URL 中的凭据、用户名和用户目录路径。诊断包不会自动上传，是否分享由你决定。

日志、审计日志和诊断文件保存在交付包的 `data` 目录，或配置指南所述的回退目录中。

## 完全离线运行

1. 使用本机 stdio 客户端配置，不启用 HTTP，也不使用 `--relay`。
2. 用 Windows 防火墙阻止交付包中程序的出站互联网访问，或使用不联网的电脑。工作台更新检查随后静默失败。
3. 不调用 `CheckProductUpdate`，不运行更新器，也不运行 `tia install-plc-tools`。
4. 要让服务不连接任何设备，打开 **设置** > **安全与审批** > **在线目标 IPv4 白名单**，保持列表为空并选择 **保存在线目标**。此后全部在线目标都会被拒绝，包括 S7、OPC UA、Web API 和 TIA Portal 在线功能。

离线时仍可使用：全部离线工程工具（读取和编辑块、变量、硬件和 HMI 对象，导入导出，编译）；交叉引用（`GetPlcCrossReferences` 适用于 `18`–`21`，`AnalyzePlcCrossReferences` 适用于全部八个版本）；`SearchOfflineHelp`，它检索本机安装的 TIA Portal 帮助和你放在 `data/manuals` 中的文本手册。没有 TIA Portal 时，可在交付包根目录运行 `TiaOpenness.exe --mock` 查看工作台；该模式显示模拟数据，不做更新检查。

## 不改动任何内容地试用

使用可以丢弃的电脑或虚拟机快照，以及工程的副本而非原件。在线测试使用 PLCSIM 或 PLCSIM Advanced，不连接真实控制器。

然后组合使用现有的控制手段：

- **写操作审批** 默认开启。`WRITE` 和 `ONLINE-WRITE` 工具的每次实际执行，以及保存或关闭工程，都在工作台等待你决定。拒绝每张审批卡或让它超时（默认 120 秒），调用会在开始前被拒绝。AI 客户端不能审批，也不能关闭审批。预览（`dryRun=true`）和读取工具不需要审批。用 `GetApprovalStatus` 查看当前状态。
- **物理设备在线写入** 即使关闭写操作审批，仍须工作台中有人确认。
- **在线目标白名单**：保存空列表以拒绝全部在线目标，或只列出仿真器地址。
- **Claude Code 写保护钩子**：使用 Claude Code 插件时，每次工具调用前运行 `runtime/tools/TiaMcp.WriteGuard.exe`。未设置 `TIA_MCP_ALLOW_ONLINE_WRITE=1` 时，它拦截实际执行的 `ONLINE-WRITE` 调用，预览照常运行。要拦截更多类别，在 Claude Code 会话的环境中设置 `TIA_MCP_GUARD_DENY_OPERATIONS`，例如 `WRITE,FILE,EXECUTE,UI`。列表中的类别连预览也会被拦截，`TIA_MCP_ALLOW_ONLINE_WRITE` 不能解除。`TIA_MCP_WRITE_GUARD=0` 关闭钩子。其他 MCP 客户端不运行该钩子。
- **只读工具**：`READ`、`OFFLINE` 和 `ONLINE` 类工具不改动工程或设备。`RunReadOnlyToolBatch` 可一次执行多个只读调用。各工具的操作类型见[工具矩阵](../reference/tool-matrix.md)。

`FILE`、`EXECUTE` 和 `UI` 类工具不等待写操作审批。`FILE` 类工具在本机写文件，其中少数交换工具还能导入到已打开的工程；`EXECUTE` 类工具执行编译或检查；`UI` 类工具改变工作台或 TIA Portal 编辑器的显示。使用 Claude Code 时，把这些类别加入 `TIA_MCP_GUARD_DENY_OPERATIONS` 即可拦截。

## 发布完整性

- 每个发布包含一个 ZIP 文件和一个记录其 SHA-256 摘要的 `.sha256` 文件。下载后请核对摘要。
- 准备发布时会针对 nuget.org 扫描依赖漏洞。未经维护者批准的 High 或 Critical 级问题会阻止发布。
- 发布文件没有 Authenticode 签名，启动时 Windows SmartScreen 可能显示警告。
- 当前发布不含 SBOM。第三方组件及其许可证见[第三方声明](../licenses/THIRD-PARTY-NOTICES.md)。
