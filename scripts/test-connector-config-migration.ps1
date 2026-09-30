<#
.SYNOPSIS
    Real-PostgreSQL proof of V035 (configuration persistence), V036 (secret-mutation coordination)
    and V037 (Vault CAS baseline): the fresh V001->head chain (currently V038), every approved constraint, the grant/RLS posture,
    and the rebuild of the disposable orqentra_rls_test harness database.

.DESCRIPTION
    Everything here runs against DISPOSABLE databases. The script REFUSES to touch the real
    development database, and contains a hard guard to that effect.

    WHY THE HARNESS DATABASE IS REBUILT RATHER THAN UPGRADED

    orqentra_rls_test sat at V031 while real development was at V034 - three migrations behind.
    Building new RLS proofs on top of a stale schema would mean the proofs ran against a database
    shaped differently from the one they claim to describe. It is a disposable harness holding
    nothing but dev-seed residue (verified before the drop), so the honest repair is the normal
    fresh chain, which doubles as the V001->head proof.

    WHAT IS PROVEN HERE
      * V001 -> head (currently V038) applies exactly once, cleanly, and validates.
      * On a rebuild, the fresh chain up to the newest migration is applied by ONE Flyway migrate, and
        a SECOND Flyway migrate executes nothing and leaves schema history byte-identical.
      * The six columns exist with the exact approved types, nullability and defaults - V035's four
        configuration columns and V036's two secret-mutation marker columns.
      * All nine constraints REJECT every impossible state...
      * ...and ACCEPT every legitimate one, including the two shapes the rejected biconditional
        would have made impossible. Negative tests alone would pass against a table that rejects
        everything.
      * RLS stays enabled AND forced, and the tenant_isolation policy is byte-identical.
      * orqentra_api's table grant covers the new columns with NO column-level ACL and NO new
        privilege; orqentra_iam gains nothing.
      * No index was added.

.PARAMETER KeepDatabase
    Leave the rebuilt harness database in place (the default - the xUnit RLS suite needs it).

.PARAMETER SkipRebuild
    Assert against the existing orqentra_rls_test without dropping it. Used to re-check posture
    after the xUnit suite has run.
#>
[CmdletBinding()]
param(
    [switch]$SkipRebuild
)

# Not 'Stop': psql reports constraint violations on stderr, and those violations ARE the expected
# result for most checks below.
$ErrorActionPreference = 'Continue'


. "$PSScriptRoot\lib\local-postgres-credential.ps1"
$Pg          = 'orqentra-postgres'
$Owner       = 'orqentra_dev'
# Loaded at runtime from the gitignored infra/docker/.env. This was a committed literal
# mislabelled 'disposable'; it is in fact the long-lived container's superuser password.
# See scripts/lib/local-postgres-credential.ps1 for why it cannot be generated per run.
$OwnerPw = Get-LocalPostgresOwnerPassword
Set-LocalPostgresPassword -Password $OwnerPw
$HarnessDb   = 'orqentra_rls_test'
$RealDb      = 'orqentra'
$RepoRoot    = Split-Path -Parent $PSScriptRoot
$GrantFile   = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_api_grants.sql'
$MigrationsDir = Join-Path $RepoRoot 'migrations\postgresql'

# Derived from the migrations directory rather than hardcoded, so this harness keeps asserting
# "the chain reaches HEAD" as migrations are added instead of breaking on the next one.
$TargetVer = (Get-ChildItem $MigrationsDir -Filter 'V*__*.sql' |
              ForEach-Object { if ($_.Name -match '^V(\d+)__') { $Matches[1] } } |
              Sort-Object { [int]$_ } | Select-Object -Last 1)
if (-not $TargetVer) { throw "No migrations found in $MigrationsDir." }

# ── Hard guard ───────────────────────────────────────────────────────────────
# The whole script creates and drops databases. A typo pointing it at real development would be
# unrecoverable, so refuse structurally rather than relying on care.
if ($HarnessDb -eq $RealDb) {
    throw "Refusing to run: the harness database name equals the real development database."
}
if ($HarnessDb -notmatch 'rls_test') {
    throw "Refusing to run: '$HarnessDb' is not a disposable RLS test database (name must contain 'rls_test')."
}

