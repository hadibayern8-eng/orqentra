<#
.SYNOPSIS
    Item 12, S6 - the PHASE-AWARE real-development role-state invariant shared by the disposable
    orqentra_ingest harnesses (S2 test-ingest-rls-harness, S3b test-ingest-binding-rls-harness,
    S5b test-ingest-activation-harness).

.DESCRIPTION
    Before the S5 cutover those harnesses asserted that real development had NO orqentra_ingest role.
    That fence was right before activation and is false by design since: real development now holds
    exactly one literal orqentra_ingest, provisioned by scripts/ingest-db-credential.ps1. This file
    carries the invariant commit 93f9b8b established for scripts/test-ingest-auth-cutover.ps1 (check
    9b/9c), so that every harness applies the same rule:

      - a FULL snapshot of every orqentra_ingest* role in real development (attributes, connection and
        expiry state, an in-memory password-verifier fingerprint, memberships, ownership, and
        table/schema/database privileges) is IDENTICAL before and after the harness - the harness
        never changed real-development role or grant state;
      - pre-activation: no orqentra_ingest* role at all; or
      - post-activation: exactly one role, literally orqentra_ingest, that the COMMITTED posture
        helper (ingest-db-credential.ps1 -Action verify-role) accepts. Existence alone is never
        enough, no other orqentra_ingest* name is ever accepted, and this file restates no grant
        matrix: the helper and the S2 operator script remain the only authorities.

    A harness that shares the real-development CLUSTER (the S2 harness creates its disposable roles
    there) excludes ITS OWN disposable namespace from the snapshot with -ExcludeLike and fences that
    namespace separately; nothing else is excluded.

    Every real-development query here is read-only (BEGIN READ ONLY) and prints no value: the
    password verifier enters only as an md5 fingerprint that is compared in memory.
#>

. (Join-Path $PSScriptRoot 'native-stdin.ps1')

# LIKE patterns, escaped for PostgreSQL: '\_' is a literal underscore.
$script:IngestRoleLike = 'orqentra\_ingest%'

function Get-IngestDevRoleFilterSql {
    param([string]$Column, [string]$ExcludeLike)
    $f = "$Column LIKE '$script:IngestRoleLike'"
    if ($ExcludeLike) { $f += " AND $Column NOT LIKE '$ExcludeLike'" }
    return $f
}

<#
    Everything that defines an orqentra_ingest* role, one line per role, behind a fixed 'snapshot:'
    prefix so an EMPTY role set (pre-activation) is a readable value, distinct from a query that could
    not run at all. Must run against the real-development DATABASE (orqentra): role_table_grants and the
    database privilege are per-database.
#>
function Get-IngestDevRoleSnapshotSql {
    param([string]$ExcludeLike)
    $filter = Get-IngestDevRoleFilterSql -Column 'a.rolname' -ExcludeLike $ExcludeLike
    return @"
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
FROM pg_authid a WHERE $filter;
"@
}

function Get-IngestDevRoleNamesSql {
    param([string]$ExcludeLike)
    $filter = Get-IngestDevRoleFilterSql -Column 'rolname' -ExcludeLike $ExcludeLike
    return "SELECT coalesce(string_agg(rolname, ',' ORDER BY rolname), '') FROM pg_roles WHERE $filter;"
}

<#
    PURE. Returns the reasons real development's role state is UNSAFE; an empty list means safe.
    Identical in meaning to Get-RoleStateRefusals in scripts/test-ingest-auth-cutover.ps1 (93f9b8b).
#>
function Get-IngestDevRoleStateRefusals {
    param([string]$Before, [string]$After, [string[]]$Roles, [bool]$PostureVerified)
    $r = [System.Collections.Generic.List[string]]::new()
    if ($Before -notlike 'snapshot:*' -or $After -notlike 'snapshot:*') { $r.Add('role state could not be read') }
    elseif ($Before -cne $After) { $r.Add('real-development role state changed during the harness') }
    $Roles = @($Roles | Where-Object { $_ })
    if ($Roles.Count -gt 0) {
        if ($Roles.Count -ne 1 -or $Roles[0] -cne 'orqentra_ingest') { $r.Add("unexpected orqentra_ingest* role set: $($Roles -join ',')") }
        elseif (-not $PostureVerified) { $r.Add('orqentra_ingest exists but the posture helper did not verify it') }
    }
    return , $r
}

<#
    One READ-ONLY query against real development. The owner password travels in the child's
    environment, forwarded to the container BY NAME; SQL travels on stdin. Returns $null when the query
    could not run, so an unreadable catalog can never pass for an empty role set.
