# <img src="docs/assets/app-icon.png" width="48" height="48" alt="Cobalt Workbench icon with three stacked plates"> Automation Engineering Workbench for TIA Portal

[![Latest release](https://img.shields.io/github/v/release/asckye/automation-engineering-workbench)](https://github.com/asckye/automation-engineering-workbench/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/asckye/automation-engineering-workbench/total)](https://github.com/asckye/automation-engineering-workbench/releases)
[![GitHub stars](https://img.shields.io/github/stars/asckye/automation-engineering-workbench)](https://github.com/asckye/automation-engineering-workbench/stargazers)
[![License: MIT](https://img.shields.io/github/license/asckye/automation-engineering-workbench)](LICENSE)

**Let AI coding agents read, write and test Siemens TIA Portal projects, while every write waits for your approval in a desktop Workbench.**

[中文](README.zh-CN.md) · [Documentation](docs/README.md) · [Beginner guide (Chinese)](docs/getting-started/beginners.zh-CN.md) · [Task guide (Chinese)](docs/guides/task-guide.zh-CN.md) · [Downloads](https://github.com/asckye/automation-engineering-workbench/releases)

![Workbench Project page drawing a LAD network with contacts, a coil and an FB call, next to the project tree of PLC_1](docs/assets/workbench-ladder.png)

## Why use it

- **One tool for nine exact releases:** V14 SP1, V15.1, V16–V21 and V21.1, each driven through that release's own Openness SDK.
- **Works with the AI client you already use:** an MCP server for Claude Code, Codex, Gemini CLI, Cursor, VS Code Copilot, OpenCode, Qwen, Kimi and Yuanbao. The Workbench also works on its own, without any AI client.
- **V21.1 is new and not verified on a real machine yet.** It uses its own release key `21.1` and has no CFC, DCC or Test Suite tools.
- **You stay in control:** writes are previewed read-only, approved by a person in the Workbench by default, and logged in a hash-chained audit trail. The product sends no telemetry.

## What you can do with it

- **Understand an unfamiliar project and troubleshoot on site**
  - **Offline cross-references and cause tracing, no TIA needed:** Index exported SimaticML XML and V20/V21 SIMATIC SD (`.s7dcl`) files to see call graphs, every read and write of a tag down to the network (and file line for `.s7dcl`), signal traces, change impact, unused definitions and tags that are read but never written.
  - **SCL step sequences as state machines:** List the states and transitions of SCL `CASE` step sequences with their source lines and draw a Mermaid diagram for each, marking states with no exit or no entry and jumps to undefined steps.
  - **Ladder logic you can check against TIA:** The Workbench Project page draws LAD networks from the block export with their real wiring (parallel branches, comparisons, communication instructions, F_LAD safety networks) and TIA's pin names; AI clients can also read LAD/FBD networks as boolean expressions and compare blocks visually.
  - **Hardware I/O reconciliation you can hand over:** Match rack/slot modules and order numbers against the PLC tag tables and get an Excel I/O list plus three ready-to-check conflict lists (address clashes, tags without hardware, channels without tags).
  - **Live interlock tracing on a simulator:** Read, by symbol, the conditions that gate a tag's writers from a running PLCSIM Advanced instance (optimized DB members included) to answer "why is this output off?" without touching a physical PLC.
- **Write PLC and HMI code in batches, checked before it reaches the project**
  - **All the usual engineering objects:** PLC blocks (SCL, LAD, FBD, DB, UDT, software units), watch and force tables, Classic HMI and WinCC Unified screens, hardware and subnets, project and global libraries, and Git / VCI version control.
  - **Check a directory before importing it:** `AuditEngineeringExports(preflight=true)` checks SCL syntax, SimaticML against the local PublicAPI schemas, duplicate block names and numbers, and the semantic rules; imports then run in the previewed, approved order (`PlanArtifactImportOrder` sorts declared dependencies) and compile as a separate step.
  - **Field hazards that compile cleanly:** Optional `semanticRules` catch timers and edge detectors in `Temp`, the same output driven by two coils, outputs shared between the main cycle and a cyclic interrupt, and `CASE` states with no way out.
  - **Reusable component libraries:** Keep your own library parts as component-library packages (SCL, S7DCL or SimaticML sources, or references to an installed global library) and choose which ones the AI may use. The Workbench **Libraries** page shows their pins and programs, keeps a list of blocks for the AI to prefer, and compares your blocks with them.
- **Commission without hardware**
  - **Built-in plant models (`plantModel`):** Drive PLCSIM Advanced test scenarios with digital feedback, one- or two-sensor cylinders, first-order lags, integrators and PROFIdrive drive handshakes, and inject or clear faults while the scenario runs.
  - **Scan-cycle recording and test reports:** Step by scan cycles, wait for tag conditions (`waitUntil`), record every change per cycle in single-step mode (one-scan pulses included), and export JUnit and FAT/SAT reports.
- **Retrofit and connect other systems**
  - **Address tables for non-optimized DBs:** Work out byte and bit offsets of standard-access global DBs and nested UDTs offline for SCADA, MES or third-party HMI links (64-bit types are not computed yet).
  - **Migration helpers:** Break down S7-300/400 STL/AWL control flow and address-register risks, compare block signatures, and flag Classic HMI (VBS-style) leftovers in WinCC Unified JavaScript.
- **Let an AI client do the work, under your control**
  - **Verified examples for the AI:** `FindTools` and `GetToolUsage` give the client verified, release-specific examples so it calls the right tool with the right parameters.
  - **Every write waits for you, unless you turned approval off:** Writes are previewed first, shown on a Workbench approval card with every value they will write, re-checked against the project before they run, reported stage by stage (`meta.stages`), and logged in a hash-chained audit trail. Passwords can stay in the Workbench (`workbench:<name>`, where `<name>` names the credential) instead of passing through the AI client.

![Workbench approval card for a pending write that deletes one block and imports another, with Reject and Approve buttons](docs/assets/workbench-approval.png)

## How it works

![AI MCP clients and the Workbench Project page share a FoundationHost session with an isolated version-matched PLC worker](docs/assets/architecture.svg)

Each TIA release has its own host, `runtime/v<key>/TiaMcp.FoundationHost.exe --release-key <key>` (`<key>` is the release key, such as `21`). It runs an isolated .NET Framework 4.8 PLC worker under `worker/`, compiled against that release's official Openness SDK. AI clients and the Workbench share the same session, approvals and audit log.

## Quick start

1. Install the matching Siemens TIA Portal release, Openness and licenses, and add your Windows account to the `Siemens TIA Openness` group.
2. Download the delivery ZIP and its `.sha256` file from [Releases](https://github.com/asckye/automation-engineering-workbench/releases), and extract the whole archive to a short, permanent folder that you can write to without administrator rights, not `C:\Program Files`.
3. Run `TiaOpenness.exe`. On the **Doctor** page, choose where your AI client runs and select **Set up**; it prepares everything and shows the address for the AI client. Step 4 does the same by hand.
4. On **MCP**, select your TIA Portal release and topology (**Local Direct** or **VM / Remote**), start the service and copy its address. Add the address to your AI client as an HTTP (Streamable HTTP) MCP server, without a key. The Workbench must stay open. [How to enter it (Chinese)](docs/getting-started/configuration.md#在-ai-客户端中填写地址).
5. Ask your AI client to work on the open project, or switch to **Project**, bind the project and PLC, and browse, export, import, compile and save yourself. Ready-to-copy prompts are in the [task guide (Chinese)](docs/guides/task-guide.zh-CN.md).

> [!IMPORTANT]
> Final releases are under **Latest**; betas and release candidates are marked **Pre-release**. GitHub's `Source code` archives contain no runtime binaries. The executables are unsigned, so Windows SmartScreen may warn on first launch. The package does not include Siemens TIA Portal assemblies; it loads Openness from your own TIA installation. For a downloaded release, use the documentation bundled inside its archive.

More help: the [beginner guide (Chinese)](docs/getting-started/beginners.zh-CN.md) covers VM file paths, PLC selection and a first SCL import. See also the [configuration guide](docs/getting-started/configuration.md), the [Claude Code plugin guide](docs/getting-started/plugin.md) and the [3.3 to 4.0 migration guide](docs/guides/migrate-3.3-to-4.0.md) (the 3.3 updater does not offer 4.x; install it side by side). Testing a pre-release on a real TIA Portal? Record results with the [beta tester checklist (Chinese)](docs/guides/beta-tester-checklist.md).

### Try it without TIA Portal

- Run `TiaOpenness.exe --mock --lang en` from the extracted folder to explore the AI call journal, **Doctor**, **Audit** and **Logs** with synthetic results; **Project**, **MCP** and **Prefs** are unavailable in mock mode.

## The desktop Workbench

One bilingual (English / Chinese) window, `TiaOpenness.exe`, with the pages **Project** (blocks and version control), **Agent** (pending approvals and the AI call journal), **MCP**, **Doctor**, **Audit**, **Logs** and **Libraries**, plus **Prefs** (settings and safety). Attach to an active AI session to review its work, or work on a project without any AI client.

## Safety model

1. **Preview first, then human approval:** writes and online writes run a read-only preview, wait for approval in the Workbench and are logged in a hash-chained audit trail (`data/logs/audit`).
2. **Stale-plan guard:** overwriting PLC blocks, UDTs or tag tables is refused with `PLAN_STALE` if the target changed since the preview.
3. **Passwords stay in the Workbench:** `workbench:<name>` references are filled in on the approval card and never pass through the AI client.
4. **Stage-by-stage results:** over 300 write tools report `write`, `readback`, `compile`, `save`, `download` and `behavior` separately in `meta.stages`; an `OUTCOME_UNKNOWN` write is never replayed automatically.
5. **Physical PLC isolation:** online writes need explicit IPv4 addresses and Workbench approval even when write approval is off; downloads to a physical PLC also need a physical-target confirmation.

Details and the current exceptions are in [write protection (Chinese)](docs/reference/capabilities.md#写入保护) and the [security model](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/security.md).

## Network and privacy

- **No telemetry:** the product has no analytics or crash reporting and does not call any AI service.
- **Automatic update check:** the first time the MCP page is shown or Settings is opened (normal startup does this) the Workbench asks `api.github.com`
  (falling back to the `github.com` release page) for the latest release. It sends only a request with the user agent `TiaMcpConfigurator/<version>`: GitHub sees your IP address and the installed version, and the check downloads nothing.
  Turn it off with **Settings** > **About & updates** > **Check for updates automatically**; **Check updates** then runs only when you select it.
  The default is on, so a fresh install sends one check before you can reach the switch. To avoid it, add the line `autoCheckUpdates=False` to `data\ui\ui.settings`
  (`%LOCALAPPDATA%\TiaOpennessStudio\ui.settings` when the bundle is read-only) before the first start, or block outbound access or stay offline for that start.
  If you create that file, also write `workbenchControlEnabled=true`, otherwise AI control of the Workbench UI is treated as off: a file without that line may be one that lost its end.
- **Proxies:** the update check, `CheckProductUpdate` and the S7 Web API use the system proxy, and in .NET 10 processes also `HTTP_PROXY`/`HTTPS_PROXY`;
  the updater (.NET Framework) uses only the Windows system proxy.
- **Everything else only on request:** S7, OPC UA, S7 Web API and TIA Portal online calls go to the addresses in the tool call;
  a stdio relay goes to the URL in its client configuration; `tia install-plc-tools` uses pip; the updater and `CheckProductUpdate` contact GitHub.
  An online target IPv4 allowlist in **Settings** limits the calls that carry a target address (an empty list refuses them all); it does not limit `ScanAccessibleDevices` or tools that use an existing TIA Portal online connection.
- **MCP HTTP:** runs only when you start the service in the Workbench or the host with `--transport http`. It has no key and no encryption, listens on `127.0.0.1` unless you choose another address,
  and accepts only loopback, private, link-local or CGNAT addresses. On `127.0.0.1` every program and user on the computer can reach it; on another address every device that can reach it can call tools,
  and change the project after your approval, or without asking if you turned approval off, so expose it only on a trusted LAN or a host-only VM network.
- **Your AI client:** tool results, such as block source, tags and live values, go to the MCP client you connect and are subject to its privacy terms.

Fully offline use, a read-only evaluation setup and release integrity are described in the [network and privacy guide (Chinese)](docs/guides/network-and-privacy.zh-CN.md).

## Supported TIA releases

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
| V21.1 (not verified on a real machine) | 509 | 106 |
<!-- generated:tool-counts:end -->

- **Lean model context:** every release defaults to the lite profile; use `FindTools` and `CallTool` for the full catalog, or pass `--profile full`. `--profile compact` lists only 27 core tools (below 40 KB) for small local models. Call `GetToolUsage(toolName, operation)` before unfamiliar operations for release-matched arguments, complete programming examples (`language` / `exampleId`) and result guidance.
- **Exact releases:** original V14 and V15 are not aliases for V14 SP1 and V15.1.
- **Runtimes:** the .NET 10 runtime for the Workbench and hosts is bundled in `runtime/dotnet`; the PLC workers use .NET Framework 4.8 (included in Windows 10 1903 and later).

See [version scope](docs/reference/version-tools.md) and [ecosystem tools](docs/reference/ecosystem-tools.md).

## Verification status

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

V21.1 (not verified on a real machine): not run, 509 registered tools.

Some cells use records from an older candidate, marked ᵒ in the full table.

[View the records for each tool](docs/reference/real-machine-status.md)
<!-- generated:real-machine-status:end -->

All nine runtimes and the Workbench build against the official SDKs; functional, protocol, API metadata and XML schema checks are recorded separately from real-project acceptance. New native acceptance stays **NOT RUN** unless noted, and a clean build does not guarantee every engineering action on every CPU or patch level. See [capabilities and limits](docs/reference/capabilities.md).

## Documentation and community

- [Documentation index](docs/README.md) · [Changelog](CHANGELOG.md) · [Third-party notices](docs/licenses/THIRD-PARTY-NOTICES.md)
- Report bugs and request features in [GitHub Issues](https://github.com/asckye/automation-engineering-workbench/issues).

## Development

`master` is the maintained branch; runtime binaries are release assets, not Git files. With the documented SDK layout and the pinned companion Python environment, run this from a clean checkout to build and package all nine releases with the version in `eng/msbuild/Version.props` (currently `4.6.5`):

```powershell
dotnet run --project eng/release -- prepare -Version 4.6.5 -BuildOnly -PublicApiRoot <SDK-root> -Python <python.exe>
```

`-BuildOnly` compiles and packages all nine releases without running the full validation gates or creating a publishable candidate.

### From source to release package

1. **Prerequisites:** Windows x64, Git, the .NET SDK selected by `global.json`, CPython 3.12.10 x64 for the bundled decoder, and the companion Python environment for PLC Tools
   (`TiaMcp_Output/ecosystem-python`, or pass `-CompanionPython`). Run `dotnet run --project eng/release -- get-bundled-dotnet` once; it downloads the .NET runtime archives and checks their pinned SHA-512.
   `prepare` restores packages only from the local NuGet cache; step 3 fills it.
2. **Siemens PublicAPI:** the SDK assemblies are not distributed with this repository or its releases. Copy the `PublicAPI` folders from your own licensed TIA Portal installations
   to `sdk/`, or pass their parent folder with `-PublicApiRoot`. All nine releases are required; `eng/msbuild/TiaReleases.props` lists the folder names.
3. **Check:** `dotnet run --project eng/release -- merge-check -All` builds and tests everything. `prepare` accepts only a passing record for the same commit and Git tree.
4. **Package:** `dotnet run --project eng/release -- prepare -Version <version> -NoDraftUpload` scans the NuGet dependencies for known vulnerabilities (not the bundled runtimes or vendored sources), rebuilds from the clean commit, checks the extracted ZIP and
   writes the ZIP, its `.sha256` and the SBOM (`.cdx.json`) to `bin-build/prepared/<version>/`. It runs on `master` or the matching `release/<version>` branch. On any other clean branch use `-BuildOnly`, which needs no check record and skips the scan and the package checks.
5. **Verify a download:** compare the ZIP with its `.sha256`, then with the SBOM. All three values must be equal:

   ```powershell
   $name = "<package name without extension>"
   (Get-FileHash "$name.zip" -Algorithm SHA256).Hash.ToLower()
   (Get-Content "$name.sha256").Split(" ")[0]
   (Get-Content "$name.cdx.json" -Raw | ConvertFrom-Json).metadata.component.hashes[0].content
   ```

   The SBOM is CycloneDX 1.5 JSON, available from 4.6 on, and works with any scanner that reads this format. It records the SHA-256 of each third-party file, and `manifest/multi-version-build.json` inside the ZIP records all files.

The executables are unsigned, and your own build has a different ZIP hash because the package records its build time.

[Build and validation](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/validation.md) · [Release workflow](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/release.md) · [Development progress](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/plan/progress.md) · [Runtime layout](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/standards/design.md#3-运行时布局)

## Star history

[![Star history chart for asckye/automation-engineering-workbench](https://api.star-history.com/svg?repos=asckye/automation-engineering-workbench&type=Date)](https://star-history.com/#asckye/automation-engineering-workbench&Date)

## Origin, license and trademarks

Automation Engineering Workbench was originally derived from the MIT-licensed [bulaofen0036-coder/TIA_Portal_Openness_MCP](https://github.com/bulaofen0036-coder/TIA_Portal_Openness_MCP) and is now developed independently by asckye. The original copyright notice is retained in [LICENSE](LICENSE); provenance details are in [NOTICE](NOTICE.md).

Formerly named **TIA Portal Openness MCP**. The executable `TiaOpenness.exe`, the Claude Code plugin ID `tia-portal-openness-mcp` and the MCP server name `tia-portal` keep their names so existing configurations continue to work, and GitHub redirects old repository links.

TIA Portal, SIMATIC, STEP 7, WinCC, and Openness are trademarks of Siemens AG; this project is not affiliated with or endorsed by Siemens.
