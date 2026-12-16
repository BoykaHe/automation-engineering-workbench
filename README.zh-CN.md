# <img src="docs/assets/app-icon.png" width="48" height="48" alt="钴蓝色三层叠板工作台图标"> 自动化工程工作台（适用于 TIA Portal）

[![最新版本](https://img.shields.io/github/v/release/asckye/automation-engineering-workbench)](https://github.com/asckye/automation-engineering-workbench/releases/latest)
[![下载次数](https://img.shields.io/github/downloads/asckye/automation-engineering-workbench/total)](https://github.com/asckye/automation-engineering-workbench/releases)
[![GitHub 星标](https://img.shields.io/github/stars/asckye/automation-engineering-workbench)](https://github.com/asckye/automation-engineering-workbench/stargazers)
[![许可证：MIT](https://img.shields.io/github/license/asckye/automation-engineering-workbench)](LICENSE)

**让 AI 编程助手读写和测试西门子 TIA Portal 工程，每个写操作都先在桌面工作台等你批准。**

[English](README.md) · [文档目录](docs/README.md) · [新手使用指南](docs/getting-started/beginners.zh-CN.md) · [中文任务指南](docs/guides/task-guide.zh-CN.md) · [下载交付包](https://github.com/asckye/automation-engineering-workbench/releases)

![工作台项目页按真实接线绘制 LAD 网络，包括触点、线圈和 FB 调用，左侧是 PLC_1 的项目树](docs/assets/workbench-ladder.zh-CN.png)

## 为什么用它

- **一套工具覆盖九个精确版本**：V14 SP1、V15.1、V16–V21 及 V21.1，每个版本都通过该版本自己的 Openness SDK 操作。
- **用你已有的 AI 客户端**：MCP 服务支持 Claude Code、Codex、Gemini CLI、Cursor、VS Code Copilot、OpenCode、通义千问、Kimi 和元宝；不接 AI 客户端也能单独使用工作台。
- **V21.1 是新增版本，尚未经真机验证。** 它使用自己的版本键 `21.1`，不含 CFC、DCC 和 Test Suite 工具。
- **由你把关**：写入先只读预览，默认在工作台由人工批准，并记入哈希链审计日志。本产品没有遥测。

## 能帮你解决哪些真实工程问题

- **接手陌生工程与现场排障**
  - **离线程序关系与因果分析（不需要 TIA）**：索引导出的 SimaticML XML 与 V20/V21 SIMATIC SD（`.s7dcl`），按网络号（`.s7dcl` 另给文件行号）查看调用链、每个变量的读写点、信号追踪、改动影响面、未使用的定义，以及只读不写的变量。
  - **SCL 顺控步序转状态机**：列出 SCL `CASE` 步序的状态和转移及源码行，为每个步序画 Mermaid 状态图，并标出没有出口或没有入口的状态，以及跳到未定义步的转移。
  - **能和博途对照的梯形图**：工作台项目页按块导出的真实接线绘制 LAD 网络（并联支路、比较、通信指令、F_LAD 安全程序网络），引脚名称与博途一致；AI 客户端也可以把 LAD/FBD 网络读成逻辑表达式，并可视化对比程序块差异。
  - **可交付的硬件 IO 对账表**：自动对齐机架槽位、模块订货号与 PLC 变量表，直接导出 Excel 点表，以及“地址冲突、有变量无硬件、有硬件无变量”三份核查清单。
  - **仿真上的互锁诊断**：从运行中的 PLCSIM Advanced 实例按符号读取写入者的门控条件（含优化 DB 成员），排查“为什么没有输出”，不接触实体 PLC。
- **批量编写 PLC 与 HMI 程序，进工程之前先查一遍**
  - **常用工程对象全覆盖**：PLC 程序块（SCL、LAD、FBD、DB、UDT、软件单元）、监控表与强制表、经典 HMI 与 WinCC Unified 画面、硬件与子网、项目库与全局库、Git / VCI 版本控制。
  - **导入前先检查整个目录**：`AuditEngineeringExports(preflight=true)` 检查 SCL 语法、SimaticML 是否符合本机 PublicAPI 架构、块名称和编号是否重复，以及语义规则；之后按预览并批准的顺序导入（`PlanArtifactImportOrder` 可按声明的依赖排序），编译另行执行。
  - **编译能过、现场会出事的隐患**：开启 `semanticRules` 后，离线揪出 `Temp` 里的定时器和边沿实例、同一输出多处线圈、主循环与循环中断共写同一点、`CASE` 中出不去的状态。
  - **可复用的组件库**：把自己的库部件做成组件库包（SCL、S7DCL 或 SimaticML 源码，或引用本机已安装的全局库），并决定哪些允许 AI 使用。工作台的 **组件库** 页显示库块的引脚和程序，可以列出希望 AI 优先使用的块，也可以把自己的块与库块对比。
- **免硬件虚拟调试**
  - **内置被控对象模型（`plantModel`）**：PLCSIM Advanced 测试场景可模拟数字反馈、单或双限位气缸、一阶惯性、积分过程和 PROFIdrive 驱动握手，运行中可注入和清除故障。
  - **逐周期录波与测试报告**：按扫描周期推进、按条件等待（`waitUntil`），单步模式下逐周期记录每个变化（只维持一个周期的脉冲也能抓到），导出 JUnit 和 FAT/SAT 报告。
- **技改迁移与上位机对接**
  - **非优化 DB 地址表**：离线算出标准访问全局 DB 与嵌套 UDT 成员的字节和位偏移，用于 SCADA、MES 或第三方触摸屏通信（64 位类型暂不计算）。
  - **老项目迁移辅助**：拆解 S7-300/400 STL/AWL 的控制流和地址寄存器风险，对比块接口，并提示 WinCC Unified JavaScript 中残留的经典 HMI（VBS 风格）写法。
- **让 AI 客户端干活，由你把关**
  - **给 AI 核实过的示例**：`FindTools` 和 `GetToolUsage` 按版本给出经过核实的调用示例，让 AI 选对工具、填对参数。
  - **每个写操作都等你确认（除非你关闭了审批）**：写入先预览，在工作台审批卡上列出要写入的每一个值，执行前对照工程再核对一次，按阶段报告结果（`meta.stages`），并记入哈希链审计日志。密码可以留在工作台里输入（`workbench:<名称>`，`<名称>` 是凭据名称），不经过 AI 客户端。

![工作台审批卡：一个待批准的写请求要删除一个块并导入另一个块，下方是拒绝和批准执行按钮](docs/assets/workbench-approval.zh-CN.png)

## 工作原理

![AI MCP 客户端与工作台项目页共享 FoundationHost 会话，由匹配版本的隔离 PLC worker 操作 TIA Portal](docs/assets/architecture.zh-CN.svg)

每个 TIA 版本有自己的宿主 `runtime/v<发布键>/TiaMcp.FoundationHost.exe --release-key <发布键>`（`<发布键>` 如 `21`）。宿主运行 `worker/` 下按该版本官方 Openness SDK 编译的隔离 .NET Framework 4.8 PLC worker。AI 客户端与工作台共用同一会话、审批和审计日志。

## 快速开始

1. 安装对应版本的西门子 TIA Portal、Openness 组件及许可证，并将当前 Windows 账户加入 `Siemens TIA Openness` 用户组。
2. 从 [Releases](https://github.com/asckye/automation-engineering-workbench/releases) 下载交付 ZIP 及其 `.sha256` 校验文件，完整解压到较短的固定本地目录；该目录须不需要管理员权限就能写入，不要放在 `C:\Program Files`。
3. 运行 `TiaOpenness.exe`。在 **检查** 页选择 AI 客户端的位置，点击 **一键配置**；完成后页面给出要填进 AI 客户端的地址。第 4 步是手动完成同样的配置。
4. 在 **MCP** 页选择本机 TIA 版本和连接拓扑（**本机直连** 或 **虚拟机 / 远程**），启动服务并复制服务地址。在 AI 客户端中把该地址添加为 HTTP（Streamable HTTP）类型的 MCP 服务，不需要密钥。使用期间保持工作台打开。各客户端的写法见[配置指南](docs/getting-started/configuration.md#在-ai-客户端中填写地址)。
5. 让 AI 客户端处理已打开的工程；或切换到 **项目** 页，绑定工程与 PLC，自己浏览、导出、导入、编译和保存。常用提示词见[中文任务指南](docs/guides/task-guide.zh-CN.md)。

> [!IMPORTANT]
> 正式版位于 **Latest**；测试版和候选版标有 **Pre-release**。GitHub 自动生成的 `Source code` 压缩包不含运行二进制。可执行文件尚未代码签名，首次启动时 Windows SmartScreen 可能提示警告。交付包不携带西门子 TIA Portal 程序集，运行时从本机已安装的 TIA 加载 Openness。已下载发布包以包内文档为准。

更多帮助：[新手使用指南](docs/getting-started/beginners.zh-CN.md)讲解虚拟机路径核对、PLC 选择和首个 SCL 导入练习。另见[配置指南](docs/getting-started/configuration.md)、[Claude Code 插件安装](docs/getting-started/plugin.md)和[从 3.3 迁移到 4.0](docs/guides/migrate-3.3-to-4.0.md)（3.3 更新器不推送 4.x，请并排安装）。参与真机测试反馈请参照[预发布真机验证清单](docs/guides/beta-tester-checklist.md)。

### 没有 TIA Portal 时先体验

- 在解压根目录执行 `TiaOpenness.exe --mock --lang zh`，用模拟数据体验调用记录、**检查**、**审计** 和 **日志** 界面；**项目**、**MCP** 和 **设置** 在演示模式下不可用。

## 桌面工作台

单一中英双语窗口 `TiaOpenness.exe` 提供 **项目**（含程序块与版本控制）、**协作**（待批请求与 AI 调用记录）、**MCP**、**检查**、**审计**、**日志** 和 **组件库** 页，以及 **设置** 面板。可以附着 AI 正在使用的会话把关，也可以不启动任何 AI 客户端独立操作工程。

## 安全护栏

1. **先预览，再人工批准**：写操作与在线写操作先执行只读预览，在工作台等待批准，并记入哈希链审计日志（`data/logs/audit`）。
2. **防并发覆盖**：覆盖 PLC 块、UDT 或变量表前，若目标自预览以来有变化，返回 `PLAN_STALE` 并拒绝写入。
3. **密码只在工作台输入**：`workbench:<名称>` 引用在审批卡中填写密码，密码不经过 AI 客户端。
4. **分阶段报告结果**：300 多个写工具在 `meta.stages` 中分别报告 `write`、`readback`、`compile`、`save`、`download` 和 `behavior`；结果未知（`OUTCOME_UNKNOWN`）的写入不会自动重发。
5. **隔离实体 PLC**：在线写入必须给出明确的 IPv4 地址，即使关闭写入审批仍须工作台批准；下载到实体 PLC 还须确认物理目标。

细节和当前例外见[写入保护](docs/reference/capabilities.md#写入保护)和[安全标准与威胁模型](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/security.md)。

## 网络与隐私

[网络与隐私](docs/guides/network-and-privacy.zh-CN.md)列出本产品的全部网络连接（本产品没有遥测），并说明完全离线运行和只读试用的做法。本机服务只监听 `127.0.0.1`，这台电脑的所有程序和用户都能访问。写入须由你审批，除非你关闭了审批。虚拟机中的服务使用网络地址，没有密钥，任何能访问该地址的设备都能调用工具，请仅在可信局域网或仅主机（Host-Only）虚拟网络中启用。

## 支持的 TIA 版本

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
| V21.1（未经真机验证） | 509 | 106 |
<!-- generated:tool-counts:end -->

- **精简模型上下文**：九个版本默认使用 `lite` 档；其余工具通过 `FindTools` 检索、用 `CallTool` 调用，也可通过 `--profile full` 全量开启；`--profile compact` 只列 27 个核心工具（小于 40 KB），适合本地小模型。调用不熟悉的操作前，用 `GetToolUsage(toolName, operation)` 获取对应版本的参数说明、完整编程示例（`language` / `exampleId`）和返回解释。
- **精确版本**：V14 SP1、V15.1 不等同于原版 V14、V15。
- **运行时**：工作台与宿主所需的 .NET 10 运行时已随包附带（`runtime/dotnet`）；PLC worker 使用系统自带的 .NET Framework 4.8（Windows 10 1903 及以上）。

详见[逐版本工具说明](docs/reference/version-tools.md)与[已接入生态工具](docs/reference/ecosystem-tools.md)。

## 验证状态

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

V21.1（未经真机验证）：未运行，509 个注册工具。

部分记录来自较早的候选版本，在完整表中以 ᵒ 标出。

[查看每个工具的真机记录](docs/reference/real-machine-status.md)
<!-- generated:real-machine-status:end -->

九版编译、契约、XSD 与离线测试同真实 TIA Portal 工程验收分开记录；未在真机台账中验证的新增能力标注 **NOT RUN**。构建或离线检查通过不代表在所有 CPU 型号、固件及补丁级别上均已完成真机验证，边界说明见[能力与验收说明](docs/reference/capabilities.md)。

## 文档与社区

- [文档目录](docs/README.md) · [变更记录](CHANGELOG.md) · [第三方许可证](docs/licenses/THIRD-PARTY-NOTICES.md)
- 问题报告和功能建议请提交到 [GitHub Issues](https://github.com/asckye/automation-engineering-workbench/issues)。

## 开发和维护

仓库仅维护 `master` 分支，运行二进制通过 GitHub Releases 分发而不纳入 Git 跟踪。配置好文档规定的官方 SDK 目录与固定版本伴随 Python 环境后，可在干净工作树根目录按 `eng/msbuild/Version.props` 当前版本（`4.6.5`）构建并打包全部九个版本：

```powershell
dotnet run --project eng/release -- prepare -Version 4.6.5 -BuildOnly -PublicApiRoot <SDK-root> -Python <python.exe>
```

`-BuildOnly` 仅编译并生成九版交付目录，不执行完整发布门禁，也不封存正式候选包。

从 4.6 起，每个发布在 ZIP 和 `.sha256` 之外附 CycloneDX 格式的 SBOM（`.cdx.json`）。从源码到发布包的完整步骤见下方的发布流程，核对方法见[网络与隐私](docs/guides/network-and-privacy.zh-CN.md#发布完整性)。

[构建与验证](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/validation.md) · [发布流程](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/release.md) · [开发进度](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/plan/progress.md) · [运行时布局](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/design.md#3-运行时布局)

## 星标趋势

[![asckye/automation-engineering-workbench 的星标数随时间变化图](https://api.star-history.com/svg?repos=asckye/automation-engineering-workbench&type=Date)](https://star-history.com/#asckye/automation-engineering-workbench&Date)

## 来源、许可证和商标

自动化工程工作台最初派生自 MIT 许可的 [bulaofen0036-coder/TIA_Portal_Openness_MCP](https://github.com/bulaofen0036-coder/TIA_Portal_Openness_MCP)，现由 asckye 独立设计与开发。原始版权声明保留在 [LICENSE](LICENSE)，来源记录见 [NOTICE](NOTICE.md)。

本项目原名 **TIA Portal Openness MCP**。可执行文件 `TiaOpenness.exe`、Claude Code 插件 ID `tia-portal-openness-mcp` 和 MCP 服务名 `tia-portal` 保持不变以兼容已有配置，旧仓库链接由 GitHub 自动重定向。

TIA Portal、SIMATIC、STEP 7、WinCC 和 Openness 是 Siemens AG 的商标；本项目与 Siemens 无关联，也未获得 Siemens 的认可或背书。
