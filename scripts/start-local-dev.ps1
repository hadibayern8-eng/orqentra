<#
.SYNOPSIS
    Canonical LOCAL DEVELOPMENT startup: Docker infrastructure, Vault, IAM, API and the
    dashboard, in one command plus the one genuine human confirmation this stack requires.

.DESCRIPTION
    Sits ABOVE scripts/start-local-stack.ps1, which remains the lower-level Docker/infrastructure
    launcher and is unchanged by this script.

    SERVICE SECRET ISOLATION - READ BEFORE MODIFYING
    IAM and API each receive ONLY the secrets they need, and nothing more:

        IAM receives : ORQENTRA_PG_IAM_PASSWORD, ORQENTRA_VAULT_IAM_TOKEN, VAULT_ADDR,
                        JWT_PRIVATE_KEY, JWT_PUBLIC_KEY, JWT_ISSUER,
                        SERVICE_PRINCIPAL_CLIENT_ID, SERVICE_PRINCIPAL_SECRET_HASH (the VERIFIER)
        API receives : ORQENTRA_PG_APP_PASSWORD, ORQENTRA_VAULT_APP_TOKEN, VAULT_ADDR,
                        Jwt__PublicKey, Jwt__Issuer,
                        IamServiceToken__ClientId, IamServiceToken__ClientSecret (the RAW secret)
        Frontend receives : no backend database/Vault/JWT/service-principal credential of any kind

    The ingest service principal (Item 12, S5b) is split across two DPAPI halves by
    scripts/ingest-service-principal.ps1, so the IAM phase decrypts only the verifier and the API
    phase only the secret. Neither service ever holds the other's half.

    Because Start-Process snapshots the PARENT's environment into the child at the moment it is
    called, this script loads each service's secrets into ITS OWN environment, starts exactly
    that one service, and immediately clears those variables again - in a finally block, so a
    failed launch cleans up too - before the next service's secrets are ever loaded. IAM is fully
    started and its secrets fully cleared BEFORE any API secret is loaded, so there is no window
    in which one service's child process could inherit the other's credential: the ordering alone
    makes that impossible, not merely a variable that is unset later.

    The already-started child process keeps whatever it inherited at launch; clearing the parent
    afterward does not and cannot reach into a child's own process environment block.

    ORQENTRA_MIGRATION_VAULT_TOKEN is never issued or exported by this script. It is a
    migration-only credential from -Action policies and has no business in a normal runtime.

    VAULT IAM TOKEN - THE ONE REQUIRED HUMAN CONFIRMATION
    This script itself invokes the EXISTING, unmodified privileged action:

        . infra\docker\vault\bootstrap-local.ps1 -Action mfa-transit -OperatorApproved

    and the operator types CONFIRM at the resulting prompt, in this same window. That gate
    (Assert-OperatorPresence) is not weakened, bypassed, or automated here - see that script for
    why it exists. If the token does not end up set (declined, or a genuinely non-interactive
    session reading EOF), this script fails closed, prints the exact manual command, and stops
    before starting anything.

    ORQENTRA_VAULT_IAM_TOKEN is deliberately NOT cached anywhere across runs (no DPAPI store for
    Vault runtime tokens in this phase). The CONFIRM prompt reappears whenever a fresh token must
    be minted: whenever Vault is sealed (which is every reboot, since a durable Raft-backed Vault
    always restarts sealed), AND also whenever the previous token simply is not in this process's
    environment - for example after stop-local-dev.ps1 followed by start-local-dev.ps1 again in
    the SAME shell while Vault remains unsealed the whole time. It is not strictly "once per
    reboot"; it is "once per token this script needs to mint," which happens to coincide with
    reboots in the common case but is not equivalent to them.

    API VAULT TOKEN - AUTOMATIC, NARROW, ROTATION-SAFE
    Unlike the IAM token, the API's connector-secret runtime token is minted automatically via
    the narrow -Action api-token (see bootstrap-local.ps1), which issues ONLY
    ORQENTRA_VAULT_APP_TOKEN - never the migration token - and revokes the token it replaces via
    accessor tracking, so a daily restart does not accumulate orphaned tokens the way calling
    -Action policies on every startup would.

    DATABASE TARGET
    Requires the resolved database to be EXACTLY 'orqentra'. This script never supplies
    -AllowNonDevDatabase to the launchers it calls; that override exists only for a caller who
    invokes run-iam-local.ps1 / run-api-local.ps1 directly for a deliberate disposable
    environment.

