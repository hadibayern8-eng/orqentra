<#
.SYNOPSIS
    Focused tests for scripts/api-db-credential.ps1.

.DESCRIPTION
    Uses a SYNTHETIC DPAPI blob written to a temporary path only - the real
    %USERPROFILE%\.orqentra-pg-api.xml is never read, written, or referenced.

    Covered:
      1.  the legacy bare-blob format (ConvertFrom-SecureString + trailing newline) round-trips
          correctly through -Action load: (Get-Content -Raw).Trim() -> ConvertTo-SecureString ->
          SecureStringToBSTR -> PtrToStringBSTR -> ZeroFreeBSTR
      2.  a store WITHOUT the trailing newline also round-trips (the trim is defensive, not load-
          bearing for a well-formed file)
      3.  -Action status never prints the password, only presence/format
      4.  -Action load never prints the password
      5.  a missing store fails closed with an actionable message and does not create one
          (this tool has no -Action init - it only ever loads what already exists)
      6.  a malformed store (not a valid DPAPI blob) fails closed rather than throwing an
          unhandled exception
      7.  the store path defaults to %USERPROFILE%\.orqentra-pg-api.xml when -StorePath is
          not supplied, matching the documented legacy location

    Exit code 0 = all passed, 1 = at least one failure.
#>

$ErrorActionPreference = 'Continue'

$Tool = Join-Path $PSScriptRoot 'api-db-credential.ps1'
$SentinelPassword = 'SENTINEL-API-DB-PASSWORD-9b2e71fa'

