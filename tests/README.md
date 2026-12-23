# CageUGC 测试说明

仓库把测试分为**可离线运行的安全回归**与**需要真实分身环境的本地手动测试**。公开 CI（`.github/workflows/ci.yml`）只运行第一类，绝不会在你或云端的分身里启动游戏或发送键鼠输入。

## 1. 离线安全测试（CI 与发布流水线默认执行）

### 本地 C# 回归测试（72 项基础检查；装有 `en-US` OCR 语言包时为 73 项）

```powershell
dotnet run --project tests/CageUGC.Tests.csproj -c Release
```

覆盖视口比例/尺寸、主题持久化、节流/坐标映射、OCR 目标合并、锚点阈值、脚本录制/回放、多 AI 租约、共享工作区、PCAP/PCAPNG 解析、设置原子写入与损坏恢复、路径穿越拦截、运行库检测、CPU 采样、使用声明文本加载，以及本机 Windows OCR（`en-US`）测试图识别。所有测试产物只写入测试输出目录下的 `Data/`，不读写桌面安装的 `Data/`。

- 末尾会输出一段 JSON 摘要（`count` 为通过项数，`ocrExit` 为 `CageUGC.Ocr.exe` 退出码）。
- 若本机没有安装 Windows `en-US` OCR 语言包，`ocrExit` 会非 0（`ocrProblem` 中给出原因），此时非 OCR 的 72 项全部通过且进程退出码仍为 0；本机 `zh-Hans-CN` 等已安装语言 OCR 仍可正常使用。CI 在 Runner 上安装 `en-US` OCR 能力并强制要求 `ocrExit=0` 且 73 项全过。

### 离线 MCP stdio 冒烟（6 项纯本地检查）

`tools/Build-Release.ps1` 实际产物是 `artifacts/release/CageUGC-<版本>-win-x64.zip`（临时 staging 目录在打包后已删除）。先解压再运行 `mcp-smoke.cjs`（也可直接指向本地 `dotnet publish` 输出目录中的 `CageUGC.exe`）：

```powershell
# 以当前仓库版本 0.8.1 为例：先解压发布 zip，再传入解压后的 CageUGC.exe 路径
Expand-Archive -LiteralPath .\artifacts\release\CageUGC-0.8.1-win-x64.zip -DestinationPath .\artifacts\mcp-smoke -Force
node tests/mcp-smoke.cjs ".\artifacts\mcp-smoke\CageUGC-0.8.1-win-x64\CageUGC.exe" --offline
```

只验证 stdio 握手、`tools/list` 工具数量与关键 schema（含窗口捕获与 `cage_ui`）、本地 `cage_tool_catalog` 与 `cage_workflow_list`、未知工具 `-32602` 校验以及进程存活。**不打开任何命名管道**（内部以非分身会话号启动并跳过 `SessionPipe` 转发）。

## 2. 公开树隐私与许可证卫生检查

```powershell
# 检查已 git 暂存/跟踪的公开文件（Windows 自带 PowerShell 5.1 与 PowerShell 7 均可运行）
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Test-PublicTree.ps1 -RepoRoot (Get-Location).Path -TrackedOnly
```

检查项包括本机用户名/机器名/历史账号标识、Windows 绝对盘符路径、显式 `UID + 数字`、API Token / 私钥、内网 IP，以及 `Data/`、`settings.json`、抓包文件、`evidence/`、预编译 `.exe/.dll/.zip` 是否误入源码树。它不会读取 `*.png` / `*.jpg` 等二进制图像内容，因此图像资产需在提交前由维护者人工确认无个人信息。

## 3. 本地实机手动脚本（不在 CI 运行）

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
