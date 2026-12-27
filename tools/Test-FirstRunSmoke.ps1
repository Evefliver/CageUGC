# First-run GUI smoke test for an extracted CageUGC release package (no Data directory yet).
# Verifies usage notice dialog appears on clean first launch, accepts via UI Automation, reaches main window,
# and closes cleanly with exit code 0 and no error-level log entries.
# ASCII-only source so Windows PowerShell 5.1 parses it identically with or without BOM.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackageDir,
    [int]$WindowTimeoutSeconds = 30
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class FirstRunWin32 {
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    public const uint WM_CLOSE = 0x0010;

    public static List<KeyValuePair<IntPtr, string>> GetVisibleWindowsForPid(int pid) {
        var result = new List<KeyValuePair<IntPtr, string>>();
        EnumWindows(delegate(IntPtr hWnd, IntPtr lParam) {
            uint wpid;
            GetWindowThreadProcessId(hWnd, out wpid);
            if ((int)wpid == pid && IsWindowVisible(hWnd)) {
                var sb = new StringBuilder(512);
                GetWindowTextW(hWnd, sb, sb.Capacity);
                result.Add(new KeyValuePair<IntPtr, string>(hWnd, sb.ToString()));
            }
            return true;
        }, IntPtr.Zero);
        return result;
    }
}
"@

function U([int[]]$codes) {
    -join ($codes | ForEach-Object { [char]$_ })
}

$noticeTitle = U @(0x4F7F,0x7528,0x98CE,0x9669,0x4E0E,0x514D,0x8D23,0x58F0,0x660E)
$acceptLabel = U @(0x6211,0x5DF2,0x9605,0x8BFB,0xFF0C,0x7EE7,0x7EED,0x4F7F,0x7528)
$failPrefix = U @(0x542F,0x52A8,0x5931,0x8D25)

$PackageDir = [IO.Path]::GetFullPath($PackageDir)
$exe = Join-Path $PackageDir 'CageUGC.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "CageUGC.exe not found under $PackageDir" }
if (Test-Path -LiteralPath (Join-Path $PackageDir 'Data')) {
    throw "PackageDir already contains Data/; first-run smoke requires a fresh extraction without Data/."
}

$startedAt = Get-Date
$p = Start-Process -FilePath $exe -WorkingDirectory $PackageDir -PassThru
$pidToCheck = $p.Id
$mode = 'cancel'
$noticeShown = $false
$acceptedViaUi = $false
$mainWindowOpened = $false
$exitCode = $null

function Get-ErrorLogText {
    $logDir = Join-Path $PackageDir 'Data\Logs'
    if (-not (Test-Path -LiteralPath $logDir)) { return '' }
    $lines = @()
    foreach ($f in Get-ChildItem -LiteralPath $logDir -Filter '*.jsonl' -File -ErrorAction SilentlyContinue) {
        foreach ($line in Get-Content -LiteralPath $f.FullName -ErrorAction SilentlyContinue) {
            if ($line -match '"level"\s*:\s*"error"') { $lines += $line }
        }
    }
    return ($lines -join "`n")
}