$script:failures = 0
function Check {
    param([string]$Name, [bool]$Ok)
    if ($Ok) { Write-Host ("  [PASS] {0}" -f $Name) -ForegroundColor Green }
    else     { Write-Host ("  [FAIL] {0}" -f $Name) -ForegroundColor Red; $script:failures++ }
}

function Invoke-Psql {
    param([string]$Database, [string]$Statement, [string]$AsUser = $Owner, [string]$AsPassword = $OwnerPw)
    $a = @('exec','-e',"PGPASSWORD=$AsPassword",$Pg,'psql','-U',$AsUser,'-d',$Database,
           '-v','ON_ERROR_STOP=0','-At','-c',$Statement)
    return (& docker @a 2>&1 | Out-String)
}

function Invoke-PsqlFile {
    param([string]$Database, [string]$HostPath)
    $sql = Get-Content -Raw $HostPath
    $a = @('exec','-i','-e','PGPASSWORD',$Pg,'psql','-U',$Owner,'-d',$Database,'-v','ON_ERROR_STOP=1')
    return ($sql | & docker @a 2>&1 | Out-String)
}

<# Returns $true when the statement was REFUSED by the named constraint. #>
function Test-Rejected {
    param([string]$Database, [string]$Statement, [string]$Constraint)
    $out = Invoke-Psql -Database $Database -Statement $Statement
    return ($out -match 'violates check constraint' -and $out -match [regex]::Escape($Constraint))
}

<# Returns $true when the statement was ACCEPTED. #>
function Test-Accepted {
    param([string]$Database, [string]$Statement)
    $out = Invoke-Psql -Database $Database -Statement $Statement
    return ($out -notmatch 'ERROR')
}

Write-Host ''
Write-Host '=== V035 + V036 + V037 connector configuration / secret-mutation - migration proof ===' -ForegroundColor Cyan
Write-Host ("    harness database: {0}   (real development '{1}' is never touched)" -f $HarnessDb, $RealDb)
Write-Host ''

