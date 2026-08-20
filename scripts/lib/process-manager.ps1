<#
.SYNOPSIS
    Lightweight local process management for scripts/start-local-dev.ps1 and stop-local-dev.ps1.

.DESCRIPTION
    Tracks the ACTUAL service process by its listening PORT, not merely the wrapper PowerShell
    process Start-Process happens to spawn. A live smoke test proved why the wrapper alone is not
    a reliable identity: run-iam-local.ps1 / run-api-local.ps1 exec `node`/`dotnet` as their own
    child, and on this machine that child can outlive the wrapper - Stop-Process on the wrapper
    does not cascade to it (Windows has no automatic parent-child termination cascade unless Job
    Objects are used, unlike POSIX process groups). The observed failure sequence was:

        stop wrapper (reported success) -> child silently survives, still bound to its port
              -> next start's OWN new wrapper hits "port already in use" and refuses internally
              -> the orchestrator's readiness check queries the PORT, gets a real 200 from the
                 surviving orphan, and reports the NEW launch healthy
              -> PID file now points at a dead wrapper; the actually-answering process is
                 untracked by anything

    THE FIX IS STRUCTURAL, NOT DETECTIVE
    Rather than trying to distinguish "my new instance" from "an old orphan" after the fact by
    inspecting timestamps, Start-ManagedProcess refuses to attempt a new launch at all unless the
    target port is either genuinely free or already owned by the exact generation THIS state file
    already tracks. An unrecognised process holding the port is a hard failure, reported by PID/
    name/start-time, before anything is launched - so by the time a launch is attempted, nothing
    else could legitimately be listening yet, and whatever answers the port afterward MUST be
    this launch's own child. The port is the source of truth throughout; the wrapper PID is
    recorded for operator visibility only.

    STATE FILE CONTENTS (Export-Clixml, non-secret lifecycle metadata only)
        ServiceName, Port, LaunchGeneration, LaunchStartedUtc,
        WrapperProcessId, WrapperStartTimeUtc,
        ServiceProcessId, ServiceProcessName, ServiceStartTimeUtc
    No environment variable, credential, or secret of any kind is ever written here.

    stdout/stderr are always separate files (<name>.out.log / <name>.err.log) - Windows
    PowerShell 5.1's Start-Process cannot safely redirect both to the same path.
#>

# ── Port/process identity primitives ──────────────────────────────────────────────────────────

<#
    Returns the distinct PID(s) currently LISTENING on $Port, or an empty array if none. More
    than one distinct owner (e.g. a IPv4/IPv6 mismatch between two unrelated processes) is
    surfaced as-is; the caller decides what that means.
#>
function Get-PortOwnerProcessIds {
    param([Parameter(Mandatory)][int]$Port)
    $conns = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
    if (-not $conns) { return @() }
    return @($conns | Select-Object -ExpandProperty OwningProcess -Unique)
}

<#
    Resolves a PID to a stable, comparable identity (name + UTC start time). Returns $null if the
    PID does not currently exist. StartTime is what lets a later check tell "the same process I
    saw before" apart from "a different process that reused this number" - Windows recycles PIDs
    quickly under any real churn, so the bare number is never sufficient on its own.
#>
function Get-ProcessIdentity {
    param([Parameter(Mandatory)][int]$ProcessId)
    $p = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if (-not $p) { return $null }
    return [pscustomobject]@{
        ProcessId    = $p.Id
        Name         = $p.ProcessName
        StartTimeUtc = $p.StartTime.ToUniversalTime().ToString('o')
    }
}

function Get-ManagedStatePath {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$LogDir)
    return Join-Path $LogDir "$Name.state.xml"
}

<#
    True only if $ProcessId is alive right now AND its current StartTime matches what the state
    file recorded - i.e. genuinely the same process instance, not a PID-reuse coincidence.
