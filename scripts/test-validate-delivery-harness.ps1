<#
.SYNOPSIS
    Real-Kafka proof of orqentra-validate delivery integrity (Platform Pipeline Hardening), in
    DISPOSABLE Kafka and Redis. Real development Kafka and Redis are never contacted.

.DESCRIPTION
    Validate's dedup key must mean "successfully handed off downstream", never "validation started".
    Whether a failed publish is redelivered and republished - rather than skipped as a duplicate - is
    consumer-offset behaviour, so it is proved against a real broker, not a mock.

    This harness:
      * starts a throwaway cp-kafka 7.6.1 KRaft broker with a PER-RUN random CLUSTER_ID and
        auto topic creation DISABLED, and a throwaway redis:7-alpine without persistence, both on
        their own Docker network and label, bound to 127.0.0.1 on ports no real service uses;
      * runs src/validation/delivery-integrity.integration.spec.ts against them. The spec refuses to
        run unless the broker reports THIS run's cluster id, so it cannot reach real development;
      * requires the spec to have actually run (nothing skipped);
      * removes only containers and the network carrying its own label, on success AND failure.

    Nothing here reads or writes a secret: the disposable services run without authentication.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$RepoRoot    = Split-Path -Parent $PSScriptRoot
$ValidateDir = Join-Path $RepoRoot 'services\orqentra-validate'

# ── Names: all disposable ───────────────────────────────────────────────────────────────────────────
$Label          = 'orqentra.harness=validate-delivery'
$Network        = 'orqentra-validate-delivery-net'
$KafkaContainer = 'orqentra-validate-delivery-kafka'
$RedisContainer = 'orqentra-validate-delivery-redis'
$KafkaPort      = 59092
$RedisPort      = 56379

# ── Disposable-target refusal: the one check that must never be skipped ─────────────────────────────
if ($KafkaPort -in 9092, 29092 -or $RedisPort -eq 6379 -or
    $KafkaContainer -in 'orqentra-kafka', 'orqentra-redis' -or $RedisContainer -in 'orqentra-kafka', 'orqentra-redis') {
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

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    $nets = & docker network ls -q --filter "label=$Label" 2>$null
    foreach ($n in @($nets)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
}

# A KRaft CLUSTER_ID is 16 random bytes, base64url without padding (22 characters).
$bytes = [byte[]]::new(16)
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
$ClusterId = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
$RunId     = [guid]::NewGuid().ToString('N').Substring(0, 12)

$envNames = 'VALIDATE_DELIVERY_KAFKA_BROKERS', 'VALIDATE_DELIVERY_CLUSTER_ID', 'VALIDATE_DELIVERY_REDIS_PORT',
            'VALIDATE_DELIVERY_REDIS_CONTAINER', 'VALIDATE_DELIVERY_RUN_ID'

try {
    Write-Host ''
    Write-Host '=== 0. Clean slate (only this harness''s own labelled resources) ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'no leftover harness container' (-not (& docker ps -aq --filter "label=$Label" 2>$null))

    Write-Host ''
    Write-Host '=== 1. Disposable Kafka (KRaft, per-run cluster id, auto-create OFF) and Redis ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null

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
        -e KAFKA_AUTO_CREATE_TOPICS_ENABLE=false `
        confluentinc/cp-kafka:7.6.1 2>&1 | Out-Null

    & docker run -d --name $RedisContainer --label $Label --network $Network `
        -p "127.0.0.1:${RedisPort}:6379" redis:7-alpine redis-server --save '' --appendonly no 2>&1 | Out-Null

    $kafkaReady = $false
    for ($i = 0; $i -lt 90 -and -not $kafkaReady; $i++) {
        Start-Sleep -Seconds 2
        & docker exec $KafkaContainer kafka-broker-api-versions --bootstrap-server "localhost:${KafkaPort}" 2>&1 | Out-Null
        $kafkaReady = ($LASTEXITCODE -eq 0)
    }
    Check 'disposable Kafka answers' $kafkaReady

    $autoCreate = (& docker exec $KafkaContainer sh -c 'echo $KAFKA_AUTO_CREATE_TOPICS_ENABLE' 2>$null | Out-String).Trim()
    Check "disposable Kafka has topic auto-creation disabled (found '$autoCreate')" ($autoCreate -eq 'false')

    $redisReady = $false
    for ($i = 0; $i -lt 30 -and -not $redisReady; $i++) {
        Start-Sleep -Seconds 1
        $redisReady = ((& docker exec $RedisContainer redis-cli ping 2>$null | Out-String).Trim() -eq 'PONG')
    }
    Check 'disposable Redis answers' $redisReady

    Write-Host ''
    Write-Host '=== 2. delivery-integrity.integration.spec.ts against the disposable services ===' -ForegroundColor Cyan
    $env:VALIDATE_DELIVERY_KAFKA_BROKERS   = "localhost:${KafkaPort}"
    $env:VALIDATE_DELIVERY_CLUSTER_ID      = $ClusterId
    $env:VALIDATE_DELIVERY_REDIS_PORT      = "$RedisPort"
    $env:VALIDATE_DELIVERY_REDIS_CONTAINER = $RedisContainer
    $env:VALIDATE_DELIVERY_RUN_ID          = $RunId

    Push-Location $ValidateDir
    try {
        $specOut  = & npx jest src/validation/delivery-integrity.integration.spec.ts --runInBand 2>&1 | Out-String
        $specExit = $LASTEXITCODE
    } finally { Pop-Location }
    $summary = ($specOut -split "`r?`n") | Where-Object { $_ -match '^Tests:' } | Select-Object -First 1
    Write-Host "  $summary"
    Check 'integration spec passed' ($specExit -eq 0)
    Check 'integration spec actually RAN (4 passed, nothing skipped)' (($summary -match '\b4 passed') -and ($summary -notmatch 'skipped'))
    if ($specExit -ne 0) { Write-Host $specOut }
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable containers removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Check 'disposable network removed' (-not (& docker network ls -q --filter "label=$Label" 2>$null))
    foreach ($n in $envNames) { [Environment]::SetEnvironmentVariable($n, $null, 'Process') }

    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}

exit ([int]($script:Failures -gt 0))
