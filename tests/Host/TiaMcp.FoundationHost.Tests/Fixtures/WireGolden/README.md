# MCP wire goldens (ADR 0058, 7A-1)

These files pin the JSON-RPC and HTTP exchanges of the product host on MCP C# SDK 0.3.0-preview.4, before the SDK 2.4 upgrade.
[`WireGoldenTests`](../../Transport/WireGoldenTests.cs) drives the real host as a child process of the test runner (the same
`SharedReleaseHost.RunForTest` seam and launch arguments as the HTTP session fixture, entry `--wire-golden-fixture`) and compares
every exchange byte for byte with these files. After the upgrade (7A-2/7A-3) the tests run unchanged; a changed file is a wire
change that the merge record lists.

Regenerate only with the repository mechanism: run the test class with `TIA_MCP_UPDATE_GOLDEN=1` (every test then fails with
`Captured ...`), unset it and rerun to verify. Never edit these files by hand.

## Transcript format

- `> ` a line the test sent (request ids are fixed in the test); `< ` a line the host sent.
- HTTP: `> METHOD /mcp`, the request headers the test set, the body (sent as `application/json; charset=utf-8` unless a
  `Content-Type` line says otherwise); then `< <status>`, every response header except `Date` and `Server`, sorted by name, and
  the body split into lines (SSE framing kept).
- `# ` a comment written by the test.

The host runs inside `TiaMcp.FoundationHost.Tests.exe`, so `serverInfo.name` is that assembly name; the shipped host reports its own.

## Files

| File | Pins | Releases |
|---|---|---|
| `initialize-{stdio,http}-v*.txt` | `initialize` with 2024-11-05, 2025-03-26, 2025-06-18 (stdio: one host process per version; HTTP: one new session per version) | V17, V20, V21 |
| `initialize-changing-{stdio,http}-v*.txt` | `initialize` with 2025-11-25 and the unknown 2099-01-01; today both are answered with 2025-06-18 | V17, V20, V21 |
| `tools-list-content-v*.txt` | `tools/list` over all pages: each page's reply frame with the tools array cut out (`<tools>`), then one line per tool, sorted by name: name, UTF-8 byte length and SHA-256 of the tool's raw JSON. stdio and HTTP must both match the same file. A content change shows here only as a changed length or hash; what changed in a tool is reviewed through the contract baselines (`manifest/contracts`), recaptured and diffed in 7A-4 | V17, V20, V21 |
| `tools-list-order-v*.txt` | the tool names in wire order, `<page> <name>` | V17, V20, V21 |
| `tool-calls-{stdio,http}-v*.txt` | `GetToolUsage` success, a V4 error (unregistered tool name), an unknown tool (-32602), schema-invalid arguments (wrong type, undeclared argument) | V17, V20, V21 |
| `discovery-{stdio,http}-v*.txt` | `resources/list`, `resources/templates/list`, `prompts/list` | V17, V20, V21 |
| `tool-exceptions-{stdio,http}.txt` | exceptions thrown inside tools, see below | V21 |
| `progress-{stdio,http}.txt` | `notifications/progress` through the worker progress relay for a string and a number `progressToken`, each call ending with a V4 success | V21 |
| `cancellation-stdio.txt` | `notifications/cancelled` for a running call, on its own host: the test waits until the tool marks that it is running, cancels, waits until the tool marks that its token fired, and asserts that no reply to the call arrives before the next `ping` reply | V21 |
| `protocol-edges-{stdio,http}.txt` | unknown method (-32601), string request ids (`ping`, `tools/call`), `logging/setLevel`, `resources/read` and `prompts/get` with unknown names, a JSON-RPC batch of two pings (stdio: no reply today, a ping after it is answered; HTTP: 500 today) | V21 |
| `before-initialize-{stdio,http}.txt` | `resources/list` before `initialize` (HTTP: without a session id) | V21 |
| `http-content-type-accept.txt` | POST `initialize` sent as `text/plain` (415 today), GET with the session but without `text/event-stream` in `Accept` (406 today) | V21 |
| `session-state-stdio.txt` | the last `notifications/tiamcp/sessionState` push after initialize, one call and a ping | V21 |
| `http-session-errors.txt` | POST without a session id, with an unknown one (404), malformed JSON, a header version that differs from the negotiated one, an unsupported header version | V21 |
| `http-get-delete.txt` | GET and DELETE with and without a session, POST after DELETE (404) | V21 |
| `http-status.txt` | PUT and PATCH (405), forged `Host` and `Origin` (403, `HttpRequestBoundary`), POST whose `Accept` lacks `text/event-stream` (406) | V21 |

Release-independent behaviour (SDK boundary, HTTP status handling, progress, cancellation) is pinned once on V21.

### Tool exceptions

The `--wire-inject` host replaces five registered V21 foundation tools by fault tools that throw on request
(`mode`: `none`, `coded-invalid-params` and `coded-internal` = `McpException` with that `McpErrorCode`, `uncoded` = `McpException`
without a code, `unexpected` = `InvalidOperationException`). Each SDK tool kind is served the ways the product serves tools:

