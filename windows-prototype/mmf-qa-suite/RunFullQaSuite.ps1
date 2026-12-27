# RunFullQaSuite.ps1 -- Session 1 interactive orchestrator for MMF Virtual Mouse + E2E QA Suites 1-6.
# Run in Session 1 (e.g. via interactive scheduled task \MmfLuxRun as user 'lux'), NOT Session 0!
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File .\RunFullQaSuite.ps1 [-Suite All|1|2|3|4|5|6|Shipping] [-SkipSmoke] [-InstallerExe <path>]
param(
    [ValidateSet('All','1','2','3','4','5','6','Gui','Scroll','Buttons','RealWorld','Fork','ForkParity','Shipping')]
    [string]$Suite = 'All',
    [switch]$SkipSmoke,
    [string]$ReportPath   = 'C:\mmf-win-proto\qa_report.json',
    [string]$BridgeDir    = 'C:\mmf-win-proto\mmf-win-bridge',
    [string]$InstallerExe = '',
    [string]$LogPath      = 'C:\mmf-win-proto\qa_suite_run.log'
)
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $dir

$sessId = (Get-Process -Id $PID).SessionId
$user   = [Security.Principal.WindowsIdentity]::GetCurrent().Name
Write-Host ("=== MMF Full QA Suite | Session={0} User={1} Suite={2} ===" -f $sessId, $user, $Suite)
if ($sessId -eq 0) {
    throw 'Session 0 detected! UIA/GUI/Input E2E tests MUST run in interactive Session 1 (e.g. via \MmfLuxRun scheduled task).'
}

$smokeExe  = Join-Path $dir 'MmfVhfMouseSmoke.exe'
$runnerExe = Join-Path $dir 'MmfQaRunner.exe'
if (-not (Test-Path $smokeExe) -or -not (Test-Path $runnerExe)) {
    Write-Host 'QA binaries missing; running build_qa.ps1 first...'
    & (Join-Path $dir 'build_qa.ps1')
}

$logDir = Split-Path -Parent $LogPath
if ($logDir -and -not (Test-Path $logDir)) { New-Item -ItemType Directory -Force -Path $logDir | Out-Null }
if (Test-Path $LogPath) { Remove-Item $LogPath -Force }

function LogLine([string]$line) {
    $ts = '[{0:HH:mm:ss.fff}] {1}' -f (Get-Date), $line
    Add-Content -Path $LogPath -Value $ts
    Write-Host $ts
}

# Step 1: Day-0 Virtual Mouse Driver Smoke Gate
if (-not $SkipSmoke) {
    LogLine '--- Step 1: Running MmfVhfMouseSmoke.exe (Day-0 driver gate) ---'
    $smokeOut = & $smokeExe 2>&1 | Out-String
    $smokeExit = $LASTEXITCODE
    foreach ($ln in ($smokeOut -split "`r?`n")) {
        if ($ln.Trim().Length -gt 0) { LogLine $ln }
    }
    if ($smokeExit -ne 0) {
        LogLine ("SMOKE GATE FAILED (exit={0}) - aborting Suites 1-3." -f $smokeExit)
        exit $smokeExit
    }
    LogLine 'SMOKE GATE PASSED'
} else {
    LogLine 'Skipping MmfVhfMouseSmoke.exe (-SkipSmoke specified).'
}

# Step 2: Execute MmfQaRunner.exe (Suites 1..6 with automatic backup/restore)
$runnerArgs = @('--suite', $Suite, '--report', $ReportPath, '--bridge-dir', $BridgeDir)
if (-not [string]::IsNullOrWhiteSpace($InstallerExe)) {
    $runnerArgs += @('--installer-exe', $InstallerExe)
}
LogLine ("--- Step 2: Running MmfQaRunner.exe {0} ---" -f ($runnerArgs -join ' '))
& $runnerExe @runnerArgs 2>&1 | ForEach-Object {
    LogLine $_.ToString()
}
$runnerExit = $LASTEXITCODE

# Step 3: Print concise report table
if (Test-Path $ReportPath) {
    $rep = Get-Content -Path $ReportPath -Raw | ConvertFrom-Json
    LogLine '=== QA REPORT SUMMARY ==='
    LogLine ("Passed={0} Failed={1} Skipped={2} Total={3} ConfigBackupVerified={4}" -f `
        $rep.passed, $rep.failed, $rep.skipped, $rep.total, $rep.configBackupVerified)
    foreach ($t in $rep.tests) {
        LogLine ("  [{0,-4}] {1} {2} ({3}ms) - {4}" -f $t.status, $t.suite, $t.id, $t.durationMs, $t.details)
    }
}

LogLine ("QA_SUITE_DONE exit={0}" -f $runnerExit)
exit $runnerExit
