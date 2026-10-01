<#
.SYNOPSIS
    Tests for scripts/validate-runtime.ps1 and infra/docker/docker-compose.validate-db.yml (E5).

.DESCRIPTION
    HERMETIC. No container is created, built, tagged or recreated: docker is replaced by
    scripts/test-support/stub-docker-validate-runtime.ps1 (and verify-role's psql by
    stub-docker-psql-validate.ps1), except for `docker compose config`, which only RENDERS configuration
    (from a fixture env file built from the tracked .env.example) and touches no daemon state. Readiness
    checks hit a local stub listener. Every credential store is a temporary directory; the operator's real
    DPAPI store is never read.
#>
$ErrorActionPreference = 'Continue'
$Tool      = Join-Path $PSScriptRoot 'validate-runtime.ps1'
$CredTool  = Join-Path $PSScriptRoot 'validate-db-credential.ps1'
$StubDock  = Join-Path $PSScriptRoot 'test-support\stub-docker-validate-runtime.ps1'
$StubPsql  = Join-Path $PSScriptRoot 'test-support\stub-docker-psql-validate.ps1'
$RepoRoot  = Split-Path -Parent $PSScriptRoot
$Compose   = Join-Path $RepoRoot 'infra\docker'
$Fixture   = Join-Path ([IO.Path]::GetTempPath()) "orq-validate-rt-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $Fixture -Force | Out-Null
$FixtureEnv = Join-Path $Fixture 'fixture.env'
Copy-Item (Join-Path $Compose '.env.example') $FixtureEnv
$OwnerFromEnv = 'change_me_local_only'   # the .env.example placeholder owner password (fixture only)
$FixtureEnvHash = (Get-FileHash -LiteralPath $FixtureEnv).Hash

$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
function ShaText([string]$t) { $s = [Security.Cryptography.SHA256]::Create(); try { ([BitConverter]::ToString($s.ComputeHash([Text.Encoding]::UTF8.GetBytes($t))) -replace '-', '').ToLower() } finally { $s.Dispose() } }

$Foreign = @('IamServiceToken__ClientSecret', 'SERVICE_PRINCIPAL_SECRET_HASH', 'ORQENTRA_PG_APP_PASSWORD', 'ORQENTRA_PG_IAM_PASSWORD',
             'ORQENTRA_PG_INGEST_PASSWORD', 'ORQENTRA_INGEST_JWT_PUBLIC_KEY', 'ORQENTRA_INGEST_JWT_ISSUER',
             'ORQENTRA_VAULT_APP_TOKEN', 'ORQENTRA_VAULT_IAM_TOKEN', 'ORQENTRA_MIGRATION_VAULT_TOKEN', 'JWT_PRIVATE_KEY',
             'PGPASSWORD', 'POSTGRES_PASSWORD', 'FLYWAY_PASSWORD')
$Bypass = @('VALIDATE_ENFORCEMENT_DISABLED', 'DISABLE_EVENT_TYPE_ENFORCEMENT', 'EVENT_TYPE_ENFORCEMENT_DISABLED',
            'EVENT_TYPE_ENFORCEMENT_OPTIONAL', 'ALLOW_PERMISSIVE_CONTRACT', 'VALIDATE_PERMISSIVE_MODE',
            'SKIP_CONTRACT_POSTURE_CHECK', 'SKIP_DB_POSTURE_CHECK', 'CONTRACT_LOOKUP_DISABLED')
$Managed = $Foreign + $Bypass + @('ORQENTRA_PG_VALIDATE_PASSWORD', 'POSTGRES_USER', 'ORQ_STUB_VRT_LOG', 'ORQ_STUB_VRT_IMAGES',
            'ORQ_STUB_VRT_IMAGE', 'ORQ_STUB_VRT_CONTAINER_ID', 'ORQ_STUB_VRT_CONTAINER_ENV', 'ORQ_STUB_VRT_UP_FAIL',
            'ORQ_STUB_PSQL_STATE', 'ORQ_STUB_PSQL_LOG')
$Saved = @{}; foreach ($n in $Managed) { $Saved[$n] = [Environment]::GetEnvironmentVariable($n, 'Process'); [Environment]::SetEnvironmentVariable($n, $null, 'Process') }

