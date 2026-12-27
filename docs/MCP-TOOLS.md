# CageUGC MCP 工具目录（0.6.0）

1.1.0 共 66 个工具。查阅[多键长按、键鼠同步与专注预览](INPUT-1.1.0.md)、[分身音频](AUDIO-0.8.1.md)和[自动化说明](AUTOMATION-0.7.0.md)。当前构建参数以 `tools/list` 和 `cage_tool_catalog` 为准。以下保留 0.6.0 的实测记录。

> 本文件由 `cage_tool_catalog` 的实时输出生成。规范名、标题、分类、别名与用途是同源机读元数据；MCP 客户端或 AI 可直接调用 `cage_tool_catalog {category:"…"}`，无需阅读 skill 文档就能知道每个工具的用途。

## 命名规范

- 所有工具统一 `cage_` 前缀，按领域使用 `cage_<领域>_<对象>_<动作>`。
- 游戏页面工具使用域前缀：`cage_genshin_*`（原神/千星奇域）与 `cage_miliastra_*`（千星奇域离线编辑器，旧名 BetterUGC 离线编辑器）。
- 旧名保留为别名：`ugc_assets` → `cage_ugc_assets`，`ugc_inspect` → `cage_ugc_inspect`，`cage_window_list` → `cage_windows` 等。别名解析在 `tools/call` 入口与 `Mcp.CallCore` 均生效。
- 每个工具的 annotations 带 `title`（中文短标题）、`cageCategory`、`readOnlyHint`。
- 本版本共 **52 个规范工具**、12 个分类。工具元数据登记在 `src/CageUGC/McpCatalog.cs`，避免名称/用途在文档与代码里漂移。

## 工具总表

### 会话与监测（7）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_status` | 会话状态 | 查看当前分身会话、输入许可、屏幕、采样与版本。 | — |
| `cage_connection` | 连接管理 | 查看/控制 CageUGC 连接窗口：status/connect/disconnect/workspace/migrate/watch/control。 | — |
| `cage_diagnostics` | 诊断 | 检查 CageUGC 配置、组件与运行状态。 | — |
| `cage_logs` | 活动日志 | 读取最近 CageUGC 结构化日志。 | — |
| `cage_runtimes` | 运行库 | 检测已安装的运行库与常用工具。 | — |
| `cage_guard` | 保护状态 | 查看会话保护、暂停、连接与协作占用状态。 | — |
| `cage_startup` | 启动保护 | 查看分身启动保护清单、登记匹配及本次启动处理结果；`inputMethod` 给出搜狗输入法守卫状态。 | — |

### 窗口与画面（7）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_windows` | 窗口列表 | 列出当前分身的可见窗口、句柄、进程、标题和焦点。 | `cage_window_list` |
| `cage_screenshot` | 前台截图 | 截取分身主屏或指定前台窗口，返回 JPEG 与物理坐标。 | — |
| `cage_ocr` | OCR 识别 | 识别画面文本并返回识别坐标到物理坐标的映射（可指定 region 提速）。 | — |
| `cage_window_view` | 窗口视图 | 查看指定窗口的 frame/area/client 几何、前台与遮挡状态。 | — |
| `cage_window_capture` | 窗口捕获 | 用 WGC 捕获指定窗口自身内容（不要求前台，可被遮挡）并返回 backend/occluded/坐标。 | `cage_screenshot_window`, `cage_window_screenshot` |
| `cage_window_layout` | 整理窗口 | 把分身前台窗口移入工作区；action=fit 或 status。 | — |
| `cage_window_switch` | 切换窗口 | 把指定窗口激活到前台并返回是否成功（带线程输入/SwitchToThisWindow 回退）。 | — |

### 输入与 UI 自动化（3）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_ui` | 结构化 UI 自动化 | UIA 控件树：observe 返回 rev/ref/role/name/value/bounds；action invoke/toggle/set_value/focus/select/expand/collapse/scroll_into_view/click/wait。 | `cage_ui_action` |
| `cage_input` | 键鼠输入 | 向前台窗口发送按键、文本、点击、移动或滚轮；需要 MCP 键鼠许可。 | — |
| `cage_input_mode` | 键鼠许可开关 | 临时开启或关闭 MCP 键鼠输入许可（需工作台预授权）。 | — |

### 启动与项目（4）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_apps` | 应用启动项 | 列出工作台启动项与索引。 | — |
| `cage_launch` | 启动应用 | 在分身内启动 game/browser/files/resources/notepad/project。 | — |
| `cage_ugc_assets` | UGC 资产列表 | 枚举工作区项目目录内的 GIL/GIA/Lua/JSON/TS 资产。 | `ugc_assets` |
| `cage_ugc_inspect` | UGC 资产详情 | 只读查看项目文件元数据、小型 JSON 顶层键。 | `ugc_inspect` |

