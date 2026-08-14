<#
.SYNOPSIS
    Canonical local-development startup and recovery for the Orqentra Docker stack.

.DESCRIPTION
    STATE-FIRST: this script inspects what already exists and only acts on what is
    actually wrong. Startup is NOT configuration reconciliation.

    Why that distinction matters. `docker compose up` is a CONVERGE verb: it compares the
    running container against the current normalized configuration and recreates it when
    they differ. Using it as a "start" verb caused a healthy stack to be destructively
    recreated - postgres, kafka and clickhouse were replaced, and postgres silently lost a
    published port - simply because the script computed a different configuration than the
    operator did. A laptop-reboot recovery must never silently apply configuration changes
    to healthy persistent infrastructure.

    COMPOSE CONFIG PARITY. Every compose call runs from the compose directory with NO
    explicit -f, so docker-compose.override.yml is auto-discovered exactly as it is for an
    operator running `docker compose` by hand. Passing `-f docker-compose.yml` suppresses
    that discovery and yields a different config hash for every service whose merged
    definition differs - which is precisely the defect this replaces.

    ACTIONS BY STATE (per required service):
        running + healthy      nothing at all (no start, no up)
        running + no health    satisfied
        running + starting     bounded wait, then succeed or report
        running + unhealthy    REPORT and fail - never auto-restart or recreate
        created                docker start (preserves the existing container config)
        exited / stopped       docker start (never `up`)
        absent                 docker compose up -d --no-recreate <service>
    One-shot init services: exited(0) is success and is left alone.

    TRUST BOUNDARY - this script does NOT read the DPAPI operator init file, an unseal key,
    a root token or AES material; does not unseal Vault; does not mint or inject tokens;
    does not read .env (compose reads it); and does not start the API or the frontend. It
    performs only an unauthenticated, read-only Vault seal-status check.

        infra/docker/vault/bootstrap-local.ps1   privileged Vault operator actions
        scripts/run-api-local.ps1                host .NET API with the restricted token

.OUTPUTS
    Exit 0  every required service is running and the durable Vault is unsealed
    Exit 1  a required service failed, is unhealthy, or Vault is uninitialized/unreachable
    Exit 2  stack is up but the durable Vault is SEALED - operator unseal required
#>
[CmdletBinding()]
param(
    [string]$ComposeDir,
    [string]$DockerCommand = 'docker',
    [string]$VaultAddress,
    [int]$TimeoutSec = 180
)

$ErrorActionPreference = 'Continue'

# -----------------------------------------------------------------------------
# Service inventory - compose SERVICE names (not container names)
# -----------------------------------------------------------------------------
$InfrastructureServices = @('postgres', 'redis', 'kafka', 'clickhouse')
$DurableVaultService    = 'orqentra-vault-persistent'
$OneShotServices        = @('kafka-init', 'clickhouse-init')
$PipelineServices       = @(
    'orqentra-ingest', 'orqentra-validate', 'orqentra-resolve',
    'orqentra-classify', 'orqentra-enrich', 'orqentra-store'
)
$IntentionallyExcluded  = @('vault', 'kafka-ui', 'pgadmin')
$VaultProfile           = 'vault-persistent'

# Reviewed expectation of service -> container name. This is NOT the lookup mechanism
# (compose metadata is); it is a cross-check so a future rename fails loudly instead of
# silently looking like an absent service and being re-created as a duplicate.
$ExpectedContainerNames = @{
    'postgres'                  = 'orqentra-postgres'
    'redis'                     = 'orqentra-redis'
    'kafka'                     = 'orqentra-kafka'
    'clickhouse'                = 'orqentra-clickhouse'
    'kafka-init'                = 'orqentra-kafka-init'
    'clickhouse-init'           = 'orqentra-clickhouse-init'
    'orqentra-vault-persistent' = 'orqentra-vault-persistent'
    'orqentra-ingest'           = 'orqentra-ingest'
    'orqentra-validate'         = 'orqentra-validate'
    'orqentra-resolve'          = 'orqentra-resolve'
    'orqentra-classify'         = 'orqentra-classify'
    'orqentra-enrich'           = 'orqentra-enrich'
    'orqentra-store'            = 'orqentra-store'
}

