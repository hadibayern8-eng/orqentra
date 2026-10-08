<#
.SYNOPSIS
    Build Order Step 13, S13-5 - DISPOSABLE end-to-end proof of the resolver credential + runtime tooling
    (scripts/resolve-db-credential.ps1, scripts/resolve-runtime.ps1, infra/docker/docker-compose.resolve-db.yml) against
    PostgreSQL at the frozen V044, Kafka, Redis and the real S13-4 resolver image.

.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. This harness builds its OWN compose project in a temporary directory: every
    container, the network and the image carry disposable names (orqentra-s135-*-disposable, orqentra-resolve-s135test),
    only the resolver's health port is published (127.0.0.1:3393, so the runtime tool can read /health/ready from this
    host - the repository convention), the owner and Redis passwords are generated per run, and EVERY credential store is
    a temporary directory passed as -StoreDir. The operator's real profile is only FINGERPRINTED (read-only) before and
    after; the real $HOME\.orqentra-pg-resolve.xml must be absent before and after.

    The tools are the REAL committed tools, pointed at the disposable project through their ordinary parameters. The
    overlay is a byte-identical copy of the committed one (the runtime tool verifies its reviewed digest). Every child
    process runs through scripts/lib/bounded-process.ps1: a real exit code or failure, a wall-clock bound, whole-tree kill.

    REFUSALS ARE IDENTIFIED BY CLASS, NEVER BY PROSE. A gate refusal counts only with a KNOWN non-zero exit AND the
    tool's closed `[refusal: CLASS,...]` token (GRANT_DRIFT, ROLE_DRIFT, V044_CONTRACT, ...): the verification prose
    ("column matrix", "posture", "Flyway V044") also appears in SUCCESS output, so matching it proves nothing.

    PROVES (the suite; -MutationMatrix re-runs it per mutation after the static guard; -MutationFilter narrows it):
      G. the grant gate, DIRECTLY: one unauthorized resolver privilege (UPDATE (status) on entity_canonical - outside the
         committed matrix, and invisible to every other check) with a valid credential and SCRAM: verify-role, rotate
         and the activation preflight each refuse with exactly [refusal: GRANT_DRIFT]; nothing started, the store and
         the password unchanged, the drift NOT repaired; success output never satisfies the matcher; clean again after
      C. credential: status (no store); V043 refusal; SUPERUSER / BYPASSRLS / grant-drift refusal (nothing changed);
         provision-password (DPAPI store first, password set, independent scram login, NOSUPERUSER / NOBYPASSRLS, wrong
         password refused, loopback trust control); second provision refused; status read-only (database password and
         container untouched) and consistent; verify-role; rotate (new works, old refused); stale database password
         (out-of-band) -> verify fails, status MISMATCH, rotate recovers; corrupt / missing / foreign-role store fail closed
      R. runtime: status starts nothing; a DISABLED (legacy) launch with no credential, no gate, no database value; an
         eligible event stays legacy; the negative activation matrix (missing / corrupt / wrong-password store, V043,
         SUPERUSER / BYPASSRLS / grant drift, POSTGRES_USER / gate / password in the caller, .env defining the gate,
         missing host, invalid port, modified overlay) refuses BEFORE anything is recreated; an unreachable target fails
         at readiness (fail closed); activate: readiness persistent + database healthy, container role / gate; an eligible
         event resolves to a persistent ent_<uuid>, its replay to the same id, an ineligible event stays legacy;
         deactivate returns to legacy without any database setting; clean shutdown closes the registry pool
      S. no password in any tool output, container log, PostgreSQL log, container command line, project file or the
         temporary root (the DPAPI store holds no plaintext); the operator profile is unchanged
#>
[CmdletBinding()]
param([switch]$MutationMatrix, [string]$MutationFilter)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')
. (Join-Path $PSScriptRoot 'lib\bounded-process.ps1')

$RunId     = [guid]::NewGuid().ToString('N').Substring(0, 10)
$Label     = 'orqentra.harness=resolve-credential-runtime'
$Work      = Join-Path ([IO.Path]::GetTempPath()) "orq-s135-$RunId"
$Proj      = Join-Path $Work "s135$RunId"   # the compose project name: unique per run
$Store     = Join-Path $Work 'dpapi-store'
$PgC       = 'orqentra-s135-postgres-disposable'
$KafkaC    = 'orqentra-s135-kafka-disposable'
$RedisC    = 'orqentra-s135-redis-disposable'
$ResolveC  = 'orqentra-s135-resolve-disposable'
$Image     = 'orqentra-resolve-s135test:local'
$ResolvePort = 3393
$Owner     = 'orqentra_dev'
$Role      = 'orqentra_resolve'
$Db        = 'orqentra_s135_test'
$DbV043    = 'orqentra_s135_v043_test'
$CredTool  = Join-Path $PSScriptRoot 'resolve-db-credential.ps1'
$RtTool    = Join-Path $PSScriptRoot 'resolve-runtime.ps1'
$Guard     = Join-Path $PSScriptRoot 'test-resolve-tooling-guard.ps1'
$Overlay   = Join-Path $RepoRoot 'infra\docker\docker-compose.resolve-db.yml'
$Operator  = Join-Path $RepoRoot 'infra\docker\postgres\operator'
$Migrations = Join-Path $RepoRoot 'migrations\postgresql'
$RealResolveStore = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.orqentra-pg-resolve.xml'
# THE grant-drift fixture: one unauthorized privilege outside the committed RESOLVER COLUMN MATRIX. A column grant
# (attacl, not relacl), on an entity table, that no direct-login denial probe exercises: only the column-matrix gate
# can see it, so its refusal is attributable to that gate alone.
$GrantDriftSql = "GRANT UPDATE (status) ON public.entity_canonical TO $Role;"
$OrgA  = '5e150000-0000-4000-8000-0000000000a1'
$ConnA = '5e15c000-0000-4000-8000-0000000000a1'

foreach ($n in $PgC, $KafkaC, $RedisC, $ResolveC) { if ($n -notmatch '-disposable$' -or $n -in 'orqentra-postgres', 'orqentra-kafka', 'orqentra-redis', 'orqentra-resolve') { throw 'Refusing to run: a container name is not unmistakably disposable.' } }
if ($Image -like 'orqentra-resolve:*' -or $ResolvePort -eq 3003 -or $Db -notmatch '_test$' -or $DbV043 -notmatch '_test$') { throw 'Refusing to run: an image, port or database could collide with real development.' }

$script:Failures = 0; $script:Checks = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else { Write-Host "  FAIL  $Name" -ForegroundColor Red; if ($Detail) { Write-Host "        $Detail" -ForegroundColor DarkGray }; $script:Failures++; $script:FailedNames.Add($Name) }
}
$script:FailedNames = New-Object System.Collections.Generic.List[string]
function New-Pw { $b = [byte[]]::new(24); $r = [Security.Cryptography.RandomNumberGenerator]::Create(); try { $r.GetBytes($b) } finally { $r.Dispose() }; 'p' + (($b | ForEach-Object { $_.ToString('x2') }) -join '') }
$OwnerPw = New-Pw; $RedisPw = New-Pw
$AllOutput = New-Object System.Text.StringBuilder
$Secrets = New-Object System.Collections.Generic.List[string]

