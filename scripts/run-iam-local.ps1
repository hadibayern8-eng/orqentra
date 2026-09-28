<#
.SYNOPSIS
    Safe local launcher for orqentra-iam.

.DESCRIPTION
    The authenticated dashboard now depends on IAM continuously, so starting it needs to be a
    single repeatable command rather than a dozen environment variables typed by hand.

    Trust boundary, mirroring scripts/run-api-local.ps1:

      * The RS256 PRIVATE signing key is loaded from the DPAPI-protected operator artifact via
        scripts/iam-jwt-keys.ps1. It is never printed, never written to a file by this script,
        and never persisted to the User or Machine environment - only this process tree sees it.
      * The API receives the PUBLIC key only, through its own launcher. This script never hands
        private material to anything but IAM.
      * PostgreSQL and Redis credentials come from infra/docker/.env, which is not in version
        control.
      * Every required value is checked up front and the script FAILS CLOSED with an actionable
        message rather than starting a half-configured identity provider.
      * IAM binds loopback only.

    SERVICE PRINCIPAL (Item 12, S5b). IAM receives the ingest service principal's client ID and
    Argon2id VERIFIER (SERVICE_PRINCIPAL_CLIENT_ID / SERVICE_PRINCIPAL_SECRET_HASH) from the IAM
    half of scripts/ingest-service-principal.ps1's DPAPI store - never from .env. It NEVER receives
    the raw client secret: the launcher refuses to start if IamServiceToken__ClientSecret is present
    in its environment. A missing or partial principal fails closed; -NoServicePrincipal is the
    explicit rollback mode that starts IAM without the service-token endpoint.

    IAM connects to PostgreSQL as the least-privilege role orqentra_iam: non-superuser,
    non-BYPASSRLS, and fully subject to Row-Level Security. Its password lives in a SEPARATE
    DPAPI-protected artifact from the API's, so compromising one service's local credential does
    not hand over the other's database identity. See scripts/iam-db-credential.ps1.

    POSTGRES_USER / POSTGRES_PASSWORD from infra/docker/.env are the privileged owner credentials
    used by Flyway and by operator scripts. They are deliberately NOT imported here: handing them
    to IAM would give it BYPASSRLS and silently disable every tenant policy in the schema.

.PARAMETER Port
    Loopback port. Defaults to 3001; if that is occupied (Docker's port relay commonly holds
    it) the script says so instead of failing obscurely inside Node.

.EXAMPLE
    .\scripts\run-iam-local.ps1
    .\scripts\run-iam-local.ps1 -Port 3101
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 65535)]
    [int]$Port = 3001,

    [string]$EnvFile,

    [switch]$SkipBuild,

    [switch]$ValidateOnly,

    # Normal local startup must target exactly the 'orqentra' database - see
    # scripts/lib/db-target-guard.ps1. This launcher remains useful for deliberate disposable/
    # test environments, so the guard can be overridden explicitly; scripts/start-local-dev.ps1
    # never supplies this switch.
    [switch]$AllowNonDevDatabase,

    # ROLLBACK MODE ONLY (Item 12, S5b). Starts IAM without the ingest service principal, so the
    # service-token endpoint is not mounted. Refused if principal material is in the environment.
    [switch]$NoServicePrincipal,

    # Test/advanced seam: where scripts/ingest-service-principal.ps1 keeps its DPAPI halves. Defaults
    # to the user profile; normal operation never sets it.
    [string]$ServicePrincipalStoreDir
)

# Deliberately not $ErrorActionPreference = 'Stop': this drives native commands (node, npm)
# whose benign stderr would otherwise become terminating errors under Windows PowerShell 5.1.
# Failures are raised explicitly through Stop-Launcher.

