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
    param([string[]]$LauncherArgs, [hashtable]$Environment = @{})

    $assignments = ($Environment.GetEnumerator() | ForEach-Object {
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
if ($script:pass) { Write-Host 'RUN-IAM-LOCAL LAUNCHER TESTS: PASS' -ForegroundColor Green; exit 0 }
else              { Write-Host 'RUN-IAM-LOCAL LAUNCHER TESTS: FAIL' -ForegroundColor Red;   exit 1 }
