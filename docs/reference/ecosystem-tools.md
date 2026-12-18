# 已接入的生态工具与外部参考

本页区分实际集成和候选资源。工具按版本开放；九版共用工具、部分版本工具和专属工具以[版本矩阵](version-tools.md)为准。实际参数和语言示例统一从 `GetToolUsage` 取得，不在这里另存一套调用模板。

## 实际复用

| 来源 | 本项目当前用途 | 来源与许可记录 |
|---|---|---|
| Siemens `tia-portal-ai-extensions` | 官方 Openness 指南供检索和统一示例引用；资料不会自行执行。 | [固定来源](../../reference/siemens-openness/UPSTREAM.json) |
| Siemens Openness Code Snippets | C# 官方示例作为参考语料纳入统一示例库，区分官方源代码与本项目 MCP 参数。 | [固定来源](https://github.com/asckye/automation-engineering-workbench/blob/master/content/reference/siemens-code-snippets/UPSTREAM.json) |
| `asckye/tia-openness-studio` | 已合入桌面工程；八个直接 Openness 适配器、共用工作流、中英界面，不再使用 MCP 通道。 | [工作台 说明](https://github.com/asckye/automation-engineering-workbench/blob/master/src/Workbench/README.md)、[来源](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/tia-openness-studio/UPSTREAM.json) |
| EidoTia工作台 | `PlanArtifactImportOrder` 复用依赖排序算法，九版共用；移除原 V21 域启发式假设。 | [改动与 MIT 许可](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/eido-import-planner/README.md) |
| `Czarnak/tia-git-addin` | MIT Core 的 SimaticML 解析、结构差异和 LAD 布局；结合本项目 HTML/Git 适配器。未复制桌面 UI。 | [固定来源](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/TiaGitAddIn.Core/UPSTREAM.json) |
| `core-engineering/siemens-plc-tools` | 固定版本的 Python 包和 CLI，通过独立伴随进程调用；安装环境另外准备。 | [固定来源](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/siemens-plc-tools/UPSTREAM.json) |
| Siemens OPC UA Modelled Interface Add-In | 复用接口 XML 生成阶段，导入使用现有 MCP 工具；不是安装上游 Add-In。 | [改动记录](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/SiemensOpcUaModelled/UPSTREAM.json) |
| `Czarnak/simaticml-decoder` | 随包隔离 CPython 进程只读分析 V21、V21.1 FC/FB 导出；输出不可直接回编译或导入。 | [固定来源](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/simaticml-decoder/UPSTREAM.json) |

随包许可、依赖与版权见[第三方清单](../licenses/THIRD-PARTY-NOTICES.md)。Siemens PublicAPI 和第三方测试工程不随交付包分发。

MCP 的 `WRITE` / `ONLINE-WRITE` 调用默认先由 工作台 审批再派发；拒绝、超时或工作台不可用会在操作前返回 `CONFIRMATION_REQUIRED`。审计记录保存在数据根的 `data/logs/audit`，可通过 工作台 审计页或 `tia audit verify` 检查。哈希链只能验证留存记录间的连续性，不能证明完整日志未被删除。引擎日志和诊断调用包位于 `data/logs` 与 `data/diagnostics`；只读安装时使用运行时布局文档列出的用户目录回退。

伴随 Python 环境由交付宿主命令 `tia install-plc-tools` 准备，默认位于 `%LOCALAPPDATA%\TiaMcp\ecosystem-python`；需要 Python 3.12+。从交付根目录运行 `runtime\v21\TiaMcp.FoundationHost.exe install-plc-tools --release-key 21`（见 [CLI](../getting-started/cli.md)）。命令创建 venv 并安装随包版本锁定的依赖；pip 沿用当前配置，可使用在线索引或 `PIP_NO_INDEX=1` 与本地 wheel 缓存/索引。引擎优先使用显式 `TIA_MCP_PLC_TOOLS_PYTHON`，否则读取该环境的 `Scripts\python.exe`。LocalAppData 缺失、 环境不可写或解释器不存在时返回 `IO_FAILED` 与路径，不从旧私人环境自动复制或执行。可用 `--environment-path <absolute-path>` 保留自选位置，或用 `--python <executable>` 选择 Python；维护者现有仓库 `bin-build` 环境也必须显式选择，不作为默认值。

## 现有工具用途

| 工具 | 使用范围与结果判断 |
|---|---|
| `GetOpennessGuidance` | 检索随包固定版本官方指南；对调用示例优先用 `GetToolUsage`。 |
| `SearchOfflineHelp` | 离线检索本机已安装的 TIA Portal 帮助和数据根 `manuals` 中用户自己的 `.md`/`.txt` 笔记，按指令名、参数、状态码或中文词返回标题、章节路径和简短摘录；不需要 Openness 选件。帮助布局只在 V20/V21 核实，`indexComplete=false` 时看 `helpIndex.retryable`：`true` 再调用一次，`false` 表示已到上限或缓存不可写，重复调用无效。见[配置说明](../getting-started/configuration.md#离线帮助与自备手册)。 |
| `PlanArtifactImportOrder` | 根据输入依赖生成导入顺序，不执行导入。 |
| `RenderPlcVisualDiff` | 单块 SimaticML 结构比较及 LAD 并排 SVG/HTML；不宣称支持全部语言图形差异。 |
| `RenderPlcBlock` / `RenderPlcProgramAtlas` | 从精确版本导出证据生成静态单块梯形图或程序图册；不在线编辑或下载，且不覆盖已存在的输出文件。图册中的检查结论是证据说明，不代表原生验收。 |
| `ManagePlcGitRepository` | 导出/VCI 目录的状态、历史、差异、暂存和提交；只提交指定文件。 |
| `RunPlcCompanionTool` | 调用已登记的 PLC Tools CLI；具体命令由工具读取当前清单。命令可能读写文件或访问配置中的设备，需先明确目标。 |
| `GenerateOpcUaModelledInterface` | 从选定 PLC/软件单元生成接口 XML；需另行导入并编译。 |
| `AuditEngineeringExports` | 输入导出的命名、元数据、结构及自定义规则审计。`qualityPassed` 才是规则结果，`success` 只代表检查运行完成。`guidelineProfile=plc-core` 另在 `data.guideline` 给出编程指南提示，不计入 `qualityPassed`。`guidelineProfile=wincc-unified` 另读取目录中的 `.js`/`.hmi.js` Unified 脚本，提示循环内逐个 `Tags()` 读写和阻塞写法；两档可组合。启用组件库后，`preflight` 还在 `libraryContracts` 中检查对库块的调用。 |
| `ComparePlcBlockWithLibrary` | 与已启用组件库块对标：接口引脚差距、规模、状态机死步/断头路和带领域标签的优化点；结论为提示，不是西门子认证。 |
| `ExtractComponentLibrary` | 从导出目录找出可做成库块的 FB/FC（耦合、调用与数据类型闭包、缺失成员），并把选中的纯净块连同闭包打成组件库包；预览给出 `planHash`，批准后才写入用户包存储，包内只有原始导出字节和相对文件名、SHA-256。 |
| `InstantiatePlcTemplates` / `BuildPlcAliasAlarmLad` | 模板展开和限定的 V21 布尔 LAD 网络生成；不自动导入、保存或下载。 |
| `ValidatePlcDocumentSchemas` | 用本地匹配版本 XSD 检查识别出的 XML 片段。`fragmentSchemasPassed` 不等于整文档可导入。 |
| `DecodePlcSimaticMl` | V21、V21.1 FC/FB 的可读逻辑与元数据分析；V20、S7DCL 和未知语义有明确限制。 |
| `ManageUnifiedCwcPackage` | 检查 CWC 文件夹并打包新 ZIP；不执行 JavaScript、不部署到 TIA、不认证运行行为。CWC 与面板库类型不同。 |
| `AnalyzePlcReferences` | 离线索引 SimaticML 与 V20/V21 `.s7dcl` 导出；`unusedDefinitions`、`readOnlyUnwritten` 和 `stateMachines` 见下节。生态目录中的交叉引用导出和 SIMATIC SD 条目只部分对应。 |
| `AnalyzePlcSclSource` | `language=stl` 分析 STL/AWL 的块、网络、标号、跳转和迁移风险；`language=unifiedJs` 只提示 Unified JavaScript 中遗留的 Classic VBScript 和浏览器代码。 |
| `RunPlcSimAdvancedTestScenario` / `ManagePlcTestLibrary` | PLCSIM Advanced 场景支持 `cycles`、`waitUntil`、单步 `plantModel` 和 `fault` 步骤；目录中的 PLCSIM 测试项目只作为部分对应，未接入其测试框架。 |
| `BuildPlcPlantModel` | 从导出目录中找出带仿真模板的组件库块调用，按实际接线拼出 PLCSIM Advanced 场景（`plantModel` 和库作者给出的步骤）；未能建模的调用逐个给出原因。只读文件；模型是库作者的简化，不能证明设备或安全功能正确。 |
| `GetV21EcosystemCatalog` | 九个发布版本都可查询嵌入的 V21 生态快照，包含版本证据、许可元数据、集成状态和各条目的核对日期 `checkedAt`；不是在线搜索。 |

V14 SP1–V21.1 的全部九个发布版本都提供 `RunReadOnlyToolBatch`、`PreviewToolBatch` 和 `ApplyToolBatch`。九版使用相同的审核分类：只读批次要求目标的 `BatchRead: true`，预览批次要求 `BatchWrite: true` 且带布尔 `dryRun` 参数。`READ` 类别本身不保证批次准入。准入标准见[设计规范第 4.12 节](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/design.md#412-批次与桥接)，工具的版本可用性见[版本工具目录](version-tool-catalog.md)。

`ApplyToolBatch` 失败可能保留先前修改，不提供原子回滚。原生 `RunToolTransaction` 只支持自身声明的同步编辑白名单。不能把编译、保存、在线、文件或嵌套编排塞入事务。

## PLC 编辑与离线引用

`GetPlcBlockEditCapabilities` 检查实际文档的语言、文本、标量初始值和库绑定。`PatchPlcBlockDocument` 只修改存在且匹配的目标并写入新文件。`ImportPlcBlockVerified` 按精确工程、对象和预览令牌导入后读回；库连接块、实例 DB、Safety 等有明确排除范围。

`AnalyzePlcReferences` 从 SimaticML 和 V20/V21 SIMATIC SD `.s7dcl` 导出中提取显式调用和全局符号读写点。同目录同名块优先采用 SimaticML。
读写点带有网络号，`.s7dcl` 还提供源文件行号。`trace` 按网络追踪读写关系，`impact` 列出读者与逐级调用者，`coverage.notRead` 记录未读到的文件、网络或未核实的参数方向。
`unusedDefinitions` 列出所给导出中未见引用的变量、用户常量、全局 DB 及其顶层成员，并标出定义文件。
`readOnlyUnwritten` 列出有读取但未见写入的符号，父项或成员的写入也计入。两个动作均忽略 `target`，结果的 `notCovered` 列出外部写入等盲区。
`stateMachines` 从 SCL CASE 中提取状态、带行号的转换及 Mermaid 图。同目录同名文件优先采用含 SCL 网络的 SimaticML，其次是单块 `.s7dcl`，最后是 `.scl`。
赋值目标与符号标签同名时，转换指向该状态。匹配忽略大小写及开头的 `#`，无需读取常量的数值。
块外写入、IF/ELSIF 步序和符号常量的值见 `notCovered`。图最多显示 200 个状态和 1,000 条转换；`truncated` 标明截断，行内保留完整计数。
遗漏文件、未知调用和歧义需随结果一起报告。编辑工具不会自动保存工程，编译选项必须按实际 schema 指定；导入成功、内容核对成功、编译成功分别判断。完整示例统一见[调用示例库](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/real-machine-testing.md)。

## PLC Tools 环境

在运行 MCP 的电脑上，按 [伴随工具说明](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/siemens-plc-tools/README.md)准备 Python 环境，并通过 `TIA_MCP_PLC_TOOLS_PYTHON` 指向其解释器。Python 环境不是发布 ZIP 的内置运行时。

宿主通过安装布局解析器定位包根，再读取 `reference/siemens-openness` 中的指南以及 `scripts/ecosystem` 中的 Python 桥接；完整交付包可在仓库外运行。包根可用 `--bundle-root` 或 `TIA_MCP_BUNDLE_ROOT` 显式指定，具体校验和默认 Python 路径见[运行时布局](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/design.md)。此覆盖不影响嵌入的生态目录，也不扩展 Foundation 的工具范围。

`code` 提供代码分析、测试、文档与差异；`iol` 提供 I/O 与标签交换；`net`、`sim`、`sup`、`trace` 按各自配置处理网络、仿真、监督及跟踪。部分命令执行项目 Python、访问设备或抓包，不应把所有伴随命令当作离线只读检查。上游 PDF 文档命令所需的 pandoc/TeX 等环境与本项目 ReportLab 审计报告是不同路线。

## 外部参考与尚未集成项

[生态目录快照](../../reference/v21-ecosystem.json)保存 2026-10-01 的检索证据；此后重新核对或新增的条目带 `checkedAt` 日期，`surveyDate` 仍指原检索。上游 README 声称支持 V21，不等于本项目验收；`not_confirmed`、`adaptation_required`、`unsupported_v21` 不能视为可用。目录数量与 GitHub 星数均不作为成熟度或覆盖率结论。

这份 JSON 是目录的唯一可编辑源，构建时嵌入 `TiaMcp.ToolPipeline` 程序集；随包副本缺失不影响 `GetV21EcosystemCatalog`，修改磁盘副本也不会覆盖编译进服务程序的数据。目录更新需要重新构建。

- 官方 Openness Explorer 可辅助检查对象模型；Project Check、Modular Application Creator 和 SiOME 仍需独立安装及各自环境，没有自动安装或整包嵌入。
- TiaImportExport.VSExt 的已审阅公开树不足以复用完整扩展核心；TIAOpennessManager / AnyAutomation 工作台 也未建立可直接并入的许可核心证据。
- TiaCommander 的部分需求由本项目现有代码和官方 API 实现，没有复制其源代码或二进制。
- tia-linter、TiaUtilities 的相关功能采用独立实现；没有复制其 GPL 源码。候选 README 和外部原生测试不能替代本项目测试。
- AutoPLC、Agents4PLC 等数据集可供后续案例评估；目前不作为随包已验证程序库。

新候选应补足精确来源、许可证、目标版本、实际可复用代码和功能验证，再登记为已集成。不以完整项目名称代替已完成的具体功能。

### DecodePlcSimaticMl runtime

`DecodePlcSimaticMl` uses `runtime/decoder-python/python.exe` with `-I -S -B -X utf8`; it does not use `TIA_MCP_PLC_TOOLS_PYTHON`, user site-packages, Python environment variables or pip. The pinned decoder source and its MIT license are unchanged. The delivery contains CPython's original `LICENSE.txt`, complete `THIRD-PARTY-LICENSES.html` and `runtime.json` with the version, architecture and payload hashes.

Release builds run `dotnet run --project eng/release -- prepare-decoder-python -Python <absolute-release-machine-python.exe>` before recording runtime hashes. `prepare` (including `-BuildOnly`) prepares it automatically before compiling the product. These commands and the standalone preparer resolve the explicit `-Python` first, then `TIA_MCP_DECODER_PYTHON`; the value must be an absolute path to the pinned installation. Missing configuration, a missing interpreter or a wrong hash fails the step. The input must be installed CPython **3.12.10 x64**, with interpreter SHA-256 `4d6f5f81a4bca11191c4c7c6b43632694d0a4ce74e068619d8fdc161d469859a` and core DLL SHA-256 `9a0e3435aaa680d868150f87ab3e388ad2eebc22f87e036155c7b4eda8cd2120`, its standard library, original license and matching `Doc/html/license.html`. There is no PATH fallback or download. Preparation cleans the output and copies only five binaries and 59 standard-library files identified by decoder import traces; Tcl/Tk, test extensions and site-packages are excluded. The original Python, Microsoft redistributable and dependency terms remain in `LICENSE.txt` and `THIRD-PARTY-LICENSES.html`. Startup and `validate-bundle` verify the runtime receipt, file inventory and hashes. The decoder's existing XML, byte, depth, response and timeout limits remain active. The separate PLC Tools companion still uses its separately installed environment.

Updater/package and offline-readiness test fixtures invoke the same `prepare-decoder-python` command with `-Reuse`: it still validates the configured interpreter pin, then validates the complete existing receipt before reusing a runtime. Missing or invalid outputs are rebuilt under a checkout-specific process lock. `prepare` creates the decoder runtime before compilation. `merge-check` runs the selected tests; their fixtures reuse or prepare the runtime as needed. Standalone tests use `TIA_MCP_DECODER_PYTHON` and prepare on demand. The source installation must include its standard library and matching licences. CI agents without the pinned interpreter fail explicitly; they need the same pre-provisioned installation/configuration before running delivery or decoder checks. No test is silently skipped.

`TIA_MCP_DECODER_PYTHON` is build/test configuration only. A delivered installation continues to run its bundled decoder interpreter without an installed Python or this variable.