$RepoRoot = Split-Path -Parent $PSScriptRoot
if (-not $ComposeDir) { $ComposeDir = Join-Path $RepoRoot 'infra\docker' }

$script:MutatingCalls = @()

function Write-Section { param([string]$T) Write-Host ""; Write-Host "=== $T ===" -ForegroundColor Cyan }
function Write-Ok   { param([string]$T) Write-Host "  [ OK ] $T" -ForegroundColor Green }
function Write-Act  { param([string]$T) Write-Host "  [ACT ] $T" -ForegroundColor Yellow }
function Write-Warn { param([string]$T) Write-Host "  [WARN] $T" -ForegroundColor Yellow }
function Write-Bad  { param([string]$T) Write-Host "  [FAIL] $T" -ForegroundColor Red }

function Stop-Stack {
    param([string]$Message, [string[]]$Guidance, [int]$Code = 1)
    Write-Host ""
    Write-Host "ERROR: $Message" -ForegroundColor Red
    foreach ($g in $Guidance) { Write-Host "  $g" -ForegroundColor Yellow }
    Write-Host ""
    exit $Code
}

function Invoke-Docker {
    param([Parameter(Mandatory)][string[]]$DockerArgs)
    $out = & $DockerCommand @DockerArgs 2>&1
    return [pscustomobject]@{ Output = ($out | Out-String); ExitCode = $LASTEXITCODE }
}

# Every compose call runs from the compose directory with no -f, so the override file is
# auto-discovered exactly as it is for an operator. This is the config-parity guarantee.
function Invoke-Compose {
    param([Parameter(Mandatory)][string[]]$ComposeArgs)
    Push-Location -LiteralPath $ComposeDir
    try   { return Invoke-Docker -DockerArgs (@('compose', '--profile', $VaultProfile) + $ComposeArgs) }
    finally { Pop-Location }
}

# -----------------------------------------------------------------------------
# Service -> container discovery, from compose metadata
# -----------------------------------------------------------------------------
# `docker compose ps --format json --all` emits NDJSON (one object per line) carrying both
# Service and Name, which is authoritative even when container_name overrides the default.
function Get-ComposeServiceMap {
    $r = Invoke-Compose -ComposeArgs @('ps', '--format', 'json', '--all')
    if ($r.ExitCode -ne 0) {
        Stop-Stack -Message "Could not list compose containers." -Guidance @(
            "Is Docker running? Try:  docker compose ps",
            "Compose directory: $ComposeDir"
        )
    }
    $map = @{}
    foreach ($line in ($r.Output -split "`n")) {
        $t = $line.Trim()
        if (-not $t -or $t[0] -ne '{') { continue }
        try { $o = $t | ConvertFrom-Json } catch { continue }
        if (-not $o.Service) { continue }

        # Cross-check the row's own compose label against the reported Service.
        $labelService = $null
        if ($o.Labels) {
            foreach ($kv in ($o.Labels -split ',')) {
                $pair = $kv -split '=', 2
                if ($pair.Count -eq 2 -and $pair[0].Trim() -eq 'com.docker.compose.service') { $labelService = $pair[1].Trim() }
            }
        }
        if ($labelService -and $labelService -ne $o.Service) {
            Stop-Stack -Message "Compose metadata is inconsistent for container '$($o.Name)': reported service '$($o.Service)' but label says '$labelService'." -Guidance @(
                "Refusing to act on an ambiguous service-to-container mapping."
            )
        }
        $map[$o.Service] = [pscustomobject]@{ Service = $o.Service; Name = $o.Name }
    }
    return $map
}

