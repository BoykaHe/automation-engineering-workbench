# 0058 升级官方 MCP C# SDK 2.4 与 MCP 2026-07-28，兼容旧客户端，会话显式有状态

- 状态：已采纳
- 日期：2026-12-12
- 决策者：维护者（2026-12-05 追加批准阶段 7，ARCH-7A–7C；2026-12-12 批准本 ADR 草稿并逐条选定 D1–D7：D1 选 A，D2 选 2.4.0，D3 选 stdio 同时服务新旧两个时代，D4 保持 `InvalidParams`，D5 管道锁定 2025-06-18，D6 阶段 7 立即独占执行并随 4.5 发布、收官后再恢复 4.5 其余功能，D7 局部 `#pragma` 带注释）
- 置信度：中（SDK 2.x 的部分行为取自官方源码主分支，开工前由 7A-0 用锁定的包版本复核）
- 相关：[ADR 0056](0056-architecture-blueprint-refactor.md)（本 ADR 只取代其第 2 条中对 MCP 协议修订的冻结）；[ADR 0038](0038-keyless-http-transport.md)（HTTP 不设密钥）；[ADR 0054](0054-no-check-loosening-without-approval.md)（检查不放宽）；[ADR 0043](0043-recording-maintainer-approvals.md)（批准记录）；[设计规范](../design.md) 第 4.1 节与偏差 MCP-01、MCP-15；[标准说明](../README.md)中的 PRO-03、PRO-08、PRO-13；[v4.5.0 发布说明](../../releases/v4.5.0.md)（ARCH-7A–7C 随 4.5 发布）

## 背景

项目仍使用官方 MCP C# SDK `ModelContextProtocol`、`.Core`、`.AspNetCore` 的 0.3.0-preview.4（2025-08-20），协商的最高修订是 2025-06-18。ADR 0056 第 2 条在阶段 0–6 期间冻结了线格式，其中包括协议修订。

官方现状（2026-12-12 核对，出处见文末“参考资料”）：

- SDK 已发布 1.0（2026-02-25）和 2.0（2026-07-28）。当前是 2.4.0（2026-11-07）和 2.4.1（2026-12-04）。Core 仍提供 netstandard2.0，net48 测试夹具可以继续使用。
- MCP 现行修订是 2026-07-28，主要变化如下：
  - 取消协议层会话和 `Mcp-Session-Id`，也取消 `initialize`。
  - 每个请求在 `_meta` 中携带协议版本和客户端能力。服务器必须实现 `server/discover`。
  - 结果必须带 `resultType`，列表结果必须带 `ttlMs` 和 `cacheScope`。
  - HTTP 上关闭响应流即为取消，并取消 SSE 续传。
  - 新增错误码 -32020 到 -32022。
- SDK 2.x 的 HTTP 默认改为无状态，每个请求单独处理。服务器仍接受 2024-11-05、2025-03-26、2025-06-18、2025-11-25 的 `initialize`，并原样回应客户端请求的修订。SDK 提供三种会话模式：`Stateful`、`StatefulForInitializeClients`、`Stateless`。

本项目的 HTTP 宿主为每个 MCP 会话创建一个 worker 和一套 V4 会话状态，包括绑定的工程、租约、暂存区和审批上下文（设计规范第 4.1 节）。如果沿用 SDK 2.x 的无状态默认值，每个 POST 都会新建并销毁一个 worker，跨调用的绑定会丢失，客户端重发的写请求可能落到新的 worker 上。因此升级时必须显式决定会话模式，不能继承默认值。

迁移面（master `c148d216d`）：

- src 中约 190 个文件、tests 中约 200 个文件引用 SDK 命名空间。
- `CallToolResult.StructuredContent` 由 `JsonNode` 改为 `JsonElement`。受影响的是 src 中 55 个文件，以及 tests 中 229 个文件约 2,500 处。
- 242 处带错误码的 `McpException` 要改为 `McpProtocolException`。否则这些 JSON-RPC 错误会悄悄变成 `isError` 结果。
- `IMcpServer` 等接口和两个工厂类已删除。项目自有的静态类 `McpServer` 与 SDK 新的 `McpServer` 类重名。
- 中继的 `SseClientTransport` 已更名，Operator 管道的客户端改为先探测 `server/discover`。

