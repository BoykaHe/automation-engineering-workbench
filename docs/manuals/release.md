# 准备和发布版本

状态：现行 · 最后核对：2026-12-14

本文说明维护者如何提前构建、检查和上传候选，再在维护者确认后公开。4.0 正式版须满足任务合并、检查通过、无未决 blocker、已生成 rc 和维护者确认等放行条件。见 [ADR 0023](../standards/decisions/0023-release-4-0-final-criteria.md) 和 [ADR 0031](../standards/decisions/0031-release-path.md)。

每个发布候选前，先在主机手动运行 `dotnet run --project eng/release -- merge-check -All`，完成全部 38 个注册套件和源码检查；数量门槛保持不变。发布分为两个阶段：`prepare` 完成所有耗时工作；`publish-prepared` 使用已上传的候选，在 300 秒内核对、推送提交、打标签并公开。发布阶段不构建、不测试、不打包。

在待发布的干净提交上运行完整门禁。主检出的 `bin-build/scorecard/merge-check-runs.jsonl` 记录提交、Git 树和完成时间。生成候选时，`prepare` 在清理或构建前核对该提交和树最近一次完整运行的结果，写候选时再次核对 HEAD。缺少记录、旧记录没有树哈希、完整运行失败，或匹配记录之后有无法解析的记录时，在该提交上重新运行 `merge-check -All`。若设置了 `TIA_MCP_UPDATE_GOLDEN`，先清除该环境变量，再运行 `merge-check`、`test-suites` 或 `prepare`。

[开发规范](../standards/development.md) 第 5.9 节原文：“注册套件与源码检查的发布证据是与候选提交和 Git 树完全匹配的 `merge-check -All` 通过记录。”交付 ZIP 的证据来自本次 `prepare` 的包检查与摘要（见 [ADR 0031](../standards/decisions/0031-release-path.md)）。

实施状态：master 已含 NEW-REL-A 的构建打包、NEW-REL-B 的完整检查与候选、NEW-REL-C 的上传和公开命令。`prepare -BuildOnly` 只得到 ZIP，不能视为可发布候选，也不能手工补候选记录。

## 双语发布说明

在 `docs/releases/v<版本>.md` 中先写 `## 中文`，再写 `## English`。两节使用同一份改动、兼容性和验收事实。预发布的每节在清单位置各保留一对 `<!-- generated:not-verified:begin -->` 与 `<!-- generated:not-verified:end -->` 标记。运行 `generate-prerelease-notes -Version <版本>` 会按相同编号更新两节的验收事项。合并门在台账、API 清单或译文变更时运行 `generate-prerelease-notes -Check -TranslationsOnly`，直接从当前来源核对两种语言的覆盖。台账或 API 清单的条目改变时，同步维护[清单译文](../../eng/release/prerelease-translations.json)。上传草稿时，发布工具在每节末尾添加同一交付包、提交和摘要。若已有草稿仍为单语，先用 `upload-draft` 刷新；`publish-prepared` 在推送及创建标签前检查草稿的双语章节。已有发布记录或标签的说明保持冻结。每节的第一段以固定状态行开头：`## 中文` 下为 `**YYYY-MM-DD 发布。**`，`## English` 下为 `**Released YYYY-MM-DD.**`，两处日期相同且有效，并与该版本 CHANGELOG 标题的日期一致（包名也用这个日期）。`prepare`、`upload-draft` 和 `publish-prepared`（含已上传的草稿正文）拒绝缺少、格式不符或日期不一致的状态行，拒绝全文任何位置的“本地候选”、`local candidate`、`local release candidate`，以及第一段中的“尚未发布”、`not yet released`、`not released yet`，强调和代码标记不影响判断。`prepare` 对该版本 CHANGELOG 小节和文档索引中的当前版本一行检查同样的词；`-BuildOnly` 不做这些检查。`docs/releases/` 随包交付，且公开时 HEAD 必须等于候选提交，因此准备后改日期需要重新准备：准备前先写好计划公开的日期。

## 准备环境

完整准备和公开从 Windows 上的 `master` 或下述补丁分支检出根目录运行；`prepare -BuildOnly` 可在任意分支的干净 worktree 中运行。准备前核对：

