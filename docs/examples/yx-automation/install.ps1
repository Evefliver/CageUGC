# Install yx-automation anchors and workflows into a CageUGC runtime directory.
# ASCII-only source so Windows PowerShell 5.1 parses it identically under any system code page.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 [-Release <extracted CageUGC dir>]
# When -Release is omitted, picks the highest-version unpacked CageUGC-*-win-x64 dir under release/ or artifacts/.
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
    throw "No unpacked CageUGC-*-win-x64 directory found. Extract artifacts/release/CageUGC-*-win-x64.zip first and pass -Release <dir>."
  }
  $Release = $pkg.FullName
}
if (-not (Test-Path (Join-Path $Release 'CageUGC.exe'))) {
  throw "Target directory does not contain CageUGC.exe: $Release"
}
$data = Join-Path $Release 'Data'
New-Item -ItemType Directory -Force -Path (Join-Path $data 'Anchors'), (Join-Path $data 'Workflows') | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'anchors\*') (Join-Path $data 'Anchors') -Force
Copy-Item (Join-Path $PSScriptRoot 'workflows\*') (Join-Path $data 'Workflows') -Force
Write-Host "installed anchors+workflows to $data"
