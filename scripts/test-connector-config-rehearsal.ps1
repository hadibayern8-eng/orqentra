<#
.SYNOPSIS
    Migration upgrade rehearsal: back up real development, prove the backup restores, apply the
    PENDING migrations to the restored clone, and prove nothing that already existed changed.

.DESCRIPTION
    THIS SCRIPT NEVER MODIFIES REAL DEVELOPMENT. It reads it (pg_dump) and writes only to a
    disposable rehearsal database. Applying anything to the real database is a separate, later,
    explicitly gated step.

    VERSION-AGNOSTIC BY DESIGN. It discovers the target from the migrations directory rather than
    hardcoding one, so the same harness rehearses V035, V036 and everything after them. A
    single-use rehearsal script is a script that stops being run.

    WHY REHEARSE AT ALL WHEN THE MIGRATION IS ADDITIVE

    "Additive" is a claim about the SQL, not about the outcome. The rehearsal turns it into an
    observation: every pre-existing column of every connector row is digested before and after, and
    the two must match exactly. That covers the failure this phase most needs to exclude - a
    migration that quietly touches _odoo_config or credential_ref and leaves the live Odoo connector
    subtly broken.

    DIGESTS, NOT VALUES. credential_ref and _odoo_config are compared by md5 and by key STRUCTURE.
    No secret, credential, reference or configuration value is ever printed.

    ONCE THROUGH FLYWAY, NEVER BY HAND. The pending migration is applied by one Flyway migrate, the
    operator grant script is applied after it, and a SECOND Flyway migrate must then execute nothing
    and leave schema history byte-identical, followed by a validate against the unchanged checksum.
    That is the versioned-migration guarantee. Migration SQL is never replayed by hand as a
    correctness criterion: a versioned migration is expected to fail loudly on objects it already
    created.

.PARAMETER BackupDir
    Where the retained pre-migration backup is written. Defaults to %USERPROFILE%\orqentra-backups.
#>
[CmdletBinding()]
param(
    [string]$BackupDir = (Join-Path $env:USERPROFILE 'orqentra-backups'),

    # The version being rehearsed. Defaults to the highest migration FILE present, which is what
    # "apply what is pending" actually means.
    [string]$TargetVersion
)

$ErrorActionPreference = 'Continue'


. "$PSScriptRoot\lib\local-postgres-credential.ps1"
$Pg           = 'orqentra-postgres'
$Owner        = 'orqentra_dev'
# Loaded at runtime from the gitignored infra/docker/.env. This was a committed literal
# mislabelled 'disposable'; it is in fact the long-lived container's superuser password.
# See scripts/lib/local-postgres-credential.ps1 for why it cannot be generated per run.
$OwnerPw = Get-LocalPostgresOwnerPassword
Set-LocalPostgresPassword -Password $OwnerPw
$RealDb       = 'orqentra'
$RepoRoot     = Split-Path -Parent $PSScriptRoot
$MigrationsDir = Join-Path $RepoRoot 'migrations\postgresql'
$GrantFile    = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_api_grants.sql'

# Discover the target from the migration files unless one was named explicitly.
if (-not $TargetVersion) {
    $TargetVersion = (Get-ChildItem $MigrationsDir -Filter 'V*__*.sql' |
        ForEach-Object { if ($_.Name -match '^V(\d+)__') { $Matches[1] } } |
        Sort-Object { [int]$_ } | Select-Object -Last 1)
}
if (-not $TargetVersion) { throw 'Could not determine a target migration version.' }

$TargetFile = (Get-ChildItem $MigrationsDir -Filter "V${TargetVersion}__*.sql" | Select-Object -First 1)
if (-not $TargetFile) { throw "No migration file found for V$TargetVersion." }

$RehearsalDb  = "orqentra_rehearsal_v$TargetVersion"

if ($RehearsalDb -eq $RealDb) { throw "Refusing to run: rehearsal database equals the real database." }