## 选项

1. 维持 0.3.0-preview.4 和 2025-06-18。预览版 SDK 不再维护，客户端逐步转向 2026-07-28，PRO-03、PRO-13 也无法核销。
2. 升级到 SDK 2.4，只服务旧修订：HTTP 和 stdio 都只接受 `initialize`。改动最小，但无法满足计划中“适配 2026-07-28”的要求。
3. 升级到 SDK 2.4，按“双时代”服务器实现：
   - 旧客户端照旧使用有状态会话。
   - 新协议由 SDK 产出。
   - 会话模式显式配置。
   - V4 信封、工具名、参数名、管道名和 worker 协议都不变。

## 决定

采用选项 3，具体如下。

### 1. 版本

- 三个 SDK 包统一升级到 **2.4.0**（D2）。2.4.1 默认写出用户定义的 null 属性，工具清单和结果可能多出 `null` 字段，契约重捕获之后作为单独的补丁升级评估。
- `Microsoft.Bcl.Memory` 等传递依赖按 SDK 要求同步升级。新增的运行时 DLL 在 `delivery-files.json` 中列出（ADR 0056 第 1 条允许新增程序集文件）。

### 2. 协议修订与兼容

宿主支持 2026-07-28，同时继续接受 2025-06-18、2025-11-25、2025-03-26、2024-11-05 的 `initialize` 客户端。旧客户端协商到的修订和今天相同，回应的线格式（结果、错误码、通知顺序）保持不变；SDK 自身带来的差异逐项列出，再由维护者确认。

### 3. HTTP 会话模式

HTTP 显式设置 `SessionMode = Stateful`，不继承 SDK 默认值（D1 选 A）。

- 所有 HTTP 客户端走 `initialize` 会话，每个会话一个 worker，与现在相同。
- 只说 2026-07-28 的客户端收到 400 和 -32022。SDK 双路径客户端会自动回退到 `initialize`。
- HTTP 不运行在 2026-07-28 上，因此 PRO-03、PRO-08 对 HTTP 不适用。
- 不改任何工具参数。
- 未采用的方案：B（`StatefulForInitializeClients` 加 PRO-09 规定的服务器签发绑定句柄，新客户端每次调用传入句柄，需给八版有状态工具增加可选参数，约多 3–4 轮实现）登记为 4.7 候选，与 MCP-01、PRO-09 一起处理；C（所有新客户端共用一个宿主级会话）违反 PRO-08 和会话隔离，不采用。

### 4. 会话路由与重发

以下要求对所有会话模式都成立：

- 一个 MCP 会话始终路由到它自己的 worker。
- 无状态的 `initialize` 请求，或缺少会话标识的请求，不会创建 worker。
- 客户端用新请求号重发同一写请求时，不重放结果未知的写入。宿主沿用现有的未结写入记录（`Unsettled`）和写入摘要拒绝重发。

### 5. 取消（核销 PRO-13）

- Streamable HTTP 上客户端断开即为取消：
  - 尚未派发到 worker 的调用直接取消。
  - 已经派发的写入不中途打断，结果记为 `outcome: unknown` 并登记为未结写入（WS-25）。
- stdio 上 `notifications/cancelled` 的处理不变。

### 6. stdio 与 2026-07-28

stdio 上由 SDK 提供 `server/discover`、`resultType`、`ttlMs`、`cacheScope` 和请求元数据校验，不手写协议字段（PRO-03）。stdio 同时服务新旧两个时代（D3）。

stdio 进程按构造只服务一个客户端，V4 会话状态以进程为作用域。这一点作为 PRO-08 在 stdio 上的解读写入标准说明，MCP-01 偏差保留到 4.7 的绑定句柄落地。

