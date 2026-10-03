<#
.SYNOPSIS
    Connector Scheduler Identity SI-1 — DISPOSABLE real-PostgreSQL proof of the scheduler database authority:
    infra/docker/postgres/operator/orqentra_scheduler_bootstrap.sql, migrations/postgresql/V043__scheduler_enumeration_policy.sql
    and infra/docker/postgres/operator/orqentra_scheduler_grants.sql.
.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. A labelled postgres:16-alpine container on its own network (no published port),
    per-run passwords (never printed), every statement through `docker exec` into that container, removed afterwards.

    PROVES, in order:
      A. no scheduler role -> V043 is REFUSED by Flyway; the database stays at V042 and no policy exists;
      B. a privileged / wrong role (SUPERUSER, BYPASSRLS, CREATEDB, CREATEROLE, REPLICATION, INHERIT, NOLOGIN, a
         membership either way, an owned object) -> V043 REFUSED, nothing created; V043 run as a non-owner is refused;
      C. the committed bootstrap creates the exact role (idempotent; dangerous drift refused; INHERIT normalized; a
         password tolerated); the grant script refuses before V043; Flyway applies exactly V043, once;
      D. the grant script normalizes the exact four-column posture; E. bootstrap + grants re-run idempotently;
      F. as the literal orqentra_scheduler LOGIN (scram, container network): the four columns of EVERY organization's
         connectors are readable with and without tenant context; every other connector column, SELECT *, every other
         table, every write, schema CREATE and SET ROLE are DENIED;
      G. orqentra_api / orqentra_ingest / orqentra_validate (their committed grant scripts) see exactly what they saw
         before V043; the API cannot fleet-enumerate, cannot SET ROLE to the scheduler and holds no membership;
      H. the policy catalog shape is exact and tenant_isolation is byte-identical to before V043;
      I. policy, grant and role mutations are each caught (the grant script refuses or normalizes; the bootstrap
         refuses), and each is restored.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Continue'