# Resolves one service to its container name, failing loudly on a mapping mismatch rather
# than silently reporting 'absent' (which would create a duplicate container).
function Resolve-ContainerName {
    param([Parameter(Mandatory)][string]$Service, [Parameter(Mandatory)]$Map)
    if ($Map.ContainsKey($Service)) { return $Map[$Service].Name }

    # Not known to compose. If a container matching the reviewed expectation nevertheless
    # exists, the mapping has drifted - stop rather than create a second one.
    if ($ExpectedContainerNames.ContainsKey($Service)) {
        $expected = $ExpectedContainerNames[$Service]
        $probe = Invoke-Docker -DockerArgs @('inspect', $expected, '--format', '{{json .}}')
        if ($probe.ExitCode -eq 0) {
            Stop-Stack -Message "Service '$Service' is not listed by compose, but a container named '$expected' exists." -Guidance @(
                "The service-to-container mapping has changed, or the container belongs to another compose project.",
                "Refusing to create a duplicate. Inspect it with:  docker inspect $expected"
            )
        }
    }
    return $null
}

# -----------------------------------------------------------------------------
# State inspection - JSON parsed in PowerShell, never a Go-template conditional
# -----------------------------------------------------------------------------
# `{{if .State.Health}}` raises "map has no entry for key Health" and exits 1 for any
# container without a healthcheck, so optional properties are tested in PowerShell instead.
function Get-ContainerState {
    param([Parameter(Mandatory)][string]$Name)
    $r = Invoke-Docker -DockerArgs @('inspect', $Name, '--format', '{{json .}}')
    if ($r.ExitCode -ne 0) {
        return [pscustomobject]@{ Name = $Name; Exists = $false; Status = 'absent'; HasHealth = $false; Health = 'none'; ExitCode = $null }
    }
    $o = $null
    try { $o = ($r.Output | Out-String) | ConvertFrom-Json } catch { }
    if (-not $o) {
        return [pscustomobject]@{ Name = $Name; Exists = $false; Status = 'absent'; HasHealth = $false; Health = 'none'; ExitCode = $null }
    }

    $hasHealth = $false
    $health    = 'none'
    if (($o.State.PSObject.Properties.Name -contains 'Health') -and $o.State.Health) {
        $hasHealth = $true
        $health    = $o.State.Health.Status
    }
    return [pscustomobject]@{
        Name      = $Name
        Exists    = $true
        Status    = $o.State.Status      # running | created | exited | paused | restarting
        HasHealth = $hasHealth
        Health    = $health              # healthy | unhealthy | starting | none
        ExitCode  = $o.State.ExitCode
    }
}

function Test-Ready {
    param([Parameter(Mandatory)]$State)
    if ($State.Status -ne 'running') { return $false }
    if (-not $State.HasHealth)       { return $true }
    return ($State.Health -eq 'healthy')
}

function Wait-ForReady {
    param([Parameter(Mandatory)][string]$Name, [int]$Budget = 60)
    $deadline = (Get-Date).AddSeconds($Budget)
    do {
        $s = Get-ContainerState -Name $Name
        if (Test-Ready -State $s) { return $s }
        if ($s.Status -eq 'exited') { return $s }
        Start-Sleep -Seconds 3
    } while ((Get-Date) -lt $deadline)
    return (Get-ContainerState -Name $Name)
}

# -----------------------------------------------------------------------------
# Lifecycle actions. `docker start` cannot alter configuration; `up --no-recreate` is
# used ONLY when no container exists at all.
# -----------------------------------------------------------------------------
function Start-ExistingContainer {
    param([Parameter(Mandatory)][string]$Name)
    $script:MutatingCalls += "docker start $Name"
    return Invoke-Docker -DockerArgs @('start', $Name)
}

