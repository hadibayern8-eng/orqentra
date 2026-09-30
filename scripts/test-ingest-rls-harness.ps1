<#
.SYNOPSIS
    Real-PostgreSQL proof of the S2 orqentra_ingest privilege model: the committed operator grant
    script, run against a disposable database and disposable roles, then measured.

.DESCRIPTION
    Everything runs against a DISPOSABLE database created and dropped by this script. Nothing
    touches the development database, and no role password is ever stored or printed.

    WHAT IS ACTUALLY UNDER TEST. The harness does not restate the grant matrix in PowerShell — it
    reads infra/docker/postgres/operator/orqentra_ingest_grants.sql and runs it, substituting only
    the GRANTEE identifier. Every statement, guard and privilege is the committed file's own, so a
    broken operator script fails this harness rather than passing it.

    WHY THE GRANTEE IS SUBSTITUTED. PostgreSQL roles are CLUSTER-wide, not per-database. Creating or
    dropping the real orqentra_ingest here would reach outside the disposable database and collide
    with whatever an operator has provisioned. Each role below is therefore uniquely named in the
    harness's OWN namespace (orqentra_ingest_rls_*) and dropped in the finally block.

    REAL DEVELOPMENT IS PHASE-AWARE (Item 12, S6). Since the S5 cutover, real development
    legitimately holds exactly one literal orqentra_ingest. The harness no longer asserts that role
    is absent; it applies scripts/lib/ingest-dev-role-state.ps1 instead: before it creates anything,
    real development must hold either no orqentra_ingest* role or exactly the literal role that the
    committed verify-role helper accepts, and its own namespace must be empty; after cleanup, a full
    role snapshot (attributes, password fingerprint, memberships, ownership, privileges) must be
    IDENTICAL to the one taken before - the harness never changed real-development role state.

    THREE THINGS ARE PROVED, NOT ONE:

      * THE HAPPY PATH — a correctly created role receives exactly CONNECT, USAGE on public and
        SELECT on connectors, and nothing else; reads its own tenant's connector; cannot see another
        tenant's; and is refused every write.

      * THE REFUSALS — a role created with a single posture defect (SUPERUSER, BYPASSRLS,
        REPLICATION, CREATEDB, CREATEROLE, INHERIT, NOLOGIN, or membership in another role) is
        REFUSED, and holds no SELECT on connectors afterwards. A guard that only ever sees a correct
        role has not been tested.

      * IDEMPOTENCY — running the script twice leaves the identical privilege set.

    Cross-tenant isolation is asserted only after the same role has positively read its OWN row. A
    SELECT that fails for lack of privilege would otherwise look exactly like RLS working.

.PARAMETER KeepDatabase
    Leave the disposable database in place for inspection. It is dropped by default.
#>
[CmdletBinding()]
param(
    [switch]$KeepDatabase
)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib\local-postgres-credential.ps1')
. (Join-Path $PSScriptRoot 'lib\ingest-dev-role-state.ps1')

# ── Names. All disposable, none of them a live runtime identity ──────────────────────────────────
$Pg          = 'orqentra-postgres'
$Owner       = 'orqentra_dev'
$HarnessDb   = 'orqentra_ingest_rls_test'
$RealRole    = 'orqentra_ingest'
$HappyRole   = 'orqentra_ingest_rls_harness'
$ParentRole  = 'orqentra_ingest_rls_parent'     # disposable stand-in; NEVER orqentra_api
$GrantFile   = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_ingest_grants.sql'
$TargetVer   = '040'
# This harness's OWN disposable-role namespace, as a PostgreSQL LIKE pattern ('\_' = literal '_').
# Excluded from the real-development snapshot because the harness creates and drops it on purpose,
# and fenced separately: empty before the run, empty after cleanup.
$OwnLike     = 'orqentra\_ingest\_rls\_%'

# Generated per run, never persisted, never printed.
$HappyPw     = 'harness-' + [guid]::NewGuid().ToString('N')

# Synthetic fixture identifiers, in the established harness namespace.
$OrgA        = 'f0e10000-0000-4000-8000-0000000000a1'
$OrgB        = 'f0e20000-0000-4000-8000-0000000000b2'
$ConnA       = 'f0e1c000-0000-4000-8000-0000000000a1'
$ConnB       = 'f0e2c000-0000-4000-8000-0000000000b2'

