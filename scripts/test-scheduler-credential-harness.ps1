<#
.SYNOPSIS
    Connector Scheduler Identity SI-2 - DISPOSABLE end-to-end proof of the orqentra_scheduler credential tooling
    (scripts/scheduler-db-credential.ps1) and the polling-aware launcher injection (scripts/run-api-local.ps1).
.DESCRIPTION
    REAL DEVELOPMENT IS NEVER CONTACTED. A labelled postgres:16-alpine container on its own network (no published port),
    per-run owner / fixture secrets (never printed), DPAPI stores in TEMPORARY directories only (the operator's
    $HOME\.orqentra-pg-scheduler.xml is never read or written and must stay absent), a stub Vault, a FAKE `dotnet` child.
    The tools under test are the COMMITTED tools, pointed at the disposable cluster through their ordinary parameters.

    PROVES:
      A. provisioning REFUSES a database without V043 (and the V042-only side database), a store that cannot be written,
         and an ALTER that fails - leaving no password and no stored credential;
      B. on the exact SI-1 posture it sets ONLY the password (attributes, memberships, ownership, policies and grants
         byte-identical), stores it DPAPI-encrypted, and proves a scram login; a second provision is refused;
      C. verify-role / verify-login / status never mutate (the stored verifier hash is unchanged); the login reads the
         four-column fleet of BOTH organizations without tenant context and is denied everything else;
      D. the drift matrix (SUPERUSER, BYPASSRLS, CREATEDB, CREATEROLE, REPLICATION, INHERIT, membership, ownership,
         policy missing / PUBLIC / wrong role, FORCE RLS off, RLS off, table SELECT, extra column, write, history grant,
         schema CREATE) is refused by verify-login, each restored;
      E. a stale password, a corrupt file, a file written for another role and the scheduler file offered as the API
         credential are all refused without rewriting anything; rotation converges; an interrupted promotion is
         reported and converges; a failed post-provision proof is reported, never silent; no temp or plaintext remains;
      F. the launcher with polling ON injects ConnectionStrings__Scheduler (orqentra_scheduler, exact hash) into the API
         child beside the unchanged orqentra_api connection, and the calling session keeps neither; with polling ON it
         refuses BEFORE the child for a missing / corrupt / stale credential, a wrong or V042 database, a broad grant,
         BYPASSRLS and an unreachable database; with polling OFF it starts the child with no scheduler connection even
         when the scheduler database is unreachable and the store is corrupt.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Continue'
$RepoRoot   = Split-Path -Parent $PSScriptRoot
$Container  = 'orqentra-scheduler-credential-disposable'
$Network    = 'orqentra-scheduler-credential-net'
$Label      = 'orqentra.harness=scheduler-credential'
$Owner      = 'orqentra_dev'
$Db         = 'orqentra_scheduler_credential_test'
$DbV042     = 'orqentra_scheduler_v042_test'
$DbOther    = 'orqentra_scheduler_other_test'
$Role       = 'orqentra_scheduler'
$Operator   = Join-Path $RepoRoot 'infra\docker\postgres\operator'
$Tool       = Join-Path $PSScriptRoot 'scheduler-db-credential.ps1'
$Launcher   = Join-Path $PSScriptRoot 'run-api-local.ps1'
$InitDir    = Join-Path $RepoRoot 'infra\docker\postgres\init'
$ProfileStore = Join-Path $env:USERPROFILE '.orqentra-pg-scheduler.xml'
if ($Container -notmatch 'disposable$' -or $Db -notmatch '_test$' -or $DbV042 -notmatch '_test$' -or $DbOther -notmatch '_test$') {
    throw 'Refusing to run: the target is not unmistakably disposable.'
}