# ═════════════════════════════════════════════════════════════════════════════
# 1. Rebuild the harness database through the fresh chain
# ═════════════════════════════════════════════════════════════════════════════
if (-not $SkipRebuild) {
    Write-Host "--- rebuilding the disposable harness database (V001 -> V$TargetVer) ---" -ForegroundColor Yellow

    # Record what is being discarded, so "nothing of value was lost" is an observation and not an
    # assumption. Printed as counts only.
    $before = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT 'connectors=' || (SELECT count(*) FROM connectors)
    || ' organizations=' || (SELECT count(*) FROM organizations)
    || ' users=' || (SELECT count(*) FROM users)
    || ' audit_log=' || (SELECT count(*) FROM audit_log);
"@).Trim()
    Write-Host ("    discarding: {0}" -f $before)

    Invoke-Psql -Database 'postgres' -Statement "DROP DATABASE IF EXISTS $HarnessDb WITH (FORCE);" | Out-Null
    Invoke-Psql -Database 'postgres' -Statement "CREATE DATABASE $HarnessDb OWNER $Owner;" | Out-Null

    $flywayArgs = @('run','--rm','-e','FLYWAY_PASSWORD','--network','host','-v',"${MigrationsDir}:/flyway/sql",
                    'flyway/flyway:10',"-url=jdbc:postgresql://localhost:5433/$HarnessDb",
                    "-user=$Owner",'-connectRetries=10','migrate')
    $flywayOut = & docker @flywayArgs 2>&1 | Out-String

    Check "fresh chain V001 -> V$TargetVer applied without error" ($flywayOut -notmatch '(?m)^ERROR')
    # Semantic, not count-pinned: the number of migrations in the chain grows over time, so a
    # literal count is a latent failure. What matters is the version the database reached.
    Check "flyway reports V$TargetVer as the last migration applied" `
        ((Invoke-Psql -Database $HarnessDb -Statement "SELECT max(version) FROM flyway_schema_history WHERE success;").Trim() -eq $TargetVer)
    Check "first flyway migrate executed V$TargetVer" `
        ($flywayOut -match ('Migrating schema \S+ to version \W?0*{0}\b' -f [int]$TargetVer))

    $grantOut = Invoke-PsqlFile -Database $HarnessDb -HostPath $GrantFile
    Check 'orqentra_api grant matrix applied to the rebuilt database' ($grantOut -notmatch '(?m)^ERROR|refusing')

    # A versioned migration runs exactly once, and what prevents a second execution is Flyway's schema
    # history and checksum - not IF NOT EXISTS guards in the SQL, which would silently accept a
    # same-named object of a different shape. So nothing is replayed by hand: Flyway runs again against
    # the freshly migrated database and must execute nothing and leave history byte-identical.
    $historyQuery = @"
SELECT installed_rank::text || '|' || coalesce(version,'') || '|' || coalesce(checksum::text,'')
    || '|' || installed_on::text || '|' || success::text
  FROM flyway_schema_history ORDER BY installed_rank;
"@
    $historyBefore = (Invoke-Psql -Database $HarnessDb -Statement $historyQuery).Trim()
    $secondOut = & docker @flywayArgs 2>&1 | Out-String
    Check 'second flyway migrate completed without error' ($secondOut -notmatch '(?m)^ERROR')
    Check 'second flyway migrate reports no pending migration' ($secondOut -match 'is up to date\. No migration necessary')
    Check "second flyway migrate executed nothing - V$TargetVer was not run again" ($secondOut -notmatch 'Migrating schema')
    $historyAfter = (Invoke-Psql -Database $HarnessDb -Statement $historyQuery).Trim()
    Check 'schema history byte-identical after the second migrate (no row added or rewritten)' `
        ($historyAfter -ne '' -and $historyAfter -eq $historyBefore)
}

# ═════════════════════════════════════════════════════════════════════════════
# 2. Migration history
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- migration history ---' -ForegroundColor Yellow

$maxVersion = (Invoke-Psql -Database $HarnessDb -Statement "SELECT max(version) FROM flyway_schema_history;").Trim()
Check "flyway head is $TargetVer (found $maxVersion)" ($maxVersion -eq $TargetVer)

foreach ($v in (@("035", "036", "037", $TargetVer) | Select-Object -Unique)) {
    $rows = (Invoke-Psql -Database $HarnessDb -Statement "SELECT count(*) FROM flyway_schema_history WHERE version='$v';").Trim()
    Check "V$v applied exactly once (found $rows row(s))" ($rows -eq '1')
}

$allOk = (Invoke-Psql -Database $HarnessDb -Statement "SELECT count(*) FROM flyway_schema_history WHERE success = false;").Trim()
Check 'every migration in history succeeded' ($allOk -eq '0')

# V041: the fresh chain must not end with the V018 seed's legacy '[]' declaration. Identifiers only
# (catalog values); the sale.order set is the untouched seed's no-snapshot fallback.
$seedTypes = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT string_agg(e->>'event_type', ',' ORDER BY e->>'event_type')
  FROM connectors c, jsonb_array_elements(c.event_type_definitions) e
 WHERE c.id = 'a1b2c3d4-e5f6-7890-abcd-ef1234567890';
"@).Trim()
Check "V041 repaired the V018 seed declaration on the fresh chain (found '$seedTypes')" `
    ($seedTypes -eq 'sale_order_cancelled,sale_order_confirmed,sale_order_created')

$validateArgs = @('run','--rm','-e','FLYWAY_PASSWORD','--network','host','-v',"${MigrationsDir}:/flyway/sql",
                  'flyway/flyway:10',"-url=jdbc:postgresql://localhost:5433/$HarnessDb",
                  "-user=$Owner",'-connectRetries=10','validate')
$validateOut = & docker @validateArgs 2>&1 | Out-String
Check "flyway validate passes (no checksum drift in V001-V$TargetVer)" ($validateOut -match 'Successfully validated' -and $validateOut -notmatch '(?m)^ERROR')

# ═════════════════════════════════════════════════════════════════════════════
# 3. Column shape
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- column definitions ---' -ForegroundColor Yellow

$expectedColumns = @{
    'configuration'                   = 'jsonb|NO|''{}''::jsonb'
    'configuration_schema_version'    = 'integer|YES|'
    'configuration_revision'          = 'bigint|NO|0'
    'verified_configuration_revision' = 'bigint|YES|'
    # V036: both nullable with NO default. That is a pure catalog change - cheaper than a catalog
    # default and structurally incapable of rewriting the table.
    'pending_secret_mutation_id'         = 'uuid|YES|'
    "pending_secret_mutation_started_at" = "timestamp with time zone|YES|"
    # V037: the Vault CAS baseline. Nullable, no default - a pure catalog change.
    "pending_secret_mutation_vault_base_version" = "bigint|YES|"
}

foreach ($col in $expectedColumns.Keys | Sort-Object) {
    $actual = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT data_type || '|' || is_nullable || '|' || coalesce(column_default,'')
  FROM information_schema.columns
 WHERE table_name='connectors' AND column_name='$col';
"@).Trim()
    Check "$col is $($expectedColumns[$col]) (found $actual)" ($actual -eq $expectedColumns[$col])
}

# ═════════════════════════════════════════════════════════════════════════════
# 4. Constraints exist
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- constraints present ---' -ForegroundColor Yellow

$expectedConstraints = @(
    'connectors_configuration_is_object',
    'connectors_configuration_schema_version_positive',
    'connectors_configuration_revision_non_negative',
    'connectors_configuration_revision_has_schema',
    'connectors_configuration_without_schema_is_empty',
    'connectors_verified_revision_range',
    # V036
    'connectors_pending_secret_mutation_paired',
    'connectors_pending_secret_mutation_needs_epoch',
    "connectors_pending_secret_mutation_not_verified",
    # V037
    "connectors_pending_secret_mutation_baseline_paired",
    "connectors_pending_secret_mutation_baseline_valid"
)

foreach ($c in $expectedConstraints) {
    $found = (Invoke-Psql -Database $HarnessDb -Statement "SELECT count(*) FROM pg_constraint WHERE conname='$c' AND conrelid='connectors'::regclass;").Trim()
    Check "constraint $c exists" ($found -eq '1')
}

# ═════════════════════════════════════════════════════════════════════════════
# 5. Fixture row for behavioural constraint tests
# ═════════════════════════════════════════════════════════════════════════════
$FixOrg = '00000000-0000-0000-0000-0000000f0035'
$FixCon = '00000000-0000-0000-0000-0000000c0035'

Invoke-Psql -Database $HarnessDb -Statement @"
INSERT INTO organizations (id,name,slug,timezone,region,plan_id)
SELECT '$FixOrg','V035 Constraint Fixture','v035-fixture','UTC','eu-west',p.id
  FROM tenant_plans p WHERE p.plan_code='starter'
ON CONFLICT (id) DO NOTHING;
INSERT INTO connectors (id,organization_id,connector_type,source_system,credential_ref,
                        auth_method,transport_mode,event_type_definitions,ues_mapping,
                        retry_policy,rate_limit_policy,version,enabled)
VALUES ('$FixCon','$FixOrg','erp','odoo','vault:secret/orqentra/test/organizations/$FixOrg/connectors/$FixCon',
        'api_key','polling',
        jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')),
        '{}'::jsonb,'{}'::jsonb,'{}'::jsonb,'17.0',true)
ON CONFLICT (id) DO NOTHING;
"@ | Out-Null

$fixtureOk = (Invoke-Psql -Database $HarnessDb -Statement "SELECT count(*) FROM connectors WHERE id='$FixCon';").Trim()
Check 'constraint fixture row exists (non-vacuity for every check below)' ($fixtureOk -eq '1')

$initial = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT configuration::text || '|' || coalesce(configuration_schema_version::text,'NULL')
    || '|' || configuration_revision::text
    || '|' || coalesce(verified_configuration_revision::text,'NULL')
  FROM connectors WHERE id='$FixCon';
"@).Trim()
Check "a new row defaults to {}/NULL/0/NULL (found $initial)" ($initial -eq '{}|NULL|0|NULL')

$initialMarker = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT coalesce(pending_secret_mutation_id::text,'NULL')
    || '|' || coalesce(pending_secret_mutation_started_at::text,'NULL')
  FROM connectors WHERE id='$FixCon';
"@).Trim()
Check "a new row has NO pending secret mutation (found $initialMarker)" ($initialMarker -eq 'NULL|NULL')

function Reset-Fixture {
    Invoke-Psql -Database $HarnessDb -Statement @"
UPDATE connectors SET configuration='{}'::jsonb, configuration_schema_version=NULL,
       configuration_revision=0, verified_configuration_revision=NULL,
       pending_secret_mutation_id=NULL, pending_secret_mutation_started_at=NULL,
       pending_secret_mutation_vault_base_version=NULL
 WHERE id='$FixCon';
"@ | Out-Null
}

# ═════════════════════════════════════════════════════════════════════════════
# 6. NEGATIVE: every impossible state is refused
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- constraints REJECT impossible states ---' -ForegroundColor Yellow

# NOTE ON QUOTING: JSON literals are built with to_jsonb()/jsonb_build_object() rather than written
# as '{"url":"..."}'::jsonb. PowerShell 5.1 mangles embedded double quotes when passing arguments to
# a native executable, so a quoted JSON literal reaches psql corrupted and the statement fails for
# the wrong reason. These constructors need no double quotes at all.
#
# NOTE ON ISOLATION: each negative sets whatever OTHER columns are needed so the constraint under
# test is the one that fires. Without that, 'negative revision' is caught first by
# ..._revision_has_schema (since -1 <> 0 while the schema is NULL) and the test would pass while
# proving nothing about the constraint it names.
$negatives = @(
    @{ N='configuration = JSON array';   S="UPDATE connectors SET configuration='[]'::jsonb WHERE id='$FixCon';";        C='connectors_configuration_is_object' },
    @{ N='configuration = JSON null';    S="UPDATE connectors SET configuration='null'::jsonb WHERE id='$FixCon';";      C='connectors_configuration_is_object' },
    @{ N='configuration = JSON number';  S="UPDATE connectors SET configuration='42'::jsonb WHERE id='$FixCon';";        C='connectors_configuration_is_object' },
    @{ N='configuration = JSON string';  S="UPDATE connectors SET configuration=to_jsonb('x'::text) WHERE id='$FixCon';"; C='connectors_configuration_is_object' },
    @{ N='schema version 0';             S="UPDATE connectors SET configuration_schema_version=0 WHERE id='$FixCon';";   C='connectors_configuration_schema_version_positive' },
    @{ N='schema version negative';      S="UPDATE connectors SET configuration_schema_version=-1 WHERE id='$FixCon';";  C='connectors_configuration_schema_version_positive' },
    @{ N='negative revision (schema set, to isolate)'; S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=-1 WHERE id='$FixCon';"; C='connectors_configuration_revision_non_negative' },
    @{ N='revision > 0 with schema NULL';S="UPDATE connectors SET configuration_revision=1, configuration_schema_version=NULL WHERE id='$FixCon';"; C='connectors_configuration_revision_has_schema' },
    @{ N='NON-EMPTY configuration with schema NULL'; S="UPDATE connectors SET configuration=jsonb_build_object('url','https://x.test'), configuration_schema_version=NULL WHERE id='$FixCon';"; C='connectors_configuration_without_schema_is_empty' },
    @{ N='verified > current revision';  S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=3, verified_configuration_revision=4 WHERE id='$FixCon';"; C='connectors_verified_revision_range' },
    @{ N='verified = 0';                 S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=3, verified_configuration_revision=0 WHERE id='$FixCon';"; C='connectors_verified_revision_range' },

    # ── V036: secret-mutation coordination ──
    #
    # Each of these sets whatever ELSE is needed so the NAMED constraint is the one that fires.
    # A marker on a verified current epoch violates ..._not_verified first, so the two pairing
    # cases move the epoch past the verified one to isolate ..._paired. Without that they would
    # pass while proving something else entirely.
    @{ N='marker id without a start time';      S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=2, pending_secret_mutation_id=gen_random_uuid() WHERE id='$FixCon';"; C='connectors_pending_secret_mutation_paired' },
    @{ N='start time without a marker id';      S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=2, pending_secret_mutation_started_at=now() WHERE id='$FixCon';"; C='connectors_pending_secret_mutation_paired' },
    @{ N='marker on an UNADOPTED connector';    S="UPDATE connectors SET pending_secret_mutation_id=gen_random_uuid(), pending_secret_mutation_started_at=now() WHERE id='$FixCon';"; C='connectors_pending_secret_mutation_needs_epoch' },
    @{ N='marker on a VERIFIED current epoch';  S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=3, verified_configuration_revision=3, pending_secret_mutation_id=gen_random_uuid(), pending_secret_mutation_started_at=now() WHERE id='$FixCon';"; C='connectors_pending_secret_mutation_not_verified' },

    # ── V037: the Vault CAS baseline ──
    #
    # The pairing is ONE-DIRECTIONAL by design: a baseline without a marker is debris and is
    # refused, but a MARKER WITHOUT A BASELINE is legal - that is exactly a mutation opened under
    # V036, and forbidding it would have made this migration unappliable to any database with a
    # stuck marker, which is the very thing D3C exists to resolve.
    @{ N='baseline without a marker';         S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=2, pending_secret_mutation_vault_base_version=5 WHERE id='$FixCon';"; C='connectors_pending_secret_mutation_baseline_paired' },
    @{ N='negative baseline version';         S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=2, pending_secret_mutation_id=gen_random_uuid(), pending_secret_mutation_started_at=now(), pending_secret_mutation_vault_base_version=-1 WHERE id='$FixCon';"; C='connectors_pending_secret_mutation_baseline_valid' }
)

foreach ($n in $negatives) {
    Reset-Fixture
    Check ("rejects: {0}  ->  {1}" -f $n.N, $n.C) (Test-Rejected -Database $HarnessDb -Statement $n.S -Constraint $n.C)
}
Reset-Fixture

# ═════════════════════════════════════════════════════════════════════════════
# 7. POSITIVE: every legitimate state is accepted
# ═════════════════════════════════════════════════════════════════════════════
# Without these, a table that rejected EVERYTHING would pass section 6 completely.
Write-Host ''
Write-Host '--- constraints ACCEPT every legitimate state ---' -ForegroundColor Yellow

$positives = @(
    @{ N='{} / schema NULL / rev 0            (legacy, not adopted)';       S="UPDATE connectors SET configuration='{}'::jsonb, configuration_schema_version=NULL, configuration_revision=0, verified_configuration_revision=NULL WHERE id='$FixCon';" },
    @{ N='{} / schema 1 / rev 0               (staged schema)';             S="UPDATE connectors SET configuration='{}'::jsonb, configuration_schema_version=1, configuration_revision=0 WHERE id='$FixCon';" },
    @{ N='NON-EMPTY / schema 1 / rev 0        (approved D5 shadow)';        S="UPDATE connectors SET configuration=jsonb_build_object('url','https://shadow.test'), configuration_schema_version=1, configuration_revision=0 WHERE id='$FixCon';" },
    @{ N='{} / schema 1 / rev 1               (intentionally empty, adopted)'; S="UPDATE connectors SET configuration='{}'::jsonb, configuration_schema_version=1, configuration_revision=1 WHERE id='$FixCon';" },
    @{ N='NON-EMPTY / schema 1 / rev 1        (ordinary adopted config)';   S="UPDATE connectors SET configuration=jsonb_build_object('url','https://odoo.test','port',8069,'tls',true), configuration_schema_version=1, configuration_revision=1 WHERE id='$FixCon';" },
    @{ N='rev 5 / verified 5                  (current config verified)';   S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=5, verified_configuration_revision=5 WHERE id='$FixCon';" },
    @{ N='rev 5 / verified 3                  (stale verification retained)'; S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=5, verified_configuration_revision=3 WHERE id='$FixCon';" },

    # ── V036: the legitimate mutation states ──
    @{ N='rev 5 / verified 3 / marker set     (mutation in flight)';       S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=5, verified_configuration_revision=3, pending_secret_mutation_id=gen_random_uuid(), pending_secret_mutation_started_at=now() WHERE id='$FixCon';" },
    @{ N='rev 5 / verified NULL / marker set  (never verified, mutating)'; S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=5, verified_configuration_revision=NULL, pending_secret_mutation_id=gen_random_uuid(), pending_secret_mutation_started_at=now() WHERE id='$FixCon';" },
    @{ N='rev 5 / verified 5 / no marker      (settled and verified)';     S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=5, verified_configuration_revision=5, pending_secret_mutation_id=NULL, pending_secret_mutation_started_at=NULL WHERE id='$FixCon';" },

    # ── V037: legitimate baseline states ──
    @{ N='marker + baseline 0                  (path never existed)';      S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=5, verified_configuration_revision=3, pending_secret_mutation_id=gen_random_uuid(), pending_secret_mutation_started_at=now(), pending_secret_mutation_vault_base_version=0 WHERE id='$FixCon';" },
    @{ N='marker + baseline 12                 (bound to a real version)';  S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=5, verified_configuration_revision=3, pending_secret_mutation_id=gen_random_uuid(), pending_secret_mutation_started_at=now(), pending_secret_mutation_vault_base_version=12 WHERE id='$FixCon';" },
    @{ N='marker with NO baseline              (legacy pre-V037 mutation)'; S="UPDATE connectors SET configuration_schema_version=1, configuration_revision=5, verified_configuration_revision=3, pending_secret_mutation_id=gen_random_uuid(), pending_secret_mutation_started_at=now(), pending_secret_mutation_vault_base_version=NULL WHERE id='$FixCon';" }
)

foreach ($p in $positives) {
    Reset-Fixture
    Check ("accepts: {0}" -f $p.N) (Test-Accepted -Database $HarnessDb -Statement $p.S)
}
Reset-Fixture

# ═════════════════════════════════════════════════════════════════════════════
# 8. RLS posture
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- row-level security ---' -ForegroundColor Yellow

$rls = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT relrowsecurity::text || '|' || relforcerowsecurity::text
  FROM pg_class WHERE relname='connectors';
"@).Trim()
Check "connectors RLS enabled AND forced (found $rls)" ($rls -eq 'true|true')

$policyCount = (Invoke-Psql -Database $HarnessDb -Statement "SELECT count(*) FROM pg_policies WHERE tablename='connectors';").Trim()
Check "exactly one policy on connectors (found $policyCount) - no new policy was needed" ($policyCount -eq '1')

# The policy predicates on organization_id ONLY, which is precisely why it protects the four new
# columns without being touched: RLS governs the ROW.
$policyDef = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT policyname || '|' || qual FROM pg_policies WHERE tablename='connectors';
"@).Trim()
Check 'tenant_isolation policy unchanged and organization-scoped' `
    ($policyDef -match '^tenant_isolation\|' -and $policyDef -match 'app.current_organization_id' `
     -and $policyDef -notmatch 'configuration')

# ═════════════════════════════════════════════════════════════════════════════
# 9. Privileges
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- privileges ---' -ForegroundColor Yellow

$apiPrivs = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT string_agg(DISTINCT privilege_type, ',' ORDER BY privilege_type)
  FROM information_schema.role_table_grants
 WHERE grantee='orqentra_api' AND table_schema='public' AND table_name='connectors';
"@).Trim()
Check "orqentra_api holds exactly INSERT,SELECT,UPDATE on connectors (found $apiPrivs)" ($apiPrivs -eq 'INSERT,SELECT,UPDATE')

# THE DECISIVE CHECK. A table-level grant covers columns added later; a column-scoped one does not.
# pg_attribute.attacl is the authority - information_schema.column_privileges merely EXPANDS a
# table grant per column and would look identical either way.
$columnAcl = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT count(*) FROM pg_attribute
 WHERE attrelid='connectors'::regclass AND attnum>0 AND NOT attisdropped AND attacl IS NOT NULL;
"@).Trim()
Check "no column-level ACL on connectors (found $columnAcl) - the table grant covers the new columns" ($columnAcl -eq '0')

foreach ($p in @('DELETE','TRUNCATE','REFERENCES','TRIGGER')) {
    $has = (Invoke-Psql -Database $HarnessDb -Statement "SELECT has_table_privilege('orqentra_api','connectors','$p')::text;").Trim()
    Check "orqentra_api does NOT hold $p on connectors" ($has -eq 'false')
}

$apiCanCreate = (Invoke-Psql -Database $HarnessDb -Statement "SELECT has_schema_privilege('orqentra_api','public','CREATE')::text;").Trim()
Check 'orqentra_api has no CREATE on schema public' ($apiCanCreate -eq 'false')

$apiPosture = (Invoke-Psql -Database $HarnessDb -Statement "SELECT rolsuper::text || '|' || rolbypassrls::text FROM pg_roles WHERE rolname='orqentra_api';").Trim()
Check "orqentra_api is non-superuser and non-BYPASSRLS (found $apiPosture)" ($apiPosture -eq 'false|false')

# IAM must gain nothing from a connector-table migration.
$iamExists = (Invoke-Psql -Database $HarnessDb -Statement "SELECT count(*) FROM pg_roles WHERE rolname='orqentra_iam';").Trim()
if ($iamExists -eq '1') {
    $iamPrivs = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT count(*) FROM information_schema.role_table_grants
 WHERE grantee='orqentra_iam' AND table_schema='public' AND table_name='connectors';
"@).Trim()
    Check "orqentra_iam has NO privilege on connectors (found $iamPrivs grant row(s))" ($iamPrivs -eq '0')
} else {
    Check 'orqentra_iam does not exist in this cluster - it can hold no connector privilege' $true
}

# ═════════════════════════════════════════════════════════════════════════════
# 10. No unnecessary index
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- indexes ---' -ForegroundColor Yellow

$indexes = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT string_agg(i.relname, ',' ORDER BY i.relname)
  FROM pg_index ix JOIN pg_class i ON i.oid=ix.indexrelid JOIN pg_class t ON t.oid=ix.indrelid
 WHERE t.relname='connectors';
"@).Trim()
# What this script proves is that V035-V037 added no index. It used to assert that as "the index set
# equals the pre-V035 set", which stops being true the moment a LATER reviewed migration legitimately
# adds one - V038 adds connectors_organization_id_id_key, a redundant (organization_id, id) unique index
# used only as a tenant-safe composite foreign-key target. So the check subtracts the indexes later
# migrations are known to add, and still fails on any index nobody reviewed.
$expectedIndexes = 'connectors_pkey,idx_connectors_health_status,idx_connectors_organization_id,idx_connectors_source_system'
$laterMigrationIndexes = @('connectors_organization_id_id_key')   # V038
$indexesAttributableToV035toV037 = (@($indexes -split ',' | Where-Object { $_ -and ($_ -notin $laterMigrationIndexes) }) -join ',')
Check "connectors index set unchanged by V035-V037 - they added none (found $indexes)" `
    ($indexesAttributableToV035toV037 -eq $expectedIndexes)

# The multi-instance invariant, re-asserted because V035 touched this table.
$uniqueOnSource = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT count(*) FROM pg_index ix JOIN pg_class t ON t.oid=ix.indrelid
 WHERE t.relname='connectors' AND ix.indisunique
   AND pg_get_indexdef(ix.indexrelid) LIKE '%source_system%';
"@).Trim()
Check 'no UNIQUE index covering source_system (multi-instance invariant intact)' ($uniqueOnSource -eq '0')

# ═════════════════════════════════════════════════════════════════════════════
# 11. Column comments survived
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- durable documentation ---' -ForegroundColor Yellow

foreach ($col in @('configuration','configuration_schema_version','configuration_revision','verified_configuration_revision')) {
    $comment = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT coalesce(col_description('connectors'::regclass,
       (SELECT attnum FROM pg_attribute WHERE attrelid='connectors'::regclass AND attname='$col')), '');
"@).Trim()
    Check "$col carries a durable COMMENT" ($comment.Length -gt 40)
}

$epochComment = (Invoke-Psql -Database $HarnessDb -Statement @"
SELECT col_description('connectors'::regclass,
       (SELECT attnum FROM pg_attribute WHERE attrelid='connectors'::regclass AND attname='configuration_revision'));
"@).Trim()
Check 'configuration_revision is documented as an EPOCH whose gaps are expected' `
    ($epochComment -match 'epoch' -and $epochComment -match 'GAPS ARE EXPECTED' `
     -and $epochComment -match 'NOT a count')

# ═════════════════════════════════════════════════════════════════════════════
# Cleanup + result
# ═════════════════════════════════════════════════════════════════════════════
Invoke-Psql -Database $HarnessDb -Statement "DELETE FROM connectors WHERE id='$FixCon';" | Out-Null
Invoke-Psql -Database $HarnessDb -Statement "DELETE FROM organizations WHERE id='$FixOrg';" | Out-Null

Write-Host ''
if ($script:failures -eq 0) {
    Write-Host 'ALL CHECKS PASSED' -ForegroundColor Green
    exit 0
} else {
    Write-Host ("{0} CHECK(S) FAILED" -f $script:failures) -ForegroundColor Red
    exit 1
}
