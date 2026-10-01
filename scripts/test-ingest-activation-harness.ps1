<#
.SYNOPSIS
    Item 12, S5b - REAL-PostgreSQL proof of the orqentra_ingest role wrapper
    (scripts/ingest-db-credential.ps1), in a DISPOSABLE cluster. Real development is only READ.

.DESCRIPTION
    Builds a throwaway PostgreSQL 16 cluster (own container, own network, own label, port 55434),
    migrates it V001 -> V041 with Flyway, and then drives the REAL operator wrapper against it - no
    stub, no SET ROLE, no privileged session standing in for the runtime role:

      A. a pre-existing NON-COMPLIANT orqentra_ingest (INHERIT) is REFUSED and left exactly as found
      B. provision-role creates the exact role, applies the committed S2 grant script UNMODIFIED,
         verifies posture and proves the direct login
      C. the catalog confirms the frozen posture and the S2 matrix (connectors / SELECT only)
      D. S5a's OWN startup path (prepareIngestRuntime: zod config + real posture check) ACCEPTS a
         direct login of the role the wrapper created
      E. a second provision-role is REFUSED and changes nothing
      F. verify-role passes
      G. rotate-password: the new password works, the old one is refused, attributes unchanged,
         and S5a's startup path accepts the rotated credential
      H. no password reached the server log

    Every credential store is a TEMP directory. The disposable owner password is generated per run.

    REAL DEVELOPMENT is only READ, and phase-aware since the S5 cutover (Item 12, S6), via
    scripts/lib/ingest-dev-role-state.ps1: it must hold either no orqentra_ingest* role or exactly the
    literal role that the committed verify-role helper accepts, and a full role snapshot must be
    IDENTICAL before and after the run.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib\local-postgres-credential.ps1')
. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')
. (Join-Path $PSScriptRoot 'lib\ingest-dev-role-state.ps1')

$Container ='orqentra-ingest-activation-disposable'
$Network   = 'orqentra-ingest-activation-net'
$Label     = 'orqentra.harness=ingest-activation'
$HostPort  = 55434
$Owner     = 'orqentra_dev'
$Db        = 'orqentra_ingest_activation_test'
$Role      = 'orqentra_ingest'
$DevPg     = 'orqentra-postgres'
$Tool      = Join-Path $PSScriptRoot 'ingest-db-credential.ps1'
$IngestDir = Join-Path $RepoRoot 'services\orqentra-ingest'
$InitDir   = Join-Path $RepoRoot 'infra\docker\postgres\init'
$Work      = Join-Path ([IO.Path]::GetTempPath()) "orq-ingest-activation-$([guid]::NewGuid().ToString('N'))"

if ($Container -eq $DevPg -or $HostPort -eq 5433 -or $Db -notmatch '_test$') { throw 'Refusing to run: the target is not unmistakably disposable.' }

$script:Failures = 0; $script:Checks = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else { Write-Host "  FAIL  $Name" -ForegroundColor Red; if ($Detail) { Write-Host "        $Detail" -ForegroundColor DarkGray }; $script:Failures++ }
}

$OwnerPw = 'owner-' + [guid]::NewGuid().ToString('N')

function DisposableSql {
    param([string]$Statement)
    $env:PGPASSWORD = $OwnerPw
    try {
        $a = @('exec', '-e', 'PGPASSWORD', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-At', '-c', $Statement)
        return (& docker @a 2>&1 | Out-String).Trim()
    } finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }
}
<#
    A DIRECT login as the runtime role, independent of the tool under test - over the container's OWN
    network address, never loopback: the postgres image TRUSTS 127.0.0.1, so a loopback login would
    succeed with any password and prove nothing. Non-loopback addresses require scram-sha-256.