# -- transport ---------------------------------------------------------------------------------------------------------
function Compose {
    param([string[]]$ComposeArgs, [int]$Timeout = 900)
    $a = @('compose', '--env-file', (Join-Path $Proj '.env'), '-f', 'docker-compose.yml') + $ComposeArgs
    return Invoke-BoundedProcess -FilePath 'docker' -ArgumentList $a -WorkingDirectory $Proj -TimeoutSeconds $Timeout
}
function OwnerSql {
    param([string]$Sql, [string]$Database = $Db)
    $r = Invoke-NativeWithStdin -FilePath 'docker' -ArgumentList @('exec', '-i', '-e', 'PGPASSWORD', $PgC, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-X', '-q', '-At', '-f', '-') `
            -Environment @{ PGPASSWORD = $OwnerPw } -StdinBytes ([Text.Encoding]::UTF8.GetBytes($Sql))
    return [pscustomobject]@{ Out = $r.StdOut.Trim(); Err = $r.StdErr; Exit = $r.ExitCode }
}
# A login as the runtime role, independent of the tools. -Loopback demonstrates the trust trap only.
function RoleLogin {
    param([string]$Password, [string]$Sql = 'SELECT session_user', [switch]$Loopback)
    $target = if ($Loopback) { @('psql', '-h', '127.0.0.1') } else { @('sh', '-c', 'exec psql -h "$(hostname -i | cut -d '' '' -f 1)" "$@"', 'psql') }
    $r = Invoke-NativeWithStdin -FilePath 'docker' -ArgumentList (@('exec', '-i', '-e', 'PGPASSWORD', $PgC) + $target + @('-U', $Role, '-d', $Db, '-v', 'ON_ERROR_STOP=1', '-X', '-q', '-At', '-f', '-')) `
            -Environment @{ PGPASSWORD = $Password } -StdinBytes ([Text.Encoding]::UTF8.GetBytes("$Sql;`n"))
    return [pscustomobject]@{ Out = $r.StdOut.Trim(); Exit = $r.ExitCode }
}
function Cred {
    param([string[]]$ToolArgs, [string]$TargetDb = $Db)
    $a = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $CredTool) + $ToolArgs + @(
           '-StoreDir', $Store, '-PostgresContainer', $PgC, '-OwnerUser', $Owner, '-Database', $TargetDb, '-AllowNonDevDatabase')
    $r = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList $a -Environment @{ PGPASSWORD = $OwnerPw } -TimeoutSeconds 300
    if (-not ($r.Known -and -not $r.TimedOut)) { $script:UnknownChildren++ }
    $out = $r.StdOut + $r.StdErr; [void]$AllOutput.AppendLine($out)
    return [pscustomobject]@{ Out = $out; Exit = $r.ExitCode; Ok = (Test-BoundedSuccess $r); Known = ($r.Known -and -not $r.TimedOut) }
}
function Rt {
    param([string[]]$ToolArgs, [string]$TargetDb = $Db, [string]$TargetHost = 'postgres', [hashtable]$ExtraEnv = @{})
    $a = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $RtTool) + $ToolArgs + @(
           '-ComposeDir', $Proj, '-EnvFile', (Join-Path $Proj '.env'), '-StoreDir', $Store, '-PostgresContainer', $PgC,
           '-OwnerUser', $Owner, '-Database', $TargetDb, '-AllowNonDevDatabase', '-ResolveUrl', "http://127.0.0.1:$ResolvePort",
           '-HealthTimeoutSeconds', '150')
    if ($TargetHost) { $a += @('-PostgresHost', $TargetHost) }
    $r = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList $a -Environment $ExtraEnv -TimeoutSeconds 1200
    if (-not ($r.Known -and -not $r.TimedOut)) { $script:UnknownChildren++ }
    $out = $r.StdOut + $r.StdErr; [void]$AllOutput.AppendLine($out)
    return [pscustomobject]@{ Out = $out; Exit = $r.ExitCode; Ok = (Test-BoundedSuccess $r); Known = ($r.Known -and -not $r.TimedOut) }
}
function Read-Stored {
    $o = Import-Clixml -LiteralPath (Join-Path $Store '.orqentra-pg-resolve.xml')
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($o.Password)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
}
function Write-StoreWith {
    param([string]$Password, [string]$StoredRole = $Role)
    New-Item -ItemType Directory -Path $Store -Force | Out-Null
    [pscustomobject]@{ Role = $StoredRole; Created = (Get-Date).ToString('o'); Password = (ConvertTo-SecureString -String $Password -AsPlainText -Force) } |
        Export-Clixml -LiteralPath (Join-Path $Store '.orqentra-pg-resolve.xml') -Force
}
function Get-Ready {
    try { return (Invoke-WebRequest -Uri "http://127.0.0.1:$ResolvePort/health/ready" -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop).Content | ConvertFrom-Json }
    catch { return $null }
}
# The resolver container's recorded configuration: names, role, gate - read in memory, never printed.
function Get-ResolveEnv {
    $r = Invoke-NativeWithStdin -FilePath 'docker' -ArgumentList @('inspect', '--format', '{{.State.Status}}{{println}}{{range .Config.Env}}{{println .}}{{end}}', $ResolveC)
    if ($r.ExitCode -ne 0) { return [pscustomobject]@{ Exists = $false; Status = $null; Names = @(); Role = $null; Gate = $null } }
    $lines = @($r.StdOut -split "`r?`n"); $names = @(); $role = $null; $gate = $null
    foreach ($l in ($lines | Select-Object -Skip 1)) {
        if ($l -notmatch '^([A-Za-z_][A-Za-z0-9_]*)=(.*)$') { continue }
        $names += $Matches[1]
        if ($Matches[1] -eq 'POSTGRES_USER') { $role = $Matches[2] }
        if ($Matches[1] -eq 'ENTITY_REGISTRY_PERSISTENT_ENABLED') { $gate = $Matches[2] }
    }
    return [pscustomobject]@{ Exists = $true; Status = $lines[0].Trim(); Names = $names; Role = $role; Gate = $gate }
}
function Get-ContainerId { ((& docker inspect -f '{{.Id}}' $ResolveC 2>$null) | Out-String).Trim() }

# -- Kafka (inside the disposable broker) --------------------------------------------------------------------------------
function Produce {
    param([string]$EventId, [string]$SourceSystem, [hashtable]$Payload)
    $now = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffZ')
    $body = [ordered]@{
        event_id = $EventId; source_idempotency_key = "k-$EventId"; processing_time = $now; arrival_lag_sec = 1; is_late_arrival = $false
        validation_time = $now; organization_id = $OrgA; connector_id = $ConnA; event_time = $now; source_category = 'erp'
        source_system = $SourceSystem; source_raw = "Display: $EventId"; payload = $Payload
    } | ConvertTo-Json -Compress -Depth 5
    $headers = "schema_version=1,organization_id=$OrgA,request_id=$([guid]::NewGuid().ToString()),service_name=orqentra-validate,produced_at=$now"
    $r = Invoke-NativeWithStdin -FilePath 'docker' -ArgumentList @('exec', '-i', $KafkaC, 'kafka-console-producer', '--bootstrap-server', 'localhost:9092',
            '--topic', 'orqentra.pipeline.validated', '--property', 'parse.headers=true', '--property', 'parse.key=true', '--property', 'headers.key.separator==') `
            -StdinBytes ([Text.Encoding]::UTF8.GetBytes("$headers`t${OrgA}:$ConnA`t$body`n"))
    return ($r.ExitCode -eq 0)
}
function Get-Resolved {
    param([string]$EventId, [int]$TimeoutSec = 150)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        $r = Invoke-BoundedProcess -FilePath 'docker' -ArgumentList @('exec', $KafkaC, 'kafka-console-consumer', '--bootstrap-server', 'localhost:9092',
                '--topic', 'orqentra.pipeline.resolved', '--from-beginning', '--timeout-ms', '6000') -TimeoutSeconds 90
        foreach ($l in ($r.StdOut -split "`r?`n")) {
            if ($l -match [regex]::Escape($EventId)) { try { return ($l | ConvertFrom-Json) } catch { } }
        }
        Start-Sleep -Seconds 2
    }
    return $null
}
$Partner = @{ _source_event_type = 'customer_upserted'; _source_record_model = 'res.partner'; _source_record_id = '7'; _source_entity_type = 'party'; _source_entity_name = 'Acme Trading' }
$SaleOrder = @{ _source_event_type = 'sale_order_created'; _source_record_model = 'sale.order'; _source_record_id = '12' }
function Resolve-Event {
    param([string]$SourceSystem, [hashtable]$Payload)
    $id = [guid]::NewGuid().ToString()
    if (-not (Produce $id $SourceSystem $Payload)) { return $null }
    $m = Get-Resolved $id
    if ($null -eq $m) { return $null }
    return $m.entities[0]
}

