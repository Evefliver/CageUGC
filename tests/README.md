# CageUGC 测试说明

仓库把测试分为**可离线运行的安全回归**与**需要真实分身环境的本地手动测试**。公开 CI（`.github/workflows/ci.yml`）只运行第一类，绝不会在你或云端的分身里启动游戏或发送键鼠输入。

## 1. 离线安全测试（CI 与发布流水线默认执行）

### 本地 C# 回归测试

```powershell
dotnet run --project tests/CageUGC.Tests.csproj -c Release
```

覆盖视口比例/尺寸、主题持久化、节流/坐标映射、OCR 目标合并、锚点阈值、脚本录制/回放、多 AI 租约、共享工作区、PCAP/PCAPNG 解析、设置原子写入与损坏恢复、路径穿越拦截、运行库检测、CPU 采样，以及本机 Windows OCR（`en-US`）测试图识别。所有测试产物只写入测试输出目录下的 `Data/`，不读写桌面安装的 `Data/`。

在没有活动分身的 Windows 桌面上可另用 `dotnet run --project tests/CageUGC.Tests.csproj -c Release -- --focus-preview` 验证专注预览的原生置顶状态、自动最小化和手动还原。使用屏幕外测试窗口，仅操作测试输出目录的设置。

### 离线 MCP 测试（11 项）

```powershell
# 参数 1：CageUGC.exe 路径；参数 2：固定 --offline
node tests/mcp-smoke.cjs ".\release\CageUGC-1.2.1-win-x64\CageUGC.exe" --offline
```

手工验收多 AI 页面可在独立测试输出目录运行 `CageUGC.Tests.exe --code-preview <空的截图目录>`。先将 `CAGE_T3_ARCHIVE` 指向已校验的 T3 Code 0.1.18 官方归档，确保没有活动分身和既有测试团队。可用 `CAGE_TEST_PROVIDER` 和 `CAGE_TEST_MODEL` 指定已接入的另一实例与模型。该测试创建本机测试会话，切换配置后恢复，不发送模型消息。截图可能含本机状态，不要公开。

只验证 stdio 握手、`tools/list` 工具数量与关键 schema（含窗口捕获与 `cage_ui`）、本地 `cage_tool_catalog` 与 `cage_workflow_list`、未知工具 `-32602` 校验以及进程存活。**不打开任何命名管道**（内部以非分身会话号启动并跳过 `SessionPipe` 转发）。

### 游戏启动路径

离线回归用临时文件检查旧启动器、不同游戏版本和快捷方式。用模拟时钟验证窗口稳定、启动超时、进程退出和跨会话保护。在独立的全新测试输出目录运行 `CageUGC.Tests.exe --game-launch-ui <新目录>`，可检查路径提示、选择和保存。该测试只渲染控件，不连接分身，也不启动原神。

### 升级公告

在没有活动分身的独立测试目录运行 `CageUGC.Tests.exe --announcement-check <新目录>`。测试程序要求安装目录里还没有 `Data`。测试覆盖旧版升级、最小化启动、同一版本只提示一次，以及手动重看公告。输出目录里会生成检查记录和公告截图。

回放本机存档列表时，可以用环境变量 `CAGE_ARCHIVE_FIXTURES` 指定第 1、2 和 5 张卡片的预期标题。用竖线分隔。未指定时只检查卡片数量和页面识别。

## 2. 公开树隐私与许可证卫生检查

```powershell
# 检查已 git 暂存/跟踪的公开文件（GitHub Actions 与本地提交前推荐）
pwsh -File tools/Test-PublicTree.ps1 -RepoRoot (Get-Location).Path -TrackedOnly
```

检查项包括本机用户名/机器名/历史账号标识、Windows 绝对盘符路径、显式 `UID + 数字`、API Token / 私钥、内网 IP，以及 `Data/`、`settings.json`、抓包文件、`evidence/`、预编译 `.exe/.dll/.zip` 是否误入源码树。它不会读取 `*.png` / `*.jpg` 等二进制图像内容，因此图像资产需在提交前由维护者人工确认无个人信息。

## 3. 本地实机手动脚本（不在 CI 运行）

### 连续操作对照

在空闲机器上用独立的 CageUGC 1.2.1 测试副本、全新的 Data 和单 AI 工作台。需要测试副本已授权输入、英文 OCR 可用，且没有现有团队配置或暂停标记。请在测试工作台登记 CageUGC.Tests.exe 并传入 --control-fixture，启动后保持该一次性窗口在分身前台。该窗口在自己的测试目录写入 fixture-进程号.txt。

运行 node tests/control-live.cjs <测试副本的 CageUGC.exe> <测试窗口程序所在目录> <分身会话号> <测试窗口进程号>。脚本先核对会话、PID、窗口标题、前台和输入许可。会创建测试锚点、临时测试租约、切换分身输入许可、主动断开测试客户端并模拟暂停。只在独立测试目录运行。输出 JSON 包含三种调用方式各 9 组的耗时和图像长度。可追加 capture、speed、cancel 或 live 选取对应部分。live 单独验证按键尚未释放时能否读到两张不同的图、拒绝重复启动及错误标识、停止后能否收到松键事件。测试后向测试窗口发送 F12 退出。

### 其他联机测试

以下脚本会连接正在运行的 CageUGC 工作台命名管道，部分会修改工作台 `settings.json`、`team.json` 或**启动游戏/分身**。请在隔离的测试安装目录和测试存档中运行，**不要**把输出写进会提交到 Git 的目录：

| 脚本 | 用法 | 作用与注意事项 |
| --- | --- | --- |
| `tests/mcp-smoke.cjs <exe>` | 不带第 2 参数或传控制器会话号 | 不带参数时走 `--auto` 并连接当前主控查看器命名管道做联机 MCP 检查；传会话号时验证控制台会话拒绝输入。仅在本机已有对应在线工作台时运行。 |
| `tests/computer-use-bench.cjs <exe> [out.json]` | 需已连接的活动分身并开启 `inputAllowed` | 运行 UIA `cage_ui` 与截图/OCR 基准，会启动记事本、开关 CageUGC 任务管理器并清理。 |
| `tests/minimal-release.cjs <exe> [out.json]` | 需干净分身测试环境 | 验证分身启动、团队/共享工具 schema 与特定自启动项保护行为。 |
| `tests/live-collaboration.cjs <exe> [out.json]` | 多 AI 联机实机协作 | 连接在线工作台验证多 AI 租约和共享区；运行期间临时调整 `team.json`（脚本会尝试恢复原文件）。 |
| `tests/live-migration.cjs <exe> <session> [out.json]` | 需指定在线分身会话号 | **会调用 `cage_launch {app:"game"}` 尝试启动游戏**并测试文件交换，仅限专门测试机和测试账号。 |
| `dotnet run --project tests/CageUGC.Tests.csproj -c Release -- --viewer <参数>` | 本地查看器冒烟（手动） | 调用 `ViewerSmoke.Run`，属于需要本机桌面环境的特殊入口，参数语义以 `tests/ViewerSmoke.cs` 源码为准。 |

任何生成的 JSON 摘要、截图或日志如果要保留，请放在已被 `.gitignore` 忽略的 `evidence/`（任意层级）或系统临时目录中，**不要提交到公开仓库**。
