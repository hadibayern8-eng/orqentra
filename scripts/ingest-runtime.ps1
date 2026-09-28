<#
.SYNOPSIS
    LOCAL DEVELOPMENT operator tool for the orqentra-ingest CONTAINER's authenticated runtime
    configuration (Item 12, S5b): validate, render, snapshot, activate, rollback, status.
    Never prints a secret.

.DESCRIPTION
    The S5 ingest refuses to start without:

        JWT_PUBLIC_KEY, JWT_ISSUER                 IAM's PUBLIC verification key and the issuer
        POSTGRES_HOST/PORT/DB                      the development database, in the Docker network
        POSTGRES_USER=orqentra_ingest              a LITERAL in docker-compose.ingest-auth.yml
        POSTGRES_PASSWORD                          the orqentra_ingest password - secret

    INJECTION PATH (the narrowest one Docker Compose supports without a tracked secret):

        $HOME\.orqentra-pg-ingest.xml (DPAPI)  --scripts/ingest-db-credential.ps1 -Action load-->
        this process: ORQENTRA_PG_INGEST_PASSWORD
        iam-jwt-keys.ps1 -Action load-api (PUBLIC half) --> ORQENTRA_INGEST_JWT_PUBLIC_KEY / _ISSUER
            --> the environment of ONE `docker compose` child process (never its arguments)
            --> ${...:?} interpolation in infra/docker/docker-compose.ingest-auth.yml
            --> the orqentra-ingest container's environment

    Nothing is written to any file. infra/docker/.env is NOT a source for these names: the tool
    refuses to run if .env defines any of them. It also refuses to run while another service's
    secret is present in its own environment (the docker CLI inherits it), so the only secret the
    compose process can hold is ingest's own.

    ACCEPTED LOCAL-DEVELOPMENT LIMITATION. A container's environment is part of its Docker
    configuration and is visible to anyone who can run `docker inspect` - which on this machine is
    the same principal that can already read every container's secrets, including the database
    owner's POSTGRES_PASSWORD. This is the existing trust boundary of the local Docker stack.

    RECREATION. `docker start` / a reboot keeps the container's recorded environment, so the daily
    start-local-stack.ps1 path is unaffected. Only RECREATING the container needs this tool; a plain
    `docker compose up --force-recreate orqentra-ingest` without it would start the S5 image without
    its settings, and that image then REFUSES TO START - it never falls back to anonymous ingest.

    THERE IS NO AUTH-OPTIONAL MODE. -Action rollback restores the PRE-CUTOVER IMAGE that was
    snapshotted before activation. That is an explicit, confirmed return to the previous build, not a
    configuration switch, and it is never taken automatically.

.PARAMETER Action
    validate  Resolve and check every input; print presence/identity only. No Docker call.
    render    Resolve the container environment through `docker compose config` and print a safe
              summary (names, non-secret values, short SHA-256 fingerprints of secrets).
    snapshot  Tag the current, still-UNAUTHENTICATED orqentra-ingest:local as orqentra-ingest:pre-s5.
    activate  Build the S5 image and recreate ONLY orqentra-ingest with the authenticated config, then
              prove /health answers and an anonymous POST /v1/events is refused with 401.
    rollback  Retag orqentra-ingest:pre-s5 as :local and recreate ingest WITHOUT the overlay.
              Requires -ConfirmRollbackToPreS5Image.
    status    Which image and which configuration the ingest container runs (names only).
#>
[CmdletBinding()]
param(
    [ValidateSet('validate', 'render', 'snapshot', 'activate', 'rollback', 'status')]
    [string]$Action = 'validate',

    [string]$EnvFile,
    [string]$StoreDir,
    [string]$IngestUrl = 'http://127.0.0.1:3001',
    [switch]$ConfirmRollbackToPreS5Image,

    # Test seams. Normal operation never sets these.
    [string]$DockerCommand = 'docker',
    [string]$ComposeDir,
    [int]$HealthTimeoutSeconds = 180
)

$RepoRoot = Split-Path -Parent $PSScriptRoot
if (-not $ComposeDir) { $ComposeDir = Join-Path $RepoRoot 'infra\docker' }
if (-not $EnvFile)    { $EnvFile = Join-Path $ComposeDir '.env' }

