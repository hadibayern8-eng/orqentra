<#
.SYNOPSIS
    Runtime Event-Type H1c-F4 - real-PostgreSQL proof of INGEST FENCE ENFORCEMENT, as the literal orqentra_ingest
    role, inside a THROWAWAY cluster.

.DESCRIPTION
    DISPOSABLE ONLY, AND REAL DEVELOPMENT IS NEVER CONTACTED - not even read. Roles are cluster-wide, so this harness
    starts its own labelled postgres:16-alpine container (loopback-only port, own network, per-run random passwords)
    and proves it is fresh from inside: no `orqentra` database, no orqentra_ingest or orqentra_event_type_fence role.

    WHAT IS REAL:
      * the committed F2a fence-owner bootstrap, then the repository's Flyway chain V001 -> V042;
      * `CREATE ROLE orqentra_ingest ...` exactly as the operator step, then the committed
        infra/docker/postgres/operator/orqentra_ingest_grants.sql UNMODIFIED;
      * a two-tenant fixture seeded as the owner (catalog-valid declarations);
      * services/orqentra-ingest/src/events/event-type-fence.integration.spec.ts - the production ingest
        application over the real pool as orqentra_ingest, with a Kafka recorder/barrier, and an OWNER session that
        advances generations through V042's own trigger.

    Afterwards: the ingest role's privileges are byte-identical to before the spec, it holds nothing on the history
    table, and V042 is unchanged.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot

$Container  = 'orqentra-ingest-fence-disposable'
$Network    = 'orqentra-ingest-fence-net'
$Label      = 'orqentra.harness=ingest-fence'
$HostPort   = 55436
$Owner      = 'orqentra_dev'
$Db         = 'orqentra_ingest_fence_test'
$Role       = 'orqentra_ingest'
$DevPg      = 'orqentra-postgres'
$Bootstrap  = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_event_type_fence_grants.sql'
$GrantFile  = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_ingest_grants.sql'
$InitDir    = Join-Path $RepoRoot 'infra\docker\postgres\init'
$IngestDir  = Join-Path $RepoRoot 'services\orqentra-ingest'
$V042       = Join-Path $RepoRoot 'migrations\postgresql\V042__event_type_fence_persistence.sql'
$V042Sha    = '5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225'

if ($Container -eq $DevPg -or $HostPort -in 5432, 5433 -or $Db -notmatch '_test$' -or $Container -notmatch 'disposable$') {
    throw 'Refusing to run: the target is not unmistakably disposable.'
}

$script:Failures = 0
$script:Checks   = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else {
        Write-Host "  FAIL  $Name" -ForegroundColor Red
        if ($Detail) { Write-Host "        $Detail" -ForegroundColor DarkGray }
        $script:Failures++
    }
}

$OwnerPw  = 'owner-'  + [guid]::NewGuid().ToString('N')
$IngestPw = 'ingest-' + [guid]::NewGuid().ToString('N')

function Run {
    param([string]$Sql)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db,
           '-v', 'ON_ERROR_STOP=1', '-qAt', '-f', '-')
    $out = ($Sql | & docker @a 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = $out; ExitCode = $code }
}
function Q { param([string]$Sql) return (Run $Sql).Output }

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    & docker network rm $Network 2>&1 | Out-Null
}

# Every explicit privilege and attribute of the ingest role, as one comparable line.
$IngestSurfaceSql = @"
SELECT r.rolcanlogin || r.rolsuper::text || r.rolbypassrls || r.rolinherit || r.rolcreatedb || r.rolcreaterole || r.rolreplication
    || '#' || coalesce((SELECT string_agg(c.relname || ':' || a.privilege_type, ',' ORDER BY c.relname, a.privilege_type)
                          FROM pg_class c, LATERAL aclexplode(c.relacl) a WHERE a.grantee = r.oid), '')
    || '#' || coalesce((SELECT string_agg(c.relname || '.' || t.attname || ':' || a.privilege_type, ',' ORDER BY 1)
                          FROM pg_attribute t JOIN pg_class c ON c.oid = t.attrelid, LATERAL aclexplode(t.attacl) a
                         WHERE a.grantee = r.oid), '')
    || '#' || (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid)
  FROM pg_roles r WHERE r.rolname = '$Role'
"@

