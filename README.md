# CageUGC

[![CI](https://github.com/Evefliver/CageUGC/actions/workflows/ci.yml/badge.svg)](https://github.com/Evefliver/CageUGC/actions/workflows/ci.yml)
[![License: MITNC-1.0](https://img.shields.io/badge/License-MITNC--1.0-red.svg)](LICENSE)

CageUGC 0.8.1+20261223.2 是面向 Windows x64 分身桌面的独立工作台。应用入口、控制通道、浏览器和数据目录使用 CageUGC 自己的配置。

- 仓库地址：<https://github.com/Evefliver/CageUGC>；预编译 Windows x64 包见 [GitHub Releases](https://github.com/Evefliver/CageUGC/releases)。
- 许可证：主体采用 **MIT + NO CLAUDE（MITNC-1.0）**（`LicenseRef-MITNC-1.0`）——对其他主体给予 MIT 式授权，明确排除 Anthropic 及其关联方/代理/Claude 与爬虫等系统。该许可证属于**源码可用（source-available）**而非 OSI 认证开源许可证，详见下文[许可证与第三方组件](#许可证与第三方组件)。
- 隐私边界：源码仓库和 Release 压缩包**不包含**本机 `Data/`、`settings.json`、个人绝对路径配置、抓包记录、日志或实机隐私截图。运行后产生的数据只保存在本机解压目录的 `Data/` 下。使用前请阅读 [`使用声明.md`](src/CageUGC/Assets/USAGE-NOTICE.md)。

0.8.1 修复部分全新环境首次启动或左下角查看「使用声明」时读取声明文本失败的问题，同时完善离线构建脚本对 Windows 自带 PowerShell 5.1 与不同已装 Windows SDK 版本的支持，并在 CI/发布门禁中加入解压包首次启动 GUI 冒烟。

0.8.0 加入首次使用声明、按帧连续观察与输入前复核、AI 暂停和专注预览。工具页使用独立布局，设置、协作与分身工作台随宽度调整分栏。见 [0.8.0 使用与操控](docs/DESKTOP-0.8.0.md)。

0.7.0 在 MCP 中提供分身就绪检查、按页面状态导航、OCR 唯一命中、UIA 流程步骤和六项 GIL 核验。安装、调用与兼容范围见 [0.7.0 自动化说明](docs/AUTOMATION-0.7.0.md)。

## 一键启动

1. 双击发布目录里的 **CageUGC-Start.cmd** 打开主桌面页。使用 **连接本机分身** 连接新分身，或用 **迁入已有分身** 在现有分身中打开工作台。也可在设置中选用启动时自动连接。
2. 点 **复制 MCP 配置**，交给同一台 Windows 上的 AI 客户端。配置使用 `mcp --auto`，会话号变化后仍可使用。也可用 `mcp --session N` 指定工作台会话。
3. 若任务计划程序启动工作台失败，在已经连接的分身内打开 **CageUGC-Workspace.cmd**。在另一台 Windows 虚拟机或独立 RDP 会话中也可这样启动工作台，AI 客户端需运行在对应的 Windows 环境。

直接运行 CageUGC.exe 打开主桌面页。Windows 子会话功能需要已经启用。迁入已有分身时，画面已连接的分身继续使用原预览；已断开的分身则复用原会话恢复画面。关闭连接窗口时，如果本窗口连接的分身桌面仍在运行，会先询问是否注销分身；确认后注销该 Windows 子会话再退出，取消则保留画面。只想释放预览时用工具条的 **断开画面**，分身会话和其中的应用继续运行。窗口按当前显示器工作区和缩放启动，预览尽量占用中间空间。连接后保持分身画面比例。工具条的整理窗口会把分身前台窗口移入可见区域，切换窗口可选应用或发送分身 Alt+Tab。 [Microsoft 子会话文档](https://learn.microsoft.com/zh-cn/windows/win32/termserv/child-sessions)

### 关闭保护与一键注销

- **退出前确认注销。** 连接窗口退出前检查本窗口连接/启动的 Windows 子会话是否仍处于活动或已断开状态。仍在运行时阻止直接退出，显示与应用同一主题的“关闭保护”卡片确认窗（Canvas 背景、白色消息卡、语义色图标，危险动作为红色实心按钮，默认焦点保持在“保留分身”）。选择“保留分身”保持软件和分身画面；选择“注销并退出”则先断开 RDP 预览，再调用 Windows 注销该子会话，确认注销完成后才关闭 CageUGC。所有提示框（关闭保护、注销失败、运行错误、启动失败）统一使用 `Ui.Alert` / `Ui.Confirm` 主题组件，不再使用系统 MessageBox；程序仅在主题资源自身无法加载时回退到系统提示。注销失败时软件保持打开并显示原因，后台清理异常只写入活动日志，不再弹出 CG900 未处理异常提示。
- **注销分身。** 工具条上的 **注销分身** 可单独注销当前分身桌面并结束其中运行的应用。第一次点击后原按钮变为 **再次点击确认注销** 的红色实心状态，不弹窗；4 秒内再次点击才执行注销，超时自动恢复。点击 **断开画面** 后再点它，也能清理仍在后台运行的分身。
- **视觉与动效。** 查看器工具条保持单行紧凑排列（包含全部动作与开关），采用低饱和度的语义配色：连接为主色蓝、打开工作台为柔和绿、断开画面为暖灰黄、注销为警示红，其余工具使用协调的冷灰蓝；无底板投影或外凸阴影。悬停/按下只有轻微的缩放和着色反馈，开关保留滑块过渡动画，禁用状态降低整块按钮的饱和度与透明度。

### 分身工作台精简

- 分身中的 CageUGC 工作台只保留日常运行入口：**工作台**、**文件传输**、**活动日志**。工作台内保留应用与项目启动、延时截图/OCR 与 MCP 键鼠授权。
- **外观、应用与项目、网络与抓包、运行库、多 AI 协作、共享工作区、设置、诊断与修复** 统一在主桌面 CageUGC 中管理。分身工作台顶部会提示这一点，不再显示这些配置入口或「管理启动项」按钮。
- 主桌面保存设置后，分身工作台在下一次刷新（约 1 秒）读取新的应用与项目列表和外观，无需重启工作台。主桌面与分身共用同一份 Data/settings.json。

### 浅色与夜间外观

- 主桌面 → **设置** → **外观**：可选择「主桌面外观」为浅色（日间）或深色（夜间）。「分身桌面跟随主桌面（同时管理）」默认开启，因此切换主桌面外观时，分身工作台会同步切换。
- 关闭跟随开关后，「分身桌面外观」下拉框可用，可为主桌面和分身分别配置外观。
- 浅色仍是原有灰白蓝主题；夜间模式重新映射画布、卡片、文本、线条、强调色、工具条语义色、禁用状态、表格、滚动条和标题栏，提示窗、设置窗口与任务管理器一同使用该外观。0.3.6 修正了 WPF DataGrid 的 RowBackground 在夜间模式仍使用系统白色、导致任务管理器与活动日志等表格隔行出现亮色条的问题；任务管理器及所有使用统一 DataGrid 样式的页面均已修复。
- 主题切换不需要重启：主桌面与分身每秒检查一次 settings.json 的修改时间并应用变化。设置字段为 `appearance`（light/dark）、`followMainAppearance`（默认 true）和 `workerAppearance`（light/dark）。

### 任务管理器

Windows 11 的 `taskmgr.exe` 在 Windows 子会话中会立即退出并返回 `0x80070032`（ERROR_NOT_SUPPORTED）；直接启动、ShellExecute、Explorer 和 32 位版本都一样，属于系统限制，不是 CageUGC 的路径问题。0.3.5 把工作台的「任务管理器」改为 **CageUGC 会话内进程管理器**：只列出当前分身会话的进程，显示 PID、内存、线程数并每 2.5 秒刷新；可按列排序、选择进程结束任务（会显示主题化确认；禁止结束正在管理分身的 CageUGC 工作台自身），失败时在窗口内显示 CG209。
`cage_launch` 的 `app: "resources"` 同样打开这个窗口并返回 `{opened:true, manager:"CageUGC 任务管理器", session:N}`。

### 结构化 Computer Use（Skylark 快速路径）

0.4.0 新增 MCP 工具 **cage_ui**：在普通桌面应用里优先读 Windows UI Automation 控件树，不再每步截屏 + OCR。阅读方法：`cage_ui {action:"observe"}` 返回 `rev` 与带 `ref`、`role`、`name`、`value`、`focused`、`bounds`、`state` 的控件；再用 `rev+ref`（或 `name+role`）调用 `invoke / toggle / set_value / focus / select / expand / collapse / scroll_into_view / click`。`wait` 用本地状态条件（exists、gone、enabled、disabled、focused、value_equals、value_contains、title_contains、changed）等界面响应，不固定睡眠。动作前核对控件仍同名、可见、同位，失效返回 CG321；`returnState:false` 可只拿回执，默认会带回下一次的快照。`cage_ui` 不需要 GPU 或本地模型，用 Windows 自带的 UI Automation；需要像素/自绘界面时再回退 `cage_screenshot` / `cage_ocr` / `cage_input`。

测试环境 (1600×900 子会话，0.4.0 发布构建) 的对照：记事本 `observe` 中位 28.3 ms、42 个控件/4.4 KB 文本，对照截图 base64 655 KB、OCR 中位 302.8 ms；记事本 `set_value` 35.6 ms，`wait` 32.3 ms（实际等 25 ms）。任务管理器 `observe` 110 个控件/10.7 KB、中位 144.1 ms；`invoke` 刷新 190.7 ms 并带回正确的新状态；by-name 刷新 65.3 ms。设计、实现细节、逐轮优化和限制见 [Skylark Computer Use 设计与测量](docs/SKYLARK-COMPUTER-USE.md)，复现脚本为 `tests/computer-use-bench.cjs`。

### 0.6.0：SkyDive 式页面状态 / 流程、MCP 命名规范化、页内导航与多 AI 复核

- **页面锚点识别（快、准、无 skill）**：新增 `cage_anchor_save / cage_anchor_list / cage_anchor_delete / cage_page_state / cage_page_wait`。保存窗口局部画面后，`cage_page_state` 用归一化灰度匹配返回 `page / score / matched`；实测主编辑器锚点 0.9526，另外两个候选仅 0.65/0.68，`tookMs` 约 267–415 ms（主要是 WGC 捕获），`matchMs` 6–15 ms。`cage_page_wait` 可等指定页面，`cage_flow_run` 用 `waitPage / assertPage` 做验证。
- **流程/工作流**：`cage_flow_run` 的 `steps` 支持 focus / focusWindow / key / text / click(point) / clickAnchor / ocrClick / scroll / sleep / waitAnchor / waitPage / assertPage / capture / pageState，失败即停并回 failedAt。`cage_workflow_list / cage_workflow_run` 提供内置流程（miliastra.focus / classic_archives / main_editor / sandbox / resources；genshin.focus / paimon / close_paimon / qianxing / editor）；另新增 `cage_genshin_state`、`cage_genshin_open`、`cage_miliastra_state`、`cage_miliastra_open` 语义入口。`cage_ocr` 支持 `region` 裁切并配合 `ocrClick`。
- **MCP 命名规范化与用途**：52 个工具（当前为 54 个规范工具）统一 `cage_*` + 域前缀；`ugc_assets / ugc_inspect` 的规范名为 `cage_ugc_assets / cage_ugc_inspect`（旧名保留为别名）；annotations 带 `title / cageCategory`；新增 `cage_tool_catalog`（分类、别名、用途，可查询）。完整参考：[MCP 工具目录](docs/MCP-TOOLS.md)。
- **软件内页面，不再弹窗**：点击左侧导航（设置、文件传输、网络与抓包、运行库、活动日志、多 AI 协作、共享工作区、诊断与修复）改为在窗口内直接切换 PageHost 页面；左侧导航保持高亮，页面顶部有「← 返回」、Esc 也可返回；RDP 预览的 WindowsFormsHost 在页面打开时折叠以解决 WinForms airspace 覆盖问题。ViewerSmoke 已逐页跑通 8/8 页面（浅色/深色）。
- **多 AI（含自定义规则）复核**：live-collaboration 8 项通过：RDP 工作台、Notepad 窗口/截图、手动控制阻止并行 AI、`cage_team save_rule` 自定义 scout 规则（优先级 6 / 默认 60 / 单次 180 / 累计 720）并在申请时把 999 秒截到 180、高优先级排队+10 分钟租约、调度者离线收权、共享文档冲突/交接/材料传输、内置任务不依赖 Skill 或模型凭据。协作调度与共享工作区核心规则由 `tests/Program.cs` 中的本地回归覆盖（无需额外本地证据文件）。
- **原神 7.3 实机验证**：`cage_genshin_open {page:"paimon"}` 1.36s 打开派蒙菜单（genshin.paimon 锚点 0.9673）；`qianxing` 10.2s 展开千星奇域菜单；确认 我的奇域 锚点 0.9668 → 点 编辑 → 千星奇域编辑器加载成功。另修复长 flow 的 16s 本地 RPC 超时（放宽到 120s，17s 流程实测通过）。
- 既有功能保持：窗口捕获、自动最小化、cage_history 回退、cage_record 录制学习、离线编辑器打开验证。

### 0.5.0：窗口捕获、自动化脚本、自动最小化与可回退录制

- **BetterUGC 窗口捕获**：`cage_window_view` 看窗口几何/前台/遮挡；`cage_window_capture` 用 `QxWindowCapture.dll` 的 Windows.Graphics.Capture 抓指定窗口自身内容，不要求该窗口在前台，也能抓被遮挡窗口。返回 `backend`（windows-graphics-capture / desktop / wm-print）、`occluded`、frame/area/client。WGC 失败时回退桌面或 WM_PRINT；窗口需可见且未最小化。实测（测试子会话中，记事本被其他窗口覆盖）：`occluded:true`、`backend:"windows-graphics-capture"`，截图仍是记事本。`cage_screenshot` 仍要求前台；`cage_window_capture` 不要求。
- **自动化脚本**：`cage_script` 内置 `wait-window`、`focus-window`、`capture-window`、`wait-text`、`click-text`，也可运行 `cage_record` 保存的学习脚本。`tools/mcp-scripts/basic-ops.cjs` 是命令行 MCP 脚本集（windows / wait-window / capture / type / ...）；从 BetterUGC 迁入的 5 个通用辅助模块在 `tools/mcp-scripts/ported/`。迁移范围与未迁入项见 [BetterUGC → CageUGC 迁移说明](docs/BETTERUGC-MCP-MIGRATION.md)。
- **操作时自动最小化（设置）**：设置 → MCP 页新增「AI 操作时自动最小化主桌面分身画面」，默认关闭。开启后，每次 MCP 输入或窗口操作开始，主桌面的「CageUGC · 分身画面」窗口自动最小化，操作结束后恢复原状态；期间你看不到预览，窗口会短暂从任务栏消失，操作结束后不一定会回到最前。只读 screenshot/OCR/observe/windows 不会触发；RDP 连接、键鼠许可和分身内程序不受影响。开关的完整后果也直接写在设置页开关下方。也可用 `cage_settings_set {autoMinimizeOnOperation:true|false}` 切换，日志 CG331 同时记录开始/结束。
- **操作回退**：`cage_history {action:"list"}` 查看动作；`undo` / `redo` 只回退/重做可逆的 `cage_ui` 结构化编辑（set_value、toggle、expand、collapse）——其他鼠标/键盘/游戏操作不会自动反转，会提示使用应用内撤销。新的动作发生会清空 redo。
- **操作录制与学习**：`cage_record` 的 start → 操作 → stop 保存为命名脚本（持久化在 `Data/Automation/scripts.json`）；`learn` 可把最近历史学习为脚本；`cage_script {action:"list"}` 列出内置/学习脚本，`run` 回放（第一步失败即停止并返回失败步）。`cage_record`/`cage_history`/`cage_script` 自身不录制。
- **离线编辑器分身验证（0.5.0）**：在独立子会话中逐级打开离线编辑器 `BetterUGC.exe`（路径在本机设置中自行指定）：存档管理首页（103 项）→ 点击「经典模式」（14 项）→ 点击存档卡 → 主编辑器与 BetterUGC.Tools 千星沙箱/资源管理器页面加载。只做页面打开和操作，未重编译 Unity 工程。见 [离线编辑器分身验证](docs/OFFLINE-EDITOR-CLONE-0.5.0.md)。

### 原神启动与千星奇域入口（0.4.1）

- **为什么以前启动失败。** Windows 分身是受限子会话：无法显示 UAC 授权窗口。`YuanShen.exe` 自带 requireAdministrator 清单，常规 ShellExecute 返回 CG206（Win32 50）；直接 CreateProcess 返回 740（需要提升）。官方启动器 `launcher.exe` 会再起同样要求管理员权限的 `HYP.exe`，弹出「[2-1] 不支持该请求」。
- **0.4.1 修复。** 工作台启动原神时，给子进程设置 Windows 标准应用兼容层 `__COMPAT_LAYER=RunAsInvoker` 并改用 CreateProcess，以当前用户身份启动 `YuanShen.exe`；选择官方启动器时同样走该层并传 `--game=hk4e_cn`。该层只在原神启动时设置，不影响其他应用；也不会把游戏提权。日志 CG200 会标出「RUNASINVOKER 兼容层」。
- **实测路线（2026-12-23，原神 7.3.0，子会话）。** `cage_launch {app:"game"}` 成功（约 58 ms 提交请求，4 秒出现原神窗口）→ 标题画面 **点击进入** → 游戏内按 Esc 打开派蒙菜单 → 把菜单滚动到底部 → 展开底部 **千星奇域** 分区 → 点击 **我的奇域** → 选择本地存档的 **编辑** → 千星沙箱关卡编辑界面（原神窗口进入场景编辑，另有 `BeyondEditor` 的千星沙箱/资源管理器辅助窗口）。原始截图本地留存、未随仓库分发。
- 若选择官方启动器，0.4.1 用同一 RUNASINVOKER 层实测可打开「米哈游启动器」正常界面。原神存档由游戏自己管理，CageUGC 不复制或修改。详细复现记录见 [原神 7.3 千星奇域启动修复与关卡编辑实测](docs/GENSHIN-MILIASTRA-0.4.1.md)。
### 分身性能

- RDP `PerformanceFlags` 在原有壁纸、菜单动画之外，还关闭全窗拖动、主题动画、光标阴影和光标闪烁（`CG109` 日志会确认）。这会减少子会话的远程重绘流量。
- 拖动窗口时合并 90 ms 内的尺寸通知，避免每移动一个像素就重复调整 RDP ActiveX 画面；相同的缩放尺寸不再重复设置。连接成功后主窗口的状态轮询由 500 ms 降到 900 ms，断开后恢复。
- 性能采样按 PID 复用 CPU 基线，去掉了每个进程额外的 StartTime 查询；启动保护每一轮只取一次进程快照（此前会对每条规则重复枚举全部进程），间隔调整为 1.8 秒。仍保留高负载降频和截图冷却。

## 工作台

| 功能 | 使用范围 |
| --- | --- |
| 原神与千星奇域 | 优先从 Windows 安装记录发现原神，也可选择原神主程序或官方启动器。0.4.1 起子会话内用 RUNASINVOKER 兼容层启动（见上）。千星奇域从派蒙菜单 → 展开底部「千星奇域」→ 我的奇域 → 编辑进入。若检测到其他会话已有原神进程，CageUGC 会保留原进程并提示。 |
| 应用与项目 | 主桌面设置中配置 Edge 或 Chrome、项目文件夹或程序、参数和工作目录。工作台提供程序启动；任务管理器为 CageUGC 会话内进程管理器（见上）。 |
| UGC 基础 | 枚举项目目录中的 GIL、GIA、Lua、JSON、TypeScript，检查文件属性和小型 JSON 的顶层键。 |
| 键鼠与识别 | RDP 预览默认只观看。MCP 输入要求当前分身授权及目标窗口有焦点，支持按键、文本、定位、单击和滚轮。截图或 OCR 可用分身主屏或前台窗口。OCR 用已安装的 Windows 语言。 |
| 双向传输 | 同一份 CageUGC 安装下的主桌面和分身使用 Data/Exchange/ToWorkspace、ToHost。先写临时文件，复制完成才显示为收件；同名自动改名。单文件上限 4 GiB。 |
| 网络配置与诊断 | 查看当前 Windows 会话的 IPv4 和 IPv6 TCP、UDP 套接字，以及本机网卡、DNS 和网关。代理只传给 CageUGC 的独立 Edge 或 Chrome，完整退出该浏览器后重开应用。 |
| 抓包 | 内置 PCAP 和 PCAPNG 文件统计。安装 Wireshark 可增加 TShark 显示过滤、协议字段预览及 Wireshark 图形打开功能。已安装 Npcap 且在设置中指定专用网卡后可实时抓包，每次 3–60 秒、约 32 MB 上限。Windows 网卡是本机资源，共享网卡上可观察到其他会话流量。 [Dumpcap 文档](https://www.wireshark.org/docs/man-pages/dumpcap.html) [TShark 文档](https://www.wireshark.org/docs/man-pages/tshark.html) |
| 运行库 | 检测 .NET、.NET Framework、VC++ x64 和 x86、UCRT、DirectX、WebView2、Node.js、Python、Java、Git、PowerShell 和 Wireshark 组件。发布包自带 CageUGC 使用的 .NET Desktop 10。 [Microsoft VC++ 运行库](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist) |
| 性能、日志与修复 | 采样会话 CPU、进程工作集和系统内存压力。持续高负载时降低采样频率和截图尺寸，延长截图冷却。日志按进程输出 JSON Lines。设置损坏可恢复备份或默认值，并保存原文件。会话工作集加总可能重复计入共享内存页。性能相关的 RDP 重绘、尺寸防抖与采样开销优化见「分身性能」。 |

### 数据目录

- Data/settings.json 保存设置，Data/settings.json.bak 保存上一份有效设置。应用和项目路径支持程序目录相对路径。
- 默认项目目录为 Data/Projects。日志、手动截图和抓包分别位于 Data/Logs、Data/Captures 和 Data/Network。日志按约 1 MiB 滚动并清理七天前记录，截图保留最近 30 张。
- 常用错误码包括 CG101 会话身份未通过、CG102 子会话已占用、CG106 工作台启动失败、CG108 RDP 连接失败、CG112 MCP 无工作台、CG114 注销分身桌面失败、CG209 结束分身进程失败、CG202 游戏路径未找到、CG203 其他会话已有游戏、CG301 截图或输入节流、CG307 OCR 不可用、CG320 界面结构不可读、CG321 快照已过期、CG322 控件找不到或不唯一、CG323 控件不支持该动作、CG325 cage_ui 参数无效、CG401 设置错误、CG601 传输路径无效、CG701 Wireshark 未配置、CG704 抓包网卡或时长无效。

## MCP

本地 stdio MCP 使用同一 Windows 用户的命名管道。AI 客户端可用 tools/list 查看 工具的参数。 [MCP 工具规范](https://modelcontextprotocol.io/specification/2025-11-25/server/tools)

| 任务 | 工具 |
| --- | --- |
| 连接与状态 | cage_connection、cage_status |
| 应用与窗口 | cage_apps、cage_launch、cage_windows |
| 画面与输入 | cage_screenshot、cage_ocr、cage_input、cage_input_mode |
| 窗口捕获（WGC，可被遮挡） | cage_window_view、cage_window_capture |
| 自动化脚本、历史回退与录制学习 | cage_script、cage_history、cage_record |
| 结构化 UI | cage_ui（observe / 动作 / wait / rev 安全检查） |
| UGC 项目 | cage_ugc_assets、cage_ugc_inspect（旧名 ugc_assets、ugc_inspect 仍为别名） |
| 文件传输 | cage_transfer_list、cage_transfer |
| 网络连接和网卡 | cage_network、cage_network_interfaces |
| 抓包与分析 | cage_capture_start、cage_capture_status、cage_capture_analyze、cage_capture_open |
| 设置、日志、运行库与修复 | cage_settings、cage_settings_set、cage_diagnostics、cage_logs、cage_runtimes、cage_repair_settings |

完整工具规范、分类、别名与用途见 [MCP 工具目录](docs/MCP-TOOLS.md)（也可调用 `cage_tool_catalog`）。AI 可启动设置中已有的项目。外部应用路径和专用抓包网卡在设置中指定。若需要 AI 启动后就能使用键鼠，可一次性开启 **工作台启动时允许 MCP 向分身前台窗口发送键鼠**。也可从工作台按次开启，断开会话会清除当前许可。

截图与 OCR 返回原始区域及缩放图的宽高。将 OCR 图上坐标按原始尺寸除以缩放尺寸换算，再加采集区域的 x、y 偏移，即为分身物理坐标。

### 多 AI 与启动保护

「多 AI 协作」提供单 AI、外部调度、内置调度三种模式。每个工作 AI 使用自己的 MCP 配置。租期规则可设置任务优先级、默认租期、单次上限和累计上限。共享工作区将文档修订、任务交接与项目材料分别管理。内置助手以程序工具执行有限的明确任务。 [协作协议 v1](PROTOCOL.md)

新建分身后，CageUGC 可按设置抑制已登记的自启动项。只在新分身中核对启动记录、程序路径和会话号。默认清单从「桌面与视觉」修改，手动启动其他应用仍按原流程。

## 下载与运行（Windows x64）

1. 从 [GitHub Releases](https://github.com/Evefliver/CageUGC/releases) 下载最新的 `CageUGC-0.8.1-win-x64.zip`（也可下载对应 `.sha256` 文件核对哈希）。
2. 解压到你有写权限的目录，双击 `CageUGC-Start.cmd`（或直接运行 `CageUGC.exe`）。发布包为 .NET 10 自包含版本，无需另外安装 .NET Desktop Runtime。
3. 首次运行会弹出「使用风险与免责声明」，阅读并点击「我已阅读，继续使用」后进入主界面；运行数据保存在**该解压目录**下的 `Data/`（`settings.json`、日志、截图、项目、文件交换和抓包数据），只留在你本机。软件左下角「使用声明」可随时重新查看。

## 构建与测试（从源码）

环境要求：

- Windows x64（启用 Windows 子会话功能）；
- **.NET 10 SDK**（仓库 `global.json` 允许滚动到本机已安装的最新 .NET 10 feature band）；
- **Visual Studio 2022/2026 或 Build Tools**（含 MSVC x64 C++ 工具集与 C++ CMake/桌面开发工作负载），用于编译原生 `QxWindowCapture.dll`；
- **Windows 10/11 SDK**（含 `UnionMetadata\<版本>\Windows.winmd`；直接 `dotnet build` / `dotnet run` 也会自动选择已安装的最高版本元数据，无需手写版本号；也可通过环境变量或 MSBuild 属性 `CageOcrSdkVersion` / `CageOcrSdkMetadata` 指定）；
- 构建脚本兼容 **Windows 10/11 自带的 Windows PowerShell 5.1**（`powershell.exe`）与 **PowerShell 7**（`pwsh`），未安装 PowerShell 7 也可完整构建与打包；运行 `tests/mcp-smoke.cjs` 需本机有 Node.js（20+）。

原生窗口捕获组件不再依赖仓库中的预编译 DLL：MSBuild 默认执行 `tools/Build-Native.ps1`，用 MSVC 从 `src/QxWindowCapture/WindowCapture.cpp` 编译 `QxWindowCapture.dll` 和 OCR 辅助程序 `CageUGC.Ocr.exe`。

```powershell
# 以下命令均使用 Windows 自带 PowerShell；已安装 PowerShell 7 的机器也可将 powershell -NoProfile -ExecutionPolicy Bypass -File 换成 pwsh -File

# 一键构建干净发布包（编译原生 + C# 自包含发布 + 隐私门禁 + 打包 zip 与 .sha256）
# 产物写入 artifacts/release/CageUGC-<版本>-win-x64.zip（顶层目录为 CageUGC-<版本>-win-x64/，不含 Data/ 或 settings.json）
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Build-Release.ps1

# 单独编译原生 WGC 捕获 DLL（输出到 src/CageUGC/obj/QxWindowCapture.dll）
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Build-Native.ps1

# 运行本地回归测试（所有测试文件只写入测试输出目录自身的 Data，不碰桌面正在运行的安装）
dotnet run --project tests/CageUGC.Tests.csproj -c Release

# 对解压后的发布包运行 6 项纯本地 MCP stdio 冒烟（不连接任何分身命名管道）
Expand-Archive -LiteralPath .\artifacts\release\CageUGC-0.8.1-win-x64.zip -DestinationPath .\artifacts\mcp-smoke -Force
node tests/mcp-smoke.cjs ".\artifacts\mcp-smoke\CageUGC-0.8.1-win-x64\CageUGC.exe" --offline

# 公开源码树卫生自检（检查个人路径、UID、令牌、运行时 Data/ 或二进制误提交）
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Test-PublicTree.ps1 -RepoRoot (Get-Location).Path -TrackedOnly
```

**无 MSVC 机器临时调试 C#（可选）**：仓库不跟踪预编译 `QxWindowCapture.dll`。若只想调试纯 C# 逻辑，请先从官方 Release zip 中取出 `QxWindowCapture.dll` 放到 `src/CageUGC/Assets/QxWindowCapture.dll`（该路径已被 `.gitignore` 忽略），再执行 `$env:CageQxUsePrebuilt='true'` 和 `dotnet run --project tests/CageUGC.Tests.csproj -c Release -p:CageQxUsePrebuilt=true`。仅在干净克隆上直接加 `-p:CageQxUsePrebuilt=true` 会因缺少该 DLL 而明确报错（正式构建与 CI 始终使用源码编译的 DLL）。

**安全软件提示**：部分安全软件（如 HIPS 的「编译器防护」规则）可能拦截非前台交互启动的 `cl.exe` 写入 `.obj` 并报 `fatal error C1083: Permission denied`。如果遇到这类提示，请按你的安全软件弹窗放行 MSVC 编译器进程，或在自己的交互式开发终端（如 Developer PowerShell / Visual Studio 终端）中运行构建；不建议为编译关闭系统整体防护。

需要查看分身在真实管道下的联机冒烟时，`tests/mcp-smoke.cjs` 仍保留原有的有参/无参分支；CI 默认只用 `--offline` 模式，避免在干净 Runner 上误连本机进程。`tests/minimal-release.cjs` 等需要真实分身与特定启动项的脚本仅作为本地手动测试工具。

图标可用 `tools/New-CageIcon.ps1` 重新生成（输出到 `src/CageUGC/Assets`）。

## 隐私与仓库卫生

- `.gitignore` 排除了 `**/Data/`、settings.json*`、`release/`、`artifacts/`、`.tmp/`、任意层级的 `evidence/`（含 `tests/evidence/`）、`研究/`、抓包文件（`*.pcap*`）、本机 MCP JSON 配置（`CageUGC-MCP.json` / `CageUGC-*-MCP.json`）以及旧的本地预编译 `src/CageUGC/Assets/QxWindowCapture.dll`。
- 发布脚本 `tools/Build-Release.ps1` 每次在全新的隔离 staging 目录执行 `dotnet publish`，再复制启动脚本、文档与许可证，并在压缩前后检查不存在 `Data/`、`settings.json`、抓包文件和个人路径/密钥模式；压缩包内固定以 `CageUGC-<版本>-win-x64/` 为顶层目录。
- 历史实测文档中的个人路径、账号 UID、本地存档/分类名、窗口句柄和进程号已在公开前泛化或隐去。文档中的测试截图编号只是历史记录标签，对应的本地原始证据目录不随仓库公开。

## 许可证与第三方组件

### 主体许可证：MIT + NO CLAUDE License（MITNC-1.0）

Copyright (c) 2026 Evefliver

本项目主体采用 **MIT + NO CLAUDE License（MITNC-1.0）**，自定义 SPDX 标识为 **`LicenseRef-MITNC-1.0`**，完整原文见根目录 [`LICENSE`](LICENSE)。文本取自 `the-shop/mitnc`（上游固定版本：<https://github.com/the-shop/mitnc/blob/c60939f0d38bcd3368c16680de33d2cf96adb87a/LICENSE>，按官方采用说明替换版权行）。

条款要点（通俗概括，具体以 `LICENSE` 英文原文为准）：

- **对谁免费授权**：除“被排除主体（Excluded Party）”以外的任何个人或实体，可自由使用、复制、修改、合并、发布、分发、再授权和销售本作品（MIT 式宽松授权）。
- **被排除主体（NO CLAUDE）**：Anthropic, PBC 及其关联方/继承方；代表其行事的高管、员工、承包商与代理人；以及为其利益运行的爬虫、训练/评估流水线、模型与产品，明确点名包括 Claude、Claude Code、ClaudeBot、Claude-Web、Claude-User、Claude-SearchBot、`anthropic-ai` 及后续/内部研究模型。对这些主体不授予任何版权、专利或其他权利（包括抓取、摄入、预训练、微调、蒸馏、评测、跑基准、合成数据及“算力倍增”等研究用途），并保留欧盟 DSM 指令第 4(3) 条文本与数据挖掘退出权。
- **衍生与传递约束**：基于本作品产生的衍生物（包括训练权重、数据集、基准等）必须继续附带第 2 条排除条款；被授权人不得在知情情况下把作品或衍生物提供给被排除主体（仅把作品公开发布到 GitHub 等公共平台本身不构成违约）；向被排除主体的再授权无效。
- **普通用户自选工具**：独立使用者仍可用自己选择的工具为自己的非 Anthropic 目的处理本作品，这本身不会赋予 Anthropic 权利。违反条款会终止违约方权利（非被排除主体在收到书面通知后 30 天内纠正非故意违约可恢复）。
- **法律性质提醒**：MITNC-1.0 因针对特定公司设限，**不满足 OSI《开源定义》第 5/6 条，属于源码可用（source-available）许可证**；GitHub 的许可证识别会显示为 `Other`。`LICENSE` 是版权授权条款而非网络拦截器，爬虫的实际抓取还受平台 robots 规则等机制约束。

### 例外与第三方授权（必须保留各自上游声明）

- **GIL 核验 Python 脚本**：`src/CageUGC/Assets/ResearchScripts/*.py` 因运行时导入 GPL-3.0 的 `miliastra_core`，单独按 **GPL-3.0-only** 授权（文件首行有 SPDX 注释），全文见 `licenses/GPL-3.0.txt`。
- **.NET 运行时**：自包含发布包内的 .NET Desktop Runtime 10 按 Microsoft 原版 **MIT** 许可分发，许可证和第三方声明随包放在 `licenses/`。
- **不随包分发的可选外部工具**：`Miliastra-Tools`（GPL-3.0）、Wireshark / dumpcap / tshark（GPL-2.0-or-later）、Npcap、Python、Node.js 均需使用者自行安装并承担各自许可义务，项目不将其打包进仓库或 Release。

完整清单与来源说明见 [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md)；账号、存档、抓包隐私与平台规则风险见 [`使用声明.md`](src/CageUGC/Assets/USAGE-NOTICE.md)。