- 工作树干净；完整准备时，所有待发布改动已经过审查并提交到待发布分支；跟踪文件的实际字节符合 `.gitattributes`。仅 `git status` 干净不足以证明行尾正确。
- `eng/msbuild/Version.props`、`.claude-plugin/plugin.json`、`.claude-plugin/marketplace.json` 和 `CHANGELOG.md` 最新版本条目一致；日期为有效 ISO 日期；`docs/releases/v<版本>.md` 含中英文两节。预发布还须核对生成的未验收清单。
- .NET SDK 与依赖缓存可用；九版 Siemens PublicAPI 在 `sdk/`，或由 `-PublicApiRoot` 指向其父目录。可用 `-NuGetConfig` 指定已有的离线配置。
- 解码器使用固定 CPython，必要时由 `-Python` 或 `TIA_MCP_DECODER_PYTHON` 指定；PLC Tools 伴随 Python 的依赖导入检查通过。伴随解释器按 `-CompanionPython`、`TIA_MCP_PLC_TOOLS_PYTHON`、已有的 `TiaMcp_Output/ecosystem-python/Scripts/python.exe` 解析。
- 本机已有校验过的随包 .NET 压缩包缓存 `bin-build/cache/dotnet-10.0.16/`；SDK、缓存、密钥和私人项目均不随包分发。
- GitHub 凭据能上传草稿、推送待发布分支和创建标签。上传和公开按 `-Token`、`GITHUB_TOKEN`、Git Credential Manager 的顺序取令牌；不要把令牌写进文档或命令历史。
- 仓库为 `asckye/automation-engineering-workbench`。旧名（`asckye/` 下以产品旧名 TIA Portal Openness MCP 命名、单词以下划线连接的仓库名）永不再用于新仓库、复刻或改名，3.3 和 beta 更新器经 GitHub 的重定向读取发布（[ADR 0039](../standards/decisions/0039-repository-rename-never-reuse-old-name.md)）。

准备会重建当前检出的 `runtime/`（保留其中的 `README.md`）和 `bin-build/prepared/<版本>/`，并清理 `artifacts/`（`artifacts/bin`、`artifacts/obj` 下 `src`、`tests`、`third_party` 和织入器的全部工程输出，以及 `artifacts/` 下的其他内容），避免旧依赖进入交付包；`eng/` 下除织入器外的工程（含运行中的 `eng/release`）不清理。`prepare` 拒绝重定向的 `ArtifactsPath`（环境变量或 `-p:ArtifactsPath=`）。`TEMP`、`TMP`、`TMPDIR` 和 `DOTNET_CLI_HOME` 使用仓库外的短 `tmr-<8位标识>` 目录，运行结束后删除；占用中的文件导致清理失败时保留目录并打印警告。重跑前保留仍需审查的旧日志；不要让运行中的程序占用这些输出。命令会验证跟踪文件未被改写，生成的包清单只写入暂存目录。

## 提前准备候选

以下以 `4.0.1` 为例。版本号必须与准备好的源文件一致；命令不会替维护者改版本或提交文件。

```powershell
dotnet run --project eng/release -- prepare -Version 4.0.1
```

完整准备核对完整门禁记录后运行依赖漏洞扫描，再按顺序完成构建、暂存校验、ZIP、摘要和 SBOM 生成，再对提取的 ZIP 运行交付检查，然后写候选记录并上传私有草稿，2026-11-04 实测约 6 分钟（未计入漏洞扫描）。注册套件、传输、配置页、原生安全、工具用法与活动输入检查由 `merge-check` 执行，范围及最低通过数、最大跳过数见[验证](validation.md)。只有全部通过、工作树仍干净且测试用运行文件与 ZIP 一致时才写入 `candidate.json`；各检查运行到底后统一报告失败。各阶段和检查输出耗时，供后续优化使用。`BehaviorParityTests` 在 `merge-check` 中随 `foundation-api` 执行；不再单独构建或运行 `host-behavior-parity` 作业。