$Service        = 'orqentra-ingest'
$Container      = 'orqentra-ingest'
$LocalImage     = 'orqentra-ingest:local'
$SnapshotImage  = 'orqentra-ingest:pre-s5'
$OverlayFile    = 'docker-compose.ingest-auth.yml'
$RuntimeRole    = 'orqentra_ingest'
$InjectedNames  = @('ORQENTRA_PG_INGEST_PASSWORD', 'ORQENTRA_INGEST_JWT_PUBLIC_KEY', 'ORQENTRA_INGEST_JWT_ISSUER')

# Other services' secrets. The docker CLI inherits this process's environment, so none may be here.
$ForeignSecrets = @(
    'IamServiceToken__ClientSecret', 'SERVICE_PRINCIPAL_SECRET_HASH',
    'ORQENTRA_PG_APP_PASSWORD', 'ORQENTRA_PG_IAM_PASSWORD',
    'ORQENTRA_VAULT_APP_TOKEN', 'ORQENTRA_VAULT_IAM_TOKEN', 'ORQENTRA_MIGRATION_VAULT_TOKEN',
    'JWT_PRIVATE_KEY', 'PGPASSWORD', 'POSTGRES_PASSWORD', 'FLYWAY_PASSWORD'
)
# Names that would describe an unauthenticated mode. Their presence anywhere is a refusal.
$BypassNames = @('AUTH_OPTIONAL', 'ALLOW_ANONYMOUS_INGEST', 'DISABLE_SERVICE_TOKEN_VALIDATION', 'INGEST_AUTH_DISABLED')

. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')

function Stop-Runtime {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

function Get-Fingerprint {
    param([string]$Value)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return (([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Value))) -replace '-', '').Substring(0, 12).ToLower()) }
    finally { $sha.Dispose() }
}

function Invoke-Docker {
    param([string[]]$Arguments, [hashtable]$Environment = @{}, [switch]$InComposeDir)
    $p = @{ FilePath = $DockerCommand; ArgumentList = $Arguments; Environment = $Environment }
    if ($InComposeDir) { $p['WorkingDirectory'] = $ComposeDir }
    return Invoke-NativeWithStdin @p
}

function Get-ComposeFileArgs {
    param([switch]$WithAuthOverlay)
    $files = @('-f', 'docker-compose.yml')
    if (Test-Path -LiteralPath (Join-Path $ComposeDir 'docker-compose.override.yml')) { $files += @('-f', 'docker-compose.override.yml') }
    if ($WithAuthOverlay) { $files += @('-f', $OverlayFile) }
    return @('compose', '--env-file', $EnvFile) + $files
}

<#
    Resolves the three injected values, refusing on every unsafe input. Returns a hashtable destined
    ONLY for the docker compose child's environment.