.PARAMETER IngestBaseUrl
    orqentra-ingest SERVICE BASE url, forwarded to run-api-local.ps1 only when supplied. Omit it for
    the local stack's published ingest port; supply it when ingest runs somewhere else. The API refuses
    to start without a valid ingest address and has no appsettings default, so this is operator-owned
    application configuration, never a tenant or connector input.

.PARAMETER SkipBuild
    Passed through to run-iam-local.ps1 / run-api-local.ps1.

.PARAMETER SkipFrontend
    Do not start the dashboard dev server. Useful for a backend-only session.

.PARAMETER SkipDockerStack
    Do not invoke start-local-stack.ps1. Test/advanced use only - normal startup needs Docker.

.PARAMETER SkipReadinessChecks
    Do not poll IAM/API health or the frontend port after launch. Test/advanced use only.

.EXAMPLE
    cd E:\orqentra
    .\scripts\start-local-dev.ps1

.NOTES
    Every external dependency this script calls (start-local-stack.ps1, bootstrap-local.ps1, the
    credential/key tools, the IAM/API launchers) is an overridable parameter so
    scripts/test-start-local-dev.ps1 can substitute lightweight stubs and prove the secret-
    isolation behaviour above without booting real Docker/Vault/PostgreSQL/.NET/Node. Normal
    operation never needs to set any of these - the defaults are the real scripts.
#>
[CmdletBinding()]
param(
    [string]$EnvFile,
    [string]$LogDir,

    [ValidateRange(1, 65535)] [int]$IamPort      = 3101,
    [ValidateRange(1, 65535)] [int]$ApiPort      = 5000,
    [ValidateRange(1, 65535)] [int]$FrontendPort = 5174,

    # Where connector raw events are dispatched. Forwarded to run-api-local.ps1 ONLY when supplied, so
    # that launcher keeps owning the resolution order (parameter, then an inherited
    # Connectors__IngestBaseUrl, then the local stack's published ingest port 3001). Passing a value here
    # would otherwise be the ONLY way to reach a non-default ingest address through this orchestrator.
    [string]$IngestBaseUrl,

    [switch]$SkipBuild,
    [switch]$SkipFrontend,
    [switch]$SkipDockerStack,
    [switch]$SkipReadinessChecks,

    # ── Test/advanced injection seams. Normal operation never sets these. ─────────────────────
    [string]$StackScriptPath,
    [string]$BootstrapScriptPath,
    [string]$IamCredentialPath,
    [string]$ApiCredentialPath,
    [string]$JwtKeysPath,
    [string]$ServicePrincipalPath,
    [string]$IamLauncherPath,
    [string]$ApiLauncherPath,
    [string]$FrontendDir,
    [string]$FrontendCommand,
    [string[]]$FrontendArgs,
    [string]$VaultAddress,

    # Test-only: writes every tracked backend secret variable name in THIS process's environment
    # (present/absent, never a value) to the given path just before exit, success or failure. Lets
    # scripts/test-start-local-dev.ps1 prove the orchestrator itself retains nothing at the end of
    # a run, including a run that failed partway through - the "failures clean parent secret
    # variables using finally" requirement. Normal operation never sets this.
    [string]$DumpFinalEnvPath
)

$ErrorActionPreference = 'Continue'   # native-command stderr must not become a terminating error

$RepoRoot = Split-Path -Parent $PSScriptRoot

