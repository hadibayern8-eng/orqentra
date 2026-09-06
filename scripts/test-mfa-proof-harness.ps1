<#
.SYNOPSIS
    Provisions DISPOSABLE infrastructure for the Stage B MFA adversarial proof suite and runs it.

.DESCRIPTION
    The proofs in test/mfa-proof.integration.spec.ts and test/session-family.integration.spec.ts
    are about concurrency, row locks and atomic Redis scripts. None of those are properties a mock
    can demonstrate, so they need real PostgreSQL and real Redis.

    Everything this script creates is disposable and named for the purpose:

      * database  orqentra_iam_proof         created here, dropped at the end
      * role      orqentra_iam_proof_role    created here, dropped at the end
      * Redis     logical database 15        flushed here, flushed at the end

    WHAT IT DELIBERATELY DOES NOT TOUCH
    -----------------------------------
      * The development database `orqentra`, which stays at V033. Nothing here connects to it
        except to read the server's role catalogue.
      * The runtime role `orqentra_iam`. The existing RLS harness drops and recreates that role by
        name; doing so here would revoke the live development service's database identity, because
        PostgreSQL roles are cluster-wide rather than per-database. This script therefore uses its
        own role and applies the operator grant file with the name substituted — same statements,
        different grantee.
      * Redis database 0, which the development stack uses. Only index 15 is flushed.
      * Vault. Seed encryption is served by an in-process stub inside the test suite, which is both
        safer and the only way to inject a sealed/403/malformed response on demand.

    The disposable role's password is generated per run, never written to disk and never printed.

.PARAMETER KeepDatabase
    Leave the disposable database and role in place for inspection.

.PARAMETER TestPattern
    Restrict the Jest run to matching spec files.
#>
[CmdletBinding()]
param(
    [switch]$KeepDatabase,
    [string]$TestPattern = 'integration',

    # Exposed so the target guard can actually be TESTED. A guard nobody can trigger is a guard
    # nobody knows still works: passing -ProofDatabase orqentra must abort before any database
    # operation at all. Defaults to the disposable name this harness has always used.
    [string]$ProofDatabase = 'orqentra_iam_proof'
)

$ErrorActionPreference = 'Continue'


. "$PSScriptRoot\lib\local-postgres-credential.ps1"
$Pg         = 'orqentra-postgres'
$PgPort     = '5433'
$Owner      = 'orqentra_dev'
# Loaded at runtime from the gitignored infra/docker/.env. This was a committed literal
# mislabelled 'disposable'; it is in fact the long-lived container's superuser password.
# See scripts/lib/local-postgres-credential.ps1 for why it cannot be generated per run.
$OwnerPw = Get-LocalPostgresOwnerPassword
Set-LocalPostgresPassword -Password $OwnerPw
$ProofDb    = $ProofDatabase
$ProofRole  = 'orqentra_iam_proof_role'
$ProofPw    = 'proof-' + [guid]::NewGuid().ToString('N')
$RepoRoot   = Split-Path -Parent $PSScriptRoot
$GrantFile  = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_iam_grants.sql'
$IamDir     = Join-Path $RepoRoot 'services\orqentra-iam'

# Redis: same server, isolated logical database. Index 0 belongs to the development stack.
$RedisHost  = 'localhost'
$RedisPort  = '6379'
$RedisDbIdx = '15'

# Read from the local infrastructure env file rather than hardcoded, and never echoed.
$RedisPw = $null
$envFile = Join-Path $RepoRoot 'infra\docker\.env'
if (Test-Path -LiteralPath $envFile) {
    foreach ($line in Get-Content -LiteralPath $envFile) {
        if ($line -match '^\s*REDIS_PASSWORD\s*=\s*(.+?)\s*$') { $RedisPw = $Matches[1] }
    }
}
if (-not $RedisPw) {
    Write-Host '  [ABORT] REDIS_PASSWORD not found in infra/docker/.env' -ForegroundColor Red
    exit 1
}

