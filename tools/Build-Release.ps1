# Build a clean, self-contained CageUGC Windows x64 release archive.
# Compiles QxWindowCapture.dll from source by default; never packages an existing dirty Data directory.
# ASCII-only script for compatibility with Windows PowerShell 5.1 and pwsh 7.
[CmdletBinding()]
param(
    [string]$OutputRoot = '',
    [string]$BuildRoot = '',
    [string]$Configuration = 'Release',
    [switch]$AllowPrebuiltNative
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Cage-BuildEnv.ps1')

if (-not $OutputRoot) { $OutputRoot = Join-Path $repoRoot 'artifacts\release' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
New-Item -ItemType Directory -Force -Path $OutputRoot | Out-Null

$csproj = Join-Path $repoRoot 'src\CageUGC\CageUGC.csproj'
[xml]$projXml = Get-Content -LiteralPath $csproj -Raw -Encoding UTF8
$versionNode = $projXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1
if ($null -eq $versionNode -or -not $versionNode.Version) { throw 'Cannot read <Version> from CageUGC.csproj' }
$version = ([string]$versionNode.Version).Trim()
$packageName = "CageUGC-$version-win-x64"

$ocrSdk = Initialize-CageOcrSdk
Write-Host "Using Windows SDK metadata version for OCR helper: $ocrSdk"

$zipPath = Join-Path $OutputRoot ($packageName + '.zip')
$shaPath = $zipPath + '.sha256'
if ((Test-Path -LiteralPath $zipPath) -or (Test-Path -LiteralPath $shaPath)) {throw 'Choose a fresh release directory.'}
$stagingParent = Join-Path (Join-Path $repoRoot 'artifacts\staging') ([guid]::NewGuid().ToString('N'))
$stageDir = Join-Path $stagingParent $packageName
New-Item -ItemType Directory -Path $stageDir | Out-Null

$publishArgs = @(
    'publish', $csproj,
    '-c', $Configuration,
    '-r', 'win-x64',
    '--self-contained', 'true',
    '-o', $stageDir,
    "-p:CageOcrSdkVersion=$ocrSdk"
)
$objNative = Join-Path $repoRoot 'src\CageUGC\obj\QxWindowCapture.dll'
if ($BuildRoot) {
    $BuildRoot = [IO.Path]::GetFullPath($BuildRoot)
    $objNative = Join-Path $BuildRoot 'native\QxWindowCapture.dll'
    $publishArgs += @('--artifacts-path', $BuildRoot, "-p:CageQxOutput=$objNative")
}
if ($AllowPrebuiltNative) { $publishArgs += '-p:CageQxUsePrebuilt=true' }
Write-Host ('Running: dotnet ' + ($publishArgs -join ' '))
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# WebView2 XML files are IDE reference manuals, not dependencies of the self-contained desktop app.
foreach ($assembly in @('Core', 'Wpf', 'WinForms')) {
    $reference = Join-Path $stageDir "Microsoft.Web.WebView2.$assembly.xml"
    if (Test-Path -LiteralPath $reference -PathType Leaf) { Remove-Item -LiteralPath $reference }
}

Copy-Item (Join-Path $repoRoot 'launch\*.cmd') -Destination $stageDir -Force
$guide = [IO.File]::ReadAllText((Join-Path $repoRoot 'docs\DESKTOP-1.2.1.md')).Replace('](../','](')
[IO.File]::WriteAllText((Join-Path $stageDir 'README.md'),$guide,[Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath (Join-Path $repoRoot 'docs\API-1.2.0.md') -Destination $stageDir
Copy-Item -LiteralPath (Join-Path $repoRoot 'docs\MCP-TOOLS.md') -Destination $stageDir
$protocol = [IO.File]::ReadAllText((Join-Path $repoRoot 'PROTOCOL.md')).Replace('](docs/','](')
[IO.File]::WriteAllText((Join-Path $stageDir 'PROTOCOL.md'),$protocol,[Text.UTF8Encoding]::new($false))
Copy-Item (Join-Path $repoRoot 'docs\CONTROL-1.2.0.md') -Destination $stageDir
Copy-Item (Join-Path $repoRoot 'docs\INPUT-1.1.0.md') -Destination $stageDir
Copy-Item (Join-Path $repoRoot 'docs\CODE-1.1.0.md') -Destination $stageDir
# Preserve the upstream archive intact. Only the opt-in code workspace extracts it.
$archiveName = 't3-0.1.18-win32-x64.zip'
$t3Hash = 'BEB0551CC980EA54C04901D3F4266510EFA307D27B03FD7F8048A7A41784D26E'
$componentDir = Join-Path $stageDir 'components'
New-Item -ItemType Directory -Path $componentDir -Force | Out-Null
& (Join-Path $PSScriptRoot 'Build-Splat.ps1') -Destination (Join-Path $componentDir 'mw_splat') -WorkRoot ([string]$env:CAGE_SPLAT_BUILD)
$examples = Join-Path $stageDir 'examples'
New-Item -ItemType Directory -Path $examples -Force | Out-Null
foreach ($tool in @('cage-client.cjs','cage_client.py','canvas-helper.cjs','canvas-stdio.json','canvas-rest.json','canvas-mcp-http.json')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "extensions\$tool") -Destination $examples -Force
}
$archive = Join-Path $componentDir $archiveName
$cache = if ($env:CAGE_T3_ARCHIVE) { $env:CAGE_T3_ARCHIVE } else { Join-Path $repoRoot "artifacts\t3-110\$archiveName" }
if (Test-Path -LiteralPath $cache) {
    Copy-Item -LiteralPath $cache -Destination $archive
} else {
    Invoke-WebRequest -Uri "https://github.com/pingdotgg/t3code/releases/download/v0.1.18/$archiveName" -OutFile $archive -MaximumRetryCount 2
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne $t3Hash) { throw 'T3 Code SHA-256 mismatch' }
Copy-Item (Join-Path $repoRoot 'docs\AUDIO-0.8.1.md') -Destination $stageDir
$stageTools = Join-Path $stageDir 'tools'
New-Item -ItemType Directory -Force -Path $stageTools | Out-Null
Copy-Item (Join-Path $repoRoot 'tools\mcp-scripts\basic-ops.cjs') -Destination $stageTools -Force
Copy-Item (Join-Path $repoRoot 'tools\mcp-scripts\mcp-client.cjs') -Destination $stageTools -Force
Copy-Item (Join-Path $repoRoot 'licenses') -Destination (Join-Path $stageDir 'licenses') -Recurse -Force
Copy-Item (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $stageDir 'LICENSE') -Force
Copy-Item (Join-Path $repoRoot 'THIRD-PARTY-NOTICES.md') -Destination (Join-Path $stageDir 'THIRD-PARTY-NOTICES.md') -Force

# Verify the original Apache-2.0 model files before packaging them.
$models = @{
    det = '4D97C44A20D30A81AAD087D6A396B08F786C4635742AFC391F6621F5C6AE78AE'
    rec = '5825FC7EBF84AE7A412BE049820B4D86D77620F204A041697B0494669B1742C5'
}
foreach ($key in $models.Keys) {
    $model = Join-Path $stageDir ("OcrModels/ch_PP-OCRv5_" + $key + "_mobile.onnx")
    if ((Get-FileHash -LiteralPath $model).Hash -ne $models[$key]) { throw "Model hash mismatch: $key" }
}

# Privacy / hygiene gates on staged tree before archiving
$forbiddenDirs = @(Get-ChildItem -LiteralPath $stageDir -Directory -Recurse -Force | Where-Object { $_.Name -ieq 'Data' })
if ($forbiddenDirs.Count -gt 0) { throw "Refusing to package runtime Data directories: $($forbiddenDirs.FullName -join ', ')" }
$forbiddenFiles = @(Get-ChildItem -LiteralPath $stageDir -File -Recurse -Force | Where-Object {
    $_.Name -match '^(?i)settings\.json' -or $_.Name -match '^(?i)CageUGC-.*-MCP\.json$' -or $_.Extension -match '^(?i)\.pcap'
})
if ($forbiddenFiles.Count -gt 0) { throw "Refusing to package local settings or capture files: $($forbiddenFiles.FullName -join ', ')" }

$required = @(
    'examples\canvas-helper.cjs','examples\cage-client.cjs','examples\cage_client.py','API-1.2.0.md','MCP-TOOLS.md',
    'Microsoft.AspNetCore.Server.Kestrel.Core.dll','components\mw_splat\learn.exe','components\mw_splat\mw_splat.exe',
    'components\mw_splat\source.zip','components\mw_splat\third-party.zip','components\mw_splat\MPL-2.0.txt','components\mw_splat\component.json',
    'CageUGC.exe', 'CageUGC.Ocr.exe', 'CageUGC.Voice.exe', 'QxWindowCapture.dll', 'Workflows.json',
    'README.md', 'CONTROL-1.2.0.md', 'INPUT-1.1.0.md', 'AUDIO-0.8.1.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md', '使用声明.md',
    'CODE-1.1.0.md', 'components\t3-0.1.18-win32-x64.zip', 'licenses\T3-Code-MIT.txt',
    'onnxruntime.dll', 'Microsoft.ML.OnnxRuntime.dll', 'licenses\ONNXRuntime-MIT.txt',
    'licenses\RapidOCR-Apache-2.0.txt', 'licenses\RapidOCR-MODEL-LICENSES.md',
    'Microsoft.Web.WebView2.Wpf.dll', 'Microsoft.Web.WebView2.Core.dll', 'WebView2Loader.dll',
    'CageUGC-Start.cmd', 'CageUGC-Workspace.cmd',
    'tools\basic-ops.cjs', 'tools\mcp-client.cjs',
    'licenses\GPL-3.0.txt', 'licenses\DOTNET-LICENSE.txt', 'licenses\DOTNET-ThirdPartyNotices.txt'
)
foreach ($rel in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $stageDir $rel))) { throw "Required packaged file missing: $rel" }
}