| Name used | Kind | Served as |
|---|---|---|
| `ListPlcBlocks` (ids 20-24) | `McpServerTool` subclass | bare: only the host session layers, so the exception reaches the SDK |
| `GetProjectInfo` (25-29) | `McpServerTool.Create` via `DeclaredToolMetadata.CreateToolCore` | bare |
| `ListPlcTypes` (30-34) | subclass | `McpServer.WrapTools`, as worker-executed catalog tools |
| `ListPlcTagTables` (35-39) | declared | `McpServer.WrapTools` |
| `GetPlcTypeInfo` (40-44) | subclass | `UsageHintTool(FoundationV4Tool)`, as foundation tools |

Without a fault (`none`, ids 20, 25, 30, 35, 40) every tool returns the reply its path accepts as success: a worker-shaped V4
envelope (structured content and its text mirror, built like the fixture worker's reply) on the worker path and from the declared
tool, a legacy `{"success":true}` reply on the bare and foundation paths. Each fault row therefore differs from its success row only
by the exception. Today:

- bare subclass: coded exceptions → JSON-RPC error with that code; uncoded `McpException` → -32603 with its message; any other
  exception → -32603 "An error occurred.";
- bare declared: every exception → `isError` result "An error occurred invoking '…'" (with the message for an `McpException`);
- worker-path subclass (31-34): V4 envelope with `evidence.exceptionType` of the exception; `InvalidParams` → `INVALID_ARGUMENT`,
  the others → `INTERNAL_ERROR`;
- foundation-path subclass (41-44): V4 envelope; `InvalidParams` and the unexpected `InvalidOperationException` →
  `INVALID_ARGUMENT`, coded internal and uncoded → `INTERNAL_ERROR`;
- worker-path declared (36-39): **these rows can only pin a parse-failure envelope today.** The SDK's declared tool turns every
  exception into an `isError` text result, which is not a V4 envelope, so the worker path reports `INTERNAL_ERROR` with
  `exceptionType: InvalidDataException` for all four. They still change if 2.4.0 lets a coded exception escape the declared tool
  (the envelope would then name `McpException`).

## Expected to change in 7A-2

Only these files carry the first-line marker `# Expected to change in 7A-2 ...`; the maintainer confirmed the differences on
2026-12-12 (ADR 0058, section "2026-12-12 7A-0 复核与维护者确认"):

- `initialize-changing-*` (confirmed difference 1): 2.4.0 echoes 2025-11-25 and answers the unknown version with -32022.
- `tools-list-order-v*` (confirmed difference 2): 2.4.0 lists tools in registration order. The content files must not change; if
  a tool's hash does change, the contract recapture in 7A-4 shows how.

`tool-exceptions-*` must stay byte-identical (decision 3: the SDK boundary maps exceptions as today). Every other change is a
wire difference to list for the maintainer; none of the other files is marked. The 7A-0 spike already predicts some in
`http-session-errors.txt` and `before-initialize-http.txt`: a POST without a session id is served today (the SDK issues a new
session) and gets 400 / -32000 in 2.4.0; a header version that differs from the negotiated one is served today and gets -32600 in
2.4.0; an unsupported header version is served today and gets 400 / -32022. Error texts of the other 4xx answers may also differ.

## Normalisations

`WireGolden.Normalize` replaces only values that differ between runs, never member names or structure:

1. Each `Mcp-Session-Id` the host issued, in headers and bodies, becomes `<session-id-N>` in the order issued (random per session).
2. `serverInfo.version` becomes `<version>` only when it is the test assembly's own version (today `1.0.0.0`, the version the SDK
   reports for the hosting exe). Any other value stays in the transcript, so a change of the reported version fails the test.
3. The values of `requestId`, `timestamp`, `sessionKey`, `createdUtc`, `utc`, `sinceUtc`, `ms`, `elapsedMs` and `diagnosticId`
   become `<key>`, in raw JSON and in the JSON text mirror inside `content[].text` (each quote escaped as backslash-u0022). The host
   generates them per call or session from `Guid.NewGuid()` or the clock.
4. On stdio, `notifications/tiamcp/sessionState` pushes (recognised by parsing each line's `method`) are taken out of the request
   transcripts. `SessionNotifications` sends them from its own loop through a one-slot channel that drops older states, so their
   number and their position relative to replies depend on timing; **the ordering of pushes relative to replies is not pinned**.
   `session-state-stdio.txt` pins their content once: the test waits for the settled push (no call in progress, the one call
   recorded, revision 1), then a one-second quiet window, and compares the last push.
5. HTTP response headers are recorded except `Date` (the clock) and `Server` (the Kestrel product token).

Two captures of all files were byte-identical, and the class passed five verification runs in a row.

## Platforms

Like `EngineHttpSessionTests`, the class starts `TiaMcp.FoundationHost.Tests.exe` and has no platform guard. The registered
`foundation` and `foundation-api` suites run only on Windows (the CI `foundation-suites` job runs on `windows-latest`); their
Linux and macOS minimums in `tests/test-suites.json` were not raised for these tests.
