# 第三方组件许可证清单

[文档目录](../README.md) · [NOTICE](../../NOTICE.md)

本清单登记随九版 MCP 宿主、PLC worker 和工作台交付的第三方组件及源码来源，版本于 2026-12-14 按 4.5.0 交付包中的文件逐个核对。“组件与版本”和“许可证”两列由 `prepare` 与同一交付包的 SBOM 逐行核对，缺行、多行或许可证不一致时准备失败。括号中的内容是说明，不参与核对。各文件的哈希见包内 `manifest/multi-version-build.json`。

Siemens PublicAPI（`Siemens.Engineering*.dll`）由用户本机已安装并取得许可的 TIA Portal 提供，**不随本包分发**，不在此列。

## NuGet 组件

- 九版宿主（`runtime/v<版本>/`）包含 Esprima、Sharp7、Workstation.UaClient、Portable.BouncyCastle、ModelContextProtocol 三个包、Microsoft.Extensions.AI.Abstractions、Microsoft.IO.RecyclableMemoryStream、System.Reactive、Siemens.Simatic.S7.Webserver.API、Newtonsoft.Json 和 MimeMapping。
- 九版 PLC worker（`runtime/v<版本>/worker/`）包含 Microsoft.Bcl.AsyncInterfaces 和表中除 System.Reactive 外的 `System.*` 包；V19、V20、V21、V21.1 另含 Esprima 和 YamlDotNet。
- 工作台（`runtime/studio/`）包含 Esprima、ModelContextProtocol.Core 和三个 Microsoft.Extensions.* 包。
- 写入守卫、插件启动器和更新器（`runtime/tools/`）没有 NuGet 组件。

| 程序集 | 组件与版本 | 许可证 | 版权 | 原文 |
|---|---|---|---|---|
| `Esprima.dll` | Esprima 3.0.5 | BSD-3-Clause | Sebastien Ros | [Esprima-3.0.5.txt](Esprima-3.0.5.txt) |
| `Sharp7.dll` | Sharp7 1.1.84 | MIT | © 2018 Federico Barresi | [Sharp7-1.1.84.txt](Sharp7-1.1.84.txt) |
| `Workstation.UaClient.dll` | Workstation.UaClient 3.2.3 | MIT | © 2023 Converter Systems LLC | [Workstation.UaClient-3.2.3.txt](Workstation.UaClient-3.2.3.txt) |
| `YamlDotNet.dll` | YamlDotNet 13.7.1 | MIT | © 2008–2014 Antoine Aubry and contributors | [YamlDotNet-13.7.1.txt](YamlDotNet-13.7.1.txt) |
| `BouncyCastle.Crypto.dll` | Portable.BouncyCastle 1.9.0（Workstation.UaClient 依赖） | The Bouncy Castle License（MIT X11 改编） | © 2000–2021 Legion of the Bouncy Castle Inc. | [Portable.BouncyCastle-1.9.0.html](Portable.BouncyCastle-1.9.0.html) |
| `ModelContextProtocol.dll` | ModelContextProtocol 2.4.0 | Apache-2.0（部分贡献仍为 MIT，见下文） | © Model Context Protocol a Series of LF Projects, LLC. | [ModelContextProtocol-2.4.0.txt](ModelContextProtocol-2.4.0.txt) |
| `ModelContextProtocol.Core.dll` | ModelContextProtocol.Core 2.4.0 | Apache-2.0（部分贡献仍为 MIT，见下文） | © Model Context Protocol a Series of LF Projects, LLC. | [ModelContextProtocol-2.4.0.txt](ModelContextProtocol-2.4.0.txt) |
| `ModelContextProtocol.AspNetCore.dll` | ModelContextProtocol.AspNetCore 2.4.0 | Apache-2.0（部分贡献仍为 MIT，见下文） | © Model Context Protocol a Series of LF Projects, LLC. | [ModelContextProtocol-2.4.0.txt](ModelContextProtocol-2.4.0.txt) |
| `Microsoft.Extensions.AI.Abstractions.dll` | Microsoft.Extensions.AI.Abstractions 10.11.0 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `Microsoft.Extensions.DependencyInjection.Abstractions.dll` | Microsoft.Extensions.DependencyInjection.Abstractions 10.0.14 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `Microsoft.Extensions.Logging.Abstractions.dll` | Microsoft.Extensions.Logging.Abstractions 10.0.14 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `Microsoft.Bcl.AsyncInterfaces.dll` | Microsoft.Bcl.AsyncInterfaces 10.0.16 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `System.Buffers.dll` | System.Buffers 4.6.1 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `System.IO.Pipelines.dll` | System.IO.Pipelines 10.0.16 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `System.Memory.dll` | System.Memory 4.6.3 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `System.Numerics.Vectors.dll` | System.Numerics.Vectors 4.6.1 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `System.Runtime.CompilerServices.Unsafe.dll` | System.Runtime.CompilerServices.Unsafe 6.1.2 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `System.Text.Encodings.Web.dll` | System.Text.Encodings.Web 10.0.16 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `System.Text.Json.dll` | System.Text.Json 10.0.16 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `System.Threading.Tasks.Extensions.dll` | System.Threading.Tasks.Extensions 4.6.3 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `Microsoft.IO.RecyclableMemoryStream.dll` | Microsoft.IO.RecyclableMemoryStream 3.0.0 | MIT | © Microsoft Corporation | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `System.Reactive.dll` | System.Reactive 5.0.0 | MIT | © .NET Foundation and Contributors | [DotNet-Foundation-MIT.txt](DotNet-Foundation-MIT.txt) |
| `Siemens.Simatic.S7.Webserver.API.dll` | Siemens.Simatic.S7.Webserver.API 3.3.76 | MIT | © 2023 Siemens Aktiengesellschaft | [Siemens.Simatic.S7.Webserver.API-3.3.76.txt](Siemens.Simatic.S7.Webserver.API-3.3.76.txt) |
| `Newtonsoft.Json.dll` | Newtonsoft.Json 13.0.4（Webserver API 依赖） | MIT | © 2007 James Newton-King | [Newtonsoft.Json-13.0.4.txt](Newtonsoft.Json-13.0.4.txt) |
| `MimeMapping.dll` | MimeMapping 4.0.0（Webserver API 依赖） | MIT | Matthew Little | [MimeMapping-4.0.0.txt](MimeMapping-4.0.0.txt) |

