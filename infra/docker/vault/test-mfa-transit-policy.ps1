<#
.SYNOPSIS
    Proves the IAM MFA Vault identity can do exactly one thing and nothing else.

.DESCRIPTION
    orqentra-iam encrypts TOTP seeds with Vault Transit so the encryption key never leaves Vault.
    That is only worth anything if the token IAM holds is genuinely confined to that key: a token
    that could also read connector secrets, create keys, or decrypt with a different key would
    make the separation cosmetic.

    This harness runs as the RESTRICTED token — never as root — and asserts both halves:

      ALLOWED   encrypt and decrypt with the orqentra-mfa key
      DENIED    connector KV read/write, transit key create/read/config/delete,
                unrelated transit keys, policy read/write, sys administration

    It requires ORQENTRA_VAULT_IAM_TOKEN in the environment, which
    `. .\infra\docker\vault\bootstrap-local.ps1 -Action mfa-transit` sets.

.NOTES
    Uses a FIXED, non-sensitive test constant as plaintext. A real TOTP seed is never sent here,
    and the round-tripped value is compared internally rather than printed.
#>
[CmdletBinding()]
param(
    [string]$VaultAddress,
    [string]$ContainerName = 'orqentra-vault-persistent',
    [string]$KeyName       = 'orqentra-mfa',
    [string]$MountPoint    = 'transit'
)

# Not 'Stop': every DENIED assertion below is an expected HTTP failure, and a terminating error
# on the first one would end the run before it proved anything.
$ErrorActionPreference = 'Continue'

. (Join-Path $PSScriptRoot 'vault-local-lib.ps1')

$script:failures = 0
function Check {
    param([string]$Name, [bool]$Ok)
    if ($Ok) { Write-Host ("  [PASS] {0}" -f $Name) -ForegroundColor Green }
    else     { Write-Host ("  [FAIL] {0}" -f $Name) -ForegroundColor Red; $script:failures++ }
}

$token = $env:ORQENTRA_VAULT_IAM_TOKEN
if ([string]::IsNullOrWhiteSpace($token)) {
    Write-Host ''
    Write-Host 'ERROR: ORQENTRA_VAULT_IAM_TOKEN is not set in this shell.' -ForegroundColor Red
    Write-Host ''
    Write-Host 'Run the operator bootstrap first, dot-sourced:'
    Write-Host '    . .\infra\docker\vault\bootstrap-local.ps1 -Action unseal'
    Write-Host '    . .\infra\docker\vault\bootstrap-local.ps1 -Action mfa-transit'
    Write-Host ''
    exit 1
}

$address = Resolve-VaultLocalApiAddress -ContainerName $ContainerName -Address $VaultAddress

<#
    One raw HTTP call as the restricted token. Returns the status code and body so a denial can be
    asserted positively rather than inferred from an exception type.
#>
function Invoke-AsIam {
    param([string]$Path, [string]$Method = 'GET', $Body)

    $uri = "$($address.TrimEnd('/'))/v1/$Path"
    $headers = @{ 'X-Vault-Token' = $token }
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

# A fixed, non-sensitive constant. Never a real seed.
$TestPlaintext = 'orqentra-mfa-transit-harness-fixed-test-vector'
$b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($TestPlaintext))

Write-Host ''
Write-Host '=== ALLOWED: the one capability IAM is supposed to have ===' -ForegroundColor Cyan

$enc = Invoke-AsIam -Path "$MountPoint/encrypt/$KeyName" -Method 'POST' -Body @{ plaintext = $b64 }
Check "encrypt with $KeyName succeeds (got $($enc.Code))" ($enc.Code -eq 200)

$ciphertext = $null
if ($enc.Code -eq 200) { $ciphertext = ($enc.Body | ConvertFrom-Json).data.ciphertext }
Check 'ciphertext returned and is Vault-formatted' ($ciphertext -like 'vault:v*')

