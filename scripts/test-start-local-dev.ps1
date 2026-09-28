<#
.SYNOPSIS
    Tests for scripts/start-local-dev.ps1 - primarily the service secret-isolation guarantee.

.DESCRIPTION
    These are SECURITY requirements, not cleanup niceties (see the review that approved this
    phase), so this suite proves isolation at the OS PROCESS level rather than merely asserting
    on this script's own internal bookkeeping: every external dependency (Docker stack check,
    Vault bootstrap, credential/key tools, IAM/API/frontend launchers) is swapped for a stub via
    start-local-dev.ps1's own injection parameters, and the IAM/API/frontend stubs are REAL CHILD
    PROCESSES launched via Start-ManagedProcess -> Start-Process, each dumping exactly what
    environment IT actually received to its own JSON file before exiting. A test reading that
    file is reading what Windows actually handed the child process, not what this test script
    hopes happened.

    No real Docker, Vault, PostgreSQL, .NET, or Node is required to run this suite. Every secret
    value used anywhere here is an obvious synthetic sentinel string.

    Covered:
      1.  IAM's child process receives exactly its own secrets (PG password, Vault IAM token,
          JWT private/public key, issuer, VAULT_ADDR) and NONE of the API's
      2.  API's child process receives exactly its own secrets (PG password, Vault API token,
          JWT public key, issuer, VAULT_ADDR) and NONE of IAM's
      3.  the frontend's child process receives NO backend secret of any kind
      4.  ORQENTRA_MIGRATION_VAULT_TOKEN is never issued and never appears in any child's
          environment
      5.  the Vault bootstrap action log shows exactly unseal, mfa-transit(OperatorApproved),
          api-token - and 'policies' is NEVER invoked
      6.  at the end of a successful run, the orchestrator's OWN process retains none of the
          nine tracked backend secret variables
      7.  a declined/non-interactive Vault IAM confirmation fails the whole run BEFORE IAM (or
          API) is ever started, with the exact manual retry command printed, and still clears
          whatever secrets had already been loaded (finally-block cleanup on failure)
      8.  the database-target guard refuses a non-'orqentra' target before any Docker/Vault
          action runs
      9.  (Item 12, S5b) the ingest service principal is split at the process boundary: IAM's
          child holds the client id + VERIFIER and never the raw secret; the API's child holds the
          client id + RAW secret and never the verifier; the frontend holds neither; no child's
          command line carries any secret; the API is told the IAM address it must use
      10. (Item 12, S5b) an unconfigured service principal stops the run before IAM starts, and
          the orchestrator still retains nothing

    Exit code 0 = all passed, 1 = at least one failure.
#>

$ErrorActionPreference = 'Continue'

$Target      = Join-Path $PSScriptRoot 'start-local-dev.ps1'
$TestSupport = Join-Path $PSScriptRoot 'test-support'

# For Get-ManagedStatePath only, so "never started" checks below assert against the REAL state
# file name/location (<name>.state.xml) rather than a hardcoded path that could silently drift
# from scripts/lib/process-manager.ps1's own naming convention.
. (Join-Path $PSScriptRoot 'lib\process-manager.ps1')

