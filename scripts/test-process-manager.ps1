<#
.SYNOPSIS
    Tests for scripts/lib/process-manager.ps1's port-authoritative process management.

.DESCRIPTION
    process-manager.ps1 was rewritten after a live smoke test found that tracking a service by its
    wrapper PID is unsafe on Windows: a wrapper's own child can outlive the wrapper (Stop-Process on
    the wrapper does not cascade), leaving an untracked orphan that a later launch attempt's own
    readiness check mistakes for proof of a NEW, healthy instance. The fix tracks the process
    actually LISTENING on the service's port as the authoritative identity. Every test below drives
    that real API - REAL bound TCP ports, not merely processes that exist - since port ownership is
    now the thing under test, not process existence.

    Covered:
      1.  Start-ManagedProcess launches a process, binds the real port, and records both the
          wrapper PID and the (here, identical) service PID; stdout/stderr land in separate files
      2.  duplicate-start prevention: a second call for the same live generation reports
          AlreadyRunning and does not attempt a new launch
      3.  stale state handling: a state file whose recorded service instance has naturally exited
          is treated as stale and clearable, not as a running duplicate
      4.  Get-ManagedServiceStatus on a port nothing has ever used reports not-running, not-stale
      5.  Assert-PortClaimableForLaunch hard-refuses a launch when the port is held by a process
          with NO state file backing it at all (a bare stranger)
      6.  the exact live-bug shape: a wrapper spawns an INDEPENDENT grandchild that binds the port,
          only the wrapper is killed, the grandchild (and the state file, which names the
          grandchild) survives - the next Start-ManagedProcess call must recognise the SAME live
          generation (AlreadyRunning, WrapperProcessId=$null, no new process spawned), never a
          fabricated new launch
      7.  the historical bug shape precisely: same setup as (6), but the state file is ALSO lost
          (as the old buggy Stop-ManagedProcess used to do) while the grandchild survives - the next
          Start-ManagedProcess call must hard-refuse, naming the survivor's PID, and never return a
          fabricated Started=$true built on the survivor's still-answering port
      8.  full lifecycle: start -> stop -> port independently confirmed free -> state file gone ->
          start again -> genuinely NEW service/wrapper PIDs -> port answers again -> stop again ->
          third stop reports AlreadyStopped
      9.  no credential-shaped value appears in any state/log file this suite produces

    Exit code 0 = all passed, 1 = at least one failure.
#>

$ErrorActionPreference = 'Continue'

. (Join-Path $PSScriptRoot 'lib\process-manager.ps1')

