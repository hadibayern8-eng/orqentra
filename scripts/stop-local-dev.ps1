<#
.SYNOPSIS
    Stops the IAM, API and frontend services started by scripts/start-local-dev.ps1.

.DESCRIPTION
    Companion to start-local-dev.ps1. For each managed service (iam, api, frontend) this:
      1. terminates the ACTUAL service process - the real node/dotnet/vite listener on the
         service's canonical port, not merely the PowerShell wrapper Start-Process happened to
         spawn (and, if different and still alive, the wrapper too),
      2. waits for the port to actually stop answering,
      3. PROVES the port is free before declaring success - a live smoke test found that
         Stop-Process succeeding on a tracked PID does not, by itself, mean the port is free: the
         wrapper's own child can survive the wrapper's termination and keep the port bound. This
         script never reports "not running" while the canonical port still answers, per
         scripts/lib/process-manager.ps1's Stop-ManagedProcess.

    This is NOT a graceful shutdown. Neither IAM nor the API currently traps a shutdown signal to
    flush state or clean up, so Stop-Process here is not a regression relative to closing the old
    foreground windows, but it must not be described as equivalent to Ctrl+C. If either service
    later gains an explicit graceful-shutdown hook, this script should be revisited then.

    Docker infrastructure (Postgres, Redis, Vault, Kafka, ClickHouse, the pipeline services) is
    NOT touched by this script. It only manages the three services start-local-dev.ps1 launched.

.PARAMETER Force
    Passed through to Stop-Process for every managed service. Default is a plain termination
    request; only pass this when you specifically want it. Even with -Force, the port-free proof
    below still runs - forcing changes how termination is requested, not whether success is
    verified.

.EXAMPLE
    .\scripts\stop-local-dev.ps1
    .\scripts\stop-local-dev.ps1 -Force
#>
[CmdletBinding()]
param(
    [string]$LogDir,
    [switch]$Force,
    [int]$TimeoutSeconds = 15,

    [ValidateRange(1, 65535)] [int]$IamPort      = 3101,
    [ValidateRange(1, 65535)] [int]$ApiPort      = 5000,
    [ValidateRange(1, 65535)] [int]$FrontendPort = 5174
)

$RepoRoot = Split-Path -Parent $PSScriptRoot
if (-not $LogDir) { $LogDir = Join-Path $RepoRoot 'logs\local-dev' }

. (Join-Path $PSScriptRoot 'lib\process-manager.ps1')

Write-Host ''
Write-Host '=== Stopping Orqentra local development services ===' -ForegroundColor Cyan
Write-Host ''

# Reverse start order. Each entry names the service AND its canonical port - Stop-ManagedProcess
# is port-authoritative throughout, the same as Start-ManagedProcess.
$services = @(
    @{ Name = 'frontend'; Port = $FrontendPort }
    @{ Name = 'api';      Port = $ApiPort }
    @{ Name = 'iam';      Port = $IamPort }
)
$anyFailed = $false

foreach ($svc in $services) {
    $result = Stop-ManagedProcess -Name $svc.Name -Port $svc.Port -LogDir $LogDir -Force:$Force -TimeoutSeconds $TimeoutSeconds
    if ($result.AlreadyStopped) {
        Write-Host "  $($svc.Name) (:$($svc.Port)) : not running" -ForegroundColor DarkGray
    }
    elseif ($result.Stopped) {
        Write-Host "  $($svc.Name) (:$($svc.Port)) : stopped, port confirmed free" -ForegroundColor Green
    }
    else {
        Write-Host "  $($svc.Name) (:$($svc.Port)) : FAILED TO STOP - $($result.Message)" -ForegroundColor Red
        $anyFailed = $true
    }
}

Write-Host ''
if ($anyFailed) {
    Write-Host 'One or more services could not be confirmed stopped - their port is still answering.' -ForegroundColor Yellow
    Write-Host 'Re-run with -Force if intended, or stop the reported process directly.' -ForegroundColor Yellow
    exit 1
}
Write-Host 'Docker infrastructure was left running. Stop it separately if intended.'
Write-Host ''
exit 0
