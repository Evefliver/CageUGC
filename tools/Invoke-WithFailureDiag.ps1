# SPDX-License-Identifier: LicenseRef-MITNC-1.0
# Copyright (c) 2026 Evefliver
# Runs a PowerShell step script with inherited live output, closed stdin, and a hard timeout.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-z0-9-]{1,24}$')]
    [string]$Label,

    [Parameter(Mandatory = $true)]
    [string]$ScriptFile,

    [int]$TimeoutSeconds = 1200
)

$ErrorActionPreference = 'Stop'

$hostCmd = Get-Command pwsh -ErrorAction SilentlyContinue
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = if ($hostCmd) { $hostCmd.Source } else { 'powershell.exe' }
$psi.Arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $ScriptFile + '"'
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
    Write-Host ("[$Label] Step timed out after $TimeoutSeconds seconds; killing process tree PID $($p.Id)")
    try { & taskkill.exe /PID $p.Id /T /F } catch {}
    Start-Sleep -Seconds 1
    exit 124
}

$p.WaitForExit()
$code = $p.ExitCode
if ($code -ne 0) { Write-Host ("[$Label] Child step failed with exit code $code") }
exit $code
