<#
.SYNOPSIS
    V034 -> V035 upgrade rehearsal: back up real development, prove the backup restores, apply ONLY
    V035 to the restored clone, and prove nothing that already existed changed.

.DESCRIPTION
    THIS SCRIPT NEVER MODIFIES REAL DEVELOPMENT. It reads it (pg_dump) and writes only to a
    disposable rehearsal database. Applying V035 to the real database is a separate, later,
    explicitly gated step.

    WHY REHEARSE AT ALL WHEN THE MIGRATION IS ADDITIVE

    "Additive" is a claim about the SQL, not about the outcome. The rehearsal turns it into an
    observation: every pre-existing column of every connector row is digested before and after, and
    the two must match exactly. That covers the failure this phase most needs to exclude - a
    migration that quietly touches _odoo_config or credential_ref and leaves the live Odoo connector
    subtly broken.

    DIGESTS, NOT VALUES. credential_ref and _odoo_config are compared by md5 and by key STRUCTURE.
    No secret, credential, reference or configuration value is ever printed.

.PARAMETER BackupDir
    Where the retained pre-V035 backup is written. Defaults to %USERPROFILE%\orqentra-backups.
#>
[CmdletBinding()]
param(
    [string]$BackupDir = (Join-Path $env:USERPROFILE 'orqentra-backups')
)

$ErrorActionPreference = 'Continue'

$Pg           = 'orqentra-postgres'
$Owner        = 'orqentra_dev'
$OwnerPw       = '12345'      # local disposable container credential, same as every other harness
$RealDb       = 'orqentra'
$RehearsalDb  = 'orqentra_rehearsal_v035'
$RepoRoot     = Split-Path -Parent $PSScriptRoot
$MigrationsDir = Join-Path $RepoRoot 'migrations\postgresql'
$V035File     = Join-Path $MigrationsDir 'V035__connector_configuration_persistence.sql'

if ($RehearsalDb -eq $RealDb) { throw "Refusing to run: rehearsal database equals the real database." }

$script:failures = 0
function Check {
    param([string]$Name, [bool]$Ok)
    if ($Ok) { Write-Host ("  [PASS] {0}" -f $Name) -ForegroundColor Green }
    else     { Write-Host ("  [FAIL] {0}" -f $Name) -ForegroundColor Red; $script:failures++ }
}

function Invoke-Psql {
    param([string]$Database, [string]$Statement)
    $a = @('exec','-e',"PGPASSWORD=$OwnerPw",$Pg,'psql','-U',$Owner,'-d',$Database,'-v','ON_ERROR_STOP=0','-At','-c',$Statement)
    return (& docker @a 2>&1 | Out-String)
}

<#
    The complete pre-V035 state of every connector row, as one digest per row plus a set of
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
  FROM connectors ORDER BY id;
"@

Write-Host ''
Write-Host '=== V034 -> V035 upgrade rehearsal ===' -ForegroundColor Cyan
Write-Host ("    real development '{0}' is READ ONLY here; V035 is applied to '{1}'" -f $RealDb, $RehearsalDb)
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

$v035Sha = (Get-FileHash -Algorithm SHA256 -Path $V035File).Hash.ToLower()
Write-Host ("    V035 SHA-256: {0}" -f $v035Sha)

# ═════════════════════════════════════════════════════════════════════════════
# 2. Backup - retained as the pre-V035 recovery artifact
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- backup ---' -ForegroundColor Yellow

if (-not (Test-Path $BackupDir)) { New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null }
$stamp      = Get-Date -Format 'yyyyMMdd-HHmmss'
$backupName = "orqentra-preV$realHead-$stamp.dump"
$backupPath = Join-Path $BackupDir $backupName

# Custom format: compressed, and pg_restore can rebuild into a differently-named database.
$dumpOut = & docker exec -e "PGPASSWORD=$OwnerPw" $Pg pg_dump -U $Owner -d $RealDb -Fc -f "/tmp/$backupName" 2>&1 | Out-String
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

$restoreOut = & docker exec -e "PGPASSWORD=$OwnerPw" $Pg pg_restore -U $Owner -d $RehearsalDb --no-owner "/tmp/$backupName" 2>&1 | Out-String
Check 'pg_restore rebuilt the clone without error' ($restoreOut -notmatch '(?m)error:')

$cloneHead = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT max(version) FROM flyway_schema_history;").Trim()
Check "restored clone is at the same head as real development (V$cloneHead)" ($cloneHead -eq $realHead)