$script:Failures = 0; $script:Checks = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $script:Checks++
    if ($Ok) { Write-Host "  PASS  $Name" -ForegroundColor Green }
    else { Write-Host "  FAIL  $Name" -ForegroundColor Red; if ($Detail) { Write-Host "        $Detail" -ForegroundColor DarkGray }; $script:Failures++ }
}
function NewPw { 'p' + [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N').Substring(0, 8) }
$OwnerPw = NewPw
$Work = Join-Path ([IO.Path]::GetTempPath()) ('orq-si2-' + [guid]::NewGuid().ToString('N').Substring(0, 10))
New-Item -ItemType Directory -Path $Work | Out-Null
$Store = Join-Path $Work 'store'; New-Item -ItemType Directory -Path $Store | Out-Null
$StoreFile = Join-Path $Store '.orqentra-pg-scheduler.xml'

function Sql { param([string]$Database, [string]$Statement)
    $env:PGPASSWORD = $OwnerPw
    $o = (& docker exec -e PGPASSWORD $Container psql -h 127.0.0.1 -U $Owner -d $Database -v ON_ERROR_STOP=1 -qAt -c $Statement 2>&1 | ForEach-Object { "$_" } | Out-String).Trim()
    $env:PGPASSWORD = $null; return $o }
function SqlFile { param([string]$Database, [string]$Path)
    $env:PGPASSWORD = $OwnerPw
    $o = @([IO.File]::ReadAllText($Path) | & docker exec -i -e PGPASSWORD $Container psql -h 127.0.0.1 -U $Owner -d $Database -v ON_ERROR_STOP=1 -q -f - 2>&1 | ForEach-Object { "$_" }); $c = $LASTEXITCODE
    $env:PGPASSWORD = $null; return [pscustomobject]@{ Out = ($o -join "`n"); Code = $c } }
function Flyway { param([string]$Database, [string]$Target)
    $env:FLYWAY_PASSWORD = $OwnerPw
    $a = @('run', '--rm', '-e', 'FLYWAY_PASSWORD', '--network', $Network, '-v', "$RepoRoot\migrations\postgresql:/flyway/sql:ro", 'flyway/flyway:10',
           "-url=jdbc:postgresql://${Container}:5432/$Database", "-user=$Owner", '-connectRetries=10')
    if ($Target) { $a += "-target=$Target" }
    $o = @(& docker @($a + 'migrate') 2>&1 | ForEach-Object { "$_" }); $c = $LASTEXITCODE
    $env:FLYWAY_PASSWORD = $null; return [pscustomobject]@{ Out = ($o -join "`n"); Code = $c } }
# The committed tool in a child process. The owner password reaches it ONLY when -AsOwner (PGPASSWORD, by environment).
function Tool { param([string]$Action, [string]$Database = $Db, [string]$StoreDir = $Store, [switch]$AsOwner, [string[]]$Extra = @(), [string]$Docker)
    $a = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $Tool, '-Action', $Action, '-PostgresContainer', $Container,
           '-Database', $Database, '-StoreDir', $StoreDir, '-AllowNonDevDatabase') + $Extra
    if ($Docker) { $a += @('-DockerCommand', $Docker) }
    if ($AsOwner) { $env:PGPASSWORD = $OwnerPw }
    try { $o = @(& powershell.exe @a 2>&1 | ForEach-Object { "$_" }); $c = $LASTEXITCODE }
    finally { $env:PGPASSWORD = $null }
    return [pscustomobject]@{ Out = ($o -join "`n"); Code = $c } }
function Err { param([string]$Text) (($Text -split "`n") | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1) }
function PwState { Sql $Db "SELECT CASE WHEN rolpassword IS NULL THEN 'none' ELSE md5(rolpassword) END FROM pg_authid WHERE rolname = '$Role'" }
$SurfaceSql = @"
SELECT r.rolcanlogin || '|' || r.rolsuper || '|' || r.rolbypassrls || '|' || r.rolcreatedb || '|' || r.rolcreaterole || '|' || r.rolreplication || '|' || r.rolinherit
  || '#' || (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid)
  || '#' || coalesce((SELECT string_agg(table_name || '.' || column_name || ':' || privilege_type, ',' ORDER BY 1) FROM information_schema.column_privileges WHERE grantee = '$Role'), '')
  || '#' || coalesce((SELECT string_agg(table_name || ':' || privilege_type, ',' ORDER BY 1) FROM information_schema.role_table_grants WHERE grantee = '$Role'), '')
  || '#' || (SELECT string_agg(polname || ':' || polcmd::text || ':' || polroles::text || ':' || pg_get_expr(polqual, polrelid), ',' ORDER BY polname) FROM pg_policy WHERE polrelid = 'public.connectors'::regclass)
  || '#' || (SELECT relrowsecurity::text || relforcerowsecurity::text FROM pg_class WHERE oid = 'public.connectors'::regclass)
FROM pg_roles r WHERE r.rolname = '$Role'
"@
function Surface { Sql $Db $SurfaceSql }
function StoredPassword { param([string]$Path = $StoreFile)
    $s = Import-Clixml -LiteralPath $Path
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s.Password)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) } }
function SchedSql { param([string]$Password, [string]$Statement)
    $env:PGPASSWORD = $Password
    $o = @(& docker exec -e PGPASSWORD $Container psql -h $Container -U $Role -d $Db -v ON_ERROR_STOP=1 -qAt -c $Statement 2>&1 | ForEach-Object { "$_" }); $c = $LASTEXITCODE
    $env:PGPASSWORD = $null; return [pscustomobject]@{ Out = (($o -join "`n").Trim()); Code = $c } }
function Sha([string]$t) { $h = [Security.Cryptography.SHA256]::Create(); try { -join ($h.ComputeHash([Text.Encoding]::UTF8.GetBytes($t)) | ForEach-Object { $_.ToString('x2') }) } finally { $h.Dispose() } }
function Remove-Disposable {
    foreach ($id in @(& docker ps -aq --filter "label=$Label" 2>$null)) { if ($id) { & docker rm -f $id 2>&1 | Out-Null } }
    foreach ($n in @(& docker network ls -q --filter "label=$Label" 2>$null)) { if ($n) { & docker network rm $n 2>&1 | Out-Null } }
}

# A docker stand-in for failure windows: forwards to docker unless the SQL on stdin matches ORQ_SI2_FAIL_PATTERN.
$StandIn = Join-Path $Work 'docker-standin.ps1'
Set-Content -LiteralPath $StandIn -Encoding ASCII -Value @'
$sql = [Console]::In.ReadToEnd()
if ($env:ORQ_SI2_FAIL_PATTERN -and $sql -match $env:ORQ_SI2_FAIL_PATTERN) { [Console]::Error.WriteLine('stand-in: simulated failure'); exit 1 }
$sql | & docker @args
exit $LASTEXITCODE
'@

# -- Launcher fixtures: stub Vault, fixture .env, fake dotnet ----------------------------------------
function Start-StubVault {
    $listener = [System.Net.HttpListener]::new()
    $port = Get-Random -Minimum 25000 -Maximum 25999
    $listener.Prefixes.Add("http://127.0.0.1:$port/"); $listener.Start()
    $ps = [powershell]::Create()
    $ps.AddScript({ param($l) while ($l.IsListening) { try { $ctx = $l.GetContext(); $b = [Text.Encoding]::UTF8.GetBytes('{"initialized":true,"sealed":false,"t":1,"n":1}'); $ctx.Response.ContentType = 'application/json'; $ctx.Response.ContentLength64 = $b.Length; $ctx.Response.OutputStream.Write($b, 0, $b.Length); $ctx.Response.Close() } catch { break } } }).AddArgument($listener) | Out-Null
    $null = $ps.BeginInvoke()
    return [pscustomobject]@{ Listener = $listener; PowerShell = $ps; Address = "http://127.0.0.1:$port" }
}
function New-LauncherEnv { param([string]$Database)
    $p = Join-Path $Work "launcher-$Database.env"
    [IO.File]::WriteAllText($p, "CLICKHOUSE_HOST=localhost`nCLICKHOUSE_PORT=8123`nCLICKHOUSE_DB=si2fixture`nCLICKHOUSE_USER=si2fixture`nCLICKHOUSE_PASSWORD=SENTINEL-SI2-CH-41d0`nPOSTGRES_HOST=si2-host`nPOSTGRES_PORT=55999`nPOSTGRES_DB=$Database`n")
    return $p }
