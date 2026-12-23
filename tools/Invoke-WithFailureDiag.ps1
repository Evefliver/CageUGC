# SPDX-License-Identifier: LicenseRef-MITNC-1.0
# Copyright (c) 2026 Evefliver
# Runs a PowerShell step script in an isolated child process and, only on failure,
# posts a short tail of the error log as public commit statuses for unauthenticated triage.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-z0-9-]{1,24}$')]
    [string]$Label,

    [Parameter(Mandatory = $true)]
    [string]$ScriptFile,

    [string]$CommitSha
)

$ErrorActionPreference = 'Continue'
$PSNativeCommandUseErrorActionPreference = $false

$tempRoot = $env:RUNNER_TEMP
if ([string]::IsNullOrWhiteSpace($tempRoot)) { $tempRoot = [IO.Path]::GetTempPath() }
$tag = [guid]::NewGuid().ToString('N')
$outFile = Join-Path $tempRoot "cage-diag-$Label-$tag.out.log"
$errFile = Join-Path $tempRoot "cage-diag-$Label-$tag.err.log"

$proc = Start-Process -FilePath 'pwsh' -ArgumentList @(
    '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $ScriptFile
) -RedirectStandardOutput $outFile -RedirectStandardError $errFile -PassThru -Wait -NoNewWindow

$outLines = @()
$errLines = @()
if (Test-Path -LiteralPath $outFile) { $outLines = @(Get-Content -LiteralPath $outFile -ErrorAction SilentlyContinue) }
if (Test-Path -LiteralPath $errFile) { $errLines = @(Get-Content -LiteralPath $errFile -ErrorAction SilentlyContinue) }

foreach ($l in $outLines) { [Console]::Out.WriteLine($l) }
foreach ($l in $errLines) { [Console]::Error.WriteLine($l) }

$code = $proc.ExitCode
if ($null -eq $code) { $code = 1 }

if ($code -ne 0) {
    $nonEmptyOut = @($outLines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Last 30)
    $nonEmptyErr = @($errLines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Last 80)
    $combined = @($nonEmptyErr + $nonEmptyOut) -join ' | '
    $combined = ($combined -replace '[\x00-\x1F]+', ' ')
    $combined = ($combined -replace 'gh[ps]_[A-Za-z0-9_]+', '[redacted]')
    $combined = ($combined -replace 'Bearer\s+[A-Za-z0-9._-]+', 'Bearer [redacted]')
    if ([string]::IsNullOrWhiteSpace($combined)) { $combined = "Step failed with exit code $code (no diagnostic output captured)" }

    $sha = if (-not [string]::IsNullOrWhiteSpace($CommitSha)) { $CommitSha } else { $env:GITHUB_SHA }
    $repo = $env:GITHUB_REPOSITORY
    $token = $env:GH_TOKEN
    if (-not [string]::IsNullOrWhiteSpace($sha) -and -not [string]::IsNullOrWhiteSpace($repo) -and -not [string]::IsNullOrWhiteSpace($token)) {
        $headers = @{
            Authorization      = "Bearer $token"
            Accept             = 'application/vnd.github+json'
            'X-GitHub-Api-Version' = '2022-11-28'
            'User-Agent'       = 'CageUGC-CI-Diag'
        }
        $targetUrl = "$env:GITHUB_SERVER_URL/$repo/actions/runs/$env:GITHUB_RUN_ID"
        $maxChunks = [Math]::Min(12, [Math]::Ceiling($combined.Length / 125))
        for ($i = 0; $i -lt $maxChunks; $i++) {
            $start = $i * 125
            $len = [Math]::Min(125, $combined.Length - $start)
            $chunk = $combined.Substring($start, $len)
            $ctx = "ci-diag/{0}/{1}" -f $Label, ($i + 1)
            try {
                $body = @{ state = 'failure'; context = $ctx; description = $chunk; target_url = $targetUrl } | ConvertTo-Json -Compress
                $null = Invoke-RestMethod -Method Post -Uri "https://api.github.com/repos/$repo/statuses/$sha" -Headers $headers -Body $body -ContentType 'application/json' -TimeoutSec 20 -ErrorAction Stop
            } catch {
                [Console]::Error.WriteLine("Warning: failed to post failure status chunk $($i + 1): $($_.Exception.Message)")
            }
        }
    } else {
        [Console]::Error.WriteLine('Failure status reporting skipped: GH_TOKEN, GITHUB_REPOSITORY, or commit SHA unavailable.')
    }
}

exit $code