$cloneConnectors = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT count(*) FROM connectors;").Trim()
Check "restored clone holds the same connector count ($cloneConnectors vs $realConnectors)" ($cloneConnectors -eq $realConnectors)

# The real proof that the backup is usable: the clone's connector rows digest identically to the
# live ones. A restore that "succeeded" but lost data would pass the count check and fail this.
$realDigest  = (Invoke-Psql -Database $RealDb      -Statement $DigestQuery).Trim()
$cloneDigest = (Invoke-Psql -Database $RehearsalDb -Statement $DigestQuery).Trim()
Check 'restored clone digests identically to real development (backup is genuinely usable)' ($realDigest -eq $cloneDigest)

# ═════════════════════════════════════════════════════════════════════════════
# 4. Capture the pre-V035 state of the clone
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- pre-V035 capture (clone) ---' -ForegroundColor Yellow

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

# Whether V035's columns are genuinely pending on this clone. Determines which post-migration
# observations are applicable - see the rewrite section below.
$columnsWerePending = ((Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT count(*) FROM information_schema.columns
 WHERE table_name='connectors' AND column_name='configuration_revision';
"@).Trim() -eq '0')
Write-Host ("    V035 columns pending on the clone: {0}" -f $columnsWerePending)

Write-Host ("    captured: {0} connector row digest(s), grants, RLS, policy, indexes, relfilenode" -f $cloneConnectors)

# ═════════════════════════════════════════════════════════════════════════════
# 5. Apply ONLY V035 to the clone
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- applying V035 to the clone ---' -ForegroundColor Yellow

$flywayArgs = @('run','--rm','--network','host','-v',"${MigrationsDir}:/flyway/sql",
                'flyway/flyway:10',"-url=jdbc:postgresql://localhost:5433/$RehearsalDb",
                "-user=$Owner","-password=$OwnerPw",'-connectRetries=10','migrate')
$applyStart = Get-Date
$flywayOut  = & docker @flywayArgs 2>&1 | Out-String
$applyMs    = [int]((Get-Date) - $applyStart).TotalMilliseconds

Check 'V035 applied to the V034 clone without error' ($flywayOut -notmatch '(?m)^ERROR')
# On a first rehearsal exactly one migration is pending. On a re-run after the real apply there is
# nothing pending, and "up to date" is the correct outcome rather than a failure.
Check 'flyway applied the pending migration, or found none pending' `
    ($flywayOut -match 'Successfully applied 1 migration' -or $flywayOut -match 'already up to date|No migration necessary')
Write-Host ("    wall-clock for the flyway migrate call: {0} ms (includes container start)" -f $applyMs)

$validateArgs = @('run','--rm','--network','host','-v',"${MigrationsDir}:/flyway/sql",
                  'flyway/flyway:10',"-url=jdbc:postgresql://localhost:5433/$RehearsalDb",
                  "-user=$Owner","-password=$OwnerPw",'-connectRetries=10','validate')
$validateOut = & docker @validateArgs 2>&1 | Out-String
Check 'V001-V034 checksums still validate after V035' ($validateOut -match 'Successfully validated' -and $validateOut -notmatch '(?m)^ERROR')

$cloneHeadAfter = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT max(version) FROM flyway_schema_history;").Trim()
Check "clone head is now 035 (found $cloneHeadAfter)" ($cloneHeadAfter -eq '035')
Check 'the clone is at or ahead of real development' ([int]$cloneHeadAfter -ge [int]$realHead)

$v035Count = (Invoke-Psql -Database $RehearsalDb -Statement "SELECT count(*) FROM flyway_schema_history WHERE version='035';").Trim()
Check "V035 recorded exactly once (found $v035Count)" ($v035Count -eq '1')

# ═════════════════════════════════════════════════════════════════════════════
# 6. Prove nothing pre-existing changed
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- post-V035 comparison (the point of the whole rehearsal) ---' -ForegroundColor Yellow

$afterDigest = (Invoke-Psql -Database $RehearsalDb -Statement $DigestQuery).Trim()
Check 'EVERY original connector column is byte-identical (row digests match)' ($afterDigest -eq $beforeDigest)

# Called out individually as well as inside the row digest, because these are the specific things
# section 24 forbids the migration from touching.
foreach ($field in @('ues=','odoocfg=','cref=','enabled=','health=','version=','source=','type=')) {
    $b = ($beforeDigest -split "`n" | ForEach-Object { ($_ -split '\|' | Where-Object { $_ -like "$field*" }) }) -join ';'
    $a = ($afterDigest  -split "`n" | ForEach-Object { ($_ -split '\|' | Where-Object { $_ -like "$field*" }) }) -join ';'
    $label = $field.TrimEnd('=')
    Check "$label unchanged by V035" ($a -eq $b -and $a -ne '')
}

$newCols = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT coalesce(string_agg(DISTINCT configuration::text || '|' || coalesce(configuration_schema_version::text,'NULL')
    || '|' || configuration_revision::text || '|' || coalesce(verified_configuration_revision::text,'NULL'), ' ; '), 'NO ROWS')
  FROM connectors;
"@).Trim()
Check "every pre-existing row is {}/NULL/0/NULL (found $newCols)" ($newCols -eq '{}|NULL|0|NULL')

$afterGrants = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT coalesce(string_agg(grantee || ':' || privilege_type, ',' ORDER BY grantee, privilege_type), '')
  FROM information_schema.role_table_grants
 WHERE table_schema='public' AND table_name='connectors';
"@).Trim()
Check 'grants on connectors unchanged - V035 needed no GRANT' ($afterGrants -eq $beforeGrants)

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
Check 'index set unchanged - V035 added none' ($afterIndexes -eq $beforeIndexes)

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
$missingVal = (Invoke-Psql -Database $RehearsalDb -Statement @"
SELECT atthasmissing::text || '|' || coalesce(attmissingval::text,'NULL')
  FROM pg_attribute WHERE attrelid='connectors'::regclass AND attname='configuration';
"@).Trim()
if ($columnsWerePending) {
    Check "configuration's default is a catalog missing value, not a rewritten column ($missingVal)" `
        ($missingVal -like 'true|*')
} else {
    Write-Host ("  [SKIP] missing-value evidence - the clone already had the columns before this run ({0})" -f $missingVal) -ForegroundColor DarkGray
}

# ═════════════════════════════════════════════════════════════════════════════
# 8. Re-entrancy: the migration is safe to re-run during a rehearsal
# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- re-entrancy ---' -ForegroundColor Yellow

# V035 uses ADD COLUMN IF NOT EXISTS / DROP CONSTRAINT IF EXISTS (the V034 convention). Flyway will
# not re-run it, but an operator re-running the SQL by hand during a rehearsal must not be punished.
$v035Sql = Get-Content -Raw $V035File
$replayOut = ($v035Sql | & docker exec -i -e "PGPASSWORD=$OwnerPw" $Pg psql -U $Owner -d $RehearsalDb -v ON_ERROR_STOP=1 2>&1 | Out-String)
Check 'V035 SQL is re-entrant (hand re-run is a clean no-op)' ($replayOut -notmatch '(?m)^ERROR')

$afterReplay = (Invoke-Psql -Database $RehearsalDb -Statement $DigestQuery).Trim()
Check 'a re-run still changes no pre-existing data' ($afterReplay -eq $beforeDigest)

# ═════════════════════════════════════════════════════════════════════════════
# 9. Real development is untouched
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
$realHasNewCols = (Invoke-Psql -Database $RealDb -Statement @"
SELECT count(*) FROM information_schema.columns
 WHERE table_name='connectors' AND column_name='configuration_revision';
"@).Trim()
Write-Host ("    real development has the new columns: {0}" -f $(if ($realHasNewCols -eq '1') { 'yes (V035 already applied)' } else { 'not yet' }))

# ═════════════════════════════════════════════════════════════════════════════
Write-Host ''
Write-Host '--- retained artifacts ---' -ForegroundColor Yellow
Write-Host ("    pre-V035 backup : {0}" -f $backupPath)
Write-Host ("    size            : {0} bytes" -f $backupSize)
Write-Host ("    sha256          : {0}" -f $backupSha)
Write-Host ("    V035 sha256     : {0}" -f $v035Sha)
Write-Host '    RETAIN the backup - it is the pre-V035 recovery artifact.'

Write-Host ''
if ($script:failures -eq 0) {
    if ($columnsWerePending) {
        Write-Host 'REHEARSAL PASSED - V035 is cleared for real development' -ForegroundColor Green
    } else {
        Write-Host 'REHEARSAL PASSED - V035 was already applied to the source; this run re-verified it' -ForegroundColor Green
    }
    exit 0
} else {
    Write-Host ("{0} CHECK(S) FAILED - DO NOT APPLY V035 TO REAL DEVELOPMENT" -f $script:failures) -ForegroundColor Red
    exit 1
}
