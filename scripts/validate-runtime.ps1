<#
.SYNOPSIS
    LOCAL DEVELOPMENT operator tool for the orqentra-validate CONTAINER's contract-database runtime
    configuration (runtime event-type enforcement, E5): validate, render, snapshot, activate, rollback,
    status. Never prints a secret.

.DESCRIPTION
    Since E3, orqentra-validate refuses to start without:

        POSTGRES_HOST/PORT/DB                      the development database, in the Docker network
        POSTGRES_USER=orqentra_validate            a LITERAL in docker-compose.validate-db.yml
        POSTGRES_PASSWORD                          the orqentra_validate password - secret

    and then verifies the role's F5 posture (H1c-F5: three connectors columns + four declaration-history columns,
    V042 present) before its Kafka consumer exists. There is no permissive mode: without that configuration the
    enforcing image does not start at all.

    INJECTION PATH (the narrowest one Docker Compose supports without a tracked secret):

        $HOME\.orqentra-pg-validate.xml (DPAPI)  --scripts/validate-db-credential.ps1 -Action load-->
        this process, briefly: ORQENTRA_PG_VALIDATE_PASSWORD (moved into a hashtable and cleared at once)
            --> the environment of ONE `docker compose` child process (never its arguments)
            --> ${...:?} interpolation in infra/docker/docker-compose.validate-db.yml
            --> the orqentra-validate container's environment

    Nothing is written to any file. infra/docker/.env is NOT a source for that name: the tool refuses to run
    if .env defines it. It also refuses to run while another service's secret, a privileged credential, an
    exported POSTGRES_USER or an already-set ORQENTRA_PG_VALIDATE_PASSWORD is present in its environment (the
    docker CLI would inherit it), so the only secret the compose process can hold is validate's own.

    ACTIVATION PRECONDITIONS (all fail closed, in order): a pre-E3 snapshot exists; the F5 grant script is the
    committed blob; the PRE-F4 RAW-BACKLOG BARRIER is proven drained (see below); the environment and .env are
    clean; the overlay is byte-identical to the reviewed version; the DPAPI credential loads;
    scripts/validate-db-credential.ps1 -Action verify-role PASSES (exact F5 posture, scram direct login,
    denials) - run as a child process that alone receives the database owner's password, read in memory from
    the compose env file; the Dockerfile exists. Only then is ONLY
    orqentra-validate rebuilt and recreated with the overlay, and activation is complete only when
    /health/ready reports ready with contract_database_verified true and the container's recorded
    POSTGRES_USER is orqentra_validate. This tool never grants or repairs a privilege.

    ACCEPTED LOCAL-DEVELOPMENT LIMITATION. A container's environment is part of its Docker configuration and
    is visible to anyone who can run `docker inspect` - the same principal that can already read every
    container's secrets on this machine. This is the existing trust boundary of the local Docker stack; this
    tool does not pretend to be stronger than it.

    THE PRE-F4 RAW-BACKLOG BARRIER (H1c-F5). activate always builds the CURRENT source, and since H1c-F5 that
    source REQUIRES the raw-hop event_type_fence_generation header: an unfenced (pre-F4) raw record is refused
    structurally by design. So EVERY activation by this tool is an F5 activation, and it is refused unless
    services/orqentra-validate/tools/raw-backlog-barrier proves, from Kafka itself, that the validate consumer
    group's committed offset is >= the captured barrier on EVERY raw partition (a partition that held no record
    below its barrier needs none). Offsets are compared exactly (BigInt), never by time. There is no force, skip
    or override - not as a switch, not as an environment variable.

        cutover order (an E6 operational requirement - the barrier is only valid this way):
          1. legacy (unfenced) ingest QUIESCED - the orqentra-ingest container is not running;
          2. -Action barrier-capture   (refused while orqentra-ingest runs, before or after the read);
          3. F4 ingest becomes authoritative (scripts/ingest-runtime.ps1 builds the fenced source);
          4. the PRE-F5 validate drains past the barrier (watch with -Action barrier-status);
          5. -Action activate          (refused until the barrier is drained).
        A rolling state in which old and F4 ingest both produce after the capture is NOT safe. Never reset the
        validate group's offsets between steps 2 and 5: committed offsets are the whole proof.

    THERE IS NO ENFORCEMENT-OPTIONAL MODE. -Action rollback restores the PRE-E3 IMAGE snapshotted before
    activation - an explicit, confirmed return to the previous BUILD, never a configuration switch, never
    taken automatically. Rollback in real development belongs to the separately authorized E6 runbook.

