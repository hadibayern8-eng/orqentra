<#
.SYNOPSIS
    HERMETIC tests for scripts/ingest-db-credential.ps1 (Item 12, S5b). No database is contacted:
    docker is replaced by scripts/test-support/stub-docker-psql.ps1 and the credential store is a
    temporary directory. The real-PostgreSQL proof is scripts/test-ingest-activation-harness.ps1.

.DESCRIPTION
    Covered:
      1.  provision-role creates EXACTLY LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION
          NOBYPASSRLS NOINHERIT, with statement/error logging suppressed for that session
      2.  the password never appears on any command line, is forwarded to docker by NAME only, and
          is never printed
      3.  the committed S2 grant script is sent byte-for-byte (SHA-256 of what psql received equals
          the committed blob's) and is the ONLY source of GRANT statements
      4.  the wrapper source embeds no grant matrix of its own
      5.  the credential is stored (DPAPI) and loads back
      6.  provision refuses when the role already exists - and issues no CREATE/ALTER/grant at all
      7.  provision refuses when a stale credential file exists
      8.  a non-exact posture after grants is refused (nothing altered)
      9.  rotate-password replaces the password, keeps attributes, and the old password is refused
      10. rotate-password refuses a role with non-exact posture BEFORE changing anything
      11. a corrupt credential file fails closed
      12. load with no credential fails closed
#>
$ErrorActionPreference = 'Continue'
$Tool      = Join-Path $PSScriptRoot 'ingest-db-credential.ps1'
$StubPsql  = Join-Path $PSScriptRoot 'test-support\stub-docker-psql.ps1'
$RepoRoot  = Split-Path -Parent $PSScriptRoot
$GrantFile = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_ingest_grants.sql'
$Fixture   = Join-Path ([IO.Path]::GetTempPath()) "orq-ingest-db-cred-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $Fixture -Force | Out-Null

$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
function Sha([byte[]]$b) { $s = [Security.Cryptography.SHA256]::Create(); try { ([BitConverter]::ToString($s.ComputeHash($b)) -replace '-', '').ToLower() } finally { $s.Dispose() } }

$OwnerSentinel = 'SENTINEL-OWNER-PASSWORD-d41c7e20'

function New-Scenario {
    param([bool]$RoleExists = $false, [string]$Posture = 't|f|f|f|f|f|f|0|0|t|f|0')
    $dir = Join-Path $Fixture ([guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $state = Join-Path $dir 'state.json'
    [pscustomobject]@{ roleExists = $RoleExists; posture = $Posture; passwordSha256 = '' } | ConvertTo-Json | Set-Content $state -Encoding utf8
    return [pscustomobject]@{ Dir = $dir; State = $state; Log = (Join-Path $dir 'psql.log'); Store = (Join-Path $dir 'store') }
}

function Invoke-Tool {
    param($S, [string[]]$ToolArgs)
    $env:ORQ_STUB_PSQL_STATE = $S.State; $env:ORQ_STUB_PSQL_LOG = $S.Log; $env:PGPASSWORD = $OwnerSentinel
    try {
        $raw = & powershell -NoProfile -ExecutionPolicy Bypass -File $Tool @ToolArgs -StoreDir $S.Store -DockerCommand $StubPsql 2>&1 | Out-String
        return [pscustomobject]@{ Out = ($raw -replace '\s+', ' '); Exit = $LASTEXITCODE }
    }
    finally { Remove-Item Env:ORQ_STUB_PSQL_STATE, Env:ORQ_STUB_PSQL_LOG, Env:PGPASSWORD -ErrorAction SilentlyContinue }
}
function Read-Log { param($S) if (Test-Path $S.Log) { @(Get-Content $S.Log | ForEach-Object { $_ | ConvertFrom-Json }) } else { @() } }
function Read-StoredPassword {
    param($S)
    $o = Import-Clixml -LiteralPath (Join-Path $S.Store '.orqentra-pg-ingest.xml')
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($o.Password)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
}

try {
    Write-Host '=== 1-5: provision-role on an absent role ===' -ForegroundColor Cyan
    $s = New-Scenario
    $r = Invoke-Tool $s @('-Action', 'provision-role')
    $log = Read-Log $s
    Check 'provision-role succeeds' ($r.Exit -eq 0) $r.Out
    $create = @($log | Where-Object Kind -eq 'create-role')
    Check '1a. exactly one CREATE ROLE was issued' ($create.Count -eq 1)
    Check '1b. role attributes are EXACTLY the frozen set' ($create.Count -eq 1 -and $create[0].Sql -match 'CREATE ROLE orqentra_ingest LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD') $create[0].Sql
    Check '1c. no INHERIT, BYPASSRLS, SUPERUSER, CREATEDB, CREATEROLE or REPLICATION grant' ($create.Count -eq 1 -and $create[0].Sql -notmatch '(?<!NO)(INHERIT|BYPASSRLS|SUPERUSER|CREATEDB|CREATEROLE|REPLICATION)\b')
    Check '1d. no IN ROLE / ROLE membership clause' ($create.Count -eq 1 -and $create[0].Sql -notmatch 'IN ROLE|\bROLE\s+\w+\s*,|ADMIN')
    Check '1e. statement and error logging suppressed for that session' ($create.Count -eq 1 -and $create[0].Sql -match "log_statement = 'none'" -and $create[0].Sql -match "log_min_error_statement = 'panic'")

    $stored = Read-StoredPassword $s
    $argv = @($log | ForEach-Object { $_.Args } | ForEach-Object { $_ })
    Check '2a. the password is on NO command line of any call' (@($argv | Where-Object { $_ -like "*$stored*" }).Count -eq 0)
    Check '2b. PGPASSWORD reaches docker by NAME only (-e PGPASSWORD)' (@($log | Where-Object { ($_.Args -join ' ') -notmatch '-e PGPASSWORD( |$)' }).Count -eq 0)
    Check '2c. every psql call received PGPASSWORD through its environment' (@($log | Where-Object { -not $_.PgPasswordSet }).Count -eq 0)
    Check '2d. the password was never printed' ($r.Out -notmatch [regex]::Escape($stored))
    Check '2e. the owner password was never printed or passed as an argument' ($r.Out -notmatch $OwnerSentinel -and @($argv | Where-Object { $_ -like "*$OwnerSentinel*" }).Count -eq 0)
    Check '2f. the generated password is 48 characters' ($stored.Length -eq 48)
    # The postgres image TRUSTS loopback (pg_hba 127.0.0.1/::1 trust; scram-sha-256 elsewhere), so a
    # runtime-role proof over 127.0.0.1 would pass with ANY password. Every one must use the network address.
    $roleCalls = @($log | Where-Object User -eq 'orqentra_ingest')
    Check '2g. every runtime-role login goes over the container network address, never loopback' (
        $roleCalls.Count -ge 5 -and @($roleCalls | Where-Object { ($_.Args -join ' ') -notmatch 'hostname -i' -or ($_.Args -join ' ') -match '-h 127\.0\.0\.1' }).Count -eq 0)

    $grant = @($log | Where-Object Kind -eq 'grant-script')
    $committedSha = Sha ([IO.File]::ReadAllBytes($GrantFile))
    Check '3a. the committed S2 grant script was sent exactly once' ($grant.Count -eq 1)
    Check '3b. psql received the committed grant script BYTE-FOR-BYTE' ($grant.Count -eq 1 -and $grant[0].StdinSha256 -eq $committedSha) "got $($grant[0].StdinSha256) expected $committedSha"
    $headBlob = (& git -C $RepoRoot rev-parse 'HEAD:infra/docker/postgres/operator/orqentra_ingest_grants.sql').Trim()
    $fileBlob = (& git -C $RepoRoot hash-object -- $GrantFile).Trim()
    Check '3c. that file is the committed blob (unmodified in the working tree)' ($headBlob -eq $fileBlob)
    $grantsOutsideScript = @($log | Where-Object { $_.Kind -ne 'grant-script' -and $_.Sql -match '\bGRANT\b|\bREVOKE\b' })
    Check '3d. no other call carried a GRANT or REVOKE' ($grantsOutsideScript.Count -eq 0)
    Check '3e. grants ran AFTER the role was created' ([array]::IndexOf(@($log.Kind), 'grant-script') -gt [array]::IndexOf(@($log.Kind), 'create-role'))

    $code = (Get-Content -LiteralPath $Tool | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
    Check '4a. the wrapper source contains no GRANT statement' ($code -notmatch '\bGRANT\s+(SELECT|INSERT|UPDATE|DELETE|USAGE|CONNECT|ALL|TRUNCATE)')
    Check '4b. the wrapper source contains no REVOKE statement' ($code -notmatch '\bREVOKE\s+')
    Check '4c. the wrapper source never ALTERs role attributes' ($code -notmatch 'ALTER ROLE[^\n]*(LOGIN|INHERIT|BYPASSRLS|SUPERUSER|CREATEDB|CREATEROLE|REPLICATION)')
    Check '4d. the wrapper source never DROPs a role' ($code -notmatch 'DROP\s+ROLE')
    Check '4e. the grant script path is a fixed constant, not a parameter' ($code -match "\`$GrantRelPath = 'infra/docker/postgres/operator/orqentra_ingest_grants.sql'" -and $code -notmatch '\[string\]\$Grant')

    Check '5a. posture verified after grants' ($r.Out -match 'posture after grants : exact')
    Check '5b. direct login proven with the stored password' ($r.Out -match 'direct login: session_user = current_user = orqentra_ingest')
    Check '5c. wrong password refused' ($r.Out -match 'wrong password: refused')
    Check '5d. write / other-table / SET ROLE all denied' (($r.Out -match 'denied as expected: write to connectors') -and ($r.Out -match 'denied as expected: read organizations') -and ($r.Out -match 'denied as expected: role escalation'))
    $env:ORQ_STUB_PSQL_STATE = $s.State
    $load = & powershell -NoProfile -ExecutionPolicy Bypass -Command "& '$Tool' -Action load -StoreDir '$($s.Store)'; if (`$env:ORQENTRA_PG_INGEST_PASSWORD) { 'LOADED-LEN=' + `$env:ORQENTRA_PG_INGEST_PASSWORD.Length }" 2>&1 | Out-String
    Remove-Item Env:ORQ_STUB_PSQL_STATE
    Check '5e. load puts the credential in the process environment' ($load -match 'LOADED-LEN=48')
    Check '5f. load never prints it' ($load -notmatch [regex]::Escape($stored))

    Write-Host '=== 6: provision refuses an EXISTING role and changes nothing ===' -ForegroundColor Cyan
    $s6 = New-Scenario -RoleExists $true -Posture 't|f|f|f|f|f|t|0|0|t|f|0'
    $r6 = Invoke-Tool $s6 @('-Action', 'provision-role')
    $log6 = Read-Log $s6
    Check '6a. exits non-zero' ($r6.Exit -ne 0)
    Check '6b. says it never alters an existing role' ($r6.Out -match 'never alters an existing role')
    Check '6c. issued NO CREATE ROLE, ALTER ROLE or grant script' (@($log6 | Where-Object { $_.Kind -in 'create-role', 'alter-password', 'grant-script' }).Count -eq 0)
    Check '6d. stored no credential' (-not (Test-Path (Join-Path $s6.Store '.orqentra-pg-ingest.xml')))

    Write-Host '=== 7: provision refuses a stale credential file ===' -ForegroundColor Cyan
    $s7 = New-Scenario
    New-Item -ItemType Directory -Path $s7.Store -Force | Out-Null
    Copy-Item (Join-Path $s.Store '.orqentra-pg-ingest.xml') (Join-Path $s7.Store '.orqentra-pg-ingest.xml')
    $r7 = Invoke-Tool $s7 @('-Action', 'provision-role')
    Check '7a. refuses; provisioning always uses a fresh password' ($r7.Exit -ne 0 -and $r7.Out -match 'FRESH password')
    Check '7b. issued no CREATE ROLE' (@(Read-Log $s7 | Where-Object Kind -eq 'create-role').Count -eq 0)

    Write-Host '=== 8: a non-exact posture after grants is refused ===' -ForegroundColor Cyan
    $s8 = New-Scenario -Posture 't|f|f|f|f|t|f|0|0|t|f|0'
    $r8 = Invoke-Tool $s8 @('-Action', 'provision-role')
    Check '8a. BYPASSRLS in the catalog stops provisioning' ($r8.Exit -ne 0 -and $r8.Out -match 'does not have the frozen posture')
    Check '8b. no direct-login proof was attempted on a wrong posture' (@(Read-Log $s8 | Where-Object Kind -eq 'login-proof').Count -eq 0)

    Write-Host '=== 9: rotate-password ===' -ForegroundColor Cyan
    $before = Read-StoredPassword $s
    $r9 = Invoke-Tool $s @('-Action', 'rotate-password')
    $after = Read-StoredPassword $s
    $log9 = @(Read-Log $s | Select-Object -Skip $log.Count)
    Check '9a. rotation succeeds' ($r9.Exit -eq 0) $r9.Out
    Check '9b. the stored password changed' ($after -ne $before -and $after.Length -eq 48)
    Check '9c. rotation used ALTER ROLE ... PASSWORD only (no attribute change)' (@($log9 | Where-Object Kind -eq 'alter-password' | Where-Object { $_.Sql -match 'ALTER ROLE orqentra_ingest PASSWORD' -and $_.Sql -notmatch 'LOGIN|INHERIT|BYPASSRLS|SUPERUSER' }).Count -eq 1)
    Check '9d. the previous password is refused after rotation' ($r9.Out -match 'previous password: refused')
    Check '9e. neither password printed' ($r9.Out -notmatch [regex]::Escape($before) -and $r9.Out -notmatch [regex]::Escape($after))
    Check '9f. rotation never re-ran the grant script or CREATE ROLE' (@($log9 | Where-Object { $_.Kind -in 'grant-script', 'create-role' }).Count -eq 0)

    Write-Host '=== 10: rotate-password refuses a non-exact role before changing it ===' -ForegroundColor Cyan
    $s10 = New-Scenario -RoleExists $true -Posture 't|f|f|f|f|f|t|0|0|t|f|0'
    $r10 = Invoke-Tool $s10 @('-Action', 'rotate-password')
    Check '10a. INHERIT role refused' ($r10.Exit -ne 0 -and $r10.Out -match 'frozen posture before rotation')
    Check '10b. no ALTER ROLE was issued' (@(Read-Log $s10 | Where-Object Kind -eq 'alter-password').Count -eq 0)

    Write-Host '=== 11-12: corrupt and missing credential fail closed ===' -ForegroundColor Cyan
    $s11 = New-Scenario
    New-Item -ItemType Directory -Path $s11.Store -Force | Out-Null
    Set-Content -Path (Join-Path $s11.Store '.orqentra-pg-ingest.xml') -Value '<Objs><garbage' -Encoding utf8
    $r11 = Invoke-Tool $s11 @('-Action', 'load')
    Check '11. a corrupt credential file fails closed' ($r11.Exit -ne 0 -and $r11.Out -match 'Could not decrypt')
    $s12 = New-Scenario
    $r12 = Invoke-Tool $s12 @('-Action', 'load')
    Check '12. load with no credential fails closed' ($r12.Exit -ne 0 -and $r12.Out -match 'No orqentra_ingest credential')
}
finally {
    Remove-Item -LiteralPath $Fixture -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host "ingest-db-credential: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