if (-not $EnvFile)              { $EnvFile              = Join-Path $RepoRoot 'infra\docker\.env' }
if (-not $LogDir)               { $LogDir               = Join-Path $RepoRoot 'logs\local-dev' }
if (-not $StackScriptPath)      { $StackScriptPath       = Join-Path $PSScriptRoot 'start-local-stack.ps1' }
if (-not $BootstrapScriptPath)  { $BootstrapScriptPath   = Join-Path $RepoRoot 'infra\docker\vault\bootstrap-local.ps1' }
if (-not $IamCredentialPath)    { $IamCredentialPath     = Join-Path $PSScriptRoot 'iam-db-credential.ps1' }
if (-not $ApiCredentialPath)    { $ApiCredentialPath     = Join-Path $PSScriptRoot 'api-db-credential.ps1' }
if (-not $JwtKeysPath)          { $JwtKeysPath           = Join-Path $PSScriptRoot 'iam-jwt-keys.ps1' }
if (-not $ServicePrincipalPath) { $ServicePrincipalPath  = Join-Path $PSScriptRoot 'ingest-service-principal.ps1' }
if (-not $IamLauncherPath)      { $IamLauncherPath       = Join-Path $PSScriptRoot 'run-iam-local.ps1' }
if (-not $ApiLauncherPath)      { $ApiLauncherPath       = Join-Path $PSScriptRoot 'run-api-local.ps1' }
if (-not $FrontendDir)          { $FrontendDir           = Join-Path $RepoRoot 'apps\web-dashboard' }

. (Join-Path $PSScriptRoot 'lib\db-target-guard.ps1')
. (Join-Path $PSScriptRoot 'lib\process-manager.ps1')

function Write-Step  { param([string]$Text) Write-Host ">> $Text" -ForegroundColor Cyan }
function Write-Ok    { param([string]$Text) Write-Host "   $Text" -ForegroundColor Green }

$script:ReportedStopMessages = [System.Collections.Generic.List[string]]::new()

function Stop-Startup {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    $script:ReportedStopMessages.Add($Message)
    throw $Message
}

<#
    Same allowlisted, never-sourced .env parsing convention used by run-iam-local.ps1 and
    run-api-local.ps1. Each launcher in this repository keeps its own copy of this rather than
    sharing one; this script follows that existing convention rather than introducing a shared
    dependency the review did not ask for.
#>
function Read-DotEnvValue {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Key)
    if (-not (Test-Path $Path)) { return $null }
    foreach ($rawLine in [System.IO.File]::ReadAllLines($Path)) {
        $line = $rawLine.Trim()
        if ($line.Length -eq 0 -or $line.StartsWith('#')) { continue }
        $sep = $line.IndexOf('=')
        if ($sep -lt 1) { continue }
        $k = $line.Substring(0, $sep).Trim()
        if ($k -ne $Key) { continue }
        $v = $line.Substring($sep + 1).Trim()
        if ($v.Length -ge 2) {
            $first = $v[0]; $last = $v[$v.Length - 1]
            if (($first -eq '"' -and $last -eq '"') -or ($first -eq "'" -and $last -eq "'")) {
                $v = $v.Substring(1, $v.Length - 2)
            }
        }
        return $v
    }
    return $null
}

# Exact IAM/API secret variable names, grouped by owner. Used both to clear them and, before the
# frontend starts, to assert none remain - a runtime self-check of the isolation property this
# script exists to enforce.
$script:IamSecretVars = @('ORQENTRA_PG_IAM_PASSWORD', 'ORQENTRA_VAULT_IAM_TOKEN', 'JWT_PRIVATE_KEY', 'JWT_PUBLIC_KEY', 'JWT_ISSUER',
                          'SERVICE_PRINCIPAL_CLIENT_ID', 'SERVICE_PRINCIPAL_SECRET_HASH')
$script:ApiSecretVars  = @('ORQENTRA_PG_APP_PASSWORD', 'ORQENTRA_VAULT_APP_TOKEN', 'Jwt__PublicKey', 'Jwt__Issuer',
                          'IamServiceToken__ClientId', 'IamServiceToken__ClientSecret')

function Clear-EnvVars {
    param([string[]]$Names)
    foreach ($n in $Names) {
        if (Test-Path "Env:$n") { Remove-Item "Env:$n" -Force -ErrorAction SilentlyContinue }
    }
}

# All tracked backend secret variable names, IAM's and API's together - used only by the
# -DumpFinalEnvPath test hook below to prove none remain in this process at exit.
$script:AllBackendSecretVars = @($script:IamSecretVars + $script:ApiSecretVars)

# Set exactly once, at the very end, outside every try/catch/finally below - not via `exit`
# inside them. `exit` inside a try/catch in a script does trigger pending `finally` blocks, but
# relying on that ordering here would leave this process's actual exit code implicit rather than
# a deliberate, single decision made after cleanup has definitely already run.
$script:ExitCode = 0