.PARAMETER Action
    validate  Resolve and check every input; print presence/identity only. No Docker call.
    render    Resolve the container environment through `docker compose config` and print a safe summary
              (names, non-secret values, a short SHA-256 fingerprint of the password).
    snapshot  Tag the current, still-PERMISSIVE validate image as <image>:pre-e3 (never overwritten).
    barrier-capture  Capture the pre-F4 raw-backlog barrier (cluster id, every raw partition's log-start/log-end
              offsets, the validate group) into $HOME\.orqentra-validate-raw-barrier.json. Refused while
              orqentra-ingest is running, and never overwrites an existing barrier.
    barrier-status   Read-only: verify the barrier against the cluster now (drained / refused, and why).
    activate  The preconditions above, then rebuild and recreate ONLY orqentra-validate with the overlay.
    rollback  Retag <image>:pre-e3 as the service image and recreate validate WITHOUT the overlay.
              Requires -ConfirmRollbackToPreE3Image.
    status    Read-only: credential artifact state, barrier artifact state, container, recorded role, overlay
              active, image, readiness.
#>
[CmdletBinding()]
param(
    [ValidateSet('validate', 'render', 'snapshot', 'barrier-capture', 'barrier-status', 'activate', 'rollback', 'status')]
    [string]$Action = 'validate',

    [string]$EnvFile,
    [string]$StoreDir,
    [string]$ValidateUrl = 'http://127.0.0.1:3002',
    [switch]$ConfirmRollbackToPreE3Image,

    # The database verify-role targets (passed through to scripts/validate-db-credential.ps1).
    [string]$PostgresContainer = 'orqentra-postgres',
    [string]$Database = 'orqentra',
    [string]$OwnerUser = 'orqentra_dev',
    [switch]$AllowNonDevDatabase,

    # The Kafka listener the raw-backlog barrier reads from this host (the compose EXTERNAL listener).
    [string]$KafkaBootstrap = 'localhost:29092',

    # Test seams. Normal operation never sets these.
    [string]$DockerCommand = 'docker',
    [string]$CredentialDockerCommand = 'docker',
    [string]$ComposeDir,
    [string]$NodeCommand = 'node',
    [int]$HealthTimeoutSeconds = 180
)

$RepoRoot = Split-Path -Parent $PSScriptRoot
if (-not $ComposeDir) { $ComposeDir = Join-Path $RepoRoot 'infra\docker' }
if (-not $EnvFile)    { $EnvFile = Join-Path $ComposeDir '.env' }

$Service       = 'orqentra-validate'
$OverlayFile   = 'docker-compose.validate-db.yml'
# SHA-256 of the reviewed overlay (line endings normalized to LF). A permanent test pins this to the tracked
# file, so the overlay cannot change without this tool - and its review - changing with it.
$OverlaySha256 = '1333a881e91f64cd7ebbe979e0405ee57ccdd576a846f209708bbaeb426af260'
$RuntimeRole   = 'orqentra_validate'
$InjectedName  = 'ORQENTRA_PG_VALIDATE_PASSWORD'
$CredentialTool = Join-Path $PSScriptRoot 'validate-db-credential.ps1'
$GrantRelPath  = 'infra/docker/postgres/operator/orqentra_validate_grants.sql'
# The raw-backlog barrier (H1c-F5): the validate consumer group is a LITERAL (docker-compose.yml sets exactly this),
# the CLI is the committed tool, and the artifact lives beside validate's credential, outside the repository.
$ConsumerGroup = 'orqentra-validate'
$IngestService = 'orqentra-ingest'
$ValidateDir   = Join-Path $RepoRoot 'services\orqentra-validate'
$BarrierCli    = Join-Path $ValidateDir 'tools\raw-backlog-barrier\cli.ts'
$BarrierPath   = Join-Path $(if ($StoreDir) { $StoreDir } else { $env:USERPROFILE }) '.orqentra-validate-raw-barrier.json'

