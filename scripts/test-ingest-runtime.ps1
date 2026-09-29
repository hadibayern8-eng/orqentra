<#
.SYNOPSIS
    Tests for scripts/ingest-runtime.ps1 and infra/docker/docker-compose.ingest-auth.yml (Item 12, S5b).

.DESCRIPTION
    HERMETIC. No container is created, built, tagged or recreated: docker is replaced by
    scripts/test-support/stub-docker-runtime.ps1, except for `docker compose config`, which only
    RENDERS configuration (from a fixture env file built from the tracked .env.example) and touches
    no daemon state. The ingest HTTP checks hit a local stub listener. The real DPAPI stores are
    never read: every value is a synthetic sentinel supplied through the environment.

    Covered:
      1.  validate reports identity/presence only; no secret printed
      2.  a missing ingest DB credential fails closed and never falls back to another identity
      3.  every foreign secret in the launcher's environment is refused (the docker CLI would inherit it)
      4.  an auth-bypass variable is refused
      5.  a .env that defines an injected name is refused
      6.  a private key in the verification-key slot is refused
      7.  the RENDERED container environment: POSTGRES_USER is the literal orqentra_ingest even with
          a hostile POSTGRES_USER exported; password and key are exactly the injected values; no
          service-principal, IAM, API or private-key variable is present; no bypass variable exists
      8.  activate refuses without a pre-cutover snapshot
      9.  activate: the docker CLI child receives the ingest secrets through its ENVIRONMENT only,
          never on its command line, and holds no other service's secret; ONLY orqentra-ingest is
          recreated, with the overlay
      10. activate STOPS if anonymous POST /v1/events is not refused with 401 + WWW-Authenticate
      11. snapshot refuses to record an already-authenticated container as the pre-cutover image
      12. rollback requires -ConfirmRollbackToPreS5Image, then recreates ingest WITHOUT the overlay
          and without any injected secret
      13. the overlay file: literal role, fail-closed ${...:?} for every injected value, no defaults,
          no bypass; the base compose and the tracked .env.example carry none of the injected names
#>
$ErrorActionPreference = 'Continue'
$Tool      = Join-Path $PSScriptRoot 'ingest-runtime.ps1'
$StubDock  = Join-Path $PSScriptRoot 'test-support\stub-docker-runtime.ps1'
$RepoRoot  = Split-Path -Parent $PSScriptRoot
$Compose   = Join-Path $RepoRoot 'infra\docker'
$Fixture   = Join-Path ([IO.Path]::GetTempPath()) "orq-ingest-rt-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $Fixture -Force | Out-Null
$FixtureEnv = Join-Path $Fixture 'fixture.env'
Copy-Item (Join-Path $Compose '.env.example') $FixtureEnv

$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
function ShaText([string]$t) { $s = [Security.Cryptography.SHA256]::Create(); try { ([BitConverter]::ToString($s.ComputeHash([Text.Encoding]::UTF8.GetBytes($t))) -replace '-', '').ToLower() } finally { $s.Dispose() } }

$SentinelPg     = 'SENTINEL-INGEST-PG-PASSWORD-' + [guid]::NewGuid().ToString('N')
$SentinelPubPem = "-----BEGIN PUBLIC KEY-----`nU0VOVElORUwtSU5HRVNULVBVQkxJQy1LRVk=`n-----END PUBLIC KEY-----"
$SentinelIssuer = 'orqentra-iam-runtime-fixture'
$EscapedPub     = ($SentinelPubPem -replace "`n", '\n')

# Everything the tool treats as another service's secret. Saved and cleared so the operator's own
# shell cannot influence (or be influenced by) this suite, restored at the end.
$Foreign = @('IamServiceToken__ClientSecret', 'SERVICE_PRINCIPAL_SECRET_HASH', 'ORQENTRA_PG_APP_PASSWORD', 'ORQENTRA_PG_IAM_PASSWORD',
             'ORQENTRA_VAULT_APP_TOKEN', 'ORQENTRA_VAULT_IAM_TOKEN', 'ORQENTRA_MIGRATION_VAULT_TOKEN', 'JWT_PRIVATE_KEY',
             'PGPASSWORD', 'POSTGRES_PASSWORD', 'FLYWAY_PASSWORD')
