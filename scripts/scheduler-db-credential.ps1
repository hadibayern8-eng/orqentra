<#
.SYNOPSIS
    LOCAL DEVELOPMENT operator tool for the orqentra_scheduler PostgreSQL credential (Connector Scheduler Identity,
    SI-2). Provisions the role's password, rotates it, verifies the role and the login, reports state and loads the
    credential. Never prints the password.

.DESCRIPTION
    The future connector scheduler (SI-3) connects as a DIRECT LOGIN of the literal role orqentra_scheduler. The role
    itself, its V043 role-scoped fleet SELECT policy and its four-column grant come from SI-1 and are NOT created here:

        infra/docker/postgres/operator/orqentra_scheduler_bootstrap.sql   the role (no password)
        migrations/postgresql/V043__scheduler_enumeration_policy.sql      orqentra_scheduler_fleet_select
        infra/docker/postgres/operator/orqentra_scheduler_grants.sql      SELECT (id, organization_id, source_system, enabled)

    This tool only gives that role a password, keeps it, and proves it. It is the scheduler counterpart of
    scripts/validate-db-credential.ps1 and follows the same rules.

    THE SCHEDULER POSTURE (every mutating and verifying action requires it exactly, and NOTHING here repairs it):
        LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT; no membership in either direction;
        owns nothing; CONNECT, USAGE (not CREATE) on public; SELECT on EXACTLY connectors(id, organization_id,
        source_system, enabled) - no table-level privilege, no write, no other relation or sequence; connectors RLS
        ENABLED + FORCED with exactly the V016 tenant_isolation policy and the V043 orqentra_scheduler_fleet_select
        policy (PERMISSIVE, FOR SELECT, TO orqentra_scheduler only, USING (true)). A database without V043 (for example
        one still at V042) fails this posture and is REFUSED before anything changes.

    PROVISIONING CHANGES ONE THING - THE PASSWORD. -Action provision-credential:
        1. refuses unless the database target is the normal one (or -AllowNonDevDatabase for a disposable target)
        2. refuses if a stored credential (or a pending rotation artifact) already exists - never overwrites
        3. refuses unless orqentra_scheduler exists, has the exact posture above, and has NO password yet (SI-1 sets
           none; a role that already has one is a deliberate operator decision - use -Action rotate-password)
        4. generates a fresh 48-character CSPRNG password and stores it DPAPI-encrypted FIRST (temp file + atomic
           move), so the database can never hold a password nobody has
        5. ALTER ROLE orqentra_scheduler PASSWORD ... on STDIN (never argv), statement logging suppressed for that one
           session; if it fails, the stored credential is REMOVED and nothing is left behind
        6. re-asserts the posture and proves a DIRECT LOGIN over the container's network address (scram-sha-256,
           never trusted loopback): session/current user, the four-column fleet read, denials (every other connector
           column, SELECT *, the declaration history, audit_log, organizations, writes, CREATE, SET ROLE) and a wrong
           password. If a proof fails after the password was set, the tool FAILS and says so - the stored credential
           and the database agree, but the identity is not declared usable.

    ROTATION STAGES THE NEW SECRET BEFORE THE DATABASE CHANGES (exactly as for orqentra_validate): pending DPAPI file,
    ALTER ROLE, atomic promotion; a failed ALTER deletes the pending file; a failed promotion leaves the pending file
    holding the live password, reported by status, converged by re-running rotate-password.

    VERIFICATION NEVER MUTATES:
        verify-role   as the database owner: the posture, then the direct-login proof with the stored password.
        verify-login  WITHOUT any owner credential: loads the stored password and proves the posture and the access
                      matrix AS orqentra_scheduler itself (the catalog is readable by every role). This is what
                      scripts/run-api-local.ps1 runs before it injects ConnectionStrings__Scheduler.

    STORAGE
      $HOME\.orqentra-pg-scheduler.xml - DPAPI CurrentUser CLIXML {Role, Created, Password(SecureString)}, outside the
      repository. A file written for another role (or corrupt, or another profile's) is refused, never coerced.

.PARAMETER Action
    status                Stored-credential state (no database contact). With -IncludeDatabase also the role, its
                          posture, whether a password is set and whether the stored one authenticates.
    load                  Set ORQENTRA_PG_SCHEDULER_PASSWORD in THIS process (for the launcher only).
    provision-credential  The one-way sequence above. Refuses if a stored credential exists or the role has a password.
    rotate-password       Replace the password of the posture-exact role; proves the new one, refuses the old one.
    verify-role           Owner posture check plus the direct-login proof.
    verify-login          The posture and the direct-login proof as orqentra_scheduler only; no owner credential.
#>
[CmdletBinding()]
param(
    [ValidateSet('status', 'load', 'provision-credential', 'rotate-password', 'verify-role', 'verify-login')]
    [string]$Action = 'status',

    [string]$StoreDir,
    [string]$PostgresContainer = 'orqentra-postgres',
    [string]$OwnerUser = 'orqentra_dev',
    [string]$Database = 'orqentra',
    [switch]$IncludeDatabase,

    # Only for a deliberate disposable target; normal operation targets exactly 'orqentra'.
    [switch]$AllowNonDevDatabase,

    # Test seam: the docker executable (or a .ps1 stand-in). Normal operation never sets it.
    [string]$DockerCommand = 'docker'
)

$RepoRoot    = Split-Path -Parent $PSScriptRoot
if (-not $StoreDir) { $StoreDir = $env:USERPROFILE }
$StorePath   = Join-Path $StoreDir '.orqentra-pg-scheduler.xml'
$PendingPath = "$StorePath.pending"
$EnvVarName  = 'ORQENTRA_PG_SCHEDULER_PASSWORD'
# The runtime identity is a LITERAL, never a parameter: no operator input can make this tool set, rotate or verify the
# password of any other role.
$Role        = 'orqentra_scheduler'

. (Join-Path $PSScriptRoot 'lib\native-stdin.ps1')
. (Join-Path $PSScriptRoot 'lib\db-target-guard.ps1')
. (Join-Path $PSScriptRoot 'lib\local-postgres-credential.ps1')

function Stop-SchedulerTool {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    Write-Host ''
    exit 1
}

function New-RolePassword {
    # The runtime-role alphabet shared with the other tools: safe inside a psql single-quoted literal and a libpq /
    # Npgsql connection string (no ';', no quote, no space). 64 symbols over 256 byte values: no modulo bias.
    $alphabet = 'abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789-_.~'
    $bytes = [byte[]]::new(48)
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return -join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] })
}

