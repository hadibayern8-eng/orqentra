<#
.SYNOPSIS
    Operator-only init / unseal / bootstrap workflow for the DURABLE local-development
    Vault (service orqentra-vault-persistent - persistent Raft storage).

.DESCRIPTION
    This is a security ceremony, not normal application output. Unlike the disposable
    dev-mode Vault, the durable Vault starts SEALED and must be initialized and unsealed
    by a human operator once. The FIRST initialization returns an unseal key and a root
    token that CANNOT be recovered later - you must store them yourself, in a password
    manager and/or the DPAPI-protected operator init file described below. Orqentra
    never writes them to .env, Compose, appsettings, or Git.

    Start the container first (it does not start with a plain `docker compose up`):

        docker compose --profile vault-persistent up -d orqentra-vault-persistent

    Then dot-source this script so token env vars can be set in your session:

        . .\infra\docker\vault\bootstrap-local.ps1 -Action all

    Actions:
        status    Show initialized / sealed state only (no secrets).
        init      First-time initialization ONLY. Displays the unseal key + root token
                  once as a security ceremony. Refuses if already initialized.
        unseal    Unseal an initialized-but-sealed Vault. Already-unsealed is a no-op
                  and does NOT touch any privileged material.
        policies  Enable/verify the secret/ KV v2 mount and write the runtime + migration
                  policies. Requires a privileged token. Also issues one runtime and one
                  migration token into this session's env vars.
        all       First run, end to end: init (ceremony) -> unseal -> policies -> tokens,
                  reusing the freshly generated material in memory.

.NOTES
    OPERATOR MATERIAL
    Unseal key and root token are read, in this order:
        1. an explicitly supplied -UnsealKey / -RootToken SecureString
        2. the DPAPI-protected operator init file (-InitFile)
        3. an interactive secure prompt

    A persistent plain environment variable is deliberately NOT a supported source:
    it would keep privileged material readable, in the clear, to every process in
    the account for as long as it is set.

    The init file is an Export-Clixml of an object with SecureString properties
    UnsealKey and RootToken. Its DPAPI protection is user-scoped and machine-scoped,
    so only this Windows account on this machine can unprotect it.

    SECRET TRANSPORT
    No secret is ever placed in a process command line. The unseal key and the root
    token travel only inside in-memory HTTP request bodies/headers to the local Vault
    API. See the transport notes in vault-local-lib.ps1 for why the vault CLI (argv)
    and `docker exec -i` (stdin) paths are both unusable here.

    Root token is bootstrap-only and stays inside this operator workflow. The running
    API and the migration utility each receive their own least-privilege token, never
    root. The application launcher (scripts/run-api-local.ps1) never reads this file.
#>
param(
    [ValidateSet("status", "init", "unseal", "policies", "all")]
    [string]$Action        = "status",
    [string]$Environment   = "development",
    [string]$ContainerName = "orqentra-vault-persistent",
    [string]$MountPoint    = "secret",
    [string]$VaultAddress,
    [string]$InitFile      = "$env:USERPROFILE\.orqentra-vault-init.xml",
    [System.Security.SecureString]$UnsealKey,
    [System.Security.SecureString]$RootToken
)

. "$PSScriptRoot\vault-local-lib.ps1"

function Read-SecretValue {
    param([string]$Prompt)
    return (Read-Host -Prompt $Prompt -AsSecureString)
}

# Loads one SecureString property out of the DPAPI-protected operator init file.
# Validates existence, readability, property presence and property type, and proves
# the current Windows user can unprotect it. Returns $null when unavailable so the
# caller can fall back to the interactive prompt. Never displays any value.
function Import-OperatorInitMaterial {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][ValidateSet("UnsealKey", "RootToken")][string]$PropertyName
    )

    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path)) {
        Write-Host "Operator init file not found at '$Path'."
        return $null
    }

    try {
        $material = Import-Clixml -LiteralPath $Path -ErrorAction Stop
    }
    catch {
        Write-Host "Operator init file '$Path' could not be read (malformed, or protected for a different Windows user/machine)."
        return $null
    }

    if ($null -eq $material -or -not ($material.PSObject.Properties.Name -contains $PropertyName)) {
        Write-Host "Operator init file '$Path' does not contain a '$PropertyName' property."
        return $null
    }

    $value = $material.$PropertyName
    if ($value -isnot [System.Security.SecureString]) {
        Write-Host "Operator init file property '$PropertyName' is not a SecureString. Refusing to use it."
        return $null
    }
    if ($value.Length -le 0) {
        Write-Host "Operator init file property '$PropertyName' is empty. Refusing to use it."
        return $null
    }

    # Import-Clixml has already performed the DPAPI unprotect to build the
    # SecureString, so reaching this point proves the current user can read it.
    Write-Host "Loaded '$PropertyName' from the DPAPI-protected operator init file (value not displayed)."
    $material = $null
    return $value
}

