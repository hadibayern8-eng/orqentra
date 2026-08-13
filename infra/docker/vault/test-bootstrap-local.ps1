<#
.SYNOPSIS
    Focused tests for the operator Vault workflow (bootstrap-local.ps1) and its library.

.DESCRIPTION
    Proves the security properties of the operator workflow WITHOUT touching the real
    durable Vault: no init, no unseal, no policy write, no credential access. Every
    Vault interaction is served by a local stub HttpListener, and every secret used is
    a synthetic sentinel.

    Covered:
      * Windows PowerShell 5.1 parses bootstrap-local.ps1, bootstrap-dev.ps1 and the library
      * string literals stay ASCII-safe (the no-BOM / CP1252 parse trap)
      * DPAPI init file: missing, malformed, wrong property, wrong type -> fail closed
      * precedence: explicit input -> DPAPI file -> prompt
      * a persistent plain environment variable is NOT an accepted source
      * uninitialized -> refuse and direct to init
      * already unsealed -> idempotent, and no privileged material is touched
      * sealed -> unseal, then confirm sealed=false
      * the unseal key travels in the HTTP body, never in any process command line
      * the root token travels in an HTTP header, never in any process command line
      * neither value is ever printed
      * the API launcher never reads operator material

.NOTES
    Run:  powershell -NoProfile -ExecutionPolicy Bypass -File .\infra\docker\vault\test-bootstrap-local.ps1
#>

$ErrorActionPreference = 'Continue'

$VaultDir       = $PSScriptRoot
$RepoRoot       = (Resolve-Path (Join-Path $VaultDir '..\..\..')).Path
$BootstrapLocal = Join-Path $VaultDir 'bootstrap-local.ps1'
$BootstrapDev   = Join-Path $VaultDir 'bootstrap-dev.ps1'
$VaultLib       = Join-Path $VaultDir 'vault-local-lib.ps1'
$ApiLauncher    = Join-Path $RepoRoot 'scripts\run-api-local.ps1'
$FixtureRoot    = Join-Path ([System.IO.Path]::GetTempPath()) ("orqentra-bootstrap-tests-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))

# Synthetic sentinels only. These never touch the real Vault.
$SentinelUnsealKey = 'SENTINEL-UNSEAL-KEY-4a91c7d2e5b8'
$SentinelRootToken = 'SENTINEL-ROOT-TOKEN-6f20b3ca9d17'
$SentinelIssued    = 'SENTINEL-ISSUED-TOKEN-8e44d1fb'

$script:Pass = 0
$script:Fail = 0

function Check {
    param([string]$Name, [bool]$Condition, [string]$Detail)
    if ($Condition) {
        Write-Host "  [PASS] $Name" -ForegroundColor Green
        $script:Pass++
    }
    else {
        Write-Host "  [FAIL] $Name" -ForegroundColor Red
        if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }
        $script:Fail++
    }
}

function Section { param([string]$Title) Write-Host "=== $Title ===" -ForegroundColor Cyan }

