<#
.SYNOPSIS
    Real Kafka + real ClickHouse proof of orqentra-store delivery integrity (Platform Pipeline
    Hardening), in DISPOSABLE infrastructure. Real development Kafka and ClickHouse are never contacted.

.DESCRIPTION
    Store commits Kafka offsets only as a per-partition CONTIGUOUS watermark of records that are durably
    in ClickHouse (or deliberately skipped), fenced by assignment epoch; a failed write is retained and
    retried. Whether that holds is broker, consumer-group and database behaviour, so it is proved against
    a real broker and a real ClickHouse, not mocks.

    This harness:
      * starts a throwaway cp-kafka 7.6.1 KRaft broker with a PER-RUN random CLUSTER_ID and auto topic
        creation DISABLED, and a throwaway ClickHouse 24.3 with a PER-RUN database and credentials, both on
        their own Docker network and label, bound to 127.0.0.1 on ports no real service uses;
      * runs src/store/delivery-integrity.integration.spec.ts (scenarios A-E). The spec refuses to run unless
        the broker reports THIS run's cluster id, the per-run database exists, and no `orqentra` database
        exists on that ClickHouse server;
      * requires every scenario to have actually run (nothing skipped);
      * removes only containers and the network carrying its own label, on success AND failure.

    The ClickHouse credentials are generated per run for the throwaway container and discarded with it.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
$StoreDir = Join-Path $RepoRoot 'services\orqentra-store'

# ── Names: all disposable ───────────────────────────────────────────────────────────────────────────
$Label      = 'orqentra.harness=store-delivery'
$Network    = 'orqentra-store-delivery-net'
$KafkaName  = 'orqentra-store-delivery-kafka'
$ChName     = 'orqentra-store-delivery-clickhouse'
$KafkaPort  = 59292
$ChPort     = 58223

# ── Disposable-target refusal: the one check that must never be skipped ─────────────────────────────
if ($KafkaPort -in 9092, 29092 -or $ChPort -eq 8123 -or
    $KafkaName -in 'orqentra-kafka', 'orqentra-clickhouse' -or $ChName -in 'orqentra-kafka', 'orqentra-clickhouse') {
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

function New-RandomToken([int]$Bytes) {
    $b = [byte[]]::new($Bytes)
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($b) } finally { $rng.Dispose() }
    return $b
}
$ClusterId  = [Convert]::ToBase64String((New-RandomToken 16)).TrimEnd('=').Replace('+', '-').Replace('/', '_')
$RunId      = [guid]::NewGuid().ToString('N').Substring(0, 12)
$ChDatabase = "dgtest_$RunId"
$ChUser     = "dgtest_$RunId"
$ChPassword = ([BitConverter]::ToString((New-RandomToken 18))).Replace('-', '').ToLower()

$envNames = 'STORE_DELIVERY_KAFKA_BROKERS', 'STORE_DELIVERY_CLUSTER_ID', 'STORE_DELIVERY_CH_URL', 'STORE_DELIVERY_CH_USER',
            'STORE_DELIVERY_CH_PASSWORD', 'STORE_DELIVERY_CH_DATABASE', 'STORE_DELIVERY_RUN_ID', 'CLICKHOUSE_PASSWORD'

try {
    Write-Host ''
    Write-Host '=== 0. Clean slate (only this harness''s own labelled resources) ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'no leftover harness container' (-not (& docker ps -aq --filter "label=$Label" 2>$null))

    Write-Host ''
    Write-Host '=== 1. Disposable Kafka (KRaft, per-run cluster id, auto-create OFF) and ClickHouse (per-run database) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null

    & docker run -d --name $KafkaName --label $Label --network $Network `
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

    # The password reaches the container by NAME from this process's environment, never as an argument.
    $env:CLICKHOUSE_PASSWORD = $ChPassword
    & docker run -d --name $ChName --label $Label --network $Network `
        -p "127.0.0.1:${ChPort}:8123" `
        -e "CLICKHOUSE_DB=$ChDatabase" -e "CLICKHOUSE_USER=$ChUser" -e CLICKHOUSE_PASSWORD `
        -e CLICKHOUSE_DEFAULT_ACCESS_MANAGEMENT=1 `
        clickhouse/clickhouse-server:24.3-alpine 2>&1 | Out-Null
    $env:CLICKHOUSE_PASSWORD = $null

    $kafkaReady = $false
    for ($i = 0; $i -lt 90 -and -not $kafkaReady; $i++) {
        Start-Sleep -Seconds 2
        & docker exec $KafkaName kafka-broker-api-versions --bootstrap-server "localhost:${KafkaPort}" 2>&1 | Out-Null
        $kafkaReady = ($LASTEXITCODE -eq 0)
    }
    Check 'disposable Kafka answers' $kafkaReady
    $autoCreate = (& docker exec $KafkaName sh -c 'echo $KAFKA_AUTO_CREATE_TOPICS_ENABLE' 2>$null | Out-String).Trim()
    Check "disposable Kafka has topic auto-creation disabled (found '$autoCreate')" ($autoCreate -eq 'false')

    $chReady = $false
    for ($i = 0; $i -lt 60 -and -not $chReady; $i++) {
        Start-Sleep -Seconds 1
        try { $chReady = ((Invoke-WebRequest "http://127.0.0.1:${ChPort}/ping" -UseBasicParsing -TimeoutSec 3).Content.Trim() -eq 'Ok.') } catch { }
    }
    Check 'disposable ClickHouse answers' $chReady

    Write-Host ''
    Write-Host '=== 2. delivery-integrity.integration.spec.ts (scenarios A-E) ===' -ForegroundColor Cyan
    $env:STORE_DELIVERY_KAFKA_BROKERS = "localhost:${KafkaPort}"
    $env:STORE_DELIVERY_CLUSTER_ID    = $ClusterId
    $env:STORE_DELIVERY_CH_URL        = "http://localhost:${ChPort}"
    $env:STORE_DELIVERY_CH_USER       = $ChUser
    $env:STORE_DELIVERY_CH_PASSWORD   = $ChPassword
    $env:STORE_DELIVERY_CH_DATABASE   = $ChDatabase
    $env:STORE_DELIVERY_RUN_ID        = $RunId

    Push-Location $StoreDir
    try {
        $specOut  = & npx jest src/store/delivery-integrity.integration.spec.ts --runInBand 2>&1 | Out-String
        $specExit = $LASTEXITCODE
    } finally { Pop-Location }
    $summary = ($specOut -split "`r?`n") | Where-Object { $_ -match '^Tests:' } | Select-Object -First 1
    Write-Host "  $summary"
    Check 'integration spec passed' ($specExit -eq 0)
    Check 'integration spec actually RAN (5 passed, nothing skipped)' (($summary -match '\b5 passed') -and ($summary -notmatch 'skipped'))
    if ($specExit -ne 0) { Write-Host $specOut }
    Check 'the generated ClickHouse password never appears in the spec output' ($specOut -notmatch [regex]::Escape($ChPassword))
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable containers removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Check 'disposable network removed' (-not (& docker network ls -q --filter "label=$Label" 2>$null))
    foreach ($n in $envNames) { [Environment]::SetEnvironmentVariable($n, $null, 'Process') }
    $ChPassword = $null

    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}

exit ([int]($script:Failures -gt 0))
