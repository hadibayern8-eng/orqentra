<#
.SYNOPSIS
    Runtime Event-Type H1c - real-PostgreSQL proof of the DECLARATION REPLACEMENT GUARD, as the literal orqentra_api
    role, inside a THROWAWAY cluster.

.DESCRIPTION
    DISPOSABLE ONLY, AND REAL DEVELOPMENT IS NEVER CONTACTED - not even read. Roles are cluster-wide (the V042 fence
    owner included), so this harness starts its own labelled postgres:16-alpine container (loopback-only port, own
    network, per-run random passwords) and proves it is fresh from inside: no `orqentra` database, no orqentra_api or
    fence-owner role.

    WHAT IS REAL:
      * the committed F2a fence-owner bootstrap, then the repository's Flyway chain V001 -> V042 (V042 unmodified);
      * `CREATE ROLE orqentra_api ...` exactly as the operator step, then the committed
        infra/docker/postgres/operator/orqentra_api_grants.sql UNMODIFIED (no new grant: the API never touches the
        history table, and its audit_log privilege stays INSERT-only);
      * services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/DeclarationReplacementRlsTests.cs - the production
        replacement guard, store, plan sources and ConnectorService over the real pool as orqentra_api, with the
        owner identity seeding fixtures and reading back what was committed.

    -FullTenancy additionally runs EVERY real-PostgreSQL Tenancy suite against the same disposable V042 database, as
    a regression gate for the existing API persistence under V042's triggers.

    Afterwards: the API role's privileges are byte-identical to before the run, it holds nothing on the history table,
    and V042 is unchanged.
#>
[CmdletBinding()]
param([switch]$FullTenancy)

$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot

$Container  = 'orqentra-declaration-guard-disposable'
$Network    = 'orqentra-declaration-guard-net'
$Label      = 'orqentra.harness=declaration-guard'
$HostPort   = 55437
$Owner      = 'orqentra_dev'
$Db         = 'orqentra_declaration_rls_test'   # the RLS test attributes refuse any name without 'rls_test'
$Role       = 'orqentra_api'
$History    = 'connector_event_type_declaration_generations'
$DevPg      = 'orqentra-postgres'
$Bootstrap  = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_event_type_fence_grants.sql'
$GrantFile  = Join-Path $RepoRoot 'infra\docker\postgres\operator\orqentra_api_grants.sql'
$InitDir    = Join-Path $RepoRoot 'infra\docker\postgres\init'
$TestProj   = Join-Path $RepoRoot 'services\orqentra-api\tests\OrqentraApi.Tests\OrqentraApi.Tests.csproj'
$V042       = Join-Path $RepoRoot 'migrations\postgresql\V042__event_type_fence_persistence.sql'
$V042Sha    = '5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225'

if ($Container -eq $DevPg -or $HostPort -in 5432, 5433 -or $Db -notmatch 'rls_test$' -or $Container -notmatch 'disposable$') {
    throw 'Refusing to run: the target is not unmistakably disposable.'
}

$script:Failures = 0
$script:Checks   = 0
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

$OwnerPw = 'owner-' + [guid]::NewGuid().ToString('N')
$ApiPw   = 'api-'   + [guid]::NewGuid().ToString('N')

function Run {
    param([string]$Sql)
    $env:PGPASSWORD = $OwnerPw
    $a = @('exec', '-e', 'PGPASSWORD', '-i', $Container, 'psql', '-h', '127.0.0.1', '-U', $Owner, '-d', $Db,
           '-v', 'ON_ERROR_STOP=1', '-qAt', '-f', '-')
    $out = ($Sql | & docker @a 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = $out; ExitCode = $code }
}
function Q { param([string]$Sql) return (Run $Sql).Output }

