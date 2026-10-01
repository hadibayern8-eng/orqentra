<#
.SYNOPSIS
    E5 end-to-end proof of the validate credential + runtime tooling (scripts/validate-db-credential.ps1,
    scripts/validate-runtime.ps1, infra/docker/docker-compose.validate-db.yml) in a DISPOSABLE compose project:
    PostgreSQL at V041, Kafka and Redis, and the E3/E4 validate image.

.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. This harness builds its OWN compose project in a temporary directory:
    every container, the network and the image carry disposable names (orqentra-e5-*-disposable,
    orqentra-validate-e5test:*), only 127.0.0.1 ports no real service uses are published, the owner and Redis
    passwords are generated per run, and every DPAPI store is a temporary directory - the operator's
    $HOME\.orqentra-pg-validate.xml is never read or written (its fingerprint is compared before and after).
    No real-development credential, container, database or image is used.

    The tools are the REAL committed tools, pointed at the disposable project through their ordinary
    parameters (-ComposeDir/-EnvFile/-PostgresContainer/-StoreDir/-ValidateUrl). The overlay used is a
    byte-identical copy of the committed one (the runtime tool verifies its reviewed digest).

    PROVES:
      A. provision-role creates the exact role, applies the committed E1 grant script, and an INDEPENDENT scram
         login over the container's network address works; a wrong password fails; loopback (trusted) would
         have accepted a wrong password - the reason no proof uses it
      B. status -IncludeDatabase reports consistent; verify-role passes; rotate-password: new works, old refused,
         grants and attributes unchanged
      P. the GENUINE pre-E3 validate image (built from a temporary detached worktree of f699bfd^) runs without
         a contract database; snapshot records it as :pre-e3, and a second snapshot is refused
      C. the E3/E4 validate image WITHOUT the overlay refuses to start (no database configuration) and never
         becomes ready
      D. activate REFUSES while the role's posture is drifted (nothing recreated)
      E. activate succeeds: /health/ready ready with contract_database_verified; the container records
         POSTGRES_USER=orqentra_validate
      F. a DECLARED event reaches orqentra.pipeline.validated; an UNDECLARED one reaches orqentra.dlq.pipeline
         as CONNECTOR_UNKNOWN_EVENT_TYPE / event_type_contract
      G. status is read-only and secret-free; no password appears in any tool output, container log or the
         PostgreSQL server log
      H. rollback needs -ConfirmRollbackToPreE3Image; with it, the container runs the pre-E3 image of record
         with no database credential; the role and its stored credential are untouched
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')

$RunId     = [guid]::NewGuid().ToString('N').Substring(0, 10)
$Label     = 'orqentra.harness=validate-runtime-e5'
$Work      = Join-Path ([IO.Path]::GetTempPath()) "orq-e5-validate-runtime-$RunId"
$Proj      = Join-Path $Work 'compose'
$Store     = Join-Path $Work 'dpapi-store'
$PgC       = 'orqentra-e5-postgres-disposable'
$KafkaC    = 'orqentra-e5-kafka-disposable'
$RedisC    = 'orqentra-e5-redis-disposable'
$ValidateC = 'orqentra-e5-validate-disposable'
$Image     = 'orqentra-validate-e5test:local'
$KafkaPort = 59099
$ValPort   = 3392
$Owner     = 'orqentra_dev'
$Role      = 'orqentra_validate'
$CredTool  = Join-Path $PSScriptRoot 'validate-db-credential.ps1'
$RtTool    = Join-Path $PSScriptRoot 'validate-runtime.ps1'
$Overlay   = Join-Path $RepoRoot 'infra\docker\docker-compose.validate-db.yml'
$InitDir   = (Join-Path $RepoRoot 'infra\docker\postgres\init') -replace '\\', '/'
$RealStore = Join-Path $env:USERPROFILE '.orqentra-pg-validate.xml'
# The genuine pre-E3 build: the parent of the commit that mounted enforcement in validate.
$PreE3Rev  = 'f699bfd789293752501fea494cd4eba6b4f0ad18^'
$PreE3Tree = Join-Path $Work 'pre-e3-tree'
$OrgA = 'e5a10000-0000-4000-8000-0000000000a1'; $ConnA = 'e5a1c000-0000-4000-8000-0000000000a1'
$OrgB = 'e5b20000-0000-4000-8000-0000000000b2'; $ConnB = 'e5b2c000-0000-4000-8000-0000000000b1'

