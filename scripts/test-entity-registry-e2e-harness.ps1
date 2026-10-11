<#
.SYNOPSIS
    Build Order Step 13, S13-8 - DISPOSABLE cross-service E2E of the entity registry: S13-1 Odoo mapper output -> real
    Kafka -> the REAL persistent orqentra-resolve container (activated by the real S13-5 tools) -> PostgreSQL at the
    frozen V044 -> the REAL orqentra-api process as orqentra_api -> the REAL dashboard in Chromium -> approve / reject ->
    the resolver after the merge.

.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. One per-run docker compose project in a temporary directory (postgres:16, a
    KRaft cp-kafka broker with topic auto-creation OFF, redis:7 with a per-run password, and the resolver image built as
    orqentra-resolve-s138test:local), every container `-disposable`, every published port bound to 127.0.0.1 on a port no
    real service uses. The operator's credential stores and the live containers are only FINGERPRINTED (read-only)
    before and after and must be byte-identical; no `$HOME\.orqentra-pg-resolve.xml` may exist before or after.

    WHAT IS REAL
      * PostgreSQL: the committed fence + scheduler bootstraps, Flyway V001 -> V044 (V044 unmodified) and a second
        V001 -> V043 database for the refusal; orqentra_api created exactly as the operator step + the committed
        orqentra_api_grants.sql; the committed orqentra_resolve bootstrap + grants. FORCE RLS retained.
      * Resolver: the real image, provisioned with scripts/resolve-db-credential.ps1 into a TEMPORARY store and activated
        ONLY by scripts/resolve-runtime.ps1 -Action activate (the reviewed overlay). Credential presence alone is proved
        to leave it legacy; a V043-only database is proved to be refused.
      * API: the real OrqentraApi build as a child process, Production environment, ConnectionStrings as the literal
        orqentra_api, JWT validation against a PER-RUN RSA public key (the private half signs test principals); every
        dependency the entity routes do not use points at an address that reaches nothing.
      * Browser: apps/web-dashboard/e2e (Playwright / Chromium, isolated Vite on 5197). Entity routes are FORWARDED to the
        real API, never mocked; unknown network fails the test.

    PROVES: the S13-8 groups G1 ... G8 (apps/web-dashboard/e2e/entity-registry.e2e.pw.ts) + the tablet check, the S13-1
    fixture parity test, the static cross-slice guard, the role / identity / refusal checks below, the runner contract,
    the cleanup self-test, and the isolation snapshot. -MutationMatrix then proves each check non-vacuous: a catch needs a
    KNOWN non-zero exit AND the mutation's named target failing; every file is restored byte-identically.

    -Groups 'G1|G3' runs a subset (no exact final-state assertion). -MutationFilter narrows the matrix.
    -Hold (debugging only): after the stack is up, writes its coordinates to <temp root>\s138-env.json and waits (at most
    4 h) until <temp root>elease exists, so the e2e suite can be re-run by hand; the file goes with the temp root.
#>
[CmdletBinding()]
param([switch]$MutationMatrix, [string]$MutationFilter, [string]$Groups, [switch]$Hold)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')
. (Join-Path $PSScriptRoot 'lib\bounded-process.ps1')
$StackLib = Join-Path $PSScriptRoot 'test-support\entity-e2e-stack.ps1'
. $StackLib

$script:RunId    = [guid]::NewGuid().ToString('N').Substring(0, 10)
$script:Label    = 'orqentra.harness=entity-e2e'
$script:Work     = Join-Path ([IO.Path]::GetTempPath()) "orq-s138-$($script:RunId)"
$script:Proj     = Join-Path $script:Work "s138$($script:RunId)"
$script:Store    = Join-Path $script:Work 'dpapi-store'
$script:ApiOut   = Join-Path $script:Work 'api'
$script:JwtDir   = Join-Path $script:Work 'jwt'
$script:JwtPublic = Join-Path $script:JwtDir 'public.pem'
$script:JwtPrivate = Join-Path $script:JwtDir 'private.pem'
$script:JwtIssuer = "orqentra-iam-s138-$($script:RunId)"
$script:PgC      = 'orqentra-s138-postgres-disposable'
$script:KafkaC   = 'orqentra-s138-kafka-disposable'
$script:RedisC   = 'orqentra-s138-redis-disposable'
$script:ResolveC = 'orqentra-s138-resolve-disposable'
$script:Image    = 'orqentra-resolve-s138test:local'
$script:PgPort   = 55447
$script:KafkaPort = 59197
$script:RedisPort = 56387
$script:ResolvePort = 3398
$script:ApiPort  = 55482
$script:FrontendPort = 5197
$script:Owner    = 'orqentra_dev'
$script:Db       = 'orqentra_s138_test'
$script:DbV043   = 'orqentra_s138_v043_test'
$script:CredTool = Join-Path $PSScriptRoot 'resolve-db-credential.ps1'
$script:RtTool   = Join-Path $PSScriptRoot 'resolve-runtime.ps1'
$script:ApiProc  = $null
$Operator  = Join-Path $RepoRoot 'infra\docker\postgres\operator'
$Migrations = Join-Path $RepoRoot 'migrations\postgresql'
$Dashboard = Join-Path $RepoRoot 'apps\web-dashboard'
$Guard     = Join-Path $PSScriptRoot 'test-entity-registry-e2e-guard.ps1'
$ApiTests  = Join-Path $RepoRoot 'services\orqentra-api\tests\OrqentraApi.Tests\OrqentraApi.Tests.csproj'
$RealResolveStore = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.orqentra-pg-resolve.xml'
$MintToken = Join-Path $Dashboard 'e2e\support\mint-token.mjs'
$OrgA = '5e180000-0000-4000-8000-0000000000a1'
$AdminA = '5e18a000-0000-4000-8000-0000000000a1'

