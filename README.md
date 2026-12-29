# CageUGC

[![CI](https://github.com/Evefliver/CageUGC/actions/workflows/ci.yml/badge.svg)](https://github.com/Evefliver/CageUGC/actions/workflows/ci.yml)
[![License: MITNC-1.0](https://img.shields.io/badge/License-MITNC--1.0-red.svg)](LICENSE)

CageUGC 是 Windows x64 上的分身桌面工作台。你可以把应用放在分身里运行，在主桌面查看画面、接管键鼠或暂停 AI。工作台也提供《原神》千星奇域的编辑和试玩工具。

[下载 Windows x64 版](https://github.com/Evefliver/CageUGC/releases/latest) · [使用说明](docs/DESKTOP-1.2.1.md) · [MCP 工具目录](docs/MCP-TOOLS.md) · [版本记录](https://github.com/Evefliver/CageUGC/releases)

## 安装与更新

保存工作后，退出分身并断开使用本安装目录的 MCP 客户端。在 1.2.0 中，打开“设置 → 关于软件”检查更新。在 1.1.0 中，点左栏的“软件更新”。确认后，程序会下载更新包、校验文件并重启。原目录下的 `Data` 会保留。

升级后首次打开主窗口时，CageUGC 会弹出本版公告。以后点标题栏的“公告”可重看。检查更新和使用说明都在“设置 → 关于软件”。

首次安装时，请下载发布页的 `CageUGC-1.2.1-win-x64.zip`。把完整目录解压到你有写入权限的位置，运行 `CageUGC.exe`。安装包已包含 .NET 10 运行时。GitHub 自动生成的源码压缩包需要自行编译。

## 连接分身

1. 确认 Windows 支持并已启用[子会话](https://learn.microsoft.com/zh-cn/windows/win32/termserv/child-sessions)。打开“工作台 → 分身桌面”，点“连接本机分身”。已有分身可选“迁入已有分身”。
2. 在分身里打开工作台。如果自动启动失败，请在分身中运行 `CageUGC-Workspace.cmd`。
3. 需要 AI 操作时，点“复制 MCP 配置”。将配置粘贴到本机支持模型上下文协议（MCP）的客户端。在分身工作台按需开启键鼠和声音权限。

“断开画面”会保留分身及其中的应用。**“注销分身”会结束其中的应用，请先保存工作。** 你可以打开专注预览，让主窗口保持置顶。要接手时，先点“暂停 AI”，再打开“手动控制”。

## 1.2.1 原神启动修复

桌面上的“原神”有时指向启动器。新版会检查快捷方式和旧路径，启动前提醒你核对。想长期改用建议路径，在“设置 → 应用与项目”点“使用检测到的主程序”，再保存设置。

启动后，工作台和 MCP 会检查游戏窗口。活动日志中的 CG200 表示已提交请求，CG211 表示已确认当前分身中的游戏窗口。详见[启动说明](docs/DESKTOP-1.2.1.md#启动原神)。

## 1.2.0 有哪些变化

| 场景 | 用法 |
| --- | --- |
| 边看边操作 | 移动或长按时，AI 可以查看新画面、换键或转向。也能设置停止条件，例如看到提示就松开按键。 |
| 千星奇域 | 按名称翻页查找存档。看不清小字时，可以截取局部画面，再放大识别。 |
| 测试中心 | 执行前检查步骤。中断后核对现场，再从断点继续。可以比较同一用例的两次记录。 |
| 2D 模拟器 | 在工作台切换分身桌面、模拟器和文件传输。“跟随分身”能看到未保存的修改。“预览存档”只读取已保存的内容。 |
| 多 AI 协作 | 在任务看板里分配工作，记录进度和交接备注。会话、看板、共享工作区和调度设置都在同一页。 |
| 软件更新 | 主程序和模拟器分别显示进度。模拟器先在独立目录安装，检查通过后，下次打开时才切换版本。 |

## 让 AI 帮你设置

在“多 AI 协作”或“扩展”页点“让 AI 帮我配置”。你可以修改示例，再把它发给已连接 CageUGC 的 AI。

> 帮我安排两个工作成员，一个编辑千星关卡，一个负责试玩。先检查已有配置，保留原来的分工。需要登录或授权时告诉我。

完整模式有 78 个 MCP 工具。精简模式 `core` 有 26 个，千星模式 `qx` 有 45 个。客户端可以用 `cage_tool_catalog` 查询参数和示例。

| 任务 | 工具与说明 |
| --- | --- |
| 实时观察、换键和停止 | `cage_live`，参见[连续操控](docs/CONTROL-1.2.0.md) |
| 执行短动作、检查窗口 | `cage_operate`、`cage_ui` 和 `cage_window_view` |
| 千星编辑、试玩和测试 | `cage_qx`、`cage_simulator` 和 `cage_checkpoint` |
| 配置协作、分配任务 | `cage_team_setup`、`cage_team` 和 `cage_shared`，参见[协作协议](PROTOCOL.md) |
| 接入服务和排查问题 | `cage_ai_sessions`、`cage_extension_setup` 和 `cage_doctor`，参见[接入说明](docs/API-1.2.0.md) |

任务分工和桌面控制权分开管理。同一时刻只有一位成员可以持有分身控制权。切换会话或关联成员不会自动授予键鼠权限。

## 实验性功能

以下功能只在部分环境或样本上验证过。请先用测试项目或存档副本试用。

- **语音指令**。在“多 AI 协作 → AI 会话 → 本机指令”中点击语音输入。程序用 Windows 简体中文语音识别填写预设指令。核对后点“执行任务”，程序才会操作分身。
- **扩展**。本机应用程序接口（API）可以向其他程序开放指定功能。CageUGC 也可以接入外部 MCP 或 HTTP 工具。只连接你信任的程序，按需授权。
- **AI 会话自动配置**。AI 可以准备草稿、关联成员和切换模型。不同供应商的登录方式和模型支持范围有差异。发送任务可能消耗模型额度。
- **节点图自动连线和图元拼图**。连线后请核对端口。拼图生成的布局和文字还需在目标工程里检查。
- **2D 模拟器跨版本更新**。已验证同版本重装和回退。上游更新后，如果接口发生变化，请先保留工程副本，再检查编辑和试玩结果。

## 数据与权限

设置、项目、日志和授权记录保存在程序目录下的 `Data` 中。迁移或更新前，请备份重要项目。不要把整个运行目录、带凭据的 MCP 配置或抓包文件公开上传。

分身里的应用仍在本机运行。请先阅读[使用声明](src/CageUGC/Assets/USAGE-NOTICE.md)。操作游戏前请确认平台规则。抓包可能包含同一网卡上其他会话的流量。

主窗口与分身工作台共用设置。可以在“设置 → 外观”分别选择浅色或深色。分身工作台会在分身内管理输入法，并切回微软拼音。诊断、运行库、网络和活动日志集中在“诊断与维护”。

## 从源码构建

构建需要 .NET 10 SDK 和 Windows SDK。请再安装 Visual Studio 的 MSVC x64 C++ 工具和 Rust MSVC 工具链。打包需要 Git 和 PowerShell 7。离线 MCP 测试需要 Node.js。

```powershell
dotnet run --project tests/CageUGC.Tests.csproj -c Release
pwsh -File tools/Build-Release.ps1
```

脚本编译窗口捕获组件和语音、文字识别助手，校验 T3 Code 归档，再从固定提交构建图元工具。生成的 ZIP 和 SHA-256 校验文件位于 `artifacts/release`。再次构建同一版本时，请用 `-OutputRoot` 指定新目录。

更多资料见[测试说明](tests/README.md)、[键鼠与专注预览](docs/INPUT-1.1.0.md)、[分身音频](docs/AUDIO-0.8.1.md)和[历史版本说明](https://github.com/Evefliver/CageUGC/blob/v1.1.0/README.md)。

## 许可证与第三方组件

Copyright (c) 2026 Evefliver

项目主体采用 [MIT + NO CLAUDE（MITNC-1.0）](LICENSE)，属于源码可用许可。条款排除 Anthropic、Claude 和许可中列出的相关主体，具体范围以原文为准。

`src/CageUGC/Assets/ResearchScripts` 下的 6 个 Python 脚本单独采用 GPL-3.0-only。T3 Code、mw_splat、文字识别模型和运行时保留各自的许可。详见[第三方声明](THIRD-PARTY-NOTICES.md)。
