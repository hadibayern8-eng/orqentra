<#
.SYNOPSIS
    Launches the Orqentra API on the local host with the runtime configuration it cannot get
    from committed files. Contains NO secrets and prints none.

.DESCRIPTION
    Only Docker infrastructure auto-starts on this machine. The API does not, and the committed
    appsettings deliberately contain no usable secrets, so a host-launched API needs several
    things injected at start:

        1. ClickHouse settings   - appsettings ships an EMPTY CLICKHOUSE_PASSWORD, so an
                                   un-injected API gets HTTP 403 from ClickHouse, surfacing as a
                                   500 on any endpoint that reads events (e.g. GET /v1/connectors).
        2. Vault address         - appsettings points at the DISPOSABLE dev Vault used by tests.
                                   The durable local Vault (real connector credentials) is a
                                   different instance on its own port.
        3. Vault app token       - the restricted runtime identity. Never stored on disk.
        4. PostgreSQL password   - for the least-privilege runtime role, supplied out-of-band.
        5. JWT verification key  - orqentra-iam's PUBLIC key plus the shared issuer. Since Batch
                                   C2 the API has no signature bypass and REFUSES TO START
                                   without these, so an un-injected API does not boot at all.
        6. Ingest service token  - IamServiceToken__BaseUrl / __ClientId / __ClientSecret (Item 12,
                                   S5a/S5b). The API half of scripts/ingest-service-principal.ps1's
                                   DPAPI store supplies the id and the RAW secret, through this
                                   process's environment only - never a command-line argument. The
                                   API never receives the IAM-side verifier: the launcher refuses
                                   to start if SERVICE_PRINCIPAL_SECRET_HASH is present.

    Since the Phase C cutover the runtime secret store is Vault-backed:

        ISecretStore -> VaultSecretStore -> durable Vault -> connector credential

    so NO AES key is loaded, checked, or required here. The launcher explicitly clears any stale
    AES variable from the child environment to keep that invariant true even if the operator's
    shell still carries one.

    CONFIGURATION FLOW
        gitignored infra/docker/.env
                  -> safe allowlisted key/value parsing (never sourced/executed)
                  -> mapped to the application's names
                  -> this process's child environment
                  -> Orqentra API (foreground)

    TRUST BOUNDARY — read this before extending the script
      * Unsealing Vault is an OPERATOR responsibility and is NOT performed here. A durable
        (Raft) Vault always restarts SEALED and there is no auto-unseal mechanism.
      * This launcher only READS the unauthenticated seal status. If Vault is sealed it STOPS and
        tells the operator which approved workflow to run. It never unseals.
      * This launcher never receives, reads, mints, or stores the Vault ROOT token or the unseal
        key, and never touches the DPAPI-protected operator material. Privileged operations live
        in infra/docker/vault/bootstrap-local.ps1 and are invoked by the operator only.
      * The restricted ORQENTRA_VAULT_APP_TOKEN is CONSUMED from the environment. It is issued by
        the operator workflow and deliberately never written to .env or any file.

    SECURITY
      * infra/docker/.env is parsed as DATA. It is never dot-sourced and never passed to
        Invoke-Expression, so a malicious or malformed line cannot execute.
      * Only the keys in $AllowedEnvKeys are read. Everything else in .env (PostgreSQL, Redis,
        Pinecone, JWT, and notably VAULT_DEV_ROOT_TOKEN) is ignored and never imported.
      * No secret value is printed. Only presence/structural messages are emitted.
      * Missing required configuration fails closed BEFORE the API is launched.

.PARAMETER Port
    Loopback port to bind. Default 5000. If the port is already in use the script FAILS with a
    clear message; it never terminates the process that owns the port.

.PARAMETER VaultAddress
    Durable local Vault address. Defaults to VAULT_PERSISTENT_PORT from .env when present,
    otherwise http://127.0.0.1:8210 (the docker-compose default for orqentra-vault-persistent).

.PARAMETER IngestBaseUrl
    orqentra-ingest SERVICE BASE url (no /v1/events - the dispatcher appends that itself). This
    parameter wins, then an inherited Connectors__IngestBaseUrl from the calling shell, then
    http://127.0.0.1:3001 (the port scripts/start-local-stack.ps1 publishes ingest on). The API
    refuses to start without a valid value and has no appsettings default.

.PARAMETER Configuration
    Build configuration. Default Release, started by invoking the compiled DLL with `dotnet`
    rather than the apphost .exe, which a running instance would hold locked on Windows.

.PARAMETER EnvFile
    Path to the local env file. Defaults to infra/docker/.env in this repository.

.PARAMETER DisableOdooPolling
    Explicitly disables the Odoo background scheduler for this instance. The committed local
    default is ALREADY disabled, so this changes no approved behavior; it exists so a second
    instance can be launched safely even if a developer enabled polling in their own settings.

.PARAMETER SkipBuild
    Skip `dotnet build` and launch the existing compiled output.

.PARAMETER ValidateOnly
    Run every pre-flight check, print the structural result, then exit WITHOUT building, binding
    a port, or launching the API. Used by scripts/test-run-api-local.ps1.