#>
function Test-IdentityStillLive {
    param([Parameter(Mandatory)]$Recorded, [Parameter(Mandatory)][string]$ProcessIdProperty, [Parameter(Mandatory)][string]$StartTimeProperty)
    $pid_ = $Recorded.$ProcessIdProperty
    if (-not $pid_) { return $false }
    $current = Get-ProcessIdentity -ProcessId $pid_
    return ($null -ne $current) -and ($current.StartTimeUtc -eq $Recorded.$StartTimeProperty)
}

<#
    The structural guard described in the file header: throws if $Port is held by anything other
    than the exact service generation already on record for $Name. Returns silently (no output)
    when the port is free or matches. Never called with the intent of catching an orphan after
    the fact - it exists so an orchestrator NEVER attempts a launch into an ambiguous port state.
#>
function Assert-PortClaimableForLaunch {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][int]$Port,
        [Parameter(Mandatory)][string]$LogDir
    )
    $owners = Get-PortOwnerProcessIds -Port $Port
    if ($owners.Count -eq 0) { return }

    $statePath = Get-ManagedStatePath -Name $Name -LogDir $LogDir
    $tracked = if (Test-Path $statePath) { Import-Clixml -Path $statePath } else { $null }

    foreach ($ownerPid in $owners) {
        $matchesTracked = $tracked -and ($tracked.ServiceProcessId -eq $ownerPid) -and
            (Test-IdentityStillLive -Recorded $tracked -ProcessIdProperty 'ServiceProcessId' -StartTimeProperty 'ServiceStartTimeUtc')
        if (-not $matchesTracked) {
            $identity = Get-ProcessIdentity -ProcessId $ownerPid
            $desc = if ($identity) { "PID $ownerPid ('$($identity.Name)', started $($identity.StartTimeUtc) UTC)" } else { "PID $ownerPid (no longer resolvable - it may have just exited)" }
            throw "Refusing to start '$Name': port $Port is already held by an UNRECOGNISED process - $desc. This is not the instance this launcher's own state file last recorded. Identify and stop it yourself before retrying; this launcher will not attempt to start into an ambiguous port state."
        }
    }
}

<#
    Reports current status for $Name by asking the PORT, not by trusting the state file's PID in
    isolation - the port is the authoritative signal throughout this module. Returns
    { Running, ServiceProcessId, ServiceStartTimeUtc, Port, Stale, PortOccupiedByUnknown,
      UnknownOwnerPid }.

    Stale        = a state file exists but its recorded service identity is no longer live.
    Running      = the recorded generation IS live (proven against the port, not merely the PID).
    PortOccupiedByUnknown = the port is currently held by something that does NOT match the
                   recorded generation (or nothing is recorded at all) - this is the exact signal
                   Assert-PortClaimableForLaunch turns into a hard failure before a launch, and
                   that Stop-ManagedProcess must never silently paper over.
#>
function Get-ManagedServiceStatus {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][int]$Port,
        [Parameter(Mandatory)][string]$LogDir
    )
    $statePath = Get-ManagedStatePath -Name $Name -LogDir $LogDir
    $tracked = if (Test-Path $statePath) { Import-Clixml -Path $statePath } else { $null }
    $owners = Get-PortOwnerProcessIds -Port $Port

    if ($owners.Count -eq 0) {
        return [pscustomobject]@{
            Running = $false; Stale = [bool]$tracked; PortOccupiedByUnknown = $false
            ServiceProcessId = $null; ServiceStartTimeUtc = $null; Port = $Port; UnknownOwnerPid = $null
        }
    }

    foreach ($ownerPid in $owners) {
        $matchesTracked = $tracked -and ($tracked.ServiceProcessId -eq $ownerPid) -and
            (Test-IdentityStillLive -Recorded $tracked -ProcessIdProperty 'ServiceProcessId' -StartTimeProperty 'ServiceStartTimeUtc')
        if ($matchesTracked) {
            return [pscustomobject]@{
                Running = $true; Stale = $false; PortOccupiedByUnknown = $false
                ServiceProcessId = $tracked.ServiceProcessId; ServiceStartTimeUtc = $tracked.ServiceStartTimeUtc
                Port = $Port; UnknownOwnerPid = $null
            }
        }
    }

    # Something is listening, but it is not the generation on record (or nothing is on record).
    return [pscustomobject]@{
        Running = $false; Stale = [bool]$tracked; PortOccupiedByUnknown = $true
        ServiceProcessId = $null; ServiceStartTimeUtc = $null; Port = $Port; UnknownOwnerPid = $owners[0]
    }
}