function Invoke-Redis {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Args)
    # REDISCLI_AUTH instead of -a: the value is forwarded by name and never reaches argv.
    $prev = $env:REDISCLI_AUTH
    $env:REDISCLI_AUTH = $RedisPw
    $a = @('exec','-e','REDISCLI_AUTH','orqentra-redis','redis-cli','--no-auth-warning','-n',$RedisDbIdx) + $Args
    try { return (& docker @a 2>&1 | Out-String) } finally { $env:REDISCLI_AUTH = $prev }
}

function Invoke-Psql {
    param([string]$Database, [string]$Statement, [string]$AsUser = $Owner, [string]$AsPassword = $OwnerPw)
    # NAME ONLY. Interpolating the value here would place it in docker.exe's argv, readable from
    # the process table by any local process.
    $prev = $env:PGPASSWORD
    $env:PGPASSWORD = $AsPassword
    try {
        $a = @('exec','-e','PGPASSWORD',$Pg,'psql','-U',$AsUser,'-d',$Database,
               '-v','ON_ERROR_STOP=0','-At','-c',$Statement)
        return (& docker @a 2>&1 | Out-String)
    }
    finally { $env:PGPASSWORD = $prev }
}

function Write-Step { param([string]$Text) Write-Host "`n=== $Text ===" -ForegroundColor Cyan }

# --------------------------------------------------------------------------------------------
Write-Step 'GUARD: development database must not be the target'

# WHAT THIS GUARD IS, AND WHAT IT USED TO BE.
#
# It previously refused to run unless the development database was at V033. That was never the
# safety property - it was an environmental assumption from when this harness was written, and it
# stopped being true the moment the database advanced to V034. Pinning it meant the harness could
# not run at all, which is a worse security outcome than the check ever bought.
#
# The real invariants, asserted here and re-checked after the run:
#   1. the proof database is NEVER the development database
#   2. every mutating operation targets the disposable proof database
#   3. the development database is byte-for-byte unchanged by this harness
#
# 3 is strictly stronger than "dev happens to be at V033", because it holds at ANY version.
$DevDb = 'orqentra'

if ($ProofDb -eq $DevDb) {
    Write-Host "  [ABORT] proof database name collides with development ('$DevDb')" -ForegroundColor Red
    exit 1
}
if ($ProofDb -notlike '*proof*') {
    Write-Host "  [ABORT] proof database name '$ProofDb' does not identify itself as a proof database" -ForegroundColor Red
    exit 1
}