# Every name that would describe an unauthenticated ingest mode. None may exist as a switch anywhere;
# the tool must refuse each one when it is merely present.
$Bypass = @('AUTH_OPTIONAL', 'ALLOW_ANONYMOUS_INGEST', 'DISABLE_SERVICE_TOKEN_VALIDATION', 'INGEST_AUTH_DISABLED')
$Managed = $Foreign + $Bypass + @('ORQENTRA_PG_INGEST_PASSWORD', 'Jwt__PublicKey', 'Jwt__Issuer', 'POSTGRES_USER',
                        'ORQ_STUB_RT_LOG', 'ORQ_STUB_RT_IMAGES', 'ORQ_STUB_RT_CONTAINER_ENV')
$Saved = @{}; foreach ($n in $Managed) { $Saved[$n] = [Environment]::GetEnvironmentVariable($n, 'Process'); [Environment]::SetEnvironmentVariable($n, $null, 'Process') }

function Invoke-Rt {
    param([string[]]$ToolArgs, [hashtable]$Env = @{}, [switch]$NoDefaults, [string]$DockerCommand = $StubDock)
    $set = @{}
    if (-not $NoDefaults) { $set = @{ ORQENTRA_PG_INGEST_PASSWORD = $SentinelPg; Jwt__PublicKey = $SentinelPubPem; Jwt__Issuer = $SentinelIssuer } }
    foreach ($k in $Env.Keys) { $set[$k] = $Env[$k] }
    foreach ($k in $set.Keys) { [Environment]::SetEnvironmentVariable($k, $set[$k], 'Process') }
    try {
        $raw = & powershell -NoProfile -ExecutionPolicy Bypass -File $Tool @ToolArgs -EnvFile $FixtureEnv -DockerCommand $DockerCommand -HealthTimeoutSeconds 6 2>&1 | Out-String
        return [pscustomobject]@{ Out = ($raw -replace '\s+', ' '); Exit = $LASTEXITCODE }
    }
    finally { foreach ($k in $set.Keys) { [Environment]::SetEnvironmentVariable($k, $null, 'Process') } }
}
function Read-Log { param([string]$Path) if (Test-Path $Path) { @(Get-Content $Path | ForEach-Object { $_ | ConvertFrom-Json }) } else { @() } }

# Stub ingest: /health -> 200; POST /v1/events -> 401 + WWW-Authenticate (enforcing) or 202 (anonymous).
function Start-StubIngest {
    param([ValidateSet('enforcing', 'anonymous')][string]$Mode)
    $l = New-Object System.Net.HttpListener
    $port = Get-Random -Minimum 27000 -Maximum 27899
    $l.Prefixes.Add("http://127.0.0.1:$port/"); $l.Start()
    $ps = [powershell]::Create()
    $ps.AddScript({
        param($l, $mode)
        while ($l.IsListening) {
            try {
                $ctx = $l.GetContext()
                if ($ctx.Request.HttpMethod -eq 'POST') {
                    if ($mode -eq 'enforcing') { $ctx.Response.StatusCode = 401; $ctx.Response.AddHeader('WWW-Authenticate', 'Bearer') }
                    else { $ctx.Response.StatusCode = 202 }
                }
                else { $ctx.Response.StatusCode = 200 }
                $ctx.Response.Close()
            } catch { break }
        }
    }).AddArgument($l).AddArgument($Mode) | Out-Null
    $ps.BeginInvoke() | Out-Null
    return [pscustomobject]@{ Url = "http://127.0.0.1:$port"; L = $l; P = $ps }
}
function Stop-StubIngest { param($s) try { $s.L.Stop(); $s.L.Close() } catch { }; try { $s.P.Dispose() } catch { } }

