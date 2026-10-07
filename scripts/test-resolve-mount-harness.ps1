<#
.SYNOPSIS
    Build Order Step 13, S13-4 - DISPOSABLE full-stack proof of the MOUNTED persistent entity resolver: real Kafka,
    Redis and PostgreSQL (frozen V044), the literal orqentra_resolve login, and the production startup path
    (prepareResolveRuntime -> AppModule.forRoot) in BOTH activation modes.

.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. Three labelled containers on their own Docker network - postgres:16-alpine, a
    cp-kafka 7.6.1 KRaft broker (per-run CLUSTER_ID, topic auto-creation DISABLED) and redis:7-alpine without
    persistence - each bound to 127.0.0.1 on a port no real service or other harness uses (the repository convention:
    the Jest spec on this host must reach them). Everything carrying this harness's label is removed on success AND
    failure.

    WHAT RUNS:
      * pre-flight: V043 / V044 frozen bytes, no V045, ports free, names unmistakably disposable;
      * PostgreSQL: fence + scheduler bootstraps, Flyway V001 -> V044 on the main database and V001 -> V043 on a second
        database (the V043 startup refusal); the committed orqentra_resolve bootstrap and grants UNMODIFIED; a per-run
        password piped on stdin inside this container only;
      * services/orqentra-resolve/src/entity-mount/mounted-resolver.e2e.spec.ts (MODE A disabled, startup refusals,
        MODE B enabled: identity matrix, merged-cache survivor, tenant / multi-connector, ineligible legacy, Redis /
        PostgreSQL / RLS outages, publish failure and replay) - it must RUN, nothing skipped;
      * the whole orqentra-resolve suite (regression);
      * -MutationMatrix: each S13-4 mutation is applied to source, the unit suites run first and, only if they do not
        catch it, the mounted E2E runs against the same stack (fresh run id, fixture reset). Every file is restored
        byte-identically (SHA-256 verified); a never-settling run is killed by wall clock and counts as caught.

    Passwords are generated per run, never printed, never placed on a command line, and cleared at the end.
#>
[CmdletBinding()]
param([switch]$MutationMatrix)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot

$Label      = 'orqentra.harness=resolve-mount'
$Network    = 'orqentra-resolve-mount-net'
$PgName     = 'orqentra-resolve-mount-pg-disposable'
$KafkaName  = 'orqentra-resolve-mount-kafka-disposable'
$RedisName  = 'orqentra-resolve-mount-redis-disposable'
$PgPort     = 55445
$KafkaPort  = 59095
$RedisPort  = 56382
$Owner      = 'orqentra_dev'
$Db         = 'orqentra_resolve_mount_test'
$DbV043     = 'orqentra_resolve_mount_v043_test'
$Role       = 'orqentra_resolve'
$Operator   = Join-Path $RepoRoot 'infra\docker\postgres\operator'
$Migrations = Join-Path $RepoRoot 'migrations\postgresql'
$V043       = Join-Path $Migrations 'V043__scheduler_enumeration_policy.sql'
$V044       = Join-Path $Migrations 'V044__entity_registry_authority.sql'
$V043Sha    = 'bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d'
$V044Sha    = 'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c'
$ResolveDir = Join-Path $RepoRoot 'services\orqentra-resolve'
$E2E        = 'src/entity-mount/mounted-resolver.e2e.spec.ts'
$UnitPaths  = @('src/config', 'src/entity-mount', 'src/resolution', 'src/health', 'src/bootstrap.spec.ts', 'src/entity-registry', 'src/kafka')

if ($PgPort -in 5432, 5433 -or $KafkaPort -in 9092, 29092, 59092, 59093, 59094 -or $RedisPort -in 6379, 56379, 56380, 56381 -or
    $PgName -notmatch 'disposable$' -or $KafkaName -notmatch 'disposable$' -or $RedisName -notmatch 'disposable$' -or
    $Db -notmatch '_test$' -or $DbV043 -notmatch '_test$') {
    throw 'Refusing to run: the target is not unmistakably disposable.'
}

