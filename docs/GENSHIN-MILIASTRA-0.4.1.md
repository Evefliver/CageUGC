# 原神 7.3 · 千星奇域：启动修复与关卡编辑实测（0.4.1）

> 说明：本文保留 0.4.1 历史验证过程，已隐去账号 UID、本机安装路径、本地分类/存档名、窗口句柄与进程号；原始截图与日志不随公开仓库分发。

- 日期：2026-12-23
- 环境：Windows 11 x64，1600×900 子会话，原神 7.3.0（账号信息已隐去）
- 产物：CageUGC 0.4.1 的 `cage_launch {app:"game"}` / 官方启动器路径修复；原始实测证据留存于本地，未随公开仓库分发。
- 目标：自行启动原神，从派蒙菜单 → 千星奇域 → 我的奇域 → 进入关卡编辑，同时修复“分身会话工作台的原神无法启动”。

## 1. 故障与根因

0.4.0 在全新子会话中调用 `cage_launch {app:"game"}`：

    CG206 · An error occurred trying to start process '<原神安装目录>\games\Genshin Impact Game\YuanShen.exe' ... 不支持该请求。（Win32 50）

逐项验证：

| 路径 | 结果 |
| --- | --- |
| `YuanShen.exe` 的文件清单 | requireAdministrator（PE 内嵌） |
| 从 worker 直接 CreateProcess（UseShellExecute=false） | Win32 740：The requested operation requires elevation |
| 从 console 用 Task Scheduler `RunLevel=0` 运行 YuanShen | LastTaskResult 0x800702E4 = HRESULT_FROM_WIN32(740) |
| 子会话内 Start-Process -Verb RunAs | “The request is not supported.”，没有出现 consent.exe |
| 以 RunLevel=HighestAvailable 注册任务 | Access denied（当前是 UAC 过滤的 medium token） |
| `launcher.exe`（asInvoker）→ `1.20.1.392\HYP.exe`（requireAdministrator） | 弹出 HYP 错误窗：「[2-1]:不支持该请求。」 |

结论：**Windows 子会话不能显示 UAC 同意窗口**。原神的游戏主程序和官方 HoYoPlay 的 HYP 都带 requireAdministrator；普通 ShellExecute 在子会话失败（Win32 50），直接 CreateProcess 是 740。官方启动器外层虽是 asInvoker，但内层 HYP 仍需要提权，于是统一变成“不支持该请求”。

## 2. 修复：RUNASINVOKER 兼容层启动原神

Windows 的标准应用兼容层 `__COMPAT_LAYER=RunAsInvoker` 会让进程忽略 requireAdministrator 清单，以当前用户（不升权）启动。它只影响本次启动原神的进程，不是修改系统 UAC 设置，也不修改原神文件。

Workspace.cs：

- `Run(..., bool runAsInvoker = false)`：当 runAsInvoker=true，设置 `UseShellExecute=false` 且 `start.Environment["__COMPAT_LAYER"]="RunAsInvoker"`。
- LaunchGame 的原生游戏 exe 路径：`Run(path, [screen 参数], shell:false, runAsInvoker:true)`。
- LaunchGame 的官方启动器路径：同样走 runAsInvoker；若文件名是 launcher.exe，追加 `--game=hk4e_cn`。
- CG200 日志会写「启动请求已提交：YuanShen.exe（RUNASINVOKER 兼容层）」。

为什么可以：2026-12-23 实测原神 7.3.0 在 RUNASINVOKER 下完整启动到标题、登录世界、千星奇域和 3D 场景编辑器，没有缺失功能或报错；游戏未触发需要 UAC 的步骤。

## 3. 修复后验证（0.4.1，子会话）

1. 新会话、空的自定义 game 设置（走安装记录自动发现）：`cage_launch {app:"game"}` → `{pid:<PID>, session:<分身会话号>, requested:true}`，调用耗时 58 ms。
2. 约 4 秒后 `cage_windows` 出现 `<句柄> YuanShen 原神`，foreground=true，bounds 152,70,1296,759。
3. 启动过程：白屏（genshin-23）→ 准备加载数据（24）→ 标题画面「点击进入」（25）→ 点击 → 载入后恢复上次编辑器状态（27）。
4. 最终状态：1600×900 全屏中，`<句柄> 原神` 窗口为 foreground，显示千星奇域 3D 场景编辑器；另有 `BeyondEditor 千星沙箱` 与 `资源管理器` 辅助窗口（进程路径为 YuanShen_Data\..\BeyondAssets\BeyondAssistEditor\BeyondEditor.exe -autoConnect -sourceapp genshin -sourcepid <PID>）。

官方启动器路径的独立验证：使用同一兼容层执行 `launcher.exe --game=hk4e_cn`，成功打开 1296×728 的「米哈游启动器」原神 7.3 页面（genshin-28），不再出现 [2-1]；在测试结束后点 X 关闭该窗口，然后 `cage_window_switch {window:"<句柄>"}` 返回 switched=true，切回原神 3D 场景编辑器。