try {

Write-Host ''
Write-Host '=== Orqentra local development startup ===' -ForegroundColor Cyan
Write-Host ''

# ── 1. Database target - hard exact-match fence, no override available here ──────────────────
Write-Step 'Checking database target'
$pgDb = Read-DotEnvValue -Path $EnvFile -Key 'POSTGRES_DB'
if (-not $pgDb) { $pgDb = 'orqentra' }
try {
    Assert-NormalDatabaseTarget -Database $pgDb -LauncherName 'start-local-dev.ps1'
}
catch {
    Stop-Startup $_.Exception.Message
}
Write-Ok "Target database: $pgDb"

# ── 2. Docker / infrastructure ────────────────────────────────────────────────────────────────
if ($SkipDockerStack) {
    Write-Step 'Skipping Docker stack check (-SkipDockerStack)'
}
else {
    Write-Step 'Checking Docker infrastructure (start-local-stack.ps1)'
    & $StackScriptPath
    if ($LASTEXITCODE -ne 0) {
        Stop-Startup "start-local-stack.ps1 exited with code $LASTEXITCODE. Is Docker Desktop running? Start it and re-run this script."
    }
    Write-Ok 'Docker services healthy.'
}

# ── 3. VAULT_ADDR - local-development only, established automatically ────────────────────────
if (-not $VaultAddress) {
    $vaultPort = Read-DotEnvValue -Path $EnvFile -Key 'VAULT_PERSISTENT_PORT'
    if (-not $vaultPort) { $vaultPort = '8210' }
    $VaultAddress = "http://127.0.0.1:$vaultPort"
}
$env:VAULT_ADDR = $VaultAddress

# CRITICAL: bootstrap-local.ps1 has ITS OWN -VaultAddress parameter. Dot-sourcing it (below and
# throughout this script) binds THAT parameter into this scope too, silently clobbering $VaultAddress
# back to bootstrap-local's own unset default the instant a dot-sourced call omits -VaultAddress -
# this bit a live run before this comment existed. $script:VaultAddr is a deliberately different
# name that bootstrap-local.ps1 cannot collide with; every later use in THIS script reads from it,
# and -VaultAddress $script:VaultAddr is passed explicitly on every dot-sourced bootstrap-local.ps1
# call so bootstrap-local resolves the SAME address this script already committed to, rather than
# re-deriving its own (possibly different) one via docker port / VAULT_PERSISTENT_PORT fallback.
$script:VaultAddr = $VaultAddress
Write-Ok "VAULT_ADDR: $script:VaultAddr  (local-development only - never written to a committed file)"

# ── 4. Vault unseal - already unattended-safe, no operator gate on this action ────────────────
Write-Step 'Ensuring Vault is unsealed'
. $BootstrapScriptPath -Action unseal -VaultAddress $script:VaultAddr
try {
    $seal = Invoke-RestMethod -Method Get -Uri "$($script:VaultAddr.TrimEnd('/'))/v1/sys/seal-status" -TimeoutSec 5 -ErrorAction Stop
}
catch {
    Stop-Startup "Could not reach Vault at $script:VaultAddr after the unseal step. Is orqentra-vault-persistent running?"
}
if (-not $seal.initialized) {
    Stop-Startup "Vault at $script:VaultAddr is not initialized. Run the one-time ceremony: . infra\docker\vault\bootstrap-local.ps1 -Action init"
}
if ($seal.sealed) {
    Stop-Startup "Vault at $script:VaultAddr is still sealed. Run: . infra\docker\vault\bootstrap-local.ps1 -Action unseal"
}
Write-Ok 'Vault is unsealed.'

# ── 5. IAM: load ONLY IAM secrets, start IAM, clear ONLY IAM secrets ──────────────────────────
Write-Step 'Starting IAM'
try {
    . $IamCredentialPath -Action load | Out-Null
    if ([string]::IsNullOrWhiteSpace($env:ORQENTRA_PG_IAM_PASSWORD)) {
        Stop-Startup "IAM database credential did not load. Run: .\scripts\iam-db-credential.ps1 -Action status"
    }

    . $JwtKeysPath -Action load-iam | Out-Null
    if ([string]::IsNullOrWhiteSpace($env:JWT_PRIVATE_KEY)) {
        Stop-Startup "IAM signing key did not load. Run: . .\scripts\iam-jwt-keys.ps1 -Action init  (only if no key exists yet)"
    }

    # The IAM half ONLY: client id + Argon2id verifier. Invoked with & (not dot-sourced) so a refusal's
    # `exit` ends the tool rather than this orchestrator; $env: writes still land in this process.
    & $ServicePrincipalPath -Action load-iam | Out-Null
    if ([string]::IsNullOrWhiteSpace($env:SERVICE_PRINCIPAL_CLIENT_ID) -or [string]::IsNullOrWhiteSpace($env:SERVICE_PRINCIPAL_SECRET_HASH)) {
        Stop-Startup "The ingest service principal (IAM half) did not load. Run: .\scripts\ingest-service-principal.ps1 -Action status"
    }

    Write-Host ''
    Write-Host '  Vault IAM runtime token required.' -ForegroundColor Yellow
    Write-Host '  This is the one privileged, human-confirmed step in this script.'
    Write-Host ''
    . $BootstrapScriptPath -Action mfa-transit -OperatorApproved -VaultAddress $script:VaultAddr

    if ([string]::IsNullOrWhiteSpace($env:ORQENTRA_VAULT_IAM_TOKEN)) {
        Stop-Startup @"
The Vault IAM runtime token was not issued (declined, or this session is not interactive).

Run the privileged step yourself, in an interactive window, then re-run this script:

    . .\infra\docker\vault\bootstrap-local.ps1 -Action mfa-transit -OperatorApproved
    .\scripts\start-local-dev.ps1
"@
    }

    $iamArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $IamLauncherPath, '-Port', $IamPort)
    if ($SkipBuild) { $iamArgs += '-SkipBuild' }

    # Start-ManagedProcess itself refuses to launch into an ambiguous port state (an unrecognised
    # process already on :$IamPort throws - see process-manager.ps1) and, once launched, resolves
    # the ACTUAL service PID by asking who bound the port, never by assuming the wrapper PID is
    # the service. 150s covers a cold `npm run build`, which a live smoke test showed can take
    # 42s alone, before node even starts.
    $iamResult = Start-ManagedProcess -Name 'iam' -Port $IamPort -FilePath 'powershell.exe' -ArgumentList $iamArgs -LogDir $LogDir -ListenTimeoutSeconds 150
    if ($iamResult.AlreadyRunning) {
        Write-Ok "IAM already running (service PID $($iamResult.ServiceProcessId)). Leaving it in place."
    }
    else {
        if (-not $iamResult.Started) {
            Stop-Startup "IAM failed to start: $($iamResult.FailureReason) Log: $($iamResult.OutLog) / $($iamResult.ErrLog)"
        }
        Write-Ok "IAM starting (wrapper PID $($iamResult.WrapperProcessId), service PID $($iamResult.ServiceProcessId)). Log: $($iamResult.OutLog)"
        if (-not $SkipReadinessChecks) {
            # The port is already proven bound to a fresh, generation-matched service PID by
            # Start-ManagedProcess above - this checks only that the HTTP server inside it is
            # actually answering, which in testing has consistently taken well under a second
            # once the port opens.
            $healthy = Wait-HttpHealthy -Url "http://127.0.0.1:$IamPort/v1/health" -TimeoutSeconds 20
            if (-not $healthy) {
                Stop-Startup "IAM is listening on :$IamPort (service PID $($iamResult.ServiceProcessId)) but /v1/health did not return healthy within 20s - the process started but something (commonly PostgreSQL/Redis connectivity) is failing its own health check. Check the log: $($iamResult.OutLog) / $($iamResult.ErrLog)"
            }
            Write-Ok 'IAM health check passed.'
        }
    }
}
finally {
    Clear-EnvVars -Names $script:IamSecretVars
}