$RepoRoot   = Split-Path -Parent $PSScriptRoot
$Container  = 'orqentra-scheduler-authority-disposable'
$Network    = 'orqentra-scheduler-authority-net'
$Label      = 'orqentra.harness=scheduler-authority'
$Owner      = 'orqentra_dev'
$Db         = 'orqentra_scheduler_authority_test'
$Role       = 'orqentra_scheduler'
$DevPg      = 'orqentra-postgres'
$Operator   = Join-Path $RepoRoot 'infra\docker\postgres\operator'
$Bootstrap  = Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'
$Grants     = Join-Path $Operator 'orqentra_scheduler_grants.sql'
$FenceBoot  = Join-Path $Operator 'orqentra_event_type_fence_grants.sql'
$V043       = Join-Path $RepoRoot 'migrations\postgresql\V043__scheduler_enumeration_policy.sql'
$V042Sha    = '5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225'
$InitDir    = Join-Path $RepoRoot 'infra\docker\postgres\init'
if ($Container -eq $DevPg -or $Db -notmatch '_test$' -or $Container -notmatch 'disposable$') {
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

function NewPw { 'p' + [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N').Substring(0, 8) }
$OwnerPw = NewPw; $SchedPw = NewPw; $ApiPw = NewPw; $IngestPw = NewPw; $ValidatePw = NewPw

function OwnerSql {
    param([string]$Statement)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', $Statement)
    $out = (& docker @a 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:PGPASSWORD = $null
    return $out
}
function OwnerStdin {
    param([string]$Sql)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = @($Sql | & docker @a 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = ($out -join "`n"); ExitCode = $code }
}
# A DIRECT login over the container's network address (scram) - never the trusted loopback.
function RoleSql {
    param([string]$Login, [string]$Password, [string]$Statement)
    $env:PGPASSWORD = $Password
    $a = @('exec', '-e', 'PGPASSWORD', $Container, 'psql', '-h', $Container, '-U', $Login, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', $Statement)
    $out = @(& docker @a 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Out = (($out -join "`n").Trim()); Code = $code }
}
function RoleStdin {
    param([string]$Login, [string]$Password, [string]$Sql)
    $env:PGPASSWORD = $Password
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', $Container, '-U', $Login, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = @($Sql | & docker @a 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = ($out -join "`n"); ExitCode = $code }
}
function Flyway {
    param([string]$Target)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $args2 = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "$RepoRoot\migrations\postgresql:/flyway/sql:ro", 'flyway/flyway:10',
               "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner", '-connectRetries=10')
    if ($Target) { $args2 += "-target=$Target" }
    $args2 += 'migrate'
    $out = @(& docker @args2 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE
    $env:FLYWAY_PASSWORD = $null
    return [pscustomobject]@{ Output = ($out -join "`n"); ExitCode = $code }
}
function Head { OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success' }
function PolicyCount { OwnerSql "SELECT count(*) FROM pg_policy WHERE polrelid = 'public.connectors'::regclass AND polname = 'orqentra_scheduler_fleet_select'" }
function RunBootstrap { OwnerStdin ([IO.File]::ReadAllText($Bootstrap)) }
function RunGrants    { OwnerStdin ([IO.File]::ReadAllText($Grants)) }
# The exact V043 bytes inside an explicit transaction that is always rolled back - for the refusal matrix.
function TryV043AsOwner { OwnerStdin ("BEGIN;`n" + [IO.File]::ReadAllText($V043) + "`nROLLBACK;`n") }
function FirstError { param([string]$Text) ($Text -split "`n" | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1) }

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    $nets = & docker network ls -q --filter "label=$Label" 2>$null
    foreach ($n in @($nets)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
}

$PostureSql = @"
SELECT rolcanlogin || '|' || rolsuper || '|' || rolbypassrls || '|' || rolcreatedb || '|' || rolcreaterole
       || '|' || rolreplication || '|' || rolinherit
       || '|' || (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid)
  FROM pg_roles r WHERE rolname = '$Role'
"@
$ExactPosture = 'true|false|false|false|false|false|false|0'
$OwnedSql = "SELECT (SELECT count(*) FROM pg_class WHERE relowner = r.oid) + (SELECT count(*) FROM pg_namespace WHERE nspowner = r.oid) + (SELECT count(*) FROM pg_proc WHERE proowner = r.oid) + (SELECT count(*) FROM pg_type WHERE typowner = r.oid) FROM pg_roles r WHERE rolname = '$Role'"
$ColPrivSql = "SELECT coalesce(string_agg(table_name || '.' || column_name || ':' || privilege_type, ',' ORDER BY table_name, column_name, privilege_type), '') FROM information_schema.column_privileges WHERE grantee = '$Role'"
$TablePrivSql = "SELECT coalesce(string_agg(table_name || ':' || privilege_type, ',' ORDER BY table_name, privilege_type), '') FROM information_schema.role_table_grants WHERE grantee = '$Role'"
$ExactColPrivs = 'connectors.enabled:SELECT,connectors.id:SELECT,connectors.organization_id:SELECT,connectors.source_system:SELECT'
$ExactSurface = "$ExactColPrivs#"
function Surface { (OwnerSql $ColPrivSql) + '#' + (OwnerSql $TablePrivSql) }
$TenantPolicySql = "SELECT polname || '|' || polcmd || '|' || polpermissive || '|' || polroles::text || '|' || pg_get_expr(polqual, polrelid) || '|' || pg_get_expr(polwithcheck, polrelid) FROM pg_policy WHERE polrelid = 'public.connectors'::regclass AND polname = 'tenant_isolation'"
# Every runtime role's explicit grants (table + column), to prove nothing else changed.
$OthersSql = @"
SELECT coalesce(string_agg(x, ',' ORDER BY x), '') FROM (
  SELECT g.rolname || ':' || c.relname || ':' || a.privilege_type AS x
    FROM pg_class c, LATERAL aclexplode(c.relacl) a JOIN pg_roles g ON g.oid = a.grantee
   WHERE g.rolname IN ('orqentra_api', 'orqentra_ingest', 'orqentra_validate')
  UNION ALL
  SELECT g.rolname || ':' || c.relname || '.' || t.attname || ':' || a.privilege_type
    FROM pg_attribute t JOIN pg_class c ON c.oid = t.attrelid, LATERAL aclexplode(t.attacl) a JOIN pg_roles g ON g.oid = a.grantee
   WHERE g.rolname IN ('orqentra_api', 'orqentra_ingest', 'orqentra_validate')
  UNION ALL
  SELECT rolname || ':' || rolcanlogin || rolsuper || rolbypassrls || rolinherit FROM pg_roles
   WHERE rolname IN ('orqentra_api', 'orqentra_ingest', 'orqentra_validate')) s
"@

$OrgA = '5c4ed000-0000-4000-8000-0000000000a1'
$OrgB = '5c4ed000-0000-4000-8000-0000000000b2'
# The tenant view a runtime role sees, as one comparable line: no context, org A, org B.
function TenantView {
    param([string]$Login, [string]$Password)
    $none = RoleSql $Login $Password 'SELECT count(*) FROM connectors'
    $a = RoleSql $Login $Password "SELECT set_config('app.current_organization_id', '$OrgA', false); SELECT string_agg(id::text, ',' ORDER BY id) FROM connectors"
    $b = RoleSql $Login $Password "SELECT set_config('app.current_organization_id', '$OrgB', false); SELECT string_agg(id::text, ',' ORDER BY id) FROM connectors"
    return "none=$($none.Out)|A=$((($a.Out -split "`n") | Select-Object -Last 1))|B=$((($b.Out -split "`n") | Select-Object -Last 1))"
}

function Expect-V043Refusal {
    param([string]$Name, [string]$CreateRole, [string]$Extra, [string]$Cleanup, [string]$Pattern)
    $null = OwnerSql "DROP ROLE IF EXISTS $Role"
    $null = OwnerStdin ($CreateRole + ";`n" + $Extra)
    $r = TryV043AsOwner
    Check "V043 REFUSES: $Name" (($r.ExitCode -ne 0) -and ($r.Output -match $Pattern)) (FirstError $r.Output)
    Check "  ... and no scheduler policy exists afterwards ($Name)" ((PolicyCount) -eq '0')
    $null = OwnerStdin $Cleanup
    $null = OwnerSql "DROP ROLE IF EXISTS $Role"
}

function Expect-BootstrapRefusal {
    param([string]$Name, [string]$Arrange, [string]$Restore, [string]$Pattern)
    $null = OwnerStdin $Arrange
    $before = (OwnerSql $PostureSql) + '#' + (Surface)
    $r = RunBootstrap
    Check "bootstrap REFUSES: $Name" (($r.ExitCode -ne 0) -and ($r.Output -match $Pattern)) (FirstError $r.Output)
    Check "  ... and the refusal changed nothing ($Name)" (((OwnerSql $PostureSql) + '#' + (Surface)) -eq $before)
    $null = OwnerStdin $Restore
}

# Grant drift that the grant script must NORMALIZE back to the exact matrix (and that the bootstrap refuses).
function Expect-GrantNormalized {
    param([string]$Name, [string]$Inject)
    $null = OwnerStdin $Inject
    Check "  drift injected: $Name" ((Surface) -ne $ExactSurface -or (OwnerSql "SELECT has_schema_privilege('$Role','public','CREATE')") -eq 't')
    $b = RunBootstrap
    Check "  the bootstrap refuses it ($Name)" (($b.ExitCode -ne 0) -and ($b.Output -match 'outside the approved scheduler surface')) (FirstError $b.Output)
    $g = RunGrants
    Check "grant script NORMALIZES: $Name" (($g.ExitCode -eq 0) -and ((Surface) -eq $ExactSurface) -and ((OwnerSql "SELECT has_schema_privilege('$Role','public','CREATE')") -eq 'f')) ((FirstError $g.Output) + ' ' + (Surface))
}

# Drift the grant script must REFUSE (it cannot be normalized by a grant script), then restored.
function Expect-GrantRefusal {
    param([string]$Name, [string]$Arrange, [string]$Restore, [string]$Pattern)
    $null = OwnerStdin $Arrange
    $before = Surface
    $g = RunGrants
    Check "grant script REFUSES: $Name" (($g.ExitCode -ne 0) -and ($g.Output -match $Pattern)) (FirstError $g.Output)
    Check "  ... and changed nothing ($Name)" ((Surface) -eq $before)
    $null = OwnerStdin $Restore
    $ok = RunGrants
    Check "  restored: the grant script passes again ($Name)" (($ok.ExitCode -eq 0) -and ((Surface) -eq $ExactSurface)) (FirstError $ok.Output)
}

try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight ===' -ForegroundColor Cyan
    foreach ($f in $Bootstrap, $Grants, $FenceBoot, $V043) { Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f) }
    Check 'V042 is the frozen bytes' ((Get-FileHash -LiteralPath (Join-Path $RepoRoot 'migrations\postgresql\V042__event_type_fence_persistence.sql') -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V042Sha)
    Write-Host "  V043 SHA-256: $((Get-FileHash -LiteralPath $V043 -Algorithm SHA256).Hash.ToLowerInvariant())"
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable cluster (no published port) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $startedId = (& docker run -d --name $Container --label $Label --network $Network `
        -e "POSTGRES_USER=$Owner" -e 'POSTGRES_PASSWORD' -e "POSTGRES_DB=$Db" `
        -v "${InitDir}:/docker-entrypoint-initdb.d:ro" postgres:16-alpine 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:POSTGRES_PASSWORD = $null
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((OwnerSql 'SELECT 1') -eq '1') }
    Check 'disposable cluster accepts connections' $ready
    $ports = (& docker inspect -f '{{json .HostConfig.PortBindings}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    Check 'the container spoken to is the one this run started' ($startedId -and ((& docker inspect -f '{{.Id}}' $Container 2>$null) -eq $startedId))
    Check "the container publishes no host port (found $ports)" ($ports -in '{}', 'null')
    Check 'the cluster is fresh: no `orqentra` database, no scheduler role' (((OwnerSql "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname = '$Role'") -eq '0'))
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    Write-Host ''
    Write-Host '=== 2. Fence owner (F2a), Flyway V001 -> V042, runtime roles, fixtures ===' -ForegroundColor Cyan
    $fb = OwnerStdin ([IO.File]::ReadAllText($FenceBoot))
    Check 'committed F2a fence-owner bootstrap' ($fb.ExitCode -eq 0) (FirstError $fb.Output)
    $fw = Flyway '042'
    Check 'Flyway V001 -> V042' (($fw.ExitCode -eq 0) -and ((Head) -eq '042')) (FirstError $fw.Output)
    $null = OwnerStdin @"
CREATE ROLE orqentra_api      LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT PASSWORD '$ApiPw';
CREATE ROLE orqentra_ingest   LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT PASSWORD '$IngestPw';
CREATE ROLE orqentra_validate LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT PASSWORD '$ValidatePw';
"@
    foreach ($s in 'orqentra_api_grants.sql', 'orqentra_ingest_grants.sql', 'orqentra_validate_grants.sql') {
        $g = OwnerStdin ([IO.File]::ReadAllText((Join-Path $Operator $s)))
        Check "committed $s applied unmodified" ($g.ExitCode -eq 0) (FirstError $g.Output)
    }
    $seed = OwnerStdin @"
TRUNCATE connector_event_type_declaration_generations, connectors CASCADE;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgA', 'Scheduler Harness Org A', 'scheduler-harness-a', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgB', 'Scheduler Harness Org B', 'scheduler-harness-b', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions, enabled) VALUES
  ('5c4ec000-0000-4000-8000-0000000000a1', '$OrgA', 'erp', 'odoo', 'vault://scheduler-harness/a1', 'polling',
    '[{"event_type":"sale_order_created","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_confirmed","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_cancelled","default_category":"commercial","default_subcategory":"sales","default_severity":"info"}]'::jsonb, true),
  ('5c4ec000-0000-4000-8000-0000000000a2', '$OrgA', 'erp', 'odoo', 'vault://scheduler-harness/a2', 'polling',
    '[{"event_type":"sale_order_created","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_confirmed","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_cancelled","default_category":"commercial","default_subcategory":"sales","default_severity":"info"}]'::jsonb, false),
  ('5c4ec000-0000-4000-8000-0000000000a3', '$OrgA', 'erp', 'dynamics365_business_central', 'vault://scheduler-harness/a3', 'polling',
    '[{"event_type":"sales_order_upserted","default_category":"commercial","default_subcategory":"sales_order","default_severity":"info"},{"event_type":"inventory_ledger_entry_upserted","default_category":"inventory","default_subcategory":"item_ledger_entry","default_severity":"info"}]'::jsonb, true),
  ('5c4ec000-0000-4000-8000-0000000000b1', '$OrgB', 'erp', 'odoo', 'vault://scheduler-harness/b1', 'polling',
    '[{"event_type":"sale_order_created","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_confirmed","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_cancelled","default_category":"commercial","default_subcategory":"sales","default_severity":"info"}]'::jsonb, true),
  ('5c4ec000-0000-4000-8000-0000000000b2', '$OrgB', 'erp', 'dynamics365_business_central', 'vault://scheduler-harness/b2', 'polling',
    '[{"event_type":"sales_order_upserted","default_category":"commercial","default_subcategory":"sales_order","default_severity":"info"},{"event_type":"inventory_ledger_entry_upserted","default_category":"inventory","default_subcategory":"item_ledger_entry","default_severity":"info"}]'::jsonb, false);
"@
    Check 'fixtures: 2 organizations, 5 connectors (Odoo enabled/disabled, Business Central enabled/disabled)' (($seed.ExitCode -eq 0) -and ((OwnerSql 'SELECT count(*) FROM connectors') -eq '5')) (FirstError $seed.Output)
    $AllIds = OwnerSql "SELECT string_agg(id::text, ',' ORDER BY id) FROM connectors"

    # The pre-V043 baseline every later comparison is made against.
    $apiBefore      = TenantView 'orqentra_api' $ApiPw
    $ingestBefore   = TenantView 'orqentra_ingest' $IngestPw
    $tenantBefore   = OwnerSql $TenantPolicySql
    $othersBefore   = OwnerSql $OthersSql
    Check "API before V043 is tenant-scoped ($apiBefore)" ($apiBefore -match '^none=0\|A=5c4ec000-0000-4000-8000-0000000000a1,5c4ec000-0000-4000-8000-0000000000a2,5c4ec000-0000-4000-8000-0000000000a3\|B=5c4ec000-0000-4000-8000-0000000000b1,5c4ec000-0000-4000-8000-0000000000b2$')

    Write-Host ''
    Write-Host '=== 3. Sequence A: no scheduler role -> Flyway refuses V043 ===' -ForegroundColor Cyan
    $a = Flyway $null
    Check 'Flyway migrate REFUSES V043 without the role' (($a.ExitCode -ne 0) -and ($a.Output -match 'Prerequisite role orqentra_scheduler does not exist')) (FirstError $a.Output)
    Check '  ... the database stays at V042' ((Head) -eq '042')
    Check '  ... no V043 history row (not even a failed one)' ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version = '043'") -eq '0')
    Check '  ... and no scheduler policy exists' ((PolicyCount) -eq '0')

    Write-Host ''
    Write-Host '=== 4. Sequence B: a privileged / wrong role -> V043 refuses before any object ===' -ForegroundColor Cyan
    $exact = "CREATE ROLE $Role LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT"
    Expect-V043Refusal 'SUPERUSER'   "CREATE ROLE $Role LOGIN SUPERUSER NOBYPASSRLS NOINHERIT"   '' '' 'exact posture'
    Expect-V043Refusal 'BYPASSRLS'   "CREATE ROLE $Role LOGIN NOSUPERUSER BYPASSRLS NOINHERIT"   '' '' 'exact posture'
    Expect-V043Refusal 'CREATEDB'    "CREATE ROLE $Role LOGIN CREATEDB NOINHERIT"                '' '' 'exact posture'
    Expect-V043Refusal 'CREATEROLE'  "CREATE ROLE $Role LOGIN CREATEROLE NOINHERIT"              '' '' 'exact posture'
    Expect-V043Refusal 'REPLICATION' "CREATE ROLE $Role LOGIN REPLICATION NOINHERIT"             '' '' 'exact posture'
    Expect-V043Refusal 'INHERIT'     "CREATE ROLE $Role LOGIN INHERIT"                           '' '' 'exact posture'
    Expect-V043Refusal 'NOLOGIN'     "CREATE ROLE $Role NOLOGIN NOINHERIT"                       '' '' 'exact posture'
    $null = OwnerSql 'CREATE ROLE orqentra_scheduler_harness_parent NOLOGIN'
    Expect-V043Refusal 'member of another role'  $exact "GRANT orqentra_scheduler_harness_parent TO $Role;" "REVOKE orqentra_scheduler_harness_parent FROM $Role;" 'membership'
    Expect-V043Refusal 'a runtime role is its member' $exact "GRANT $Role TO orqentra_api;" "REVOKE $Role FROM orqentra_api;" 'membership'
    Expect-V043Refusal 'owns a table' $exact "CREATE TABLE public.scheduler_harness_owned (x int); ALTER TABLE public.scheduler_harness_owned OWNER TO $Role;" 'DROP TABLE public.scheduler_harness_owned;' 'owns an object'
    Expect-V043Refusal 'owns a function' $exact "CREATE FUNCTION public.scheduler_harness_fn() RETURNS int LANGUAGE sql AS 'SELECT 1'; ALTER FUNCTION public.scheduler_harness_fn() OWNER TO $Role;" 'DROP FUNCTION public.scheduler_harness_fn();' 'owns an object'
    # The real Flyway path with a privileged role, end to end.
    $null = OwnerSql "CREATE ROLE $Role LOGIN NOSUPERUSER BYPASSRLS NOINHERIT"
    $fb2 = Flyway $null
    Check 'Flyway migrate REFUSES V043 with a BYPASSRLS role' (($fb2.ExitCode -ne 0) -and ($fb2.Output -match 'exact posture')) (FirstError $fb2.Output)
    Check '  ... still V042, no V043 row, no policy' (((Head) -eq '042') -and ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version = '043'") -eq '0') -and ((PolicyCount) -eq '0'))
    $null = OwnerSql "DROP ROLE $Role"
    # V043 run by a non-owner (with an otherwise exact role) is refused before the policy.
    $null = OwnerSql $exact
    $nonOwner = RoleStdin 'orqentra_api' $ApiPw ("BEGIN;`n" + [IO.File]::ReadAllText($V043) + "`nROLLBACK;`n")
    Check 'V043 REFUSES a non-owner identity (orqentra_api)' (($nonOwner.ExitCode -ne 0) -and ($nonOwner.Output -match 'must run as the owner')) (FirstError $nonOwner.Output)
    $null = OwnerSql "DROP ROLE $Role"

    Write-Host ''
    Write-Host '=== 5. Bootstrap: fresh, idempotent, drift refused, INHERIT normalized, password tolerated ===' -ForegroundColor Cyan
    $fresh = RunBootstrap
    Check 'bootstrap creates the role' ($fresh.ExitCode -eq 0) (FirstError $fresh.Output)
    Check "exact posture LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership ($(OwnerSql $PostureSql))" ((OwnerSql $PostureSql) -eq $ExactPosture)
    Check 'no password set by SI-1' ((OwnerSql "SELECT (rolpassword IS NULL)::text FROM pg_authid WHERE rolname = '$Role'") -eq 'true')
    Check 'owns nothing, holds no privilege' (((OwnerSql $OwnedSql) -eq '0') -and ((Surface) -eq '#'))
    $oid = OwnerSql "SELECT oid FROM pg_roles WHERE rolname = '$Role'"
    $again = RunBootstrap
    Check 'second run succeeds and changes nothing (same oid, posture, surface)' (($again.ExitCode -eq 0) -and ((OwnerSql "SELECT oid FROM pg_roles WHERE rolname = '$Role'") -eq $oid) -and ((OwnerSql $PostureSql) -eq $ExactPosture) -and ((Surface) -eq '#'))
    Expect-BootstrapRefusal 'SUPERUSER drift'   "ALTER ROLE $Role SUPERUSER"   "ALTER ROLE $Role NOSUPERUSER"   'is SUPERUSER'
    Expect-BootstrapRefusal 'BYPASSRLS drift'   "ALTER ROLE $Role BYPASSRLS"   "ALTER ROLE $Role NOBYPASSRLS"   'has BYPASSRLS'
    Expect-BootstrapRefusal 'CREATEDB drift'    "ALTER ROLE $Role CREATEDB"    "ALTER ROLE $Role NOCREATEDB"    'has CREATEDB'
    Expect-BootstrapRefusal 'CREATEROLE drift'  "ALTER ROLE $Role CREATEROLE"  "ALTER ROLE $Role NOCREATEROLE"  'has CREATEROLE'
    Expect-BootstrapRefusal 'REPLICATION drift' "ALTER ROLE $Role REPLICATION" "ALTER ROLE $Role NOREPLICATION" 'has REPLICATION'
    Expect-BootstrapRefusal 'NOLOGIN drift'     "ALTER ROLE $Role NOLOGIN"     "ALTER ROLE $Role LOGIN"         'lacks LOGIN'
    Expect-BootstrapRefusal 'membership (member)'        "GRANT orqentra_scheduler_harness_parent TO $Role" "REVOKE orqentra_scheduler_harness_parent FROM $Role" 'membership'
    Expect-BootstrapRefusal 'membership (granted role)'  "GRANT $Role TO orqentra_api" "REVOKE $Role FROM orqentra_api" 'membership'
    Expect-BootstrapRefusal 'table ownership'  "CREATE TABLE public.scheduler_harness_owned (x int); ALTER TABLE public.scheduler_harness_owned OWNER TO $Role" 'DROP TABLE public.scheduler_harness_owned' 'owns an object'
    Expect-BootstrapRefusal 'an unrelated table grant' "GRANT SELECT ON audit_log TO $Role" "REVOKE SELECT ON audit_log FROM $Role" 'outside the approved scheduler surface'
    $null = OwnerSql "ALTER ROLE $Role INHERIT"
    $inh = RunBootstrap
    Check 'INHERIT drift is the one normalized drift' (($inh.ExitCode -eq 0) -and ((OwnerSql $PostureSql) -eq $ExactPosture)) (FirstError $inh.Output)
    $null = OwnerSql "ALTER ROLE $Role PASSWORD '$SchedPw'"
    $pw = RunBootstrap
    Check 'a password (SI-2 territory) is tolerated, never read or printed' (($pw.ExitCode -eq 0) -and ($pw.Output -notmatch [regex]::Escape($SchedPw)))

    Write-Host ''
    Write-Host '=== 6. The grant script refuses before V043 ===' -ForegroundColor Cyan
    $early = RunGrants
    Check 'grant script REFUSES without the V043 policy' (($early.ExitCode -ne 0) -and ($early.Output -match 'Apply V043 first')) (FirstError $early.Output)
    Check '  ... and granted nothing' ((Surface) -eq '#')

    Write-Host ''
    Write-Host '=== 7. Sequence C: exact role -> Flyway applies exactly V043, once ===' -ForegroundColor Cyan
    $c = Flyway $null
    Check 'Flyway migrate applies V043' (($c.ExitCode -eq 0) -and ($c.Output -match 'Successfully applied 1 migration')) (FirstError $c.Output)
    Check 'head 043, exactly one successful V043 row, no V044' (((Head) -eq '043') -and ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version = '043' AND success") -eq '1') -and ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version::int > 43") -eq '0'))
    $c2 = Flyway $null
    Check 'a second migrate applies nothing' (($c2.ExitCode -eq 0) -and ($c2.Output -match 'No migration necessary|up to date') -and ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version = '043'") -eq '1'))

    Write-Host ''
    Write-Host '=== 8. Policy catalog ===' -ForegroundColor Cyan
    $shape = OwnerSql "SELECT polcmd::text || '|' || polpermissive::text || '|' || (SELECT string_agg(rolname, ',' ORDER BY rolname) FROM pg_roles WHERE oid = ANY (polroles)) || '|' || array_length(polroles, 1) || '|' || pg_get_expr(polqual, polrelid) || '|' || (polwithcheck IS NULL) FROM pg_policy WHERE polrelid = 'public.connectors'::regclass AND polname = 'orqentra_scheduler_fleet_select'"
    Check "orqentra_scheduler_fleet_select: SELECT, PERMISSIVE, TO orqentra_scheduler only, USING (true), no WITH CHECK ($shape)" ($shape -eq "r|true|$Role|1|true|true")
    Check 'policy roles exclude PUBLIC, orqentra_api, orqentra_ingest, orqentra_validate' ((OwnerSql "SELECT count(*) FROM pg_policy p WHERE p.polrelid = 'public.connectors'::regclass AND p.polname = 'orqentra_scheduler_fleet_select' AND (0::oid = ANY (p.polroles) OR EXISTS (SELECT 1 FROM pg_roles r WHERE r.oid = ANY (p.polroles) AND r.rolname IN ('orqentra_api', 'orqentra_ingest', 'orqentra_validate')))") -eq '0')
    Check 'connectors still ENABLE + FORCE row level security' ((OwnerSql "SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'public.connectors'::regclass") -eq 't')
    Check 'exactly two policies on connectors' ((OwnerSql "SELECT count(*) FROM pg_policy WHERE polrelid = 'public.connectors'::regclass") -eq '2')
    Check 'tenant_isolation is byte-identical to before V043' ((OwnerSql $TenantPolicySql) -eq $tenantBefore) $tenantBefore
    Check 'V043 created no function, trigger, role or table' (((OwnerSql "SELECT count(*) FROM pg_proc WHERE proname ILIKE '%scheduler%'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_class WHERE relname ILIKE '%scheduler%'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_trigger WHERE tgname ILIKE '%scheduler%'") -eq '0'))
    Check 'V043 changed no connector data' ((OwnerSql "SELECT string_agg(id::text, ',' ORDER BY id) FROM connectors") -eq $AllIds)

    Write-Host ''
    Write-Host '=== 9. Sequences D + E: grants, then idempotent re-runs ===' -ForegroundColor Cyan
    $d = RunGrants
    Check 'grant script applies after V043' ($d.ExitCode -eq 0) (FirstError $d.Output)
    Check "exact four-column SELECT, no table-level privilege ($(Surface))" ((Surface) -eq $ExactSurface)
    Check 'CONNECT on the database, USAGE but not CREATE on public, no sequence privilege' (((OwnerSql "SELECT has_database_privilege('$Role', current_database(), 'CONNECT') || '|' || has_schema_privilege('$Role','public','USAGE') || '|' || has_schema_privilege('$Role','public','CREATE')") -eq 'true|true|false') -and ((OwnerSql "SELECT count(*) FROM pg_class c WHERE c.relkind = 'S' AND (has_sequence_privilege('$Role', c.oid, 'USAGE') OR has_sequence_privilege('$Role', c.oid, 'SELECT') OR has_sequence_privilege('$Role', c.oid, 'UPDATE'))") -eq '0'))
    $e1 = RunBootstrap; $e2 = RunGrants
    Check 'bootstrap + grants re-run idempotently (posture and surface unchanged)' (($e1.ExitCode -eq 0) -and ($e2.ExitCode -eq 0) -and ((OwnerSql $PostureSql) -eq $ExactPosture) -and ((Surface) -eq $ExactSurface)) ((FirstError $e1.Output) + ' ' + (FirstError $e2.Output))
    Check "no other runtime role's grants or posture changed" ((OwnerSql $OthersSql) -eq $othersBefore)

    Write-Host ''
    Write-Host '=== 10. As the literal orqentra_scheduler LOGIN (scram, container network) ===' -ForegroundColor Cyan
    $who = RoleSql $Role $SchedPw 'SELECT session_user || chr(124) || current_user'
    Check "direct login: session_user = current_user = $Role" ($who.Out -eq "$Role|$Role") $who.Out
    $fleet = RoleSql $Role $SchedPw 'SELECT count(*) || chr(124) || count(DISTINCT organization_id) || chr(124) || count(*) FILTER (WHERE NOT enabled) || chr(124) || count(*) FILTER (WHERE source_system <> $$odoo$$) FROM connectors'
    Check "no tenant context: all 5 rows, 2 organizations, the 2 disabled and 2 Business Central rows visible ($($fleet.Out))" ($fleet.Out -eq '5|2|2|2')
    $ids = RoleSql $Role $SchedPw 'SELECT string_agg(id::text, $$,$$ ORDER BY id) FROM connectors'
    Check 'the exact fixture identities' ($ids.Out -eq $AllIds)
    $ctx = RoleSql $Role $SchedPw "SELECT set_config('app.current_organization_id', '$OrgA', false); SELECT count(*) FROM connectors"
    Check 'with an organization context set: still all 5 rows (no dependence on a request tenant)' ((($ctx.Out -split "`n") | Select-Object -Last 1) -eq '5') $ctx.Out
    $odoo = RoleSql $Role $SchedPw 'SELECT count(*) FROM connectors WHERE source_system = $$odoo$$ AND enabled'
    Check 'the future SI-3 filter (odoo AND enabled) over this authority yields 2' ($odoo.Out -eq '2')
    $others = @((OwnerSql "SELECT string_agg(attname, ',' ORDER BY attnum) FROM pg_attribute WHERE attrelid = 'public.connectors'::regclass AND attnum > 0 AND NOT attisdropped AND attname NOT IN ('id', 'organization_id', 'source_system', 'enabled')") -split ',')
    $deniedCols = 0; $leaked = @()
    foreach ($col in $others) {
        $r = RoleSql $Role $SchedPw "SELECT $col FROM connectors LIMIT 1"
        if ($r.Code -ne 0 -and $r.Out -match 'permission denied') { $deniedCols++ } else { $leaked += $col }
    }
    Check "every one of the $($others.Count) other connector columns is DENIED (incl. configuration, credential_ref, event_type_definitions, event_type_fence_generation)" (($deniedCols -eq $others.Count) -and ($others -contains 'configuration') -and ($others -contains 'credential_ref') -and ($others -contains 'event_type_definitions') -and ($others -contains 'event_type_fence_generation')) ($leaked -join ',')
    $star = RoleSql $Role $SchedPw 'SELECT * FROM connectors LIMIT 1'
    Check 'SELECT * is DENIED' (($star.Code -ne 0) -and ($star.Out -match 'permission denied'))
    $tables = @((OwnerSql "SELECT string_agg(c.relname, ',' ORDER BY c.relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'v') AND c.relname <> 'connectors'") -split ',')
    $deniedTables = 0; $open = @()
    foreach ($t in $tables) {
        $r = RoleSql $Role $SchedPw "SELECT 1 FROM public.$t LIMIT 1"
        if ($r.Code -ne 0 -and $r.Out -match 'permission denied') { $deniedTables++ } else { $open += $t }
    }
    Check "every one of the $($tables.Count) other tables is DENIED (incl. history, sync runs, discovery, audit)" (($deniedTables -eq $tables.Count) -and ($tables -contains 'connector_event_type_declaration_generations') -and ($tables -contains 'audit_log') -and ($tables -contains 'connector_sync_runs') -and ($tables -contains 'odoo_discovery_snapshots')) ($open -join ',')
    foreach ($w in @(
            @('INSERT into connectors', "INSERT INTO connectors (id, organization_id, connector_type, source_system, transport_mode) VALUES (gen_random_uuid(), '$OrgA', 'erp', 'odoo', 'polling')"),
            @('UPDATE connectors.enabled', 'UPDATE connectors SET enabled = false'),
            @('DELETE from connectors', 'DELETE FROM connectors'),
            @('TRUNCATE connectors', 'TRUNCATE connectors'),
            @('INSERT into audit_log', "INSERT INTO audit_log (organization_id, action, resource_type) VALUES ('$OrgA', 'x', 'y')"),
            @('UPDATE the declaration history', 'UPDATE connector_event_type_declaration_generations SET superseded_at = now()'),
            @('CREATE TABLE in public', 'CREATE TABLE public.scheduler_harness_probe (x int)'),
            @('SET ROLE orqentra_api', 'SET ROLE orqentra_api'))) {
        $r = RoleSql $Role $SchedPw $w[1]
        Check "$($w[0]) is DENIED" (($r.Code -ne 0) -and ($r.Out -match 'permission denied|must be (owner|member)')) $r.Out
    }
    Check 'nothing was written by the probes' ((OwnerSql "SELECT count(*) || chr(124) || count(*) FILTER (WHERE enabled) FROM connectors") -eq '5|3')

    Write-Host ''
    Write-Host '=== 11. Ordinary runtime roles are unchanged ===' -ForegroundColor Cyan
    $apiAfter = TenantView 'orqentra_api' $ApiPw
    Check "orqentra_api sees exactly what it saw before V043 ($apiAfter)" ($apiAfter -eq $apiBefore)
    Check 'orqentra_api with no context cannot fleet-enumerate (0 rows)' ($apiAfter -match '^none=0\|')
    Check 'orqentra_api with organization A sees no organization B connector' ($apiAfter -notmatch 'A=[^|]*b[12]')
    Check 'orqentra_ingest sees exactly what it saw before V043' ((TenantView 'orqentra_ingest' $IngestPw) -eq $ingestBefore)
    $setRole = RoleSql 'orqentra_api' $ApiPw "SET ROLE $Role"
    Check 'orqentra_api cannot SET ROLE orqentra_scheduler' (($setRole.Code -ne 0) -and ($setRole.Out -match 'permission denied'))
    Check 'no role is a member of orqentra_scheduler, and it is a member of none' ((OwnerSql "SELECT count(*) FROM pg_auth_members m JOIN pg_roles r ON r.oid IN (m.member, m.roleid) WHERE r.rolname = '$Role'") -eq '0')
    Check 'orqentra_validate F5 posture is unchanged (its grant script still passes)' ((OwnerStdin ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_validate_grants.sql')))).ExitCode -eq 0)
    Check "and every runtime role's explicit grants are byte-identical" ((OwnerSql $OthersSql) -eq $othersBefore)

    Write-Host ''
    Write-Host '=== 12. Policy mutations are caught (the grant script refuses), then restored ===' -ForegroundColor Cyan
    $recreate = "DROP POLICY IF EXISTS orqentra_scheduler_fleet_select ON public.connectors; CREATE POLICY orqentra_scheduler_fleet_select ON public.connectors AS PERMISSIVE FOR SELECT TO $Role USING (true);"
    $tenantCreate = "CREATE POLICY tenant_isolation ON connectors AS PERMISSIVE FOR ALL USING (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID) WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);"
    # Non-vacuity: what a widened policy would hand the API.
    $null = OwnerSql 'ALTER POLICY orqentra_scheduler_fleet_select ON public.connectors TO PUBLIC'
    $leak = RoleSql 'orqentra_api' $ApiPw 'SELECT count(*) FROM connectors'
    Check "non-vacuity: a PUBLIC policy WOULD let orqentra_api fleet-enumerate ($($leak.Out) rows)" ($leak.Out -eq '5')
    $null = OwnerSql $recreate
    Expect-GrantRefusal 'policy widened to PUBLIC'           'ALTER POLICY orqentra_scheduler_fleet_select ON public.connectors TO PUBLIC' $recreate 'orqentra_scheduler_fleet_select is absent or not in its exact'
    Expect-GrantRefusal 'policy also TO orqentra_api'        "ALTER POLICY orqentra_scheduler_fleet_select ON public.connectors TO $Role, orqentra_api" $recreate 'orqentra_scheduler_fleet_select is absent or not in its exact'
    Expect-GrantRefusal 'policy also TO orqentra_validate'   "ALTER POLICY orqentra_scheduler_fleet_select ON public.connectors TO $Role, orqentra_validate" $recreate 'orqentra_scheduler_fleet_select is absent or not in its exact'
    Expect-GrantRefusal 'policy removed'                     'DROP POLICY orqentra_scheduler_fleet_select ON public.connectors' $recreate 'orqentra_scheduler_fleet_select is absent or not in its exact'
    Expect-GrantRefusal 'policy widened to FOR ALL'          "DROP POLICY orqentra_scheduler_fleet_select ON public.connectors; CREATE POLICY orqentra_scheduler_fleet_select ON public.connectors AS PERMISSIVE FOR ALL TO $Role USING (true)" $recreate 'orqentra_scheduler_fleet_select is absent or not in its exact'
    Expect-GrantRefusal 'USING expression changed'           'ALTER POLICY orqentra_scheduler_fleet_select ON public.connectors USING (organization_id IS NOT NULL)' $recreate 'orqentra_scheduler_fleet_select is absent or not in its exact'
    Expect-GrantRefusal 'an extra policy on connectors'      "CREATE POLICY scheduler_harness_extra ON public.connectors FOR SELECT TO orqentra_api USING (true)" 'DROP POLICY scheduler_harness_extra ON public.connectors' 'a policy other than'
    Expect-GrantRefusal 'tenant_isolation removed'           'DROP POLICY tenant_isolation ON connectors' $tenantCreate 'tenant_isolation policy on public.connectors is absent or changed'
    Expect-GrantRefusal 'FORCE row level security disabled'  'ALTER TABLE connectors NO FORCE ROW LEVEL SECURITY' 'ALTER TABLE connectors FORCE ROW LEVEL SECURITY' 'ENABLE and FORCE'
    Expect-GrantRefusal 'row level security disabled'        'ALTER TABLE connectors DISABLE ROW LEVEL SECURITY' 'ALTER TABLE connectors ENABLE ROW LEVEL SECURITY' 'ENABLE and FORCE'
    Check 'tenant_isolation is byte-identical again after the matrix' ((OwnerSql $TenantPolicySql) -eq $tenantBefore)

    Write-Host ''
    Write-Host '=== 13. Grant drift is normalized by the grant script (and refused by the bootstrap) ===' -ForegroundColor Cyan
    Expect-GrantNormalized 'table-level SELECT on connectors'       "GRANT SELECT ON connectors TO $Role"
    Expect-GrantNormalized 'extra column SELECT (health_status)'    "GRANT SELECT (health_status) ON connectors TO $Role"
    Expect-GrantNormalized 'configuration SELECT'                   "GRANT SELECT (configuration) ON connectors TO $Role"
    Expect-GrantNormalized 'credential_ref SELECT'                  "GRANT SELECT (credential_ref) ON connectors TO $Role"
    Expect-GrantNormalized 'declaration SELECT'                     "GRANT SELECT (event_type_definitions) ON connectors TO $Role"
    Expect-GrantNormalized 'fence generation SELECT'                "GRANT SELECT (event_type_fence_generation) ON connectors TO $Role"
    Expect-GrantNormalized 'INSERT on connectors'                   "GRANT INSERT ON connectors TO $Role"
    Expect-GrantNormalized 'UPDATE (enabled) on connectors'         "GRANT UPDATE (enabled) ON connectors TO $Role"
    Expect-GrantNormalized 'DELETE on connectors'                   "GRANT DELETE ON connectors TO $Role"
    Expect-GrantNormalized 'declaration history SELECT'             "GRANT SELECT ON connector_event_type_declaration_generations TO $Role"
    Expect-GrantNormalized 'audit_log SELECT'                       "GRANT SELECT ON audit_log TO $Role"
    Expect-GrantNormalized 'schema CREATE'                          "GRANT CREATE ON SCHEMA public TO $Role"

    Write-Host ''
    Write-Host '=== 14. Role drift after V043 is refused by the grant script ===' -ForegroundColor Cyan
    Expect-GrantRefusal 'BYPASSRLS'                   "ALTER ROLE $Role BYPASSRLS" "ALTER ROLE $Role NOBYPASSRLS" 'violates NOBYPASSRLS'
    Expect-GrantRefusal 'SUPERUSER'                   "ALTER ROLE $Role SUPERUSER" "ALTER ROLE $Role NOSUPERUSER" 'violates NOSUPERUSER'
    Expect-GrantRefusal 'INHERIT'                     "ALTER ROLE $Role INHERIT" "ALTER ROLE $Role NOINHERIT" 'violates NOINHERIT'
    Expect-GrantRefusal 'membership (member of orqentra_api)' "GRANT orqentra_api TO $Role" "REVOKE orqentra_api FROM $Role" 'membership'
    Expect-GrantRefusal 'table ownership'             "CREATE TABLE public.scheduler_harness_owned (x int); ALTER TABLE public.scheduler_harness_owned OWNER TO $Role" 'DROP TABLE public.scheduler_harness_owned' 'owns an object'
    Check 'final posture and surface are exact' (((OwnerSql $PostureSql) -eq $ExactPosture) -and ((Surface) -eq $ExactSurface))
    Check 'final head is still exactly V043' (((Head) -eq '043') -and ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version = '043'") -eq '1'))
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable cluster removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    $OwnerPw = $null; $SchedPw = $null; $ApiPw = $null; $IngestPw = $null; $ValidatePw = $null
    Remove-Item Env:PGPASSWORD, Env:FLYWAY_PASSWORD, Env:POSTGRES_PASSWORD -ErrorAction SilentlyContinue
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
