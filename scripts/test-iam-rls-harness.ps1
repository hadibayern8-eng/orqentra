<#
.SYNOPSIS
    Real-PostgreSQL proof that orqentra-iam works under Row-Level Security as a non-superuser,
    non-BYPASSRLS role — including the refresh bootstrap that RLS would otherwise make impossible.

.DESCRIPTION
    Everything runs against DISPOSABLE databases created and dropped by this script. Nothing
    touches the development database, and the throwaway role's password is generated per run and
    never stored or printed.

    Two migration paths are exercised, because they can diverge:

      * FRESH   V001 -> HEAD on an empty database.
      * UPGRADE V001 -> V032, seed live session state, then apply V033. This is the one that
        matters operationally: existing refresh tokens must remain resolvable after the cutover,
        or every active user is logged out and — worse — a replayed historical selector stops
        triggering family revocation.

    The probes use orqentra-iam's ACTUAL query shapes, taken from AuthService,
    SessionFamilyRepository, UsersService and MembershipsService. Mocked repository tests prove
    nothing about RLS; only a real restricted role does.

.PARAMETER KeepDatabases
    Leave the disposable databases in place for inspection. They are dropped by default.
#>
[CmdletBinding()]
param(
    [switch]$KeepDatabases
)

# Not 'Stop': psql reports RLS and permission denials on stderr, and those denials ARE the
# expected result for most of these checks.
$ErrorActionPreference = 'Continue'


. "$PSScriptRoot\lib\local-postgres-credential.ps1"
$Pg        = 'orqentra-postgres'
$Owner     = 'orqentra_dev'
# Loaded at runtime from the gitignored infra/docker/.env. This was a committed literal
# mislabelled 'disposable'; it is in fact the long-lived container's superuser password.
# See scripts/lib/local-postgres-credential.ps1 for why it cannot be generated per run.
$OwnerPw = Get-LocalPostgresOwnerPassword
Set-LocalPostgresPassword -Password $OwnerPw
# A DISPOSABLE role name, not the live runtime role.
#
# This used to be 'orqentra_iam' itself, which was harmless while that role was hypothetical and
# became a hazard the moment the runtime cutover made it real. PostgreSQL roles are CLUSTER-wide,
# not per-database, so `DROP ROLE orqentra_iam` here would revoke the development service's
# database identity — and today it simply fails instead, because the role owns grants in the
# development database, leaving the harness authenticating with a password it never managed to
# set. Either way the harness stopped being re-runnable.
#
# The grant file is applied with the grantee substituted, so the privilege set under test is still
# the real one, statement for statement.
$RoleName  = 'orqentra_iam_rls_harness'
$RolePw    = 'harness-' + [guid]::NewGuid().ToString('N')
$RepoRoot  = Split-Path -Parent $PSScriptRoot
$GrantFile = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_iam_grants.sql'

$OrgA = '00000000-0000-0000-0000-0000000000a1'
$OrgB = '00000000-0000-0000-0000-0000000000b2'
$UsrA = '00000000-0000-0000-0000-000000000011'
$UsrB = '00000000-0000-0000-0000-000000000022'

$script:failures = 0
function Check {
    param([string]$Name, [bool]$Ok)
    if ($Ok) { Write-Host ("  [PASS] {0}" -f $Name) -ForegroundColor Green }
    else     { Write-Host ("  [FAIL] {0}" -f $Name) -ForegroundColor Red; $script:failures++ }
}

function Invoke-Psql {
    param([string]$Database, [string]$Statement, [string]$AsUser = $Owner, [string]$AsPassword = $OwnerPw)
    $a = @('exec','-e',"PGPASSWORD=$AsPassword",$Pg,'psql','-U',$AsUser,'-d',$Database,'-v','ON_ERROR_STOP=0','-At','-c',$Statement)
    return (& docker @a 2>&1 | Out-String)
}

function New-DisposableDatabase {
    param([string]$Name, [string]$Target)
    Invoke-Psql -Database 'postgres' -Statement "DROP DATABASE IF EXISTS $Name;" | Out-Null
    Invoke-Psql -Database 'postgres' -Statement "CREATE DATABASE $Name OWNER $Owner;" | Out-Null
    $flywayArgs = @('run','--rm','-e','FLYWAY_PASSWORD','--network','host','-v',"$RepoRoot\migrations\postgresql:/flyway/sql",
                    'flyway/flyway:10',"-url=jdbc:postgresql://localhost:5433/$Name",
                    "-user=$Owner",'-connectRetries=10')
    if ($Target) { $flywayArgs += "-target=$Target" }
    $flywayArgs += 'migrate'
    $out = & docker @flywayArgs 2>&1 | Out-String
    return $out
}

