# MCP 图形配置指南

第一次使用请先阅读[新手使用指南](beginners.zh-CN.md)，完成环境准备、连接和单个函数练习。本页用于查询连接选项、各 AI 客户端的填写方法、升级和故障处理。

从完整解压的交付包根目录打开 `TiaOpenness.exe`。在活动栏选择 **MCP**（Ctrl+3）启动服务并复制服务地址，再把地址填入 AI 客户端。工作台不读取也不修改 AI 客户端的配置文件。选择 **项目**（Ctrl+1）返回项目页，项目和 PLC 操作通过已连接的 MCP 会话执行，并沿用该会话的审批和审计。标题栏显示当前页，底部状态栏显示 MCP 服务与会话状态。**设置** 可切换语言、主题和强调色，也可检查更新。工作台使用包内的 .NET 10 运行时（`runtime/dotnet`），请保留完整解压目录。

活动栏快捷键按页面顺序排列：Ctrl+1 项目、Ctrl+2 协作（审批与 AI 调用）、Ctrl+3 MCP、Ctrl+4 检查、Ctrl+5 审计、Ctrl+6 日志、Ctrl+7 组件库。Ctrl+,（逗号）打开设置，Ctrl+K 打开命令面板。Ctrl+O 打开项目选项，Ctrl+S 保存项目，Ctrl+B 编译 PLC 软件，Esc 关闭临时界面。保存和编译沿用原有确认与审批。

使用 Claude Code 插件时，请阅读[插件安装指南](plugin.md)，设置插件要使用的交付包和 TIA 发布版本。

## 同一台电脑