function New-ServiceContainer {
    param([Parameter(Mandatory)][string]$Service)
    $script:MutatingCalls += "compose up -d --no-recreate $Service"
    return Invoke-Compose -ComposeArgs @('up', '-d', '--no-recreate', $Service)
}

# Brings ONE required long-running service to a ready state, doing the least possible.
# Returns $true when ready.
function Resolve-ServiceState {
    param(
        [Parameter(Mandatory)][string]$Service,
        [Parameter(Mandatory)]$Map,
        [int]$Budget = 90
    )
    $name = Resolve-ContainerName -Service $Service -Map $Map

    if (-not $name) {
        Write-Act "$Service is absent - creating it (compose up -d --no-recreate)"
        $r = New-ServiceContainer -Service $Service
        if ($r.ExitCode -ne 0) {
            Write-Bad "$Service could not be created."
            return $false
        }
        $freshMap = Get-ComposeServiceMap
        $name = Resolve-ContainerName -Service $Service -Map $freshMap
        if (-not $name) { Write-Bad "$Service was created but no container could be discovered."; return $false }
        $s = Wait-ForReady -Name $name -Budget $Budget
        if (Test-Ready -State $s) { Write-Ok "$Service ($name) created and ready"; return $true }
        Write-Bad "$Service ($name) created but not ready: status=$($s.Status) health=$($s.Health)"
        return $false
    }

    $state = Get-ContainerState -Name $name

    switch ($state.Status) {
        'running' {
            if (-not $state.HasHealth) { Write-Ok "$Service ($name) running (no healthcheck defined)"; return $true }
            if ($state.Health -eq 'healthy') { Write-Ok "$Service ($name) running and healthy - left untouched"; return $true }
            if ($state.Health -eq 'starting') {
                Write-Host "  [WAIT] $Service ($name) health is starting - waiting up to ${Budget}s"
                $s2 = Wait-ForReady -Name $name -Budget $Budget
                if (Test-Ready -State $s2) { Write-Ok "$Service ($name) became healthy"; return $true }
                Write-Bad "$Service ($name) did not become healthy: health=$($s2.Health)"
                return $false
            }
            # unhealthy: a diagnosis, not a restart trigger.
            Write-Bad "$Service ($name) is running but UNHEALTHY - not restarting it automatically"
            return $false
        }
        'created' {
            Write-Act "$Service ($name) exists in 'created' state - starting the existing container"
            $r = Start-ExistingContainer -Name $name
            if ($r.ExitCode -ne 0) { Write-Bad "$Service ($name) failed to start."; return $false }
            $s2 = Wait-ForReady -Name $name -Budget $Budget
            if (Test-Ready -State $s2) { Write-Ok "$Service ($name) started and ready"; return $true }
            Write-Bad "$Service ($name) started but not ready: status=$($s2.Status) health=$($s2.Health)"
            return $false
        }
        'exited' {
            Write-Act "$Service ($name) is stopped - starting the existing container"
            $r = Start-ExistingContainer -Name $name
            if ($r.ExitCode -ne 0) { Write-Bad "$Service ($name) failed to start."; return $false }
            $s2 = Wait-ForReady -Name $name -Budget $Budget
            if (Test-Ready -State $s2) { Write-Ok "$Service ($name) started and ready"; return $true }
            Write-Bad "$Service ($name) started but not ready: status=$($s2.Status) health=$($s2.Health)"
            return $false
        }
        default {
            Write-Bad "$Service ($name) is in an unexpected state '$($state.Status)' - not acting on it"
            return $false
        }
    }
}

