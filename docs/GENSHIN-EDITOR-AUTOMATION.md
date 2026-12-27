# 原神编辑器自动化（yx.*）— 用锚点/工作流复刻旧 qx_editor_clone 的 automation

0.6.0 起 CageUGC 有 `cage_anchor_save / cage_page_state / cage_flow_run / cage_workflow_run` 这套「SkyDive」状态机。
本目录把旧 `EditorInputSession.exe`（qx_editor_clone）里那套 `qx_automation_run` 的常用能力，按新机制复刻成：
**7 个页面锚点 + 7 条工作流 + 1 个 Node 监督脚本 `yx.mjs`**，用于「千星奇域」官方编辑器（原神窗口，1282×752 截图空间）。

## 组成

| 文件 | 内容 |
|---|---|
| `anchors/yx.*.json + .png` | 7 个页面锚点（见下表） |
| `workflows/yx.*.json` | 7 条工作流（见下表）；安装后出现在 `cage_workflow_list` |
| `yx.mjs` | 监督脚本：classify / to-editor / to-list / open-ext / edit-ach / run / shot / flow-list |
| `cage-lib.mjs` | MCP stdio 客户端（请求超时可配，默认 180s；替代 `tools/mcp-scripts/mcp-client.cjs` 的 17s 固定超时） |
| `install.ps1` | 把 anchors/workflows 复制进 `<release>/Data/Anchors` 与 `Data/Workflows` |

别名：`yx` = 原神/千星奇域编辑器；区别于 `genshin.*`（游戏世界/我的奇域）。

### 锚点（区域相对 1282×752 截图，阈值见 json）

| 名字 | 来源截图区域(px) | 说明 | 实测分数 |
|---|---|---|---|
| `yx.editor` | (0,60,290,240) 左侧 自定义/物件 树 | 编辑器主界面 | 0.98 |
| `yx.drawer` | (48,90,240,78) 磁贴第一行 | 抽屉/系统菜单打开 | 0.94 |
| `yx.ext_system` | (280,192,230,60) 外部系统管理标题+成就页签 | 外部系统管理 | 0.98 |
| `yx.ach_dialog` | (392,240,60,24) 「成就编辑」标题 | 成就编辑对话框 | 0.97 |
| `yx.save_prompt` | (570,318,150,26) 「保存提示」 | 退出时的保存提示（阈值 0.92） | 待补实测 |
| `yx.world` | (5,5,110,110) 小地图 | 游戏大世界 | ~0.95 |
| `yx.local_archives` | (40,42,430,40) 本地存档/已上传页签 | 我的奇域 · 本地存档列表 | 0.96 |

### 工作流

| 名字 | 从 → 到 | 说明 |
|---|---|---|
| `yx.drawer_open` | editor → drawer | 点左上抽屉图标 |
| `yx.ext_open` | editor → ext_system | 抽屉 → 点外部系统管理磁贴（含 450ms 等待） |
| `yx.ext_tile_click` | drawer → ext_system | 抽屉已开时直接点磁贴 |
| `yx.ach_edit_open` | ext_system → ach_dialog | 点「默认成就」编辑铅笔 |
| `yx.editor_exit_save` | editor → world | 抽屉 → 左下出口图标 → 有保存提示点保存 → 等 world |
| `yx.list_edit_first` | local_archives → (加载中) | 点第一张存档「编辑」并等 2 秒；随后轮询 yx.editor（加载约 24s） |

`yx.mjs` 里的 `to-list` = `yx.editor_exit_save` + 内置 `genshin.qianxing`；`to-editor` = `yx.list_edit_first` + 轮询。

## 用法

```powershell
# 先用 Expand-Archive 把 Build-Release.ps1 产出的 zip 解压到 artifacts/release/，自动选择最新的已解压目录（也可用 $env:CAGEUGC_EXE 覆盖）
$pkg = Get-ChildItem .\artifacts\release\CageUGC-*-win-x64 -Directory -ErrorAction SilentlyContinue |
  Sort-Object { [version](($_.Name -replace '^CageUGC-','') -replace '-win-x64$','') } -Descending |
  Select-Object -First 1
if (-not $pkg) { throw "请先用 Expand-Archive 解压 artifacts/release/CageUGC-*-win-x64.zip 后再运行。" }
$exe = Join-Path $pkg.FullName 'CageUGC.exe'
# 1) 安装锚点/工作流（一次性；自动选择最新解压目录，也可传 -Release 指定）
powershell -NoProfile -ExecutionPolicy Bypass -File docs\examples\yx-automation\install.ps1 -Release $pkg.FullName
# 2) 监督脚本
$env:CAGEUGC_EXE = $exe   # 可选；设置后覆盖 yx.mjs 的默认查找路径
node docs\examples\yx-automation\yx.mjs classify      # 当前页面 + 各锚点分数
node docs\examples\yx-automation\yx.mjs to-list       # 任意状态 → 本地存档列表
node docs\examples\yx-automation\yx.mjs to-editor     # 列表/世界 → 编辑器主界面（含重载 24s）
node docs\examples\yx-automation\yx.mjs open-ext      # 编辑器 → 外部系统管理（含重试）
node docs\examples\yx-automation\yx.mjs edit-ach      # → 成就编辑对话框
node docs\examples\yx-automation\yx.mjs run yx.ext_open
node docs\examples\yx-automation\yx.mjs shot out.jpg  # 保存当前原神窗口截图（JPEG）
```