# Precedence: explicit operator input -> DPAPI init file -> interactive secure prompt.
function Resolve-OperatorSecret {
    param(
        [System.Security.SecureString]$Explicit,
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][ValidateSet("UnsealKey", "RootToken")][string]$PropertyName,
        [Parameter(Mandatory)][string]$Prompt
    )
    if ($Explicit -and $Explicit.Length -gt 0) {
        Write-Host "Using explicitly supplied $PropertyName (value not displayed)."
        return $Explicit
    }
    $fromFile = Import-OperatorInitMaterial -Path $Path -PropertyName $PropertyName
    if ($fromFile) { return $fromFile }
    return (Read-SecretValue -Prompt $Prompt)
}

function Show-InitCeremony {
    param(
        [Parameter(Mandatory)][System.Security.SecureString]$UnsealKeyValue,
        [Parameter(Mandatory)][System.Security.SecureString]$RootTokenValue
    )
    # The single intentional disclosure in this script: initialization material is
    # shown exactly once, because Vault can never return it again.
    $k = ConvertFrom-VaultLocalSecureString -Secure $UnsealKeyValue
    $t = ConvertFrom-VaultLocalSecureString -Secure $RootTokenValue
    Write-Host ""
    Write-Host "==============================================================================" -ForegroundColor Yellow
    Write-Host "  SECURITY CEREMONY - one-time Vault initialization material (shown once)"      -ForegroundColor Yellow
    Write-Host "==============================================================================" -ForegroundColor Yellow
    Write-Host "  Copy BOTH values into your password manager NOW. They are NOT stored by"
    Write-Host "  Orqentra and CANNOT be recovered. You need the unseal key after every restart"
    Write-Host "  and the root token only to (re)apply policies."
    Write-Host ""
    Write-Host "  Unseal key : $k"
    Write-Host "  Root token : $t"
    Write-Host "=============================================================================="  -ForegroundColor Yellow
    Write-Host ""
    Write-Host "  To let this workflow reuse them later, save them as DPAPI-protected"
    Write-Host "  SecureStrings to: $InitFile"
    Write-Host ""
    $k = $null; $t = $null
}

# -- resolve address and read seal status (unauthenticated) --------------------
$address = Resolve-VaultLocalApiAddress -ContainerName $ContainerName -Address $VaultAddress
$state   = Get-VaultLocalSealStatusApi -Address $address
if ($null -eq $state) {
    Write-Error "Vault at '$address' is not responding. Start it first: docker compose --profile vault-persistent up -d $ContainerName"
    return
}
Write-Host ("Vault '{0}' at {1}: initialized={2}, sealed={3}" -f $ContainerName, $address, $state.initialized, $state.sealed)
if ($Action -eq "status") { return }

# -- init (and the init half of 'all') -----------------------------------------
$freshUnsealKey = $null
$freshRootToken = $null
if ($Action -eq "init" -or $Action -eq "all") {
    if ($state.initialized) {
        Write-Error "Vault is already initialized. Refusing to re-initialize (that would orphan all stored secrets). Use -Action unseal / policies instead."
        return
    }
    Write-Host "Initializing Vault (key-shares=1, key-threshold=1 for local development) ..."
    $init = Invoke-VaultLocalInitApi -Address $address
    $freshUnsealKey = $init.UnsealKey
    $freshRootToken = $init.RootToken
    $init = $null
    Show-InitCeremony -UnsealKeyValue $freshUnsealKey -RootTokenValue $freshRootToken

    if ($Action -eq "init") { $freshUnsealKey = $null; $freshRootToken = $null; return }
    # 'all' carries the fresh material forward in memory only.
    $UnsealKey = $freshUnsealKey
    $RootToken = $freshRootToken
    $state     = Get-VaultLocalSealStatusApi -Address $address
}

