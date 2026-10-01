<#
.SYNOPSIS
    Real-PostgreSQL proof of the Item 12 S3b connector binding, run as a DIRECT LOGIN of the literal
    orqentra_ingest role, inside a THROWAWAY PostgreSQL cluster.

.DESCRIPTION
    WHY A SEPARATE CLUSTER, NOT A SEPARATE DATABASE. PostgreSQL roles are CLUSTER-wide. The S2
    harness (test-ingest-rls-harness.ps1) shares the long-lived orqentra-postgres cluster with real
    development, so it has to rename the grantee — creating the real orqentra_ingest there would
    create it for real development too. S3b must prove the binding as that EXACT role, so this
    harness starts its own postgres:16-alpine container, on its own Docker network, with a per-run
    random owner password, and destroys the whole thing afterwards. Real development is only ever
    READ: phase-aware since the S5 cutover (Item 12, S6), via scripts/lib/ingest-dev-role-state.ps1.
    Real development must hold either no orqentra_ingest* role or exactly the literal role that the
    committed verify-role helper accepts, and a full role snapshot must be IDENTICAL before and after
    the run - this harness never changes real-development role or grant state.

    WHAT RUNS, AND WHAT IS REAL:
      * the repository's Flyway chain, V001 -> V041, into the disposable cluster;
      * `CREATE ROLE orqentra_ingest ...` — the out-of-band operator step, with the posture the S2
        grant script's guard demands;
      * the committed infra/docker/postgres/operator/orqentra_ingest_grants.sql, UNMODIFIED — not
        even the grantee is renamed here;
      * a two-tenant fixture seeded as the owner;
      * services/orqentra-ingest/src/auth/connector-binding.integration.spec.ts, connecting as
        orqentra_ingest over TCP with that role's own password — production ConnectorBinder and
        PgConnectorBindingLookup code, no SET ROLE, no owner connection.

    Passwords are generated per run, never printed, never placed on a command line (they travel in
    this process's environment, forwarded to children BY NAME, or on stdin), and cleared at the end.

.PARAMETER AfterSpec
    Optional script block run after the spec, with the same connection environment and cluster.
    Used for mutation probing and by the Item 12 S5a end-to-end harness; the spec's own result still
    decides this harness's exit code unless the block throws. It receives three arguments, all scoped
    to the DISPOSABLE cluster (never real development): a script block running SQL as its owner via
    -c, one running SQL as its owner via STDIN (use it for anything carrying a secret), and the
    disposable owner password (per-run random).
#>
[CmdletBinding()]
param(
    [scriptblock]$AfterSpec
)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib\local-postgres-credential.ps1')
. (Join-Path $PSScriptRoot 'lib\ingest-dev-role-state.ps1')

# ── Names ─────────────────────────────────────────────────────────────────────────────────────────
$Container  = 'orqentra-ingest-binding-rls-disposable'
$Network    = 'orqentra-ingest-binding-rls-net'
$Label      = 'orqentra.harness=ingest-binding-rls'
$HostPort   = 55433
$Owner      = 'orqentra_dev'           # V020 addresses the migration owner by this name
$Db         = 'orqentra_ingest_rls_test'
$Role       = 'orqentra_ingest'        # the REAL name — safe only because this cluster is disposable
$DevPg      = 'orqentra-postgres'      # real development: READ-ONLY checks, nothing else
$GrantFile  = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_ingest_grants.sql'
$InitDir    = Join-Path $RepoRoot 'infra\docker\postgres\init'
$IngestDir  = Join-Path $RepoRoot 'services\orqentra-ingest'
$TargetVer  = '041'

if ($Container -eq $DevPg -or $HostPort -eq 5433 -or $Db -notmatch '_test$') {
    throw 'Refusing to run: the target is not unmistakably disposable.'
}

$script:Failures = 0
$script:Checks   = 0
function Check {
    param([string]$Name, [bool]$Ok)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else     { Write-Host "  FAIL  $Name" -ForegroundColor Red; $script:Failures++ }
}

$OwnerPw  = 'owner-'  + [guid]::NewGuid().ToString('N')
$IngestPw = 'ingest-' + [guid]::NewGuid().ToString('N')

# Owner psql INSIDE the disposable container. PGPASSWORD is forwarded by name, never as argv.
function DisposableSql {
    param([string]$Statement)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db,
           '-v', 'ON_ERROR_STOP=1', '-At', '-c', $Statement)
    return (& docker @a 2>&1 | Out-String).Trim()
}

# Owner psql reading SQL from STDIN — for anything carrying a secret, and for the grant script.
function DisposableSqlStdin {
    param([string]$Sql)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db,
           '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = ($Sql | & docker @a 2>&1 | Out-String)
    return [pscustomobject]@{ Output = $out; ExitCode = $LASTEXITCODE }
}

