<#
.SYNOPSIS
    Real-PostgreSQL proof of the E2 / H1c-F5 validate GENERATION-BOUND connector-contract lookup: the PRODUCTION
    PgConnectorContractLookup, run as a DIRECT LOGIN of the literal orqentra_validate role, holding exactly the F5
    grant, inside a THROWAWAY PostgreSQL cluster.

.DESCRIPTION
    WHY A SEPARATE CLUSTER. PostgreSQL roles are CLUSTER-wide. Creating orqentra_validate in the long-lived
    orqentra-postgres cluster would create it for real development too, and E2 provisions nothing there. So this
    harness starts its own postgres:16-alpine container, on its own Docker network, with a per-run random owner
    password, and destroys it afterwards.

    REAL DEVELOPMENT IS NEVER CONTACTED. No real-development credential is read and no real-development container is
    addressed. Every owner statement runs through `docker exec` into the container this run created and labelled;
    the harness refuses to continue unless that cluster is fresh (no `orqentra` database, no orqentra_validate role).
    The one published port is bound to 127.0.0.1 only, and only so the Jest spec on this host can log in.

    WHAT RUNS, AND WHAT IS REAL:
      * the committed F2a fence-owner bootstrap, then the repository's Flyway chain V001 -> V042 (V042 frozen bytes);
      * `CREATE ROLE orqentra_validate ...` - the out-of-band operator step (E5 owns it for real) - with a per-run
        random password piped on STDIN;
      * the committed F5 infra/docker/postgres/operator/orqentra_validate_grants.sql, byte-for-byte UNMODIFIED;
      * a two-tenant fixture seeded as the owner (every declaration VALID for its adapter: this file is a gated
        connector fixture in EventTypeDeclarationPreflightTests);
      * services/orqentra-validate/src/contract/connector-contract-lookup.integration.spec.ts, connecting over TCP as
        orqentra_validate with that role's own password (SCRAM) - production code, no SET ROLE. The spec also receives
        the DISPOSABLE owner password, used only to move declarations through V042's own triggers (new generation,
        widening in place, unusable generation).

    Passwords are generated per run, never printed, never placed on a command line (they travel in this process's
    environment, forwarded to children BY NAME, or on stdin), and cleared at the end.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
# Every native call captures stderr with `2>&1 | ForEach-Object { "$_" }`: Windows PowerShell wraps each stderr line
# in an ErrorRecord, and rendering that record directly truncates the very text the checks match.
$RepoRoot = Split-Path -Parent $PSScriptRoot

# -- Names ----------------------------------------------------------------------------------------------------------
$Container   = 'orqentra-validate-contract-lookup-disposable'
$Network     = 'orqentra-validate-contract-lookup-net'
$Label       = 'orqentra.harness=validate-contract-lookup'
$HostPort    = 55435
$Owner       = 'orqentra_dev'                  # V020 addresses the migration owner by this name
$Db          = 'orqentra_validate_lookup_test'
$Role        = 'orqentra_validate'             # the REAL name - safe only because this cluster is disposable
$DevPg       = 'orqentra-postgres'             # named ONLY so the guard below can refuse it
$GrantFile   = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_validate_grants.sql'
$Bootstrap   = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_event_type_fence_grants.sql'
$V042        = Join-Path $RepoRoot 'migrations\postgresql\V042__event_type_fence_persistence.sql'
$V042Sha     = '5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225'
$InitDir     = Join-Path $RepoRoot 'infra\docker\postgres\init'
$ValidateDir = Join-Path $RepoRoot 'services\orqentra-validate'
$Spec        = 'src/contract/connector-contract-lookup.integration.spec.ts'
$TargetVer   = '042'

$OrgA   = 'f0e10000-0000-4000-8000-0000000000a1'
$OrgB   = 'f0e20000-0000-4000-8000-0000000000b2'
$ConnA1 = 'f0e1c000-0000-4000-8000-0000000000a1'
$ConnA2 = 'f0e1c000-0000-4000-8000-0000000000a2'
$ConnA3 = 'f0e1c000-0000-4000-8000-0000000000a3'
$ConnB1 = 'f0e2c000-0000-4000-8000-0000000000b1'

