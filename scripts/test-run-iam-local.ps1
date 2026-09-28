<#
.SYNOPSIS
    Focused tests for scripts/run-iam-local.ps1 and scripts/iam-db-credential.ps1.

.DESCRIPTION
    Uses synthetic fixtures only. No real credential is read, written, printed, or rotated, and
    the real DPAPI artifacts are never touched: every test supplies its own values through the
    child process environment, which the launcher honours ahead of the credential store.

    Covered:
      1.  the restricted PostgreSQL role is selected, never the privileged owner
      2.  POSTGRES_USER / POSTGRES_PASSWORD are NOT imported from .env
      3.  the database password is reported by presence only and never echoed
      4.  a missing database credential fails closed with actionable guidance
      5.  the failure explains why falling back to orqentra_dev is refused
      6.  a privileged role forced into the environment is rejected
      7.  the signing key is loaded and never printed
      8.  the issuer is required and reported (it is not a secret)
      9.  an occupied port is refused without terminating the owner
      10. the credential tool never prints the password in any action
      11. the credential store lives outside the repository
      12. (Item 12, S5b) the ingest service principal: IAM receives the verifier, never the raw
          secret; missing / partial / malformed principal fails closed; -NoServicePrincipal is an
          explicit, unambiguous rollback mode; the real helper's store is loaded end to end from a
          TEMP directory and neither the verifier nor the secret is ever printed

    The service-principal tests never read the real DPAPI store: every one supplies values through
    the child environment or points -ServicePrincipalStoreDir at a temporary directory.

    Exit code 0 = all passed, 1 = at least one failure.
#>

# Not 'Stop': this drives native commands whose benign stderr would otherwise terminate the run.
$ErrorActionPreference = 'Continue'

$RepoRoot        = Split-Path -Parent $PSScriptRoot
$LauncherScript  = Join-Path $PSScriptRoot 'run-iam-local.ps1'
$CredentialTool  = Join-Path $PSScriptRoot 'iam-db-credential.ps1'

# Synthetic sentinels. NOT real credentials — they exist so the tests can prove the launcher
# never echoes a secret.
$SentinelDbPassword = 'SENTINEL-IAM-DB-PASSWORD-7f3a91c4'
# Service-principal sentinels. The verifier has the Argon2id encoded SHAPE the launcher requires, but
# verifies nothing; the raw secret is what IAM must never be handed.
$SentinelSpClientId = 'sentinel-sp-client-5d0e'
$SentinelSpVerifier = '$argon2id$v=19$m=65536,t=3,p=1$U0VOVElORUxTQUxU$U0VOVElORUwtVkVSSUZJRVItNWQwZTk5'
$SentinelSpSecret   = 'SENTINEL-SP-RAW-SECRET-0123456789abcdef0123456789abcdef0123456789'
$SpToolScript       = Join-Path $PSScriptRoot 'ingest-service-principal.ps1'
$SpDefaults = @{ SERVICE_PRINCIPAL_CLIENT_ID = $SentinelSpClientId; SERVICE_PRINCIPAL_SECRET_HASH = $SentinelSpVerifier }

$script:pass = $true
function Check {
    param([string]$Name, [bool]$Condition)
    if ($Condition) { Write-Host ("  [PASS] {0}" -f $Name) -ForegroundColor Green }
    else            { Write-Host ("  [FAIL] {0}" -f $Name) -ForegroundColor Red; $script:pass = $false }
}

<#
    Runs the launcher in a CHILD PowerShell so its `exit` cannot end this test run, and so the
    environment it sees is exactly what we hand it.
