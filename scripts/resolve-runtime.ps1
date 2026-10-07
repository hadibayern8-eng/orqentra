<#
.SYNOPSIS
    Operator tool for the orqentra-resolve CONTAINER's persistent-entity-registry runtime (Build Order Step 13, S13-5):
    preflight, render, activate, deactivate, status. Never prints a secret.

.DESCRIPTION
    Since S13-4, orqentra-resolve runs the LEGACY resolver unless ENTITY_REGISTRY_PERSISTENT_ENABLED is exactly `true`;
    then it requires POSTGRES_HOST/PORT/DB, POSTGRES_USER=orqentra_resolve and POSTGRES_PASSWORD and refuses to start
    unless PostgreSQL reports the S13-2 posture and the frozen V044 contract.

    ACTIVATION IS EXPLICIT AND ONLY HERE. The base docker-compose.yml never sets the gate; a stored credential never
    activates anything. -Action activate is the ONE path that enables the persistent registry:

        $HOME\.orqentra-pg-resolve.xml (DPAPI) --scripts/resolve-db-credential.ps1 -Action load-->
        this process, briefly: ORQENTRA_PG_RESOLVE_PASSWORD (moved into a hashtable and cleared at once)
            + the operator's explicit -PostgresHost / -PostgresPort / -Database (no defaults: there is no tracked target)
            --> the environment of ONE `docker compose` child process (never its arguments)
            --> ${...:?} interpolation in infra/docker/docker-compose.resolve-db.yml (which also sets the gate and the
                literal role)
            --> the orqentra-resolve container's environment

    Nothing is written to any file. The tool refuses to run if infra/docker/.env (or this process's environment)
    already defines the injected names, the gate, POSTGRES_USER, another service's secret or a privileged credential:
    the only secret the compose child can hold is resolve's own.

    ACTIVATION PRECONDITIONS (all fail closed, in order, BEFORE anything is built or recreated): the environment and .env
    are clean; the overlay is byte-identical to the reviewed version; the S13-2 bootstrap and grant scripts are the
    committed blobs; the DPAPI credential loads; scripts/resolve-db-credential.ps1 -Action verify-role PASSES (exact
    posture, exact column matrix, frozen V044 contract incl. pg_trgm and the invoker guard, a scram direct login,
    denials, wrong password refused) - run as a child that alone receives the owner's password, read in memory from the
    compose env file. Only then is ONLY orqentra-resolve rebuilt and recreated with the overlay, and activation is
    complete only when /health/ready reports ready with entity_registry_persistent and entity_registry_database_healthy
    true and the container records POSTGRES_USER=orqentra_resolve and the gate. This tool never grants, repairs, creates
    a role or runs Flyway.

    -Action deactivate recreates ONLY orqentra-resolve WITHOUT the overlay and WITHOUT any injected value: the legacy
    resolver, the gate absent, no database configuration. It never touches the role, its password or the stored
    credential.

    ACCEPTED LOCAL-DEVELOPMENT LIMITATION. A container's environment is part of its Docker configuration and is visible
    to anyone who can run `docker inspect` - the existing trust boundary of the local Docker stack.

.PARAMETER Action
    preflight   Read-only: every activation precondition above, including verify-role. Builds and starts nothing.
    render      Resolve the overlay configuration through `docker compose config` and print a safe summary (names,
                non-secret values, a short SHA-256 fingerprint of the password).
    activate    The preconditions, then rebuild and recreate ONLY orqentra-resolve with the overlay; readiness proven.
    deactivate  Recreate ONLY orqentra-resolve without the overlay (legacy); readiness proven, no database setting.
    status      Read-only: credential artifact presence, container, recorded role, gate, readiness. Starts nothing.
#>
[CmdletBinding()]
param(
    [ValidateSet('preflight', 'render', 'activate', 'deactivate', 'status')]
    [string]$Action = 'status',

    [string]$EnvFile,
    [string]$StoreDir,
    [string]$ResolveUrl = 'http://127.0.0.1:3003',

    # The persistent-registry target. Required for preflight / render / activate: there is no tracked default target.
    [string]$PostgresHost,
    [string]$PostgresPort = '5432',
    [string]$Database,
    # The container the read-only verify-role child inspects (passed through to scripts/resolve-db-credential.ps1).
    [string]$PostgresContainer,
    [string]$OwnerUser = 'orqentra_dev',
    [switch]$AllowNonDevDatabase,

    # Test seams. Normal operation never sets these.
    [string]$DockerCommand = 'docker',
    [string]$CredentialDockerCommand = 'docker',
    [string]$ComposeDir,
    [int]$HealthTimeoutSeconds = 180
)

$RepoRoot = Split-Path -Parent $PSScriptRoot
if (-not $ComposeDir) { $ComposeDir = Join-Path $RepoRoot 'infra\docker' }
if (-not $EnvFile)    { $EnvFile = Join-Path $ComposeDir '.env' }

$Service        = 'orqentra-resolve'
$OverlayFile    = 'docker-compose.resolve-db.yml'
# SHA-256 of the reviewed overlay (line endings normalized to LF). A permanent guard pins this to the tracked file.
$OverlaySha256  = '649ea56a9441118adf5aba71de6031ce46f415b6e5136698ecf4247120af2389'
$RuntimeRole    = 'orqentra_resolve'
$GateName       = 'ENTITY_REGISTRY_PERSISTENT_ENABLED'
$GateValue      = 'true'
$PasswordName   = 'ORQENTRA_PG_RESOLVE_PASSWORD'
$TargetNames    = @('ORQENTRA_RESOLVE_PG_HOST', 'ORQENTRA_RESOLVE_PG_PORT', 'ORQENTRA_RESOLVE_PG_DB')
$CredentialTool = Join-Path $PSScriptRoot 'resolve-db-credential.ps1'
$AuthorityScripts = @('infra/docker/postgres/operator/orqentra_resolve_bootstrap.sql', 'infra/docker/postgres/operator/orqentra_resolve_grants.sql')

# Other services' secrets and privileged credentials. The docker CLI inherits this process's environment.
$ForeignSecrets = @(
    'IamServiceToken__ClientSecret', 'SERVICE_PRINCIPAL_SECRET_HASH',
    'ORQENTRA_PG_APP_PASSWORD', 'ORQENTRA_PG_IAM_PASSWORD', 'ORQENTRA_PG_INGEST_PASSWORD', 'ORQENTRA_PG_VALIDATE_PASSWORD',
    'ORQENTRA_PG_SCHEDULER_PASSWORD', 'ORQENTRA_INGEST_JWT_PUBLIC_KEY', 'ORQENTRA_INGEST_JWT_ISSUER',
    'ORQENTRA_VAULT_APP_TOKEN', 'ORQENTRA_VAULT_IAM_TOKEN', 'ORQENTRA_MIGRATION_VAULT_TOKEN',
    'JWT_PRIVATE_KEY', 'PGPASSWORD', 'POSTGRES_PASSWORD', 'FLYWAY_PASSWORD'
)
# Names only this tool may supply (the role is a literal in the overlay; the gate is set only by the overlay).
$IdentityOverrides = @('POSTGRES_USER', 'POSTGRES_HOST', 'POSTGRES_PORT', 'POSTGRES_DB', $GateName, $PasswordName) + $TargetNames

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
            Stop-Runtime "$n is set in this environment. The resolver role is a literal, the gate is set only by the overlay, and the password and target come only from this tool. Open a clean shell and re-run."
        }
    }
    if (-not (Test-Path -LiteralPath $EnvFile)) { Stop-Runtime "Compose env file not found: $EnvFile" }
    foreach ($line in [IO.File]::ReadAllLines($EnvFile)) {
        $k = ($line -split '=', 2)[0].Trim()
        if (@($PasswordName, $GateName) + $TargetNames -contains $k) {
            Stop-Runtime "$EnvFile defines $k. The persistent resolver's activation, target and password come only from this tool. Remove that line."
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

function Assert-AuthorityScriptsCommitted {
    foreach ($rel in $AuthorityScripts) {
        $headBlob = (& git -C $RepoRoot rev-parse "HEAD:$rel" 2>$null)
        $fileBlob = (& git -C $RepoRoot hash-object -- (Join-Path $RepoRoot ($rel -replace '/', '\')) 2>$null)
        if (-not $headBlob -or $headBlob.Trim() -ne ([string]$fileBlob).Trim()) {
            Stop-Runtime "$rel differs from the committed version (or is not committed). Refusing to run against an unreviewed authority."
        }
    }
}

function Assert-TargetParameters {
    if ([string]::IsNullOrWhiteSpace($PostgresHost)) { Stop-Runtime '-PostgresHost is required (the database host as seen from the resolver container). There is no tracked default target.' }
    if ($PostgresHost -notmatch '^[A-Za-z0-9][A-Za-z0-9.\-]*$') { Stop-Runtime '-PostgresHost is not a well-formed host name.' }
    if ($PostgresPort -notmatch '^[0-9]{1,5}$' -or [int]$PostgresPort -lt 1 -or [int]$PostgresPort -gt 65535) { Stop-Runtime '-PostgresPort is not a valid port.' }
    if ([string]::IsNullOrWhiteSpace($Database) -or $Database -notmatch '^[A-Za-z0-9_]+$') { Stop-Runtime '-Database is required and must be a plain identifier. There is no tracked default target.' }
    if ([string]::IsNullOrWhiteSpace($PostgresContainer)) { Stop-Runtime '-PostgresContainer is required for the read-only verify-role preflight.' }
}

<#
    Resolves the injected values, refusing on every unsafe input. Returns a hashtable destined ONLY for the docker compose
    child's environment; this process's copy of the password is cleared immediately.
#>
function Resolve-InjectedEnvironment {
    Assert-CleanEnvironment
    Assert-OverlayReviewed
    Assert-TargetParameters
    $credArgs = @{ Action = 'load' }
    if ($StoreDir) { $credArgs['StoreDir'] = $StoreDir }
    & $CredentialTool @credArgs | Out-Null
    $pw = [Environment]::GetEnvironmentVariable($PasswordName, 'Process')
    [Environment]::SetEnvironmentVariable($PasswordName, $null, 'Process')
    if ([string]::IsNullOrWhiteSpace($pw)) {
        Stop-Runtime @"
The orqentra_resolve database credential is not available (missing or undecryptable store).

    .\scripts\resolve-db-credential.ps1 -Action status
    .\scripts\resolve-db-credential.ps1 -Action provision-password -PostgresContainer <c> -Database <db>

Refusing to fall back to any other database identity or to the legacy resolver for an activation.
"@
    }
    return @{
        $PasswordName = $pw
        'ORQENTRA_RESOLVE_PG_HOST' = $PostgresHost
        'ORQENTRA_RESOLVE_PG_PORT' = $PostgresPort
        'ORQENTRA_RESOLVE_PG_DB'   = $Database
    }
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
    return ($r.ExitCode -is [int] -and $r.ExitCode -eq 0)
}

function Invoke-Preflight {
    Assert-AuthorityScriptsCommitted
    $inj = Resolve-InjectedEnvironment
    Write-Host '  verify-role (posture, column matrix, frozen V044 + pg_trgm + invoker guard, scram direct login, denials):'
    if (-not (Invoke-VerifyRole)) {
        $inj = $null
        Stop-Runtime 'orqentra_resolve did not verify. Refusing to activate the persistent resolver; nothing was built or recreated. Inspect: .\scripts\resolve-db-credential.ps1 -Action status -IncludeDatabase'
    }
    return $inj
}

# The service's container through compose (project-scoped), its recorded environment read IN MEMORY: only NAMES, the
# role, the gate value and the image are returned - never a secret.
function Get-ContainerState {
    $none = [pscustomobject]@{ Exists = $false; Names = @(); Role = $null; Gate = $null; HasPassword = $false; Image = $null; Status = $null }
    $ps = Invoke-Docker -Arguments ((Get-ComposeFileArgs) + @('ps', '-a', '-q', $Service)) -InComposeDir
    $id = ($ps.StdOut -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 1)
    if ($ps.ExitCode -ne 0 -or -not $id) { return $none }
    $r = Invoke-Docker -Arguments @('inspect', '--format', '{{.Config.Image}}|{{.State.Status}}{{println}}{{range .Config.Env}}{{println .}}{{end}}', $id.Trim())
    if ($r.ExitCode -ne 0) { return $none }
    $lines = @($r.StdOut -split "`r?`n")
    $head = ($lines[0] -split '\|', 2)
    $names = @(); $role = $null; $gate = $null
    foreach ($line in ($lines | Select-Object -Skip 1)) {
        if ($line -notmatch '^([A-Za-z_][A-Za-z0-9_]*)=(.*)$') { continue }
        $names += $Matches[1]
        if ($Matches[1] -eq 'POSTGRES_USER') { $role = $Matches[2] }
        if ($Matches[1] -eq $GateName) { $gate = $Matches[2] }
    }
    $r = $null; $lines = $null
    return [pscustomobject]@{
        Exists = $true; Names = $names; Role = $role; Gate = $gate; HasPassword = ($names -contains 'POSTGRES_PASSWORD')
        Image = $head[0]; Status = $(if ($head.Count -gt 1) { $head[1] } else { $null })
    }
}

function Get-Readiness {
    try {
        $h = Invoke-WebRequest -Uri "$ResolveUrl/health/ready" -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop
        $j = $h.Content | ConvertFrom-Json
        $names = @($j.PSObject.Properties.Name)
        return [pscustomobject]@{
            Reachable = $true; Ready = ($j.ready -eq $true)
            Persistent = ($j.entity_registry_persistent -eq $true)
            PersistentFieldPresent = ($names -contains 'entity_registry_persistent')
            DatabaseHealthy = ($j.entity_registry_database_healthy -eq $true)
        }
    }
    catch { return [pscustomobject]@{ Reachable = $false; Ready = $false; Persistent = $false; PersistentFieldPresent = $false; DatabaseHealthy = $false } }
}

function Wait-Ready {
    param([switch]$Persistent)
    $deadline = (Get-Date).AddSeconds($HealthTimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $r = Get-Readiness
        if ($Persistent -and $r.Ready -and $r.Persistent -and $r.DatabaseHealthy) { return $true }
        if (-not $Persistent -and $r.Ready -and -not $r.PersistentFieldPresent) { return $true }
        Start-Sleep -Seconds 2
    }
    return $false
}

switch ($Action) {

    'preflight' {
        $inj = Invoke-Preflight
        $inj = $null
        Write-Host 'preflight: PASSED (nothing built, started or changed)' -ForegroundColor Green
        Write-Host "  target: host=$PostgresHost port=$PostgresPort database=$Database role=$RuntimeRole (literal)"
        Write-Host "  compose_overlay: $OverlayFile (reviewed digest)"
    }

    'render' {
        $inj = Resolve-InjectedEnvironment
        $r = Invoke-Docker -Arguments ((Get-ComposeFileArgs -WithDbOverlay) + @('config', '--format', 'json', $Service)) -Environment $inj -InComposeDir
        $inj = $null
        if ($r.ExitCode -ne 0) { Stop-Runtime 'docker compose could not render the persistent resolver configuration.' }
        try { $cfg = $r.StdOut | ConvertFrom-Json } catch { Stop-Runtime 'docker compose returned configuration that is not JSON.' }
        $r = $null
        $envObj = $cfg.services.$Service.environment
        if (-not $envObj) { Stop-Runtime 'The rendered configuration has no environment for orqentra-resolve.' }
        $names = @($envObj.PSObject.Properties.Name | Sort-Object)
        Write-Host "rendered_env_names: $($names -join ',')"
        foreach ($n in $GateName, 'POSTGRES_USER', 'POSTGRES_HOST', 'POSTGRES_PORT', 'POSTGRES_DB') { Write-Host "${n}: $($envObj.$n)" }
        Write-Host "POSTGRES_PASSWORD_sha256_12: $(Get-Fingerprint ([string]$envObj.POSTGRES_PASSWORD))"
        $cfg = $null; $envObj = $null
    }

    'activate' {
        $inj = Invoke-Preflight
        if (-not (Test-Path -LiteralPath (Join-Path $RepoRoot 'infra\docker\Dockerfile.pipeline-service'))) {
            $inj = $null
            Stop-Runtime 'The pipeline-service Dockerfile is missing; the resolve image cannot be built.'
        }
        Write-Host 'Building the resolve image and recreating ONLY orqentra-resolve with the persistent-registry overlay ...' -ForegroundColor Cyan
        $up = Invoke-Docker -Arguments ((Get-ComposeFileArgs -WithDbOverlay) + @('up', '-d', '--build', '--no-deps', '--force-recreate', $Service)) -Environment $inj -InComposeDir
        if ($up.ExitCode -ne 0) {
            # Compose's own error lines only, with the injected password scrubbed defensively before anything is shown.
            $why = (($up.StdErr -split "`r?`n") | Where-Object { $_ -match '(?i)error|fail|dependency|unhealthy' } | Select-Object -Last 3) -join ' / '
            if ($inj[$PasswordName]) { $why = $why.Replace([string]$inj[$PasswordName], '[redacted]') }
            $inj = $null
            Stop-Runtime "docker compose up failed for $Service ($why). Nothing else was touched. Return to the legacy resolver with: .\scripts\resolve-runtime.ps1 -Action deactivate"
        }
        $inj = $null
        if (-not (Wait-Ready -Persistent)) {
            Stop-Runtime "orqentra-resolve did not report ready with entity_registry_persistent and entity_registry_database_healthy within ${HealthTimeoutSeconds}s. It fails closed on bad configuration, posture or schema (see its container logs). No fallback was taken; treat the persistent resolver as NOT activated."
        }
        Write-Host '  /health/ready: ready, entity_registry_persistent, entity_registry_database_healthy'
        $state = Get-ContainerState
        if ($state.Role -ne $RuntimeRole -or $state.Gate -ne $GateValue -or -not $state.HasPassword) {
            Stop-Runtime "The recreated container does not record POSTGRES_USER=$RuntimeRole, $GateName=$GateValue and a password. STOP: treat the persistent resolver as not activated."
        }
        Write-Host "  container POSTGRES_USER: $($state.Role); ${GateName}: $($state.Gate)"
        Write-Host 'orqentra-resolve is running with the persistent entity registry.' -ForegroundColor Green
    }

    'deactivate' {
        Assert-CleanEnvironment
        Write-Host 'Recreating ONLY orqentra-resolve WITHOUT the persistent-registry overlay (legacy resolver) ...' -ForegroundColor Cyan
        $up = Invoke-Docker -Arguments ((Get-ComposeFileArgs) + @('up', '-d', '--build', '--no-deps', '--force-recreate', $Service)) -InComposeDir
        if ($up.ExitCode -ne 0) { Stop-Runtime "docker compose up failed for $Service." }
        if (-not (Wait-Ready)) { Stop-Runtime "The legacy orqentra-resolve did not report ready within ${HealthTimeoutSeconds}s." }
        $state = Get-ContainerState
        if ($state.HasPassword -or $null -ne $state.Gate -or $state.Names -contains 'POSTGRES_HOST') {
            Stop-Runtime 'The recreated container still carries persistent-registry settings. STOP: inspect the compose files.'
        }
        Write-Host 'orqentra-resolve is running the legacy resolver (no gate, no database setting). The role and the stored credential are untouched.' -ForegroundColor Green
    }

    'status' {
        Write-Host ''
        Write-Host 'orqentra-resolve runtime' -ForegroundColor Cyan
        $storeDirShown = if ($StoreDir) { $StoreDir } else { $env:USERPROFILE }
        $artifact = Join-Path $storeDirShown '.orqentra-pg-resolve.xml'
        Write-Host "  credential artifact   : $(if (Test-Path -LiteralPath $artifact) { 'present (value not read or displayed; presence never activates anything)' } else { 'absent' })"
        $state = Get-ContainerState
        Write-Host "  container             : $(if ($state.Exists) { "present ($($state.Status))" } else { 'absent' })"
        Write-Host "  image                 : $(if ($state.Image) { $state.Image } else { '(none)' })"
        Write-Host "  database role         : $(if ($state.Role) { $state.Role } else { '(none)' })"
        Write-Host "  persistent registry   : $(if ($state.Gate -eq $GateValue) { 'ENABLED (overlay active)' } else { 'disabled (legacy resolver)' })"
        $ready = Get-Readiness
        Write-Host "  readiness             : $(if (-not $ready.Reachable) { 'unreachable' } else { "ready=$($ready.Ready) entity_registry_persistent=$($ready.Persistent) entity_registry_database_healthy=$($ready.DatabaseHealthy)" })"
        Write-Host ''
    }
}