# -- unseal (and the unseal half of 'all') -------------------------------------
if ($Action -eq "unseal" -or $Action -eq "all") {
    if (-not $state.initialized) {
        Write-Error "Vault at '$address' is NOT initialized, so there is nothing to unseal. Run the initialization ceremony first: . .\infra\docker\vault\bootstrap-local.ps1 -Action init"
        return
    }

    if (-not $state.sealed) {
        # Idempotent success. Deliberately reached before any privileged material is
        # resolved, so an already-unsealed Vault never causes the DPAPI init file to
        # be opened and never raises a prompt.
        Write-Host "Vault is already unsealed. Nothing to do (no operator material was accessed)."
    }
    else {
        $UnsealKey = Resolve-OperatorSecret -Explicit $UnsealKey -Path $InitFile -PropertyName "UnsealKey" -Prompt "Unseal key"
        if (-not $UnsealKey -or $UnsealKey.Length -le 0) { Write-Error "No unseal key provided."; return }

        Write-Host "Unsealing via the local Vault HTTP API ..."
        $failed = $false
        try {
            Invoke-VaultLocalUnsealApi -Address $address -UnsealKeySecure $UnsealKey | Out-Null
        }
        catch {
            $failed = $true
        }
        finally {
            $UnsealKey = $null
        }
        if ($failed) {
            Write-Error "Unseal request failed. The unseal key may be incorrect."
            return
        }

        $state = Get-VaultLocalSealStatusApi -Address $address
        if ($null -eq $state -or $state.sealed) {
            Write-Error "Vault is still sealed after unseal - check the unseal key."
            return
        }
        Write-Host "Vault is unsealed (sealed=false confirmed)."
    }

    if ($Action -eq "unseal") { $UnsealKey = $null; return }
}

# -- policies (and the policy half of 'all') -----------------------------------
if ($Action -eq "policies" -or $Action -eq "all") {
    $RootToken = Resolve-OperatorSecret -Explicit $RootToken -Path $InitFile -PropertyName "RootToken" -Prompt "Root (or privileged) token"
    if (-not $RootToken -or $RootToken.Length -le 0) { Write-Error "No privileged token provided."; return }

    try {
        $mountResult = Enable-VaultLocalKvV2Api -Address $address -TokenSecure $RootToken -MountPoint $MountPoint
        Write-Host "KV v2 mount '$MountPoint/': $mountResult."

        $names = Write-VaultLocalPoliciesApi -Address $address -TokenSecure $RootToken -Environment $Environment -MountPoint $MountPoint
        Write-Host ("Wrote policies: {0} (runtime) and {1} (migration) - create/read/update/patch on this environment's connector-secret paths only." -f $names.Runtime, $names.Migration)

        # Issue one least-privilege token per identity into THIS session (dot-source
        # required). The root token itself is never handed to the API process.
        $appTokenSecure = New-VaultLocalTokenApi -Address $address -TokenSecure $RootToken -PolicyName $names.Runtime
        $env:ORQENTRA_VAULT_APP_TOKEN = ConvertFrom-VaultLocalSecureString -Secure $appTokenSecure
        $appTokenSecure = $null

        $migTokenSecure = New-VaultLocalTokenApi -Address $address -TokenSecure $RootToken -PolicyName $names.Migration
        $env:ORQENTRA_MIGRATION_VAULT_TOKEN = ConvertFrom-VaultLocalSecureString -Secure $migTokenSecure
        $migTokenSecure = $null
    }
    finally {
        $RootToken = $null
    }

    Write-Host ""
    Write-Host "ORQENTRA_VAULT_APP_TOKEN and ORQENTRA_MIGRATION_VAULT_TOKEN are set in THIS session"
    Write-Host "(values not displayed). If this script was not dot-sourced, they were not set -"
    Write-Host "re-run it dot-sourced: . .\infra\docker\vault\bootstrap-local.ps1 -Action policies"
}

$UnsealKey = $null; $RootToken = $null; $freshUnsealKey = $null; $freshRootToken = $null
