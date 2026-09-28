<#
.SYNOPSIS
    Tests for scripts/ingest-auth-cutover.ps1 and scripts/lib/ingest-cutover-checks.ps1 (Item 12, S5b).

.DESCRIPTION
    The gate (Get-CutoverRefusals) is a PURE function of collected facts, so the frozen order and
    every standing precondition are tested here with fabricated facts - nothing real is touched.

    One section then runs the REAL read-only preflight against real development and proves, with
    read-only catalog queries taken before and after, that it changed nothing.

    Covered:
      1.  a clean, pre-cutover state allows step 1 and nothing later
      2.  every standing precondition refuses EVERY step when violated
      3.  step 1 refuses an existing role, an existing principal, an already-authenticated ingest
      4.  step 2 refuses until step 1 is verified; refuses an existing principal
      5.  step 3 refuses until the principal is configured
      6.  THE ORDERING RULE: step 4 (ingest enforcement) refuses unless the API can already send
          tokens - IAM endpoint mounted, IAM and API restarted after the principal, API healthy -
          each condition alone is sufficient to refuse
      7.  step 5 refuses until ingest runs the authenticated configuration
      8.  the playbook lists the frozen order; -Execute is required; step 4 snapshots before it
          activates; no step drops a role or offers an unauthenticated fallback
      9.  the read-only preflight against real development mutates nothing, and the role state it
          leaves is a SAFE one for whichever phase real development is in:
            9b  a full role snapshot (attributes, password-verifier fingerprint, memberships,
                ownership, table/schema/database privileges of every orqentra_ingest* role) is
                identical before and after the preflight
            9c  either NO orqentra_ingest* role (pre-activation, before step 1), or EXACTLY ONE role,
                literally orqentra_ingest, that the committed posture helper
                (ingest-db-credential.ps1 -Action verify-role: frozen attributes, no membership, owns
                nothing, the S2 privileges only, SCRAM direct login) accepts
            9d  the same decision function refuses every unsafe state it is fed (non-vacuity)
#>
$ErrorActionPreference = 'Continue'
$RepoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')
. (Join-Path $PSScriptRoot 'lib\local-postgres-credential.ps1')
. (Join-Path $PSScriptRoot 'lib\ingest-cutover-checks.ps1')
$Playbook = Join-Path $PSScriptRoot 'ingest-auth-cutover.ps1'

$script:Pass = 0; $script:Fail = 0
function Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { Write-Host "  [PASS] $Name" -ForegroundColor Green; $script:Pass++ }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red; if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }; $script:Fail++ }
}

function New-Facts {
    param([hashtable]$Override = @{})
    $f = [ordered]@{
        Head = $script:S5aCommit; HeadIsS5aOrApprovedDescendant = $true; OriginMain = $script:S4Origin; TrackedTreeClean = $true
        V040Sha256 = $script:V040Sha256; V041Present = $false; FlywayHead = '040'; ContinuityDocsOutsideGit = $true
        IngestRoles = @(); RoleVerified = $false; ServicePrincipalState = 'missing'; ServicePrincipalCreatedUtc = $null
        ProcessStateKnown = $true; IamServiceTokenEndpointMounted = $false; IamStartedAfterPrincipal = $false
        ApiHealthy = $true; ApiStartedAfterPrincipal = $false; IngestAuthenticated = $false
    }
    foreach ($k in $Override.Keys) { $f[$k] = $Override[$k] }
    return [pscustomobject]$f
}
function Refusals { param($Facts, [int]$Step) , (Get-CutoverRefusals -Facts $Facts -Step $Step) }
# Later keys win. (PowerShell's hashtable `+` throws on a duplicate key instead of overriding it.)
function Merge { $m = @{}; foreach ($h in $args) { foreach ($k in $h.Keys) { $m[$k] = $h[$k] } }; return $m }
# The state after each completed step.
$AfterStep1 = @{ IngestRoles = @('orqentra_ingest'); RoleVerified = $true }
$AfterStep2 = Merge $AfterStep1 @{ ServicePrincipalState = 'configured' }
$AfterStep3 = Merge $AfterStep2 @{ IamServiceTokenEndpointMounted = $true; IamStartedAfterPrincipal = $true; ApiHealthy = $true; ApiStartedAfterPrincipal = $true }
$AfterStep4 = Merge $AfterStep3 @{ IngestAuthenticated = $true }

