# Build QxWindowCapture.dll from source (src/QxWindowCapture/WindowCapture.cpp).
# Streams compiler output live, closes child stdin, enforces a timeout, and verifies exports.
# ASCII-only script for compatibility with Windows PowerShell 5.1 and pwsh 7.
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Output = '',
    [int]$TimeoutSeconds = 240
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
$objDir = Join-Path $outDir ("native\" + $Configuration)
New-Item -ItemType Directory -Force -Path $objDir, $outDir | Out-Null

$vcvars = Get-CageVcVarsPath
Write-Host "Using vcvars64: $vcvars"
$objFile = Join-Path $objDir 'WindowCapture.obj'
$batchFile = Join-Path $objDir 'build-native.cmd'
$exportsFile = Join-Path $objDir 'exports.txt'

$batchLines = @(
    '@echo off',
    'setlocal',
    'set "VSCMD_SKIP_SENDTELEMETRY=1"',
    'set "VSCMD_ARG_no_logo=1"',
    ('echo [native] Calling vcvars64...'),
    ('call "' + $vcvars + '"'),
    'if errorlevel 1 exit /b %errorlevel%',
    ('echo [native] WindowsSdkDir=%WindowsSdkDir% WindowsSDKVersion=%WindowsSDKVersion%'),
    ('echo [native] Compiling WindowCapture.cpp...'),
    ('cl.exe /nologo /std:c++20 /EHsc /O2 /MT /LD /DNDEBUG /Brepro /I"%WindowsSdkDir%Include\%WindowsSDKVersion%cppwinrt" "' + $source + '" /Fo"' + $objFile + '" /Fe"' + $outFile + '" /link /NOLOGO /Brepro d3d11.lib dxgi.lib dwmapi.lib user32.lib ole32.lib windowsapp.lib <nul'),
    'if errorlevel 1 exit /b %errorlevel%',
    ('echo [native] Checking exports...'),
    ('dumpbin /exports "' + $outFile + '" > "' + $exportsFile + '" <nul'),
    'exit /b %errorlevel%'
)
[IO.File]::WriteAllLines($batchFile, $batchLines, [Text.Encoding]::ASCII)

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $env:ComSpec
$psi.Arguments = '/d /c "' + $batchFile + '"'
$psi.WorkingDirectory = $objDir
$psi.UseShellExecute = $false
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $false
$psi.RedirectStandardError = $false

$p = New-Object System.Diagnostics.Process
$p.StartInfo = $psi
[void]$p.Start()
$p.StandardInput.Close()

$finished = $p.WaitForExit($TimeoutSeconds * 1000)
if (-not $finished) {
    Write-Host ("Native build timed out after $TimeoutSeconds seconds; killing process tree PID $($p.Id)")
    try { & taskkill.exe /PID $p.Id /T /F } catch {}
    Start-Sleep -Seconds 1
    throw "MSVC native build timed out after $TimeoutSeconds seconds"
}

$p.WaitForExit()
if ($p.ExitCode -ne 0) { throw "MSVC native build failed with exit code $($p.ExitCode)" }
if (-not (Test-Path -LiteralPath $outFile)) { throw "MSVC reported success but output is missing: $outFile" }
$exportsText = Get-Content -LiteralPath $exportsFile -Raw
if ($exportsText -notmatch '\bCaptureLiveWindow\b' -or $exportsText -notmatch '\bCloseLiveWindow\b') { throw 'The native live capture entry points are missing.' }
if ($exportsText -notmatch '\bCaptureEditorWindow\b') {
    throw "Expected export CaptureEditorWindow not found in $outFile"
}

$hash = (Get-FileHash -LiteralPath $outFile -Algorithm SHA256).Hash
$item = Get-Item -LiteralPath $outFile
Write-Host ("Native DLL built: {0} ({1} bytes, SHA256 {2})" -f $outFile, $item.Length, $hash)
