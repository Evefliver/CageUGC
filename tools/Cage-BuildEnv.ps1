# Shared build environment helpers (ASCII-only for Windows PowerShell 5.1 compatibility).

function Initialize-CageOcrSdk {
    [CmdletBinding()]
    param()
    $programFilesX86 = ${env:ProgramFiles(x86)}
    if (-not $programFilesX86) { $programFilesX86 = $env:ProgramFiles }
    $metadataRoot = Join-Path $programFilesX86 'Windows Kits\10\UnionMetadata'

    if ($env:CageOcrSdkMetadata -and (Test-Path -LiteralPath $env:CageOcrSdkMetadata)) {
        return $env:CageOcrSdkVersion
    }
    if ($env:CageOcrSdkVersion) {
        $explicitWinmd = Join-Path $metadataRoot (Join-Path $env:CageOcrSdkVersion 'Windows.winmd')
        if (Test-Path -LiteralPath $explicitWinmd) { return $env:CageOcrSdkVersion }
    }
    if (-not (Test-Path -LiteralPath $metadataRoot)) {
        throw "Windows SDK UnionMetadata folder not found: $metadataRoot. Install the Windows 10/11 SDK workload."
    }
    $candidate = Get-ChildItem -LiteralPath $metadataRoot -Directory -Force |
        Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'Windows.winmd')) } |
        Sort-Object { [version]$_.Name } -Descending |
        Select-Object -First 1
    if ($null -eq $candidate) {
        throw "No usable Windows.winmd found under $metadataRoot. Install a Windows 10/11 SDK versioned metadata pack."
    }
    $env:CageOcrSdkVersion = $candidate.Name
    return $candidate.Name
}

function Get-CageVcVarsPath {
    [CmdletBinding()]
    param()
    $programFilesX86 = ${env:ProgramFiles(x86)}
    if (-not $programFilesX86) { $programFilesX86 = $env:ProgramFiles }
    $vswhere = Join-Path $programFilesX86 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) {
        $cmd = Get-Command vswhere.exe -ErrorAction SilentlyContinue
        if ($cmd) { $vswhere = $cmd.Source } else { throw 'vswhere.exe not found. Install Visual Studio Build Tools with the Desktop C++ workload.' }
    }
    $vsPath = (& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1)
    if ($vsPath) { $vsPath = ([string]$vsPath).Trim() }
    if (-not $vsPath) { throw 'No Visual Studio installation with MSVC x64 C++ tools was found.' }
    $vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvars64.bat'
    if (-not (Test-Path -LiteralPath $vcvars)) { throw "vcvars64.bat not found at $vcvars" }
    return $vcvars
}
