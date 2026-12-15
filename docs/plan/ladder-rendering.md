# 梯形图渲染优化方案

状态：现行 · 最后核对：2026-12-14

本文把工作台只读梯形图的缩放、布局、交互和离线状态展示拆成可独立验收的实施任务，供开发与评审使用。

## 交付顺序

**建议先交付缩放和适应宽度，再改共享布局。** 用户打开长网络时能先看全图，再放大阅读具体引脚。第二批保留元件和导线的身份，让用户能顺着逻辑查变量。紧凑排版和能流显示都依赖这层信息。

第一阶段已排入 4.6-C（LADDER-1，维护者 2026-12-14 批准），其余阶段仍是待评审的实施提议，未排入版本。范围和放行条件以[主计划](plan.md)为准。单独维护本文是为了让各批次共用同一组代码入口、几何约束和回归样例，避免把实施细节和未批准的功能写进版本承诺。

| 顺序 | 用户可见结果 | 前置条件 | 可独立交付的边界 |
|---|---|---|---|
| 准备 | 有可复查的原图和几何数据 | 现有离线样例 | 增补测试，产品无变化 |
| 第一阶段 | 缩放、适应宽度、恢复原始大小、折叠网络 | 准备完成 | 只改工作台，现有 SVG 和 HTML 保持原样 |
| 第二阶段 | 标准视图外观不变，元件、引脚和线段可分别定位 | 准备完成，可与第一阶段独立开发 | 按解析、几何、输出三步迁移，每步比较旧输出 |
| 第三阶段 | 查找同一变量、追踪连线、定位被调用块 | 第一、二阶段 | 使用当前文档和已加载的块清单 |
| 第四阶段 | 紧凑排版、地址双行显示、局部并联对齐 | 第二阶段，复用第一阶段视图 | 先让工作台用户主动选择，标准模式保持默认 |
| 第五阶段 | 大块滚动、折叠和刷新更平稳 | 取得前后可比的测量记录 | 只采用测量证明有效的优化 |
| 第六阶段 | 用离线样本查看触点、导线和数值的变化 | 第二、三阶段，另行确认需求 | 只接收离线状态帧，实际在线监控另立任务 |

第一阶段结束即可评估阅读体验。若主要困难是查找变量，下一批优先做第三阶段。若主要困难是屏幕容纳的程序段太少，第二阶段后可先做第四阶段。

## 现状和参考取舍

### 用户打开块时经过的代码

| 环节 | 现有实现 | 对改造的影响 |
|---|---|---|
| 读取 | [EngineeringViewModel.Document.cs](../../src/Workbench/App/Pages/Project/EngineeringViewModel.Document.cs) 的 `OpenXmlAsync` 和 `ReadFocusedBlockAsync` 调用 `FromXml`，后者还会补齐元数据 | 两条入口都要测。标签返回可能晚于首屏，不能覆盖用户后来打开的块 |
| 选择展示方式 | [ProjectLadderNetwork.cs](../../src/Workbench/App/Pages/Project/ProjectLadderNetwork.cs) 按编译单元取 FlgNet，同时保留 `FromListing` 的逻辑摘要 | 有图时使用原始网络，缺图时保留摘要。不要从显示字符串反推连接 |
| 识别与布局 | [PlcLadderDrawing.Network.cs](../../src/Core/Logic/ModelContextProtocol/Builders/PlcLadderDrawing.Network.cs) 中的 `NetworkSvg` 识别元件、引脚和操作数，`JoinRoutingWires` 合并纯布线节点 | 现有合并会新建连接集合。应在合并前保留来源线号和端点 |
| 行列分配 | [LadLayoutEngine.cs](../../third_party/TiaGitAddIn.Core/Services/LadLayoutEngine.cs) 的 `AssignColumns` 取最长前驱路径，`AssignRows` 让第一条分支沿主行延伸 | 已支持嵌套并联。保留第三方实现作通用布局，新增规则放在自己的代码中 |
| 坐标与布线 | `Measure` 根据换行、标题和引脚计算占位，`DrawWire` 以源、目标之间的竖线连接各水平段 | 行高、列宽与引脚位置相互影响，压缩时必须一起检查 |
| 输出修正 | [PlcProgramRenderer.cs](../../src/Core/Logic/ModelContextProtocol/Builders/PlcProgramRenderer.cs) 的 `PrimerSvg` 和 `AlignRungOutputs` 读回 SVG 路径，修正触点、线圈、TON、母线和标签 | 目前部分端点通过正则和坐标反查。改成先确定最终几何，再输出路径 |
| 桌面绘制 | [ProjectLadderDiagram.cs](../../src/Workbench/App/Pages/Project/ProjectLadderDiagram.cs) 的 `Draw` 读取 `viewBox`，把图元转换成 WPF 的 `Path` 和 `TextBlock` | SVG 组有 `data-uid`，桌面控件遍历后没有保存组到图元的索引。数据上下文变化时会清空并重建子元素 |

