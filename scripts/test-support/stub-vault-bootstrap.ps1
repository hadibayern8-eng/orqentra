<#
.SYNOPSIS
    Stub replacement for infra/docker/vault/bootstrap-local.ps1, for scripts/test-start-local-dev.ps1.

.DESCRIPTION
    Models exactly the actions start-local-dev.ps1 calls (unseal, api-token, mfa-transit) without
    a real Vault. Every invocation is appended to $env:ORQ_STUB_VAULT_LOG as "<Action>
    OperatorApproved=<bool>" so a test can assert precisely which actions ran, in what order, and
    that neither 'policies' nor any migration-token path was ever invoked - -Action policies
    mints a fresh migration token on every call and start-local-dev.ps1 must never call it.

    $env:ORQ_STUB_MFA_CONFIRM controls the mfa-transit outcome: '1' (default) sets
    ORQENTRA_VAULT_IAM_TOKEN, as if the operator typed CONFIRM; '0' leaves it unset, modelling a
    declined or non-interactive confirmation - exactly what the REAL Assert-OperatorPresence gate
    already does on EOF, which this stub does not need to re-implement or re-test.

    Like the real script, uses `return` rather than `exit`: this file is dot-sourced by the
    caller, and `exit` inside a dot-sourced script would terminate the caller's whole process.

    Every value this stub sets is an obvious synthetic sentinel, never anything that resembles a
    real credential.

    PARAMETER SURFACE MUST MATCH bootstrap-local.ps1 EXACTLY - not just the actions this stub
    implements. A live run once hit "Could not reach Vault at  after the unseal step" (address
    silently blank) because dot-sourcing the REAL script also binds ITS OWN -VaultAddress
    parameter into the caller's scope, clobbering start-local-dev.ps1's own $VaultAddress the
    instant a dot-sourced call omitted it. This stub's param block previously had no -VaultAddress
    at all, so it could never have caught that - a stub that only models the actions it cares
    about, rather than the full real signature, is exactly how this kind of bug hides from tests.
    Every parameter below exists ONLY so an omitted-vs-passed -VaultAddress (and friends) behaves
    identically to the real script from the caller's point of view; none of them change this
    stub's behavior.
#>
param(
    [ValidateSet('status', 'unseal', 'policies', 'api-token', 'mfa-transit', 'mfa-transit-status',
                 'mfa-token-audit', 'mfa-token-revoke', 'mfa-token-adopt-current', 'all')]
    [string]$Action        = 'status',
    [string]$Environment   = 'development',
    [string]$ContainerName = 'orqentra-vault-persistent',
    [string]$MountPoint    = 'secret',
    [string]$VaultAddress,
    [string]$InitFile,
    [System.Security.SecureString]$UnsealKey,
    [System.Security.SecureString]$RootToken,
    [switch]$OperatorApproved,
    [string]$Accessor
)

if ($env:ORQ_STUB_VAULT_LOG) {
    # VaultAddress is logged explicitly (never assumed) so a test can catch a recurrence of the
    # exact bug this file's header describes: an omitted/clobbered -VaultAddress on any call.
    $addrForLog = if ($VaultAddress) { $VaultAddress } else { '(EMPTY)' }
    [System.IO.File]::AppendAllText($env:ORQ_STUB_VAULT_LOG, "$Action OperatorApproved=$($OperatorApproved.IsPresent) VaultAddress=$addrForLog`n")
}

switch ($Action) {
    'unseal' {
        Write-Host 'stub: Vault already unsealed (no-op).'
        return
    }
    'api-token' {
        $env:ORQENTRA_VAULT_APP_TOKEN = 'STUB-API-TOKEN-' + [Guid]::NewGuid().ToString('N').Substring(0, 12)
        Write-Host 'stub: issued API runtime token (value not real).'
        return
    }
    'mfa-transit' {
        $confirm = if ($null -eq $env:ORQ_STUB_MFA_CONFIRM) { '1' } else { $env:ORQ_STUB_MFA_CONFIRM }
        if ($confirm -eq '1') {
            $env:ORQENTRA_VAULT_IAM_TOKEN = 'STUB-IAM-TOKEN-' + [Guid]::NewGuid().ToString('N').Substring(0, 12)
            Write-Host 'stub: issued IAM MFA runtime token (value not real).'
        }
        else {
            Write-Host 'stub: mfa-transit not confirmed (simulating decline / non-interactive EOF) - token NOT issued.'
        }
        return
    }
    default {
        Write-Host "stub: action '$Action' acknowledged, no state change."
        return
    }
}