$script:failures = 0
function Check {
    param([string]$Name, [bool]$Ok)
    if ($Ok) { Write-Host ("  [PASS] {0}" -f $Name) -ForegroundColor Green }
    else     { Write-Host ("  [FAIL] {0}" -f $Name) -ForegroundColor Red; $script:failures++ }
}

function Invoke-Psql {
    param([string]$Database, [string]$Statement)
    $a = @('exec','-e','PGPASSWORD',$Pg,'psql','-U',$Owner,'-d',$Database,'-v','ON_ERROR_STOP=0','-At','-c',$Statement)
    return (& docker @a 2>&1 | Out-String)
}

<#
    The complete PRE-MIGRATION state of every connector row, as one digest per row plus a set of
    individually comparable digests for the fields this phase must prove untouched.

    Every ORIGINAL column is included in the row digest. A per-column list would silently miss a
    column somebody forgot to name; digesting the whole row cannot.
#>
$DigestQuery = @"
SELECT id::text
    || '|row='    || md5(ROW(id,organization_id,connector_type,source_system,credential_ref,
                            transport_mode,event_type_definitions,ues_mapping,enabled,health_status,
                            last_successful_sync_at,last_error,created_at,auth_method,
                            polling_interval_sec,retry_policy,rate_limit_policy,version,
                            backfill_supported,incremental_sync_supported,data_retention_policy,
                            sync_log_retention_days,last_error_occurred_at,events_ingested_today,
                            consecutive_failures)::text)
    || '|ues='    || md5(ues_mapping::text)
    || '|odoocfg='|| md5(coalesce(ues_mapping->>'_odoo_config',''))
    || '|cref='   || md5(credential_ref)
    || '|enabled='|| enabled::text
    || '|health=' || health_status
    || '|version='|| version
    || '|source=' || source_system
    || '|type='   || connector_type
  FROM connectors WHERE source_system <> 'rehearsal_fixture' ORDER BY id;
"@

Write-Host ''
Write-Host ("=== upgrade rehearsal: target V{0} ===" -f $TargetVersion) -ForegroundColor Cyan
Write-Host ("    real development '{0}' is READ ONLY here; migrations are applied to '{1}'" -f $RealDb, $RehearsalDb)
Write-Host ''

# ═════════════════════════════════════════════════════════════════════════════
# 1. Pre-flight: record real development state (head is recorded, never assumed)
# ═════════════════════════════════════════════════════════════════════════════
Write-Host '--- pre-flight ---' -ForegroundColor Yellow

# The head is RECORDED, not asserted against a literal. This script is a reusable rehearsal
# harness: it proves that applying whatever is pending to a clone of real development changes
# nothing that already existed. Hardcoding a version would make it single-use.
$realHead = (Invoke-Psql -Database $RealDb -Statement "SELECT max(version) FROM flyway_schema_history;").Trim()
Write-Host ("    real development head: V{0}" -f $realHead)

$realConnectors = (Invoke-Psql -Database $RealDb -Statement "SELECT count(*) FROM connectors;").Trim()
Write-Host ("    real development holds {0} connector row(s)" -f $realConnectors)

$targetSha = (Get-FileHash -Algorithm SHA256 -Path $TargetFile.FullName).Hash.ToLower()
Write-Host ("    V$TargetVersion file  : {0}" -f $TargetFile.Name)
Write-Host ("    V$TargetVersion SHA-256: {0}" -f $targetSha)

# ═════════════════════════════════════════════════════════════════════════════
# 2. Backup - retained as the pre-migration recovery artifact
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- backup ---' -ForegroundColor Yellow

if (-not (Test-Path $BackupDir)) { New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null }
$stamp      = Get-Date -Format 'yyyyMMdd-HHmmss'
# Named after the migration the backup PRECEDES, not the head it was taken at. "preV035" for a
# backup taken while the database was at V035 reads as "before V035" and means the opposite of what
# the artifact is - which is exactly the confusion this name has already caused once.
$backupName = "orqentra-pre-v$TargetVersion-$stamp.dump"
$backupPath = Join-Path $BackupDir $backupName

