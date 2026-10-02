<#
.SYNOPSIS
    End-to-end proof of E3 / H1c-F5 — generation-bound event-type enforcement MOUNTED in orqentra-validate — against a THROWAWAY
    PostgreSQL, a DISPOSABLE Kafka and a DISPOSABLE Redis.

.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. No real-development credential is read, no real-development container is
    addressed, and nothing is provisioned there. Every container this run creates carries its own label and network,
    binds only to 127.0.0.1 on ports no real service or other harness uses, and is destroyed afterwards.

    WHAT RUNS, AND WHAT IS REAL:
      * postgres:16-alpine with a per-run random owner password; the committed F2a fence-owner bootstrap, then
        Flyway V001 -> V042 (frozen bytes);
      * `CREATE ROLE orqentra_validate ...` - the out-of-band operator step (E5 owns it for real) - with a per-run
        random password piped on STDIN, then the committed F5 grant script, byte-for-byte UNMODIFIED;
      * a two-tenant fixture seeded as the owner (every declaration VALID for its adapter: this file is a gated
        connector fixture; the spec makes two of them unusable at test time), with canaries planted in
        credential_ref and configuration;
      * confluentinc/cp-kafka (KRaft, per-run cluster id, topic auto-creation OFF) and redis:7-alpine;
      * services/orqentra-validate/src/validation/event-type-enforcement.integration.spec.ts: the PRODUCTION
        prepareValidateRuntime + AppModule.forRoot composition, consuming real records as a direct password login
        of orqentra_validate. The disposable owner is used by the spec only to inject faults.

    Passwords are generated per run, never printed, never placed on a command line, and cleared at the end.

.PARAMETER Probe
    Non-vacuity probe, injected into the DISPOSABLE cluster after the grant:
      permissive-policy  the owner adds a second, always-true SELECT policy on connectors, defeating RLS for every
                         role. The startup posture (privileges only) still passes, so the run then shows whether the
                         lookup's EXPLICIT organization predicate alone keeps a foreign connector invisible: with the
                         committed code it must still PASS; with the predicate mutated away it must FAIL.
#>
[CmdletBinding()]
param(
    [ValidateSet('none', 'permissive-policy')]
    [string]$Probe = 'none'
)

$ErrorActionPreference = 'Continue'
$RepoRoot    = Split-Path -Parent $PSScriptRoot
$ValidateDir = Join-Path $RepoRoot 'services\orqentra-validate'

# -- Names: all disposable -------------------------------------------------------------------------------------------
$Label          = 'orqentra.harness=validate-enforcement'
$Network        = 'orqentra-validate-enforcement-net'
$PgContainer    = 'orqentra-validate-enforcement-pg-disposable'
$KafkaContainer = 'orqentra-validate-enforcement-kafka'
$RedisContainer = 'orqentra-validate-enforcement-redis'
$PgPort         = 55436
$KafkaPort      = 59097
$RedisPort      = 56382
$Owner          = 'orqentra_dev'                    # V020 addresses the migration owner by this name
$Db             = 'orqentra_validate_enforcement_test'
$Role           = 'orqentra_validate'               # the REAL name - safe only because this cluster is disposable
$GrantFile      = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_validate_grants.sql'
$Bootstrap      = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_event_type_fence_grants.sql'
$V042           = Join-Path $RepoRoot 'migrations\postgresql\V042__event_type_fence_persistence.sql'
$V042Sha        = '5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225'
$InitDir        = Join-Path $RepoRoot 'infra\docker\postgres\init'
$Spec           = 'src/validation/event-type-enforcement.integration.spec.ts'
$TargetVer      = '042'

$OrgA = 'e3a10000-0000-4000-8000-0000000000a1'
$OrgB = 'e3b20000-0000-4000-8000-0000000000b2'
$ConnA1 = 'e3a1c000-0000-4000-8000-0000000000a1'
$ConnA2 = 'e3a1c000-0000-4000-8000-0000000000a2'
$ConnA3 = 'e3a1c000-0000-4000-8000-0000000000a3'
$ConnB1 = 'e3b2c000-0000-4000-8000-0000000000b1'

