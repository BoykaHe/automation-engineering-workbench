# 验证

状态：现行 · 最后核对：2026-12-11，基线 `befcf0f0e`。MCP 传输部分按阶段 7 于 2026-12-13 复核。

本文规定合并检查、发布前完整检查和发布后真机验证的职责，依据 [ADR 0031](../standards/decisions/0031-release-path.md)。

## 主机前提

需要构建解码器的 `merge-check`（含 `-Quick`）、`prepare` 和 `prepare-decoder-python` 使用固定的 CPython 3.12.10 x64。将 `TIA_MCP_DECODER_PYTHON` 设为解释器的绝对路径，或用 `-Python <绝对路径>` 覆盖。未指定时依次读取兼容变量 `PYTHON`、`TIA_MCP_TEST_PYTHON`。解码器不从 PATH 选择程序，构建时核对解释器和核心文件的 SHA-256。伴随工具另用带依赖包的环境，见[发布手册](release.md)。

单独运行 `check-tools-list` 和测试脚本时沿用上述顺序。只有未提供显式配置时，普通脚本检查才从 PATH 查找解释器，并跳过 WindowsApps 执行别名。主机门禁会把选定的解释器传给子检查和测试分片。

## 合并检查

维护者于 2026-11-16 决定：新增源码行不得超过 160 字符；修改行只有在超过 160 字符，且旧行未超限或比旧行更长时才失败。同一差异块的新旧行数相等时按位置配对，否则每个新行与该块最长的删除行比较；没有删除行时按新增行处理。每次 `merge-check` 运行 `wrap-long-lines -Check -Base master`（指定 `-Base` 时复用该基准），只检查相对 merge-base 的新增、修改行，包括未跟踪源码，纯重命名不计入。对改动的文件运行 `dotnet run --project eng/release -- wrap-long-lines -Path <file>` 整理长行；生成文件和源码表格不计入门禁；行级例外只在内存中格式化后仍有超限片段，且这些片段均属于格式器报告的保留例外时豁免，命令输出列出排除范围，日志位于 `bin-build/merge-check/suites/pipeline/`。

合并门 `merge-check` 使用普通 `dotnet build` 和 `dotnet test` 构建、测试受影响的项目，再检查生成内容和仓库规则。2026-12-02 至 12-10 通过的宽范围合并门中位数 1374 秒（约 23 分钟）；2026-12-11 在 master `befcf0f0e` 上 `-All` 实测 1220 秒，其中构建 115 秒、套件阶段 972 秒（`foundation-api` 577 秒）、套件后的 `workbench-gui` 395 秒（输入分片 235 秒）。从仓库根目录运行以下命令。

```powershell
dotnet run --project eng/release -- merge-check
```

构建和测试输出位于忽略的 `artifacts/bin/<工程名>/<分支>` 与 `artifacts/obj/<工程名>/<分支>`（分支为小写配置名，多目标工程加 `_<框架>`；适配器和 PLC worker 的工程名带发布键，如 `TiaMcp.Adapter.21`）；`bin-build/` 保存检查输出、暂存和临时工程。

从选择项目起，`merge-check` 的默认总时限由实际并行度决定。并行度大于 1 时为 90 分钟，`-MaxParallelism 1` 或自动算出的并行度为 1 时为 270 分钟。显式指定的 `-TimeoutMinutes <正整数>` 在两种情况下都按原值生效。

作业连续 10 分钟没有输出时，运行器打印一行心跳，列出运行中的作业及耗时。总时限到达时，运行器报告当时的作业及耗时，并行终止本次启动的子进程树，最多再等 5 秒。届时仍在清理的 PID 会列入诊断，命令返回失败。

MSBuild 项目求值、worker 隔离和适配器验证每次调用限时 5 分钟，已有的更短时限继续生效。单次调用超时会终止该查询的进程树，作业随即失败。错误信息列出命令、工程、属性及实际耗时。

正常退出的 Windows 命令最多等待 2 分钟，以确认本次启动的后代进程已结束，再读完标准输出和错误流。命令剩余时限较短时按剩余时间等待。清理失败会报告命令名与原因。

命令按 merge-base、工作树和未跟踪文件选择普通构建与完整注册套件。`-DryRun` 显示路径选择原因，`-All` 选择全集。合并门不读取证据或结果缓存。Foundation 的共享计时历史来自主 checkout 的 `bin-build/check-timings`，只决定分片分配，未知测试回退到哈希分桶，数量仍由合并后的 TRX 判定并拒绝重复测试。其他分片调用可通过 `-TimingHistory <目录>` 指定历史，默认使用当前 worktree。Foundation 分片保留注册总数门槛和派生子集自己的门槛。只有纯 `src/Host/FoundationHost/`、`src/Core/Logic/` 命中可以按 D1 不选 GUI。

`tests/test-suites.json` 的改动若只是数量变化，计划保持窄范围：读取 merge-base 与工作树中的注册表，把两边每个条目顶层及 `platforms.<os>` 下的 `minimumPassed`、`maximumSkipped` 替换为占位值后，条目集合、顺序、键和其他值都相同，即为纯数量变化。此时只选数量变化的套件（原因 `tests/test-suites.json count (<套件>)`）和读取注册表的 `release-tool`，同一改动集中的其他路径照常按项目闭包映射；派生子集随其超集选择，数量变化的派生子集（如 `workbench-control`、`foundation`）同时选其超集，仍由超集合并后的 TRX 判定。新增或删除条目、改动过滤条件或其他字段、任一侧 JSON 无法解析时，仍按宽范围选择全集。`manifest/`、`content/reference/` 等规则六路径不在此列。

不需要构建产物的检查与还原、构建同时启动：`check-repository -NoBinaries`、`wrap-long-lines -Check`、`check-loosening`、`check-dead-tool-references`、`generate-tool-counts -Check` 及计划选中的其他生成器 `-Check`（含 `generate-real-machine-status`），最多 4 个同时运行，套件阶段不再重复运行；构建阶段抛出异常时也先等这些检查结束，再以 `build-stage` 失败停止并记录。构建阶段结束后，若这些检查之一失败，或 `restore`、`build`、`restore-table`、`build-Adapter`、`build-Worker`、PLC 夹具还原与构建、文件程序构建失败，合并门不再启动套件和套件后作业，直接列出失败作业、日志路径及日志末尾，把本轮连同失败作业名写入 `merge-check-runs.jsonl` 并返回失败。所有计划（含 `-All`）都如此，没有关闭开关；通过的合并门耗时不变。

`merge-check -Quick` 只运行上述不需构建产物的检查、构建阶段，以及构建后的 `check-analyzer-warnings`（改动文件）和计划选中的 `proxy-identity`（它自行编译输入，不需要套件构建），不运行套件、套件前后作业和测试趋势。任一失败返回非零并输出同样的作业耗时摘要；输出写在 `bin-build/merge-check-quick/`，不覆盖上一次合并门的 `bin-build/merge-check/`，也不写入 `merge-check-runs.jsonl`，因此不算合并门，`prepare` 查找合并门记录时看不到它。实现代理交回前运行一次 `dotnet run --project eng/release -- merge-check -Quick -MaxParallelism 4 -PublicApiRoot <主 checkout>\sdk`；运行前把 `TIA_MCP_DECODER_PYTHON` 设为固定解码器 CPython 3.12.10 x64 的绝对路径（与合并门要求的解码器 Python 相同，见[发布手册](release.md)），也可传 `-Python <绝对路径>`。它会还原并构建受影响项目和九版发布表，是实现代理“不做解决方案构建”规则唯一的例外；它不代替主机上的 `merge-check`。