# Custom format: compressed, and pg_restore can rebuild into a differently-named database.
$dumpOut = & docker exec -e PGPASSWORD $Pg pg_dump -U $Owner -d $RealDb -Fc -f "/tmp/$backupName" 2>&1 | Out-String
Check 'pg_dump of real development completed without error' ($dumpOut -notmatch 'error|ERROR')

& docker cp "${Pg}:/tmp/$backupName" $backupPath 2>&1 | Out-Null
Check 'backup copied out of the container to the host' (Test-Path $backupPath)

$backupSize = (Get-Item $backupPath).Length
$backupSha  = (Get-FileHash -Algorithm SHA256 -Path $backupPath).Hash.ToLower()
Write-Host ("    path:   {0}" -f $backupPath)
Write-Host ("    size:   {0} bytes" -f $backupSize)
Write-Host ("    sha256: {0}" -f $backupSha)
Check 'backup is non-trivial in size' ($backupSize -gt 10000)

# ═════════════════════════════════════════════════════════════════════════════
# 3. Restore the backup - an unverified backup is not a backup
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- restore verification ---' -ForegroundColor Yellow

Invoke-Psql -Database 'postgres' -Statement "DROP DATABASE IF EXISTS $RehearsalDb WITH (FORCE);" | Out-Null
Invoke-Psql -Database 'postgres' -Statement "CREATE DATABASE $RehearsalDb OWNER $Owner;" | Out-Null

$restoreOut = & docker exec -e PGPASSWORD $Pg pg_restore -U $Owner -d $RehearsalDb --no-owner "/tmp/$backupName" 2>&1 | Out-String
Check 'pg_restore rebuilt the clone without error' ($restoreOut -notmatch '(?m)error:')

$cloneHead = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT max(version) FROM flyway_schema_history;").Trim()
Check "restored clone is at the same head as real development (V$cloneHead)" ($cloneHead -eq $realHead)

$cloneConnectors = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT count(*) FROM connectors WHERE source_system <> 'rehearsal_fixture';").Trim()
Check "restored clone holds the same connector count ($cloneConnectors vs $realConnectors)" ($cloneConnectors -eq $realConnectors)

# The real proof that the backup is usable: the clone's connector rows digest identically to the
# live ones. A restore that "succeeded" but lost data would pass the count check and fail this.
$realDigest  = (Invoke-Psql -Database $RealDb      -Statement $DigestQuery).Trim()
$cloneDigest = (Invoke-Psql -Database $RehearsalDb -Statement $DigestQuery).Trim()
Check 'restored clone digests identically to real development (backup is genuinely usable)' ($realDigest -eq $cloneDigest)

# ═════════════════════════════════════════════════════════════════════════════
# 4. Capture the pre-migration state of the clone
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- pre-migration capture (clone) ---' -ForegroundColor Yellow

$beforeDigest = $cloneDigest
$beforeGrants = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT coalesce(string_agg(grantee || ':' || privilege_type, ',' ORDER BY grantee, privilege_type), '')
  FROM information_schema.role_table_grants
 WHERE table_schema='public' AND table_name='connectors';
"@).Trim()
$beforeRls = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT relrowsecurity::text || '|' || relforcerowsecurity::text FROM pg_class WHERE relname='connectors';
"@).Trim()
$beforePolicy = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT policyname || '|' || qual || '|' || coalesce(with_check,'') FROM pg_policies WHERE tablename='connectors';
"@).Trim()
$beforeIndexes = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT string_agg(i.relname, ',' ORDER BY i.relname)
  FROM pg_index ix JOIN pg_class i ON i.oid=ix.indexrelid JOIN pg_class t ON t.oid=ix.indrelid
 WHERE t.relname='connectors';
"@).Trim()
# relfilenode changes if and only if the table is REWRITTEN. This is the direct observation behind
# the "no rewrite" claim, rather than an appeal to documented PostgreSQL behaviour.
$beforeRelfilenode = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT relfilenode::text FROM pg_class WHERE relname='connectors';").Trim()