foreach ($n in $script:PgC, $script:KafkaC, $script:RedisC, $script:ResolveC) {
    if ($n -notmatch '-disposable$' -or $n -in 'orqentra-postgres', 'orqentra-kafka', 'orqentra-redis', 'orqentra-resolve') { throw 'Refusing to run: a container name is not unmistakably disposable.' }
}
if ($script:Image -like 'orqentra-resolve:*' -or $script:Db -notmatch '_test$' -or $script:DbV043 -notmatch '_test$' -or
    @($script:PgPort, $script:KafkaPort, $script:RedisPort, $script:ResolvePort, $script:ApiPort, $script:FrontendPort) | Where-Object { $_ -in 5432, 5433, 6379, 9092, 29092, 3003, 5000, 5001, 5174, 5199, 8200, 8123 }) {
    throw 'Refusing to run: an image, port or database could collide with real development.'
}

$script:Failures = 0; $script:Checks = 0
$script:FailedNames = New-Object System.Collections.Generic.List[string]
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else { $script:Failures++; $script:FailedNames.Add($Name); Write-Host "  FAIL  $Name" -ForegroundColor Red; if ($Detail) { Write-Host "        $Detail" -ForegroundColor DarkGray } }
}
function New-Pw { $b = [byte[]]::new(24); $r = [Security.Cryptography.RandomNumberGenerator]::Create(); try { $r.GetBytes($b) } finally { $r.Dispose() }; 'p' + (($b | ForEach-Object { $_.ToString('x2') }) -join '') }
$script:OwnerPw = New-Pw; $script:RedisPw = New-Pw; $script:ApiPw = New-Pw