# One-shot semantics: exited(0) is SUCCESS and must be left alone.
function Resolve-OneShot {
    param([Parameter(Mandatory)][string]$Service, [Parameter(Mandatory)]$Map)
    $name = Resolve-ContainerName -Service $Service -Map $Map
    if (-not $name) {
        Write-Act "$Service is absent - creating it (compose up -d --no-recreate)"
        $r = New-ServiceContainer -Service $Service
        if ($r.ExitCode -ne 0) { Write-Bad "$Service could not be created."; return $false }
        Start-Sleep -Seconds 3
        $freshMap = Get-ComposeServiceMap
        $name = Resolve-ContainerName -Service $Service -Map $freshMap
        if (-not $name) { Write-Bad "$Service was created but no container could be discovered."; return $false }
    }

    $s = Get-ContainerState -Name $name
    if ($s.Status -eq 'exited' -and $s.ExitCode -eq 0) {
        Write-Ok "$Service ($name) already completed successfully (exited 0) - not restarted"
        return $true
    }
    if ($s.Status -eq 'running') { Write-Ok "$Service ($name) is running (initialization in progress)"; return $true }
    if ($s.Status -eq 'exited') { Write-Bad "$Service ($name) failed: exit code $($s.ExitCode)"; return $false }
    if ($s.Status -eq 'created') {
        Write-Act "$Service ($name) never ran - starting it once"
        $r = Start-ExistingContainer -Name $name
        if ($r.ExitCode -ne 0) { Write-Bad "$Service ($name) failed to start."; return $false }
        Start-Sleep -Seconds 5
        $s2 = Get-ContainerState -Name $name
        if ($s2.Status -eq 'running' -or ($s2.Status -eq 'exited' -and $s2.ExitCode -eq 0)) { Write-Ok "$Service ($name) initialization completed"; return $true }
        Write-Bad "$Service ($name) did not complete: status=$($s2.Status) exit=$($s2.ExitCode)"
        return $false
    }
    Write-Bad "$Service ($name) is in an unexpected state '$($s.Status)'"
    return $false
}

# =============================================================================
Write-Host "Orqentra local stack startup (state-first)" -ForegroundColor White
Write-Host "  compose dir : $ComposeDir"
Write-Host "  repo root   : $RepoRoot"
Write-Host "  excluded    : $($IntentionallyExcluded -join ', ') (disposable dev Vault and optional tooling)"

if (-not (Test-Path -LiteralPath (Join-Path $ComposeDir 'docker-compose.yml'))) {
    Stop-Stack -Message "No docker-compose.yml under '$ComposeDir'." -Guidance @(
        "Expected <repo>\infra\docker. Override with -ComposeDir if your layout differs."
    )
}

$probe = Invoke-Docker -DockerArgs @('version', '--format', '{{.Server.Version}}')
if ($probe.ExitCode -ne 0) {
    Stop-Stack -Message "Docker is not responding." -Guidance @(
        "Start Docker Desktop and wait for 'Engine running', then re-run this script."
    )
}

if (-not $VaultAddress) {
    $vaultPort = $env:VAULT_PERSISTENT_PORT
    if ([string]::IsNullOrWhiteSpace($vaultPort)) { $vaultPort = '8210' }
    $VaultAddress = "http://127.0.0.1:$vaultPort"
}

$serviceMap = Get-ComposeServiceMap

# -----------------------------------------------------------------------------
Write-Section "PHASE 1 - infrastructure and durable Vault"
# -----------------------------------------------------------------------------
$failed = @()
foreach ($svc in ($InfrastructureServices + @($DurableVaultService))) {
    if (-not (Resolve-ServiceState -Service $svc -Map $serviceMap -Budget ([math]::Min(120, $TimeoutSec)))) { $failed += $svc }
}
if ($failed.Count -gt 0) {
    Stop-Stack -Message ("Required infrastructure not ready: {0}." -f ($failed -join ', ')) -Guidance @(
        "Inspect with:  docker inspect <container>",
        "Read logs with:  docker logs <container>",
        "An UNHEALTHY container is reported, never auto-restarted - diagnose it first."
    )
}

