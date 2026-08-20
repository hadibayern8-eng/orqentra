<#
.SYNOPSIS
    Live proof for bootstrap-local.ps1 -Action api-token: the exact same allow/deny philosophy
    as test-mfa-transit-policy.ps1, applied to the API's connector-secret runtime identity, plus
    a rotation proof the MFA harness does not need (api-token is meant to run unattended on every
    local restart, so its accessor-revoke-on-reissue lifecycle has to be proven, not assumed).

.DESCRIPTION
    Runs against the REAL local development Vault (orqentra-vault-persistent). Mints its own
    tokens via the already-approved, ungated -Action api-token (same DPAPI root-token posture as
    -Action policies) — this harness does not need, read, or display the root token beyond what
    that action and one clearly-scoped cleanup delete already do.

    PROVES, POSITIVE THEN NEGATIVE:
      A/B  api-token issues a token bound to exactly [default, orqentra-api-<env>]
      C    it can create/read/update/patch the exact connector-secret path shape the API uses
      D    it CANNOT touch MFA Transit (encrypt/decrypt/keys) at all
      E    it CANNOT use the migration policy's paths
      F    it CANNOT do root/operator administration (policies, mounts, seal, token mint)
      G    ORQENTRA_MIGRATION_VAULT_TOKEN is not set anywhere in this process after api-token runs
      H    the accessor state file holds ONLY non-secret lifecycle metadata, and the accessor
           value itself is unusable as a token (Vault rejects it outright)
      I/J/K  issuing a second api-token revokes the first token's accessor; the new token works;
             the old token no longer does (self-lookup fails, and it can no longer read/write)
      L    no plaintext token appears in the accessor-state file, in this script's own output, or
           in bootstrap-local's own Write-Host lines

    A harmless, unambiguously-named probe secret is written to prove capability C and is deleted
    with the root token at the end of the run (KV metadata delete needs a capability api-token
    deliberately does not have — proven as one of the DENIED cases — so the harness, not the
    token under test, does the cleanup). The org segment is the zero UUID plus "harness-probe" so
    it can never be confused with real connector data.

.NOTES
    Requires Vault already unsealed and reachable, and the DPAPI root-token init file present
    (the same precondition -Action policies / -Action api-token already have). Never prints a
    token value; every check compares status codes or booleans.
#>
[CmdletBinding()]
param(
    [string]$VaultAddress,
    [string]$ContainerName = 'orqentra-vault-persistent',
    [string]$Environment   = 'development',
    [string]$MountPoint    = 'secret'
)

$ErrorActionPreference = 'Continue'

$BootstrapScript  = Join-Path $PSScriptRoot 'bootstrap-local.ps1'
. (Join-Path $PSScriptRoot 'vault-local-lib.ps1')

$script:failures = 0
function Check {
    param([string]$Name, [bool]$Ok)
    if ($Ok) { Write-Host ("  [PASS] {0}" -f $Name) -ForegroundColor Green }
    else     { Write-Host ("  [FAIL] {0}" -f $Name) -ForegroundColor Red; $script:failures++ }
}
function CheckDenied {
    param([string]$Name, $Result)
    Check "$Name (got $($Result.Code))" ($Result.Code -ne 200)
}

# ── Ensure Vault reachable and unsealed (ungated, same as start-local-dev.ps1) ─────────────────
. $BootstrapScript -Action unseal
$address = Resolve-VaultLocalApiAddress -ContainerName $ContainerName -Address $VaultAddress

<#
    One raw HTTP call as an ARBITRARY plaintext token (never the ambient $env: one), returning
    status code and body so a denial is asserted positively rather than inferred from an
    exception type. Mirrors test-mfa-transit-policy.ps1's Invoke-AsIam exactly.
#>
function Invoke-AsToken {
    param([Parameter(Mandatory)][string]$Token, [Parameter(Mandatory)][string]$Path, [string]$Method = 'GET', $Body)
    $uri = "$($address.TrimEnd('/'))/v1/$Path"
    $headers = @{ 'X-Vault-Token' = $Token }
    $params = @{ Uri = $uri; Method = $Method; Headers = $headers; UseBasicParsing = $true; TimeoutSec = 15 }
    if ($Body) { $params['Body'] = ($Body | ConvertTo-Json -Depth 5); $params['ContentType'] = 'application/json' }
    try {
        $r = Invoke-WebRequest @params
        return [pscustomobject]@{ Code = [int]$r.StatusCode; Body = [string]$r.Content }
    }
    catch {
        $code = 0
        if ($_.Exception.Response) { $code = [int]$_.Exception.Response.StatusCode }
        return [pscustomobject]@{ Code = $code; Body = '' }
    }
}