Write-Host '=== 1: clean pre-cutover state ===' -ForegroundColor Cyan
$clean = New-Facts
Check '1a. step 1 may run' ((Refusals $clean 1).Count -eq 0) ((Refusals $clean 1) -join '; ')
foreach ($s in 2..5) { Check "1b. step $s may NOT run before its predecessors" ((Refusals $clean $s).Count -gt 0) }

Write-Host '=== 2: standing preconditions refuse every step ===' -ForegroundColor Cyan
$violations = [ordered]@{
    'HEAD not S5a/approved descendant' = @{ HeadIsS5aOrApprovedDescendant = $false }
    'origin/main moved (pushed)'       = @{ OriginMain = 'deadbeef' }
    'tracked tree dirty'               = @{ TrackedTreeClean = $false }
    'V040 hash changed'                = @{ V040Sha256 = 'ff' }
    'V041 present'                     = @{ V041Present = $true }
    'Flyway head not 040'              = @{ FlywayHead = '041' }
    'Flyway head unreadable'           = @{ FlywayHead = $null }
    'continuity doc tracked'           = @{ ContinuityDocsOutsideGit = $false }
    'service principal partial'        = @{ ServicePrincipalState = 'partial' }
    'service principal unknown'        = @{ ServicePrincipalState = 'unknown' }
    'unknown process on a service port' = @{ ProcessStateKnown = $false }
    'unexpected orqentra_ingest* role' = @{ IngestRoles = @('orqentra_ingest_s5_bad_super') }
    'role catalog unreadable'          = @{ IngestRoles = @('UNREADABLE') }
}
$stepStates = @{ 1 = @{}; 2 = $AfterStep1; 3 = $AfterStep2; 4 = $AfterStep3; 5 = $AfterStep4 }
foreach ($s in 1..5) { Check "2a. baseline for step $s is allowed" ((Refusals (New-Facts $stepStates[$s]) $s).Count -eq 0) ((Refusals (New-Facts $stepStates[$s]) $s) -join '; ') }
foreach ($name in $violations.Keys) {
    $refusedEverywhere = $true
    foreach ($s in 1..5) {
        $f = New-Facts (Merge $stepStates[$s] $violations[$name])
        if ((Refusals $f $s).Count -eq 0) { $refusedEverywhere = $false }
    }
    Check "2b. '$name' refuses steps 1-5" $refusedEverywhere
}

Write-Host '=== 3-5: steps 1-3 ===' -ForegroundColor Cyan
Check '3a. step 1 refuses an existing orqentra_ingest (never alters it)' (@((Refusals (New-Facts @{ IngestRoles = @('orqentra_ingest') }) 1) -match 'never alters').Count -gt 0)
Check '3b. step 1 refuses an existing service principal (role comes first)' ((Refusals (New-Facts @{ ServicePrincipalState = 'configured' }) 1).Count -gt 0)
Check '3c. step 1 refuses an already-authenticated ingest' ((Refusals (New-Facts @{ IngestAuthenticated = $true }) 1).Count -gt 0)
Check '4a. step 2 refuses an unverified role' ((Refusals (New-Facts @{ IngestRoles = @('orqentra_ingest'); RoleVerified = $false }) 2).Count -gt 0)
Check '4b. step 2 refuses an existing principal' ((Refusals (New-Facts (Merge $AfterStep1 @{ ServicePrincipalState = 'configured' })) 2).Count -gt 0)
Check '5a. step 3 refuses without a configured principal' ((Refusals (New-Facts $AfterStep1) 3).Count -gt 0)
Check '5b. step 3 refuses an unverified role' ((Refusals (New-Facts (Merge $AfterStep2 @{ RoleVerified = $false })) 3).Count -gt 0)

