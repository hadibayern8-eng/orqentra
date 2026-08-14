<#
.SYNOPSIS
    Tests for scripts/start-local-stack.ps1 (state-first design).

.DESCRIPTION
    Stub-based unit tests plus READ-ONLY real-Docker contract tests.

    The stub models the real contract that the previous stub did not - distinct Service
    and Name, inspect keyed by container name, and Health absent (not null) on containers
    without a healthcheck - so the three defects found in the live test cannot hide again:

      1. service name reused as container name  -> stub's inspect rejects service names
      2. Go-template access to optional Health  -> fixtures without a Health key
      3. compose up recreating a healthy stack  -> zero-mutation assertions

    No test mutates the real stack. The real-Docker section issues only `compose ps`,
    `compose config`, and `inspect`.

.NOTES
    Run:  powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-start-local-stack.ps1
#>

$ErrorActionPreference = 'Continue'

$ScriptsDir  = $PSScriptRoot
$RepoRoot    = Split-Path -Parent $ScriptsDir
$Target      = Join-Path $ScriptsDir 'start-local-stack.ps1'
$StubDocker  = Join-Path $ScriptsDir 'test-support\stub-docker.ps1'
$ComposeDir  = Join-Path $RepoRoot 'infra\docker'
$FixtureRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("orq-stack-tests-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))

$PipelineStages = @('orqentra-ingest','orqentra-validate','orqentra-resolve','orqentra-classify','orqentra-enrich','orqentra-store')

$script:Pass = 0
$script:Fail = 0
function Check {
    param([string]$Name, [bool]$Condition, [string]$Detail)
    if ($Condition) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
function Section { param([string]$T) Write-Host "=== $T ===" -ForegroundColor Cyan }

# --- stub Vault ---------------------------------------------------------------
function Start-StubVault {
    param([bool]$Initialized = $true, [bool]$Sealed = $false)
    $listener = New-Object System.Net.HttpListener
    $port = Get-Random -Minimum 26000 -Maximum 26899
    $listener.Prefixes.Add("http://127.0.0.1:$port/")
    $listener.Start()
    $ps = [powershell]::Create()
    $ps.AddScript({
        param($listener, $initialized, $sealed)
        while ($listener.IsListening) {
            try {
                $ctx = $listener.GetContext()
                $body = "{`"initialized`":$($initialized.ToString().ToLower()),`"sealed`":$($sealed.ToString().ToLower()),`"t`":1,`"n`":1}"
                $b = [Text.Encoding]::UTF8.GetBytes($body)
                $ctx.Response.ContentType = 'application/json'
                $ctx.Response.ContentLength64 = $b.Length
                $ctx.Response.OutputStream.Write($b, 0, $b.Length)
                $ctx.Response.Close()
            } catch { break }
        }
    }).AddArgument($listener).AddArgument($Initialized).AddArgument($Sealed) | Out-Null
    $ps.BeginInvoke() | Out-Null
    return [pscustomobject]@{ Address = "http://127.0.0.1:$port"; Listener = $listener; PowerShell = $ps }
}
function Stop-StubVault {
    param($Stub)
    if (-not $Stub) { return }
    try { $Stub.Listener.Stop(); $Stub.Listener.Close() } catch { }
    try { $Stub.PowerShell.Dispose() } catch { }
}

# --- runner -------------------------------------------------------------------
function Invoke-Stack {
    param(
        [hashtable]$Scenario = @{},
        [string]$VaultAddress,
        [string]$WorkingDirectory = $RepoRoot,
        [int]$TimeoutSec = 9
    )
    $id        = [Guid]::NewGuid().ToString('N').Substring(0, 8)
    $statePath = Join-Path $FixtureRoot "state-$id.json"
    $logPath   = Join-Path $FixtureRoot "dockerlog-$id.txt"

    ($Scenario | ConvertTo-Json -Depth 8) | Set-Content -LiteralPath $statePath -Encoding Ascii
    Set-Content -LiteralPath $logPath -Value '' -Encoding Ascii

    $env:ORQ_STUB_STATE = $statePath
    $env:ORQ_STUB_LOG   = $logPath

    # exit $LASTEXITCODE matters: with -Command, powershell.exe collapses any non-zero
    # script exit to 1, which would hide the distinct exit 2 (Vault sealed) case.
    $cmd = "& '$Target' -ComposeDir '$ComposeDir' -DockerCommand '$StubDocker' -VaultAddress '$VaultAddress' -TimeoutSec $TimeoutSec; exit `$LASTEXITCODE"

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName               = 'powershell.exe'
    $psi.Arguments              = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command `"$cmd`""
    $psi.WorkingDirectory       = $WorkingDirectory
    $psi.UseShellExecute        = $false
    $psi.CreateNoWindow         = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError  = $true

    $proc    = [System.Diagnostics.Process]::Start($psi)
    $outTask = $proc.StandardOutput.ReadToEndAsync()
    $errTask = $proc.StandardError.ReadToEndAsync()
    if (-not $proc.WaitForExit(240000)) {
        try { $proc.Kill() } catch { }
        return [pscustomobject]@{ Output = '<TIMEOUT>'; ExitCode = -99; Log = @() }
    }
    $raw = [string]$outTask.Result + [string]$errTask.Result

    $env:ORQ_STUB_STATE = $null
    $env:ORQ_STUB_LOG   = $null

    return [pscustomobject]@{
        Output   = ($raw -replace '\s+', ' ')
        ExitCode = $proc.ExitCode
        Log      = @(if (Test-Path $logPath) { Get-Content $logPath } else { @() })
    }
}

# Any command that could change container state.
function Get-MutatingCalls {
    param($Result)
    return @($Result.Log | Where-Object {
        $_ -match '^start\s' -or ($_ -like 'compose *up*') -or ($_ -like 'compose *restart*') -or ($_ -like 'compose *stop*') -or ($_ -like 'compose *down*')
    })
}

# =============================================================================
New-Item -ItemType Directory -Path $FixtureRoot -Force | Out-Null
$vaultOk = $null; $vaultSealed = $null; $vaultUninit = $null

try {
    Section "1. PS 5.1 parsing and ASCII safety"
    Check "running under Windows PowerShell 5.1 Desktop" `
        ($PSVersionTable.PSEdition -eq 'Desktop' -and $PSVersionTable.PSVersion.Major -eq 5) "edition=$($PSVersionTable.PSEdition)"
    foreach ($f in @($Target, $StubDocker, $PSCommandPath)) {
        $name = Split-Path $f -Leaf
        $tokens = $null; $errors = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile($f, [ref]$tokens, [ref]$errors)
        Check "$name parses under PS 5.1" ($errors.Count -eq 0) "parse_errors=$($errors.Count)"
        $inStr = 0
        foreach ($t in $tokens) { if ($t.Kind -match 'String' -and $t.Text) { $inStr += @($t.Text.ToCharArray() | Where-Object { [int]$_ -gt 127 }).Count } }
        Check "$name has no non-ASCII inside string literals" ($inStr -eq 0) "found=$inStr"
    }

    $src = Get-Content $Target -Raw

    Section "2. Compose config parity (the proven root cause)"
    Check "never passes an explicit -f compose file" `
        ($src -notmatch "'-f'" -and $src -notmatch '"-f"') "explicit -f found - override discovery would be suppressed"
    Check "runs compose from the compose directory" ($src -match 'Push-Location -LiteralPath \$ComposeDir') "no directory push found"
    Check "uses the vault-persistent profile"       ($src -match "'--profile', \`$VaultProfile") "profile not applied centrally"
    Check "creates containers only with --no-recreate" ($src -match "'up', '-d', '--no-recreate'") "no-recreate guard missing"
    Check "never issues a bare compose up"          ($src -notmatch "'up', '-d'\s*\)" ) "bare up found"

    Section "3. Trust boundary (static + AST)"
    Check "never reads unseal material from env"   ($src -notmatch 'ORQENTRA_VAULT_UNSEAL_KEY') "env read found"
    Check "never reads a root token from env"      ($src -notmatch 'ORQENTRA_VAULT_ROOT_TOKEN') "env read found"
    Check "never references the DPAPI init file"   ($src -notmatch 'orqentra-vault-init') "reference found"
    Check "never calls Import-Clixml"              ($src -notmatch 'Import-Clixml') "reference found"
    Check "never references AES material"          ($src -notmatch '(?i)legacy-aes-recovery|EncryptionKey') "reference found"
    Check "never mints/injects an app token"       ($src -notmatch 'ORQENTRA_VAULT_APP_TOKEN\s*=') "assignment found"
    Check "never reads .env"                       ($src -notmatch 'Get-Content.*\.env') "env read found"
    Check "only a read-only seal-status call"      ($src -match 'sys/seal-status' -and $src -notmatch 'sys/unseal') "unseal call found"

    $tk = $null; $er = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($Target, [ref]$tk, [ref]$er)
    $invoked = @($ast.FindAll({ $args[0] -is [System.Management.Automation.Language.CommandAst] }, $true) | ForEach-Object { $_.GetCommandName() } | Where-Object { $_ })
    Check "never INVOKES dotnet / the API launcher" (@($invoked | Where-Object { $_ -match '(?i)^dotnet$|run-api-local' }).Count -eq 0) ($invoked -join ', ')
    Check "never INVOKES a frontend dev server"     (@($invoked | Where-Object { $_ -match '(?i)^(npm|pnpm|yarn|npx|vite|node)$' }).Count -eq 0) ($invoked -join ', ')
    Check "never INVOKES bootstrap-local"           (@($invoked | Where-Object { $_ -match 'bootstrap-local' }).Count -eq 0) ($invoked -join ', ')

    $vaultOk = Start-StubVault -Initialized $true -Sealed $false

    Section "4. Healthy stack -> ZERO mutation (defect 3 regression)"
    $r = Invoke-Stack -VaultAddress $vaultOk.Address
    Check "healthy stack exits 0" ($r.ExitCode -eq 0) "exit=$($r.ExitCode) out=$($r.Output)"
    $mut = Get-MutatingCalls $r
    Check "ZERO mutating docker/compose calls issued" ($mut.Count -eq 0) ("issued: " + ($mut -join ' | '))
    Check "reports that nothing was modified" ($r.Output -match 'no container was started, created or modified') $r.Output
    Check "left every service untouched" ($r.Output -match 'running and healthy - left untouched') $r.Output
    Check "reports READY" ($r.Output -match 'READY') $r.Output

    Section "5. Service name != container name (defect 1 regression)"
    Check "resolved postgres via its container name"   ($r.Output -match 'postgres \(orqentra-postgres\)') $r.Output
    Check "resolved redis via its container name"      ($r.Output -match 'redis \(orqentra-redis\)') $r.Output
    Check "resolved kafka via its container name"      ($r.Output -match 'kafka \(orqentra-kafka\)') $r.Output
    Check "resolved clickhouse via its container name" ($r.Output -match 'clickhouse \(orqentra-clickhouse\)') $r.Output
    $inspects = @($r.Log | Where-Object { $_ -like 'inspect *' })
    Check "never inspected a bare compose service name" `
        (@($inspects | Where-Object { $_ -match '^inspect (postgres|redis|kafka|clickhouse)\s' }).Count -eq 0) ($inspects -join ' | ')

    Section "6. Containers WITHOUT .State.Health (defect 2 regression)"
    Check "one-shot with no Health key is accepted" ($r.Output -match 'kafka-init \(orqentra-kafka-init\) already completed successfully') $r.Output
    Check "second one-shot accepted too"            ($r.Output -match 'clickhouse-init \(orqentra-clickhouse-init\) already completed successfully') $r.Output
    Check "completed one-shot is NOT restarted"     (@($r.Log | Where-Object { $_ -match '^start orqentra-(kafka|clickhouse)-init$' }).Count -eq 0) "one-shot restarted"

    Section "7. Pipeline and exclusions"
    foreach ($s in $PipelineStages) { Check "requires pipeline stage $s" ($r.Output -match [regex]::Escape($s)) $r.Output }
    Check "states the correct pipeline order" ($r.Output -match 'ingest -> validate -> resolve -> classify -> enrich -> store') $r.Output
    Check "disposable dev Vault NEVER managed" (@($r.Log | Where-Object { $_ -match 'orqentra-vault(?!-persistent)' -and ($_ -match '^start ' -or $_ -like '*up*') }).Count -eq 0) ($r.Log -join ' | ')
    Check "durable Vault verified"             ($r.Output -match 'durable Vault is initialized and unsealed') $r.Output

    Section "8. RUNNING + STARTING -> bounded wait"
    $r2 = Invoke-Stack -VaultAddress $vaultOk.Address -Scenario @{ services = @{ 'orqentra-enrich' = @{ status='running'; health='starting'; afterStart=@{} } } }
    Check "starting service triggers a bounded wait" ($r2.Output -match 'health is starting - waiting up to') $r2.Output
    Check "starting service issues NO mutating call" ((Get-MutatingCalls $r2).Count -eq 0) ((Get-MutatingCalls $r2) -join ' | ')
    Check "never-healthy starting service fails"     ($r2.ExitCode -eq 1) "exit=$($r2.ExitCode)"

    Section "9. RUNNING + UNHEALTHY -> report, never restart"
    $r3 = Invoke-Stack -VaultAddress $vaultOk.Address -Scenario @{ services = @{ 'orqentra-store' = @{ status='running'; health='unhealthy' } } }
    Check "unhealthy service fails the run" ($r3.ExitCode -eq 1) "exit=$($r3.ExitCode)"
    Check "says UNHEALTHY and refuses to restart" ($r3.Output -match 'UNHEALTHY - not restarting it automatically') $r3.Output
    Check "unhealthy service receives ZERO mutating calls" ((Get-MutatingCalls $r3).Count -eq 0) ((Get-MutatingCalls $r3) -join ' | ')

    Section "10. CREATED -> exactly one docker start"
    $r4 = Invoke-Stack -VaultAddress $vaultOk.Address -Scenario @{ services = @{ 'orqentra-validate' = @{ status='created'; health='none'; afterStart=@{ status='running'; health='healthy' } } } }
    Check "created service is started, run succeeds" ($r4.ExitCode -eq 0) "exit=$($r4.ExitCode) out=$($r4.Output)"
    Check "announced starting the existing container" ($r4.Output -match "exists in 'created' state - starting the existing container") $r4.Output
    $starts = @($r4.Log | Where-Object { $_ -eq 'start orqentra-validate' })
    Check "issued EXACTLY one docker start" ($starts.Count -eq 1) "count=$($starts.Count)"
    Check "did NOT use compose up for it" (@($r4.Log | Where-Object { $_ -like '*up*orqentra-validate*' }).Count -eq 0) ($r4.Log -join ' | ')
    Check "no OTHER service was mutated" ((Get-MutatingCalls $r4).Count -eq 1) ((Get-MutatingCalls $r4) -join ' | ')

    Section "11. EXITED -> docker start, never compose up"
    $r5 = Invoke-Stack -VaultAddress $vaultOk.Address -Scenario @{ services = @{ 'orqentra-resolve' = @{ status='exited'; exitCode=137; afterStart=@{ status='running'; health='healthy' } } } }
    Check "stopped service is started, run succeeds" ($r5.ExitCode -eq 0) "exit=$($r5.ExitCode) out=$($r5.Output)"
    Check "announced starting the stopped container" ($r5.Output -match 'is stopped - starting the existing container') $r5.Output
    Check "used docker start" (@($r5.Log | Where-Object { $_ -eq 'start orqentra-resolve' }).Count -eq 1) ($r5.Log -join ' | ')
    Check "did NOT use compose up" (@($r5.Log | Where-Object { $_ -like '*up*orqentra-resolve*' }).Count -eq 0) ($r5.Log -join ' | ')

    Section "12. ABSENT -> compose up -d --no-recreate"
    $r6 = Invoke-Stack -VaultAddress $vaultOk.Address -Scenario @{ services = @{ 'orqentra-classify' = @{ exists=$false; inCompose=$false; afterUp=@{ status='running'; health='healthy' } } } }
    Check "absent service is created" ($r6.Output -match 'is absent - creating it') $r6.Output
    $ups = @($r6.Log | Where-Object { $_ -like 'compose *up -d --no-recreate orqentra-classify' })
    Check "used compose up -d --no-recreate" ($ups.Count -ge 1) ($r6.Log -join ' | ')
    Check "did NOT use a bare compose up" (@($r6.Log | Where-Object { $_ -like 'compose *up -d orqentra-classify' }).Count -eq 0) ($r6.Log -join ' | ')

    Section "13. One-shot failure semantics"
    $r7 = Invoke-Stack -VaultAddress $vaultOk.Address -Scenario @{ services = @{ 'clickhouse-init' = @{ status='exited'; exitCode=1 } } }
    Check "one-shot exited(non-zero) fails the run" ($r7.ExitCode -eq 1) "exit=$($r7.ExitCode)"
    Check "names the failing one-shot" ($r7.Output -match 'clickhouse-init') $r7.Output
    Check "did not restart the failed one-shot" (@($r7.Log | Where-Object { $_ -eq 'start orqentra-clickhouse-init' }).Count -eq 0) ($r7.Log -join ' | ')

    Section "14. Durable Vault gate"
    $vaultSealed = Start-StubVault -Initialized $true -Sealed $true
    $r8 = Invoke-Stack -VaultAddress $vaultSealed.Address
    Check "sealed Vault exits 2" ($r8.ExitCode -eq 2) "exit=$($r8.ExitCode)"
    Check "says SEALED and ACTION REQUIRED" ($r8.Output -match 'SEALED' -and $r8.Output -match 'ACTION REQUIRED') $r8.Output
    Check "names bootstrap-local -Action unseal" ($r8.Output -match 'bootstrap-local\.ps1 -Action unseal') $r8.Output
    Check "sealed run mutates nothing" ((Get-MutatingCalls $r8).Count -eq 0) ((Get-MutatingCalls $r8) -join ' | ')

    $vaultUninit = Start-StubVault -Initialized $false -Sealed $true
    $r9 = Invoke-Stack -VaultAddress $vaultUninit.Address
    Check "uninitialized Vault exits 1" ($r9.ExitCode -eq 1) "exit=$($r9.ExitCode)"
    Check "points at -Action init" ($r9.Output -match '-Action init') $r9.Output

    $r10 = Invoke-Stack -VaultAddress 'http://127.0.0.1:26999'
    Check "unreachable Vault exits 1" ($r10.ExitCode -eq 1) "exit=$($r10.ExitCode)"

    Section "15. Arbitrary working directory"
    $r11 = Invoke-Stack -VaultAddress $vaultOk.Address -WorkingDirectory 'C:\'
    Check "works when run from C:\" ($r11.ExitCode -eq 0) "exit=$($r11.ExitCode) out=$($r11.Output)"
    Check "resolved the compose directory" ($r11.Output -match 'infra\\docker') $r11.Output

    Section "16. Docker unavailable"
    $r12 = Invoke-Stack -VaultAddress $vaultOk.Address -Scenario @{ dockerDown = $true }
    Check "docker down exits 1" ($r12.ExitCode -eq 1) "exit=$($r12.ExitCode)"
    Check "tells operator to start Docker Desktop" ($r12.Output -match 'Docker Desktop') $r12.Output

    # -------------------------------------------------------------------------
    Section "17. READ-ONLY real Docker contract tests"
    # -------------------------------------------------------------------------
    $dockerUp = $false
    try { docker version --format '{{.Server.Version}}' 2>$null | Out-Null; $dockerUp = ($LASTEXITCODE -eq 0) } catch { }

    if (-not $dockerUp) {
        Write-Host "  [SKIP] Docker not available - contract tests skipped" -ForegroundColor Yellow
    }
    else {
        Push-Location -LiteralPath $ComposeDir
        $psRaw   = docker compose --profile vault-persistent ps --format json --all 2>$null | Out-String
        $ovrHash = docker compose --profile vault-persistent config --hash='*' 2>$null | Out-String
        Pop-Location
        $baseHash = docker compose -f (Join-Path $ComposeDir 'docker-compose.yml') --profile vault-persistent config --hash='*' 2>$null | Out-String

        $rows = @()
        foreach ($line in ($psRaw -split "`n")) {
            $t = $line.Trim()
            if ($t -and $t[0] -eq '{') { try { $rows += ($t | ConvertFrom-Json) } catch { } }
        }
        Check "compose ps --format json returns NDJSON rows" ($rows.Count -gt 0) "rows=$($rows.Count)"
        if ($rows.Count -gt 0) {
            $names = $rows[0].PSObject.Properties.Name
            Check "compose ps rows expose Service" ($names -contains 'Service') ($names -join ',')
            Check "compose ps rows expose Name"    ($names -contains 'Name') ($names -join ',')
            Check "compose ps rows expose State"   ($names -contains 'State') ($names -join ',')

            $mismatched = @($rows | Where-Object { $_.Service -ne $_.Name })
            Check "real stack HAS service/container name mismatches" ($mismatched.Count -gt 0) "found=$($mismatched.Count)"
            $pg = $rows | Where-Object { $_.Service -eq 'postgres' } | Select-Object -First 1
            if ($pg) { Check "postgres service maps to container orqentra-postgres" ($pg.Name -eq 'orqentra-postgres') "Name=$($pg.Name)" }
        }

        # inspect JSON schema, and Health genuinely absent on a one-shot
        $oneShot = $rows | Where-Object { $_.Service -eq 'kafka-init' } | Select-Object -First 1
        if ($oneShot) {
            $insp = docker inspect $oneShot.Name --format '{{json .}}' 2>$null | Out-String
            $obj  = $null; try { $obj = $insp | ConvertFrom-Json } catch { }
            Check "inspect --format '{{json .}}' parses" ($null -ne $obj) "parse failed"
            if ($obj) {
                Check "inspect exposes State.Status"   ($obj.State.PSObject.Properties.Name -contains 'Status') 'missing'
                Check "inspect exposes State.ExitCode" ($obj.State.PSObject.Properties.Name -contains 'ExitCode') 'missing'
                Check "one-shot has NO State.Health key (defect 2 is real)" `
                    (-not ($obj.State.PSObject.Properties.Name -contains 'Health')) 'Health unexpectedly present'
            }
            # The robust path is what we assert: absent Health must resolve safely to 'none'.
            $healthResolved = 'none'
            if (($obj.State.PSObject.Properties.Name -contains 'Health') -and $obj.State.Health) { $healthResolved = $obj.State.Health.Status }
            Check "JSON path resolves absent Health to 'none' without error" ($healthResolved -eq 'none') "resolved=$healthResolved"

            # The Go-template conditional is NOT asserted to fail: it was observed failing
            # with 'map has no entry for key "Health"' (exit 1) on a one-shot earlier today,
            # yet succeeds against a freshly recreated container. That non-determinism is
            # precisely why the script must not depend on it - reported, not asserted.
            docker inspect $oneShot.Name --format '{{if .State.Health}}x{{else}}y{{end}}' 2>$null | Out-Null
            Write-Host "         (info) fragile Go-template conditional exit code here: $LASTEXITCODE" -ForegroundColor DarkGray
        }

        # Compose config parity: base-only vs override discovery must differ, proving the
        # script's directory-based discovery is the operator-equivalent one.
        function ParseHashes { param([string]$Text)
            $h = @{}
            foreach ($l in ($Text -split "`n")) { if ($l.Trim() -match '^(\S+)\s+([0-9a-f]{64})$') { $h[$Matches[1]] = $Matches[2] } }
            return $h
        }
        $bh = ParseHashes $baseHash
        $oh = ParseHashes $ovrHash
        Check "both hash views resolved" ($bh.Count -gt 0 -and $oh.Count -gt 0) "base=$($bh.Count) override=$($oh.Count)"
        $drifted = @($bh.Keys | Where-Object { $oh.ContainsKey($_) -and $bh[$_] -ne $oh[$_] })
        Check "base-only (-f) config DIFFERS from override discovery" ($drifted.Count -gt 0) "drifted=$($drifted -join ',')"
        Check "postgres is among the drifted services" ($drifted -contains 'postgres') "drifted=$($drifted -join ',')"

        # Parity of the script's own view: it must match the OVERRIDE view, not base-only.
        Check "script uses no -f, so its view equals operator discovery" `
            ($src -notmatch "'-f'" -and $src -match 'Push-Location -LiteralPath \$ComposeDir') "script would not match operator view"
    }
}
finally {
    Stop-StubVault $vaultOk
    Stop-StubVault $vaultSealed
    Stop-StubVault $vaultUninit
    $env:ORQ_STUB_STATE = $null
    $env:ORQ_STUB_LOG   = $null
    Remove-Item -LiteralPath $FixtureRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "START-LOCAL-STACK TESTS: pass=$script:Pass fail=$script:Fail" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
