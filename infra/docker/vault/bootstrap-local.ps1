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
        mfa-transit         Enable/verify the transit/ mount, create/confirm the non-exportable
                            orqentra-mfa key, write the IAM MFA policy (encrypt/decrypt that key
                            ONLY), and issue ORQENTRA_VAULT_IAM_TOKEN into THIS session. Idempotent.
                            Separate trust domain from the connector-secret token below: IAM must
                            never hold connector capability, and the API must never hold MFA
                            capability. Refuses to run while Vault is sealed.

        mfa-transit-status  Presence-only report. Needs no privileged token and displays nothing
                            secret.

        mfa-token-audit     PRIVILEGED. Lists every token carrying the IAM MFA policy, by ACCESSOR
                            only, marking which one this shell holds. Requires -OperatorApproved.

        mfa-token-revoke    PRIVILEGED. Revokes EXACTLY ONE token by -Accessor. Never by policy and
                            never by path, either of which would take unrelated tokens with it.
                            Refuses to revoke the token in the current shell. Requires
                            -OperatorApproved.

        mfa-token-adopt-current
                            UNPRIVILEGED. Records the accessor of the token already in this shell
                            so a future mfa-transit rotation revokes it rather than orphaning it.
                            Verifies the token's policies are exactly 'default' plus the IAM MFA
                            policy. Mints nothing, revokes nothing, needs no root token.

        policies  Enable/verify the secret/ KV v2 mount and write the runtime + migration
                  policies. Requires a privileged token. Also issues one runtime and one
                  migration token into this session's env vars. Each run orphans whichever
                  tokens it replaces - suitable for occasional operator/bootstrap use, not for
                  an automated daily startup lifecycle. See api-token for that.

        api-token           Narrow, rotation-safe NORMAL RUNTIME token issuance for the API.
                            Issues ONLY ORQENTRA_VAULT_APP_TOKEN, bound to the restricted
                            connector-secret policy - never the migration token. Tracks the
                            issued token's accessor and revokes the one it replaces on the next
                            run, the same accessor lifecycle -Action mfa-transit uses for the IAM
                            MFA token. Reads the same DPAPI root-token artifact as -Action
                            policies (see that action's own note) and is safe for
                            scripts/start-local-dev.ps1 to call on every local restart.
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
    [ValidateSet("status", "init", "unseal", "policies", "api-token", "metadata", "metadata-bootstrap", "mfa-transit", "mfa-transit-status",
                 "mfa-token-audit", "mfa-token-revoke", "mfa-token-adopt-current", "all")]
    [string]$Action        = "status",
    [string]$Environment   = "development",
    [string]$ContainerName = "orqentra-vault-persistent",
    [string]$MountPoint    = "secret",
    [string]$VaultAddress,
    [string]$InitFile      = "$env:USERPROFILE\.orqentra-vault-init.xml",
    [System.Security.SecureString]$UnsealKey,
    [System.Security.SecureString]$RootToken,

    # Operator-presence gate for the privileged MFA actions. See Assert-OperatorPresence.
    [switch]$OperatorApproved,

    # mfa-token-revoke only: the exact token accessor to revoke.
    [string]$Accessor,

    # metadata only: the connector instance whose KV metadata version to report. Both are
    # required and are validated as UUIDs - an operator never hand-types a Vault path.
    [string]$OrganizationId,
    [string]$ConnectorId
)

. "$PSScriptRoot\vault-local-lib.ps1"

<#
    Gate in front of the privileged MFA actions.

    WHAT THIS IS
      An operational safety boundary. It exists because -Action mfa-transit reaches
      Resolve-OperatorSecret, which silently decrypts the root token out of the DPAPI operator
      artifact. That is correct for a deliberate operator workflow and wrong for anything that
      runs the script incidentally — a script, a CI step, an agent, a mistyped command. Without
      this gate the two are indistinguishable to the script, and privileged Vault setup can
      happen by accident. It already did once.

    WHAT THIS IS NOT
      It is NOT proof that a human is present, and it makes no cryptographic claim about who is
      running the script. A switch is a switch; anything that can invoke PowerShell can pass it.
      The confirmation prompt raises the bar a little further — a non-interactive session reads
      EOF and fails rather than proceeding — but that too is a safety property, not an identity
      one.

    THE ACTUAL INVARIANT
      accidental or default execution  ->  stops BEFORE the root token is loaded
      explicit operator workflow       ->  may use the existing DPAPI artifact, and the root
                                           value is still never displayed

    -Action policies is deliberately left alone; changing its behaviour is a separate review.