<#
    Starts $Name, refusing outright if the port is ambiguously occupied (see
    Assert-PortClaimableForLaunch), reporting AlreadyRunning if the exact tracked generation is
    already live, and otherwise launching the wrapper and then discovering the REAL service PID
    by asking who bound the port - never by assuming the wrapper's own PID is the service.

    Returns { Name, Started, AlreadyRunning, WrapperProcessId, ServiceProcessId, OutLog, ErrLog }.
#>
function Start-ManagedProcess {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][int]$Port,
        [Parameter(Mandatory)][string]$FilePath,
        [string[]]$ArgumentList = @(),
        [Parameter(Mandatory)][string]$LogDir,
        [string]$WorkingDirectory,
        [int]$ListenTimeoutSeconds = 150
    )

    if (-not (Test-Path $LogDir)) { New-Item -ItemType Directory -Path $LogDir -Force | Out-Null }
    $statePath = Get-ManagedStatePath -Name $Name -LogDir $LogDir
    $outLog = Join-Path $LogDir "$Name.out.log"
    $errLog = Join-Path $LogDir "$Name.err.log"

    $status = Get-ManagedServiceStatus -Name $Name -Port $Port -LogDir $LogDir
    if ($status.Running) {
        return [pscustomobject]@{
            Name = $Name; Started = $false; AlreadyRunning = $true
            WrapperProcessId = $null; ServiceProcessId = $status.ServiceProcessId
            OutLog = $outLog; ErrLog = $errLog
        }
    }

    # Hard fail on an unrecognised occupant BEFORE touching anything. Not a detection step after
    # launch - a precondition that makes the orphan-answers-for-the-new-launch failure mode
    # structurally unreachable, because nothing else can legitimately be listening once this
    # check passes.
    Assert-PortClaimableForLaunch -Name $Name -Port $Port -LogDir $LogDir

    if ($status.Stale -and (Test-Path $statePath)) {
        Write-Host "  '$Name': stale state file (recorded service instance is not live) - clearing." -ForegroundColor Yellow
        Remove-Item $statePath -Force -ErrorAction SilentlyContinue
    }

    $launchStartedUtc = (Get-Date).ToUniversalTime().ToString('o')

    $startArgs = @{
        FilePath              = $FilePath
        ArgumentList          = $ArgumentList
        RedirectStandardOutput = $outLog
        RedirectStandardError  = $errLog
        WindowStyle            = 'Hidden'
        PassThru                = $true
    }
    if ($WorkingDirectory) { $startArgs['WorkingDirectory'] = $WorkingDirectory }
    $wrapper = Start-Process @startArgs

    $listening = Wait-TcpListening -Port $Port -TimeoutSeconds $ListenTimeoutSeconds
    if (-not $listening) {
        return [pscustomobject]@{
            Name = $Name; Started = $false; AlreadyRunning = $false
            WrapperProcessId = $wrapper.Id; ServiceProcessId = $null
            OutLog = $outLog; ErrLog = $errLog
            FailureReason = "Nothing bound port $Port within ${ListenTimeoutSeconds}s. The wrapper (PID $($wrapper.Id)) may have failed before ever starting the service - check the log."
        }
    }

    # The service PID is whoever is ACTUALLY listening now - not assumed to be the wrapper.
    # Because Assert-PortClaimableForLaunch already proved the port was clear (or ours)
    # immediately before this launch, whatever answers now can only be this launch's own child.
    $owners = @(Get-PortOwnerProcessIds -Port $Port)
    if ($owners.Count -eq 0) {
        return [pscustomobject]@{
            Name = $Name; Started = $false; AlreadyRunning = $false
            WrapperProcessId = $wrapper.Id; ServiceProcessId = $null
            OutLog = $outLog; ErrLog = $errLog
            FailureReason = "Port $Port answered a connectivity probe but no owning process could be resolved immediately after - transient state, re-run."
        }
    }
    $servicePid = $owners[0]
    $serviceIdentity = Get-ProcessIdentity -ProcessId $servicePid
    if (-not $serviceIdentity) {
        return [pscustomobject]@{
            Name = $Name; Started = $false; AlreadyRunning = $false
            WrapperProcessId = $wrapper.Id; ServiceProcessId = $null
            OutLog = $outLog; ErrLog = $errLog
            FailureReason = "Port $Port is owned by PID $servicePid, which could not be resolved to a live process identity - it may have exited the instant it bound the port."
        }
    }

    $wrapperIdentity = Get-ProcessIdentity -ProcessId $wrapper.Id

    [pscustomobject]@{
        ServiceName          = $Name
        Port                 = $Port
        LaunchGeneration     = [Guid]::NewGuid().ToString('N')
        LaunchStartedUtc     = $launchStartedUtc
        WrapperProcessId     = $wrapper.Id
        WrapperStartTimeUtc  = if ($wrapperIdentity) { $wrapperIdentity.StartTimeUtc } else { $null }
        ServiceProcessId     = $serviceIdentity.ProcessId
        ServiceProcessName   = $serviceIdentity.Name
        ServiceStartTimeUtc  = $serviceIdentity.StartTimeUtc
    } | Export-Clixml -Path $statePath -Force

    return [pscustomobject]@{
        Name = $Name; Started = $true; AlreadyRunning = $false
        WrapperProcessId = $wrapper.Id; ServiceProcessId = $serviceIdentity.ProcessId
        OutLog = $outLog; ErrLog = $errLog
    }
}