1. 选择 **本机直连**。
2. 选择准确 TIA 版本：V14 SP1、V15.1、V16、V17、V18、V19、V20、V21 或 V21.1（未经真机验证）。
3. 工作台自动检测安装，未安装的版本不能选择。没有检测到时，选择 **更改** > **浏览** 并指定安装文件夹，例如 `C:\Program Files\Siemens\Automation\Portal V21`；工作台随即启用该目录中的版本。
4. 选择 **启动 HTTP 服务**。服务只监听 `127.0.0.1`，不需要管理员权限、网络权限和防火墙规则。默认端口是 `8765`；端口被占用时，页面写明占用它的程序，请换一个端口。
5. 选择 **复制地址**（例如 `http://127.0.0.1:8765/mcp`），按[在 AI 客户端中填写地址](#在-ai-客户端中填写地址)操作。

使用期间保持工作台打开，关闭工作台会停止服务。重新启动服务后，客户端需要重新连接；仍报会话失效时，重启客户端或新建会话。需要每次自动启动时，打开 **随工作台启动服务**：它记住当时的 TIA 版本、`127.0.0.1` 和端口，只在 **本机直连** 模式显示，默认关闭。记住的版本如果已不在本机，工作台改用已安装的版本，地址和端口不变，并在页面上说明。所选版本应与实际 TIA 和工程匹配，选择器不转换工程版本。

这台电脑上的所有程序和用户都能访问该地址，并读取已打开的工程。写入仍须在工作台审批，除非已关闭审批；读取不需要审批。关闭审批后，能访问该地址的任何程序都能直接修改工程。多人共用的电脑请在用完后停止服务。

4.0 的九版启动命令由统一产品表生成：`runtime/v<发布键>/TiaMcp.FoundationHost.exe --release-key <发布键>`。
九个版本都自动发现 `worker/TiaMcp.PlcWorker.<发布键>.exe`；无需配置 worker 路径。参数包含 `--bundle-root <绝对包根>`、准确版本和 TIA 安装路径；缺少所选版本的宿主或 worker 时拒绝启动，不切换版本。工作台本身也接受 `--bundle-root <绝对包根>` 或 `TIA_MCP_BUNDLE_ROOT`：命令行优先，然后是环境变量，最后是正式安装/开发输出位置。根必须包含 `manifest/package-manifest.json`；显式根无效立即报错。

### TIA Portal V21.1

V21.1 使用自己的版本键 `21.1`，**未经真机验证**。

- 只装 V21.1 时选择 `21.1`。版本键 `21` 不使用 V21.1 的安装，显式指定路径也一样；环境检查会指向 `21.1`。
- V21 与 V21.1 并存时，各用各的安装目录；自动选择仍为 `21`。
- `21.1` 不含 CFC、DCC 和 Test Suite 工具。
- 保存需要新工程版本时会被拒绝，不会自动升级工程或全局库。要升级，请在 TIA Portal 中自行另存为新版本。

## 虚拟机与宿主机，或两台电脑

### TIA 所在电脑：启动服务

1. 用运行 TIA 的 Windows 用户打开工作台，选择 **虚拟机 / 远程**。
2. 选择 TIA 版本和安装根目录，填写该电脑的实际 IPv4 和端口，默认 `8765`。
3. 选择 **防火墙规则**，完成管理员授权，再选择 **启动 HTTP 服务**。
4. 确认状态为“HTTP 运行中”，复制服务地址，保持窗口打开。

用户应属于 `Siemens TIA Openness` 组，添加后注销重登，并处理首次 TIA 访问提示。“防火墙规则”配置所选 HTTP 地址和本地子网入站规则。

Openness 允许列表检查只读 64 位注册表，核对 `Openness\AllowList` 中各 worker 的 `Entry` 和 `Entry (1)` 等编号条目；
V16 还会核对 `Openness\16.0\Whitelist` 中同样的条目。
同一条记录的路径、UTC 修改时间和 SHA-256 均匹配当前文件时，该 worker 即通过。旧版授权记录可以保留。

### AI 所在电脑：连接服务

1. 可选：在该电脑上也打开工作台，选择相同模式，填写 TIA 电脑的 IPv4 和端口，选择 **测试连接**。测试成功的地址会保存，供下次使用。
2. 在 AI 客户端中填写服务地址，例如 `http://192.168.56.10:8765/mcp`，建议名称 `tia-portal`。
3. 重启客户端或新建会话。

AI 所在电脑不需要安装 TIA；客户端能填写地址时，也不需要交付包。测试连接成功说明 MCP 可达，仍需让 AI 确认实际 TIA 工程和 PLC。

HTTP 免密钥且使用明文。能访问端点的设备可以调用工具，能监听链路的人可以读取工程数据和 PLC 凭据。只在可信局域网或虚拟机的仅主机网络中启用。旧启动命令中的 `--http-api-key` 会被拒绝，请移除该参数及其值。

中继对回环、RFC 1918、`169.254.0.0/16`、IPv6 ULA/link-local 地址始终直连；主机名解析到这些地址时也绕过代理。其他地址遵守 `HTTP_PROXY` / `HTTPS_PROXY` / `ALL_PROXY` 和 `NO_PROXY`，未设置环境代理时使用系统代理。中继保留 MCP 会话、通知、取消和分页结果，不自动重放失败请求。

**环境体检 → 代理与远程连接** 显示环境与 WinINET 代理设置、各个已保存端点的路由，以及直连和经代理的探测状态。探测请求 `/mcp/health`，正常返回 HTTP 200，0 表示不可达。代理拦截了该地址时，在 AI 客户端实际进程环境的 `NO_PROXY` 中加入服务所在电脑的地址，然后重启客户端；部分桌面客户端启动会话时会覆盖该变量，请同时查看客户端自己的代理设置。`127.0.0.1` 也可能受代理变量影响，可在 `NO_PROXY` 中写入 `127.0.0.1,localhost`。

HTTP 服务检查所有请求的 Host 和 Origin（包括健康检查）。允许配置端点、同端口回环地址及显式允许的源；其他值返回 403 并写入审计。确需反向代理或浏览器来源时，人工通过 `--http-allowed-origins https://trusted.example:8443` 添加准确的 scheme、host 和 port，不使用通配符。

### 文件、PLC 和保存分别是什么

- **文件路径**：导入工具读取 TIA/MCP 电脑上的文件。在虚拟机模式中，宿主机 `D:\...` 不会自动成为虚拟机的同一路径；先把源文件复制到服务端可读取的位置。
- **选择 PLC**：一个工程可能包含多台 PLC，程序导入、浏览和编译需要明确目标。使用工程树实际返回的软件路径；工作台在设备下拉框中选择。
- **保存工程**：导入和编译可能只改变当前打开的工程。核对结果后调用 `SaveProject`，或在工作台选择 **保存项目**，才完成相应保存操作。

这些是完成一次实际操作的步骤，不是另外增加三个功能。

## 在 AI 客户端中填写地址

在客户端的 MCP 设置中新增一个服务：类型选 HTTP（也叫 Streamable HTTP，不是 SSE），地址填工作台显示的地址，名称建议 `tia-portal`，不填密钥。

下表是常见写法，供对照。客户端更新后写法可能变化，以客户端自己的文档为准；本项目没有逐一实测这些客户端。

| 客户端 | 常见写法 |
|---|---|
| Claude Code | `claude mcp add --transport http tia-portal http://127.0.0.1:8765/mcp` |
| Codex | 配置文件中 `[mcp_servers.tia-portal]` 一节，写 `url = "http://127.0.0.1:8765/mcp"` |
| Gemini CLI、Qwen Code | `mcpServers` 中的条目用 `httpUrl` 字段 |
| Cursor | `mcpServers` 中的条目用 `url` 字段 |
| VS Code · Copilot | 根键是 `servers`，条目写 `"type": "http"` 和 `url` |
| OpenCode | 根键是 `mcp`，条目写 `"type": "remote"`、`url` 和 `"enabled": true` |
| 其他客户端 | 在其文档中查找“Streamable HTTP”或“远程 MCP 服务器” |

通用示例（字段名因客户端而异）：

```json
{"mcpServers":{"tia-portal":{"type":"http","url":"http://127.0.0.1:8765/mcp"}}}
```

客户端不能填写地址时，可以改用 stdio 启动命令，例子见 [cursor.example.json](cursor.example.json)；此时由客户端自己启动宿主，工作台不必打开。

### 先删除旧条目

以前由工作台写入的条目可能仍在客户端中。工作台不读取、不修改也不删除它们。一个 TIA Portal 进程同时只由一个会话使用，旧条目会自己启动一个宿主并与本服务争用 TIA，出现“被占用”或找不到工程。

旧条目的特征是类型为 stdio，命令中含 `TiaMcp.FoundationHost.exe` 或 `--relay`，名称多为 `tia-portal` 或 `tia-portal-vm`。先删除或停用它，再添加地址。保留两种方式时，一次只启用一个。

确认是否连上：MCP 页的状态行按实际会话显示“等待 AI 客户端连接”“已连接”或“已连接，已读到 TIA Portal”。出现最后一种，AI 才真正读到了 TIA。**更多说明** 中列出服务可用、会话建立、工具目录和读取 TIA Portal 四个阶段，供排查使用。客户端名称由客户端自报，未经核实。

### 旧版本留下的文件

旧版工作台写入客户端配置时留下的 `.bak_...` 备份原样保留，可能含明文凭据，请妥善保管，确认不需要后自行删除。

本机连接记录默认位于可写交付包的 `data\config`；可用绝对路径环境变量 `TIA_MCP_DATA_DIRECTORY` 指定数据根。无法定位交付包或其 `data` 不可写时，沿用 `%LOCALAPPDATA%\TiaPortalMcp`。安装目录应不需要管理员权限就能写入，不要放在 `C:\Program Files`：TIA Portal 以普通权限写导出文件，不能写入时，导出、临时文件、报告和恢复备份改存到用户目录，**检查** 页会提示。首次使用新目录只复制缺失的旧记录，保留旧文件且不覆盖已有文件；HTTP 服务配置按所选版本保存为 `http-v<版本>.json`，测试成功的远程地址保存为 `client.json`，只含地址和端口。

九个版本的 net48 PLC worker 均要求所选数据根的绝对路径最多为 **148 个 UTF-16 代码单元**，末尾的目录分隔符不计入长度。Windows 的 260 个代码单元中，结束符和根后的分隔符各占一个。最长的固定相对路径是 `logs\studio` 下的原生导出日志，含进程号、启动时间和 GUID，最多占 110 个代码单元。若使用 `%LOCALAPPDATA%\TiaMcp` 回退目录，临时文件和原生导出日志写到系统临时目录，回退目录下最长的是 `diagnostics` 中轮换后的调用日志（95 个代码单元），因此回退目录的上限为 **163 个代码单元**。

对于含用户所选块名或脚本名的导出路径，上限只计入固定的目录、分隔符和扩展名。同一数据根下，名称越长，可用的路径余量越少。路径超限时，宿主会在启动 worker 前报告所选路径和上限。MCP 错误消息保留上限，并将本地路径显示为 `<path>`。将 `TIA_MCP_DATA_DIRECTORY` 设为较短的绝对路径后重新启动服务。

### 工具凭据

在工具说明标有工作台凭据的字段中填写引用，例如 `"password": "workbench:plc-admin"`。名称由 1 至 64 个英文字母、数字、点、下划线或连字符组成，首字符为字母或数字。实际密码在工作台审批卡中输入。先核对工具和目标，再填齐各名称的密码并批准。读取和关闭写入审批时也会出现这张卡。

默认仅用于本次调用。勾选“在本次工作台运行期间记住”后，同名引用只在下次批准同一工具、同一目标且传输保护设置一致时复用。工具、目标或传输保护设置变化时，审批卡会显示原目标并要求重新输入。设置中的“工作台凭据”列出名称和输入时的目标，可逐项移除或全部清除。退出工作台后须重新输入。

预览和审批预检会使用空密码并附警告，需要认证的设备可能拒绝预览。使用空密码导致的凭据校验或可能与认证相关的原生预检失败，会以脱敏消息显示在审批卡上，仍须人工批准。其他参数或应用条件被拒绝时，调用在审批前终止。启用放宽 TLS 或证书验证的选项时，审批卡会列出这些选项。直接调用和 `CallTool` 转发支持引用，`PreviewToolCall` 可以预览。批次中的引用须改为单独调用。`vault:` 引用会返回 `INVALID_ARGUMENT`。长度不足 4 个字符的密码回显可能保留。工具仍接受明文密码，直接在对话中输入的密码会进入客户端记录。详见[安全规范](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/security.md)。

### MCP 会话与 worker

九个版本都由 FoundationHost 提供 MCP，每个 MCP 会话使用一个 PLC worker（`runtime/v<发布键>/worker/TiaMcp.PlcWorker.<发布键>.exe`）；交付包不再包含 V20/V21 引擎。隔离开关 `--isolate-openness` 和 `--no-isolate-openness` 已删除。使用工作台生成的宿主命令，无需选择隔离模式。

worker 超时预算默认为 120 秒，每个代次的首次附着为 300 秒，编译、传输、导入导出、归档和库更新为 300 秒。可用 `--worker-timeout-config` 或 `TIA_MCP_WORKER_TIMEOUTS` 设置分类预算，`--worker-timeout-seconds` 设置默认预算。派发前可以取消。调用超过等待预算时返回 `in-progress` 和 `OPERATION_IN_PROGRESS`，原调用继续执行。用返回的 `activeRequestId` 调用 `GetCallResult(requestId)` 读取最终结果。

用 `GetOpennessWorkerStatus` 查看 worker 代次、活动调用和故障（九个版本都提供，返回字段按版本略有不同）。运行中的调用列在 `GetSessionState.data.sessionState.running`，其他原生请求得到 `worker-call-running`。`DisconnectPortal` 和 `RestartOpennessWorker` 等待该调用完成后才可执行。结果未知时先读 `GetCallResult` 并检查 TIA 工程及调用日志。也可显式使用 `RestartOpennessWorker` 重启当前会话的 worker；重新连接后必须再次绑定工程。详见[worker 与恢复](../guides/openness-worker-isolation.md)。

## 工具显示与示例

<!-- generated:tool-counts:begin -->
由 `generate-tool-counts` 从 `manifest/version-tools.json` 和 `ToolProfiles.resx` 生成。以运行时 `tools/list` 为准。

| TIA 版本 | 注册工具数 | lite 档 |
|---|---:|---:|
| V14 SP1 | 292 | 95 |
| V15.1 | 333 | 98 |
| V16 | 359 | 98 |
| V17 | 382 | 98 |
| V18 | 407 | 100 |
| V19 | 483 | 100 |
| V20 | 504 | 103 |
| V21 | 523 | 106 |
| V21.1（未经真机验证） | 510 | 106 |
<!-- generated:tool-counts:end -->

九个版本默认使用 lite 档，可用 `FindTools` / `CallTool` 访问其余工具，或向宿主传入 `--profile full`。

| 档位 | 内容 | 适用 |
|---|---|---|
| `lite`（默认） | 常用工具，约 100 个 | 大多数客户端 |
| `compact` | 27 个核心工具，列表小于 40 KB | 本地小模型，以及限制工具数量、同时接入多个 MCP 服务的客户端 |
| `full` | 全部注册工具 | 需要直接看到每个工具，并且没有数量限制的客户端 |

用宿主参数 `--profile <档位>` 或环境变量 `TIA_MCP_PROFILE` 选择，其他取值会被拒绝并列出可用档位；`config` 命令用 `--compact` 或 `--full` 写入。档位只影响列出的工具，不影响能调用的工具；会话中途不会改变。

九版共用 `plc-foundation` 展示名称，提供发现、桥接和批处理入口。所有版本都用 `GetToolUsage` 读取自己的参数、语言示例和调用序列。修改配置后重启服务与客户端，刷新目录缓存。

Foundation 的单项软件工具接受工程树中的精确 `softwarePath`，也接受唯一的 PLC/device 别名；`plc` 参数使用同一规则。`table` 可传 `ListPlcTagTables` 返回的精确转义路径，或唯一的单段原始 `Name`（包含中文名称）。批量块/类型导出和目录导入保留精确软件路径及组路径要求。`ExportPlcBlock`、`ExportPlcBlocks` 与 `ExportPlcTypes` 接受已有目标目录；`ExportPlcBlock` 的实际输出文件从 `data.outputFile` 读取。变量表等单项 XML 导出的路径类型不同，按当前版本的 `GetToolUsage` 核对。

## 离线帮助与自备手册

`SearchOfflineHelp` 在本机检索两类资料，不联网，也不需要 Openness 选件：

- 当前版本已安装的 TIA Portal 帮助，位于 `<TIA 安装目录>\Help\<语言>\*.zip`。V20/V21 已核实此布局；V14 SP1–V19 尚未核实，布局不符时返回 `helpAvailable=false` 和原因。安装目录依次取环境变量 `TiaPortalLocation`（文件夹名须与当前版本一致，例如 `Portal V21`）、注册表和默认的 `Program Files\Siemens\Automation\Portal V<版本>`，只采用含 `Help` 文件夹的候选；UNC 路径、网络驱动器和链接（联接点）不读取。首次检索时建立索引，每次调用最多用 20 秒，索引保存在数据根的 `cache\help`。返回 `indexComplete=false` 时按[索引未完成时](#索引未完成时)处理。
- 数据根 `manuals` 文件夹（含子文件夹）中你自己的笔记：只读 `.md` 和 `.txt`，最多 200 个文件，每个不超过 8 MiB，合计不超过 64 MiB；Markdown 标题作为章节路径。文件夹为空或不存在时不提示。这些笔记是用户数据，不随交付包发布，也不写入示例；只放你有权使用的内容，不要放入西门子 PDF 或帮助文件。

### 索引未完成时

`indexComplete=false` 时，已建索引的部分照常检索；没有命中不代表本机没有安装这部分帮助。`helpIndex` 中的 `reason` 给出原因，`retryable` 说明再调用一次是否有用；`indexBytes`、`indexBytesLimit`、`pages`、`pagesLimit` 是当前用量和上限。

| `reason` | `retryable` | 处理 |
|---|---|---|
| `time-budget` | `true` | 本次 20 秒已用完，再调用一次继续 |
| `file-unavailable` | `true` | 有帮助文件或索引文件被占用、拒绝访问、损坏或暂时无法写入，稍后再调用一次 |
| `busy` | `true` | 另一个进程正在使用索引，稍后再调用一次 |
| `index-size-limit` | `false` | 索引大小已到上限，按下文调高 |
| `index-page-limit` | `false` | 页数已到固定上限 300000，不能调高 |
| `cache-unavailable` | `false` | 索引无法保存，检查数据根 `cache\help` 的写权限和磁盘空间 |

索引大小上限用环境变量 `TIA_MCP_HELP_INDEX_MB` 设置，单位 MiB，默认 1024（4.6.1 及更早版本为 256），范围 64–2048，对每个版本、语言和安装目录的索引分别计算。按 V21/V21.1 的帮助估算，一种语言的完整索引约需 400–720 MiB 磁盘空间（中文较大），首次要检索约 4–8 次才能建完；英文帮助估计有 27.5 万–30.7 万页，可能先到固定的 300000 页上限；这时返回 `index-page-limit`，调高 `TIA_MCP_HELP_INDEX_MB` 没有作用。检索时只读取索引文件，不把它整个载入内存。从 4.6.1 或更早版本更新后，停在 256 MiB 的旧索引会在之后的检索中继续增长到新上限；要保持原来的大小，请设为 `256`。不是整数或超出范围时使用默认值，并在 `data.warnings` 中提示。调高上限的步骤：

1. 在 Windows 用户环境变量中设置，例如 `TIA_MCP_HELP_INDEX_MB=2048`。由 AI 客户端以 stdio 启动宿主时，也可写在该条目的 `env` 中。
2. 停止 MCP 服务，关闭并重新打开工作台，再启动服务；工作台启动的服务沿用工作台的环境变量。以 stdio 启动时重启客户端。
3. 再次检索，直到 `indexComplete=true`。索引从原处继续，不必删除 `cache\help`；在旧上限处只建了一部分的帮助文件会完整重建。

调低上限后，已有索引仍可使用，只是不再增加。

## V4 结果、审批与审计

打开受保护的工程或还原归档时，在支持 UMAC 的版本中同时传入 `umacUserName` 和 `umacPassword`。工程用户选 `umacUserType: "Project"`，UMC 用户选 `"Global"`。

每个工具结果都是 V4 信封：检查 `ok`、`data`、`error` 和 `meta`，重点读取 `meta.outcome`、`meta.execution`、`meta.completeness` 与分页字段。遇到 `OUTCOME_UNKNOWN` 时先检查工程实际状态，按要求重置会话，不要自动重放写操作。D1 原生行为目前仍为 `current`、L5 为 `NOT RUN`；离线测试不会改变真机验收状态。

Foundation worker 的前置参数错误会把可修正的 worker 消息放在 `error.message`，并在 `INVALID_ARGUMENT` 中标出参数；路径和密钥按既有脱敏规则处理，消息长度有上限。读失败的诊断位于 `error.details.nativeMessage`。未知写入仍返回 `OUTCOME_UNKNOWN`，worker 消息位于错误详情中；先核对 TIA 状态，再按结果要求重置会话。

MCP 的 `WRITE` / `ONLINE-WRITE` 实际执行默认等待工作台审批后才派发；`dryRun=true` 和候选工具的 `mode=preview` 不等待审批，也不作为写请求写入审计。`SaveProject`、`SaveProjectCopy`（save-as）和 `CloseProject` 的实际执行也须审批，尽管工具目录将它们标为 `SESSION`；连接、附着、打开和断开等其他会话操作仍不审批。拒绝、默认 120 秒超时或工作台不可用时，返回 `CONFIRMATION_REQUIRED`，操作在开始前被拒绝；MCP 客户端不能自行审批。审批、决定和操作结果记录在共享 `data/logs/audit` 哈希链，可通过工作台审计页或 `tia audit verify` 校验。哈希链只验证保留记录间的完整性，不能证明整段日志未被删除。诊断调用包位于 `data/diagnostics`，普通引擎和工作台日志位于 `data/logs`；详细路径和只读安装回退见[运行时布局](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/design.md)。

同一次 MCP 实际写调用只记录一条 `request`，使用响应 `meta.requestId`，已知时带上 `planHash`。获批或关闭审批后的实际派发才记录 `start`；拒绝和超时记录 request、审批决定及 end，不记录 start。各类审计事件用同一 requestId 关联响应和审批决定。

审批卡和审计的参数摘要用固定占位符替换凭据。写操作预览的 `planHash` 用宿主进程专用的 HMAC 绑定敏感值；更换密码或重启宿主后，请重新预览并使用新的计划哈希。

## 更新

### 从 3.x 升级到 4.0

3.x 到 4.0 必须全新安装。下载完整的 4.0 ZIP 并解压到一个新文件夹；不要覆盖 3.x 文件夹。3.3 的 PowerShell 更新器会在备份或替换前检查包是否包含它要求的旧布局文件。4.0 不再包含这些文件，因此 3.3 更新器会报告 `package is incomplete` 并退出，不会替换或删除现有安装的文件；此前下载的 ZIP 留在安装目录的 `.update\`，解压副本留在系统临时目录的 `tia-mcp-update-<进程号>`，可以手动删除。保留旧文件夹，直到 4.0 工作台和 AI 客户端的连接确认完成。

4.0 的 MCP 服务程序名和 MCP 工具名都已变化。删除 AI 客户端中 3.x 的启动命令，改填新工作台给出的服务地址，并重启客户端、刷新工具缓存。

| 3.3 中的数据 | 4.0 中的位置 | 搬迁方式 |
|---|---|---|
| 连接设置：`%LOCALAPPDATA%\TiaPortalMcp\` 下的 `http-v<版本>.json`、`client.json` | 可写交付目录的 `data\config\` | 首次启动时，4.0 在目标文件缺失时自动复制这些旧设置文件；保留 3.3 原文件作为备份。它们不是 AI 客户端的 MCP 启动配置。 |
| 工作台界面偏好：`%LOCALAPPDATA%\TiaOpennessStudio\ui.settings` | `data\ui\ui.settings` | 首次启动时目标文件缺失才会自动复制；保留原文件。 |
| 审批状态 | 3.3 没有工作台 MCP 审批状态文件；4.0 为 `data\config\approval.settings` | 无 3.3 状态可搬。新装 4.0 默认开启审批；以后重装 4.0 时，关闭程序后可复制该文件以保留审批开关和超时设置。 |
| 普通日志：`%LOCALAPPDATA%\TiaMcp\logs\<releaseKey>\` 和 `studio\` | `data\logs\<releaseKey>\` 和 `data\logs\studio\` | 4.0 不自动搬日志。旧日志留在原处即可；如需在新工作台中查看，可在两边程序关闭后复制对应子目录到新目录，避免覆盖已有文件。 |
| 审计数据 | 3.3 没有 4.0 的审批审计哈希链；4.0 保存在 `data\logs\audit\` | 没有 3.3 审计链可搬。迁移已有 4.0 安装时，如需保留校验链，关闭所有程序后完整复制整个 `audit` 目录，不要只复制其中一部分。 |

当交付目录不可写时，4.0 的设置回退到 `%LOCALAPPDATA%\TiaPortalMcp` 和 `%LOCALAPPDATA%\TiaOpennessStudio\ui.settings`，服务/工作台日志回退到 `%TEMP%\TiaMcp\logs\<releaseKey>` / `studio`，审批审计回退到 `%LOCALAPPDATA%\TiaMcp\logs\audit`。从 4.0 开始，后续版本更新使用随包的 C# 更新器。

### 从 4.0 更新到后续版本

先结束工程操作并保存需要保留的修改，关闭工作台、AI 中的 TIA 会话及 MCP 服务。交付目录可使用 **设置** > **关于与更新** 中的 **检查更新**；工作台首次显示 MCP 页或打开 **设置** 时会自动检查一次，可在同一位置关闭 **自动检查更新**。随包 `runtime/tools/TiaMcp.Updater.exe` 检查下载校验和、备份到 `.previous`，替换交付文件后重新打开工作台；日志显示在更新器控制台。更新前会等待指定的工作台退出，并拒绝正在运行的引擎、FoundationHost或 worker。用户数据目录和未归更新器所有的文件会保留，`.previous` 最多保留两份。源码 Git 工作区使用仓库的开发流程，不由交付更新器覆盖。虚拟机服务端更新完成后重新启动服务。

无界面时从交付根目录运行 `runtime/tools/TiaMcp.Updater.exe -InstallRoot . -Check` 检查版本，去掉 `-Check` 执行更新，或运行 `runtime/tools/TiaMcp.Updater.exe -InstallRoot . -Rollback` 恢复最近一次更新前的备份。可用 `-Version vX.Y.Z` 选择版本、`-Force` 重装、`-Repository owner/name` 指定发布仓库、`-TimeoutSeconds n` 设置网络超时、`-WaitForPid n` 等待一个进程退出，成功后用 `-RelaunchConfigurator` 重新打开工作台。更新器使用随 Windows 提供的 .NET Framework 4.8，因此替换 `runtime` 中的 .NET 运行时不会影响正在运行的更新器；它会先复制自身和配置到临时目录，再对安装目录进行更新。

工作台的更新检查和更新启动入口会拒绝 Git checkout、worktree（包括 `.git` 文件）以及保留源码标记的源码包；放在这些目录中的暂存包同样拒绝更新。只读安装仍能读取产品和客户端连接信息，软件自身数据沿用上述用户目录回退；可把完整新包解压到可写的新目录，再启动新目录中的工作台。

更新器在 TEMP 核对 ZIP 的 SHA-256，解压并验证必需文件和目标版本，然后把交付文件复制到安装目录的 `.staged\new` 并逐个核对哈希。更新器将待切换目录里的用户文件带入新版，写入 `.staged\switch.json`，再按顶层目录或文件重命名。旧版移入 `.previous`，新版移到原位，最后切换 `runtime` 和 `TiaOpenness.exe`。用户的 `data` 目录始终留在原位。

`-Rollback` 使用同一套分步切换：把 `.previous` 中最新的备份复制（不移动）到 `.staged\new`，按备份中的 `manifest/release-file-hashes.json` 核对哈希，带入用户新增或改写的文件，写入同样的 `.staged\switch.json` 后按顶层目录或文件重命名。被替换的版本连同新的收据移入 `.previous`，因此再次执行 `-Rollback` 会回到回滚前的版本。回滚中断时与更新中断的处理相同。

每次切换还在备份旁记录切换前已被用户改动或删除的清单文件（`<备份>.changed-files.json`）。备份中清单列出的文件缺失或哈希不符、又不在这份记录里时，回滚在改动任何文件前停止，并列出这些文件。4.0 至 4.4 的更新器留下的备份没有这份记录：其中哈希不符的文件会被提示（可能是更新前的用户改动，也可能已损坏）并照原样还原，只有缺失的文件才会停止回滚。删除旧备份时先把它改名为带 `.deleting-` 标记的名称，回滚不会选用删除到一半的备份。安装目录中有符号链接或目录联接时，更新和回滚都会停止并给出其路径。

切换记录使用 `formatVersion: 1`，后续版本的更新器会继续读取格式 1；回滚的切换记录多两个可选成员 `operation: "rollback"` 和 `restoredBackup`（被还原的备份，提交后先删除它再清理旧备份），读取格式 1 的更新器会忽略它们。遇到未知格式时会停止并报告版本号。

如果切换中断，请在重新打开工作台之前再次运行更新器。更新器先等待指定的工作台进程退出，核对交付进程已停止，再还原未提交的切换或清理已提交的新版。若 `runtime` 暂时移走，可从安装根目录运行 `.\.staged\TiaMcp.Updater.exe -InstallRoot .`。有未提交的切换记录时，`-Check` 会提示这条命令。该命令完成恢复后会继续正常更新。

更新已提交时，若旧备份或暂存文件暂时无法清理，更新器会报告成功并提示遗留路径。仍可使用 `-Check` 检查版本，或用 `-Rollback` 从 `.previous` 还原上一版。

更新和回滚日志保存在目标安装目录的 `data/logs/updater/`。如果无法在那里创建日志，更新器会尝试使用 `TIA_MCP_DATA_DIRECTORY` 指定的数据目录下的 `logs/updater/`。

## 常见问题

| 现象 | 检查或操作 |
|---|---|
| HTTP 地址拒绝访问 | 在服务端选择“防火墙规则”，检查实际地址 |
| 端口占用 | MCP 页写明占用端口的程序；停止它，或换一个端口并更新 AI 客户端中的地址 |
| 找不到 API | 版本、安装根目录和对应 Openness 安装 |
| 连接超时 | 服务端实际 IP、服务运行状态、网络和防火墙规则 |
| HTTP 503 / 未就绪 | 查看服务端日志 |
| 连接后没有工程 | 用当前版本的连接示例明确绑定目标工程 |
| 工具不存在 | 检查当前版本目录，V20/V21 再使用 FindTools |
| AI 说会话是只读的，不肯写入 | `GetSessionState` 中的 `sessionState.switches.approval.readOnly=true` 只表示 AI 客户端不能远程关闭人工审批开关，并非工程或会话只读。离线写操作先用 `dryRun=true` 预览，再传 `dryRun=false`，在工作台批准即可执行 |
| AI 看到 `UNVERIFIED_BEHAVIOR`、`behaviorPolicy=current` 或“native unverified”便不调用 | 这些只是内部 V4 契约的分档标记，不表示工具不可用；已注册的工具都可以调用。真正不支持的能力由服务端返回 `UNSUPPORTED_CAPABILITY` 或 `PRECONDITION_FAILED`，写入安全由 `dryRun` 预览和工作台人工审批保证 |
| AI 要求“联系管理员启用原生准入”或“完成原生验收认证” | 本产品没有这类准入或认证（工作台的写入审批是另一回事，照常生效）。`InitializeEnvironment` 中的 `nativeCertified=false`、`productionAccepted=false`、`plc-foundation` 只是固定的范围标记（见 `notAGate`）。`PRECONDITION_FAILED` 的 `condition=before-operation` 表示调用在操作开始前停止、工程没有改动；写入仍按工作台审批设置处理，按 `reasonCategory` 处理：`environment` 运行 `InitializeEnvironment` 并按 `recommendedFix` 修复，`worker-start` 重试一次，仍失败时不再重试，导出并反馈诊断包（宿主日志的 `call-refused` 行写明失败阶段），`process-discovery` 用同一 Windows 用户启动本版本的 TIA Portal，`release-mismatch` 启动本服务对应版本的 TIA Portal，或改用消息中指明的版本键（可能原因是只运行了其他版本；V21.1 使用版本键 `21.1`），`project-state` 先连接或打开工程，`internal` 在工作台导出诊断包并反馈 |

需要命令行诊断时使用 [CLI 指南](cli.md)。九个版本都固定使用每会话一个 worker，不提供隔离开关；状态查询与故障恢复见[worker 与恢复](../guides/openness-worker-isolation.md)。

作为 Claude Code 插件使用时，还会运行随包的 `runtime/tools/TiaMcp.WriteGuard.exe`；它记录审计并按环境设置控制在线写入。普通 GUI/MCP 连接不等于加载了该插件。具体工具执行参数与结果解释仍以 `GetToolUsage` 为准。

不能填写地址的客户端可参考 [cursor.example.json](cursor.example.json)：替换 `TiaMcp.FoundationHost.exe` 的绝对路径，并让 `runtime\v<发布键>` 与 `--release-key` 使用同一个版本。

从源码构建时，兼容启动器位于 `src/Workbench/Launcher/Launcher.cs`；构建入口与工作台资源位置见[仓库结构](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/development.md#3-仓库结构)。

原生调用诊断默认写入数据根的 `diagnostics`，`TIA_MCP_DIAGNOSTICS_DIRECTORY` 仍有最高优先级；无可用数据根时沿用 `%LOCALAPPDATA%\TiaMcp\diagnostics`。语言与主题位于 `data\ui\ui.settings`，同样只复制缺失的旧偏好。完整位置与回退规则见[运行时布局](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/design.md#软件自身的数据目录)。

## 在线目标白名单

`ConnectOnlinePlc` 需要显式 IPv4 `ipAddress`；`DownloadPlc`、`UploadDeviceParameters`、`GetPlcBlockFingerprints` 和 `UploadStationFromPlc` 需要显式 IPv4 `targetIpAddress`。PG/PC 接口仍可自动选择。V14 SP1 不提供 `ConnectOnlinePlc`，仍可读取在线状态和断开由 TIA 人工建立的连接。

数据配置目录中的 `data\config\online-targets.settings` 控制允许连接的地址，使用上述数据目录回退规则。文件格式如下，`#` 后是注释：

```text
# 单个地址和子网
 target=192.168.1.10
 target=192.168.2.0/24
```

文件不存在时，任何格式正确的显式 IPv4 地址均可通过；创建空文件会拒绝全部地址。已配置文件无法读取或格式无效时拒绝在线目标，避免失去限制；未列出的地址在审批和 worker 调用前拒绝，预览也一样。只支持四段十进制 IPv4，八位组除单个 `0` 外不允许前导零（例如 `192.168.001.010` 会拒绝）；地址参数也不接受前后空白。CIDR 前缀为 0–32，不支持主机名、IPv6 或缩写地址。缺失文件的读取不创建目录或锁文件。

MCP 工具不能修改此文件，包含短文件名和硬链接等别名。在 **设置** > **安全与审批** > **在线目标 IPv4 白名单** 添加 IPv4 地址或 CIDR 子网，选择条目后可移除，再选择 **保存在线目标** 使整个列表生效。保存空列表会拒绝全部在线目标；未配置、无效和空列表会分别提示。**重新加载列表** 放弃未保存的编辑并读取磁盘。列表同时覆盖 Openness 和运行时 S7、Web API、OPC UA 通道；配置列表时 companion 的 `mode=run` 被拒绝，`catalog`/`help` 保留。人工保存使用原子替换并记录不含地址的审计事件。文件无效或不可读时显示具体文件状态，地址编辑区保持只读，须选择 **替换文件** 并人工确认后才能编辑。保存前按加载时的文件时间及摘要检查并发修改；文件有变化时拒绝保存并提示重新加载。文件格式及实现边界见[SEC-14](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/security.md#sec-14-在线目标只用显式地址)。

## 下载安全与审批状态

在 **设置** > **安全与审批** > **下载安全** 设置在线写入计划有效期（1–86400 秒，默认 900 秒），选择 **保存计划有效期** 生效。过期的在线写入返回 `PLAN_STALE`，须重新预览。下载前先编译并显式保存项目；真实目标还需 `confirmPhysicalTarget=true`。关闭普通审批后，执行 `CloseProject` 且 `discardChanges=true` 或向真实设备在线写入，仍须工作台人工确认。`ManagePlcDataBlockSnapshot` 的 `read`、`exportSnapshot` 及 `InvokeUnifiedOpenPipe` 的读取、浏览消息可直接执行。`createSnapshot`、已验证的 PLCSIM 下载和三个 PLCSIM 专用工具沿用普通审批开关。

九版的 `GetApprovalStatus` 无参数，无需连接 TIA，也不会等待 Openness 执行通道。它返回普通审批开关、等待秒数、在线计划有效期、始终确认规则与工具列表、本会话的 `pending[]` 和最近 16 个 `recent[]`，以及白名单的 `configured` / `valid` / `entries[]`。审批记录只含请求 ID、工具、风险、时间与决定，不含参数或项目路径。关闭普通审批后直接执行的写入不进入最近审批记录，不会挤出人工决定。最近记录是审批决定，不代表工具已执行完成；执行结果使用 `GetCallResult`。其他会话看不到这些审批记录。该工具不能批准、拒绝或修改设置，审批只由工作台中的人决定。

## 工作台外观与历史记录

在 **协作 → AI 调用** 中，“成功（信息有限）”表示工具已成功执行，返回数据的核查范围有限。
例如，`ListPortalProcessProjects` 能找到工程，但发现进程并不验证能否附着。“筛选 → 结果 → 成功”的列表和计数都包含信息有限的成功调用。选择“信息有限”可单独查看这类记录。
顶部的“异常”统计并筛选失败、部分完成和结果未知的调用。在“筛选 → 结果”中可单独查看其中一类。调用详情保留原始结果、完整性和警告。

工作台的浅色和深色主题使用不透明容器、分隔行和下划线选项卡。在 **设置** > **外观** 中选择语言和自动、浅色或深色主题，立即生效。旧版低效果偏好仍可读取；当前外观不使用阴影或模糊。

AI 调用、审批、审计和活动列表使用回收虚拟化。位于顶部时，跟随调用保持最新记录可见；向下滚动时保留当前位置。暂停会冻结调用历史，新审批仍可处理。审计页每次显示最多 1,000 行，选择 **前 1,000 条** 向前翻页，选择 **最近 1,000 条** 返回最新记录。完整审计文件保留在磁盘。校验在后台检查完整哈希链并显示进度；定位断点会加载对应页面。

活动和服务输出分批更新，内存文本上限为 40 KB，记录和可见日志行上限为 1,000。复制只复制当前保留文本，磁盘日志不受影响。隐藏的调用和审计页暂停读取，打开后补齐记录；每个页面都可接收和处理审批。服务日志级别仍为 1。

## TIA 所在电脑上的导入暂存

`StageImportFiles` 接收客户端文本，写入包根旁的 `staging/<会话>/<批次>/`。宿主通过 `--bundle-root`、`TIA_MCP_BUNDLE_ROOT` 或程序布局定位包根。已有暂存目录必须可写；首次创建暂存目录时需要包根的创建权限。拒绝信息包含目标路径。审批前拒绝使用 `APPROVAL_PRECHECK_REFUSED`，`details.stage` 为 `approval-precheck`；`NATIVE_WARNING` 只用于原生诊断。暂存不使用 `%LOCALAPPDATA%`。审批请求显示位置、文件名、类型、字节数和 SHA-256，不显示文件正文。

先用 `dryRun: true` 预览，再用 `dryRun: false` 执行。文件名不能包含目录，扩展名必须符合类型；每个文件最多 4 MiB，每个会话最多 128 个文件、32 MiB。SCL、TYPE 源使用无 BOM 的 ASCII；S7DCL 使用无 BOM 的 UTF-8，支持中文块名，空白和换行只接受 ASCII 字符；SimaticML 使用 UTF-8，并以 Openness `Document` 为根。V20 文档导入需要配对的 `.s7dcl` 和 `.s7res`；V21 资源文件可选。每次调用新建批次，不覆盖已有文件。

批次清单记录归属，不保存文件正文。`ListStagedImportFiles` 返回跨会话最新的 200 个批次，包括绝对目录、路径、SHA-256、`currentSession`、`totalBatches`、`returnedBatches` 和 `truncated`；配额只统计当前会话。无法读取或已消失的会话、批次列为未知并附原因。批次记录 MCP 会话及宿主进程身份；其他仍存活或无法核对的会话所属批次不能清理。会话结束、超时或宿主退出后可以清理。缺少归属证据的旧清单可列出，但拒绝跨会话清理。

清单使用刷盘后的临时文件和原子替换，保留上一份有效副本。主清单损坏时标为 `manifest-invalid`，有效副本可提供文件证据。批次或会话身份与目录不符时，即使有副本也拒绝清理。清理独占打开每个文件，核对长度和 SHA-256 后才删除；修改、锁定、链接或未知文件保留在 `unknownEntries`，返回 `folderRetained: true` 和警告。删除前出错为 `IO_FAILED` / `not-started`；删除后出错为 `PARTIAL_FAILURE`，并返回本批次计数。

目录覆盖导入先用 `overwrite: true` 预览暂存目录，审阅每个新建或替换动作，再提交返回的 `expectedPlanHash`、完整 `importOrder` 和精确工程确认。首次导入前导出所有替换目标。失败后停止批次，按依赖顺序恢复已知替换；检查 `restored`、`remainingChanged`、每项恢复状态及 `recoveryDirectory`。结果未知时保留恢复证据，检查工程并建立新会话。恢复导出与暂存清理分开。所选版本的 SCL、TYPE/UDT 和程序目录流程见 `GetToolUsage`。

单个 XML 导入尝试导出恢复备份。不一致、受保护、恢复目录不可用或导出被拒绝、无效时，返回 `BACKUP_SKIPPED`、对象及原因和 `recoveryStatus: backup-skipped`，仍继续导入。批量覆盖在审批前要求恢复目录可写且所有替换目标可导出。只有 `overwrite: true` 的重名目标检查一致性和保护；无法读取属性标为 `replace-blocked: unknown-consistency`。先用 `CompilePlcSoftware` 编译新导入对象；被阻止的预览以 `replace-blocked` 点名对象并返回 `PRECONDITION_FAILED`。修复后重新预览取得计划哈希。已恢复的替换不计入 `imported`。更新器原位保留暂存，不放入 `.previous` 备份。

编译返回错误是已完成的失败：`ok: false`、`COMPILE_ERRORS`、outcome 为 `failed`、execution 为 `completed`。错误数取原生计数与观察到的错误消息数中的较大值；保留原生警告数、最多十条带对象路径的叶级错误，`data` 保留完整诊断。修复后再编译。工艺对象导出也在审批前拒绝不一致对象。