#>
function Invoke-Launcher {
    param([string[]]$LauncherArgs, [hashtable]$Environment = @{}, [switch]$NoSpDefaults)

    # Service-principal sentinels are supplied by default so the pre-S5b scenarios keep testing what
    # they always tested, and so no scenario ever falls through to the operator's real DPAPI store.
    $merged = @{}
    if (-not $NoSpDefaults) { foreach ($k in $SpDefaults.Keys) { $merged[$k] = $SpDefaults[$k] } }
    foreach ($k in $Environment.Keys) { $merged[$k] = $Environment[$k] }

    $assignments = ($merged.GetEnumerator() | ForEach-Object {
        "`$env:$($_.Key) = '$($_.Value)'"
    }) -join '; '

    # Space-separated, NOT an @(...) array: passing an array to & makes it one positional
    # argument rather than separate parameters, and the launcher then silently ignores them.
    #
    # Parameter NAMES must stay unquoted. Quoting '-ValidateOnly' turns it into a positional
    # value, which binds to -Port and fails with an unhelpful Int32 conversion error.
    $argList = ($LauncherArgs | ForEach-Object {
        if ($_ -like '-*') { $_ } else { "'$_'" }
    }) -join ' '
    $command = "$assignments; & '$LauncherScript' $argList"

    $raw = & powershell -NoProfile -ExecutionPolicy Bypass -Command $command 2>&1 | Out-String
    # PowerShell wraps long error text at console width, which can split a phrase — or a secret —
    # across lines. Collapsing whitespace makes assertions wrap-independent and makes the
    # "secret must NOT appear" checks stricter by rejoining any wrapped value.
    return [pscustomobject]@{
        Output   = ($raw -replace '\s+', ' ')
        ExitCode = $LASTEXITCODE
    }
}

Write-Host ''
Write-Host '=== 1-3, 7-8: restricted role selected, nothing secret echoed ===' -ForegroundColor Cyan
$r = Invoke-Launcher -LauncherArgs @('-ValidateOnly') `
                     -Environment @{ ORQENTRA_PG_IAM_PASSWORD = $SentinelDbPassword }

Check '1a. runs the restricted role orqentra_iam'            ($r.Output -match 'POSTGRES_USERNAME:\s*orqentra_iam')
Check '1b. never selects the privileged orqentra_dev'        ($r.Output -notmatch 'POSTGRES_USERNAME:\s*orqentra_dev')
Check '1c. states no privileged role is in use'              ($r.Output -match 'privileged_role_used:\s*false')
Check '2a. POSTGRES_USER not imported from .env'             ($r.Output -notmatch 'imported_keys:[^ ]*POSTGRES_USER')
Check '2b. POSTGRES_PASSWORD not imported from .env'         ($r.Output -notmatch 'imported_keys:[^ ]*POSTGRES_PASSWORD')
Check '3a. database password value never printed'            ($r.Output -notmatch [regex]::Escape($SentinelDbPassword))
Check '3b. database password reported by presence only'      ($r.Output -match 'ORQENTRA_PG_IAM_PASSWORD_present:\s*true')
Check '7a. signing key reported by presence only'            ($r.Output -match 'JWT_PRIVATE_KEY_present:\s*true')
Check '7b. no private key material in output'                ($r.Output -notmatch 'BEGIN [A-Z ]*PRIVATE KEY')
Check '8.  issuer reported (not a secret; both services must agree)' ($r.Output -match 'JWT_ISSUER:\s*\S')

Write-Host ''
Write-Host '=== 4-5: missing database credential fails closed ===' -ForegroundColor Cyan
# An empty value must not be treated as "present". The launcher also consults the DPAPI store, so
# this points it at a store path that cannot exist.
$r4 = Invoke-Launcher -LauncherArgs @('-ValidateOnly') `
                      -Environment @{ ORQENTRA_PG_IAM_PASSWORD = ''; USERPROFILE = (Join-Path ([IO.Path]::GetTempPath()) "orq-no-store-$([guid]::NewGuid().ToString('N'))") }

Check '4a. missing credential exits non-zero'                ($r4.ExitCode -ne 0)
Check '4b. names the credential workflow'                    ($r4.Output -match 'iam-db-credential\.ps1')
Check '5a. states it will not fall back to a privileged role' ($r4.Output -match 'Refusing to fall back to the privileged development role')
Check '5b. explains the BYPASSRLS consequence'               ($r4.Output -match 'BYPASSRLS')
Check '5c. no IAM launch attempted'                          ($r4.Output -notmatch 'Starting orqentra-iam')

