# <img src="docs/assets/app-icon.png" width="48" height="48" alt="Cobalt Workbench icon with three stacked plates"> Automation Engineering Workbench for TIA Portal

[中文](README.zh-CN.md) · [Beginner guide (Chinese)](docs/getting-started/beginners.zh-CN.md) · [Task guide (Chinese)](docs/guides/task-guide.zh-CN.md) · [Documentation](docs/README.md) · [Downloads](https://github.com/asckye/automation-engineering-workbench/releases)

An MCP server and Windows desktop Workbench for Siemens TIA Portal Openness across eight exact releases: **V14 SP1, V15.1, and V16–V21**. Whether you are troubleshooting an unfamiliar legacy project, auditing hardware I/O tables, generating PLC/HMI code with AI coding agents, running hardware-free virtual commissioning, or migrating S7-300 / Classic HMI logic, writes are guarded by default by read-only previews, Workbench human approvals, and hash-chained audit logs.

> [!NOTE]
> **Name and release status:** Formerly **TIA Portal Openness MCP**. Executables (`TiaOpenness.exe`), the Claude Code plugin ID `tia-portal-openness-mcp`, and the MCP server name `tia-portal` keep their original names so existing configurations continue to work. GitHub redirects old repository links. This page documents the 4.x source (current release: [v4.4.5](docs/releases/v4.4.5.md), GitHub **Latest**). The 3.3 updater does not offer 4.x; install it side by side as described in the [3.3 to 4.0 migration guide](docs/guides/migrate-3.3-to-4.0.md). For a downloaded release, use the documentation bundled inside its archive.

![AI MCP clients and the Workbench Project page share a FoundationHost session with an isolated version-matched PLC worker](docs/assets/architecture.svg)

## What you can do with it

- **Understand an unfamiliar project and troubleshoot on site**
  - **Offline cross-references and cause tracing, no TIA needed:** Index exported SimaticML XML and V20/V21 SIMATIC SD (`.s7dcl`) files to see call graphs, every read and write of a tag down to the network (and file line for `.s7dcl`), signal traces, change impact, unused definitions and tags that are read but never written.
  - **SCL step sequences as state machines:** List the states and transitions of SCL `CASE` step sequences with their source lines and draw a Mermaid diagram for each, marking states with no exit or no entry and jumps to undefined steps.
  - **Ladder logic you can check against TIA:** The Workbench Project page draws LAD networks from the block export with their real wiring (parallel branches, comparisons, communication instructions, F_LAD safety networks) and TIA's pin names; AI clients can also read LAD/FBD networks as boolean expressions and compare blocks visually.
  - **Hardware I/O reconciliation you can hand over:** Match rack/slot modules and order numbers against the PLC tag tables and get an Excel I/O list plus three ready-to-check conflict lists (address clashes, tags without hardware, channels without tags).
  - **Live interlock tracing on a simulator:** Read, by symbol, the conditions that gate a tag's writers from a running PLCSIM Advanced instance (optimized DB members included) to answer "why is this output off?" without touching a physical PLC.
- **Write PLC and HMI code in batches, checked before it reaches the project**
  - **All the usual engineering objects:** PLC blocks (SCL, LAD, FBD, DB, UDT, software units), watch and force tables, Classic HMI and WinCC Unified screens, hardware and subnets, project and global libraries, and Git / VCI version control.
  - **Check a directory before importing it:** `AuditEngineeringExports(preflight=true)` checks a directory before a batch import: SCL syntax, SimaticML against the local PublicAPI schemas, duplicate block names and numbers, and the semantic rules; imports then run in the previewed, approved order (`PlanArtifactImportOrder` sorts declared dependencies) and compile as a separate step.
  - **Field hazards that compile cleanly:** Optional `semanticRules` catch timers and edge detectors in `Temp`, the same output driven by two coils, outputs shared between the main cycle and a cyclic interrupt, and `CASE` states with no way out.
  - **Reusable component libraries:** Keep your own library parts as component-library packages (SCL, S7DCL or SimaticML sources, or references to an installed global library) and choose which ones the AI may use.
- **Commission without hardware**
  - **Built-in plant models (`plantModel`):** Drive PLCSIM Advanced test scenarios with digital feedback, one- or two-sensor cylinders, first-order lags, integrators and PROFIdrive drive handshakes, and inject or clear faults while the scenario runs.
  - **Scan-cycle recording and test reports:** Step by scan cycles, wait for tag conditions (`waitUntil`), record every change per cycle in single-step mode (one-scan pulses included), and export JUnit and FAT/SAT reports.
- **Retrofit and connect other systems**
  - **Address tables for non-optimized DBs:** Work out byte and bit offsets of standard-access global DBs and nested UDTs offline for SCADA, MES or third-party HMI links (64-bit types are not computed yet).
  - **Migration helpers:** Break down S7-300/400 STL/AWL control flow and address-register risks, compare block signatures, and flag Classic HMI (VBS-style) leftovers in WinCC Unified JavaScript.
- **Let an AI client do the work, under your control**
  - **Works with the AI client you already use:** Claude Code, Codex, Gemini CLI, Cursor, VS Code Copilot, OpenCode, Qwen, Kimi and Yuanbao, configured from the Workbench's Clients page; `FindTools` and `GetToolUsage` give the client verified, release-specific examples so it calls the right tool with the right parameters.
  - **Every write waits for you:** Writes are previewed first, shown on a Workbench approval card with every value they will write, re-checked against the project before they run, reported stage by stage (`meta.stages`), and logged in a hash-chained audit trail. Passwords can stay in the Workbench (`workbench:<name>`) instead of passing through the AI client.

## Five-layer industrial safety model

1. **Preview-first human approval:** Write and online-write calls run a read-only preview precheck before queueing in the Workbench, re-verify inputs before dispatch, and log every decision in a hash-chained audit trail (`data/logs/audit`).
2. **Optimistic concurrency guard:** Overwriting PLC blocks, UDTs, or tag tables rechecks target state before mutation and refuses with `PLAN_STALE` if someone modified the object since preview.²
3. **Workbench-only secret references:** Pass `workbench:<name>` in supported credential parameters so the password is typed on the Workbench approval card and substituted at dispatch; it does not pass through the AI client, and logs keep only the reference.
4. **Six-stage execution transparency:** Over 300 write tools report `meta.stages` (`write`, `readback`, `compile`, `save`, `download`, `behavior`) individually; an `OUTCOME_UNKNOWN` write is never replayed automatically—inspect the target state before retrying.
5. **Physical PLC isolation:** Online writes require explicit IPv4 addresses (optionally limited by an IPv4 allowlist) and Workbench approval even when write approval is off; downloads to a physical PLC also require explicit physical-target confirmation.¹

¹ `RunPlcCompanionTool` runs a third-party tool that selects its own hosts; it always needs Workbench approval and is refused while an online-target list exists.

² `SeedProjectFromReference` with `overwrite=true` does not recheck the state of the PLC types and blocks it replaces yet; its plan hash covers the arguments, the reference files and the bound project. The HMI imports `ImportHmiScreen`, `ImportHmiTagTable`, `ImportHmiConnection`, `ImportHmiScreensFromDirectory` and `ImportHmiTagTablesFromDirectory` and the Unified imports (`ExchangeUnifiedTags`, `ExchangeUnifiedScriptModules`, `ImportUnifiedOpcUaAlarms`, `ImportUnifiedEngineeringList`) with `overwrite=true` bind the plan hash to the arguments and the bound project only; they do not recheck the state of the target they replace.

## Desktop Workbench and getting started

One bilingual (English / Chinese) desktop window (`TiaOpenness.exe`) provides seven top-level pages—**Project** (blocks and version control), **Agent** (pending approvals and AI call journal), **MCP**, **Clients**, **Doctor**, **Audit**, and **Logs**—plus **Prefs** (Settings & Safety). Engineers can attach to an active AI MCP session or work standalone without any AI client.

> [!IMPORTANT]
> Download the delivery ZIP and its `.sha256` sidecar from [Releases](https://github.com/asckye/automation-engineering-workbench/releases), then extract the entire archive to a short, permanent directory. For a beta or rc, select the entry marked **Pre-release**. Final releases appear under **Latest** as `TIA_MCP_v<version>_<date>.zip`, for example `TIA_MCP_v4.4.5_<date>.zip`. GitHub's `Source code` archives contain no runtime binaries. Because executables are unsigned, Windows SmartScreen may warn on first launch.

4.x packages omit Siemens TIA Portal assemblies and load Openness from your own TIA installation. Existing 3.x release assets stay as published. The delivery package bundles runtime binaries, user documentation, templates, the Claude Code plugin, and ecosystem resources; development sources, build scripts, and validation tools stay in this repository.

1. **Set up an AI client:** Open `TiaOpenness.exe`, verify readiness on **Doctor**, select your TIA Portal release and topology (**Same machine** or **VM ↔ Host**) on **MCP**, then open **Clients** to write and back up configs for Claude Code, Codex, Gemini CLI, Cursor, VS Code Copilot, OpenCode (DeepSeek / GLM / Grok), Qwen, Kimi, or Yuanbao. Restart the client and start a new conversation. See the [configuration guide](docs/getting-started/configuration.md) or [Claude Code plugin guide](docs/getting-started/plugin.md).
2. **Work directly on a project:** Switch to **Project**, select the matching TIA release before connecting, bind your open project and target PLC, and browse, export/import, compile, and save through the shared session. Ready-to-copy prompts are in the [Chinese task guide](docs/guides/task-guide.zh-CN.md).
3. **Try a mock walkthrough without TIA Portal:** Run `TiaOpenness.exe --mock --lang en` from the extracted bundle root to explore the AI call journal, Doctor, Audit, and Logs pages with synthetic results; Project, MCP, Clients, and Prefs are unavailable in mock mode.

New to the workbench? Follow the [beginner guide (Chinese)](docs/getting-started/beginners.zh-CN.md) for installation, VM file-path rules, PLC selection, and a first SCL import/compile exercise. Testing a pre-release on a real TIA Portal? Record results with the [beta tester checklist (Chinese)](docs/guides/beta-tester-checklist.md). VM setups reach the key-free HTTP endpoint through a local stdio relay, and any device that can reach the endpoint can call tools, so enable LAN/VM mode only on a trusted LAN or a host-only VM network.

## Network and privacy

- **No telemetry:** the product has no analytics or crash reporting and does not call any AI service.
- **Automatic update check:** the first time the MCP page is shown or Settings is opened (normal startup does this) the Workbench asks `api.github.com`
  (falling back to the `github.com` release page) for the latest release. It sends only a request whose user agent contains the version.
  Turn it off with **Settings** > **About & updates** > **Check for updates automatically**; **Check updates** then runs only when you select it.
  The default is on, so a fresh install sends one check before you can reach the switch. To avoid it, add the line `autoCheckUpdates=False` to `data\ui\ui.settings`
  (`%LOCALAPPDATA%\TiaOpennessStudio\ui.settings` when the bundle is read-only) before the first start, or block outbound access or stay offline for that start.
  If you create that file, also write `workbenchControlEnabled=true`, otherwise AI control of the Workbench UI is treated as off.
- **Proxies:** the update check, `CheckProductUpdate` and the S7 Web API use the system proxy, and in .NET 10 processes also `HTTP_PROXY`/`HTTPS_PROXY`;
  the updater (.NET Framework) uses only the Windows system proxy.
- **Everything else only on request:** S7, OPC UA, S7 Web API and TIA Portal online calls go to the addresses in the tool call;
  a stdio relay goes to the URL in its client configuration; `tia install-plc-tools` uses pip; the updater and `CheckProductUpdate` contact GitHub.
  An online target IPv4 allowlist in **Settings** limits the calls that carry a target address (an empty list refuses them all); it does not limit `ScanAccessibleDevices` or tools that use an existing TIA Portal online connection.
- **MCP HTTP:** off by default (stdio is the default). When on, it has no key and no encryption, listens on `127.0.0.1` unless you choose another address,
  and accepts only loopback, private, link-local or CGNAT addresses. Expose it only on a trusted LAN or a host-only VM network.
- **Your AI client:** tool results, such as block source, tags and live values, go to the MCP client you connect and are subject to its privacy terms.

Fully offline use, a read-only evaluation setup and release integrity are described in the [network and privacy guide (Chinese)](docs/guides/network-and-privacy.zh-CN.md).

## Supported releases and tool catalog

<!-- generated:tool-counts:begin -->
Generated by `generate-tool-counts` from `manifest/version-tools.json` and `ToolProfiles.resx`. Runtime `tools/list` is authoritative.

| TIA release | Registered tools | Lite profile |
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
### Real-machine records cover 3226 of 3275 registered tool and release pairs

| TIA release | Registered | Calling the Siemens API | With records | All succeeded | With failures | Last candidate | Run date (UTC) |
|---|---:|---:|---:|---:|---:|---|---|
| V14 SP1 | 291 | 194 | 286 | 170 | 3 | 039436e3 | 2026-11-26 |
| V15.1 | 332 | 235 | 326 | 197 | 4 | 039436e3 | 2026-11-26 |
| V16 | 358 | 261 | 350 | 206 | 37 | 039436e3 | 2026-11-26 |
| V17 | 381 | 283 | 374 | 221 | 26 | 039436e3 | 2026-11-26 |
| V18 | 406 | 307 | 398 | 227 | 32 | 039436e3 | 2026-11-26 |
| V19 | 482 | 375 | 476 | 293 | 35 | 039436e3 | 2026-11-26 |
| V20 | 503 | 386 | 497 | 295 | 58 | 039436e3 | 2026-11-26 |
| V21 | 522 | 399 | 519 | 316 | 67 | 5fbf8d0c | 2026-12-04 |

Some cells use records from an older candidate, marked ᵒ in the full table.

[View the records for each tool](docs/reference/real-machine-status.md)
<!-- generated:real-machine-status:end -->

- **Compact context and on-demand discovery:** All eight releases default to the 95–106 tool lite profile to keep model context lean; use `FindTools` and `CallTool` for the full catalog, or pass `--profile full`. Call `GetToolUsage(toolName, operation)` before unfamiliar operations to fetch release-matched arguments, complete programming examples (`language` / `exampleId`), and result guidance.
- **Unified host and isolated per-session workers:** The root launcher is `TiaOpenness.exe`, and every release runs `runtime/v<key>/TiaMcp.FoundationHost.exe --release-key <key>` paired with an isolated .NET Framework 4.8 `PLC worker` under `worker/` compiled against that release's official Openness SDK. Original V14 and V15 are not aliases for V14 SP1 and V15.1. See [version scope](docs/reference/version-tools.md), [ecosystem tools](docs/reference/ecosystem-tools.md), and the [security model](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/security.md).

## Requirements and validation boundary

- **Prerequisites:** Install the matching Siemens TIA Portal release, Openness, and licenses separately, and add your Windows account to the `Siemens TIA Openness` group. The .NET 10 runtime for the Workbench and `FoundationHost` is bundled in `runtime/dotnet`; the PLC workers use .NET Framework 4.8 (included in Windows 10 1903 and later). See [runtime paths](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/design.md#3-运行时布局).
- **Acceptance transparency:** All eight runtimes and the Workbench build locally against the official SDKs, and functional, protocol, API metadata, and XML schema checks are recorded separately from real-project acceptance. New native TIA/project acceptance remains **NOT RUN** across releases unless explicitly noted; a tool catalog or clean build does not guarantee every engineering action on every CPU or patch level. Review current limits in [capabilities](docs/reference/capabilities.md).

## Development

`master` is the maintained branch, and runtime binaries are distributed as release assets rather than tracked Git files. From a clean checkout with the documented SDK layout and pinned companion Python environment, build and package all eight releases using the version in `eng/msbuild/Version.props` (currently `4.5.0`):

```powershell
dotnet run --project eng/release -- prepare -Version 4.5.0 -BuildOnly -PublicApiRoot <SDK-root> -Python <python.exe>
```

`-BuildOnly` compiles and packages all eight versions without running the full validation gates or creating a publishable candidate.

[Build and validation](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/validation.md) · [Release workflow](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/release.md) · [Development progress](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/plan/progress.md) · [Changelog](CHANGELOG.md) · [Third-party notices](docs/licenses/THIRD-PARTY-NOTICES.md)

## Origin, license and trademarks

Automation Engineering Workbench was originally derived from the MIT-licensed [bulaofen0036-coder/TIA_Portal_Openness_MCP](https://github.com/bulaofen0036-coder/TIA_Portal_Openness_MCP) and is now developed independently by asckye. The original copyright notice is retained in [LICENSE](LICENSE); provenance details are in [NOTICE](NOTICE.md).

TIA Portal, SIMATIC, STEP 7, WinCC, and Openness are trademarks of Siemens AG; this project is not affiliated with or endorsed by Siemens.