<#
    Stops $Name and PROVES the port is free before declaring success - not merely that a
    recorded PID exited. Terminates the service PID (the actual node/dotnet/vite process, not
    just the wrapper) and, if still occupied afterward, the wrapper too, then re-checks the port
    directly.

    FAILS (Stopped=$false) rather than reporting success if the port is still listening
    afterward, even if every PID this module knew about is gone - some other, unknown process
    could have taken it, and "not running" must never be claimed while the canonical port still
    answers.
#>
function Stop-ManagedProcess {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][int]$Port,
        [Parameter(Mandatory)][string]$LogDir,
        [switch]$Force,
        [int]$TimeoutSeconds = 15
    )
    $statePath = Get-ManagedStatePath -Name $Name -LogDir $LogDir
    $tracked = if (Test-Path $statePath) { Import-Clixml -Path $statePath } else { $null }
    $owners = Get-PortOwnerProcessIds -Port $Port

    if ($owners.Count -eq 0) {
        if (Test-Path $statePath) { Remove-Item $statePath -Force -ErrorAction SilentlyContinue }
        return [pscustomobject]@{ Name = $Name; Stopped = $false; AlreadyStopped = $true; Port = $Port }
    }

    # Terminate every PID currently holding the port, whether or not it matches what was
    # recorded - the port must end up free either way. The wrapper (if different and still
    # alive) is stopped too, since leaving it running with a dead child serves no purpose.
    $toStop = [System.Collections.Generic.List[int]]::new()
    foreach ($p in $owners) { $toStop.Add($p) }
    if ($tracked -and $tracked.WrapperProcessId -and ($tracked.WrapperProcessId -notin $toStop)) {
        if (Get-Process -Id $tracked.WrapperProcessId -ErrorAction SilentlyContinue) { $toStop.Add($tracked.WrapperProcessId) }
    }

    $stopErrors = [System.Collections.Generic.List[string]]::new()
    foreach ($targetPid in $toStop) {
        try { Stop-Process -Id $targetPid -Force:$Force -ErrorAction Stop }
        catch { $stopErrors.Add("PID ${targetPid}: $($_.Exception.Message)") }
    }

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $stillOwners = Get-PortOwnerProcessIds -Port $Port
    while ($stillOwners.Count -gt 0 -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 250
        $stillOwners = Get-PortOwnerProcessIds -Port $Port
    }

    if ($stillOwners.Count -gt 0) {
        $identity = Get-ProcessIdentity -ProcessId $stillOwners[0]
        $desc = if ($identity) { "PID $($stillOwners[0]) ('$($identity.Name)')" } else { "PID $($stillOwners[0])" }
        $reasonSuffix = if ($stopErrors.Count -gt 0) { " Stop-Process reported: $($stopErrors -join '; ')." } else { '' }
        return [pscustomobject]@{
            Name = $Name; Stopped = $false; AlreadyStopped = $false; Port = $Port
            Message = "Port $Port is STILL held by $desc after ${TimeoutSeconds}s.$reasonSuffix Re-run with -Force if you intend to force it, or stop that process directly."
        }
    }

    # Only now - port independently confirmed free - is the state considered clean.
    if (Test-Path $statePath) { Remove-Item $statePath -Force -ErrorAction SilentlyContinue }
    return [pscustomobject]@{ Name = $Name; Stopped = $true; AlreadyStopped = $false; Port = $Port }
}

