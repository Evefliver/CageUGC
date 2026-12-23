# 安装 yx-automation（原神编辑器锚点 + 工作流）到 CageUGC 运行目录。
# 用法: powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 [-Release <解压后的 CageUGC 发布目录>]
# 不传 -Release 时，自动选择仓库 release/ 或 artifacts/ 下最新的已解压 CageUGC-*-win-x64 目录（Build-Release.ps1 产出 zip 需先解压）。
param([string]$Release = '')
$ErrorActionPreference = 'Stop'
if (-not $Release) {
  $root = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
  $dirs = @()
  foreach ($base in @((Join-Path $root 'release'), (Join-Path $root 'artifacts\release'))) {
    $dirs += @(Get-ChildItem -Path (Join-Path $base 'CageUGC-*-win-x64') -Directory -ErrorAction SilentlyContinue)
  }
  $pkg = $dirs |
    Sort-Object { [version](($_.Name -replace '^CageUGC-','') -replace '-win-x64$','') } -Descending |
    Select-Object -First 1
  if ($null -eq $pkg) {
    throw "未找到已解压的 CageUGC-*-win-x64 目录。请先用 Expand-Archive 解压 artifacts/release/CageUGC-*-win-x64.zip，再显式传入 -Release <解压目录>。"
  }
  $Release = $pkg.FullName
}
if (-not (Test-Path (Join-Path $Release 'CageUGC.exe'))) {
  throw "目标目录不像有效的 CageUGC 发布目录（未找到 CageUGC.exe）：$Release"
}
$data = Join-Path $Release 'Data'
New-Item -ItemType Directory -Force -Path (Join-Path $data 'Anchors'), (Join-Path $data 'Workflows') | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'anchors\*') (Join-Path $data 'Anchors') -Force
Copy-Item (Join-Path $PSScriptRoot 'workflows\*') (Join-Path $data 'Workflows') -Force
Write-Host "installed anchors+workflows to $data"