# -- operator profile: fingerprint ONLY ----------------------------------------------------------------------------------
function Get-OperatorStoreFingerprint {
    $profileDir = [Environment]::GetFolderPath('UserProfile')
    $items = @(Get-ChildItem -LiteralPath $profileDir -Force -File -Filter '.orqentra*' -ErrorAction SilentlyContinue | Sort-Object Name)
    return (($items | ForEach-Object { "$($_.Name)=$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)" }) -join ';')
}

function Remove-Disposable {
    if (Test-Path (Join-Path $Proj 'docker-compose.yml')) { $null = Compose @('down', '-v', '--remove-orphans', '--timeout', '10') 300 }
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    $nets = & docker network ls -q --filter "label=$Label" 2>$null
    foreach ($n in @($nets)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
    & docker image rm -f $Image 2>&1 | Out-Null
}

# -- per-suite reset: the S13-2 authority restored, the store empty, the resolver stopped --------------------------------
function Reset-State {
    $null = Compose @('rm', '-s', '-f', 'orqentra-resolve') 300
    $null = OwnerSql "ALTER ROLE $Role NOSUPERUSER NOBYPASSRLS; ALTER ROLE $Role PASSWORD NULL;"
    $null = OwnerSql ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_resolve_grants.sql')))
    $null = OwnerSql 'TRUNCATE entity_merge_proposals, entity_aliases, entity_canonical;'
    if (Test-Path -LiteralPath $Store) { Remove-Item -LiteralPath $Store -Recurse -Force }
    New-Item -ItemType Directory -Path $Store -Force | Out-Null
}

# The closed refusal classes a tool emitted ('[refusal: A,B]'), sorted and distinct; empty when it emitted none.
function Get-RefusalClasses {
    param([string]$Out)
    $c = foreach ($m in [regex]::Matches([string]$Out, '\[refusal: ([A-Z0-9_]+(?:,[A-Z0-9_]+)*)\]')) { $m.Groups[1].Value -split ',' }
    return @($c | Sort-Object -Unique)
}
# A GATE REFUSAL: a KNOWN non-zero exit AND the expected class token (with -Only: no other class). Prose never counts.
function Test-Refusal {
    param($Result, [string]$Class, [switch]$Only)
    $classes = @(Get-RefusalClasses $Result.Out)
    return ($Result.Known -and $Result.Exit -ne 0 -and $classes -contains $Class -and (-not $Only -or $classes.Count -eq 1))
}

<#
    Expect a refusal with nothing recreated: the resolver container (if any) is the one before the call, unchanged.
    -Class: the refusal must be that gate's (Test-Refusal); -Pattern only for refusals that carry no gate class (store,
    caller environment, overlay). Every assertion records an OBSERVATION for mutation attribution:
    refused | not-refused (known exit, gate did not refuse) | unknown (no trustworthy exit - never evidence).