function Add-SeedData {
    param([string]$Database)
    $sql = @"
INSERT INTO organizations (id,name,slug,timezone,region,plan_id)
SELECT '$OrgA','Harness Org A','harness-a','UTC','eu-west',p.id FROM tenant_plans p WHERE p.plan_code='starter';
INSERT INTO organizations (id,name,slug,timezone,region,plan_id)
SELECT '$OrgB','Harness Org B','harness-b','UTC','us-east',p.id FROM tenant_plans p WHERE p.plan_code='starter';
INSERT INTO users (id,organization_id,email,password_hash,role,mfa_enabled)
VALUES ('$UsrA','$OrgA','a@harness.local','hash-a','admin',false),
       ('$UsrB','$OrgB','b@harness.local','hash-b','admin',false);
INSERT INTO organization_memberships (user_id,organization_id,role)
VALUES ('$UsrA','$OrgA','admin'), ('$UsrB','$OrgB','admin');
"@
    Invoke-Psql -Database $Database -Statement $sql | Out-Null
}

<# Creates a session family + first refresh token the way IAM's createFamily does. #>
function Add-SessionFamily {
    param([string]$Database, [string]$SessionId, [string]$OrgId, [string]$UserId, [string]$Selector)
    $sql = @"
INSERT INTO user_sessions (id,user_id,organization_id,expires_at,absolute_expires_at,last_activity_at)
VALUES ('$SessionId','$UserId','$OrgId', now()+interval '7 days', now()+interval '7 days', now());
INSERT INTO session_refresh_tokens (selector,session_id,organization_id,token_hash,issued_at)
VALUES ('$Selector','$SessionId','$OrgId','argon2-verifier', now());
"@
    Invoke-Psql -Database $Database -Statement $sql | Out-Null
}

function Initialize-RestrictedRole {
    param([string]$Database)
    Invoke-Psql -Database 'postgres' -Statement "DROP ROLE IF EXISTS $RoleName;" | Out-Null
    Invoke-Psql -Database 'postgres' -Statement @"
CREATE ROLE $RoleName LOGIN PASSWORD '$RolePw'
    NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOINHERIT;
"@ | Out-Null
    # The operator grant script as an operator would run it, with only the GRANTEE renamed so the
    # live runtime role is never touched. Every statement, table and privilege is otherwise the
    # file's own.
    $grantSql = (Get-Content -LiteralPath $GrantFile -Raw) -replace 'orqentra_iam\b', $RoleName
    $a = @('exec','-e','PGPASSWORD','-i',$Pg,'psql','-U',$Owner,'-d',$Database,'-v','ON_ERROR_STOP=1','-f','-')
    return ($grantSql | & docker @a 2>&1 | Out-String)
}

function AsIam {
    param([string]$Database, [string]$Statement)
    return (Invoke-Psql -Database $Database -Statement $Statement -AsUser $RoleName -AsPassword $RolePw).Trim()
}

# =============================================================================
Write-Host ''
Write-Host '=== A. FRESH MIGRATION CHAIN: V001 -> HEAD ===' -ForegroundColor Cyan
$freshDb = 'orqentra_iam_harness_fresh'
$freshOut = New-DisposableDatabase -Name $freshDb
Check 'fresh chain applied without error' ($freshOut -match 'Successfully applied' -and $freshOut -notmatch '(?m)^ERROR')
$hasTable = (Invoke-Psql -Database $freshDb -Statement "SELECT count(*) FROM information_schema.tables WHERE table_name='refresh_token_tenant_index';").Trim()
Check 'refresh_token_tenant_index exists after fresh migrate' ($hasTable -eq '1')
$rls = (Invoke-Psql -Database $freshDb -Statement "SELECT relrowsecurity FROM pg_class WHERE relname='refresh_token_tenant_index';").Trim()
Check 'bootstrap index deliberately has NO row-level security' ($rls -eq 'f')

# =============================================================================
Write-Host ''
Write-Host '=== B. UPGRADE CHAIN: V032 with live sessions -> V033 backfill ===' -ForegroundColor Cyan
$upDb = 'orqentra_iam_harness_upgrade'
New-DisposableDatabase -Name $upDb -Target '032' | Out-Null
Add-SeedData -Database $upDb
# Two historical tokens in one family (a rotated pair) plus one in another tenant.
Add-SessionFamily -Database $upDb -SessionId '00000000-0000-0000-0000-000000000051' -OrgId $OrgA -UserId $UsrA -Selector 'legacy-selector-a1'
Invoke-Psql -Database $upDb -Statement @"
INSERT INTO session_refresh_tokens (selector,session_id,organization_id,token_hash,issued_at,consumed_at,replaced_by)
VALUES ('legacy-consumed-a0','00000000-0000-0000-0000-000000000051','$OrgA','argon2-old', now()-interval '1 hour', now()-interval '1 hour','legacy-selector-a1');
"@ | Out-Null
Add-SessionFamily -Database $upDb -SessionId '00000000-0000-0000-0000-000000000052' -OrgId $OrgB -UserId $UsrB -Selector 'legacy-selector-b1'