$RepoRoot   = Split-Path -Parent $PSScriptRoot
$IamDir     = Join-Path $RepoRoot 'services\orqentra-iam'
$IamEntry   = Join-Path $IamDir 'dist\services\orqentra-iam\src\main.js'
$KeyScript  = Join-Path $RepoRoot 'scripts\iam-jwt-keys.ps1'
$DbGuard    = Join-Path $RepoRoot 'scripts\lib\db-target-guard.ps1'
if (-not $EnvFile) { $EnvFile = Join-Path $RepoRoot 'infra\docker\.env' }
. $DbGuard

# Exactly the keys this launcher may read from .env. Anything else - Vault tokens, ClickHouse
# credentials, the AES recovery material - is none of IAM's business and is not imported.
#
# POSTGRES_USER and POSTGRES_PASSWORD are deliberately ABSENT. Those are the privileged schema
# owner (orqentra_dev: SUPERUSER + BYPASSRLS). Importing them would defeat the entire point of
# this cutover. IAM's own credential comes from the DPAPI store instead.
$AllowedEnvKeys = @(
    'POSTGRES_HOST', 'POSTGRES_PORT', 'POSTGRES_DB',
    'REDIS_HOST', 'REDIS_PORT', 'REDIS_PASSWORD',
    'KAFKA_BROKER_HOST', 'KAFKA_BROKER_PORT',
    'JWT_ISSUER'
)

# The PostgreSQL runtime identity. Fixed, not configurable: a launcher flag to choose the role
# would be a supported path back to the privileged one.
$IamPostgresRole = 'orqentra_iam'
$IamPasswordVar  = 'ORQENTRA_PG_IAM_PASSWORD'

