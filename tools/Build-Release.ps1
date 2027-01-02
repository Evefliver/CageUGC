# Build a clean, self-contained CageUGC Windows x64 release archive.
# Compiles QxWindowCapture.dll from source by default; never packages an existing dirty Data directory.
# ASCII-only script for compatibility with Windows PowerShell 5.1 and pwsh 7.
[CmdletBinding()]
param(
    [string]$OutputRoot = '',
    [string]$BuildRoot = '',
    [string]$Configuration = 'Release',
    [ValidateSet('Full','Modular')][string]$UpdateMode = 'Modular',
    [string]$ReuseMediaBase = '',
    [switch]$AllowPrebuiltNative
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if(!$env:CageMediaDir){& (Join-Path $PSScriptRoot 'Install-MediaBuild.ps1')}
if((Get-FileHash -LiteralPath (Join-Path $env:CageMediaDir 'ffmpeg.exe')).Hash -ne 'F67121C0994435311151BB4A04F715EE91401AD96F9F5FBDB614FFC66663683C' -or
   (Get-FileHash -LiteralPath (Join-Path $env:CageMediaDir '..\LICENSE.txt')).Hash -ne 'DA7EABB7BAFDF7D3AE5E9F223AA5BDC1EECE45AC569DC21B3B037520B4464768'){throw 'Unverified media build or license.'}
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

$raw = Join-Path $stagingParent 'raw'
$publishArgs = @(
    'publish', $csproj,
    '-c', $Configuration,
    '-r', 'win-x64',
    '--self-contained', 'true',
    '-o', $raw,
    "-p:CagePortableRoot=$stageDir",
    "-p:CageOcrSdkVersion=$ocrSdk"
)
$objNative = Join-Path $repoRoot 'src\CageUGC\obj\QxWindowCapture.dll'
if ($BuildRoot) {
    $BuildRoot = [IO.Path]::GetFullPath($BuildRoot)
    $objNative = Join-Path $BuildRoot 'native\QxWindowCapture.dll'
    $publishArgs += @('--artifacts-path', $BuildRoot, "-p:CageQxOutput=$objNative")
}
if($ReuseMediaBase) {
    $ReuseMediaBase = (Resolve-Path -LiteralPath $ReuseMediaBase).Path
    if(!$BuildRoot){throw 'Supply an isolated build root for native reuse.'}
    $nativeInputs=@{
       'Modules\Compute\CageUGC.Compute.dll'='99724F8895B1381D4432260133E48112892D752A1022290C775C7E5510BD619E'
       'Modules\Capture\CageUGC.Capture.dll'='14F666D273E6C1F4D1793D1314427D1FAE0C76A18EBE22B3B8D9E15AF45F6F83'
       'Modules\Graphics\catalog.json'='8B881D3081DC4C54F87840E2915995996A4CFE1D4FBD68E9FF982F18A8B3E3A5'
    }
    foreach($path in $nativeInputs.Keys){
        if((Get-FileHash -LiteralPath (Join-Path $ReuseMediaBase $path)).Hash -ne $nativeInputs[$path]){throw 'Unexpected base module.'}
    }
    foreach($src in @('src/Compute/lib.rs','src/QxWindowCapture/WindowCapture.cpp')){
        git -C $repoRoot diff --quiet v1.4.0 -- $src
        if($LASTEXITCODE){throw 'Rebuild modified native sources.'}
    }
    $compute = Join-Path $BuildRoot 'native\CageUGC.Compute.dll'
    New-Item -ItemType Directory -Path (Split-Path $objNative) -Force | Out-Null
    if((Test-Path $objNative) -or (Test-Path $compute)){throw 'Choose an unused build root.'}
    Copy-Item (Join-Path $ReuseMediaBase 'Modules\Capture\CageUGC.Capture.dll') $objNative
    Copy-Item (Join-Path $ReuseMediaBase 'Modules\Compute\CageUGC.Compute.dll') $compute
    (Get-Item $compute).LastWriteTime=Get-Date
    (Get-Item $objNative).LastWriteTime=Get-Date
    $publishArgs += "-p:ComputeDll=$compute"
}
if ($AllowPrebuiltNative) { $publishArgs += '-p:CageQxUsePrebuilt=true' }
Write-Host ('Running: dotnet ' + ($publishArgs -join ' '))
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Place the native apphosts in the install root; group SDK dependencies under Runtime.
# 1.1.x/1.2.x installers insist on three sidecars in the root of the full ZIP.
function Copy-PackageFile([string]$source,[string]$relative) {
    $target=Join-Path $stageDir $relative
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    [IO.File]::Copy($source,$target,$false)
}
foreach($file in Get-ChildItem -LiteralPath $raw -File -Recurse){
    $rel=$file.FullName.Substring($raw.Length+1)
    if($rel -eq 'CageUGC.exe' -or $rel -like '*.pdb' -or $rel -like 'examples\*'){continue}
    if($rel -in @('CageUGC.dll','CageUGC.deps.json','CageUGC.runtimeconfig.json')){Copy-PackageFile $file.FullName $rel}
    $dest=switch -Regex ($rel) {
        '^CageUGC\.Ocr\.exe$' {'Modules\Vision\CageUGC.Ocr.exe';break}
        '^CageUGC\.Voice\.exe$' {'Modules\Speech\CageUGC.Voice.exe';break}
        '^QxWindowCapture\.dll$' {'Modules\Capture\CageUGC.Capture.dll';break}
        '^CageUGC\.Compute\.dll$' {'Modules\Compute\CageUGC.Compute.dll';break}
        '^(Anchors\\|OcrModels\\|ResearchScripts\\|Workflows\.json$)' {"Resources\$rel";break}
        '^使用声明\.md$' {$rel;break}
        default {"Runtime\$rel"}
    }
    Copy-PackageFile $file.FullName $dest
}
$docs = Join-Path $stageDir 'Documentation'
[void][IO.Directory]::CreateDirectory($docs)

# WebView2 XML files are IDE reference manuals, not dependencies of the self-contained desktop app.
foreach ($assembly in @('Core', 'Wpf', 'WinForms')) {
    $reference = Join-Path $stageDir "Runtime\Microsoft.Web.WebView2.$assembly.xml"
    if (Test-Path -LiteralPath $reference -PathType Leaf) { Remove-Item -LiteralPath $reference }
}

Copy-Item (Join-Path $repoRoot 'launch\*.cmd') -Destination $stageDir -Force
$guide = [IO.File]::ReadAllText((Join-Path $repoRoot ('docs\DESKTOP-'+($version.Split('-')[0])+'.md'))).Replace('](../','](')
[IO.File]::WriteAllText((Join-Path $stageDir 'README.md'),$guide,[Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath (Join-Path $repoRoot 'docs\API-1.2.0.md') -Destination $docs
Copy-Item -LiteralPath (Join-Path $repoRoot 'docs\MCP-TOOLS.md') -Destination $docs
$protocol = [IO.File]::ReadAllText((Join-Path $repoRoot 'PROTOCOL.md')).Replace('](docs/','](')
[IO.File]::WriteAllText((Join-Path $docs 'PROTOCOL.md'),$protocol,[Text.UTF8Encoding]::new($false))
Copy-Item (Join-Path $repoRoot 'docs\CONTROL-1.2.0.md') -Destination $docs
Copy-Item (Join-Path $repoRoot 'docs\INPUT-1.1.0.md') -Destination $docs
Copy-Item (Join-Path $repoRoot 'docs\CODE-1.1.0.md') -Destination $docs
# Preserve the upstream archive intact. Only the opt-in code workspace extracts it.
$archiveName = 't3-0.1.18-win32-x64.zip'
$t3Hash = 'BEB0551CC980EA54C04901D3F4266510EFA307D27B03FD7F8048A7A41784D26E'
$componentDir = Join-Path $stageDir 'Modules'
New-Item -ItemType Directory -Path $componentDir -Force | Out-Null
if($ReuseMediaBase){
    $graphics=Join-Path $componentDir 'Graphics'
    New-Item -ItemType Directory -Path $graphics | Out-Null
    $catalog=[IO.File]::ReadAllText((Join-Path $ReuseMediaBase 'Modules\Graphics\catalog.json'))
    foreach($e in ($catalog | ConvertFrom-Json)){
        $src=Join-Path $repoRoot ('artifacts\release\1.4.0-github\'+$e.archive)
        if((Get-FileHash -LiteralPath $src).Hash -ne $e.digest){throw 'Graphics payload mismatch.'}
        $new=$e.archive.Replace('1.4.0',$version)
        if(!(Test-Path -LiteralPath (Join-Path $OutputRoot $new))){Copy-Item $src (Join-Path $OutputRoot $new)}
    }
    [IO.File]::WriteAllText((Join-Path $graphics 'catalog.json'),$catalog.Replace('CageUGC-1.4.0-','CageUGC-'+$version+'-'))
} else {
& (Join-Path $PSScriptRoot 'Build-Splat.ps1') -Destination (Join-Path $componentDir 'Graphics') -WorkRoot ([string]$env:CAGE_SPLAT_BUILD) -OutputRoot $OutputRoot -Package $packageName
}
$examples = Join-Path $stageDir 'Examples'
New-Item -ItemType Directory -Path $examples -Force | Out-Null
foreach ($tool in @('cage-client.cjs','cage_client.py','canvas-helper.cjs','canvas-stdio.json','canvas-rest.json','canvas-mcp-http.json')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "extensions\$tool") -Destination $examples -Force
}
$studio = Join-Path $componentDir 'Studio'
[void][IO.Directory]::CreateDirectory($studio)
$archive = Join-Path $studio $archiveName
$cache = if ($env:CAGE_T3_ARCHIVE) { $env:CAGE_T3_ARCHIVE } else { Join-Path $repoRoot "artifacts\t3-110\$archiveName" }
if (Test-Path -LiteralPath $cache) {
    Copy-Item -LiteralPath $cache -Destination $archive
} else {
    Invoke-WebRequest -Uri "https://github.com/pingdotgg/t3code/releases/download/v0.1.18/$archiveName" -OutFile $archive -MaximumRetryCount 2
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne $t3Hash) { throw 'T3 Code SHA-256 mismatch' }
Copy-Item (Join-Path $repoRoot 'docs\AUDIO-0.8.1.md') -Destination $docs
$stageTools = Join-Path $stageDir 'Tools'
New-Item -ItemType Directory -Force -Path $stageTools | Out-Null
Copy-Item (Join-Path $repoRoot 'tools\mcp-scripts\basic-ops.cjs') -Destination $stageTools -Force
Copy-Item (Join-Path $repoRoot 'tools\mcp-scripts\mcp-client.cjs') -Destination $stageTools -Force
Copy-Item (Join-Path $repoRoot 'licenses') -Destination (Join-Path $stageDir 'Licenses') -Recurse -Force
Copy-Item (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $stageDir 'LICENSE') -Force
Copy-Item (Join-Path $repoRoot 'THIRD-PARTY-NOTICES.md') -Destination (Join-Path $stageDir 'THIRD-PARTY-NOTICES.md') -Force

$packages=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $HOME '.nuget\packages'}
foreach($item in @('sipsorcery\10.0.24\LICENSE.md','sipsorcerymedia.abstractions\10.0.24\LICENSE.md','concentus\2.2.3\LICENSE')){
    Copy-PackageFile (Join-Path $packages $item) ('Licenses\'+($item.Replace('\','-'))+'.txt')
}
if($env:CageMediaDir){
    $mediaExe=Join-Path $stageDir 'Runtime\Media\ffmpeg.exe'
    if((Get-FileHash $mediaExe).Hash -ne 'F67121C0994435311151BB4A04F715EE91401AD96F9F5FBDB614FFC66663683C'){throw 'Unexpected media binary'}
    Copy-PackageFile (Join-Path $env:CageMediaDir '..\LICENSE.txt') 'Licenses\FFmpeg-LGPL.txt'
}
# Verify the original Apache-2.0 model files before packaging them.
$models = @{
    det = '4D97C44A20D30A81AAD087D6A396B08F786C4635742AFC391F6621F5C6AE78AE'
    rec = '5825FC7EBF84AE7A412BE049820B4D86D77620F204A041697B0494669B1742C5'
}
foreach ($key in $models.Keys) {
    $model = Join-Path $stageDir ("Resources/OcrModels/ch_PP-OCRv5_" + $key + "_mobile.onnx")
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
    'examples\canvas-helper.cjs','examples\cage-client.cjs','examples\cage_client.py','Documentation\API-1.2.0.md','Documentation\MCP-TOOLS.md',
    'Runtime\Microsoft.AspNetCore.Server.Kestrel.Core.dll','Modules\Graphics\catalog.json',
    'CageUGC.exe', 'CageUGC.Mcp.exe','Modules\Compute\CageUGC.Compute.dll','Modules\Vision\CageUGC.Ocr.exe', 'Modules\Speech\CageUGC.Voice.exe', 'Modules\Capture\CageUGC.Capture.dll', 'Resources\Workflows.json',
    'README.md', 'Documentation\CONTROL-1.2.0.md', 'Documentation\INPUT-1.1.0.md', 'Documentation\AUDIO-0.8.1.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md', '使用声明.md',
    'Documentation\CODE-1.1.0.md', 'Modules\Studio\t3-0.1.18-win32-x64.zip', 'licenses\T3-Code-MIT.txt',
    'Runtime\onnxruntime.dll', 'Runtime\Microsoft.ML.OnnxRuntime.dll', 'licenses\ONNXRuntime-MIT.txt',
    'licenses\RapidOCR-Apache-2.0.txt', 'licenses\RapidOCR-MODEL-LICENSES.md',
    'Runtime\Microsoft.Web.WebView2.Wpf.dll', 'Runtime\Microsoft.Web.WebView2.Core.dll', 'Runtime\WebView2Loader.dll',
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
    $pkgNative = Join-Path $stageDir 'Modules\Capture\CageUGC.Capture.dll'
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

if($UpdateMode -eq 'Modular'){
    & (Join-Path $PSScriptRoot 'New-Modules.ps1') -StageDir $stageDir -OutputRoot $OutputRoot
}
Write-Host "Verified staged payload: $stageDir"

$summary = [ordered]@{
    version = $version
    productVersion = $productVersion
    package = $zipPath
    sha256 = $hash
    files = @($fileEntries).Count
} | ConvertTo-Json -Compress
Write-Host $summary