if ($PgPort -in 5432, 5433 -or $KafkaPort -in 9092, 29092 -or $RedisPort -eq 6379 -or $Db -notmatch '_test$' -or
    $PgContainer -notmatch 'disposable$' -or
    ($PgContainer, $KafkaContainer, $RedisContainer) -contains 'orqentra-postgres' -or
    ($KafkaContainer, $RedisContainer) -contains 'orqentra-kafka' -or ($KafkaContainer, $RedisContainer) -contains 'orqentra-redis') {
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
$bytes = [byte[]]::new(16)
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
$ClusterId = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
$RunId     = [guid]::NewGuid().ToString('N').Substring(0, 12)

function OwnerSql {
    param([string]$Statement)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', $PgContainer, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db,
           '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', $Statement)
    $out = (& docker @a 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:PGPASSWORD = $null
    return $out
}

function OwnerStdin {
    param([string]$Sql)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $PgContainer, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db,
           '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = ($Sql | & docker @a 2>&1 | ForEach-Object { "$_" } | Out-String)
    $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = $out; ExitCode = $code }
}

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    $nets = & docker network ls -q --filter "label=$Label" 2>$null
    foreach ($n in @($nets)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
}

$envNames = 'VALIDATE_ENFORCEMENT_PG_HOST', 'VALIDATE_ENFORCEMENT_PG_PORT', 'VALIDATE_ENFORCEMENT_PG_DATABASE',
            'VALIDATE_ENFORCEMENT_PG_PASSWORD', 'VALIDATE_ENFORCEMENT_OWNER_PASSWORD', 'VALIDATE_ENFORCEMENT_PG_CONTAINER',
            'VALIDATE_ENFORCEMENT_KAFKA_BROKERS', 'VALIDATE_ENFORCEMENT_CLUSTER_ID', 'VALIDATE_ENFORCEMENT_REDIS_PORT',
            'VALIDATE_ENFORCEMENT_RUN_ID'

