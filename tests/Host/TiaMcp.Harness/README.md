# 保留的程序集检查夹具

`prepare` 为包内审批检查构建本工程。`Golden/` 中的文件也由 offline 注册套件嵌入，不能随 PLC 模拟删除。

第一个参数是包内的 PLC worker 路径（例如 `runtime/v21/worker/TiaMcp.PlcWorker.21.exe`），第二个参数选择模式。

| 用途 | 模式 |
|---|---|
| Foundation host 传输 | `host-build-no-tia`、`packaged-start-no-tia`、`http-start-no-tia` |
| 工具管道与 worker 监督 | `concurrency-only`、`staging-sessions-only`、`worker-supervisor-only` |
| PLC 名称匹配 | `test-match-plc-name` |
| 子进程标准输入 | `child-stdin-only` |
| 适配器 HMI 画面遍历 | `hmi-traversal-only` |
| 工程 API 形状 | `engineering-api-only` |
| 硬件与用法契约 | `hardware-contracts-only`、`usage-contracts-only` |

V20/V21 传输检查使用同一包内的 Foundation host 和本工作树 `merge-check` 构建的 SDK worker 夹具。net48 程序集从 worker 所在目录加载；worker 不带 TiaMcp.Logic 与 MCP SDK，harness 自带 net48 ModelContextProtocol.Core 依赖并从输出目录的 `logic-net48/` 加载自己引用的 Logic 构建。net10 检查从该版本的 host 目录加载 ToolPipeline 及其随包依赖：包内为 worker 的上级目录，也可用 `--host-directory <Foundation host 输出目录>` 显式指定（例如 `artifacts/bin/TiaMcp.FoundationHost/release`）。第三个参数传 `TIA_V20_PublicAPI` 或 `TIA_V21_PublicAPI` 目录；省略时从 `TIA_MCP_TEST_PUBLIC_API_ROOT` 或仓库 `sdk/` 查找。硬件与用法契约保留第三个位置参数。

仅给出程序集路径时，默认分支先检查子进程标准输入，再运行 Foundation host 传输检查。子进程夹具 `stdin-hex-fixture` 使用第一个参数，在加载程序集前运行。

PREP-SLIM 删除了 `Test-PlcHarness.py`、对应 file app、`--plc` 入口及其专用模拟模式。`engineering-api-only`、`hardware-contracts-only`、`usage-contracts-only`、`child-stdin-only` 和 `hmi-traversal-only` 由注册套件 `harness`（`tests/Host/TiaMcp.Harness.Tests`）对 V20、V21 八版构建 worker 运行，每条 `PASS` 一行，同一套件还运行 V20/V21 原生安全自检；net10 领域形状模式（`DomainShapeProgram`）同时作为 `tool-pipeline` 的进程内行运行。传输与工具管道模式只包装 `merge-check` 已直接运行的检查。详见[验证](../../../docs/manuals/validation.md)。