**最终发布构建复跑（0.4.1+20261223.4，子会话）**：
- `cage_status.version` 为 0.4.1+20261223.4、inputAllowed=true。
- `cage_launch {app:"game"}` 返回 `{pid:<PID>, session:<分身会话号>, requested:true}`，耗时 56 ms；4 秒出现 `<句柄> YuanShen 原神`（foreground=true）。
- 等待标题加载完成并点击「点击进入」后约 15 秒，原神窗口回到上次保存的千星奇域 3D 场景编辑器（genshin-35）；随后 BeyondEditor 的千星沙箱/资源管理器辅助窗口出现；`cage_window_switch {window:"<句柄>"}` 返回 switched=true，前台回到场景编辑器并保存了最终截图 genshin-37。
- 该子会话的 CG200 日志含「启动请求已提交：YuanShen.exe（RUNASINVOKER 兼容层）」（对应日志本地留存）。
- 复跑后窗口状态：<句柄> 原神（前景，场景编辑器）、<句柄> BeyondEditor 千星沙箱、<句柄> BeyondEditor 资源管理器；会话保留在现场，未关闭。

## 4. 从派蒙菜单到关卡编辑的实测路线（子会话，修复前已通过兼容层启动）

这些截图来自同一流程；0.4.1 修复后重启游戏时，原神保留了上次编辑器状态，因此登录后直接回到编辑器（genshin-27 / 32）。

1. 标题画面点击「点击进入」→ 世界加载完成（genshin-06）。
2. 按 Esc 打开派蒙菜单（genshin-07）。
3. **「我的奇域」不在初始可见的派蒙菜单里**：需要把左侧菜单滚动到底部，出现「▾ 千星奇域」折叠栏；展开后再滚到下方，才显示四个入口：颂愿、纪游、奇域收藏、**我的奇域**（genshin-19）。
4. 点击「我的奇域」→ 本地存档页面（genshin-20）：左侧为本地存档分类页签（具体分类名称从略），顶部「本地存档 / 已上传」，右上「Lv.4」。列表中的既有存档卡片右上角标有「上次打开」（存档名从略），卡片上有「编辑」。
5. 点击该卡「编辑」→ 星空加载（21）→ 千星沙箱场景编辑器加载（22）→ BeyondEditor 辅助编辑器窗口出现（29/30）。
6. 编辑器主界面特征：顶部「背景音乐管理 / 语音和文字聊天管理 / 多语言文本管理 / 计时器管理 / UI界面控件组管理 / 预设点管理 / 场景生成模板管理 / 技能资源管理 / 技能变量管理」；左侧自定义物件树（物件、杂物、掉落物），中央是带预设点标记的 3D 场景（树木、绿色草地、标记点），底部为账号 UID 显示区域（数字已隐去）。
7. 通过 `cage_window_switch {window:"<句柄>"}` 将原神场景窗口切回前台（switched=true），截图 32 仍为关卡编辑器场景。

## 5. 给自动化的提示

- 不要直接用「原神.exe」做 ShellExecute；0.4.1 的 cage_launch 会处理。若写外部脚本，记住 `UseShellExecute=false` + `__COMPAT_LAYER=RunAsInvoker`，而不是等 UAC。
- `cage_screenshot {window:"<原神窗口>"}` 返回的 x/y 是窗口左上角（本次为 152,70）；点击坐标要用截图内坐标 + 窗口 x/y，且窗口必须为前台。
- 千星奇域的整体 UI 是游戏自绘，cage_ui 的 UIA 对游戏内容帮助有限；用 screenshot 看图判断。Windows OCR 对这种发光衬线/小字的中文识别很噪（会把「点击进入」读成乱码），除按钮固定文案外应以截图为准。
- 进入编辑器后不止一个顶层窗口：原神（场景）、BeyondEditor 千星沙箱（节点图资源管理器等）、资源管理器（侧栏）。前台窗口不一定一直是原神；cage_windows 可看到它们。`cage_window_switch` 可把原神窗口切回前台。
- 派蒙菜单需要先滚动再展开千星奇域分区，不能只按首屏找「我的奇域」。
- `cage_ocr` 与截图共用 850 ms 冷却（CG301）。本次导航以截图 + 目视为主，每次操作后至少等待动画/加载，再截下一张。

## 6. 未改变 / 限制

- 没有修改系统 UAC 设置、注册表安全策略、原神安装文件或存档；没有把游戏提权运行。
- 兼容层方式依赖游戏当前版本接受非提升令牌；若未来版本强制管理员/驱动，需要重新评估。0.4.1 只针对本机原神 7.3.0 实测。
- 未对官方启动器的「开始游戏」按钮做再次点击测试（仅验证启动器 UI 可打开，随后用 X 关闭）；直接游戏 exe 路径已端到端验证。
- 没有改动千星奇域存档内容；只进入了一张既有存档的编辑器。