### 7. 错误语义

参数校验失败继续返回 JSON-RPC `InvalidParams`，与今天一致。所有带错误码的 `McpException` 一一改为 `McpProtocolException`，不改变哪些失败是协议错误、哪些是 `isError` 结果。（D4）按 2025-11-25 的建议改为 `isError` 对旧客户端也是线格式变化，不在阶段 7 做，宜与 TL-30（错误对象的 `retryable`）一起另行处理。

### 8. 本机管道与中继（ARCH-7C）

- Operator 管道的 MCP 客户端和服务器随 SDK 升级。
- 客户端显式锁定协议修订 2025-06-18（D5），使管道上的线格式与今天相同，包括会话状态推送通知。改为协商 2026-07-28 并把状态推送改为 `subscriptions/listen` 不在阶段 7 做。
- stdio-HTTP 中继改用 `HttpClientTransport`，对新旧两个时代都透传必需的请求头和取消。

### 9. 继续冻结的内容

ADR 0056 第 2 条除协议修订以外全部保持：

- 工具名和参数名；
- V4 信封的 JSON 字段名和八版输入、输出 schema 语义；
- 三条命名管道名；
- Worker 协议 2；
- ADR 0056 第 1、3、4 条。

另外保持不变的还有：

- HTTP 不设访问密钥（ADR 0038），不启用 SDK 2.x 的 OAuth 与授权功能；
- 拒绝通配地址和公网绑定地址；
- 每个请求的 Host 和 Origin 校验与 403 审计（PRO-18）；
- 写工具审批（审批走工作台管道，不使用 elicitation 或 MRTR）。

### 10. 实施约定

- SDK 的服务器类型在项目命名空间 `TiaMcp.ToolPipeline.ModelContextProtocol` 内用文件级别名引用（例如 `SdkMcpServer`），不改名项目的静态类 `McpServer`（STRUCT-FREEZE-1）。
- `StructuredContent` 的 `JsonNode` 与 `JsonElement` 互转只放在一处边界辅助方法中；测试使用同一个辅助方法，断言数量不变。
- SDK 的实验或过时诊断（`RunSessionHandler` 上的 MCPEXP002、有状态选项上的 MCP9006）在使用处逐个以 `#pragma` 抑制并写明理由，不加工程级 NoWarn（D7）。按 ADR 0054 这不属于放宽检查。
- 阶段 7 立即独占执行，随 4.5 发布（D6，取代 2026-12-11“随 4.6 发布”的安排）；阶段 7 收官后再恢复 4.5 其余功能。独占期间不开改动 `src/Host` 的分支。

## 后果

**正面：**

- 使用受支持的稳定版 SDK。
- 能在 stdio 上与只说 2026-07-28 的新客户端协商；HTTP 上待 4.7 的绑定句柄。
- PRO-03、PRO-13 核销。PRO-08 按适用范围核销，4.7 绑定句柄落地后完整核销。
- 设计规范偏差 MCP-15 关闭。

**负面与取舍：**

- 迁移面大。测试侧 `StructuredContent` 约 2,500 处，靠脚本化改写和断言计数核对。
- SDK 的序列化差异（字段顺序、新增字段、null 写出、错误码与 HTTP 状态码）会让契约基线和生成目录变化，必须用正式工具重捕获并逐项列出。
- 只说 2026-07-28 的 HTTP 客户端无法连接（D1 选 A），需在发布说明中写明。
- 有状态模式在 SDK 2.x 中标为过时（MCP9006），将来 SDK 移除时须改用 B。

**后续工作：**

