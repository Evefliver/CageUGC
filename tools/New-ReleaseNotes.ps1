# Generate CageUGC release notes markdown (UTF-8 without BOM output).
# Compatible with Windows PowerShell 5.1 and PowerShell 7 (pwsh).
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Sha256,
    [string]$RegCount = '73',
    [string]$OcrNote = 'en-US OCR verified',
    [string]$McpCount = '6',
    [string]$PackageVersion = '',
    [string]$InformationalVersion = '',
    [string]$ExtraNotes = '',
    [Parameter(Mandatory = $true)][string]$OutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $PackageVersion -or -not $InformationalVersion) {
    $csprojPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\CageUGC\CageUGC.csproj'
    [xml]$projXml = Get-Content -LiteralPath $csprojPath -Raw -Encoding UTF8
    $pg = $projXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1
    if (-not $PackageVersion) { $PackageVersion = ([string]$pg.Version).Trim() }
    if (-not $InformationalVersion) {
        $infoNode = $pg.InformationalVersion
        $InformationalVersion = if ($infoNode) { ([string]$infoNode).Trim() } else { $PackageVersion }
    }
}

$extraBlock = ''
if (-not [string]::IsNullOrWhiteSpace($ExtraNotes)) {
    $extraBlock = "### 本版本更新`n`n" + $ExtraNotes.Trim() + "`n`n"
}

$template = @'
## CageUGC __VER__（InformationalVersion `__INFOVER__`）

__EXTRA_NOTES__面向 Windows x64 分身桌面的独立工作台：隔离 RDP 子会话、实时画面预览、UIA / Windows Graphics Capture / OCR、原神千星奇域导航与本地 stdio MCP（54 个规范工具）。

### 下载与校验

- 主包：`CageUGC-__VER__-win-x64.zip`（.NET 10 自包含，无需另装运行时；原生 `QxWindowCapture.dll` 与 `CageUGC.Ocr.exe` 均由本仓库源码在 GitHub 托管 `windows-latest` Runner 上编译）
- 哈希校验：下载 `CageUGC-__VER__-win-x64.zip.sha256` 后核对 SHA-256

```powershell
(Get-FileHash .\CageUGC-__VER__-win-x64.zip -Algorithm SHA256).Hash
```

期望 SHA-256：

```text
__SHA256__
```

### 隐私与使用声明（请先阅读）

- 压缩包由全新的隔离 staging 目录打包，已通过仓库卫生门禁检查：**不含** `Data/`、`settings.json`、抓包文件、个人绝对路径配置或本机账号数据。
- 解压运行后，配置、日志、截图、文件交换和抓包数据只会写入**你解压目录下的 `Data/`**。
- 使用前请阅读包内 `使用声明.md`（源码内对应 `src/CageUGC/Assets/USAGE-NOTICE.md`）：自动化操作可能触碰游戏与账号存档，请仅在获得授权的测试/隔离环境中使用，自行承担平台规则与数据风险。

### 自动验证摘要（GitHub 托管 `windows-latest`）

- 离线本地回归通过（__REG_COUNT__ 项；__REG_OCR_NOTE__）
- 解压发布包后离线 MCP stdio 冒烟通过（__MCP_COUNT__ 项纯本地检查，不连接任何命名管道）
- 解压发布包在全新首次启动下显示使用声明弹窗，确认后进入主界面并以退出码 0 正常关闭（GUI 首启冒烟通过）
- 包内 `QxWindowCapture.dll` 哈希与本源码构建产物一致；ProductVersion 以 `__VER__` 开头；无 `Data/` 或 `settings.json`
- 注：桌面控制类实机联机测试（键鼠注入、子会话 RDP 与游戏链路）需要真实 Windows 交互分身，不在云端无分身 Runner 上执行。

### 许可证（重要）

- **主体：MIT + NO CLAUDE License（MITNC-1.0，`LicenseRef-MITNC-1.0`）** — 对其他主体给予 MIT 式授权，但**明确排除 Anthropic PBC 及其关联方、代表其行事的代理、以及为其利益运行的 Claude / Claude Code / ClaudeBot / Claude-Web / Claude-User / Claude-SearchBot / `anthropic-ai` 与相关模型/训练评估流水线**。完整条款见包内 `LICENSE`。
- **性质说明**：MITNC-1.0 属于**源码可用（source-available）**许可证，因限制特定组织而不符合 OSI《开源定义》第 5/6 条；GitHub 会将其显示为 `Other`。上游文本来自 `the-shop/mitnc`。
- **例外**：`ResearchScripts/*.py` 因调用 GPL-3.0 组件单独采用 `GPL-3.0-only`（全文见包内 `licenses/GPL-3.0.txt`）；包内 .NET 运行时按 Microsoft 原版 MIT 许可分发（`licenses/DOTNET-LICENSE.txt` 与第三方声明）。
'@

$text = $template.Replace('__VER__', $PackageVersion).
    Replace('__INFOVER__', $InformationalVersion).
    Replace('__EXTRA_NOTES__', $extraBlock).
    Replace('__SHA256__', $Sha256).
    Replace('__REG_COUNT__', $RegCount).
    Replace('__REG_OCR_NOTE__', $OcrNote).
    Replace('__MCP_COUNT__', $McpCount)

$dir = Split-Path -Parent $OutputPath
if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
[IO.File]::WriteAllText($OutputPath, $text, [Text.UTF8Encoding]::new($false))
Write-Host ("Release notes written to {0} ({1} chars)" -f $OutputPath, $text.Length)