# -----------------------------------------------------------------------------
# Stub Vault
# -----------------------------------------------------------------------------
# Serves only the endpoints the operator workflow uses, and records every request
# (method, path, token header, body) so transport can be asserted afterwards.
function Start-StubVault {
    param(
        [Parameter(Mandatory)][bool]$Initialized,
        [Parameter(Mandatory)][bool]$Sealed,
        [int]$UnsealDelayMs = 0
    )
    $listener = New-Object System.Net.HttpListener
    $port     = Get-Random -Minimum 25000 -Maximum 25999
    $listener.Prefixes.Add("http://127.0.0.1:$port/")
    $listener.Start()

    $recordPath = Join-Path $FixtureRoot ("requests-$port.log")

    $ps = [powershell]::Create()
    $ps.AddScript({
        param($listener, $initialized, $sealed, $recordPath, $delayMs, $issuedToken)
        while ($listener.IsListening) {
            try {
                $ctx    = $listener.GetContext()
                $path   = $ctx.Request.Url.AbsolutePath
                $method = $ctx.Request.HttpMethod
                $token  = $ctx.Request.Headers['X-Vault-Token']

                $body = ''
                if ($ctx.Request.HasEntityBody) {
                    $reader = New-Object System.IO.StreamReader($ctx.Request.InputStream, [Text.Encoding]::UTF8)
                    $body   = $reader.ReadToEnd()
                    $reader.Close()
                }

                [IO.File]::AppendAllText($recordPath, "$method|$path|$token|$body`n")

                $status = 200
                if ($path -like '*/sys/unseal*') {
                    if ($delayMs -gt 0) { Start-Sleep -Milliseconds $delayMs }
                    $sealed = $false
                    $resp = "{`"initialized`":true,`"sealed`":false,`"t`":1,`"n`":1}"
                }
                elseif ($path -like '*/sys/seal-status*') {
                    $resp = "{`"initialized`":$($initialized.ToString().ToLower()),`"sealed`":$($sealed.ToString().ToLower()),`"t`":1,`"n`":1}"
                }
                elseif ($path -like '*/sys/mounts/*') {
                    $status = 204; $resp = ''
                }
                elseif ($path -like '*/sys/mounts*') {
                    $resp = "{`"data`":{}}"
                }
                elseif ($path -like '*/sys/policies/acl/*') {
                    $status = 204; $resp = ''
                }
                elseif ($path -like '*/auth/token/create*') {
                    $resp = "{`"auth`":{`"client_token`":`"$issuedToken`"}}"
                }
                else {
                    $status = 404; $resp = "{`"errors`":[`"unsupported`"]}"
                }

                $bytes = [Text.Encoding]::UTF8.GetBytes($resp)
                $ctx.Response.StatusCode = $status
                $ctx.Response.ContentType = 'application/json'
                $ctx.Response.ContentLength64 = $bytes.Length
                if ($bytes.Length -gt 0) { $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length) }
                $ctx.Response.Close()
            }
            catch { break }
        }
    }).AddArgument($listener).AddArgument($Initialized).AddArgument($Sealed).
       AddArgument($recordPath).AddArgument($UnsealDelayMs).AddArgument($SentinelIssued) | Out-Null

    $handle = $ps.BeginInvoke()

    return [pscustomobject]@{
        Listener   = $listener
        PowerShell = $ps
        Handle     = $handle
        Address    = "http://127.0.0.1:$port"
        RecordPath = $recordPath
    }
}

function Stop-StubVault {
    param($Stub)
    if (-not $Stub) { return }
    try { $Stub.Listener.Stop();  } catch { }
    try { $Stub.Listener.Close(); } catch { }
    try { $Stub.PowerShell.Dispose() } catch { }
}

function Get-StubRequests {
    param($Stub)
    if (-not (Test-Path $Stub.RecordPath)) { return @() }
    return (Get-Content $Stub.RecordPath | Where-Object { $_ })
}