# Whether the target migration's columns are genuinely pending on this clone. Determines which post-migration
# observations are applicable - see the rewrite section below.
# The first column the TARGET migration adds, parsed from the migration itself, so this probe
# follows the migration rather than needing to be edited alongside it.
$targetSql = Get-Content -Raw $TargetFile.FullName
$probeColumn = if ($targetSql -match '(?im)^\s*ADD COLUMN(?:\s+IF NOT EXISTS)?\s+(\w+)') { $Matches[1] } else { $null }

# A migration need not add a column to connectors at all. V035-V037 each did, so the probe column was
# once a safe assumption; V038 adds four TABLES and one constraint instead. Absence is therefore a
# legitimate shape, not a parsing failure - the column-specific observations below are simply not
# applicable, and every other check (row digests, grants, RLS, policy, indexes, relfilenode, flyway
# validate, real-development immutability) still runs unchanged.
if ($probeColumn) {
    $columnsWerePending = ((Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT count(*) FROM information_schema.columns
 WHERE table_name='connectors' AND column_name='$probeColumn';
"@).Trim() -eq '0')
    Write-Host ("    V$TargetVersion columns pending on the clone: {0} (probe column: $probeColumn)" -f $columnsWerePending)
} else {
    $columnsWerePending = $false
    Write-Host "    V$TargetVersion adds no column to connectors - column-specific probes are not applicable"
}

Write-Host ("    captured: {0} connector row digest(s), grants, RLS, policy, indexes, relfilenode" -f $cloneConnectors)

# ── Deterministic rehearsal fixture ──────────────────────────────────────────
#
# WHY THIS EXISTS. This harness used to assert that EVERY pre-existing connector row was still
# {}/NULL/0/NULL after the migration - i.e. that the live development connector was unadopted.
# That was never a property of the migration; it was an accident of the development database
# happening to be pre-cutover. D5-C legitimately moved the real connector to GENERIC_ACTIVE, and
# the assertion started failing for a reason that had nothing to do with the migration under test.
#
# A rehearsal harness must not depend on live data staying in one particular state. So the property
# is now tested against a row this harness OWNS: a synthetic LEGACY_MANAGED connector inserted into
# the CLONE only. Whatever the real connector's ownership state is, the migration must leave a
# legacy row's new columns at their defaults.
#
# The clone is a throwaway database ($RehearsalDb). Real development is never written to - the
# guard at the top of this script and the digest re-check at the end both cover that.
$FixtureConnectorId = 'f1x70000-0000-4000-8000-00000000f1x7'.Replace('x','a')
$fixtureOrg = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT id::text FROM organizations ORDER BY id LIMIT 1;").Trim()
if ([string]::IsNullOrWhiteSpace($fixtureOrg)) { throw "The clone has no organization row to attach the rehearsal fixture to." }

Invoke-Psql -Database $RehearsalDb -Statement @"
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref,
                        auth_method, transport_mode, polling_interval_sec, enabled,
                        event_type_definitions, ues_mapping, version)
VALUES ('$FixtureConnectorId', '$fixtureOrg', 'erp', 'rehearsal_fixture',
        'vault:secret/orqentra/rehearsal/organizations/$fixtureOrg/connectors/$FixtureConnectorId',
        'api_key', 'polling', 300, false, '[]'::jsonb, '{}'::jsonb, '0.0.0')
ON CONFLICT (id) DO NOTHING;
"@ | Out-Null

$fixturePresent = (Invoke-Psql -Database $RehearsalDb -Statement `
    "SELECT count(*) FROM connectors WHERE id='$FixtureConnectorId';").Trim()
Check 'deterministic LEGACY_MANAGED fixture seeded into the clone' ($fixturePresent -eq '1')

# ═════════════════════════════════════════════════════════════════════════════
# 5. Apply the pending migrations (up to the target version) to the clone
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host "--- applying pending migrations (target V$TargetVersion) to the clone ---" -ForegroundColor Yellow

$flywayArgs = @('run','--rm','-e','FLYWAY_PASSWORD','--network','host','-v',"${MigrationsDir}:/flyway/sql",
                'flyway/flyway:10',"-url=jdbc:postgresql://localhost:5433/$RehearsalDb",
                "-user=$Owner",'-connectRetries=10','migrate')
$applyStart = Get-Date
$flywayOut  = & docker @flywayArgs 2>&1 | Out-String
$applyMs    = [int]((Get-Date) - $applyStart).TotalMilliseconds

Check "pending migrations applied to the clone without error" ($flywayOut -notmatch '(?m)^ERROR')
# When the source had not reached the target, this FIRST migrate is the one and only execution of it.
if ([int]$realHead -lt [int]$TargetVersion) {
    Check "first flyway migrate executed V$TargetVersion" `
        ($flywayOut -match ('Migrating schema \S+ to version \W?0*{0}\b' -f [int]$TargetVersion))
}
# Semantic, not count-pinned. On a first rehearsal there is pending work; on a re-run after the
# real apply there is none, and "up to date" is the correct outcome rather than a failure. Either
# way the property is that the clone ENDS AT the target version.
Check 'flyway applied the pending migration, or found none pending' `
    ((Invoke-Psql -Database $RehearsalDb -Statement "SELECT max(version) FROM flyway_schema_history WHERE success;").Trim() -eq $TargetVersion)
Write-Host ("    wall-clock for the flyway migrate call: {0} ms (includes container start)" -f $applyMs)

$validateArgs = @('run','--rm','-e','FLYWAY_PASSWORD','--network','host','-v',"${MigrationsDir}:/flyway/sql",
                  'flyway/flyway:10',"-url=jdbc:postgresql://localhost:5433/$RehearsalDb",
                  "-user=$Owner",'-connectRetries=10','validate')
$validateOut = & docker @validateArgs 2>&1 | Out-String
Check 'all prior migration checksums still validate' ($validateOut -match 'Successfully validated' -and $validateOut -notmatch '(?m)^ERROR')

$cloneHeadAfter = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT max(version) FROM flyway_schema_history;").Trim()
Check "clone head is now $TargetVersion (found $cloneHeadAfter)" ($cloneHeadAfter -eq $TargetVersion)
Check 'the clone is at or ahead of real development' ([int]$cloneHeadAfter -ge [int]$realHead)

$targetCount = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT count(*) FROM flyway_schema_history WHERE version='$TargetVersion';").Trim()
Check "V$TargetVersion recorded exactly once (found $targetCount)" ($targetCount -eq '1')

# ═════════════════════════════════════════════════════════════════════════════
# 6. Prove nothing pre-existing changed
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host "--- post-migration comparison (the point of the whole rehearsal) ---" -ForegroundColor Yellow

$afterDigest = (Invoke-Psql -Database $RehearsalDb -Statement $DigestQuery).Trim()
Check 'EVERY original connector column is byte-identical (row digests match)' ($afterDigest -eq $beforeDigest)

# Called out individually as well as inside the row digest, because these are the specific things
# section 24 forbids the migration from touching.
foreach ($field in @('ues=','odoocfg=','cref=','enabled=','health=','version=','source=','type=')) {
    $b = ($beforeDigest -split "`n" | ForEach-Object { ($_ -split '\|' | Where-Object { $_ -like "$field*" }) }) -join ';'
    $a = ($afterDigest  -split "`n" | ForEach-Object { ($_ -split '\|' | Where-Object { $_ -like "$field*" }) }) -join ';'
    $label = $field.TrimEnd('=')
    Check "$label unchanged by the migration" ($a -eq $b -and $a -ne '')
}

