# 新手使用指南


第一次使用，按本文完成“打开软件 → 连接已有练习工程 → 查看程序块 → 导入一个小函数 → 查看编译结果”。这套练习只涉及电脑上的工程，不需要连接或下载到 PLC。

文中“虚拟机文件路径”说明导入文件要放在哪台电脑；“选择 PLC”说明工程中要操作哪一台控制器；“单独保存工程”说明导入和编译后还要保存修改。这些是使用现有功能的步骤。

## 1. 先选一种使用方式

| 想做什么 | 打开什么 | 是否需要 AI 客户端 |
|---|---|---|
| 用中文告诉 AI，让它查看、修改 TIA 工程 | 根目录 `TiaOpenness.exe`，完成配置后在 AI 客户端中操作 | 需要支持 MCP 的客户端 |
| 自己选择界面，浏览、导出、导入、编译 | 同一个 `TiaOpenness.exe` 的 **项目** 页面 | 不需要 AI 客户端；使用工作台所属的 MCP 会话 |
| 暂时没有安装 TIA，先熟悉工作台页面 | 使用下面的演示命令 | 不需要 |

演示：在完整解压的交付包文件夹中打开 PowerShell，运行：

```powershell
.\TiaOpenness.exe --mock --lang zh
```

演示模式只开放调用记录、环境检查、审计和日志页面，内容是模拟数据，不能用于判断真实工程是否成功；项目、MCP 和设置在演示模式下不可用。正式操作时，关闭演示窗口，正常启动工作台，再打开 **项目** 页面。

## 2. 下载、解压和准备环境