Write-Host '=== 6: THE ORDERING RULE - ingest never enforces before the API can send tokens ===' -ForegroundColor Cyan
foreach ($missing in @('IamServiceTokenEndpointMounted', 'IamStartedAfterPrincipal', 'ApiHealthy', 'ApiStartedAfterPrincipal')) {
    $f = New-Facts (Merge $AfterStep3 @{ $missing = $false })
    Check "6. step 4 refuses when $missing is false" ((Refusals $f 4).Count -gt 0)
}
Check '6e. step 4 refuses straight after step 2 (API not yet restarted with the secret)' ((Refusals (New-Facts $AfterStep2) 4).Count -gt 0)
Check '6f. step 4 refuses when the principal is only partial' ((Refusals (New-Facts (Merge $AfterStep3 @{ ServicePrincipalState = 'partial' })) 4).Count -gt 0)

Write-Host '=== 7: step 5 ===' -ForegroundColor Cyan
Check '7a. step 5 refuses before ingest is authenticated' ((Refusals (New-Facts $AfterStep3) 5).Count -gt 0)
Check '7b. step 5 may run after step 4' ((Refusals (New-Facts $AfterStep4) 5).Count -eq 0)

Write-Host '=== 8: the playbook itself ===' -ForegroundColor Cyan
$plan = & powershell -NoProfile -ExecutionPolicy Bypass -File $Playbook -Action plan 2>&1 | Out-String
$idx = @('1 role', '2 principal', '3 api', '4 ingest', '5 proof') | ForEach-Object { $plan.IndexOf($_) }
Check '8a. the plan lists role -> principal -> api -> ingest -> proof in that order' ((@($idx | Where-Object { $_ -lt 0 }).Count -eq 0) -and ((($idx | Sort-Object) -join ',') -eq ($idx -join ',')))
# Executable code only: the <# ... #> help block and line comments describe DROP ROLE as a manual
# decision, which is the point, not a violation.
$code = ((Get-Content -LiteralPath $Playbook -Raw) -replace '(?s)<#.*?#>', '' -split "`r?`n" | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
Check '8b. a run without -Execute is a dry run that stops before any step body' ($code -match '(?s)if \(-not \$Execute\)\s*\{.*?exit 0\s*\}.*switch \(\$Step\)')
Check '8c. step 4 snapshots the pre-cutover image before activating' ($code.IndexOf("'-Action', 'snapshot'") -gt 0 -and $code.IndexOf("'-Action', 'snapshot'") -lt $code.IndexOf("'-Action', 'activate'"))
Check '8d. every run evaluates the gate first' ($code -match "'run' \{\s*if \(-not \(Invoke-Gate -ForStep \`$Step\)\)")
Check '8e. no step drops a role' ($code -notmatch 'DROP\s+ROLE')
Check '8f. no unauthenticated fallback is offered' ($code -notmatch 'AUTH_OPTIONAL|ALLOW_ANONYMOUS|DISABLE_SERVICE_TOKEN|-NoServicePrincipal\s*$')

Write-Host '=== 9: real read-only preflight mutates nothing and leaves a SAFE role state ===' -ForegroundColor Cyan

<#
    PURE. The role-state invariant for real development, in whichever phase it is:
      - the preflight changed nothing ($Before -ceq $After, the FULL snapshot below);
      - pre-activation: no orqentra_ingest* role at all;
      - post-activation: exactly one role, literally orqentra_ingest, that the committed posture
        helper verified. Existence alone is never enough, and no other orqentra_ingest* name is.
    Returns the list of reasons the state is unsafe; empty means safe.
#>
function Get-RoleStateRefusals {
    param([string]$Before, [string]$After, [string[]]$Roles, [bool]$PostureVerified)
    $r = [System.Collections.Generic.List[string]]::new()
    if ($Before -notlike 'snapshot:*' -or $After -notlike 'snapshot:*') { $r.Add('role state could not be read') }
    elseif ($Before -cne $After) { $r.Add('the preflight changed role state') }
    $Roles = @($Roles | Where-Object { $_ })
    if ($Roles.Count -gt 0) {
        if ($Roles.Count -ne 1 -or $Roles[0] -cne 'orqentra_ingest') { $r.Add("unexpected orqentra_ingest* role set: $($Roles -join ',')") }
        elseif (-not $PostureVerified) { $r.Add('orqentra_ingest exists but the posture helper did not verify it') }
    }
    return , $r
}

# Everything that defines an orqentra_ingest* role, one line per role. The password verifier enters only
# as an md5 FINGERPRINT, compared in memory and never printed; it detects a changed password without
# revealing anything. pg_authid is readable by the database owner the read-only helper connects as.
# The fixed 'snapshot:' prefix makes an EMPTY role set (pre-activation) a readable value, distinct from a
# query that could not run at all (the helper returns nothing).
$RoleSnapshotSql = @"
SELECT 'snapshot:'||coalesce(string_agg(
  a.rolname||'|'||a.rolcanlogin||a.rolsuper||a.rolcreatedb||a.rolcreaterole||a.rolreplication||a.rolbypassrls||a.rolinherit
  ||'|'||a.rolconnlimit||'|'||coalesce(a.rolvaliduntil::text,'-')||'|'||coalesce(md5(a.rolpassword),'-')
  ||'|'||(SELECT count(*) FROM pg_auth_members m WHERE m.member = a.oid OR m.roleid = a.oid)
  ||'|'||(SELECT count(*) FROM pg_class c WHERE c.relowner = a.oid)
  ||'|'||coalesce((SELECT string_agg(table_schema||'.'||table_name||':'||privilege_type, ',' ORDER BY table_schema, table_name, privilege_type)
                   FROM information_schema.role_table_grants g WHERE g.grantee = a.rolname), '-')
  ||'|'||has_schema_privilege(a.oid, 'public', 'USAGE')||has_schema_privilege(a.oid, 'public', 'CREATE')
  ||'|'||has_database_privilege(a.oid, current_database(), 'CONNECT')||has_database_privilege(a.oid, current_database(), 'CREATE'),
  E'\n' ORDER BY a.rolname), '')
FROM pg_authid a WHERE a.rolname LIKE 'orqentra\_ingest%';
"@
$RoleNamesSql = "SELECT coalesce(string_agg(rolname, ',' ORDER BY rolname), '') FROM pg_roles WHERE rolname LIKE 'orqentra\_ingest%';"

Write-Host '  9d: the invariant refuses every unsafe state (hermetic, non-vacuity)' -ForegroundColor DarkCyan
$none = 'snapshot:'
$snap = 'snapshot:orqentra_ingest|truefalsefalsefalsefalsefalsefalse|-1|-|fp|0|0|public.connectors:SELECT|truefalse|truefalse'
$inheritFlipped = 'snapshot:orqentra_ingest|truefalsefalsefalsefalsefalsetrue|-1|-|fp|0|0|public.connectors:SELECT|truefalse|truefalse'
Check '9d-1. pre-activation (no role, unchanged) is safe' ((Get-RoleStateRefusals $none $none @() $false).Count -eq 0)
Check '9d-2. post-activation (exactly orqentra_ingest, verified, unchanged) is safe' ((Get-RoleStateRefusals $snap $snap @('orqentra_ingest') $true).Count -eq 0)
Check '9d-3. a role state CHANGED by the preflight is refused (even if the result is then verified)' ($inheritFlipped -cne $snap -and (Get-RoleStateRefusals $snap $inheritFlipped @('orqentra_ingest') $true).Count -gt 0)
Check '9d-4. an unreadable role state is refused' ((Get-RoleStateRefusals $null $null @() $false).Count -gt 0 -and (Get-RoleStateRefusals '' $none @() $false).Count -gt 0)
Check '9d-8. a role CREATED by the preflight is refused' ((Get-RoleStateRefusals $none $snap @('orqentra_ingest') $true).Count -gt 0)
Check '9d-5. an existing role the posture helper REJECTS (e.g. INHERIT, BYPASSRLS, broader grants) is refused' ((Get-RoleStateRefusals $snap $snap @('orqentra_ingest') $false).Count -gt 0)
Check '9d-6. an extra orqentra_ingest* role is refused' ((Get-RoleStateRefusals $snap $snap @('orqentra_ingest', 'orqentra_ingest_extra') $true).Count -gt 0)
Check '9d-7. a lookalike role name alone is refused' ((Get-RoleStateRefusals $snap $snap @('orqentra_ingest_v2') $true).Count -gt 0)

$before = Invoke-DevReadOnlyQuery $RoleSnapshotSql
$headBefore = Invoke-DevReadOnlyQuery 'SELECT max(version) FROM flyway_schema_history WHERE success;'
if ($null -eq $headBefore) {
    Write-Host '  [SKIP] real development is not reachable; the read-only preflight proof did not run' -ForegroundColor Yellow
}
else {
    $pf = & powershell -NoProfile -ExecutionPolicy Bypass -File $Playbook -Action preflight -Step 1 2>&1 | Out-String
    $after = Invoke-DevReadOnlyQuery $RoleSnapshotSql
    $headAfter = Invoke-DevReadOnlyQuery 'SELECT max(version) FROM flyway_schema_history WHERE success;'
    $roles = @(((Invoke-DevReadOnlyQuery $RoleNamesSql) -split ',') | Where-Object { $_ })

    # Post-activation only: the COMMITTED posture helper, not a second grant matrix. It checks the frozen
    # attributes, zero memberships, no ownership, SELECT on connectors with no write verb and no other
    # public table, then proves the direct login over the SCRAM path. It exits non-zero on any deviation,
    # and also when the credential store it proves the login with is missing - fail closed.
    $postureVerified = $false
    $helperOut = ''
    if ($roles.Count -gt 0) {
        $helperOut = (& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'ingest-db-credential.ps1') -Action verify-role 2>&1 | Out-String)
        # Exit code AND the helper's own completion line: "verified" is evidence, never an assumption.
        $postureVerified = ($LASTEXITCODE -eq 0 -and $helperOut -match 'posture now : exact' -and $helperOut -match 'orqentra_ingest verified\.')
    }
    $phase = if ($roles.Count -eq 0) { 'pre-activation (no role)' } else { 'post-activation (role present)' }
    $refusals = Get-RoleStateRefusals $before $after $roles $postureVerified

    Check '9a. the preflight ran and reported facts' ($pf -match 'Flyway head: 040')
    Check '9b. the FULL role state is identical before and after the preflight, and Flyway head is unchanged' (
        -not [string]::IsNullOrEmpty($before) -and $before -ceq $after -and $headBefore -eq $headAfter) 'role snapshot or Flyway head differs (values withheld)'
    Check "9c. real development's role state is safe for its phase: $phase" ($refusals.Count -eq 0) ($refusals -join '; ')
    if ($roles.Count -gt 0) {
        Check '9c-2. the posture helper actually ran and proved the SCRAM login (not assumed)' (
            $helperOut -match 'posture now : exact' -and $helperOut -match 'wrong password: refused' -and $helperOut -match 'orqentra_ingest verified\.')
    }
    $helperOut = $null
    $before = $null; $after = $null
}

Write-Host ''
Write-Host "ingest-auth-cutover: $script:Pass passed, $script:Fail failed" -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { exit 1 }
exit 0