ModelContextProtocol 三个包的 NuGet 元数据声明 Apache-2.0。上游 v2.4.0 的 LICENSE 说明项目正从 MIT 转为 Apache-2.0：尚未取得重新许可同意的贡献仍按 MIT 提供。该文件同时包含两份许可证原文，随包保存为上表所列文件。

Portable.BouncyCastle 1.9.0 的 NuGet 包不含许可证文件。随包的原文是该包元数据所记源提交 [novotnyllc/bc-csharp `0f827cc3`](https://github.com/novotnyllc/bc-csharp/tree/0f827cc3e74a8f45669fba5c525adacd6b897503) 中的 `License.html`，未作改动；原文的版权年份为 2000–2011，表中年份取自包元数据。

`Siemens.Simatic.Simulation.Runtime.Api.x64.dll`（S7-PLCSIM Advanced API，2.7.19 起的 `Simulation` 域工具）同样不随包分发：引擎在运行时从本机 PLCSIM Advanced 安装目录定位并经反射调用，未安装时工具返回 `ApiNotFound`。

`Siemens.Collaboration.Net.TiaPortal.Packages.Openness` 仅在编译时使用，不随包分发。

## 随包运行时

| 内容 | 组件与版本 | 许可证 | 来源与原文 |
|---|---|---|---|
| `runtime/dotnet`（除桌面框架外） | aspnetcore-runtime 10.0.16 | Microsoft Software License Terms - Microsoft .NET Library | `aspnetcore-runtime-10.0.16-win-x64.zip`，包含 Microsoft.NETCore.App 和 Microsoft.AspNetCore.App |
| `runtime/dotnet/shared/Microsoft.WindowsDesktop.App` | windowsdesktop-runtime 10.0.16 | Microsoft Software License Terms - Microsoft .NET Library | `windowsdesktop-runtime-10.0.16-win-x64.zip` |
| `runtime/decoder-python` | cpython 3.12.10 | PSF-2.0 | 包内 `runtime/decoder-python/LICENSE.txt` 和 `THIRD-PARTY-LICENSES.html`，裁剪范围见“随包生态集成” |
| `runtime/decoder-python/vcruntime140.dll` | vcruntime140 14.42.34438.0 | Microsoft Distributable Code | 随 CPython 提供的 Microsoft Visual C++ 运行库，条款见同一 `LICENSE.txt` |

.NET 的源代码按 MIT 许可证发布（© .NET Foundation and Contributors），但微软提供的 Windows 二进制文件适用 Microsoft .NET Library 许可条款。3.3.0 起随包分发这些二进制文件：取自微软官方压缩包，按 [eng/bundled-dotnet.json](https://github.com/asckye/automation-engineering-workbench/blob/master/eng/bundled-dotnet.json) 记录的 SHA-512 校验后原样展开，不做修改。条款原文和第三方声明保留在包内 `runtime/dotnet/LICENSE.txt` 和 `runtime/dotnet/ThirdPartyNotices.txt`。

## 仅构建期的诊断覆盖工具

`eng/native-call-weaver` 使用 [Mono.Cecil 0.11.6](https://www.nuget.org/packages/Mono.Cecil/0.11.6)，作者 Jb Evain，MIT 许可证（[官方源码许可证](https://github.com/jbevain/cecil/blob/0.11.6/LICENSE.txt)）。通过 NuGet 还原，仅处理本项目的 Release 中间程序集；`Mono.Cecil.dll` 和构建工具二进制不随引擎运行目录分发，不修改 Siemens PublicAPI。

## 工作台

根目录的启动器 `TiaOpenness.exe` 只使用 .NET Framework 4.8 自带的类库。工作台程序在 `runtime/studio/`，使用随包的 .NET 运行时，包含“NuGet 组件”一节列出的五个包和 TiaGitAddIn.Core。

## 随包生态集成

| 内容 | 组件与版本 | 许可证 | 来源与本地文件 |
|---|---|---|---|
| TiaGitAddIn.Core：SimaticML、结构比较、LAD 布局 | tia-git-addin 01d0bca9f92da9052aeb8f3130d25edb1847a22b | MIT | [Czarnak/tia-git-addin](https://github.com/Czarnak/tia-git-addin)。MIT，© 2026 Łukasz Czarnacki；[许可证](TiaGitAddIn.Core-LICENSE.txt)、[来源](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/TiaGitAddIn.Core/UPSTREAM.json)。构建新增 `TiaGitAddIn.Core.dll`。 |
| Siemens 官方 Openness 指南 | tia-portal-ai-extensions 6aa36504d76ddb9f92e3e52c1f7ff0cc571c4d48 | MIT | [siemens/tia-portal-ai-extensions](https://github.com/siemens/tia-portal-ai-extensions)。MIT，© 2026 Siemens AG；[许可证](../../reference/siemens-openness/LICENSE)、[来源](../../reference/siemens-openness/UPSTREAM.json)。2026-11-17 核对更新，9 个指南由上游扩充（现场经验），共 32 个指南，本地保留稳定的 skills 路径；作为资料，不自动执行。 |
| Siemens OPC UA 接口生成源码 | tia-addin-opc-ua-modelled-interface 317dfd06dae840ff229e721b140de4b89829120e | Source code MIT under section 2 of retained Siemens terms | [tia-portal-applications/tia-addin-opc-ua-modelled-interface](https://github.com/tia-portal-applications/tia-addin-opc-ua-modelled-interface)。保留[完整 Siemens 条款](SiemensOpcUaModelled-LICENSE.md)；第 2 节对源代码及生成源代码授予 MIT，© 2022 Siemens AG；[改动记录](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/SiemensOpcUaModelled/UPSTREAM.json)。未复制上游 Add-In 二进制。 |
| PLC Tools 的八个 Python 包及根 CLI | siemens-plc-tools 887eea1ea3495832648f47e42759320141952717 | MIT | [core-engineering/siemens-plc-tools](https://github.com/core-engineering/siemens-plc-tools)。MIT；[许可证](../../third_party/siemens-plc-tools/LICENSE)、[改动记录](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/siemens-plc-tools/UPSTREAM.json)。以独立 Python 进程运行，安装环境和依赖不随源码入库。 |
| SimaticML Decoder 0.2.3 | simaticml-decoder 2f100023c2d6f4e7a4df02cbd04975de48f5d207 | MIT | [Czarnak/simaticml-decoder](https://github.com/Czarnak/simaticml-decoder)。MIT，© 2026 Łukasz Czarnacki；[许可证](../../third_party/simaticml-decoder/LICENSE)、[来源](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/simaticml-decoder/UPSTREAM.json)。原样源码、独立 Python 进程、只读分析；输出不可回编译或导入。上游测试语料不随本项目分发。 |
| 导入依赖规划 | EidoTiaWorkbench 7a918b81925ed77bea96157d294610210b3de58c | MIT | 见“Eido import dependency planner” |
| 工作台的早期来源 | tia-openness-studio 87099c576fbc06e6b6ac523ddbf763fe0aa2ce02 | MIT | 见“TIA Openness Studio desktop integration” |
| 官方示例源码（参考文本） | tia-portal-openness-code-snippets 4a8cc79d0666633e524e52f3335d99ff993f8830 | Source code: MIT under LICENSE.md section 2; preserve the complete upstream license | 见“Embedded official example reference” |

`TiaUtilities` 和 `tia-linter` 的 GPL 源码未复制。布尔别名/报警生成、XML 模板展开及通用工程质量规则为独立实现。Repsay 客户端和 Czarnak MCP 的功能需求通过本项目现有 API 与新批量协议实现，未复制其源代码。解码器交付固定为 CPython 3.12.10 x64，解释器 SHA-256 为 `4d6f5f81a4bca11191c4c7c6b43632694d0a4ce74e068619d8fdc161d469859a`。导入跟踪覆盖 FC、FB、未知指令、V20 拒绝和 XXE 拒绝；交付仅含解释器、核心 DLL、Microsoft VC runtime、`_elementtree.pyd`、`pyexpat.pyd` 及其使用的 59 个标准库文件。Tcl/Tk、测试扩展、MSI、winsound、SQLite、OpenSSL 和 libffi 不交付。原始 PSF 许可、Microsoft 可再分发代码条款及附属 Expat、zlib 和标准库第三方条款原样保存在包内 `runtime/decoder-python/LICENSE.txt` 与 `THIRD-PARTY-LICENSES.html`；版本、架构和各文件哈希由 `runtime.json` 记录，启动解码器及验包时校验。PLC Tools 的 Python 依赖由安装脚本单独还原，包括可选 PDF 审计报告使用的 ReportLab；安装环境不打包进交付仓库。

## 关于 Siemens.Collaboration.Net 条款的说明

`Siemens.Collaboration.Net.dll`、`.CoreExtensions.dll`、`.Logging.dll`、`.OperatingSystem.Windows.dll`、`.Windows.Authentication.dll`（3.0.1725521661）和 `.TiaPortal.Openness.Resolver.dll`（1.1.1725480302）这 6 个 Siemens 程序集只在 3.x 及 4.0 早期的交付包中由 V20/V21 引擎以**目标码**形式随包分发（`runtime/v20/worker/`、`runtime/v21/worker/`）。4.0 交付包不再包含它们：P8-76 已从全部 PlcWorker 删除包引用、嵌入资源及解析分支，FoundationHost 不携带它们，P8-04j2 起交付包不含引擎，`scripts/operations/delivery-files.json` 对九个发布键的宿主与 worker 目录都排除这六个文件。其包内许可证（[Siemens.Collaboration.Net.md](Siemens.Collaboration.Net.md)）的结构是：

- 第 2 条：MIT 许可**仅适用于源码及生成的源码**。
- 第 3 条：对目标码适用"Royalty-Free Siemens Software Conditions"——授予**免版税、非独占、不可再许可、不可转让**的使用权，限于"开发和测试可与 Siemens 产品配合使用的软件"这一预期用途。
- 第 1.1 条：除非第 2 条明确授予，不得反编译、翻译、提取、修改或**分发**该软件。

维护者于 2026-10-18 决定不得再分发这六个目标码程序集，改用自有 Windows 用户组代码（P8-76）。自有实现依据公开 Windows API 与 Siemens Openness 用户组要求，不从这些程序集反编译、反汇编、提取或反射获得实现。PlcWorker 的有效成员资格仍以登录令牌为准；本机组的直接 SID 成员记录作为诊断，加入后必须注销并重新登录。

引擎程序已在 P8-04l 第 1 阶段删除（`287bbac2`），4.0 交付包不再携带这六个 DLL，这一项不再阻塞 4.0 发布。本节与许可原文保留，供 3.x 交付包参考。交付规则排除九版宿主和 PlcWorker 目录中的六个 DLL；二进制门禁还拒绝任意九版 PlcWorker/宿主的引用、资源及同目录残留文件。受跟踪的历史构建记录由正式发布工具重新生成，不手改哈希。

## 维护规则

- 依赖或随包运行时的版本变更时，同步更新“组件与版本”“许可证”两列及对应原文文件，以交付文件为准。
- 新增会随包分发的程序集，必须先在此登记许可证，再进入 `runtime/`。
- 与 MIT 不兼容的许可证（GPL/AGPL 等）不得以静态链接或打包方式进入交付包；LGPL 组件只能以独立进程或动态链接方式使用并保留替换可能。

## TIA Openness Studio desktop integration

- Source: [asckye/tia-openness-studio](https://github.com/asckye/tia-openness-studio), commit `87099c576fbc06e6b6ac523ddbf763fe0aa2ce02`, v2.4.0.
- Copyright (c) 2026 asckye; [MIT license](TiaOpennessStudio-LICENSE.txt).
- Integrated WPF UI, contracts, typed client, mock, inspection/diff helpers and tests. The former bridge and client parts have been removed; the desktop uses the MCP operator session. No upstream native DLL or Siemens SDK is included in the desktop build.
- [Provenance and archive hashes](https://github.com/asckye/automation-engineering-workbench/blob/master/third_party/tia-openness-studio/UPSTREAM.json); [integration and behavior](https://github.com/asckye/automation-engineering-workbench/blob/master/src/Workbench/README.md). The full original source and complete Git history are available in the [upstream repository](https://github.com/asckye/tia-openness-studio/tree/87099c576fbc06e6b6ac523ddbf763fe0aa2ce02); the archive hashes remain in the provenance record.
- The NuGet packages that ship with the desktop are listed under “NuGet 组件”; Newtonsoft.Json is not one of them. Test-only: Microsoft.NET.Test.Sdk 17.12.0, xUnit 2.9.2 and Visual Studio runner 2.8.2.

## Workbench desktop fonts

The Workbench uses installed system fonts: Segoe UI Variable Text, Segoe UI and Microsoft YaHei UI
for interface text, and Cascadia Mono, Consolas and Microsoft YaHei UI for code. No private font
files are bundled, embedded or installed by the Workbench.
The former [JetBrains Mono license](JetBrainsMono-OFL.txt) and [Noto Sans SC license](NotoSansSC-OFL.txt)
remain as historical notices; those fonts are no longer shipped by the Workbench.

## Eido import dependency planner

MIT, copyright (c) 2026 EIDO AUTOMATION, S.L.U. The [original license](Eido-LICENSE.txt) is included here; implementation provenance remains in the source repository. Both MCP profiles share this implementation.

The foundation HTTP transport uses ModelContextProtocol.AspNetCore 2.4.0 (Apache-2.0; contributions without relicensing consent remain MIT, see “NuGet 组件”), matching the existing MCP SDK, and the Microsoft.AspNetCore.App shared framework. No independent HTTP MCP protocol implementation is copied from another repository.

## Embedded official example reference

The complete C# source corpus of [Siemens TIA Portal Openness Code Snippets](https://github.com/siemens/tia-portal-openness-code-snippets)
is retained as reference text at commit `4a8cc79d0666633e524e52f3335d99ff993f8830`,
copyright Siemens 2025-2026. Section 2 of the [original license](SiemensCodeSnippets-LICENSE.md)
grants MIT terms for source code. All original notices remain. The complete license is bundled here; source/dependency files and provenance
remain in the source repository; no upstream executable, SDK or sample engineering archive is included.
The generated MCP catalog also embeds the previously vendored MIT Siemens AI extension
guides. It does not compile or execute these references. Project summaries and MCP
argument templates are identified separately from official source text.
