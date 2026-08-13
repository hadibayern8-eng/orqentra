<#
.SYNOPSIS
    Operator-only init / unseal / bootstrap workflow for the DURABLE local-development
    Vault (service orqentra-vault-persistent — persistent Raft storage).

.DESCRIPTION
    This is a security ceremony, not normal application output. Unlike the disposable
    dev-mode Vault, the durable Vault starts SEALED and must be initialized and unsealed
    by a human operator once. The FIRST initialization returns an unseal key and a root
    token that CANNOT be recovered later — you must store them yourself in a password
    manager. Orqentra never writes them to disk, .env, Compose, appsettings, or Git.

    Start the container first (it does not start with a plain `docker compose up`):

        docker compose --profile vault-persistent up -d orqentra-vault-persistent

    Then dot-source this script so token env vars can be set in your session:

        . .\infra\docker\vault\bootstrap-local.ps1 -Action all

    Actions:
        status    Show initialized / sealed state only (no secrets).
        init      First-time initialization ONLY. Displays the unseal key + root token
                  once as a security ceremony. Refuses if already initialized.
        unseal    Unseal an initialized-but-sealed Vault. Supply the unseal key via the
                  -UnsealKey parameter, the ORQENTRA_VAULT_UNSEAL_KEY env var, or a
                  secure prompt.
        policies  Enable/verify the secret/ KV v2 mount and write the runtime + migration
                  policies. Requires a privileged token (root token from init), supplied
                  via -RootToken, ORQENTRA_VAULT_ROOT_TOKEN, or a secure prompt. Also
                  issues one runtime and one migration token into this session's env vars.
        all       First run, end to end: init (ceremony) -> unseal -> policies -> tokens,
                  reusing the freshly generated material in memory. Nothing is written to
                  disk. Requires a not-yet-initialized Vault.

.NOTES
    Root token is bootstrap-only; the running API and the migration utility each use their
    own least-privilege token, never root.
#>
param(
    [ValidateSet("status", "init", "unseal", "policies", "all")]
    [string]$Action        = "status",
    [string]$Environment   = "development",
    [string]$ContainerName = "orqentra-vault-persistent",
    [string]$MountPoint    = "secret",
    [string]$UnsealKey     = $env:ORQENTRA_VAULT_UNSEAL_KEY,
    [string]$RootToken     = $env:ORQENTRA_VAULT_ROOT_TOKEN
)

. "$PSScriptRoot\vault-local-lib.ps1"

