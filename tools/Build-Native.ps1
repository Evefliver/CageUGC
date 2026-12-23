# Build QxWindowCapture.dll from source (src/QxWindowCapture/WindowCapture.cpp).
# ASCII-only script for compatibility with Windows PowerShell 5.1 and pwsh 7.
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Output = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Cage-BuildEnv.ps1')

$projectDir = Join-Path $repoRoot 'src\CageUGC'
$source = Join-Path $repoRoot 'src\QxWindowCapture\WindowCapture.cpp'
if (-not (Test-Path -LiteralPath $source)) { throw "Native source not found: $source" }

if (-not $Output) {
    $outFile = Join-Path $projectDir 'obj\QxWindowCapture.dll'
} elseif ([IO.Path]::IsPathRooted($Output)) {
    $outFile = [IO.Path]::GetFullPath($Output)
} else {
    $outFile = [IO.Path]::GetFullPath((Join-Path (Get-Location).Path $Output))
}
$outDir = Split-Path -Parent $outFile
$objDir = Join-Path $projectDir ("obj\native\" + $Configuration)
New-Item -ItemType Directory -Force -Path $objDir, $outDir | Out-Null

$vcvars = Get-CageVcVarsPath
$objFile = Join-Path $objDir 'WindowCapture.obj'
$batchFile = Join-Path $objDir 'build-native.cmd'
$exportsFile = Join-Path $objDir 'exports.txt'

$batchLines = @(
    '@echo off',
    'setlocal',
    'set "VSCMD_SKIP_SENDTELEMETRY=1"',
    'set "VSCMD_ARG_no_logo=1"',
    ('call "' + $vcvars + '" >nul'),
    'if errorlevel 1 exit /b %errorlevel%',
    ('cl.exe /nologo /std:c++20 /EHsc /O2 /MT /LD /DNDEBUG /Brepro /I"%WindowsSdkDir%Include\%WindowsSDKVersion%cppwinrt" "' + $source + '" /Fo"' + $objFile + '" /Fe"' + $outFile + '" /link /NOLOGO /Brepro d3d11.lib dxgi.lib dwmapi.lib ole32.lib windowsapp.lib'),
    'if errorlevel 1 exit /b %errorlevel%',
    ('dumpbin /exports "' + $outFile + '" > "' + $exportsFile + '"'),
    'exit /b %errorlevel%'
)
[IO.File]::WriteAllLines($batchFile, $batchLines, [Text.Encoding]::ASCII)

$buildOutput = @(& $env:ComSpec /d /c $batchFile 2>&1)
$exitCode = $LASTEXITCODE
foreach ($line in $buildOutput) { Write-Host ([string]$line) }
if ($exitCode -ne 0) { throw "MSVC native build failed with exit code $exitCode" }
if (-not (Test-Path -LiteralPath $outFile)) { throw "MSVC reported success but output is missing: $outFile" }
$exportsText = Get-Content -LiteralPath $exportsFile -Raw
if ($exportsText -notmatch '\bCaptureEditorWindow\b') {
    throw "Expected export CaptureEditorWindow not found in $outFile"
}

$hash = (Get-FileHash -LiteralPath $outFile -Algorithm SHA256).Hash
$item = Get-Item -LiteralPath $outFile
Write-Host ("Native DLL built: {0} ({1} bytes, SHA256 {2})" -f $outFile, $item.Length, $hash)