if ($Container -eq $DevPg -or $HostPort -eq 5433 -or $Db -notmatch '_test$' -or $Container -notmatch 'disposable$') {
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

$OwnerPw = 'owner-'    + [guid]::NewGuid().ToString('N')
$RolePw  = 'validate-' + [guid]::NewGuid().ToString('N')

# Owner psql INSIDE the disposable container, one statement. PGPASSWORD is forwarded by name, never argv.
function OwnerSql {
    param([string]$Statement)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db,
           '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', $Statement)
    $out = (& docker @a 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:PGPASSWORD = $null
    return $out
}

# Owner psql reading SQL from STDIN - for anything carrying a secret, and for the grant script.
function OwnerStdin {
    param([string]$Sql)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db,
           '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = ($Sql | & docker @a 2>&1 | ForEach-Object { "$_" } | Out-String)
    $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = $out; ExitCode = $code }
}

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    & docker network rm $Network 2>&1 | Out-Null
}

$GrantSha = $null
$specExit = 1
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan

    Check 'committed F5 grant script is present' (Test-Path -LiteralPath $GrantFile)
    Check 'committed F2a fence-owner bootstrap is present' (Test-Path -LiteralPath $Bootstrap)
    Check 'V042 is the frozen bytes' ((Get-FileHash -LiteralPath $V042 -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V042Sha)
    Check 'E2 integration spec is present' (Test-Path -LiteralPath (Join-Path $ValidateDir $Spec))
    $GrantSha = (Get-FileHash -LiteralPath $GrantFile -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "  grant script SHA-256: $GrantSha"
    $busy = Get-NetTCPConnection -LocalPort $HostPort -State Listen -ErrorAction SilentlyContinue
    Check "host port $HostPort is free" (-not $busy)
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to create the disposable cluster.' }

    # Only a container carrying THIS harness's label is ever removed.
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable cluster (loopback-only port) ===' -ForegroundColor Cyan

    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $runArgs = @('run', '-d', '--name', $Container, '--label', $Label, '--network', $Network,
                 '-e', "POSTGRES_USER=$Owner", '-e', 'POSTGRES_PASSWORD', '-e', "POSTGRES_DB=$Db",
                 '-p', "127.0.0.1:${HostPort}:5432",
                 '-v', "${InitDir}:/docker-entrypoint-initdb.d:ro",
                 'postgres:16-alpine')
    $startedId = (& docker @runArgs 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:POSTGRES_PASSWORD = $null

    # TCP readiness: the image restarts once after init, and a TCP answer means the final server.
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) {
        Start-Sleep -Milliseconds 1000
        $ready = ((OwnerSql 'SELECT 1') -eq '1')
    }
    Check 'disposable cluster accepts TCP connections' $ready

    $inspectId = (& docker inspect -f '{{.Id}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    # JSON, not an `index` template: Windows PowerShell strips embedded double quotes from native arguments.
    $labels = (& docker inspect -f '{{json .Config.Labels}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim() | ConvertFrom-Json
    $ports  = (& docker inspect -f '{{json .HostConfig.PortBindings}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim() | ConvertFrom-Json
    $binding = @($ports.'5432/tcp')
    Check 'the container spoken to is the one this run started' ($startedId -and $inspectId -eq $startedId)
    Check 'the container carries this harness label' ($labels.'orqentra.harness' -eq 'validate-contract-lookup')
    Check "the only published port is 127.0.0.1:$HostPort" `
        (($binding.Count -eq 1) -and ($binding[0].HostIp -eq '127.0.0.1') -and ($binding[0].HostPort -eq "$HostPort"))
    Check 'the cluster is fresh: it holds no real-development `orqentra` database' `
        ((OwnerSql "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0')
    Check "the cluster holds no $Role role before the run" `
        ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname LIKE 'orqentra_validate%'") -eq '0')
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    Write-Host ''
    Write-Host "=== 2. F2a fence owner, then Flyway V001 -> V$TargetVer ===" -ForegroundColor Cyan
    $boot = OwnerStdin ([IO.File]::ReadAllText($Bootstrap))
    Check 'the committed F2a bootstrap created the fence owner' ($boot.ExitCode -eq 0)

    $env:FLYWAY_PASSWORD = $OwnerPw
    $flywayArgs = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network,
                    '-v', "$RepoRoot\migrations\postgresql:/flyway/sql:ro", 'flyway/flyway:10',
                    "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner",
                    '-connectRetries=10', "-target=$TargetVer", 'migrate')
    $flywayOut = & docker @flywayArgs 2>&1 | ForEach-Object { "$_" } | Out-String
    $env:FLYWAY_PASSWORD = $null
    Check 'Flyway chain applied without error' ($flywayOut -notmatch '(?m)^ERROR')
    $head = OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success'
    Check "disposable head is V$TargetVer (found $head)" ($head -eq $TargetVer)
    Check 'no migration beyond V042 exists (no V043)' ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version > '042'") -eq '0')
    $hrls = OwnerSql "SELECT relrowsecurity::text || '|' || relforcerowsecurity::text FROM pg_class WHERE oid = 'public.connector_event_type_declaration_generations'::regclass"
    Check "declaration history RLS ENABLED and FORCED (found $hrls)" ($hrls -eq 'true|true')
    $rls = OwnerSql "SELECT relrowsecurity::text || '|' || relforcerowsecurity::text FROM pg_class WHERE oid = 'public.connectors'::regclass"
    Check "connectors RLS ENABLED and FORCED (found $rls)" ($rls -eq 'true|true')

    Write-Host ''
    Write-Host '=== 3. Two-tenant fixture (owner) ===' -ForegroundColor Cyan

    # Declarations are spelled inline, each VALID for its adapter. A3 repeats one entry on purpose: duplicates are a
    # valid declaration and collapse to one member.
    $seed = OwnerStdin @"
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgA','Lookup Org A','lookup-org-a','eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgB','Lookup Org B','lookup-org-b','eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions, ues_mapping, enabled) VALUES
  ('$ConnA1','$OrgA','erp','odoo','vault://validate-lookup/a1','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), '{"_harness":"a1"}', true),
  ('$ConnA2','$OrgA','erp','dynamics365_business_central','vault://validate-lookup/a2','polling',
    jsonb_build_array(jsonb_build_object('event_type','sales_order_upserted','default_category','commercial','default_subcategory','sales_order','default_severity','info'), jsonb_build_object('event_type','inventory_ledger_entry_upserted','default_category','inventory','default_subcategory','item_ledger_entry','default_severity','info')), '{}', false),
  ('$ConnA3','$OrgA','erp','odoo','vault://validate-lookup/a3','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info'), jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info'), jsonb_build_object('event_type','invoice_paid','default_category','finance','default_subcategory','invoice','default_severity','info')), '{"_harness":"a3"}', true),
  ('$ConnB1','$OrgB','erp','odoo','vault://validate-lookup/b1','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), '{"_harness":"b1"}', true);
"@
    Check 'fixture seeded' ($seed.ExitCode -eq 0)
    if ($seed.ExitCode -ne 0) { Write-Host $seed.Output }
    $count = OwnerSql "SELECT count(*) FROM connectors WHERE id::text LIKE 'f0e_c000-%'"
    Check "four fixture connectors present (found $count)" ($count -eq '4')
    # The spec's OWNER moves declarations (and so generations and timestamps) on purpose; everything else must be
    # untouched - the role itself writes nothing.
    $fixtureSql = "SELECT md5(string_agg((to_jsonb(c) - 'event_type_definitions' - 'event_type_fence_generation' - 'updated_at')::text, ',' ORDER BY id)) FROM connectors c"
    $fixtureBefore = OwnerSql $fixtureSql

    $g1 = OwnerSql "SELECT count(*) FROM connector_event_type_declaration_generations WHERE fence_generation = 1 AND superseded_at IS NULL AND connector_id::text LIKE 'f0e_c000-%'"
    Check "V042 opened generation 1 for every seeded connector (found $g1)" ($g1 -eq '4')

    Write-Host ''
    Write-Host "=== 4. Operator step: CREATE ROLE $Role, then the committed F5 grant script, unmodified ===" -ForegroundColor Cyan

    $create = OwnerStdin "CREATE ROLE $Role LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$RolePw';"
    Check "$Role created out-of-band in the disposable cluster" ($create.ExitCode -eq 0)
    $grant = OwnerStdin (Get-Content -LiteralPath $GrantFile -Raw)
    Check 'committed grant script accepted the compliant role' ($grant.ExitCode -eq 0 -and $grant.Output -notmatch 'Refusing to grant')
    if ($grant.ExitCode -ne 0) { Write-Host $grant.Output }
    $colPrivs = OwnerSql "SELECT string_agg(table_name || '.' || column_name || ':' || privilege_type, ',' ORDER BY table_name, column_name) FROM information_schema.column_privileges WHERE grantee = '$Role'"
    Check "catalog: exactly the F5 columns (3 connectors + 4 history), SELECT only (found $colPrivs)" `
        ($colPrivs -eq 'connector_event_type_declaration_generations.connector_id:SELECT,connector_event_type_declaration_generations.event_type_definitions:SELECT,connector_event_type_declaration_generations.fence_generation:SELECT,connector_event_type_declaration_generations.organization_id:SELECT,connectors.id:SELECT,connectors.organization_id:SELECT,connectors.source_system:SELECT')
    $auth = OwnerSql "SELECT count(*) FROM pg_hba_file_rules WHERE type = 'host' AND address = 'all' AND auth_method = 'scram-sha-256'"
    Check "non-loopback logins are governed by the scram-sha-256 'host all all all' rule (found $auth)" ($auth -eq '1')

    Write-Host ''
    Write-Host "=== 5. E2 / F5 integration spec, as a DIRECT LOGIN of $Role ===" -ForegroundColor Cyan

    $env:VALIDATE_CONTRACT_LOOKUP_HOST     = '127.0.0.1'
    $env:VALIDATE_CONTRACT_LOOKUP_PORT     = "$HostPort"
    $env:VALIDATE_CONTRACT_LOOKUP_DATABASE = $Db
    $env:VALIDATE_CONTRACT_LOOKUP_USER     = $Role
    $env:VALIDATE_CONTRACT_LOOKUP_PASSWORD = $RolePw
    $env:VALIDATE_CONTRACT_LOOKUP_OWNER_PASSWORD = $OwnerPw

    Push-Location $ValidateDir
    try {
        $specOut = & npx jest $Spec 2>&1 | ForEach-Object { "$_" } | Out-String
        $specExit = $LASTEXITCODE
    } finally { Pop-Location }
    $summary = ($specOut -split "`r?`n") | Where-Object { $_ -match '^Tests:' } | Select-Object -First 1
    Write-Host "  $summary"
    Check 'integration spec passed' ($specExit -eq 0)
    Check 'integration spec actually RAN (nothing skipped)' (($summary -match '\d+ passed') -and ($summary -notmatch 'skipped'))
    if ($specExit -ne 0) { Write-Host $specOut }

    $who = OwnerSql "SELECT count(*) FROM pg_stat_activity WHERE usename = '$Role'"
    Check "no $Role session is left open after the spec (found $who)" ($who -eq '0')
    Check 'the fixture is byte-identical after the spec (the role wrote nothing)' ((OwnerSql $fixtureSql) -eq $fixtureBefore)
    $lineage = OwnerSql "SELECT string_agg(right(connector_id::text, 2) || ':' || fence_generation || ':' || (superseded_at IS NOT NULL)::text, ',' ORDER BY connector_id, fence_generation) FROM connector_event_type_declaration_generations WHERE connector_id::text LIKE 'f0e_c000-%'"
    Check "the history holds exactly the owner's moves - no row written by the role (found $lineage)" ($lineage -eq 'a1:1:true,a1:2:false,a2:1:true,a2:2:false,a3:1:false,b1:1:false')
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan

    Remove-Disposable
    $left = & docker ps -aq --filter "label=$Label" 2>$null
    Check 'disposable container removed' (-not $left)
    Check 'grant script bytes unchanged by the run' `
        ((-not $GrantSha) -or ((Get-FileHash -LiteralPath $GrantFile -Algorithm SHA256).Hash.ToLowerInvariant() -eq $GrantSha))

    foreach ($v in 'VALIDATE_CONTRACT_LOOKUP_HOST', 'VALIDATE_CONTRACT_LOOKUP_PORT', 'VALIDATE_CONTRACT_LOOKUP_DATABASE',
                   'VALIDATE_CONTRACT_LOOKUP_USER', 'VALIDATE_CONTRACT_LOOKUP_PASSWORD', 'VALIDATE_CONTRACT_LOOKUP_OWNER_PASSWORD',
                   'PGPASSWORD', 'FLYWAY_PASSWORD',
                   'POSTGRES_PASSWORD') {
        Remove-Item "Env:$v" -ErrorAction SilentlyContinue
    }
    $OwnerPw = $null; $RolePw = $null

    Write-Host ''
    if ($script:Failures -eq 0) {
        Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green
    } else {
        Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red
    }
}

exit ([int]($script:Failures -gt 0))
