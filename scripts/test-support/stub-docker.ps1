<#
.SYNOPSIS
    Stub `docker` executable for the start-local-stack test suite.

.DESCRIPTION
    Models the REAL Docker/Compose contract, which the previous stub did not:

      * `compose ps --format json --all` emits NDJSON (one object per line) carrying BOTH
        `Service` and `Name`. For postgres/redis/kafka/clickhouse/*-init these DIFFER, so a
        script that assumes service==container name fails against this stub.
      * `inspect <container> --format '{{json .}}'` returns the full object. Containers
        WITHOUT a healthcheck have NO `State.Health` key at all - not a null, absent - so
        code that assumes it exists breaks here as it does in reality.
      * Inspect is keyed by CONTAINER name. A service name passed to inspect returns
        "no such object" with exit 1, exactly like real Docker.

    Every invocation is appended to $env:ORQ_STUB_LOG so tests can assert precisely which
    mutating commands were issued - and that none were, for an already-healthy service.

    Scenario JSON at $env:ORQ_STUB_STATE overrides the default all-healthy fixture:
      dockerDown  : bool
      composeFail : bool
      services    : map serviceName -> {
                        container, inCompose, exists, status, health, exitCode,
                        afterStart:{status,health,exitCode}, afterUp:{...}
                    }
                    Omitting `health` models a container with NO healthcheck.
#>

$logPath   = $env:ORQ_STUB_LOG
$statePath = $env:ORQ_STUB_STATE

$argLine = ($args -join ' ')
if ($logPath) { [System.IO.File]::AppendAllText($logPath, "$argLine`n") }

function Get-Prop {
    param($Object, [string]$Name, $Default)
    if ($null -eq $Object) { return $Default }
    $p = $Object.PSObject.Properties | Where-Object { $_.Name -eq $Name }
    if ($p) { return $p.Value }
    return $Default
}
function Has-Prop {
    param($Object, [string]$Name)
    if ($null -eq $Object) { return $false }
    return [bool]($Object.PSObject.Properties | Where-Object { $_.Name -eq $Name })
}

# Default fixture: the whole stack healthy, one-shots completed, disposable vault present.
# Deliberately encodes the real service -> container name mismatches.
$defaults = [ordered]@{
    'postgres'                  = @{ container = 'orqentra-postgres';         status = 'running'; health = 'healthy' }
    'redis'                     = @{ container = 'orqentra-redis';            status = 'running'; health = 'healthy' }
    'kafka'                     = @{ container = 'orqentra-kafka';            status = 'running'; health = 'healthy' }
    'clickhouse'                = @{ container = 'orqentra-clickhouse';       status = 'running'; health = 'healthy' }
    'orqentra-vault-persistent' = @{ container = 'orqentra-vault-persistent'; status = 'running'; health = 'healthy' }
    'kafka-init'                = @{ container = 'orqentra-kafka-init';       status = 'exited';  exitCode = 0 }   # no health key
    'clickhouse-init'           = @{ container = 'orqentra-clickhouse-init';  status = 'exited';  exitCode = 0 }   # no health key
    'orqentra-ingest'           = @{ container = 'orqentra-ingest';           status = 'running'; health = 'healthy' }
    'orqentra-validate'         = @{ container = 'orqentra-validate';         status = 'running'; health = 'healthy' }
    'orqentra-resolve'          = @{ container = 'orqentra-resolve';          status = 'running'; health = 'healthy' }
    'orqentra-classify'         = @{ container = 'orqentra-classify';         status = 'running'; health = 'healthy' }
    'orqentra-enrich'           = @{ container = 'orqentra-enrich';           status = 'running'; health = 'healthy' }
    'orqentra-store'            = @{ container = 'orqentra-store';            status = 'running'; health = 'healthy' }
    'vault'                     = @{ container = 'orqentra-vault';            status = 'running'; health = 'healthy' }
}

$state = $null
if ($statePath -and (Test-Path -LiteralPath $statePath)) {
    $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
}
$overrides = Get-Prop $state 'services' $null

# Effective per-service definition: default merged with any scenario override.
function Get-ServiceDef {
    param([string]$Service)
    $d = $null
    if ($defaults.Contains($Service)) { $d = $defaults[$Service] }
    $o = if ($overrides) { Get-Prop $overrides $Service $null } else { $null }
    if (-not $d -and -not $o) { return $null }

    $def = @{
        container = if ($o -and (Has-Prop $o 'container')) { $o.container } elseif ($d) { $d.container } else { $Service }
        status    = if ($o -and (Has-Prop $o 'status'))    { $o.status }    elseif ($d) { $d.status }    else { 'running' }
        inCompose = if ($o -and (Has-Prop $o 'inCompose')) { [bool]$o.inCompose } else { $true }
        exists    = if ($o -and (Has-Prop $o 'exists'))    { [bool]$o.exists }    else { $true }
        exitCode  = if ($o -and (Has-Prop $o 'exitCode'))  { [int]$o.exitCode }   elseif ($d -and $d.ContainsKey('exitCode')) { [int]$d.exitCode } else { 0 }
        hasHealth = $false
        health    = $null
        afterStart = if ($o -and (Has-Prop $o 'afterStart')) { $o.afterStart } else { $null }
        afterUp    = if ($o -and (Has-Prop $o 'afterUp'))    { $o.afterUp }    else { $null }
    }
    if ($o -and (Has-Prop $o 'health'))          { $def.hasHealth = $true; $def.health = $o.health }
    elseif ((-not $o -or -not (Has-Prop $o 'status')) -and $d -and $d.ContainsKey('health')) { $def.hasHealth = $true; $def.health = $d.health }
    elseif ($o -and (Has-Prop $o 'status') -and $d -and $d.ContainsKey('health') -and -not (Has-Prop $o 'health')) { $def.hasHealth = $true; $def.health = $d.health }
    return $def
}

function Get-AllServices {
    $names = @($defaults.Keys)
    if ($overrides) { foreach ($p in $overrides.PSObject.Properties) { if ($names -notcontains $p.Name) { $names += $p.Name } } }
    return $names
}

# Applies afterStart/afterUp once the corresponding action appears in the call log.
function Get-EffectiveState {
    param($Def, [string]$Container, [string]$Service)
    $status = $Def.status; $health = $Def.health; $hasHealth = $Def.hasHealth; $exit = $Def.exitCode
    if (-not $logPath -or -not (Test-Path -LiteralPath $logPath)) { return @{ status = $status; health = $health; hasHealth = $hasHealth; exitCode = $exit } }
    $log = Get-Content -LiteralPath $logPath

    if ($Def.afterStart -and (@($log | Where-Object { $_ -eq "start $Container" }).Count -ge 1)) {
        if (Has-Prop $Def.afterStart 'status')   { $status = $Def.afterStart.status }
        if (Has-Prop $Def.afterStart 'exitCode') { $exit   = [int]$Def.afterStart.exitCode }
        if (Has-Prop $Def.afterStart 'health')   { $hasHealth = $true; $health = $Def.afterStart.health }
    }
    if ($Def.afterUp -and (@($log | Where-Object { $_ -like "compose *up -d --no-recreate $Service" }).Count -ge 1)) {
        if (Has-Prop $Def.afterUp 'status')   { $status = $Def.afterUp.status }
        if (Has-Prop $Def.afterUp 'exitCode') { $exit   = [int]$Def.afterUp.exitCode }
        if (Has-Prop $Def.afterUp 'health')   { $hasHealth = $true; $health = $Def.afterUp.health }
    }
    return @{ status = $status; health = $health; hasHealth = $hasHealth; exitCode = $exit }
}

# --- docker version -----------------------------------------------------------
if ($args[0] -eq 'version') {
    if (Get-Prop $state 'dockerDown' $false) { exit 1 }
    Write-Output '24.0.7'
    exit 0
}

# --- docker start <container> -------------------------------------------------
if ($args[0] -eq 'start') {
    Write-Output $args[1]
    exit 0
}

# --- docker inspect <container> ... -------------------------------------------
if ($args[0] -eq 'inspect') {
    $target = $args[1]
    foreach ($svc in Get-AllServices) {
        $def = Get-ServiceDef -Service $svc
        if (-not $def) { continue }
        # Keyed by CONTAINER name only - a service name must NOT resolve here.
        if ($def.container -ne $target) { continue }
        if (-not $def.exists) { break }

        $eff = Get-EffectiveState -Def $def -Container $def.container -Service $svc
        $stateObj = [ordered]@{ Status = $eff.status; ExitCode = $eff.exitCode }
        if ($eff.hasHealth) { $stateObj['Health'] = [ordered]@{ Status = $eff.health } }

        $obj = [ordered]@{
            Id     = ('0123456789abcdef' * 4).Substring(0, 64)
            Name   = "/$($def.container)"
            State  = $stateObj
            Config = [ordered]@{ Labels = [ordered]@{ 'com.docker.compose.service' = $svc; 'com.docker.compose.project' = 'docker' } }
        }
        Write-Output ($obj | ConvertTo-Json -Depth 8 -Compress)
        exit 0
    }
    Write-Output "Error: No such object: $target"
    exit 1
}

# --- docker compose ... -------------------------------------------------------
if ($args[0] -eq 'compose') {
    if ($args -contains 'ps') {
        foreach ($svc in Get-AllServices) {
            $def = Get-ServiceDef -Service $svc
            if (-not $def -or -not $def.inCompose -or -not $def.exists) { continue }
            $eff = Get-EffectiveState -Def $def -Container $def.container -Service $svc
            $row = [ordered]@{
                Service  = $svc
                Name     = $def.container
                State    = $eff.status
                Health   = $(if ($eff.hasHealth) { $eff.health } else { '' })
                ExitCode = $eff.exitCode
                Labels   = "com.docker.compose.project=docker,com.docker.compose.service=$svc"
            }
            Write-Output ($row | ConvertTo-Json -Depth 5 -Compress)
        }
        exit 0
    }
    if (Get-Prop $state 'composeFail' $false) { Write-Output 'stub: compose failure'; exit 1 }
    Write-Output 'stub: compose ok'
    exit 0
}

Write-Output "stub: unhandled docker invocation: $argLine"
exit 1