# ── Disposable-target refusal. The one check that must never be skipped ──────────────────────────
if ($HarnessDb -eq 'orqentra' -or $HarnessDb -notmatch '_(rls_)?test$') {
    throw "Refusing to run: '$HarnessDb' is not unmistakably a disposable test database."
}

$script:Failures = 0
$script:Checks   = 0
function Check {
    param([string]$Name, [bool]$Ok)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else     { Write-Host "  FAIL  $Name" -ForegroundColor Red; $script:Failures++ }
}

$OwnerPw = Get-LocalPostgresOwnerPassword
$env:PGPASSWORD = $OwnerPw

# Owner connection. PGPASSWORD is forwarded BY NAME so the value never enters the child's argv.
function Sql {
    param([string]$Database, [string]$Statement)
    $a = @('exec', '-e', 'PGPASSWORD', $Pg, 'psql', '-U', $Owner, '-d', $Database,
           '-v', 'ON_ERROR_STOP=0', '-At', '-c', $Statement)
    return (& docker @a 2>&1 | Out-String).Trim()
}

# psql -c runs every statement in the string and echoes each result, so "SET" precedes the value
# whenever a SET is issued first. Scalar assertions read the last non-empty line.
function LastLine {
    param([string]$Text)
    $lines = @(($Text -split "`r?`n") | Where-Object { $_.Trim() -ne '' })
    if ($lines.Count -eq 0) { return '' }
    return ([string]$lines[$lines.Count - 1]).Trim()
}

# Restricted-role connection over TCP, so the role's own LOGIN and password are genuinely exercised.
#
# The role password is swapped into THIS process's environment and forwarded by name, then restored.
# `docker exec -e "PGPASSWORD=$value"` would put the plaintext into the child's argv, where any local
# process can read it from the process table — see scripts/lib/local-postgres-credential.ps1, which
# states that rule. It applies to a generated throwaway password too: the habit is what matters.
function AsRole {
    param([string]$Role, [string]$Password, [string]$Statement, [string]$Database = $HarnessDb)
    $restore = $env:PGPASSWORD
    $env:PGPASSWORD = $Password
    try {
        $a = @('exec', '-e', 'PGPASSWORD', $Pg, 'psql', '-h', '127.0.0.1', '-U', $Role,
               '-d', $Database, '-v', 'ON_ERROR_STOP=0', '-At', '-c', $Statement)
        return (& docker @a 2>&1 | Out-String).Trim()
    }
    finally { $env:PGPASSWORD = $restore }
}

# Runs the REAL committed operator script with ONLY the grantee renamed.
function Invoke-GrantScript {
    param([string]$Role)
    $sql = (Get-Content -LiteralPath $GrantFile -Raw) -replace "\b$RealRole\b", $Role
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Pg, 'psql', '-U', $Owner, '-d', $HarnessDb,
           '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = ($sql | & docker @a 2>&1 | Out-String)
    return [pscustomobject]@{ Output = $out; ExitCode = $LASTEXITCODE }
}