<#
    Polls an HTTP endpoint until it returns a 2xx/3xx status or the timeout elapses. Used for IAM
    and API readiness. Never throws on a failed probe - returns $false so the caller can report
    readiness failure with its own context (log tail, PID, etc).
#>
function Wait-HttpHealthy {
    param(
        [Parameter(Mandatory)][string]$Url,
        [int]$TimeoutSeconds = 30,
        [int]$PollMilliseconds = 500
    )
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        try {
            $resp = Invoke-WebRequest -Uri $Url -Method Get -TimeoutSec 5 -UseBasicParsing -ErrorAction Stop
            if ($resp.StatusCode -ge 200 -and $resp.StatusCode -lt 400) { return $true }
        }
        catch {
            # Connection refused / not-yet-listening / non-2xx - keep polling until the deadline.
        }
        Start-Sleep -Milliseconds $PollMilliseconds
    } while ((Get-Date) -lt $deadline)
    return $false
}

<#
    Polls a loopback TCP port until it accepts a connection or the timeout elapses. Used for the
    frontend, which has no HTTP health endpoint of its own to probe.

    Tries BOTH loopback address families as IP LITERALS every poll - never a hostname. Two real
    bugs, found live, drove this shape:

      1. Test-NetConnection's extra diagnostic work (route determination, ICMP fallback, etc. - it
         does more than a bare connect by design) was slow enough under load to eat most of the
         polling budget on its own. Replaced with a raw TcpClient connect.

      2. TcpClient.ConnectAsync(hostname, port) - i.e. passing 'localhost' as a STRING - did not
         reliably try both address families under Windows PowerShell 5.1's .NET Framework runtime.
         Vite on this machine binds [::1] (IPv6 loopback) only, not 127.0.0.1, and a hostname-based
         connect attempt reported "not listening" for the full timeout against a server that had
         been ready in under a second. Resolving 'localhost' to a specific address ahead of time
         and connecting to THAT literal removes the ambiguity entirely, for any service, present or
         future, regardless of which loopback family it happens to choose.
#>
function Wait-TcpListening {
    param(
        [Parameter(Mandatory)][int]$Port,
        [string[]]$Addresses = @('127.0.0.1', '::1'),
        [int]$TimeoutSeconds = 30,
        [int]$PollMilliseconds = 500
    )
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        foreach ($address in $Addresses) {
            $ipAddress = [System.Net.IPAddress]::Parse($address)
            $client = [System.Net.Sockets.TcpClient]::new($ipAddress.AddressFamily)
            try {
                $connectTask = $client.ConnectAsync($ipAddress, $Port)
                if ($connectTask.Wait(1000) -and $client.Connected) { return $true }
            }
            catch {
                # Connection refused / not-yet-listening on THIS address family - try the next one.
            }
            finally {
                $client.Close()
            }
        }
        Start-Sleep -Milliseconds $PollMilliseconds
    } while ((Get-Date) -lt $deadline)
    return $false
}
