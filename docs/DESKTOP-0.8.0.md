# CageUGC 使用与操控

本文档随发布包分发，打包时复制为压缩包内的 `README.md`。当前对应版本为 `1.0.0`，仓库根目录的 `README.md` 提供更完整的构建、MCP 接入和许可证说明。

## 目录与首次启动

把发布包解压到当前用户有读写权限的目录，运行 `CageUGC.exe` 或 `CageUGC-Start.cmd`。程序会把 `Data/` 写在程序所在目录下，不要解压到需要管理员权限才能写入的系统目录。

首次启动会显示“使用风险与免责声明”窗口：

- 点击“我已阅读，继续使用”进入主界面，并在 `Data/usage-notice-v1.accepted` 写入确认标记。后续启动不再弹窗。
- 点击“退出”或直接关窗会退出程序，退出码为 `0`，不会写入同意标记。
- 主界面左下角的“使用声明”按钮可以随时重新打开全文。

## 分身连接与工作台

连接本机子会话前，系统需要已启用 Windows 本机 RDP 子会话功能。程序只检测开关状态，不会自行开启。未开启时连接报 `CG105`。管理员开启方法（在管理员 PowerShell 中运行一次）：

```powershell
Add-Type -Namespace Wts -Name Native -MemberDefinition '[DllImport("wtsapi32.dll")] public static extern bool WTSEnableChildSessions();'
[void][Wts.Native]::WTSEnableChildSessions()
```

同一台机器同一时间只能有一个已连接的本机子会话。主界面支持两种连接方式：

- “连接本机分身”连接系统当前子会话，并把分身工作台投递到该会话运行。
- “迁入已有分身”输入会话号后连接已存在的子会话（对应命令行 `--migrate <会话号>`）。

主桌面窗口标题为 `CageUGC · 分身画面`，工作台窗口标题为 `CageUGC 工作台 · 会话 N`。工作台必须在非控制台的分身会话里运行，否则报 `CG101`。

关闭主窗口时，如果当前窗口仍连接着分身，程序会询问是否注销分身；取消则只关闭画面，保留子会话运行。“注销分身”按钮需要连续点击两次确认。

## 键鼠、截图与 OCR

- 键鼠输入要求工作台已开启 MCP 键鼠许可，目标窗口处于前台，且当前输入桌面为 `Default`。未开启许可时拒绝发送；锁屏或 UAC 授权桌面下报 `CG104`。
- `cage_ui` 读取 UI Automation 控件树并返回快照 `rev`。控件动作前会核对快照是否仍然有效，失效返回 `CG321`。`click` 要求窗口在前台，后台窗口请用 `invoke`、`toggle` 或 `select`。
- `cage_window_capture` 用 Windows Graphics Capture 捕获指定窗口，窗口被遮挡也可以抓取。
- `cage_ocr` 使用 Windows 自带 OCR。设置里 OCR 语言留空时按系统用户配置语言识别，填 `zh-CN`、`en-US` 等标签时要求系统已安装对应语言包，失败报 `CG307`。
- 外观默认浅色主题，主桌面与分身可以分别设置浅色或深色，分身默认跟随主界面设置。配置文件为 `Data/settings.json`。

## 随包内容

发布包顶层目录为 `CageUGC-<版本>-win-x64/`，主要文件包括：

- `CageUGC.exe`、`CageUGC.dll` 等 .NET 10 自包含运行文件。
- `QxWindowCapture.dll`（WGC 窗口捕获原生库）和 `CageUGC.Ocr.exe`（Windows OCR 助手）。
- `CageUGC-Start.cmd`（一键启动入口）、`CageUGC-Workspace.cmd`（工作台入口）和 `使用声明.md`。
- `Workflows.json`（5 个 `miliastra.*` 工作流定义）、`Anchors/`（15 组锚点图片与配置）和 `Assets/` 内的辅助脚本资源。
- `licenses/`（.NET 运行时许可证与 GPL-3.0 文本）和 `THIRD-PARTY-NOTICES.md`。

压缩包内不包含 `Data/` 目录或 `settings.json`。首次运行后生成的 `Data/` 里有以下子目录：`Logs`、`Captures`、`Network`、`Projects`、`Exchange`、`Anchors`、`Workflows`、`Browser` 和 `Automation`。

## 测试与发布验收

当前版本的自动检查包括：

- 离线回归测试：基础为 72 项。测试机装有 `en-US` OCR 语言包时额外执行 1 项 OCR 检查，总计 73 项。未安装该语言包时进程退出码仍为 `0`，需检查输出 JSON 中的 `ocrExit` 与 `count`。
- 离线 MCP 冒烟：`node tests/mcp-smoke.cjs <exe路径> --offline`，检查 6 组内容（含 54 个工具 schema 验证）。
- 首启 GUI 冒烟：对不含 `Data/` 的全新解压目录运行仓库 `tools/Test-FirstRunSmoke.ps1`，实测免责声明弹窗、接受流程和退出码 `0`。

GitHub Actions 的 `CI` 和 `Release` 工作流会在干净 Runner 上从源码编译原生库，并在打包后重新解压 zip 运行上述测试。流水线不启动游戏，也不连接真实子会话做键鼠联机测试。

本地手动发布流程：

1. 确认 `src/CageUGC/CageUGC.csproj` 里的三个版本字段与目标发布版本一致：`Version`、`FileVersion` 和 `InformationalVersion`。
2. 在仓库根目录运行 `tools/Test-PublicTree.ps1`（加 `-TrackedOnly` 参数），检查隐私模式与忽略规则。
3. 运行 `tools/Build-Release.ps1` 生成 `artifacts/release/CageUGC-<版本>-win-x64.zip` 和 `.sha256`。
4. 对新压缩包做全新目录解压，运行离线 MCP 冒烟和 `Test-FirstRunSmoke.ps1` 后再打标签发布。

## 相关文档

以下路径指仓库内文件（解压后的软件包内只附带其中部分文档）：

- 仓库 `docs/MCP-TOOLS.md`：MCP 工具说明。
- 仓库 `PROTOCOL.md`：多 AI 协作协议说明。
- 仓库 `docs/GENSHIN-EDITOR-AUTOMATION.md`：原神编辑器自动化本地测试记录。
- 使用声明全文见安装目录下的 `使用声明.md`，或仓库 `src/CageUGC/Assets/USAGE-NOTICE.md`。