$before = (Invoke-Psql -Database $upDb -Statement "SELECT count(*) FROM session_refresh_tokens;").Trim()
$flywayArgs = @('run','--rm','-e','FLYWAY_PASSWORD','--network','host','-v',"$RepoRoot\migrations\postgresql:/flyway/sql",
                'flyway/flyway:10',"-url=jdbc:postgresql://localhost:5433/$upDb",
                "-user=$Owner",'-connectRetries=10','migrate')
# Stepwise on purpose. Applying V033 alone proves the bootstrap-index backfill against real
# pre-existing token history; V034 then lands on top, which is the actual upgrade path a
# deployed database takes. Migrating straight to HEAD would conflate the two.
# ASSERTED SEMANTICALLY, NOT BY MIGRATION COUNT. This previously pinned the literal Flyway string
# "Successfully applied 1 migration". That is not a durable invariant: the second step migrated to
# HEAD, so every migration added after V034 silently broke it - which is exactly what happened once
# V035-V037 landed. What the test actually cares about is that the database REACHES the version,
# and that the objects that version introduces are correct.
$flywayArgs033 = $flywayArgs[0..($flywayArgs.Length - 2)] + @('-target=033', 'migrate')
$upOut = & docker @flywayArgs033 2>&1 | Out-String
$head033 = (Invoke-Psql -Database $upDb -Statement "SELECT max(version) FROM flyway_schema_history WHERE success;").Trim()
Check 'V033 applied to an existing V032 database' ($upOut -notmatch '(?m)^ERROR' -and $head033 -eq '033')

$after = (Invoke-Psql -Database $upDb -Statement "SELECT count(*) FROM refresh_token_tenant_index;").Trim()
Check "backfill covered every existing token ($before tokens -> $after index rows)" ($before -eq $after -and $before -ne '0')