#>
function Assert-OperatorPresence {
    param([Parameter(Mandatory)][string]$ActionName)

    if (-not $OperatorApproved) {
        Write-Host ""
        Write-Host "'$ActionName' is a PRIVILEGED operator action." -ForegroundColor Yellow
        Write-Host ""
        Write-Host "It loads the root token from the DPAPI-protected operator artifact, so it will"
        Write-Host "not run without explicit operator authorization. Re-run it dot-sourced with:"
        Write-Host ""
        Write-Host "    . .\infra\docker\vault\bootstrap-local.ps1 -Action $ActionName -OperatorApproved"
        Write-Host ""
        Write-Host "Stopping before any privileged material is read."
        return $false
    }

    Write-Host ""
    Write-Host "PRIVILEGED OPERATOR ACTION: $ActionName" -ForegroundColor Yellow
    Write-Host "This will decrypt the root token from $InitFile to perform Vault administration."
    Write-Host "The value is never displayed."
    Write-Host ""

    # A non-interactive host reads EOF here and the comparison fails, which is the intended
    # outcome: unattended execution must not reach the root token.
    $answer = Read-Host "Type CONFIRM to proceed"
    if ($answer -ne 'CONFIRM') {
        Write-Host "Not confirmed. Stopping before any privileged material is read." -ForegroundColor Yellow
        return $false
    }
    return $true
}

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

