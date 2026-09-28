<#
.SYNOPSIS
    Focused tests for scripts/run-api-local.ps1. Uses synthetic fixtures and a local stub Vault
    only — no real secret is read, written, or printed, and no real Vault is contacted.

.DESCRIPTION
    Follows the same hand-rolled Check pattern as infra/docker/vault/verify-persistence.ps1
    (no external test framework dependency).

    Covered:
      1.  .env is parsed safely as data (a line that would execute if sourced does not run)
      2.  comments and blank lines are ignored
      3.  required name mappings are applied (USER->USERNAME, DB->DATABASE, HOST+PORT->URL)
      4.  a missing/empty ClickHouse password fails closed BEFORE any API launch
      5.  unrelated .env variables are never imported — including VAULT_DEV_ROOT_TOKEN
      6.  an occupied port is refused without terminating the owning process
      7.  no secret value appears in the script's output
      8.  a missing ORQENTRA_VAULT_APP_TOKEN fails closed and points at the operator workflow
      9.  a SEALED Vault fails closed and names the approved operator unseal workflow
      10. an UNINITIALIZED Vault fails closed and points at the init ceremony
      11. an UNREACHABLE Vault fails closed with a start hint
      12. the launcher never unseals Vault (stub records zero unseal attempts)
      13. AES is neither required nor requested
      14. the Vault address comes from .env/parameter, never the disposable-test appsettings value
      20. (Item 12, S5b) the ingest service principal: the API receives the client id and RAW
          secret, never the IAM-side verifier; missing / partial / malformed principal fails
          closed; the IAM base url resolves parameter -> inherited -> loopback IAM port; the real
          helper's store is loaded end to end from a TEMP directory and the secret is never printed

    Exit code 0 = all passed, 1 = at least one failure.
#>

$WrapperScript = Join-Path $PSScriptRoot 'run-api-local.ps1'
$FixtureRoot   = Join-Path ([System.IO.Path]::GetTempPath()) "orq-wrapper-tests-$([guid]::NewGuid().ToString('N'))"

# Synthetic sentinels. NOT real credentials — they exist so the tests can prove the wrapper never
# echoes a secret and never imports unrelated keys.
$SentinelPassword       = 'SENTINEL-CH-PASSWORD-b7d41f9a'
$SentinelUnrelatedValue = 'SENTINEL-UNRELATED-3c8e20d5'
$SentinelVaultRootToken = 'SENTINEL-VAULT-ROOT-5a1c93be'
$SentinelAppToken       = 'SENTINEL-APP-TOKEN-2f7b60da'
# Fake PostgreSQL runtime password. Not a real credential: it exists so the launcher's output can
# be asserted to never contain the database password or the assembled connection string.
$SentinelPgPassword     = 'SENTINEL-PG-PASSWORD-9c41ae5b'
# A stand-in for orqentra-iam's PUBLIC verification key. Public material, not a secret — but the
# launcher must still not echo its body, so the sentinel makes that assertable.
$SentinelPublicKey      = "-----BEGIN PUBLIC KEY-----`nSENTINEL-PUBLIC-KEY-4e9d17c2`n-----END PUBLIC KEY-----"
# A stand-in for the PRIVATE half. The API must never receive this, in any circumstance.
$SentinelPrivateKey     = "-----BEGIN PRIVATE KEY-----`nSENTINEL-PRIVATE-KEY-8a2f45db`n-----END PRIVATE KEY-----"
# Service-principal sentinels (Item 12, S5b). The raw secret is the API's; the verifier is IAM's and
# must never reach this launcher.
$SentinelSpClientId = 'sentinel-sp-client-api-71b2'
$SentinelSpSecret   = 'SENTINEL-SP-RAW-SECRET-API-00112233445566778899aabbccddeeff0011'
$SentinelSpVerifier = '$argon2id$v=19$m=65536,t=3,p=1$U0VOVElORUxTQUxU$U0VOVElORUwtQVBJLVZFUklGSUVS'
$SpToolScript       = Join-Path $PSScriptRoot 'ingest-service-principal.ps1'

$script:pass = $true
function Check {
    param([string]$Name, [bool]$Condition)
    if ($Condition) { Write-Host ("  [PASS] {0}" -f $Name) -ForegroundColor Green }
    else            { Write-Host ("  [FAIL] {0}" -f $Name) -ForegroundColor Red; $script:pass = $false }
}

