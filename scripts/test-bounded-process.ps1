<#
.SYNOPSIS
    HERMETIC self-test of scripts/lib/bounded-process.ps1 (S13-5): real exit codes, unknown never success, a timeout
    is a failure that kills the WHOLE process tree. No network, no docker.
#>
$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'lib\bounded-process.ps1')

$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
$ps = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-Command')

$zero = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList ($ps + 'exit 0') -TimeoutSeconds 60
Check 'exit 0 is success (known, not timed out)' ((Test-BoundedSuccess $zero) -and $zero.Known -and $zero.ExitCode -eq 0)

$seven = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList ($ps + 'exit 7') -TimeoutSeconds 60
Check 'exit 7 is reported as 7 and is not success' ($seven.ExitCode -eq 7 -and $seven.Known -and -not (Test-BoundedSuccess $seven))

$out = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList ($ps + '[Console]::Out.Write(''hello-out''); [Console]::Error.Write(''hello-err''); exit 0') -TimeoutSeconds 60
Check 'stdout and stderr are captured' ($out.StdOut -match 'hello-out' -and $out.StdErr -match 'hello-err')

$secret = 'secret-' + [guid]::NewGuid().ToString('N')
$envRun = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList ($ps + 'if ($env:ORQ_BOUNDED_TEST -eq $null) { exit 3 }; exit 0') -Environment @{ ORQ_BOUNDED_TEST = $secret } -TimeoutSeconds 60
Check 'environment reaches the child only' ((Test-BoundedSuccess $envRun) -and $null -eq $env:ORQ_BOUNDED_TEST)

# A parent that spawns a long-lived grandchild and then hangs: the bound must kill BOTH.
$marker = 'orqbounded' + [guid]::NewGuid().ToString('N').Substring(0, 12)
$hang = "Start-Process -FilePath powershell.exe -ArgumentList '-NoProfile','-Command','`$m=''$marker''; Start-Sleep 600' -WindowStyle Hidden; Start-Sleep 600"
$started = Get-Date
$t = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList ($ps + $hang) -TimeoutSeconds 5
Check 'a hung run times out within the bound' ($t.TimedOut -and ((Get-Date) - $started).TotalSeconds -lt 60)
Check 'a timeout is reported as FAILURE (124), never success' ($t.ExitCode -eq 124 -and -not (Test-BoundedSuccess $t))
Start-Sleep -Seconds 2
$left = @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -match $marker })
Check 'the WHOLE process tree is gone after a timeout (no orphaned grandchild)' ($left.Count -eq 0) "$($left.Count) left"
foreach ($l in $left) { Stop-Process -Id $l.ProcessId -Force -ErrorAction SilentlyContinue }

Check 'an unknown exit code is never success' (-not (Test-BoundedSuccess ([pscustomobject]@{ Known = $false; TimedOut = $false; ExitCode = 0 })))

Write-Host ''
if ($script:Fail -eq 0) { Write-Host "ALL $($script:Pass) BOUNDED-PROCESS CHECKS PASSED" -ForegroundColor Green } else { Write-Host "$($script:Fail) BOUNDED-PROCESS CHECKS FAILED" -ForegroundColor Red }
exit ([int]($script:Fail -gt 0))