# -- api-token (narrow, rotation-safe NORMAL RUNTIME token for the API) --------
#
# WHY THIS EXISTS SEPARATELY FROM -Action policies
#   -Action policies issues a FRESH ORQENTRA_VAULT_APP_TOKEN *and* a FRESH
#   ORQENTRA_MIGRATION_VAULT_TOKEN every time it runs, and leaves whichever tokens it replaces
#   valid and unaccounted for. That is acceptable for the occasional operator/bootstrap action it
#   was designed for, but not for something an orchestrator calls on every local restart: daily
#   use would both orphan an ever-growing set of API tokens AND hand the normal runtime a
#   migration-scoped token it has no business holding.
#
#   This action issues ONLY the runtime connector-secret token - never the migration token - and
#   tracks its accessor exactly the way -Action mfa-transit tracks the IAM MFA token, so the NEXT
#   run revokes the one THIS run is about to replace instead of leaving it live. The root token
#   itself is never handed to the API process, exactly as with every other privileged action here.
#
# WHY THIS IS NOT -OperatorApproved GATED
#   It reaches the same DPAPI-protected root-token artifact that -Action policies already reads
#   ungated ("-Action policies is deliberately left alone" - see that action's own comment). This
#   action issues STRICTLY LESS than policies does (one token, one policy, no migration token), so
#   gating it more tightly than the action it replaces for daily use would not be a coherent
#   posture. It is unprivileged in exactly the sense mfa-token-adopt-current is not: it mints a
#   token rather than merely inspecting one, but it mints only the same restricted connector-
#   secret capability that -Action policies already hands out without a gate today.
if ($Action -eq "api-token") {
    if ($state.sealed) {
        Write-Host ""
        Write-Host "Vault is SEALED." -ForegroundColor Red
        Write-Host ""
        Write-Host "Unsealing is a separate operator ceremony and this action will not perform it."
        Write-Host "Run the approved workflow first, dot-sourced, then re-run this action:"
        Write-Host ""
        Write-Host "    . .\infra\docker\vault\bootstrap-local.ps1 -Action unseal"
        Write-Host "    . .\infra\docker\vault\bootstrap-local.ps1 -Action api-token"
        Write-Host ""
        return
    }

    $RootToken = Resolve-OperatorSecret -Explicit $RootToken -Path $InitFile -PropertyName "RootToken" -Prompt "Root (or privileged) token"
    if (-not $RootToken -or $RootToken.Length -le 0) { Write-Error "No privileged token provided."; return }

    try {
        $mountResult = Enable-VaultLocalKvV2Api -Address $address -TokenSecure $RootToken -MountPoint $MountPoint
        Write-Host "KV v2 mount '$MountPoint/': $mountResult."

        # Writes BOTH the runtime and migration policy DOCUMENTS (idempotent ACL definitions on
        # the Vault server - harmless to re-write). Only the runtime policy is used to mint a
        # token below; the migration policy's document existing is not the same thing as a
        # migration TOKEN being issued, which this action never does.
        $names = Write-VaultLocalPoliciesApi -Address $address -TokenSecure $RootToken -Environment $Environment -MountPoint $MountPoint
        Write-Host "Confirmed policy: $($names.Runtime) - create/read/update/patch on this environment's connector-secret paths only."

        $appTokenSecure = New-VaultLocalTokenApi -Address $address -TokenSecure $RootToken -PolicyName $names.Runtime
        $env:ORQENTRA_VAULT_APP_TOKEN = ConvertFrom-VaultLocalSecureString -Secure $appTokenSecure

        # Record the new token's ACCESSOR so the NEXT run can revoke the one it replaces, exactly
        # as -Action mfa-transit does for the IAM MFA token. The accessor is a revocation handle,
        # not a credential: it cannot authenticate as the token.
        $newInfo = Get-VaultLocalTokenSelfInfoApi -Address $address -TokenSecure $appTokenSecure
        $priorAccessor = Read-VaultLocalApiTokenAccessor

        if ($priorAccessor -and $priorAccessor -ne $newInfo.accessor) {
            $prior = Get-VaultLocalTokenByAccessorApi -Address $address -TokenSecure $RootToken -Accessor $priorAccessor
            if ($prior) {
                Revoke-VaultLocalTokenAccessorApi -Address $address -TokenSecure $RootToken -Accessor $priorAccessor | Out-Null
                Write-Host "Revoked the previous API runtime token (accessor $priorAccessor)."
            }
        }

        Save-VaultLocalApiTokenAccessor -Accessor $newInfo.accessor
        Write-Host "Issued API runtime token (accessor $($newInfo.accessor)); value not displayed."

        $appTokenSecure = $null
    }
    finally {
        # The root token never reaches the API, and never outlives this block.
        $RootToken = $null
    }

    Write-Host ""
    Write-Host "ORQENTRA_VAULT_APP_TOKEN is set in THIS session (value not displayed)."
    Write-Host "It is scoped to the connector-secret runtime policy ONLY - it is NOT the MFA"
    Write-Host "token, NOT the migration token, and NOT root. ORQENTRA_MIGRATION_VAULT_TOKEN was"
    Write-Host "NOT issued or set by this action."
    Write-Host ""
    Write-Host "If this script was not dot-sourced the variable was NOT set - re-run it as:"
    Write-Host "    . .\infra\docker\vault\bootstrap-local.ps1 -Action api-token"
}

