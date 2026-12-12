# Adapter contracts (steps B, D and G)

Status: Current · Last checked: 2026-12-11, ARCH-6B-3


Targets: net48 and net10.0. No Siemens or JSON dependency. Existing declarations keep
their namespaces, member order, accessors and defaults. Step D implements session, PLC program and PLC data facets by delegation. The worker still calls the existing engine.
Scoped compile adds optional scope arguments to `IPlcProgram`. The base `PlcCompileResult` is inheritable so only scoped replies add target identity and service availability through an internal derived DTO; default software serialization retains its original fields. `PlcCompileScope` shares syntax validation between host and native adapters without Siemens or JSON dependencies.

Step G added the Studio session facets (hardware, VCI and HMI export) for the opt-in `StudioAdapter`. The Foundation adapter
returned null for them; the interfaces (`IStudioSession` and the facets) were deleted in ARCH-6B-3. The `Portal/` values (namespace `TiaMcp.Adapters.Contracts.Portal`) preserve the
original Studio DTO shapes in a distinct namespace; Studio Core keeps its original DTOs. The Workbench uses only the MCP operator
session; the Studio bridge and Studio adapter projects are deleted (ARCH-2B-1), and the Studio-native implementation (`StudioAdapter`
and its sources under `src/Openness/Adapters/Native/Studio`) was retired in ARCH-4D-5s ([adapter documentation](../Adapters/README.md)).

This component is part of the shared FoundationHost and per-session worker architecture. Ported native tools live in `src/Openness/Adapters/Native`; shared declarations and host mappings live in `src/Core/Shared`. Historical step tables below record the original migration. Current ownership and acceptance follow the architecture specification and generated catalogs.

## Layout

Sources are grouped by domain folders that mirror `src/Openness/Adapters/Native` and `src/Host/Tools`. Namespaces do not follow folders; they keep their original values (`TiaMcp.Adapters.Contracts`, `TiaMcp.Adapters`, `.Candidates`, `.Paging`, `.Portal`, `TiaMcp.Adapters.Contracts.Siemens`), except `PortalException`, which stays in `TiaMcpServer.Siemens` because its full name is MCP error text (ARCH-6B decision D-B1).

- `Common/`: adapter exceptions, shared adapter interfaces, refusal and result-state helpers, safe XML, path and file-name encoding.
- `Legacy/`: portal error types (`TiaMcp.Adapters.Contracts.Siemens`; `PortalException` in `TiaMcpServer.Siemens`) and legacy response metadata.
- `Releases/`: Openness API identity, assembly names, ported families, release range.
- `Session/`: session rules, project file identity and canonicalization, PLC and project lifecycle contracts, target-state policy.
- `Candidates/`: candidate contracts, import files, observations and sessions.
- `Plc/`: PLC read, compile, software, protection, watch and block-paging contracts and policies.
- `PlcExchange/`: PLC document, batch, external source, SimaticML and watch-table import and export contracts.
- `Hardware/`: device creation, addressing, AML, module, network and catalog contracts.
- `Hmi/`: HMI and Unified contracts, capabilities, defaults and codecs.
- `Online/`: online capabilities, completion, offline, target and transition policies, PLCSIM instance names.
- `Libraries/`, `Engineering/`, `Optional/`, `Safety/`, `Security/`, `Vci/`: the matching library, engineering-services, optional product, safety, security and version-control contracts.
- `Portal/` (namespace `TiaMcp.Adapters.Contracts.Portal`, formerly `Studio/`): the session, project and version-control DTOs, enums and process selection. The folder is `Portal`, not `Workbench`, because `src/Openness/PlcWorker/WorkerJson.cs` and the adapters consume these DTOs, not only the Workbench (which links its own copy).

`AssemblyInfo.cs`, `README.md`, the project file, `packages.lock.json` and `VendorDiagnostics.resx` stay at the project root: the resx manifest name `TiaMcp.Adapters.Contracts.VendorDiagnostics` depends on its folder and `PlcAlarmExportPolicy` loads it by that literal name.