function Remove-Disposable {
    $ids = & docker ps -aq --filter "label=$Label" 2>$null
    foreach ($id in @($ids)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    & docker network rm $Network 2>&1 | Out-Null
}

# Runs a dotnet test filter as orqentra_api (API) + the owner (fixtures). Returns the summary line and exit code.
function Invoke-Suite {
    param([string]$Filter)
    $env:ORQENTRA_RLS_TEST_API_CONNSTRING   = "Host=127.0.0.1;Port=$HostPort;Database=$Db;Username=$Role;Password=$ApiPw;Pooling=false"
    $env:ORQENTRA_RLS_TEST_ADMIN_CONNSTRING = "Host=127.0.0.1;Port=$HostPort;Database=$Db;Username=$Owner;Password=$OwnerPw;Pooling=false"
    try {
        $out = & dotnet test $TestProj --filter $Filter 2>&1 | ForEach-Object { "$_" } | Out-String
        $code = $LASTEXITCODE
    } finally {
        Remove-Item Env:ORQENTRA_RLS_TEST_API_CONNSTRING, Env:ORQENTRA_RLS_TEST_ADMIN_CONNSTRING -ErrorAction SilentlyContinue
    }
    $lines = $out -split "`r?`n"
    return [pscustomobject]@{
        ExitCode = $code
        Summary  = ($lines | Where-Object { $_ -match '(Passed|Failed)!\s+-' } | Select-Object -Last 1)
        Failed   = ($lines | Where-Object { $_ -match '^\s+Failed [A-Z]' }) -join ' / '
    }
}

$ApiSurfaceSql = @"
SELECT r.rolcanlogin || r.rolsuper::text || r.rolbypassrls || r.rolinherit || r.rolcreatedb || r.rolcreaterole || r.rolreplication
    || '#' || coalesce((SELECT string_agg(c.relname || ':' || a.privilege_type, ',' ORDER BY c.relname, a.privilege_type)
                          FROM pg_class c, LATERAL aclexplode(c.relacl) a WHERE a.grantee = r.oid), '')
    || '#' || coalesce((SELECT string_agg(c.relname || '.' || t.attname || ':' || a.privilege_type, ',' ORDER BY 1)
                          FROM pg_attribute t JOIN pg_class c ON c.oid = t.attrelid, LATERAL aclexplode(t.attacl) a
                         WHERE a.grantee = r.oid), '')
    || '#' || (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid)
  FROM pg_roles r WHERE r.rolname = '$Role'
"@

try {
    Write-Host ''
    Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan
    foreach ($f in $Bootstrap, $GrantFile, $V042, $TestProj) { Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f) }
    Check 'V042 is the frozen bytes' ((Get-FileHash -LiteralPath $V042 -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V042Sha)
    # V043 (the Connector Scheduler Identity policy) exists since SI-1; this harness pins its chain to V042.
    Check 'nothing beyond V043 exists (V044)' (-not (Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'migrations\postgresql') -Filter 'V044*'))
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    Remove-Disposable

    Write-Host ''
    Write-Host '=== 1. Disposable cluster (loopback-only port) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    $startedId = (& docker run -d --name $Container --label $Label --network $Network `
        -e "POSTGRES_USER=$Owner" -e 'POSTGRES_PASSWORD' -e "POSTGRES_DB=$Db" `
        -p "127.0.0.1:${HostPort}:5432" -v "${InitDir}:/docker-entrypoint-initdb.d:ro" postgres:16-alpine 2>&1 |
        ForEach-Object { "$_" } | Out-String).Trim()
    $env:POSTGRES_PASSWORD = $null
    $ready = $false
    for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((Q 'SELECT 1') -eq '1') }
    Check 'disposable cluster accepts connections' $ready
    $inspectId = (& docker inspect -f '{{.Id}}' $Container 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    Check 'the container spoken to is the one this run started' ($startedId -and $inspectId -eq $startedId)
    Check 'the cluster is fresh: no real-development `orqentra` database' ((Q "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0')
    Check 'the cluster is fresh: no orqentra_api or fence-owner role yet' ((Q "SELECT count(*) FROM pg_roles WHERE rolname IN ('$Role', 'orqentra_event_type_fence')") -eq '0')
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }

    Write-Host ''
    Write-Host '=== 2. F2a bootstrap, then Flyway V001 -> V042 ===' -ForegroundColor Cyan
    $boot = Run ([IO.File]::ReadAllText($Bootstrap))
    Check 'the committed F2a bootstrap created the fence owner' ($boot.ExitCode -eq 0) $boot.Output
    $env:FLYWAY_PASSWORD = $OwnerPw
    $fw = & docker run --rm -e FLYWAY_PASSWORD --network $Network -v "$RepoRoot\migrations\postgresql:/flyway/sql:ro" flyway/flyway:10 `
        "-url=jdbc:postgresql://${Container}:5432/$Db" "-user=$Owner" '-connectRetries=10' '-target=042' 'migrate' 2>&1 | ForEach-Object { "$_" } | Out-String
    $env:FLYWAY_PASSWORD = $null
    Check 'Flyway applied without error' ($fw -notmatch '(?m)^ERROR')
    Check 'disposable head is V042' ((Q 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '042')

    Write-Host ''
    Write-Host "=== 3. Operator step: CREATE ROLE $Role, then the committed grant script, unmodified ===" -ForegroundColor Cyan
    $create = Run "CREATE ROLE $Role LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$ApiPw';"
    Check "$Role created out-of-band" ($create.ExitCode -eq 0)
    $grant = Run ([IO.File]::ReadAllText($GrantFile))
    Check 'committed API grant script accepted the role' ($grant.ExitCode -eq 0 -and $grant.Output -notmatch 'Refusing to grant') $grant.Output
    Check 'the API role holds nothing on the history table' ((Q "SELECT has_table_privilege('$Role', '$History', 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER')") -eq 'f')
    Check 'the API role audit privilege is INSERT only' ((Q "SELECT has_table_privilege('$Role', 'audit_log', 'INSERT') AND NOT has_table_privilege('$Role', 'audit_log', 'SELECT, UPDATE, DELETE')") -eq 't')
    $surfaceBefore = Q $ApiSurfaceSql

    Write-Host ''
    Write-Host '=== 4. The H1c declaration guard spec, as orqentra_api over TCP ===' -ForegroundColor Cyan
    $h1c = Invoke-Suite 'FullyQualifiedName~OrqentraApi.Tests.Tenancy.DeclarationReplacementRlsTests'
    Check "H1c spec passed ($($h1c.Summary))" ($h1c.ExitCode -eq 0 -and $h1c.Summary -match 'Failed:\s+0,' -and $h1c.Summary -match 'Skipped:\s+0,') $h1c.Failed

    if ($FullTenancy) {
        Write-Host ''
        Write-Host '=== 5. Every real-PostgreSQL Tenancy suite on the same V042 database ===' -ForegroundColor Cyan
        $all = Invoke-Suite 'FullyQualifiedName~OrqentraApi.Tests.Tenancy'
        Check "Tenancy regression gate passed ($($all.Summary))" ($all.ExitCode -eq 0 -and $all.Summary -match 'Failed:\s+0,') $all.Failed
    }

    Write-Host ''
    Write-Host '=== 6. Nothing about the API role changed ===' -ForegroundColor Cyan
    Check 'the API role posture and privileges are byte-identical after the run' ((Q $ApiSurfaceSql) -eq $surfaceBefore) (Q $ApiSurfaceSql)
    Check 'still nothing on the history table' ((Q "SELECT has_table_privilege('$Role', '$History', 'SELECT')") -eq 'f')
    Check 'V042 is still the frozen bytes' ((Get-FileHash -LiteralPath $V042 -Algorithm SHA256).Hash.ToLowerInvariant() -eq $V042Sha)
}
finally {
    Write-Host ''
    Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    Remove-Disposable
    Check 'disposable cluster removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    $OwnerPw = $null; $ApiPw = $null
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
