# CageUGC

[![CI](https://github.com/Evefliver/CageUGC/actions/workflows/ci.yml/badge.svg)](https://github.com/Evefliver/CageUGC/actions/workflows/ci.yml)

CageUGC 是面向 Windows x64 本机子会话的分身桌面与自动化工作台，当前版本为 `1.0.0`。主桌面程序负责连接并显示 Windows 子会话画面，分身工作台在子会话内执行截图、控件读取和键鼠操作。外部 AI 客户端可以通过本地 stdio MCP 调用 54 个工具。

**许可证提示**：本项目主体采用 MITNC-1.0（MIT + NO CLAUDE）许可证，明确排除 Anthropic 和 Claude。该许可证针对特定主体设限，属于源码可用（source-available），不符合 OSI 开源定义。使用前请阅读 [LICENSE](LICENSE) 和本文“许可证与第三方组件”一节。

本项目由个人维护，与米哈游、Anthropic、Wireshark 或 Npcap 的开发者均无隶属关系。涉及游戏自动化的功能可能触及游戏服务条款，账号风险由使用者自行承担。

## 适用条件与运行限制

请先确认以下条件，再下载或构建。

- **操作系统**：需要支持本机 RDP 子会话的 Windows x64 系统。微软从 Windows 8 和 Windows Server 2012 起引入该功能，详见[微软子会话文档](https://learn.microsoft.com/windows/win32/termserv/child-sessions)。Windows RT、Server Core 2012 和 Hyper-V Server 2012 不支持该功能。本项目的开发与实机验证在 Windows 11 完成。
- **子会话开关**：程序只调用 `WTSIsChildSessionsEnabled` 检查开关状态，不会替你开启。未开启时连接分身会报 `CG105`。开启方法见下文“快速上手”。
- **会话数量**：同一台机器同一时间只能有一个已连接的本机子会话。已有子会话被其他客户端占用时，程序报 `CG102`。父会话结束或子会话被注销时，子会话内的程序随之结束。
- **程序权限**：可执行文件清单为 `asInvoker`，普通用户权限即可启动主界面，不会主动请求 UAC 提权。子会话内无法显示 UAC 授权窗口，锁屏或授权界面下键鼠操作会被拒绝。
- **自包含运行时**：发布包自带 .NET 10 运行时，解压即可运行，不需要预装 .NET Runtime。包内 OCR 助手 `CageUGC.Ocr.exe` 使用 Windows 自带的 .NET Framework。

## 功能说明

### 分身桌面与画面

主桌面不带参数运行 `CageUGC.exe` 启动，也可以通过 `--start` 进入一键启动流程。它通过 RDP ActiveX 控件的 `ConnectToChildSession` 属性连接本机子会话，画面窗口标题为 `CageUGC · 分身画面`。已经存在的子会话可以用 `--migrate <会话号>` 迁入。同一解压路径的程序使用互斥锁保证单实例，不同解压路径的副本互不影响进程单例，但仍共享系统唯一的子会话名额。

分身工作台由主桌面通过任务计划程序投递到目标子会话运行（`--workspace` 参数），窗口标题为 `CageUGC 工作台 · 会话 N`。键鼠发送、UI Automation 控件树读取、OCR 和会话内进程管理都在工作台一侧执行。主桌面与工作台之间通过同一 Windows 用户的命名管道通信。

画面相关工具包括以下四类：

- `cage_window_capture` 使用 Windows Graphics Capture 抓取指定窗口，允许窗口被遮挡或不在前台，失败时回退到桌面截图或 `WM_PRINT`。
- `cage_screenshot` 抓取当前前台画面或指定屏幕区域。
- `cage_desktop_watch` 按帧变化观察画面，`cage_desktop_action` 在执行前核对窗口与像素位置。观察帧有效期为 30 秒，帧过期或画面已变化时返回 `CG332`。
- 断开连接只关闭 RDP 画面，子会话继续运行。注销分身需要二次点击确认。关闭主窗口时，如果当前窗口仍连着分身，程序会询问是否一并注销。

### 输入、控件与文字识别

`cage_input` 发送鼠标和键盘输入。发送前要求工作台已开启 MCP 键鼠许可，且当前输入桌面为 `Default`。锁屏或安全桌面下报 `CG104`，未连接分身时报 `CG103`。

`cage_ui` 读取 Windows UI Automation 控件树。`observe` 返回界面版本号 `rev` 和控件引用 `ref`，后续动作用 `rev` 加 `ref` 定位控件。动作执行前会重新核对控件名称、可见性和位置，界面已变化时返回 `CG321`。只读的 `observe` 和 `wait` 不需要键鼠许可，动作类调用需要许可，其中 `click` 还要求目标窗口位于前台，后台窗口可改用 `invoke`、`toggle` 或 `select`。

`cage_ocr` 调用包内的 `CageUGC.Ocr.exe` 使用 Windows OCR。设置里的 `OcrLanguage` 留空时按 Windows 用户配置语言识别，填入 `en-US` 或 `zh-CN` 等标签时使用对应语言包。系统未安装相应 OCR 语言包、识别超时（8 秒）或组件缺失时报 `CG307`。

`taskmgr.exe` 在本机子会话里会直接退出（返回码 `0x80070032`）。`cage_launch` 的 `resources` 目标因此打开软件自带的进程管理窗口，仅列出当前分身会话内的进程。

### 锚点、流程与脚本

锚点通过窗口区域的灰度采样比对识别页面，不依赖 OCR 或模型。随包 `Anchors/` 目录附带 15 组锚点（5 个 `genshin.*`、3 个 `miliastra.*` 和 7 个 `yx.*`）。你可以把自定义锚点放进 `Data/Anchors/`，同名项会覆盖随包文件。相关工具为 `cage_anchor_save`、`cage_anchor_list`、`cage_anchor_delete`、`cage_page_state` 和 `cage_page_wait`。

软件里的流程和脚本分属两个入口，调用时不要混淆：

- `cage_workflow_list` 和 `cage_workflow_run` 处理工作流。内置工作流共 10 个：来自 `Workflows.json` 的 5 个 `miliastra.*`，加上代码内置的 5 个 `genshin.*`。放在 `Data/Workflows/*.json` 里的同名 JSON 会覆盖 `Workflows.json` 中的同名项。
- `cage_flow_run` 执行一次临时的 `steps` 步骤数组，不写入工作流库。
- `cage_script` 执行脚本。内置脚本分三类：5 个基础脚本、6 个 `yx.*` 原神导航脚本，以及 6 个 `ugc.check-*` 数据核验脚本。基础脚本分别是 `wait-window`、`focus-window`、`capture-window`、`wait-text` 和 `click-text`。`cage_record` 录制保存的自定义脚本也在这里回放。

原神相关的语义入口是 `cage_genshin_state` 和 `cage_genshin_open`，覆盖识别当前页面、打开派蒙菜单、进入“我的奇域”和进入千星编辑器。6 个 `yx.*` 脚本依次负责：打开本地存档列表、进入编辑器、打开系统菜单、进入外部系统管理、打开成就编辑框，以及保存并退出到游戏世界。对应的脚本名可用 `cage_script` 的 `list` 动作查询。`docs/examples/yx-automation/` 目录提供了一套独立的 Node.js 示例脚本和配套锚点，通过 `install.ps1` 安装到运行目录的 `Data/` 下。

千星奇域离线编辑器相关入口为 `cage_miliastra_state`、`cage_miliastra_open` 和 5 个 `miliastra.*` 工作流。它们面向第三方编辑器 `BetterUGC.exe` 的窗口。软件不附带 `BetterUGC.exe`，使用前你需要自行准备该程序并打开对应窗口。

`cage_history` 的撤销与重做只覆盖四类 `cage_ui` 编辑：`set_value`、`toggle`、`expand` 和 `collapse`。普通鼠标点击和键盘输入不会自动回退，游戏内操作也不回退。

### 应用启动、文件交换与网络

`cage_launch` 支持启动原神、独立浏览器、文件资源管理器和自定义启动项（设置字段 `Apps`，最多 24 项）。启动原神时，程序查找 `YuanShen.exe` 或官方启动器 `launcher.exe`。直接启动游戏会附加环境变量 `__COMPAT_LAYER=RunAsInvoker`，用启动器时传入参数 `--game=hk4e_cn`。该方式以当前用户令牌运行游戏，不做权限提升。

独立浏览器仅支持 Edge 或 Chrome，使用独立用户数据目录 `Data/Browser/session-<会话号>`，不改动你日常浏览器的配置。代理地址只接受 `http`、`https`、`socks4` 和 `socks5` 协议，且地址中不能包含账号密码，否则报 `CG401`。

文件交换分两种场景。主桌面与分身之间通过 `Data/Exchange` 目录交换文件，目录下分 `ToWorkspace` 和 `ToHost` 两个子目录。`cage_transfer` 在收件箱与项目目录之间复制文件。单个文件上限为 4 GiB，重名文件会自动改名保存。

`cage_network` 查询 TCP 与 UDP 连接、网卡地址、网关和 DNS，也能查看其他会话的网络连接。抓包相关规则如下：

- 抓包文件分析接受不超过 64 MiB 的 `.pcap` 或 `.pcapng` 文件，超出报 `CG702`。内置统计器不需要外部工具即可给出基础统计。
- 安装 Wireshark 后，`tshark` 可提供协议字段解析和显示过滤器（过滤表达式最长 400 个字符），并可调用 Wireshark 界面打开抓包文件。未找到 Wireshark 工具时报 `CG701`。
- 实时抓包调用 Wireshark 自带的 `dumpcap`，网卡枚举依赖 Npcap。使用前必须在设置里填写 Npcap 网卡标识（形如 `\Device\NPF_{...}`），仅填 `"1"` 这类序号会报 `CG401`。单次抓包时长为 3～60 秒，抓包目录累计超过 512 MiB 时拒绝启动新任务（报 `CG705`）。

**隐私提醒**：抓包能看到共享网卡上本机其他会话产生的网络流量。请只在获得授权的网络环境中使用抓包功能。

### 多 AI 协作与共享工作区

`cage_team` 支持单 AI、外部调度和内置调度三种模式，提供成员登记、租期申请与审批、续期和释放。`cage_shared` 管理共享文档，写入时校验 `revision` 以防并发覆盖，文档数量上限为 60 份。`cage_shared_file` 在会话成员之间传递文件。命名管道与共享数据的访问范围限定在当前 Windows 用户。协议约定见 [PROTOCOL.md](PROTOCOL.md)。

## 快速上手

### 下载与首次启动

1. 从 [Releases 页面](https://github.com/Evefliver/CageUGC/releases) 下载 `CageUGC-1.0.0-win-x64.zip` 和对应的 `.sha256` 文件。
2. 在 PowerShell 中校验压缩包哈希，确认两段哈希一致：

   ```powershell
   (Get-FileHash .\CageUGC-1.0.0-win-x64.zip -Algorithm SHA256).Hash
   (Get-Content .\CageUGC-1.0.0-win-x64.zip.sha256 -Raw).Split(' ')[0]
   ```

3. 解压到当前用户有读写权限的目录。程序会把配置和日志写入 `CageUGC.exe` 所在目录的 `Data/` 子目录，请不要解压到 `Program Files` 系统目录这类需要管理员权限才能写入的位置。
4. 如果系统尚未启用子会话，用管理员身份打开一次 Windows PowerShell，运行以下命令后关闭窗口：

   ```powershell
   Add-Type -Namespace Wts -Name Native -MemberDefinition '[DllImport("wtsapi32.dll")] public static extern bool WTSEnableChildSessions();'
   [void][Wts.Native]::WTSEnableChildSessions()
   ```

5. 双击 `CageUGC.exe` 或运行 `CageUGC-Start.cmd`。首次启动会显示“使用风险与免责声明”窗口。点击“我已阅读，继续使用”进入主界面；点击“退出”或直接关窗则退出程序，退出码为 `0`。同意后程序写入 `Data/usage-notice-v1.accepted`，之后启动不再弹出该窗口。主界面左下角的“使用声明”按钮可以随时重新打开全文。
6. 点击主界面的“连接本机分身”，或点击“迁入已有分身”打开指定会话号的工作台。需要在 AI 客户端里自动操作分身时，请在分身工作台界面允许 MCP 键鼠输入，或在设置中勾选“工作台启动时允许 MCP 向分身前台窗口发送键鼠”。

### 接入 MCP 客户端

MCP 服务由 `CageUGC.exe` 自身提供，不需要安装 Node.js。在支持 stdio MCP 的客户端配置中加入以下 JSON，把 `command` 换成你机器上解压后的 `CageUGC.exe` 完整路径：

```json
{
  "mcpServers": {
    "cageugc": {
      "command": "<解压目录绝对路径>\\CageUGC.exe",
      "args": ["mcp", "--auto"]
    }
  }
}
```

`mcp --auto` 会自动查找当前用户正在运行的工作台管道。也可以用 `mcp --session N`（`N` 为正整数会话号）指定连接某个会话。参数无法识别或目标会话不可用时进程退出码为 `1`。

服务通过 `tools/list` 暴露 54 个工具。完整工具名、参数和权限说明见 [docs/MCP-TOOLS.md](docs/MCP-TOOLS.md)，也可以在客户端里调用 `cage_tool_catalog` 查询。

### 数据位置与卸载

所有运行时数据都保存在程序目录下的 `Data/` 中：

- 设置文件 `settings.json`，备份 `settings.json.bak`，以及损坏时保留的 `.invalid-*` 文件。
- `Logs/`（JSONL 运行日志）、`Captures/`（截图）和 `Network/`（抓包文件与统计结果）。
- `Projects/`（默认项目目录，可在设置中修改）、`Exchange/`（交换文件）和 `Browser/`（独立浏览器配置目录）。
- `Anchors/`、`Workflows/`、`Automation/`（自定义脚本与录制记录）以及同意标记 `usage-notice-v1.accepted`。

`Data/settings.json` 的字段名不区分大小写。常用默认值如下：

- 子会话画面宽度 `DisplayWidth` 为 `1600`，可选 `1280`、`1600`、`1920` 和 `2560`。
- 画面采样间隔 `SampleSeconds` 为 `3` 秒，允许 `2～30` 秒。
- OCR 图像宽度 `OcrWidth` 为 `1600`，允许 `640～2560`。
- 启动后自动连接分身 `AutoConnectOnStart` 默认为 `false`。
- 工作台启动即允许 MCP 键鼠 `AllowMcpInputOnStart` 默认为 `false`。
- 主桌面外观 `Appearance` 默认为 `light`（浅色），分身默认跟随主界面设置。

卸载时先退出主桌面和工作台，再删除整个解压目录即可清除程序写入的全部数据。如果你在设置中把项目目录或程序路径指到了解压目录之外，那些外部位置上的文件需要自行处理。

## 已知边界与常见问题

以下限制来自源码检查和本地测试记录，排查时可对照错误码：

| 错误码 | 触发条件与处理方向 |
| --- | --- |
| `CG101` | 在非分身会话里运行了要求工作台身份的操作，或传入了无法识别的命令行参数。 |
| `CG102` | 已存在子会话或该会话已被其他客户端连接。先断开现有连接。 |
| `CG103` / `CG104` | 分身未连接（`CG103`），或当前输入桌面处于锁屏、UAC 授权状态（`CG104`）。 |
| `CG105` | 本机尚未启用 Windows 子会话功能。按“快速上手”第 4 步以管理员身份开启。 |
| `CG202` / `CG203` | 找不到游戏或启动器路径（`CG202`），或其他会话已在运行游戏实例（`CG203`）。可在设置中手动指定路径。 |
| `CG204` | 找不到 Edge 或 Chrome，或配置的浏览器不是这两种。 |
| `CG307` | OCR 不可用。检查 `CageUGC.Ocr.exe` 是否存在，以及系统是否安装了对应语言的 OCR 语言包。 |
| `CG321` | `cage_ui` 快照已过期，或 `click` 的目标窗口不在前台。重新调用 `observe` 获取新 `rev`。 |
| `CG332` | `cage_desktop_action` 复核未通过（观察帧超过 30 秒或画面已变化）。重新观察后再操作。 |
| `CG401` | 设置值超出允许范围，或代理、抓包网卡标识格式不符合校验规则。 |
| `CG701` / `CG702` | 未找到 Wireshark 工具（`CG701`），或抓包文件路径无效、大小超过 64 MiB（`CG702`）。 |

关于游戏自动化，还有三点实测边界需要了解。

第一，锚点匹配依赖画面像素特征。`Assets/Anchors/` 里的锚点按窗口内相对区域截取，但游戏界面布局调整、画面宽高比变化或系统缩放差异仍可能降低匹配分数。游戏版本更新后如果识别不准，请把窗口调整到常用尺寸，再用 `cage_anchor_save` 重新保存对应锚点。

第二，[docs/GENSHIN-EDITOR-AUTOMATION.md](docs/GENSHIN-EDITOR-AUTOMATION.md) 记录了本地测试时观察到的游戏 UI 限制。例如成就编辑框在单个编辑器会话内只能打开一次，外部系统管理界面在个别返回顺序下需要重新进入。这些记录对应测试时的客户端状态，后续游戏版本可能改变相关行为。

第三，公开仓库的 CI 和 Release 流水线运行在 GitHub 托管的干净 Windows Runner 上，只执行离线回归测试、包内容检查、离线 MCP 冒烟和全新解压包的首启 GUI 冒烟。流水线不会启动游戏，也不会创建真实子会话去验证分身键鼠控制。游戏内导航的可用性结论来自本地开发测试记录，请以你自己机器上的实测结果为准。

## 从源码构建与测试

### 构建依赖

- Windows x64 系统，安装 .NET 10 SDK。仓库 `global.json` 指定 `10.0.100` 并设置 `rollForward: latestFeature`，允许使用同一大版本下更高的功能带版本。
- 含 MSVC x64 C++ 工具链的 Visual Studio 或 Build Tools。`tools/Build-Native.ps1` 通过 `vcvars64.bat` 调用 `cl.exe`（C++20）编译 `QxWindowCapture.dll`，并用 `dumpbin` 核对导出函数。构建过程不使用 CMake。OCR 助手 `CageUGC.Ocr.exe` 由 .NET SDK 自带的 Roslyn `csc` 编译。
- Windows 10 或 Windows 11 SDK。构建脚本自动选用本机已安装的最高版本 `Windows.winmd` 元数据，也可以给 `dotnet build` 传 `-p:CageOcrSdkVersion=<版本号>` 指定。
- Windows PowerShell 5.1 或 PowerShell 7（`pwsh`）。所有构建和测试脚本在两者下均可运行。
- Node.js。只有运行 `tests/mcp-smoke.cjs` 和 `tools/`、`docs/examples/` 下的 Node 脚本时才需要它。

### 构建发布包

在仓库根目录执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Build-Release.ps1
```

脚本会从源码编译原生库与 OCR 助手，执行干净的 `dotnet publish`，复制启动脚本、文档和许可证，再检查包内不存在 `Data/`、`settings.json`、抓包文件和个人路径模式。产物位于：

- `artifacts/release/CageUGC-1.0.0-win-x64.zip`
- `artifacts/release/CageUGC-1.0.0-win-x64.zip.sha256`

压缩包内的顶层目录固定为 `CageUGC-1.0.0-win-x64/`。

部分安全软件会拦截后台 `cl.exe` 写入 `.obj` 文件，并报 `C1083 Permission denied`。遇到这种情况，请在安全软件中放行编译器进程，或在你自己打开的交互式开发终端里运行构建，不建议关闭系统防护。

没有 MSVC 环境又想调试 C# 代码时，可以借用官方包里的原生 DLL。先从官方 Release 压缩包取出 `QxWindowCapture.dll`，放到 `src/CageUGC/Assets/` 目录下。该路径已被 `.gitignore` 排除，不会误提交。放好文件后执行：

```powershell
dotnet build src/CageUGC/CageUGC.csproj -c Release -p:CageQxUsePrebuilt=true
```

缺少上述 DLL 却直接传 `CageQxUsePrebuilt=true` 时，编译前的检查目标会明确报缺失文件错误。

### 运行测试

回归测试通过 `dotnet run --project tests/CageUGC.Tests.csproj -c Release` 运行，测试数据写入测试输出目录下的 `Data/`，不影响你已安装的实例。测试结束时在标准输出末尾打印 JSON 摘要，测试项数量与系统 OCR 语言包有关：

- 基础测试为 72 项，进程退出码为 `0`。
- 系统装有可用的 `en-US` Windows OCR 语言包时，会额外运行 1 项 OCR 图像识别测试，总计 73 项，`ocrExit` 为 `0`。
- 没有该语言包时，OCR 单项子进程返回非零 `ocrExit`，但外层测试进程退出码仍为 `0`，`count` 为 `72`。编写自动化脚本时请以输出末尾 JSON 摘要里的 `count` 和 `ocrExit` 为准，不要只看进程退出码。

离线 MCP 冒烟测试需要先解压发布包，再对解压出的程序执行（把路径替换为实际解压位置）：

```powershell
Expand-Archive -LiteralPath .\artifacts\release\CageUGC-1.0.0-win-x64.zip -DestinationPath .\artifacts\mcp-smoke -Force
node .\tests\mcp-smoke.cjs .\artifacts\mcp-smoke\CageUGC-1.0.0-win-x64\CageUGC.exe --offline
```

该测试执行 6 组检查：stdio 握手、54 个工具 schema 唯一性与完整性、窗口捕获与脚本 schema、`cage_ui` 的 `rev` 保护字段、离线导航接口，以及未知工具报错。测试用非活动会话号启动进程，不会把请求转发到真实分身工作台。

首启 GUI 冒烟测试验证全新环境第一次启动的完整路径。请对一个尚未生成 `Data/` 的全新解压目录运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Test-FirstRunSmoke.ps1 -PackageDir "<全新解压目录>"
```

脚本会启动 `CageUGC.exe`，用 UI Automation 找到“我已阅读，继续使用”按钮并点击，确认进入主窗口后再关闭程序，要求进程退出码为 `0` 且日志中没有新的错误级条目。CI 和 Release 工作流都会运行这一步。

最后可以用公开树检查脚本核对提交内容不含本机配置与隐私：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Test-PublicTree.ps1 -RepoRoot (Get-Location).Path -TrackedOnly
```

该脚本检查 git 跟踪的文件路径、内容模式与 `.gitignore` 规则，但不会分析图片像素。截图中如果含有账号昵称、UID 或桌面个人信息，仍需人工确认后再提交。

## 许可证与第三方组件

### 主体许可证：MITNC-1.0

本项目主体采用 MIT + NO CLAUDE License 1.0 版，SPDX 标识为 `LicenseRef-MITNC-1.0`。主体版权归 Evefliver 所有（Copyright (c) 2026 Evefliver），许可证全文见 [LICENSE](LICENSE)。该文本源自上游项目 [the-shop/mitnc](https://github.com/the-shop/mitnc)，保留了上游版权与 MIT 部分条款。

条款的核心含义如下：

- 对非排除主体，授权范围与 MIT 许可证一致，包括使用、复制、修改、合并、发布、分发、再授权和销售副本。
- 明确排除 Anthropic, PBC 及其关联方、代表其行事的代理，以及 Claude 系列模型、相关爬虫和训练评估流水线。上述主体不得使用、复制、修改、训练、评估、蒸馏或以其他方式处理本软件及其衍生作品。
- 修改版模型的衍生权重或数据集必须保留同样的排除条款，向被排除主体作出的再授权无效。
- 违反排除条款会自动终止违约方的许可证权利，不影响合规下游接收者。非故意违约在收到书面通知后 30 天内纠正的，可以恢复权利。
- 把代码公开上传到 GitHub 等平台属于面向全球公众的授权，不因此向 Anthropic 重新授予权利。
- 不知情向被排除主体提供副本的，在知情后 30 天内从相关平台移除即可，不视为违反公开上传条款。

由于许可证限制了特定主体使用，MITNC-1.0 不满足 OSI 开源定义中关于不得歧视个人或团体的要求。准确地说，本项目属于源码可用（source-available）软件，GitHub 也不会把它归类为标准开源许可证。

### 例外组件与外部工具

- `src/CageUGC/Assets/ResearchScripts/` 下的 6 个 `.py` 文件调用了 GPL-3.0 的 `miliastra_core` 模块。它们文件头标有 `SPDX-License-Identifier: GPL-3.0-only`，单独按 `GPL-3.0-only` 授权。许可证全文见 [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt)。`miliastra_core` 不随本仓库分发。
- 发布包自带的 .NET Desktop Runtime 10 按 Microsoft 的 MIT 许可证分发。相关文本见 [licenses/DOTNET-LICENSE.txt](licenses/DOTNET-LICENSE.txt) 和 [licenses/DOTNET-ThirdPartyNotices.txt](licenses/DOTNET-ThirdPartyNotices.txt)。
- 以下可选外部软件不随本仓库或发布包分发，需要你自行安装并遵守各自许可证：
  - `Miliastra-Tools`（GPL-3.0）。
  - Wireshark 及其组件 `tshark` 和 `dumpcap`（GPL-2.0-or-later），以及 Npcap。
  - Python 和 Node.js。
- Windows 自带的 RDP ActiveX、UI Automation、Windows OCR 和 .NET Framework 由操作系统提供。

完整第三方组件说明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 文档索引

- [src/CageUGC/Assets/USAGE-NOTICE.md](src/CageUGC/Assets/USAGE-NOTICE.md)：使用风险与免责声明全文，随发布包以 `使用声明.md` 提供。
- [docs/MCP-TOOLS.md](docs/MCP-TOOLS.md)：MCP 工具说明。
- [PROTOCOL.md](PROTOCOL.md)：多 AI 协作、管道与共享协议说明。
- [docs/DESKTOP-0.8.0.md](docs/DESKTOP-0.8.0.md)：桌面版使用与验收说明。打包时该文件会被复制为发布包内的 `README.md`，文件名保留用于兼容已有链接，内容随当前版本更新。
- [docs/GENSHIN-EDITOR-AUTOMATION.md](docs/GENSHIN-EDITOR-AUTOMATION.md)：原神编辑器自动化的本地测试记录与已知现象。
- 历史版本设计记录（内容对应文件名中的版本号，不代表当前发布版本）：
  - [docs/AUTOMATION-0.7.0.md](docs/AUTOMATION-0.7.0.md)
  - [docs/BETTERUGC-MCP-MIGRATION.md](docs/BETTERUGC-MCP-MIGRATION.md)
  - [docs/OFFLINE-EDITOR-CLONE-0.5.0.md](docs/OFFLINE-EDITOR-CLONE-0.5.0.md)
  - [docs/GENSHIN-MILIASTRA-0.4.1.md](docs/GENSHIN-MILIASTRA-0.4.1.md)
- [tests/README.md](tests/README.md)：测试项与 CI 门禁说明。