1. 从[发布页](https://github.com/asckye/automation-engineering-workbench/releases)选择标有 **Pre-release** 的 4.0 beta，下载交付包 ZIP 和同名 `.sha256`。预发布不会成为 Latest；GitHub 的 `Source code` 压缩包不含运行二进制。
2. 完整解压，建议放在固定位置，例如 `D:\TIA-MCP`，不要放在 `C:\Program Files` 等需要管理员权限才能写入的位置。打开后应能看见 `TiaOpenness.exe`、`runtime`、`docs`、`reference` 和 `manifest`。如果外面还有一层同名文件夹，继续进入这一层；下文的“包根目录”指能看见这些内容的文件夹。
3. 在安装 TIA 的电脑上检查下面的依赖。不要只复制宿主或工作台的 EXE，它们需要同目录下的 DLL、适配器和示例文件。
4. 用 TIA 打开一个练习工程，确认 TIA 自己能正常查看和编译。首次练习建议使用工程副本，并只打开这一份目标工程。

| 使用内容 | 需要提前安装 |
|---|---|
| 所有真实工程操作 | 对应版本的 TIA Portal、TIA Openness，以及工程所需的 Siemens 产品和许可证 |
| 九版 PLC worker | .NET Framework 4.8（Windows 10 1903 及以后已自带，更早的系统需安装） |
| 九版 MCP 宿主、工作台（包含配置页面） | 无需安装：.NET 10 运行时已随包附带（`runtime/dotnet`）；实际工程操作还需要对应 TIA/Openness |

如需检查下载完整性，在 ZIP 所在文件夹运行下面的命令，把 `Hash` 与 `.sha256` 文件中的哈希值比较：

```powershell
Get-FileHash .\<下载的交付包文件名>.zip -Algorithm SHA256
Get-Content .\<下载的交付包文件名>.sha256
```
可执行文件尚未签名，首次打开时 Windows SmartScreen 可能显示警告。先核对下载来源和摘要，再决定是否继续。

### 让当前 Windows 用户能够使用 Openness

在安装 TIA 的电脑上，管理员打开“计算机管理 → 本地用户和组 → 组 → Siemens TIA Openness”，把实际运行 TIA 和本程序的 Windows 用户加入该组，然后注销 Windows 并重新登录。首次连接 TIA 时，按 TIA 的 Openness 访问提示允许本程序访问。只有更改用户组等系统设置时才需要管理员权限。

这是 Siemens 的安装要求；详细操作见[官方用户组说明](https://docs.tia.siemens.cloud/r/en-us/v20/tia-portal-openness-api-for-automation-of-engineering-workflows/basics/installation/adding-users-to-the-siemens-tia-openness-user-group)。

### 版本到底选哪个

选择这次实际运行的 TIA 版本。V14 必须是 **V14 SP1**，V15 必须是 **V15.1**。版本选择用于加载对应 API，不会把旧工程自动转换为新工程。需要升级工程时，先在对应 TIA 中完成转换，再连接转换后的工程。

九个版本按各自官方 API 提供工具；V20/V21 包含更多 HMI、驱动及选件相关工具。安装多个版本时，一次会话使用一个准确版本。完整清单见[版本工具说明](../reference/version-tools.md)。

## 3. 让 AI 连接 TIA

第一次配置建议使用**一键配置**：打开工作台，按 Ctrl+4 进入 **检查** 页。

1. 选择 AI 客户端的位置：**就在这台电脑**，或 **在另一台电脑**（例如 TIA 在虚拟机里，AI 在宿主机）。页面会列出将要进行的更改。
2. 点击 **一键配置**。Windows 请求管理员权限时，请确认；没有权限时，请联系 IT 管理员。
3. 页面提示注销时，请保存工作，注销并重新登录，然后在 24 小时内打开工作台，配置会继续；期间可以取消。页面提示启动 TIA Portal 时，像平时一样启动它。
4. TIA Portal 弹出确认框时，选择 **全部是**。选择 **是** 只允许这一次，需要再连接一次。没有看到确认框时，点击 **把 TIA 窗口放到前面**。
5. 显示“配置好了”后，点击 **复制地址**，把地址填进 AI 客户端。请保持工作台打开，关闭后服务会停止。

AI 在另一台电脑上、一分钟后仍显示“等待 AI 客户端连接”时，请检查 TIA 所在电脑的防火墙或安全软件是否拦截了页面提示的端口。工作台检查不到这些情况：Windows 防火墙阻止所有传入连接、公司策略忽略本机规则、第三方安全软件拦截。请联系 IT 管理员放行。

某一步失败时，页面会写明原因。处理后点击 **重试**，或点击 **自己一步步来** 打开对应的步骤。

### 自己一步步来

分步向导先询问这台电脑的用途，然后只显示需要的步骤：

| 选择 | 适用情况 |
|---|---|
| **TIA Portal 和 AI 客户端都在这台电脑上** | 最常见，全部步骤在这台电脑完成 |
| **这是运行 TIA Portal 的虚拟机** | 先在虚拟机中完成，最后一页会显示服务地址。请保持虚拟机中的工作台打开，关闭后服务会停止 |
| **这是宿主机** | 虚拟机配置好以后，在宿主机的工作台中选择，填写虚拟机显示的服务地址 |
| **还没有 TIA Portal** | 打开只读示例工程，不做任何配置 |

到 **让 TIA 允许工作台连接** 这一步时，先启动 TIA Portal，再点击 **连接 TIA Portal**，在确认框中选择 **全部是**。连接成功后工作台会自动断开，让 AI 客户端可以使用 TIA Portal。仍连不上时，展开 **连不上？**。最后一页会列出未完成的步骤，点击即可跳转；显示“已配置好”才算完成。

两端在同一台电脑时，向导接着启动本机服务，并询问是否随工作台一起启动；然后显示服务地址，请复制到 AI 客户端。宿主机上先测试虚拟机的地址，再复制。工作台不修改 AI 客户端的配置，填写方法见[在 AI 客户端中填写地址](configuration.md#在-ai-客户端中填写地址)。客户端里有以前的 `tia-portal` 条目时请先删除，否则它会与服务争用 TIA Portal。

先在 TIA Portal 中打开一个工程，再把页面上的提示词发给 AI。最后一步的 `GetProjectInfo` 有返回，说明 AI 已经真正连到 TIA Portal；没有打开工程时返回空列表，也说明已连接。TIA Portal 所在电脑的向导会根据实际调用显示连接情况。收起的向导可从 **设置 › 关于与更新** 重新打开。

下面是同样配置的手动步骤。

### 情况 A：TIA 和 AI 在同一台电脑

1. 双击根目录 `TiaOpenness.exe`。需要中文时，在窗口顶部切换语言。
2. 顶部选择 **本机直连**。
3. 工作台自动选中本机安装的 TIA 版本；装有多个版本时，选择要用的那个。没找到时，选择 **更改** > **浏览**，选择 TIA 的安装文件夹，例如 `C:\Program Files\Siemens\Automation\Portal V21`。
4. 选择 **启动 HTTP 服务**，等状态显示“运行中”。本机服务不需要 IP、密钥、管理员权限或防火墙规则。
5. 选择 **复制地址**（例如 `http://127.0.0.1:8765/mcp`），在 AI 客户端的 MCP 设置中新增一个 HTTP 服务，名称建议 `tia-portal`，粘贴地址。各客户端的写法见[配置指南](configuration.md#在-ai-客户端中填写地址)。
6. 重新启动 AI 客户端，新建会话。使用期间保持工作台打开；关闭工作台会停止服务。想每次自动启动，打开 **随工作台启动服务**。

### 情况 B：TIA 在虚拟机，AI 在宿主机

**先在装有 TIA 的虚拟机上：**

1. 完整解压交付包，打开工作台，选择 **虚拟机 / 远程**。
2. 选择 TIA 版本及安装目录，填写虚拟机实际 IPv4 地址和端口，默认端口为 `8765`。
3. 选择 **防火墙规则**，完成 Windows 管理员授权，再选择 **启动 HTTP 服务**。
4. 确认活动日志出现监听信息、连接摘要显示“运行中”，复制服务地址，保持工作台窗口打开。

**再在运行 AI 的宿主机上：**

1. 在宿主机完整解压交付目录，打开 `TiaOpenness.exe`，按 Ctrl+3 进入 **MCP** 页。工作台使用包内附带的 .NET 10 运行时，宿主机无需安装 TIA。
2. 同样选择 **虚拟机 / 远程**，填写虚拟机的地址和端口。这里填的是虚拟机地址，不是宿主机地址或 `localhost`。
3. 在 **MCP** 页选择 **测试连接**。成功表示网络和 MCP 服务可用，下一步仍需连接 TIA 工程。
4. 把同一个地址填入 AI 客户端，名称建议 `tia-portal`，再重启客户端并新建会话。

前三步用来确认网络，也可以直接在 AI 客户端中填写虚拟机显示的地址。

工作台活动栏依次为项目（Ctrl+1）、协作（Ctrl+2）、MCP（Ctrl+3）、检查（Ctrl+4）、审计（Ctrl+5）、日志（Ctrl+6）和组件库（Ctrl+7）。按 Ctrl+,（逗号）打开设置，按 Ctrl+K 打开命令面板。

两台电脑通过局域网连接时，也按这种方式配置。HTTP 免密钥且使用明文，能访问端点的设备可以调用工具。只在可信局域网或虚拟机的仅主机网络中启用。各客户端的填写方法见[详细配置指南](configuration.md)。

### 第一条消息：先确认版本和工程

把下面整段发给 AI，并将方括号内容替换为你的实际值：

```text
请使用已经配置的 TIA MCP，连接我在 TIA [V21] 中打开的练习工程 [工程名称]。
先读取当前服务的工具列表和参数定义，使用 GetToolUsage 查看连接、状态查询及工程浏览工具的示例，然后按当前版本调用。
报告实际 TIA 版本、工程名称或路径、PLC 列表，以及我应选择的 PLC 路径。
这一步只查看工程，不修改、保存或下载。目标不明确时，先把候选工程和 PLC 列出来。
```
成功标志是 AI 能报告实际工程和 PLC，并列出程序块。仅回答“服务连接成功”还没有完成这一步。

九个版本默认使用 lite 档，AI 可用 `FindTools` 查找其余工具，再用 `CallTool` 调用；配置 `--profile full` 可显示全部注册工具。让 AI 读取当前服务定义，核对所选版本的参数。

<!-- generated:tool-counts:begin -->
由 `generate-tool-counts` 从 `manifest/version-tools.json` 和 `ToolProfiles.resx` 生成。以运行时 `tools/list` 为准。

| TIA 版本 | 注册工具数 | lite 档 |
|---|---:|---:|
| V14 SP1 | 291 | 95 |
| V15.1 | 332 | 98 |
| V16 | 358 | 98 |
| V17 | 381 | 98 |
| V18 | 406 | 100 |
| V19 | 482 | 100 |
| V20 | 503 | 103 |
| V21 | 522 | 106 |
| V21.1（未经真机验证） | 509 | 106 |
<!-- generated:tool-counts:end -->

V4 工具返回 `ok`、`data`、`error` 和 `meta`；先检查 `meta.outcome`。结果为 `OUTCOME_UNKNOWN` 时，先核对工程现状，不要自动重复写入。

## 4. 第一个 AI 练习：导入加法函数并编译

交付包已有完整的小例子：[FC_Add.scl](https://github.com/asckye/automation-engineering-workbench/blob/master/content/reference/tool-examples/languages/FC_Add.scl)。它有两个 `Int` 输入 `LeftValue`、`RightValue`，返回二者之和。无需先让 AI 从零编写代码。

1. 先完成上一节，选择一个含 S7 PLC 的练习工程及准确 PLC 路径，并在 TIA 中结束工程内所有设备的在线连接后再编译。
2. 确认工程中还没有自己的 `FC_Add`，避免覆盖同名程序。
3. 找到示例文件的实际完整路径，例如 `D:\TIA-MCP\reference\tool-examples\languages\FC_Add.scl`。文件必须在**运行 TIA/MCP 的电脑**上；虚拟机模式不能直接读取宿主机的同名路径。
4. 在运行 TIA/MCP 的电脑上，打开同一交付目录的工作台，保持 **写操作审批** 开启；如配置了数据根，让工作台与服务使用同一个数据根。保持窗口打开以接收审批请求。
5. 把下面的提示词发给 AI，替换版本、PLC 路径及文件路径：

```text
请在 [TIA V21] 的练习工程中，对 PLC [上一步返回的准确 PLC 路径] 完成一次 SCL 导入练习。
先用 GetToolUsage(exampleId="scl-add") 读取完整编程示例。
V20/V21 用 GetToolUsage(exampleId="sequence/plc-scl-block") 读取调用序列；V14 SP1–V19 改用 exampleId="sequence/plc-scl-block-foundation"。
按当前 GetToolUsage 和工具参数定义使用以下文件：
D:\TIA-MCP\reference\tool-examples\languages\FC_Add.scl
先确认文件和目标，再导入外部源、生成程序块、读回 FC_Add 的实际路径及接口，最后编译所选 PLC 软件。
报告实际生成结果、编译错误数、警告数和嵌套诊断，不要把预览或工具返回成功直接当成编译通过。
这次先不保存项目，不下载 PLC。
```
实际写入请求出现后，在工作台打开待批请求，核对项目、工具及参数，再选择 **批准执行** 或 **拒绝**。拒绝时客户端收到 `CONFIRMATION_REQUIRED`，`error.details.reason` 为 `denied`；超时或工作台不可用也返回该错误，操作不会开始。需要继续时先解决原因，再重新发起已核对的请求；不能让 AI 自行批准或为此关闭审批。预览不会弹出写入审批。

如果 AI 客户端没有创建或访问文件的能力，把已经解压的示例文件放在上述位置即可；导入工具读取现有文件，不会自动把对话中的代码变成磁盘文件。V14 SP1–V19 的基础源导入目前接受 ASCII；第一次使用包内原始示例，不要先加入中文注释。

完成后应能找到实际生成的 `FC_Add`，接口包含两个 `Int` 输入和一个 `Int` 返回值，编译结果的错误数为 0。有警告时，让 AI 逐条解释。编译通过不等于函数已运行：此练习没有在调用块中调用它，也没有进行在线运行或下载。

V14 SP1 的生成 API 不返回生成对象列表，因此应查看导入前后的块清单和实际读回结果。遇到编译错误，把诊断、对应源码和当前工具示例交给 AI 修正后重试；遇到结果未知，先检查工程中的实际对象，再决定下一步。

确认结果后，可另外发送：

```text
请再次确认当前工程名称和路径，按当前版本的保存工具示例保存这个练习工程，并报告保存结果。
```
## 5. 用工作台自己操作

工作台不需要配置 MCP，也不需要 AI 客户端。下面使用中文界面中的名称。

1. 双击同一个 `TiaOpenness.exe`，在左侧菜单的 **设置** 页中选择中文，再选择 **项目**（Ctrl+2）进入工程页。顶栏左侧显示当前页面。
2. 在连接前选择准确 TIA 版本。连接后需要更换版本时，关闭并重新打开工作台，再选择新版本。
3. 选择 **项目** 打开连接选项，先执行 **环境检查**，处理缺少的运行环境或安装路径。
4. 首次练习保持 **无界面** 关闭，先在 TIA 中打开练习工程，再选择 **连接**，这样能看到首次 Openness 访问提示。
5. 检查工作台显示的工程名称。需要另开工程时，在项目选项中 **浏览…** 选择文件，再选择 **打开**；使用与所选版本匹配的工程。
6. 在程序块页面顶部的设备下拉框中选择 PLC，查看程序块。先选择一个已有块，通过 **导出 · 导入** 配置输出目录与格式，再使用 **导出 · SimaticML XML** 导出，检查输出文件。

   要对照博途读 LAD，在项目树里选中一个编译一致的块，打开 **源码 / 网络 → 梯形图**。按程序段号核对触点、分支和引脚，宽网络可横向滚动。点 **逻辑摘要** 可读同一次导出的文字解释。遇到通用指令方框时，按方框里的指令名和已连接的引脚与博途核对。通过 **导出 / 导入… → 生成所选块图册** 可在浏览器中查看这个块的静态图。

7. 要做导入练习，选择 **导入 XML…**。这个现有按钮也支持选择 `.scl`、`.db` 和 `.udt`；选择包内的 `FC_Add.scl`。阅读覆盖提示，再决定是否允许替换同名对象。
8. 查看导入日志和块列表，确认 `FC_Add` 的实际结果。在 TIA 中结束工程内所有设备的在线连接，再选择 **编译 PLC 软件**，查看错误、警告和诊断。
9. 确认结果后选择 **保存项目**。显示“尚未保存”时，工程修改还没有由工作台保存。

入门时先熟悉浏览、导出、导入、编译和保存。VCI 是工程与本地工作区的同步功能，其中的推送/拉取不等于推送到 GitHub；V14 SP1/V15.1 没有 VCI 实现。

## 6. 怎样看出操作真的完成了

| 看到的结果 | 应怎样理解 |
|---|---|
| “读取 TIA Portal”已确认 | AI 已通过本服务读到 TIA；仍需核对是不是目标工程和 PLC |
| 测试连接成功 | MCP 连接可用；还需要确认实际 TIA 和工程 |
| 预览、`planned` 或待执行 | 只完成计划，工程还没有因此改变 |
| 导入成功 | 检查实际导入对象及路径；接着编译检查工程 |
| 编译返回 | 查看错误数和嵌套诊断；错误数为 0 才能按编译通过处理 |
| `failed` | 查看具体原因，修正后再操作 |
| `outcome-unknown` 或连接中断 | 先核对工程现状，避免把可能已执行的写入重复一遍 |
| 工作台“尚未保存” | 修改尚待保存；导入和编译本身不代表已保存 |

当前 4.0 的 D1 行为族仍标为 `current / NOT RUN`；真实 TIA 工程验收没有匹配记录时保持未运行。本文描述使用步骤，不把离线或演示结果当作真实工程验收。

## 7. 常见问题

| 现象 | 先检查什么 |
|---|---|
| 双击程序提示缺少 .NET | 确认完整解压且保留 `runtime/dotnet`；提示缺少 .NET Framework 时按第 2 节安装 4.8 |
| 找不到 Openness API、程序集版本不匹配 | 核对所选 TIA 版本、安装根目录和对应 Openness 安装，不混用另一个版本的 DLL |
| 拒绝访问 TIA | 检查当前 Windows 用户的 Openness 用户组，添加后注销重登，并处理 TIA 中的访问提示 |
| 虚拟机连接超时 | 虚拟机实际 IP、服务是否运行、端口、两台电脑是否能通信；用“防火墙规则”配置规则 |
| HTTP 403 | 检查连接的 IP、端口和请求来源是否与服务允许的 Host、Origin 匹配 |
| AI 看不到 MCP 或找不到工程 | 工作台是否打开、服务是否运行；地址和端口是否与 MCP 页一致；客户端中是否还有以前的 `tia-portal` 条目；完全退出客户端再启动并新建会话 |
| 少了某个工具 | 先查看当前版本的工具目录；V20/V21 用 `FindTools`，旧版基础目录的功能范围较小 |
| 导入说找不到文件 | 使用 TIA/MCP 所在电脑上的绝对路径，确认文件扩展名及文件确实存在 |
| 编译失败 | 读取所有层级的诊断，区分源代码错误、缺失类型/依赖和设备配置问题 |
| 工作台不能编译 | 确认已连接工程并选中 PLC，再查看操作日志中的原因 |
| AI 说会话是只读的 | 会话状态里的 `approval.readOnly=true` 只表示 AI 不能自己关闭人工审批，工程并不是只读。让 AI 先用 `dryRun=true` 预览，再传 `dryRun=false`，你在工作台批准后就会执行 |
| AI 看到“未验证”“UNVERIFIED_BEHAVIOR”就不肯调用工具 | 这只是内部的契约分档标记，已注册的工具都可以调用；真的不支持时服务端会直接返回 `UNSUPPORTED_CAPABILITY` 或 `PRECONDITION_FAILED`，写入前还有预览和你的人工审批 |

需要继续排查时，提供应用版本、TIA 准确版本、操作方式、工具名及脱敏后的错误/编译诊断。不要提供 PLC 或工程密码；工程路径、程序内容和日志按自己的项目保密要求处理。

## 8. 以后怎样更新和继续学习

从 3.x 升到 4.0 时，必须下载 4.0 完整 ZIP 并解压到新文件夹，不能覆盖 3.x 安装。3.3 更新器会因 4.0 不含旧布局文件而在备份前报 `package is incomplete`，不会替换或删除旧安装的文件；它已下载的 ZIP 留在旧安装的 `.update\` 文件夹，解压副本留在系统临时目录的 `tia-mcp-update-<进程号>`，可以手动删除。保留旧目录；4.0 的设置迁移、日志和审计数据位置，以及需要复制的内容，见[配置指南](configuration.md)。4.0 的 engine 文件名和工具名已更改，需在 AI 客户端中删除旧的启动命令，改填新工作台给出的服务地址，并刷新工具缓存。

从 4.0 开始，后续更新可在交付目录使用 **设置** 页中的 **检查更新**，也可按[配置指南](configuration.md)中的命令行步骤检查、更新和回退。更新器不用于 Git 源码工作区。

完成第一次练习后，按需要继续阅读：

- 想排查编译错误、追踪信号或核对硬件地址时，可以直接使用[中文任务指南](../guides/task-guide.zh-CN.md)中的提示词。
- [配置指南](configuration.md)：两种连接模式、AI 客户端的填写方法、升级和故障处理。
- [逐版本工具](../reference/version-tools.md)：所选版本实际提供的工具及差异。
- [统一工具示例说明](https://github.com/asckye/automation-engineering-workbench/blob/master/docs/manuals/real-machine-testing.md)：让 AI 使用 `GetToolUsage` 获取参数、语言示例、调用序列和结果解释。
- [命令行指南](cli.md)：九版宿主的 `doctor`、`audit verify`、`config` 等命令。
- [工作台说明](https://github.com/asckye/automation-engineering-workbench/blob/master/src/Workbench/README.md)：桌面工具的工作流和支持范围。
- [文档目录](../README.md)：PLC、HMI、硬件和其他专题。

软件自己的连接记录、界面偏好、普通日志、审计记录和调用诊断分别保存在交付包的 `data\config`、`data\ui`、`data\logs` 和 `data\diagnostics` 中，更新会保留 `data`。MCP 写操作默认在派发前等待工作台审批；`SaveProject`、`SaveProjectCopy`（save-as）和 `CloseProject` 即使在目录中标为 `SESSION` 也须审批；连接、附着、打开和断开仍不审批。拒绝、超时或工作台未连接都不会开始操作。审计写入 `data\logs\audit`，可由 `tia audit verify` 校验保留链，但哈希链不能证明整段记录未被删除。数据根可由绝对路径环境变量 `TIA_MCP_DATA_DIRECTORY` 指定，诊断还可由 `TIA_MCP_DIAGNOSTICS_DIRECTORY` 单独覆盖。包目录不可写或无法定位时，配置仍使用 `%LOCALAPPDATA%\TiaPortalMcp`，诊断仍使用 `%LOCALAPPDATA%\TiaMcp\diagnostics`；首次使用新配置或偏好目录只复制缺失文件，不删除旧记录。伴随 PLC Tools 的 Python 默认解释器是 `%LOCALAPPDATA%\TiaMcp\ecosystem-python\Scripts\python.exe`，可用 `TIA_MCP_PLC_TOOLS_PYTHON` 覆盖。详见[配置说明](configuration.md)。

### V20/V21 服务启动与隔离

V20/V21 MCP 服务即使没有检测到 TIA、安装版本与宿主不匹配，或当前用户尚未加入 `Siemens TIA Openness` 组，也会保持服务启动，让 AI 读取诊断和工具目录。`InitializeEnvironment` 与环境诊断会说明原因和修复步骤；需要 TIA 的调用会返回 `RESOURCE_UNAVAILABLE`，并标记操作尚未开始。先按提示安装对应版本及 Openness，或把当前用户加入本机 Openness 组并注销、重新登录。

九个版本都由 FoundationHost 提供 MCP，每个 MCP 会话使用一个 PLC worker；隔离开关 `--isolate-openness` 和 `--no-isolate-openness` 已删除。使用工作台生成的宿主命令，无需选择隔离模式。

worker 超时预算默认为 120 秒，每个代次的首次附着为 300 秒，编译、传输、导入导出、归档和库更新为 300 秒。可用 `--worker-timeout-config` 或 `TIA_MCP_WORKER_TIMEOUTS` 设置分类预算，`--worker-timeout-seconds` 设置默认预算。派发前可以取消。调用超过等待预算时返回 `in-progress` 和 `OPERATION_IN_PROGRESS`，原调用继续执行。用返回的 `activeRequestId` 调用 `GetCallResult(requestId)` 读取最终结果。

用 `GetOpennessWorkerStatus` 查看 worker 代次、活动调用和故障（九个版本都提供，返回字段按版本略有不同）。遇到 `OUTCOME_UNKNOWN` 时，先在 TIA 中检查受影响目标并记录请求编号，避免自动重复该调用。`GetSessionState` 列出未确认调用，后续独立请求仍按正常身份、审批和预览检查执行；保存时会提示 `UNSETTLED_CALLS`。相同写入在运行或完成结果未读取时返回 `same-call-unsettled`。先读 `GetCallResult`，再检查目标并决定下一步。真正的 worker 故障返回 `worker-faulted`，此阶段须按[worker 与恢复](../guides/openness-worker-isolation.md)显式重启 worker 并重新绑定。重启、断开或失去绑定保留未确认清单。

九版 MCP 均由 `runtime/v<发布键>/TiaMcp.FoundationHost.exe --release-key <发布键>` 启动。宿主自动使用 `worker/` 子目录中的 PLC worker，保持完整解压包即可。

`DisconnectPortal` 断开后，可在同一 MCP 会话显式调用 `ConnectPortal` 和 `AttachOpenProject`。连接时若提示 `PREVIOUS_OWNER_UNCLEAN`，查看 `data.previousOwner.leaseState` 和 `unsettledRequests` 中每个 `requestId` 对应的目标。`origin` 为 `this-session` 表示当前会话已持有该请求，为 `previous-owner` 表示继承自前持有者。保存时继续提示 `UNSETTLED_CALLS`。
