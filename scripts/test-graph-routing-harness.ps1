<#
.SYNOPSIS
    Build Order Step 12, S12-G3 - DISPOSABLE proof of the per-organization graph routing authority (D-G4 Option A):
    V045, the resolver's read-only route grant, the resolver routing path and the engine-selection layer.

.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. The harness starts its OWN cluster from the plain postgres:16-alpine image (no AGE
    is needed for a routing-schema proof) on its own Docker network, published on 127.0.0.1 only, with a per-run random
    owner password, and removes container, network and data volume afterwards. No Kafka, Redis, Vault, Neo4j, connector
    or vendor is contacted; nothing is published anywhere.

    WHAT RUNS
      0. pre-flight: V044 frozen bytes, exactly one V045 and nothing later, docs/02_BUILD_ORDER.md equal to HEAD,
         port free, RAM gate (-MinFreeMb, default 5000);
      1. one cluster: compose init mount, the committed fence + scheduler + resolver bootstraps, test-only probe roles;
      2. A. FRESH: Flyway V001 -> V045 on an empty database; validate; rerun is a no-op;
         B. UPGRADE: a template through V044 with synthetic Starter / Growth / Enterprise / soft-deleted organizations,
            copied, then V045 alone; backfill, history and data-preservation checks;
         C. CORRUPT PLAN: a template copy whose plan carries an unsupported graph_engine - V045 must fail and leave
            nothing behind;
      3. the committed orqentra_resolve grants on the upgraded database;
      4. the SQL proof: constraints, guard, creation invariant, plan-change invariant, RLS (A/B both ways, no context,
         cross-org mutation), resolver least privilege, V045 posture - every probe named;
      5. the resolver: routing unit specs + the PRODUCTION routing path against this database
         (src/routing/graph-routing.integration.spec.ts); shared-graph engine-selection specs;
      6. -MutationMatrix: each mutant must make ITS named probe / test fail with a real non-zero exit; a suite that fails
         to compile or a migration that fails is a FALSE catch; every file restored byte-identically (SHA-256).
#>
[CmdletBinding()]
param([switch]$MutationMatrix, [string]$MutationFilter, [int]$MinFreeMb = 5000)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot

# -- Names ----------------------------------------------------------------------------------------------------------
$Image      = 'postgres:16-alpine'
$Container  = 'orqentra-graph-routing-disposable'
$Network    = 'orqentra-graph-routing-net'
$Label      = 'orqentra.harness=graph-routing'
$HostPort   = 55447
$Owner      = 'orqentra_dev'
$TplDb      = 'orq_routing_tpl_test'
$FreshDb    = 'orq_routing_fresh_test'
$MainDb     = 'orq_routing_main_test'
$CorruptDb  = 'orq_routing_corrupt_test'
$DevPg      = 'orqentra-postgres'
$Migrations = (Resolve-Path (Join-Path $RepoRoot 'migrations/postgresql')).Path
$InitDir    = (Resolve-Path (Join-Path $RepoRoot 'infra/docker/postgres/init')).Path
$Operator   = Join-Path $RepoRoot 'infra/docker/postgres/operator'
$FenceBoot  = Join-Path $Operator 'orqentra_event_type_fence_grants.sql'
$SchedBoot  = Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'
$ResBoot    = Join-Path $Operator 'orqentra_resolve_bootstrap.sql'
$ResGrant   = Join-Path $Operator 'orqentra_resolve_grants.sql'
$V044       = Join-Path $Migrations 'V044__entity_registry_authority.sql'
$V044Sha    = 'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c'
$V045       = Join-Path $Migrations 'V045__organization_graph_routing_authority.sql'
$BuildOrder = 'docs/02_BUILD_ORDER.md'
$ResolveDir = Join-Path $RepoRoot 'services/orqentra-resolve'
$GraphDir   = Join-Path $RepoRoot 'packages/shared-graph'
$ResolveUnit = @('src/routing/graph-route.spec.ts', 'src/routing/pg-graph-route-reader.spec.ts', 'src/routing/routing-config.service.spec.ts',
                 'src/entity-mount/registry-database.spec.ts', 'src/bootstrap.spec.ts', 'src/resolution/resolution.service.spec.ts')
$ResolveInt = 'src/routing/graph-routing.integration.spec.ts'
$GraphSpec  = 'test/graph-routing.spec.ts'

if ($Container -eq $DevPg -or $HostPort -eq 5433 -or $Container -notmatch 'disposable$' -or
    @($TplDb, $FreshDb, $MainDb, $CorruptDb | Where-Object { $_ -notmatch '^orq_routing_[a-z]+_test$' }).Count -gt 0) {
    throw 'Refusing to run: the target is not unmistakably disposable.'
}

# -- Synthetic organizations (never a real tenant) --------------------------------------------------------------------
$OrgS = '5a12c300-0000-4000-8000-00000000005a'   # starter
$OrgG = '5a12c300-0000-4000-8000-00000000006b'   # growth
$OrgE = '5a12c300-0000-4000-8000-00000000007c'   # enterprise
$OrgD = '5a12c300-0000-4000-8000-00000000008d'   # growth, soft-deleted
$OrgN = '5a12c300-0000-4000-8000-0000000000'     # + two hex digits: organizations created by the proof
$RefE = "vault:secret/orqentra/development/organizations/$OrgE/graph/neo4j"
$RefS = "vault:secret/orqentra/development/organizations/$OrgS/graph/neo4j"
$Uri  = 'neo4j+s://tenant.graph.example.com:7687'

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
$OwnerPw   = NewPw
$ResolvePw = NewPw