# ── 6. API: load ONLY API secrets, start API, clear ONLY API secrets ──────────────────────────
Write-Step 'Starting API'
try {
    . $ApiCredentialPath -Action load | Out-Null
    if ([string]::IsNullOrWhiteSpace($env:ORQENTRA_PG_APP_PASSWORD)) {
        Stop-Startup "API database credential did not load. Run: .\scripts\api-db-credential.ps1 -Action status"
    }

    . $BootstrapScriptPath -Action api-token -VaultAddress $script:VaultAddr
    if ([string]::IsNullOrWhiteSpace($env:ORQENTRA_VAULT_APP_TOKEN)) {
        Stop-Startup "The Vault API runtime token was not issued. Run: . .\infra\docker\vault\bootstrap-local.ps1 -Action api-token"
    }

    . $JwtKeysPath -Action load-api | Out-Null
    if ([string]::IsNullOrWhiteSpace($env:Jwt__PublicKey)) {
        Stop-Startup "API JWT verification key did not load. Run: . .\scripts\iam-jwt-keys.ps1 -Action status"
    }

    # The API half ONLY: client id + RAW secret, through the environment - never an argument below.
    & $ServicePrincipalPath -Action load-api | Out-Null
    if ([string]::IsNullOrWhiteSpace($env:IamServiceToken__ClientId) -or [string]::IsNullOrWhiteSpace($env:IamServiceToken__ClientSecret)) {
        Stop-Startup "The ingest service principal (API half) did not load. Run: .\scripts\ingest-service-principal.ps1 -Action status"
    }

    # The IAM address the API obtains service tokens from is the IAM this script just started. It is not a
    # secret, so it travels as an argument.
    $apiArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $ApiLauncherPath, '-Port', $ApiPort, '-VaultAddress', $script:VaultAddr,
                 '-IamBaseUrl', "http://127.0.0.1:$IamPort")
    # Only when supplied. Forwarding an empty string would bind run-api-local.ps1's parameter to '' and
    # suppress its own fallback chain, turning "not specified" into "specified as nothing".
    if ($IngestBaseUrl) { $apiArgs += @('-IngestBaseUrl', $IngestBaseUrl) }
    if ($SkipBuild) { $apiArgs += '-SkipBuild' }

    $apiResult = Start-ManagedProcess -Name 'api' -Port $ApiPort -FilePath 'powershell.exe' -ArgumentList $apiArgs -LogDir $LogDir -ListenTimeoutSeconds 150
    if ($apiResult.AlreadyRunning) {
        Write-Ok "API already running (service PID $($apiResult.ServiceProcessId)). Leaving it in place."
    }
    else {
        if (-not $apiResult.Started) {
            Stop-Startup "API failed to start: $($apiResult.FailureReason) Log: $($apiResult.OutLog) / $($apiResult.ErrLog)"
        }
        Write-Ok "API starting (wrapper PID $($apiResult.WrapperProcessId), service PID $($apiResult.ServiceProcessId)). Log: $($apiResult.OutLog)"
        if (-not $SkipReadinessChecks) {
            $healthy = Wait-HttpHealthy -Url "http://127.0.0.1:$ApiPort/health" -TimeoutSeconds 20
            if (-not $healthy) {
                Stop-Startup "API is listening on :$ApiPort (service PID $($apiResult.ServiceProcessId)) but /health did not return healthy within 20s. Check the log: $($apiResult.OutLog) / $($apiResult.ErrLog)"
            }
            Write-Ok 'API health check passed.'
        }
    }
}
finally {
    Clear-EnvVars -Names $script:ApiSecretVars
}