function OwnerSql {
    param([string]$Sql, [string]$Database = $script:Db)
    $r = Invoke-NativeWithStdin -FilePath 'docker' -ArgumentList @('exec', '-i', '-e', 'PGPASSWORD', $script:PgC, 'psql', '-h', '127.0.0.1', '-U', $script:Owner, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-X', '-q', '-At', '-f', '-') `
            -Environment @{ PGPASSWORD = $script:OwnerPw } -StdinBytes ([Text.Encoding]::UTF8.GetBytes($Sql))
    return [pscustomobject]@{ Out = $r.StdOut.Trim(); Err = $r.StdErr; Exit = $r.ExitCode }
}
function Compose {
    param([string[]]$ComposeArgs, [int]$Timeout = 900)
    return Invoke-BoundedProcess -FilePath 'docker' -WorkingDirectory $script:Proj -TimeoutSeconds $Timeout -ArgumentList (@('compose', '--env-file', (Join-Path $script:Proj '.env'), '-f', 'docker-compose.yml') + $ComposeArgs)
}
function Get-RefusalClasses { param([string]$Out) @([regex]::Matches([string]$Out, '\[refusal: ([A-Z0-9_]+(?:,[A-Z0-9_]+)*)\]') | ForEach-Object { $_.Groups[1].Value -split ',' } | Sort-Object -Unique) }
function Get-ResolveEnv {
    $r = Invoke-NativeWithStdin -FilePath 'docker' -ArgumentList @('inspect', '--format', '{{.State.Status}}{{println}}{{range .Config.Env}}{{println .}}{{end}}', $script:ResolveC)
    if ($r.ExitCode -ne 0) { return [pscustomobject]@{ Exists = $false; Role = $null; Gate = $null } }
    $role = $null; $gate = $null
    foreach ($l in @($r.StdOut -split "`r?`n")) {
        if ($l -match '^POSTGRES_USER=(.*)$') { $role = $Matches[1] }
        if ($l -match '^ENTITY_REGISTRY_PERSISTENT_ENABLED=(.*)$') { $gate = $Matches[1] }
    }
    return [pscustomobject]@{ Exists = $true; Role = $role; Gate = $gate }
}
function Get-Ready {
    try { return (Invoke-WebRequest -Uri "http://127.0.0.1:$($script:ResolvePort)/health/ready" -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop).Content | ConvertFrom-Json }
    catch { try { return ($_.ErrorDetails.Message | ConvertFrom-Json) } catch { return $null } }
}
function Mint {
    param([string]$Sub, [string]$Org, [string]$Role)
    $r = Invoke-BoundedProcess -FilePath 'node' -ArgumentList @($MintToken, $script:JwtPrivate, $script:JwtIssuer, $Sub, $Org, $Role) -TimeoutSeconds 60
    return $r.StdOut.Trim()
}
function Api-Get {
    param([string]$Path, [string]$Token)
    try { return [int](Invoke-WebRequest -Uri "http://127.0.0.1:$($script:ApiPort)$Path" -Headers @{ Authorization = "Bearer $Token" } -UseBasicParsing -TimeoutSec 15 -ErrorAction Stop).StatusCode }
    catch { if ($_.Exception.Response) { return [int]$_.Exception.Response.StatusCode } else { return 0 } }
}

# -- isolation snapshots (read-only) ---------------------------------------------------------------------------------------
function Get-OperatorStoreFingerprint {
    $profileDir = [Environment]::GetFolderPath('UserProfile')
    $items = @(Get-ChildItem -LiteralPath $profileDir -Force -File -Filter '.orqentra*' -ErrorAction SilentlyContinue | Sort-Object Name)
    return (($items | ForEach-Object { "$($_.Name)=$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)" }) -join ';')
}
# Live containers (anything NOT carrying this harness's label): id, start time, restart count, state. Metadata only.
function Get-LiveContainerSnapshot {
    $ids = @(& docker ps -aq 2>$null)
    $rows = foreach ($id in $ids) {
        $line = ((& docker inspect -f '{{.Name}}|{{.Id}}|{{.State.StartedAt}}|{{.RestartCount}}|{{.State.Status}}|{{index .Config.Labels "orqentra.harness"}}' $id 2>$null) | Out-String).Trim()
        if ($line -and $line -notmatch '\|entity-e2e$') { $line }
    }
    return (($rows | Sort-Object) -join "`n")
}
function Get-PortListeners { @($script:PgPort, $script:KafkaPort, $script:RedisPort, $script:ResolvePort, $script:ApiPort, $script:FrontendPort) | Where-Object { Get-NetTCPConnection -LocalPort $_ -State Listen -ErrorAction SilentlyContinue } }

# -- harness self-checks (each is a named mutation target) -----------------------------------------------------------------
function Test-RunnerContract {
    $synthetic = @(
        @{ R = [pscustomobject]@{ Known = $false; TimedOut = $false; ExitCode = 0 }; Want = $false },
        @{ R = [pscustomobject]@{ Known = $true; TimedOut = $true; ExitCode = 0 }; Want = $false },
        @{ R = [pscustomobject]@{ Known = $true; TimedOut = $false; ExitCode = 1 }; Want = $false },
        @{ R = [pscustomobject]@{ Known = $true; TimedOut = $false; ExitCode = 0 }; Want = $true })
    $ok = @($synthetic | Where-Object { (Test-BoundedSuccess $_.R) -ne $_.Want }).Count -eq 0
    $t = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList @('-NoProfile', '-Command', 'Start-Process -NoNewWindow -FilePath powershell.exe -ArgumentList ''-NoProfile'',''-Command'',''Start-Sleep 120''; Start-Sleep 120') -TimeoutSeconds 4
    Start-Sleep -Seconds 2
    $orphans = @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -match 'Start-Sleep 120' -and $_.ParentProcessId -eq $t.ProcessId })
    Check 'RUNNER CONTRACT: an unknown / null exit, a timeout or a non-zero exit is never success' $ok
    Check 'RUNNER CONTRACT: a timeout is a failure (124) and kills the whole tree' ($t.TimedOut -and $t.ExitCode -eq 124 -and -not (Test-BoundedSuccess $t) -and $orphans.Count -eq 0) "timedOut=$($t.TimedOut) exit=$($t.ExitCode) orphans=$($orphans.Count)"
}
function Test-CleanupSelfTest {
    $lbl = "orqentra.harness=entity-e2e-cleanup-$($script:RunId)"
    & docker network create --label $lbl "orq-s138-cleanup-$($script:RunId)-net" 2>&1 | Out-Null
    & docker run -d --label $lbl --network "orq-s138-cleanup-$($script:RunId)-net" --name "orq-s138-cleanup-$($script:RunId)-disposable" alpine:3 sleep 300 2>&1 | Out-Null
    $before = @(& docker ps -aq --filter "label=$lbl").Count
    Remove-Disposable -Label $lbl -ProjectDir '' -Image ''
    Check 'CLEANUP SELF-TEST: a labelled container and network are removed' ($before -eq 1 -and -not (& docker ps -aq --filter "label=$lbl") -and -not (& docker network ls -q --filter "label=$lbl")) "before=$before"
    & docker rm -f "orq-s138-cleanup-$($script:RunId)-disposable" 2>&1 | Out-Null
    & docker network rm "orq-s138-cleanup-$($script:RunId)-net" 2>&1 | Out-Null
}
function Test-CredentialIsolationStatic {
    $lib = [IO.File]::ReadAllText($StackLib)
    $bodies = @(foreach ($f in 'Cred', 'Rt') { $m = [regex]::Match($lib, "(?ms)^function $f \{.*?^\}"); if ($m.Success) { $m.Value } })
    $missing = @($bodies | Where-Object { -not $_.Contains("'-StoreDir', `$script:Store") })
    Check 'CREDENTIAL ISOLATION (static): every credential / runtime tool call passes the TEMPORARY -StoreDir' ($bodies.Count -eq 2 -and $missing.Count -eq 0) "functions=$($bodies.Count) missing=$($missing.Count)"
    Check 'CREDENTIAL ISOLATION (static): the store is under the temporary work root' ($script:Store.StartsWith([IO.Path]::GetTempPath()))
}
function Test-ResolverIdentity {
    $e = Get-ResolveEnv
    $ready = Get-Ready
    $sessions = (OwnerSql "SELECT count(*) FROM pg_stat_activity WHERE usename = 'orqentra_resolve' AND datname = '$($script:Db)';").Out
    $ownerFromResolver = (OwnerSql "SELECT count(*) FROM pg_stat_activity WHERE usename = '$($script:Owner)' AND application_name ILIKE '%resolve%';").Out
    Check 'RESOLVER IDENTITY: activated (gate true), persistent and database-healthy, as the literal orqentra_resolve' (
        $e.Exists -and $e.Role -eq 'orqentra_resolve' -and $e.Gate -eq 'true' -and $ready -and $ready.entity_registry_persistent -eq $true -and
        $ready.entity_registry_database_healthy -eq $true -and [int]$ownerFromResolver -eq 0) "role=$($e.Role) gate=$($e.Gate) ready=$(($ready | ConvertTo-Json -Compress)) sessions=$sessions"
}
function Test-ApiIdentity {
    $token = Mint $AdminA $OrgA 'admin'
    $status = Api-Get '/v1/entities' $token
    $sessions = (OwnerSql "SELECT count(*) FROM pg_stat_activity WHERE usename = 'orqentra_api' AND datname = '$($script:Db)';").Out
    Check 'API IDENTITY: the real API answers EntityRead (200) and holds sessions only as the literal orqentra_api' ($status -eq 200 -and [int]$sessions -ge 1) "status=$status sessions=$sessions"
}
function Test-V043Refusal {
    $pf = Rt @('-Action', 'preflight') $script:DbV043
    $classes = Get-RefusalClasses $pf.Out
    Check 'V043 REFUSAL: activation preflight against a V043-only database refuses with [refusal: V044_CONTRACT]; nothing started there' ($pf.Known -and $pf.Exit -ne 0 -and $classes -contains 'V044_CONTRACT') "exit=$($pf.Exit) known=$($pf.Known) classes=$($classes -join ',')"
}
function Test-RolePosture {
    $p = (OwnerSql "SELECT string_agg(rolname || ':' || rolsuper::text || rolbypassrls::text, ',' ORDER BY rolname) FROM pg_roles WHERE rolname IN ('orqentra_api', 'orqentra_resolve');").Out
    Check 'ROLE POSTURE: orqentra_api and orqentra_resolve are NOSUPERUSER NOBYPASSRLS' ($p -eq 'orqentra_api:falsefalse,orqentra_resolve:falsefalse') $p
    $f = (OwnerSql "SELECT string_agg(relname || ':' || relrowsecurity::text || relforcerowsecurity::text, ',' ORDER BY relname) FROM pg_class WHERE relname IN ('entity_canonical', 'entity_aliases', 'entity_merge_proposals') AND relkind = 'r';").Out
    Check 'FORCE RLS retained on the three entity tables' ($f -eq 'entity_aliases:truetrue,entity_canonical:truetrue,entity_merge_proposals:truetrue') $f
}