$DevStateBefore = $null
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight ===' -ForegroundColor Cyan

    # Real development's role state, read-only, BEFORE the harness creates anything. Phase-aware: no
    # orqentra_ingest* role (pre-activation) or exactly the literal role the committed verify-role
    # helper accepts (post-activation). Anything else refuses the run.
    $DevStateBefore = Read-IngestDevRoleState -OwnerPassword $OwnerPw -ExcludeLike $OwnLike
    Check 'real-development role state is readable before the harness' $DevStateBefore.Readable
    $pre = Test-IngestDevRolePreflight -State $DevStateBefore -ScriptsDir $PSScriptRoot -OwnerPassword $OwnerPw
    Check "real-development role state is safe for its phase before the harness: $($pre.Phase)$(if ($pre.Refusals.Count) { ' - ' + ($pre.Refusals -join '; ') })" ($pre.Refusals.Count -eq 0)
    if ($pre.RolePresent) { Check "the committed verify-role helper actually ran and proved the $RealRole SCRAM login (pre-flight)" $pre.HelperRan }

    $ownBefore = Sql 'postgres' "SELECT count(*) FROM pg_roles WHERE rolname LIKE '$OwnLike';"
    Check "no disposable harness role exists before the run (found $ownBefore)" ($ownBefore -eq '0')
    Check 'committed operator grant script is present' (Test-Path -LiteralPath $GrantFile)

    # The target must satisfy the clean condition BEFORE the harness mutates anything of its own.
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to create any disposable database or role.' }

    Write-Host ''
    Write-Host "=== 1. Disposable database $HarnessDb, fresh V001 -> V$TargetVer ===" -ForegroundColor Cyan

    Sql 'postgres' "DROP DATABASE IF EXISTS $HarnessDb;" | Out-Null
    Sql 'postgres' "CREATE DATABASE $HarnessDb OWNER $Owner;" | Out-Null

    $env:FLYWAY_PASSWORD = $OwnerPw
    $flywayArgs = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', 'host',
                    '-v', "$RepoRoot\migrations\postgresql:/flyway/sql", 'flyway/flyway:10',
                    "-url=jdbc:postgresql://localhost:5433/$HarnessDb",
                    "-user=$Owner", '-connectRetries=10', 'migrate')
    $flywayOut = & docker @flywayArgs 2>&1 | Out-String
    Check 'fresh Flyway chain applied without error' ($flywayOut -notmatch '(?m)^ERROR')

    $head = Sql $HarnessDb 'SELECT max(version) FROM flyway_schema_history WHERE success;'
    Check "disposable database head is V$TargetVer (found $head)" ($head -eq $TargetVer)

    # The existing catalog invariant, re-proved on this database rather than assumed.
    $rls = Sql $HarnessDb "SELECT relrowsecurity::text||'|'||relforcerowsecurity::text FROM pg_class WHERE relname='connectors';"
    Check "connectors has RLS ENABLED and FORCED (found $rls)" ($rls -eq 'true|true')

    Write-Host ''
    Write-Host '=== 2. Two-tenant fixture ===' -ForegroundColor Cyan

    Sql $HarnessDb @"
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT 'f0e10000-0000-4000-8000-0000000000a1','Harness Org A','harness-org-a','eu-west', id
  FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT 'f0e20000-0000-4000-8000-0000000000b2','Harness Org B','harness-org-b','eu-west', id
  FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode,
                        event_type_definitions)
