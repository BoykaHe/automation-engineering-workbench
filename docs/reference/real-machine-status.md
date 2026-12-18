# Real-machine tool status

| Symbol | Meaning |
|---|---|
| ✅ | Passed |
| ⛔ | Refused by design |
| ⚠ | LOW finding |
| ❌ | HIGH or MEDIUM failure |
| · | Not run, skipped or blocked |
| — | Not registered |
| ᵒ | Older candidate |

Each cell uses the worst result on the newest candidate with an executed call. The combined column shows the worst recorded release.
Candidate order uses the first run of each commit. A superscript ᵒ marks evidence carried forward from an earlier commit.

## Release summary

| TIA release | Registered | Calling the Siemens API | With records | All succeeded | With failures | Last candidate | Run date (UTC) |
|---|---:|---:|---:|---:|---:|---|---|
| V14 SP1 | 292 | 194 | 286 | 170 | 3 | 039436e3 | 2026-11-26 |
| V15.1 | 333 | 235 | 326 | 197 | 4 | 039436e3 | 2026-11-26 |
| V16 | 359 | 261 | 350 | 206 | 37 | 039436e3 | 2026-11-26 |
| V17 | 382 | 283 | 374 | 221 | 26 | 039436e3 | 2026-11-26 |
| V18 | 407 | 307 | 398 | 227 | 32 | 039436e3 | 2026-11-26 |
| V19 | 483 | 375 | 476 | 293 | 35 | 039436e3 | 2026-11-26 |
| V20 | 504 | 386 | 497 | 295 | 58 | 039436e3 | 2026-11-26 |
| V21 | 523 | 399 | 519 | 316 | 67 | 5fbf8d0c | 2026-12-04 |

V21.1 (not verified on a real machine): not run, 510 registered tools.

The API count includes only explicit foundation and worker entries in ToolExecution. Tools without an entry are excluded from that count.
With records counts tools with an executed call.
All succeeded counts clean passes. With failures counts failed and known issues, including LOW failures.

## Tools