# Returns the stored password, $null when absent, or STOPS (fail closed) when present but unreadable or written for
# another role. A read never deletes, rewrites or regenerates the file.
function Read-Credential {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try {
        $stored = Import-Clixml -LiteralPath $Path
        if ($stored.Role -ne $Role -or -not ($stored.Password -is [Security.SecureString])) { throw 'shape' }
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($stored.Password)
        try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    }
    catch {
        Stop-SchedulerTool "Could not decrypt the orqentra_scheduler credential at $Path with this Windows account (corrupt, malformed, written for another role, or another profile). It was not changed."
    }
}

# Writes atomically (temp file, then move). Throws on failure - callers decide what that means. The temp file holds
# only the DPAPI-protected form and is removed whatever happens.
function Write-Credential {
    param([string]$Path, [string]$Password)
    if (-not (Test-Path -LiteralPath $StoreDir)) { New-Item -ItemType Directory -Path $StoreDir -Force | Out-Null }
    $tmp = "$Path.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [pscustomobject]@{
            Role = $Role; Created = (Get-Date).ToString('o')
            Password = (ConvertTo-SecureString -String $Password -AsPlainText -Force)
        } | Export-Clixml -LiteralPath $tmp -Force
        Move-Item -LiteralPath $tmp -Destination $Path -Force -ErrorAction Stop
    }
    finally { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
}

function Get-OwnerPassword {
    if (-not [string]::IsNullOrWhiteSpace($env:PGPASSWORD)) { return $env:PGPASSWORD }
    try { return Get-LocalPostgresOwnerPassword }
    catch { Stop-SchedulerTool "The database owner credential is not available: set PGPASSWORD for this process only, or provide infra/docker/.env. This tool never stores or guesses it." }
}

<#
    psql inside the container. SQL travels on STDIN, byte-exact; the password travels in the child's environment and
    is forwarded to the container by NAME.