# Stepwise to V034 EXPLICITLY. The V033 -> V034 boundary is the genuine subject of this section -
# pre-existing sessions surviving the MFA upgrade - so the step is bounded rather than run to HEAD.
$flywayArgs034 = $flywayArgs[0..($flywayArgs.Length - 2)] + @('-target=034', 'migrate')
$up034 = & docker @flywayArgs034 2>&1 | Out-String
$head034 = (Invoke-Psql -Database $upDb -Statement "SELECT max(version) FROM flyway_schema_history WHERE success;").Trim()
Check 'V034 applied on top of V033' ($up034 -notmatch '(?m)^ERROR' -and $head034 -eq '034')
Check 'no migration in the upgrade chain failed' `
    ((Invoke-Psql -Database $upDb -Statement "SELECT count(*) FROM flyway_schema_history WHERE success = false;").Trim() -eq '0')

$v034Shape = (Invoke-Psql -Database $upDb -Statement @"
SELECT (SELECT count(*) FROM information_schema.tables WHERE table_name IN ('user_mfa_factors','user_mfa_recovery_codes'))
       ||'|'|| (SELECT count(*) FROM information_schema.columns WHERE table_name='user_sessions' AND column_name='mfa_method')
       ||'|'|| (SELECT (position('mfa_state_changed' in pg_get_constraintdef(oid))>0)::text FROM pg_constraint WHERE conname='user_sessions_revoked_reason_check');
"@).Trim()
Check "V034 shape on the upgrade path (tables|mfa_method|reason = $v034Shape)" ($v034Shape -eq '2|1|true')

# Pre-existing sessions must survive the upgrade with the new column defaulted, not be rewritten.
# Pre-existing sessions must migrate to NULL: they were not MFA-authenticated, and NULL is the
# honest description rather than a fabricated method.
$preExisting = (Invoke-Psql -Database $upDb -Statement "SELECT count(*)||'|'||bool_and(mfa_method IS NULL)::text FROM user_sessions;").Trim()
Check "existing sessions survived with mfa_method NULL ($preExisting)" ($preExisting -like '*|true')

# The CHECK is what stops an invalid method reaching a JWT: an unrecognised value would have no
# amr mapping, and silently defaulting one would misreport how a session was authenticated.
$methodCheck = (Invoke-Psql -Database $upDb -Statement "SELECT count(*) FROM pg_constraint WHERE conname='user_sessions_mfa_method_check';").Trim()
Check 'mfa_method CHECK constraint exists' ($methodCheck -eq '1')

$badMethod = Invoke-Psql -Database $upDb -Statement @"
INSERT INTO user_sessions (user_id,organization_id,expires_at,absolute_expires_at,last_activity_at,mfa_method)
VALUES ('$UsrA','$OrgA',now()+interval '1 day',now()+interval '1 day',now(),'sms');
"@
Check 'an unapproved mfa_method value is rejected' ($badMethod -match 'user_sessions_mfa_method_check')

foreach ($m in @('totp','recovery_code')) {
    $ok = Invoke-Psql -Database $upDb -Statement @"
INSERT INTO user_sessions (user_id,organization_id,expires_at,absolute_expires_at,last_activity_at,mfa_method)
VALUES ('$UsrA','$OrgA',now()+interval '1 day',now()+interval '1 day',now(),'$m');
"@
    Check "mfa_method '$m' accepted" ($ok -notmatch 'ERROR')
}

$mfaSatisfiedGone = (Invoke-Psql -Database $upDb -Statement "SELECT count(*) FROM information_schema.columns WHERE table_name='user_sessions' AND column_name='mfa_satisfied';").Trim()
Check 'the redundant mfa_satisfied boolean was not created' ($mfaSatisfiedGone -eq '0')

$consumedMapped = (Invoke-Psql -Database $upDb -Statement "SELECT count(*) FROM refresh_token_tenant_index WHERE selector='legacy-consumed-a0';").Trim()
Check 'a CONSUMED historical selector is still mapped (replay detection depends on it)' ($consumedMapped -eq '1')

$cols = (Invoke-Psql -Database $upDb -Statement "SELECT string_agg(column_name,',' ORDER BY column_name) FROM information_schema.columns WHERE table_name='refresh_token_tenant_index';").Trim()
Check "index holds only routing data (columns: $cols)" ($cols -eq 'created_at,organization_id,selector')

# =============================================================================
Write-Host ''
Write-Host '=== C. RESTRICTED ROLE + OPERATOR GRANTS ===' -ForegroundColor Cyan
$grantOut = Initialize-RestrictedRole -Database $upDb
Check 'operator grant script applied and self-verified' ($grantOut -match 'grants applied and verified' -and $grantOut -notmatch 'ERROR')

$identity = AsIam -Database $upDb -Statement "SELECT current_user||'|'||session_user||'|'||(SELECT rolsuper::text FROM pg_roles WHERE rolname=current_user)||'|'||(SELECT rolbypassrls::text FROM pg_roles WHERE rolname=current_user);"
Check "identity is orqentra_iam, super=false, bypassrls=false ($identity)" ($identity -eq "$RoleName|$RoleName|false|false")

$ownerFlags = (Invoke-Psql -Database $upDb -Statement "SELECT rolcanlogin::text||'|'||rolsuper::text||'|'||rolbypassrls::text FROM pg_roles WHERE rolname='orqentra_bootstrap_resolver';").Trim()
Check "resolver owner is NOLOGIN, non-super, non-bypassrls ($ownerFlags)" ($ownerFlags -eq 'false|false|false')

# ── Section 1 catalog invariants: proved from pg_catalog, not from the source file ──

$fk = (Invoke-Psql -Database $upDb -Statement @"
SELECT c.conrelid::regclass::text||' -> '||c.confrelid::regclass::text||' ON DELETE '||
       CASE c.confdeltype WHEN 'c' THEN 'CASCADE' WHEN 'a' THEN 'NO ACTION' WHEN 'r' THEN 'RESTRICT'
                          WHEN 'n' THEN 'SET NULL' WHEN 'd' THEN 'SET DEFAULT' END
  FROM pg_constraint c
 WHERE c.contype='f' AND c.conrelid='refresh_token_tenant_index'::regclass
   AND c.confrelid='session_refresh_tokens'::regclass;
"@).Trim()
Check "FK direction: index depends on token history, cascading ($fk)" `
      ($fk -eq 'refresh_token_tenant_index -> session_refresh_tokens ON DELETE CASCADE')

$reverseFk = (Invoke-Psql -Database $upDb -Statement "SELECT count(*) FROM pg_constraint WHERE contype='f' AND conrelid='session_refresh_tokens'::regclass AND confrelid='refresh_token_tenant_index'::regclass;").Trim()
Check 'no reverse FK: the authoritative table never depends on the routing index' ($reverseFk -eq '0')