# ── 7. Frontend: no backend secret may be present at this point ──────────────────────────────
if ($SkipFrontend) {
    Write-Step 'Skipping frontend (-SkipFrontend)'
}
else {
    Write-Step 'Starting frontend'

    # Self-check of the isolation property this script exists to enforce, not merely a cleanup
    # nicety: if either list is non-empty here, something upstream failed to clear correctly and
    # the frontend must not be started while a backend secret is present in this process.
    $leaked = @($script:IamSecretVars + $script:ApiSecretVars) | Where-Object { Test-Path "Env:$_" }
    if ($leaked.Count -gt 0) {
        Stop-Startup "Refusing to start the frontend: backend secret variable(s) still present in this process: $($leaked -join ', ')"
    }

    if (-not $FrontendCommand) {
        $pnpm = Get-Command pnpm -ErrorAction SilentlyContinue
        if (-not $pnpm) {
            Stop-Startup "pnpm was not found on PATH. Install/enable it (e.g. 'corepack enable') and re-run, or pass -SkipFrontend."
        }
        # pnpm commonly resolves to a .ps1 or .cmd SHIM, not a native .exe - confirmed live: this
        # machine's pnpm is pnpm.ps1. Start-Process -FilePath calls CreateProcess directly on
        # whatever path it is given, bypassing the extension-based association resolution an
        # interactive shell normally performs, so launching a shim this way fails with "%1 is not
        # a valid Win32 application" - exactly what a live smoke test hit here. Wrap it in the
        # interpreter its extension actually needs instead of assuming it is already a binary.
        $pnpmExt = [IO.Path]::GetExtension($pnpm.Source)
        if ($pnpmExt -eq '.ps1') {
            $FrontendCommand = 'powershell.exe'
            $FrontendArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $pnpm.Source, 'dev')
        }
        elseif ($pnpmExt -in @('.cmd', '.bat')) {
            $FrontendCommand = 'cmd.exe'
            $FrontendArgs = @('/c', $pnpm.Source, 'dev')
        }
        else {
            $FrontendCommand = $pnpm.Source
        }
    }
    if (-not $FrontendArgs) { $FrontendArgs = @('dev') }

    # 60s rather than 30s for the same reason as IAM/API above: this machine has shown cold-start
    # times well past 30s under load, and Vite's dependency pre-bundle on a cold cache adds to
    # that before it starts listening. Start-ManagedProcess's internal Wait-TcpListening already
    # tries both 127.0.0.1 and ::1 - Vite on this machine binds IPv6 loopback only, which a live
    # smoke test caught.
    $feResult = Start-ManagedProcess -Name 'frontend' -Port $FrontendPort -FilePath $FrontendCommand -ArgumentList $FrontendArgs -LogDir $LogDir -WorkingDirectory $FrontendDir -ListenTimeoutSeconds 60
    if ($feResult.AlreadyRunning) {
        Write-Ok "Frontend already running (service PID $($feResult.ServiceProcessId)). Leaving it in place."
    }
    else {
        if (-not $feResult.Started) {
            Stop-Startup "Frontend did not start listening on :$FrontendPort (strictPort means it will not fall back to another port): $($feResult.FailureReason) Check the log: $($feResult.OutLog) / $($feResult.ErrLog)"
        }
        Write-Ok "Frontend starting (wrapper PID $($feResult.WrapperProcessId), service PID $($feResult.ServiceProcessId)). Log: $($feResult.OutLog)"
        if (-not $SkipReadinessChecks) {
            Write-Ok "Frontend listening on :$FrontendPort."
        }
    }
}