# -- the E2E runners -------------------------------------------------------------------------------------------------------
function Reset-Registry {
    $null = OwnerSql "DELETE FROM audit_log WHERE resource_type = 'entity_merge_proposal'; TRUNCATE entity_merge_proposals, entity_aliases, entity_canonical;"
    & docker exec $script:RedisC redis-cli -a $script:RedisPw --no-auth-warning FLUSHALL 2>&1 | Out-Null
}
function Get-PwFailures {
    param($Suite, [string]$Prefix)
    $acc = @()
    $title = if ($Suite.title -and $Suite.title -notlike '*.pw.ts') { "$Prefix$($Suite.title) > " } else { $Prefix }
    foreach ($spec in @($Suite.specs)) { if ($spec) { foreach ($t in @($spec.tests)) { if ($t.status -ne 'expected' -and $t.status -ne 'skipped') {
        $acc += "[$($t.projectName)] $title$($spec.title)"
        # The first line of the first error, for diagnosis (test names stay the attribution key).
        $err = @($t.results | ForEach-Object { $_.error.message } | Where-Object { $_ }) | Select-Object -First 1
        if ($err) { Write-Host ("        error: " + (($err -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 2) -join ' / ' -replace ([string][char]27 + '\[[0-9;]*m'), '')) -ForegroundColor DarkGray }
    } } } }
    foreach ($child in @($Suite.suites)) { if ($child) { $acc += Get-PwFailures -Suite $child -Prefix $title } }
    return $acc
}
function Get-PwAnnotations {
    param($Suite)
    $acc = @()
    foreach ($spec in @($Suite.specs)) { if ($spec) { foreach ($t in @($spec.tests)) { foreach ($r in @($t.results)) { foreach ($a in @($r.annotations) + @($t.annotations)) { if ($a -and $a.type) { $acc += "$($a.type): $($a.description)" } } } } } }
    foreach ($child in @($Suite.suites)) { if ($child) { $acc += Get-PwAnnotations -Suite $child } }
    return $acc
}
function Invoke-E2E {
    param([string]$Grep, [string[]]$Projects = @('s138-desktop', 's138-tablet'), [switch]$Full)
    Reset-Registry
    $json = Join-Path $script:Work ('pw-' + [guid]::NewGuid().ToString('N') + '.json')
    $a = @((Join-Path $Dashboard 'node_modules\@playwright\test\cli.js'), 'test', '--config', 'e2e/playwright.e2e.config.ts', '--reporter=list,json')
    foreach ($p in $Projects) { $a += "--project=$p" }
    if ($Grep) { $a += @('-g', $Grep) }
    $envs = Get-E2EEnv -Full:$Full
    $envs['PLAYWRIGHT_JSON_OUTPUT_NAME'] = $json
    $r = Invoke-BoundedProcess -FilePath 'node' -ArgumentList $a -WorkingDirectory $Dashboard -Environment $envs -TimeoutSeconds 5400
    return Read-E2EResult $r $json
}
function Get-E2EEnv {
    param([switch]$Full)
    return @{
        S138_RUN_ID = "$($script:RunId)$([guid]::NewGuid().ToString('N').Substring(0, 6))"
        S138_API_ORIGIN = "http://127.0.0.1:$($script:ApiPort)"; S138_IAM_ORIGIN = 'http://iam.s138.test'; S138_FRONTEND_PORT = "$($script:FrontendPort)"
        S138_RESOLVER_HEALTH_URL = "http://127.0.0.1:$($script:ResolvePort)/health/ready"
        S138_PG_PORT = "$($script:PgPort)"; S138_PG_DATABASE = $script:Db; S138_PG_OWNER = $script:Owner; S138_PG_OWNER_PASSWORD = $script:OwnerPw
        S138_KAFKA_BROKER = "127.0.0.1:$($script:KafkaPort)"; S138_REDIS_PORT = "$($script:RedisPort)"; S138_REDIS_PASSWORD = $script:RedisPw
        S138_PG_CONTAINER = $script:PgC; S138_REDIS_CONTAINER = $script:RedisC; S138_KAFKA_CONTAINER = $script:KafkaC
        S138_JWT_PRIVATE_KEY_FILE = $script:JwtPrivate; S138_JWT_ISSUER = $script:JwtIssuer; S138_FULL = $(if ($Full) { '1' } else { '0' })
    }
}
function Read-E2EResult {
    param($r, [string]$json)
    $failed = @(); $annotations = @(); $stats = $null
    if (Test-Path -LiteralPath $json) {
        $j = Get-Content -LiteralPath $json -Raw -Encoding UTF8 | ConvertFrom-Json
        $stats = $j.stats
        foreach ($s in $j.suites) { $failed += Get-PwFailures -Suite $s -Prefix ''; $annotations += Get-PwAnnotations -Suite $s }
        Remove-Item -LiteralPath $json -Force
    }
    return [pscustomobject]@{
        Known = ($r.Known -and -not $r.TimedOut); ExitCode = $r.ExitCode; Ok = (Test-BoundedSuccess $r); Failed = $failed; Stats = $stats
        Annotations = $annotations; Out = $r.StdOut; Err = $r.StdErr
    }
}
function Invoke-FixtureParity {
    $r = Invoke-BoundedProcess -FilePath 'dotnet' -ArgumentList @('test', $ApiTests, '--filter', 'FullyQualifiedName~EntityRegistryE2eFixtureTests', '-nologo') -TimeoutSeconds 1500
    $lines = ($r.StdOut + "`n" + $r.StdErr) -split "`r?`n"
    return [pscustomobject]@{
        Known = ($r.Known -and -not $r.TimedOut); ExitCode = $r.ExitCode; Ok = (Test-BoundedSuccess $r)
        Failed = @($lines | Where-Object { $_ -match '^\s+Failed\s+(OrqentraApi\.Tests\.\S+)' } | ForEach-Object { $Matches[1] } | Select-Object -Unique)
        Summary = ($lines | Where-Object { $_ -match '(Passed|Failed)!\s+-' } | Select-Object -Last 1)
    }
}
function Invoke-Guard {
    $r = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $Guard) -TimeoutSeconds 300
    return [pscustomobject]@{ Known = ($r.Known -and -not $r.TimedOut); ExitCode = $r.ExitCode; Ok = (Test-BoundedSuccess $r); Out = $r.StdOut
        Failed = @(($r.StdOut -split "`r?`n") | Where-Object { $_ -match '^\s+FAIL\s+' } | ForEach-Object { ($_ -replace '^\s+FAIL\s+', '').Trim() }) }
}
function Build-Api {
    $b = Invoke-BoundedProcess -FilePath 'dotnet' -TimeoutSeconds 1200 -ArgumentList @('build', (Join-Path $RepoRoot 'services\orqentra-api\src\OrqentraApi\OrqentraApi.csproj'), '-c', 'Release', '-o', $script:ApiOut, '-nologo', '-v', 'q')
    return (Test-BoundedSuccess $b)
}