## Moved declarations

The remaining sources now live under `../Adapters/Native/` and `../Adapters/Policy/`.
The tables below record the declarations moved in step B; the step D inventory gives their current paths.

| Original file | Types moved verbatim |
|---|---|
| `BindingSnapshotContract.cs` | `BindingObservationState`, `BindingIdentityStrength`, `BindingObservation`, `BindingSnapshotObservation`, `BindingProcessObservation`, `BindingCachedFields`, `BindingProjectObservation` |
| `PlcBatchDocumentExportPolicy.cs` | `PlcBatchDocumentExportItem`, `PlcBatchDocumentExportResult` |
| `PlcBatchDocumentImportPolicy.cs` | `PlcBatchDocumentImportItem`, `PlcBatchDocumentImportResult` |
| `PlcBatchExportPolicy.cs` | `PlcBatchExportItem`, `PlcBatchExportResult` |
| `PlcBatchImportPolicy.cs` | `PlcBatchImportObject`, `PlcBatchImportItem`, `PlcBatchImportFailure`, `PlcBatchImportResult` |
| `PlcCompilePolicy.cs` | `PlcDiagnostic` |
| `PlcDeviceAddPolicy.cs` | `PlcDeviceAddResult` |
| `PlcDisconnectPolicy.cs` | `PlcDisconnectResult` |
| `PlcDocumentExportPolicy.cs` | `PlcDocumentExportResult` |
| `PlcDocumentImportPolicy.cs` | `PlcDocumentImportResult` |
| `PlcExternalSourceDeletePolicy.cs` | `PlcExternalSourceDeleteResult` |
| `PlcExternalSourceImportPolicy.cs` | `PlcExternalSourceImportPlan` |
| `PlcExternalSourceWorkflowPolicy.cs` | `PlcExternalSourceWorkflowResult`, `PlcExternalSourceImportResult`, `PlcExternalSourceObject`, `PlcExternalSourceGenerationResult` |
| `PlcFoundationPolicy.cs` | `PlcObjectInfo`, `PlcMutationResult`, `PlcCompileResult` |
| `PlcHardwareCatalogPolicy.cs` | `PlcHardwareCatalogCandidate`, `PlcHardwareCatalogSearchResult` |
| `PlcLifecyclePolicy.cs` | `PlcConnectionResult` |
| `PlcReadContracts.cs` | `PlcProjectDetails`, `PlcAttributeValue`, `PlcTypeDetails`, `PlcBlockDetails`, `PlcBlockHierarchy` |
| `PlcRuntimeQueryPolicy.cs` | `PlcRuntimeState`, `PlcProcessSnapshot`, `PlcProcessQuery`, `PlcConnectReadiness` |
| `PlcSoftwareRead.cs` | `PlcSoftwareDetails`, `PlcSoftwareTreeDetails` |
| `PlcSpecialExportPolicy.cs` | `PlcSpecialExportResult` |
| `PlcSupplementaryReadPolicy.cs` | `PlcTechnologyReadRow`, `PlcSupplementaryReadResult` |

`PlcExternalSourceImportPlan` referenced a policy constant. Its exact text now lives in
`ExternalSourceImportContract`; a file-local alias preserves the DTO declaration, and the
adapter policy uses the same constant. No text or decision changed.

## Considered and retained

The following inventory includes all remaining Foundation types and the four host envelopes.
Internal field bags are policy/native implementation inputs, not the PascalCase worker wire
contract. Worker requests remain the existing operation parameters.

