<#
.SYNOPSIS
    Real-PostgreSQL proof of the validate contract-read authority in its F5 posture (runtime event-type
    enforcement, H1c-F5): the committed infra/docker/postgres/operator/orqentra_validate_grants.sql, run against
    a DIRECT LOGIN of the literal orqentra_validate role, inside a THROWAWAY PostgreSQL cluster.

.DESCRIPTION
    WHY A SEPARATE CLUSTER, NOT A SEPARATE DATABASE. PostgreSQL roles are CLUSTER-wide. Creating
    orqentra_validate in the long-lived orqentra-postgres cluster would create it for real development too,
    and E1 provisions nothing there. So this harness starts its own postgres:16-alpine container, on its own
    Docker network, with NO published port and a per-run random owner password, and destroys it afterwards.

    REAL DEVELOPMENT IS NEVER CONTACTED. No real-development credential is read. Every statement runs through
    `docker exec` into the container this run created and labelled; the harness refuses to continue unless
    that cluster is fresh (it contains no `orqentra` database) and is the container it started.

    WHAT RUNS, AND WHAT IS REAL:
      * the committed F2a fence-owner bootstrap, then the repository's Flyway chain V001 -> V041 FIRST (the grant
        script must REFUSE there and leave nothing behind), then -> V042 (frozen bytes);
      * the committed grant script, byte-for-byte - never renamed, never edited; every refusal and drift
        case re-creates the literal orqentra_validate role in the state under test; the OLD E1 grant
        (connectors.event_type_definitions) is planted and must be normalized away;
      * `CREATE ROLE orqentra_validate ...` - the out-of-band operator step (E5 owns it for real), with a
        per-run random password piped on STDIN;
      * a two-tenant fixture seeded as the owner;
      * every privilege and isolation claim EXECUTED as a direct TCP password login of orqentra_validate -
        no SET ROLE, no owner connection - and cross-checked against the catalog.

    Passwords are generated per run, never printed, never placed on a command line (they travel in this
    process's environment, forwarded to children BY NAME, or on stdin), and cleared at the end.

.PARAMETER Probe
    Non-vacuity probes. Each injects ONE defect into the DISPOSABLE cluster (or into this harness's own
    lookup pattern) and the run is then EXPECTED TO FAIL - a probe run that passes means a check is vacuous.
      disable-rls            owner disables RLS on connectors after the grant
      no-force-rls           owner removes FORCE ROW LEVEL SECURITY
      permissive-policy      owner adds a second, always-true SELECT policy on connectors
      bypassrls-after-grant  owner alters the role to BYPASSRLS after the grant
      session-context        the lookup pattern sets the tenant context SESSION-level (is_local = false)
      no-tenant-context      the lookup pattern omits the tenant context entirely
      history-no-force-rls   owner removes FORCE ROW LEVEL SECURITY from the declaration history
      history-permissive     owner adds a second, always-true SELECT policy on the declaration history
#>
[CmdletBinding()]
param(
    [ValidateSet('none', 'disable-rls', 'no-force-rls', 'permissive-policy', 'bypassrls-after-grant',
                 'session-context', 'no-tenant-context', 'history-no-force-rls', 'history-permissive')]
    [string]$Probe = 'none'
)

$ErrorActionPreference = 'Continue'
# Every native call below captures stderr with `2>&1 | ForEach-Object { "$_" }`: Windows PowerShell wraps each
# stderr line in an ErrorRecord, and rendering that record directly truncates the very text the checks match.
$RepoRoot = Split-Path -Parent $PSScriptRoot

# ── Names ─────────────────────────────────────────────────────────────────────────────────────────
$Container = 'orqentra-validate-contract-rls-disposable'
$Network   = 'orqentra-validate-contract-rls-net'
$Label     = 'orqentra.harness=validate-contract-rls'
$Owner     = 'orqentra_dev'                 # V020 addresses the migration owner by this name
$Db        = 'orqentra_validate_rls_test'
$Role      = 'orqentra_validate'            # the REAL name - safe only because this cluster is disposable
$Parent    = 'orqentra_validate_rls_parent' # disposable parent role for the membership refusal
$DevPg     = 'orqentra-postgres'            # named ONLY so the guard below can refuse it
$GrantFile = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_validate_grants.sql'
$Bootstrap = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_event_type_fence_grants.sql'
$V042      = Join-Path $RepoRoot 'migrations\postgresql\V042__event_type_fence_persistence.sql'
$V042Sha   = '5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225'
$InitDir   = Join-Path $RepoRoot 'infra\docker\postgres\init'
$TargetVer = '041'                          # first stage only: the grant script must refuse here
$History   = 'connector_event_type_declaration_generations'
$F5Columns = 'connector_event_type_declaration_generations.connector_id:SELECT,connector_event_type_declaration_generations.event_type_definitions:SELECT,connector_event_type_declaration_generations.fence_generation:SELECT,connector_event_type_declaration_generations.organization_id:SELECT,connectors.id:SELECT,connectors.organization_id:SELECT,connectors.source_system:SELECT'
$ColPrivsSql = "SELECT coalesce(string_agg(table_name || '.' || column_name || ':' || privilege_type, ',' ORDER BY table_name, column_name), '') FROM information_schema.column_privileges WHERE grantee = 'orqentra_validate'"

$OrgA  = 'f0e10000-0000-4000-8000-0000000000a1'
$OrgB  = 'f0e20000-0000-4000-8000-0000000000b2'
$ConnA1 = 'f0e1c000-0000-4000-8000-0000000000a1'
$ConnA2 = 'f0e1c000-0000-4000-8000-0000000000a2'
$ConnB1 = 'f0e2c000-0000-4000-8000-0000000000b1'
$Missing = 'f0e9c000-0000-4000-8000-0000000000ff'

if ($Container -eq $DevPg -or $Db -notmatch '_test$' -or $Container -notmatch 'disposable$') {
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

# A DIRECT TCP password login of the role - never SET ROLE, never the owner. It connects to the container's
# NETWORK address, not loopback: the postgres image trusts 127.0.0.1, while every other host address is
# scram-sha-256, so only this path proves the password. $StopOnError decides whether one refused statement
# ends the session (a single-purpose proof) or every statement runs (a denial sweep).
function AsRole {
    param([string]$Sql, [bool]$StopOnError = $true, [string]$Password = $RolePw)
    $env:PGPASSWORD = $Password
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', $script:RoleHost, '-U', $Role, '-d', $Db,
           '-v', "ON_ERROR_STOP=$([int]$StopOnError)", '-qAt', '-f', '-')
    $out = ($Sql | & docker @a 2>&1 | ForEach-Object { "$_" } | Out-String)
    $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = $out; ExitCode = $code }
}