# READ-ONLY query against real development's cluster.
function DevReadOnly {
    param([string]$Statement)
    $env:PGPASSWORD = $script:DevOwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', $DevPg, 'psql', '-U', $Owner, '-d', 'postgres',
           '-v', 'ON_ERROR_STOP=1', '-At', '-c', "BEGIN READ ONLY; $Statement; COMMIT;")
    $raw = (& docker @a 2>&1 | Out-String)
    $lines = @(($raw -split "`r?`n") | Where-Object { $_.Trim() -ne '' -and $_ -notin 'BEGIN', 'COMMIT' })
    return ($lines -join "`n").Trim()
}

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    & docker network rm $Network 2>&1 | Out-Null
}

$specExit = 1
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
    Check "real-development role state is safe for its phase before the run: $($pre.Phase)$(if ($pre.Refusals.Count) { ' - ' + ($pre.Refusals -join '; ') })" ($pre.Refusals.Count -eq 0)
    if ($pre.RolePresent) { Check "the committed verify-role helper actually ran and proved the $Role SCRAM login (pre-flight)" $pre.HelperRan }
    $devSysId = DevReadOnly 'SELECT system_identifier FROM pg_control_system()'
    Check 'real development cluster identity captured' ($devSysId -match '^\d+$')
    Check 'committed S2 grant script is present' (Test-Path -LiteralPath $GrantFile)

    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to create the disposable cluster.' }

    # Only a container carrying THIS harness's label is ever removed.
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable cluster ===' -ForegroundColor Cyan

    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $runArgs = @('run', '-d', '--name', $Container, '--label', $Label, '--network', $Network,
                 '-e', "POSTGRES_USER=$Owner", '-e', 'POSTGRES_PASSWORD', '-e', "POSTGRES_DB=$Db",
                 '-p', "127.0.0.1:${HostPort}:5432",
                 '-v', "${InitDir}:/docker-entrypoint-initdb.d:ro",
                 'postgres:16-alpine')
    & docker @runArgs 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $null

    # TCP readiness: the image restarts once after init, and a TCP answer means the final server.
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) {
        Start-Sleep -Milliseconds 1000
        $ready = ((DisposableSql 'SELECT 1') -eq '1')
    }
    Check 'disposable cluster accepts TCP connections' $ready

    $sysId = DisposableSql 'SELECT system_identifier FROM pg_control_system()'
    Check 'disposable cluster is NOT the real development cluster' (($sysId -match '^\d+$') -and ($sysId -ne $devSysId))

    Write-Host ''
    Write-Host "=== 2. Flyway V001 -> V$TargetVer ===" -ForegroundColor Cyan

    $env:FLYWAY_PASSWORD = $OwnerPw
    $flywayArgs = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network,
                    '-v', "$RepoRoot\migrations\postgresql:/flyway/sql", 'flyway/flyway:10',
                    "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner",
                    '-connectRetries=10', "-target=$TargetVer", 'migrate')   # pinned: V042 needs the fence-owner prerequisite
    $flywayOut = & docker @flywayArgs 2>&1 | Out-String
    $env:FLYWAY_PASSWORD = $null
    Check 'Flyway chain applied without error' ($flywayOut -notmatch '(?m)^ERROR')

    $head = DisposableSql 'SELECT max(version) FROM flyway_schema_history WHERE success'
    Check "disposable head is V$TargetVer (found $head)" ($head -eq $TargetVer)
    $v042 = DisposableSql "SELECT count(*) FROM flyway_schema_history WHERE version = '042'"
    Check 'no V042 exists (nothing beyond the expected head)' ($v042 -eq '0')
    $rls = DisposableSql "SELECT relrowsecurity::text||'|'||relforcerowsecurity::text FROM pg_class WHERE relname='connectors'"
    Check "connectors RLS ENABLED and FORCED (found $rls)" ($rls -eq 'true|true')

    Write-Host ''
    Write-Host "=== 3. Operator step: CREATE ROLE $Role, then the committed grant script, unmodified ===" -ForegroundColor Cyan

    $create = DisposableSqlStdin @"
CREATE ROLE $Role LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT
    PASSWORD '$IngestPw';