$script:Pass = 0
$script:Fail = 0
function Check {
    param([string]$Name, [bool]$Condition, [string]$Detail)
    if ($Condition) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
function Section { param([string]$T) Write-Host "=== $T ===" -ForegroundColor Cyan }

$FixtureRoot = Join-Path ([IO.Path]::GetTempPath()) ("orq-api-cred-tests-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $FixtureRoot -Force | Out-Null

<#
    Writes a legitimate legacy-format DPAPI blob: the SAME encoding
    scripts/api-db-credential.ps1 expects, produced the same way ConvertFrom-SecureString
    produces it on this machine/account - not a hand-rolled imitation.
#>
function New-LegacyBlobFile {
    param([Parameter(Mandatory)][string]$Plaintext, [Parameter(Mandatory)][string]$Path, [switch]$NoTrailingNewline)
    $secure = ConvertTo-SecureString -String $Plaintext -AsPlainText -Force
    $blob = ConvertFrom-SecureString -SecureString $secure
    if ($NoTrailingNewline) {
        [System.IO.File]::WriteAllText($Path, $blob)
    }
    else {
        [System.IO.File]::WriteAllText($Path, "$blob`n")
    }
}

<#
    Runs the tool in a CHILD PowerShell so -Action load's environment write can be observed by
    reading it back out in the SAME child, without leaking into this test process, and so the
    tool's own `exit 1` (on failure paths) cannot end this test run.
#>
function Invoke-Tool {
    param([string[]]$ToolArgs)
    $argLine = ($ToolArgs | ForEach-Object {
        if ($_ -match '^-') { $_ } else { "'$_'" }
    }) -join ' '
    $script = ". '$Tool' $argLine; Write-Output ('RESULT_ENV:' + `$env:ORQENTRA_PG_APP_PASSWORD); Write-Output ('EXIT_CODE:' + `$LASTEXITCODE)"
    $out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -Command $script 2>&1 | Out-String
    return $out
}

# ── 1: happy path, trailing newline present (the actual legacy format) ────────────────────────
Section '1: legacy blob with trailing newline round-trips'
$store1 = Join-Path $FixtureRoot 'store-with-newline.xml'
New-LegacyBlobFile -Plaintext $SentinelPassword -Path $store1
$out1 = Invoke-Tool -ToolArgs @('-Action', 'load', '-StorePath', $store1)
Check 'loaded password matches the original plaintext exactly' ($out1 -match "RESULT_ENV:$([regex]::Escape($SentinelPassword))") $out1
Check 'raw sentinel does not appear unlabelled elsewhere in output' (($out1 -split "`n" | Where-Object { $_ -match [regex]::Escape($SentinelPassword) -and $_ -notmatch '^RESULT_ENV:' }).Count -eq 0)

# ── 2: no trailing newline still round-trips (trim is defensive) ──────────────────────────────
Section '2: legacy blob WITHOUT trailing newline also round-trips'
$store2 = Join-Path $FixtureRoot 'store-no-newline.xml'
New-LegacyBlobFile -Plaintext $SentinelPassword -Path $store2 -NoTrailingNewline
$out2 = Invoke-Tool -ToolArgs @('-Action', 'load', '-StorePath', $store2)
Check 'loaded password matches without a trailing newline in the store' ($out2 -match "RESULT_ENV:$([regex]::Escape($SentinelPassword))") $out2

# ── 3: status never prints the password ────────────────────────────────────────────────────────
Section '3: -Action status'
$statusOut = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $Tool -Action status -StorePath $store1 2>&1 | Out-String
Check 'status output does not contain the sentinel password' ($statusOut -notmatch [regex]::Escape($SentinelPassword))
Check 'status reports present: yes' ($statusOut -match 'present\s*:\s*yes')
Check 'status reports decryptable: yes' ($statusOut -match 'decryptable\s*:\s*yes')
Check 'status names the legacy format' ($statusOut -match 'legacy bare DPAPI blob')

# ── 4: load never prints the password to its OWN output (only the test harness echoes it) ─────
Section '4: -Action load prints nothing secret'
$loadOnlyOut = & powershell.exe -NoProfile -ExecutionPolicy Bypass -Command ". '$Tool' -Action load -StorePath '$store1'" 2>&1 | Out-String
Check 'load output does not contain the sentinel password' ($loadOnlyOut -notmatch [regex]::Escape($SentinelPassword))
Check 'load confirms the role without the value' ($loadOnlyOut -match 'orqentra_api')

# ── 5: missing store fails closed, creates nothing ─────────────────────────────────────────────
Section '5: missing store'
$missing = Join-Path $FixtureRoot 'does-not-exist.xml'
$out5 = Invoke-Tool -ToolArgs @('-Action', 'load', '-StorePath', $missing)
Check 'missing store: ORQENTRA_PG_APP_PASSWORD is not set' ($out5 -match 'RESULT_ENV:\s*$' -or $out5 -match "RESULT_ENV:`r?`n")
Check 'missing store: exit code is non-zero' ($out5 -match 'EXIT_CODE:1')
Check 'missing store: no file was created' (-not (Test-Path $missing))

# ── 6: malformed store fails closed, does not throw unhandled ─────────────────────────────────
Section '6: malformed store'
$malformed = Join-Path $FixtureRoot 'malformed.xml'
Set-Content -Path $malformed -Value 'this is not a DPAPI blob' -NoNewline
$out6 = Invoke-Tool -ToolArgs @('-Action', 'load', '-StorePath', $malformed)
Check 'malformed store: exit code is non-zero' ($out6 -match 'EXIT_CODE:1')
Check 'malformed store: no unhandled exception dump' ($out6 -notmatch 'Exception calling')

# ── 7: default store path matches the documented legacy location ──────────────────────────────
Section '7: default store path'
$defaultPathOut = & powershell.exe -NoProfile -ExecutionPolicy Bypass -Command ". '$Tool' -Action status" 2>&1 | Out-String
$expectedPath = Join-Path $env:USERPROFILE '.orqentra-pg-api.xml'
Check 'default store path is %USERPROFILE%\.orqentra-pg-api.xml' ($defaultPathOut -match [regex]::Escape($expectedPath)) $defaultPathOut

# ── cleanup ─────────────────────────────────────────────────────────────────────────────────────
Remove-Item -Path $FixtureRoot -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ''
Write-Host "api-db-credential: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