- 更新设计规范第 4.1 节、偏差 MCP-01 与 MCP-15、标准说明中 PRO-03/08/13 各行（以及对应的发布工具记分卡测试向量）和操作手册。
- 在开发计划中把 ARCH-7A–7C 拆成子批：7A-0 用锁定的包复核 SDK 行为；7A-1 升级前固定线格式；7A-2/7A-3 升级与代码、测试迁移；7A-4 契约与目录重捕获；7B-1 会话模式与路由；7B-2 断开即取消与不重放；7B-3 stdio 新协议；7C-1/7C-2 中继与管道客户端；7C-3 按修订参数化的传输检查与文档；最后 `merge-check -All` 与完整 `prepare`。
- 在 4.7 候选中登记“绑定句柄与无状态 HTTP”。

## 验证方式

1. **升级前固定现状（7A-1）。** 在 0.3 上加线格式特征测试，覆盖以下内容：
   - stdio 和 HTTP 上 2024-11-05、2025-03-26、2025-06-18 三个修订的 `initialize`；
   - `tools/list` 全分页；
   - 工具成功、V4 错误和协议错误（未知工具、参数无效、内部错误）；
   - 进度通知、取消；
   - 资源与提示列表；
   - HTTP 的 400、403、404、405 应答。

   覆盖 V17、V20、V21 三版的离线夹具。升级后，对旧客户端的输出逐字节一致；例外差异逐项列出，并经维护者确认。
2. **契约与目录。** 八版运行 `Snapshot-ToolContracts.py capture` 后 `compare`，不得有破坏性变化；再依次运行 `generate-catalogs`、`generate-tool-usage`、`generate-tool-counts`，以及 `check-tools-list`。差异逐项写入合并报告。
3. **会话与路由。** 测试覆盖：
   - 两个 HTTP 会话对应两个 worker；
   - 同一会话的调用都到达同一个 worker 进程；
   - 缺少会话标识的 POST 返回 400，且不创建 worker；
   - 只说 2026-07-28 的 HTTP 请求得到 400 和 -32022；
   - 断开连接分“派发前”和“派发后”两种情形，后者结果为未知且不重放。
4. **传输检查只增不减。** 保留现有 2024-11-05、2025-03-26 的检查。`Test-FoundationTransport.py`、`Test-StdioFraming.py` 新增按修订参数化的用例（2025-06-18、2025-11-25、2026-07-28）和会话隔离用例。`HttpRequestBoundaryTests`、`HttpHostOptionsTests` 不改。
5. **本机管道。** `OperatorSessionTests`、`OperatorProtocolTests` 和工作台操作端测试不改断言。
6. **合并与发布。** 每个子批通过主机 `merge-check`。阶段结束时运行 `merge-check -All` 和完整 `prepare`，包括八版 STDIO/HTTP 传输门禁、交付包文件清单对比和旧版更新器的升级路径。

## 参考资料

