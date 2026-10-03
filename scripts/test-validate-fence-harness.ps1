<#
.SYNOPSIS
    Runtime Event-Type H1c-F5 - DISPOSABLE proof of the raw-backlog activation barrier and of the F4 -> F5 activation
    end to end: a throwaway PostgreSQL, a throwaway Kafka and a throwaway Redis.

.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. No real-development credential is read, no real-development container is
    addressed, no live raw backlog is inspected and no live barrier is captured. Every container this run creates
    carries its own label and network, binds only to 127.0.0.1 on ports no real service or other harness uses, and is
    destroyed afterwards.

    WHAT RUNS, AND WHAT IS REAL:
      * postgres:16-alpine with a per-run random owner password; the committed F2a fence-owner bootstrap; Flyway
        V001 -> V042 (frozen bytes); `CREATE ROLE orqentra_validate ...` with a per-run password on STDIN; the
        committed F5 grant script, byte-for-byte UNMODIFIED;
      * confluentinc/cp-kafka (KRaft, per-run cluster id, topic auto-creation OFF, topic deletion ON) and redis:7-alpine;
      * services/orqentra-validate/tools/raw-backlog-barrier/barrier.integration.spec.ts - the REAL barrier CLI
        (child processes) against the broker: two partitions, below/equal/above, missing group offset, a real consumer
        group, wrong group, wrong cluster, corrupt artifacts, new topic, new partition, Kafka unreachable, no bypass;
      * services/orqentra-validate/tools/raw-backlog-barrier/f4-f5-activation.integration.spec.ts - a pre-F4 unfenced
        record, the barrier, the pre-F5 group draining it, a fenced G1 record, the gate READY, a narrowing to G2, and the
        PRODUCTION F5 validate (prepareValidateRuntime + AppModule) validating the G1 record under G1 history.

    Passwords are generated per run, never printed, never placed on a command line, and cleared at the end.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$RepoRoot    = Split-Path -Parent $PSScriptRoot
$ValidateDir = Join-Path $RepoRoot 'services\orqentra-validate'

# -- Names: all disposable -------------------------------------------------------------------------------------------
$Label          = 'orqentra.harness=validate-fence'
$Network        = 'orqentra-validate-fence-net'
$PgContainer    = 'orqentra-validate-fence-pg-disposable'
$KafkaContainer = 'orqentra-validate-fence-kafka'
$RedisContainer = 'orqentra-validate-fence-redis'
$PgPort         = 55437
$KafkaPort      = 59098
$RedisPort      = 56383
$Owner          = 'orqentra_dev'
$Db             = 'orqentra_validate_fence_test'
$Role           = 'orqentra_validate'
$GrantFile      = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_validate_grants.sql'
$Bootstrap      = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_event_type_fence_grants.sql'
$V042           = Join-Path $RepoRoot 'migrations\postgresql\V042__event_type_fence_persistence.sql'
$V042Sha        = '5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225'
$InitDir        = Join-Path $RepoRoot 'infra\docker\postgres\init'
$Specs          = @('tools/raw-backlog-barrier/barrier.integration.spec.ts', 'tools/raw-backlog-barrier/f4-f5-activation.integration.spec.ts')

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

$envNames = 'VALIDATE_FENCE_PG_HOST', 'VALIDATE_FENCE_PG_PORT', 'VALIDATE_FENCE_PG_DATABASE', 'VALIDATE_FENCE_PG_PASSWORD',
            'VALIDATE_FENCE_OWNER_PASSWORD', 'VALIDATE_FENCE_KAFKA_BROKERS', 'VALIDATE_FENCE_CLUSTER_ID',
            'VALIDATE_FENCE_REDIS_PORT', 'VALIDATE_FENCE_RUN_ID'