# -- mfa-transit-status (unprivileged: presence only, no token required) -------
# Reports whether the IAM MFA Transit bootstrap has been done, without needing a
# privileged token and without decrypting or displaying anything.
# -- metadata-bootstrap --------------------------------------------------------
#
# ONE-TIME, ROOT. Creates the metadata trust domain and hands back a credential that is incapable of
# anything except reading version bookkeeping. Run once per environment; re-running is idempotent
# and simply re-issues the operator token.
#
# Root appears HERE and nowhere else. Vault cannot mint a token without a token, so the initial
# issuance is unavoidably privileged - but it is a deliberate operator ceremony, not something the
# routine command does behind the operator's back.
if ($Action -eq "metadata-bootstrap") {
    if ($state.sealed) {
        Write-Error "Vault is sealed. Unseal it first: . .\infra\docker\vault\bootstrap-local.ps1 -Action unseal"
        return
    }

    $rootSecure = Resolve-OperatorSecret -Path $InitFile -PropertyName "RootToken" `
                     -Prompt "Vault root token (metadata bootstrap)"

    $policyName = Write-VaultLocalMetadataPolicyApi -Address $address -TokenSecure $rootSecure `
                     -Environment $Environment -MountPoint $MountPoint
    Write-Host "Policy $policyName - READ on this environment's connector METADATA paths only."

    # The operator credential carries the metadata policy and NOTHING else. It deliberately has no
    # token-creation capability: with no ability to mint children there is no allowed_policies
    # surface to get wrong, and the credential simply cannot be escalated.
    $opSecure  = New-VaultLocalTokenApi -Address $address -TokenSecure $rootSecure `
                    -PolicyName $policyName -Renewable $true
    $opAccessor = Get-VaultLocalLastTokenAccessor
    $rootSecure = $null

    # Fail closed if the bootstrap ever produced something stronger than intended.
    $granted = Get-VaultLocalTokenPoliciesApi -Address $address -TokenSecure $opSecure
    if ($granted -contains 'root') {
        Write-Error "REFUSING to persist a metadata operator token that carries root."
        return
    }
    $unexpected = @($granted | Where-Object { $_ -ne 'default' -and $_ -ne $policyName })
    if ($unexpected.Count -gt 0) {
        Write-Error ("REFUSING to persist a metadata operator token with unexpected policies: " +
                     ($unexpected -join ', '))
        return
    }

    Save-VaultLocalMetadataToken -TokenSecure $opSecure -Accessor $opAccessor -Environment $Environment
    $opSecure = $null

    Write-Host ""
    Write-Host "Metadata operator credential provisioned." -ForegroundColor Green
    Write-Host "  policies        : $($granted -join ', ')   (no root, no secret/data)"
    Write-Host "  stored          : $(Get-VaultLocalMetadataStatePath)  (DPAPI-protected; value not displayed)"
    Write-Host "  separate from   : the API runtime token state, which was not read or modified"
    Write-Host ""
    Write-Host "  Routine reads now require no root:"
    Write-Host "    .\infra\docker\vault\bootstrap-local.ps1 -Action metadata -OrganizationId <id> -ConnectorId <id>"
    Write-Host ""
    return
}

# -- metadata ------------------------------------------------------------------
#
# ROUTINE, AND DELIBERATELY NON-ROOT. Answers one question - "what KV version is this connector's
# secret at?" - which is how an operator proves a maintenance action did not mutate a credential.
#
# It uses ONLY the credential provisioned by -Action metadata-bootstrap. There is no root path here
# and no fallback: if the bootstrap has not been run, this fails with an instruction. A command that
# quietly escalated to root when its narrow credential was missing would defeat the entire design,
# because the routine case would then be indistinguishable from a privileged one.
#
# It also never touches the API runtime token: no mint, no revoke, no read or write of that state
# file. Safe to run against a live stack.
if ($Action -eq "metadata") {
    if ([string]::IsNullOrWhiteSpace($OrganizationId) -or [string]::IsNullOrWhiteSpace($ConnectorId)) {
        Write-Error "-Action metadata requires -OrganizationId and -ConnectorId (both UUIDs)."
        return
    }
    if ($state.sealed) {
        Write-Error "Vault is sealed. Unseal it first: . .\infra\docker\vault\bootstrap-local.ps1 -Action unseal"
        return
    }

    $opSecure = Read-VaultLocalMetadataToken -Environment $Environment
    if (-not $opSecure) {
        Write-Error ("No metadata operator credential for environment '$Environment'. Run the one-time " +
                     "bootstrap first:`n" +
                     "    . .\infra\docker\vault\bootstrap-local.ps1 -Action metadata-bootstrap`n" +
                     "This command does not fall back to root.")
        return
    }

    try {
        $meta = Get-VaultLocalConnectorSecretMetadataApi -Address $address -TokenSecure $opSecure `
                   -Environment $Environment -OrganizationId $OrganizationId -ConnectorId $ConnectorId `
                   -MountPoint $MountPoint
    }
    catch {
        Write-Error ("Metadata read failed. If the credential has expired or been revoked, re-run " +
                     "-Action metadata-bootstrap. Underlying status: $($_.Exception.Message)")
        return
    }
    finally { $opSecure = $null }

    Write-Host ""
    Write-Host "Connector secret metadata (no secret value is read or returned)" -ForegroundColor Cyan
    Write-Host "  environment     : $Environment"
    Write-Host "  current version : $($meta.CurrentVersion)"
    Write-Host "  oldest version  : $($meta.OldestVersion)"
    Write-Host "  created         : $($meta.CreatedTime)"
    Write-Host "  updated         : $($meta.UpdatedTime)"
    Write-Host "  versions held   : $($meta.VersionCount)"
    Write-Host ""
    Write-Host "  Read with the non-root metadata operator credential. The API runtime token was"
    Write-Host "  not read, replaced or revoked."
    Write-Host ""

    return $meta
}