# ── 8. Summary ─────────────────────────────────────────────────────────────────────────────────
Write-Host ''
Write-Host '=== Ready ===' -ForegroundColor Green
Write-Host ''
if (-not $SkipFrontend) {
    Write-Host "  http://localhost:$FrontendPort" -ForegroundColor Green
    Write-Host ''
}
Write-Host "  Logs:  Get-Content '$LogDir\<name>.out.log' -Tail 20 -Wait   (name: iam, api, frontend)"
Write-Host "  Stop:  .\scripts\stop-local-dev.ps1"
Write-Host ''

}
catch {
    # Stop-Startup already wrote its own red ERROR message before throwing; a genuinely
    # unexpected exception (not raised via Stop-Startup) is reported here instead.
    if ($_.Exception.Message -notin $script:ReportedStopMessages) {
        Write-Host ''
        Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
        Write-Host ''
    }
    $script:ExitCode = 1
}
finally {
    # Defence in depth: whatever happened above, no tracked backend secret variable may remain in
    # THIS process. Both per-phase `finally` blocks already clear their own set - this is the
    # final, whole-run guarantee, and the only place -DumpFinalEnvPath is honoured.
    Clear-EnvVars -Names $script:AllBackendSecretVars

    if ($DumpFinalEnvPath) {
        $state = [ordered]@{}
        foreach ($n in $script:AllBackendSecretVars) { $state[$n] = (Test-Path "Env:$n") }
        $outDir = Split-Path -Parent $DumpFinalEnvPath
        if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }
        $state | ConvertTo-Json | Set-Content -Path $DumpFinalEnvPath -Encoding utf8
    }
}

# Set exactly once, after the try/catch/finally above has definitely finished (cleanup and the
# final-env dump included) - not from inside it. See the $script:ExitCode declaration for why.
exit $script:ExitCode