$GrantSha = $null
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan
    foreach ($f in $GrantFile, $Bootstrap, $V042) { Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f) }
    foreach ($s in $Specs) { Check "present: $s" (Test-Path -LiteralPath (Join-Path $ValidateDir $s)) }
    Check 'V042 is the frozen bytes' ((Get-FileHash -LiteralPath $V042 -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V042Sha)
    $GrantSha = (Get-FileHash -LiteralPath $GrantFile -Algorithm SHA256).Hash.ToLowerInvariant()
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
        -p "127.0.0.1:${PgPort}:5432" -v "${InitDir}:/docker-entrypoint-initdb.d:ro" postgres:16-alpine 2>&1 | Out-Null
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
    Write-Host '=== 2. F2a fence owner, then Flyway V001 -> V042 ===' -ForegroundColor Cyan
    $boot = OwnerStdin ([IO.File]::ReadAllText($Bootstrap))
    Check 'the committed F2a bootstrap created the fence owner' ($boot.ExitCode -eq 0)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $flywayArgs = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network,
                    '-v', "$RepoRoot\migrations\postgresql:/flyway/sql:ro", 'flyway/flyway:10',
                    "-url=jdbc:postgresql://${PgContainer}:5432/$Db", "-user=$Owner", '-connectRetries=10', '-target=042', 'migrate')
    $flywayOut = & docker @flywayArgs 2>&1 | ForEach-Object { "$_" } | Out-String
    $env:FLYWAY_PASSWORD = $null
    Check 'Flyway chain applied without error' ($flywayOut -notmatch '(?m)^ERROR')
    Check 'disposable head is V042 (no V043)' ((OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '042')

    Write-Host ''
    Write-Host "=== 3. Operator step: CREATE ROLE $Role, then the committed F5 grant script, unmodified ===" -ForegroundColor Cyan
    $create = OwnerStdin "CREATE ROLE $Role LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$RolePw';"
    Check "$Role created out-of-band in the disposable cluster" ($create.ExitCode -eq 0)
    $grant = OwnerStdin (Get-Content -LiteralPath $GrantFile -Raw)
    Check 'committed F5 grant script accepted the compliant role' ($grant.ExitCode -eq 0 -and $grant.Output -notmatch 'Refusing to grant')
    if ($grant.ExitCode -ne 0) { Write-Host $grant.Output }

    Write-Host ''
    Write-Host '=== 4. Barrier + F4 -> F5 activation specs, against the disposable services ===' -ForegroundColor Cyan
    $env:VALIDATE_FENCE_PG_HOST        = '127.0.0.1'
    $env:VALIDATE_FENCE_PG_PORT        = "$PgPort"
    $env:VALIDATE_FENCE_PG_DATABASE    = $Db
    $env:VALIDATE_FENCE_PG_PASSWORD    = $RolePw
    $env:VALIDATE_FENCE_OWNER_PASSWORD = $OwnerPw
    $env:VALIDATE_FENCE_KAFKA_BROKERS  = "localhost:${KafkaPort}"
    $env:VALIDATE_FENCE_CLUSTER_ID     = $ClusterId
    $env:VALIDATE_FENCE_REDIS_PORT     = "$RedisPort"
    $env:VALIDATE_FENCE_RUN_ID         = $RunId

    Push-Location $ValidateDir
    try {
        $specOut  = & npx jest @Specs --runInBand --verbose 2>&1 | ForEach-Object { "$_" } | Out-String
        $specExit = $LASTEXITCODE
    } finally { Pop-Location }
    ($specOut -split "`r?`n") | Where-Object { $_ -match '\(\d+ (ms|s)\)\s*$' } | ForEach-Object { Write-Host "    $($_.Trim())" }
    $summary = ($specOut -split "`r?`n") | Where-Object { $_ -match '^Tests:' } | Select-Object -First 1
    Write-Host "  $summary"
    Check 'barrier + activation specs passed' ($specExit -eq 0)
    Check 'both specs actually RAN (nothing skipped)' (($summary -match '\d+ passed') -and ($summary -notmatch 'skipped'))
    if ($specExit -ne 0) { Write-Host $specOut }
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
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}

exit ([int]($script:Failures -gt 0))