if ($Action -eq "mfa-transit-status") {
    Write-Host ""
    Write-Host "IAM MFA Transit bootstrap status" -ForegroundColor Cyan
    Write-Host "  vault address    : $address"
    Write-Host "  sealed           : $($state.sealed)"
    Write-Host "  initialized      : $($state.initialized)"

    $tokenPresent = -not [string]::IsNullOrWhiteSpace($env:ORQENTRA_VAULT_IAM_TOKEN)
    Write-Host "  ORQENTRA_VAULT_IAM_TOKEN present in this session : $tokenPresent"
    Write-Host ""
    Write-Host "  Mount, key and policy state require a privileged token and are"
    Write-Host "  reported by -Action mfa-transit, which is idempotent and safe to re-run."
    Write-Host ""
    return
}

# -- mfa-transit ---------------------------------------------------------------
#
# Local development operator bootstrap for IAM MFA seed encryption.
#
# TOTP seeds are stored in PostgreSQL as Vault Transit ciphertext, so the
# encryption key never leaves Vault. This action prepares that: the transit
# mount, one non-exportable key, a policy scoped to encrypt/decrypt THAT key
# only, and a runtime token bound to it.
#
# It is idempotent - re-running confirms rather than duplicates - and it touches
# nothing belonging to the connector-secret (KV) trust domain.
if ($Action -eq "mfa-transit") {
    if ($state.sealed) {
        Write-Host ""
        Write-Host "Vault is SEALED." -ForegroundColor Red
        Write-Host ""
        Write-Host "Unsealing is a separate operator ceremony and this action will not perform it."
        Write-Host "Run the approved workflow first, dot-sourced, then re-run this action:"
        Write-Host ""
        Write-Host "    . .\infra\docker\vault\bootstrap-local.ps1 -Action unseal"
        Write-Host "    . .\infra\docker\vault\bootstrap-local.ps1 -Action mfa-transit"
        Write-Host ""
        return
    }

    if (-not (Assert-OperatorPresence -ActionName 'mfa-transit')) { return }

    $RootToken = Resolve-OperatorSecret -Explicit $RootToken -Path $InitFile -PropertyName "RootToken" -Prompt "Root (or privileged) token"
    if (-not $RootToken -or $RootToken.Length -le 0) { Write-Error "No privileged token provided."; return }

    try {
        $transitResult = Enable-VaultLocalTransitApi -Address $address -TokenSecure $RootToken
        Write-Host "Transit mount 'transit/': $transitResult."

        $keyResult = New-VaultLocalTransitKeyApi -Address $address -TokenSecure $RootToken
        Write-Host "Transit key 'orqentra-mfa': $keyResult (aes256-gcm96, non-exportable, no plaintext backup)."

        $policyName = Write-VaultLocalIamMfaPolicyApi -Address $address -TokenSecure $RootToken -Environment $Environment
        Write-Host "Wrote policy: $policyName - update on transit/encrypt/orqentra-mfa and transit/decrypt/orqentra-mfa ONLY."

        # A separate identity from the API's connector token on purpose: the two
        # services must not be able to use each other's Vault capability.
        $iamTokenSecure = New-VaultLocalTokenApi -Address $address -TokenSecure $RootToken -PolicyName $policyName
        $env:ORQENTRA_VAULT_IAM_TOKEN = ConvertFrom-VaultLocalSecureString -Secure $iamTokenSecure

        # Record the new token's ACCESSOR so a later run can revoke the one it replaces.
        # Without this, every re-run leaves the previous token valid and unaccounted for — which
        # is exactly how an orphan came to exist. The accessor is a revocation handle, not a
        # credential: it cannot authenticate.
        $newInfo = Get-VaultLocalTokenSelfInfoApi -Address $address -TokenSecure $iamTokenSecure
        $priorAccessor = Read-VaultLocalMfaTokenAccessor

        if ($priorAccessor -and $priorAccessor -ne $newInfo.accessor) {
            $prior = Get-VaultLocalTokenByAccessorApi -Address $address -TokenSecure $RootToken -Accessor $priorAccessor
            if ($prior) {
                # Revoke EXACTLY the accessor this workflow issued last time. Never by policy and
                # never by path: either could take unrelated tokens with it.
                Revoke-VaultLocalTokenAccessorApi -Address $address -TokenSecure $RootToken -Accessor $priorAccessor | Out-Null
                Write-Host "Revoked the previous IAM MFA runtime token (accessor $priorAccessor)."
            }
        }

        Save-VaultLocalMfaTokenAccessor -Accessor $newInfo.accessor
        Write-Host "Issued IAM MFA runtime token (accessor $($newInfo.accessor)); value not displayed."

        $iamTokenSecure = $null
    }
    finally {
        # The root token never reaches IAM, and never outlives this block.
        $RootToken = $null
    }

    Write-Host ""
    Write-Host "ORQENTRA_VAULT_IAM_TOKEN is set in THIS session (value not displayed)."
    Write-Host "It is scoped to MFA Transit encrypt/decrypt only - it is NOT the connector"
    Write-Host "token, NOT the migration token, and NOT root."
    Write-Host ""
    Write-Host "If this script was not dot-sourced the variable was NOT set - re-run it as:"
    Write-Host "    . .\infra\docker\vault\bootstrap-local.ps1 -Action mfa-transit"
    Write-Host ""
    Write-Host "Verify the restricted identity with:"
    Write-Host "    .\infra\docker\vault\test-mfa-transit-policy.ps1"
}