foreach ($fn in @('resolve_refresh_selector_organization','refresh_token_tenant_index_sync')) {
    $meta = (Invoke-Psql -Database $upDb -Statement @"
SELECT pg_get_userbyid(p.proowner)||'|'||p.prosecdef::text||'|'||coalesce(array_to_string(p.proconfig,','),'(none)')
  FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
 WHERE n.nspname='public' AND p.proname='$fn';
"@).Trim()
    Check "$fn is SECURITY DEFINER, owned by the resolver role, search_path pinned ($meta)" `
          ($meta -eq 'orqentra_bootstrap_resolver|true|search_path=pg_catalog')
}

# A SECURITY DEFINER function is only as safe as what its owner can reach.
$ownerReach = (Invoke-Psql -Database $upDb -Statement @"
SELECT coalesce(string_agg(DISTINCT table_name||':'||privilege_type, ',' ORDER BY table_name||':'||privilege_type),'(none)')
  FROM information_schema.table_privileges
 WHERE grantee='orqentra_bootstrap_resolver' AND table_schema='public';
"@).Trim()
Check "resolver owner reaches ONLY the routing index ($ownerReach)" `
      ($ownerReach -eq 'refresh_token_tenant_index:INSERT,refresh_token_tenant_index:SELECT')

$dynamicSql = (Invoke-Psql -Database $upDb -Statement @"
SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
 WHERE n.nspname='public'
   AND p.proname IN ('resolve_refresh_selector_organization','refresh_token_tenant_index_sync')
   AND (p.prosrc ILIKE '%EXECUTE %' OR p.prosrc ILIKE '%format(%' OR p.prosrc ILIKE '%quote_ident%');
"@).Trim()
Check 'neither definer function uses dynamic SQL' ($dynamicSql -eq '0')

$retType = (Invoke-Psql -Database $upDb -Statement "SELECT pg_get_function_result(p.oid) FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='public' AND p.proname='resolve_refresh_selector_organization';").Trim()
Check "resolver returns only a uuid ($retType)" ($retType -eq 'uuid')

# =============================================================================
Write-Host ''
Write-Host '=== D. RLS FAIL-CLOSED WITHOUT TENANT CONTEXT ===' -ForegroundColor Cyan
$noCtx = AsIam -Database $upDb -Statement "SELECT (SELECT count(*) FROM users)||'|'||(SELECT count(*) FROM organization_memberships)||'|'||(SELECT count(*) FROM user_sessions)||'|'||(SELECT count(*) FROM session_refresh_tokens);"
Check "no context reveals nothing (users|memberships|sessions|tokens = $noCtx)" ($noCtx -eq '0|0|0|0')

$orgs = AsIam -Database $upDb -Statement "SELECT count(*) FROM organizations;"
Check "organizations readable without context, so assertActive() still works ($orgs orgs)" ([int]$orgs -ge 2)

# =============================================================================
Write-Host ''
Write-Host '=== E. LOGIN PATH ===' -ForegroundColor Cyan
$loginA = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); SELECT (SELECT count(*) FROM users WHERE email='a@harness.local')||'|'||(SELECT count(*) FROM organization_memberships WHERE user_id='$UsrA' AND organization_id='$OrgA' AND deactivated_at IS NULL);"
Check "org A context finds its user and active membership ($($loginA -split "`n" | Select-Object -Last 1))" (($loginA -split "`n" | Select-Object -Last 1) -eq '1|1')

$crossLogin = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgB',false); SELECT count(*) FROM users WHERE email='a@harness.local';"
Check 'org A account is invisible when org B context is claimed (selector is not authority)' (($crossLogin -split "`n" | Select-Object -Last 1) -eq '0')

# =============================================================================
Write-Host ''
Write-Host '=== F. REFRESH BOOTSTRAP ===' -ForegroundColor Cyan
$rawScan = AsIam -Database $upDb -Statement "SELECT count(*) FROM refresh_token_tenant_index;"
Check 'IAM cannot SELECT the bootstrap table directly (no session directory)' ($rawScan -match 'permission denied')

$resolved = AsIam -Database $upDb -Statement "SELECT public.resolve_refresh_selector_organization('legacy-selector-a1');"
Check "resolver returns the organization for a known selector ($resolved)" ($resolved -eq $OrgA)

$resolvedMiss = AsIam -Database $upDb -Statement "SELECT coalesce(public.resolve_refresh_selector_organization('no-such-selector')::text,'(null)');"
Check 'unknown selector resolves to nothing' ($resolvedMiss -eq '(null)')

$tokenNoCtx = AsIam -Database $upDb -Statement "SELECT count(*) FROM session_refresh_tokens t JOIN user_sessions s ON s.id=t.session_id WHERE t.selector='legacy-selector-a1';"
Check 'the real token row is still invisible before context is set' ($tokenNoCtx -eq '0')

$tokenWithCtx = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); SELECT count(*) FROM session_refresh_tokens t JOIN user_sessions s ON s.id=t.session_id WHERE t.selector='legacy-selector-a1';"
Check 'resolved context reveals exactly the right token' (($tokenWithCtx -split "`n" | Select-Object -Last 1) -eq '1')

$wrongCtx = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgB',false); SELECT count(*) FROM session_refresh_tokens WHERE selector='legacy-selector-a1';"
Check "a misdirected context finds nothing, so the bootstrap value cannot widen access" (($wrongCtx -split "`n" | Select-Object -Last 1) -eq '0')

$crossToken = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); SELECT count(*) FROM session_refresh_tokens WHERE organization_id='$OrgB';"
Check 'org A context cannot see org B session tokens' (($crossToken -split "`n" | Select-Object -Last 1) -eq '0')

$crossSession = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); SELECT count(*) FROM user_sessions WHERE organization_id='$OrgB';"
Check 'org A context cannot see org B sessions' (($crossSession -split "`n" | Select-Object -Last 1) -eq '0')