$specExit = 1
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan
    foreach ($f in $Bootstrap, $GrantFile, $V042) { Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f) }
    Check 'V042 is the frozen bytes' ((Get-FileHash -LiteralPath $V042 -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V042Sha)
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable cluster (loopback-only port) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $startedId = (& docker run -d --name $Container --label $Label --network $Network `
        -e "POSTGRES_USER=$Owner" -e 'POSTGRES_PASSWORD' -e "POSTGRES_DB=$Db" `
        -p "127.0.0.1:${HostPort}:5432" -v "${InitDir}:/docker-entrypoint-initdb.d:ro" postgres:16-alpine 2>&1 |
        ForEach-Object { "$_" } | Out-String).Trim()
    $env:POSTGRES_PASSWORD = $null
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((Q 'SELECT 1') -eq '1') }
    Check 'disposable cluster accepts connections' $ready
    $inspectId = (& docker inspect -f '{{.Id}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    Check 'the container spoken to is the one this run started' ($startedId -and $inspectId -eq $startedId)
    Check 'the cluster is fresh: no real-development `orqentra` database' ((Q "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0')
    Check 'the cluster is fresh: no orqentra_ingest or fence-owner role yet' ((Q "SELECT count(*) FROM pg_roles WHERE rolname IN ('$Role', 'orqentra_event_type_fence')") -eq '0')
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    Write-Host ''
    Write-Host '=== 2. F2a bootstrap, then Flyway V001 -> V042 ===' -ForegroundColor Cyan
    $boot = Run ([IO.File]::ReadAllText($Bootstrap))
    Check 'the committed F2a bootstrap created the fence owner' ($boot.ExitCode -eq 0) $boot.Output
    $env:FLYWAY_PASSWORD = $OwnerPw
    $fw = & docker run --rm -e FLYWAY_PASSWORD --network $Network -v "$RepoRoot\migrations\postgresql:/flyway/sql:ro" flyway/flyway:10 `
        "-url=jdbc:postgresql://${Container}:5432/$Db" "-user=$Owner" '-connectRetries=10' '-target=042' 'migrate' 2>&1 | ForEach-Object { "$_" } | Out-String
    $env:FLYWAY_PASSWORD = $null
    Check 'Flyway applied without error' ($fw -notmatch '(?m)^ERROR')
    Check 'disposable head is V042' ((Q 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '042')

    Write-Host ''
    Write-Host "=== 3. Operator step: CREATE ROLE $Role, then the committed grant script, unmodified ===" -ForegroundColor Cyan
    $create = Run "CREATE ROLE $Role LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$IngestPw';"
    Check "$Role created out-of-band" ($create.ExitCode -eq 0)
    $grant = Run ([IO.File]::ReadAllText($GrantFile))
    Check 'committed ingest grant script accepted the role' ($grant.ExitCode -eq 0 -and $grant.Output -notmatch 'Refusing to grant')
    Check 'the ingest role can read the V042 column under its EXISTING table grant (no new grant)' ((Q "SELECT has_column_privilege('$Role', 'connectors', 'event_type_fence_generation', 'SELECT')") -eq 't')
    Check 'the ingest role holds nothing on the history table' ((Q "SELECT has_table_privilege('$Role', 'connector_event_type_declaration_generations', 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER')") -eq 'f')
    $surfaceBefore = Q $IngestSurfaceSql

    Write-Host ''
    Write-Host '=== 4. Two-tenant fixture (owner) ===' -ForegroundColor Cyan
    $seed = Run @"
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT 'f0f50000-0000-4000-8000-0000000000a1', 'Fence Ingest Org A', 'fence-ingest-a', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT 'f0f60000-0000-4000-8000-0000000000b2', 'Fence Ingest Org B', 'fence-ingest-b', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions, enabled) VALUES
  ('f0f5c000-0000-4000-8000-0000000000a1', 'f0f50000-0000-4000-8000-0000000000a1', 'erp', 'odoo', 'vault://fence-ingest/a1', 'polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info'), jsonb_build_object('event_type','sale_order_confirmed','default_category','commercial','default_subcategory','sales','default_severity','info'), jsonb_build_object('event_type','sale_order_cancelled','default_category','commercial','default_subcategory','sales','default_severity','info')), true),
  ('f0f5c000-0000-4000-8000-0000000000a2', 'f0f50000-0000-4000-8000-0000000000a1', 'erp', 'odoo', 'vault://fence-ingest/a2', 'polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), true),
  ('f0f6c000-0000-4000-8000-0000000000b1', 'f0f60000-0000-4000-8000-0000000000b2', 'erp', 'odoo', 'vault://fence-ingest/b1', 'polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), true);
"@
    Check 'fixture seeded (three connectors, two tenants, every one at generation 1)' ($seed.ExitCode -eq 0 -and (Q 'SELECT string_agg(event_type_fence_generation::text, '','') FROM connectors WHERE credential_ref LIKE ''vault://fence-ingest/%''') -eq '1,1,1') $seed.Output

    Write-Host ''
    Write-Host '=== 5. The ingest fence spec, as orqentra_ingest over TCP ===' -ForegroundColor Cyan
    $env:INGEST_FENCE_PG_HOST = '127.0.0.1'
    $env:INGEST_FENCE_PG_PORT = "$HostPort"
    $env:INGEST_FENCE_PG_DATABASE = $Db
    $env:INGEST_FENCE_PG_USER = $Role
    $env:INGEST_FENCE_PG_PASSWORD = $IngestPw
    $env:INGEST_FENCE_PG_OWNER_USER = $Owner
    $env:INGEST_FENCE_PG_OWNER_PASSWORD = $OwnerPw
    Push-Location $IngestDir
    try {
        $specOut = & npx jest src/events/event-type-fence.integration.spec.ts --runInBand 2>&1 | ForEach-Object { "$_" } | Out-String
        $specExit = $LASTEXITCODE
    } finally {
        Pop-Location
        foreach ($n in 'HOST', 'PORT', 'DATABASE', 'USER', 'PASSWORD', 'OWNER_USER', 'OWNER_PASSWORD') { Remove-Item "Env:INGEST_FENCE_PG_$n" -ErrorAction SilentlyContinue }
    }
    $summary = ($specOut -split "`r?`n" | Where-Object { $_ -match '^Tests:' } | Select-Object -Last 1)
    Check "integration spec passed ($summary)" ($specExit -eq 0 -and $summary -match 'passed' -and $summary -notmatch 'failed|skipped') (($specOut -split "`r?`n" | Where-Object { $_ -match 'FAIL|Expected|Received' } | Select-Object -First 6) -join ' / ')

    Write-Host ''
    Write-Host '=== 6. Nothing about the ingest role changed ===' -ForegroundColor Cyan
    Check 'the ingest role posture and privileges are byte-identical after the run' ((Q $IngestSurfaceSql) -eq $surfaceBefore) (Q $IngestSurfaceSql)
    Check 'still nothing on the history table' ((Q "SELECT has_table_privilege('$Role', 'connector_event_type_declaration_generations', 'SELECT')") -eq 'f')
    Check 'V042 is still the frozen bytes' ((Get-FileHash -LiteralPath $V042 -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V042Sha)
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable cluster removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    $OwnerPw = $null; $IngestPw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