- MCP 规范 2026-07-28：[变更说明](https://modelcontextprotocol.io/specification/2026-07-28/changelog)、[版本协商](https://modelcontextprotocol.io/specification/2026-07-28/basic/versioning)、[Streamable HTTP](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http)；2025-11-25 [变更说明](https://modelcontextprotocol.io/specification/2025-11-25/changelog)。
- 官方 C# SDK：[发布记录](https://github.com/modelcontextprotocol/csharp-sdk/releases)、[2.0 发布公告](https://devblogs.microsoft.com/dotnet/announcing-v20-of-the-official-mcp-csharp-sdk/)、[无状态与会话](https://csharp.sdk.modelcontextprotocol.io/v2/concepts/stateless/stateless.html)、[`HttpServerSessionMode`](https://csharp.sdk.modelcontextprotocol.io/v2/api/ModelContextProtocol.AspNetCore.HttpServerSessionMode.html)、[版本策略](https://csharp.sdk.modelcontextprotocol.io/v1/versioning.html)、[NuGet 包](https://www.nuget.org/packages/ModelContextProtocol.Core)。
- 工程规范 v2.0 草稿 [`mcp/01-protocol.md`](https://github.com/asckye/engineering-standards/blob/v2.0/mcp/01-protocol.md)（PRO-03、PRO-08、PRO-09、PRO-13）。

## 2026-12-12 7A-0 复核与维护者确认

7A-0 用锁定的 2.4.0 包（`2.4.0+4cbf42ef1`）与现行 0.3.0-preview.4 逐项实测。上文决定不变，以下按实测更正或补充：

- **断开即取消（第 5 节）：** 有状态模式下，SDK 不会因旧时代 POST 的响应流被关闭而取消工具调用；只有 2026-07-28 的请求在断开时被取消。宿主须自行把每个 POST 的请求中止信号接到对应调用的取消上（7B-2）。`notifications/cancelled` 照常生效。
- **错误语义（第 7 节）：** SDK 2.x 改变了工具内异常的映射，方向因工具类型而异：子类工具中未带错误码的异常由 JSON-RPC -32603 错误变为 `isError` 结果；`McpServerTool.Create` 生成的声明式工具中带错误码的异常由 `isError` 结果变为 JSON-RPC 错误。维护者确认保持今天的线格式：在 SDK 边界统一映射，使两类工具对旧客户端的错误回应与升级前相同；7A-1 的线格式特征测试覆盖两类工具。
- **被拒绝的 `initialize`（第 4 节）：** SDK 在拒绝 `initialize` 时仍会建立会话并运行会话回调。宿主不得因此启动 worker，7B-1 加测试并处理。
- **新协议请求的应答（验证方式第 3 条）：** 有状态 HTTP 上，只有带 `MCP-Protocol-Version: 2026-07-28` 请求头的请求得到 400 与 -32022；不带该头时得到 400 与 -32000。
- **实验与过时诊断（第 10 节）：** 现有接线只触发 `RunSessionHandler` 上的 MCPEXP002；设置 `SessionMode = Stateful` 不触发 MCP9006，只有 `IdleTimeout` 等仅限有状态的选项才会触发，本项目未使用。“有状态模式标为过时”一句相应改为“仅限有状态的选项标为过时”。
- **依赖：** `Microsoft.Bcl.Memory` 必须升到 10.0.14 或更高（现行 9.0.14 还原失败），`Microsoft.Extensions.AI.Abstractions` 随 SDK 升到 10.11.0；非 Web 工程新增 `Microsoft.Extensions.Caching.Abstractions` 程序集，按 10.0.16 系列固定版本并列入交付清单。
- **其余确认：** 旧修订握手原样回应；会话回调每个会话只运行一次；stdio 同时服务新旧两个时代，旧握手或首条有完整现代元数据的非发现请求锁定时代（7B-3 更正）；项目自有的 stdio 分帧传输无需修改；stdio 上旧客户端的进度与取消通知与升级前逐字节相同；管道客户端可锁定 2025-06-18 且照常收到推送；`HttpClientTransport` 按两个时代正确携带请求头。

维护者 2026-12-12 确认以下三项旧客户端可见差异：

1. 接受：客户端请求 2025-11-25 时原样回应 2025-11-25（升级前回 2025-06-18）；`initialize` 请求未知修订时返回 -32022 错误（升级前降级回 2025-06-18）。这是规范要求的行为，正常客户端只请求自己支持的修订。
2. 接受：`tools/list` 由散列顺序改为注册顺序。契约基线与工具清单用正式工具重新生成，差异写入合并记录。
3. 保持：工具报错的线格式不变，做法见上文“错误语义”。

## 2026-12-13 7A-4 捕获与维护者补充确认

维护者确认以下 SDK 2.4.0 在旧修订上的附加差异，并批准正式重抓。V17、V20、V21 共 50 项线格式测试的对照文件见 [WireGolden](../../../tests/Host/TiaMcp.FoundationHost.Tests/Fixtures/WireGolden/README.md)。本次累计 30 份文件变化，其中 9 份对应先前批准的修订协商和工具顺序，另有 21 份。

- `initialize-changing-{stdio,http}` 各三版采用 2025-11-25 原样回应和未知修订 -32022。`tools-list-order` 三版只改顺序，逐工具内容及分页核对保留。
- `discovery-{stdio,http}` 各三版的提示按注册顺序列出，按名称核对的定义相同，V17 有 19 个，V20、V21 各 30 个。
- HTTP 在流响应等位置增加 `X-Accel-Buffering: no`，共 80 行。`initialize-http` 和 `tool-calls-http` 各三版以及 `progress-http`、`tool-exceptions-http` 只增加该头。工具的 V4 信封、参数错误、两类工具的异常映射和进度通知不变。
- `before-initialize-http`、`http-session-errors` 中没有会话的非初始化 POST 从 200 改为 400/-32000，不再分配会话，后续合法会话的归一化编号由 2 变为 1。会话内切换修订返回 -32600，未知修订请求头返回 400/-32022。无效 JSON 与 `protocol-edges-http` 中的批请求从 500 改为 400/-32600。
- `http-get-delete` 更新 GET 缺会话时的说明。它与 `http-status`、`http-content-type-accept`、`http-session-errors` 中错误应答的空字符串 id 按是否有请求号改为 null 或原请求号。`protocol-edges-{stdio,http}` 中未知资源从 -32602 改为 -32002。工具入参错误仍为 -32602。

八版契约在 full、lite 下用正式捕获工具重抓并比较，V14SP1、V15.1、V16、V17、V18、V19、V20、V21 的完整工具数分别为 291、332、358、381、406、482、503、522。八份基线逐字节相同，三个目录生成器的 14 个输出无差异。

### 依赖复核

- 宿主的三个 MCP 包均从 0.3.0-preview.4 升到 2.4.0。宿主和工作台的 `Microsoft.Extensions.AI.Abstractions` 从 9.7.1 升到 10.11.0。工作台的 Core 同步更新，`DependencyInjection.Abstractions` 与 `Logging.Abstractions` 由 9.0.5 升到 10.0.14。
- ToolPipeline 新增 `Microsoft.Extensions.Caching.Abstractions` 10.0.16。宿主通过 `Microsoft.AspNetCore.App` 使用该程序集，工作台仅引用 SDK Core。两者 Release 输出未新增或删除 DLL。八版 worker 的还原依赖无差异。[交付清单](../../../content/scripts/operations/delivery-files.json) 已包含 `runtime/` 前缀，无需增加规则。最终 ZIP 仍须在阶段验收时比对。
- 不交付的 net48 harness 使用 Core 2.4.0、AI.Abstractions 10.11.0。Bcl.Memory 从 9.0.14 升到 10.0.16，DependencyInjection.Abstractions、Logging.Abstractions、DiagnosticSource、Channels 分别从 8.0.2、8.0.3、8.0.1、8.0.0 升到 10.0.14，新增 Bcl.TimeProvider 8.0.1、System.Collections.Immutable 10.0.14。

维护者 2026-12-13 阶段 7 等价迁移常设批准仅适用于 SDK 迁移引起的等价适配。按 ADR 0043 逐项复核并记录，保留工具契约、错误语义和检查强度。运行时读取的引用身份在 `PutGetResult` 解析处验证，跨 SDK 分派另核对两次调用的唯一样本、完整内容、调用次数、工具名与路径。

### stdio 协议选择复核（7B-3）

SDK 2.4.0 的 `server/discover` 是探测请求。V21 的独立进程测试在探测后发出旧版 `initialize`，协商和 `tools/list` 应答与直接握手的进程逐字节一致。V17、V20、V21 在带完整元数据的现代 `tools/list` 之后拒绝旧版握手，也拒绝缺少版本、缺少客户端能力或使用未知修订的请求。已初始化的旧版进程拒绝现代发现请求。两代连接中同一工具的定义、V4 信封与错误按 [WireGoldenModernTests](../../../tests/Host/TiaMcp.FoundationHost.Tests/Transport/WireGoldenModernTests.cs) 逐项核对。
