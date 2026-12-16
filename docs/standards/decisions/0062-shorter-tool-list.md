# 0062 工具列表只留说明，验证状态与边注移到 GetToolUsage

- 状态：已采纳
- 日期：2026-12-16
- 决策者：维护者 2026-12-07 批准缩小工具列表、可选的 `compact` 档（省略 `outputSchema`），并要求评估 lite 是否一并省略；2026-12-08 批准从工具描述中移除重复的验证免责说明；2026-12-16 看过评估结果后批准 lite 也省略 `outputSchema`（原话：“都批准”）。
- 置信度：高。大小由九版宿主的 `tools/list` 实测；对 AI 选用工具的影响没有实测。
- 相关：
  - [ADR 0002](0002-native-behavior-by-family-acceptance.md)：其中“在工具描述中标明”一项由本 ADR 更改，其余不变。
  - [ADR 0010](0010-discovery-and-batch-tools-on-all-releases.md)：发现与桥接工具。

## 背景

- AI 客户端每轮对话都带着整个工具列表。4.6.4 的 lite 档约 430–520 KB，其中约三分之二是每个工具重复一份的同一个 V4 信封 `outputSchema`。
- 大多数描述末尾重复同一句验证说明，另有多种旧写法。它们不说明工具做什么，还会使模型误以为工具不能调用。
- MCP 规范中 `outputSchema` 是可选字段，没有它时仍可返回 `structuredContent`。工作台、插件技能和检查脚本都不从 lite 列表读取它。

## 决定

- **D1** `outputSchema`：
  - `compact` 的 `tools/list` 不带它，full 保留。宿主仍按 V4 信封生成和校验每个结果，服务器说明用一行写明信封字段。
  - lite 也不带它（维护者 2026-12-16 批准）。评估结果：它占 lite 列表约三分之二（V21 约 324 KB），所有工具内容相同；MCP 规范（2025-11-25）把它列为可选字段，没有它时仍可返回 `structuredContent`；本仓库没有客户端从 lite 列表读取它。代价是按它校验结果的外部客户端不再校验，需要时可用 full 档。不批准时只需让 lite 恢复该字段。
- **D2** 工具的完整描述只写一份。`ToolListText` 列出不进工具列表的句子和阶段标签，以及在列表中缩写的限制说明；`tools/list` 和 `tools-list.json` 去掉它们；`GetToolUsage(toolName)` 与 `FindTools` 返回完整描述，后者正是客户端认识列表外工具的入口。测试逐版核对去掉的每一句都在该工具的 `GetToolUsage` 中。
- **D3** 未经真机验收的工具不再在列表中逐个标注。属于 D1 行为族（ADR 0002）的工具，状态见 `GetToolUsage`、`behaviorCapabilities` 和每个结果的 `meta.behaviorPolicy` 与 `UNVERIFIED_BEHAVIOR`。离线生成工具和标准包工具不属于任何行为族，没有这些字段；尚未验证的内容只写在 `GetToolUsage` 的完整描述中，列表保留“不可直接导入”之类的限制。列表不得把未验收的行为写成已验收。
- **D4** 写入、删除、上线、下载、需要审批和不能撤销的说明必须留在列表中。
- **D5** 新增可选档 `compact`：`ReleaseCatalogData.CompactNames` 中的核心工具，加 `FindTools`、`CallTool`、`PreviewToolCall` 和 `RunReadOnlyToolBatch`，九版相同，小于 40 KB。默认仍为 lite。用 `--profile compact` 或 `TIA_MCP_PROFILE=compact` 选择，工作台不增加设置。
- **D6** 档位在会话开始时确定，会话中途不增删工具。

## 后果

- 正面：lite 列表缩小到约 120–170 KB，`compact` 约 33–35 KB，可用于工具数量或上下文有限的客户端。
- 负面与取舍：只看列表的客户端看不到验证状态，要从结果或 `GetToolUsage` 得知。`compact` 中多数工具要先用 `FindTools` 查找，多一次调用。
- 验证方式：`ToolListTextTests`、`ServedSizeBudgetTests`；契约捕获在 full 与 lite 下核对每个 `current` 入口的 `GetToolUsage` 都有验证说明；契约基线分别固定完整描述（`descriptionSha256`）和列表描述（`listedDescriptionSha256`）的哈希。
