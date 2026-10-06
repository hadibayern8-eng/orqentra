<#
.SYNOPSIS
    Connector Scheduler Identity SI-3 (+ D-SI-1) - DISPOSABLE real-PostgreSQL proof of the scheduler runtime: the
    dedicated orqentra_scheduler pool, the leader lock, the fleet read, the tenant hand-off into H1b, the disabled
    kill-switch, and the polling-off / polling-on host behavior.
.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. A labelled postgres:16-alpine container on its own network, a loopback-only
    published port, per-run owner / API secrets (never printed), and the SI-2 tool provisioning the scheduler password
    into a TEMPORARY DPAPI store (the operator's $HOME\.orqentra-pg-scheduler.xml is never read or written).

    Built exactly in the approved order: F2a fence-owner bootstrap -> Flyway V001..V042 -> the SI-1 scheduler bootstrap
    -> Flyway V043 -> the committed API and scheduler grant scripts (unmodified) -> scripts/scheduler-db-credential.ps1
    -Action provision-credential. Then the gated suite OrqentraApi.Tests.Tenancy.SchedulerRuntimeRlsTests runs against
    it as orqentra_api (requests), orqentra_scheduler (fleet) and the owner (fixtures only). With -FullTenancy every
    real-PostgreSQL Tenancy suite also runs on this V043 database.
#>
[CmdletBinding()]
param([switch]$FullTenancy)
$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot

$Container  = 'orqentra-scheduler-runtime-disposable'
$Network    = 'orqentra-scheduler-runtime-net'
$Label      = 'orqentra.harness=scheduler-runtime'
$HostPort   = 55443
$Owner      = 'orqentra_dev'
$Db         = 'orqentra_scheduler_rls_test'   # the RLS test attributes refuse any name without 'rls_test'
$Api        = 'orqentra_api'
$Scheduler  = 'orqentra_scheduler'
$DevPg      = 'orqentra-postgres'
$Operator   = Join-Path $RepoRoot 'infra\docker\postgres\operator'
$InitDir    = Join-Path $RepoRoot 'infra\docker\postgres\init'
$TestProj   = Join-Path $RepoRoot 'services\orqentra-api\tests\OrqentraApi.Tests\OrqentraApi.Tests.csproj'
$Tool       = Join-Path $PSScriptRoot 'scheduler-db-credential.ps1'
$V043       = Join-Path $RepoRoot 'migrations\postgresql\V043__scheduler_enumeration_policy.sql'
$V043Sha    = 'bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d'
$ProfileStore = Join-Path $env:USERPROFILE '.orqentra-pg-scheduler.xml'

if ($Container -eq $DevPg -or $HostPort -in 5432, 5433 -or $Db -notmatch 'rls_test$' -or $Container -notmatch 'disposable$') {
    throw 'Refusing to run: the target is not unmistakably disposable.'
}

$script:Failures = 0; $script:Checks = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else { Write-Host "  FAIL  $Name" -ForegroundColor Red; if ($Detail) { Write-Host "        $Detail" -ForegroundColor DarkGray }; $script:Failures++ }
}

$OwnerPw = 'owner-' + [guid]::NewGuid().ToString('N')
$ApiPw   = 'api-'   + [guid]::NewGuid().ToString('N')
$Store   = Join-Path ([IO.Path]::GetTempPath()) ('orq-si3-' + [guid]::NewGuid().ToString('N').Substring(0, 10))
$SchedPw = $null

function Run {
    param([string]$Sql)
    $env:PGPASSWORD = $OwnerPw
    $out = ($Sql | & docker exec -e PGPASSWORD -i $Container psql -h 127.0.0.1 -U $Owner -d $Db -v ON_ERROR_STOP=1 -qAt -f - 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = $out; ExitCode = $code }
}
function Q { param([string]$Sql) return (Run $Sql).Output }
function Flyway { param([string]$Target)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $a = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "$RepoRoot\migrations\postgresql:/flyway/sql:ro", 'flyway/flyway:10',
           "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner", '-connectRetries=10')
    if ($Target) { $a += "-target=$Target" }
    $out = (& docker @($a + 'migrate') 2>&1 | ForEach-Object { "$_" } | Out-String)
    $env:FLYWAY_PASSWORD = $null
    return $out }