.EXAMPLE
    # One-time per Vault restart, by the operator (privileged, dot-sourced):
    #   . .\infra\docker\vault\bootstrap-local.ps1 -Action unseal
    #   . .\infra\docker\vault\bootstrap-local.ps1 -Action policies
    # Then, in that same shell:
    .\scripts\run-api-local.ps1

.EXAMPLE
    .\scripts\run-api-local.ps1 -Port 5010 -DisableOdooPolling
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 65535)]
    [int]$Port = 5000,

    [string]$VaultAddress,

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$EnvFile,

    # PostgreSQL runtime identity. Defaults to the least-privilege runtime role: non-superuser,
    # non-BYPASSRLS, subject to Row-Level Security. The privileged development role is NOT the
    # default and must be requested explicitly (see -PostgresUser usage in the rollback note).
    [string]$PostgresUser = 'orqentra_api',

    # The orqentra-ingest service connector raw events are dispatched to. Connectors:IngestBaseUrl is
    # REQUIRED configuration with no tracked appsettings default — a repository default would silently
    # choose an ingest destination for every deployment that forgot to set one — so the LOCAL address is
    # supplied here.
    #
    # RESOLUTION ORDER, DELIBERATELY THE SAME SHAPE AS -VaultAddress: this parameter wins, then an
    # inherited Connectors__IngestBaseUrl from the calling shell, then the local stack's published ingest
    # port 3001 (scripts/start-local-stack.ps1). A bare default here would OVERWRITE a shell value the
    # operator had deliberately exported, which is why this parameter carries none - see section 3.
    [string]$IngestBaseUrl,

    # orqentra-iam base address the dispatcher obtains ingest service tokens from (Item 12, S5a D4 rule:
    # https, or http to loopback). SAME RESOLUTION SHAPE AS -IngestBaseUrl: this parameter wins, then an
    # inherited IamServiceToken__BaseUrl, then the loopback IAM port scripts/start-local-dev.ps1 uses.
    [string]$IamBaseUrl,

    # Test/advanced seam: where scripts/ingest-service-principal.ps1 keeps its DPAPI halves. Defaults
    # to the user profile; normal operation never sets it.
    [string]$ServicePrincipalStoreDir,

    # Connector Scheduler Identity (SI-2). Consulted ONLY when Odoo polling is effectively enabled (section 5e): where
    # scripts/scheduler-db-credential.ps1 keeps the orqentra_scheduler DPAPI credential (default: the user profile), and
    # the container whose database that credential is verified against before launch.
    [string]$SchedulerCredentialStoreDir,
    [string]$SchedulerPostgresContainer = 'orqentra-postgres',

    # Test seams. Normal operation never sets these: the scheduler credential tool, and the command that starts the
    # API child process.
    [string]$SchedulerCredentialTool,
    [string]$DotnetCommand = 'dotnet',

    [switch]$DisableOdooPolling,

    [switch]$SkipBuild,

    [switch]$ValidateOnly,

    # Normal local startup must target exactly the 'orqentra' database - see
    # scripts/lib/db-target-guard.ps1. This launcher remains useful for deliberate disposable/
    # test environments, so the guard can be overridden explicitly; scripts/start-local-dev.ps1
    # never supplies this switch.
    [switch]$AllowNonDevDatabase
)

# NOTE: deliberately not using $ErrorActionPreference = 'Stop'. This script drives native
# commands (dotnet) whose benign stderr would otherwise become terminating errors in Windows
# PowerShell 5.1. Failures are raised explicitly via Stop-Launcher below.

$RepoRoot = Split-Path -Parent $PSScriptRoot
if (-not $EnvFile) { $EnvFile = Join-Path $RepoRoot 'infra\docker\.env' }
$ApiProject = Join-Path $RepoRoot 'services\orqentra-api\src\OrqentraApi\OrqentraApi.csproj'
. (Join-Path $RepoRoot 'scripts\lib\db-target-guard.ps1')

# The approved operator workflow for the privileged steps this launcher refuses to perform.
$OperatorUnsealCommand = '. .\infra\docker\vault\bootstrap-local.ps1 -Action unseal'
$OperatorTokenCommand  = '. .\infra\docker\vault\bootstrap-local.ps1 -Action policies'

# Exactly the keys this wrapper may read out of .env. Anything else is ignored — in particular
# VAULT_DEV_ROOT_TOKEN (the disposable dev Vault's root token) must NEVER be imported here.
#
# POSTGRES_USER and POSTGRES_PASSWORD are deliberately ABSENT from this list. Those are the
# privileged development/superuser credentials for the container; importing them here would hand
# the API a BYPASSRLS identity and silently defeat Row-Level Security. The API's PostgreSQL
# password is supplied out-of-band through ORQENTRA_PG_APP_PASSWORD (see below), never from .env.
$AllowedEnvKeys = @(
    'CLICKHOUSE_HOST',
    'CLICKHOUSE_PORT',
    'CLICKHOUSE_DB',
    'CLICKHOUSE_USER',
    'CLICKHOUSE_PASSWORD',
    'POSTGRES_HOST',
    'POSTGRES_PORT',
    'POSTGRES_DB',
    'VAULT_PERSISTENT_PORT'
)