if ($ciphertext) {
    $dec = Invoke-AsIam -Path "$MountPoint/decrypt/$KeyName" -Method 'POST' -Body @{ ciphertext = $ciphertext }
    Check "decrypt with $KeyName succeeds (got $($dec.Code))" ($dec.Code -eq 200)

    if ($dec.Code -eq 200) {
        $roundTripped = [Text.Encoding]::UTF8.GetString(
            [Convert]::FromBase64String((($dec.Body | ConvertFrom-Json).data.plaintext)))
        # Compared, never printed - the harness must not model printing decrypted material.
        Check 'round-trip returns the original plaintext' ($roundTripped -eq $TestPlaintext)
    }
}

Write-Host ''
Write-Host '=== DENIED: everything else ===' -ForegroundColor Cyan

# Vault answers an unpermitted path with 403; a 404 would mean the path does not exist, which
# would make the assertion vacuous. Both are accepted as "not usable", but 200 never is.
function CheckDenied {
    param([string]$Name, $Result)
    Check "$Name (got $($Result.Code))" ($Result.Code -ne 200)
}

CheckDenied 'read connector KV secret'            (Invoke-AsIam -Path 'secret/data/orqentra/development/connectors/probe')
CheckDenied 'write connector KV secret'           (Invoke-AsIam -Path 'secret/data/orqentra/development/connectors/probe' -Method 'POST' -Body @{ data = @{ x = 'y' } })
CheckDenied 'list connector KV'                   (Invoke-AsIam -Path 'secret/metadata/orqentra?list=true')
CheckDenied "read the $KeyName key definition"    (Invoke-AsIam -Path "$MountPoint/keys/$KeyName")
CheckDenied 'list transit keys'                   (Invoke-AsIam -Path "$MountPoint/keys?list=true")
CheckDenied 'create a new transit key'            (Invoke-AsIam -Path "$MountPoint/keys/harness-should-not-exist" -Method 'POST' -Body @{ type = 'aes256-gcm96' })
CheckDenied 'configure the MFA key'               (Invoke-AsIam -Path "$MountPoint/keys/$KeyName/config" -Method 'POST' -Body @{ deletion_allowed = $true })
CheckDenied 'rotate the MFA key'                  (Invoke-AsIam -Path "$MountPoint/keys/$KeyName/rotate" -Method 'POST' -Body @{})
CheckDenied 'export the MFA key'                  (Invoke-AsIam -Path "$MountPoint/export/encryption-key/$KeyName")
CheckDenied 'delete the MFA key'                  (Invoke-AsIam -Path "$MountPoint/keys/$KeyName" -Method 'DELETE')
CheckDenied 'encrypt with an unrelated key'       (Invoke-AsIam -Path "$MountPoint/encrypt/some-other-key" -Method 'POST' -Body @{ plaintext = $b64 })
CheckDenied 'decrypt with an unrelated key'       (Invoke-AsIam -Path "$MountPoint/decrypt/some-other-key" -Method 'POST' -Body @{ ciphertext = 'vault:v1:AAAA' })
CheckDenied 'read a policy'                       (Invoke-AsIam -Path 'sys/policies/acl/orqentra-iam-mfa-development')
CheckDenied 'write a policy'                      (Invoke-AsIam -Path 'sys/policies/acl/harness-should-not-exist' -Method 'PUT' -Body @{ policy = 'path "*" { capabilities = ["read"] }' })
CheckDenied 'list mounts'                         (Invoke-AsIam -Path 'sys/mounts')
CheckDenied 'enable a mount'                      (Invoke-AsIam -Path 'sys/mounts/harness-should-not-exist' -Method 'POST' -Body @{ type = 'kv' })
CheckDenied 'read seal status via sys (admin)'    (Invoke-AsIam -Path 'sys/step-down' -Method 'PUT')
CheckDenied 'create a child token with policies'  (Invoke-AsIam -Path 'auth/token/create' -Method 'POST' -Body @{ policies = @('root') })

Write-Host ''
if ($script:failures -eq 0) { Write-Host 'IAM MFA TRANSIT POLICY HARNESS: PASS' -ForegroundColor Green; exit 0 }
else { Write-Host "IAM MFA TRANSIT POLICY HARNESS: FAIL ($($script:failures) checks)" -ForegroundColor Red; exit 1 }