Write-Host ''
Write-Host '=== 6: a privileged role forced into the environment is rejected ===' -ForegroundColor Cyan
# The launcher fixes the role itself, so this proves the guard rather than the assignment.
$r6 = Invoke-Launcher -LauncherArgs @('-ValidateOnly') `
                      -Environment @{ ORQENTRA_PG_IAM_PASSWORD = $SentinelDbPassword; POSTGRES_USER = 'orqentra_dev' }
Check '6a. still reports the restricted role'                ($r6.Output -match 'POSTGRES_USERNAME:\s*orqentra_iam')
Check '6b. never reports the privileged role'                ($r6.Output -notmatch 'POSTGRES_USERNAME:\s*orqentra_dev')

Write-Host ''
Write-Host '=== 9: occupied port is refused without killing the owner ===' -ForegroundColor Cyan
$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$listener.Start()
$busyPort = ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
try {
    $r9 = Invoke-Launcher -LauncherArgs @('-Port', "$busyPort") `
                          -Environment @{ ORQENTRA_PG_IAM_PASSWORD = $SentinelDbPassword }
    Check '9a. occupied port exits non-zero'                 ($r9.ExitCode -ne 0)
    Check '9b. clear "already in use" message'               ($r9.Output -match 'already in use')
    Check '9c. states it never terminates the owner'         ($r9.Output -match 'never terminates the process using the port')
    Check '9d. owning listener still alive (not killed)'     ($listener.Server.IsBound)
    Check '9e. no IAM launch attempted on an occupied port'  ($r9.Output -notmatch 'Starting orqentra-iam on')
}
finally {
    $listener.Stop()
}

Write-Host ''
Write-Host '=== 10-11: credential tool discretion ===' -ForegroundColor Cyan
$status = & powershell -NoProfile -ExecutionPolicy Bypass -File $CredentialTool -Action status 2>&1 | Out-String
Check '10a. status never prints a password'                  ($status -notmatch 'password\s*:\s*\S{8,}')
Check '10b. status reports presence only'                    ($status -match 'present\s*:')
Check '11a. store path is outside the repository'            ($status -notmatch [regex]::Escape($RepoRoot))
Check '11b. store path is under the user profile'            ($status -match [regex]::Escape($env:USERPROFILE))

