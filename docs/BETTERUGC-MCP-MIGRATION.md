# BetterUGC → CageUGC：窗口捕获与自动化脚本迁移（0.5.0）

来源：维护者 BetterUGC 47.1 工作区的编辑器自动化源码（原生 WGC 捕获与窗口服务代码）。目标是让 CageUGC 在不依赖 BetterUGC 操控台/QX_DESK_MCP 的前提下获得同类的窗口级捕获、基础操作脚本、自动最小化、回退和录制学习能力。

## 已迁入

| BetterUGC 来源 | CageUGC 0.5.0 落地 | 说明 |
| --- | --- | --- |
| `native/WindowCapture.cpp`（Windows.Graphics.Capture） | `src/CageUGC/WindowCapture.cs` + 源码编译的 `QxWindowCapture.dll` | 保留 DWM 扩展边框、WGC 窗口渲染、遮挡采样、内容非空检查；增加 session 归属校验。 |
| `session/Windows/EditorWindowService.Capture.cs` | 同文件 + `cage_window_view` / `cage_window_capture` | WGC 失败时回退桌面 CopyFromScreen 或 WM_PRINT。返回 frame/area/client、foreground/occluded、backend。 |
| `qx_view` | `cage_window_view` | 看窗口几何、前台、遮挡状态。 |
| `qx_capture` | `cage_window_capture` | 可截被遮挡/非前台窗口；不要求 foreground；`save:true` 保存在 Captures。无 BetterUGC 的识别图/跟踪框/4B vision 专属字段。 |
| `DesktopCloneInputGuard` / `SetAutomationInput` | `PreviewSignal.cs` + viewer `cage_preview` + 设置 `AutoMinimizeOnOperation` | 每个输入/窗口操作开始前通知查看窗；按设置最小化并在结束后恢复。只有 mutating 操作触发。 |
| 自动化设计中的「撤销与重做」 | `cage_history`（list/undo/redo/clear） | 自动可逆范围：cage_ui 的 set_value、toggle、expand、collapse；点击/键入等不回退，通过回执提示用应用自身撤销。 |
| `qx_automation_list` / `qx_automation_run` | `cage_script`（list/run/delete） + `cage_record`（录制/学习） | 不通用迁移 BetterUGC 的 30+ 游戏参考图工作流，改为 5 个通用基础脚本 + 从成功录制/最近历史学习的脚本。 |

## 帮助脚本迁移（`tools/mcp-scripts/ported/`）

以下从 `editor-input/desk/Scripts/` 原样复制；它们不带 QX_DESK_MCP 依赖，可直接作为 Node 工具模块使用。

- `step-timing.cjs`：300 ms 输入间隔与失败后复核一次。
- `screenshot-cache.cjs`：临时候选截图/识别图缓存与过期清理。
- `game-preview-layout.cjs`：16:9 预览区域归一化辅助。
- `editor-ocr.cjs` + `read-editor-text.ps1`：本地 OCR 区域读字（CageUGC 自身另有 cage_ocr 工具）。

许可证/来源说明：这些文件取自同一用户的 BetterUGC 工作区，未从外网下载。

## 新增的基础操作脚本

`cage_script` 内置（C#，MCP 可直接调用）：

- `wait-window`：等标题包含文本的窗口出现/消失，返回首个匹配。
- `focus-window`：按标题找窗口并切前台（使用带 AttachThreadInput/SwitchToThisWindow 回退的 cage_window_switch）。
- `capture-window`：按标题做后台窗口捕获，不切前台。
- `wait-text`：轮询前台截图 OCR，直到折叠空白后的文字包含目标。
- `click-text`：轮询前台截图 OCR，找到目标单词后按其中心点击，供无法用 UIA 的自绘界面使用。

`tools/mcp-scripts/basic-ops.cjs` 是带 CLI 的 MCP 脚本集合（另附 `mcp-client.cjs`），沿用并扩展了 BetterUGC 的 `status` / `inspect` / `capture` / `standardize-window` 等动词，新增 windows、wait-window、focus-window、wait-text、click-text、type、key、shot、history、undo/redo、record-*、script-list、script-run、call。

## 未迁入（有明确边界）

- `qx_data_tools`/`qx_data_call`、`qx_entity_catalog`、图/模型审核预览、数据工具仓库：依赖 BetterUGC 随包 Node/Python 和外部千星数据工具，不属于窗口捕获/CageUGC 最小自动化范围。
- `editor-workflows.cjs` 的 30+ 游戏工作流（quick-save、playtest、open-local-archives、graph-variable 等）：绑定 BetterUGC 的 `QX_DESK_MCP` 私有协议、BetterUGC 截图参考库与具体原神窗口坐标；直接复制不能在本机 CageUGC 上工作。
- BetterUGC `qx_input` 的完整键盘目录 / hold / map / overlay 跟踪：CageUGC 继续使用自己的 `cage_input` 与 `cage_ui`。

## 安全与边界

- 窗口捕获只读取当前分身 session 中可见、未最小化的窗口。
- 没有修改游戏/离线编辑器文件、系统 UAC 或注册表。
- 自动最小化只影响主桌面上的「CageUGC · 分身画面」窗口状态；RDP 连接、键鼠许可和分身内程序不变。
