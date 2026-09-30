<#
.SYNOPSIS
    Real-Kafka proof of orqentra-enrich SAFE REFUSAL and five-header verification (Platform Pipeline Hardening),
    in a DISPOSABLE Kafka. Real development Kafka is never contacted.

.DESCRIPTION
    Enrich refuses a record whose five-header envelope, value, JSON or ingress body is broken - and a final Universal
    Event that fails the UES schema - to the canonical pipeline DLQ, and throws (never DLQs) on a graph-step failure,
    a malformed graph result or a normalized-topic failure. Whether that is loss-safe - the offset commits only once
    the DLQ record is durable; a DLQ, graph or normalized-topic failure leaves the record uncommitted and redelivered -
    is consumer-offset behaviour, so it is proved against a real broker. Enrich has no Redis, no PostgreSQL/AGE and
    no Neo4j, so none is started.

    This harness:
      * starts a throwaway cp-kafka 7.6.1 KRaft broker with a PER-RUN random CLUSTER_ID and auto topic creation
        DISABLED, on its own Docker network and label, bound to 127.0.0.1 on a port no real service or other harness
        uses;
      * runs services/orqentra-enrich/src/enrich/structural-verification.integration.spec.ts against it.
        The spec refuses to run unless the broker reports THIS run's cluster id. It creates the classified input and
        normalized output topics, leaves the CANONICAL DLQ orqentra.dlq.pipeline ABSENT until it has proved an
        unwritable DLQ loses nothing, and deletes and recreates the normalized topic (once for a priority record,
        once for a bulk record);
      * requires the spec to have actually run (nothing skipped);
      * removes only containers and the network carrying its own label, on success AND failure.

    The graph THROW and the malformed graph RESULT are INJECTED at enrich's current dependency seam
    (GraphTraversalService, a placeholder); every other record goes through the real placeholder and the REAL UES
    validator. They prove enrich's handling of that seam - NOT the behaviour of a real Neo4j or AGE graph store.

    Nothing here reads or writes a secret: the disposable broker runs without authentication.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$RepoRoot    = Split-Path -Parent $PSScriptRoot
$EnrichDir   = Join-Path $RepoRoot 'services\orqentra-enrich'

# ── Names: all disposable ───────────────────────────────────────────────────────────────────────────
$Label          = 'orqentra.harness=enrich-structural'
$Network        = 'orqentra-enrich-structural-net'
$KafkaContainer = 'orqentra-enrich-structural-kafka'
$KafkaPort      = 59096

# ── Disposable-target refusal: the one check that must never be skipped ─────────────────────────────
if ($KafkaPort -in 9092, 29092, 59092, 59093, 59094, 59095, 59292 -or $KafkaContainer -in 'orqentra-kafka', 'orqentra-redis') {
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

$envNames = 'ENRICH_STRUCTURAL_KAFKA_BROKERS', 'ENRICH_STRUCTURAL_CLUSTER_ID',
            'ENRICH_STRUCTURAL_KAFKA_CONTAINER', 'ENRICH_STRUCTURAL_RUN_ID'

try {
    Write-Host ''
    Write-Host '=== 0. Clean slate (only this harness''s own labelled resources) ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'no leftover harness container' (-not (& docker ps -aq --filter "label=$Label" 2>$null))

    Write-Host ''
    Write-Host '=== 1. Disposable Kafka (KRaft, per-run cluster id, auto-create OFF) ===' -ForegroundColor Cyan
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

    $kafkaReady = $false
    for ($i = 0; $i -lt 90 -and -not $kafkaReady; $i++) {
        Start-Sleep -Seconds 2
        & docker exec $KafkaContainer kafka-broker-api-versions --bootstrap-server "localhost:${KafkaPort}" 2>&1 | Out-Null
        $kafkaReady = ($LASTEXITCODE -eq 0)
    }
    Check 'disposable Kafka answers' $kafkaReady

    $autoCreate = (& docker exec $KafkaContainer sh -c 'echo $KAFKA_AUTO_CREATE_TOPICS_ENABLE' 2>$null | Out-String).Trim()
    Check "disposable Kafka has topic auto-creation disabled (found '$autoCreate')" ($autoCreate -eq 'false')

    Write-Host ''
    Write-Host '=== 2. enrich structural-verification.integration.spec.ts against the disposable broker ===' -ForegroundColor Cyan
    $env:ENRICH_STRUCTURAL_KAFKA_BROKERS   = "localhost:${KafkaPort}"
    $env:ENRICH_STRUCTURAL_CLUSTER_ID      = $ClusterId
    # The spec produces the one NULL-header record with Kafka's console producer inside THIS disposable broker.
    $env:ENRICH_STRUCTURAL_KAFKA_CONTAINER = $KafkaContainer
    $env:ENRICH_STRUCTURAL_RUN_ID          = $RunId

    Push-Location $EnrichDir
    try {
        $specOut  = & npx jest src/enrich/structural-verification.integration.spec.ts --runInBand 2>&1 | Out-String
        $specExit = $LASTEXITCODE
    } finally { Pop-Location }
    $summary = ($specOut -split "`r?`n") | Where-Object { $_ -match '^Tests:' } | Select-Object -First 1
    Write-Host "  $summary"
    Check 'integration spec passed' ($specExit -eq 0)
    Check 'integration spec actually RAN (10 passed, nothing skipped)' (($summary -match '\b10 passed') -and ($summary -notmatch 'skipped'))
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