VALUES ('$ConnA','$OrgA','erp','odoo','vault://harness/a','polling',
        jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info'))),
       ('$ConnB','$OrgB','erp','odoo','vault://harness/b','polling',
        jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')));
"@ | Out-Null

    # Counting the fixture's OWN rows: the migration chain seeds a connector of its own, which is
    # harmless here (it belongs to neither harness tenant) but would make a bare count(*) misleading.
    $seeded = Sql $HarnessDb "SELECT count(*) FROM connectors WHERE id IN ('$ConnA','$ConnB');"
    Check "fixture seeded one connector per harness tenant (found $seeded)" ($seeded -eq '2')

    Write-Host ''
    Write-Host '=== 3. Happy-path role + real grant script ===' -ForegroundColor Cyan

    Sql 'postgres' "DROP ROLE IF EXISTS $HappyRole;" | Out-Null
    Sql 'postgres' @"
CREATE ROLE $HappyRole LOGIN PASSWORD '$HappyPw'
    NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT;
"@ | Out-Null

    $grant = Invoke-GrantScript -Role $HappyRole
    Check 'operator grant script accepted the correctly created role' ($grant.ExitCode -eq 0)
    Check 'grant script raised no refusal' ($grant.Output -notmatch 'Refusing to grant')

    Write-Host ''
    Write-Host '=== 4. Role posture (P1-P10) ===' -ForegroundColor Cyan

    $posture = Sql 'postgres' @"
SELECT rolcanlogin::text||'|'||rolsuper::text||'|'||rolcreatedb::text||'|'||rolcreaterole::text
       ||'|'||rolreplication::text||'|'||rolbypassrls::text||'|'||rolinherit::text
FROM pg_roles WHERE rolname='$HappyRole';
"@
    Check "P1-P8 posture is LOGIN + all six restrictions (found $posture)" `
        ($posture -eq 'true|false|false|false|false|false|false')

    $members = Sql 'postgres' "SELECT count(*) FROM pg_auth_members m JOIN pg_roles r ON r.oid=m.member WHERE r.rolname='$HappyRole';"
    Check 'P9 role holds zero memberships' ($members -eq '0')

    $owns = Sql $HarnessDb @"
SELECT (SELECT count(*) FROM pg_class c WHERE c.relowner=(SELECT oid FROM pg_roles WHERE rolname='$HappyRole')
          AND c.relkind IN ('r','p','v','m','S'))
     + (SELECT count(*) FROM pg_namespace WHERE nspowner=(SELECT oid FROM pg_roles WHERE rolname='$HappyRole'));
"@
    Check 'P10 role owns no relation, sequence or schema in the target database' ($owns -eq '0')

    Write-Host ''
    Write-Host '=== 5. Granted privileges (P11-P13) ===' -ForegroundColor Cyan

    Check 'P11 CONNECT on the disposable database' `
        ((Sql $HarnessDb "SELECT has_database_privilege('$HappyRole','$HarnessDb','CONNECT')::text;") -eq 'true')
    Check 'P12 USAGE on schema public' `
        ((Sql $HarnessDb "SELECT has_schema_privilege('$HappyRole','public','USAGE')::text;") -eq 'true')
    Check 'P13 SELECT on connectors' `
        ((Sql $HarnessDb "SELECT has_table_privilege('$HappyRole','public.connectors','SELECT')::text;") -eq 'true')

    Write-Host ''
    Write-Host '=== 6. RLS behaviour, NON-VACUOUS (P14-P20) ===' -ForegroundColor Cyan

    # The positive read comes FIRST. Without it, every isolation assertion below could be satisfied
    # by the role simply having no SELECT at all.
    $aSeesA = AsRole $HappyRole $HappyPw "SET app.current_organization_id='$OrgA'; SELECT id FROM connectors;"
    Check 'P14 org-A context reads its own connector' ($aSeesA -match [regex]::Escape($ConnA))

    $bSeesB = AsRole $HappyRole $HappyPw "SET app.current_organization_id='$OrgB'; SELECT id FROM connectors;"
    Check 'P15 org-B context reads its own connector' ($bSeesB -match [regex]::Escape($ConnB))

    Check 'P16 org-A context cannot see the org-B connector' ($aSeesA -notmatch [regex]::Escape($ConnB))
    Check 'P17 org-B context cannot see the org-A connector' ($bSeesB -notmatch [regex]::Escape($ConnA))

    # current_setting(..., true) returns NULL when unset, NULLIF turns '' into NULL, and
    # organization_id = NULL is NULL — so the policy filters every row rather than raising.
    $noCtx = LastLine (AsRole $HappyRole $HappyPw 'SELECT count(*) FROM connectors;')
    Check "P18 absent context returns zero rows (found $noCtx)" ($noCtx -eq '0')

    $emptyCtx = LastLine (AsRole $HappyRole $HappyPw "SET app.current_organization_id=''; SELECT count(*) FROM connectors;")
    Check "P19 empty context returns zero rows (found $emptyCtx)" ($emptyCtx -eq '0')

    $badCtx = AsRole $HappyRole $HappyPw "SET app.current_organization_id='not-a-uuid'; SELECT count(*) FROM connectors;"
    Check 'P20 malformed context raises invalid_text_representation (22P02)' ($badCtx -match '22P02|invalid input syntax for type uuid')

    Write-Host ''
    Write-Host '=== 7. Negative privileges ===' -ForegroundColor Cyan

    foreach ($verb in 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE', 'REFERENCES', 'TRIGGER') {
        $has = Sql $HarnessDb "SELECT has_table_privilege('$HappyRole','public.connectors','$verb')::text;"
        Check "connectors $verb denied" ($has -eq 'false')
    }

    Check 'CREATE on schema public denied' `
        ((Sql $HarnessDb "SELECT has_schema_privilege('$HappyRole','public','CREATE')::text;") -eq 'false')

    foreach ($tbl in 'session_refresh_tokens', 'users', 'organizations', 'audit_log', 'user_sessions',
                     'organization_memberships', 'invitations') {
        $has = Sql $HarnessDb "SELECT has_table_privilege('$HappyRole','public.$tbl','SELECT')::text;"
        Check "$tbl SELECT denied" ($has -eq 'false')
    }
    Check 'audit_log INSERT denied' `
        ((Sql $HarnessDb "SELECT has_table_privilege('$HappyRole','public.audit_log','INSERT')::text;") -eq 'false')

    foreach ($p in 'USAGE', 'SELECT', 'UPDATE') {
        $has = Sql $HarnessDb "SELECT has_sequence_privilege('$HappyRole','public.odoo_sync_run_models_id_seq','$p')::text;"
        Check "sequence $p denied" ($has -eq 'false')
    }

    # Executed, not merely inspected: a privilege bit and a refused statement are different claims.
    $wr = AsRole $HappyRole $HappyPw "SET app.current_organization_id='$OrgA'; UPDATE connectors SET enabled=false WHERE id='$ConnA';"
    Check 'executed UPDATE is refused (42501)' ($wr -match '42501|permission denied')

    $setRole = AsRole $HappyRole $HappyPw "SET ROLE $Owner;"
    Check 'SET ROLE to the owner is refused' ($setRole -match 'permission denied|42501')

    Write-Host ''
    Write-Host '=== 8. Idempotent replay ===' -ForegroundColor Cyan

    $before = Sql $HarnessDb @"
SELECT string_agg(table_name||':'||privilege_type, ',' ORDER BY table_name, privilege_type)
FROM information_schema.role_table_grants WHERE grantee='$HappyRole' AND table_schema='public';
"@
    $second = Invoke-GrantScript -Role $HappyRole
    Check 'second run of the grant script succeeds' ($second.ExitCode -eq 0)
    $after = Sql $HarnessDb @"
SELECT string_agg(table_name||':'||privilege_type, ',' ORDER BY table_name, privilege_type)
FROM information_schema.role_table_grants WHERE grantee='$HappyRole' AND table_schema='public';
"@
    Check "privilege set is identical after replay (found $after)" ($before -eq $after)

    Write-Host ''
    Write-Host '=== 9. Misconfigured-role refusal matrix ===' -ForegroundColor Cyan

    # A disposable parent, never orqentra_api. It is given a privilege the defect role must not
    # reach, so membership is a real escalation rather than a bookkeeping detail.
    Sql 'postgres' "DROP ROLE IF EXISTS $ParentRole;" | Out-Null
    Sql 'postgres' "CREATE ROLE $ParentRole NOLOGIN NOSUPERUSER NOBYPASSRLS;" | Out-Null
    Sql $HarnessDb "GRANT SELECT ON public.users TO $ParentRole;" | Out-Null

    # Each entry is a COMPLETE attribute list with exactly one attribute flipped. Listing every
    # attribute matters: PostgreSQL takes the last occurrence of a repeated option, so appending a
    # shared "NOCREATEDB NOCREATEROLE" suffix would silently cancel the very defect under test.
    $base = 'LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT'
    $defects = @(
        @{ Name = 'superuser';   Attrs = 'LOGIN SUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT'; Expect = 'NOSUPERUSER'   },
        @{ Name = 'bypassrls';   Attrs = 'LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION BYPASSRLS NOINHERIT'; Expect = 'NOBYPASSRLS'   },
        @{ Name = 'replication'; Attrs = 'LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE REPLICATION NOBYPASSRLS NOINHERIT'; Expect = 'NOREPLICATION' },
        @{ Name = 'createdb';    Attrs = 'LOGIN NOSUPERUSER CREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT'; Expect = 'NOCREATEDB'    },
        @{ Name = 'createrole';  Attrs = 'LOGIN NOSUPERUSER NOCREATEDB CREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT'; Expect = 'NOCREATEROLE'  },
        @{ Name = 'inherit';     Attrs = 'LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS INHERIT'; Expect = 'NOINHERIT'     },
        @{ Name = 'nologin';     Attrs = "NOLOGIN $base".Replace('NOLOGIN LOGIN', 'NOLOGIN');                           Expect = 'LOGIN'         }
    )

    foreach ($d in $defects) {
        $role = "orqentra_ingest_rls_bad_$($d.Name)"
        Sql 'postgres' "DROP ROLE IF EXISTS $role;" | Out-Null
        Sql 'postgres' "CREATE ROLE $role $($d.Attrs);" | Out-Null

        $created = Sql 'postgres' "SELECT count(*) FROM pg_roles WHERE rolname='$role';"
        Check "defect '$($d.Name)' role was created for the test" ($created -eq '1')

        $r = Invoke-GrantScript -Role $role
        $refused = ($r.ExitCode -ne 0) -and ($r.Output -match 'Refusing to grant')
        Check "defect '$($d.Name)' is refused, naming $($d.Expect)" `
            ($refused -and $r.Output -match [regex]::Escape($d.Expect))

        # The refusal must land BEFORE any privilege does.
        #
        # SUPERUSER is the one case where has_table_privilege cannot answer this: a superuser is
        # reported as holding every privilege by definition, whether or not a grant was ever issued.
        # For that case the honest question is whether the script added an ACL entry, so the ACL is
        # inspected directly instead.
        if ($d.Name -eq 'superuser') {
            $acl = Sql $HarnessDb "SELECT COALESCE(array_to_string(relacl,','),'') FROM pg_class WHERE relname='connectors';"
            Check "defect 'superuser' received no connectors ACL entry" ($acl -notmatch [regex]::Escape($role))
        } else {
            $leaked = Sql $HarnessDb "SELECT has_table_privilege('$role','public.connectors','SELECT')::text;"
            Check "defect '$($d.Name)' holds no SELECT on connectors after refusal" ($leaked -eq 'false')
        }

        Sql $HarnessDb "DROP OWNED BY $role;" | Out-Null
        Sql 'postgres' "DROP ROLE IF EXISTS $role;" | Out-Null
    }

    # Membership defect, using the disposable parent.
    $memberRole = 'orqentra_ingest_rls_bad_member'
    Sql 'postgres' "DROP ROLE IF EXISTS $memberRole;" | Out-Null
    Sql 'postgres' "CREATE ROLE $memberRole LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT;" | Out-Null
    Sql 'postgres' "GRANT $ParentRole TO $memberRole;" | Out-Null

    $m = Invoke-GrantScript -Role $memberRole
    Check 'defect membership is refused' `
        (($m.ExitCode -ne 0) -and ($m.Output -match 'member of another role'))
    Check 'membership defect holds no SELECT on connectors after refusal' `
        ((Sql $HarnessDb "SELECT has_table_privilege('$memberRole','public.connectors','SELECT')::text;") -eq 'false')

    Sql 'postgres' "REVOKE $ParentRole FROM $memberRole;" | Out-Null
    Sql $HarnessDb "DROP OWNED BY $memberRole;" | Out-Null
    Sql 'postgres' "DROP ROLE IF EXISTS $memberRole;" | Out-Null
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan

    # ORDER MATTERS. A role holding privileges cannot be dropped, and roles are CLUSTER-global, so a
    # failed drop leaks state that outlives the disposable database. Release inside the database
    # first (DROP OWNED BY is the canonical release), then drop the database, then the roles.
    $everyRole = @($HappyRole, $ParentRole, 'orqentra_ingest_rls_bad_member') +
                 @('superuser','bypassrls','replication','createdb','createrole','inherit','nologin' |
                   ForEach-Object { "orqentra_ingest_rls_bad_$_" })

    foreach ($r in $everyRole) { Sql $HarnessDb "DROP OWNED BY $r;" | Out-Null }

    if (-not $KeepDatabase) { Sql 'postgres' "DROP DATABASE IF EXISTS $HarnessDb;" | Out-Null }

    foreach ($r in $everyRole) { Sql 'postgres' "DROP ROLE IF EXISTS $r;" | Out-Null }

    $leftDb   = Sql 'postgres' "SELECT count(*) FROM pg_database WHERE datname='$HarnessDb';"
    $leftRole = Sql 'postgres' "SELECT count(*) FROM pg_roles WHERE rolname LIKE 'orqentra_ingest_rls_%';"

    if (-not $KeepDatabase) { Check 'disposable database dropped' ($leftDb -eq '0') }
    Check 'no disposable harness role left behind' ($leftRole -eq '0')

    # The harness never changed real-development role or grant state, and that state is still safe.
    if ($null -ne $DevStateBefore) {
        $devStateAfter = Read-IngestDevRoleState -OwnerPassword $OwnerPw -ExcludeLike $OwnLike
        $post = Test-IngestDevRoleState -Before $DevStateBefore -After $devStateAfter -ScriptsDir $PSScriptRoot -OwnerPassword $OwnerPw
        Check "real-development role state is IDENTICAL after the harness and safe for its phase: $($post.Phase)$(if ($post.Refusals.Count) { ' - ' + ($post.Refusals -join '; ') })" ($post.Refusals.Count -eq 0)
        if ($post.RolePresent) { Check "the committed verify-role helper actually ran and proved the $RealRole SCRAM login (after)" $post.HelperRan }
        $devStateAfter = $null
    }
    else { Check 'real-development role state was read before the harness' $false }
    $DevStateBefore = $null

    $HappyPw = $null
    $OwnerPw = $null
    $env:PGPASSWORD = $null
    $env:FLYWAY_PASSWORD = $null

    Write-Host ''
    if ($script:Failures -eq 0) {
        Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green
    } else {
        Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red
    }
}

exit ([int]($script:Failures -gt 0))