扫描先于任何清理或构建，报告保存在 `bin-build/prepared/<版本>/logs/vulnerable-packages.json`。未批准的 High/Critical 阻止准备；网络或恢复失败、空源、无效报告显示 `not run`，停止并提示恢复网络后重跑，通常约 20 秒内失败，超时上限为 300 秒。离线 `-NuGetConfig` 只用于后续构建；扫描显式使用 nuget.org。`-NoDraftUpload` 也需要完成扫描；`-BuildOnly` 不生成候选，因而跳过扫描。报告记录扫描时间和来源；候选的 `vulnerabilityScan` 保存时间、来源、结果和各级公告数（同一包版本的同一公告只计一次），`upload-draft` 把它与 SBOM 的文件名和摘要写入草稿说明中、英文两节的 `generated:release-evidence` 块，并链接[阻断规则](validation.md#安全规则和漏洞扫描)。`merge-check`、`upload-draft`、`publish-prepared` 不扫描，公开阶段的 300 秒预算保持不变；不要求 GitHub CI 扫描收据。

| 选项 | 用途与边界 |
|---|---|
| `-TimeoutMinutes <正整数>` | 从提取 ZIP 到交付检查结束的总时限。每静默 10 分钟显示一次作业心跳。到达总时限时列出运行中的作业及耗时，并行终止本次检查的子进程树，最多再等 5 秒，报告仍在清理的 PID 并返回失败。构建阶段的 MSBuild 属性查询另有 5 分钟的单次限时。 |
| `-BuildOnly` | 跳过漏洞扫描，只构建、暂存校验和打包，不运行交付包检查，不生成可发布候选，不上传草稿；可在任意干净分支检查构建和交付布局，无需完整门禁记录 |
| `-NoDraftUpload` | 仍须通过漏洞扫描；完整检查通过后保留本地候选，但不上传草稿；之后使用 `upload-draft` |
| `-PublicApiRoot`、`-NuGetConfig` | 指定本机 SDK 父目录及离线 NuGet 配置文件 |
| `-Python`、`-CompanionPython` | 分别指定解码器和 PLC Tools 的解释器绝对路径 |
| `-MaxParallelism` | 同时指定构建和交付检查的并行度，必须为正整数。省略时构建默认使用 6，交付检查使用可用逻辑处理器数减 4，最低为 1。交付检查实际串行时默认限时 360 分钟，并行时为 120 分钟。显式指定的 `-TimeoutMinutes` 按原值生效。 |

成功产物位于 `bin-build/prepared/<版本>/`：

- 4.0 起的正式版生成 `TIA_MCP_v<版本>_<YYYYMMDD>.zip`，预发布沿用 `TIA_MCP_Delivery_v<版本>_<YYYYMMDD>.zip`。两者均附同名 `.sha256` 文件，检查和上传使用同一份 ZIP。
- 同名 `.cdx.json`：CycloneDX 1.5 格式的 SBOM，`-BuildOnly` 也生成。内容来自暂存包的文件清单、九版宿主和工具的 `.deps.json`、九版 worker 本次还原的 `project.assets.json`、`eng/bundled-dotnet.json`、解码器的 `runtime.json` 和各第三方目录的 `UPSTREAM.json`；许可证取自本机 NuGet 缓存中的包声明，缺少时取[第三方组件清单](../licenses/THIRD-PARTY-NOTICES.md)；NuGet 组件的哈希是缓存中 `.nupkg.sha512` 记录的包文件 SHA-512，`project.assets.json` 的 contentHash 另列为属性。每个组件的名称、版本和许可证须与第三方组件清单逐行一致；`merge-check` 构建后用 `check-notices` 做同一比较，`prepare` 在生成 ZIP 前再比较一次。生成不联网，唯一的时间是提交日期，相同输入得到相同字节。出现允许列表（只有 `Siemens.Simatic.S7.Webserver.API.dll`）之外的 `Siemens.*` 二进制文件，或无法归属到组件的二进制文件时，准备失败。
- `candidate.json`：版本、提交、分支（`branch`）、完整门禁的完成时间（`mergeCheck.utc`）与树哈希（`mergeCheck.tree`）、ZIP 路径、SHA-256、大小、文件数、SBOM 的 SHA-256、漏洞扫描结果、检查名称和完成时间；缺少 SBOM 哈希的旧候选不能上传或公开，须重新运行 `prepare`；上传成功后还含草稿与资产 ID。
- 暂存包及 `logs/`。候选记录和日志留在本机，不提交 Git。
- `version-audit/` 保存九版宿主的离线工具目录和生产 PLC worker 适配器的原生调用清单。`audit-version-tools` 用这些文件与同一套 SDK XML 复核覆盖表，命令见 [Openness 覆盖审计](../reference/openness-coverage.md)。

复核覆盖表时，请在单独的干净 worktree 中运行构建和审计。`prepare`（含 `-BuildOnly`）在构建前清空当前 worktree 的 `bin-build/prepared/<版本>/`，同版本的候选 ZIP、记录和日志也会被清除。

审计输入增加八次串行的离线宿主启动。4.0.0-rc.6 的本机 Debug 宿主实测生成八份 `tools-*.json` 共约 19 秒、57.9 MiB。构建还在原有适配器验证时各写出一份 `coverage-*.json`，这八份文件的写入时间和大小另计。构建后可在 PowerShell 中用下式查看全部 16 份输入的总字节数，其中 `$version` 为构建标签。

```powershell
(Get-ChildItem "bin-build/prepared/$version/version-audit" -File | Measure-Object Length -Sum).Sum
```

交付文件按 `content/scripts/operations/delivery-files.json` 过滤，包括九版宿主、worker 和适配器、工作台、工具、用户文档、模板、插件及许可证。暂存阶段生成 `manifest/package-manifest.json`、`delivery.json`、`tools-list.json` 和文件清单 `multi-version-build.json`。旧构建收据不进入新包；`runtime/verification/`、源码、SDK 和私人数据不交付。

## 核对 SBOM

在候选提交上可重新生成候选的 SBOM，并与已有文件逐字节比较。命令读取 `artifacts/obj/TiaMcp.PlcWorker.<版本>/project.assets.json` 和 NuGet 缓存，因此要在 `prepare` 之后、再次还原、构建或清理 `artifacts/` 之前运行；之后的还原会改变这些输入，此时的不一致不说明候选有误。

```powershell
dotnet run --no-build --project eng/release -- check-sbom -Version 4.6.0
```

## 重试草稿上传

上传失败不会删除通过检查的本地候选。使用准备阶段已经构建的 Debug 发布工具重试：

```powershell
dotnet run --no-build --project eng/release -- upload-draft -Version 4.0.1
```

命令创建或复用同版本草稿，核对并保留匹配的资产、替换不匹配的资产，草稿最终只有 ZIP、`.sha256` 和 `.cdx.json` 三项资产。草稿说明来自对应版本的发布说明，包含候选提交和未验收边界。成功后回写候选中的 ID；无需重新构建或测试。

## 确认后公开

维护者先审查准备结果和发布说明，再明确确认发布。确认后保持候选提交及工作树不变，从同一检出运行：

```powershell
dotnet run --no-build --project eng/release -- publish-prepared -Version 4.0.1
```

命令先核对候选、HEAD、当前分支、干净工作树、ZIP、`.sha256` 与 SBOM、草稿资产的大小与摘要以及已有标签的目标。核对通过后将候选提交快进推送到 `origin` 的记录分支，按需创建指向候选提交的 `v<版本>` 标签，公开草稿，再确认公开资产可下载。`master` 上的正式版设置 `prerelease=false`、`make_latest=true`，成为 GitHub **Latest**。beta 和 rc 设置 `prerelease=true`、`make_latest=false`。核对草稿与标签期间，工具向 GitHub Actions 查询候选提交，逐个显示工作流最近一次运行的最新尝试及其结论或当前状态。推送 master 应触发 offline-checks、validate-bundle 和 vulnerability-scan，任一失败或缺失都会报警。若没有匹配的运行，工具另查远端是否已有该提交；提交尚未推送时会明确提示。CI 状态不可用或查询超时也只报警，继续公开。

300 秒是从发布工具进程启动起的硬性要求。超过 150 秒不再开始标签步骤；标签步骤后仍先尝试公开草稿，其余请求和重试受剩余预算约束。所有结果均打印总秒数。超时或网络故障不会变成成功；已创建标签或已公开的状态必须由重跑核实。

### 发布 4.0.0 正式版

将版本文件、CHANGELOG 和双语发布说明准备为正式版本后，沿用同一流程：

```powershell
dotnet run --project eng/release -- prepare -Version 4.0.0
# 需要补传或刷新草稿时
dotnet run --no-build --project eng/release -- upload-draft -Version 4.0.0
# 维护者确认后
dotnet run --no-build --project eng/release -- publish-prepared -Version 4.0.0
```

正式版上传和公开前均核对候选 ZIP 的版本和包名，以及 `docs/releases/v4.0.0.md` 的中英文两节。3.3 更新器无法识别正式版的新包名，现有安装会停留在 3.3。要升级，请手动下载并按[从 3.3 迁移到 4.0](../guides/migrate-3.3-to-4.0.md)并排安装。

## 补丁版本（`release/<版本>` 分支）

从上一正式版标签切出补丁分支，移植经过审查的修复。分支名必须与 `-Version` 完全一致，例如 `release/4.5.1` 对应 `4.5.1`。从 `HEAD^` 可达的上一正式版标签须与候选同主次版本、补丁号更低。次版本、beta 和 rc 仍在 `master` 准备。

分支使用自己检出的发布工具。4.5.x 分支（从 `v4.5.0` 或更晚的 4.5 标签切出）必须先移植发布说明状态行检查，再运行 `merge-check` 和 `prepare`：依次 cherry-pick `master` 上标题为 `Refuse release text that still calls the version an unpublished candidate`、`Judge unpublished wording by its subject and ignore emphasis` 和 `Require a dated release status line instead of judging release wording` 的提交（`CHANGELOG.md` 有冲突时保留分支自己的条目）；已含这些提交的分支不必重复。

以下以采用 `eng/release` 布局的版本为例。请用实际标签、分支和版本号替换示例值。

```powershell
git switch -c release/4.5.1 v4.5.0
# 用 git cherry-pick 移植修复，更新版本文件、CHANGELOG 和双语发布说明并提交
dotnet run --project eng/release -- merge-check -All
dotnet run --project eng/release -- prepare -Version 4.5.1 -NoDraftUpload
# 确认检出分支和 HEAD 仍与候选一致，先推送分支，再上传私有草稿
git push origin HEAD:refs/heads/release/4.5.1
dotnet run --no-build --project eng/release -- upload-draft -Version 4.5.1
# 维护者审查候选并明确确认公开后执行
dotnet run --no-build --project eng/release -- publish-prepared -Version 4.5.1
```

- 在补丁分支运行 `merge-check -All`。通过记录的分支、提交及树哈希须与候选一致。普通 `merge-check` 默认仍与 `master` 比较。
- 草稿首次上传和重试都以候选记录的分支作为 `target_commitish`。若使用默认自动上传的 `prepare`，请在运行它之前推送补丁分支。缺少 `branch` 字段的旧候选按 `master` 处理。
- 公开时拒绝游离 HEAD 或分支不符。推送只允许创建或快进记录分支，禁止强推。若远端分支已分叉，先核实差异，源代码变更后重新跑全量门禁并准备候选。
- 公开补丁前，工具分页读取 GitHub 发布列表。仅当补丁版本高于所有已公开正式版时才设为 **Latest**。查询失败会停止公开，恢复后按下表重跑。仅监听 `master` 推送的三个工作流在补丁分支上可能缺少运行记录，相关 CI 警告不阻塞公开。
- 公开后按需将修复、版本记录和发布说明移植回 `master`。

## 失败后恢复

| 失败位置或结果 | 处理 |
|---|---|
| 准备的前置条件、构建或检查失败 | 修复报告的问题，由维护者将源文件改动提交到待发布分支，重跑 `merge-check -All` 和同一条 `prepare`；不要改候选或清单中的哈希 |
| 草稿上传失败，候选仍存在 | 确认远端已有候选分支，排除凭据或网络问题后重跑同一条 `upload-draft` |

上传较大附件时，工具每隔至少 10 秒输出已发送字节数和平均速率。连续 60 秒没有发送进展或上传结束后仍未收到响应，本次尝试终止并按原次数重试。如果代理持续阻塞，可在绕开代理的网络上将同一候选目录中的 ZIP、`.sha256` 和 `.cdx.json` 文件按原名上传到同一版本的 GitHub 草稿。保持草稿状态，随后运行上面的 `upload-draft` 命令；它按文件大小和 SHA-256 核对已有附件，补传缺失或不匹配的文件，并将核对后的附件 ID 写入本地候选记录。
| 公开前核对失败 | 按报错修复候选与环境不一致的问题；源代码变化必须重新准备。条件一致后重跑同一条 `publish-prepared` |
| “标签存在或状态未知、草稿可能尚未公开” | 重跑同一条 `publish-prepared`，由命令读取已有标签和草稿状态；不要手工删除标签 |
| “已公开、下载未确认” | 重跑同一条 `publish-prepared`；已有公开版本及资产匹配时只确认下载，不再次推送、建标签或公开 |

恢复沿用同一版本和同一候选；不要以新建同名版本、改摘要或重传未经检查的包绕过失败。

## 发布后验证

GitHub 发布后工作流只验证公开 ZIP 与 `.sha256` 相符，且 SBOM 记录的是同一个 ZIP；它不再把标签中的旧构建记录当作发布依据，也不证明原生功能正确。

发布后由获授权的测试者和维护者进行 VM 回归。先复测对应修复，再按[预发布真机验证清单](../guides/beta-tester-checklist.md)检查真实行为；VMAUTO-1 已取消，改为发布后独立 AI 会话按书面测试说明回归，结果按固定格式保存在 `bin-build/vm-test/<run>/`，见[开发计划](../plan/plan.md)。结果写入[测试者反馈](../plan/progress.md)，复核后进入真机台账。离线检查或预发布公开都不替代真实 TIA 验收。
