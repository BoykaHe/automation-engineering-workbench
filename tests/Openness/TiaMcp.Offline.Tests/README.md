# Offline checks

This project (the former `TiaMcp.KeptCode.Tests`, moved whole under decision D-E1; the registered suite `kept-code` is now `offline`, D-E2) retains the original 4,854-check floor and adds 301 checks in Q2: all 292 observed version-catalog checks and the two HMI theories with four and five rows. The `offline` suite runs it once; the minimum passed and maximum skipped counts are those in `tests/test-suites.json`.

The project links retained Logic, Shared, adapter, tool-pipeline and online-channel code from `src/Core`, `src/Openness`, `src/Host`, `src/Channels` and `src/Tooling`. The frozen dispatcher under `tests/TestFixtures/TiaMcp.Offline.Fixtures/Oracle` supplies the offline invocation fixture and the moved catalog tests' `EngineRouter`; it is not production engine code. The HMI theories are merged into the existing `V4HmiEquivalenceTests`, preserving its existing tests and sample helpers.

CodeDesignTests, McpLocalProcessTests, PlcEditingTests, UnifiedScriptSyntaxCheckTests, V21EcosystemTests, `ArgumentRulesCharacterization.json` and the renderer fixtures `Fixtures/PlcRender/` live in this folder (ARCH-5D-4; the retired `TiaMcp.Engine.Tests` project folder is gone) and use the `TiaMcp.Offline.Tests` namespace (ARCH-6E-3b renamed it from `TiaMcp.Engine.Tests`). The harness screen traversal test moved to the harness folder. The other engine-only tests and their fixtures are deleted without successor tests, as decided in ADR 0022 on 2026-11-02.

Q2 evidence and the per-file retirement inventory are in `bin-build/refactor/Q2.result.md`.