$script:Failures = 0; $script:Checks = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else {
        Write-Host "  FAIL  $Name" -ForegroundColor Red
        if ($Detail) { Write-Host "        $Detail" -ForegroundColor DarkGray }
        $script:Failures++
    }
}
function NewPw { 'p' + [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N').Substring(0, 8) }
$OwnerPw = NewPw; $RolePw = NewPw

function OwnerSql {
    param([string]$Statement, [string]$Database = $Db)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', $PgName, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', $Statement)
    $out = (& docker @a 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:PGPASSWORD = $null
    return $out
}
function OwnerStdin {
    param([string]$Sql, [string]$Database = $Db)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $PgName, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-f', '-')
    $out = @($Sql | & docker @a 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = ($out -join "`n"); ExitCode = $code }
}
function RunScript { param([string]$Path, [string]$Database = $Db) OwnerStdin ([IO.File]::ReadAllText($Path)) $Database }
function Flyway {
    param([string]$Target, [string]$Database)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $a = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "${Migrations}:/flyway/sql:ro", 'flyway/flyway:10',
           "-url=jdbc:postgresql://${PgName}:5432/$Database", "-user=$Owner", '-connectRetries=10', "-target=$Target", 'migrate')
    $out = & docker @a 2>&1 | ForEach-Object { "$_" } | Out-String
    $env:FLYWAY_PASSWORD = $null
    return $out
}
function Sha { param([string]$Path) (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    $nets = & docker network ls -q --filter "label=$Label" 2>$null
    foreach ($n in @($nets)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
}

$envNames = 'RESOLVE_MOUNT_KAFKA_BROKERS', 'RESOLVE_MOUNT_CLUSTER_ID', 'RESOLVE_MOUNT_REDIS_PORT', 'RESOLVE_MOUNT_REDIS_CONTAINER',
            'RESOLVE_MOUNT_PG_CONTAINER', 'RESOLVE_MOUNT_PG_PORT', 'RESOLVE_MOUNT_PG_DATABASE', 'RESOLVE_MOUNT_PG_V043_DATABASE',
            'RESOLVE_MOUNT_PG_PASSWORD', 'RESOLVE_MOUNT_PG_OWNER_PASSWORD', 'RESOLVE_MOUNT_RUN_ID'

<# Re-establishes the safe fixture between runs: all containers up, the role posture, the canonical tenant policy. A
   killed run (wall clock) can leave a stopped container, a dropped policy or a drifted role; none may leak forward. #>
function Reset-Fixture {
    foreach ($c in $PgName, $KafkaName, $RedisName) { & docker start $c 2>&1 | Out-Null }
    $ok = $false
    for ($i = 0; $i -lt 60 -and -not $ok; $i++) { Start-Sleep -Milliseconds 1000; $ok = ((OwnerSql 'SELECT 1') -eq '1') }
    $null = OwnerStdin @"
ALTER ROLE $Role NOSUPERUSER NOBYPASSRLS;
DO `$`$ BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_policy WHERE polname = 'tenant_isolation' AND polrelid = 'public.entity_canonical'::regclass) THEN
    CREATE POLICY tenant_isolation ON public.entity_canonical AS PERMISSIVE FOR ALL
      USING (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
      WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);
  END IF;
END `$`$;
TRUNCATE entity_merge_proposals, entity_aliases, entity_canonical;
"@
    & docker exec $RedisName redis-cli FLUSHALL 2>&1 | Out-Null
}

function Jest {
    param([string[]]$Paths, [int]$TimeoutSec = 1500)
    $env:RESOLVE_MOUNT_RUN_ID = [guid]::NewGuid().ToString('N').Substring(0, 12)
    $log = [IO.Path]::GetTempFileName()
    $cmdLine = '/c npx jest ' + ($Paths -join ' ') + ' --runInBand > "' + $log + '" 2>&1'
    $p = Start-Process -FilePath 'cmd.exe' -ArgumentList $cmdLine -WorkingDirectory $ResolveDir -NoNewWindow -PassThru
    # The handle MUST be taken now: without it Windows PowerShell reports ExitCode as $null after exit, and a $null
    # exit code would read as "failed" (a vacuous mutation catch) or "passed" depending on the check.
    $null = $p.Handle
    if ($p.WaitForExit($TimeoutSec * 1000)) { $code = $p.ExitCode; if ($code -isnot [int]) { $code = -999 } }
    else { & taskkill /PID $p.Id /T /F 2>&1 | Out-Null; $code = 124 }
    $out = (Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue) + $(if ($code -eq 124) { "`nTests: TIMED OUT (killed)" } else { '' })
    Remove-Item -LiteralPath $log -ErrorAction SilentlyContinue
    $summary = ($out -split "`r?`n") | Where-Object { $_ -match '^Tests:' } | Select-Object -Last 1
    return [pscustomobject]@{ Output = $out; ExitCode = $code; Summary = "$summary" }
}

# -- The S13-4 mutation matrix: [name, file (repo-relative), @(find, replace) ...]. Each must make a suite FAIL. -------
$R = 'services/orqentra-resolve/src'
$Mutations = @(
    @('persistent activation default changed to true', "$R/config/resolve-env.ts", @("const gate = env[PERSISTENT_ACTIVATION_VARIABLE];", "const gate = env[PERSISTENT_ACTIVATION_VARIABLE] ?? 'true';")),
    @('disabled mode opens a DB pool', "$R/bootstrap.ts", @("  if (!config.persistentRegistry) return DISABLED;", "  if (!config.persistentRegistry) { createPool({ host: '127.0.0.1', port: 1, database: 'x', user: 'orqentra_resolve', password: 'x' }); return DISABLED; }")),
    @('E2E: eligible DB failure falls back to legacy', "$R/resolution/resolution.service.ts", @("      persistent = await (this.persistentResolver as PersistentEntityResolver).resolve(subject.subject);`n      ({ entities, status } = this.persistentEntities(persistent));", "      try {`n        persistent = await (this.persistentResolver as PersistentEntityResolver).resolve(subject.subject);`n        ({ entities, status } = this.persistentEntities(persistent));`n      } catch {`n        ({ entities, status } = this.buildEntities(null, event));`n      }")),
    @('RLS / statement failure treated as a miss', "$R/entity-mount/persistent-entity-resolver.ts", @("      if (!(error instanceof EntityRegistryFailure) || error.failure !== 'subject_not_canonical') this.databaseHealthy = false;`n      throw error;", "      if (error instanceof EntityRegistryFailure && (error.failure === 'statement' || error.failure === 'tenant_context' || error.failure === 'connect')) {`n        return { canonicalId: 'ent_proposed_' + Date.now(), canonicalType: subject.entityType, canonicalName: subject.subjectName, status: 'new', method: 'proposed', decision: 'created', proposal: 'none', reevaluation: null, supersededPendingProposal: false, entityTypeDrift: false };`n      }`n      throw error;")),
    @('E2E: ineligible event writes registry rows', "$R/resolution/resolution.service.ts", @("    if (subject !== null && subject.status === 'subject') {`n      persistent = await (this.persistentResolver as PersistentEntityResolver).resolve(subject.subject);", "    if (subject !== null) {`n      persistent = await (this.persistentResolver as PersistentEntityResolver).resolve(subject.status === 'subject' ? subject.subject : { organizationId: event.organization_id, connectorId: event.connector_id, sourceSystem: event.source_system, sourceModel: 'event', sourceId: event.event_id, entityType: 'system', subjectName: event.source_raw });")),
    @('connector_id replaced by source_system in the exact identity', "$R/entity-registry/pg-entity-registry.ts", @("a.organization_id = `$1 AND a.connector_id = `$2 AND a.source_model", "a.organization_id = `$1 AND a.source_system = 'odoo' AND `$2::uuid IS NOT NULL AND a.source_model")),
    @('persistent result emits the proposal candidate instead of the subject', "$R/entity-registry/pg-entity-registry.ts", @("        canonicalId,`n        canonicalType: subject.entityType,", "        canonicalId: decision.band === 'proposal' ? decision.candidate.id : canonicalId,`n        canonicalType: subject.entityType,")),
    @('E2E: MANDATORY: cache hit emitted without PostgreSQL survivor validation', "$R/entity-mount/persistent-entity-resolver.ts", @("    // PostgreSQL decides", "    if (hint !== null) return { canonicalId: hint.canonicalId, canonicalType: hint.canonicalType, canonicalName: hint.canonicalName, status: 'resolved', method: 'exact', decision: 'exact_cache', proposal: 'none', reevaluation: null, supersededPendingProposal: false, entityTypeDrift: false };`n    // PostgreSQL decides")),
    @('cache confirmation ignores a changed canonical (stale id kept in cache)', "$R/entity-mount/persistent-entity-resolver.ts", @("    if (hint !== null && hint.canonicalId !== resolution.canonicalId) this.observe('entity_cache_stale_corrected');`n    try {", "    if (hint !== null) return resolution;`n    try {")),
    @('Redis error fails a healthy PostgreSQL resolution', "$R/entity-mount/persistent-entity-resolver.ts", @("      this.observe('entity_cache_unavailable');", "      throw new Error('cache unavailable');")),
    @('Redis wait unbounded (outage stalls resolution)', "$R/entity-mount/redis-entity-cache-store.ts", @("return Promise.race([operation, timeout])", "return Promise.race([operation, new Promise<T>(() => undefined)])")),
    @('E2E: publish failure swallowed (offset commits, no redelivery)', "$R/resolution/resolution.service.ts", @("    });`n`n    this.logger.log(`n      JSON.stringify({`n        msg: 'Event resolved and published',", "    }).catch(() => undefined);`n`n    this.logger.log(`n      JSON.stringify({`n        msg: 'Event resolved and published',")),
    @('replay skips the exact path (birth again on redelivery)', "$R/entity-registry/pg-entity-registry.ts", @("return hit !== null ? this.onExactHit(client, subject, nameKey, hit) : this.birth(client, subject, nameKey);", "return this.birth(client, subject, nameKey);")),
    @('evidence-change auto-link re-points the alias', "$R/entity-registry/pg-entity-registry.ts", @("    const written = await run(client, ENTITY_REGISTRY_SQL.updateDigest", "    if (decision.band === 'auto_link') await run(client, 'UPDATE public.entity_aliases SET canonical_id = `$1 WHERE organization_id = `$2 AND id = `$3', [decision.candidate.id, org, aliasId]);`n    const written = await run(client, ENTITY_REGISTRY_SQL.updateDigest")),
    @('subject digest updated before the durable decision', "$R/entity-registry/pg-entity-registry.ts", @("    const pending = await this.lockPending(client, org, aliasId);", "    const early = await run(client, ENTITY_REGISTRY_SQL.updateDigest, [digest, org, aliasId, storedDigest]);`n    invalidState(early.rowCount === 1);`n    const pending = await this.lockPending(client, org, aliasId);"), @("    const written = await run(client, ENTITY_REGISTRY_SQL.updateDigest, [digest, org, aliasId, storedDigest]);`n    invalidState(written.rowCount === 1);`n", "")),
    @('startup posture skipped (V043 / superuser accepted)', "$R/bootstrap.ts", @("    await assertRegistryDatabasePosture(pool);", "    void assertRegistryDatabasePosture;")),
    @('real-development connection default added (POSTGRES_HOST defaults to localhost)', "$R/config/resolve-env.ts", @("  const host = env.POSTGRES_HOST;", "  const host = env.POSTGRES_HOST ?? 'localhost';")),
    @('subject name logged', "$R/resolution/resolution.service.ts", @("              canonical_id: persistent?.canonicalId ?? null,", "              canonical_id: persistent?.canonicalId ?? null,`n              entity_name: persistent?.canonicalName ?? null,")),
    @('Kafka consumer reaches the mount directly', "$R/kafka/kafka.consumer.ts", @("import { ResolutionService } from '../resolution/resolution.service';", "import { ResolutionService } from '../resolution/resolution.service';`nimport '../entity-mount/persistent-entity-resolver';")),
    @('V044 modified', 'migrations/postgresql/V044__entity_registry_authority.sql', @("SET LOCAL lock_timeout = '5s';", "SET LOCAL lock_timeout = '6s';")),
    @('V045 created', '@create:migrations/postgresql/V045__mutation_probe.sql', @('', '-- mutation probe'))
)

$specExit = 1
$shaBefore = @{}
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan
    Check 'V043 is its frozen bytes' ((Sha $V043) -eq $V043Sha)
    Check 'V044 is its frozen bytes' ((Sha $V044) -eq $V044Sha)
    Check 'no V045 or later exists' (-not (Get-ChildItem -LiteralPath $Migrations -Filter 'V*.sql' | Where-Object { $_.Name -match '^V(\d+)__' -and [int]$Matches[1] -gt 44 }))
    Check 'S13-4 mounted E2E spec is present' (Test-Path -LiteralPath (Join-Path $ResolveDir $E2E))
    foreach ($port in $PgPort, $KafkaPort, $RedisPort) {
        Check "host port $port is free" (-not (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue))
    }
    foreach ($f in @(Get-ChildItem -LiteralPath (Join-Path $ResolveDir 'src') -Recurse -File) + @(Get-Item -LiteralPath $V044, (Join-Path $ResolveDir '.env.example'))) {
        $shaBefore[$f.FullName] = Sha $f.FullName
    }
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to create the disposable stack.' }
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable PostgreSQL, Kafka (KRaft, auto-create OFF) and Redis ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    & docker run -d --name $PgName --label $Label --network $Network -e "POSTGRES_USER=$Owner" -e 'POSTGRES_PASSWORD' -e "POSTGRES_DB=$Db" `
        -p "127.0.0.1:${PgPort}:5432" postgres:16-alpine 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $null
    $bytes = [byte[]]::new(16); $rng = [Security.Cryptography.RandomNumberGenerator]::Create(); try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    $ClusterId = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
    & docker run -d --name $KafkaName --label $Label --network $Network -p "127.0.0.1:${KafkaPort}:${KafkaPort}" `
        -e KAFKA_NODE_ID=1 -e KAFKA_PROCESS_ROLES=broker,controller `
        -e "KAFKA_LISTENERS=PLAINTEXT://0.0.0.0:${KafkaPort},CONTROLLER://0.0.0.0:9093" `
        -e "KAFKA_ADVERTISED_LISTENERS=PLAINTEXT://localhost:${KafkaPort}" `
        -e KAFKA_LISTENER_SECURITY_PROTOCOL_MAP=PLAINTEXT:PLAINTEXT,CONTROLLER:PLAINTEXT `
        -e KAFKA_CONTROLLER_QUORUM_VOTERS=1@localhost:9093 -e KAFKA_CONTROLLER_LISTENER_NAMES=CONTROLLER `
        -e KAFKA_INTER_BROKER_LISTENER_NAME=PLAINTEXT -e "CLUSTER_ID=$ClusterId" `
        -e KAFKA_OFFSETS_TOPIC_REPLICATION_FACTOR=1 -e KAFKA_TRANSACTION_STATE_LOG_REPLICATION_FACTOR=1 `
        -e KAFKA_TRANSACTION_STATE_LOG_MIN_ISR=1 -e KAFKA_GROUP_INITIAL_REBALANCE_DELAY_MS=0 `
        -e KAFKA_AUTO_CREATE_TOPICS_ENABLE=false confluentinc/cp-kafka:7.6.1 2>&1 | Out-Null
    & docker run -d --name $RedisName --label $Label --network $Network -p "127.0.0.1:${RedisPort}:6379" `
        redis:7-alpine redis-server --save '' --appendonly no 2>&1 | Out-Null

    $pgReady = $false
    for ($i = 0; $i -lt 90 -and -not $pgReady; $i++) { Start-Sleep -Milliseconds 1000; $pgReady = ((OwnerSql 'SELECT 1') -eq '1') }
    Check 'disposable PostgreSQL answers' $pgReady
    $kafkaReady = $false
    for ($i = 0; $i -lt 90 -and -not $kafkaReady; $i++) {
        Start-Sleep -Seconds 2
        & docker exec $KafkaName kafka-broker-api-versions --bootstrap-server "localhost:${KafkaPort}" 2>&1 | Out-Null
        $kafkaReady = ($LASTEXITCODE -eq 0)
    }
    Check 'disposable Kafka answers' $kafkaReady
    $redisReady = $false
    for ($i = 0; $i -lt 30 -and -not $redisReady; $i++) { Start-Sleep -Seconds 1; $redisReady = ((& docker exec $RedisName redis-cli ping 2>$null | Out-String).Trim() -eq 'PONG') }
    Check 'disposable Redis answers' $redisReady
    Check 'the PostgreSQL cluster is fresh (no orqentra database, no resolver role)' (((OwnerSql "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0') -and ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname = '$Role'") -eq '0'))
    $bindings = foreach ($c in $PgName, $KafkaName, $RedisName) { (& docker inspect -f '{{json .HostConfig.PortBindings}}' $c 2>&1 | Out-String) }
    Check 'every published port is bound to 127.0.0.1 only' (-not ($bindings -match '"HostIp":"(?!127\.0\.0\.1)'))
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the stack is not provably disposable.' }

    Write-Host ''
    Write-Host '=== 2. Flyway V001 -> V044 (main) and V001 -> V043 (refusal database); committed resolver bootstrap + grants ===' -ForegroundColor Cyan
    Check 'committed F2a fence-owner bootstrap' ((RunScript (Join-Path $Operator 'orqentra_event_type_fence_grants.sql')).ExitCode -eq 0)
    Check 'committed scheduler bootstrap' ((RunScript (Join-Path $Operator 'orqentra_scheduler_bootstrap.sql')).ExitCode -eq 0)
    $fw = Flyway -Target '044' -Database $Db
    Check "main database head is V044 (found $(OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success'))" (($fw -notmatch '(?m)^ERROR') -and ((OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '044'))
    Check 'committed orqentra_resolve_bootstrap.sql applied unmodified' ((RunScript (Join-Path $Operator 'orqentra_resolve_bootstrap.sql')).ExitCode -eq 0)
    $g = RunScript (Join-Path $Operator 'orqentra_resolve_grants.sql')
    Check 'committed orqentra_resolve_grants.sql applied unmodified' (($g.ExitCode -eq 0) -and ($g.Output -notmatch 'Refusing')) ($g.Output)
    Check 'per-run resolver password set inside the disposable cluster only' ((OwnerStdin "ALTER ROLE $Role PASSWORD '$RolePw';").ExitCode -eq 0)
    $null = OwnerSql "CREATE DATABASE $DbV043" 'postgres'
    $fw43 = Flyway -Target '043' -Database $DbV043
    Check "refusal database head is V043 (found $(OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success' $DbV043))" (($fw43 -notmatch '(?m)^ERROR') -and ((OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success' $DbV043) -eq '043'))

    $env:RESOLVE_MOUNT_KAFKA_BROKERS = "localhost:${KafkaPort}"
    $env:RESOLVE_MOUNT_CLUSTER_ID = $ClusterId
    $env:RESOLVE_MOUNT_REDIS_PORT = "$RedisPort"
    $env:RESOLVE_MOUNT_REDIS_CONTAINER = $RedisName
    $env:RESOLVE_MOUNT_PG_CONTAINER = $PgName
    $env:RESOLVE_MOUNT_PG_PORT = "$PgPort"
    $env:RESOLVE_MOUNT_PG_DATABASE = $Db
    $env:RESOLVE_MOUNT_PG_V043_DATABASE = $DbV043
    $env:RESOLVE_MOUNT_PG_PASSWORD = $RolePw
    $env:RESOLVE_MOUNT_PG_OWNER_PASSWORD = $OwnerPw

    Write-Host ''
    Write-Host '=== 3. Mounted resolver E2E (MODE A disabled, startup refusals, MODE B enabled) ===' -ForegroundColor Cyan
    $spec = Jest @($E2E)
    $specExit = $spec.ExitCode
    Write-Host "  $($spec.Summary)"
    Check 'mounted E2E passed' ($spec.ExitCode -eq 0)
    Check 'mounted E2E actually RAN (nothing skipped)' (($spec.Summary -match '\d+ passed') -and ($spec.Summary -notmatch 'skipped'))
    if ($spec.ExitCode -ne 0) { Write-Host $spec.Output }
    Check 'V044 still frozen after the run' ((Sha $V044) -eq $V044Sha)

    Write-Host ''
    Write-Host '=== 4. Whole orqentra-resolve suite (regression) ===' -ForegroundColor Cyan
    Reset-Fixture
    $all = Jest @()
    Write-Host "  $($all.Summary)"
    Check 'orqentra-resolve suite passed' ($all.ExitCode -eq 0)
    if ($all.ExitCode -ne 0) { Write-Host $all.Output }

    if ($MutationMatrix) {
        Write-Host ''
        Write-Host '=== 5. Mutation matrix (unit suites first; the mounted E2E only if they do not catch it) ===' -ForegroundColor Cyan
        foreach ($m in $Mutations) {
            $name = $m[0]
            $create = $m[1].StartsWith('@create:')
            $file = Join-Path $RepoRoot (($m[1] -replace '^@create:', '') -replace '/', '\')
            $original = if ($create) { $null } else { [IO.File]::ReadAllBytes($file) }
            $originalSha = if ($create) { $null } else { Sha $file }
            $text = if ($create) { '' } else { [Text.Encoding]::UTF8.GetString($original) }
            $applied = $true
            if ($create) { $text = $m[2][1] }
            else {
                for ($k = 2; $k -lt $m.Count; $k++) {
                    if (-not $text.Contains($m[$k][0])) { $applied = $false; break }
                    $text = $text.Replace($m[$k][0], $m[$k][1])
                }
            }
            if (-not $applied) { Check "mutation applies: $name" $false 'find text not present'; continue }
            try {
                [IO.File]::WriteAllText($file, $text, (New-Object Text.UTF8Encoding($false)))
                $u = Jest $UnitPaths 900
                $by = 'unit'
                $caught = (($u.ExitCode -ne 0) -and ($u.ExitCode -ne -999))
                # An `E2E:` mutation must ALSO be caught by the mounted E2E on its own, whatever the unit suites say.
                if ($name.StartsWith('E2E: ')) {
                    Reset-Fixture
                    $e = Jest @($E2E)
                    Check "caught (unit): $name" $caught
                    $by = 'mounted E2E'
                    $caught = (($e.ExitCode -ne 0) -and ($e.ExitCode -ne -999))
                } elseif (-not $caught) {
                    Reset-Fixture
                    $e = Jest @($E2E)
                    $by = 'mounted E2E'
                    $caught = (($e.ExitCode -ne 0) -and ($e.ExitCode -ne -999))
                }
                Check "caught ($by): $name" $caught
            } finally {
                if ($create) { Remove-Item -LiteralPath $file -ErrorAction SilentlyContinue } else { [IO.File]::WriteAllBytes($file, $original) }
            }
            if ($create) { Check '  ... removed' (-not (Test-Path -LiteralPath $file)) }
            else { Check '  ... restored byte-identically' ((Sha $file) -eq $originalSha) }
        }
        Reset-Fixture
        $control = Jest (@($E2E) + $UnitPaths)
        Check 'control: the unmutated suites (unit + mounted E2E) pass after the matrix' ($control.ExitCode -eq 0) $control.Summary
    }
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable containers removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Check 'disposable network removed' (-not (& docker network ls -q --filter "label=$Label" 2>$null))
    foreach ($k in $shaBefore.Keys) {
        if (-not (Test-Path -LiteralPath $k) -or ((Sha $k) -ne $shaBefore[$k])) { Check "bytes unchanged by the run: $k" $false }
    }
    Check "every source / migration file byte-identical after the run ($($shaBefore.Count) files)" $true
    Check 'no V045 left behind' (-not (Test-Path -LiteralPath (Join-Path $Migrations 'V045__mutation_probe.sql')))
    foreach ($v in $envNames + @('PGPASSWORD', 'FLYWAY_PASSWORD', 'POSTGRES_PASSWORD')) { Remove-Item "Env:$v" -ErrorAction SilentlyContinue }
    $OwnerPw = $null; $RolePw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}

exit ([int]($script:Failures -gt 0))
