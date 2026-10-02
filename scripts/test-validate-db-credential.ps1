<#
.SYNOPSIS
    HERMETIC tests for scripts/validate-db-credential.ps1 (E5). No database is contacted: docker is replaced
    by scripts/test-support/stub-docker-psql-validate.ps1 and every credential store is a temporary
    directory - the operator's real $HOME\.orqentra-pg-validate.xml is never read or written. The
    real-PostgreSQL proof is scripts/test-validate-runtime-harness.ps1.
#>
$ErrorActionPreference = 'Continue'
$Tool      = Join-Path $PSScriptRoot 'validate-db-credential.ps1'
$StubPsql  = Join-Path $PSScriptRoot 'test-support\stub-docker-psql-validate.ps1'
$RepoRoot  = Split-Path -Parent $PSScriptRoot
$GrantRel  = 'infra/docker/postgres/operator/orqentra_validate_grants.sql'
$GrantFile = Join-Path $RepoRoot ($GrantRel -replace '/', '\')
$Fixture   = Join-Path ([IO.Path]::GetTempPath()) "orq-validate-db-cred-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $Fixture -Force | Out-Null
$RealStore = Join-Path $env:USERPROFILE '.orqentra-pg-validate.xml'
$RealStoreBefore = if (Test-Path -LiteralPath $RealStore) { (Get-FileHash -LiteralPath $RealStore).Hash } else { 'absent' }

$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
function Sha([byte[]]$b) { $s = [Security.Cryptography.SHA256]::Create(); try { ([BitConverter]::ToString($s.ComputeHash($b)) -replace '-', '').ToLower() } finally { $s.Dispose() } }

$Exact = 't|f|f|f|f|f|f|0|0|t|t|f|f|id,organization_id,source_system|0|t|f|connector_id,event_type_definitions,fence_generation,organization_id|0|0|0|t|t'
$OwnerSentinel = 'SENTINEL-OWNER-PASSWORD-5e2a90c1'

function New-Scenario {
    param([bool]$RoleExists = $false, [string]$Posture = $Exact, [bool]$FailCreate = $false, [bool]$FailAlter = $false)
    $dir = Join-Path $Fixture ([guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $state = Join-Path $dir 'state.json'
    [pscustomobject]@{ roleExists = $RoleExists; posture = $Posture; passwordSha256 = ''; failCreate = $FailCreate; failAlter = $FailAlter } |
        ConvertTo-Json | Set-Content $state -Encoding utf8
    return [pscustomobject]@{ Dir = $dir; State = $state; Log = (Join-Path $dir 'psql.log'); Store = (Join-Path $dir 'store') }
}
function Set-StubState { param($S, [hashtable]$Values) $o = Get-Content $S.State -Raw | ConvertFrom-Json; foreach ($k in $Values.Keys) { $o | Add-Member -NotePropertyName $k -NotePropertyValue $Values[$k] -Force }; $o | ConvertTo-Json | Set-Content $S.State -Encoding utf8 }

function Invoke-Tool {
    param($S, [string[]]$ToolArgs, [string]$ToolPath = $Tool)
    $env:ORQ_STUB_PSQL_STATE = $S.State; $env:ORQ_STUB_PSQL_LOG = $S.Log; $env:PGPASSWORD = $OwnerSentinel
    try {
        $raw = & powershell -NoProfile -ExecutionPolicy Bypass -File $ToolPath @ToolArgs -StoreDir $S.Store -DockerCommand $StubPsql 2>&1 | Out-String
        return [pscustomobject]@{ Out = ($raw -replace '\s+', ' '); Exit = $LASTEXITCODE }
    }
    finally { Remove-Item Env:ORQ_STUB_PSQL_STATE, Env:ORQ_STUB_PSQL_LOG, Env:PGPASSWORD -ErrorAction SilentlyContinue }
}
function Read-Log { param($S) if (Test-Path $S.Log) { @(Get-Content $S.Log | ForEach-Object { $_ | ConvertFrom-Json }) } else { @() } }
function Read-Stored {
    param([string]$Path)
    $o = Import-Clixml -LiteralPath $Path
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($o.Password)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
}
function StorePath { param($S) Join-Path $S.Store '.orqentra-pg-validate.xml' }

try {
    Write-Host '=== 1-5: provision-role on an absent role ===' -ForegroundColor Cyan
    $s = New-Scenario
    $r = Invoke-Tool $s @('-Action', 'provision-role')
    $log = Read-Log $s
    Check 'provision-role succeeds' ($r.Exit -eq 0) $r.Out
    $create = @($log | Where-Object Kind -eq 'create-role')
    Check '1a. exactly one CREATE ROLE was issued' ($create.Count -eq 1)
    Check '1b. role attributes are EXACTLY the required set, for the literal orqentra_validate' ($create.Count -eq 1 -and $create[0].Sql -match 'CREATE ROLE orqentra_validate LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD') $create[0].Sql
    Check '1c. no INHERIT/BYPASSRLS/SUPERUSER/CREATEDB/CREATEROLE/REPLICATION grant' ($create.Count -eq 1 -and $create[0].Sql -notmatch '(?<!NO)(INHERIT|BYPASSRLS|SUPERUSER|CREATEDB|CREATEROLE|REPLICATION)\b')
    Check '1d. no IN ROLE / membership / ADMIN clause' ($create.Count -eq 1 -and $create[0].Sql -notmatch 'IN ROLE|\bROLE\s+\w+\s*,|ADMIN')
    Check '1e. statement and error logging suppressed for that session' ($create.Count -eq 1 -and $create[0].Sql -match "log_statement = 'none'" -and $create[0].Sql -match "log_min_error_statement = 'panic'")

    $stored = Read-Stored (StorePath $s)
    $argv = @($log | ForEach-Object { $_.Args } | ForEach-Object { $_ })
    Check '2a. the password is on NO command line of any call' (@($argv | Where-Object { $_ -like "*$stored*" }).Count -eq 0)
    Check '2b. PGPASSWORD reaches docker by NAME only (-e PGPASSWORD)' (@($log | Where-Object { ($_.Args -join ' ') -notmatch '-e PGPASSWORD( |$)' }).Count -eq 0)
    Check '2c. every psql call received PGPASSWORD through its environment' (@($log | Where-Object { -not $_.PgPasswordSet }).Count -eq 0)
    Check '2d. the password was never printed' ($r.Out -notmatch [regex]::Escape($stored))
    Check '2e. the owner password was never printed or passed as an argument' ($r.Out -notmatch $OwnerSentinel -and @($argv | Where-Object { $_ -like "*$OwnerSentinel*" }).Count -eq 0)
    Check '2f. the generated password is 48 characters from the runtime-role alphabet' ($stored.Length -eq 48 -and $stored -match '^[a-km-zA-HJ-NP-Z2-9\-_.~]{48}$')
    $roleCalls = @($log | Where-Object User -eq 'orqentra_validate')
    Check '2g. every runtime-role login goes over the container network address (scram), never trusted loopback' (
        $roleCalls.Count -ge 7 -and @($roleCalls | Where-Object { -not $_.OverNetwork -or ($_.Args -join ' ') -match '-h 127\.0\.0\.1' }).Count -eq 0)

    $grant = @($log | Where-Object Kind -eq 'grant-script')
    $committedSha = Sha ([IO.File]::ReadAllBytes($GrantFile))
    Check '3a. the committed F5 grant script was sent exactly once' ($grant.Count -eq 1)
    Check '3b. psql received the committed grant script BYTE-FOR-BYTE' ($grant.Count -eq 1 -and $grant[0].StdinSha256 -eq $committedSha)
    Check '3c. no other call carried a GRANT or REVOKE' (@($log | Where-Object { $_.Kind -ne 'grant-script' -and $_.Sql -match '\bGRANT\b|\bREVOKE\b' }).Count -eq 0)
    Check '3d. grants ran AFTER the role was created' ([array]::IndexOf(@($log.Kind), 'grant-script') -gt [array]::IndexOf(@($log.Kind), 'create-role'))

    $code = (Get-Content -LiteralPath $Tool | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
    Check '4a. the tool source contains no GRANT statement (no grant matrix of its own)' ($code -notmatch '\bGRANT\s+(SELECT|INSERT|UPDATE|DELETE|USAGE|CONNECT|ALL|TRUNCATE|CREATE)')
    Check '4b. the tool source contains no REVOKE statement' ($code -notmatch '\bREVOKE\s+')
    Check '4c. the tool source never ALTERs role attributes' ($code -notmatch 'ALTER ROLE[^\n]*(LOGIN|INHERIT|BYPASSRLS|SUPERUSER|CREATEDB|CREATEROLE|REPLICATION)')
    Check '4d. the tool source never DROPs a role' ($code -notmatch 'DROP\s+ROLE')
    Check '4e. the role is a fixed literal, not a parameter' ($code -match "\`$Role\s+= 'orqentra_validate'" -and $code -notmatch '\[string\]\$Role')
    Check '4f. the grant script path is a fixed constant, not a parameter' ($code -match "\`$GrantRelPath = 'infra/docker/postgres/operator/orqentra_validate_grants.sql'" -and $code -notmatch '\[string\]\$Grant')
    Check '4g. passwords come from the CSPRNG (RandomNumberGenerator), 48 bytes' ($code -match 'RandomNumberGenerator\]::Create\(\)' -and $code -match '\[byte\[\]\]::new\(48\)' -and $code -notmatch 'Get-Random')
    Check '4h. no credential literal is embedded (no PASSWORD ''literal'')' ($code -notmatch "PASSWORD '[^`$']")

    Check '5a. posture verified after grants (full F5 contract)' ($r.Out -match 'posture after grants : exact F5')
    Check '5b. direct login proven over scram with the stored password; zero connectors AND zero history rows without context' ($r.Out -match 'direct login \(scram, container network address\): session_user = current_user = orqentra_validate; 0 connectors and 0 declaration history rows')
    Check '5c. wrong password refused' ($r.Out -match 'wrong password: refused')
    foreach ($d in 'forbidden column credential_ref', 'current declaration column', 'current fence generation', 'SELECT \* on connectors',
                   'SELECT \* on declaration history', 'declaration history hash', 'write to connectors', 'write to declaration history',
                   'read organizations', 'role escalation') {
        Check "5d. denied: $d" ($r.Out -match "denied as expected: $d")
    }
    $env:ORQ_STUB_PSQL_STATE = $s.State
    $load = & powershell -NoProfile -ExecutionPolicy Bypass -Command "& '$Tool' -Action load -StoreDir '$($s.Store)'; if (`$env:ORQENTRA_PG_VALIDATE_PASSWORD) { 'LOADED-LEN=' + `$env:ORQENTRA_PG_VALIDATE_PASSWORD.Length }" 2>&1 | Out-String
    Remove-Item Env:ORQ_STUB_PSQL_STATE
    Check '5e. load puts the credential into the process environment' ($load -match 'LOADED-LEN=48')
    Check '5f. load never prints it' ($load -notmatch [regex]::Escape($stored))

    Write-Host '=== 6: provision refuses an EXISTING role and changes nothing ===' -ForegroundColor Cyan
    $s6 = New-Scenario -RoleExists $true -Posture $Exact
    $r6 = Invoke-Tool $s6 @('-Action', 'provision-role')
    Check '6a. refused: never alters an existing role (even a compliant one)' ($r6.Exit -ne 0 -and $r6.Out -match 'never alters an existing role')
    Check '6b. issued NO CREATE ROLE, ALTER ROLE or grant script' (@(Read-Log $s6 | Where-Object { $_.Kind -in 'create-role', 'alter-password', 'grant-script' }).Count -eq 0)
    Check '6c. stored no credential' (-not (Test-Path (StorePath $s6)))

    Write-Host '=== 7-8: provision never overwrites a stored or pending credential ===' -ForegroundColor Cyan
    $s7 = New-Scenario
    New-Item -ItemType Directory -Path $s7.Store -Force | Out-Null
    Copy-Item (StorePath $s) (StorePath $s7)
    $hash7 = (Get-FileHash (StorePath $s7)).Hash
    $r7 = Invoke-Tool $s7 @('-Action', 'provision-role')
    Check '7a. refused: a stored credential exists' ($r7.Exit -ne 0 -and $r7.Out -match 'never overwrites a stored credential')
    Check '7b. the stored file is byte-identical' ((Get-FileHash (StorePath $s7)).Hash -eq $hash7)
    Check '7c. issued no CREATE ROLE' (@(Read-Log $s7 | Where-Object Kind -eq 'create-role').Count -eq 0)
    $s8 = New-Scenario
    New-Item -ItemType Directory -Path $s8.Store -Force | Out-Null
    Copy-Item (StorePath $s) ((StorePath $s8) + '.pending')
    $r8 = Invoke-Tool $s8 @('-Action', 'provision-role')
    Check '8. refused: a pending rotation artifact exists' ($r8.Exit -ne 0 -and $r8.Out -match 'pending rotation artifact' -and @(Read-Log $s8 | Where-Object Kind -eq 'create-role').Count -eq 0)

    Write-Host '=== 9: CREATE ROLE failure removes the stored credential and withholds output ===' -ForegroundColor Cyan
    $s9 = New-Scenario -FailCreate $true
    $r9 = Invoke-Tool $s9 @('-Action', 'provision-role')
    Check '9a. provision fails' ($r9.Exit -ne 0 -and $r9.Out -match 'CREATE ROLE failed')
    Check '9b. the credential written beforehand was REMOVED (no credential the database lacks)' (-not (Test-Path (StorePath $s9)) -and $r9.Out -match 'stored credential was removed')
    Check '9c. psql output (which can echo the statement) is withheld' ($r9.Out -notmatch '<echoed>')
    Check '9d. no grant script ran' (@(Read-Log $s9 | Where-Object Kind -eq 'grant-script').Count -eq 0)

    Write-Host '=== 10: a non-exact posture after grants is refused ===' -ForegroundColor Cyan
    # Positional: login|super|createdb|createrole|replication|bypassrls|inherit|memberships|owned|connect|usage|create|
    # table-privilege|readable-columns|column-writes|history-present|history-table-privilege|history-readable-columns|
    # history-column-writes|other-relations|sequences|rls-forced|history-rls-forced
    function Posture { param([hashtable]$At) $f = $Exact -split '\|'; foreach ($k in $At.Keys) { $f[$k] = $At[$k] }; $f -join '|' }
    $cases = [ordered]@{
        'BYPASSRLS'                                = Posture @{ 5 = 't' }
        'SUPERUSER'                                = Posture @{ 1 = 't' }
        'a role membership'                        = Posture @{ 7 = '1' }
        'unexpected ownership'                     = Posture @{ 8 = '1' }
        'a forbidden column readable'              = Posture @{ 13 = 'credential_ref,id,organization_id,source_system' }
        'the OLD E1 current-declaration grant'     = Posture @{ 13 = 'event_type_definitions,id,organization_id,source_system' }
        'the current fence generation readable'    = Posture @{ 13 = 'event_type_fence_generation,id,organization_id,source_system' }
        'a missing approved column'                = Posture @{ 13 = 'id,organization_id' }
        'table-level SELECT'                       = Posture @{ 12 = 't' }
        'a column write'                           = Posture @{ 14 = '1' }
        'V041: no declaration history'             = Posture @{ 15 = 'f'; 17 = ''; 22 = 'f' }
        'table-level SELECT on the history'        = Posture @{ 16 = 't' }
        'the history hash readable'                = Posture @{ 17 = 'connector_id,declaration_sha256,event_type_definitions,fence_generation,organization_id' }
        'a missing history column'                 = Posture @{ 17 = 'connector_id,fence_generation,organization_id' }
        'a history column write'                   = Posture @{ 18 = '1' }
        'another relation readable'                = Posture @{ 19 = '1' }
        'CREATE on public'                         = Posture @{ 11 = 't' }
        'connectors RLS not forced'                = Posture @{ 21 = 'f' }
        'history RLS not forced'                   = Posture @{ 22 = 'f' }
        'the whole E1-era posture (old grant, no V042)' = $Exact.Replace('id,organization_id,source_system|0|t|f|connector_id,event_type_definitions,fence_generation,organization_id|0|0|0|t|t', 'event_type_definitions,id,organization_id,source_system|0|f|f||0|0|0|t|f')
    }
    foreach ($c in $cases.GetEnumerator()) {
        $sx = New-Scenario -Posture $c.Value
        $rx = Invoke-Tool $sx @('-Action', 'provision-role')
        Check "10. $($c.Key) after grants stops provisioning; no login proof attempted" ($rx.Exit -ne 0 -and $rx.Out -match 'does not have the F5 posture' -and @(Read-Log $sx | Where-Object Kind -eq 'login-proof').Count -eq 0)
    }

    Write-Host '=== 11: rotate-password ===' -ForegroundColor Cyan
    $before = Read-Stored (StorePath $s)
    $r11 = Invoke-Tool $s @('-Action', 'rotate-password')
    $after = Read-Stored (StorePath $s)
    $log11 = @(Read-Log $s | Select-Object -Skip $log.Count)
    Check '11a. rotation succeeds' ($r11.Exit -eq 0) $r11.Out
    Check '11b. the stored password changed' ($after -ne $before -and $after.Length -eq 48)
    Check '11c. ALTER ROLE ... PASSWORD only (no attribute change)' (@($log11 | Where-Object Kind -eq 'alter-password' | Where-Object { $_.Sql -match 'ALTER ROLE orqentra_validate PASSWORD' -and $_.Sql -notmatch 'LOGIN|INHERIT|BYPASSRLS|SUPERUSER' }).Count -eq 1)
    Check '11d. the PREVIOUS password is refused after rotation' ($r11.Out -match 'previous password: refused')
    Check '11e. neither password printed' ($r11.Out -notmatch [regex]::Escape($before) -and $r11.Out -notmatch [regex]::Escape($after))
    Check '11f. rotation never re-ran the grant script or CREATE ROLE' (@($log11 | Where-Object { $_.Kind -in 'grant-script', 'create-role' }).Count -eq 0)
    Check '11g. no pending artifact is left behind' (-not (Test-Path ((StorePath $s) + '.pending')))
    Check '11h. posture checked before AND after' ($r11.Out -match 'posture before rotation : exact F5' -and $r11.Out -match 'posture after rotation : exact F5')

    Write-Host '=== 12: rotate refuses a non-exact role BEFORE changing it; a failed ALTER changes nothing ===' -ForegroundColor Cyan
    $s12 = New-Scenario -RoleExists $true -Posture $cases['a role membership']
    $r12 = Invoke-Tool $s12 @('-Action', 'rotate-password')
    Check '12a. a membership role is refused before rotation' ($r12.Exit -ne 0 -and $r12.Out -match 'F5 posture before rotation')
    Check '12b. no ALTER ROLE was issued' (@(Read-Log $s12 | Where-Object Kind -eq 'alter-password').Count -eq 0)
    $s12b = New-Scenario
    $null = Invoke-Tool $s12b @('-Action', 'provision-role')
    $kept = (Get-FileHash (StorePath $s12b)).Hash
    Set-StubState $s12b @{ failAlter = $true }
    $r12b = Invoke-Tool $s12b @('-Action', 'rotate-password')
    Check '12c. a failed ALTER reports failure' ($r12b.Exit -ne 0 -and $r12b.Out -match 'stored credential and the database were not changed')
    Check '12d. the stored credential is byte-identical and the pending file is gone' ((Get-FileHash (StorePath $s12b)).Hash -eq $kept -and -not (Test-Path ((StorePath $s12b) + '.pending')))
    $s12e = New-Scenario
    $null = Invoke-Tool $s12e @('-Action', 'provision-role')
    Set-StubState $s12e @{ keepOld = $true }
    $r12e = Invoke-Tool $s12e @('-Action', 'rotate-password')
    Check '12e. a rotation that leaves the PREVIOUS password working is reported as a failure' ($r12e.Exit -ne 0 -and $r12e.Out -match 'PREVIOUS orqentra_validate password still authenticates') $r12e.Out

    Write-Host '=== 13: status states (no secret ever shown) ===' -ForegroundColor Cyan
    $s13 = New-Scenario
    $r13 = Invoke-Tool $s13 @('-Action', 'status')
    Check '13a. absent store reported' ($r13.Exit -eq 0 -and $r13.Out -match 'stored : absent')
    $r13b = Invoke-Tool $s13 @('-Action', 'status', '-IncludeDatabase')
    Check '13b. nothing provisioned' ($r13b.Out -match 'state : absent \(nothing provisioned\)')
    $r13c = Invoke-Tool $s @('-Action', 'status', '-IncludeDatabase')
    Check '13c. consistent: role exact, stored password authenticates' ($r13c.Out -match 'state : consistent' -and $r13c.Out -notmatch [regex]::Escape($after))
    Set-StubState $s @{ passwordSha256 = 'deadbeef' }
    $r13d = Invoke-Tool $s @('-Action', 'status', '-IncludeDatabase')
    Check '13d. MISMATCH detected when the stored password does not authenticate' ($r13d.Out -match 'MISMATCH - the stored password does not authenticate')
    $s13e = New-Scenario -RoleExists $true
    $r13e = Invoke-Tool $s13e @('-Action', 'status', '-IncludeDatabase')
    Check '13e. MISMATCH detected when the role exists without a stored credential' ($r13e.Out -match 'MISMATCH - the role exists but no credential is stored')
    $s13f = New-Scenario
    New-Item -ItemType Directory -Path $s13f.Store -Force | Out-Null
    Copy-Item (StorePath $s) (StorePath $s13f)
    $r13f = Invoke-Tool $s13f @('-Action', 'status', '-IncludeDatabase')
    Check '13f. MISMATCH detected when a credential is stored but the role does not exist' ($r13f.Out -match 'MISMATCH - a stored credential exists but the role does not')
    $s13g = New-Scenario -RoleExists $true -Posture $cases['BYPASSRLS']
    New-Item -ItemType Directory -Path $s13g.Store -Force | Out-Null
    Copy-Item (StorePath $s) (StorePath $s13g)
    Check '13g. POSTURE DRIFT detected' ((Invoke-Tool $s13g @('-Action', 'status', '-IncludeDatabase')).Out -match 'POSTURE DRIFT')
    New-Item -ItemType Directory -Path $s13.Store -Force | Out-Null
    Copy-Item (StorePath $s) ((StorePath $s13) + '.pending')
    Check '13h. a pending rotation artifact is reported' ((Invoke-Tool $s13 @('-Action', 'status')).Out -match 'pending rotation : PRESENT')
    $s13i = New-Scenario
    $r13i = Invoke-Tool $s13i @('-Action', 'status')
    Check '13i. plain status makes no database call at all' ($r13i.Exit -eq 0 -and @(Read-Log $s13i).Count -eq 0)

    Write-Host '=== 14: corrupt / missing / wrong-role credential fail closed ===' -ForegroundColor Cyan
    $s14 = New-Scenario
    New-Item -ItemType Directory -Path $s14.Store -Force | Out-Null
    Set-Content -Path (StorePath $s14) -Value '<Objs><garbage' -Encoding utf8
    Check '14a. a corrupt credential file fails closed' ((Invoke-Tool $s14 @('-Action', 'load')).Out -match 'Could not decrypt')
    Check '14b. load with no credential fails closed' ((Invoke-Tool (New-Scenario) @('-Action', 'load')).Out -match 'No orqentra_validate credential')
    $s14c = New-Scenario
    New-Item -ItemType Directory -Path $s14c.Store -Force | Out-Null
    [pscustomobject]@{ Role = 'orqentra_ingest'; Password = (ConvertTo-SecureString 'x' -AsPlainText -Force) } | Export-Clixml -LiteralPath (StorePath $s14c)
    Check '14c. a credential written for ANOTHER role is refused' ((Invoke-Tool $s14c @('-Action', 'load')).Out -match 'Could not decrypt')

    Write-Host '=== 15: the grant script must be the committed blob (scratch repository) ===' -ForegroundColor Cyan
    $scratch = Join-Path $Fixture 'scratch-repo'
    New-Item -ItemType Directory -Path (Join-Path $scratch 'scripts\lib'), (Join-Path $scratch 'infra\docker\postgres\operator') -Force | Out-Null
    Copy-Item $Tool (Join-Path $scratch 'scripts\validate-db-credential.ps1')
    Copy-Item (Join-Path $PSScriptRoot 'lib\*.ps1') (Join-Path $scratch 'scripts\lib')
    Copy-Item $GrantFile (Join-Path $scratch ($GrantRel -replace '/', '\'))
    $scratchTool = Join-Path $scratch 'scripts\validate-db-credential.ps1'
    $s15 = New-Scenario
    $r15a = Invoke-Tool $s15 @('-Action', 'provision-role') -ToolPath $scratchTool
    Check '15a. an UNCOMMITTED grant script is refused before any database call' ($r15a.Exit -ne 0 -and $r15a.Out -match 'differs from the committed version' -and @(Read-Log $s15).Count -eq 0)
    & git -C $scratch init -q 2>&1 | Out-Null
    & git -C $scratch -c user.email=t@t -c user.name=t add -A 2>&1 | Out-Null
    & git -C $scratch -c user.email=t@t -c user.name=t commit -q -m fixture 2>&1 | Out-Null
    Add-Content -Path (Join-Path $scratch ($GrantRel -replace '/', '\')) -Value 'GRANT SELECT ON public.users TO orqentra_validate;'
    $r15b = Invoke-Tool $s15 @('-Action', 'provision-role') -ToolPath $scratchTool
    Check '15b. a MODIFIED grant script is refused before any database call' ($r15b.Exit -ne 0 -and $r15b.Out -match 'differs from the committed version' -and @(Read-Log $s15).Count -eq 0)
    $r15c = Invoke-Tool $s15 @('-Action', 'rotate-password') -ToolPath $scratchTool
    Check '15c. rotation also refuses a modified grant authority' ($r15c.Exit -ne 0 -and $r15c.Out -match 'differs from the committed version')

    Write-Host '=== 16: the real-development default target and the operator store are untouched ===' -ForegroundColor Cyan
    $s16 = New-Scenario
    $r16 = Invoke-Tool $s16 @('-Action', 'provision-role', '-Database', 'orqentra_scratch')
    Check '16a. a non-orqentra database needs -AllowNonDevDatabase' ($r16.Exit -ne 0 -and $r16.Out -match 'refuses to start against database')
    $realAfter = if (Test-Path -LiteralPath $RealStore) { (Get-FileHash -LiteralPath $RealStore).Hash } else { 'absent' }
    Check "16b. the operator's real `$HOME\.orqentra-pg-validate.xml was not created or changed ($realAfter)" ($realAfter -eq $RealStoreBefore)
}
finally {
    Remove-Item -LiteralPath $Fixture -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host "validate-db-credential: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