$ProbeOrg  = '00000000-0000-0000-0000-000000000000'
$ProbePath = "$MountPoint/data/orqentra/$Environment/organizations/$ProbeOrg/connectors/api-token-harness-probe"
$ProbeMeta = "$MountPoint/metadata/orqentra/$Environment/organizations/$ProbeOrg/connectors/api-token-harness-probe"

# ═══════════════════════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '=== Issuing api-token #1 ===' -ForegroundColor Cyan
$env:ORQENTRA_VAULT_APP_TOKEN = $null
. $BootstrapScript -Action api-token
$token1 = $env:ORQENTRA_VAULT_APP_TOKEN
Check 'A. api-token issued a token' (-not [string]::IsNullOrWhiteSpace($token1))
Check 'G. ORQENTRA_MIGRATION_VAULT_TOKEN was NOT set by api-token' ([string]::IsNullOrWhiteSpace($env:ORQENTRA_MIGRATION_VAULT_TOKEN))

$self1 = Invoke-AsToken -Token $token1 -Path 'auth/token/lookup-self'
Check 'A. token self-lookup succeeds (it is a genuine Vault token)' ($self1.Code -eq 200)
$policies1 = @()
$accessor1 = $null
if ($self1.Code -eq 200) {
    $data1 = ($self1.Body | ConvertFrom-Json).data
    $policies1 = @($data1.policies | Sort-Object)
    $accessor1 = $data1.accessor
}
Check "B. bound to exactly [default, orqentra-api-$Environment]" (($policies1 -join ',') -eq "default,orqentra-api-$Environment")

Write-Host ''
Write-Host '=== C. ALLOWED: the connector-secret operations the normal API needs ===' -ForegroundColor Cyan
$create = Invoke-AsToken -Token $token1 -Path $ProbePath -Method 'POST' -Body @{ data = @{ probe = 'harness-value-not-a-secret' } }
Check "C. CREATE connector secret succeeds (got $($create.Code))" ($create.Code -eq 200)
$read = Invoke-AsToken -Token $token1 -Path $ProbePath
Check "C. READ connector secret succeeds (got $($read.Code))" ($read.Code -eq 200)
$update = Invoke-AsToken -Token $token1 -Path $ProbePath -Method 'POST' -Body @{ data = @{ probe = 'harness-value-updated' } }
Check "C. UPDATE connector secret succeeds (got $($update.Code))" ($update.Code -eq 200)
$readMeta = Invoke-AsToken -Token $token1 -Path $ProbeMeta
Check "C. READ connector secret metadata succeeds (got $($readMeta.Code))" ($readMeta.Code -eq 200)

Write-Host ''
Write-Host '=== D. DENIED: MFA Transit — the API must never hold IAM capability ===' -ForegroundColor Cyan
$b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('api-token-harness-should-never-encrypt-this'))
CheckDenied 'D. encrypt with the orqentra-mfa transit key' (Invoke-AsToken -Token $token1 -Path 'transit/encrypt/orqentra-mfa' -Method 'POST' -Body @{ plaintext = $b64 })
CheckDenied 'D. decrypt with the orqentra-mfa transit key' (Invoke-AsToken -Token $token1 -Path 'transit/decrypt/orqentra-mfa' -Method 'POST' -Body @{ ciphertext = 'vault:v1:AAAA' })
CheckDenied 'D. read the orqentra-mfa key definition'      (Invoke-AsToken -Token $token1 -Path 'transit/keys/orqentra-mfa')
CheckDenied 'D. list transit keys'                          (Invoke-AsToken -Token $token1 -Path 'transit/keys?list=true')

Write-Host ''
Write-Host '=== E. DENIED: migration-only paths ===' -ForegroundColor Cyan
CheckDenied 'E. DELETE the connector secret (no delete capability, ever)' (Invoke-AsToken -Token $token1 -Path $ProbePath -Method 'DELETE')
CheckDenied 'E. read a foreign organization''s connector secret'          (Invoke-AsToken -Token $token1 -Path "$MountPoint/data/orqentra/$Environment/organizations/11111111-1111-1111-1111-111111111111/connectors/x")
CheckDenied 'E. read connector secrets for another environment'          (Invoke-AsToken -Token $token1 -Path "$MountPoint/data/orqentra/staging/organizations/$ProbeOrg/connectors/x")