function Native {
    param([string]$Exe, [string[]]$Arguments)
    $out = (& $Exe @Arguments 2>&1 | ForEach-Object { "$_" } | Out-String).Replace("`r", '').Trim()
    return [pscustomobject]@{ Output = $out; ExitCode = $LASTEXITCODE }
}
function Sql {
    # One psql session over STDIN as the owner (optionally SET ROLE to a probe role first). Returns the output, the REAL
    # exit code and the first SQLSTATE (VERBOSITY verbose prints it).
    param([string]$Database, [string]$Text, [string]$Role)
    $pre = '\set VERBOSITY verbose' + "`n"
    if ($Role) { $pre += "SET ROLE $Role;`n" }
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-qAt', '-f', '-')
    $out = @(($pre + $Text + "`n") | & docker @a 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    $text = ($out -join "`n").Replace("`r", '')
    $state = if ($text -match 'ERROR:\s+([0-9A-Z]{5}):') { $Matches[1] } else { $null }
    return [pscustomobject]@{ Output = $text; ExitCode = $code; State = $state }
}
function Scalar { param([string]$Database, [string]$Text) (Sql $Database $Text).Output.Trim() }
function RunFile { param([string]$Path, [string]$Database) Sql $Database ([IO.File]::ReadAllText($Path)) }
function Sha { param([string]$Path) (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function FreeMb { [int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1024) }
function Flyway {
    param([string]$Database, [string]$Command, [string]$Target)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $fw = @('run', '--rm', '--label', $Label, '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "${Migrations}:/flyway/sql:ro", 'flyway/flyway:10',
            "-url=jdbc:postgresql://${Container}:5432/$Database", "-user=$Owner", '-connectRetries=10')
    if ($Target) { $fw += "-target=$Target" }
    $fw += $Command
    $r = Native 'docker' $fw
    $env:FLYWAY_PASSWORD = $null
    return $r
}
function CopyDb {
    param([string]$Name)
    $null = Sql 'postgres' "DROP DATABASE IF EXISTS $Name;"
    return (Sql 'postgres' "CREATE DATABASE $Name TEMPLATE $TplDb;").ExitCode -eq 0
}
function DropDb { param([string]$Name) $null = Sql 'postgres' "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '$Name'; DROP DATABASE IF EXISTS $Name;" }

$script:Volumes = @()
function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) {
        if (-not $id) { continue }
        $mounts = (& docker inspect -f '{{json .Mounts}}' $id 2>$null | Out-String).Trim()
        try { $parsed = $mounts | ConvertFrom-Json; foreach ($mt in $parsed) { if ($mt.Type -eq 'volume' -and $mt.Name) { $script:Volumes += [string]$mt.Name } } } catch { }
        & docker rm -f -v $id 2>&1 | Out-Null
    }
    $nets = & docker network ls -q --filter "label=$Label" 2>$null
    foreach ($n in @($nets)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
}

function Jest {
    # Jest in-band with a JSON report: REAL exit code (-999 if the handle yielded none, 124 on the wall-clock bound),
    # failed assertion full names, suites that failed to RUN (compile / load errors).
    param([string]$Dir, [string[]]$Paths, [int]$WallMs = 600000)
    $log = [IO.Path]::GetTempFileName(); $json = [IO.Path]::GetTempFileName()
    $cmdLine = '/c npx jest --runInBand --json --outputFile="' + $json + '" ' + ($Paths -join ' ') + ' > "' + $log + '" 2>&1'
    $p = Start-Process -FilePath 'cmd.exe' -ArgumentList $cmdLine -WorkingDirectory $Dir -NoNewWindow -PassThru
    $null = $p.Handle
    if ($p.WaitForExit($WallMs)) { $code = $p.ExitCode; if ($code -isnot [int]) { $code = -999 } }
    else { & taskkill /PID $p.Id /T /F 2>&1 | Out-Null; $code = 124 }
    $out = Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue
    $failed = @(); $broken = @(); $passed = 0; $skipped = 0; $parsed = $false; $passedNames = @()
    try {
        $report = Get-Content -LiteralPath $json -Raw -ErrorAction Stop | ConvertFrom-Json
        $parsed = $true
        foreach ($suite in @($report.testResults)) {
            $assertions = @($suite.assertionResults)
            if ($suite.status -eq 'failed' -and $assertions.Count -eq 0) { $broken += $suite.name }
            foreach ($x in $assertions) {
                if ($x.status -eq 'failed') { $failed += [string]$x.fullName }
                elseif ($x.status -eq 'passed') { $passed++; $passedNames += [string]$x.fullName }
                else { $skipped++ }
            }
        }
    } catch { $parsed = $false }
    Remove-Item -LiteralPath $log, $json -ErrorAction SilentlyContinue
    return [pscustomobject]@{ Output = "$out"; ExitCode = $code; Failed = $failed; Broken = $broken; Passed = $passed; Skipped = $skipped; Parsed = $parsed; PassedNames = $passedNames }
}

# -- The SQL proof: named probes. Expect 'state:<SQLSTATE>' or 'out:<exact last line>'. ---------------------------------
#    {S} {G} {E} {D} {N} {RefS} {RefE} {Uri} are substituted. Every probe that changes data runs in a transaction it
#    rolls back (or, for NEWORG-COMMITTED, adds one synthetic organization).
$OffTriggers = "BEGIN; ALTER TABLE organization_graph_routing DISABLE TRIGGER USER;`n"
$NewOrg = "INSERT INTO organizations (id, name, slug, region, plan_id) SELECT '{ID}', 'S12-G3 {ID}', 's12g3-{ID}', 'eu-west', id FROM tenant_plans WHERE plan_code = '{PLAN}';"
function NewOrgSql { param([string]$Id, [string]$Plan) $NewOrg.Replace('{ID}', $Id).Replace('{PLAN}', $Plan) }
$RouteOf = "SELECT 'R=' || effective_engine || ':' || routing_state || ':' || revision FROM organization_graph_routing WHERE organization_id = '{ID}';"
function RouteOf { param([string]$Id) $RouteOf.Replace('{ID}', $Id) }
$Ctx = "SELECT set_config('app.current_organization_id', '{ID}', true) IS NOT NULL AS ctx \gset`n"
function Ctx { param([string]$Id) $Ctx.Replace('{ID}', $Id) }

$Probes = New-Object System.Collections.Generic.List[object]
function Probe { param([string]$Id, [string]$Expect, [string]$Text, [string]$Role) $Probes.Add([pscustomobject]@{ Id = $Id; Expect = $Expect; Text = $Text; Role = $Role }) }

# V045 posture
Probe 'V045-POSTURE' 'out:R=2/2' "SELECT 'R=' || count(*) FILTER (WHERE NOT p.prosecdef AND p.proconfig = ARRAY['search_path=pg_catalog'] AND NOT has_function_privilege('public', p.oid, 'EXECUTE')) || '/' || count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'public' AND p.proname LIKE 'organization%graph%routing%';"
Probe 'RLS-ENABLED-FORCED' 'out:R=true/true' "SELECT 'R=' || relrowsecurity || '/' || relforcerowsecurity FROM pg_class WHERE oid = 'public.organization_graph_routing'::regclass;"
Probe 'POLICY-CANONICAL' 'out:R=1/1' "SELECT 'R=' || count(*) || '/' || count(*) FILTER (WHERE polname = 'tenant_isolation' AND polcmd = '*' AND polpermissive AND pg_get_expr(polqual, polrelid) = '(organization_id = (NULLIF(current_setting(''app.current_organization_id''::text, true), ''''::text))::uuid)' AND pg_get_expr(polwithcheck, polrelid) = pg_get_expr(polqual, polrelid)) FROM pg_policy WHERE polrelid = 'public.organization_graph_routing'::regclass;"
Probe 'NO-GRAPH-NAME-COLUMN' 'out:R=0' "SELECT 'R=' || count(*) FROM pg_attribute WHERE attrelid = 'public.organization_graph_routing'::regclass AND attnum > 0 AND (attname LIKE '%graph_name%' OR attname LIKE '%namespace%' OR attname LIKE '%password%' OR attname LIKE '%secret%' OR attname LIKE '%token%');"

# Constraints, exercised directly (guard and updated_at triggers disabled inside a rolled-back transaction)
$ConstraintCases = [ordered]@{
    'CONSTRAINT-ENGINE'                 = "effective_engine = 'janusgraph'"
    'CONSTRAINT-STATE'                  = "routing_state = 'migrating'"
    'CONSTRAINT-TARGET-OUTSIDE'         = "routing_state = 'ready', target_engine = 'neo4j', neo4j_uri = '{Uri}', neo4j_credential_ref = '{RefS}'"
    'CONSTRAINT-MIGRATION-NO-TARGET'    = "routing_state = 'dual_write'"
    'CONSTRAINT-TARGET-EQ-EFFECTIVE'    = "routing_state = 'dual_write', target_engine = 'age'"
    'CONSTRAINT-PREVIOUS-OUTSIDE'       = "routing_state = 'ready', previous_engine = 'neo4j', previous_retained_until = now(), neo4j_uri = '{Uri}', neo4j_credential_ref = '{RefS}'"
    'CONSTRAINT-AGE-WITH-BINDING'       = "routing_state = 'ready', neo4j_uri = '{Uri}', neo4j_credential_ref = '{RefS}'"
    'CONSTRAINT-UNPROVISIONED-BINDING'  = "neo4j_uri = '{Uri}', neo4j_credential_ref = '{RefS}'"
    'CONSTRAINT-NEO4J-READY-NO-BINDING' = "effective_engine = 'neo4j', routing_state = 'ready'"
    'CONSTRAINT-HALF-BINDING'           = "effective_engine = 'neo4j', routing_state = 'ready', neo4j_uri = '{Uri}'"
    'CONSTRAINT-URI-USERINFO'           = "effective_engine = 'neo4j', routing_state = 'ready', neo4j_uri = 'neo4j+s://neo4j:hunter2@tenant.graph.example.com', neo4j_credential_ref = '{RefS}'"
    'CONSTRAINT-URI-NOTLS'              = "effective_engine = 'neo4j', routing_state = 'ready', neo4j_uri = 'neo4j://tenant.graph.example.com', neo4j_credential_ref = '{RefS}'"
    'CONSTRAINT-URI-QUERY'              = "effective_engine = 'neo4j', routing_state = 'ready', neo4j_uri = 'neo4j+s://tenant.graph.example.com?token=abc', neo4j_credential_ref = '{RefS}'"
    'CONSTRAINT-URI-FRAGMENT'           = "effective_engine = 'neo4j', routing_state = 'ready', neo4j_uri = 'neo4j+s://tenant.graph.example.com#pw', neo4j_credential_ref = '{RefS}'"
    'CONSTRAINT-URI-FILE'               = "effective_engine = 'neo4j', routing_state = 'ready', neo4j_uri = 'file:///etc/passwd', neo4j_credential_ref = '{RefS}'"
    'CONSTRAINT-CRED-PLAINTEXT'         = "effective_engine = 'neo4j', routing_state = 'ready', neo4j_uri = '{Uri}', neo4j_credential_ref = 'p4ssw0rd-plaintext'"
    'CONSTRAINT-CRED-OTHER-ORG'         = "effective_engine = 'neo4j', routing_state = 'ready', neo4j_uri = '{Uri}', neo4j_credential_ref = '{RefE}'"
}
foreach ($k in $ConstraintCases.Keys) {
    Probe $k 'state:23514' ($OffTriggers + "UPDATE organization_graph_routing SET $($ConstraintCases[$k]) WHERE organization_id = '{S}';`nROLLBACK;")
}
Probe 'CONSTRAINT-POSITIVE-CONTROL' 'out:R=ok' ($OffTriggers + "UPDATE organization_graph_routing SET effective_engine = 'neo4j', routing_state = 'ready', neo4j_uri = '{Uri}', neo4j_credential_ref = '{RefS}' WHERE organization_id = '{S}';`nSELECT 'R=ok';`nROLLBACK;")

# The guard: born from the plan, database-maintained revision, legal transitions only
$ReadyS = "UPDATE organization_graph_routing SET routing_state = 'ready' WHERE organization_id = '{S}';`n"
Probe 'GUARD-REVISION-WRITE' 'state:23514' "BEGIN; UPDATE organization_graph_routing SET revision = 7 WHERE organization_id = '{S}'; ROLLBACK;"
Probe 'GUARD-ORG-IMMUTABLE' 'state:23514' "BEGIN; UPDATE organization_graph_routing SET organization_id = '{N}01' WHERE organization_id = '{S}'; ROLLBACK;"
Probe 'GUARD-ILLEGAL-SKIP' 'state:23514' "BEGIN; UPDATE organization_graph_routing SET routing_state = 'dual_write', target_engine = 'neo4j', neo4j_uri = '{Uri}', neo4j_credential_ref = '{RefS}' WHERE organization_id = '{S}'; ROLLBACK;"
Probe 'GUARD-ILLEGAL-ENGINE-SWAP' 'state:23514' ("BEGIN; " + $ReadyS + "UPDATE organization_graph_routing SET effective_engine = 'neo4j', neo4j_uri = '{Uri}', neo4j_credential_ref = '{RefS}' WHERE organization_id = '{S}'; ROLLBACK;")
Probe 'GUARD-ILLEGAL-READY-TO-ROLLBACK' 'state:23514' ("BEGIN; " + $ReadyS + "UPDATE organization_graph_routing SET routing_state = 'rollback_window', effective_engine = 'neo4j', previous_engine = 'age', previous_retained_until = now(), neo4j_uri = '{Uri}', neo4j_credential_ref = '{RefS}' WHERE organization_id = '{S}'; ROLLBACK;")
$Lifecycle = "BEGIN; " + $ReadyS +
    "UPDATE organization_graph_routing SET routing_state = 'target_provisioning', target_engine = 'neo4j', neo4j_uri = '{Uri}', neo4j_credential_ref = '{RefS}' WHERE organization_id = '{S}';`n" +
    "UPDATE organization_graph_routing SET routing_state = 'dual_write' WHERE organization_id = '{S}';`n" +
    "UPDATE organization_graph_routing SET routing_state = 'rollback_window', effective_engine = 'neo4j', target_engine = NULL, previous_engine = 'age', previous_retained_until = now() + interval '30 days' WHERE organization_id = '{S}';`n"
Probe 'GUARD-LIFECYCLE-ROLLBACK' 'out:R=age:ready:6' ($Lifecycle + "UPDATE organization_graph_routing SET routing_state = 'ready', effective_engine = 'age', previous_engine = NULL, previous_retained_until = NULL, neo4j_uri = NULL, neo4j_credential_ref = NULL WHERE organization_id = '{S}';`n" + (RouteOf '{S}') + "`nROLLBACK;")
Probe 'GUARD-LIFECYCLE-FINALIZE' 'out:R=neo4j:ready:6' ($Lifecycle + "UPDATE organization_graph_routing SET routing_state = 'ready', previous_engine = NULL, previous_retained_until = NULL WHERE organization_id = '{S}';`n" + (RouteOf '{S}') + "`nROLLBACK;")
Probe 'GUARD-ABORT' 'out:R=age:ready:4' ("BEGIN; " + $ReadyS + "UPDATE organization_graph_routing SET routing_state = 'target_provisioning', target_engine = 'neo4j', neo4j_uri = '{Uri}', neo4j_credential_ref = '{RefS}' WHERE organization_id = '{S}';`nUPDATE organization_graph_routing SET routing_state = 'ready', target_engine = NULL, neo4j_uri = NULL, neo4j_credential_ref = NULL WHERE organization_id = '{S}';`n" + (RouteOf '{S}') + "`nROLLBACK;")
Probe 'GUARD-REDERIVE-PLAN' 'out:R=neo4j:unprovisioned:2' "BEGIN; UPDATE organizations SET plan_id = (SELECT id FROM tenant_plans WHERE plan_code = 'enterprise') WHERE id = '{G}';`nUPDATE organization_graph_routing SET effective_engine = 'neo4j' WHERE organization_id = '{G}';`n$(RouteOf '{G}')`nROLLBACK;"
Probe 'GUARD-REDERIVE-NONPLAN' 'state:23514' "BEGIN; UPDATE organization_graph_routing SET effective_engine = 'neo4j' WHERE organization_id = '{G}'; ROLLBACK;"
$Orphan = "BEGIN; SET LOCAL session_replication_role = replica;`n" + (NewOrgSql '{N}02' 'starter') + "`nSET LOCAL session_replication_role = origin;`n"
Probe 'GUARD-BORN-READY' 'state:23514' ($Orphan + "INSERT INTO organization_graph_routing (organization_id, effective_engine, routing_state) VALUES ('{N}02', 'age', 'ready'); ROLLBACK;")
Probe 'GUARD-BORN-WRONG-ENGINE' 'state:23514' ($Orphan + "INSERT INTO organization_graph_routing (organization_id, effective_engine, routing_state) VALUES ('{N}02', 'neo4j', 'unprovisioned'); ROLLBACK;")
Probe 'GUARD-BORN-OK' 'out:R=age:unprovisioned:1' ($Orphan + "INSERT INTO organization_graph_routing (organization_id, effective_engine, routing_state, revision) VALUES ('{N}02', 'age', 'unprovisioned', 9);`n" + (RouteOf '{N}02') + "`nROLLBACK;")

# The creation invariant
Probe 'NEWORG-ROUTE-PER-PLAN' 'out:R=age:unprovisioned:1|age:unprovisioned:1|neo4j:unprovisioned:1' ("BEGIN;`n" + (NewOrgSql '{N}10' 'starter') + "`n" + (NewOrgSql '{N}11' 'growth') + "`n" + (NewOrgSql '{N}12' 'enterprise') + "`nSELECT 'R=' || string_agg(effective_engine || ':' || routing_state || ':' || revision, '|' ORDER BY organization_id) FROM organization_graph_routing WHERE organization_id IN ('{N}10', '{N}11', '{N}12');`nROLLBACK;")
Probe 'NEWORG-COMMIT' 'out:R=done' ((NewOrgSql '{N}13' 'growth') + "`nSELECT 'R=done';")
Probe 'NEWORG-COMMITTED-HAS-ROUTE' 'out:R=1/1' "SELECT 'R=' || (SELECT count(*) FROM organizations WHERE id = '{N}13') || '/' || (SELECT count(*) FROM organization_graph_routing WHERE organization_id = '{N}13');"
Probe 'NEWORG-ROLLBACK' 'out:R=rolled-back' ("BEGIN;`n" + (NewOrgSql '{N}14' 'starter') + "`nROLLBACK;`nSELECT 'R=rolled-back';")
Probe 'NEWORG-ROLLBACK-NO-ORPHAN' 'out:R=0/0' "SELECT 'R=' || (SELECT count(*) FROM organizations WHERE id = '{N}14') || '/' || (SELECT count(*) FROM organization_graph_routing WHERE organization_id = '{N}14');"
Probe 'NEWORG-UNKNOWN-PLAN' 'state:23503' "INSERT INTO organizations (id, name, slug, region, plan_id) VALUES ('{N}15', 'x', 's12g3-{N}15', 'eu-west', gen_random_uuid());"
Probe 'NEWORG-UNKNOWN-PLAN-NOTHING-LEFT' 'out:R=0/0' "SELECT 'R=' || (SELECT count(*) FROM organizations WHERE id = '{N}15') || '/' || (SELECT count(*) FROM organization_graph_routing WHERE organization_id = '{N}15');"
Probe 'NEWORG-INVALID-PLAN-ENGINE' 'state:23514' ("BEGIN; ALTER TABLE tenant_plans DROP CONSTRAINT tenant_plans_graph_engine_check;`nINSERT INTO tenant_plans (plan_code, name, max_events_per_day, max_concurrent_ch_queries, graph_engine, embedding_policy, kafka_mode, kafka_byte_rate_bps, redis_quota_mb, hot_retention_days) VALUES ('s12g3_bogus', 'S12-G3 Bogus', 1, 1, 'janusgraph', 'selective', 'shared', 1, 1, 1);`n" + (NewOrgSql '{N}16' 's12g3_bogus') + "`nROLLBACK;")
Probe 'NEWORG-DUPLICATE' 'state:23505' (NewOrgSql '{S}' 'starter')
Probe 'NEWORG-DUPLICATE-ONE-ROUTE' 'out:R=1' "SELECT 'R=' || count(*) FROM organization_graph_routing WHERE organization_id = '{S}';"
Probe 'ROUTE-NO-DUPLICATE' 'state:23505' "INSERT INTO organization_graph_routing (organization_id, effective_engine, routing_state) VALUES ('{S}', 'age', 'unprovisioned');"
Probe 'ROUTE-NO-ORPHAN-INSERT' 'state:23503' "INSERT INTO organization_graph_routing (organization_id, effective_engine, routing_state) VALUES (gen_random_uuid(), 'age', 'unprovisioned');"
Probe 'ROUTE-NO-ORPHAN' 'out:R=0/0' ("BEGIN;`n" + (NewOrgSql '{N}17' 'starter') + "`nDELETE FROM organizations WHERE id = '{N}17';`nSELECT 'R=' || (SELECT count(*) FROM organization_graph_routing WHERE organization_id = '{N}17') || '/' || (SELECT count(*) FROM organization_graph_routing r WHERE NOT EXISTS (SELECT 1 FROM organizations o WHERE o.id = r.organization_id));`nROLLBACK;")
Probe 'ROUTE-DELETE-REFUSED' 'state:23000' "DELETE FROM organization_graph_routing WHERE organization_id = '{S}';"
Probe 'ROUTE-TRUNCATE-REFUSED' 'state:23000' 'TRUNCATE organization_graph_routing;'
Probe 'NEWORG-CREATOR-WITHOUT-ROUTE-AUTHORITY' 'state:42501' (NewOrgSql '{N}18' 'starter') 's12g3_org_creator_noauth_probe'
Probe 'NEWORG-CREATOR-WITHOUT-ROUTE-AUTHORITY-NOTHING-LEFT' 'out:R=0/0' "SELECT 'R=' || (SELECT count(*) FROM organizations WHERE id = '{N}18') || '/' || (SELECT count(*) FROM organization_graph_routing WHERE organization_id = '{N}18');"
Probe 'NEWORG-CREATOR-WITH-ROUTE-AUTHORITY' 'out:R=1|' ("BEGIN;`n" + (NewOrgSql '{N}19' 'growth') + "`nSELECT coalesce(current_setting('app.current_organization_id', true), '') AS after_ctx \gset`nRESET ROLE;`nSELECT 'R=' || (SELECT count(*) FROM organization_graph_routing WHERE organization_id = '{N}19') || '|' || :'after_ctx';`nROLLBACK;") 's12g3_org_creator_probe'
Probe 'NEWORG-FOREIGN-CONTEXT' 'state:42501' ("BEGIN;`n" + (Ctx '{S}') + (NewOrgSql '{N}20' 'starter') + "`nROLLBACK;") 's12g3_org_creator_probe'

# Plan change is not a cutover
Probe 'PLAN-CHANGE-NO-CUTOVER' 'out:R=age:unprovisioned:1' "BEGIN; UPDATE organizations SET plan_id = (SELECT id FROM tenant_plans WHERE plan_code = 'enterprise') WHERE id = '{G}';`n$(RouteOf '{G}')`nROLLBACK;"
Probe 'PLAN-CHANGE-READY-NO-CUTOVER' 'out:R=age:ready:2' ("BEGIN; " + $ReadyS + "UPDATE organizations SET plan_id = (SELECT id FROM tenant_plans WHERE plan_code = 'enterprise') WHERE id = '{S}';`n" + (RouteOf '{S}') + "`nROLLBACK;")
Probe 'PLAN-CHANGE-DOWN-NO-OVERWRITE' 'out:R=neo4j:unprovisioned:1' "BEGIN; UPDATE organizations SET plan_id = (SELECT id FROM tenant_plans WHERE plan_code = 'growth') WHERE id = '{E}';`n$(RouteOf '{E}')`nROLLBACK;"
Probe 'PLAN-DEFAULT-CHANGE-NO-CUTOVER' 'out:R=age:unprovisioned:1' "BEGIN; UPDATE tenant_plans SET graph_engine = 'neo4j' WHERE plan_code = 'growth';`n$(RouteOf '{G}')`nROLLBACK;"

# RLS: two organizations, both directions, no context, cross-org mutation (probe roles are NOBYPASSRLS, own nothing)
$Count = "SELECT 'R=' || coalesce(string_agg(organization_id::text, ',' ORDER BY organization_id), '') FROM organization_graph_routing;"
Probe 'RLS-A-READS-A' 'out:R={S}' ("BEGIN;`n" + (Ctx '{S}') + $Count + "`nROLLBACK;") 's12g3_route_reader_probe'
Probe 'RLS-B-READS-B' 'out:R={E}' ("BEGIN;`n" + (Ctx '{E}') + $Count + "`nROLLBACK;") 's12g3_route_reader_probe'
Probe 'RLS-A-READS-B' 'out:R=0' ("BEGIN;`n" + (Ctx '{S}') + "SELECT 'R=' || count(*) FROM organization_graph_routing WHERE organization_id = '{E}';`nROLLBACK;") 's12g3_route_reader_probe'
Probe 'RLS-B-READS-A' 'out:R=0' ("BEGIN;`n" + (Ctx '{E}') + "SELECT 'R=' || count(*) FROM organization_graph_routing WHERE organization_id = '{S}';`nROLLBACK;") 's12g3_route_reader_probe'
Probe 'RLS-NO-CONTEXT' 'out:R=' $Count 's12g3_route_reader_probe'
Probe 'RLS-EMPTY-CONTEXT' 'out:R=' ("BEGIN;`n" + (Ctx '') + $Count + "`nROLLBACK;") 's12g3_route_reader_probe'
$Mutate = "WITH u AS (UPDATE organization_graph_routing SET updated_at = updated_at WHERE organization_id = '{T}' RETURNING 1), d AS (DELETE FROM organization_graph_routing WHERE organization_id = '{T}' RETURNING 1) SELECT 'R=' || (SELECT count(*) FROM u) || '/' || (SELECT count(*) FROM d);"
Probe 'RLS-A-MUTATES-B' 'out:R=0/0' ("BEGIN;`n" + (Ctx '{S}') + $Mutate.Replace('{T}', '{E}') + "`nROLLBACK;") 's12g3_route_writer_probe'
Probe 'RLS-B-MUTATES-A' 'out:R=0/0' ("BEGIN;`n" + (Ctx '{E}') + $Mutate.Replace('{T}', '{S}') + "`nROLLBACK;") 's12g3_route_writer_probe'
Probe 'RLS-MUTATION-CONTROL' 'out:R=1' ("BEGIN;`n" + (Ctx '{S}') + "WITH u AS (UPDATE organization_graph_routing SET updated_at = updated_at WHERE organization_id = '{S}' RETURNING 1) SELECT 'R=' || count(*) FROM u;`nROLLBACK;") 's12g3_route_writer_probe'

# The resolver's least privilege (after the committed grants)
Probe 'ROLE-RESOLVE-POSTURE' 'out:R=true/false/false/false/false/false/false/0/0' "SELECT 'R=' || rolcanlogin || '/' || rolsuper || '/' || rolbypassrls || '/' || rolinherit || '/' || rolcreatedb || '/' || rolcreaterole || '/' || rolreplication || '/' || (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid) || '/' || ((SELECT count(*) FROM pg_class WHERE relowner = r.oid) + (SELECT count(*) FROM pg_proc WHERE proowner = r.oid) + (SELECT count(*) FROM pg_namespace WHERE nspowner = r.oid)) FROM pg_roles r WHERE rolname = 'orqentra_resolve';"
Probe 'ROLE-RESOLVE-ROUTE-SURFACE' 'out:R=SELECT:effective_engine,organization_id,routing_state|0|false' "SELECT 'R=' || (SELECT string_agg(DISTINCT a.privilege_type, ',') || ':' || string_agg(att.attname::text, ',' ORDER BY att.attname::text) FROM pg_attribute att, LATERAL aclexplode(att.attacl) a WHERE att.attrelid = 'public.organization_graph_routing'::regclass AND a.grantee = 'orqentra_resolve'::regrole) || '|' || (SELECT count(*) FROM pg_class c, LATERAL aclexplode(c.relacl) a WHERE a.grantee = 'orqentra_resolve'::regrole) || '|' || has_schema_privilege('orqentra_resolve', 'public', 'CREATE');"
Probe 'ROLE-RESOLVE-READ' 'out:R={S}:age:unprovisioned' ("BEGIN;`n" + (Ctx '{S}') + "SELECT 'R=' || organization_id || ':' || effective_engine || ':' || routing_state FROM organization_graph_routing;`nROLLBACK;") 'orqentra_resolve'
Probe 'ROLE-RESOLVE-CROSS-ORG' 'out:R=0' ("BEGIN;`n" + (Ctx '{S}') + "SELECT 'R=' || count(*) FROM organization_graph_routing WHERE organization_id = '{E}';`nROLLBACK;") 'orqentra_resolve'
Probe 'ROLE-RESOLVE-NO-CONTEXT' 'out:R=0' "SELECT 'R=' || count(*) FROM organization_graph_routing;" 'orqentra_resolve'
Probe 'ROLE-RESOLVE-NO-VAULT-REF' 'state:42501' 'SELECT neo4j_credential_ref FROM organization_graph_routing;' 'orqentra_resolve'
Probe 'ROLE-RESOLVE-NO-ENDPOINT' 'state:42501' 'SELECT neo4j_uri FROM organization_graph_routing;' 'orqentra_resolve'
Probe 'ROLE-RESOLVE-NO-TARGET' 'state:42501' 'SELECT target_engine, revision FROM organization_graph_routing;' 'orqentra_resolve'
Probe 'ROLE-RESOLVE-NO-INSERT' 'state:42501' "INSERT INTO organization_graph_routing (organization_id, effective_engine, routing_state) SELECT '{S}', 'age', 'unprovisioned' WHERE false;" 'orqentra_resolve'
Probe 'ROLE-RESOLVE-NO-UPDATE' 'state:42501' ("BEGIN;`n" + (Ctx '{S}') + "UPDATE organization_graph_routing SET effective_engine = effective_engine WHERE organization_id = '{S}';`nROLLBACK;") 'orqentra_resolve'
Probe 'ROLE-RESOLVE-NO-DELETE' 'state:42501' 'DELETE FROM organization_graph_routing WHERE false;' 'orqentra_resolve'
Probe 'ROLE-RESOLVE-NO-TRUNCATE' 'state:42501' 'TRUNCATE organization_graph_routing;' 'orqentra_resolve'
Probe 'ROLE-RESOLVE-NO-PLANS' 'state:42501' 'SELECT graph_engine FROM tenant_plans;' 'orqentra_resolve'
Probe 'ROLE-RESOLVE-NO-ORG-WRITE' 'state:42501' 'UPDATE organizations SET plan_id = plan_id WHERE false;' 'orqentra_resolve'

function Invoke-Proof {
    # Runs every probe against one database; returns the list of FAILED probe ids (and prints each result when -Show).
    param([string]$Database, [switch]$Show)
    $failed = New-Object System.Collections.Generic.List[string]
    foreach ($p in $Probes) {
        $text = $p.Text.Replace('{S}', $OrgS).Replace('{G}', $OrgG).Replace('{E}', $OrgE).Replace('{D}', $OrgD).Replace('{N}', $OrgN).Replace('{RefS}', $RefS).Replace('{RefE}', $RefE).Replace('{Uri}', $Uri)
        $expect = $p.Expect.Replace('{S}', $OrgS).Replace('{E}', $OrgE)
        $r = Sql $Database $text $p.Role
        if ($expect.StartsWith('state:')) {
            $ok = ($r.ExitCode -ne 0) -and ($r.State -eq $expect.Substring(6))
            $seen = "exit $($r.ExitCode), SQLSTATE $($r.State)"
        } else {
            $lines = @(($r.Output -split "`n") | Where-Object { $_ -match '^R=' })
            $last = if ($lines.Count -gt 0) { $lines[$lines.Count - 1] } else { '<none>' }
            $ok = ($r.ExitCode -eq 0) -and ($last -eq $expect.Substring(4))
            $seen = "exit $($r.ExitCode), '$last'"
        }
        if (-not $ok) { $failed.Add($p.Id) }
        if ($Show) { Check "$($p.Id) ($seen)" $ok ($r.Output) }
    }
    return ,$failed
}

$Seed = @"
INSERT INTO organizations (id, name, slug, region, plan_id) SELECT '$OrgS', 'S12-G3 Starter', 's12g3-starter', 'eu-west', id FROM tenant_plans WHERE plan_code = 'starter';
INSERT INTO organizations (id, name, slug, region, plan_id) SELECT '$OrgG', 'S12-G3 Growth', 's12g3-growth', 'eu-west', id FROM tenant_plans WHERE plan_code = 'growth';
INSERT INTO organizations (id, name, slug, region, plan_id) SELECT '$OrgE', 'S12-G3 Enterprise', 's12g3-enterprise', 'eu-west', id FROM tenant_plans WHERE plan_code = 'enterprise';
INSERT INTO organizations (id, name, slug, region, plan_id, deleted_at) SELECT '$OrgD', 'S12-G3 Deleted', 's12g3-deleted', 'eu-west', id, now() FROM tenant_plans WHERE plan_code = 'growth';
"@
$ProbeRoles = @"
DO `$`$ BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname LIKE 's12g3%') THEN RAISE EXCEPTION 'stale S12-G3 probe roles'; END IF;
END `$`$;
CREATE ROLE s12g3_route_reader_probe NOLOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT;
CREATE ROLE s12g3_route_writer_probe NOLOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT;
CREATE ROLE s12g3_org_creator_probe NOLOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT;
CREATE ROLE s12g3_org_creator_noauth_probe NOLOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT;
"@
$ProbeGrants = @"
GRANT USAGE ON SCHEMA public TO s12g3_route_reader_probe, s12g3_route_writer_probe, s12g3_org_creator_probe, s12g3_org_creator_noauth_probe;
GRANT SELECT ON public.organization_graph_routing TO s12g3_route_reader_probe;
GRANT SELECT, UPDATE, DELETE ON public.organization_graph_routing TO s12g3_route_writer_probe;
GRANT SELECT, INSERT ON public.organizations TO s12g3_org_creator_probe, s12g3_org_creator_noauth_probe;
GRANT SELECT ON public.tenant_plans TO s12g3_org_creator_probe, s12g3_org_creator_noauth_probe;
GRANT INSERT (organization_id, effective_engine, routing_state) ON public.organization_graph_routing TO s12g3_org_creator_probe;
"@
function Prepare-Upgraded {
    # A copy of the V044 template, V045 alone, the committed resolver grants, the probe grants. Returns a status object.
    param([string]$Name)
    $copied = CopyDb $Name
    $mig = Flyway $Name 'migrate'
    $grant = RunFile $ResGrant $Name
    $probe = Sql $Name $ProbeGrants
    return [pscustomobject]@{ Copied = $copied; Migrate = $mig; Grant = $grant; Probe = $probe
                              Ok = $copied -and ($mig.ExitCode -eq 0) -and ($grant.ExitCode -eq 0) -and ($probe.ExitCode -eq 0) }
}

# -- The S12-G3 mutation matrix: [name, expected probe / test, runner, file (repo-relative), find, replace] -------------
#    runner: sql (fresh copy of the V044 template + the mutated sources; ITS probe must fail, the migration must succeed)
#            resolve | resolve-int | graph (Jest; a test whose full name contains the expected text must fail; no broken suite)
#            static (the BUILD-ORDER check)
$MV = 'migrations/postgresql/V045__organization_graph_routing_authority.sql'
$MG = 'infra/docker/postgres/operator/orqentra_resolve_grants.sql'
$RR = 'services/orqentra-resolve/src/routing'
$GS = 'packages/shared-graph/src/graph-routing.ts'
$PostureBlock = "    IF NOT (SELECT c.relrowsecurity AND c.relforcerowsecurity FROM pg_catalog.pg_class c"
$Mutations = @(
    @('resolver hardcodes age again', 'emits graph_engine = the route engine (neo4j)', 'resolve', "$RR/routing-config.service.ts",
      'return { graph_engine: route.engine, kafka_topic_mode: KAFKA_TOPIC_MODE };', "return { graph_engine: 'age', kafka_topic_mode: KAFKA_TOPIC_MODE };"),
    @('missing route falls back to age', 'route_missing (never a default engine)', 'resolve', "$RR/graph-route.ts",
      "if (rows.length === 0) throw new GraphRoutingError('route_missing');", "if (rows.length === 0) return Object.freeze({ organizationId, engine: 'age' as const });"),
    @('missing route falls back to the plan default (reads tenant_plans)', 'RS-MISSING', 'resolve-int', "$RR/pg-graph-route-reader.ts",
      "        await client.query(GRAPH_ROUTE_SQL.commit);", "        if (rows.length === 0) ({ rows } = await client.query(""SELECT `$1::text AS organization_id, p.graph_engine AS effective_engine, 'ready' AS routing_state FROM public.organizations o JOIN public.tenant_plans p ON p.id = o.plan_id WHERE o.id = `$1::uuid"", [organizationId]));`n        await client.query(GRAPH_ROUTE_SQL.commit);"),
    @('route read without tenant context', 'RS-AGE', 'resolve-int', "$RR/pg-graph-route-reader.ts",
      "        const context = await client.query(GRAPH_ROUTE_SQL.setTenant, [organizationId]);", "        const context = { rows: [{ organization_id: organizationId }] };"),
    @('not-ready route treated as ready (resolver)', 'route_not_ready (its engine serves nothing yet)', 'resolve', "$RR/graph-route.ts",
      "export const SERVE_READY_STATES: ReadonlySet<GraphRoutingState> = new Set<GraphRoutingState>([`n  'ready',", "export const SERVE_READY_STATES: ReadonlySet<GraphRoutingState> = new Set<GraphRoutingState>([`n  'unprovisioned',`n  'ready',"),
    @('Vault reference leaked into the routing wire DTO', 'carries only graph_engine and kafka_topic_mode', 'resolve', "$RR/routing-config.service.ts",
      "  kafka_topic_mode: 'priority' | 'bulk';`n}", "  kafka_topic_mode: 'priority' | 'bulk';`n  neo4j_credential_ref?: string;`n}"),
    @('Neo4j route falls back to AGE (selector)', 'NEVER the AGE adapter', 'graph', $GS,
      "if (adapter === undefined) throw new GraphRoutingError('engine_unavailable');", "if (adapter === undefined) return this.adapters.age as TClient;"),
    @('route state ignored by client selection', 'route_not_ready (never AGE)', 'graph', $GS,
      "    if (!SERVE_READY_STATES.has(route.state)) throw new GraphRoutingError('route_not_ready');`n", ''),
    @('missing route falls back to AGE (selector)', 'route_missing (never AGE)', 'graph', $GS,
      "if (route === null) throw new GraphRoutingError('route_missing');", "if (route === null) return this.adapters.age as TClient;"),
    @('RLS removed', 'RLS-A-READS-B', 'sql', $MV,
      "ALTER TABLE public.organization_graph_routing ENABLE ROW LEVEL SECURITY;`n", '', $PostureBlock, "    IF false AND NOT (SELECT c.relrowsecurity AND c.relforcerowsecurity FROM pg_catalog.pg_class c"),
    @('FORCE RLS removed', 'RLS-ENABLED-FORCED', 'sql', $MV,
      "ALTER TABLE public.organization_graph_routing FORCE ROW LEVEL SECURITY;`n", '', $PostureBlock, "    IF false AND NOT (SELECT c.relrowsecurity AND c.relforcerowsecurity FROM pg_catalog.pg_class c"),
    @('cross-org read: tenant policy made permissive', 'RLS-A-READS-B', 'sql', $MV,
      "    USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)`n    WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);", "    USING      (true)`n    WITH CHECK (true);"),
    @('resolver gains UPDATE', 'ROLE-RESOLVE-NO-UPDATE', 'sql', $MG,
      'APPEND', 'GRANT UPDATE (effective_engine) ON public.organization_graph_routing TO orqentra_resolve;'),
    @('resolver gains DELETE', 'ROLE-RESOLVE-NO-DELETE', 'sql', $MG,
      'APPEND', 'GRANT DELETE ON public.organization_graph_routing TO orqentra_resolve;'),
    @('resolver gains INSERT', 'ROLE-RESOLVE-NO-INSERT', 'sql', $MG,
      'APPEND', 'GRANT INSERT (organization_id, effective_engine, routing_state) ON public.organization_graph_routing TO orqentra_resolve;'),
    @('resolver reads the Vault reference', 'ROLE-RESOLVE-NO-VAULT-REF', 'sql', $MG,
      'APPEND', 'GRANT SELECT (neo4j_credential_ref) ON public.organization_graph_routing TO orqentra_resolve;'),
    @('organization can exist without a route (creation trigger removed)', 'NEWORG-COMMITTED-HAS-ROUTE', 'sql', $MV,
      "CREATE TRIGGER organization_graph_routing_establish`n    AFTER INSERT ON public.organizations`n    FOR EACH ROW EXECUTE FUNCTION public.organization_graph_routing_establish();", '-- (removed)'),
    @('route can exist without its organization (foreign key removed)', 'ROUTE-NO-ORPHAN', 'sql', $MV,
      "    CONSTRAINT organization_graph_routing_organization_fkey`n        FOREIGN KEY (organization_id) REFERENCES public.organizations (id) ON DELETE CASCADE,`n", ''),
    @('duplicate organization route possible (primary key removed)', 'ROUTE-NO-DUPLICATE', 'sql', $MV,
      "    CONSTRAINT organization_graph_routing_pkey PRIMARY KEY (organization_id),`n", ''),
    @('plan change silently changes the effective engine', 'PLAN-CHANGE-NO-CUTOVER', 'sql', $MV,
      'APPEND', "CREATE FUNCTION public.s12g3_mutant_follow_plan() RETURNS TRIGGER LANGUAGE plpgsql AS `$m`$ BEGIN UPDATE public.organization_graph_routing r SET effective_engine = p.graph_engine FROM public.tenant_plans p WHERE p.id = NEW.plan_id AND r.organization_id = NEW.id; RETURN NULL; END `$m`$;`nCREATE TRIGGER s12g3_mutant_follow_plan AFTER UPDATE OF plan_id ON public.organizations FOR EACH ROW EXECUTE FUNCTION public.s12g3_mutant_follow_plan();"),
    @('invalid engine accepted', 'CONSTRAINT-ENGINE', 'sql', $MV,
      "CHECK (effective_engine IN ('age', 'neo4j')),", "CHECK (effective_engine IN ('age', 'neo4j', 'janusgraph')),"),
    @('invalid migration state accepted', 'CONSTRAINT-STATE', 'sql', $MV,
      "CHECK (routing_state IN ('unprovisioned', 'ready', 'target_provisioning', 'dual_write', 'rollback_window')),", "CHECK (routing_state IN ('unprovisioned', 'ready', 'target_provisioning', 'dual_write', 'rollback_window', 'migrating')),"),
    @('plaintext credential accepted', 'CONSTRAINT-CRED-PLAINTEXT', 'sql', $MV,
      "        CHECK (neo4j_credential_ref IS NULL`n               OR (", "        CHECK (neo4j_credential_ref IS NOT NULL OR neo4j_credential_ref IS NULL`n               OR ("),
    @('URI user info accepted', 'CONSTRAINT-URI-USERINFO', 'sql', $MV,
      "neo4j_uri ~ '^neo4j[+]s://[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?([.][a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+(:[0-9]{1,5})?$'", "neo4j_uri ~ '^neo4j[+]s://.+$'"),
    @('target engine ambiguity accepted (target == effective)', 'CONSTRAINT-TARGET-EQ-EFFECTIVE', 'sql', $MV,
      "               AND target_engine IS DISTINCT FROM effective_engine),", '               ),'),
    @('not-ready route born ready (guard accepts any initial state)', 'GUARD-BORN-READY', 'sql', $MV,
      "        IF NEW.routing_state IS DISTINCT FROM 'unprovisioned'`n           OR NEW.target_engine", "        IF NEW.target_engine"),
    @('PUBLIC EXECUTE restored on a routing helper', 'V045-POSTURE', 'sql', $MV,
      'APPEND', 'GRANT EXECUTE ON FUNCTION public.organization_graph_routing_establish() TO PUBLIC;'),
    @('mutation source touches docs/02_BUILD_ORDER.md', 'BUILD-ORDER-UNCHANGED', 'static', $BuildOrder,
      'APPEND', '<!-- S12-G3 mutation probe -->')
)

function BuildOrderUnchanged {
    $head = (Native 'git' @('-C', $RepoRoot, 'rev-parse', "HEAD:$BuildOrder")).Output
    $work = (Native 'git' @('-C', $RepoRoot, 'hash-object', $BuildOrder)).Output
    return ($head -match '^[0-9a-f]{40}$') -and ($head -eq $work)
}

$shaBefore = @{}
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan
    foreach ($f in $FenceBoot, $SchedBoot, $ResBoot, $ResGrant, $V044, $V045) { Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f) }
    Check 'V044 is its frozen bytes' ((Sha $V044) -eq $V044Sha)
    $vers = @(Get-ChildItem -LiteralPath $Migrations -Filter 'V*.sql' | ForEach-Object { if ($_.Name -match '^V(\d+)__') { [int]$Matches[1] } })
    Check 'exactly one V045 and nothing later' ((@($vers | Where-Object { $_ -eq 45 }).Count -eq 1) -and ((($vers | Measure-Object -Maximum).Maximum) -eq 45))
    Check 'BUILD-ORDER-UNCHANGED: docs/02_BUILD_ORDER.md equals HEAD' (BuildOrderUnchanged)
    Check "host port $HostPort is free" (-not (Get-NetTCPConnection -LocalPort $HostPort -State Listen -ErrorAction SilentlyContinue))
    $free = FreeMb
    Check "resource gate: free host RAM $free MB >= $MinFreeMb MB" ($free -ge $MinFreeMb)
    foreach ($m in $Mutations) { $p = Join-Path $RepoRoot $m[3]; if (-not $shaBefore.ContainsKey($p)) { $shaBefore[$p] = Sha $p } }
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to create the disposable cluster.' }

    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. One disposable cluster (plain postgres:16-alpine, no AGE) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $startedId = (Native 'docker' @('run', '-d', '--name', $Container, '--label', $Label, '--network', $Network,
                 '-e', "POSTGRES_USER=$Owner", '-e', 'POSTGRES_PASSWORD', '-e', "POSTGRES_DB=$TplDb",
                 '-v', "${InitDir}:/docker-entrypoint-initdb.d:ro", '-p', "127.0.0.1:${HostPort}:5432", $Image)).Output
    $env:POSTGRES_PASSWORD = $null
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((Scalar 'postgres' 'SELECT 1') -eq '1') }
    Start-Sleep -Milliseconds 1500
    for ($i = 0; $i -lt 30 -and ((Scalar 'postgres' 'SELECT 1') -ne '1'); $i++) { Start-Sleep -Milliseconds 1000 }
    Check 'disposable cluster accepts connections' $ready
    $inspectId = (Native 'docker' @('inspect', '-f', '{{.Id}}', $Container)).Output
    $binding = @(((Native 'docker' @('inspect', '-f', '{{json .HostConfig.PortBindings}}', $Container)).Output | ConvertFrom-Json).'5432/tcp')
    Check 'the container spoken to is the one this run started' ($startedId -and $inspectId -eq $startedId)
    Check "the only published port is 127.0.0.1:$HostPort" (($binding.Count -eq 1) -and ($binding[0].HostIp -eq '127.0.0.1') -and ($binding[0].HostPort -eq "$HostPort"))
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }
    Check 'committed F2a fence-owner bootstrap' ((RunFile $FenceBoot $TplDb).ExitCode -eq 0)
    Check 'committed scheduler bootstrap' ((RunFile $SchedBoot $TplDb).ExitCode -eq 0)
    Check 'committed resolver bootstrap (orqentra_resolve: LOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT ...)' ((RunFile $ResBoot $TplDb).ExitCode -eq 0)
    Check 'test-only probe roles (NOLOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT)' ((Sql 'postgres' $ProbeRoles).ExitCode -eq 0)

    Write-Host ''
    Write-Host '=== 2A. FRESH install: Flyway V001 -> V045 on an empty database ===' -ForegroundColor Cyan
    Check 'fresh database created' ((Sql 'postgres' "CREATE DATABASE $FreshDb;").ExitCode -eq 0)
    $fm = Flyway $FreshDb 'migrate'
    Check "fresh migrate exit 0 (found $($fm.ExitCode))" ($fm.ExitCode -eq 0) ($fm.Output)
    Check 'fresh head 045, 45 successful versions, 0 failed' ((Scalar $FreshDb "SELECT max(version) || '/' || count(*) FILTER (WHERE success AND version IS NOT NULL) || '/' || count(*) FILTER (WHERE NOT success) FROM flyway_schema_history") -eq '045/45/0')
    Check 'fresh: every organization (the V018 seed) has exactly one plan-derived unprovisioned route' ((Scalar $FreshDb "SELECT string_agg(o.slug || ':' || r.effective_engine || ':' || r.routing_state, ',') || '/' || (SELECT count(*) FROM organization_graph_routing) || '/' || (SELECT count(*) FROM organizations) FROM organizations o JOIN organization_graph_routing r ON r.organization_id = o.id") -eq 'org-integration-test-001:neo4j:unprovisioned/1/1')
    $fv = Flyway $FreshDb 'validate'
    Check "fresh flyway validate exit 0 (found $($fv.ExitCode))" ($fv.ExitCode -eq 0) ($fv.Output)
    $fr = Flyway $FreshDb 'migrate'
    Check 'fresh rerun is a no-op: exit 0, still exactly one V045 row' (($fr.ExitCode -eq 0) -and ((Scalar $FreshDb "SELECT count(*) FROM flyway_schema_history WHERE version = '045'") -eq '1'))
    $freshChecksum = Scalar $FreshDb "SELECT checksum FROM flyway_schema_history WHERE version = '045' AND success"

    Write-Host ''
    Write-Host '=== 2B. UPGRADE shape: template through V044 + synthetic organizations, then V045 alone ===' -ForegroundColor Cyan
    $tm = Flyway $TplDb 'migrate' '044'
    Check "template migrate to V044 exit 0 (found $($tm.ExitCode))" ($tm.ExitCode -eq 0) ($tm.Output)
    Check 'template head is V044, 0 failed' ((Scalar $TplDb "SELECT max(version) || '/' || count(*) FILTER (WHERE NOT success) FROM flyway_schema_history") -eq '044/0')
    Check 'synthetic Starter / Growth / Enterprise / soft-deleted Growth organizations seeded' ((Sql $TplDb $Seed).ExitCode -eq 0)
    $orgsBefore = Scalar $TplDb 'SELECT count(*) FROM organizations'
    $orgDigest = "SELECT md5(string_agg(o::text, '|' ORDER BY o.id)) FROM organizations o"
    $digestBefore = Scalar $TplDb $orgDigest
    $v044Checksum = Scalar $TplDb "SELECT checksum FROM flyway_schema_history WHERE version = '044'"
    Check "template holds $orgsBefore organizations (V018 seed + 4 synthetic)" ($orgsBefore -eq '5')
    $null = Sql 'postgres' "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '$TplDb' AND pid <> pg_backend_pid();"
    $prep = Prepare-Upgraded $MainDb
    Check "V045 applied to the upgraded copy (exit $($prep.Migrate.ExitCode))" ($prep.Migrate.ExitCode -eq 0) ($prep.Migrate.Output)
    Check 'history: V044 checksum unchanged, exactly one successful V045, 0 failed, head 045' ((Scalar $MainDb "SELECT (SELECT checksum FROM flyway_schema_history WHERE version = '044') || '/' || count(*) FILTER (WHERE version = '045' AND success) || '/' || count(*) FILTER (WHERE NOT success) || '/' || max(version) FROM flyway_schema_history") -eq "$v044Checksum/1/0/045")
    Check 'V045 Flyway checksum identical on the fresh and the upgrade path' (($freshChecksum -match '^-?[0-9]+$') -and ($freshChecksum -eq (Scalar $MainDb "SELECT checksum FROM flyway_schema_history WHERE version = '045'")))
    Check "BACKFILL-COUNT: $orgsBefore organizations before -> $orgsBefore routes after, 1:1, no duplicates" ((Scalar $MainDb "SELECT (SELECT count(*) FROM organization_graph_routing) || '/' || (SELECT count(DISTINCT organization_id) FROM organization_graph_routing) || '/' || (SELECT count(*) FROM organizations o WHERE EXISTS (SELECT 1 FROM organization_graph_routing r WHERE r.organization_id = o.id))") -eq "$orgsBefore/$orgsBefore/$orgsBefore")
    Check 'BACKFILL-POLICY: starter/growth -> age, enterprise -> neo4j; all unprovisioned, revision 1 (soft-deleted included)' ((Scalar $MainDb "SELECT string_agg(o.slug || ':' || r.effective_engine || ':' || r.routing_state || ':' || r.revision, ',' ORDER BY o.slug COLLATE ""C"") FROM organizations o JOIN organization_graph_routing r ON r.organization_id = o.id") -eq 'org-integration-test-001:neo4j:unprovisioned:1,s12g3-deleted:age:unprovisioned:1,s12g3-enterprise:neo4j:unprovisioned:1,s12g3-growth:age:unprovisioned:1,s12g3-starter:age:unprovisioned:1')
    Check 'no data loss: organizations rows byte-identical before and after V045' ($digestBefore -and ($digestBefore -eq (Scalar $MainDb $orgDigest)))
    $mv = Flyway $MainDb 'validate'
    Check "upgrade flyway validate exit 0 (found $($mv.ExitCode))" ($mv.ExitCode -eq 0) ($mv.Output)
    $mr = Flyway $MainDb 'migrate'
    Check 'upgrade rerun is a no-op: exit 0, still exactly one V045 row' (($mr.ExitCode -eq 0) -and ((Scalar $MainDb "SELECT count(*) FROM flyway_schema_history WHERE version = '045'") -eq '1'))

    Write-Host ''
    Write-Host '=== 2C. CORRUPT plan: an unsupported plan engine fails V045; no route is guessed ===' -ForegroundColor Cyan
    Check 'corrupt copy created' (CopyDb $CorruptDb)
    Check 'plan corrupted (CHECK dropped, growth -> janusgraph) in the disposable copy only' ((Sql $CorruptDb "ALTER TABLE tenant_plans DROP CONSTRAINT tenant_plans_graph_engine_check; UPDATE tenant_plans SET graph_engine = 'janusgraph' WHERE plan_code = 'growth';").ExitCode -eq 0)
    $cm = Flyway $CorruptDb 'migrate'
    Check "V045 refuses the unsupported plan engine (exit $($cm.ExitCode), names the refusal)" (($cm.ExitCode -ne 0) -and ($cm.Output -match 'unsupported graph_engine'))
    Check 'nothing left behind: no routing table, no V045 history row, head still 044' ((Scalar $CorruptDb "SELECT (to_regclass('public.organization_graph_routing') IS NULL) || '/' || count(*) FILTER (WHERE version = '045') || '/' || max(version) FROM flyway_schema_history") -eq 'true/0/044')
    DropDb $CorruptDb

    Write-Host ''
    Write-Host '=== 3. The committed orqentra_resolve grants (S13-2 matrix + the S12-G3 route read) ===' -ForegroundColor Cyan
    Check "GRANTS-APPLY: orqentra_resolve_grants.sql exit 0 on the V045 database (found $($prep.Grant.ExitCode))" ($prep.Grant.ExitCode -eq 0) ($prep.Grant.Output)
    Check 'test-only probe grants' ($prep.Probe.ExitCode -eq 0) ($prep.Probe.Output)
    $v044Only = 'orq_routing_vfour_test'
    $null = CopyDb $v044Only
    $gr44 = RunFile $ResGrant $v044Only
    Check 'the grants refuse a V044-only database (V045 absent)' (($gr44.ExitCode -ne 0) -and ($gr44.Output -match 'V044 / V045 are not applied'))
    DropDb $v044Only

    Write-Host ''
    Write-Host '=== 4. SQL proof (named probes) ===' -ForegroundColor Cyan
    $proofFailed = Invoke-Proof $MainDb -Show
    Check "SQL proof: $($Probes.Count) probes, $($proofFailed.Count) failed" ($proofFailed.Count -eq 0) ($proofFailed -join ', ')

    Write-Host ''
    Write-Host '=== 5. Resolver routing path + engine selection (focused) ===' -ForegroundColor Cyan
    $setup = @"