### 采用哪些做法

参考范围限于工控技术平台关联的 [Primo 编程仿真页](https://plc_simulation_3d.gkongjs.com/)。调查时查看了[网格编辑模块](https://plc_simulation_3d.gkongjs.com/assets/edit--uIke_ba.js)、[绘制与状态更新模块](https://plc_simulation_3d.gkongjs.com/assets/index-BUN7FRPf.js)和[图形样式](https://plc_simulation_3d.gkongjs.com/assets/index-I-sPWEIB.css)。这些资源名随构建变化，未验证独立聊天页的实现。实施和测试使用仓库自己的代码与夹具，无需访问对方服务。

| 参考做法 | 在工作台中的选择 | 理由 |
|---|---|---|
| 视口缩放和独立选中层 | WPF 视图变换和覆盖层 | 保留主题、键盘、辅助功能和原生控件 |
| 串联累加宽度，并联累加高度 | 只在可以证明入口和出口的局部区域使用 | 保留多输出、共享引脚、断开子图及未知指令 |
| 基础网格约为 100 × 66 | 用作紧凑模式试排起点 | 两端字体和标注规则不同，不能按比例压缩所有元素 |
| 网格位置和程序节点相互映射 | 用有作用域的节点、引脚、网络和线段标识 | 同一变量可以出现多次，同一个 UId 也能在不同程序段中重复 |
| 对直接连通的导线分组，只更新变化项 | 优先复用 FlgNet 的连接关系，分别维护结构高亮和状态高亮 | 交叉的线未必相连。静态连接关系不能证明运行时导通 |

### 保留的范围

- 保持原生 WPF、静态 HTML 和既有文件格式。工作台的缩放、选中、折叠和状态帧均不写回 XML，也不写入导出的图册。
- [BlockRow.cs](../../src/Workbench/App/Pages/Project/BlockRow.cs) 的语言判定同时接收 LAD、FBD 和对应的安全语言。新串并联规则先只用于普通 LAD。其余语言保留现有显示及降级行为，安全程序不参与离线能流推演。
- 沿用 `MaxNetworks`、`MaxElements`、`MaxNetworkSourceChars` 和原有读取限制。单网络失败保留其摘要与提示，后续网络仍可打开。整块超出网络预算时继续展示原有列表。
- 不改 MCP 工具名、参数、结果、错误语义、审批和 Openness 调用顺序、参数或线程。无新增在线读取、写入、工程导入、下载、强制变量或拖动改程序功能。

## 准备工作与基线

1. 在 [PlcProgramRendererTests.cs](../../tests/Openness/TiaMcp.Offline.Tests/PlcProgramRendererTests.cs) 复用 `SymbolBounds`、`VerticalBranches`，补充端点归属、文字边界和分支连接断言。新增测试使用现有夹具，保留原有全部断言。
2. 在 [ProjectPageInteractionTests.Ladder.cs](../../tests/Workbench/TiaOpenness.Gui.Tests/ProjectPageInteractionTests.Ladder.cs) 复用 WPF 测量和排列方式，记录面板尺寸、标签实际边界、图元数量及元数据补齐前后的选择状态。
3. 分别记录文件打开、网络几何计算、WPF 首次排列和元数据补齐所用时间。首屏与全部网络完成分开计时，记录样例、窗口宽度、缩放、主题、DPI、硬件和构建配置。后续比较使用相同输入和环境。
4. 核查下列样例。尺寸取自已有 HTML 中的 `viewBox`，仅用于标准模式对照。它们不能代表真实项目的平均耗时或图面密度。

| 输入和位置 | 当前观察 | 后续验证 |
|---|---|---|
| [基础 LAD](../../tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/templates_mcp-full-e2e-verify_plc_blocks_MCPVerify_FC_LAD.xml.html) 的前两个网络 | 三元件串联 640 × 138，双支路并联 640 × 242 | 标准模式保留坐标，紧凑模式减少空白 |
| [嵌套和三路并联](../../tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/BranchShapes.xml.html) 的两个网络 | 均为 640 × 346，第一幅触点中心纵坐标为 64、168、272 | 验证内外汇合点、行距及短支路补线 |
| [带右侧标注的功能块](../../tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/BoxParts.xml.html) 的第十个网络 | 画布和母线宽 640，输出标签在右母线内侧 | 末端功能块按标签宽度停在母线左侧 |
| [串口接收与三条处理路径](../../tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/ReceiveBranches.xml) | 含 RCV_PTP、数组、门控触点、MOVE 和 Chars_TO_Strg | 精确检查每条分支接入的引脚、方向、实例和目标类型 |

## 第一阶段 · 让长网络容易阅读

**交付目标**　在不改变标准图形坐标的前提下，让用户在窄窗中看全网络，随后回到原始大小核对细节。

| 修改位置 | 操作 |
|---|---|
| [BlocksView.xaml](../../src/Workbench/App/Pages/Project/BlocksView.xaml) 的 `LadderToolbar`、`LadderPanel` 和网络模板 | 在图形模式提供缩小、放大、适应宽度和 100% 命令。网络标题加折叠按钮，折叠后保留编号、名称和异常提示 |
| [BlocksView.xaml.cs](../../src/Workbench/App/Pages/Project/BlocksView.xaml.cs) 的 `UpdateEditor`、`OnDocumentChanged`、`Dispose` | 管理当前块的视图状态，切换到文本时停用图形快捷键，切块和释放时清理旧订阅 |
| `ProjectLadderDiagram.cs` 的 `MeasureOverride`、`ArrangeOverride` | 保留原始坐标。在外层容器应用统一缩放并向滚动容器报告缩放后的范围，避免只缩放画面导致滚动边界错误 |
| 新增 `Pages/Project/LadderViewport.cs` | 封装缩放比例、滚轮锚点换算、视口宽度变化及折叠状态。禁止在缩放时调用 `FromXml` 或 `NetworkSvg` |
| [Strings.ProjectPages.cs](../../src/Workbench/App/Localization/Strings.ProjectPages.cs) | 补齐中英文命令、快捷键提示、缩放比例和自动化名称 |

交互规则如下。

1. 默认以原始大小打开。手动比例对当前块统一生效。适应宽度模式按各网络的可用宽度单独计算，短网络保持原始大小。比例按可用宽度除以完整画布宽度求得，不能写死为 640。过窄时保留滚动，避免文字缩小到无法阅读。
2. 普通滚轮继续纵向浏览。Ctrl 加滚轮围绕指针缩放。工具栏命令支持键盘操作。恢复 100% 时以当前网络为锚点，保持阅读位置。
3. 元数据补齐或图文切换时保留当前网络和折叠状态。换块时清理。数据来自逻辑摘要时仍允许折叠，禁用没有作用的图形命令。

**验收**　在窄于、等于和宽于画布的窗口中验证右侧标签可达，缩放后无裁切、滚动死区或重复解析。验证图文切换、折叠后焦点、键盘操作和高对比主题。单块与图册 HTML 必须逐字节不变。

## 第二阶段 · 保留连接身份并统一几何计算

**交付目标**　每个图形都能追溯到原始元件、引脚或导线。SVG 和 WPF 使用同一套最终坐标，逐步消除对路径字符串的反向解析。

下列新增核心文件均放在 `src/Core/Logic/ModelContextProtocol/Builders/`。文件名是实施建议。核心层同时面向 [net48 和 net10.0](../../src/Core/Logic/TiaMcp.Logic.csproj)，只保存数字、文本、集合与标识，不引用 WPF 类型。桌面端通过[现有项目引用](../../src/Workbench/App/TiaOpenness.Gui.csproj)使用只读结果，解析器和布局策略保持内部可见。

### 先提取逻辑图

1. 从 `PlcLadderDrawing.Network.cs` 提取 `LadderGraph.cs` 和 `FlgNetGraphReader.cs`。复用现有操作数、引脚方向、常量检查、未知指令、`pre`、`OpenCon`、`Openbranch` 处理。保留 XML 顺序，避免改变同级分支的上下关系。
2. 给每个连接保留原始端点和合并后的连接组。记录被折叠的布线元件及原始 Wire UId 集合。无 UId 时只使用文档内稳定序号，明确标记为派生标识。缺失必要的元件 UId 仍走原有错误路径。
3. 将读取结果传给现有 `NetworkLayout`。此步保持 `LadLayoutEngine.LayoutBody`、坐标与输出代码不变。对照合并前后的连接端点集合，确保没有丢掉多源合流的任一输入，也没有将数据连接变为能流线。

| 对象 | 最小身份或字段 | 用途 |
|---|---|---|
| 网络 | 当前文档修订、块路径、编译单元序号 | 隔离不同块、不同网络中重复出现的 UId |
| 元件 | 网络标识、原始 UId、指令种类、实例、操作数 | 定位图形及提示，区分同一变量的多次引用 |
| 引脚 | 元件标识、原始引脚名、方向、声明、显示名 | 显示名称变化时仍能找到原始连接 |
| 连接组 | 来源线号集合、端点、母线、开路标记、连接种类 | 区分逻辑连接、参数值和仅用于排版的延长线 |
| 图元 | 所属对象、图元角色、边界、坐标或折点、绘制次序 | 命中测试、导出、聚焦与增量重绘 |

### 再提取最终几何

1. 新增 `LadderLayout.cs`，把 `Measure`、行列占位、引脚间距、母线位置和末端输出对齐放到同一计算步骤。先保留标准模式的尺寸、整数舍入和顺序。区分母线位置与完整画布边界。
2. 新增 `LadderScene.cs`，保存只读的最终图元、所属对象及诊断信息。让 `DrawSymbol`、`DrawBox` 和 `DrawWire` 的计算结果先进入场景。标注与检查高亮各自有边界，标签保留完整文字和换行结果。
3. 将 `PrimerSvg` 中的触点间距、线圈曲线、TON 外框和引脚偏移移到几何阶段。先确定外框和引脚锚点，再布线和定位文字。将 `AlignRungOutputs` 对末端的判定改为查询连接关系。保留明确开路的 ENO、已赋值数据输出和开路端点的原有含义。
4. 在测试中比较旧图和新场景的每个元件边界、引脚端点、折点、连接点、标签和检查标记。重点覆盖导线恰好交叉、多个引脚共用纵坐标和功能块贴近右母线的情况。比较通过后切换生产路径，避免长期运行两套布局。

### 最后切换输出端

| 修改位置 | 具体工作 | 等价性检查 |
|---|---|---|
| 新增 `LadderSvgWriter.cs` | 将场景写为 SVG，保留转义、`data-uid`、类名、标题、链接、检查提示和输出次序 | 现有标准 HTML 基准逐字节相同，不增加脚本或外部资源 |
| `PlcProgramRenderer.cs` | 保留 `RenderLadderNetwork` 的现有签名和返回值，新增供工作台调用的只读场景入口。仅在图册输出时解析块链接 | 对同一网络比较桌面场景和 HTML 图元，检查调用链接和反向引用 |
| `PlcLadderDrawing.Network.cs` | 保留 `NetworkSvg(NetworkSourceDefinition, …)` 的调用兼容性，区分原始绘图和经过 Primer 调整的结果 | 构造器和宿主现有测试继续通过，不把两种输出强行合并 |
| `ProjectLadderNetwork.cs` | 保存场景及元数据，统一 `HasDiagram`、`NeedsTagMetadata`、`TagLabel` 的取值来源。迁移期按需提供原 `Diagram` 供原有调用和断言读取 | 仍可按网络降级，已有 SVG 断言原样保留 |
| `ProjectLadderDiagram.cs` | 按场景创建 WPF 路径和文本，沿用主题资源、字体基线、工具提示和自动化名称。建立图元索引 | 标准模式在原始比例下标签无越界，路径端点与 SVG 一致 |

[PlcVisualComparison.cs](../../src/Core/Logic/ModelContextProtocol/Builders/PlcVisualComparison.cs) 使用 [PlcLadderDrawing.cs](../../src/Core/Logic/ModelContextProtocol/Builders/PlcLadderDrawing.cs) 的 `LayoutComparison` 和 `Svg`，有独立的双栏对齐及差异着色。此次保持该路径不变，继续执行原有比较测试。

**验收**　相同输入重复渲染得到相同结果。原始网络、标准 SVG、WPF 三方的节点与引脚均可核对。若仍有坐标差异，定位到引脚、端点或标签后修正布局，不通过重生成基准掩盖差异。

## 第三阶段 · 沿线阅读和定位引用

**交付目标**　选择一个触点后可以分别查看同名变量的其他引用、当前引脚直接连接的线路和被调用块。三种操作使用不同的标识和反馈。

以下新增桌面文件均放在 `src/Workbench/App/Pages/Project/`。

| 功能 | 文件与实现 | 验收场景 |
|---|---|---|
| 命中和选中 | 新增 `LadderHitIndex.cs`，按行和边界筛选候选，再按图形距离判定。先将指针从缩放坐标映射回场景。引脚优先于外框，细线允许少量命中余量 | 在原始和缩放视图下点中同一引脚。标签和引脚重叠时能选择更具体的目标 |
| 高亮直接连接 | `ProjectLadderDiagram.cs` 增加独立覆盖层，沿连接组显示所有端点。悬停临时显示，选择后保留，Esc 清除 | 交叉无连接点的线不串亮。遇到功能块停在引脚，不能自行穿过该块 |
| 高亮变量 | 新增 `LadderReferenceIndex.cs`，在 `ProjectLadderNetwork.WithMetadata` 后按块作用域、完整变量路径和已确认别名建立引用表。提供上一个和下一个引用 | 区分局部变量、全局变量、数组下标及实例成员。地址重复时保留原名，不猜别名 |
| 定位 CALL | 在 `BlocksView.xaml.cs` 从当前 PLC 的已加载块中按作用域、种类、名称解析唯一目标，复用 `LocateControlBlock` 的定位行为。提供 Enter 和双击入口 | 重名、保护、未加载或无法确定目标时保留原页面并给出原因。定位不自动发起导出或额外读取 |
| 更新与清理 | `EngineeringViewModel.Document.cs` 沿用 `_sourceRequest` 和取消机制。切换设备、块或文档时释放旧索引和选中态。仅补齐标签时按原节点恢复焦点 | 元数据迟到不会选中另一个块中的同号元件。折叠网络内的引用可展开并滚动到目标 |

[EngineeringViewModel.cs](../../src/Workbench/App/Pages/Project/EngineeringViewModel.cs) 设置 `FocusedBlock` 时会调用 `ResetSource`。执行跳转前先保存来源块、网络、元件和滚动位置，返回时只在对应文档仍有效时恢复。若原文档已经释放，先定位来源块，沿用现有手动读取流程。

**验收**　引用查询仅覆盖当前已有网络，摘要降级的程序段提示未建立图形索引。选择和悬停不触发整图布局，不覆盖检查警告。主题、焦点、键盘和中英文资源遵循[工作台界面规范](../standards/ui.md)。结构高亮用轮廓和焦点提示，避免让用户误认成实际能流。

## 第四阶段 · 减少留白并改善并联排版

**交付目标**　在不缩小文字和触点的情况下，让常见串并联网络占用更少空间。先交付密度选择与标签，再引入局部布局，便于单独判断每项改动的效果。

### 调整尺寸和双行标签

1. 在核心绘图目录新增 `LadderLayoutOptions.cs`，显式区分标准、紧凑两种密度及是否显示地址。现有按空间判断能否对齐到 640 的 `compact` 标志只代表母线压缩，不能复用为用户的密度设置。
2. 将普通触点最小列宽、行内上下留白、分支间距和标注间距传给 `LadderLayout`。下表是首轮试排值，最终取值以真实文字边界和人工审阅为准，不作为既有测试的新阈值。
3. 在 `ProjectLadderNetwork.WithMetadata` 和 `TagLabel` 基础上，使用唯一匹配的符号和绝对地址生成两行标注。保留长标签换行和完整工具提示。没有唯一配对时仅显示原值。非当前作用域的标签不得用来补全地址。
4. 在 `BlocksView.xaml` 增加密度和地址开关，`Strings.ProjectPages.cs` 登记文案。切换密度或加入第二行文字要重算受影响网络的几何。单纯缩放、悬停和切换选中仅更新视图。

| 项目 | 标准模式基线 | 紧凑模式试排 | 内容要求 |
|---|---|---|---|
| 短标签普通触点列宽 | 最小 140 | 100 至 110 | 取左右标签、符号和安全间距所需的较大值 |
| 单行普通触点中心行距 | 典型 104 | 68 至 76 | 上行下界与下行上界之间留出间距 |
| 触点高度和间隙 | 24 和 16 | 保持原值 | 使用现有主题字号，禁止靠压扁符号容纳文字 |
| 调用、定时器、比较器 | 按引脚和标注占位 | 继续按内容计算 | 保留实例、类型、数组下标、沿存储位和下操作数 |

### 只在可证明的区域使用递归布局

在核心绘图目录新增 `LadderSeriesParallelLayout.cs`，以已解析的连接为输入，输出局部元件位置、分支线与占用边界。原始连接图不变。

1. **识别区域。** 从普通 LAD 的布尔分叉点寻找共同汇合点。首批只接受单入口、单出口、内部没有外接边的常开和常闭触点组。排除循环、开放分支、未知方向、多输出、数据引脚和跨区域连接。
2. **自底向上测量。** 串联宽度累加，高度按公共基线两侧所需空间计算。并联宽度取最长分支，高度累加各支路和间距。按实际测量结果扩展行列，保留原始分支顺序。
3. **自顶向下定位。** 第一支路与主行对齐，其他支路按各自高度向下排。短支路在出口前补水平线，汇合点放在共同边界。与外部相连的节点使用原始引脚锚点，新增延长线继承原连接身份。
4. **验证和回退。** 比较布局前后的节点身份、端点分组、分支顺序和开路状态。检查线段是否穿过无关元件、引脚或标签。局部结果不满足条件时使用原拓扑布局。若局部边界影响外部连线，则整网回退。原布局也无法生成时沿用原有摘要和错误提示。

**验收**　用 `BranchShapes.xml` 逐个核对 10、11、12、14、15、17 号元件。11 与 12 在同一列，两条支路在 14 之前合流，15 直接接入 17 之前的外层汇合点。紧凑模式下比较实际边界和总高度，不能只比较截图大小。再用 `ReceiveBranches.xml` 验证多引脚路径继续使用通用规则。切回标准模式应恢复原始坐标。

## 第五阶段 · 控制大块的绘制成本

**交付目标**　先区分解析、布局、控件创建和状态刷新分别占用多少时间，再决定是否引入虚拟化或更轻量的绘图。当前代码可见重复建图的机会，尚无性能实测结论。

| 观察到的现象 | 优先检查和修改 | 证明改进的方式 |
|---|---|---|
| 标签到达时界面跳动 | `ResolveLadderMetadataAsync` 会替换网络集合，`Draw` 会清空子元素。复用同一场景，区分工具提示变化与尺寸变化 | 记录两次更新的场景生成次数、控件数量及可见锚点。仅提示变化不重排 |
| 大块首次打开慢 | 区分 `FromXml` 的整块解析和每网布局。若布局占主导，将工作台的几何计算延迟到网络可见或展开时 | 记录首个可见网络到达时间、全部完成时间和取消后的残留任务。HTML 仍一次生成完整内容 |
| 滚动时驻留控件过多 | 当前外层 `ScrollViewer` 包含 `StackPanel` 与 `ItemsControl`。若控件创建占主导，改由支持回收的列表统一管理纵向滚动，保留每网独立横向滚动 | 检查可见网络以外的控件是否回收、滚动位置是否稳定、回收后是否串用选中态 |
| 线段多时排列成本高 | 若测量指向 `Path` 数量，再将静态导线合并为冻结几何或绘图层。文本和可交互对象保留语义及命中索引 | 对比布局耗时、分配量和辅助功能树。主题切换后颜色、警告与焦点仍正确 |

测量时使用普通样例、重复网络组成的合法大块和现有超限夹具，分别记录冷启动和重复打开。以相同配置多次运行并报告中位数、最慢样本及异常原因。测量结果附在后续实现报告中，不调整现有计时、增长或跳过门槛。

缓存限于当前文档。键包含修订、网络、密度、影响文字边界的标签和字体度量。缩放、选中和颜色不进入几何缓存键。清空文档、切换设备或取消读取时释放旧缓存。后台只计算纯数据，WPF 对象仍在界面线程创建。

## 第六阶段 · 可选的离线状态展示

**交付目标**　用可重复的离线输入验证局部刷新。首批在明确标为“离线样本”的视图中实现。没有状态来源时只展示静态结构，不显示虚构的通断值。

1. 在核心绘图目录新增 `LadderStateFrame.cs`，包含来源、文档修订、网络标识、序号、采样时间、值与有效性。分别保存变量值、触点通断、线段能流和引脚值。区分已知真、已知假、未知和过期。
2. 如需推演，新增 `LadderFlowEvaluator.cs`，仅处理已知母线输入和能证明语义的普通触点组。仅在确认直连时合并导线，不能跨触点或计算指令合并。并联任一已知通路可证明输出导通，所有支路都明确阻断才判定阻断。其余保留未知。
3. 在工作台新增 `LadderStateOverlay.cs`，按图元索引比较前后帧。变化项只刷新画笔、线型或预留的数值区域。帧修订不匹配或乱序时丢弃，过期及停止回放时撤销旧高亮。高对比模式下使用线型和文字说明区分状态。
4. 第一批不模拟沿触发、保持线圈、定时器、计数器、功能块内部逻辑或安全程序。对复杂指令只显示帧中明确提供的值，不从输入猜测输出。状态层和检查警告能同时辨认。

| 离线输入 | 预期呈现 |
|---|---|
| 常闭触点变量为假，左侧明确无能流 | 触点满足条件，右侧仍无能流 |
| 一条并联分支导通，另一条未知 | 合流后导通，未知分支保持未知 |
| 一条分支阻断，另一条未知 | 合流结果未知 |
| 功能块有 EN，无可用 ENO | ENO 未知，不能把 EN 值直接传到下游 |
| 连续相同帧、迟到帧、切块后到达的旧帧 | 相同帧不重绘，旧帧不修改当前网络 |

若后续需要在线监控，先单独确认各版本能提供的状态粒度、采样一致性、会话归属、取消方式及审批边界。离线推演不作为 PLC 扫描证据，不在本方案中增加设备连接或读写调用。

## 入口回归与交回

### 逐项核对入口

| 入口 | 预期变化 | 回归重点 |
|---|---|---|
| 工作台打开 XML 和读取块逻辑 | 新增视图及查找能力 | 两条路径、摘要降级、取消、元数据迟到及语言混排 |
| [AtlasService.GenerateAsync](../../src/Workbench/App/Services/AtlasService.cs) | 保留现有只读导出及 `Write` 调用 | 当前视图选项不改变单块或图册文件 |
| [EcosystemTools.cs](../../src/Host/Tools/Ecosystem/EcosystemTools.cs) 和 [FoundationTools.cs](../../src/Host/FoundationHost/FoundationTools.cs) | 保持原有单块及图册入口 | 原版本适用范围、输入限制、错误语义及输出路径处理不变 |
| 视觉差异比较 | 不接入新的紧凑模式 | 左右对齐、差异着色和缺失侧提示不变 |
| LAD 构建器读回 | 继续支持直接调用 `NetworkSvg` | 构造结果可绘制，未知指令记录和原有版本限制不变 |

### 按阶段执行验证

以下命令供后续实施时在仓库根目录按改动范围执行。文档提议本身不代表产品测试已运行。新增测试类时按[验证手册](../manuals/validation.md)一并运行相应测试类，注册套件和完整合并门由主机负责。

1. 修改工作台时构建桌面项目并运行项目页交互测试。现有梯形图测试属于 `ProjectPageInteractionTests` 分部类。

   ```powershell
   dotnet build src/Workbench/App/TiaOpenness.Gui.csproj -c Debug
   dotnet test tests/Workbench/TiaOpenness.Gui.Tests/TiaOpenness.Gui.Tests.csproj -c Debug --filter "FullyQualifiedName~ProjectPageInteractionTests"
   ```

2. 修改核心几何、解析或输出时构建共享项目，验证标准渲染和独立差异图。按[渲染基准说明](../../tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/README.md)使用生成器的检查模式。

   ```powershell
   dotnet build src/Core/Logic/TiaMcp.Logic.csproj -c Debug
   dotnet test tests/Openness/TiaMcp.Offline.Tests/TiaMcp.Offline.Tests.csproj -c Debug --filter "FullyQualifiedName~PlcProgramRendererTests|FullyQualifiedName~PlcVisualComparisonTests"
   dotnet run tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/generate.cs -- -Check
   ```

3. 修改 `NetworkSvg` 时补跑直接消费者，核对构建器读回路径。

   ```powershell
   dotnet test tests/Host/TiaMcp.FoundationHost.Tests/TiaMcp.FoundationHost.Tests.csproj -c Debug --filter "FullyQualifiedName~LadRungBuilderTests|FullyQualifiedName~LadRungReleaseTests"
   ```

4. 桌面验收覆盖中英文、浅色和深色的两套强调色、系统高对比、100%、150% 和 200% 显示缩放。检查键盘焦点、工具提示、中文长变量、数组、密集引脚、滚动和缩放后的点击落点。输出层变化还须核对浏览器中单块和图册的实际文字边界。
5. 文档及文件增删按仓库规则运行仓库检查。实现交回前按验证手册配置解码器并运行快速检查，报告通过、失败和阻塞项。完整门禁与发布沿用原流程。

**交回标准**　每批提交审阅时列出改动文件、覆盖入口、前后对照、未测范围和回退方式。视图问题先恢复原始比例和标准模式。局部算法异常退回通用布局。核心等价迁移在原基准未通过时保留旧生产路径。所有既有断言、阈值和基准保持有效，只有明确批准改变标准输出时才用正式生成器更新并逐项说明差异。
