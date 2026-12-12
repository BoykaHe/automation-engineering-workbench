# 0056 全仓架构蓝图重构：内部换骨，外部不断连

- 状态：已采纳
- 日期：2026-12-05
- 决策者：维护者（2026-12-05 明确批准全新架构蓝图重构，并要求与 4.4 协同排期）
- 置信度：中
- 相关：[ADR 0043](0043-recording-maintainer-approvals.md)（批准记录）；[ADR 0054](0054-no-check-loosening-without-approval.md)（检查不放宽）；[ADR 0022](0022-engine-retirement-and-eight-release-unification.md)（八版共用一套逻辑）；[ADR 0039](0039-repository-rename-never-reuse-old-name.md)（可执行文件名不变）；[ADR 0053](0053-bundle-root-and-data-root.md)（包根与数据根）；[开发计划](../../plan/plan.md#架构蓝图重构)

## 背景

3.x 到 4.x 的演进留下了几类结构问题（2026-12-05 对照 master `0f18c56e` 核实）：

- `src/Shared` 有 297 个不属于任何工程的源文件，靠 `*Sources.props` 复制编译（`src/ToolPipeline/ToolPipelineSources.props` 一份就有 246 行显式清单），并用到 `extern alias`。
- 同一事物有四代名称并存：`TiaMcpServer`、`TiaMcpConfigurator`、`Engine*`、`Ported*`、`KeptCode`、`Studio`。
- 工作台仍保留 `src/Studio/Bridge`、`src/Studio/Client` 和 8 个 `src/Studio/Openness/V14Sp1..V21` 工程；适配器按版本各有一个工程。
- `PlcFoundationEngine` 有 89 个 partial 文件，共 14,897 行。
- 构建输出散在各工程的 `bin`/`obj`、仓库根的 `bin-build`、`staging` 和开发态 `runtime`。

这些问题拖慢审查和合并，也让新功能难以落位。

## 选项

1. 维持现状，只在功能任务中顺手整理。
2. 按维护者批准的完整架构蓝图分阶段重构：源码收拢为 `eng/`、`src/{Core,Openness,Channels,Host,Workbench,Tooling}`、`content/`、`third_party/`、`tests/`、`docs/`、`artifacts/`。重命名、静态资产迁到 `content/` 和输出根切换放在 4.4 功能全部合入之后集中做。
3. 一次性全仓大迁移：与在途功能分支冲突，违反小分支不堆叠的工作规则。

## 决定

采用选项 2。内部的目录、程序集划分、类名和命名空间按蓝图现代化，以下四条外部兼容红线不得破坏。

1. **交付 ZIP 的内部布局和入口文件名不变。** 已发布的 4.0–4.3 客户端上的 `TiaMcp.Updater.exe` 和用户写好的 AI 客户端配置都写死了包内路径。交付包继续产出以下路径：
   - 包根 `TiaOpenness.exe`；
   - `runtime/studio/TiaOpenness.exe`；
   - `runtime/v<key>/TiaMcp.FoundationHost.exe`、`runtime/v<key>/worker/TiaMcp.PlcWorker.<key>.exe`；
   - `runtime/tools/TiaMcp.{Updater,WriteGuard,PluginLauncher}.exe`；
   - `manifest/*`、`hooks/hooks.json`、`.claude-plugin/*`，以及 `delivery-files.json` 列出的其余文件。

   源码目录搬到 `eng/`、`content/` 之后，由发布工具中声明式的“源码路径 → 包内路径”映射表生成交付包。
   - 每次改动打包路径的子批都要对比改动前后的交付包文件清单：已有路径一个不少，入口文件名不变。
   - 把散装源码收敛为类库时可以新增程序集文件（例如 `runtime/v<key>/` 或 worker 目录中的新 DLL）；新增的文件在 `delivery-files.json` 中列出，并在报告中逐项写明。
   - `delivery-files.json` 中的 `legacyCleanup` 只能增加条目。
2. **MCP 协议和本机进程间通信的线格式不变。** 以下内容不变：工具名、参数名、V4 信封的 JSON 字段名、三条命名管道名（`TiaMcp.{Approval,Workbench,Operator}.v1.<sha256>`）、Worker 协议 2 的线格式。例外只有 4.4 中已单独批准的改动：撤下 13 个在所有版本都报 `UNSUPPORTED_CAPABILITY` 的工具、收紧 `RunToolTransaction.calls`、新增工具。重构子批的八版契约基线必须逐字节不变。
3. **Openness 的线程和织入不变量不变。** 以下内容不变：
   - V14 SP1–V19 使用 STA、V20–V21 使用 MTA 的线程归属；
   - 原生调用的顺序、参数和所属线程；
   - `NativeCallWeaver` 在编译期对全部原生调用插桩；
   - 原生句柄不作为共享可变状态跨越边界。

   拆分 `PlcFoundationEngine` 和收敛适配器工程的每个子批，都要用八版 SDK 编译，并核对织入调用点清单不变。
4. **测试和门禁强度只增不减（[ADR 0054](0054-no-check-loosening-without-approval.md)）。**
   - 重构结束时，全仓有效断言数、契约快照覆盖和静态棘轮都不得削弱。
   - 工程合并、文件搬迁、类型和命名空间统一会引起映射变更，涉及 `tests/test-suites.json`、`CheckLoosening`、`analyzer-warnings-baseline.json` 和契约基线。每批由主导代理核实等价性（迁移前后的测试名单、通过数和断言计数逐项对应），再按 [ADR 0043](0043-recording-maintainer-approvals.md) 单独提交 “Record maintainer approval …”，依据写“维护者 2026-12-05 批准全新架构蓝图重构”。
   - 降低最低通过数、提高最大跳过数、删除断言或放宽阈值不在本批准范围内。

其他约定：

- 内部根命名空间保留 `TiaMcp` 前缀，统一为 `TiaMcp.<Layer>.<Domain>`。
- 阶段 1 的实施决定（2026-12-05，主导代理按维护者的常设批准采用建议）：
  - 宿主工具源码迁入 `src/Host/Tools/<领域>/` 后仍编入 `TiaMcp.ToolPipeline` 程序集，因为 `McpServer`、`InvocationJournal` 是跨文件的 partial 类型；MCP 管线代码放 `src/Host/Pipeline/`。
  - 同时被 net48 worker/适配器和 net10.0 宿主编译的文件迁入多目标的 `src/Core` 类库。
  - 审批与审计原语依赖 `Logic.V4` 的类型；拆到 `src/Core/Security` 之前先把所需的 V4 基础类型下移，具体方案在该子批的任务说明中定。
  - 测试工程的 `extern alias` 随阶段 5 的测试重整移除。补充（2026-12-11 复核）：阶段 5 实际保留了 8 组夹具别名（由 `TestAliasSources.cs` 固定，另有 `src/PlcWorker` 的 `plcsim`），因为夹具与产品同名类型须并存；其余别名已移除。
  - 1A-3 建立 `TiaMcp.Core.Security`（net48;net10.0，不依赖 JSON）：宿主、worker 和 Studio 目录各新增一个 DLL。
  - 1A-4 分为 4a/4b/4c：4a 建立 `TiaMcp.Core.Protocol`（net48;net10.0，使用 System.Text.Json，Contracts、Foundation 适配器和 PLC 工作进程不得引用；Studio Openness 适配器经 Studio Core 引用），收入工作台控制、操作端、调用计时和凭据引用原语；宿主和 Studio 目录各新增一个 DLL。4b 下移 V4 基础类型，4c 处理 DataLocations 和 Audit*：4c-1 把 TiaVersionCatalog、BundleLayout、DataLocations、JournalRetention 移入 `src/Core/Protocol/Locations`，宿主、工作台和桥接进程只保留一份（适配器、worker 等仍链接内部副本），4c-2 处理 Audit 与设置。
  - 1A-4b 把 9 个 V4 基础类型文件（信封、错误、分页、计划、编解码、校验、结果映射、消费端信封、诊断词表）移到 `src/Core/Protocol/V4/`，命名空间 `TiaMcp.Logic.V4` 保留到阶段 5；Studio Core 改为引用协议类库，Studio 桥接目录新增 `TiaMcp.Core.Protocol.dll`；不改任何 MCP 输出。
  - 1A-4c-2 把审计链（AuditLog、AuditInvocation、AuditCli）、审批与在线目标设置（ApprovalSettings、OnlineTargetSettings）和 WorkbenchControlPipe 共 6 个文件移入 `src/Core/Protocol` 的 `Audit/`、`Settings/` 和根目录，改为公开类型；删除审计链和控制管道名的两个链接清单（`src/Shared/*Sources.props`），命名空间 `TiaOpenness.Shared` 保留到阶段 5；不新增 DLL，不改审计文件、设置文件格式和管道名。
- 可执行文件名和 Claude Code 插件 ID 不变。
- 每个阶段分成若干子批。每个子批写任务说明前，先对照当时的 master 核实前提，过时的前提在说明中更正。
- 每次交回由独立的 AI 审查，再通过主机 `merge-check` 合并。
- 补充（2026-12-10 主导代理决定，2026-12-11 补记）：6B-1a 统一命名空间后，`OfflineToolExecution` 写入 `meta.error` 的异常文本与织入器的调用点字符串改带 `TiaMcp.*` 命名空间；这是诊断文本，不属于工具名、参数、信封字段或 worker 协议，按例外接受，清单见 `bin-build/arch6/6B-1a/D-B1-inventory.md`。

### 阶段与 4.4 的穿插

| 阶段 | 内容 | 与 4.4 的关系 |
|---|---|---|
| 0 | FIX-SM-43：修补 `stateMachines` 的三处边界；`SafeXml` 源码契约改为逐个调用点检查，并要求 `MaxCharactersInDocument`；删除零调用的 `SwallowedExceptions.Note` | 与 4.4 第 1 批的 FEAT-LIB-a、FEAT-SPEED-a1 并行，文件不重叠 |
| 1 | ARCH-1A/1B/1C：取消散装的 `src/Shared`，建立 `eng/msbuild`、`src/Core/Security` 和 `src/Host/Tools/<领域>` 骨架，按领域整理契约和测试目录 | 独占执行：FEAT-LIB-a 和 FEAT-SPEED-a1 合入后立即开始，期间不开新的功能分支；FEAT-LIB-b 和 FEAT-SPEED-a2 在其后开始 |
| 2 | ARCH-2A/2B：V16–V19 版本控制页改走 Operator 管道，删除 Studio 的 Bridge、Client 和 8 个 Openness 工程 | 与 4.4 第 1 批的后半部分并行 |
| 3 | ARCH-3A/3B/3C：`src/Workbench` 全面启用 Nullable、按页面整理目录和 ViewModel；`build-tools` 移到 `eng/` | 与 4.4 第 2 批并行，在第 3 批（工作台组件库页）之前合入 |
| 4 | ARCH-4A–4E：把 `PlcFoundationEngine` 拆成 8 个领域适配器，8 个适配器工程收敛为参数化构建 | 与 4.4 第 3 批并行 |
| 5 | ARCH-5A/5B：测试层按源码一一对应重整，非注册夹具和控制台断言工程收编进注册套件；5C 进程级缓存与提速（部分达成）；5D 主机测试不再重编译宿主源码、Core.Protocol 命名空间、进程辅助类只编译一次、孤立测试目录 | 与 4.4 第 4 批并行 |
| 6 | ARCH-6A–6D：静态资产迁到 `content/` 并建打包映射，清除历史命名，启用 `UseArtifactsOutput`，刷新文档，跑完整候选验收 | 4.4 第 4 批合入后独占执行 |

两条线一次只跑一个主机门禁。阶段之间若有文件重叠，后开始的子批在前一批合入后再从 master 开分支，不堆叠分支。

## 后果

- 正面：源码都属于标准 SDK 工程；同一事物只有一个名称；上帝类拆为领域服务；构建输出只有一个根。之后审查、合并和新功能落位都更快。
- 负面与取舍：
  - 历时长、搬迁量大，4.4 的任务说明要在阶段合入后重新对照路径。
  - 独占窗口（阶段 1、6）期间暂停开新的功能分支。
  - 外部文档和历史提交中的源码链接会过时，以当前 master 为准。
- 后续工作：每个子批完成时更新开发计划的状态；阶段 6 结束时更新 AGENTS.md、CLAUDE.md 和规范中的路径表。
- 验证方式：
  - 每个子批都通过主机 `merge-check`，八版契约基线逐字节不变，并按 ADR 0043 记录等价映射。
  - 改动打包路径的子批另外对比交付包文件清单。
  - 拆分原生层的子批另外核对织入调用点清单。
  - 阶段 6 结束时运行 `merge-check -All` 和完整 `prepare`，包括交付包检查和旧版更新器的升级路径。

## 2026-12-12 阶段 6 完成与目录结构冻结

阶段 6 的整理已全部合入（6A、6B、6E、6C 与收尾各批，见[开发计划](../../plan/plan.md)与[进展](../../plan/progress.md)）。上文的决定不变，记录落地后的结论与登记的例外：

- `src/` 一级目录正好是 Core、Channels、Openness、Host、Workbench、Tooling 六个；`tests/` 按同样的目录对应，另有 Release、Repository、Shared、TestFixtures 四个公共目录。各项目的构建输出统一到 `artifacts/`，适配器与 worker 按版本键分开输出。
- 层级方向由源码契约 `LayerDirectionSources`（ARCH-LAYER-1）固定：Core 只能依赖不含西门子与 JSON 引用的 `Openness/Adapters.Contracts`（ARCH-6E-DEP 方案 A）；Channels 依赖 Core 与契约；Openness 依赖 Core、契约与 Channels（worker 一端的通道）；Host 依赖 Core、契约与 Channels，不依赖 Workbench；Workbench 依赖 Core、契约与 Channels；Tooling 只依赖 Core。现存 9 条越层引用逐条登记为例外，由 ARCH-LAYER-2 收口。
- 登记的例外（编号为阶段 6 主导决定，2026-12-10 按维护者 2026-12-03 常设授权作出）：D-B0 织入器按全名固定的三个类型 `TiaMcpServer.ModelContextProtocol.NativeCallDiagnostics`、`TiaMcpServer.ModelContextProtocol.InvocationJournal`、`TiaMcpServer.Diagnostics.GeneratedNativeCalls` 保留原名并由源码契约固定；D-A1、D-A2 根目录保留 `manifest/`（包根标记）与 `.claude-plugin/`（插件市场与 WriteGuard 从根目录读取）；D-C1 开发态 `runtime/` 与门禁记录目录 `bin-build/` 保留，更新程序仍输出到 `bin-build/updater`；D-E1 离线测试工程 `TiaMcp.Offline.Tests` 作为一个工程整体搬迁，暂不按领域拆分；`Strings.cs` 未拆分（4.6 候选）。
- 目录结构冻结（STRUCT-FREEZE-1，维护者 2026-12-12 决定）：此后移动目录或批量改命名空间须经维护者批准，并且只在没有待合并分支时进行。