"@
    Check "$Role created out-of-band in the disposable cluster" ($create.ExitCode -eq 0)

    $grant = DisposableSqlStdin (Get-Content -LiteralPath $GrantFile -Raw)
    Check 'committed grant script accepted the role' ($grant.ExitCode -eq 0 -and $grant.Output -notmatch 'Refusing to grant')

    Write-Host ''
    Write-Host '=== 4. Two-tenant fixture (owner) ===' -ForegroundColor Cyan

    $seed = DisposableSqlStdin @"
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT 'f0e10000-0000-4000-8000-0000000000a1','Binding Org A','binding-org-a','eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT 'f0e20000-0000-4000-8000-0000000000b2','Binding Org B','binding-org-b','eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions, enabled) VALUES
  ('f0e1c000-0000-4000-8000-0000000000a1','f0e10000-0000-4000-8000-0000000000a1','erp','odoo','vault://binding/a1','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), true),
  ('f0e1c000-0000-4000-8000-0000000000a2','f0e10000-0000-4000-8000-0000000000a1','erp','dynamics365_business_central','vault://binding/a2','polling',
    jsonb_build_array(jsonb_build_object('event_type','sales_order_upserted','default_category','commercial','default_subcategory','sales_order','default_severity','info'), jsonb_build_object('event_type','inventory_ledger_entry_upserted','default_category','inventory','default_subcategory','item_ledger_entry','default_severity','info')), true),
  ('f0e1c000-0000-4000-8000-0000000000a3','f0e10000-0000-4000-8000-0000000000a1','erp','odoo','vault://binding/a3','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), false),
  ('f0e2c000-0000-4000-8000-0000000000b1','f0e20000-0000-4000-8000-0000000000b2','erp','odoo','vault://binding/b1','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), true);
"@
    Check 'fixture seeded' ($seed.ExitCode -eq 0)
    $count = DisposableSql "SELECT count(*) FROM connectors WHERE id::text LIKE 'f0e_c000-%'"
    Check "four fixture connectors present (found $count)" ($count -eq '4')

    Write-Host ''
    Write-Host "=== 5. S3b integration spec, as a DIRECT LOGIN of $Role ===" -ForegroundColor Cyan

    $env:INGEST_BINDING_RLS_HOST     = '127.0.0.1'
    $env:INGEST_BINDING_RLS_PORT     = "$HostPort"
    $env:INGEST_BINDING_RLS_DATABASE = $Db
    $env:INGEST_BINDING_RLS_USER     = $Role
    $env:INGEST_BINDING_RLS_PASSWORD = $IngestPw

    Push-Location $IngestDir
    try {
        $specOut = & npx jest src/auth/connector-binding.integration.spec.ts 2>&1 | Out-String
        $specExit = $LASTEXITCODE
    } finally { Pop-Location }
    $summary = ($specOut -split "`r?`n") | Where-Object { $_ -match '^Tests:' } | Select-Object -First 1
    Write-Host "  $summary"
    Check 'integration spec passed' ($specExit -eq 0)
    Check 'integration spec actually RAN (nothing skipped)' (($summary -match '\d+ passed') -and ($summary -notmatch 'skipped'))
    if ($specExit -ne 0) { Write-Host $specOut }

    if ($AfterSpec) {
        Write-Host ''
        Write-Host '=== 6. After-spec block ===' -ForegroundColor Cyan
        & $AfterSpec ${function:DisposableSql} ${function:DisposableSqlStdin} $OwnerPw
    }
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan

    Remove-Disposable
    $left = & docker ps -aq --filter "label=$Label" 2>$null
    Check 'disposable container removed' (-not $left)

    # The run never changed real-development role or grant state, and that state is still safe.
    if ($null -ne $DevStateBefore -and $script:DevOwnerPw) {
        $devStateAfter = Read-IngestDevRoleState -OwnerPassword $script:DevOwnerPw
        $post = Test-IngestDevRoleState -Before $DevStateBefore -After $devStateAfter -ScriptsDir $PSScriptRoot -OwnerPassword $script:DevOwnerPw
        Check "real-development role state is IDENTICAL after the run and safe for its phase: $($post.Phase)$(if ($post.Refusals.Count) { ' - ' + ($post.Refusals -join '; ') })" ($post.Refusals.Count -eq 0)
        if ($post.RolePresent) { Check "the committed verify-role helper actually ran and proved the $Role SCRAM login (after)" $post.HelperRan }
        $devStateAfter = $null
    }
    else { Check 'real-development role state was read before the run' $false }
    $DevStateBefore = $null

    foreach ($v in 'INGEST_BINDING_RLS_HOST', 'INGEST_BINDING_RLS_PORT', 'INGEST_BINDING_RLS_DATABASE',
                   'INGEST_BINDING_RLS_USER', 'INGEST_BINDING_RLS_PASSWORD', 'PGPASSWORD', 'FLYWAY_PASSWORD',
                   'POSTGRES_PASSWORD') {
        Remove-Item "Env:$v" -ErrorAction SilentlyContinue
    }
    $OwnerPw = $null; $IngestPw = $null; $script:DevOwnerPw = $null

    Write-Host ''
    if ($script:Failures -eq 0) {
        Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green
    } else {
        Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red
    }
}

exit ([int]($script:Failures -gt 0))