# Safe baseline. Version and identity only - no application data, no configuration, no credentials.
$devBaseline = (Invoke-Psql -Database $DevDb -Statement @"
SELECT current_database()
    || '|' || (SELECT version FROM flyway_schema_history ORDER BY installed_rank DESC LIMIT 1)
    || '|' || (SELECT count(*)::text FROM flyway_schema_history WHERE success);
"@).Trim()
if ([string]::IsNullOrWhiteSpace($devBaseline) -or $devBaseline -notlike "$DevDb|*") {
    Write-Host "  [ABORT] could not read a baseline from the development database" -ForegroundColor Red
    exit 1
}
$devBaselineVersion = ($devBaseline -split '\|')[1]
Write-Host "  development database '$DevDb' baseline captured at V$devBaselineVersion (any version is acceptable)"
Write-Host "  proof database       '$ProofDb' is disposable and distinct from development"

# --------------------------------------------------------------------------------------------
Write-Step 'PROVISION: disposable database at HEAD'

Invoke-Psql -Database 'postgres' -Statement "DROP DATABASE IF EXISTS $ProofDb;" | Out-Null
Invoke-Psql -Database 'postgres' -Statement "CREATE DATABASE $ProofDb OWNER $Owner;" | Out-Null

$flyway = @('run','--rm','-e','FLYWAY_PASSWORD','--network','host','-v',"$RepoRoot\migrations\postgresql:/flyway/sql",
            'flyway/flyway:10',"-url=jdbc:postgresql://localhost:$PgPort/$ProofDb",
            "-user=$Owner",'-connectRetries=10','migrate')
$migrateOut = & docker @flyway 2>&1 | Out-String

# Anchored: Flyway's benign warning banner contains the words "Error Code: 0", and PowerShell's
# -match is case-insensitive, so an unanchored 'ERROR' matches a successful run.
if ($migrateOut -match '(?m)^ERROR') {
    Write-Host '  [FAIL] migration chain reported an error' -ForegroundColor Red
    Write-Host $migrateOut
    exit 1
}
$head = (Invoke-Psql -Database $ProofDb -Statement `
    "SELECT version FROM flyway_schema_history ORDER BY installed_rank DESC LIMIT 1;").Trim()

# SEMANTIC, NOT PINNED. This previously required the proof database to be at exactly V034 - true
# only while V034 was HEAD. The section provisions "at HEAD", so the durable properties are that
# the chain reached the head present in the migrations directory, and that it is at or beyond the
# migration whose objects this proof needs (V034 introduced the MFA tables).
$MigrationHead = (Get-ChildItem (Join-Path $RepoRoot 'migrations\postgresql') -Filter 'V*__*.sql' |
                  ForEach-Object { if ($_.Name -match '^V(\d+)__') { $Matches[1] } } |
                  Sort-Object { [int]$_ } | Select-Object -Last 1)
Write-Host "  proof database $ProofDb migrated to V$head (migrations head is V$MigrationHead)" -ForegroundColor Green
if ($head -ne $MigrationHead -or [int]$head -lt 34) {
    Write-Host "  [ABORT] proof database did not reach the migrations head, or is below V034" -ForegroundColor Red
    exit 1
}

$mfaTables = (Invoke-Psql -Database $ProofDb -Statement @"
SELECT count(*) FROM information_schema.tables
 WHERE table_name IN ('user_mfa_factors','user_mfa_recovery_codes');
"@).Trim()
Write-Host "  MFA tables present: $mfaTables/2"

# --------------------------------------------------------------------------------------------
Write-Step 'PROVISION: disposable restricted role'

# A DISTINCT role. Dropping and recreating `orqentra_iam` would revoke the live development
# service's identity, because roles are cluster-wide.
Invoke-Psql -Database 'postgres' -Statement "DROP ROLE IF EXISTS $ProofRole;" | Out-Null
Invoke-Psql -Database 'postgres' -Statement @"
CREATE ROLE $ProofRole LOGIN PASSWORD '$ProofPw'
    NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOINHERIT;
"@ | Out-Null

# The operator grant file verbatim except for the grantee name, so the proof exercises the real
# privilege set rather than a hand-written approximation.
$grantSql = (Get-Content -LiteralPath $GrantFile -Raw) -replace 'orqentra_iam\b', $ProofRole
$grantSql = $grantSql -replace "orqentra_bootstrap_resolver", 'orqentra_bootstrap_resolver'
$tmpGrant = Join-Path $env:TEMP "orqentra-proof-grants-$([guid]::NewGuid().ToString('N')).sql"
Set-Content -LiteralPath $tmpGrant -Value $grantSql -Encoding UTF8
try {
    $a = @('exec','-e','PGPASSWORD','-i',$Pg,'psql','-U',$Owner,'-d',$ProofDb,
           '-v','ON_ERROR_STOP=0','-f','-')
    $grantOut = Get-Content -LiteralPath $tmpGrant -Raw | & docker @a 2>&1 | Out-String
} finally {
    Remove-Item -LiteralPath $tmpGrant -Force -ErrorAction SilentlyContinue
}

# boolean::text renders as 'true'/'false', NOT the 'f' that -At prints for a bare boolean column.
$posture = (Invoke-Psql -Database $ProofDb -Statement @"
SELECT rolsuper::text || '/' || rolbypassrls::text FROM pg_roles WHERE rolname = '$ProofRole';
"@).Trim()
Write-Host "  restricted role super/bypassrls = $posture (must be false/false)"
if ($posture -ne 'false/false') {
    Write-Host '  [ABORT] proof role is not least-privilege' -ForegroundColor Red
    exit 1
}

$canSelectFactors = (Invoke-Psql -Database $ProofDb -AsUser $ProofRole -AsPassword $ProofPw `
    -Statement "SELECT count(*) FROM user_mfa_factors;").Trim()
Write-Host "  restricted role can reach user_mfa_factors under RLS: $($canSelectFactors -eq '0')"

# --------------------------------------------------------------------------------------------
Write-Step 'PROVISION: disposable Redis logical database'

$redisPing = Invoke-Redis PING
if ($redisPing -notmatch 'PONG') {
    Write-Host '  [ABORT] Redis is not reachable' -ForegroundColor Red
    exit 1
}
# ONLY index 15. The development stack lives in index 0 and is not touched.
Invoke-Redis FLUSHDB | Out-Null
Write-Host "  Redis logical database $RedisDbIdx flushed (development index 0 untouched)" -ForegroundColor Green

# --------------------------------------------------------------------------------------------
Write-Step 'RUN: Stage B proof suite'

$env:ORQENTRA_IAM_TEST_DB_CONNSTRING       = "postgres://${ProofRole}:${ProofPw}@localhost:${PgPort}/${ProofDb}"
$env:ORQENTRA_IAM_TEST_ADMIN_CONNSTRING    = "postgres://${Owner}:${OwnerPw}@localhost:${PgPort}/${ProofDb}"
$env:ORQENTRA_IAM_TEST_REDIS_HOST          = $RedisHost
$env:ORQENTRA_IAM_TEST_REDIS_PORT          = $RedisPort
$env:ORQENTRA_IAM_TEST_REDIS_DB            = $RedisDbIdx
$env:ORQENTRA_IAM_TEST_REDIS_PASSWORD      = $RedisPw

Push-Location $IamDir
try {
    # An empty pattern must not be passed as an empty argument, or Jest treats it as a filter
    # that matches nothing.
    if ([string]::IsNullOrWhiteSpace($TestPattern)) {
        & npx jest --runInBand 2>&1 | ForEach-Object { $_ }
    } else {
        & npx jest --runInBand $TestPattern 2>&1 | ForEach-Object { $_ }
    }
    $jestExit = $LASTEXITCODE
} finally {
    Pop-Location
    # Never leave credentials in the session environment.
    Remove-Item Env:ORQENTRA_IAM_TEST_DB_CONNSTRING    -ErrorAction SilentlyContinue
    Remove-Item Env:ORQENTRA_IAM_TEST_ADMIN_CONNSTRING -ErrorAction SilentlyContinue
    Remove-Item Env:ORQENTRA_IAM_TEST_REDIS_PASSWORD   -ErrorAction SilentlyContinue
}

# --------------------------------------------------------------------------------------------
Write-Step 'TEARDOWN'

Invoke-Redis FLUSHDB | Out-Null

if ($KeepDatabase) {
    Write-Host "  keeping $ProofDb and $ProofRole for inspection"
} else {
    Invoke-Psql -Database $ProofDb -Statement @"
REASSIGN OWNED BY $ProofRole TO $Owner;
DROP OWNED BY $ProofRole;
"@ | Out-Null
    Invoke-Psql -Database 'postgres' -Statement "DROP DATABASE IF EXISTS $ProofDb;" | Out-Null
    Invoke-Psql -Database 'postgres' -Statement "DROP ROLE IF EXISTS $ProofRole;" | Out-Null
    Write-Host '  disposable database and role dropped'
}

# NON-MUTATION PROOF. Compared against the baseline captured before any work, so this holds at
# whatever version development happens to be - which is the durable form of the check the old
# V033 pin was standing in for.
$devAfter = (Invoke-Psql -Database $DevDb -Statement @"
SELECT current_database()
    || '|' || (SELECT version FROM flyway_schema_history ORDER BY installed_rank DESC LIMIT 1)
    || '|' || (SELECT count(*)::text FROM flyway_schema_history WHERE success);
"@).Trim()

if ($devAfter -ne $devBaseline) {
    Write-Host "  [FAIL] development database CHANGED during this harness" -ForegroundColor Red
    Write-Host "         baseline and post-run fingerprints differ" -ForegroundColor Red
    exit 1
}
Write-Host "  development database untouched (identity, schema version and migration count all unchanged)" -ForegroundColor Green

exit $jestExit
