<#
.SYNOPSIS
    Item 12, S6 - HERMETIC proof of the phase-aware real-development role-state invariant
    (scripts/lib/ingest-dev-role-state.ps1) and of its use by the three disposable orqentra_ingest
    harnesses. No Docker, no PostgreSQL, no credential: the posture helper is a stub in a TEMP dir.

.DESCRIPTION
      1. the pure decision accepts exactly the two legitimate phases and refuses every unsafe state:
         changed state, a role created during the run, an unreadable catalog, a role the posture
         helper rejects, an extra role, a lookalike role
      2. the composed check runs the posture helper only when a role exists, requires the helper's
         EXIT CODE and its completion lines, and refuses a changed role SET
      3. the snapshot SQL covers every property that defines the role, and -ExcludeLike only narrows
         it by a NOT LIKE; the read path is BEGIN READ ONLY; the lib holds no DDL and no grant matrix
      4. each harness uses the invariant before it mutates anything and again after cleanup, refuses
         to continue when the pre-flight fails, and no longer asserts that real development has no
         orqentra_ingest role
#>
$ErrorActionPreference = 'Continue'
$Scripts = $PSScriptRoot
$Lib = Join-Path $Scripts 'lib\ingest-dev-role-state.ps1'
. $Lib

$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}

# Source with comments removed: block comments FIRST (their closing '#>' line starts with '#'), then
# whole-line comments. What remains is what executes.
function Get-ExecutableText {
    param([string]$Path)
    $t = [regex]::Replace((Get-Content -LiteralPath $Path -Raw), '(?s)<#.*?#>', '')
    return ($t -split "`r?`n" | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
}

$Work = Join-Path ([IO.Path]::GetTempPath()) "orq-dev-role-state-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $Work -Force | Out-Null

<#
    A stub posture helper, standing in for scripts/ingest-db-credential.ps1 -Action verify-role.
    $Mode: 'ok' prints the real completion lines and exits 0; 'reject' prints a refusal and exits 1;
    'silent' exits 0 WITHOUT the evidence lines (a helper that did not actually prove anything).
#>
function New-StubHelperDir {
    param([ValidateSet('ok', 'reject', 'silent')][string]$Mode)
    $dir = Join-Path $Work $Mode
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $body = switch ($Mode) {
        'ok'     { "Write-Output '  posture now : exact (stub)'; Write-Output '  wrong password: refused'; Write-Output 'orqentra_ingest verified.'; exit 0" }
        'reject' { "Write-Output 'ERROR: orqentra_ingest does not have the frozen posture now'; exit 1" }
        'silent' { 'exit 0' }
    }
    Set-Content -LiteralPath (Join-Path $dir 'ingest-db-credential.ps1') -Value $body -Encoding utf8
    return $dir
}

try {
    Write-Host '=== 1: the pure decision (Get-IngestDevRoleStateRefusals) ===' -ForegroundColor Cyan
    $none  = 'snapshot:'
    $snap  = 'snapshot:orqentra_ingest|truefalsefalsefalsefalsefalsefalse|-1|-|fp|0|0|public.connectors:SELECT|truefalse|truefalse'
    $inh   = 'snapshot:orqentra_ingest|truefalsefalsefalsefalsefalsetrue|-1|-|fp|0|0|public.connectors:SELECT|truefalse|truefalse'
    $pwChg = 'snapshot:orqentra_ingest|truefalsefalsefalsefalsefalsefalse|-1|-|fp2|0|0|public.connectors:SELECT|truefalse|truefalse'
    $grant = 'snapshot:orqentra_ingest|truefalsefalsefalsefalsefalsefalse|-1|-|fp|0|0|public.connectors:INSERT,public.connectors:SELECT|truefalse|truefalse'
    Check '1a. pre-activation (no role, unchanged) is accepted' ((Get-IngestDevRoleStateRefusals $none $none @() $false).Count -eq 0)
    Check '1b. post-activation (exactly orqentra_ingest, verified, unchanged) is accepted' ((Get-IngestDevRoleStateRefusals $snap $snap @('orqentra_ingest') $true).Count -eq 0)
    Check '1c. an attribute changed during the run is refused, even if the result then verifies' ((Get-IngestDevRoleStateRefusals $snap $inh @('orqentra_ingest') $true).Count -gt 0)
    Check '1d. a password changed during the run is refused' ((Get-IngestDevRoleStateRefusals $snap $pwChg @('orqentra_ingest') $true).Count -gt 0)
    Check '1e. a grant added during the run is refused' ((Get-IngestDevRoleStateRefusals $snap $grant @('orqentra_ingest') $true).Count -gt 0)
    Check '1f. a role CREATED during the run is refused' ((Get-IngestDevRoleStateRefusals $none $snap @('orqentra_ingest') $true).Count -gt 0)
    Check '1g. an unreadable state is refused (null, empty, or missing prefix)' (
        (Get-IngestDevRoleStateRefusals $null $null @() $false).Count -gt 0 -and
        (Get-IngestDevRoleStateRefusals '' $none @() $false).Count -gt 0 -and
        (Get-IngestDevRoleStateRefusals 'orqentra_ingest|x' 'orqentra_ingest|x' @() $false).Count -gt 0)
    Check '1h. an existing role with an UNSAFE posture (helper did not verify) is refused' ((Get-IngestDevRoleStateRefusals $snap $snap @('orqentra_ingest') $false).Count -gt 0)
    Check '1i. an extra orqentra_ingest* role is refused' ((Get-IngestDevRoleStateRefusals $snap $snap @('orqentra_ingest', 'orqentra_ingest_extra') $true).Count -gt 0)
    Check '1j. a lookalike name alone is refused (orqentra_ingest_v2, ORQENTRA_INGEST)' (
        (Get-IngestDevRoleStateRefusals $snap $snap @('orqentra_ingest_v2') $true).Count -gt 0 -and
        (Get-IngestDevRoleStateRefusals $snap $snap @('ORQENTRA_INGEST') $true).Count -gt 0)

    Write-Host '=== 2: the composed check (Test-IngestDevRoleState, stub posture helper) ===' -ForegroundColor Cyan
    $ok = New-StubHelperDir 'ok'; $reject = New-StubHelperDir 'reject'; $silent = New-StubHelperDir 'silent'
    $noRole = [pscustomobject]@{ Snapshot = $none; Readable = $true; Roles = @() }
    $role   = [pscustomobject]@{ Snapshot = $snap; Readable = $true; Roles = @('orqentra_ingest') }
    $missingDir = Join-Path $Work 'no-helper-here'

    $t = Test-IngestDevRoleState -Before $noRole -After $noRole -ScriptsDir $missingDir -OwnerPassword 'unused'
    Check '2a. pre-activation passes WITHOUT invoking any posture helper' ($t.Refusals.Count -eq 0 -and -not $t.RolePresent -and -not $t.HelperRan)
    $t = Test-IngestDevRoleState -Before $role -After $role -ScriptsDir $ok -OwnerPassword 'unused'
    Check '2b. post-activation passes when the helper exits 0 WITH its evidence lines' ($t.Refusals.Count -eq 0 -and $t.RolePresent -and $t.HelperRan) ($t.Refusals -join '; ')
    $t = Test-IngestDevRoleState -Before $role -After $role -ScriptsDir $reject -OwnerPassword 'unused'
    Check '2c. the helper REJECTING the real role posture is refused' ($t.Refusals.Count -gt 0)
    $t = Test-IngestDevRoleState -Before $role -After $role -ScriptsDir $silent -OwnerPassword 'unused'
    Check '2d. a helper that exits 0 without proving anything is refused (evidence, not exit code alone)' ($t.Refusals.Count -gt 0 -and -not $t.HelperRan)
    $t = Test-IngestDevRoleState -Before $noRole -After $role -ScriptsDir $ok -OwnerPassword 'unused'
    Check '2e. a role that APPEARED during the run is refused even though it verifies' ($t.Refusals.Count -gt 0)
    $t = Test-IngestDevRoleState -Before $role -After $noRole -ScriptsDir $ok -OwnerPassword 'unused'
    Check '2f. a role that DISAPPEARED during the run is refused' ($t.Refusals.Count -gt 0)
    $t = Test-IngestDevRolePreflight -State $role -ScriptsDir $reject -OwnerPassword 'unused'
    Check '2g. the PRE-FLIGHT refuses an unsafe existing real role before the harness mutates anything' ($t.Refusals.Count -gt 0)
    $lookalike = [pscustomobject]@{ Snapshot = $snap; Readable = $true; Roles = @('orqentra_ingest', 'orqentra_ingest_old') }
    $t = Test-IngestDevRolePreflight -State $lookalike -ScriptsDir $ok -OwnerPassword 'unused'
    Check '2h. the PRE-FLIGHT refuses an extra orqentra_ingest* role' ($t.Refusals.Count -gt 0)
    $restorePg = $env:PGPASSWORD; $env:PGPASSWORD = 'caller-value'
    $null = Test-IngestDevRoleState -Before $role -After $role -ScriptsDir $ok -OwnerPassword 'unused'
    Check '2i. the helper call restores the caller''s PGPASSWORD' ($env:PGPASSWORD -ceq 'caller-value')
    $env:PGPASSWORD = $restorePg

    Write-Host '=== 3: snapshot coverage and read-only shape ===' -ForegroundColor Cyan
    $sql = Get-IngestDevRoleSnapshotSql
    foreach ($p in 'rolcanlogin', 'rolsuper', 'rolcreatedb', 'rolcreaterole', 'rolreplication', 'rolbypassrls', 'rolinherit',
                   'rolconnlimit', 'rolvaliduntil', 'md5(a.rolpassword)', 'pg_auth_members', 'relowner',
                   'information_schema.role_table_grants', "has_schema_privilege(a.oid, 'public', 'CREATE')",
                   "has_database_privilege(a.oid, current_database(), 'CONNECT')", "has_database_privilege(a.oid, current_database(), 'CREATE')") {
        Check "3a. the snapshot covers $p" ($sql.Contains($p))
    }
    Check "3b. the snapshot selects every orqentra\_ingest% role by default, excluding none" ($sql -match "a\.rolname LIKE 'orqentra\\_ingest%';" -and $sql -notmatch 'NOT LIKE')
    $ex = Get-IngestDevRoleSnapshotSql -ExcludeLike 'orqentra\_ingest\_rls\_%'
    Check '3c. -ExcludeLike only ADDS one NOT LIKE for the given namespace' ($ex -match "a\.rolname LIKE 'orqentra\\_ingest%' AND a\.rolname NOT LIKE 'orqentra\\_ingest\\_rls\\_%';")
    Check '3d. the name query applies the same filter' ((Get-IngestDevRoleNamesSql) -match "rolname LIKE 'orqentra\\_ingest%';" -and (Get-IngestDevRoleNamesSql -ExcludeLike 'x') -match "NOT LIKE 'x';")
    $libExec = Get-ExecutableText $Lib
    Check '3e. every real-development query runs inside BEGIN READ ONLY' ($libExec -match 'BEGIN READ ONLY;')
    Check '3f. the lib issues no DDL or privilege statement' ($libExec -cnotmatch '\b(CREATE|ALTER|DROP)\s+(ROLE|USER|DATABASE|TABLE)\b|\bGRANT\s|\bREVOKE\s|\bSET\s+ROLE\b')
    Check '3g. the lib restates no grant matrix (the helper and the S2 script stay the authorities)' ($libExec -notmatch "connectors:SELECT|t\|f\|f\|f\|f\|f\|f\|0\|0\|t\|f\|0")
    Check '3h. the posture helper is the committed ingest-db-credential.ps1 -Action verify-role' ($libExec -match "'ingest-db-credential\.ps1'" -and $libExec -match '-Action verify-role')

    Write-Host '=== 4: the three harnesses use it, before AND after, and assert no absence ===' -ForegroundColor Cyan
    $harnesses = [ordered]@{
        'test-ingest-rls-harness.ps1'         = "orqentra\\_ingest\\_rls\\_%"
        'test-ingest-binding-rls-harness.ps1' = $null
        'test-ingest-activation-harness.ps1'  = $null
    }
    foreach ($h in $harnesses.Keys) {
        $exec = Get-ExecutableText (Join-Path $Scripts $h)
        Check "4a. $h dot-sources the shared invariant" ($exec -match "lib\\ingest-dev-role-state\.ps1")
        # The MAIN try/finally are the column-0 ones; helper functions carry their own, indented.
        $mTry = [regex]::Match($exec, '(?m)^try \{');     $iTry = if ($mTry.Success) { $mTry.Index } else { -1 }
        $mFin = [regex]::Match($exec, '(?m)^finally \{'); $iFin = if ($mFin.Success) { $mFin.Index } else { -1 }
        $iRead = $exec.IndexOf('$DevStateBefore = Read-IngestDevRoleState')
        $iPre  = $exec.IndexOf('Test-IngestDevRolePreflight')
        $iGate = $exec.IndexOf("if (`$script:Failures -gt 0) { throw 'Pre-flight failed")
        $iPost = $exec.IndexOf('Test-IngestDevRoleState -Before $DevStateBefore')
        Check "4b. $h reads the state and runs the pre-flight invariant first, inside the main try" ($iTry -ge 0 -and $iRead -gt $iTry -and $iPre -gt $iRead -and $iGate -gt $iPre -and $iGate -lt $iFin)
        Check "4c. $h refuses to continue when the pre-flight fails" ($iGate -gt 0)
        $body = if ($iTry -ge 0 -and $iFin -gt $iTry) { $exec.Substring($iTry, $iFin - $iTry) } else { '' }
        $firstMutation = @('CREATE DATABASE', 'CREATE ROLE', 'Remove-Disposable', 'network create', 'DROP DATABASE' |
            ForEach-Object { $body.IndexOf($_) } | Where-Object { $_ -ge 0 } | Sort-Object) | Select-Object -First 1
        Check "4d. $h gates BEFORE its first mutation of its own target" ($null -ne $firstMutation -and ($iGate - $iTry) -lt $firstMutation)
        Check "4e. $h re-checks the state in the main finally, against the SAME before-snapshot" ($iFin -gt 0 -and $iPost -gt $iFin)
        Check "4f. $h no longer asserts that real development has no orqentra_ingest role" (
            $exec -notmatch "rolname='\`$(RealRole|Role)'`"\)\s*\r?\n\s*Check" -and
            $exec -notmatch '(?i)has no .{0,20}orqentra_ingest|still no .{0,20}orqentra_ingest|still absent|is absent before' -and
            $exec -notmatch "\^0\\\|")
        $excl = $harnesses[$h]
        if ($excl) {
            Check "4g. $h excludes ONLY its own disposable namespace, and fences it empty before the run" (
                $exec -match [regex]::Escape("`$OwnLike     = '$($excl -replace '\\\\', '\')'") -and
                $exec -match 'no disposable harness role exists before the run' -and $exec -match 'no disposable harness role left behind')
        }
        else {
            Check "4g. $h excludes nothing from the real-development snapshot" ($exec -notmatch '-ExcludeLike')
        }
    }
}
finally {
    Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host "ingest-dev-role-state: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