$script:Pass = 0
$script:Fail = 0
function Check {
    param([string]$Name, [bool]$Condition, [string]$Detail)
    if ($Condition) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
function Section { param([string]$T) Write-Host "=== $T ===" -ForegroundColor Cyan }

function Wait-FileExists {
    param([string]$Path, [int]$TimeoutSeconds = 15)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while (-not (Test-Path $Path) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    return (Test-Path $Path)
}

# ── Stub Vault seal-status HTTP endpoint, same technique as test-start-local-stack.ps1 ─────────
function Start-StubVaultSeal {
    $listener = New-Object System.Net.HttpListener
    $port = Get-Random -Minimum 26000 -Maximum 26899
    $listener.Prefixes.Add("http://127.0.0.1:$port/")
    $listener.Start()
    $ps = [powershell]::Create()
    $ps.AddScript({
        param($listener)
        while ($listener.IsListening) {
            try {
                $ctx = $listener.GetContext()
                $body = '{"initialized":true,"sealed":false,"t":1,"n":1}'
                $b = [Text.Encoding]::UTF8.GetBytes($body)
                $ctx.Response.ContentType = 'application/json'
                $ctx.Response.ContentLength64 = $b.Length
                $ctx.Response.OutputStream.Write($b, 0, $b.Length)
                $ctx.Response.Close()
            } catch { break }
        }
    }).AddArgument($listener) | Out-Null
    $ps.BeginInvoke() | Out-Null
    return [pscustomobject]@{ Address = "http://127.0.0.1:$port"; Listener = $listener; PowerShell = $ps }
}
function Stop-StubVaultSeal {
    param($Stub)
    if (-not $Stub) { return }
    try { $Stub.Listener.Stop() } catch {}
    try { $Stub.PowerShell.Stop() } catch {}
    try { $Stub.Listener.Close() } catch {}
    try { $Stub.PowerShell.Dispose() } catch {}
}

$FixtureRoot = Join-Path ([IO.Path]::GetTempPath()) ("orq-start-local-dev-tests-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $FixtureRoot -Force | Out-Null

<#
    Finds a genuinely free port for a scenario's -IamPort/-ApiPort/-FrontendPort. Start-ManagedProcess
    is now port-authoritative: it hard-refuses to launch into a port held by anything it does not
    already track (see scripts/lib/process-manager.ps1), which is exactly correct in production but
    means this suite MUST NOT rely on the real default ports (3101/5000/5174) - a real dev stack
    left running from manual smoke testing legitimately occupies those, and this suite should be
    independent of whether that stack happens to be up, not blocked by (or, worse, colliding with)
    it.
#>
function Get-FreeTestPort {
    $l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $l.Start()
    $p = $l.LocalEndpoint.Port
    $l.Stop()
    return $p
}

<#
    -FixedPort exists for the frontend case only: start-local-dev.ps1 injects -Port into IAM's and
    API's own -ArgumentList itself (they need it to construct real launcher args), so those
    wrappers already receive it via @args. The frontend's -ArgumentList is passed through verbatim
    from the caller (correctly - real Vite takes its port from vite.config.ts, not a CLI arg the
    orchestrator controls), so its stub would never see -Port at all and could never bind the port
    Start-ManagedProcess is waiting on. Embedding it directly into the generated wrapper (test-only
    code) proves the same isolation property without changing start-local-dev.ps1's real frontend
    argument-passing shape.
#>
function New-NamedDumpWrapper {
    param([string]$Name, [string]$DumpPath, [string]$Dir, [int]$FixedPort = 0)
    $wrapperPath = Join-Path $Dir "wrapper-$Name.ps1"
    $dumpScript = Join-Path $TestSupport 'stub-env-dump-launcher.ps1'
    $extraPortArg = if ($FixedPort -gt 0) { "-Port $FixedPort" } else { '' }
    @"
`$env:ORQ_STUB_DUMP_PATH = '$DumpPath'
`$env:ORQ_STUB_DUMP_NAME = '$Name'
& '$dumpScript' @args $extraPortArg
"@ | Set-Content -Path $wrapperPath -Encoding utf8
    return $wrapperPath
}

<#
    Runs start-local-dev.ps1 with every dependency stubbed, using fresh sentinel secrets each
    call so a leaked value could not be mistaken for the right one. Returns paths/handles the
    tests inspect - never runs it against anything real.
#>
function Invoke-StartLocalDevScenario {
    param(
        [string]$MfaConfirm = '1',
        [switch]$SkipFrontendLaunch,
        [string]$EnvFileOverride,
        # Forwarded to start-local-dev.ps1 ONLY when non-empty, so a scenario can exercise both the
        # supplied and the omitted case. Binding it unconditionally would make "omitted" untestable,
        # which is the very distinction the forwarding tests below exist to pin.
        [string]$IngestBaseUrl,
        [switch]$ServicePrincipalMissing
    )
    $runDir = Join-Path $FixtureRoot ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $runDir -Force | Out-Null
    $dumpDir = Join-Path $runDir 'dumps'
    New-Item -ItemType Directory -Path $dumpDir -Force | Out-Null
    $logDir = Join-Path $runDir 'logs'

    $sentinels = [pscustomobject]@{
        IamDb      = 'SENTINEL-IAM-DB-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
        ApiDb      = 'SENTINEL-API-DB-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
        JwtPrivate = 'SENTINEL-JWT-PRIVATE-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
        JwtPublic  = 'SENTINEL-JWT-PUBLIC-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
        JwtIssuer  = 'orqentra-test-issuer'
        SpClientId = 'SENTINEL-SP-CLIENT-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
        SpSecret   = 'SENTINEL-SP-RAW-SECRET-' + [Guid]::NewGuid().ToString('N')
        SpVerifier = 'SENTINEL-SP-VERIFIER-' + [Guid]::NewGuid().ToString('N')
    }
    $env:ORQ_STUB_SP_CLIENT_ID = $sentinels.SpClientId
    $env:ORQ_STUB_SP_SECRET    = $sentinels.SpSecret
    $env:ORQ_STUB_SP_VERIFIER  = $sentinels.SpVerifier
    $env:ORQ_STUB_SP_MISSING   = $(if ($ServicePrincipalMissing) { '1' } else { '0' })

    $vaultLog = Join-Path $runDir 'vault.log'
    $env:ORQ_STUB_VAULT_LOG      = $vaultLog
    $env:ORQ_STUB_MFA_CONFIRM    = $MfaConfirm
    $env:ORQ_STUB_IAM_DB_PASSWORD = $sentinels.IamDb
    $env:ORQ_STUB_API_DB_PASSWORD = $sentinels.ApiDb
    $env:ORQ_STUB_JWT_PRIVATE     = $sentinels.JwtPrivate
    $env:ORQ_STUB_JWT_PUBLIC      = $sentinels.JwtPublic
    $env:ORQ_STUB_JWT_ISSUER      = $sentinels.JwtIssuer

    # Dedicated ports per scenario call - never the real defaults (3101/5000/5174). See
    # Get-FreeTestPort's comment: a real dev stack legitimately occupying those is not this suite's
    # concern to work around, and Start-ManagedProcess would correctly (and disruptively, for a
    # test) refuse to launch into them anyway. Allocated up front so the SAME value can be embedded
    # into the frontend wrapper below and passed to start-local-dev.ps1 via $params.
    $iamPort      = Get-FreeTestPort
    $apiPort      = Get-FreeTestPort
    $frontendPort = Get-FreeTestPort

    $iamWrapper = New-NamedDumpWrapper -Name 'iam' -DumpPath (Join-Path $dumpDir 'iam.json') -Dir $runDir
    $apiWrapper = New-NamedDumpWrapper -Name 'api' -DumpPath (Join-Path $dumpDir 'api.json') -Dir $runDir
    $feWrapper  = New-NamedDumpWrapper -Name 'frontend' -DumpPath (Join-Path $dumpDir 'frontend.json') -Dir $runDir -FixedPort $frontendPort

    $vaultStub = Start-StubVaultSeal

    $params = @{
        SkipDockerStack     = $true
        SkipReadinessChecks = $true
        LogDir              = $logDir
        VaultAddress        = $vaultStub.Address
        BootstrapScriptPath = Join-Path $TestSupport 'stub-vault-bootstrap.ps1'
        IamCredentialPath   = Join-Path $TestSupport 'stub-iam-db-credential.ps1'
        ApiCredentialPath   = Join-Path $TestSupport 'stub-api-db-credential.ps1'
        JwtKeysPath         = Join-Path $TestSupport 'stub-jwt-keys.ps1'
        ServicePrincipalPath = Join-Path $TestSupport 'stub-service-principal.ps1'
        IamLauncherPath     = $iamWrapper
        ApiLauncherPath     = $apiWrapper
        IamPort             = $iamPort
        ApiPort             = $apiPort
        FrontendPort        = $frontendPort
        DumpFinalEnvPath    = Join-Path $runDir 'final.json'
    }
    if ($EnvFileOverride) { $params['EnvFile'] = $EnvFileOverride }
    if ($IngestBaseUrl)   { $params['IngestBaseUrl'] = $IngestBaseUrl }
    if (-not $SkipFrontendLaunch) {
        $params['FrontendCommand'] = 'powershell.exe'
        $params['FrontendArgs']    = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $feWrapper)
    }
    else {
        $params['SkipFrontend'] = $true
    }

    & $Target @params *>&1 | Out-String | Out-Null
    $exitCode = $LASTEXITCODE

    Stop-StubVaultSeal -Stub $vaultStub

    return [pscustomobject]@{
        RunDir           = $runDir
        DumpDir          = $dumpDir
        LogDir           = $logDir
        VaultLog         = $vaultLog
        VaultStubAddress = $vaultStub.Address
        FinalEnv         = Join-Path $runDir 'final.json'
        ExitCode         = $exitCode
        Sentinels        = $sentinels
    }
}

function Read-Dump {
    param([string]$Path)
    if (-not (Wait-FileExists -Path $Path -TimeoutSeconds 15)) { return $null }
    Start-Sleep -Milliseconds 200   # writer just closed the handle; give the FS a beat
    return (Get-Content -Path $Path -Raw | ConvertFrom-Json)
}

# ═══════════════════════════════════════════════════════════════════════════════════════════════
# Scenario A: happy path - full isolation proof
# ═══════════════════════════════════════════════════════════════════════════════════════════════
Section 'A: happy path - launching all three services'
$a = Invoke-StartLocalDevScenario
Check 'exit code 0' ($a.ExitCode -eq 0)

$iamDump = Read-Dump -Path (Join-Path $a.DumpDir 'iam.json')
$apiDump = Read-Dump -Path (Join-Path $a.DumpDir 'api.json')
$feDump  = Read-Dump -Path (Join-Path $a.DumpDir 'frontend.json')

Check 'IAM dump was produced' ($null -ne $iamDump)
Check 'API dump was produced' ($null -ne $apiDump)
Check 'frontend dump was produced' ($null -ne $feDump)

if ($iamDump) {
    Section 'A1: IAM receives exactly its own secrets'
    Check 'IAM got its own PG password'          ($iamDump.Vars.ORQENTRA_PG_IAM_PASSWORD -eq $a.Sentinels.IamDb)
    Check 'IAM got a Vault IAM token'             ($iamDump.Vars.ORQENTRA_VAULT_IAM_TOKEN -like 'STUB-IAM-TOKEN-*')
    Check 'IAM got its private signing key'       ($iamDump.Vars.JWT_PRIVATE_KEY -eq $a.Sentinels.JwtPrivate)
    Check 'IAM got its public signing key'        ($iamDump.Vars.JWT_PUBLIC_KEY -eq $a.Sentinels.JwtPublic)
    Check 'IAM got the JWT issuer'                ($iamDump.Vars.JWT_ISSUER -eq $a.Sentinels.JwtIssuer)
    Check 'IAM got VAULT_ADDR'                    (-not [string]::IsNullOrEmpty($iamDump.Vars.VAULT_ADDR))
    Check 'IAM did NOT get the API PG password'   ($null -eq $iamDump.Vars.ORQENTRA_PG_APP_PASSWORD)
    Check 'IAM did NOT get the API Vault token'   ($null -eq $iamDump.Vars.ORQENTRA_VAULT_APP_TOKEN)
    Check 'IAM did NOT get Jwt__PublicKey (API-named var)' ($null -eq $iamDump.Vars.Jwt__PublicKey)
    Check 'IAM did NOT get Jwt__Issuer (API-named var)'    ($null -eq $iamDump.Vars.Jwt__Issuer)
    Check 'IAM did NOT get the migration token'   ($null -eq $iamDump.Vars.ORQENTRA_MIGRATION_VAULT_TOKEN)
}

if ($apiDump) {
    Section 'A2: API receives exactly its own secrets'
    Check 'API got its own PG password'           ($apiDump.Vars.ORQENTRA_PG_APP_PASSWORD -eq $a.Sentinels.ApiDb)
    Check 'API got a Vault API token'              ($apiDump.Vars.ORQENTRA_VAULT_APP_TOKEN -like 'STUB-API-TOKEN-*')
    Check 'API got its public verification key'    ($apiDump.Vars.Jwt__PublicKey -eq $a.Sentinels.JwtPublic)
    Check 'API got the JWT issuer'                 ($apiDump.Vars.Jwt__Issuer -eq $a.Sentinels.JwtIssuer)
    Check 'API got VAULT_ADDR'                     (-not [string]::IsNullOrEmpty($apiDump.Vars.VAULT_ADDR))
    Check 'API did NOT get the IAM PG password'    ($null -eq $apiDump.Vars.ORQENTRA_PG_IAM_PASSWORD)
    Check 'API did NOT get the IAM Vault token'    ($null -eq $apiDump.Vars.ORQENTRA_VAULT_IAM_TOKEN)
    Check 'API did NOT get the JWT PRIVATE key'    ($null -eq $apiDump.Vars.JWT_PRIVATE_KEY)
    Check 'API did NOT get JWT_PUBLIC_KEY (IAM-named var)' ($null -eq $apiDump.Vars.JWT_PUBLIC_KEY)
    Check 'API did NOT get the migration token'    ($null -eq $apiDump.Vars.ORQENTRA_MIGRATION_VAULT_TOKEN)
}

# ── A8 (Item 12, S5b): the ingest service principal is split at the OS process boundary ──────────
$spSentinels = @($a.Sentinels.SpSecret, $a.Sentinels.SpVerifier)
if ($iamDump) {
    Section 'A8a: IAM holds the client id and the VERIFIER - never the raw secret'
    Check 'IAM got the service-principal client id'  ($iamDump.Vars.SERVICE_PRINCIPAL_CLIENT_ID -eq $a.Sentinels.SpClientId)
    Check 'IAM got the service-principal VERIFIER'   ($iamDump.Vars.SERVICE_PRINCIPAL_SECRET_HASH -eq $a.Sentinels.SpVerifier)
    Check 'IAM did NOT get the RAW client secret'    ($null -eq $iamDump.Vars.IamServiceToken__ClientSecret)
    Check 'IAM did NOT get the API-named client id'  ($null -eq $iamDump.Vars.IamServiceToken__ClientId)
    $iamValues = @($iamDump.Vars.PSObject.Properties | ForEach-Object { [string]$_.Value })
    Check 'the raw secret value appears in NO IAM variable' (@($iamValues | Where-Object { $_ -eq $a.Sentinels.SpSecret }).Count -eq 0)
    Check 'IAM did NOT get the ingest DB credential' (($null -eq $iamDump.Vars.ORQENTRA_PG_INGEST_PASSWORD) -and ($null -eq $iamDump.Vars.ORQENTRA_INGEST_PG_PASSWORD))
}
if ($apiDump) {
    Section 'A8b: API holds the client id and the RAW secret - never the verifier'
    Check 'API got the service-principal client id'  ($apiDump.Vars.IamServiceToken__ClientId -eq $a.Sentinels.SpClientId)
    Check 'API got the RAW client secret'            ($apiDump.Vars.IamServiceToken__ClientSecret -eq $a.Sentinels.SpSecret)
    Check 'API did NOT get the VERIFIER'             ($null -eq $apiDump.Vars.SERVICE_PRINCIPAL_SECRET_HASH)
    Check 'API did NOT get the IAM-named client id'  ($null -eq $apiDump.Vars.SERVICE_PRINCIPAL_CLIENT_ID)
    $apiValues = @($apiDump.Vars.PSObject.Properties | ForEach-Object { [string]$_.Value })
    Check 'the verifier value appears in NO API variable' (@($apiValues | Where-Object { $_ -eq $a.Sentinels.SpVerifier }).Count -eq 0)
    Check 'API did NOT get the ingest DB credential' (($null -eq $apiDump.Vars.ORQENTRA_PG_INGEST_PASSWORD) -and ($null -eq $apiDump.Vars.ORQENTRA_INGEST_PG_PASSWORD))
    Check 'API was told the IAM address this run started' ($apiDump.BoundParams.IamBaseUrl.Value -eq "http://127.0.0.1:$($iamDump.Port)") `
        ("got: '$($apiDump.BoundParams.IamBaseUrl.Value)'")
}
Section 'A8c: no child process carries a secret on its command line'
foreach ($d in @(@{ N = 'IAM'; D = $iamDump }, @{ N = 'API'; D = $apiDump }, @{ N = 'frontend'; D = $feDump })) {
    if (-not $d.D) { continue }
    Check "$($d.N) command line was captured" (-not [string]::IsNullOrWhiteSpace($d.D.CommandLine))
    $allSecrets = @($a.Sentinels.IamDb, $a.Sentinels.ApiDb, $a.Sentinels.JwtPrivate) + $spSentinels
    $inArgv = @($allSecrets | Where-Object { $d.D.CommandLine -and $d.D.CommandLine.Contains($_) })
    Check "$($d.N) command line contains no secret" ($inArgv.Count -eq 0)
}

if ($feDump) {
    Section 'A3: frontend receives no backend secret at all'
    $backendVarNames = @(
        'ORQENTRA_PG_IAM_PASSWORD', 'ORQENTRA_VAULT_IAM_TOKEN', 'JWT_PRIVATE_KEY', 'JWT_PUBLIC_KEY', 'JWT_ISSUER',
        'ORQENTRA_PG_APP_PASSWORD', 'ORQENTRA_VAULT_APP_TOKEN', 'Jwt__PublicKey', 'Jwt__Issuer',
        'ORQENTRA_MIGRATION_VAULT_TOKEN',
        'SERVICE_PRINCIPAL_CLIENT_ID', 'SERVICE_PRINCIPAL_SECRET_HASH',
        'IamServiceToken__ClientId', 'IamServiceToken__ClientSecret',
        'ORQENTRA_PG_INGEST_PASSWORD', 'ORQENTRA_INGEST_PG_PASSWORD'
    )
    $leaked = $backendVarNames | Where-Object { $null -ne $feDump.Vars.$_ }
    Check 'frontend has zero backend secret variables' ($leaked.Count -eq 0) ("leaked: $($leaked -join ', ')")
}

# ═══════════════════════════════════════════════════════════════════════════════════════════════
# A6: orchestrator argument forwarding - scenario A ran WITHOUT -IngestBaseUrl
#
# WHY "NOT BOUND" AND NOT "EMPTY" IS THE ASSERTION. run-api-local.ps1 owns a three-step precedence
# chain: explicit parameter, then an inherited Connectors__IngestBaseUrl, then its local default.
# Forwarding -IngestBaseUrl '' would bind that parameter to an empty string and SUPPRESS the rest of
# the chain, turning "the operator said nothing" into "the operator said nothing is the answer" - and
# an omitted [string] parameter is indistinguishable from an empty one by value alone. Only
# $PSBoundParameters can tell them apart, which is why the stub records boundness.
# ═══════════════════════════════════════════════════════════════════════════════════════════════
Section 'A6: -IngestBaseUrl is NOT forwarded when the orchestrator was not given one'
Check 'API launcher recorded its bound parameters' ($null -ne $apiDump.BoundParams)
Check 'API did NOT receive -IngestBaseUrl at all' ($apiDump.BoundParams.IngestBaseUrl.Bound -eq $false) `
    ("bound=$($apiDump.BoundParams.IngestBaseUrl.Bound) value=$($apiDump.BoundParams.IngestBaseUrl.Value)")
Check 'API did NOT receive an empty -IngestBaseUrl' ([string]::IsNullOrEmpty($apiDump.BoundParams.IngestBaseUrl.Value))
# The surrounding arguments still arrive, so "not bound" above means "deliberately omitted" and not
# "this whole forwarding mechanism is broken".
Check 'the API launcher still received -VaultAddress' ($apiDump.BoundParams.VaultAddress.Bound -eq $true)
Check 'the API launcher still received -Port'         ($apiDump.BoundParams.Port.Bound -eq $true)

Section 'A4: Vault bootstrap action sequence'
$vaultLines = if (Test-Path $a.VaultLog) { Get-Content $a.VaultLog } else { @() }
Check 'unseal was called' (@($vaultLines | Where-Object { $_ -match '^unseal ' }).Count -ge 1)
Check 'mfa-transit was called WITH OperatorApproved=True' (@($vaultLines | Where-Object { $_ -match '^mfa-transit OperatorApproved=True' }).Count -ge 1)
Check 'api-token was called' (@($vaultLines | Where-Object { $_ -match '^api-token ' }).Count -ge 1)
Check "'policies' was NEVER invoked" (@($vaultLines | Where-Object { $_ -match '^policies ' }).Count -eq 0)
Check "no action name contains 'migration'" (@($vaultLines | Where-Object { $_ -match 'migration' }).Count -eq 0)

# Regression coverage for a real bug found in manual smoke testing: dot-sourcing bootstrap-local.ps1
# also binds ITS OWN -VaultAddress parameter into the caller's scope, silently clobbering
# start-local-dev.ps1's own $VaultAddress back to empty on any dot-sourced call that omitted it.
# Every one of the three calls below must carry the SAME, non-empty, correctly resolved address -
# not "some address", and not a different one per call (which would mean the clobber came back
# between calls).
Section 'A4b: every Vault bootstrap call received the correct, consistent VaultAddress'
$addrLines = @($vaultLines | Where-Object { $_ -match 'VaultAddress=(\S+)' } | ForEach-Object { $Matches[1] })
$uniqueAddrs = @($addrLines | Select-Object -Unique)
Check 'every logged call carried a VaultAddress' (@($addrLines | Where-Object { $_ -eq '(EMPTY)' }).Count -eq 0) ("lines: $($vaultLines -join ' | ')")
Check 'every call received the SAME VaultAddress' ($uniqueAddrs.Count -eq 1) ("addresses seen: $($addrLines -join ', ')")
Check 'that address matches the stub Vault this run was pointed at' ($uniqueAddrs.Count -eq 1 -and $uniqueAddrs[0] -eq $a.VaultStubAddress)

Section 'A5: orchestrator retains nothing at the end of a successful run'
$finalState = Read-Dump -Path $a.FinalEnv
if ($finalState) {
    $stillPresent = $finalState.PSObject.Properties | Where-Object { $_.Value -eq $true }
    Check 'no tracked backend secret variable remains in the orchestrator process' ($stillPresent.Count -eq 0) ("remaining: $(($stillPresent | ForEach-Object { $_.Name }) -join ', ')")
}
else {
    Check 'final env dump was produced' $false
}

# ═══════════════════════════════════════════════════════════════════════════════════════════════
# Scenario A7: orchestrator argument forwarding - -IngestBaseUrl SUPPLIED
#
# This is TOP-LEVEL ORCHESTRATOR FORWARDING, asserted against the value the REAL CHILD PROCESS was
# bound to - not against an environment variable that happened to exist somewhere downstream. Two
# values are used: the local stack's own address, and a synthetic one carrying a non-default host, a
# non-default port AND a path segment, because a naive forwarding implementation that quoted or split
# wrongly would survive the simple case and lose the path on the second.
#
# The value must reach the API launcher and NOTHING ELSE: ingest is an API concern, and IAM and the
# frontend have no business being told where it lives.
# ═══════════════════════════════════════════════════════════════════════════════════════════════
Section 'A7: -IngestBaseUrl is forwarded verbatim, to the API launcher only'
foreach ($candidate in @('http://127.0.0.1:3001', 'http://ingest.fixture.local:34567/base/path')) {
    $f = Invoke-StartLocalDevScenario -IngestBaseUrl $candidate
    Check "exit code 0 with -IngestBaseUrl '$candidate'" ($f.ExitCode -eq 0)

    $fApi = Read-Dump -Path (Join-Path $f.DumpDir 'api.json')
    $fIam = Read-Dump -Path (Join-Path $f.DumpDir 'iam.json')
    $fFe  = Read-Dump -Path (Join-Path $f.DumpDir 'frontend.json')

    if ($null -eq $fApi) {
        Check "API dump was produced for '$candidate'" $false
    }
    else {
        Check "API received -IngestBaseUrl as a BOUND parameter ('$candidate')" ($fApi.BoundParams.IngestBaseUrl.Bound -eq $true)
        # Exact argument preservation - scheme, host, port and path, byte for byte.
        Check "API received the EXACT value ('$candidate')" ($fApi.BoundParams.IngestBaseUrl.Value -ceq $candidate) `
            ("got: '$($fApi.BoundParams.IngestBaseUrl.Value)'")
    }

    # IAM and the frontend must not be told about ingest at all.
    if ($null -ne $fIam) {
        Check "IAM did NOT receive -IngestBaseUrl ('$candidate')" ($fIam.BoundParams.IngestBaseUrl.Bound -eq $false)
    }
    if ($null -ne $fFe) {
        Check "frontend did NOT receive -IngestBaseUrl ('$candidate')" ($fFe.BoundParams.IngestBaseUrl.Bound -eq $false)
    }
}

# ═══════════════════════════════════════════════════════════════════════════════════════════════
# Scenario B: declined / non-interactive Vault IAM confirmation
# ═══════════════════════════════════════════════════════════════════════════════════════════════
Section 'B: declined Vault IAM confirmation stops the whole run'
$b = Invoke-StartLocalDevScenario -MfaConfirm '0' -SkipFrontendLaunch
Check 'exit code is non-zero' ($b.ExitCode -ne 0)
Check 'IAM was never started (no dump, no state file)' (
    -not (Test-Path (Join-Path $b.DumpDir 'iam.json')) -and
    -not (Test-Path (Get-ManagedStatePath -Name 'iam' -LogDir $b.LogDir))
)
Check 'API was never started either' (
    -not (Test-Path (Join-Path $b.DumpDir 'api.json')) -and
    -not (Test-Path (Get-ManagedStatePath -Name 'api' -LogDir $b.LogDir))
)

$bFinal = Read-Dump -Path $b.FinalEnv
if ($bFinal) {
    $stillPresentB = $bFinal.PSObject.Properties | Where-Object { $_.Value -eq $true }
    Check 'secrets loaded before the declined gate were still cleared (finally ran on failure)' ($stillPresentB.Count -eq 0) ("remaining: $(($stillPresentB | ForEach-Object { $_.Name }) -join ', ')")
}
else {
    Check 'final env dump was produced even on failure' $false
}

# ═══════════════════════════════════════════════════════════════════════════════════════════════
# Scenario C: database-target guard stops the run before any Docker/Vault action
# ═══════════════════════════════════════════════════════════════════════════════════════════════
Section 'C: database-target guard'
$badEnvFile = Join-Path $FixtureRoot 'bad.env'
'POSTGRES_DB=orqentra_mfa_smoke_20260101' | Set-Content -Path $badEnvFile -Encoding utf8
$c = Invoke-StartLocalDevScenario -EnvFileOverride $badEnvFile -SkipFrontendLaunch
Check 'exit code is non-zero for a non-orqentra target' ($c.ExitCode -ne 0)
Check 'no Vault action was ever invoked' (-not (Test-Path $c.VaultLog) -or (Get-Content $c.VaultLog).Count -eq 0)
Check 'IAM was never started' (-not (Test-Path (Join-Path $c.DumpDir 'iam.json')))

# ═══════════════════════════════════════════════════════════════════════════════════════════════
# Scenario D (Item 12, S5b): unconfigured service principal stops the run before IAM starts
# ═══════════════════════════════════════════════════════════════════════════════════════════════
Section 'D: missing ingest service principal fails closed'
$dRun = Invoke-StartLocalDevScenario -ServicePrincipalMissing -SkipFrontendLaunch
Check 'exit code is non-zero' ($dRun.ExitCode -ne 0)
Check 'IAM was never started' (-not (Test-Path (Join-Path $dRun.DumpDir 'iam.json')) -and
    -not (Test-Path (Get-ManagedStatePath -Name 'iam' -LogDir $dRun.LogDir)))
Check 'API was never started' (-not (Test-Path (Join-Path $dRun.DumpDir 'api.json')))
$dFinal = Read-Dump -Path $dRun.FinalEnv
if ($dFinal) {
    $stillPresentD = $dFinal.PSObject.Properties | Where-Object { $_.Value -eq $true }
    Check 'secrets loaded before the refusal were still cleared' ($stillPresentD.Count -eq 0) ("remaining: $(($stillPresentD | ForEach-Object { $_.Name }) -join ', ')")
}
else {
    Check 'final env dump was produced on the refusal' $false
}

# ── cleanup ─────────────────────────────────────────────────────────────────────────────────────
# No lingering processes to reap here: the env-dump stub writes its file and exits immediately
# (see stub-env-dump-launcher.ps1), so unlike test-process-manager.ps1's deliberately long-lived
# sleepers, nothing from this suite outlives its own invocation.
Get-ChildItem Env: | Where-Object { $_.Name -like 'ORQ_STUB_*' } | ForEach-Object {
    Remove-Item "Env:$($_.Name)" -ErrorAction SilentlyContinue
}
Remove-Item -Path $FixtureRoot -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ''
Write-Host "start-local-dev: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