#>
function RoleLogin {
    param([string]$Password, [string]$Statement = 'SELECT session_user')
    $a = @('exec', '-i', '-e', 'PGPASSWORD', $Container, 'sh', '-c', 'exec psql -h "$(hostname -i | cut -d '' '' -f 1)" "$@"', 'psql',
           '-U', $Role, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-X', '-q', '-At', '-f', '-')
    $r = Invoke-NativeWithStdin -FilePath 'docker' -ArgumentList $a -Environment @{ PGPASSWORD = $Password } `
            -StdinBytes ([Text.Encoding]::UTF8.GetBytes("$Statement;`n"))
    return [pscustomobject]@{ Out = $r.StdOut.Trim(); Exit = $r.ExitCode }
}
function DevReadOnly {
    param([string]$Statement)
    $env:PGPASSWORD = $script:DevOwnerPw
    try {
        $a = @('exec', '-e', 'PGPASSWORD', $DevPg, 'psql', '-U', $Owner, '-d', 'postgres', '-v', 'ON_ERROR_STOP=1', '-At', '-c', "BEGIN READ ONLY; $Statement; COMMIT;")
        $lines = @(((& docker @a 2>&1 | Out-String) -split "`r?`n") | Where-Object { $_.Trim() -ne '' -and $_ -notin 'BEGIN', 'COMMIT' })
        return ($lines -join "`n").Trim()
    } finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }
}
# The wrapper, exactly as an operator runs it - pointed at the disposable cluster.
function Invoke-Wrapper {
    param([string]$Action, [string]$Store)
    $env:PGPASSWORD = $OwnerPw
    try {
        $raw = & powershell -NoProfile -ExecutionPolicy Bypass -File $Tool -Action $Action -StoreDir $Store `
                   -PostgresContainer $Container -OwnerUser $Owner -Database $Db -AllowNonDevDatabase 2>&1 | Out-String
        return [pscustomobject]@{ Out = $raw; Exit = $LASTEXITCODE }
    } finally { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }
}
function Read-Stored {
    param([string]$Store)
    $o = Import-Clixml -LiteralPath (Join-Path $Store '.orqentra-pg-ingest.xml')
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($o.Password)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
}
<#
    S5a's OWN production startup path: the zod loader plus the real PostgreSQL posture check, as a
    direct login. The password travels in the child's environment; the probe prints a fixed marker
    or the requirement-only IngestStartupError message - never a value.
#>
function Test-S5aStartupAccepts {
    param([string]$Password)
    $bootstrap = (Join-Path $IngestDir 'src\bootstrap.ts') -replace '\\', '/'
    $js = @"
const { generateKeyPairSync } = require('node:crypto');
const { prepareIngestRuntime } = require('$bootstrap');
const env = { ...process.env };
env.JWT_PUBLIC_KEY = generateKeyPairSync('rsa', { modulusLength: 2048 }).publicKey.export({ type: 'spki', format: 'pem' });
env.JWT_ISSUER = 'orqentra-activation-harness';
prepareIngestRuntime(env).then(
  async (rt) => { await rt.pool.end(); console.log('S5A_STARTUP_ACCEPTED'); },
  (e) => { console.log('S5A_STARTUP_REFUSED ' + (e && e.name === 'IngestStartupError' ? e.message : 'unexpected')); process.exit(1); });
"@
    $vars = @{ POSTGRES_HOST = '127.0.0.1'; POSTGRES_PORT = "$HostPort"; POSTGRES_DB = $Db; POSTGRES_USER = $Role; POSTGRES_PASSWORD = $Password }
    foreach ($k in $vars.Keys) { [Environment]::SetEnvironmentVariable($k, $vars[$k], 'Process') }
    # A file, not `-e`: a multi-line argument does not survive npx's .cmd shim on Windows.
    $probe = Join-Path $Work 'startup-probe.js'
    [IO.File]::WriteAllText($probe, $js)
    Push-Location $IngestDir
    try { $out = (& node -r ts-node/register/transpile-only $probe 2>&1 | Out-String) }
    finally { Pop-Location; foreach ($k in $vars.Keys) { [Environment]::SetEnvironmentVariable($k, $null, 'Process') } }
    return $out
}
function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    & docker network rm $Network 2>&1 | Out-Null
}

$PostureSql = "SELECT rolcanlogin::text||rolsuper::text||rolcreatedb::text||rolcreaterole::text||rolreplication::text||rolbypassrls::text||rolinherit::text FROM pg_roles WHERE rolname='$Role'"
$Exact = 'truefalsefalsefalsefalsefalsefalse'

$DevStateBefore = $null
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is READ, never written) ===' -ForegroundColor Cyan
    $script:DevOwnerPw = Get-LocalPostgresOwnerPassword
    # Phase-aware: no orqentra_ingest* role (pre-activation) or exactly the literal role the committed
    # verify-role helper accepts (post-activation). Anything else refuses the run.
    $DevStateBefore = Read-IngestDevRoleState -OwnerPassword $script:DevOwnerPw
    Check 'real-development role state is readable before the run' $DevStateBefore.Readable
    $pre = Test-IngestDevRolePreflight -State $DevStateBefore -ScriptsDir $PSScriptRoot -OwnerPassword $script:DevOwnerPw
    Check "real-development role state is safe for its phase before the run: $($pre.Phase)" ($pre.Refusals.Count -eq 0) ($pre.Refusals -join '; ')
    if ($pre.RolePresent) { Check "the committed verify-role helper actually ran and proved the $Role SCRAM login (pre-flight)" $pre.HelperRan }
    $devSysId = DevReadOnly 'SELECT system_identifier FROM pg_control_system()'
    Check 'real development cluster identity captured' ($devSysId -match '^\d+$')
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to create the disposable cluster.' }
    Remove-Disposable
    New-Item -ItemType Directory -Path $Work -Force | Out-Null

    Write-Host ''
    Write-Host '=== 1. Disposable cluster, Flyway V001 -> V041 ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    & docker run -d --name $Container --label $Label --network $Network -e "POSTGRES_USER=$Owner" -e POSTGRES_PASSWORD -e "POSTGRES_DB=$Db" `
        -p "127.0.0.1:${HostPort}:5432" -v "${InitDir}:/docker-entrypoint-initdb.d:ro" postgres:16-alpine 2>&1 | Out-Null
    Remove-Item Env:POSTGRES_PASSWORD
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((DisposableSql 'SELECT 1') -eq '1') }
    Check 'disposable cluster accepts connections' $ready
    $sysId = DisposableSql 'SELECT system_identifier FROM pg_control_system()'
    Check 'disposable cluster is NOT real development' ($sysId -match '^\d+$' -and $sysId -ne $devSysId)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $fw = & docker run --rm -e FLYWAY_PASSWORD --network $Network -v "$RepoRoot\migrations\postgresql:/flyway/sql" flyway/flyway:10 `
        "-url=jdbc:postgresql://${Container}:5432/$Db" "-user=$Owner" '-connectRetries=10' '-target=041' 'migrate' 2>&1 | Out-String
    Remove-Item Env:FLYWAY_PASSWORD
    Check 'Flyway applied without error' ($fw -notmatch '(?m)^ERROR')
    Check 'disposable head is V041' ((DisposableSql 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '041')

    Write-Host ''
    Write-Host '=== A. a pre-existing NON-COMPLIANT role is refused and left untouched ===' -ForegroundColor Cyan
    $null = DisposableSql "CREATE ROLE $Role LOGIN INHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD 'preexisting-$([guid]::NewGuid().ToString('N'))'"
    $beforeA = DisposableSql $PostureSql
    $a = Invoke-Wrapper 'provision-role' (Join-Path $Work 'storeA')
    Check 'provision-role refuses an existing role' ($a.Exit -ne 0 -and $a.Out -match 'never alters an existing role')
    Check 'the existing role is exactly as it was (still INHERIT)' ((DisposableSql $PostureSql) -eq $beforeA -and $beforeA -match 'true$')
    Check 'no credential was stored' (-not (Test-Path (Join-Path $Work 'storeA\.orqentra-pg-ingest.xml')))
    $null = DisposableSql "DROP ROLE $Role"   # disposable cluster only

    Write-Host ''
    Write-Host '=== B-C. provision-role, then the catalog ===' -ForegroundColor Cyan
    $storeB = Join-Path $Work 'storeB'
    $b = Invoke-Wrapper 'provision-role' $storeB
    Check 'provision-role succeeds' ($b.Exit -eq 0) (($b.Out -split "`r?`n") | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1)
    Check 'wrapper applied the committed S2 grant script' ($b.Out -match 'committed S2 grant script applied unmodified')
    Check 'wrapper proved the direct login and the denials' ($b.Out -match 'direct login: session_user' -and $b.Out -match 'wrong password: refused')
    $pw1 = Read-Stored $storeB
    Check 'password never printed by the wrapper' ($b.Out -notmatch [regex]::Escape($pw1))
    Check "catalog posture exact: $(DisposableSql $PostureSql)" ((DisposableSql $PostureSql) -eq $Exact)
    Check 'no memberships' ((DisposableSql "SELECT count(*) FROM pg_auth_members m JOIN pg_roles r ON r.oid = m.member WHERE r.rolname='$Role'") -eq '0')
    Check 'owns nothing' ((DisposableSql "SELECT count(*) FROM pg_class c JOIN pg_roles r ON r.oid = c.relowner WHERE r.rolname='$Role'") -eq '0')
    $grants = DisposableSql "SELECT string_agg(table_name||':'||privilege_type, ',' ORDER BY table_name, privilege_type) FROM information_schema.role_table_grants WHERE grantee='$Role'"
    Check "table grants are exactly the S2 matrix ($grants)" ($grants -eq 'connectors:SELECT')
    $direct = RoleLogin $pw1 "SELECT session_user||'|'||current_user||'|'||(SELECT count(*) FROM connectors)"
    Check 'independent direct login: session_user = current_user = orqentra_ingest, RLS hides every row' ($direct.Exit -eq 0 -and $direct.Out -eq "$Role|$Role|0")

    Write-Host ''
    Write-Host '=== D. S5a''s own startup path accepts the role ===' -ForegroundColor Cyan
    $s5a = Test-S5aStartupAccepts $pw1
    $s5aDetail = (($s5a -split "`r?`n") | Where-Object { $_.Trim() } | Select-Object -First 6) -join ' | '
    Check 'prepareIngestRuntime (zod config + real posture check) accepts it' ($s5a -match 'S5A_STARTUP_ACCEPTED') $s5aDetail
    Check 'the startup probe printed no password' ($s5a -notmatch [regex]::Escape($pw1))

    Write-Host ''
    Write-Host '=== E-F. a second provision is refused; verify-role passes ===' -ForegroundColor Cyan
    $catBefore = DisposableSql $PostureSql
    $e = Invoke-Wrapper 'provision-role' (Join-Path $Work 'storeE')
    Check 'second provision-role refused' ($e.Exit -ne 0 -and $e.Out -match 'already exists')
    Check 'catalog unchanged by the refusal' ((DisposableSql $PostureSql) -eq $catBefore)
    Check 'the original password still authenticates (nothing was altered)' ((RoleLogin $pw1).Exit -eq 0)
    $f = Invoke-Wrapper 'verify-role' $storeB
    Check 'verify-role passes' ($f.Exit -eq 0)

    Write-Host ''
    Write-Host '=== G. rotate-password ===' -ForegroundColor Cyan
    $g = Invoke-Wrapper 'rotate-password' $storeB
    $pw2 = Read-Stored $storeB
    Check 'rotate-password succeeds' ($g.Exit -eq 0)
    Check 'the stored password changed' ($pw2 -ne $pw1)
    Check 'the NEW password authenticates' ((RoleLogin $pw2).Exit -eq 0)
    Check 'the OLD password is refused' ((RoleLogin $pw1).Exit -ne 0)
    Check 'attributes unchanged by rotation' ((DisposableSql $PostureSql) -eq $Exact)
    Check 'grants unchanged by rotation' ((DisposableSql "SELECT string_agg(table_name||':'||privilege_type, ',' ORDER BY table_name, privilege_type) FROM information_schema.role_table_grants WHERE grantee='$Role'") -eq 'connectors:SELECT')
    Check 'S5a startup accepts the rotated credential' ((Test-S5aStartupAccepts $pw2) -match 'S5A_STARTUP_ACCEPTED')
    Check 'neither password printed by rotation' ($g.Out -notmatch [regex]::Escape($pw1) -and $g.Out -notmatch [regex]::Escape($pw2))

    Write-Host ''
    Write-Host '=== H. the server log ===' -ForegroundColor Cyan
    $serverLog = (& docker logs $Container 2>&1 | Out-String)
    Check 'no password literal reached the server log' ($serverLog -notmatch [regex]::Escape($pw1) -and $serverLog -notmatch [regex]::Escape($pw2))
    $pw1 = $null; $pw2 = $null
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable container removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
    # The run never changed real-development role or grant state, and that state is still safe.
    if ($null -ne $DevStateBefore -and $script:DevOwnerPw) {
        $devStateAfter = Read-IngestDevRoleState -OwnerPassword $script:DevOwnerPw
        $post = Test-IngestDevRoleState -Before $DevStateBefore -After $devStateAfter -ScriptsDir $PSScriptRoot -OwnerPassword $script:DevOwnerPw
        Check "real-development role state is IDENTICAL after the run and safe for its phase: $($post.Phase)" ($post.Refusals.Count -eq 0) ($post.Refusals -join '; ')
        if ($post.RolePresent) { Check "the committed verify-role helper actually ran and proved the $Role SCRAM login (after)" $post.HelperRan }
        $devStateAfter = $null
    }
    else { Check 'real-development role state was read before the run' $false }
    $DevStateBefore = $null
    $OwnerPw = $null; $script:DevOwnerPw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