foreach ($n in $PgC, $KafkaC, $RedisC, $ValidateC) { if ($n -notmatch '-disposable$' -or $n -in 'orqentra-postgres', 'orqentra-kafka', 'orqentra-redis', 'orqentra-validate') { throw 'Refusing to run: a container name is not unmistakably disposable.' } }
if ($Image -like 'orqentra-validate:*' -or $KafkaPort -in 9092, 29092 -or $ValPort -eq 3002) { throw 'Refusing to run: an image or port could collide with real development.' }

$script:Failures = 0; $script:Checks = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else { Write-Host "  FAIL  $Name" -ForegroundColor Red; if ($Detail) { Write-Host "        $Detail" -ForegroundColor DarkGray }; $script:Failures++ }
}

$OwnerPw = 'owner-' + [guid]::NewGuid().ToString('N')
$RedisPw = 'redis-' + [guid]::NewGuid().ToString('N')
$AllOutput = New-Object System.Text.StringBuilder
function Note { param([string]$Text) [void]$AllOutput.AppendLine($Text); return $Text }

function Compose {
    param([string[]]$ComposeArgs)
    $a = @('compose', '--env-file', (Join-Path $Proj '.env'), '-f', 'docker-compose.yml') + $ComposeArgs
    return Invoke-NativeWithStdin -FilePath 'docker' -ArgumentList $a -WorkingDirectory $Proj
}
function OwnerSql {
    param([string]$Sql)
    $r = Invoke-NativeWithStdin -FilePath 'docker' -ArgumentList @('exec', '-i', '-e', 'PGPASSWORD', $PgC, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', 'orqentra', '-v', 'ON_ERROR_STOP=1', '-X', '-q', '-At', '-f', '-') `
            -Environment @{ PGPASSWORD = $OwnerPw } -StdinBytes ([Text.Encoding]::UTF8.GetBytes($Sql))
    return [pscustomobject]@{ Out = $r.StdOut.Trim(); Err = $r.StdErr; Exit = $r.ExitCode }
}
# A login as the runtime role, independent of the tools. -Loopback demonstrates the trust trap only.
function RoleLogin {
    param([string]$Password, [string]$Sql = 'SELECT session_user', [switch]$Loopback)
    $target = if ($Loopback) { @('psql', '-h', '127.0.0.1') } else { @('sh', '-c', 'exec psql -h "$(hostname -i | cut -d '' '' -f 1)" "$@"', 'psql') }
    $r = Invoke-NativeWithStdin -FilePath 'docker' -ArgumentList (@('exec', '-i', '-e', 'PGPASSWORD', $PgC) + $target + @('-U', $Role, '-d', 'orqentra', '-v', 'ON_ERROR_STOP=1', '-X', '-q', '-At', '-f', '-')) `
            -Environment @{ PGPASSWORD = $Password } -StdinBytes ([Text.Encoding]::UTF8.GetBytes("$Sql;`n"))
    return [pscustomobject]@{ Out = $r.StdOut.Trim(); Exit = $r.ExitCode }
}
function Cred {
    param([string[]]$ToolArgs)
    $a = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $CredTool) + $ToolArgs + @('-StoreDir', $Store, '-PostgresContainer', $PgC, '-OwnerUser', $Owner, '-Database', 'orqentra')
    $r = Invoke-NativeWithStdin -FilePath 'powershell.exe' -ArgumentList $a -Environment @{ PGPASSWORD = $OwnerPw }
    $out = Note ($r.StdOut + $r.StdErr)
    return [pscustomobject]@{ Out = $out; Exit = $r.ExitCode }
}
function Rt {
    param([string[]]$ToolArgs)
    # No PGPASSWORD here: the runtime tool refuses one in its environment and reads the owner password from
    # the compose env file for its verify-role child only.
    $a = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $RtTool) + $ToolArgs + @(
           '-ComposeDir', $Proj, '-EnvFile', (Join-Path $Proj '.env'), '-StoreDir', $Store, '-PostgresContainer', $PgC,
           '-OwnerUser', $Owner, '-Database', 'orqentra', '-ValidateUrl', "http://127.0.0.1:$ValPort", '-HealthTimeoutSeconds', '240')
    $r = Invoke-NativeWithStdin -FilePath 'powershell.exe' -ArgumentList $a
    $out = Note ($r.StdOut + $r.StdErr)
    return [pscustomobject]@{ Out = $out; Exit = $r.ExitCode }
}
function Read-Stored {
    $o = Import-Clixml -LiteralPath (Join-Path $Store '.orqentra-pg-validate.xml')
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($o.Password)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
}
function Get-Ready {
    try { return (Invoke-WebRequest -Uri "http://127.0.0.1:$ValPort/health/ready" -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop).Content | ConvertFrom-Json }
    catch { return $null }
}
function Remove-Disposable {
    if (Test-Path (Join-Path $Proj 'docker-compose.yml')) { $null = Compose @('down', '-v', '--remove-orphans', '--timeout', '5') }
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    foreach ($img in $Image, ($Image -replace ':local$', ':pre-e3')) { & docker image rm -f $img 2>&1 | Out-Null }
    if (Test-Path -LiteralPath $PreE3Tree) { & git -C $RepoRoot worktree remove --force $PreE3Tree 2>&1 | Out-Null }
    & git -C $RepoRoot worktree prune 2>&1 | Out-Null
}