$script:Pass = 0
$script:Fail = 0
function Check {
    param([string]$Name, [bool]$Condition, [string]$Detail)
    if ($Condition) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
function Section { param([string]$T) Write-Host "=== $T ===" -ForegroundColor Cyan }

$FixtureRoot = Join-Path ([IO.Path]::GetTempPath()) ("orq-procmgr-tests-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $FixtureRoot -Force | Out-Null
$TestSupportDir = Join-Path $PSScriptRoot 'test-support'
$DetachingWrapperScript = Join-Path $TestSupportDir 'stub-detaching-wrapper.ps1'
$ListenerScript = Join-Path $TestSupportDir 'stub-tcp-listener.ps1'

function New-LogDir { $d = Join-Path $FixtureRoot ([Guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path $d -Force | Out-Null; return $d }

# Finds a genuinely free port by asking the OS for an ephemeral one, rather than a hardcoded
# constant - avoids any collision with real dev ports (3101/5000/5174) or a leftover from a prior
# failed run. A tiny bind-then-release race is an accepted, standard risk for a local test port.
function Get-FreeTestPort {
    $l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $l.Start()
    $p = $l.LocalEndpoint.Port
    $l.Stop()
    return $p
}

# A single-tier "managed process" under test: one powershell.exe that IS both the wrapper Start-
# Process spawns AND the thing that binds -Port, writes stdout/stderr, then sleeps. Segments that
# must run in the CHILD process are single-quoted so $l/$deadline are not touched by this (parent)
# script; only Port/Seconds/StdoutText/StderrText are interpolated here.
function New-PortBoundSleeperArgs {
    param([Parameter(Mandatory)][int]$Port, [int]$Seconds = 30, [string]$StdoutText = 'out-line', [string]$StderrText = 'err-line')
    $cmd = '$l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, ' + $Port + '); ' +
        '$l.Start(); ' +
        "Write-Output '$StdoutText'; " +
        "Write-Error '$StderrText' -ErrorAction Continue; " +
        '$deadline = (Get-Date).AddSeconds(' + $Seconds + '); ' +
        'while ((Get-Date) -lt $deadline) { if ($l.Pending()) { ($l.AcceptTcpClient()).Close() }; Start-Sleep -Milliseconds 100 }; ' +
        '$l.Stop()'
    return @('-NoProfile', '-Command', $cmd)
}

function New-DetachingWrapperArgs {
    param([Parameter(Mandatory)][int]$Port, [int]$WrapperLifetimeSeconds = 60)
    return @('-NoProfile', '-File', $DetachingWrapperScript, '-Port', $Port, '-WrapperLifetimeSeconds', $WrapperLifetimeSeconds)
}

$AllSpawnedPids = [System.Collections.Generic.List[int]]::new()

# ── 1: launch + stream separation + real port bound ───────────────────────────────────────────
Section '1: launch + stream separation + real port bound'
$port1 = Get-FreeTestPort
$logDir = New-LogDir
$r1 = Start-ManagedProcess -Name 'proc1' -Port $port1 -FilePath 'powershell.exe' -ArgumentList (New-PortBoundSleeperArgs -Port $port1 -Seconds 25) -LogDir $logDir -ListenTimeoutSeconds 20
if ($r1.WrapperProcessId) { $AllSpawnedPids.Add($r1.WrapperProcessId) }
if ($r1.ServiceProcessId) { $AllSpawnedPids.Add($r1.ServiceProcessId) }
Check 'Start-ManagedProcess reports Started' $r1.Started
Check 'WrapperProcessId is a real PID' ($r1.WrapperProcessId -gt 0)
Check 'ServiceProcessId is a real PID' ($r1.ServiceProcessId -gt 0)
Check 'single-tier: service PID equals wrapper PID' ($r1.ServiceProcessId -eq $r1.WrapperProcessId)
Check 'the port actually belongs to the reported service PID' ((Get-PortOwnerProcessIds -Port $port1) -contains $r1.ServiceProcessId)
Start-Sleep -Milliseconds 800
Check 'out log exists and is non-empty' ((Test-Path $r1.OutLog) -and (Get-Item $r1.OutLog).Length -gt 0)
Check 'err log exists' (Test-Path $r1.ErrLog)
Check 'out and err are DIFFERENT files' ($r1.OutLog -ne $r1.ErrLog)
$outContent = Get-Content $r1.OutLog -Raw -ErrorAction SilentlyContinue
Check 'stdout content landed in the out log' ($outContent -match 'out-line')

# ── 2: duplicate-start prevention ──────────────────────────────────────────────────────────────
Section '2: duplicate-start prevention (AlreadyRunning)'
$r2 = Start-ManagedProcess -Name 'proc1' -Port $port1 -FilePath 'powershell.exe' -ArgumentList (New-PortBoundSleeperArgs -Port $port1 -Seconds 25) -LogDir $logDir -ListenTimeoutSeconds 20
Check 'second call reports AlreadyRunning' $r2.AlreadyRunning
Check 'second call does NOT report Started' (-not $r2.Started)
Check 'reported ServiceProcessId matches the original, live process' ($r2.ServiceProcessId -eq $r1.ServiceProcessId)
Check 'AlreadyRunning response carries no WrapperProcessId (nothing new was launched)' ($null -eq $r2.WrapperProcessId)

$stopResult = Stop-ManagedProcess -Name 'proc1' -Port $port1 -LogDir $logDir -Force -TimeoutSeconds 10
Check 'cleanup: proc1 stopped' $stopResult.Stopped
Check 'cleanup: port confirmed free' ((Get-PortOwnerProcessIds -Port $port1).Count -eq 0)

# ── 3: stale state handling ────────────────────────────────────────────────────────────────────
Section '3: stale state handling (natural exit)'
$port3 = Get-FreeTestPort
$logDir3 = New-LogDir
$r3 = Start-ManagedProcess -Name 'proc2' -Port $port3 -FilePath 'powershell.exe' -ArgumentList (New-PortBoundSleeperArgs -Port $port3 -Seconds 3) -LogDir $logDir3 -ListenTimeoutSeconds 20
if ($r3.ServiceProcessId) { $AllSpawnedPids.Add($r3.ServiceProcessId) }
$statePath3 = Get-ManagedStatePath -Name 'proc2' -LogDir $logDir3
Check 'proc2 state file created' (Test-Path $statePath3)

# Let the process actually exit (short sleep above) and its port free, so the state file now
# names a service instance that either does not exist, or has been reused by an unrelated process.
Start-Sleep -Seconds 5
$statusAfterExit = Get-ManagedServiceStatus -Name 'proc2' -Port $port3 -LogDir $logDir3
Check 'status correctly reports NOT running after natural exit' (-not $statusAfterExit.Running)
Check 'status marks it Stale rather than silently missing' $statusAfterExit.Stale
Check 'port is independently confirmed free too' ((Get-PortOwnerProcessIds -Port $port3).Count -eq 0)

# Starting again under the same name must succeed (treat the stale file as clearable), not be
# refused as though proc2 were still running.
$r3b = Start-ManagedProcess -Name 'proc2' -Port $port3 -FilePath 'powershell.exe' -ArgumentList (New-PortBoundSleeperArgs -Port $port3 -Seconds 15) -LogDir $logDir3 -ListenTimeoutSeconds 20
if ($r3b.ServiceProcessId) { $AllSpawnedPids.Add($r3b.ServiceProcessId) }
Check 'restart after stale state succeeds (not refused as duplicate)' $r3b.Started
Check 'restart got a genuinely new service PID' ($r3b.ServiceProcessId -ne $r3.ServiceProcessId)
Stop-ManagedProcess -Name 'proc2' -Port $port3 -LogDir $logDir3 -Force -TimeoutSeconds 10 | Out-Null

# ── 4: status for a port nothing has ever used ─────────────────────────────────────────────────
Section '4: status for an unused port / unknown name'
$port4 = Get-FreeTestPort
$logDir4 = New-LogDir
$unknown = Get-ManagedServiceStatus -Name 'never-started' -Port $port4 -LogDir $logDir4
Check 'unknown name/port reports not running' (-not $unknown.Running)
Check 'unknown name/port reports not stale (nothing to be stale about)' (-not $unknown.Stale)
Check 'unknown name/port reports not occupied by unknown either (genuinely free)' (-not $unknown.PortOccupiedByUnknown)

# ── 5: hard refusal - a bare stranger holds the port, no state file ever existed ──────────────
Section '5: Assert-PortClaimableForLaunch refuses a bare stranger'
$port5 = Get-FreeTestPort
$logDir5 = New-LogDir
$strangerLog = Join-Path $FixtureRoot 'stranger5.log'
$stranger = Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile', '-File', $ListenerScript, '-Port', $port5) `
    -WindowStyle Hidden -RedirectStandardOutput $strangerLog -RedirectStandardError (Join-Path $FixtureRoot 'stranger5.err.log') -PassThru
$AllSpawnedPids.Add($stranger.Id)
Check 'stranger process actually bound the port before we proceed' (Wait-TcpListening -Port $port5 -TimeoutSeconds 10)

$threw5 = $false
$message5 = ''
try {
    Start-ManagedProcess -Name 'shouldfail' -Port $port5 -FilePath 'powershell.exe' -ArgumentList (New-PortBoundSleeperArgs -Port $port5 -Seconds 10) -LogDir $logDir5 -ListenTimeoutSeconds 10 | Out-Null
}
catch {
    $threw5 = $true
    $message5 = $_.Exception.Message
}
Check 'Start-ManagedProcess throws rather than launching into an ambiguous port' $threw5
Check 'thrown message names the occupying PID' ($message5 -match [regex]::Escape("PID $($stranger.Id)"))
Check 'no state file was written by the refused attempt' (-not (Test-Path (Get-ManagedStatePath -Name 'shouldfail' -LogDir $logDir5)))
$port5OwnersAfterRefusal = @(Get-PortOwnerProcessIds -Port $port5)
Check 'the stranger is still the sole owner of the port (no second process was launched)' `
    ($port5OwnersAfterRefusal.Count -eq 1 -and $port5OwnersAfterRefusal[0] -eq $stranger.Id)

Stop-Process -Id $stranger.Id -Force -ErrorAction SilentlyContinue

# ── 6: live-bug shape - kill wrapper only, state intact, must recognise (not fabricate) ───────
Section '6: kill wrapper only, state intact -> recognised as AlreadyRunning, not a new launch'
$port6 = Get-FreeTestPort
$logDir6 = New-LogDir
$r6 = Start-ManagedProcess -Name 'orphtest' -Port $port6 -FilePath 'powershell.exe' -ArgumentList (New-DetachingWrapperArgs -Port $port6 -WrapperLifetimeSeconds 45) -LogDir $logDir6 -ListenTimeoutSeconds 20
if ($r6.WrapperProcessId) { $AllSpawnedPids.Add($r6.WrapperProcessId) }
if ($r6.ServiceProcessId) { $AllSpawnedPids.Add($r6.ServiceProcessId) }
Check 'two-tier launch started' $r6.Started
Check 'two-tier: service PID differs from wrapper PID (grandchild, not the wrapper, bound the port)' ($r6.ServiceProcessId -ne $r6.WrapperProcessId)

Stop-Process -Id $r6.WrapperProcessId -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500
Check 'wrapper is confirmed gone' (-not (Get-Process -Id $r6.WrapperProcessId -ErrorAction SilentlyContinue))
Check 'the service (grandchild) survives the wrapper being killed' ((Get-PortOwnerProcessIds -Port $port6) -contains $r6.ServiceProcessId)

$r6b = Start-ManagedProcess -Name 'orphtest' -Port $port6 -FilePath 'powershell.exe' -ArgumentList (New-DetachingWrapperArgs -Port $port6 -WrapperLifetimeSeconds 45) -LogDir $logDir6 -ListenTimeoutSeconds 20
Check 'next start recognises the SAME still-live generation (AlreadyRunning)' $r6b.AlreadyRunning
Check 'next start does not report a fabricated new Started launch' (-not $r6b.Started)
Check 'AlreadyRunning references the ORIGINAL surviving service PID, not a new one' ($r6b.ServiceProcessId -eq $r6.ServiceProcessId)
Check 'no redundant second wrapper was spawned' ($null -eq $r6b.WrapperProcessId)

$stop6 = Stop-ManagedProcess -Name 'orphtest' -Port $port6 -LogDir $logDir6 -Force -TimeoutSeconds 10
Check 'Stop-ManagedProcess can still clean up the survivor even though its wrapper is already dead' $stop6.Stopped
Check 'port confirmed free after cleanup' ((Get-PortOwnerProcessIds -Port $port6).Count -eq 0)

# ── 7: the historical bug precisely - wrapper killed AND state lost, survivor must be refused ──
Section '7: kill wrapper + lose state (old buggy stop) -> next start hard-refuses, never fabricates health'
$port7 = Get-FreeTestPort
$logDir7 = New-LogDir
$r7 = Start-ManagedProcess -Name 'losttest' -Port $port7 -FilePath 'powershell.exe' -ArgumentList (New-DetachingWrapperArgs -Port $port7 -WrapperLifetimeSeconds 45) -LogDir $logDir7 -ListenTimeoutSeconds 20
if ($r7.WrapperProcessId) { $AllSpawnedPids.Add($r7.WrapperProcessId) }
if ($r7.ServiceProcessId) { $AllSpawnedPids.Add($r7.ServiceProcessId) }
Check 'two-tier launch started (section 7 setup)' $r7.Started

Stop-Process -Id $r7.WrapperProcessId -Force -ErrorAction SilentlyContinue
# Simulate exactly what the OLD, buggy Stop-ManagedProcess used to do: believe the wrapper's exit
# meant success and delete the state file, despite the grandchild surviving underneath it.
Remove-Item -Path (Get-ManagedStatePath -Name 'losttest' -LogDir $logDir7) -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500
Check 'state file is confirmed gone (simulated historical bug)' (-not (Test-Path (Get-ManagedStatePath -Name 'losttest' -LogDir $logDir7)))
Check 'the survivor is still answering the port with no state file to explain it' ((Get-PortOwnerProcessIds -Port $port7) -contains $r7.ServiceProcessId)

$threw7 = $false
$message7 = ''
$r7b = $null
try {
    $r7b = Start-ManagedProcess -Name 'losttest' -Port $port7 -FilePath 'powershell.exe' -ArgumentList (New-DetachingWrapperArgs -Port $port7 -WrapperLifetimeSeconds 45) -LogDir $logDir7 -ListenTimeoutSeconds 20
}
catch {
    $threw7 = $true
    $message7 = $_.Exception.Message
}
Check 'next start hard-refuses rather than trusting the untracked survivor' $threw7
Check 'refusal names the survivor PID' ($message7 -match [regex]::Escape("PID $($r7.ServiceProcessId)"))
Check 'no fabricated Started=$true result was ever produced' ($null -eq $r7b)

# Cleanup by port, exactly as Stop-ManagedProcess is designed to do even with no matching state.
Stop-ManagedProcess -Name 'losttest' -Port $port7 -LogDir $logDir7 -Force -TimeoutSeconds 10 | Out-Null

# ── 8: full lifecycle - start -> stop -> free -> start -> new PIDs -> health -> stop -> stopped ─
Section '8: full lifecycle (start/stop/start again/new PIDs/health/stop/AlreadyStopped)'
$port8 = Get-FreeTestPort
$logDir8 = New-LogDir
$r8a = Start-ManagedProcess -Name 'lifecycle' -Port $port8 -FilePath 'powershell.exe' -ArgumentList (New-PortBoundSleeperArgs -Port $port8 -Seconds 30) -LogDir $logDir8 -ListenTimeoutSeconds 20
if ($r8a.ServiceProcessId) { $AllSpawnedPids.Add($r8a.ServiceProcessId) }
Check 'first start succeeds' $r8a.Started

$stop8a = Stop-ManagedProcess -Name 'lifecycle' -Port $port8 -LogDir $logDir8 -TimeoutSeconds 10
Check 'first stop succeeds' $stop8a.Stopped
Check 'port independently confirmed free after first stop' ((Get-PortOwnerProcessIds -Port $port8).Count -eq 0)
Check 'state file removed after first stop' (-not (Test-Path (Get-ManagedStatePath -Name 'lifecycle' -LogDir $logDir8)))

$r8b = Start-ManagedProcess -Name 'lifecycle' -Port $port8 -FilePath 'powershell.exe' -ArgumentList (New-PortBoundSleeperArgs -Port $port8 -Seconds 30) -LogDir $logDir8 -ListenTimeoutSeconds 20
if ($r8b.ServiceProcessId) { $AllSpawnedPids.Add($r8b.ServiceProcessId) }
Check 'second start succeeds' $r8b.Started
Check 'second start got a genuinely new service PID' ($r8b.ServiceProcessId -ne $r8a.ServiceProcessId)
Check 'health (port) passes for the new instance' (Wait-TcpListening -Port $port8 -TimeoutSeconds 5)

$stop8b = Stop-ManagedProcess -Name 'lifecycle' -Port $port8 -LogDir $logDir8 -TimeoutSeconds 10
Check 'second stop succeeds' $stop8b.Stopped
Check 'port confirmed free after second stop' ((Get-PortOwnerProcessIds -Port $port8).Count -eq 0)

$stop8c = Stop-ManagedProcess -Name 'lifecycle' -Port $port8 -LogDir $logDir8 -TimeoutSeconds 10
Check 'third stop (already stopped) reports AlreadyStopped, not an error' $stop8c.AlreadyStopped

# ── 9: no credential-shaped content anywhere this suite wrote ─────────────────────────────────
Section '9: no secret-shaped content in state/log files'
$suspicious = Get-ChildItem -Path $FixtureRoot -Recurse -File |
    Select-String -Pattern 'SENTINEL|password|BEGIN [A-Z ]*PRIVATE KEY' -ErrorAction SilentlyContinue
Check 'no state/log file contains credential-shaped text' ($null -eq $suspicious) ("$($suspicious.Path -join ', ')")

# ── cleanup ─────────────────────────────────────────────────────────────────────────────────────
foreach ($p in ($AllSpawnedPids | Select-Object -Unique)) {
    Get-Process -Id $p -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}
Remove-Item -Path $FixtureRoot -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ''
Write-Host "process-manager: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
