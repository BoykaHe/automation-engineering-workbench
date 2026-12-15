# 真机测试

状态：现行 · 最后核对：2026-11-03，master `1dfe2067`

本文写在真实 TIA Portal 上验证本项目的方法：VM 回归、两套原生测试脚本、原生调用诊断和工具示例库的维护。

## 证据边界

- 构建、离线套件、契约基线和织入校验只证明接口形状，不证明原生行为；没有真机记录的项写 **NOT RUN**，行为族按 [ADR 0002](../standards/decisions/0002-native-behavior-by-family-acceptance.md) 处理。
- 只用一次性测试项目或副本；通用做法见通用规范[实机验证清单](https://github.com/asckye/engineering-standards/blob/v2.0/general/26-checklists.md#checklist-real)。
- 结果先记在[开发进度](../plan/progress.md#真机结果)的“真机结果”，复核后写入[真机台账](../reference/real-machine-ledger.md)。
- 实现代理、GitHub CI 和本地检查只运行脚本的 `--self-test`，从不运行 live 分支。

## VM 回归

依据 [ADR 0020](../standards/decisions/0020-prereleases-tested-by-users.md)：每个预发布和每批修复都在 VM 上按[预发布真机验证清单](../guides/beta-tester-checklist.md)回归。VM 地址、TIA 进程号和项目名从当前环境确认，不写进文档。

1. 在 VM 上解压待测包，先测 V21，再测其他已安装的版本。导出和临时文件写到 `GetSessionState` 返回的 `data.outputRoot` 下的 `<run>`（默认 `<包根>/exports/<run>`），不放桌面；MCP 写到输出根之外须工作台审批。
2. 审批开关由维护者决定（逐条批准或由维护者关闭）；端点令牌不打印、不复制。
3. 逐个工具测试：先用 `FindTools` 或 `GetToolUsage` 取参数；写操作先预览，再只对自己建的测试对象执行；没有测试 PLC 时，在线和下载类只预览。驱动、Safety、在线等高风险族放在最后，只读或预览。
4. 每项记为通过、缺陷、按设计拒绝（写明缺少的前提）或未测；照工具自己的示例调用仍失败时，算示例的缺陷。返回 `OUTCOME_UNKNOWN` 时记录请求编号并核对受影响目标，禁止自动重放。确认 `GetSessionState` 的未确认清单仍包含该调用，再验证后续独立读取和写入按正常检查执行，保存返回 `UNSETTLED_CALLS`。同一审阅哈希和参数的 apply 应在派发前被拒绝。真正的 worker 故障按其 `worker-faulted` 提示恢复，重启或重新绑定后仍核对未确认清单。
5. 说明、分片结果、汇总和复测计划写在主检出的 `bin-build/vm-test/<runId>/`（不入库），每个目录只记录一个版本；格式见下节。结论登记进开发进度的“真机结果”，修复合并后在 VM 上复测对应项，并按实测更新示例（见“工具示例库”）。

### 评分使用的运行记录

每次运行必须保存 `run.json`，示例：

```json
{"release":"21","package":"4.0.0-beta.3","commit":"1dfe2067","date":"2026-11-02"}
```

同目录保存 `results.jsonl`；没有该文件时，评分依次读取按文件名排序的 `slice-*.md`、`lead-probe-results.md`、`lead-tools.md`。缺少或无法解析 `run.json` 的目录会列为忽略，当前运行按 `date` 选择，不按目录名推断。原始信封可能含用户工程数据，整个目录保持 Git 忽略，不复制到测试夹具或发布包。

JSONL 每行的 `tool` 为直接工具名；包装调用使用 `CallTool` 加 `arguments.name`，或 `CallTool:<工具名>`。执行状态为 `passed`、`failed`、`refused-as-designed`，其他状态不算执行。工具同时有通过和失败记录时，以最后执行记录是否通过区分通过或不确定；只有失败为缺陷，只有通过为通过，其余执行记录为按设计拒绝。目录中的本版本契约清单外名称不计入覆盖率。

错误质量统计另含 `(recovery)` 失败记录；`nativeMessage` 统计字段是否存在，值可以为空。历史记录中被截断的 `envelope` 只读取其保留下来的完整 JSON 标记，并将该维度标为 `partial`，不补写或猜测省略内容。

表格第一列为工具名（可有多个），第二列以 `PASS`、`BUG`、`EXPECTED-REFUSAL`、`EXPECTED REFUSAL`、`INCONCLUSIVE`、`NOT RUN`、`DEFERRED` 或 `SKIP` 开头；`LEAD` 等其他值不计。目录、示例、缺陷汇总、会话重置、副作用、通用问题、未测和计数章节不计入工具结果。执行结果优先于未执行，后面的记录优先；曾有缺陷的工具仍记缺陷。工具覆盖采用最新运行，错误质量独立采用该版本最新的 `results.jsonl`；只有所有有效运行都没有 JSONL 时，错误质量才为 `not measured`。可选的 `verified-examples-v<版本>.json` 按 `tools` 对象的成员数报告，文件缺失不新增缺失指标。运行 [质量评分](validation.md#质量评分) 不连接 VM 或 TIA。

## 候选包的 20 项人工验收

V21 和 V20 各 20 项均待正式签核。已完成的分段实测及阻断原因见[开发进度](../plan/progress.md#真机结果)。维护者核准后，先测 V21，再用同一 ZIP 测 V20。每版使用独立环境、不同运行编号和独立证据目录。[核验器](../../eng/scripts/checks/Test-RealTasks.py)只读本机文件，没有 live 模式。启动 VM、审批写入、创建或操作仿真实例均须另行取得授权。原生生命周期脚本只覆盖隔离会话。旧 campaign 的 918 步有大量 `expect:any` 且版本不全，都不能替代本清单。

在仓库根执行，路径变量指向本机的验收目录、正式 `candidate.json`、ZIP 和现场核实的完整 TIA 版本字符串。

```powershell
python -B eng/scripts/checks/Test-RealTasks.py --list
python -B eng/scripts/checks/Test-RealTasks.py --history
python -B eng/scripts/checks/Test-RealTasks.py --self-test
python -B eng/scripts/checks/Test-RealTasks.py --verify $root --candidate $candidate --zip $zip --tia21 $tia21 --tia20 $tia20
```

每版按 `--list` 顺序操作。无前缀表示读取，`+` 表示预览再执行，`!` 表示无预览的实际操作，`-` 仅用于 RT-U02 的预期拒绝。**每项最后再读一次 `GetSessionState`**，下表省略这一列。开始前对照当版 `tools/list`、`GetToolUsage` 和[工具示例库](../../content/reference/tool-examples)确认输入，不照抄本地化名称、样例目录、旧 PID 或订货号。参数探查和附加对照另存，不插入主序列。所需的精确对象、支持选件、语言、空目录、授权或回读缺失时，记阻断原因，不补造证据；后续依赖项保持 NOT RUN。

### 现场判据和记录

- 只在本次专用、无人使用的隔离环境操作，保留每笔工作台审批。预览显式 `dryRun:true`，有确认参数时置 false。核对目标、计划和原始输入后才允许人工执行，显式 `dryRun:false`，按契约给 `confirm`、`confirmInstanceChange`、`confirmWrite` 或 `confirmRun`。执行参数与预览相同，仅补对应确认和身份字段。支持 `expectedProjectFile` 的执行传当前会话 `data.projectFile`，新建取预览 `data.projectFile`。支持 `expectedPlanHash` 时复制本次预览 `data.planHash`，单个 PLC 块和变量表 XML 导入取 `data.evidence.planHash`；批量导出用 `expectedInventoryHash=data.inventoryHash`。过期、输入变化、审批未通过都不能沿用。
- 每笔保留真实 V4 回复和实际参数。核对 `meta.releaseKey/tool/requestId/timestamp`、版本、执行对象和顺序，按 `paging.nextOffset` 读完分页，不能从中间开始。其它读取用小工程保证单页。成功要求 `ok=true`、`meta.outcome=succeeded`。读取及成功预览为 `read-only`，实际操作为 `completed`，有 `data.executed` 时核对预览为 false、执行为 true。审批通过、`not-started`、无错误文本、只有预览、部分执行、未读分页都不能证明成功。所有编译核对 `state=Success`、`errorCount=0`，检查嵌套错误、截断、目标和 TIA 存活。
- 只对源码明确限定范围的观察接受 `meta.completeness=partial`。对以下观察的每个 partial 回复，在核对证据后为该行另记 `observationReviewed=true`，包括分页中的自检。人工逐项签核自检的结构和全量名册、进程列表的 PID 与工程路径、就绪查询的进程身份、会话的绑定与未结项、HMI 表名与变量名、IO 报表四份文件与地址、VCI 工作区名称与逐对象状态。IO 生成文件的 `execution` 为 `completed`。观察信息不能证明现场权限、软件行为或所有属性完整。缺少这些字段、真正的 `outcome=partial` 或明细失败均阻断，不按通过计。全部 20 项任务的预览、执行和读取回复中，`data` 任一层出现 `truncated=true`，或 `dataComplete` 不为 `true`，核验器都按未通过处理，人工签核不能豁免；分页读取逐页核对，只有存在下一页时才允许该页自身的 `data.meta.truncated=true`。
- 遇 `OUTCOME_UNKNOWN` 立即停止并保留请求号、审计和现场，核对 `GetSessionState` 的 `data.sessionState.unsettled`、`GetCallResult` 的迟到结果及目标实际状态。未结、绑定改变或 TIA 退出均不得继续。禁止重放、整批补跑、自动确认或清除记录。按设计拒绝单列，只有 RT-U02 规定的负例可作为该步骤证据。
- 核验根放在未跟踪的 `bin-build` 下。每版一个 `V21/` 或 `V20/`，下含 `run.json`、`calls.jsonl` 和 20 份 `RT-编号.md`。ZIP 与同名 `.sha256` 放在一起，核验器读取候选的 `version/commit/zip/zipSize/zipSha256`，重算 ZIP 字节摘要。每版 `run.json` 记录 `release`（字符串）、`package`（候选版本）、40 位 `commit`、`zipSha256`、`date`、`tiaVersion`（与独立核实的 21.0 或 20.0 完整点分版本一致，21.1 不代用）、`runId`（仅字母数字、下划线和连字符）、`isolated`（现场确认后才填 true）、`reviews`。另记 Update、系统、语言和仿真版本。
- `calls.jsonl` 每次请求一行。字段为 `task`（如 `RT-S01`）、`arguments`（对象）及 `reply`（原 JSON-RPC 回复、CallToolResult 或完整 V4 信封）。每个 WRITE、ONLINE-WRITE、暂存及清理执行另记 `approval`，仅在工作台审批记录核对一致后写 `approved`。不把预览回复编辑成执行回复。回复过长而返回 `data.continuation` 时，紧接其后按顺序逐行记录每次 `GetExportContent` 请求，`task` 相同、中间不插入其他调用；核验器按同一 export、连续偏移、总长度和 SHA-256 拼接，缺页、乱序或混入其他 export 均阻断。原始文件只保留在本机，不收录凭据、不入 Git、不随包交付。分享前移除路径、账户、地址、客户数据和无关进程。
- 人工核对单如 `V21/RT-S01.md` 须含对应编号（如 `RT-S01`）、候选 ZIP 摘要、首个请求号、每步预期和实测值、所有审批与文件/界面见证、失败原因及复核者。每项在 `reviews` 按 `RT-S01` 这样的键记录对象，全部核实后才标 `status=verified` 和对应核对单原始字节的 `sha256`。仿真两项另记维护者批准 `maintainerApproved=true` 和经核实的 `targetKind=plcsim`。核验器检查身份、顺序、关键字段和核对单绑定，不证明人工陈述真实性。缺证或错误退出非零；全部离线核验通过仍须复核原始结果，不自动登记台账。

### 固定顺序

表中工具均按列出顺序调用，写入按上面的预览和审批规则进行。导入源、目录与文件名在调用前核对。除工具管理的暂存和 IO 报告目录外，所有新文件都放在 `GetSessionState.data.outputRoot` 下以 `runId` 命名的空目录及其子目录。

| 编号 | 前提、调用顺序和输入 | 必须保留的验证 |
|---|---|---|
| RT-S01 | 全新 MCP 会话。依次 `GetEnvironmentDiagnostics`（`fix=false`）、`RunCapabilitySelfTest`（连接、工程树、进程探查选项均 false）、`ListPortalProcessProjects`。 | `ready`、`checks.passed` 为真，分页名册与当版契约一致，无已有进程或绑定，核实组和 AllowList。就绪查询放在 S03 有明确 PID 时。 |
| RT-S02 | 再确认专用隔离环境。首次连接用 `ConnectIsolatedPortal`，`GetSessionState` 确认无工程，`CreateProject` 给已存在的 `directoryPath` 和新 `projectName`，再 `GetSessionState`、`SaveProject`。禁止借 `BuildProjectScaffold` 建隔离，WorkerProjectScaffold 可能附加现有进程。 | `sessionState.binding.identity` 的 PID、进程启动时间、TIA 主版本、工程路径和 generation 与本次一致，所有权为本会话；另核 `workerGeneration`。创建的 .ap21 或 .ap20 在专用目录，保存实际执行。 |
| RT-H01 | 每台设备前独立 `SearchHardwareCatalog`。先 `CreateHardwareDevice` 建带已知板载 IO 的标准 PLC，`preferredMlfb` 和 `preferredVersion` 来自同一条目。分别为 Classic 和 Unified 用 `CreateHardwareCatalogDevice`，`keyword` 取各自完整 `typeIdentifier`。最后 `GetProjectTree`。 | 每台执行均只创建一次，`created-verified`，设备名各不相同，树上取准确软件路径。无适配设备或未确认目录键即阻断。另查同名预览拒绝和会话存活，不重复执行。 |
| RT-H02 | 从树中选真实设备项，`EnsureSubnet` 给 `anchorDeviceItemPath`、PROFINET 和新名，`AttachDeviceNodeToSubnet` 给同名、实际 `deviceItemPath` 和从 0 开始的 interfaceIndex，`GetDeviceItemNetworkInfo` 读取同一项。 | 核对 candidateNodes 中同一索引、selectedNodeBefore 和 readback 中的 connectedSubnet。属性为启发式筛选，另从 TIA 核对该接口连接的子网。V20 旧失败专门对照路径、接口和返回值，空属性或界面不符阻断。 |
| RT-P01 | `ListPlcTagTables` 后在根组 `CreatePlcTagTable`，用 H01 的 PLC 名和本次表名 `CreatePlcTag`（空闲 Bool %M100.0）和 `CreatePlcUserConstant`（Int，值字符串 5），再 `ListPlcTags`、`ListPlcUserConstants`、`SaveProject`。 | 逐项对照 name、dataType、value，检查保存和审批。 |
| RT-H03 | `GetDeviceAddressing` 指定同一 CPU 的 `devicePath`、`itemPath` 数组。用已确认的实际地址两次 `CreatePlcTag`，在 P01 表中分别建 %I、%Q Bool，`ListPlcTags` 后同一控制器 `AnalyzePlcIoList`。 | 分别核对 ownerNotRead、ownerUnsupported 和 slotNotRead。上级槽位信息不可当作子项读值。地址回复须为 `dataComplete=true`。TIA 明确声明不支持的属性（同时列在 `ownerNotRead` 和 `ownerUnsupported`，或 `attributes.failures[].unsupported=true`）不算缺项（维护者 2026-12-15 批准）；其他未读属性、无 IO、`notRead` 非空、截断或未对齐均记录原因并阻断。核对新目录的 io-list.xlsx、address-conflicts.csv、tags-without-hardware.csv、hardware-without-tags.csv 和对应信号。 |
| RT-P02 | `StageImportFiles` 传示例库 [FC_Add.scl](../../content/reference/tool-examples/languages/FC_Add.scl) 的文件名、完整原文及 kind=scl，`ImportPlcExternalSource` 指向暂存执行的 files[0].path 和根组，`GenerateBlocksFromExternalSource` 用返回的 sourceName。按 batchId `CleanupStagedImportFiles`，`GetPlcBlockInfo`、`CompilePlcDiagnostics`。 | 文件归本次所有，暂存与导入 SHA-256 相同，生成 FC_Add，清理确实完成，回读同一块并编译。出现未知结果先对账，不能抢先清理。 |
| RT-P03 | 已有 Main。空目录 `ExportPlcBlock`，`ImportPlcBlock` 用 outputFile、根组和 overwrite=true，计划哈希取 evidence。再 `GetPlcBlockInfo`、`CompilePlcSoftware`。 | 核原文件、`affectedNames` 中的 Main、回读和编译。另验 overwrite=false 的冲突预览在原生写入前拒绝。 |
| RT-P04 | `GetProjectTree`、`CompilePlcSoftware`、`ListPlcTagTables`，`ExportPlcTagTable` 选实际 P01 表，`ExportPlcBlocks` 选根组和新空目录。 | 批量库存完整，逐项子信封成功，outputFile 逐一存在且唯一，已有文件不得覆盖。 |
| RT-P05 | `ExportPlcTagTable` 到新 XML。两轮 `ConvertEngineeringTable` 分别用 plcTagTable、xlsx 和 toTable、fromTable。中间人工仅改一条注释，回转使用原 templatePath。新 XML 交 `ImportPlcTagTable` 覆盖原表，再 `ListPlcTags`、`ExportPlcTagTable` 到另一文件、`CompilePlcSoftware`。 | changes 中 updated=1、added=0，unchanged 与原表相符。比较前后 XML 的注释和未改声明，列表只能证明声明读回。 |
| RT-C01 | 确认证实支持的 Classic 面板和实际分辨率。按相同宽高及新名称 `BuildClassicHmiScreen`，人工将返回的 data.xml 原文按 XML 声明编码保存到新文件，`ImportHmiScreen` 指向该文件、Classic 软件和根目录，`ListHmiScreens`、`CompileHmiDiagnostics`。 | 核对 XML 与落盘文件、屏幕名、分辨率及编译。首次导入前确认启动画面配置。导入不会设置启动画面。若缺失，保留编译失败记录，按 S04 保存关闭后由维护者在 TIA 的运行系统设置中选定启动画面、保存并关闭。另开隔离会话复测，单独记录结果。尺寸不符或不明立即停，V21 有退出风险。 |
| RT-U01 | 在只启用 en-US 的 Unified 项目中 `ListHmiTagTables`。按 PLC 软件名、P01 变量和实际表路径依次 `EnsureUnifiedHmiConnection`、`EnsureUnifiedHmiTag`、`ListHmiTags`。用根下新屏 `EnsureUnifiedHmiScreen`，`EnsureUnifiedHmiScreenItem` 只建 Button，不带 text。按 Screens、ScreenItems 两段 objectPath 以 `SetUnifiedMultilingualProperty` 写 Text、culture=en-US、rawText，再 `GetUnifiedHmiTexts`。用 `EnsureUnifiedHmiButtonAction` 配 Down、set-bit、该 HMI 标签，保持 syntaxCheck=false。最后 `GetUnifiedHmiButtonEvent`、`CompileHmiDiagnostics`。 | `data.evidence.bindingStatus=SymbolicVerified`，核对标签、按钮文字、事件脚本及编译，记录 TIA 存活。 |
| RT-U02 | 同屏 `ApplyUnifiedHmiScreenDesign`，顶层 strict=true，design.items 中新建一个 Text，逐项给 culture=en-US 和文本。用 `GetUnifiedHmiTexts` 回读。再次预览并人工验证同项改为停用的 zh-CN 和不同文本。拒绝后同样回读，再 `CompileHmiDiagnostics`。 | 仅 en-US，停用语言应在任何写入前被拒绝（NOT_FOUND，须核对是语言原因），屏幕及回读均未改变。此项不覆盖 #28 的默认语言和非严格部分成功路径。RT-U03 导航属 4.6 HMI-NAV-1，未覆盖，不导入原始事件 XML。 |
| RT-A01 | `GetProjectInfo`、`GetProjectTree`，`RunReadOnlyToolBatch` 依次放 `ListPlcBlocks`、`ListPlcTagTables`、`ListHmiScreens`，前两者指向同一 PLC，后者取 Classic 路径。 | 工程和树一致，三个子信封按序、结果非空且无待取页面。 |
| RT-V01 | 预置只含本次练习内容、有初始 HEAD 且无远程的本地 Git 仓库。先 `CompilePlcSoftware`、`ExportPlcBlocks` 到仓库内新目录，stripVolatile=true。用 `ManagePlcGitRepository` 依次做 status、diff、commit、status，读操作也显式 dryRun=false，各次 files 都列本次全部导出的相对路径，提交须有 message。 | 逐文件核对 volatileNormalized，diff 不显示未跟踪文件，须另核首次 status 和文件内容。核实新提交仅含所选文件、分支未变、末次干净，不推送。 |
| RT-V02 | `CreateVersionControlWorkspace` 指定新目录和新 workspaceName。显式同名 `ConnectProjectToWorkspace`、`SynchronizeVersionControlWorkspace`（direction=ProjectToWorkspace）、`GetVersionControlStatus`，最后 `ListVersionControlWorkspaces`。同步及状态均显式 changedOnly=false。 | 非空、逐对象 compareState=Equal，核对实际目录与映射数。按 formatEvidence 的 node 核对遍历序号，item 从 1 开始指向结果行，0 表示无对应行。V20 和 V21 的结构节点记录 query=not-queried、outcome=children 时，核对其下的实际对象。已有整体映射只核对一次。V20 的 PLC 块、类型和变量表使用 XML 时，逐一核对文件与工程侧映射。只有文件不能证明已建立映射。formatEvidenceTruncated 为真或查询失败时不得认定完整。未映射、未验证、WorkspaceFileMissing 或不支持均阻断。核对器另按 `data.evidence` 阻断：状态行 verified=false、unverifiedEqual 大于 0 或 dataComplete=false，unmappedFiles 非空或为 null，任一层 truncated、formatEvidenceTruncated 或 notAttempted；连接的 failed、unsupported、unconfirmed 或 mappedAfterFailure 大于 0，同步的 failed、notVerified、unverifiedEqual、skippedUnknown 或 unconfirmed 大于 0，两者带 writtenFilesAfterFailure；工作区名称或目录与新建的不同，预览与执行计数不符，最终映射数与连接遍历不符。V20/V21 每次都返回的字段（含连接的 formatEvidence 和 formatEvidenceTruncated）缺失时阻断；只在非零时返回的 filesWritten、writtenFilesAfterFailure、notAttempted 和 skippedDisconnected 缺失按无计。`observationReviewed` 不抵消这些矛盾。 |
| RT-M01 | 仅维护者另行批准的隔离 PLCSIM Advanced。预先核实标准 CPU、仿真支持、保护状态、专用虚拟网卡和合成测试 DB，禁止物理链路。`ListPlcSimAdvancedInstances`（includeState=true）确认无实例，两轮 `ManagePlcSimAdvancedInstance` 以 TCPIP 注册并上电，再列唯一实例。依次 `ListTransferRoutes`、`CompilePlcSoftware`、`SaveProject`、`CheckDownloadReadiness`。仅在同一实例的 controllerIP、显式 PLCSIM Virtual Ethernet Adapter、无子网重叠且目标判定为 plcsim 时审阅 `DownloadPlc`。仅经批准的仿真才能继续 `ConnectOnlinePlc`、`GetOnlineState`、`CompareSoftwareToOnline`、`DisconnectOnlinePlc`、`GetOnlineState`。 | 未知、physical、证据不全、要求物理确认一律停止，不传 true 绕过 confirmPhysicalTarget。保持 trustDeviceCertificate=false。核对下载 Success 或经复核的 Warning、零错误、同 IP 和接口，在线比较无差异无截断，断开后 Offline。 |
| RT-M02 | 仅维护者另批，`ListPlcSimAdvancedInstances` 确认同一实例、IP 且 Run。`GetPlcSimAdvancedTags` 先列名称，再按精确名读初始为 false 的合成输入。核准后 `WritePlcSimAdvancedTags`，再读回。`RunPlcSimAdvancedTestScenario` 只用此实例的 default 场景，依次核对同输入布尔写入、等待 300 ms、关联输出布尔断言和已知整数 255 的 `16#FF` 断言。 | 鉴别类型并逐项查错误，读回 true，4 步执行、2 个断言通过、0 失败。无确定仿真夹具不做。仿真收尾由维护者另外核对，本脚本不更改运行状态。 |
| RT-S04 | `GetSessionState` 复核 S02 所有权、PID、启动时间和 generation，`SaveProject`、`CloseProject`（discardChanges=false）、`GetSessionState`、`DisconnectPortal`、`ListPortalProcessProjects`。 | 保存实际执行，关闭预览 isModified=false；关闭后无工程，断开后无绑定、无孤儿进程。保留工程；失败或阻断时另按会话移交规则人工安全收尾。 |
| RT-S03 | S04 后新会话，只在 GUI 手动打开专用目录下的同版工程副本。`ListPortalProcessProjects` 唯一目标行、`GetPortalConnectionReadiness`、`ConnectPortal` 用同一 PID，`AttachOpenProject` 用该行的 projectPath 和文件名去扩展名，`GetProjectTree`。 | 核对 OS 启动时间、PID、绑定 generation、软件路径和副本身份。只借用，禁止接管、写入或代关。手动核对界面退出和现场交还。 |

### 历史失败复核

`--history` 从 [登记记录](../../manifest/real-machine-status.json)、[版本注册表](../../manifest/version-tools.json)和[工具分类](../../manifest/tools-list.json)重建清单。与 [RealMachineStatusGenerator](../../eng/release/Generators/RealMachineStatusGenerator.cs) 相同，按候选在全库首次出现的日期降序、提交号升序，取该版本当前仍注册工具最近一次已执行的候选。登记记录已取同候选最差结果，未测、跳过和阻断不覆盖执行。输出的 earlierPass 表示更早曾成功，不是后续复测通过。

本次核对有历史失败的 808 个工具与版本组合中，最新执行为通过的 268 项、按设计拒绝的 278 项，均不能证明原复现输入已修复。余下 144 个工具共 262 项，50 项在该次失败以前通过过，255 项的执行候选早于该版本最新记录。全部待同版复核，不能写成当前候选失败数。按类别为 HMI 87、工程 53、硬件 36、PLC 32、会话 30、运行时 15、PLC 在线 9。

1. 先对账 4 项 OUTCOME_UNKNOWN。V20 GenerateSivarc、V21 ManageUnifiedOpcUaAlarmType、V21 DownloadPlc、V21 GetCallResult 均调取原请求与审计，确认是否有迟到结果和目标变化。缺证就保留未知；禁止自动重放。
2. 优先 3 项 HIGH（前两项未知写入及 V16 ConnectIsolatedPortal 隔离前提），再查 10 项 MEDIUM（V21 DownloadPlc、V19/V21 ExportDeviceAml、V17 ImportDeviceAml、V17 ImportHmiScreen、V17 至 V21 ManagePlcCertificate）。分别核下载目标、AML 文件与原生诊断、工程绑定、证书前提和授权。每项仅在对应版本与隔离夹具复核，不跨版本代证。
3. 249 项 LOW 逐类执行清单给出的复核动作。110 项未记错误码须补诊断。参数、对象路径和目标唯一性先对照当版契约；原生失败取调用前后诊断；能力拒绝先核选件、许可和有效入口，不据此撤注册。在线操作另立授权，文件、会话、UI 和工程写入仅在批准的练习环境。无授权或复现条件不全就记阻断。
4. 同版复测须把旧提交、错误和复现条件关联到新候选身份、同等输入、请求号、回读和结论，再由维护者区分已修复、按设计拒绝、仍失败或证据不足。本清单不从旧批量原始日志重新定性，也不替代[真机工具状态表](../reference/real-machine-status.md)。

## 生产 MCP 会话测试

`eng/scripts/checks/Test-NativeMcpSession.py` 经 FoundationHost 的生产 STDIO 入口（`--transport stdio --release-key <主版本>`）和每会话 worker 测试会话与项目生命周期，只支持 V20/V21。

```powershell
python eng/scripts/checks/Test-NativeMcpSession.py --exe '<包根>\runtime\v21\TiaMcp.FoundationHost.exe' --major 21 --output '<不存在的绝对目录>'
```

- 默认只显示计划，不启动进程、不建目录；在获准的测试环境加 `--run-live --confirm-new-portal` 才执行。写入时保持工作台打开逐条批准，或在 MCP 菜单关闭审批；客户端不绕过审批。
- 固定流程，不能改为附加用户项目：握手；`ConnectIsolatedPortal` 新建无界面 TIA；`CreateProject` 在本次目录建随机名项目；`GetSessionState` 核对 PID、启动时间、项目路径、版本和绑定代次；保存、关闭、重开后核对 PID 不变、代次已更新；关闭项目并断开。项目和日志保留。
- 每次调用先记录并刷盘，单次等待上限 195 秒，worker 期限见 [ADR 0008](../standards/decisions/0008-worker-timeouts-and-faults.md)。异常后不保存、不重试、不终止 TIA，只停止自己启动的 MCP；`nativeOutcomeUnknown` 需人工核对，超时不等于已回滚。
- 输出 `native-mcp-result.json`、`scenario.jsonl`、`host-stderr.log` 和 `diagnostics/`。
- 不覆盖 PLC/HMI 工具族的真实编辑、编译结果、HMI 变量依赖和原生崩溃根因。HMI 删除在另行获准的 Classic/Unified 测试项目中按“预览、删除、确认不存在、编译”验收。

## 独立原生生命周期测试

`tests/Openness/TiaMcp.Adapters.Native.Tests` 的 V20、V21 测试程序（x64/net48）直接调用 Openness，不经 MCP 分发；`eng/scripts/checks/Test-NativeLifecycle.py` 监督整个测试进程。

- 场景：只建自己的 `WithoutUserInterface` 实例和唯一 scratch 目录，没有 Attach、项目路径、PLC 地址或 PID 参数。每轮建项目，提交一个设备组事务、回滚另一个，保存、关闭、重开并核对持久化，共 7 项断言；只关闭本轮的 `Project`，只释放本轮的 `TiaPortal`。
- 判定：进程正常退出、版本与轮次和 7 项断言正确、各阶段 `BEFORE`/`RETURNED`/`THREW` 日志完全配对、清理完成，才报告 PASSED。失败保留 scratch 和证据；监督器只终止它启动的程序，超时后原生结果未知，TIA 可能仍在运行。
- EXE 的 `--preflight` 只读安装注册表和 DLL 身份，不证明许可、Openness 用户组或防火墙已配置。
- 获准执行时需要匹配版本的 TIA、许可、Openness 用户组和测试 EXE 的防火墙许可，先跑 1 轮；`--timeout-seconds` 是总期限：

```powershell
python eng/scripts/checks/Test-NativeLifecycle.py --runner artifacts/bin/TiaMcp.Adapters.Native.Tests.V21/release/TiaMcp.Adapters.Native.Tests.V21.exe --major 21 --run-live --confirm-new-portal --output '<不存在的绝对目录>' --iterations 1 --timeout-seconds 600
```

输出 `supervisor-result.json`、`runner-output.log`、`native/native-result.json` 和 `native/native-events.jsonl`；报告缺失本身就是失败证据。依据为项目保存的 Siemens 指南 [openness-testing](../../content/reference/siemens-openness/skills/openness-testing/SKILL.md)、[session-and-project](../../content/reference/siemens-openness/skills/session-and-project/SKILL.md)、[threading-and-concurrency](../../content/reference/siemens-openness/skills/threading-and-concurrency/SKILL.md)；指南面向 V21+，V20 另按本地 PublicAPI 编译核对。

## 会话移交核对（NO-LOCK Part 6）

NO-LOCK Part 6 的会话移交真机核对当前为 NOT RUN。客户端保留旧会话并重新初始化，10 分钟内连接相同 PID 应给出持有者信息，`takeOver=true` 或最后一次请求后满 10 分钟应完成交接。核对旧会话收到 `taken-over`，随后可显式连接回来。运行中调用、审批等待、已附着工作台和 worker 自启 TIA 都应保留占用。让 Disconnect 被 TIA 对话框阻塞，核对新连接返回 `in-progress`，回答对话框后可取回最终连接结果，并检查未确认编号与未保存工程状态。

- 让满足移交条件的持有者发生故障，确认宿主停止原 worker 后，新会话才取得租约。
- 在已被接管的旧会话调用 `DisconnectPortal`，确认它在本地结清并返回接管警告，新会话的绑定仍可用。

## worker 自动恢复核对（NO-LOCK Part 4）

NO-LOCK Part 4 的真机核对当前为 NOT RUN。获准连接测试环境后，在工程副本中逐项记录调用编号、worker 代次、TIA PID、项目路径和实际工程状态。

- 附着并绑定工程后使空闲 worker 退出。下一次读取应重绑同一 TIA 和项目，首次结果携带 `WORKER_RESTARTED`，工作台会话继续活动。检查 TIA 中未保存的更改仍存在。
- 写入失去回复时确认结果为未知，核对目标只发生一次变化。下一次独立读取应恢复连接。
- 关闭 TIA，再打开同一路径的工程。只有唯一匹配且没有其他 Openness 客户端附着时才自动选择新 PID。多个匹配或有其他客户端时核对候选 PID 和拒绝信息。
- 工程未打开或 TIA 暂时无响应时核对前提拒绝。恢复环境后下一次调用应继续尝试。
- 原生调用仍等待 TIA 对话框时，断开和重启应返回忙碌状态。自启 TIA 的存活 worker 应返回 `worker-owns-portal`。
- 恢复后旧预览与事务编号应被拒绝，导出句柄应继续可读。显式重启后导出句柄失效。核对 TIA 在失去 worker 后对原生事务的实际处理。

## V21 外部报告的风险复现

其他开源项目公开报告了以下 V21 原生行为，我们尚未复现，当前均为 NOT RUN。只在工程副本中复现，先保存；每项记为“已复现”或“未复现”，并附调用编号和 TIA 版本号。已复现的项交给修复任务加拒绝或警告，未复现的保留记录。

- 创建 Unified 报警指示器（`HmiAlarmIndicator`）是否使 TIA 崩溃。当前 V21 允许创建，只对 V19/V20 拒绝。
- 在事务内新建 Unified 画面后选中其中的对象是否崩溃；在事务外先建画面再在事务内加对象作为对照。
- 控件（widget）更新并重启后，已有实例是否丢失参数和绑定，重新绑定是否崩溃。
- `.s7dcl` 导入是否在不报错的情况下改错以下三类块：LAD/FBD 数组下标中的数组访问；与系统类型同名的工程 FB 或 UDT（如 `TON`、`CTU`、`R_TRIG`）；AT 覆盖。导入后读回源码逐项比较。
- 带文本接口（`S7_EditorMode := "[SCL,TextualInterface]"`）的块，自工程打开或上次写入后导出两次以上，再覆盖导入是否使 TIA 退出。
- Classic HMI 图形列表导出是否崩溃。
- 交叉引用是否返回“重新生成交叉引用信息”的占位节点而不是数据，以及我们是否把它报告为不完整。
- 工艺对象实例 DB 是否读不到接口和实际值。
- 调用进行中关闭 TIA：核对结果为未知、worker 自恢复，以及未确认清单（与“worker 自动恢复核对”一节合并记录）。

## 原生调用诊断

- 织入：`eng/native-call-weaver`（Mono.Cecil 0.11.6）在编译后给九版适配器 `TiaMcp.Adapter.<key>.dll` 的每个 Openness 调用点生成包装，并内嵌 `TiaMcp.NativeCallCoverage.json`（调用者、IL 位置、目标成员、调用点 ID）。缺少织入器时构建失败，没有关闭开关；`prepare` 对九版随包适配器逐版校验。`GetSessionState.journalHealth.nativeBoundaryCoverage` 报告 `build-instrumented` 或 `not-instrumented`。
- 覆盖直接调用（方法、构造器、属性、索引器、事件）、反射调用、集合接口与外部遍历，以及原生对象的 `ToString`/`Equals`/`GetHashCode`；未处理的函数指针、动态代码生成等新路径让构建失败。不改动或分发 PublicAPI，不注入 TIA；只能定位最后执行到哪个调用，看不到 TIA 内部，也不保证 TIA 不崩溃。
- 读取：`GetNativeInvocationLog`（`take: 100`），或在工作台“环境体检”页导出诊断包（脱敏日志、最近 24 小时匹配的 Windows 事件、进程和转储文件清单，不复制转储内容）。日志在 `data/logs/<发布键>/`，诊断在 `data/diagnostics/`；分享前检查隐私信息。

| 字段 | 含义 |
|---|---|
| `id` | 所属 MCP 请求的关联 ID |
| `nativeCallId`、`parentNativeCallId` | 本次边界调用及嵌套关系 |
| `phase` | `BEFORE`、`RETURNED` 或 `THREW` |
| `callSite`、`member`、`dispatch` | 调用点、成员和调用方式 |
| `objectType`、`objectId`、`objectPath`、`pathKind` | 对象类型、本进程内的弱引用身份、已观察到的访问链 |
| `binding` | 主版本、PID、启动时间、项目路径和绑定代次 |
| `threadId`、`apartment`、`mcpProcessId` | 线程、公寓模型和写记录的进程 |
| `exceptionType`、`hresult`、`exceptionChain` | 有界的异常类型链，不含消息 |

- 包装原样抛出异常，不重试、不换线程、不改参数。不记录密码、脚本正文、变量值、参数数组或返回内容，写日志不额外调用 Openness getter。`BEFORE` 写入后刷盘，日志 I/O 失败不阻止原操作，失败计数见 `journalHealth`。`merge-check` 另用假 API 夹具（`Test-NativeDiagnostics.py --fixture`）验证这些行为，以及进程中途退出时最后一条 `BEFORE` 已落盘。
- 按 `nativeCallId` 配对。缺终止记录时结合进程退出时间和 Windows 事件定位；日志轮转（约 10 MiB 加一个 `.previous`）或 I/O 故障也会造成缺失，不能单凭缺失认定某个 API 导致崩溃。依据：[crash-diagnosis 指南](../../content/reference/siemens-openness/skills/crash-diagnosis/SKILL.md)；worker 恢复见 [worker 指南](../guides/openness-worker-isolation.md)，进程租约见 [ADR 0011](../standards/decisions/0011-tia-process-lease-on-all-releases.md)。

## 工具示例库

经典 PLC 模式的源文件和元数据维护在 `content/reference/plc-patterns`，证据集中在
[`evidence.json`](../../content/reference/plc-patterns/evidence.json)。每个 SCL 变体必须覆盖全部九版与声明的每个 CPU 家族：
每格为 `verified`（外部源导入、块生成、软件编译零错误），或为附原生消息与 Siemens 官方网址的 `absent`；
至少一格必须实测通过。任一格为 `NOT RUN` 或 `failed` 时整个变体不提供。七个 LAD 候选变体单独以 V21 验证，
未注册 builder 不算指令缺失。负责人从 VM 记录填写 TIA 更新、CPU 订货号与固件、包或提交、日期、运行编号、
指令版本与导出哈希，再重新生成工具用法。离线无法核实的指令在 `pattern.json` 中标为 `unverified`，
网址仅保留官方文档入口；提供前必须换成确切手册页并核实名称、版本。模式的 PLC 运行行为仍为 NOT RUN。

LAD 候选覆盖启停、TON/TOF/TP、计数器、正反转、报警锁存、星三角与气缸超时。
每组 `lad/*.db.json` 和 `lad/*.rung.json` 分别作为全局 DB、LAD FC 构建器的输入对象，
显式指定 `outputReleaseKey="21"`；先构建并导入 DB，再构建并导入 FC，最后编译和导出。
示例按模式 ID 顺序为七组 DB/FC 分别分配 9101 至 9107，同一组 DB 和 FC 使用相同号码；
导入前检查目标工程，已占用的 FC 或 DB 号码必须替换为空闲号码。
FC 绑定一个固定名称的全局状态 DB，每扫描无条件调用一次 FC。
第二组独立控制需要复制 FC 和 DB，使用新的名称及块号，并同步修改 FC 中的全局 DB 引用。
Time 设置与已用时间存于状态 DB，因为 plc-foundation 的 LAD FC 接口不接受 Time。
三个定时器分别使用 OnTime、OffTime、PulseTime；布尔输出 OnDone、OffActive、PulseActive
和已用时间 OnElapsed、OffElapsed、PulseElapsed 与 SCL 同名。
离线测试构建全部输入并验证 V21 FlgNet 和 DB 接口 XSD，
不证明指令实例类型、版本或控制行为已经被 TIA 接受；14 个 V21 家族证据单元仍为 NOT RUN。

SCL 候选包含星三角、气缸超时、工位步序、Modbus RTU 与轴使能。Modbus 的 S7-1200（CM/CB 1241）和
S7-1500（CM PtP）分别验证：除指令名称与版本，还须核对 `PORT` 类型、`MB_DB` 多重实例链接、数据缓冲区
和寄存器地址约定，不能用一个家族的编译结果替代另一个。轴使能仅覆盖 S7-1500 的 `TO_SpeedAxis`，
不覆盖 S7-1200 运动类型或 G2；逐版记录技术版本和有无技术对象时的编译结果。全部证据保持 NOT RUN，
直至负责人完成对应的原生导入与编译记录。

工具参数、调用序列、结果解释和官方出处只在 `content/reference/tool-examples` 维护（`calls.json` 的 `plc-foundation`、`full-engine` 是按工具与 schema 选择的示例来源，九版对外 profile 均为 `plc-foundation`，另有 `sequences.json`、`metadata.json`、`languages/catalog.json` 及其源文件），由 `GetToolUsage` 按发布键返回；发现和错误中的内联示例、兼容入口读同一数据。规则见[设计规范](../standards/design.md)第 6.6 节。

| `GetToolUsage` 参数 | 返回 |
|---|---|
| 无参数 | 工具、语言、示例和参考文档的索引 |
| `toolName`、`operation` | 该版的 schema、参数来源、返回约定和调用示例 |
| `language`、`exampleId` | 编程示例；`exampleId: "sequence/<主题>"` 或 `exampleKind: "sequence"` 取调用序列 |
| `query`、`documentId`、`offset`、`limit` | 检索并分页读取官方原文 |

修改示例：

1. 用所选发布键的真实 schema；项目、PLC、组和路径放在绑定与参数来源中，路径指运行 TIA/MCP 的机器。
2. 按工具契约把导入、生成、编译和保存分为独立的序列步骤；导入或编译成功不代表已保存。
3. 如实区分完整源、片段和导出模块编辑，同步更新结果解释、版本与编码约束和官方出处；不为单个 API 问题或语言另写指南。
4. 依次运行 `generate-catalogs`、`generate-tool-usage`（生成 `src/Core/Logic/ModelContextProtocol/ToolUsageData.json`，`-Check` 检查漂移），再构建并执行九版检索和功能检查。检查逐版取回每个工具和操作，核对 schema、参数来源、源文页面和哈希，并执行可离线运行的调用示例；结果由 `audit-tool-usage` 写入[覆盖记录](../../manifest/tool-usage-coverage.json)，其中原生导入和编译为 NOT RUN；该文件是历史快照，`prepare` 和 `merge-check` 不读取它。
5. VM 回归后按实测修正参数，核对结果记入真机台账，`validation` 按 `Real-machine evidence: <实测 TIA 版本> only (<候选版本>, <YYYY-MM-DD>): <实际执行的 read、preview 或 apply 及结果>. Other releases: input schema checked offline; native execution NOT RUN.` 标明实测版本（仅注册于 V21 的工具写 `V21 (registered on V21 only; ...)`，仅预览写 `apply NOT RUN`，没有实机执行的行保留 `NOT RUN` 并说明原因，不写实机证据前缀），不包含请求 ID。

官方语料只作参考文本，不编译、不执行；不分发 Siemens SDK 二进制和示例项目归档：

| 来源 | 固定提交 | 许可 | 范围 |
|---|---|---|---|
| [Siemens TIA Portal AI extensions](https://github.com/siemens/tia-portal-ai-extensions) | `6aa36504d76ddb9f92e3e52c1f7ff0cc571c4d48` | MIT，© Siemens AG，[许可证](../../content/reference/siemens-openness/LICENSE) | 32 组指南（36 个 Markdown 文件），在 `content/reference/siemens-openness` |
| [Siemens TIA Portal Openness Code Snippets](https://github.com/siemens/tia-portal-openness-code-snippets) | `4a8cc79d0666633e524e52f3335d99ff993f8830` | 源码按许可证第 2 节为 MIT，完整[许可证](../licenses/SiemensCodeSnippets-LICENSE.md)保留 | 41 个 C# 文件、8 个项目文件、README、许可证和 2 个构建文件，在 `content/reference/siemens-code-snippets` |

Code Snippets 的夹具选 V21 而 README 写 V20，两者都不证明旧版本兼容。语料不是 Siemens 发布过的全部示例；示例模板覆盖已注册的工具，不等于每个调用都针对具体目标完成或经过真机核对。动态属性必须先读取对象的自描述，示例不能让编造的属性名生效。