$realBefore = if (Test-Path -LiteralPath $RealStore) { (Get-FileHash -LiteralPath $RealStore).Hash } else { 'absent' }
$pw1 = $null; $pw2 = $null
try {
    Write-Host ''
    Write-Host '=== 0. Disposable compose project ===' -ForegroundColor Cyan
    foreach ($p in $KafkaPort, $ValPort) { Check "host port $p is free" (-not (Get-NetTCPConnection -LocalPort $p -State Listen -ErrorAction SilentlyContinue)) }
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    New-Item -ItemType Directory -Path $Proj, $Store -Force | Out-Null
    $repo = $RepoRoot -replace '\\', '/'
    @"
# DISPOSABLE E5 harness project - generated per run, never committed.
services:
  postgres:
    image: postgres:16-alpine
    container_name: $PgC
    labels: { orqentra.harness: validate-runtime-e5 }
    environment:
      POSTGRES_DB: orqentra
      POSTGRES_USER: `${POSTGRES_USER:?}
      POSTGRES_PASSWORD: `${POSTGRES_PASSWORD:?}
    volumes:
      - "${InitDir}:/docker-entrypoint-initdb.d:ro"
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U $Owner -d orqentra"]
      interval: 3s
      retries: 40
  kafka:
    image: confluentinc/cp-kafka:7.6.1
    container_name: $KafkaC
    labels: { orqentra.harness: validate-runtime-e5 }
    ports: ["127.0.0.1:${KafkaPort}:${KafkaPort}"]
    environment:
      KAFKA_NODE_ID: 1
      KAFKA_PROCESS_ROLES: broker,controller
      KAFKA_LISTENERS: INTERNAL://0.0.0.0:9092,EXTERNAL://0.0.0.0:${KafkaPort},CONTROLLER://0.0.0.0:9093
      KAFKA_ADVERTISED_LISTENERS: INTERNAL://kafka:9092,EXTERNAL://localhost:${KafkaPort}
      KAFKA_LISTENER_SECURITY_PROTOCOL_MAP: INTERNAL:PLAINTEXT,EXTERNAL:PLAINTEXT,CONTROLLER:PLAINTEXT
      KAFKA_INTER_BROKER_LISTENER_NAME: INTERNAL
      KAFKA_CONTROLLER_QUORUM_VOTERS: 1@localhost:9093
      KAFKA_CONTROLLER_LISTENER_NAMES: CONTROLLER
      CLUSTER_ID: MkU3OEVBNTcwNTJENDM2Qk
      KAFKA_OFFSETS_TOPIC_REPLICATION_FACTOR: 1
      KAFKA_TRANSACTION_STATE_LOG_REPLICATION_FACTOR: 1
      KAFKA_TRANSACTION_STATE_LOG_MIN_ISR: 1
      KAFKA_GROUP_INITIAL_REBALANCE_DELAY_MS: 0
      KAFKA_AUTO_CREATE_TOPICS_ENABLE: "false"
    healthcheck:
      test: ["CMD-SHELL", "kafka-broker-api-versions --bootstrap-server localhost:9092 >/dev/null 2>&1"]
      interval: 5s
      retries: 40
  redis:
    image: redis:7-alpine
    container_name: $RedisC
    labels: { orqentra.harness: validate-runtime-e5 }
    command: ["redis-server", "--requirepass", "`${REDIS_PASSWORD:?}", "--save", ""]
    healthcheck:
      test: ["CMD-SHELL", "redis-cli -a \"`$`$REDIS_PASSWORD\" ping | grep PONG"]
      interval: 3s
      retries: 40
    environment:
      REDIS_PASSWORD: `${REDIS_PASSWORD:?}
  orqentra-validate:
    build:
      context: $repo
      dockerfile: infra/docker/Dockerfile.pipeline-service
      args: { SERVICE_NAME: orqentra-validate }
    image: $Image
    container_name: $ValidateC
    labels: { orqentra.harness: validate-runtime-e5 }
    restart: "no"
    depends_on:
      kafka: { condition: service_healthy }
      redis: { condition: service_healthy }
    environment:
      PORT: 3002
      NODE_ENV: development
      LOG_LEVEL: info
      KAFKA_BROKERS: kafka:9092
      KAFKA_CLIENT_ID: orqentra-validate
      KAFKA_CONSUMER_GROUP: orqentra-validate-e5test
      KAFKA_RAW_EVENTS_TOPIC_PREFIX: orqentra.raw.events
      KAFKA_VALIDATED_TOPIC: orqentra.pipeline.validated
      KAFKA_DLQ_TOPIC: orqentra.dlq.pipeline
      REDIS_HOST: redis
      REDIS_PORT: 6379
      REDIS_PASSWORD: `${REDIS_PASSWORD:?}
      LATE_ARRIVAL_THRESHOLD_SEC: 300
      DEDUP_TTL_SEC: 3600
    ports: ["127.0.0.1:${ValPort}:3002"]
"@ | ForEach-Object { [IO.File]::WriteAllText((Join-Path $Proj 'docker-compose.yml'), $_, (New-Object Text.UTF8Encoding($false))) }
    # BOM-less: Windows PowerShell's -Encoding utf8 writes a BOM, which would corrupt the first .env key.
    [IO.File]::WriteAllText((Join-Path $Proj '.env'), "POSTGRES_USER=$Owner`nPOSTGRES_PASSWORD=$OwnerPw`nREDIS_PASSWORD=$RedisPw`n", (New-Object Text.UTF8Encoding($false)))
    Copy-Item -LiteralPath $Overlay -Destination (Join-Path $Proj 'docker-compose.validate-db.yml')
    Check 'the overlay copy is byte-identical to the committed overlay' ((Get-FileHash $Overlay).Hash -eq (Get-FileHash (Join-Path $Proj 'docker-compose.validate-db.yml')).Hash)

    $up = Compose @('up', '-d', '--wait', 'postgres', 'kafka', 'redis')
    Check 'disposable postgres, kafka and redis are up and healthy' ($up.ExitCode -eq 0) ($up.StdErr -split "`n" | Select-Object -Last 3)
    Check 'the cluster is fresh: no orqentra_validate role exists' ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname LIKE 'orqentra_validate%';").Out -eq '0')
    $net = ((& docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{end}}' $PgC) | Out-String).Trim()
    $env:FLYWAY_PASSWORD = $OwnerPw
    $fw = & docker run --rm -e FLYWAY_PASSWORD --network $net -v "$RepoRoot\migrations\postgresql:/flyway/sql:ro" flyway/flyway:10 `
        "-url=jdbc:postgresql://postgres:5432/orqentra" "-user=$Owner" '-connectRetries=10' '-target=041' 'migrate' 2>&1 | Out-String
    Remove-Item Env:FLYWAY_PASSWORD
    Check 'Flyway V001 -> V041 applied' ($fw -notmatch '(?m)^ERROR' -and (OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success;').Out -eq '041')
    $seed = OwnerSql @"
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgA','E5 Org A','e5-org-a','eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgB','E5 Org B','e5-org-b','eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions, enabled) VALUES
  ('$ConnA','$OrgA','erp','odoo','vault://validate-e5-harness/a1','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), true),
  ('$ConnB','$OrgB','erp','odoo','vault://validate-e5-harness/b1','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), true);
"@
    Check 'two-tenant fixture seeded' ($seed.Exit -eq 0) $seed.Err
    foreach ($t in 'orqentra.raw.events.erp', 'orqentra.pipeline.validated', 'orqentra.dlq.pipeline') {
        & docker exec $KafkaC kafka-topics --bootstrap-server localhost:9092 --create --if-not-exists --topic $t --partitions 1 --replication-factor 1 2>&1 | Out-Null
    }

    Write-Host ''
    Write-Host '=== A. provision-role (the real tool, disposable target, temp DPAPI store) ===' -ForegroundColor Cyan
    $a = Cred @('-Action', 'provision-role')
    Check 'provision-role succeeds' ($a.Exit -eq 0) (($a.Out -split "`n") | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1)
    Check 'the committed E1 grant script was applied unmodified' ($a.Out -match 'committed E1 grant script applied unmodified')
    $pw1 = Read-Stored
    $posture = (OwnerSql "SELECT rolcanlogin::text||rolsuper::text||rolcreatedb::text||rolcreaterole::text||rolreplication::text||rolbypassrls::text||rolinherit::text FROM pg_roles WHERE rolname='$Role';").Out
    Check "catalog posture exact (found $posture)" ($posture -eq 'truefalsefalsefalsefalsefalsefalse')
    $cols = (OwnerSql "SELECT string_agg(column_name||':'||privilege_type, ',' ORDER BY column_name) FROM information_schema.column_privileges WHERE grantee='$Role';").Out
    Check "catalog: exactly the four E1 column SELECTs ($cols)" ($cols -eq 'event_type_definitions:SELECT,id:SELECT,organization_id:SELECT,source_system:SELECT')
    Check 'catalog: no table-level grant' ((OwnerSql "SELECT count(*) FROM information_schema.role_table_grants WHERE grantee='$Role';").Out -eq '0')
    $direct = RoleLogin $pw1 "SELECT session_user||'|'||current_user||'|'||(SELECT count(id) FROM connectors)"
    Check 'INDEPENDENT scram login: session_user = current_user = orqentra_validate; zero rows without tenant context' ($direct.Exit -eq 0 -and $direct.Out -eq "$Role|$Role|0") $direct.Out
    $wrong = 'wrong-' + [guid]::NewGuid().ToString('N')
    Check 'a WRONG password is refused over the network (scram)' ((RoleLogin $wrong).Exit -ne 0)
    Check 'CONTROL: over loopback the image TRUSTS any password (why no proof may use it)' ((RoleLogin $wrong -Loopback).Exit -eq 0)
    Check 'forbidden column refused for the role' ((RoleLogin $pw1 'SELECT credential_ref FROM connectors LIMIT 0').Exit -ne 0)
    Check 'write refused for the role' ((RoleLogin $pw1 'DELETE FROM connectors WHERE false').Exit -ne 0)

    Write-Host ''
    Write-Host '=== B. status / verify-role / rotate-password ===' -ForegroundColor Cyan
    Check 'status -IncludeDatabase: consistent' ((Cred @('-Action', 'status', '-IncludeDatabase')).Out -match 'state\s+: consistent')
    Check 'verify-role passes' ((Cred @('-Action', 'verify-role')).Exit -eq 0)
    $g = Cred @('-Action', 'rotate-password')
    $pw2 = Read-Stored
    Check 'rotate-password succeeds' ($g.Exit -eq 0)
    Check 'the stored password changed' ($pw2 -ne $pw1)
    Check 'the NEW password authenticates (scram)' ((RoleLogin $pw2).Exit -eq 0)
    Check 'the OLD password is refused' ((RoleLogin $pw1).Exit -ne 0)
    Check 'grants unchanged by rotation' ((OwnerSql "SELECT string_agg(column_name||':'||privilege_type, ',' ORDER BY column_name) FROM information_schema.column_privileges WHERE grantee='$Role';").Out -eq $cols)
    Check 'no pending rotation artifact left' (-not (Test-Path (Join-Path $Store '.orqentra-pg-validate.xml.pending')))

    Write-Host ''
    Write-Host '=== P. the genuine PRE-E3 image runs, and is snapshotted as the rollback target ===' -ForegroundColor Cyan
    $wt = Invoke-NativeWithStdin -FilePath 'git' -ArgumentList @('-C', $RepoRoot, 'worktree', 'add', '--detach', $PreE3Tree, $PreE3Rev)
    Check 'pre-E3 source checked out (detached worktree, temporary)' ($wt.ExitCode -eq 0) $wt.StdErr
    $pb = Invoke-NativeWithStdin -FilePath 'docker' -ArgumentList @('build', '-q', '-f', (Join-Path $PreE3Tree 'infra\docker\Dockerfile.pipeline-service'),
            '--build-arg', 'SERVICE_NAME=orqentra-validate', '--label', $Label, '-t', $Image, $PreE3Tree)
    Check 'pre-E3 validate image built' ($pb.ExitCode -eq 0) (($pb.StdErr -split "`n") | Select-Object -Last 3)
    $pu = Compose @('up', '-d', '--no-build', '--no-deps', 'orqentra-validate')
    Check 'pre-E3 container started WITHOUT the overlay' ($pu.ExitCode -eq 0) (($pu.StdErr -split "`n") | Select-Object -Last 3)
    $live = $false
    for ($i = 0; $i -lt 90 -and -not $live; $i++) {
        Start-Sleep -Seconds 2
        try { $live = ((Invoke-WebRequest -Uri "http://127.0.0.1:$ValPort/health" -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop).StatusCode -eq 200) } catch { }
    }
    Check 'the pre-E3 validate is live with no contract database (it does not enforce)' $live
    $snap = Rt @('-Action', 'snapshot')
    Check 'snapshot tags the genuine pre-E3 image as :pre-e3' ($snap.Exit -eq 0 -and $snap.Out -match 'orqentra-validate-e5test:pre-e3')
    $PreE3Id = ((& docker image inspect -f '{{.Id}}' ($Image -replace ':local$', ':pre-e3')) | Out-String).Trim()
    $snap2 = Rt @('-Action', 'snapshot')
    Check 'a second snapshot is refused (the pre-E3 image of record is never overwritten)' ($snap2.Exit -ne 0 -and $snap2.Out -match 'never overwritten')

    Write-Host ''
    Write-Host '=== C. the enforcing image WITHOUT the overlay refuses to start ===' -ForegroundColor Cyan
    $bare = Compose @('up', '-d', '--build', '--no-deps', 'orqentra-validate')
    Check 'image built and container created without the overlay' ($bare.ExitCode -eq 0) (($bare.StdErr -split "`n") | Select-Object -Last 3)
    $state = ''
    for ($i = 0; $i -lt 60 -and $state -ne 'exited'; $i++) { Start-Sleep -Seconds 2; $state = ((& docker inspect -f '{{.State.Status}}' $ValidateC) | Out-String).Trim() }
    Check "without database configuration the container EXITS (found $state)" ($state -eq 'exited')
    $logs = (& docker logs $ValidateC 2>&1 | Out-String)
    Check 'it names the missing configuration (fail closed, no permissive mode)' ($logs -match 'configuration is missing or invalid: POSTGRES_HOST')
    Check 'it never reported ready' ($null -eq (Get-Ready))

    Write-Host ''
    Write-Host '=== D. activate REFUSES a drifted posture ===' -ForegroundColor Cyan
    $null = OwnerSql "GRANT SELECT (credential_ref) ON connectors TO $Role;"
    $d = Rt @('-Action', 'activate')
    Check 'activate refuses while the role has a forbidden column' ($d.Exit -ne 0 -and $d.Out -match 'did not verify')
    Check 'nothing was recreated (the container is still the exited, non-enforcing one)' (((& docker inspect -f '{{.State.Status}}' $ValidateC) | Out-String).Trim() -eq 'exited')
    $null = OwnerSql "REVOKE SELECT (credential_ref) ON connectors FROM $Role;"

    Write-Host ''
    Write-Host '=== E. activate (the real runtime tool) ===' -ForegroundColor Cyan
    $e = Rt @('-Action', 'activate')
    Check 'activate succeeds' ($e.Exit -eq 0) (($e.Out -split "`n") | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1)
    $ready = Get-Ready
    Check '/health/ready: ready with a VERIFIED contract database' ($ready -and $ready.ready -eq $true -and $ready.contract_database_verified -eq $true)
    $envLines = ((& docker inspect -f '{{range .Config.Env}}{{println .}}{{end}}' $ValidateC) | Out-String) -split "`r?`n"
    $roleLine = @($envLines | Where-Object { $_ -like 'POSTGRES_USER=*' })
    Check 'the container records POSTGRES_USER=orqentra_validate' ($roleLine.Count -eq 1 -and $roleLine[0] -eq "POSTGRES_USER=$Role")
    Check 'the container holds the ROTATED validate password (inspected in memory, never printed)' (@($envLines | Where-Object { $_ -ceq "POSTGRES_PASSWORD=$pw2" }).Count -eq 1)
    Check 'the container holds no owner password' (@($envLines | Where-Object { $_ -match [regex]::Escape($OwnerPw) }).Count -eq 0)
    $envLines = $null

    Write-Host ''
    Write-Host '=== F. a declared event passes; an undeclared one is refused to the canonical DLQ ===' -ForegroundColor Cyan
    $driver = Join-Path $Work 'driver.js'
    @"
const { Kafka } = require('node:module').createRequire(process.cwd() + '/package.json')('kafkajs');
const { randomUUID } = require('node:crypto');
const kafka = new Kafka({ clientId: 'e5-driver', brokers: ['localhost:$KafkaPort'], logCreator: () => () => {} });
const ev = (type) => ({
  event_id: randomUUID(), source_idempotency_key: 'e5-' + randomUUID(), processing_time: new Date().toISOString(), arrival_lag_sec: 1,
  organization_id: '$OrgA', connector_id: '$ConnA', event_time: new Date().toISOString(), source_category: 'erp',
  source_system: 'odoo', source_raw: 'sale.order,1', payload: { _source_event_type: type } });
const headers = () => ({ schema_version: '1', organization_id: '$OrgA', request_id: randomUUID(), service_name: 'orqentra-ingest', produced_at: new Date().toISOString() });
(async () => {
  const producer = kafka.producer(); await producer.connect();
  const seen = { validated: new Map(), dlq: new Map() };
  const consumer = kafka.consumer({ groupId: 'e5-observer-' + randomUUID() }); await consumer.connect();
  await consumer.subscribe({ topics: ['orqentra.pipeline.validated', 'orqentra.dlq.pipeline'], fromBeginning: true });
  await consumer.run({ eachMessage: async ({ topic, message }) => {
    const v = JSON.parse(message.value.toString());
    if (topic === 'orqentra.pipeline.validated') seen.validated.set(v.event_id, v); else seen.dlq.set(v.source_event_id, v);
  } });
  const send = async (e) => producer.send({ topic: 'orqentra.raw.events.erp', messages: [{ key: e.organization_id + ':' + e.connector_id, value: JSON.stringify(e), headers: headers() }] });
  // The consumer joins with fromBeginning:false: keep producing declared events until one is validated.
  let declared = null; const deadline = Date.now() + 150000;
  while (!declared && Date.now() < deadline) {
    const e = ev('sale_order_created'); await send(e);
    const until = Date.now() + 8000;
    while (Date.now() < until && !seen.validated.has(e.event_id)) await new Promise((r) => setTimeout(r, 250));
    if (seen.validated.has(e.event_id)) declared = e;
  }
  const u = ev('purchase_order_created'); await send(u);
  const until = Date.now() + 60000;
  while (Date.now() < until && !seen.dlq.has(u.event_id)) await new Promise((r) => setTimeout(r, 250));
  const d = seen.dlq.get(u.event_id);
  console.log(JSON.stringify({ declaredValidated: !!declared, undeclaredValidated: seen.validated.has(u.event_id),
    dlq: d ? { failure_reason: d.failure_reason, failure_detail_code: d.failure_detail_code, refused_by: d.refused_by, organization_id: d.organization_id } : null }));
  await consumer.disconnect(); await producer.disconnect();
})().catch((e) => { console.log(JSON.stringify({ error: String(e && e.name) })); process.exit(1); });
"@ | ForEach-Object { [IO.File]::WriteAllText($driver, $_, (New-Object Text.UTF8Encoding($false))) }
    Push-Location (Join-Path $RepoRoot 'services\orqentra-validate')
    try { $res = (& node $driver 2>&1 | Out-String) } finally { Pop-Location }
    $j = $null; try { $j = (($res -split "`r?`n") | Where-Object { $_ -match '^\{' } | Select-Object -Last 1) | ConvertFrom-Json } catch { }
    Check 'a DECLARED event reached orqentra.pipeline.validated' ($j -and $j.declaredValidated -eq $true) $res
    Check 'the UNDECLARED event was never validated' ($j -and $j.undeclaredValidated -eq $false)
    Check 'the UNDECLARED event reached the canonical DLQ: CONNECTOR_UNKNOWN_EVENT_TYPE / event_type_contract by orqentra-validate' (
        $j -and $j.dlq -and $j.dlq.failure_reason -eq 'CONNECTOR_UNKNOWN_EVENT_TYPE' -and $j.dlq.failure_detail_code -eq 'event_type_contract' -and $j.dlq.refused_by -eq 'orqentra-validate' -and $j.dlq.organization_id -eq $OrgA)

    Write-Host ''
    Write-Host '=== G. status is read-only; no secret anywhere ===' -ForegroundColor Cyan
    $idBefore = ((& docker inspect -f '{{.Id}} {{.State.StartedAt}}' $ValidateC) | Out-String).Trim()
    $st = Rt @('-Action', 'status')
    Check 'status reports the role, an active overlay and readiness' ($st.Exit -eq 0 -and $st.Out -match 'database role\s+: orqentra_validate' -and $st.Out -match 'contract-db overlay\s+: active' -and $st.Out -match 'ready=True contract_database_verified=True')
    Check 'status did not recreate or restart the container' (((& docker inspect -f '{{.Id}} {{.State.StartedAt}}' $ValidateC) | Out-String).Trim() -eq $idBefore)
    $text = $AllOutput.ToString()
    Check 'no password (either validate password, the owner or Redis) in ANY tool output' ($text -notmatch [regex]::Escape($pw1) -and $text -notmatch [regex]::Escape($pw2) -and $text -notmatch [regex]::Escape($OwnerPw) -and $text -notmatch [regex]::Escape($RedisPw))
    $vlog = (& docker logs $ValidateC 2>&1 | Out-String)
    Check 'no password in the validate container log' ($vlog -notmatch [regex]::Escape($pw2) -and $vlog -notmatch [regex]::Escape($pw1))
    $plog = (& docker logs $PgC 2>&1 | Out-String)
    Check 'no password literal reached the PostgreSQL server log' ($plog -notmatch [regex]::Escape($pw1) -and $plog -notmatch [regex]::Escape($pw2))

    Write-Host ''
    Write-Host '=== H. rollback restores the previous IMAGE (disposable only) ===' -ForegroundColor Cyan
    $r0 = Rt @('-Action', 'rollback')
    Check 'rollback without -ConfirmRollbackToPreE3Image is refused' ($r0.Exit -ne 0 -and $r0.Out -match 'ConfirmRollbackToPreE3Image')
    Check 'the refused rollback left the enforcing container running' ((Get-Ready).contract_database_verified -eq $true)
    $r1 = Rt @('-Action', 'rollback', '-ConfirmRollbackToPreE3Image')
    Check 'rollback succeeds' ($r1.Exit -eq 0) (($r1.Out -split "`n") | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1)
    Check 'the container now runs the pre-E3 image of record' (((& docker inspect -f '{{.Image}}' $ValidateC) | Out-String).Trim() -eq $PreE3Id)
    $envLines = ((& docker inspect -f '{{range .Config.Env}}{{println .}}{{end}}' $ValidateC) | Out-String) -split "`r?`n"
    Check 'the restored container holds no validate credential and no database role' (@($envLines | Where-Object { $_ -like 'POSTGRES_*' }).Count -eq 0)
    $envLines = $null
    Check 'the role and its credential are untouched by rollback (status consistent)' ((Cred @('-Action', 'status', '-IncludeDatabase')).Out -match 'state\s+: consistent')
    $text = $AllOutput.ToString()
    Check 'no password in rollback output' ($text -notmatch [regex]::Escape($pw2) -and $text -notmatch [regex]::Escape($OwnerPw))
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable containers removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Check 'disposable images removed' (-not ((& docker images -q $Image 2>$null) -or (& docker images -q ($Image -replace ':local$', ':pre-e3') 2>$null)))
    Check 'the temporary pre-E3 worktree was removed' (-not ((& git -C $RepoRoot worktree list --porcelain) -match [regex]::Escape(($PreE3Tree -replace '\\', '/'))))
    Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
    $realAfter = if (Test-Path -LiteralPath $RealStore) { (Get-FileHash -LiteralPath $RealStore).Hash } else { 'absent' }
    Check "the operator's real DPAPI store was never created or changed ($realAfter)" ($realAfter -eq $realBefore)
    $OwnerPw = $null; $RedisPw = $null; $pw1 = $null; $pw2 = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