# -- mfa-token-adopt-current ---------------------------------------------------
#
# Brings the token already in this shell under accessor tracking.
#
# WHY THIS EXISTS
#   Accessor tracking was added after the current IAM MFA token had been issued, so
#   ~/.orqentra-vault-mfa-state.xml may not know about it. The next mfa-transit rotation revokes
#   "the previously tracked accessor" — and if the current token is not the tracked one, that
#   rotation would leave it valid and unaccounted for. Exactly the orphan situation this whole
#   lifecycle exists to prevent, one turn later.
#
# DELIBERATELY UNPRIVILEGED
#   No root token, no Assert-OperatorPresence gate, and no Vault administration. It authenticates
#   as the token being adopted and asks Vault about itself, which any holder of that token may
#   already do. It mints nothing, revokes nothing, and never handles the token value beyond the
#   lookup call.
if ($Action -eq "mfa-token-adopt-current") {
    $mfaPolicy = "orqentra-iam-mfa-$Environment"

    if ([string]::IsNullOrWhiteSpace($env:ORQENTRA_VAULT_IAM_TOKEN)) {
        Write-Host ""
        Write-Host "ORQENTRA_VAULT_IAM_TOKEN is not set in this shell." -ForegroundColor Red
        Write-Host "Run this from the shell that holds the current IAM MFA runtime token."
        Write-Host ""
        return
    }

    $currentSecure = ConvertTo-SecureString -String $env:ORQENTRA_VAULT_IAM_TOKEN -AsPlainText -Force
    try {
        $selfInfo = Get-VaultLocalTokenSelfInfoApi -Address $address -TokenSecure $currentSecure
    }
    catch {
        Write-Host ""
        Write-Host "Self-lookup failed: the token in this shell is not valid against $address." -ForegroundColor Red
        Write-Host "Nothing was written."
        Write-Host ""
        return
    }
    finally { $currentSecure = $null }

    # Adopt only a token that is exactly what the MFA runtime identity is supposed to be. A token
    # with extra policies is a different, broader identity, and recording it here would quietly
    # make that breadth the thing the lifecycle protects.
    $policies    = @($selfInfo.policies) | Sort-Object
    $expected    = @('default', $mfaPolicy) | Sort-Object
    $policiesOk  = ($policies.Count -eq $expected.Count) -and
                   (-not (Compare-Object -ReferenceObject $policies -DifferenceObject $expected))

    Write-Host ""
    Write-Host "Current ORQENTRA_VAULT_IAM_TOKEN in this shell:" -ForegroundColor Cyan
    Write-Host "  accessor : $($selfInfo.accessor)"
    Write-Host "  policies : $($policies -join ', ')"
    Write-Host "  issued   : $($selfInfo.creation_time)"
    Write-Host "  ttl      : $($selfInfo.ttl)"

    if (-not $policiesOk) {
        Write-Host ""
        Write-Host "STOP: policies are not exactly 'default' and '$mfaPolicy'." -ForegroundColor Red
        Write-Host "Refusing to adopt. Nothing was written."
        Write-Host ""
        return
    }

    $priorAccessor = Read-VaultLocalMfaTokenAccessor

    if ($priorAccessor -eq $selfInfo.accessor) {
        Write-Host ""
        Write-Host "Already tracked - this accessor is the one recorded in the MFA state file." -ForegroundColor Green
        Write-Host "No change made."
        Write-Host ""
        return
    }

    if ($priorAccessor) {
        # Overwriting means the previously tracked token stops being tracked, so it is named here
        # rather than silently dropped: it may itself need revoking.
        Write-Host ""
        Write-Host "WARNING: the MFA state file currently tracks a DIFFERENT accessor:" -ForegroundColor Yellow
        Write-Host "  previously tracked : $priorAccessor"
        Write-Host "  adopting instead   : $($selfInfo.accessor)"
        Write-Host ""
        Write-Host "After adopting, the previously tracked token is no longer covered by rotation."
        Write-Host "If it is still valid and unwanted, revoke it explicitly by accessor:"
        Write-Host "    . .\infra\docker\vault\bootstrap-local.ps1 -Action mfa-token-revoke -OperatorApproved -Accessor $priorAccessor"
    }

    Save-VaultLocalMfaTokenAccessor -Accessor $selfInfo.accessor

    Write-Host ""
    Write-Host "Adopted. Accessor $($selfInfo.accessor) is now the tracked IAM MFA runtime token." -ForegroundColor Green
    Write-Host "  state file : $(Get-VaultLocalMfaStatePath)"
    Write-Host "  the token VALUE was neither displayed nor stored - only its accessor."
    Write-Host ""
    Write-Host "A future '-Action mfa-transit' will now revoke exactly this accessor when it"
    Write-Host "issues a replacement, instead of leaving it orphaned."
    Write-Host ""
}

