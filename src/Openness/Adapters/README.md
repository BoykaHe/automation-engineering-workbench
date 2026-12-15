# Release adapters and PLC workers

Status: Current · Last checked: 2026-12-09, ARCH-4E-3

All nine releases (`14sp1`, `15.1`, `16`, `17`, `18`, `19`, `20`, `21`, `21.1`) use FoundationHost and a PLC worker per MCP session. Each worker loads its matching adapter. The public profile is `plc-foundation`, with a lite catalog by default and a full roster available on every release. Native calls run on STA for V14 SP1–V19 and MTA for V20/V21; changing that thread model remains planned work.

Native implementations live in [Native](Native), API-independent DTOs and interfaces in [Adapters.Contracts](../Adapters.Contracts), and source selection in [Adapter.Sources.props](build/Adapter.Sources.props): one explicit file list with one labelled `ItemGroup` per `Native/<Domain>` folder (Collaboration, Engineering, Hardware, Hmi, Libraries, Online, Optional, Options, Plc, Reflection, Safety, Security, Session, Vci), then Policy, Session and the other source roots, and the adapter-only version symbols. One project, [TiaMcp.Adapter.csproj](TiaMcp.Adapter.csproj), builds every release: `TiaReleaseKey` selects the release (default `21`) and the assembly is `TiaMcp.Adapter.<key>.dll` under `artifacts/bin/TiaMcp.Adapter.<key>/<debug|release>/`; the release matrix [TiaReleases.props](../../../eng/msbuild/TiaReleases.props) supplies that release's framework, SDK folder and exact Siemens modules with their identities, and [Adapter.Common.props](build/Adapter.Common.props) supplies shared build settings. The version feature symbols come from [TiaFeatures.props](../../../eng/msbuild/TiaFeatures.props).

## Layout

[Native](Native) and [Policy](Policy) hold allowlisted sources only: each file is exactly one `AdapterSource` item in the group of its folder, and the eight domain primitives carry `Primitive="true"`; `AdapterSourceClosureTests`, `ReadOnlySourceContracts` and `AdapterProjectSources` enforce this. [Session](Session) holds `AdapterRoot.WorkerSession.cs`, also an `AdapterSource` item; [Diagnostics](Diagnostics) holds engine parts that the adapter build compiles through explicit, ordered `Compile` items in [Adapter.Sources.props](build/Adapter.Sources.props). Namespaces and type names in these parts stay as they are, because the native-call weaver keys on them.

## Build and validation

From a clean checkout, `prepare -BuildOnly` builds and packages all nine releases. Match `-Version` to `eng/msbuild/Version.props` and supply the local licensed SDK root and pinned decoder Python required by the [release manual](../../../docs/manuals/release.md):

```powershell
dotnet run --project eng/release -- prepare -Version <version> -BuildOnly -PublicApiRoot <eight-version-sdk-root> -Python <absolute-python.exe>
```

One traversal, [TiaReleases.proj](../../../eng/msbuild/TiaReleases.proj), builds the adapter project and then the worker project once per release key in one MSBuild graph. `merge-check` and `prepare` use it. Its rows do not build project references, so build the shared projects (`PrepareBuild.SharedProjects`) in Release first:

```powershell
foreach ($p in 'eng/native-call-weaver/NativeCallWeaver.csproj', 'src/Core/Security/TiaMcp.Core.Security.csproj',
    'src/Openness/Adapters.Contracts/TiaMcp.Adapters.Contracts.csproj', 'src/Channels/WorkerChannel/TiaMcp.WorkerChannel.csproj',
    'src/Channels/OnlineChannels/Simulation/TiaMcp.PlcSimAdvanced.csproj') { dotnet build $p -c Release }
dotnet msbuild eng/msbuild/TiaReleases.proj -t:Restore -p:TiaPublicApiRoot=<eight-version-sdk-root>
dotnet msbuild eng/msbuild/TiaReleases.proj -t:Build -m -p:TiaPublicApiRoot=<eight-version-sdk-root>
```

One release of the adapter can be built against its exact SDK, for example:

```powershell
dotnet build eng/native-call-weaver/NativeCallWeaver.csproj -c Debug
dotnet build src/Openness/Adapters/TiaMcp.Adapter.csproj -c Debug -p:TiaReleaseKey=20 -p:SiemensEngineeringDirectory="C:/authorized-sdk/TIA_V20_PublicAPI/V20"
```

Adapters and PLC workers target .NET Framework 4.8. Siemens references are non-copy-local. Adapter compilation invokes the native-call weaver and verifies coverage; `prepare` also verifies the copied adapter in each worker output. Missing instrumentation or coverage failures stop the build.

The host merge gate is `merge-check`, with a manual `merge-check -All` before each release candidate. Full `prepare` builds, packages and checks the extracted ZIP, seals the candidate and uploads a private draft. It does not run registered suites; `publish-prepared` publishes after maintainer confirmation. There is no nightly. Follow [validation](../../../docs/manuals/validation.md) for suite names and current count gates; Codex runs only affected Debug projects and test classes in its sandbox.

## Input regression checks

The retained SDK input and worker isolation checks can also be invoked directly:

```powershell
dotnet run src/Openness/Adapters/build/Test-AdapterInputs.cs -- --source-root src --public-api-root <eight-version-sdk-root> --evidence-directory <output>
dotnet run src/Openness/Adapters/build/Test-WorkerIsolation.cs -- --evidence-directory <output> --native-call-weaver <weaver.dll>
dotnet run --project eng/release -- test-suites -Suite adapter-diagnostics
```

The `adapter-diagnostics` suite needs the eight compiled worker/adapter inputs in the Release worker folders `artifacts/bin/TiaMcp.PlcWorker.<key>/release` (worker executable and copied adapter; build `eng/msbuild/TiaReleases.proj` first), even though its own runtime has no Siemens references; it takes the expected Siemens modules and identities from `eng/msbuild/TiaReleases.props`. These are offline checks; they do not prove actual TIA import, export, compilation or cleanup behavior.

## Retired Studio path

The Workbench uses only the MCP operator session; there is no Studio bridge or Studio adapter project (deleted in ARCH-2B-1). The Studio-native sources (`Native/Studio/`, `StudioAdapter`) and `Policy/StudioThreadGuard.cs`, which were still compiled into the eight Foundation adapters without a production caller, were retired in ARCH-4D-5s. Studio Core's switch-only adapter path and the `TiaSharedAdapterPaths` switch were removed in ARCH-2B-2.

See the [architecture](../../../docs/standards/design.md) and [real-machine ledger](../../../docs/reference/real-machine-ledger.md) for current ownership and pending native acceptance. Historical migration counts and comparisons do not establish acceptance of the current build.