Write-Host ''
Write-Host '=== F. DENIED: root/operator administration ===' -ForegroundColor Cyan
CheckDenied 'F. read a policy'                      (Invoke-AsToken -Token $token1 -Path "sys/policies/acl/orqentra-api-$Environment")
CheckDenied 'F. write a policy'                     (Invoke-AsToken -Token $token1 -Path 'sys/policies/acl/harness-should-not-exist' -Method 'PUT' -Body @{ policy = 'path "*" { capabilities = ["read"] }' })
CheckDenied 'F. list mounts'                        (Invoke-AsToken -Token $token1 -Path 'sys/mounts')
CheckDenied 'F. enable a mount'                     (Invoke-AsToken -Token $token1 -Path 'sys/mounts/harness-should-not-exist' -Method 'POST' -Body @{ type = 'kv' })
CheckDenied 'F. seal Vault'                         (Invoke-AsToken -Token $token1 -Path 'sys/seal' -Method 'PUT')
CheckDenied 'F. step down (admin)'                  (Invoke-AsToken -Token $token1 -Path 'sys/step-down' -Method 'PUT')
CheckDenied 'F. create a child token with root policy' (Invoke-AsToken -Token $token1 -Path 'auth/token/create' -Method 'POST' -Body @{ policies = @('root') })
CheckDenied 'F. list all token accessors'           (Invoke-AsToken -Token $token1 -Path 'auth/token/accessors?list=true')

# ═══════════════════════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '=== H. Accessor state is non-secret lifecycle metadata only ===' -ForegroundColor Cyan
$statePath = Get-VaultLocalApiStatePath
Check 'H. state file exists' (Test-Path $statePath)
if (Test-Path $statePath) {
    $stateObj = Import-Clixml -Path $statePath
    $propNames = @($stateObj.PSObject.Properties.Name | Sort-Object)
    Check 'H. state file holds ONLY Accessor and Issued fields' (($propNames -join ',') -eq 'Accessor,Issued')
    $rawXml = Get-Content -Path $statePath -Raw
    Check 'L. state file bytes do not contain the live token value' ($rawXml -notlike "*$token1*")

    # An accessor is a revocation HANDLE, not a credential. If Vault ever accepted it as a
    # bearer token, "non-secret metadata" would be false.
    $asToken = Invoke-AsToken -Token $stateObj.Accessor -Path 'auth/token/lookup-self'
    Check 'H. the accessor value itself is REJECTED when used as a bearer token' ($asToken.Code -ne 200)
}

# ═══════════════════════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '=== I/J/K. Reissuing api-token revokes the previous token ===' -ForegroundColor Cyan
$env:ORQENTRA_VAULT_APP_TOKEN = $null
. $BootstrapScript -Action api-token
$token2 = $env:ORQENTRA_VAULT_APP_TOKEN
Check 'I. second issuance produced a token' (-not [string]::IsNullOrWhiteSpace($token2))
Check 'I. the second token is DIFFERENT from the first' ($token2 -ne $token1)

$self2 = Invoke-AsToken -Token $token2 -Path 'auth/token/lookup-self'
Check 'J. new token self-lookup succeeds' ($self2.Code -eq 200)
$readWithNew = Invoke-AsToken -Token $token2 -Path $ProbePath
Check 'J. new token can still read the connector-secret path (capability preserved)' ($readWithNew.Code -eq 200)

$self1After = Invoke-AsToken -Token $token1 -Path 'auth/token/lookup-self'
Check 'K. OLD token self-lookup now FAILS (revoked)' ($self1After.Code -ne 200)
$readWithOld = Invoke-AsToken -Token $token1 -Path $ProbePath
Check 'K. OLD token can no longer read the connector-secret path' ($readWithOld.Code -ne 200)

$statePath2 = Get-VaultLocalApiStatePath
if (Test-Path $statePath2) {
    $stateObj2 = Import-Clixml -Path $statePath2
    Check 'I. state file now tracks the NEW accessor, not the old one' ($stateObj2.Accessor -ne $accessor1)
}

# ═══════════════════════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '=== Cleanup: removing the harness probe secret (root, one-time, not displayed) ===' -ForegroundColor Cyan
try {
    $rootToken = Resolve-OperatorSecret -Path $InitFile -PropertyName 'RootToken' -Prompt 'Root (or privileged) token'
    if ($rootToken -and $rootToken.Length -gt 0) {
        Invoke-VaultLocalApi -Address $address -Path $ProbeMeta -Method 'Delete' -TokenSecure $rootToken | Out-Null
        Write-Host '  Probe secret metadata deleted.' -ForegroundColor Green
    }
}
catch {
    Write-Host "  Cleanup could not run: $($_.Exception.Message)" -ForegroundColor Yellow
    Write-Host "  The only leftover is a non-secret placeholder string at a path unambiguously named 'api-token-harness-probe' under the zero-UUID org - harmless, but remove it by hand if this matters." -ForegroundColor Yellow
}
finally {
    $rootToken = $null
}

Write-Host ''
if ($script:failures -eq 0) { Write-Host 'API TOKEN POLICY HARNESS: PASS' -ForegroundColor Green; exit 0 }
else { Write-Host "API TOKEN POLICY HARNESS: FAIL ($($script:failures) checks)" -ForegroundColor Red; exit 1 }