| Original file | Retained types | Reason |
|---|---|---|
| `BindingSnapshotAdapter.cs` | `AdapterRoot`, `BoundProjectObservationSource` | Native object access, ownership, traversal or calls. |
| `BindingSnapshotContract.cs` | `BindingLifecycleChange`, `IBindingProcessObservationSource`, `IBindingProjectObservationSource`, `BindingObservationPolicy`, `BindingSnapshotTracker` | Lifecycle state and native/OS observation callbacks. |
| `BindingSnapshotProcessSource.cs` | `BindingSnapshotProcessSource` | Native context or OS observation/callback implementation. |
| `MutationIdentityPolicy.cs` | `MutationIdentityPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcBatchDocumentExport.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcBatchDocumentExportPolicy.cs` | `PlcBatchDocumentExportSource`, `PlcBatchDocumentExportPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcBatchDocumentImport.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcBatchDocumentImportPolicy.cs` | `PlcDocumentImportContext`, `PlcBatchDocumentImportPolicy`, `BorrowedStream` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcBatchExport.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcBatchExportPolicy.cs` | `PlcBatchExportSource`, `PlcBatchExportPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcBatchImport.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcBatchImportPolicy.cs` | `PlcBatchImportRequest`, `PlcBatchImportDependency`, `PlcBatchImportPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcBlockXmlPolicy.cs` | `PlcBlockXmlCapability`, `PlcBlockXmlPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcCompilePolicy.cs` | `PlcCompilePolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcDeviceAdd.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcDeviceAddPolicy.cs` | `PlcDeviceAddRequest`, `PlcDeviceAddItem`, `PlcDeviceAddPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcDisconnectPolicy.cs` | `PlcDisconnectState` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcDocumentExport.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcDocumentExportPolicy.cs` | `PlcDocumentExportPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcDocumentImport.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcDocumentImportPolicy.cs` | `PlcDocumentImportRequest`, `PlcDocumentImportNative`, `PlcDocumentImportPolicy`, `PlcDocumentDeclaration`, `Parser` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcExchangePolicy.cs` | `PlcExchangePolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcExportPublication.cs` | `PlcExportPublication` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcExternalSourceDelete.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcExternalSourceDeletePolicy.cs` | `PlcExternalSourceDeleteIdentities`, `PlcExternalSourceDeleteItem`, `PlcExternalSourceDeleteRequest`, `PlcExternalSourceDeletePolicy` | Native context or OS observation/callback implementation. |
| `PlcExternalSourceImport.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcExternalSourceImportPolicy.cs` | `PlcExternalSourceImportRequest`, `PlcExternalSourceImportPolicy` | Native context or OS observation/callback implementation. |
| `PlcExternalSourceWorkflow.cs` | `AdapterRoot`, `ExternalSourceNativeObject` | Native object access, ownership, traversal or calls. |
| `PlcExternalSourceWorkflowPolicy.cs` | `PlcExternalSourceWorkflowPolicy` | Native context or OS observation/callback implementation. |
| `AdapterRoot.cs` | `AdapterRoot`, `Located<T>` | Native object access, ownership, traversal or calls. |
| `PlcFoundationPolicy.cs` | `PlcFoundationPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcHardwareCatalog.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcHardwareCatalogPolicy.cs` | `PlcHardwareCatalogPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcLifecyclePolicy.cs` | `PlcLifecycleState`, `PlcLifecyclePolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcOfflineChecks.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcOfflinePolicy.cs` | `PlcOfflineObservation`, `PlcOfflinePolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcReadContracts.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcReadPathPolicy.cs` | `PlcReadCandidate<T>`, `PlcReadPathPolicy` | Native context or OS observation/callback implementation. |
| `PlcRuntimeQueries.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcRuntimeQueryPolicy.cs` | `PlcRuntimeQueryPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcSoftwareRead.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcSoftwareReadPolicy.cs` | `PlcSoftwareTreeNode`, `PlcSoftwareReadBudget`, `PlcSoftwareReadPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcSpecialExport.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcSpecialExportPolicy.cs` | `PlcSpecialExportPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| `PlcSupplementaryRead.cs` | `AdapterRoot` | Native object access, ownership, traversal or calls. |
| `PlcSupplementaryReadPolicy.cs` | `PlcSupplementaryReadPolicy` | Internal policy state, inputs, validation, file access or callback orchestration. |
| LegacyHost | `V17ReadEnvelope`, `V17MutationEnvelope`, `V17CompileEnvelope`, `V17ProjectEnvelope` | JSON/SDK-dependent validation, naming policy and timestamp construction; not data wrappers. |

## Versioning visibility (R1)

`TIA_ADAPTER_INTERNAL_VERSIONING` makes only the adapter copies of `TiaVersionCatalog` and
`TiaVersionDescriptor` internal. Logic keeps both public. The eight adapter define expectations
gain exactly this symbol; native feature flags are unchanged.

No repository consumer required the public adapter copy; no versioning friend was added.
Adapter-local consumers are `PlcFoundationPolicy`, `PlcCompilePolicy`, `PlcLifecyclePolicy`
and source-linked `OpennessReleaseContract`. Workers use the facade. LegacyHost and offline
tests use Logic; other source-linked catalog consumers keep their previous visibility.

## Compatibility evidence

The 208 exact JSON checks passed against the original woven V20 adapter before any move.
The sample builder and assertions are unchanged apart from the required LF normalization;
the golden JSON is byte-identical.
They cover all 48 moved types, defaults/nulls, empty/populated collections, all moved enum
values, polymorphic values, nested envelopes and successful/failed batch items.
Newtonsoft defaults match PlcWorker; STJ uses the MCP options used by LegacyHost.
The new `adapter-contracts` suite has 232 checks including error and marker tests.

| Release | Total weave sites before → after | Siemens sites (unchanged) |
|---|---:|---:|
| 14sp1 | 1181 → 1174 | 512 |
| 15.1 | 1208 → 1201 | 534 |
| 16 | 1213 → 1206 | 539 |
| 17 | 1240 → 1233 | 563 |
| 18 | 1240 → 1233 | 563 |
| 19 | 1296 → 1289 | 605 |
| 20 | 1388 → 1381 | 665 |
| 21 | 1385 → 1378 | 662 |

All eight Siemens member multisets are identical. Exactly seven `enumeration-input` sites
leave each adapter with `PlcBatchImportResult`: `Imported` has Where/SelectMany/ToArray plus
its nested Select; `Failed` has Where/Select/ToArray. They enumerate DTO arrays only.
No Siemens calls, parameters, sequence or thread ownership changed. Builds, metadata and
fake API tests are offline evidence, not native acceptance.

## Step D: source ownership and delegation

All 46 remaining files were moved byte for byte, retaining namespaces, comments and original
line endings. No project file remained in the old directory. The explicit adapter allowlist
still compiles every moved source into each woven release assembly; no policy moved to a
separate assembly.

Only four files meet the strict pure-rule boundary: block XML admission, lifecycle bookkeeping,
runtime DTO diagnosis and software snapshot rendering. Files named `Policy` stay in Native
when they enumerate native values or control native callbacks:

- `PlcFoundationPolicy`, `PlcExchangePolicy` and `PlcReadPathPolicy` select from lazy native
  inventories; read candidates also retain native software/device contexts.
- `PlcOfflinePolicy` traverses device/software objects and invokes online-state observations.
  `PlcCompilePolicy` consumes the lazy native compiler-message projection.
- Batch/document/external-source import and export policies order validation, inventory,
  offline checks, mutation callbacks and publication. `PlcExternalSourceDeletePolicy` also
  retains native object identities. `PlcExportPublication` invokes the native export callback.
- `PlcSupplementaryReadPolicy` traverses native groups and invokes metadata getters.
  `PlcHardwareCatalogPolicy` consumes native Find projections; `PlcDeviceAddPolicy` orders
  catalog/inventory reads, checks and creation.
- `BindingSnapshotContract` owns observation callback ordering (including repeated native
  project reads); `PlcDisconnectPolicy` orders detach; `MutationIdentityPolicy` can invoke
  the bound-project native identity check. These remain in Native/Session conservatively.

`OpennessAdapter` borrows an existing, release-validated `AdapterRoot`. Its 14 session,
26 program and 16 data members forward once with unchanged argument order, defaults, return
objects and exceptions. It does not dispose the engine, create a session, switch threads,
translate errors, or introduce a new worker dispatch path. API identity comes from the same
exact-release contract that the engine validates. Facet capability bits describe implemented
surfaces; the additional feature bits reflect all nine Adapter-profile compiler defines in
`TiaFeatures.props`. For example, HardwareCatalog describes compiled native support, while
Hardware remains unset and its still-unimplemented facet is null.

The software-read fake-SDK suite exercises all forwarding members: 54 engine-boundary spies
check explicit/default arguments, result identity, exception identity/evidence, call count
and thread; the two real software-read methods run through the existing fake SDK and compare
results and failures with direct engine calls. The same suite is compiled for all eight
release feature sets. Contract checks retain the 208 golden JSON cases and reject native/JSON
references and non-contract facet parameter/return types.

The fifth fake-SDK project is `TiaMcp.DiagnosticMembership.Tests`; it links the full
engine's `Siemens/Openness.cs`, so it has no Foundation path to update. Worker isolation lives
at `src/Openness/Adapters/build/Test-WorkerIsolation.cs` (there is no checks-directory copy) and has
no old Foundation source path. Its selection checks now require exactly the selected adapter
plus Contracts, correcting the obsolete single-reference assumption from before step B.
The three required-file lists and solution files likewise have
no dependency on the deleted directory. The swallowed-exception scan already covers the whole
MCP source tree. Their source paths require no edits.

The foundation minimum rises only by the 11 additional source-closure checks (6593 → 6604),
verified without the PublicAPI test environment variable. The software-read minimum rises
by the 218 added facet checks (39 → 257); it needs neither PublicAPI nor prebuilt adapters.
The foundation-api and adapter-contracts minimums remain unchanged.

### Step D move inventory

Paths are relative to `TiaMcp.Adapters/`; original basenames are unchanged, except the `AdapterRoot` partials that ARCH-TAIL-1k renamed to `AdapterRoot.<responsibility>.cs`.

| Source | Destination |
|---|---|
| `BindingSnapshotAdapter.cs` | [Native/Session/AdapterRoot.BindingSnapshot.cs](../Adapters/Native/Session/AdapterRoot.BindingSnapshot.cs) |
| `BindingSnapshotContract.cs` | [Native/Session/BindingSnapshotContract.cs](../Adapters/Native/Session/BindingSnapshotContract.cs) |
| `BindingSnapshotProcessSource.cs` | [Native/Session/BindingSnapshotProcessSource.cs](../Adapters/Native/Session/BindingSnapshotProcessSource.cs) |
| `MutationIdentityPolicy.cs` | [Native/Session/MutationIdentityPolicy.cs](../Adapters/Native/Session/MutationIdentityPolicy.cs) |
| `PlcBatchDocumentExport.cs` | [Native/Plc/PlcBatchDocumentExport.cs](../Adapters/Native/Plc/PlcBatchDocumentExport.cs) |
| `PlcBatchDocumentExportPolicy.cs` | [Native/Plc/PlcBatchDocumentExportPolicy.cs](../Adapters/Native/Plc/PlcBatchDocumentExportPolicy.cs) |
| `PlcBatchDocumentImport.cs` | [Native/Plc/PlcBatchDocumentImport.cs](../Adapters/Native/Plc/PlcBatchDocumentImport.cs) |
| `PlcBatchDocumentImportPolicy.cs` | [Native/Plc/PlcBatchDocumentImportPolicy.cs](../Adapters/Native/Plc/PlcBatchDocumentImportPolicy.cs) |
| `PlcBatchExport.cs` | [Native/Plc/PlcBatchExport.cs](../Adapters/Native/Plc/PlcBatchExport.cs) |
| `PlcBatchExportPolicy.cs` | [Native/Plc/PlcBatchExportPolicy.cs](../Adapters/Native/Plc/PlcBatchExportPolicy.cs) |
| `PlcBatchImport.cs` | [Native/Plc/PlcBatchImport.cs](../Adapters/Native/Plc/PlcBatchImport.cs) |
| `PlcBatchImportPolicy.cs` | [Native/Plc/PlcBatchImportPolicy.cs](../Adapters/Native/Plc/PlcBatchImportPolicy.cs) |
| `PlcBlockXmlPolicy.cs` | [Policy/PlcBlockXmlPolicy.cs](../Adapters/Policy/PlcBlockXmlPolicy.cs) |
| `PlcCompilePolicy.cs` | [Native/Plc/PlcCompilePolicy.cs](../Adapters/Native/Plc/PlcCompilePolicy.cs) |
| `PlcDeviceAdd.cs` | [Native/Hardware/PlcDeviceAdd.cs](../Adapters/Native/Hardware/PlcDeviceAdd.cs) |
| `PlcDeviceAddPolicy.cs` | [Native/Hardware/PlcDeviceAddPolicy.cs](../Adapters/Native/Hardware/PlcDeviceAddPolicy.cs) |
| `PlcDisconnectPolicy.cs` | [Native/Session/PlcDisconnectPolicy.cs](../Adapters/Native/Session/PlcDisconnectPolicy.cs) |
| `PlcDocumentExport.cs` | [Native/Plc/PlcDocumentExport.cs](../Adapters/Native/Plc/PlcDocumentExport.cs) |
| `PlcDocumentExportPolicy.cs` | [Native/Plc/PlcDocumentExportPolicy.cs](../Adapters/Native/Plc/PlcDocumentExportPolicy.cs) |
| `PlcDocumentImport.cs` | [Native/Plc/PlcDocumentImport.cs](../Adapters/Native/Plc/PlcDocumentImport.cs) |
| `PlcDocumentImportPolicy.cs` | [Native/Plc/PlcDocumentImportPolicy.cs](../Adapters/Native/Plc/PlcDocumentImportPolicy.cs) |
| `PlcExchangePolicy.cs` | [Native/Plc/PlcExchangePolicy.cs](../Adapters/Native/Plc/PlcExchangePolicy.cs) |
| `PlcExportPublication.cs` | [Native/Plc/PlcExportPublication.cs](../Adapters/Native/Plc/PlcExportPublication.cs) |
| `PlcExternalSourceDelete.cs` | [Native/Plc/PlcExternalSourceDelete.cs](../Adapters/Native/Plc/PlcExternalSourceDelete.cs) |
| `PlcExternalSourceDeletePolicy.cs` | [Native/Plc/PlcExternalSourceDeletePolicy.cs](../Adapters/Native/Plc/PlcExternalSourceDeletePolicy.cs) |
| `PlcExternalSourceImport.cs` | [Native/Plc/PlcExternalSourceImport.cs](../Adapters/Native/Plc/PlcExternalSourceImport.cs) |
| `PlcExternalSourceImportPolicy.cs` | [Native/Plc/PlcExternalSourceImportPolicy.cs](../Adapters/Native/Plc/PlcExternalSourceImportPolicy.cs) |
| `PlcExternalSourceWorkflow.cs` | [Native/Plc/PlcExternalSourceWorkflow.cs](../Adapters/Native/Plc/PlcExternalSourceWorkflow.cs) |
| `PlcExternalSourceWorkflowPolicy.cs` | [Native/Plc/PlcExternalSourceWorkflowPolicy.cs](../Adapters/Native/Plc/PlcExternalSourceWorkflowPolicy.cs) |
| `AdapterRoot.cs` | [Native/Session/AdapterRoot.cs](../Adapters/Native/Session/AdapterRoot.cs) |
| `PlcFoundationPolicy.cs` | [Native/Plc/PlcFoundationPolicy.cs](../Adapters/Native/Plc/PlcFoundationPolicy.cs) |
| `PlcHardwareCatalog.cs` | [Native/Hardware/PlcHardwareCatalog.cs](../Adapters/Native/Hardware/PlcHardwareCatalog.cs) |
| `PlcHardwareCatalogPolicy.cs` | [Native/Hardware/PlcHardwareCatalogPolicy.cs](../Adapters/Native/Hardware/PlcHardwareCatalogPolicy.cs) |
| `PlcLifecyclePolicy.cs` | [Policy/PlcLifecyclePolicy.cs](../Adapters/Policy/PlcLifecyclePolicy.cs) |
| `PlcOfflineChecks.cs` | [Native/Plc/PlcOfflineChecks.cs](../Adapters/Native/Plc/PlcOfflineChecks.cs) |
| `PlcOfflinePolicy.cs` | [Native/Plc/PlcOfflinePolicy.cs](../Adapters/Native/Plc/PlcOfflinePolicy.cs) |
| `PlcReadContracts.cs` | [Native/Plc/PlcReadContracts.cs](../Adapters/Native/Plc/PlcNativeReadContracts.cs) |
| `PlcReadPathPolicy.cs` | [Native/Plc/PlcReadPathPolicy.cs](../Adapters/Native/Plc/PlcReadPathPolicy.cs) |
| `PlcRuntimeQueries.cs` | [Native/Session/AdapterRoot.RuntimeQueries.cs](../Adapters/Native/Session/AdapterRoot.RuntimeQueries.cs) |
| `PlcRuntimeQueryPolicy.cs` | [Policy/PlcRuntimeQueryPolicy.cs](../Adapters/Policy/PlcRuntimeQueryPolicy.cs) |
| `PlcSoftwareRead.cs` | [Native/Plc/PlcSoftwareRead.cs](../Adapters/Native/Plc/PlcNativeSoftwareRead.cs) |
| `PlcSoftwareReadPolicy.cs` | [Policy/PlcSoftwareReadPolicy.cs](../Adapters/Policy/PlcSoftwareReadPolicy.cs) |
| `PlcSpecialExport.cs` | [Native/Plc/PlcSpecialExport.cs](../Adapters/Native/Plc/PlcSpecialExport.cs) |
| `PlcSpecialExportPolicy.cs` | [Native/Plc/PlcSpecialExportPolicy.cs](../Adapters/Native/Plc/PlcSpecialExportPolicy.cs) |
| `PlcSupplementaryRead.cs` | [Native/Plc/PlcSupplementaryRead.cs](../Adapters/Native/Plc/PlcSupplementaryRead.cs) |
| `PlcSupplementaryReadPolicy.cs` | [Native/Plc/PlcSupplementaryReadPolicy.cs](../Adapters/Native/Plc/PlcSupplementaryReadPolicy.cs) |

### Step D native coverage

| Release | Total sites before → after | Siemens sites before → after |
|---|---:|---:|
| 14sp1 | 1174 → 1174 | 512 → 512 |
| 15.1 | 1201 → 1201 | 534 → 534 |
| 16 | 1206 → 1206 | 539 → 539 |
| 17 | 1233 → 1233 | 563 → 563 |
| 18 | 1233 → 1233 | 563 → 563 |
| 19 | 1289 → 1289 | 605 → 605 |
| 20 | 1381 → 1381 | 665 → 665 |
| 21 | 1378 → 1378 | 662 → 662 |

All eight adapters and workers build before and after against the exact local PublicAPI.
NativeCallWeaver verify passes for every copied adapter. The Siemens member multiset and
per-method Siemens call order are identical, as is the complete boundary multiset. The 56
new forwarding methods have no Siemens access and add zero weave sites. No original call
sequence, parameter or thread ownership changes. Native acceptance remains NOT RUN.