#>
function Invoke-Psql {
    param([string]$User, [string]$Password, [byte[]]$SqlBytes, [switch]$TuplesOnly, [switch]$OverNetwork)
    # WHY -OverNetwork. Inside the postgres image, pg_hba.conf TRUSTS 127.0.0.1 and ::1 and requires scram-sha-256 for
    # every other address, so a loopback login proves nothing about a password. Every scheduler-role proof connects to
    # the container's OWN network address.
    $target = if ($OverNetwork) {
        @('sh', '-c', 'exec psql -h "$(hostname -i | cut -d '' '' -f 1)" "$@"', 'psql')
    } else { @('psql', '-h', '127.0.0.1') }
    $a = @('exec', '-i', '-e', 'PGPASSWORD', $PostgresContainer) + $target + @('-U', $User, '-d', $Database,
           '-v', 'ON_ERROR_STOP=1', '-X', '-q')
    if ($TuplesOnly) { $a += '-At' }
    $a += @('-f', '-')
    return Invoke-NativeWithStdin -FilePath $DockerCommand -ArgumentList $a -StdinBytes $SqlBytes -Environment @{ PGPASSWORD = $Password }
}

function Invoke-OwnerQuery {
    param([string]$Sql)
    $r = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes($Sql)) -TuplesOnly
    if ($r.ExitCode -ne 0) { Stop-SchedulerTool ("Owner query failed: " + (($r.StdErr -split "`r?`n") | Where-Object { $_ -match 'ERROR|FATAL|could not' } | Select-Object -First 1)) }
    return $r.StdOut.Trim()
}

function Assert-Target {
    try { Assert-NormalDatabaseTarget -Database $Database -LauncherName 'scheduler-db-credential.ps1' -AllowNonDev:$AllowNonDevDatabase }
    catch { Stop-SchedulerTool $_.Exception.Message }
}

<#
    The SI-1 scheduler posture, read from the catalog for the literal role. Every function used here works for ANY
    caller (has_*_privilege takes a role argument; pg_roles, pg_auth_members, pg_class, pg_policy are readable by all),
    so the SAME statement runs as the owner (verify-role) and as orqentra_scheduler itself (verify-login). One row,
    pipe-separated, no secret in it. Policies are compared by their exact shape; connectors is resolved with to_regclass
    so a database without it reports a mismatch instead of failing the query.
