# Shared MSBuild properties

Status: Current · Last checked: 2026-12-12, ARCH-TAIL-1f/1g

The root build and package files, adapters, PlcWorker, Studio, and test projects import these settings for analysis, reproducible builds, dependency versions, and TIA features and SDK paths.

[TiaReleases.props](TiaReleases.props) is the release matrix: one row per release key with its PublicAPI folder, and per release the adapter's target framework and the exact Siemens modules with their expected identities. [TiaReleases.proj](TiaReleases.proj) is the fixed traversal that restores the single adapter project (`src/Openness/Adapters/TiaMcp.Adapter.csproj`) and the PlcWorker once per release key serially and builds those sixteen rows in parallel; `merge-check` and `prepare` call its `Restore`, `BuildAdapters` and `BuildWorkers` targets and read its rows. [TiaPublicApi.props](TiaPublicApi.props) keeps no folder map of its own: it takes the selected release's SDK folder from the `PublicApi` of its matrix row.

[CodeAnalysis.props](CodeAnalysis.props) enables the repository analyzers and writes each compilation's analyzer report for `check-analyzer-warnings`; the root, Workbench and PlcWorker `Directory.Build.props` import it, and the adapter, which skips `Directory.Build.props`, imports it from `Adapter.Common.props`.

[ArtifactsOutput.props](ArtifactsOutput.props) turns on `UseArtifactsOutput` for every repository project: outputs go to `artifacts/bin/<project>/<pivot>` and intermediates to `artifacts/obj/<project>/<pivot>` (pivot: lowercase configuration, plus `_<framework>` for multi-targeted projects). The root, Workbench and PlcWorker `Directory.Build.props` and the adapter's `Adapter.Common.props` import it before `Sdk.props`; the adapter and the PlcWorker name each release `<project>.<release key>`. Throwaway projects generated under `bin-build/` keep their own `bin`/`obj`.