# The migration must leave a LEGACY row's new columns at their defaults. Asserted against the
# fixture this harness owns, NOT against whatever the live connector happens to be - and reported
# as a boolean, because the previous version interpolated the raw configuration document into the
# failure label and printed the real connector's URL and username to the console.
$fixtureCols = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT configuration::text || '|' || coalesce(configuration_schema_version::text,'NULL')
    || '|' || configuration_revision::text || '|' || coalesce(verified_configuration_revision::text,'NULL')
  FROM connectors WHERE id='$FixtureConnectorId';
"@).Trim()
Check 'the legacy fixture still has default configuration columns after the migration' ($fixtureCols -eq '{}|NULL|0|NULL')


# V036 adds the secret-mutation marker. Checked only when the columns exist, so the harness still
# runs cleanly against a pre-V036 target.
$hasMarker = ((Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT count(*) FROM information_schema.columns
 WHERE table_name='connectors' AND column_name='pending_secret_mutation_id';
"@).Trim() -eq '1')
if ($hasMarker) {
    $markerCols = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT coalesce(string_agg(DISTINCT coalesce(pending_secret_mutation_id::text,'NULL')
    || '|' || coalesce(pending_secret_mutation_started_at::text,'NULL'), ' ; '), 'NO ROWS')
  FROM connectors;
"@).Trim()
    Check 'no connector row carries a pending secret mutation after the migration' ($markerCols -eq 'NULL|NULL')
}

$afterGrants = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT coalesce(string_agg(grantee || ':' || privilege_type, ',' ORDER BY grantee, privilege_type), '')
  FROM information_schema.role_table_grants
 WHERE table_schema='public' AND table_name='connectors';
"@).Trim()
Check 'grants on connectors unchanged - the migration needed no GRANT' ($afterGrants -eq $beforeGrants)

$afterColumnAcl = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT count(*) FROM pg_attribute
 WHERE attrelid='connectors'::regclass AND attnum>0 AND NOT attisdropped AND attacl IS NOT NULL;
"@).Trim()
Check "no column-level ACL appeared (found $afterColumnAcl)" ($afterColumnAcl -eq '0')

$afterRls = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT relrowsecurity::text || '|' || relforcerowsecurity::text FROM pg_class WHERE relname='connectors';
"@).Trim()
Check "RLS still enabled and forced ($afterRls)" ($afterRls -eq $beforeRls -and $afterRls -eq 'true|true')

$afterPolicy = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT policyname || '|' || qual || '|' || coalesce(with_check,'') FROM pg_policies WHERE tablename='connectors';
"@).Trim()
Check 'tenant_isolation policy byte-identical' ($afterPolicy -eq $beforePolicy)

$afterIndexes = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT string_agg(i.relname, ',' ORDER BY i.relname)
  FROM pg_index ix JOIN pg_class i ON i.oid=ix.indexrelid JOIN pg_class t ON t.oid=ix.indrelid
 WHERE t.relname='connectors';
"@).Trim()
# A migration MAY add an index to connectors - V038 adds connectors_organization_id_id_key, the
# tenant-safe composite foreign-key target. What must never happen is an index appearing that nobody
# reviewed, or an existing one disappearing. So the check is "every index that was there is still
# there, and anything new is declared by the migration itself" rather than "nothing changed".
$beforeSet = @($beforeIndexes -split ',' | Where-Object { $_ })
$afterSet  = @($afterIndexes  -split ',' | Where-Object { $_ })
$lost  = @($beforeSet | Where-Object { $_ -notin $afterSet })
$added = @($afterSet  | Where-Object { $_ -notin $beforeSet })
Check ("no pre-existing index on connectors was lost ({0})" -f $(if ($lost) { $lost -join ',' } else { 'none lost' })) `
    ($lost.Count -eq 0)
Check ("every index the migration added is named in its own SQL ({0})" -f $(if ($added) { $added -join ',' } else { 'none added' })) `
    (($added | Where-Object { $targetSql -notmatch [regex]::Escape($_) }).Count -eq 0)

# ═════════════════════════════════════════════════════════════════════════════
# 7. Operational observation: no table rewrite
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- rewrite / lock observation ---' -ForegroundColor Yellow

$afterRelfilenode = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT relfilenode::text FROM pg_class WHERE relname='connectors';").Trim()
Check "connectors was NOT rewritten (relfilenode $beforeRelfilenode -> $afterRelfilenode)" `
    ($afterRelfilenode -eq $beforeRelfilenode)

# PostgreSQL 11+ records a constant ADD COLUMN default in the catalog instead of rewriting the
# table. atthasmissing/attmissingval is the direct evidence.
#
# It only exists when the column was genuinely ADDED to an existing table. If the source database
# was already migrated, pg_restore recreates the column inside CREATE TABLE and atthasmissing is
# legitimately false - so the check is scoped to the run that actually adds the column, rather than
# asserting something that is not true of a re-run.
$missingVal = if ($probeColumn) {
    (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT atthasmissing::text || '|' || coalesce(attmissingval::text,'NULL')
  FROM pg_attribute WHERE attrelid='connectors'::regclass AND attname='$probeColumn';
"@).Trim()
} else { 'n/a' }
# A column added WITHOUT a default needs no missing value at all - that is even cheaper than a
# catalog default, and equally not a rewrite. The relfilenode check above is the real evidence;
# this only adds detail when a default was involved.
if (-not $probeColumn) {
    Write-Host '  [SKIP] missing-value evidence - this migration adds no column to connectors' -ForegroundColor DarkGray
} elseif ($columnsWerePending -and $targetSql -match '(?i)ADD COLUMN[^,;]*DEFAULT') {
    Check "$probeColumn's default is a catalog missing value, not a rewritten column ($missingVal)" `
        ($missingVal -like 'true|*')
} elseif ($columnsWerePending) {
    Write-Host ("  [INFO] $probeColumn was added with no default - no missing value is needed ($missingVal)") -ForegroundColor DarkGray
} else {
    Write-Host ("  [SKIP] missing-value evidence - the clone already had the columns before this run ({0})" -f $missingVal) -ForegroundColor DarkGray
}

# ═════════════════════════════════════════════════════════════════════════════
# 8. Operator grants, applied the way real development will receive them
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- operator grants ---' -ForegroundColor Yellow

# Grants never live in Flyway. The operator script is applied by hand to an already-migrated database,
# so the rehearsal applies it here - AFTER the connectors grant comparison above, which must reflect
# the migration alone.
$grantSql = Get-Content -Raw $GrantFile
$grantOut = ($grantSql | & docker exec -i -e PGPASSWORD $Pg psql -U $Owner -d $RehearsalDb -v ON_ERROR_STOP=1 2>&1 | Out-String)
$grantExit = $LASTEXITCODE
Check 'operator grant script applied to the migrated clone without error' ($grantExit -eq 0 -and $grantOut -notmatch 'ERROR')

# ═════════════════════════════════════════════════════════════════════════════
# 9. Versioned-migration semantics: a second Flyway migrate is a no-op
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- second flyway migrate (must execute nothing) ---' -ForegroundColor Yellow

# A versioned migration runs exactly once. What prevents a second execution is Flyway's schema history
# and checksum - NOT IF NOT EXISTS guards inside the SQL, which would silently accept a same-named
# object of a different shape. So the SQL is never replayed by hand as a correctness criterion. Flyway
# is run again against the migrated clone instead, and must find nothing pending, execute nothing, and
# leave every schema-history row exactly as the first run wrote it.
$historyQuery = @"
SELECT installed_rank::text || '|' || coalesce(version,'') || '|' || coalesce(checksum::text,'')
    || '|' || installed_on::text || '|' || success::text
  FROM flyway_schema_history ORDER BY installed_rank;
"@
$historyBefore = (Invoke-Psql -Database $RehearsalDb -Statement $historyQuery).Trim()

$secondOut = & docker @flywayArgs 2>&1 | Out-String
Check 'second flyway migrate completed without error' ($secondOut -notmatch '(?m)^ERROR')
Check 'second flyway migrate reports no pending migration' ($secondOut -match 'is up to date\. No migration necessary')
Check "second flyway migrate executed nothing - V$TargetVersion was not run again" ($secondOut -notmatch 'Migrating schema')

$historyAfter = (Invoke-Psql -Database $RehearsalDb -Statement $historyQuery).Trim()
Check 'schema history byte-identical after the second migrate (no row added or rewritten)' `
    ($historyAfter -ne '' -and $historyAfter -eq $historyBefore)

$targetCountAfter = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT count(*) FROM flyway_schema_history WHERE version='$TargetVersion';").Trim()
Check "V$TargetVersion still recorded exactly once (found $targetCountAfter)" ($targetCountAfter -eq '1')

$validateAgainOut = & docker @validateArgs 2>&1 | Out-String
Check "flyway validate passes against the unchanged V$TargetVersion checksum" `
    ($validateAgainOut -match 'Successfully validated' -and $validateAgainOut -notmatch '(?m)^ERROR')

$afterSecond = (Invoke-Psql -Database $RehearsalDb -Statement $DigestQuery).Trim()
Check 'the second migrate changed no pre-existing data' ($afterSecond -eq $beforeDigest)

# ═════════════════════════════════════════════════════════════════════════════
# 10. Real development is untouched
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- real development is untouched by this rehearsal ---' -ForegroundColor Yellow

# The point is that the REHEARSAL changed nothing - compared against what was captured at
# pre-flight, not against a literal version.
$realHeadNow = (Invoke-Psql -Database $RealDb -Statement "SELECT max(version) FROM flyway_schema_history;").Trim()
Check "real development head unchanged by the rehearsal (V$realHead -> V$realHeadNow)" ($realHeadNow -eq $realHead)

$realDigestNow = (Invoke-Psql -Database $RealDb -Statement $DigestQuery).Trim()
Check 'real development connector rows unchanged by the rehearsal' ($realDigestNow -eq $realDigest)

# Informational: 0 before the real apply, 1 after it. Either is correct depending on when this
# harness runs; what matters is the digest comparison above.
if ($probeColumn) {
    $realHasNewCols = (Invoke-Psql -Database $RealDb -Statement @"
SELECT count(*) FROM information_schema.columns
 WHERE table_name='connectors' AND column_name='$probeColumn';
"@).Trim()
    Write-Host ("    real development already has V$TargetVersion's columns: {0}" -f $(if ($realHasNewCols -eq '1') { 'yes (already applied)' } else { 'not yet' }))
} else {
    $realApplied = (Invoke-Psql -Database $RealDb -Statement "SELECT count(*) FROM flyway_schema_history WHERE version='$TargetVersion' AND success;").Trim()
    Write-Host ("    real development has V$TargetVersion applied: {0}" -f $(if ($realApplied -eq '1') { 'yes' } else { 'not yet' }))
}

# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- retained artifacts ---' -ForegroundColor Yellow
Write-Host ("    pre-migration backup : {0}" -f $backupPath)
Write-Host ("    size                 : {0} bytes" -f $backupSize)
Write-Host ("    sha256               : {0}" -f $backupSha)
Write-Host ("    V$TargetVersion sha256        : {0}" -f $targetSha)
Write-Host "    RETAIN the backup - it is the pre-V$TargetVersion recovery artifact."

Write-Host ''
if ($script:failures -eq 0) {
    # Whether this run APPLIED the target is decided by the source's own migration head, not by whether
    # a probe column happened to be missing. The column signal only exists for migrations that add a
    # column to connectors; for any other shape (V038 adds tables and an index) it is always false, and
    # keying the verdict on it announced "already applied" for a migration real development had never
    # seen. The head is the fact the verdict is actually about.
    $targetWasPending = ([int]$realHead -lt [int]$TargetVersion)
    if ($targetWasPending) {
        Write-Host "REHEARSAL PASSED - V$TargetVersion is cleared for real development" -ForegroundColor Green
    } else {
        Write-Host "REHEARSAL PASSED - V$TargetVersion was already applied to the source; this run re-verified it" -ForegroundColor Green
    }
    exit 0
} else {
    Write-Host ("{0} CHECK(S) FAILED - DO NOT APPLY V$TargetVersion TO REAL DEVELOPMENT" -f $script:failures) -ForegroundColor Red
    exit 1
}