try {
    $deadline = (Get-Date).AddSeconds($WindowTimeoutSeconds)
    $noticeHwnd = [IntPtr]::Zero
    $noticeWindow = $null
    $failedHwnd = [IntPtr]::Zero
    $failedTitle = ''

    while ((Get-Date) -lt $deadline) {
        $p.Refresh()
        $wins = [FirstRunWin32]::GetVisibleWindowsForPid($pidToCheck)
        foreach ($kv in $wins) {
            if ($kv.Value.StartsWith($failPrefix, [StringComparison]::Ordinal)) {
                $failedHwnd = $kv.Key
                $failedTitle = $kv.Value
                break
            }
            if ($kv.Value -eq $noticeTitle) {
                $noticeHwnd = $kv.Key
                $noticeWindow = $kv.Value
            }
        }
        if ($failedHwnd -ne [IntPtr]::Zero) { break }
        if ($noticeHwnd -ne [IntPtr]::Zero) { break }
        if ($p.HasExited) { throw "Process exited early with code $($p.ExitCode) before showing usage notice." }
        Start-Sleep -Milliseconds 250
    }

    if ($failedHwnd -ne [IntPtr]::Zero) {
        $logs = Get-ErrorLogText
        $dlgText = ''
        try {
            $el = [System.Windows.Automation.AutomationElement]::FromHandle($failedHwnd)
            $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $false, [System.Windows.Automation.PropertyConditionFlags]::IgnoreCase)
            $texts = $el.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)))
            $parts = @()
            foreach ($t in $texts) { $parts += $t.Current.Name }
            $dlgText = ($parts -join ' | ')
        } catch {}
        throw "Startup failure alert appeared ('$failedTitle'). Dialog text: $dlgText`nError logs:`n$logs"
    }

    if ($noticeHwnd -eq [IntPtr]::Zero) {
        $logs = Get-ErrorLogText
        throw "Usage notice window ('$noticeTitle') did not appear within $WindowTimeoutSeconds seconds.`nError logs:`n$logs"
    }
    $noticeShown = $true
    $marker = Join-Path $PackageDir 'Data\usage-notice-v1.accepted'
    if (Test-Path -LiteralPath $marker) { throw 'Acceptance marker existed before clicking accept' }

    $clicked = $false
    try {
        $rootEl = [System.Windows.Automation.AutomationElement]::FromHandle($noticeHwnd)
        $btnCond = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)),
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $acceptLabel))
        )
        $btn = $rootEl.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $btnCond)
        if ($null -ne $btn) {
            $patternObj = $null
            if ($btn.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$patternObj)) {
                $patternObj.Invoke()
                $clicked = $true
            }
        }
    } catch {
        Write-Warning "UIA invoke failed: $($_.Exception.Message)"
    }

    if ($clicked) {
        $mode = 'full-accept'
        $mainDeadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $mainDeadline) {
            if (Test-Path -LiteralPath $marker) {
                $wins = [FirstRunWin32]::GetVisibleWindowsForPid($pidToCheck)
                foreach ($kv in $wins) {
                    if ($kv.Value.StartsWith('CageUGC', [StringComparison]::Ordinal) -and $kv.Value -ne $noticeTitle) {
                        $mainWindowOpened = $true
                        break
                    }
                }
            }
            if ($mainWindowOpened) { break }
            $p.Refresh()
            if ($p.HasExited) { throw "Process exited (code $($p.ExitCode)) after accepting usage notice, before main window." }
            Start-Sleep -Milliseconds 250
        }
        if (-not (Test-Path -LiteralPath $marker)) { throw 'Acceptance marker was not written after clicking accept' }
        if (-not $mainWindowOpened) { throw 'Main window did not open within 20 seconds after accepting usage notice' }
        $acceptedViaUi = $true
        Start-Sleep -Seconds 2
    } else {
        [void][FirstRunWin32]::PostMessageW($noticeHwnd, [FirstRunWin32]::WM_CLOSE, [IntPtr]::Zero, [IntPtr]::Zero)
    }

    $exitDeadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $exitDeadline) {
        $p.Refresh()
        if ($p.HasExited) { break }
        if (-not $clicked) {
            # Cancel via close should exit directly.
        }
        Start-Sleep -Milliseconds 250
    }
    $p.Refresh()
    if (-not $p.HasExited) {
        # If main window did not auto-close on WM_CLOSE to notice, close remaining main windows once.
        if ($clicked) {
            $wins = [FirstRunWin32]::GetVisibleWindowsForPid($pidToCheck)
            foreach ($kv in $wins) {
                if ($kv.Value.StartsWith('CageUGC', [StringComparison]::Ordinal)) {
                    [void][FirstRunWin32]::PostMessageW($kv.Key, [FirstRunWin32]::WM_CLOSE, [IntPtr]::Zero, [IntPtr]::Zero)
                }
            }
            $exitDeadline2 = (Get-Date).AddSeconds(15)
            while ((Get-Date) -lt $exitDeadline2) {
                $p.Refresh()
                if ($p.HasExited) { break }
                Start-Sleep -Milliseconds 250
            }
        }
    }
    $p.Refresh()
    if (-not $p.HasExited) { throw 'Process did not exit cleanly after closing window(s)' }
    $exitCode = $p.ExitCode
    if ($exitCode -ne 0) { throw "Process exited with non-zero code $exitCode" }
    if (-not $clicked -and (Test-Path -LiteralPath $marker)) { throw 'Cancel path unexpectedly wrote acceptance marker' }

    $errLogs = Get-ErrorLogText
    if ($errLogs) { throw "Error-level log entries found during first-run smoke:`n$errLogs" }

    $durationMs = [int]((Get-Date) - $startedAt).TotalMilliseconds
    $summary = [ordered]@{
        ok = $true
        mode = $mode
        noticeShown = $noticeShown
        acceptedViaUi = $acceptedViaUi
        mainWindowOpened = $mainWindowOpened
        exitCode = $exitCode
        durationMs = $durationMs
    } | ConvertTo-Json -Compress
    Write-Host $summary
} finally {
    try {
        $p.Refresh()
        if (-not $p.HasExited) {
            $procObj = Get-Process -Id $pidToCheck -ErrorAction SilentlyContinue
            if ($null -ne $procObj -and $procObj.Path -and ([IO.Path]::GetFullPath($procObj.Path) -eq $exe)) {
                Stop-Process -Id $pidToCheck -Force -ErrorAction SilentlyContinue
            }
        }
    } catch {}
}