| Tool | Type | V14 SP1 | V15.1 | V16 | V17 | V18 | V19 | V20 | V21 | V21.1 | Combined |
|---|---|---|---|---|---|---|---|---|---|---|---|
| AnalyzeGlobalLibraryPackage | OFFLINE | ✅ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| AnalyzeHmiTemplateReference | OFFLINE | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | ✅ᵒ | · | ⚠ |
| AnalyzePlcCrossReferences | READ | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | · | ⚠ |
| AnalyzePlcIoList | READ | · | · | · | · | · | · | · | ✅ | · | ✅ |
| AnalyzePlcReferences | OFFLINE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ | · | ⛔ |
| AnalyzePlcSclSource | OFFLINE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| AnalyzeUnifiedHmiTemplateLayout | OFFLINE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ApplyGenerationPlan | WRITE | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| ApplyToolBatch | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ | ✅ | ✅ᵒ | · | ⛔ |
| ApplyUnifiedHmiLayout | WRITE | — | — | — | — | — | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ApplyUnifiedHmiScreenDesign | WRITE | — | — | — | — | — | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ApplyUnifiedHmiTheme | WRITE | — | — | — | — | — | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ArchiveSavedProject | FILE | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| AttachDeviceNodeToSubnet | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| AttachOpenProject | SESSION | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ᵒ | · | ✅ |
| AuditEngineeringExports | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| BindUnifiedHmiButtonPressedTag | WRITE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| BindUnifiedHmiTagDynamization | WRITE | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| BuildAndImportPlcArtifact | WRITE | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| BuildClassicHmiMinimalPackage | OFFLINE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| BuildClassicHmiScreen | OFFLINE | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| BuildClassicHmiTagTable | OFFLINE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| BuildDeviceAmlDocument | OFFLINE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| BuildFlgNetCall | OFFLINE | — | — | — | — | — | — | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| BuildPlcAliasAlarmLad | OFFLINE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| BuildPlcFbBlock | OFFLINE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| BuildPlcFcBlock | OFFLINE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| BuildPlcGlobalDb | OFFLINE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| BuildPlcLadFcBlock | OFFLINE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| BuildPlcPlantModel | OFFLINE | · | · | · | · | · | · | · | · | · | · |
| BuildPlcSymbolManifestFromPath | OFFLINE | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ | ✅ | ✅ᵒ | · | ⛔ |
| BuildPlcTagTable | OFFLINE | — | — | — | — | — | — | ✅ᵒ | ✅ᵒ | · | ✅ |
| BuildPlcUdt | OFFLINE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| BuildProjectScaffold | WRITE | ✅ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⚠ |
| BuildReleaseDiagnosticReport | OFFLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| BuildReleaseHandoffArtifacts | FILE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| BuildReleaseManifest | OFFLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| BuildReleaseRunbook | OFFLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| BuildStructuredText | OFFLINE | — | — | — | — | — | — | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| BuildUnifiedHmiButtonActionScript | OFFLINE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| BuildUnifiedHmiLayoutDesign | OFFLINE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| BuildUnifiedHmiTemplateApplyDesign | OFFLINE | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| BuildUnifiedHmiTemplateApplyDesignManifest | OFFLINE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| BuildUnifiedHmiThemeDesign | OFFLINE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| CallTool | SESSION | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| CheckDownloadReadiness | READ | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| CheckLibraryUpdates | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| CheckProductUpdate | SESSION | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| CleanupStagedImportFiles | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ClearExportHandles | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| CloseProject | SESSION | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ | · | ⛔ |
| CompareLibraries | READ | — | — | — | — | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| CompareLibraryObjects | READ | — | — | — | — | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| ComparePlcBlockDocuments | READ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ⛔ᵒ | · | ⛔ |
| ComparePlcBlockWithLibrary | READ | · | · | · | · | · | · | · | · | · | · |
| CompareProjects | READ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| CompareSoftwareToOnline | ONLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| CompareUnifiedGraphicSelections | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| CompileDevice | EXECUTE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ | · | ⛔ |
| CompileHmiDiagnostics | EXECUTE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| CompilePlcDiagnostics | EXECUTE | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| CompilePlcSoftware | EXECUTE | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | · | ✅ |
| ConfigureMotionHardwareConnection | WRITE | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ConnectDeviceNodesToProfinetSubnet | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ | · | ⛔ |
| ConnectIsolatedPortal | SESSION | ·ᵒ | ·ᵒ | ❌ᵒ | ·ᵒ | ·ᵒ | ✅ᵒ | ·ᵒ | ⛔ | · | ❌ |
| ConnectOnlinePlc | ONLINE | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ConnectPortal | SESSION | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ᵒ | · | ✅ |
| ConnectProjectToWorkspace | WRITE | — | — | ⛔ | ⛔ | ⚠ | ⛔ | ⛔ | ⚠ᵒ | · | ⚠ |
| ConvertEngineeringTable | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| CreateDevice | WRITE | ⚠ᵒ | ✅ | ✅ | ✅ | ⚠ | ✅ | ⚠ | ⚠ᵒ | · | ⚠ |
| CreateGsdDevice | WRITE | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| CreateHardwareCatalogDevice | WRITE | — | — | — | — | ✅ᵒ | ⚠ | ⚠ | ⚠ᵒ | · | ⚠ |
| CreateHardwareDevice | WRITE | — | — | — | — | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ | · | ⛔ |
| CreateLibraryMasterCopy | WRITE | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| CreatePlcBlockGroup | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| CreatePlcInstanceDb | WRITE | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| CreatePlcTag | WRITE | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | · | ✅ |
| CreatePlcTagTable | WRITE | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | · | ✅ |
| CreatePlcTypeGroup | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| CreatePlcUserConstant | WRITE | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| CreateProject | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ | · | ⛔ |
| CreateVersionControlWorkspace | WRITE | — | — | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ᵒ | · | ✅ |
| DecodePlcSimaticMl | OFFLINE | — | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| DeleteEmptyPlcBlockGroup | WRITE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| DeleteEmptyUnifiedHmiScreenGroup | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| DeleteExportHandle | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| DeleteHmiTag | WRITE | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| DeletePlcBlock | WRITE | ✅ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ | ✅ᵒ | · | ✅ |
| DeletePlcExternalSource | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| DeletePlcTagTable | WRITE | ✅ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| DeletePlcType | WRITE | ✅ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| DeleteUnifiedHmiButtonEvent | WRITE | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| DeleteUnifiedHmiDynamization | WRITE | — | — | — | — | — | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| DescribeHmiScreen | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| DescribeHmiScreenItem | READ | — | — | — | — | — | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| DescribeHmiSoftware | READ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| DescribeHmiTag | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| DescribeHmiTagTable | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| DescribeObject | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| DescribeObjectProperty | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| DescribePlcBlockLogic | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| DescribeService | READ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| DescribeStandardPackage | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| DescribeUnifiedHmiButtonEventScript | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| DescribeUnifiedScreenItemType | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| DisconnectOnlinePlc | ONLINE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| DisconnectOnlinePlcs | ONLINE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| DisconnectPortal | SESSION | ✅ᵒ | ✅ᵒ | ✅ᵒ | ·ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ | · | ⛔ |
| DownloadPlc | ONLINE-WRITE | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ❌ | · | ❌ |
| DownloadPlcToFolder | FILE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| EnsureOpennessUserGroup | SESSION | ✅ᵒ | ✅ᵒ | ·ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| EnsureSubnet | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| EnsureUnifiedHmiButtonAction | WRITE | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| EnsureUnifiedHmiButtonEventHandler | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| EnsureUnifiedHmiConnection | WRITE | — | — | — | — | — | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| EnsureUnifiedHmiDynamization | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| EnsureUnifiedHmiScreen | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| EnsureUnifiedHmiScreenItem | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| EnsureUnifiedHmiTag | WRITE | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| EnsureUnifiedHmiTagTable | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ExchangeCfcCharts | WRITE | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | — | ⚠ |
| ExchangeMotionCamData | WRITE | — | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⚠ |
| ExchangePlcAlarmTextLists | WRITE | — | — | ·ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ExchangePlcSupervisions | WRITE | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ExchangeSystemDiagnosticsSettings | FILE | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| ExchangeTestSuiteCase | WRITE | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | ⛔ |
| ExchangeUnifiedScriptModules | FILE | — | — | — | — | — | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ExchangeUnifiedTags | FILE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| ExportAlarmClasses | FILE | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ExportAlarmInstanceTexts | FILE | — | — | — | ⛔ᵒ | ·ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ExportAlarmTextLists | FILE | — | — | — | ⛔ᵒ | ·ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| ExportDeviceAml | FILE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ❌ | ⛔ | ❌ᵒ | · | ❌ |
| ExportHmiConnection | FILE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| ExportHmiProgram | FILE | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ExportHmiScreen | FILE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| ExportHmiTagTable | FILE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ExportOpcUaInterface | FILE | — | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ExportPlcBlock | FILE | ✅ | ✅ | ✅ | ⛔ | ✅ | ⛔ | ✅ | ⛔ᵒ | · | ⛔ |
| ExportPlcBlockDocuments | FILE | — | — | — | — | — | — | ⛔ | ✅ | · | ⛔ |
| ExportPlcBlocks | FILE | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ | · | ⛔ |
| ExportPlcBlocksDocuments | FILE | — | — | — | — | — | — | ⛔ | ✅ᵒ | · | ⛔ |
| ExportPlcProDiagInfo | FILE | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| ExportPlcTagTable | FILE | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ExportPlcTagTables | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| ExportPlcTestReport | FILE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ExportPlcType | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ExportPlcTypes | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ExportPlcWatchTable | FILE | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ExportPlcWatchTablesToDirectory | FILE | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| ExportProjectTexts | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ExportSafetyPrintout | FILE | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ExportScadaData | FILE | — | — | — | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | — | — | ⚠ |
| ExportTechnologyObject | FILE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| ExportTechnologyObjectsToDirectory | FILE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| ExportUnifiedEngineeringList | FILE | — | — | — | — | — | — | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ExtractComponentLibrary | FILE | · | · | · | · | · | · | · | · | · | · |
| ExtractPlcBlockMetrics | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | · | ⚠ |
| FindTools | READ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| GenerateAcceptanceReport | FILE | ✅ᵒ | ✅ᵒ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ᵒ | · | ✅ |
| GenerateBlocksFromExternalSource | WRITE | ✅ | ⛔ | ⛔ | ⛔ | ⛔ | ⛔ | ⛔ | ✅ | · | ⛔ |
| GenerateErrorReport | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GenerateOpcUaModelledInterface | FILE | — | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| GeneratePlcDocumentation | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| GeneratePlcLoadableFile | FILE | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| GeneratePlcSourceFromBlocks | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| GenerateSivarc | WRITE | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ·ᵒ | ❌ᵒ | ⛔ᵒ | · | ❌ |
| GetApprovalStatus | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetCallResult | READ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⚠ | · | ⚠ |
| GetClassicHmiGlobalization | READ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| GetClassicHmiScreenTree | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⚠ |
| GetDccObject | READ | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | ⛔ |
| GetDeviceAddressing | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ | · | ✅ |
| GetDeviceAttributes | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetDeviceInfo | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetDeviceIpAddress | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetDeviceItemInfo | READ | ✅ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| GetDeviceItemIoAddresses | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetDeviceItemNetworkInfo | READ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| GetDeviceItemTree | READ | ✅ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⚠ |
| GetDevicePlugLocations | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetDriveParameters | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | ✅ᵒ | · | ⚠ |
| GetEnvironmentDiagnostics | SESSION | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetExportContent | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetGenerationRun | READ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| GetHardwareFeatures | READ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| GetHmiProgramInfo | READ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| GetHmiScreenSnapshot | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | · | ⚠ |
| GetLibraryOverview | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ | ✅ᵒ | · | ✅ |
| GetLibraryType | READ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| GetMotionAxisConfiguration | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| GetNativeInvocationLog | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetObjectIdentifier | READ | — | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| GetObjectProperty | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetOnlineDriveParameters | ONLINE | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| GetOnlineState | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetOpcUaAccessControl | READ | — | — | — | — | — | — | — | ⚠ᵒ | · | ⚠ |
| GetOpennessCompatibility | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetOpennessGuidance | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| GetOpennessWorkerStatus | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetPlcBlockEditCapabilities | READ | ✅ | ✅ᵒ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ᵒ | · | ✅ |
| GetPlcBlockFingerprints | ONLINE | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| GetPlcBlockHierarchy | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetPlcBlockInfo | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| GetPlcBlockScopes | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetPlcChecksums | READ | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetPlcCrossReferences | READ | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| GetPlcLiveValuesOpcUa | ONLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⚠ |
| GetPlcLiveValuesS7 | ONLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| GetPlcObjectFingerprints | READ | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetPlcOpcUaConfiguration | READ | — | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| GetPlcPutGetAccess | READ | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| GetPlcRunStateS7 | ONLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| GetPlcSimAdvancedTags | ONLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| GetPlcTagTableConstants | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetPlcTypeInfo | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetPlcWatchTableCurrentValuesReadOnly | READ | — | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| GetPlcWebDiagnostics | ONLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| GetPlcWebVars | ONLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| GetPortalConnectionReadiness | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetPortalInfo | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetProjectInfo | READ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| GetProjectProtection | READ | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetProjectSettings | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetProjectTopology | READ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| GetProjectTree | READ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ᵒ | · | ✅ |
| GetProjectUserManagement | READ | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| GetSafetyBlockSignatures | READ | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetSessionState | SESSION | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | · | ✅ |
| GetSivarcRuleTree | READ | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetSoftwareInfo | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetSoftwareTree | READ | ✅ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| GetTechnologyObjectTree | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetToolUsage | READ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ | · | ⚠ |
| GetUnifiedAlarmCommon | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetUnifiedAuditSettings | READ | — | — | — | — | — | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| GetUnifiedCrossReferences | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetUnifiedFaceplateInstance | READ | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| GetUnifiedGlobalScript | READ | — | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| GetUnifiedGraphicSelection | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetUnifiedHmiButtonEvent | READ | — | — | — | — | — | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| GetUnifiedHmiDynamization | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetUnifiedHmiTexts | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetUnifiedLibraryType | READ | — | — | — | — | — | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| GetUnifiedObjectEvents | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetUnifiedObjectProperties | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| GetUnifiedPlantObject | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| GetUnifiedRuntimeAlarms | ONLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| GetUnifiedRuntimeSettings | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| GetUnifiedRuntimeTags | ONLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| GetUnifiedScreenBranch | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| GetV21EcosystemCatalog | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetVersionControlStatus | READ | — | — | ✅ | ⚠ | ✅ | ✅ | ✅ | ✅ᵒ | · | ⚠ |
| GetWorkbenchSelection | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| GetWorkbenchState | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ImportAlarmClasses | WRITE | — | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ImportAlarmTextLists | WRITE | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ImportDeviceAml | WRITE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ❌ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ❌ |
| ImportHmiConnection | WRITE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ImportHmiScreen | WRITE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ❌ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ❌ |
| ImportHmiScreensFromDirectory | WRITE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ImportHmiTagTable | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ImportHmiTagTablesFromDirectory | WRITE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| ImportLibraryTypeDocuments | WRITE | — | — | — | — | — | — | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| ImportMasterCopyFromGlobalLibrary | WRITE | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ImportOpcUaInterface | WRITE | — | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ImportPlcAlarmInstanceTexts | WRITE | — | — | ·ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ImportPlcBlock | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| ImportPlcBlockDocuments | WRITE | — | — | — | — | — | — | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ImportPlcBlockVerified | WRITE | ⛔ | ⛔ | ⛔ | ⛔ | ⛔ | ⛔ | ⛔ | ⛔ᵒ | · | ⛔ |
| ImportPlcBlocksDocuments | WRITE | — | — | — | — | — | — | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ImportPlcBlocksFromDirectory | WRITE | ✅ | ✅ | ✅ | ✅ | ✅ | ⛔ | ✅ | ✅ᵒ | · | ⛔ |
| ImportPlcExternalSource | WRITE | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | · | ✅ |
| ImportPlcProgramFromDirectory | WRITE | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| ImportPlcTagTable | WRITE | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ImportPlcTagTablesFromDirectory | WRITE | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ImportPlcType | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ImportPlcWatchTableOffline | WRITE | — | ✅ | ✅ | ✅ | ⛔ | ✅ | ✅ | ✅ᵒ | · | ⛔ |
| ImportProjectTexts | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ImportSinumerikAlarmTexts | WRITE | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | — | ⛔ |
| ImportTechnologyObject | WRITE | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ImportTechnologyObjectsFromDirectory | WRITE | — | — | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ImportUnifiedEngineeringList | WRITE | — | — | — | — | — | — | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| ImportUnifiedOpcUaAlarms | WRITE | — | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| InitializeEnvironment | SESSION | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| InitializeSimotionScripting | WRITE | ✅ᵒ | ✅ᵒ | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | — | — | ✅ |
| InspectSimaticSdCompatibility | READ | — | — | — | — | — | — | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| InstantiatePlcTemplates | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| InvokeObject | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| InvokeService | WRITE | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| InvokeUnifiedOpenPipe | ONLINE-WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⚠ |
| ListClassicHmiFaceplates | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListClassicHmiScripts | READ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ListCommunicationConnections | READ | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| ListDccCharts | READ | — | — | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | ⚠ |
| ListDeviceItemChannels | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListDevices | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListDriveObjects | READ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| ListExportHandles | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListHmiConnections | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ListHmiScreenPaths | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ListHmiScreens | READ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ListHmiTagTables | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ListHmiTags | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ListIoSystems | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListNetworkDomains | READ | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ListObjectChildren | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListPlcBlocks | READ | ✅ | ✅ | ✅ | ✅ | ✅ᵒ | ✅ | ✅ | ✅ᵒ | · | ✅ |
| ListPlcExternalSources | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListPlcForceTables | READ | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListPlcSimAdvancedInstances | ONLINE | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ListPlcSoftwareUnits | READ | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListPlcSystemConstants | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListPlcSystemGroups | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListPlcTagTables | READ | ✅ᵒ | ✅ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListPlcTags | READ | ✅ | ✅ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListPlcTypes | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListPlcUserConstants | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListPlcWatchTables | READ | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListPortalProcessProjects | SESSION | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ᵒ | · | ✅ |
| ListSafetyActivationTests | READ | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| ListSivarcBlockDefinitions | READ | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| ListSivarcRules | READ | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| ListStagedImportFiles | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListStandardPackages | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListTechnologyObjects | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| ListTestSuiteCases | READ | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | — | ✅ |
| ListToolCategories | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListTransferAreas | READ | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListTransferRoutes | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ | · | ✅ |
| ListUnifiedEngineeringObjects | READ | — | — | — | — | — | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| ListUnifiedGlobalScripts | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListUnifiedHmiApiTypes | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListUnifiedLibraryFolderEntries | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListUnifiedTagDefinitions | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ListVersionControlWorkspaces | READ | — | — | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ᵒ | · | ✅ |
| ManageClassicHmiCycle | WRITE | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ManageClassicHmiFolder | WRITE | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ManageClassicHmiGraphic | WRITE | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ManageClassicHmiScreenObject | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⚠ |
| ManageClassicHmiScript | WRITE | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⚠ |
| ManageClassicHmiTextGraphicList | WRITE | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManageCommunicationConnection | WRITE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| ManageDcbLibraries | WRITE | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | ⛔ |
| ManageDccBlock | WRITE | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | ⛔ |
| ManageDccChart | WRITE | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | ⛔ |
| ManageDccChartInterface | WRITE | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | ⛔ |
| ManageDccChartPartition | WRITE | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | ⛔ |
| ManageDccPin | WRITE | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | ⛔ |
| ManageDeviceServiceObjects | WRITE | — | — | — | — | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| ManageDeviceUserGroup | WRITE | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManageDeviceUsers | WRITE | — | — | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⚠ |
| ManageDriveFunctions | WRITE | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ManageDriveHardwareModule | WRITE | — | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManageDriveSafetyAcceptanceTest | WRITE | — | — | — | — | — | — | — | ⚠ᵒ | · | ⚠ |
| ManageDriveSecurity | WRITE | — | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManageDriveTelegrams | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ManageGenerationArtifacts | FILE | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ManageGlobalLibrary | WRITE | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ManageHardwareObject | WRITE | ⛔ᵒ | ✅ | ✅ | ✅ | ✅ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ManageHardwareUtilities | FILE | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ManageIoSystem | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ | · | ⛔ |
| ManageLibraryFolder | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ManageLibraryMasterCopy | WRITE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| ManageLibraryType | WRITE | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ⛔ᵒ | · | ⚠ |
| ManageLibraryTypeVersion | WRITE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ManageMachineDescription | FILE | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| ManageMotionAxis | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManageMultiuserSession | WRITE | — | — | — | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ManageNetworkDomain | WRITE | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ManageOnlineDriveFunctions | ONLINE-WRITE | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManageOpcUaAccessControl | WRITE | — | — | — | — | — | — | — | ⚠ᵒ | · | ⚠ |
| ManageOpcUaInterface | WRITE | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ManagePasswordPolicy | WRITE | — | — | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ManagePlcAlarmTextList | WRITE | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ManagePlcBlockDocuments | WRITE | — | — | — | — | — | — | ⛔ | ⛔ | · | ⛔ |
| ManagePlcBlockProtection | WRITE | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| ManagePlcBlockWriteProtection | WRITE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| ManagePlcCertificate | WRITE | — | — | ⚠ᵒ | ❌ | ❌ | ❌ | ❌ | ❌ᵒ | · | ❌ |
| ManagePlcDataBlockSnapshot | ONLINE-WRITE | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| ManagePlcDocuments | WRITE | — | — | — | — | — | — | ✅ᵒ | ✅ᵒ | · | ✅ |
| ManagePlcExternalSources | WRITE | ✅ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ManagePlcGitRepository | FILE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManagePlcProtection | WRITE | — | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ | · | ⛔ |
| ManagePlcSafety | WRITE | — | — | — | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ManagePlcSimAdvancedInstance | ONLINE-WRITE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ | · | ⛔ |
| ManagePlcSoftwareUnit | WRITE | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManagePlcSupervision | WRITE | — | — | — | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| ManagePlcTableEntries | WRITE | — | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ | · | ⚠ |
| ManagePlcTagDefinition | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| ManagePlcTestLibrary | FILE | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ManagePlcUserGroup | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ManagePortInterconnection | WRITE | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ManageProjectCompilationSettings | WRITE | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ManageProjectLanguage | WRITE | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ManageProjectUserManagement | WRITE | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ManageSafetyActivationTest | WRITE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| ManageSafetyActivationTestGroup | WRITE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| ManageSafetyFunction | WRITE | — | — | — | — | — | — | — | ⚠ᵒ | · | ⚠ |
| ManageSafetyFunctionCondition | WRITE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| ManageSafetyGlobalSettings | WRITE | — | — | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ManageSinumerikArchive | WRITE | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | — | ⛔ |
| ManageSinumerikSafetyMode | WRITE | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | — | ⛔ |
| ManageSivarcBlockDefinition | WRITE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| ManageSivarcRule | WRITE | — | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| ManageSivarcRuleContainer | WRITE | — | — | — | — | ✅ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ManageSivarcScreenLayout | WRITE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| ManageSivarcTableRule | WRITE | — | — | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ManageStandardPackage | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ManageStartdriveParameter | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| ManageSyslogServers | WRITE | — | — | — | — | — | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| ManageTeamcenterConnection | WRITE | — | — | — | — | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ManageTeamcenterDataset | WRITE | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManageTeamcenterWorkflow | WRITE | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManageTechnologyExtensions | WRITE | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManageTechnologyObject | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManageTestSuiteCase | WRITE | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | ⛔ |
| ManageTransferArea | WRITE | — | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⚠ |
| ManageUmcUsers | WRITE | — | — | — | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| ManageUnifiedCwcPackage | FILE | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ManageUnifiedDynamization | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ManageUnifiedEngineeringObject | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| ManageUnifiedEvent | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| ManageUnifiedHmiGroup | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ManageUnifiedListEntries | WRITE | — | — | — | — | — | — | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| ManageUnifiedLoggingTag | WRITE | — | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ManageUnifiedObjectParts | WRITE | — | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ManageUnifiedOpcUaAlarmType | WRITE | — | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ❌ᵒ | · | ❌ |
| ManageUnifiedPlantNode | WRITE | — | — | — | — | — | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| ManageUnifiedScreenItem | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| ManageUnifiedScreenLayout | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ManageWatchForceTableWebAccess | WRITE | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| MonitorPlcWatchTableS7 | ONLINE | — | ✅ | ✅ | ⛔ | ⛔ | ⛔ | ⛔ | ⛔ᵒ | · | ⛔ |
| MovePlcBlockToGroup | WRITE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| OpenProject | SESSION | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| PatchPlcBlockDocument | FILE | ✅ | ✅ᵒ | ✅ | ✅ | ⚠ | ✅ | ✅ | ✅ᵒ | · | ⚠ |
| PlanArtifactImportOrder | READ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| PlanGlobalLibraryTemplateReuse | OFFLINE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| PlanHardwareNetworkConfiguration | OFFLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| PlanOnlineReadOnlyDataProvider | OFFLINE | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| PlanOnlineReadOnlyMonitoring | OFFLINE | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| PlanPlcExternalSourceImport | READ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| PlanProjectGeneration | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ✅ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| PlugDeviceItem | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ | · | ⛔ |
| PrefillWorkbenchForm | UI | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⚠ |
| PreviewToolBatch | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ | ✅ | ✅ᵒ | · | ✅ |
| PreviewToolCall | SESSION | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| ProbeGlobalLibrary | READ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | · | ⚠ |
| ProbeHardwareHmiConnectionOwnerCandidates | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ProbeHardwareHmiConnectionWhitelistedServices | READ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| ProbePlcMonitorOnlineCapabilities | READ | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ProbeS7CpuIdentity | ONLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| PublishGenerationRecord | FILE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ReleaseUnifiedReadCursor | READ | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| RenderPlcBlock | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| RenderPlcBlockDocument | FILE | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| RenderPlcProgramAtlas | FILE | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| RenderPlcVisualDiff | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| RepairAndReimportPlcBlock | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | · | ⛔ |
| ResolveSivarcExpression | READ | — | — | — | — | — | — | — | ⛔ᵒ | · | ⛔ |
| RestartOpennessWorker | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| RetrieveProjectArchive | WRITE | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| RunCapabilitySelfTest | EXECUTE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| RunClassicHmiOfflineValidationSuite | EXECUTE | — | — | — | — | — | — | ✅ᵒ | ✅ᵒ | · | ✅ |
| RunClassicHmiTemporaryImportPreflight | EXECUTE | — | — | — | — | — | — | ✅ᵒ | ✅ᵒ | · | ✅ |
| RunHmiActionScriptRecipeSafetySelfTest | EXECUTE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| RunHmiTemplatePlcSyncPrecheckSuite | EXECUTE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| RunOfflineReleaseValidationSuite | EXECUTE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| RunOnlineMonitoringSafetySelfTest | EXECUTE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| RunPlcCompanionTool | ONLINE-WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| RunPlcSimAdvancedTestScenario | ONLINE-WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| RunPlcTestLibrary | ONLINE-WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| RunReadOnlyToolBatch | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| RunTestSuiteCase | ONLINE-WRITE | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | — | ⛔ |
| RunToolTransaction | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| SamplePlcLiveValuesS7 | ONLINE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| SaveExportContent | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| SaveProject | SESSION | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ | · | ✅ |
| SaveProjectCopy | SESSION | — | ·ᵒ | ·ᵒ | ·ᵒ | ·ᵒ | ·ᵒ | ·ᵒ | ⛔ᵒ | · | ⛔ |
| ScanAccessibleDevices | ONLINE | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ScanPlcSourceAnnotations | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| SearchHardwareCatalog | READ | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| SearchInstalledGsdDevices | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| SearchOfflineHelp | READ | · | · | · | · | · | · | · | · | · | · |
| SeedProjectFromReference | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| SetDeviceAddress | WRITE | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| SetDeviceItemAttribute | WRITE | ⛔ | ✅ | ✅ | ⛔ᵒ | ✅ | ✅ | ✅ | ✅ᵒ | · | ⛔ |
| SetDeviceItemChannel | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⚠ |
| SetDeviceItemIoAddress | WRITE | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| SetOpcUaInterfaceEnabled | WRITE | — | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| SetPlcCpuSettings | WRITE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| SetPlcProgram | WRITE | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| SetPlcPutGetAccess | WRITE | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| SetPlcUnitObjectAccess | WRITE | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| SetPlcWatchTableModifyValue | ONLINE-WRITE | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ | · | ✅ |
| SetPlcWebOperatingMode | ONLINE-WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| SetUnifiedGlobalScript | WRITE | — | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| SetUnifiedHmiButtonEventScriptCode | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| SetUnifiedHmiRuntimeState | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| SetUnifiedLogDuration | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| SetUnifiedMultilingualProperty | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| SetUnifiedObjectProperties | WRITE | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| SetUnifiedPlantObject | WRITE | — | — | — | — | — | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| SetUnifiedRuntimeSettings | WRITE | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| ShowObjectInEditor | UI | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| ShowWorkbenchAtlas | UI | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ShowWorkbenchBlock | UI | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ShowWorkbenchCall | UI | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ⛔ᵒ | · | ⚠ |
| ShowWorkbenchLadder | UI | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| ShowWorkbenchPage | UI | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| StageImportFiles | FILE | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | · | ✅ |
| SynchronizeLibrary | WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ⛔ |
| SynchronizeVersionControlWorkspace | WRITE | — | — | ✅ᵒ | ✅ᵒ | ⛔ | ⚠ | ✅ | ✅ᵒ | · | ⚠ |
| TraceTagCause | READ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| TraceTagCauseLive | ONLINE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ⚠ᵒ | · | ⚠ |
| UpgradeSivarcDefinitions | WRITE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| UploadDeviceParameters | ONLINE-WRITE | — | — | — | — | — | — | — | ✅ᵒ | · | ✅ |
| UploadStationFromPlc | ONLINE-WRITE | — | ⛔ᵒ | ⚠ᵒ | ⚠ᵒ | ⚠ᵒ | ✅ᵒ | ⚠ᵒ | ✅ᵒ | · | ⚠ |
| ValidateAutomationContext | READ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ⛔ᵒ | ⛔ᵒ | ✅ᵒ | ✅ᵒ | ⛔ᵒ | · | ⛔ |
| ValidateClassicHmiMinimalPackageFiles | OFFLINE | — | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ValidateClassicHmiMinimalPackagePlcSync | OFFLINE | — | — | — | — | — | — | ⚠ᵒ | ⚠ᵒ | · | ⚠ |
| ValidatePlcDocumentSchemas | OFFLINE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ValidateStandardPackage | OFFLINE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| ValidateUnifiedObject | READ | — | — | — | — | — | ✅ᵒ | ✅ᵒ | ✅ᵒ | · | ✅ |
| WriteClassicHmiMinimalPackageFiles | FILE | — | — | — | — | — | — | ✅ᵒ | ✅ᵒ | · | ✅ |
| WritePlcSclSourceFile | FILE | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ᵒ | ✅ | · | ✅ |
| WritePlcSimAdvancedTags | ONLINE-WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |
| WritePlcWebVars | ONLINE-WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | ⛔ᵒ | ⛔ᵒ | ⚠ᵒ | · | ⚠ |
| WriteUnifiedRuntimeTags | ONLINE-WRITE | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | ⛔ᵒ | · | ⛔ |