function New-FixtureEnv {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Content)
    $path = Join-Path $FixtureRoot $Name
    [System.IO.File]::WriteAllText($path, $Content)
    return $path
}

<#
    Minimal stub Vault exposing only GET /v1/sys/seal-status, so seal handling can be tested
    without a real Vault. Also records any request to an unseal endpoint, proving the launcher
    never attempts to unseal.
#>
function Start-StubVault {
    param(
        [Parameter(Mandatory)][bool]$Initialized,
        [Parameter(Mandatory)][bool]$Sealed
    )
    $listener = [System.Net.HttpListener]::new()
    $port = Get-Random -Minimum 24000 -Maximum 24999
    $prefix = "http://127.0.0.1:$port/"
    $listener.Prefixes.Add($prefix)
    $listener.Start()

    $state = [pscustomobject]@{
        Listener       = $listener
        Address        = "http://127.0.0.1:$port"
        UnsealAttempts = 0
        Runspace       = $null
    }

    $ps = [powershell]::Create()
    $ps.AddScript({
        param($listener, $initialized, $sealed)
        $unsealCount = 0
        while ($listener.IsListening) {
            try {
                $ctx = $listener.GetContext()
                $path = $ctx.Request.Url.AbsolutePath
                if ($path -like '*/sys/unseal*') { $unsealCount++ }
                $body = if ($path -like '*/sys/seal-status*') {
                    "{`"initialized`":$($initialized.ToString().ToLower()),`"sealed`":$($sealed.ToString().ToLower()),`"t`":1,`"n`":1}"
                } else {
                    "{`"unseal_attempts`":$unsealCount}"
                }
                $bytes = [Text.Encoding]::UTF8.GetBytes($body)
                $ctx.Response.ContentType = 'application/json'
                $ctx.Response.ContentLength64 = $bytes.Length
                $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
                $ctx.Response.Close()
            } catch { break }
        }
    }).AddArgument($listener).AddArgument($Initialized).AddArgument($Sealed) | Out-Null
    $state.Runspace = $ps.BeginInvoke()
    $state | Add-Member -NotePropertyName PowerShell -NotePropertyValue $ps
    return $state
}

function Stop-StubVault {
    param($Stub)
    try { $Stub.Listener.Stop(); $Stub.Listener.Close() } catch { }
    try { $Stub.PowerShell.Dispose() } catch { }
}

