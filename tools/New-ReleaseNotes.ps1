# Generate GitHub release notes body for CageUGC.
param(
    [Parameter(Mandatory = $true)][string]$Sha256,
    [Parameter(Mandatory = $true)][string]$RegCount,
    [Parameter(Mandatory = $true)][string]$OcrNote,
    [Parameter(Mandatory = $true)][string]$McpCount,
    [string]$PackageVersion = '1.0.0',
    [string]$ExtraNotes = '',
    [Parameter(Mandatory = $true)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'

$packageName = "CageUGC-$PackageVersion-win-x64"
$extraBlock = ''
if (-not [string]::IsNullOrWhiteSpace($ExtraNotes)) {
    $trimmed = $ExtraNotes.Trim()
    $extraBlock = @"

## 本版本变更

$trimmed
"@
}

$body = @"
CageUGC $PackageVersion 是面向 Windows x64 本机子会话的分身桌面与自动化工作台。完整说明见仓库 README。
$extraBlock

## 下载与校验

请下载本页面下方的两个附件：

- ``$packageName.zip``：Windows x64 自包含发布包，不需要预装 .NET Runtime。
- ``$packageName.zip.sha256``：压缩包的 SHA-256 校验值。

解压到当前用户有读写权限的目录后运行 ``CageUGC.exe``。程序会在程序目录下创建 ``Data/`` 存放配置、日志和运行数据，请不要解压到需要管理员写入权限的系统目录。

在 PowerShell 中核对哈希：

``````powershell
(Get-FileHash .\$packageName.zip -Algorithm SHA256).Hash
``````

本次构建的 SHA-256：

``````text
$Sha256
``````

## 本次构建的自动验证结果

以下检查都在 GitHub 托管的干净 Windows Runner 上完成，程序从源码构建：

- 从源码用 MSVC 编译 ``QxWindowCapture.dll``，核对包内 DLL 哈希与源码构建产物一致，同时生成 OCR 助手 ``CageUGC.Ocr.exe``。
- 离线回归测试通过 $RegCount 项（Runner 记录：$OcrNote）。
- 解压发布包后运行离线 MCP 冒烟测试，通过 $McpCount 项检查（含 54 个工具 schema 验证）。
- 对不含 ``Data/`` 的全新解压目录运行首启 GUI 冒烟：确认使用声明窗口弹出、自动点击同意后进入主界面，并以退出码 ``0`` 正常退出。
- 包内容隐私检查通过：压缩包内不含 ``Data/``、``settings.json``、抓包文件或本机个人路径。

流水线未启动游戏，也未连接真实子会话测试分身键鼠操作。游戏内自动化表现请在你的本机环境中实测确认。

## 使用前提与已知边界

- 系统需支持并已启用本机 RDP 子会话。程序不会自行开启该功能，未开启时连接报 ``CG105``，开启命令见仓库 README。
- 同一台机器同一时间只能有一个已连接的本机子会话。
- OCR 使用 Windows 自带的 OCR 引擎。指定识别语言前，需先在系统语言设置里安装对应语言包，否则报 ``CG307``。
- 实时抓包需要自行安装 Wireshark 和 Npcap，并在设置里填写 Npcap 网卡标识。抓包可能看到共享网卡上本机其他会话的流量。
- 游戏自动化可能触及游戏服务条款，账号风险由使用者自行承担。首次启动时请阅读窗口内的使用声明。

## 许可证

本项目主体采用 ``LicenseRef-MITNC-1.0``（MIT + NO CLAUDE），排除 Anthropic 及 Claude 相关主体和模型。该许可证对特定主体设限，属于源码可用（source-available），不属于 OSI 认可的开源许可证。

``Assets/ResearchScripts/`` 下的 6 个 ``.py`` 脚本使用了 GPL-3.0 的 ``miliastra_core`` 模块，单独按 ``GPL-3.0-only`` 授权。

发布包内的 .NET 运行时按 Microsoft MIT 许可证分发。完整条款见仓库根目录 ``LICENSE``、``licenses/`` 目录和 ``THIRD-PARTY-NOTICES.md``。
"@

# Strip leading blank line if ExtraNotes was empty
$body = $body.TrimStart("`r", "`n")
$outDir = Split-Path -Parent $OutputPath
if ($outDir -and -not (Test-Path -LiteralPath $outDir)) {
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
}
[IO.File]::WriteAllText($OutputPath, $body + "`n", [Text.UTF8Encoding]::new($false))
Write-Output "Release notes written to $OutputPath"