# A provisioned (stub) role + its DPAPI store: the credential tool itself creates both.
function New-Provisioned {
    param([string]$Posture = 't|f|f|f|f|f|f|0|0|t|t|f|f|event_type_definitions,id,organization_id,source_system|0|0|0|t')
    $dir = Join-Path $Fixture ([guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $state = Join-Path $dir 'state.json'
    [pscustomobject]@{ roleExists = $false; posture = 't|f|f|f|f|f|f|0|0|t|t|f|f|event_type_definitions,id,organization_id,source_system|0|0|0|t'; passwordSha256 = ''; failCreate = $false; failAlter = $false } |
        ConvertTo-Json | Set-Content $state -Encoding utf8
    $store = Join-Path $dir 'store'
    $env:ORQ_STUB_PSQL_STATE = $state; $env:PGPASSWORD = 'stub-owner'
    $null = & powershell -NoProfile -ExecutionPolicy Bypass -File $CredTool -Action provision-role -StoreDir $store -DockerCommand $StubPsql 2>&1
    Remove-Item Env:ORQ_STUB_PSQL_STATE, Env:PGPASSWORD -ErrorAction SilentlyContinue
    $o = Get-Content $state -Raw | ConvertFrom-Json; $o.posture = $Posture; $o | ConvertTo-Json | Set-Content $state -Encoding utf8
    $x = Import-Clixml -LiteralPath (Join-Path $store '.orqentra-pg-validate.xml')
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($x.Password)
    try { $pw = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
    return [pscustomobject]@{ Store = $store; State = $state; PsqlLog = (Join-Path $dir 'psql.log'); Password = $pw }
}

function Invoke-Rt {
    param([string[]]$ToolArgs, [hashtable]$Env = @{}, $P, [string]$DockerCommand = $StubDock, [string]$EnvFile = $FixtureEnv, [string]$ComposeDir, [string]$ToolPath = $Tool)
    $set = @{}
    foreach ($k in $Env.Keys) { $set[$k] = $Env[$k] }
    if ($P) { $set['ORQ_STUB_PSQL_STATE'] = $P.State; $set['ORQ_STUB_PSQL_LOG'] = $P.PsqlLog }
    foreach ($k in $set.Keys) { [Environment]::SetEnvironmentVariable($k, $set[$k], 'Process') }
    $extra = @()
    if ($P) { $extra += @('-StoreDir', $P.Store) }
    if ($ComposeDir) { $extra += @('-ComposeDir', $ComposeDir) }
    try {
        $raw = & powershell -NoProfile -ExecutionPolicy Bypass -File $ToolPath @ToolArgs @extra -EnvFile $EnvFile -DockerCommand $DockerCommand `
                   -CredentialDockerCommand $StubPsql -HealthTimeoutSeconds 6 2>&1 | Out-String
        return [pscustomobject]@{ Out = ($raw -replace '\s+', ' '); Exit = $LASTEXITCODE }
    }
    finally { foreach ($k in $set.Keys) { [Environment]::SetEnvironmentVariable($k, $null, 'Process') } }
}
function Read-Log { param([string]$Path) if (Test-Path $Path) { @(Get-Content $Path | ForEach-Object { $_ | ConvertFrom-Json }) } else { @() } }

# Stub validate: /health -> 200; /health/ready -> the JSON for the requested mode.
function Start-StubValidate {
    param([ValidateSet('ready', 'unverified', 'down')][string]$Mode)
    $l = New-Object System.Net.HttpListener
    $port = Get-Random -Minimum 28000 -Maximum 28899
    $l.Prefixes.Add("http://127.0.0.1:$port/"); $l.Start()
    $ps = [powershell]::Create()
    $ps.AddScript({
        param($l, $mode)
        while ($l.IsListening) {
            try {
                $ctx = $l.GetContext()
                $body = switch ($mode) {
                    'ready'      { '{"status":"ok","ready":true,"contract_database_verified":true}' }
                    'unverified' { '{"status":"degraded","ready":false,"contract_database_verified":false}' }
                    default      { '{"status":"degraded","ready":false}' }
                }
                $bytes = [Text.Encoding]::UTF8.GetBytes($body)
                $ctx.Response.ContentType = 'application/json'
                $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
                $ctx.Response.Close()
            } catch { break }
        }
    }).AddArgument($l).AddArgument($Mode) | Out-Null
    $ps.BeginInvoke() | Out-Null
    return [pscustomobject]@{ Url = "http://127.0.0.1:$port"; L = $l; P = $ps }
}
function Stop-StubValidate { param($s) try { $s.L.Stop(); $s.L.Close() } catch { }; try { $s.P.Dispose() } catch { } }

$EnforcingEnv = 'PORT=3002|KAFKA_BROKERS=kafka:9092|POSTGRES_USER=orqentra_validate|POSTGRES_PASSWORD=<recorded>'

try {
    $P = New-Provisioned

    Write-Host '=== 1: validate ===' -ForegroundColor Cyan
    $v = Invoke-Rt @('-Action', 'validate') -P $P
    Check '1a. validate succeeds with a provisioned credential' ($v.Exit -eq 0) $v.Out
    Check '1b. runtime role is the literal orqentra_validate' ($v.Out -match 'POSTGRES_USER: orqentra_validate')
    Check '1c. password reported by presence only' ($v.Out -match 'ORQENTRA_PG_VALIDATE_PASSWORD_present: true' -and $v.Out -notmatch [regex]::Escape($P.Password))
    Check '1d. states that no permissive mode exists' ($v.Out -match 'permissive_mode_supported: false')

    Write-Host '=== 2-3: missing / corrupt credential ===' -ForegroundColor Cyan
    $emptyP = [pscustomobject]@{ Store = (Join-Path $Fixture 'empty-store'); State = $P.State; PsqlLog = $P.PsqlLog; Password = '' }
    $v2 = Invoke-Rt @('-Action', 'validate') -P $emptyP
    Check '2a. a missing credential fails closed' ($v2.Exit -ne 0 -and $v2.Out -match 'orqentra_validate database credential is not available')
    Check '2b. refuses any fallback identity or permissive mode' ($v2.Out -match 'Refusing to fall back to any other database identity or to a permissive mode')
    $corrupt = Join-Path $Fixture 'corrupt-store'
    New-Item -ItemType Directory -Path $corrupt -Force | Out-Null
    Set-Content -Path (Join-Path $corrupt '.orqentra-pg-validate.xml') -Value '<Objs><garbage' -Encoding utf8
    $v3 = Invoke-Rt @('-Action', 'validate') -P ([pscustomobject]@{ Store = $corrupt; State = $P.State; PsqlLog = $P.PsqlLog })
    Check '3. a corrupt credential fails closed' ($v3.Exit -ne 0 -and $v3.Out -match 'credential is not available')

    Write-Host '=== 4-7: environment and .env contamination ===' -ForegroundColor Cyan
    foreach ($n in $Foreign) {
        $o = Invoke-Rt @('-Action', 'validate') -P $P -Env @{ $n = "SENTINEL-FOREIGN-$n-3b9e" }
        Check "4. foreign secret $n refused, not echoed" ($o.Exit -ne 0 -and $o.Out -match [regex]::Escape($n) -and $o.Out -notmatch "SENTINEL-FOREIGN-$n-3b9e")
    }
    $o5 = Invoke-Rt @('-Action', 'validate') -P $P -Env @{ POSTGRES_USER = 'orqentra_dev' }
    Check '5a. an exported POSTGRES_USER is refused' ($o5.Exit -ne 0 -and $o5.Out -match 'POSTGRES_USER is set')
    $o5b = Invoke-Rt @('-Action', 'validate') -P $P -Env @{ ORQENTRA_PG_VALIDATE_PASSWORD = 'SENTINEL-PRESET-77' }
    Check '5b. a pre-set ORQENTRA_PG_VALIDATE_PASSWORD is refused (loaded only from DPAPI)' ($o5b.Exit -ne 0 -and $o5b.Out -match 'ORQENTRA_PG_VALIDATE_PASSWORD is set' -and $o5b.Out -notmatch 'SENTINEL-PRESET-77')
    foreach ($n in $Bypass) {
        $o6 = Invoke-Rt @('-Action', 'validate') -P $P -Env @{ $n = 'true' }
        Check "6. bypass name $n is refused" ($o6.Exit -ne 0 -and $o6.Out -match [regex]::Escape($n) -and $o6.Out -match 'no permissive or unverified validate mode')
    }
    foreach ($k in 'ORQENTRA_PG_VALIDATE_PASSWORD', 'VALIDATE_ENFORCEMENT_DISABLED') {
        $bad = Join-Path $Fixture "bad-$k.env"
        (Get-Content $FixtureEnv) + "$k=from-dot-env" | Set-Content $bad -Encoding utf8
        $o7 = Invoke-Rt @('-Action', 'validate') -P $P -EnvFile $bad
        Check "7. a .env defining $k is refused" ($o7.Exit -ne 0 -and $o7.Out -match "defines $k")
    }

    Write-Host '=== 8: overlay integrity ===' -ForegroundColor Cyan
    $cd = Join-Path $Fixture 'compose-modified'
    New-Item -ItemType Directory -Path $cd -Force | Out-Null
    Copy-Item (Join-Path $Compose 'docker-compose.yml') $cd
    (Get-Content (Join-Path $Compose 'docker-compose.validate-db.yml') -Raw) -replace 'POSTGRES_USER: orqentra_validate', 'POSTGRES_USER: orqentra_dev' |
        Set-Content (Join-Path $cd 'docker-compose.validate-db.yml') -Encoding utf8 -NoNewline
    $o8 = Invoke-Rt @('-Action', 'validate') -P $P -ComposeDir $cd
    Check '8a. a modified overlay (owner role) is refused' ($o8.Exit -ne 0 -and $o8.Out -match 'not the reviewed overlay')
    Remove-Item (Join-Path $cd 'docker-compose.validate-db.yml')
    $o8b = Invoke-Rt @('-Action', 'validate') -P $P -ComposeDir $cd
    Check '8b. a missing overlay is refused' ($o8b.Exit -ne 0 -and $o8b.Out -match 'Compose overlay not found')
    $toolCode = Get-Content -LiteralPath $Tool -Raw
    $pinned = if ($toolCode -match "\`$OverlaySha256 = '([0-9a-f]{64})'") { $Matches[1] } else { '' }
    $actual = ShaText ((Get-Content (Join-Path $Compose 'docker-compose.validate-db.yml') -Raw) -replace "`r`n", "`n")
    Check '8c. the pinned overlay digest is EXACTLY the tracked overlay' ($pinned -eq $actual) "pinned $pinned actual $actual"

    Write-Host '=== 9: rendered container environment (docker compose config, no daemon state) ===' -ForegroundColor Cyan
    $o9 = Invoke-Rt @('-Action', 'render') -P $P -DockerCommand 'docker'
    Check '9a. render succeeds' ($o9.Exit -eq 0) $o9.Out
    Check '9b. POSTGRES_USER is the literal orqentra_validate although .env sets POSTGRES_USER=orqentra_dev' ($o9.Out -match 'POSTGRES_USER: orqentra_validate ')
    Check '9c. in-network host, port and database' ($o9.Out -match 'POSTGRES_HOST: postgres ' -and $o9.Out -match 'POSTGRES_PORT: 5432 ' -and $o9.Out -match 'POSTGRES_DB: orqentra ')
    Check '9d. POSTGRES_PASSWORD is exactly the injected validate password (not the owner password from .env)' (
        $o9.Out -match "POSTGRES_PASSWORD_sha256_12: $((ShaText $P.Password).Substring(0, 12))" -and $o9.Out -notmatch "POSTGRES_PASSWORD_sha256_12: $((ShaText $OwnerFromEnv).Substring(0, 12))")
    $names = if ($o9.Out -match 'rendered_env_names: (\S+)') { $Matches[1] -split ',' } else { @() }
    $expected = @('DEDUP_TTL_SEC', 'KAFKA_BROKERS', 'KAFKA_CLIENT_ID', 'KAFKA_CONSUMER_GROUP', 'KAFKA_DLQ_TOPIC', 'KAFKA_RAW_EVENTS_TOPIC_PREFIX',
                  'KAFKA_VALIDATED_TOPIC', 'LATE_ARRIVAL_THRESHOLD_SEC', 'LOG_LEVEL', 'NODE_ENV', 'PORT', 'POSTGRES_DB', 'POSTGRES_HOST',
                  'POSTGRES_PASSWORD', 'POSTGRES_PORT', 'POSTGRES_USER', 'REDIS_HOST', 'REDIS_PASSWORD', 'REDIS_PORT')
    Check '9e. the container environment is EXACTLY the expected set of names' (($names -join ',') -eq ($expected -join ',')) ($names -join ',')
    Check '9f. no secret printed by render' ($o9.Out -notmatch [regex]::Escape($P.Password))
    # No OTHER service of the project receives the validate password.
    $env:ORQENTRA_PG_VALIDATE_PASSWORD = $P.Password
    Push-Location $Compose
    try { $all = & docker compose --env-file $FixtureEnv -f docker-compose.yml -f docker-compose.validate-db.yml config --format json 2>$null | Out-String }
    finally { Pop-Location; Remove-Item Env:ORQENTRA_PG_VALIDATE_PASSWORD }
    $cfg = $all | ConvertFrom-Json
    $holders = @($cfg.services.PSObject.Properties | Where-Object { ($_.Value.environment | ConvertTo-Json -Compress -Depth 4) -match [regex]::Escape($P.Password) } | ForEach-Object Name)
    Check '9g. only orqentra-validate holds the validate password in the composed project' (($holders -join ',') -eq 'orqentra-validate') ($holders -join ',')

    Write-Host '=== 10: activate ===' -ForegroundColor Cyan
    $log10 = Join-Path $Fixture 'rt10.log'
    $o10 = Invoke-Rt @('-Action', 'activate') -P $P -Env @{ ORQ_STUB_VRT_LOG = $log10; ORQ_STUB_VRT_IMAGES = 'orqentra-validate:local' }
    Check '10a. activate without a pre-E3 snapshot is refused' ($o10.Exit -ne 0 -and $o10.Out -match 'No pre-E3 snapshot')
    Check '10b. no compose up was made' (@(Read-Log $log10 | Where-Object { ($_.Args -join ' ') -match ' up ' }).Count -eq 0)

    $drift = New-Provisioned -Posture 't|f|f|f|f|t|f|0|0|t|t|f|f|event_type_definitions,id,organization_id,source_system|0|0|0|t'
    $log10c = Join-Path $Fixture 'rt10c.log'
    $o10c = Invoke-Rt @('-Action', 'activate') -P $drift -Env @{ ORQ_STUB_VRT_LOG = $log10c; ORQ_STUB_VRT_IMAGES = 'orqentra-validate:local,orqentra-validate:pre-e3' }
    Check '10c. a role that fails verify-role (BYPASSRLS) refuses activation' ($o10c.Exit -ne 0 -and $o10c.Out -match 'did not verify')
    Check '10d. ... and NOTHING was built or recreated' (@(Read-Log $log10c | Where-Object { ($_.Args -join ' ') -match ' up ' }).Count -eq 0)

    # A scratch repository holding the tools, the committed E1 grant script and the overlay; the grant script is then
    # modified after the commit, so it no longer equals its HEAD blob.
    $scratch = Join-Path $Fixture 'scratch-repo'
    $grantRel = 'infra\docker\postgres\operator\orqentra_validate_grants.sql'
    New-Item -ItemType Directory -Path (Join-Path $scratch 'scripts\lib'), (Join-Path $scratch 'infra\docker\postgres\operator') -Force | Out-Null
    Copy-Item $Tool, (Join-Path $PSScriptRoot 'validate-db-credential.ps1') (Join-Path $scratch 'scripts')
    Copy-Item (Join-Path $PSScriptRoot 'lib\*.ps1') (Join-Path $scratch 'scripts\lib')
    Copy-Item (Join-Path $RepoRoot $grantRel) (Join-Path $scratch $grantRel)
    Copy-Item (Join-Path $Compose 'docker-compose.validate-db.yml'), (Join-Path $Compose 'docker-compose.yml') (Join-Path $scratch 'infra\docker')
    & git -C $scratch init -q 2>&1 | Out-Null
    & git -C $scratch -c user.email=t@t -c user.name=t -c core.autocrlf=false add -A 2>&1 | Out-Null
    & git -C $scratch -c user.email=t@t -c user.name=t commit -q -m fixture 2>&1 | Out-Null
    Add-Content -Path (Join-Path $scratch $grantRel) -Value 'GRANT SELECT ON public.users TO orqentra_validate;'
    $log10s = Join-Path $Fixture 'rt10s.log'
    Remove-Item $P.PsqlLog -ErrorAction SilentlyContinue
    $o10s = Invoke-Rt @('-Action', 'activate') -P $P -ToolPath (Join-Path (Join-Path $scratch 'scripts') 'validate-runtime.ps1') -ComposeDir (Join-Path $scratch 'infra\docker') `
              -Env @{ ORQ_STUB_VRT_LOG = $log10s; ORQ_STUB_VRT_IMAGES = 'orqentra-validate:local,orqentra-validate:pre-e3' }
    Check '10s. a MODIFIED (uncommitted) E1 grant script refuses activation' ($o10s.Exit -ne 0 -and $o10s.Out -match 'differs from the committed version') $o10s.Out
    Check '10t. ... before verify-role or any compose up' (@(Read-Log $log10s | Where-Object { ($_.Args -join ' ') -match ' up ' }).Count -eq 0 -and @(Read-Log $P.PsqlLog).Count -eq 0)

    $stub = Start-StubValidate -Mode ready
    try {
        $log11 = Join-Path $Fixture 'rt11.log'
        Remove-Item $P.PsqlLog -ErrorAction SilentlyContinue
        $o11 = Invoke-Rt @('-Action', 'activate', '-ValidateUrl', $stub.Url) -P $P -Env @{ ORQ_STUB_VRT_LOG = $log11
            ORQ_STUB_VRT_IMAGES = 'orqentra-validate:local,orqentra-validate:pre-e3'; ORQ_STUB_VRT_CONTAINER_ID = 'c0ffee'; ORQ_STUB_VRT_CONTAINER_ENV = $EnforcingEnv }
    } finally { Stop-StubValidate $stub }
    Check '10e. activate succeeds: verified role, ready + contract_database_verified, recorded literal role' ($o11.Exit -eq 0 -and $o11.Out -match 'container POSTGRES_USER: orqentra_validate') $o11.Out
    $up = @(Read-Log $log11 | Where-Object { ($_.Args -join ' ') -match ' up ' })
    Check '10f. exactly one compose up' ($up.Count -eq 1)
    if ($up.Count -eq 1) {
        $a = $up[0].Args -join ' '
        Check '10g. it recreates ONLY orqentra-validate (--build --no-deps --force-recreate, last arg the service)' ($a -match 'up -d --build --no-deps --force-recreate orqentra-validate$')
        Check '10h. the overlay is named explicitly with -f after the base file (never auto-merged)' ($a -match '-f docker-compose\.yml( -f docker-compose\.override\.yml)? -f docker-compose\.validate-db\.yml')
        Check '10i. the compose child received the validate password through its ENVIRONMENT' ($up[0].EnvSha.ORQENTRA_PG_VALIDATE_PASSWORD -eq (ShaText $P.Password))
        Check '10j. no secret on the compose command line' ($a -notmatch [regex]::Escape($P.Password) -and $a -notmatch [regex]::Escape($OwnerFromEnv))
        $foreignSeen = @($up[0].EnvSha.PSObject.Properties | Where-Object { $_.Name -ne 'ORQENTRA_PG_VALIDATE_PASSWORD' -and $null -ne $_.Value } | ForEach-Object Name)
        Check '10k. the compose child holds NO other secret (no owner PGPASSWORD, no other service, no POSTGRES_USER)' ($foreignSeen.Count -eq 0) ($foreignSeen -join ',')
    }
    $vcalls = @(Read-Log $P.PsqlLog)
    Check '10l. verify-role ran (posture + scram login) BEFORE the compose up' (@($vcalls | Where-Object Kind -eq 'posture').Count -ge 1 -and @($vcalls | Where-Object { $_.Kind -eq 'login-proof' -and $_.OverNetwork }).Count -ge 1)
    Check '10m. the verify-role child received the owner password via its environment only' (@($vcalls | Where-Object { $_.User -eq 'orqentra_dev' -and -not $_.PgPasswordSet }).Count -eq 0 -and @($vcalls | Where-Object { ($_.Args -join ' ') -match [regex]::Escape($OwnerFromEnv) }).Count -eq 0)
    Check '10n. the verify-role child never held the validate password in its environment' (@($vcalls | Where-Object ValidatePasswordEnvSet).Count -eq 0)
    Check '10o. no secret printed by activate' ($o11.Out -notmatch [regex]::Escape($P.Password) -and $o11.Out -notmatch [regex]::Escape($OwnerFromEnv))

    $stub = Start-StubValidate -Mode unverified
    try { $o12 = Invoke-Rt @('-Action', 'activate', '-ValidateUrl', $stub.Url) -P $P -Env @{ ORQ_STUB_VRT_IMAGES = 'orqentra-validate:local,orqentra-validate:pre-e3'; ORQ_STUB_VRT_CONTAINER_ID = 'c0ffee'; ORQ_STUB_VRT_CONTAINER_ENV = $EnforcingEnv } }
    finally { Stop-StubValidate $stub }
    Check '10p. activation STOPS when readiness does not report a verified contract database' ($o12.Exit -ne 0 -and $o12.Out -match 'did not report ready with a verified contract database')
    $stub = Start-StubValidate -Mode ready
    try { $o13 = Invoke-Rt @('-Action', 'activate', '-ValidateUrl', $stub.Url) -P $P -Env @{ ORQ_STUB_VRT_IMAGES = 'orqentra-validate:local,orqentra-validate:pre-e3'; ORQ_STUB_VRT_CONTAINER_ID = 'c0ffee'; ORQ_STUB_VRT_CONTAINER_ENV = 'PORT=3002|POSTGRES_USER=orqentra_dev|POSTGRES_PASSWORD=x' } }
    finally { Stop-StubValidate $stub }
    Check '10q. activation STOPS when the recreated container does not record the literal role' ($o13.Exit -ne 0 -and $o13.Out -match 'does not record POSTGRES_USER=orqentra_validate')
    $o14 = Invoke-Rt @('-Action', 'activate') -P $P -Env @{ ORQ_STUB_VRT_IMAGES = 'orqentra-validate:local,orqentra-validate:pre-e3'; ORQ_STUB_VRT_UP_FAIL = '1' }
    Check '10r. a failed compose up stops with no fallback' ($o14.Exit -ne 0 -and $o14.Out -match 'docker compose up failed')

    Write-Host '=== 11: status is read-only and secret-free ===' -ForegroundColor Cyan
    $stub = Start-StubValidate -Mode ready
    try {
        $log15 = Join-Path $Fixture 'rt15.log'
        $o15 = Invoke-Rt @('-Action', 'status', '-ValidateUrl', $stub.Url) -P $P -Env @{ ORQ_STUB_VRT_LOG = $log15; ORQ_STUB_VRT_CONTAINER_ID = 'c0ffee'; ORQ_STUB_VRT_CONTAINER_ENV = $EnforcingEnv }
    } finally { Stop-StubValidate $stub }
    Check '11a. status succeeds' ($o15.Exit -eq 0) $o15.Out
    Check '11b. reports the artifact, container, role, overlay and readiness' ($o15.Out -match 'credential artifact : present' -and $o15.Out -match 'database role : orqentra_validate' -and $o15.Out -match 'contract-db overlay : active' -and $o15.Out -match 'readiness : ready=True contract_database_verified=True')
    $mut = @(Read-Log $log15 | Where-Object { $a = $_.Args -join ' '; $a -match ' up | build | down | rm |^tag |^rm |^stop |^start |^restart ' })
    Check '11c. status issued NO mutating docker call' ($mut.Count -eq 0) (($mut | ForEach-Object { $_.Args -join ' ' }) -join ' ; ')
    Check '11d. status never loads the credential (no validate password in any docker child)' (@(Read-Log $log15 | Where-Object { $null -ne $_.EnvSha.ORQENTRA_PG_VALIDATE_PASSWORD }).Count -eq 0)
    Check '11e. status prints no secret' ($o15.Out -notmatch [regex]::Escape($P.Password))

    Write-Host '=== 12: snapshot / rollback (hermetic only) ===' -ForegroundColor Cyan
    $log16 = Join-Path $Fixture 'rt16.log'
    $o16 = Invoke-Rt @('-Action', 'snapshot') -P $P -Env @{ ORQ_STUB_VRT_LOG = $log16; ORQ_STUB_VRT_IMAGES = 'orqentra-validate:local'; ORQ_STUB_VRT_CONTAINER_ID = 'c0ffee'; ORQ_STUB_VRT_CONTAINER_ENV = $EnforcingEnv }
    Check '12a. an already-enforcing container is not recorded as pre-E3' ($o16.Exit -ne 0 -and $o16.Out -match 'ALREADY has the contract-database configuration' -and @(Read-Log $log16 | Where-Object { $_.Args[0] -eq 'tag' }).Count -eq 0)
    $log16b = Join-Path $Fixture 'rt16b.log'
    $o16b = Invoke-Rt @('-Action', 'snapshot') -P $P -Env @{ ORQ_STUB_VRT_LOG = $log16b; ORQ_STUB_VRT_IMAGES = 'orqentra-validate:local'; ORQ_STUB_VRT_CONTAINER_ID = 'c0ffee'; ORQ_STUB_VRT_CONTAINER_ENV = 'PORT=3002|KAFKA_BROKERS=kafka:9092' }
    Check '12b. a pre-E3 container is snapshotted as <image>:pre-e3' ($o16b.Exit -eq 0 -and @(Read-Log $log16b | Where-Object { ($_.Args -join ' ') -eq 'tag orqentra-validate:local orqentra-validate:pre-e3' }).Count -eq 1)
    $o16c = Invoke-Rt @('-Action', 'snapshot') -P $P -Env @{ ORQ_STUB_VRT_IMAGES = 'orqentra-validate:local,orqentra-validate:pre-e3' }
    Check '12c. an existing snapshot is never overwritten' ($o16c.Exit -ne 0 -and $o16c.Out -match 'never overwritten')
    $o17 = Invoke-Rt @('-Action', 'rollback') -P $P -Env @{ ORQ_STUB_VRT_IMAGES = 'orqentra-validate:pre-e3' }
    Check '12d. rollback without confirmation is refused' ($o17.Exit -ne 0 -and $o17.Out -match 'ConfirmRollbackToPreE3Image')
    $stub = Start-StubValidate -Mode down
    try {
        $log17 = Join-Path $Fixture 'rt17.log'
        $o17b = Invoke-Rt @('-Action', 'rollback', '-ConfirmRollbackToPreE3Image', '-ValidateUrl', $stub.Url) -P $P -Env @{ ORQ_STUB_VRT_LOG = $log17; ORQ_STUB_VRT_IMAGES = 'orqentra-validate:pre-e3' }
    } finally { Stop-StubValidate $stub }
    $rb = @(Read-Log $log17 | Where-Object { ($_.Args -join ' ') -match ' up ' })
    Check '12e. confirmed rollback recreates validate WITHOUT the overlay, without building, with no validate secret' (
        $o17b.Exit -eq 0 -and $rb.Count -eq 1 -and ($rb[0].Args -join ' ') -notmatch 'validate-db' -and ($rb[0].Args -join ' ') -match '--no-build --no-deps --force-recreate orqentra-validate$' -and $null -eq $rb[0].EnvSha.ORQENTRA_PG_VALIDATE_PASSWORD) $o17b.Out
    Check '12f. rollback states it restores the previous BUILD, not a permissive mode' ($o17b.Out -match 'previous BUILD, not a permissive mode')

    Write-Host '=== 13: the overlay and the tracked compose/env files ===' -ForegroundColor Cyan
    $overlay = Get-Content (Join-Path $Compose 'docker-compose.validate-db.yml') -Raw
    $overlayCode = ($overlay -split "`r?`n" | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
    Check '13a. POSTGRES_USER is a literal orqentra_validate, not interpolated' ($overlayCode -match '(?m)^\s+POSTGRES_USER: orqentra_validate\s*$')
    Check '13b. the password is fail-closed ${ORQENTRA_PG_VALIDATE_PASSWORD:?...}' ($overlayCode -match 'POSTGRES_PASSWORD: \$\{ORQENTRA_PG_VALIDATE_PASSWORD:\?')
    Check '13c. no default value (:-) and no other interpolation in the overlay' ($overlayCode -notmatch ':-' -and ([regex]::Matches($overlayCode, '\$\{')).Count -eq 1)
    Check '13d. the overlay touches ONLY orqentra-validate' ((([regex]::Matches($overlayCode, '(?m)^  ([a-z][a-z0-9-]*):\s*$')) | ForEach-Object { $_.Groups[1].Value }) -join ',' -eq 'orqentra-validate')
    Check '13e. no owner/API/IAM/ingest identity and no bypass name in the overlay' ($overlayCode -notmatch 'orqentra_dev|orqentra_api|orqentra_iam|orqentra_ingest|DISABLE|SKIP_|PERMISSIVE|OPTIONAL')
    $base = Get-Content (Join-Path $Compose 'docker-compose.yml') -Raw
    Check '13f. the base compose file neither names the injected variable nor includes/extends the overlay' ($base -notmatch 'ORQENTRA_PG_VALIDATE_PASSWORD|validate-db' -and $base -notmatch '(?m)^include:')
    Check '13g. the overlay is not an auto-merged name (docker-compose.override.yml / compose.override.yaml)' ((Test-Path (Join-Path $Compose 'docker-compose.validate-db.yml')) -and -not ((Get-Content (Join-Path $Compose 'docker-compose.override.yml') -Raw) -match 'validate-db|ORQENTRA_PG_VALIDATE'))
    $example = Get-Content (Join-Path $Compose '.env.example') -Raw
    Check '13h. the tracked .env.example carries no validate credential' ($example -notmatch 'ORQENTRA_PG_VALIDATE_PASSWORD')
    $scope = @(':(glob)services/*/src/**', 'infra', 'scripts')
    $hits = @(& git -C $RepoRoot grep -l -E ($Bypass -join '|') -- @scope 2>$null | Where-Object { $_ -notin 'scripts/validate-runtime.ps1', 'scripts/test-validate-runtime.ps1' })
    Check '13i. no service, infra or script file defines a validate enforcement-bypass switch' ($hits.Count -eq 0) ($hits -join ',')
    $listed = if ($toolCode -match '(?s)\$BypassNames = @\((.*?)\)') { @([regex]::Matches($Matches[1], "'([A-Z_]+)'") | ForEach-Object { $_.Groups[1].Value }) } else { @() }
    Check '13j. the tool refuses every name this suite treats as a bypass' (@($Bypass | Where-Object { $_ -cnotin $listed }).Count -eq 0) ($listed -join ',')
    Check '13k. the tool never writes a file with the secret (no Set-Content/Out-File/Add-Content/.env write)' ($toolCode -notmatch 'Set-Content|Out-File|Add-Content|WriteAllText|Export-Clixml')
    Check '13l. after every action above, the compose env file is byte-identical (the tool never writes to it)' ((Get-FileHash -LiteralPath $FixtureEnv).Hash -eq $FixtureEnvHash)
}
finally {
    foreach ($n in $Managed) { [Environment]::SetEnvironmentVariable($n, $Saved[$n], 'Process') }
    Remove-Item -LiteralPath $Fixture -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host "validate-runtime: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