# -- mfa-token-audit -----------------------------------------------------------
#
# Builds the candidate table for cleaning up IAM MFA runtime tokens.
#
# Reports ACCESSORS ONLY. Vault exposes no API that returns a token value from an accessor, which
# is what makes this safe to print and safe to act on.
if ($Action -eq "mfa-token-audit") {
    $mfaPolicy = "orqentra-iam-mfa-$Environment"

    # Non-privileged first: identify the CURRENT token from the shell, using only itself.
    $currentAccessor = $null
    if (-not [string]::IsNullOrWhiteSpace($env:ORQENTRA_VAULT_IAM_TOKEN)) {
        $currentSecure = ConvertTo-SecureString -String $env:ORQENTRA_VAULT_IAM_TOKEN -AsPlainText -Force
        try {
            $selfInfo = Get-VaultLocalTokenSelfInfoApi -Address $address -TokenSecure $currentSecure
            $currentAccessor = $selfInfo.accessor
            Write-Host ""
            Write-Host "Current ORQENTRA_VAULT_IAM_TOKEN in this shell:" -ForegroundColor Cyan
            Write-Host "  accessor : $($selfInfo.accessor)"
            Write-Host "  policies : $($selfInfo.policies -join ', ')"
            Write-Host "  issued   : $($selfInfo.creation_time)"
            Write-Host "  ttl      : $($selfInfo.ttl)"

            $appPolicies = @($selfInfo.policies | Where-Object { $_ -ne 'default' })
            if ($appPolicies.Count -ne 1 -or $appPolicies[0] -ne $mfaPolicy) {
                Write-Host ""
                Write-Host "STOP: the current token carries unexpected policies." -ForegroundColor Red
                Write-Host "Expected exactly '$mfaPolicy' (plus Vault's 'default')."
                return
            }
        }
        finally { $currentSecure = $null }
    } else {
        Write-Host ""
        Write-Host "ORQENTRA_VAULT_IAM_TOKEN is not set in this shell; the table below cannot mark" -ForegroundColor Yellow
        Write-Host "which accessor is current. Run this from the shell that holds it."
    }

    if (-not (Assert-OperatorPresence -ActionName 'mfa-token-audit')) { return }

    $RootToken = Resolve-OperatorSecret -Explicit $RootToken -Path $InitFile -PropertyName "RootToken" -Prompt "Root (or privileged) token"
    if (-not $RootToken -or $RootToken.Length -le 0) { Write-Error "No privileged token provided."; return }

    try {
        $rows = @()
        foreach ($acc in (Get-VaultLocalTokenAccessorsApi -Address $address -TokenSecure $RootToken)) {
            $info = Get-VaultLocalTokenByAccessorApi -Address $address -TokenSecure $RootToken -Accessor $acc
            if (-not $info) { continue }
            if (@($info.policies) -notcontains $mfaPolicy) { continue }

            $rows += [pscustomobject]@{
                Accessor = $acc
                Issued   = $info.creation_time
                Policies = (@($info.policies) -join ',')
                Current  = if ($acc -eq $currentAccessor) { 'YES' } else { 'no' }
                TTL      = $info.ttl
            }
        }
    }
    finally { $RootToken = $null }

    Write-Host ""
    Write-Host "Tokens carrying policy '$mfaPolicy' (accessors only, no token values):" -ForegroundColor Cyan
    $rows | Sort-Object Issued | Format-Table -AutoSize | Out-String | Write-Host

    Write-Host "Revoke exactly one, by accessor:"
    Write-Host "    . .\infra\docker\vault\bootstrap-local.ps1 -Action mfa-token-revoke -OperatorApproved -Accessor <ACCESSOR>"
    Write-Host ""
    Write-Host "Never revoke by policy or by path: either would take unrelated tokens with it."
}