# -----------------------------------------------------------------------------
# Runner
# -----------------------------------------------------------------------------
# Runs bootstrap-local.ps1 in a child PowerShell with stdin bound to an EMPTY file,
# so an interactive secure prompt reaches end-of-input immediately instead of hanging.
# ExplicitKeyEnv / ExplicitTokenEnv pass a sentinel through the CHILD ENVIRONMENT
# (never argv), so the argv assertions stay meaningful.
function Invoke-Bootstrap {
    param(
        [Parameter(Mandatory)][string]$Arguments,
        [string]$ExplicitKeyEnv,
        [string]$ExplicitTokenEnv,
        [switch]$NoWait,
        [int]$TimeoutSec = 60
    )
    $id      = [Guid]::NewGuid().ToString('N').Substring(0, 8)
    $outFile = Join-Path $FixtureRoot "out-$id.txt"
    $errFile = Join-Path $FixtureRoot "err-$id.txt"
    $inFile  = Join-Path $FixtureRoot "in-$id.txt"
    Set-Content -LiteralPath $inFile -Value '' -Encoding Ascii

    $prefix = ''
    if ($ExplicitKeyEnv) {
        $env:ORQENTRA_TEST_EXPLICIT_KEY = $ExplicitKeyEnv
        $prefix += '$k = ConvertTo-SecureString $env:ORQENTRA_TEST_EXPLICIT_KEY -AsPlainText -Force; '
        $Arguments += ' -UnsealKey $k'
    }
    if ($ExplicitTokenEnv) {
        $env:ORQENTRA_TEST_EXPLICIT_TOKEN = $ExplicitTokenEnv
        $prefix += '$t = ConvertTo-SecureString $env:ORQENTRA_TEST_EXPLICIT_TOKEN -AsPlainText -Force; '
        $Arguments += ' -RootToken $t'
    }

    $command = "$prefix& '$BootstrapLocal' $Arguments"

    # -NonInteractive matters: Read-Host -AsSecureString reads the console directly, so
    # redirecting stdin does NOT stop it blocking. In non-interactive mode it fails fast
    # instead, which is also the correct model for "no operator is at the keyboard".
    $proc = Start-Process -FilePath 'powershell.exe' `
        -ArgumentList '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-Command', $command `
        -RedirectStandardOutput $outFile -RedirectStandardError $errFile -RedirectStandardInput $inFile `
        -NoNewWindow -PassThru

    if ($NoWait) {
        return [pscustomobject]@{ Process = $proc; OutFile = $outFile; ErrFile = $errFile }
    }

    if (-not $proc.WaitForExit($TimeoutSec * 1000)) {
        try { $proc.Kill() } catch { }
        return [pscustomobject]@{ Output = '<TIMEOUT>'; ExitCode = -1 }
    }

    $env:ORQENTRA_TEST_EXPLICIT_KEY   = $null
    $env:ORQENTRA_TEST_EXPLICIT_TOKEN = $null

    $raw = ''
    if (Test-Path $outFile) { $raw += (Get-Content $outFile -Raw) }
    if (Test-Path $errFile) { $raw += (Get-Content $errFile -Raw) }
    if ($null -eq $raw) { $raw = '' }

    # PowerShell wraps long error text at the console width, which can split a phrase -
    # or a secret - across lines. Collapsing whitespace makes assertions wrap-independent
    # and makes the "must NOT appear" checks stricter by rejoining wrapped values.
    return [pscustomobject]@{
        Output   = ($raw -replace '\s+', ' ')
        Raw      = $raw
        ExitCode = $proc.ExitCode
    }
}

# Samples every process command line on the machine, looking for a sentinel.
function Test-ArgvContains {
    param([Parameter(Mandatory)][string]$Sentinel)
    $hits = @()
    try {
        $hits = Get-CimInstance Win32_Process -ErrorAction Stop |
                Where-Object { $_.CommandLine -and $_.CommandLine.Contains($Sentinel) } |
                ForEach-Object { "PID $($_.ProcessId): $($_.Name)" }
    }
    catch { }
    return @($hits)
}

function New-InitFixture {
    param(
        [Parameter(Mandatory)][string]$Name,
        [switch]$OmitUnsealKey,
        [switch]$PlainStringProperty,
        [switch]$Malformed
    )
    $path = Join-Path $FixtureRoot $Name
    if ($Malformed) {
        Set-Content -LiteralPath $path -Value 'this is not clixml at all {{{' -Encoding Ascii
        return $path
    }

    $obj = [pscustomobject]@{ Created = (Get-Date).ToString('o') }
    if ($PlainStringProperty) {
        $obj | Add-Member -NotePropertyName UnsealKey -NotePropertyValue $SentinelUnsealKey
    }
    elseif (-not $OmitUnsealKey) {
        $obj | Add-Member -NotePropertyName UnsealKey -NotePropertyValue (ConvertTo-SecureString $SentinelUnsealKey -AsPlainText -Force)
    }
    $obj | Add-Member -NotePropertyName RootToken -NotePropertyValue (ConvertTo-SecureString $SentinelRootToken -AsPlainText -Force)
    $obj | Export-Clixml -LiteralPath $path
    return $path
}

# =============================================================================
New-Item -ItemType Directory -Path $FixtureRoot -Force | Out-Null
$sealedStub = $null; $unsealedStub = $null; $uninitStub = $null; $slowStub = $null; $policyStub = $null

try {
    Section "1. Windows PowerShell 5.1 parser + ASCII safety"

    Check "running under Windows PowerShell 5.1 Desktop" `
        ($PSVersionTable.PSEdition -eq 'Desktop' -and $PSVersionTable.PSVersion.Major -eq 5) `
        "edition=$($PSVersionTable.PSEdition) version=$($PSVersionTable.PSVersion)"

    foreach ($script in @($BootstrapLocal, $BootstrapDev, $VaultLib)) {
        $name = Split-Path $script -Leaf
        $tokens = $null; $errors = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile($script, [ref]$tokens, [ref]$errors)
        Check "$name parses under PS 5.1" ($errors.Count -eq 0) "parse_errors=$($errors.Count)"

        $inString = 0
        foreach ($t in $tokens) {
            if ($t.Kind -match 'String' -and $t.Text) {
                $inString += @($t.Text.ToCharArray() | Where-Object { [int]$_ -gt 127 }).Count
            }
        }
        Check "$name has no non-ASCII inside string literals" ($inString -eq 0) "found=$inString"
    }

    Section "2. DPAPI init file validation (fail closed)"

    $sealedStub = Start-StubVault -Initialized $true -Sealed $true

    $missing = Join-Path $FixtureRoot 'does-not-exist.xml'
    $r = Invoke-Bootstrap -Arguments "-Action unseal -VaultAddress '$($sealedStub.Address)' -InitFile '$missing'"
    Check "missing init file reports the exact path and does not crash" `
        ($r.Output -match 'Operator init file not found at' -and $r.Output -match [regex]::Escape('does-not-exist.xml')) $r.Output
    Check "missing init file then fails closed (no key obtained)" `
        ($r.Output -match 'No unseal key provided') $r.Output

    $malformed = New-InitFixture -Name 'malformed.xml' -Malformed
    $r = Invoke-Bootstrap -Arguments "-Action unseal -VaultAddress '$($sealedStub.Address)' -InitFile '$malformed'"
    Check "malformed init file fails closed with a clear reason" `
        ($r.Output -match 'could not be read') $r.Output
    Check "malformed init file does not unseal" ($r.Output -notmatch 'sealed=false confirmed') $r.Output

    $noProp = New-InitFixture -Name 'no-unsealkey.xml' -OmitUnsealKey
    $r = Invoke-Bootstrap -Arguments "-Action unseal -VaultAddress '$($sealedStub.Address)' -InitFile '$noProp'"
    Check "init file without UnsealKey property fails closed" `
        ($r.Output -match "does not contain a 'UnsealKey' property") $r.Output

    $plainProp = New-InitFixture -Name 'plain-string.xml' -PlainStringProperty
    $r = Invoke-Bootstrap -Arguments "-Action unseal -VaultAddress '$($sealedStub.Address)' -InitFile '$plainProp'"
    Check "non-SecureString property is refused" `
        ($r.Output -match 'is not a SecureString') $r.Output
    Check "non-SecureString property never echoes the value" `
        ($r.Output -notmatch [regex]::Escape($SentinelUnsealKey)) "sentinel leaked"

    Section "3. Precedence: explicit -> DPAPI file -> prompt"

    $goodInit = New-InitFixture -Name 'good.xml'

    $unsealStub2 = Start-StubVault -Initialized $true -Sealed $true
    try {
        $r = Invoke-Bootstrap -Arguments "-Action unseal -VaultAddress '$($unsealStub2.Address)' -InitFile '$goodInit'"
        Check "valid init file is used and reported without the value" `
            ($r.Output -match "Loaded 'UnsealKey' from the DPAPI-protected operator init file") $r.Output
        Check "unseal succeeds and sealed=false is verified" `
            ($r.Output -match 'sealed=false confirmed') $r.Output
    }
    finally { Stop-StubVault $unsealStub2 }

    $explicitStub = Start-StubVault -Initialized $true -Sealed $true
    try {
        $r = Invoke-Bootstrap -Arguments "-Action unseal -VaultAddress '$($explicitStub.Address)' -InitFile '$goodInit'" -ExplicitKeyEnv $SentinelUnsealKey
        Check "explicit operator input takes precedence over the init file" `
            ($r.Output -match 'Using explicitly supplied UnsealKey') $r.Output
        Check "explicit input means the init file is NOT read" `
            ($r.Output -notmatch "Loaded 'UnsealKey' from") $r.Output
    }
    finally { Stop-StubVault $explicitStub }

    $src = Get-Content $BootstrapLocal -Raw
    Check "plain env var is NOT an accepted unseal-key source" `
        ($src -notmatch 'ORQENTRA_VAULT_UNSEAL_KEY') "script still references a plaintext unseal env var"
    Check "plain env var is NOT an accepted root-token source" `
        ($src -notmatch 'ORQENTRA_VAULT_ROOT_TOKEN') "script still references a plaintext root-token env var"
    Check "-InitFile defaults to the conventional profile location" `
        ($src -match [regex]::Escape('$env:USERPROFILE\.orqentra-vault-init.xml')) "default not found"

    Section "4. Seal-state semantics"

    $uninitStub = Start-StubVault -Initialized $false -Sealed $true
    $r = Invoke-Bootstrap -Arguments "-Action unseal -VaultAddress '$($uninitStub.Address)' -InitFile '$goodInit'"
    Check "uninitialized Vault is refused" ($r.Output -match 'NOT initialized') $r.Output
    Check "uninitialized Vault directs the operator to -Action init" ($r.Output -match '-Action init') $r.Output
    Check "uninitialized Vault does NOT touch privileged material" ($r.Output -notmatch "Loaded 'UnsealKey' from") $r.Output
    Check "uninitialized Vault sends no unseal request" `
        (@(Get-StubRequests $uninitStub | Where-Object { $_ -like '*sys/unseal*' }).Count -eq 0) "unseal was attempted"

    $unsealedStub = Start-StubVault -Initialized $true -Sealed $false
    $r = Invoke-Bootstrap -Arguments "-Action unseal -VaultAddress '$($unsealedStub.Address)' -InitFile '$goodInit'"
    Check "already-unsealed Vault succeeds idempotently" ($r.Output -match 'already unsealed') $r.Output
    Check "already-unsealed Vault does NOT load the DPAPI init file" `
        ($r.Output -notmatch "Loaded 'UnsealKey' from" -and $r.Output -match 'no operator material was accessed') $r.Output
    Check "already-unsealed Vault sends no unseal request" `
        (@(Get-StubRequests $unsealedStub | Where-Object { $_ -like '*sys/unseal*' }).Count -eq 0) "unseal was attempted"

    Section "5. Unseal transport: HTTP body, never argv"

    $slowStub = Start-StubVault -Initialized $true -Sealed $true -UnsealDelayMs 2500
    $bg = Invoke-Bootstrap -Arguments "-Action unseal -VaultAddress '$($slowStub.Address)' -InitFile '$goodInit'" -NoWait

    # Sample argv repeatedly while the unseal request is deliberately held open.
    $argvHits = @()
    for ($i = 0; $i -lt 6; $i++) {
        Start-Sleep -Milliseconds 400
        $argvHits += Test-ArgvContains -Sentinel $SentinelUnsealKey
    }
    $bg.Process.WaitForExit(30000) | Out-Null
    $bgOut = ''
    if (Test-Path $bg.OutFile) { $bgOut = (Get-Content $bg.OutFile -Raw) }

    Check "unseal key NEVER appears in any process command line" ($argvHits.Count -eq 0) ($argvHits -join '; ')

    $unsealReqs = @(Get-StubRequests $slowStub | Where-Object { $_ -like '*sys/unseal*' })
    Check "unseal used PUT /v1/sys/unseal" (@($unsealReqs | Where-Object { $_ -like 'PUT|*' }).Count -ge 1) ($unsealReqs -join '; ')
    Check "unseal key travelled in the HTTP request body" `
        (@($unsealReqs | Where-Object { $_ -like "*$SentinelUnsealKey*" }).Count -ge 1) "sentinel not found in recorded body"
    Check "unseal request carried no X-Vault-Token header" `
        (@($unsealReqs | Where-Object { ($_ -split '\|')[2] }).Count -eq 0) "unexpected token header on unseal"
    Check "unseal key was not printed to output" `
        ($bgOut -notmatch [regex]::Escape($SentinelUnsealKey)) "sentinel leaked to stdout"

    Section "6. Root-token transport: HTTP header, never argv"

    $policyStub = Start-StubVault -Initialized $true -Sealed $false
    $bg = Invoke-Bootstrap -Arguments "-Action policies -VaultAddress '$($policyStub.Address)' -InitFile '$goodInit'" -NoWait

    $tokenArgvHits = @()
    for ($i = 0; $i -lt 5; $i++) {
        Start-Sleep -Milliseconds 300
        $tokenArgvHits += Test-ArgvContains -Sentinel $SentinelRootToken
    }
    $bg.Process.WaitForExit(30000) | Out-Null
    $polOut = ''
    if (Test-Path $bg.OutFile) { $polOut = (Get-Content $bg.OutFile -Raw) }
    if (Test-Path $bg.ErrFile) { $polOut += (Get-Content $bg.ErrFile -Raw) }

    Check "root token NEVER appears in any process command line" ($tokenArgvHits.Count -eq 0) ($tokenArgvHits -join '; ')

    $reqs = @(Get-StubRequests $policyStub)
    $withToken = @($reqs | Where-Object { ($_ -split '\|')[2] -eq $SentinelRootToken })
    Check "root token travelled in the X-Vault-Token header" ($withToken.Count -ge 1) "no request carried the token header"
    Check "root token was loaded from DPAPI material, not prompted" `
        ($polOut -match "Loaded 'RootToken' from the DPAPI-protected operator init file") $polOut
    Check "policies were written over the API" `
        (@($reqs | Where-Object { $_ -like '*sys/policies/acl/*' }).Count -ge 2) "expected two policy writes"
    Check "root token never appears in output" ($polOut -notmatch [regex]::Escape($SentinelRootToken)) "root sentinel leaked"
    Check "issued least-privilege token never appears in output" ($polOut -notmatch [regex]::Escape($SentinelIssued)) "issued token leaked"

    Section "7. Static guarantees"

    $libSrc = Get-Content $VaultLib -Raw

    foreach ($legacy in @('Invoke-VaultLocalUnseal ', 'Enable-VaultLocalKvV2 ', 'Write-VaultLocalPolicies ', 'Get-VaultLocalState ')) {
        Check "bootstrap-local does not call the argv-based helper '$($legacy.Trim())'" `
            ($src -notmatch [regex]::Escape($legacy)) "still calls $legacy"
    }
    # Checked against the AST, not the raw text: the file's documentation legitimately
    # mentions "docker exec" while explaining why that transport is not used.
    $bt = $null; $be = $null
    $bAst = [System.Management.Automation.Language.Parser]::ParseFile($BootstrapLocal, [ref]$bt, [ref]$be)
    $nativeCalls = @($bAst.FindAll({ $args[0] -is [System.Management.Automation.Language.CommandAst] }, $true) |
                     ForEach-Object { $_.GetCommandName() } |
                     Where-Object { $_ -and ($_ -match '^(docker|vault)(\.exe)?$') })
    Check "bootstrap-local invokes no docker/vault native command at all" `
        ($nativeCalls.Count -eq 0) ("found: " + ($nativeCalls -join ', '))
    Check "library exposes the API unseal helper" ($libSrc -match 'function Invoke-VaultLocalUnsealApi') "missing"
    Check "library sends the token as an X-Vault-Token header" ($libSrc -match "X-Vault-Token") "missing"

    Section "8. Trust boundary: API launcher stays restricted"

    if (Test-Path $ApiLauncher) {
        $launcher = Get-Content $ApiLauncher -Raw
        Check "launcher never references the operator init file" ($launcher -notmatch 'orqentra-vault-init') "reference found"
        Check "launcher never calls Import-Clixml" ($launcher -notmatch 'Import-Clixml') "reference found"
        # The launcher's prose deliberately says it never receives the root token, so a raw
        # text search would flag its own safety documentation. Assert on what it actually
        # READS instead: the allowlist of .env keys it is permitted to import.
        $lt = $null; $le = $null
        $lAst = [System.Management.Automation.Language.Parser]::ParseFile($ApiLauncher, [ref]$lt, [ref]$le)
        $allowAssign = $lAst.FindAll({
            $args[0] -is [System.Management.Automation.Language.AssignmentStatementAst] -and
            $args[0].Left.Extent.Text -eq '$AllowedEnvKeys'
        }, $true) | Select-Object -First 1
        $allowed = @()
        if ($allowAssign) {
            $allowed = @($allowAssign.Right.FindAll({
                $args[0] -is [System.Management.Automation.Language.StringConstantExpressionAst]
            }, $true) | ForEach-Object { $_.Value })
        }
        Check "launcher allowlist was located for inspection" ($allowed.Count -gt 0) "could not resolve \$AllowedEnvKeys"
        Check "launcher allowlist contains no root token" `
            (@($allowed | Where-Object { $_ -match '(?i)root' }).Count -eq 0) ($allowed -join ', ')
        Check "launcher allowlist contains no unseal material" `
            (@($allowed | Where-Object { $_ -match '(?i)unseal' }).Count -eq 0) ($allowed -join ', ')
        Check "launcher allowlist contains no AES key" `
            (@($allowed | Where-Object { $_ -match '(?i)encryption|aes' }).Count -eq 0) ($allowed -join ', ')
        Check "launcher never assigns a Vault root token variable" `
            ($launcher -notmatch '(?i)\$env:VAULT_TOKEN\s*=' -and $launcher -notmatch '(?i)\$rootToken\s*=') "assignment found"
        Check "launcher never references AES recovery material" ($launcher -notmatch '(?i)legacy-aes-recovery') "reference found"
    }
    else {
        Check "API launcher present for trust-boundary checks" $false "not found at $ApiLauncher"
    }
}
finally {
    Stop-StubVault $sealedStub
    Stop-StubVault $unsealedStub
    Stop-StubVault $uninitStub
    Stop-StubVault $slowStub
    Stop-StubVault $policyStub
    $env:ORQENTRA_TEST_EXPLICIT_KEY   = $null
    $env:ORQENTRA_TEST_EXPLICIT_TOKEN = $null
    Remove-Item -LiteralPath $FixtureRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "BOOTSTRAP-LOCAL OPERATOR TESTS: pass=$script:Pass fail=$script:Fail" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