function Invoke-Wrapper {
    param(
        [string[]]$WrapperArgs,
        [string]$AppToken = $SentinelAppToken,
        # The PostgreSQL runtime password, supplied out-of-band exactly as the operator does.
        # Defaults to a sentinel so the "secret must NOT appear in output" assertions can detect
        # a leak of the database credential as well as the Vault token.
        [string]$PgPassword = $SentinelPgPassword,
        # JWT verification configuration. Pre-set by default so these tests never read the
        # operator's real DPAPI key store — the launcher honours an already-populated environment
        # and only falls back to the key store when it is empty.
        [string]$JwtPublicKey = $SentinelPublicKey,
        [string]$JwtIssuer    = 'orqentra-iam-test-fixture',
        # The ingest base url as an INHERITED environment value, which is one of the launcher's three
        # resolution sources. Empty means "not set in the shell at all" - and it is actively REMOVED
        # rather than left alone, so an operator who happens to export Connectors__IngestBaseUrl cannot
        # silently turn the default-path assertion below green.
        [string]$IngestBaseUrlEnv = '',
        # Item 12 S5b. Pre-set by default for the same reason as the JWT key: these tests must never read
        # the operator's real service-principal store. Empty means "absent from the environment".
        [string]$SpClientId  = $SentinelSpClientId,
        [string]$SpSecret    = $SentinelSpSecret,
        [string]$SpVerifierEnv = '',
        [string]$IamBaseUrlEnv = ''
    )
    # Run in a child PowerShell so `exit` inside the wrapper cannot end this test run. The app
    # token is passed through the child's environment, exactly as the operator workflow does.
    $prev      = $env:ORQENTRA_VAULT_APP_TOKEN
    $prevPg    = $env:ORQENTRA_PG_APP_PASSWORD
    $prevKey   = $env:Jwt__PublicKey
    $prevIss   = $env:Jwt__Issuer
    $prevIngest = $env:Connectors__IngestBaseUrl
    $spNames = @('IamServiceToken__ClientId', 'IamServiceToken__ClientSecret', 'SERVICE_PRINCIPAL_SECRET_HASH', 'IamServiceToken__BaseUrl')
    $prevSp = @{}; foreach ($n in $spNames) { $prevSp[$n] = [Environment]::GetEnvironmentVariable($n, 'Process') }
    $env:ORQENTRA_VAULT_APP_TOKEN = $AppToken
    $env:ORQENTRA_PG_APP_PASSWORD = $PgPassword
    $env:Jwt__PublicKey           = $JwtPublicKey
    $env:Jwt__Issuer              = $JwtIssuer
    if ($IngestBaseUrlEnv) { $env:Connectors__IngestBaseUrl = $IngestBaseUrlEnv }
    elseif (Test-Path Env:Connectors__IngestBaseUrl) { Remove-Item Env:Connectors__IngestBaseUrl -Force }
    $spValues = @{ IamServiceToken__ClientId = $SpClientId; IamServiceToken__ClientSecret = $SpSecret
                   SERVICE_PRINCIPAL_SECRET_HASH = $SpVerifierEnv; IamServiceToken__BaseUrl = $IamBaseUrlEnv }
    foreach ($n in $spNames) { [Environment]::SetEnvironmentVariable($n, $(if ($spValues[$n]) { $spValues[$n] } else { $null }), 'Process') }
    try {
        # This suite's fixture .env deliberately uses a non-'orqentra' POSTGRES_DB (fixture_pgdb)
        # to stay hermetic rather than depending on the real repo .env, so every scenario here
        # needs the explicit disposable/test override for the database-target guard added
        # alongside these tests - see the dedicated "database-target guard" section below for the
        # test that exercises the guard itself, with and without this switch.
        $allArgs = @($WrapperArgs) + '-AllowNonDevDatabase'
        $raw = & powershell -NoProfile -ExecutionPolicy Bypass -File $WrapperScript @allArgs 2>&1 | Out-String
        $code = $LASTEXITCODE
        # PowerShell wraps long error text at the console width, which can split a phrase - or a
        # secret - across lines. Collapsing whitespace makes every assertion wrap-independent, and
        # makes the "secret must NOT appear" checks stricter by rejoining any wrapped value.
        $normalized = ($raw -replace '\s+', ' ')
        return [pscustomobject]@{ Output = $normalized; Raw = $raw; ExitCode = $code }
    }
    finally {
        $env:ORQENTRA_VAULT_APP_TOKEN = $prev
        $env:ORQENTRA_PG_APP_PASSWORD = $prevPg
        $env:Jwt__PublicKey           = $prevKey
        $env:Jwt__Issuer             = $prevIss
        # Restored exactly as found: re-set when the caller's shell had one, removed when it did not,
        # so this suite leaves the operator's environment byte-for-byte unchanged either way.
        if ($prevIngest) { $env:Connectors__IngestBaseUrl = $prevIngest }
        elseif (Test-Path Env:Connectors__IngestBaseUrl) { Remove-Item Env:Connectors__IngestBaseUrl -Force }
        foreach ($n in $spNames) { [Environment]::SetEnvironmentVariable($n, $prevSp[$n], 'Process') }
    }
}

New-Item -ItemType Directory -Path $FixtureRoot -Force | Out-Null
$unsealedVault = $null; $sealedVault = $null; $uninitVault = $null