### 页面状态与流程（9）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_tool_catalog` | 工具目录 | 返回全部 MCP 工具的规范名、中文标题、分类、别名与用途说明。 | — |
| `cage_anchor_save` | 保存页面锚点 | 从指定窗口的 region 相对坐标保存像素锚点（name），用于 1–5ms 的页面识别。 | — |
| `cage_anchor_list` | 锚点列表 | 列出已保存的页面锚点与相对区域。 | — |
| `cage_anchor_delete` | 删除锚点 | 删除已保存的页面锚点。 | — |
| `cage_page_state` | 页面状态 | 匹配窗口现有锚点，返回最可能的 page、score、pages 列表（无 OCR/无模型）。 | `cage_state` |
| `cage_page_wait` | 等待页面 | 轮询锚点直到页面 anchors 命中或超时，返回 waitedMs 与 state。 | `cage_wait_page` |
| `cage_flow_run` | 运行步骤流程 | 校验并执行一个 steps 数组（focus/key/text/click/clickAnchor/ocrClick/scroll/sleep/waitPage/assertPage/capture）。 | — |
| `cage_workflow_list` | 工作流列表 | 列出内置与 Data/Workflows/*.json 的工作流及步骤数。 | — |
| `cage_workflow_run` | 运行工作流 | 按 name 运行内置/自定义工作流（会按定义解析 process/title 窗口）。 | — |

### 原神（千星奇域）（2）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_genshin_state` | 原神页面状态 | 识别原神窗口当前锚点页面（需先为原神窗口保存页面锚点）。 | — |
| `cage_genshin_open` | 原神打开页面 | 在原神窗口走千星奇域导航（page: focus/paimon/qianxing/my_qiyu/editor/close_paimon）。 | — |

### 千星奇域离线编辑器（2）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_miliastra_state` | 离编辑器页面状态 | 识别离线编辑器 BetterUGC 窗口的当前锚点页面。 | — |
| `cage_miliastra_open` | 离编辑器打开页面 | 在离线编辑器切换页面（focus/classic_archives/sandbox/resources/main_editor）。 | — |

### 自动化与回退（4）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_history` | 操作历史 | list/undo/redo/clear；自动回退仅覆盖可逆 cage_ui 编辑；其余用应用内撤销。 | — |
| `cage_record` | 操作录制 | start/stop/cancel/status/list/delete/learn：录制成功 MCP 调用为学习脚本。 | — |
| `cage_script` | 自动化脚本 | list/run/delete：内置 wait-window/focus-window/capture-window/wait-text/click-text 与 learned 脚本。 | — |
| `cage_assistant` | 内置助手 | 程序内置任务执行器：用‘然后’连接最多三个受支持任务。 | — |

### 设置与诊断（3）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_settings` | 读取设置 | 读取 CageUGC 当前设置。 | — |
| `cage_settings_set` | 更新设置 | 更新分辨率/采样/OCR/代理/抓包过滤/自动最小化等设置。 | — |
| `cage_repair_settings` | 修复设置 | 恢复损坏的 CageUGC 设置并保留原文件。 | — |

### 文件传输（2）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_transfer_list` | 收件箱列表 | 列出主桌面与分身专用收件箱。 | — |
| `cage_transfer` | 文件传输 | 在收件箱与 UGC 项目目录之间复制文件（receive/send）。 | — |

### 网络与抓包（6）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_network` | 网络快照 | 查看当前会话 TCP/UDP 套接字、网卡、网关、DNS。 | — |
| `cage_network_interfaces` | 网卡列表 | 枚举 Npcap 可用网卡。 | — |
| `cage_capture_start` | 开始抓包 | 在预设专用网卡启动限时/限大小抓包。 | — |
| `cage_capture_status` | 抓包状态 | 查看进行中的抓包与已保存记录。 | — |
| `cage_capture_analyze` | 抓包分析 | 分析抓包文件，支持 TShark 显示过滤。 | — |
| `cage_capture_open` | 打开抓包 | 在分身内用 Wireshark 打开抓包记录。 | — |

### 多 AI 协作（3）

| 规范名 | 标题 | 用途 | 别名 |
|---|---|---|---|
| `cage_team` | 多 AI 协作 | 查看在线角色与租期规则，申请/批准/拒绝/释放/撤销/续期/保存自定义规则。 | — |
| `cage_shared` | 共享工作区 | 读写/轮询共享工作区文档（write 需上次 revision）。 | — |
| `cage_shared_file` | 共享文件 | 在共享区 Files 与 UGC 项目间复制文件，或查看小型文本材料。 | — |

## 页面状态与流程（SkyDive 式无 skill 自动化）

目标：不再依赖长 skill 文档。先用锚点把画面变成可判定的 page 状态，再用短步骤/工作流执行并验证下一步状态；同样的信息也可以由 `cage_tool_catalog` 按需取回。

### 锚点（约 6–15 ms 像素匹配 + 约 0.25–0.45 s WGC 捕获）

```json
{ "name": "cage_anchor_save", "arguments": { "window": "6007E", "name": "miliastra.main_editor", "region": [0.76, 0.03, 0.10, 0.07], "threshold": 0.86 } }
```
- `region` 是相对窗口的 `[x,y,w,h]`（0..1）。保存后 `cage_page_state {window}` 返回 `page / score / matched / pages[] / tookMs / matchMs`。
- `cage_page_wait {window, anchors:[\"miliastra.main_editor\"], timeoutMs:5000}` 返回 `reached / waitedMs / state`。
- 实测（会话 4→5，最终 0.6.0-dev）：首页/经典列表/主编辑器三锚点：`main_editor` 分数 0.9526，其它候选 0.65/0.68（均低于 0.86 阈值）；`tookMs` 约 267–415 ms 含 WGC 捕获，`matchMs` 6–15 ms。

### `cage_flow_run` 步骤

`steps` 是 JSON 数组，逐条执行，任一步失败立即返回 `{ok:false, failedAt, steps}`：

| action | 参数 | 说明 |
|---|---|---|
| `focus` / `focusWindow` | `{process?,title?}` | 切到指定窗口（flow 默认窗口） |
| `key` / `text` | `value` | 发键/文字（需 MCP 键鼠许可与前台） |
| `click` | `point:[fx,fy]` | 按窗口相对坐标点击 |
| `clickAnchor` | `anchor`, `optional?` | 锚点命中后才点击其中心 |
| `ocrClick` | `text`, `region?`, `timeoutMs?` | 轮询 OCR，找到文字中心并点击 |
| `scroll` | `delta`, `point?` | 窗口相对点滚轮 |
| `sleep` | `ms` | 等待 |
| `waitAnchor` / `waitPage` | `anchors` 或 `anchor`, `timeoutMs` | 等锚点页 |
| `assertPage` | `anchors` 或 `anchor` | 断言当前锚点页，失败即停 |
| `capture` | `save?` | 窗口捕获并放入回执 |
| `pageState` | — | 返回当前锚点状态 |

### 工作流（内置）

- `miliastra.focus`、`miliastra.classic_archives`、`miliastra.sandbox`、`miliastra.resources`、`miliastra.main_editor`
- `genshin.focus`、`genshin.paimon`、`genshin.close_paimon`、`genshin.qianxing`、`genshin.editor`。
  `genshin.qianxing` 从游戏世界开始，结束在 我的奇域 列表；`genshin.editor` 在此基础上点 编辑 并等待约 14 秒。
- `cage_workflow_list` 可看步骤数/目标窗口；`cage_workflow_run {name}` 运行；`cage_genshin_open {page}` / `cage_miliastra_open {page}` 是对应的语义入口。
- 0.6.0 原神 7.3 实机验证：`cage_genshin_open {page:"paimon"}` 1.36s → 派蒙菜单（genshin.paimon 锚点 0.9673）；`qianxing` 10.2s → 千星奇域菜单展开；手动确认 我的奇域（锚点 0.9668）→ 编辑 → 千星奇域编辑器加载。

### 示例

```json
{ "name": "cage_page_state", "arguments": { "window": "6007E" } }
{ "name": "cage_flow_run", "arguments": { "window": "6007E", "steps": [ {"action":"click","point":[0.305,0.55]}, {"action":"sleep","ms":8000}, {"action":"assertPage","anchors":["miliastra.main_editor"]} ] } }
{ "name": "cage_miliastra_open", "arguments": { "page": "classic_archives" } }
{ "name": "cage_genshin_open", "arguments": { "page": "paimon" } }
```

### OCR region 提速

`cage_ocr {window, region:[x,y,w,h]}` 只裁切识别小区域；比整窗识别更省时、更少误识别。`cage_flow_run` 的 `ocrClick` 也支持 `region`。

### 注意事项

- 锚点与窗口大小/主题/DPI 有关；窗口布局改变后锚点分数会下降，`cage_page_state` 会显示低分或 `page:null`，用 `cage_anchor_save` 重新采集。
- `cage_page_state` 无 window 参数时默认用当前前台窗口；也可通过 `cage_genshin_state` / `cage_miliastra_state` 自动找游戏窗口。
- `cage_genshin_*` 的坐标流程来自 1600×900 显示器、1296×759 原神窗口的实测路线；不同窗口分辨率的 UI 布局需用锚点/OCR 调整。
- 没有 skills 文件时也可工作：工具说明与元数据来自 `cage_tool_catalog`；具体业务页面锚点/工作流保存在 `Data/Anchors` 和 `Data/Workflows` 或内置 `Workflows.json`。


### 长流程与超时

- 本地 SessionPipe 的每个请求原有 16 秒期限，长 flow 会被切断（CG110）。0.6.0 对 `cage_flow_run`、`cage_workflow_run`、`cage_genshin_open`、`cage_miliastra_open`、`cage_assistant` 放宽到 **120 秒**。实测一个含 17 秒 sleep 的 flow 成功返回（tookMs 17376）。MCP 客户端自身的 timeout 请设为 ≥120s（测试用 `tests/mcp-client.cjs` 已改为 60s）。
- `cage_genshin_open {page:"editor"}` 会把 qianxing 的整条路线（约 10 秒）和编辑加载（约 17 秒）连起来，总计约 27 秒，请确保客户端 timeout 足够。