# Other services' secrets and privileged credentials. The docker CLI inherits this process's environment,
# so none may be here.
$ForeignSecrets = @(
    'IamServiceToken__ClientSecret', 'SERVICE_PRINCIPAL_SECRET_HASH',
    'ORQENTRA_PG_APP_PASSWORD', 'ORQENTRA_PG_IAM_PASSWORD', 'ORQENTRA_PG_INGEST_PASSWORD',
    'ORQENTRA_INGEST_JWT_PUBLIC_KEY', 'ORQENTRA_INGEST_JWT_ISSUER',
    'ORQENTRA_VAULT_APP_TOKEN', 'ORQENTRA_VAULT_IAM_TOKEN', 'ORQENTRA_MIGRATION_VAULT_TOKEN',
    'JWT_PRIVATE_KEY', 'PGPASSWORD', 'POSTGRES_PASSWORD', 'FLYWAY_PASSWORD'
)
# Identity overrides that must not be present: the role is a literal in the overlay, and the validate
# password is loaded ONLY by this tool from validate's own DPAPI store.
$IdentityOverrides = @('POSTGRES_USER', $InjectedName)
# Names that would describe a permissive / unverified validate. No such switch exists in validate (a
# permanent allowlist test pins every variable the service reads); their mere presence is refused.
$BypassNames = @(
    'VALIDATE_ENFORCEMENT_DISABLED', 'DISABLE_EVENT_TYPE_ENFORCEMENT', 'EVENT_TYPE_ENFORCEMENT_DISABLED',
    'EVENT_TYPE_ENFORCEMENT_OPTIONAL', 'ALLOW_PERMISSIVE_CONTRACT', 'VALIDATE_PERMISSIVE_MODE',
    'SKIP_CONTRACT_POSTURE_CHECK', 'SKIP_DB_POSTURE_CHECK', 'CONTRACT_LOOKUP_DISABLED',
    # H1c-F5: the raw-backlog activation barrier has no bypass either.
    'SKIP_RAW_BACKLOG_BARRIER', 'RAW_BACKLOG_BARRIER_DISABLED', 'VALIDATE_SKIP_BACKLOG', 'FORCE_F5_ACTIVATION'
)

. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')

function Stop-Runtime {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

function Get-Sha256Hex {
    param([byte[]]$Bytes)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return (([BitConverter]::ToString($sha.ComputeHash($Bytes))) -replace '-', '').ToLower() }
    finally { $sha.Dispose() }
}
function Get-Fingerprint { param([string]$Value) return (Get-Sha256Hex ([Text.Encoding]::UTF8.GetBytes($Value))).Substring(0, 12) }

function Invoke-Docker {
    param([string[]]$Arguments, [hashtable]$Environment = @{}, [switch]$InComposeDir)
    $p = @{ FilePath = $DockerCommand; ArgumentList = $Arguments; Environment = $Environment }
    if ($InComposeDir) { $p['WorkingDirectory'] = $ComposeDir }
    return Invoke-NativeWithStdin @p
}

function Get-ComposeFileArgs {
    param([switch]$WithDbOverlay)
    $files = @('-f', 'docker-compose.yml')
    if (Test-Path -LiteralPath (Join-Path $ComposeDir 'docker-compose.override.yml')) { $files += @('-f', 'docker-compose.override.yml') }
    if ($WithDbOverlay) { $files += @('-f', $OverlayFile) }
    return @('compose', '--env-file', $EnvFile) + $files
}

function Assert-CleanEnvironment {
    foreach ($n in $ForeignSecrets) {
        if (-not [string]::IsNullOrEmpty([Environment]::GetEnvironmentVariable($n, 'Process'))) {
            Stop-Runtime "$n is present in this environment. It belongs to another service (or is a privileged credential) and the docker CLI would inherit it. Open a clean shell and re-run."
        }
    }
    foreach ($n in $IdentityOverrides) {
        if ($null -ne [Environment]::GetEnvironmentVariable($n, 'Process')) {
            Stop-Runtime "$n is set in this environment. The validate role is a literal and its password is loaded only by this tool from validate's DPAPI store. Open a clean shell and re-run."
        }
    }
    foreach ($n in $BypassNames) {
        if ($null -ne [Environment]::GetEnvironmentVariable($n, 'Process')) {
            Stop-Runtime "$n is set. There is no permissive or unverified validate mode, and a variable claiming one is refused."
        }
    }
    if (-not (Test-Path -LiteralPath $EnvFile)) { Stop-Runtime "Compose env file not found: $EnvFile" }
    foreach ($line in [IO.File]::ReadAllLines($EnvFile)) {
        $k = ($line -split '=', 2)[0].Trim()
        if ($k -eq $InjectedName -or $BypassNames -contains $k) {
            Stop-Runtime "$EnvFile defines $k. Validate's runtime database password comes only from this tool, and no permissive switch exists. Remove that line."
        }
    }
}

