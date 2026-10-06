<#
.SYNOPSIS
    Connector Scheduler Identity SI-4 - the DISPOSABLE END-TO-END REHEARSAL of the whole scheduler chain: SI-1 database
    authority + V043, SI-2 credential and launcher, D-SI-1 admission, SI-3 runtime - together, from a clean cluster.
.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. A labelled postgres:16-alpine container on its own network with a loopback-only
    published ephemeral port (5432 / 5433 refused), per-run owner / API secrets (never printed), the scheduler password
    provisioned by the SI-2 tool into a TEMPORARY DPAPI store (the operator's $HOME\.orqentra-pg-scheduler.xml is never
    read or written), a local stub Vault (seal-status only), no Kafka, no IAM, no Odoo, no ingest. Removed afterwards.

    THE DISPOSABLE DATABASE IS NAMED `orqentra` ON PURPOSE. The committed launcher verifies the scheduler login with
    `scheduler-db-credential.ps1 -Action verify-login` and does not forward -AllowNonDevDatabase to it, so the launcher's
    polling path accepts exactly the database name `orqentra`. The cluster, not the name, is what makes it disposable:
    its own container and label, its own ephemeral port, and a per-run marker (COMMENT ON DATABASE) that the C# rehearsal
    checks before writing a single fixture.

    ORDER (no shortcut replaces a committed step):
      1. F2a fence-owner bootstrap -> Flyway to V042 -> the SI-1 scheduler bootstrap -> exact role posture
      2. Flyway V043 (exactly once; no V044) -> orqentra_api + committed API grants -> committed scheduler grants
         -> exact four-column authority
      3. SI-2: provision-credential (temporary store) -> verify-role -> verify-login (no owner credential) -> status
      4. statement logging on (after every password was set) so each statement is attributable to its identity
      5. POLLING-OFF CONTROL: the real launcher, committed default polling, a CORRUPT scheduler store; its API child is
         the PollingOff rehearsal class (production host in-process, external seams faked)
      6. POLLING-ON: the real launcher with the established Odoo__PollingEnabled override; it verifies and injects the
         SI-2 credential as ConnectionStrings__Scheduler; its API child is the PollingOn rehearsal class
      7. the statement log: every statement of the scheduler pool is one of the scheduler's own; run rows and H1b reads
         were orqentra_api's; no fallback identity
      8. secret scan of every output and the database log; authority, lock and profile state unchanged
      9. (-MutationProbes) nine production mutations, each applied, rehearsed, caught and restored byte-identically
#>
[CmdletBinding()]
param([switch]$MutationProbes, [string]$TranscriptDir)
$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot

$Container = 'orqentra-scheduler-e2e-disposable'
$Network   = 'orqentra-scheduler-e2e-net'
$Label     = 'orqentra.harness=scheduler-e2e'
$Owner     = 'orqentra_dev'
$Db        = 'orqentra'
$Api       = 'orqentra_api'
$Scheduler = 'orqentra_scheduler'
$DevPg     = 'orqentra-postgres'
$Operator  = Join-Path $RepoRoot 'infra\docker\postgres\operator'
$InitDir   = Join-Path $RepoRoot 'infra\docker\postgres\init'
$ApiProj   = Join-Path $RepoRoot 'services\orqentra-api\src\OrqentraApi'
$TestProj  = Join-Path $RepoRoot 'services\orqentra-api\tests\OrqentraApi.Tests\OrqentraApi.Tests.csproj'
$Tool      = Join-Path $PSScriptRoot 'scheduler-db-credential.ps1'
$Launcher  = Join-Path $PSScriptRoot 'run-api-local.ps1'
$V042      = Join-Path $RepoRoot 'migrations\postgresql\V042__event_type_fence_persistence.sql'
$V043      = Join-Path $RepoRoot 'migrations\postgresql\V043__scheduler_enumeration_policy.sql'
$V042Sha   = '5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225'
$V043Sha   = 'bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d'
$ProfileStore = Join-Path $env:USERPROFILE '.orqentra-pg-scheduler.xml'
$OffFilter = 'FullyQualifiedName~OrqentraApi.Tests.Tenancy.SchedulerEndToEndPollingOffTests'
$OnFilter  = 'FullyQualifiedName~OrqentraApi.Tests.Tenancy.SchedulerEndToEndPollingOnTests'
$OffTests  = 1
$OnTests   = 12

function Get-FreePort {
    $l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0); $l.Start()
    try { return ([System.Net.IPEndPoint]$l.LocalEndpoint).Port } finally { $l.Stop() }
}
$HostPort = Get-FreePort

# THE HARD GUARD: nothing here can be the real development cluster.
if ($Container -eq $DevPg -or $Container -notmatch 'disposable$' -or $HostPort -in 5432, 5433 -or $Network -eq 'orqentra-network') {
    throw 'Refusing to run: the target is not unmistakably disposable.'
}

$script:Failures = 0; $script:Checks = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else { Write-Host "  FAIL  $Name" -ForegroundColor Red; if ($Detail) { Write-Host "        $Detail" -ForegroundColor DarkGray }; $script:Failures++ }
}