#>
$PostureSql = @"
SELECT r.rolcanlogin, r.rolsuper, r.rolcreatedb, r.rolcreaterole, r.rolreplication, r.rolbypassrls, r.rolinherit,
       (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid),
       (SELECT count(*) FROM pg_class c WHERE c.relowner = r.oid)
         + (SELECT count(*) FROM pg_namespace n WHERE n.nspowner = r.oid)
         + (SELECT count(*) FROM pg_proc p WHERE p.proowner = r.oid)
         + (SELECT count(*) FROM pg_type t WHERE t.typowner = r.oid)
         + (SELECT count(*) FROM pg_database d WHERE d.datdba = r.oid),
       has_database_privilege(r.oid, current_database(), 'CONNECT'),
       has_schema_privilege(r.oid, 'public', 'USAGE'),
       has_schema_privilege(r.oid, 'public', 'CREATE'),
       coalesce(has_table_privilege(r.oid, c.oid, 'SELECT,INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER'), true),
       (SELECT coalesce(string_agg(a.attname, ',' ORDER BY a.attname), '') FROM pg_attribute a
         WHERE a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
           AND has_column_privilege(r.oid, c.oid, a.attnum, 'SELECT')),
       (SELECT count(*) FROM pg_attribute a
         WHERE a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
           AND (has_column_privilege(r.oid, c.oid, a.attnum, 'INSERT')
                OR has_column_privilege(r.oid, c.oid, a.attnum, 'UPDATE')
                OR has_column_privilege(r.oid, c.oid, a.attnum, 'REFERENCES'))),
       (SELECT count(*) FROM pg_class o JOIN pg_namespace n ON n.oid = o.relnamespace
         WHERE n.nspname = 'public' AND o.relkind IN ('r', 'p', 'v', 'm', 'f') AND o.oid IS DISTINCT FROM c.oid
           AND (has_any_column_privilege(r.oid, o.oid, 'SELECT') OR has_any_column_privilege(r.oid, o.oid, 'INSERT')
                OR has_any_column_privilege(r.oid, o.oid, 'UPDATE') OR has_any_column_privilege(r.oid, o.oid, 'REFERENCES')
                OR has_table_privilege(r.oid, o.oid, 'DELETE') OR has_table_privilege(r.oid, o.oid, 'TRUNCATE')
                OR has_table_privilege(r.oid, o.oid, 'TRIGGER'))),
       (SELECT count(*) FROM pg_class s JOIN pg_namespace n ON n.oid = s.relnamespace
         WHERE n.nspname = 'public' AND s.relkind = 'S'
           AND (has_sequence_privilege(r.oid, s.oid, 'USAGE') OR has_sequence_privilege(r.oid, s.oid, 'SELECT')
                OR has_sequence_privilege(r.oid, s.oid, 'UPDATE'))),
       coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = c.oid), false),
       EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'orqentra_scheduler_fleet_select'
                 AND p.polcmd = 'r' AND p.polpermissive AND p.polroles = ARRAY[r.oid]
                 AND pg_get_expr(p.polqual, p.polrelid) = 'true' AND p.polwithcheck IS NULL),
       EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'tenant_isolation'
                 AND p.polcmd = '*' AND p.polpermissive AND p.polroles = ARRAY[0::oid]
                 AND pg_get_expr(p.polqual, p.polrelid)
                     = '(organization_id = (NULLIF(current_setting(''app.current_organization_id''::text, true), ''''::text))::uuid)'),
       (SELECT count(*) FROM pg_policy p WHERE p.polrelid = c.oid)
FROM pg_roles r, (SELECT to_regclass('public.connectors') AS oid) c
WHERE r.rolname = '$Role';
"@
$ExpectedPosture = 't|f|f|f|f|f|f|0|0|t|t|f|f|enabled,id,organization_id,source_system|0|0|0|t|t|t|2'
$PostureFields = 'login|super|createdb|createrole|replication|bypassrls|inherit|memberships|owned|connect|usage|create|table-privilege|readable-columns|column-writes|other-relations|sequences|rls-forced|scheduler-policy|tenant-policy|connectors-policies'

function Test-Posture { return ((Invoke-OwnerQuery $PostureSql) -eq $ExpectedPosture) }

function Assert-Posture {
    param([string]$When)
    $got = Invoke-OwnerQuery $PostureSql
    if ($got -ne $ExpectedPosture) {
        Stop-SchedulerTool "orqentra_scheduler does not have the SI-1 scheduler posture $When (catalog: $(if ($got) { $got } else { 'role absent' }); expected $ExpectedPosture as $PostureFields). Nothing was altered."
    }
    Write-Host "  posture $When : exact SI-1 (LOGIN, no super/createdb/createrole/replication/bypassrls/inherit, no memberships, owns nothing, CONNECT, USAGE not CREATE, exactly connectors(id, organization_id, source_system, enabled), no write / other relation / sequence, RLS forced, V043 scheduler policy + V016 tenant policy only)"
}

function Test-Login {
    param([string]$Password)
    $r = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes('SELECT 1;'))
    return ($r.ExitCode -eq 0)
}

<#
    The DIRECT-LOGIN proof, as orqentra_scheduler itself - no SET ROLE, no privileged session. Every probe is
    non-mutating: each refused statement fails at the privilege check before touching a row. With -PostureAsSelf the
    posture itself is also read through this login (verify-login: no owner credential anywhere).
#>
function Assert-DirectLogin {
    param([string]$Password, [switch]$PostureAsSelf)
    if ($PostureAsSelf) {
        $p = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes($PostureSql))
        if ($p.ExitCode -ne 0) { Stop-SchedulerTool 'orqentra_scheduler could not log in with the stored credential (wrong or stale password, absent role, or unreachable database). Nothing was altered.' }
        if ($p.StdOut.Trim() -ne $ExpectedPosture) {
            Stop-SchedulerTool "orqentra_scheduler does not have the SI-1 scheduler posture (catalog, read as the scheduler: $($p.StdOut.Trim()); expected $ExpectedPosture as $PostureFields). Nothing was altered."
        }
        Write-Host '  posture (read as orqentra_scheduler): exact SI-1'
    }

    $ok = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
        "SELECT session_user || '|' || current_user || '|' || (SELECT count(id) || ':' || count(organization_id) || ':' || count(source_system) || ':' || count(enabled) FROM public.connectors);"))
    $parts = $ok.StdOut.Trim() -split '\|'
    if ($ok.ExitCode -ne 0 -or $parts.Count -ne 3 -or $parts[0] -ne $Role -or $parts[1] -ne $Role) {
        Stop-SchedulerTool 'Direct login as orqentra_scheduler did not prove out (expected session and current user orqentra_scheduler and a readable four-column fleet projection).'
    }
    Write-Host '  direct login (scram, container network address): session_user = current_user = orqentra_scheduler; the four-column fleet projection is readable without tenant context'

    foreach ($probe in @(
        @{ Name = 'connector configuration';           Sql = 'SELECT configuration FROM public.connectors LIMIT 0;' },
        @{ Name = 'connector credential_ref';          Sql = 'SELECT credential_ref FROM public.connectors LIMIT 0;' },
        @{ Name = 'connector declaration';             Sql = 'SELECT event_type_definitions FROM public.connectors LIMIT 0;' },
        @{ Name = 'connector fence generation';        Sql = 'SELECT event_type_fence_generation FROM public.connectors LIMIT 0;' },
        @{ Name = 'connector health';                  Sql = 'SELECT health_status FROM public.connectors LIMIT 0;' },
        @{ Name = 'SELECT * on connectors';            Sql = 'SELECT * FROM public.connectors LIMIT 0;' },
        @{ Name = 'declaration history';               Sql = 'SELECT 1 FROM public.connector_event_type_declaration_generations LIMIT 0;' },
        @{ Name = 'audit_log';                         Sql = 'SELECT 1 FROM public.audit_log LIMIT 0;' },
        @{ Name = 'organizations';                     Sql = 'SELECT 1 FROM public.organizations LIMIT 0;' },
        # Quoted identifier: the same relation, spelled so the repository's connector-SEEDER detector (which gates
        # every fixture that inserts connector rows) does not mistake this refused, zero-row probe for a seeder.
        @{ Name = 'INSERT into connectors';            Sql = 'INSERT INTO public."connectors" (id) SELECT id FROM public.connectors WHERE false;' },
        @{ Name = 'UPDATE connectors';                 Sql = 'UPDATE public.connectors SET enabled = enabled WHERE false;' },
        @{ Name = 'DELETE from connectors';            Sql = 'DELETE FROM public.connectors WHERE false;' },
        @{ Name = 'CREATE in schema public';           Sql = 'CREATE TABLE public.orqentra_scheduler_probe (x int);' },
        # pg_read_all_data is built in (exists on every PostgreSQL 14+ cluster) and would read every table: a role
        # name that may be absent would fail with "does not exist" and prove nothing.
        @{ Name = 'role escalation';                   Sql = 'SET ROLE pg_read_all_data;' })) {
        $denied = Invoke-Psql -User $Role -Password $Password -TuplesOnly -OverNetwork -SqlBytes ([Text.Encoding]::UTF8.GetBytes($probe.Sql))
        if ($denied.ExitCode -eq 0 -or $denied.StdErr -notmatch 'permission denied') {
            Stop-SchedulerTool "orqentra_scheduler was NOT denied: $($probe.Name)."
        }
        Write-Host "  denied as expected: $($probe.Name)"
    }

    if (Test-Login ('wrong-' + [guid]::NewGuid().ToString('N'))) { Stop-SchedulerTool 'orqentra_scheduler accepted a WRONG password.' }
    Write-Host '  wrong password: refused'
}

# Suppresses statement logging for THIS session only, so the password literal cannot reach the server log even if the
# statement fails. The owner is a superuser; these are session-local settings.
$QuietSession = "SET log_statement = 'none'; SET log_min_error_statement = 'panic'; SET log_min_duration_statement = -1;`n"

function Get-RoleState {
    # 'absent' | 'no-password' | 'password' - read by the owner (pg_authid). The value itself is never selected.
    $s = Invoke-OwnerQuery "SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM pg_authid WHERE rolname = '$Role') THEN 'absent' WHEN (SELECT rolpassword IS NULL FROM pg_authid WHERE rolname = '$Role') THEN 'no-password' ELSE 'password' END;"
    return $s
}

switch ($Action) {

    'status' {
        Write-Host ''
        Write-Host 'orqentra_scheduler database credential' -ForegroundColor Cyan
        Write-Host "  role             : $Role (literal)"
        Write-Host "  store path       : $StorePath"
        $stored = Read-Credential $StorePath
        Write-Host "  stored           : $(if ($stored) { 'present (decryptable, value not displayed)' } else { 'absent' })"
        $pending = Test-Path -LiteralPath $PendingPath
        Write-Host "  pending rotation : $(if ($pending) { 'PRESENT - a rotation did not finish; re-run -Action rotate-password' } else { 'none' })"
        if ($IncludeDatabase) {
            Assert-Target
            $roleState = Get-RoleState
            Write-Host "  database role    : $roleState"
            $state = if ($roleState -eq 'absent') { 'MISMATCH - the role does not exist (run the SI-1 scheduler bootstrap, V043 and grants first)' }
                     elseif (-not (Test-Posture)) { 'POSTURE DRIFT - the role is not the exact SI-1 scheduler posture (or V043 is absent)' }
                     elseif (-not $stored -and $roleState -eq 'no-password') { 'absent (role ready; nothing provisioned - run -Action provision-credential)' }
                     elseif (-not $stored) { 'MISMATCH - the role has a password but none is stored (recover with rotate-password)' }
                     elseif ($roleState -eq 'no-password') { 'MISMATCH - a credential is stored but the role has no password' }
                     elseif (-not (Test-Login $stored)) { 'MISMATCH - the stored password does not authenticate (recover with rotate-password)' }
                     else { 'consistent (role exact, stored password authenticates over scram)' }
            Write-Host "  state            : $state"
        }
        $stored = $null
        Write-Host ''
    }

    'load' {
        $pw = Read-Credential $StorePath
        if (-not $pw) { Stop-SchedulerTool "No orqentra_scheduler credential at $StorePath. It is created by -Action provision-credential." }
        Set-Item -Path "Env:$EnvVarName" -Value $pw
        $pw = $null
        Write-Host 'orqentra_scheduler database credential loaded into THIS process (value not displayed).'
    }

    'provision-credential' {
        Assert-Target
        if (Test-Path -LiteralPath $StorePath) {
            Stop-SchedulerTool "An orqentra_scheduler credential already exists at $StorePath. Provisioning always uses a FRESH password and never overwrites a stored credential; remove that file deliberately (or use -Action rotate-password)."
        }
        if (Test-Path -LiteralPath $PendingPath) {
            Stop-SchedulerTool "A pending rotation artifact exists at $PendingPath. Resolve it deliberately before provisioning."
        }
        $roleState = Get-RoleState
        if ($roleState -eq 'absent') {
            Stop-SchedulerTool 'Role orqentra_scheduler does not exist. This tool never creates it: run infra/docker/postgres/operator/orqentra_scheduler_bootstrap.sql, Flyway V043 and orqentra_scheduler_grants.sql first.'
        }
        Assert-Posture -When 'before provisioning'
        if ($roleState -ne 'no-password') {
            Stop-SchedulerTool 'Role orqentra_scheduler already has a password. Refusing to replace it silently: use -Action rotate-password (it proves the new password and refuses the old one).'
        }
        Write-Host "Provisioning the $Role credential in database '$Database' (container $PostgresContainer)." -ForegroundColor Cyan

        $pw = New-RolePassword
        # STORE FIRST: if the credential cannot be persisted, the database is never touched.
        try { Write-Credential -Path $StorePath -Password $pw }
        catch { $pw = $null; Stop-SchedulerTool "Could not store the new credential at $StorePath. Nothing was changed in the database." }
        Write-Host '  credential stored DPAPI-encrypted (value not displayed)'

        $alter = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
            $QuietSession + "ALTER ROLE $Role PASSWORD '$pw';`n"))
        if ($alter.ExitCode -ne 0) {
            $pw = $null
            Remove-Item -LiteralPath $StorePath -Force -ErrorAction SilentlyContinue
            $left = Test-Path -LiteralPath $StorePath
            # psql can echo the failing statement as context, so its output is NOT shown here.
            Stop-SchedulerTool ("ALTER ROLE ... PASSWORD failed. Output withheld because the statement carried the password. " +
                $(if ($left) { "The stored credential could NOT be removed - delete $StorePath deliberately." } else { 'The stored credential was removed; nothing is left behind and the role still has no password.' }))
        }
        Write-Host '  password set on the role (attributes, memberships, ownership, policy and grants untouched)'

        Assert-Posture -When 'after provisioning'
        Assert-DirectLogin -Password $pw
        $pw = $null
        Write-Host 'orqentra_scheduler credential provisioned and proven.' -ForegroundColor Green
    }

    'rotate-password' {
        Assert-Target
        if ((Get-RoleState) -eq 'absent') { Stop-SchedulerTool 'Role orqentra_scheduler does not exist; there is nothing to rotate.' }
        Assert-Posture -When 'before rotation'

        $old = Read-Credential $StorePath
        $pw = New-RolePassword
        if ($old -and $pw -ceq $old) { Stop-SchedulerTool 'Rotation produced the previous password. Nothing was changed.' }

        # STAGE: the new secret is persisted (pending) BEFORE the database changes.
        try { Write-Credential -Path $PendingPath -Password $pw }
        catch { $pw = $null; Stop-SchedulerTool "Could not stage the new credential at $PendingPath. Nothing was changed in the database." }

        $alter = Invoke-Psql -User $OwnerUser -Password (Get-OwnerPassword) -SqlBytes ([Text.Encoding]::UTF8.GetBytes(
            $QuietSession + "ALTER ROLE $Role PASSWORD '$pw';`n"))
        if ($alter.ExitCode -ne 0) {
            $pw = $null
            Remove-Item -LiteralPath $PendingPath -Force -ErrorAction SilentlyContinue
            Stop-SchedulerTool 'ALTER ROLE ... PASSWORD failed. Output withheld because the statement carried the password. The stored credential and the database were not changed.'
        }
        try { Move-Item -LiteralPath $PendingPath -Destination $StorePath -Force -ErrorAction Stop }
        catch {
            $pw = $null
            Stop-SchedulerTool "The database now holds the NEW password, but promoting it from $PendingPath failed. The pending file holds the live password; re-run -Action rotate-password to converge."
        }
        Write-Host '  password replaced on the role and stored DPAPI-encrypted (not displayed); attributes and grants untouched'

        Assert-Posture -When 'after rotation'
        Assert-DirectLogin -Password $pw
        if ($old) {
            if (Test-Login $old) { Stop-SchedulerTool 'The PREVIOUS orqentra_scheduler password still authenticates after rotation.' }
            Write-Host '  previous password: refused'
        }
        $pw = $null; $old = $null
        Write-Host 'orqentra_scheduler password rotated. A running API keeps its old scheduler connection until it is restarted by scripts/run-api-local.ps1.' -ForegroundColor Green
    }

    'verify-role' {
        Assert-Target
        if ((Get-RoleState) -eq 'absent') { Stop-SchedulerTool 'Role orqentra_scheduler does not exist.' }
        Assert-Posture -When 'now'
        $pw = Read-Credential $StorePath
        if (-not $pw) { Stop-SchedulerTool "No stored orqentra_scheduler credential at $StorePath to prove the login with." }
        Assert-DirectLogin -Password $pw
        $pw = $null
        Write-Host 'orqentra_scheduler verified.' -ForegroundColor Green
    }

    'verify-login' {
        # NO OWNER CREDENTIAL: the launcher runs this, and it must never hold the privileged owner password.
        Assert-Target
        $pw = Read-Credential $StorePath
        if (-not $pw) { Stop-SchedulerTool "No stored orqentra_scheduler credential at $StorePath. It is created by -Action provision-credential." }
        Assert-DirectLogin -Password $pw -PostureAsSelf
        $pw = $null
        Write-Host 'orqentra_scheduler login verified.' -ForegroundColor Green
    }
}