UPDATE organization_graph_routing SET routing_state = 'ready' WHERE organization_id = '$OrgS';
UPDATE organization_graph_routing SET routing_state = 'ready', neo4j_uri = '$Uri', neo4j_credential_ref = '$RefE' WHERE organization_id = '$OrgE';
ALTER ROLE orqentra_resolve PASSWORD '$ResolvePw';
SELECT 'R=' || string_agg(organization_id || ':' || effective_engine || ':' || routing_state, ',' ORDER BY organization_id) FROM organization_graph_routing WHERE organization_id IN ('$OrgS', '$OrgG', '$OrgE');
"@
    $st = Sql $MainDb $setup
    Check 'integration routes: Starter READY age, Enterprise READY neo4j (reference only, never contacted), Growth UNPROVISIONED' (($st.ExitCode -eq 0) -and ($st.Output -match "R=${OrgS}:age:ready,${OrgG}:age:unprovisioned,${OrgE}:neo4j:ready"))
    $env:ORQENTRA_ROUTING_TEST_HOST = '127.0.0.1'
    $env:ORQENTRA_ROUTING_TEST_PORT = "$HostPort"
    $env:ORQENTRA_ROUTING_TEST_DATABASE = $MainDb
    $env:ORQENTRA_ROUTING_TEST_RESOLVE_PASSWORD = $ResolvePw
    $env:ORQENTRA_ROUTING_TEST_ORG_READY_AGE = $OrgS
    $env:ORQENTRA_ROUTING_TEST_ORG_READY_NEO4J = $OrgE
    $env:ORQENTRA_ROUTING_TEST_ORG_UNPROVISIONED = $OrgG
    $ri = Jest $ResolveDir (@($ResolveInt) + $ResolveUnit)
    Check "resolver routing specs exit 0 (found $($ri.ExitCode)); $($ri.Passed) passed, $($ri.Skipped) skipped" (($ri.ExitCode -eq 0) -and $ri.Parsed -and ($ri.Failed.Count -eq 0) -and ($ri.Broken.Count -eq 0) -and ($ri.Skipped -eq 0) -and ($ri.Passed -gt 60))
    foreach ($rs in 'RS-POSTURE', 'RS-AGE', 'RS-NEO4J', 'RS-NOT-READY', 'RS-MISSING', 'RS-CROSS-ORG', 'RS-NO-REF') {
        Check "the production routing path RAN and passed: $rs" (@($ri.PassedNames | Where-Object { $_.Contains("${rs}:") }).Count -eq 1)
    }
    if ($ri.ExitCode -ne 0) { Write-Host $ri.Output }
    $gs = Jest $GraphDir @($GraphSpec)
    Check "shared-graph engine-selection spec exit 0 (found $($gs.ExitCode)); $($gs.Passed) passed" (($gs.ExitCode -eq 0) -and $gs.Parsed -and ($gs.Failed.Count -eq 0) -and ($gs.Broken.Count -eq 0) -and ($gs.Passed -gt 30))
    Check 'no orqentra_resolve session left open' ((Scalar 'postgres' "SELECT count(*) FROM pg_stat_activity WHERE usename = 'orqentra_resolve'") -eq '0')

    if ($MutationMatrix) {
        Write-Host ''
        Write-Host '=== 6. Mutation matrix (each caught by ITS probe / test; restored byte-identically) ===' -ForegroundColor Cyan
        $script:MutCount = 0; $script:MutCaught = 0; $script:MutFalse = 0
        $n = 0
        foreach ($m in $Mutations) {
            $n++
            $name = $m[0]; $expect = $m[1]; $runner = $m[2]
            if ($MutationFilter -and $name -notmatch $MutationFilter) { continue }
            $script:MutCount++
            $file = Join-Path $RepoRoot $m[3]
            $original = [IO.File]::ReadAllBytes($file); $origSha = Sha $file
            $text = [IO.File]::ReadAllText($file)
            $applied = $true
            for ($k = 4; $k -lt $m.Count; $k += 2) {
                $find = $m[$k]; $repl = $m[$k + 1]
                if ($find -eq 'APPEND') { $text = $text + "`n" + $repl + "`n"; continue }
                $at = $text.IndexOf($find)
                if ($at -lt 0 -or $text.IndexOf($find, $at + 1) -ge 0) { $applied = $false; break }
                $text = $text.Substring(0, $at) + $repl + $text.Substring($at + $find.Length)
            }
            if (-not $applied) { Check "mutation applies exactly once: $name" $false; $script:MutFalse++; continue }
            try {
                [IO.File]::WriteAllText($file, $text, (New-Object Text.UTF8Encoding($false)))
                $direct = $false; $anyFailure = $false; $detail = ''
                if ($runner -eq 'sql') {
                    $db = "orq_routing_m${n}_test"
                    $pm = Prepare-Upgraded $db
                    if ($pm.Migrate.ExitCode -ne 0) { $anyFailure = $true; $detail = 'the migration itself failed (not a direct catch)' }
                    else {
                        $fails = Invoke-Proof $db
                        $direct = $fails -contains $expect
                        $anyFailure = $fails.Count -gt 0 -or ($pm.Grant.ExitCode -ne 0)
                        $detail = "grants exit $($pm.Grant.ExitCode); failed probes: $($fails -join ',')"
                    }
                    DropDb $db
                } elseif ($runner -eq 'static') {
                    $direct = -not (BuildOrderUnchanged); $anyFailure = $direct; $detail = "BUILD-ORDER-UNCHANGED false: $direct"
                } else {
                    $r = switch ($runner) {
                        'resolve'     { Jest $ResolveDir $ResolveUnit }
                        'resolve-int' { Jest $ResolveDir @($ResolveInt) }
                        'graph'       { Jest $GraphDir @($GraphSpec) }
                    }
                    $hit = @($r.Failed | Where-Object { $_.Contains($expect) })
                    $direct = ($r.ExitCode -ne 0) -and ($r.ExitCode -ne -999) -and ($r.ExitCode -ne 124) -and $r.Parsed -and ($hit.Count -gt 0) -and ($r.Broken.Count -eq 0)
                    $anyFailure = $r.ExitCode -ne 0
                    $detail = "exit $($r.ExitCode), $($r.Failed.Count) failed, broken $($r.Broken.Count)"
                }
                if ($direct) { $script:MutCaught++ } elseif ($anyFailure) { $script:MutFalse++ }
                Check "caught by $expect : $name ($detail)" $direct
            } finally {
                [IO.File]::WriteAllBytes($file, $original)
            }
            Check "  ... restored byte-identically: $(Split-Path -Leaf $file)" ((Sha $file) -eq $origSha)
        }
        Write-Host "  MUTANTS: $($script:MutCount) applied, $($script:MutCaught) caught directly, $($script:MutFalse) false catches"
        Check 'every mutant caught directly, no false catch' (($script:MutCount -gt 0) -and ($script:MutCaught -eq $script:MutCount) -and ($script:MutFalse -eq 0))
        $cp = Prepare-Upgraded 'orq_routing_control_test'
        $cf = if ($cp.Ok) { Invoke-Proof 'orq_routing_control_test' } else { @('PREPARE') }
        Check "control: the unmutated SQL proof passes on a fresh upgraded copy after the matrix ($($cf.Count) failed)" ($cp.Ok -and $cf.Count -eq 0) ($cf -join ',')
        DropDb 'orq_routing_control_test'
        $cr = Jest $ResolveDir (@($ResolveInt) + $ResolveUnit)
        Check "control: the unmutated resolver specs pass (exit $($cr.ExitCode))" (($cr.ExitCode -eq 0) -and $cr.Parsed -and ($cr.Failed.Count -eq 0) -and ($cr.Broken.Count -eq 0))
        $cg = Jest $GraphDir @($GraphSpec)
        Check "control: the unmutated engine-selection spec passes (exit $($cg.ExitCode))" (($cg.ExitCode -eq 0) -and $cg.Parsed -and ($cg.Failed.Count -eq 0))
        Check 'control: BUILD-ORDER-UNCHANGED' (BuildOrderUnchanged)
    }
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable container removed (probe roles, databases and synthetic data go with it)' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Check 'disposable network removed' (-not (& docker network ls -q --filter "label=$Label" 2>$null))
    foreach ($v in @($script:Volumes | Where-Object { $_ })) { Check "disposable data volume removed: $($v.Substring(0, [Math]::Min(12, $v.Length)))" (-not (& docker volume ls -q --filter "name=^$v$" 2>$null)) }
    Check 'the disposable data volume was identified for removal' (@($script:Volumes | Where-Object { $_ }).Count -ge 1)
    foreach ($k in $shaBefore.Keys) { if (Test-Path -LiteralPath $k) { Check "bytes unchanged by the run: $(Split-Path -Leaf $k)" ((Sha $k) -eq $shaBefore[$k]) } }
    foreach ($v in 'ORQENTRA_ROUTING_TEST_HOST', 'ORQENTRA_ROUTING_TEST_PORT', 'ORQENTRA_ROUTING_TEST_DATABASE', 'ORQENTRA_ROUTING_TEST_RESOLVE_PASSWORD',
                   'ORQENTRA_ROUTING_TEST_ORG_READY_AGE', 'ORQENTRA_ROUTING_TEST_ORG_READY_NEO4J', 'ORQENTRA_ROUTING_TEST_ORG_UNPROVISIONED',
                   'PGPASSWORD', 'FLYWAY_PASSWORD', 'POSTGRES_PASSWORD') { Remove-Item "Env:$v" -ErrorAction SilentlyContinue }
    $OwnerPw = $null; $ResolvePw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}

exit ([int]($script:Failures -gt 0))
