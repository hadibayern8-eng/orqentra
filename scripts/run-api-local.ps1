<#
.SYNOPSIS
    Launches the Orqentra API on the local host with the runtime configuration it cannot get
    from committed files. Contains NO secrets and prints none.

.DESCRIPTION
    Only Docker infrastructure auto-starts on this machine. The API does not, and the committed
    appsettings deliberately contain no usable secrets, so a host-launched API needs three things
    injected at start:

        1. ClickHouse settings   - appsettings ships an EMPTY CLICKHOUSE_PASSWORD, so an
                                   un-injected API gets HTTP 403 from ClickHouse, surfacing as a
                                   500 on any endpoint that reads events (e.g. GET /v1/connectors).
        2. Vault address         - appsettings points at the DISPOSABLE dev Vault used by tests.
                                   The durable local Vault (real connector credentials) is a
                                   different instance on its own port.
        3. Vault app token       - the restricted runtime identity. Never stored on disk.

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

    [switch]$DisableOdooPolling,

    [switch]$SkipBuild,

    [switch]$ValidateOnly
)

# NOTE: deliberately not using $ErrorActionPreference = 'Stop'. This script drives native
# commands (dotnet) whose benign stderr would otherwise become terminating errors in Windows
# PowerShell 5.1. Failures are raised explicitly via Stop-Launcher below.

$RepoRoot = Split-Path -Parent $PSScriptRoot
if (-not $EnvFile) { $EnvFile = Join-Path $RepoRoot 'infra\docker\.env' }
$ApiProject = Join-Path $RepoRoot 'services\orqentra-api\src\OrqentraApi\OrqentraApi.csproj'

# The approved operator workflow for the privileged steps this launcher refuses to perform.
$OperatorUnsealCommand = '. .\infra\docker\vault\bootstrap-local.ps1 -Action unseal'
$OperatorTokenCommand  = '. .\infra\docker\vault\bootstrap-local.ps1 -Action policies'

# Exactly the keys this wrapper may read out of .env. Anything else is ignored — in particular
# VAULT_DEV_ROOT_TOKEN (the disposable dev Vault's root token) must NEVER be imported here.
$AllowedEnvKeys = @(
    'CLICKHOUSE_HOST',
    'CLICKHOUSE_PORT',
    'CLICKHOUSE_DB',
    'CLICKHOUSE_USER',
    'CLICKHOUSE_PASSWORD',
    'VAULT_PERSISTENT_PORT'
)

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

Write-Host "Launching Orqentra API on http://127.0.0.1:$Port ($Configuration) ..."

# Invoke the DLL rather than the apphost .exe: on Windows a running instance holds the apphost
# locked. Run from the build output directory so ASP.NET Core's content root resolves there —
# the appsettings*.json files are copied into that directory at build time, and without this the
# content root would be the caller's directory and the API would start with no appsettings at all.
Push-Location $binDir
try {
    dotnet $apiDll
    $apiExitCode = $LASTEXITCODE
}
finally {
    Pop-Location
}
exit $apiExitCode