# The environment variable the operator uses to supply the runtime role's PostgreSQL password.
# It is read from the current process environment only: never from .env, never from source,
# never from appsettings, and it is never printed or logged.
$PgPasswordVar = 'ORQENTRA_PG_APP_PASSWORD'

<#
    Prints operator guidance and stops with a non-zero exit code.

    The message goes to the host rather than the error stream on purpose: PowerShell renders a long
    error record by interleaving the message with error metadata ("At line:.. + CategoryInfo .."),
    which splits multi-sentence guidance mid-thought and makes it hard for an operator to read. The
    non-zero exit code is what signals failure to callers and CI.
#>
function Stop-Launcher {
    param([string]$Message)
    Write-Host ""
    Write-Host "ERROR: $Message" -ForegroundColor Red
    exit 1
}

<#
    Parses a .env file as DATA. Never sources or evaluates it.
    Ignores blank lines, comments, and any key not present in -AllowedKeys.
#>
function Read-DotEnvAllowlisted {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string[]]$AllowedKeys
    )

    $values = @{}
    foreach ($rawLine in [System.IO.File]::ReadAllLines($Path)) {
        $line = $rawLine.Trim()
        if ($line.Length -eq 0)      { continue }   # blank
        if ($line.StartsWith('#'))   { continue }   # comment

        $separator = $line.IndexOf('=')
        if ($separator -lt 1)        { continue }   # not a key=value pair

        $key = $line.Substring(0, $separator).Trim()
        if ($AllowedKeys -notcontains $key) { continue }   # explicit allowlist

        $value = $line.Substring($separator + 1).Trim()
        # Strip one layer of matching surrounding quotes, if present.
        if ($value.Length -ge 2) {
            $first = $value[0]; $last = $value[$value.Length - 1]
            if (($first -eq '"' -and $last -eq '"') -or ($first -eq "'" -and $last -eq "'")) {
                $value = $value.Substring(1, $value.Length - 2)
            }
        }
        $values[$key] = $value
    }
    return $values
}

<#
    Reads Vault's UNAUTHENTICATED seal status. Requires no token and no privileged material.
    Returns 'unsealed', 'sealed', 'uninitialized', or 'unreachable'.