try {
    Write-Host '=== 1: validate ===' -ForegroundColor Cyan
    $v = Invoke-Rt @('-Action', 'validate')
    Check '1a. validate succeeds' ($v.Exit -eq 0) $v.Out
    Check '1b. runtime role is orqentra_ingest' ($v.Out -match 'POSTGRES_USER: orqentra_ingest')
    Check '1c. password reported by presence only' ($v.Out -match 'ORQENTRA_PG_INGEST_PASSWORD_present: true' -and $v.Out -notmatch [regex]::Escape($SentinelPg))
    Check '1d. key reported by presence only' ($v.Out -notmatch 'U0VOVElORUwtSU5HRVNULVBVQkxJQy1LRVk')
    Check '1e. states no auth-optional mode exists' ($v.Out -match 'auth_optional_supported: false')

    Write-Host '=== 2: missing ingest DB credential ===' -ForegroundColor Cyan
    $empty = Join-Path $Fixture 'empty-store'
    $v2 = Invoke-Rt @('-Action', 'validate', '-StoreDir', $empty) -NoDefaults -Env @{ Jwt__PublicKey = $SentinelPubPem; Jwt__Issuer = $SentinelIssuer }
    Check '2a. missing DB credential fails closed' ($v2.Exit -ne 0 -and $v2.Out -match 'orqentra_ingest database credential is not available')
    Check '2b. refuses any fallback identity' ($v2.Out -match 'Refusing to fall back to any other database identity')
    Check '2c. names the provisioning step' ($v2.Out -match 'provision-role')

    Write-Host '=== 3-6: refusals ===' -ForegroundColor Cyan
    foreach ($n in $Foreign) {
        $o = Invoke-Rt @('-Action', 'validate') -Env @{ $n = "SENTINEL-FOREIGN-$n-7c1d" }
        Check "3. foreign secret $n in the environment is refused, not echoed" ($o.Exit -ne 0 -and $o.Out -match [regex]::Escape($n) -and $o.Out -notmatch "SENTINEL-FOREIGN-$n-7c1d")
    }
    foreach ($n in $Bypass) {
        $o4 = Invoke-Rt @('-Action', 'validate') -Env @{ $n = 'true' }
        Check "4. bypass name $n is refused" ($o4.Exit -ne 0 -and $o4.Out -match [regex]::Escape($n) -and $o4.Out -match 'no unauthenticated ingest mode')
    }
    $badEnv = Join-Path $Fixture 'bad.env'
    (Get-Content $FixtureEnv) + 'ORQENTRA_PG_INGEST_PASSWORD=from-dot-env' | Set-Content $badEnv -Encoding utf8
    $raw5 = & powershell -NoProfile -ExecutionPolicy Bypass -Command "`$env:ORQENTRA_PG_INGEST_PASSWORD='$SentinelPg'; `$env:Jwt__PublicKey='x'; & '$Tool' -Action validate -EnvFile '$badEnv' -DockerCommand '$StubDock'" 2>&1 | Out-String
    Check '5. a .env defining an injected name is refused' ($raw5 -match 'come only from this tool, never from .env')
    $o6 = Invoke-Rt @('-Action', 'validate') -Env @{ Jwt__PublicKey = "-----BEGIN PRIVATE KEY-----`nU0VOVElORUwtUFJJVkFURQ==`n-----END PRIVATE KEY-----" }
    Check '6. a private key in the verification-key slot is refused' ($o6.Exit -ne 0 -and $o6.Out -match 'PUBLIC half' -and $o6.Out -notmatch 'U0VOVElORUwtUFJJVkFURQ')

    Write-Host '=== 7: rendered container environment (docker compose config, no daemon state) ===' -ForegroundColor Cyan
    $o7 = Invoke-Rt @('-Action', 'render') -DockerCommand 'docker' -Env @{ POSTGRES_USER = 'orqentra_dev' }
    Check '7a. render succeeds' ($o7.Exit -eq 0) $o7.Out
    Check '7b. POSTGRES_USER is the literal orqentra_ingest despite an exported POSTGRES_USER=orqentra_dev' ($o7.Out -match 'POSTGRES_USER: orqentra_ingest ')
    Check '7c. in-network host, port and database' ($o7.Out -match 'POSTGRES_HOST: postgres ' -and $o7.Out -match 'POSTGRES_PORT: 5432 ' -and $o7.Out -match 'POSTGRES_DB: orqentra ')
    Check '7d. POSTGRES_PASSWORD is exactly the injected ingest password' ($o7.Out -match "POSTGRES_PASSWORD_sha256_12: $((ShaText $SentinelPg).Substring(0, 12))")
    Check '7e. JWT_PUBLIC_KEY is exactly the injected public key (escaped form)' ($o7.Out -match "JWT_PUBLIC_KEY_sha256_12: $((ShaText $EscapedPub).Substring(0, 12))")
    Check '7f. JWT_ISSUER is the injected issuer' ($o7.Out -match "JWT_ISSUER: $SentinelIssuer")
    $names = if ($o7.Out -match 'rendered_env_names: (\S+)') { $Matches[1] -split ',' } else { @() }
    $expected = @('JWT_ISSUER', 'JWT_PUBLIC_KEY', 'KAFKA_BROKERS', 'KAFKA_CLIENT_ID', 'KAFKA_RAW_EVENTS_TOPIC_PREFIX', 'LOG_LEVEL', 'NODE_ENV', 'PORT',
                  'POSTGRES_DB', 'POSTGRES_HOST', 'POSTGRES_PASSWORD', 'POSTGRES_PORT', 'POSTGRES_USER')
    Check '7g. the container environment is EXACTLY the expected set of names' (($names -join ',') -eq ($expected -join ',')) ($names -join ',')
    Check '7h. no service-principal, IAM, API, private-key or bypass variable reaches ingest' (@($names | Where-Object { $_ -match 'SERVICE_PRINCIPAL|IamServiceToken|PRIVATE|VAULT|AUTH_OPTIONAL|ANONYMOUS|DISABLE' }).Count -eq 0)
    Check '7i. no secret printed by render' ($o7.Out -notmatch [regex]::Escape($SentinelPg))

    Write-Host '=== 8-10: activate ===' -ForegroundColor Cyan
    $log8 = Join-Path $Fixture 'rt8.log'
    $o8 = Invoke-Rt @('-Action', 'activate') -Env @{ ORQ_STUB_RT_LOG = $log8; ORQ_STUB_RT_IMAGES = 'orqentra-ingest:local' }
    Check '8a. activate without a pre-cutover snapshot is refused' ($o8.Exit -ne 0 -and $o8.Out -match 'No pre-cutover snapshot')
    Check '8b. no compose call was made' (@(Read-Log $log8 | Where-Object { $_.Args[0] -eq 'compose' }).Count -eq 0)

    $stub = Start-StubIngest -Mode enforcing
    try {
        $log9 = Join-Path $Fixture 'rt9.log'
        $o9 = Invoke-Rt @('-Action', 'activate', '-IngestUrl', $stub.Url) -Env @{ ORQ_STUB_RT_LOG = $log9; ORQ_STUB_RT_IMAGES = 'orqentra-ingest:local,orqentra-ingest:pre-s5' }
    } finally { Stop-StubIngest $stub }
    Check '9a. activate succeeds against an enforcing ingest' ($o9.Exit -eq 0) $o9.Out
    $up = @(Read-Log $log9 | Where-Object { $_.Args[0] -eq 'compose' })
    Check '9b. exactly one compose call' ($up.Count -eq 1)
    if ($up.Count -eq 1) {
        $a = $up[0].Args -join ' '
        Check '9c. it recreates ONLY orqentra-ingest (--no-deps --force-recreate, last arg the service)' ($a -match 'up -d --build --no-deps --force-recreate orqentra-ingest$')
        Check '9d. it includes the auth overlay after the base and override files' ($a -match '-f docker-compose\.yml( -f docker-compose\.override\.yml)? -f docker-compose\.ingest-auth\.yml')
        Check '9e. the compose child received the ingest password through its ENVIRONMENT' ($up[0].EnvSha.ORQENTRA_PG_INGEST_PASSWORD -eq (ShaText $SentinelPg))
        Check '9f. ... and the escaped public key and issuer' ($up[0].EnvSha.ORQENTRA_INGEST_JWT_PUBLIC_KEY -eq (ShaText $EscapedPub) -and $up[0].EnvSha.ORQENTRA_INGEST_JWT_ISSUER -eq (ShaText $SentinelIssuer))
        Check '9g. no secret on the compose command line' ($a -notmatch [regex]::Escape($SentinelPg) -and $a -notmatch 'BEGIN PUBLIC KEY')
        $foreignSeen = @($Foreign | Where-Object { $up[0].EnvSha.PSObject.Properties[$_] -and $null -ne $up[0].EnvSha.$_ })
        Check '9h. the compose child holds NO other service''s secret' ($foreignSeen.Count -eq 0) ($foreignSeen -join ',')
    }
    Check '9i. activation proved 401 for an anonymous POST' ($o9.Out -match 'anonymous POST /v1/events: 401')

    $stub = Start-StubIngest -Mode anonymous
    try {
        $o10 = Invoke-Rt @('-Action', 'activate', '-IngestUrl', $stub.Url) -Env @{ ORQ_STUB_RT_IMAGES = 'orqentra-ingest:local,orqentra-ingest:pre-s5' }
    } finally { Stop-StubIngest $stub }
    Check '10. activation STOPS when an anonymous POST is accepted' ($o10.Exit -ne 0 -and $o10.Out -match 'did NOT refuse an anonymous POST')

    Write-Host '=== 11: snapshot guard ===' -ForegroundColor Cyan
    $log11 = Join-Path $Fixture 'rt11.log'
    $o11 = Invoke-Rt @('-Action', 'snapshot') -NoDefaults -Env @{ ORQ_STUB_RT_LOG = $log11; ORQ_STUB_RT_IMAGES = 'orqentra-ingest:local'
        ORQ_STUB_RT_CONTAINER_ENV = 'PORT=3001|JWT_PUBLIC_KEY=x|POSTGRES_USER=orqentra_ingest' }
    Check '11a. an already-authenticated container is not recorded as pre-cutover' ($o11.Exit -ne 0 -and $o11.Out -match 'ALREADY the authenticated configuration')
    Check '11b. no tag was made' (@(Read-Log $log11 | Where-Object { $_.Args[0] -eq 'tag' }).Count -eq 0)
    $log11b = Join-Path $Fixture 'rt11b.log'
    $o11b = Invoke-Rt @('-Action', 'snapshot') -NoDefaults -Env @{ ORQ_STUB_RT_LOG = $log11b; ORQ_STUB_RT_IMAGES = 'orqentra-ingest:local'
        ORQ_STUB_RT_CONTAINER_ENV = 'PORT=3001|KAFKA_BROKERS=kafka:9092' }
    Check '11c. a pre-cutover container is snapshotted as orqentra-ingest:pre-s5' ($o11b.Exit -eq 0 -and @(Read-Log $log11b | Where-Object { ($_.Args -join ' ') -eq 'tag orqentra-ingest:local orqentra-ingest:pre-s5' }).Count -eq 1)
    $o11c = Invoke-Rt @('-Action', 'snapshot') -NoDefaults -Env @{ ORQ_STUB_RT_IMAGES = 'orqentra-ingest:local,orqentra-ingest:pre-s5' }
    Check '11d. an existing snapshot is never overwritten' ($o11c.Exit -ne 0 -and $o11c.Out -match 'never overwritten')

    Write-Host '=== 12: rollback ===' -ForegroundColor Cyan
    $o12 = Invoke-Rt @('-Action', 'rollback') -NoDefaults -Env @{ ORQ_STUB_RT_IMAGES = 'orqentra-ingest:pre-s5' }
    Check '12a. rollback without confirmation is refused' ($o12.Exit -ne 0 -and $o12.Out -match 'ConfirmRollbackToPreS5Image')
    $stub = Start-StubIngest -Mode anonymous
    try {
        $log12 = Join-Path $Fixture 'rt12.log'
        $o12b = Invoke-Rt @('-Action', 'rollback', '-ConfirmRollbackToPreS5Image', '-IngestUrl', $stub.Url) -NoDefaults -Env @{ ORQ_STUB_RT_LOG = $log12; ORQ_STUB_RT_IMAGES = 'orqentra-ingest:pre-s5' }
    } finally { Stop-StubIngest $stub }
    Check '12b. confirmed rollback succeeds' ($o12b.Exit -eq 0) $o12b.Out
    $calls = @(Read-Log $log12)
    Check '12c. it retags the snapshot as :local' (@($calls | Where-Object { ($_.Args -join ' ') -eq 'tag orqentra-ingest:pre-s5 orqentra-ingest:local' }).Count -eq 1)
    $rb = @($calls | Where-Object { $_.Args[0] -eq 'compose' })
    Check '12d. it recreates ingest WITHOUT the auth overlay and without building' ($rb.Count -eq 1 -and ($rb[0].Args -join ' ') -notmatch 'ingest-auth' -and ($rb[0].Args -join ' ') -match '--no-build --no-deps --force-recreate orqentra-ingest$')
    Check '12e. no ingest secret is handed to the rollback compose call' ($rb.Count -eq 1 -and $null -eq $rb[0].EnvSha.ORQENTRA_PG_INGEST_PASSWORD)
    Check '12f. rollback states it restores the previous BUILD, not an optional-auth mode' ($o12b.Out -match 'previous BUILD, not an optional-auth mode')

    Write-Host '=== 13: the overlay and the tracked compose/env files ===' -ForegroundColor Cyan
    $overlay = Get-Content (Join-Path $Compose 'docker-compose.ingest-auth.yml') -Raw
    Check '13a. POSTGRES_USER is a literal, not interpolated' ($overlay -match '(?m)^\s+POSTGRES_USER: orqentra_ingest\s*$')
    Check '13b. every injected value is fail-closed ${...:?}' ($overlay -match 'POSTGRES_PASSWORD: \$\{ORQENTRA_PG_INGEST_PASSWORD:\?' -and $overlay -match 'JWT_PUBLIC_KEY: \$\{ORQENTRA_INGEST_JWT_PUBLIC_KEY:\?' -and $overlay -match 'JWT_ISSUER: \$\{ORQENTRA_INGEST_JWT_ISSUER:\?')
    Check '13c. no default value (:-) anywhere in the overlay' ($overlay -notmatch ':-')
    $overlayCode = ($overlay -split "`r?`n" | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
    Check '13d. no auth-bypass variable in the overlay' ($overlayCode -notmatch 'AUTH_OPTIONAL|ALLOW_ANONYMOUS|DISABLE_SERVICE_TOKEN|INGEST_AUTH_DISABLED')
    $base = Get-Content (Join-Path $Compose 'docker-compose.yml') -Raw
    Check '13e. the base compose file carries none of the injected names' ($base -notmatch 'ORQENTRA_PG_INGEST_PASSWORD|ORQENTRA_INGEST_JWT')
    $example = Get-Content (Join-Path $Compose '.env.example') -Raw
    Check '13f. the tracked .env.example carries none of the injected names' ($example -notmatch 'ORQENTRA_PG_INGEST_PASSWORD|ORQENTRA_INGEST_JWT')
    # ':(glob)' with '**': a plain wildcard pathspec must match the WHOLE path, so 'services/*/src'
    # matched the directory name and no file beneath it - the service half of this scan was vacuous.
    $scope = @(':(glob)services/*/src/**', 'infra')
    $scanned = @(& git -C $RepoRoot ls-files -- @scope 2>$null)
    Check '13g-0. the bypass scan covers service source (anti-vacuity: ingest-env.ts is in scope)' (
        $scanned -contains 'services/orqentra-ingest/src/config/ingest-env.ts' -and @($scanned | Where-Object { $_ -like 'infra/*' }).Count -gt 0) "files in scope: $($scanned.Count)"
    $hits = & git -C $RepoRoot grep -l -E ($Bypass -join '|') -- @scope 2>$null
    Check '13g. no service source or infra file defines an auth-bypass switch' (-not $hits) ($hits -join ',')
    $toolCode = Get-Content -LiteralPath $Tool -Raw
    $listed = if ($toolCode -match '(?m)^\$BypassNames\s*=\s*@\(([^)]*)\)') { @([regex]::Matches($Matches[1], "'([A-Z_]+)'") | ForEach-Object { $_.Groups[1].Value }) } else { @() }
    Check '13h. the tool''s own refusal list names every forbidden bypass name, INGEST_AUTH_DISABLED included' (@($Bypass | Where-Object { $_ -cnotin $listed }).Count -eq 0) ("listed: $($listed -join ',')")
}
finally {
    foreach ($n in $Managed) { [Environment]::SetEnvironmentVariable($n, $Saved[$n], 'Process') }
    Remove-Item -LiteralPath $Fixture -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host "ingest-runtime: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
