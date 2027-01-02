# Generate GitHub release notes body for CageUGC.
param(
    [Parameter(Mandatory = $true)][string]$Sha256,
    [Parameter(Mandatory = $true)][string]$RegCount,
    [Parameter(Mandatory = $true)][string]$OcrNote,
    [Parameter(Mandatory = $true)][string]$McpCount,
    [string]$PackageVersion = '1.4.0',
    [string]$ExtraNotes = '',
    [Parameter(Mandatory = $true)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'

$packageName = "CageUGC-$PackageVersion-win-x64"
$releaseFile = Join-Path $PSScriptRoot "..\docs\RELEASE-$PackageVersion.md"
$changes = if (Test-Path -LiteralPath $releaseFile -PathType Leaf) {
    [IO.File]::ReadAllText($releaseFile).Trim()
} else { '' }
if (-not [string]::IsNullOrWhiteSpace($ExtraNotes)) { $changes = $ExtraNotes.Trim() + "`n`n" + $changes }
if ([string]::IsNullOrWhiteSpace($changes)) { throw "Missing release notes for $PackageVersion" }
if ($Sha256 -notmatch '^[a-fA-F0-9]{64}$') { throw 'Invalid package digest.' }
$body = @"
$changes

## 下载与校验

- [Windows x64 安装包](https://github.com/Evefliver/CageUGC/releases/download/v$PackageVersion/$packageName.zip)
- [SHA-256 校验文件](https://github.com/Evefliver/CageUGC/releases/download/v$PackageVersion/$packageName.zip.sha256)
- [Android 客户端](https://github.com/Evefliver/CageUGC/releases/download/v$PackageVersion/CageUGC-$PackageVersion-android.apk) · [APK 校验文件](https://github.com/Evefliver/CageUGC/releases/download/v$PackageVersion/CageUGC-$PackageVersion-android.apk.sha256)

安装包的 SHA-256 为 ``$Sha256``。

本次构建通过 $RegCount 项离线回归检查和 $McpCount 项 MCP 启动检查。测试不包含所有关卡和第三方服务。请阅读[使用声明](https://github.com/Evefliver/CageUGC/blob/v$PackageVersion/src/CageUGC/Assets/USAGE-NOTICE.md)和[许可条款](https://github.com/Evefliver/CageUGC/blob/v$PackageVersion/LICENSE)。
"@

$outDir = Split-Path -Parent $OutputPath
if ($outDir -and -not (Test-Path -LiteralPath $outDir)) {
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
}
[IO.File]::WriteAllText($OutputPath, $body + "`n", [Text.UTF8Encoding]::new($false))
Write-Output "Release notes written to $OutputPath"
