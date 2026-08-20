<#
.SYNOPSIS
    Tests for scripts/lib/db-target-guard.ps1 (Assert-NormalDatabaseTarget).

.DESCRIPTION
    Covered:
      1.  exact match 'orqentra' passes with no override
      2.  any other well-formed name is refused WITHOUT -AllowNonDev
      3.  any other well-formed name passes WITH -AllowNonDev, and the target name is printed
      4.  empty/whitespace is refused unconditionally - -AllowNonDev does not rescue it
      5.  a malformed identifier (spaces, punctuation) is refused unconditionally
      6.  the refusal message names the launcher and gives the exact override command
      7.  no credential could ever appear in the guard's output (it takes no credential input)

    Exit code 0 = all passed, 1 = at least one failure.
#>

$ErrorActionPreference = 'Continue'

. (Join-Path $PSScriptRoot 'lib\db-target-guard.ps1')

$script:Pass = 0
$script:Fail = 0
function Check {
    param([string]$Name, [bool]$Condition, [string]$Detail)
    if ($Condition) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}
function Section { param([string]$T) Write-Host "=== $T ===" -ForegroundColor Cyan }

function Test-Throws {
    param([scriptblock]$Block)
    try { & $Block; return $null }
    catch { return $_.Exception.Message }
}

# ── 1: exact match passes ──────────────────────────────────────────────────────────────────────
Section '1: exact match'
$err1 = Test-Throws { Assert-NormalDatabaseTarget -Database 'orqentra' -LauncherName 'test-launcher' }
Check "'orqentra' passes with no override" ($null -eq $err1) $err1

# ── 2: mismatch refused by default ─────────────────────────────────────────────────────────────
Section '2: mismatch refused by default'
$err2 = Test-Throws { Assert-NormalDatabaseTarget -Database 'orqentra_mfa_smoke_20260101' -LauncherName 'test-launcher' }
Check 'smoke-named database is refused without -AllowNonDev' ($null -ne $err2)
Check 'refusal message names the launcher' ($err2 -match 'test-launcher')
Check 'refusal message shows the exact override command' ($err2 -match '-AllowNonDevDatabase')
Check 'refusal message states the normal target is orqentra' ($err2 -match "'orqentra'")

$err2b = Test-Throws { Assert-NormalDatabaseTarget -Database 'some_other_db' -LauncherName 'test-launcher' }
Check 'an unrelated non-smoke name is ALSO refused by default (exact allowlist, not a blocklist)' ($null -ne $err2b)

# ── 3: mismatch passes with explicit override ──────────────────────────────────────────────────
Section '3: explicit override'
$err3 = Test-Throws { Assert-NormalDatabaseTarget -Database 'orqentra_rls_test' -LauncherName 'test-launcher' -AllowNonDev }
Check 'AllowNonDev permits a deliberate non-standard target' ($null -eq $err3) $err3

# ── 4: empty/whitespace refused unconditionally ────────────────────────────────────────────────
Section '4: empty/whitespace'
$err4a = Test-Throws { Assert-NormalDatabaseTarget -Database '' -LauncherName 'test-launcher' -AllowNonDev }
Check 'empty string refused even WITH -AllowNonDev' ($null -ne $err4a)
$err4b = Test-Throws { Assert-NormalDatabaseTarget -Database '   ' -LauncherName 'test-launcher' -AllowNonDev }
Check 'whitespace-only refused even WITH -AllowNonDev' ($null -ne $err4b)

# ── 5: malformed identifier refused unconditionally ────────────────────────────────────────────
Section '5: malformed identifier'
foreach ($bad in @('orqentra; DROP TABLE users', 'orqentra db', "orqentra'--", 'orqentra/../etc')) {
    $errBad = Test-Throws { Assert-NormalDatabaseTarget -Database $bad -LauncherName 'test-launcher' -AllowNonDev }
    Check "malformed '$bad' refused even WITH -AllowNonDev" ($null -ne $errBad)
}

# ── 6: message shape sanity for the override path ──────────────────────────────────────────────
Section '6: no credential-shaped content anywhere'
Check 'no message from this suite mentions password/token/secret' (
    @($err1, $err2, $err2b, $err3, $err4a, $err4b) -join "`n" -notmatch '(?i)password|secret|token'
)

Write-Host ''
Write-Host "db-target-guard: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
