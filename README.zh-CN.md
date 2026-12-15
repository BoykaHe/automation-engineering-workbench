# <img src="docs/assets/app-icon.png" width="48" height="48" alt="钴蓝色三层叠板工作台图标"> 自动化工程工作台（适用于 TIA Portal）

[English](README.md) · [新手使用指南](docs/getting-started/beginners.zh-CN.md) · [中文任务指南](docs/guides/task-guide.zh-CN.md) · [文档目录](docs/README.md) · [下载交付包](https://github.com/asckye/automation-engineering-workbench/releases)

面向 Siemens TIA Portal Openness 的 **Windows 桌面工作台与 MCP 服务**，精确覆盖 **V14 SP1、V15.1 及 V16–V21** 共八个版本。无论你只是接手陌生老工程查故障、核对 IO 点表，还是结合 AI 编程助手批量生成程序、做免硬件虚拟调试或跨代技改迁移，都可以在同一套默认受工作台人工审批与哈希链审计保护的环境中完成。

> [!NOTE]
> **名称与版本说明**：原名 **TIA Portal Openness MCP**。可执行文件 `TiaOpenness.exe`、Claude Code 插件 ID `tia-portal-openness-mcp` 和 MCP 服务名 `tia-portal` 保持不变以兼容已有配置，旧仓库链接由 GitHub 自动重定向。本页对应 4.x 源码（当前版本：[v4.4.5](docs/releases/v4.4.5.md)，GitHub **Latest**）。3.3 更新器不推送 4.x，请按[从 3.3 迁移到 4.0](docs/guides/migrate-3.3-to-4.0.md)并排安装；已下载发布包以包内文档为准。

![AI MCP 客户端与工作台项目页共享 FoundationHost 会话，由匹配版本的隔离 PLC worker 操作 TIA Portal](docs/assets/architecture.zh-CN.svg)

## 能帮你解决哪些真实工程问题

- **接手陌生工程与现场排障**
  - **离线程序关系与因果分析（不需要 TIA）**：索引导出的 SimaticML XML 与 V20/V21 SIMATIC SD（`.s7dcl`），按网络号（`.s7dcl` 另给文件行号）查看调用链、每个变量的读写点、信号追踪、改动影响面、未使用的定义，以及只读不写的变量。
  - **SCL 顺控步序转状态机**：列出 SCL `CASE` 步序的状态和转移及源码行，为每个步序画 Mermaid 状态图，并标出没有出口或没有入口的状态，以及跳到未定义步的转移。
  - **能和博途对照的梯形图**：工作台项目页按块导出的真实接线绘制 LAD 网络（并联支路、比较、通信指令、F_LAD 安全程序网络），引脚名称与博途一致；AI 客户端也可以把 LAD/FBD 网络读成逻辑表达式，并可视化对比程序块差异。
  - **可交付的硬件 IO 对账表**：自动对齐机架槽位、模块订货号与 PLC 变量表，直接导出 Excel 点表，以及“地址冲突、有变量无硬件、有硬件无变量”三份核查清单。
  - **仿真上的互锁诊断**：从运行中的 PLCSIM Advanced 实例按符号读取写入者的门控条件（含优化 DB 成员），排查“为什么没有输出”，不接触实体 PLC。
- **批量编写 PLC 与 HMI 程序，进工程之前先查一遍**
  - **常用工程对象全覆盖**：PLC 程序块（SCL、LAD、FBD、DB、UDT、软件单元）、监控表与强制表、经典 HMI 与 WinCC Unified 画面、硬件与子网、项目库与全局库、Git / VCI 版本控制。
  - **导入前先检查整个目录**：`AuditEngineeringExports(preflight=true)` 在批量导入之前检查整个目录：SCL 语法、SimaticML 是否符合本机 PublicAPI 架构、块名称和编号是否重复，以及语义规则；之后按预览并批准的顺序导入（`PlanArtifactImportOrder` 可按声明的依赖排序），编译另行执行。
  - **编译能过、现场会出事的隐患**：开启 `semanticRules` 后，离线揪出 `Temp` 里的定时器和边沿实例、同一输出多处线圈、主循环与循环中断共写同一点、`CASE` 中出不去的状态。
  - **可复用的组件库**：把自己的库部件做成组件库包（SCL、S7DCL 或 SimaticML 源码，或引用本机已安装的全局库），并决定哪些允许 AI 使用。
- **免硬件虚拟调试**
  - **内置被控对象模型（`plantModel`）**：PLCSIM Advanced 测试场景可模拟数字反馈、单或双限位气缸、一阶惯性、积分过程和 PROFIdrive 驱动握手，运行中可注入和清除故障。
  - **逐周期录波与测试报告**：按扫描周期推进、按条件等待（`waitUntil`），单步模式下逐周期记录每个变化（只维持一个周期的脉冲也能抓到），导出 JUnit 和 FAT/SAT 报告。
- **技改迁移与上位机对接**
  - **非优化 DB 地址表**：离线算出标准访问全局 DB 与嵌套 UDT 成员的字节和位偏移，用于 SCADA、MES 或第三方触摸屏通信（64 位类型暂不计算）。
  - **老项目迁移辅助**：拆解 S7-300/400 STL/AWL 的控制流和地址寄存器风险，对比块接口，并提示 WinCC Unified JavaScript 中残留的经典 HMI（VBS 风格）写法。
- **让 AI 客户端干活，由你把关**
  - **用你已有的 AI 客户端**：Claude Code、Codex、Gemini CLI、Cursor、VS Code Copilot、OpenCode、通义千问、Kimi、元宝，都可以在工作台的“客户端”页一键配置；`FindTools` 和 `GetToolUsage` 按版本给出经过核实的调用示例，让 AI 选对工具、填对参数。
  - **每个写操作都等你确认**：写入先预览，在工作台审批卡上列出要写入的每一个值，执行前对照工程再核对一次，按阶段报告结果（`meta.stages`），并记入哈希链审计日志。密码可以留在工作台里输入（`workbench:<名称>`），不经过 AI 客户端。

## 五道工控安全护栏

1. **写前只读预检与人工逐笔审批**：所有写操作与在线写操作默认先执行只读预览预检，再进入工作台审批队列；批准后派发，决策全程记入 `data/logs/audit` 哈希链审计日志。
2. **覆盖前防并发踩踏**：PLC 块、UDT 与变量表在覆盖导入前自动复核目标自预览以来是否被他人或界面改动，发生变化立即拒绝写入（`PLAN_STALE`）。²
3. **密码不经过大模型**：在支持的凭据参数中填写 `workbench:<名称>` 引用，真实密码在工作台审批卡本机输入并在派发时替换，不经过 AI 客户端，日志只记录引用。
4. **六阶段透明执行结论**：覆盖 300 余个写工具的 `meta.stages` 明确区分“写入、读回、编译、保存、下载、运行行为”各阶段真实完成状态；结果未知的写入（`OUTCOME_UNKNOWN`）绝不自动重发，重试前请先核对目标状态。
5. **实体 PLC 强隔离**：在线写入必须给出明确的 IPv4 地址（可配置 IPv4 白名单限制），即使关闭写入审批仍须工作台人工批准；下载到真实 PLC 还须显式确认物理目标。¹

¹ `RunPlcCompanionTool` 运行自行选择主机的第三方工具；它始终需要工作台审批，配置在线目标白名单时被拒绝。

² `SeedProjectFromReference` 在 `overwrite=true` 时暂不复核被替换的 PLC 类型和块的状态；其计划哈希只覆盖参数、参考文件和绑定的工程。HMI 导入 `ImportHmiScreen`、`ImportHmiTagTable`、`ImportHmiConnection`、`ImportHmiScreensFromDirectory`、`ImportHmiTagTablesFromDirectory` 和 Unified 导入（`ExchangeUnifiedTags`、`ExchangeUnifiedScriptModules`、`ImportUnifiedOpcUaAlarms`、`ImportUnifiedEngineeringList`）在 `overwrite=true` 时，计划哈希只绑定参数和绑定的工程，不复核被替换目标的状态。

## 桌面工作台与快速开始

单一中英双语桌面窗口（`TiaOpenness.exe`）提供 **项目**（含程序块与版本控制）、**协作**（待批请求与 AI 调用记录）、**MCP**、**客户端**、**检查**、**审计**、**日志** 七个活动页及 **设置** 面板。工程师既可附着 AI 正在使用的共享会话协同把关，也可不启动任何 AI 客户端独立操作工程。

> [!IMPORTANT]
> 从 [Releases](https://github.com/asckye/automation-engineering-workbench/releases) 下载交付 ZIP 及其 `.sha256` 校验文件，完整解压到较短的固定本地目录。试用预发布版请选择标有 **Pre-release** 的条目；正式版位于 **Latest** 下，文件名为 `TIA_MCP_v<版本>_<日期>.zip`（如 `TIA_MCP_v4.4.5_<日期>.zip`）。GitHub 自动生成的 `Source code` 压缩包不含运行二进制。可执行文件尚未代码签名，首次启动时 Windows SmartScreen 可能提示警告。

4.x 交付包不携带西门子 TIA Portal 程序集，运行时从本机已安装的 TIA Openness 目录加载；3.x 历史发布附件保持原样。交付包内含运行程序、用户文档、工程模板、Claude Code 插件与生态资源；源码、构建脚本与门禁工具保留在本仓库。

1. **接入 AI 编程助手**：运行 `TiaOpenness.exe`，先在 **检查** 页确认 Openness 环境就绪，再在 **MCP** 页选择本机 TIA 版本及连接拓扑（**同一台电脑** 或 **虚拟机 ↔ 宿主机**），随后在 **客户端** 页一键写入并备份 Claude Code、Codex、Gemini CLI、Cursor、VS Code Copilot、OpenCode (DeepSeek / GLM / Grok)、Qwen、Kimi 或 Yuanbao 配置，重启客户端开启新会话。详见[配置指南](docs/getting-started/configuration.md)与 [Claude Code 插件安装](docs/getting-started/plugin.md)。
2. **在工作台直接操作工程**：打开 **项目** 页，连接前在顶部选择匹配的 TIA 版本，绑定已打开的工程与目标 PLC，即可在同一受控会话中浏览对象、导入导出、编译和保存。常用提示词模板见[中文任务指南](docs/guides/task-guide.zh-CN.md)。
3. **无 TIA 环境离线体验**：在解压根目录执行 `TiaOpenness.exe --mock --lang zh`，体验调用记录、环境检查、审计与日志界面，结果为模拟数据；项目、MCP、客户端和设置在演示模式下不可用。

首次上手建议阅读[新手使用指南](docs/getting-started/beginners.zh-CN.md)完成用户组配置、虚拟机路径核对与首个 SCL 导入练习；参与真机测试反馈请参照[预发布真机验证清单](docs/guides/beta-tester-checklist.md)。虚拟机通过本地 stdio 中继连接宿主机上免密钥的 HTTP 端点，任何能访问该端点的设备都能调用工具，请仅在可信局域网或仅主机（Host-Only）虚拟网络中启用。[网络与隐私](docs/guides/network-and-privacy.zh-CN.md)列出本产品的全部网络连接（本产品没有遥测），并说明完全离线运行和只读试用的做法。

## 支持版本与工具目录

<!-- generated:tool-counts:begin -->
由 `generate-tool-counts` 从 `manifest/version-tools.json` 和 `ToolProfiles.resx` 生成。以运行时 `tools/list` 为准。

| TIA 版本 | 注册工具数 | lite 档 |
|---|---:|---:|
| V14 SP1 | 291 | 95 |
| V15.1 | 332 | 98 |
| V16 | 358 | 98 |
| V17 | 381 | 98 |
| V18 | 406 | 100 |
| V19 | 482 | 100 |
| V20 | 503 | 103 |
| V21 | 522 | 106 |
<!-- generated:tool-counts:end -->

<!-- generated:real-machine-status:begin -->
### 真机记录覆盖 3226/3275 个已注册的工具与版本组合

| TIA 版本 | 注册工具 | 调用西门子 API | 有实机记录 | 全部成功 | 有失败 | 最近候选提交 | 运行日期（UTC） |
|---|---:|---:|---:|---:|---:|---|---|
| V14 SP1 | 291 | 194 | 286 | 170 | 3 | 039436e3 | 2026-11-26 |
| V15.1 | 332 | 235 | 326 | 197 | 4 | 039436e3 | 2026-11-26 |
| V16 | 358 | 261 | 350 | 206 | 37 | 039436e3 | 2026-11-26 |
| V17 | 381 | 283 | 374 | 221 | 26 | 039436e3 | 2026-11-26 |
| V18 | 406 | 307 | 398 | 227 | 32 | 039436e3 | 2026-11-26 |
| V19 | 482 | 375 | 476 | 293 | 35 | 039436e3 | 2026-11-26 |
| V20 | 503 | 386 | 497 | 295 | 58 | 039436e3 | 2026-11-26 |
| V21 | 522 | 399 | 519 | 316 | 67 | 5fbf8d0c | 2026-12-04 |

部分记录来自较早的候选版本，在完整表中以 ᵒ 标出。

[查看每个工具的真机记录](docs/reference/real-machine-status.md)
<!-- generated:real-machine-status:end -->

- **精简上下文与按需发现**：八个版本默认提供 95–106 个高频工具（`lite` 档），大幅节省模型上下文开销；其余工具通过 `FindTools` 按需检索并用 `CallTool` 调用，也可通过 `--profile full` 全量开启。调用不熟悉的操作前，使用 `GetToolUsage(toolName, operation)` 获取对应版本的参数说明、完整编程示例（`language` / `exampleId`）和返回解释。
- **八版统一宿主与会话隔离 worker**：根启动器为 `TiaOpenness.exe`，八版宿主入口为 `runtime/v<发布键>/TiaMcp.FoundationHost.exe --release-key <发布键>`；每个 MCP 会话启动独立的 `.NET Framework 4.8` 版本匹配 `PLC worker` 执行官方 Openness SDK 调用，按会话和版本隔离。注意 V14 SP1、V15.1 不等同于原版 V14、V15。详见[逐版本工具说明](docs/reference/version-tools.md)、[已接入生态工具](docs/reference/ecosystem-tools.md)与[安全标准与威胁模型](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/security.md)。

## 环境要求与验收边界

- **运行环境**：需本机独立安装对应版本的 TIA Portal、Openness 组件及许可证，并将当前 Windows 账户加入 `Siemens TIA Openness` 用户组。工作台与宿主所需的 .NET 10 运行时已随包附带（`runtime/dotnet`）；PLC worker 使用系统自带的 .NET Framework 4.8（Windows 10 1903 及以上）。目录约定见[运行时布局](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/design.md#3-运行时布局)。
- **验证透明度**：八版编译、契约、XSD 与离线测试同真实 TIA Portal 工程验收严格分开记录；未在真机台账中验证的新增能力保持标注 **NOT RUN**。构建或离线检查通过不代表在所有 CPU 型号、固件及补丁级别上均已完成真机验证，边界说明见[能力与验收说明](docs/reference/capabilities.md)。

## 开发和维护

仓库仅维护 `master` 分支，运行二进制通过 GitHub Releases 分发而不纳入 Git 跟踪。配置好文档规定的官方 SDK 目录与固定版本伴随 Python 环境后，可在干净工作树根目录按 `eng/msbuild/Version.props` 当前版本（`4.5.0`）构建并打包全部八个版本：

```powershell
dotnet run --project eng/release -- prepare -Version 4.5.0 -BuildOnly -PublicApiRoot <SDK-root> -Python <python.exe>
```

`-BuildOnly` 仅编译并生成八版交付目录，不执行完整发布门禁，也不封存正式候选包。

[构建与验证](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/validation.md) · [发布流程](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/release.md) · [开发进度](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/plan/progress.md) · [变更记录](CHANGELOG.md) · [第三方许可证](docs/licenses/THIRD-PARTY-NOTICES.md)

## 来源、许可证和商标

自动化工程工作台最初派生自 MIT 许可的 [bulaofen0036-coder/TIA_Portal_Openness_MCP](https://github.com/bulaofen0036-coder/TIA_Portal_Openness_MCP)，现由 asckye 独立设计与开发。原始版权声明保留在 [LICENSE](LICENSE)，来源记录见 [NOTICE](NOTICE.md)。

TIA Portal、SIMATIC、STEP 7、WinCC 和 Openness 是 Siemens AG 的商标；本项目与 Siemens 无关联，也未获得 Siemens 的认可或背书。