构建完成后，适配器输入、worker 隔离与 updater 并行执行，随后单独执行原生诊断，避免其 Python 进程与 updater 的捆绑进程探测重叠。全部结束后启动套件池，Foundation 优先入池，`release-tool` 与 `tool-pipeline` 的普通分片和各自的时间敏感分片通道（通道内串行）随后入池，`workbench-gui` 的三个布局分片紧随其后入池。这两个套件与 GUI 用同一分片计划器（计时历史在主 checkout 的 `bin-build/check-timings`，无历史时 8 个普通分片），池结束后各对全部分片 TRX 做一次合并，按注册的 `minimumPassed`、`maximumSkipped` 判定，日志作业名为 `<套件>-shard-<n>`。池结束后执行独占作业，再让 GUI 输入分片与两组传输检查并行。GUI 使用四个分片进程，每个测试进程在当前窗口站中新建的独立桌面运行，子进程继承该桌面，不与用户桌面争抢键盘焦点。普通 `workbench-gui` 及其派生套件以及会显示配置窗口的 `configuration-page` 执行也使用这一启动器；日志中的 `DESKTOP` 行记录桌面路径。创建桌面失败时作业直接失败，不回退到用户桌面；成功、失败及超时均清理本次进程树后关闭桌面。合并门中 `workbench-gui` 只做一次分片计划：三个布局分片在套件池中运行，鼠标和焦点敏感的输入分片作为套件后作业独占运行（2026-12-11 起布局先于输入，顺序与此前相反；它等待套件池结束约增加 150–195 秒，2026-12-14 复核后保留：独立桌面隔离了焦点，但分片内仍有秒级计时、真实光标位置和真实鼠标状态的用例，而同一布局分片在满载套件池中的耗时约为空闲时的两倍），输入分片结束后对四个 TRX 做一次合并与门槛判定并记录一次计时；布局分片失败仍算 `workbench-gui` 失败。单独运行 `test-suites -Suite workbench-gui` 时仍先独占运行输入分片，再并行运行布局分片，敏感分片失败后仍完整运行并汇总普通分片，Foundation 等其他套件的各通道继续并发。每个进程使用独立的 TEMP、数据根和审批配置，管道名称从分片独立的设置路径派生。GUI 合并后的 TRX 保留注册总数门槛及四个派生子集自己的门槛。日志、各作业耗时和带开始、结束偏移的 `timeline.tsv` 写在 `bin-build/merge-check/`，耗时随改动范围和主机负载变化。传输检查始终使用 `full` 档，每组最多并行检查 8 个版本，各版本先完成 stdio 再进入 HTTP。GUI 和各组传输的并发上限还受合并门的 `-MaxParallelism` 限制（设为 1 时串行检查），传输脚本单独调用时默认仍为 4。

任一传输检查出现 WinError 10055 时，本轮失败并写入主 checkout 的 `bin-build/transport-parallelism-4.txt`。主 checkout 与共享计时历史使用同一个 `git rev-parse --path-format=absolute --git-common-dir` 定位结果，后续所有 worktree 的合并门将两组传输检查各限制为最多 4 个版本。该标记独立于任务 worktree 及每轮重建的日志目录。标记生效且本轮选择传输检查时，合并门输出一行提示，列出标记的完整路径及清除方式。维护者审查 socket 证据后，可删除提示中的文件以恢复 8 个版本。

`merge-check` 将本次测试指标和各成功作业的耗时与主 checkout 历史中同指标、同单位最近至多 20 条记录的中位数比较，至少有 5 条历史且本次值严格超过中位数的 2 倍时，在摘要和 `bin-build/merge-check/trend-notice.txt` 中列出 `Slower than usual` 提示、指标、当前值、中位数与比值。提示及历史缺失、坏行或读写失败均不改变退出码，异常以单行说明，提示文件首行记录提交和 UTC 时间，`prepare` 摘要会输出该文件并标明来源提交是否为当前 HEAD，旧文件的来源标为未知。

GitHub CI 保留独立检查，但不阻塞合并，也不代替本机检查。不再设置 nightly；每个发布候选前由主机手动运行 `merge-check -All`，覆盖全部 38 个注册套件及源码检查。审查时核对实际运行的项目、失败与阻塞项，而非只看命令退出或旧结果缓存。

Windows CI 的 `foundation-suites` 作业运行 `operator-host`、`updater`、`shared-session` 和 `shared-lifecycle-plc` 等套件。`shared-session` 运行整个测试项目，已覆盖 `shared-lifecycle` 的用例。`validate-bundle` 作业在同一步运行 `write-guard` 和 `plugin-launcher`。

实现代理只构建受影响的 Debug 项目并运行涉及的测试类；例如把 `<测试类全名>` 替换为实际改动的类名：

```powershell
dotnet build tests/Channels/TiaMcp.WorkerChannel.Tests/TiaMcp.WorkerChannel.Tests.csproj -c Debug
dotnet test tests/Channels/TiaMcp.WorkerChannel.Tests/TiaMcp.WorkerChannel.Tests.csproj -c Debug --no-build --filter "FullyQualifiedName~<测试类全名>"
```

主导代理在主机运行 `merge-check`、`prepare`、解决方案构建和注册套件；注册套件的正式运行使用 `test-suites -Suite <名称>`，保留注册的参数、平台差异、最低通过数和最大跳过数。适配器诊断与配置页面的检查已是注册套件 `adapter-diagnostics`、`configuration-page`，Engine harness 的断言模式与 V20/V21 原生安全自检是注册套件 `harness`，Foundation host 的领域形状模式是 `tool-pipeline` 中的行，每项检查对应 TRX 中的一个用例；其余未迁移的控制台工程使用 `dotnet run --project <工程> -c Release`，`dotnet test` 不执行其控制台断言。需要 Siemens 程序集的单工程构建传入该版 `-p:SiemensEngineeringDirectory=<绝对路径>`；不要给九版工程统一传入某一版 SDK。

## 自动审查检查

这些检查由 `eng/release` 实现；保留现有分析器棘轮，不另建基线或分析器作业。