. (Join-Path $PSScriptRoot 'test-support\entity-e2e-mutations.ps1')

$realStoresBefore = Get-OperatorStoreFingerprint
$realResolveBefore = Test-Path -LiteralPath $RealResolveStore
$liveBefore = Get-LiveContainerSnapshot
$controlOk = $false
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight: frozen contracts, isolation, runner contract (real development is never contacted) ===' -ForegroundColor Cyan
    $g0 = Invoke-Guard
    Check 'STATIC GUARD: the S13-1 ... S13-7 contracts and production source are unchanged' $g0.Ok ($g0.Failed -join '; ')
    Check 'no real resolver credential store exists (before)' (-not $realResolveBefore)
    Check 'every harness port is free' (@(Get-PortListeners).Count -eq 0) ((Get-PortListeners) -join ',')
    Test-RunnerContract
    Test-CredentialIsolationStatic
    Test-CleanupSelfTest
    if ($script:Failures -gt 0) { throw 'Pre-flight failed: refusing to build the disposable stack.' }
    $fx = Invoke-FixtureParity
    Check "S13-1 FIXTURE PARITY: the E2E payloads are the real Odoo mapper output ($($fx.Summary))" $fx.Ok ($fx.Failed -join '; ')
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. The disposable compose project (temporary directory; loopback-only ports) ===' -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $script:Proj, $script:Store, $script:JwtDir -Force | Out-Null
    $repo = $RepoRoot -replace '\\', '/'
    $lbl = 'labels: { orqentra.harness: entity-e2e }'
    $compose = @"