function Remove-Disposable {
    foreach ($id in @(& docker ps -aq --filter "label=$Label" 2>$null)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    & docker network rm $Network 2>&1 | Out-Null
}
function Invoke-Suite {
    param([string]$Filter)
    $env:ORQENTRA_RLS_TEST_API_CONNSTRING   = "Host=127.0.0.1;Port=$HostPort;Database=$Db;Username=$Api;Password=$ApiPw;Pooling=false"
    $env:ORQENTRA_RLS_TEST_ADMIN_CONNSTRING = "Host=127.0.0.1;Port=$HostPort;Database=$Db;Username=$Owner;Password=$OwnerPw;Pooling=false"
    $env:ORQENTRA_SCHEDULER_TEST_CONNSTRING = "Host=127.0.0.1;Port=$HostPort;Database=$Db;Username=$Scheduler;Password=$SchedPw"
    try {
        $out = & dotnet test $TestProj --filter $Filter 2>&1 | ForEach-Object { "$_" } | Out-String
        $code = $LASTEXITCODE
    } finally {
        Remove-Item Env:ORQENTRA_RLS_TEST_API_CONNSTRING, Env:ORQENTRA_RLS_TEST_ADMIN_CONNSTRING, Env:ORQENTRA_SCHEDULER_TEST_CONNSTRING -ErrorAction SilentlyContinue
    }
    $lines = $out -split "`r?`n"
    return [pscustomobject]@{
        ExitCode = $code
        Summary  = ($lines | Where-Object { $_ -match '(Passed|Failed)!\s+-' } | Select-Object -Last 1)
        Failed   = (($lines | Where-Object { $_ -match '^\s+Failed [A-Z]' }) + ($lines | Select-String -Pattern 'Error Message:' -Context 0,2 |
                     ForEach-Object { ($_.Context.PostContext -join ' ').Trim() })) -join ' / '
        Leak     = ($out -match [regex]::Escape($OwnerPw)) -or ($out -match [regex]::Escape($ApiPw)) -or ($SchedPw -and $out -match [regex]::Escape($SchedPw))
    }
}

$profileBefore = Test-Path -LiteralPath $ProfileStore
try {
    Write-Host ''; Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan
    foreach ($f in $Tool, $V043, $TestProj, (Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'), (Join-Path $Operator 'orqentra_scheduler_grants.sql'), (Join-Path $Operator 'orqentra_api_grants.sql')) {
        Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f)
    }
    Check 'V043 is the frozen bytes' ((Get-FileHash -LiteralPath $V043 -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V043Sha)
    Check 'only V044 (Step 13 S13-2) follows V043, and this harness pins Flyway to -target=043' (@(Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'migrations\postgresql') -Filter 'V*__*.sql' | Where-Object { ($_.Name -match '^V(\d+)__') -and ([int]$Matches[1] -gt 44) }).Count -eq 0)
    Check "the operator's profile scheduler credential is absent (and will not be touched)" (-not $profileBefore)
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    Remove-Disposable

    Write-Host ''; Write-Host '=== 1. Disposable cluster (loopback-only port) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    & docker run -d --name $Container --label $Label --network $Network -e "POSTGRES_USER=$Owner" -e 'POSTGRES_PASSWORD' -e "POSTGRES_DB=$Db" `
        -p "127.0.0.1:${HostPort}:5432" -v "${InitDir}:/docker-entrypoint-initdb.d:ro" postgres:16-alpine 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $null
    $ready = $false; for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((Q 'SELECT 1') -eq '1') }
    Check 'disposable cluster accepts connections' $ready
    Check 'fresh: no `orqentra` database, no api / scheduler role' (((Q "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0') -and ((Q "SELECT count(*) FROM pg_roles WHERE rolname IN ('$Api', '$Scheduler')") -eq '0'))
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    Write-Host ''; Write-Host '=== 2. The approved order: F2a -> V042 -> scheduler bootstrap -> V043 -> grants -> credential ===' -ForegroundColor Cyan
    $f2a = Run ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_event_type_fence_grants.sql'))); Check 'F2a fence-owner bootstrap' ($f2a.ExitCode -eq 0) $f2a.Output
    $fw = Flyway '042'; Check 'Flyway to V042' (($fw -notmatch '(?m)^ERROR') -and ((Q 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '042'))
    $boot = Run ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'))); Check 'SI-1 scheduler bootstrap (role, no password)' ($boot.ExitCode -eq 0) $boot.Output
    $fw = Flyway '043'; Check 'Flyway V043 (prerequisite satisfied)' (($fw -notmatch '(?m)^ERROR') -and ((Q 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '043'))
    $create = Run "CREATE ROLE $Api LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$ApiPw';"
    Check "$Api created out-of-band" ($create.ExitCode -eq 0)
    $g1 = Run ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_api_grants.sql'))); Check 'committed API grants' ($g1.ExitCode -eq 0) $g1.Output
    $g2 = Run ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_scheduler_grants.sql'))); Check 'committed SI-1 scheduler grants' ($g2.ExitCode -eq 0) $g2.Output
    New-Item -ItemType Directory -Path $Store | Out-Null
    $env:PGPASSWORD = $OwnerPw
    $prov = @(& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $Tool -Action provision-credential -PostgresContainer $Container -Database $Db -StoreDir $Store -AllowNonDevDatabase 2>&1 | ForEach-Object { "$_" }); $provCode = $LASTEXITCODE
    $env:PGPASSWORD = $null
    Check 'SI-2 tool provisioned and proved the scheduler credential (temporary store)' ($provCode -eq 0) (($prov | Where-Object { $_ -match 'ERROR' }) -join ' ')
    $stored = Import-Clixml -LiteralPath (Join-Path $Store '.orqentra-pg-scheduler.xml')
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($stored.Password)
    try { $SchedPw = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
    $stored = $null
    Check 'the API role still has no fleet authority (no context -> 0 rows)' ((Q "SET ROLE $Api; SELECT count(*) FROM connectors;") -eq '0')
    Check 'the API role cannot become the scheduler' ((Q "SELECT pg_has_role('$Api', '$Scheduler', 'MEMBER')") -eq 'f')

    Write-Host ''; Write-Host '=== 3. SI-3 + D-SI-1 on real PostgreSQL (SchedulerRuntimeRlsTests) ===' -ForegroundColor Cyan
    $s = Invoke-Suite 'FullyQualifiedName~OrqentraApi.Tests.Tenancy.SchedulerRuntimeRlsTests'
    Check "scheduler runtime suite passed ($($s.Summary))" ($s.ExitCode -eq 0 -and $s.Summary -match 'Failed:\s+0,' -and $s.Summary -match 'Skipped:\s+0,') $s.Failed
    Check 'no password in the test output' (-not $s.Leak)

    if ($FullTenancy) {
        Write-Host ''; Write-Host '=== 4. Every real-PostgreSQL Tenancy suite on the same V043 database ===' -ForegroundColor Cyan
        $all = Invoke-Suite 'FullyQualifiedName~OrqentraApi.Tests.Tenancy'
        Check "Tenancy regression gate passed ($($all.Summary))" ($all.ExitCode -eq 0 -and $all.Summary -match 'Failed:\s+0,') $all.Failed
        Check 'no password in the test output' (-not $all.Leak)
    }

    Write-Host ''; Write-Host '=== 5. Authority unchanged by the run ===' -ForegroundColor Cyan
    $env:PGPASSWORD = $OwnerPw
    $vr = @(& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $Tool -Action verify-role -PostgresContainer $Container -Database $Db -StoreDir $Store -AllowNonDevDatabase 2>&1 | ForEach-Object { "$_" }); $vrc = $LASTEXITCODE
    $env:PGPASSWORD = $null
    Check 'SI-2 verify-role still passes: the exact SI-1 posture after every drift test was restored' ($vrc -eq 0) (($vr | Where-Object { $_ -match 'ERROR' }) -join ' ')
    Check 'no leader lock left behind' ((Q "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND classid::bigint = 1330795859") -eq '0')
    Check 'V043 is still the frozen bytes' ((Get-FileHash -LiteralPath $V043 -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V043Sha)
}
finally {
    Write-Host ''; Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable cluster removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Remove-Item -LiteralPath $Store -Recurse -Force -ErrorAction SilentlyContinue
    Check "the operator's profile scheduler credential is still absent" (-not (Test-Path -LiteralPath $ProfileStore))
    $OwnerPw = $null; $ApiPw = $null; $SchedPw = $null
    Remove-Item Env:PGPASSWORD, Env:FLYWAY_PASSWORD, Env:POSTGRES_PASSWORD -ErrorAction SilentlyContinue
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
