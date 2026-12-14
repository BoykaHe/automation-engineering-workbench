# Core security library

Status: Current · Last checked: 2026-12-06, master `6e107b4c`

`TiaMcp.Core.Security` (net48 and net10.0) holds the dependency-free security primitives: sensitive-name vocabulary ([SensitiveNames](SensitiveNames.cs)), caller identity ([ActorScope](ActorScope.cs)), the journal file lock ([JournalFileLock](JournalFileLock.cs)), local pipe access control ([LocalPipeSecurity](LocalPipeSecurity.cs), [OperatorPipe](OperatorPipe.cs)) and HTTP endpoint and proxy policy ([HttpEndpoint](HttpEndpoint.cs), [RemoteProxyPolicy](RemoteProxyPolicy.cs)).
[PathContainment](PathContainment.cs) compares normalized file-system paths at directory boundaries. Callers select the case comparison and can also accept an exact root match. A directory prefix already ending in a separator retains that separator. Each caller handles normalization, drive and UNC restrictions, missing files and link traversal.

[Adapters.Contracts](../../Openness/Adapters.Contracts/TiaMcp.Adapters.Contracts.csproj) references the library for adapters and PLC workers. Core Protocol, Logic, Workbench Core, the Workbench app, FoundationHost and the test harness also reference it directly.

The standalone [PluginLauncher](../../Tooling/PluginLauncher/TiaMcp.PluginLauncher.csproj), [Updater](../../Tooling/Updater/TiaMcp.Updater.csproj) and [Updater tests](../../../tests/Tooling/TiaMcp.Updater.Tests/TiaMcp.Updater.Tests.csproj) compile a linked copy of `PathContainment.cs`. [WriteGuard](../../Tooling/WriteGuard/TiaMcp.WriteGuard.csproj) links `SensitiveNames.cs`. The [VCI export fixture](../../../tests/Openness/TiaMcp.VciExport.Net48.Tests/TiaMcp.VciExport.Net48.Tests.csproj) links both files.

The library has no project references and must stay JSON-free and Openness-free: its build rejects Siemens and JSON references, and `check-adapter-boundary` scans its sources.