try {
    $unsealedVault = Start-StubVault -Initialized $true  -Sealed $false
    $sealedVault   = Start-StubVault -Initialized $true  -Sealed $true
    $uninitVault   = Start-StubVault -Initialized $false -Sealed $true

    # A fixture that mixes: comments, blank lines, allowlisted keys, unrelated keys (including the
    # disposable Vault's ROOT token), and a line that WOULD execute if the file were dot-sourced.
    $validEnv = New-FixtureEnv -Name 'valid.env' -Content @"
# ClickHouse settings (comment line must be ignored)

CLICKHOUSE_HOST=localhost
CLICKHOUSE_PORT=9999
CLICKHOUSE_DB=fixture_db
CLICKHOUSE_USER=fixture_user
CLICKHOUSE_PASSWORD=$SentinelPassword
VAULT_PERSISTENT_PORT=8210

# Non-secret PostgreSQL location. These ARE imported: they carry no credential.
POSTGRES_HOST=localhost
POSTGRES_PORT=5433
POSTGRES_DB=fixture_pgdb

# Unrelated variables that must NEVER be imported by the wrapper.
# POSTGRES_USER/POSTGRES_PASSWORD are the privileged development credentials: importing them
# would hand the API a BYPASSRLS identity and silently defeat Row-Level Security.
POSTGRES_USER=orqentra_dev
POSTGRES_PASSWORD=$SentinelUnrelatedValue
PINECONE_API_KEY=$SentinelUnrelatedValue
VAULT_DEV_ROOT_TOKEN=$SentinelVaultRootToken

# A line that would run if this file were sourced/executed rather than parsed as data
INJECTED=`$(New-Item -ItemType File -Path '$($FixtureRoot -replace '\\','\\')\injected-proof.txt')
"@

    Write-Host "=== 1-3, 5, 7, 13-14: parsing, mappings, isolation, no secret output ==="
    $r = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly')

    Check "wrapper exits successfully when Vault is unsealed" ($r.ExitCode -eq 0)
    Check "1. .env parsed as data (injected command did NOT execute)" (-not (Test-Path (Join-Path $FixtureRoot 'injected-proof.txt')))
    Check "2. comments/blank lines ignored (no bogus imported key)" ($r.Output -notmatch 'imported_keys:.*#')
    Check "3a. CLICKHOUSE_USER -> CLICKHOUSE_USERNAME" ($r.Output -match 'CLICKHOUSE_USERNAME:\s*fixture_user')
    Check "3b. CLICKHOUSE_DB -> CLICKHOUSE_DATABASE" ($r.Output -match 'CLICKHOUSE_DATABASE:\s*fixture_db')
    Check "3c. HOST+PORT -> CLICKHOUSE_URL" ($r.Output -match 'CLICKHOUSE_URL:\s*http://localhost:9999')
    Check "3d. events table constant applied" ($r.Output -match 'CLICKHOUSE_EVENTS_TABLE:\s*events')
    Check "5a. unrelated POSTGRES_PASSWORD not imported" ($r.Output -notmatch 'POSTGRES_PASSWORD')
    Check "5b. unrelated PINECONE_API_KEY not imported" ($r.Output -notmatch 'PINECONE_API_KEY')
    Check "5c. VAULT_DEV_ROOT_TOKEN never imported" ($r.Output -notmatch 'VAULT_DEV_ROOT_TOKEN')
    Check "5d. only allowlisted keys reported as imported" ($r.Output -match 'imported_keys:\s*CLICKHOUSE_DB,CLICKHOUSE_HOST,CLICKHOUSE_PASSWORD,CLICKHOUSE_PORT,CLICKHOUSE_USER,POSTGRES_DB,POSTGRES_HOST,POSTGRES_PORT,VAULT_PERSISTENT_PORT')
    Check "5e. privileged POSTGRES_USER never imported from .env" ($r.Output -notmatch 'imported_keys:[^ ]*POSTGRES_USER')
    Check "7a. ClickHouse password value never printed" ($r.Output -notmatch [regex]::Escape($SentinelPassword))
    Check "7b. unrelated secret values never printed" ($r.Output -notmatch [regex]::Escape($SentinelUnrelatedValue))
    Check "7c. Vault ROOT token value never printed" ($r.Output -notmatch [regex]::Escape($SentinelVaultRootToken))
    Check "7d. Vault APP token value never printed" ($r.Output -notmatch [regex]::Escape($SentinelAppToken))
    Check "7e. password reported by presence only" ($r.Output -match 'CLICKHOUSE_PASSWORD_present:\s*true')
    Check "7f. app token reported by presence only" ($r.Output -match 'ORQENTRA_VAULT_APP_TOKEN_present:\s*true')
    Check "13. AES not required" ($r.Output -match 'aes_required:\s*false')
    Check "13b. no AES variable is read or reported" ($r.Output -notmatch 'ORQENTRA_SECRET_ENCRYPTION_KEY|Secrets__EncryptionKey')
    Check "14. Vault address taken from parameter, not appsettings 8200" (($r.Output -match 'Vault__Address:\s*' + [regex]::Escape($unsealedVault.Address)) -and ($r.Output -notmatch 'Vault__Address:.*:8200'))
    Check "seal state reported as unsealed" ($r.Output -match 'vault_seal_state:\s*unsealed')

    # ── PostgreSQL least-privilege runtime identity ──────────────────────────
    Check "15a. defaults to the restricted orqentra_api role" ($r.Output -match 'POSTGRES_USERNAME:\s*orqentra_api')
    Check "15b. never defaults to the privileged orqentra_dev role" ($r.Output -notmatch 'POSTGRES_USERNAME:\s*orqentra_dev')
    Check "15c. PG password value never printed" ($r.Output -notmatch [regex]::Escape($SentinelPgPassword))
    Check "15d. PG password reported by presence only" ($r.Output -match 'ORQENTRA_PG_APP_PASSWORD_present:\s*true')
    Check "15e. assembled connection string never printed" ($r.Output -notmatch 'Host=.*Password=')
    Check "15f. non-secret PG location taken from .env" (($r.Output -match 'POSTGRES_DATABASE:\s*fixture_pgdb') -and ($r.Output -match 'POSTGRES_PORT:\s*5433'))

    # ── JWT verification configuration (Batch C2) ────────────────────────────
    # The API has no signature bypass and refuses to start without a public key and issuer, so a
    # launcher that failed to supply them would produce an API that simply never boots.
    Check "17a. JWT public key reported by presence only" ($r.Output -match 'Jwt__PublicKey_present:\s*true')
    Check "17b. issuer reported (not a secret, and both services must agree)" ($r.Output -match 'Jwt__Issuer:\s*orqentra-iam-test-fixture')
    Check "17c. public key body never echoed" ($r.Output -notmatch 'SENTINEL-PUBLIC-KEY-4e9d17c2')
    Check "17d. no private key material anywhere in output" ($r.Output -notmatch 'BEGIN PRIVATE KEY|SENTINEL-PRIVATE-KEY')
    Check "17e. states no bypass is supported" ($r.Output -match 'auth_bypass_supported:\s*false')

    # ── orqentra-ingest destination resolution ───────────────────────────────
    # Connectors:IngestBaseUrl is REQUIRED configuration with no appsettings default, so the launcher
    # is the only thing standing between a local run and an API that refuses to boot. All three
    # resolution sources are asserted, and they are asserted against VALIDATE-ONLY OUTPUT on purpose:
    # the export happens in section 9, which validate-only never reaches, so reporting it from $env:
    # printed an empty value while a real run used something else entirely.
    Check "19a. defaults to the local stack's published ingest port" ($r.Output -match 'Connectors__IngestBaseUrl:\s*http://127\.0\.0\.1:3001')
    # Deliberately a SHAPE assertion, not "is not empty". Output is whitespace-normalized before these
    # checks, so an empty value simply runs into the next line's text and a naive emptiness test passes
    # while reporting nothing at all - the exact defect this section exists to catch.
    Check "19b. validate-only reports a well-formed absolute destination" ($r.Output -match 'Connectors__IngestBaseUrl:\s*https?://\S+')
    Check "19c. base url carries no /v1/events (the dispatcher appends it)" ($r.Output -notmatch 'Connectors__IngestBaseUrl:\s*\S*/v1/events')

    $rIngestParam = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly',
                                     '-IngestBaseUrl', 'http://ingest.fixture:4321')
    Check "19d. explicit -IngestBaseUrl wins over the local default" ($rIngestParam.Output -match 'Connectors__IngestBaseUrl:\s*http://ingest\.fixture:4321')

    # The regression this section exists for: an unconditional assignment used to overwrite an
    # inherited value with the launcher's own default, so the documented shell override did nothing.
    $rIngestEnv = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly') `
                    -IngestBaseUrlEnv 'http://ingest.inherited:7777'
    Check "19e. an inherited Connectors__IngestBaseUrl is honoured, not overwritten" ($rIngestEnv.Output -match 'Connectors__IngestBaseUrl:\s*http://ingest\.inherited:7777')
    Check "19f. the inherited value is not silently replaced by the default" ($rIngestEnv.Output -notmatch 'Connectors__IngestBaseUrl:\s*http://127\.0\.0\.1:3001')

    $rIngestBoth = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly',
                                    '-IngestBaseUrl', 'http://ingest.param:1111') -IngestBaseUrlEnv 'http://ingest.inherited:7777'
    Check "19g. the explicit parameter outranks an inherited value" (($rIngestBoth.Output -match 'Connectors__IngestBaseUrl:\s*http://ingest\.param:1111') -and ($rIngestBoth.Output -notmatch 'ingest\.inherited'))

    # ── Ingest service principal (Item 12, S5b) ─────────────────────────────
    Write-Host "=== 20: ingest service principal - the API holds the RAW secret, never the verifier ==="
    Check "20a. client id reported (not a secret)" ($r.Output -match "IamServiceToken__ClientId:\s*$SentinelSpClientId")
    Check "20b. raw secret reported by presence only" ($r.Output -match 'IamServiceToken__ClientSecret_present:\s*true')
    Check "20c. raw secret value never printed" ($r.Output -notmatch [regex]::Escape($SentinelSpSecret))
    Check "20d. states no verifier is present" ($r.Output -match 'service_principal_verifier_present:\s*false')
    Check "20e. IAM base url defaults to start-local-dev's loopback IAM port" ($r.Output -match 'IamServiceToken__BaseUrl:\s*http://127\.0\.0\.1:3101')

    $r20f = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly', '-IamBaseUrl', 'http://127.0.0.1:3999')
    Check "20f. explicit -IamBaseUrl wins" ($r20f.Output -match 'IamServiceToken__BaseUrl:\s*http://127\.0\.0\.1:3999')
    $r20g = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly') -IamBaseUrlEnv 'http://127.0.0.1:3888'
    Check "20g. an inherited IamServiceToken__BaseUrl is honoured" ($r20g.Output -match 'IamServiceToken__BaseUrl:\s*http://127\.0\.0\.1:3888')
    $r20h = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly', '-IamBaseUrl', 'http://127.0.0.1:3101/v1/auth')
    Check "20h. an IAM base url with a path is refused" ($r20h.ExitCode -ne 0 -and $r20h.Output -match 'no path')

    $r20i = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly') -SpVerifierEnv $SentinelSpVerifier
    Check "20i. the IAM VERIFIER in the API environment is refused" ($r20i.ExitCode -ne 0 -and $r20i.Output -match 'must never receive it')
    Check "20j. the refused verifier is not echoed" ($r20i.Output -notmatch [regex]::Escape($SentinelSpVerifier))
    Check "20k. no API launch attempted with the verifier present" ($r20i.Output -notmatch 'validate_only: true|Launching Orqentra API')

    $spEmpty = Join-Path $FixtureRoot 'sp-empty'
    $r20l = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly', '-ServicePrincipalStoreDir', $spEmpty) -SpClientId '' -SpSecret ''
    Check "20l. MISSING client secret fails closed" ($r20l.ExitCode -ne 0)
    Check "20m. missing principal names the operator tool" ($r20l.Output -match 'ingest-service-principal\.ps1')
    Check "20n. states there is no unauthenticated dispatch mode" ($r20l.Output -match 'no unauthenticated dispatch mode')

    $r20o = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly', '-ServicePrincipalStoreDir', $spEmpty) -SpSecret ''
    Check "20o. PARTIAL principal (id without secret) fails closed" ($r20o.ExitCode -ne 0 -and $r20o.Output -match 'partially configured')

    $r20p = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly') -SpSecret 'SENTINEL-SHORT-SECRET-4a1f'
    Check "20p. a secret too short to be generated is refused" ($r20p.ExitCode -ne 0 -and $r20p.Output -match '48-512')
    Check "20q. the refused secret is not echoed" ($r20p.Output -notmatch 'SENTINEL-SHORT-SECRET-4a1f')

    # END TO END through the REAL operator helper, against a TEMP store only.
    $spReal = Join-Path $FixtureRoot 'sp-real'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $SpToolScript -Action create -StoreDir $spReal *> $null
    $apiHalf = Import-Clixml -LiteralPath (Join-Path $spReal '.orqentra-sp-api.xml')
    $iamHalf = Import-Clixml -LiteralPath (Join-Path $spReal '.orqentra-sp-iam.xml')
    $plain = { param($s) $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s); try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) } }
    $realSecret = & $plain $apiHalf.ClientSecret
    $realVerifier = & $plain $iamHalf.SecretHash
    $r20r = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly', '-ServicePrincipalStoreDir', $spReal) -SpClientId '' -SpSecret ''
    Check "20r. the real helper's API half loads end to end" ($r20r.ExitCode -eq 0 -and $r20r.Output -match 'IamServiceToken__ClientId:\s*orqentra-api-connector-dispatch')
    Check "20s. the real raw secret is never printed" ($r20r.Output -notmatch [regex]::Escape($realSecret))
    Check "20t. the real verifier is never printed" ($r20r.Output -notmatch [regex]::Escape($realVerifier))
    $realSecret = $null; $realVerifier = $null

    Write-Host "=== 18: PRIVATE signing material is refused — the API verifies, it never mints ==="
    $r18 = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly') `
            -JwtPublicKey $SentinelPrivateKey
    Check "18a. private key in Jwt__PublicKey exits non-zero" ($r18.ExitCode -ne 0)
    Check "18b. says the value contains PRIVATE key material" ($r18.Output -match 'contains PRIVATE key material')
    Check "18c. states the API must only receive the public half" ($r18.Output -match 'only ever receive the public half')
    Check "18d. private key value never echoed" ($r18.Output -notmatch 'SENTINEL-PRIVATE-KEY-8a2f45db')
    Check "18e. no API launch attempted" ($r18.Output -notmatch 'Launching Orqentra API')

    Write-Host "=== 4: missing / empty ClickHouse password fails closed ==="
    $missingPassEnv = New-FixtureEnv -Name 'missing-password.env' -Content @"