| 检查 | 执行位置 | 选择条件 | 合并门成本 |
|---|---|---|---|
| `check-loosening -Base <ref>` | `merge-check` 中与还原、构建同时运行，失败阻塞并在构建后停止 | 所有非纯文档计划，包括 `-All` | 仅差异扫描，通常数秒 |
| `complexity-report -Base <ref> -Output <file>` | `merge-check` 的套件池，始终退出 0 | 同上；写入 `bin-build/merge-check/complexity-report.md` | 仅变更的 C# 文件，通常数秒 |
| 57 条新增轻量安全规则 | 每次编译，由现有分析器棘轮判定 | 始终启用，保留原有 5 条安全规则 | 编译成本由主机测量 |
| 38 条数据流规则 | `prepare` 构建，属性 `TiaSecurityAnalysisProfile=release` | 仅物理 `src/` 源文件，包含链接源文件 | 不增加合并门成本 |
| `check-vulnerable-packages [-Output <file>]` | 完整 `prepare` 首步、独立 CI 工作流 | `-BuildOnly` 跳过；合并门不联网 | 不增加合并门成本 |
| `check-notices` | `merge-check`（含 `-Quick`）构建之后、套件之前，失败阻塞并停止 | 宽范围计划，或 `src/` 的工程文件、[第三方组件清单](../licenses/THIRD-PARTY-NOTICES.md)、SBOM 生成器和解码器运行时改动；会同时构建宿主、九版 worker、工作台和工具 | 比较本身不到 1 秒；不联网，不需要 ZIP。手动运行时不会构建，读取的是上次 Release 构建的结果；改动后先运行 `merge-check` 重新构建 |
| `check-sbom -Version <版本>` | 手动，在 `prepare` 之后 | 从保留的暂存包重新生成 SBOM 并逐字节比较，见[发布手册](release.md#核对-sbom) | 不增加合并门成本 |

纯文档计划运行原来的三个检查和长行差异检查。复杂度报告按方法超过 60 行或估算圈复杂度超过 15、文件超过 600 行列出，新增超限项排在前面；它是 Roslyn 语法估算，包含条件编译分支和注释行，不是新门禁。不带 `-Base` 时扫描已跟踪的 C# 文件，排除 `third_party/`、`content/reference/`、`archive/`，供后续评分使用。

### 检查变更审批

`check-loosening` 对比 merge-base 与当前工作树，包含已提交、暂存、未暂存和未跟踪文件。它检查测试删除、跳过、断言删除、`#if false`、测试编译排除、套件过滤缩小、套件最低通过数和最大跳过数，以及五份棘轮基线增长。C# 测试按成员名或相同方法体跨文件匹配，正常跨项目移动和只改方法名不会报告删除；改为非源码扩展名或移到未被测试工程编译的目录则按文件删除报告。测试工程只取 tests/test-suites.json 注册的项目，范围静态读取工程文件和可解析的本地导入、默认源码目录、显式 Include/Remove/Exclude。整份测试或检查源码文件删除只产生一项报告。项目/props 文件移动不视为测试源码删除，注册套件消失仍报告。`InlineData`、`MemberData` 属性和直接 `TheoryData` 初始化行、Add 调用按断言检查；行重排不算删除。tests/、eng/scripts/ 与 content/scripts/ 中的 C# 方法体及顶层程序 `Check(...)`、`check(...)` 按断言检查，src/ 中的同名调用不按断言检查。Python 的函数体和全局语句中的 assert、require/check 调用也检查。只有顶层关系式的常量上限或下限收紧才免报；嵌套表达式内部的数字变化仍报告。对于下限型 Check，逐个比较所有直接数值参数，任意位置的数值降低或数值参数消失都报告。正向断言保留原条件并新增合取条件不误报，删除合取条件会报告；平台覆盖值按原有继承值比较，新增覆盖也不能降低门槛。数值检测只覆盖维护的明确位置：`MergeCheck.CheckResult`、`PlcReleaseChecks.BuildReleaseCountRules`、`PrepareChecks.RequirePreparedFoundationApproval` 的下限，`SuiteHang.Timeout`、`PublicationBudget.RemainingMilliseconds` 和 xUnit `Timeout` 的上限；Python 检查脚本中命名的 timeout、min/max（含 minimum/maximum）、threshold/margin/budget 参数及其命令行默认值也检查。C# 数值按成员身份及出现顺序比较，删除尾部数值也报告门槛删除；修改错误消息不再掩盖数值放宽。

除变更文件外，`check-loosening` 还读取 merge-base 与工作树两侧的完整测试源码树（注册测试工程编译的文件、tests/ 下全部 `.cs`、检查脚本和检查程序）。断言辅助：方法体含上述断言，或调用另一断言辅助（不动点）的方法和局部函数是断言辅助；调用按简单名和实参个数语法解析，依次为作用域内局部函数、同类型方法、任意测试源码中同名同参数个数的方法（不论接收者，如 `fixture.ExpectDeny`），多义匹配按辅助计；接收者是类型名（预定义类型，或作用域内没有同名变量、参数、字段、属性的名字）时，全局回退只匹配声明类型简单名与之相同的方法，因此 `Path.`、`File.`、`JsonNode.` 等静态调用不会匹配。辅助调用只在测试源码文件（tests/**、检查脚本、检查程序）中计为断言；实参含语句体 lambda 的辅助调用（如 `wpf.Run(() => { … })`）不整体计为一条断言，只比较其中的断言。局部函数或同类型方法向变量 Add、索引赋值、`=`、`+=`、`++`，且该变量出现在所在方法或类型的断言实参中，或由所在方法 `return` 且该方法在测试源码中被作为断言或辅助调用的实参调用时，也是断言辅助（`Expect` → `expected.Add` 的期望构造形状）。辅助调用的删除按 `assertion-removed` 报告，标识格式不变。`src/**/build/Test-*.cs` 是检查程序：控制台 `Check` 生效，整份删除报告 `check-file-deleted`；更新顶层退出表达式所读变量的方法或局部函数（`Record` 形状）是断言辅助；被 `foreach` 迭代且循环体调用辅助的局部集合初始化行按数据行比较（`cases` 形状）。数据提供者：`MemberData`、`ClassData` 从两侧完整树收集，提供者类型取 `MemberType = typeof(T)`、`nameof(T.M)` 的限定名或所在类，`ClassData` 取 `typeof(T)`；有命名空间的名字按后缀匹配，否则按简单类型名，全部匹配都计。提供者文件变更时比较其初始化元素、`yield return` 表达式、`ClassData` 类型内的 yield 与 `Add(...)`，以及包围提供者 yield 的 `foreach` 所迭代集合的元素，按原 `data-row` 格式在提供者文件报告。可发现性：测试特性包括测试源码中按名字传递派生自 `FactAttribute`/`TheoryAttribute` 的特性类（如 `WindowsFact`），删除、跳过、超时和配对一律适用。配对测试的类型链不再 public、类型变为 static、类型变为 abstract 或带类型参数而 HEAD 没有 public、非抽象、非泛型的测试源码类型按名字派生于它、方法不再 public 或变为泛型时报告 `test-undiscoverable`（标识 `成员:原因`），新增测试一开始即不可发现也报告。每个测试按所在位置计算外层 `#if`/`#elif`/`#else` 条件栈（规范化空白），配对测试条件栈改变或新增测试条件栈非空时报告 `test-conditional`（标识 `成员:<前栈哈希>-><后栈哈希>`），原 `test-disabled` 不变。变更文件中的配对测试按完全限定名（`命名空间.类型+嵌套类型.方法`，与 trx 的 className 加方法名一致）计算两侧 tests/test-suites.json 中选中它的套件：项目编译该文件且 `--filter` 接受该名；过滤器支持 `FullyQualifiedName` 的 `~`、`!~`、`=`、`!=`、`&`、`|` 和括号，其他属性使该套件不计入并输出警告。base 选中而 HEAD 不再选中的每个套件报告 `test-left-suite`（标识 `成员:套件`）。

整份文件删除时仍只报一项 `check-file-deleted`，但移到其他文件的测试照常比较断言，发现记在原路径。tests/ 下（bin、obj 除外）其他扩展名的文件按测试数据处理：修改或删除且非重新生成文件时报告 `fixture-changed`（标识 `<前 sha256>-><后 sha256|deleted>`，哈希前统一换行，只改换行不报告），新增不报告。测试范围的工程文件中，`Compile` 项、其所在 `ItemGroup` 或 `Import` 新增或改变 `Condition` 时报告 `test-excluded`（标识 `condition:<哈希>`），带条件的 Include 不算编译该文件；注册测试工程按导入链传递引用的 `.props`/`.targets` 也属测试范围，其中的 `Compile Remove`/`Exclude` 即使值不含 test 也报告。分析器设置降低报告 `analyzer-loosened`（标识 `文件:键:前->后`）：`.editorconfig`/`.globalconfig` 中 `dotnet_diagnostic.<id>.severity` 或 `dotnet_analyzer_diagnostic.*.severity` 降级（error > warning > suggestion > silent > none），或原为 error/warning 时被删除；工程文件中 `NoWarn`、`WarningsNotAsErrors` 新增 id，`TreatWarningsAsErrors` 由 true 关闭，`RunAnalyzers`、`EnableNETAnalyzers` 设为 false，`AnalysisLevel`、`AnalysisMode` 降低。经核验的标识符改名条目，若 merge-base 恰有一个名为 `from`、HEAD 恰有一个名为 `to` 的声明（类型、方法、属性、字段、常量、枚举成员、局部函数），二者按改名映射后去掉名字逐词比较，不同时改名照常生效，另报 `rename-declaration-changed`（标识 `<from>-><to>:<前哈希>-><后哈希>`）。判断发现是否已批准时，只计 merge-base 之后由独立审批提交新增的审批；merge-base 之前的旧审批不再覆盖以后重新出现的相同发现，`-RecordApprovals` 仍写完整审批文件。

断言守卫（`assertion-guarded`）：每条断言记录从所在方法、局部函数或顶层程序到断言的守卫签名，由外到内依次为断言位置的 `#if`/`#elif`/`#else` 条件栈、`if` 条件及所在分支、`switch` 表达式与 section 标签、switch 表达式分支模式、`?:` 条件及分支、循环种类与条件或迭代来源（就地写出的数组、集合和初始化式只记形状，不记元素）、带 `catch`（含声明和过滤器）的 `try`（只有 `finally` 不计）、匿名函数标记、路径上各块中该断言之前能跳过它的跳转（`return`、`throw`、`goto`、`yield break` 或跳出该语句的 `break`/`continue`；lambda 和局部函数内的跳转不计），每个跳转只记从该语句到跳转处的条件和跳转关键字，不记分支体和异常消息，以及直接外层是否为 `await`。断言仍按原规则逐条匹配，`assertion-removed` 不变；匹配上的断言同文本实例先按签名重新配对，签名（应用改名映射后）仍不同时报告 `assertion-guarded`；但若差异只是在断言前新增了分派分支，其余守卫原样保留，则不报告。分派分支指：跳转位于没有 else 的 `if` 的 then 分支内，条件为合取且至少一项是判别式与字面量的 `==` 或常量模式比较；或跳转位于对判别式 `switch`、`case` 标签全为字面量的段内；或断言被放进这种条件的 else 分支（else 包裹时还接受 `== typeof(<内置类型关键字>)`）。判别式只有三种，且在所在成员中从不被重新赋值：只带 `Theory`、`InlineData`、`Trait` 特性且每行 `InlineData` 在该位置都直接提供可识别字面量的测试方法参数；程序入口的 `args` 或 `args[<字面量>]`（顶层语句或静态 `Main`）；private 方法的参数，且该方法在文件中的每个调用点在该位置都直接传入字面量或上述判别式（不经变换，方法名不作他用）。局部变量、foreach 与模式变量、lambda 参数、派生值都不算。字面量按值比较（字符串取转义后的值；字符、整数、十六进制与实数同属数值域，按值比较并忽略小数位数），`true`、`false`、`null`、`Type.Member` 和其他 `typeof` 不算常量，超出 `decimal` 范围的浮点数也不作判别依据。基准文件同时记录负号与数值组成的负数。`if` 合取至少一项的值须在整个基准文件中从未出现，`switch` 同一段的所有标签值都须满足这一条件。修改已有条件、`!=`、非常量比较、常量与常量比较、`||`、已出现过的值或 else 分支中的跳转仍报告。标识 `成员:<文本哈希>:<序号>:<前签名哈希>-><后签名哈希>`，消息列出前后可读签名。

断言辅助变更（`helper-changed`）：merge-base 一侧是断言辅助的非测试方法和局部函数（局部函数按所在成员加名字配对，顶层程序记为 `<top-level>/名字`），其特性、修饰符、参数列表（含默认值）或方法体在应用改名映射后有任何词法变化即报告，标识 `<成员或成员/局部函数>:<前哈希>-><后哈希>`；提前返回、默认容差放宽、参数重排和新增 `[Conditional]` 都由此报告。未配对的辅助仍由调用点报告。

只增加的改动不报告：辅助方法的特性、修饰符和参数不变，方法体只在语句列表、switch 段或分支、数组或集合初始化式中插入了内容（对象初始化式和实参列表不接受插入），原有每条语句和元素原样按序保留时，不报告 `helper-changed`。插入的语句不能含跳转（上述分派分支除外），不能写原成员已有的名字（赋值、复合赋值、解构目标、`++`/`--`、out/ref 实参、ref 局部变量），也不能在接收者或实参中使用原成员断言读取的名字调用非断言方法（如 `results.Clear()`），由这些名字派生的新局部变量和新字段（初始值或赋值提到它们，如 `var a = results;`）同样计入；插入的 switch 段或分支只能是上述分派。期望成员的集合元素只增加了嵌套的数组或集合元素时不报告 `expectation-changed`，已有元素追加构造实参或对象初始化成员仍报告；名为 `Allow*` 的允许列表仅当同一文件中每处使用都直接比较整个集合（`Assert.Equal`、`Assert.True` 中的 `SetEquals`、`Assert.Empty(actual.Except(allowed))`）时删除元素视为收紧，名为 `Max*` 的上限仅当文件中对它的每处使用都是直接的正向上界（`Assert.True(x <= M)`、`Assert.True(M >= x)`、`Assert.InRange` 第三个位置实参）时调低数值视为收紧，删除 `Max*` 字典的键仍报告。没有选择加入状态的豁免：以本次改动新增的字段或属性为条件的守卫仍按守卫变化报告。`[Fact]` 改为 `[Theory]` 时，若某一行 `InlineData` 代入参数并折叠字面量条件后得到原方法体（或只增加内容），不报告 `test-framework-changed`。

断言类遮蔽（`assertion-shadowed`）：HEAD 完整测试源码树中 merge-base 没有的名为 `Assert`、`CollectionAssert`、`StringAssert` 或 `Check` 的类型（标识 `type:<全名>`）、同名 `using` 别名（`alias:<路径>:<指令哈希>`），以及新增、删除或修改的 `global using`（`global-using:<路径>:<指令哈希>`）都报告；别名和 global using 按全树指令多重集比较，单纯移动文件不报告。测试源码文件中 `#define`/`#undef` 行集合改变报告 `test-conditional`（标识 `file:<前哈希>-><后哈希>`）。

期望数据（`expectation-changed`）：测试源码中初始化式为字面量或对象、集合、数组、字典初始化式的字段、属性、常量、`static readonly`、局部常量和局部变量，若任一侧的断言实参（含辅助调用实参，经一跳局部变量）、辅助方法体、数据提供者或另一期望成员的初始化式在声明类型内以简单名、或在任何位置以 `类型.成员` 引用它（局部成员只看所在方法），则配对比较：集合元素被删除或修改报告 `<类型>/<成员>:<元素哈希>:<序号>`，标量值改变报告 `<类型>/<成员>:<前哈希>-><后哈希>`，局部成员前缀为 `<方法成员>/<局部名>`；新增元素、新增成员和只改注释不报告，计时值同样报告。

测试框架（`test-framework-changed`）：测试源码中按名字传递派生自 `FactAttribute`、`TheoryAttribute`、`DataAttribute`、`BeforeAfterTestAttribute`，或实现/派生自 `IXunitTestCaseDiscoverer`、`IXunitTestCase`、`XunitTestCase`、`XunitTheoryTestCase`、`*TestCaseRunner`、`*TestRunner`、`ITestFramework`、`XunitTestFramework` 的类型，词法变化报告 `<全名>:<前哈希>-><后哈希>`，删除报告 `<全名>:deleted`，新增报告 `<全名>:added`；配对测试的测试特性集合改变（如 `[Fact]` → `[WindowsPipeFact]`）报告 `<成员>:<前>-><后>`；新增或修改 `TestFramework`、`CollectionBehavior`、`XunitTestCaseDiscoverer` 特性报告 `attribute:<路径>:<哈希>`。检查程序和检查脚本中顶层 `return` 表达式（局部函数和 lambda 外）及 `Environment.Exit` 实参按词法多重集比较，改变或删除报告 `check-exit-changed`（标识 `exit:<前哈希>-><后哈希|removed>`）。

分析器覆盖：新增的 `.editorconfig`、`.globalconfig`、`Directory.Build.props/.targets`、`.props`、`.targets`、`.csproj` 按与空文档比较；新增的严重性键为 `none`/`silent`，或低于 merge-base 任一 `.editorconfig`/`.globalconfig` 中同一键时报告 `analyzer-loosened`（标识 `文件:节键:<unset>->严重性`）；`WarningsAsErrors` 删除 id（忽略 `$(…)`）、`EnforceCodeStyleInBuild` 由 true 变为 false 或未设置、`TreatWarningsAsErrors`、`WarningsAsErrors`、`EnforceCodeStyleInBuild`、`AnalysisLevel`、`AnalysisMode`、`RunAnalyzers`、`EnableNETAnalyzers` 或其 `PropertyGroup` 新增或改变 `Condition`、新增 `GlobalAnalyzerConfigFiles` 项也报告 `analyzer-loosened`；src/ 或 tests/ 下新增 `root = true` 的 `.editorconfig` 报告 `文件:root:<unset>->true`；新增的 MSBuild 文件把 `TreatWarningsAsErrors`、`EnforceCodeStyleInBuild` 设为非 true（merge-base 任一 `.props`/`.targets` 设为 true 时）或把 `AnalysisLevel` 设得低于 merge-base 任一文件的值，按继承值比较报告；新增的 `Directory.Build.props/.targets` 在上级目录已有同名文件却不导入它（`GetPathOfFileAbove` 或同名路径）时报告 `文件:parent-import:<unset>->missing`。测试范围工程文件中包住 `Import` 的 `ImportGroup` 新增或改变 `Condition` 报告 `test-excluded`（`condition:` 标识）。src/、tests/、eng/ 下 C# 文件新增 `#pragma warning disable <id>`（按语法树中的指令、按文件和 id 计数，不带 id 的整体关闭记为 `all`，标识 `<路径>:pragma:<id>:<序号>`）或新增 `[SuppressMessage]`/`[UnconditionalSuppressMessage]`（标识 `<路径>:suppress:<id>:<目标或成员哈希>`）报告 `analyzer-suppressed`，删除不报告。tests/ 下的测试数据文件移出 tests/（目标不是被扫描的源码类型）且内容改变时，按原路径报告 `fixture-changed`，标识不变；内容不变的移动不报告。每次扫描内同一文本只解析一次。

`check-loosening -Replay <from>..<to> [-Output <json>]` 只读回放历史：对范围内每个首父提交 `c` 扫描 `c^..c`（两侧都从 Git 读取），分别用上一代规则（`Generation2`，即 CHECK-LOOSE-2 的全部规则）和全部规则扫描一次，只列出仅最新一代规则产生的发现（不再输出旧规则对比 `Generation2` 的视图），并按 `<to>` 处审批文件逐键精确匹配给出 `approved: yes/no`；不写审批文件，不应用改名，除 Git 或解析失败外总以 0 退出。

实现者不能批准自己的发现。任务说明应在实现前列出计划修改的断言、阈值或用例及原因。主导审查者将当前发现逐项与该说明核对，确认没有超出已批准范围后记录；`-Reason` 必填且不得为空，应写任务说明或维护者决定的名称。它是审查引用，不代表工具能验证决定内容。示例：

```powershell
dotnet run --project eng/release -- check-loosening -Base master -RecordApprovals -Task TASK-ID -Reason "TASK-ID.md：维护者批准的断言变更" -MaintainerDate 2026-11-04
```

审批保存到 [`approved-check-changes.json`](../../eng/release/baselines/approved-check-changes.json)，格式为 `{"format":2,"tasks":[]}`；每组包含 `task`、`maintainerDate`、`reason`，以及具有精确 `path`、`kind`、`identifier` 的 `items`。用 `-ApprovalOutput <file>` 可先写到草稿。记录命令不自动批准或提交：审查生成项后，只提交审批文件，英文提交主题必须以 `Record maintainer approval` 开头。检查单独列出新增审批及来源违规。审批文件的每次修改，无论是否同时修改代码，都必须来自这种独立审批提交；未提交编辑、只有 JSON 的普通提交、混合提交均不能批准发现，删除或只改格式也报告来源违规。记录命令拒绝当前差异中不存在的新增审批项（包括手改的未提交审批和已有输出草稿中的额外项）；已提交且来源有效的历史审批仍保留。缺少 `-Reason` 时不写入文件，也没有默认批准理由。不支持格式 1、通配符或整类豁免。

纯改名可在任务记录中写可选的 `renames` 列表 `[{"from": "...", "to": "..."}]`，代替逐条记录只因改名而变化的断言。记录时加 `-Renames <JSON 数组或 JSON 文件路径>`（只能与 `-RecordApprovals` 同用）：命令把通过核验的条目写入该任务记录，只记录应用改名后仍然存在的发现；重新记录时保留已提交的 `renames`（包括只有改名没有条目的任务记录），未提交草稿中的改名只有再次用 `-Renames` 提供并通过核验才保留，否则从重写的草稿中去掉。控制台和 `-Output` JSON 的 `renameMatches` 按任务列出应用的改名和 `matched by rename` 计数。只有 merge-base..HEAD 内由独立审批提交新增的改名条目生效，merge-base 之前或其他提交加入的条目不生效。每个条目再由历史逐条核验，不通过的条目输出 `Rename rejected` 及原因，不会被静默忽略。核验规则如下：空名、`from` 等于 `to`、同一 `from` 指向不同目标的条目拒绝；在本次生效的全部任务中，多个不同 `from` 指向同一目标的条目全部拒绝，目标按核验方式比较（标识符和点分名取 `to` 的末段，路径取去掉末尾 `/` 的 `to`），因此 `Mode.Strict -> Mode.Any` 与 `Lenient -> Any` 不能同时成立；`from` 或 `to` 的任一名字段是断言接收者、断言辅助或数据属性名（`Assert`、`CollectionAssert`、`StringAssert`、`Check`/`check`、`InlineData` 等）、xUnit `Assert` 成员名（`Equal`、`StrictEqual`、`Contains`、`Subset`、`Throws`、`InRange` 等固定名单），或在 merge-base 或 HEAD 的 `.cs` 文件中作为断言接收者上调用的成员名出现（包括 `Assert` 与 `.Near(...)` 分行书写的调用）时拒绝；任何已跟踪或未跟踪的 `.cs` 文件与 HEAD 不同，或任何已跟踪 `.cs` 文件带 skip-worktree 或 assume-unchanged 标记（`git ls-files -v` 显示 `S` 或小写标记）时，全部条目拒绝，因为扫描读取工作树而核验读取 HEAD。判断名字是否为标识符时按解析后的值比较，用 Unicode 转义书写的标识符（如 `\u0053trict`）也计入。标识符或点分名条目要求 `from` 的末段在 merge-base 的某个 `.cs` 文件中是标识符、在 HEAD 的所有 `.cs` 文件中都不是标识符，且 `to` 的末段在 merge-base 的所有 `.cs` 文件中都不是标识符、在 HEAD 是标识符。路径条目（含 `/`）要求 merge-base 有 `from` 前缀下的路径而 HEAD 没有、merge-base 没有 `to` 前缀下的路径，且 `git diff -M --name-status <merge-base> HEAD` 至少有一项从 `from` 下改名到 `to` 下。也就是说，新名字必须是这段历史中新出现的名字；改名到已经存在的名字（例如删除 `Mode.Strict` 后把断言改为已有的 `Mode.Lenient`）不能通过。这些规则只证明旧名消失、新名新增，不判断改名是否改变了语义，审查者仍须核对改名列表本身。应用时长条目优先、每处只替换一次：标识符条目替换同名标识符，点分名条目替换点分名中连续的同名段，字符串字面量中只应用路径和点分名条目，且须在开头、结尾、`/`、`\`、`.`、`"` 或空白处分界。改名后与新断言逐词相同才算同一断言；测试方法改名后方法体逐词相同按同一测试配对，数据行同理。改名之外还改了运算符、数值或其他词的断言仍报告；文件删除、跳过、`#if false`、超时及其他类别不受改名影响。

### 安全规则和漏洞扫描

默认分析器配置为 `merge`；`release` 增加数据流规则，跨过程方法与 lambda 调用链均限制为 1。配置及当前 profile 参与增量编译输入，分析器收据记录 profile；旧四字段收据按 `merge` 处理。仅发布配置发出的警告在合并配置中休眠，不报缺失或 STALE；发布构建仍拒绝新增警告。

分析器基线仍只减不增。首次启用一组新规则时，维护者可使用 `check-analyzer-warnings -InitializeRules <逗号分隔规则> -ReviewData <审查文件> -Base <ref>`，并传入对应的 `-DiagnosticsDirectory`；命令拒绝基线已有的规则、原来已启用的规则、曾初始化的规则及未审查的新增项。初始化成功后在同一基线文件的 `initializedRules` 中记录规则；零行规则也记录，后续缩减基线保留该历史，删除初始化记录会触发审查。发布专属规则只接受包含物理 src 的 release 报告，不能用 merge 报告初始化；每条审查行都要求对应源文件的匹配 profile。`-UpdateBaseline -Complete`、`-Initialize` 和禁止 `-AllowGrowth` 的原有语义保留。本次不自动记录新警告。

工程改变编译符号或首次运行分析器后，已审查条目记录的编译上下文会过时。用 `check-analyzer-warnings -RecaptureContexts <仓库相对工程路径>`（可重复）配合本轮 `-DiagnosticsDirectory`，只按本轮报告重写所列工程的 `contexts`：每个条目中这些工程的旧上下文换成本轮对该指纹观察到的上下文，其他工程的上下文逐字保留；条目数、规则、路径、成员、锚点、消息、指纹和审查理由都不变（`-Remap` 改路径和名字，`-Initialize`/`-InitializeRules` 记录新条目，三者互斥）。所列工程在本轮没有报告、只构建了一部分（按目标框架计，本轮构建的不同上下文少于基线为该工程记录的上下文，例如缺一个发布键或一个框架）、所列工程中有未审查的警告、或条目会失去全部上下文时拒绝并不写基线；确已退役的上下文用 `-DropContext <基线中的完整上下文>` 逐条点名后不再计入，点名的上下文必须是基线为所列工程记录过的。已不存在且本轮未构建的工程用 `-DropDeadContexts <工程路径>` 显式删除其上下文并逐条报告；仍存在或本轮已构建的工程不能按失效删除。命令输出每个改动条目的 `RECAPTURE`/`DEAD` 行和汇总；重复运行结果不变。

维护者批准定点移除 STALE 时，可在 `-UpdateBaseline -Complete` 后重复指定 `-UpdatePath <仓库相对源码路径>`。所选源码必须有完整编译上下文，未选路径的条目原样保留；全部已收集报告中的 NEW 仍会阻止更新。`-UpdatePath` 只用于基线维护，不能用于 `-Check`；无此选项时仍要求全仓基线覆盖。如果所选路径已写回，但其余路径仍有可确认的 STALE，命令会列出这些行并以 1 退出。合并门在受影响的项目构建后读取本轮编译回执，只把实际编译的变更源码作为 `-CheckPath` 传入；对这些路径要求相应的基线编译上下文。所有已收集的警告继续参与比较。

漏洞扫描运行当前解决方案的 `dotnet list ... package --vulnerable --include-transitive --format json --output-version 1 --source https://api.nuget.org/v3/index.json`，清除继承的离线恢复配置，要求返回源包含该 URL。项目只有 `path`、没有 `frameworks` 是有效的干净结果。未批准的 High/Critical 退出 1；Low/Moderate 只报告。网络、恢复、超时或无效报告写 `not run: <首条错误>` 并退出 2，不能报告为通过；缓存可返回有效咨询数据，不强制证明实时联网。单次上限 300 秒。

### 重新生成内容的审查提示

`tia-feature-expectations.json`、契约 baseline 和 golden 数据可能由正式工具有意重建。这些文件的每项差异在控制台及 JSON 的 `regeneratedFiles` 中列为 `regenerated: review the diff`，不作为 `check-loosening` 的阻塞发现，也不写入检查变更审批。使用对应正式生成或捕获工具后，仍须逐项审查差异并通过原有生成器、契约与功能检查。

### 已知限制

这是语法检查，不能证明所有改写保持或削弱了检查，也不能判定重新生成的基线或 golden 内容是否正确、是否确实来自正式工具；重新生成提示不能替代审查。仍有以下边界，独立 AI 审查必须核对：

- 自定义测试属性、别名和反射注册；除列明的 Assert、Check 等形式外的自定义断言包装；动态 MemberData、循环生成或跨方法构造的 TheoryData 无法展开为真实用例集合。
- 测试源范围只读取可直接解析的本地 XML 导入及路径；条件 MSBuild、无法展开的属性、SDK/包内导入和生成源码可能使推断与真实编译不同。它不替代真实构建及发现测试。
- 数值比较只识别支持的字面量形式：C# 的已列成员按数字出现顺序对应，签名、数字数量或顺序同时改写仍需人工核对。Python 的 if 分支阈值仍不作语义判定，只检查命名上限/下限、timeout/growth/default 及断言表达式；普通常量别名、任意控制流中的阈值和间接计算不作语义推导；Python 限制名称改写、删除或重排后无法保证对应到原参数。更严格判断只支持数字在比较右侧的简单关系式，复杂逻辑可能报告需审查。
- Python 使用文本扫描覆盖函数和全局语句，不执行代码；跨文件或嵌套同名函数、名称碰撞、字符串中的类似语法仍需复核。
- Git 识别出的限额源文件重命名同时按旧路径和新路径检查。未注册 gate 项目内部移动检查文件仍可能报告删除，交主导审查者判断。
- 非测试文件删除、拆分文件，以及从 `MergeCheck.cs` 或 `PrepareChecks.cs` 计划中删掉作业不保证检出。初始化 profile 核对不证明全仓源码都已构建，主导审查者仍须提供完整构建报告。

`PlcWorker` 不在解决方案中，缺少发布键时不能直接恢复；其依赖通过 `Logic` 和 `Offline.Tests` 扫描。合并门不联网，CI 在每次推送 master、每周及手动触发时扫描，但不阻塞合并；完整 `prepare` 的新扫描负责发布阻塞。规则编译开销由主机测量，不增加计时门槛。

## 质量评分

主导代理可在 `prepare` 前或收到真机结果后按需运行：

```powershell
dotnet run --project eng/release -- scorecard
dotnet run --project eng/release -- scorecard -Base v4.0.0-beta.2 -Output bin-build/scorecard-review -ReviewedSample 4
```

该命令只读源码和已有结果，不启动测量作业，不进入 `merge-check` 或 `prepare`，不阻塞合并或发布。除选项错误返回 64 外返回 0；输出失败会打印原因。可用 `-PublicApiRoot <目录>` 指定本地九版 SDK，`-Previous <scorecard.json>` 指定比较报告，`-Seed <文本>` 指定抽样种子。分档是待批准的建议，见 [ScorecardBands.cs](../../eng/release/Scorecard/ScorecardBands.cs)。报告不设总分；每个维度采用其已测指标最低分，有缺失项则标为 `partial`。

默认输出为主检出的 `bin-build/scorecard/<yyyyMMdd-HHmmss>-<sha>/`，包括 `scorecard.md`、`scorecard.json` 和 `sample.txt`；两个报告均记录耗时，默认比较该目录下最近的已有报告。主检出通过 Git 的公共目录定位，失败时使用当前根目录。`sample.txt` 从基准（默认最近的 `v*` 标签）到 HEAD 变动的 `src/**/*.cs` 按 SHA-256 确定十个文件，默认种子为发布标签；独立 AI 审查者按名字清楚、注释解释原因、方法单一职责和周边一致性评分，再以 `-ReviewedSample` 填入平均分。命令本身不调用 AI。

`merge-check` 完成时向主检出的 `bin-build/scorecard/merge-check-runs.jsonl` 追加 UTC、提交、分支、范围、耗时、失败作业和输出目录；写入失败仅打印一行，不改变退出码。评分读取其中最新且仍存在的输出目录，缺失时尝试当前检出的 `bin-build/merge-check/`。删除 worktree 后其中的 TRX 不再可读，应记为 `not measured`。这些文件全部忽略入库。

真机记录位置和格式见[真机测试](real-machine-testing.md#评分使用的运行记录)。没有来源或不可读为 `not measured`，其他版本有有效记录而当前版本没有为 `no evidence`。主检出 `bin-build/vm-acceptance/4.0/` 的旧开发版记录仅展示行数、涉及工具数和日期范围，标为 `stale`；不提高评分。官方 API 覆盖率来自 SDK 文档成员与适配器织入清单的交集，不证明工具可达或实机可用，反射调用和通用样板 API 不计入，100% 不是目标。性能仅报告合成传输夹具的中位耗时变化，不评分。

命名诊断读取当前运行的 SARIF；运行不是宽范围代码检查或缺少范围记录时，指标及可读性维度标为 `partial`，不把只重建一个项目当作完整测量。验证耗时的窄范围、宽范围中位数均排除纯文档运行。抽样排除已删除文件；文档日期盘点包含 `docs/README.md`。死引用检查失败时，该项分数为 0。

## MCP 传输回归

按 [ADR 0058](../standards/decisions/0058-mcp-sdk-2-4-and-protocol-2026-07-28.md) 核对九版宿主。只用离线夹具，检查以 [注册套件](../../tests/test-suites.json) 和主机门禁为准。

- [传输检查](../../eng/scripts/checks/Test-FoundationTransport.py) 和 [stdio 分帧检查](../../eng/scripts/checks/Test-StdioFraming.py) 分别覆盖旧握手与 2026-07-28。旧握手保留 2024-11-05、2025-03-26、2025-06-18 和 2025-11-25。现代 stdio 用独立进程，HTTP 验证拒绝现代发现请求及合法会话的 worker 隔离。
- [宿主传输测试](../../tests/Host/TiaMcp.FoundationHost.Tests/Transport) 验证握手被拒后的会话复用、真实 HTTP 断流、未知写入和未读结果的重放保护、中继请求头与取消、Operator 管道握手和通知。
- [线格式基线](../../tests/Host/TiaMcp.FoundationHost.Tests/Fixtures/WireGolden/README.md) 应在未设置 `TIA_MCP_UPDATE_GOLDEN` 时验证。只有获准改变的交互才用正式捕获流程重抓。逐项审查后清除捕获变量再复跑。

## 发布前交付包检查

交付包入口是 `prepare`，步骤见[发布流程](release.md)，2026-11-04 实测约 6 分钟。它构建九版交付物、生成 ZIP，在隔离目录测试提取包，并对 checkout 的运行文件与 ZIP 做字节核对。它不构建或运行注册套件。任一交付检查失败都不得写入可发布候选；每项作业运行到底并汇总结果，不因先前失败漏掉后续作业。

### 注册套件与数量门槛

套件名称、项目、过滤条件、构建属性及数量门槛的权威来源是 [`tests/test-suites.json`](../../tests/test-suites.json)。`merge-check -All` 读取全部条目，Foundation 使用现有分片执行器；所有结果要求零失败、通过数达到 `minimumPassed`、跳过数不超过 `maximumSkipped`。平台例外只采用注册表已声明的值，不临时放宽。

下表直接摘录核对的 master 注册表，共 40 个套件。经批准的测试精简会更新注册表，本表不授权删减或调整门槛。

| 套件 | 最低通过数 | 最大跳过数（Windows） |
|---|---:|---:|
| `operator-host` | 69 | 0 |
| `generation-planning` | 260 | 0 |
| `generation-model` | 329 | 0 |
| `release-tool` | 1,033 | 0 |
| `offline` | 5,162 | 0 |
| `version-policy` | 10 | 0 |
| `write-guard` | 8 | 0 |
| `crash-evidence` | 7 | 0 |
| `updater` | 49 | 0 |
| `foundation` | 27,949 | 1 |
| `foundation-api` | 28,985 | 1 |
| `software-read` | 258 | 0 |
| `special-export-shape` | 12 | 0 |
| `device-add` | 116 | 0 |
| `hardware-catalog` | 57 | 0 |
| `diagnostic-membership` | 10 | 0 |
| `prompt-registration` | 195 | 0 |
| `adapter-contracts` | 1,903 | 0 |
| `adapter-diagnostics` | 166 | 0 |
| `harness` | 7,423 | 0 |
| `worker-channel` | 275 | 0 |
| `tool-pipeline` | 1,897 | 0 |
| `shared-session` | 6 | 0 |
| `shared-pipeline` | 6 | 0 |
| `worker-robustness` | 570 | 0 |
| `shared-lifecycle` | 6 | 0 |
| `source-contracts` | 630 | 0 |
| `workbench-control-protocol` | 114 | 0 |
| `workbench-control` | 182 | 0 |
| `workbench-control-host` | 98 | 0 |
| `mcp-panel` | 50 | 0 |
| `workbench-vci-prefill` | 63 | 0 |
| `plugin-launcher` | 34 | 0 |
| `plc-exchange-worker-v20` | 128 | 0 |
| `plc-exchange-worker-v21` | 128 | 0 |
| `shared-lifecycle-plc` | 46 | 0 |
| `worker-progress-foundation` | 3 | 0 |
| `workbench-core` | 557 | 0 |
| `workbench-gui` | 2,917 | 4 |
| `configuration-page` | 252 | 0 |

### 保留检查的执行位置

| 范围 | 检查与判定 |
|---|---|
| 提取的交付包 | `Test-ReleaseSmoke.py`、`Test-RelocatedBundle.py`：环境初始化、写入拒绝、更新器、启动器、搬迁及只读安装行为 |
| 捆绑运行时 | 宿主与工作台确实加载随包 .NET；不借用开发机器上的运行时证明交付完整 |
| 写入保护 | 随包 `TiaMcp.WriteGuard.exe` 拒绝未知 V4 工具，读工具通过；默认审批对九个版本均在派发前拒绝无工作台的写请求 |
| 原生边界 | 九版适配器的 weaver 校验；`native-mcp-session-self-test` 至少 8 项，`nativelifecycle-self-test` 至少 1 项（必须大于 0），保留现有判定 |
| 合并门：适配器输入与 worker 隔离 | `src/Openness/Adapters/build/Test-AdapterInputs.cs`、`Test-WorkerIsolation.cs`：核对九版输入选择与 worker 隔离，必须产生通过的结果记录 |
| 合并门：外部源代理身份 | `eng/scripts/checks/Test-FoundationProxyIdentity.cs`（`proxy-identity`）：把外部源导入规划与删除的生产源码连同按 `WorkerOperations` 注册表取得的门面类编进托管替身，21 项身份检查全部通过，不加载 Siemens 程序集；其输入（`FoundationProxyIdentity.Inputs`）变更或宽范围计划时选择 |
| 合并门：原生诊断夹具 | `Test-NativeDiagnostics.py --fixture <诊断测试程序>`：行为检查至少 36 项、拒绝检查至少 5 项，`nativeTiaExecuted` 必须为 false |
| 合并门：V20/V21 worker | `usage`（`check_usage`）和 `campaign-inputs`；构建 ApiCompileChecks，并在九版构建之后运行 `harness` 套件（net48 harness 的 `engineering-api-only`、`hardware-contracts-only`、`usage-contracts-only`、`child-stdin-only`、`hmi-traversal-only` 以九版 worker 和本树 Foundation host 构建运行，每条 `PASS` 一行，`COMPLETE` 数须等于行数；V20、V21 原生安全自检各 25 条标注行，替代原 `native-safety` 作业）和 `adapter-diagnostics` 套件（诊断运行时与九版 worker、适配器 PE 引用，Siemens 模块及其版本、公钥标记以 `eng/msbuild/TiaReleases.props` 为准）。Worker、适配器、工具目录或相应检查变更以及宽范围计划时选择；harness、Native.Tests 或 `DomainShapeProgram.cs` 变更另选 `harness` |
| 合并门：传输与行为 | `foundation-transport`、`foundation-transport-plc` 在套件之后运行，使用源码宿主、独立数据目录和 V20/V21 SDK worker 夹具。FoundationHost、ToolPipeline、WorkerChannel、PlcWorker、Shared、传输脚本或夹具变更，以及宽范围计划时选择；HTTP 使用本机回环合成服务 |
| 合并门：工作台配置与生态 | `configuration-page` 注册套件（含原 `--bundle-tests-only` 的捆绑配置检查）按注册表门槛判定，不低于原控制台下限 157 项；`Test-V21Ecosystem.py --self-test` 保留解码器、PDF 及伴随 PLC Tools 依赖 |
| 契约与交付字节 | 九版 `Snapshot-ToolContracts.py` 实际捕获后比较工具定义；核对测试过的 `runtime/` 与 ZIP 中的文件一致，包括随包更新器 |
| 暂存布局 | 交付规则、必需文件、包资源、测试策略程序集拒绝、Openness 用户组运行时及程序集依赖闭包 |
| 分析器 | 使用本次构建及对应 profile 的报告运行现有棘轮；`prepare` 使用 `release`，不接受新增警告或过期报告 |

仓库 lint 和检查工具自身的测试属于合并门，不重复加入交付包检查。审批和契约所需的 harness 与 V20/V21 SDK worker 夹具仍由 `prepare` 构建；`runtime/verification` 的冻结 weaver 仍用于九版包内适配器检查。以上保留项没有因迁移而获准降低通过数、增加跳过数或过滤失败。

## 已批准移除的检查机制

维护者在 2026-11-03 批准以下移除，工具清理已由 NEW-REL-3 执行。

- 延迟、耗时及性能增长门槛。HANG-GUARD 已将批准清单中的短时限改为 120 秒防挂起保护，故意触发超时的预算、功能断言和数量门槛继续保留。测试耗时以 `TREND` 和 JSONL 记录，`merge-check` 汇总到 `bin-build/merge-check/trend.jsonl`，并带 UTC 时间和 HEAD 追加到主 checkout 的 `bin-build/trend.jsonl`，不按性能值判定通过或失败。
- HTTP 稳定性压测（包括 c8/c16 和重复轮次）。普通 HTTP 功能、传输、审批及故障恢复检查保留。
- 独占静默阶段及围绕它的 CPU/内存调度。
- 套件普通输出与隔离输出的 `suite-output-parity` 比较。
- 各版本的逐工具响应捕获、响应基线及 `response-verify`。工具定义契约快照和功能测试保留，不能把删除响应捕获解释成允许改变 MCP 契约。
- nightly、旧证据采纳、构建收据和哈希链比较。准备阶段仍验证源码未漂移、包摘要和测试字节一致。

维护者在 2026-11-04 批准移除 `host-behavior-parity` 作业及其最低通过数门槛。该作业重复运行已退役引擎路径的比较；`BehaviorParityTests` 仍由 `foundation-api` 套件执行，使用保留的夹具与 Foundation 路径，不运行已退役的引擎程序。

维护者在 2026-11-04 通过 PREP-SLIM 批准删除 `PlcReleaseJobs` 中的 PLC 模拟作业及专用 harness 模式、覆盖率、资源、生态和重复 PLC 契约捕获；这些作业不迁到合并门。九版包内契约捕获、审批、注册套件及数量门槛保留，真实行为在发布后验证。

主机测试精简仅限维护者批准的重复准入用例：版本重复的准入类用最旧与最新版本覆盖；审批、写安全、worker 故障恢复及协议测试保留完整覆盖。`StagedGeneration` 属于写安全，不能按普通准入用例裁减。迁移引擎测试时先保留仍有产品意义的安全与回滚测试。

## 生成内容、源码与文档检查

工具示例只在 `content/reference/tool-examples` 维护。示例变更后，从仓库根目录依次生成，再构建与检查九版检索及功能：

```powershell
dotnet run --project eng/release -- generate-catalogs
dotnet run --project eng/release -- generate-tool-usage
dotnet run --project eng/release -- generate-tool-counts
```

各生成器的 `-Check` 逐字节检查。迁移表使用 `generate-release-migration`。工具定义有意改变时，用正式捕获命令生成新契约并逐项审查差异；不手改哈希。规划 golden 需要更新时先运行上述两个生成器，设置 `TIA_MCP_UPDATE_GOLDEN=1`，直接运行 `dotnet test tests/Core/TiaMcp.Generation.Planning.Tests -c Debug --filter FullyQualifiedName~Golden`。每个重生成用例写完计划和 SCL 后都会报错，提示 golden 已重生成。审查 [Golden 目录](../../tests/Core/TiaMcp.Generation.Planning.Tests/Golden)的字节差异，清除变量，再运行 `test-suites -Suite generation-planning` 验证。设置该变量期间，`test-suites`、`merge-check` 和 `prepare` 均会拒绝启动。

### 工具契约兼容检查

九个发布键分别通过 `Snapshot-ToolContracts.py capture --exe` 从对应宿主捕获工具定义，再用 `compare --baseline manifest/contracts/v4/baseline --current <捕获目录>` 检查。基线守护九版工具名称、输入与输出 schema、注解、描述哈希（完整描述与工具列表中的描述各一个）、行为能力及九版 lite 名单；格式 2 在每个文件的 `schemas` 表中保存输出 schema，由工具的 `outputSchemaSha256` 引用，加载时还原完整输出 schema，捕获文件与基线仍逐字节比较。删除工具或参数、新增必填参数以及类型、枚举、默认值变化均须审查，不能只运行离线 `verify` 代替实际捕获。逐工具响应基线的移除范围见上文；契约快照继续保留。

### 原生调用点比较

拆分适配器类时用 `compare-native-coverage -Base <dll|json> -Head <dll|json> -Map <json> [-Report <json>]` 证明九版织入的原生调用点不变：按（规范化调用方、目标成员、类别、操作码）多重集比较，织入器哈希或清单格式版本不同即失败。映射可以是调用方移动条目数组 `[{"from", "to", "methods"}]`，也可以是对象 `{"types": [{"from", "to"}], "callers": [...]}`。`types` 写类型改名（嵌套类型改为顶层、私有嵌套类型随文件移到另一个类），拼写与清单一致，例如 ``{"from": "TiaMcp.Adapters.PlcFoundationEngine/Located`1", "to": "TiaMcp.Adapters.Located`1"}``；比较前先在基线一侧的调用方、返回类型、参数、目标成员和泛型参数中按完整类型名替换，数组、指针和引用后缀一并替换，嵌套在该类型中的类型随之改名，再应用 `callers`。每个 `from` 必须以完整类型名本身出现在基线清单、每个 `to` 必须以完整类型名本身出现在目标清单，只作为嵌套类型的外层名出现不算；两项改名使用同一个 `to` 时按用法错误拒绝；改名不得使两个不同的基线键合并，否则失败并写明原因；报告的 `typeRenames` 列出每项改名及其改动的基线键数。不含 `types` 的映射行为与报告不变。不手改清单 JSON 代替类型改名。

### 注释与 MCP 中文门禁

`check-ratchet -Kind comments`、`check-ratchet -Kind mcp-text` 和 `check-ratchet -Kind swallowed` 保留源码文本及异常处理棘轮。它们与 `check-script-tool-calls`、`check-dead-tool-references`、`check-bundle-layout` 一起检查仓库约束；不得手动放宽基线或忽略失败。

文档变更检查每个改动文件的链接、锚点、路径、命令参数与工具适用版本。新增、移动或删除文件还须执行：

```powershell
dotnet run --project eng/release -- check-repository -NoBinaries
```

仓库静态检查保留交付布局、工具调用、适配器边界、吞异常说明、注释与 MCP 文本、版本与生成内容漂移检查。分析器报告和完整程序集校验按受影响范围执行。静态包检查不等于二进制包已通过测试。

## 发布后验证真实行为

发布后工作流只验证 ZIP 与 sidecar 的 SHA-256。真实 TIA 行为由发布后的 VM 回归和测试者验证，使用[真机测试手册](real-machine-testing.md)及[预发布真机验证清单](../guides/beta-tester-checklist.md)，结果先记[开发进度的“真机结果”](../plan/progress.md#真机结果)，复核后写入真机台账。

检查实际对象、文件、读回、编译和保存结果；部分完成或结果未知时先检查项目现状，不能重放写入。离线套件通过、工具枚举和公开下载均不证明 Siemens API 的真实语义正确。连接 TIA、PLC 或 VM 需要独立授权，本机合成服务不扩大该授权。