# -- mfa-token-revoke ----------------------------------------------------------
#
# Revokes EXACTLY ONE token, by accessor. Refuses to touch the token in this shell.
if ($Action -eq "mfa-token-revoke") {
    if ([string]::IsNullOrWhiteSpace($Accessor)) {
        Write-Error "-Accessor is required. Run -Action mfa-token-audit first to obtain it."
        return
    }

    # Refuse to revoke the shell's own token: that would break the running workflow and is
    # almost never the intent of a cleanup.
    if (-not [string]::IsNullOrWhiteSpace($env:ORQENTRA_VAULT_IAM_TOKEN)) {
        $currentSecure = ConvertTo-SecureString -String $env:ORQENTRA_VAULT_IAM_TOKEN -AsPlainText -Force
        try {
            $selfInfo = Get-VaultLocalTokenSelfInfoApi -Address $address -TokenSecure $currentSecure
            if ($selfInfo.accessor -eq $Accessor) {
                Write-Host ""
                Write-Host "Refusing: that accessor is the token in THIS shell." -ForegroundColor Red
                Write-Host "Revoking it would break the current workflow. Pick the other accessor."
                return
            }
        }
        finally { $currentSecure = $null }
    }

    if (-not (Assert-OperatorPresence -ActionName 'mfa-token-revoke')) { return }

    $RootToken = Resolve-OperatorSecret -Explicit $RootToken -Path $InitFile -PropertyName "RootToken" -Prompt "Root (or privileged) token"
    if (-not $RootToken -or $RootToken.Length -le 0) { Write-Error "No privileged token provided."; return }

    try {
        $before = Get-VaultLocalTokenByAccessorApi -Address $address -TokenSecure $RootToken -Accessor $Accessor
        if (-not $before) {
            Write-Host "Accessor $Accessor is not valid (already revoked or unknown). Nothing to do."
            return
        }
        Write-Host "Revoking accessor $Accessor (policies: $(@($before.policies) -join ','), issued $($before.creation_time))"

        Revoke-VaultLocalTokenAccessorApi -Address $address -TokenSecure $RootToken -Accessor $Accessor | Out-Null

        $after = Get-VaultLocalTokenByAccessorApi -Address $address -TokenSecure $RootToken -Accessor $Accessor
        if ($after) {
            Write-Host "FAILED: accessor $Accessor still resolves after revocation." -ForegroundColor Red
        } else {
            Write-Host "Revoked. Accessor $Accessor no longer resolves." -ForegroundColor Green
        }
    }
    finally { $RootToken = $null }
}

$UnsealKey = $null; $RootToken = $null; $freshUnsealKey = $null; $freshRootToken = $null