# DISPOSABLE S13-8 harness project - generated per run, never committed.
networks:
  default:
    labels: { orqentra.harness: entity-e2e }
services:
  postgres:
    image: postgres:16-alpine
    container_name: $($script:PgC)
    $lbl
    environment:
      POSTGRES_DB: $($script:Db)
      POSTGRES_USER: `${POSTGRES_USER:?}
      POSTGRES_PASSWORD: `${POSTGRES_PASSWORD:?}
    ports: ["127.0.0.1:$($script:PgPort):5432"]
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U $($script:Owner) -d $($script:Db)"]
      interval: 3s
      retries: 40
  kafka:
    image: confluentinc/cp-kafka:7.6.1
    container_name: $($script:KafkaC)
    $lbl
    environment:
      KAFKA_NODE_ID: 1
      KAFKA_PROCESS_ROLES: broker,controller
      KAFKA_LISTENERS: INTERNAL://0.0.0.0:9092,EXTERNAL://0.0.0.0:$($script:KafkaPort),CONTROLLER://0.0.0.0:9093
      KAFKA_ADVERTISED_LISTENERS: INTERNAL://kafka:9092,EXTERNAL://127.0.0.1:$($script:KafkaPort)
      KAFKA_LISTENER_SECURITY_PROTOCOL_MAP: INTERNAL:PLAINTEXT,EXTERNAL:PLAINTEXT,CONTROLLER:PLAINTEXT
      KAFKA_INTER_BROKER_LISTENER_NAME: INTERNAL
      KAFKA_CONTROLLER_QUORUM_VOTERS: 1@localhost:9093
      KAFKA_CONTROLLER_LISTENER_NAMES: CONTROLLER
      CLUSTER_ID: $([Convert]::ToBase64String([guid]::NewGuid().ToByteArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_'))
      KAFKA_OFFSETS_TOPIC_REPLICATION_FACTOR: 1
      KAFKA_TRANSACTION_STATE_LOG_REPLICATION_FACTOR: 1
      KAFKA_TRANSACTION_STATE_LOG_MIN_ISR: 1
      KAFKA_GROUP_INITIAL_REBALANCE_DELAY_MS: 0
      KAFKA_AUTO_CREATE_TOPICS_ENABLE: "false"
    ports: ["127.0.0.1:$($script:KafkaPort):$($script:KafkaPort)"]
    healthcheck:
      test: ["CMD-SHELL", "kafka-broker-api-versions --bootstrap-server localhost:9092 >/dev/null 2>&1"]
      interval: 5s
      retries: 40
  redis:
    image: redis:7-alpine
    container_name: $($script:RedisC)
    $lbl
    command: ["redis-server", "--requirepass", "`${REDIS_PASSWORD:?}", "--save", "", "--appendonly", "no"]
    ports: ["127.0.0.1:$($script:RedisPort):6379"]
    healthcheck:
      test: ["CMD-SHELL", "redis-cli -a \"`$`$REDIS_PASSWORD\" ping | grep PONG"]
      interval: 3s
      retries: 40
    environment:
      REDIS_PASSWORD: `${REDIS_PASSWORD:?}
  orqentra-resolve:
    build:
      context: $repo
      dockerfile: infra/docker/Dockerfile.pipeline-service
      args: { SERVICE_NAME: orqentra-resolve }
    image: $($script:Image)
    container_name: $($script:ResolveC)
    $lbl
    restart: "no"
    depends_on:
      kafka: { condition: service_healthy }
      redis: { condition: service_healthy }
    environment:
      PORT: 3003
      NODE_ENV: development
      LOG_LEVEL: info
      KAFKA_BROKERS: kafka:9092
      KAFKA_CLIENT_ID: orqentra-resolve
      KAFKA_CONSUMER_GROUP: orqentra-resolve
      KAFKA_VALIDATED_TOPIC: orqentra.pipeline.validated
      KAFKA_RESOLVED_TOPIC: orqentra.pipeline.resolved
      REDIS_HOST: redis
      REDIS_PORT: 6379
      REDIS_PASSWORD: `${REDIS_PASSWORD:?}
      ENTITY_CACHE_TTL_SEC: 300
    ports: ["127.0.0.1:$($script:ResolvePort):3003"]
"@
    [IO.File]::WriteAllText((Join-Path $script:Proj 'docker-compose.yml'), $compose, (New-Object Text.UTF8Encoding($false)))
    [IO.File]::WriteAllText((Join-Path $script:Proj '.env'), "POSTGRES_USER=$($script:Owner)`nPOSTGRES_PASSWORD=$($script:OwnerPw)`nREDIS_PASSWORD=$($script:RedisPw)`n", (New-Object Text.UTF8Encoding($false)))
    Copy-Item -LiteralPath (Join-Path $RepoRoot 'infra\docker\docker-compose.resolve-db.yml') -Destination (Join-Path $script:Proj 'docker-compose.resolve-db.yml')
    $up = Compose @('up', '-d', '--wait', 'postgres', 'kafka', 'redis')
    Check 'disposable PostgreSQL, Kafka (KRaft, auto-create off) and Redis are healthy' (Test-BoundedSuccess $up) ($up.StdErr -split "`n" | Select-Object -Last 3)
    $bindings = foreach ($c in $script:PgC, $script:KafkaC, $script:RedisC) { (& docker inspect -f '{{json .HostConfig.PortBindings}}' $c 2>&1 | Out-String) }
    Check 'every published port is bound to 127.0.0.1 only' (-not ($bindings -match '"HostIp":"(?!127\.0\.0\.1)'))
    Check 'the cluster is fresh (no orqentra database, no orqentra_api / orqentra_resolve role)' ((OwnerSql "SELECT count(*) FROM pg_database WHERE datname = 'orqentra';" 'postgres').Out -eq '0' -and (OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname IN ('orqentra_api','orqentra_resolve');" 'postgres').Out -eq '0')
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the stack is not provably disposable.' }

    Write-Host ''
    Write-Host '=== 2. Committed bootstraps, Flyway V001 -> V044 (and V001 -> V043), the two application roles ===' -ForegroundColor Cyan
    foreach ($s in 'orqentra_event_type_fence_grants.sql', 'orqentra_scheduler_bootstrap.sql') {
        Check "committed $s" ((OwnerSql ([IO.File]::ReadAllText((Join-Path $Operator $s)))).Exit -eq 0)
    }
    $net = ((& docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{end}}' $script:PgC) | Out-String).Trim()
    foreach ($target in @(@($script:Db, '044'), @($script:DbV043, '043'))) {
        if ($target[0] -ne $script:Db) { $null = OwnerSql "CREATE DATABASE $($target[0]);" 'postgres' }
        $fw = Invoke-BoundedProcess -FilePath 'docker' -TimeoutSeconds 900 -Environment @{ FLYWAY_PASSWORD = $script:OwnerPw } -ArgumentList @(
            'run', '--rm', '-e', 'FLYWAY_PASSWORD', '--label', $script:Label, '--network', $net, '-v', "${Migrations}:/flyway/sql:ro", 'flyway/flyway:10',
            "-url=jdbc:postgresql://postgres:5432/$($target[0])", "-user=$($script:Owner)", '-connectRetries=10', "-target=$($target[1])", 'migrate')
        Check "Flyway $($target[0]) -> V$($target[1])" ((Test-BoundedSuccess $fw) -and (OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success;' $target[0]).Out -eq $target[1])
    }
    Check 'orqentra_api created exactly as the operator step' ((OwnerSql "SET log_statement = 'none'; CREATE ROLE orqentra_api LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$($script:ApiPw)';").Exit -eq 0)
    $ga = OwnerSql ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_api_grants.sql')))
    Check 'committed orqentra_api_grants.sql (entity section applied at V044)' ($ga.Exit -eq 0 -and $ga.Out -notmatch 'V044 is not applied') $ga.Err
    foreach ($s in 'orqentra_resolve_bootstrap.sql', 'orqentra_resolve_grants.sql') {
        $b = OwnerSql ([IO.File]::ReadAllText((Join-Path $Operator $s)))
        Check "committed $s" ($b.Exit -eq 0 -and $b.Out -notmatch 'Refusing') $b.Err
    }
    Test-RolePosture
    foreach ($t in 'orqentra.pipeline.validated', 'orqentra.pipeline.resolved', 'orqentra.dlq.pipeline') {
        & docker exec $script:KafkaC kafka-topics --bootstrap-server localhost:9092 --create --if-not-exists --topic $t --partitions 1 --replication-factor 1 2>&1 | Out-Null
    }

    Write-Host ''
    Write-Host '=== 3. Resolver: real image, TEMPORARY credential, legacy until explicitly activated, V043 refused, activated ===' -ForegroundColor Cyan
    $p = Cred @('-Action', 'provision-password')
    Check 'S13-5 provision-password into the TEMPORARY store (real tool)' $p.Ok (($p.Out -split "`n") | Where-Object { $_ -match 'ERROR|refusal' } | Select-Object -First 2)
    Check 'no real resolver credential store was created' (-not (Test-Path -LiteralPath $RealResolveStore))
    $d = Rt @('-Action', 'deactivate')
    $legacyReady = Get-Ready
    $le = Get-ResolveEnv
    Check 'CREDENTIAL PRESENCE ALONE ACTIVATES NOTHING: the resolver runs legacy (no gate, no database user)' ($d.Ok -and $le.Exists -and -not $le.Gate -and -not $le.Role -and $legacyReady -and -not $legacyReady.entity_registry_persistent) "exit=$($d.Exit)"
    Check 'legacy mode opened no orqentra_resolve session' ((OwnerSql "SELECT count(*) FROM pg_stat_activity WHERE usename = 'orqentra_resolve';").Out -eq '0')
    Test-V043Refusal
    $act = Invoke-ResolverActivation
    Check 'EXPLICIT ACTIVATION: resolve-runtime.ps1 -Action activate (preflight, verify-role, overlay, readiness)' $act.Ok (($act.Out -split "`n") | Where-Object { $_ -match 'ERROR|refusal|Refus' } | Select-Object -First 3)
    Test-ResolverIdentity

    Write-Host ''
    Write-Host '=== 4. API: the real build, Production environment, the literal orqentra_api, a per-run JWT key ===' -ForegroundColor Cyan
    $k = Invoke-BoundedProcess -FilePath 'node' -TimeoutSeconds 60 -ArgumentList @('-e', "const c=require('crypto');const fs=require('fs');const {publicKey,privateKey}=c.generateKeyPairSync('rsa',{modulusLength:2048});fs.writeFileSync(process.argv[1],publicKey.export({type:'spki',format:'pem'}));fs.writeFileSync(process.argv[2],privateKey.export({type:'pkcs8',format:'pem'}));", $script:JwtPublic, $script:JwtPrivate)
    Check 'per-run RSA key pair generated in the temporary root' ((Test-BoundedSuccess $k) -and (Test-Path $script:JwtPrivate))
    Check 'API built from source into the temporary root' (Build-Api)
    Check 'the real API is up (unauthenticated = 401)' (Start-Api) ((Get-Content (Join-Path $script:Work 'api.err.log') -ErrorAction SilentlyContinue | Select-Object -Last 3) -join ' | ')
    Test-ApiIdentity

    if ($Hold) {
        $envFile = Join-Path $script:Work 's138-env.json'
        (Get-E2EEnv -Full) | ConvertTo-Json | Set-Content -LiteralPath $envFile -Encoding UTF8
        Write-Host "HOLD: stack up; coordinates in $envFile; create $(Join-Path $script:Work 'release') to continue." -ForegroundColor Yellow
        $deadline = (Get-Date).AddHours(4)
        while (-not (Test-Path -LiteralPath (Join-Path $script:Work 'release')) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 5 }
    }

    Write-Host ''
    Write-Host '=== 5. CONTROL: the S13-8 E2E in real Chromium (desktop G1-G8, tablet) ===' -ForegroundColor Cyan
    $full = [string]::IsNullOrEmpty($Groups)
    $e2e = Invoke-E2E -Grep $Groups -Full:$full
    $st = $e2e.Stats
    Write-Host ("  playwright: expected={0} unexpected={1} flaky={2} skipped={3}" -f $st.expected, $st.unexpected, $st.flaky, $st.skipped)
    foreach ($a in @($e2e.Annotations | Where-Object { $_ -notmatch '^serial:\s*$' } | Select-Object -Unique)) { Write-Host "  note  $a" -ForegroundColor DarkCyan }
    Check 'CONTROL: the S13-8 E2E passed with nothing unexpected' ($e2e.Ok -and $e2e.Failed.Count -eq 0 -and [int]$st.expected -gt 0 -and [int]$st.unexpected -eq 0 -and [int]$st.flaky -eq 0) ($e2e.Failed -join ' | ')
    if (-not $e2e.Ok) { Write-Host (($e2e.Out -split "`n") | Select-Object -Last 80 | Out-String) }
    if ($full) { Check 'CONTROL: a full run skips nothing' ([int]$st.skipped -eq 0) "skipped=$($st.skipped)" }
    Test-ResolverIdentity
    $controlOk = ($script:Failures -eq 0)

    if ($MutationMatrix -and $controlOk) { Invoke-MutationMatrix }
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup and isolation ===' -ForegroundColor Cyan
    Stop-Api
    . $StackLib   # the unmutated operations, whatever the matrix left loaded
    Remove-Disposable
    Check 'no S13-8 container left' (-not (& docker ps -aq --filter "label=$($script:Label)" 2>$null))
    Check 'no S13-8 network left' (-not (& docker network ls -q --filter "label=$($script:Label)" 2>$null) -and -not (& docker network ls -q --filter "name=s138$($script:RunId)" 2>$null))
    Check 'no S13-8 image left' (-not (& docker images -q $script:Image 2>$null))
    Start-Sleep -Seconds 2
    Check 'no orphan API / Vite / stack listener on the harness ports' (@(Get-PortListeners).Count -eq 0) ((Get-PortListeners) -join ',')
    if (Test-Path -LiteralPath $script:Work) { Remove-Item -LiteralPath $script:Work -Recurse -Force -ErrorAction SilentlyContinue }
    Check 'the temporary root (credential store, JWT keys, API build, compose project) is removed' (-not (Test-Path -LiteralPath $script:Work))
    $storesAfter = Get-OperatorStoreFingerprint
    $changedStores = @(Compare-Object @($realStoresBefore -split ';') @($storesAfter -split ';') | ForEach-Object { ($_.InputObject -split '=')[0] } | Sort-Object -Unique)
    # Strict on purpose: it cannot tell WHO changed a store. No S13-8 path reaches the operator's tooling; a change here is
    # reported by name so a concurrent operator action (e.g. start-local-dev / run-iam-local) can be identified.
    Check 'operator credential stores byte-identical (fingerprint)' ($storesAfter -eq $realStoresBefore) ("changed: " + ($changedStores -join ', '))
    Check 'no real resolver credential store exists (after)' (-not (Test-Path -LiteralPath $RealResolveStore))
    Check 'live containers untouched (ids, start times, restart counts, states)' ((Get-LiveContainerSnapshot) -eq $liveBefore)
    $gEnd = Invoke-Guard
    Check 'STATIC GUARD after the run: production source and frozen contracts unchanged' $gEnd.Ok ($gEnd.Failed -join '; ')
    $script:OwnerPw = $null; $script:RedisPw = $null; $script:ApiPw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED: $($script:FailedNames -join ' | ')" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