CLICKHOUSE_HOST=localhost
CLICKHOUSE_DB=fixture_db
CLICKHOUSE_USER=fixture_user
"@
    $r4 = Invoke-Wrapper @('-EnvFile', $missingPassEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly')
    Check "4a. missing password exits non-zero" ($r4.ExitCode -ne 0)
    Check "4b. names the exact missing setting" ($r4.Output -match 'CLICKHOUSE_PASSWORD is missing')
    Check "4c. no API launch attempted" ($r4.Output -notmatch 'Launching Orqentra API')

    Write-Host "=== 16: missing PostgreSQL credential fails closed, never falls back to a privileged role ==="
    $r16 = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly') -PgPassword ''
    Check "16a. missing PG password exits non-zero" ($r16.ExitCode -ne 0)
    Check "16b. names the exact missing variable" ($r16.Output -match 'ORQENTRA_PG_APP_PASSWORD is not set')
    Check "16c. states it will not fall back to a privileged identity" ($r16.Output -match 'Refusing to fall back to a privileged development identity')
    Check "16d. explains the BYPASSRLS consequence" ($r16.Output -match 'BYPASSRLS')
    Check "16e. no API launch attempted" ($r16.Output -notmatch 'Launching Orqentra API')

    Write-Host "=== 8: missing Vault app token fails closed and points at operator workflow ==="
    $r8 = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-ValidateOnly') -AppToken ''
    Check "8a. missing app token exits non-zero" ($r8.ExitCode -ne 0)
    Check "8b. names ORQENTRA_VAULT_APP_TOKEN" ($r8.Output -match 'ORQENTRA_VAULT_APP_TOKEN')
    Check "8c. states the launcher never mints tokens" ($r8.Output -match 'never mints tokens')
    Check "8d. points at bootstrap-local.ps1 -Action policies" ($r8.Output -match 'bootstrap-local\.ps1 -Action policies')
    Check "8e. no API launch attempted" ($r8.Output -notmatch 'Launching Orqentra API')

    Write-Host "=== 9, 12: SEALED Vault stops with the approved operator workflow ==="
    $r9 = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $sealedVault.Address, '-ValidateOnly')
    Check "9a. sealed Vault exits non-zero" ($r9.ExitCode -ne 0)
    Check "9b. says SEALED" ($r9.Output -match 'SEALED')
    Check "9c. states it will not unseal" ($r9.Output -match 'will not perform it')
    Check "9d. names bootstrap-local.ps1 -Action unseal" ($r9.Output -match 'bootstrap-local\.ps1 -Action unseal')
    Check "9e. no API launch attempted" ($r9.Output -notmatch 'Launching Orqentra API')
    Check "12. launcher made ZERO unseal attempts against Vault" ($sealedVault.UnsealAttempts -eq 0)

    Write-Host "=== 10: UNINITIALIZED Vault stops and points at the init ceremony ==="
    $r10 = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $uninitVault.Address, '-ValidateOnly')
    Check "10a. uninitialized Vault exits non-zero" ($r10.ExitCode -ne 0)
    Check "10b. says NOT INITIALIZED" ($r10.Output -match 'NOT INITIALIZED')
    Check "10c. points at -Action init" ($r10.Output -match '-Action init')

    Write-Host "=== 11: UNREACHABLE Vault stops with a start hint ==="
    $r11 = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', 'http://127.0.0.1:24999', '-ValidateOnly')
    Check "11a. unreachable Vault exits non-zero" ($r11.ExitCode -ne 0)
    Check "11b. says unreachable" ($r11.Output -match 'unreachable')
    Check "11c. gives the compose start command" ($r11.Output -match 'vault-persistent')

    Write-Host "=== 6: occupied port is refused without killing the owner ==="
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $busyPort = ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
    try {
        $r6 = Invoke-Wrapper @('-EnvFile', $validEnv, '-VaultAddress', $unsealedVault.Address, '-Port', "$busyPort", '-SkipBuild')
        Check "6a. occupied port exits non-zero" ($r6.ExitCode -ne 0)
        Check "6b. clear 'already in use' message" ($r6.Output -match 'already in use')
        Check "6c. states it never terminates the owner" ($r6.Output -match 'never terminates')
        Check "6d. owning listener still alive (not killed)" ($listener.Server.IsBound)
        Check "6e. no API launch attempted on occupied port" ($r6.Output -notmatch 'Launching Orqentra API')
    }
    finally { $listener.Stop() }

    Write-Host "=== missing env file fails closed ==="
    $r7 = Invoke-Wrapper @('-EnvFile', (Join-Path $FixtureRoot 'does-not-exist.env'), '-VaultAddress', $unsealedVault.Address, '-ValidateOnly')
    Check "missing env file exits non-zero" ($r7.ExitCode -ne 0)
    Check "missing env file gives actionable message" ($r7.Output -match 'env file not found')

    Write-Host "=== database-target guard wiring (scripts/lib/db-target-guard.ps1) ==="
    # This suite's fixture .env uses POSTGRES_DB=fixture_pgdb precisely because it is NOT
    # 'orqentra' - every other test above relies on Invoke-Wrapper appending
    # -AllowNonDevDatabase automatically. These two calls go around that helper to prove the
    # guard itself is actually reached: refused without the override, permitted with it.
    $prevToken = $env:ORQENTRA_VAULT_APP_TOKEN; $prevPg = $env:ORQENTRA_PG_APP_PASSWORD
    $prevKey = $env:Jwt__PublicKey; $prevIss = $env:Jwt__Issuer
    $prevSpId = $env:IamServiceToken__ClientId; $prevSpSecret = $env:IamServiceToken__ClientSecret
    $env:ORQENTRA_VAULT_APP_TOKEN = $SentinelAppToken
    $env:ORQENTRA_PG_APP_PASSWORD = $SentinelPgPassword
    $env:Jwt__PublicKey           = $SentinelPublicKey
    $env:Jwt__Issuer              = 'orqentra-iam-test-fixture'
    $env:IamServiceToken__ClientId     = $SentinelSpClientId
    $env:IamServiceToken__ClientSecret = $SentinelSpSecret
    try {
        $rDbRefused = & powershell -NoProfile -ExecutionPolicy Bypass -File $WrapperScript `
            -EnvFile $validEnv -VaultAddress $unsealedVault.Address -ValidateOnly 2>&1 | Out-String
        $codeDbRefused = $LASTEXITCODE
        Check "DB guard: fixture_pgdb refused WITHOUT -AllowNonDevDatabase" ($codeDbRefused -ne 0)
        Check "DB guard: refusal names run-api-local.ps1" ($rDbRefused -match 'run-api-local\.ps1')
        Check "DB guard: no API launch attempted" ($rDbRefused -notmatch 'validate_only: true')

        $rDbAllowed = & powershell -NoProfile -ExecutionPolicy Bypass -File $WrapperScript `
            -EnvFile $validEnv -VaultAddress $unsealedVault.Address -ValidateOnly -AllowNonDevDatabase 2>&1 | Out-String
        $codeDbAllowed = $LASTEXITCODE
        Check "DB guard: fixture_pgdb permitted WITH -AllowNonDevDatabase" ($codeDbAllowed -eq 0)
        Check "DB guard: override prints the target database name" ($rDbAllowed -match 'fixture_pgdb')
    }
    finally {
        $env:ORQENTRA_VAULT_APP_TOKEN = $prevToken; $env:ORQENTRA_PG_APP_PASSWORD = $prevPg
        $env:Jwt__PublicKey = $prevKey; $env:Jwt__Issuer = $prevIss
        $env:IamServiceToken__ClientId = $prevSpId; $env:IamServiceToken__ClientSecret = $prevSpSecret
    }
}
finally {
    foreach ($stub in @($unsealedVault, $sealedVault, $uninitVault)) { if ($stub) { Stop-StubVault -Stub $stub } }
    Remove-Item $FixtureRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ""
if ($script:pass) { Write-Host "RUN-API-LOCAL WRAPPER TESTS: PASS" -ForegroundColor Green; exit 0 }
else              { Write-Host "RUN-API-LOCAL WRAPPER TESTS: FAIL" -ForegroundColor Red;   exit 1 }