# =============================================================================
Write-Host ''
Write-Host '=== G. ROTATION, REPLAY AND LOGOUT WRITES ===' -ForegroundColor Cyan
$lockOk = AsIam -Database $upDb -Statement "BEGIN; SELECT set_config('app.current_organization_id','$OrgA',true); SELECT t.selector FROM session_refresh_tokens t JOIN user_sessions s ON s.id=t.session_id WHERE t.selector='legacy-selector-a1' FOR UPDATE OF t; COMMIT;"
Check 'SELECT ... FOR UPDATE still works under RLS (Batch B serialization intact)' ($lockOk -match 'legacy-selector-a1')

$rotate = AsIam -Database $upDb -Statement @"
BEGIN;
SELECT set_config('app.current_organization_id','$OrgA',true);
INSERT INTO session_refresh_tokens (selector,session_id,organization_id,token_hash,issued_at)
VALUES ('successor-a2','00000000-0000-0000-0000-000000000051','$OrgA','argon2-next', now());
UPDATE session_refresh_tokens SET consumed_at=now(), replaced_by='successor-a2' WHERE selector='legacy-selector-a1';
UPDATE user_sessions SET last_activity_at=now() WHERE id='00000000-0000-0000-0000-000000000051';
COMMIT;
"@
Check 'rotation insert + consume + activity update all succeed' ($rotate -notmatch 'ERROR' -and $rotate -notmatch 'denied')

$autoIndexed = (Invoke-Psql -Database $upDb -Statement "SELECT organization_id::text FROM refresh_token_tenant_index WHERE selector='successor-a2';").Trim()
Check "the successor was auto-mapped in the same transaction by the trigger ($autoIndexed)" ($autoIndexed -eq $OrgA)

$rollback = AsIam -Database $upDb -Statement @"
BEGIN;
SELECT set_config('app.current_organization_id','$OrgA',true);
INSERT INTO session_refresh_tokens (selector,session_id,organization_id,token_hash,issued_at)
VALUES ('rolled-back-a3','00000000-0000-0000-0000-000000000051','$OrgA','argon2-x', now());
ROLLBACK;
"@
$orphan = (Invoke-Psql -Database $upDb -Statement "SELECT count(*) FROM refresh_token_tenant_index WHERE selector='rolled-back-a3';").Trim()
Check 'a rolled-back token leaves no orphan mapping' ($orphan -eq '0')

$revoke = AsIam -Database $upDb -Statement @"
BEGIN;
SELECT set_config('app.current_organization_id','$OrgA',true);
UPDATE user_sessions SET revoked_at=now(), revoked_reason='refresh_token_replay' WHERE id='00000000-0000-0000-0000-000000000051';
UPDATE session_refresh_tokens SET revoked_at=now() WHERE session_id='00000000-0000-0000-0000-000000000051' AND revoked_at IS NULL;
COMMIT;
"@
Check 'family revocation (replay response) succeeds under RLS' ($revoke -notmatch 'ERROR' -and $revoke -notmatch 'denied')

$crossRevoke = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',true); UPDATE user_sessions SET revoked_at=now() WHERE organization_id='$OrgB'; SELECT 'rows='||(SELECT count(*) FROM user_sessions WHERE organization_id='$OrgB' AND revoked_at IS NOT NULL);"
$crossRevokeCount = (Invoke-Psql -Database $upDb -Statement "SELECT count(*) FROM user_sessions WHERE organization_id='$OrgB' AND revoked_at IS NOT NULL;").Trim()
Check 'org A cannot revoke org B sessions' ($crossRevokeCount -eq '0')

# =============================================================================
Write-Host ''
Write-Host '=== H. PRIVILEGE BOUNDARIES ===' -ForegroundColor Cyan
$auditInsert = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); INSERT INTO audit_log (organization_id,action,resource_type,resource_id) VALUES ('$OrgA','auth.login.success','user','$UsrA');"
Check 'audit_log INSERT permitted' ($auditInsert -notmatch 'denied' -and $auditInsert -notmatch 'ERROR')

$auditUpdate = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); UPDATE audit_log SET action='tampered';"
Check 'audit_log UPDATE denied (trail immutable to the service)' ($auditUpdate -match 'permission denied')

$auditDelete = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); DELETE FROM audit_log;"
Check 'audit_log DELETE denied' ($auditDelete -match 'permission denied')

$auditRead = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); SELECT count(*) FROM audit_log;"
Check 'audit_log SELECT denied (IAM never reads the trail)' ($auditRead -match 'permission denied')

$invitations = AsIam -Database $upDb -Statement "SELECT count(*) FROM invitations;"
Check 'invitations not granted at all' ($invitations -match 'permission denied')

$connectors = AsIam -Database $upDb -Statement "SELECT count(*) FROM connectors;"
Check 'resource-API tables not granted' ($connectors -match 'permission denied')

$tokenDelete = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); DELETE FROM session_refresh_tokens;"
Check 'session_refresh_tokens DELETE denied (history is append-only)' ($tokenDelete -match 'permission denied')