#>
function Resolve-InjectedEnvironment {
    foreach ($n in $ForeignSecrets) {
        if (-not [string]::IsNullOrEmpty([Environment]::GetEnvironmentVariable($n, 'Process'))) {
            Stop-Runtime "$n is present in this environment. It belongs to another service (or is a privileged credential) and the docker CLI would inherit it. Open a clean shell and re-run."
        }
    }
    foreach ($n in $BypassNames) {
        if ($null -ne [Environment]::GetEnvironmentVariable($n, 'Process')) {
            Stop-Runtime "$n is set. There is no unauthenticated ingest mode, and a variable claiming one is refused."
        }
    }
    if (-not (Test-Path -LiteralPath $EnvFile)) { Stop-Runtime "Compose env file not found: $EnvFile" }
    foreach ($line in [IO.File]::ReadAllLines($EnvFile)) {
        $k = ($line -split '=', 2)[0].Trim()
        if ($InjectedNames -contains $k -or $BypassNames -contains $k) {
            Stop-Runtime "$EnvFile defines $k. Ingest runtime settings come only from this tool, never from .env. Remove that line."
        }
    }
    if (-not (Test-Path -LiteralPath (Join-Path $ComposeDir $OverlayFile))) { Stop-Runtime "Compose overlay not found: $OverlayFile" }

    # 1. The orqentra_ingest password - its own DPAPI store, never .env.
    if ([string]::IsNullOrWhiteSpace($env:ORQENTRA_PG_INGEST_PASSWORD)) {
        $credArgs = @{ Action = 'load' }
        if ($StoreDir) { $credArgs['StoreDir'] = $StoreDir }
        & (Join-Path $PSScriptRoot 'ingest-db-credential.ps1') @credArgs | Out-Null
    }
    if ([string]::IsNullOrWhiteSpace($env:ORQENTRA_PG_INGEST_PASSWORD)) {
        Stop-Runtime @"
The orqentra_ingest database credential is not available.

The S5 ingest connects as a DIRECT LOGIN of orqentra_ingest, whose password is stored DPAPI-encrypted
outside the repository by the role provisioning step:

    .\scripts\ingest-db-credential.ps1 -Action status
    .\scripts\ingest-db-credential.ps1 -Action provision-role

Refusing to fall back to any other database identity.
"@
    }

    # 2. IAM's PUBLIC key + issuer. An already-populated environment wins, as in run-api-local.ps1.
    if ([string]::IsNullOrWhiteSpace($env:Jwt__PublicKey) -or [string]::IsNullOrWhiteSpace($env:Jwt__Issuer)) {
        & (Join-Path $PSScriptRoot 'iam-jwt-keys.ps1') -Action load-api | Out-Null
    }
    if ([string]::IsNullOrWhiteSpace($env:Jwt__PublicKey) -or [string]::IsNullOrWhiteSpace($env:Jwt__Issuer)) {
        Stop-Runtime 'Could not load orqentra-iam''s PUBLIC verification key and issuer. Inspect: . .\scripts\iam-jwt-keys.ps1 -Action status'
    }
    if ($env:Jwt__PublicKey -match 'PRIVATE KEY' -or $env:Jwt__PublicKey -notmatch 'BEGIN PUBLIC KEY') {
        Stop-Runtime 'The verification key is not a public-only PEM. orqentra-ingest must only ever receive the PUBLIC half.'
    }

    return @{
        ORQENTRA_PG_INGEST_PASSWORD    = $env:ORQENTRA_PG_INGEST_PASSWORD
        # One line with literal \n escapes, the form the ingest schema accepts, so no newline has to
        # survive compose interpolation.
        ORQENTRA_INGEST_JWT_PUBLIC_KEY = (($env:Jwt__PublicKey.Trim() -replace "`r`n", "`n") -replace "`n", '\n')
        ORQENTRA_INGEST_JWT_ISSUER     = $env:Jwt__Issuer
    }
}

function Test-ImageExists {
    param([string]$Image)
    return ((Invoke-Docker -Arguments @('image', 'inspect', '--format', '{{.Id}}', $Image)).ExitCode -eq 0)
}

# Reads the container's recorded environment IN MEMORY and returns only NAMES plus the role - never a value.
function Get-ContainerAuthState {
    $r = Invoke-Docker -Arguments @('inspect', '--format', '{{range .Config.Env}}{{println .}}{{end}}', $Container)
    if ($r.ExitCode -ne 0) { return [pscustomobject]@{ Exists = $false; Authenticated = $false; Names = @(); Role = $null } }
    $names = @(); $role = $null
    foreach ($line in ($r.StdOut -split "`r?`n")) {
        if ($line -notmatch '^([A-Za-z_][A-Za-z0-9_]*)=(.*)$') { continue }
        $names += $Matches[1]
        if ($Matches[1] -eq 'POSTGRES_USER') { $role = $Matches[2] }
    }
    return [pscustomobject]@{ Exists = $true; Authenticated = ($names -contains 'JWT_PUBLIC_KEY' -and $role -eq $RuntimeRole); Names = $names; Role = $role }
}

function Wait-IngestHealthy {
    $deadline = (Get-Date).AddSeconds($HealthTimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $h = Invoke-WebRequest -Uri "$IngestUrl/health" -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop
            if ($h.StatusCode -eq 200) { return $true }
        }
        catch { }
        Start-Sleep -Seconds 2
    }
    return $false
}