## Always refused in the recorded runs

Every registered release must have a refusal with UNSUPPORTED_CAPABILITY. Family availability describes the declared port for that release.

| Tool | Releases with refusals | Available in PortedFamilies |
|---|---|---|
| GetDccObject | V16, V17, V18, V19, V20, V21 | V16, V17, V18, V19, V20, V21 |
| GetOnlineDriveParameters | V15.1, V16, V17, V18, V19, V20, V21 | V15.1, V16, V17, V18, V19, V20, V21 |
| ManageDcbLibraries | V16, V17, V18, V19, V20, V21 | V16, V17, V18, V19, V20, V21 |
| ManageDccBlock | V18, V19, V20, V21 | V18, V19, V20, V21 |
| ManageDccChart | V16, V17, V18, V19, V20, V21 | V16, V17, V18, V19, V20, V21 |
| ManageDccChartInterface | V18, V19, V20, V21 | V18, V19, V20, V21 |
| ManageDccChartPartition | V18, V19, V20, V21 | V18, V19, V20, V21 |
| ManageDccPin | V18, V19, V20, V21 | V18, V19, V20, V21 |
| ManageDriveHardwareModule | V19, V20, V21 | V19, V20, V21 |
| ManageDriveSecurity | V19, V20, V21 | V19, V20, V21 |
| ManageOnlineDriveFunctions | V15.1, V16, V17, V18, V19, V20, V21 | V15.1, V16, V17, V18, V19, V20, V21 |
| ManageSinumerikSafetyMode | V16, V17, V18, V19, V20 | V16, V17, V18, V19, V20 |
| ManageTechnologyExtensions | V18, V19, V20, V21 | V18, V19, V20, V21 |
| SetUnifiedGlobalScript | V19, V20, V21 | V19, V20, V21 |