$exeInfo = (Get-Item -LiteralPath (Join-Path $stageDir 'CageUGC.exe')).VersionInfo
$productVersion = [string]$exeInfo.ProductVersion
if (-not $productVersion.StartsWith($version, [StringComparison]::Ordinal)) {
    throw "Packaged ProductVersion '$productVersion' does not start with '$version'"
}

if (-not $AllowPrebuiltNative) {
    $pkgNative = Join-Path $stageDir 'QxWindowCapture.dll'
    if (-not (Test-Path -LiteralPath $objNative)) { throw "Native build output missing: $objNative" }
    if ((Get-FileHash $objNative -Algorithm SHA256).Hash -ne (Get-FileHash $pkgNative -Algorithm SHA256).Hash) {
        throw 'Packaged QxWindowCapture.dll does not match the native DLL built from source'
    }
}

# Run shared privacy and secret regex checks over staged text files (PS7 pwsh or built-in Windows PowerShell 5.1)
$pwshCmd = Get-Command pwsh -ErrorAction SilentlyContinue
$psExe = if ($pwshCmd) { $pwshCmd.Source } else { 'powershell.exe' }
& $psExe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Test-PublicTree.ps1') -RepoRoot $repoRoot -TargetPath $stageDir
if ($LASTEXITCODE -ne 0) { throw 'Public tree hygiene check failed on staged release directory' }