function Stop-Launcher {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

<#
    Reads .env as DATA, never as script. Values are taken verbatim after the first '='; the file
    is never dot-sourced, so a crafted value cannot execute.
#>
function Read-DotEnvAllowlisted {
    param([string]$Path, [string[]]$AllowedKeys)

    $values = @{}
    if (-not (Test-Path $Path)) { return $values }

    foreach ($line in Get-Content -LiteralPath $Path) {
        $trimmed = $line.Trim()
        if ($trimmed.Length -eq 0 -or $trimmed.StartsWith('#')) { continue }
        $idx = $trimmed.IndexOf('=')
        if ($idx -lt 1) { continue }

        $key = $trimmed.Substring(0, $idx).Trim()
        if ($AllowedKeys -notcontains $key) { continue }
        $values[$key] = $trimmed.Substring($idx + 1).Trim()
    }
    return $values
}

# ── 1. Local configuration ────────────────────────────────────────────────────
if (-not (Test-Path $EnvFile)) {
    Stop-Launcher "Local env file not found: $EnvFile. Copy infra/docker/.env.example to infra/docker/.env and fill in local values."
}
$envValues = Read-DotEnvAllowlisted -Path $EnvFile -AllowedKeys $AllowedEnvKeys

# Host defaults target the host-published Docker ports, not the in-network names.
$pgHost = if ($envValues['POSTGRES_HOST']) { 'localhost' } else { 'localhost' }
$pgPort = if ($envValues['POSTGRES_PORT']) { $envValues['POSTGRES_PORT'] } else { '5433' }
$pgDb   = $envValues['POSTGRES_DB']
$pgUser = $IamPostgresRole

# The restricted role's password comes from its own DPAPI artifact, loaded into THIS process only.
# An already-populated environment wins so an operator who dot-sourced the credential tool is not
# overridden.
if ([string]::IsNullOrWhiteSpace((Get-Item "Env:$IamPasswordVar" -ErrorAction SilentlyContinue).Value)) {
    $credentialScript = Join-Path $PSScriptRoot 'iam-db-credential.ps1'
    if (Test-Path $credentialScript) { & $credentialScript -Action load | Out-Null }
}
$pgPass = (Get-Item "Env:$IamPasswordVar" -ErrorAction SilentlyContinue).Value

$redisHost = 'localhost'
$redisPort = if ($envValues['REDIS_PORT']) { $envValues['REDIS_PORT'] } else { '6379' }
$redisPass = $envValues['REDIS_PASSWORD']

$kafkaHost = 'localhost'
$kafkaPort = if ($envValues['KAFKA_BROKER_PORT']) { '29092' } else { '29092' }

foreach ($required in @(
    @{ Name = 'POSTGRES_DB';    Value = $pgDb },
    @{ Name = 'REDIS_PASSWORD'; Value = $redisPass }
)) {
    if ([string]::IsNullOrWhiteSpace($required.Value)) {
        Stop-Launcher "Required setting $($required.Name) is missing or empty in $EnvFile. Refusing to start IAM with incomplete configuration."
    }
}

# Refuses a smoke/manual/unexpected database target unless -AllowNonDevDatabase was passed
# explicitly. Normal local startup targets exactly 'orqentra'. See db-target-guard.ps1.
try {
    Assert-NormalDatabaseTarget -Database $pgDb -LauncherName 'run-iam-local.ps1' -AllowNonDev:$AllowNonDevDatabase
}
catch {
    Stop-Launcher $_.Exception.Message
}

if ([string]::IsNullOrWhiteSpace($pgPass)) {
    Stop-Launcher @"
The orqentra_iam database credential is not available.

IAM runs as the least-privilege role 'orqentra_iam' (non-superuser, non-BYPASSRLS), whose
password is stored DPAPI-encrypted outside the repository. Create it once, set it on the role,
then re-run this launcher:

    .\scripts\iam-db-credential.ps1 -Action status
    .\scripts\iam-db-credential.ps1 -Action init
    `$env:PGPASSWORD = '<owner password>'; .\scripts\iam-db-credential.ps1 -Action apply-role

Refusing to fall back to the privileged development role: orqentra_dev is SUPERUSER and
BYPASSRLS, so running IAM as it would disable Row-Level Security for every tenant query.
"@
}

# Structural guard. The role is fixed above, but an operator can still export POSTGRES_USER into
# their shell, and Node reads the environment we hand it. Refuse loudly instead of connecting
# privileged and looking fine.
if ($pgUser -ne $IamPostgresRole) {
    Stop-Launcher "Refusing to start: PostgreSQL role must be '$IamPostgresRole', not '$pgUser'."
}

Write-Host "PostgreSQL runtime role: $IamPostgresRole (password supplied out-of-band)"
Write-Host "Redis configuration loaded."

# ── 2. Signing key + issuer ───────────────────────────────────────────────────
# Dot-sourced so JWT_PRIVATE_KEY / JWT_PUBLIC_KEY / JWT_ISSUER land in THIS process, where they
# are inherited by the child Node process and nowhere else.
if (-not (Test-Path $KeyScript)) {
    Stop-Launcher "Key workflow not found: $KeyScript"
}
. $KeyScript -Action load-iam | Out-Null

if ([string]::IsNullOrWhiteSpace($env:JWT_PRIVATE_KEY)) {
    Stop-Launcher @"
IAM signing key is not available.

The RS256 key pair is stored DPAPI-encrypted outside the repository. Create it once with:

    . .\scripts\iam-jwt-keys.ps1 -Action init

Refusing to start: without a private key IAM cannot issue tokens, and there is deliberately no
fallback to a symmetric secret or an unsigned mode.
"@
}
if ([string]::IsNullOrWhiteSpace($env:JWT_ISSUER)) {
    Stop-Launcher "JWT_ISSUER is not set. It must match the API's Jwt:Issuer exactly, or every token IAM mints will be rejected."
}

Write-Host "Signing key loaded (private key not displayed)."
Write-Host "JWT_ISSUER: $env:JWT_ISSUER"

# ── 2b. Ingest service principal (Item 12, S5b) - the VERIFIER only ───────────
# The raw client secret belongs to orqentra-api alone. IAM verifies it; it must never hold it, so a
# value inherited from the operator's shell is a refusal, not something to quietly clear.
if (-not [string]::IsNullOrEmpty($env:IamServiceToken__ClientSecret)) {
    Stop-Launcher "IamServiceToken__ClientSecret is present in this environment. That is the API's RAW service-principal secret and IAM must never receive it. Open a clean shell and re-run."
}
$spPresent = @('SERVICE_PRINCIPAL_CLIENT_ID', 'SERVICE_PRINCIPAL_SECRET_HASH') |
    Where-Object { -not [string]::IsNullOrWhiteSpace((Get-Item "Env:$_" -ErrorAction SilentlyContinue).Value) }

if ($NoServicePrincipal) {
    if ($spPresent) {
        Stop-Launcher "-NoServicePrincipal was given but service-principal configuration is present ($($spPresent -join ', ')). Refusing an ambiguous start."
    }
    $spState = 'disabled'
    Write-Host "Ingest service principal: NOT configured (-NoServicePrincipal). The service-token endpoint will not be mounted."
}
else {
    if (@($spPresent).Count -eq 0) {
        # An already-populated environment wins, as for every other credential here.
        $spTool = Join-Path $PSScriptRoot 'ingest-service-principal.ps1'
        $spArgs = @{ Action = 'load-iam' }
        if ($ServicePrincipalStoreDir) { $spArgs['StoreDir'] = $ServicePrincipalStoreDir }
        if (Test-Path $spTool) { & $spTool @spArgs }
        $spPresent = @('SERVICE_PRINCIPAL_CLIENT_ID', 'SERVICE_PRINCIPAL_SECRET_HASH') |
            Where-Object { -not [string]::IsNullOrWhiteSpace((Get-Item "Env:$_" -ErrorAction SilentlyContinue).Value) }
    }
    if (@($spPresent).Count -ne 2) {
        Stop-Launcher @"
The ingest service principal is missing or only partially configured for IAM.

IAM needs BOTH SERVICE_PRINCIPAL_CLIENT_ID and SERVICE_PRINCIPAL_SECRET_HASH (the Argon2id verifier),
loaded from the IAM half of the DPAPI store. Inspect or create it with:

    .\scripts\ingest-service-principal.ps1 -Action status
    .\scripts\ingest-service-principal.ps1 -Action create

Refusing to start with a partial principal. To start IAM deliberately WITHOUT one (rollback), pass
-NoServicePrincipal.
"@
    }
    if ($env:SERVICE_PRINCIPAL_SECRET_HASH -notmatch '^\$argon2id\$v=\d+\$m=\d+,t=\d+,p=\d+\$[A-Za-z0-9+/]+\$[A-Za-z0-9+/]+$') {
        Stop-Launcher "SERVICE_PRINCIPAL_SECRET_HASH is not an Argon2id encoded verifier. IAM holds the VERIFIER of the client secret, never the secret itself."
    }
    $spState = 'configured'
    Write-Host "Ingest service principal: $env:SERVICE_PRINCIPAL_CLIENT_ID (verifier loaded, not displayed)."
}

# ── 3. Validate-only mode (used by focused tests) ─────────────────────────────
# Prints mapped NON-SECRET identifiers only; secrets are reported by presence.
if ($ValidateOnly) {
    Write-Host "validate_only: true"
    Write-Host "imported_keys: $(($envValues.Keys | Sort-Object) -join ',')"
    Write-Host "POSTGRES_HOST: $pgHost"
    Write-Host "POSTGRES_PORT: $pgPort"
    Write-Host "POSTGRES_DATABASE: $pgDb"
    Write-Host "POSTGRES_USERNAME: $pgUser"
    Write-Host "ORQENTRA_PG_IAM_PASSWORD_present: true"
    Write-Host "privileged_role_used: false"
    Write-Host "REDIS_PASSWORD_present: true"
    Write-Host "JWT_ISSUER: $env:JWT_ISSUER"
    Write-Host "JWT_PRIVATE_KEY_present: true"
    Write-Host "service_principal: $spState"
    if ($spState -eq 'configured') {
        Write-Host "SERVICE_PRINCIPAL_CLIENT_ID: $env:SERVICE_PRINCIPAL_CLIENT_ID"
        Write-Host "SERVICE_PRINCIPAL_SECRET_HASH_present: true"
    }
    Write-Host "raw_client_secret_present: false"
    Write-Host "PORT: $Port"
    exit 0
}

# ── 4. Refuse to take over an occupied port (never terminate the owner) ───────
$listening = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
if ($listening) {
    Stop-Launcher @"
Port $Port is already in use, so IAM cannot bind and requests would be answered by whatever
already owns it.

On this machine Docker's port relay commonly holds 3001. Either free it, or choose another
loopback port and point the dashboard at it:

    .\scripts\run-iam-local.ps1 -Port 3101
    # apps/web-dashboard/.env.development
    VITE_ORQENTRA_IAM_URL=http://localhost:3101

This script never terminates the process using the port.
"@
}

# ── 5. Build ──────────────────────────────────────────────────────────────────
if (-not $SkipBuild) {
    Write-Host "Building orqentra-iam ..."
    Push-Location $IamDir
    npm run build | Out-Null
    $buildFailed = $LASTEXITCODE -ne 0
    Pop-Location
    if ($buildFailed) { Stop-Launcher "Build failed. Fix the compile errors before starting IAM." }
}
if (-not (Test-Path $IamEntry)) {
    Stop-Launcher "IAM entry point not found: $IamEntry. Build the service first, or omit -SkipBuild."
}

# ── 6. Launch (foreground) ────────────────────────────────────────────────────
$env:NODE_ENV  = 'development'
$env:LOG_LEVEL = if ($env:LOG_LEVEL) { $env:LOG_LEVEL } else { 'info' }
$env:PORT      = "$Port"

$env:POSTGRES_HOST     = $pgHost
$env:POSTGRES_PORT     = $pgPort
$env:POSTGRES_DB       = $pgDb
$env:POSTGRES_USER     = $pgUser
$env:POSTGRES_PASSWORD = $pgPass

$env:REDIS_HOST     = $redisHost
$env:REDIS_PORT     = $redisPort
$env:REDIS_PASSWORD = $redisPass

$env:KAFKA_BROKER_HOST = $kafkaHost
$env:KAFKA_BROKER_PORT = $kafkaPort

# Local development runs the dashboard over plain HTTP, so the Secure cookie flag must be off
# or the browser will silently discard the refresh cookie. Only the literal 'false' disables it.
if ([string]::IsNullOrWhiteSpace($env:REFRESH_COOKIE_SECURE)) { $env:REFRESH_COOKIE_SECURE = 'false' }

# Credentialed CORS needs EXACT origins; a wildcard is rejected by browsers and would expose the
# refresh cookie to any site.
#
# Both loopback spellings are listed because a browser treats http://localhost:5173 and
# http://127.0.0.1:5173 as DIFFERENT origins. Vite serves whichever host it was started with, and
# a mismatch fails the preflight before IAM ever sees the request — which surfaces in the UI as a
# generic "sign-in failed" with no clue that CORS was the cause. Both are loopback-only dev
# origins, explicitly enumerated; this is not a widening of the policy.
if ([string]::IsNullOrWhiteSpace($env:CORS_ALLOWED_ORIGINS)) {
    # 5174 is the dashboard's established local origin — it is what orqentra-api's own
    # "LocalDashboard" CORS policy already allows, so IAM must agree with it rather than invent
    # a different port.
    $env:CORS_ALLOWED_ORIGINS = 'http://localhost:5174,http://127.0.0.1:5174'
}

Write-Host ''
Write-Host "Starting orqentra-iam on http://127.0.0.1:$Port (loopback only)"
Write-Host "  refresh cookie Secure: $env:REFRESH_COOKIE_SECURE  (development over HTTP)"
Write-Host "  CORS origins: $env:CORS_ALLOWED_ORIGINS"
Write-Host ''

node $IamEntry
exit $LASTEXITCODE