function NewSecret([string]$Prefix) { $Prefix + [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N') }
$OwnerPw    = NewSecret 'own-'
$ApiPw      = NewSecret 'api-'
$VaultToken = NewSecret 'si4-vault-token-'
$IamSecret  = NewSecret 'si4-iam-secret-'
$ChPassword = NewSecret 'si4-ch-'
$RunMarker  = 'orqentra-si4-disposable-' + [guid]::NewGuid().ToString('N')
$Fixture    = Join-Path ([IO.Path]::GetTempPath()) ('orq-si4-' + [guid]::NewGuid().ToString('N').Substring(0, 10))
$Store      = Join-Path $Fixture 'scheduler-store'
$Corrupt    = Join-Path $Fixture 'corrupt-store'
$CorruptSentinel = '<not-a-clixml SI4-CORRUPT-STORE-SENTINEL>'
$script:Outputs = New-Object System.Collections.Generic.List[string]

function Run {
    param([string]$Sql)
    $env:PGPASSWORD = $OwnerPw
    $out = ($Sql | & docker exec -e PGPASSWORD -i $Container psql -h 127.0.0.1 -U $Owner -d $Db -v ON_ERROR_STOP=1 -qAt -f - 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    return [pscustomobject]@{ Output = $out; ExitCode = $code }
}
function Q { param([string]$Sql) return (Run $Sql).Output }
function Flyway {
    param([string]$Target)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $a = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "$RepoRoot\migrations\postgresql:/flyway/sql:ro", 'flyway/flyway:10',
           "-url=jdbc:postgresql://${Container}:5432/$Db", "-user=$Owner", '-connectRetries=10')
    if ($Target) { $a += "-target=$Target" }
    $out = (& docker @($a + 'migrate') 2>&1 | ForEach-Object { "$_" } | Out-String)
    $env:FLYWAY_PASSWORD = $null
    return $out
}
function Remove-Disposable {
    foreach ($id in @(& docker ps -aq --filter "label=$Label" 2>$null)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    & docker network rm $Network 2>&1 | Out-Null
}
function Invoke-SchedulerTool {
    param([string]$Action, [switch]$WithOwner, [string[]]$Extra = @())
    # The owner credential reaches the tool ONLY for owner actions; verify-login runs with none (as the launcher does).
    # PGPASSWORD is always set for owner actions, so the tool never falls back to any .env credential.
    if ($WithOwner) { $env:PGPASSWORD = $OwnerPw } else { $env:PGPASSWORD = $null }
    $out = @(& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $Tool -Action $Action -PostgresContainer $Container -Database $Db -StoreDir $Store @Extra 2>&1 | ForEach-Object { "$_" })
    $code = $LASTEXITCODE
    $env:PGPASSWORD = $null
    $script:Outputs.Add(($out -join "`n"))
    return [pscustomobject]@{ Output = ($out -join "`n"); ExitCode = $code }
}

# A local stub Vault: seal-status only (initialized, unsealed). The launcher's read-only seal check talks to it.
function Start-StubVault {
    $listener = [System.Net.HttpListener]::new()
    $port = Get-FreePort
    $listener.Prefixes.Add("http://127.0.0.1:$port/")
    $listener.Start()
    $ps = [powershell]::Create()
    $ps.AddScript({
        param($listener)
        while ($listener.IsListening) {
            try {
                $ctx = $listener.GetContext()
                $bytes = [Text.Encoding]::UTF8.GetBytes('{"initialized":true,"sealed":false,"t":1,"n":1}')
                $ctx.Response.ContentType = 'application/json'
                $ctx.Response.ContentLength64 = $bytes.Length
                $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
                $ctx.Response.Close()
            } catch { break }
        }
    }).AddArgument($listener) | Out-Null
    $handle = $ps.BeginInvoke()
    return [pscustomobject]@{ Listener = $listener; PowerShell = $ps; Handle = $handle; Address = "http://127.0.0.1:$port" }
}

<#
    THE APPROVED LAUNCHER PATH. scripts/run-api-local.ps1 runs unmodified: it resolves polling, verifies the SI-2
    credential (polling on only), loads it, assembles ConnectionStrings__Scheduler child-scoped, and starts its "API
    child" through its -DotnetCommand seam - here the rehearsal test class, which hosts the production API in-process.
    Every value it needs is a synthetic fixture; it never consults the operator's key, principal or credential stores.
#>
function Invoke-Launcher {
    param([bool]$Polling, [string]$StoreDir, [string]$Filter)
    $vars = [ordered]@{
        ORQENTRA_VAULT_APP_TOKEN       = $VaultToken
        ORQENTRA_PG_APP_PASSWORD       = $ApiPw
        Jwt__PublicKey                 = "-----BEGIN PUBLIC KEY-----`nSI4-PLACEHOLDER-REPLACED-IN-THE-TEST-PROCESS`n-----END PUBLIC KEY-----"
        Jwt__Issuer                    = 'orqentra-iam-test'
        IamServiceToken__ClientId      = 'si4-fixture-service-principal'
        IamServiceToken__ClientSecret  = $IamSecret
        Odoo__PollingEnabled           = $(if ($Polling) { 'true' } else { $null })
        ORQENTRA_SI4_ADMIN_CONNSTRING  = "Host=127.0.0.1;Port=$HostPort;Database=$Db;Username=$Owner;Password=$OwnerPw;Pooling=false"
        ORQENTRA_SI4_RUN_MARKER        = $RunMarker
        ORQ_SI4_TEST_PROJECT           = $TestProj
        ORQ_SI4_FILTER                 = $Filter
        PGPASSWORD                     = $null
        ConnectionStrings__Scheduler   = $null
        ConnectionStrings__Postgres    = $null
        ORQENTRA_PG_SCHEDULER_PASSWORD = $null
        SERVICE_PRINCIPAL_SECRET_HASH  = $null
        Connectors__IngestBaseUrl      = $null
        IamServiceToken__BaseUrl       = $null
        Odoo__EnableMockPolling        = $null
    }
    $previous = @{}
    foreach ($k in $vars.Keys) { $previous[$k] = [Environment]::GetEnvironmentVariable($k, 'Process'); [Environment]::SetEnvironmentVariable($k, $vars[$k], 'Process') }
    try {
        $a = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $Launcher,
               '-EnvFile', $EnvFile, '-VaultAddress', $script:Vault.Address, '-Port', "$(Get-FreePort)",
               '-Configuration', 'Debug', '-SkipBuild', '-IngestBaseUrl', 'http://127.0.0.1:9', '-IamBaseUrl', 'http://127.0.0.1:9',
               '-SchedulerCredentialStoreDir', $StoreDir, '-SchedulerPostgresContainer', $Container, '-DotnetCommand', $ChildCmd)
        $out = @(& powershell.exe @a 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
    }
    finally { foreach ($k in $vars.Keys) { [Environment]::SetEnvironmentVariable($k, $previous[$k], 'Process') } }
    $text = $out -join "`n"
    $script:Outputs.Add($text)
    # Optional diagnostics: the full child output, every known secret redacted, outside the repository.
    if ($TranscriptDir) {
        New-Item -ItemType Directory -Path $TranscriptDir -Force | Out-Null
        $name = 'si4-' + $(if ($Polling) { 'on' } else { 'off' }) + '-' + (Get-Date -Format 'HHmmss') + '.log'
        Set-Content -LiteralPath (Join-Path $TranscriptDir $name) -Value (Show-Tail $text 100000) -Encoding UTF8
    }
    # Both dotnet summary shapes: the minimal "Passed! - Failed: n, Passed: n, Skipped: n" line, and the console
    # logger's "Total tests: n / Passed: n / Failed: n / Skipped: n" block.
    $summary = ($out | Where-Object { $_ -match '(Passed|Failed)!\s+-\s+Failed:' } | Select-Object -Last 1)
    $counts = @{ Failed = -1; Passed = -1; Skipped = -1 }
    if ($summary -match 'Failed:\s+(\d+),\s+Passed:\s+(\d+),\s+Skipped:\s+(\d+)') { $counts = @{ Failed = [int]$Matches[1]; Passed = [int]$Matches[2]; Skipped = [int]$Matches[3] } }
    elseif (($out | Where-Object { $_ -match '^\s*Total tests:\s+(\d+)' } | Select-Object -Last 1) -match '(\d+)') {
        $total = [int]$Matches[1]
        function Count-Of([string]$Label) { $l = $out | Where-Object { $_ -match "^\s+${Label}:\s+(\d+)\s*$" } | Select-Object -Last 1; if ($l -match '(\d+)\s*$') { [int]$Matches[1] } else { 0 } }
        $counts = @{ Failed = (Count-Of 'Failed'); Passed = (Count-Of 'Passed'); Skipped = (Count-Of 'Skipped') }
        $summary = "Total: $total, Passed: $($counts.Passed), Failed: $($counts.Failed), Skipped: $($counts.Skipped)"
    }
    $failedTests = @($out | Where-Object { $_ -match '^\s+Failed OrqentraApi\.' } | ForEach-Object { ($_ -replace '^\s+Failed OrqentraApi\.Tests\.Tenancy\.', '' -replace '\s+\[.*$', '').Trim() })
    return [pscustomobject]@{ ExitCode = $code; Output = $text; Summary = $summary; Failed = $counts.Failed; Passed = $counts.Passed; Skipped = $counts.Skipped; FailedTests = $failedTests }
}

# Failure detail only: the last lines of an output, with every known secret redacted.
function Show-Tail {
    param([string]$Text, [int]$Lines = 25)
    $t = $Text
    foreach ($v in @($OwnerPw, $ApiPw, $SchedPw, $VaultToken, $IamSecret, $ChPassword)) { if ($v) { $t = $t.Replace($v, '<redacted>') } }
    $t = [regex]::Replace($t, '(?i)(Password|Pwd)=[^;\s]+', '$1=<redacted>')
    (($t -split "`n") | Select-Object -Last $Lines | ForEach-Object { "        | $_" }) -join "`n"
}

function Build-Tests {
    $out = @(& dotnet build $TestProj -c Debug --nologo -v q 2>&1 | ForEach-Object { "$_" })
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = ($out -join "`n") }
}

function Get-Sha256([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

$profileBefore = $(if (Test-Path -LiteralPath $ProfileStore) { Get-Sha256 $ProfileStore } else { 'absent' })
$script:Vault = $null
$SchedPw = $null
try {
    Write-Host ''; Write-Host '=== 0. Pre-flight (real development is never contacted) ===' -ForegroundColor Cyan
    foreach ($f in $Tool, $Launcher, $V042, $V043, $TestProj, (Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'),
                   (Join-Path $Operator 'orqentra_scheduler_grants.sql'), (Join-Path $Operator 'orqentra_api_grants.sql'),
                   (Join-Path $Operator 'orqentra_event_type_fence_grants.sql')) {
        Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f)
    }
    Check 'V042 is the frozen bytes' ((Get-Sha256 $V042) -eq $V042Sha)
    Check 'V043 is the frozen bytes' ((Get-Sha256 $V043) -eq $V043Sha)
    Check 'only V044 (Step 13 S13-2) follows V043, and this harness pins Flyway to -target=043' (@(Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'migrations\postgresql') -Filter 'V*__*.sql' | Where-Object { ($_.Name -match '^V(\d+)__') -and ([int]$Matches[1] -gt 44) }).Count -eq 0)
    Check "disposable port $HostPort is not a real development port" ($HostPort -notin 5432, 5433)
    foreach ($f in 'appsettings.json', 'appsettings.Development.json') {
        $json = Get-Content -LiteralPath (Join-Path $ApiProj $f) -Raw | ConvertFrom-Json
        Check "checked-in $f keeps Odoo:PollingEnabled = false" ($json.Odoo.PollingEnabled -eq $false)
    }
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    Remove-Disposable

    Write-Host ''; Write-Host '=== 1. Disposable cluster (loopback-only ephemeral port) ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    & docker run -d --name $Container --label $Label --network $Network -e "POSTGRES_USER=$Owner" -e 'POSTGRES_PASSWORD' -e "POSTGRES_DB=$Db" `
        -p "127.0.0.1:${HostPort}:5432" -v "${InitDir}:/docker-entrypoint-initdb.d:ro" postgres:16-alpine 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $null
    $ready = $false; for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((Q 'SELECT 1') -eq '1') }
    Check 'disposable cluster accepts connections' $ready
    $labels = (& docker inspect -f '{{json .Config.Labels}}' $Container 2>&1 | Out-String)
    Check 'the container is the labelled harness container, not a compose service' (($labels -match 'scheduler-e2e') -and ($labels -notmatch 'com\.docker\.compose'))
    $binding = (& docker inspect -f '{{json .HostConfig.PortBindings}}' $Container 2>&1 | Out-String)
    Check "published only on 127.0.0.1:$HostPort" (($binding -match '"HostIp":"127\.0\.0\.1"') -and ($binding -match "`"HostPort`":`"$HostPort`""))
    Check 'fresh: no flyway history, no api / scheduler role' (((Q "SELECT to_regclass('public.flyway_schema_history') IS NULL") -eq 't') -and ((Q "SELECT count(*) FROM pg_roles WHERE rolname IN ('$Api', '$Scheduler')") -eq '0'))
    if ($script:Failures -gt 0) { throw 'Refusing to continue: the cluster is not provably disposable.' }
    $null = Run "COMMENT ON DATABASE $Db IS '$RunMarker'"
    Check 'the per-run disposable marker is set on the database' ((Q "SELECT shobj_description(oid, 'pg_database') FROM pg_database WHERE datname = '$Db'") -eq $RunMarker)

    Write-Host ''; Write-Host '=== 2. Database authority: V042 -> SI-1 bootstrap -> V043 -> grants ===' -ForegroundColor Cyan
    $f2a = Run ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_event_type_fence_grants.sql'))); Check 'F2a fence-owner bootstrap' ($f2a.ExitCode -eq 0) $f2a.Output
    $fw = Flyway '042'
    Check 'Flyway V001..V042 from the repository baseline' (($fw -notmatch '(?m)^ERROR') -and ((Q 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '042'))
    Check 'V043 not yet applied, no scheduler role yet' (((Q "SELECT count(*) FROM flyway_schema_history WHERE version = '043'") -eq '0') -and ((Q "SELECT count(*) FROM pg_roles WHERE rolname = '$Scheduler'") -eq '0'))
    $boot = Run ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'))); Check 'committed SI-1 scheduler bootstrap' ($boot.ExitCode -eq 0) $boot.Output
    $posture = Q "SELECT rolcanlogin || '|' || rolsuper || '|' || rolbypassrls || '|' || rolcreatedb || '|' || rolcreaterole || '|' || rolreplication || '|' || rolinherit || '|' || (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid) FROM pg_roles r WHERE rolname = '$Scheduler'"
    Check 'role posture: LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership' ($posture -eq 'true|false|false|false|false|false|false|0') $posture
    $owned = Q "SELECT (SELECT count(*) FROM pg_class WHERE relowner = r.oid) + (SELECT count(*) FROM pg_namespace WHERE nspowner = r.oid) + (SELECT count(*) FROM pg_proc WHERE proowner = r.oid) + (SELECT count(*) FROM pg_type WHERE typowner = r.oid) + (SELECT count(*) FROM pg_database WHERE datdba = r.oid) FROM pg_roles r WHERE rolname = '$Scheduler'"
    Check 'role owns nothing' ($owned -eq '0') $owned
    Check 'role has no password yet (SI-1 sets none)' ((Q "SELECT rolpassword IS NULL FROM pg_authid WHERE rolname = '$Scheduler'") -eq 't')
    $fw = Flyway '043'
    Check 'Flyway applies exactly V043' (($fw -notmatch '(?m)^ERROR') -and ((Q 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '043'))
    Check 'V043 recorded exactly once, successfully' ((Q "SELECT count(*) || '|' || bool_and(success) FROM flyway_schema_history WHERE version = '043'") -eq '1|true')
    Check 'nothing beyond V043 in the history' ((Q "SELECT count(*) FROM flyway_schema_history WHERE version IS NOT NULL AND version::int > 43") -eq '0')
    $create = Run "CREATE ROLE $Api LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '$ApiPw';"
    Check "$Api created out-of-band (disposable)" ($create.ExitCode -eq 0)
    $g1 = Run ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_api_grants.sql'))); Check 'committed API grants' ($g1.ExitCode -eq 0) $g1.Output
    $g2 = Run ([IO.File]::ReadAllText((Join-Path $Operator 'orqentra_scheduler_grants.sql'))); Check 'committed SI-1 scheduler grant normalization' ($g2.ExitCode -eq 0) $g2.Output
    $cols = Q "SELECT coalesce(string_agg(table_name || '.' || column_name || ':' || privilege_type, ',' ORDER BY table_name, column_name, privilege_type), '') FROM information_schema.column_privileges WHERE grantee = '$Scheduler'"
    Check 'four-column authority: SELECT connectors(enabled, id, organization_id, source_system) only' ($cols -eq 'connectors.enabled:SELECT,connectors.id:SELECT,connectors.organization_id:SELECT,connectors.source_system:SELECT') $cols
    Check 'no table-level privilege' ((Q "SELECT count(*) FROM information_schema.role_table_grants WHERE grantee = '$Scheduler'") -eq '0')
    Check 'no write on connectors' ((Q "SELECT has_table_privilege('$Scheduler', 'public.connectors', 'INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER')") -eq 'f')
    $others = Q "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND c.relkind IN ('r','p','v','m','f','S') AND c.relname <> 'connectors' AND (has_any_column_privilege('$Scheduler', c.oid, 'SELECT,INSERT,UPDATE,REFERENCES') OR (c.relkind <> 'S' AND has_table_privilege('$Scheduler', c.oid, 'DELETE,TRUNCATE,TRIGGER')))"
    Check 'no other-table access' ($others -eq '0') $others
    Check 'exactly one scheduler policy (V043) beside tenant_isolation' ((Q "SELECT string_agg(polname, ',' ORDER BY polname) FROM pg_policy WHERE polrelid = 'public.connectors'::regclass") -eq 'orqentra_scheduler_fleet_select,tenant_isolation')
    Check 'the API role has no fleet view and cannot become the scheduler' (((Q "SET ROLE $Api; SELECT count(*) FROM connectors;") -eq '0') -and ((Q "SELECT pg_has_role('$Api', '$Scheduler', 'MEMBER')") -eq 'f'))
    if ($script:Failures -gt 0) { throw 'Database authority is not exact.' }

    Write-Host ''; Write-Host '=== 3. SI-2 credential (temporary DPAPI store, never the profile) ===' -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $Store -Force | Out-Null
    $prov = Invoke-SchedulerTool 'provision-credential' -WithOwner
    Check 'SI-2 provision-credential: stored, set, posture re-asserted, direct login proven' ($prov.ExitCode -eq 0) (($prov.Output -split "`n" | Where-Object { $_ -match 'ERROR' }) -join ' ')
    Check 'credential store created in the isolated directory' (Test-Path -LiteralPath (Join-Path $Store '.orqentra-pg-scheduler.xml'))
    Check 'the stored password is a SCRAM verifier on the role' ((Q "SELECT rolpassword LIKE 'SCRAM-SHA-256`$%' FROM pg_authid WHERE rolname = '$Scheduler'") -eq 't')
    $vr = Invoke-SchedulerTool 'verify-role' -WithOwner
    Check 'SI-2 verify-role' ($vr.ExitCode -eq 0) (($vr.Output -split "`n" | Where-Object { $_ -match 'ERROR' }) -join ' ')
    $vl = Invoke-SchedulerTool 'verify-login'
    Check 'SI-2 verify-login (no owner credential; posture and access matrix as orqentra_scheduler)' ($vl.ExitCode -eq 0) (($vl.Output -split "`n" | Where-Object { $_ -match 'ERROR' }) -join ' ')
    $st = Invoke-SchedulerTool 'status' -WithOwner -Extra @('-IncludeDatabase')
    Check 'SI-2 status: consistent' ($st.Output -match 'state\s+:\s+consistent') ($st.Output -split "`n" | Where-Object { $_ -match 'state' } | Select-Object -First 1)
    Check "the operator's profile scheduler credential is untouched" ($(if (Test-Path -LiteralPath $ProfileStore) { Get-Sha256 $ProfileStore } else { 'absent' }) -eq $profileBefore)
    # For the secret scan ONLY: held in memory, never printed, cleared in `finally`.
    $stored = Import-Clixml -LiteralPath (Join-Path $Store '.orqentra-pg-scheduler.xml')
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($stored.Password)
    try { $SchedPw = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
    $stored = $null
    $dpapiPayload = ([xml](Get-Content -LiteralPath (Join-Path $Store '.orqentra-pg-scheduler.xml') -Raw)).GetElementsByTagName('SS') | Select-Object -First 1 | ForEach-Object { $_.InnerText }

    Write-Host ''; Write-Host '=== 4. Statement attribution on (every password is already set) ===' -ForegroundColor Cyan
    $log = Run "ALTER SYSTEM SET log_statement = 'all';`nALTER SYSTEM SET log_line_prefix = 'si4 user=%u app=%a ';`nSELECT pg_reload_conf();"
    Check 'statement logging enabled on the disposable cluster' ($log.ExitCode -eq 0) $log.Output
    $logSince = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')

    Write-Host ''; Write-Host '=== 5. Launcher fixtures (synthetic only) and build ===' -ForegroundColor Cyan
    $script:Vault = Start-StubVault
    New-Item -ItemType Directory -Path $Corrupt -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $Corrupt '.orqentra-pg-scheduler.xml') -Value $CorruptSentinel -Encoding ASCII
    $EnvFile = Join-Path $Fixture 'si4.env'
    Set-Content -LiteralPath $EnvFile -Encoding ASCII -Value @(
        'CLICKHOUSE_HOST=127.0.0.1', 'CLICKHOUSE_PORT=9', 'CLICKHOUSE_DB=orqentra_si4', 'CLICKHOUSE_USER=si4_fixture',
        "CLICKHOUSE_PASSWORD=$ChPassword", 'POSTGRES_HOST=127.0.0.1', "POSTGRES_PORT=$HostPort", "POSTGRES_DB=$Db")
    $ChildCmd = Join-Path $Fixture 'si4-api-child.cmd'
    Set-Content -LiteralPath $ChildCmd -Encoding ASCII -Value @(
        '@echo off',
        'dotnet test "%ORQ_SI4_TEST_PROJECT%" --no-build --nologo --filter "%ORQ_SI4_FILTER%" --logger "console;verbosity=normal"',
        'exit /b %ERRORLEVEL%')
    $build = Build-Tests
    Check 'test project built (Debug)' ($build.ExitCode -eq 0) (($build.Output -split "`n" | Where-Object { $_ -match 'error' } | Select-Object -First 3) -join ' ')
    if ($script:Failures -gt 0) { throw 'Build failed.' }

    Write-Host ''; Write-Host '=== 6. POLLING-OFF control (committed default; corrupt scheduler store) ===' -ForegroundColor Cyan
    $off = Invoke-Launcher -Polling $false -StoreDir $Corrupt -Filter $OffFilter
    Check 'launcher resolved polling OFF from the committed default' ($off.Output -match 'Odoo polling: disabled')
    Check 'launcher did not verify, load or inject any scheduler credential' ($off.Output -notmatch 'Scheduler database identity')
    Check "polling-off rehearsal passed ($($off.Summary))" ($off.ExitCode -eq 0 -and $off.Failed -eq 0 -and $off.Passed -eq $OffTests -and $off.Skipped -eq 0) (($off.FailedTests -join ', ') + ' ' + ((($off.Output -split "`n") | Select-String -Pattern 'Error Message:|ERROR:' -Context 0, 2 | Select-Object -First 3 | ForEach-Object { ($_.Line + ' ' + ($_.Context.PostContext -join ' ')).Trim() }) -join ' / '))
    if ($off.Failed -ne 0 -or $off.Passed -ne $OffTests) { Write-Host (Show-Tail $off.Output) -ForegroundColor DarkGray }
    Check 'the corrupt store was never read or rewritten' (((Get-Content -LiteralPath (Join-Path $Corrupt '.orqentra-pg-scheduler.xml') -Raw).Trim()) -eq $CorruptSentinel)
    Check 'no orqentra_scheduler session and no leader lock after the control' (((Q "SELECT count(*) FROM pg_stat_activity WHERE usename = '$Scheduler'") -eq '0') -and ((Q "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND classid::bigint = 1330795859") -eq '0'))

    Write-Host ''; Write-Host '=== 7. POLLING-ON rehearsal (Odoo__PollingEnabled override; SI-2 credential injected) ===' -ForegroundColor Cyan
    $on = Invoke-Launcher -Polling $true -StoreDir $Store -Filter $OnFilter
    Check 'launcher resolved polling ON from the environment override' ($on.Output -match 'Odoo polling: ENABLED \(environment Odoo__PollingEnabled\)')
    Check 'launcher verified and injected the orqentra_scheduler credential' ($on.Output -match 'Scheduler database identity: orqentra_scheduler \(verified')
    Check "polling-on rehearsal passed ($($on.Summary))" ($on.ExitCode -eq 0 -and $on.Failed -eq 0 -and $on.Passed -eq $OnTests -and $on.Skipped -eq 0) (($on.FailedTests -join ', ') + ' ' + ((($on.Output -split "`n") | Select-String -Pattern 'Error Message:' -Context 0, 2 | Select-Object -First 3 | ForEach-Object { ($_.Context.PostContext -join ' ').Trim() }) -join ' / '))

    if ($on.Failed -ne 0 -or $on.Passed -ne $OnTests) { Write-Host (Show-Tail $on.Output 60) -ForegroundColor DarkGray }

    Write-Host ''; Write-Host '=== 8. Statement attribution: the scheduler pool did only scheduler work ===' -ForegroundColor Cyan
    $dbLog = @(& docker logs --since $logSince $Container 2>&1 | ForEach-Object { "$_" })
    $script:Outputs.Add(($dbLog -join "`n"))
    $entries = New-Object System.Collections.Generic.List[object]
    foreach ($line in $dbLog) {
        if ($line -match 'si4 user=(\S*) app=(\S*) (LOG|ERROR|DETAIL|STATEMENT|WARNING|FATAL):\s+(.*)$') {
            $entries.Add([pscustomobject]@{ User = $Matches[1]; App = $Matches[2]; Level = $Matches[3]; Text = $Matches[4] })
        } elseif ($entries.Count -gt 0) {
            $entries[$entries.Count - 1].Text += "`n" + $line
        }
    }
    $statements = @($entries | Where-Object { $_.Level -eq 'LOG' -and $_.Text -match '^(statement|execute [^:]*):\s' } |
        ForEach-Object { [pscustomobject]@{ User = $_.User; App = $_.App; Sql = ($_.Text -replace '^(statement|execute [^:]*):\s', '').Trim() } })
    $schedulerApp = @($statements | Where-Object { $_.App -eq 'orqentra-scheduler' })
    Check "statements were logged ($($statements.Count) total, $($schedulerApp.Count) by the scheduler pool)" ($statements.Count -gt 0 -and $schedulerApp.Count -gt 0)
    Check 'every scheduler-pool statement ran as orqentra_scheduler (no fallback identity)' (@($schedulerApp | Where-Object { $_.User -ne $Scheduler }).Count -eq 0)
    $allowed = @('SELECT session_user::text, current_user::text', 'SELECT r.rolcanlogin,', 'SELECT count(c.id), count(c.organization_id)',
                 'SELECT pg_try_advisory_lock(', 'SELECT c.organization_id, c.id FROM public.connectors c WHERE c.source_system = $1 AND c.enabled = true ORDER BY c.organization_id, c.id',
                 'SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_locks', 'SELECT pg_advisory_unlock(')
    $publicTables = @((Q "SELECT string_agg(relname, ',') FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND relkind IN ('r','p','v','m') AND relname <> 'connectors'") -split ',')
    $tableRx = '\b(' + (($publicTables | Where-Object { $_ } | ForEach-Object { [regex]::Escape($_) }) -join '|') + '|connectors)\b'
    $unexpected = @($schedulerApp | Where-Object {
        $sql = $_.Sql
        $known = @($allowed | Where-Object { $sql.StartsWith($_, [StringComparison]::Ordinal) }).Count -gt 0
        # Otherwise only a driver catalog bootstrap is acceptable: no application relation, no write.
        $catalogOnly = ($sql -notmatch $tableRx) -and ($sql -notmatch '(?i)^\s*(INSERT|UPDATE|DELETE|TRUNCATE|CREATE|ALTER|DROP|GRANT|SET\s+ROLE|COPY)\b')
        -not ($known -or $catalogOnly)
    })
    Check 'every scheduler-pool statement is identity / posture / leader lock / fleet read (or driver catalog)' ($unexpected.Count -eq 0) (($unexpected | Select-Object -First 3 | ForEach-Object { $_.Sql.Substring(0, [Math]::Min(80, $_.Sql.Length)) }) -join ' || ')
    foreach ($needed in 'SELECT pg_try_advisory_lock(', 'SELECT c.organization_id, c.id FROM public.connectors c', 'SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_locks', 'SELECT pg_advisory_unlock(') {
        Check "  the scheduler pool ran: $needed..." (@($schedulerApp | Where-Object { $_.Sql.StartsWith($needed, [StringComparison]::Ordinal) }).Count -gt 0)
    }
    Check 'the H1b ownership read ran as orqentra_api' (@($statements | Where-Object { $_.User -eq $Api -and $_.Sql -match '^SELECT c\.source_system,' -and $_.Sql -match 'WHERE c\.id = \$1 AND c\.organization_id = \$2' }).Count -gt 0)
    Check 'scheduled run rows were created by orqentra_api' (@($statements | Where-Object { $_.User -eq $Api -and $_.Sql -match 'INSERT INTO odoo_sync_runs' }).Count -gt 0)
    Check 'the scheduler pool never touched run history, configuration or credentials' (@($schedulerApp | Where-Object { $_.Sql -match '(?i)odoo_sync_runs|credential_ref|configuration|event_type_definitions|ues_mapping' }).Count -eq 0)

    Write-Host ''; Write-Host '=== 9. State after the rehearsal ===' -ForegroundColor Cyan
    $vr2 = Invoke-SchedulerTool 'verify-role' -WithOwner
    Check 'SI-2 verify-role still passes: every drift injected by the rehearsal was restored exactly' ($vr2.ExitCode -eq 0) (($vr2.Output -split "`n" | Where-Object { $_ -match 'ERROR' }) -join ' ')
    Check 'no leader lock and no scheduler session left behind' (((Q "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND classid::bigint = 1330795859") -eq '0') -and ((Q "SELECT count(*) FROM pg_stat_activity WHERE usename = '$Scheduler'") -eq '0'))
    Check 'no durable scheduler lock row: the scheduler role still writes nothing' ((Q "SELECT count(*) FROM information_schema.role_table_grants WHERE grantee = '$Scheduler'") -eq '0')

    if ($MutationProbes) {
        Write-Host ''; Write-Host '=== 10. Mutation probes (production source, restored byte-identically) ===' -ForegroundColor Cyan
        $src = Join-Path $ApiProj 'Connectors'
        $probes = @(
            @{ Name = 'leader lock bypassed (both replicas lead)'; File = 'Scheduling\SchedulerDatabaseContract.cs'; Find = 'SELECT pg_try_advisory_lock(@ns, @key)'; Replace = 'SELECT (@ns::int IS NOT NULL AND @key::int IS NOT NULL)'; Phase = 'on' }
            @{ Name = 'scheduler identity replaced by the API identity'; File = 'Scheduling\SchedulerDatabaseContract.cs'; Find = 'ConnectionStringName = "Scheduler"'; Replace = 'ConnectionStringName = "Postgres"'; Phase = 'on' }
            @{ Name = 'candidate carries configuration data'; File = 'Scheduling\SchedulerDatabaseContract.cs'; Find = '"SELECT c.organization_id, c.id FROM public.connectors c " +'; Replace = '"SELECT c.organization_id, c.id, c.configuration FROM public.connectors c " +'; Phase = 'on' }
            @{ Name = 'tenant hand-off removed (organization not from the fleet)'; File = 'Odoo\OdooSchedulerService.cs'; Find = 'var organizationId = candidate.OrganizationId.ToString("D");'; Replace = 'var organizationId = Guid.NewGuid().ToString("D");'; Phase = 'on' }
            @{ Name = 'Scheduled trigger changed to Manual'; File = 'Odoo\OdooSchedulerService.cs'; Find = 'Trigger = ConnectorSyncTrigger.Scheduled }'; Replace = 'Trigger = ConnectorSyncTrigger.Manual }'; Phase = 'on' }
            @{ Name = 'H1b state eligibility bypassed for operational runs'; File = 'Framework\Execution\ConnectorExecutionEligibilityService.cs'; Find = 'if (intent == Intent.Operational'; Replace = 'if (intent == Intent.DesiredForVerification'; Phase = 'on' }
            @{ Name = 'D-SI-1 removed (disabled-race candidate reaches source)'; File = 'Framework\Execution\ConnectorOperationOrchestrator.cs'; Find = 'if (!resolution.Enabled)'; Replace = 'if (!resolution.Enabled && context.ConnectorId is null)'; Phase = 'on' }
            @{ Name = 'Polling=false still builds the scheduler identity'; File = 'Odoo\OdooSchedulerService.cs'; Find = 'if (!_options.PollingEnabled)'; Replace = 'if (!_options.PollingEnabled && _options.PollingIntervalMinutes < 0)'; Phase = 'off' }
            @{ Name = 'Polling advertised without a verified scheduler'; File = 'Scheduling\SchedulerRuntimeStatus.cs'; Find = 'State == SchedulerRuntimeState.Verified'; Replace = 'State != SchedulerRuntimeState.Disabled'; Phase = 'on' }
        )
        foreach ($p in $probes) {
            $path = Join-Path $src $p.File
            $original = [IO.File]::ReadAllBytes($path)
            $originalSha = Get-Sha256 $path
            try {
                $hasBom = $original.Length -ge 3 -and $original[0] -eq 0xEF -and $original[1] -eq 0xBB -and $original[2] -eq 0xBF
                $text = [Text.UTF8Encoding]::new($false).GetString($original, $(if ($hasBom) { 3 } else { 0 }), $original.Length - $(if ($hasBom) { 3 } else { 0 }))
                $count = ([regex]::Matches($text, [regex]::Escape($p.Find))).Count
                if ($count -ne 1) { Check "probe target unique: $($p.Name)" $false "found $count"; continue }
                $mutated = $text.Replace($p.Find, $p.Replace)
                [IO.File]::WriteAllText($path, $mutated, [Text.UTF8Encoding]::new($hasBom))
                $mb = Build-Tests
                if ($mb.ExitCode -ne 0) { Check "probe compiles: $($p.Name)" $false 'the mutation did not compile'; continue }
                $r = $(if ($p.Phase -eq 'off') { Invoke-Launcher -Polling $false -StoreDir $Corrupt -Filter $OffFilter } else { Invoke-Launcher -Polling $true -StoreDir $Store -Filter $OnFilter })
                $caught = ($r.Failed -gt 0)
                Check "CAUGHT: $($p.Name) -> $(if ($r.FailedTests.Count) { $r.FailedTests -join ', ' } else { 'no failing test' })" $caught $r.Summary
            }
            finally {
                [IO.File]::WriteAllBytes($path, $original)
                Check "  restored byte-identically: $($p.File)" ((Get-Sha256 $path) -eq $originalSha)
            }
        }
        $rb = Build-Tests
        Check 'clean rebuild after every probe was restored' ($rb.ExitCode -eq 0)
        $vr3 = Invoke-SchedulerTool 'verify-role' -WithOwner
        Check 'SI-2 verify-role after the probes: exact posture' ($vr3.ExitCode -eq 0)
    }

    Write-Host ''; Write-Host '=== 11. Secret scan of every output and the database log ===' -ForegroundColor Cyan
    $all = ($script:Outputs -join "`n")
    foreach ($s in @(@{ N = 'owner password'; V = $OwnerPw }, @{ N = 'API password'; V = $ApiPw }, @{ N = 'scheduler password'; V = $SchedPw },
                     @{ N = 'DPAPI payload'; V = $dpapiPayload }, @{ N = 'synthetic Vault token'; V = $VaultToken },
                     @{ N = 'synthetic IAM secret'; V = $IamSecret }, @{ N = 'synthetic ClickHouse password'; V = $ChPassword })) {
        Check "no $($s.N) in any output" ((-not $s.V) -or ($all.IndexOf($s.V, [StringComparison]::Ordinal) -lt 0))
    }
    Check 'no fixture source credential in any output' ($all -notmatch 'si4-fixture-key-')
    Check 'no connection string in any output' ($all -notmatch '(?i)(Password|Pwd)=[^;\s]+')
}
finally {
    Write-Host ''; Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    if ($script:Vault) { try { $script:Vault.Listener.Stop(); $script:Vault.Listener.Close(); $script:Vault.PowerShell.Dispose() } catch { } }
    Remove-Disposable
    Check 'disposable cluster removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Remove-Item -LiteralPath $Fixture -Recurse -Force -ErrorAction SilentlyContinue
    Check 'temporary credential store and fixtures removed' (-not (Test-Path -LiteralPath $Fixture))
    Check "the operator's profile scheduler credential is unchanged" ($(if (Test-Path -LiteralPath $ProfileStore) { Get-Sha256 $ProfileStore } else { 'absent' }) -eq $profileBefore)
    Check 'V043 is still the frozen bytes' ((Get-Sha256 $V043) -eq $V043Sha)
    $OwnerPw = $null; $ApiPw = $null; $SchedPw = $null; $dpapiPayload = $null
    Remove-Item Env:PGPASSWORD, Env:FLYWAY_PASSWORD, Env:POSTGRES_PASSWORD -ErrorAction SilentlyContinue
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