Write-Section "PHASE 1b - one-shot initialization"
$serviceMap = Get-ComposeServiceMap
$oneShotFailed = @()
foreach ($svc in $OneShotServices) {
    if (-not (Resolve-OneShot -Service $svc -Map $serviceMap)) { $oneShotFailed += $svc }
}
if ($oneShotFailed.Count -gt 0) {
    Stop-Stack -Message ("One-shot initialization failed: {0}." -f ($oneShotFailed -join ', ')) -Guidance @(
        "Read logs with:  docker logs <container>",
        "These apply the Kafka topics and the ClickHouse schema."
    )
}

# -----------------------------------------------------------------------------
Write-Section "PHASE 2 - six-stage normalization pipeline"
# -----------------------------------------------------------------------------
Write-Host "  order: ingest -> validate -> resolve -> classify -> enrich -> store"
$serviceMap = Get-ComposeServiceMap
$pipelineFailed = @()
foreach ($svc in $PipelineServices) {
    if (-not (Resolve-ServiceState -Service $svc -Map $serviceMap -Budget ([math]::Min(120, $TimeoutSec)))) { $pipelineFailed += $svc }
}
if ($pipelineFailed.Count -gt 0) {
    Stop-Stack -Message ("Pipeline service(s) not ready: {0}." -f ($pipelineFailed -join ', ')) -Guidance @(
        "Inspect with:  docker inspect <container>",
        "Read logs with:  docker logs <container>",
        "validate, resolve and store all depend on redis being healthy - check redis first."
    )
}
Write-Ok "all six pipeline stages are running"

# -----------------------------------------------------------------------------
Write-Section "PHASE 3 - durable Vault state (read-only)"
# -----------------------------------------------------------------------------
# A running container is NOT sufficient: this Vault's healthcheck maps sealed and
# uninitialized to HTTP 200, so "healthy" only proves the process is listening.
$sealStatus = $null
try { $sealStatus = Invoke-RestMethod -Uri "$VaultAddress/v1/sys/seal-status" -TimeoutSec 10 -ErrorAction Stop }
catch {
    Stop-Stack -Message "Durable Vault at $VaultAddress is not answering seal-status." -Guidance @(
        "Check:  docker logs $DurableVaultService",
        "This script never unseals Vault - that is an operator action."
    )
}

if (-not $sealStatus.initialized) {
    Stop-Stack -Message "Durable Vault is NOT initialized; connector credentials cannot be served." -Guidance @(
        "Run the one-time operator ceremony, dot-sourced:",
        "  . .\infra\docker\vault\bootstrap-local.ps1 -Action init"
    )
}

if ($sealStatus.sealed) {
    Write-Warn "Durable Vault is SEALED. Docker services are up, but connector credentials are unavailable."
    Write-Host ""
    Write-Host "ACTION REQUIRED - operator unseal (this script will not do it for you):" -ForegroundColor Yellow
    Write-Host "  . .\infra\docker\vault\bootstrap-local.ps1 -Action unseal" -ForegroundColor Yellow
    Write-Host "  . .\infra\docker\vault\bootstrap-local.ps1 -Action policies" -ForegroundColor Yellow
    Write-Host "  .\scripts\run-api-local.ps1" -ForegroundColor Yellow
    exit 2
}
Write-Ok "durable Vault is initialized and unsealed"

# -----------------------------------------------------------------------------
Write-Section "READY"
# -----------------------------------------------------------------------------
if ($script:MutatingCalls.Count -eq 0) {
    Write-Ok "no container was started, created or modified - the stack was already healthy"
}
else {
    Write-Host "  lifecycle actions taken ($($script:MutatingCalls.Count)):"
    foreach ($c in $script:MutatingCalls) { Write-Host "    $c" }
}
Write-Host ""
Write-Host "  The disposable dev-mode Vault was intentionally NOT managed."
Write-Host "  This script does not start the API or the frontend. To run the API:"
Write-Host "    . .\infra\docker\vault\bootstrap-local.ps1 -Action policies"
Write-Host "    .\scripts\run-api-local.ps1"
Write-Host ""
exit 0