#>
function Get-VaultSealState {
    param([Parameter(Mandatory)][string]$Address)

    try {
        $response = Invoke-RestMethod -Method Get -Uri "$($Address.TrimEnd('/'))/v1/sys/seal-status" `
                                      -TimeoutSec 5 -ErrorAction Stop
    }
    catch {
        return 'unreachable'
    }

    if (-not $response.initialized) { return 'uninitialized' }
    if ($response.sealed)           { return 'sealed' }
    return 'unsealed'
}

# ── 1. Load local configuration ───────────────────────────────────────────────
if (-not (Test-Path $EnvFile)) {
    Stop-Launcher "Local env file not found: $EnvFile. Copy infra/docker/.env.example to infra/docker/.env and fill in local values."
}

$envValues = Read-DotEnvAllowlisted -Path $EnvFile -AllowedKeys $AllowedEnvKeys

# ── 2. Map local names to the application's names ─────────────────────────────
# Defaults mirror docker-compose.yml so host and container behave identically.
$chHost = if ($envValues['CLICKHOUSE_HOST']) { $envValues['CLICKHOUSE_HOST'] } else { 'localhost' }
$chPort = if ($envValues['CLICKHOUSE_PORT']) { $envValues['CLICKHOUSE_PORT'] } else { '8123' }
$chUser = if ($envValues['CLICKHOUSE_USER']) { $envValues['CLICKHOUSE_USER'] } else { 'orqentra_dev' }
$chDb   = if ($envValues['CLICKHOUSE_DB'])   { $envValues['CLICKHOUSE_DB'] }   else { 'orqentra' }
$chPass = $envValues['CLICKHOUSE_PASSWORD']

# Durable Vault: explicit parameter wins, then .env, then the compose default. NOT appsettings,
# which points at the disposable dev Vault used by automated tests.
if (-not $VaultAddress) {
    $vaultPort = if ($envValues['VAULT_PERSISTENT_PORT']) { $envValues['VAULT_PERSISTENT_PORT'] } else { '8210' }
    $VaultAddress = "http://127.0.0.1:$vaultPort"
}

# orqentra-ingest: explicit parameter wins, then an inherited Connectors__IngestBaseUrl, then the local
# stack's published port. Resolved HERE, before validate-only mode reports it and before section 9 exports
# it, so the value validate-only PRINTS is exactly the value a real run would USE. It is deliberately NOT
# read from .env: the ingest address is application configuration, not a Docker credential.
if (-not $IngestBaseUrl) { $IngestBaseUrl = $env:Connectors__IngestBaseUrl }
if (-not $IngestBaseUrl) { $IngestBaseUrl = 'http://127.0.0.1:3001' }

# orqentra-iam (service-token issuer): parameter, then inherited value, then start-local-dev's IAM port.
if (-not $IamBaseUrl) { $IamBaseUrl = $env:IamServiceToken__BaseUrl }
if (-not $IamBaseUrl) { $IamBaseUrl = 'http://127.0.0.1:3101' }

$clickHouseUrl = "http://${chHost}:${chPort}"

# ── 3. Fail closed on missing required configuration ──────────────────────────
# No empty password, no hardcoded password, no development fallback.
if ([string]::IsNullOrWhiteSpace($chPass)) {
    Stop-Launcher "Required local ClickHouse setting CLICKHOUSE_PASSWORD is missing or empty in $EnvFile. Refusing to start the API with an empty ClickHouse password."
}
if ([string]::IsNullOrWhiteSpace($chUser)) {
    Stop-Launcher "Required local ClickHouse setting CLICKHOUSE_USER is missing or empty in $EnvFile."
}
if ([string]::IsNullOrWhiteSpace($chDb)) {
    Stop-Launcher "Required local ClickHouse setting CLICKHOUSE_DB is missing or empty in $EnvFile."
}

Write-Host "ClickHouse configuration loaded."
Write-Host "Database configuration present."


# ── 4. Vault runtime identity (CONSUMED, never minted here) ───────────────────
# Issued by the operator workflow, which is the only thing holding the root token.
if ([string]::IsNullOrWhiteSpace($env:ORQENTRA_VAULT_APP_TOKEN)) {
    Stop-Launcher ("Restricted Vault runtime token ORQENTRA_VAULT_APP_TOKEN is not set in this shell. " +
                 "This launcher never mints tokens (that needs the root token). Run the approved operator " +
                 "workflow dot-sourced in this shell first: $OperatorTokenCommand")
}
Write-Host "Vault runtime token present."

# ── 5. Vault must already be unsealed — OPERATOR responsibility ───────────────
# A durable (Raft) Vault always restarts SEALED and nothing unseals it automatically. This is a
# read-only, unauthenticated status check: the launcher never unseals and never holds unseal material.
$sealState = Get-VaultSealState -Address $VaultAddress
switch ($sealState) {
    'unsealed' {
        Write-Host "Vault is unsealed."
    }
    'sealed' {
        Stop-Launcher ("Vault at $VaultAddress is SEALED. Unsealing is an operator action and this launcher " +
                     "will not perform it. Run the approved operator workflow dot-sourced: $OperatorUnsealCommand")
    }
    'uninitialized' {
        Stop-Launcher ("Vault at $VaultAddress is NOT INITIALIZED. Initialization is an operator security " +
                     "ceremony. See infra/docker/vault/bootstrap-local.ps1 -Action init")
    }
    default {
        Stop-Launcher ("Vault at $VaultAddress is unreachable. Start it first: " +
                     "docker compose --profile vault-persistent up -d orqentra-vault-persistent")
    }
}

# ── 5b. PostgreSQL runtime identity (least privilege, supplied out-of-band) ───
# Ordered AFTER the Vault gates on purpose: Vault seal state is the operator's most common
# stumbling block and its guidance must not be preempted by a credential check.
#
# appsettings.Development.json still carries a legacy privileged development connection string.
# It is superseded here: ConnectionStrings__Postgres is set as a process environment variable,
# which ASP.NET Core configuration ranks above appsettings, so the child process connects as the
# restricted runtime role. The password is never written to source, .env, or appsettings.
$pgHost = if ($envValues['POSTGRES_HOST']) { $envValues['POSTGRES_HOST'] } else { 'localhost' }
$pgPort = if ($envValues['POSTGRES_PORT']) { $envValues['POSTGRES_PORT'] } else { '5433' }
$pgDb   = if ($envValues['POSTGRES_DB'])   { $envValues['POSTGRES_DB'] }   else { 'orqentra' }

if ([string]::IsNullOrWhiteSpace($PostgresUser)) {
    Stop-Launcher "-PostgresUser must not be empty."
}

# Refuses a smoke/manual/unexpected database target unless -AllowNonDevDatabase was passed
# explicitly. Normal local startup targets exactly 'orqentra'. See db-target-guard.ps1.
try {
    Assert-NormalDatabaseTarget -Database $pgDb -LauncherName 'run-api-local.ps1' -AllowNonDev:$AllowNonDevDatabase
}
catch {
    Stop-Launcher $_.Exception.Message
}

$pgPassword = [Environment]::GetEnvironmentVariable($PgPasswordVar, 'Process')
if ([string]::IsNullOrWhiteSpace($pgPassword)) {
    Stop-Launcher @"
Required PostgreSQL credential is missing: $PgPasswordVar is not set.

The API runs as the least-privilege role '$PostgresUser' (non-superuser, non-BYPASSRLS), whose
password is supplied out-of-band and is deliberately absent from source, .env and appsettings.

Set it for this shell only, then re-run this launcher.

Refusing to fall back to a privileged development identity: doing so would give the API
BYPASSRLS and silently disable tenant isolation.
"@
}

# Npgsql connection string. Assembled here and never echoed. Pooling is left at Npgsql's
# defaults: connections are reset on return, which is what prevents one tenant's
# app.current_organization_id from leaking into the next borrower. Do not set NoResetOnClose.
$pgConnectionString = "Host=$pgHost;Port=$pgPort;Database=$pgDb;Username=$PostgresUser;Password=$pgPassword;"

Write-Host "PostgreSQL runtime role: $PostgresUser (password supplied out-of-band)"

# ── 5c. JWT verification key (PUBLIC half only) ───────────────────────────────
# Since Batch C2 the API has no signature bypass: it validates every RS256 token against
# orqentra-iam's public key and REFUSES TO START without one. So the launcher must supply it or
# the API dies at boot with a configuration error.
#
# Unlike the Vault token and the PostgreSQL password, this is PUBLIC material — a verification
# key, not signing material — so loading it here crosses no trust boundary. The key tool hands
# back the public half only; the private key stays in the DPAPI store and goes exclusively to
# orqentra-iam via -Action load-iam.
#
# An already-populated environment wins, so an operator who dot-sourced the key tool (or is
# pointing this instance at a different issuer) is not overridden.
if ([string]::IsNullOrWhiteSpace($env:Jwt__PublicKey) -or [string]::IsNullOrWhiteSpace($env:Jwt__Issuer)) {
    $keyTool = Join-Path $PSScriptRoot 'iam-jwt-keys.ps1'
    if (-not (Test-Path $keyTool)) {
        Stop-Launcher "JWT key tool not found: $keyTool. The API cannot start without orqentra-iam's public key."
    }

    # Invoked in-process: $env: assignments write to this process's environment block and are
    # therefore inherited by the API child process below.
    & $keyTool -Action load-api | Out-Null

    if ([string]::IsNullOrWhiteSpace($env:Jwt__PublicKey) -or [string]::IsNullOrWhiteSpace($env:Jwt__Issuer)) {
        Stop-Launcher @"
Could not load orqentra-iam's JWT verification key.

The API validates RS256 tokens issued by orqentra-iam and has NO signature bypass, so it will
refuse to start without the public key and matching issuer.

Create or inspect the local key store, then re-run this launcher:
  . .\scripts\iam-jwt-keys.ps1 -Action status
  . .\scripts\iam-jwt-keys.ps1 -Action init     # only if no key exists yet
"@
    }
}

# Guard the invariant rather than trusting it: a stale or mistakenly exported private key in the
# operator's shell must never reach this service. The API verifies tokens; it never mints them.
if ($env:Jwt__PublicKey -match 'PRIVATE KEY') {
    Stop-Launcher "Jwt__PublicKey contains PRIVATE key material. The API must only ever receive the public half. Clear it and re-run: . .\scripts\iam-jwt-keys.ps1 -Action load-api"
}

Write-Host "JWT verification key loaded (public half only). Issuer: $env:Jwt__Issuer"

# ── 5d. Ingest service principal (Item 12, S5a/S5b) - the RAW secret only ─────
# The API authenticates to IAM with the client secret. The Argon2id VERIFIER is IAM's and must never
# reach this service: an inherited value is a refusal, not something to quietly clear.
if (-not [string]::IsNullOrEmpty($env:SERVICE_PRINCIPAL_SECRET_HASH)) {
    Stop-Launcher "SERVICE_PRINCIPAL_SECRET_HASH is present in this environment. That is IAM's service-principal VERIFIER and the API must never receive it. Open a clean shell and re-run."
}
$spNames = @('IamServiceToken__ClientId', 'IamServiceToken__ClientSecret')
$spPresent = @($spNames | Where-Object { -not [string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($_, 'Process')) })
if ($spPresent.Count -eq 0) {
    # An already-populated environment wins, as for every other credential here. Invoked in-process
    # so the values land in THIS environment block and reach the API child through it, never argv.
    $spTool = Join-Path $PSScriptRoot 'ingest-service-principal.ps1'
    $spArgs = @{ Action = 'load-api' }
    if ($ServicePrincipalStoreDir) { $spArgs['StoreDir'] = $ServicePrincipalStoreDir }
    if (Test-Path $spTool) { & $spTool @spArgs }
    $spPresent = @($spNames | Where-Object { -not [string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($_, 'Process')) })
}
if ($spPresent.Count -ne 2) {
    Stop-Launcher @"
The ingest service principal is missing or only partially configured for the API.

Since Item 12 S5a the API authenticates every connector dispatch with a service token from
orqentra-iam and REFUSES TO START without IamServiceToken__ClientId and IamServiceToken__ClientSecret.
Inspect or create the principal, then re-run this launcher:

    .\scripts\ingest-service-principal.ps1 -Action status
    .\scripts\ingest-service-principal.ps1 -Action create

Refusing to start with a partial principal. There is no unauthenticated dispatch mode.
"@
}
$spSecretLength = ([Environment]::GetEnvironmentVariable('IamServiceToken__ClientSecret', 'Process')).Length
if ($spSecretLength -lt 48 -or $spSecretLength -gt 512) {
    Stop-Launcher "IamServiceToken__ClientSecret does not have the shape of a generated service-principal secret (48-512 characters). Recreate it with: .\scripts\ingest-service-principal.ps1 -Action rotate"
}
if ($IamBaseUrl -notmatch '^https?://[^/?#@\s]+/?$') {
    Stop-Launcher "IAM base url '$IamBaseUrl' must be an absolute http(s) base address with no path, query, fragment or userinfo."
}
Write-Host "Ingest service principal: $env:IamServiceToken__ClientId (secret loaded, not displayed). IAM: $IamBaseUrl"

# ── 5e. Odoo polling and the scheduler identity (Connector Scheduler Identity, SI-2) ──
# THE EFFECTIVE SETTING. The API reads Odoo:PollingEnabled from exactly two committed files (appsettings.json, then
# appsettings.Development.json - this launcher runs it as Development) and from the environment, which outranks both;
# there are no user secrets. This launcher resolves the same chain - -DisableOdooPolling, then an inherited
# Odoo__PollingEnabled, then the committed files, then the OdooPollingOptions default (false) - and EXPORTS the result
# in section 9, so what it decides here is exactly what the API sees. Anything but 'true' / 'false' is refused.
#
# POLLING OFF (the default): nothing about the scheduler identity is read, decrypted, verified or contacted, and a
# missing, corrupt or stale scheduler credential cannot stop the API. POLLING ON: the orqentra_scheduler credential is
# REQUIRED and is verified (scripts/scheduler-db-credential.ps1 -Action verify-login: the stored password authenticates
# over scram, the role and its V043 policy and four-column grant are exact, every forbidden access is denied) BEFORE the
# API starts; on any failure the API is NOT started and nothing falls back to another identity. The scheduler
# connection string then reaches the API child as ConnectionStrings__Scheduler, beside - never instead of -
# ConnectionStrings__Postgres, and is removed from this process when the API exits. Nothing in the API consumes it yet
# (SI-3); cross-tenant enumeration stays fenced.
$SchedulerConnectionVar = 'ConnectionStrings__Scheduler'
$SchedulerPasswordVar   = 'ORQENTRA_PG_SCHEDULER_PASSWORD'
$SchedulerRole          = 'orqentra_scheduler'
if (-not $SchedulerCredentialTool) { $SchedulerCredentialTool = Join-Path $PSScriptRoot 'scheduler-db-credential.ps1' }

function Resolve-OdooPolling {
    if ($DisableOdooPolling) { return [pscustomobject]@{ Enabled = $false; Source = '-DisableOdooPolling' } }
    $inherited = [Environment]::GetEnvironmentVariable('Odoo__PollingEnabled', 'Process')
    if (-not [string]::IsNullOrWhiteSpace($inherited)) {
        $v = $inherited.Trim()
        if ($v -ieq 'true')  { return [pscustomobject]@{ Enabled = $true;  Source = 'environment Odoo__PollingEnabled' } }
        if ($v -ieq 'false') { return [pscustomobject]@{ Enabled = $false; Source = 'environment Odoo__PollingEnabled' } }
        Stop-Launcher "Odoo__PollingEnabled in this environment must be 'true' or 'false'. Refusing to guess whether the scheduler should run."
    }
    $enabled = $false; $source = 'default (OdooPollingOptions)'
    $apiDir = Split-Path -Parent $ApiProject
    foreach ($file in 'appsettings.json', 'appsettings.Development.json') {
        $path = Join-Path $apiDir $file
        if (-not (Test-Path -LiteralPath $path)) { continue }
        try { $json = [IO.File]::ReadAllText($path) | ConvertFrom-Json }
        catch { Stop-Launcher "$file could not be parsed to resolve Odoo:PollingEnabled. Refusing to guess whether the scheduler should run." }
        if ($json.Odoo -and ($json.Odoo.PSObject.Properties.Name -contains 'PollingEnabled')) {
            $raw = $json.Odoo.PollingEnabled
            if ($raw -is [bool]) { $enabled = $raw }
            elseif ("$raw" -ieq 'true') { $enabled = $true }
            elseif ("$raw" -ieq 'false') { $enabled = $false }
            else { Stop-Launcher "$file sets Odoo:PollingEnabled to something other than true / false. Refusing to guess." }
            $source = $file
        }
    }
    return [pscustomobject]@{ Enabled = $enabled; Source = $source }
}

$polling = Resolve-OdooPolling
$OdooPollingEnabled = [bool]$polling.Enabled

# A scheduler secret inherited from the calling shell never reaches the API, in either mode: only this section, and
# only with polling on, may produce one.
foreach ($n in $SchedulerConnectionVar, $SchedulerPasswordVar) { [Environment]::SetEnvironmentVariable($n, $null, 'Process') }
$SchedulerConnectionString = $null

if (-not $OdooPollingEnabled) {
    Write-Host "Odoo polling: disabled ($($polling.Source)); the scheduler credential is not used."
}
else {
    Write-Host "Odoo polling: ENABLED ($($polling.Source)); the orqentra_scheduler credential is required."
    if (-not (Test-Path -LiteralPath $SchedulerCredentialTool)) {
        Stop-Launcher "Odoo polling is enabled but the scheduler credential tool is missing ($SchedulerCredentialTool). The API was NOT started."
    }
    # Verified in a CHILD process that receives no owner credential: the proof runs as orqentra_scheduler itself.
    $verifyArgs = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $SchedulerCredentialTool,
                    '-Action', 'verify-login', '-PostgresContainer', $SchedulerPostgresContainer, '-Database', $pgDb)
    if ($SchedulerCredentialStoreDir) { $verifyArgs += @('-StoreDir', $SchedulerCredentialStoreDir) }
    if ($AllowNonDevDatabase)         { $verifyArgs += '-AllowNonDevDatabase' }
    $verifyOut = @(& powershell.exe @verifyArgs 2>&1 | ForEach-Object { "$_" })
    $verifyCode = $LASTEXITCODE
    if ($verifyCode -ne 0) {
        # The tool prints closed, secret-free messages; only its ERROR line is relayed.
        $reason = ($verifyOut | Where-Object { $_ -match 'ERROR:' } | Select-Object -First 1)
        Stop-Launcher ("Odoo polling is enabled but the orqentra_scheduler credential did not verify" +
                       $(if ($reason) { " ($($reason.Trim()))" } else { '' }) +
                       ". The API was NOT started, and no other database identity is used in its place. Inspect: .\scripts\scheduler-db-credential.ps1 -Action status -IncludeDatabase")
    }
    $loadArgs = @{ Action = 'load' }
    if ($SchedulerCredentialStoreDir) { $loadArgs['StoreDir'] = $SchedulerCredentialStoreDir }
    & $SchedulerCredentialTool @loadArgs | Out-Null
    $schedulerPassword = [Environment]::GetEnvironmentVariable($SchedulerPasswordVar, 'Process')
    [Environment]::SetEnvironmentVariable($SchedulerPasswordVar, $null, 'Process')
    if ([string]::IsNullOrWhiteSpace($schedulerPassword)) {
        Stop-Launcher 'Odoo polling is enabled but the orqentra_scheduler credential could not be loaded. The API was NOT started.'
    }
    # A SEPARATE identity and therefore a separate Npgsql pool; assembled here and never echoed.
    $SchedulerConnectionString = "Host=$pgHost;Port=$pgPort;Database=$pgDb;Username=$SchedulerRole;Password=$schedulerPassword;"
    $schedulerPassword = $null
    Write-Host "Scheduler database identity: $SchedulerRole (verified; password supplied from its DPAPI store)"
}

# ── 6. Validate-only mode (used by the focused tests) ─────────────────────────
# Prints the mapped NON-SECRET configuration identifiers so the mapping can be asserted.
# Secrets are reported by presence only and are never emitted.
if ($ValidateOnly) {
    Write-Host "validate_only: true"
    Write-Host "imported_keys: $(($envValues.Keys | Sort-Object) -join ',')"
    Write-Host "CLICKHOUSE_URL: $clickHouseUrl"
    Write-Host "CLICKHOUSE_USERNAME: $chUser"
    Write-Host "CLICKHOUSE_DATABASE: $chDb"
    Write-Host "CLICKHOUSE_EVENTS_TABLE: events"
    Write-Host "CLICKHOUSE_PASSWORD_present: true"
    Write-Host "Vault__Address: $VaultAddress"
    Write-Host "ORQENTRA_VAULT_APP_TOKEN_present: true"
    Write-Host "vault_seal_state: $sealState"
    Write-Host "aes_required: false"
    # Identity and location only. The password and the assembled connection string are never
    # printed, in validate mode or anywhere else.
    # Reported under its real source name (ORQENTRA_PG_APP_PASSWORD), never as POSTGRES_PASSWORD:
    # that .env key is the privileged development credential and must never appear here at all.
    Write-Host "POSTGRES_USERNAME: $PostgresUser"
    Write-Host "POSTGRES_HOST: $pgHost"
    Write-Host "POSTGRES_PORT: $pgPort"
    Write-Host "POSTGRES_DATABASE: $pgDb"
    Write-Host "ORQENTRA_PG_APP_PASSWORD_present: true"
    # Public verification material: presence and issuer are safe to print, and asserting them is
    # how the test proves the API will not boot into an unauthenticated state.
    Write-Host "Jwt__PublicKey_present: true"
    Write-Host "Jwt__PublicKey_is_public_only: true"
    Write-Host "Jwt__Issuer: $env:Jwt__Issuer"
    # The RESOLVED local, not $env: - the export happens in section 9, which validate-only never reaches.
    # Reading $env: here printed an empty value (or a stale ambient one) rather than what a real run uses.
    Write-Host "Connectors__IngestBaseUrl: $IngestBaseUrl"
    Write-Host "IamServiceToken__BaseUrl: $IamBaseUrl"
    Write-Host "IamServiceToken__ClientId: $env:IamServiceToken__ClientId"
    Write-Host "IamServiceToken__ClientSecret_present: true"
    Write-Host "service_principal_verifier_present: false"
    Write-Host "auth_bypass_supported: false"
    # Connector Scheduler Identity (SI-2): presence and identity only - never the scheduler password or connection.
    Write-Host "Odoo__PollingEnabled: $(if ($OdooPollingEnabled) { 'true' } else { 'false' })"
    Write-Host "odoo_polling_source: $($polling.Source)"
    Write-Host "scheduler_credential_required: $(if ($OdooPollingEnabled) { 'true' } else { 'false' })"
    Write-Host "ConnectionStrings__Scheduler_present: $(if ($SchedulerConnectionString) { 'true' } else { 'false' })"
    if ($SchedulerConnectionString) { Write-Host "SCHEDULER_USERNAME: $SchedulerRole" }
    exit 0
}

# ── 7. Refuse to take over an occupied port (never terminate the owner) ───────
$listening = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
if ($listening) {
    Stop-Launcher "Port $Port is already in use. Refusing to start (this script never terminates the process using the port). Stop the existing API yourself, or choose a different port, e.g. -Port 5010."
}

# ── 8. Build ──────────────────────────────────────────────────────────────────
$binDir = Join-Path $RepoRoot "services\orqentra-api\src\OrqentraApi\bin\$Configuration\net8.0"
$apiDll = Join-Path $binDir 'OrqentraApi.dll'

if (-not $SkipBuild) {
    Write-Host "Building Orqentra API ($Configuration) ..."
    dotnet build $ApiProject -c $Configuration --nologo | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Stop-Launcher "Build failed ($Configuration). If another Orqentra API is running it holds the output DLL locked - stop it first, or pass -SkipBuild."
    }
}
if (-not (Test-Path $apiDll)) {
    Stop-Launcher "API assembly not found: $apiDll. Build the project first, or omit -SkipBuild."
}

# ── 9. Launch (foreground) ────────────────────────────────────────────────────
$env:CLICKHOUSE_URL          = $clickHouseUrl
$env:CLICKHOUSE_USERNAME     = $chUser
$env:CLICKHOUSE_PASSWORD     = $chPass
$env:CLICKHOUSE_DATABASE     = $chDb
$env:CLICKHOUSE_EVENTS_TABLE = 'events'

# Overrides the legacy privileged connection string in appsettings.Development.json. Environment
# configuration outranks appsettings in ASP.NET Core, so the API connects as the restricted
# runtime role and is fully subject to Row-Level Security.
$env:ConnectionStrings__Postgres = $pgConnectionString

# REQUIRED, ENVIRONMENT-BACKED: the API refuses to start without a valid ingest base URL, and there is
# no appsettings default to fall back to. The dispatcher appends /v1/events itself, so this is the
# SERVICE BASE only. Already resolved in section 3 (parameter, then inherited value, then local default),
# so this re-export is idempotent when the value came from the environment in the first place.
$env:Connectors__IngestBaseUrl = $IngestBaseUrl

# REQUIRED since Item 12 S5a. The client id and secret are already in this environment (section 5d)
# and are inherited as-is; only the non-secret base address is exported here.
$env:IamServiceToken__BaseUrl = $IamBaseUrl

# Overrides the appsettings value, which targets the disposable test Vault.
$env:Vault__Address  = $VaultAddress
$env:Vault__AuthMode = 'EnvironmentToken'
# ORQENTRA_VAULT_APP_TOKEN is already in this environment and is inherited as-is.

# Phase C invariant: the connector runtime is Vault-backed and needs no AES key. Clear any stale
# value so a leftover operator variable can never silently re-introduce the legacy dependency.
$env:ORQENTRA_SECRET_ENCRYPTION_KEY = $null
$env:Secrets__EncryptionKey         = $null

$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS        = "http://127.0.0.1:$Port"   # loopback only

# Committed local default is already disabled; this switch only makes it explicit.
if ($DisableOdooPolling) {
    $env:Odoo__PollingEnabled    = 'false'
    $env:Odoo__EnableMockPolling = 'false'
    Write-Host "Odoo background polling explicitly disabled for this instance."
}

# THE EFFECTIVE POLLING SETTING (section 5e), exported so the API sees exactly what this launcher verified for.
$env:Odoo__PollingEnabled = $(if ($OdooPollingEnabled) { 'true' } else { 'false' })

Write-Host "Launching Orqentra API on http://127.0.0.1:$Port ($Configuration) ..."

# Invoke the DLL rather than the apphost .exe: on Windows a running instance holds the apphost
# locked. Run from the build output directory so ASP.NET Core's content root resolves there —
# the appsettings*.json files are copied into that directory at build time, and without this the
# content root would be the caller's directory and the API would start with no appsettings at all.
Push-Location $binDir
try {
    # Only with polling on, and only after section 5e verified it. It is removed again in `finally`, so it does not
    # outlive the API in this process (or in the caller's session when the launcher was not given its own process).
    if ($SchedulerConnectionString) { [Environment]::SetEnvironmentVariable($SchedulerConnectionVar, $SchedulerConnectionString, 'Process') }
    $SchedulerConnectionString = $null
    & $DotnetCommand $apiDll
    $apiExitCode = $LASTEXITCODE
}
finally {
    [Environment]::SetEnvironmentVariable($SchedulerConnectionVar, $null, 'Process')
    Pop-Location
}
exit $apiExitCode