$FakeChild = Join-Path $Work 'fake-api-child.ps1'
Set-Content -LiteralPath $FakeChild -Encoding ASCII -Value @'
$s = [Environment]::GetEnvironmentVariable('ConnectionStrings__Scheduler'); $p = [Environment]::GetEnvironmentVariable('ConnectionStrings__Postgres')
function Get-ConnUser([string]$c) { if ($c -match 'Username=([^;]+)') { $Matches[1] } else { '' } }
function Get-ConnHash([string]$c) { if (-not $c) { return '' }; $h = [Security.Cryptography.SHA256]::Create(); try { -join ($h.ComputeHash([Text.Encoding]::UTF8.GetBytes($c)) | ForEach-Object { $_.ToString('x2') }) } finally { $h.Dispose() } }
[ordered]@{ scheduler_present = [bool]$s; scheduler_user = (Get-ConnUser $s); scheduler_sha256 = (Get-ConnHash $s)
            postgres_present = [bool]$p; postgres_user = (Get-ConnUser $p); postgres_sha256 = (Get-ConnHash $p)
            scheduler_password_var = [bool][Environment]::GetEnvironmentVariable('ORQENTRA_PG_SCHEDULER_PASSWORD')
            polling = [Environment]::GetEnvironmentVariable('Odoo__PollingEnabled') } | ConvertTo-Json | Set-Content -LiteralPath $env:ORQ_FAKE_CHILD_OUT -Encoding ASCII
exit 0
'@
$FakeDotnet = Join-Path $Work 'fake-dotnet.cmd'
Set-Content -LiteralPath $FakeDotnet -Encoding ASCII -Value "@powershell -NoProfile -ExecutionPolicy Bypass -File `"$FakeChild`" %*"
$ChildOut = Join-Path $Work 'child.json'
$ApiPgSentinel = 'SENTINEL-SI2-API-PG-PASSWORD-5be1'
$LauncherEnvVars = @{
    ORQENTRA_VAULT_APP_TOKEN = 'SENTINEL-SI2-APP-TOKEN-0c3f'; ORQENTRA_PG_APP_PASSWORD = $ApiPgSentinel
    Jwt__PublicKey = "-----BEGIN PUBLIC KEY-----`nSENTINEL-SI2-PUBLIC-KEY`n-----END PUBLIC KEY-----"; Jwt__Issuer = 'orqentra-iam-si2-fixture'
    IamServiceToken__ClientId = 'sentinel-si2-sp-client'; IamServiceToken__ClientSecret = 'SENTINEL-SI2-SP-SECRET-00112233445566778899aabbccddeeff0011223344'
    ORQ_FAKE_CHILD_OUT = $ChildOut
}
# Runs the launcher in a CHILD session (-Command), then reports whether that session still holds the scheduler secret.
function Launch { param([string]$Database = $Db, [string]$StoreDir = $Store, [string]$Polling = 'true', [string]$PgContainer = $Container)
    Remove-Item -LiteralPath $ChildOut -Force -ErrorAction SilentlyContinue
    $envFile = New-LauncherEnv $Database
    $saved = @{}
    $vars = $LauncherEnvVars.Clone(); $vars['Odoo__PollingEnabled'] = $Polling
    foreach ($k in $vars.Keys) { $saved[$k] = [Environment]::GetEnvironmentVariable($k, 'Process'); [Environment]::SetEnvironmentVariable($k, $vars[$k], 'Process') }
    $port = & { $l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0); $l.Start(); try { ([System.Net.IPEndPoint]$l.LocalEndpoint).Port } finally { $l.Stop() } }
    $cmd = "& '$Launcher' -EnvFile '$envFile' -VaultAddress '$($script:Vault.Address)' -SkipBuild -Port $port -AllowNonDevDatabase " +
           "-SchedulerPostgresContainer '$PgContainer' -SchedulerCredentialStoreDir '$StoreDir' -DotnetCommand '$FakeDotnet'; " +
           "Write-Output ('LAUNCHER_EXIT=' + `$LASTEXITCODE); " +
           "Write-Output ('AFTER_SCHED_CONN=' + [bool][Environment]::GetEnvironmentVariable('ConnectionStrings__Scheduler')); " +
           "Write-Output ('AFTER_SCHED_PW=' + [bool][Environment]::GetEnvironmentVariable('ORQENTRA_PG_SCHEDULER_PASSWORD'))"
    try { $o = (@(& powershell.exe -NoProfile -ExecutionPolicy Bypass -Command $cmd 2>&1 | ForEach-Object { "$_" }) -join "`n") }
    finally { foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k], 'Process') } }
    $child = if (Test-Path -LiteralPath $ChildOut) { Get-Content -LiteralPath $ChildOut -Raw | ConvertFrom-Json } else { $null }
    return [pscustomobject]@{ Out = $o; Child = $child; Exit = $(if ($o -match 'LAUNCHER_EXIT=(\d+)') { [int]$Matches[1] } else { -1 })
                              ParentConn = ($o -match 'AFTER_SCHED_CONN=True'); ParentPw = ($o -match 'AFTER_SCHED_PW=True') }
}
function Expect-LaunchRefused { param([string]$Name, [hashtable]$P = @{})
    $r = Launch @P
    Check "launcher, polling ON, REFUSES before the API child: $Name" (($r.Exit -ne 0) -and ($null -eq $r.Child) -and ($r.Out -match 'NOT started') -and ($r.Out -notmatch 'Launching Orqentra API')) (Err $r.Out)
    return $r
}

