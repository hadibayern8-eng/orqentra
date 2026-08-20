<#
.SYNOPSIS
    Test double reproducing the exact process shape that caused the live orphan bug: a "wrapper"
    that launches an INDEPENDENT grandchild (via Start-Process, so it does not share the wrapper's
    lifetime) to bind -Port, then the wrapper itself just sleeps.

.DESCRIPTION
    Real IAM/API startup does not call Start-Process internally - run-iam-local.ps1 execs
    node/dotnet as a plain attached child, yet that child was observed to survive the wrapper's
    termination anyway (see scripts/lib/process-manager.ps1 header for the live forensics). This
    script does not need to reproduce THAT specific unexplained Windows mechanism; it only needs to
    produce the same externally observable condition - wrapper dies, the actual port owner does not
    - so scripts/test-process-manager.ps1 can prove Start-ManagedProcess / Stop-ManagedProcess
    handle it correctly. Start-Process without -Wait is a reliable, well-defined way to get that
    condition on demand.
#>
param(
    [Parameter(Mandatory)][int]$Port,
    [int]$WrapperLifetimeSeconds = 60
)

$listenerScript = Join-Path $PSScriptRoot 'stub-tcp-listener.ps1'
Start-Process -FilePath 'powershell.exe' `
    -ArgumentList @('-NoProfile', '-File', $listenerScript, '-Port', $Port) `
    -WindowStyle Hidden | Out-Null

Start-Sleep -Seconds $WrapperLifetimeSeconds