[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir,$zipPath,[IO.Compression.CompressionLevel]::Optimal,$true)
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $entries = @($zip.Entries)
    $diskFiles = @(Get-ChildItem -LiteralPath $stageDir -File -Recurse -Force)
    $fileEntries = @($entries | Where-Object { -not $_.FullName.EndsWith('/') -and -not $_.FullName.EndsWith('\') })
    if ($fileEntries.Count -ne $diskFiles.Count) {
        throw "Zip file entry count ($($fileEntries.Count)) differs from staged file count ($($diskFiles.Count))"
    }
    foreach ($entry in $entries) {
        $name = $entry.FullName.Replace('\', '/')
        if (-not $name.StartsWith($packageName + '/', [StringComparison]::Ordinal)) {
            throw "Unexpected zip root prefix for entry: $name"
        }
        if ($name -match '(?i)(^|/)Data(/|$)' -or $name -match '(?i)(^|/)settings\.json' -or $name -match '(?i)\.pcap') {
            throw "Forbidden runtime path inside zip archive: $name"
        }
    }
} finally {
    $zip.Dispose()
}

$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToUpperInvariant()
$shaContent = "$hash  $packageName.zip`n"
[IO.File]::WriteAllText($shaPath, $shaContent, [Text.UTF8Encoding]::new($false))

Write-Host "Verified staged payload: $stageDir"

$summary = [ordered]@{
    version = $version
    productVersion = $productVersion
    package = $zipPath
    sha256 = $hash
    files = @($fileEntries).Count
} | ConvertTo-Json -Compress
Write-Host $summary