function Assert-OverlayReviewed {
    $path = Join-Path $ComposeDir $OverlayFile
    if (-not (Test-Path -LiteralPath $path)) { Stop-Runtime "Compose overlay not found: $OverlayFile" }
    $text = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($path)) -replace "`r`n", "`n"
    if ((Get-Sha256Hex ([Text.Encoding]::UTF8.GetBytes($text))) -ne $OverlaySha256) {
        Stop-Runtime "$OverlayFile is not the reviewed overlay (its digest differs). Refusing to run a modified runtime configuration."
    }
}

function Assert-GrantScriptCommitted {
    $headBlob = (& git -C $RepoRoot rev-parse "HEAD:$GrantRelPath" 2>$null)
    $fileBlob = (& git -C $RepoRoot hash-object -- (Join-Path $RepoRoot ($GrantRelPath -replace '/', '\')) 2>$null)
    if (-not $headBlob -or $headBlob.Trim() -ne ([string]$fileBlob).Trim()) {
        Stop-Runtime "The F5 grant script differs from the committed version (or is not committed). Refusing to run against an unreviewed privilege authority."
    }
}

<#
    Resolves the one injected value, refusing on every unsafe input. Returns a hashtable destined ONLY for the
    docker compose child's environment; this process's copy is cleared immediately.
#>
function Resolve-InjectedEnvironment {
    Assert-CleanEnvironment
    Assert-OverlayReviewed
    $credArgs = @{ Action = 'load' }
    if ($StoreDir) { $credArgs['StoreDir'] = $StoreDir }
    & $CredentialTool @credArgs | Out-Null
    $pw = [Environment]::GetEnvironmentVariable($InjectedName, 'Process')
    [Environment]::SetEnvironmentVariable($InjectedName, $null, 'Process')
    if ([string]::IsNullOrWhiteSpace($pw)) {
        Stop-Runtime @"
The orqentra_validate database credential is not available.

Since E3, orqentra-validate connects as a DIRECT LOGIN of orqentra_validate, whose password is stored
DPAPI-encrypted outside the repository by the role provisioning step:

    .\scripts\validate-db-credential.ps1 -Action status
    .\scripts\validate-db-credential.ps1 -Action provision-role

Refusing to fall back to any other database identity or to a permissive mode (there is none).
"@
    }
    return @{ $InjectedName = $pw }
}

# The owner password, read IN MEMORY from the compose env file, for the verify-role child only.
function Get-OwnerPasswordFromEnvFile {
    foreach ($line in [IO.File]::ReadAllLines($EnvFile)) {
        if ($line -match '^\s*POSTGRES_PASSWORD\s*=\s*(.+)$') {
            $v = $Matches[1].Trim().Trim('"').Trim("'")
            if ($v) { return $v }
        }
    }
    Stop-Runtime "$EnvFile has no POSTGRES_PASSWORD for the database owner, so the role cannot be verified before activation."
}

function Invoke-VerifyRole {
    $toolArgs = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $CredentialTool, '-Action', 'verify-role',
                  '-PostgresContainer', $PostgresContainer, '-Database', $Database, '-OwnerUser', $OwnerUser,
                  '-DockerCommand', $CredentialDockerCommand)
    if ($StoreDir) { $toolArgs += @('-StoreDir', $StoreDir) }
    if ($AllowNonDevDatabase) { $toolArgs += '-AllowNonDevDatabase' }
    $r = Invoke-NativeWithStdin -FilePath 'powershell.exe' -ArgumentList $toolArgs -Environment @{ PGPASSWORD = (Get-OwnerPasswordFromEnvFile) }
    foreach ($line in ($r.StdOut -split "`r?`n")) { if ($line.Trim()) { Write-Host "    $line" } }
    return ($r.ExitCode -eq 0)
}

# The image of THIS service, read from the resolved model. (`config --images <svc>` also lists the images of
# the service's dependencies, in no stable order, so it cannot name the validate image.) The resolved model
# carries interpolated .env values: it is parsed in memory and never printed, not even on failure.
function Get-ServiceImage {
    $r = Invoke-Docker -Arguments ((Get-ComposeFileArgs) + @('config', '--format', 'json')) -InComposeDir
    $img = $null
    if ($r.ExitCode -eq 0) {
        try { $img = [string](($r.StdOut | ConvertFrom-Json).services.$Service.image) } catch { $img = $null }
    }
    $r = $null
    if ([string]::IsNullOrWhiteSpace($img)) { Stop-Runtime "docker compose could not resolve the $Service image name." }
    return $img.Trim()
}
function Get-SnapshotImage { param([string]$Image) return (($Image -replace ':[^:/]+$', '') + ':pre-e3') }

function Test-ImageExists {
    param([string]$Image)
    return ((Invoke-Docker -Arguments @('image', 'inspect', '--format', '{{.Id}}', $Image)).ExitCode -eq 0)
}

# The service's container through compose (project-scoped), and its recorded environment read IN MEMORY:
# only NAMES, the role and the image are returned - never a value.
function Get-ContainerState {
    $ps = Invoke-Docker -Arguments ((Get-ComposeFileArgs) + @('ps', '-a', '-q', $Service)) -InComposeDir
    $id = ($ps.StdOut -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 1)
    if ($ps.ExitCode -ne 0 -or -not $id) { return [pscustomobject]@{ Exists = $false; Enforcing = $false; Names = @(); Role = $null; Image = $null; Status = $null } }
    $r = Invoke-Docker -Arguments @('inspect', '--format', '{{.Config.Image}}|{{.State.Status}}{{println}}{{range .Config.Env}}{{println .}}{{end}}', $id.Trim())
    if ($r.ExitCode -ne 0) { return [pscustomobject]@{ Exists = $false; Enforcing = $false; Names = @(); Role = $null; Image = $null; Status = $null } }
    $lines = @($r.StdOut -split "`r?`n")
    $head = ($lines[0] -split '\|', 2)
    $names = @(); $role = $null
    foreach ($line in ($lines | Select-Object -Skip 1)) {
        if ($line -notmatch '^([A-Za-z_][A-Za-z0-9_]*)=(.*)$') { continue }
        $names += $Matches[1]
        if ($Matches[1] -eq 'POSTGRES_USER') { $role = $Matches[2] }
    }
    return [pscustomobject]@{
        Exists = $true; Names = $names; Role = $role; Image = $head[0]; Status = $(if ($head.Count -gt 1) { $head[1] } else { $null })
        Enforcing = ($role -eq $RuntimeRole -and $names -contains 'POSTGRES_PASSWORD')
    }
}

# Whether a compose service's container is RUNNING. Absent = not running. A docker failure is NOT "not running".
function Test-ServiceRunning {
    param([string]$Name)
    $ps = Invoke-Docker -Arguments ((Get-ComposeFileArgs) + @('ps', '-a', '-q', $Name)) -InComposeDir
    if ($ps.ExitCode -ne 0) { Stop-Runtime "docker compose could not list the $Name container; refusing to assume it is stopped." }
    $id = ($ps.StdOut -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 1)
    if (-not $id) { return $false }
    $r = Invoke-Docker -Arguments @('inspect', '--format', '{{.State.Running}}', $id.Trim())
    if ($r.ExitCode -ne 0) { Stop-Runtime "docker could not inspect the $Name container; refusing to assume it is stopped." }
    $state = [string](($r.StdOut -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 1))
    if ($state.Trim() -notin 'true', 'false') { Stop-Runtime "docker reported no running state for the $Name container; refusing to assume it is stopped." }
    return ($state.Trim() -eq 'true')
}

# The validate consumer group the composed service will use - it must be the literal the barrier is measured for.
function Assert-ComposedConsumerGroup {
    $r = Invoke-Docker -Arguments ((Get-ComposeFileArgs) + @('config', '--format', 'json')) -InComposeDir
    $group = $null
    if ($r.ExitCode -eq 0) {
        try { $group = [string](($r.StdOut | ConvertFrom-Json).services.$Service.environment.KAFKA_CONSUMER_GROUP) } catch { $group = $null }
    }
    $r = $null
    # Unset means validate's own default, which is the same literal.
    if (-not [string]::IsNullOrEmpty($group) -and $group -ne $ConsumerGroup) {
        Stop-Runtime "The composed orqentra-validate consumer group is not $ConsumerGroup. The raw-backlog barrier is measured for that group only."
    }
}

# Runs the committed barrier CLI. Its stdout is ONE closed line; the exit code is the verdict.
function Invoke-BarrierCli {
    param([string]$Command)
    if (-not (Test-Path -LiteralPath $BarrierCli)) {
        Stop-Runtime "The committed raw-backlog barrier tool is missing ($BarrierCli). Refusing to proceed without it."
    }
    $fileFlag = if ($Command -eq 'capture') { '--out' } else { '--artifact' }
    $r = Invoke-NativeWithStdin -FilePath $NodeCommand -WorkingDirectory $ValidateDir -ArgumentList @(
        '-r', 'ts-node/register/transpile-only', $BarrierCli, $Command,
        '--brokers', $KafkaBootstrap, '--group', $ConsumerGroup, $fileFlag, $BarrierPath)
    $line = (($r.StdOut -split "`r?`n") | Where-Object { $_ -match '^BARRIER_' } | Select-Object -First 1)
    return [pscustomobject]@{ ExitCode = $r.ExitCode; Line = $(if ($line) { $line.Trim() } else { 'BARRIER_ERROR no_verdict' }) }
}

<#
    THE F5 ACTIVATION GATE. Refuses unless the barrier CLI reports BARRIER_DRAINED with exit 0 for the literal group.
    No artifact, a corrupt or foreign artifact, any partition below its barrier, a missing group offset, a changed
    partition set, Kafka unreachable, or any other answer: refused. There is no override.
#>
function Assert-BarrierDrained {
    if (-not (Test-Path -LiteralPath $BarrierPath)) {
        Stop-Runtime "No pre-F4 raw-backlog barrier at $BarrierPath. This validate build REQUIRES event_type_fence_generation and would refuse every unfenced pre-F4 raw record. Follow the cutover: quiesce legacy ingest, -Action barrier-capture, make F4 ingest authoritative, let the current validate drain, then activate. Nothing was built or recreated."
    }
    Assert-ComposedConsumerGroup
    $v = Invoke-BarrierCli -Command 'verify'
    if ($v.ExitCode -ne 0 -or $v.Line -notmatch '^BARRIER_DRAINED partitions=\d+ vacuous=\d+$') {
        Stop-Runtime "The pre-F4 raw backlog is NOT proven drained ($($v.Line)). Refusing to activate the F5 validate; nothing was built or recreated. Check with: .\scripts\validate-runtime.ps1 -Action barrier-status"
    }
    Write-Host "  raw-backlog barrier: $($v.Line)"
}

function Get-Readiness {
    try {
        $h = Invoke-WebRequest -Uri "$ValidateUrl/health/ready" -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop
        $j = $h.Content | ConvertFrom-Json
        return [pscustomobject]@{ Reachable = $true; Ready = ($j.ready -eq $true); DatabaseVerified = ($j.contract_database_verified -eq $true) }
    }
    catch { return [pscustomobject]@{ Reachable = $false; Ready = $false; DatabaseVerified = $false } }
}

function Wait-Ready {
    param([switch]$LivenessOnly)
    $deadline = (Get-Date).AddSeconds($HealthTimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ($LivenessOnly) {
            try { if ((Invoke-WebRequest -Uri "$ValidateUrl/health" -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop).StatusCode -eq 200) { return $true } } catch { }
        }
        else {
            $r = Get-Readiness
            if ($r.Ready -and $r.DatabaseVerified) { return $true }
        }
        Start-Sleep -Seconds 2
    }
    return $false
}

switch ($Action) {

    'validate' {
        $inj = Resolve-InjectedEnvironment
        Write-Host 'validate_only: true'
        Write-Host "POSTGRES_USER: $RuntimeRole"
        Write-Host 'POSTGRES_HOST: postgres'
        Write-Host 'POSTGRES_DB: orqentra'
        Write-Host "$($InjectedName)_present: true"
        Write-Host "compose_overlay: $OverlayFile (reviewed digest)"
        Write-Host 'foreign_secrets_present: false'
        Write-Host 'permissive_mode_supported: false'
        $inj = $null
    }

    'render' {
        $inj = Resolve-InjectedEnvironment
        $r = Invoke-Docker -Arguments ((Get-ComposeFileArgs -WithDbOverlay) + @('config', '--format', 'json', $Service)) -Environment $inj -InComposeDir
        if ($r.ExitCode -ne 0) { Stop-Runtime 'docker compose could not render the validate contract-database configuration.' }
        try { $cfg = $r.StdOut | ConvertFrom-Json } catch { Stop-Runtime 'docker compose returned configuration that is not JSON.' }
        $envObj = $cfg.services.$Service.environment
        if (-not $envObj) { Stop-Runtime 'The rendered configuration has no environment for orqentra-validate.' }
        $names = @($envObj.PSObject.Properties.Name | Sort-Object)
        Write-Host "rendered_env_names: $($names -join ',')"
        foreach ($n in 'POSTGRES_USER', 'POSTGRES_HOST', 'POSTGRES_PORT', 'POSTGRES_DB') { Write-Host "${n}: $($envObj.$n)" }
        Write-Host "POSTGRES_PASSWORD_sha256_12: $(Get-Fingerprint ([string]$envObj.POSTGRES_PASSWORD))"
        $cfg = $null; $envObj = $null; $inj = $null; $r = $null
    }

    'snapshot' {
        $image = Get-ServiceImage
        $snapshot = Get-SnapshotImage $image
        if (Test-ImageExists $snapshot) {
            Stop-Runtime "$snapshot already exists. The FIRST snapshot is the pre-E3 image of record and is never overwritten."
        }
        if (-not (Test-ImageExists $image)) { Stop-Runtime "$image does not exist; there is nothing to snapshot." }
        if ((Get-ContainerState).Enforcing) {
            Stop-Runtime "The running validate container ALREADY has the contract-database configuration, so $image is not the pre-E3 image. Refusing to record it as one."
        }
        $t = Invoke-Docker -Arguments @('tag', $image, $snapshot)
        if ($t.ExitCode -ne 0) { Stop-Runtime "docker tag $image $snapshot failed." }
        Write-Host "Snapshotted the pre-E3 validate image as $snapshot." -ForegroundColor Green
    }

    'barrier-capture' {
        if (Test-Path -LiteralPath $BarrierPath) {
            Stop-Runtime "A raw-backlog barrier already exists at $BarrierPath. The FIRST capture is the barrier of record and is never overwritten."
        }
        if (Test-ServiceRunning $IngestService) {
            Stop-Runtime "$IngestService is RUNNING. The barrier is valid only if NO legacy (unfenced) ingest can produce after it: stop ingest first, capture, then start the F4 ingest. Nothing was captured."
        }
        Assert-ComposedConsumerGroup
        $c = Invoke-BarrierCli -Command 'capture'
        if ($c.ExitCode -ne 0 -or $c.Line -notmatch '^BARRIER_CAPTURED partitions=\d+$') {
            Stop-Runtime "The raw-backlog barrier was NOT captured ($($c.Line))."
        }
        # Re-checked AFTER the read: an ingest that started during the capture could have produced past the barrier.
        if (Test-ServiceRunning $IngestService) {
            Remove-Item -LiteralPath $BarrierPath -Force -ErrorAction SilentlyContinue
            Stop-Runtime "$IngestService started while the barrier was being captured. The capture was DISCARDED; stop ingest and capture again."
        }
        Write-Host "$($c.Line) -> $BarrierPath" -ForegroundColor Green
        Write-Host 'Next: start the F4 (fenced) ingest, let the CURRENT validate drain, then -Action barrier-status / -Action activate.'
    }

    'barrier-status' {
        if (-not (Test-Path -LiteralPath $BarrierPath)) { Stop-Runtime "No raw-backlog barrier at $BarrierPath." }
        $v = Invoke-BarrierCli -Command 'verify'
        Write-Host $v.Line
        if ($v.ExitCode -ne 0) { exit 1 }
    }

    'activate' {
        $image = Get-ServiceImage
        $snapshot = Get-SnapshotImage $image
        if (-not (Test-ImageExists $snapshot)) {
            Stop-Runtime "No pre-E3 snapshot ($snapshot). Take it first so a rollback target exists: .\scripts\validate-runtime.ps1 -Action snapshot"
        }
        Assert-GrantScriptCommitted
        Assert-BarrierDrained
        $inj = Resolve-InjectedEnvironment
        Write-Host '  verify-role (F5 posture, scram direct login, denials):'
        if (-not (Invoke-VerifyRole)) {
            $inj = $null
            Stop-Runtime 'orqentra_validate did not verify. Refusing to start the enforcing image; nothing was built or recreated. Inspect: .\scripts\validate-db-credential.ps1 -Action status -IncludeDatabase'
        }
        if (-not (Test-Path -LiteralPath (Join-Path $RepoRoot 'infra\docker\Dockerfile.pipeline-service'))) {
            $inj = $null
            Stop-Runtime 'The pipeline-service Dockerfile is missing; the validate image cannot be built.'
        }
        Write-Host 'Building the validate image and recreating ONLY orqentra-validate with the contract-database overlay ...' -ForegroundColor Cyan
        $up = Invoke-Docker -Arguments ((Get-ComposeFileArgs -WithDbOverlay) + @('up', '-d', '--build', '--no-deps', '--force-recreate', $Service)) -Environment $inj -InComposeDir
        $inj = $null
        if ($up.ExitCode -ne 0) {
            Stop-Runtime "docker compose up failed for $Service. Nothing else was touched. To return to the previous build: .\scripts\validate-runtime.ps1 -Action rollback -ConfirmRollbackToPreE3Image"
        }
        if (-not (Wait-Ready)) {
            Stop-Runtime "orqentra-validate did not report ready with a verified contract database within ${HealthTimeoutSeconds}s. It fails closed on bad configuration or posture (see its container logs). No fallback was taken."
        }
        Write-Host '  /health/ready: ready, contract_database_verified'
        $state = Get-ContainerState
        if (-not $state.Enforcing) {
            Stop-Runtime "The recreated validate container does not record POSTGRES_USER=$RuntimeRole with a password. STOP: treat validate as not activated."
        }
        Write-Host "  container POSTGRES_USER: $($state.Role)"
        Write-Host 'orqentra-validate is running with declaration enforcement and its verified contract database.' -ForegroundColor Green
    }

    'rollback' {
        if (-not $ConfirmRollbackToPreE3Image) {
            Stop-Runtime 'Rollback restores the PRE-E3 validate image, which does NOT enforce event-type declarations. Re-run with -ConfirmRollbackToPreE3Image if that is the decision.'
        }
        $image = Get-ServiceImage
        $snapshot = Get-SnapshotImage $image
        if (-not (Test-ImageExists $snapshot)) { Stop-Runtime "No pre-E3 snapshot ($snapshot) exists to roll back to." }
        Write-Host "Restoring the pre-E3 validate image ($snapshot). This is the previous BUILD, not a permissive mode of the current one." -ForegroundColor Yellow
        $t = Invoke-Docker -Arguments @('tag', $snapshot, $image)
        if ($t.ExitCode -ne 0) { Stop-Runtime "docker tag $snapshot $image failed." }
        $up = Invoke-Docker -Arguments ((Get-ComposeFileArgs) + @('up', '-d', '--no-build', '--no-deps', '--force-recreate', $Service)) -InComposeDir
        if ($up.ExitCode -ne 0) { Stop-Runtime "docker compose up failed while restoring $Service." }
        if (-not (Wait-Ready -LivenessOnly)) { Stop-Runtime "The restored validate did not answer /health within ${HealthTimeoutSeconds}s." }
        Write-Host 'Pre-E3 validate restored.' -ForegroundColor Yellow
    }

    'status' {
        Write-Host ''
        Write-Host 'orqentra-validate runtime' -ForegroundColor Cyan
        $storeDirShown = if ($StoreDir) { $StoreDir } else { $env:USERPROFILE }
        $artifact = Join-Path $storeDirShown '.orqentra-pg-validate.xml'
        Write-Host "  credential artifact   : $(if (Test-Path -LiteralPath $artifact) { 'present (value not read or displayed)' } else { 'absent' })"
        Write-Host "  raw-backlog barrier   : $(if (Test-Path -LiteralPath $BarrierPath) { 'captured (check with -Action barrier-status)' } else { 'not captured' })"
        $state = Get-ContainerState
        Write-Host "  container             : $(if ($state.Exists) { "present ($($state.Status))" } else { 'absent' })"
        Write-Host "  image                 : $(if ($state.Image) { $state.Image } else { '(none)' })"
        Write-Host "  database role         : $(if ($state.Role) { $state.Role } else { '(none)' })"
        Write-Host "  contract-db overlay   : $(if ($state.Enforcing) { 'active' } else { 'not active' })"
        $ready = Get-Readiness
        Write-Host "  readiness             : $(if (-not $ready.Reachable) { 'unreachable' } else { "ready=$($ready.Ready) contract_database_verified=$($ready.DatabaseVerified)" })"
        Write-Host ''
    }
}