# The tool must never persist the credential outside this process. Comment lines are excluded:
# the script explains WHY it avoids User/Machine scope, and that explanation is not a violation.
$toolCode = (Get-Content -LiteralPath $CredentialTool | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
Check '11c. never persists to User/Machine environment'      ($toolCode -notmatch "SetEnvironmentVariable\([^)]*'(User|Machine)'")
Check '11d. stores via DPAPI CurrentUser (Export-Clixml)'    ($toolCode -match 'Export-Clixml')

Write-Host ''
Write-Host '=== 12: ingest service principal (Item 12, S5b) ===' -ForegroundColor Cyan
$emptyStore = Join-Path ([IO.Path]::GetTempPath()) "orq-sp-empty-$([guid]::NewGuid().ToString('N'))"
$realStore  = Join-Path ([IO.Path]::GetTempPath()) "orq-sp-real-$([guid]::NewGuid().ToString('N'))"
$env12 = @{ ORQENTRA_PG_IAM_PASSWORD = $SentinelDbPassword }
try {
    $r12 = Invoke-Launcher -LauncherArgs @('-ValidateOnly') -Environment $env12
    Check '12a. verifier-bearing principal accepted'                ($r12.ExitCode -eq 0 -and $r12.Output -match 'service_principal:\s*configured')
    Check '12b. client id reported (not a secret)'                  ($r12.Output -match "SERVICE_PRINCIPAL_CLIENT_ID:\s*$SentinelSpClientId")
    Check '12c. verifier reported by presence only'                 ($r12.Output -match 'SERVICE_PRINCIPAL_SECRET_HASH_present:\s*true')
    Check '12d. verifier value never printed'                       ($r12.Output -notmatch [regex]::Escape($SentinelSpVerifier))
    Check '12e. states no raw client secret is present'             ($r12.Output -match 'raw_client_secret_present:\s*false')

    $r12f = Invoke-Launcher -LauncherArgs @('-ValidateOnly') -Environment ($env12 + @{ IamServiceToken__ClientSecret = $SentinelSpSecret })
    Check '12f. RAW client secret in the IAM environment is refused' ($r12f.ExitCode -ne 0 -and $r12f.Output -match 'must never receive it')
    Check '12g. the raw secret is not echoed by the refusal'        ($r12f.Output -notmatch [regex]::Escape($SentinelSpSecret))

    $r12h = Invoke-Launcher -LauncherArgs @('-ValidateOnly', '-ServicePrincipalStoreDir', $emptyStore) -Environment $env12 -NoSpDefaults
    Check '12h. MISSING verifier fails closed'                      ($r12h.ExitCode -ne 0)
    Check '12i. missing principal names the operator tool'          ($r12h.Output -match 'ingest-service-principal\.ps1')
    Check '12j. missing principal: no IAM launch attempted'         ($r12h.Output -notmatch 'Starting orqentra-iam|validate_only: true')

    $r12k = Invoke-Launcher -LauncherArgs @('-ValidateOnly', '-ServicePrincipalStoreDir', $emptyStore) -NoSpDefaults `
                            -Environment ($env12 + @{ SERVICE_PRINCIPAL_CLIENT_ID = $SentinelSpClientId })
    Check '12k. PARTIAL principal (id without verifier) fails closed' ($r12k.ExitCode -ne 0 -and $r12k.Output -match 'partially configured')

    $r12l = Invoke-Launcher -LauncherArgs @('-ValidateOnly') -Environment ($env12 + @{ SERVICE_PRINCIPAL_SECRET_HASH = $SentinelSpSecret })
    Check '12l. a plaintext value in the verifier slot is refused'  ($r12l.ExitCode -ne 0 -and $r12l.Output -match 'not an Argon2id encoded verifier')
    Check '12m. the refused plaintext is not echoed'                ($r12l.Output -notmatch [regex]::Escape($SentinelSpSecret))

    $r12n = Invoke-Launcher -LauncherArgs @('-ValidateOnly', '-NoServicePrincipal') -Environment $env12
    Check '12n. -NoServicePrincipal with principal present is refused (ambiguous)' ($r12n.ExitCode -ne 0 -and $r12n.Output -match 'ambiguous')
    $r12o = Invoke-Launcher -LauncherArgs @('-ValidateOnly', '-NoServicePrincipal') -Environment $env12 -NoSpDefaults
    Check '12o. -NoServicePrincipal alone is the explicit rollback mode' ($r12o.ExitCode -eq 0 -and $r12o.Output -match 'service_principal:\s*disabled')

    # END TO END through the REAL operator helper, against a TEMP store only.
    & powershell -NoProfile -ExecutionPolicy Bypass -File $SpToolScript -Action create -StoreDir $realStore *> $null
    $iamHalf = Import-Clixml -LiteralPath (Join-Path $realStore '.orqentra-sp-iam.xml')
    $apiHalf = Import-Clixml -LiteralPath (Join-Path $realStore '.orqentra-sp-api.xml')
    $plain = { param($s) $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s); try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) } }
    $realVerifier = & $plain $iamHalf.SecretHash
    $realSecret   = & $plain $apiHalf.ClientSecret
    $r12p = Invoke-Launcher -LauncherArgs @('-ValidateOnly', '-ServicePrincipalStoreDir', $realStore) -Environment $env12 -NoSpDefaults
    Check '12p. the real helper''s IAM half loads end to end'       ($r12p.ExitCode -eq 0 -and $r12p.Output -match 'SERVICE_PRINCIPAL_CLIENT_ID:\s*orqentra-api-connector-dispatch')
    Check '12q. the real verifier is never printed'                 ($r12p.Output -notmatch [regex]::Escape($realVerifier))
    Check '12r. the real raw secret is never printed'               ($r12p.Output -notmatch [regex]::Escape($realSecret))
    $realVerifier = $null; $realSecret = $null

    # A half deleted from the pair is PARTIAL, and IAM must refuse rather than load the half it has.
    Remove-Item -LiteralPath (Join-Path $realStore '.orqentra-sp-api.xml') -Force
    $r12s = Invoke-Launcher -LauncherArgs @('-ValidateOnly', '-ServicePrincipalStoreDir', $realStore) -Environment $env12 -NoSpDefaults
    Check '12s. a store missing its API half is refused as PARTIAL'  ($r12s.ExitCode -ne 0 -and $r12s.Output -match 'PARTIALLY configured')
}
finally {
    Remove-Item -LiteralPath $emptyStore, $realStore -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
if ($script:pass) { Write-Host 'RUN-IAM-LOCAL LAUNCHER TESTS: PASS' -ForegroundColor Green; exit 0 }
else              { Write-Host 'RUN-IAM-LOCAL LAUNCHER TESTS: FAIL' -ForegroundColor Red;   exit 1 }