$profileBefore = Test-Path -LiteralPath $ProfileStore
$script:Vault = $null
try {
    Write-Host ''; Write-Host '=== 0. Pre-flight ===' -ForegroundColor Cyan
    foreach ($f in $Tool, $Launcher, (Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'), (Join-Path $Operator 'orqentra_scheduler_grants.sql')) { Check "present: $(Split-Path -Leaf $f)" (Test-Path -LiteralPath $f) }
    Check 'V043 is the frozen bytes' ((Get-FileHash -LiteralPath (Join-Path $RepoRoot 'migrations\postgresql\V043__scheduler_enumeration_policy.sql') -Algorithm SHA256).Hash.ToLowerInvariant() -eq 'bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d')
    Check "the operator's profile scheduler credential is absent (and will not be touched)" (-not $profileBefore)
    if ($script:Failures -gt 0) { throw 'Pre-flight failed.' }
    Remove-Disposable

    Write-Host ''; Write-Host '=== 1. Disposable cluster; V042 side database; fixtures ===' -ForegroundColor Cyan
    & docker network create --label $Label $Network 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $OwnerPw
    & docker run -d --name $Container --label $Label --network $Network -e "POSTGRES_USER=$Owner" -e 'POSTGRES_PASSWORD' -e "POSTGRES_DB=$Db" `
        -v "${InitDir}:/docker-entrypoint-initdb.d:ro" postgres:16-alpine 2>&1 | Out-Null
    $env:POSTGRES_PASSWORD = $null
    $ready = $false; for ($i = 0; $i -lt 90 -and -not $ready; $i++) { Start-Sleep -Milliseconds 1000; $ready = ((Sql $Db 'SELECT 1') -eq '1') }
    Check 'disposable cluster ready, no published port' ($ready -and ((& docker inspect -f '{{json .HostConfig.PortBindings}}' $Container) -in '{}', 'null'))
    Check 'fresh: no `orqentra` database, no scheduler role' (((Sql $Db "SELECT count(*) FROM pg_database WHERE datname = 'orqentra'") -eq '0') -and ((Sql $Db "SELECT count(*) FROM pg_roles WHERE rolname = '$Role'") -eq '0'))
    if ($script:Failures -gt 0) { throw 'Refusing to continue: not provably disposable.' }
    $null = SqlFile $Db (Join-Path $Operator 'orqentra_event_type_fence_grants.sql')
    $f = Flyway $Db '042'; Check 'main database at V042' (($f.Code -eq 0) -and ((Sql $Db 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '042')) (Err $f.Out)
    $null = Sql $Db "CREATE DATABASE $DbV042"; $null = Sql $Db "CREATE DATABASE $DbOther"
    $f2 = Flyway $DbV042 '042'; Check 'side database at V042 (no V043)' (($f2.Code -eq 0) -and ((Sql $DbV042 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '042'))
    Set-Content -LiteralPath (Join-Path $Work 'seed.sql') -Encoding UTF8 -Value @"
TRUNCATE connector_event_type_declaration_generations, connectors CASCADE;
INSERT INTO organizations (id, name, slug, region, plan_id) SELECT '5c2ed000-0000-4000-8000-0000000000a1', 'SI-2 Org A', 'si2-a', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO organizations (id, name, slug, region, plan_id) SELECT '5c2ed000-0000-4000-8000-0000000000b2', 'SI-2 Org B', 'si2-b', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1;
INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions, enabled) VALUES
  ('5c2ec000-0000-4000-8000-0000000000a1', '5c2ed000-0000-4000-8000-0000000000a1', 'erp', 'odoo', 'vault://si2/a1', 'polling',
    '[{"event_type":"sale_order_created","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_confirmed","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_cancelled","default_category":"commercial","default_subcategory":"sales","default_severity":"info"}]'::jsonb, true),
  ('5c2ec000-0000-4000-8000-0000000000a2', '5c2ed000-0000-4000-8000-0000000000a1', 'erp', 'odoo', 'vault://si2/a2', 'polling',
    '[{"event_type":"sale_order_created","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_confirmed","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_cancelled","default_category":"commercial","default_subcategory":"sales","default_severity":"info"}]'::jsonb, false),
  ('5c2ec000-0000-4000-8000-0000000000a3', '5c2ed000-0000-4000-8000-0000000000a1', 'erp', 'dynamics365_business_central', 'vault://si2/a3', 'polling',
    '[{"event_type":"sales_order_upserted","default_category":"commercial","default_subcategory":"sales_order","default_severity":"info"},{"event_type":"inventory_ledger_entry_upserted","default_category":"inventory","default_subcategory":"item_ledger_entry","default_severity":"info"}]'::jsonb, true),
  ('5c2ec000-0000-4000-8000-0000000000b1', '5c2ed000-0000-4000-8000-0000000000b2', 'erp', 'odoo', 'vault://si2/b1', 'polling',
    '[{"event_type":"sale_order_created","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_confirmed","default_category":"commercial","default_subcategory":"sales","default_severity":"info"},{"event_type":"sale_order_cancelled","default_category":"commercial","default_subcategory":"sales","default_severity":"info"}]'::jsonb, true),
  ('5c2ec000-0000-4000-8000-0000000000b2', '5c2ed000-0000-4000-8000-0000000000b2', 'erp', 'dynamics365_business_central', 'vault://si2/b2', 'polling',
    '[{"event_type":"sales_order_upserted","default_category":"commercial","default_subcategory":"sales_order","default_severity":"info"},{"event_type":"inventory_ledger_entry_upserted","default_category":"inventory","default_subcategory":"item_ledger_entry","default_severity":"info"}]'::jsonb, false);
"@
    $seed = SqlFile $Db (Join-Path $Work 'seed.sql')
    Check 'fixtures: 2 organizations, 5 connectors' (($seed.Code -eq 0) -and ((Sql $Db 'SELECT count(*) || chr(124) || count(DISTINCT organization_id) FROM connectors') -eq '5|2')) (Err $seed.Out)

    Write-Host ''; Write-Host '=== 2. A: provisioning refuses without the SI-1 authority ===' -ForegroundColor Cyan
    $b = SqlFile $Db (Join-Path $Operator 'orqentra_scheduler_bootstrap.sql'); Check 'SI-1 bootstrap: role exists, no password' (($b.Code -eq 0) -and ((PwState) -eq 'none'))
    $a1 = Tool 'provision-credential' -AsOwner
    Check 'REFUSED on V042 (no V043 policy, no grants): posture mismatch' (($a1.Code -ne 0) -and ($a1.Out -match 'does not have the SI-1 scheduler posture')) (Err $a1.Out)
    Check '  ... no password set, no credential stored' (((PwState) -eq 'none') -and -not (Test-Path -LiteralPath $StoreFile))
    $fv = Flyway $Db '043'; $g = SqlFile $Db (Join-Path $Operator 'orqentra_scheduler_grants.sql')
    Check 'main database: V043 applied, SI-1 grants applied' (($fv.Code -eq 0) -and ($g.Code -eq 0) -and ((Sql $Db 'SELECT max(version) FROM flyway_schema_history WHERE success') -eq '043')) ((Err $fv.Out) + ' ' + (Err $g.Out))
    $a2 = Tool 'provision-credential' -AsOwner -Database $DbV042
    Check 'REFUSED against the V042-only side database' (($a2.Code -ne 0) -and ($a2.Out -match 'posture')) (Err $a2.Out)
    Check '  ... no password set, no credential stored' (((PwState) -eq 'none') -and -not (Test-Path -LiteralPath $StoreFile))
    $badStore = Join-Path $Work 'not-a-directory'; Set-Content -LiteralPath $badStore -Value 'x'
    $a3 = Tool 'provision-credential' -AsOwner -StoreDir $badStore
    Check 'REFUSED when the credential cannot be stored: the database is never touched' (($a3.Code -ne 0) -and ($a3.Out -match 'Could not store') -and ((PwState) -eq 'none')) (Err $a3.Out)
    $env:ORQ_SI2_FAIL_PATTERN = 'ALTER ROLE'
    $a4 = Tool 'provision-credential' -AsOwner -Docker $StandIn
    $env:ORQ_SI2_FAIL_PATTERN = $null
    Check 'an ALTER that fails: refused, stored credential REMOVED, role still without password' (($a4.Code -ne 0) -and ($a4.Out -match 'stored credential was removed') -and -not (Test-Path -LiteralPath $StoreFile) -and ((PwState) -eq 'none')) (Err $a4.Out)

    Write-Host ''; Write-Host '=== 3. B: provisioning sets only the password ===' -ForegroundColor Cyan
    $surfaceBefore = Surface
    $p = Tool 'provision-credential' -AsOwner
    Check 'provision-credential succeeds on the exact SI-1 posture' (($p.Code -eq 0) -and ($p.Out -match 'provisioned and proven')) (Err $p.Out)
    Check '  ... the role now has a password; the DPAPI store exists' (((PwState) -ne 'none') -and (Test-Path -LiteralPath $StoreFile))
    Check '  ... attributes, memberships, column/table grants, policies and RLS byte-identical' ((Surface) -eq $surfaceBefore) (Surface)
    $pw = StoredPassword
    Check '  ... the stored file is DPAPI CLIXML for orqentra_scheduler, and the plaintext is not in it' (((Import-Clixml -LiteralPath $StoreFile).Role -eq $Role) -and ([IO.File]::ReadAllText($StoreFile) -notmatch [regex]::Escape($pw)))
    Check '  ... the tool printed no password' ($p.Out -notmatch [regex]::Escape($pw))
    $again = Tool 'provision-credential' -AsOwner
    Check 'a second provision is REFUSED (a stored credential exists) and changes nothing' (($again.Code -ne 0) -and ($again.Out -match 'already exists') -and ((StoredPassword) -ceq $pw)) (Err $again.Out)

    Write-Host ''; Write-Host '=== 4. C: verification never mutates; the login proves the access matrix ===' -ForegroundColor Cyan
    $pwHash = PwState; $fileHash = (Get-FileHash -LiteralPath $StoreFile).Hash
    $vr = Tool 'verify-role' -AsOwner; Check 'verify-role passes' (($vr.Code -eq 0) -and ($vr.Out -match 'orqentra_scheduler verified')) (Err $vr.Out)
    $vl = Tool 'verify-login'; Check 'verify-login passes WITHOUT any owner credential' (($vl.Code -eq 0) -and ($vl.Out -match 'posture \(read as orqentra_scheduler\): exact SI-1') -and ($vl.Out -match 'login verified')) (Err $vl.Out)
    $st = Tool 'status' -AsOwner -Extra @('-IncludeDatabase'); Check 'status -IncludeDatabase: consistent' (($st.Code -eq 0) -and ($st.Out -match 'consistent \(role exact')) $st.Out
    Check 'verify-role / verify-login / status changed neither the database password nor the store' (((PwState) -eq $pwHash) -and ((Get-FileHash -LiteralPath $StoreFile).Hash -eq $fileHash))
    Check 'no secret in any tool output' (($vr.Out + $vl.Out + $st.Out) -notmatch [regex]::Escape($pw) -and ($vr.Out + $vl.Out + $st.Out) -notmatch [regex]::Escape($OwnerPw))
    $who = SchedSql $pw 'SELECT session_user || chr(124) || current_user'
    Check 'the harness logs in directly (scram, container network) as orqentra_scheduler' ($who.Out -eq "$Role|$Role")
    $fleet = SchedSql $pw 'SELECT count(*) || chr(124) || count(DISTINCT organization_id) FROM connectors'
    Check "four-column fleet of BOTH organizations, no tenant context ($($fleet.Out))" ($fleet.Out -eq '5|2')
    foreach ($d in @(@('SELECT *', 'SELECT * FROM connectors LIMIT 1'), @('configuration', 'SELECT configuration FROM connectors LIMIT 1'),
                     @('credential_ref', 'SELECT credential_ref FROM connectors LIMIT 1'), @('declaration', 'SELECT event_type_definitions FROM connectors LIMIT 1'),
                     @('fence generation', 'SELECT event_type_fence_generation FROM connectors LIMIT 1'), @('history', 'SELECT 1 FROM connector_event_type_declaration_generations'),
                     @('audit_log', 'SELECT 1 FROM audit_log'), @('write', 'UPDATE connectors SET enabled = enabled'), @('SET ROLE', 'SET ROLE orqentra_dev'))) {
        $r = SchedSql $pw $d[1]; Check "  DENIED: $($d[0])" (($r.Code -ne 0) -and ($r.Out -match 'permission denied'))
    }
    $wrong = SchedSql ('wrong-' + [guid]::NewGuid().ToString('N')) 'SELECT 1'
    Check 'a wrong password is REFUSED' ($wrong.Code -ne 0)

    Write-Host ''; Write-Host '=== 5. D: drift matrix - verify-login refuses each, then passes after restore ===' -ForegroundColor Cyan
    $restoreGrants = { $null = SqlFile $Db (Join-Path $Operator 'orqentra_scheduler_grants.sql') }
    $recreate = "DROP POLICY IF EXISTS orqentra_scheduler_fleet_select ON public.connectors; CREATE POLICY orqentra_scheduler_fleet_select ON public.connectors AS PERMISSIVE FOR SELECT TO $Role USING (true);"
    $null = Sql $Db 'CREATE ROLE orqentra_si2_parent NOLOGIN'
    foreach ($m in @(
            @('SUPERUSER', "ALTER ROLE $Role SUPERUSER", "ALTER ROLE $Role NOSUPERUSER"),
            @('BYPASSRLS', "ALTER ROLE $Role BYPASSRLS", "ALTER ROLE $Role NOBYPASSRLS"),
            @('CREATEDB', "ALTER ROLE $Role CREATEDB", "ALTER ROLE $Role NOCREATEDB"),
            @('CREATEROLE', "ALTER ROLE $Role CREATEROLE", "ALTER ROLE $Role NOCREATEROLE"),
            @('REPLICATION', "ALTER ROLE $Role REPLICATION", "ALTER ROLE $Role NOREPLICATION"),
            @('INHERIT', "ALTER ROLE $Role INHERIT", "ALTER ROLE $Role NOINHERIT"),
            @('membership', "GRANT orqentra_si2_parent TO $Role", "REVOKE orqentra_si2_parent FROM $Role"),
            @('ownership', "CREATE TABLE public.si2_owned (x int); ALTER TABLE public.si2_owned OWNER TO $Role", 'DROP TABLE public.si2_owned'),
            @('policy missing', 'DROP POLICY orqentra_scheduler_fleet_select ON public.connectors', $recreate),
            @('policy PUBLIC', 'ALTER POLICY orqentra_scheduler_fleet_select ON public.connectors TO PUBLIC', $recreate),
            @('policy wrong role', 'ALTER POLICY orqentra_scheduler_fleet_select ON public.connectors TO orqentra_dev', $recreate),
            @('FORCE RLS off', 'ALTER TABLE connectors NO FORCE ROW LEVEL SECURITY', 'ALTER TABLE connectors FORCE ROW LEVEL SECURITY'),
            @('RLS off', 'ALTER TABLE connectors DISABLE ROW LEVEL SECURITY', 'ALTER TABLE connectors ENABLE ROW LEVEL SECURITY'),
            @('table-level SELECT', "GRANT SELECT ON connectors TO $Role", "REVOKE SELECT ON connectors FROM $Role"),
            @('extra column', "GRANT SELECT (configuration) ON connectors TO $Role", "REVOKE SELECT (configuration) ON connectors FROM $Role"),
            @('write grant', "GRANT UPDATE (enabled) ON connectors TO $Role", "REVOKE UPDATE (enabled) ON connectors FROM $Role"),
            @('history grant', "GRANT SELECT ON connector_event_type_declaration_generations TO $Role", "REVOKE SELECT ON connector_event_type_declaration_generations FROM $Role"),
            @('schema CREATE', "GRANT CREATE ON SCHEMA public TO $Role", "REVOKE CREATE ON SCHEMA public FROM $Role"))) {
        $null = Sql $Db $m[1]
        $r = Tool 'verify-login'
        $null = Sql $Db $m[2]; & $restoreGrants
        Check "verify-login REFUSES: $($m[0])" (($r.Code -ne 0) -and ($r.Out -match 'posture|could not log in')) (Err $r.Out)
    }
    $back = Tool 'verify-login'
    Check 'after the matrix the login verifies again and the SI-1 surface is byte-identical' (($back.Code -eq 0) -and ((Surface) -eq $surfaceBefore)) (Err $back.Out)

    Write-Host ''; Write-Host '=== 6. E: stale / corrupt / foreign credentials, rotation and failure windows ===' -ForegroundColor Cyan
    $behind = NewPw; $null = Sql $Db "SET log_statement = 'none'; ALTER ROLE $Role PASSWORD '$behind'"
    $fileHash = (Get-FileHash -LiteralPath $StoreFile).Hash
    $s1 = Tool 'verify-login'; Check 'password changed behind the store: verify-login REFUSED' (($s1.Code -ne 0) -and ($s1.Out -match 'could not log in')) (Err $s1.Out)
    $s2 = Tool 'verify-role' -AsOwner; Check '  ... verify-role REFUSED' ($s2.Code -ne 0)
    $s3 = Tool 'status' -AsOwner -Extra @('-IncludeDatabase'); Check '  ... status reports MISMATCH (does not authenticate)' ($s3.Out -match 'does not authenticate')
    Check '  ... nothing regenerated: the store is byte-identical' ((Get-FileHash -LiteralPath $StoreFile).Hash -eq $fileHash)
    $rot = Tool 'rotate-password' -AsOwner
    $pw2 = StoredPassword
    Check 'rotate-password converges: new password proven, store replaced' (($rot.Code -eq 0) -and ($pw2 -cne $pw) -and ((Tool 'verify-login').Code -eq 0)) (Err $rot.Out)
    Check '  ... the behind-the-store password is refused afterwards' ((SchedSql $behind 'SELECT 1').Code -ne 0)
    # Window C: the promotion of the pending file fails (the store is held open) -> reported, then converges.
    $fs = [IO.File]::Open($StoreFile, 'Open', 'Read', 'Read')
    try { $rc = Tool 'rotate-password' -AsOwner } finally { $fs.Dispose() }
    Check 'interrupted promotion is REPORTED (pending file holds the live password), never silent' (($rc.Code -ne 0) -and ($rc.Out -match 'promoting it') -and (Test-Path -LiteralPath "$StoreFile.pending")) (Err $rc.Out)
    $sp = Tool 'status' -AsOwner -Extra @('-IncludeDatabase'); Check '  ... status shows the pending rotation' ($sp.Out -match 'pending rotation : PRESENT')
    $rc2 = Tool 'rotate-password' -AsOwner
    Check '  ... re-running rotate-password converges (no pending file, login verifies)' (($rc2.Code -eq 0) -and -not (Test-Path -LiteralPath "$StoreFile.pending") -and ((Tool 'verify-login').Code -eq 0)) (Err $rc2.Out)
    # Window B: the password is set but the post-provision proof fails -> REPORTED, never silent.
    $null = Sql $Db "ALTER ROLE $Role PASSWORD NULL"; Remove-Item -LiteralPath $StoreFile -Force
    $env:ORQ_SI2_FAIL_PATTERN = 'session_user'
    $wb = Tool 'provision-credential' -AsOwner -Docker $StandIn
    $env:ORQ_SI2_FAIL_PATTERN = $null
    Check 'a failed post-provision proof FAILS the tool (no silent success)' (($wb.Code -ne 0) -and ($wb.Out -match 'did not prove out') -and ($wb.Out -notmatch 'provisioned and proven')) (Err $wb.Out)
    Check '  ... the store and the database still agree (the stored password authenticates)' (((Tool 'verify-login').Code -eq 0))
    $pw3 = StoredPassword
    # Corrupt, foreign-role and cross-type files.
    $bak = Join-Path $Work 'store.bak'; Copy-Item -LiteralPath $StoreFile -Destination $bak
    Set-Content -LiteralPath $StoreFile -Value '<garbage SENTINEL-SI2-CORRUPT-91aa'
    $cz = Tool 'verify-login'
    Check 'a CORRUPT store is refused, its content never echoed, the file left untouched' (($cz.Code -ne 0) -and ($cz.Out -match 'Could not decrypt') -and ($cz.Out -notmatch 'SENTINEL-SI2-CORRUPT') -and ((Get-Content -LiteralPath $StoreFile -Raw) -match 'SENTINEL-SI2-CORRUPT'))
    [pscustomobject]@{ Role = 'orqentra_validate'; Created = (Get-Date).ToString('o'); Password = (ConvertTo-SecureString -String $pw3 -AsPlainText -Force) } | Export-Clixml -LiteralPath $StoreFile -Force
    $fr = Tool 'verify-login'; Check 'a credential written for ANOTHER role is refused, never coerced' (($fr.Code -ne 0) -and ($fr.Out -match 'written for another role'))
    Copy-Item -LiteralPath $bak -Destination $StoreFile -Force
    $apiTool = Join-Path $PSScriptRoot 'api-db-credential.ps1'
    $ax = @(& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $apiTool -Action load -StorePath $StoreFile 2>&1 | ForEach-Object { "$_" }); $axc = $LASTEXITCODE
    Check 'the scheduler file offered as the API credential is REFUSED by api-db-credential.ps1 (not a DPAPI SecureString blob)' (($axc -ne 0) -and (($ax -join ' ') -notmatch [regex]::Escape($pw3)))
    $dirs = @($Store, $Work)
    Check 'no temp or plaintext left: no *.tmp / *.pending, the plaintext password in no file' ((-not (Get-ChildItem -LiteralPath $Store -Force | Where-Object { $_.Name -match '\.tmp$|\.pending$' })) -and (-not (Get-ChildItem -LiteralPath $Store -File -Force | Where-Object { [IO.File]::ReadAllText($_.FullName) -match [regex]::Escape($pw3) })))

    Write-Host ''; Write-Host '=== 7. Identity separation ===' -ForegroundColor Cyan
    $vStore = Join-Path $Work 'validate-store'; New-Item -ItemType Directory -Path $vStore | Out-Null
    $env:PGPASSWORD = $OwnerPw
    $vp = @(& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'validate-db-credential.ps1') -Action provision-role -PostgresContainer $Container -Database $Db -StoreDir $vStore -AllowNonDevDatabase 2>&1 | ForEach-Object { "$_" }); $vpc = $LASTEXITCODE
    $env:PGPASSWORD = $null
    $vpw = if ($vpc -eq 0) { $v = Import-Clixml -LiteralPath (Join-Path $vStore '.orqentra-pg-validate.xml'); $bb = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($v.Password); try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bb) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bb) } } else { $null }
    Check 'orqentra_validate provisioned beside it (own tool, own store, own file name)' (($vpc -eq 0) -and $vpw -and (Test-Path -LiteralPath (Join-Path $vStore '.orqentra-pg-validate.xml'))) (($vp | Where-Object { $_ -match 'ERROR' }) -join ' ')
    Check 'scheduler password != validate password != API password' ($vpw -and ($pw3 -cne $vpw) -and ($pw3 -cne $ApiPgSentinel))
    Check 'the scheduler password does not authenticate orqentra_validate, and vice versa' (((& { $env:PGPASSWORD = $pw3; & docker exec -e PGPASSWORD $Container psql -h $Container -U orqentra_validate -d $Db -qAt -c 'SELECT 1' 2>&1 | Out-Null; $c = $LASTEXITCODE; $env:PGPASSWORD = $null; $c }) -ne 0) -and ((SchedSql $vpw 'SELECT 1').Code -ne 0))

    Write-Host ''; Write-Host '=== 8. F: the launcher ===' -ForegroundColor Cyan
    $script:Vault = Start-StubVault
    $expected = "Host=si2-host;Port=55999;Database=$Db;Username=$Role;Password=$pw3;"
    $ok = Launch
    Check 'polling ON + exact credential: the API child IS started' (($ok.Exit -eq 0) -and ($null -ne $ok.Child)) (Err $ok.Out)
    Check '  ... the child has ConnectionStrings__Scheduler as orqentra_scheduler, exactly the expected string (hash)' ($ok.Child -and $ok.Child.scheduler_present -and $ok.Child.scheduler_user -eq $Role -and $ok.Child.scheduler_sha256 -eq (Sha $expected))
    Check '  ... BESIDE the unchanged orqentra_api connection (the API sentinel password, not the scheduler one)' ($ok.Child -and $ok.Child.postgres_user -eq 'orqentra_api' -and $ok.Child.postgres_sha256 -eq (Sha "Host=si2-host;Port=55999;Database=$Db;Username=orqentra_api;Password=$ApiPgSentinel;"))
    Check '  ... no raw scheduler password variable reached the child; polling exported true' ($ok.Child -and -not $ok.Child.scheduler_password_var -and $ok.Child.polling -eq 'true')
    Check '  ... the calling session keeps neither the scheduler connection nor its password afterwards' ((-not $ok.ParentConn) -and (-not $ok.ParentPw))
    Check '  ... the launcher printed no password and no connection string' (($ok.Out -notmatch [regex]::Escape($pw3)) -and ($ok.Out -notmatch 'Password=') -and ($ok.Out -notmatch [regex]::Escape($ApiPgSentinel)))
    $emptyStore = Join-Path $Work 'empty-store'; New-Item -ItemType Directory -Path $emptyStore | Out-Null
    $null = Expect-LaunchRefused 'missing credential' @{ StoreDir = $emptyStore }
    $cStore = Join-Path $Work 'corrupt-store'; New-Item -ItemType Directory -Path $cStore | Out-Null; Set-Content -LiteralPath (Join-Path $cStore '.orqentra-pg-scheduler.xml') -Value '<garbage'
    $null = Expect-LaunchRefused 'corrupt credential' @{ StoreDir = $cStore }
    $null = Sql $Db "SET log_statement = 'none'; ALTER ROLE $Role PASSWORD '$(NewPw)'"
    $null = Expect-LaunchRefused 'stale password'
    $null = Sql $Db "SET log_statement = 'none'; ALTER ROLE $Role PASSWORD '$pw3'"
    $null = Expect-LaunchRefused 'wrong database (no connectors table)' @{ Database = $DbOther }
    $null = Expect-LaunchRefused 'V042 database without V043' @{ Database = $DbV042 }
    $null = Sql $Db "GRANT SELECT ON connectors TO $Role"; $null = Expect-LaunchRefused 'broad table grant'; & $restoreGrants
    $null = Sql $Db "ALTER ROLE $Role BYPASSRLS"; $null = Expect-LaunchRefused 'BYPASSRLS role'; $null = Sql $Db "ALTER ROLE $Role NOBYPASSRLS"
    $null = Expect-LaunchRefused 'scheduler database unreachable' @{ PgContainer = 'orqentra-si2-no-such-container-disposable' }
    $off = Launch -Polling 'false' -StoreDir $cStore -PgContainer 'orqentra-si2-no-such-container-disposable'
    Check 'polling OFF + unreachable scheduler database + corrupt store: the API child IS started, with no scheduler connection' (($off.Exit -eq 0) -and $off.Child -and -not $off.Child.scheduler_present -and $off.Child.polling -eq 'false' -and $off.Child.postgres_user -eq 'orqentra_api') (Err $off.Out)
    $final = Launch
    Check 'after the failure matrix the polling-ON launch succeeds again' (($final.Exit -eq 0) -and $final.Child -and $final.Child.scheduler_sha256 -eq (Sha $expected))
    Check 'the SI-1 surface is byte-identical at the end' ((Surface) -eq $surfaceBefore) (Surface)
}
finally {
    Write-Host ''; Write-Host '=== Cleanup ===' -ForegroundColor Cyan
    if ($script:Vault) { try { $script:Vault.Listener.Stop(); $script:Vault.Listener.Close(); $script:Vault.PowerShell.Dispose() } catch { } }
    Remove-Disposable
    Check 'disposable cluster removed' (-not (& docker ps -aq --filter "label=$Label" 2>$null))
    Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
    Check "the operator's profile scheduler credential is still absent" (-not (Test-Path -LiteralPath $ProfileStore))
    $OwnerPw = $null; $pw = $null; $pw2 = $null; $pw3 = $null; $vpw = $null
    Remove-Item Env:PGPASSWORD, Env:FLYWAY_PASSWORD, Env:POSTGRES_PASSWORD, Env:ORQ_SI2_FAIL_PATTERN -ErrorAction SilentlyContinue
    Write-Host ''
    if ($script:Failures -eq 0) { Write-Host "ALL $($script:Checks) CHECKS PASSED" -ForegroundColor Green }
    else { Write-Host "$($script:Failures) of $($script:Checks) CHECKS FAILED" -ForegroundColor Red }
}
exit ([int]($script:Failures -gt 0))