`yx.mjs` 自带 find-window（按 process `YuanShen`）、`cage_window_switch` 前置、按页面自动 ESC 退层等逻辑。
等价于旧 `qx_automation_run classify / open-local-archives / open-system-menu` 的组合。

## 和旧 qx_editor_clone 对照

| 旧 qx | 新方案 |
|---|---|
| `qx_automation_run classify` | `cage_page_state {window}`（锚点优先）+ `yx.mjs classify` |
| `open-local-archives` | `yx.mjs to-list`（退出保存→世界→genshin.qianxing） |
| `open-system-menu` | `yx.drawer_open` / `cage_flow_run` |
| 导入/导出对话框 automation | 导出用 `cage_ui` 的 observe/set_value/invoke 操作「导出关卡」文件对话框 |
| 脚本库 `editor-workflows.cjs`（在 EditorInputSession 侧，JS） | `yx.mjs` + `Data/Workflows/*.json`（在 CageUGC 侧） |

## 实测（2026-12-23，子会话）

- `yx.drawer_open`：2.8s，drawer 0.9367 ✅
- `yx.ext_tile_click`：2.4s，ext_system 0.9835 ✅
- `yx.ach_edit_open`：2.0s，ach_dialog 0.973 ✅
- `yx.editor_exit_save`：9.0s，world ✅
- `yx.list_edit_first` + 轮询：约 26s 到 editor 0.9838 ✅
- `yx.mjs to-list` / `to-editor` / `open-ext` 全链路通过 ✅
- 旧 qx 时间：脚本化单步约 1–3s；新方案主要慢在「加载 24s」和每步多一次 WGC（~0.2s），流程语义一致。

## 已知限制（游戏 UI 行为，非工具问题）

1. **成就编辑对话框每个编辑器会话只能打开一次**：ESC 或 ✕ 关闭后，再点铅笔只聚焦不弹窗；需回列表重新进编辑器。
2. **外部系统管理用 ESC 关闭后**，再点抽屉磁贴有时只关抽屉；同样重载编辑器可恢复。→ 设计自动化时：一次编辑器会话内只进一次外部系统管理、只开一次成就编辑框；做完直接走 `to-list`。
3. 编辑器加载后前台会跳到「千星沙箱」窗口（BeyondEditor）；所有 `cage_input` 前需 `cage_window_switch` 回原神（`yx.mjs`/工作流 focus 已处理）。
4. `cage_input` 坐标是屏幕物理坐标；工作流里的 `point` 是相对窗口捕获的归一化 [0..1]（`x/1282, y/752`），截图坐标 → 归一化即可，不必再加窗口原点。
5. `tools/mcp-scripts/mcp-client.cjs` 固定 17s 超时：长流程（>17s）会被客户端断开（服务端仍会继续执行）。用 `cage-lib.mjs`（可配超时）或把长流程拆短+轮询。
6. `yx.save_prompt` 锚点在「外部系统管理」页面也会拿到 0.927（阈 0.92）——page 取最高分（ext_system 0.98 更高）所以不影响；若在别的页面同时出现两锚点接近，以 `page` 字段（最高分）为准。

## 重新生成锚点

锚点从本地实机窗口截图中裁剪按钮/菜单文字或图标小块生成（仅保留界面片段，不含账号 UID、头像、昵称或路径），已随仓库分发于 `src/CageUGC/Assets/Anchors/` 与本目录的 `anchors/`；本地原始截图与裁剪中间脚本不随公开仓库分发。
（注意 PowerShell 变量大小写不敏感：`$w` 与 `$W` 是同一个变量——曾因此把锚点存成整张 1282×752。）