#>
function Invoke-IngestDevReadOnlyQuery {
    param([Parameter(Mandatory)][string]$Sql, [Parameter(Mandatory)][string]$OwnerPassword,
          [string]$Container = 'orqentra-postgres', [string]$OwnerUser = 'orqentra_dev', [string]$Database = 'orqentra')
    $r = Invoke-NativeWithStdin -FilePath 'docker' -Environment @{ PGPASSWORD = $OwnerPassword } -ArgumentList @(
        'exec', '-i', '-e', 'PGPASSWORD', $Container, 'psql', '-h', '127.0.0.1', '-U', $OwnerUser, '-d', $Database,
        '-v', 'ON_ERROR_STOP=1', '-X', '-q', '-At', '-f', '-') `
        -StdinBytes ([Text.Encoding]::UTF8.GetBytes("BEGIN READ ONLY;`n$Sql`nCOMMIT;`n"))
    if ($r.ExitCode -ne 0) { return $null }
    return (@(($r.StdOut -split "`r?`n") | Where-Object { $_.Trim() -ne '' }) -join "`n").Trim()
}

<#
    Reads the real-development role state: the full snapshot and the role names. Run it once before a
    harness touches anything and once after its cleanup, then hand both to Test-IngestDevRoleState.
#>
function Read-IngestDevRoleState {
    param([Parameter(Mandatory)][string]$OwnerPassword, [string]$ExcludeLike)
    $snapshot = Invoke-IngestDevReadOnlyQuery -Sql (Get-IngestDevRoleSnapshotSql -ExcludeLike $ExcludeLike) -OwnerPassword $OwnerPassword
    $names    = Invoke-IngestDevReadOnlyQuery -Sql (Get-IngestDevRoleNamesSql -ExcludeLike $ExcludeLike) -OwnerPassword $OwnerPassword
    return [pscustomobject]@{
        Snapshot = $snapshot
        Readable = ($snapshot -like 'snapshot:*' -and $null -ne $names)
        Roles    = @(([string]$names -split ',') | Where-Object { $_ })
    }
}

<#
    Runs the COMMITTED posture helper against real development, read-only: frozen attributes, zero
    memberships, owns nothing, connectors SELECT with no write verb and no other public table, then the
    SCRAM direct-login proof with the operator's stored credential. Exit code AND the helper's own
    completion lines are required - "verified" is evidence, never an assumption. Returns booleans only;
    the helper's output never leaves this function.
#>
function Invoke-IngestDevRolePostureHelper {
    param([Parameter(Mandatory)][string]$ScriptsDir, [Parameter(Mandatory)][string]$OwnerPassword)
    $tool = Join-Path $ScriptsDir 'ingest-db-credential.ps1'
    $restore = $env:PGPASSWORD
    $env:PGPASSWORD = $OwnerPassword
    try {
        $out = (& powershell -NoProfile -ExecutionPolicy Bypass -File $tool -Action verify-role 2>&1 | Out-String)
        $exit = $LASTEXITCODE
    }
    finally { $env:PGPASSWORD = $restore }
    $ran = ($out -match 'posture now : exact' -and $out -match 'wrong password: refused' -and $out -match 'orqentra_ingest verified\.')
    $out = $null
    return [pscustomobject]@{ Verified = ($exit -eq 0 -and $ran); HelperRan = $ran }
}

<#
    The whole invariant for one harness run. $Before and $After come from Read-IngestDevRoleState.
    The posture helper runs only when a role is present (post-activation); pre-activation needs none.
    Returns the refusals, the phase label, and whether the helper ran, for the harness to Check.
#>
function Test-IngestDevRoleState {
    param([Parameter(Mandatory)]$Before, [Parameter(Mandatory)]$After,
          [Parameter(Mandatory)][string]$ScriptsDir, [Parameter(Mandatory)][string]$OwnerPassword)
    $roles = @($After.Roles)
    $helper = [pscustomobject]@{ Verified = $false; HelperRan = $false }
    if ($roles.Count -gt 0) { $helper = Invoke-IngestDevRolePostureHelper -ScriptsDir $ScriptsDir -OwnerPassword $OwnerPassword }
    $refusals = Get-IngestDevRoleStateRefusals ([string]$Before.Snapshot) ([string]$After.Snapshot) $roles $helper.Verified
    # The role SET must also be unchanged: a name list that differs is drift even if a snapshot was unreadable.
    if ((@($Before.Roles) -join ',') -cne ($roles -join ',')) { $refusals.Add('the orqentra_ingest* role set changed during the harness') }
    return [pscustomobject]@{
        Refusals   = $refusals
        Phase      = $(if ($roles.Count -eq 0) { 'pre-activation (no role)' } else { 'post-activation (orqentra_ingest present)' })
        RolePresent = ($roles.Count -gt 0)
        HelperRan  = $helper.HelperRan
    }
}

<#
    PREFLIGHT gate (before any harness mutation): the state must already be SAFE for its phase. Uses the
    same pure decision with Before = After = the preflight read, so only the phase rule applies.
#>
function Test-IngestDevRolePreflight {
    param([Parameter(Mandatory)]$State, [Parameter(Mandatory)][string]$ScriptsDir, [Parameter(Mandatory)][string]$OwnerPassword)
    return Test-IngestDevRoleState -Before $State -After $State -ScriptsDir $ScriptsDir -OwnerPassword $OwnerPassword
}