$GrantSha = $null
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan
    Check 'committed F5 grant script is present' (Test-Path -LiteralPath $GrantFile)
    Check 'committed F2a fence-owner bootstrap is present' (Test-Path -LiteralPath $Bootstrap)
    Check 'V042 is the frozen bytes' ((Get-FileHash -LiteralPath $V042 -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V042Sha)
    Check 'E3 enforcement spec is present' (Test-Path -LiteralPath (Join-Path $ValidateDir $Spec))
    $GrantSha = (Get-FileHash -LiteralPath $GrantFile -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "  grant script SHA-256: $GrantSha"
    foreach ($p in $PgPort, $KafkaPort, $RedisPort) {
        Check "host port $p is free" (-not (Get-NetTCPConnection -LocalPort $p -State Listen -ErrorAction SilentlyContinue))
    }
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to create disposable services.' }
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable PostgreSQL, Kafka and Redis (loopback-only ports) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null

    $env:POSTGRES_PASSWORD = $OwnerPw
    & docker run -d --name $PgContainer --label $Label --network $Network `
        -e "POSTGRES_USER=$Owner" -e 'POSTGRES_PASSWORD' -e "POSTGRES_DB=$Db" `
        -p "127.0.0.1:${PgPort}:5432" -v "${InitDir}:/docker-entrypoint-initdb.d:ro" `
        postgres:16-alpine 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $null

    & docker run -d --name $KafkaContainer --label $Label --network $Network `
        -p "127.0.0.1:${KafkaPort}:${KafkaPort}" `
        -e KAFKA_NODE_ID=1 -e KAFKA_PROCESS_ROLES=broker,controller `
        -e "KAFKA_LISTENERS=PLAINTEXT://0.0.0.0:${KafkaPort},CONTROLLER://0.0.0.0:9093" `
        -e "KAFKA_ADVERTISED_LISTENERS=PLAINTEXT://localhost:${KafkaPort}" `
        -e KAFKA_LISTENER_SECURITY_PROTOCOL_MAP=PLAINTEXT:PLAINTEXT,CONTROLLER:PLAINTEXT `
        -e KAFKA_CONTROLLER_QUORUM_VOTERS=1@localhost:9093 -e KAFKA_CONTROLLER_LISTENER_NAMES=CONTROLLER `
        -e KAFKA_INTER_BROKER_LISTENER_NAME=PLAINTEXT -e "CLUSTER_ID=$ClusterId" `
        -e KAFKA_OFFSETS_TOPIC_REPLICATION_FACTOR=1 -e KAFKA_TRANSACTION_STATE_LOG_REPLICATION_FACTOR=1 `
        -e KAFKA_TRANSACTION_STATE_LOG_MIN_ISR=1 -e KAFKA_GROUP_INITIAL_REBALANCE_DELAY_MS=0 `
        -e KAFKA_AUTO_CREATE_TOPICS_ENABLE=false -e KAFKA_DELETE_TOPIC_ENABLE=true `
        confluentinc/cp-kafka:7.6.1 2>&1 | Out-Null

    & docker run -d --name $RedisContainer --label $Label --network $Network `
        -p "127.0.0.1:${RedisPort}:6379" redis:7-alpine redis-server --save '' --appendonly no 2>&1 | Out-Null

    $pgReady = $false
    for ($i = 0; $i -lt 90 -and -not $pgReady; $i++) { Start-Sleep -Seconds 1; $pgReady = ((OwnerSql 'SELECT 1') -eq '1') }
    Check 'disposable PostgreSQL accepts TCP connections' $pgReady
    $kafkaReady = $false
    for ($i = 0; $i -lt 90 -and -not $kafkaReady; $i++) {
        Start-Sleep -Seconds 2
        & docker exec $KafkaContainer kafka-broker-api-versions --bootstrap-server "localhost:${KafkaPort}" 2>&1 | Out-Null
        $kafkaReady = ($LASTEXITCODE -eq 0)
    }
    Check 'disposable Kafka answers' $kafkaReady
    $redisReady = $false
    for ($i = 0; $i -lt 30 -and -not $redisReady; $i++) {
        Start-Sleep -Seconds 1
        $redisReady = ((& docker exec $RedisContainer redis-cli ping 2>$null | Out-String).Trim() -eq 'PONG')
    }
    Check 'disposable Redis answers' $redisReady
    Check 'the PostgreSQL cluster is fresh: no real-development `orqentra` database, no orqentra_validate role' `
        (((OwnerSql "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0') -and
         ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname LIKE 'orqentra_validate%'") -eq '0'))
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the services are not provably disposable.' }

    Write-Host ''
    Write-Host "=== 2. F2a fence owner, then Flyway V001 -> V$TargetVer ===" -ForegroundColor Cyan
    $boot = OwnerStdin ([IO.File]::ReadAllText($Bootstrap))
    Check 'the committed F2a bootstrap created the fence owner' ($boot.ExitCode -eq 0)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $flywayArgs = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network,
                    '-v', "$RepoRoot\migrations\postgresql:/flyway/sql:ro", 'flyway/flyway:10',
                    "-url=jdbc:postgresql://${PgContainer}:5432/$Db", "-user=$Owner", '-connectRetries=10', "-target=$TargetVer", 'migrate')
    $flywayOut = & docker @flywayArgs 2>&1 | ForEach-Object { "$_" } | Out-String
    $env:FLYWAY_PASSWORD = $null
    Check 'Flyway chain applied without error' ($flywayOut -notmatch '(?m)^ERROR')
    $head = OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success'
    Check "disposable head is V$TargetVer (found $head)" ($head -eq $TargetVer)
    Check 'no migration beyond V042 exists (no V043)' ((OwnerSql "SELECT count(*) FROM flyway_schema_history WHERE version > '042'") -eq '0')

    Write-Host ''
    Write-Host '=== 3. Two-tenant fixture (owner), canaries in credential_ref and configuration ===' -ForegroundColor Cyan
    $seed = OwnerStdin @"
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgA','Enforcement Org A','enforcement-org-a','eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgB','Enforcement Org B','enforcement-org-b','eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions, configuration, configuration_schema_version, enabled) VALUES
  ('$ConnA1','$OrgA','erp','odoo','vault://enforcement-harness/CANARY_CREDENTIAL_REF_e3/a1','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info'), jsonb_build_object('event_type','invoice_paid','default_category','finance','default_subcategory','invoice','default_severity','info')), '{"CANARY_CONFIGURATION_e3":"a1"}', 1, true),
  ('$ConnA2','$OrgA','erp','odoo','vault://enforcement-harness/CANARY_CREDENTIAL_REF_e3/a2','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), '{"CANARY_CONFIGURATION_e3":"a2"}', 1, true),
  ('$ConnA3','$OrgA','erp','odoo','vault://enforcement-harness/CANARY_CREDENTIAL_REF_e3/a3','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), '{"CANARY_CONFIGURATION_e3":"a3"}', 1, true),
  ('$ConnB1','$OrgB','erp','odoo','vault://enforcement-harness/CANARY_CREDENTIAL_REF_e3/b1','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), '{"CANARY_CONFIGURATION_e3":"b1"}', 1, true);
"@
    Check 'fixture seeded' ($seed.ExitCode -eq 0)
    if ($seed.ExitCode -ne 0) { Write-Host $seed.Output }

    Write-Host ''
    Write-Host "=== 4. Operator step: CREATE ROLE $Role, then the committed F5 grant script, unmodified ===" -ForegroundColor Cyan
    $create = OwnerStdin "CREATE ROLE $Role LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$RolePw';"
    Check "$Role created out-of-band in the disposable cluster" ($create.ExitCode -eq 0)
    $grant = OwnerStdin (Get-Content -LiteralPath $GrantFile -Raw)
    Check 'committed grant script accepted the compliant role' ($grant.ExitCode -eq 0 -and $grant.Output -notmatch 'Refusing to grant')
    if ($grant.ExitCode -ne 0) { Write-Host $grant.Output }
    $approved = 'connector_event_type_declaration_generations.connector_id:SELECT,connector_event_type_declaration_generations.event_type_definitions:SELECT,connector_event_type_declaration_generations.fence_generation:SELECT,connector_event_type_declaration_generations.organization_id:SELECT,connectors.id:SELECT,connectors.organization_id:SELECT,connectors.source_system:SELECT'
    $colPrivsSql = "SELECT string_agg(table_name || '.' || column_name || ':' || privilege_type, ',' ORDER BY table_name, column_name) FROM information_schema.column_privileges WHERE grantee = '$Role'"
    Check 'catalog: exactly the F5 column SELECTs (3 connectors + 4 history)' ((OwnerSql $colPrivsSql) -eq $approved)
    if ($Probe -eq 'permissive-policy') {
        OwnerSql 'CREATE POLICY harness_probe_open ON connectors AS PERMISSIVE FOR SELECT USING (true)' | Out-Null
        Write-Host "  PROBE permissive-policy injected: RLS no longer isolates tenants on connectors" -ForegroundColor Yellow
    }

    Write-Host ''
    Write-Host "=== 5. E3 / F5 enforcement spec: production startup + AppModule, as a DIRECT LOGIN of $Role ===" -ForegroundColor Cyan
    $env:VALIDATE_ENFORCEMENT_PG_HOST        = '127.0.0.1'
    $env:VALIDATE_ENFORCEMENT_PG_PORT        = "$PgPort"
    $env:VALIDATE_ENFORCEMENT_PG_DATABASE    = $Db
    $env:VALIDATE_ENFORCEMENT_PG_PASSWORD    = $RolePw
    $env:VALIDATE_ENFORCEMENT_OWNER_PASSWORD = $OwnerPw
    $env:VALIDATE_ENFORCEMENT_PG_CONTAINER   = $PgContainer
    $env:VALIDATE_ENFORCEMENT_KAFKA_BROKERS  = "localhost:${KafkaPort}"
    $env:VALIDATE_ENFORCEMENT_CLUSTER_ID     = $ClusterId
    $env:VALIDATE_ENFORCEMENT_REDIS_PORT     = "$RedisPort"
    $env:VALIDATE_ENFORCEMENT_RUN_ID         = $RunId

    Push-Location $ValidateDir
    try {
        $specOut  = & npx jest $Spec --runInBand --verbose 2>&1 | ForEach-Object { "$_" } | Out-String
        $specExit = $LASTEXITCODE
    } finally { Pop-Location }
    # Every test with its duration: the fault scenarios must visibly HOLD (seconds), not pass instantly.
    ($specOut -split "`r?`n") | Where-Object { $_ -match '\(\d+ (ms|s)\)\s*$' } | ForEach-Object { Write-Host "    $($_.Trim())" }
    $summary = ($specOut -split "`r?`n") | Where-Object { $_ -match '^Tests:' } | Select-Object -First 1
    Write-Host "  $summary"
    Check 'enforcement spec passed' ($specExit -eq 0)
    Check 'enforcement spec actually RAN (nothing skipped)' (($summary -match '\d+ passed') -and ($summary -notmatch 'skipped'))
    if ($specExit -ne 0) { Write-Host $specOut }

    Check 'the F5 privilege matrix is back to exactly the approved seven columns after every fault' ((OwnerSql $colPrivsSql) -eq $approved)
    Check 'the declaration history table is back under its own name after the V041-shape fault' `
        ((OwnerSql "SELECT to_regclass('public.connector_event_type_declaration_generations') IS NOT NULL") -eq 't')
    Check 'no fault-injection policy or function is left behind' `
        ((OwnerSql "SELECT count(*) FROM pg_policies WHERE policyname LIKE 'enftest%'") -eq '0')
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable containers removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Check 'disposable network removed' (-not (& docker network ls -q --filter "label=$Label" 2>$null))
    Check 'grant script bytes unchanged by the run' `
        ((-not $GrantSha) -or ((Get-FileHash -LiteralPath $GrantFile -Algorithm SHA256).Hash.ToLowerInvariant() -eq $GrantSha))
    foreach ($n in $envNames + 'PGPASSWORD', 'FLYWAY_PASSWORD', 'POSTGRES_PASSWORD') {
        [Environment]::SetEnvironmentVariable($n, $null, 'Process')
    }
    $OwnerPw = $null; $RolePw = $null

    Write-Host ''
    if ($script:Failures -eq 0) {
        Write-Host "ALL $($script:Checks) CHECKS PASSED (probe: $Probe)" -ForegroundColor Green
    } else {
        Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED (probe: $Probe)" -ForegroundColor Red
    }
}

exit ([int]($script:Failures -gt 0))