#>
function Expect-Refused {
    param([string]$Name, $Result, [string]$Pattern, [string]$IdBefore, [string]$Class, [switch]$OnlyClass)
    $classes = @(Get-RefusalClasses $Result.Out)
    $ok = if ($Class) { Test-Refusal $Result $Class -Only:$OnlyClass } else { $Result.Known -and $Result.Exit -ne 0 -and ($Result.Out -match $Pattern) }
    $script:Observed[$Name] = if (-not $Result.Known) { 'unknown' } elseif ($ok) { 'refused' } else { 'not-refused' }
    $script:ObservedDetail[$Name] = "exit=$($Result.Exit) known=$($Result.Known) classes=$(if ($classes.Count) { $classes -join ',' } else { 'none' })"
    $idAfter = Get-ContainerId
    Check $Name ($ok -and $idAfter -eq $IdBefore) "$($script:ObservedDetail[$Name]) same-container=$($idAfter -eq $IdBefore)"
}
$script:Observed = @{}; $script:ObservedDetail = @{}; $script:UnknownChildren = 0
function Get-StoreHash { $p = Join-Path $Store '.orqentra-pg-resolve.xml'; if (Test-Path -LiteralPath $p) { (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash } else { 'absent' } }

function Invoke-Suite {
    $failuresBefore = $script:Failures
    $script:Observed = @{}; $script:ObservedDetail = @{}
    Reset-State

    Write-Host ''
    Write-Host '=== C. credential tool (real tool, disposable target, temporary DPAPI store) ===' -ForegroundColor Cyan
    $s0 = Cred @('-Action', 'status', '-IncludeDatabase')
    Check 'status with no store: absent, ready for provision-password' ($s0.Ok -and $s0.Out -match 'stored\s+: absent' -and $s0.Out -match 'ready for -Action provision-password')
    Expect-Refused 'provision refused on a V043-only database' (Cred @('-Action', 'provision-password') $DbV043) -Class V044_CONTRACT -IdBefore (Get-ContainerId)
    Check '  ... nothing stored' (-not (Test-Path (Join-Path $Store '.orqentra-pg-resolve.xml')))
    foreach ($drift in @(@('SUPERUSER', 'NOSUPERUSER'), @('BYPASSRLS', 'NOBYPASSRLS'))) {
        $null = OwnerSql "ALTER ROLE $Role $($drift[0]);"
        Expect-Refused "provision refused while the role has $($drift[0]) (dangerous drift is never normalized)" (Cred @('-Action', 'provision-password')) -Class ROLE_DRIFT -IdBefore (Get-ContainerId)
        Check "  ... the drift is left for the operator: $($drift[0]) still set, no password set" ((OwnerSql "SELECT rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = '$Role';").Out -eq 't' -and (OwnerSql "SELECT (rolpassword IS NULL)::text FROM pg_authid WHERE rolname = '$Role';").Out -eq 'true')
        $null = OwnerSql "ALTER ROLE $Role $($drift[1]);"
    }
    $null = OwnerSql $GrantDriftSql
    Expect-Refused 'provision refused while the grant surface drifts' (Cred @('-Action', 'provision-password')) -Class GRANT_DRIFT -OnlyClass -IdBefore (Get-ContainerId)
    Check '  ... nothing stored, no password set' (-not (Test-Path (Join-Path $Store '.orqentra-pg-resolve.xml')) -and (OwnerSql "SELECT (rolpassword IS NULL)::text FROM pg_authid WHERE rolname = '$Role';").Out -eq 'true')
    $null = OwnerSql ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_resolve_grants.sql')))

    $p = Cred @('-Action', 'provision-password')
    Check 'provision-password succeeds on the bootstrapped role' $p.Ok (($p.Out -split "`n") | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1)
    $pw1 = $null
    if (Test-Path (Join-Path $Store '.orqentra-pg-resolve.xml')) { $pw1 = Read-Stored; $Secrets.Add($pw1) }
    Check 'the store is DPAPI CLIXML (no plaintext password in the file)' ($pw1 -and -not ([IO.File]::ReadAllText((Join-Path $Store '.orqentra-pg-resolve.xml')).Contains($pw1)))
    Check 'a 48-character password' ($pw1 -and $pw1.Length -eq 48)
    $direct = RoleLogin $pw1 "SELECT session_user||'|'||current_user||'|'||(SELECT rolsuper::text||rolbypassrls::text FROM pg_roles WHERE rolname=current_user)"
    Check 'INDEPENDENT scram login: session_user = current_user = orqentra_resolve, NOSUPERUSER, NOBYPASSRLS' ($direct.Exit -eq 0 -and $direct.Out -eq "$Role|$Role|falsefalse") $direct.Out
    $wrong = 'wrong-' + [guid]::NewGuid().ToString('N')
    Check 'a WRONG password is refused over the network (scram)' ((RoleLogin $wrong).Exit -ne 0)
    Check 'CONTROL: over loopback the image TRUSTS any password (why no proof may use it)' ((RoleLogin $wrong -Loopback).Exit -eq 0)
    Check 'posture unchanged by provisioning (still the bootstrap posture)' ((OwnerSql "SELECT rolcanlogin::text||rolsuper::text||rolbypassrls::text||rolinherit::text FROM pg_roles WHERE rolname='$Role';").Out -eq 'truefalsefalsefalse')
    Expect-Refused 'a second provision is refused (never overwrites a stored credential)' (Cred @('-Action', 'provision-password')) 'already exists' (Get-ContainerId)

    $hashBefore = (OwnerSql "SELECT rolpassword FROM pg_authid WHERE rolname = '$Role';").Out
    $st = Cred @('-Action', 'status', '-IncludeDatabase')
    Check 'status -IncludeDatabase: consistent' ($st.Ok -and $st.Out -match 'state\s+: consistent')
    Check 'status is read-only: the database password is unchanged and no resolver was started' ((OwnerSql "SELECT rolpassword FROM pg_authid WHERE rolname = '$Role';").Out -eq $hashBefore -and -not (Get-ResolveEnv).Exists)
    $vr = Cred @('-Action', 'verify-role')
    Check 'verify-role passes' $vr.Ok

    Write-Host ''
    Write-Host '=== G. the grant-verification gate, DIRECTLY (one unauthorized resolver privilege; nothing else differs) ===' -ForegroundColor Cyan
    Check 'G: the refusal matcher cannot be satisfied by SUCCESS output (verify-role passed; no class token, Test-Refusal false)' ($vr.Ok -and (Get-RefusalClasses $vr.Out).Count -eq 0 -and -not (Test-Refusal $vr 'GRANT_DRIFT'))
    $pfClean = Rt @('-Action', 'preflight')
    Check 'G: clean grants + valid credential -> activation preflight passes, starts nothing' ($pfClean.Ok -and $pfClean.Out -match 'preflight: PASSED' -and -not (Test-Refusal $pfClean 'GRANT_DRIFT') -and -not (Get-ResolveEnv).Exists)
    $gStore = Get-StoreHash
    $gPw = (OwnerSql "SELECT rolpassword FROM pg_authid WHERE rolname = '$Role';").Out
    $driftHeld = "SELECT has_column_privilege('$Role', 'public.entity_canonical', 'status', 'UPDATE')::text;"
    $null = OwnerSql $GrantDriftSql
    Check 'G: the drift fixture is in place (UPDATE (status) on entity_canonical held); credential valid over SCRAM; posture exact' ((OwnerSql $driftHeld).Out -eq 'true' -and (RoleLogin (Read-Stored)).Exit -eq 0 -and (OwnerSql "SELECT rolcanlogin::text||rolsuper::text||rolbypassrls::text||rolinherit::text FROM pg_roles WHERE rolname='$Role';").Out -eq 'truefalsefalsefalse')
    $gs = Cred @('-Action', 'status', '-IncludeDatabase')
    Check 'G: status reports the drift by class, read-only ([refusal: GRANT_DRIFT] only, NOT READY)' ($gs.Ok -and ((Get-RefusalClasses $gs.Out) -join ',') -eq 'GRANT_DRIFT' -and $gs.Out -match 'NOT READY')
    Expect-Refused 'GRANT GATE: verify-role refuses resolver grant drift' (Cred @('-Action', 'verify-role')) -Class GRANT_DRIFT -OnlyClass -IdBefore (Get-ContainerId)
    Expect-Refused 'GRANT GATE: rotate-password refuses resolver grant drift before rotating' (Cred @('-Action', 'rotate-password')) -Class GRANT_DRIFT -OnlyClass -IdBefore (Get-ContainerId)
    Expect-Refused 'GRANT GATE: activation preflight refuses resolver grant drift before starting the resolver' (Rt @('-Action', 'preflight')) -Class GRANT_DRIFT -OnlyClass -IdBefore (Get-ContainerId)
    Check 'G: under drift no resolver was started' (-not (Get-ResolveEnv).Exists)
    Check 'G: under drift the credential is untouched (store byte-identical, database password unchanged, no pending file)' ((Get-StoreHash) -eq $gStore -and (OwnerSql "SELECT rolpassword FROM pg_authid WHERE rolname = '$Role';").Out -eq $gPw -and -not (Test-Path (Join-Path $Store '.orqentra-pg-resolve.xml.pending')))
    Check 'G: the drift was NOT repaired by any tool (still held after every refusal)' ((OwnerSql $driftHeld).Out -eq 'true')
    $null = OwnerSql ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_resolve_grants.sql')))
    Check 'G: clean grants restored (operator, committed grant script) -> verify-role passes again' ((OwnerSql $driftHeld).Out -eq 'false' -and (Cred @('-Action', 'verify-role')).Ok)
    $pfAfter = Rt @('-Action', 'preflight')
    Check 'G: clean grants restored -> activation preflight passes again, starts nothing' ($pfAfter.Ok -and $pfAfter.Out -match 'preflight: PASSED' -and -not (Get-ResolveEnv).Exists)

    $rot = Cred @('-Action', 'rotate-password')
    $pw2 = Read-Stored; $Secrets.Add($pw2)
    Check 'rotate-password succeeds' $rot.Ok
    Check 'the NEW password authenticates; the OLD one is refused' ($pw2 -ne $pw1 -and (RoleLogin $pw2).Exit -eq 0 -and (RoleLogin $pw1).Exit -ne 0)
    Check 'no pending rotation artifact left' (-not (Test-Path (Join-Path $Store '.orqentra-pg-resolve.xml.pending')))

    $stale = New-Pw; $Secrets.Add($stale)
    $null = OwnerSql "SET log_statement = 'none'; ALTER ROLE $Role PASSWORD '$stale';"
    $v = Cred @('-Action', 'verify-role')
    Check 'a STALE stored password (rotated out of band) fails verify-role' ($v.Known -and $v.Exit -ne 0 -and $v.Out -match 'did not prove out')
    Check 'status reports the mismatch' ((Cred @('-Action', 'status', '-IncludeDatabase')).Out -match 'MISMATCH - the stored password does not authenticate')
    $rec = Cred @('-Action', 'rotate-password')
    $pw3 = Read-Stored; $Secrets.Add($pw3)
    Check 'rotate-password recovers (new store authoritative only after it is proven)' ($rec.Ok -and (RoleLogin $pw3).Exit -eq 0 -and (Cred @('-Action', 'status', '-IncludeDatabase')).Out -match 'state\s+: consistent')

    $storeFile = Join-Path $Store '.orqentra-pg-resolve.xml'
    $saved = [IO.File]::ReadAllBytes($storeFile)
    [IO.File]::WriteAllText($storeFile, '<Objs>corrupt')
    $c = Cred @('-Action', 'verify-role')
    Check 'a CORRUPT store fails closed (never read as absent)' ($c.Known -and $c.Exit -ne 0 -and $c.Out -match 'Could not decrypt')
    Check '  ... and status fails closed too' ((Cred @('-Action', 'status')).Exit -ne 0)
    Remove-Item -LiteralPath $storeFile -Force
    $m = Cred @('-Action', 'verify-role')
    Check 'a MISSING store fails closed' ($m.Known -and $m.Exit -ne 0 -and $m.Out -match 'No stored orqentra_resolve credential')
    Write-StoreWith -Password $pw3 -StoredRole 'orqentra_dev'
    Check 'a store written for ANOTHER role is refused' ((Cred @('-Action', 'verify-role')).Out -match 'Could not decrypt')
    [IO.File]::WriteAllBytes($storeFile, $saved)
    Check 'the restored store verifies again' ((Cred @('-Action', 'verify-role')).Ok)

    Write-Host ''
    Write-Host '=== R. runtime tool ===' -ForegroundColor Cyan
    $rs = Rt @('-Action', 'status')
    Check 'runtime status: starts nothing, reports the credential artifact without reading it' ($rs.Ok -and $rs.Out -match 'presence never activates' -and -not (Get-ResolveEnv).Exists)
    $d = Rt @('-Action', 'deactivate')
    Check 'DISABLED launch (legacy) succeeds' $d.Ok (($d.Out -split "`n") | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1)
    $e0 = Get-ResolveEnv
    Check 'disabled container: no gate, no POSTGRES_* value, no role' ($e0.Exists -and $null -eq $e0.Gate -and -not ($e0.Names | Where-Object { $_ -like 'POSTGRES_*' }))
    $r0 = Get-Ready
    Check 'disabled readiness: ready, no persistent-registry field' ($r0 -and $r0.ready -eq $true -and -not ($r0.PSObject.Properties.Name -contains 'entity_registry_persistent'))
    $legacy = Resolve-Event 'odoo' $Partner
    Check 'disabled: an ELIGIBLE event stays on the legacy placeholder' ($legacy -and $legacy.canonical_id -like 'ent_proposed_*' -and $legacy.type -eq 'unknown') "$($legacy.canonical_id)"
    Check 'disabled: no registry row, no resolver session' ((OwnerSql 'SELECT count(*) FROM entity_canonical;').Out -eq '0' -and (OwnerSql "SELECT count(*) FROM pg_stat_activity WHERE usename = '$Role';").Out -eq '0')

    $id0 = Get-ContainerId
    $storeBytes = [IO.File]::ReadAllBytes($storeFile)
    Remove-Item -LiteralPath $storeFile -Force
    Expect-Refused 'activate refused: missing credential store' (Rt @('-Action', 'activate')) 'credential is not available' $id0
    [IO.File]::WriteAllText($storeFile, 'corrupt')
    Expect-Refused 'activate refused: corrupt credential store' (Rt @('-Action', 'activate')) 'not available|Could not decrypt' $id0
    Write-StoreWith -Password ('wrong-' + [guid]::NewGuid().ToString('N'))
    Expect-Refused 'activate refused: wrong stored password' (Rt @('-Action', 'activate')) 'Direct login as orqentra_resolve did not prove out' $id0
    [IO.File]::WriteAllBytes($storeFile, $storeBytes)
    Expect-Refused 'activate refused: V043-only database' (Rt @('-Action', 'activate') $DbV043) -Class V044_CONTRACT -IdBefore $id0
    foreach ($drift in @(@('SUPERUSER', 'NOSUPERUSER'), @('BYPASSRLS', 'NOBYPASSRLS'))) {
        $null = OwnerSql "ALTER ROLE $Role $($drift[0]);"
        Expect-Refused "activate refused: role $($drift[0]) drift" (Rt @('-Action', 'activate')) -Class ROLE_DRIFT -IdBefore $id0
        $null = OwnerSql "ALTER ROLE $Role $($drift[1]);"
    }
    $null = OwnerSql $GrantDriftSql
    Expect-Refused 'activate refused: grant drift' (Rt @('-Action', 'activate')) -Class GRANT_DRIFT -OnlyClass -IdBefore $id0
    $null = OwnerSql ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_resolve_grants.sql')))
    Expect-Refused 'activate refused: POSTGRES_USER set in the caller (owner substitution)' (Rt @('-Action', 'activate') -ExtraEnv @{ POSTGRES_USER = $Owner }) 'POSTGRES_USER is set' $id0
    Expect-Refused 'activate refused: an invalid activation value in the caller' (Rt @('-Action', 'activate') -ExtraEnv @{ ENTITY_REGISTRY_PERSISTENT_ENABLED = 'TRUE' }) 'ENTITY_REGISTRY_PERSISTENT_ENABLED is set' $id0
    Expect-Refused 'activate refused: a password already in the caller' (Rt @('-Action', 'activate') -ExtraEnv @{ ORQENTRA_PG_RESOLVE_PASSWORD = 'x' }) 'ORQENTRA_PG_RESOLVE_PASSWORD is set' $id0
    $envPath = Join-Path $Proj '.env'; $envSaved = [IO.File]::ReadAllText($envPath)
    [IO.File]::WriteAllText($envPath, $envSaved + "ENTITY_REGISTRY_PERSISTENT_ENABLED=true`n", (New-Object Text.UTF8Encoding($false)))
    Expect-Refused 'activate refused: the compose .env defines the gate' (Rt @('-Action', 'activate')) 'defines ENTITY_REGISTRY_PERSISTENT_ENABLED' $id0
    [IO.File]::WriteAllText($envPath, $envSaved, (New-Object Text.UTF8Encoding($false)))
    Expect-Refused 'activate refused: missing non-secret target (-PostgresHost)' (Rt @('-Action', 'activate') -TargetHost '') 'PostgresHost is required' $id0
    $ovCopy = Join-Path $Proj 'docker-compose.resolve-db.yml'; $ovSaved = [IO.File]::ReadAllBytes($ovCopy)
    [IO.File]::WriteAllText($ovCopy, ([Text.Encoding]::UTF8.GetString($ovSaved) -replace 'POSTGRES_USER: orqentra_resolve', 'POSTGRES_USER: orqentra_dev'), (New-Object Text.UTF8Encoding($false)))
    Expect-Refused 'activate refused: a modified overlay (owner substituted)' (Rt @('-Action', 'activate')) 'not the reviewed overlay' $id0
    [IO.File]::WriteAllBytes($ovCopy, $ovSaved)
    Check 'after every refusal the resolver is still the legacy one' ((Get-ResolveEnv).Gate -eq $null -and (Get-ContainerId) -eq $id0)
    $pf = Rt @('-Action', 'preflight')
    Check 'preflight passes and changes nothing' ($pf.Ok -and $pf.Out -match 'preflight: PASSED' -and (Get-ContainerId) -eq $id0)

    $u = Rt @('-Action', 'activate') -TargetHost 'unreachable-db-host'
    Check 'an UNREACHABLE target fails closed at readiness (activate reports failure, never legacy)' ($u.Known -and $u.Exit -ne 0 -and $u.Out -match 'did not report ready')
    $eu = Get-ResolveEnv
    Check '  ... the failed container is not serving (it refused to start)' ($eu.Status -ne 'running' -or (Get-Ready) -eq $null)

    $act = Rt @('-Action', 'activate')
    Check 'ACTIVATE succeeds (explicit, verified, readiness proven)' $act.Ok (($act.Out -split "`n") | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1)
    $e1 = Get-ResolveEnv
    Check 'enabled container: POSTGRES_USER=orqentra_resolve, gate=true, a password present' ($e1.Role -eq $Role -and $e1.Gate -eq 'true' -and $e1.Names -contains 'POSTGRES_PASSWORD')
    $r1 = Get-Ready
    Check 'enabled readiness: ready, entity_registry_persistent, entity_registry_database_healthy' ($r1 -and $r1.ready -eq $true -and $r1.entity_registry_persistent -eq $true -and $r1.entity_registry_database_healthy -eq $true)
    Check 'readiness carries no credential' ($r1 -and (($r1 | ConvertTo-Json -Compress) -notmatch 'password|orqentra_resolve|postgres:'))
    $ent1 = Resolve-Event 'odoo' $Partner
    Check 'enabled: an ELIGIBLE event resolves to a persistent ent_<uuid>' ($ent1 -and $ent1.canonical_id -match '^ent_[0-9a-f]{8}-[0-9a-f]{4}-4' -and $ent1.type -eq 'party') "$($ent1.canonical_id)"
    $ent2 = Resolve-Event 'odoo' $Partner
    Check 'enabled: its replay resolves to the SAME canonical (exact)' ($ent2 -and $ent1 -and $ent2.canonical_id -eq $ent1.canonical_id -and $ent2.resolution_method -eq 'exact')
    $ent3 = Resolve-Event 'odoo' $SaleOrder
    Check 'enabled: an INELIGIBLE event stays legacy' ($ent3 -and $ent3.canonical_id -like 'ent_proposed_*')
    Check 'one canonical, one alias persisted' ((OwnerSql 'SELECT (SELECT count(*) FROM entity_canonical)::text || (SELECT count(*) FROM entity_aliases)::text;').Out -eq '11')
    $rs2 = Rt @('-Action', 'status')
    Check 'runtime status reports ENABLED, read-only' ($rs2.Ok -and $rs2.Out -match 'ENABLED' -and (Get-ContainerId) -eq (Get-ContainerId))

    $stop = Compose @('stop', '-t', '20', 'orqentra-resolve') 300
    Start-Sleep -Seconds 2
    $exitCode = ((& docker inspect -f '{{.State.ExitCode}}' $ResolveC 2>$null) | Out-String).Trim()
    Check 'clean shutdown: the persistent resolver exits 0 (shutdown hooks ran)' ((Test-BoundedSuccess $stop) -and $exitCode -eq '0') "exit=$exitCode"
    Check '  ... the registry pool is closed (no orqentra_resolve session left)' ((OwnerSql "SELECT count(*) FROM pg_stat_activity WHERE usename = '$Role';").Out -eq '0')

    $da = Rt @('-Action', 'deactivate')
    $e2 = Get-ResolveEnv
    Check 'deactivate returns to legacy: no gate, no database value; role and store untouched' ($da.Ok -and $null -eq $e2.Gate -and -not ($e2.Names | Where-Object { $_ -like 'POSTGRES_*' }) -and (Test-Path $storeFile) -and (RoleLogin (Read-Stored)).Exit -eq 0)
    $ent4 = Resolve-Event 'odoo' $Partner
    Check 'after deactivate an eligible event is legacy again' ($ent4 -and $ent4.canonical_id -like 'ent_proposed_*')

    Write-Host ''
    Write-Host '=== S. secrets ===' -ForegroundColor Cyan
    $logs = ((& docker logs $ResolveC 2>&1) | Out-String) + ((& docker logs $PgC 2>&1) | Out-String)
    $cmdline = ((& docker inspect -f '{{.Path}} {{join .Args " "}} {{json .Config.Cmd}} {{json .Config.Entrypoint}}' $ResolveC 2>$null) | Out-String)
    $files = @(Get-ChildItem -LiteralPath $Work -Recurse -File -ErrorAction SilentlyContinue)
    $leaks = @()
    foreach ($s in $Secrets) {
        if (-not $s) { continue }
        if ($AllOutput.ToString().Contains($s)) { $leaks += 'tool output' }
        if ($logs.Contains($s)) { $leaks += 'container / PostgreSQL logs' }
        if ($cmdline.Contains($s)) { $leaks += 'container command line' }
        foreach ($f in $files) { if ([IO.File]::ReadAllText($f.FullName).Contains($s)) { $leaks += "file $($f.Name)" } }
    }
    Check 'no resolver password in any tool output, log, command line, project file or the temporary root' ($leaks.Count -eq 0) (($leaks | Select-Object -Unique) -join ', ')

    $script:LastSuiteOk = ($script:Failures -eq $failuresBefore)
}

# -- mutation matrix: [name, file, @(find, replace)...]; static guard first, then the suite --------------------------------
$Mutations = @(
    @('role becomes user-selectable', 'scripts/resolve-db-credential.ps1', @("    [string]`$StoreDir,`n", "    [string]`$StoreDir,`n    [string]`$Role = 'orqentra_resolve',`n")),
    @('password printed', 'scripts/resolve-db-credential.ps1', @("Write-Host '  credential stored DPAPI-encrypted (value not displayed)'", "Write-Host `"  credential stored: `$pw`"")),
    @('password passed in argv', 'scripts/resolve-db-credential.ps1', @("`$a = @('exec', '-i', '-e', 'PGPASSWORD', `$PostgresContainer)", "`$a = @('exec', '-i', '-e', `"PGPASSWORD=`$Password`", `$PostgresContainer)")),
    @('password written to the tracked env', 'scripts/resolve-runtime.ps1', @("-Environment `$inj -InComposeDir`n        if (`$up.ExitCode -ne 0) {", "-Environment `$inj -InComposeDir`n        Add-Content -LiteralPath `$EnvFile -Value `"ORQENTRA_PG_RESOLVE_PASSWORD=`$(`$inj[`$PasswordName])`"`n        if (`$up.ExitCode -ne 0) {")),
    @('credential stored plaintext', 'scripts/resolve-db-credential.ps1', @("Password = (ConvertTo-SecureString -String `$Password -AsPlainText -Force)", "Password = `$Password")),
    @('credential store path points to the repository', 'scripts/resolve-db-credential.ps1', @("if (-not `$StoreDir) { `$StoreDir = `$env:USERPROFILE }", "if (-not `$StoreDir) { `$StoreDir = `$RepoRoot }")),
    @('credential presence auto-enables persistent mode', 'scripts/resolve-db-credential.ps1', @("Write-Host 'orqentra_resolve password provisioned and proven. Nothing was activated.' -ForegroundColor Green", "& (Join-Path `$PSScriptRoot 'resolve-runtime.ps1') -Action activate`n        Write-Host 'orqentra_resolve password provisioned and proven. Nothing was activated.' -ForegroundColor Green")),
    @('tracked compose enables persistent mode', 'infra/docker/docker-compose.yml', @("      ENTITY_CACHE_TTL_SEC: 300`n", "      ENTITY_CACHE_TTL_SEC: 300`n      ENTITY_REGISTRY_PERSISTENT_ENABLED: `"true`"`n")),
    @('launcher injects orqentra_dev instead of orqentra_resolve', 'infra/docker/docker-compose.resolve-db.yml', @('POSTGRES_USER: orqentra_resolve', 'POSTGRES_USER: orqentra_dev')),
    @('SCRAM verification removed', 'scripts/resolve-db-credential.ps1', @("    param([string]`$Password)`n    `$ok = Invoke-Psql", "    param([string]`$Password)`n    return`n    `$ok = Invoke-Psql")),
    @('role-posture verification removed', 'scripts/resolve-db-credential.ps1', @("    if (`$S.Posture -ne 'truefalsefalsefalsefalsefalsefalse')", "    if (`$false)")),
    @('grant verification removed', 'scripts/resolve-db-credential.ps1', @("    if (`$S.Matrix -ne (Get-ExpectedMatrix))", "    if (`$false)")),
    @('V044 / schema gate removed (V043 accepted)', 'scripts/resolve-db-credential.ps1', @("    if (-not `$S.FlywayV044 -or `$S.FlywayHead -lt '044')", "    return `$f`n    if (-not `$S.FlywayV044 -or `$S.FlywayHead -lt '044')")),
    @('wrong password accepted', 'scripts/resolve-db-credential.ps1', @("    return (`$r.ExitCode -eq 0)`n}", "    return `$true`n}")),
    @('corrupt store accepted (read as absent)', 'scripts/resolve-db-credential.ps1', @("    catch {`n        Stop-ResolveTool `"Could not decrypt", "    catch {`n        return `$null`n        Stop-ResolveTool `"Could not decrypt")),
    @('status mutates the password', 'scripts/resolve-db-credential.ps1', @("        `$stored = Read-Credential `$StorePath`n        Write-Host `"  stored ", "        `$stored = Read-Credential `$StorePath`n        Write-Credential -Path `$StorePath -Password (New-RolePassword)`n        Write-Host `"  stored ")),
    @('status starts the resolver', 'scripts/resolve-runtime.ps1', @("        `$state = Get-ContainerState`n        Write-Host `"  container             :", "        `$null = Invoke-Docker -Arguments ((Get-ComposeFileArgs) + @('up', '-d', '--no-deps', `$Service)) -InComposeDir`n        `$state = Get-ContainerState`n        Write-Host `"  container             :")),
    @('disabled launch injects the DB secret', 'scripts/resolve-runtime.ps1', @("        `$up = Invoke-Docker -Arguments ((Get-ComposeFileArgs) + @('up', '-d', '--build', '--no-deps', '--force-recreate', `$Service)) -InComposeDir", "        `$up = Invoke-Docker -Arguments ((Get-ComposeFileArgs -WithDbOverlay) + @('up', '-d', '--build', '--no-deps', '--force-recreate', `$Service)) -Environment (Resolve-InjectedEnvironment) -InComposeDir")),
    @('enabled launch omits the activation flag', 'infra/docker/docker-compose.resolve-db.yml', @("      ENTITY_REGISTRY_PERSISTENT_ENABLED: `"true`"`n", '')),
    @('child receives the secret through the command line', 'scripts/resolve-runtime.ps1', @("@('up', '-d', '--build', '--no-deps', '--force-recreate', `$Service)) -Environment `$inj -InComposeDir", "@('up', '-d', '--build', '--no-deps', '--force-recreate', '-e', `"POSTGRES_PASSWORD=`$(`$inj[`$PasswordName])`", `$Service)) -Environment `$inj -InComposeDir")),
    @('unknown / null exit code counted as success', 'scripts/lib/bounded-process.ps1', @("    return (`$Result.Known -and -not `$Result.TimedOut -and `$Result.ExitCode -eq 0)", "    return (`$Result.ExitCode -eq 0)")),
    @('timeout does not kill the child tree', 'scripts/lib/bounded-process.ps1', @("& taskkill.exe /PID `$p.Id /T /F", "& taskkill.exe /PID `$p.Id /F")),
    @('test touches the real operator credential path', 'scripts/test-resolve-credential-runtime-harness.ps1', @("           '-StoreDir', `$Store, '-PostgresContainer', `$PgC, '-OwnerUser', `$Owner, '-Database', `$TargetDb, '-AllowNonDevDatabase')", "           '-PostgresContainer', `$PgC, '-OwnerUser', `$Owner, '-Database', `$TargetDb, '-AllowNonDevDatabase')")),
    @('runtime tool applies Flyway', 'scripts/resolve-runtime.ps1', @("        `$inj = Invoke-Preflight`n        if (-not (Test-Path", "        `$inj = Invoke-Preflight`n        `$null = Invoke-Docker -Arguments @('run', '--rm', 'flyway/flyway:10', 'migrate')`n        if (-not (Test-Path")),
    @('activation skips the verify-role preflight', 'scripts/resolve-runtime.ps1', @("        `$inj = Invoke-Preflight`n        if (-not (Test-Path", "        `$inj = Resolve-InjectedEnvironment`n        if (-not (Test-Path")),
    @('activation does not wait for readiness', 'scripts/resolve-runtime.ps1', @("        if (-not (Wait-Ready -Persistent)) {", "        if (`$false) {")),
    @('V044 modified', 'migrations/postgresql/V044__entity_registry_authority.sql', @("SET LOCAL lock_timeout = '5s';", "SET LOCAL lock_timeout = '6s';")),
    @('V045 created', '@create:migrations/postgresql/V045__mutation_probe.sql', @('', '-- mutation probe'))
)
# Mutations that must never run dynamically (they would point a tool at the operator profile): static guard only.
$StaticOnly = @('test touches the real operator credential path', 'credential store path points to the repository')
<#
    DIRECT ATTRIBUTION. A gate-removal mutant counts as caught ONLY when its targeted gate assertion observes
    'not-refused': the tool returned a KNOWN exit and did not emit the gate's refusal class for the drift that gate
    exists to refuse. Any other failing check (a later probe, readiness, login) is never evidence; an unknown exit never
    is. These always run the disposable suite, whatever the static guard says.
#>
$DirectTargets = @{
    'grant verification removed'                 = 'GRANT GATE: verify-role refuses resolver grant drift'
    'role-posture verification removed'          = 'provision refused while the role has BYPASSRLS (dangerous drift is never normalized)'
    'V044 / schema gate removed (V043 accepted)' = 'provision refused on a V043-only database'
}

$realBefore = Get-OperatorStoreFingerprint
$realResolveBefore = Test-Path -LiteralPath $RealResolveStore
$suiteOk = $false
try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight and the disposable compose project ===' -ForegroundColor Cyan
    Check 'V044 is its frozen bytes' ((Get-FileHash -LiteralPath (Join-Path $Migrations 'V044__entity_registry_authority.sql') -Algorithm SHA256).Hash.ToLower() -eq 'e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c')
    Check 'no real resolver store exists before the run' (-not $realResolveBefore)
    Check "host port $ResolvePort is free" (-not (Get-NetTCPConnection -LocalPort $ResolvePort -State Listen -ErrorAction SilentlyContinue))
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    Remove-Disposable
    New-Item -ItemType Directory -Path $Proj, $Store -Force | Out-Null
    $repo = $RepoRoot -replace '\\', '/'
    $compose = @"
# DISPOSABLE S13-5 harness project - generated per run, never committed.
services:
  postgres:
    image: postgres:16-alpine
    container_name: $PgC
    labels: { orqentra.harness: resolve-credential-runtime }
    environment:
      POSTGRES_DB: $Db
      POSTGRES_USER: `${POSTGRES_USER:?}
      POSTGRES_PASSWORD: `${POSTGRES_PASSWORD:?}
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U $Owner -d $Db"]
      interval: 3s
      retries: 40
  kafka:
    image: confluentinc/cp-kafka:7.6.1
    container_name: $KafkaC
    labels: { orqentra.harness: resolve-credential-runtime }
    environment:
      KAFKA_NODE_ID: 1
      KAFKA_PROCESS_ROLES: broker,controller
      KAFKA_LISTENERS: INTERNAL://0.0.0.0:9092,CONTROLLER://0.0.0.0:9093
      KAFKA_ADVERTISED_LISTENERS: INTERNAL://kafka:9092
      KAFKA_LISTENER_SECURITY_PROTOCOL_MAP: INTERNAL:PLAINTEXT,CONTROLLER:PLAINTEXT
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
    labels: { orqentra.harness: resolve-credential-runtime }
    command: ["redis-server", "--requirepass", "`${REDIS_PASSWORD:?}", "--save", ""]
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
    image: $Image
    container_name: $ResolveC
    labels: { orqentra.harness: resolve-credential-runtime }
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
    ports: ["127.0.0.1:${ResolvePort}:3003"]
"@
    [IO.File]::WriteAllText((Join-Path $Proj 'docker-compose.yml'), $compose, (New-Object Text.UTF8Encoding($false)))
    [IO.File]::WriteAllText((Join-Path $Proj '.env'), "POSTGRES_USER=$Owner`nPOSTGRES_PASSWORD=$OwnerPw`nREDIS_PASSWORD=$RedisPw`n", (New-Object Text.UTF8Encoding($false)))
    Copy-Item -LiteralPath $Overlay -Destination (Join-Path $Proj 'docker-compose.resolve-db.yml')
    Check 'the overlay copy is byte-identical to the committed overlay' ((Get-FileHash $Overlay).Hash -eq (Get-FileHash (Join-Path $Proj 'docker-compose.resolve-db.yml')).Hash)

    $up = Compose @('up', '-d', '--wait', 'postgres', 'kafka', 'redis')
    Check 'disposable postgres, kafka and redis are up and healthy' (Test-BoundedSuccess $up) (($up.StdErr -split "`n") | Select-Object -Last 3)
    Check 'the cluster is fresh: no orqentra_resolve role' ((OwnerSql "SELECT count(*) FROM pg_roles WHERE rolname = '$Role';").Out -eq '0')
    $net = ((& docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{end}}' $PgC) | Out-String).Trim()
    foreach ($script in 'orqentra_event_type_fence_grants.sql', 'orqentra_scheduler_bootstrap.sql') {
        Check "committed $script" ((OwnerSql ([IO.File]::ReadAllText((Join-Path $Operator $script)))).Exit -eq 0)
    }
    foreach ($target in @(@($Db, '044'), @($DbV043, '043'))) {
        if ($target[0] -ne $Db) { $null = OwnerSql "CREATE DATABASE $($target[0]);" 'postgres' }
        $fw = Invoke-BoundedProcess -FilePath 'docker' -ArgumentList @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $net, '-v', "${Migrations}:/flyway/sql:ro", 'flyway/flyway:10',
                "-url=jdbc:postgresql://postgres:5432/$($target[0])", "-user=$Owner", '-connectRetries=10', "-target=$($target[1])", 'migrate') -Environment @{ FLYWAY_PASSWORD = $OwnerPw } -TimeoutSeconds 600
        Check "Flyway $($target[0]) -> V$($target[1])" ((Test-BoundedSuccess $fw) -and (OwnerSql 'SELECT max(version) FROM flyway_schema_history WHERE success;' $target[0]).Out -eq $target[1])
    }
    Check 'committed orqentra_resolve_bootstrap.sql (role, no password)' ((OwnerSql ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_resolve_bootstrap.sql')))).Exit -eq 0)
    Check 'committed orqentra_resolve_grants.sql' ((OwnerSql ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_resolve_grants.sql')))).Exit -eq 0)
    $seed = OwnerSql @"
INSERT INTO organizations (id, name, slug, region, plan_id)
SELECT '$OrgA','S13-5 Org A','s135-org-a','eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions, enabled) VALUES
  ('$ConnA','$OrgA','erp','odoo','vault://resolve-s135-harness/a1','polling',
    jsonb_build_array(jsonb_build_object('event_type','sale_order_created','default_category','commercial','default_subcategory','sales','default_severity','info')), true);
"@
    Check 'fixture seeded (one organization, one Odoo connector)' ($seed.Exit -eq 0) $seed.Err
    foreach ($t in 'orqentra.pipeline.validated', 'orqentra.pipeline.resolved', 'orqentra.dlq.pipeline') {
        & docker exec $KafkaC kafka-topics --bootstrap-server localhost:9092 --create --if-not-exists --topic $t --partitions 1 --replication-factor 1 2>&1 | Out-Null
    }
    $b = Compose @('build', 'orqentra-resolve') 1800
    Check 'the S13-4 resolver image builds' (Test-BoundedSuccess $b) (($b.StdErr -split "`n") | Select-Object -Last 3)

    Write-Host ''
    Write-Host '=== static tooling guard (control) ===' -ForegroundColor Cyan
    $g = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $Guard) -TimeoutSeconds 600
    Check 'static tooling guard passes (control)' (Test-BoundedSuccess $g) (($g.StdOut -split "`n") | Where-Object { $_ -match 'FAIL' } | Select-Object -First 2)

    Invoke-Suite | Out-Null
    $suiteOk = $script:LastSuiteOk
    Check 'CONTROL: the unmutated suite is green (required before any mutation is attributed)' $suiteOk

    if ($MutationMatrix -and $suiteOk) {
        Write-Host ''
        Write-Host '=== M. Mutation matrix (static guard first; the disposable suite when it does not catch) ===' -ForegroundColor Cyan
        foreach ($m in $Mutations) {
            $name = $m[0]
            if ($MutationFilter -and $name -notlike "*$MutationFilter*") { continue }
            $create = $m[1].StartsWith('@create:')
            $file = Join-Path $RepoRoot (($m[1] -replace '^@create:', '') -replace '/', '\')
            $original = if ($create) { $null } else { [IO.File]::ReadAllBytes($file) }
            $originalSha = if ($create) { $null } else { (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash }
            $text = if ($create) { $m[2][1] } else { [Text.Encoding]::UTF8.GetString($original) -replace "`r`n", "`n" }
            $crlf = (-not $create) -and ([Text.Encoding]::UTF8.GetString($original).Contains("`r`n"))
            $applied = $true
            if (-not $create) {
                for ($k = 2; $k -lt $m.Count; $k++) { if (-not $text.Contains($m[$k][0])) { $applied = $false; break }; $text = $text.Replace($m[$k][0], $m[$k][1]) }
            }
            if (-not $applied) { Check "mutation applies: $name" $false 'find text not present'; continue }
            $failuresMark = $script:Failures; $checksMark = $script:Checks
            try {
                $outText = if ($crlf) { $text -replace "`n", "`r`n" } else { $text }
                [IO.File]::WriteAllText($file, $outText, (New-Object Text.UTF8Encoding($false)))
                $sg = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $Guard) -TimeoutSeconds 600
                $by = 'static guard'
                $caught = $sg.Known -and -not $sg.TimedOut -and $sg.ExitCode -ne 0
                $target = $DirectTargets[$name]
                if ($target -or (-not $caught -and -not ($StaticOnly -contains $name))) {
                    $by = 'disposable suite'
                    Write-Host "    (running the disposable suite for: $name)" -ForegroundColor DarkGray
                    $script:FailedNames.Clear()
                    $unknownMark = $script:UnknownChildren
                    Invoke-Suite | Out-Null
                    $unknownSeen = $script:UnknownChildren - $unknownMark
                    # An unknown / timed-out child exit is never evidence of a catch.
                    $caught = (-not $script:LastSuiteOk) -and $unknownSeen -eq 0
                    if ($target) {
                        $obs = $script:Observed[$target]
                        $by = "DIRECTLY by '$target'"
                        $caught = ($obs -eq 'not-refused') -and $unknownSeen -eq 0
                        $verdict = if ($obs -eq 'not-refused') { 'GATE DRIFT WAS NOT REJECTED' } elseif ($obs -eq 'refused') { 'the gate still refused (mutant not effective)' } else { "no trustworthy observation ($obs)" }
                        Write-Host "    targeted assertion: $verdict - $($script:ObservedDetail[$target])" -ForegroundColor DarkGray
                    }
                    # Attribution evidence: exactly which suite checks the mutant failed.
                    $evidence = ($script:FailedNames | Select-Object -Unique) -join ' || '
                    Write-Host "    evidence: $evidence (unknown child exits: $unknownSeen)" -ForegroundColor DarkGray
                    # The suite's own failures are the EXPECTED evidence here; they are not harness failures.
                    $script:Failures = $failuresMark; $script:Checks = $checksMark
                }
            } finally {
                if ($create) { Remove-Item -LiteralPath $file -ErrorAction SilentlyContinue } else { [IO.File]::WriteAllBytes($file, $original) }
            }
            Check "caught ($by): $name" $caught
            if ($create) { Check '  ... removed' (-not (Test-Path -LiteralPath $file)) }
            else { Check '  ... restored byte-identically' ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -eq $originalSha) }
        }
        $g2 = Invoke-BoundedProcess -FilePath 'powershell.exe' -ArgumentList @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $Guard) -TimeoutSeconds 600
        Check 'control: the static guard passes after the matrix' (Test-BoundedSuccess $g2)
        Invoke-Suite | Out-Null
        Check 'control: the unmutated suite is green after the matrix' $script:LastSuiteOk
    }
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable containers removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Check 'disposable network removed' (-not ((& docker network ls -q --filter "label=com.docker.compose.project=s135$RunId" 2>$null) | Where-Object { $_ }))
    Check 'the operator profile''s .orqentra* files are byte-identical (fingerprint)' ((Get-OperatorStoreFingerprint) -eq $realBefore)
    Check 'no real resolver store was created' (-not (Test-Path -LiteralPath $RealResolveStore))
    Check 'no V045 left behind' (-not (Test-Path -LiteralPath (Join-Path $Migrations 'V045__mutation_probe.sql')))
    if (Test-Path -LiteralPath $Work) { Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue }
    Check 'the temporary root (DPAPI store, project) is removed' (-not (Test-Path -LiteralPath $Work))
    $OwnerPw = $null; $RedisPw = $null; $Secrets.Clear()
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}

exit ([int]($script:Failures -gt 0))