$indexDelete = AsIam -Database $upDb -Statement "DELETE FROM refresh_token_tenant_index;"
Check 'bootstrap index DELETE denied (mappings must outlive consumption)' ($indexDelete -match 'permission denied')

$indexRead = AsIam -Database $upDb -Statement "SELECT count(*) FROM refresh_token_tenant_index;"
Check 'bootstrap index SELECT denied (no enumerable session directory)' ($indexRead -match 'permission denied')

$indexInsert = AsIam -Database $upDb -Statement "INSERT INTO refresh_token_tenant_index (selector,organization_id) VALUES ('forged-selector','$OrgB');"
Check 'bootstrap index INSERT denied (a mapping cannot be forged)' ($indexInsert -match 'permission denied')

$indexUpdate = AsIam -Database $upDb -Statement "UPDATE refresh_token_tenant_index SET organization_id='$OrgB';"
Check 'bootstrap index UPDATE denied (a selector cannot be repointed at another tenant)' ($indexUpdate -match 'permission denied')

$createTest = AsIam -Database $upDb -Statement "CREATE TABLE iam_should_not_create (x int);"
Check 'CREATE on schema public denied' ($createTest -match 'permission denied')

$publicExec = (Invoke-Psql -Database $upDb -Statement "SELECT has_function_privilege('public','resolve_refresh_selector_organization(text)','EXECUTE')::text;").Trim()
Check 'PUBLIC cannot execute the resolver' ($publicExec -eq 'false')

# =============================================================================
Write-Host ''
Write-Host '=== I. MFA FACTORS AND RECOVERY CODES (V034) ===' -ForegroundColor Cyan

# Seed one factor + one recovery code per org, as the owner, so the restricted role's own reads
# are tested against rows it did not create.
Invoke-Psql -Database $upDb -Statement @"
INSERT INTO user_mfa_factors (id,user_id,organization_id,secret_ciphertext,secret_key_ref,status,confirmed_at)
VALUES ('00000000-0000-0000-0000-0000000000f1','$UsrA','$OrgA','vault:v1:orgA','orqentra-mfa','active',now()),
       ('00000000-0000-0000-0000-0000000000f2','$UsrB','$OrgB','vault:v1:orgB','orqentra-mfa','active',now());
INSERT INTO user_mfa_recovery_codes (id,user_id,organization_id,code_hash,lookup_digest,generation)
VALUES ('00000000-0000-0000-0000-0000000000c1','$UsrA','$OrgA','argon2-a','aaaa',1),
       ('00000000-0000-0000-0000-0000000000c2','$UsrB','$OrgB','argon2-b','bbbb',1);
"@ | Out-Null

Write-Host '--- own tenant: permitted operations' -ForegroundColor Yellow
$fSel = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); SELECT count(*) FROM user_mfa_factors;"
Check 'factor SELECT permitted in own tenant' (($fSel -split "`n" | Select-Object -Last 1) -eq '1')

$fIns = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); INSERT INTO user_mfa_factors (user_id,organization_id,secret_ciphertext,secret_key_ref,status,expires_at) VALUES ('$UsrA','$OrgA','vault:v1:pending','orqentra-mfa','pending',now()+interval '15 min');"
Check 'factor INSERT permitted (pending enrollment)' ($fIns -notmatch 'denied' -and $fIns -notmatch 'ERROR')

$fUpd = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); UPDATE user_mfa_factors SET last_used_counter=100, last_used_at=now() WHERE id='00000000-0000-0000-0000-0000000000f1';"
Check 'factor UPDATE permitted (replay counter)' ($fUpd -notmatch 'denied' -and $fUpd -notmatch 'ERROR')

$rSel = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); SELECT count(*) FROM user_mfa_recovery_codes;"
Check 'recovery SELECT permitted in own tenant' (($rSel -split "`n" | Select-Object -Last 1) -eq '1')

$rIns = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); INSERT INTO user_mfa_recovery_codes (user_id,organization_id,code_hash,lookup_digest,generation) VALUES ('$UsrA','$OrgA','argon2-new','cccc',2);"
Check 'recovery INSERT permitted (new generation)' ($rIns -notmatch 'denied' -and $rIns -notmatch 'ERROR')

$rUpd = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); UPDATE user_mfa_recovery_codes SET used_at=now() WHERE id='00000000-0000-0000-0000-0000000000c1';"
Check 'recovery UPDATE permitted (single-use consumption)' ($rUpd -notmatch 'denied' -and $rUpd -notmatch 'ERROR')

$mfaFlag = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); UPDATE users SET mfa_enabled=true WHERE id='$UsrA';"
Check 'users.mfa_enabled UPDATE permitted (display flag)' ($mfaFlag -notmatch 'denied' -and $mfaFlag -notmatch 'ERROR')

