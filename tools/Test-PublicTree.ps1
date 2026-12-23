# Scan files for personal paths, account IDs, machine names, tokens and forbidden artifacts.
# ASCII-only so it runs reliably under Windows PowerShell 5.1 and pwsh 7.
[CmdletBinding()]
param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$TargetPath = '',
    [string[]]$IncludeFiles = @(),
    [switch]$TrackedOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$OutputEncoding = [Text.UTF8Encoding]::new()

$errors = [System.Collections.Generic.List[string]]::new()
$RepoRoot = [IO.Path]::GetFullPath($RepoRoot)

function Add-Issue([string]$message) { $script:errors.Add($message) }

$files = @()
if ($IncludeFiles.Count -gt 0) {
    foreach ($rel in $IncludeFiles) {
        $full = Join-Path $RepoRoot ($rel -replace '/', '\')
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
            Add-Issue "Expected public file missing on disk: $rel"
        } else {
            $files += Get-Item -LiteralPath $full
        }
    }
} elseif ($TargetPath) {
    $scanRoot = [IO.Path]::GetFullPath($TargetPath)
    $files = @(Get-ChildItem -LiteralPath $scanRoot -Recurse -File -Force)
} elseif ($TrackedOnly) {
    $tracked = @(& git -C $RepoRoot -c core.quotepath=false ls-files)
    if ($LASTEXITCODE -ne 0) { throw 'git ls-files failed; run inside a git repository or pass -IncludeFiles / -TargetPath.' }
    foreach ($rel in $tracked) {
        $full = Join-Path $RepoRoot ($rel -replace '/', '\')
        if (Test-Path -LiteralPath $full -PathType Leaf) {
            $files += Get-Item -LiteralPath $full
        } else {
            Add-Issue "Tracked file missing on disk: $rel"
        }
    }
} else {
    $files = @(Get-ChildItem -LiteralPath $RepoRoot -Recurse -File -Force | Where-Object {
        $rel = $_.FullName.Substring($RepoRoot.Length).TrimStart('\', '/')
        $rel -notmatch '(^|[\\/])(\.git|\.tmp|release|artifacts|evidence)([\\/]|$)' -and
        $rel -notmatch '(^|[\\/])(bin|obj)([\\/]|$)' -and
        $rel -ne 'src\CageUGC\Assets\QxWindowCapture.dll'
    })
}

$textExtensions = @('.cs', '.xaml', '.md', '.json', '.cmd', '.ps1', '.py', '.cjs', '.mjs', '.js', '.yml', '.yaml', '.txt', '.csproj', '.manifest', '.xml', '.props', '.targets', '.sln')

# Build marker patterns from fragments so the scanner itself never embeds raw markers as contiguous literals.
$localUser = 'ev' + 'efl'
$localPc = 'VIL' + 'YA'
$historicalUid = '342' + '147' + '023'
$octet = '(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)'
$hostOctet = '(?:25[0-4]|2[0-4]\d|1\d\d|[1-9]\d?)'
$patterns = [ordered]@{
    KnownPersonalMarker  = "(?i)(\b$localUser\b|\b$localPc\b|$historicalUid|C:[\\/]Users[\\/])"
    ExplicitUid          = '(?i)\bUID\b[^\r\n]{0,25}\d{7,}'
    WindowsBackslashPath = '(?<![A-Za-z0-9])[A-Za-z]:\\[^\s"''<>|*?]+'
    WindowsForwardPath   = '(?<![A-Za-z0-9:/])[A-Za-z]:/(?!/)[^\s"''<>|*?]+'
    TokenOrKey           = 'gh[pousr]_[A-Za-z0-9]{20,}|sk-[A-Za-z0-9]{20,}|AKIA[0-9A-Z]{16}|-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----'
    BearerToken          = '(?i)\bBearer\s+[A-Za-z0-9._~+/=-]{24,}'
    PrivateIpv4          = "(?<![\d.])(?:192\.168\.$octet|172\.(?:1[6-9]|2\d|3[01])\.$octet|10\.$octet\.$octet)\.$hostOctet(?![\d.])"
}

foreach ($file in $files) {
    $base = if ($TargetPath) { [IO.Path]::GetFullPath($TargetPath) } else { $RepoRoot }
    $rel = $file.FullName.Substring($base.Length).TrimStart('\', '/').Replace('\', '/')
    $name = $file.Name

    if ($rel -match '(^|/)Data(/|$)') { Add-Issue "Runtime Data directory included: $rel" }
    if ($name -match '^(?i)settings\.json') { Add-Issue "Local settings file included: $rel" }
    if ($name -match '(?i)\.(pcap|pcapng)(\.zip)?$' -or $name -match '^(?i)CageUGC-.*-MCP\.json$') {
        Add-Issue "Capture or local MCP config file included: $rel"
    }

    if (-not $TargetPath) {
        if ($rel -match '(^|/)(\.git|bin|obj|\.tmp|release|artifacts|evidence)(/|$)' -or $rel -match '/研究(/|$)' -or $rel -like '研究/*') {
            Add-Issue "Local or build folder included in source tree: $rel"
        }
        if ($name -match '(?i)\.(exe|dll|zip|7z|rar|tar|gz|xz)$') {
            Add-Issue "Binary archive/executable must not be committed to public source tree: $rel"
        }
        if ($rel -eq 'src/CageUGC/Assets/QxWindowCapture.dll') {
            Add-Issue 'Prebuilt QxWindowCapture.dll must not be committed; it is built from src/QxWindowCapture/WindowCapture.cpp'
        }
    }

    $ext = $file.Extension.ToLowerInvariant()
    $isText = ($textExtensions -contains $ext) -or ($name -in @('LICENSE', '.gitignore', '.gitattributes'))
    if ($isText -and $file.Length -lt 4MB) {
        $content = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8
        if ($null -ne $content) {
            foreach ($kv in $patterns.GetEnumerator()) {
                foreach ($m in [regex]::Matches($content, $kv.Value)) {
                    if ($kv.Key -eq 'PrivateIpv4') {
                        $lineStart = $content.LastIndexOf("`n", $m.Index)
                        if ($lineStart -lt 0) { $lineStart = 0 } else { $lineStart++ }
                        $prefix = $content.Substring($lineStart, $m.Index - $lineStart)
                        if ($prefix -match '(?i)(assemblyVersion|fileVersion|"version")\s*:\s*"') { continue }
                    }
                    $line = ($content.Substring(0, $m.Index) -split "`n").Count
                    $snippet = if ($m.Value.Length -gt 60) { $m.Value.Substring(0, 60) } else { $m.Value }
                    Add-Issue ("{0} in {1} line {2}: {3}" -f $kv.Key, $rel, $line, $snippet)
                }
            }
        }
    }
}

if ($errors.Count -gt 0) {
    foreach ($e in $errors) { Write-Host ("FAIL: " + $e) }
    throw ("Public tree hygiene check failed with {0} issue(s)." -f $errors.Count)
}

Write-Host ("Public tree hygiene check passed ({0} files scanned)." -f $files.Count)
return