<# An anonymous POST /v1/events must be refused with exactly 401 + WWW-Authenticate: Bearer. #>
function Test-AnonymousRefused {
    try {
        $null = Invoke-WebRequest -Uri "$IngestUrl/v1/events" -Method Post -Body '{}' -ContentType 'application/json' -UseBasicParsing -TimeoutSec 10 -ErrorAction Stop
        return $false
    }
    catch [System.Net.WebException] {
        $resp = $_.Exception.Response
        if (-not $resp) { return $false }
        return ([int]$resp.StatusCode -eq 401 -and $resp.Headers['WWW-Authenticate'] -eq 'Bearer')
    }
    catch { return $false }
}

switch ($Action) {

    'validate' {
        $inj = Resolve-InjectedEnvironment
        Write-Host 'validate_only: true'
        Write-Host "POSTGRES_USER: $RuntimeRole"
        Write-Host 'POSTGRES_HOST: postgres'
        Write-Host 'POSTGRES_DB: orqentra'
        Write-Host 'ORQENTRA_PG_INGEST_PASSWORD_present: true'
        Write-Host 'JWT_PUBLIC_KEY_present: true'
        Write-Host 'JWT_PUBLIC_KEY_is_public_only: true'
        Write-Host "JWT_ISSUER: $($inj.ORQENTRA_INGEST_JWT_ISSUER)"
        Write-Host "compose_overlay: $OverlayFile"
        Write-Host 'foreign_secrets_present: false'
        Write-Host 'auth_optional_supported: false'
        $inj = $null
    }

    'render' {
        $inj = Resolve-InjectedEnvironment
        $r = Invoke-Docker -Arguments ((Get-ComposeFileArgs -WithAuthOverlay) + @('config', '--format', 'json', $Service)) -Environment $inj -InComposeDir
        if ($r.ExitCode -ne 0) { Stop-Runtime 'docker compose could not render the authenticated ingest configuration.' }
        try { $cfg = $r.StdOut | ConvertFrom-Json } catch { Stop-Runtime 'docker compose returned configuration that is not JSON.' }
        $envObj = $cfg.services.$Service.environment
        if (-not $envObj) { Stop-Runtime 'The rendered configuration has no environment for orqentra-ingest.' }
        $names = @($envObj.PSObject.Properties.Name | Sort-Object)
        Write-Host "rendered_env_names: $($names -join ',')"
        foreach ($n in 'POSTGRES_USER', 'POSTGRES_HOST', 'POSTGRES_PORT', 'POSTGRES_DB', 'JWT_ISSUER') { Write-Host "${n}: $($envObj.$n)" }
        Write-Host "POSTGRES_PASSWORD_sha256_12: $(Get-Fingerprint ([string]$envObj.POSTGRES_PASSWORD))"
        Write-Host "JWT_PUBLIC_KEY_sha256_12: $(Get-Fingerprint ([string]$envObj.JWT_PUBLIC_KEY))"
        Write-Host "JWT_PUBLIC_KEY_is_public_only: $(([string]$envObj.JWT_PUBLIC_KEY) -match 'BEGIN PUBLIC KEY' -and ([string]$envObj.JWT_PUBLIC_KEY) -notmatch 'PRIVATE')"
        $cfg = $null; $envObj = $null; $inj = $null; $r = $null
    }

    'snapshot' {
        if (Test-ImageExists $SnapshotImage) {
            Stop-Runtime "$SnapshotImage already exists. The FIRST snapshot is the pre-cutover image of record and is never overwritten."
        }
        if (-not (Test-ImageExists $LocalImage)) { Stop-Runtime "$LocalImage does not exist; there is nothing to snapshot." }
        $state = Get-ContainerAuthState
        if ($state.Authenticated) {
            Stop-Runtime "The running ingest container is ALREADY the authenticated configuration, so $LocalImage is not the pre-cutover image. Refusing to record it as one."
        }
        $t = Invoke-Docker -Arguments @('tag', $LocalImage, $SnapshotImage)
        if ($t.ExitCode -ne 0) { Stop-Runtime "docker tag $LocalImage $SnapshotImage failed." }
        Write-Host "Snapshotted the pre-cutover ingest image as $SnapshotImage." -ForegroundColor Green
    }

    'activate' {
        if (-not (Test-ImageExists $SnapshotImage)) {
            Stop-Runtime "No pre-cutover snapshot ($SnapshotImage). Take it first so a rollback target exists: .\scripts\ingest-runtime.ps1 -Action snapshot"
        }
        $inj = Resolve-InjectedEnvironment
        Write-Host 'Building the S5 ingest image and recreating ONLY orqentra-ingest with the authenticated configuration ...' -ForegroundColor Cyan
        $up = Invoke-Docker -Arguments ((Get-ComposeFileArgs -WithAuthOverlay) + @('up', '-d', '--build', '--no-deps', '--force-recreate', $Service)) -Environment $inj -InComposeDir
        $inj = $null
        if ($up.ExitCode -ne 0) {
            Stop-Runtime "docker compose up failed for $Service. Nothing else was touched. To return to the previous build: .\scripts\ingest-runtime.ps1 -Action rollback -ConfirmRollbackToPreS5Image"
        }
        if (-not (Wait-IngestHealthy)) {
            Stop-Runtime "orqentra-ingest did not become healthy within ${HealthTimeoutSeconds}s. It fails closed on bad configuration (see: docker logs $Container). No fallback was taken. Rollback, if chosen: .\scripts\ingest-runtime.ps1 -Action rollback -ConfirmRollbackToPreS5Image"
        }
        Write-Host '  /health: 200'
        if (-not (Test-AnonymousRefused)) {
            Stop-Runtime 'orqentra-ingest is healthy but did NOT refuse an anonymous POST /v1/events with 401 + WWW-Authenticate: Bearer. STOP: treat ingest as not cut over.'
        }
        Write-Host '  anonymous POST /v1/events: 401 (WWW-Authenticate: Bearer)'
        Write-Host 'orqentra-ingest is running the authenticated configuration.' -ForegroundColor Green
    }

    'rollback' {
        if (-not $ConfirmRollbackToPreS5Image) {
            Stop-Runtime "Rollback restores the PRE-CUTOVER ingest image, which does NOT authenticate. Re-run with -ConfirmRollbackToPreS5Image if that is the decision."
        }
        if (-not (Test-ImageExists $SnapshotImage)) { Stop-Runtime "No pre-cutover snapshot ($SnapshotImage) exists to roll back to." }
        Write-Host "Restoring the pre-cutover ingest image ($SnapshotImage). This is the previous BUILD, not an optional-auth mode." -ForegroundColor Yellow
        $t = Invoke-Docker -Arguments @('tag', $SnapshotImage, $LocalImage)
        if ($t.ExitCode -ne 0) { Stop-Runtime "docker tag $SnapshotImage $LocalImage failed." }
        $up = Invoke-Docker -Arguments ((Get-ComposeFileArgs) + @('up', '-d', '--no-build', '--no-deps', '--force-recreate', $Service)) -InComposeDir
        if ($up.ExitCode -ne 0) { Stop-Runtime "docker compose up failed while restoring $Service." }
        if (-not (Wait-IngestHealthy)) { Stop-Runtime "The restored ingest did not become healthy within ${HealthTimeoutSeconds}s. See: docker logs $Container" }
        Write-Host 'Pre-cutover ingest restored. The API keeps sending service tokens; this build ignores them.' -ForegroundColor Yellow
    }

    'status' {
        $state = Get-ContainerAuthState
        Write-Host ''
        Write-Host 'orqentra-ingest runtime' -ForegroundColor Cyan
        Write-Host "  container          : $(if ($state.Exists) { 'present' } else { 'absent' })"
        Write-Host "  authenticated conf : $($state.Authenticated)"
        Write-Host "  database role      : $(if ($state.Role) { $state.Role } else { '(none)' })"
        Write-Host "  snapshot $SnapshotImage : $(Test-ImageExists $SnapshotImage)"
        Write-Host ''
    }
}