function Read-SecretValue {
    param([string]$Prompt)
    $secure = Read-Host -Prompt $Prompt -AsSecureString
    $bstr   = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try   { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

function Show-InitCeremony {
    param([string]$UnsealKeyValue, [string]$RootTokenValue)
    Write-Host ""
    Write-Host "==============================================================================" -ForegroundColor Yellow
    Write-Host "  SECURITY CEREMONY — one-time Vault initialization material (shown once)"       -ForegroundColor Yellow
    Write-Host "==============================================================================" -ForegroundColor Yellow
    Write-Host "  Copy BOTH values into your password manager NOW. They are NOT stored by"
    Write-Host "  Orqentra and CANNOT be recovered. You need the unseal key after every restart"
    Write-Host "  and the root token only to (re)apply policies."
    Write-Host ""
    Write-Host "  Unseal key : $UnsealKeyValue"
    Write-Host "  Root token : $RootTokenValue"
    Write-Host "=============================================================================="  -ForegroundColor Yellow
    Write-Host ""
}

# ── status ────────────────────────────────────────────────────────────────────
$state = Get-VaultLocalState -ContainerName $ContainerName
if ($null -eq $state) {
    Write-Error "Vault container '$ContainerName' is not responding. Start it first: docker compose --profile vault-persistent up -d $ContainerName"
    return
}
Write-Host ("Vault '{0}': initialized={1}, sealed={2}" -f $ContainerName, $state.initialized, $state.sealed)
if ($Action -eq "status") { return }

# ── init (and the init half of 'all') ─────────────────────────────────────────
$freshUnsealKey = $null
$freshRootToken = $null
if ($Action -eq "init" -or $Action -eq "all") {
    if ($state.initialized) {
        Write-Error "Vault is already initialized. Refusing to re-initialize (that would orphan all stored secrets). Use -Action unseal / policies instead."
        return
    }
    Write-Host "Initializing Vault (key-shares=1, key-threshold=1 for local development) ..."
    $initJson = Invoke-VaultLocal -ContainerName $ContainerName -VaultArgs @("operator", "init", "-key-shares=1", "-key-threshold=1", "-format=json")
    $init     = $initJson | ConvertFrom-Json
    $freshUnsealKey = $init.unseal_keys_b64[0]
    $freshRootToken = $init.root_token
    $initJson = $null; $init = $null
    Show-InitCeremony -UnsealKeyValue $freshUnsealKey -RootTokenValue $freshRootToken

    if ($Action -eq "init") { $freshUnsealKey = $null; $freshRootToken = $null; return }
    # 'all' carries the fresh material forward in memory.
    $UnsealKey = $freshUnsealKey
    $RootToken = $freshRootToken
    $state     = Get-VaultLocalState -ContainerName $ContainerName
}

# ── unseal (and the unseal half of 'all') ─────────────────────────────────────
if ($Action -eq "unseal" -or $Action -eq "all") {
    if ($state.initialized -and -not $state.sealed) {
        Write-Host "Vault is already unsealed."
    }
    else {
        if ([string]::IsNullOrWhiteSpace($UnsealKey)) { $UnsealKey = Read-SecretValue -Prompt "Unseal key" }
        if ([string]::IsNullOrWhiteSpace($UnsealKey)) { Write-Error "No unseal key provided."; return }
        Write-Host "Unsealing ..."
        Invoke-VaultLocalUnseal -ContainerName $ContainerName -UnsealKey $UnsealKey
        $state = Get-VaultLocalState -ContainerName $ContainerName
        if ($state.sealed) { Write-Error "Vault is still sealed after unseal — check the unseal key."; return }
        Write-Host "Vault is unsealed."
    }
    if ($Action -eq "unseal") { $UnsealKey = $null; return }
}

# ── policies (and the policy half of 'all') ───────────────────────────────────
if ($Action -eq "policies" -or $Action -eq "all") {
    if ([string]::IsNullOrWhiteSpace($RootToken)) { $RootToken = Read-SecretValue -Prompt "Root (or privileged) token" }
    if ([string]::IsNullOrWhiteSpace($RootToken)) { Write-Error "No privileged token provided."; return }

    $mountResult = Enable-VaultLocalKvV2 -ContainerName $ContainerName -Token $RootToken -MountPoint $MountPoint
    Write-Host "KV v2 mount '$MountPoint/': $mountResult."

    $names = Write-VaultLocalPolicies -ContainerName $ContainerName -Token $RootToken -Environment $Environment -MountPoint $MountPoint
    Write-Host ("Wrote policies: {0} (runtime) and {1} (migration) — create/read/update/patch on this environment's connector-secret paths only." -f $names.Runtime, $names.Migration)

    # Issue one least-privilege token per identity into THIS session (dot-source required).
    $appTokenJson = Invoke-VaultLocal -ContainerName $ContainerName -Token $RootToken -VaultArgs @("token", "create", "-policy=$($names.Runtime)", "-format=json")
    $env:ORQENTRA_VAULT_APP_TOKEN = ($appTokenJson | ConvertFrom-Json).auth.client_token
    $appTokenJson = $null

    $migTokenJson = Invoke-VaultLocal -ContainerName $ContainerName -Token $RootToken -VaultArgs @("token", "create", "-policy=$($names.Migration)", "-format=json")
    $env:ORQENTRA_MIGRATION_VAULT_TOKEN = ($migTokenJson | ConvertFrom-Json).auth.client_token
    $migTokenJson = $null

    Write-Host ""
    Write-Host "ORQENTRA_VAULT_APP_TOKEN and ORQENTRA_MIGRATION_VAULT_TOKEN are set in THIS session"
    Write-Host "(values not displayed). If this script was not dot-sourced, they were not set —"
    Write-Host "re-run it dot-sourced: . .\infra\docker\vault\bootstrap-local.ps1 -Action policies"
    $RootToken = $null
}

$UnsealKey = $null; $freshUnsealKey = $null; $freshRootToken = $null