function Lines { param($Result, [string]$Prefix)
    return @(($Result.Output -split "`r?`n") | Where-Object { $_.StartsWith($Prefix) } | ForEach-Object { $_.Substring($Prefix.Length) })
}

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    & docker network rm $Network 2>&1 | Out-Null
}

# The tenant context exactly as the future lookup sets it: transaction-local. Two probes break it on purpose.
function TenantContext { param([string]$Org)
    switch ($Probe) {
        'session-context'   { return "SELECT 'ctx=' || set_config('app.current_organization_id', '$Org', false);" }
        'no-tenant-context' { return "SELECT 'ctx=' || '$Org';" }
        default             { return "SELECT 'ctx=' || set_config('app.current_organization_id', '$Org', true);" }
    }
}

# The F5 contract read, in the shape the production lookup runs it: READ ONLY, tenant context, the connector row
# LEFT JOINed to the history row of exactly one generation, explicit organization predicates on both tables.
function Lookup { param([string]$Org, [string]$ConnectorId, [string]$Generation = '1')
    return AsRole @"
BEGIN READ ONLY;
$(TenantContext $Org)
SELECT 'ro=' || current_setting('transaction_read_only');
SELECT 'row=' || c.id || '|' || c.organization_id || '|' || c.source_system || '|' || coalesce(h.event_type_definitions::text, '<no-generation>')
  FROM connectors c
  LEFT JOIN $History h ON h.organization_id = '$Org' AND h.connector_id = c.id AND h.fence_generation = $Generation
 WHERE c.id = '$ConnectorId' AND c.organization_id = '$Org';
COMMIT;
"@
}

# Every column/relation privilege the role holds per the catalog - the snapshot replay and drift compare.
$PrivilegeSnapshotSql = @"
SELECT coalesce((SELECT string_agg(table_name || '.' || column_name || ':' || privilege_type, ',' ORDER BY 1)
                   FROM information_schema.column_privileges WHERE grantee = '$Role'), '')
    || '#' || coalesce((SELECT string_agg(table_name || ':' || privilege_type, ',' ORDER BY 1)
                   FROM information_schema.role_table_grants WHERE grantee = '$Role'), '')
    || '#' || has_schema_privilege('$Role', 'public', 'CREATE')::text
    || '#' || (SELECT count(*) FROM information_schema.role_usage_grants WHERE grantee = '$Role')::text
"@