Write-Host '--- the columns IAM must never write' -ForegroundColor Yellow
foreach ($col in @(
    @{ Name='password_hash';  Sql="UPDATE users SET password_hash='attacker' WHERE id='$UsrA';" },
    @{ Name='role';           Sql="UPDATE users SET role='super_admin' WHERE id='$UsrA';" },
    @{ Name='platform_role';  Sql="UPDATE users SET platform_role='super_admin' WHERE id='$UsrA';" },
    @{ Name='deactivated_at'; Sql="UPDATE users SET deactivated_at=NULL WHERE id='$UsrA';" }
)) {
    $r = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); $($col.Sql)"
    Check "users.$($col.Name) UPDATE denied" ($r -match 'permission denied')
}

Write-Host '--- no DELETE anywhere: revocation is a status change, evidence is kept' -ForegroundColor Yellow
$fDel = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); DELETE FROM user_mfa_factors;"
Check 'factor DELETE denied' ($fDel -match 'permission denied')
$rDel = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); DELETE FROM user_mfa_recovery_codes;"
Check 'recovery DELETE denied' ($rDel -match 'permission denied')

Write-Host '--- tenant isolation' -ForegroundColor Yellow
$fCross = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); SELECT count(*) FROM user_mfa_factors WHERE organization_id='$OrgB';"
Check 'org A cannot SEE org B factors' (($fCross -split "`n" | Select-Object -Last 1) -eq '0')

$rCross = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); SELECT count(*) FROM user_mfa_recovery_codes WHERE organization_id='$OrgB';"
Check 'org A cannot SEE org B recovery codes' (($rCross -split "`n" | Select-Object -Last 1) -eq '0')

# A blocked UPDATE reports zero rows rather than an error, so the check is that org B's row is
# untouched — an attacker learns nothing and changes nothing.
AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); UPDATE user_mfa_factors SET status='revoked', revoked_at=now() WHERE organization_id='$OrgB';" | Out-Null
$bStill = (Invoke-Psql -Database $upDb -Statement "SELECT status FROM user_mfa_factors WHERE id='00000000-0000-0000-0000-0000000000f2';").Trim()
Check "org A cannot REVOKE org B's factor (still $bStill)" ($bStill -eq 'active')

AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); UPDATE user_mfa_recovery_codes SET used_at=now() WHERE organization_id='$OrgB';" | Out-Null
$bUnused = (Invoke-Psql -Database $upDb -Statement "SELECT used_at IS NULL FROM user_mfa_recovery_codes WHERE id='00000000-0000-0000-0000-0000000000c2';").Trim()
Check "org A cannot CONSUME org B's recovery code" ($bUnused -eq 't')

# Cross-tenant INSERT is refused by WITH CHECK, not merely filtered.
$fCrossIns = AsIam -Database $upDb -Statement "SELECT set_config('app.current_organization_id','$OrgA',false); INSERT INTO user_mfa_factors (user_id,organization_id,secret_ciphertext,secret_key_ref,status,confirmed_at) VALUES ('$UsrB','$OrgB','vault:v1:x','orqentra-mfa','active',now());"
Check 'org A cannot INSERT a factor into org B (WITH CHECK)' ($fCrossIns -match 'row-level security')

Write-Host '--- no tenant context: fail closed' -ForegroundColor Yellow
$noCtxMfa = AsIam -Database $upDb -Statement "SELECT (SELECT count(*) FROM user_mfa_factors)||'|'||(SELECT count(*) FROM user_mfa_recovery_codes);"
Check "no context reveals no MFA rows (factors|codes = $noCtxMfa)" ($noCtxMfa -eq '0|0')

# =============================================================================
Write-Host ''
if (-not $KeepDatabases) {
    Write-Host '=== cleanup ===' -ForegroundColor Cyan
    foreach ($db in @($freshDb, $upDb)) {
        Invoke-Psql -Database $db -Statement "REASSIGN OWNED BY $RoleName TO $Owner; DROP OWNED BY $RoleName;" | Out-Null
        Invoke-Psql -Database $db -Statement "REASSIGN OWNED BY orqentra_bootstrap_resolver TO $Owner; DROP OWNED BY orqentra_bootstrap_resolver;" | Out-Null
        Invoke-Psql -Database 'postgres' -Statement "DROP DATABASE IF EXISTS $db;" | Out-Null
    }
    Invoke-Psql -Database 'postgres' -Statement "DROP ROLE IF EXISTS $RoleName;" | Out-Null
    Invoke-Psql -Database 'postgres' -Statement "DROP ROLE IF EXISTS orqentra_bootstrap_resolver;" | Out-Null
    Write-Host 'disposable databases and roles removed.'
} else {
    Write-Host "kept: $freshDb, $upDb (role $RoleName retained)" -ForegroundColor Yellow
}

Write-Host ''
if ($script:failures -eq 0) { Write-Host 'IAM REAL-RLS HARNESS: PASS' -ForegroundColor Green; exit 0 }
else { Write-Host "IAM REAL-RLS HARNESS: FAIL ($($script:failures) checks)" -ForegroundColor Red; exit 1 }
