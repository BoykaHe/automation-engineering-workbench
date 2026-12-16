# Change Log

格式遵循 [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)：最新版本在前，日期为 ISO 8601；当前版本说明在 `docs/releases/`，历史正文保留在 Git 历史与 GitHub Releases，交付包在 [Releases](https://github.com/asckye/automation-engineering-workbench/releases)。版本号从 2.8.0 起按[语义化版本](https://semver.org/lang/zh-CN/)：**MAJOR** = 工具名 / 参数 / 返回形状的不兼容改动或删除工具；**MINOR** = 新工具、新参数、新功能、内部重构；**PATCH** = 修缺陷、改文案 / 文档、只动交付脚本。2.7.x 及之前每版都可能新增工具，未按此规则。预发布版本为 X.Y.Z-beta.N 或 X.Y.Z-rc.N，条目写作 `## [4.0.0-beta.1] - YYYY-MM-DD`，与正式版本相同，在发布命令前写入；`## [Unreleased]` 不被视为版本条目。

## [Unreleased]

### Added

- `ConvertEngineeringTable` has the kind `hmiDiscreteAlarms` for WinCC Unified on V19, V20, V21 and V21.1. `toTable` lists every Bool of the exported global DBs and PLC tag tables with its PLC comment; nothing is marked as an alarm. You mark the alarms and enter the HMI tag and the alarm class, and `fromTable` returns the create calls for `PreviewToolBatch`, at most 50 for each page. It refuses a table with a faulty row, partly sorted rows, swapped PLC comments or a changed export and names the row. If signals had to be left out, the result is partial. Tag bindings, alarm classes and existing alarm names are not checked. Classic WinCC is refused: it has no Openness API for HMI alarms on any release. Not yet tested on a real TIA Portal.
- `ConvertEngineeringTable` 新增 `hmiDiscreteAlarms`，用于 V19、V20、V21 和 V21.1 的 WinCC Unified。`toTable` 列出导出的全局 DB 和 PLC 变量表中的每个 Bool 及其 PLC 注释，不预先标记任何报警。由你标记报警并填写 HMI 变量和报警类别，`fromTable` 再返回供 `PreviewToolBatch` 使用的创建调用，每页最多 50 个。某行有误、只排序了部分列、两行或多行互换了 PLC 注释或导出已改变时，拒绝整张表并指出行号。有信号未能列出时，结果标为不完整。变量绑定、报警类别和已有报警名称不做检查。经典 WinCC 会被拒绝：所有版本都没有用于 HMI 报警的 Openness 接口。尚未在真实 TIA Portal 上测试。
### Changed

- In drawn ladder networks, each pin row of a block call is only as high as its own longest operand needs, at most the former distance that applied to the whole box, and an operand of several lines is centred on its pin. One long operand no longer spreads all pins of the box. The Project page, the **Libraries** page and the HTML atlas use the same drawing ([#39](https://github.com/asckye/automation-engineering-workbench/issues/39)).
- 梯形图中，块调用的每一行引脚只按本行最长的实参计算高度，不超过原来整个方框共用的间距；多行实参以引脚为中心对齐；一个较长的实参不再拉开整个方框的引脚。项目页、**组件库** 页和 HTML 图册使用同一画法（[#39](https://github.com/asckye/automation-engineering-workbench/issues/39)）。

### Fixed

- In drawn ladder networks, wires of different signals could lie on top of each other, for example contacts at two inputs of the same call, and looked connected. Each signal now has its own vertical line, and a wire no longer runs through an instruction or a text; such networks are drawn wider. Instructions no longer lie on top of each other in networks with feedback. If a network cannot be drawn this way, a note says that its lines may overlap.
- 梯形图中，不同信号的连线可能重叠（例如接到同一个块两个输入的触点），看起来像短接。现在每个信号有自己的竖线，连线也不再穿过指令或文字；这类网络会画得更宽。带反馈的网络中，指令不再互相重叠。无法这样绘制的网络会注明连线可能重叠。
- The Workbench could stop with an error when a list was refreshed while a screen reader or another accessibility tool was active.
- 屏幕阅读器等辅助工具运行时，工作台刷新列表偶尔会报错；现已修复。
- New offline tool `BuildPlcPlantModel` (all nine releases, through `FindTools`): it builds a PLCSIM Advanced scenario with a plant model from the component-library blocks called in a directory of exports. A library card can describe the actuator behind a block (`simulation`); the operands wired in the program supply the tags. Every call that cannot be modelled is listed with the reason. The built-in demo components, now version 1.1.0, have templates for the motor and the valve. To get them, remove the old demo package and create it again. A passed run checks the program against the model, not the machine.
- 新增离线工具 `BuildPlcPlantModel`（九个版本，经 `FindTools` 调用）：从导出目录中的组件库块调用生成带被控对象模型的 PLCSIM Advanced 场景。库卡片可用 `simulation` 描述块所控制的执行机构，变量取自程序中的实际接线；无法建模的调用逐个给出原因。内置演示组件升为 1.1.0，电机和两位阀带有模板；要使用它们，先移除旧的演示包再重新生成。仿真通过只说明程序与模型配合正确，不能证明设备正确。
- New offline tool `BuildPlcPlantModel` (all nine releases, through `FindTools`): it builds a PLCSIM Advanced scenario with a plant model from the component-library blocks called in a directory of exports. A library card can describe the actuator behind a block (`simulation`); the operands wired in the program supply the tags. Every call that cannot be modelled is listed with the reason. The built-in demo components, now version 1.1.0, have templates for the motor and the valve. The **Libraries** page offers to update an older demo package and keeps its AI switch and the picked blocks. A tag that the program writes itself is never driven by the model. A passed run checks the program against the model, not the machine.
- 新增离线工具 `BuildPlcPlantModel`（九个版本，经 `FindTools` 调用）：从导出目录中的组件库块调用生成带被控对象模型的 PLCSIM Advanced 场景。库卡片可用 `simulation` 描述块所控制的执行机构，变量取自程序中的实际接线；无法建模的调用逐个给出原因。内置演示组件升为 1.1.0，电机和两位阀带有模板；**组件库** 页会提示更新旧的演示包，并保留 AI 开关和待用清单。模型不会驱动程序自己写入的变量。仿真通过只说明程序与模型配合正确，不能证明设备正确。
- New offline tool `BuildPlcPlantModel` (all nine releases, through `FindTools`): it builds a PLCSIM Advanced scenario with a plant model from the component-library blocks called in a directory of exports. A library card can describe the actuator behind a block (`simulation`); the operands wired in the program supply the tags. Every call that cannot be modelled is listed with the reason. The built-in demo components, now version 1.1.0, have templates for the motor and the valve. The **Libraries** page offers to update an older demo package and keeps its AI switch and the picked blocks. If you edited the old one, it stays as a separate library. The model drives a tag only when the exports prove that the program just reads it. A passed run checks the program against the model, not the machine.
- 新增离线工具 `BuildPlcPlantModel`（九个版本，经 `FindTools` 调用）：从导出目录中的组件库块调用生成带被控对象模型的 PLCSIM Advanced 场景。库卡片可用 `simulation` 描述块所控制的执行机构，变量取自程序中的实际接线；无法建模的调用逐个给出原因。内置演示组件升为 1.1.0，电机和两位阀带有模板；**组件库** 页会提示更新旧的演示包，并保留 AI 开关和待用清单；改过的旧包留作单独的组件库。只有导出能证明程序仅读取某个变量时，模型才驱动它。仿真通过只说明程序与模型配合正确，不能证明设备正确。
- A library card can name the hardware it is meant for (`hardwareMatch`: order number, GSD type identifier, telegram number). `AnalyzePlcIoList` then returns `libraryMatches` for the modules of the project, and `ListStandardPackages` accepts `orderNumber`, `typeIdentifier` and `telegramNumber`. The reply shows the rule and the conditions that were not checked. It is the recommendation of the library author; no rules for Siemens drive libraries are included.
- 库卡片可用 `hardwareMatch` 写明适用的硬件（订货号、GSD 类型标识、报文号）。此时 `AnalyzePlcIoList` 为工程中的模块返回 `libraryMatches`，`ListStandardPackages` 新增 `orderNumber`、`typeIdentifier` 和 `telegramNumber` 参数。回复给出匹配的规则和未核对的条件。这是库作者的推荐；产品不附带西门子驱动库的规则。

### Fixed

- The reference analysis, the block coupling check and the sample project no longer take every operand that is not at a coil or a Move output as read. Outputs of timers, counters and other instructions, and memory bits of edges and flip-flops, are writes. Where the exports do not prove the direction, for example at a pin of a block that is not exported, `accessKind` is `Unknown`: it never counts as a writer, and such a tag is never reported as unwritten. A conflict between OBs is still reported when one access is a proven write, and impact and trace list such accesses with kind `Unknown`.
- 引用分析、块耦合检查和示例项目不再把线圈和 Move 输出以外的操作数一律当作读取。定时器、计数器和其他指令的输出，以及边沿和触发器的存储位，现在都算写入。导出不能证明方向时（例如未导出块的引脚），`accessKind` 为 `Unknown`：它不算写入者，这样的变量也不会被报告为从未写入。只要一方确定写入，OB 之间的冲突仍会报告；影响分析和追踪用 `Unknown` 类别列出这类访问。

## [4.6.5] - 2026-12-16

[版本说明](docs/releases/v4.6.5.md) · [Release notes](docs/releases/v4.6.5.md#english).

### Added

- After a preview with a plan or inventory hash, `data.nextStep` names the apply call and holds `dryRun=false`, the hash and the project file. It lists the `confirm*` flags that the action needs but does not set them; if a flag is part of the plan hash, it asks for a new preview instead. It also leads from `InitializeEnvironment` and `ListPortalProcessProjects` to the running project. Workbench approval is unchanged.
- 预览返回计划哈希或清单哈希时，`data.nextStep` 给出执行调用，带有 `dryRun=false`、哈希和工程文件。只列出该操作需要的 `confirm*` 参数，不代为设置；参数计入计划哈希时，改为提示重新预览。`InitializeEnvironment` 和 `ListPortalProcessProjects` 的回复也会引导到正在运行的工程。工作台审批不变。
- Five MCP prompts for common tasks: `UnderstandProject`, `ChangeBlock`, `CompareVersions`, `FillInComments` and `EditWithVersionControl`. `GetToolUsage(exampleId="sequence/version-control-local-edit")` shows the calls for editing workspace files locally (V16 and later).
- 新增五个常用任务的 MCP 提示模板：`UnderstandProject`、`ChangeBlock`、`CompareVersions`、`FillInComments` 和 `EditWithVersionControl`。`GetToolUsage(exampleId="sequence/version-control-local-edit")` 给出在本地编辑工作区文件的调用顺序（V16 及以上）。
- The host option `--profile compact` (or `TIA_MCP_PROFILE=compact`, `config --compact`) lists only 27 core tools, below 40 KB, for small local models and clients with a tool limit. `FindTools` and `CallTool` reach all others. The default stays lite.
- 宿主参数 `--profile compact`（或 `TIA_MCP_PROFILE=compact`、`config --compact`）只列 27 个核心工具，小于 40 KB，适合本地小模型和限制工具数量的客户端；其余工具用 `FindTools` 和 `CallTool` 调用。默认仍为 lite。
- The pins of the built-in demo components have comments in English and Chinese.
- 内置演示组件的引脚带有中英文注释。

### Changed

- Every tool parameter has a description that says what it means, where its value comes from and which values are allowed. Parameters that mean something different in some tools have their own text there.
- 每个工具参数都有说明：含义、取值来源和允许的值。同名参数在某些工具中含义不同时，那里有单独的说明。
- The schema of `calls` in `RunToolTransaction` names what the tool accepts: 1 to 20 items, each with an object in `arguments`. Calls that were valid before stay valid.
- `RunToolTransaction` 的 `calls` 参数结构写明了可接受的内容：1 到 20 项，每项的 `arguments` 为对象。以前有效的调用仍然有效。
- The server instructions are now a short list of rules and the three shortest call chains. They and the MCP prompts state that `approval.readOnly=true` does not make the project read-only and that a `NOT RUN` note does not forbid a call.
- 服务器开场说明改为简短的规则清单和三条最短调用链。开场说明和 MCP 提示模板都写明：`approval.readOnly=true` 不表示工程只读，`NOT RUN` 说明也不禁止调用。
- The default tool list is about 70 % smaller (V21: 520 KB to 170 KB), so the AI has more room for the project. It no longer repeats the output schema, which is the same for every tool, and side notes and verification remarks are now only in `GetToolUsage(toolName)` and `FindTools`. What a call writes, deletes or needs approval for is still in the list. `--profile full` keeps the output schema.
- 默认工具列表缩小约 70%（V21 从 520 KB 降到 170 KB），给 AI 留出更多上下文。列表不再重复每个工具都相同的输出 schema；边注和验证说明只在 `GetToolUsage(toolName)` 和 `FindTools` 中给出。写入、删除和需要审批的说明仍在列表中。`--profile full` 保留输出 schema。
- An unknown value of `--profile` or `TIA_MCP_PROFILE` is refused with the list of valid values. Before, the host used lite without saying so.
- `--profile` 或 `TIA_MCP_PROFILE` 的值无法识别时，宿主拒绝启动并列出可用的值；此前会不加说明地使用 lite。

### Fixed

- A preview of `MovePlcBlockToGroup` into the group that already holds the block no longer suggests an apply call.
- `MovePlcBlockToGroup` 的目标就是程序块当前所在的组时，预览不再建议执行。

## [4.6.4] - 2026-12-15

[版本说明](docs/releases/v4.6.4.md) · [Release notes](docs/releases/v4.6.4.md#english).

### Added

- On the **Libraries** page each block has a **Program** tab with its source from the package: LAD and FBD drawn as on the Project page, SCL with colours and line numbers, data types as a member table. It is read-only. LAD and FBD stored as an `.s7dcl` document are shown as text with their titles and comments. Missing, protected or unsupported programs are named as such.
- **组件库** 页的每个库块新增 **程序** 页签，显示组件库里的源码：LAD 和 FBD 与项目页画法相同，SCL 带颜色和行号，数据类型显示为成员表。以 `.s7dcl` 文件保存的 LAD 和 FBD 显示为带标题和注释的文字。只读。没有源码、受保护或不支持的程序会明确说明。
- The **Libraries** page keeps a list of up to 16 blocks for the AI to prefer. Blocks the AI does not get are marked with the reason. `GetSessionState` now lists a picked block only if an enabled version of its library has it. The reference of a block can be copied.
- **组件库** 页新增待用清单，最多 16 个希望 AI 优先使用的块；AI 看不到的块会标明原因。`GetSessionState` 现在只列出已启用版本里确实存在的待用块。库块的引用可以复制。
- Compare an FB or FC with a library block from the **Libraries** page or the **Project** page: the open project block or an exported file. The result lists missing pins, different types, the changed program lines and points to improve. It needs an MCP session and changes nothing.
- 可以从 **组件库** 页或 **项目** 页把 FB 或 FC 与库块对比，对比对象是当前打开的工程块或导出文件。结果列出缺少的引脚、不同的类型、程序里不同的行和可以改进的地方。需要 MCP 会话，不更改任何内容。
- `GetVersionControlStatus` and `SynchronizeVersionControlWorkspace` accept `objectPaths` (object names or paths in the project) and `workspacePaths` (files or folders in the workspace), each with at most 100 entries. A folder includes everything below it and `*` stands for any characters. Only the selected objects are compared, so a call for a few blocks no longer reads the status of the whole project. The reply says how many objects were left out and which entries match nothing. Mappings whose name or path TIA Portal does not give are listed as not checked, and the result is then not complete. A filter that matches nothing is refused; it never becomes a full run. The time saved on V16–V19 has not been measured on a real machine.
- `GetVersionControlStatus` 和 `SynchronizeVersionControlWorkspace` 新增 `objectPaths`（工程中的对象名或路径）和 `workspacePaths`（工作区中的文件或文件夹），每个最多 100 项。文件夹包含其下全部对象，`*` 代表任意字符。只比较选中的对象，查询几个块时不再读取整个工程的状态。回复写明排除了多少对象，以及哪些条目没有匹配。TIA 没有给出名称或路径的映射会列为无法核对，此时结果不算完整。过滤条件没有匹配任何对象时拒绝执行，不会变成全量运行。V16–V19 节省的时间尚未在真机上测量。
- `ConvertEngineeringTable` has the kind `plcComments` for missing program comments. `toTable` reads a directory of block and UDT exports and lists each comment once, where TIA keeps it, with one line of logic for each network. Instance DBs, library-bound and protected blocks, instance pins and UDT members outside their UDT are left out and counted. `fromTable` writes only the exports whose comments changed to a new directory and returns the import steps in order with one compile. It refuses a table whose source export changed.
- `ConvertEngineeringTable` 新增 `plcComments`，用于补写程序注释。`toTable` 读取程序块和 UDT 的导出目录，每条注释只在 TIA 保存它的位置列出一次，每个程序段附一行逻辑摘要；背景 DB、绑定库类型和受保护的块、实例引脚以及 UDT 之外的 UDT 成员不列出，只给出数量。`fromTable` 只把注释有变化的导出写到新目录，并按顺序返回导入步骤和一次编译；源导出已改变时拒绝整张表。

### Changed

- `GetPlcBlockEditCapabilities` returns `instanceOfName` for an instance DB and no longer offers `setMemberComment` and `setNetworkText` for it. `PatchPlcBlockDocument` refuses these edits and names the FB or UDT to change; the compile then updates the instance DB.
- `GetPlcBlockEditCapabilities` 对背景 DB 返回 `instanceOfName`，不再提供 `setMemberComment` 和 `setNetworkText`。`PatchPlcBlockDocument` 拒绝这两种修改，并指明应修改的 FB 或 UDT；修改后编译即可更新背景 DB。

### Fixed

- When TIA Portal has no write access to the export folder and no file was written, these exports return `ACCESS_DENIED` with the folder instead of an internal or unknown error: block, data type and tag table XML, SIMATIC SD documents of blocks, data types and PLC documents, watch and force tables, technology objects, alarm classes, alarm text lists and alarm instance texts, supervisions and their settings, OPC UA interfaces, a single classic HMI screen, tag table or connection, and the project archive (#37). Other exports, for example `ExportHmiProgram`, hardware, safety and drive exports, still report the old error.
- TIA Portal 没有导出文件夹的写入权限且没有写出文件时，以下导出返回 `ACCESS_DENIED` 和该目录，不再是内部错误或未知结果：块、数据类型和变量表的 XML，块、数据类型和 PLC 文档的 SIMATIC SD 文档，监控表和强制表，工艺对象，报警类别、报警文本列表和报警实例文本，监控（Supervision）及其设置，OPC UA 接口，单个经典 HMI 画面、变量表或连接，以及工程归档（#37）。其他导出（例如 `ExportHmiProgram`、硬件、安全和驱动的导出）仍报告原来的错误。

## [4.6.3] - 2026-12-15

[版本说明](docs/releases/v4.6.3.md) · [Release notes](docs/releases/v4.6.3.md#english).

### Added

- The Workbench **Libraries** page lists the installed component libraries with version, licence and number of blocks. It searches blocks and pins and shows the selected block's pins, what else it needs and how to call it. A switch lets AI use a library or not; it goes through the MCP session with the usual preview, approval and audit. Packages that cannot be read are listed with the reason.
- 工作台 **组件库** 页列出已安装的组件库，显示版本、许可证和块数；可以搜索库块和引脚，并查看所选块的引脚、还需要的块和调用说明。开关决定 AI 能否使用某个库，经 MCP 会话执行，照常预览、审批和审计。读不了的包会列出原因。
- Without a component library, the page explains what one is, creates a built-in demo library with five sample blocks (off for AI until you switch it on), and lists the entry IDs of official Siemens libraries to copy. Nothing is downloaded.
- 还没有组件库时，页面说明组件库是什么，可以生成含 5 个示例块的内置演示组件包（打开开关前 AI 不使用），并列出可复制的西门子官方库编号。不联网下载。
- The diagnostic bundle contains `report.html`, a page you can read in a browser: versions, the checks that need attention with what to do, and the latest failed calls with the meaning of their error code and the request ID. It is built from redacted data only, without scripts or outside content.
- 诊断包新增可用浏览器阅读的 `report.html`：版本、需要处理的检查及处理方法，以及最近失败的调用、错误码含义和请求编号。它只用脱敏后的数据生成，不含脚本和外部内容。
- **Report a problem** on the **Doctor** page shows the text to share, copies it, opens a new GitHub issue or exports the bundle. The Workbench sends nothing. The address of the issue holds only the product version, the TIA release and, for a call you choose, its tool name and error code. You paste the text and attach the bundle yourself.
- **检查** 页新增 **反馈问题**：显示将要分享的文字，可以复制、打开新的 GitHub issue 或导出诊断包。工作台不发送任何内容；issue 地址只含产品版本、TIA 版本，以及所选调用的工具名和错误码。文字由你粘贴，诊断包由你手动添加。

### Fixed

- With the product folder in a protected place such as `C:\Program Files` and the service started as administrator, TIA Portal could not write exports and `DescribePlcBlockLogic` reported an internal error. Exports, temporary files, reports and recovery backups now go to the user folder when normal programs cannot write to the product folder. If TIA still cannot write, tools that read block logic return `ACCESS_DENIED` with the folder and what to do. The **Doctor** page and `doctor` show the finding (#37).
- 产品文件夹位于 `C:\Program Files` 等受保护位置且服务以管理员身份启动时，TIA Portal 无法写入导出文件，`DescribePlcBlockLogic` 报告内部错误。现在普通程序不能写入产品文件夹时，导出、临时文件、报告和恢复备份改存到用户目录。TIA 仍不能写入时，读取块逻辑的工具返回 `ACCESS_DENIED`，并给出目录和处理办法。**检查** 页和 `doctor` 会显示该问题（#37）。

## [4.6.2] - 2026-12-15

[版本说明](docs/releases/v4.6.2.md) · [Release notes](docs/releases/v4.6.2.md#english).

### Added

- The **Doctor** page starts with a one-click setup. Choose whether the AI client runs on this computer or on another one. The page lists every change first and changes nothing before you select **Set up**. It then checks the runtime, adds you to the Openness user group, starts the service (for another computer also the URL reservation and the firewall rule) and asks TIA Portal for access. It stops for the administrator prompt, a sign-out, starting TIA Portal and TIA Portal's own question. After the sign-out it continues once, within 24 hours, for the same Windows user and the same listed changes. A failed step names its reason and offers **Try again** or **Do it step by step**, which opens the matching step of the step-by-step guide; that guide has a new, clearer layout. For another computer the setup is complete only when the firewall rule really admits the local subnet. A rule that blocks the program or port is reported, and what cannot be checked is shown as not checked.
- **检查** 页首先显示一键配置。选择 AI 客户端在这台电脑还是另一台电脑，页面先列出全部更改，点击 **一键配置** 之前不更改任何内容。随后检查运行环境、加入 Openness 用户组、启动服务（另一台电脑时还包括 URL 保留和防火墙规则），并向 TIA Portal 请求访问许可。遇到管理员权限提示、注销、启动 TIA Portal 和 TIA Portal 的确认框时会停下等你操作。注销后只继续一次，限 24 小时内、同一 Windows 用户，且更改不多于已列出的内容。某一步失败时写明原因，可 **重试**，或点 **自己一步步来** 打开分步向导中对应的步骤；分步向导也重新排版，更容易看懂。选择另一台电脑时，防火墙规则真正放行本地子网才算完成；有规则阻止程序或端口时会指出，无法检查的内容显示为“未检查”。
- V21.1 can bind a V21 project (`.ap21`, `.als21`) that is already open in TIA Portal V21.1, for reading: reads, exports and previews work. Saving, changing, compiling and downloading are refused before they start with `project-version-required`, because TIA could keep the changes only by upgrading the project. `GetSessionState`, `GetProjectInfo` and `AttachOpenProject` state this in a warning, and the Workbench shows it and disables saving. `OpenProject` still refuses a V21 project, and `ManageGlobalLibrary` cannot open a global library while one is bound, not even read-only. Not verified on a real V21.1 yet.
- V21.1 可以绑定已在 TIA Portal V21.1 中打开的 V21 工程（`.ap21`、`.als21`），只供读取：可以读取、导出和预览。保存、修改、编译和下载在开始前以 `project-version-required` 拒绝，因为 TIA 只有升级工程才能保留修改。`GetSessionState`、`GetProjectInfo` 和 `AttachOpenProject` 用警告说明这一点，工作台显示原因并禁用保存。`OpenProject` 仍拒绝 V21 工程；绑定期间 `ManageGlobalLibrary` 不能打开全局库，只读打开也不行。尚未在 V21.1 真机上验证。

### Changed

- The **MCP** page shows only what matters: the address, one line on how to enter it, one status line for the connection and the safety text that applies. With approval turned off it always shows a warning; with approval on, a network address says that computers on the same network can connect and read the project, and the local address shows no warning. For a service that runs on another computer, the page says that approval is decided there. The example, the note on older entries, the full text on who can reach the service and the four connection stages are under **More**. The TIA Portal folder is one line with a **Change** button; a folder that cannot be used shows the reason and what to do. The second release list and the connection summary are gone. The confirmation before a network service is unchanged.
- **MCP** 页只显示必要内容：地址、一行填写说明、一行连接状态和当前适用的安全提示。审批关闭时始终显示警告；审批开启时，网络地址写明同一网络的电脑都能连接并读取工程，本机地址不显示提示。服务在另一台电脑上运行时，写明审批由那台电脑决定。配置示例、旧条目说明、完整的访问范围和四个连接阶段移到 **更多说明**。TIA Portal 文件夹改为一行，旁边有 **更改** 按钮；文件夹不能使用时，写明原因和办法。重复的版本下拉框和连接摘要已取消。启动网络服务前的确认不变。
- For a service on this computer, the Workbench uses the TIA Portal release that is installed here, and releases that are not installed cannot be selected. A selection, a saved service or a start with the Workbench that belongs to a missing release is replaced by an installed one, and the page says so. The address and port stay the same, unless the installed release has a saved service of its own. The replacement is saved only when you select the release or its folder, or turn on **Start the service with the Workbench**. If the detection misses an installation, choose its folder. Without any installation, or while the detection has not finished, nothing is restricted. With **VM / Remote** every release can be selected, but a release that is not installed cannot be started on this computer. An explicit `--release-key` is still refused as before.
- 服务在本机时，工作台使用本机安装的 TIA Portal 版本，未安装的版本不能选择。当前选择、已保存的服务或“随工作台启动”的目标属于未安装的版本时，改用已安装的版本并在页面上说明。地址和端口不变，除非已安装的版本有自己保存的服务。只有在你选择该版本或它的文件夹，或者打开 **随工作台启动服务** 时，才保存这一替代。检测漏掉安装时，可手动选择它的文件夹。没有检测到任何安装，或检测没有完成时，不做限制。选择 **虚拟机 / 远程** 时全部版本可选，但不能在这台电脑上启动未安装的版本。显式的 `--release-key` 仍按原样拒绝。
- A device that TIA Portal refuses to create is now `NATIVE_OPERATION_FAILED` with outcome `failed` instead of `PRECONDITION_FAILED` `before-operation`: the call reached TIA, and the device list proves that nothing was created.
- TIA Portal 拒绝创建设备时，现在返回 `NATIVE_OPERATION_FAILED`（结果 `failed`），不再是 `PRECONDITION_FAILED` `before-operation`：调用已到达 TIA，设备清单证明没有创建任何设备。
- The offline help index may use up to 1024 MiB by default instead of 256, so that the help of a usual installation fits (estimated 400 to 720 MiB for one language of V21 or V21.1). The first searches take more calls until the index is complete. An index that stopped at 256 MiB grows to the new limit during later searches; set `TIA_MCP_HELP_INDEX_MB=256` to keep the old size. The fixed limit of 300,000 pages is unchanged and may still cut off the English help.
- 离线帮助索引的默认上限从 256 MiB 提高到 1024 MiB，可容纳常见安装的全部帮助（V21 或 V21.1 的一种语言估计需要 400–720 MiB）。首次建完索引需要更多次检索。停在 256 MiB 的旧索引会在之后的检索中增长到新上限；要保持原来的大小，请设置 `TIA_MCP_HELP_INDEX_MB=256`。固定的 300000 页上限没有变，英文帮助仍可能不完整。
- The description of `GetSessionState` and its `GetToolUsage` text say that `switches.approval.readOnly=true` means only that no tool can change the approval switch. It says nothing about whether the session or project can be written (#32).
- `GetSessionState` 的工具描述和 `GetToolUsage` 说明写明 `switches.approval.readOnly=true` 只表示任何工具都不能更改审批开关，不说明会话或工程能否写入（#32）。

### Fixed

- When TIA Portal refuses to create a device or insert a module, the reply contains TIA's own reason. Other native errors of the form "Error when calling method …" also keep the reason below the first line. The reply names a missing licence if TIA does, and otherwise mentions it as a possible cause for a refused device or module. Windows account names in these reasons are masked.
- TIA Portal 拒绝创建设备或插入模块时，回复包含 TIA 给出的原因；其他以 “Error when calling method …” 开头的原生错误也保留首行之后的原因。TIA 指明许可问题时回复会说明，否则提示缺少许可是设备或模块被拒绝的可能原因之一。原因中的 Windows 账户名会被遮盖。
- `PlugDeviceItem` reports a known failure instead of `OUTCOME_UNKNOWN` when TIA refused the module and the slots are unchanged.
- TIA 拒绝模块且插槽没有变化时，`PlugDeviceItem` 返回明确的失败，不再是 `OUTCOME_UNKNOWN`。
- `InvokeService` and `InvokeObject` report a failure when the returned result says `Failure` or `Error`. Before, the reply said `ok=true`.
- `InvokeService` 和 `InvokeObject` 在返回的结果为 `Failure` 或 `Error` 时报告失败；此前回复为 `ok=true`。
- `DecodePlcSimaticMl` reads exports from V21.1.
- `DecodePlcSimaticMl` 可读取 V21.1 的导出文件。
- `BuildDeviceAmlDocument` writes the document references and the rack role that TIA V20 and V21 export. V21.1 refused its built-in header and skipped the rack. The example uses the rack number and firmware form of TIA's own exports. The import into V21.1 has not been repeated yet, and the form is not verified on V14 SP1 to V19. The warning that a reference file has no role class library is gone, because TIA exports do not carry one.
- `BuildDeviceAmlDocument` 写入与 TIA V20、V21 导出文件相同的文档引用和机架角色；此前 V21.1 拒绝内置文件头并跳过机架。示例改用 TIA 导出文件中的机架订货号和固件写法。尚未在 V21.1 上重新导入验证，V14 SP1 至 V19 也未验证这种写法。不再警告参考文件缺少角色类库，因为 TIA 的导出文件本来就没有。
- `GetUnifiedRuntimeSettings` without `fields` reads `StartScreen` and `ScreenResolution`, as its description says. Before, it failed with a JSON parser error.
- 不给 `fields` 时，`GetUnifiedRuntimeSettings` 按工具说明读取 `StartScreen` 和 `ScreenResolution`；此前返回 JSON 解析错误。
- `CreatePlcInstanceDb` says that `fbPath` must name an FB when it points to a function or data block. Other PLC tools with the same reply also give the reason of a refused argument instead of "Input does not satisfy the declared contract."
- `fbPath` 指向函数或数据块时，`CreatePlcInstanceDb` 说明必须指定 FB。使用同一种回复的其他 PLC 工具也给出参数被拒绝的原因，不再只返回 “Input does not satisfy the declared contract.”
- A folder given with `--tia-portal-location` is checked again at each worker start, so TIA Portal installed there later is found. For a wrong folder the fix says to correct or remove the option, and a configured folder that disappears while the server runs is reported as an environment problem. In Chinese the Workbench shows the cause together with the fix.
- 每次启动工作进程时重新检查 `--tia-portal-location` 指定的目录，之后才装好的 TIA Portal 也能找到。目录有误时提示更正或删除该选项；服务运行期间配置的目录消失时按环境问题报告。工作台的中文界面同时显示原因和处理方法。
- Selected text in text boxes is readable; a solid block covered it. Selected time stamps in the activity log keep enough contrast.
- 文本框中选中的文字可以看清，此前被实心色块盖住。服务活动日志中选中的时间也保持足够的对比度。
- The address field on the **MCP** page shows a whole IPv4 address.
- **MCP** 页的地址输入框可完整显示 IPv4 地址。
- `ManageLibraryTypeVersion` `release` (V20 and later) refuses a `newVersion` of 0.0.0, one lower than the version in work, or one not higher than every other version of the type, in the preview and before TIA is asked to release. A user reported that releasing 0.0.0 ended TIA Portal V21 with unsaved changes lost. The exact trigger is unknown and we have not verified it on a real machine. `InvokeObject` and `InvokeService` refuse `Release` on a library type version and name this tool (#38).
- `ManageLibraryTypeVersion` 的 `release`（V20 及以上）拒绝以下 `newVersion`：0.0.0、低于编辑中的版本，或不高于该类型的其他所有版本；预览时也拒绝，并且在要求 TIA 发布之前。有用户报告发布 0.0.0 时 TIA Portal V21 退出，未保存的修改丢失。确切的触发条件未知，我们也没有在真机上验证。`InvokeObject` 和 `InvokeService` 拒绝对库类型版本调用 `Release`，并指出应使用此工具（#38）。

## [4.6.1] - 2026-12-15

[版本说明](docs/releases/v4.6.1.md) · [Release notes](docs/releases/v4.6.1.md#english).

### Fixed

- A server started without a TIA Portal location now starts its worker in the installation that the environment check finds through the registry or the default folder. Before, the check reported ready, but every call that needs TIA Portal failed with `worker-start`: in the setup guide, in the Workbench's own session, in stdio clients, in the Claude Code plugin and on the command line, on all releases. Versions 4.0.0 to 4.6.0 are affected; there, set the user environment variable `TiaPortalLocation` to the installation folder and restart the program.
- 未指定 TIA Portal 位置的服务现在使用环境检查通过注册表或默认目录找到的安装来启动工作进程。此前检查显示就绪，但所有需要 TIA Portal 的调用都以 `worker-start` 失败：配置向导、工作台自建会话、stdio 客户端、Claude Code 插件和命令行均受影响，涉及所有版本。4.0.0 至 4.6.0 存在此问题；这些版本可将用户环境变量 `TiaPortalLocation` 设为安装目录，然后重新启动程序。
- A folder given with `--tia-portal-location` that does not contain the Openness API of the selected release is always refused. Before, the environment check could report another installation as ready instead.
- `--tia-portal-location` 指定的目录不含所选版本的 Openness API 时一律拒绝。此前环境检查可能改用另一处安装并报告就绪。
- When no installation is found, the refusal is an environment problem with its fix, and the setup guide shows the reason and the fix of a refused connection instead of "An operation precondition was not met."
- 找不到安装时，拒绝信息按环境问题给出处理方法；配置向导在连接被拒绝时显示原因和处理方法，不再只显示“不满足操作前提条件”。

## [4.6.0] - 2026-12-15

[版本说明](docs/releases/v4.6.0.md) · [Release notes](docs/releases/v4.6.0.md#english).

### Added

- Releases include a CycloneDX 1.5 SBOM (`.cdx.json`) next to the ZIP and `.sha256`. It lists the shipped NuGet packages, the .NET and Python runtimes and the vendored sources with versions, licenses and file hashes. The release notes on GitHub state the SBOM hash and the result of the NuGet dependency scan, which does not cover the bundled .NET and Python runtimes or the vendored sources, and the README describes the build from source to release package (#33).
- 发布在 ZIP 和 `.sha256` 之外附 CycloneDX 1.5 格式的 SBOM（`.cdx.json`），列出随包的 NuGet 包、.NET 与 Python 运行时和第三方源码的版本、许可证和文件哈希。GitHub 发布说明写明 SBOM 的哈希和 NuGet 依赖扫描结果（不覆盖随包的 .NET 与 Python 运行时和第三方源码），README 说明从源码到发布包的构建步骤（#33）。
- `PRECONDITION_FAILED` details have an optional `reasonCategory` (`worker-start`, `process-discovery`, `release-mismatch`, `project-state`, `environment`, `internal`), present only with `condition` `before-operation` or `release-mismatch`. `before-operation` replaces the default condition `native-admission`; the error code is unchanged. The host log writes one `call-refused` line per such failure with the failed start stage, exception type and numeric codes, without exception text or paths.
- `PRECONDITION_FAILED` 的详情新增可选字段 `reasonCategory`（`worker-start`、`process-discovery`、`release-mismatch`、`project-state`、`environment`、`internal`），仅在 `condition` 为 `before-operation` 或 `release-mismatch` 时出现。`before-operation` 取代默认条件 `native-admission`，错误码不变。宿主日志为每次这类失败写一行 `call-refused`，含失败的启动阶段、异常类型和数字代码，不含异常文本和路径。
- The package contains a read-only sample project: a synthetic V21 PLC program with ladder networks, without an HMI part. **Open sample project** on the disconnected Project page, the setup guide or `TiaOpenness.exe --sample` opens it without TIA Portal. **Trace a tag** lists the networks that write a tag and opens them. Write, compile, download, export and import are refused while the sample is open.
- 交付包内附只读示例工程：一个合成的 V21 PLC 程序，含梯形图网络，不含 HMI 部分。在未连接的项目页选择 **打开示例工程**，或通过配置向导、`TiaOpenness.exe --sample` 打开，不需要 TIA Portal。**追溯变量** 列出写入某个变量的网络并可打开。示例打开期间，写入、编译、下载、导出和导入都会被拒绝。
- The **Doctor** page has a setup guide. It asks what the computer is for (everything on one computer, virtual machine, host computer or no TIA Portal yet) and shows only the steps that apply: TIA release, .NET Framework 4.8, Openness user group, TIA Windows user, Openness access, network and service, and the address for the AI client. Changes to Windows are shown and confirmed first, and the guide continues at the same step after you sign out. Reopen it under **Settings** > **About & updates**.
- **检查** 页新增配置向导。先选择这台电脑的用途（本机、虚拟机、宿主机或还没有 TIA Portal），只显示需要的步骤：TIA 版本、.NET Framework 4.8、Openness 用户组、TIA 运行用户、Openness 访问许可、网络与服务，以及供 AI 客户端使用的地址。更改 Windows 设置前先说明并确认，注销后从原步骤继续。可在 **设置** > **关于与更新** 中重新打开。
- The environment check reports a running TIA Portal that belongs to another Windows user or session, or that was probably started with "Run as administrator", because the Workbench cannot attach to it.
- 环境检查会指出属于其他 Windows 用户或会话、或很可能以管理员身份启动的 TIA Portal，因为工作台无法附着到它。
- Ladder drawings on the Project page can be zoomed from 50 % to 300 % (Ctrl++, Ctrl+-, or Ctrl+wheel at the pointer), fitted to the window width (Ctrl+Shift+W) and reset to 100 % (Ctrl+0), and each network can be collapsed. The HTML atlas has no such controls.
- 项目页的梯形图可在 50 % 到 300 % 之间缩放（Ctrl++、Ctrl+-，或在指针处按 Ctrl+滚轮）、适应窗口宽度（Ctrl+Shift+W）和恢复 100 %（Ctrl+0），每个网络可以折叠。HTML 图集没有这些控件。
- **Settings** > **About & updates** has the switch **Check for updates automatically** (on by default). When it is off, the Workbench contacts GitHub only when you select **Check updates**.
- **设置** > **关于与更新** 新增开关 **自动检查更新**（默认开启）。关闭后，只有选择 **检查更新** 时工作台才访问 GitHub。
- A [network and privacy guide](docs/guides/network-and-privacy.zh-CN.md) (Chinese, with an English summary in the README) lists every outbound connection and the data that reaches the AI client, and describes fully offline use and evaluation without changing a project (#33).
- 新增[网络与隐私说明](docs/guides/network-and-privacy.zh-CN.md)（中文，README 有英文概要），列出全部对外连接和到达 AI 客户端的数据，并说明完全离线运行和不改动工程的试用方法（#33）。
- TIA Portal V21.1 is a release of its own with the key `21.1` (#31), using the native V21.1 Openness API. It is **not verified on a real machine**: every native path is NOT RUN. It registers 509 tools: the V21 tools without the CFC, DCC and Test Suite tools (13), because the supplied V21.1 SDK has no such modules. `BuildPlcUdt` and `BuildPlcGlobalDb` accept `21.1` as `outputReleaseKey` on every release. Until V21.1 is verified, automatic selection prefers an installed verified release; with only V21.1 installed it selects `21.1`.
- TIA Portal V21.1 成为独立版本，版本键 `21.1`（#31），使用原生 V21.1 Openness API。**未经真机验证**：所有原生路径均为 NOT RUN。它注册 509 个工具，即 V21 的工具减去 CFC、DCC 和 Test Suite 的 13 个工具，因为现有的 V21.1 SDK 没有这些模块。各版本的 `BuildPlcUdt` 和 `BuildPlcGlobalDb` 的 `outputReleaseKey` 都接受 `21.1`。V21.1 通过验证前，自动选择优先使用已安装的、经过验证的版本；只装 V21.1 时选择 `21.1`。
- On V21.1, saving a project or global library that needs a new project version is refused with `PRECONDITION_FAILED` (`project-version-required`): nothing is saved and the file is never upgraded.
- 在 V21.1 上，保存工程或全局库需要新工程版本时返回 `PRECONDITION_FAILED`（`project-version-required`）：不保存，也从不升级文件。

### Changed

- **Breaking (Workbench):** The **Clients** page is gone. The Workbench no longer detects, writes, backs up or undoes AI client configurations. It starts a local service on `127.0.0.1` (no administrator rights, no firewall rule) or a network service for a virtual machine, and gives you the address to add to your AI client as an HTTP MCP server. Entries written earlier stay as they are and still start their own host: remove them before you add the address, because both would compete for TIA Portal. The Workbench must stay open while you work; **Start the service with the Workbench** is off by default. The pages after MCP moved up one shortcut: Ctrl+4 Doctor, Ctrl+5 Audit, Ctrl+6 Logs, Ctrl+7 Libraries. The stdio host, the relay, the command line and the Claude Code plugin are unchanged.
- **不兼容（工作台）：**取消 **客户端** 页。工作台不再识别、写入、备份或撤销 AI 客户端的配置，改为启动 `127.0.0.1` 上的本机服务（不需要管理员权限和防火墙规则）或供虚拟机使用的网络服务，并给出地址，由你在 AI 客户端中添加为 HTTP 类型的 MCP 服务。以前写入的条目保持原样，仍会自己启动宿主：请先删除再添加地址，否则两者会争用 TIA Portal。使用期间须保持工作台打开；**随工作台启动服务** 默认关闭。MCP 之后的页面快捷键前移一位：Ctrl+4 检查、Ctrl+5 审计、Ctrl+6 日志、Ctrl+7 组件库。stdio 宿主、中继、命令行和 Claude Code 插件不变。
- Release `21` no longer uses a V21.1 installation, not even through an explicit path; it reports not ready and names `21.1`. With V21 and V21.1 side by side, each key uses its own folder. Users with only V21.1 must select `21.1`.
- 版本 `21` 不再使用 V21.1 安装，显式指定路径也一样；它报告未就绪并指向 `21.1`。V21 与 V21.1 并存时各用各的安装目录。只装 V21.1 的用户须改选 `21.1`。
- A server for release `21` no longer attaches to a running V21.1 process, and the reverse. The installation is recognised by its native API, whatever its folder is called.
- 版本 `21` 的服务不再连接正在运行的 V21.1 进程，反之亦然。安装按其原生 API 识别，与文件夹名称无关。
- A download or upload stops at a prompt type that is new in the TIA Portal release and not reviewed here, such as the V21.1 drive-encryption prompts. Before, such a prompt was left unanswered.
- 下载或上传遇到当前 TIA Portal 版本新增、尚未审查的提示类型（例如 V21.1 的驱动加密提示）时停止。此前这类提示留着不应答。
- Write guard: `TIA_MCP_ALLOW_ONLINE_WRITE=1` now lifts only the built-in ONLINE-WRITE deny. Categories the operator denies with `TIA_MCP_GUARD_DENY_OPERATIONS` (for example WRITE, EXECUTE, UI or SESSION) stay denied, and those denies now also apply to previews (`dryRun=true`, `PreviewToolCall`, `PreviewToolBatch`). The deny message says to remove the category from `TIA_MCP_GUARD_DENY_OPERATIONS` to lift it.
- 写入守卫：`TIA_MCP_ALLOW_ONLINE_WRITE=1` 现在只解除内置的 ONLINE-WRITE 禁止。操作员用 `TIA_MCP_GUARD_DENY_OPERATIONS` 禁止的类别（如 WRITE、EXECUTE、UI、SESSION）保持禁止，并且对预览（`dryRun=true`、`PreviewToolCall`、`PreviewToolBatch`）同样生效。拒绝信息说明：从 `TIA_MCP_GUARD_DENY_OPERATIONS` 中移除该类别即可解除。
- Hardware tools map typed refusals like the other tools: a changed target (`target-changed`) now returns `PLAN_STALE` and a project closed in TIA Portal (`project-closed`) returns `PROJECT_NOT_BOUND`; both returned `PRECONDITION_FAILED` before.
- 硬件工具的类型化拒绝与其他工具一致：目标已变化（`target-changed`）现在返回 `PLAN_STALE`，工程已在 TIA Portal 中关闭（`project-closed`）返回 `PROJECT_NOT_BOUND`；此前都返回 `PRECONDITION_FAILED`。

### Fixed

- `SearchOfflineHelp` says why the help index is incomplete. `helpIndex` has a `reason` (`time-budget`, `index-size-limit`, `index-page-limit`, `file-unavailable`, `busy`, `cache-unavailable`) and `retryable`, plus `indexBytes`, `indexBytesLimit` and `pagesLimit`. It asks for another call only when that helps; before, it always did, even at the size limit, where V16 help stopped at 551 of 660 files (#35). The size limit can be set with `TIA_MCP_HELP_INDEX_MB` (64-2048 MiB, default 256); indexing then continues without a rebuild.
- `SearchOfflineHelp` 说明帮助索引未完成的原因：`helpIndex` 新增 `reason`（`time-budget`、`index-size-limit`、`index-page-limit`、`file-unavailable`、`busy`、`cache-unavailable`）和 `retryable`，以及 `indexBytes`、`indexBytesLimit`、`pagesLimit`。只有再调用有用时才提示再次调用；此前到达大小上限后仍一直提示，例如 V16 帮助停在 660 个文件中的 551 个（#35）。大小上限可用 `TIA_MCP_HELP_INDEX_MB` 设置（64–2048 MiB，默认 256），调高后接着建立索引，不必重建。
- The examples for `ManageUnifiedEngineeringObject` and the `unifiedAlarms` batch returned by `GetToolUsage` name the project file of the served release. Before, V19 and V20 showed a `.ap21` file.
- `GetToolUsage` 返回的 `ManageUnifiedEngineeringObject` 和 `unifiedAlarms` 批次示例使用所服务版本的工程扩展名。此前 V19 和 V20 显示 `.ap21` 文件。
- `GetUnifiedRuntimeAlarms` suggests a higher `maxAlarms` only below its maximum of 500; at the maximum it says so and points to `filter` and `systemNames`.
- `GetUnifiedRuntimeAlarms` 只在未到上限 500 时提示调高 `maxAlarms`；到达上限时说明已是最大值，并提示用 `filter` 或 `systemNames` 缩小范围。
- The third-party notices list exactly the components that ship, each with its version and license. The MCP SDK packages are Apache-2.0 with parts still under MIT, and the bundled .NET runtime binaries are under the Microsoft .NET Library license terms, not MIT. `prepare` now stops when the notices differ from the SBOM.
- 第三方组件清单逐项列出实际随包的组件、版本和许可证。MCP SDK 的许可证为 Apache-2.0，部分贡献仍为 MIT；随包的 .NET 运行时二进制文件适用 Microsoft .NET Library 许可条款，不是 MIT。清单与 SBOM 不一致时，`prepare` 停止。
- `GetDeviceAddressing` now reports real completeness on every release: `dataComplete` is `true` when the whole answer was read, counting attributes TIA itself declares unsupported as answered. Otherwise the new `incompleteReasons` names the cause. Unsupported address attributes are marked `unsupported: true` in `attributes.failures`, also in the other tools that return address rows. Before, every reply was `partial`.
- `GetDeviceAddressing` 在各版本上如实报告完整性：内容全部读到时 `dataComplete` 为 `true`，TIA 明确声明不支持的属性视为已有答复；否则新增的 `incompleteReasons` 给出原因。不支持的地址属性在 `attributes.failures` 中标记 `unsupported: true`，其他返回地址行的工具同样如此。此前每次回复都是 `partial`。
- Workbench project page: block, tag table, software unit, HMI and inspection reads now stop with "the project was switched during the read" when the session, TIA process or project changes between two pages or rows. Earlier the page could show parts of two projects.
- 工作台项目页：读取程序块、变量表、软件单元、HMI 和检查程序块时，若会话、TIA 进程或项目在两页或两行之间变化，读取立即停止并提示“读取期间工程已切换”。此前页面可能混合显示两个工程的内容。
- LAD drawings on the project page and in the HTML atlas keep every label between the rails: an instruction at the end of a rung stops left of the right rail by the width of its output labels, a vertical branch runs clear of the labels, and a rung that does not fit widens the drawing, which scrolls. An unconnected pin shows a muted `×` with a tooltip such as "NDR: not connected" instead of `...`, which looked like cut-off text; an operand missing from the export shows `?`, and a legend line explains both marks where they occur. Long names break after `.` or `_`, or before `%` or an opening quote, instead of in the middle of a word (#34).
- LAD drawings no longer draw a wrong connection after an instruction or call with certain name lengths (for example `FB_ConveyorCtrl12`): its ENO line ran through the following elements to the right rail, or boxes overlapped. Only the drawing was affected, not the LAD text or the exported block.
- 项目页和 HTML 图集中的 LAD 图把所有标签保持在左右母线之间：位于梯级末端的指令按输出标签的宽度停在右母线左侧，竖直分支避开标签，放不下的梯级加宽图形并横向滚动。未外接变量的引脚显示浅色 `×`，项目页的工具提示如“NDR：未外接变量”，图集中为 “NDR: not connected”，不再显示像被截断文字的 `...`；导出中缺少操作数的引脚显示 `?`，出现这些标记时有一行图例说明。长名称在 `.`、`_` 之后或 `%`、左引号之前换行，不再从单词中间断开（#34）。
- LAD 图不再在某些名称长度的指令或调用（例如 `FB_ConveyorCtrl12`）之后画错连接：此前其 ENO 线会穿过后面的元件一直画到右母线，或使方框重叠。只影响图形，不影响 LAD 文本和导出的块。
- A call that looks for running TIA Portal processes or projects and is refused because the environment is not ready now names the cause and the fix in its message and in `data.environment`, instead of a general refusal. If one environment probe fails, `GetEnvironmentDiagnostics` reports one failed check instead of failing as a whole. Diagnostics and tool descriptions say that a verification status is not a gate and does not change write approval.
- 查找正在运行的 TIA Portal 进程或工程的调用因环境未就绪被拒绝时，消息和 `data.environment` 现在写明原因和处理方法，不再只给笼统的拒绝。某项环境探测失败时，`GetEnvironmentDiagnostics` 报告一项检查未通过，不再整体失败。诊断结果和工具说明写明验证状态不是门槛，不影响写操作审批。
- Workbench version control: the Git comparison takes exactly the files of the selected object (`Motor` no longer includes `Motor2.xml`) and keeps the `.s7res` file of a SIMATIC SD block. If the comparison cannot be read, the page says so instead of showing no change. A mapping or synchronization that fails after it may have written is reported as an unknown result, for a mapping with the files written so far, and an incomplete mapping is marked as incomplete.
- 工作台版本控制：Git 对比只取所选对象自己的文件（`Motor` 不再带上 `Motor2.xml`），并保留 SIMATIC SD 块的 `.s7res` 文件。无法读取对比时页面会说明，不再显示为没有改动。映射或同步在可能已写入后失败时，报告为结果未知，映射还会列出已写入的文件；未检查完的映射标为不完整。

## [4.5.0] - 2026-12-13

[版本说明](docs/releases/v4.5.0.md) · [Release notes](docs/releases/v4.5.0.md#english).

### Added

- `ListStandardPackages` has an optional `query` and is in the lite profile on all eight releases: it searches enabled component libraries and returns interface cards with pins, start values, dependencies and an optional call contract. `GetSessionState` lists enabled component libraries in `data.libraries` (at most 200 bytes, absent when there are none), and the server instructions ask the AI to reuse them. Validation and import report component-library blocks that cannot be indexed; such packages stay installed and appear under `issues` in search.
- `ListStandardPackages` 新增可选输入 `query`，并在八个版本加入 lite 档：检索已启用的组件库，返回接口卡（引脚、初始值、依赖和可选的调用约定）。`GetSessionState` 在 `data.libraries` 中列出已启用的组件库（不超过 200 字节，没有时不出现），服务器说明提示 AI 优先复用。校验和导入会报告无法索引的组件库块；这类包仍可安装，在检索结果的 `issues` 中列出。
- `GetSessionState` lists the operator's pick list of component-library blocks in `data.libraries.pending` (`lib:<packageId>/<name>` references, at most 16, within 512 bytes with `pendingMore` for the rest), and the server instructions ask the AI to prefer them. The list is read afresh on every call from `library-state.json`, which then uses `schemaVersion: 2`; picks from disabled or removed libraries are not shown. Without picks the file stays at `schemaVersion: 1` byte for byte and `data.libraries` is unchanged. State files over 64 KiB or with an invalid pick list are treated as malformed. Library search and the session summary now read the AI switches before and after listing the packages, so a package that is installed or removed while disabled is never shown as enabled; a switch change that would make the state file exceed 64 KiB is refused.
- `GetSessionState` 在 `data.libraries.pending` 中列出操作员挑选的组件库块（`lib:<packageId>/<name>` 引用，最多 16 个，不超过 512 字节，其余用 `pendingMore` 计数），服务器说明提示 AI 优先使用。每次调用都重新读取 `library-state.json`，有挑选时该文件使用 `schemaVersion: 2`；已停用或已删除的库中的挑选不列出。没有挑选时文件仍逐字节保持 `schemaVersion: 1`，`data.libraries` 不变。超过 64 KiB 或挑选列表无效的状态文件按损坏处理。库检索和会话摘要改为在列出包的前后各读取一次 AI 开关，处于停用状态时安装或删除的包不会被显示为已启用；会使状态文件超过 64 KiB 的开关改动会被拒绝。
- `AuditEngineeringExports` has an optional `guidelineProfile` input. `plc-core` adds offline hints after the Siemens S7-1200/1500 programming guideline and style guide (SIOS 81318674): optimized block access, structured Input/Output parameters copied on every call, Temp variables read before they are assigned, absolute addresses, direct global data access in FB/FC, and the execute/enable handshake of FBs with a CASE state machine. The hints are in a separate `data.guideline` section and do not affect `qualityPassed`. Default output is unchanged.
- `AuditEngineeringExports` 新增可选输入 `guidelineProfile`。`plc-core` 按西门子 S7-1200/1500 编程指南和编程风格指南（SIOS 81318674）给出离线提示：块的优化访问、每次调用都会复制的结构化 Input/Output 参数、赋值前读取的 Temp 变量、绝对地址、FB/FC 直接访问全局数据，以及含 CASE 状态机的 FB 的 execute/enable 握手约定。提示放在单独的 `data.guideline` 部分，不影响 `qualityPassed`。默认输出不变。
- With enabled component libraries, `AuditEngineeringExports(preflight=true)` adds a `libraryContracts` check for calls to library blocks: pin names and directions, LAD/FBD pin types, edge-triggered pins held at TRUE, mutually exclusive pins and the required OB classes. Without an enabled library the preflight output is unchanged. The examples `sequence/library-first-batch-generate` and the Chinese task guide show the batch workflow (search the library, write all files, preflight, one approved import, compile), and PDF audit reports now include the preflight section.
- 启用组件库后，`AuditEngineeringExports(preflight=true)` 增加 `libraryContracts` 检查，核对对库块的调用：引脚名称和方向、LAD/FBD 引脚类型、边沿触发引脚恒为 TRUE、互斥引脚和要求的 OB 类型；未启用组件库时预检输出不变。示例 `sequence/library-first-batch-generate` 和中文任务指南说明批量流程（先查库、写齐文件、预检、一次批准导入、再编译），PDF 审计报告也加入了预检部分。
- New read-only tool `ComparePlcBlockWithLibrary` on all eight releases (not in lite): it compares one FB or FC - an exported file or a block in the open project - with a block of an enabled component library, and returns interface pin gaps, metrics side by side (max nesting, size, comments), CASE state machines with dead steps (not reported when a step target is computed, #25) and dead ends, and packaging improvement points with style-guide domain tags, including the `plc-core` guideline hints. Reference libraries such as LBC (SIOS 109792175), LGF (109479728), LPMLV2022 (109821198), LAxisCtrl (109749348) / LSINAExt (109747655) and LCommSuite (109780503) are imported by the user as component packages; nothing is bundled or downloaded.
- 新增只读工具 `ComparePlcBlockWithLibrary`（八个版本，不进 lite）：把一个 FB 或 FC（导出文件或当前打开工程中的块）与已启用组件库中的块对标，返回接口引脚差距、规模对比（最大嵌套深度、源码行数、注释）、CASE 状态机的死步（步号由计算得出时不报告死步，#25）和断头路，以及带编程风格指南领域标签的逐条封装优化点（含 `plc-core` 指南提示）。LBC（SIOS 109792175）、LGF（109479728）、LPMLV2022（109821198）、LAxisCtrl（109749348）/ LSINAExt（109747655）、LCommSuite（109780503）等参考库由用户作为组件包自行导入，不随包携带，也不联网下载。
- `AuditEngineeringExports` `guidelineProfile` also accepts `wincc-unified`: it reads the `.js`/`.hmi.js` Unified script files in the audited directory and adds hints after the WinCC Unified engineering guideline (SIOS 109827603) and HMI style guide (SIOS 81318674) - per-item `Tags()` reads or writes inside loops (read or write them together as one tag set), loops that block (endless, clock or tag polling without `await`), and the Classic, VBScript and browser leftovers that `AnalyzePlcSclSource(language="unifiedJs")` already reports. Profiles combine (`plc-core,wincc-unified`); results stay in `data.guideline` outside `qualityPassed`, and the default and `plc-core` outputs are unchanged.
- `AuditEngineeringExports` 的 `guidelineProfile` 新增 `wincc-unified`：读取审计目录中的 `.js`/`.hmi.js` Unified 脚本，按 WinCC Unified 工程指南（SIOS 109827603）和 HMI 风格指南（SIOS 81318674）给出提示：循环内逐个 `Tags()` 读写（改为在循环外一次批量读写）、阻塞写法（无出口的死循环、不 `await` 的时钟或变量轮询），以及 `AnalyzePlcSclSource(language="unifiedJs")` 已报告的 Classic、VBScript 和浏览器遗留写法。两档可组合（`plc-core,wincc-unified`）；结果仍在 `data.guideline`，不计入 `qualityPassed`，默认和 `plc-core` 输出不变。
- `AuditEngineeringExports` `guidelineProfile` also accepts `library-unit`: after the guideline on library handling (SIOS 109747503), each FB or FC whose call or PLC data type closure needs a block or type that is not exported in the audited directory gets a `guide-library-closure` hint naming the missing callee or type. System instructions are not reported; Software Unit rules are not part of this profile. Results stay in `data.guideline` outside `qualityPassed`; the default, `plc-core` and `wincc-unified` outputs are unchanged.
- `AuditEngineeringExports` 的 `guidelineProfile` 新增 `library-unit`：按库管理指南（SIOS 109747503），对调用或 PLC 数据类型依赖闭包缺少本目录未导出的块或类型的 FB/FC 给出 `guide-library-closure` 提示，指出缺少的被调块或类型。系统指令不计入；本档不含软件单元规则。结果仍在 `data.guideline`，不计入 `qualityPassed`，默认、`plc-core` 与 `wincc-unified` 输出不变。
- `PlanProjectGeneration` now places standard-package types implemented as `globalLibrary` or `masterCopy`, which were always reported unavailable before. FB/FC library types use `ManageLibraryTypeVersion(action=instantiate)` and FB/FC master copies use `ManageLibraryMasterCopy(action=instantiate)` on all eight releases, each with its own preview inside the one approved run; library UDTs use `ManagePlcDocuments` on V20/V21 in their own phase `plcLibraryTypes` and stay unavailable on older releases without blocking SCL UDTs. Planning reads the open global libraries, the type versions (the highest Committed version within `versionRange`) and the master copies; a library that is not open is reported with the `ManageGlobalLibrary(action=open, openMode=ReadOnly)` call to make first, and generation never opens or upgrades a library. Plans without library types are unchanged.
- `PlanProjectGeneration` 现在可以放置以 `globalLibrary` 或 `masterCopy` 实现的标准包类型（此前总是报告为不可用）。FB/FC 库类型用 `ManageLibraryTypeVersion(action=instantiate)`，FB/FC 主副本用 `ManageLibraryMasterCopy(action=instantiate)`，八个版本均可，每步在同一次批准的运行中各自预览；库中的 UDT 用 `ManagePlcDocuments`，仅 V20/V21，放在单独的阶段 `plcLibraryTypes`；旧版本仍报告为不可用，但不影响 SCL UDT。规划时只读取已打开的全局库、类型版本（取 `versionRange` 内最高的 Committed 版本）和主副本；库未打开时提示先调用 `ManageGlobalLibrary(action=open, openMode=ReadOnly)`，生成过程不会打开或升级库。不含库类型的计划不变。
- `FindTools` understands about 100 more Chinese engineering words (state machine, double coil, ladder, atlas, IO list, slot, trace, component library, programming guideline, benchmark, touch panel, unresolved link, software unit, help, status code, preflight, batch import, master copy, global library, and others), each mapped only to words that occur in real tool names or descriptions. Queries of three or more words with a name or alias hit now tolerate up to a third of the words unmatched (score scaled by the share matched); one- and two-word queries still need every word. Tool schemas, descriptions and `tools/list` are unchanged.
- `FindTools` 新增约 100 个中文工程词汇（状态机、双线圈、梯形图、关系图集、点表、槽号、录波、组件库、编程指南、对标、触摸屏、断链、软件单元、帮助、状态码、预检、批量导入、母版、全局库等），只映射到真实工具名或描述中出现的英文词。三个及以上检索词且命中工具名或别名时，允许最多三分之一的词未命中（得分按命中比例折算）；一至两个词的检索仍要求全部命中。工具参数、描述和 `tools/list` 不变。
- New FILE tool `ExtractComponentLibrary` on all eight releases (not in lite): without `blockNames` it reports which exported FB/FC blocks can become library blocks (couplings to absolute addresses or global data, the call and PLC data type closure, missing members); with `blockNames` it previews a component-library package for the session release that holds the original export bytes, the closure types with `requires`, and only relative file names with SHA-256. Impure, near or incomplete selections are refused with their reasons. The preview lists in `emptyCards` the blocks and types whose source has no pins, return or static members (empty list otherwise; static-only FBs and FBs holding only multi-instances are not empty), and publishing refuses such a package, naming them. `dryRun=false` with `packageId`, `version` and the preview's `expectedPlanHash` publishes the package to the user package store after approval and enables it for the AI; an existing identity is never overwritten.
- 新增 FILE 工具 `ExtractComponentLibrary`（八个版本，不进 lite）：不带 `blockNames` 时报告哪些导出的 FB/FC 可以做成库块（与绝对地址或全局数据的耦合、调用与 PLC 数据类型闭包、缺失成员）；带 `blockNames` 时预览当前会话版本的组件库包，包内是原始导出字节、带 `requires` 的闭包类型，出处只记录相对文件名和 SHA-256。含耦合、近似候选或闭包不完整的选择会连同原因被拒绝。预览在 `emptyCards` 中列出源码中没有任何引脚、返回值或静态变量的块和类型（没有时为空列表；只有静态变量或只含多重实例的 FB 不算空卡），发布时拒绝这样的包并列出它们。`dryRun=false` 并给出 `packageId`、`version` 和预览返回的 `expectedPlanHash` 时，经批准后把包发布到用户包存储并对 AI 启用；已有的包标识不会被覆盖。
- New read-only tool `SearchOfflineHelp` on all eight releases and in the lite profile: it searches the TIA Portal help installed on this computer (`<install>\Help\<culture>\*.zip`, found without the Openness option) and your own `.md`/`.txt` notes in the data folder `manuals`, by instruction or parameter name, status code (`16#80C4`, `W#16#80C4`, `80C4`) or Chinese words, and returns ranked hits with title, chapter path and a short excerpt. The local index is built on demand within 20 seconds per call (`indexComplete=false` means call again). Without installed help, `source=all` returns manual hits with `helpAvailable=false` and the reason, and `source=tiaHelp` returns `RESOURCE_UNAVAILABLE`. The help layout is verified for V20 and V21 only. Status codes written directly next to Chinese text (`错误代码16#8090表示`) are found as one code. Nothing from the help is copied into the package; no network.
- 新增只读工具 `SearchOfflineHelp`（八个版本，进入 lite 档）：检索本机已安装的 TIA Portal 帮助（`<安装目录>\Help\<语言>\*.zip`，不需要 Openness 选件）和数据目录 `manuals` 中你自己的 `.md`/`.txt` 笔记，可按指令或参数名、状态码（`16#80C4`、`W#16#80C4`、`80C4`）或中文词查找，返回按相关度排序的标题、章节路径和简短摘录。本地索引按需建立，每次调用最多 20 秒（`indexComplete=false` 表示再调用一次）。未安装帮助时，`source=all` 只返回笔记结果并给出 `helpAvailable=false` 和原因，`source=tiaHelp` 返回 `RESOURCE_UNAVAILABLE`。帮助布局只在 V20 和 V21 核实。紧挨中文书写的状态码（`错误代码16#8090表示`）也按一个状态码检索。帮助内容不会复制进交付包；不联网。
- The component-library store gains two workbench reads and a built-in demo package. `LibraryCards` returns every interface card of one installed component library and `Browse` searches all installed component libraries with the fields and ranking of `ListStandardPackages(query)`; both include libraries disabled for the AI and mark each with `enabledForAi`. `InstallDemoComponents` previews, then installs `tiamcp.demo-components@1.0.0`: five blocks of the bundled `tiamcp.basic` package (`FB_Valve2Pos`, `FB_MotorDol`, `FB_DigitalSensor`, `FB_AnalogIn`, `FC_BasicScaleLimit`) with their PLC data types, the MIT `LICENSE` and generated manifests, every card read from the SCL source. The package is never pre-installed and is written disabled for the AI: the switch is saved before the package directory appears, and an unreadable switch file is refused. MCP tools, `ListStandardPackages` output and `GetSessionState` are unchanged.
- 组件库存储新增两个工作台读取接口和一个内置演示包。`LibraryCards` 返回一个已安装组件库的全部接口卡，`Browse` 用与 `ListStandardPackages(query)` 相同的字段和排序检索所有已安装的组件库；两者都包含对 AI 停用的库，并逐项标注 `enabledForAi`。`InstallDemoComponents` 先预览再安装 `tiamcp.demo-components@1.0.0`：取自随包 `tiamcp.basic` 的五个块（`FB_Valve2Pos`、`FB_MotorDol`、`FB_DigitalSensor`、`FB_AnalogIn`、`FC_BasicScaleLimit`）及其 PLC 数据类型、MIT `LICENSE` 和生成的清单，每张接口卡都从 SCL 源码读取。演示包不会预装，安装时对 AI 停用：先写入开关，再出现包目录；开关文件无法读取时拒绝安装。MCP 工具、`ListStandardPackages` 输出和 `GetSessionState` 不变。
- The Workbench has a new top-level page, Libraries (activity bar position 8, `Ctrl+8`); Settings moves to position 9 at the bottom. The page is for people only and is not listed in the control protocol's pages; while it is open the control snapshot reports no `page`. In this version it shows the page frame and the empty state.
- 工作台新增一级页面“组件库”（活动栏第 8 位，`Ctrl+8`），设置移到第 9 位并固定在底部。该页只供人使用，不列入控制协议的页面；停在该页时控制快照不报告 `page`。本版只有页面框架和空状态。
- The Project page's block details have "Save to library…": it exports the selected FB/FC through the operator session, adds missing called blocks and PLC data types round by round (at most 6 rounds and 64 members), shows the preview (blocks, files with SHA-256, interface cards and pins, warnings, index errors and empty cards) for review, and publishes the component library after approval. Publishing is disabled while the preview has empty cards or index errors; refusals are shown as returned.
- 项目页程序块详情新增“存入外挂库…”：经操作员会话导出所选 FB/FC，逐轮补齐缺少的被调块和 PLC 数据类型（最多 6 轮、64 个成员），在审查对话框中列出预览（块、文件及 SHA-256、接口卡与引脚、警告、索引错误和空卡），审批后发布为组件库。预览中有空卡或索引错误时不能发布；拒绝原因原样显示。

### Changed

- The host now uses MCP C# SDK 2.4.0. Stdio supports 2026-07-28 discovery alongside initialization through 2025-11-25. HTTP keeps one worker per initialized session. HTTP clients that receive 400 with -32022 on discovery can retry with a supported initialize handshake. The Workbench operator pipe stays on 2025-06-18.
- 宿主改用 MCP C# SDK 2.4.0。stdio 支持 2026-07-28 发现请求和最高到 2025-11-25 的初始化握手。HTTP 仍为每个已初始化会话分配一个工作进程。带 2026-07-28 版本头的发现请求收到 HTTP 400 和 -32022 时，兼容旧版的客户端可改用支持的 `initialize` 握手。工作台操作员管道保留 2025-06-18。
- Older clients should match tools and prompts by name as lists now follow registration order. Unknown revisions are refused and an unknown resource returns -32002. See the [compatibility notes](docs/releases/v4.5.0.md#update-and-compatibility) for HTTP status, header and error ID changes. V4 tool results and tool error mapping are preserved.
- 工具和提示改按注册顺序列出，旧客户端请按名称匹配。未知协议修订会被拒绝，未知资源返回 -32002。HTTP 状态、响应头和错误 ID 的变化见[兼容性说明](docs/releases/v4.5.0.md#更新与兼容性)。工具的 V4 信封和错误映射保持不变。
- Rollback is now interruption-safe: `-Rollback` copies the newest backup into `.staged\new`, checks it against the backup's hash list and switches with the same `.staged\switch.json` journal (`formatVersion: 1`) and lock as an update, so the next updater run undoes an interrupted rollback. The replaced version is kept in `.previous`, so a second `-Rollback` rolls forward to it. A backup whose listed files are missing or changed, other than files you had changed before that update, is refused before anything changes, with the files named; in a backup made by a 4.0-4.4 updater only missing files refuse, and changed ones are restored as they are with a warning.
- 回滚改为与更新相同的分步切换，可中断恢复：`-Rollback` 把最新备份复制到 `.staged\new`，按备份的哈希清单核对，再使用与更新相同的 `.staged\switch.json` 切换记录（`formatVersion: 1`）和锁进行切换，中断后由下一次运行更新器还原。被替换的版本保留在 `.previous`，再次执行 `-Rollback` 会回到该版本。备份中清单列出的文件缺失或被改动（该次更新前用户自己改过的文件除外）时，回滚在改动任何文件前停止并列出这些文件；4.0 至 4.4 的更新器留下的备份只在缺失文件时停止，被改动的文件给出警告后照原样还原。
- Internal: the source tree is reorganised into six folders (`Core`, `Channels`, `Openness`, `Host`, `Workbench`, `Tooling`), the tests mirror them, and project build outputs now go to `artifacts/` instead of each project's `bin`/`obj`. Package paths, the MCP protocol and the tool contracts are unchanged.
- 内部：源码重新组织为六个文件夹（`Core`、`Channels`、`Openness`、`Host`、`Workbench`、`Tooling`），测试目录与之对应，工程构建输出改到 `artifacts/`，不再放在各工程的 `bin`/`obj`。交付包路径、MCP 协议和工具契约不变。
- A few error texts now show the renamed internal namespaces in type names and stack frames: the exception `ToString()` echoed in `meta.error` of offline tool results, some library, watch-table and HMI selection diagnostics, and the caller names in the native-call journal. Only the names inside those texts change.
- 少数错误文本现在显示改名后的内部命名空间，出现在类型名和堆栈帧中：离线工具结果 `meta.error` 里回显的异常 `ToString()`、部分组件库、监视表和 HMI 选择的诊断信息，以及原生调用日志里的调用方名称；变化只在这些文本里的名称。

### Removed

- The package no longer contains the retired Studio bridge (`runtime/studio/bridge/`: `TiaOpenness.Bridge.exe` and its eight version adapters) or `runtime/studio/TiaOpenness.Client.dll`; nothing has started them since the version-control page moved to the MCP operator session. Updating an existing installation removes them, except files you changed there; `--rollback` restores them.
- 交付包不再包含已退役的 Studio 桥接（`runtime/studio/bridge/`：`TiaOpenness.Bridge.exe` 及其 8 个版本适配器）和 `runtime/studio/TiaOpenness.Client.dll`；自版本控制页改走 MCP 操作员会话后已无组件启动它们。更新现有安装时会删除这些文件（本地改动过的文件保留）；`--rollback` 可恢复。

### Fixed

- **Workbench batches stay on one project.** Batch import, export, save to library, atlas generation and version-control writes record the bound session, TIA process and project file at the start, check them before each file or step, and send the expected project with each write. If another client rebinds the project midway, the operation stops instead of writing into the other project. Import results are marked done, failed, not run or unknown; an unknown result asks you to check the project before repeating.
- **工作台批量操作锁定工程。** 批量导入、导出、存入外挂库、生成图集和版本控制写入在开始时记下所绑定的会话、TIA 进程和工程文件，每个文件或每一步之前核对一次，并在写入时带上预期工程。其他客户端中途换绑工程时，操作立即停止，不会写入另一个工程。导入结果逐项标为已完成、失败、未执行或结果未知；结果未知时提示先核对工程再重复操作。
- **V20 version-control export.** On V20, connecting a workspace exports PLC blocks, types and tag tables as XML, verifies the content, then maps and reads back the mapping, instead of the combined call that wrote the file and then failed on V20. An uncertain result stops further writes and is reported as unknown. Failed version-control calls include TIA's detailed reason (redacted and bounded).
- **V20 版本控制导出。** V20 连接工作区时，PLC 块、类型和变量表改为先导出 XML、核对内容、再建立映射并回读，不再使用在 V20 上写出文件后报错的合并调用。结果不确定时停止后续写入并报告结果未知。版本控制调用失败时附带 TIA 给出的详细原因（已脱敏、限长）。
- **Shared MCP session popover (#32).** Clicking the "Shared MCP session" link no longer raises a Hyperlink exception; the same problem in toasts is fixed too. The popover distinguishes connected, attached with no TIA bound, and not attached, and shows the attach-failure or session-end reason directly.
- **共享 MCP 会话浮层（#32）。** 点击“共享 MCP 会话”链接不再触发 Hyperlink 异常，提示框中的同类问题一并修复。浮层区分已连接、已附着但未绑定 TIA、未附着三种状态，并直接显示附着失败或会话结束的原因。
- **Plugin write guard.** UI tools such as ShowWorkbenchPage are no longer refused as "tool list out of date"; they are allowed and audited.
- **插件写入守卫。** 界面类工具（如 ShowWorkbenchPage）不再因“工具目录过期”被拒绝，改为放行并记入审计。
- A rejected HTTP handshake can no longer be reused to start a worker. Disconnecting cancels a queued call. A dispatched write continues and its outcome remains unknown until settled. Check `GetCallResult` before submitting another write.
- HTTP 握手被拒绝后不能再用它启动工作进程。断开连接会取消排队的调用，已派发的写操作继续执行，结束前结果未知。再次写入前请用 `GetCallResult` 核对结果。
- The Workbench prepares group folders before previewing batch and library exports, including called blocks and PLC types. Single XML exports from a project or software unit go straight into the chosen directory. Library and atlas staging uses the writable reports directory. Each export still goes through host preview and approval policy. “Save to library…” is also visible in graphical block views.
- 工作台在批量导出和存入外挂库时先创建分组目录再预览，覆盖被调块与 PLC 类型。项目或软件单元的单块 XML 直接导出到所选目录。库和图集在可写的报告目录暂存。每次导出仍按主机规则预览和审批。图形视图也能看到“存入外挂库…”。
- Library listings check AI switches across the directory scan. Corrupt switch state blocks publishing and removal. Library comparisons accept spaces in block names. An unreadable master copy reports `contentsError` on its own row and the remaining rows are still returned.
- 列库时在扫描目录前后核对 AI 开关，开关状态损坏时拒绝发布和移除。对标接受名称中含空格的库块。主副本内容读不出时在该行报告 `contentsError`，继续返回其余行。
- V21 HMI property restrictions also apply to reflected access, object selection and attribute checks around writes.
- V21 HMI 属性隔离规则也覆盖反射访问、对象选择和写入时的属性核对。
- `FindTools` splits continuous Chinese queries using engineering terms and finds library and offline help tools more reliably.
- `FindTools` 按工程词汇切分连续中文，修复组件库和离线帮助工具漏检。
- Guideline checks distinguish SCL input reads (`:=`) from outputs (`=>`) and catch repeated Unified tag access in loop conditions and updates without counting a one-time initializer.
- 指南检查区分 SCL 命名输入读取（`:=`）和输出（`=>`），并识别 Unified 循环条件和更新表达式中的重复标签访问，不计只执行一次的初始化。
- Version control reloads on project binding changes, keeps the selected workspace on a rebind and clears the old project's state before a switch.
- 工程绑定变化后版本控制会重新读取，重新绑定时保留所选工作区，切换工程前清空旧工程状态。
- LAD drawings on the project page and in the single-block HTML atlas show instruction pin names with their declared casing, as TIA Portal does (for example `Chars`, `pChars`, `Cnt`, `Strg` on `Chars_TO_Strg`), and the `Chars_TO_Strg` box names only its destination type (`String`) instead of `Variant → String`. Text summaries and MCP tool output are unchanged.
- 项目页和单块 HTML 图集中的 LAD 图按 TIA Portal 的写法显示指令引脚的声明名称和大小写（例如 `Chars_TO_Strg` 的 `Chars`、`pChars`、`Cnt`、`Strg`），`Chars_TO_Strg` 方框只显示目标类型（`String`），不再显示 `Variant → String`。文本摘要和 MCP 工具输出不变。
- `PlugDeviceItem` with a concrete article number such as `6SL3210-1PE21-1UL0` (PM240-2) that the catalog lists only with a lower-case `x` wildcard (`6SL3210-1PE21-1ULx`, TypeIdentifier `OrderNumber:6SL3210-1PE21-1ULx/-`) now names the matching TypeIdentifiers in its `OrderNumberNotFound` refusal instead of only saying that no installed type was found (#30). Only a lower-case catalog `x` stands for any letter or digit; an upper-case `X` is a literal. Nothing is plugged automatically: pass one of the listed TypeIdentifiers as `orderNumber` with `version` empty. The tool description and refusals now state one spelling: the exact catalog article number with its spaces (for example `6ES7 221-3BD30-0XB0`) or a full TypeIdentifier.
- `PlugDeviceItem` 收到目录中只以小写通配符 `x` 登记的具体订货号（如 PM240-2 的 `6SL3210-1PE21-1UL0`，目录行 `6SL3210-1PE21-1ULx`，TypeIdentifier `OrderNumber:6SL3210-1PE21-1ULx/-`）时，`OrderNumberNotFound` 拒绝中会列出匹配的 TypeIdentifier，而不再只说没有已安装的类型（#30）。只有目录中的小写 `x` 代表任意字母或数字，大写 `X` 是字面字符。不会自动插入：请把列出的某个 TypeIdentifier 作为 `orderNumber` 传入，`version` 留空。工具说明和拒绝信息统一了写法：带空格的精确目录订货号（如 `6ES7 221-3BD30-0XB0`）或完整的 TypeIdentifier。
- A project closed in the TIA Portal UI while it is bound (GitHub #29) no longer leaves a stale binding: the first project call after the close returns `PROJECT_NOT_BOUND` (rejected before operation, the call did nothing) with a message to call `AttachOpenProject` or `OpenProject`, and the session keeps its TIA connection without the project. A write that was running when the project closed still reports `OUTCOME_UNKNOWN`, now saying that the project was closed. `GetSessionState` shows the project until the next project call notices the close.
- 已绑定的工程在 TIA Portal 界面中被关闭后（GitHub #29），不再保留失效的绑定：关闭后的第一次工程调用返回 `PROJECT_NOT_BOUND`（操作前拒绝，未做任何改动），提示调用 `AttachOpenProject` 或 `OpenProject`，会话保留与 TIA 的连接但不再绑定工程。关闭时正在执行的写操作仍报告 `OUTCOME_UNKNOWN`，并说明工程已被关闭。在下一次工程调用发现关闭之前，`GetSessionState` 仍显示该工程。
- A project closed in the TIA Portal UI while it is bound (GitHub #29) no longer leaves a stale binding: the first read or confirmed write after the close returns `PROJECT_NOT_BOUND` (rejected before operation, nothing was changed) and asks to bind or open a project again with `AttachOpenProject` or `OpenProject`; the session keeps its TIA connection without the project. A write that was already running when the project closed, or a write without a project identity check that fails on the closed project, reports `OUTCOME_UNKNOWN`, now saying that the project was closed. `GetSessionState` shows the project until the next project call notices the close.
- 已绑定的工程在 TIA Portal 界面中被关闭后（GitHub #29），不再保留失效的绑定：关闭后的第一次读取或确认写入返回 `PROJECT_NOT_BOUND`（操作前拒绝，未做任何改动），提示用 `AttachOpenProject` 或 `OpenProject` 重新绑定或打开工程；会话保留与 TIA 的连接，但不再绑定工程。关闭时已在执行的写操作，或没有工程身份检查、在已关闭工程上失败的写操作，报告 `OUTCOME_UNKNOWN`，并说明工程已被关闭。在下一次工程调用发现关闭之前，`GetSessionState` 仍显示该工程。
- A UI error while the Workbench window is closing no longer crashes the process: it is written to the crash log instead of opening a dialog on the closing window, and the remaining close steps still release the models and the MCP session.
- 关闭工作台窗口时出现的界面错误不再导致进程崩溃：改为写入崩溃日志，不再在正在关闭的窗口上弹出对话框，其余关闭步骤照常释放模型和 MCP 会话。
- Server readiness now uses the same Openness API identity rule as `tia doctor` (assembly name and version, not the file version), so the two no longer disagree. Any release now also counts as ready when its location points at a newer installation that ships that release's compatibility API, as the doctor already reported. The V21 release can use a V21.1 installation through its V21 compatibility API (not yet confirmed on a real V21.1 install), and also finds such an installation under the `Portal V21.1` folder name.
- 服务器就绪检查改用与 `tia doctor` 相同的 Openness API 身份规则（程序集名称和版本，不看文件版本），两者不再给出相反结论。各版本的位置指向自带该版本兼容 API 的较新安装时，也判为就绪，与 doctor 的结论一致。V21 版本可通过 V21.1 安装自带的 V21 兼容 API 使用该安装（尚未在真实 V21.1 安装上确认），并能按 `Portal V21.1` 目录名找到该安装。
- `ApplyUnifiedHmiScreenDesign` checks the text language of every item before it creates or changes anything (#28). An omitted `items[].culture` now means the project editing language instead of `zh-CN`, and a language that is not an active project language is refused before any write: with `strict=true` the call fails and the screen is unchanged; with `strict=false` only those items are skipped and reported in `failed`. Before, the item was created first and then left on the screen without text. Template designs built from plain template text no longer carry `culture: "zh-CN"`.
- `ApplyUnifiedHmiScreenDesign` 在创建或修改任何画面对象之前先检查每个对象的文本语言（#28）。省略 `items[].culture` 时改为使用工程的编辑语言，不再固定为 `zh-CN`；不是工程已启用语言的文本在写入之前被拒绝：`strict=true` 时整个调用失败、画面不变，`strict=false` 时只跳过这些对象并在 `failed` 中列出。此前会先创建对象，之后对象无文本地留在画面上。由普通模板文本生成的设计不再带 `culture: "zh-CN"`。
- `CreateDevice` and `CreateHardwareDevice` use the same article-number spelling as `PlugDeviceItem` (#30): their descriptions and the refusal for an empty number state the exact catalog article number with its spaces or a full TypeIdentifier. When no catalog row matches (V18-V21; a read-only search by the number's parts then supplies the rows) or TIA refuses `CreateWithItem`, the refusal now also names the catalog entries whose article number differs only in spaces or in catalog `x` positions (for example `6ES7211-1BE40-0XB0` against `6ES7 211-1BE40-0XB0`); nothing is created from them: pass one of the listed TypeIdentifiers with the version empty. The `full_plc_hmi_project` blueprint now spells its S7-1200 CPU `6ES7 211-1BE40-0XB0`.
- `CreateDevice` 和 `CreateHardwareDevice` 与 `PlugDeviceItem` 统一订货号写法（#30）：工具说明和订货号为空时的拒绝都写明带空格的精确目录订货号或完整的 TypeIdentifier。没有匹配的目录行（V18-V21，此时再按订货号各段做只读检索取得目录行）或 TIA 拒绝 `CreateWithItem` 时，拒绝信息还会列出订货号只差空格或目录 `x` 通配位的目录条目（例如 `6ES7211-1BE40-0XB0` 对应 `6ES7 211-1BE40-0XB0`）；不会据此自动创建，请把列出的某个 TypeIdentifier 传入并把版本留空。`full_plc_hmi_project` 蓝图中的 S7-1200 CPU 改写为 `6ES7 211-1BE40-0XB0`。
- `BuildClassicHmiScreen` (and the Classic minimal package builders) no longer forces `zh-CN` on texts given as a language map (#28): `{"en-US":"Start"}` is written as an en-US text and font item, and a neutral `zh` as `zh-CN`. Plain texts, fonts and the screen help text use the new optional `screen.culture` (for example `en-US`); without it the help text takes the language chosen for the first item text given as a language map, and plain texts keep `zh-CN` as before.
- `BuildClassicHmiScreen`（以及 Classic 最小包构建工具）不再对语言映射形式的文本强制写 `zh-CN`（#28）：`{"en-US":"Start"}` 写为 en-US 的文本项和字体项，中性 `zh` 写为 `zh-CN`。普通文本、字体和画面帮助文本使用新增的可选输入 `screen.culture`（例如 `en-US`）；不提供时，画面帮助文本使用第一个以语言映射给出的对象文本所选的语言，普通文本与以前一样使用 `zh-CN`。
- The server's Siemens.Engineering resolver and the Workbench's installation detection now use the same installation lookup as server readiness (#31): after `TiaPortalLocation`, the `TIAP<ver>` registry key and the default folder they also try the minor-update registry keys and `Portal V<major>.<n>` folders, and they accept a folder only when it holds the release's own Openness API identity. A V21.1-only machine is therefore found for V21 through its V21 compatibility API (not yet confirmed on a real V21.1 install), and a folder holding only another release's API is no longer taken. `TiaPortalLocation` is used only when its path names the requested major version or no version, so a newer installation that ships an older release's compatibility API (for example `Portal V18` with `PublicAPI\V17`) is not taken for that older release, in server readiness as well; the server also no longer takes such a `TiaPortalLocation` as its Openness API directory when started without `--public-api` or `--tia-portal-location`. The explicit `--tia-portal-location` still wins unconditionally.
- 服务器的 Siemens.Engineering 程序集解析和工作台的安装探测改用与服务器就绪检查相同的安装查找（#31）：在 `TiaPortalLocation`、`TIAP<版本>` 注册表项和默认目录之后，还会尝试小版本更新的注册表项和 `Portal V<主版本>.<n>` 目录，并且只接受含该版本自己 Openness API 身份的目录。因此只装了 V21.1 的电脑可以通过其 V21 兼容 API 被识别为 V21（尚未在真实 V21.1 安装上确认），只含其他版本 API 的目录不再被采用。`TiaPortalLocation` 只在其路径写明所请求的主版本或未写版本时使用，因此自带旧版兼容 API 的较新安装（例如带 `PublicAPI\V17` 的 `Portal V18`）不会被当作该旧版本，服务器就绪检查也是如此；服务器在未给出 `--public-api` 或 `--tia-portal-location` 启动时，也不再把这样的 `TiaPortalLocation` 当作 Openness API 目录。显式的 `--tia-portal-location` 仍无条件优先。
- The S7 Web API and WinCC Unified Open Pipe write readback now verifies a value written as a `16#` literal against an integer readback (#27): `"16#FF"` matches `255` and `"255"`, with `_` separators allowed. Decimal, boolean and text comparisons come first and are unchanged; a REAL readback never matches a `16#` literal. Values are still written as given.
- S7 Web API 和 WinCC Unified Open Pipe 的写后读回现在会把以 `16#` 字面量写入的值与整数读回值比较（#27）：`"16#FF"` 与 `255` 或 `"255"` 相符，允许 `_` 分隔符。十进制、布尔和文本比较仍先进行且不变；REAL 读回值从不与 `16#` 字面量相符。写入的值仍按原样发送。
- The Workbench's SCL source view colours `(* ... *)` and `/* ... */` comments (an unclosed opener to the end of the line) and reads `$` escapes and doubled quotes in strings, so `'$$'` no longer swallows the rest of the line (#24). Each line is coloured on its own; a comment that spans lines is coloured only on its first line.
- 工作台的 SCL 源码视图会为 `(* ... *)` 和 `/* ... */` 注释着色（未闭合的开头一直到行尾），并正确识别字符串中的 `$` 转义和成对引号，`'$$'` 不再吞掉本行其余部分（#24）。每行单独着色，跨行注释只在首行着色。

## [4.4.5] - 2026-12-12

### Changed

- PLC block, UDT and tag table overwrites (`ImportPlcBlock`, `ImportPlcType`, `ImportPlcTagTable` and `BuildAndImportPlcArtifact` with `overwrite=true`) need the `data.evidence.planHash` of a `dryRun` preview of the same call as `expectedPlanHash`, with approval on or off, and recheck the replaced objects before writing: a changed object is refused with `PLAN_STALE` (`target-changed`), and an object whose dates cannot be read is refused with `PLAN_STALE` (`target-state-unreadable`). `BuildAndImportPlcArtifact` has the new optional parameter `expectedPlanHash`; its preview with `softwarePath` lists the objects it will replace in `data.evidence.targetState`, found by case-insensitive name. Overwrites that replace no existing object need no hash.
- PLC 块、UDT 和变量表的覆盖导入（`ImportPlcBlock`、`ImportPlcType`、`ImportPlcTagTable`，以及 `overwrite=true` 的 `BuildAndImportPlcArtifact`）须把同一调用 `dryRun` 预览的 `data.evidence.planHash` 作为 `expectedPlanHash` 传入，审批开启或关闭都一样；写入前复核被替换的对象：对象已变化时返回 `PLAN_STALE`（`target-changed`），日期无法读取时返回 `PLAN_STALE`（`target-state-unreadable`）。`BuildAndImportPlcArtifact` 新增可选参数 `expectedPlanHash`，带 `softwarePath` 的预览在 `data.evidence.targetState` 中列出将被替换的对象（按不区分大小写的名称查找）。不替换已有对象的覆盖导入不需要哈希。
- Without an online-target list, `WritePlcWebVars` and `SetPlcWebOperatingMode` need a full IPv4 literal as `host` and refuse a host name with `PRECONDITION_FAILED` (`online-target-not-ipv4`), as `DownloadPlc` and the other online writes already do.
- 没有在线目标清单时，`WritePlcWebVars` 和 `SetPlcWebOperatingMode` 的 `host` 须为完整的 IPv4 字面量，主机名以 `PRECONDITION_FAILED`（`online-target-not-ipv4`）拒绝，与 `DownloadPlc` 等在线写入一致。
- The approval card of an online write shows every value it writes in full and masks only the credential parameters the tool declares. A write whose value the card could only show as a hash (over 4096 characters, or under a field named `base64` or ending in `content` or `text`) or would mask (a credential-like field or text) is refused with `INVALID_ARGUMENT` before the card is shown.
- 在线写入的审批卡完整显示每一个写入值，只遮蔽工具声明的凭据参数。卡片只能以哈希显示的值（超过 4096 个字符，或位于名为 `base64`、以 `content` 或 `text` 结尾的字段下）或会被遮蔽的值（像凭据的字段或文本），在显示审批卡之前以 `INVALID_ARGUMENT` 拒绝。
- `ManagePlcGitRepository` and the Workbench change review run Git with automatic maintenance and gc switched off and refuse a repository whose Git data or configuration points to a network or non-local path or holds links. Running a local tool no longer waits indefinitely for output held open by a child process.
- `ManagePlcGitRepository` 和工作台的变更审查运行 Git 时关闭自动维护和 gc；Git 数据或配置指向网络路径、非本地路径或含链接的仓库会被拒绝。运行本地工具时，不再因子进程占用输出而无限等待。

### Fixed

- `BuildAndImportPlcArtifact`: a compile with warnings and no errors is reported as succeeded (`outcome` `succeeded`, compile stage `done`) instead of `partial` with a failed compile stage. The Workbench compile summary and the compile step before a download use the same rule: `Success`, `Information` and `Warning` with no errors count as compiled (Issue #23).
- `BuildAndImportPlcArtifact`：只有警告、没有错误的编译报告为成功（`outcome` 为 `succeeded`，编译阶段为 `done`），不再是 `partial` 加编译阶段失败。工作台的编译摘要和下载前的编译步骤使用同一规则：没有错误的 `Success`、`Information` 和 `Warning` 都算编译通过（Issue #23）。
- `AnalyzePlcSclSource`, the preflight `syntax` check of `AuditEngineeringExports` and the nesting depth of block documents, offline metrics and SimaticML SCL networks now read legal SCL correctly (Issue #24): keywords, brackets and `;;` in a `REGION` title such as `REGION Outputs for HMI` are title text, `/* ... */` comments (one or more lines) are comments in SCL and, for the annotation marker scan and state machines, in `.s7dcl` sources (STL is unchanged), `/*` or `(*` inside a `"..."` name no longer opens a comment, `$'` inside a `'...'` string no longer ends the string, and keywords inside string literals no longer count as nesting. Such sources no longer get false `SCL001` errors or an inflated `maxNesting`, annotation markers such as `TODO` inside `/* */` are now found as comment annotations (`SCL010` and the marker scan), and an unclosed `/*` is reported as `SCL013`.
- `AnalyzePlcSclSource`、`AuditEngineeringExports` 预检的 `syntax` 检查，以及块文档、离线指标和 SimaticML SCL 网络的嵌套深度现在能正确读取合法 SCL（Issue #24）：`REGION` 标题中的关键字、括号和 `;;`（如 `REGION Outputs for HMI`）按标题文本处理，`/* ... */` 注释（单行或多行）在 SCL 中按注释处理，在 `.s7dcl` 源码的注释标记扫描和状态机分析中也按注释处理（STL 不变），`"..."` 名称中的 `/*` 或 `(*` 不再开始注释，`'...'` 字符串中的 `$'` 不再结束字符串，字符串字面量中的关键字也不再计入嵌套深度。这类源码不再报告误判的 `SCL001` 错误，`maxNesting` 也不再虚高，`/* */` 中的 `TODO` 等注释标记现在会作为注释标注被找到（`SCL010` 和标记扫描）；未闭合的 `/*` 报告为 `SCL013`。
- PLCSIM scenario `assert` and `waitUntil` (`RunPlcSimAdvancedTestScenario`) and `WritePlcSimAdvancedTags` write verification accept `16#` hex expected values for integer tags, matching what writes accept; a value that reads as a decimal number is still compared as a decimal number first (Issue #27).
- PLCSIM 场景（`RunPlcSimAdvancedTestScenario`）的 `assert`、`waitUntil` 以及 `WritePlcSimAdvancedTags` 的写入核对，对整数标签接受 `16#` 十六进制期望值，与写入接受的格式一致；能按十进制数读取的值仍先按十进制比较（Issue #27）。

## [4.4.4] - 2026-12-12

### Fixed

- The project page now draws LAD network wiring from the block export, including parallel contacts, comparisons, communication instructions and F_LAD safety networks; a network or block export that cannot be drawn shows the logic summary, and reading a block does not evict export handles held by AI clients. The block atlas leaves space for adjacent operands and places the `Chars_TO_Strg.STRG` output on the right. The logic summary includes independent terminal instructions in mixed networks (Issue #21; the LAD wiring rendering was contributed in #22).
- 项目页按导出的接线绘制 LAD 网络，可核对并联触点、比较、通信指令和 F_LAD 安全程序网络；无法绘制的网络或块导出显示逻辑摘要，读取程序块不会挤掉 AI 客户端持有的导出句柄。块图册为相邻操作数留出显示空间，并将 `Chars_TO_Strg.STRG` 输出放在右侧。逻辑摘要保留混合网络中独立支路的末端指令（Issue #21；LAD 接线绘制由 #22 贡献）。
- `ApplyToolBatch` with approval on no longer refuses the second approved write as an approval replay (`CONFIRMATION_REQUIRED`, reason `denied`) when the batch holds two or more writes that run in the host: each item now has its own request id for its approval card, audit records, worker call and `meta.requestId`, while the batch keeps its own id. An approval request that expired before it reached Workbench is reported with reason `timeout` instead of `workbench-unavailable`, and the record of used approval request ids no longer grows for the life of the process.
- 开启审批时，`ApplyToolBatch` 中含两个及以上在主机执行的写操作时，第二个已批准的写不再被当作重放审批而拒绝（`CONFIRMATION_REQUIRED`，原因 `denied`）：每一项都有自己的请求 ID，用于其审批卡、审计记录、worker 调用和 `meta.requestId`，批次本身保留自己的 ID。到达工作台前已过期的审批请求报告原因 `timeout`，不再报告 `workbench-unavailable`；已用审批请求 ID 的记录不再随进程运行一直增长。

## [4.4.3] - 2026-12-12

### Changed

- An approval card for an online write (for example `WritePlcWebVars`, `WritePlcSimAdvancedTags` or `WriteUnifiedRuntimeTags`) now lists every item the call writes. When write approval is on, an online write whose card would shorten or hide a value is refused with `INVALID_ARGUMENT` before any card is shown, and `details.parameter` names the parameter: more than 128 items in a list or object, values nested deeper than 16 levels, names longer than 128 characters, a card larger than 64 KB, arguments that cannot be shown, or a value the card would hide (only fields masked because of their name, such as passwords, stay hidden; a value that contains the text of a secret parameter gets its own message). Split the call or correct the value. Previews (`dryRun`) and calls with write approval off are unchanged.
- 在线写入（例如 `WritePlcWebVars`、`WritePlcSimAdvancedTags` 或 `WriteUnifiedRuntimeTags`）的审批卡现在列出调用写入的每一项。开启写入审批时，审批卡会缩短或隐藏某个值的在线写入在显示审批卡之前即被拒绝，返回 `INVALID_ARGUMENT`，`details.parameter` 指明参数：列表或对象超过 128 项、值嵌套超过 16 层、名称超过 128 个字符、审批卡超过 64 KB、参数无法显示，或审批卡会隐藏的值（只有因名称而遮蔽的字段，例如密码，仍然隐藏；值中含有某个密钥参数的文本时有单独的提示）。请拆分调用或修改该值。预览（`dryRun`）和关闭写入审批时的调用不变。
- Approval cards mark every shortened list or object with a `$truncated` field giving the items shown, the total and the sha256 of the complete value, and mark values nested past the review depth with `$truncated` (`reason: depth`); a card reduced to a summary carries the sha256 of the arguments, and an online-write card states in `$masked` how many values it hides. A caller name that reads like one of these markers is shown with a leading backslash.
- 审批卡在每个被缩短的列表或对象上加 `$truncated` 字段，给出显示的项数、总数和完整值的 sha256；超过审阅深度的嵌套值标为 `$truncated`（`reason: depth`）；只显示摘要的审批卡带有参数的 sha256；在线写入的审批卡在 `$masked` 中说明隐藏了多少个值。调用方使用与这些标记相同的名称时，显示时前面加反斜杠。
- The Workbench approval card states, without opening the parameter details, how much of a shortened parameter it shows (with the start of its sha256), when nested values or all parameters cannot be shown, and how many sensitive values are hidden. On an online-write card that carries the host's `$masked` count, the Workbench shows every value the host shows and no longer masks further values itself.
- 工作台审批卡无需展开参数详情即可显示被缩短参数的显示项数（附 sha256 开头）、深层嵌套值或全部参数无法显示的情况，以及隐藏的敏感值个数。对带有主机 `$masked` 计数的在线写入审批卡，工作台显示主机显示的每个值，不再自行遮蔽其他值。

## [4.4.2] - 2026-12-12

### Fixed

- A child process started by the MCP tools or the Workbench that exits before reading all of its input now reports its own exit code and error output instead of a broken-pipe error (for example the PDF bridge of `AuditEngineeringExports` with a broken companion environment), and a child that never reads its input is stopped, with its process tree, at the timeout instead of blocking the call.
- MCP 工具或工作台启动的子进程在读完输入之前退出时，现在返回它自己的退出码和错误输出，而不再报告管道已断开（例如伴随环境损坏时 `AuditEngineeringExports` 的 PDF 桥）；从不读取输入的子进程在超时后连同其进程树被停止，不再使调用一直阻塞。

### Security

- `ManagePlcGitRepository` and the Workbench change review no longer run commands that a repository defines for itself. A Git working tree that defines a `filter.<name>.clean` or `.process` command, a config-defined hook (`hook.<name>.command`, Git 2.54 and later; it runs even with hooks switched off), or a Git LFS extension (`lfs.extension.<name>.clean`/`.smudge`), custom transfer agent (`lfs.customtransfer.<name>.path`) or `lfs.standalonetransferagent`, or that is a partial clone (`extensions.partialClone` or `remote.<name>.promisor`; a missing object would be fetched with the repository's upload-pack or ssh command), in its own config (local or worktree scope, includes followed) is refused before any other Git command runs: the tool returns `PRECONDITION_FAILED` naming the keys, and the change review stays unavailable with the same text. Filters and hooks from the global or system configuration (Git LFS installed with `git lfs install`) still work; a configuration Git cannot read is refused too. Git never fetches missing objects for these actions (`GIT_NO_LAZY_FETCH=1`). Signatures are no longer verified while reading history, so a repository-local `log.showSignature` cannot start its `gpg.program`. The change review now also ignores repository-local `core.fsmonitor`, hooks, `diff.external` and textconv drivers. Both callers now skip submodules in status and diff: changes inside a submodule and a changed (also a staged) submodule commit are no longer listed there, and `stage` and `commit` (previews included) are refused in a repository whose index holds submodules, because a commit runs status inside each submodule with that submodule's own configuration. Tool name, parameters and result fields are unchanged. Hooks in a working-tree folder named `NUL` no longer run or break commits. Git 2.26 or later is required; with older Git every action is refused and the change review is unavailable.
- `ManagePlcGitRepository` 和工作台的变更审查不再运行仓库自己定义的命令。Git 工作区在自身配置（local 或 worktree 范围，含 include）中定义了 `filter.<name>.clean` 或 `.process` 命令、通过配置定义的 hook（`hook.<name>.command`，Git 2.54 起；关闭 hooks 时也会运行），或 Git LFS 扩展（`lfs.extension.<name>.clean`/`.smudge`）、自定义传输程序（`lfs.customtransfer.<name>.path`）或 `lfs.standalonetransferagent`，或是部分克隆（`extensions.partialClone` 或 `remote.<name>.promisor`；缺失的对象会用仓库指定的 upload-pack 或 ssh 命令获取）时，在运行其他 Git 命令之前即拒绝：工具返回 `PRECONDITION_FAILED` 并列出这些键，变更审查保持不可用并显示同样的说明。来自全局或系统配置的过滤器和 hook（用 `git lfs install` 安装的 Git LFS）照常可用；Git 无法读取的配置同样拒绝。这些操作中 Git 不再获取缺失的对象（`GIT_NO_LAZY_FETCH=1`）。读取历史时不再验证签名，仓库本地的 `log.showSignature` 不能再启动它的 `gpg.program`。变更审查现在也忽略仓库本地的 `core.fsmonitor`、hooks、`diff.external` 和 textconv 驱动。两处在 status 和 diff 中都跳过子模块：子模块内部的改动和子模块提交的变化（包括已暂存的）不再列出；索引中含子模块的仓库拒绝 `stage` 和 `commit`（包括预览），因为提交会在每个子模块内按该子模块自己的配置运行 status。工具名称、参数和结果字段不变。工作区中名为 `NUL` 的文件夹里的钩子不再运行，也不再导致提交失败。需要 Git 2.26 或更高版本；更旧的 Git 下所有操作都会被拒绝，变更审查不可用。

## [4.4.1] - 2026-12-11

### Fixed

- V21 Unified HMI tag reads and writes no longer call the `ConfirmationType` getter that made TIA Portal V21 exit (Issue #18, contributed in #19): object reads list it under `failures`, and a read path or tag write request that names `ConfirmationType` on a V21 tag returns `NotSupportedOnVersion` before any property is read, written or journaled, and screen-design writes skip the property and list it under `failed`; other properties and earlier releases are unchanged. `ReadUnifiedObjectProperties` rows now remove readable colours from `excludedComplexProperties` and report colour read errors in `failures`.
- V21 Unified HMI 变量的读写不再调用曾导致 TIA Portal V21 退出的 `ConfirmationType` 读取器（Issue #18，由 #19 贡献）：对象读取把它列在 `failures` 中；读取路径或变量写入请求在 V21 变量上指定 `ConfirmationType` 时返回 `NotSupportedOnVersion`，不读取、不写入任何属性，也不记录写入日志；画面设计写入则跳过该属性并列在 `failed` 中；其他属性和更早版本不变。`ReadUnifiedObjectProperties` 的每行现在把可读的颜色移出 `excludedComplexProperties`，颜色读取错误列在 `failures` 中。
- The Workbench recognises worker registrations in numbered entries (`Entry (1)` and so on) under `AllowList` for every release and also under `16.0\Whitelist` for V16, including when an older entry is still present (Issue #16, contributed in #17).
- 环境检查识别 `AllowList`（各版本）和 `16.0\Whitelist`（V16）中与当前 worker 匹配的编号条目，旧版记录可以与新版记录并存（Issue #16，由 #17 贡献）。

### Security

- The bundled .NET runtime (`runtime/dotnet`) and the System.Text.Json, Microsoft.Extensions.* and companion packages move from 10.0.12 to 10.0.16, which brings in Microsoft's security fixes from .NET 10.0.13 to 10.0.16 (see the [.NET 10.0 release notes](https://github.com/dotnet/core/tree/main/release-notes/10.0)).
- 随包 .NET 运行时（`runtime/dotnet`）以及 System.Text.Json、Microsoft.Extensions.* 和配套包由 10.0.12 升至 10.0.16，包含微软在 .NET 10.0.13 至 10.0.16 中发布的安全修复（见 [.NET 10.0 发布说明](https://github.com/dotnet/core/tree/main/release-notes/10.0)）。

## [4.4.0] - 2026-12-06

### Added

- `AuditEngineeringExports` has an opt-in `preflight` input (and optional `schemaDirectory`) for checking a directory before a batch import: SCL syntax lint, SimaticML fragment XSD against the local PublicAPI schemas, duplicate block names and numbers, and the semantic rules. `data.preflight` gives a verdict per check and lists what was not run. Default output is unchanged.
- `AuditEngineeringExports` 新增可选输入 `preflight`（及可选的 `schemaDirectory`），在批量导入前检查目录：SCL 语法检查、按本机 PublicAPI 架构做 SimaticML 片段 XSD 校验、块名和块号重复、语义规则。`data.preflight` 给出每项检查的结论并列出未运行的部分。默认输出不变。
- The standard package store accepts component libraries (`kind: componentLibrary`): a library part only, block sources as SCL, S7DCL or SimaticML files, or references to a locally installed global library. `ManageStandardPackage` gains `enable` and `disable`, which set whether the AI may use a component library. An invalid package dropped into the user store is listed as invalid and no longer blocks other packages.
- 标准包存储支持组件库包（`kind: componentLibrary`）：只含库部分，块源可为 SCL、S7DCL 或 SimaticML 文件，或引用本机安装的全局库。`ManageStandardPackage` 新增 `enable` 和 `disable`，设置 AI 是否可以使用某个组件库。放入用户存储的无效包会列为无效，不再影响其他包。

### Fixed

- `AnalyzePlcReferences` `stateMachines` caps the transition list at 2,000 rows per machine (`transitionsTruncated`), no longer fails on a state labelled like the diagram's any-state node, folds line breaks in Mermaid labels, and no longer reads time literals, GOTO labels or REGION titles inside a branch as CASE labels. The `state-machine-deadend` rule of `AuditEngineeringExports` uses the same reader.
- `AnalyzePlcReferences` 的 `stateMachines` 每个状态机最多列出 2,000 条转换（超出时 `transitionsTruncated` 为 true），状态标签与图中任意状态节点相同时不再失败，Mermaid 标签中的换行折叠为空格，分支内的时间字面量、GOTO 标号和 REGION 标题不再被当作 CASE 标签。`AuditEngineeringExports` 的 `state-machine-deadend` 规则使用同一读取逻辑。
- SimaticML SCL rendering in the documentation export and `ComparePlcBlockDocuments` keeps jump-label names (GOTO targets and label declarations).
- 文档导出和 `ComparePlcBlockDocuments` 中 SimaticML SCL 的渲染保留跳转标号名（GOTO 目标和标号声明）。
- Call journals, approval previews, error text, diagnostic bundles, rollback evidence and security tool replies now also mask passphrases, cookies, names containing `Pwd`, signing and secret keys and the bare name `sk`; security tool replies drop token and cookie fields. Generation plans saved by an earlier version whose step arguments contain passphrase, cookie or `…Pwd` values must be planned again.
- 调用日志、审批预览、错误文本、诊断包、回滚证据和安全工具回复现在也会遮蔽口令短语（passphrase）、Cookie、名称含 `Pwd` 的字段、签名密钥和机密密钥以及名为 `sk` 的字段；安全工具回复不再包含 token 和 Cookie 字段。旧版本保存的生成计划若步骤参数含 passphrase、Cookie 或 `…Pwd` 值，须重新生成计划。
- Studio version control (map, status, sync) on V16–V21 no longer fails with a missing `TiaMcp.Adapters.Contracts` assembly; the Studio bridge now ships that library, and the release check verifies the dependencies of the bridge adapters.
- V16–V21 上 Studio 的版本控制（映射、状态、同步）不再因缺少 `TiaMcp.Adapters.Contracts` 程序集而失败；Studio 桥接进程现在随附该库，发布检查也会核对桥接适配器的依赖。

## [4.3.0] - 2026-12-05

### Added

- Across all eight releases, `AnalyzePlcReferences` action `stateMachines` lists SCL CASE states and transitions with source lines and a Mermaid diagram for each sequence.
- 八个版本的 `AnalyzePlcReferences` 均支持 `stateMachines`，可列出 SCL CASE 步序的状态、转换及源码行号，并为每个步序生成 Mermaid 状态图。

### Changed

- `DeletePlcTagTable` previews now name unreadable fields. If a tag or constant count is unavailable, the preview labels the displayed counts as lower bounds.
- `DeletePlcTagTable` 预览现在列出未能读取的字段。若无法确定变量数或常量数，预览会说明显示的数量为下限。
- `GetV21EcosystemCatalog` returns 99 entries. 13 new entries cover PLCSIM testing, STL and SCL analysis, WinCC Unified, AutomationML, OPC UA, the PLC Web server API, documentation search and VCI workflows. Entries rechecked on 2026-12-05 carry `checkedAt` and list the tools that cover part of their function. None is marked as natively validated.
- `GetV21EcosystemCatalog` 现返回 99 个条目。新增 13 个条目，涉及 PLCSIM 测试、STL 与 SCL 分析、WinCC Unified、AutomationML、OPC UA、PLC Web 服务器 API、文档检索和 VCI 工作流。2026-12-05 重新核对的条目带 `checkedAt`，并列出部分对应的本项目工具。所有条目均未标为本机原生验证。

### Fixed

- PLCSIM Advanced plant models now write each changed output with a single PLCSIM call. The PROFIdrive model holds ZSW1 bits 4 and 5 while STW1 bit 10 is clear. If the fault cause has been removed, an acknowledgement raised during that interval can clear the fault when PLC control returns, provided the request is still high.
- PLCSIM Advanced 设备模型现在对每个发生变化的输出只调用一次 PLCSIM。STW1 位 10 为 0 时，PROFIdrive 模型保持 ZSW1 位 4 和位 5 的值。若故障原因已消除，在此期间置位的故障确认请求可在 PLC 恢复控制时清除故障，前提是请求仍为高电平。
- `AnalyzePlcReferences` and `AuditEngineeringExports` match PLC symbols without regard to case and keep the spelling of the definition. SCL InOut actuals count as read-write, writes inside FOR, WHILE and REPEAT bodies are classified correctly, and unquoted user-block calls in `.s7dcl` SCL are indexed. Cross-block checks can therefore report new shared-write findings for InOut parameters.
- `AnalyzePlcReferences` 和 `AuditEngineeringExports` 匹配 PLC 符号时不区分大小写，并沿用定义处的写法。SCL 的 InOut 实参计为读写，FOR、WHILE、REPEAT 循环体内的写入可正确识别，`.s7dcl` SCL 中未加引号的用户块调用也会被索引。因此跨块检查可能针对 InOut 参数报告新的共享写入。
- PLCSIM Advanced plant models update ZSW1 as soon as a `fault` step sets or clears a fault. A scenario is reported as over budget only when steps remain unrun. STL analysis accepts German mnemonics, `:P` edge suffixes and absolute instance DBs. Signature comparison checks members nested in inline structs. The Unified JavaScript check finds writes in template expressions, prefix increments and every compound assignment.
- PLCSIM Advanced 设备模型在 `fault` 步骤设置或清除故障后立即更新 ZSW1。只有仍有未执行的步骤时，场景才报告超出时间预算。STL 分析支持德文助记符、`:P` 边沿后缀和绝对地址的背景 DB。签名比较会检查内联结构中的嵌套成员。Unified JavaScript 检查可识别模板表达式中的写入、前置自增自减以及所有复合赋值。
- All XML input is parsed with DTDs prohibited and a size limit. Diagnostic bundles keep release keys, process keys and public key tokens readable, mask every other key, token, password, secret, credential and cookie field, and scrub setting labels and short account names in XML.
- 所有 XML 输入均在禁止 DTD 并限制大小的条件下解析。诊断包保留发行版密钥、进程密钥和公钥令牌的可读性，屏蔽其他所有含 key、token、password、secret、credential、cookie 的字段，并清理 XML 中的设置标签和短账户名。
- The online target allowlist is audited before it is changed or removed, so a failed audit leaves the file unchanged. Input paths refuse DOS device names and links that resolve to a network share; mapped drive letters still work. Update links open only release pages of this project. A changed batch or program import plan returns `PLAN_STALE` whether approval is on or off, and new objects are checked for name and number clashes before the first import. Each PLC tools installer step stops after 300 seconds. Approval credentials are tied to the action and access level.
- 在线目标白名单在修改或删除前先写审计记录，审计失败时原文件保持不变。输入路径拒绝 DOS 设备名和最终指向网络共享的链接，映射的驱动器号仍可使用。更新链接只打开本项目的发布页。批量导入或程序导入的计划发生变化时，无论是否开启审批都返回 `PLAN_STALE`；新建对象会在首次导入前检查名称和编号冲突。PLC 工具安装器每一步最长运行 300 秒。审批凭据与操作和访问级别绑定。

## [4.2.0] - 2026-12-05

### Added

- Across all eight releases, single-step PLCSIM Advanced scenarios can model digital feedback, cylinders, first-order lags,
  integrators and PROFIdrive handshakes. Declare `plantModel.cycleMs` to match the PLC cycle time. Use a `fault` step to inject
  or clear a component fault. `ManagePlcTestLibrary` accepts the same scenarios, and run evidence includes final component states.
- Across all eight releases, `AnalyzePlcReferences` can list tags, user constants, GlobalDBs and top-level DB members without an observed reference (`unusedDefinitions`), and symbols read without an observed write (`readOnlyUnwritten`). Both actions report gaps in the supplied exports.
- 八个版本的 `AnalyzePlcReferences` 均可列出导出中未见引用的变量、用户常量、全局 DB 及其顶层成员（`unusedDefinitions`），以及有读取但未见写入的符号（`readOnlyUnwritten`）。两个动作均返回覆盖范围限制。
- `AnalyzePlcSclSource` reports STL/AWL control flow, addressing risks and matching tag symbols, or flags Classic and browser code in Unified JavaScript. `ComparePlcBlockDocuments` compares interface signatures when either file is `.awl`.
- `AnalyzePlcSclSource` 支持离线分析 STL/AWL 控制流、寻址风险及对应的标签符号，也可提示 Unified JavaScript 中遗留的 Classic 和浏览器代码。`ComparePlcBlockDocuments` 在任一文件为 `.awl` 时比较块接口签名。
- Across all eight releases, `RunPlcSimAdvancedTestScenario` and scenarios saved with `ManagePlcTestLibrary` support `cycles` and `waitUntil`. Single-step scenarios can record tag changes at each cycle, including one-cycle pulses. Default-mode scenarios can poll until the expected values match. Test-library evidence retains the trace.
- `AnalyzePlcReferences` indexes calls and global reads and writes in V20/V21 SIMATIC SD `.s7dcl` exports, with network and file line.
  A matching sibling SimaticML block takes precedence. `AuditEngineeringExports` uses the same index for cross-block checks and reports
  source file lines for SCL state-machine findings in `.s7dcl` networks.
  For external `.scl` files, `failures[].reason` now reads `External SCL source (.scl) is not indexed by this structural query.`
  The `coverage.notRead[].reason` remains `Text SCL/S7DCL is not indexed`.
- `AnalyzePlcReferences` 支持 V20/V21 SIMATIC SD `.s7dcl` 导出的调用及全局读写点，并给出网络号和文件行号。同目录同名块优先采用 SimaticML。
  `AuditEngineeringExports` 的跨块检查复用该索引，`.s7dcl` 中的 SCL 状态机诊断也会定位到源文件行。
  外部 `.scl` 文件的 `failures[].reason` 现为 `External SCL source (.scl) is not indexed by this structural query.`，
  `coverage.notRead[].reason` 仍为 `Text SCL/S7DCL is not indexed`。
- `ImportPlcBlock`, `ImportPlcType` and `ImportPlcTagTable` previews return a plan hash and the state of each replacement target. Pass the hash as `expectedPlanHash` to protect a reviewed import. Workbench approval binds its precheck hash automatically.
  Overwrite previews inspect backup blockers and report them in `recoveryWarning` and `recoverySkipped`. For a blocked target, the hash binds its identity and blocker reason. An unchanged protected or inconsistent block, or a V14 SP1 interface-only SCL block, can still be overwritten with its named backup warning.

### Changed

- The V21 lite `tools/list` fell from 598,997 to 507,111 bytes in the catalog size check, with all 104 tools. The V4 envelope schema lists known error codes and stage states once each. Tool descriptions retain the example lookup, and deprecated path aliases identify their replacements and mutual exclusions.
- PLCSIM Advanced scenarios refuse cycle counts and cycle tracing in default mode. Declared waits over 240 seconds and plans exceeding 200,000 traced cycle reads are rejected before execution. A running scenario that reaches its 240-second budget stops with incomplete evidence.
- PLC block and program directory imports include replacement target states in the batch plan. If a target changes during recovery export, the worker returns `PLAN_STALE` with reason `target-changed` before importing the first file.

## [4.1.2] - 2026-12-04

### Fixed

- The Workbench recognises a firewall rule for a single IPv4 address when Windows reports it as a range with identical endpoints.
- Windows 将单个 IPv4 地址显示为起止相同的范围时，工作台现在能正确识别对应的防火墙规则。
- `DownloadPlc` reports `PRECONDITION_FAILED` when TIA refuses a readable route before download. Its evidence distinguishes an attempted route edit from a confirmed change.
  `DownloadPlc` 在下载前因可读路由被 TIA 拒绝时返回 `PRECONDITION_FAILED`，并分别记录工程侧路由配置尝试和已确认的变更。
- Approval history identifies a target refusal after human approval. Credential fields display and announce the localized label and credential name.
  审批历史区分人工拒绝与批准后由目标拒绝执行。凭据输入框显示并朗读本地化标签和凭据名称。
- The AI call journal shows successful calls with partial data as “OK (limited data)”. The Issues filter counts and shows failed, partially completed and unknown outcomes.
- AI 调用页将成功但数据不完整的调用显示为“成功（信息有限）”。“异常”统计并筛选失败、部分完成和结果未知的调用。
- Opening a journal call by request ID clears the actor filters so the selected call is visible.
- 按请求 ID 打开调用记录时，工作台会清除调用方筛选，以显示对应记录。

## [4.1.1] - 2026-12-04

### Fixed

- `GetDeviceAddressing` and `AnalyzePlcIoList` continue the slot search past hardware items whose order number is empty or not supported, so ET 200SP and on-board IO addresses report the carrying module's slot. Any other read failure still stops at that item as `not-read`.
- A session that closed while its last call was finishing could throw and stay unmarked as ended; it now signals the end before releasing its resources.
- Watch-table entry and catalog device creation now report completed readback when the returned evidence verifies the change.
  `ImportPlcWatchTableOffline` also reports verified table imports, and `ManagePlcProtection` reports verified access-level and master-secret changes.
- `ManagePlcBlockDocuments` reports write stages for imports and marks readback complete when the exported SD documents match.
- `AnalyzePlcReferences` identifies a missing `target` on an `accesses` query as `INVALID_ARGUMENT`. Offline tools that analyze caller input now record when they made no file changes.
- Single and batch SIMATIC SD exports select the next available session directory when the default is occupied. Refusals identify the output parameter.
- PLCSIM Advanced reports how to correct a refused power-on (−28) or run (−14) when the registered instance remains off and its state snapshot is unchanged.
- Classic HMI and motion tools, optional-package tools, and offline tools now require evidence that nothing changed before reporting a write as refused. A missing optional-package worker reply leaves the write outcome unknown.
- `GetOpennessGuidance` and `GetV21EcosystemCatalog` report a damaged bundled JSON file as `RESOURCE_UNAVAILABLE` instead of an argument error.

## [4.1.0] - 2026-12-04

### Added

- Credential parameters accept `workbench:<name>`. Enter the password in the Workbench approval card. Each use requires confirmation, even with write approval off. Remembering it for this Workbench session is optional.
- 凭据参数支持 `workbench:<名称>`。密码在工作台审批卡输入，可选择在本次运行期间记住。每次使用均须人工确认，即使已关闭写入审批。

- `ExportPlcBlockDocuments` and `ExportPlcBlocksDocuments` now export FBD and SCL blocks, including OBs, as SIMATIC SD on V21.
  V20 accepts LAD blocks and DBs (global and instance). Failed batch exports can include TIA's diagnostic in `data.nativeMessage`.
  `ExportPlcBlockDocuments` 和 `ExportPlcBlocksDocuments` 在 V21 可将 FBD 和 SCL 块（含 OB）导出为 SIMATIC SD。
  V20 支持 LAD 块和 DB（全局和实例）。批量导出失败时，`data.nativeMessage` 可返回 TIA 的诊断消息。
- `AuditEngineeringExports` `semanticRules` also checks `multi-assign-coil` (the same output driven by two `=` coils in LAD/FBD) and
  `cross-ob-shared-write` (overlapping global accesses when either call tree writes). Only `ProgramCycle` and `CyclicInterrupt` OB call trees
  are compared. `Startup` and `PullOrPlugOfModules` are excluded. The remaining OB classes, including error OBs, appear in `semanticScope.semanticNotCovered`.
- `AuditEngineeringExports` 的 `semanticRules` 新增 `multi-assign-coil`（LAD/FBD 中同一输出被两个 `=` 线圈驱动）和
  `cross-ob-shared-write`（两个调用树访问重叠的全局操作数，且至少一方写入）。仅比较 `ProgramCycle` 与 `CyclicInterrupt` OB 的调用树。
  `Startup` 和 `PullOrPlugOfModules` 不参与分析，其余 OB 类别（包括错误 OB）列入 `semanticScope.semanticNotCovered`。
- Write results of `ImportPlcBlock`, `ImportPlcType`, `ImportPlcTagTable`, the directory imports, `RepairAndReimportPlcBlock`,
  `CompilePlcSoftware`, `CompilePlcDiagnostics`, `SaveProject` and `DownloadPlc` report `meta.stages`: write, readback, compile,
  save, download and behavior, each as done, failed, partial, unknown, not-done or not-applicable. A stage is done only
  when that call did it, so a successful import still shows compile, save and download as not done.
  `ImportPlcBlock`、`ImportPlcType`、`ImportPlcTagTable`、目录导入、`RepairAndReimportPlcBlock`、`CompilePlcSoftware`、
  `CompilePlcDiagnostics`、`SaveProject` 和 `DownloadPlc` 的写入结果新增 `meta.stages`，分列写入、读回、编译、保存、下载、行为
  各阶段：已做、失败、部分、未知、未做或不适用。只有本次调用做了的阶段才算已做；导入成功时编译、保存和下载仍显示未做。
- Write results of offline engineering tools for PLC software and organisation, alarms, OPC UA, technology objects,
  hardware, drives, safety, security and project services report `meta.stages`. Readback is done only when the result carries
  positive readback evidence. Tools that read back without reporting it show readback as not done.
  Exports, reports, session-only calls and checks report no stages. `SaveProjectCopy` reports the save stage.
  PLC 软件与组织、报警、OPC UA、工艺对象、硬件、驱动、安全、信息安全和项目服务等离线工程写入工具的结果新增 `meta.stages`。
  只有结果中带有肯定的读回证据，读回阶段才算已做。工具读回后未在结果中报告的，读回阶段显示未做。
  导出、报告、仅管理会话的调用和检查不返回阶段。`SaveProjectCopy` 返回保存阶段。
- HMI exchange, SiVArc, classic HMI, Unified HMI and library writes now report `meta.stages`. Unified writes mark readback
  as done only with positive evidence. Every reported property write must verify, and a readback failure keeps the stage at `not-done`.
  Profiled writes refused during version or compatibility checks also report their stages. Reads and previews omit them.
- HMI 交换、SiVArc、经典 HMI、Unified HMI 和库的写入结果新增 `meta.stages`。Unified 写入只有在结果带有肯定证据且报告的每个属性写入都经核对时，
  才将读回标为已完成。读回失败时，该阶段仍为 `not-done`。已定义阶段的写入在版本或兼容性检查中被拒绝时也会返回各阶段。读取和预览省略阶段。
- Online and runtime writes (PLC web variables and operating mode, Unified runtime tags and Open Pipe, PLCSIM Advanced tags,
  online drive functions, data block snapshots), watch-table modify values, station and parameter uploads, project creation
  and multiuser server changes report `meta.stages`. An online write counts as read back only when every written item was verified.
  Simulator lifecycle, test runs, companion tools, loadable files and tool batches report no stages.
- 在线与运行时写入（PLC Web 变量和运行模式、Unified 运行时变量和 Open Pipe、PLCSIM Advanced 变量、在线驱动功能、数据块快照）、监控表修改值、
  站点与参数上传、新建项目和多用户服务器操作的结果新增 `meta.stages`。只有每个写入项都经核对，在线写入的读回阶段才算已做。
  仿真实例生命周期、测试运行、配套工具、可装载文件和工具批处理不返回阶段。
- Compound writes report each step they performed in `meta.stages`: `ImportPlcBlockVerified` (import, document readback, compile),
  `BuildAndImportPlcArtifact` (import, compile), `BuildProjectScaffold` and `ApplyGenerationPlan` (writes, compile, save),
  plus `SeedProjectFromReference`, `RunToolTransaction` and `ImportPlcTagTablesFromDirectory`.
- 复合写入在 `meta.stages` 中分列本次执行的各步骤：`ImportPlcBlockVerified`（导入、文档读回、编译）、`BuildAndImportPlcArtifact`（导入、编译）、
  `BuildProjectScaffold` 和 `ApplyGenerationPlan`（写入、编译、保存），以及 `SeedProjectFromReference`、`RunToolTransaction` 和
  `ImportPlcTagTablesFromDirectory`。
- For an unread write with an unknown outcome, `GetCallResult` now includes `meta.stages` when the tool has a stage profile.
  对于结果未知且尚未读取的写入调用，如果工具已定义阶段，`GetCallResult` 现在会返回 `meta.stages`。
- Canonical batch audit end records now carry the batch’s actual outcome, including `rejected-before-operation` when the plan changes during approval.
  规范批处理的审计结束记录现在保存批处理的实际结果。审批期间计划发生变化时，记录为 `rejected-before-operation`。
- `GetToolUsage` explains the commit and rollback flags for `RunToolTransaction` and when to inspect the project before taking further action.
- `AnalyzePlcIoList` aligns PLC tags with a CPU's registered hardware addresses. It writes an XLSX with station, slot, address, signal, data type, comment, type name and order number, plus three CSVs for conflicts, tags without hardware and hardware without tags. The result identifies unreadable items.
- `GetDeviceAddressing` reports the owner's slot, type identifier, order number and type name for each registered address, with unreadable attributes listed in `ownerNotRead`.
- `TraceTagCauseLive` has a `channel` input: `s7` (default, unchanged) or `plcsimAdvanced`, which reads the gating conditions by
  symbol from a running S7-PLCSIM Advanced instance (`instanceName`), including members of optimized DBs, with no IP address and no
  physical PLC. `ip` is required only for `s7`; the online-target list applies only to `s7`.
  `TraceTagCauseLive` 新增输入 `channel`：`s7`（默认，行为不变）或 `plcsimAdvanced`，后者按符号从运行中的 S7-PLCSIM Advanced 实例
  （`instanceName`）读取门控条件，包括优化 DB 的成员，不需要 IP，也不接触实体 PLC。`ip` 只在 `s7` 时必填；在线目标名单只对 `s7` 生效。
- `AuditEngineeringExports` has an opt-in `semanticRules` input: `stateful-on-temp` (error: timer, counter or edge-detector
  instances or edge memory in Temp) and `state-machine-deadend` (warning for a CASE jump to an undefined state, info for a state
  without exit). Findings carry block, network, line and symbol. Default output is unchanged.
- `AuditEngineeringExports` 新增可选输入 `semanticRules`：`stateful-on-temp`（错误：定时器、计数器、边沿检测实例或边沿存储位放在
  Temp 中）和 `state-machine-deadend`（CASE 跳到未定义状态为警告，状态没有出口为提示）。结果带块、网络、行和符号位置。默认输出不变。
- `ConvertEngineeringTable` kind `dataBlockLayout` writes the absolute address table (`DB10.DBX0.1`, `DB10.DBW2`, ...) of a
  standard-access global DB from its export and UDT exports, offline. Optimized DBs and types whose layout is not certain are refused;
  missing UDTs are listed.
  `ConvertEngineeringTable` 新增 kind `dataBlockLayout`：离线从标准访问全局 DB 的导出及其 UDT 导出生成绝对地址表（`DB10.DBX0.1`、`DB10.DBW2` 等）。
  优化访问 DB 和布局不确定的类型会被拒绝；缺少的 UDT 会列出。
- Added a [Chinese task guide](docs/guides/task-guide.zh-CN.md) with prompts, success criteria, and troubleshooting tables for each task. It includes a read-only check after installation and shows how to diagnose a problem before approving changes in Workbench.
- `AnalyzePlcReferences` adds `accesses`, `writeOnly` and `unresolved` across all eight releases. It indexes tags and top-level global DB members
  from the supplied exports. Global symbol sites identify the block, one-based network number and access direction (`Read`, `Write`, `ReadWrite` or `Unknown`).
- `AnalyzePlcCrossReferences` includes the same classified `referenceSites` and `coverage.notRead` in its embedded `analysis`.
### Changed

- FindTools ranks tools whose name contains the search word as a whole word, and core tools, first,
  and accepts common Chinese engineering terms such as 程序块, 编译 and 变量表.
- FindTools 优先列出名称含整词的工具和常用核心工具，并支持 程序块、编译、变量表 等常用中文工程词。
- The lite tool list is about one quarter of its previous size. Each tool's output schema describes errors generically. Call `GetToolUsage()` for each error code's `details` schema and a short index of examples and reference documents.
  lite 工具清单约缩小到原来的四分之一。每个工具的输出 schema 统一描述错误。不带选择器的 `GetToolUsage()` 列出各错误码的 `details` schema，并返回示例与参考文档的短索引。
  `GetToolUsage()` no longer returns `data.behaviorCapabilities` or the `url`, `sha256` and `lines` fields in `data.matches` rows. Use `RunCapabilitySelfTest` for the capability table and `GetToolUsage(documentId)` for document metadata.
  `GetToolUsage()` 不再返回 `data.behaviorCapabilities`，文档索引 `data.matches` 的各行也不再包含 `url`、`sha256` 和行数 `lines`。通过 `RunCapabilitySelfTest` 获取能力表，通过 `GetToolUsage(documentId)` 获取文档元数据。
- `AnalyzePlcReferences` adds `trace` and `impact` on all eight releases. `trace` follows a symbol through reads and writes in the same network.
  `impact` locates readers and transitive callers by block file and network number.

### Fixed

- `DownloadPlc` retains the redacted native diagnostic when the write outcome is unknown. A failed PLCSIM Advanced `run` keeps the handle
  for a registered instance and reports a missing program when error −52 leaves it stopped. The lifecycle guidance directs users to download
  to the powered-on instance. Booting a folder image is unverified on V21 / PLCSIM 8.0. `CompileDevice` lists the access and confidential-data
  settings required to compile S7-1500 FW V2.9 or later.
- `DownloadPlc` 在写入结果未知时保留脱敏后的原生诊断。PLCSIM Advanced 的 `run` 失败后保留仍注册实例的句柄，若错误 −52 后实例仍处于 Stop，则报告尚未加载程序。
  生命周期说明指引用户向已上电实例下载程序；从文件夹映像启动在 V21 / PLCSIM 8.0 上尚未验证。`CompileDevice` 列出编译 S7-1500 FW V2.9 及以上版本所需的访问级别和机密数据设置。
- The environment page checks the Openness AllowList only for installed TIA Portal releases and recognizes the bundled MCP service
  when it owns the configured port. Copied summaries include evidence under each check that did not pass.
- 环境页仅检查已安装 TIA Portal 版本的 Openness 允许列表，并能识别配置端口上的随包 MCP 服务。复制的摘要会在每个未通过的检查项下列出证据。
- `AnalyzePlcIoList` and `GetDeviceAddressing` take the slot, type name and order number from the nearest hardware item
  with an order number above the address, so onboard IO, ET 200SP and GSD submodules show the rack slot of their module.
  Each registered address names that item and how it was found.
- `AnalyzePlcIoList` 和 `GetDeviceAddressing` 从地址所属对象向上找到最近一个带订货号的硬件项，取它的槽号、型号和订货号。
  板载 IO、ET 200SP 和 GSD 子模块因此显示所在模块的机架槽位，每个注册地址注明取值的硬件项和查找结果。
- An unknown ConnectOnlinePlc or DisconnectOnlinePlc result is settled from one read of the PLC's online state: Online after connect or Offline after disconnect settles as applied, a stable state showing that the transition did not happen settles as not-applied, and the settlement reports the state observed at that time. The host never repeats the transition; R/H targets and calls followed by another online call stay unsettled.
- `ConnectOnlinePlc` 或 `DisconnectOnlinePlc` 结果未知时，宿主读取一次 PLC 在线状态来结算：连接后为 Online、断开后为 Offline 记为已生效，稳定状态表明切换没有发生记为未生效，结算写明当时观察到的状态。宿主从不重发切换；R/H 目标和之后又有在线调用的记录保持未结算。
- If a `ConnectOnlinePlc` or `DisconnectOnlinePlc` call is unsettled or has settled as `applied`, the host now refuses an identical call with `same-call-unsettled` until the caller reads the earlier result with `GetCallResult`.
  若先前的 `ConnectOnlinePlc` 或 `DisconnectOnlinePlc` 尚未结算或已结算为 `applied`，宿主现会以 `same-call-unsettled` 拒绝相同调用，直到调用者用 `GetCallResult` 读取先前的结果。
- Workbench network setup now creates the Windows Firewall rule for the selected address and port. The status check recognizes a single IPv4 address even
  when Windows includes its host mask. Replacing a rule scoped to an application or service preserves other rules with the same name. If Windows rejects the
  replacement, the Workbench attempts to restore the original name and reports the add error even if restoration fails. Retrying setup cleans up temporary
  rules left by an earlier attempt for the same endpoint. Setup errors include the underlying message and the HRESULT for native errors.
  工作台配置网络权限时，现在可为所选地址和端口创建 Windows 防火墙规则。即使 Windows 返回的 IPv4 地址带有主机掩码，工作台也能识别该规则。
  替换限定应用程序或服务的规则时，其他同名规则会保留。如果 Windows 拒绝添加新规则，工作台会尝试恢复原名称；即使恢复失败，也会显示添加规则时的错误。
  重新配置同一地址和端口时，工作台会清理上次遗留的临时规则。配置失败时，工作台会显示具体错误，并为原生错误附上十六进制 HRESULT。
- PLCSIM Advanced and multiuser reads and previews, archive retrieval previews, PLC cross-reference analysis, and worker restart previews are no longer recorded as possible project changes.
  PLCSIM Advanced 和多用户会话的读取与预览、归档恢复预览、PLC 交叉引用分析和工作进程重启预览不再被记录为可能的项目更改。
- `ConnectOnlinePlc` reports a definite failure when the state after GoOnline settles at Offline, NotReachable, Incompatible, or Protected. `DisconnectOnlinePlc` reports a missing online service as a refusal and a refused GoOffline with an unchanged stable state as a failure.
  `ConnectOnlinePlc` 在 GoOnline 后读回 Offline、NotReachable、Incompatible 或 Protected 稳定状态时报确定失败。`DisconnectOnlinePlc` 缺少在线服务时报拒绝，GoOffline 被拒且读回的稳定状态与调用前相同时报失败。
- Read tools and `GetSessionState` retain earlier unsettled-call evidence when the cached project path is invalid. Writes and write previews still require a valid path.
- A busy worker names a timed-out request only while it is still running.
- TIA dialog reports preserve at least 64 Chinese caption characters within the 2048-byte stderr limit.
- When more than 4096 call IDs are unsettled, the host sends the newest 4096 to the worker in their original order.
- `PatchPlcBlockDocument` identifies the change index and the invalid `section` or `memberPath` in its error details.
- Before starting a net48 PLC worker, the host reports an overlong data root and its limit (148 UTF-16 units for the selected data root, 163 for the local application data fallback).
- On V16–V19, an incomplete tag table or type comparison retains the first export refusal during workspace-to-project synchronization.
- The configuration page opens while it detects AI clients and TIA Portal installations in the background. Use **Detect again** to repeat the TIA Portal scan.
  配置页打开时会在后台检测 AI 客户端和 TIA Portal 安装，无需等待。点击“重新检测”可再次检测 TIA Portal 安装。
- 更新切换中断后，下次运行更新器会完成恢复，安装目录保留完整的上一版或已提交的新版。
- After an interrupted update, the next updater run restores the complete previous version or finishes cleanup of the committed new version.
- Across all eight releases, Foundation tool parameters now describe their inputs, and server instructions explain exact paths, typed values and how to apply a preview.
- Every top-level tool parameter now has a description on all eight releases, including device paths, batch calls and PLC block definitions.
- 八个版本的审批卡都显示 `Door_Key`、`TokenCount` 等用户变量的写入值，并按调用日志的敏感名称规则遮蔽所有类型的参数，包括 `customIdentityKey` 和预览令牌 `previewToken`。审批后更改密码、自由文本中的凭据片段或无法解析的 JSON 文本，都会使原审批失效。
- Approval cards on all eight releases show the values written to user tags such as `Door_Key` and `TokenCount`. They use the call log’s
  sensitive-name rule to mask parameters of every type, including `customIdentityKey` and the preview bearer token `previewToken`.
  Changing a password, a credential fragment in free text or unparseable JSON text after approval invalidates the grant.
- Both read-only monitoring planners accept global tag-table names such as `MotorRun` and quoted names such as `"Motor Run"`. Absolute addresses are still rejected.
  只读监视和只读数据提供程序的规划工具均接受变量表中的全局变量名，例如 `MotorRun` 和带引号的 `"Motor Run"`。绝对地址仍会被拒绝。
- PLC batch imports and exports, block-document batches, cross-reference analysis, watch and force table exports, technology object imports and exports, and block-directory imports through `SeedProjectFromReference` accept a unique short PLC name. Ambiguous names require an exact path.
  PLC 批量导入和导出、程序块文档批处理、交叉引用分析、监视表和强制表导出、工艺对象导入和导出，以及通过 `SeedProjectFromReference` 从目录导入程序块，均支持唯一的 PLC 短名称。同名时需要提供精确路径。
- Large `GetToolUsage` entries index their examples and point to the output schema in `tools/list` as needed. If the usage payload still reaches 38,000 characters, it keeps the full input schema, callable example, parameter sources, example IDs and required metadata. Use `GetToolUsage(toolName, exampleId)` to read a full entry. Only `CompareUnifiedGraphicSelections` on V19–V21 exceeds the limit with those fields alone.
  较大的 `GetToolUsage` 条目使用示例索引，并按需提示从 `tools/list` 获取输出架构。如果用法数据仍达到 38,000 字符，条目保留完整的输入架构、可调用的示例、参数来源、示例 ID 和必要的元数据。使用 `GetToolUsage(toolName, exampleId)` 可读取完整条目。仅 V19 至 V21 的 `CompareUnifiedGraphicSelections` 保留这些字段后仍超过该限制。
- Unified HMI writes refused before dispatch or by an unchanged worker reply are reported as refusals, not unknown outcomes.
  Unified HMI 写入在分派前被拒绝，或工作进程回复证明没有变化时，报拒绝而不是结果未知。
- Refusals are reported as definite only with evidence that nothing changed; a refusal without that evidence after a write was issued is reported as an unknown outcome.
  只有证明没有变化的拒绝才报确定结果；写入已发出而没有该证据的拒绝报结果未知。

- On V16–V19, synchronization advises recompiling an inconsistent block when the initial comparison is incomplete and both final
  exports are refused. If synchronization is refused after an incomplete comparison, the object message includes both errors.
  An incomplete final comparison also reports its first export refusal.
- Workbench now fits its startup window to the desktop work area, keeping its 1024 × 640 minimum size on smaller screens.
- On all eight supported releases, `ImportPlcBlockVerified` reports the full path it measured when `evidenceDirectory` exceeds the length limit.

## [4.0.1] - 2026-11-27

The first 4.0 patch release for all eight supported TIA Portal releases. It fixes the two known limitations that 4.0.0 planned for 4.0.1 and a long evidence path in verified import.
Tool names, parameters and result shapes are unchanged. See [v4.0.1](docs/releases/v4.0.1.md).

### Fixed

- On V16–V19, synchronization advises backing up and removing a stale workspace file only when the exports with and without defaults
  both compare successfully and differ from that file. An interrupted export reports its error, and an incomplete comparison advises retrying.
  In the final comparison after synchronization, if neither export succeeds because of an ordinary refusal or a locally disposed
  export proxy, a block observed to be inconsistent still gets recompile advice.
- On V16–V21, `GetVersionControlStatus` returns mapping rows and totals when the workspace root is invalid. V20 and V21 now also
  handle an invalid mapping file path this way, as V16–V19 already did. The summary says the workspace XML files could not be checked
  and `unmappedFiles` is `null`.
- On all eight supported TIA Portal releases, `ImportPlcBlockVerified` returns `INVALID_ARGUMENT` before export or import
  if an evidence file path would reach 260 characters, naming `evidenceDirectory` and its maximum length.

## [4.0.0] - 2026-11-26

The final 4.0 release for all eight supported TIA Portal releases, V14 SP1, V15.1 and V16–V21. It fixes the LOW findings of the rc.8 real-machine re-verification.
GitHub marks it Latest; the 3.3 updater does not offer it. What 4.0 brings over 3.3 is summarized in [v4.0.0](docs/releases/v4.0.0.md).

### Fixed

- `CreateDevice` and `CreateHardwareCatalogDevice` previews and results list `family` only when the caller passed it, so an HMI panel preview no longer shows `S7-1500`.
  The family used for the catalog lookup is unchanged.
- On V16–V21, a synchronization summary distinguishes why objects are not verified. It names inconsistent blocks and says to compile them and synchronize again.
  The advice to back up and remove a stale workspace file remains only for objects whose comparison export differs or cannot prove the content.
- `PatchPlcBlockDocument` with `changes=[]` returns `INVALID_ARGUMENT` that names `changes` and says that at least one change is required.
  Every `minItems` violation names its parameter and the required count; a value that is not an array still reports the type.
- `ConnectProjectToWorkspace` reports a reused existing file as `mapped | reused existing file` and counts it in a new `reused` evidence field, separate from `exportsIssued`.
  When reuses are among the successes, a partial failure says "Some objects were mapped to the workspace."
- The certificate-template hint says the limit is known on S7-1500 FW V2.9 with TIA V17 and later, including V21.
- `GetVersionControlStatus` names mappings that an import or override disconnected, as synchronization already did, and names workspace XML files that no mapping references
  (up to 20 in the message; the new `unmappedFiles` evidence field lists up to 200, `[]` when all are mapped, `null` when the scan was not possible).
  Status lines of duplicate mappings after a reconnect show each mapping's own state instead of repeating the disconnected one.

## [4.0.0-rc.8] - 2026-11-26

VCI connect checks existing workspace files before writing. If another process creates the target during the native TIA write, TIA can overwrite it. Give connect exclusive write access to the workspace until it finishes.

### Fixed

- On V16–V21, `ConnectProjectToWorkspace` never overwrites an existing workspace file with other content. It reuses a file only when the object's official export matches it;
  otherwise it refuses the object before any native write and names the file and the remedy. Previews count such files in `willCompare` and report `wouldRefuse`.
  Connect results and status list a `duplicate mapping` row with the name, file and count when a reconnected object keeps its old disconnected mapping.
- V20/V21 SIMATIC SD overrides treat `LibraryConformanceStatus` and `IsConsistent` as derived state listed in `notCompared`, so plain FB/FC overrides no longer report a false property loss.
  Overrides of library type instances are refused before the write. DB refusals list every attribute that cannot be preserved, and a new-OB refusal says that SD always creates a cycle OB.
- `SetDeviceItemAttribute` previews warn about and block a read-only attribute. `PatchPlcBlockDocument` previews block apply when `exportFile` already exists.
- `ImportPlcBlocksFromDirectory` previews return `data.importOrder` to copy into apply. `CreateDevice` previews list `family` only when the caller passed it.
- Mixed invalid and unknown tool arguments include the declared parameter names. Device creation aliases identify the called tool in the result.
- CloseProject explains when unsaved changes are discarded. CPU settings report the reason for each rejected attribute. A failed boolean CAx export identifies the AML file, its observed presence, and the native log.
- Block compile reports errors from other blocks. Incomplete compiler diagnostics preserve the reported Error state when individual errors cannot be counted.
- Verified readback retains relative Windows evidence paths on Linux. Offline DB manifests accept versioned system types inside expanded UDTs.
- Studio reports an interrupted final content comparison and counts an unconfirmed synchronization once in its failure summary.
- Session recovery now settles calls recorded before the worker learned the TIA process start time. Nested scaffold calls retain evidence of an interrupted write, and worker failures preserve the original request-sent marker.
- `GetCallResult` returns the newest retained ordinary result for a repeated request ID.
- `ImportPlcTagTablesFromDirectory` reports `canApply=false` when no files match. Hardware catalog paging can advance past large descriptions on earlier pages.
- Saving an existing PLC test case without overwrite now returns `PRECONDITION_FAILED` and identifies `overwrite`. Online target settings can be replaced while another reader finishes reading the previous list.
- PLCSIM Advanced registration describes `cpuType` using simulator enum names.
- Verified PLC imports compare XML attributes on restored leaf elements and identify block mismatches in the supplemental None export.
  PLC document comparisons distinguish inherited members from a declared member named `Base`, including inheritance at the top of a section.
- `ListTechnologyObjects` explains when inconsistent objects lack compiled metadata. `DecodePlcSimaticMl` includes the sanitised decoder refusal in its message.
  The LAD builder rejects TCON, TDISCON, TSEND, TRCV, TUSEND, TURCV, RDREC and WRREC as user FC/FB calls.
- `DeletePlcTagTable` names user and system constants in previews and deletion reports. A failed block move now reports an `unknown` outcome when it leaves behind target groups it created.
  Legacy safety compilation sanitises connection-loss diagnostics. `EnsureUnifiedHmiButtonAction` specifies when it checks the target tag.
- Seed manifests now refuse directory overrides outside `referenceDir` and reject device paths before resolving them.
  The refusal identifies a junction or symbolic link in the root or a seed directory.
- Failed Unified tag imports check the paths of groups and tables as well as exported tag files before reporting that nothing changed.
  Failed library version imports also compare dependency versions, including those in other library folders.
- B5 write failures, including unsupported-operation replies, report an unknown outcome when mutation evidence is missing or unreadable.
  Unified event and dynamization reads and previews return the apply parameter `previewToken` alongside `token`.
- Multiuser lock-state and security property errors identify the caller's input. Library releases identify invalid `newVersion` values,
  and library comparison paths use the name on the side where the object exists.
- SiVArc definition operations require V21. Missing or unloadable engineering options identify the installation to check.
- The Workbench read-only version-control notice identifies the MCP service in English and Chinese and displays unrecognized release keys.
  The title bar and About icons are decorative for accessibility, and the high-contrast outline follows the tile corners.
- Worker recovery retries a refused project bind on the attached worker. Closing with discard releases the binding if TIA cannot confirm project absence.
- The installation readiness guard now lists worker-backed test and reporting tools explicitly. All `ManagePlcTestLibrary` actions operate on local files.
- An unreachable S7 watch-table target reports `PRECONDITION_FAILED` with condition `plc-online`.
  When TIA refuses an alarm text-list export because the list is missing, execution is reported as completed if no file was written.
  If the target may have changed, the export outcome remains unknown.
- The alarm text-list master-copy refusal identifies the required global library. Block-comparison examples use neutral revision names.
- Environment checks without an available action have an empty action label.

## [4.0.0-rc.7] - 2026-11-25

### Fixed

- On all eight releases, verified PLC block import now accepts either spelling of an empty XML element, such as `<Member></Member>` and `<Member />`.
  This fixes false readback mismatches and misleading member names in difference reports. Significant whitespace and attributes still participate in comparison.
  Explicit empty end tags can change document fingerprints, declaration fingerprints and the derived preview token compared with rc.6.
  Preview tokens belong to the running worker session. Run a fresh preview after upgrading.
- The write guard emits denials before masking audit arguments and bounds free-text scans. Tool responses remove password and key values while preserving HMI authorization settings and PLC protection metadata.
- V16–V19 VCI status reads refresh the mapping first. When V17–V19 refuse a refresh, the tools report TIA's stored comparison. Apply skips a stored Equal only after a matching SimaticML export.
  Status and sync rows retain the refusal in `refreshMessage` when TIA supplies a known state. An inconclusive fallback keeps the refresh diagnostic unless the read fails fatally.
  MCP and the Workbench qualify stored Equal results.
  `unverifiedEqual` counts them even when status rows are filtered. Post-edit freshness on V16–V19 awaits VM verification.
  If an edited object reads Equal, check the workspace file for the edit before treating it as exported.
- When `GenerateBlocksFromExternalSource` fails on an invalid source, the error message includes the Siemens compiler diagnostic with sensitive details masked.
- V20/V21 SIMATIC SD imports check the declared block and refuse replacements that would lose OB classification or DB protection settings.
  Consistent replacements retain a SimaticML backup. A verified property difference after import reports failure with recovery evidence.
  The GlobalDB document import tools now explain why they refuse overwrite.
- `CreateDevice` and `CreateHardwareDevice` identify their catalog fields in `INVALID_ARGUMENT` errors. When rows share an article number and version,
  the error explains how to pass the exact `typeIdentifier`. Unsupported variants have a separate refusal. `CreateHardwareCatalogDevice` names its `keyword` field.
  An incompatible Unified panel version returns `PRECONDITION_FAILED` with the selected and required versions.
  `SetDeviceItemAttribute` names the read-only attribute and its access mode.
- Workbench restore now applies the same check to mapped SD blocks. Preview identifies each refusal and its reason.
  Restore reports a failure for verified property loss and an unknown outcome when the post-write read fails.
  Attributes with unsupported value types appear in `notCompared`. Their presence leaves `propertiesPreserved` unset or null on success.
- V16/V17 connect writes missing XML before creating a mapping and reuses an existing file only after an official export matches its contents.
  Disconnected mappings carry a recovery warning and leave the batch incomplete.
- V16–V19 verify a stored Equal after a refused refresh. Status and preview identify the pending files. Apply compares official SimaticML exports,
  rechecks the workspace hash before a native write and records the comparison result separately when TIA writes a changed, stable file. Workbench also reports unknown comparisons.

## [4.0.0-rc.6] - 2026-11-25

### Changed

- The Workbench, its launchers and the updater share a cobalt application icon. Approval notifications use it in the tray and retain their warning balloon.
- The `SetDeviceAddress` description of `startAddress` says that it selects the current start address. Examples for `SetDeviceAddress`,
  `ImportPlcBlocksFromDirectory` and `CreatePlcInstanceDb` follow the recorded calls.

### Fixed

- Immediately before a verified PLC block import, apply now reads the target group's block names once under the existing exclusive access.
  If the native import throws, a binding check, matching group names and a full export matching the original block (including dates)
  let the same session report the Siemens refusal as a completed failure. An unreadable inventory leaves the refusal unknown.
- Expanded UDT members, including inherited members, now keep their owning section and full path. Even one expanded instance changes the
  paths in `ComparePlcBlockDocuments` and the document diff in `RenderPlcVisualDiff`, the per-section counts in `ExtractPlcBlockMetrics`,
  and the interface tables in `RenderPlcBlockDocument`, `GeneratePlcDocumentation` and the Studio block document view.
- Verified PLC block imports with a returned compiler error now report `COMPILE_ERRORS`, retain the original backup and identify the target for cleanup.
- `ComparePlcBlockDocuments` now compares expanded instances of the same UDT by their full member paths. The rc.5 limitation also affected
  V14 SP1, V15.1 and V16. A duplicate within one instance identifies the ambiguous member and the affected document.
- Verified PLC block import now recognizes empty titles and comments added to hand-written networks and verifies restored block settings across both export styles.
- Verified import no longer reports a match when an unexpanded UDT member keeps old non-default values in a nested UDT, the false match listed
  in the 4.0.0-rc.5 limitations. After a compile that removed a UDT expansion, it makes one additional standard export and compares the members.
- A verified import mismatch names the changed member instead of a neighbouring UDT member when the standard export shows it.
- `ListPlcBlocks` no longer repeats the parameter name in the page-size error, and labelled diagnostics that contain credentials are masked.
- Hardware setter failures retain the Siemens reason, and AML export failures preserve severity labels while masking sensitive details.
  Creating a duplicate PLC software unit or renaming a device group to an existing name reports a precondition failure.

## [4.0.0-rc.5] - 2026-11-25

### Fixed

- Hardware and PLC creation, tag imports and workspace creation now report a definite refusal when a fresh read verifies the attempted write left the target unchanged.
  Compound operations retain evidence of earlier changes. Download results distinguish an unissued transfer, an earlier route change and an issued transfer.
- SetDeviceItemIoAddress now says the updated address could not be read back and identifies how to verify it. The warning preserves the native setter’s result.
- Single PLC tag, constant and table creations and single tag-table imports report the Siemens reason when fresh readback proves an issued call failed.
- Software and unit compile results retain the native state and counts when individual diagnostics cannot be read. Interrupted safety writes retain an unknown outcome.
  A batch stopped by a stale first source file reports that execution never started.
- Tool usage examples now cover every registered parameter, show release-specific CPU and panel catalog choices, and identify the
  exported PLC block XML, localized HMI table, existing connection and workspace directory required by the corresponding calls.
  The examples distinguish previews from execution, preserve tool-specific units and bounds, and cite the release and run row for verified calls.
- PLC alarm and OPC UA imports preserve documented native refusals. Safety attribute updates use the stored value to verify refusals.
  Batch results identify an item refused before dispatch and retain any earlier completed items.
- Batch exports and seed imports retain completed items when a later step fails. PLC, HMI, and hardware writes report an unknown outcome when
  native changes cannot be verified. CPU settings report the requested and actual values for attributes that TIA normalizes.
- Offline document tools identify unreadable inputs and name the output to inspect when a PLC report or build fails after file creation.
- PLC block patches accept full nested UDT member paths and reject a path that selects different members under its two supported spellings.
  Edit capabilities identify which listed members have a patchable start value and retain the read-only listing for library-connected documents.
- DB start-value table imports reuse one member lookup across all rows. PLC builds report cancellation and refused prerequisites before native import
  with the generated file path. Offline write failures retain the sanitized cause alongside the output to inspect.
- Verified block import accepts empty title and comment entries that TIA adds during re-export. Populated block texts and
  interface changes still produce a readback mismatch.
- Integer range errors name the field and its allowed bounds, including the 1..100 page size for `ListPlcBlocks`.
- `ExportDeviceAml` now reports `NATIVE_OPERATION_FAILED` when CAx returns `false`.
  The call is settled. The response identifies the native log and the path where a partial AML file may remain.
- On V17–V21, both PLC compile tools report access denied when a safety offline login fails and TIA confirms the session is logged off.
  Compilation never starts after a failed login. Both compile tools and the standalone `ManagePlcSafety` login read the session state once
  after a login error and attempt logoff if the session is logged on or its state cannot be read. A lost connection ends further native calls.
- Verified PLC block imports now compare the original candidate with a standard export when the full readback differs.
  Verification checks restored settings and explicit member attributes against the full readback while allowing timestamps and memory lengths to change.
- `ConnectProjectToWorkspace` now reports a refused export as a definite failure when a fresh lookup finds no mapping and the workspace files are unchanged.
  Mixed results report the mapped and failed counts, with the native refusal reason on each failed item.
  The older XML export path also reports an unknown outcome when a snapshot encounters a reparse point, exceeds 10,000 entries,
  or detects a new unrelated file.

## [4.0.0-rc.4] - 2026-11-24

### Changed

- Workbench AI activity now appears in a timed notification. A persistent card lists pending prefills and offers confirmation or clearing.
  Dismissing it keeps the field markers available. The summary returns on page changes or when options close.
  A separate warning reports when the AI control channel is unavailable. Persistent notifications return as space opens in the stack.

- Agent shows pending approvals, searchable decision history and AI calls in one toolbar.
  The call filter menu shows how many source and release filters are active and supports keyboard navigation.
  The wide call inspector shows the target and wrapped response envelope beside the table.
- Audit verification reports progress after each record and can be cancelled within a single chain.
  A broken chain links to its record from the toolbar and the persistent notification.
- Runtime logs keep multiline entries together, show warning and error counts, and support copying individual entries or the filtered list.
- MCP Server shows local hosts in both transports, offers a private IPv4 adapter picker and copies the current endpoint or STDIO command.
- AI Clients groups the catalogue by installation status and previews the actual JSON or TOML for each selected file.
  In narrow windows, the write action stays at the bottom while the catalogue and preview scroll.
- Environment shows findings beside a redacted, copyable system summary and provides diagnostic export alongside recheck.

- Project documents use a single toolbar and full-width source, interface and tag views. The file bar copies source, ladder logic summaries and displayed XML.
  A pending block review opens its matching approval request. The compile view puts diagnostics beside inspection rules.
  Atlas generation reports progress in the floating task card and results in notifications.
- Git / VCI shows mapped files beside their diff. Synchronization results include elapsed time, with workspace and mapping tools in the options drawer.
- Workbench notifications stack above the status bar. Environment findings and lost TIA sessions stay visible until dismissed.
  A disconnected session shows a read-only snapshot indicator and offers process rescanning and logs.
- The status-bar approval button switches ordinary writes between manual approval and auto-approval. The local approval channel must be available.
- Settings opens over the current page. Save errors appear immediately above the dialog. Ctrl+, toggles the centred dialog, which opens on Appearance & language. Safety & approval, Storage & logs, and About & updates have separate sections.
  Each storage directory offers a copy-path button. The command palette opens Download options.
- The workbench now opens at 1360 × 812.

### Fixed

- Cancelling an audit verification no longer shows the previous result.
- Selected call rows and broken audit rows no longer shift their content.
- Background events such as a lost session no longer close Settings. An arriving approval request still closes Settings and focuses the request.
- In narrow windows, the AI Clients tab order follows the visual order.
- Git / VCI dry-run counts use preview wording.
- The AI activity notification stays visible when three persistent notifications are shown.
- When a dialog closes, the page restores exactly the enabled state it had before, and its bindings keep working.

## [4.0.0-rc.3] - 2026-11-23

### Changed

- **Breaking change for callers.** To apply a `ManageTechnologyObject` deletion after preview, pass `action="delete"`, `dryRun=false`,
  `confirm=true` and the exact bound project file in `expectedProjectFile`.

### Fixed

- Verified DB import compares compiled UDT members with their declarations and reports readback differences. Offline symbol manifests keep the UDT reference.
- On V14 SP1, V15.1 and V16, `CompilePlcSoftware` and `CompilePlcDiagnostics` refuse a supplied safety password with `UNSUPPORTED_CAPABILITY`
  before approval or worker dispatch, in both preview and apply.
- Tool and parameter descriptions refer to tools registered on the selected release.
- Input errors identify missing directories by parameter and report the allowed ranges for invalid comparison arguments. When an unknown key precedes
  an invalid declared field, the error identifies that field. Unknown-key diagnostics list accepted parameter names and keep the supplied key private.
- Corrected the rc.2 export guidance. A missing output parent is refused before dispatch. Exporting outside the output root requires
  approval when write approval is on and proceeds when it is off.
### Fixed

- Workbench Logs gives Copy, Clear and Export diagnostics distinct access keys. The project menu names the rules it opens, and advanced connection options run checks on the Environment page.
- Version control explains session read access and supported releases. Audit shows how to verify the chain before the first check.
- Saving an empty online-target list can block every target or remove address restrictions. When replacing a damaged list,
  the confirmation offers only Deny all targets and Cancel.
- Workbench reading columns now stay centred as the window, navigation panes and scrollbars change width.
- Environment checks show actionable failures and one worker-file summary across all eight releases. First-connection help stays available on the Environment page and no longer raises an attention badge. Diagnostic exports on the Logs page retain the first-connection and per-release findings.
- Maximized Workbench windows keep their caption controls and status bar inside the screen. The status bar hides the participant separator when there is no participant text.

## [4.0.0-rc.2] - 2026-11-23

### Changed

- Workbench AI settings list which operations run without confirmation when write approval is off and which still require approval.
- The [repository](https://github.com/asckye/automation-engineering-workbench) moved. Old links redirect to the new address.
- On all eight releases, tools that would start the PLC worker are refused before Workbench approval when the TIA Openness environment isn't ready.
  They return `RESOURCE_UNAVAILABLE` with condition `tia-openness-environment`, the cause and the fix. Previews and file-only operations remain available.
- **Breaking:** `CheckProductUpdate` reports a GitHub rate limit (HTTP 403 or 429) as `RESOURCE_UNAVAILABLE` instead of `NATIVE_OPERATION_FAILED`, and keeps the
  external cause.
- The update check follows release API redirects only to GitHub HTTPS hosts and checks certificate revocation.
- Tool descriptions name only the tools available on the selected release. Paged catalog and guidance results keep the source completeness of the whole result.
- `GetToolUsage` keeps the `BuildAndImportPlcArtifact` example on the first page and serves its full input contract across later usage pages.
- **Breaking:** The host refuses an `--http-prefix` with a wildcard address such as `0.0.0.0` or a public address at startup. Loopback, private,
  link-local and carrier-grade NAT (CGNAT) addresses remain allowed.
- **Breaking:** AI calls refuse UNC and device paths (`\\server\share`, `\\?\`, `\\.\`) for input files before the server opens them. Use a local path or a
  mapped drive letter. Project, output and repository paths are unaffected.
- An overwrite import is refused before the native import, with condition `backup-unavailable`, when a possible backup fails or the target's state can't
  be read. Inconsistent, know-how-protected and V14 SP1 interface-only SCL targets still overwrite with a reasoned `BACKUP_SKIPPED` warning.
- A write is refused before dispatch when its audit start record can't be written; reads keep working. Turning approval off is refused when its audit
  record can't be written, and turning it on still works.
- A compile call that carries a safety (F-) program password needs Workbench approval like a write, with the password redacted on the card. A plain
  compile still runs without approval.
- Audit records of HTTP calls include the client's remote address.
- The Workbench detects a second instance, writes its settings atomically and turns AI control off when the settings file is damaged.
- The Workbench approval click guard re-arms whenever the request under the buttons changes, so a click that started earlier can't act on a new request.
- The diagnostic bundle masks Windows user names and user profile paths, leaves out project content by default and shows a preview before it is written.
- The updater verifies the staged package before it replaces files, retries briefly when a file is locked and writes an update log.

### Removed

- **Breaking:** `ManageCfcChartProtection` is no longer registered on any release, and direct calls are refused. Every action was already refused on V18–V21,
  where chart protection calls could end TIA. The V18, V19, V20 and V21 catalogs now list 402, 478, 499 and 518 tools.

### Fixed

- `ManagePlcSimAdvancedInstance` returns `NOT_FOUND` and identifies `instanceName` when an action requires an instance that is unregistered.
- `GetPlcWatchTableCurrentValuesReadOnly` returns `PROJECT_NOT_BOUND` without a bound project, `NOT_FOUND` for a missing PLC or watch table,
  and `UNSUPPORTED_CAPABILITY` when the release cannot enumerate entries or the API exposes no readable current value.
- Below V17, `MonitorPlcWatchTableS7` reports partial completeness because the release cannot enumerate watch table entries.
- `PreviewToolBatch` returns `INVALID_ARGUMENT` at the item's confirmation field when a forwarded write lacks the confirmation required on apply.
- `ShowWorkbenchCall` returns `NOT_FOUND` when no call matches. Completed batches have their own request IDs in Calls.
- `UploadStationFromPlc` returns `NOT_FOUND` when the address precheck fails and reports known targets from the selected transfer route.
  On V19 and later, a target listed only by the download provider still requires an exact match from the network scan before upload.
- `AnalyzePlcReferences` in `callers` mode returns `TARGET_AMBIGUOUS` with candidate export paths when a block name matches multiple files.
- `ExportDeviceAml` refuses a missing output parent before the worker call. An export outside the output root requires approval when write approval is on
  and proceeds when it is off.
- `ManageHardwareUtilities` `exportOpcUa` reports a definite native failure, such as an uncompiled PLC, with the native cause and file evidence instead of
  `OUTCOME_UNKNOWN`.
- On V14 SP1, `ImportPlcBlockVerified` verifies a compiled DB against the referenced UDT declaration from the bound PLC's type groups.
  A UDT change between preview and apply is refused before import.
- A refused existence probe no longer settles a later uncertain create of the same object.
- `ManagePlcProtection` `setAccessLevel` reaches the worker after approval with the reviewed arguments. Protection refusals name the missing input before
  dispatch.
- Transfer-area and network-plan previews refuse fields and types that the selected release doesn't support, and name the field.
- `ImportHmiTagTable` previews refuse a missing HMI device. `GetHmiProgramInfo` refuses PLC software.
- SiVArc rule refusals name the requested action. Hardware and SiVArc examples returned by `GetToolUsage` match the selected release.
- S7 live reads with mixed addresses keep their order, read the valid items and report an error for each invalid address. An invalid bit offset is refused
  before target access.
- Technology-object directory export refusals name the object and the reason. Directory imports name a missing input directory, and `importOrder` errors name
  the parameter.
- `PlugDeviceItem` without a version reports the catalog lookup and the installed versions. Device network info keeps successful attribute reads,
  and a missing hardware attribute names the attribute and target.
- An empty library folder path reads the library root, and root changes are refused. Library overviews report nested read errors as incomplete data.
- `WritePlcWebVars` refuses an apply without `confirmWrite: true` before the preview instead of previewing silently.
- Release manifest, runbook and handoff tools refuse a missing or malformed suite report before writing. Runbook commands use the session's release.
- `GenerateAcceptanceReport` includes the bound project tree without requesting a connection. `GenerateErrorReport` writes both files to the requested
  directory.
- Unified Runtime tools report a missing local pipe as `PRECONDITION_FAILED` before dispatch. A busy or failing Open Pipe again shows a readable message.
- `DeletePlcBlock` previews recommend a backup tool that is registered on the selected release. Library probes, reuse plans and machine templates follow the
  session's release.
- An exception after a write may have been dispatched, for example from an inner tool of `ApplyGenerationPlan`, returns `OUTCOME_UNKNOWN` instead of a
  not-started or read-only result.
- Approval cards show control and bidirectional characters in project-derived text escaped. Project data and written values are unchanged.
- User-supplied XML files are read with DTDs prohibited.
- Background Workbench crashes are logged with a diagnostic ID. The call drawer masks fields declared as credentials.
- `GetEnvironmentDiagnostics` uses the release display names, such as V15.1 instead of V15. `GetOpennessCompatibility` reports the known-issue
  links and native cross-reference availability of the selected release.
- `ValidateAutomationContext` returns `NOT_FOUND` naming the parameter when the expected PLC or HMI software isn't found.
- `ManageTechnologyObject` `setParameter` refuses a read-only parameter at preview when the API exposes writability. `ConfigureMotionHardwareConnection`
  connect previews list the requested bit addresses.
- `GetExportContent` reports partial completeness while another page is available.
- OPC UA, PSC and AML export failures report the target file in `data.filePath` and whether a partial file may have been written. Remove a partial file
  before retrying.
- `ImportHmiScreensFromDirectory` and `ImportHmiTagTablesFromDirectory` report each file's pre-import refusal. A single invalid screen XML returns
  `INVALID_ARGUMENT` and leaves the request settled. Confirmed imports followed by refusals return a partial result.
- `ImportPlcBlocksFromDirectory`, `ImportPlcProgramFromDirectory` and `ImportTechnologyObjectsFromDirectory` distinguish preparation failures from
  unconfirmed native imports. Their partial results count confirmed files.
- A dispatched import without confirmation returns `OUTCOME_UNKNOWN`. Classic HMI directory imports and `ImportPlcTagTablesFromDirectory` stop at that
  file and report the remaining matching files as not attempted.

## [4.0.0-rc.1] - 2026-11-22

### Changed

- PLC syslog server creation is preview-only on V19–V21. Add the server in the CPU properties. The V21 process exited during native creation.
- When TIA refuses a named Unified tag or script module import because the signature is unavailable, the tool reports the refusal and explains how to import by directory. Tag safety exports now pass an absolute directory on .NET Framework.

- On V20/V21, `GetSessionState` reports the binding identity before the first worker status reply. A cached identity is marked `identityStatus: "cached"`. Invalid arguments return `INVALID_ARGUMENT` before admission.
- File-output calls identify a missing parent directory with the shared `output-parent-missing` condition. Global-library inventory rows report individual field failures in a `readErrors` object.
- Paging reserves about 110 more characters for envelope metadata, so a response near the former cutoff may need another page.
- Native-message redaction covers recognized credential fields and values available to the call. Unlabelled secrets supplied by external software can still appear in diagnostic text.

- V21 enables native PLC and Unified cross-reference queries by default. The Workbench switch and environment opt-in have been removed, including `switches.nativeCrossReferences` in `GetSessionState`. Delete previews still require `crossReferences=true` to query. V21 real-machine confirmation is pending.

- PUT/GET inspection and configuration prefer the CPU when a station mirrors its attribute. Both tools accept an optional exact `itemPath`.
- Release-specific tool guidance describes unavailable actions and their API requirements. `GetToolUsage` names the selected release when a tool is unregistered.
- `ExportTechnologyObjectsToDirectory` now previews and executes one `ExportTechnologyObject` per inventory entry. Grouped objects require V19 or later. An uncertain export is tracked by the batch request ID.
- `ConnectPortal` reports the previous owner's `leaseState` and lists `unsettledRequests` with their request ID and origin. Reconnecting preserves requests already held by the session.

- Development host and worker discovery now uses the FoundationHost and PlcWorker build directories. The version diagnostic recognizes all eight supported releases and gives the matching FoundationHost command when a sibling is missing.
- On all eight releases, ported tools check capability before TIA readiness. Without a TIA installation, `GetSessionState` returns `PRECONDITION_FAILED` and leaves a cold worker stopped. `--public-api` selects worker assemblies, and readiness checks the TIA installation separately.
- On V14 SP1 through V19, an explicit status read now leaves a cold bundled worker stopped if it cannot find the installation’s Openness API files. The doctor’s Openness check uses installation evidence on all eight releases.
- `GetToolUsage` applies V4 field names to index and example-library requests on every release. Named full-engine examples outside the ported usage path now report `summary` for the reply’s message on V20 and V21, matching earlier releases. Caller argument names are preserved.

- Ported tools on V14 SP1, V15.1, V16, V17, V18, V19, V20 and V21 share a Workbench approval and result path. Replies include `meta.behaviorPolicy` and identify unverified behavior with `UNVERIFIED_BEHAVIOR`, including early approval refusals.
- V19 now returns the V20/V21 argument diagnostics for Unified inputs that repeat an object key.
- On V20 and V21, ported calls include `RECOVERY_GUIDANCE` from the Foundation host. A refused `SetUnifiedGlobalScript` create request also reports `APPROVAL_DISABLED` when Workbench approval is disabled. `ManagePlcExternalSources` reports `UNSUPPORTED_CAPABILITY` for unknown actions on both releases and for `renameGroup` on V20.

### Added

- V4 tool results report host `meta.elapsedMs` on success and failure across all eight releases. Time spent waiting for a Workbench decision appears separately in `meta.approvalWaitMs`. Calls with timed worker replies also report the total worker processing time in `meta.workerElapsedMs`. After a call detaches, `GetCallResult` returns the original call’s timing.

### Removed

- **Breaking:** The HTTP transport no longer uses a shared access key, and the local DPAPI secret vault has been removed (ADR 0035). LAN HTTP connects without a key again, so use it only on a trusted network. A `vault:<name>` credential reference is refused before any TIA call; supply the value directly. The Workbench key and vault settings are gone.
- Turning Workbench write approval off no longer asks for a typed confirmation word. Destructive confirmations for physical PLC downloads and deletions are unchanged.

### Fixed

- An untyped HMI write failure now reports `OUTCOME_UNKNOWN`. Typed pre-write refusals retain their invalid argument, precondition or missing-target code.
- A disconnected write journal now reports an unknown outcome for a returned failure even when its entry list is empty.
- The PLC tag update example previews a comment edit. A successful update preview reports an explicitly bound address or constant value. CAx diagnostics redact file URIs and preserve HTTP and HTTPS URLs.
- Classic HMI creation lets TIA assign the device name. Device attribute inspection accepts an omitted name filter.
- Environment diagnostics check the selected release's PublicAPI directory and DLL. Generation planning reads article and firmware from the CPU on text-tree releases.
- Tag and constant updates apply `addressOrValue` and reject conflicting properties. V14 SP1 SCL inspection identifies interface-only exports.
- Offline symbol manifests accept Siemens Interface v2–v5, including V16 GlobalDB exports.
- V16 now refuses PLC alarm text list and instance text XLSX exports that could terminate TIA on an empty PLC. Both imports remain available. A failed V16 instance text import retains an unknown outcome.
- A call that loses its TIA process reports the lost session immediately. Writes retain `OUTCOME_UNKNOWN`. The same host session can list processes or select a new portal while the previous project is unavailable.
- A missing HMI target returns `NOT_FOUND` before operation. An unsuccessful CAx import reports the returned failure, possible device changes and bounded diagnostics.
- A verified PLC import with mismatching readback retains its recovery file relative to the evidence directory. OPC UA model generation reports the failing phase and whether the output file exists.

- V14 SP1 SCL moves and incomplete block XML imports are refused before source deletion or overwrite. Offline patches warn about incomplete SCL XML. Verified PLC imports compare schema-ordered block attributes while retaining member and network order.
- Port and motion connections, reflected attribute writes and device-user changes compare fresh native state after a refusal. Empty library type selections and reflected writes to read-only attributes are refused during preview.
- Hardware connection and network-domain changes, custom role creation, library archive, and PLC imports distinguish completed writes from unavailable readback. The warning includes the readback phase and redacted native diagnostic. Verified PLC import retains the original backup when compilation is needed to verify content.
- `ManagePlcBlockDocuments` reports `OUTCOME_UNKNOWN` when it can read the target group after import and finds an imported block name missing. If the lookup itself throws an ordinary read error, the completed write carries an `INCOMPLETE_DATA` warning.
- In worker failure evidence, the host includes `previousType` in `cleanupRequired` rows so operators can identify the type needed for manual restoration. It omits `previousValue` from these rows because the value can contain secrets.
- All callers of `HmiReadPolicy` treat `CommunicationObjectFaultedException` and `CommunicationObjectAbortedException` as connection loss. More writes can therefore report `OUTCOME_UNKNOWN` when the channel fails during verification.
- Device permissions, transfer areas, syslog servers, library type deletion and Unified tag import use post-failure evidence to identify unchanged targets. Unknown writes retain native diagnostics, including AutomationML import messages and device counts. PLC syslog creation checks that logging is enabled during preview and apply.
- Project transactions report confirmed rollback for their inner calls. OPC UA interface changes verify the Enabled setting, missing PLC groups report the lookup failure, and workspace mapping distinguishes format-query refusals from attempted exports.
- Block and group compiles report all distinct nonempty paths from the first two compiler message levels. If TIA reports paths and none matches the selected PLC's device, device-item or software name, the compile returns `compile-scope-mismatch`. Block diagnostics attribute errors to the numbered block and retain the wider native transcript and totals.
- PLC Markdown and Mermaid documentation mark normally closed contacts. The published LAD rung example uses the verified first network. Rising and falling contacts in rung requests return `edge-contact-unverified` pending a validated V21 export.
- `SeedProjectFromReference` requires a manifest or a seedable XML file and lists planned files with SHA-256 hashes in preview.
- V19–V21 Unified graphic selection pages can be passed directly to the offline comparison. V21 Safety Validation forwards the supplied group path to all five operations.
- Workbench state and project-selection refusals identify the caller session and whether it is selected. Global library archive help explains that TIA does not append a file extension.
- `MovePlcBlockToGroup` creates missing groups before exporting and deleting the source. A failed move reports verified restoration or retains the target groups and blocks for inspection when recovery is uncertain.
- `ImportPlcWatchTableOffline` preserves the native import diagnostic and reports an unchanged project when readback confirms all attempted tables are absent.
- `GetSessionState` keeps the identity status of the bound process when a write outcome becomes unknown. It lists each unknown target call once, including a PLC test-library run that stopped on an uncertain case. If the bound TIA process exits, its calls move to `settled` with outcome `process-exited`. `GetCallResult` explains that the write effect is still unknown. Unread writes keep their save warning and replay guard.
- On V20, PLC group rename and device service refusals identify the missing API. On V20 and V21, `GenerateSivarc` checks HMI connections before preview or generation.
- `GenerateSivarc` identifies a selected device that lacks HMI software. `SetUnifiedRuntimeSettings` reports each unknown change key as a JSON Pointer.
- PLC watch-table reads report the missing table at `/watchTableName`. S7 monitor addresses accept an explicit BOOL on DB bits.
- `GetDeviceItemTree` lists overlapping hardware children once. `GetPlcBlockHierarchy` returns each block's name, type, programming language and number.
- Validation identifies declared fields in combined argument names, invalid tag-table import filters and Unified scalar or event edits. Named HMI object lookup errors include the requested step.
- Unified button scripts accept readback with normalized line endings. Absolute HMI tag binding uses the same requested address for writing and verification when the caller supplies only `plcTag`.
- Watch-table export plan hashes normalize the output directory spelling. Force-table previews report their planned table count.
- Project generation accepts the bound Unicode project path with either Windows separator and identifies the failing field or plan limit. Offline planning preserves the submitted spelling of an existing project path.
- Hardware I/O address writes and canonical PLC group creation and tag updates accept confirmation tied to a reviewed preview and project.
- Unified runtime settings return the apply parameter `previewToken` alongside `token` and document the fully qualified V21 tag optimization field.
- Large hardware catalog searches and PLC type export previews support paging. Oversized tool usage responses provide an index with individually retrievable examples.
- V20 PLC document exports accept code-only native results. Tag-table export collisions identify the occupied destination, and program-directory imports accept either Windows separator in `expectedProjectFile`.
- Library, certificate, drive and HMI lookup failures identify the requested object or prerequisite. Workbench navigation identifies the bound MCP project when the local Workbench has no selection.
- Table conversion reports a missing output directory as `PRECONDITION_FAILED` and preserves the column names. HMI input paths distinguish a JSON control character from a sharing violation, and Unified screen previews list only the requested screen fields.
- Corrected release-specific SiVArc, CFC, HMI, library, PLC import and network discovery examples returned by `GetToolUsage`. The SiVArc definition examples show a root FC to bind. Classic HMI popup and template operations accept absolute paths such as `/Popup_1` and import into the folder named by the path.
- V21 `ManageSivarcScreenLayout` previews both actions by default. Export preview leaves the output path untouched. Import preview lists the current screen items that the layout file would replace. Apply requires `allowRemoveScreenItems: true` when the screen contains items or its inventory cannot be read. The result reports item counts, removals and additions when both inventories are readable.
- `CallTool` journal records now use the target operation and its preview arguments to report whether the call requested a write.
- `GetPlcPutGetAccess` and `SetPlcPutGetAccess` recognize the documented Boolean attribute on CPU device items that expose it (V15.1–V21).
- `GetPlcBlockFingerprints` and `GeneratePlcLoadableFile` report `PRECONDITION_FAILED` with condition `service-not-provided` when the CPU does not supply the registered service. The result identifies the CPU and the owners searched. Loadable-file previews check the service before the output path.
- A missing parent directory for native adapter output returns `PRECONDITION_FAILED` with the path parameter. Other host offline tools report `INVALID_ARGUMENT` for a caller-supplied output path whose parent is missing. A technology-object create rejected for an unavailable type/version reports `technology-type-version-unavailable` after verified rollback.
- `AnalyzeHmiTemplateReference` reads the items and PLC bindings in the shipped HMI screens, identifies empty screens and excludes alarm-class files from screen counts.
- `ImportPlcBlockVerified` 在写入前拒绝过期的预览令牌，返回 `preview-stale` 和三个用于核对的哈希。普通块创建被拒后，若回读确认块不存在，返回原生原因；批次保留此前已导入的块。
- 安全激活测试的预览接受组路径数组。未尝试上线时返回路由拒绝原因。已返回的 worker 调用遇到后续状态读取失败时保留原结果，并附状态警告。
- Unified 空变量表和空脚本模块导出返回零个文件。PLC 块文档导入成功且已确认目标存在后，验证导出抛错以警告返回。硬件 AML 和 SiVArc 的未知结果保留可用的原生诊断。
- `ImportTechnologyObject` 在预览和执行前验证 XML 的对象类型。标准传输区和 SINUMERIK 归档的预览会检查所选硬件。PLC 告警实例文本导入或块编号设置抛错后，可用的回读证据会随原生错误返回。

## [4.0.0-beta.6] - 2026-11-18

### Added
- Classic PLC pattern library: seven V21-only LAD rung candidates use distinct DB/FC number pairs 9101–9107; replace occupied numbers before import. Each FC binds one global state DB; a second independent control requires copies of both with new names, numbers and updated DB references. TON/TOF/TP use independent OnTime/OffTime/PulseTime settings and SCL-aligned output names. All 14 LAD evidence cells remain NOT RUN; offline builder and fragment-XSD checks do not unlock serving.
- `GetApprovalStatus` reports session-local pending approvals, the latest 16 decisions, approval policy, online-target entries and vault names on all eight releases without taking the Openness lane. Only a person in the Workbench can decide approvals.
- Workbench settings add online-target and secret-vault editors, plus online-write plan lifetime. Secret values are entered in a password box and are never read back into the editor. Invalid target files require confirmed replacement, concurrent list changes refuse saves, and secret replacement/removal requires confirmation; empty secret values are refused.
- TIA-BATCH-5a: GetToolUsage adds V19–V21 Unified alarm/tag Excel review workflows with paged rows, per-row PLC binding review and ApplyToolBatch writes; native acceptance NOT RUN.
- Classic PLC pattern library: add star-delta, cylinder timeout, station sequence, separate S7-1200/S7-1500 Modbus RTU sources and an S7-1500 MC_Power source. All six new SCL variants remain unserved: manual names/versions are unverified and all 72 new native evidence cells are NOT RUN.
- `BuildPlcLadFcBlock` V21 rung candidates add TON/TOF/TP, CTU/CTD/CTUD with global instances and user FC/FB calls with named pins and ENO chaining. Counter auxiliary inputs are explicit; unused timer/counter outputs use OpenCon. V21 imported and compiled the timer/counter example; the full set still awaits native acceptance.
- Host project presets now constrain bound identities and rebinding targets before writes; PLC presets cover explicitly reviewed `softwarePath`, `plc` and `plcSoftwarePath` selectors across domains. Equal normalized preset inputs are accepted, preserving generation and Workbench calls; project presets resolve final filesystem paths and long names.
- Harden PLC presets for library instantiation targets; review nested software selectors and refuse unpinnable Software/Device reflection writes before approval.
- Enforced host presets: `--preset-project-file` binds declared `expectedProjectFile` inputs and `--preset-plc-software` binds `softwarePath` on PLC tools. Preset fields disappear from schemas and examples; a conflicting value is refused before dispatch. `GetSessionState` reports the active values.
- All eight releases add opt-in `stripVolatile` to PLC block, type and tag-table XML exports, including bounded block/type/tag-table batches. It fixes the DocumentInfo timestamp and installed-product list while preserving import identities; default exports retain native bytes. Batch inventory hashes now bind this setting and require a fresh preview. `GetToolUsage` adds `sequence/compile-export-commit` with separate compile, export and Git commit review. Native import acceptance is NOT RUN.
- V21 `BuildPlcLadFcBlock` accepts compact `rung` networks: contacts, global-memory edges, typed comparisons, OR groups, shared-prefix fan-out (a contact at the start of a fan-out branch is refused until verified on TIA), coil/set/reset and MOVE with ENO chaining, global constants and indexed component paths. Existing `call` XML stays byte-identical. Candidate-only; full native import and compile acceptance is pending.
- Classic PLC pattern library (served after real-machine import and compile): six SCL candidates with an evidence gate across all eight releases and both CPU families. All candidates remain unserved pending verification.
- TIA-BATCH-4: ConvertEngineeringTable adds global DB start-value CSV/XLSX editing and verified-import handoff; validate lossless typed literals, refuse new type defaults/empty resets and constant/bulk values, and retain original CSV/XLSX error rows.
- `ExportPlcTestReport` exports JUnit, FAT/SAT and reproduction reports; `tia test report` reads stored runs and returns CI exit codes on all eight releases (Test Suite selections V17+, system V18+, test sets V20+).
- `ManagePlcTestLibrary` stores validated PLC scenario and Test Suite selections and reads run history on all eight releases; execution of Test Suite entries requires V17+, system tests V18+, and application test sets V20+.
- `RunPlcTestLibrary` adds one approved sequential batch run with plan binding, persistent history, JUnit and stable exit codes on all eight releases; Test Suite entries require V17+, system tests V18+, and application test sets V20+. Native acceptance is NOT RUN.
- Secondary project records retain the holding TIA PID and process start time across worker recovery. Disconnect requires closing the reference while that holder is alive; an exited or replaced holder clears the record without starting TIA. Closing on another TIA refuses and keeps the record; exact-path absence on the same holder clears it without reporting a close. Secondary projects cannot become the active binding, and offline comparison accepts full project paths to distinguish same-name copies.
- `OpenProject(openMode: "secondary")` and `CloseProject(secondaryProjectFile: ...)` open and close one worker-owned read-only reference project on V15.1–V21 while preserving the primary binding. Close the reference explicitly before closing the primary; no implicit save. `GetProjectInfo` reports `isPrimary`, and `GetSessionState` reports the open reference file. Native acceptance is NOT RUN.
- `GetToolUsage` adds `sequence/secondary-project-compare` on V15.1–V21 and `sequence/project-overview` on all eight releases, covering project identity, the device/software tree and read-only batches of PLC blocks, tag tables and HMI screens.

### Changed
- `BuildPlcLadFcBlock` gains internal formats and per-release XSD tests for V14 SP1–V21; public registration and outputReleaseKey remain V21-only pending each release's native import and compile acceptance. V14 SP1 refuses indexed components. Timer PT rejects LTime constants, Output/InOut call pins require symbols, and call descriptions now identify the supported V21 rung outputs and reserved instruction names.
- All eight releases share tool and action admission by API availability, including unknown-action refusal. Block-document rendering and comparison accept native block paths on all eight releases; safety compilation passwords require V17+. V20 library document import admits the documented inactive-culture options, retaining project-library and basename checks. Native acceptance is NOT RUN.
- All eight releases use shared worker sessions, extended supervisor status and native host observations. Reading worker status or previewing a restart keeps a cold worker stopped; observation tool names come from the session's actual roster.
- V14 SP1–V19 clients now receive binding generation from the worker's cached binding and `previousGenerations` in supervisor status. Calls after `DisconnectPortal` no longer implicitly respawn the worker; ordinary worker calls add one managed status round trip.
- `ExportTechnologyObject` supports V14 SP1–V21 with the same preview, project/hash confirmation and offline guards; native acceptance remains NOT RUN. Seed HMI imports use the shared worker route on all eight releases. New generation records use PLC fingerprints from V15.1, while existing witnesses keep their stored kind; V14 SP1 keeps modified dates. `GetOpennessCompatibility` no longer returns the unused `v20OptionWrappersCompiled` field.
- **Breaking:** every `SetUnifiedGlobalScript` execution, including existing `action=update` callers, now requires the preview's `expectedPlanHash` and absolute `expectedProjectFile` in addition to `previewToken`.
- Refresh the 32 bundled Siemens Openness guides to upstream `6aa3650` and serve their V21 reference scope in `GetToolUsage` and `GetOpennessGuidance`; comparison and read-only batch tools link to the relevant guide topics.
- `RunPlcCompanionTool mode=run` is refused before approval or companion startup whenever an online-target list is configured, including empty, invalid or unreadable lists, because companion arguments cannot be restricted to listed hosts. `catalog`/`help` remain available; missing lists retain the existing execution behavior.
- S7 live reads, live watch/causal tools, S7 Web API reads/writes and OPC UA live reads now obey `online-targets.settings` on all eight releases (live watch tables from V15.1) before approval, worker dispatch or channel creation. With a configured list, hosts must be listed IPv4 literals; DNS names and IPv6 are refused without resolving them. Missing lists retain existing runtime address behavior.
- Add `ExportPlcTagTables` on all eight releases for previewed, bounded recursive exports of root and user-group tables; optional software-unit scope on V16–V21. Native acceptance NOT RUN.
- CSV protects formula-leading text and decodes it on import. XLSX writes deterministic inline strings, decodes overlapping OOXML escapes
  and limits decompressed bytes and shared strings (64 Mi logical characters). Named outputs are unique and stable. Table errors retain their file context.
  The rows format keeps leading and interior empty rows and trims trailing ones. PLC tag tables skip empty rows. MachineCsv retains its CSV bytes,
  parser and generic inputPath errors. The converter refuses U+FEFF, NUL and XML-invalid characters.
- TIA-BATCH-3: Add offline ConvertEngineeringTable for PLC tag-table XML/CSV/XLSX merge round trips and flat-row table export/paged reads.
- V19–V21 `GetUnifiedRuntimeSettings` and `SetUnifiedRuntimeSettings` support exact dotted nested scalar fields for OPC UA, login, diagnostics, reporting and resources; V20 adds telemetry, UPSS and tag settings, and V21 adds tag optimization and exclusive operation. Native acceptance is NOT RUN.

- **Breaking:** every `SetUnifiedRuntimeSettings` execution now requires the preview's `expectedPlanHash` and `expectedProjectFile` alongside `previewToken`. The undocumented generic write path through `RuntimeSettings` is withdrawn from `SetUnifiedObjectProperties` and `SetUnifiedMultilingualProperty`; use `SetUnifiedRuntimeSettings` with capture/restore and readback.
- DownloadPlc previews and approval cards identify physical versus PLCSIM targets, with a localized physical PLC warning naming the address. Physical execution requires `confirmPhysicalTarget=true`.
- ConnectOnlinePlc and DownloadPlc report only active matching local IPv4 adapters, excluding VPN and loopback inventory, and warn when no active adapter shares the target subnet. Routed networks and PLCSIM Softbus remain possible; no reachability probe is sent.
- GetToolUsage includes compile/save/preview/execute sequences for PLCSIM and physical downloads, with release API compatibility notes.

- Non-preview ONLINE-WRITE calls require Workbench approval even with approval switched off, except the three PLCSIM-only tools and DownloadPlc with an explicitly named PLCSIM virtual adapter or PLCSIM/Softbus interface, no overlapping non-PLCSIM subnet in any adapter state, and either a matching running PLCSIM Advanced instance address or an exclusive PLCSIM adapter subnet with a contiguous mask of /8 or narrower. Instance IPs are read from the controllerIP array; malformed rows provide no evidence. An empty interface is always physical because automatic routing can reach a real PLC through a gateway. The interface or instance address alone cannot establish simulation; the worker independently requires physical-target confirmation.
- DownloadPlc refuses unsaved or known inconsistent projects; compile and explicitly save first. Unknown consistency is reported. Online write preview plans expire after 15 minutes by default, configurable locally through `onlinePlanLifetimeSeconds` in approval.settings; expired execution returns PLAN_STALE. Repeating a preview past half its lifetime issues a fresh hash and deadline without extending the original plan.
- All eight releases use the `foundation` audit and approval host label; existing `engine` audit logs remain verifiable. Behavior disclosure now follows the same ledger rule on every release: unaccepted families carry `behaviorPolicy=current`, `UNVERIFIED_BEHAVIOR` and a matching description suffix, including V20/V21 ported tools.
- `ApplyToolBatch` fills missing plan bindings from each item's stored preview; PLC tag-table imports and Unified tag creation now support the batch route.
- **Breaking:** `ConnectOnlinePlc` requires an explicit IPv4 `ipAddress`; `DownloadPlc` and `UploadDeviceParameters` require an explicit IPv4 `targetIpAddress`, including previews. Openness online targets obey the optional `online-targets.settings` address/CIDR allow-list; invalid or unreadable lists fail closed and an empty list denies all targets. MCP cannot write the list or `secrets.vault`. Use the Workbench editors to manage both. `ConnectOnlinePlc` is removed from V14 SP1; V15.1–V20 apply the supplied address before connecting and V21 uses the address overload.
- `RenderPlcVisualDiff` adds `data.interfaceDifferences` with member field changes across all eight releases. Remanence compares raw attribute text and presence; omitted Accessibility/Informative defaults still normalize as equal. `ComparePlcBlockDocuments.identicalAfterNormalization` includes raw Remanence and other member traits, start values, comments and subelement start values when both documents are XML. Mixed-format comparisons exclude start values; same-format comparisons retain them.
- `ImportPlcBlockDocuments` on V20/V21 accepts the block and member resource attributes in the V21 export fixtures, UTF-8 block identifiers, quoted primitive member names, and typed start-value assignments directly after `END_VAR`. Refused tokens identify their line and `importPath`; `BEGIN` sections remain refused.
- `ShowObjectInEditor` supports watch/force tables from V15.1 and device/network/topology views on all eight releases. `ManageTestSuiteCase.showInEditor` opens without approval; other actions retain their existing policy.
- `ShowObjectInEditor` is a UI operation: no approval, opens directly by default, and does not change the project. PLC writing sequences open the written objects for the engineer when TIA Portal has a user interface.
- Tool descriptions now state per-release availability: snapshot read/export on V15.1–V21 and value actions only on V21; compilation simulation flag from V16 and virtual-PLC flag from V19. No behaviour change.
- Unified V19–V21 adds connection/tag-table deletion and alarm multilingual texts; V21 graphic lists remain import-only for creation. Incompatible change: every `ManageUnifiedEngineeringObject` execution, including existing actions, now requires the preview's `expectedPlanHash` and absolute `expectedProjectFile`; use `ApplyToolBatch` for multiple alarms.
- `ManageHardwareObject` adds V18+ `changeType` and project subnet creation/deletion on all eight releases; incompatible change: every execution, including existing delete/move/copy actions, now requires `expectedPlanHash` and `expectedProjectFile` from a matching preview, while `devicePath` is optional for subnet actions.
- `ManageLibraryMasterCopy` and `ManageLibraryTypeVersion` add previewed project instantiation from master copies and released block/Classic screen versions across all eight releases; PLC copy/path modes require V20+. Incompatible change: every mutating action of both tools now requires the same preview's `expectedPlanHash` and `expectedProjectFile`.
- `CompilePlcSoftware` and `CompilePlcDiagnostics` add exact block/group and V16–V21 standard unit scopes with read-only `compilable` previews, retaining software defaults and existing confirmation, project, offline and Safety guards. Scoped native acceptance is NOT RUN.
- V15.1–V21 add empty watch-table creation and offline force-table import/export. Incompatible: all `ManagePlcTableEntries` mutations and `ImportPlcWatchTableOffline` executions now require the preview `expectedPlanHash` and `expectedProjectFile`; `ExportPlcWatchTablesToDirectory tableKind=force` retains the existing ordered batch preview, confirmation, project/hash binding and one batch approval.
- PLC and HMI object paths now display Chinese, spaces and other names readably, escaping only path separators, percent signs and control characters. Previously fully encoded paths remain accepted as input. Plan and inventory hashes change for affected names; previews created before this change are refused with a hash mismatch and must be regenerated.

### Fixed
- `GetSessionState` reports `identityStatus` `disconnected` after `DisconnectPortal`, consistent with the cleared process and project fields, on all eight releases.
- `GetSessionState` keeps the full session data and presets after unknown outcomes on all eight releases. Disconnect survives a worker reset and clears when an explicit attach, isolated startup or scaffold reconnect establishes a connection. Bridged late results report the actual tool name.
- V19–V21 `SetUnifiedGlobalScript` keeps allow-listed facts in `error.details.evidence` after a failed import or readback.
  These can include the last phase, native return value and cleanup details.
- BETA6-FIX: emit explicit DInt types for LAD array indices and allow `GetToolUsage` to retrieve the maintained `rung` and `rung-boxes` examples. V21 imported the first five incremental networks; the final fan-out failed, and its new refusal awaits native retesting.
- BETA6-FIX: library instantiation previews inspect system types without reading the unavailable `PlcSystemTypeGroup.Groups` member. Three V21 previews passed on retest; instantiation was not executed.
- PLC test history retains unreadable or invalid run rows and writes UTC timestamps with three millisecond digits; JUnit replaces characters forbidden by XML 1.0 with U+FFFD.
- On TIA Portal V20, `ListSivarcBlockDefinitions`, `ManageSivarcBlockDefinition`, `ResolveSivarcExpression` and `UpgradeSivarcDefinitions` refuse every block type, action and preview before native dispatch with `UNSUPPORTED_CAPABILITY`, preventing the SiVArc provider crash. Read refusals keep `writeOutcomeUnknown:false`; V21 and other releases retain their behavior.
- Online target IPv4 addresses reject octets with leading zeros before approval, preventing different numeric interpretations by the policy and TIA. Reading a missing online-target list creates no directories or lock files, non-address tools do not load it, and administrative list saves report audit failures to the caller.
- PLC visual comparison preserves raw Remanence differences, including `Classic` versus `SetInIDB` and an explicit value versus no attribute. Mixed SimaticML/SCL/S7DCL comparisons do not compare start values because literal forms, array initializers and nested assignments differ across formats. S7DCL admission rejects non-ASCII whitespace, including line separators in comments; staging accepts UTF-8 without BOM for Unicode block identifiers. Empty or whitespace-only native summaries fall back to syntax lines.
- Native document import syntax lines now reach the error message and `details.nativeMessage`. `DB_Example.s7dcl` is an ASCII file without a BOM containing primitive declarations without inline initializers; its language example again lists `ImportPlcBlockDocuments` and states the exact validation limit.

### Known issues in beta.6

-  V19–V21 refuse `SetUnifiedGlobalScript action=create` execution pending real TIA verification. Create the module in TIA, then preview and apply `action=update`.
- Native rejections from `ImportPlcBlock`, `ImportPlcProgramFromDirectory`, `InvokeObject` with `SetAttribute`, and `ConnectOnlinePlc` can still report `OUTCOME_UNKNOWN`. Inspect the target before retrying. The correction is planned for the RC.

## [4.0.0-beta.5] - 2026-11-16

### Added
- Explicitly declared credential parameters accept `vault:<name>` references backed by a DPAPI CurrentUser secret vault. Every resolving call requires Workbench approval naming its destination. Previews keep references and Web previews skip login; execution resolves credentials at dispatch and scrubs native echoes. The Workbench editor follows in TIA-SAFE Part 4.
- `PatchPlcBlockDocument` adds `setMemberComment` for DB, FB/FC interface and UDT members across all eight releases. UDT member comments are imported without verification.

### Changed
- Beta.5 removes `meta.requiresSessionReset` and the `SESSION_RESET_REQUIRED` error code across all eight releases as a hard cut under ADR 0001; `schemaVersion` stays 4. Read `meta.outcome` for each call and `GetSessionState.unsettled` for unconfirmed writes. Inspect the target before repeating an unknown write; never replay it automatically.
- Typed V4 results rename `data.requiresSessionReset` to `data.outcomeUnknown` for device add, document import and export, batch export, batch document import and export, external-source tools and special export; batch import keeps only `data.nativeOutcomeUnknown`, with all values unchanged.
- `GetUnifiedGraphicSelection` writes its public tool name at the top level and in new page scopes on V19–V21. `CompareUnifiedGraphicSelections` accepts both the new label and the legacy label in saved pages, including comparisons between old and new snapshots.
- Across all eight releases, `GetDeviceItemNetworkInfo` reports complete reads and names its attribute-name heuristic in `data.selection`; unreadable attributes retain their names and make the read partial with `INCOMPLETE_DATA`, while enumeration and portal-loss failures report `read-failed`.
- Across all eight releases, `GetHardwareFeatures` reports `present:null` with a reason for unprobed features, sets `dataComplete` from probe results and page coverage, and names the connected release's API in its scope.
- Unified HMI replies omit null DTO members while retaining false, zero and empty strings on V19–V21.
- `GetUnifiedGraphicSelection` moves `records` and `nextCursor` under `data.page`, retaining the page accepted by `CompareUnifiedGraphicSelections`, on V19–V21.
- Unified script, tag-definition, screen-branch, library and faceplate migration pages and request-failure records name their public tools in `scope.tool` and failure paths on V19–V21.
- `ProbeHardwareHmiConnectionWhitelistedServices` displays public engineering types instead of implementation types across all eight releases.
- Generic write previews report `targetVerified:false` and state that the cached target identity has not been verified, on all eight releases where each tool is registered.
- Generic read-only invocations, including `ManageOnlineDriveFunctions` read actions, report `readOnlyInvocation:true` on all eight releases where each tool is registered.
- `WritePlcWebVars` and `SetPlcWebOperatingMode` previews retain their online login and current-value reads and disclose `contactedDevice:true` on all eight releases.
- `CompileDevice` now defaults to a preview on all eight releases. Existing callers must pass `dryRun:false` with the preview's `expectedPlanHash` and exact bound `expectedProjectFile` to compile.
- `ImportTechnologyObjectsFromDirectory` defaults to `overwrite:false` on V16–V21; replacing existing technology objects requires `overwrite:true`.
- Across all eight releases, `PreviewToolBatch` adds `data.previewToken` with the same value as `data.token`; `token` remains available until 5.0.
- `EnsureUnifiedHmiTag.hmiDataType` and `BindUnifiedHmiTagDynamization.dataType` default to empty on V19–V21. Symbolic tags use the type supplied by TIA; absolute tags still default to Bool. Dynamization dataType, plcTag and address are optional expected values compared after binding, because those API properties are read-only.
- Unified colour conversion and write verification also accept `0xAARRGGBB`; the theme schema keeps its existing `0x` format.
- `PlanOnlineReadOnlyMonitoring` / `PlanOnlineReadOnlyDataProvider` refusals change from `PRECONDITION_FAILED` with condition `plc-operation` to `INVALID_ARGUMENT` with parameter `tagPaths`, `mode`, `provider` or `options`. Online planning accepts ordinary and quoted PLC member names and applies intent filtering to provider options.
- ASCII SCL files omit the BOM for tool import. Other text retains UTF-8 BOM and includes manual TIA import instructions. Replies add the metadata fields `encoding` and `importableByTool`.
- Capped member lists report `totalMembers` and `truncated`. FindTools reports `matchingCount` and page ranges. Type and library lists report truncation, PLC scope paging uses the expected count, and plant objects and transfer areas compute completeness from the returned page and read failures.

### Fixed
- Executed results omit preview `targetVerified` and preview scope text; scope returned by native execution is preserved.
- `ALREADY_EXISTS` reports a declared JSON pointer in `details.target`, or null when no catalog can verify the parameter.
- The network planner accepts an empty `subnetType` as the default. Unsupported subnet-type refusals include the same `allowedValues` on preview and apply.
- `ManageHardwareUtilities` refuses a wrong item before any write on both preview and apply, identifying `/itemPath`.
- `GeneratePlcSourceFromBlocks` advises re-saving generated source as ASCII without a BOM before planning or importing it; the import byte rule is unchanged.
- Native diagnostics redact scoped one-character secrets only as whole tokens, including their JSON-escaped and URL-encoded forms, while preserving embedded ordinary characters and escaped text.
- `SearchHardwareCatalog.limit` declares its existing 1–100 range in the input schema on V18–V21.
- `ManageTechnologyObject.typeIdentifier` describes technology-object identifiers such as `TO_PositioningAxis` across all eight releases.
- Across all eight releases, a missing `GetDeviceItemNetworkInfo` target returns `NOT_FOUND` on `/deviceItemPath`; an unbound host or worker project returns `PROJECT_NOT_BOUND`.
- Across all eight releases where registered, missing-target refusals identify a known declared parameter with a JSON pointer in `details.target`; unknown or undeclared parameters keep a null target.
- Across all eight releases, adapter argument refusals identify the canonical field supplied by the caller.
- Across all eight releases, batch admission refusals identify `/operations/<i>/name` and explain that the tool lacks a dry-run preview or batch permission, or is a batch or orchestration tool.
- All 17 tools that use the offline analysis runner refuse before any write and retain actionable reasons and declared parameter pointers (all eight releases where registered; CWC on V17–V21). Unused template replacement keys stay private.
- `RunPlcCompanionTool` identifies missing working directories and unavailable companion runtimes, with setup guidance, across all eight releases.
- External-source ASCII refusals explain how to re-save without a BOM across all eight releases; the existing byte check is unchanged.
- `RetrieveProjectArchive` on V15.1–V21 reports open projects/sessions as `PRECONDITION_FAILED` and an existing destination as `ALREADY_EXISTS`.
  A disconnected portal returns `PRECONDITION_FAILED` with condition `portal-connected`. File and argument refusals identify `archivePath` or `destinationDirectory` before retrieval starts.
- `CreateProject` and `OpenProject` refusals name the requested operation on all eight releases.
- Existing-project generation planning accepts equivalent project paths with forward slashes and different casing on all eight releases.
- `DeletePlcTagTable`, `DeletePlcBlock` and `DeletePlcType` summaries use `Warning:` for unavailable cross-references and unverified deletion across all eight releases. Tag-table replies also separate tag counts and use a plain HMI-binding warning in `nextActions`.
- `ExportPlcProDiagInfo` and `ManagePlcSupervision` preconditions identify `prodiag` on V17–V21; Classic HMI and motion preconditions identify `classic-hmi` and `motion` across all eight releases, including their `-before-write` conditions.
- HMI, hardware, library and optional-package scalar dates use ISO 8601 round-trip strings across all eight releases, preserving fractional seconds, UTC `Z`, local offsets and unspecified timezone values.
- On all eight releases, read-only `InvokeObject` and `InvokeService` calls preserve the requested `dryRun` value and report `readOnlyInvocation:true` when the read runs.
- On all eight releases, `EnsureSubnet` previews reject unsupported subnet types before issuing a plan hash, using the existing native type rule.
- Runtime channel failures retain the redacted first-line native reason in per-item errors and `details.nativeMessage` across all eight releases.
- S7 Web API tools report `safety.connected` from the current HTTPS exchange and only claim `safety.certificateValidated` after a response with certificate checks enabled; disconnected calls report a null validation status on all eight releases.
- Hardware argument refusals explain missing scopes, participants, channel identities, attributes and port partners, with declared parameter pointers on all eight releases where registered.
- Hardware adapter refusals use declared path names on all eight releases where registered, including V21 communication interfaces with multiple nodes.
- `EnsureSubnet` apply rejects an unknown `subnetType` as `INVALID_ARGUMENT` on `/subnetType` on all eight releases, listing the accepted types before taking edit access.
- The example project name in tool descriptions and guidance is now `ExampleProject`.
- `PreviewToolCall` precautions name the compile step for the tool's domain and include Windows Openness group changes for session tools.
- Canonical printed device paths and arrays of names containing `/` on the seven string device entries now resolve.
- Ambiguous device paths return `TARGET_AMBIGUOUS` with `details.candidates` instead of choosing a device or failing without a reason.
- Missing array device paths return `NOT_FOUND` with `details.target` and up to 20 candidates in the message.
- STDIO writes each JSON-RPC message with its newline as one serialized frame. Cancellation during a session notification can no longer join it to the following reply.
- Known unchanged worker refusals consistently report `NOT_FOUND`, `INVALID_ARGUMENT`, `ALREADY_EXISTS` or `UNSUPPORTED_CAPABILITY`
  across all eight releases and tool families, with the redacted native reason. Writes that may have changed the target remain `OUTCOME_UNKNOWN`.
  Missing PLC objects, watch tables, CPU settings targets and PLCSIM Advanced instances now report `NOT_FOUND`;
  an unsaved project archive and a missing Teamcenter connection report `PRECONDITION_FAILED`.
  Missing hardware devices, groups and items also report `NOT_FOUND`, and device deletion verifies absence through typed lookup failures.
- Argument refusals separate unknown, missing and invalid fields while keeping undeclared keys private and retaining JSON pointers and expected types.
  Precondition and optional-package refusals retain their safe native reason; batch import explains that `regexName` matches file names including `.xml`.
- Optional settlement reads use a separate request identity and a 5-second budget. Each worker rebind attempts one eligible entry, rotating remaining entries on later rebinds. External-source import settles only when the requested basename is present. Project-text export settles only when its target file is absent.
- Unknown `ExportProjectTexts` calls now retain a write digest in the unsettled list and produce `UNSETTLED_CALLS` warnings on `SaveProject` and `SaveProjectCopy`.
- Eligible unknown writes now settle through definite read-back on the existing worker lane, or after worker rebind. The original result stays `OUTCOME_UNKNOWN`; `data.settlement` and `sessionState.settled` report the evidence. Settled calls stop save warnings, and `not-applied` releases the identical-write guard. Ambiguous reads, compile and overwrite imports remain unsettled; writes are never replayed.
- Native failures retain the redacted first-line reason and `error.innererror` with the worker's short exception type,
  HResult and request correlation ID. `GetNativeInvocationLog` accepts `diagnosticId` and bounded offset paging,
  excludes the current call's rows and returns empty pages after journal rotation.
  Native diagnostics also mask URL userinfo, private keys and structured credential echoes.
  Batch and generation sub-items collect their own credentials, and worker evidence emits the native numeric HResult.
- `ConnectPortal(processId, takeOver=false)` hands over an eligible idle attachment in the same host after 10 minutes without requests. `takeOver=true` permits a recently active idle holder. Calls, approval waits, Workbench participation and worker-started TIA instances keep their attachments. Handover is audited, carries unsettled IDs and leaves the previous session able to reconnect. Cross-host lease refusals name the holder's host PID and release.
- Lost worker connections recover lazily on the next native call across all eight releases. Recovery rebinds the recorded TIA process and exact project, reports `WORKER_RESTARTED` and retains export handles and unsettled calls. A new TIA PID is selected only when exactly one matching project is open with no attached Openness clients. Running native calls and live workers that started their own TIA retain their stop guards. The unreleased contract keeps schema version 4.
- Released TIA lease handles admit a new explicit connection for every recorded state. BUSY, UNCERTAIN and legacy ACTIVE records produce `PREVIOUS_OWNER_UNCLEAN`, and previous request IDs seed the new session's unsettled list. Disconnect permits reconnecting in the same MCP session with a new worker generation. Disconnect and restart remove TIA-restart fields, and disconnect reports `disconnected`. These changes retain schema version 4 in the unreleased contract.
- TIA dialog reports reach running-call, busy and Workbench views on all eight releases. Unanswered confirmations promptly return `in-progress`; Ok-only confirmations and notifications are acknowledged after recording. Read-only window observations report unhandled modal windows. Compile, transfer, import/export, archive and library-update wait budgets are 300 seconds.
- Argument errors identify declared fields with RFC 6901 pointers, include `details.expected`, and retain batch row prefixes.
  Undeclared input keys stay private. `CompareProjects.kind` and `ExportUnifiedEngineeringList.category` declare their fixed choices in the input schema.
- Native calls that exceed the client wait budget return `in-progress` and continue to completion. All eight releases add host-only `GetCallResult(requestId)` in lite, busy state and retained late results. Identical writes remain guarded until their result is read. Disconnect, worker reset and session disposal preserve running native calls. The unreleased V4 contract keeps `schemaVersion=4`.
- Served tool examples use canonical parameter names and always show the preview form. Corrected scope, connection, Teamcenter, library, service and generation rows; validation names V21 as the only exercised release and distinguishes preview, apply and NOT RUN cases.
- Unknown write outcomes affect only their own calls. Later independent requests run, `GetSessionState` lists unsettled request IDs, and `SaveProject` / `SaveProjectCopy` preview and apply results warn with `UNSETTLED_CALLS`. Answered unknown replies keep the worker available. Workbench shows the unsettled count.
- Failed live S7 watch connections return `NATIVE_OPERATION_FAILED` with the connection reason and an incomplete read verdict. Alarm exports retain native detail messages; a PLC without alarm text lists returns `PRECONDITION_FAILED` with condition `plc-text-lists`.
- Offline PLC comparisons return `PRECONDITION_FAILED` with condition `plc-online` and guidance to call `ConnectOnlinePlc`.
- Completed offline library and template analyses report findings through `data.packageComplete` and `data.templatesFound`; missing folders return `NOT_FOUND`. New libraries do not require `XRef/XRef.db`, and successful hashes carry no error field.
- Offline release validation refusals identify the relative fixture path and explain that callers must supply fixtures absent from the repository and package.
- Real `DeletePlcTagTable`, `DeletePlcBlock` and `DeletePlcType` calls require `dryRun=false`, `confirm=true` and the exact bound `expectedProjectFile`. Missing confirmation returns `CONFIRMATION_REQUIRED`; invalid or mismatched project identities return `INVALID_ARGUMENT` or `IDENTITY_MISMATCH` before dispatch.
- A failed `MovePlcBlockToGroup` whose block was re-imported and verified in its original group reports `failed` unless it created target groups. `ManageTechnologyObject` create refusals that leave nothing behind report `failed`, and create previews say TIA checks the type and version only at creation. Verified-import results keep a negative verdict. A failed undo on an object the rollback deletes no longer forces `unknown`. Staged PLC exports use a short fixed file name.
- Classic HMI and SiVArc folder paths accept the absolute `/Group/Sub` form required by the host.
- Unified HMI template layout QA and apply designs resolve screen size from declarations, then the file name, then caller fallbacks, so shipped templates pass layout checks.
- HMI template PLC sync prechecks report `no-bindings` when no bindings are declared, and include blocking reasons when the suite cannot pass.
- Load V21 optional Openness assemblies by exact SDK identity. Distinguish missing components from load failures and preserve load failure reasons in `nativeMessage`.
- Lost worker replies for reads report `read-failed`, `read-only` and `NATIVE_OPERATION_FAILED` across all eight releases. Host mapping classifies failed PLC batch exports as `failed` or `partial`, and cross-reference export failures with no analysis as `read-failed`.
- Applied batch document imports report `succeeded`. Document imports with an uncertain native result report `unknown`.
- Verified PLC import readback and preview tokens ignore TIA-computed dates and memory sizes, so recompiling unchanged block content preserves the reviewed token. A completed readback mismatch reports `failed` and retains the backup and cleanup evidence.
- Unified event writes refused before a native write retain the sanitized native reason. Worker status reports `Busy` with the running request during a detached call and attributes an unwinding fault to the running operation. Compile error counts exclude declared summary nodes.
- `PreviewToolCall` reports the effective dry-run value and a separate `data.changesState`. Session and online precautions follow each tool's read-only annotation, execution prerequisites name its declared confirmation and plan parameters, and `SaveProject`, `SaveProjectCopy` and `CloseProject` require a bound project in the preview.
- `PreviewToolCall` validates `PrefillWorkbenchForm` fields with the same per-form rules used when calling the tool, so refused field sets report NOT READY.
- Generic write previews expose `data.targetBound` and explain that applying an unbound preview refuses with `PROJECT_NOT_BOUND`. Plan hashes retain their existing inputs.
- Generic write and batch `PLAN_STALE` messages explain that reconnects and host restarts can invalidate the preview and instruct callers to preview again.
- Online monitoring safety checks use force-tool classifications and the reviewed offline-write list, require the monitoring API tools available on each release, and scan the registered roster on V20/V21. The policy covers offline force-table engineering and prohibits changing forcing on a running PLC.
- Passive capability self-tests read cached connection and project state. A bound project is reported without a worker call, and project validation and tree reads require `connectIfNeeded=true`.
- Event script writes tolerate unavailable identity labels, preserve native failure reasons and report failed button actions accurately.
- Symbolic HMI tag binding avoids unnecessary DataType writes, restores the binding before the type on rollback and lists applied property names in results.
- Preview and deletion accept the exact unbound Tag dynamization snapshot whose Address, DataType and PlcTag getters fail; other incomplete snapshots refuse with failed paths.
- Empty event deletion accepts a comment-only definition area while still requiring ScriptCode to be exactly empty.
- `GetUnifiedFaceplateInstance` accepts an omitted optional typePath while still validating all supplied nonempty type paths, screen paths and folder paths.
- Symbolic HMI tag rollback also restores the original DataType when no type was requested. Dynamization type expectations compare without case sensitivity; incomplete-delete and event-script errors retain useful text when paths or native messages are absent. Usage metadata marks dynamization plcTag as an optional expectation.
- Tool descriptions show the GetToolUsage hint once. Discovery, preview and schema examples use the maintained call library for the selected release, including file targets, exact PG/PC interfaces, channel settings and Classic HMI bindings. Generation machine documents use the selected release, and ManageMachineDescription discovery starts with exportTemplate.
- A rate-limited pre-release update check reports the latest release as unknown. Delivery ZIPs with unknown sizes omit the MB figure.
- New installations start with approval enabled instead of inheriting a disabled switch from the old profile.
- FindTools restores query recovery guidance when no tools match. The ImportPlcBlockDocuments example selects a scalar-only global DB and requests overwrite false.

## [4.0.0-beta.4] - 2026-11-05

### Changed
- Behaviour change. `AttachDeviceNodeToSubnet`, `ConnectDeviceNodesToProfinetSubnet`, `CreateGsdDevice`, `CreateVersionControlWorkspace`, `DownloadPlc`, `EnsureSubnet`, `ImportAlarmClasses`, `ImportAlarmTextLists`, `ImportHmiConnection`, `ImportHmiScreen`, `ImportHmiScreensFromDirectory`, `ImportHmiTagTable`, `ImportHmiTagTablesFromDirectory`, `ImportMasterCopyFromGlobalLibrary`, `ImportOpcUaInterface`, `ImportTechnologyObject`, `ImportTechnologyObjectsFromDirectory`, `InvokeObject`, `InvokeService`, `ManageOnlineDriveFunctions`, `SeedProjectFromReference`, `SetDeviceItemAttribute`, `SetOpcUaInterfaceEnabled`, `SetPlcCpuSettings`, `SetPlcWatchTableModifyValue`, `SetUnifiedHmiButtonEventScriptCode`, `SetUnifiedHmiRuntimeState` now preview by default. Execution requires `dryRun:false`, the preview `expectedPlanHash`, and the exact bound `expectedProjectFile`. Read actions retain their direct behavior. Input file contents are bound into the plan hash, and a host restart requires a fresh preview.
- Use canonical `exportFile`, `exportDirectory`, `sourceDirectory` and array `devicePath` parameters across releases. Existing aliases work until 5.0 with `DEPRECATED_PARAMETER` warnings in `meta`. Omitted required export targets and report directories use a per-session folder under the output root, created on demand. Tool schemas have no root `oneOf`, `allOf` or `anyOf`, with alternatives described and validated at run time, including `PrefillWorkbenchForm` fields.
- 八版统一默认 lite 工具列表与 `plc-foundation` 展示名称。V14 SP1–V19 的客户端先看到精简列表，V20/V21 的 lite 列表扩大。`FindTools` / `CallTool` 可访问其余工具，`--profile full` 提供完整列表。工作台操作员始终使用所选版本的完整目录，AI 会话保留其选择。
- V14 SP1–V19 的工具桥接与批处理对本版未提供的已知工具返回 `UNSUPPORTED_CAPABILITY`。V21 已禁用工具也在参数校验前返回该错误。未知名称返回 `TOOL_NOT_FOUND`，回复保留目标和拒绝原因。
- MCP file writes outside the output root require Workbench approval, including UNC and report-derived targets. Cards show and bind every full normalized target. Surrounding whitespace and approval targets over 4096 characters are refused before approval. Git stage/commit always require approval. `GetSessionState` exposes `data.outputRoot`, and updates preserve `exports`. Turning off write approval requires the localized confirmation word.
- DES-2 保留设备、PLC 组与声明/源文件兼容转发，恢复四个批工具，以一个计划哈希和一次审批顺序执行，首错停止并报告完成与未开始项。工艺对象目录导出在八版统一使用原生路径和项目实际组结构，目录在执行时创建。
- `MovePlcBlockToGroup` 先保留并核验恢复备份，再删除源块、导入目标并核验父组、名称、编号和语言。核验失败先清理目标再恢复原组。失败时保留恢复文件和证据。目标不一致时提示编译。未开始修改的拒绝保留类型化错误且不锁定会话。
- `CreateDevice` on V14 SP1–V17 keeps its native CreateWithItem route with preview and project validation because the newer hardware-catalog route is unavailable there. V18–V21 forward to CreateHardwareDevice. Generation previews device creation and block moves before applying their hashes.
- Captured multi-step writes roll back in reverse order. Restoration is reported only after read-back verification. Uncertain or unrestored writes remain unknown and require reset. Unified HMI button actions run in one worker request.
- Export handles belong to their MCP session. Other sessions cannot read or clear them, and restarting the worker clears that session's handles.
- `prepare` builds, packages and checks the extracted ZIP, with a fresh dependency vulnerability scan for a full candidate. Registered suites and source/transport checks run in `merge-check`. Run `merge-check -All` before each candidate. Security analyzers and the block on unapproved loosened checks are active.
- `merge-check` reuses traversal builds and shared Foundation timing history, overlaps GUI and full-profile transport checks, and runs four isolated GUI shards with a serial input lane. Transport groups run up to eight releases each, with a persistent four-release fallback after WinError 10055. Approved short test waits use 120-second hang guards. Slowdowns over twice the recent median are informational and included in prepare summaries.

### Fixed
- TIA dialog reports reach running-call, busy and Workbench views on all eight releases. Unanswered confirmations promptly return `in-progress`; Ok-only confirmations and notifications are acknowledged after recording. Read-only window observations report unhandled modal windows. Compile, transfer, import/export, archive and library-update wait budgets are 300 seconds.
- Native calls that exceed the client wait budget return `in-progress` and continue to completion. All eight releases add host-only `GetCallResult(requestId)` in lite, busy state and retained late results. Identical writes remain guarded until their result is read. Disconnect, worker reset and session disposal preserve running native calls. The unreleased V4 contract keeps `schemaVersion=4`.
- Hardware attribute rows include a device-qualified `deviceItemPath`, and IP reads return one row per network node with a reusable interface path.
- Device-item paths resolve through same-name CPUs and rack-associated modules; missing paths return `NOT_FOUND` and I/O previews identify addressed children.
- PUT/GET and PLC loadable refusals retain their reasons. `GeneratePlcLoadableFile.targetOption` accepts the documented `Plc` and `PlcSim` values.
- Preserve native failure reasons and password-policy refusals after redacting credential-like names, native message fields, stack frames and private keys before diagnostic truncation. Retain indented PLC logic and HMI script text, and keep host request correlation.
- Fix generation planning for a connected portal without an open project, compare binding generations as opaque values, and preserve healthy bindings after Save As, archive retrieval and isolated startup, and refresh approval identities after rebinding. Read timeouts return `TIMEOUT` and drain before reuse. Write timeouts retain the unknown-outcome guard. `GetSessionState` answers from cached host state during recovery, and host-only tools remain available. Disconnect determines `requiresTiaRestart` from outstanding calls and the persistent process lease.
- PLC hierarchy reads return structure only. The Workbench reads block attributes page by page with `ListPlcBlocks`. `GetNativeInvocationLog` supports exact request and inclusive timestamp filters and a total matched-record count. Malformed or offset-free diagnostic timestamps are refused.
- VMFIX-5b resolves PLC loadable, fingerprint and monitor services from PLC software, CPU ancestors and the device, with typed unsupported results when absent. V21 technology-object creation retains its verified type/version crash guard. Unified HMI tags use a verified PLC connection without writing read-only PlcName, and screen designs, layouts and background themes apply without accidental rename requests.
- 写入结果按可验证证据分类。ExclusiveAccess、密码策略和输入校验的明确拒绝，以及读回证明未改变的属性、库和文档导入失败，无需重置。已派发且无法证明结果的写入仍锁定会话。保留前序成功写入的证据，修复 PLC 导入租约释放、交叉引用导出确认、PROFINET 结果、强制表列表、下载预览与 Unified 集合读回。
- Validate PLC user-group paths before project checks and dispatch. Technology-object batch export reports directory-creation failure as an ordinary refusal, and tag-table import name filters match case-insensitively, while screen names follow the native literal and case rules. Batch and move descriptions identify the tool's own preview as the source of its hash and project file.
- Restore shared Workbench styles after the redesign, keep configuration headings untrimmed, remove obsolete translations, and prevent list binding updates from opening client-enable confirmations. Write-approval disablement rejects empty or incorrect confirmation words and Enter.
- Read Openness compatibility assemblies on the host for every release, repair the monitoring reflection self-test, and configure serving-host HMI preflight resolution.
- `test-suites` logs names, error excerpts and stack excerpts for up to ten distinct failures, including sharded runs. Offline release acceptance without a developer fixture refuses before creating a report directory.

## [4.0.0-beta.3] - 2026-11-04
- 精简第三方目录：移除未交付的上游测试、文档和 Studio 参考归档，保留交付源码、许可、来源记录及本项目生态桥接检查。
- 新增可恢复的 `upload-draft` / `publish-prepared` 预发布路径：复用已验证的草稿资产，核对候选和标签后发布；发布阶段不构建、测试或打包，硬限时 300 秒，失败后重跑恢复。

- 发布测试阶段复用 Foundation 分片执行器及已批准的套件派生门槛，收集全部作业失败后统一返回；诊断模式使用仓库外临时目录。

- 发布诊断新增 `release -TestStageOnly [-Only <作业名,...>]`，复用已暂存产物执行测试，不绑定发布记录或生成发布包。

- Derive reviewed release availability from ordered ranges and the version catalog without changing shipped contracts.
- Centralize NuGet package versions in Directory.Packages.props and align the Studio core tests on Newtonsoft.Json 13.0.4.
- **维护**：工具契约基线升级为格式 2，每个文件按 SHA-256 去重输出 schema；八版契约语义和逐字节捕获比较保持不变。

- **维护**：SafeV4 候选实现归档到 `archive/safev4-candidates` 后删除，取消 P8-04l3、延后 P8-31e6；发布行为与契约保持不变。

- Deduplicate host foundation checks through foundation-api in both profiles and retire the kept-code-v20 suite and release count.

- Remove unshipped residual engine sources and engine-only tests, fixtures and scripts; retain kept-code coverage and published contract bytes.

- Freeze engine source catalog inputs and declare final V4 tool names without runtime rewriting; remove the stale documentation coverage copy.
- **开发检查**：删除已有 C# 实现的 10 个 Python 检查及重复作业；打包复用 C# 仓库检查，C# 工具调用检查同时覆盖 Python、PowerShell 和 JSON 计划。

## [4.0.0-beta.3] - 2026-11-03
- RELAY-1：远程客户端使用随包 stdio 中继，私网与回环地址绕过代理，其他地址遵守环境/系统代理及 NO_PROXY；HTTP 密钥由宿主和中继读取当前用户 DPAPI 保护存储，不再写入新命令或客户端配置。已有直连配置确认后迁移并备份，新增中英双语“代理与远程连接”体检及迁移入口。
- 损坏的远程客户端配置先报告配置错误，再查找中继程序；本地配置保留原有的启动器校验顺序。
- HTTP 请求逐次校验 Host 与 Origin，拒绝不可信来源并写入审计；`--http-api-key` 保留一个发布周期并提示弃用。
- 工作台检测到多个 TIA Portal 实例时显示进程选择面板（PID、项目、版本和界面模式），按所选 PID 精确附着。取消、Esc 和回车均不连接；目标退出、版本不匹配或 Openness 防火墙拒绝时报告原因，不另启实例。MCP 工具接口不变。
- 审批页改为等待/已处理列表与详情：宿主传递窄定义的写入/破坏性风险，生成计划取步骤最高等级；写入审批保持等权按钮且回车不批准，破坏性操作默认拒绝并需二次确认。新增倒计时环、30/10 秒读屏提示、决定反馈及中英双语标签，保留计划差异和脱敏参数。

- 工作台窗口改为 232/64 侧栏、页面工具栏与按安全优先级合并的提示条；审批与设置成为页面，设置按外观、服务、仅限人工的 AI 控制分区。保留 AI 页面白名单、500 毫秒输入保护与关闭审批确认，确认按钮聚焦时 Enter 也不会关闭审批。
- 工作台 UI-2d：项目侧栏集中编译与检查；环境体检采用检查列表与详情；诊断包、运行日志目录和调用日志保留集中到日志与诊断页。MCP 与客户端按安装、HTTP 服务、共享密钥排列，客户端开关先显示写入与备份说明；版本控制采用对象列表与本地差异详情，预览同步为默认操作。AI 调用中的待批行使用现有审批导航，界面统一使用“服务”“项目”。

## [4.0.0-beta.3] - 2026-11-0X
<!-- set on release day -->

4.0 的第三个预发布版本，同样在 GitHub 上标为预发布、不设为最新版，3.3 的更新器和工作台更新检查不会提示它。产品对外名称改为“自动化工程工作台（Automation Engineering Workbench，原 TIA Portal Openness MCP）”；程序文件名、插件 ID、MCP 服务名 `tia-portal`、交付包名和仓库地址不变。beta.2 在 V21 虚拟机上做过一轮真机测试，本版修复了其中的发现；这些修复和本版新功能尚未在真实 TIA Portal 上复验。说明见 [v4.0.0-beta.3](docs/releases/v4.0.0-beta.3.md)。

### 行为变化（测试者须知）

- 文件工具拒绝定位审批设置及 `.git` 元数据；SCL 写入只生成 `.scl` 文件（目录或无扩展名路径会补全文件名），并拒绝备用数据流及末尾点或空格。`ManagePlcGitRepository` 不再运行 hooks，且忽略 fsmonitor 和提交签名。
- 设备白名单已移除：设备创建不再只限两颗示例 CPU 和 S7-1200/S7-1500 系列，同一次目录读取中的任何精确目录行都可以创建，精确 OrderNumber、版本、重名检查、预览哈希、确认、工程文件身份和创建后回读照旧。
- `expectedProject` 是工程名称（`Project.Name`），不是文件路径；像路径的值在任何 TIA 调用前以 INVALID_ARGUMENT 拒绝，需要文件身份的工具继续使用 `expectedProjectFile`（绝对路径）。
- `ListPlcBlocks` 默认分页：每页 4 项（`limit` 1–100），把返回的 `meta.paging.nextCursor` 作为 `cursor` 传入直到 `complete` 为真，块清单变化后旧游标被拒绝、须从空游标重新开始。
- `FindTools` 的多词查询要求每个能力词都匹配并达到最低相关度，结果按相关度排序、精确注册名优先，单词查询仍匹配描述，因此宽泛的多词查询返回的工具可能比 beta.2 少。
- 软件单元参数 `unitName`、`includeUnits` 只出现在 V16–V21 的工具定义中，`swImportOptions` 从 V15.1 起用于块和类型导入（标签表导入不接受），文化 `importOptions` 只在 V19–V21 提供。
- 工作台换用新的配色、系统字体、高对比度描边和键盘焦点环，页面布局、导航和审批抽屉在 beta.3 中保持不变。
- 工作台停止或重启 MCP 宿主前要求人工确认，先请求宿主正常退出（最多等待 20 秒），仍未退出时须再次确认才强制结束，并提示 TIA Portal 可能需要重启。
- 旧 `EnsureUnifiedHmi*`、`ApplyUnifiedHmi*`、`BindUnifiedHmi*` 工具默认 `dryRun=true`，只返回计划；显式 `false` 才写入，审批照旧。

### 测试者会注意到的变化

- 对外名称改为自动化工程工作台（窗口标题、工作台内英文简称 AE Workbench、README、NOTICE、插件描述），说明项目来源并补充维护者版权行与西门子商标声明。
- 新增 3.3 到 4.0 的手动迁移指南、按版本的真机核对清单、缺陷/真机结果/功能建议问题表单和测试者反馈台账。
- 工作台 MCP 页列出同一数据目录的宿主 PID、版本、启动时间、传输与 HTTP 端点，标记旧版或未知版本；人工确认后可停止宿主或按已保存配置重启 HTTP 宿主。stdio 宿主由所属 MCP 客户端重启；AI 工具与管道没有服务启停入口。
- `DecodePlcSimaticMl` 使用随包的隔离 CPython 3.12.10 标准库运行时（固定版本与哈希，附原始 Python 许可），干净安装即可使用，不再需要用户自己的 Python、pip 下载或生态环境；缺少运行前提时报告原因，不暴露安装路径。

### beta.2 真机测试发现的修复

- worker 超时：读取超时后如实报告 `requiresSessionReset=true` 并给出恢复步骤，不再报“无需重置”。超时预算不变；可响应的 worker 在所属线程分离 TIA，忙碌或失联时仍终止，可能仍需重启 TIA Portal。
- 失败的读取（DCC/Startdrive、库和工程比较、SiVArc、Safety 等）报告的重置要求与之后的会话状态一致，不再让下一次调用意外收到 SESSION_RESET_REQUIRED。
- 旧 L2 PLC 工具（CreatePlcBlockGroup、MovePlcBlockToGroup、RepairAndReimportPlcBlock、ImportPlcTagTablesFromDirectory 等）修复回复校验与参数绑定；CreateDevice 和 CreateHardwareCatalogDevice 改走同一条精确硬件创建路径，支持 TIA 放入未分组系统组的设备。
- 原生失败在结果中保留脱敏后的异常类型和消息，不再只写在服务器日志里。
- 主机工具、生成规划与工作台操作端读取同一份会话状态（worker 缓存的会话身份、worker 代次和重置要求），修复已附着工程仍被 `PlanProjectGeneration` 判为未连接的问题。`GetWorkbenchState.data.session` 描述发起请求的 MCP 会话，`selectedSession` 是工作台当前选择。
- `EnsureUnifiedHmiTag` 在创建标签前检查绑定是否支持；已确认创建但绑定失败时报告 partial 和重置要求，不再报结果未知。
- 覆盖导入库类型实例块时，预览与执行都提示类型链接可能断开；预览的恢复状态为 `not-attempted-preview`，执行报告实际备份结果。
- V20/V21 改用维护的调用示例，不再使用冻结的引擎值：Unified 路径从 `ScreenGroups`/`Screens` 开始，画面与变量表用绝对路径，`softwarePath`/`blockPath` 提示写明分组站点和带组路径。
- 大结果：直接调用和 `CallTool` 的大结果在结果文字中给出可执行的 `GetExportContent` 续读调用；缓存淘汰时保留已生成的导出内容，`CallTool` 转发的块分页保留游标，格式错误的 worker 分页被拒绝。
- 修复扩展族 worker 回复校验：报警、OPC UA、SiVArc、Startdrive/DCC、Safety 等正常拒绝或失败不再因回复形状被误判而锁定会话，错误保留原生原因。
- 修复 Unified 分页读取的结构化输入故障，保留事件脚本正文；设备探测支持分组设备名称及项目树路径，未找到时返回目标；HMI 运行状态快捷操作报告原生失败原因。

### 新工具与新参数

- 八版注册工具数见[工具矩阵](docs/reference/tool-matrix.md)，以运行时 `tools/list` 为准。
- 新增八版 READ 工具 `AnalyzePlcCrossReferences`：一次有界普通 PLC/块组 XML 导出后离线分析每块调用者、被调用者和引用位置，文件保留在会话输出目录，无原生 CrossReferenceService 调用。明确报告导出范围、失败和索引缺口；部分/未查询/空结果不等于没有引用。
- 原生交叉引用：V14 SP1–V20 在 API 可用时恢复默认允许；V21 保留 opt-in，新增仅人工可改的工作台会话开关（en / zh-CN），环境变量仍可替代。首次查询前保存工程；一致性、反射拒绝和退出后不重试的保护不变。`GetSessionState` 报告当前会话交叉引用的生效来源和只读审批状态。
- HMI：对象路径支持按 `PropertyName` 选择面板接口项；接口 `Value` 按现值的运行时类型转换并回读，无法确定类型时拒绝。面板追溯从实例的库版本服务取得身份，`typePath/version` 变为可选核对条件；Classic 面板库类型按类型名及继承关系匹配并返回版本。
- 软件单元（V16–V21）：PLC XML 导入导出和目录导入支持精确 `unitName`，默认根范围不变。新增显式 `swImportOptions`（V15.1–V21，IgnoreUnitAttributes 从 V16）和文化 `importOptions`（V19–V21），默认关闭、预览可见，不支持的成员或组合返回 UNSUPPORTED_CAPABILITY。软件树包含单元与四类组，变量和常量读取可选单元或全部标准单元（`unitName`、`includeUnits`），`AnalyzePlcCrossReferences` 可选单元。发布单元对象使用已有的 V16–V21 WRITE 工具 `SetPlcUnitObjectAccess`（预览、审批、回读）。
- `ListPlcBlocks` 新增 `limit` 与 `cursor`，按稳定的带组路径顺序分页，只读取当前页的完整属性；每项带可直接用于 `GetPlcBlockInfo` 和 `ExportPlcBlock` 的精确路径。

### 安全与审批

- 旧 HMI 写入工具默认预览后，画面设计拒绝重命名和同名异类冲突，几何、属性及变量动态化保留逐项写入结果与回读；变量表核对父目录。
- HMI 类别、动作与路径在原生调用前校验；组与 Plant 路径统一为绝对 `/Group/Sub/Name`，错误路径带改正写法。
- 设备创建去掉白名单后仍保留全部真实保护；Unified 面板版本必须与 Portal 主版本一致。
- 宿主停止与重启只能由人在工作台确认；没有 MCP、操作端或工作台控制入口。强制结束只在正常退出超时且再次确认后进行。

### 工作台外观（ADR 0028）

- 共享主题改用 EplanMcp 设计系统：强调色 #0071E3、系统字体 Segoe UI Variable / Segoe UI / Microsoft YaHei UI、新的字号、尺寸与圆角；高对比度主题给控件加描边，键盘焦点环 2 px，所有使用中的前景/背景组合对比度不低于 4.5:1。移除随包 Maple Mono CN 字体。布局重新设计与审批页在后续预发布版本中提供。

### 整理与交付内容

- 删除未交付的旧引擎源码、宿主交叉检查客户端、专用测试和夹具；SafeV4 候选在 `archive/safev4-candidates` 归档后删除，取消 P8-04l3、延后 P8-31e6。八版仍使用 PLC worker，测试者可见的工具与 MCP 契约不因这些删除而改变。
- 标准 schema 移至 `reference/schemas/`，合并解决方案和发布工具数据；按职责拆分大文件并整理长行。版本可用范围从统一版本目录推导，冻结旧引擎目录输入，工具名不再在运行时改写，移除过时的文档覆盖副本。
- 交付包精简开发内容：移除 `.editorconfig`、`Directory.Build.props` 及 `src/Shared/` 下的 `CodeAnalysis.props`、`DependencyVersions.props`、`ReproducibleBuild.props`，不含 Siemens DLL。更新器按安装清单清理旧文件；旧 beta 清单未记录的 `schemas/` 和 `runtime/README.md` 可能保留，根目录 `hooks/` 继续使用。
- 精简第三方目录：移除未交付的上游测试、文档和 Studio 参考归档，保留交付源码、许可、来源记录及本项目生态桥接检查。
- NuGet 包版本集中到 `Directory.Packages.props`，Newtonsoft.Json 统一为 13.0.4；Microsoft.Extensions.*、System.Text.Json 及配套依赖由 preview.4 升至 10.0.12 正式版，MCP SDK 保持 0.3.0-preview.4。

### 文档

- 开发文档统一为 `docs/standards/`、`docs/plan/`、`docs/manuals/` 与 `docs/archive/`，各版本计划在 `docs/plan/plan.md`；用户文档采用“服务”“项目”用词。
- ADR 0022–0031 记录引擎退役、4.0 标准、工作台与会话状态、目录结构及新发布流程；新增和整理安全、开发、设计、UI 与文档规范。

### 构建与发布（内部）

- 重建构建与发布工具：`merge-check` 选择受影响的普通构建、测试和静态检查；`prepare` 构建、打包并运行完整检查后上传私有草稿，`upload-draft` 可恢复上传，`publish-prepared` 核对候选和摘要后公开预发布，限时 300 秒，不重新构建、测试或打包。删除旧调度器、缓存、证据链与 nightly 依赖；旧 `release -TestStageOnly` 诊断入口随旧链删除。
- 经维护者批准，删除计时门禁、HTTP 稳定性压测、独占静默阶段、测试输出一致性对比、重复构建配置及八版逐工具响应捕获；工具定义契约快照和功能检查保留。已有 C# 实现的 10 个 Python 检查及重复作业删除，C# 工具调用检查覆盖 Python、PowerShell 和 JSON 计划。
- Foundation 检查复用分片执行器并由 `foundation-api` 派生子集，移除 `kept-code-v20` 重复套件；按工具将获批的版本重复准入用例缩至最旧与最新版本，审批、写安全、worker 故障恢复及协议测试保留。测试阶段收集全部作业失败后统一返回。
- 工具契约基线升级为格式 2，按 SHA-256 去重输出 schema，保留八版契约语义和逐字节捕获比较。
- 保留可复现构建、共享库复用、八版 HMI 示例离线自检；主机注册信息每次工具调用只发布一次，注册读写容忍共享冲突。测试夹具未捕获异常以 86 退出并记录 stderr，修复深路径夹具和审计目录清理。

## [4.0.0-beta.2] - 2026-10-27

4.0 的第二个预发布版本，同样在 GitHub 上标为预发布、不设为最新版，3.3 的更新器和工作台更新检查不会提示它。本版仍未在真实 TIA Portal 上验证，说明见 [v4.0.0-beta.2](docs/releases/v4.0.0-beta.2.md)。

- 测试者反馈：Unified 变量表和画面按 `/组/子组/名称` 建在已有分组内，不再在根目录生成以路径为名的对象；相对、反斜杠和格式错误的路径给出改正后的绝对写法并拒绝。对象路径等结构化参数格式错误时，在确认、审批和任何 TIA 调用之前拒绝。V20/V21 的按钮事件脚本工具不再报告结果未知。
- HMI 复核：Unified 对象路径示例改从 `Screens`/`ScreenGroups` 开始并新增面板容器示例；面板、自定义 Web 控件和自定义控件容器必须给出 `containedType`；Flags 枚举接受组合值；Unified 变量表列表包含嵌套分组；Classic 未给表名时列出全部变量；查找失败不再当作“不存在”；EnsureUnifiedHmiTag 必须给出 `plcName` 与 `plcTag`。
- 按官方 API 复核并修正 PLC、HMI、库/VCI/Safety/反射与安全/可选产品（P8-81d–g）：导入不再改写 SimaticML 头且覆盖需明确授权，HMI 导入默认不覆盖，PUT/GET 修改默认预览，工具注册按各版官方 API。
- 稳定性：HTTP 主机先监听再构建会话目录，桥接调用异步分派；摘要脱敏修正与工作台文案改进。

## [4.0.0-beta.1] - 2026-10-22

4.0 的第一个预发布版本，在 GitHub 上标为预发布，不设为最新版；3.3 的更新器和工作台更新检查不会提示它，需要从发布页手动下载。本版未在真实 TIA Portal 上验证：构建、离线套件、V4 契约与响应快照和 GitHub CI 已通过，只能在真机上确认的项目编号列在 [v4.0.0-beta.1](docs/releases/v4.0.0-beta.1.md) 末尾，请用工程副本测试，并按[预发布问题模板](https://github.com/asckye/TIA_Portal_Openness_MCP/issues/new?template=prerelease_report.md)报告。完整变化见 [4.0.0 发布说明草稿](docs/releases/v4.0.0.md)，3.x 工具名的去向见[工具迁移表](docs/releases/v4.0.0-tool-migration.md)。

- MCP 接口不兼容变化：工具名按操作与领域统一，输入使用类型化的 V4 schema，所有结果使用同一个 schemaVersion 4 信封；不提供 3.x 别名。
- 八个版本（V14 SP1–V21）统一由 `TiaMcp.FoundationHost.exe --release-key <key>` 启动，每个 MCP 会话一个 PlcWorker；V20/V21 也改用 PlcWorker，交付包不再包含引擎程序。
- 会话租用所选 TIA 进程，结果未知的写入会锁定会话；写入先预览再审批，拒绝带类型化原因。
- 审批与审计摘要不含敏感值：审批卡、参数摘要、生成计划与候选计划哈希、审计记录在计算前把密码、密钥、凭据和令牌换成固定占位符；真实值照常交给操作，因此执行时可以使用与预览不同的密码。
- 按官方 API 复核并修正在线与下载、硬件与网络、会话与工程生命周期（含 V15.1–V21 受 UMAC 保护工程的凭据）。
- 新版工作台界面：按 Ant Design v5 重画，分组侧边菜单（窄窗口只显示图标）、带 MCP 状态与连接信息的顶栏，以及合并概览与程序块的“项目”页；窗口窄于 1200 px 时右侧卡片移到内容下方；保留浅色、深色、高对比度主题和中英文，文字与按钮对比度符合 WCAG 2.2 AA。全部文字改用 Maple Mono CN 字体（SIL OFL 1.1，从安装目录私有加载，不安装到系统），风格与 EplanMCP 工作台一致：关闭连字，选中的菜单项加粗，“拒绝”与“批准执行”同样式、同宽。
- 工作台：写入审批、哈希链审计日志、实时调用面板、环境检查与修复、梯形图与程序书；C# 更新器取代 PowerShell 脚本。

## [3.3.0] - 2026-10-03

3.3.0：统一桌面与内部重构后的首个发布版本，详见 [v3.3.0](docs/releases/v3.3.0.md)。除 G9 名称解析行为外，保持 3.2.0 的 MCP 工具名称、参数类型、返回结构和错误约定；八版工具数仍为 57 / 58 / 60 / 60 / 60 / 62 / 477 / 488，V20/V21 lite 均为 63 项。`TiaSharedAdapterPaths` 默认关闭，其后的试验路径不在本版范围内；阶段 6 属于 4.0。

- MCP 配置器与 Openness Studio 合并为 WPF/.NET 10 工作台，根目录 `TiaMcpConfigurator.exe` 启动统一桌面；工程操作与 MCP/客户端配置保留页面状态，统一版本、语言和主题，支持 Ctrl+1 / Ctrl+2 切页。客户端配置合并、备份、密钥保护及后台进程隔离保持原有行为。
- 修复选项面板无法显示、面板主题不一致及英文模式下部分配置菜单仍为中文；统一菜单和应用内对话框，标题显示当前页面，两页均可从帮助菜单检查更新。
- 菜单按对象划分为 项目 / 视图 / PLC / MCP / 工具 / 帮助：项目与 PLC 是工作台自己经桥接进程操作 TIA（新增 Ctrl+O 打开或连接、Ctrl+B 编译）；MCP 菜单执行配置页的服务与客户端操作，可用状态与按钮一致；语言和主题移入工具。标题栏常显 MCP 服务状态，点击进入配置页；摘要、日志与差异卡片统一样式，修复 Windows 10 图标显示为方框及关闭工作台时崩溃。
- V20/V21 PLC 名称改为严格解析（G9，行为变化）：读写的非空 `softwarePath` 仅接受精确名称或唯一结构别名（CPU、所属站点/设备、带分组的设备/软件路径），忽略大小写和首尾空白；错误名与子串不再选中唯一 PLC。空名称仍选择唯一 PLC；错误名返回“未找到”及可用路径，歧义列出全部候选。已验证结果缓存，切换工程后重新解析；升级前需修正旧提示词和自动化中的占位名称。
- 运行时资源由安装布局定位，完整交付包可在仓库外使用；V21 生态目录嵌入 V20/V21 引擎，查询不再依赖磁盘 JSON，原有资源覆盖及仓库探测保留为兼容回退至 4.0。
- 随包附带 Microsoft .NET 10.0.12 运行时（`runtime/dotnet`，含 ASP.NET Core 与 Windows 桌面运行时，按微软发布的 SHA-512 校验）：V14 SP1–V19 基础宿主由 .NET 8 升至 .NET 10，与工作台共用该运行时，目标电脑不再需要安装 .NET 8 / ASP.NET Core 或 .NET 10 Desktop Runtime。
- V14 SP1、V15.1、V16 Foundation worker 升为 .NET Framework 4.8；.NET Framework 4.8 属于 Windows 组件，无法随包附带，Windows 10 1903 之前的系统需另行安装。
- Foundation worker 与 Studio 桥接统一使用内部协议 2 和 System.Text.Json，校验进程身份及请求/会话关联，无需修改 MCP 客户端协议，失败请求不自动重放；Studio 已处理的操作错误保留原文及可继续使用的会话。
- 引擎与同进程适配器共用一份调用诊断日志及关联 ID；独立 worker 各自记录，默认目录仍为 `%LOCALAPPDATA%\TiaMcp\diagnostics`。
- V15.1 基础引擎接受 TIA V15.1 实际写出的 `.ap15_1` 工程文件；此前（3.2.0 起）只认 `.ap15`，无法绑定、打开或创建 V15.1 工程。V15 的 `.ap15` 工程不会被当作 V15.1 打开。
- 子进程标准输入统一为无 BOM UTF-8，修复控制台代码页导致的非 ASCII 请求损坏；基础宿主健康检查使用实际应用版本；更新器识别 worktree 的 `.git` 文件，避免把源码工作区当作安装包更新。
- 保留 MCP/桌面入口文件名，新增 Logic、Runtime、Adapters.Contracts、WorkerChannel 等运行依赖，V20/V21 附带同版适配器；升级须替换完整包。设计清单移至 `docs/development/design-qa.md`，历史诊断证据移至 `manifest/history/`，启动器源码与 Glass 资源归入 Studio 源码目录。
- 引擎按领域拆分服务、工具及会话内核，共用逻辑和运行通道拆为独立库；以契约、原始响应快照、逐领域字节比对和原生调用清单验证兼容性。离线证据不代替真机验收；[3.3.0 按虚拟机最小验收清单](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/v3.3.0/docs/reference/real-machine-ledger.md#330-发布前最小验收按虚拟机)已在 V14 SP1–V21 各自的虚拟机上全部通过（结果见该节）。

## [3.2.0] - 2026-10-03

八版本运行包、直接调用 Openness 的 Studio 与统一工具示例。正式交付包含 V14 SP1、V15.1、V16–V21，配置器与 Studio 应用版本统一为 3.2.0。详见 [v3.2.0](docs/releases/v3.2.0.md)。

- 增加[新手使用指南](docs/getting-started/beginners.zh-CN.md)，串联环境准备、本机/虚拟机配置、AI 提示词、Studio 操作和首次 SCL 导入编译练习。
- 按版本提供 57 / 58 / 60 / 60 / 60 / 62 / 477 / 488 个工具；旧版为 PLC 基础引擎，V20/V21 为完整引擎，不能视为全部官方 API 已对齐。
- 整合 Studio 中英双语 Glass Layers 界面和八版原生适配器；Studio 完全通过 Openness Bridge 操作，共用独立逻辑，取消 MCP 依赖。
- `GetToolUsage` 统一提供全部 1,322 个版本/工具组合、1,038 个操作分支的调用示例，以及编程语言示例、结果解释、参数来源和官方资料；保留官方模式与项目实现的区别。
- 接通基础引擎外部源导入、生成块、编译与读回，修正编译无条件拒绝；普通生成错误保留会话以便修正源码后重试。UDT/GlobalDB XML 按八版输出正确的接口格式和版本属性。
- 所有 30 个 MCP prompts 显式注册，避免可选程序集缺失影响注册；HMI 导入失败不再自动重放；驱动参数读取减少不必要的详细遍历。
- 正式发布流程纳入八版本运行文件和 Studio，验证完整包的源码、运行文件与哈希；嵌入 JSON 示例纳入编译输入校验。只维护 master，旧版本分支历史已归档。
- 全部版本重新构建，执行官方 SDK/XSD、真实 MCP 协议、离线功能、Studio/WPF 与本地稳定性检查；新功能真实 TIA 工程验收仍为 NOT RUN，未部署虚拟机或下载 PLC。

## [3.1.0] - 2026-10-01

V20/V21 稳定性诊断、PLC 编辑和生态工具扩展，新增 22 个工具，全量 **486**、默认 lite **62**。完整范围、升级方式及未解决问题见 [v3.1.0](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v3.1.0.md)。

- 增加可选 Openness 工作进程隔离、故障锁定、显式恢复、准确工程绑定及进程占用协调；不自动重放失败的原生写入。所有受支持的引擎原生调用边界加入细粒度诊断和覆盖检查。隔离默认关闭，原生稳定性仍待验收。
- 增加精确 HMI 变量删除，收紧 PLC 交叉引用反射旁路、下载一致性及导入回读检查；已知 V21 Unified 脚本库类型 Name 写入路径继续保护。独立改名诊断包随源码保留，尚无已验证可用的库类型改名修复。
- 增加 PLC 编辑能力查询、离线引用分析、XML 局部修改及带备份/回读校验的导入；新增 V21 生态目录、官方 XSD 片段校验、MIT SimaticML 只读解码和 Unified CWC 打包。共整理 86 项官方/第三方来源，区分已接入、部分覆盖、待适配及外部产品。
- 补充 V20 选件接口、软件单元文档操作和版本/格式诊断；更新 Siemens 官方 AI 指南来源，保留 32 份指南正文。
- 发布构建包含 2,703 项离线检查、两版各 75 项新增生态 MCP 协议检查及合计 17,936 次本地压力调用；同时执行 PublicAPI 形状、HTTP、资源、诊断和配置器检查。真实 TIA 工程/选件验收与设备下载不在这些离线结果内。
- 工具矩阵改用临时文件写入后原子替换，修复 Windows 文档被内存映射占用时的构建失败；发布配置器与插件版本统一为 3.1.0。
- 保留独立上游 v17–v21 分支，适用边界见[版本分支](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/v3.3.0/docs/reference/version-branches.md)；完整安装包只含本项目的 V20/V21 引擎。

## [3.0.0] - 2026-09-29

主要版本：事务执行范围及 PLC 交叉引用默认行为收紧；升级须阅读 [v3.0.0 迁移说明](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v3.0.0.md)。V20/V21 共 464 个工具（新增 11 个），默认 lite 仍为 59 个。

- 按 Siemens 官方 `tia-portal-ai-extensions` 的 32 个主题及 V21 API 手册完成[源码与流程审计](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/development/official-openness-audit-20260929.md)，增加 `GetAuthoringGuide("openness-workflow")` 入口。修复指定工程连接误回退、工程所有权/断开清理、超时 Attach 晚到结果泄漏、版本路径优先级与 DLL 身份校验、事务提交误报及嵌套独占。`RunToolsInTransaction` 收紧为 8 个已审核的同步工程编辑工具，并预检全部参数；其他工具仍可单独使用。尚未做原生事务/关闭行为验收或部署。
- 补入 11 个生态工具：官方指南检索、LAD 可视差异、批量读取/预览/应用、Git 工作流、PLC Tools 伴随进程、OPC UA 建模接口 XML 生成、工程质量审计（JSON/HTML/PDF）、XML 模板批量展开、布尔别名/报警 LAD 生成。保留 MIT 源码来源与许可证，GPL 功能按需求独立实现；已有工程/设备/PLC/HMI/库功能复用。见[接入记录](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/development/ecosystem-integration-20260929.md)及[使用说明](docs/reference/ecosystem-tools.md)。本地构建与离线测试，尚未部署到 VM 或进行新工具的原生写入验收。
- 所有 MCP 传输共用进程内调用串行门；工具及桥接调用记录 BEFORE/RETURNED/THREW，不记录参数或工程内容。修复引入项目引用后 V20 的中间文件目录传播冲突，并将第三方编译源码与模板纳入发布输入校验。

- PLC 原生交叉引用因 TIA 崩溃反馈改为默认拒绝：`GetCrossReferences` 和三个删除工具共用进程级诊断开关 `TIA_MCP_ENABLE_NATIVE_PLC_CROSS_REFERENCES=1`；未启用不调用原生服务，显式启用后仍拒绝未编译或编译状态无法读取的块。编译成功不再被描述为不会崩溃的保证。删除预览的 `crossReferenceQueried` 记录是否实际尝试原生查询，被保护拦截时返回 false 和具体原因；尚未部署到虚拟机。
- 选择性移植上游 [cd0eed6](https://github.com/bulaofen0036-coder/TIA_Portal_Openness_MCP/commit/cd0eed60378d03d5ae66cc50c3f8ab0463d9bb0c) 的 `DescribeBlockLogic` 回读修复：SCL/LAD 按符号分量加引号，保留特殊字符名称、LAD 数组下标和局部命名常量；无名称的实例调用不再多出 `?`。保留本项目的 FB 类型标注、绝对地址、位切片、ENO、块注释和 LAD 调用框。新增上游真实 V21 导出 fixture 及补充回归；本版随完整交付包发布；尚未部署到虚拟机。

## [2.9.2] - 2026-09-21

小修（PATCH）：`DeletePlcBlock` / `DeletePlcType` 传 `crossReferences=true` 被护栏挡住时，结果多一个 `crossReferenceUnavailableReason`、警告里带上原因（2.9.1 真机：只说“取不到”，看不出是“未编译”）。详见 [v2.9.2](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.9.2.md)。

## [2.9.1] - 2026-09-21

交叉引用查询的护栏（PATCH：无新参数，`GetCrossReferences` 与 `crossReferences=true` 在 PLC 有未编译块时拒绝）。维护者补了崩溃时间线与事件日志：Override 重导 5 个块、没编译、紧接着对旧 IDB 查交叉引用（返回了 26 条旧引用）→ TIA Portal V21 **自行退出**（Process Exit Monitor 3000 `EVENT_PROCESSTERMINATION_SELF`，退出码 -1，10:42:38Z）。详见 [v2.9.1](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.9.1.md)。

- **`CrossReferenceGuardLogic`**（新，纯逻辑）：PLC 里任一块 `IsConsistent=false` 就拒绝查询，点名前 10 个并说明“先 CompileSoftware”；`IsConsistent` 读不到的块不算。`Portal.GetCrossReferences` 与 `DeletePlcTagTable(crossReferences=true)` 的表级查询都先过这道门；块列表读不出来也拒绝（宁可不查）。
- `GetCrossReferences` / 三个删除工具的描述改为“未编译就拒绝”，写明真机事实。离线测试 +5（2461）。
- handoff §4 退出点 ⑧ 补时间线、事件日志证据与排除项；`docs/releases/v2.9.1.md` 给出查实步骤（TIA 日志、事件日志、`项目1` 上的受控复现）。

## [2.9.0] - 2026-09-21

删除类工具的交叉引用查询改为显式开关（MINOR：三个工具各加一个参数；工具 453、lite 59、离线 2456 不变）。维护者 2026-09-21 真机：“`DeletePlcBlock` 干跑（它会做交叉引用查询）把 TIA 搞挂了。”详见 [v2.9.0](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.9.0.md)。

- **`DeletePlcBlock` / `DeletePlcType` / `DeletePlcTagTable`**：新参数 `crossReferences`（默认 `false`）。默认不再调用 `CrossReferenceService.GetCrossReferences`，干跑只解析目标（钉号、警告），响应带 `crossReferenceQueried=false` 与警告“交叉引用未查询——不等于没人引用它”；`crossReferences=true` 才查（描述里写明该查询在真机上让 TIA Portal V21 整个退出，先 SaveProject 再开）。`GetCrossReferences` 描述标明同一风险。
- 台账：`GetCrossReferences` / 三个删除工具的备注记下此事；handoff §4 退出点 ⑧。

## [2.8.1] - 2026-09-21

发布模型改动（PATCH：引擎与工具不变，工具 453、lite 59、离线 2456）。维护者推翻 2.8.0 记下的决定：**不提交 exe，发布 ZIP 由本机 `Release.ps1` 直接上传**；同时“需要清理分支，只保留 master”“英文文档就全部用英文”。详见 [v2.8.1](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.8.1.md)。

- **二进制不入库**：`.gitignore` 忽略 `runtime/v20/`、`runtime/v21/`、`TiaMcpConfigurator.exe`，索引里的 133 个二进制文件移除（历史保留）；它们由本机 `Build-Release.ps1` 生成，逐文件哈希仍在提交的 `manifest/release-build.json` / `manifest/configurator-build.json`。`Package-Release.py` 取 Git 树 + 本机二进制打包（缺一个或二进制被跟踪都拒绝）；新脚本 `scripts/checks/Verify-ReleaseAsset.py` 证明 ZIP = 提交树的每个文件（字节相同）+ 清单里记录哈希的二进制 + `RELEASE_STATUS.txt` / `release-file-hashes.json` 的源码提交。
- **本机上传**：新脚本 `scripts/build/Publish-Release.ps1`（令牌：`-Token` / `GITHUB_TOKEN` / Git Credential Manager 存的 github.com 凭据）——核对包 = master HEAD = tag → 草稿 Release（正文 = 发布说明 + 包名 / 文件数 / 字节 / 源码提交 / SHA-256）→ 上传 ZIP 与 `.sha256`、逐个回读 `state` / 大小 / `digest`（最多 6 次，草稿上的残留资产先删）→ 发布并置 latest；已发布的 Release 永不改动。`Release.ps1` 改为一次提交 `Release X.Y.Z: <summary>`、打包 + 本地验证、推送、带令牌查 Actions API 等两条工作流、tag、调用 Publish-Release、等 `Verify published release`；`-Resume` 从提交后接着走。`Publish-Release.cjs` 删除。
- **工作流**：`validate-bundle` 在没有二进制的 checkout 上跑（`Check-Repository.py --no-binaries`、`Validate-Bundle.ps1 -Strict -NoBinaries`：清单、版本、启动器语法、源码哈希照查，二进制存在性 / 版本 / 哈希跳过）；`release.yml` 改为 **Verify published release**（`release: published` 触发）：tag = `v` + `delivery.json` 且指向 master HEAD，下载 ZIP + `.sha256` 校验，`Verify-ReleaseAsset.py`，解包后 `Validate-Bundle.ps1 -Strict` + `Check-Repository.py`；不改 Release，红了就出补丁版本。
- **仓库整理**：只保留 `master`——4 个 Dependabot 分支的 action 升级（checkout v7、github-script v9、setup-dotnet v6、setup-python v7）手动合进 master 后删除分支与 `.github/dependabot.yml`，CONTRIBUTING 写明；README、SKILL.md、英文指南里不再有中文（界面按钮用英文写、示例数据英文、本地化错误信息用英文原文并注明、真机记录里的中文工程 / 设备名换成中性占位；SKILL.md 的工具数改为 453 / 59），正文是中文的 `natural-language-recipes.md` 改中文标题。
- 文档：`release-workflow.md`、handoff §4、交接单、CONTRIBUTING、`runtime/README.md`、`repository-layout.md`、`scripts/README.md`、CLAUDE.md 按新模型改写。

## [2.8.0] - 2026-09-21

引擎按族拆分、配置器菜单栏更新、更新器改用 robocopy（工具 453、lite 59 不变；从本版起按语义化版本）。详见 [v2.8.0](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.8.0.md)。维护者：“开始做 2.8.0”“Update-Engine.ps1 不能做成 UI 吗”“更新做成到菜单栏里”“Zhipu GLM 直接改为 GLM”。

- **引擎拆分**（行为不变，离线 2456 / 形状 V20 2805 / V21 3097 不变）：`Siemens/Portal/Portal.Software.cs`（7,423 行）拆成 `Portal.Software.cs`（查找 + 编译）与 10 个族文件 `Portal.Software.<Family>.cs`（PlcTables / LibrarySeed / TechnologyObjects / HmiDescribe / UnifiedHmi / UnifiedHmiHelpers / HmiExchange / Reflection / CrossReferences / ExternalSources）；`ModelContextProtocol/Tools/McpServer.PlcSoftware.cs`（4,021 行）拆成 `McpServer.PlcSoftware.cs`（GetSoftwareInfo / DescribeObjectProperty / CompileSoftware / GetSoftwareTree）与 11 个族文件 `McpServer.PlcSoftware.<Family>.cs`；`Program.ReportBuilders.cs` / `Program.CliProbes.cs` 移到 `Cli/`。逐行搬迁、每行只落一个文件（拆分脚本校验覆盖），`UnifiedScriptSyntaxCheckTests` 改读新文件。
- **配置器菜单栏**：新增“更新”菜单（引擎版本与包名、检查结果、检查更新、更新引擎…、打开 GitHub Releases）和“帮助”菜单（所选客户端的使用说明、项目主页、关于）。启动时后台联网比对 GitHub 最新版（API 限流时读发布页跳转），有新版本时菜单标题变为“更新 · 有新版本 X”。“更新引擎…”先确认本窗口没启动 MCP、机器上没有 TiaMcpServer.exe 在跑（列出 pid，绝不代杀）、更新器存在、不是源码仓库（有 `.git` 就禁用），然后关闭本程序、在新 PowerShell 窗口里运行 `Update-Engine.ps1 -InstallRoot <目录> -WaitForPid <本程序 pid> -RelaunchConfigurator`，完成或失败后自动重新打开配置器；页面本身不变。新文件 `UpdateCheck.cs`（版本比较、release JSON 解析、发布页 tag、启动参数），配置器测试 111 项。
- **更新器**：`-WaitForPid` / `-RelaunchConfigurator` 两个新参数；所有目录复制 / 删除改走 robocopy，**修了长路径缺陷**——Windows PowerShell 的 `Expand-Archive` / `Copy-Item` / `Remove-Item` 在 260 字符处失败，交付包最深文件在根下 109 字符，加上 `.previous\<包名>\` 后虚拟机现在的安装目录已到 250、宿主机临时目录直接失败（真机复现）；现在解压到 `%TEMP%\tia-mcp-update-<pid>`（只对这一步检查长度），备份 / 覆盖 / 回滚 / 清理都用 robocopy；脚本级 `trap` 保证任何意外错误也打印 FAIL 并重开配置器。宿主机上对交付包副本完整跑过更新（2.7.61 → 2.7.62，备份里 267 字符的文件存在）与回滚。
- **客户端卡片**：Zhipu GLM → **GLM**。
- **决定**：继续把两个引擎 exe 与配置器 exe 提交进仓库、发布走本机 `Release.ps1` + tag 触发的发布工作流；**不用自托管 runner**（仓库公开，托管 runner 编不了引擎——Openness NuGet 只有 targets、PublicAPI 不可分发；自托管 runner 要把维护者机器暴露给公开仓库的工作流）。

## [2.7.62] - 2026-09-21

更新器只保留在线路径，配置器卡片一律英文名（引擎同版本重建，工具 453、lite 59 不变）。详见 [v2.7.62](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.62.md)。维护者：离线更新可以取消、不需要了；AI 客户端的名称都用英文。

- **去掉离线更新**：`scripts/operations/Update-Engine.ps1` 不再有 `-ZipPath` / `-SkipHashCheck`；只从 GitHub Release 在线下载 ZIP + `.sha256`（没有 `.sha256` 资产就拒绝），github.com 不通时直接失败并说明原因。`CheckForUpdate` 的 `steps` 由四步改为三步（停引擎 → 在线更新 → 重启验证），描述与网络失败提示不再提离线包；`UpdateLogic.HowToUpdate` 同步，离线测试改为断言无 `-ZipPath`。README、`scripts/README.md`、交接单同步。
- **客户端卡片英文名**：通义千问 → **Qwen**（写 Qwen Code）、腾讯元宝 → **Yuanbao**（写 CodeBuddy Code）、智谱清言 → **Zhipu GLM**（写 OpenCode）、千问工作助理 → **Qwen Agent**（种类 `桌面` → `Desktop`，副标题不再重复品牌）；`ClientProfiles` 新增测试断言每张卡片的名称与种类都是 ASCII。配置器隔离测试 96 项通过。

## [2.7.61] - 2026-09-21

配置器 2.7.61（引擎同版本重建，工具 453 不变）。详见 [v2.7.61](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.61.md)。维护者：配置文件的写入要能在不同电脑上用，要能检测 AI 客户端装在哪、再写进去——**所有客户端都一样**。

- **本机客户端检测**：`TiaMcpConfigurator.exe` 启动时逐张卡片检测客户端痕迹（要写的配置文件 / 目录、PATH 上的可执行文件含 npm 的 `.cmd`、`%LOCALAPPDATA%\Programs` 等已知安装目录、控制面板卸载项 HKCU / HKLM / WOW6432Node），卡片副标题显示“已检测 / 未检测到”，悬停显示证据与写入路径，日志列全部结果，默认选中第一张检测到的卡片；未检测到的仍可写入。
- **写入位置按当前用户解析**（原本已如此，本版补齐并写进文档）：`%USERPROFILE%` / `%APPDATA%` / `CODEX_HOME` / `KIMI_CODE_HOME`；VS Code 本机只有 Insiders 时写 `Code - Insiders\User\mcp.json`。同一个 EXE 拷到任何电脑都写到那台电脑的正确位置。
- **新卡片“千问工作助理”**（qwen-agent 桌面应用）：写 `%USERPROFILE%\.qwen-agent\mcp.json`，条目 `url` + `headers.Authorization: Bearer <密钥>`（静态令牌，不走 OAuth，无 `type` 字段）；提示必须完全退出进程再打开、项目级文件位置。12 张卡片、10 种格式；配置器隔离测试 95 项通过。

## [2.7.60] - 2026-09-21

引擎 2.7.60.0（V20/V21 均重建），工具 453 不变。详见 [v2.7.60](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.60.md)。2.7.59 真机发现的派生示例缺陷。

- **派生示例的占位符规则重排**（`ToolExamples.PlaceholderValue`）：`*Json` 参数先按名字给 `[]` / `{}`（数组类名字不分大小写：`culturesJson`、`namesJson`……），不再从描述里的 `e.g. [\"PLC_1\"]` 截出 `"["`；`*Path` 参数区分主机路径（`filePath` / `importPath` / `exportPath` / `archivePath` / `*FilePath` / 目录……→ `C:\Temp\...`）与工程内对象路径（`chartPath` / `tablePath` / `typePath` / `rulePath`……→ `<Folder/Name>`）；`e.g.` 值只在是纯值时采用；占位符里的 `<>` 不再被转义成 `\u003C`。
- 2.7.59 真机：`ManageDccChart action:"bogus"` 的拒绝带 `preflight.allowedValues.action`（10 个取值）通过；`GetAuthoringGuide.topic` 的 schema `enum` 到位，引擎对带空格的值 Trim 后照常回答。
- 离线 2456（+3）。

## [2.7.59] - 2026-09-21

引擎 2.7.59.0（V20/V21 均重建），工具 453 不变，默认 lite 59。详见 [v2.7.59](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.59.md)。参数描述批次 2：**每个参数都有描述了**。

- **498 个参数补上 `[Description]`**（36 个工具文件）：155 个枚举型参数写明精确取值（`action` / `kind` / `category` / `unitKind` / `copyMode` / `importOption` / `telegramType` / `resetMode`……，取值从各 Logic 类的校验数组 / 字面量 / 拒绝文案里追溯，按 Portal 方法 → Logic 类逐层解析并按到达的类消歧，追不到就不写、不猜），343 个按名称人工写就（`typeIdentifier`、`chartName`、`pinName`、`sequenceIndex`、`archivePath`、`leftPath` / `rightPath`、`numbersJson`、`hostUrl`……）。schema `enum` 提示 67 → **185**（51 → 119 个工具）。
- 无自身描述的参数 1392 → 894，且 894 个**全部**由词汇表覆盖——`tools/list` 与 `FindTools` 里没有一个参数再是空描述；`callDiscipline` 门禁继续只降不升。
- 修 `ExtractPlcBlockMetrics.path` 的文案（文件 / 目录路径，不是对象路径）；`Check-DeadToolReferences` 允许名单加三个 Openness 枚举值（`ReadOnly`、`DeleteUnusedTypes`、`SetOnlyHigherUpdatedVersionAsDefault`）。
- 离线 2453 不变（描述不改逻辑）；形状检查不变。

## [2.7.58] - 2026-09-21

引擎 2.7.58.0（V20/V21 均重建），工具 **453**（+`GetRecipe`），默认 lite 59。详见 [v2.7.58](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.58.md)。维护者 2026-09-21 明确：目标是**规范 AI 对所有工具的调用、不再试错**（不是教它写程序）——本版全部机制由引擎自动执行、对 453 个工具都生效。

- **参数合法值进 `inputSchema`（全部工具）**：注册时把每个参数描述里的文档备选值（`read | create | delete`、`a/b/c`、`value (None, Override)`）写成 `enum`，C# 默认值写成 `default`，人工示例里的值写成 `examples`；会校验 schema 的客户端在发出前就拒绝无效值，任何客户端都把精确选项给模型看。解析规则只认参数自己那句话里独立成段的列表（`kind=globaldb|fc`、`group/folder path`、引号里的正则、后一句的括号列表都不算——真机上曾误判 `password`、`promptAnswersJson`、`folderPath`），本版 67 个 enum 提示落在 51 个工具上，逐条核对过。
- **失败自动预检（全部工具）**：任何调用失败（`isError` 或 `meta.success=false`，经 `CallTool` 时看内层结果）时，引擎把 `meta.preflight` 附进响应——缺参 / 未知与大小写错的参数名（给最接近的名字）/ 类型 / 不在文档备选值里（`allowedValues`）/ 未满足的前提 / 一条示例 / 下一步。AI 拿到失败的同时拿到改法，不必再调 `PreflightToolCall`，成功响应一字不改。
- **参数词汇表 `ParameterVocabulary`**：2204 个参数里 1488 个没有自己的 `[Description]`（213 个工具）；同名参数在全表意思相同（`dryRun`、`softwarePath`、`devicePathJson`、`offset`、`limit`、`confirm*`……），词汇表给出 79 个通用描述，注入没有描述的 schema 属性、预检与派生示例；本版另手写 14 个常用工具的 96 个参数描述（`ManagePlcProtection` / `ManagePlcTableEntries` / `ManageHardwareObject` / `ManagePlcTagDefinition` / `ManagePlcExternalSources` / `UploadStationFromPlc` / `ScanAccessibleDevices` / `ReadTransferRoutes` / `CompileDevice` / `ReadPortalInfo` / `ManageCommunicationConnection` / `ReadCommunicationConnections` / `ManagePlcAlarmTextList` / `ManageProjectLanguage`）。无自身描述的参数 1488 → 1392，其中 1002 个由词汇表覆盖；`manifest/tools-list.json` 新增 `callDiscipline` 统计，构建门禁止该数字回升。
- **示例覆盖 453 个工具**：80 条人工示例之外，其余按签名派生骨架（必填参数 + 描述里的 `e.g.` 值 / 首个备选值 / 按名推断的占位符，标注 derived），用于 `FindTools`、`CallTool` 缺参拒绝、`PreflightToolCall` 与自动预检；列出工具的描述仍只附人工示例（不增 `tools/list` 体积）。
- **`GetRecipe(topic)`**：12 条真机跑通的多步序列（connect-project、plc-scl-block、plc-s7dcl-import、plc-builder、watch-table、cpu-protection、download-plcsim、plcsim-test、hardware-device、hmi-unified-screen、export-import-block、large-response），每步是精确的工具名 + 参数 + 预期结果；构建时按签名校验每一步。服务器指令 / `Bootstrap` 规则 / `SKILL.md` 指向它。
- 离线 2453（+97：`CallDisciplineTests`）。

## [2.7.57] - 2026-09-21

引擎 2.7.57.0（V20/V21 均重建），工具 **452**（+`PreflightToolCall`、`CheckForUpdate`），默认 lite 58 项（两个新工具都在 L0）。详见 [v2.7.57](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.57.md)。维护者 2026-09-21 定下的第二件事：更新器 + 规范 AI 调用；2.7.56 真机通过（`Connect` 多进程按名附加、不自启）。

- **更新器 `scripts/operations/Update-Engine.ps1`**（随交付包）：在解压好的交付包里就地更新——读 `manifest/delivery.json` 的当前版本；**引擎（`TiaMcpServer.exe` / `TiaMcpConfigurator.exe`）在运行就拒绝并列出 pid，从不杀进程**（维护者要求"先关再更"，不做热更新）；从 GitHub Releases 取最新版（API 被限流时改读发布页的重定向与 expanded_assets 片段），或 `-ZipPath` 离线更新；下载 ZIP + `.sha256` 并校验（无 sidecar 需显式 `-SkipHashCheck`）；备份当前安装到 `.previous\<包名>\`（留两份），整体替换 `runtime\` / `manifest\`、覆盖其余文件；`-Check` 只比版本，`-Rollback` 换回上一版，`-Version vX.Y.Z` 指定版本，`-Force` 重装。本机在 2.7.55 的解压包上验证：离线更新到 2.7.56、回滚到 2.7.55、`-Check` 走发布页回退、伪 `TiaMcpServer.exe` 在跑时拒绝。
- **`CheckForUpdate`**（只读，`[L0][Diagnostics][SESSION]`）：比较引擎版本与最新 Release，回报 ZIP 名 / 大小 / 下载地址 / `.sha256`、`installRoot`、`updaterScript` 与四步更新说明；API 限流时自动改读发布页；不改任何文件。
- **`PreflightToolCall(name, argumentsJson)`**（`[L0][Meta][SESSION]`）：**不执行**地检查一次计划中的调用——工具名解析（打错字给候选）、按真实签名校验参数（缺必填 / 未知或大小写错的参数名并给最接近的名字 / 类型不对 / 不在文档备选值里 / `CallTool` 会做的自动转换）、操作类别与注意事项、`dryRun` / `confirm*` 标志的实际效果、会话前提（是否已连接、是否已绑工程）、一条示例；`Meta.ok` = 参数能绑定，`Meta.success` = 还满足前提。纯逻辑 `PreflightLogic`（备选值解析支持 `a | b`、`a/b`、`(a, b)` 三种写法，排除 `e.g.` 与带连字符的散文）。
- **工具示例表 `ToolExamples`**（80 条，常用与真机验证过的工具）：附在每个列出工具的协议描述末尾（`Example: {...} (说明).`，lite 档 58 个里 43 个有）、`FindTools` 结果、`CallTool` 缺参拒绝与 `PreflightToolCall`；`Generate-ToolsListFromAssembly.ps1` 在构建时按真实签名校验每条示例（参数名精确、必填齐全、工具存在），`manifest/tools-list.json` 每行新增 `example`。
- 服务器指令与 `Bootstrap` 规则新增 "PLAN, DO NOT PROBE"：调用不熟悉的工具之前、用户纠正之后先 `PreflightToolCall`；`SKILL.md` 同步。
- `Connect`：名字不存在时消息末尾不再双句号。离线 2356（+138）。

## [2.7.56] - 2026-09-21

引擎 2.7.56.0（V20/V21 均重建），工具 450 不变，默认 lite 56 项不变。详见 [v2.7.56](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.56.md)。2.7.55 部署后的收口结果与 `Connect` 的多进程修复。

- **2.7.55 真机**：`RunPlcSimAdvancedTestScenario singleStep` PASSED 8/8、4/4——`operatingModeApplied SingleStep_C`、`cyclesStepped 5`（71 ms）、`Cycles` 304→309 恰好 +5、`Start=false` 后 2 周期不增，**在线族收口**；`SaveProject` 通过（`项目1` 含 `MCP_STD` + 程序、两台 CPU 的保护设置、监控表两行）。
- **`Connect` 多进程缺陷（真机）**：引擎重启后调用 `Connect` 时虚拟机开着两个 TIA 进程（维护者的 `AutomaticDipCoatingMachine` pid 15100 与 `项目1` pid 4840），两次 30 s 附加都没答复，旧代码于是**启动了第三个空 TIA 实例**（pid 15748）并绑在上面；MCP 客户端早已超时，`GetState` 显示 `project '-'`，`AttachToOpenProject {projectName:"项目1"}` 才换回 4840。修：`ConnectPortal(projectName, allowStart, info)`——有进程时只附加：`projectName` 命中的进程优先（命中即停，不再逐个探测），否则第一个有工程 / 会话的，再否则第一个可附加的；全部附不上 → `PortalException` 逐进程说明（超时毫秒 / 异常文案）并提示"TIA 可能正弹 Openness 访问对话框 / 实例忙 / 重试 / `ListPortalProcessProjects` / `allowStart=true` 或 `ConnectIsolated`"，**不自启**；只有 `GetProcesses()` 为空（或 `allowStart=true` 且无可附加）才 `new TiaPortal`。每进程等待 20 s、总预算 45 s。`Connect` 工具新增 `projectName`（命中时同时记为期望工程）与 `allowStart`（默认 false），`Meta` 回报 `processCount` / `candidates` / `boundProcessId` / `startedNew` / `attachElapsedMs` / `warning`。纯逻辑 `ConnectLogic`（离线 +7 = 2218）。空实例仍没有工具能关（引擎不杀别人的进程），要在 TIA 机器上手动关。

## [2.7.55] - 2026-09-21

引擎 2.7.55.0（V20/V21 均重建），工具 450 不变，默认 lite 56 项不变。详见 [v2.7.55](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.55.md)。2.7.54 部署后的在线族收尾。

- **2.7.54 真机**：`RunPlcSimAdvancedTestScenario {mode:"singleStep"}` 的模式切换生效（`operatingModeApplied SingleStep_CP`，写 / 断言步之间实例 `Freeze`），Running 断言通过，但 `{cycles:5}` 后 `Cycles` 只从 303 到 304、整个场景 44 ms——手册 "SingleStep operating modes"：`RunToNextSyncPoint()` 只是解除冻结并立即返回，实例自己跑到下一个同步点才再次 `Freeze`，连发 5 次里 4 次落在还在跑的实例上。`UploadStationFromPlc {targetIpAddress:"192.168.0.1", pgPcInterface:"PLCSIM"}`：接口去重生效（PN/IE `PLCSIM #1`；工程级提供者的三个模式是 MPI / PROFIBUS / PN/IE），项目级扫描把 Softbus 实例列为 `192.168.0.1`（虽已配置 192.168.0.3），预览通过（地址在 PLCSIM 接口上创建），真跑被 TIA 拒 "The selected object cannot be uploaded from the device."——从 PLCSIM Advanced 实例上载站是 TIA 侧不支持，设备数仍 5。`GoOnline MCP_PLC` 现在回报 "Connection to device cannot be established. Online: The connection to the target module cannot be established." 与 `onlineStateAfter Offline`（实例已改为 MCP_STD / 192.168.0.3，预期）。
- **修单步场景**：`PlcSimAdvancedChannel.StepCycles` 每个周期先等 `OperatingState == Freeze`、`RunToNextSyncPoint()`、再等 `Freeze`（每周期 5 s 预算、2 ms 轮询；超时把步标失败并写明第几个同步点没到），`cyclesStepped` / `waitedMs` / `stateAfterSteps` 回报；`singleStep` 改为优先 `SingleStep_C`（只在周期控制点冻结——每周期一个同步点，`cycles:N` 恰好 N 个周期），其次 `SingleStep_CP`（读过程映像前多一个同步点）、`SingleStep`。离线 +1（2211）。

## [2.7.54] - 2026-09-21

引擎 2.7.54.0（V20/V21 均重建），工具 450 不变，默认 lite 56 项不变。详见 [v2.7.54](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.54.md)。2.7.53 部署后**在线族在 PLCSIM Advanced 上全链走通**，三处小修。

- **2.7.53 真机通过**：`ManagePlcProtection read` 报 `MCP_PLC` `NoAccess` / `WithoutPassword`；`setAccessLevel FullAccessIncludingFailsafe` 与 `protectMasterSecret` 读回一致；`CompileDevice MCP_PLC` 0 错 3 警。F-CPU 的 `DownloadToPlc` 被 TIA 拒 "Loading or overloading fail-safe data in Openness is not permitted."——Openness 不能下载故障安全数据，是官方规则，`MCP_PLC` 上的在线族到此为止。按维护者规则新建标准 CPU **`MCP_STD`**（CPU 1515-2 PN V2.9，`AddDeviceWithFallback` + `ConnectDeviceNodesToProfinetSubnet MCP_PN`，X1 192.168.0.3；TIA V21 新建默认同样 `NoAccess` + `WithoutPassword`）→ `setAccessLevel FullAccess` + `protectMasterSecret` → `CompileDevice` 0 错 → `DownloadToPlc {pgPcInterface:"PLCSIM", targetIpAddress:"192.168.0.1", masterSecretPassword}` **Success**（首次走 created 地址，`PlcMasterSecretPassword` 提示由 `masterSecretPassword` 应答；实例变成 CPU1515 "MCP_STD" 192.168.0.3 RUN）→ `GoOnline` **Online** → `GetOnlineState` Online → `CompareSoftwareToOnline` 0 差异 → SCL 外部源生成 `MCP_SimDB` / `MCP_SimLogic` / `Main`（`WritePlcSclSourceFile` + `ManagePlcExternalSources createFromFile / generateBlocks`；SCL 里 `Counter` 是保留字）→ 再次下载 Success（子网路由）→ `ReadPlcSimAdvancedTags` 列出 5 个 DB 标签并读值 → `WritePlcSimAdvancedTags` `Speed 12.5` 写回读 → `RunPlcSimAdvancedTestScenario`（default 模式）**PASSED** 6/6、2/2 断言 → `GoOffline`。`ReadPlcBlockFingerprints` 在 1515-2 PN V2.9 上同样 `FingerprintDataProvider` 为 null（TIA 侧）。
- **修 `RunPlcSimAdvancedTestScenario singleStep`**：8.0 API 的 `EOperatingMode` 没有 `SingleStep`，只有 `SingleStep_C / _CT / _P / _CP / _CPT / _Bus` 与 `TimespanSynchronized_*`（手册 "EOperatingMode"）；`PlcSimAdvancedLogic.OperatingModeCandidates` 先试 `SingleStep_CP`（循环程序 + 过程映像，即旧的 SingleStep）再 `SingleStep_C` 再 `SingleStep`，`data.operatingModeApplied` 回报实际名。离线 +2（2210）。
- **修 `UploadStationFromPlc` 的接口歧义**：Softbus 下工程级 `StationUploadProvider.Configuration` 把 "PLCSIM (#1)" 按连接模式列了三遍（PN/IE / PROFIBUS / MPI），精确名匹配到 3 个被当成歧义拒绝；同名同号视为同一块网卡，PN/IE 模式优先，歧义信息带模式名。
- **`GoOnline` 失败文案**：`EngineeringTargetInvocationException` 外层只有 "Error when calling method 'GoOnline'"，现在把内层异常链（` <- ` 连接）与 TIA 当前 `OnlineProvider.State` 一起回报（`State` 用 TIA 的值，`Incompatible` 附"先下载"提示）。

## [2.7.53] - 2026-09-21

引擎 2.7.53.0（V20/V21 均重建），**工具 450**（新增 `ManagePlcProtection`、`CompileDevice`），默认 lite 56 项不变。详见 [v2.7.53](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.53.md)。2.7.52 部署后的真机结果：在线族过了 TLS，卡在 F-CPU V2.9 的安全设置——本版补工具。

- **2.7.52 真机**：`GoOnline {ipAddress:"192.168.0.1", pgPcInterface:"PLCSIM"}` 的 `meta.tlsVerification` 记录 `plcName MCP_PLC`、`verificationInfo "certificate not matching"`、`NonVerified → Trusted`——TLS 提示确实经 `OnlineLegitimation` 来、答完 TIA 记住（第二次不再问）；`GoOnline` 仍抛无正文的异常，但 `GetOnlineState` 报 `Incompatible`（"online but firmware/config mismatch"）：连接已建立，只是 PLCSIM 实例还没下载过。`DownloadToPlc` 同路由报 "硬件配置编译完成，但出现错误"——用反射 `Device.GetService<ICompilable>().Compile()` 看到 3 个错误：访问级别高于"完全访问"却没设完全访问密码（`PlcProtectionAccessLevel = NoAccess`）、"Password for confidential PLC configuration data is not configured"、"The PLC communication certificate cannot be configured without the password"。这两项设置此前没有任何工具能改，反射桥也传不了枚举 / `SecureString`。
- **新增 `ManagePlcProtection`**（官方页 "Access level setting" / "Managing PLC Master Secret in PLCs"）：CPU 设备项上的 `PlcAccessLevelProvider`（`read` 回报 `PlcProtectionAccessLevel`；`setAccessLevel` FullAccess / ReadAccess / HMIAccess / NoAccess / FullAccessIncludingFailsafe；`setAccessPassword` / `resetAccessPassword`，只对比所选级别宽松的级别）与 `PlcMasterSecretConfigurator`（`read` 回报 `MasterSecretConfiguration` None / WithoutPassword / WithPassword / WithPasswordAllDataProtection；`protectMasterSecret` / `changeMasterSecret` / `unprotectMasterSecret` / `resetMasterSecret`；V21 另有 `protectAllConfiguration` / `unprotectAllConfiguration`），`itemPathJson []` 自动找站的 CPU 项，密码走 `SecureString` 不回显，改后读回状态；默认预览，真跑要 `dryRun=false` + `confirmChange=true`。纯逻辑 `PlcProtectionLogic`（离线 +9 = 2208）。
- **新增 `CompileDevice`**：设备（或设备项）的 `ICompilable.Compile()` 硬件编译，诊断按 `CollectCompilerMessages` 摊平（errors / warnings / nodes）——`DownloadToPlc` 之前 TIA 跑的就是它，此前只有软件编译工具。
- **反射桥**：`InvokeObject` / `InvokeService` 的参数绑定支持枚举名（`Enum.Parse`，不分大小写）与 `SecureString`（从字符串），以后类似缺口可以先用桥接顶上。
- 形状检查 V20 2805 / V21 3097（`MasterSecretConfiguration.WithPasswordAllDataProtection` 与三个 `*AllPlcConfiguration` 方法是 V21 独有）。

## [2.7.52] - 2026-09-21

引擎 2.7.52.0（V20/V21 均重建），工具 448 不变，默认 lite 56 项不变。详见 [v2.7.52](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.52.md)。2.7.51 部署后的真机结果与在线族的 TLS 信任修复。

- **2.7.51 真机通过**：`SetWatchTableModifyValue` 绝对地址行 appended（TIA 定 `DisplayFormat` Bool）、符号行 updated（保留 `%I0.0`），`readbackVerified` 都 true，`ManagePlcTableEntries read` 核对 2 行——`ModifyIntention` 读回仍 false：TIA 不按 `ModifyValue` 推导，它是行的"修改"勾选框且 Openness 只读，经 API 只能预置值和触发器。`ReadPlcSimAdvancedInstances` 报 `api.networkMode=TCPIPSingleAdapter`、`managerMembers='SimulationRuntimeManager.NetworkMode {get;set}'`；`powerOff → unregister → register … Softbus` 经全局网络模式通过（`TCPIPSingleAdapter → Softbus`，实例读回 Softbus，`powerOn` 后 `controllerIP 192.168.0.1`）；`ReadTransferRoutes` 只剩 PC 接口 "PLCSIM"（两块物理网卡不再列出），`CheckDownloadReadiness` Ready，`ScanAccessibleDevices` 在 PLCSIM 接口上看到 `S7-1500 CPU:192.168.0.1`——PG 侧不再需要网卡 IP。
- **在线族的真正阻塞（真机 + 官方页）**：`GoOnline {ipAddress:"192.168.0.1", pgPcInterface:"PLCSIM"}` 报 "Connection to device cannot be established. The device is not trusted. Please check the certificate."，`DownloadToPlc` 同路由报 "连接到模块 MCP_PLC 失败"——S7-1500 FW ≥ 2.9（含 PLCSIM Advanced）首次连接会在 `ConnectionConfiguration.OnlineLegitimation` 上抛 `TlsVerificationConfiguration`，官方答法是 `CurrentSelection = Trusted`；引擎的处理器只在给了密码时才订阅，所以提示从没被应答。现在 `GoOnline` / `DownloadToPlc` / `UploadStationFromPlc` / `UploadDeviceParameters` / `ReadPlcBlockFingerprints` 总是订阅 `OnlineLegitimation`，新参数 `trustDeviceCertificate`（默认 true）把提示答成 `Trusted`（与 TIA 界面里的同一个提示；false 时 TIA 拒绝连接），`Meta.tlsVerification` 记录 `plcName` / `verificationInfo` / 前后选择。纯逻辑 `BaseLeftoversLogic.TlsSelectionToApply`（离线 +2 = 2199）。
- **顺手补齐**：`GoOnline` 的响应现在带 Meta（`success` / `route` / `tlsVerification` / `error`）；`SetWatchTableModifyValue`、`CheckDownloadReadiness`、`DownloadToPlc` 的 Meta 带 `success`（此前桥接报 `operationStatus unknown`）；`ManagePlcSimAdvancedInstance` 的 `data.api.networkMode` 改为动作之后的值。

## [2.7.51] - 2026-09-21

引擎 2.7.51.0（V20/V21 均重建），工具 448 不变，默认 lite 56 项不变。详见 [v2.7.51](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.51.md)。2.7.50 部署后的真机结果与三处再修。

- **2.7.50 真机通过**：`ManagePlcTableEntries deleteTable` 把根级的 `MCP_WT_1` … `MCP_WT_5` 逐张删掉并读回缺席（`GetPlcWatchTables` 只剩 `MCP_W/MCP_WT`），工程已保存；`ManagePlcSimAdvancedInstance register / powerOn` 与 `ScanAccessibleDevices`（虚拟网卡上按 MAC 看到 `MCP_SIM`）通过；`ReadPlcSimAdvancedInstances memberFilter` 列出了实例对象的真实成员。
- **监控表行（真机）**：SimaticML 往返的 `Import(Override)` 被 TIA 拒 "Cannot update the 'PlcWatchTableEntry' object … 'set_ModifyIntention' is not supported … The property 'ModifyIntention' is read-only"——`ModifyIntention` 由 TIA 自己按 `ModifyValue` 推导，不能写。`WatchTableEntryXml.Upsert` 不再写它，并在导入前把导出带出来的 `ModifyIntention` 从每一行剥掉（`StripReadOnlyAttributes`）。离线新增 1 项。
- **PLCSIM Advanced 6+（真机 + 手册）**：8.0 API 的 `CommunicationInterface` 在实例类与 `IInstance` 上都只有 getter，也没有任何 `Set…` 方法（`memberFilter` 证实）；手册 "Interfaces for IInstances" 明说 "This property is now read-only. To set the network mode, refer to the NetworkMode section"——接口选择是全局的 `SimulationRuntimeManager.NetworkMode`（`ENetworkMode` `TCPIPMultipleAdapter` / `TCPIPSingleAdapter` / `Softbus`，有实例在跑时 API 以 `InstanceAlreadyRunning` 拒绝）。`communicationInterface` 现在先试实例 setter（PLCSIM Advanced ≤ 5），没有就映射到管理器网络模式（`Softbus` → `Softbus`，`TCPIP` 保留当前 TCPIP 变体、否则 `TCPIPMultipleAdapter`，`ENetworkMode` 名照收），`data.communicationInterfaceRoute` 回报路线与前后模式；`ReadPlcSimAdvancedInstances` 回报 `api.networkMode`，`memberFilter` 同时列出 `managerMembers`。离线新增 5 项（2197）。
- **站上载（真机 + 官方页）**：`UploadStationFromPlc {targetIpAddress:"02-C0-A8-00-C8-00"}` 在虚拟网卡上 `ConfigurationAddressComposition.Create` 报 "does not specify a valid address"——官方页只用 IP 建地址，MAC 不是合法目标；未下载过的 PLCSIM 实例 IP 为 0.0.0.0，先下载才有 IP。拒绝信息与描述现在明说只收 IP。
- **仍待环境**：`DownloadToPlc` / `GoOnline` / `CompareSoftwareToOnline` 等在线族需要 PG 侧——虚拟网卡配 192.168.0.x/24，或部署本版后 `register … communicationInterface:"Softbus"` 让 TIA 走 "PLCSIM" 接口。

## [2.7.50] - 2026-09-21

引擎 2.7.50.0（V20/V21 均重建），工具 448 不变，默认 lite 56 项不变。详见 [v2.7.50](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.50.md)。2.7.49 部署后的真机结果与两处再修。

- **2.7.49 真机**：`DownloadToPlc` / `GoOnline` 的路由选择通过（`-> address 192.168.0.1 (subnet MCP_PN)`），TIA 真正发起下载 / 连接，失败在 PG 侧（虚拟网卡 "Siemens PLCSIM Virtual Ethernet Adapter" 没有 IP："连接到模块 MCP_PLC 失败" / "The connection partner is not responding"）——环境项，给网卡配 192.168.0.x 后重跑；`GetTechnologyObjects` 递归生效（MCP_TO 里的 PID 列出）；`WritePlcSimAdvancedTags` / `RunPlcSimAdvancedTestScenario` 的失败如实回报；powerOff 文案正确。
- **监控表条目（真机 + PublicAPI）**：2.7.49 的 `Entries.Create()` + `SetAttribute` 也不行——`Create()` 只建注释行（`PlcTableCommentEntry`），`Address` / `Name` / `ModifyValue` 对它都 "not supported"；类型化 API 根本建不了带变量的行。而且旧代码只在根级找表，`MCP_WT` 在 `MCP_W` 文件夹里，于是每次调用都新建一张（真机留下 `MCP_WT_1` … `MCP_WT_5`）。`SetWatchTableModifyValue` 现在走官方 SimaticML 往返：`PlcWatchTable.Export` → XML 里加 / 改 `PlcWatchTableEntry` 行（绝对地址进 `Address`，符号按 TIA 的写法逐段加引号进 `Name`）→ `PlcWatchTableComposition.Import(ImportOptions.Override)` 回它自己的组 → 类型化读回（`meta.after` / `readbackVerified`）；表按组路径或全树查找，多处同名拒绝。`ManagePlcTableEntries` 新增 `deleteTable`（此前没有任何工具能删监控表）。离线新增 12 项测试（2191）。
- **PLCSIM Advanced**：`register … communicationInterface` 在 8.0 API 上仍失败——实例类与其全部接口都没有可写的 `CommunicationInterface` 属性；现在再试 `SetCommunicationInterface()` / `set_CommunicationInterface()` 方法，仍不行时拒绝信息列出所有同名成员；`ReadPlcSimAdvancedInstances` 新增 `memberFilter` 诊断参数。
- **站上载**：工程级 `StationUploadProvider` 的 PC 接口既无目标接口也无子网，扫描到的 MAC 建不了地址；再加 `ConfigurationPcInterface.Addresses.Create` 一级。

## [2.7.49] - 2026-09-21

引擎 2.7.49.0（V20/V21 均重建），工具 448 不变，默认 lite 56 项不变。详见 [v2.7.49](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.49.md)。2.7.48 部署后在 `项目1` 跑了 OPC UA 清理、PID 工艺对象往返和对 PLCSIM Advanced 实例 `MCP_SIM` 的在线族——在线族被两处缺陷挡住，本版修。

- **2.7.48 真机通过**：`ManageOpcUaInterface delete` 删掉空接口后 `MCP_PLC` 编译 Success；`PID_Compact 2.3` 的 `ExportTechnologyObject` / `ExportTechnologyObjectsToDirectory` / 删除 / `ImportTechnologyObject`（进 MCP_TO 文件夹）/ `ImportTechnologyObjectsFromDirectory` 全部通过（`TO_SpeedAxis 5.0` 没有驱动报文不能编译一致，TIA 按规则拒绝导出）；`ScanAccessibleDevices` 在 PLCSIM 虚拟网卡上按 MAC 找到实例；`ManagePlcDataBlockSnapshot createSnapshot / exportSnapshot`、`GetOnlineState` / `GoOffline` / `GoOfflineAll` / `CheckDownloadReadiness` 通过。
- **下载 / 上线路由（真机）**：`DownloadToPlc {targetIpAddress:"192.168.0.1"}` 报 "No download route reaches"——路由树里 CPU 的配置 IP 只在 `ConfigurationPcInterface.Subnets["MCP_PN"].Addresses` 下（目标接口 `1 X1` 没有地址），而引擎只查 `TargetInterfaces[].Addresses`；`GoOnline` 从不套用路由（`GoOnline()` 用 TIA 上次的路由），首次上线永远 "The connection cannot be established"。现在：地址按目标接口 → 子网 / 网关 查找，都没有时按官方 `ConfigurationAddressComposition.Create(ip)` 在目标接口上建（首次下载到 PLCSIM Advanced 实例 / 出厂 CPU）并走 5 参 `Download(IConfiguration, ConfigurationAddress, …)`；`GoOnline` 新增 `pgPcInterface`，选路由后走 `GoOnline(ConfigurationAddress)`（V20 只有 `GoOnline()`，先 `ApplyConfiguration(address)`）；`ReadPlcBlockFingerprints` / `UploadDeviceParameters` / `UploadStationFromPlc` 同样接受子网 / 网关地址，站上载对扫描到的 IP / MAC 也能建地址。
- **PLCSIM Advanced（真机）**：`ManagePlcSimAdvancedInstance register/powerOn … communicationInterface` 抛 "未找到属性设置方法"——运行时实例类的公开 `CommunicationInterface` / `OperatingMode` 是只读的，setter 在 `IInstance` 接口上；`RegisterInstance` 已经建出实例而工具报失败。现在经接口 setter 写；`WritePlcSimAdvancedTags` "Wrote 0/1" 与 `RunPlcSimAdvancedTestScenario` "Scenario FAILED" 不再报 `operationSuccess=true`；powerOff 后的空状态有文案。
- **监控表（真机 + PublicAPI）**：`SetWatchTableModifyValue` 永远 "Could not create entry"——`PlcWatchTable.Entries` 是 `PlcTableCommentEntryComposition`，工厂只有无参 `Create()`，条目的类型化属性全部只读；改为 `Create()` + `SetAttribute("Address"|"Name" / "ModifyValue" / "ModifyTrigger")` 并 `GetAttribute` 读回，读回不符时如实报失败。
- **工艺对象**：`GetTechnologyObjects` 只列根组（导入进 `MCP_TO` 文件夹的 TO 报 0 个）；现在递归用户文件夹并回报 `Folder`；`ExportTechnologyObject` 接受 `文件夹/名`；`ExportTechnologyObjectsToDirectory` 把文件夹里的 TO 导出到同名子目录。离线新增 16 项测试（2179）。

## [2.7.48] - 2026-09-21

引擎 2.7.48.0（V20/V21 均重建），**工具 448**（新增 `ManageOpcUaInterface`），默认 lite 56 项不变。详见 [v2.7.48](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.48.md)。2.7.46 / 2.7.47 部署后在 `项目1` 重跑台账 🔁 行与刻意绕开的项目的结果。

- **重跑结果**：45 行 🔁 里 43 行转为通过（标签注释、桥接导出、真实文件路径、DB 编号、交叉引用、报警类 .DAT、ProDiag、系统诊断 .dat、PROFINET 子网连接 PLC↔TP700、导轨插 DI16 与地址改写、端口互连、属性多备选、经典变量表递归、`ImportHmiScreen` 剥属性后导入成功、全局库、`ImportOpcUaInterface` 诚实报错、安全自检、DCC 默认值、Unified 面板旧版本守卫……）；宽松绑定四类写法全部生效。
- **刻意绕开的项也跑了**：`SaveAsProject` / `RetrieveProjectArchive` / `ScaffoldProject`（真建工程，7 步全过）/ `CreateProject` 通过；工艺对象 `PID_Compact 2.3`、`TO_SpeedAxis 5.0`、`TO_PositioningAxis 5.0` 都能建——**crash ⑨ 只在 `TO_PositioningAxis 6.0`**（CPU 不提供的版本不被干净拒绝而是退出），描述改为"用官方表的最低版本"；`ReadMotionAxisConfiguration` / `ManageMotionAxis` / `ConfigureMotionHardwareConnection` 在自建轴上通过。
- **新的 TIA 退出点 ⑩ 与守卫**：经典画面 XML 的 Width/Height 与面板不一致（构建器默认 640×480，TP700 是 800×480）→ `NonRecoverableException "The screen size does not match the device"`，TIA 退出。`ImportHmiScreen` 现在先比对面板已有画面或硬件目录描述里的分辨率（"800 x 480 像素"），不一致或查不到就拒绝；三个经典画面构建器的描述标明尺寸要求。
- **修复**：`ImportTechnologyObject` 反射找错属性名（`TechnologyObjectGroup`），改为类型化 `TechnologicalObjectGroup`；`ExportTechnologyObjectsToDirectory` 空消息；`WriteClassicHmiMinimalPackageFiles` 忽略 `packageName`；8 处 "Invalid … action." 拒绝信息改为列出合法值（宽松绑定的大小写重试才有依据）。
- **新增**：`ManageOpcUaInterface`（read / delete 一个 OPC UA 服务器接口 / SIMATIC 接口 / 引用命名空间）——2.7.45 假成功留下的空接口让整个 PLC 编译失败，此前没有任何工具能删它；`ManagePlcSimAdvancedInstance` 新增 `communicationInterface=TCPIP`（PLCSIM Advanced 实例走虚拟网卡，供 `DownloadToPlc` / `GoOnline` 安全地对虚拟 PLC 跑在线族）。
- **事实更正**：虚拟机网段 192.168.0.1 上那台 "CPU 1510SP F（RUN）"是维护者当时开着的 PLCSIM Advanced 实例，不是真实 CPU（现已消失，实例表为空）。

## [2.7.47] - 2026-09-20

引擎 2.7.47.0（V20/V21 均重建），工具 447 不变，默认 lite 56 项不变。详见 [v2.7.47](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.47.md)。针对维护者反映的"AI 调用工具反复出现格式错误"：`CallTool` 桥接做宽松绑定。

- **宽松绑定（CallTool 桥接）**：`argumentsJson` 既可是 JSON 字符串也可直接是对象；`*Json` / 字符串参数给成对象或数组时自动转成其 JSON 文本；数字 / 布尔给成字符串（或 0/1）时自动解析；字符串参数给成数字时取其文本；`action` / `kind` 这类枚举值大小写不对时按拒绝信息里列出的合法值改成规范拼写重试一次；所有规范化都在 `Meta.bridgeNormalizedArguments` 里回报。离线新增 5 项测试（2163）。

## [2.7.46] - 2026-09-20

引擎 2.7.46.0（V20/V21 均重建），工具 447 不变，默认 lite 56 项不变。详见 [v2.7.46](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.46.md)。**全部 447 个工具在自建设备的空工程 `项目1` 上各跑了一遍**（逐工具台账：[真机台账](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/v3.3.0/docs/reference/real-machine-ledger.md)），一天暴露 23 处缺陷与两个新的 TIA 退出点，全部在本版修掉或守住。

- **修复（真机发现，23 处）**：`ManagePlcTagDefinition` 注释（MultilingualText 按语言写）；`CallTool` 桥接调不到 `ExportBlocks` / `ExportTypes`（async 工具的 server/context 参数）、`""` 视为关键字默认值、数组参数接受 JSON 字符串；`ExportBlock` / `ExportType` 回报真实文件；`CreatePlcInstanceDb` 自动编号不再生成 DB0；`GetCrossReferences` 类型化并回报原因；报警类 `.DAT`、文本列表 / 实例文本类型化导出导入；ProDiag 导出不再解析 importOptions；HW 通信连接改从 `CommunicationManagement` 取；PROFINET 子网连接递归扫描面板接口；`PlugDeviceItem` 读回递归；精确硬件路径回退到 `Items`；`DumpDeviceAttributes` 多备选过滤；经典 HMI 变量表递归用户文件夹、未知表 NotFound；`ImportHmiScreen` 剥掉面板版本不支持的属性重试；`ManageGlobalLibrary` 空 openMode；探针不再关掉已打开的库；`ImportOpcUaInterface` 不再假成功；安全自检误报；DCC 两个工具的 `driveObjectNumber` 默认值；`GeneratePlcLoadableFile` / `ManageTechnologyObject` / `ExchangeSystemDiagnosticsSettings` 的错误信息。
- **守卫（TIA 退出点 ⑧ ⑨）**：`AddDevice` / 目录探针拒绝版本主号不等于 Portal 主版本的 WinCC Unified 面板（`/20.0.0.0` 在 V21 上让 TIA 退出）；`ManageTechnologyObject create` 描述标明 `TO_PositioningAxis 6.0` 在 1515F-2 PN V2.9 上让 TIA 退出，建议导入 XML。
- **验证**：离线 2158 项（新增 12 项：标签注释请求逻辑、桥接基础设施参数识别）；形状检查 V20 2789 / V21 3077。真实工程：见台账（265 通过、6 手工单跑、45 本版修复待重跑、22 TIA/环境拒绝、64 只到参数拒绝、7 刻意不跑（虚拟机网段上有维护者的真实 CPU）、12 未跑（需要工艺对象或会新建工程））。

## [2.7.45] - 2026-09-20

引擎 2.7.45.0（V20/V21 均重建），工具 447 不变，默认 lite 56 项不变。详见 [v2.7.45](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.45.md)。在维护者新建的空工程上用自建的临时 S120 首次真机跑通 DCC 全族，顺带修五处。

- **修复（会话绑定）**：`GetState` 的"取第一个可访问工程"重绑现在尊重显式绑定——`AttachToOpenProject` 之后只接受同名工程，绝不静默切到另一 TIA 实例的工程（真机：第二个实例里打开维护者工程后，引擎从 `项目1` 切到 `AutomaticDipCoatingMachine`，临时面板建进了维护者的工程）。
- **新增参数（硬件）**：`PlugDeviceItem` / `GetDevicePlugLocations` 的 `plugOnDevice=true` 以 Device（站）本身为宿主——Startdrive 驱动组件（电机模块，其下电机 / 编码器）只能这样插（官方 "Creating a drive component"，真机 `Device.CanPlugNew("OrderNumber:6SLxx2x-1xxxx-xxxx", name, 65535)` 为 true，设备项上全为 false）；槽位 65535（任意）插入后按新对象名读回并回报真实位置（此前报"未验证"）。
- **修复（DCC）**：`ManageDccPin update` 的 `Value` 按当前值的 CLR 类型转换（真机：ADD 输入是 `System.Single`，Int32 / Double 被拒）；`ManageDccChart` / `ManageDccBlock` 只带 `sequenceIndex` 的 update 不再被拒；描述记录 V5.2 驱动轴才有 `DriveControlChartContainer`、`DccChartInterfaceComposition.Create` 在该固件上不支持。
- **修复（其它）**：`AddDevice` 失败时列出每个 TypeIdentifier 变体的尝试与原因（真机：TP700 Comfort 只看到最后一个变体 `.../V14.0.1.0.0.0` 的错误，目录原样的 `.../14.0.1.0` 为何被拒不可见），并提示用 `SearchHardwareCatalog` 的原样标识；`ExportAlarmInstanceTexts` 描述改指 `ImportPlcAlarmInstanceTexts`（此前写着 "not yet exposed"）。
- **验证**：离线 2146 项（新增 2 项）；形状检查 V20 2789 / V21 3077（新增 4 项）。真实工程（2.7.44 引擎，`项目1`，见 `docs/releases/v2.7.45.md#真机结果`）：DCC 图表 / 子图 / 块 / 引脚连接 / 发布 / 分区 / 顺序 / 导出导入 / 删除 / DCB 库全部通过；S120 电机 / 编码器插入通过，投影读取与 `changeType` 被 TIA 按其规则拒绝。

## [2.7.44] - 2026-09-20

引擎 2.7.44.0（V20/V21 均重建），工具 447 不变，默认 lite 56 项不变。详见 [v2.7.44](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.44.md)。2.7.43 真机重跑首次看到 CFC 空导出的真实结构，修正预检解析器。

- **修复（CFC 预检）**：空导出是 `Document > DocumentInfo / FunctionChartsFolder(Name="Charts") > ObjectList / UsedAlarmClasses`，2.7.43 的解析器把文件夹元素当成一张图表（清单 `["Charts"]`），于是没有图表的 PLC 上 `exportInstructionData` 不会被"无图表"分支拒绝（未跑，否则会再让 TIA 退出）；2.7.44 只认名字含 Chart、且不含 Folder / List、不以 s 结尾的元素（`CfcLogic.IsChartElement`），离线测试改用真实的导出形状。
- **验证**：离线 2144 项（新增 1 项）；形状检查 V20 2785 / V21 3073 不变。真实工程（2.7.43 引擎）：Test Suite 空组拒绝、条件 NotRelevant 引擎侧拒绝（对象未动）、合法条件 update、`changeEvaluationDevice` 驱动拒绝、CFC 未知图表 NotFound 全部通过，TIA 未退出。真实工程（2.7.44 引擎，同日）：CFC 预检对没有图表的 PLC 回 InvalidState（`read MCP_NONE` / `exportInstructionData` / `selectiveExport`），`export` 附 `inventory`（0 张图表），TIA 未退出。

## [2.7.43] - 2026-09-20

引擎 2.7.43.0（V20/V21 均重建），工具 447 不变，默认 lite 56 项不变。详见 [v2.7.43](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.43.md)。2.7.42 真机重跑让 TIA Portal V21 退出三次（CFC 两次、Safety Validation 一次），本版加守卫；引擎本身三次都活着。

- **守卫（CFC）**：`ExchangeCfcCharts selectiveExport / exportInstructionData` 与 `ManageCfcChartProtection` 全部动作先做 `CompleteExport` 预检（临时 ZIP，解析 `Data.xml` 里带 `Name` 的 `*Chart` 元素得到图表清单，`meta.preflight` 报图表数 / 名字 / ZIP 条目 / XML 元素名），PLC 没有图表回 InvalidState、图表名不存在回 NotFound——真机上 `GetChartProtection("MCP_NONE")` 与 `ExportInstructionData` 在没有 CFC 图表文件夹的 1510SP F 上各让 TIA 退出一次；`skipChartPreflight=true` 可跳过（自担风险）；`export` 结果附带解析出的 `inventory`。两个 csproj 引用 `System.IO.Compression`。
- **守卫（Test Suite）**：`RunTestSuiteCase runAll` 对空的系统组回 InvalidState（真机：application 空组 `TestCaseExecutor.Run` 在 TIA 内抛 NullReferenceException，system 空组回 "No test case(s) in the selected project"，只有样式指南空组回 Success）。
- **守卫（Safety Validation）**：`ManageSafetyFunctionCondition create / update` 先按信号用途校验 NotRelevant（OperatingMode 拥有 executedInput，InputCondition 拥有 initialInput + executedInput，Response 拥有 response；TIA 原生拒绝但此前 `Comment` / `SignalName` 已写入，对象半更新，紧接的条件级 `CheckValidity` 让 TIA 退出），写入顺序改为用途 → 输入 → 描述字段；`changeEvaluationDevice` 改从 `DeviceQuery.EvaluationDevices()` 解析（真机：驱动被拒 "not a valid evaluation device"）；条件级 `checkValidity` 的描述标注真机崩溃过一次。
- **验证**：离线 2143 项（新增 7 项：ZIP 清单解析、按用途的 NotRelevant 门）；形状检查 V20 2785 / V21 3073（新增 4 / 5 项）。真实工程（2026-09-20，见 `docs/releases/v2.7.43.md#验证`）：三处守卫都拦住了，TIA 未退出；但 CFC 清单解析把 `FunctionChartsFolder Name="Charts"` 当成图表（2.7.44 修）。

## [2.7.42] - 2026-09-20

引擎 2.7.42.0（V20/V21 均重建），工具 437 → 447，默认 lite 56 项不变。详见 [v2.7.42](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.42.md)。"官方 Openness API 全量对齐"阶段 6 ⑥-③：SafetyValidation + Test Suite + Teamcenter + CFC 选件包——**最后 25 / 122 个功能类型缺口归零，阶段 6 收口**（SafetyValidation 与 Teamcenter 无许可 / 无环境，只有形状检查）。

- **新增（Safety Validation Assistant，V21）**：`ReadSafetyActivationTests`（激活测试 / 用户组 / 评估设备、单个测试的可用设备与 `TestValidity`）、`ManageSafetyActivationTest`（create / createFromTest / createFromMasterCopy / rename / setAuthor / changeEvaluationDevice / checkValidity / generateReport（.xlsx）/ export / import / delete）、`ManageSafetyActivationTestGroup`、`ManageSafetyFunction`（create / createFrom / update / resetTestResult / checkValidity / setTrace / checkTraceValidity / export / import / delete）、`ManageSafetyFunctionCondition`（按 `Conditions` 位置：create / update / checkValidity / delete）；V20 全部回 NotSupportedOnVersion。
- **类型化改造（Test Suite）**：`ReadTestSuiteCases` / `ExchangeTestSuiteCase` / `RunTestSuiteCase` 改为强类型（`RuleSet` / `TestCase` / `SystemTestCase` / `ApplicationTestSet`，三类 `LoadFromFile` 的 `RSLoadOptions` / `TCLoadOptions` / `TSLoadOptions`，执行器全部 `Run` 重载，`TestResultsMessage` 递归读取），新增 `kind` testSet、`importTestSets`、`namesJson` / `runAll`；新增 `ManageTestSuiteCase`（rename / setScope（样式指南 `scopeJson` 对象、应用测试 `PlcSoftware` + 实例 + `ExecutionMode`、系统测试 OPC UA 地址 + 接口类型 + 目录）/ copyScope / createFromMasterCopy / showInEditor）。
- **新增（Teamcenter Gateway）**：`ManageTeamcenterConnection`（connect（密码转 `SecureString`）/ connectSso / disconnect，会话内保存一份 `TcGatewayConnectionInfo`）、`ManageTeamcenterDataset`（checkout / checkin / cancelCheckout / search / download）、`ManageTeamcenterWorkflow`（readCustomAttributes 与九个保存动作，`confirmSave`；自定义属性经 `SetValue(value, ErrorCallback)`）。
- **类型化改造（CFC）**：`ExchangeCfcCharts` 改为强类型并新增 `selectiveExport`（`chartNamesJson`）与 `exportInstructionData`；新增 `ManageCfcChartProtection`（read / add / change / remove）。
- **审计**：有专用引用 629 → 668，完全未触及 158 → 116，未封装功能类型 25 / 122 → **0 / 0**（SafetyValidation 8 / 34、Test Suite 9 / 44、Teamcenter 7 / 37、CFC 1 / 7 全部归零）。
- **验证**：离线 2136 项（新增 80 项）；形状检查 V20 2781 / V21 3068（新增 190 / 257 项）；两版 EXE 回归见 `manifest/release-build.json`。真实工程（2026-09-20，见 `docs/releases/v2.7.42.md#验证`）：Test Suite 三组空表与样式指南空组执行通过，application 空组 `Run` 在 TIA 内抛 NRE；CFC `CompleteExport` 通过，`GetChartProtection`（未知图表）与 `ExportInstructionData` 各让 TIA 退出一次；**Safety Validation Assistant 虚拟机有选件**，激活测试 / 组 / 安全功能 / 条件 / 跟踪 / 有效性 / 报告 / 导出导入 / 删除全链路通过，条件级 `CheckValidity` 在一次半拒绝的 update 之后让 TIA 退出；Teamcenter 提供者存在、无服务器。三次退出引擎都活着（2.7.41 存活路径首次真机验证）。守卫见 2.7.43。

## [2.7.41] - 2026-09-20

引擎 2.7.41.0（V20/V21 均重建），工具 437 不变，默认 lite 56 项不变。详见 [v2.7.41](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.41.md)。2.7.40 真机：TIA Portal 退出后 MCP 引擎进程也随之崩溃（退出码 0xE0434352，"Exception.ToString() 失败"），本版让引擎活下来并再加一处 Startdrive 守卫。

- **引擎存活**：`App.config` 启用 `legacyUnhandledExceptionPolicy`（Openness 后台线程在 TIA 退出后抛出的异常不再终止进程），`Program.cs` 以不调用 `ToString()` / `Message` 优先的方式把未处理异常与未观察的任务异常记进诊断日志；`GetState` 在绑定的 TIA 进程已不在时直接回 `isConnected=false` + `portalProcess.processAlive=false`，不再抛 "disposed"。
- **守卫（Startdrive）**：`ManageDriveTelegrams` 对没有任何报文（未联网）的驱动对象拒绝 check / insert / erase（新建 G120C 上 `CanInsertAdditionalTelegram` 抛 "Invalid operation"、`CanInsertTelegram(700, SupplementaryTelegram)` 让 TIA 退出）。
- **PLCSIM Advanced 桥**：维护者报告 2.7.38 在连续读写 15–30 次后引擎崩溃 5 次（与并发无关）——桥不再每次调用都 `CreateInterface` / `UpdateTagList` / `Dispose`，改为每个实例名缓存一个 `IInstance` 接口、变量表只装载一次（"not found" 时刷新重试）、所有 API 调用串行；`unregister` / `powerOff` / `memoryReset` 与异常后释放接口；结果里 `interface` 报缓存状态。未在真实 PLCSIM 上验证。
- **验证**：离线 2056 项；形状检查 V20 2591 / V21 2811 不变。真实工程（2026-09-20，临时 G120C + 临时 S120 CU320-2 PN，全程 TIA 未退出）：报文守卫生效；G120C 的 `setMotorType` → `readMotorConfiguration` → `projectMotorConfiguration` 实做通过，编码器投影被 TIA 拒绝（设备不支持）；S120 的驱动对象号、类型处理器、激活、`Security`、工艺扩展 `activate` / `deactivate` 实做（TRCDATA 0 → 250 参数）、`DriveItemHardwareModule`、CU 参数枚举表通过；门户级 `readPackages` 列出已装 .tec 包；DCC / 在线 / 验收测试在这两台设备上按设计回 NotSupported，DCC 全族仍待带 DCC 的驱动轴对象。

## [2.7.40] - 2026-09-20

引擎 2.7.40.0（V20/V21 均重建），工具 437 不变，默认 lite 56 项不变。详见 [v2.7.40](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.40.md)。2.7.39 真机重跑暴露了三处让 TIA Portal V21 整个退出的 Startdrive 调用（G120C），本版加守卫与诊断。

- **守卫（Startdrive）**：`ManageDriveTelegrams` 在驱动对象已有主报文时不再调用 `CanInsertMainTelegram` / `InsertMainTelegram`（真机上 TIA 在此崩溃；主报文只在 G220 上可增删），`check` 回 `mainTelegramPresent`，`insert` 明确拒绝；`ReadDriveParameters` / `ReadOnlineDriveParameters` 新增 `includeValue`（默认 true），`Value` 改为最后读且可关闭——先读元数据再决定是否读值（真机上读 `r2139` 与新建驱动上未接线的 `p840[0]` 的值让 TIA 退出）；位参数名（`r722.0`）经父参数 `Bits` 解析（`Find` 对点名回 null），`ManageStartdriveParameter` 的读写与 BICO 源同样支持。
- **诊断**：引擎记住所绑定的 TIA Portal 进程 id；`GetState` 的 `hmiReadHealth.portalProcess`、连接失败保护的记录与 `GetState` 失败文案都报告该进程是否还在（`processAlive=false` 时直接说"TIA Portal 进程已不在，重启并重新打开工程后 AttachToOpenProject"），不再让人猜"disposed"到底是句柄陈旧还是进程没了。
- **SiVArc**：`GenerateSiVArc` 先按 `PlcSoftware.Name` 再按所属设备名调 `Sivarc.Generate`，两次都报 "PLC device not found" 时以 InvalidState 说明 SiVArc 只认 HMI 已连接的 PLC（`meta.attempts` 记录两次）；`ManageSivarcTableRule` 描述改正：`ProgramBlock` 赋 null 会被 TIA 拒绝。
- **验证**：离线 2056 项；形状检查 V20 2591 / V21 2811（新增 2 项）。真实工程（2026-09-20，临时设备）：`processAlive` 诊断、`includeValue=false` 元数据读取、`Bits` 位名解析通过；新建未联网 G120C 上的报文 `Can*` 让 TIA 退出，随后引擎进程也崩溃——2.7.41 修。

## [2.7.39] - 2026-09-19

引擎 2.7.39.0（V20/V21 均重建），工具 421 → 437，默认 lite 56 项不变。详见 [v2.7.39](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.39.md)。"官方 Openness API 全量对齐"阶段 6 ⑥-②：Startdrive + DCC 选件包——**Startdrive 34 / 117 与 DCC 13 / 68 功能类型缺口归零**（形状检查；虚拟机装有 Startdrive Advanced + DCC，部署后真机验证）。

- **修复（2.7.38 真机）**：类型化规则工具 `ManageSivarcRule` 改名 `ManageSivarcTableRule`（`CallTool` 的工具映射不分大小写，被旧工具 `ManageSiVArcRule` 遮蔽，lite 模式下不可达），`Check-DeadToolReferences.py` 新增"工具名不分大小写唯一"闸门；`GenerateSiVArc` 改传 PLC 设备名（`Sivarc.Generate` 的 `plcs` 是设备名，真机报 "PLC device '+S1-K1' not found"）；通用 `ManageSiVArcRule delete` 后从锚点重导航再核对（旧组合代理抛 `EngineeringObjectDisposedException`）；`Probe-McpServer.py` 打印 JSON-RPC 错误。
- **新增（Startdrive）**：`ReadDriveObjects`（`DriveObjectContainer` 驱动对象 + 报文 + 功能接口视图 + 工艺扩展 + DCC 摘要 + `ModuleAccessPoint` / V21 `DriveItemHardwareModule`）、`ReadDriveParameters`（`ReadParameters` / `Parameters` 按名 / 按号 / 分页，BICO 源、位、枚举）、`ManageDriveTelegrams`（Can* / Insert* / Erase / ChangeSize / TelegramNumber、V21 SDR 接口与 V20 基接口的 `Connect(Telegram)`）、`ManageDriveFunctions`（驱动对象类型、激活、Function in Use、调试、安全校验和、电机 / 编码器硬件投影与配置条目）、`ManageDriveSecurity`（UMAC / DDE）、`ManageTechnologyExtensions`（驱动对象的扩展与门户的安装包）、`ManageDriveHardwareModule`（V21）、`ManageDriveSafetyAcceptanceTest`（V21）、`ReadOnlineDriveParameters`（ONLINE）、`ManageOnlineDriveFunctions`（ONLINE-WRITE：恢复出厂 / RAM→ROM / 激活）；`ManageStartdriveParameter` 类型化改造（新增 `driveObjectIndex`——G120C 上 `DriveObjectNumber` 不可读——与 BICO 写入）；Startdrive 下载 / 上载提示类型化。
- **新增（DCC）**：`ReadDccCharts`（图表树、分区、接口、块、引脚、DCB 库、执行顺序）、`ManageDccBlock`、`ManageDccPin`（连接 / 发布 / 参数）、`ManageDccChartInterface`、`ManageDccChartPartition`、`ManageDcbLibraries`（V21 `DcbLibraryImporter`）；`ManageDccChart` 类型化改造（子图路径、自动命名、`exportAll` / `readSequence` / `showEditor`、`MoveInRuntimeSequence`、`confirmDelete`）、`ReadDccObject` 类型化驱动解析；39 个 `DccException` 子类分类回报。
- **审计**：有专用引用 573 → 629，完全未触及 255 → 158，未封装功能类型 72 / 307 → 25 / 122（Startdrive 34 / 117 → 0 / 0，DCC 13 / 68 → 0 / 0；剩 SafetyValidation 8 / 34、TestSuite 9 / 44、Teamcenter 7 / 37、CFC 1 / 7）。
- **验证**：离线 2056 项（新增 103 项）；形状检查 V20 2589 / V21 2809（新增 288 / 312 项）；两版 EXE 回归见 `manifest/release-build.json`。真实工程（2026-09-20，临时设备 `MCP_TMP_G120C`）：SiVArc 三处修复中两处通过（`ManageSivarcTableRule` 全链路、通用 delete 重导航），`GenerateSiVArc` 仍报 "PLC device not found"（HMI 无到该 PLC 的连接）；Startdrive 驱动对象 / 报文行 / 参数按名按号分页 / `p1120[0]` 写回 / BICO `p1070[0] ← r2050[1]` 通过；三处调用让 TIA Portal V21 退出（`r2139` 读值、已有主报文时 `CanInsertMainTelegram`、新建驱动上未接线 `p840[0]` 读值），2.7.40 加守卫。

## [2.7.38] - 2026-09-19

引擎 2.7.38.0（V20/V21 均重建），工具 413 → 421，默认 lite 56 项不变。详见 [v2.7.38](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.38.md)。"官方 Openness API 全量对齐"阶段 6 ⑥-①：SiVArc 选件包——**SiVArc 功能类型缺口 33 / 198 归零**（发布时按形状检查；部署后发现虚拟机装有 SiVArc 并完成真机验证）。

- **新增**：`ReadSivarcRuleTree`（六个规则族的类型化文件夹 / 表 / 组 / 规则层次）、`ManageSivarcRuleContainer`（规则文件夹与规则表，含 `CreateFrom(*RuleTableTypeVersion)`）、`ManageSivarcRule`（规则与规则组的 create / createFromMasterCopy / update / delete，类型化属性、库对象与 PLC 块引用、PLC / HMI 设备列）、`ReadSivarcBlockDefinitions` / `ManageSivarcBlockDefinition`（`SivarcDataProvider` 的变量 / 文本定义与 V21 变量成员设置）、`ResolveSivarcExpression`（`ExpressionResolver`）、`ManageSivarcScreenLayout`（V21 `LayoutData`）、`UpgradeSivarcDefinitions`（`SivarcDefinitionsUpgrader`）。类型化改造：`GenerateSiVArc`（类型化 `Sivarc.Generate`、多设备重载、`SivarcGenerationResult` 与递归反馈消息）、`ReadSiVArcRules` / `ManageSiVArcRule` 锚点、`ReadLibraryType typeKind` 新增 `hmiFaceplate` / `hmiVbScript` / `hmiCScript` / `unifiedScriptModule` / `sivarc*` / `dccBlockType`。
- **审计**：有专用引用 505 → 573，完全未触及 322 → 255，未封装功能类型 107 / 515 → 72 / 307（SiVArc 33 / 198 → 0 / 0；SafetyValidation 9 / 43 → 8 / 34 只是 `Condition` 记号的词法误判）。
- **验证**：离线 1953 项（新增 72 项）；形状检查 V20 2301 / V21 2497（新增 344 / 357 项）；两版 EXE 回归见 `manifest/release-build.json`。真实工程（V21 `AutomaticDipCoatingMachine`，2026-09-19，虚拟机装有 SIMATIC Visualization Architect V21）：六族规则树、规则文件夹 / 表建删、类型化规则行、块的变量 / 文本定义与采集设置建改删、`ExpressionResolver`（3 个块实例）、Unified 画面 `LayoutData` 导出、升级 / 生成预览、`typeKind` `unifiedScriptModule` / `hmiUdt` 全部通过；三处缺陷留给 2.7.39（`ManageSivarcRule` 被同名异大小写的旧工具 `ManageSiVArcRule` 在 `CallTool` 映射里遮蔽、`GenerateSiVArc` 要传 PLC 设备名而非 `PlcSoftware.Name`、通用 `ManageSiVArcRule delete` 后在陈旧代理上核对抛 `EngineeringObjectDisposedException`）。

## [2.7.37] - 2026-09-19

引擎 2.7.37.0（V20/V21 均重建），工具 409 → 413，默认 lite 56 项不变。详见 [v2.7.37](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.37.md)。"官方 Openness API 全量对齐"阶段 5：经典 WinCC 文件夹层次——**经典 WinCC 与 WinCC.Extension 的功能类型缺口归零，核心程序集全部收口**。

- **新增**：`ReadClassicHmiScreenTree`（`ScreenSystemFolder` / `ScreenPopupSystemFolder` / `ScreenTemplateSystemFolder` / `ScreenSlideinSystemFolder` 及用户文件夹树、`ScreenOverview` / `ScreenGlobalElements`）、`ManageClassicHmiScreenObject`（`ScreenPopup` / `ScreenTemplate` / `ScreenSlidein` / `ScreenOverview` / `ScreenGlobalElements` 的读 / 导出 / 导入 / 删除）、`ManageClassicHmiFolder`（画面 / 弹出 / 模板 / 变量 / 脚本用户文件夹的读建删）、`ManageClassicHmiGraphic`（V21 `GraphicsProvider` 的 `MultiLingualGraphic`）。类型化改造：`ReadClassicHmiScripts` / `ManageClassicHmiScript`（`VBScriptSystemFolder` / `VBScriptUserFolder` / `VBScript`）、`ReadLibraryType typeKind`（四个经典 HMI 库类型子类）、`EngineeringScalarProperties.Json` 的引擎侧值渲染钩子（`ConstValue` / `NullableDateTime`）。
- **审计**：有专用引用 469 → 505，完全未触及 357 → 322，未封装功能类型 133 / 585 → 107 / 515（经典 WinCC 24 / 59 → 0 / 0，WinCC.Extension 2 / 11 → 0 / 0；只剩选件包）。
- **验证**：离线 1881 项（新增 45 项）；形状检查 V20 1957 / V21 2140（新增 78 / 95 项）；两版 EXE 回归见 `manifest/release-build.json`。真实工程（V21 `AutomaticDipCoatingMachine`，2026-09-19）：四个新工具对 Unified `HMI_RT_1` 和 PLC 目标明确拒绝；`ReadLibraryType typeKind` 在 1,038 个工程库类型上核对（`codeBlock` 425 / `plcType` 454 / `hmiUdt` 4；Unified `ScriptModuleType` 与基类 `LibraryType` 面板回 `other`，2.7.38 补四个子类）；`ConstValue` / `NullableDateTime` 在 Unified 读取里不出现（经典 HMI 专属），钩子无回归。经典 WinCC 实做路径无经典 HMI 工程可验。

## [2.7.36] - 2026-09-19

引擎 2.7.36.0（V20/V21 均重建），工具 408 → 409，默认 lite 56 项不变。详见 [v2.7.36](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.36.md)。2.7.35 真机缺陷修复 + "官方 Openness API 全量对齐"阶段 4 子批次 ④-③：工艺对象映射——**`Siemens.Engineering.Step7.dll` 的功能类型缺口归零，阶段 4 收口**。

- **修复（2.7.35 真机）**：`ManagePlcTableEntries createComment` 后从监控表重新导航计数（旧组合代理 `Count` 陈旧）。
- **新增**：`ReadTechnologyObjectTree`（`TechnologicalInstanceDBGroup` 树 + `TechnologicalParameter` 行 + 类型化 Motion / Ident 视图）。类型化改造：`ReadMotionAxisConfiguration`（`typed` 视图）、`ManageMotionAxis`（`TechnologicalInstanceDBAssociation`、`TOMapping` / `DBMemberMapping`、`IdentTechnologicalObjectProvider`、`AxisEncoderHardwareConnectionInterface` / `TorqueHardwareConnectionInterface` / 测量输入 / 输出凸轮的 `Connect` / `Disconnect`，新增 `Connect(Channel)` 目标）、`ManageTechnologyObject`（`TechnologicalInstanceDBComposition.Create`、`TechnologicalParameterComposition.Find`）、`ConfigureMotionHardwareConnection`（类型化提供者）。
- **审计**：有专用引用 451 → 469，完全未触及 370 → 357，未封装功能类型 139 / 637 → 133 / 585（**Step7 5 / 42 → 0 / 0**）。
- **验证**：离线 1836 项（新增 11 项）；形状检查 V20 1879 / V21 2045（新增 95 / 116 项）；两版 EXE 回归见 `manifest/release-build.json`。真实工程（2026-09-19 重跑，[v2.7.36 真机结果](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.36.md)）：临时建 `TO_SpeedAxis` V9.0 后，类型化树、42 个参数、执行器 / 扭矩接口行、`Connect(DeviceItem)` 到达原生门控（驱动无地址）、通道目标门控、`Disconnect`、删除，以及注释行计数修复全部通过。

## [2.7.35] - 2026-09-19

引擎 2.7.35.0（V20/V21 均重建），工具 402 → 408，默认 lite 56 项不变。详见 [v2.7.35](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.35.md)。2.7.34 真机缺陷修复 + "官方 Openness API 全量对齐"阶段 4 子批次 ④-②：Step7 收尾。

- **修复（2.7.34 真机）**：`ManagePlcSoftwareUnit` 的关系 Create / Delete 回读改为从单元组重新导航（旧组合代理 `Find` 回 null / 抛 `EngineeringObjectDisposedException`）。
- **新增**：`ManagePlcExternalSources`（`PlcExternalSource(Group/UserGroup/SystemGroup)`：文件 / 母本建源、删除、生成块到指定用户组、用户组建改删）、`ReadPlcSystemGroups`（`PlcSystemBlockGroup` 树 + `PlcSystemTypeGroup`）、`ReadPlcTagTableConstants`（`PlcConstant` 行）、`ExchangePlcAlarmTextListsXlsx`（`PlcAlarmTextListProvider` 导出 / 导入）、`ManagePlcTableEntries`（`PlcWatchTableEntry` / `PlcForceTableEntry` / `PlcTableCommentEntry`）、`ExportPlcProDiagInfo`（`CodeBlock.ExportProDIAGInfo`）。类型化改造：监控 / 强制表访问规则、OPC UA `OpcUaCommunicationGroup` / `NamespaceAccessRestriction`、报警类与监控设置结果消息、库类型子类 `typeKind`、`ManagePlcUserGroup` 新增 `watchTables` / `externalSources` 族与类型化组行。
- **审计**：有专用引用 417 → 451，完全未触及 406 → 370，未封装功能类型 162 / 695 → 139 / 637（Step7 28 / 100 → 5 / 42，只剩工艺对象映射）。
- **验证**：离线 1825 项（新增 71 项）；形状检查 V20 1784 / V21 1929（新增 114 / 119 项）；两版 EXE 回归见 `manifest/release-build.json`。真实工程（2026-09-19 重跑，[v2.7.35 真机结果](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.35.md)）：关系回读修复、外部源全生命周期（SCL 文件 → 建源 → 生成 FC 到临时组 → 删）、系统组、79 个系统常量、文本列表 XLSX 的原生拒绝路径、监控表注释行、ProDiag 门控、类型化访问规则 / OPC UA 限制 / 报警类消息 / 库类型种类全部通过；一处缺陷记入 2.7.36（`createComment` 后旧组合代理 `Count` 陈旧）。

## [2.7.34] - 2026-09-19

引擎 2.7.34.0（V20/V21 均重建），工具 396 → 402，默认 lite 56 项不变。详见 [v2.7.34](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.34.md)。2.7.33 真机事务缺陷修复 + "官方 Openness API 全量对齐"阶段 4 子批次 ④-①：Step7 软件单元与 `PlcSoftware` 小服务。

- **修复（2.7.33 真机）**：`RunToolsInTransaction` 内层调用不带 `dryRun` 时跑成预览却回报已提交——`ForceRealExecution` 无论键是否存在都写入 `dryRun=false`。
- **新增**：`ReadPlcSoftwareUnits`（`PlcUnitSystemGroup` / `PlcUnitBase` / `PlcSafetyUnit` / `PlcUnitRelation` 类型化树）、`ManagePlcDocuments`（命名值类型文档与 UDT 的 list / read / export / import / createFromMasterCopy / createFromLibraryType：`PlcDocument` / `PlcDocumentComposition` / `DocumentImportResultForSplDocument` / `DocumentImportResultForTypes` / `DocumentResultMessage`）、`ReadPlcChecksums`（`PlcChecksumProvider`）、`ReadPlcObjectFingerprints`（`FingerprintProvider` / `Fingerprint` / `FingerprintId`）、`ManagePlcBlockWriteProtection`（V21 `PlcBlockWriteProtectionProvider` 状态机）、`ManageProjectCompilationSettings`（V20 `Project` 属性 / V21 `PlcSimulationSettingsProvider` + `VirtualPlcSettingsProvider`）。扩展：`ManagePlcSoftwareUnit` 的 `unitKind=safety` / `createFromMasterCopy` / `commentsJson`，`ReadDeviceItemChannels includeLinkedTags`（V21 `PlcTagProvider.GetLinkedTags`），`UpdateDeviceAddress` 在 V21 经 `ProcessImageProvider` 指派过程映像，`ImportFromDocuments` 的类型化 `DocumentImportResultForBlocks` 与原生消息。
- **审计**：有专用引用 396 → 417，完全未触及 428 → 406，未封装功能类型 178 / 735 → 162 / 695（Step7 44 / 140 → 28 / 100）。
- **验证**：离线 1754 项（新增 87 项）；形状检查 V20 1670 / V21 1810（新增 85 / 102 项）；两版 EXE 回归见 `manifest/release-build.json`。真实工程（2026-09-19 重跑，[v2.7.34 真机结果](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.34.md)）：临时软件单元建 / 改 / 关系 / 删、UDT 文档导出与 Override 导入、校验和、指纹、块写保护整条状态机、编译设置读写、四种模块的通道关联变量、不带 `dryRun` 的事务提交与回滚全部通过；一处缺陷记入 2.7.35（单元关系 Create / Delete 后在同一组合代理上回读失效）。

## [2.7.33] - 2026-09-19

引擎 2.7.33.0（V20/V21 均重建），工具 389 → 396，默认 lite 56 项不变。详见 [v2.7.33](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.33.md)。2.7.32 真机问题修复 + "官方 Openness API 全量对齐"阶段 3 子批次 ③-④：Base 收尾——**`Siemens.Engineering.Base.dll` 的功能类型缺口归零，阶段 3 收口**。

- **修复（2.7.32 真机）**：工程级 `SyslogServerComposition.Create` 让 TIA Portal V21 崩溃——`ManageSyslogServers scope=project create` 只留预览并说明替代路径；`ManagePlcCertificate template` 不再要求 `certificateId`；`RequireUmacDevice` 文案指向设备；`CheckLibraryUpdates` 的 `KeyValuePair` 部件扁平渲染为 `parts`；多 TIA 实例下的改绑守卫（记住显式绑定的工程名，自愈只回绑它，写前核对）。
- **新增**：`ReadPortalInfo`（`TiaPortalProcess` / `TiaPortalSession` / `TiaPortalProduct`、`TextCategories`、`HwUtilities`）、`ReadTransferRoutes`（`Connection.*` 路由树、R/H 提供者）、`ManageHardwareUtilities`（`ModuleInformationProvider`、OPC UA XML 导出、PSC 卡片导出）、`ManageDeviceServiceObjects`（Web 应用、遥控数据点、动态证书管理与 `CertificateSupportedService`）、`ReadObjectIdentifier`（`ObjectIdentifierProvider.GetIdentifier / Find`）、`ShowObjectInEditor`（`IShowable`）、`RunToolsInTransaction`（`ExclusiveAccess.Transaction`，全部成功才 `CommitOnDispose`）。扩展：`OpenProject` 的 UMAC 凭据（`UmacDelegate` / `UmacCredentials`）、`GoOnline` 的 `userName` / `userType`（`OnlineAuthenticationConfiguration`）与 `rhTarget`、`DownloadToPlc` 的 `rhTarget`（`RHDownloadProvider`）、下载 / 上载提示与结果的官方基类、`SetAttributes(pairs, AttributeDelegate)` 批量属性写、`GetCrossReferences` 的类型化 `SourceObject` / `ReferenceObject` 字段、`CompareProjects` 的 `CompareResultElement`、`SearchHardwareCatalog` 的 `CatalogEntry`、多用户 / 版本控制 / 设置的类型化行、错误 meta 附 `ExceptionMessageData`。
- **审计**：分母去掉 internal 的 `CompileProvider` / `Private.ProcessHelper`（1,215 类型）；有专用引用 314 → 396，完全未触及 490 → 428，未封装功能类型 230 / 896 → 178 / 735（Base 52 / 161 → 0 / 0）；`HW.CustomDataTypes.*` 登记为动态覆盖。
- **验证**：离线 1667 项（新增 47 项）；形状检查 V20 1585 / V21 1708（新增 182 / 208 项）；两版 EXE 回归见 `manifest/release-build.json`。真实工程（2026-09-19 重跑）：五处修复、门户诊断、传输路由、硬件工具（含 20 MB OPC UA XML 真实导出）、设备服务对象读取、对象标识往返、事务提交与回滚、类型化交叉引用 / 目录行全部通过。**缺陷**：`RunToolsInTransaction` 内层调用不带 `dryRun` 时按预览执行却回报 `committed=true`（显式 `dryRun:false` 可绕过）——2.7.34 修，见发布说明"真机结果"。

## [2.7.32] - 2026-09-18

引擎 2.7.32.0（V20/V21 均重建），工具 386 → 389，默认 lite 56 项不变。详见 [v2.7.32](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.32.md)。2.7.31 真机缺陷修复 + "官方 Openness API 全量对齐"阶段 3 子批次 ③-③：用户管理与安全。

- **修复（2.7.31 真机）**：库名统一走 `LibraryRef`（`ProjectLibrary` 没有 `Name`，工程库固定标签 + 所属工程），`ReadLibraryOverview` / `CheckLibraryUpdates` / `SynchronizeLibrary` / `ManageLibraryType` / `CompareLibraries` 在工程库上不再抛 "Name is unavailable"；系统库为 null 的 `TypeFolder` / `MasterCopyFolder` 输出 null + 说明，选择集解析对 null 根给明确 `NotFound`；`CheckLibraryUpdates` 在调用 TIA 前拒绝没有类型文件夹的库（TIA 对系统库抛 `NonRecoverableException` 并会触发连接保护）；`ManageGlobalLibrary` 的 `close` / `save` / `saveAs` / `archive` 对系统库说明 "只在 UserGlobalLibrary 上存在"，`openInfo` 回报 `closableThroughApi`。
- **新增（域 `Security`，3 个强类型工具）**：`ManageSyslogServers`（工程级 `SyslogServerProvider.Servers` 的 read / create / update / delete / assignModule / unassignModule，CPU `SysLogConfigurationManager` 的 read / update / createServer / deleteServer）、`ManagePasswordPolicy`（`PasswordPolicyConfigurator` 8 项、`PlcPasswordPolicyService`、`LegacyPlcPasswordPolicyService` 5 项，legacy 官方范围预核）、`ManageUmcUsers`（UMC 用户 / 组的 read / createOffline / importFromServer / rename / activate / deactivate / delete / assignRole / unassignRole；服务器 read / checkConsistency / synchronize；凭据经 `Authentication` 事件、SecureString 不回显）。扩展 `ManagePlcCertificate`（`template`、类型化模板字段 + `subjectAlternativeNamesJson`、`password` 导入、`EnableGlobalCertificatesStore`）与 `ManageProjectUserManagement`（`activateAnonymousUser` / `deactivateAnonymousUser`；设备功能权行带 identifier / group / comment）。
- **审计**：有专用引用 288 → 314，完全未触及 513 → 490，未封装功能类型 239 / 929 → 230 / 896（Base 61 / 194 → 52 / 161，`Siemens.Engineering.Security` / `Umac` 归零）。
- **验证**：离线 1620 项（新增 66 项）；形状检查 V20 1403 / V21 1500（新增 112 / 112 项）；两版 EXE 回归见 `manifest/release-build.json`。真实工程（2026-09-18 重跑）：4 处库缺陷修复、`CompareLibraries` 首次真机到达（396 元素）、`CheckLibraryUpdates` 两种 mode、密码策略三套读写、CPU 级 syslog 读取、offline UMC 用户 / 组全流程、证书模板 + SAN 创建 / 删除、匿名用户预览、类型化设备功能权行全部通过。**工程级 `SyslogServerComposition.Create` 让 TIA Portal 崩溃（两次复现）**；`ManagePlcCertificate template` 误要求 `certificateId`——2.7.33 处理，见发布说明"真机结果"。

## [2.7.31] - 2026-09-18

引擎 2.7.31.0（V20/V21 均重建），工具 380 → 386，默认 lite 56 项不变。详见 [v2.7.31](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.31.md)。2.7.30 真机问题修复 + "官方 Openness API 全量对齐"阶段 3 子批次 ③-②：库深层。

- **修复（2.7.30 真机）**：`ManageNetworkDomain` / `ManageTransferArea` / `ManageDeviceUsers` 的 Create/Delete 核对改为从 owner 重新导航取新组合（旧代理在变更后陈旧：创建后按名查不到、删除后枚举抛 `EngineeringObjectDisposedException`），`Create` 以返回的代理读 `Name`；该异常在预期位置就地捕获（`HmiReadSafety.DisposedObjectOnly`），HMI 快照的全局连接失败保护保持原样；`ReadDeviceItemChannels` 的 `attributeNames` 带 `accessMode`，`UpdateDeviceItemChannel` 写前拒绝只读属性。
- **新增（域 `Library`，6 个强类型工具）**：`ReadLibraryOverview`（`GlobalLibrary` 头 / 历史 / 使用产品、类型文件夹树含一致性 `Status`、母版树含 `ContentDescriptions`）、`ReadLibraryType`（`FindType` / `FindVersion`，版本的 Dependencies / Dependents / MasterCopiesContainingInstances / OriginalLibrary）、`ManageLibraryType`（DoNotUse / SetForUpdate / Name、删除、`LibraryType.UpdateLibrary` / `UpdateProject` 四参重载）、`CheckLibraryUpdates`（`ILibrary.UpdateCheck` 消息树）、`SynchronizeLibrary`（`UpdateLibrary` / `UpdateProject` / `HarmonizeProject` / `CleanUpLibrary`，选择集 + 范围，需 `confirmChange`）、`CompareLibraryObjects`（类型 / 版本 / 母版的 `CompareTo` 详细属性行）。扩展 `ManageGlobalLibrary`（`infos` / `openInfo` / `archive`）与 `ImportLibraryTypeDocuments`（强类型 `TypeCreateTransferResults`、`typePath` + `createOptions` 版本导入、STEP 7 目标环境）。
- **审计**：有专用引用 269 → 288，完全未触及 535 → 513，未封装功能类型 253 / 1,006 → 239 / 929（Base 75 / 271 → 61 / 194，`Siemens.Engineering.Library*` 归零）。
- **验证**：离线 1550 项（新增 44 项）；形状检查 V20 1291 / V21 1388（新增 133 / 133 项）；两版 EXE 回归见 `manifest/release-build.json`。真实工程（2026-09-18 重跑）：三处 2.7.30 修复全部通过；`ManageGlobalLibrary infos` / `openInfo`、全局库 `ReadLibraryOverview` 头与母版树、`ReadLibraryType` 三种入口、`ManageLibraryType` 预览、`CompareLibraryObjects` 三种对象通过。**工程库路径全部失败**——`ProjectLibrary` 没有 `Name` 属性（`ReadLibraryOverview` / `CheckLibraryUpdates` / `SynchronizeLibrary` 与原有 `CompareLibraries`）；系统库 `TypeFolder` 为 null 未守卫；`UpdateCheck` 对系统库触发 TIA `NonRecoverableException` 与连接保护。2.7.32 修，见发布说明"真机结果"。

## [2.7.30] - 2026-09-18

引擎 2.7.30.0（V20/V21 均重建），工具 367 → 380，默认 lite 56 项不变。详见 [v2.7.30](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.30.md)。"官方 Openness API 全量对齐"阶段 3 子批次 ③-①：Base 硬件网络深层。

- **新增（域 `Hardware`，13 个强类型工具）**：`ReadIoSystems` / `ManageIoSystem`（`IoController.CreateIoSystem`、`IoSystem.Delete`、`IoConnector.ConnectToIoSystem` / `DisconnectFromIoSystem`、官方动态属性）；`ReadNetworkDomains` / `ManageNetworkDomain`（`SyncDomainOwner` / `MrpDomainOwner` 的域创建、删除、属性、`DomainParticipants.Add`，`MrpInstances` 读出）；`ReadTransferAreas` / `ManageTransferArea`（`TransferAreaComposition.Create/Find`、映射规则、`MulticastableTransferAreaComposition.Create` 四个重载、CCDX 删除语义）；`ReadDeviceItemChannels` / `UpdateDeviceItemChannel`（`ChannelComposition.Find`、`ChannelAddress` / `ChannelWidth`）；`ReadDeviceAddressing` / `UpdateDeviceAddress`（`Address`、`HwIdentifier`、`AddressController` / `HwIdentifierController`，V20 独有的 `AssignProcessImageToOrganizationBlock`）；`ManageDeviceUserGroup`（`DeviceUserGroupComposition.Create`、`UngroupedDevicesGroup`）；`ManageDeviceUsers`（`WebserverUserManagement` / `SimpleWebserverUserManagement` / `OpcUaUserManagement`，密码转 `SecureString` 不回显，`WebserverUserPermissions` 无 `[Flags]` 故按位解码）；`ManagePortInterconnection`（`NetworkPort.ConnectToPort` / `DisconnectFromPort`）。写入默认预览、删除需确认、执行后按原生对象读回。
- **审计**：有专用引用 238 → 269，完全未触及 556 → 535，未封装功能类型 267 / 1,067 → 253 / 1,006（Base 89 / 332 → 75 / 271）。
- **验证**：离线 1506 项（新增 60 项）；形状检查 V20 1158 / V21 1255（新增 168 / 168 项）；两版 EXE 回归见 `manifest/release-build.json`。真机（V21 `AutomaticDipCoatingMachine`，引擎 2.7.30.0，2026-09-18）：13 个工具全部到达真实对象。读取：`ReadIoSystems` 三种入口（子网 `PN/IE_1`、PLC 控制器接口、SINAMICS 设备接口）读出 'PROFINET IO-System' #100、4 台已连 IO 设备、IoController `SyncRole`/`PnDeviceNumber`、IoConnector `PnUpdateTime` 2 ms / 看门狗 ×3 / RT；`ReadNetworkDomains` 读出默认同步域与 MRP 域各 5 个参与者；`ReadDeviceAddressing` 读出 CPU 的 14 个登记地址与 21 个登记硬件标识符；`ReadDeviceItemChannels` 读出 DI16 / DQ16 / AI2 / AI4-RTD 的通道与属性名，精确 `Find` 通过；`ManageDeviceUsers opcUa read` 到达（0 用户）；端口服务与传输区组合到达（工程无拓扑、无传输区）。写入并复原：IO 系统 `Number` 100→101→100、端口互连 connect→disconnect、设备用户组 create→rename→deleteEmpty、通道 `Smoothing` 与地址 `StartAddress` 同值写入读回。发现两处 2.7.31 要修的引擎缺陷：变更前取到的域组合代理是陈旧的（`Create` 后按名查不到，`Delete` 后枚举撞 `EngineeringObjectDisposedException`），以及该异常误触发了连接失败保护、阻断后续步骤工具直到重新附加。临时对象已全部删除，工程未保存。详见发布说明。

## [2.7.29] - 2026-09-18

引擎 2.7.29.0（V20/V21 均重建），工具 367、默认 lite 56 项不变。详见 [v2.7.29](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.29.md)。WinCC Unified 阶段（路线图 §2.0 阶段 2）收口。

- **修复**：`ExchangeUnifiedTags export` 在真实工程上恒失败——`HmiTagComposition.Export(dir, name)` 回报的 `FileInfo` 是 `<dir>\<name>`（无扩展名），而 TIA 实际写出 `<name>.hmi.yml`。原生回报路径不存在时按已知扩展名（`.hmi.yml` / `.hmi.js` / `.yml` / `.js` / `.xlsx` / `.xml`）再按同名前缀解析到实际文件，记录里保留 `reportedPath`；两条导出工具都附 `directoryListing`（TIA 留下的全部文件，含 `NameData.yml` 等副文件）。
- **登记**：剩余 Unified 类型全部进入动态覆盖登记表（系统变量、阈值、替代值、审计类、连接/驱动属性、OPC UA 报警类型、记录变量、文本/图形列表、`Cpm`、`Common` / `UIBase` / `IValidator` / `ImportResult`、画面组），`verified` 字段如实区分"真机验证"与"仅形状检查"。审计：完全未触及 599 → 556，动态覆盖 285 → 322，未封装功能类型 288 / 1,185 → 267 / 1,067（Unified 21 → 0）。
- **验证**：离线 1446 项（新增 5 项：无扩展名回报路径解析、同名前缀解析、不可解析拒绝、目录清单）；形状检查 V20 990 / V21 1087 不变；两版 EXE 回归见 `manifest/release-build.json`。真机（V21 `HMI_RT_1`，2026-09-18，引擎 2.7.29.0）：变量导出核对通过（`ShiftModel.hmi.yml` 4,400 B，`reportedPath` 无扩展名，该表无副文件）；文本列表 16 / 系统文本列表 18 读出并各原生导出一个（`<名>.hmi.yml` + `<名>.TextLibrary.hmi.yml`）；`HmiTag.Validate()` 3 行诊断；画面组建删；`opcUaAlarmTypes` / `LoggingTags` 组合到达但工程为空，`Cpm` / `HmiConnections` 仍无对象可验。登记表 `verified` 已回写，详见发布说明。

## [2.7.28] - 2026-09-18

引擎 2.7.28.0（V20/V21 均重建），工具 364 → 367，默认 lite 56 项不变。详见 [v2.7.28](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.28.md)。WinCC Unified 阶段子批次 ⑤。

- **新工具 3 个**：`ExchangeUnifiedTags`（变量 WinCC ML `.hmi.yml` 导入导出，`HmiTagComposition.Export/Import`，根或任意组内变量表；此前 Unified 变量表导出走 SimaticML 路径报 unsupported）、`ExchangeUnifiedScriptModules`（全局脚本模块整体/单个导出与导入，`IChromDataExchangeExport`）、`ImportUnifiedOpcUaAlarms`（连接上的 `OpcUaAlarm` 服务：显示名、`GetNodeId`、xml 导入）。
- **登记**：阈值（`ManageUnifiedObjectParts`）、替代值/范围（嵌套写入）、系统变量、驱动属性、审计类、文本/图形列表、记录变量、Cpm、`UIBase`/`HmiBase` 经既有工具到达。
- **修复**：`Object` 类型属性（变量范围/替代值/阈值 `Value`）写入后读回按跨类型文本/数值比较，不再把已写入的值误报为 "readback differs"。真机确认：`HmiThresholdComposition.Create()` 被 TIA 原生拒绝（"New thresholds are not supported"），替代值只对外部变量可设。
- **验证**：离线 1441 项（新增 33 项）；形状检查 V20 990 / V21 1087（新增 54 / 55 项）；两版 EXE 回归见 `manifest/release-build.json`。真机（V21 `HMI_RT_1`，2026-09-18）：脚本模块导出/导入预览、变量导入预览、范围嵌套写入读回、系统变量/审计类/工厂视图读取通过；**变量导出核对失败**（TIA 回报的 `FileInfo` 无 `.hmi.yml` 扩展名，文件本身已写出），2.7.29 修复；`OpcUaAlarm` 因工程无 OPC UA 连接未能验证。详见发布说明。

## [2.7.27] - 2026-09-18

引擎 2.7.27.0（V20/V21 均重建），工具 364、默认 lite 56 项不变。详见 [v2.7.27](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.27.md)。

- **2.7.26 真机重跑**（V21 `HMI_RT_1`）：目录 43 类型、schema、update（标量/颜色/部件/顶层多语言）、read、list、delete、隐藏 `EventHandlers` 修复均通过；发现三处缺陷。
- **修复**：① `ManageUnifiedScreenItem create` 与 `ManageUnifiedScreenLayout create`（2.7.18 起）在真实 API 上恒报"not found exactly once"——`Create<T>` 与 `Find()` 返回不同代理，`ReferenceEquals` 恒假；改按名称查回 + 计数核对。② 部件内多语言文本（`Title.Text` 等）此前不被识别，现任意深度拆分并逐条读回。③ `UpdateUnifiedObjectProperties` 不支持颜色与嵌套部件（报警类状态颜色写入失败），现与 `ReadUnifiedObjectProperties` 一起改用 UI 模型嵌套读写。
- **验证**：离线 1408 项（新增 6 项）；形状检查 V20 936 / V21 1032；两版 EXE 回归见 `manifest/release-build.json`。真机（V21 `HMI_RT_1`，2026-09-18）全部通过：画面创建、`HmiGauge` 带 `Title.Text` 双语初始属性创建、`HmiAlarmControl` 创建、报警类状态颜色写入并复原、记录 `Settings.LogMaxSize` 写入并复原；`HmiAlarm` / `HmiLogging` / `RuntimeSettings` / `UI.Controls` 登记为动态覆盖，详见发布说明。

## [2.7.26] - 2026-09-18

引擎 2.7.26.0（V20/V21 均重建），工具 362 → 364，默认 lite 56 项不变。详见 [v2.7.26](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.26.md)。官方 API 全量对齐第二阶段（WinCC Unified）子批次 ①：画面对象族。

- **新工具 2 个**：`DescribeUnifiedScreenItemType`（从加载的官方 API 反射出全部 43 个具体画面对象类型的目录与属性 schema：scalar/color/multilingual/part/collection 分类、枚举值、可写性、部件子属性、事件类型；不需要工程）、`ManageUnifiedScreenItem`（任意类型 `Create<T>(name[, containedType])` 创建、list/read/update/delete，嵌套部件与逐语言文本写入并读回）。覆盖 `UI.Shapes` 17 / `UI.Widgets` 16 / `UI.Controls` 13 / `UI.Base` 9 / `UI.Features` 13 / `HmiScreenWindow`。
- **修复**：`HmiSlider` / `HmiToggleSwitch` / `HmiCircleSegment` / `HmiEllipseSegment` 隐藏基类 `EventHandlers` 导致 `Type.GetProperty` 歧义，`ReadUnifiedObjectEvents` / `ManageUnifiedObjectParts` / `ManageUnifiedDynamization` 在这四种对象上此前会失败；改为取最派生声明。
- **覆盖口径**：新增动态覆盖登记表 `scripts/diagnostics/openness-dynamic-coverage.json`，审计脚本单列"动态覆盖"栏；完全未触及类型 885 → 626，Unified 未封装功能类型 113 → 41。
- **验证**：离线 1402 项（新增 49 项）；引擎 API 形状检查 V20 936 / V21 1032（新增 50 / 50 项）；两版 EXE 回归见 `manifest/release-build.json`。

## [2.7.25] - 2026-09-18

引擎 2.7.25.0（V20/V21 均重建），工具 359 → 362，默认 lite 56 项不变。详见 [v2.7.25](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.25.md)。"官方 Openness API 全量对齐"计划的第一步（[路线图 §2.0](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/v3.3.0/docs/development/roadmap.md#20-官方-api-全量对齐计划)）。

- **`Siemens.Engineering.Safety` 全量封装**（12 类型 / 54 成员，按官方 "F-related Openness" 章节逐页对照）：`ManagePlcSafety` 由反射改为强类型，`read` 补齐 `AssignmentOfBlockNumbers`、`SafetySystemVersion` + 可用版本、`EnableConsistentUploadFromFCpu` / `EnableFCommunicationIdTag`、运行组 `FOBNumber` / `FOBCycleTime` / `FOBPhaseShift` / `FOBPriority`、**集体 / 软件 / 硬件 / 通信地址 F 签名**（旧实现从未真正读出）、工程级 `GlobalSettings` 与 CPU `Failsafe_FCapabilityActivated`；新增动作 `generateGlobalFIOStatusBlock` / `cleanSystemGeneratedObjects` / `generateBaseId` / `login` / `logoff` / `setPassword` / `revokePassword`，`createRuntimeGroup` 三种官方重载，`updateSettings` 支持嵌套块号段与精确版本。
- **新工具 3 个**：`ManageSafetyGlobalSettings`（TIA Portal 级四项全局安全设置）、`ReadSafetyBlockSignatures`（逐块 F 签名，单块或整 PLC）、`ExportSafetyPrintout`（官方安全打印件 PDF/XPS）。下载提示 `SafetyProgram` 应答 `ConsistentDownload`。
- **验证**：离线 1353 项（新增 59 项）；引擎 API 形状检查 V20 886 / V21 982（新增 73 / 80 项 Safety 成员核对）；两版 EXE 回归见 `manifest/release-build.json`。真机（V21 `+S1-K1`，1510SP F V4.1，2026-09-18）全部通过：集体/软件/硬件签名读出（2.7.24 为空）、11 个 F 块逐块签名、官方安全打印件 PDF 205 KB、GlobalSettings 写入并复位，详见发布说明。

## [2.7.24] - 2026-09-18

引擎 2.7.24.0（V20/V21 均重建），工具 359、默认 lite 56 项不变。详见 [v2.7.24](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.24.md)。

- **真机重跑 2.7.20 的 `DescribeBlockLogic` 修复**（V21 `AutomaticDipCoatingMachine`）：LAD `UNIT_MANAGER_FC` NW5 调用框完整读出（7 个 Bool 输入触点链 + 9 个输出绑定）；SCL `CLOCK_GENERATOR_FB` 的调用与命名常量全部恢复，仅剩位切片 `.%X15` 与 `ENO` 左值两处丢失。
- **按 `SW.PlcBlocks.Access_v5.xsd` 重写 SCL 的 Access / Symbol 渲染**：SCL 导出的 `Symbol` / `Instance` 内部是 Token 序列（`.`、`%X15`、`[`、`]`），现按序渲染，FlgNet 无 Token 时才合成分隔符与 `SliceAccessModifier`；`ENO` 为 `<PredefinedVariable>` 新增渲染；补齐 `Label` / `Statusword` / `DataType` / `Expression` / `Reference` 分支；`*Attribute` / `TemplateValue` 元数据不再泄漏进正文。
- **离线文档工具同族修复**：`RenderPlcBlockDocument` / `ComparePlcBlockDocuments` / `GeneratePlcDocumentation` 的渲染器同样漏了命名常量（输出 `:= ;`）、`REGION` 名（`<Text>`）和 `ENO`，一并修复。
- **验证**：离线 1294 项（新增 7 项）；两版 EXE 回归见 `manifest/release-build.json`。引擎 2.7.24.0 真机重跑通过：`CLOCK_GENERATOR_FB` 整块与源码逐字一致，`UNIT_MANAGER_FC` 无回归。

## [2.7.23] - 2026-09-18

交付 2.7.23，引擎沿用已验证的 2.7.20.0，应用界面与 2.7.22 相同。详见 [v2.7.23](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.23.md)。

- **配置器截图裁切修复**：`CapturePage` 按面板尺寸建位图却在其外边距偏移处绘制，每张界面截图都少了右侧和底部各 18px，右上角状态胶囊被切掉一截。位图尺寸现在含两侧外边距。只影响界面检查用的 PNG，应用布局未变。
- **验证**：配置器 88 项（新增 2 项）；引擎沿用 2.7.20 的离线 1287 项。

## [2.7.22] - 2026-09-18

交付 2.7.22，引擎沿用已验证的 2.7.20.0。详见 [v2.7.22](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.22.md)。

- **配置器 AI 客户端栏改为卡内滚动**：11 张卡片此前把 B 栏撑高、A 栏被迫留出大片空白。现在卡片区限高三行并在卡内滚动（细滚动条与整体配色一致），A/B 两栏改为底部对齐，按钮行固定在卡片底部，两栏等高。两种模式同样适用。
- **验证**：配置器 86 项（新增 2 项）；引擎沿用 2.7.20 的离线 1287 项。

## [2.7.21] - 2026-09-18

交付 2.7.21，引擎沿用已验证的 2.7.20.0（运行文件与工具清单未变）。详见 [v2.7.21](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.21.md)。

- **配置器改为单页双栏连接控制台**：深色编号侧栏 + 三页（虚拟机服务端 / AI 客户端 / 本机连接）改为一页两栏（A 服务端 / B AI 客户端），右上角分段开关切换 **虚拟机 ↔ 宿主机**（HTTP）与 **同一台电脑**（stdio）；stdio 模式自动隐藏地址、密钥和服务按钮。新增两栏之间的连线条（客户端 → `IP:端口` 或 `stdio · 无需网络` → 服务侧，状态 idle / running / local）和带条目计数的 `ACTIVITY LOG` 卡片；配色由蓝色改为米白底 + 墨绿强调。
- **地址与密钥合并**：原两页各一份的地址/端口/密钥合并为一组字段加一条共用密钥条；新增“保存两端配置”，客户端侧连接信息总能保存，服务端配置仅在本机装有 TIA 与引擎时写入，宿主机上校验失败只记日志不再弹错。
- 客户端卡片、写入位置、条目格式、服务器名（`tia-portal-vm` / `tia-portal`）与网络权限、启动/停止、测试连接、备份和密钥加密逻辑均未改变。
- **验证**：配置器 84 项（新增 4 项）；引擎沿用 2.7.20 的离线 1287 项。真实客户端与真实虚拟机 UAC 未执行。

## [2.7.20] - 2026-09-17

引擎 2.7.20.0（V20/V21 均重建），工具 359、默认 lite 56 项不变。详见 [v2.7.20](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.20.md)。

- **`DescribeBlockLogic` 渲染丢失修复**（真实工程连机测试发现）：SCL 网络里的调用（`TIME_TCK()`、`TIME_TO_DINT(#a - #b)`、`LIMIT(MN := …)`、多重实例 `#inst⟨FB⟩(…)`）、`LocalConstant`/`GlobalConstant` 命名常量、`%I1.3` 绝对地址、数组下标此前整段丢失或被压成 `#a.b`，工具却照样报 `success`；LAD 网络里 `<Call>` 块调用不被识别，整段退化成孤立触点清单。现 SCL 递归渲染 `CallInfo`/`Parameter`/`Instance`/`Constant Name`/`Address`，LAD 收集 `<Call>` 为调用框并按 `Parameter Section` 判断引脚方向，输出 `CALL "FB"[inst](pin=操作数, pin=⟨触点链⟩)`；块 Bool 输出驱动线圈时内联为 `CALL "FB"[inst].pin`；新增 `Not` 元件；MOVE/定时器框的上游按 `in → IN → en` 回溯（原只查 `in`，EN 触点链丢失）。
- **配置器：客户端卡片重排，加入国产模型与 Grok**：AI 客户端页按 CLI 在前、Claude Code 与 Codex 居首、IDE 在后排列；去掉 Windsurf、Cline、Claude Desktop · Chat（含 `mcp-remote` 桥接与 `tia-portal-vm-chat`）。新增 **通义千问**（写阿里 Qwen Code `%USERPROFILE%\.qwen\settings.json`，`httpUrl`）、**Kimi**（写 Kimi Code CLI `%KIMI_CODE_HOME%\mcp.json`，默认 `~\.kimi-code\mcp.json`）、**腾讯元宝**（写 CodeBuddy Code CLI `~\.codebuddy\.mcp.json`，`type: http`）、**DeepSeek / 智谱清言 / Grok**（写 OpenCode `~\.config\opencode\opencode.json` 的 `mcp` 节，`type: remote`；本机 `type: local` + 单数组 `command`；三张卡片共用一个文件只写一次）。这些模型的聊天 App 不支持 MCP，卡片按模型命名、在所写客户端里选模型即可。豆包（Trae）因全局配置位置未公开且远程仅 SSE 未加入。卡片 8 → 11。未在真实客户端上联调。
- **验证**：离线 1287 项（新增 13 项，含反向哨兵）；配置器 80 项（新增 22 项）。

## [2.7.19] - 2026-09-17

引擎 2.7.19.0（V20/V21 均重建），工具 350 → 359，默认 lite 56 项不变。详见 [v2.7.19](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.19.md)。

- **PLCSIM Advanced 通道**（路线图 #1 / S2）：`ReadPlcSimAdvancedInstances`、`ManagePlcSimAdvancedInstance`（register/powerOn/run/stop/powerOff/memoryReset/unregister）、`ReadPlcSimAdvancedTags`、`WritePlcSimAdvancedTags`、`RunPlcSimAdvancedTestScenario`（写输入 → 单步推进周期 → 断言输出的闭环场景）。官方 `Siemens.Simatic.Simulation.Runtime` API 在运行时定位（`apiPath` → `PLCSIMADV_API_PATH` → 安装目录最新版本）并经反射调用，与 Openness 同样不随包分发；未安装时明确返回 `ApiNotFound`。改变实例/写值/跑场景默认预览且需确认参数。新增分类域 `Simulation`（runtime 大类）。**本机无 PLCSIM Advanced，未做真实运行验证**。
- **离线文档与预检**（S3 / #8 / #9）：`RenderPlcBlockDocument`（SimaticML/SCL → Markdown：接口表、SCL 网络由 StructuredText 令牌还原、LAD/FBD 网络给出部件清单 + Mermaid 流程图）、`GeneratePlcDocumentation`（导出目录 → 单文件手册：索引表、调用交叉引用、逐块渲染）、`LintPlcSclSource`（13 条启发式规则：块关键字配对、括号、`=`/`:=`、缺分号、GOTO、WHILE TRUE、嵌套深度、行长、空白、`;;`、未闭合注释、TODO 标记）。均不需要 TIA 会话；lint 结论不是编译判决。
- **AML 生成**（#6 / S5 的生成半边）：`BuildDeviceAmlDocument` 由 JSON 规格生成 CAEX 2.15 硬件描述供 `ImportDeviceAml` 使用；推荐传入 `ExportDeviceAml` 导出的参考文件以逐字复用版本匹配的头部与角色类库，未传参考时使用内置骨架并标记 `importVerified=false`。
- **写保护钩子与审计日志**（S7）：插件新增 `hooks/tia-write-guard.ps1`（PreToolUse）。按 `tools-list.json` 的操作类型审计所有非只读调用到 `%LOCALAPPDATA%\TiaMcpServer\audit\tool-calls.jsonl`（密码类参数脱敏），并拒绝真实 ONLINE-WRITE 调用（下载、上载、运行时写值、PLCSIM 变更；预览调用放行），除非设置 `TIA_MCP_ALLOW_ONLINE_WRITE=1`；`TIA_MCP_WRITE_GUARD=0` 关闭。自检脚本 `scripts/checks/Test-WriteGuard.ps1`（16 项）接入 `Build-Release`。
- **分类修正**：`WritePlcWebVars`、`WriteUnifiedRuntimeTags`、`SetPlcWebOperatingMode`、`UnifiedOpenPipeRequest`、`UploadStationFromPlc`、`UploadDeviceParameters` 的操作标签由 WRITE 改为 ONLINE-WRITE（它们改变真实运行时/设备，2.7.18 标错）；ONLINE-WRITE 工具现为 10 个。
- **E8**：`TiaMcpServer.csproj` → `TiaMcpServer.V21.csproj`，`HttpTests.csproj` → `TiaMcpServer.HttpTests.csproj`（程序集名不变），脚本与文档同步。
- **发布流程**：`Publish complete release` 工作流除手动触发外，推送 `vX.Y.Z` 标签也触发，标签必须等于 `manifest/delivery.json` 的版本。
- **验证**：离线 1273 项；API 形状检查 V21 902 / V20 813；实际 EXE 回归两版全过；配置器 58 项。**真实工程与真实 PLCSIM Advanced 验收未执行**。

## [2.7.18] - 2026-09-17

引擎 2.7.18.0（V20/V21 均重建），工具 298 → 350，默认 lite 56 项。详见 [v2.7.18](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.18.md)。

- **下载缺陷修复**：`DownloadToPlc` 此前把 `UserManagementDownload`、`AlarmTextLibrariesDownload`、`DownloadCertificate` 当复选框处理，而它们在 V20/V21 都是 `CurrentSelection` 选择型，等于从未应答；另有 27 种下载提示类型完全未处理。现在委托按提示的真实形态（枚举选择 / Checked / SetPassword）应答，调用方 `promptAnswersJson` 优先，内置默认其次（破坏性提示默认 NoAction/NoChange），密码类由专用参数提供，其余提示连同 TIA 提示文本记入 `Meta.promptsUnanswered`。新增 `userManagementMode`、`promptAnswersJson`、`moduleAccessPassword`、`blockBindingPassword`、`masterSecretPassword` 参数。
- **新增 52 个官方 Openness 工具**（全部默认预览、精确名称、写入需确认参数、V20 缺失成员时明确 NotSupported）：设备传输（可达设备扫描、站上载、参数上载、下载到文件夹/存储卡镜像）；PLC 块服务（块保护、DB 快照/实际值、程序升级、指纹、报警实例文本导入、报警文本列表）；工程安全与协作（UMAC 用户/角色/权限读写、工程保护读取、多用户会话、库比较、离线工程比较、Portal 设置）；硬件服务（通信连接 CRUD、监视/强制表 Web 访问、系统诊断设置交换、OPC UA 访问控制、AML 导入、硬件特性探测）；Unified UI 对象模型（全部事件/属性事件枚举、部件 CRUD、完整动态化类型、画面布局/尺寸/删除、列表定位、报警外观与审计设置读取）；Motion/ProDiag/经典 HMI（轴配置与原生操作、ProDiag 对象、VB 脚本/周期/文本图形列表/全球化/面板）。
- **新增运行时通道**（不经 Openness）：S7 Web 服务器 API（官方 `Siemens.Simatic.S7.Webserver.API` 3.3.76，MIT）读写变量、诊断、受确认的运行模式切换；WinCC Unified Open Pipe 命名管道读写变量、读报警、原始请求，消息格式按官方手册核实。
- **新增离线分析**：`ComparePlcBlockDocuments`（剥离时间戳/UId 的语义 diff + 结构差异）、`ScanPlcSourceAnnotations`（TODO/FIXME 扫描）、`ExtractPlcBlockMetrics`；`templates/plc/scl-examples/FB_SelfTest_Template.scl` 自测试骨架。
- **工具分类**：引擎内 `ToolTaxonomy` 作为唯一事实来源——7 个大类（session / project / plc / plc-online / hardware / hmi / runtime）、26 个域、规范操作类型（SESSION/READ/WRITE/FILE/OFFLINE/ONLINE/ONLINE-WRITE/EXECUTE）；新增 `ListToolCategories`，`FindTools` 支持 `category`/`domain` 筛选；`tools-list.json` 带分类字段，`tool-matrix.md` 改由清单按大类→域生成并纳入发布流程。原裸 `PLC` 域并入 `PLC-Software` / `PLC-TechnologyObjects`，8 种历史操作写法统一。
- **引擎待办清理**：14 个大写域名标签统一；移除输入已不存在的 `RunV2PlanCompletionAudit` 工具与 CLI 标志；Doctor 提示、授权指南死工具名修正；硬编码开发机路径改为运行时安装根解析；V20 csproj 的 `TiaPortalLocation` 可被覆盖；移除无对象的 csproj 项。
- **验证**：离线 1158 项通过；官方程序集 API 形状检查 V21 847 / V20 758；实际 EXE HTTP 28、HMI 遍历 18、资源发现 42 等两版全过；配置器 58 项。**真实工程验收未执行**；新工具按 API 形状与离线逻辑验证，状态见能力文档。
- 许可证：新增 Webserver API、Newtonsoft.Json、MimeMapping 条目与原文。
- 配置器：安装目录改为自动探测（TiaPortalLocation 环境变量 → 注册表 TIAP{版本}\TIA_Opns → 默认安装目录，与引擎同一顺序），首次打开与切换版本时自动填入，新增“自动检测”按钮；只接受含对应 Openness DLL 的目录。配置器隔离测试 58 项。

### 随 2.7.18 发布的仓库整理与审计

以下改动与上面的引擎变更同属 2.7.18。

- 插件配置：`tia-portal` MCP 服务器定义内联进 `.claude-plugin/plugin.json`，删除根目录 `.mcp.json`。`${CLAUDE_PLUGIN_ROOT}` 只在插件上下文展开，根目录文件被 Claude Code 当项目级配置加载时路径不展开、服务器启动失败；直接打开仓库或解压包不再触发该错误。
- 清理：删除已并入分类却仍随包分发的 `手册/`、5 个标 `_deprecated` 的 `templates/plc/plcbuild-json/fb_*|fc_*.json`（对应 `.scl` 保留）、被 `Generate-ToolsListFromAssembly.ps1` 取代的 `Generate-ToolsList.py`；`design-qa.md` 移入 `docs/archive`；`package-manifest.json` 去掉与 `plcTemplateLibrary` 重复的 `plcNetworkPatterns` 入口。引擎源码与工程文件未改动（受 `Validate-Bundle` 源码哈希约束，相关待办见路线图）。
- 过期引用：修正 bug 模板的 `bin/Release` 路径与版本示例、蓝图 README 的 `scaffold_spec_start_stop.json` 文件名、HttpTests README 版本参数、CHANGELOG 历史版本锚点；删除 SKILL.md 中不存在的 `ImportBlocksFromScl` 别名说明；`natural-language-recipes.md` 与 `openness-limitations.md` 不再把刻意未注册的 `SetForceTableEntry` 当作可用工具。
- 官方 API 对照：新增 `scripts/diagnostics/Audit-OpennessCoverage.ps1`，用本机 V21 PublicAPI 的 18 个官方 XML 对引擎源码做逐成员词法盘点，结果与确认缺口写入 `docs/reference/openness-coverage.md`。`openness-limitations.md` 更正"在线设备发现仅限工程配置"的错误（`GetAccessibleDevices()` 存在），补充 RUN/STOP 只能作为下载配置附带发生、下载提示覆盖情况与下载到 Windows 文件夹；`capabilities.md` 追加此前两侧均未记录的缺口（设备上载、可达设备扫描、`WatchAndForceTableAccessManager`、`UpdateProgram`、`ProgrammingLanguage.ST` 兼容义务等），并把与 `release-build.json` 重复的验证计数改为指向。
- 审计中确认的下载提示缺陷（`UserManagementDownload` 被当复选框、43 种提示只应答 16 种）已在本版修复，见上。
- 许可证：新增 `docs/licenses/THIRD-PARTY-NOTICES.md` 逐项列出 `runtime/` 全部第三方程序集的许可证，补齐 Sharp7（MIT）、Workstation.UaClient、YamlDotNet、.NET Foundation、Siemens.Collaboration.Net 原文。Siemens 程序集适用免版税软件条款而非 MIT，再分发边界需维护者评估。
- 新增 `docs/development/roadmap.md`：11 项需在 TIA 机器重建的引擎待办、官方 API 缺口优先级、第三方集成候选（含许可证红线）、合规事项。
- 其他：`docs/README.md` 加入语言约定；`tools/README.md` 补 `vci-watch`；`templates/hmi/README.md` 补漏的 `unified_basic_event_log` 行；英文 README 为中文界面按钮加注释；`.gitignore` 增加 TIA 工程/归档扩展名与 `.claude/`。
- 根目录瘦身：`CONTRIBUTING.md`、`CODE_OF_CONDUCT.md`、`SECURITY.md` 移入 `.github/`（GitHub 同样识别）；`examples/` 目录并入 `docs/getting-started/cursor.example.json` 与配置指南；本机 PublicAPI 副本移出仓库目录（`.gitignore` 保留防护）。根目录只剩说明、许可证、Git/插件配置与配置器 EXE。
- 目录整理：`docs/tools/` 四篇并入 `docs/guides/`；`capabilities.md` 按 2.7.14 / 2.7.15 / 2.7.18 工具族分节；删除被 `Audit-OpennessCoverage.ps1` 取代的 `Audit-OpennessSurface.py`，`Test-DownloadRouteSelection.ps1`（新增 `-PublicApiDirectory`）与 `Test-MatchPlcName.ps1` 接入 `Build-Release`；引擎源码按职责分入 `ModelContextProtocol/Tools|Builders/`、`Siemens/Portal|Hmi/`，命名空间不变，全部 `.cs` 统一为无 BOM UTF-8 并在 `.gitattributes` 固定行尾；CI 死引用检查登记新工具描述里点名的原生 API 成员。

## [2.7.17] - 2026-09-17

- 重整文档、示例及脚本目录，合并重复指南和历史发布说明，删除过期脚本、临时清单及现场原始数据。
- 中英文 README 统一为入口，更新所有迁移引用、skill、插件及蓝图，新增文档链接与入口校验。
- 交付包仅保留 runtime/v20 与 runtime/v21，移除旧 bin 路径下的重复运行文件；旧配置可用 GUI 重新保存。
- 保持引擎 2.7.15.0 与其原验证记录不变，独立验证配置器及完整包。详情见 [v2.7.17](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/releases/v2.7.17.md)。

## [2.7.16] - 2026-09-17

- 新增独立 WPF 图形配置程序 `TiaMcpConfigurator.exe`：按参考设计实现深色编号侧栏、浅色内容区、分类客户端卡片和右侧主操作；配置虚拟机 HTTP 服务和本机/远程 AI 客户端，无需手写 CMD/BAT。
- 三页导航、已选客户端计数、密钥显示与占位提示、服务状态联动；窄窗口自动调整客户端卡片列数，内容可滚动。本机连接显示实际 stdio 传输。
- 支持多选 Claude Code、Claude Desktop、Codex、Cursor、VS Code、Gemini CLI、Windsurf、Cline；按各客户端 JSON/JSONC/TOML 格式合并并备份。Claude Desktop Chat 远程模式使用需 Node.js 的 mcp-remote 桥接。
- 支持 V20/V21、密钥生成与隐藏、按 Windows 用户加密保存服务端设置、合并和备份 Claude 配置、授权指定用户监听及局域网防火墙、服务启动/停止与日志、HTTP 鉴权和就绪检查。
- 图形入口在启动前独立检查 HTTP 监听，直接显示权限/端口错误；原引擎二进制未更改。虚拟机真实 TIA 工程联调待验证。

- 删除被 GUI 替代的根目录配置 BAT 和 tia CMD；CLI 直接调用 runtime 下的 EXE，保留工程生成、预热和取证脚本。
- 交付包版本 2.7.16，原 V20/V21 引擎保持 2.7.15.0；分别记录 GUI 与引擎的测试日期、输入及二进制哈希，完整包仍包含两版运行依赖。

## [2.7.15] - 2026-09-15

- 新增 38 个 HMI/PLC/工程/选件专用入口，总计 298 个工具；具体边界见 [实现与缺口清单](docs/reference/capabilities.md)。
- 新增公开属性定点访问、原生结果失败识别、文件非空/SHA-256 校验及事件预览 token；写入默认预览。
- 提供完整 V20/V21 交付包。离线与程序集回归通过；真实工程和选件验收待环境，不宣称官方 API 全覆盖。

## [2.7.14] - 2026-09-15

- 新增 PLC 类型组创建及四类 PLC 用户组管理、工艺对象管理、离线监视表导入、硬件删除/复制/移槽、软件单元与对象发布、库主副本及版本管理、Safety 离线工程管理、证书管理。新增写入工具默认 dryRun 预览，不自动保存或下载。
- 新增 Unified 画面/变量表组管理，报警类别、离散/模拟报警、报警/数据归档的原生对象管理，以及文本/图形列表原生导入和分页标量属性读取。复杂引用与列表条目不冒充完整读取；V20 图形列表 API 缺失明确失败。
- 新增离线操作边界测试与 V20/V21 官方 API 形状检查。新工具尚未在真实工程执行写入验收，不宣称覆盖全部 Openness API；详见 docs/reference/capabilities.md。

## [2.7.13] - 2026-09-15

- 新增 DeleteEmptyPlcBlockGroup：默认预览，精确定位空用户块分组；拒绝根组、非空组、重名、在线及未知状态，实际删除取得独占访问并回读确认。不递归删除、不自动保存。
- 两版实际 EXE 覆盖删除保护、预览、重检查与删除后验证；尚未在真实工程执行删除。

## [2.7.12] - 2026-09-15

- 共用 SoftwareContainer 解析增加类型化工程组/设备枚举后备路径，覆盖仍走旧入口的导入、建组等工具；严格匹配软件名，拒绝单 PLC 猜测、子串/正则猜测、重名及不完整扫描。
- 实际 EXE 验证入口接线和目标选择边界；未在真实工程执行写入、在线或下载验证。

## [2.7.11] - 2026-09-15

- 单块读取/导出复用列表器的 PLC 根组解析，修复旧软件解析入口导致的 Block not found。支持用户组路径、根组前缀、反斜杠及唯一裸名；同名歧义明确失败。
- 实际 EXE 回归覆盖 OPMODE01_FC 的分组路径及调用入口；真实工程仍待用户验证。

## [2.7.10] - 2026-09-15

- PLC 列块、列树、列类型及批量导出改为复用 GetSoftwareInfo/GetPlcTagTables 的 GetPlcSoftware 入口，恢复精确解析未命中时的工程级 PLC 枚举与名称匹配后备路径。
- 保留 2.7.9 的属性完整性和根组错误诊断；本地测试不能代替用户分组 ET 200SP F-CPU 的实际回归。

## [2.7.9] - 2026-09-15

- PLC 列块/列树及 GetTypes 使用每次调用的新鲜精确解析，避免依赖旧 SoftwareContainer 缓存；解析、Software、BlockGroup/TypeGroup 阶段分别诊断。
- 可选块/UDT 属性失败返回 null/明确占位及 failureCount、failures、dataComplete，不再使整个用户块清单失败；IPC/句柄失效继续立即终止。
- 明确用户块组/PLC 类型的采集范围，不再将未读取的系统块和外部源宣称为完整树。
- 此次 F-CPU 实际故障的根因尚未凭完整错误堆栈确认；真实工程回归独立于本地测试。

- 批量文档导出沿用修补后的 GetBlocks；底层列表读取失败或未打开工程时不再返回成功空结果。

## [2.7.8] - 2026-09-14

- 修复设备分组内 PLC 的裸软件名称解析：`+S1-K1` 等名称按字面递归匹配，与软件信息接口使用同一基础解析入口；重名明确报歧义，不采用模糊匹配或单 PLC 猜测。保留硬件遍历和块根组访问的异常，避免误报软件/程序块不存在。尚待新版在用户工程上验证。
- 新增 `ReadUnifiedRuntimeSettings`、`UpdateUnifiedRuntimeSettings`：读取和修改 Unified HMI 启动画面及受支持的根运行设置。默认预览，验证画面完整路径及名称唯一性，使用并发校验令牌并逐项及最终回读；不自动保存、编译、下载或重启。见 [接口说明](docs/guides/hmi/runtime-settings.md)。
- 新增 `ReadUnifiedGraphicSelection`：通过准确对象名称列表整体定位选择范围，分页读取原始坐标、尺寸、一层工程归属和可用的关系元数据；句柄失效后停止并阻止后续读取。
- 新增离线 `CompareUnifiedGraphicSelections`：核对前后完整分页证据并报告各对象坐标变化，拒绝缺页、缺字段和范围混用。
- 普通图形组合的真实成员、整体变换和坐标联动原因仍未验证，明确返回缺口，不将选择范围当作原生组合。见 [接口说明](docs/guides/hmi/graphic-selection.md)。
- 完整 V20/V21 运行包包含上述功能，文件版本统一为 2.7.8.0；真实工程验收状态见 [本版说明](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/archive/release-notes.md)。

## [2.7.7] - 2026-09-14

- HMI 快照按准确路径定位页面；句柄释放、IPC 或不可恢复异常后停止后续远程读取，保留已有证据并明确报告缺口，避免自动重试或重新绑定。
- 增加 HMI 读取阶段日志、连接健康状态和显式重新绑定后的缓存清理；暂时隔离诊断控件的特定属性读取。尚未确认博图异常退出的具体根因。
- 新增 `UpdateUnifiedGlobalScript`，支持精确定位 Navigation 等已有 Unified 全局模块，默认预览、原生备份、确认令牌、单模块导入及完整正文回读验证。
- 修复通用修改接口的 `HmiScripts` / `HmiScriptModule` 路径定位，以及原生导入导出参数的文件/目录类型转换，保留写入限制。
- 完整 V20/V21 包文件版本为 2.7.7.0；包含最新程序、依赖、配置入口、源码、测试和文档。真实工程 Navigation 导入及本次稳定性修复尚未完成验收，V20 原生 Unified 导入能力尚未确认。

## [2.7.6] - 2026-09-14

- 库类型没有文档导出格式时，对非脚本类型增加官方 `LibraryTypeVersion.Export(FileInfo, ExportOptions.WithReadOnly)` XML 路径，只调用一次；已有文档导出异常时不追加尝试。
- 区分 `exportAttempted=false`（未执行）、原生调用返回、文件读取完整与内部内容未验证；未执行不再报 `NativeExportEmpty`，内部对象/变量数量保持未知。
- XML 原文、SHA-256 及结构化路径可分页读取。库版本 XML 可能只有元数据，明确返回 `LibraryXmlContentUnverified`，不能冒充面板内部绑定已读全。
- 完整 V20/V21 包文件版本为 2.7.6.0。新增离线与实际 net48 EXE 的 XML 路径回归；真实工程中的面板导出仍待部署新版验证。

## 历史版本

- [v2.7.5](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/archive/release-notes.md)
- [v2.7.4](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/archive/release-notes.md)
- [v2.7.3](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/299f947d4b54a92873e9321a39f6b3dc39279e11/docs/archive/release-notes.md)
- [此前完整更新日志（仓库既有提交，保持原文）](https://github.com/asckye/TIA_Portal_Openness_MCP/blob/6a7298cbc08dd59fd08864d56a728a4da3435ed8/CHANGELOG.md)

[Unreleased]: https://github.com/asckye/automation-engineering-workbench/compare/v4.0.0-rc.1...HEAD
[2.9.2]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.9.1...v2.9.2
[2.9.1]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.9.0...v2.9.1
[2.9.0]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.8.1...v2.9.0
[2.8.1]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.8.0...v2.8.1
[2.8.0]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.62...v2.8.0
[2.7.62]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.61...v2.7.62
[2.7.61]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.60...v2.7.61
[2.7.60]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.59...v2.7.60
[2.7.59]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.58...v2.7.59
[2.7.58]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.57...v2.7.58
[2.7.57]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.56...v2.7.57
[2.7.56]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.55...v2.7.56
[2.7.55]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.54...v2.7.55
[2.7.54]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.53...v2.7.54
[2.7.53]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.52...v2.7.53
[2.7.52]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.51...v2.7.52
[2.7.51]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.50...v2.7.51
[2.7.50]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.49...v2.7.50
[2.7.49]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.48...v2.7.49
[2.7.48]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.47...v2.7.48
[2.7.47]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.46...v2.7.47
[2.7.46]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.45...v2.7.46
[2.7.45]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.44...v2.7.45
[2.7.44]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.43...v2.7.44
[2.7.43]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.42...v2.7.43
[2.7.42]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.41...v2.7.42
[2.7.41]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.40...v2.7.41
[2.7.40]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.39...v2.7.40
[2.7.39]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.38...v2.7.39
[2.7.38]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.37...v2.7.38
[2.7.37]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.36...v2.7.37
[2.7.36]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.35...v2.7.36
[2.7.35]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.34...v2.7.35
[2.7.34]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.33...v2.7.34
[2.7.33]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.32...v2.7.33
[2.7.32]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.31...v2.7.32
[2.7.31]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.30...v2.7.31
[2.7.30]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.29...v2.7.30
[2.7.29]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.28...v2.7.29
[2.7.28]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.27...v2.7.28
[2.7.27]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.26...v2.7.27
[2.7.26]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.25...v2.7.26
[2.7.25]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.24...v2.7.25
[2.7.24]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.23...v2.7.24
[2.7.23]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.22...v2.7.23
[2.7.22]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.21...v2.7.22
[2.7.21]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.20...v2.7.21
[2.7.20]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.19...v2.7.20
[2.7.19]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.17...v2.7.19
[2.7.18]: https://github.com/asckye/TIA_Portal_Openness_MCP/blob/master/docs/releases/v2.7.18.md
[2.7.17]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.16...v2.7.17
[2.7.16]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.15...v2.7.16
[2.7.15]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.14...v2.7.15
[2.7.14]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.13...v2.7.14
[2.7.13]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.12...v2.7.13
[2.7.12]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.11...v2.7.12
[2.7.11]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.10...v2.7.11
[2.7.10]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.9...v2.7.10
[2.7.9]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.8...v2.7.9
[2.7.8]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.7...v2.7.8
[2.7.7]: https://github.com/asckye/TIA_Portal_Openness_MCP/compare/v2.7.6...v2.7.7
[2.7.6]: https://github.com/asckye/TIA_Portal_Openness_MCP/releases/tag/v2.7.6