$GrantSha = $null
try {
    Write-Host ''
    Write-Host "=== 0. Pre-flight (probe: $Probe) ===" -ForegroundColor Cyan

    Check 'committed grant script is present' (Test-Path -LiteralPath $GrantFile)
    Check 'committed F2a fence-owner bootstrap is present' (Test-Path -LiteralPath $Bootstrap)
    Check 'V042 is the frozen bytes' ((Get-FileHash -LiteralPath $V042 -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V042Sha)
    $GrantSha = (Get-FileHash -LiteralPath $GrantFile -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "  grant script SHA-256: $GrantSha"
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to create the disposable cluster.' }

    # Only a container carrying THIS harness's label is ever removed.
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable cluster (no published port) ===' -ForegroundColor Cyan

    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $runArgs = @('run', '-d', '--name', $Container, '--label', $Label, '--network', $Network,
                 '-e', "POSTGRES_USER=$Owner", '-e', 'POSTGRES_PASSWORD', '-e', "POSTGRES_DB=$Db",
                 '-v', "${InitDir}:/docker-entrypoint-initdb.d:ro",
                 'postgres:16-alpine')
    $startedId = (& docker @runArgs 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:POSTGRES_PASSWORD = $null

    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) {
        Start-Sleep -Milliseconds 1000
        $ready = ((OwnerSql 'SELECT 1') -eq '1')
    }
    Check 'disposable cluster accepts TCP connections' $ready

    $inspectId = (& docker inspect -f '{{.Id}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    # JSON, not an `index` template: Windows PowerShell strips embedded double quotes from native arguments.
    $labels    = (& docker inspect -f '{{json .Config.Labels}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim() | ConvertFrom-Json
    $labelOk   = $labels.'orqentra.harness'
    $ports     = (& docker inspect -f '{{json .HostConfig.PortBindings}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    Check 'the container spoken to is the one this run started' ($startedId -and $inspectId -eq $startedId)
    Check 'the container carries this harness label' ($labelOk -eq 'validate-contract-rls')
    $script:RoleHost = (& docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    Check "role logins target the container's own network address (found $script:RoleHost)" ($script:RoleHost -match '^\d+\.\d+\.\d+\.\d+$')
    Check "the container publishes no host port (found $ports)" ($ports -in '{}', 'null')
    Check 'the cluster is fresh: it holds no real-development `orqentra` database' `
        ((OwnerSql "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0')
    Check "the cluster holds no $Role role before the run" `
        ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname LIKE 'orqentra_validate%'") -eq '0')
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    Write-Host ''
    Write-Host "=== 2. F2a fence owner, then Flyway V001 -> V$TargetVer (V042 deliberately NOT yet applied) ===" -ForegroundColor Cyan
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
    Check 'V042 is NOT yet applied (first stage)' ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version = '042'") -eq '0')

    Write-Host ''
    Write-Host '=== 3. Two-tenant fixture (owner) ===' -ForegroundColor Cyan

    # Declarations are spelled inline, each VALID for its adapter: this file is a gated connector fixture
    # (EventTypeDeclarationPreflightTests), so every seeded row must hold a declaration enforcement would accept.
    $seed = OwnerStdin @"
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgA','Validate Org A','validate-org-a','eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgB','Validate Org B','validate-org-b','eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions, ues_mapping, enabled) VALUES
  ('$ConnA1','$OrgA','erp','odoo','vault://validate-harness/a1','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), '{"_harness":"a1"}', true),
  ('$ConnA2','$OrgA','erp','dynamics365_business_central','vault://validate-harness/a2','polling',
    jsonb_build_array(jsonb_build_object('event_type','sales_order_upserted','default_category','commercial','default_subcategory','sales_order','default_severity','info'), jsonb_build_object('event_type','inventory_ledger_entry_upserted','default_category','inventory','default_subcategory','item_ledger_entry','default_severity','info')), '{}', false),
  ('$ConnB1','$OrgB','erp','odoo','vault://validate-harness/b1','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), '{"_harness":"b1"}', true);
"@
    Check 'fixture seeded' ($seed.ExitCode -eq 0)
    $fixtureSql = "SELECT md5(string_agg(to_jsonb(c)::text, ',' ORDER BY id)) FROM connectors c"
    $historySql = "SELECT md5(string_agg(to_jsonb(h)::text, ',' ORDER BY connector_id, fence_generation)) FROM $History h"

    Write-Host ''
    Write-Host '=== 4. The script refuses a role that does not exist, and never creates one ===' -ForegroundColor Cyan

    # (Not "$missing": PowerShell variable names are case-insensitive, and $Missing is the absent-connector id.)
    $noRole = OwnerStdin (Get-Content -LiteralPath $GrantFile -Raw)
    Check 'missing role is refused' (($noRole.ExitCode -ne 0) -and ($noRole.Output -match 'does not exist'))
    Check 'the script created no role' ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname = '$Role'") -eq '0')

    Write-Host ''
    Write-Host "=== 5. Operator step: CREATE ROLE $Role, then the committed grant script ===" -ForegroundColor Cyan

    $create = OwnerStdin "CREATE ROLE $Role LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$RolePw';"
    Check "$Role created out-of-band in the disposable cluster" ($create.ExitCode -eq 0)

    # V041: the F5 grant script must REFUSE before changing anything - even with the old E1 grant in place.
    OwnerStdin "GRANT CONNECT ON DATABASE $Db TO $Role; GRANT USAGE ON SCHEMA public TO $Role; GRANT SELECT (id, organization_id, source_system, event_type_definitions) ON public.connectors TO $Role;" | Out-Null
    $e1Snapshot = OwnerSql $PrivilegeSnapshotSql
    $onV041 = OwnerStdin (Get-Content -LiteralPath $GrantFile -Raw)
    Check 'V041: the F5 grant script REFUSES (the declaration history does not exist), naming V042' `
        (($onV041.ExitCode -ne 0) -and ($onV041.Output -match 'connector_event_type_declaration_generations does not exist') -and ($onV041.Output -match 'Apply V042'))
    Check 'V041: the refusal changed NOTHING (the prior E1 grant is untouched, no partial F5 authority)' ((OwnerSql $PrivilegeSnapshotSql) -eq $e1Snapshot)

    Write-Host ''
    Write-Host '=== 5b. Flyway -> V042, then the F5 grant over the OLD E1 grant ===' -ForegroundColor Cyan
    $env:FLYWAY_PASSWORD = $OwnerPw
    $flyway2 = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network,
                 '-v', "$RepoRoot\migrations\postgresql:/flyway/sql:ro", 'flyway/flyway:10',
                 "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner", '-connectRetries=10', '-target=042', 'migrate')
    $flywayOut2 = & docker @flyway2 2>&1 | ForEach-Object { "$_" } | Out-String
    $env:FLYWAY_PASSWORD = $null
    Check 'Flyway V042 applied without error' ($flywayOut2 -notmatch '(?m)^ERROR')
    Check 'disposable head is V042 (no V043)' ((OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '042')
    Check 'V042 backfilled generation 1 for the three fixture connectors' `
        ((OwnerSql "SELECT count(*) FROM $History WHERE fence_generation = 1 AND superseded_at IS NULL AND connector_id IN ('$ConnA1', '$ConnA2', '$ConnB1')") -eq '3')
    Check 'the OLD E1 grant is still in place before the F5 run (current declaration readable)' `
        ((OwnerSql "SELECT has_column_privilege('$Role', 'public.connectors', 'event_type_definitions', 'SELECT')::text") -eq 'true')
    $grant = OwnerStdin (Get-Content -LiteralPath $GrantFile -Raw)
    Check 'committed grant script accepted the compliant role on V042' ($grant.ExitCode -eq 0 -and $grant.Output -notmatch 'Refusing to grant')
    if ($grant.ExitCode -ne 0) { Write-Host $grant.Output }
    Check 'the OLD E1 current-declaration grant was REVOKED by the F5 run' `
        ((OwnerSql "SELECT has_column_privilege('$Role', 'public.connectors', 'event_type_definitions', 'SELECT')::text") -eq 'false')
    $approvedSnapshot = OwnerSql $PrivilegeSnapshotSql

    # A superseded generation for the own-tenant read below: A1 sale_order_created -> invoice_paid (a removal), so V042
    # supersedes G1 and opens G2. jsonb_set, not a declaration literal: this fixture's declarations stay the seeded ones.
    OwnerSql "UPDATE connectors SET event_type_definitions = jsonb_set(event_type_definitions, '{0,event_type}', to_jsonb('invoice_paid'::text)) WHERE id = '$ConnA1'" | Out-Null
    Check 'A1 advanced to generation 2 through V042 (G1 superseded)' `
        ((OwnerSql "SELECT string_agg(fence_generation || ':' || (superseded_at IS NOT NULL)::text, ',' ORDER BY fence_generation) FROM $History WHERE connector_id = '$ConnA1'") -eq '1:true,2:false')
    $fixtureAfterAdvance = OwnerSql $fixtureSql
    $historyBefore = OwnerSql $historySql

    # Probes that change the cluster are injected here: after the grant, before every proof.
    switch ($Probe) {
        'disable-rls'           { OwnerSql 'ALTER TABLE connectors DISABLE ROW LEVEL SECURITY' | Out-Null }
        'no-force-rls'          { OwnerSql 'ALTER TABLE connectors NO FORCE ROW LEVEL SECURITY' | Out-Null }
        'permissive-policy'     { OwnerSql 'CREATE POLICY harness_probe_open ON connectors AS PERMISSIVE FOR SELECT USING (true)' | Out-Null }
        'bypassrls-after-grant' { OwnerSql "ALTER ROLE $Role BYPASSRLS" | Out-Null }
        'history-no-force-rls'  { OwnerSql "ALTER TABLE $History NO FORCE ROW LEVEL SECURITY" | Out-Null }
        'history-permissive'    { OwnerSql "CREATE POLICY harness_probe_open ON $History AS PERMISSIVE FOR SELECT USING (true)" | Out-Null }
    }

    Write-Host ''
    Write-Host '=== 6. RLS model on connectors ===' -ForegroundColor Cyan

    $rls = OwnerSql "SELECT relrowsecurity::text || '|' || relforcerowsecurity::text FROM pg_class WHERE oid = 'public.connectors'::regclass"
    Check "connectors RLS ENABLED and FORCED (found $rls)" ($rls -eq 'true|true')
    $policies = OwnerSql "SELECT string_agg(policyname || ':' || cmd || ':' || permissive, ',' ORDER BY policyname) FROM pg_policies WHERE schemaname = 'public' AND tablename = 'connectors'"
    Check "connectors has exactly the tenant_isolation policy (found $policies)" ($policies -eq 'tenant_isolation:ALL:PERMISSIVE')
    $hrls = OwnerSql "SELECT relrowsecurity::text || '|' || relforcerowsecurity::text FROM pg_class WHERE oid = 'public.$History'::regclass"
    Check "declaration history RLS ENABLED and FORCED (found $hrls)" ($hrls -eq 'true|true')
    $hpolicies = OwnerSql "SELECT string_agg(policyname || ':' || cmd || ':' || permissive, ',' ORDER BY policyname) FROM pg_policies WHERE schemaname = 'public' AND tablename = '$History'"
    Check "declaration history has exactly the tenant_isolation policy (found $hpolicies)" ($hpolicies -eq 'tenant_isolation:ALL:PERMISSIVE')

    Write-Host ''
    Write-Host '=== 7. Role posture (catalog) ===' -ForegroundColor Cyan

    $posture = OwnerSql "SELECT rolcanlogin::text||'|'||rolsuper::text||'|'||rolcreatedb::text||'|'||rolcreaterole::text||'|'||rolreplication::text||'|'||rolbypassrls::text||'|'||rolinherit::text FROM pg_roles WHERE rolname = '$Role'"
    Check "LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT (found $posture)" `
        ($posture -eq 'true|false|false|false|false|false|false')
    Check 'zero role memberships' `
        ((OwnerSql "SELECT count(*) FROM pg_auth_members m JOIN pg_roles r ON r.oid = m.member WHERE r.rolname = '$Role'") -eq '0')
    $owns = OwnerSql @"
SELECT (SELECT count(*) FROM pg_class     WHERE relowner = (SELECT oid FROM pg_roles WHERE rolname = '$Role'))
     + (SELECT count(*) FROM pg_namespace WHERE nspowner = (SELECT oid FROM pg_roles WHERE rolname = '$Role'))
     + (SELECT count(*) FROM pg_proc      WHERE proowner = (SELECT oid FROM pg_roles WHERE rolname = '$Role'))
     + (SELECT count(*) FROM pg_database  WHERE datdba   = (SELECT oid FROM pg_roles WHERE rolname = '$Role'))
"@
    Check 'owns no relation, schema, function or database' ($owns -eq '0')
    $colPrivs = OwnerSql $ColPrivsSql
    Check "catalog: exactly 3 connectors + 4 history columns, SELECT only (found $colPrivs)" ($colPrivs -eq $F5Columns)
    Check 'catalog: the current declaration and the current generation are NOT readable' `
        ((OwnerSql "SELECT has_column_privilege('$Role', 'public.connectors', 'event_type_definitions', 'SELECT')::text || has_column_privilege('$Role', 'public.connectors', 'event_type_fence_generation', 'SELECT')::text") -eq 'falsefalse')
    Check 'catalog: no table-level grant anywhere' `
        ((OwnerSql "SELECT count(*) FROM information_schema.role_table_grants WHERE grantee = '$Role'") -eq '0')
    Check 'catalog: no table-level SELECT on connectors or the history (effective)' `
        ((OwnerSql "SELECT has_table_privilege('$Role', 'public.connectors', 'SELECT')::text || has_table_privilege('$Role', 'public.$History', 'SELECT')::text") -eq 'falsefalse')
    Check 'catalog: CONNECT on the database, USAGE on public, no CREATE on public' `
        ((OwnerSql "SELECT has_database_privilege('$Role', current_database(), 'CONNECT')::text || has_schema_privilege('$Role', 'public', 'USAGE')::text || has_schema_privilege('$Role', 'public', 'CREATE')::text") -eq 'truetruefalse')
    # A trigger-returning function cannot be invoked outside a trigger (proved executed in section 8), so the
    # catalog question is about CALLABLE definer functions.
    $definer = OwnerSql "SELECT coalesce(string_agg(p.proname, ',' ORDER BY p.proname), '') FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'public' AND p.prosecdef AND p.prorettype <> 'trigger'::regtype AND has_function_privilege('$Role', p.oid, 'EXECUTE')"
    Check "no EXECUTE on any callable SECURITY DEFINER function in public (found '$definer')" ($definer -eq '')

    Write-Host ''
    Write-Host "=== 8. Direct login as $Role ===" -ForegroundColor Cyan

    $who = AsRole "SELECT 'who=' || session_user || '|' || current_user || '|' || r.rolsuper || '|' || r.rolbypassrls FROM pg_roles r WHERE r.rolname = current_user;"
    Check "session_user = current_user = $Role, NOSUPERUSER, NOBYPASSRLS (found $(Lines $who 'who='))" `
        ((Lines $who 'who=') -eq "$Role|$Role|false|false")
    $auth = OwnerSql "SELECT count(*) FROM pg_hba_file_rules WHERE type = 'host' AND address = 'all' AND auth_method = 'scram-sha-256'"
    Check "the role's address is governed by the scram-sha-256 'host all all all' rule (found $auth)" ($auth -eq '1')
    $wrong = AsRole "SELECT 'who=' || session_user;" -Password ('wrong-' + [guid]::NewGuid().ToString('N'))
    Check 'a wrong password is refused (a real password login, not trust)' `
        (($wrong.ExitCode -ne 0) -and ($wrong.Output -match 'password authentication failed'))
    $escalate = AsRole "SET ROLE $Owner;"
    Check 'SET ROLE to the owner is refused' ($escalate.Output -match 'permission denied')
    $resolver = AsRole "SELECT 'leak=' || coalesce(resolve_refresh_selector_organization('x')::text, 'null');"
    Check 'executed: the V033 SECURITY DEFINER resolver is refused' `
        (($resolver.Output -match 'permission denied for function') -and -not (Lines $resolver 'leak='))
    $trigger = AsRole "SELECT refresh_token_tenant_index_sync();"
    Check 'executed: the V033 SECURITY DEFINER trigger function cannot be called directly' `
        ($trigger.Output -match 'trigger functions can only be called as triggers')

    Write-Host ''
    Write-Host '=== 9. Tenant isolation (executed) ===' -ForegroundColor Cyan

    # The positive reads come FIRST: without them every isolation assertion could pass on a role that can
    # read nothing at all.
    $g1Decl = '[{"event_type": "sale_order_created", "default_category": "commercial", "default_severity": "info", "default_subcategory": "sales"}]'
    $g2Decl = '[{"event_type": "invoice_paid", "default_category": "commercial", "default_severity": "info", "default_subcategory": "sales"}]'
    $ownA = Lookup $OrgA $ConnA1 '2'
    Check 'own tenant, CURRENT generation: the lookup reads the org-A connector and its G2 declaration' `
        ((Lines $ownA 'row=') -eq "$ConnA1|$OrgA|odoo|$g2Decl")
    Check 'own tenant: the lookup transaction is READ ONLY' ((Lines $ownA 'ro=') -eq 'on')
    $supA = Lookup $OrgA $ConnA1 '1'
    Check 'own tenant, SUPERSEDED generation: G1 is still readable, with its own declaration' `
        ((Lines $supA 'row=') -eq "$ConnA1|$OrgA|odoo|$g1Decl")
    $unkA = Lookup $OrgA $ConnA1 '9223372036854775807'
    Check 'own tenant, UNKNOWN generation: the connector row with no history declaration' `
        ((Lines $unkA 'row=') -eq "$ConnA1|$OrgA|odoo|<no-generation>")
    $ownB = Lookup $OrgB $ConnB1
    Check 'own tenant: the lookup reads the org-B connector and its G1' ((Lines $ownB 'row=') -eq "$ConnB1|$OrgB|odoo|$g1Decl")

    $listA = AsRole @"
BEGIN READ ONLY;
$(TenantContext $OrgA)
SELECT 'id=' || id FROM connectors ORDER BY id;
COMMIT;
"@
    Check "RLS alone (no predicate): org-A context lists exactly org A's connectors (found $((Lines $listA 'id=') -join ','))" `
        ((@(Lines $listA 'id=') -join ',') -eq "$ConnA1,$ConnA2")

    $listHistA = AsRole @"
BEGIN READ ONLY;
$(TenantContext $OrgA)
SELECT 'h=' || connector_id || ':' || fence_generation FROM $History ORDER BY connector_id, fence_generation;
COMMIT;
"@
    Check "RLS alone: org-A context lists exactly org A's history rows, superseded included (found $((Lines $listHistA 'h=') -join ','))" `
        ((@(Lines $listHistA 'h=') -join ',') -eq "${ConnA1}:1,${ConnA1}:2,${ConnA2}:1")

    $noCtx = AsRole "SELECT 'n=' || count(id) FROM connectors;"
    Check "no tenant context: zero rows (found $(Lines $noCtx 'n='))" ((Lines $noCtx 'n=') -eq '0')
    $noCtxH = AsRole "SELECT 'n=' || count(fence_generation) FROM $History;"
    Check "no tenant context: zero history rows (found $(Lines $noCtxH 'n='))" ((Lines $noCtxH 'n=') -eq '0')
    $emptyCtx = AsRole "SELECT set_config('app.current_organization_id', '', false) IS NULL; SELECT 'n=' || count(id) FROM connectors;"
    Check "empty tenant context: zero rows (found $(Lines $emptyCtx 'n='))" ((Lines $emptyCtx 'n=') -eq '0')
    $badCtx = AsRole "SELECT set_config('app.current_organization_id', 'not-a-uuid', false) IS NULL; SELECT 'n=' || count(id) FROM connectors;"
    Check 'malformed tenant context fails closed (22P02, no rows)' `
        (($badCtx.Output -match 'invalid input syntax for type uuid') -and -not (Lines $badCtx 'n='))

    $foreign     = Lookup $OrgA $ConnB1                   # org-B connector, org-A context and predicate
    $foreignH    = AsRole @"
BEGIN READ ONLY;
$(TenantContext $OrgA)
SELECT 'row=' || connector_id FROM $History WHERE connector_id = '$ConnB1' AND organization_id = '$OrgB';
COMMIT;
"@
    Check 'foreign tenant: an org-B history row is invisible under org-A context, even named explicitly' `
        (($foreignH.ExitCode -eq 0) -and -not (Lines $foreignH 'row='))
    $foreignGen  = Lookup $OrgA $ConnB1 '2'                # a generation org B does NOT have
    Check 'no generation oracle: a foreign connector at an existing and a non-existing generation answer identically' `
        (($foreign.Output -eq $foreignGen.Output) -and ($foreign.ExitCode -eq $foreignGen.ExitCode))
    $crossPred   = AsRole @"
BEGIN READ ONLY;
$(TenantContext $OrgA)
SELECT 'row=' || id FROM connectors WHERE id = '$ConnB1' AND organization_id = '$OrgB';
COMMIT;
"@
    $absent      = Lookup $OrgA $Missing
    Check 'foreign tenant: an org-B connector is invisible to the org-A lookup' `
        (($foreign.ExitCode -eq 0) -and -not (Lines $foreign 'row='))
    Check 'foreign tenant: naming org B in the predicate under org-A context still returns nothing' `
        (($crossPred.ExitCode -eq 0) -and -not (Lines $crossPred 'row='))
    $same = ($foreign.Output -eq $absent.Output) -and ($foreign.ExitCode -eq $absent.ExitCode) -and ($absent.ExitCode -eq 0)
    Check 'missing and foreign are indistinguishable (identical output, no error)' $same
    if (-not $same) { Write-Host "    foreign[$($foreign.ExitCode)]: $($foreign.Output)"; Write-Host "    missing[$($absent.ExitCode)]: $($absent.Output)" }

    Write-Host ''
    Write-Host '=== 10. Tenant-context lifetime on one session (a pooled connection) ===' -ForegroundColor Cyan

    foreach ($end in 'COMMIT', 'ROLLBACK') {
        $life = AsRole @"
BEGIN READ ONLY;
$(TenantContext $OrgA)
SELECT 'inside=' || count(id) FROM connectors;
$end;
SELECT 'after_ctx=' || coalesce(nullif(current_setting('app.current_organization_id', true), ''), '<unset>');
SELECT 'after_n=' || count(id) FROM connectors;
"@
        Check "$end ends the context: 2 rows inside, context unset and zero rows after (found $(Lines $life 'inside=')/$(Lines $life 'after_ctx=')/$(Lines $life 'after_n='))" `
            (((Lines $life 'inside=') -eq '2') -and ((Lines $life 'after_ctx=') -eq '<unset>') -and ((Lines $life 'after_n=') -eq '0'))
    }

    # Control: the check above is not vacuous - a SESSION-level context DOES outlive its transaction.
    $leak = AsRole @"
BEGIN READ ONLY;
SELECT set_config('app.current_organization_id', '$OrgA', false) IS NULL;
COMMIT;
SELECT 'after_n=' || count(id) FROM connectors;
"@
    Check 'control: a session-level context leaks into the next transaction (so the lifetime check can fail)' `
        ((Lines $leak 'after_n=') -eq '2')

    Write-Host ''
    Write-Host '=== 11. Column security (executed) ===' -ForegroundColor Cyan

    $cols = AsRole @"
BEGIN READ ONLY;
$(TenantContext $OrgA)
SELECT 'cols=' || id || '|' || organization_id || '|' || source_system
  FROM connectors WHERE id = '$ConnA1' AND organization_id = '$OrgA';
SELECT 'hcols=' || organization_id || '|' || connector_id || '|' || fence_generation || '|' || jsonb_array_length(event_type_definitions)
  FROM $History WHERE connector_id = '$ConnA1' AND fence_generation = 1;
COMMIT;
"@
    Check 'the three approved connectors columns are readable together' ((Lines $cols 'cols=') -eq "$ConnA1|$OrgA|odoo")
    Check 'the four approved history columns are readable together' ((Lines $cols 'hcols=') -eq "$OrgA|$ConnA1|1|1")

    foreach ($c in 'event_type_definitions', 'event_type_fence_generation', 'credential_ref', 'configuration', 'ues_mapping') {
        $r = AsRole "SELECT set_config('app.current_organization_id', '$OrgA', false) IS NULL; SELECT 'leak=' || $c::text FROM connectors;"
        Check "SELECT $c is refused (42501)" (($r.Output -match 'permission denied for table connectors') -and -not (Lines $r 'leak='))
    }
    $star = AsRole "SELECT set_config('app.current_organization_id', '$OrgA', false) IS NULL; SELECT * FROM connectors;"
    Check 'SELECT * is refused' (($star.ExitCode -ne 0) -and ($star.Output -match 'permission denied for table connectors'))
    $whole = AsRole "SELECT set_config('app.current_organization_id', '$OrgA', false) IS NULL; SELECT 'leak=' || c::text FROM connectors c;"
    Check 'a whole-row reference is refused' (($whole.Output -match 'permission denied') -and -not (Lines $whole 'leak='))
    foreach ($c in 'declaration_sha256', 'opened_at', 'superseded_at') {
        $r = AsRole "SELECT set_config('app.current_organization_id', '$OrgA', false) IS NULL; SELECT 'leak=' || $c::text FROM $History;"
        Check "SELECT history.$c is refused (42501)" (($r.Output -match "permission denied for table $History") -and -not (Lines $r 'leak='))
    }
    $hstar = AsRole "SELECT set_config('app.current_organization_id', '$OrgA', false) IS NULL; SELECT * FROM $History;"
    Check 'SELECT * on the history is refused' (($hstar.ExitCode -ne 0) -and ($hstar.Output -match "permission denied for table $History"))

    $others = @((OwnerSql "SELECT string_agg(quote_ident(attname), ',' ORDER BY attnum) FROM pg_attribute WHERE attrelid = 'public.connectors'::regclass AND attnum > 0 AND NOT attisdropped AND attname NOT IN ('id','organization_id','source_system')") -split ',')
    $sweep = AsRole ((@("SELECT set_config('app.current_organization_id', '$OrgA', false) IS NULL;") +
                      ($others | ForEach-Object { "SELECT 'leak=' || ($_)::text FROM connectors LIMIT 1;" })) -join "`n") -StopOnError $false
    $denied = ([regex]::Matches($sweep.Output, 'permission denied for table connectors')).Count
    Check "every other connectors column ($($others.Count)) is refused individually (denied $denied)" `
        (($others.Count -ge 10) -and ($denied -eq $others.Count) -and -not (Lines $sweep 'leak='))

    Write-Host ''
    Write-Host '=== 12. Every other relation is unreadable (executed) ===' -ForegroundColor Cyan

    $rels = @((OwnerSql "SELECT string_agg('public.' || quote_ident(c.relname), ',' ORDER BY c.relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND c.relkind IN ('r','p','v','m') AND c.relname NOT IN ('connectors', '$History')") -split ',')
    $relSweep = AsRole (($rels | ForEach-Object { "SELECT 'leak=1' FROM $_ LIMIT 1;" }) -join "`n") -StopOnError $false
    $relDenied = ([regex]::Matches($relSweep.Output, 'permission denied for')).Count
    Check "every other relation in public ($($rels.Count)) refuses SELECT (denied $relDenied)" `
        (($rels.Count -ge 20) -and ($relDenied -eq $rels.Count) -and -not (Lines $relSweep 'leak='))

    Write-Host ''
    Write-Host '=== 13. Writes are refused (executed) ===' -ForegroundColor Cyan

    $ctxA = "SELECT set_config('app.current_organization_id', '$OrgA', false) IS NULL;"
    $writes = [ordered]@{
        'INSERT'   = "$ctxA INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode) VALUES ('$Missing', '$OrgA', 'erp', 'odoo', 'vault://x', 'polling');"
        'UPDATE'   = "$ctxA UPDATE connectors SET enabled = false WHERE id = '$ConnA1';"
        'DELETE'   = "$ctxA DELETE FROM connectors WHERE id = '$ConnA1';"
        'TRUNCATE' = 'TRUNCATE connectors;'
        'history INSERT'   = "$ctxA INSERT INTO $History (organization_id, connector_id, fence_generation, event_type_definitions, declaration_sha256, opened_at) SELECT organization_id, connector_id, 99, event_type_definitions, declaration_sha256, opened_at FROM $History LIMIT 1;"
        'history UPDATE'   = "$ctxA UPDATE $History SET event_type_definitions = event_type_definitions WHERE connector_id = '$ConnA1';"
        'history DELETE'   = "$ctxA DELETE FROM $History WHERE connector_id = '$ConnA1';"
        'history TRUNCATE' = "TRUNCATE $History;"
    }
    foreach ($w in $writes.GetEnumerator()) {
        $r = AsRole $w.Value
        $ok = ($r.ExitCode -ne 0) -and ($r.Output -match 'permission denied')
        Check "$($w.Key) on connectors is refused (42501)" $ok
        if (-not $ok) { Write-Host "    [$($r.ExitCode)] $($r.Output)" }
    }
    Check 'the fixture is byte-identical after every refused write' ((OwnerSql $fixtureSql) -eq $fixtureAfterAdvance)
    Check 'the history is byte-identical after every refused write' ((OwnerSql $historySql) -eq $historyBefore)

    Write-Host ''
    Write-Host '=== 14. Idempotent replay ===' -ForegroundColor Cyan

    $replay = OwnerStdin (Get-Content -LiteralPath $GrantFile -Raw)
    Check 'second run of the grant script succeeds' ($replay.ExitCode -eq 0)
    Check 'privilege snapshot is identical after replay' ((OwnerSql $PrivilegeSnapshotSql) -eq $approvedSnapshot)

    Write-Host ''
    Write-Host '=== 15. Drift normalization: a re-run removes accumulated widening ===' -ForegroundColor Cyan

    $drift = OwnerStdin @"
GRANT SELECT ON public.connectors TO $Role;
GRANT UPDATE ON public.connectors TO $Role;
GRANT SELECT (credential_ref, configuration, ues_mapping) ON public.connectors TO $Role;
GRANT INSERT (source_system) ON public.connectors TO $Role;
GRANT REFERENCES (id) ON public.connectors TO $Role;
GRANT SELECT ON public.users TO $Role;
GRANT SELECT (id) ON public.organizations TO $Role;
GRANT CREATE ON SCHEMA public TO $Role;
GRANT USAGE ON SEQUENCE public.odoo_sync_run_models_id_seq TO $Role;
GRANT SELECT (event_type_definitions, event_type_fence_generation) ON public.connectors TO $Role;
GRANT SELECT ON public.$History TO $Role;
GRANT INSERT, UPDATE, DELETE ON public.$History TO $Role;
GRANT SELECT (declaration_sha256, superseded_at) ON public.$History TO $Role;
"@
    Check 'drift applied (table SELECT, UPDATE, forbidden columns, E1 + current-generation columns, history table/write/hash, column INSERT/REFERENCES, other tables, CREATE, sequence)' ($drift.ExitCode -eq 0)
    $widened = OwnerSql "SELECT has_table_privilege('$Role','public.connectors','SELECT')::text || has_column_privilege('$Role','public.connectors','credential_ref','SELECT')::text || has_table_privilege('$Role','public.users','SELECT')::text"
    Check "drift is real before the re-run (found $widened)" ($widened -eq 'truetruetrue')
    $renorm = OwnerStdin (Get-Content -LiteralPath $GrantFile -Raw)
    Check 're-run of the grant script succeeds' ($renorm.ExitCode -eq 0)
    Check 'privilege snapshot is back to exactly the approved matrix' ((OwnerSql $PrivilegeSnapshotSql) -eq $approvedSnapshot)
    $afterDrift = AsRole "SELECT set_config('app.current_organization_id', '$OrgA', false) IS NULL; SELECT 'leak=' || credential_ref FROM connectors;"
    Check 'executed: credential_ref is refused again after normalization' `
        (($afterDrift.Output -match 'permission denied') -and -not (Lines $afterDrift 'leak='))
    $afterDriftH = AsRole "SELECT set_config('app.current_organization_id', '$OrgA', false) IS NULL; SELECT 'leak=' || declaration_sha256 FROM $History;"
    Check 'executed: the history hash is refused again after normalization' `
        (($afterDriftH.Output -match 'permission denied') -and -not (Lines $afterDriftH 'leak='))
    Check 'catalog: exactly the F5 columns after normalization' ((OwnerSql $ColPrivsSql) -eq $F5Columns)

    Write-Host ''
    Write-Host '=== 16. Fail-closed refusal matrix (the literal role, re-created per case) ===' -ForegroundColor Cyan

    OwnerStdin "CREATE ROLE $Parent NOLOGIN NOSUPERUSER NOBYPASSRLS; GRANT SELECT ON public.users TO $Parent;" | Out-Null

    $base = 'LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT'
    # Each entry is a COMPLETE attribute list with one attribute flipped: PostgreSQL takes the last
    # occurrence of a repeated option, so a shared suffix would cancel the very defect under test.
    $defects = @(
        @{ Name = 'superuser';   Attrs = $base.Replace('NOSUPERUSER', 'SUPERUSER');     Setup = '';                              Expect = 'NOSUPERUSER' },
        @{ Name = 'bypassrls';   Attrs = $base.Replace('NOBYPASSRLS', 'BYPASSRLS');     Setup = '';                              Expect = 'NOBYPASSRLS' },
        @{ Name = 'replication'; Attrs = $base.Replace('NOREPLICATION', 'REPLICATION'); Setup = '';                              Expect = 'NOREPLICATION' },
        @{ Name = 'createdb';    Attrs = $base.Replace('NOCREATEDB', 'CREATEDB');       Setup = '';                              Expect = 'NOCREATEDB' },
        @{ Name = 'createrole';  Attrs = $base.Replace('NOCREATEROLE', 'CREATEROLE');   Setup = '';                              Expect = 'NOCREATEROLE' },
        @{ Name = 'inherit';     Attrs = $base.Replace('NOINHERIT', 'INHERIT');         Setup = '';                              Expect = 'NOINHERIT' },
        @{ Name = 'nologin';     Attrs = $base.Replace('LOGIN NOSUPERUSER', 'NOLOGIN NOSUPERUSER'); Setup = '';                  Expect = 'violates LOGIN' },
        @{ Name = 'membership';  Attrs = $base;  Setup = "GRANT $Parent TO $Role;";                                               Expect = 'member of another role' },
        @{ Name = 'owns-table';  Attrs = $base;  Setup = "CREATE TABLE public.harness_owned (x int); ALTER TABLE public.harness_owned OWNER TO $Role;"; Expect = 'owns one or more tables' },
        @{ Name = 'owns-schema'; Attrs = $base;  Setup = "CREATE SCHEMA harness_owned_schema AUTHORIZATION $Role;";               Expect = 'owns a schema' },
        @{ Name = 'public-widened'; Attrs = $base; Setup = 'GRANT SELECT ON public.users TO PUBLIC;';                             Expect = 'unexpected table privileges: users' }
    )

    foreach ($d in $defects) {
        OwnerStdin "DROP TABLE IF EXISTS public.harness_owned; DROP SCHEMA IF EXISTS harness_owned_schema; DROP OWNED BY $Role; DROP ROLE IF EXISTS $Role;" | Out-Null
        $mk = OwnerStdin "CREATE ROLE $Role $($d.Attrs); $($d.Setup)"
        Check "defect '$($d.Name)': role prepared" ($mk.ExitCode -eq 0)

        $r = OwnerStdin (Get-Content -LiteralPath $GrantFile -Raw)
        Check "defect '$($d.Name)' is refused, naming '$($d.Expect)'" (($r.ExitCode -ne 0) -and ($r.Output -match [regex]::Escape($d.Expect)))

        # (harness_owned is excluded: an owner's inherent rights on the case's own table are not a grant.)
        # The refusal must leave NOTHING behind - including the post-grant case, whose GRANTs already ran
        # inside the script's one transaction. The ACL is read directly: a superuser "has" every privilege.
        $landed = OwnerSql "SELECT (SELECT count(*) FROM information_schema.column_privileges WHERE grantee = '$Role' AND table_name <> 'harness_owned') + (SELECT count(*) FROM information_schema.role_table_grants WHERE grantee = '$Role' AND table_name <> 'harness_owned') + (SELECT count(*) FROM pg_namespace WHERE nspname = 'public' AND array_to_string(nspacl, ',') LIKE '%$Role=%')"
        Check "defect '$($d.Name)': no privilege landed (found $landed)" ($landed -eq '0')

        if ($d.Name -eq 'membership')     { OwnerSql "REVOKE $Parent FROM $Role" | Out-Null }
        if ($d.Name -eq 'public-widened') { OwnerSql 'REVOKE SELECT ON public.users FROM PUBLIC' | Out-Null }
    }
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan

    Remove-Disposable
    $left = & docker ps -aq --filter "label=$Label" 2>$null
    Check 'disposable container removed' (-not $left)
    Check 'grant script bytes unchanged by the run' `
        ((-not $GrantSha) -or ((Get-FileHash -LiteralPath $GrantFile -Algorithm SHA256).Hash.ToLowerInvariant() -eq $GrantSha))

    foreach ($v in 'PGPASSWORD', 'FLYWAY_PASSWORD', 'POSTGRES_PASSWORD') { Remove-Item "Env:$v" -ErrorAction SilentlyContinue }
    $OwnerPw = $null; $RolePw = $null

    Write-Host ''
    if ($script:Failures -eq 0) {
        Write-Host "ALL $($script:Checks) CHECKS PASSED (probe: $Probe)" -ForegroundColor Green
    } else {
        Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED (probe: $Probe)" -ForegroundColor Red
    }
}

exit ([int]($script:Failures -gt 0))
